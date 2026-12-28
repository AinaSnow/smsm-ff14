using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;

namespace SMSM.Dalamud;

public sealed class MainWindow : Window
{
    private readonly Plugin _plugin;

    private static readonly string[] ToneLabels = ["R10（50% 混合基线）", "A（默认，保色相高光）"];
    private static readonly string[] SharpenLabels = ["关", "轻（默认）", "中", "强"];
    private static readonly string[] BokehLabels = ["关", "普通", "强（默认）"];
    private static readonly string[] BladeLabels = ["完美圆形 (0)", "五边形复古 (5)", "六边形电影 (6)", "八边形定焦 (8)"];
    private static readonly int[] BladeValues = [0, 5, 6, 8];
    private static readonly string[] SsgiDebugLabels =
    [
        "正常混合（最终画面）",
        "仅显示间接反弹光 (GI)",
        "仅显示接触遮蔽 (AO)",
        "仅显示 SSR 反射图（材质 + 雨天）",
        "[r14 材质分类] 红=皮肤 / 紫=发丝 / 金=金属光滑 / 青=湿润 / 黑=天空",
        "[r14 探测] G-Buffer t1 (SSS LUT)",
        "[r14 探测] G-Buffer t3 (Normal)",
        "[r14 探测] G-Buffer t4 (Material)",
        "[r14 探测] G-Buffer t5 (Albedo)",
        "[r14 探测] G-Buffer t6 (Tangent)",
        "[r15 运动矢量] Motion Vector 速度场可视化",
        "[r17 覆雪探测] 1. 逐像素 3D 屋顶图露天权重 (白=露天 / 黑=屋檐下 / 洋红=无图或越界)",
        "[r17 覆雪探测] 2. 覆雪候选遮罩 (白=可积雪 / 黑=排除 / 洋红=屋顶未知 / 黄=缺材质 / 青=缺水面)",
        "[r17 覆雪探测] 3. 材质 ID 分区 (红=皮肤 / 紫=发丝 / 色块=MatID 区分角色衣物与地形)",
    ];
    private static readonly string[] ProbeChannelLabels = ["RGB", "R 通道", "G 通道", "B 通道", "A 通道"];
    private static readonly string[] StudioAnchorLabels = ["绑定摄像机（经典机顶灯）", "绑定自身角色（拉远镜头不灭）", "绑定当前目标（无目标时绑自身）", "绑定头部/面部（精准人像打光）"];
    private static readonly string[] StudioRimDirLabels = ["跟随摄像机视角", "锁定世界方向（转镜头不动）", "自动追踪太阳/月光 (ET)"];

    private string _newPresetName = string.Empty;
    private string _shareCodeInput = string.Empty;
    private string _presetFeedback = string.Empty;
    private string _lutPathInput = string.Empty;
    private string _lutFeedback = string.Empty;
    private string _probeCopyFeedback = string.Empty;
    private string _motionProbeCopyFeedback = string.Empty;

    public MainWindow(Plugin plugin)
        : base("SMSM Native Shader Studio (r13-dev)##SMSMMainWindow")
    {
        _plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(500, 480),
            MaximumSize = new Vector2(780, 960),
        };
    }

    public override void Draw()
    {
        var config = _plugin.Config;
        var hook = _plugin.ShaderHook;
        var visualChanged = false;
        var prefChanged = false;

        // Top compact status bar
        var statusColor = hook.IsInitialized
            ? new Vector4(0.35f, 0.90f, 0.45f, 1.0f)
            : new Vector4(0.95f, 0.40f, 0.35f, 1.0f);
        ImGui.TextColored(statusColor, hook.StatusMessage);

        var sceneText = _plugin.CurrentSceneMode switch
        {
            SceneMode.GPose => "GPose 摄影",
            SceneMode.Duty => "副本中",
            _ => "常规游玩",
        };
        var t = hook.Ssgi.LastTiming;
        ImGui.TextDisabled($"场景：{sceneText} | 着色器：{hook.MatchedPointerCount}/{hook.Slots.Count} | GPU 耗时：{t.TotalMs:F2} ms");
        if (_plugin.PerfGuardThrottled)
        {
            ImGui.TextColored(
                new Vector4(1.0f, 0.68f, 0.25f, 1.0f),
                $"帧率保护已触发（{_plugin.SmoothedFps:F0} FPS < {config.PerfGuardMinFps:F0} FPS）：已自动暂停 SSGI / SSR / 接触阴影");
        }
        else if (config.Enabled && config.EnableAutoProfiles && _plugin.CurrentSceneMode == SceneMode.Duty &&
                 (config.AutoBypassInDuty || config.AutoDisableSsgiInDuty))
        {
            ImGui.TextColored(
                new Vector4(1.0f, 0.78f, 0.35f, 1.0f),
                config.AutoBypassInDuty
                    ? "副本极限性能生效中：SMSM 已自动旁路回原版"
                    : "副本自动优化生效中：Compute SSGI 已自动暂停");
        }

        // Always-accessible master bar
        var enabled = config.Enabled;
        if (ImGui.Checkbox("启用 SMSM", ref enabled))
        {
            config.Enabled = enabled;
            prefChanged = true;
        }
        ImGui.SameLine();
        ImGui.Button("按住对比原版");
        _plugin.HoldToCompareVanilla = ImGui.IsItemActive();

        ImGui.SameLine();
        if (ImGui.Button("默认画质"))
        {
            config.ApplyDefaultPreset();
            visualChanged = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("电影人像"))
        {
            config.ApplyCinemaPortraitPreset();
            visualChanged = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("性能优先"))
        {
            config.ApplyPerformancePreset();
            visualChanged = true;
        }

        // A/B Split-Screen Compare Bar
        var splitOn = config.SplitCompareEnabled;
        if (ImGui.Checkbox("A/B 分屏对比（左原版 / 右 SMSM）", ref splitOn))
        {
            config.SplitCompareEnabled = splitOn;
            prefChanged = true;
        }
        if (config.SplitCompareEnabled)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160f);
            var pct = config.SplitCompareX * 100f;
            if (ImGui.SliderFloat("##SplitX", ref pct, 5f, 95f, "%.0f%%"))
            {
                config.SplitCompareX = pct / 100f;
                prefChanged = true;
            }
        }

        ImGui.Separator();

        if (ImGui.BeginTabBar("##SmsmStudioTabs"))
        {
            if (ImGui.BeginTabItem("总览与预设"))
            {
                DrawOverviewTab(config, hook, ref visualChanged, ref prefChanged);
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("光影与大气"))
            {
                ImGui.BeginDisabled(!config.Enabled);
                DrawLightingAtmoTab(config, hook, ref visualChanged, ref prefChanged);
                ImGui.EndDisabled();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("电影景深"))
            {
                ImGui.BeginDisabled(!config.Enabled);
                DrawCinemaDofTab(config, hook, ref visualChanged, ref prefChanged);
                ImGui.EndDisabled();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("泛光与调色"))
            {
                ImGui.BeginDisabled(!config.Enabled);
                DrawBloomFilmTab(config, ref visualChanged, ref prefChanged);
                ImGui.EndDisabled();
                ImGui.EndTabItem();
            }

            if (ImGui.BeginTabItem("监控与诊断"))
            {
                DrawDiagnosticsTab(config, hook, ref prefChanged);
                ImGui.EndTabItem();
            }

            ImGui.EndTabBar();
        }

        if (visualChanged)
            _plugin.SaveConfigAndSync(visualChanged: true);
        else if (prefChanged)
            _plugin.SaveConfigAndSync(visualChanged: false);
    }

    private void DrawOverviewTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;
        var t = hook.Ssgi.LastTiming;

        ImGui.TextUnformatted("实时 GPU 管线耗时（DX11 Timestamp）");
        ImGui.TextDisabled($"总计：{t.TotalMs:F2} ms | 体素雾：{t.FroxelMs:F2} | 补光/影：{t.StudioMs:F2} | 景深：{t.DofMs:F2} | SSGI：{t.SsgiMs:F2} | SSR：{t.SsrMs:F2} | 泛光：{t.BloomMs:F2} ms");

        ImGui.Separator();
        ImGui.TextUnformatted("场景自动切换");
        var auto = config.EnableAutoProfiles;
        if (ImGui.Checkbox("启用场景自动联动", ref auto))
        {
            config.EnableAutoProfiles = auto;
            changed = true;
        }

        ImGui.BeginDisabled(!config.EnableAutoProfiles);
        var dutyShadowOff = config.AutoDisableShadowsInDuty;
        if (ImGui.Checkbox("进入副本自动关闭法线阴影", ref dutyShadowOff))
        {
            config.AutoDisableShadowsInDuty = dutyShadowOff;
            changed = true;
        }
        var dutySsgiOff = config.AutoDisableSsgiInDuty;
        if (ImGui.Checkbox("进入副本自动暂停重度特效（SSGI / SSR / 体素雾 / 积雪 / SSSS / 接触阴影）", ref dutySsgiOff))
        {
            config.AutoDisableSsgiInDuty = dutySsgiOff;
            changed = true;
        }
        var dutyBypass = config.AutoBypassInDuty;
        if (ImGui.Checkbox("进入副本完全旁路回原版（极限性能）", ref dutyBypass))
        {
            config.AutoBypassInDuty = dutyBypass;
            changed = true;
        }
        var gposeBoost = config.AutoBoostInGPose;
        if (ImGui.Checkbox("进入 GPose 自动开启法线阴影", ref gposeBoost))
        {
            config.AutoBoostInGPose = gposeBoost;
            changed = true;
        }
        ImGui.EndDisabled();

        ImGui.Separator();
        var etH = (int)_plugin.CurrentEorzeaHour;
        var etM = (int)((_plugin.CurrentEorzeaHour - etH) * 60f);
        ImGui.TextUnformatted($"昼夜 (ET) 与天气自动切预设   [ET {etH:D2}:{etM:D2} | {_plugin.CurrentWeatherName}{(_plugin.IsRaining ? " · 下雨" : _plugin.IsSnowing ? " · 下雪" : "")}]");
        var envAuto = config.EnableEnvAutoPresets;
        if (ImGui.Checkbox("按艾欧泽亚昼夜 / 雨天自动切换已保存预设", ref envAuto))
        {
            config.EnableEnvAutoPresets = envAuto;
            _plugin.ResetEnvPresetLatch();
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("一键载入官方六景套组"))
        {
            config.InstallOfficialEnvPresetSuite();
            _plugin.ResetEnvPresetLatch();
            _presetFeedback = "已载入并绑定官方六景套组（清晨朝霞 / 晴日通透 / 黄金日落 / 霓虹星夜 / 雨夜镜面 / 雪境冬日）！";
            changed = true;
        }
        if (config.EnableEnvAutoPresets)
        {
            var presetNames = new List<string> { "（不切换）" };
            presetNames.AddRange(config.SavedPresets.Keys);
            var arr = presetNames.ToArray();

            changed |= DrawPresetBindingCombo("清晨 (05:00-07:30)", arr, config.PresetForDawn, v => config.PresetForDawn = v);
            changed |= DrawPresetBindingCombo("白天 (07:30-16:30)", arr, config.PresetForDay, v => config.PresetForDay = v);
            changed |= DrawPresetBindingCombo("黄昏 (16:30-19:30)", arr, config.PresetForDusk, v => config.PresetForDusk = v);
            changed |= DrawPresetBindingCombo("深夜 (19:30-05:00)", arr, config.PresetForNight, v => config.PresetForNight = v);
            changed |= DrawPresetBindingCombo("雨天优先", arr, config.PresetForRain, v => config.PresetForRain = v);
            changed |= DrawPresetBindingCombo("雪天优先", arr, config.PresetForSnow, v => config.PresetForSnow = v);
            changed |= DrawPresetBindingCombo("薄雾/阴云优先", arr, config.PresetForFog, v => config.PresetForFog = v);
        }

        var transSec = config.PresetTransitionSeconds;
        if (ImGui.SliderFloat("预设切换平滑渐变时长 (秒)", ref transSec, 0f, 6f, transSec < 0.08f ? "瞬间切换" : "%.1f 秒"))
        {
            config.PresetTransitionSeconds = transSec;
            changed = true;
        }
        if (_plugin.IsCrossfadingPreset)
            ImGui.TextColored(new Vector4(0.45f, 0.90f, 0.65f, 1.0f), $"正在平滑过渡预设... {_plugin.CrossfadeProgress * 100f:F0}%");

        ImGui.Separator();
        ImGui.TextUnformatted("过场电影模式 / 地图预设 / 快捷键与性能保护");
        var csCinema = config.CutsceneCinemaEnabled;
        if (ImGui.Checkbox("主线过场自动开启电影模式（字幕显示在黑边之上）", ref csCinema)) { config.CutsceneCinemaEnabled = csCinema; changed = true; }
        if (config.CutsceneCinemaEnabled)
        {
            var barH = config.CutsceneLetterboxHeight;
            if (ImGui.SliderFloat("过场宽银幕黑边高度", ref barH, 0f, 0.16f, barH < 0.005f ? "无黑边" : "%.3f (2.39:1)"))
            {
                config.CutsceneLetterboxHeight = barH;
                changed = true;
            }
            var csPresetNames = new List<string> { "（不切预设，仅加黑边）" };
            csPresetNames.AddRange(config.SavedPresets.Keys);
            changed |= DrawPresetBindingCombo("过场专属预设", csPresetNames.ToArray(), config.PresetForCutscene, v => config.PresetForCutscene = v);
        }

        var zoneAuto = config.EnableZoneAutoPresets;
        if (ImGui.Checkbox($"按地图自动切换预设（当前：{_plugin.CurrentZoneName} #{_plugin.CurrentTerritoryId}）", ref zoneAuto))
        {
            config.EnableZoneAutoPresets = zoneAuto;
            _plugin.ResetEnvPresetLatch();
            changed = true;
        }
        if (config.EnableZoneAutoPresets && _plugin.CurrentTerritoryId != 0 && config.SavedPresets.Count > 0)
        {
            var zNames = new List<string> { "（不绑定当前地图）" };
            zNames.AddRange(config.SavedPresets.Keys);
            config.ZonePresets.TryGetValue(_plugin.CurrentTerritoryId, out var curZonePreset);
            changed |= DrawPresetBindingCombo("当前地图绑定预设", zNames.ToArray(), curZonePreset ?? string.Empty, v =>
            {
                if (string.IsNullOrEmpty(v)) config.ZonePresets.Remove(_plugin.CurrentTerritoryId);
                else config.ZonePresets[_plugin.CurrentTerritoryId] = v;
                _plugin.ResetEnvPresetLatch();
            });
        }

        var hkOn = config.EnableHotkeys;
        if (ImGui.Checkbox("启用全局快捷键（Ctrl+Shift+S 开关 / C 分屏 / F 选焦点）", ref hkOn)) { config.EnableHotkeys = hkOn; changed = true; }

        var pgOn = config.EnableDynamicPerfGuard;
        if (ImGui.Checkbox($"帧率自适应降档保护（当前 {_plugin.SmoothedFps:F0} FPS{(_plugin.PerfGuardThrottled ? " · 已自动降档" : "")}）", ref pgOn))
        {
            config.EnableDynamicPerfGuard = pgOn;
            changed = true;
        }
        if (config.EnableDynamicPerfGuard)
        {
            var minFps = config.PerfGuardMinFps;
            if (ImGui.SliderFloat("低于此帧率自动暂停重开销光影 (FPS)", ref minFps, 25f, 90f, "%.0f FPS"))
            {
                config.PerfGuardMinFps = minFps;
                changed = true;
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted("自定义预设与分享码");

        ImGui.SetNextItemWidth(220f);
        ImGui.InputText("##PresetName", ref _newPresetName, 40);
        ImGui.SameLine();
        if (ImGui.Button("保存为预设") && !string.IsNullOrWhiteSpace(_newPresetName))
        {
            config.SavedPresets[_newPresetName.Trim()] = config.ExportShareCode();
            _presetFeedback = $"已保存预设：{_newPresetName.Trim()}";
            _newPresetName = string.Empty;
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("复制分享码"))
        {
            ImGui.SetClipboardText(config.ExportShareCode());
            _presetFeedback = "当前配置分享码已复制到剪贴板";
        }

        ImGui.SetNextItemWidth(320f);
        ImGui.InputTextWithHint("##ShareCodeIn", "粘贴 SMSM1:... 分享码", ref _shareCodeInput, 4096);
        ImGui.SameLine();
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
            ImGui.TextColored(new Vector4(0.45f, 0.85f, 1.0f, 1.0f), _presetFeedback);

        if (config.SavedPresets.Count > 0)
        {
            string? toDelete = null;
            foreach (var (name, code) in config.SavedPresets)
            {
                if (ImGui.SmallButton($"应用##{name}"))
                {
                    if (_plugin.ApplyPresetShareCodeSmooth(code, out var msg))
                    {
                        _presetFeedback = $"正在应用 {name}（{msg}）";
                    }
                    else
                    {
                        _presetFeedback = msg;
                    }
                }
                ImGui.SameLine();
                if (ImGui.SmallButton($"删##{name}"))
                    toDelete = name;
                ImGui.SameLine();
                ImGui.TextUnformatted(name);
            }
            if (toDelete != null)
            {
                config.SavedPresets.Remove(toDelete);
                changed = true;
            }
        }

        prefChanged |= changed;
    }

    private void DrawLightingAtmoTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;

        // SSGI + SSAO
        if (ImGui.CollapsingHeader("实时全局光照与接触遮蔽（Compute SSGI / SSAO）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var ssgi = hook.Ssgi;
            var dutyPausedSsgi = config.EnableAutoProfiles && _plugin.CurrentSceneMode == SceneMode.Duty &&
                                 (config.AutoBypassInDuty || config.AutoDisableSsgiInDuty);
            if (_plugin.PerfGuardThrottled)
            {
                ImGui.TextColored(
                    new Vector4(1.0f, 0.68f, 0.25f, 1.0f),
                    $"已由帧率保护暂停（{_plugin.SmoothedFps:F0} < {config.PerfGuardMinFps:F0} FPS）— 可在「总览与预设」调低阈值或关闭保护");
            }
            else if (dutyPausedSsgi)
            {
                ImGui.TextColored(
                    new Vector4(1.0f, 0.78f, 0.35f, 1.0f),
                    "已由副本自动优化暂停（离开副本或在「总览与预设」取消勾选即可恢复）");
            }
            else if (!config.SsgiEnabled)
            {
                ImGui.TextDisabled("已手动关闭");
            }
            else
            {
                ImGui.TextDisabled(ssgi.HasCapturedGBuffer
                    ? $"运行中 ({ssgi.HalfWidth}x{ssgi.HalfHeight}, 调度 {ssgi.DispatchCount} 次 | {ssgi.CaptureInfo})"
                    : "等待 G-Buffer 捕获");
            }

            var ssgiOn = config.SsgiEnabled;
            if (ImGui.Checkbox("启用半分辨率 SSGI 间接光 + 接触 SSAO", ref ssgiOn))
            {
                config.SsgiEnabled = ssgiOn;
                changed = true;
            }

            ImGui.BeginDisabled(!config.SsgiEnabled);
            var bounce = config.SsgiBounceIntensity;
            if (ImGui.SliderFloat("间接光溢出强度 (GI)", ref bounce, 0f, 3.0f, "%.2f")) { config.SsgiBounceIntensity = bounce; changed = true; }
            var ao = config.SsgiAoIntensity;
            if (ImGui.SliderFloat("接触环境光遮蔽 (AO)", ref ao, 0f, 1.5f, "%.2f")) { config.SsgiAoIntensity = ao; changed = true; }
            var rad = config.SsgiRadiusPx;
            if (ImGui.SliderFloat("追踪半径 (px)", ref rad, 16f, 180f, "%.0f px")) { config.SsgiRadiusPx = rad; changed = true; }
            var maxD = config.SsgiMaxDistance;
            if (ImGui.SliderFloat("最大作用距离 (m)", ref maxD, 1.0f, 12.0f, "%.1f m")) { config.SsgiMaxDistance = maxD; changed = true; }
            var thick = config.SsgiThickness;
            if (ImGui.SliderFloat("深度厚度阈值 (m)", ref thick, 0.25f, 4.0f, "%.2f m")) { config.SsgiThickness = thick; changed = true; }
            var tempOn = config.SsgiTemporalEnabled;
            if (ImGui.Checkbox("启用时域重投影降噪（r15 优先用原生运动矢量，奔跑挥剑零拖影）", ref tempOn)) { config.SsgiTemporalEnabled = tempOn; changed = true; }
            if (config.SsgiTemporalEnabled)
            {
                ImGui.TextDisabled($"运动矢量：{ssgi.VelocityInfo}");
                var tb = config.SsgiTemporalBlend;
                if (ImGui.SliderFloat("时域混合强度", ref tb, 0.2f, 0.90f, "%.2f")) { config.SsgiTemporalBlend = tb; changed = true; }
            }
            ImGui.EndDisabled();

            ImGui.Spacing();
            var csOn = config.ContactShadowEnabled;
            if (ImGui.Checkbox("启用屏幕空间接触阴影（脚底/衣褶微阴影，防漂浮）", ref csOn)) { config.ContactShadowEnabled = csOn; changed = true; }
            if (config.ContactShadowEnabled)
            {
                var csi = config.ContactShadowIntensity;
                if (ImGui.SliderFloat("接触阴影强度", ref csi, 0f, 1.0f, "%.2f")) { config.ContactShadowIntensity = csi; changed = true; }
            }

            ImGui.Spacing();
            var ssssOn = config.SsssEnabled;
            if (ImGui.Checkbox("r14 皮肤次表面散射 (SSSS，基于游戏 t4 皮肤通道，不糊发丝睫毛)", ref ssssOn)) { config.SsssEnabled = ssssOn; changed = true; }
            if (config.SsssEnabled)
            {
                ImGui.TextDisabled(ssgi.HasMaterialBuffer
                    ? "材质通道就绪（t4.b 精准皮肤掩码 + t5 物理反照率）"
                    : "等待方向光 G-Buffer 材质捕获（未捕获时自动无损跳过）");
                var ssssInt = config.SsssIntensity;
                if (ImGui.SliderFloat("皮肤通透散射强度", ref ssssInt, 0f, 1.5f, "%.2f")) { config.SsssIntensity = ssssInt; changed = true; }
                var ssssRad = config.SsssRadius;
                if (ImGui.SliderFloat("皮肤散射柔光半径", ref ssssRad, 0.5f, 2.5f, "%.2fx")) { config.SsssRadius = ssssRad; changed = true; }
            }

            ImGui.Spacing();
            var maskOn = config.LocalMaskEnabled;
            if (ImGui.Checkbox("r14 人物/背景/天空 3D 局部曝光蒙版（逆光人像神器）", ref maskOn)) { config.LocalMaskEnabled = maskOn; changed = true; }
            if (config.LocalMaskEnabled)
            {
                var prevMask = _plugin.LocalMaskPreview;
                if (ImGui.Checkbox("叠加蒙版范围预览（绿=人物主体 / 蓝=背景 / 金=天空）", ref prevMask))
                {
                    _plugin.LocalMaskPreview = prevMask;
                    prefChanged = true;
                }
                ImGui.SameLine();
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
                ImGui.TextDisabled($"3D 球心锚点：{_plugin.StudioAnchorName}");
                var mr = config.LocalMaskRadius;
                if (ImGui.SliderFloat("主体球体半径 (m)", ref mr, 0.8f, 10f, "%.1f m")) { config.LocalMaskRadius = mr; changed = true; }
                var mf = config.LocalMaskFeather;
                if (ImGui.SliderFloat("边缘羽化过渡 (m)", ref mf, 0.2f, 5f, "%.1f m")) { config.LocalMaskFeather = mf; changed = true; }
                var se = config.LocalSubjectExposure;
                if (ImGui.SliderFloat("主体曝光 (EV)", ref se, -1.5f, 1.5f, "%+.2f EV")) { config.LocalSubjectExposure = se; changed = true; }
                var be = config.LocalBackgroundExposure;
                if (ImGui.SliderFloat("背景曝光 (EV)", ref be, -1.5f, 1.5f, "%+.2f EV")) { config.LocalBackgroundExposure = be; changed = true; }
                var ske = config.LocalSkyExposure;
                if (ImGui.SliderFloat("天空曝光 (EV)", ref ske, -1.5f, 1.5f, "%+.2f EV")) { config.LocalSkyExposure = ske; changed = true; }
            }

            ImGui.Spacing();
            var ombOn = config.ObjectMotionBlurEnabled;
            if (ImGui.Checkbox("r15 电影级逐物体运动模糊（仅模糊奔跑/挥剑物体，转镜头不晕 3D）", ref ombOn)) { config.ObjectMotionBlurEnabled = ombOn; changed = true; }
            if (config.ObjectMotionBlurEnabled)
            {
                ImGui.TextDisabled($"速度场源：{ssgi.VelocityInfo}");
                var ombStr = config.ObjectMotionBlurStrength;
                if (ImGui.SliderFloat("物体运动模糊强度", ref ombStr, 0.1f, 1.5f, "%.2f")) { config.ObjectMotionBlurStrength = ombStr; changed = true; }
            }
        }

        // 3D Virtual Studio Lighting (Soft Fill + Rim Light)
        if (ImGui.CollapsingHeader("3D 摄影棚虚拟补光灯与轮廓光（拯救死亡顶光）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var onlyGpose = config.StudioOnlyInGPose;
            if (ImGui.Checkbox("补光灯仅在 GPose 中生效", ref onlyGpose)) { config.StudioOnlyInGPose = onlyGpose; prefChanged = true; }

            var anchorIdx = Math.Clamp(config.StudioAnchorMode, 0, StudioAnchorLabels.Length - 1);
            if (ImGui.Combo("灯光绑定基准", ref anchorIdx, StudioAnchorLabels, StudioAnchorLabels.Length))
            {
                config.StudioAnchorMode = anchorIdx;
                prefChanged = true;
            }
            if (config.StudioAnchorMode != 0)
                ImGui.TextDisabled($"当前绑定物体：{_plugin.StudioAnchorName}（下方“距离”将以该物体为中心半径）");

            var fillOn = config.StudioFillEnabled;
            if (ImGui.Checkbox("正面柔光反光板（仅照近景人物）", ref fillOn)) { config.StudioFillEnabled = fillOn; changed = true; }
            if (config.StudioFillEnabled)
            {
                var fi = config.StudioFillIntensity;
                if (ImGui.SliderFloat("正面补光强度", ref fi, 0f, 2.0f, "%.2f")) { config.StudioFillIntensity = fi; changed = true; }
                var fc = config.StudioFillColor;
                if (ImGui.ColorEdit3("正面补光色温", ref fc)) { config.StudioFillColor = fc; changed = true; }
                var fd = config.StudioFillMaxDist;
                var fdLabel = config.StudioAnchorMode == 0 ? "正面补光距离 (m)" : "绑定物体补光半径 (m)";
                if (ImGui.SliderFloat(fdLabel, ref fd, 1.5f, 20f, "%.1f m")) { config.StudioFillMaxDist = fd; changed = true; }
            }

            ImGui.Spacing();
            var rimOn = config.StudioRimEnabled;
            if (ImGui.Checkbox("3D 电影轮廓光 (Rim Light)", ref rimOn)) { config.StudioRimEnabled = rimOn; changed = true; }
            if (config.StudioRimEnabled)
            {
                var rimMode = Math.Clamp(config.StudioRimDirMode, 0, StudioRimDirLabels.Length - 1);
                if (ImGui.Combo("轮廓光追踪模式", ref rimMode, StudioRimDirLabels, StudioRimDirLabels.Length))
                {
                    config.StudioRimDirMode = rimMode;
                    prefChanged = true;
                }
                var ri = config.StudioRimIntensity;
                if (ImGui.SliderFloat("轮廓光强度", ref ri, 0f, 3.0f, "%.2f")) { config.StudioRimIntensity = ri; changed = true; }
                var rp = config.StudioRimPower;
                if (ImGui.SliderFloat("边缘锐度", ref rp, 1.2f, 6.0f, "%.2f")) { config.StudioRimPower = rp; changed = true; }
                var ra = config.StudioRimAzimuthDeg;
                var raLabel = config.StudioRimDirMode == 2 ? "太阳/月光方向偏移 (°)" : "轮廓光方向角 (°)";
                if (ImGui.SliderFloat(raLabel, ref ra, -180f, 180f, "%.0f°")) { config.StudioRimAzimuthDeg = ra; changed = true; }
                var rc = config.StudioRimColor;
                if (ImGui.ColorEdit3("轮廓光颜色", ref rc)) { config.StudioRimColor = rc; changed = true; }
                var rd = config.StudioRimMaxDist;
                var rdLabel = config.StudioAnchorMode == 0 ? "轮廓光距离 (m)" : "绑定物体轮廓半径 (m)";
                if (ImGui.SliderFloat(rdLabel, ref rd, 1.5f, 20f, "%.1f m")) { config.StudioRimMaxDist = rd; changed = true; }
            }

            ImGui.Spacing();
            var rigOn = config.StudioRigEnabled;
            if (ImGui.Checkbox("启用 3 盏独立 3D 摄影棚虚拟灯（突破游戏 3 灯上限）", ref rigOn)) { config.StudioRigEnabled = rigOn; changed = true; }
            if (config.StudioRigEnabled)
            {
                var gizmo = config.ShowLightGizmo;
                if (ImGui.Checkbox("在画面上显示可拖拽 3D 灯光控制点 (L1 / L2 / L3)", ref gizmo)) { config.ShowLightGizmo = gizmo; prefChanged = true; }
                ImGui.TextDisabled($"围绕目标：{_plugin.StudioAnchorName}（勾选上方后可直接用鼠标在画面上拖动 L1/L2/L3）");

                changed |= DrawRigLightRow("L1 主灯", config, 0);
                changed |= DrawRigLightRow("L2 辅灯", config, 1);
                changed |= DrawRigLightRow("L3 背灯", config, 2);
            }
        }

        // 3D Volumetric God Rays
        if (ImGui.CollapsingHeader("真 3D 体积光 / 丁达尔光柱（Compute God Rays）"))
        {
            var grOn = config.GodRayEnabled;
            if (ImGui.Checkbox("启用深度遮挡 3D 太阳光柱（穿过树叶/建筑缝隙，不透穿人物）", ref grOn)) { config.GodRayEnabled = grOn; changed = true; }
            if (config.GodRayEnabled)
            {
                ImGui.TextDisabled(hook.Ssgi.HasLightSnapshot
                    ? $"太阳源锁定：已直连游戏实时平行光 (DX11 Light CB) | 当前天气：{_plugin.CurrentWeatherName} | 天气透光率：{_plugin.LiveGodRayWeatherFactor * 100f:F0}%"
                    : $"太阳屏幕可见度：{_plugin.SunVisibility * 100f:F0}% | 当前天气：{_plugin.CurrentWeatherName} | 天气透光率：{_plugin.LiveGodRayWeatherFactor * 100f:F0}%");
                ImGui.TextDisabled("自动识别天气与太阳高度：晴朗/碧空全开，阴云/薄雾柔化，雨雪/风暴与日落后自动关闭，并随实时天空色温着色。");
                var gri = config.GodRayIntensity;
                if (ImGui.SliderFloat("体积光柱强度", ref gri, 0f, 1.5f, "%.2f")) { config.GodRayIntensity = gri; changed = true; }
                var grc = config.GodRayColor;
                if (ImGui.ColorEdit3("体积光柱色泽", ref grc)) { config.GodRayColor = grc; changed = true; }
            }
        }

        // 3D Depth Atmosphere Fog & r16 3D Froxel Volumetric Fog
        if (ImGui.CollapsingHeader("3D 深度大气雾 / r16 Froxel 3D 体素体积雾"))
        {
            var froxelOn = config.FroxelFogEnabled;
            if (ImGui.Checkbox("r16 启用 160×90×64 3D Froxel 体素体积雾（太阳散射 + 三盏摄影灯立体光晕）", ref froxelOn)) { config.FroxelFogEnabled = froxelOn; changed = true; }
            if (config.FroxelFogEnabled)
            {
                var fxd = config.FroxelDensity;
                if (ImGui.SliderFloat("体素雾浓度", ref fxd, 0.05f, 1.5f, "%.2f")) { config.FroxelDensity = fxd; changed = true; }
                var fxa = config.FroxelAnisotropy;
                if (ImGui.SliderFloat("太阳前向散射锐度 (Mie)", ref fxa, 0.10f, 0.88f, "%.2f")) { config.FroxelAnisotropy = fxa; changed = true; }
                var fxl = config.FroxelLightScatter;
                if (ImGui.SliderFloat("光源体素散射强度 (太阳+L1~L3)", ref fxl, 0f, 2.0f, "%.2f")) { config.FroxelLightScatter = fxl; changed = true; }
                var fxn = config.FroxelNoiseFlow;
                if (ImGui.SliderFloat("流动云雾 3D 扰动", ref fxn, 0f, 1.0f, "%.2f")) { config.FroxelNoiseFlow = fxn; changed = true; }
            }

            var fogOn = config.FogEnabled;
            if (ImGui.Checkbox("启用基础 3D 深度高度雾（副本/降档时自动作为体素雾回退）", ref fogOn)) { config.FogEnabled = fogOn; changed = true; }
            if (config.FogEnabled || config.FroxelFogEnabled)
            {
                var fogAdapt = config.FogAutoAdaptEnabled;
                if (ImGui.Checkbox("r17 雾色与浓度随 ET 昼夜/天气自适应（晴天轻透，雨雪/薄雾加重，黄昏贴合霞光）", ref fogAdapt)) { config.FogAutoAdaptEnabled = fogAdapt; changed = true; }
                if (config.FogAutoAdaptEnabled)
                {
                    var atFog = _plugin.CurrentAdaptiveTone;
                    ImGui.TextDisabled($"当前自适应雾效：{atFog.MoodLabel} | 天气浓度倍率：{atFog.FogDensityScale * 100f:F0}%（晴天轻透防发灰）");
                }
                if (ImGui.SmallButton("清晨薄雾"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.76f, 0.78f, 0.90f);
                    config.FogDensity = 0.08f;
                    config.FogStartDist = 26f;
                    config.FogMaxOpacity = 0.16f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("黄昏霞光"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.86f, 0.64f, 0.66f);
                    config.FogDensity = 0.08f;
                    config.FogStartDist = 28f;
                    config.FogMaxOpacity = 0.16f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }
                ImGui.SameLine();
                if (ImGui.SmallButton("幽蓝夜雾"))
                {
                    var before = config.CloneVisualSnapshot();
                    config.FogColor = new Vector3(0.18f, 0.28f, 0.48f);
                    config.FogDensity = 0.18f;
                    config.FogStartDist = 18f;
                    config.FogMaxOpacity = 0.32f;
                    if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
                }

                var fd = config.FogDensity;
                if (ImGui.SliderFloat("雾气浓度", ref fd, 0f, 1.0f, "%.2f")) { config.FogDensity = fd; changed = true; }
                var fs = config.FogStartDist;
                if (ImGui.SliderFloat("起雾距离 (m)", ref fs, 0f, 50f, "%.1f m")) { config.FogStartDist = fs; changed = true; }
                var fm = config.FogMaxOpacity;
                if (ImGui.SliderFloat("最大不透明度", ref fm, 0f, 0.85f, "%.2f")) { config.FogMaxOpacity = fm; changed = true; }
                var fh = config.FogHeightFalloff;
                if (ImGui.SliderFloat("高度衰减", ref fh, 0f, 1.0f, "%.2f")) { config.FogHeightFalloff = fh; changed = true; }
                var fc = config.FogColor;
                if (ImGui.ColorEdit3("雾气颜色", ref fc)) { config.FogColor = fc; changed = true; }
            }
        }

        // Compute SSR & Material-Aware / Rain Wet Reflections
        if (ImGui.CollapsingHeader("材质感知反射与雨天湿润（r14 Compute SSR + G-Buffer t4）"))
        {
            if (_plugin.PerfGuardThrottled)
                ImGui.TextColored(new Vector4(1.0f, 0.68f, 0.25f, 1.0f), "已由帧率保护自动暂停 SSR");
            else if (_plugin.CurrentSceneMode == SceneMode.Duty && config.EnableAutoProfiles && (config.AutoDisableSsgiInDuty || config.AutoBypassInDuty))
                ImGui.TextColored(new Vector4(1.0f, 0.78f, 0.35f, 1.0f), "副本模式下已按设置自动暂停 SSR 以保障帧率");
            ImGui.TextDisabled($"当前天气：{_plugin.CurrentWeatherName} | 实时降雨：{_plugin.LiveRainPrecipitation * 100f:F0}% | 地面湿润：{_plugin.LiveRainWetness * 100f:F0}% | 材质通道：{(hook.Ssgi.HasMaterialBuffer ? "已就绪 (t4/t5)" : "回退法线")} | SSR 调度：{hook.Ssgi.SsrDispatchCount} 次");
            var ssrOn = config.SsrEnabled;
            if (ImGui.Checkbox("启用半分辨率 Compute SSR 屏幕空间反射", ref ssrOn)) { config.SsrEnabled = ssrOn; changed = true; }
            if (config.SsrEnabled)
            {
                var matAware = config.SsrMaterialAware;
                if (ImGui.Checkbox("r14 材质感知反射（晴天金属/大理石反光，雨天拒绝草地/皮肤且感知屋檐）", ref matAware)) { config.SsrMaterialAware = matAware; changed = true; }
                if (config.SsrMaterialAware)
                {
                    var dryStr = config.SsrDryStrength;
                    if (ImGui.SliderFloat("晴天光滑/金属材质反射强度", ref dryStr, 0f, 1.5f, "%.2f")) { config.SsrDryStrength = dryStr; changed = true; }
                }
                var ssrTemp = config.SsrTemporalEnabled;
                if (ImGui.Checkbox("r15 时域 SSR 降噪（运动矢量重投影，反射丝滑零闪烁）", ref ssrTemp)) { config.SsrTemporalEnabled = ssrTemp; changed = true; }
                if (config.SsrTemporalEnabled)
                {
                    var ssrTb = config.SsrTemporalBlend;
                    if (ImGui.SliderFloat("SSR 时域平滑度", ref ssrTb, 0.2f, 0.90f, "%.2f")) { config.SsrTemporalBlend = ssrTb; changed = true; }
                }
                var autoRain = config.SsrAutoRainWetness;
                if (ImGui.Checkbox("雨天自动湿润地面（晴天自动变干）", ref autoRain)) { config.SsrAutoRainWetness = autoRain; changed = true; }
                var groundOnly = config.SsrGroundOnly;
                if (ImGui.Checkbox("仅作用于地面/石板/屋顶（防角色皮肤反光）", ref groundOnly)) { config.SsrGroundOnly = groundOnly; changed = true; }

                var manualWet = config.SsrManualWetness;
                if (ImGui.SliderFloat("手动强制湿润预览（晴天可测试）", ref manualWet, 0f, 1.0f, "%.2f")) { config.SsrManualWetness = manualWet; changed = true; }
                var str = config.SsrStrength;
                if (ImGui.SliderFloat("反射亮度强度", ref str, 0f, 1.5f, "%.2f")) { config.SsrStrength = str; changed = true; }
                var maxD = config.SsrMaxDistance;
                if (ImGui.SliderFloat("追踪距离 (m)", ref maxD, 6f, 35f, "%.1f m")) { config.SsrMaxDistance = maxD; changed = true; }
                var thick = config.SsrThickness;
                if (ImGui.SliderFloat("命中厚度 (m)", ref thick, 0.25f, 2.0f, "%.2f m")) { config.SsrThickness = thick; changed = true; }
                var fp = config.SsrFresnelPower;
                if (ImGui.SliderFloat("菲涅尔掠角锐度", ref fp, 1.5f, 5.5f, "%.1f")) { config.SsrFresnelPower = fp; changed = true; }

                ImGui.Spacing();
                var ripOn = config.RainRipplesEnabled;
                if (ImGui.Checkbox("r16 动态雨滴水洼涟漪（含檐下溅水增强，屋檐内自动停止）", ref ripOn)) { config.RainRipplesEnabled = ripOn; changed = true; }
                if (config.RainRipplesEnabled)
                {
                    var ripStr = config.RainRippleStrength;
                    if (ImGui.SliderFloat("雨滴涟漪强度", ref ripStr, 0.1f, 1.5f, "%.2f")) { config.RainRippleStrength = ripStr; changed = true; }
                }
            }

            ImGui.Spacing();
            var lensOn = config.LensRaindropsEnabled;
            if (ImGui.Checkbox("r16 屋檐感知镜头滑落雨滴（直连 FF14 3D 顶视屋顶图，进屋/屋檐下秒停）", ref lensOn)) { config.LensRaindropsEnabled = lensOn; changed = true; }
            if (config.LensRaindropsEnabled)
            {
                ImGui.TextDisabled($"3D 屋顶图：{hook.Ssgi.RoofMapInfo}");
                var lensStr = config.LensRaindropStrength;
                if (ImGui.SliderFloat("镜头雨滴折射强度", ref lensStr, 0.1f, 1.5f, "%.2f")) { config.LensRaindropStrength = lensStr; changed = true; }
            }
        }

        // r17 4-Pillar Hardware-Masked Physical Thin Snow
        if (ImGui.CollapsingHeader("r17 物理薄雪积雪（四支柱硬件遮罩：屋顶图 + 环境材质位 + 水面深度 + 坡度）"))
        {
            if (_plugin.PerfGuardThrottled)
                ImGui.TextColored(new Vector4(1.0f, 0.68f, 0.25f, 1.0f), "已由帧率保护自动暂停薄雪着色");
            else if (_plugin.CurrentSceneMode == SceneMode.Duty && config.EnableAutoProfiles && (config.AutoDisableSsgiInDuty || config.AutoBypassInDuty))
                ImGui.TextColored(new Vector4(1.0f, 0.78f, 0.35f, 1.0f), "副本模式下已按设置自动暂停薄雪以保障帧率");

            var snowDiag = hook.Ssgi.LastSnowMaskDiagnostic;
            ImGui.TextDisabled($"当前天气：{_plugin.CurrentWeatherName} | 实时积雪：{_plugin.LiveSnowCoverage * 100f:F0}% | 遮罩状态：{snowDiag.FormatStatusText()}");
            ImGui.TextDisabled(hook.Ssgi.RoofTemporalDiagInfo);
            ImGui.TextDisabled("说明：仅在露天环境平面薄覆，自动排除人物/NPC、河面水面与房檐室内；晴天零深度拷贝、零额外显存。");

            var autoSnow = config.AutoSnowAccumulationEnabled;
            if (ImGui.Checkbox("下雪 / 暴雪天气自动平滑积雪（停雪自动融化）", ref autoSnow)) { config.AutoSnowAccumulationEnabled = autoSnow; changed = true; }

            var snowStr = config.SnowAccumulationStrength;
            if (ImGui.SliderFloat("薄雪覆盖强度", ref snowStr, 0f, 1.5f, "%.2f")) { config.SnowAccumulationStrength = snowStr; changed = true; }

            var sparkle = config.SnowSparkleIntensity;
            if (ImGui.SliderFloat("近景冰晶微闪强度", ref sparkle, 0f, 1.0f, "%.2f")) { config.SnowSparkleIntensity = sparkle; changed = true; }

            var manualSnow = config.ManualSnowCoverage;
            if (ImGui.SliderFloat("手动强制积雪预览（晴天 / GPose 可测）", ref manualSnow, 0f, 1.0f, "%.2f")) { config.ManualSnowCoverage = manualSnow; changed = true; }
        }

        visualChanged |= changed;
    }

    private void DrawCinemaDofTab(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;

        ImGui.TextDisabled($"建议在 GPose 中关闭游戏自带景深 | Compute DoF 调度：{hook.Ssgi.DofDispatchCount} 次");
        var dofOn = config.ComputeDofEnabled;
        if (ImGui.Checkbox("启用 SMSM 自研电影物理景深（64-tap + 5x5 奶油滤波）", ref dofOn)) { config.ComputeDofEnabled = dofOn; changed = true; }

        ImGui.BeginDisabled(!config.ComputeDofEnabled);

        var onlyGpose = config.ComputeDofOnlyInGPose;
        if (ImGui.Checkbox("仅在 GPose 摄影模式下生效", ref onlyGpose)) { config.ComputeDofOnlyInGPose = onlyGpose; prefChanged = true; }

        var trackTarget = config.ComputeDofTrackTarget;
        if (ImGui.Checkbox("人物/目标实时锁焦（转镜头不脱焦，无目标时锁自己）", ref trackTarget))
        {
            config.ComputeDofTrackTarget = trackTarget;
            prefChanged = true;
        }
        if (config.ComputeDofTrackTarget)
        {
            var distStr = _plugin.TrackedTargetDistance.HasValue ? $"{_plugin.TrackedTargetDistance.Value:F2} m" : "计算中";
            ImGui.TextDisabled($"当前锁定：{_plugin.TrackedTargetName}（距离 {distStr}）");
        }
        else
        {
            var autoFocus = config.ComputeDofAutoFocus;
            if (ImGui.Checkbox("自动对焦（锁定选定焦点深度）", ref autoFocus)) { config.ComputeDofAutoFocus = autoFocus; changed = true; }
            ImGui.SameLine();
            if (ImGui.Button(_plugin.IsPickingFocusPoint ? "点击画面中..." : "点击画面选焦点"))
                _plugin.IsPickingFocusPoint = !_plugin.IsPickingFocusPoint;
            ImGui.SameLine();
            if (ImGui.SmallButton("回中心"))
            {
                if (config.ComputeDofFocusX != 0.5f || config.ComputeDofFocusY != 0.5f)
                {
                    config.ComputeDofFocusX = 0.5f;
                    config.ComputeDofFocusY = 0.5f;
                    changed = true;
                }
            }
            ImGui.TextDisabled($"当前对焦点：({config.ComputeDofFocusX:F2}, {config.ComputeDofFocusY:F2})");

            if (!config.ComputeDofAutoFocus)
            {
                var focusDist = config.ComputeDofFocusDistance;
                if (ImGui.SliderFloat("手动对焦距离 (m)", ref focusDist, 0.5f, 40f, "%.2f m")) { config.ComputeDofFocusDistance = focusDist; changed = true; }
            }
        }

        var aperture = config.ComputeDofApertureScale;
        if (ImGui.SliderFloat("虚化强度（光圈效果）", ref aperture, 4f, 65f, "%.1f")) { config.ComputeDofApertureScale = aperture; changed = true; }
        var maxRad = config.ComputeDofMaxRadiusPx;
        if (ImGui.SliderFloat("最大散景光斑半径 (px)", ref maxRad, 8f, 42f, "%.0f px")) { config.ComputeDofMaxRadiusPx = maxRad; changed = true; }

        if (ImGui.SmallButton("自然日常 (f/2.0)"))
        {
            var before = config.CloneVisualSnapshot();
            config.BokehBlades = 0; config.ComputeDofApertureScale = 16f; config.ComputeDofMaxRadiusPx = 15f;
            config.BokehHighlightBoost = 10f; config.BokehCatsEye = 0.25f; config.BokehRimBubble = 0.10f; config.BokehChromaticAberration = 0.08f;
            if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("六边形电影镜"))
        {
            var before = config.CloneVisualSnapshot();
            config.BokehBlades = 6; config.BokehRotationDeg = 15f; config.ComputeDofApertureScale = 28f; config.ComputeDofMaxRadiusPx = 24f;
            config.BokehHighlightBoost = 16f; config.BokehCatsEye = 0.50f; config.BokehRimBubble = 0.30f; config.BokehChromaticAberration = 0.20f;
            if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("复古泡泡散景"))
        {
            var before = config.CloneVisualSnapshot();
            config.BokehBlades = 0; config.BokehRotationDeg = 0f; config.ComputeDofApertureScale = 30f; config.ComputeDofMaxRadiusPx = 26f;
            config.BokehHighlightBoost = 18f; config.BokehCatsEye = 0.45f; config.BokehRimBubble = 0.85f; config.BokehChromaticAberration = 0.25f;
            if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
        }

        var bladeIdx = Array.IndexOf(BladeValues, config.BokehBlades);
        if (bladeIdx < 0) bladeIdx = 0;
        if (ImGui.Combo("光圈形状", ref bladeIdx, BladeLabels, BladeLabels.Length)) { config.BokehBlades = BladeValues[bladeIdx]; changed = true; }

        var rot = config.BokehRotationDeg;
        if (ImGui.SliderFloat("光圈旋转角 (°)", ref rot, 0f, 90f, "%.0f°")) { config.BokehRotationDeg = rot; changed = true; }
        var boost = config.BokehHighlightBoost;
        if (ImGui.SliderFloat("高光光斑亮度", ref boost, 0f, 30f, "%.1f")) { config.BokehHighlightBoost = boost; changed = true; }
        var catsEye = config.BokehCatsEye;
        if (ImGui.SliderFloat("边缘猫眼口径蚀", ref catsEye, 0f, 1f, "%.2f")) { config.BokehCatsEye = catsEye; changed = true; }
        var rim = config.BokehRimBubble;
        if (ImGui.SliderFloat("泡泡散景亮边", ref rim, 0f, 1f, "%.2f")) { config.BokehRimBubble = rim; changed = true; }
        var ca = config.BokehChromaticAberration;
        if (ImGui.SliderFloat("焦外光学色散", ref ca, 0f, 1f, "%.2f")) { config.BokehChromaticAberration = ca; changed = true; }

        ImGui.EndDisabled();
        visualChanged |= changed;
    }

    private void DrawBloomFilmTab(Configuration config, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;

        if (ImGui.CollapsingHeader("原生核心画质（r11.1 基础项）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var toneIdx = (int)config.TonePreset;
            if (ImGui.Combo("色调映射", ref toneIdx, ToneLabels, ToneLabels.Length)) { config.TonePreset = (TonePreset)toneIdx; changed = true; }
            var dither = config.DitherEnabled;
            if (ImGui.Checkbox("去色带抖动", ref dither)) { config.DitherEnabled = dither; changed = true; }
            ImGui.SameLine();
            var radial = config.RadialSmsmEnabled;
            if (ImGui.Checkbox("太阳光束增强", ref radial)) { config.RadialSmsmEnabled = radial; changed = true; }
            ImGui.SameLine();
            var ns = config.NormalShadowEnabled;
            if (ImGui.Checkbox("法线细节阴影", ref ns)) { config.NormalShadowEnabled = ns; changed = true; }

            var sharpenIdx = (int)config.SharpenLevel;
            if (ImGui.Combo("自适应锐化", ref sharpenIdx, SharpenLabels, SharpenLabels.Length)) { config.SharpenLevel = (SharpenLevel)sharpenIdx; changed = true; }
            var bokehIdx = (int)config.BokehLevel;
            if (ImGui.Combo("原版 GPose 散景增强 (D1)", ref bokehIdx, BokehLabels, BokehLabels.Length)) { config.BokehLevel = (BokehLevel)bokehIdx; changed = true; }
        }

        if (ImGui.CollapsingHeader("物理电影 Bloom 与宽银幕光晕（不糊 UI）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var bloomOn = config.BloomEnabled;
            if (ImGui.Checkbox("启用物理电影 Bloom / 横向拉丝光晕", ref bloomOn)) { config.BloomEnabled = bloomOn; changed = true; }

            if (ImGui.SmallButton("日常通透柔光"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.28f; config.BloomThreshold = 1.35f;
                config.BloomRadius = 1.6f; config.AnamorphicStrength = 0.0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("梦幻仙气柔焦"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.62f; config.BloomThreshold = 0.95f;
                config.BloomRadius = 2.3f; config.AnamorphicStrength = 0.0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("宽银幕拉丝"))
            {
                var before = config.CloneVisualSnapshot();
                config.BloomEnabled = true; config.BloomIntensity = 0.35f; config.BloomThreshold = 1.15f;
                config.BloomRadius = 1.9f; config.AnamorphicStrength = 0.55f;
                config.AnamorphicTint = new Vector3(0.58f, 0.82f, 1.0f);
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("关##BloomOff"))
            {
                if (config.BloomEnabled)
                {
                    config.BloomEnabled = false;
                    changed = true;
                }
            }

            ImGui.BeginDisabled(!config.BloomEnabled);
            var bi = config.BloomIntensity;
            if (ImGui.SliderFloat("柔光 Bloom 强度", ref bi, 0f, 2.0f, "%.2f")) { config.BloomIntensity = bi; changed = true; }
            var bt = config.BloomThreshold;
            if (ImGui.SliderFloat("高光提取阈值", ref bt, 0.3f, 3.0f, "%.2f")) { config.BloomThreshold = bt; changed = true; }
            var br = config.BloomRadius;
            if (ImGui.SliderFloat("扩散半径", ref br, 0.6f, 3.5f, "%.2fx")) { config.BloomRadius = br; changed = true; }
            var ana = config.AnamorphicStrength;
            if (ImGui.SliderFloat("宽银幕横向拉丝光晕", ref ana, 0f, 2.0f, "%.2f")) { config.AnamorphicStrength = ana; changed = true; }
            var at = config.AnamorphicTint;
            if (ImGui.ColorEdit3("拉丝光晕色泽", ref at)) { config.AnamorphicTint = at; changed = true; }
            var hal = config.HalationStrength;
            if (ImGui.SliderFloat("35mm 胶片红晕 (Film Halation)", ref hal, 0f, 1.5f, "%.2f")) { config.HalationStrength = hal; changed = true; }
            ImGui.EndDisabled();
        }

        if (ImGui.CollapsingHeader("电影调色套件（一键预设 / 白平衡 / 分离色调 / 胶片）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.SmallButton("原味重置"))
            {
                var before = config.CloneVisualSnapshot();
                config.ColorTemp = 0f; config.ColorTint = 0f; config.Saturation = 1f;
                config.Contrast = 1f; config.Vignette = 0f; config.FilmGrain = 0f; config.SplitStrength = 0f;
                if (!Configuration.AreVisualParametersEqual(before, config)) changed = true;
            }
            ImGui.SameLine();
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
            ImGui.SameLine();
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
            ImGui.SameLine();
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
            ImGui.SameLine();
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
            ImGui.SameLine();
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
            var adaptTone = config.AdaptiveToneEnabled;
            if (ImGui.Checkbox("r17 自适应氛围色调（随 ET 昼夜与晴/阴/雨/雪平滑微调，不改写下方滑块）", ref adaptTone)) { config.AdaptiveToneEnabled = adaptTone; changed = true; }
            if (config.AdaptiveToneEnabled)
            {
                var at = _plugin.CurrentAdaptiveTone;
                ImGui.TextDisabled($"当前氛围：{at.MoodLabel}（色温 {at.TempOffset:+0.00;-0.00;0.00} | 饱和 {at.SatOffset:+0.00;-0.00;0.00} | 对比 {at.ContrastOffset:+0.00;-0.00;0.00} | 分离色调 +{at.SplitBoost:F2}）");
                if (config.EnableEnvAutoPresets)
                    ImGui.TextColored(new Vector4(1.0f, 0.78f, 0.35f, 1.0f), "提示：你同时开启了四时自动切预设，可将融合强度调低避免叠加过重");
                var adaptStr = config.AdaptiveToneStrength;
                if (ImGui.SliderFloat("自适应色调融合强度", ref adaptStr, 0f, 1.5f, "%.2f")) { config.AdaptiveToneStrength = adaptStr; changed = true; }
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
            if (ImGui.SliderFloat("高光/阴影分离色调强度", ref split, 0f, 1.0f, "%.2f")) { config.SplitStrength = split; changed = true; }
            if (config.SplitStrength > 0.001f)
            {
                var st = config.ShadowTint;
                if (ImGui.ColorEdit3("阴影染色", ref st)) { config.ShadowTint = st; changed = true; }
                var ht = config.HighlightTint;
                if (ImGui.ColorEdit3("高光染色", ref ht)) { config.HighlightTint = ht; changed = true; }
            }
        }

        if (ImGui.CollapsingHeader("3D .cube LUT 电影滤镜（内置 6 套精选 + 自定义 .cube 导入）"))
        {
            var ssgi = _plugin.ShaderHook.Ssgi;
            ImGui.TextDisabled($"当前 LUT：{ssgi.LoadedLutName}");

            var lutOn = config.LutEnabled;
            if (ImGui.Checkbox("启用 3D LUT 调色（跑在 UI 之前，不染脏界面）", ref lutOn)) { config.LutEnabled = lutOn; changed = true; }

            var builtInIdx = Math.Clamp(config.BuiltInLutIndex, 0, CubeLutLoader.BuiltInLutNames.Length - 1);
            if (ImGui.Combo("精选内置电影 LUT", ref builtInIdx, CubeLutLoader.BuiltInLutNames, CubeLutLoader.BuiltInLutNames.Length))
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
                ImGui.SameLine();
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
                ImGui.SameLine();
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
                ImGui.TextColored(new Vector4(0.45f, 0.85f, 1.0f, 1.0f), _lutFeedback);

            var lutInt = config.LutIntensity;
            if (ImGui.SliderFloat("LUT 混合强度", ref lutInt, 0f, 1f, "%.2f")) { config.LutIntensity = lutInt; changed = true; }
        }

        visualChanged |= changed;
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
            ImGui.SameLine();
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

    private void DrawDiagnosticsTab(Configuration config, Dx11ShaderHook hook, ref bool prefChanged)
    {
        var changed = false;

        var dbgIdx = Math.Clamp(config.SsgiDebugMode, 0, SsgiDebugLabels.Length - 1);
        if (ImGui.Combo("SSGI / SSR / G-Buffer 调试视图", ref dbgIdx, SsgiDebugLabels, SsgiDebugLabels.Length))
        {
            config.SsgiDebugMode = dbgIdx;
            changed = true;
        }
        if (config.SsgiDebugMode is >= 5 and <= 9)
        {
            var ch = Math.Clamp(_plugin.ProbeChannelMode, 0, ProbeChannelLabels.Length - 1);
            ImGui.TextDisabled("r14 探测通道过滤：");
            for (var c = 0; c < ProbeChannelLabels.Length; c++)
            {
                ImGui.SameLine();
                var selected = ch == c;
                if (selected)
                    ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.24f, 0.56f, 0.85f, 1.0f));
                if (ImGui.SmallButton($"{ProbeChannelLabels[c]}##ProbeCh{c}"))
                {
                    _plugin.ProbeChannelMode = c;
                    changed = true;
                }
                if (selected)
                    ImGui.PopStyleColor();
            }
        }
        if (config.SsgiDebugMode is >= 1 and <= 3)
        {
            var dutyPausedDebug = _plugin.CurrentSceneMode == SceneMode.Duty &&
                                  (config.SsgiDebugMode == 3 ||
                                   (config.EnableAutoProfiles && (config.AutoBypassInDuty || config.AutoDisableSsgiInDuty)));
            if (_plugin.PerfGuardThrottled)
            {
                ImGui.TextColored(
                    new Vector4(1.0f, 0.68f, 0.25f, 1.0f),
                    "提示：帧率保护已暂停 SSGI / SSR，此时调试视图显示全黑 (GI/SSR) 或全白 (AO) 属正常现象");
            }
            else if (dutyPausedDebug)
            {
                ImGui.TextColored(
                    new Vector4(1.0f, 0.78f, 0.35f, 1.0f),
                    "提示：当前处于副本模式，SSGI / SSR 已暂停，调试视图显示全黑/全白属正常现象");
            }
        }

        var showLabel = config.ShowCompareLabel;
        if (ImGui.Checkbox("显示左上角状态标签 (A D S R B N)", ref showLabel)) { config.ShowCompareLabel = showLabel; changed = true; }

        ImGui.SameLine();
        if (ImGui.Button("重新扫描 Shader"))
            _plugin.RescanShaders();
        ImGui.SameLine();
        if (ImGui.Button("清零计数"))
            hook.ResetHitCounters();

        var scan = _plugin.Scanner.LastSummary;
        ImGui.TextDisabled($"扫描：资源 {scan.ResourcesVisited}（ShCd={scan.ShcdVisited}, ShPk={scan.ShpkVisited}），命中 {scan.MatchedShaders}");
        ImGui.TextDisabled($"G-Buffer：{hook.Ssgi.CaptureInfo} | ToneExec：Imm={hook.ToneExecImmCount} Def={hook.ToneExecDefCount}");
        ImGui.TextDisabled($"r15 Motion Vector：{hook.Ssgi.VelocityInfo}");
        ImGui.TextDisabled($"r16/r17 3D 屋顶图：{hook.Ssgi.RoofMapInfo} | 缺帧：{hook.Ssgi.RoofMissedFrames} | 地图：{_plugin.CurrentZoneName} (#{_plugin.CurrentTerritoryId}) | 天气：{_plugin.CurrentWeatherName} (#{_plugin.CurrentWeatherId})");
        ImGui.TextDisabled($"r17 {hook.Ssgi.RoofTemporalDiagInfo}");
        var snowDiag = hook.Ssgi.LastSnowMaskDiagnostic;
        ImGui.TextDisabled($"r17 水面快照：{hook.Ssgi.DepthWithWaterInfo} | 覆雪输入状态：{snowDiag.FormatStatusText()}");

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
                ImGui.TextDisabled(slot.Spec.HashHex);
                ImGui.TableNextColumn();
                if (slot.LastOriginalPointer != 0)
                    ImGui.TextColored(new Vector4(0.35f, 0.90f, 0.45f, 1.0f), slot.DiscoverySource);
                else
                    ImGui.TextDisabled("等待加载");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(slot.HitCount.ToString());
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("r14 G-Buffer 材质槽位只读探测（directionallighting t0~t11）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.SmallButton("复制探测报告"))
            {
                ImGui.SetClipboardText(hook.Ssgi.FormatGBufferSlotReport());
                _probeCopyFeedback = "已复制 t0~t11 探测报告到剪贴板";
            }
            if (!string.IsNullOrEmpty(_probeCopyFeedback))
            {
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.45f, 0.90f, 0.55f, 1.0f), _probeCopyFeedback);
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
                        ImGui.TextDisabled("未绑定");
                    ImGui.TableNextColumn();
                    if (s.IsBound && s.MatchesFullRes)
                        ImGui.TextColored(new Vector4(0.35f, 0.90f, 0.45f, 1.0f), "全屏");
                    else if (s.IsBound)
                        ImGui.TextDisabled("非全屏");
                    else
                        ImGui.TextDisabled("-");
                }

                ImGui.EndTable();
            }
        }

        ImGui.Spacing();
        var motionHits = _plugin.Scanner.MotionProbeHits;
        if (ImGui.CollapsingHeader($"r15 Motion Vector / 后处理着色器只读探测（命中 {motionHits.Count} 项）"))
        {
            if (ImGui.SmallButton("复制 r15 探测报告"))
            {
                ImGui.SetClipboardText(_plugin.Scanner.FormatMotionProbeReport());
                _motionProbeCopyFeedback = $"已复制 {motionHits.Count} 条 r15 着色器绑定报告到剪贴板";
            }
            if (!string.IsNullOrEmpty(_motionProbeCopyFeedback))
            {
                ImGui.SameLine();
                ImGui.TextColored(new Vector4(0.45f, 0.90f, 0.55f, 1.0f), _motionProbeCopyFeedback);
            }

            if (ImGui.BeginTable("##SmsmMotionProbeTable", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY, new Vector2(0, 210f)))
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
                        ImGui.TextColored(new Vector4(0.45f, 0.95f, 0.65f, 1.0f), $"[VEL] {hit.Path}");
                    else
                        ImGui.TextUnformatted(hit.Path);
                    ImGui.TableNextColumn();
                    ImGui.TextDisabled(hit.HashHex);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(hit.BindingsSummary);
                }

                ImGui.EndTable();
            }
        }

        ImGui.Spacing();
        var diagBokeh = config.DiagnosticBokehPurple;
        if (ImGui.Checkbox("诊断：原版 GPose 景深染紫", ref diagBokeh)) { config.DiagnosticBokehPurple = diagBokeh; changed = true; }
        var diagSun = config.DiagnosticStripDirectSun;
        if (ImGui.Checkbox("诊断：去除太阳直射光", ref diagSun)) { config.DiagnosticStripDirectSun = diagSun; changed = true; }
        var pathFallback = config.AllowPathSignatureFallback;
        if (ImGui.Checkbox("大版本更新容灾：哈希失配时允许按 Shader 路径自动回退", ref pathFallback))
        {
            config.AllowPathSignatureFallback = pathFallback;
            changed = true;
        }

        prefChanged |= changed;
    }
}
