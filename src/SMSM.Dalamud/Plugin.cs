using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace SMSM.Dalamud;

public sealed unsafe class Plugin : IDalamudPlugin
{
    private const string CommandName = "/smsm";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IDataManager _dataManager;
    private readonly IObjectTable _objectTable;
    private readonly ITargetManager _targetManager;
    private readonly IGameGui _gameGui;
    private readonly IPluginLog _log;

    private readonly WindowSystem _windowSystem = new("SMSM.Dalamud");
    private readonly MainWindow _mainWindow;

    public Configuration Config { get; }
    public Dx11ShaderHook ShaderHook { get; }
    public ResourceShaderScanner Scanner { get; }
    public SceneMode CurrentSceneMode { get; private set; } = SceneMode.Normal;
    public bool HoldToCompareVanilla { get; set; }
    public bool IsPickingFocusPoint { get; set; }

    // Live environment & target tracking telemetry
    public float CurrentEorzeaHour { get; private set; } = 12f;
    internal void StartRainDraws() => ShaderHook.RainDraws.Start(Path.Combine(_pluginInterface.ConfigDirectory.FullName, "RainR0"));
    internal void StartEngineData() => ShaderHook.EngineData.Start(Path.Combine(_pluginInterface.ConfigDirectory.FullName, "EngineData"));
    internal string? RainTrialBlock =>
        !ShaderHook.IsInitialized || (!ShaderHook.RainPairReady && !ShaderHook.IsWeatherRainTakeoverLoaded) ? "天气包未匹配，保持原生" :
        (!ShaderHook.IsWeatherRainTakeoverLoaded && CurrentTerritoryId != 614) || CurrentWeatherId is not (7 or 8 or 10) ? (ShaderHook.IsWeatherRainTakeoverLoaded ? "仅限雨 7 / 暴雨 8 / 雷雨 10" : "仅限延夏，雨 7 / 暴雨 8 / 雷雨 10") :
        Config.SsgiDebugMode != 0 ? "请关闭渲染调试视图" :
        !Config.Enabled || ShaderHook.RainBypass || HoldToCompareVanilla || IsInCutscene ||
        CurrentSceneMode != SceneMode.Normal || PerfGuardThrottled ? "需启用 SMSM，普通场景且未降级" :
        !ShaderHook.Ssgi.IsWeatherRainReady || !ShaderHook.Ssgi.HasRoofMap || ShaderHook.Ssgi.RoofMissedFrames > 1
            ? "等待有效屋顶图与风雨管线" : null;
    internal void StartRainTrial(RainTrialMode mode)
    {
        if (RainTrialBlock == null)
            ShaderHook.Ssgi.SetTrial(new RainTrial(mode, CurrentWeatherId, Environment.TickCount64));
    }
    internal WeatherProbe RainProbe { get; } = new();
    public byte CurrentWeatherId => _weatherState.CurrentWeatherId;
    public string CurrentWeatherName { get; private set; } = "未知";
    public bool IsRaining => _weatherState.IsRaining;
    public bool IsSnowing => _weatherState.IsSnowing;
    public float LiveRainPrecipitation => _weatherState.LiveRainPrecipitation;
    public float LiveRainWetness => _weatherState.LiveRainWetness;
    public float LiveEaveDrainage => _weatherState.LiveEaveDrainage;
    public float LivePuddleLevel => _weatherState.LivePuddleLevel;
    public float LivePorousDampness => _weatherState.LivePorousDampness;
    public float LiveDynamicRainIntensity => _weatherState.LiveDynamicRainIntensity;
    public Vector2 LiveWindXZ => _weatherState.LiveWindXZ;
    public Vector2 LiveRainTiltXZ => _weatherState.LiveRainTiltXZ;
    public float LiveGustPulse => _weatherState.LiveGustPulse;
    public float LiveRainClock => _weatherState.LiveRainClock;
    public Vector2 LiveWindTransportOffsetXZ => _weatherState.LiveWindTransportOffsetXZ;
    public bool UsingNativeWind => _weatherState.UsingNativeWind;
    public Vector3 LastNativeTrajectoryDir => _weatherState.LastNativeTrajectoryDir;
    public float LiveSnowCoverage => _weatherState.LiveSnowCoverage;
    public float LiveGodRayWeatherFactor => _weatherState.LiveGodRayWeatherFactor;
    public AdaptiveToneResult CurrentAdaptiveTone => Config.AdaptiveToneEnabled
        ? AdaptiveToneEvaluator.Evaluate(CurrentEorzeaHour, CurrentWeatherId, LiveRainWetness, LiveSnowCoverage, Config.AdaptiveToneStrength)
        : AdaptiveToneEvaluator.Evaluate(CurrentEorzeaHour, CurrentWeatherId, LiveRainWetness, LiveSnowCoverage, 0f);
    public float? TrackedTargetDistance { get; private set; }
    public string TrackedTargetName { get; private set; } = "无";
    public Vector3? StudioAnchorWorldPos { get; private set; }
    public string StudioAnchorName { get; private set; } = "摄像机";
    public Vector3 StudioWorldRimDir { get; private set; } = new(0.7f, 0.45f, 0.55f);
    public Vector3 EorzeaSunWorldDir { get; private set; } = new(0.6f, 0.65f, 0.45f);
    public Vector2 SunScreenUV { get; private set; } = new(0.5f, 0.25f);
    public float SunVisibility { get; private set; }
    public bool IsInCutscene { get; private set; }
    public float LiveLetterbox { get; private set; }
    public uint CurrentTerritoryId { get; private set; }
    public string CurrentZoneName { get; private set; } = "未知区域";
    public float SmoothedFps { get; private set; } = 60f;
    public bool PerfGuardThrottled { get; private set; }
    public int ProbeChannelMode { get; set; }
    public bool LocalMaskPreview { get; set; }
    public bool EaveDripDebugPreview { get; set; }
    public bool IsCrossfadingPreset => _crossfadeActive;
    public float CrossfadeProgress => _crossfadeActive && _crossfadeDuration > 0.001f ? Math.Clamp(_crossfadeElapsed / _crossfadeDuration, 0f, 1f) : 1f;

    private Configuration? _crossfadeFrom;
    private Configuration? _crossfadeTo;
    private string _crossfadeTargetCode = string.Empty;
    private float _crossfadeElapsed;
    private float _crossfadeDuration;
    private bool _crossfadeActive;

    private readonly PresetBaselineCoordinator _baseline = new();
    public string ActiveAutoRuleLabel => _baseline.ActiveAutoRuleLabel;

    private readonly WeatherStateTracker _weatherState = new();
    private SceneMode _lastAppliedSceneMode = (SceneMode)(-1);
    private bool _lastHoldCompare;
    private float _lastSyncedWetness = -1f;
    private float _lastSyncedPrecip = -1f;
    private float _lastSyncedEaveDrainage = -1f;
    private float _lastSyncedPuddleLevel = -1f;
    private float _lastSyncedPorousDampness = -1f;
    private float _lastSyncedRainClock = -1f;
    private float _lastSyncedDynamicRain = -1f;
    private Vector2 _lastSyncedWindXZ = new(float.NaN);
    private float _lastSyncedSnow = -1f;
    private float _lastSyncedGodRayWeather = -1f;
    private float _lastSyncedEorzeaHour = -1f;
    private byte _lastSyncedWeatherId = 255;
    private float _lastSyncedTargetDist = -1f;
    private float _lastSyncedLetterbox = -1f;
    private Vector2 _lastSyncedSunUv = new(float.NaN);
    private float _lastSyncedSunVis = -1f;
    private bool _lastPerfThrottled;
    private float _lowFpsTimer;
    private float _recoverFpsTimer;
    private float _persistentBypassTimer;
    private int _draggingLightIdx = -1;
    private bool _draggingLightMoved;
    private Vector3 _lastSyncedAnchorPos = new(float.NaN);
    private Vector3 _lastSyncedRimDir = new(float.NaN);
    private long _focusIndicatorUntilTick;
    private readonly Dictionary<byte, string> _weatherNameCache = new();
    private readonly Dictionary<uint, string> _zoneNameCache = new();

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        ICondition condition,
        IDataManager dataManager,
        IObjectTable objectTable,
        ITargetManager targetManager,
        IGameGui gameGui,
        IGameInteropProvider interop,
        IPluginLog log)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _condition = condition;
        _dataManager = dataManager;
        _objectTable = objectTable;
        _targetManager = targetManager;
        _gameGui = gameGui;
        _log = log;

        Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Config.Saturation < 0.2f) Config.Saturation = 1.0f;
        if (Config.Contrast < 0.2f) Config.Contrast = 1.0f;
        _baseline.Initialize(Config.ExportShareCode());
        var shaderDir = Path.Combine(_pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Shaders");
        ShaderHook = new Dx11ShaderHook(_log, interop);
        Scanner = new ResourceShaderScanner(dataManager, _log, shaderDir);

        if (ShaderHook.Initialize(shaderDir))
        {
            Scanner.ScanLoadedShaders(ShaderHook, Config.AllowPathSignatureFallback);
            if (Config.BuiltInLutIndex >= 1 && Config.BuiltInLutIndex < CubeLutLoader.BuiltInLutNames.Length)
            {
                ShaderHook.Ssgi.LoadBuiltInLut(Config.BuiltInLutIndex, out _);
            }
            else if (!string.IsNullOrWhiteSpace(Config.LutFilePath) && File.Exists(Config.LutFilePath))
            {
                ShaderHook.Ssgi.LoadCubeLutFromFile(Config.LutFilePath, out _);
            }
            SyncParametersToGpu();
        }

        _mainWindow = new MainWindow(this);
        _windowSystem.AddWindow(_mainWindow);

        _commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "打开 SMSM 原生 Shader 控制面板（支持 /smsm toggle 与 /smsm rescan）。",
        });

        _pluginInterface.UiBuilder.DisableGposeUiHide = true;
        _pluginInterface.UiBuilder.Draw += DrawUi;
        _pluginInterface.UiBuilder.OpenConfigUi += OpenMainUi;
        _pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
        _framework.Update += OnFrameworkUpdate;
    }

    public void SaveConfigAndSync(bool visualChanged = true, bool visualParametersActuallyChanged = true)
    {
        var effectiveVisualChanged = visualChanged && visualParametersActuallyChanged;
        var plan = _baseline.PlanUserSave(visualChanged, Config.ExportShareCode(), visualParametersActuallyChanged);
        if (plan.CancelAutoCrossfade)
            _crossfadeActive = false;

        var toPersist = plan.UseBaselineVisualForDisk
            ? Config.CreatePersistenceCopyWithVisualShareCode(plan.VisualCodeToPersist)
            : Config;
        _pluginInterface.SavePluginConfig(toPersist);

        if (!effectiveVisualChanged)
            TryApplyEnvAutoPreset();

        SyncParametersToGpu();
    }

    public void RescanShaders()
    {
        if (ShaderHook.IsInitialized)
            Scanner.ScanLoadedShaders(ShaderHook, Config.AllowPathSignatureFallback);
    }

    public void ResetEnvPresetLatch()
    {
        // Re-evaluate on next tick; if automation was just turned off while an auto-rule was active,
        // PresetRuleEvaluator will cleanly restore _manualBaselineCode without forgetting ActiveRuleKey first.
    }

    private void OnCommand(string command, string args)
    {
        var sub = args.Trim().ToLowerInvariant();
        switch (sub)
        {
            case "toggle":
                Config.Enabled = !Config.Enabled;
                SaveConfigAndSync(visualChanged: false);
                break;
            case "rescan":
                RescanShaders();
                break;
            default:
                _mainWindow.Toggle();
                break;
        }
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        var sceneMode = DetectSceneMode();
        CurrentSceneMode = sceneMode;

        var dt = (float)framework.UpdateDelta.TotalSeconds;
        // R16-F04: Detect territory transitions BEFORE reading weather so stale zone state is cleared first.
        UpdateCutsceneAndZoneState(dt);
        UpdateEnvironmentState(dt);
        // r18 Route A: push the roof-map 2048 redirect switch every frame (cheap volatile write).
        ShaderHook.SetRoofHiResRedirect(Config.Enabled && !HoldToCompareVanilla && Config.RoofMapHiResRedirect);
        UpdateTrackedTargetDistance();
        UpdateStudioLightTracking();
        UpdateSunScreenProjection();
        UpdateCameraCutDetection();
        UpdateDynamicPerfGuard(dt);
        if (ShaderHook.Ssgi.Trial is { } trial &&
            (RainTrialBlock != null || !trial.Valid(Environment.TickCount64, CurrentWeatherId)))
            ShaderHook.Ssgi.CancelTrial(trial);
        UpdatePersistentBypassResourceReclaim(dt);
        TryApplyEnvAutoPreset();
        var crossfadeStepped = UpdatePresetCrossfade(dt);

        var anchorMoved = (Config.StudioAnchorMode != 0 || Config.StudioRigEnabled || Config.LocalMaskEnabled) &&
                          StudioAnchorWorldPos.HasValue &&
                          (float.IsNaN(_lastSyncedAnchorPos.X) || Vector3.DistanceSquared(StudioAnchorWorldPos.Value, _lastSyncedAnchorPos) > 0.0025f);
        var rimDirMoved = (Config.StudioRimEnabled && Config.StudioRimDirMode != 0 || Config.ContactShadowEnabled) &&
                          (float.IsNaN(_lastSyncedRimDir.X) || Vector3.DistanceSquared(StudioWorldRimDir, _lastSyncedRimDir) > 0.0004f);
        var sunMoved = Config.GodRayEnabled &&
                       (float.IsNaN(_lastSyncedSunUv.X) || Vector2.DistanceSquared(SunScreenUV, _lastSyncedSunUv) > 0.00004f || MathF.Abs(SunVisibility - _lastSyncedSunVis) > 0.01f);
        var letterboxMoved = MathF.Abs(LiveLetterbox - _lastSyncedLetterbox) > 0.0005f;

        var needSync = crossfadeStepped ||
                       sceneMode != _lastAppliedSceneMode ||
                       HoldToCompareVanilla != _lastHoldCompare ||
                       PerfGuardThrottled != _lastPerfThrottled ||
                       MathF.Abs(LiveRainWetness - _lastSyncedWetness) > 0.01f ||
                       MathF.Abs(LiveRainPrecipitation - _lastSyncedPrecip) > 0.01f ||
                       (Config.RainPuddlesEnabled && (
                           MathF.Abs(LivePuddleLevel - _lastSyncedPuddleLevel) > 0.01f ||
                           MathF.Abs(LivePorousDampness - _lastSyncedPorousDampness) > 0.01f)) ||
                       ((Config.EaveRainDripsEnabled || Config.RainHazeEnabled || ShaderHook.Ssgi.Trial?.Mode == RainTrialMode.Layered) && (
                           MathF.Abs(LiveEaveDrainage - _lastSyncedEaveDrainage) > 0.01f ||
                           MathF.Abs(LiveDynamicRainIntensity - _lastSyncedDynamicRain) > 0.01f ||
                           float.IsNaN(_lastSyncedWindXZ.X) ||
                           Vector2.DistanceSquared(LiveWindXZ, _lastSyncedWindXZ) > 0.0004f)) ||
                       (Config.RainHazeEnabled && LiveRainPrecipitation > 0.005f && LiveDynamicRainIntensity > 0.005f &&
                        MathF.Abs(LiveRainClock - _lastSyncedRainClock) > 0.005f) ||
                       MathF.Abs(LiveSnowCoverage - _lastSyncedSnow) > 0.01f ||
                       MathF.Abs(LiveGodRayWeatherFactor - _lastSyncedGodRayWeather) > 0.01f ||
                       ((Config.AdaptiveToneEnabled || Config.FogAutoAdaptEnabled) &&
                        (MathF.Abs(CurrentEorzeaHour - _lastSyncedEorzeaHour) > 0.04f || CurrentWeatherId != _lastSyncedWeatherId)) ||
                       (Config.ComputeDofTrackTarget && TrackedTargetDistance.HasValue && MathF.Abs(TrackedTargetDistance.Value - _lastSyncedTargetDist) > 0.03f) ||
                       anchorMoved ||
                       rimDirMoved ||
                       sunMoved ||
                       letterboxMoved;

        if (needSync)
        {
            _lastAppliedSceneMode = sceneMode;
            _lastHoldCompare = HoldToCompareVanilla;
            _lastPerfThrottled = PerfGuardThrottled;
            _lastSyncedWetness = LiveRainWetness;
            _lastSyncedPrecip = LiveRainPrecipitation;
            _lastSyncedEaveDrainage = LiveEaveDrainage;
            _lastSyncedPuddleLevel = LivePuddleLevel;
            _lastSyncedPorousDampness = LivePorousDampness;
            _lastSyncedRainClock = LiveRainClock;
            _lastSyncedDynamicRain = LiveDynamicRainIntensity;
            _lastSyncedWindXZ = LiveWindXZ;
            _lastSyncedSnow = LiveSnowCoverage;
            _lastSyncedGodRayWeather = LiveGodRayWeatherFactor;
            _lastSyncedEorzeaHour = CurrentEorzeaHour;
            _lastSyncedWeatherId = CurrentWeatherId;
            _lastSyncedTargetDist = TrackedTargetDistance ?? -1f;
            _lastSyncedAnchorPos = StudioAnchorWorldPos ?? new Vector3(float.NaN);
            _lastSyncedRimDir = StudioWorldRimDir;
            _lastSyncedSunUv = SunScreenUV;
            _lastSyncedSunVis = SunVisibility;
            _lastSyncedLetterbox = LiveLetterbox;
            SyncParametersToGpu();
        }
    }

    private void UpdateEnvironmentState(float dt)
    {
        var env = EnvManager.Instance();
        var draws = ShaderHook.RainDraws;
        if (draws.Active != null || draws.Saving)
            draws.Tick(new(CurrentTerritoryId, env == null ? -1 : env->ActiveWeather,
                env == null ? float.NaN : env->EnvState.Rain, env == null ? float.NaN : env->TransitionProgress,
                ShaderHook.Ssgi.HasRoofMap ? ShaderHook.Ssgi.RoofMissedFrames : -1, ShaderHook.RainBypass, ShaderHook.ToneExecImmCount));
        var engineData = ShaderHook.EngineData;
        if (engineData.Active != null || engineData.Saving)
            engineData.Tick(new(CurrentTerritoryId, env == null ? -1 : env->ActiveWeather,
                env == null ? float.NaN : env->EnvState.Rain, env == null ? float.NaN : env->TransitionProgress));
        if (env == null)
        {
            ShaderHook.Ssgi.SetTrial(null);
            RainProbe.Gap(dt);
            return;
        }

        CurrentEorzeaHour = (env->DayTimeSeconds / 3600f) % 24f;
        if (CurrentEorzeaHour < 0f) CurrentEorzeaHour += 24f;

        var weatherId = env->ActiveWeather;
        if (weatherId != CurrentWeatherId || CurrentWeatherName == "未知")
        {
            CurrentWeatherName = LookupWeatherName(weatherId);
        }

        // P1-1 + P2-1 + R16-F01 + r18 Phase 2: Weather ID classification + live native VS0 b3 wind field integration.
        var hasNativeWind = ShaderHook.Ssgi.TryGetFreshNativeWindSample(out var nativeWindSample);
        _weatherState.Update(weatherId, dt, in nativeWindSample, hasNativeWind);
        if (RainProbe.Recording)
            RainProbe.Observe(dt, CurrentTerritoryId, weatherId, env->EnvState.Rain,
                env->ActiveTransitionTime, env->CurrentTransitionTime, env->TransitionProgress,
                LiveRainPrecipitation, LiveRainWetness);
    }

    private void UpdatePersistentBypassResourceReclaim(float dt)
    {
        // R16-F03: Reclaim idle 3D Froxel volume (~7.03 MiB) after 1.0s of persistent global disable (not brief HoldToCompare).
        var persistentDisabled = !Config.Enabled ||
                                 (Config.EnableAutoProfiles && CurrentSceneMode == SceneMode.Duty && Config.AutoBypassInDuty);
        if (persistentDisabled && !HoldToCompareVanilla)
        {
            _persistentBypassTimer += Math.Clamp(dt, 0f, 0.25f);
            if (_persistentBypassTimer >= 1.0f && ShaderHook.IsInitialized)
                ShaderHook.Ssgi.ReleaseIdleFroxelVolume();
        }
        else
        {
            _persistentBypassTimer = 0f;
        }
    }

    private string LookupWeatherName(byte weatherId)
    {
        if (_weatherNameCache.TryGetValue(weatherId, out var cached))
            return cached;

        var name = $"天气 #{weatherId}";
        try
        {
            var sheet = _dataManager.GetExcelSheet<Weather>();
            if (sheet != null && sheet.TryGetRow(weatherId, out var row))
            {
                var rowName = row.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(rowName))
                    name = rowName;
            }
        }
        catch { /* fallback to ID */ }

        _weatherNameCache[weatherId] = name;
        return name;
    }

    private void UpdateTrackedTargetDistance()
    {
        if (!Config.ComputeDofTrackTarget)
        {
            TrackedTargetDistance = null;
            TrackedTargetName = "未启用";
            return;
        }

        var target = _targetManager.Target ?? _objectTable.LocalPlayer;
        if (target == null)
        {
            TrackedTargetDistance = null;
            TrackedTargetName = "无目标";
            return;
        }

        var camMgr = CameraManager.Instance();
        var activeCam = camMgr != null ? camMgr->GetActiveCamera() : null;
        if (activeCam == null)
        {
            TrackedTargetDistance = null;
            return;
        }

        var camPos = activeCam->CameraBase.SceneCamera.Object.Position;
        var targetHeadPos = target.Position + new Vector3(0f, 1.35f, 0f);
        TrackedTargetDistance = Vector3.Distance(camPos, targetHeadPos);
        TrackedTargetName = target.Name.TextValue;
    }

    private void UpdateStudioLightTracking()
    {
        // 1. Object Anchor (0=Camera, 1=Self, 2=Target, 3=Head/Face Bone height scaled by GameObject->Scale)
        if (Config.StudioAnchorMode == 0 && !Config.StudioRigEnabled && !Config.LocalMaskEnabled)
        {
            StudioAnchorWorldPos = null;
            StudioAnchorName = "摄像机";
        }
        else
        {
            var anchorObj = Config.StudioAnchorMode is 2 or 3
                ? (_targetManager.Target ?? _objectTable.LocalPlayer)
                : _objectTable.LocalPlayer;

            if (anchorObj != null)
            {
                var scale = 1.0f;
                if (anchorObj.Address != nint.Zero)
                {
                    var go = (GameObject*)anchorObj.Address;
                    if (go->Scale > 0.2f && go->Scale < 5.0f)
                        scale = go->Scale;
                }
                var yOffset = Config.StudioAnchorMode == 3 ? 1.48f * scale : 1.0f * scale;
                StudioAnchorWorldPos = anchorObj.Position + new Vector3(0f, yOffset, 0f);
                var baseName = string.IsNullOrWhiteSpace(anchorObj.Name.TextValue) ? "角色" : anchorObj.Name.TextValue;
                StudioAnchorName = Config.StudioAnchorMode == 3 ? $"{baseName}（面部）" : baseName;
            }
            else
            {
                StudioAnchorWorldPos = null;
                StudioAnchorName = "未找到目标（回退摄像机）";
            }
        }

        // 2. Compute Eorzea Sun/Moon world direction (prefer FF14's real ShadowCamera light axis, fallback to ET arc).
        var isDay = CurrentEorzeaHour >= 6f && CurrentEorzeaHour < 18f;
        var arc = isDay
            ? (CurrentEorzeaHour - 6f) / 12f
            : ((CurrentEorzeaHour >= 18f ? CurrentEorzeaHour - 18f : CurrentEorzeaHour + 6f) / 12f);
        var sunAngle = arc * MathF.PI; // 0 = East horizon, PI/2 = zenith, PI = West horizon
        var horiz = MathF.Cos(sunAngle);
        var elev = MathF.Max(0.25f, MathF.Sin(sunAngle) * 0.80f);
        var fallbackSunDir = Vector3.Normalize(new Vector3(horiz, elev, 0.35f));

        if (TryReadGameSunDirection(out var realSunDir))
            EorzeaSunWorldDir = realSunDir;
        else
            EorzeaSunWorldDir = fallbackSunDir;

        // 3. World-Space Rim Light Direction (Mode 1 = World-Locked Azimuth, Mode 2 = Auto-Track Eorzea Sun/Moon)
        if (Config.StudioRimDirMode == 1)
        {
            var rad = Config.StudioRimAzimuthDeg * (MathF.PI / 180f);
            StudioWorldRimDir = Vector3.Normalize(new Vector3(MathF.Cos(rad), 0.35f, MathF.Sin(rad)));
        }
        else if (Config.StudioRimDirMode == 2)
        {
            var offsetRad = Config.StudioRimAzimuthDeg * (MathF.PI / 180f);
            var cosO = MathF.Cos(offsetRad);
            var sinO = MathF.Sin(offsetRad);
            var sx = EorzeaSunWorldDir.X;
            var sz = EorzeaSunWorldDir.Z;
            var x = sx * cosO - sz * sinO;
            var z = sx * sinO + sz * cosO;
            StudioWorldRimDir = Vector3.Normalize(new Vector3(x, EorzeaSunWorldDir.Y, z));
        }
        else
        {
            StudioWorldRimDir = EorzeaSunWorldDir;
        }
    }

    private static bool TryReadGameSunDirection(out Vector3 dirToSun)
    {
        dirToSun = default;
        var env = EnvManager.Instance();
        if (env == null)
            return false;

        var vm = env->ShadowCamera.ViewMatrix;
        // FF14 Render.Camera.ViewMatrix stores Right/Up/Back in rows 0/1/2 (matching camera[0..2] in shaders).
        var axis = new Vector3(vm.M31, vm.M32, vm.M33);

        if (!float.IsFinite(axis.X) || !float.IsFinite(axis.Y) || !float.IsFinite(axis.Z))
            return false;

        var lenSq = axis.LengthSquared();
        if (lenSq < 0.25f || lenSq > 4.0f)
            return false;

        axis /= MathF.Sqrt(lenSq);
        // Directional shadow light always shines down from above the horizon; vector TOWARD the sun has Y >= 0.
        if (axis.Y < 0f)
            axis = -axis;
        if (axis.Y < 0.04f)
            return false;

        dirToSun = axis;
        return true;
    }

    public bool ApplyPresetShareCodeSmooth(
        string code,
        out string message,
        bool isAutoRule = false,
        bool isRestoreManualBaseline = false)
    {
        var dur = Math.Clamp(Config.PresetTransitionSeconds, 0f, 10f);
        if (dur < 0.08f)
        {
            var ok = Config.TryImportShareCode(code, out message);
            if (ok)
            {
                _crossfadeActive = false;
                if (!isAutoRule)
                {
                    _baseline.OnManualPresetAppliedImmediately(Config.ExportShareCode());
                    _pluginInterface.SavePluginConfig(Config);
                }
                else
                {
                    _baseline.OnAutoPresetAppliedImmediately();
                    if (isRestoreManualBaseline)
                        _pluginInterface.SavePluginConfig(Config);
                }
                SyncParametersToGpu();
            }
            return ok;
        }

        if (!Config.TryDeserializeShareCode(code, out var target) || target == null)
        {
            message = "预设解析失败";
            return false;
        }

        _baseline.OnCrossfadeStarted(code, isAutoRule, isRestoreManualBaseline);

        _crossfadeFrom = Config.CloneVisualSnapshot();
        _crossfadeTo = target;
        _crossfadeTargetCode = code;
        _crossfadeElapsed = 0f;
        _crossfadeDuration = dur;
        _crossfadeActive = true;

        // Enable target passes immediately at 0 intensity if they are fading in so there is no pop.
        if (target.FogEnabled && !Config.FogEnabled) { Config.FogEnabled = true; _crossfadeFrom.FogDensity = 0f; _crossfadeFrom.FogMaxOpacity = 0f; }
        if (target.BloomEnabled && !Config.BloomEnabled) { Config.BloomEnabled = true; _crossfadeFrom.BloomIntensity = 0f; _crossfadeFrom.AnamorphicStrength = 0f; _crossfadeFrom.HalationStrength = 0f; }
        if (target.SsrEnabled && !Config.SsrEnabled) { Config.SsrEnabled = true; _crossfadeFrom.SsrStrength = 0f; }
        if (target.SsgiEnabled && !Config.SsgiEnabled) { Config.SsgiEnabled = true; _crossfadeFrom.SsgiBounceIntensity = 0f; _crossfadeFrom.SsgiAoIntensity = 0f; }

        message = $"平滑过渡中 ({dur:F1}s)...";
        return true;
    }

    private bool UpdatePresetCrossfade(float dt)
    {
        if (!_crossfadeActive || _crossfadeFrom == null || _crossfadeTo == null)
            return false;

        _crossfadeElapsed += Math.Clamp(dt, 0.001f, 0.1f);
        var u = Math.Clamp(_crossfadeElapsed / Math.Max(_crossfadeDuration, 0.05f), 0f, 1f);
        var t = u * u * (3f - 2f * u); // Smoothstep

        var a = _crossfadeFrom;
        var b = _crossfadeTo;

        static float Lerp(float x, float y, float k) => x + (y - x) * k;

        Config.SsgiBounceIntensity = Lerp(a.SsgiBounceIntensity, b.SsgiEnabled ? b.SsgiBounceIntensity : 0f, t);
        Config.SsgiAoIntensity = Lerp(a.SsgiAoIntensity, b.SsgiEnabled ? b.SsgiAoIntensity : 0f, t);
        Config.ContactShadowIntensity = Lerp(a.ContactShadowIntensity, b.ContactShadowEnabled ? b.ContactShadowIntensity : 0f, t);

        Config.FogDensity = Lerp(a.FogDensity, b.FogEnabled ? b.FogDensity : 0f, t);
        Config.FogStartDist = Lerp(a.FogStartDist, b.FogStartDist, t);
        Config.FogMaxOpacity = Lerp(a.FogMaxOpacity, b.FogEnabled ? b.FogMaxOpacity : 0f, t);
        Config.FogHeightFalloff = Lerp(a.FogHeightFalloff, b.FogHeightFalloff, t);
        Config.FogColor = Vector3.Lerp(a.FogColor, b.FogColor, t);

        Config.BloomThreshold = Lerp(a.BloomThreshold, b.BloomThreshold, t);
        Config.BloomIntensity = Lerp(a.BloomIntensity, b.BloomEnabled ? b.BloomIntensity : 0f, t);
        Config.BloomRadius = Lerp(a.BloomRadius, b.BloomRadius, t);
        Config.AnamorphicStrength = Lerp(a.AnamorphicStrength, b.BloomEnabled ? b.AnamorphicStrength : 0f, t);
        Config.AnamorphicTint = Vector3.Lerp(a.AnamorphicTint, b.AnamorphicTint, t);
        Config.HalationStrength = Lerp(a.HalationStrength, b.BloomEnabled ? b.HalationStrength : 0f, t);

        Config.ColorTemp = Lerp(a.ColorTemp, b.ColorTemp, t);
        Config.ColorTint = Lerp(a.ColorTint, b.ColorTint, t);
        Config.Saturation = Lerp(a.Saturation, b.Saturation, t);
        Config.Contrast = Lerp(a.Contrast, b.Contrast, t);
        Config.Vignette = Lerp(a.Vignette, b.Vignette, t);
        Config.FilmGrain = Lerp(a.FilmGrain, b.FilmGrain, t);
        Config.SplitStrength = Lerp(a.SplitStrength, b.SplitStrength, t);
        Config.ShadowTint = Vector3.Lerp(a.ShadowTint, b.ShadowTint, t);
        Config.HighlightTint = Vector3.Lerp(a.HighlightTint, b.HighlightTint, t);
        Config.SsrStrength = Lerp(a.SsrStrength, b.SsrEnabled ? b.SsrStrength : 0f, t);
        Config.SsrDryStrength = Lerp(a.SsrDryStrength, b.SsrEnabled && b.SsrMaterialAware ? b.SsrDryStrength : 0f, t);
        Config.SsssIntensity = Lerp(a.SsssIntensity, b.SsssEnabled ? b.SsssIntensity : 0f, t);
        Config.LocalSubjectExposure = Lerp(a.LocalSubjectExposure, b.LocalMaskEnabled ? b.LocalSubjectExposure : 0f, t);
        Config.LocalBackgroundExposure = Lerp(a.LocalBackgroundExposure, b.LocalMaskEnabled ? b.LocalBackgroundExposure : 0f, t);
        Config.LocalSkyExposure = Lerp(a.LocalSkyExposure, b.LocalMaskEnabled ? b.LocalSkyExposure : 0f, t);

        if (u >= 1f)
        {
            _crossfadeActive = false;
            Config.TryImportShareCode(_crossfadeTargetCode, out _);
            if (_baseline.OnCrossfadeCompleted(Config.ExportShareCode()))
                _pluginInterface.SavePluginConfig(Config);
        }

        return true;
    }

    private void UpdateSunScreenProjection()
    {
        if (!Config.GodRayEnabled)
        {
            SunVisibility = 0f;
            return;
        }

        var camMgr = CameraManager.Instance();
        var cam = camMgr != null ? camMgr->GetActiveCamera() : null;
        if (cam == null)
        {
            SunVisibility = 0f;
            return;
        }

        var camPos = new Vector3(cam->CameraBase.SceneCamera.Object.Position.X,
                                 cam->CameraBase.SceneCamera.Object.Position.Y,
                                 cam->CameraBase.SceneCamera.Object.Position.Z);
        var sunFarPos = camPos + EorzeaSunWorldDir * 400f;
        var vp = ImGui.GetMainViewport();
        if (vp.Size.X < 10f || vp.Size.Y < 10f)
        {
            SunVisibility = 0f;
            return;
        }

        if (_gameGui.WorldToScreen(sunFarPos, out var screenPos))
        {
            var uv = new Vector2((screenPos.X - vp.Pos.X) / vp.Size.X, (screenPos.Y - vp.Pos.Y) / vp.Size.Y);
            SunScreenUV = new Vector2(Math.Clamp(uv.X, -0.35f, 1.35f), Math.Clamp(uv.Y, -0.35f, 1.35f));
            var offScreen = MathF.Max(MathF.Max(-uv.X, uv.X - 1f), MathF.Max(-uv.Y, uv.Y - 1f));
            SunVisibility = Math.Clamp(1f - offScreen * 2.2f, 0f, 1f);
        }
        else
        {
            SunVisibility = 0f;
        }
    }

    private void UpdateCutsceneAndZoneState(float dt)
    {
        // 1. Cutscene Cinema Mode: ignore OccupiedInCutSceneEvent (fires during Cosmo Liner / chocobo flight / transit)
        // and reject any transit sequence where regular gameplay HUD (HP/CP bar or minimap) remains visible.
        var betweenAreas = _condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51];
        IsInCutscene = CutsceneStateClassifier.IsCinematicCutscene(
            watchingCutscene: _condition[ConditionFlag.WatchingCutscene],
            watchingCutscene78: _condition[ConditionFlag.WatchingCutscene78],
            betweenAreas: betweenAreas,
            gameplayHudVisible: IsGameplayHudVisible());

        var targetBar = (Config.CutsceneCinemaEnabled && IsInCutscene)
            ? Math.Clamp(Config.CutsceneLetterboxHeight, 0f, 0.20f)
            : 0f;
        var barStep = Math.Clamp(dt * 0.22f, 0.002f, 0.03f);
        LiveLetterbox = LiveLetterbox < targetBar
            ? Math.Min(targetBar, LiveLetterbox + barStep)
            : Math.Max(targetBar, LiveLetterbox - barStep);

        // 2. Track Current Territory Name for Zone-Aware Presets & invalidate stale Roof Map / weather state on zone change.
        var terrId = _clientState.TerritoryType;
        if (terrId != CurrentTerritoryId)
        {
            CurrentTerritoryId = terrId;
            CurrentZoneName = LookupZoneName(terrId);
            CurrentWeatherName = "未知";
            _weatherState.OnTerritoryChanged();
            ShaderHook.Ssgi.InvalidateRoofMap();
        }
    }

    private bool IsGameplayHudVisible()
    {
        return IsAddonVisible("_ParameterWidget") || IsAddonVisible("_NaviMap");
    }

    private bool IsAddonVisible(string name)
    {
        var ptr = _gameGui.GetAddonByName(name, 1);
        if (ptr.Address == nint.Zero)
            return false;
        var unit = (AtkUnitBase*)ptr.Address;
        return unit->IsVisible;
    }

    private void UpdateCameraCutDetection()
    {
        var camMgr = CameraManager.Instance();
        var cam = camMgr != null ? camMgr->GetActiveCamera() : null;
        if (cam == null)
        {
            ShaderHook.Ssgi.ClearCameraPose();
            return;
        }

        var pos = new Vector3(
            cam->CameraBase.SceneCamera.Object.Position.X,
            cam->CameraBase.SceneCamera.Object.Position.Y,
            cam->CameraBase.SceneCamera.Object.Position.Z);
        var lookAt = new Vector3(
            cam->CameraBase.SceneCamera.LookAtVector.X,
            cam->CameraBase.SceneCamera.LookAtVector.Y,
            cam->CameraBase.SceneCamera.LookAtVector.Z);
        var fwd = lookAt - pos;
        if (fwd.LengthSquared() > 1e-8f)
            fwd = Vector3.Normalize(fwd);

        ShaderHook.Ssgi.NotifyCameraPose(new CameraPoseSample(pos, fwd, CurrentTerritoryId, IsInCutscene));
    }

    private string LookupZoneName(uint territoryId)
    {
        if (territoryId == 0) return "未进入地图";
        if (_zoneNameCache.TryGetValue(territoryId, out var cached)) return cached;
        var name = $"区域 #{territoryId}";
        try
        {
            var sheet = _dataManager.GetExcelSheet<TerritoryType>();
            if (sheet != null && sheet.TryGetRow(territoryId, out var row))
            {
                var pn = row.PlaceName.ValueNullable?.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(pn))
                    name = pn;
            }
        }
        catch { /* fallback */ }
        _zoneNameCache[territoryId] = name;
        return name;
    }

    private void UpdateDynamicPerfGuard(float dt)
    {
        if (dt > 0.0005f && dt < 0.5f)
            SmoothedFps = SmoothedFps * 0.92f + (1f / dt) * 0.08f;

        if (!Config.EnableDynamicPerfGuard)
        {
            PerfGuardThrottled = false;
            _lowFpsTimer = 0f;
            _recoverFpsTimer = 0f;
            return;
        }

        if (SmoothedFps < Config.PerfGuardMinFps)
        {
            _recoverFpsTimer = 0f;
            _lowFpsTimer += dt;
            if (_lowFpsTimer >= 2.0f)
                PerfGuardThrottled = true;
        }
        else if (SmoothedFps > Config.PerfGuardMinFps + 6f)
        {
            _lowFpsTimer = 0f;
            _recoverFpsTimer += dt;
            if (_recoverFpsTimer >= 3.0f)
                PerfGuardThrottled = false;
        }
    }

    private void TryApplyEnvAutoPreset()
    {
        var inputs = new PresetRuleInputs(
            CutsceneCinemaEnabled: Config.CutsceneCinemaEnabled,
            IsInCutscene: IsInCutscene,
            PresetForCutscene: Config.PresetForCutscene,
            EnableZoneAutoPresets: Config.EnableZoneAutoPresets,
            TerritoryId: CurrentTerritoryId,
            ZonePresets: Config.ZonePresets,
            EnableEnvAutoPresets: Config.EnableEnvAutoPresets,
            IsRaining: IsRaining,
            EorzeaHour: CurrentEorzeaHour,
            PresetForDay: Config.PresetForDay,
            PresetForDusk: Config.PresetForDusk,
            PresetForNight: Config.PresetForNight,
            PresetForRain: Config.PresetForRain,
            SavedPresets: Config.SavedPresets,
            PresetForDawn: Config.PresetForDawn,
            IsSnowing: IsSnowing,
            PresetForSnow: Config.PresetForSnow,
            IsFoggy: CurrentWeatherId is 3 or 4,
            PresetForFog: Config.PresetForFog,
            IsExotic: WeatherClassifier.IsExoticEnvironment(CurrentTerritoryId, CurrentWeatherId),
            PresetForExotic: Config.PresetForExotic);

        var decision = _baseline.EvaluateAutoRules(in inputs, code => Config.TryDeserializeShareCode(code, out _));
        if (decision.Kind == PresetRuleActionKind.ApplyPreset)
        {
            if (!Config.SavedPresets.TryGetValue(decision.PresetName, out var code) ||
                !ApplyPresetShareCodeSmooth(code, out _, isAutoRule: true))
            {
                _baseline.RevertLastAutoDecision();
            }
        }
        else if (decision.Kind == PresetRuleActionKind.RestoreManualBaseline &&
                 !string.IsNullOrWhiteSpace(_baseline.ManualBaselineCode))
        {
            if (!ApplyPresetShareCodeSmooth(_baseline.ManualBaselineCode, out _, isAutoRule: true, isRestoreManualBaseline: true))
                _baseline.RevertLastAutoDecision();
        }
    }

    private SceneMode DetectSceneMode()
    {
        if (_clientState.IsGPosing)
            return SceneMode.GPose;

        if (_condition[ConditionFlag.BoundByDuty] || _condition[ConditionFlag.BoundByDuty56] || _condition[ConditionFlag.BoundByDuty95])
            return SceneMode.Duty;

        return SceneMode.Normal;
    }

    private void SyncParametersToGpu()
    {
        if (!ShaderHook.IsInitialized)
            return;

        var buffer = IniParamsBuffer.FromConfiguration(
            Config,
            CurrentSceneMode,
            LiveRainWetness,
            TrackedTargetDistance,
            out var bypass,
            out var ssgiCompute,
            out var dofCompute,
            out var studioCompute,
            out var bloomCompute,
            out var ssrCompute,
            out var filmGrading,
            LiveRainPrecipitation,
            LiveSnowCoverage,
            LiveGodRayWeatherFactor,
            CurrentEorzeaHour,
            CurrentWeatherId,
            LiveEaveDrainage,
            LiveDynamicRainIntensity,
            LiveWindXZ,
            LiveRainTiltXZ,
            LiveGustPulse,
            LivePuddleLevel,
            LivePorousDampness,
            LiveRainClock,
            LiveWindTransportOffsetXZ);

        studioCompute.UseWorldAnchor = (Config.StudioAnchorMode != 0 || Config.LocalMaskEnabled) && StudioAnchorWorldPos.HasValue;
        studioCompute.AnchorWorldPos = StudioAnchorWorldPos ?? Vector3.Zero;
        studioCompute.UseWorldRimDir = Config.StudioRimDirMode != 0;
        studioCompute.WorldRimDir = StudioWorldRimDir;
        studioCompute.SunWorldDir = EorzeaSunWorldDir;
        studioCompute.DebugViewMode = (Config.Enabled && !bypass)
            ? Config.SsgiDebugMode switch
            {
                4 => 1,  // r14 Material Classification
                11 => 2, // r17 Snow Roof Exposure (White=Open, Black=Sheltered, Magenta=Unknown)
                12 => 3, // r17 Snow Final Mask (White=Snowable, Black=Excluded, Magenta=Unknown)
                13 => 4, // r17 MatID Buckets (Character Clothes vs Terrain Discovery)
                _ => 0,
            }
            : 0;
        studioCompute.LocalMaskPreview = LocalMaskPreview;
        studioCompute.EaveDripDebug = Config.Enabled && !bypass && Config.EaveRainDripsEnabled && EaveDripDebugPreview;

        var rigActive = Config.Enabled && !bypass && Config.StudioRigEnabled &&
                        (!Config.StudioOnlyInGPose || CurrentSceneMode == SceneMode.GPose) &&
                        StudioAnchorWorldPos.HasValue;
        if (rigActive)
        {
            var anchor = StudioAnchorWorldPos!.Value;
            studioCompute.RigLight0PosRad = new Vector4(anchor + Config.RigLight0Offset, Math.Clamp(Config.RigLight0Radius, 0.8f, 15f));
            studioCompute.RigLight0ColInt = new Vector4(Config.RigLight0Color, Config.RigLight0Enabled ? Math.Clamp(Config.RigLight0Intensity, 0f, 3f) : 0f);
            studioCompute.RigLight1PosRad = new Vector4(anchor + Config.RigLight1Offset, Math.Clamp(Config.RigLight1Radius, 0.8f, 15f));
            studioCompute.RigLight1ColInt = new Vector4(Config.RigLight1Color, Config.RigLight1Enabled ? Math.Clamp(Config.RigLight1Intensity, 0f, 3f) : 0f);
            studioCompute.RigLight2PosRad = new Vector4(anchor + Config.RigLight2Offset, Math.Clamp(Config.RigLight2Radius, 0.8f, 15f));
            studioCompute.RigLight2ColInt = new Vector4(Config.RigLight2Color, Config.RigLight2Enabled ? Math.Clamp(Config.RigLight2Intensity, 0f, 3f) : 0f);
        }

        bloomCompute.SunScreenUV = SunScreenUV;
        bloomCompute.SunVisibility = SunVisibility;
        filmGrading.LetterboxHeight = LiveLetterbox;
        filmGrading.ProbeSlotIndex = Config.SsgiDebugMode switch
        {
            4 => 4, // r14 Material Classification overlay (uses t4 Material G-Buffer)
            5 => 1, // t1 SSS LUT
            6 => 3, // t3 Normal
            7 => 4, // t4 Material
            8 => 5, // t5 Albedo
            9 => 6, // t6 Tangent
            10 => 99, // r15 native Motion Vector (sVelocity.T)
            _ => 0,
        };
        filmGrading.ProbeChannelMode = Math.Clamp(ProbeChannelMode, 0, 4);

        if (PerfGuardThrottled)
        {
            ssgiCompute.Enabled = false;
            ssrCompute.Enabled = false;
            studioCompute.ContactShadowEnabled = false;
            studioCompute.SsssEnabled = false;
            studioCompute.LocalMaskEnabled = false;
            studioCompute.ObjectMotionBlurEnabled = false;
            studioCompute.FroxelFogEnabled = false;
            studioCompute.LensRainAmount = 0f;
            studioCompute.RainHaze = studioCompute.RainCurtain = 0f;
            studioCompute.LayerTime = 0f;
            studioCompute.PuddleAmount = studioCompute.PorousDampAmount = 0f;
            studioCompute.SkyRippleAmount = studioCompute.EaveRippleAmount = 0f;
            studioCompute.SnowAccumulationAmount = 0f;
            ssrCompute.UsePuddleField = false;
        }

        if (HoldToCompareVanilla)
        {
            bypass = true;
            ssgiCompute.Enabled = false;
            dofCompute.Enabled = false;
            studioCompute.FillEnabled = false;
            studioCompute.RimEnabled = false;
            studioCompute.FogEnabled = false;
            studioCompute.ContactShadowEnabled = false;
            studioCompute.SsssEnabled = false;
            studioCompute.LocalMaskEnabled = false;
            studioCompute.ObjectMotionBlurEnabled = false;
            studioCompute.FroxelFogEnabled = false;
            studioCompute.LensRainAmount = 0f;
            studioCompute.RainHaze = studioCompute.RainCurtain = 0f;
            studioCompute.LayerTime = 0f;
            studioCompute.PuddleAmount = studioCompute.PorousDampAmount = 0f;
            studioCompute.SkyRippleAmount = studioCompute.EaveRippleAmount = 0f;
            studioCompute.SnowAccumulationAmount = 0f;
            studioCompute.RigLight0ColInt = Vector4.Zero;
            studioCompute.RigLight1ColInt = Vector4.Zero;
            studioCompute.RigLight2ColInt = Vector4.Zero;
            bloomCompute.Enabled = false;
            bloomCompute.GodRayIntensity = 0f;
            ssrCompute.Enabled = false;
            ssrCompute.UsePuddleField = false;
            filmGrading.LetterboxHeight = 0f;
        }

        ShaderHook.UpdateParameters(buffer, bypass);
        ShaderHook.Ssgi.UpdateSettings(ssgiCompute, dofCompute, studioCompute, bloomCompute, ssrCompute, filmGrading);
    }

    private void DrawUi()
    {
        HandleGlobalHotkeys();
        _windowSystem.Draw();
        DrawFocusPickerOverlay();
        DrawLightGizmoOverlay();
    }

    private void HandleGlobalHotkeys()
    {
        if (!Config.EnableHotkeys)
            return;

        var io = ImGui.GetIO();
        if (io.WantTextInput)
            return;

        if (io.KeyCtrl && io.KeyShift)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.S, false))
            {
                Config.Enabled = !Config.Enabled;
                SaveConfigAndSync(visualChanged: false);
            }
            else if (ImGui.IsKeyPressed(ImGuiKey.C, false))
            {
                Config.SplitCompareEnabled = !Config.SplitCompareEnabled;
                SaveConfigAndSync(visualChanged: false);
            }
            else if (ImGui.IsKeyPressed(ImGuiKey.F, false))
            {
                IsPickingFocusPoint = !IsPickingFocusPoint;
            }
        }
    }

    private void DrawLightGizmoOverlay()
    {
        if (!Config.StudioRigEnabled || !Config.ShowLightGizmo || !StudioAnchorWorldPos.HasValue)
            return;

        var anchor = StudioAnchorWorldPos.Value;
        var dl = ImGui.GetForegroundDrawList();
        var io = ImGui.GetIO();
        var mouse = ImGui.GetMousePos();

        var offsets = new[] { Config.RigLight0Offset, Config.RigLight1Offset, Config.RigLight2Offset };
        var enabled = new[] { Config.RigLight0Enabled, Config.RigLight1Enabled, Config.RigLight2Enabled };
        var colors = new[] { Config.RigLight0Color, Config.RigLight1Color, Config.RigLight2Color };

        for (var i = 0; i < 3; i++)
        {
            if (!enabled[i]) continue;
            var worldPos = anchor + offsets[i];
            if (!_gameGui.WorldToScreen(worldPos, out var sp)) continue;

            var colU32 = ImGui.ColorConvertFloat4ToU32(new Vector4(colors[i].X, colors[i].Y, colors[i].Z, 0.92f));
            var isHovered = Vector2.Distance(mouse, sp) < 16f && !io.WantCaptureMouse;
            var isDragging = _draggingLightIdx == i;

            if (isHovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                _draggingLightIdx = i;
                _draggingLightMoved = false;
            }

            dl.AddCircleFilled(sp, isDragging ? 11f : 9f, colU32, 20);
            dl.AddCircle(sp, isDragging ? 15f : 12f, isHovered || isDragging ? 0xFFFFFFFF : 0xCC000000, 20, 2f);
            dl.AddText(new Vector2(sp.X + 14f, sp.Y - 7f), 0xFFFFFFFF, $"L{i + 1}");
        }

        if (_draggingLightIdx >= 0)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                var delta = io.MouseDelta;
                if (delta.LengthSquared() > 0.01f)
                {
                    // Project screen-space mouse drag along camera right & up vectors into 3D world offset!
                    var camMgr = CameraManager.Instance();
                    var cam = camMgr != null ? camMgr->GetActiveCamera() : null;
                    Vector3 right = Vector3.UnitX;
                    Vector3 up = Vector3.UnitY;
                    if (cam != null)
                    {
                        var fwd = Vector3.Normalize(new Vector3(cam->CameraBase.SceneCamera.LookAtVector.X,
                                                                cam->CameraBase.SceneCamera.LookAtVector.Y,
                                                                cam->CameraBase.SceneCamera.LookAtVector.Z) -
                                                    new Vector3(cam->CameraBase.SceneCamera.Object.Position.X,
                                                                cam->CameraBase.SceneCamera.Object.Position.Y,
                                                                cam->CameraBase.SceneCamera.Object.Position.Z));
                        right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
                        up = Vector3.UnitY;
                    }
                    var worldDelta = right * (delta.X * 0.012f) + up * (-delta.Y * 0.012f);
                    if (_draggingLightIdx == 0) Config.RigLight0Offset += worldDelta;
                    else if (_draggingLightIdx == 1) Config.RigLight1Offset += worldDelta;
                    else if (_draggingLightIdx == 2) Config.RigLight2Offset += worldDelta;
                    _draggingLightMoved = true;
                    SyncParametersToGpu();
                }
            }
            else
            {
                var moved = _draggingLightMoved;
                _draggingLightIdx = -1;
                _draggingLightMoved = false;
                if (moved)
                    SaveConfigAndSync(visualChanged: true);
            }
        }
    }

    private void DrawFocusPickerOverlay()
    {
        var vp = ImGui.GetMainViewport();
        var vpPos = vp.Pos;
        var vpSize = vp.Size;
        if (vpSize.X < 10 || vpSize.Y < 10)
            return;

        if (IsPickingFocusPoint)
        {
            var mouse = ImGui.GetMousePos();
            var dl = ImGui.GetForegroundDrawList();
            dl.AddCircle(mouse, 14f, 0xFF40E0FF, 24, 2f);
            dl.AddLine(new Vector2(mouse.X - 20f, mouse.Y), new Vector2(mouse.X + 20f, mouse.Y), 0xFF40E0FF, 1.5f);
            dl.AddLine(new Vector2(mouse.X, mouse.Y - 20f), new Vector2(mouse.X, mouse.Y + 20f), 0xFF40E0FF, 1.5f);
            dl.AddText(new Vector2(mouse.X + 18f, mouse.Y - 10f), 0xFFFFFFFF, "左键点击画面锁定焦点 / 右键取消");

            if (!ImGui.GetIO().WantCaptureMouse && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                var before = Config.CloneVisualSnapshot();
                Config.ComputeDofTrackTarget = false;
                Config.ComputeDofAutoFocus = true;
                Config.ComputeDofFocusX = Math.Clamp((mouse.X - vpPos.X) / vpSize.X, 0.02f, 0.98f);
                Config.ComputeDofFocusY = Math.Clamp((mouse.Y - vpPos.Y) / vpSize.Y, 0.02f, 0.98f);
                IsPickingFocusPoint = false;
                _focusIndicatorUntilTick = Environment.TickCount64 + 1800;
                SaveConfigAndSync(visualChanged: !Configuration.AreVisualParametersEqual(before, Config));
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                IsPickingFocusPoint = false;
            }
        }
        else if (Environment.TickCount64 < _focusIndicatorUntilTick)
        {
            var pt = new Vector2(vpPos.X + Config.ComputeDofFocusX * vpSize.X, vpPos.Y + Config.ComputeDofFocusY * vpSize.Y);
            var dl = ImGui.GetForegroundDrawList();
            dl.AddCircle(pt, 12f, 0xCC55FF88, 24, 2f);
            dl.AddCircleFilled(pt, 2.5f, 0xFF55FF88);
        }
    }

    private void OpenMainUi() => _mainWindow.IsOpen = true;

    public void Dispose()
    {
        _framework.Update -= OnFrameworkUpdate;
        _pluginInterface.UiBuilder.Draw -= DrawUi;
        _pluginInterface.UiBuilder.OpenConfigUi -= OpenMainUi;
        _pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;
        _commandManager.RemoveHandler(CommandName);

        _windowSystem.RemoveAllWindows();
        ShaderHook.Ssgi.SetTrial(null);
        ShaderHook.RainDraws.Stop();
        ShaderHook.EngineData.Stop();
        ShaderHook.Dispose();
    }
}
