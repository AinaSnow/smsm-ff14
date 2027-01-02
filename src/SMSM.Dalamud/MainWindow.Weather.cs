using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SMSM.Dalamud;

/// <summary>
/// Weather &amp; Rain Lab UI partial class split out of MainWindow.cs (Phase 1+2).
/// Displays shader-level weather.shpk PS0/PS1 takeover telemetry, live native VS0 b3 wind field state,
/// independent WeatherRainPipeline GPU timing, and diagnostic probes.
/// </summary>
public sealed partial class MainWindow
{
    private float previewSeconds;
    private int previewWeather;
    private static readonly string[] PreviewLabels = ["雨", "暴雨", "雷雨", "微风", "强风"];
    private static readonly byte[] PreviewIds = [7, 8, 10, 5, 6];

    // Keep unapproved controls in Diagnostics until release. Probes stay here permanently.
    private void DrawWindRainDevelopment(Configuration config, Dx11ShaderHook hook, ref bool visualChanged, ref bool prefChanged)
    {
        var changed = false;
        var title = _plugin.RainProbe.Recording || hook.RainDraws.Active != null ? "风雨实验室 · 采集中###WindRainLab" : "风雨实验室###WindRainLab";
        if (ImGui.CollapsingHeader(title, ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            ImGui.TextColored(MutedCol, $"天气：{_plugin.CurrentWeatherName}  ·  动态雨量 {_plugin.LiveDynamicRainIntensity:P0}  ·  风力 {_plugin.LiveWindXZ.Length():P0}");
            ImGui.TextColored(MutedCol, $"四阶段水文：空中降雨 {_plugin.LiveRainPrecipitation:P0}  ·  屋檐汇水 {_plugin.LiveEaveDrainage:P0}  ·  地表积水 {_plugin.LivePuddleLevel:P0}  ·  石板湿润 {_plugin.LivePorousDampness:P0}");
            var timing = hook.Ssgi.LastTiming;
            ImGui.TextColored(MutedCol, $"GPU 耗时：StudioFX {timing.StudioMs:F2} ms  ·  风雨管线 {timing.WeatherMs:F2} ms  ·  SSR {timing.SsrMs:F2} ms  ·  管线总计 {timing.TotalMs:F2} ms");

            // Phase 2 telemetry: weather.shpk PS0/PS1 shader takeover + native VS0 b3 wind field.
            var takeoverLoaded = hook.IsWeatherRainTakeoverLoaded;
            var suppressWeight = hook.LastFlushedNativeRainSuppress;
            var takeoverStatus = takeoverLoaded
                ? (suppressWeight > 0.01f
                    ? $"已接管 (PS0/PS1 压制 {suppressWeight:P0})"
                    : "已就绪 (当前保持原生雨丝)")
                : "等待 weather.shpk PS0/PS1 加载";
            ImGui.TextColored(takeoverLoaded ? OkCol : MutedCol, $"着色器接管：{takeoverStatus}");

            var windSource = _plugin.UsingNativeWind ? "原生引擎 (VS0 b3)" : "模拟天气风场";
            var tilt = _plugin.LiveRainTiltXZ;
            ImGui.TextColored(_plugin.UsingNativeWind ? OkCol : MutedCol,
                $"风场来源：{windSource}  ·  倾角 ({tilt.X:+0.00;-0.00}, {tilt.Y:+0.00;-0.00})  ·  阵风脉冲 {_plugin.LiveGustPulse:P0}");

            var trial = hook.Ssgi.Trial;
            if (ImGui.TreeNode(trial == null ? "R2.2 风雨分层 · 原雨与材质对照###RainTrial" : "R2.2 风雨分层 · 试验中###RainTrial"))
            {
                ImGui.TextWrapped("A–C 各 15 秒，D 立体雨（含露天溅水）30 秒，E 暗廊全效（立体雨 + 檐滴 + 薄雾）45 秒。已接入 PS0/PS1 着色器级接管，全地图通用且自动防景深残影。");
                ImGui.TextColored(MutedCol, $"屋顶配对：{hook.Ssgi.EavePairInfo}");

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

            var takeoverOn = config.NativeRainTakeoverEnabled;
            if (ImGui.Checkbox("着色器接管原生雨丝 (weather.shpk PS0/PS1)", ref takeoverOn)) { config.NativeRainTakeoverEnabled = takeoverOn; changed = true; }
            HelpMark("启用自绘立体雨且屋顶图配对有效时，通过替换 weather.shpk PS0/PS1 平滑压制原生线雨（零叠雨、零原生景深残影，缺图时自动回退原生雨丝）。");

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
                ImGui.TextColored(MutedCol, $"动态雨量 {_plugin.LiveDynamicRainIntensity:P0} · 屋檐排水 {_plugin.LiveEaveDrainage:P0} · 风力 {_plugin.LiveWindXZ.Length():P0}");
                ImGui.TextColored(MutedCol, $"屋檐 v5.3 · 独立风雨管线 · 上次采样：{hook.Ssgi.EavePairInfo}");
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
            if (ImGui.Checkbox("原生屋顶图 2048×2048 重定向（R16G16_UNORM）", ref roofHiResOn)) { config.RoofMapHiResRedirect = roofHiResOn; changed = true; }
            HelpMark("雨天时把游戏原生 256×256 屋顶图的生成绘制（river / water / bg / terrain）重定向到自建 2048×2048 R16G16_UNORM 目标（16-bit 精度 + 硬件 [0,1] 钳制），原生 256×256 目标保留清屏作为回退。");
            if (config.RoofMapHiResRedirect)
            {
                ImGui.Indent(12f);
                ImGui.TextColored(MutedCol, hook.RoofHiResRedirectReady ? "2048×2048 R16G16_UNORM 目标已就绪" : "2048×2048 目标未创建（回退原生 256×256）");
                ImGui.TextColored(MutedCol, $"3D 屋顶图：{hook.Ssgi.RoofMapInfo}");
                ImGui.Unindent(12f);
            }
            ImGui.EndDisabled();
            ImGui.Unindent(8f);
        }
        visualChanged |= changed;
    }
}
