using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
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
    public byte CurrentWeatherId { get; private set; }
    public string CurrentWeatherName { get; private set; } = "未知";
    public bool IsRaining { get; private set; }
    public float LiveRainWetness { get; private set; }
    public float? TrackedTargetDistance { get; private set; }
    public string TrackedTargetName { get; private set; } = "无";
    public Vector3? StudioAnchorWorldPos { get; private set; }
    public string StudioAnchorName { get; private set; } = "摄像机";
    public Vector3 StudioWorldRimDir { get; private set; } = new(0.7f, 0.45f, 0.55f);
    public Vector3 EorzeaSunWorldDir { get; private set; } = new(0.6f, 0.65f, 0.45f);
    public bool IsCrossfadingPreset => _crossfadeActive;
    public float CrossfadeProgress => _crossfadeActive && _crossfadeDuration > 0.001f ? Math.Clamp(_crossfadeElapsed / _crossfadeDuration, 0f, 1f) : 1f;

    private Configuration? _crossfadeFrom;
    private Configuration? _crossfadeTo;
    private string _crossfadeTargetCode = string.Empty;
    private float _crossfadeElapsed;
    private float _crossfadeDuration;
    private bool _crossfadeActive;

    private SceneMode _lastAppliedSceneMode = (SceneMode)(-1);
    private bool _lastHoldCompare;
    private float _lastSyncedWetness = -1f;
    private float _lastSyncedTargetDist = -1f;
    private Vector3 _lastSyncedAnchorPos = new(float.NaN);
    private Vector3 _lastSyncedRimDir = new(float.NaN);
    private string _lastAppliedEnvBucket = string.Empty;
    private long _focusIndicatorUntilTick;
    private readonly Dictionary<byte, (string Name, bool Wet)> _weatherCache = new();

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        ICondition condition,
        IDataManager dataManager,
        IObjectTable objectTable,
        ITargetManager targetManager,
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
        _log = log;

        Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Config.Saturation < 0.2f) Config.Saturation = 1.0f;
        if (Config.Contrast < 0.2f) Config.Contrast = 1.0f;
        ShaderHook = new Dx11ShaderHook(_log, interop);
        Scanner = new ResourceShaderScanner(dataManager, _log);

        var shaderDir = Path.Combine(_pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Shaders");
        if (ShaderHook.Initialize(shaderDir))
        {
            Scanner.ScanLoadedShaders(ShaderHook);
            if (!string.IsNullOrWhiteSpace(Config.LutFilePath) && File.Exists(Config.LutFilePath))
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

    public void SaveConfigAndSync()
    {
        _pluginInterface.SavePluginConfig(Config);
        SyncParametersToGpu();
    }

    public void RescanShaders()
    {
        if (ShaderHook.IsInitialized)
            Scanner.ScanLoadedShaders(ShaderHook);
    }

    public void ResetEnvPresetLatch()
    {
        _lastAppliedEnvBucket = string.Empty;
    }

    private void OnCommand(string command, string args)
    {
        var sub = args.Trim().ToLowerInvariant();
        switch (sub)
        {
            case "toggle":
                Config.Enabled = !Config.Enabled;
                SaveConfigAndSync();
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
        UpdateEnvironmentState(dt);
        UpdateTrackedTargetDistance();
        UpdateStudioLightTracking();
        TryApplyEnvAutoPreset();
        var crossfadeStepped = UpdatePresetCrossfade(dt);

        var anchorMoved = Config.StudioAnchorMode != 0 &&
                          StudioAnchorWorldPos.HasValue &&
                          (float.IsNaN(_lastSyncedAnchorPos.X) || Vector3.DistanceSquared(StudioAnchorWorldPos.Value, _lastSyncedAnchorPos) > 0.0025f);
        var rimDirMoved = (Config.StudioRimEnabled && Config.StudioRimDirMode != 0 || Config.ContactShadowEnabled) &&
                          (float.IsNaN(_lastSyncedRimDir.X) || Vector3.DistanceSquared(StudioWorldRimDir, _lastSyncedRimDir) > 0.0004f);

        var needSync = crossfadeStepped ||
                       sceneMode != _lastAppliedSceneMode ||
                       HoldToCompareVanilla != _lastHoldCompare ||
                       MathF.Abs(LiveRainWetness - _lastSyncedWetness) > 0.01f ||
                       (Config.ComputeDofTrackTarget && TrackedTargetDistance.HasValue && MathF.Abs(TrackedTargetDistance.Value - _lastSyncedTargetDist) > 0.03f) ||
                       anchorMoved ||
                       rimDirMoved;

        if (needSync)
        {
            _lastAppliedSceneMode = sceneMode;
            _lastHoldCompare = HoldToCompareVanilla;
            _lastSyncedWetness = LiveRainWetness;
            _lastSyncedTargetDist = TrackedTargetDistance ?? -1f;
            _lastSyncedAnchorPos = StudioAnchorWorldPos ?? new Vector3(float.NaN);
            _lastSyncedRimDir = StudioWorldRimDir;
            SyncParametersToGpu();
        }
    }

    private void UpdateEnvironmentState(float dt)
    {
        var env = EnvManager.Instance();
        if (env == null)
            return;

        CurrentEorzeaHour = (env->DayTimeSeconds / 3600f) % 24f;
        if (CurrentEorzeaHour < 0f) CurrentEorzeaHour += 24f;

        var weatherId = env->ActiveWeather;
        if (weatherId != CurrentWeatherId || CurrentWeatherName == "未知")
        {
            CurrentWeatherId = weatherId;
            var info = LookupWeather(weatherId);
            CurrentWeatherName = info.Name;
            IsRaining = info.Wet;
        }

        // Smoothly transition rain puddle wetness over ~2.5s.
        var targetWet = IsRaining ? 1f : 0f;
        var step = Math.Clamp(dt * 0.4f, 0.005f, 0.1f);
        LiveRainWetness = LiveRainWetness < targetWet
            ? Math.Min(targetWet, LiveRainWetness + step)
            : Math.Max(targetWet, LiveRainWetness - step);
    }

    private (string Name, bool Wet) LookupWeather(byte weatherId)
    {
        if (_weatherCache.TryGetValue(weatherId, out var cached))
            return cached;

        var name = $"天气 #{weatherId}";
        var wet = weatherId is 7 or 8 or 10; // Rain, Showers, Thunderstorms
        try
        {
            var sheet = _dataManager.GetExcelSheet<Weather>();
            if (sheet != null && sheet.TryGetRow(weatherId, out var row))
            {
                var rowName = row.Name.ExtractText();
                if (!string.IsNullOrWhiteSpace(rowName))
                {
                    name = rowName;
                    wet = wet ||
                          rowName.Contains("Rain", StringComparison.OrdinalIgnoreCase) ||
                          rowName.Contains("Shower", StringComparison.OrdinalIgnoreCase) ||
                          rowName.Contains("Storm", StringComparison.OrdinalIgnoreCase) ||
                          rowName.Contains("雨") ||
                          rowName.Contains("暴雨") ||
                          rowName.Contains("雷雨");
                }
            }
        }
        catch { /* fallback to ID */ }

        var entry = (name, wet);
        _weatherCache[weatherId] = entry;
        return entry;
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
        // 1. Object Anchor (Self or Target, fallback to Self)
        if (Config.StudioAnchorMode == 0)
        {
            StudioAnchorWorldPos = null;
            StudioAnchorName = "摄像机";
        }
        else
        {
            var anchorObj = Config.StudioAnchorMode == 2
                ? (_targetManager.Target ?? _objectTable.LocalPlayer)
                : _objectTable.LocalPlayer;

            if (anchorObj != null)
            {
                // Offset Y +1.0m to center around character torso/shoulders.
                StudioAnchorWorldPos = anchorObj.Position + new Vector3(0f, 1.0f, 0f);
                StudioAnchorName = string.IsNullOrWhiteSpace(anchorObj.Name.TextValue) ? "角色" : anchorObj.Name.TextValue;
            }
            else
            {
                StudioAnchorWorldPos = null;
                StudioAnchorName = "未找到目标（回退摄像机）";
            }
        }

        // 2. Always compute Eorzea Sun/Moon world direction (used by Contact Shadows & optional Sun-Track Rim Light).
        var isDay = CurrentEorzeaHour >= 6f && CurrentEorzeaHour < 18f;
        var arc = isDay
            ? (CurrentEorzeaHour - 6f) / 12f
            : ((CurrentEorzeaHour >= 18f ? CurrentEorzeaHour - 18f : CurrentEorzeaHour + 6f) / 12f);
        var sunAngle = arc * MathF.PI; // 0 = East horizon, PI/2 = zenith, PI = West horizon
        var horiz = MathF.Cos(sunAngle);
        var elev = MathF.Max(0.25f, MathF.Sin(sunAngle) * 0.80f);
        EorzeaSunWorldDir = Vector3.Normalize(new Vector3(horiz, elev, 0.35f));

        // 3. World-Space Rim Light Direction (Mode 1 = World-Locked Azimuth, Mode 2 = Auto-Track Eorzea Sun/Moon)
        if (Config.StudioRimDirMode == 1)
        {
            var rad = Config.StudioRimAzimuthDeg * (MathF.PI / 180f);
            StudioWorldRimDir = Vector3.Normalize(new Vector3(MathF.Cos(rad), 0.35f, MathF.Sin(rad)));
        }
        else if (Config.StudioRimDirMode == 2)
        {
            var offsetRad = Config.StudioRimAzimuthDeg * (MathF.PI / 180f);
            var x = horiz * MathF.Cos(offsetRad) - 0.35f * MathF.Sin(offsetRad);
            var z = horiz * MathF.Sin(offsetRad) + 0.35f * MathF.Cos(offsetRad);
            StudioWorldRimDir = Vector3.Normalize(new Vector3(x, elev, z));
        }
        else
        {
            StudioWorldRimDir = EorzeaSunWorldDir;
        }
    }

    public bool ApplyPresetShareCodeSmooth(string code, out string message)
    {
        var dur = Math.Clamp(Config.PresetTransitionSeconds, 0f, 10f);
        if (dur < 0.08f)
        {
            _crossfadeActive = false;
            var ok = Config.TryImportShareCode(code, out message);
            if (ok) SaveConfigAndSync();
            return ok;
        }

        if (!Config.TryDeserializeShareCode(code, out var target) || target == null)
        {
            message = "预设解析失败";
            return false;
        }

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

        if (u >= 1f)
        {
            _crossfadeActive = false;
            Config.TryImportShareCode(_crossfadeTargetCode, out _);
            _pluginInterface.SavePluginConfig(Config);
        }

        return true;
    }

    private void TryApplyEnvAutoPreset()
    {
        if (!Config.EnableEnvAutoPresets || Config.SavedPresets.Count == 0)
            return;

        string bucket;
        string targetPreset;
        if (IsRaining && !string.IsNullOrWhiteSpace(Config.PresetForRain))
        {
            bucket = "Rain";
            targetPreset = Config.PresetForRain;
        }
        else if (CurrentEorzeaHour >= 17f && CurrentEorzeaHour < 20f && !string.IsNullOrWhiteSpace(Config.PresetForDusk))
        {
            bucket = "Dusk";
            targetPreset = Config.PresetForDusk;
        }
        else if ((CurrentEorzeaHour >= 20f || CurrentEorzeaHour < 6f) && !string.IsNullOrWhiteSpace(Config.PresetForNight))
        {
            bucket = "Night";
            targetPreset = Config.PresetForNight;
        }
        else
        {
            bucket = "Day";
            targetPreset = Config.PresetForDay;
        }

        if (bucket == _lastAppliedEnvBucket || string.IsNullOrWhiteSpace(targetPreset))
            return;

        _lastAppliedEnvBucket = bucket;
        if (Config.SavedPresets.TryGetValue(targetPreset, out var code))
        {
            ApplyPresetShareCodeSmooth(code, out _);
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
            out var filmGrading);

        studioCompute.UseWorldAnchor = Config.StudioAnchorMode != 0 && StudioAnchorWorldPos.HasValue;
        studioCompute.AnchorWorldPos = StudioAnchorWorldPos ?? Vector3.Zero;
        studioCompute.UseWorldRimDir = Config.StudioRimDirMode != 0;
        studioCompute.WorldRimDir = StudioWorldRimDir;
        studioCompute.SunWorldDir = EorzeaSunWorldDir;

        if (HoldToCompareVanilla)
        {
            bypass = true;
            ssgiCompute.Enabled = false;
            dofCompute.Enabled = false;
            studioCompute.FillEnabled = false;
            studioCompute.RimEnabled = false;
            studioCompute.FogEnabled = false;
            bloomCompute.Enabled = false;
            ssrCompute.Enabled = false;
        }

        ShaderHook.UpdateParameters(buffer, bypass);
        ShaderHook.Ssgi.UpdateSettings(ssgiCompute, dofCompute, studioCompute, bloomCompute, ssrCompute, filmGrading);
    }

    private void DrawUi()
    {
        _windowSystem.Draw();
        DrawFocusPickerOverlay();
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
                Config.ComputeDofTrackTarget = false;
                Config.ComputeDofAutoFocus = true;
                Config.ComputeDofFocusX = Math.Clamp((mouse.X - vpPos.X) / vpSize.X, 0.02f, 0.98f);
                Config.ComputeDofFocusY = Math.Clamp((mouse.Y - vpPos.Y) / vpSize.Y, 0.02f, 0.98f);
                IsPickingFocusPoint = false;
                _focusIndicatorUntilTick = Environment.TickCount64 + 1800;
                SaveConfigAndSync();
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
        ShaderHook.Dispose();
    }
}
