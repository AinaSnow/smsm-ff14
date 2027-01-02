using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
using TerraFX.Interop.DirectX;

namespace SMSM.Dalamud;

/// <summary>
/// Dedicated DX11 Compute sub-pipeline for SMSM Weather &amp; Rain (split out of SsgiPipeline):
/// - Pass W0: Self-built 2048x2048 world-anchored top-down occlusion map (world_roof_compute)
/// - Pass W1: World-space 384x384 (0.18 m) eave anchor ring buffer (eave_anchors_compute)
/// - Pass W2: Full-res 3D wind-driven space rain, courtyard haze, eave drips &amp; lens raindrops (weather_rain_compute)
/// Also owns render-thread takeover readiness signaling for weather.shpk PS0/PS1 replacement shaders.
/// </summary>
internal sealed unsafe class WeatherRainPipeline : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct WorldRoofParamsCb
    {
        public float InvW, InvH, CellSize, HalfExtent;
        public float OriginX, OriginZ, HeightBias, MaxAge;
        public float GridSize, MaxDist, HasMaterial, Pad2;
        public uint Frame, Pad3, Pad4, Pad5;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EaveAnchorParamsCb
    {
        public float RoofUsesPrevCamera, EaveDelta, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PuddleFieldParamsCb
    {
        public float InvFullW, InvFullH, ElapsedTime, PuddleAmount;
        public float PorousDampAmount, SkyRippleAmount, EaveRippleAmount, HasMaterialTex;
        public float HasAlbedoTex, HasShaderTypeTable, HasRoofMap, RoofUsesPrevCamera;
        public float HasDepthWithWater, HasEaveAtlas, WorldRoofEnable, GustPulse;
        public float EaveWindX, EaveWindZ, Pad0, Pad1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WeatherRainParamsCb
    {
        public float InvFullW, InvFullH, ElapsedTime, LensRainAmount;
        public float HasMaterialTex, HasShaderTypeTable, HasRoofMap, RoofUsesPrevCamera;
        public float EaveDripAmount, EaveDripDebug, EaveWindX, EaveWindZ;
        public float EaveStreamRatio, RainHaze, RainTiltX, RainTiltZ;
        public Vector4 RainParams;
        public float WorldRoofEnable, GustPulse, FogActive, HasPuddleField;
    }

    private readonly IPluginLog _log;
    private readonly WorldRoofTracker _worldRoofTracker;
    private readonly Action? _onTakeoverStateChanged;

    private ID3D11ComputeShader* _worldRoofCs;
    private ID3D11ComputeShader* _eaveCs;
    private ID3D11ComputeShader* _puddleFieldCs;
    private ID3D11ComputeShader* _weatherRainCs;
    private ID3D11Buffer* _worldRoofParamsCb;
    private ID3D11Buffer* _eaveParamsCb;
    private ID3D11Buffer* _puddleParamsCb;
    private ID3D11Buffer* _weatherRainParamsCb;

    private long _lastEaveTick;
    private volatile bool _canSuppressNativeRainNow;
    private volatile RainTrial? _trial;
    private volatile RainTrial? _previousTrial;

    public bool IsWorldRoofReady => _worldRoofCs != null && _worldRoofParamsCb != null;
    public bool IsEaveReady => _eaveCs != null && _eaveParamsCb != null;
    public bool IsPuddleFieldReady => _puddleFieldCs != null && _puddleParamsCb != null;
    public bool IsWeatherRainReady => _weatherRainCs != null && _weatherRainParamsCb != null;
    public bool PuddleFieldRanThisFrame { get; private set; }
    public bool CanSuppressNativeRainNow => _canSuppressNativeRainNow;
    public string EavePairInfo { get; private set; } = "未运行";
    public string WorldRoofInfo => _worldRoofTracker.FormatDiagSummary();
    public RainTrial? Trial => _trial;
    public RainTrial? PreviousTrial => _previousTrial;

    public WeatherRainPipeline(IPluginLog log, WorldRoofTracker worldRoofTracker, Action? onTakeoverStateChanged = null)
    {
        _log = log;
        _worldRoofTracker = worldRoofTracker;
        _onTakeoverStateChanged = onTakeoverStateChanged;
    }

    public void Initialize(ID3D11Device* device, string shaderDirectory)
    {
        _worldRoofCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "world_roof_compute.bin"), _log);
        _eaveCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "eave_anchors.bin"), _log);
        _puddleFieldCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "puddle_field_compute.bin"), _log);
        _weatherRainCs = GpuTargetSet.TryLoadComputeShader(device, Path.Combine(shaderDirectory, "weather_rain_compute.bin"), _log);

        _worldRoofParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(WorldRoofParamsCb));
        _eaveParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(EaveAnchorParamsCb));
        _puddleParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(PuddleFieldParamsCb));
        _weatherRainParamsCb = GpuTargetSet.CreateDynamicConstantBuffer(device, (uint)sizeof(WeatherRainParamsCb));
    }

    public void SetTrial(RainTrial? trial)
    {
        var previous = Interlocked.Exchange(ref _trial, trial);
        if (previous != null)
            _previousTrial = previous;
        _onTakeoverStateChanged?.Invoke();
    }

    public void CancelTrial(RainTrial expected)
    {
        if (Interlocked.CompareExchange(ref _trial, null, expected) == expected)
        {
            _previousTrial = expected;
            _onTakeoverStateChanged?.Invoke();
        }
    }

    public void ResetEaveClock()
    {
        _lastEaveTick = 0;
        PuddleFieldRanThisFrame = false;
        SetCanSuppressNativeRain(false);
    }

    public void ClearFrameFlags() => PuddleFieldRanThisFrame = false;

    public void SetCanSuppressNativeRain(bool value)
    {
        if (_canSuppressNativeRainNow == value)
            return;
        _canSuppressNativeRainNow = value;
        _onTakeoverStateChanged?.Invoke();
    }

    public bool Execute(
        ID3D11DeviceContext* context,
        GBufferCapture gbuffer,
        GpuTargetSet targets,
        ID3D11SamplerState* linearClampSampler,
        uint fullW,
        uint fullH,
        uint fullGroupsX,
        uint fullGroupsY,
        bool canUse3D,
        bool freshGBuffer,
        uint frameIndex,
        uint lastPrevCameraFrame,
        RoofCameraPairing roofPairing,
        bool hasRoofMapForPass,
        bool roofUsesPrevCamForPass,
        bool hasFrameworkCameraPose,
        Vector3 frameworkCameraPos,
        float elapsedSec,
        bool fogOrFroxelActive,
        bool hasDepthWithWater,
        ID3D11ShaderResourceView* waterCompareSrv,
        StudioAtmoSettings cfg,
        RainTrial? trial,
        ID3D11ShaderResourceView* inputSceneSrv,
        out ID3D11ShaderResourceView* outputSceneSrv)
    {
        outputSceneSrv = inputSceneSrv;
        PuddleFieldRanThisFrame = false;
        if (!canUse3D || cfg.DebugViewMode != 0 || !IsWeatherRainReady)
        {
            SetCanSuppressNativeRain(false);
            return false;
        }

        ID3D11UnorderedAccessView* nullUav = null;

        // Pass W0: Self-built 2048x2048 world-anchored occlusion map (0.05 m / cell).
        var worldRoofBound = false;
        if (cfg.WorldRoofEnabled && IsWorldRoofReady && hasFrameworkCameraPose &&
            targets.EnsureWorldRoof() && gbuffer.DepthSrv != null && gbuffer.NormalSrv != null)
        {
            var decision = _worldRoofTracker.BeginFrame(frameworkCameraPos.X, frameworkCameraPos.Z);
            if (decision.Clear)
                targets.ClearWorldRoof(context);
            var hasMatForRoof = gbuffer.MaterialSrv != null;
            var hasSttForRoof = hasMatForRoof && gbuffer.HasShaderTypeTable;
            GpuTargetSet.WriteConstantBuffer(context, _worldRoofParamsCb, new WorldRoofParamsCb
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
                gbuffer.CameraSnapshotCb,
                _worldRoofParamsCb,
                hasSttForRoof ? gbuffer.LightDrawSnapshotCb : null,
            };
            var wrSrvs = stackalloc ID3D11ShaderResourceView*[3]
            {
                gbuffer.DepthSrv,
                gbuffer.NormalSrv,
                hasMatForRoof ? gbuffer.MaterialSrv : targets.FallbackSrv,
            };
            var wrUavs = stackalloc ID3D11UnorderedAccessView*[2]
            {
                targets.WorldRoofHeightUav,
                targets.WorldRoofFrameUav,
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

        var roofPairedForRain = hasRoofMapForPass &&
            RoofTemporalTracker.CanDrawEaves(freshGBuffer, roofPairing, frameIndex, lastPrevCameraFrame);
        if (!roofPairedForRain)
            cfg.RainHaze = cfg.RainCurtain = 0f;

        var customRainReady = roofPairedForRain && cfg.RainCurtain > 0.005f;
        var wantsSuppress = trial != null
            ? (trial.Mode == RainTrialMode.Hidden || (trial.UsesCustom && customRainReady))
            : (cfg.NativeRainTakeover && customRainReady);
        SetCanSuppressNativeRain(wantsSuppress);

        var nowTrialMs = Environment.TickCount64;
        if (customRainReady && trial?.UsesCustom == true && !trial.CanHide(nowTrialMs))
        {
            cfg.RainCurtain = 0f;
            cfg.RainHaze = 0f;
        }

        // Pass W1: Dedicated world-space 384x384 (0.18 m) eave anchor update.
        var updateEaves = false;
        var eaveDelta = 0f;
        var eaveTick = Stopwatch.GetTimestamp();
        var wantsEaveAnchors = cfg.EaveDripDebug || cfg.EaveDripAmount > 0.005f ||
                               (cfg.EaveRippleAmount > 0.01f && cfg.PuddleAmount > 0.02f);
        if (wantsEaveAnchors)
        {
            EavePairInfo = !hasRoofMapForPass ? "缺屋顶图" : !roofPairedForRain ? "跳过未配对帧" :
                roofUsesPrevCamForPass ? "上一帧相机" : "当前帧相机";
            updateEaves = roofPairedForRain && IsEaveReady && targets.EnsureEaves();
            if (roofPairedForRain && !updateEaves)
                EavePairInfo = "锚点缓存不可用";
            if (updateEaves && _lastEaveTick != 0)
            {
                var seconds = (eaveTick - _lastEaveTick) / (double)Stopwatch.Frequency;
                if (seconds < 0.25) eaveDelta = (float)seconds;
            }
            if (!updateEaves)
            {
                cfg.EaveDripAmount = 0f;
                cfg.EaveDripDebug = false;
            }
        }
        else
        {
            _lastEaveTick = 0;
        }

        if (updateEaves)
        {
            GpuTargetSet.WriteConstantBuffer(context, _eaveParamsCb, new EaveAnchorParamsCb
            {
                RoofUsesPrevCamera = roofUsesPrevCamForPass ? 1f : 0f,
                EaveDelta = eaveDelta,
            });
            var eCbs = stackalloc ID3D11Buffer*[5]
            {
                gbuffer.CameraSnapshotCb,
                _eaveParamsCb,
                roofUsesPrevCamForPass ? gbuffer.PrevCameraSnapshotCb : null,
                gbuffer.RoofMatrixSnapshotCb,
                gbuffer.RoofMatParamSnapshotCb,
            };
            var eSrvs = stackalloc ID3D11ShaderResourceView*[2]
            {
                gbuffer.RoofMapSrv,
                eaveDelta > 0f ? targets.EaveRead : null,
            };
            var nullCbs5 = stackalloc ID3D11Buffer*[5] { null, null, null, null, null };
            var nullSrvs2 = stackalloc ID3D11ShaderResourceView*[2] { null, null };
            var nextUav = targets.EaveWrite;

            context->CSSetShader(_eaveCs, null, 0);
            context->CSSetConstantBuffers(0, 5, eCbs);
            context->CSSetShaderResources(0, 2, eSrvs);
            context->CSSetUnorderedAccessViews(0, 1, &nextUav, null);
            context->Dispatch(GpuTargetSet.EaveSide / 8, GpuTargetSet.EaveSide / 8, 1);

            context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
            context->CSSetShaderResources(0, 2, nullSrvs2);
            context->CSSetConstantBuffers(0, 5, nullCbs5);
            targets.SwapEaves();
            _lastEaveTick = eaveTick;
        }

        var matSrv = gbuffer.MaterialSrv;
        var albSrv = gbuffer.AlbedoSrv;
        var hasMat = matSrv != null;
        var hasAlb = albSrv != null;
        var hasStt = hasMat && gbuffer.HasShaderTypeTable;

        // Pass W1b (Phase 3): Full-res PuddleField (standing puddles, porous dampness, dual-source ripples).
        var wantPuddleField = (cfg.PuddleAmount > 0.005f || cfg.PorousDampAmount > 0.005f) &&
                              IsPuddleFieldReady && targets.EnsurePuddleField(fullW, fullH);
        if (wantPuddleField)
        {
            GpuTargetSet.WriteConstantBuffer(context, _puddleParamsCb, new PuddleFieldParamsCb
            {
                InvFullW = 1f / fullW,
                InvFullH = 1f / fullH,
                ElapsedTime = elapsedSec,
                PuddleAmount = Math.Clamp(cfg.PuddleAmount, 0f, 1.5f),
                PorousDampAmount = Math.Clamp(cfg.PorousDampAmount, 0f, 1.5f),
                SkyRippleAmount = Math.Clamp(cfg.SkyRippleAmount, 0f, 1.5f),
                EaveRippleAmount = Math.Clamp(cfg.EaveRippleAmount, 0f, 1.5f),
                HasMaterialTex = hasMat ? 1f : 0f,
                HasAlbedoTex = hasAlb ? 1f : 0f,
                HasShaderTypeTable = hasStt ? 1f : 0f,
                HasRoofMap = hasRoofMapForPass ? 1f : 0f,
                RoofUsesPrevCamera = roofUsesPrevCamForPass ? 1f : 0f,
                HasDepthWithWater = (hasDepthWithWater && waterCompareSrv != null) ? 1f : 0f,
                HasEaveAtlas = updateEaves ? 1f : 0f,
                WorldRoofEnable = worldRoofBound ? 1f : 0f,
                GustPulse = Math.Clamp(cfg.GustPulse, 0f, 1f),
                EaveWindX = Math.Clamp(cfg.EaveWindXZ.X, -1.5f, 1.5f),
                EaveWindZ = Math.Clamp(cfg.EaveWindXZ.Y, -1.5f, 1.5f),
            });
            var pCbs = stackalloc ID3D11Buffer*[7]
            {
                gbuffer.CameraSnapshotCb,
                _puddleParamsCb,
                hasStt ? gbuffer.LightDrawSnapshotCb : null,
                roofUsesPrevCamForPass ? gbuffer.PrevCameraSnapshotCb : null,
                hasRoofMapForPass ? gbuffer.RoofMatrixSnapshotCb : null,
                hasRoofMapForPass ? gbuffer.RoofMatParamSnapshotCb : null,
                worldRoofBound ? _worldRoofParamsCb : null,
            };
            var pSrvs = stackalloc ID3D11ShaderResourceView*[10]
            {
                gbuffer.DepthSrv,
                gbuffer.NormalSrv,
                hasMat ? matSrv : targets.FallbackSrv,
                hasAlb ? albSrv : targets.FallbackSrv,
                hasStt ? gbuffer.ShaderTypeParamSrv : null,
                hasRoofMapForPass ? gbuffer.RoofMapSrv : targets.FallbackSrv,
                (hasDepthWithWater && waterCompareSrv != null) ? waterCompareSrv : targets.FallbackSrv,
                updateEaves ? targets.EaveRead : targets.FallbackSrv,
                worldRoofBound ? targets.WorldRoofHeightSrv : null,
                worldRoofBound ? targets.WorldRoofFrameSrv : null,
            };
            var nullCbs7P = stackalloc ID3D11Buffer*[7] { null, null, null, null, null, null, null };
            var nullSrvs10P = stackalloc ID3D11ShaderResourceView*[10] { null, null, null, null, null, null, null, null, null, null };
            var pUav = targets.PuddleField.Uav;

            context->CSSetShader(_puddleFieldCs, null, 0);
            context->CSSetSamplers(0, 1, &linearClampSampler);
            context->CSSetConstantBuffers(0, 7, pCbs);
            context->CSSetShaderResources(0, 10, pSrvs);
            context->CSSetUnorderedAccessViews(0, 1, &pUav, null);
            context->Dispatch(fullGroupsX, fullGroupsY, 1);

            context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
            context->CSSetShaderResources(0, 10, nullSrvs10P);
            context->CSSetConstantBuffers(0, 7, nullCbs7P);
            PuddleFieldRanThisFrame = true;
        }

        var needRainComposite =
            PuddleFieldRanThisFrame ||
            cfg.RainHaze > 0.005f ||
            cfg.RainCurtain > 0.005f ||
            cfg.EaveDripAmount > 0.005f ||
            cfg.EaveDripDebug ||
            cfg.LensRainAmount > 0.01f;

        if (!needRainComposite)
            return false;

        if (!targets.EnsureWeatherRain(fullW, fullH))
            return false;

        // Pass W2: Full-res weather & rain composite (porous wet darkening, puddle sheen, 3-tier rain, eave streams, lens drops).
        GpuTargetSet.WriteConstantBuffer(context, _weatherRainParamsCb, new WeatherRainParamsCb
        {
            InvFullW = 1f / fullW,
            InvFullH = 1f / fullH,
            ElapsedTime = elapsedSec,
            LensRainAmount = Math.Clamp(cfg.LensRainAmount, 0f, 1.5f),
            HasMaterialTex = hasMat ? 1f : 0f,
            HasShaderTypeTable = hasStt ? 1f : 0f,
            HasRoofMap = hasRoofMapForPass ? 1f : 0f,
            RoofUsesPrevCamera = roofUsesPrevCamForPass ? 1f : 0f,
            EaveDripAmount = Math.Clamp(cfg.EaveDripAmount, 0f, 1.5f),
            EaveDripDebug = cfg.EaveDripDebug ? 1f : 0f,
            EaveWindX = Math.Clamp(cfg.EaveWindXZ.X, -1.5f, 1.5f),
            EaveWindZ = Math.Clamp(cfg.EaveWindXZ.Y, -1.5f, 1.5f),
            EaveStreamRatio = Math.Clamp(cfg.EaveStreamRatio, 0f, 1f),
            RainHaze = cfg.RainHaze,
            RainTiltX = Math.Clamp(cfg.RainTiltXZ.X, -1.25f, 1.25f),
            RainTiltZ = Math.Clamp(cfg.RainTiltXZ.Y, -1.25f, 1.25f),
            RainParams = new Vector4(cfg.RainCurtain, cfg.LayerTime, cfg.LayerOffset.X, cfg.LayerOffset.Y),
            WorldRoofEnable = worldRoofBound ? 1f : 0f,
            GustPulse = Math.Clamp(cfg.GustPulse, 0f, 1f),
            FogActive = fogOrFroxelActive ? 1f : 0f,
            HasPuddleField = PuddleFieldRanThisFrame ? 1f : 0f,
        });

        var cbs = stackalloc ID3D11Buffer*[7]
        {
            gbuffer.CameraSnapshotCb,
            _weatherRainParamsCb,
            hasStt ? gbuffer.LightDrawSnapshotCb : null,
            roofUsesPrevCamForPass ? gbuffer.PrevCameraSnapshotCb : null,
            hasRoofMapForPass ? gbuffer.RoofMatrixSnapshotCb : null,
            hasRoofMapForPass ? gbuffer.RoofMatParamSnapshotCb : null,
            worldRoofBound ? _worldRoofParamsCb : null,
        };
        var srvs = stackalloc ID3D11ShaderResourceView*[10]
        {
            inputSceneSrv,
            gbuffer.DepthSrv,
            gbuffer.NormalSrv,
            hasMat ? matSrv : targets.FallbackSrv,
            hasStt ? gbuffer.ShaderTypeParamSrv : null,
            hasRoofMapForPass ? gbuffer.RoofMapSrv : targets.FallbackSrv,
            updateEaves ? targets.EaveRead : targets.FallbackSrv,
            worldRoofBound ? targets.WorldRoofHeightSrv : null,
            worldRoofBound ? targets.WorldRoofFrameSrv : null,
            PuddleFieldRanThisFrame ? targets.PuddleField.Srv : targets.FallbackSrv,
        };
        var nullCbs7 = stackalloc ID3D11Buffer*[7] { null, null, null, null, null, null, null };
        var nullSrvs10 = stackalloc ID3D11ShaderResourceView*[10] { null, null, null, null, null, null, null, null, null, null };
        var uav = targets.WeatherRain.Uav;

        context->CSSetShader(_weatherRainCs, null, 0);
        context->CSSetSamplers(0, 1, &linearClampSampler);
        context->CSSetConstantBuffers(0, 7, cbs);
        context->CSSetShaderResources(0, 10, srvs);
        context->CSSetUnorderedAccessViews(0, 1, &uav, null);
        context->Dispatch(fullGroupsX, fullGroupsY, 1);

        context->CSSetUnorderedAccessViews(0, 1, &nullUav, null);
        context->CSSetShaderResources(0, 10, nullSrvs10);
        context->CSSetConstantBuffers(0, 7, nullCbs7);

        outputSceneSrv = targets.WeatherRain.Srv;
        if (customRainReady && trial?.UsesCustom == true)
            trial.MarkCustom(Environment.TickCount64);
        return true;
    }

    public void Dispose()
    {
        _canSuppressNativeRainNow = false;
        PuddleFieldRanThisFrame = false;
        _lastEaveTick = 0;
        if (_weatherRainParamsCb != null) { _weatherRainParamsCb->Release(); _weatherRainParamsCb = null; }
        if (_puddleParamsCb != null) { _puddleParamsCb->Release(); _puddleParamsCb = null; }
        if (_eaveParamsCb != null) { _eaveParamsCb->Release(); _eaveParamsCb = null; }
        if (_worldRoofParamsCb != null) { _worldRoofParamsCb->Release(); _worldRoofParamsCb = null; }
        if (_weatherRainCs != null) { _weatherRainCs->Release(); _weatherRainCs = null; }
        if (_puddleFieldCs != null) { _puddleFieldCs->Release(); _puddleFieldCs = null; }
        if (_eaveCs != null) { _eaveCs->Release(); _eaveCs = null; }
        if (_worldRoofCs != null) { _worldRoofCs->Release(); _worldRoofCs = null; }
    }
}
