using System.Runtime.InteropServices;
using Dalamud.Hooking;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

/// <summary>
/// r18 Route A: native roof-map high-resolution redirect.
/// The game's roof map is a 256x256 B8G8R8A8_UNORM target cleared to white every rainy frame and written
/// by four producer draws (river / water / bg / terrain shpk, viewport 256x256, ONE+ONE/MIN blend).
/// When enabled, a self-built 2048x2048 R16G16_UNORM target is bound in place of the native roof RTV0
/// for those producer draws (16-bit UNORM keeps full 16-bit logit height precision with hardware [0,1] clamping),
/// the producer viewport/scissor is scaled 8x, the per-frame native clear is
/// mirrored onto the high-resolution target, and the native roof SRV is swapped to the 2048 SRV for
/// consumers (weather.shpk rain sampling and the studio roof-map capture). The native 256x256 target keeps
/// being cleared and stays available as compatibility fallback.
/// </summary>
public sealed unsafe partial class Dx11ShaderHook
{
    private ID3D11Texture2D* _roofHiResTex;
    private ID3D11RenderTargetView* _roofHiResRtv;
    private ID3D11ShaderResourceView* _roofHiResSrv;
    private volatile bool _roofRedirectEnabled;
    private bool _roofRedirectActive;
    private bool _roofClearedSinceConsume;
    private int _roofRedirectLogCount;
    private int _roofNativeW;
    private int _roofNativeH;
    private bool _roofHasLastVp;
    private int _roofLastVpCount;
    private readonly D3D11_VIEWPORT[] _roofLastVp = new D3D11_VIEWPORT[16];
    private bool _roofVpAppliedScaled;
    private bool _roofHasLastScissor;
    private int _roofLastScissorCount;
    private readonly RECT[] _roofLastScissor = new RECT[16];
    private bool _roofScissorAppliedScaled;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, nint> _roofSrvResourceCache = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<nint, byte> _hookedRoofRedirectAddrs = new();
    private Hook<PSSetShaderResourcesDelegate>? _psSetSrvHook;
    private Hook<RSSetViewportsDelegate>? _rsSetViewportsHook;
    private Hook<RSSetScissorRectsDelegate>? _rsSetScissorHook;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void PSSetShaderResourcesDelegate(
        ID3D11DeviceContext* context,
        uint startSlot,
        uint numViews,
        ID3D11ShaderResourceView** ppShaderResourceViews);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void RSSetViewportsDelegate(
        ID3D11DeviceContext* context,
        uint numViewports,
        D3D11_VIEWPORT* pViewports);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void RSSetScissorRectsDelegate(
        ID3D11DeviceContext* context,
        uint numRects,
        RECT* pRects);

    public void SetRoofHiResRedirect(bool enabled)
    {
        if (enabled && !_roofRedirectEnabled)
            _roofClearedSinceConsume = false;
        _roofRedirectEnabled = enabled;
    }

    public bool RoofHiResRedirectReady => _roofHiResRtv != null && _roofHiResSrv != null;

    private bool EnsureRoofRedirectResources()
    {
        if (_roofHiResTex != null && _roofHiResRtv != null && _roofHiResSrv != null)
            return true;
        if (_device == null || _immediateContext == null)
            return false;
        try
        {
            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = RoofRedirectPlan.HiResSize,
                Height = RoofRedirectPlan.HiResSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE),
                CPUAccessFlags = 0,
                MiscFlags = 0,
            };
            ID3D11Texture2D* tex = null;
            var hr = _device->CreateTexture2D(&desc, null, &tex);
            if (hr.FAILED || tex == null)
            {
                _log.Error($"[SMSM] RoofRedirect CreateTexture2D {RoofRedirectPlan.HiResSize}x{RoofRedirectPlan.HiResSize} failed: 0x{hr.Value:X8}");
                return false;
            }
            ID3D11RenderTargetView* rtv = null;
            hr = _device->CreateRenderTargetView((ID3D11Resource*)tex, null, &rtv);
            if (hr.FAILED || rtv == null)
            {
                tex->Release();
                _log.Error($"[SMSM] RoofRedirect CreateRenderTargetView failed: 0x{hr.Value:X8}");
                return false;
            }
            ID3D11ShaderResourceView* srv = null;
            hr = _device->CreateShaderResourceView((ID3D11Resource*)tex, null, &srv);
            if (hr.FAILED || srv == null)
            {
                rtv->Release();
                tex->Release();
                _log.Error($"[SMSM] RoofRedirect CreateShaderResourceView failed: 0x{hr.Value:X8}");
                return false;
            }
            _roofHiResTex = tex;
            _roofHiResRtv = rtv;
            _roofHiResSrv = srv;
            // White = open sky, matching the native per-frame clear color.
            var clear = stackalloc float[4] { 1f, 1f, 1f, 1f };
            _immediateContext->ClearRenderTargetView(rtv, clear);
            _roofClearedSinceConsume = true;
            RoofDiagnostics.NoteRoofResource((nint)tex);
            _log.Information($"[SMSM] RoofRedirect ready {RoofRedirectPlan.HiResSize}x{RoofRedirectPlan.HiResSize} {RoofRedirectPlan.HiResFormatName} tex=0x{(nint)tex:X} rtv=0x{(nint)rtv:X} srv=0x{(nint)srv:X}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "[SMSM] RoofRedirect resource creation failed");
            return false;
        }
    }

    private void InstallRoofRedirectHooks()
    {
        try
        {
            var vtbl = *(void***)_immediateContext;
            TryHookRoofRedirectSlot(vtbl, VtblPSSetShaderResources);
            TryHookRoofRedirectSlot(vtbl, VtblRSSetViewports);
            TryHookRoofRedirectSlot(vtbl, VtblRSSetScissorRects);
        }
        catch { /* redirect hooks must never break startup */ }
    }

    private void TryHookRoofRedirectSlot(void** vtbl, int slot)
    {
        if (vtbl == null) return;
        var addr = (nint)vtbl[slot];
        if (addr == 0 || _hookedRoofRedirectAddrs.ContainsKey(addr) || _hookedRoofRedirectAddrs.Count >= 8)
            return;
        lock (_hookInstallLock)
        {
            if (_hookedRoofRedirectAddrs.ContainsKey(addr) || !_hookedRoofRedirectAddrs.TryAdd(addr, 1))
                return;
            if (slot == VtblPSSetShaderResources)
            {
                Hook<PSSetShaderResourcesDelegate>? hook = null;
                hook = _interop.HookFromAddress<PSSetShaderResourcesDelegate>(addr, (ctx, startSlot, numViews, ppSrvs) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { PassRoofShaderResources(hook!.Original, ctx, startSlot, numViews, ppSrvs); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                hook.Enable();
                if (_psSetSrvHook == null) _psSetSrvHook = hook;
                else { _dynamicHookDisablers.Add(() => hook.Disable()); _dynamicHooks.Add(hook); }
            }
            else if (slot == VtblRSSetViewports)
            {
                Hook<RSSetViewportsDelegate>? hook = null;
                hook = _interop.HookFromAddress<RSSetViewportsDelegate>(addr, (ctx, numViewports, pViewports) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { PassRoofViewports(hook!.Original, ctx, numViewports, pViewports); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                hook.Enable();
                if (_rsSetViewportsHook == null) _rsSetViewportsHook = hook;
                else { _dynamicHookDisablers.Add(() => hook.Disable()); _dynamicHooks.Add(hook); }
            }
            else if (slot == VtblRSSetScissorRects)
            {
                Hook<RSSetScissorRectsDelegate>? hook = null;
                hook = _interop.HookFromAddress<RSSetScissorRectsDelegate>(addr, (ctx, numRects, pRects) =>
                {
                    Interlocked.Increment(ref _activeCallbacks);
                    try { PassRoofScissorRects(hook!.Original, ctx, numRects, pRects); }
                    finally { Interlocked.Decrement(ref _activeCallbacks); }
                });
                hook.Enable();
                if (_rsSetScissorHook == null) _rsSetScissorHook = hook;
                else { _dynamicHookDisablers.Add(() => hook.Disable()); _dynamicHooks.Add(hook); }
            }
        }
    }

    // Decides whether the native roof RTV0 bind is replaced by the 2048x2048 target.
    private bool TryRedirectRoofRtv(ID3D11DeviceContext* ctx, ID3D11RenderTargetView* rtv0, out int nativeW, out int nativeH)
    {
        nativeW = 0;
        nativeH = 0;
        if (_shuttingDown || !_roofRedirectEnabled || ctx != _immediateContext || _roofHiResRtv == null || rtv0 == null)
            return false;
        if (!GpuTargetSet.TryGetRtvInfo(rtv0, out var w, out var h, out _, out var res, out _))
            return false;
        if (!RoofRedirectPlan.ShouldRedirect(true, true, _roofHiResRtv != null, RoofDiagnostics.IsRoofTargetResource(res), (int)w, (int)h))
            return false;
        nativeW = (int)w;
        nativeH = (int)h;
        return true;
    }

    // Called from the OMSetRenderTargets / AndUAV hooks: substitutes RTV0 for roof-producer binds and
    // keeps the redirect state (and scaled viewport/scissor) in sync with the active render target.
    private void HandleRoofOmSetRenderTargets(
        OMSetRenderTargetsDelegate original,
        ID3D11DeviceContext* ctx,
        uint numViews,
        ID3D11RenderTargetView** ppRtvs,
        ID3D11DepthStencilView* dsv,
        string kind)
    {
        if (_shuttingDown || ctx == null)
        {
            original(ctx, numViews, ppRtvs, dsv);
            return;
        }
        if (numViews == 0 || ppRtvs == null)
        {
            if (ctx == _immediateContext) SetRoofRedirectActive(ctx, false);
            original(ctx, numViews, ppRtvs, dsv);
            return;
        }
        if (ctx == _immediateContext)
            EnsureRoofProducerHooksForContext(ctx);
        OnRoofRtvBind(ctx, ppRtvs[0], kind);
        if (numViews <= 8 && TryRedirectRoofRtv(ctx, ppRtvs[0], out var nativeW, out var nativeH))
        {
            EnsureDrawHooksForContext(ctx);
            _roofNativeW = nativeW;
            _roofNativeH = nativeH;
            var count = (int)numViews;
            ID3D11RenderTargetView** buf = stackalloc ID3D11RenderTargetView*[count];
            for (int i = 0; i < count; i++) buf[i] = ppRtvs[i];
            buf[0] = _roofHiResRtv;
            SetRoofRedirectActive(ctx, true);
            RoofDiagnostics.NoteRedirectBind();
            original(ctx, numViews, buf, dsv);
            return;
        }
        SetRoofRedirectActive(ctx, false);
        original(ctx, numViews, ppRtvs, dsv);
    }

    private void HandleRoofOmSetRenderTargetsAndUav(
        OMSetRenderTargetsAndUavDelegate original,
        ID3D11DeviceContext* ctx,
        uint numViews,
        ID3D11RenderTargetView** ppRtvs,
        ID3D11DepthStencilView* dsv,
        uint uavStartSlot,
        uint numUavs,
        ID3D11UnorderedAccessView** ppUavs,
        uint* pUavInitialCounts)
    {
        if (_shuttingDown || ctx == null || numViews == 0xFFFFFFFFu)
        {
            original(ctx, numViews, ppRtvs, dsv, uavStartSlot, numUavs, ppUavs, pUavInitialCounts);
            return;
        }
        if (numViews == 0 || ppRtvs == null)
        {
            if (ctx == _immediateContext) SetRoofRedirectActive(ctx, false);
            original(ctx, numViews, ppRtvs, dsv, uavStartSlot, numUavs, ppUavs, pUavInitialCounts);
            return;
        }
        if (ctx == _immediateContext)
            EnsureRoofProducerHooksForContext(ctx);
        OnRoofRtvBind(ctx, ppRtvs[0], "OMSetRenderTargetsAndUAV");
        if (numViews <= 8 && TryRedirectRoofRtv(ctx, ppRtvs[0], out var nativeW, out var nativeH))
        {
            EnsureDrawHooksForContext(ctx);
            _roofNativeW = nativeW;
            _roofNativeH = nativeH;
            var count = (int)numViews;
            ID3D11RenderTargetView** buf = stackalloc ID3D11RenderTargetView*[count];
            for (int i = 0; i < count; i++) buf[i] = ppRtvs[i];
            buf[0] = _roofHiResRtv;
            SetRoofRedirectActive(ctx, true);
            RoofDiagnostics.NoteRedirectBind();
            original(ctx, numViews, buf, dsv, uavStartSlot, numUavs, ppUavs, pUavInitialCounts);
            return;
        }
        SetRoofRedirectActive(ctx, false);
        original(ctx, numViews, ppRtvs, dsv, uavStartSlot, numUavs, ppUavs, pUavInitialCounts);
    }

    private void SetRoofRedirectActive(ID3D11DeviceContext* ctx, bool active)
    {
        if (ctx != _immediateContext || active == _roofRedirectActive)
            return;
        _roofRedirectActive = active;
        // Re-apply the last viewport/scissor the game set: activation scales it to the 2048 target,
        // deactivation restores the unscaled state for whatever render target comes next.
        ApplyRoofViewport(active);
        ApplyRoofScissor(active);
        RoofDiagnostics.NoteRedirectActivation(active);
        // The roof pass toggles active/inactive every frame; log only the first few transitions.
        if (_roofRedirectLogCount < 4)
        {
            _roofRedirectLogCount++;
            _log.Information($"[SMSM] RoofRedirect {(active ? "active" : "inactive")} native={_roofNativeW}x{_roofNativeH} hiRes={RoofRedirectPlan.HiResSize}x{RoofRedirectPlan.HiResSize}");
        }
    }

    // Mirrors the per-frame native roof clear onto the 2048 target (native target keeps being cleared).
    private void MirrorRoofClearToHiRes(ClearRenderTargetViewDelegate original, ID3D11DeviceContext* ctx, ID3D11RenderTargetView* rtv, float* color)
    {
        if (_shuttingDown || !_roofRedirectEnabled || _roofHiResRtv == null || rtv == null || color == null)
            return;
        if (ctx != _immediateContext || rtv == _roofHiResRtv)
            return;
        try
        {
            if (!GpuTargetSet.TryGetRtvInfo(rtv, out _, out _, out _, out var res, out _))
                return;
            if (!RoofDiagnostics.IsRoofTargetResource(res))
                return;
            original(ctx, _roofHiResRtv, color);
            _roofClearedSinceConsume = true;
            RoofDiagnostics.NoteRedirectClear();
        }
        catch { /* redirect must never disturb rendering */ }
    }

    // Self-healing fallback: if a redirected producer draw runs after a previous frame consumed the 2048 map
    // without an intervening native ClearRenderTargetView mirror, clear the 2048 RTV to white (open sky) first
    // so ONE+ONE/MIN blend can never permanently ratchet stale heights across frames.
    private void EnsureHiResRoofClearedBeforeProducerDraw(ID3D11DeviceContext* ctx)
    {
        if (_shuttingDown || !RoofRedirectPlan.NeedsSelfHealingClear(
                _roofRedirectEnabled, _roofRedirectActive, ctx == _immediateContext, _roofHiResRtv != null, _roofClearedSinceConsume))
            return;
        try
        {
            var white = stackalloc float[4] { 1f, 1f, 1f, 1f };
            // Dispatch through ctx's active vtable variant (both ObserveRoofClear & MirrorRoofClearToHiRes ignore _roofHiResRtv).
            ctx->ClearRenderTargetView(_roofHiResRtv, white);
            _roofClearedSinceConsume = true;
            RoofDiagnostics.NoteRedirectFallbackClear();
        }
        catch { /* redirect must never disturb rendering */ }
    }

    private void PassRoofViewports(RSSetViewportsDelegate original, ID3D11DeviceContext* ctx, uint numViewports, D3D11_VIEWPORT* pViewports)
    {
        if (_shuttingDown || ctx != _immediateContext || pViewports == null || numViewports == 0 || numViewports > 16)
        {
            original(ctx, numViewports, pViewports);
            return;
        }
        var count = (int)numViewports;
        for (int i = 0; i < count; i++) _roofLastVp[i] = pViewports[i];
        _roofLastVpCount = count;
        _roofHasLastVp = true;
        if (_roofRedirectActive && _roofNativeW > 0 && _roofNativeH > 0)
        {
            D3D11_VIEWPORT* scaled = stackalloc D3D11_VIEWPORT[count];
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                var vp = pViewports[i];
                if (RoofRedirectPlan.TryScaleViewport(new RoofVpRect(vp.TopLeftX, vp.TopLeftY, vp.Width, vp.Height), _roofNativeW, _roofNativeH, out var s))
                {
                    vp.TopLeftX = s.X;
                    vp.TopLeftY = s.Y;
                    vp.Width = s.Width;
                    vp.Height = s.Height;
                    any = true;
                }
                scaled[i] = vp;
            }
            if (any)
            {
                _roofVpAppliedScaled = true;
                RoofDiagnostics.NoteRedirectViewport();
                original(ctx, numViewports, scaled);
                return;
            }
            _roofVpAppliedScaled = false;
        }
        original(ctx, numViewports, pViewports);
    }

    private void ApplyRoofViewport(bool scaled)
    {
        if (!_roofHasLastVp || _roofLastVpCount <= 0 || _rsSetViewportsHook == null)
            return;
        if (!scaled && !_roofVpAppliedScaled)
            return;
        D3D11_VIEWPORT* buf = stackalloc D3D11_VIEWPORT[_roofLastVpCount];
        bool any = false;
        for (int i = 0; i < _roofLastVpCount; i++)
        {
            var vp = _roofLastVp[i];
            if (scaled && RoofRedirectPlan.TryScaleViewport(new RoofVpRect(vp.TopLeftX, vp.TopLeftY, vp.Width, vp.Height), _roofNativeW, _roofNativeH, out var s))
            {
                vp.TopLeftX = s.X;
                vp.TopLeftY = s.Y;
                vp.Width = s.Width;
                vp.Height = s.Height;
                any = true;
            }
            buf[i] = vp;
        }
        if (scaled && !any)
            return;
        _rsSetViewportsHook.Original(_immediateContext, (uint)_roofLastVpCount, buf);
        _roofVpAppliedScaled = scaled && any;
    }

    private void PassRoofScissorRects(RSSetScissorRectsDelegate original, ID3D11DeviceContext* ctx, uint numRects, RECT* pRects)
    {
        if (_shuttingDown || ctx != _immediateContext || pRects == null || numRects == 0 || numRects > 16)
        {
            original(ctx, numRects, pRects);
            return;
        }
        var count = (int)numRects;
        for (int i = 0; i < count; i++) _roofLastScissor[i] = pRects[i];
        _roofLastScissorCount = count;
        _roofHasLastScissor = true;
        if (_roofRedirectActive && _roofNativeW > 0 && _roofNativeH > 0)
        {
            RECT* scaled = stackalloc RECT[count];
            bool any = false;
            for (int i = 0; i < count; i++)
            {
                var r = pRects[i];
                if (RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(r.left, r.top, r.right, r.bottom), _roofNativeW, _roofNativeH, out var s))
                {
                    r.left = s.Left;
                    r.top = s.Top;
                    r.right = s.Right;
                    r.bottom = s.Bottom;
                    any = true;
                }
                scaled[i] = r;
            }
            if (any)
            {
                _roofScissorAppliedScaled = true;
                RoofDiagnostics.NoteRedirectScissor();
                original(ctx, numRects, scaled);
                return;
            }
            _roofScissorAppliedScaled = false;
        }
        original(ctx, numRects, pRects);
    }

    private void ApplyRoofScissor(bool scaled)
    {
        if (!_roofHasLastScissor || _roofLastScissorCount <= 0 || _rsSetScissorHook == null)
            return;
        if (!scaled && !_roofScissorAppliedScaled)
            return;
        RECT* buf = stackalloc RECT[_roofLastScissorCount];
        bool any = false;
        for (int i = 0; i < _roofLastScissorCount; i++)
        {
            var r = _roofLastScissor[i];
            if (scaled && RoofRedirectPlan.TryScaleScissor(new RoofScissorRect(r.left, r.top, r.right, r.bottom), _roofNativeW, _roofNativeH, out var s))
            {
                r.left = s.Left;
                r.top = s.Top;
                r.right = s.Right;
                r.bottom = s.Bottom;
                any = true;
            }
            buf[i] = r;
        }
        if (scaled && !any)
            return;
        _rsSetScissorHook.Original(_immediateContext, (uint)_roofLastScissorCount, buf);
        _roofScissorAppliedScaled = scaled && any;
    }

    private bool IsRoofShaderResource(ID3D11ShaderResourceView* srv)
    {
        var key = (nint)srv;
        if (_roofSrvResourceCache.TryGetValue(key, out var res))
            return RoofDiagnostics.IsRoofTargetResource(res);
        if (!GpuTargetSet.TryGetSrvInfo(srv, out _, out _, out _, out var resource) || resource == 0)
            return false;
        if (_roofSrvResourceCache.Count < 4096)
            _roofSrvResourceCache[key] = resource;
        return RoofDiagnostics.IsRoofTargetResource(resource);
    }

    // Replaces the native 256x256 roof-map SRV with the 2048 SRV on pixel-shader binds so weather.shpk
    // (and the studio roof-map capture that reads back the bound PS SRV) consume the high-resolution map.
    private void PassRoofShaderResources(
        PSSetShaderResourcesDelegate original,
        ID3D11DeviceContext* ctx,
        uint startSlot,
        uint numViews,
        ID3D11ShaderResourceView** ppSrvs)
    {
        if (_shuttingDown || ctx != _immediateContext || ppSrvs == null || numViews == 0 || _roofHiResSrv == null ||
            !_roofRedirectEnabled || _roofRedirectActive)
        {
            original(ctx, startSlot, numViews, ppSrvs);
            return;
        }
        const int Chunk = 16;
        ID3D11ShaderResourceView** buf = stackalloc ID3D11ShaderResourceView*[Chunk];
        uint done = 0;
        while (done < numViews)
        {
            var n = Math.Min((uint)Chunk, numViews - done);
            bool swapped = false;
            for (uint i = 0; i < n; i++)
            {
                var srv = ppSrvs[done + i];
                var rep = srv;
                if (srv != null && srv != _roofHiResSrv && IsRoofShaderResource(srv) &&
                    RoofRedirectPlan.ShouldSwapRoofSrv(true, false, true, false))
                {
                    rep = _roofHiResSrv;
                    swapped = true;
                }
                buf[i] = rep;
            }
            if (swapped)
            {
                _roofClearedSinceConsume = false;
                RoofDiagnostics.NoteRedirectSrv();
            }
            original(ctx, startSlot + done, n, buf);
            done += n;
        }
    }

    private void DisposeRoofRedirectHooks()
    {
        try { _psSetSrvHook?.Dispose(); } catch { /* ignore during shutdown */ }
        try { _rsSetViewportsHook?.Dispose(); } catch { /* ignore during shutdown */ }
        try { _rsSetScissorHook?.Dispose(); } catch { /* ignore during shutdown */ }
        _psSetSrvHook = null;
        _rsSetViewportsHook = null;
        _rsSetScissorHook = null;
    }

    private void ReleaseRoofRedirectResources()
    {
        _roofRedirectActive = false;
        _roofClearedSinceConsume = false;
        if (_roofHiResSrv != null) { _roofHiResSrv->Release(); _roofHiResSrv = null; }
        if (_roofHiResRtv != null) { _roofHiResRtv->Release(); _roofHiResRtv = null; }
        if (_roofHiResTex != null) { _roofHiResTex->Release(); _roofHiResTex = null; }
        _roofSrvResourceCache.Clear();
        _hookedRoofRedirectAddrs.Clear();
    }
}
