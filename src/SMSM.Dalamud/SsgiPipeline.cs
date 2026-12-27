using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace SMSM.Dalamud;

/// <summary>
/// Unified DX11 Compute Shader & Post-FX pipeline for SMSM r12:
/// - Pass A: 3D Virtual Studio Lighting (Soft Fill + Rim Light) & 3D Depth/Height Atmosphere Fog (t124)
/// - Pass B: Full-Res Physical Cinema DoF (64-tap + 5x5 CoC Tent Filter + Click-to-Focus) (t122)
/// - Pass C: Half-Res 3D View-Space SSGI + Contact SSAO + 5x5 Bilateral Blur (t121)
/// - Pass D: Quarter-Res Physical Cinema Bloom + Anamorphic Horizontal Flare (t123)
/// - Film Grading Constant Buffer (b12) + Non-Stalling 3-Frame Ring DX11 GPU Timestamp Profiler
/// </summary>
public sealed unsafe class SsgiPipeline : IDisposable
{
    private const uint SsgiSrvSlot = 121;
    private const uint CinemaDofSrvSlot = 122;
    private const uint CinemaBloomSrvSlot = 123;
    private const uint StudioFxSrvSlot = 124;
    private const uint SsrSrvSlot = 126;
    private const uint LutSrvSlot = 127;
    private const uint FilmCbSlot = 12;
    private const int QueryRingSize = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SsgiParamsCb
    {
        public float InvHalfW, InvHalfH, RadiusPx, MaxDistance;
        public float BounceIntensity, AoIntensity;
        public uint FrameIndex;
        public float Thickness;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurParamsCb
    {
        public float InvW, InvH, TemporalBlend, HasHistory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CinemaDofParamsCb
    {
        public float InvFullW, InvFullH, FocusDistance, ApertureScale;
        public float MaxRadiusPx, Blades, RotationRad, HighlightBoost;
        public float CatsEye, RimBubble, ChromaticAb, AutoFocus;
        public float FocusX, FocusY, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StudioAtmoParamsCb
    {
        public float InvFullW, InvFullH, FillEnable, FillIntensity;
        public Vector3 FillColor;
        public float FillMaxDist;
        public float RimEnable, RimIntensity, RimPower, RimAzimuthRad;
        public Vector3 RimColor;
        public float RimMaxDist;
        public float FogEnable, FogDensity, FogStartDist, FogMaxOpacity;
        public Vector3 FogColor;
        public float FogHeightFalloff;
        public Vector3 AnchorWorldPos;
        public float UseWorldAnchor;
        public Vector3 WorldRimDir;
        public float UseWorldRimDir;
        public Vector3 SunWorldDir;
        public float ContactShadowInt;
        public Vector4 RigLight0PosRad;
        public Vector4 RigLight0ColInt;
        public Vector4 RigLight1PosRad;
        public Vector4 RigLight1ColInt;
        public Vector4 RigLight2PosRad;
        public Vector4 RigLight2ColInt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BloomParamsCb
    {
        public float InvQuarterW, InvQuarterH, Threshold, SoftKnee;
        public float BloomIntensity, BloomRadius, AnamorphicStrength, AnamorphicTintR;
        public float AnamorphicTintG, AnamorphicTintB, HalationStrength, GodRayIntensity;
        public float SunScreenU, SunScreenV, SunVisibility, HasDepthTex;
        public Vector3 GodRayColor;
        public float Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SsrParamsCb
    {
        public float InvHalfW, InvHalfH, Wetness, MaxDistance;
        public float Thickness, GroundOnly, FresnelPower, PuddleScale;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilmGradingCb
    {
        public float BloomEnable, StudioFxEnable, ColorTemp, ColorTint;
        public float Saturation, Contrast, Vignette, FilmGrain;
        public Vector3 ShadowTint;
        public float SplitStrength;
        public Vector3 HighlightTint;
        public float FrameSeed;
        public float SsrEnable, SsrStrength, LutEnable, LutIntensity;
        public float SplitCompareX, LetterboxHeight, Pad1, Pad2;
    }

    private struct GpuTimerFrame
    {
        public ID3D11Query* Disjoint;
        public ID3D11Query* TsStart;
        public ID3D11Query* TsAfterStudio;
        public ID3D11Query* TsAfterDof;
        public ID3D11Query* TsAfterSsgi;
        public ID3D11Query* TsAfterBloom;
        public bool Issued;
    }

    private readonly IPluginLog _log;
    private ID3D11Device* _device;

    private ID3D11ComputeShader* _computeCs;
    private ID3D11ComputeShader* _blurCs;
    private ID3D11ComputeShader* _dofCs;
    private ID3D11ComputeShader* _dofTentCs;
    private ID3D11ComputeShader* _studioCs;
    private ID3D11ComputeShader* _bloomCs;
    private ID3D11ComputeShader* _ssrCs;

    private ID3D11SamplerState* _linearClampSampler;
    private ID3D11Buffer* _ssgiParamsCb;
    private ID3D11Buffer* _blurParamsCb;
    private ID3D11Buffer* _dofParamsCb;
    private ID3D11Buffer* _dofTentCb;
    private ID3D11Buffer* _studioParamsCb;
    private ID3D11Buffer* _bloomParamsCb;
    private ID3D11Buffer* _ssrParamsCb;
    private ID3D11Buffer* _filmCb;

    // 1x1 neutral fallback texture (0, 0, 0, 0).
    private ID3D11Texture2D* _fallbackTex;
    private ID3D11ShaderResourceView* _fallbackSrv;

    // Half-res ping-pong + temporal history targets for SSGI.
    private uint _halfWidth, _halfHeight;
    private ID3D11Texture2D* _rawTex, _blurTex, _historyTex;
    private ID3D11UnorderedAccessView* _rawUav, _blurUav;
    private ID3D11ShaderResourceView* _rawSrv, _blurSrv, _historySrv;
    private readonly TemporalHistoryTracker _historyTracker = new();

    // Full-res ping-pong targets for Compute Cinema DoF + Tent.
    private uint _dofWidth, _dofHeight;
    private ID3D11Texture2D* _dofTex, _dofSmoothTex;
    private ID3D11UnorderedAccessView* _dofUav, _dofSmoothUav;
    private ID3D11ShaderResourceView* _dofSrv, _dofSmoothSrv;

    // Full-res target for 3D Studio Light & Depth Fog.
    private uint _studioWidth, _studioHeight;
    private ID3D11Texture2D* _studioTex;
    private ID3D11UnorderedAccessView* _studioUav;
    private ID3D11ShaderResourceView* _studioSrv;

    // Quarter-res target for Physical Cinema Bloom + Anamorphic Flare.
    private uint _bloomWidth, _bloomHeight;
    private ID3D11Texture2D* _bloomTex;
    private ID3D11UnorderedAccessView* _bloomUav;
    private ID3D11ShaderResourceView* _bloomSrv;

    // Half-res target for Compute SSR & Rain Wet Ground.
    private uint _ssrWidth, _ssrHeight;
    private ID3D11Texture2D* _ssrTex;
    private ID3D11UnorderedAccessView* _ssrUav;
    private ID3D11ShaderResourceView* _ssrSrv;

    // 3D .cube LUT Texture3D + SRV (t127).
    private readonly object _lutLock = new();
    private ID3D11Texture3D* _lutTex;
    private ID3D11ShaderResourceView* _lutSrv;
    public string LoadedLutName { get; private set; } = "未加载";
    public bool HasLoadedLut => _lutSrv != null;

    // Live per-frame G-Buffer & snapshotted camera buffer captured once per frame.
    private ID3D11ShaderResourceView* _capturedDepthSrv;
    private ID3D11ShaderResourceView* _capturedNormalSrv;
    private ID3D11Buffer* _cameraSnapshotCb;
    private ID3D11Buffer* _prevCameraSnapshotCb;
    private uint _cameraSnapshotSize;
    private volatile bool _capturedThisFrame;
    private volatile bool _capturedPriorityThisFrame;
    private int _gbufferMissedFrames;
    private uint _captureSeq;
    private bool _hasFrameworkCameraPose;
    private CameraPoseSample _lastFrameworkCameraPose;

    // Non-stalling 3-frame ring GPU timestamp queries.
    private readonly GpuTimerFrame[] _timerRing = new GpuTimerFrame[QueryRingSize];
    private int _timerIndex;
    private GpuTimingSnapshot _lastTiming;

    private readonly object _gpuLock = new();
    private readonly object _settingsLock = new();
    private SsgiComputeSettings _settings;
    private CinemaDofComputeSettings _dofSettings;
    private StudioAtmoSettings _studioSettings;
    private BloomSettings _bloomSettings;
    private SsrSettings _ssrSettings;
    private FilmGradingSettings _filmSettings;

    private uint _frameIndex;
    private long _dispatchCount;
    private long _dofDispatchCount;
    private long _ssrDispatchCount;

    public bool IsReady { get; private set; }
    public bool IsDofReady => _dofCs != null && _dofParamsCb != null;
    public bool IsStudioReady => _studioCs != null && _studioParamsCb != null;
    public bool IsBloomReady => _bloomCs != null && _bloomParamsCb != null;
    public bool IsSsrReady => _ssrCs != null && _ssrParamsCb != null;
    public bool HasCapturedGBuffer => _capturedDepthSrv != null && _capturedNormalSrv != null && _cameraSnapshotCb != null;
    public bool CapturedThisFrame => _capturedThisFrame;
    public bool CapturedPriorityThisFrame => _capturedPriorityThisFrame;
    public uint HalfWidth => _halfWidth;
    public uint HalfHeight => _halfHeight;
    public long DispatchCount => Volatile.Read(ref _dispatchCount);
    public long DofDispatchCount => Volatile.Read(ref _dofDispatchCount);
    public long SsrDispatchCount => Volatile.Read(ref _ssrDispatchCount);
    public string CaptureInfo { get; private set; } = "尚未捕获";
    public GpuTimingSnapshot LastTiming => _lastTiming;
    public uint CaptureSequence => _captureSeq;
    public long HistoryResetCount => _historyTracker.ResetCount;
    public long CameraCutCount => _historyTracker.CameraCutCount;
    public long StaleCaptureRejectCount => _historyTracker.StaleCaptureRejectCount;
    public long CbWriteFailureCount => _historyTracker.CbWriteFailureCount;

    public SsgiPipeline(IPluginLog log)
    {
        _log = log;
    }

    public bool Initialize(ID3D11Device* device, string shaderDirectory)
    {
        _device = device;

        var computePath = Path.Combine(shaderDirectory, "ssgi_compute.bin");
        var blurPath = Path.Combine(shaderDirectory, "ssgi_blur.bin");
        if (!File.Exists(computePath) || !File.Exists(blurPath))
        {
            _log.Warning($"[SMSM] SSGI compute shaders not found in {shaderDirectory}; Compute pipeline disabled.");
            return false;
        }

        _computeCs = CreateComputeShader(computePath);
        _blurCs = CreateComputeShader(blurPath);
        if (_computeCs == null || _blurCs == null)
            return false;

        _dofCs = TryLoadComputeShader(Path.Combine(shaderDirectory, "dof_cinema_compute.bin"));
        _dofTentCs = TryLoadComputeShader(Path.Combine(shaderDirectory, "dof_cinema_tent.bin"));
        _studioCs = TryLoadComputeShader(Path.Combine(shaderDirectory, "studio_fx_compute.bin"));
        _bloomCs = TryLoadComputeShader(Path.Combine(shaderDirectory, "bloom_compute.bin"));
        _ssrCs = TryLoadComputeShader(Path.Combine(shaderDirectory, "ssr_compute.bin"));

        if (!CreateStaticResources())
            return false;

        CreateGpuTimerQueries();

        IsReady = true;
        _log.Information($"[SMSM] Unified Compute Pipeline ready (SSGI=true, DoF={IsDofReady}, StudioFX={IsStudioReady}, Bloom={IsBloomReady}, SSR={IsSsrReady}).");
        return true;
    }

    public bool LoadCubeLutFromFile(string path, out string statusMessage)
    {
        if (!IsReady || _device == null)
        {
            statusMessage = "DX11 设备尚未就绪";
            return false;
        }

        if (!CubeLutLoader.TryLoad(path, out var parsed, out var err))
        {
            statusMessage = err;
            return false;
        }

        return UploadParsedLut(parsed, out statusMessage);
    }

    public bool LoadBuiltInLut(int index, out string statusMessage)
    {
        if (_device == null)
        {
            statusMessage = "DX11 设备尚未就绪";
            return false;
        }
        var parsed = CubeLutLoader.CreateBuiltInLut(index);
        return UploadParsedLut(parsed, out statusMessage);
    }

    private bool UploadParsedLut(ParsedCubeLut parsed, out string statusMessage)
    {

        var desc = new D3D11_TEXTURE3D_DESC
        {
            Width = (uint)parsed.Size,
            Height = (uint)parsed.Size,
            Depth = (uint)parsed.Size,
            MipLevels = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
            Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };

        fixed (float* pData = parsed.RgbaData)
        {
            var init = new D3D11_SUBRESOURCE_DATA
            {
                pSysMem = pData,
                SysMemPitch = (uint)(parsed.Size * 16),
                SysMemSlicePitch = (uint)(parsed.Size * parsed.Size * 16),
            };

            ID3D11Texture3D* newTex = null;
            var hr = _device->CreateTexture3D(&desc, &init, &newTex);
            if (hr.FAILED || newTex == null)
            {
                statusMessage = $"创建 3D LUT 纹理失败: 0x{hr.Value:X8}";
                return false;
            }

            ID3D11ShaderResourceView* newSrv = null;
            hr = _device->CreateShaderResourceView((ID3D11Resource*)newTex, null, &newSrv);
            if (hr.FAILED || newSrv == null)
            {
                newTex->Release();
                statusMessage = $"创建 3D LUT SRV 失败: 0x{hr.Value:X8}";
                return false;
            }

            lock (_lutLock)
            {
                if (_lutSrv != null) _lutSrv->Release();
                if (_lutTex != null) _lutTex->Release();
                _lutTex = newTex;
                _lutSrv = newSrv;
                LoadedLutName = $"{parsed.Title} ({parsed.Size}³)";
            }
        }

        statusMessage = $"已加载 LUT：{LoadedLutName}";
        return true;
    }

    public void ClearCubeLut()
    {
        lock (_lutLock)
        {
            if (_lutSrv != null) { _lutSrv->Release(); _lutSrv = null; }
            if (_lutTex != null) { _lutTex->Release(); _lutTex = null; }
            LoadedLutName = "未加载";
        }
    }

    public void InvalidateTemporalHistory()
    {
        lock (_gpuLock)
        {
            _historyTracker.InvalidateAll();
        }
    }

    public void NotifyCameraPose(in CameraPoseSample sample)
    {
        if (!_hasFrameworkCameraPose)
        {
            _lastFrameworkCameraPose = sample;
            _hasFrameworkCameraPose = true;
            return;
        }

        var isCut = TemporalHistoryTracker.IsCameraCut(in _lastFrameworkCameraPose, in sample);
        _lastFrameworkCameraPose = sample;
        if (isCut)
        {
            lock (_gpuLock)
            {
                _historyTracker.NotifyCameraCut();
            }
        }
    }

    public void ClearCameraPose()
    {
        if (!_hasFrameworkCameraPose)
            return;
        _hasFrameworkCameraPose = false;
        _lastFrameworkCameraPose = default;
        lock (_gpuLock)
        {
            _historyTracker.InvalidateAll();
        }
    }

    public void UpdateSettings(
        SsgiComputeSettings ssgi,
        CinemaDofComputeSettings dof,
        StudioAtmoSettings studio,
        BloomSettings bloom,
        SsrSettings ssr,
        FilmGradingSettings film)
    {
        lock (_settingsLock)
        {
            _settings = ssgi;
            _dofSettings = dof;
            _studioSettings = studio;
            _bloomSettings = bloom;
            _ssrSettings = ssr;
            _filmSettings = film;
        }
    }

    public void CaptureGBufferOnRenderThread(ID3D11DeviceContext* context, bool isPriorityLighting = false)
    {
        if (!IsReady)
            return;

        lock (_gpuLock)
        {
            if (!IsReady)
                return;
            if (isPriorityLighting && _capturedPriorityThisFrame)
                return;
            if (!isPriorityLighting && _capturedThisFrame)
                return;

            ID3D11Buffer* camCb = null;
            context->PSGetConstantBuffers(1, 1, &camCb);
            if (camCb == null)
                return;

            ID3D11ShaderResourceView* depth = null;
            ID3D11ShaderResourceView* normal = null;

            try
            {
                D3D11_BUFFER_DESC cbDesc;
                camCb->GetDesc(&cbDesc);
                if (cbDesc.ByteWidth < 944 || cbDesc.ByteWidth > 4096)
                    return;

                context->PSGetShaderResources(0, 1, &depth);
                context->PSGetShaderResources(3, 1, &normal);
                if (depth == null || normal == null)
                    return;

                if (!TryGetSrvInfo(depth, out var dw, out var dh, out var dFmt) ||
                    !TryGetSrvInfo(normal, out var nw, out var nh, out var nFmt) ||
                    dw < 640 || dh < 360 || dw != nw || dh != nh)
                {
                    return;
                }

                if (!IsDepthFormat(dFmt) || IsDepthFormat(nFmt))
                    return;

                if (!EnsureCameraSnapshotBuffer(cbDesc.ByteWidth))
                    return;

                context->CopyResource((ID3D11Resource*)_cameraSnapshotCb, (ID3D11Resource*)camCb);

                ReleaseCapturedGBuffer();
                depth->AddRef();
                normal->AddRef();
                _capturedDepthSrv = depth;
                _capturedNormalSrv = normal;
                _capturedThisFrame = true;
                _captureSeq = unchecked(_captureSeq + 1u);
                if (_captureSeq == 0) _captureSeq = 1u;
                if (isPriorityLighting)
                    _capturedPriorityThisFrame = true;
                CaptureInfo = $"{dw}x{dh} cb={cbDesc.ByteWidth} D={dFmt} {(isPriorityLighting ? "[DL]" : "[Auto]")}";
            }
            finally
            {
                if (depth != null) depth->Release();
                if (normal != null) normal->Release();
                camCb->Release();
            }
        }
    }

    public void ExecuteAndBindOnRenderThread(ID3D11DeviceContext* context, bool isImmediateContext = true)
    {
        lock (_gpuLock)
        {
            ExecuteAndBindLocked(context, isImmediateContext);
        }
    }

    private void ExecuteAndBindLocked(ID3D11DeviceContext* context, bool isImmediateContext)
    {
        var freshGBuffer = _capturedThisFrame;
        var captureSeq = _captureSeq;
        _capturedThisFrame = false;
        _capturedPriorityThisFrame = false;
        if (freshGBuffer)
            _gbufferMissedFrames = 0;
        else if (_gbufferMissedFrames < 10)
            _gbufferMissedFrames++;

        if (!IsReady)
        {
            _historyTracker.InvalidateAll();
            BindFallback(context);
            return;
        }

        SsgiComputeSettings ssgiCfg;
        CinemaDofComputeSettings dofCfg;
        StudioAtmoSettings studioCfg;
        BloomSettings bloomCfg;
        SsrSettings ssrCfg;
        FilmGradingSettings filmCfg;
        lock (_settingsLock)
        {
            ssgiCfg = _settings;
            dofCfg = _dofSettings;
            studioCfg = _studioSettings;
            bloomCfg = _bloomSettings;
            ssrCfg = _ssrSettings;
            filmCfg = _filmSettings;
        }

        _frameIndex++;

        ID3D11ShaderResourceView* hdrSrv = null;
        context->PSGetShaderResources(0, 1, &hdrSrv);
        if (hdrSrv == null)
        {
            _historyTracker.InvalidateAll();
            BindFallback(context);
            UpdateAndBindFilmCb(context, filmCfg, bloomActive: false, studioActive: false, ssrActive: false, ssrStrength: 0f);
            return;
        }

        try
        {
            if (!TryGetSrvDimensions(hdrSrv, out var fullW, out var fullH) || fullW < 16 || fullH < 16)
            {
                _historyTracker.InvalidateAll();
                BindFallback(context);
                UpdateAndBindFilmCb(context, filmCfg, bloomActive: false, studioActive: false, ssrActive: false, ssrStrength: 0f);
                return;
            }

            var canUse3D = (freshGBuffer || _gbufferMissedFrames <= 2) && HasCapturedGBuffer;
            var runStudio = canUse3D && studioCfg.AnyActive && IsStudioReady;
            var runDof = canUse3D && dofCfg.Enabled && IsDofReady;
            var runSsgi = canUse3D && ssgiCfg.Enabled;
            var runSsr = canUse3D && ssrCfg.AnyActive && IsSsrReady;
            var runBloom = bloomCfg.AnyActive && IsBloomReady;

            // GPU timestamp queries are only valid on the immediate context (never call GetData on deferred contexts).
            if (isImmediateContext)
                TryReadOldestGpuTimer(context);
            ref var q = ref _timerRing[_timerIndex];
            var timerActive = isImmediateContext && q.Disjoint != null;
            if (timerActive)
            {
                context->Begin((ID3D11Asynchronous*)q.Disjoint);
                context->End((ID3D11Asynchronous*)q.TsStart);
            }

            ID3D11UnorderedAccessView* nullUav = null;
            var nullSrvs = stackalloc ID3D11ShaderResourceView*[3] { null, null, null };
            var nullCbs = stackalloc ID3D11Buffer*[2] { null, null };
            var sampler = _linearClampSampler;
            var fullGroupsX = (fullW + 7u) / 8u;
            var fullGroupsY = (fullH + 7u) / 8u;

            // Pass A: 3D Virtual Studio Light (Fill + Rim) & 3D Depth/Height Atmosphere Fog -> t124.
            var sceneForDownstream = hdrSrv;
            var studioRan = false;
            if (runStudio && EnsureTarget(fullW, fullH, ref _studioWidth, ref _studioHeight, ref _studioTex, ref _studioUav, ref _studioSrv))
            {
                UpdateStudioCb(context, studioCfg, fullW, fullH);
                var cbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _studioParamsCb };
                var srvs = stackalloc ID3D11ShaderResourceView*[3] { hdrSrv, _capturedDepthSrv, _capturedNormalSrv };
                var uav = _studioUav;

                context->CSSetShader(_studioCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 2, cbs);
                context->CSSetShaderResources(0, 3, srvs);
                context->CSSetUnorderedAccessViews(0, 1, &uav, null);
                context->Dispatch(fullGroupsX, fullGroupsY, 1);

                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 3, nullSrvs);
                context->CSSetConstantBuffers(0, 2, nullCbs);

                var sSrv = _studioSrv;
                context->PSSetShaderResources(StudioFxSrvSlot, 1, &sSrv);
                sceneForDownstream = _studioSrv;
                studioRan = true;
            }
            else
            {
                context->PSSetShaderResources(StudioFxSrvSlot, 1, &hdrSrv);
            }
            if (timerActive) context->End((ID3D11Asynchronous*)q.TsAfterStudio);

            // Pass B: Full-Res Compute Physical Cinema DoF + 5x5 CoC Tent Filter -> t122.
            if (runDof && EnsureDofTarget(fullW, fullH))
            {
                UpdateDofConstantBuffer(context, dofCfg, fullW, fullH);
                var dofCbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _dofParamsCb };
                var dofSrvs = stackalloc ID3D11ShaderResourceView*[2] { sceneForDownstream, _capturedDepthSrv };
                var dofUav = _dofUav;

                context->CSSetShader(_dofCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 2, dofCbs);
                context->CSSetShaderResources(0, 2, dofSrvs);
                context->CSSetUnorderedAccessViews(0, 1, &dofUav, null);
                context->Dispatch(fullGroupsX, fullGroupsY, 1);

                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 2, nullSrvs);
                context->CSSetConstantBuffers(0, 2, nullCbs);

                var dofFinalSrv = _dofSrv;
                if (_dofTentCs != null && _dofTentCb != null && _dofSmoothUav != null && _dofSmoothSrv != null)
                {
                    var tentCb = _dofTentCb;
                    var tentSrv = _dofSrv;
                    var tentUav = _dofSmoothUav;

                    context->CSSetShader(_dofTentCs, null, 0);
                    context->CSSetConstantBuffers(0, 1, &tentCb);
                    context->CSSetShaderResources(0, 1, &tentSrv);
                    context->CSSetUnorderedAccessViews(0, 1, &tentUav, null);
                    context->Dispatch(fullGroupsX, fullGroupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 1, nullSrvs);
                    context->CSSetConstantBuffers(0, 1, nullCbs);
                    dofFinalSrv = _dofSmoothSrv;
                }

                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &dofFinalSrv);
                sceneForDownstream = dofFinalSrv;
                Interlocked.Increment(ref _dofDispatchCount);
            }
            else
            {
                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &sceneForDownstream);
            }
            if (timerActive) context->End((ID3D11Asynchronous*)q.TsAfterDof);

            // Pass C: Half-Res Compute SSGI + Contact SSAO + Bilateral Blur -> t121.
            if (runSsgi)
            {
                var targetHalfW = Math.Max(fullW / 2, 1u);
                var targetHalfH = Math.Max(fullH / 2, 1u);
                if (EnsureHalfResTargets(targetHalfW, targetHalfH) &&
                    UpdateSsgiConstantBuffers(context, ssgiCfg, targetHalfW, targetHalfH, freshGBuffer, captureSeq))
                {
                    var groupsX = (targetHalfW + 7u) / 8u;
                    var groupsY = (targetHalfH + 7u) / 8u;

                    var cbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _ssgiParamsCb };
                    var srvs1 = stackalloc ID3D11ShaderResourceView*[3] { hdrSrv, _capturedDepthSrv, _capturedNormalSrv };
                    var uav1 = _rawUav;

                    context->CSSetShader(_computeCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 2, cbs);
                    context->CSSetShaderResources(0, 3, srvs1);
                    context->CSSetUnorderedAccessViews(0, 1, &uav1, null);
                    context->Dispatch(groupsX, groupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 3, nullSrvs);

                    var nullSrvs4 = stackalloc ID3D11ShaderResourceView*[4] { null, null, null, null };
                    var nullCbs3 = stackalloc ID3D11Buffer*[3] { null, null, null };
                    var blurCbs = stackalloc ID3D11Buffer*[3] { _blurParamsCb, _cameraSnapshotCb, _prevCameraSnapshotCb };
                    var srvs2 = stackalloc ID3D11ShaderResourceView*[4] { _rawSrv, _capturedDepthSrv, _capturedNormalSrv, _historySrv };
                    var uav2 = _blurUav;

                    context->CSSetShader(_blurCs, null, 0);
                    context->CSSetConstantBuffers(0, 3, blurCbs);
                    context->CSSetShaderResources(0, 4, srvs2);
                    context->CSSetUnorderedAccessViews(0, 1, &uav2, null);
                    context->Dispatch(groupsX, groupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 4, nullSrvs4);
                    context->CSSetConstantBuffers(0, 3, nullCbs3);

                    if (freshGBuffer && _historyTex != null && _blurTex != null)
                    {
                        context->CopyResource((ID3D11Resource*)_historyTex, (ID3D11Resource*)_blurTex);
                        _historyTracker.RecordHistoryWritten(_frameIndex, captureSeq, targetHalfW, targetHalfH);
                    }
                    else if (!freshGBuffer)
                    {
                        _historyTracker.RecordStaleCapture();
                    }
                    else
                    {
                        _historyTracker.InvalidateHistory();
                    }

                    var finalSrv = _blurSrv;
                    context->PSSetShaderResources(SsgiSrvSlot, 1, &finalSrv);
                    Interlocked.Increment(ref _dispatchCount);
                }
                else
                {
                    _historyTracker.InvalidateHistory();
                    BindFallback(context);
                }
            }
            else
            {
                _historyTracker.InvalidateHistory();
                BindFallback(context);
            }
            if (timerActive) context->End((ID3D11Asynchronous*)q.TsAfterSsgi);

            // Pass D0: Half-Res Compute SSR & Rain Wet Ground -> t126.
            var ssrRan = false;
            if (runSsr)
            {
                var sW = Math.Max(fullW / 2, 1u);
                var sH = Math.Max(fullH / 2, 1u);
                if (EnsureTarget(sW, sH, ref _ssrWidth, ref _ssrHeight, ref _ssrTex, ref _ssrUav, ref _ssrSrv))
                {
                    UpdateSsrCb(context, ssrCfg, sW, sH);
                    var sCbs = stackalloc ID3D11Buffer*[2] { _cameraSnapshotCb, _ssrParamsCb };
                    var sSrvs = stackalloc ID3D11ShaderResourceView*[3] { sceneForDownstream, _capturedDepthSrv, _capturedNormalSrv };
                    var sUav = _ssrUav;

                    context->CSSetShader(_ssrCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 2, sCbs);
                    context->CSSetShaderResources(0, 3, sSrvs);
                    context->CSSetUnorderedAccessViews(0, 1, &sUav, null);
                    context->Dispatch((sW + 7u) / 8u, (sH + 7u) / 8u, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 3, nullSrvs);
                    context->CSSetConstantBuffers(0, 2, nullCbs);

                    var sFinal = _ssrSrv;
                    context->PSSetShaderResources(SsrSrvSlot, 1, &sFinal);
                    ssrRan = true;
                    Interlocked.Increment(ref _ssrDispatchCount);
                }
            }
            if (!ssrRan && _fallbackSrv != null)
            {
                var fb = _fallbackSrv;
                context->PSSetShaderResources(SsrSrvSlot, 1, &fb);
            }

            // Pass D: Quarter-Res Physical Cinema Bloom + Anamorphic Flare -> t123.
            var bloomRan = false;
            if (runBloom)
            {
                var qW = Math.Max(fullW / 4, 1u);
                var qH = Math.Max(fullH / 4, 1u);
                if (EnsureTarget(qW, qH, ref _bloomWidth, ref _bloomHeight, ref _bloomTex, ref _bloomUav, ref _bloomSrv))
                {
                    var hasDepth = canUse3D && _capturedDepthSrv != null;
                    UpdateBloomCb(context, bloomCfg, qW, qH, hasDepth);
                    var bCb = _bloomParamsCb;
                    var bSrvs = stackalloc ID3D11ShaderResourceView*[2] { sceneForDownstream, hasDepth ? _capturedDepthSrv : _fallbackSrv };
                    var bUav = _bloomUav;

                    context->CSSetShader(_bloomCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 1, &bCb);
                    context->CSSetShaderResources(0, 2, bSrvs);
                    context->CSSetUnorderedAccessViews(0, 1, &bUav, null);
                    context->Dispatch((qW + 7u) / 8u, (qH + 7u) / 8u, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 2, nullSrvs);
                    context->CSSetConstantBuffers(0, 1, nullCbs);

                    var bFinal = _bloomSrv;
                    context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &bFinal);
                    bloomRan = true;
                }
            }
            if (!bloomRan && _fallbackSrv != null)
            {
                var fb = _fallbackSrv;
                context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &fb);
            }
            if (timerActive)
            {
                context->End((ID3D11Asynchronous*)q.TsAfterBloom);
                context->End((ID3D11Asynchronous*)q.Disjoint);
                q.Issued = true;
                _timerIndex = (_timerIndex + 1) % QueryRingSize;
            }

            // Snapshot current camera buffer into previous-frame camera buffer ONLY when this frame had a fresh G-Buffer capture (S01).
            if (freshGBuffer && HasCapturedGBuffer && _cameraSnapshotCb != null && _prevCameraSnapshotCb != null)
            {
                context->CopyResource((ID3D11Resource*)_prevCameraSnapshotCb, (ID3D11Resource*)_cameraSnapshotCb);
                _historyTracker.RecordPrevCameraWritten(_frameIndex, captureSeq);
            }
            else if (!freshGBuffer && canUse3D)
            {
                _historyTracker.RecordStaleCapture();
            }
            else
            {
                _historyTracker.InvalidateAll();
            }

            context->CSSetShader(null, null, 0);

            // Bind 3D LUT SRV to t127 if loaded.
            var lutReady = false;
            lock (_lutLock)
            {
                if (_lutSrv != null && filmCfg.LutEnabled)
                {
                    var lutSrv = _lutSrv;
                    context->PSSetShaderResources(LutSrvSlot, 1, &lutSrv);
                    lutReady = true;
                }
            }

            UpdateAndBindFilmCb(
                context,
                filmCfg,
                bloomActive: bloomRan,
                studioActive: studioRan,
                ssrActive: ssrRan,
                ssrStrength: ssrCfg.Strength,
                lutActive: lutReady);
        }
        finally
        {
            hdrSrv->Release();
        }
    }

    private void UpdateAndBindFilmCb(
        ID3D11DeviceContext* context,
        FilmGradingSettings cfg,
        bool bloomActive,
        bool studioActive,
        bool ssrActive = false,
        float ssrStrength = 0f,
        bool lutActive = false)
    {
        if (_filmCb == null)
            return;

        var cb = new FilmGradingCb
        {
            BloomEnable = bloomActive ? 1f : 0f,
            StudioFxEnable = studioActive ? 1f : 0f,
            ColorTemp = Math.Clamp(cfg.ColorTemp, -1f, 1f),
            ColorTint = Math.Clamp(cfg.ColorTint, -1f, 1f),
            Saturation = Math.Clamp(cfg.Saturation, 0.4f, 1.6f) - 1f,
            Contrast = Math.Clamp(cfg.Contrast, 0.7f, 1.4f) - 1f,
            Vignette = Math.Clamp(cfg.Vignette, 0f, 1f),
            FilmGrain = Math.Clamp(cfg.FilmGrain, 0f, 0.12f),
            ShadowTint = cfg.ShadowTint,
            SplitStrength = Math.Clamp(cfg.SplitStrength, 0f, 1f),
            HighlightTint = cfg.HighlightTint,
            FrameSeed = (_frameIndex % 1024u) * 0.137f,
            SsrEnable = ssrActive ? 1f : 0f,
            SsrStrength = Math.Clamp(ssrStrength, 0f, 1.5f),
            LutEnable = lutActive ? 1f : 0f,
            LutIntensity = Math.Clamp(cfg.LutIntensity, 0f, 1f),
            SplitCompareX = Math.Clamp(cfg.SplitCompareX, 0f, 0.99f),
            LetterboxHeight = Math.Clamp(cfg.LetterboxHeight, 0f, 0.22f),
        };

        WriteCb(context, _filmCb, cb);
        var filmBuf = _filmCb;
        context->PSSetConstantBuffers(FilmCbSlot, 1, &filmBuf);

        if (_linearClampSampler != null)
        {
            var psLinearSamp = _linearClampSampler;
            context->PSSetSamplers(15, 1, &psLinearSamp);
        }
    }

    private void UpdateSsrCb(ID3D11DeviceContext* context, SsrSettings cfg, uint sW, uint sH)
    {
        WriteCb(context, _ssrParamsCb, new SsrParamsCb
        {
            InvHalfW = 1f / sW,
            InvHalfH = 1f / sH,
            Wetness = Math.Clamp(cfg.Wetness, 0f, 1f),
            MaxDistance = Math.Clamp(cfg.MaxDistance, 4f, 40f),
            Thickness = Math.Clamp(cfg.Thickness, 0.25f, 2.5f),
            GroundOnly = cfg.GroundOnly ? 1f : 0f,
            FresnelPower = Math.Clamp(cfg.FresnelPower, 1.5f, 6f),
            PuddleScale = 0.5f,
        });
    }

    private void UpdateStudioCb(ID3D11DeviceContext* context, StudioAtmoSettings cfg, uint fullW, uint fullH)
    {
        var cb = new StudioAtmoParamsCb
        {
            InvFullW = 1f / fullW,
            InvFullH = 1f / fullH,
            FillEnable = cfg.FillEnabled ? 1f : 0f,
            FillIntensity = Math.Clamp(cfg.FillIntensity, 0f, 2f),
            FillColor = cfg.FillColor,
            FillMaxDist = Math.Clamp(cfg.FillMaxDist, 1f, 30f),
            RimEnable = cfg.RimEnabled ? 1f : 0f,
            RimIntensity = Math.Clamp(cfg.RimIntensity, 0f, 3f),
            RimPower = Math.Clamp(cfg.RimPower, 1.2f, 6f),
            RimAzimuthRad = cfg.RimAzimuthRad,
            RimColor = cfg.RimColor,
            RimMaxDist = Math.Clamp(cfg.RimMaxDist, 1f, 30f),
            FogEnable = cfg.FogEnabled ? 1f : 0f,
            FogDensity = Math.Clamp(cfg.FogDensity, 0f, 1f),
            FogStartDist = Math.Clamp(cfg.FogStartDist, 0f, 60f),
            FogMaxOpacity = Math.Clamp(cfg.FogMaxOpacity, 0f, 0.85f),
            FogColor = cfg.FogColor,
            FogHeightFalloff = Math.Clamp(cfg.FogHeightFalloff, 0f, 1f),
            AnchorWorldPos = cfg.AnchorWorldPos,
            UseWorldAnchor = cfg.UseWorldAnchor ? 1f : 0f,
            WorldRimDir = cfg.WorldRimDir,
            UseWorldRimDir = cfg.UseWorldRimDir ? 1f : 0f,
            SunWorldDir = cfg.SunWorldDir,
            ContactShadowInt = cfg.ContactShadowEnabled ? Math.Clamp(cfg.ContactShadowIntensity, 0f, 1f) : 0f,
            RigLight0PosRad = cfg.RigLight0PosRad,
            RigLight0ColInt = cfg.RigLight0ColInt,
            RigLight1PosRad = cfg.RigLight1PosRad,
            RigLight1ColInt = cfg.RigLight1ColInt,
            RigLight2PosRad = cfg.RigLight2PosRad,
            RigLight2ColInt = cfg.RigLight2ColInt,
        };
        WriteCb(context, _studioParamsCb, cb);
    }

    private void UpdateBloomCb(ID3D11DeviceContext* context, BloomSettings cfg, uint qW, uint qH, bool hasDepth)
    {
        var cb = new BloomParamsCb
        {
            InvQuarterW = 1f / qW,
            InvQuarterH = 1f / qH,
            Threshold = Math.Clamp(cfg.Threshold, 0.2f, 4f),
            SoftKnee = Math.Clamp(cfg.SoftKnee, 0.1f, 1f),
            BloomIntensity = Math.Clamp(cfg.Intensity, 0f, 2.5f),
            BloomRadius = Math.Clamp(cfg.Radius, 0.5f, 4f),
            AnamorphicStrength = Math.Clamp(cfg.AnamorphicStrength, 0f, 2.5f),
            AnamorphicTintR = cfg.AnamorphicTint.X,
            AnamorphicTintG = cfg.AnamorphicTint.Y,
            AnamorphicTintB = cfg.AnamorphicTint.Z,
            HalationStrength = Math.Clamp(cfg.HalationStrength, 0f, 1.5f),
            GodRayIntensity = Math.Clamp(cfg.GodRayIntensity, 0f, 1.5f),
            SunScreenU = cfg.SunScreenUV.X,
            SunScreenV = cfg.SunScreenUV.Y,
            SunVisibility = Math.Clamp(cfg.SunVisibility, 0f, 1f),
            HasDepthTex = hasDepth ? 1f : 0f,
            GodRayColor = cfg.GodRayColor,
        };
        WriteCb(context, _bloomParamsCb, cb);
    }

    private void UpdateDofConstantBuffer(ID3D11DeviceContext* context, CinemaDofComputeSettings cfg, uint fullW, uint fullH)
    {
        var cb = new CinemaDofParamsCb
        {
            InvFullW = 1f / fullW,
            InvFullH = 1f / fullH,
            FocusDistance = Math.Clamp(cfg.FocusDistance, 0.3f, 80f),
            ApertureScale = Math.Clamp(cfg.ApertureScale, 2f, 80f),
            MaxRadiusPx = Math.Clamp(cfg.MaxRadiusPx, 6f, 48f),
            Blades = cfg.Blades,
            RotationRad = cfg.RotationRad,
            HighlightBoost = Math.Clamp(cfg.HighlightBoost, 0f, 30f),
            CatsEye = Math.Clamp(cfg.CatsEye, 0f, 1f),
            RimBubble = Math.Clamp(cfg.RimBubble, 0f, 1f),
            ChromaticAb = Math.Clamp(cfg.ChromaticAb, 0f, 1f),
            AutoFocus = cfg.AutoFocus ? 1f : 0f,
            FocusX = Math.Clamp(cfg.FocusX, 0.02f, 0.98f),
            FocusY = Math.Clamp(cfg.FocusY, 0.02f, 0.98f),
        };
        WriteCb(context, _dofParamsCb, cb);

        if (_dofTentCb != null)
            WriteCb(context, _dofTentCb, new BlurParamsCb { InvW = 1f / fullW, InvH = 1f / fullH });
    }

    private bool UpdateSsgiConstantBuffers(
        ID3D11DeviceContext* context,
        SsgiComputeSettings cfg,
        uint halfW,
        uint halfH,
        bool freshCapture,
        uint captureSeq)
    {
        if (!WriteCb(context, _ssgiParamsCb, new SsgiParamsCb
        {
            InvHalfW = 1f / halfW,
            InvHalfH = 1f / halfH,
            RadiusPx = Math.Clamp(cfg.RadiusPx, 16f, 200f),
            MaxDistance = Math.Clamp(cfg.MaxDistance, 0.5f, 16f),
            BounceIntensity = Math.Clamp(cfg.BounceIntensity, 0f, 4f),
            AoIntensity = Math.Clamp(cfg.AoIntensity, 0f, 2f),
            FrameIndex = cfg.TemporalBlend > 0.01f ? _frameIndex : 0u,
            Thickness = Math.Clamp(cfg.Thickness, 0.25f, 4f),
        }))
        {
            _historyTracker.RecordCbWriteFailure();
            return false;
        }

        var useHistory = _historySrv != null &&
                         _historyTracker.CanUseHistory(_frameIndex, captureSeq, halfW, halfH, freshCapture);
        if (!WriteCb(context, _blurParamsCb, new BlurParamsCb
        {
            InvW = 1f / halfW,
            InvH = 1f / halfH,
            TemporalBlend = Math.Clamp(cfg.TemporalBlend, 0f, 0.92f),
            HasHistory = useHistory ? 1f : 0f,
        }))
        {
            _historyTracker.RecordCbWriteFailure();
            return false;
        }

        return true;
    }

    private static bool WriteCb<T>(ID3D11DeviceContext* context, ID3D11Buffer* cb, T value) where T : unmanaged
    {
        if (cb == null)
            return false;

        D3D11_MAPPED_SUBRESOURCE mapped;
        if (context->Map((ID3D11Resource*)cb, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped).SUCCEEDED && mapped.pData != null)
        {
            Unsafe.WriteUnaligned(mapped.pData, value);
            context->Unmap((ID3D11Resource*)cb, 0);
            return true;
        }
        return false;
    }

    private void CreateGpuTimerQueries()
    {
        var disjointDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_TIMESTAMP_DISJOINT };
        var tsDesc = new D3D11_QUERY_DESC { Query = D3D11_QUERY.D3D11_QUERY_TIMESTAMP };

        for (var i = 0; i < QueryRingSize; i++)
        {
            ID3D11Query* d = null, s = null, st = null, df = null, sg = null, bl = null;
            if (_device->CreateQuery(&disjointDesc, &d).SUCCEEDED &&
                _device->CreateQuery(&tsDesc, &s).SUCCEEDED &&
                _device->CreateQuery(&tsDesc, &st).SUCCEEDED &&
                _device->CreateQuery(&tsDesc, &df).SUCCEEDED &&
                _device->CreateQuery(&tsDesc, &sg).SUCCEEDED &&
                _device->CreateQuery(&tsDesc, &bl).SUCCEEDED)
            {
                _timerRing[i] = new GpuTimerFrame
                {
                    Disjoint = d, TsStart = s, TsAfterStudio = st,
                    TsAfterDof = df, TsAfterSsgi = sg, TsAfterBloom = bl,
                };
            }
            else
            {
                if (d != null) d->Release();
                if (s != null) s->Release();
                if (st != null) st->Release();
                if (df != null) df->Release();
                if (sg != null) sg->Release();
                if (bl != null) bl->Release();
            }
        }
    }

    private void TryReadOldestGpuTimer(ID3D11DeviceContext* context)
    {
        var readIdx = (_timerIndex + 1) % QueryRingSize;
        ref var q = ref _timerRing[readIdx];
        if (!q.Issued || q.Disjoint == null)
            return;

        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT disjoint;
        if (context->GetData((ID3D11Asynchronous*)q.Disjoint, &disjoint, (uint)sizeof(D3D11_QUERY_DATA_TIMESTAMP_DISJOINT), (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK)
            return;

        q.Issued = false;
        if (disjoint.Disjoint != 0 || disjoint.Frequency == 0)
            return;

        ulong t0 = 0, t1 = 0, t2 = 0, t3 = 0, t4 = 0;
        if (context->GetData((ID3D11Asynchronous*)q.TsStart, &t0, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterStudio, &t1, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterDof, &t2, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterSsgi, &t3, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK ||
            context->GetData((ID3D11Asynchronous*)q.TsAfterBloom, &t4, 8, (uint)D3D11_ASYNC_GETDATA_FLAG.D3D11_ASYNC_GETDATA_DONOTFLUSH) != S.S_OK)
            return;

        var toMs = 1000.0 / disjoint.Frequency;
        var studioMs = t1 >= t0 ? (t1 - t0) * toMs : 0;
        var dofMs = t2 >= t1 ? (t2 - t1) * toMs : 0;
        var ssgiMs = t3 >= t2 ? (t3 - t2) * toMs : 0;
        var bloomMs = t4 >= t3 ? (t4 - t3) * toMs : 0;
        var totalMs = t4 >= t0 ? (t4 - t0) * toMs : 0;

        // Smooth exponential moving average so UI readout is easy to read.
        var prev = _lastTiming;
        const double a = 0.15;
        _lastTiming = prev.TotalMs <= 0.0001
            ? new GpuTimingSnapshot(studioMs, dofMs, ssgiMs, bloomMs, totalMs)
            : new GpuTimingSnapshot(
                prev.StudioMs * (1 - a) + studioMs * a,
                prev.DofMs * (1 - a) + dofMs * a,
                prev.SsgiMs * (1 - a) + ssgiMs * a,
                prev.BloomMs * (1 - a) + bloomMs * a,
                prev.TotalMs * (1 - a) + totalMs * a);
    }

    private void BindFallback(ID3D11DeviceContext* context)
    {
        if (_fallbackSrv != null)
        {
            var srv = _fallbackSrv;
            context->PSSetShaderResources(SsgiSrvSlot, 1, &srv);
            context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &srv);
        }
    }

    private ID3D11ComputeShader* TryLoadComputeShader(string path) =>
        File.Exists(path) ? CreateComputeShader(path) : null;

    private ID3D11ComputeShader* CreateComputeShader(string path)
    {
        var bytes = File.ReadAllBytes(path);
        fixed (byte* pBytes = bytes)
        {
            ID3D11ComputeShader* cs = null;
            var hr = _device->CreateComputeShader(pBytes, (nuint)bytes.Length, null, &cs);
            if (hr.FAILED || cs == null)
            {
                _log.Error($"[SMSM] CreateComputeShader failed for {path}: 0x{hr.Value:X8}");
                return null;
            }
            return cs;
        }
    }

    private bool CreateStaticResources()
    {
        var sampDesc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* samp = null;
        if (_device->CreateSamplerState(&sampDesc, &samp).FAILED || samp == null)
            return false;
        _linearClampSampler = samp;

        _ssgiParamsCb = CreateDynamicConstantBuffer((uint)sizeof(SsgiParamsCb));
        _blurParamsCb = CreateDynamicConstantBuffer((uint)sizeof(BlurParamsCb));
        _dofParamsCb = CreateDynamicConstantBuffer((uint)sizeof(CinemaDofParamsCb));
        _dofTentCb = CreateDynamicConstantBuffer((uint)sizeof(BlurParamsCb));
        _studioParamsCb = CreateDynamicConstantBuffer((uint)sizeof(StudioAtmoParamsCb));
        _bloomParamsCb = CreateDynamicConstantBuffer((uint)sizeof(BloomParamsCb));
        _ssrParamsCb = CreateDynamicConstantBuffer((uint)sizeof(SsrParamsCb));
        _filmCb = CreateDynamicConstantBuffer((uint)sizeof(FilmGradingCb));
        if (_ssgiParamsCb == null || _blurParamsCb == null || _filmCb == null)
            return false;

        var fbDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = 1, Height = 1, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };
        var initPixel = stackalloc float[4] { 0f, 0f, 0f, 0f };
        var initData = new D3D11_SUBRESOURCE_DATA { pSysMem = initPixel, SysMemPitch = 16 };
        ID3D11Texture2D* fbTex = null;
        if (_device->CreateTexture2D(&fbDesc, &initData, &fbTex).FAILED || fbTex == null)
            return false;
        _fallbackTex = fbTex;

        ID3D11ShaderResourceView* fbSrv = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)fbTex, null, &fbSrv).FAILED || fbSrv == null)
            return false;
        _fallbackSrv = fbSrv;

        return true;
    }

    private ID3D11Buffer* CreateDynamicConstantBuffer(uint byteWidth)
    {
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (byteWidth + 15u) & ~15u,
            Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
        };
        ID3D11Buffer* cb = null;
        return _device->CreateBuffer(&desc, null, &cb).SUCCEEDED ? cb : null;
    }

    private bool EnsureCameraSnapshotBuffer(uint byteWidth)
    {
        if (_cameraSnapshotCb != null && _prevCameraSnapshotCb != null && _cameraSnapshotSize == byteWidth)
            return true;

        if (_cameraSnapshotCb != null) { _cameraSnapshotCb->Release(); _cameraSnapshotCb = null; }
        if (_prevCameraSnapshotCb != null) { _prevCameraSnapshotCb->Release(); _prevCameraSnapshotCb = null; }
        _cameraSnapshotSize = 0;
        _historyTracker.InvalidateAll();

        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = byteWidth,
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
        };
        ID3D11Buffer* buf = null;
        ID3D11Buffer* prevBuf = null;
        if (_device->CreateBuffer(&desc, null, &buf).FAILED || buf == null)
            return false;
        if (_device->CreateBuffer(&desc, null, &prevBuf).FAILED || prevBuf == null)
        {
            buf->Release();
            return false;
        }

        _cameraSnapshotCb = buf;
        _prevCameraSnapshotCb = prevBuf;
        _cameraSnapshotSize = byteWidth;
        return true;
    }

    private bool EnsureTarget(
        uint width, uint height,
        ref uint curW, ref uint curH,
        ref ID3D11Texture2D* tex, ref ID3D11UnorderedAccessView* uav, ref ID3D11ShaderResourceView* srv)
    {
        if (tex != null && curW == width && curH == height)
            return true;

        ReleaseTarget(ref curW, ref curH, ref tex, ref uav, ref srv);

        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };
        if (!CreatePingPongTarget(&desc, out tex, out uav, out srv))
        {
            ReleaseTarget(ref curW, ref curH, ref tex, ref uav, ref srv);
            return false;
        }
        curW = width;
        curH = height;
        return true;
    }

    private static void ReleaseTarget(
        ref uint curW, ref uint curH,
        ref ID3D11Texture2D* tex, ref ID3D11UnorderedAccessView* uav, ref ID3D11ShaderResourceView* srv)
    {
        if (srv != null) { srv->Release(); srv = null; }
        if (uav != null) { uav->Release(); uav = null; }
        if (tex != null) { tex->Release(); tex = null; }
        curW = 0;
        curH = 0;
    }

    private bool EnsureHalfResTargets(uint width, uint height)
    {
        if (_rawTex != null && _blurTex != null && _historyTex != null && _halfWidth == width && _halfHeight == height)
            return true;

        ReleaseHalfResTargets();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };
        var histDesc = desc;
        histDesc.BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;

        ID3D11Texture2D* hTex = null;
        ID3D11ShaderResourceView* hSrv = null;
        if (!CreatePingPongTarget(&desc, out _rawTex, out _rawUav, out _rawSrv) ||
            !CreatePingPongTarget(&desc, out _blurTex, out _blurUav, out _blurSrv) ||
            _device->CreateTexture2D(&histDesc, null, &hTex).FAILED || hTex == null ||
            _device->CreateShaderResourceView((ID3D11Resource*)hTex, null, &hSrv).FAILED || hSrv == null)
        {
            if (hSrv != null) hSrv->Release();
            if (hTex != null) hTex->Release();
            ReleaseHalfResTargets();
            return false;
        }
        _historyTex = hTex;
        _historySrv = hSrv;
        _historyTracker.InvalidateHistory();
        _halfWidth = width;
        _halfHeight = height;
        return true;
    }

    private bool EnsureDofTarget(uint width, uint height)
    {
        if (_dofTex != null && _dofSmoothTex != null && _dofWidth == width && _dofHeight == height)
            return true;

        ReleaseDofTarget();
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_FLAG.D3D11_BIND_UNORDERED_ACCESS),
        };
        if (!CreatePingPongTarget(&desc, out _dofTex, out _dofUav, out _dofSrv) ||
            !CreatePingPongTarget(&desc, out _dofSmoothTex, out _dofSmoothUav, out _dofSmoothSrv))
        {
            ReleaseDofTarget();
            return false;
        }
        _dofWidth = width;
        _dofHeight = height;
        return true;
    }

    private bool CreatePingPongTarget(
        D3D11_TEXTURE2D_DESC* desc,
        out ID3D11Texture2D* tex,
        out ID3D11UnorderedAccessView* uav,
        out ID3D11ShaderResourceView* srv)
    {
        tex = null; uav = null; srv = null;
        ID3D11Texture2D* t = null;
        if (_device->CreateTexture2D(desc, null, &t).FAILED || t == null) return false;
        tex = t;
        ID3D11UnorderedAccessView* u = null;
        if (_device->CreateUnorderedAccessView((ID3D11Resource*)t, null, &u).FAILED || u == null) return false;
        uav = u;
        ID3D11ShaderResourceView* s = null;
        if (_device->CreateShaderResourceView((ID3D11Resource*)t, null, &s).FAILED || s == null) return false;
        srv = s;
        return true;
    }

    private static bool IsDepthFormat(DXGI_FORMAT fmt) => fmt is
        DXGI_FORMAT.DXGI_FORMAT_R24_UNORM_X8_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT or
        DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R32G8X24_TYPELESS or
        DXGI_FORMAT.DXGI_FORMAT_R16_FLOAT or
        DXGI_FORMAT.DXGI_FORMAT_R16_UNORM or
        DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT or
        DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT;

    private static bool TryGetSrvDimensions(ID3D11ShaderResourceView* srv, out uint width, out uint height)
        => TryGetSrvInfo(srv, out width, out height, out _);

    private static bool TryGetSrvInfo(ID3D11ShaderResourceView* srv, out uint width, out uint height, out DXGI_FORMAT format)
    {
        width = 0; height = 0; format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        D3D11_SHADER_RESOURCE_VIEW_DESC srvDesc;
        srv->GetDesc(&srvDesc);
        format = srvDesc.Format;

        ID3D11Resource* res = null;
        srv->GetResource(&res);
        if (res == null) return false;

        try
        {
            var iid = typeof(ID3D11Texture2D).GUID;
            ID3D11Texture2D* tex2d = null;
            if (res->QueryInterface(&iid, (void**)&tex2d).FAILED || tex2d == null) return false;
            try
            {
                D3D11_TEXTURE2D_DESC desc;
                tex2d->GetDesc(&desc);
                width = desc.Width;
                height = desc.Height;
                if (format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN) format = desc.Format;
                return true;
            }
            finally { tex2d->Release(); }
        }
        finally { res->Release(); }
    }

    private void ReleaseHalfResTargets()
    {
        if (_historySrv != null) { _historySrv->Release(); _historySrv = null; }
        if (_historyTex != null) { _historyTex->Release(); _historyTex = null; }
        _historyTracker.InvalidateHistory();
        if (_rawSrv != null) { _rawSrv->Release(); _rawSrv = null; }
        if (_rawUav != null) { _rawUav->Release(); _rawUav = null; }
        if (_rawTex != null) { _rawTex->Release(); _rawTex = null; }
        if (_blurSrv != null) { _blurSrv->Release(); _blurSrv = null; }
        if (_blurUav != null) { _blurUav->Release(); _blurUav = null; }
        if (_blurTex != null) { _blurTex->Release(); _blurTex = null; }
        _halfWidth = 0; _halfHeight = 0;
    }

    private void ReleaseDofTarget()
    {
        if (_dofSmoothSrv != null) { _dofSmoothSrv->Release(); _dofSmoothSrv = null; }
        if (_dofSmoothUav != null) { _dofSmoothUav->Release(); _dofSmoothUav = null; }
        if (_dofSmoothTex != null) { _dofSmoothTex->Release(); _dofSmoothTex = null; }
        if (_dofSrv != null) { _dofSrv->Release(); _dofSrv = null; }
        if (_dofUav != null) { _dofUav->Release(); _dofUav = null; }
        if (_dofTex != null) { _dofTex->Release(); _dofTex = null; }
        _dofWidth = 0; _dofHeight = 0;
    }

    private void ReleaseCapturedGBuffer()
    {
        if (_capturedDepthSrv != null) { _capturedDepthSrv->Release(); _capturedDepthSrv = null; }
        if (_capturedNormalSrv != null) { _capturedNormalSrv->Release(); _capturedNormalSrv = null; }
    }

    public void Dispose()
    {
        lock (_gpuLock)
        {
            DisposeLocked();
        }
    }

    private void DisposeLocked()
    {
        IsReady = false;
        _capturedThisFrame = false;
        _capturedPriorityThisFrame = false;

        for (var i = 0; i < QueryRingSize; i++)
        {
            ref var q = ref _timerRing[i];
            if (q.Disjoint != null) { q.Disjoint->Release(); q.Disjoint = null; }
            if (q.TsStart != null) { q.TsStart->Release(); q.TsStart = null; }
            if (q.TsAfterStudio != null) { q.TsAfterStudio->Release(); q.TsAfterStudio = null; }
            if (q.TsAfterDof != null) { q.TsAfterDof->Release(); q.TsAfterDof = null; }
            if (q.TsAfterSsgi != null) { q.TsAfterSsgi->Release(); q.TsAfterSsgi = null; }
            if (q.TsAfterBloom != null) { q.TsAfterBloom->Release(); q.TsAfterBloom = null; }
        }

        ReleaseCapturedGBuffer();
        if (_cameraSnapshotCb != null) { _cameraSnapshotCb->Release(); _cameraSnapshotCb = null; }
        if (_prevCameraSnapshotCb != null) { _prevCameraSnapshotCb->Release(); _prevCameraSnapshotCb = null; }
        _cameraSnapshotSize = 0;
        _historyTracker.InvalidateAll();
        ReleaseHalfResTargets();
        ReleaseDofTarget();
        ReleaseTarget(ref _studioWidth, ref _studioHeight, ref _studioTex, ref _studioUav, ref _studioSrv);
        ReleaseTarget(ref _bloomWidth, ref _bloomHeight, ref _bloomTex, ref _bloomUav, ref _bloomSrv);
        ReleaseTarget(ref _ssrWidth, ref _ssrHeight, ref _ssrTex, ref _ssrUav, ref _ssrSrv);
        ClearCubeLut();

        if (_fallbackSrv != null) { _fallbackSrv->Release(); _fallbackSrv = null; }
        if (_fallbackTex != null) { _fallbackTex->Release(); _fallbackTex = null; }
        if (_filmCb != null) { _filmCb->Release(); _filmCb = null; }
        if (_ssrParamsCb != null) { _ssrParamsCb->Release(); _ssrParamsCb = null; }
        if (_bloomParamsCb != null) { _bloomParamsCb->Release(); _bloomParamsCb = null; }
        if (_studioParamsCb != null) { _studioParamsCb->Release(); _studioParamsCb = null; }
        if (_dofTentCb != null) { _dofTentCb->Release(); _dofTentCb = null; }
        if (_dofParamsCb != null) { _dofParamsCb->Release(); _dofParamsCb = null; }
        if (_blurParamsCb != null) { _blurParamsCb->Release(); _blurParamsCb = null; }
        if (_ssgiParamsCb != null) { _ssgiParamsCb->Release(); _ssgiParamsCb = null; }
        if (_linearClampSampler != null) { _linearClampSampler->Release(); _linearClampSampler = null; }
        if (_ssrCs != null) { _ssrCs->Release(); _ssrCs = null; }
        if (_bloomCs != null) { _bloomCs->Release(); _bloomCs = null; }
        if (_studioCs != null) { _studioCs->Release(); _studioCs = null; }
        if (_dofTentCs != null) { _dofTentCs->Release(); _dofTentCs = null; }
        if (_dofCs != null) { _dofCs->Release(); _dofCs = null; }
        if (_blurCs != null) { _blurCs->Release(); _blurCs = null; }
        if (_computeCs != null) { _computeCs->Release(); _computeCs = null; }
    }
}
