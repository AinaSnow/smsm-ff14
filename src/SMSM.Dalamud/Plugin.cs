using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SMSM.Dalamud;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/smsm";

    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly ICommandManager _commandManager;
    private readonly IFramework _framework;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IPluginLog _log;

    private readonly WindowSystem _windowSystem = new("SMSM.Dalamud");
    private readonly MainWindow _mainWindow;

    public Configuration Config { get; }
    public Dx11ShaderHook ShaderHook { get; }
    public ResourceShaderScanner Scanner { get; }
    public SceneMode CurrentSceneMode { get; private set; } = SceneMode.Normal;
    public bool HoldToCompareVanilla { get; set; }
    public bool IsPickingFocusPoint { get; set; }

    private SceneMode _lastAppliedSceneMode = (SceneMode)(-1);
    private bool _lastHoldCompare;
    private long _focusIndicatorUntilTick;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IFramework framework,
        IClientState clientState,
        ICondition condition,
        IDataManager dataManager,
        IGameInteropProvider interop,
        IPluginLog log)
    {
        _pluginInterface = pluginInterface;
        _commandManager = commandManager;
        _framework = framework;
        _clientState = clientState;
        _condition = condition;
        _log = log;

        Config = _pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        ShaderHook = new Dx11ShaderHook(_log, interop);
        Scanner = new ResourceShaderScanner(dataManager, _log);

        var shaderDir = Path.Combine(_pluginInterface.AssemblyLocation.DirectoryName ?? string.Empty, "Shaders");
        if (ShaderHook.Initialize(shaderDir))
        {
            Scanner.ScanLoadedShaders(ShaderHook);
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

        if (sceneMode != _lastAppliedSceneMode || HoldToCompareVanilla != _lastHoldCompare)
        {
            _lastAppliedSceneMode = sceneMode;
            _lastHoldCompare = HoldToCompareVanilla;
            SyncParametersToGpu();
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
            out var bypass,
            out var ssgiCompute,
            out var dofCompute,
            out var studioCompute,
            out var bloomCompute,
            out var filmGrading);

        if (HoldToCompareVanilla)
        {
            bypass = true;
            ssgiCompute.Enabled = false;
            dofCompute.Enabled = false;
            studioCompute.FillEnabled = false;
            studioCompute.RimEnabled = false;
            studioCompute.FogEnabled = false;
            bloomCompute.Enabled = false;
        }

        ShaderHook.UpdateParameters(buffer, bypass);
        ShaderHook.Ssgi.UpdateSettings(ssgiCompute, dofCompute, studioCompute, bloomCompute, filmGrading);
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
