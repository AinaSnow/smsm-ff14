using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

/// <summary>
/// Unified DX11 Compute Shader & Post-FX pipeline for SMSM:
/// - Pass A: 3D Virtual Studio Lighting (Soft Fill + Rim + 3-Light Rig + Contact Shadows) & 3D Depth/Height Fog (t124)
/// - Pass B: Full-Res Physical Cinema DoF (64-tap + 5x5 CoC Tent Filter + Click-to-Focus) (t122)
/// - Pass C: Half-Res 3D View-Space SSGI + Contact SSAO + Temporal Reprojection Bilateral Blur (t121)
/// - Pass D0: Half-Res Compute SSR & Rain Wet Ground Reflections (t126)
/// - Pass D: Quarter-Res Physical Cinema Bloom + Anamorphic Flare + 35mm Halation + 3D God Rays (t123)
/// - Film Grading Constant Buffer (b12) + 3D LUT (t127)
/// Delegates G-Buffer capture, GPU targets/LUT, and DX11 Timestamp profiling to GBufferCapture, GpuTargetSet, and GpuProfiler.
/// </summary>
public sealed unsafe class SsgiPipeline : IDisposable
{
    private const uint SsgiSrvSlot = 121;
    private const uint CinemaDofSrvSlot = 122;
    private const uint CinemaBloomSrvSlot = 123;
    private const uint StudioFxSrvSlot = 124;
    private const uint MaterialProbeSrvSlot = 125;
    private const uint SsrSrvSlot = 126;
    private const uint LutSrvSlot = 127;
    private const uint FilmCbSlot = 12;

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
        public float SsssIntensity, SsssRadius, HasMaterialTex, HasAlbedoTex;
        public float HasShaderTypeTable, DebugMaterialClassify, LocalMaskEnable, LocalMaskPreview;
        public float LocalMaskRadius, LocalMaskFeather, LocalSubjectEv, LocalBackgroundEv;
        public float LocalSkyEv, ObjectMotionBlur, HasVelocityTex, ElapsedTime;
        public float LensRainAmount, FroxelEnable, HasRoofMap, HasDepthWithWater;
        public float SnowAccumulationAmount, SnowSparkleIntensity, FogAutoSkyMatch, RoofUsesPrevCamera;
        public float HasStabilizedRoof, EaveDripAmount, EaveDripDebug, EaveDelta;
        public float EaveWindX, EaveWindZ, EaveStreamRatio, RainHaze;
        public Vector4 RainParams;
        public float WorldRoofEnable, WorldRoofPad0, WorldRoofPad1, WorldRoofPad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorldRoofParamsCb
    {
        public float InvW, InvH, CellSize, HalfExtent;
        public float OriginX, OriginZ, HeightBias, MaxAge;
        public float GridSize, MaxDist, HasMaterial, Pad2;
        public uint Frame, Pad3, Pad4, Pad5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RoofTemporalParamsCb
    {
        public float InvHalfW, InvHalfH, TemporalBlend, HasHistory;
        public float RoofUsesPrevCamera, Pad0, Pad1, Pad2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FroxelParamsCb
    {
        public float InvFroxelX, InvFroxelY, DepthSlices, ElapsedTime;
        public Vector3 FogColor;
        public float Density;
        public Vector3 SunWorldDir;
        public float Anisotropy;
        public float HeightFalloff, LightScatter, NoiseFlow, MaxOpacity;
        public Vector4 RigLight0PosRad;
        public Vector4 RigLight0ColInt;
        public Vector4 RigLight1PosRad;
        public Vector4 RigLight1ColInt;
        public Vector4 RigLight2PosRad;
        public Vector4 RigLight2ColInt;
        public float AutoSkyMatch, SunMieScale, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MotionParamsCb
    {
        public float HasVelocityTex, HasPrevDepthTex, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SsrTemporalParamsCb
    {
        public float InvHalfW, InvHalfH, TemporalBlend, HasHistory;
        public float HasVelocityTex, HasPrevDepthTex, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BloomParamsCb
    {
        public float InvQuarterW, InvQuarterH, Threshold, SoftKnee;
        public float BloomIntensity, BloomRadius, AnamorphicStrength, AnamorphicTintR;
        public float AnamorphicTintG, AnamorphicTintB, HalationStrength, GodRayIntensity;
        public float SunScreenU, SunScreenV, SunVisibility, HasDepthTex;
        public Vector3 GodRayColor;
        public float HasLightCb;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SsrParamsCb
    {
        public float InvHalfW, InvHalfH, Wetness, MaxDistance;
        public float Thickness, GroundOnly, FresnelPower, PuddleScale;
        public float MaterialAware, DryMaterialStrength, HasMaterialTex, HasAlbedoTex;
        public float AutoRainRoofAware, HasShaderTypeTable, ElapsedTime, RippleStrength;
        public float HasRoofMap, RoofUsesPrevCamera, Pad0, Pad1;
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
        public float SplitCompareX, LetterboxHeight, ProbeChannelMode, Pad2;
    }

    private readonly IPluginLog _log;
    private readonly GBufferCapture _gbuffer = new();
    private readonly GpuTargetSet _targets = new();
    private readonly GpuProfiler _profiler = new();
    private readonly TemporalHistoryTracker _historyTracker = new();
    private readonly RoofTemporalTracker _roofTemporalTracker = new();
    private readonly WorldRoofTracker _worldRoofTracker = new();

    private ID3D11ComputeShader* _computeCs;
    private ID3D11ComputeShader* _blurCs;
    private ID3D11ComputeShader* _dofCs;
    private ID3D11ComputeShader* _dofTentCs;
    private ID3D11ComputeShader* _studioCs;
    private ID3D11ComputeShader* _eaveCs;
    private long _lastEaveTick;
    private ID3D11ComputeShader* _bloomCs;
    private ID3D11ComputeShader* _ssrCs;
    private ID3D11ComputeShader* _ssrTemporalCs;
    private ID3D11ComputeShader* _roofTemporalCs;
    private ID3D11ComputeShader* _froxelCs;
    private ID3D11ComputeShader* _worldRoofCs;

    private ID3D11Buffer* _ssgiParamsCb;
    private ID3D11Buffer* _blurParamsCb;
    private ID3D11Buffer* _motionParamsCb;
    private ID3D11Buffer* _dofParamsCb;
    private ID3D11Buffer* _dofTentCb;
    private ID3D11Buffer* _studioParamsCb;
    private ID3D11Buffer* _froxelParamsCb;
    private ID3D11Buffer* _bloomParamsCb;
    private ID3D11Buffer* _ssrParamsCb;
    private ID3D11Buffer* _ssrTemporalCb;
    private ID3D11Buffer* _roofTemporalCb;
    private ID3D11Buffer* _worldRoofParamsCb;
    private ID3D11Buffer* _filmCb;
    private bool _hasValidSsrHistory;
    private long _lastRoofFrameTimestamp;
    private long _roofTemporalIdleSinceTimestamp;
    private long _froxelIdleSinceTimestamp;
    private long _preWaterIdleSinceTimestamp;
    private volatile bool _needPreWaterDepth;
    private int _snowMaskDiagBits;
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();

    private bool _hasFrameworkCameraPose;
    private CameraPoseSample _lastFrameworkCameraPose;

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

    private ID3D11ShaderResourceView* _historySrv => _targets.SsgiHistorySrv;

    private RainTrial? _trial;
    internal RainTrial? Trial => Volatile.Read(ref _trial);
    private RainTrial? _previousTrial;
    internal RainTrial? PreviousTrial => Volatile.Read(ref _previousTrial);
    internal void SetTrial(RainTrial? value)
    {
        if (Interlocked.Exchange(ref _trial, value) is { } old)
            Volatile.Write(ref _previousTrial, old);
    }
    internal void CancelTrial(RainTrial expected)
    {
        if (Interlocked.CompareExchange(ref _trial, null, expected) == expected)
            Volatile.Write(ref _previousTrial, expected);
    }
    public bool IsReady { get; private set; }
    public bool IsDofReady => _dofCs != null && _dofParamsCb != null;
    public bool IsStudioReady => _studioCs != null && _studioParamsCb != null;
    public bool IsBloomReady => _bloomCs != null && _bloomParamsCb != null;
    public bool IsSsrReady => _ssrCs != null && _ssrParamsCb != null;
    public bool IsSsrTemporalReady => _ssrTemporalCs != null && _ssrTemporalCb != null;
    public bool IsRoofTemporalReady => _roofTemporalCs != null && _roofTemporalCb != null;
    public bool IsFroxelReady => _froxelCs != null && _froxelParamsCb != null;
    public bool IsWorldRoofReady => _worldRoofCs != null && _worldRoofParamsCb != null;
    public string WorldRoofInfo => _worldRoofTracker.FormatDiagSummary();
    public bool HasCapturedGBuffer => _gbuffer.HasCaptured;
    public bool HasLightSnapshot => _gbuffer.HasLightSnapshot;
    public bool HasMaterialBuffer => _gbuffer.HasMaterialBuffer;
    public bool HasAlbedoBuffer => _gbuffer.HasAlbedoBuffer;
    public bool HasVelocityBuffer => _gbuffer.HasVelocityBuffer;
    public string VelocityInfo => _gbuffer.VelocityInfo;
    public bool HasRoofMap => _gbuffer.HasRoofMap;
    public int RoofMissedFrames => _gbuffer.RoofMissedFrames;
    private volatile string _eavePairInfo = "尚未绘制";
    public string EavePairInfo => _eavePairInfo;
    public string RoofMapInfo => _gbuffer.RoofMapInfo;
    public string RoofTemporalDiagInfo => _roofTemporalTracker.FormatDiagSummary();
    public bool HasWaterCompareDepth => LastSnowMaskDiagnostic.HasWaterCompareDepth;
    public SnowMaskDiagnosticSnapshot LastSnowMaskDiagnostic =>
        SnowMaskDiagnosticSnapshot.FromBits(Volatile.Read(ref _snowMaskDiagBits));
    public ulong PreWaterCopyCount => _gbuffer.PreWaterCopyCount;
    public string DepthWithWaterInfo => _gbuffer.DepthWithWaterInfo;
    public bool CapturedThisFrame => _gbuffer.CapturedThisFrame;
    public bool CapturedPriorityThisFrame => _gbuffer.CapturedPriorityThisFrame;
    public uint HalfWidth => _targets.HalfWidth;
    public uint HalfHeight => _targets.HalfHeight;
    public long DispatchCount => Volatile.Read(ref _dispatchCount);
    public long DofDispatchCount => Volatile.Read(ref _dofDispatchCount);
    public long SsrDispatchCount => Volatile.Read(ref _ssrDispatchCount);
    public string CaptureInfo => _gbuffer.CaptureInfo;
    public GpuTimingSnapshot LastTiming => _profiler.LastTiming;
    public uint CaptureSequence => _gbuffer.CaptureSequence;
    public long HistoryResetCount => _historyTracker.ResetCount;
    public long CameraCutCount => _historyTracker.CameraCutCount;
    public long StaleCaptureRejectCount => _historyTracker.StaleCaptureRejectCount;
    public long CbWriteFailureCount => _historyTracker.CbWriteFailureCount;
    public string LoadedLutName => _targets.LoadedLutName;
    public bool HasLoadedLut => _targets.HasLoadedLut;
    public GBufferSlotInfo[] GetGBufferSlotSnapshot() => _gbuffer.GetSlotSnapshot();
    public string FormatGBufferSlotReport() => _gbuffer.FormatSlotReport();

    public SsgiPipeline(IPluginLog log)
    {
        _log = log;
    }

    public bool Initialize(ID3D11Device* device, string shaderDirectory)
    {
        var computePath = Path.Combine(shaderDirectory, "ssgi_compute.bin");
        var blurPath = Path.Combine(shaderDirectory, "ssgi_blur.bin");
        if (!File.Exists(computePath) || !File.Exists(blurPath))
        {
            _log.Warning($"[SMSM] SSGI compute shaders not found in {shaderDirectory}; Compute pipeline disabled.");
            return false;
        }

        _computeCs = GpuTargetSet.CreateComputeShader(device, computePath, _log);
        _blurCs = GpuTargetSet.CreateComputeShader(device, blurPath, _log);
        if (_computeCs == null || _blurCs == null)
            return false;

        _dofCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "dof_cinema_compute.bin"), _log);
        _dofTentCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "dof_cinema_tent.bin"), _log);
        _eaveCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "eave_anchors.bin"), _log);
        _studioCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "studio_fx_compute.bin"), _log);
        _bloomCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "bloom_compute.bin"), _log);
        _ssrCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "ssr_compute.bin"), _log);
        _ssrTemporalCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "ssr_temporal.bin"), _log);
        _roofTemporalCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "roof_temporal.bin"), _log);
        _froxelCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "froxel_fog_compute.bin"), _log);
        _worldRoofCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "world_roof_compute.bin"), _log);

        if (!_targets.Initialize(device) || !CreateConstantBuffers(device))
            return false;

        _gbuffer.Initialize(device);
        _profiler.Initialize(device);

        IsReady = true;
        _log.Information($"[SMSM] Unified Compute Pipeline ready (SSGI=true, DoF={IsDofReady}, StudioFX={IsStudioReady}, Bloom={IsBloomReady}, SSR={IsSsrReady}, SsrTemporal={IsSsrTemporalReady}, RoofTemporal={IsRoofTemporalReady}, Froxel={IsFroxelReady}).");
        return true;
    }

    public bool LoadCubeLutFromFile(string path, out string statusMessage) =>
        _targets.LoadCubeLutFromFile(IsReady, path, out statusMessage);

    public bool LoadBuiltInLut(int index, out string statusMessage) =>
        _targets.LoadBuiltInLut(index, out statusMessage);

    public void ClearCubeLut() => _targets.ClearCubeLut();

    public void InvalidateTemporalHistory()
    {
        lock (_gpuLock)
        {
            _historyTracker.InvalidateAll();
            _hasValidSsrHistory = false;
            _roofTemporalTracker.Invalidate();
        }
    }

    public void InvalidateRoofMap()
    {
        lock (_gpuLock)
        {
            _lastEaveTick = 0;
            _gbuffer.InvalidateRoofMap();
            _roofTemporalTracker.Invalidate();
            _worldRoofTracker.Invalidate();
        }
    }

    public void ReleaseIdleFroxelVolume()
    {
        lock (_gpuLock)
        {
            if (_targets.HasFroxelTarget)
            {
                _targets.ReleaseFroxelVolume();
                _froxelIdleSinceTimestamp = 0;
            }
            _targets.ReleaseEaves();
            _lastEaveTick = 0;
            if (_targets.HasRoofTemporalTarget)
            {
                _targets.ReleaseRoofTemporal();
                _roofTemporalIdleSinceTimestamp = 0;
            }
            _roofTemporalTracker.Invalidate();
            _worldRoofTracker.Invalidate();
            if (_gbuffer.HasPreWaterResource)
            {
                _gbuffer.ReleasePreWaterDepth();
                _preWaterIdleSinceTimestamp = 0;
            }
            Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                Requested: _needPreWaterDepth,
                Dispatched: false,
                HasMaterialBuffer: false,
                HasShaderTypeTable: false,
                HasRoofMap: false,
                HasWaterCompareDepth: false).ToBits());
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
                _worldRoofTracker.NotifyCameraCut();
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
        var needPreWater = studio.NeedsPreWaterDepth;
        var prevNeed = _needPreWaterDepth;
        _needPreWaterDepth = needPreWater;
        if (prevNeed && !needPreWater)
        {
            Volatile.Write(ref _snowMaskDiagBits, default(SnowMaskDiagnosticSnapshot).ToBits());
            lock (_gpuLock)
            {
                _gbuffer.InvalidatePreWaterDepth();
            }
        }
        else if (!prevNeed && needPreWater)
        {
            Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                Requested: true,
                Dispatched: false,
                HasMaterialBuffer: false,
                HasShaderTypeTable: false,
                HasRoofMap: false,
                HasWaterCompareDepth: false).ToBits());
        }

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

        var needPreWater = _needPreWaterDepth;
        lock (_gpuLock)
        {
            if (!IsReady)
                return;
            _gbuffer.TryCapture(context, isPriorityLighting, _historyTracker, needPreWater);
        }
    }

    public void CaptureVelocityOnRenderThread(ID3D11DeviceContext* context, uint velSlot, int prevDepthSlot, string source)
    {
        if (!IsReady)
            return;

        lock (_gpuLock)
        {
            if (!IsReady)
                return;
            _gbuffer.TryCaptureVelocity(context, velSlot, prevDepthSlot, source);
        }
    }

    public void CaptureRoofMapOnRenderThread(ID3D11DeviceContext* context, uint roofSrvSlot, uint matCbSlot, uint vsRoofMatrixSlot)
    {
        if (!IsReady)
            return;

        lock (_gpuLock)
        {
            if (!IsReady)
                return;
            _gbuffer.TryCaptureRoofMap(context, roofSrvSlot, matCbSlot, vsRoofMatrixSlot);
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
        _gbuffer.BeginToneFrame(out var freshGBuffer, out var captureSeq, out var canUse3D);

        if (!IsReady)
        {
            Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                Requested: _needPreWaterDepth,
                Dispatched: false,
                HasMaterialBuffer: false,
                HasShaderTypeTable: false,
                HasRoofMap: false,
                HasWaterCompareDepth: false).ToBits());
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

        var trial = Trial;
        if (trial != null && trial.Alive(Environment.TickCount64))
            trial.Apply(ref studioCfg, Environment.TickCount64);
        else trial = null;

        _frameIndex++;

        ID3D11ShaderResourceView* hdrSrv = null;
        context->PSGetShaderResources(0, 1, &hdrSrv);
        if (hdrSrv == null)
        {
            Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                Requested: studioCfg.NeedsPreWaterDepth,
                Dispatched: false,
                HasMaterialBuffer: false,
                HasShaderTypeTable: false,
                HasRoofMap: false,
                HasWaterCompareDepth: false).ToBits());
            _historyTracker.InvalidateAll();
            BindFallback(context);
            UpdateAndBindFilmCb(context, filmCfg, bloomActive: false, studioActive: false, ssrActive: false, ssrStrength: 0f);
            return;
        }

        try
        {
            if (!GpuTargetSet.TryGetSrvDimensions(hdrSrv, out var fullW, out var fullH) || fullW < 16 || fullH < 16)
            {
                Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                    Requested: studioCfg.NeedsPreWaterDepth,
                    Dispatched: false,
                    HasMaterialBuffer: false,
                    HasShaderTypeTable: false,
                    HasRoofMap: false,
                    HasWaterCompareDepth: false).ToBits());
                _historyTracker.InvalidateAll();
                BindFallback(context);
                UpdateAndBindFilmCb(context, filmCfg, bloomActive: false, studioActive: false, ssrActive: false, ssrStrength: 0f);
                return;
            }

            var runStudio = canUse3D && studioCfg.AnyActive && IsStudioReady;
            var runDof = canUse3D && dofCfg.Enabled && IsDofReady;
            var runSsgi = canUse3D && ssgiCfg.Enabled;
            var runSsr = canUse3D && ssrCfg.AnyActive && IsSsrReady;
            var runBloom = bloomCfg.AnyActive && IsBloomReady;
            var anyCompute = runStudio || runDof || runSsgi || runSsr || runBloom;

            // P1-2: Preserve caller's DX11 Compute Stage bindings around SMSM compute dispatches.
            ID3D11ComputeShader* savedCs = null;
            ID3D11SamplerState* savedCsSampler = null;
            var savedCsCbs = stackalloc ID3D11Buffer*[7] { null, null, null, null, null, null, null };
            var savedCsSrvs = stackalloc ID3D11ShaderResourceView*[14] { null, null, null, null, null, null, null, null, null, null, null, null, null, null };
            var clearCsSrvs = stackalloc ID3D11ShaderResourceView*[14] { null, null, null, null, null, null, null, null, null, null, null, null, null, null };
            ID3D11UnorderedAccessView* savedCsUav = null;
            if (anyCompute)
            {
                context->CSGetShader(&savedCs, null, null);
                context->CSGetSamplers(0, 1, &savedCsSampler);
                context->CSGetConstantBuffers(0, 7, savedCsCbs);
                context->CSGetShaderResources(0, 14, savedCsSrvs);
                context->CSGetUnorderedAccessViews(0, 1, &savedCsUav);
            }

            try
            {
            _profiler.BeginFrame(context, isImmediateContext);

            ID3D11UnorderedAccessView* nullUav = null;
            var nullSrvs = stackalloc ID3D11ShaderResourceView*[3] { null, null, null };
            var nullCbs = stackalloc ID3D11Buffer*[2] { null, null };
            var sampler = _targets.LinearClampSampler;
            var fullGroupsX = (fullW + 7u) / 8u;
            var fullGroupsY = (fullH + 7u) / 8u;

            // Pass A0 (r16): Single-Pass 160x90x64 3D Froxel Volumetric Fog (Sun Mie + 3 Virtual Studio Lights).
            var elapsedSec = (float)((Stopwatch.GetTimestamp() - _startTimestamp) / (double)Stopwatch.Frequency);
            var froxelRan = false;
            if (runStudio && studioCfg.DebugViewMode == 0 && studioCfg.FroxelFogEnabled && studioCfg.FroxelDensity > 0.001f &&
                IsFroxelReady && _targets.EnsureFroxelVolume())
            {
                WriteCb(context, _froxelParamsCb, new FroxelParamsCb
                {
                    InvFroxelX = 1f / GpuTargetSet.FroxelW,
                    InvFroxelY = 1f / GpuTargetSet.FroxelH,
                    DepthSlices = GpuTargetSet.FroxelD,
                    ElapsedTime = elapsedSec,
                    FogColor = studioCfg.FogColor,
                    Density = Math.Clamp(studioCfg.FroxelDensity, 0f, 1.5f),
                    SunWorldDir = studioCfg.SunWorldDir,
                    Anisotropy = Math.Clamp(studioCfg.FroxelAnisotropy, 0.1f, 0.90f),
                    HeightFalloff = Math.Clamp(studioCfg.FogHeightFalloff, 0f, 1f),
                    LightScatter = Math.Clamp(studioCfg.FroxelLightScatter, 0f, 2f),
                    NoiseFlow = Math.Clamp(studioCfg.FroxelNoiseFlow, 0f, 1f),
                    MaxOpacity = Math.Clamp(studioCfg.FogMaxOpacity, 0.05f, 0.90f),
                    RigLight0PosRad = studioCfg.RigLight0PosRad,
                    RigLight0ColInt = studioCfg.RigLight0ColInt,
                    RigLight1PosRad = studioCfg.RigLight1PosRad,
                    RigLight1ColInt = studioCfg.RigLight1ColInt,
                    RigLight2PosRad = studioCfg.RigLight2PosRad,
                    RigLight2ColInt = studioCfg.RigLight2ColInt,
                    AutoSkyMatch = studioCfg.FogAutoSkyMatch ? 1f : 0f,
                    SunMieScale = Math.Clamp(studioCfg.FroxelSunMieScale, 0f, 1f),
                    Pad0 = 0f,
                    Pad1 = 0f,
                });
                var fCbs = stackalloc ID3D11Buffer*[2] { _gbuffer.CameraSnapshotCb, _froxelParamsCb };
                var fSrvs = stackalloc ID3D11ShaderResourceView*[2] { hdrSrv, _gbuffer.DepthSrv };
                var fUav = _targets.FroxelUav;
                context->CSSetShader(_froxelCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 2, fCbs);
                context->CSSetShaderResources(0, 2, fSrvs);
                context->CSSetUnorderedAccessViews(0, 1, &fUav, null);
                context->Dispatch((GpuTargetSet.FroxelW + 7u) / 8u, (GpuTargetSet.FroxelH + 7u) / 8u, 1);
                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 2, nullSrvs);
                context->CSSetConstantBuffers(0, 2, nullCbs);
                froxelRan = true;
            }
            // R16-F03: Reclaim the 7.03 MiB 3D Froxel Texture3D after 1.0s of elapsed wall-clock idle time (FPS-independent).
            if (froxelRan)
            {
                _froxelIdleSinceTimestamp = 0;
            }
            else if (_targets.HasFroxelTarget)
            {
                var nowTs = Stopwatch.GetTimestamp();
                if (_froxelIdleSinceTimestamp == 0)
                    _froxelIdleSinceTimestamp = nowTs;
                else if ((nowTs - _froxelIdleSinceTimestamp) >= Stopwatch.Frequency)
                {
                    _targets.ReleaseFroxelVolume();
                    _froxelIdleSinceTimestamp = 0;
                }
            }
            _profiler.MarkAfterFroxel(context);

            // F06: Automatically release the on-demand PreWaterDepth snapshot texture after 1.0s idle when not requested.
            var needPreWaterNow = studioCfg.NeedsPreWaterDepth;
            if (needPreWaterNow)
            {
                _preWaterIdleSinceTimestamp = 0;
            }
            else if (_gbuffer.HasPreWaterResource)
            {
                var nowTs = Stopwatch.GetTimestamp();
                if (_preWaterIdleSinceTimestamp == 0)
                    _preWaterIdleSinceTimestamp = nowTs;
                else if ((nowTs - _preWaterIdleSinceTimestamp) >= Stopwatch.Frequency)
                {
                    _gbuffer.ReleasePreWaterDepth();
                    _preWaterIdleSinceTimestamp = 0;
                }
            }

            // Pass A0b (r17): On-demand Half-Res Temporal Roof-Openness Stabilizer (zero VRAM when snow/probe off).
            // F11+F12+F13: True 21-tap Compare-Before-Interpolate PCF + multi-capture-safe ToneMapping frame continuity
            // + 3-tier PostDL/PostAuto/PreDL camera pairing + analytical PrevCamera reprojection.
            var hasVel = _gbuffer.HasVelocityBuffer && _gbuffer.VelocitySrv != null;
            var hasPrevDepth = _gbuffer.HasPrevDepthBuffer && _gbuffer.PrevDepthSrv != null;
            var hasRoofMapForPass = _gbuffer.HasRoofMap;
            var hasPrevCamForPass = _historyTracker.HasValidPrevCamera && _gbuffer.PrevCameraSnapshotCb != null;
            var roofPairing = RoofTemporalTracker.ResolveCameraPairing(_gbuffer.RoofMissedFrames, _gbuffer.LastToneRoofRank, hasPrevCamForPass);
            var roofUsesPrevCamForPass = hasRoofMapForPass && roofPairing == RoofCameraPairing.PrevCamera;
            var wantRoofTemporal = runStudio && hasRoofMapForPass && IsRoofTemporalReady &&
                                   (studioCfg.SnowAccumulationAmount > 0.005f || studioCfg.DebugViewMode is 2 or 3);
            var roofTemporalRan = false;
            if (wantRoofTemporal)
            {
                var rW = Math.Max(fullW / 2, 1u);
                var rH = Math.Max(fullH / 2, 1u);
                if (_targets.EnsureRoofTemporal(rW, rH, out var roofRecreated))
                {
                    var nowTs = Stopwatch.GetTimestamp();
                    var dtRoof = _lastRoofFrameTimestamp > 0
                        ? Math.Clamp((float)((nowTs - _lastRoofFrameTimestamp) / (double)Stopwatch.Frequency), 0.001f, 0.1f)
                        : (1f / 60f);
                    _lastRoofFrameTimestamp = nowTs;

                    var decision = _roofTemporalTracker.Evaluate(
                        currentFrame: _frameIndex,
                        currentCaptureSeq: captureSeq,
                        freshGBuffer: freshGBuffer,
                        hasPrevCamera: hasPrevCamForPass && _targets.RoofHistorySrv != null,
                        lastPrevCameraFrame: _historyTracker.LastPrevCameraFrame,
                        lastPrevCameraCaptureSeq: _historyTracker.LastPrevCameraCaptureSeq,
                        roofAgeFrames: _gbuffer.RoofMissedFrames,
                        roofRank: _gbuffer.LastToneRoofRank,
                        dtSeconds: dtRoof,
                        targetRecreated: roofRecreated);

                    if (decision.CanDispatch)
                    {
                        WriteCb(context, _roofTemporalCb, new RoofTemporalParamsCb
                        {
                            InvHalfW = 1f / rW,
                            InvHalfH = 1f / rH,
                            TemporalBlend = decision.EffectiveBlend,
                            HasHistory = decision.CanUseHistory ? 1f : 0f,
                            RoofUsesPrevCamera = decision.UsePrevCameraForRoof ? 1f : 0f,
                        });
                        var rtCbs = stackalloc ID3D11Buffer*[5]
                        {
                            _roofTemporalCb,
                            _gbuffer.CameraSnapshotCb,
                            (decision.CanUseHistory || decision.UsePrevCameraForRoof) ? _gbuffer.PrevCameraSnapshotCb : null,
                            _gbuffer.RoofMatrixSnapshotCb,
                            _gbuffer.RoofMatParamSnapshotCb,
                        };
                        var nullCbs5 = stackalloc ID3D11Buffer*[5] { null, null, null, null, null };
                        var rtSrvs = stackalloc ID3D11ShaderResourceView*[3]
                        {
                            _gbuffer.DepthSrv,
                            _gbuffer.RoofMapSrv,
                            _targets.RoofHistorySrv,
                        };
                        var rtUav = _targets.RoofTemporal.Uav;

                        context->CSSetShader(_roofTemporalCs, null, 0);
                        context->CSSetSamplers(0, 1, &sampler);
                        context->CSSetConstantBuffers(0, 5, rtCbs);
                        context->CSSetShaderResources(0, 3, rtSrvs);
                        context->CSSetUnorderedAccessViews(0, 1, &rtUav, null);
                        context->Dispatch((rW + 7u) / 8u, (rH + 7u) / 8u, 1);

                        context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                        context->CSSetShaderResources(0, 3, nullSrvs);
                        context->CSSetConstantBuffers(0, 5, nullCbs5);

                        var copiedHistory = false;
                        if (decision.CanWriteHistory && _targets.RoofHistoryTex != null && _targets.RoofTemporal.Tex != null)
                        {
                            context->CopyResource((ID3D11Resource*)_targets.RoofHistoryTex, (ID3D11Resource*)_targets.RoofTemporal.Tex);
                            copiedHistory = true;
                        }
                        _roofTemporalTracker.RecordDispatch(_frameIndex, captureSeq, in decision, copiedHistory);
                        roofTemporalRan = true;
                    }
                }
            }
            if (roofTemporalRan)
            {
                _roofTemporalIdleSinceTimestamp = 0;
            }
            else
            {
                _roofTemporalTracker.Invalidate();
                if (_targets.HasRoofTemporalTarget)
                {
                    var nowTs = Stopwatch.GetTimestamp();
                    if (_roofTemporalIdleSinceTimestamp == 0)
                        _roofTemporalIdleSinceTimestamp = nowTs;
                    else if ((nowTs - _roofTemporalIdleSinceTimestamp) >= Stopwatch.Frequency)
                    {
                        _targets.ReleaseRoofTemporal();
                        _roofTemporalIdleSinceTimestamp = 0;
                    }
                }
            }

            // Pass A0c (r18.5): Self-built 2048x2048 world-anchored top-down occlusion map (0.05 m / cell).
            // Scatters visible upward-facing surfaces from the live G-Buffer depth; studio_fx reads it at t12/t13.
            var worldRoofBound = false;
            if (runStudio && studioCfg.WorldRoofEnabled && IsWorldRoofReady && _hasFrameworkCameraPose &&
                _targets.EnsureWorldRoof() && _gbuffer.DepthSrv != null && _gbuffer.NormalSrv != null)
            {
                var pose = _lastFrameworkCameraPose.Position;
                var decision = _worldRoofTracker.BeginFrame(pose.X, pose.Z);
                if (decision.Clear)
                    _targets.ClearWorldRoof(context);
                var hasMatForRoof = _gbuffer.MaterialSrv != null;
                var hasSttForRoof = hasMatForRoof && _gbuffer.HasShaderTypeTable;
                WriteCb(context, _worldRoofParamsCb, new WorldRoofParamsCb
                {
                    InvW = 1f / fullW,
                    InvH = 1f / fullH,
                    CellSize = WorldRoofTracker.CellSize,
                    HalfExtent = WorldRoofTracker.HalfExtent,
                    OriginX = decision.OriginX,
                    OriginZ = decision.OriginZ,
                    HeightBias = WorldRoofTracker.HeightBias,
                    MaxAge = WorldRoofTracker.MaxAgeFrames,
                    GridSize = WorldRoofTracker.GridSize,
                    MaxDist = WorldRoofTracker.MaxDist,
                    HasMaterial = hasSttForRoof ? 1f : 0f,
                    Frame = decision.Frame,
                });
                var wrCbs = stackalloc ID3D11Buffer*[3]
                {
                    _gbuffer.CameraSnapshotCb,
                    _worldRoofParamsCb,
                    hasSttForRoof ? _gbuffer.LightDrawSnapshotCb : null,
                };
                var wrSrvs = stackalloc ID3D11ShaderResourceView*[3]
                {
                    _gbuffer.DepthSrv,
                    _gbuffer.NormalSrv,
                    hasMatForRoof ? _gbuffer.MaterialSrv : _targets.FallbackSrv,
                };
                var wrUavs = stackalloc ID3D11UnorderedAccessView*[2]
                {
                    _targets.WorldRoofHeightUav,
                    _targets.WorldRoofFrameUav,
                };
                var nullUavs2 = stackalloc ID3D11UnorderedAccessView*[2] { null, null };
                var nullSrvs3 = stackalloc ID3D11ShaderResourceView*[3] { null, null, null };
                var nullCbs3 = stackalloc ID3D11Buffer*[3] { null, null, null };
                context->CSSetShader(_worldRoofCs, null, 0);
                context->CSSetConstantBuffers(0, 3, wrCbs);
                context->CSSetShaderResources(0, 3, wrSrvs);
                context->CSSetUnorderedAccessViews(0, 2, wrUavs, null);
                context->Dispatch(fullGroupsX, fullGroupsY, 1);
                context->CSSetUnorderedAccessViews(0, 2, nullUavs2, null);
                context->CSSetShaderResources(0, 3, nullSrvs3);
                context->CSSetConstantBuffers(0, 3, nullCbs3);
                worldRoofBound = true;
            }

            // Pass A: 3D Virtual Studio Light (Fill + Rim + Rig + Contact Shadows + r14 Skin SSSS + r15 Object Motion Blur + r16 Weather/Froxel) -> t124.
            var sceneForDownstream = hdrSrv;
            var studioRan = false;
            if (runStudio && _targets.EnsureStudio(fullW, fullH))
            {
                var matSrv = _gbuffer.MaterialSrv;
                var albSrv = _gbuffer.AlbedoSrv;
                var hasMat = matSrv != null;
                var hasSttTable = _gbuffer.HasShaderTypeTable;
                var hasStt = hasMat && hasSttTable;
                var hasPrevCam = hasPrevCamForPass;
                var hasObjVel = hasVel && hasPrevCam;
                var hasRoofMap = hasRoofMapForPass;
                var roofUsesPrevCam = roofUsesPrevCamForPass;
                var waterCompareSrv = _gbuffer.WaterCompareDepthSrv;
                // F07 + F09: Strictly require same captureSeq AND freshGBuffer (no 2-frame grace reuse)
                // between PreWaterDepth snapshot and live depth.
                var hasDww = _gbuffer.HasWaterCompareDepthFor(captureSeq, freshGBuffer, canUse3D, needPreWaterNow) && waterCompareSrv != null;
                Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                    Requested: needPreWaterNow,
                    Dispatched: true,
                    HasMaterialBuffer: hasMat,
                    HasShaderTypeTable: hasSttTable,
                    HasRoofMap: hasRoofMap,
                    HasWaterCompareDepth: hasDww).ToBits());
                var roofPairedForRain = hasRoofMap && RoofTemporalTracker.CanDrawEaves(freshGBuffer, roofPairing, _frameIndex, _historyTracker.LastPrevCameraFrame);
                if (!roofPairedForRain)
                    studioCfg.RainHaze = studioCfg.RainCurtain = 0;
                var nowTrialMs = Environment.TickCount64;
                var customRainReady = roofPairedForRain && studioCfg.RainCurtain > 0.005f;
                // Zero-double-rain cold-start guard: if native rain was NOT hidden earlier in this frame (!CanHide),
                // keep Frame 1 native-only while still marking StudioFX ready so Frame 2 switches cleanly!
                if (customRainReady && trial?.UsesCustom == true && !trial.CanHide(nowTrialMs))
                {
                    studioCfg.RainCurtain = 0;
                    studioCfg.RainHaze = 0;
                }
                bool updateEaves = false;
                float eaveDelta = 0;
                long eaveTick = Stopwatch.GetTimestamp();
                if (studioCfg.EaveDripDebug || studioCfg.EaveDripAmount > 0.005f)
                {
                    bool paired = hasRoofMap && RoofTemporalTracker.CanDrawEaves(
                        freshGBuffer, roofPairing, _frameIndex, _historyTracker.LastPrevCameraFrame);
                    _eavePairInfo = !hasRoofMap ? "缺屋顶图" : !paired ? "跳过未配对帧" :
                        roofUsesPrevCam ? "上一帧相机" : "当前帧相机";
                    updateEaves = paired && _eaveCs != null && _targets.EnsureEaves();
                    if (paired && !updateEaves) _eavePairInfo = "锚点缓存不可用";
                    if (updateEaves && _lastEaveTick != 0)
                    {
                        var seconds = (eaveTick - _lastEaveTick) / (double)Stopwatch.Frequency;
                        if (seconds < 0.25) eaveDelta = (float)seconds;
                    }
                    if (!updateEaves)
                    {
                        studioCfg.EaveDripAmount = 0;
                        studioCfg.EaveDripDebug = false;
                    }
                }
                else _lastEaveTick = 0;
                UpdateStudioCb(context, studioCfg, fullW, fullH, hasMat, albSrv != null, hasStt, hasObjVel, elapsedSec, froxelRan, hasRoofMap, hasDww, roofUsesPrevCam, roofTemporalRan, eaveDelta, worldRoofBound);
                var cbs = stackalloc ID3D11Buffer*[7]
                {
                    _gbuffer.CameraSnapshotCb,
                    _studioParamsCb,
                    hasStt ? _gbuffer.LightDrawSnapshotCb : null,
                    (hasObjVel || roofUsesPrevCam) ? _gbuffer.PrevCameraSnapshotCb : null,
                    hasRoofMap ? _gbuffer.RoofMatrixSnapshotCb : null,
                    hasRoofMap ? _gbuffer.RoofMatParamSnapshotCb : null,
                    worldRoofBound ? _worldRoofParamsCb : null,
                };
                var nullCbs7 = stackalloc ID3D11Buffer*[7] { null, null, null, null, null, null, null };
                var srvs = stackalloc ID3D11ShaderResourceView*[14]
                {
                    hdrSrv,
                    _gbuffer.DepthSrv,
                    _gbuffer.NormalSrv,
                    matSrv != null ? matSrv : _targets.FallbackSrv,
                    albSrv != null ? albSrv : _targets.FallbackSrv,
                    hasStt ? _gbuffer.ShaderTypeParamSrv : null,
                    hasObjVel ? _gbuffer.VelocitySrv : _targets.FallbackSrv,
                    froxelRan ? _targets.FroxelSrv : null,
                    hasRoofMap ? _gbuffer.RoofMapSrv : _targets.FallbackSrv,
                    hasDww ? waterCompareSrv : _targets.FallbackSrv,
                    roofTemporalRan ? _targets.RoofTemporal.Srv : _targets.FallbackSrv,
                    null, // t11, bound after writing the anchor atlas
                    worldRoofBound ? _targets.WorldRoofHeightSrv : null,
                    worldRoofBound ? _targets.WorldRoofFrameSrv : null,
                };
                var nullSrvs14 = stackalloc ID3D11ShaderResourceView*[14] { null, null, null, null, null, null, null, null, null, null, null, null, null, null };
                var uav = _targets.Studio.Uav;

                if (updateEaves)
                {
                    // Same camera, roof resources and constants as Studio. Never bind
                    // a texture for reading and writing in the same dispatch.
                    var previous = eaveDelta > 0 ? _targets.EaveRead : null;
                    var next = _targets.EaveWrite;
                    context->CSSetShader(_eaveCs, null, 0);
                    context->CSSetConstantBuffers(0, 6, cbs);
                    context->CSSetShaderResources(8, 1, srvs + 8);
                    context->CSSetShaderResources(11, 1, &previous);
                    context->CSSetUnorderedAccessViews(0, 1, &next, null);
                    context->Dispatch(GpuTargetSet.EaveSide / 8, GpuTargetSet.EaveSide / 8, 1);
                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    _targets.SwapEaves();
                    _lastEaveTick = eaveTick;
                    srvs[11] = _targets.EaveRead;
                }
                context->CSSetShader(_studioCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 7, cbs);
                context->CSSetShaderResources(0, 14, srvs);
                context->CSSetUnorderedAccessViews(0, 1, &uav, null);
                context->Dispatch(fullGroupsX, fullGroupsY, 1);

                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 14, nullSrvs14);
                context->CSSetConstantBuffers(0, 7, nullCbs7);

                var sSrv = _targets.Studio.Srv;
                context->PSSetShaderResources(StudioFxSrvSlot, 1, &sSrv);
                var isDebugView = studioCfg.DebugViewMode != 0;
                sceneForDownstream = isDebugView ? hdrSrv : sSrv;
                studioRan = !isDebugView;
                if (studioRan && customRainReady && trial?.UsesCustom == true)
                    trial.MarkCustom(Environment.TickCount64);
            }
            else
            {
                Volatile.Write(ref _snowMaskDiagBits, new SnowMaskDiagnosticSnapshot(
                    Requested: needPreWaterNow,
                    Dispatched: false,
                    HasMaterialBuffer: false,
                    HasShaderTypeTable: false,
                    HasRoofMap: false,
                    HasWaterCompareDepth: false).ToBits());
                context->PSSetShaderResources(StudioFxSrvSlot, 1, &hdrSrv);
            }
            _profiler.MarkAfterStudio(context);

            // Pass B: Full-Res Compute Physical Cinema DoF + 5x5 CoC Tent Filter -> t122.
            if (runDof && _targets.EnsureDof(fullW, fullH))
            {
                UpdateDofConstantBuffer(context, dofCfg, fullW, fullH);
                var dofCbs = stackalloc ID3D11Buffer*[2] { _gbuffer.CameraSnapshotCb, _dofParamsCb };
                var dofSrvs = stackalloc ID3D11ShaderResourceView*[2] { sceneForDownstream, _gbuffer.DepthSrv };
                var dofUav = _targets.Dof.Uav;

                context->CSSetShader(_dofCs, null, 0);
                context->CSSetSamplers(0, 1, &sampler);
                context->CSSetConstantBuffers(0, 2, dofCbs);
                context->CSSetShaderResources(0, 2, dofSrvs);
                context->CSSetUnorderedAccessViews(0, 1, &dofUav, null);
                context->Dispatch(fullGroupsX, fullGroupsY, 1);

                context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                context->CSSetShaderResources(0, 2, nullSrvs);
                context->CSSetConstantBuffers(0, 2, nullCbs);

                var dofFinalSrv = _targets.Dof.Srv;
                if (_dofTentCs != null && _dofTentCb != null && _targets.DofSmooth.IsAllocated)
                {
                    var tentCb = _dofTentCb;
                    var tentSrv = _targets.Dof.Srv;
                    var tentUav = _targets.DofSmooth.Uav;

                    context->CSSetShader(_dofTentCs, null, 0);
                    context->CSSetConstantBuffers(0, 1, &tentCb);
                    context->CSSetShaderResources(0, 1, &tentSrv);
                    context->CSSetUnorderedAccessViews(0, 1, &tentUav, null);
                    context->Dispatch(fullGroupsX, fullGroupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 1, nullSrvs);
                    context->CSSetConstantBuffers(0, 1, nullCbs);
                    dofFinalSrv = _targets.DofSmooth.Srv;
                }

                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &dofFinalSrv);
                sceneForDownstream = dofFinalSrv;
                Interlocked.Increment(ref _dofDispatchCount);
            }
            else
            {
                context->PSSetShaderResources(CinemaDofSrvSlot, 1, &sceneForDownstream);
            }
            _profiler.MarkAfterDof(context);

            // Pass C: Half-Res Compute SSGI + Contact SSAO + Temporal Bilateral Blur -> t121.
            if (runSsgi)
            {
                var targetHalfW = Math.Max(fullW / 2, 1u);
                var targetHalfH = Math.Max(fullH / 2, 1u);
                if (_targets.EnsureSsgiHalfRes(targetHalfW, targetHalfH, _historyTracker) &&
                    UpdateSsgiConstantBuffers(context, ssgiCfg, targetHalfW, targetHalfH, freshGBuffer, captureSeq))
                {
                    var groupsX = (targetHalfW + 7u) / 8u;
                    var groupsY = (targetHalfH + 7u) / 8u;

                    var cbs = stackalloc ID3D11Buffer*[2] { _gbuffer.CameraSnapshotCb, _ssgiParamsCb };
                    var srvs1 = stackalloc ID3D11ShaderResourceView*[3] { hdrSrv, _gbuffer.DepthSrv, _gbuffer.NormalSrv };
                    var uav1 = _targets.SsgiRaw.Uav;

                    context->CSSetShader(_computeCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 2, cbs);
                    context->CSSetShaderResources(0, 3, srvs1);
                    context->CSSetUnorderedAccessViews(0, 1, &uav1, null);
                    context->Dispatch(groupsX, groupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 3, nullSrvs);

                    WriteCb(context, _motionParamsCb, new MotionParamsCb
                    {
                        HasVelocityTex = hasVel ? 1f : 0f,
                        HasPrevDepthTex = hasPrevDepth ? 1f : 0f,
                    });
                    var nullSrvs6 = stackalloc ID3D11ShaderResourceView*[6] { null, null, null, null, null, null };
                    var nullCbs4 = stackalloc ID3D11Buffer*[4] { null, null, null, null };
                    var blurCbs = stackalloc ID3D11Buffer*[4] { _blurParamsCb, _gbuffer.CameraSnapshotCb, _gbuffer.PrevCameraSnapshotCb, _motionParamsCb };
                    var srvs2 = stackalloc ID3D11ShaderResourceView*[6]
                    {
                        _targets.SsgiRaw.Srv,
                        _gbuffer.DepthSrv,
                        _gbuffer.NormalSrv,
                        _targets.SsgiHistorySrv,
                        hasVel ? _gbuffer.VelocitySrv : _targets.FallbackSrv,
                        hasPrevDepth ? _gbuffer.PrevDepthSrv : _targets.FallbackSrv,
                    };
                    var uav2 = _targets.SsgiBlur.Uav;

                    context->CSSetShader(_blurCs, null, 0);
                    context->CSSetConstantBuffers(0, 4, blurCbs);
                    context->CSSetShaderResources(0, 6, srvs2);
                    context->CSSetUnorderedAccessViews(0, 1, &uav2, null);
                    context->Dispatch(groupsX, groupsY, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 6, nullSrvs6);
                    context->CSSetConstantBuffers(0, 4, nullCbs4);

                    if (freshGBuffer && _targets.SsgiHistoryTex != null && _targets.SsgiBlur.Tex != null)
                    {
                        context->CopyResource((ID3D11Resource*)_targets.SsgiHistoryTex, (ID3D11Resource*)_targets.SsgiBlur.Tex);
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

                    var finalSrv = _targets.SsgiBlur.Srv;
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
            _profiler.MarkAfterSsgi(context);

            // Pass D0: Half-Res Compute Material-Aware SSR & Rain Wet Ground -> t126.
            var ssrRan = false;
            if (runSsr)
            {
                var sW = Math.Max(fullW / 2, 1u);
                var sH = Math.Max(fullH / 2, 1u);
                if (_targets.EnsureSsr(sW, sH))
                {
                    var matSrv = _gbuffer.MaterialSrv;
                    var albSrv = _gbuffer.AlbedoSrv;
                    var hasStt = matSrv != null && _gbuffer.HasShaderTypeTable;
                    var ssrPairedRoof = hasRoofMapForPass &&
                                        RoofTemporalTracker.CanDrawEaves(freshGBuffer, roofPairing, _frameIndex, _historyTracker.LastPrevCameraFrame) &&
                                        _gbuffer.RoofMapSrv != null &&
                                        _gbuffer.RoofMatrixSnapshotCb != null &&
                                        _gbuffer.RoofMatParamSnapshotCb != null;
                    var ssrRoofPrevCam = ssrPairedRoof && roofUsesPrevCamForPass;
                    UpdateSsrCb(context, ssrCfg, sW, sH, matSrv != null, albSrv != null, hasStt, elapsedSec, ssrPairedRoof, ssrRoofPrevCam);
                    var sCbs = stackalloc ID3D11Buffer*[6]
                    {
                        _gbuffer.CameraSnapshotCb,
                        _ssrParamsCb,
                        hasStt ? _gbuffer.LightDrawSnapshotCb : null,
                        ssrRoofPrevCam ? _gbuffer.PrevCameraSnapshotCb : null,
                        ssrPairedRoof ? _gbuffer.RoofMatrixSnapshotCb : null,
                        ssrPairedRoof ? _gbuffer.RoofMatParamSnapshotCb : null,
                    };
                    var nullCbs6Ssr = stackalloc ID3D11Buffer*[6] { null, null, null, null, null, null };
                    var sSrvs = stackalloc ID3D11ShaderResourceView*[7]
                    {
                        sceneForDownstream,
                        _gbuffer.DepthSrv,
                        _gbuffer.NormalSrv,
                        matSrv != null ? matSrv : _targets.FallbackSrv,
                        albSrv != null ? albSrv : _targets.FallbackSrv,
                        hasStt ? _gbuffer.ShaderTypeParamSrv : null,
                        ssrPairedRoof ? _gbuffer.RoofMapSrv : _targets.FallbackSrv,
                    };
                    var nullSrvs7Ssr = stackalloc ID3D11ShaderResourceView*[7] { null, null, null, null, null, null, null };
                    var sUav = _targets.Ssr.Uav;

                    context->CSSetShader(_ssrCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 6, sCbs);
                    context->CSSetShaderResources(0, 7, sSrvs);
                    context->CSSetUnorderedAccessViews(0, 1, &sUav, null);
                    context->Dispatch((sW + 7u) / 8u, (sH + 7u) / 8u, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 7, nullSrvs7Ssr);
                    context->CSSetConstantBuffers(0, 6, nullCbs6Ssr);

                    var sFinal = _targets.Ssr.Srv;

                    // Pass D0b (r15): Half-Res Motion-Vector Temporal SSR Denoiser (silky zero-shimmer reflections).
                    if (ssrCfg.TemporalBlend > 0.01f && IsSsrTemporalReady && _targets.EnsureSsrTemporal(sW, sH, out var ssrRecreated))
                    {
                        if (ssrRecreated)
                            _hasValidSsrHistory = false;
                        var useSsrHistory = _hasValidSsrHistory &&
                                            freshGBuffer &&
                                            _historyTracker.HasValidPrevCamera &&
                                            _targets.SsrHistorySrv != null;
                        // Preserve lively animated raindrop ripples by capping temporal smear during active rain.
                        var effSsrTemporal = (ssrCfg.Wetness > 0.1f && ssrCfg.RippleStrength > 0.05f)
                            ? Math.Min(Math.Clamp(ssrCfg.TemporalBlend, 0f, 0.92f), 0.42f)
                            : Math.Clamp(ssrCfg.TemporalBlend, 0f, 0.92f);
                        WriteCb(context, _ssrTemporalCb, new SsrTemporalParamsCb
                        {
                            InvHalfW = 1f / sW,
                            InvHalfH = 1f / sH,
                            TemporalBlend = effSsrTemporal,
                            HasHistory = useSsrHistory ? 1f : 0f,
                            HasVelocityTex = hasVel ? 1f : 0f,
                            HasPrevDepthTex = hasPrevDepth ? 1f : 0f,
                        });
                        var stCbs = stackalloc ID3D11Buffer*[3] { _ssrTemporalCb, _gbuffer.CameraSnapshotCb, _gbuffer.PrevCameraSnapshotCb };
                        var stSrvs = stackalloc ID3D11ShaderResourceView*[5]
                        {
                            _targets.Ssr.Srv,
                            _gbuffer.DepthSrv,
                            _targets.SsrHistorySrv,
                            hasVel ? _gbuffer.VelocitySrv : _targets.FallbackSrv,
                            hasPrevDepth ? _gbuffer.PrevDepthSrv : _targets.FallbackSrv,
                        };
                        var nullSrvs5 = stackalloc ID3D11ShaderResourceView*[5] { null, null, null, null, null };
                        var stUav = _targets.SsrTemporal.Uav;

                        context->CSSetShader(_ssrTemporalCs, null, 0);
                        context->CSSetSamplers(0, 1, &sampler);
                        context->CSSetConstantBuffers(0, 3, stCbs);
                        context->CSSetShaderResources(0, 5, stSrvs);
                        context->CSSetUnorderedAccessViews(0, 1, &stUav, null);
                        context->Dispatch((sW + 7u) / 8u, (sH + 7u) / 8u, 1);

                        context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                        context->CSSetShaderResources(0, 5, nullSrvs5);
                        context->CSSetConstantBuffers(0, 3, nullCbs6Ssr);

                        if (freshGBuffer && _targets.SsrHistoryTex != null && _targets.SsrTemporal.Tex != null)
                        {
                            context->CopyResource((ID3D11Resource*)_targets.SsrHistoryTex, (ID3D11Resource*)_targets.SsrTemporal.Tex);
                            _hasValidSsrHistory = true;
                        }
                        else
                        {
                            _hasValidSsrHistory = false;
                        }
                        sFinal = _targets.SsrTemporal.Srv;
                    }
                    else
                    {
                        _hasValidSsrHistory = false;
                    }

                    context->PSSetShaderResources(SsrSrvSlot, 1, &sFinal);
                    ssrRan = true;
                    Interlocked.Increment(ref _ssrDispatchCount);
                }
            }
            if (!ssrRan)
                _hasValidSsrHistory = false;
            if (!ssrRan && _targets.FallbackSrv != null)
            {
                var fb = _targets.FallbackSrv;
                context->PSSetShaderResources(SsrSrvSlot, 1, &fb);
            }
            _profiler.MarkAfterSsr(context);

            // Pass D: Quarter-Res Physical Cinema Bloom + Anamorphic Flare + 35mm Halation + 3D God Rays -> t123.
            var bloomRan = false;
            if (runBloom)
            {
                var qW = Math.Max(fullW / 4, 1u);
                var qH = Math.Max(fullH / 4, 1u);
                if (_targets.EnsureBloom(qW, qH))
                {
                    var hasDepth = canUse3D && _gbuffer.DepthSrv != null;
                    var hasLightCb = hasDepth && _gbuffer.HasLightSnapshot && _gbuffer.CameraSnapshotCb != null;
                    UpdateBloomCb(context, bloomCfg, qW, qH, hasDepth, hasLightCb);
                    var bCbs = stackalloc ID3D11Buffer*[3]
                    {
                        _bloomParamsCb,
                        hasLightCb ? _gbuffer.CameraSnapshotCb : null,
                        hasLightCb ? _gbuffer.LightSnapshotCb : null,
                    };
                    var nullCbs3 = stackalloc ID3D11Buffer*[3] { null, null, null };
                    var bSrvs = stackalloc ID3D11ShaderResourceView*[2] { sceneForDownstream, hasDepth ? _gbuffer.DepthSrv : _targets.FallbackSrv };
                    var bUav = _targets.Bloom.Uav;

                    context->CSSetShader(_bloomCs, null, 0);
                    context->CSSetSamplers(0, 1, &sampler);
                    context->CSSetConstantBuffers(0, 3, bCbs);
                    context->CSSetShaderResources(0, 2, bSrvs);
                    context->CSSetUnorderedAccessViews(0, 1, &bUav, null);
                    context->Dispatch((qW + 7u) / 8u, (qH + 7u) / 8u, 1);

                    context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
                    context->CSSetShaderResources(0, 2, nullSrvs);
                    context->CSSetConstantBuffers(0, 3, nullCbs3);

                    var bFinal = _targets.Bloom.Srv;
                    context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &bFinal);
                    bloomRan = true;
                }
            }
            if (!bloomRan && _targets.FallbackSrv != null)
            {
                var fb = _targets.FallbackSrv;
                context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &fb);
            }

            _profiler.EndFrame(context);
            _gbuffer.SnapshotPrevCamera(context, _frameIndex, captureSeq, freshGBuffer, canUse3D, _historyTracker);

            var lutReady = _targets.BindLutIfEnabled(context, LutSrvSlot, filmCfg.LutEnabled);

            // r14/r15 read-only G-Buffer / Motion Vector probe: bind requested slot to t125 only when probe debug view is active.
            // ProbeSlotIndex 99 = r15 native Motion Vector (sVelocity.T).
            ID3D11ShaderResourceView* probeSrv = filmCfg.ProbeSlotIndex == 99
                ? _gbuffer.VelocitySrv
                : (filmCfg.ProbeSlotIndex is >= 1 and < GBufferCapture.ProbeSlotCount
                    ? _gbuffer.GetProbeSrv(filmCfg.ProbeSlotIndex)
                    : null);
            if (probeSrv == null)
                probeSrv = _targets.FallbackSrv;
            if (probeSrv != null)
                context->PSSetShaderResources(MaterialProbeSrvSlot, 1, &probeSrv);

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
                if (anyCompute)
                {
                    // Restore caller's CS bindings cleanly (clear SRVs before restoring UAVs to avoid DX11 hazard warnings).
                    context->CSSetShaderResources(0, 14, clearCsSrvs);
                    context->CSSetUnorderedAccessViews(0, 1, &savedCsUav, null);
                    context->CSSetShaderResources(0, 14, savedCsSrvs);
                    context->CSSetConstantBuffers(0, 7, savedCsCbs);
                    context->CSSetSamplers(0, 1, &savedCsSampler);
                    context->CSSetShader(savedCs, null, 0);

                    if (savedCs != null) savedCs->Release();
                    if (savedCsSampler != null) savedCsSampler->Release();
                    if (savedCsUav != null) savedCsUav->Release();
                    for (var i = 0; i < 7; i++)
                        if (savedCsCbs[i] != null) savedCsCbs[i]->Release();
                    for (var i = 0; i < 14; i++)
                        if (savedCsSrvs[i] != null) savedCsSrvs[i]->Release();
                }
            }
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
            ProbeChannelMode = Math.Clamp(cfg.ProbeChannelMode, 0, 4),
        };

        WriteCb(context, _filmCb, cb);
        var filmBuf = _filmCb;
        context->PSSetConstantBuffers(FilmCbSlot, 1, &filmBuf);

        if (_targets.LinearClampSampler != null)
        {
            var psLinearSamp = _targets.LinearClampSampler;
            context->PSSetSamplers(15, 1, &psLinearSamp);
        }
    }

    private void UpdateSsrCb(ID3D11DeviceContext* context, SsrSettings cfg, uint sW, uint sH, bool hasMaterialTex, bool hasAlbedoTex, bool hasShaderTypeTable, float elapsedSec, bool hasRoofMap, bool roofUsesPrevCamera)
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
            MaterialAware = cfg.MaterialAware ? 1f : 0f,
            DryMaterialStrength = Math.Clamp(cfg.DryMaterialStrength, 0f, 1.5f),
            HasMaterialTex = hasMaterialTex ? 1f : 0f,
            HasAlbedoTex = hasAlbedoTex ? 1f : 0f,
            AutoRainRoofAware = cfg.AutoRainRoofAware ? 1f : 0f,
            HasShaderTypeTable = hasShaderTypeTable ? 1f : 0f,
            ElapsedTime = elapsedSec,
            RippleStrength = Math.Clamp(cfg.RippleStrength, 0f, 1.5f),
            HasRoofMap = hasRoofMap ? 1f : 0f,
            RoofUsesPrevCamera = roofUsesPrevCamera ? 1f : 0f,
        });
    }

    private void UpdateStudioCb(ID3D11DeviceContext* context, StudioAtmoSettings cfg, uint fullW, uint fullH, bool hasMaterialTex, bool hasAlbedoTex, bool hasShaderTypeTable, bool hasVelocityTex, float elapsedSec, bool froxelActive, bool hasRoofMap, bool hasDepthWithWater, bool roofUsesPrevCamera, bool hasStabilizedRoof, float eaveDelta, bool worldRoofEnabled = false)
    {
        WriteCb(context, _studioParamsCb, new StudioAtmoParamsCb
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
            SsssIntensity = cfg.SsssEnabled ? Math.Clamp(cfg.SsssIntensity, 0f, 1.5f) : 0f,
            SsssRadius = Math.Clamp(cfg.SsssRadius, 0.5f, 2.5f),
            HasMaterialTex = hasMaterialTex ? 1f : 0f,
            HasAlbedoTex = hasAlbedoTex ? 1f : 0f,
            HasShaderTypeTable = hasShaderTypeTable ? 1f : 0f,
            DebugMaterialClassify = (float)cfg.DebugViewMode,
            LocalMaskEnable = cfg.LocalMaskEnabled ? 1f : 0f,
            LocalMaskPreview = cfg.LocalMaskEnabled && cfg.LocalMaskPreview ? 1f : 0f,
            LocalMaskRadius = Math.Clamp(cfg.LocalMaskRadius, 0.8f, 12f),
            LocalMaskFeather = Math.Clamp(cfg.LocalMaskFeather, 0.2f, 6f),
            LocalSubjectEv = Math.Clamp(cfg.LocalSubjectExposure, -1.5f, 1.5f),
            LocalBackgroundEv = Math.Clamp(cfg.LocalBackgroundExposure, -1.5f, 1.5f),
            LocalSkyEv = Math.Clamp(cfg.LocalSkyExposure, -1.5f, 1.5f),
            ObjectMotionBlur = cfg.ObjectMotionBlurEnabled ? Math.Clamp(cfg.ObjectMotionBlurStrength, 0f, 1.5f) : 0f,
            HasVelocityTex = hasVelocityTex ? 1f : 0f,
            ElapsedTime = elapsedSec,
            LensRainAmount = Math.Clamp(cfg.LensRainAmount, 0f, 1.5f),
            FroxelEnable = froxelActive ? 1f : 0f,
            HasRoofMap = hasRoofMap ? 1f : 0f,
            HasDepthWithWater = hasDepthWithWater ? 1f : 0f,
            SnowAccumulationAmount = Math.Clamp(cfg.SnowAccumulationAmount, 0f, 1.5f),
            SnowSparkleIntensity = Math.Clamp(cfg.SnowSparkleIntensity, 0f, 1f),
            FogAutoSkyMatch = cfg.FogAutoSkyMatch ? 1f : 0f,
            RoofUsesPrevCamera = roofUsesPrevCamera ? 1f : 0f,
            HasStabilizedRoof = hasStabilizedRoof ? 1f : 0f,
            EaveDripAmount = Math.Clamp(cfg.EaveDripAmount, 0f, 1.5f),
            RainHaze = cfg.RainHaze,
            RainParams = new Vector4(cfg.RainCurtain, cfg.LayerTime, cfg.LayerOffset.X, cfg.LayerOffset.Y),
            EaveDelta = eaveDelta,
            EaveDripDebug = cfg.EaveDripDebug ? 1f : 0f,
            EaveWindX = Math.Clamp(cfg.EaveWindXZ.X, -1.5f, 1.5f),
            EaveWindZ = Math.Clamp(cfg.EaveWindXZ.Y, -1.5f, 1.5f),
            EaveStreamRatio = Math.Clamp(cfg.EaveStreamRatio, 0f, 1f),
            WorldRoofEnable = worldRoofEnabled ? 1f : 0f,
        });
    }

    private void UpdateBloomCb(ID3D11DeviceContext* context, BloomSettings cfg, uint qW, uint qH, bool hasDepth, bool hasLightCb)
    {
        WriteCb(context, _bloomParamsCb, new BloomParamsCb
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
            HasLightCb = hasLightCb ? 1f : 0f,
        });
    }

    private void UpdateDofConstantBuffer(ID3D11DeviceContext* context, CinemaDofComputeSettings cfg, uint fullW, uint fullH)
    {
        WriteCb(context, _dofParamsCb, new CinemaDofParamsCb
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
        });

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

    private static bool WriteCb<T>(ID3D11DeviceContext* context, ID3D11Buffer* cb, T value) where T : unmanaged =>
        GpuTargetSet.WriteConstantBuffer(context, cb, value);

    private void BindFallback(ID3D11DeviceContext* context)
    {
        var srv = _targets.FallbackSrv;
        if (srv != null)
        {
            context->PSSetShaderResources(SsgiSrvSlot, 1, &srv);
            context->PSSetShaderResources(CinemaBloomSrvSlot, 1, &srv);
        }
    }

    private bool CreateConstantBuffers(ID3D11Device* device)
    {
        _ssgiParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(SsgiParamsCb));
        _blurParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(BlurParamsCb));
        _motionParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(MotionParamsCb));
        _dofParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(CinemaDofParamsCb));
        _dofTentCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(BlurParamsCb));
        _studioParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(StudioAtmoParamsCb));
        _froxelParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(FroxelParamsCb));
        _bloomParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(BloomParamsCb));
        _ssrParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(SsrParamsCb));
        _ssrTemporalCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(SsrTemporalParamsCb));
        _roofTemporalCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(RoofTemporalParamsCb));
        _worldRoofParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(WorldRoofParamsCb));
        _filmCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(FilmGradingCb));
        return _ssgiParamsCb != null && _blurParamsCb != null && _filmCb != null;
    }

    public void Dispose()
    {
        lock (_gpuLock)
        {
            IsReady = false;
            _hasValidSsrHistory = false;
            _roofTemporalTracker.Invalidate();
            _profiler.Dispose();
            _gbuffer.Dispose();
            _historyTracker.InvalidateAll();
            _targets.Dispose();

            if (_filmCb != null) { _filmCb->Release(); _filmCb = null; }
            if (_worldRoofParamsCb != null) { _worldRoofParamsCb->Release(); _worldRoofParamsCb = null; }
            if (_roofTemporalCb != null) { _roofTemporalCb->Release(); _roofTemporalCb = null; }
            if (_ssrTemporalCb != null) { _ssrTemporalCb->Release(); _ssrTemporalCb = null; }
            if (_ssrParamsCb != null) { _ssrParamsCb->Release(); _ssrParamsCb = null; }
            if (_bloomParamsCb != null) { _bloomParamsCb->Release(); _bloomParamsCb = null; }
            if (_studioParamsCb != null) { _studioParamsCb->Release(); _studioParamsCb = null; }
            if (_froxelParamsCb != null) { _froxelParamsCb->Release(); _froxelParamsCb = null; }
            if (_dofTentCb != null) { _dofTentCb->Release(); _dofTentCb = null; }
            if (_dofParamsCb != null) { _dofParamsCb->Release(); _dofParamsCb = null; }
            if (_motionParamsCb != null) { _motionParamsCb->Release(); _motionParamsCb = null; }
            if (_blurParamsCb != null) { _blurParamsCb->Release(); _blurParamsCb = null; }
            if (_ssgiParamsCb != null) { _ssgiParamsCb->Release(); _ssgiParamsCb = null; }

            if (_froxelCs != null) { _froxelCs->Release(); _froxelCs = null; }
            if (_worldRoofCs != null) { _worldRoofCs->Release(); _worldRoofCs = null; }
            if (_roofTemporalCs != null) { _roofTemporalCs->Release(); _roofTemporalCs = null; }
            if (_ssrTemporalCs != null) { _ssrTemporalCs->Release(); _ssrTemporalCs = null; }
            if (_ssrCs != null) { _ssrCs->Release(); _ssrCs = null; }
            if (_bloomCs != null) { _bloomCs->Release(); _bloomCs = null; }
            if (_eaveCs != null) { _eaveCs->Release(); _eaveCs = null; }
            if (_studioCs != null) { _studioCs->Release(); _studioCs = null; }
            if (_dofTentCs != null) { _dofTentCs->Release(); _dofTentCs = null; }
            if (_dofCs != null) { _dofCs->Release(); _dofCs = null; }
            if (_blurCs != null) { _blurCs->Release(); _blurCs = null; }
            if (_computeCs != null) { _computeCs->Release(); _computeCs = null; }
        }
    }
}
