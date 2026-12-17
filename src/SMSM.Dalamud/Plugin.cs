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

    private SceneMode _lastAppliedSceneMode = (SceneMode)(-1);
    private bool _lastHoldCompare;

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
            out var dofCompute);
        if (HoldToCompareVanilla)
        {
            bypass = true;
            ssgiCompute.Enabled = false;
            dofCompute.Enabled = false;
        }

        ShaderHook.UpdateParameters(buffer, bypass);
        ShaderHook.Ssgi.UpdateSettings(ssgiCompute, dofCompute);
    }

    private void DrawUi() => _windowSystem.Draw();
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
