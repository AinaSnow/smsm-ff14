using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

public sealed unsafe class ShaderRuntimeSlot
{
    public ShaderSpec Spec { get; }
    public ID3D11PixelShader* ReplacementShader { get; internal set; }
    public string DiscoverySource { get; internal set; } = "未匹配";
    public nint LastOriginalPointer { get; internal set; }
    public long HitCount => Volatile.Read(ref _hitCount);

    private long _hitCount;

    public ShaderRuntimeSlot(ShaderSpec spec)
    {
        Spec = spec;
    }

    public void RecordHit() => Interlocked.Increment(ref _hitCount);
    public void ResetHits() => Interlocked.Exchange(ref _hitCount, 0);
}

/// <summary>
/// Minimal, reload-safe DX11 pixel shader replacement layer.
/// Hooks only ID3D11Device::CreatePixelShader and ID3D11DeviceContext::PSSetShader.
/// Never touches DXGI SwapChain or DirectComposition, keeping Dalamud external viewports 100% intact.
/// </summary>
public sealed unsafe partial class Dx11ShaderHook : IDisposable
{
    private const int VtblCreatePixelShader = 15;
    private const int VtblPSSetShaderResources = 8;
    private const int VtblPSSetShader = 9;
    private const int VtblDrawIndexed = 12;
    private const int VtblDraw = 13;
    private const int VtblDrawIndexedInstanced = 20;
    private const int VtblDrawInstanced = 21;
    private const int VtblDrawAuto = 38;
    private const int VtblDrawIndexedInstancedIndirect = 39;
    private const int VtblDrawInstancedIndirect = 40;
    // Verified against TerraFX.Interop.DirectX.ID3D11DeviceContext Vtbl field order:
    // 33 OMSetRenderTargets, 34 OMSetRenderTargetsAndUnorderedAccessViews, 46 CopySubresourceRegion,
    // 47 CopyResource, 50 ClearRenderTargetView, 57 ResolveSubresource.
    private const int VtblOMSetRenderTargets = 33;
    private const int VtblOMSetRenderTargetsAndUAV = 34;
    private const int VtblRSSetViewports = 44;
    private const int VtblRSSetScissorRects = 45;
    private const int VtblCopySubresourceRegion = 46;
    private const int VtblCopyResource = 47;
    private const int VtblClearRenderTargetView = 50;
    private const int VtblResolveSubresource = 57;
    private const uint IniParamsSlot = 120;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate HRESULT CreatePixelShaderDelegate(
        ID3D11Device* device,
        void* pShaderBytecode,
        nuint bytecodeLength,
        ID3D11ClassLinkage* pClassLinkage,
        ID3D11PixelShader** ppPixelShader);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void PSSetShaderDelegate(
        ID3D11DeviceContext* context,
        ID3D11PixelShader* pPixelShader,
        ID3D11ClassInstance** ppClassInstances,
        uint numClassInstances);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DrawIndexedDelegate(
        ID3D11DeviceContext* context,
        uint indexCount,
        uint startIndexLocation,
        int baseVertexLocation);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DrawDelegate(
        ID3D11DeviceContext* context,
        uint vertexCount,
        uint startVertexLocation);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DrawIndexedInstancedDelegate(
        ID3D11DeviceContext* context,
        uint indexCountPerInstance,
        uint instanceCount,
        uint startIndexLocation,
        int baseVertexLocation,
        uint startInstanceLocation);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DrawInstancedDelegate(
        ID3D11DeviceContext* context,
        uint vertexCountPerInstance,
        uint instanceCount,
        uint startVertexLocation,
        uint startInstanceLocation);

    private readonly IPluginLog _log;
    private readonly IGameInteropProvider _interop;

    private readonly Dictionary<ulong, ShaderRuntimeSlot> _slotsByHash = new();
    private readonly ConcurrentDictionary<nint, ShaderRuntimeSlot> _pointerMap = new();
    private readonly ConcurrentDictionary<nint, ShaderRuntimeSlot> _replacementMap = new();
    // Candidate deferred-lighting pixel shader pointers discovered during ResourceGraph scanning.
    // Audit note (S03): currently recorded as unique candidate inventory only (not consumed in HandlePSSetShader/OnBeforeDraw;
    // live G-Buffer capture is driven by replaced "shadows" shaders via _contextPending=1 and the universal OnBeforeDraw fallback).
    private readonly ConcurrentDictionary<nint, byte> _gbufferTriggerPointers = new();
    private readonly ConcurrentDictionary<nint, byte> _dirLightObserveSet = new();
    private readonly ConcurrentDictionary<nint, (uint VelSlot, int PrevDepthSlot, string Source)> _velocityShaderMap = new();
    private readonly ConcurrentDictionary<nint, (uint VelSlot, int PrevDepthSlot, string Source)> _contextVelocityPending = new();
    private readonly ConcurrentDictionary<nint, (uint RoofSrvSlot, uint MatCbSlot)> _weatherRoofPsMap = new();
    private readonly ConcurrentDictionary<nint, uint> _weatherRoofVsSlotMap = new();
    private readonly ConcurrentDictionary<nint, (uint RoofSrvSlot, uint MatCbSlot, int PsIndex)> _contextRoofPending = new();
    // Last PS pointer set per context (immediate or deferred), used only by the read-only roof producer diagnostics.
    private readonly ConcurrentDictionary<nint, nint> _lastPsPtr = new();

    private ID3D11Device* _device;
    private ID3D11DeviceContext* _immediateContext;
    private ID3D11Texture1D* _iniParamsTex;
    private ID3D11ShaderResourceView* _iniParamsSrv;

    private Hook<CreatePixelShaderDelegate>? _createPsHook;
    private Hook<PSSetShaderDelegate>? _psSetShaderHook;
    private Hook<DrawIndexedDelegate>? _drawIndexedHook;
    private Hook<DrawDelegate>? _drawHook;
    private Hook<DrawIndexedInstancedDelegate>? _drawIndexedInstancedHook;
    private Hook<DrawInstancedDelegate>? _drawInstancedHook;

    // Separate vtable hooks for DX11 Deferred Contexts (CDeferredContext in d3d11.dll often has distinct Draw*/PSSetShader entry points).
    private Hook<PSSetShaderDelegate>? _defPsSetShaderHook;
    private Hook<DrawIndexedDelegate>? _defDrawIndexedHook;
    private Hook<DrawDelegate>? _defDrawHook;
    private Hook<DrawIndexedInstancedDelegate>? _defDrawIndexedInstancedHook;
    private Hook<DrawInstancedDelegate>? _defDrawInstancedHook;

    // Dynamic draw-hook registry: d3d11.dll CContext uses a per-instance mutable vtable (ctx+8) that swaps
    // Draw* entries at runtime between Fast / Amortized / Locked variants. We auto-hook any unseen Draw* variant once.
    private readonly object _hookInstallLock = new();
    private readonly ConcurrentDictionary<nint, byte> _hookedDrawAddrs = new();
    private readonly List<Action> _dynamicHookDisablers = new();
    private readonly List<IDisposable> _dynamicHooks = new();

    public SsgiPipeline Ssgi { get; }
    private readonly ConcurrentDictionary<nint, byte> _contextPending = new();
    private long _toneExecImmCount;
    private long _toneExecDefCount;
    public long ToneExecImmCount => Interlocked.Read(ref _toneExecImmCount);
    public long ToneExecDefCount => Interlocked.Read(ref _toneExecDefCount);

    private readonly object _paramsLock = new();
    private IniParamsBuffer _pendingParams;
    private volatile bool _paramsDirty = true;
    private volatile bool _bypassAll;
    private volatile bool _shuttingDown;
    private int _activeCallbacks;

    public const ulong WeatherRainPs0Hash = 0x572601c84b1b517fUL;
    public const ulong WeatherRainPs1Hash = 0xb1b9156e8b1607b6UL;

    public bool IsInitialized { get; private set; }
    public string StatusMessage { get; private set; } = "未初始化";
    public IReadOnlyCollection<ShaderRuntimeSlot> Slots => _slotsByHash.Values;
    public int MatchedPointerCount => _pointerMap.Count;
    public int RegisteredLightingCandidateCount => _gbufferTriggerPointers.Count;
    public bool IsWeatherRainTakeoverLoaded =>
        _slotsByHash.TryGetValue(WeatherRainPs0Hash, out var ps0) &&
        ps0.ReplacementShader != null &&
        ps0.LastOriginalPointer != 0;
    public float LastFlushedNativeRainSuppress { get; private set; }
    public void MarkIniParamsDirty() => _paramsDirty = true;

    public Dx11ShaderHook(IPluginLog log, IGameInteropProvider interop)
    {
        _log = log;
        _interop = interop;
        Ssgi = new SsgiPipeline(log, MarkIniParamsDirty);

        foreach (var spec in DxbcInspector.R11Shaders)
            _slotsByHash[spec.TargetHash] = new ShaderRuntimeSlot(spec);
    }

    public bool Initialize(string shaderDirectory)
    {
        try
        {
            var ffDevice = Device.Instance();
            if (ffDevice == null || ffDevice->D3D11Forwarder == null || ffDevice->D3D11DeviceContext == null)
            {
                StatusMessage = "未获取到 FF14 DX11 Device/Context";
                _log.Error("[SMSM] FF14 DX11 Device or DeviceContext pointer is null.");
                return false;
            }

            _device = (ID3D11Device*)ffDevice->D3D11Forwarder;
            _immediateContext = (ID3D11DeviceContext*)ffDevice->D3D11DeviceContext;

            if (!CreateIniParamsResource())
            {
                StatusMessage = "创建 IniParams (t120) 动态纹理失败";
                return false;
            }

            // r18 Route A: self-built 2048x2048 roof-map target (redirect is enabled by config later).
            EnsureRoofRedirectResources();

            var loadedCount = LoadReplacementShaders(shaderDirectory);
            if (loadedCount == 0)
            {
                StatusMessage = $"未能从 {shaderDirectory} 加载任何替换着色器";
                return false;
            }

            Ssgi.Initialize(_device, shaderDirectory);
            InstallHooks();

            IsInitialized = true;
            StatusMessage = $"DX11 Hook 就绪（已加载 {loadedCount}/{_slotsByHash.Count} 个替换着色器）";
            _log.Information($"[SMSM] {StatusMessage}");
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"初始化异常: {ex.Message}";
            _log.Error(ex, "[SMSM] Failed to initialize Dx11ShaderHook");
            Dispose();
            return false;
        }
    }

    public void UpdateParameters(IniParamsBuffer parameters, bool bypassAll)
    {
        if (bypassAll != _bypassAll)
        {
            _bypassAll = bypassAll;
            Ssgi.InvalidateTemporalHistory();
        }
        lock (_paramsLock)
        {
            if (_pendingParams != parameters)
            {
                _pendingParams = parameters;
                _paramsDirty = true;
            }
        }
    }

    /// <summary>
    /// Registers an original DX11 pixel shader pointer to a replacement slot (S03).
    /// - Rejects null pointer, unknown target hash, missing replacement shader, or self-pointer (returns false).
    /// - Same pointer -> DIFFERENT target slot conflict: never overwrites existing binding or slot metadata; returns false.
    /// - Same pointer -> SAME target slot (idempotent re-registration): preserves existing binding &amp; DiscoverySource; returns true.
    /// </summary>
    public bool TryRegisterOriginalShader(ulong hash, nint originalDx11Pointer, string source)
    {
        if (originalDx11Pointer == 0)
            return false;

        if (!_slotsByHash.TryGetValue(hash, out var slot) || slot.ReplacementShader == null)
            return false;

        if (originalDx11Pointer == (nint)slot.ReplacementShader)
            return false;

        if (_pointerMap.TryAdd(originalDx11Pointer, slot))
        {
            slot.LastOriginalPointer = originalDx11Pointer;
            slot.DiscoverySource = source;
            _log.Information($"[SMSM] Matched shader {slot.Spec.HashHex} ({slot.Spec.DisplayName}) -> 0x{originalDx11Pointer:X} via {source}");
            return true;
        }

        if (_pointerMap.TryGetValue(originalDx11Pointer, out var existing) &&
            ReferenceEquals(existing, slot))
        {
            // Idempotent same-pointer + same-slot re-registration: keep existing binding and original DiscoverySource.
            return true;
        }

        _log.Warning(
            $"[SMSM] Pointer registration conflict: 0x{originalDx11Pointer:X} already bound to {existing?.Spec.HashHex ?? "unknown"}, rejecting {slot.Spec.HashHex} via {source}");
        return false;
    }

    /// <summary>
    /// Records a unique deferred-lighting pixel shader pointer candidate discovered during scanning (S03).
    /// Returns true only when a new unique non-zero pointer is recorded (false on zero or duplicate).
    /// Note: this set is candidate inventory only and is not consumed as an execution hook in HandlePSSetShader/OnBeforeDraw.
    /// </summary>
    public bool RegisterGBufferTriggerPointer(nint originalDx11Pointer)
    {
        if (originalDx11Pointer == 0)
            return false;

        return _gbufferTriggerPointers.TryAdd(originalDx11Pointer, 1);
    }

    /// <summary>
    /// Registers non-replaced variants of directionallighting.shpk as passive priority G-Buffer / PreWaterDepth
    /// capture triggers so shadowed/porch lighting variants never downgrade to [Auto] and drop PreWaterDepth.
    /// </summary>
    public bool RegisterDirectionalLightingObserver(nint originalDx11Pointer)
    {
        if (originalDx11Pointer == 0)
            return false;

        return _dirLightObserveSet.TryAdd(originalDx11Pointer, 1);
    }

    public bool RegisterVelocityShaderPointer(nint originalDx11Pointer, uint velSlot, int prevDepthSlot, string source)
    {
        if (originalDx11Pointer == 0)
            return false;

        var added = _velocityShaderMap.TryAdd(originalDx11Pointer, (velSlot, prevDepthSlot, source));
        if (added)
            _log.Information($"[SMSM] Registered r15 velocity observer: {source} (t{velSlot}) -> 0x{originalDx11Pointer:X}");
        return added;
    }

    public bool RegisterWeatherRoofPixelShader(nint originalDx11Pointer, uint roofSrvSlot, uint matCbSlot, int index)
    {
        if (originalDx11Pointer == 0)
            return false;
        _rainPs[originalDx11Pointer] = index;
        return _weatherRoofPsMap.TryAdd(originalDx11Pointer, (roofSrvSlot, matCbSlot));
    }

    public bool RegisterWeatherRoofVertexShader(nint originalDx11Pointer, uint vsRoofMatrixSlot, int index)
    {
        if (originalDx11Pointer == 0)
            return false;
        _rainVs[originalDx11Pointer] = index;
        return _weatherRoofVsSlotMap.TryAdd(originalDx11Pointer, vsRoofMatrixSlot);
    }

    private void TrackVelocityShader(ID3D11DeviceContext* context, ID3D11PixelShader* pPixelShader)
    {
        if (_shuttingDown || _bypassAll || context == null)
            return;

        var ctxKey = (nint)context;
        _lastPsPtr[ctxKey] = (nint)pPixelShader;
        _contextVelocityPending.TryRemove(ctxKey, out _);
        _contextRoofPending.TryRemove(ctxKey, out _);
        if (pPixelShader != null)
        {
            var ptr = (nint)pPixelShader;
            if (_velocityShaderMap.TryGetValue(ptr, out var info))
            {
                EnsureDrawHooksForContext(context);
                _contextVelocityPending[ctxKey] = info;
            }
            else if (_weatherRoofPsMap.TryGetValue(ptr, out var roofInfo))
            {
                EnsureDrawHooksForContext(context);
                _contextRoofPending[ctxKey] = (roofInfo.RoofSrvSlot, roofInfo.MatCbSlot, _rainPs.TryGetValue(ptr, out var psIndex) ? psIndex : -1);
            }
        }
    }

    private void TryCaptureVelocityOnBeforeDraw(ID3D11DeviceContext* context, int drawSlot = 0)
    {
        if (_shuttingDown || _bypassAll || context == null)
            return;

        EnsureHiResRoofClearedBeforeProducerDraw(context);
        var ctxKey = (nint)context;
        if (!_roofProducerPending.IsEmpty && _roofProducerPending.ContainsKey(ctxKey))
            ObserveRoofProducer(context, drawSlot);
        if (!_contextVelocityPending.IsEmpty && _contextVelocityPending.TryRemove(ctxKey, out var info))
            Ssgi.CaptureVelocityOnRenderThread(context, info.VelSlot, info.PrevDepthSlot, info.Source);

        if (!_contextRoofPending.IsEmpty && _contextRoofPending.TryRemove(ctxKey, out var roofInfo))
        {
            if (context != _immediateContext)
            {
                // Deferred contexts cannot be queried for bound RTV/SRV state; only count and note once per context.
                RoofDiagnostics.NoteDeferredDraw();
                if (_roofDeferredLogged.TryAdd(ctxKey, 1))
                    _log.Information($"[SMSM] RoofDiag deferred weather-roof draw ctx=0x{ctxKey:X} ps={roofInfo.PsIndex} draw={RoofMapDiagnostics.DrawSlotName(drawSlot)}");
                return;
            }
            int vsIndex = -1;
            ID3D11VertexShader* curVs = null;
            context->VSGetShader(&curVs, null, null);
            if (curVs != null)
            {
                try
                {
                    if (_weatherRoofVsSlotMap.TryGetValue((nint)curVs, out var vsSlot))
                    {
                        vsIndex = _rainVs.TryGetValue((nint)curVs, out var vsIdx) ? vsIdx : -1;
                        ObserveRoofDiag(context, roofInfo.PsIndex, vsIndex, drawSlot, roofInfo.RoofSrvSlot);
                        Ssgi.CaptureRoofMapOnRenderThread(context, roofInfo.RoofSrvSlot, roofInfo.MatCbSlot, vsSlot);
                    }
                    else
                    {
                        ObserveRoofDiag(context, roofInfo.PsIndex, vsIndex, drawSlot, roofInfo.RoofSrvSlot);
                    }
                }
                finally
                {
                    curVs->Release();
                }
            }
            else
            {
                ObserveRoofDiag(context, roofInfo.PsIndex, vsIndex, drawSlot, roofInfo.RoofSrvSlot);
            }
        }
    }

    public void ResetHitCounters()
    {
        foreach (var slot in _slotsByHash.Values)
            slot.ResetHits();
    }

    private bool CreateIniParamsResource()
    {
        var desc = new D3D11_TEXTURE1D_DESC
        {
            Width = 8,
            MipLevels = 1,
            ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
            MiscFlags = 0,
        };

        ID3D11Texture1D* tex = null;
        var hr = _device->CreateTexture1D(&desc, null, &tex);
        if (hr.FAILED || tex == null)
        {
            _log.Error($"[SMSM] CreateTexture1D for IniParams failed: 0x{hr.Value:X8}");
            return false;
        }
        _iniParamsTex = tex;

        var srvDesc = new D3D11_SHADER_RESOURCE_VIEW_DESC
        {
            Format = desc.Format,
            ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE1D,
        };
        srvDesc.Anonymous.Texture1D.MostDetailedMip = 0;
        srvDesc.Anonymous.Texture1D.MipLevels = 1;

        ID3D11ShaderResourceView* srv = null;
        hr = _device->CreateShaderResourceView((ID3D11Resource*)tex, &srvDesc, &srv);
        if (hr.FAILED || srv == null)
        {
            _log.Error($"[SMSM] CreateShaderResourceView for IniParams failed: 0x{hr.Value:X8}");
            return false;
        }
        _iniParamsSrv = srv;
        return true;
    }

    private int LoadReplacementShaders(string shaderDirectory)
    {
        var count = 0;
        foreach (var slot in _slotsByHash.Values)
        {
            var path = Path.Combine(shaderDirectory, slot.Spec.ReplacementFileName);
            if (!File.Exists(path))
            {
                _log.Warning($"[SMSM] Missing replacement shader binary: {path}");
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            fixed (byte* pBytes = bytes)
            {
                ID3D11PixelShader* ps = null;
                var hr = _device->CreatePixelShader(pBytes, (nuint)bytes.Length, null, &ps);
                if (hr.FAILED || ps == null)
                {
                    _log.Error($"[SMSM] CreatePixelShader failed for {slot.Spec.ReplacementFileName}: 0x{hr.Value:X8}");
                    continue;
                }

                slot.ReplacementShader = ps;
                _replacementMap[(nint)ps] = slot;
                if (slot.Spec.TargetHash == WeatherRainPs0Hash)
                    RegisterWeatherRoofPixelShader((nint)ps, roofSrvSlot: 0, matCbSlot: 1, index: 0);
                else if (slot.Spec.TargetHash == WeatherRainPs1Hash)
                    RegisterWeatherRoofPixelShader((nint)ps, roofSrvSlot: 1, matCbSlot: 2, index: 1);
                count++;
            }
        }
        return count;
    }

    private void InstallHooks()
    {
        var deviceVtbl = *(void***)_device;
        var createPsAddr = (nint)deviceVtbl[VtblCreatePixelShader];
        _createPsHook = _interop.HookFromAddress<CreatePixelShaderDelegate>(createPsAddr, CreatePixelShaderDetour);
        _createPsHook.Enable();

        var ctxVtbl = *(void***)_immediateContext;
        var psSetShaderAddr = (nint)ctxVtbl[VtblPSSetShader];
        _psSetShaderHook = _interop.HookFromAddress<PSSetShaderDelegate>(psSetShaderAddr, PSSetShaderDetour);
        _psSetShaderHook.Enable();

        var drawIndexedAddr = (nint)ctxVtbl[VtblDrawIndexed];
        _drawIndexedHook = _interop.HookFromAddress<DrawIndexedDelegate>(drawIndexedAddr, DrawIndexedDetour);
        _drawIndexedHook.Enable();
        _hookedDrawAddrs[drawIndexedAddr] = 1;

        var drawAddr = (nint)ctxVtbl[VtblDraw];
        _drawHook = _interop.HookFromAddress<DrawDelegate>(drawAddr, DrawDetour);
        _drawHook.Enable();
        _hookedDrawAddrs[drawAddr] = 1;

        var drawIdxInstAddr = (nint)ctxVtbl[VtblDrawIndexedInstanced];
        _drawIndexedInstancedHook = _interop.HookFromAddress<DrawIndexedInstancedDelegate>(drawIdxInstAddr, DrawIndexedInstancedDetour);
        _drawIndexedInstancedHook.Enable();
        _hookedDrawAddrs[drawIdxInstAddr] = 1;

        var drawInstAddr = (nint)ctxVtbl[VtblDrawInstanced];
        _drawInstancedHook = _interop.HookFromAddress<DrawInstancedDelegate>(drawInstAddr, DrawInstancedDetour);
        _drawInstancedHook.Enable();
        _hookedDrawAddrs[drawInstAddr] = 1;

        // Read-only roof-map diagnostics: observe clears of the native roof render target.
        InstallRoofClearHook();
        // Read-only roof-map producer diagnostics: detect OMSetRenderTargets/Copy* targeting the learned roof resource.
        InstallRoofProducerHooks();
        // Also observe DrawAuto / Draw*Indirect draws while a small-square render target is bound.
        InstallRoofProducerDrawHooks();
        // r18 Route A: hook PSSetShaderResources / RSSetViewports / RSSetScissorRects for the 2048 roof redirect.
        InstallRoofRedirectHooks();

        // Also inspect and hook DX11 Deferred Context vtable if any Draw*/PSSetShader entry differs from Immediate Context.
        ID3D11DeviceContext* tempDeferred = null;
        if (_device->CreateDeferredContext(0, &tempDeferred).SUCCEEDED && tempDeferred != null)
        {
            try
            {
                var defVtbl = *(void***)tempDeferred;
                var defCount = 0;

                var defPsAddr = (nint)defVtbl[VtblPSSetShader];
                if (defPsAddr != psSetShaderAddr)
                {
                    _defPsSetShaderHook = _interop.HookFromAddress<PSSetShaderDelegate>(defPsAddr, DefPSSetShaderDetour);
                    _defPsSetShaderHook.Enable();
                    defCount++;
                }

                var defDrawIdxAddr = (nint)defVtbl[VtblDrawIndexed];
                if (_hookedDrawAddrs.TryAdd(defDrawIdxAddr, 1))
                {
                    _defDrawIndexedHook = _interop.HookFromAddress<DrawIndexedDelegate>(defDrawIdxAddr, DefDrawIndexedDetour);
                    _defDrawIndexedHook.Enable();
                    defCount++;
                }

                var defDrawAddr = (nint)defVtbl[VtblDraw];
                if (_hookedDrawAddrs.TryAdd(defDrawAddr, 1))
                {
                    _defDrawHook = _interop.HookFromAddress<DrawDelegate>(defDrawAddr, DefDrawDetour);
                    _defDrawHook.Enable();
                    defCount++;
                }

                var defDrawIdxInstAddr = (nint)defVtbl[VtblDrawIndexedInstanced];
                if (_hookedDrawAddrs.TryAdd(defDrawIdxInstAddr, 1))
                {
                    _defDrawIndexedInstancedHook = _interop.HookFromAddress<DrawIndexedInstancedDelegate>(defDrawIdxInstAddr, DefDrawIndexedInstancedDetour);
                    _defDrawIndexedInstancedHook.Enable();
                    defCount++;
                }

                var defDrawInstAddr = (nint)defVtbl[VtblDrawInstanced];
                if (_hookedDrawAddrs.TryAdd(defDrawInstAddr, 1))
                {
                    _defDrawInstancedHook = _interop.HookFromAddress<DrawInstancedDelegate>(defDrawInstAddr, DefDrawInstancedDetour);
                    _defDrawInstancedHook.Enable();
                    defCount++;
                }

                _log.Information($"[SMSM] Installed {defCount} distinct DX11 DeferredContext vtable hooks.");
                InstallRoofClearHookForDeferred(tempDeferred);
                InstallRoofProducerHooksForDeferred(tempDeferred);
            }
            finally
            {
                tempDeferred->Release();
            }
        }
    }

    private void EnsureDrawHooksForContext(ID3D11DeviceContext* context)
    {
        if (_shuttingDown || context == null)
            return;

        if (context == _immediateContext)
            EnsureRoofProducerHooksForContext(context);

        var vtbl = *(void***)context;
        var a12 = (nint)vtbl[VtblDrawIndexed];
        var a13 = (nint)vtbl[VtblDraw];
        var a20 = (nint)vtbl[VtblDrawIndexedInstanced];
        var a21 = (nint)vtbl[VtblDrawInstanced];

        if (_hookedDrawAddrs.ContainsKey(a12) &&
            _hookedDrawAddrs.ContainsKey(a13) &&
            _hookedDrawAddrs.ContainsKey(a20) &&
            _hookedDrawAddrs.ContainsKey(a21))
        {
            return;
        }

        lock (_hookInstallLock)
        {
            if (_shuttingDown || _dynamicHooks.Count - _extraSlots.Count(x => x.Value >= 0) >= 24)
                return;

            if (a12 != 0 && _hookedDrawAddrs.TryAdd(a12, 1))
            {
                Hook<DrawIndexedDelegate>? h = null;
                h = _interop.HookFromAddress<DrawIndexedDelegate>(a12, (ctx, ic, sil, bvl) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, 12, ic, 1); TryCaptureVelocityOnBeforeDraw(ctx, 12); OnBeforeDraw(ctx); h!.Original(ctx, ic, sil, bvl); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                h.Enable();
                _dynamicHookDisablers.Add(() => h.Disable());
                _dynamicHooks.Add(h);
                _log.Information($"[SMSM] Dynamically hooked swapped DX11 DrawIndexed variant at 0x{a12:X}");
            }

            if (a13 != 0 && _hookedDrawAddrs.TryAdd(a13, 1))
            {
                Hook<DrawDelegate>? h = null;
                h = _interop.HookFromAddress<DrawDelegate>(a13, (ctx, vc, svl) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, 13, vc, 1); TryCaptureVelocityOnBeforeDraw(ctx, 13); OnBeforeDraw(ctx); DrawRainTrial(h!, ctx, vc, svl); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                h.Enable();
                _dynamicHookDisablers.Add(() => h.Disable());
                _dynamicHooks.Add(h);
                _log.Information($"[SMSM] Dynamically hooked swapped DX11 Draw variant at 0x{a13:X}");
            }

            if (a20 != 0 && _hookedDrawAddrs.TryAdd(a20, 1))
            {
                Hook<DrawIndexedInstancedDelegate>? h = null;
                h = _interop.HookFromAddress<DrawIndexedInstancedDelegate>(a20, (ctx, icpi, ic, sil, bvl, sinst) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, 20, icpi, ic); TryCaptureVelocityOnBeforeDraw(ctx, 20); OnBeforeDraw(ctx); h!.Original(ctx, icpi, ic, sil, bvl, sinst); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                h.Enable();
                _dynamicHookDisablers.Add(() => h.Disable());
                _dynamicHooks.Add(h);
                _log.Information($"[SMSM] Dynamically hooked swapped DX11 DrawIndexedInstanced variant at 0x{a20:X}");
            }

            if (a21 != 0 && _hookedDrawAddrs.TryAdd(a21, 1))
            {
                Hook<DrawInstancedDelegate>? h = null;
                h = _interop.HookFromAddress<DrawInstancedDelegate>(a21, (ctx, vcpi, ic, svl, sinst) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { ObserveRainDraw(ctx, 21, vcpi, ic); TryCaptureVelocityOnBeforeDraw(ctx, 21); OnBeforeDraw(ctx); h!.Original(ctx, vcpi, ic, svl, sinst); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                h.Enable();
                _dynamicHookDisablers.Add(() => h.Disable());
                _dynamicHooks.Add(h);
                _log.Information($"[SMSM] Dynamically hooked swapped DX11 DrawInstanced variant at 0x{a21:X}");
            }
        }
    }

    private HRESULT CreatePixelShaderDetour(
        ID3D11Device* device,
        void* pShaderBytecode,
        nuint bytecodeLength,
        ID3D11ClassLinkage* pClassLinkage,
        ID3D11PixelShader** ppPixelShader)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            var hr = _createPsHook!.Original(device, pShaderBytecode, bytecodeLength, pClassLinkage, ppPixelShader);
            if (!_shuttingDown && hr.SUCCEEDED && ppPixelShader != null && *ppPixelShader != null && pShaderBytecode != null)
            {
                var hash = DxbcInspector.ComputeMigotoHash(pShaderBytecode, bytecodeLength);
                if (_slotsByHash.ContainsKey(hash))
                {
                    TryRegisterOriginalShader(hash, (nint)(*ppPixelShader), "CreatePixelShader");
                    if (hash == WeatherRainPs0Hash)
                        RegisterWeatherRoofPixelShader((nint)(*ppPixelShader), roofSrvSlot: 0, matCbSlot: 1, index: 0);
                    else if (hash == WeatherRainPs1Hash)
                        RegisterWeatherRoofPixelShader((nint)(*ppPixelShader), roofSrvSlot: 1, matCbSlot: 2, index: 1);
                }
            }
            return hr;
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void PSSetShaderDetour(
        ID3D11DeviceContext* context,
        ID3D11PixelShader* pPixelShader,
        ID3D11ClassInstance** ppClassInstances,
        uint numClassInstances)
    {
        if (context == _immediateContext)
            _rainBound = IsRainPsPointer(pPixelShader);
        TrackVelocityShader(context, pPixelShader);
        ObserveRainBind(context, pPixelShader);
        HandlePSSetShader(context, pPixelShader, ppClassInstances, numClassInstances, _psSetShaderHook!.Original);
    }

    private void DefPSSetShaderDetour(
        ID3D11DeviceContext* context,
        ID3D11PixelShader* pPixelShader,
        ID3D11ClassInstance** ppClassInstances,
        uint numClassInstances)
    {
        if (context == _immediateContext)
            _rainBound = IsRainPsPointer(pPixelShader);
        TrackVelocityShader(context, pPixelShader);
        ObserveRainBind(context, pPixelShader);
        HandlePSSetShader(context, pPixelShader, ppClassInstances, numClassInstances, _defPsSetShaderHook!.Original);
    }

    private void HandlePSSetShader(
        ID3D11DeviceContext* context,
        ID3D11PixelShader* pPixelShader,
        ID3D11ClassInstance** ppClassInstances,
        uint numClassInstances,
        PSSetShaderDelegate original)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            var ctxKey = (nint)context;
            _contextPending.TryRemove(ctxKey, out _);

            if (!_shuttingDown &&
                !_bypassAll &&
                pPixelShader != null &&
                _pointerMap.TryGetValue((nint)pPixelShader, out var slot) &&
                slot.ReplacementShader != null)
            {
                if (_paramsDirty)
                    FlushIniParamsOnRenderThread(context);

                if (slot.Spec.EffectGroup == "shadows")
                {
                    EnsureDrawHooksForContext(context);
                    _contextPending[ctxKey] = 1;
                }
                else if (slot.Spec.EffectGroup == "tone")
                {
                    EnsureDrawHooksForContext(context);
                    _contextPending[ctxKey] = 2;
                }

                if (_iniParamsSrv != null)
                {
                    var srv = _iniParamsSrv;
                    context->PSSetShaderResources(IniParamsSlot, 1, &srv);
                }

                slot.RecordHit();
                original(context, slot.ReplacementShader, ppClassInstances, numClassInstances);
                return;
            }

            // If another DX11 plugin/overlay (e.g. AcrylicXIV) saved & restored our replacement shader around its own pass,
            // restore our pending Draw hook state and IniParams SRV so ToneMapping/GBuffer passes are not dropped.
            if (!_shuttingDown &&
                !_bypassAll &&
                pPixelShader != null &&
                _replacementMap.TryGetValue((nint)pPixelShader, out var restoredSlot))
            {
                if (restoredSlot.Spec.EffectGroup == "shadows")
                    _contextPending[ctxKey] = 1;
                else if (restoredSlot.Spec.EffectGroup == "tone")
                    _contextPending[ctxKey] = 2;

                if (_iniParamsSrv != null)
                {
                    var srv = _iniParamsSrv;
                    context->PSSetShaderResources(IniParamsSlot, 1, &srv);
                }
            }
            else if (!_shuttingDown &&
                     !_bypassAll &&
                     pPixelShader != null &&
                     _dirLightObserveSet.ContainsKey((nint)pPixelShader))
            {
                EnsureDrawHooksForContext(context);
                _contextPending[ctxKey] = 1;
            }

            original(context, pPixelShader, ppClassInstances, numClassInstances);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void OnBeforeDraw(ID3D11DeviceContext* context)
    {
        if (_shuttingDown || _bypassAll || context == null)
            return;

        var ctxKey = (nint)context;
        if (!_contextPending.IsEmpty && _contextPending.TryRemove(ctxKey, out var pending))
        {
            var isImmediate = context == _immediateContext;
            if (pending == 2)
            {
                if (isImmediate) Interlocked.Increment(ref _toneExecImmCount);
                else Interlocked.Increment(ref _toneExecDefCount);
                Ssgi.ExecuteAndBindOnRenderThread(context, isImmediate);
                return;
            }

            if (pending == 1)
            {
                Ssgi.CaptureGBufferOnRenderThread(context, isPriorityLighting: true);
                return;
            }
        }

        // Universal G-Buffer capture fallback for indoor scenes where directionallighting does not run.
        if (!Ssgi.CapturedThisFrame)
        {
            Ssgi.CaptureGBufferOnRenderThread(context, isPriorityLighting: false);
        }
    }

    private void DrawIndexedDetour(ID3D11DeviceContext* context, uint indexCount, uint startIndexLocation, int baseVertexLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 12, indexCount, 1);
            TryCaptureVelocityOnBeforeDraw(context, 12);
            OnBeforeDraw(context);
            _drawIndexedHook!.Original(context, indexCount, startIndexLocation, baseVertexLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DrawDetour(ID3D11DeviceContext* context, uint vertexCount, uint startVertexLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 13, vertexCount, 1);
            TryCaptureVelocityOnBeforeDraw(context, 13);
            OnBeforeDraw(context);
            DrawRainTrial(_drawHook!, context, vertexCount, startVertexLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DrawIndexedInstancedDetour(
        ID3D11DeviceContext* context,
        uint indexCountPerInstance,
        uint instanceCount,
        uint startIndexLocation,
        int baseVertexLocation,
        uint startInstanceLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 20, indexCountPerInstance, instanceCount);
            TryCaptureVelocityOnBeforeDraw(context, 20);
            OnBeforeDraw(context);
            _drawIndexedInstancedHook!.Original(context, indexCountPerInstance, instanceCount, startIndexLocation, baseVertexLocation, startInstanceLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DrawInstancedDetour(
        ID3D11DeviceContext* context,
        uint vertexCountPerInstance,
        uint instanceCount,
        uint startVertexLocation,
        uint startInstanceLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 21, vertexCountPerInstance, instanceCount);
            TryCaptureVelocityOnBeforeDraw(context, 21);
            OnBeforeDraw(context);
            _drawInstancedHook!.Original(context, vertexCountPerInstance, instanceCount, startVertexLocation, startInstanceLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DefDrawIndexedDetour(ID3D11DeviceContext* context, uint indexCount, uint startIndexLocation, int baseVertexLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 12, indexCount, 1);
            TryCaptureVelocityOnBeforeDraw(context, 12);
            OnBeforeDraw(context);
            _defDrawIndexedHook!.Original(context, indexCount, startIndexLocation, baseVertexLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DefDrawDetour(ID3D11DeviceContext* context, uint vertexCount, uint startVertexLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 13, vertexCount, 1);
            TryCaptureVelocityOnBeforeDraw(context, 13);
            OnBeforeDraw(context);
            DrawRainTrial(_defDrawHook!, context, vertexCount, startVertexLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DefDrawIndexedInstancedDetour(
        ID3D11DeviceContext* context,
        uint indexCountPerInstance,
        uint instanceCount,
        uint startIndexLocation,
        int baseVertexLocation,
        uint startInstanceLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 20, indexCountPerInstance, instanceCount);
            TryCaptureVelocityOnBeforeDraw(context, 20);
            OnBeforeDraw(context);
            _defDrawIndexedInstancedHook!.Original(context, indexCountPerInstance, instanceCount, startIndexLocation, baseVertexLocation, startInstanceLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void DefDrawInstancedDetour(
        ID3D11DeviceContext* context,
        uint vertexCountPerInstance,
        uint instanceCount,
        uint startVertexLocation,
        uint startInstanceLocation)
    {
        Interlocked.Increment(ref _activeCallbacks);
        try
        {
            ObserveRainDraw(context, 21, vertexCountPerInstance, instanceCount);
            TryCaptureVelocityOnBeforeDraw(context, 21);
            OnBeforeDraw(context);
            _defDrawInstancedHook!.Original(context, vertexCountPerInstance, instanceCount, startVertexLocation, startInstanceLocation);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCallbacks);
        }
    }

    private void FlushIniParamsOnRenderThread(ID3D11DeviceContext* context)
    {
        if (_iniParamsTex == null)
            return;

        IniParamsBuffer snapshot;
        lock (_paramsLock)
        {
            snapshot = _pendingParams;
            _paramsDirty = false;
        }

        // Render-thread safety gate for weather.shpk PS0/PS1 takeover (Row4.Y = NativeRainSuppress).
        // Guarantees zero empty-rain frames when RoofMap is unpaired or when a diagnostic Trial is running.
        if (Ssgi.Trial is { } activeTrial && activeTrial.Alive(Environment.TickCount64))
        {
            snapshot.Row4.Y = activeTrial.Mode switch
            {
                RainTrialMode.Native => 0f,
                RainTrialMode.Hidden => 1f,
                _ => Ssgi.CanSuppressNativeRainNow ? 1f : 0f,
            };
        }
        else if (!Ssgi.CanSuppressNativeRainNow)
        {
            snapshot.Row4.Y = 0f;
        }
        LastFlushedNativeRainSuppress = snapshot.Row4.Y;

        D3D11_MAPPED_SUBRESOURCE mapped;
        var hr = context->Map((ID3D11Resource*)_iniParamsTex, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped);
        if (hr.SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, snapshot);
            context->Unmap((ID3D11Resource*)_iniParamsTex, 0);
        }
    }

    public void Dispose()
    {
        _shuttingDown = true;
        IsInitialized = false;
        try { if (RoofDiagnostics.Draws > 0) _log.Information(RoofDiagnostics.FormatSummary()); } catch { /* ignore */ }

        lock (_hookInstallLock)
        {
            foreach (var disable in _dynamicHookDisablers)
            {
                try { disable(); } catch { /* ignore */ }
            }
        }
        try { _defDrawInstancedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defDrawIndexedInstancedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defDrawHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defDrawIndexedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defPsSetShaderHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defCopySubresourceHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defCopyResourceHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defOmSetRtvHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _defClearRtvHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _roofDrawAutoHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _roofDrawIdxIndirectHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _roofDrawInstIndirectHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _resolveSubresourceHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _copySubresourceHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _copyResourceHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _omSetRtvUavHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _omSetRtvHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _clearRtvHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _psSetSrvHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _rsSetViewportsHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _rsSetScissorHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _drawInstancedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _drawIndexedInstancedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _drawHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _drawIndexedHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _psSetShaderHook?.Disable(); } catch { /* ignore during shutdown */ }
        try { _createPsHook?.Disable(); } catch { /* ignore during shutdown */ }

        // Wait for any in-flight render-thread hook callback to exit before releasing our COM resources.
        var deadline = Environment.TickCount64 + 500;
        while (Volatile.Read(ref _activeCallbacks) > 0 && Environment.TickCount64 < deadline)
            Thread.SpinWait(64);

        lock (_hookInstallLock)
        {
            foreach (var dh in _dynamicHooks)
            {
                try { dh.Dispose(); } catch { /* ignore */ }
            }
            _dynamicHooks.Clear();
            _dynamicHookDisablers.Clear();
            _hookedDrawAddrs.Clear();
            _hookedRoofBindAddrs.Clear();
            _hookedRoofClearAddrs.Clear();
            _hookedRoofCopyAddrs.Clear();
            _hookedRoofDrawAddrs.Clear();
        }
        try { _defDrawInstancedHook?.Dispose(); } catch { /* ignore */ }
        try { _defDrawIndexedInstancedHook?.Dispose(); } catch { /* ignore */ }
        try { _defDrawHook?.Dispose(); } catch { /* ignore */ }
        try { _defDrawIndexedHook?.Dispose(); } catch { /* ignore */ }
        try { _defPsSetShaderHook?.Dispose(); } catch { /* ignore */ }
        try { _defCopySubresourceHook?.Dispose(); } catch { /* ignore */ }
        try { _defCopyResourceHook?.Dispose(); } catch { /* ignore */ }
        try { _defOmSetRtvHook?.Dispose(); } catch { /* ignore */ }
        try { _defClearRtvHook?.Dispose(); } catch { /* ignore */ }
        try { _roofDrawAutoHook?.Dispose(); } catch { /* ignore */ }
        try { _roofDrawIdxIndirectHook?.Dispose(); } catch { /* ignore */ }
        try { _roofDrawInstIndirectHook?.Dispose(); } catch { /* ignore */ }
        _roofDrawAutoHook = null;
        _roofDrawIdxIndirectHook = null;
        _roofDrawInstIndirectHook = null;
        try { _resolveSubresourceHook?.Dispose(); } catch { /* ignore */ }
        try { _copySubresourceHook?.Dispose(); } catch { /* ignore */ }
        try { _copyResourceHook?.Dispose(); } catch { /* ignore */ }
        try { _omSetRtvUavHook?.Dispose(); } catch { /* ignore */ }
        try { _omSetRtvHook?.Dispose(); } catch { /* ignore */ }
        try { _clearRtvHook?.Dispose(); } catch { /* ignore */ }
        _defCopySubresourceHook = null;
        _defCopyResourceHook = null;
        _defOmSetRtvHook = null;
        DisposeRoofRedirectHooks();
        _resolveSubresourceHook = null;
        _copySubresourceHook = null;
        _copyResourceHook = null;
        _omSetRtvUavHook = null;
        _omSetRtvHook = null;
        _defClearRtvHook = null;
        _clearRtvHook = null;
        try { _drawInstancedHook?.Dispose(); } catch { /* ignore */ }
        try { _drawIndexedInstancedHook?.Dispose(); } catch { /* ignore */ }
        try { _drawHook?.Dispose(); } catch { /* ignore */ }
        try { _drawIndexedHook?.Dispose(); } catch { /* ignore */ }
        try { _psSetShaderHook?.Dispose(); } catch { /* ignore */ }
        try { _createPsHook?.Dispose(); } catch { /* ignore */ }
        _defDrawInstancedHook = null;
        _defDrawIndexedInstancedHook = null;
        _defDrawHook = null;
        _defDrawIndexedHook = null;
        _defPsSetShaderHook = null;
        _drawInstancedHook = null;
        _drawIndexedInstancedHook = null;
        _drawHook = null;
        _drawIndexedHook = null;
        _psSetShaderHook = null;
        _createPsHook = null;

        if (Volatile.Read(ref _activeCallbacks) == 0)
        {
            ReleaseRainBlend();
            ReleaseEngineData();
            ReleaseRoofRedirectResources();
        }
        Ssgi.Dispose();

        _pointerMap.Clear();
        _replacementMap.Clear();
        _gbufferTriggerPointers.Clear();
        _contextPending.Clear();

        foreach (var slot in _slotsByHash.Values)
        {
            if (slot.ReplacementShader != null)
            {
                slot.ReplacementShader->Release();
                slot.ReplacementShader = null;
            }
        }

        if (_iniParamsSrv != null)
        {
            _iniParamsSrv->Release();
            _iniParamsSrv = null;
        }

        if (_iniParamsTex != null)
        {
            _iniParamsTex->Release();
            _iniParamsTex = null;
        }
    }
}
