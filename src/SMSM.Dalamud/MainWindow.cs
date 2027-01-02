using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace SMSM.Dalamud;

public sealed class MainWindow : Window
{
    private readonly Plugin _plugin;
    private float previewSeconds;
    private int previewWeather;
    private static readonly string[] PreviewLabels = ["雨", "暴雨", "雷雨", "微风", "强风"];
    private static readonly byte[] PreviewIds = [7, 8, 10, 5, 6];

    private static readonly string[] ToneLabels = ["R10（50% 混合基线）", "A（保色相高光 · 推荐）"];
    private static readonly string[] SharpenLabels = ["关", "轻（推荐）", "中", "强"];
    private static readonly string[] BokehLabels = ["关", "普通", "强（推荐）"];
    private static readonly string[] BladeLabels = ["完美圆形 (0)", "五边形复古 (5)", "六边形电影 (6)", "八边形定焦 (8)"];
    private static readonly int[] BladeValues = [0, 5, 6, 8];
    private static readonly string[] SsgiDebugLabels =
    [
        "正常混合（最终画面）",
        "仅显示间接反弹光 (GI)",
        "仅显示接触遮蔽 (AO)",
        "仅显示 SSR 反射图（材质 + 雨天）",
        "[材质分类] 红=皮肤 / 紫=发丝 / 金=金属光滑 / 青=湿润 / 黑=天空",
        "[G-Buffer 探测] t1 (SSS LUT)",
        "[G-Buffer 探测] t3 (Normal)",
        "[G-Buffer 探测] t4 (Material)",
        "[G-Buffer 探测] t5 (Albedo)",
        "[G-Buffer 探测] t6 (Tangent)",
        "[运动矢量] Motion Vector 速度场可视化",
        "[覆雪探测 1] 逐像素 3D 屋顶图露天权重 (白=露天 / 黑=屋檐下 / 洋红=越界)",
        "[覆雪探测 2] 覆雪候选遮罩 (白=可积雪 / 黑=排除 / 洋红=屋顶未知 / 黄=缺材质 / 青=缺水面)",
        "[覆雪探测 3] 材质 ID 分区 (红=皮肤 / 紫=发丝 / 色块=MatID)",
    ];
    private static readonly string[] ProbeChannelLabels = ["RGB", "R", "G", "B", "A"];
    private static readonly string[] StudioAnchorLabels = ["绑定摄像机（机顶灯）", "绑定自身角色（拉远不灭）", "绑定当前目标（无目标绑自身）", "绑定头部/面部（人像精光）"];
    private static readonly string[] StudioRimDirLabels = ["跟随摄像机视角", "锁定世界方向（转镜头不动）", "自动追踪太阳/月光 (ET)"];

    // Refined studio obsidian-slate palette with restrained Sapphire-Ice accent
    private static readonly Vector4 AccentCol = new(0.32f, 0.64f, 0.98f, 1.00f);
    private static readonly Vector4 AccentSoftCol = new(0.24f, 0.50f, 0.82f, 0.85f);
    private static readonly Vector4 AccentHoverCol = new(0.36f, 0.66f, 0.98f, 0.95f);
    private static readonly Vector4 OkCol = new(0.36f, 0.86f, 0.54f, 1.00f);
    private static readonly Vector4 WarnCol = new(0.96f, 0.72f, 0.30f, 1.00f);
    private static readonly Vector4 ErrCol = new(0.94f, 0.42f, 0.38f, 1.00f);
    private static readonly Vector4 MutedCol = new(0.62f, 0.66f, 0.74f, 1.00f);
    private static readonly Vector4 SectionLabelCol = new(0.76f, 0.84f, 0.96f, 1.00f);

    private string _newPresetName = string.Empty;
    private string _shareCodeInput = string.Empty;
    private string _presetFeedback = string.Empty;
    private string _lutPathInput = string.Empty;
    private string _lutFeedback = string.Empty;
    private string _probeCopyFeedback = string.Empty;
    private string _motionProbeCopyFeedback = string.Empty;

    public MainWindow(Plugin plugin)
        : base("SMSM Studio · 原生光影工作室##SMSMMainWindow")
    {
        _plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 520),
            MaximumSize = new Vector2(860, 980),
        };
    }

    public override void Draw()
    {
        var config = _plugin.Config;
        var hook = _plugin.ShaderHook;
        var visualChanged = false;
        var prefChanged = false;

        PushStudioTheme();
        try
        {
            DrawHeaderBar(config, hook, ref prefChanged);

            ImGui.Spacing();
            if (ImGui.BeginTabBar("##SmsmStudioTabs", ImGuiTabBarFlags.FittingPolicyScroll))
            {
                if (ImGui.BeginTabItem("  总览与预设  "))
                {
                    DrawOverviewTab(config, hook, ref visualChanged, ref prefChanged);
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("  环境与天气  "))
                {
                    ImGui.BeginDisabled(!config.Enabled);
                    DrawEnvironmentTab(config, hook, ref visualChanged);
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("  人像与摄影棚  "))
                {
                    ImGui.BeginDisabled(!config.Enabled);
                    DrawPortraitStudioTab(config, hook, ref visualChanged, ref prefChanged);
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("  泛光与调色  "))
                {
                    ImGui.BeginDisabled(!config.Enabled);
                    DrawBloomFilmTab(config, ref visualChanged, ref prefChanged);
                    ImGui.EndDisabled();
                    ImGui.EndTabItem();
                }

                if (ImGui.BeginTabItem("  诊断与开发  "))
                {
                    DrawDiagnosticsTab(config, hook, ref visualChanged, ref prefChanged);
                    ImGui.EndTabItem();
                }

                ImGui.EndTabBar();
            }
        }
        finally
        {
            PopStudioTheme();
        }

        if (visualChanged)
            _plugin.SaveConfigAndSync(visualChanged: true);
        else if (prefChanged)
            _plugin.SaveConfigAndSync(visualChanged: false);
    }

    private void DrawHeaderBar(Configuration config, Dx11ShaderHook hook, ref bool prefChanged)
    {
        var t = hook.Ssgi.LastTiming;
        var etH = (int)_plugin.CurrentEorzeaHour;
        var etM = (int)((_plugin.CurrentEorzeaHour - etH) * 60f);
        var sceneText = _plugin.CurrentSceneMode switch
        {
            SceneMode.GPose => "GPose 摄影",
            SceneMode.Duty => "副本中",
            _ => "常规游玩",
        };
        var weatherBadge = _plugin.IsRaining ? " · 雨" : _plugin.IsSnowing ? " · 雪" : string.Empty;

        // Compact elevated status banner
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.11f, 0.12f, 0.15f, 0.96f));
        ImGui.BeginChild("##SmsmHeaderCard", new Vector2(0, 66f), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);

        // Row 1: Engine status + compact telemetry on the right
        var dotColor = !hook.IsInitialized ? ErrCol : (config.Enabled ? OkCol : WarnCol);
        ImGui.TextColored(dotColor, "●");
        ImGui.SameLine(0, 6f);
        ImGui.TextUnformatted(hook.IsInitialized
            ? (config.Enabled ? "SMSM 原生渲染运行中" : "SMSM 已暂停（原版画面）")
            : hook.StatusMessage);

        var telemetry = $"{sceneText}  ·  ET {etH:D2}:{etM:D2} {_plugin.CurrentWeatherName}{weatherBadge}  ·  {_plugin.SmoothedFps:F0} FPS  ·  {t.TotalMs:F2} ms";
        var avail = ImGui.GetContentRegionAvail().X;
        var textW = ImGui.CalcTextSize(telemetry).X;
        if (avail > textW + 16f)
        {
            ImGui.SameLine(ImGui.GetWindowWidth() - textW - 16f);
            ImGui.TextColored(MutedCol, telemetry);
        }

        // Row 2: Master controls
        var enabled = config.Enabled;
        if (ImGui.Checkbox("启用 SMSM", ref enabled))
        {
            config.Enabled = enabled;
            prefChanged = true;
        }

        ImGui.SameLine(0, 12f);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.20f, 0.23f, 0.29f, 1.0f));
        ImGui.Button("按住对比原版");
        _plugin.HoldToCompareVanilla = ImGui.IsItemActive();
        ImGui.PopStyleColor();

        ImGui.SameLine(0, 12f);
        var splitOn = config.SplitCompareEnabled;
        if (ImGui.Checkbox("A/B 分屏", ref splitOn))
        {
            config.SplitCompareEnabled = splitOn;
            prefChanged = true;
        }
        if (config.SplitCompareEnabled)
        {
            ImGui.SameLine(0, 8f);
            ImGui.SetNextItemWidth(110f);
            var pct = config.SplitCompareX * 100f;
            if (ImGui.SliderFloat("##SplitX", ref pct, 5f, 95f, "%.0f%%"))
            {
                config.SplitCompareX = pct / 100f;
                prefChanged = true;
            }
        }

        if (!string.IsNullOrEmpty(_plugin.ActiveAutoRuleLabel))
        {
            var badge = $"自动：{StripOfficialPrefix(_plugin.ActiveAutoRuleLabel)}";
            var bw = ImGui.CalcTextSize(badge).X;
            if (ImGui.GetContentRegionAvail().X > bw + 12f)
            {
                ImGui.SameLine(ImGui.GetWindowWidth() - bw - 16f);
                ImGui.TextColored(AccentCol, badge);
            }
        }

        ImGui.EndChild();
        ImGui.PopStyleColor();

        // Contextual alert strip (only visible when PerfGuard or Duty auto-throttle is active)
        if (_plugin.PerfGuardThrottled)
        {
            ImGui.TextColored(WarnCol, $"▲ 帧率保护生效（{_plugin.SmoothedFps:F0} < {config.PerfGuardMinFps:F0} FPS）：已自动暂停高开销光影以稳帧");
        }
        else if (config.Enabled && config.EnableAutoProfiles && _plugin.CurrentSceneMode == SceneMode.Duty &&
                 (config.AutoBypassInDuty || config.AutoDisableSsgiInDuty))
        {
            ImGui.TextColored(WarnCol, config.AutoBypassInDuty
                ? "▲ 副本极限性能已生效：当前已自动旁路回原版"
                : "▲ 副本自动优化已生效：重度光影已按设置暂停");
        }
    }

    private void DrawOverviewTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;
        var t = hook.Ssgi.LastTiming;

        ImGui.Spacing();
        DrawSectionEyebrow("快捷风格档位", "一键切换基准画质，不会影响下方的自动联动与热键偏好");

        if (ImGui.BeginTable("##QuickMasterPresets", 4, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (DrawAccentCardButton("日常通透", "均衡自然 · 开箱推荐", true))
            {
                config.ApplyDefaultPreset();
                _presetFeedback = "已切换为「日常通透」基准画质";
                visualChanged = true;
            }
            ImGui.TableNextColumn();
            if (DrawAccentCardButton("清透日系", "明亮干净 · 无暗角", false))
            {
                config.ApplyFreshAnimePreset();
                _presetFeedback = "已切换为「清透日系」画质";
                visualChanged = true;
            }
            ImGui.TableNextColumn();
            if (DrawAccentCardButton("电影人像", "GPose 补光 · 六角散景", false))
            {
                config.ApplyCinemaPortraitPreset();
                _presetFeedback = "已切换为「电影人像」画质";
                visualChanged = true;
            }
            ImGui.TableNextColumn();
            if (DrawAccentCardButton("性能优先", "极低开销 · 仅保留基础", false))
            {
                config.ApplyPerformancePreset();
                _presetFeedback = "已切换为「性能优先」画质";
                visualChanged = true;
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        DrawSectionEyebrow("昼夜与天气智能联动", "按艾欧泽亚时间 (ET) 与实时天气平滑切换预设");

        var envAuto = config.EnableEnvAutoPresets;
        if (ImGui.Checkbox("启用昼夜 / 天气自动切预设", ref envAuto))
        {
            config.EnableEnvAutoPresets = envAuto;
            _plugin.ResetEnvPresetLatch();
            changed = true;
        }
        ImGui.SameLine(0, 12f);
        ImGui.PushStyleColor(ImGuiCol.Button, AccentSoftCol);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, AccentHoverCol);
        if (ImGui.SmallButton("一键载入官方八景套组"))
        {
            config.InstallOfficialEnvPresetSuite();
            _plugin.ResetEnvPresetLatch();
            _presetFeedback = "已载入并绑定官方八景套组（朝霞 / 晴日 / 日落 / 星夜 / 雨夜 / 雪境 / 薄雾 / 异界星海）";
            changed = true;
        }
        ImGui.PopStyleColor(2);

        if (config.EnableEnvAutoPresets)
        {
            ImGui.Indent(8f);
            var presetNames = new List<string> { "（不切换）" };
            presetNames.AddRange(config.SavedPresets.Keys);
            var arr = presetNames.ToArray();

            if (ImGui.BeginTable("##EnvBindingsGrid", 2, ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("清晨 05-07", arr, config.PresetForDawn, v => config.PresetForDawn = v);
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("白天 07-16", arr, config.PresetForDay, v => config.PresetForDay = v);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("黄昏 16-19", arr, config.PresetForDusk, v => config.PresetForDusk = v);
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("深夜 19-05", arr, config.PresetForNight, v => config.PresetForNight = v);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("雨天优先", arr, config.PresetForRain, v => config.PresetForRain = v);
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("雪天优先", arr, config.PresetForSnow, v => config.PresetForSnow = v);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("薄雾/阴云", arr, config.PresetForFog, v => config.PresetForFog = v);
                ImGui.TableNextColumn();
                changed |= DrawCompactPresetCombo("宇宙/异界/磁暴", arr, config.PresetForExotic, v => config.PresetForExotic = v);
                ImGui.EndTable();
            }

            ImGui.SetNextItemWidth(220f);
            var transSec = config.PresetTransitionSeconds;
            if (ImGui.SliderFloat("预设渐变时长 (秒)", ref transSec, 0f, 6f, transSec < 0.08f ? "瞬间切换" : "%.1f 秒"))
            {
                config.PresetTransitionSeconds = transSec;
                changed = true;
            }

            if (_plugin.IsCrossfadingPreset)
                ImGui.TextColored(OkCol, $"正在平滑过渡预设... {_plugin.CrossfadeProgress * 100f:F0}%");
            ImGui.Unindent(8f);
        }
        else
        {
            ImGui.SetNextItemWidth(220f);
            var transSec = config.PresetTransitionSeconds;
            if (ImGui.SliderFloat("预设渐变时长 (秒)", ref transSec, 0f, 6f, transSec < 0.08f ? "瞬间切换" : "%.1f 秒"))
            {
                config.PresetTransitionSeconds = transSec;
                changed = true;
            }
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("场景自动化、过场电影与帧率保护"))
        {
            ImGui.Indent(8f);

            var auto = config.EnableAutoProfiles;
            if (ImGui.Checkbox("启用副本 / GPose 场景联动", ref auto)) { config.EnableAutoProfiles = auto; changed = true; }

            ImGui.BeginDisabled(!config.EnableAutoProfiles);
            ImGui.Indent(12f);
            var dutyShadowOff = config.AutoDisableShadowsInDuty;
            if (ImGui.Checkbox("进入副本关闭法线细节阴影", ref dutyShadowOff)) { config.AutoDisableShadowsInDuty = dutyShadowOff; changed = true; }
            var dutySsgiOff = config.AutoDisableSsgiInDuty;
            if (ImGui.Checkbox("进入副本暂停重度特效（SSGI / SSR / 体素雾 / 积雪 / SSSS）", ref dutySsgiOff)) { config.AutoDisableSsgiInDuty = dutySsgiOff; changed = true; }
            var dutyBypass = config.AutoBypassInDuty;
            if (ImGui.Checkbox("进入副本完全旁路回原版（极限帧率）", ref dutyBypass)) { config.AutoBypassInDuty = dutyBypass; changed = true; }
            var gposeBoost = config.AutoBoostInGPose;
            if (ImGui.Checkbox("进入 GPose 自动开启法线细节阴影", ref gposeBoost)) { config.AutoBoostInGPose = gposeBoost; changed = true; }
            ImGui.Unindent(12f);
            ImGui.EndDisabled();

            ImGui.Spacing();
            var csCinema = config.CutsceneCinemaEnabled;
            if (ImGui.Checkbox("主线过场自动开启宽银幕电影模式", ref csCinema)) { config.CutsceneCinemaEnabled = csCinema; changed = true; }
            HelpMark("过场字幕会正常显示在宽银幕黑边之上，不会遮挡台词。");
            if (config.CutsceneCinemaEnabled)
            {
                ImGui.Indent(12f);
                ImGui.SetNextItemWidth(220f);
                var barH = config.CutsceneLetterboxHeight;
                if (ImGui.SliderFloat("黑边高度", ref barH, 0f, 0.16f, barH < 0.005f ? "无黑边" : "%.3f (2.39:1)"))
                {
                    config.CutsceneLetterboxHeight = barH;
                    changed = true;
                }
                var csPresetNames = new List<string> { "（不切预设，仅加黑边）" };
                csPresetNames.AddRange(config.SavedPresets.Keys);
                ImGui.SetNextItemWidth(220f);
                changed |= DrawPresetBindingCombo("过场专属预设", csPresetNames.ToArray(), config.PresetForCutscene, v => config.PresetForCutscene = v);
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var zoneAuto = config.EnableZoneAutoPresets;
            if (ImGui.Checkbox($"按地图自动切预设（当前：{_plugin.CurrentZoneName}）", ref zoneAuto))
            {
                config.EnableZoneAutoPresets = zoneAuto;
                _plugin.ResetEnvPresetLatch();
                changed = true;
            }
            if (config.EnableZoneAutoPresets && _plugin.CurrentTerritoryId != 0 && config.SavedPresets.Count > 0)
            {
                ImGui.Indent(12f);
                var zNames = new List<string> { "（不绑定当前地图）" };
                zNames.AddRange(config.SavedPresets.Keys);
                config.ZonePresets.TryGetValue(_plugin.CurrentTerritoryId, out var curZonePreset);
                ImGui.SetNextItemWidth(240f);
                changed |= DrawPresetBindingCombo("当前地图绑定", zNames.ToArray(), curZonePreset ?? string.Empty, v =>
                {
                    if (string.IsNullOrEmpty(v)) config.ZonePresets.Remove(_plugin.CurrentTerritoryId);
                    else config.ZonePresets[_plugin.CurrentTerritoryId] = v;
                    _plugin.ResetEnvPresetLatch();
                });
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var hkOn = config.EnableHotkeys;
            if (ImGui.Checkbox("全局快捷键（Ctrl+Shift+S 开关 / C 分屏 / F 选焦点）", ref hkOn)) { config.EnableHotkeys = hkOn; changed = true; }

            var pgOn = config.EnableDynamicPerfGuard;
            if (ImGui.Checkbox($"帧率自适应降档保护（当前 {_plugin.SmoothedFps:F0} FPS）", ref pgOn)) { config.EnableDynamicPerfGuard = pgOn; changed = true; }
            if (config.EnableDynamicPerfGuard)
            {
                ImGui.Indent(12f);
                ImGui.SetNextItemWidth(220f);
                var minFps = config.PerfGuardMinFps;
                if (ImGui.SliderFloat("触发保护阈值 (FPS)", ref minFps, 25f, 90f, "%.0f FPS")) { config.PerfGuardMinFps = minFps; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Unindent(8f);
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("预设库与分享码", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(6f);

            // Save / Share bar
            ImGui.SetNextItemWidth(200f);
            ImGui.InputTextWithHint("##PresetName", "输入新预设名称...", ref _newPresetName, 40);
            ImGui.SameLine(0, 6f);
            if (ImGui.Button("保存当前") && !string.IsNullOrWhiteSpace(_newPresetName))
            {
                var trimmed = _newPresetName.Trim();
                config.SavedPresets[trimmed] = config.ExportShareCode();
                _presetFeedback = $"已保存预设：{trimmed}";
                _newPresetName = string.Empty;
                changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.Button("复制分享码"))
            {
                ImGui.SetClipboardText(config.ExportShareCode());
                _presetFeedback = "当前配置分享码已复制到剪贴板";
            }

            ImGui.SetNextItemWidth(300f);
            ImGui.InputTextWithHint("##ShareCodeIn", "粘贴 SMSM1:... 分享码以导入", ref _shareCodeInput, 4096);
            ImGui.SameLine(0, 6f);
            if (ImGui.Button("导入分享码") && !string.IsNullOrWhiteSpace(_shareCodeInput))
            {
                if (config.TryImportShareCode(_shareCodeInput, out var msg))
                {
                    _shareCodeInput = string.Empty;
                    visualChanged = true;
                }
                _presetFeedback = msg;
            }

            if (!string.IsNullOrEmpty(_presetFeedback))
                ImGui.TextColored(AccentCol, _presetFeedback);

            // Split SavedPresets cleanly into Official vs Custom
            var officialEntries = new List<(string Name, string Code, Configuration.OfficialPresetMeta? Meta)>();
            var customEntries = new List<(string Name, string Code)>();
            foreach (var (name, code) in config.SavedPresets)
            {
                var meta = Array.Find(Configuration.OfficialEnvPresetCatalog, m => m.Name == name);
                if (meta.Name != null)
                    officialEntries.Add((name, code, meta));
                else
                    customEntries.Add((name, code));
            }

            if (officialEntries.Count > 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(MutedCol, "官方精选场景预设");
                if (ImGui.BeginTable("##OfficialPresetGrid", 2, ImGuiTableFlags.SizingStretchSame))
                {
                    for (var i = 0; i < officialEntries.Count; i++)
                    {
                        if (i % 2 == 0) ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        var entry = officialEntries[i];
                        var label = StripOfficialPrefix(entry.Name);
                        var isActive = string.Equals(_plugin.ActiveAutoRuleLabel, entry.Name, StringComparison.Ordinal);
                        if (DrawAccentCardButton(label, entry.Meta?.ShortTag ?? string.Empty, isActive))
                        {
                            if (_plugin.ApplyPresetShareCodeSmooth(entry.Code, out var msg))
                                _presetFeedback = $"正在应用 {entry.Name}（{msg}）";
                            else
                                _presetFeedback = msg;
                        }
                        if (entry.Meta != null && ImGui.IsItemHovered())
                            ImGui.SetTooltip($"{entry.Name}\n{entry.Meta.Value.Description}\n点击平滑切换此预设");
                    }
                    ImGui.EndTable();
                }
            }

            if (customEntries.Count > 0)
            {
                ImGui.Spacing();
                ImGui.TextColored(MutedCol, "我的自定义预设");
                string? toDelete = null;
                foreach (var (name, code) in customEntries)
                {
                    if (ImGui.SmallButton($"应用##{name}"))
                    {
                        if (_plugin.ApplyPresetShareCodeSmooth(code, out var msg))
                            _presetFeedback = $"正在应用 {name}（{msg}）";
                        else
                            _presetFeedback = msg;
                    }
                    ImGui.SameLine(0, 4f);
                    if (ImGui.SmallButton($"覆盖##{name}"))
                    {
                        config.SavedPresets[name] = config.ExportShareCode();
                        _presetFeedback = $"已用当前画面更新预设：{name}";
                        changed = true;
                    }
                    ImGui.SameLine(0, 4f);
                    if (ImGui.SmallButton($"复制##{name}"))
                    {
                        ImGui.SetClipboardText(code);
                        _presetFeedback = $"已复制 {name} 的分享码";
                    }
                    ImGui.SameLine(0, 4f);
                    if (ImGui.SmallButton($"删##{name}"))
                        toDelete = name;
                    ImGui.SameLine(0, 8f);
                    ImGui.TextUnformatted(name);
                }
                if (toDelete != null)
                {
                    config.SavedPresets.Remove(toDelete);
                    _presetFeedback = $"已删除预设：{toDelete}";
                    changed = true;
                }
            }
            else if (officialEntries.Count == 0)
            {
                ImGui.TextColored(MutedCol, "暂无已保存预设，点击上方「一键载入官方八景套组」即可立刻体验。");
            }

            ImGui.Unindent(6f);
        }

        // Compact GPU timing footer
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(MutedCol,
            $"GPU 耗时：{t.TotalMs:F2} ms  (体素雾 {t.FroxelMs:F2} · 光影 {t.StudioMs:F2} · 景深 {t.DofMs:F2} · SSGI {t.SsgiMs:F2} · SSR {t.SsrMs:F2} · 泛光 {t.BloomMs:F2})");

        prefChanged |= changed;
    }

    private void DrawEnvironmentTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged)
    {
        var changed = false;

        // 1. Global Illumination, Contact Shadows & Object Motion Blur
        if (ImGui.CollapsingHeader("全局光照与接触阴影（SSGI / SSAO）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var ssgiOn = config.SsgiEnabled;
            if (ImGui.Checkbox("启用半分辨率 SSGI 间接光与接触 AO", ref ssgiOn)) { config.SsgiEnabled = ssgiOn; changed = true; }
            HelpMark("实时计算环境反弹光（GI）与缝隙接触遮蔽（AO），基于游戏深度与法线缓冲，不污染 UI。");

            if (config.SsgiEnabled)
            {
                ImGui.Indent(12f);
                var bounce = config.SsgiBounceIntensity;
                if (ImGui.SliderFloat("间接反弹光强度 (GI)", ref bounce, 0f, 3.0f, "%.2f")) { config.SsgiBounceIntensity = bounce; changed = true; }
                var ao = config.SsgiAoIntensity;
                if (ImGui.SliderFloat("接触遮蔽强度 (AO)", ref ao, 0f, 1.5f, "%.2f")) { config.SsgiAoIntensity = ao; changed = true; }
                var rad = config.SsgiRadiusPx;
                if (ImGui.SliderFloat("采样半径", ref rad, 16f, 180f, "%.0f px")) { config.SsgiRadiusPx = rad; changed = true; }
                var maxD = config.SsgiMaxDistance;
                if (ImGui.SliderFloat("最大作用距离", ref maxD, 1.0f, 12.0f, "%.1f m")) { config.SsgiMaxDistance = maxD; changed = true; }
                var thick = config.SsgiThickness;
                if (ImGui.SliderFloat("深度厚度容差", ref thick, 0.25f, 4.0f, "%.2f m")) { config.SsgiThickness = thick; changed = true; }

                var tempOn = config.SsgiTemporalEnabled;
                if (ImGui.Checkbox("时域重投影降噪", ref tempOn)) { config.SsgiTemporalEnabled = tempOn; changed = true; }
                HelpMark("优先结合游戏原生运动矢量平滑帧间噪点，奔跑和挥剑无拖影。");
                if (config.SsgiTemporalEnabled)
                {
                    ImGui.Indent(12f);
                    var tb = config.SsgiTemporalBlend;
                    if (ImGui.SliderFloat("时域平滑强度", ref tb, 0.2f, 0.90f, "%.2f")) { config.SsgiTemporalBlend = tb; changed = true; }
                    ImGui.Unindent(12f);
                }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var csOn = config.ContactShadowEnabled;
            if (ImGui.Checkbox("屏幕空间接触阴影", ref csOn)) { config.ContactShadowEnabled = csOn; changed = true; }
            HelpMark("补足脚底、地砖与建筑细缝处的微阴影，已自动豁免角色面部皮肤避免脏影。");
            if (config.ContactShadowEnabled)
            {
                ImGui.Indent(12f);
                var csi = config.ContactShadowIntensity;
                if (ImGui.SliderFloat("接触阴影强度", ref csi, 0f, 1.0f, "%.2f")) { config.ContactShadowIntensity = csi; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var ombOn = config.ObjectMotionBlurEnabled;
            if (ImGui.Checkbox("逐物体电影运动模糊", ref ombOn)) { config.ObjectMotionBlurEnabled = ombOn; changed = true; }
            HelpMark("精确抵消相机自身旋转速度，仅对奔跑/动作中的角色与物体产生细腻动态模糊。");
            if (config.ObjectMotionBlurEnabled)
            {
                ImGui.Indent(12f);
                var ombStr = config.ObjectMotionBlurStrength;
                if (ImGui.SliderFloat("物体模糊强度", ref ombStr, 0.1f, 1.5f, "%.2f")) { config.ObjectMotionBlurStrength = ombStr; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 2. Volumetric Sun God Rays
        if (ImGui.CollapsingHeader("3D 丁达尔体积光柱"))
        {
            ImGui.Indent(8f);
            var grOn = config.GodRayEnabled;
            if (ImGui.Checkbox("启用深度遮挡 3D 太阳光柱", ref grOn)) { config.GodRayEnabled = grOn; changed = true; }
            HelpMark("自动识别天气与太阳高度：晴天清晰，阴云柔化，雨雪/日落后自动淡出，并贴合实时天空色温。");
            if (config.GodRayEnabled)
            {
                ImGui.TextColored(MutedCol,
                    $"天气：{_plugin.CurrentWeatherName}  ·  透光率：{_plugin.LiveGodRayWeatherFactor * 100f:F0}%  ·  {(hook.Ssgi.HasLightSnapshot ? "直连游戏平行光" : $"太阳可见度 {_plugin.SunVisibility * 100f:F0}%")}");
                ImGui.Indent(12f);
                var gri = config.GodRayIntensity;
                if (ImGui.SliderFloat("光柱强度", ref gri, 0f, 1.5f, "%.2f")) { config.GodRayIntensity = gri; changed = true; }
                var grc = config.GodRayColor;
                if (ImGui.ColorEdit3("光柱色泽", ref grc)) { config.GodRayColor = grc; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 3. 3D Volumetric Fog & Height Atmosphere
        if (ImGui.CollapsingHeader("3D 体积雾与大气层次"))
        {
            ImGui.Indent(8f);
            var froxelOn = config.FroxelFogEnabled;
            if (ImGui.Checkbox("启用 3D Froxel 体积雾（太阳散射 + 摄影灯立体光晕）", ref froxelOn)) { config.FroxelFogEnabled = froxelOn; changed = true; }
            if (config.FroxelFogEnabled)
            {
                ImGui.Indent(12f);
                var fxd = config.FroxelDensity;
                if (ImGui.SliderFloat("体素雾浓度", ref fxd, 0.05f, 1.5f, "%.2f")) { config.FroxelDensity = fxd; changed = true; }
                var fxa = config.FroxelAnisotropy;
                if (ImGui.SliderFloat("太阳前向散射锐度 (Mie)", ref fxa, 0.10f, 0.88f, "%.2f")) { config.FroxelAnisotropy = fxa; changed = true; }
                var fxl = config.FroxelLightScatter;
                if (ImGui.SliderFloat("光源体素散射强度", ref fxl, 0f, 2.0f, "%.2f")) { config.FroxelLightScatter = fxl; changed = true; }
                var fxn = config.FroxelNoiseFlow;
                if (ImGui.SliderFloat("云雾流动扰动", ref fxn, 0f, 1.0f, "%.2f")) { config.FroxelNoiseFlow = fxn; changed = true; }
                ImGui.Unindent(12f);
            }

            var fogOn = config.FogEnabled;
            if (ImGui.Checkbox("启用基础深度高度雾（副本/降档回退）", ref fogOn)) { config.FogEnabled = fogOn; changed = true; }

            if (config.FogEnabled || config.FroxelFogEnabled)
            {
                var fogAdapt = config.FogAutoAdaptEnabled;
                if (ImGui.Checkbox("雾色与浓度随昼夜 / 天气 / 天空色自适应", ref fogAdapt)) { config.FogAutoAdaptEnabled = fogAdapt; changed = true; }
                if (config.FogAutoAdaptEnabled)
                {
                    var atFog = _plugin.CurrentAdaptiveTone;
                    ImGui.TextColored(MutedCol, $"当前自适应：{atFog.MoodLabel}  ·  浓度倍率 {atFog.FogDensityScale * 100f:F0}%");
                }

                ImGui.Spacing();
                if (ImGui.SmallButton("清晨薄雾"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.76f, 0.78f, 0.90f);
                    config.FogDensity = 0.08f;
                    config.FogStartDist = 26f;
                    config.FogMaxOpacity = 0.16f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }
                ImGui.SameLine(0, 6f);
                if (ImGui.SmallButton("黄昏霞光"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.86f, 0.64f, 0.66f);
                    config.FogDensity = 0.08f;
                    config.FogStartDist = 28f;
                    config.FogMaxOpacity = 0.16f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }
                ImGui.SameLine(0, 6f);
                if (ImGui.SmallButton("幽蓝夜雾"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.18f, 0.28f, 0.48f);
                    config.FogDensity = 0.18f;
                    config.FogStartDist = 18f;
                    config.FogMaxOpacity = 0.32f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }

                ImGui.Indent(12f);
                var fd = config.FogDensity;
                if (ImGui.SliderFloat("雾气浓度", ref fd, 0f, 1.0f, "%.2f")) { config.FogDensity = fd; changed = true; }
                var fs = config.FogStartDist;
                if (ImGui.SliderFloat("起雾距离", ref fs, 0f, 50f, "%.1f m")) { config.FogStartDist = fs; changed = true; }
                var fm = config.FogMaxOpacity;
                if (ImGui.SliderFloat("最大不透明度", ref fm, 0f, 0.85f, "%.2f")) { config.FogMaxOpacity = fm; changed = true; }
                var fh = config.FogHeightFalloff;
                if (ImGui.SliderFloat("高度衰减", ref fh, 0f, 1.0f, "%.2f")) { config.FogHeightFalloff = fh; changed = true; }
                var fc = config.FogColor;
                if (ImGui.ColorEdit3("基础雾色", ref fc)) { config.FogColor = fc; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 4. Material-Aware SSR & Rain Ecosystem
        if (ImGui.CollapsingHeader("材质反射与雨天生态（SSR / 涟漪 / 镜头雨滴）"))
        {
            ImGui.Indent(8f);
            ImGui.TextColored(MutedCol,
                $"天气：{_plugin.CurrentWeatherName}  ·  SMSM 模拟降雨 {_plugin.LiveRainPrecipitation * 100f:F0}%  ·  地面湿润 {_plugin.LiveRainWetness * 100f:F0}%");

            var ssrOn = config.SsrEnabled;
            if (ImGui.Checkbox("启用屏幕空间反射 (Compute SSR)", ref ssrOn)) { config.SsrEnabled = ssrOn; changed = true; }
            if (config.SsrEnabled)
            {
                ImGui.Indent(12f);
                var matAware = config.SsrMaterialAware;
                if (ImGui.Checkbox("材质感知反射（晴天金属/大理石反光，雨天跳过草地/皮肤）", ref matAware)) { config.SsrMaterialAware = matAware; changed = true; }
                if (config.SsrMaterialAware)
                {
                    var dryStr = config.SsrDryStrength;
                    if (ImGui.SliderFloat("晴天光滑材质反射", ref dryStr, 0f, 1.5f, "%.2f")) { config.SsrDryStrength = dryStr; changed = true; }
                }
                var ssrTemp = config.SsrTemporalEnabled;
                if (ImGui.Checkbox("时域 SSR 降噪", ref ssrTemp)) { config.SsrTemporalEnabled = ssrTemp; changed = true; }
                if (config.SsrTemporalEnabled)
                {
                    var ssrTb = config.SsrTemporalBlend;
                    if (ImGui.SliderFloat("时域平滑度", ref ssrTb, 0.2f, 0.90f, "%.2f")) { config.SsrTemporalBlend = ssrTb; changed = true; }
                }
                var autoRain = config.SsrAutoRainWetness;
                if (ImGui.Checkbox("雨天自动湿润地面（雨停缓干）", ref autoRain)) { config.SsrAutoRainWetness = autoRain; changed = true; }
                var groundOnly = config.SsrGroundOnly;
                if (ImGui.Checkbox("仅作用于地面与建筑平面", ref groundOnly)) { config.SsrGroundOnly = groundOnly; changed = true; }

                var str = config.SsrStrength;
                if (ImGui.SliderFloat("反射亮度强度", ref str, 0f, 1.5f, "%.2f")) { config.SsrStrength = str; changed = true; }
                var manualWet = config.SsrManualWetness;
                if (ImGui.SliderFloat("手动湿润预览", ref manualWet, 0f, 1.0f, "%.2f")) { config.SsrManualWetness = manualWet; changed = true; }
                var maxD = config.SsrMaxDistance;
                if (ImGui.SliderFloat("反射追踪距离", ref maxD, 6f, 35f, "%.1f m")) { config.SsrMaxDistance = maxD; changed = true; }
                var thick = config.SsrThickness;
                if (ImGui.SliderFloat("命中厚度", ref thick, 0.25f, 2.0f, "%.2f m")) { config.SsrThickness = thick; changed = true; }
                var fp = config.SsrFresnelPower;
                if (ImGui.SliderFloat("菲涅尔掠角锐度", ref fp, 1.5f, 5.5f, "%.1f")) { config.SsrFresnelPower = fp; changed = true; }

                ImGui.Spacing();
                var ripOn = config.RainRipplesEnabled;
                if (ImGui.Checkbox("动态雨滴水洼涟漪（屋檐内自动停止）", ref ripOn)) { config.RainRipplesEnabled = ripOn; changed = true; }
                if (config.RainRipplesEnabled)
                {
                    var ripStr = config.RainRippleStrength;
                    if (ImGui.SliderFloat("涟漪强度", ref ripStr, 0.1f, 1.5f, "%.2f")) { config.RainRippleStrength = ripStr; changed = true; }
                }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var lensOn = config.LensRaindropsEnabled;
            if (ImGui.Checkbox("屋檐感知镜头滑落雨滴", ref lensOn)) { config.LensRaindropsEnabled = lensOn; changed = true; }
            HelpMark("直连游戏 3D 顶视屋顶图，走进室内或屋檐下时雨滴自动淡出停止。");
            if (config.LensRaindropsEnabled)
            {
                ImGui.Indent(12f);
                var lensStr = config.LensRaindropStrength;
                if (ImGui.SliderFloat("雨滴折射强度", ref lensStr, 0.1f, 1.5f, "%.2f")) { config.LensRaindropStrength = lensStr; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Unindent(8f);
        }

        // 5. Physical Thin Snow
        if (ImGui.CollapsingHeader("物理薄雪积雪（露天环境自动覆雪）"))
        {
            ImGui.Indent(8f);
            ImGui.TextColored(MutedCol,
                $"天气：{_plugin.CurrentWeatherName}  ·  实时积雪 {_plugin.LiveSnowCoverage * 100f:F0}%");

            var autoSnow = config.AutoSnowAccumulationEnabled;
            if (ImGui.Checkbox("下雪 / 暴雪天气自动平滑积雪（停雪自动融化）", ref autoSnow)) { config.AutoSnowAccumulationEnabled = autoSnow; changed = true; }
            HelpMark("仅在露天环境平面薄覆，硬件级排除人物/NPC、河面水面与房檐室内；晴天零深度拷贝、零额外显存。");

            ImGui.Indent(12f);
            var snowStr = config.SnowAccumulationStrength;
            if (ImGui.SliderFloat("薄雪覆盖强度", ref snowStr, 0f, 1.5f, "%.2f")) { config.SnowAccumulationStrength = snowStr; changed = true; }
            var sparkle = config.SnowSparkleIntensity;
            if (ImGui.SliderFloat("近景冰晶微闪", ref sparkle, 0f, 1.0f, "%.2f")) { config.SnowSparkleIntensity = sparkle; changed = true; }
            var manualSnow = config.ManualSnowCoverage;
            if (ImGui.SliderFloat("手动积雪预览（晴天 / GPose 可测）", ref manualSnow, 0f, 1.0f, "%.2f")) { config.ManualSnowCoverage = manualSnow; changed = true; }
            ImGui.Unindent(12f);
            ImGui.Unindent(8f);
        }

        visualChanged |= changed;
    }

    private void DrawPortraitStudioTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;

        // 1. Skin SSSS & 3D Local Exposure Mask
        if (ImGui.CollapsingHeader("人像皮肤质感与逆光蒙版", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var ssssOn = config.SsssEnabled;
            if (ImGui.Checkbox("皮肤次表面散射 (SSSS)", ref ssssOn)) { config.SsssEnabled = ssssOn; changed = true; }
            HelpMark("基于游戏材质分类表精准作用于皮肤，不模糊发丝、睫毛与饰品，自动保护眼周明暗。");
            if (config.SsssEnabled)
            {
                ImGui.Indent(12f);
                var ssssInt = config.SsssIntensity;
                if (ImGui.SliderFloat("皮肤通透强度", ref ssssInt, 0f, 1.5f, "%.2f")) { config.SsssIntensity = ssssInt; changed = true; }
                var ssssRad = config.SsssRadius;
                if (ImGui.SliderFloat("柔光散射半径", ref ssssRad, 0.5f, 2.5f, "%.2fx")) { config.SsssRadius = ssssRad; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var maskOn = config.LocalMaskEnabled;
            if (ImGui.Checkbox("3D 主体 / 背景 / 天空独立曝光蒙版", ref maskOn)) { config.LocalMaskEnabled = maskOn; changed = true; }
            HelpMark("逆光人像神器：以角色 3D 位置为球心，分别提亮人物、压暗杂乱背景与过曝天空。");
            if (config.LocalMaskEnabled)
            {
                ImGui.Indent(12f);
                var prevMask = _plugin.LocalMaskPreview;
                if (ImGui.Checkbox("叠加范围预览（绿=主体 / 蓝=背景 / 金=天空）", ref prevMask))
                {
                    _plugin.LocalMaskPreview = prevMask;
                    prefChanged = true;
                }
                ImGui.SameLine(0, 8f);
                if (ImGui.SmallButton("一键逆光人像"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.LocalMaskRadius = 2.6f;
                    config.LocalMaskFeather = 1.2f;
                    config.LocalSubjectExposure = 0.35f;
                    config.LocalBackgroundExposure = -0.30f;
                    config.LocalSkyExposure = -0.45f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }
                ImGui.TextColored(MutedCol, $"球心锚点：{_plugin.StudioAnchorName}");
                var mr = config.LocalMaskRadius;
                if (ImGui.SliderFloat("主体球体半径", ref mr, 0.8f, 10f, "%.1f m")) { config.LocalMaskRadius = mr; changed = true; }
                var mf = config.LocalMaskFeather;
                if (ImGui.SliderFloat("边缘羽化过渡", ref mf, 0.2f, 5f, "%.1f m")) { config.LocalMaskFeather = mf; changed = true; }
                var se = config.LocalSubjectExposure;
                if (ImGui.SliderFloat("主体曝光", ref se, -1.5f, 1.5f, "%+.2f EV")) { config.LocalSubjectExposure = se; changed = true; }
                var be = config.LocalBackgroundExposure;
                if (ImGui.SliderFloat("背景曝光", ref be, -1.5f, 1.5f, "%+.2f EV")) { config.LocalBackgroundExposure = be; changed = true; }
                var ske = config.LocalSkyExposure;
                if (ImGui.SliderFloat("天空曝光", ref ske, -1.5f, 1.5f, "%+.2f EV")) { config.LocalSkyExposure = ske; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 2. 3D Virtual Studio Lighting
        if (ImGui.CollapsingHeader("3D 虚拟摄影棚布光（拯救死亡顶光）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var onlyGpose = config.StudioOnlyInGPose;
            if (ImGui.Checkbox("补光灯仅在 GPose 中生效", ref onlyGpose)) { config.StudioOnlyInGPose = onlyGpose; prefChanged = true; }

            var anchorIdx = Math.Clamp(config.StudioAnchorMode, 0, StudioAnchorLabels.Length - 1);
            if (ImGui.Combo("灯光绑定基准", ref anchorIdx, StudioAnchorLabels, StudioAnchorLabels.Length))
            {
                config.StudioAnchorMode = anchorIdx;
                prefChanged = true;
            }
            if (config.StudioAnchorMode != 0)
                ImGui.TextColored(MutedCol, $"当前锚点：{_plugin.StudioAnchorName}");

            ImGui.Spacing();
            var fillOn = config.StudioFillEnabled;
            if (ImGui.Checkbox("正面柔光反光板", ref fillOn)) { config.StudioFillEnabled = fillOn; changed = true; }
            if (config.StudioFillEnabled)
            {
                ImGui.Indent(12f);
                var fi = config.StudioFillIntensity;
                if (ImGui.SliderFloat("补光强度", ref fi, 0f, 2.0f, "%.2f")) { config.StudioFillIntensity = fi; changed = true; }
                var fc = config.StudioFillColor;
                if (ImGui.ColorEdit3("补光色温", ref fc)) { config.StudioFillColor = fc; changed = true; }
                var fd = config.StudioFillMaxDist;
                var fdLabel = config.StudioAnchorMode == 0 ? "作用距离" : "锚点半径";
                if (ImGui.SliderFloat(fdLabel, ref fd, 1.5f, 20f, "%.1f m")) { config.StudioFillMaxDist = fd; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var rimOn = config.StudioRimEnabled;
            if (ImGui.Checkbox("3D 电影轮廓光 (Rim Light)", ref rimOn)) { config.StudioRimEnabled = rimOn; changed = true; }
            if (config.StudioRimEnabled)
            {
                ImGui.Indent(12f);
                var rimMode = Math.Clamp(config.StudioRimDirMode, 0, StudioRimDirLabels.Length - 1);
                if (ImGui.Combo("轮廓光追踪", ref rimMode, StudioRimDirLabels, StudioRimDirLabels.Length))
                {
                    config.StudioRimDirMode = rimMode;
                    prefChanged = true;
                }
                var ri = config.StudioRimIntensity;
                if (ImGui.SliderFloat("轮廓光强度", ref ri, 0f, 3.0f, "%.2f")) { config.StudioRimIntensity = ri; changed = true; }
                var rp = config.StudioRimPower;
                if (ImGui.SliderFloat("边缘锐度", ref rp, 1.2f, 6.0f, "%.2f")) { config.StudioRimPower = rp; changed = true; }
                var ra = config.StudioRimAzimuthDeg;
                var raLabel = config.StudioRimDirMode == 2 ? "太阳/月光偏移角" : "方向角";
                if (ImGui.SliderFloat(raLabel, ref ra, -180f, 180f, "%.0f°")) { config.StudioRimAzimuthDeg = ra; changed = true; }
                var rc = config.StudioRimColor;
                if (ImGui.ColorEdit3("轮廓光颜色", ref rc)) { config.StudioRimColor = rc; changed = true; }
                var rd = config.StudioRimMaxDist;
                var rdLabel = config.StudioAnchorMode == 0 ? "作用距离##Rim" : "锚点半径##Rim";
                if (ImGui.SliderFloat(rdLabel, ref rd, 1.5f, 20f, "%.1f m")) { config.StudioRimMaxDist = rd; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            var rigOn = config.StudioRigEnabled;
            if (ImGui.Checkbox("3 盏独立 3D 摄影棚灯（突破游戏 3 灯上限）", ref rigOn)) { config.StudioRigEnabled = rigOn; changed = true; }
            if (config.StudioRigEnabled)
            {
                ImGui.Indent(12f);
                var gizmo = config.ShowLightGizmo;
                if (ImGui.Checkbox("画面显示可拖拽 3D 控制点 (L1 / L2 / L3)", ref gizmo)) { config.ShowLightGizmo = gizmo; prefChanged = true; }
                ImGui.TextColored(MutedCol, $"围绕目标：{_plugin.StudioAnchorName}");

                changed |= DrawRigLightRow("L1 主灯", config, 0);
                changed |= DrawRigLightRow("L2 辅灯", config, 1);
                changed |= DrawRigLightRow("L3 背灯", config, 2);
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 3. Physical Cinema DoF
        if (ImGui.CollapsingHeader("电影物理景深（64-tap 光学散景）"))
        {
            ImGui.Indent(8f);
            var dofOn = config.ComputeDofEnabled;
            if (ImGui.Checkbox("启用 SMSM 物理景深", ref dofOn)) { config.ComputeDofEnabled = dofOn; changed = true; }
            HelpMark("建议在 GPose 中关闭游戏自带景深，以获得干净的六边形/泡泡散景与口径蚀效果。");

            ImGui.BeginDisabled(!config.ComputeDofEnabled);
            ImGui.Indent(12f);

            var dofOnlyGpose = config.ComputeDofOnlyInGPose;
            if (ImGui.Checkbox("仅在 GPose 摄影模式下生效", ref dofOnlyGpose)) { config.ComputeDofOnlyInGPose = dofOnlyGpose; prefChanged = true; }

            var trackTarget = config.ComputeDofTrackTarget;
            if (ImGui.Checkbox("人物/目标实时锁焦（转镜头不脱焦）", ref trackTarget))
            {
                config.ComputeDofTrackTarget = trackTarget;
                prefChanged = true;
            }
            if (config.ComputeDofTrackTarget)
            {
                var distStr = _plugin.TrackedTargetDistance.HasValue ? $"{_plugin.TrackedTargetDistance.Value:F2} m" : "计算中";
                ImGui.TextColored(MutedCol, $"锁定目标：{_plugin.TrackedTargetName}（{distStr}）");
            }
            else
            {
                var autoFocus = config.ComputeDofAutoFocus;
                if (ImGui.Checkbox("自动对焦", ref autoFocus)) { config.ComputeDofAutoFocus = autoFocus; changed = true; }
                ImGui.SameLine(0, 8f);
                if (ImGui.Button(_plugin.IsPickingFocusPoint ? "点击画面中..." : "点击画面选焦点"))
                    _plugin.IsPickingFocusPoint = !_plugin.IsPickingFocusPoint;
                ImGui.SameLine(0, 6f);
                if (ImGui.SmallButton("回中心"))
                {
                    if (config.ComputeDofFocusX != 0.5f || config.ComputeDofFocusY != 0.5f)
                    {
                        config.ComputeDofFocusX = 0.5f;
                        config.ComputeDofFocusY = 0.5f;
                        changed = true;
                    }
                }
                if (!config.ComputeDofAutoFocus)
                {
                    var focusDist = config.ComputeDofFocusDistance;
                    if (ImGui.SliderFloat("手动对焦距离", ref focusDist, 0.5f, 40f, "%.2f m")) { config.ComputeDofFocusDistance = focusDist; changed = true; }
                }
            }

            ImGui.Spacing();
            if (ImGui.SmallButton("自然日常 f/2.0"))
            {
                var before = config.CloneVisualSnapshot();
                config.BokehBlades = 0; config.ComputeDofApertureScale = 16f; config.ComputeDofMaxRadiusPx = 15f;
                config.BokehHighlightBoost = 10f; config.BokehCatsEye = 0.25f; config.BokehRimBubble = 0.10f; config.BokehChromaticAberration = 0.08f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("六边形电影镜"))
            {
                var before = config.CloneVisualSnapshot();
                config.BokehBlades = 6; config.BokehRotationDeg = 15f; config.ComputeDofApertureScale = 28f; config.ComputeDofMaxRadiusPx = 24f;
                config.BokehHighlightBoost = 16f; config.BokehCatsEye = 0.50f; config.BokehRimBubble = 0.30f; config.BokehChromaticAberration = 0.20f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("复古泡泡散景"))
            {
                var before = config.CloneVisualSnapshot();
                config.BokehBlades = 0; config.BokehRotationDeg = 0f; config.ComputeDofApertureScale = 30f; config.ComputeDofMaxRadiusPx = 26f;
                config.BokehHighlightBoost = 18f; config.BokehCatsEye = 0.45f; config.BokehRimBubble = 0.85f; config.BokehChromaticAberration = 0.25f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }

            var aperture = config.ComputeDofApertureScale;
            if (ImGui.SliderFloat("虚化强度（光圈）", ref aperture, 4f, 65f, "%.1f")) { config.ComputeDofApertureScale = aperture; changed = true; }
            var maxRad = config.ComputeDofMaxRadiusPx;
            if (ImGui.SliderFloat("最大散景半径", ref maxRad, 8f, 42f, "%.0f px")) { config.ComputeDofMaxRadiusPx = maxRad; changed = true; }

            var bladeIdx = Array.IndexOf(BladeValues, config.BokehBlades);
            if (bladeIdx < 0) bladeIdx = 0;
            if (ImGui.Combo("光圈形状", ref bladeIdx, BladeLabels, BladeLabels.Length)) { config.BokehBlades = BladeValues[bladeIdx]; changed = true; }

            var rot = config.BokehRotationDeg;
            if (ImGui.SliderFloat("光圈旋转角", ref rot, 0f, 90f, "%.0f°")) { config.BokehRotationDeg = rot; changed = true; }
            var boost = config.BokehHighlightBoost;
            if (ImGui.SliderFloat("高光光斑亮度", ref boost, 0f, 30f, "%.1f")) { config.BokehHighlightBoost = boost; changed = true; }
            var catsEye = config.BokehCatsEye;
            if (ImGui.SliderFloat("边缘猫眼口径蚀", ref catsEye, 0f, 1f, "%.2f")) { config.BokehCatsEye = catsEye; changed = true; }
            var rim = config.BokehRimBubble;
            if (ImGui.SliderFloat("泡泡散景亮边", ref rim, 0f, 1f, "%.2f")) { config.BokehRimBubble = rim; changed = true; }
            var ca = config.BokehChromaticAberration;
            if (ImGui.SliderFloat("焦外光学色散", ref ca, 0f, 1f, "%.2f")) { config.BokehChromaticAberration = ca; changed = true; }

            ImGui.Unindent(12f);
            ImGui.EndDisabled();
            ImGui.Unindent(8f);
        }

        visualChanged |= changed;
    }

    private void DrawBloomFilmTab(Configuration config, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;

        // 1. Core native enhancements
        if (ImGui.CollapsingHeader("基础画质增强", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var toneIdx = (int)config.TonePreset;
            if (ImGui.Combo("色调映射", ref toneIdx, ToneLabels, ToneLabels.Length)) { config.TonePreset = (TonePreset)toneIdx; changed = true; }
            var sharpenIdx = (int)config.SharpenLevel;
            if (ImGui.Combo("自适应锐化", ref sharpenIdx, SharpenLabels, SharpenLabels.Length)) { config.SharpenLevel = (SharpenLevel)sharpenIdx; changed = true; }
            var bokehIdx = (int)config.BokehLevel;
            if (ImGui.Combo("原版 GPose 散景增强", ref bokehIdx, BokehLabels, BokehLabels.Length)) { config.BokehLevel = (BokehLevel)bokehIdx; changed = true; }

            var dither = config.DitherEnabled;
            if (ImGui.Checkbox("去色带抖动", ref dither)) { config.DitherEnabled = dither; changed = true; }
            ImGui.SameLine(0, 14f);
            var radial = config.RadialSmsmEnabled;
            if (ImGui.Checkbox("太阳光束增强", ref radial)) { config.RadialSmsmEnabled = radial; changed = true; }
            ImGui.SameLine(0, 14f);
            var ns = config.NormalShadowEnabled;
            if (ImGui.Checkbox("法线细节阴影", ref ns)) { config.NormalShadowEnabled = ns; changed = true; }
            ImGui.Unindent(8f);
        }

        // 2. Physical Bloom & Optical Halation
        if (ImGui.CollapsingHeader("电影 Bloom 与光学晕影", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var bloomOn = config.BloomEnabled;
            if (ImGui.Checkbox("启用物理电影 Bloom（UI 零溢出）", ref bloomOn)) { config.BloomEnabled = bloomOn; changed = true; }

            if (ImGui.SmallButton("日常通透"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.24f; config.BloomThreshold = 1.32f;
                config.BloomRadius = 1.65f; config.AnamorphicStrength = 0.0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("梦幻柔焦"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.58f; config.BloomThreshold = 0.98f;
                config.BloomRadius = 2.25f; config.AnamorphicStrength = 0.0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("宽银幕拉丝"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.34f; config.BloomThreshold = 1.15f;
                config.BloomRadius = 1.90f; config.AnamorphicStrength = 0.50f;
                config.AnamorphicTint = new Vector3(0.58f, 0.82f, 1.0f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("关闭##BloomOff"))
            {
                if (config.BloomEnabled) { config.BloomEnabled = false; changed = true; }
            }

            if (config.BloomEnabled)
            {
                ImGui.Indent(12f);
                var bi = config.BloomIntensity;
                if (ImGui.SliderFloat("柔光强度", ref bi, 0f, 2.0f, "%.2f")) { config.BloomIntensity = bi; changed = true; }
                var bt = config.BloomThreshold;
                if (ImGui.SliderFloat("高光提取阈值", ref bt, 0.3f, 3.0f, "%.2f")) { config.BloomThreshold = bt; changed = true; }
                var br = config.BloomRadius;
                if (ImGui.SliderFloat("扩散半径", ref br, 0.6f, 3.5f, "%.2fx")) { config.BloomRadius = br; changed = true; }
                var ana = config.AnamorphicStrength;
                if (ImGui.SliderFloat("宽银幕横向拉丝", ref ana, 0f, 2.0f, "%.2f")) { config.AnamorphicStrength = ana; changed = true; }
                if (config.AnamorphicStrength > 0.005f)
                {
                    var at = config.AnamorphicTint;
                    if (ImGui.ColorEdit3("拉丝色泽", ref at)) { config.AnamorphicTint = at; changed = true; }
                }
                var hal = config.HalationStrength;
                if (ImGui.SliderFloat("35mm 胶片红晕", ref hal, 0f, 1.5f, "%.2f")) { config.HalationStrength = hal; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 3. Adaptive Mood & Film Grading
        if (ImGui.CollapsingHeader("氛围色调与电影调色", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            var adaptTone = config.AdaptiveToneEnabled;
            if (ImGui.Checkbox("昼夜与天气自适应氛围调色", ref adaptTone)) { config.AdaptiveToneEnabled = adaptTone; changed = true; }
            HelpMark("随艾欧泽亚昼夜与晴/阴/雨/雪连续平滑微调色温与反差，不改写下方手动滑块，零额外 GPU 开销。");
            if (config.AdaptiveToneEnabled)
            {
                ImGui.Indent(12f);
                var at = _plugin.CurrentAdaptiveTone;
                ImGui.TextColored(MutedCol, $"当前氛围：{at.MoodLabel}（色温 {at.TempOffset:+0.00;-0.00;0.00} · 饱和 {at.SatOffset:+0.00;-0.00;0.00} · 对比 {at.ContrastOffset:+0.00;-0.00;0.00}）");
                if (config.EnableEnvAutoPresets)
                    ImGui.TextColored(WarnCol, "提示：同时开启自动切预设时，可将融合强度调低避免叠加过重");
                var adaptStr = config.AdaptiveToneStrength;
                if (ImGui.SliderFloat("氛围融合强度", ref adaptStr, 0f, 1.5f, "%.2f")) { config.AdaptiveToneStrength = adaptStr; changed = true; }
                ImGui.Unindent(12f);
            }

            ImGui.Spacing();
            ImGui.TextColored(MutedCol, "一键调色风格");
            if (ImGui.SmallButton("原味重置"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = 0f; config.ColorTint = 0f; config.Saturation = 1f;
                config.Contrast = 1f; config.Vignette = 0f; config.FilmGrain = 0f; config.SplitStrength = 0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("日系清新"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = -0.10f; config.ColorTint = -0.04f; config.Saturation = 1.08f;
                config.Contrast = 1.03f; config.Vignette = 0.08f; config.FilmGrain = 0.0f;
                config.SplitStrength = 0.22f;
                config.ShadowTint = new Vector3(0.84f, 0.94f, 1.0f);
                config.HighlightTint = new Vector3(1.0f, 0.98f, 0.94f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("暖金黄昏"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = 0.24f; config.ColorTint = 0.04f; config.Saturation = 1.06f;
                config.Contrast = 1.06f; config.Vignette = 0.22f; config.FilmGrain = 0.012f;
                config.SplitStrength = 0.35f;
                config.ShadowTint = new Vector3(0.76f, 0.80f, 0.96f);
                config.HighlightTint = new Vector3(1.0f, 0.88f, 0.72f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("青橙电影"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = 0.06f; config.ColorTint = -0.02f; config.Saturation = 1.05f;
                config.Contrast = 1.09f; config.Vignette = 0.28f; config.FilmGrain = 0.015f;
                config.SplitStrength = 0.48f;
                config.ShadowTint = new Vector3(0.68f, 0.90f, 1.0f);
                config.HighlightTint = new Vector3(1.0f, 0.84f, 0.66f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }

            if (ImGui.SmallButton("富士胶片"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = -0.04f; config.ColorTint = -0.10f; config.Saturation = 0.94f;
                config.Contrast = 1.06f; config.Vignette = 0.18f; config.FilmGrain = 0.024f;
                config.SplitStrength = 0.28f;
                config.ShadowTint = new Vector3(0.78f, 0.92f, 0.88f);
                config.HighlightTint = new Vector3(1.0f, 0.96f, 0.86f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("暗夜哥特"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = -0.22f; config.ColorTint = 0.04f; config.Saturation = 0.90f;
                config.Contrast = 1.13f; config.Vignette = 0.38f; config.FilmGrain = 0.018f;
                config.SplitStrength = 0.42f;
                config.ShadowTint = new Vector3(0.68f, 0.76f, 0.98f);
                config.HighlightTint = new Vector3(0.94f, 0.94f, 1.0f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine(0, 6f);
            if (ImGui.SmallButton("樱花粉暖"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = 0.12f; config.ColorTint = 0.14f; config.Saturation = 1.07f;
                config.Contrast = 1.02f; config.Vignette = 0.12f; config.FilmGrain = 0.0f;
                config.SplitStrength = 0.32f;
                config.ShadowTint = new Vector3(0.88f, 0.84f, 0.98f);
                config.HighlightTint = new Vector3(1.0f, 0.88f, 0.92f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }

            ImGui.Spacing();
            var temp = config.ColorTemp;
            if (ImGui.SliderFloat("色温（冷 ←→ 暖）", ref temp, -1f, 1f, "%.2f")) { config.ColorTemp = temp; changed = true; }
            var tint = config.ColorTint;
            if (ImGui.SliderFloat("色调（绿 ←→ 品红）", ref tint, -1f, 1f, "%.2f")) { config.ColorTint = tint; changed = true; }
            var sat = config.Saturation;
            if (ImGui.SliderFloat("饱和度", ref sat, 0.5f, 1.5f, "%.2f")) { config.Saturation = sat; changed = true; }
            var con = config.Contrast;
            if (ImGui.SliderFloat("对比度", ref con, 0.75f, 1.35f, "%.2f")) { config.Contrast = con; changed = true; }
            var vig = config.Vignette;
            if (ImGui.SliderFloat("镜头暗角", ref vig, 0f, 1.0f, "%.2f")) { config.Vignette = vig; changed = true; }
            var grain = config.FilmGrain;
            if (ImGui.SliderFloat("35mm 胶片颗粒", ref grain, 0f, 0.10f, "%.3f")) { config.FilmGrain = grain; changed = true; }

            var split = config.SplitStrength;
            if (ImGui.SliderFloat("高光/阴影分离色调", ref split, 0f, 1.0f, "%.2f")) { config.SplitStrength = split; changed = true; }
            if (config.SplitStrength > 0.001f)
            {
                ImGui.Indent(12f);
                var st = config.ShadowTint;
                if (ImGui.ColorEdit3("阴影染色", ref st)) { config.ShadowTint = st; changed = true; }
                var ht = config.HighlightTint;
                if (ImGui.ColorEdit3("高光染色", ref ht)) { config.HighlightTint = ht; changed = true; }
                ImGui.Unindent(12f);
            }
            ImGui.Unindent(8f);
        }

        // 4. 3D .cube LUT
        if (ImGui.CollapsingHeader("3D .cube LUT 电影滤镜"))
        {
            ImGui.Indent(8f);
            var ssgi = _plugin.ShaderHook.Ssgi;
            ImGui.TextColored(MutedCol, $"当前 LUT：{ssgi.LoadedLutName}");

            var lutOn = config.LutEnabled;
            if (ImGui.Checkbox("启用 3D LUT（UI 前调色，不染界面）", ref lutOn)) { config.LutEnabled = lutOn; changed = true; }

            var builtInIdx = Math.Clamp(config.BuiltInLutIndex, 0, CubeLutLoader.BuiltInLutNames.Length - 1);
            if (ImGui.Combo("内置电影 LUT", ref builtInIdx, CubeLutLoader.BuiltInLutNames, CubeLutLoader.BuiltInLutNames.Length))
            {
                config.BuiltInLutIndex = builtInIdx;
                if (builtInIdx >= 1)
                {
                    if (ssgi.LoadBuiltInLut(builtInIdx, out var msg))
                    {
                        config.LutEnabled = true;
                        _lutFeedback = msg;
                    }
                }
                changed = true;
            }

            if (config.BuiltInLutIndex == 0)
            {
                if (string.IsNullOrEmpty(_lutPathInput) && !string.IsNullOrEmpty(config.LutFilePath))
                    _lutPathInput = config.LutFilePath;

                ImGui.SetNextItemWidth(300f);
                ImGui.InputTextWithHint("##CubeLutPath", "输入或粘贴 .cube 文件完整路径", ref _lutPathInput, 512);
                ImGui.SameLine(0, 6f);
                if (ImGui.Button("加载 LUT"))
                {
                    var newPath = _lutPathInput.Trim().Trim('"');
                    var wasEnabled = config.LutEnabled;
                    if (ssgi.LoadCubeLutFromFile(newPath, out var msg))
                    {
                        config.LutFilePath = newPath;
                        config.LutEnabled = true;
                        prefChanged = true;
                        if (!wasEnabled)
                            changed = true;
                    }
                    _lutFeedback = msg;
                }
                ImGui.SameLine(0, 6f);
                if (ImGui.Button("卸载"))
                {
                    var wasEnabled = config.LutEnabled;
                    var hadPath = !string.IsNullOrEmpty(config.LutFilePath);
                    ssgi.ClearCubeLut();
                    config.LutEnabled = false;
                    config.LutFilePath = string.Empty;
                    _lutPathInput = string.Empty;
                    _lutFeedback = "已卸载 LUT";
                    if (wasEnabled)
                        changed = true;
                    else if (hadPath)
                        prefChanged = true;
                }
            }

            if (!string.IsNullOrEmpty(_lutFeedback))
                ImGui.TextColored(AccentCol, _lutFeedback);

            var lutInt = config.LutIntensity;
            if (ImGui.SliderFloat("LUT 混合强度", ref lutInt, 0f, 1f, "%.2f")) { config.LutIntensity = lutInt; changed = true; }
            ImGui.Unindent(8f);
        }

        visualChanged |= changed;
    }

    // Keep unapproved controls in Diagnostics until release. Probes stay here permanently.
    private void DrawWindRainDevelopment(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;
        var title = _plugin.RainProbe.Recording || hook.RainDraws.Active != null ? "风雨实验室 · 采集中###WindRainLab" : "风雨实验室###WindRainLab";
        if (ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            ImGui.TextColored(MutedCol, $"天气：{_plugin.CurrentWeatherName}  ·  SMSM 模拟降雨 {_plugin.LiveRainPrecipitation:P0}  ·  地面湿润 {_plugin.LiveRainWetness:P0}");
            var trial = hook.Ssgi.Trial;
            if (ImGui.TreeNode(trial == null ? "R2.2 风雨分层 · 原雨与材质对照###RainTrial" : "R2.2 风雨分层 · 试验中###RainTrial"))
            {
                ImGui.TextWrapped("A–C 各 15 秒，D 立体雨（含露天溅水）30 秒，E 暗廊全效（立体雨 + 檐滴 + 薄雾）45 秒。冷启动首帧自动防叠雨，原生景深 PS1 同步防残影。");
                var timing = hook.Ssgi.LastTiming;
                ImGui.TextColored(MutedCol, $"GPU 耗时：StudioFX {timing.StudioMs:F2} ms  ·  SSR {timing.SsrMs:F2} ms  ·  管线总计 {timing.TotalMs:F2} ms  ·  屋顶配对：{hook.Ssgi.EavePairInfo}");

                var quickSsr = config.SsrEnabled;
                if (ImGui.Checkbox("同机位启用 SSR 反射对照###TrialQuickSsr", ref quickSsr))
                {
                    config.SsrEnabled = quickSsr;
                    changed = true;
                }
                if (config.SsrEnabled && config.SsrMaterialAware)
                {
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth(115f);
                    var quickDry = config.SsrDryStrength;
                    if (ImGui.SliderFloat("干材质反射###TrialQuickDry", ref quickDry, 0f, 1.5f, "%.2f"))
                    {
                        config.SsrDryStrength = quickDry;
                        changed = true;
                    }
                }
                if (config.SsrManualWetness > 0.001f)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("手动湿润归零###TrialZeroWet"))
                    {
                        config.SsrManualWetness = 0f;
                        changed = true;
                    }
                }

                if (_plugin.RainTrialBlock is { } reason) ImGui.TextUnformatted(reason);
                else
                {
                    if (ImGui.Button("A 原生雨丝")) _plugin.StartRainTrial(RainTrialMode.Native);
                    ImGui.SameLine();
                    if (ImGui.Button("B 隐藏原雨")) _plugin.StartRainTrial(RainTrialMode.Hidden);
                    ImGui.SameLine();
                    if (ImGui.Button("C 自绘近景")) _plugin.StartRainTrial(RainTrialMode.Custom);
                    if (ImGui.Button("D 立体雨 · 微风")) _plugin.StartRainTrial(RainTrialMode.Layered);
                    ImGui.SameLine();
                    if (ImGui.Button("E 暗廊全效（立体雨+檐滴）")) _plugin.StartRainTrial(RainTrialMode.Complete);
                }
                if (trial != null)
                {
                    ImGui.TextUnformatted($"{trial.Label} · 剩余 {Math.Max(0, trial.Deadline - Environment.TickCount64) / 1000f:F1}s   {trial.Counts}");
                    if (ImGui.Button("立即恢复原设置")) hook.Ssgi.SetTrial(null);
                }
                if (hook.Ssgi.PreviousTrial is { } previous)
                    ImGui.TextUnformatted($"上次 {previous.Label} · {previous.Counts}");
                ImGui.TreePop();
            }
            var draws = hook.RainDraws;
            if (ImGui.TreeNode(draws.Active != null ? "R0 原生雨丝 · 采集中###RainR0" : "R0 原生雨丝识别###RainR0"))
            {
                ImGui.TextWrapped("只读记录天气绘制，不隐藏原雨。关闭面板后继续，5 分钟自动导出，可提前结束。");
                ImGui.TextUnformatted($"天气着色器 PS {hook.RainPsCount} / VS {hook.RainVsCount}  ·  {draws.Status}");
                if (draws.Active is { } run)
                {
                    ImGui.TextUnformatted($"{run.Second} / {RainDrawProbe.Duration} 秒   绘制 {run.Calls}   雨丝候选 {run.Candidates}   异常 {run.Errors}   绑定不符 {run.Mismatches}");
                    if (ImGui.Button("停止并导出 R0")) draws.Stop();
                }
                else if (draws.Failed)
                {
                    if (ImGui.Button("重试导出 R0")) draws.Retry();
                }
                else if (!draws.Saving && hook.IsInitialized && ImGui.Button("开始采集 R0"))
                    _plugin.StartRainDraws();
                if (draws.LastPath is { } csv)
                {
                    ImGui.TextWrapped(csv);
                    if (ImGui.Button("复制 R0 文件路径")) ImGui.SetClipboardText(csv);
                }
                ImGui.TreePop();
            }
            var engine = hook.EngineData;
            if (ImGui.TreeNode(engine.Active != null ? "引擎内部数据探针 · 采集中###EngineData" : "引擎内部数据探针（常量缓冲）###EngineData"))
            {
                ImGui.TextWrapped("只读采样天气着色器绑定的常量缓冲（VS b0–b5 / PS b0–b2，每槽 250ms 一次，前 64 字节），不改变渲染。2 分钟自动导出，可提前结束。");
                ImGui.TextUnformatted(engine.Status);
                if (engine.Active is { } engineRun)
                {
                    ImGui.TextUnformatted($"{engineRun.Second} / {EngineDataProbe.Duration} 秒   采样 {engineRun.Samples}   行 {engineRun.RowCount}   异常 {engineRun.Errors}");
                    if (ImGui.Button("停止并导出引擎数据")) engine.Stop();
                }
                else if (engine.Failed)
                {
                    if (ImGui.Button("重试导出引擎数据")) engine.Retry();
                }
                else if (!engine.Saving && hook.IsInitialized && ImGui.Button("开始采集引擎数据"))
                    _plugin.StartEngineData();
                if (engine.LastPath is { } engineCsv)
                {
                    ImGui.TextWrapped(engineCsv);
                    if (ImGui.Button("复制引擎数据文件路径")) ImGui.SetClipboardText(engineCsv);
                }
                ImGui.TreePop();
            }
            var probe = _plugin.RainProbe;
            if (ImGui.TreeNode(probe.Recording ? "原生雨量探针 · 采集中###RainProbe" : "原生雨量探针###RainProbe"))
            {
                ImGui.TextWrapped("Rain 为游戏原始值，含义待验证。约每秒 4 次，保留最近 2400 条。关闭面板后继续采集。");
                if (probe.Recording)
                {
                    if (ImGui.Button("停止采集")) probe.Stop();
                }
                else if (ImGui.Button(probe.Count == 0 ? "开始采集" : "清空并重新采集"))
                    probe.Start();
                if (probe.Count > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.Button($"复制 CSV（{probe.Count} 条）###RainCsv"))
                        ImGui.SetClipboardText(probe.Csv());
                }
                if (probe.Available)
                {
                    var s = probe.Latest;
                    ImGui.TextUnformatted($"末次 {s.Seconds:F1}s  区域 {s.Zone}  天气 {s.Weather}  Rain {s.Rain:G7}");
                    ImGui.TextUnformatted($"本段 {probe.SegmentCount} 条  Rain 最小 {probe.MinRain:G7}  最大 {probe.MaxRain:G7}");
                    ImGui.TextUnformatted($"过渡 Active {s.ActiveTime:G5}  Current {s.CurrentTime:G5}  Progress {s.Progress:G5}");
                }
                else if (probe.Recording) ImGui.TextUnformatted("等待有效环境数据…");
                ImGui.TreePop();
            }

            if (ImGui.TreeNode("风雨模拟预览（仅数值）"))
            {
                ImGui.Combo("模拟天气", ref previewWeather, PreviewLabels, PreviewLabels.Length);
                ImGui.SliderFloat("模拟时间", ref previewSeconds, 0, 300, "%.1f s");
                var preview = WindRainPreview.At(PreviewIds[previewWeather], previewSeconds);
                ImGui.TextUnformatted($"雨量 {preview.Rain:P0}  风力 {preview.WindXZ.Length():P0}  风力分量 X {preview.WindXZ.X:F2}  Z {preview.WindXZ.Y:F2}");
                ImGui.TextWrapped("拖动时间查看假设曲线。风矢量为相对值，不读取游戏风速，不改变画面。");
                ImGui.TreePop();
            }

            if (!config.Enabled)
                ImGui.TextColored(WarnCol, "启用插件后可测试屋檐效果。采集和数值预览仍可使用。");
            ImGui.BeginDisabled(!config.Enabled);
            ImGui.Spacing();
            var haze = config.RainHazeEnabled;
            if (ImGui.Checkbox("庭院雨幕与薄雾（实验）", ref haze)) { config.RainHazeEnabled = haze; changed = true; }
            HelpMark("两项可分别调到 0 做对照。近处 3 米保留原景，缺屋顶图或显示定位线时暂停。");
            if (haze)
            {
                var streaks = config.RainCurtainStrength;
                if (ImGui.SliderFloat("檐外雨丝", ref streaks, 0f, 1.5f, "%.2f")) { config.RainCurtainStrength = streaks; changed = true; }
                var density = config.RainHazeStrength;
                if (ImGui.SliderFloat("雨雾浓度", ref density, 0f, 1.5f, "%.2f")) { config.RainHazeStrength = density; changed = true; }
            }
            var eaveOn = config.EaveRainDripsEnabled;
            if (ImGui.Checkbox("3D 屋檐雨帘与滴水（r18 实验原型）", ref eaveOn)) { config.EaveRainDripsEnabled = eaveOn; changed = true; }
            HelpMark("基于游戏 3D 屋顶图高度断崖估算屋檐边缘，垂落 3D 细水帘与重力水珠（雨天自动生效，晴天可调高「环境与天气 → 材质反射与雨天生态 → 手动湿润预览」配合已有屋顶图的区域测试）。");
            if (config.EaveRainDripsEnabled)
            {
                ImGui.Indent(12f);
                ImGui.TextColored(MutedCol, $"3D 屋顶图：{hook.Ssgi.RoofMapInfo}");
                if (_plugin.EaveDripDebugPreview)
                    ImGui.TextWrapped("定位线视距 32 米，绿色为 1 米参照网格（36 米内）。转动镜头时对照地砖检查网格和青线。");
                var eaveStr = config.EaveRainDripStrength;
                if (ImGui.SliderFloat("屋檐滴水亮度/密度", ref eaveStr, 0.1f, 1.5f, "%.2f")) { config.EaveRainDripStrength = eaveStr; changed = true; }
                ImGui.TextColored(MutedCol, $"动态雨量 {_plugin.LiveDynamicRainIntensity:P0} · 屋檐排水 {_plugin.LiveEaveDrainage:P0} · 模拟风力 {_plugin.LiveWindXZ.Length():P0}");
                ImGui.TextColored(MutedCol, $"屋檐 v5.3 · 断流与落珠 · 上次采样：{hook.Ssgi.EavePairInfo}");
                var eaveDbg = _plugin.EaveDripDebugPreview;
                if (ImGui.Checkbox("显示 3D 屋檐定位调试线（洋红=檐顶 / 金=地面 / 青=垂线）", ref eaveDbg))
                {
                    _plugin.EaveDripDebugPreview = eaveDbg;
                    prefChanged = true;
                }
                ImGui.Unindent(12f);
            }
            var worldRoofOn = config.WorldRoofEnabled;
            if (ImGui.Checkbox("高精度世界遮挡图（r18.5 实验，0.05m/格）", ref worldRoofOn)) { config.WorldRoofEnabled = worldRoofOn; changed = true; }
            HelpMark("自建 2048×2048 世界锚定俯视高度图（约 102 米窗口），每帧把当前可见的屋顶/地面写入 0.05 米网格，雨天时与原生 256×256 屋顶图取保守交集（只收紧不放开），细化檐边与廊下的雨线边界。");
            if (config.WorldRoofEnabled)
            {
                ImGui.Indent(12f);
                ImGui.TextColored(MutedCol, $"世界遮挡图：{hook.Ssgi.WorldRoofInfo}");
                if (!hook.Ssgi.IsWorldRoofReady)
                    ImGui.TextColored(MutedCol, "world_roof_compute.bin 未加载。");
                ImGui.Unindent(12f);
            }
            var roofHiResOn = config.RoofMapHiResRedirect;
            if (ImGui.Checkbox("原生屋顶图 2048×2048 重定向（r18 Route A 实验）", ref roofHiResOn)) { config.RoofMapHiResRedirect = roofHiResOn; changed = true; }
            HelpMark("雨天时把游戏原生 256×256 屋顶图的生成绘制（river / water / bg / terrain）重定向到自建 2048×2048 目标，雨着色器与屋檐效果读取高分辨率屋顶图；原生 256×256 目标保留清屏作为回退。");
            if (config.RoofMapHiResRedirect)
            {
                ImGui.Indent(12f);
                ImGui.TextColored(MutedCol, hook.RoofHiResRedirectReady ? "2048×2048 目标已就绪" : "2048×2048 目标未创建（回退原生 256×256）");
                ImGui.TextColored(MutedCol, $"3D 屋顶图：{hook.Ssgi.RoofMapInfo}");
                ImGui.Unindent(12f);
            }
            ImGui.EndDisabled();
            ImGui.Unindent(8f);
        }
        visualChanged |= changed;
    }

    private void DrawDiagnosticsTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        DrawWindRainDevelopment(config, hook, ref visualChanged, ref prefChanged);
        var changed = false;

        ImGui.Spacing();
        DrawSectionEyebrow("实时调试视图与缓冲探针");

        var dbgIdx = Math.Clamp(config.SsgiDebugMode, 0, SsgiDebugLabels.Length - 1);
        if (ImGui.Combo("调试输出视图", ref dbgIdx, SsgiDebugLabels, SsgiDebugLabels.Length))
        {
            config.SsgiDebugMode = dbgIdx;
            changed = true;
        }
        if (config.SsgiDebugMode is >= 5 and <= 9)
        {
            var ch = Math.Clamp(_plugin.ProbeChannelMode, 0, ProbeChannelLabels.Length - 1);
            ImGui.TextColored(MutedCol, "通道过滤：");
            for (var c = 0; c < ProbeChannelLabels.Length; c++)
            {
                ImGui.SameLine(0, 6f);
                var selected = ch == c;
                if (selected) ImGui.PushStyleColor(ImGuiCol.Button, AccentSoftCol);
                if (ImGui.SmallButton($"{ProbeChannelLabels[c]}##ProbeCh{c}"))
                {
                    _plugin.ProbeChannelMode = c;
                    changed = true;
                }
                if (selected) ImGui.PopStyleColor();
            }
        }
        if (config.SsgiDebugMode is >= 1 and <= 3)
        {
            var dutyPausedDebug = _plugin.CurrentSceneMode == SceneMode.Duty &&
                                  (config.SsgiDebugMode == 3 ||
                                   (config.EnableAutoProfiles && (config.AutoBypassInDuty || config.AutoDisableSsgiInDuty)));
            if (_plugin.PerfGuardThrottled)
                ImGui.TextColored(WarnCol, "提示：帧率保护已暂停 SSGI / SSR，此时视图显示全黑 (GI/SSR) 或全白 (AO) 属正常现象");
            else if (dutyPausedDebug)
                ImGui.TextColored(WarnCol, "提示：当前处于副本模式，SSGI / SSR 已暂停，调试视图显示全黑/全白属正常现象");
        }

        var showLabel = config.ShowCompareLabel;
        if (ImGui.Checkbox("左上角状态标签 (A D S R B N)", ref showLabel)) { config.ShowCompareLabel = showLabel; changed = true; }
        ImGui.SameLine(0, 12f);
        if (ImGui.SmallButton("重新扫描 Shader"))
            _plugin.RescanShaders();
        ImGui.SameLine(0, 6f);
        if (ImGui.SmallButton("清零计数"))
            hook.ResetHitCounters();

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.10f, 0.11f, 0.14f, 0.94f));
        ImGui.BeginChild("##DiagTelemetryCard", new Vector2(0, 118f), true);
        var scan = _plugin.Scanner.LastSummary;
        var snowDiag = hook.Ssgi.LastSnowMaskDiagnostic;
        ImGui.TextColored(MutedCol, $"Shader 扫描：资源 {scan.ResourcesVisited}（ShCd={scan.ShcdVisited}, ShPk={scan.ShpkVisited}），命中 {scan.MatchedShaders}");
        ImGui.TextColored(MutedCol, $"G-Buffer：{hook.Ssgi.CaptureInfo}  ·  ToneExec：Imm={hook.ToneExecImmCount} Def={hook.ToneExecDefCount}");
        ImGui.TextColored(MutedCol, $"Motion Vector：{hook.Ssgi.VelocityInfo}");
        ImGui.TextColored(MutedCol, $"3D 屋顶图：{hook.Ssgi.RoofMapInfo}  ·  缺帧：{hook.Ssgi.RoofMissedFrames}  ·  {_plugin.CurrentZoneName} (#{_plugin.CurrentTerritoryId})");
        ImGui.TextColored(OkCol, hook.Ssgi.RoofTemporalDiagInfo);
        ImGui.TextColored(MutedCol, $"水面快照：{hook.Ssgi.DepthWithWaterInfo}  ·  覆雪输入：{snowDiag.FormatStatusText()}");
        ImGui.EndChild();
        ImGui.PopStyleColor();

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("原生着色器替换状态", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.BeginTable("##SmsmShaderTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("效果");
                ImGui.TableSetupColumn("哈希");
                ImGui.TableSetupColumn("匹配来源");
                ImGui.TableSetupColumn("执行次数");
                ImGui.TableHeadersRow();

                foreach (var slot in hook.Slots)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(slot.Spec.DisplayName);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(MutedCol, slot.Spec.HashHex);
                    ImGui.TableNextColumn();
                    if (slot.LastOriginalPointer != 0)
                        ImGui.TextColored(OkCol, slot.DiscoverySource);
                    else
                        ImGui.TextColored(MutedCol, "等待加载");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(slot.HitCount.ToString());
                }

                ImGui.EndTable();
            }
        }

        if (ImGui.CollapsingHeader("G-Buffer 材质槽位探测（directionallighting t0~t11）"))
        {
            if (ImGui.SmallButton("复制探测报告"))
            {
                ImGui.SetClipboardText(hook.Ssgi.FormatGBufferSlotReport());
                _probeCopyFeedback = "已复制 t0~t11 探测报告到剪贴板";
            }
            if (!string.IsNullOrEmpty(_probeCopyFeedback))
            {
                ImGui.SameLine(0, 8f);
                ImGui.TextColored(OkCol, _probeCopyFeedback);
            }

            var slots = hook.Ssgi.GetGBufferSlotSnapshot();
            if (ImGui.BeginTable("##SmsmGBufferProbeTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("槽位");
                ImGui.TableSetupColumn("尺寸");
                ImGui.TableSetupColumn("DXGI_FORMAT");
                ImGui.TableSetupColumn("全屏匹配");
                ImGui.TableHeadersRow();

                for (var i = 0; i < slots.Length; i++)
                {
                    var s = slots[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"t{i}");
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(s.IsBound ? $"{s.Width}x{s.Height}" : "-");
                    ImGui.TableNextColumn();
                    if (s.IsBound)
                        ImGui.TextUnformatted(s.Format.ToString().Replace("DXGI_FORMAT_", ""));
                    else
                        ImGui.TextColored(MutedCol, "未绑定");
                    ImGui.TableNextColumn();
                    if (s.IsBound && s.MatchesFullRes)
                        ImGui.TextColored(OkCol, "全屏");
                    else if (s.IsBound)
                        ImGui.TextColored(MutedCol, "非全屏");
                    else
                        ImGui.TextColored(MutedCol, "-");
                }

                ImGui.EndTable();
            }
        }

        var motionHits = _plugin.Scanner.MotionProbeHits;
        if (ImGui.CollapsingHeader($"Motion Vector / 后处理着色器探测（命中 {motionHits.Count} 项）"))
        {
            if (ImGui.SmallButton("复制探测报告##Motion"))
            {
                ImGui.SetClipboardText(_plugin.Scanner.FormatMotionProbeReport());
                _motionProbeCopyFeedback = $"已复制 {motionHits.Count} 条着色器绑定报告到剪贴板";
            }
            if (!string.IsNullOrEmpty(_motionProbeCopyFeedback))
            {
                ImGui.SameLine(0, 8f);
                ImGui.TextColored(OkCol, _motionProbeCopyFeedback);
            }

            if (ImGui.BeginTable("##SmsmMotionProbeTable", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY, new Vector2(0, 200f)))
            {
                ImGui.TableSetupColumn("着色器路径");
                ImGui.TableSetupColumn("哈希");
                ImGui.TableSetupColumn("RDEF 绑定槽位");
                ImGui.TableHeadersRow();

                foreach (var hit in motionHits)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (hit.HasVelocitySignal)
                        ImGui.TextColored(OkCol, $"[VEL] {hit.Path}");
                    else
                        ImGui.TextUnformatted(hit.Path);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(MutedCol, hit.HashHex);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(hit.BindingsSummary);
                }

                ImGui.EndTable();
            }
        }

        if (ImGui.CollapsingHeader("开发者容灾与诊断开关"))
        {
            ImGui.Indent(8f);
            var diagBokeh = config.DiagnosticBokehPurple;
            if (ImGui.Checkbox("诊断：原版 GPose 景深染紫", ref diagBokeh)) { config.DiagnosticBokehPurple = diagBokeh; changed = true; }
            var diagSun = config.DiagnosticStripDirectSun;
            if (ImGui.Checkbox("诊断：去除太阳直射光", ref diagSun)) { config.DiagnosticStripDirectSun = diagSun; changed = true; }
            var pathFallback = config.AllowPathSignatureFallback;
            if (ImGui.Checkbox("大版本更新容灾：哈希失配时允许按路径自动回退", ref pathFallback)) { config.AllowPathSignatureFallback = pathFallback; changed = true; }
            ImGui.Unindent(8f);
        }

        prefChanged |= changed;
    }

    private static bool DrawRigLightRow(string label, Configuration config, int idx)
    {
        var changed = false;
        if (ImGui.TreeNode($"{label}##RigLight"))
        {
            var enabled = idx == 0 ? config.RigLight0Enabled : idx == 1 ? config.RigLight1Enabled : config.RigLight2Enabled;
            var intensity = idx == 0 ? config.RigLight0Intensity : idx == 1 ? config.RigLight1Intensity : config.RigLight2Intensity;
            var radius = idx == 0 ? config.RigLight0Radius : idx == 1 ? config.RigLight1Radius : config.RigLight2Radius;
            var color = idx == 0 ? config.RigLight0Color : idx == 1 ? config.RigLight1Color : config.RigLight2Color;
            var offset = idx == 0 ? config.RigLight0Offset : idx == 1 ? config.RigLight1Offset : config.RigLight2Offset;

            if (ImGui.Checkbox($"启用##{label}", ref enabled)) changed = true;
            ImGui.SameLine(0, 8f);
            if (ImGui.ColorEdit3($"颜色##{label}", ref color, ImGuiColorEditFlags.NoInputs)) changed = true;
            if (ImGui.SliderFloat($"强度##{label}", ref intensity, 0f, 3f, "%.2f")) changed = true;
            if (ImGui.SliderFloat($"照射半径##{label}", ref radius, 1f, 12f, "%.1f m")) changed = true;
            if (ImGui.DragFloat3($"3D 偏移 (X/Y/Z)##{label}", ref offset, 0.05f, -8f, 8f, "%.2f m")) changed = true;

            if (changed)
            {
                if (idx == 0) { config.RigLight0Enabled = enabled; config.RigLight0Intensity = intensity; config.RigLight0Radius = radius; config.RigLight0Color = color; config.RigLight0Offset = offset; }
                else if (idx == 1) { config.RigLight1Enabled = enabled; config.RigLight1Intensity = intensity; config.RigLight1Radius = radius; config.RigLight1Color = color; config.RigLight1Offset = offset; }
                else { config.RigLight2Enabled = enabled; config.RigLight2Intensity = intensity; config.RigLight2Radius = radius; config.RigLight2Color = color; config.RigLight2Offset = offset; }
            }
            ImGui.TreePop();
        }
        return changed;
    }

    private static bool DrawPresetBindingCombo(string label, string[] presetNames, string current, Action<string> setter)
    {
        var idx = string.IsNullOrEmpty(current) ? 0 : Array.IndexOf(presetNames, current);
        if (idx < 0) idx = 0;
        if (ImGui.Combo(label, ref idx, presetNames, presetNames.Length))
        {
            setter(idx == 0 ? string.Empty : presetNames[idx]);
            return true;
        }
        return false;
    }

    private static bool DrawCompactPresetCombo(string label, string[] presetNames, string current, Action<string> setter)
    {
        ImGui.TextColored(MutedCol, label);
        ImGui.SetNextItemWidth(-1f);
        var idx = string.IsNullOrEmpty(current) ? 0 : Array.IndexOf(presetNames, current);
        if (idx < 0) idx = 0;
        if (ImGui.Combo($"##{label}", ref idx, presetNames, presetNames.Length))
        {
            setter(idx == 0 ? string.Empty : presetNames[idx]);
            return true;
        }
        return false;
    }

    private static bool DrawAccentCardButton(string title, string subtitle, bool highlighted)
    {
        var bg = highlighted
            ? new Vector4(0.18f, 0.34f, 0.54f, 0.92f)
            : new Vector4(0.15f, 0.17f, 0.21f, 0.95f);
        var hover = highlighted
            ? new Vector4(0.24f, 0.44f, 0.68f, 0.98f)
            : new Vector4(0.21f, 0.24f, 0.30f, 0.98f);
        var active = new Vector4(0.28f, 0.52f, 0.80f, 1.00f);

        ImGui.PushStyleColor(ImGuiCol.Button, bg);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hover);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, active);
        var label = string.IsNullOrEmpty(subtitle)
            ? $"{title}##Card_{title}"
            : $"{title}\n{subtitle}##Card_{title}";
        var clicked = ImGui.Button(label, new Vector2(-1f, 44f));
        ImGui.PopStyleColor(3);
        return clicked;
    }

    private static void DrawSectionEyebrow(string title, string? hint = null)
    {
        ImGui.TextColored(SectionLabelCol, title);
        if (!string.IsNullOrEmpty(hint))
        {
            ImGui.SameLine(0, 8f);
            ImGui.TextColored(MutedCol, hint);
        }
        ImGui.Spacing();
    }

    private static void HelpMark(string desc)
    {
        ImGui.SameLine(0, 6f);
        ImGui.TextColored(MutedCol, "(?)");
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24f);
            ImGui.TextUnformatted(desc);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
    }

    private static string StripOfficialPrefix(string name) =>
        name.StartsWith("官方·", StringComparison.Ordinal) ? name[3..] : name;

    private static void PushStudioTheme()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 4f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 5f));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(8f, 7f));
        ImGui.PushStyleVar(ImGuiStyleVar.IndentSpacing, 14f);

        ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(0.08f, 0.09f, 0.11f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, new Vector4(0.11f, 0.12f, 0.15f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(1.00f, 1.00f, 1.00f, 0.09f));
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(0.15f, 0.17f, 0.21f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, new Vector4(0.20f, 0.23f, 0.28f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, new Vector4(0.24f, 0.28f, 0.35f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Header, new Vector4(0.14f, 0.16f, 0.20f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, new Vector4(0.20f, 0.24f, 0.30f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, new Vector4(0.24f, 0.32f, 0.44f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.17f, 0.19f, 0.24f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.23f, 0.27f, 0.34f, 0.98f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.26f, 0.48f, 0.78f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Tab, new Vector4(0.11f, 0.12f, 0.15f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.TabHovered, new Vector4(0.22f, 0.38f, 0.60f, 0.92f));
        ImGui.PushStyleColor(ImGuiCol.TabActive, new Vector4(0.20f, 0.42f, 0.70f, 0.96f));
        ImGui.PushStyleColor(ImGuiCol.CheckMark, AccentCol);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, AccentSoftCol);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, AccentCol);
        ImGui.PushStyleColor(ImGuiCol.Separator, new Vector4(1.00f, 1.00f, 1.00f, 0.08f));
    }

    private static void PopStudioTheme()
    {
        ImGui.PopStyleColor(19);
        ImGui.PopStyleVar(10);
    }
}
