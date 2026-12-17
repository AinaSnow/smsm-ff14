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
    private static readonly string[] SsgiDebugLabels = ["正常混合（最终画面）", "仅显示间接反弹光 (GI)", "仅显示接触遮蔽 (AO)"];

    public MainWindow(Plugin plugin)
        : base("SMSM Native Shader (r12-dev)##SMSMMainWindow", ImGuiWindowFlags.AlwaysAutoResize)
    {
        _plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(460, 420),
            MaximumSize = new Vector2(720, 900),
        };
    }

    public override void Draw()
    {
        var config = _plugin.Config;
        var hook = _plugin.ShaderHook;
        var changed = false;

        // Status banner
        var statusColor = hook.IsInitialized
            ? new Vector4(0.35f, 0.90f, 0.45f, 1.0f)
            : new Vector4(0.95f, 0.40f, 0.35f, 1.0f);
        ImGui.TextColored(statusColor, hook.StatusMessage);

        var sceneText = _plugin.CurrentSceneMode switch
        {
            SceneMode.GPose => "GPose 摄影模式",
            SceneMode.Duty => "副本中",
            _ => "常规游玩",
        };
        ImGui.TextDisabled($"当前场景：{sceneText}  |  已拦截着色器：{hook.MatchedPointerCount} / {hook.Slots.Count}  |  外部窗口：原生兼容");

        ImGui.Separator();

        // Master switches + quick presets
        var enabled = config.Enabled;
        if (ImGui.Checkbox("启用 SMSM 原生画质替换", ref enabled))
        {
            config.Enabled = enabled;
            changed = true;
        }

        ImGui.SameLine();
        ImGui.Button("按住对比原版");
        _plugin.HoldToCompareVanilla = ImGui.IsItemActive();

        ImGui.Spacing();
        if (ImGui.Button("默认画质 (r11.1)"))
        {
            config.ApplyDefaultPreset();
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("性能优先"))
        {
            config.ApplyPerformancePreset();
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("GPose 摄影"))
        {
            config.ApplyGPosePreset();
            changed = true;
        }
        ImGui.SameLine();
        if (ImGui.Button("重新扫描 Shader"))
        {
            _plugin.RescanShaders();
        }

        ImGui.Separator();

        // Effect controls
        ImGui.TextUnformatted("画质效果调控");
        ImGui.BeginDisabled(!config.Enabled);

        var toneIdx = (int)config.TonePreset;
        if (ImGui.Combo("色调映射", ref toneIdx, ToneLabels, ToneLabels.Length))
        {
            config.TonePreset = (TonePreset)toneIdx;
            changed = true;
        }

        var dither = config.DitherEnabled;
        if (ImGui.Checkbox("去色带抖动（天空 / 暗部去条纹）", ref dither))
        {
            config.DitherEnabled = dither;
            changed = true;
        }

        var sharpenIdx = (int)config.SharpenLevel;
        if (ImGui.Combo("自适应锐化", ref sharpenIdx, SharpenLabels, SharpenLabels.Length))
        {
            config.SharpenLevel = (SharpenLevel)sharpenIdx;
            changed = true;
        }

        var radial = config.RadialSmsmEnabled;
        if (ImGui.Checkbox("太阳光束增强（SMSM 8-tap 抖动）", ref radial))
        {
            config.RadialSmsmEnabled = radial;
            changed = true;
        }

        var bokehIdx = (int)config.BokehLevel;
        if (ImGui.Combo("GPose 景深散景", ref bokehIdx, BokehLabels, BokehLabels.Length))
        {
            config.BokehLevel = (BokehLevel)bokehIdx;
            changed = true;
        }

        var normalShadow = config.NormalShadowEnabled;
        if (ImGui.Checkbox("法线细节阴影（阳光下衣褶 / 石缝接触阴影）", ref normalShadow))
        {
            config.NormalShadowEnabled = normalShadow;
            changed = true;
        }

        var showLabel = config.ShowCompareLabel;
        if (ImGui.Checkbox("显示左上角状态标签 (A D S R B N)", ref showLabel))
        {
            config.ShowCompareLabel = showLabel;
            changed = true;
        }

        ImGui.Separator();

        // SMSM Compute Physical Cinema DoF (replaces game DoF completely)
        if (ImGui.CollapsingHeader("SMSM 自研电影级物理景深（Compute DoF）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextDisabled($"建议在 GPose 里关闭游戏自带景深 | DoF 调度：{hook.Ssgi.DofDispatchCount} 次");

            var dofOn = config.ComputeDofEnabled;
            if (ImGui.Checkbox("启用 SMSM 自研物理景深（64-tap 锐边多边形/猫眼/色散）", ref dofOn))
            {
                config.ComputeDofEnabled = dofOn;
                changed = true;
            }

            ImGui.BeginDisabled(!config.ComputeDofEnabled);

            var onlyGpose = config.ComputeDofOnlyInGPose;
            if (ImGui.Checkbox("仅在 GPose 摄影模式下生效", ref onlyGpose))
            {
                config.ComputeDofOnlyInGPose = onlyGpose;
                changed = true;
            }

            var autoFocus = config.ComputeDofAutoFocus;
            if (ImGui.Checkbox("自动对焦（锁定画面中心深度）", ref autoFocus))
            {
                config.ComputeDofAutoFocus = autoFocus;
                changed = true;
            }

            if (!config.ComputeDofAutoFocus)
            {
                var focusDist = config.ComputeDofFocusDistance;
                if (ImGui.SliderFloat("手动对焦距离 (m)", ref focusDist, 0.5f, 40f, "%.2f m"))
                {
                    config.ComputeDofFocusDistance = focusDist;
                    changed = true;
                }
            }

            var aperture = config.ComputeDofApertureScale;
            if (ImGui.SliderFloat("虚化强度（光圈效果）", ref aperture, 4f, 65f, "%.1f"))
            {
                config.ComputeDofApertureScale = aperture;
                changed = true;
            }

            var maxRad = config.ComputeDofMaxRadiusPx;
            if (ImGui.SliderFloat("最大散景光斑半径 (px)", ref maxRad, 8f, 42f, "%.0f px"))
            {
                config.ComputeDofMaxRadiusPx = maxRad;
                changed = true;
            }

            if (ImGui.SmallButton("现代大光圈定焦"))
            {
                config.BokehBlades = 0;
                config.BokehRotationDeg = 0f;
                config.ComputeDofApertureScale = 26f;
                config.ComputeDofMaxRadiusPx = 24f;
                config.BokehHighlightBoost = 12f;
                config.BokehCatsEye = 0.35f;
                config.BokehRimBubble = 0.15f;
                config.BokehChromaticAberration = 0.10f;
                changed = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("六边形电影镜"))
            {
                config.BokehBlades = 6;
                config.BokehRotationDeg = 15f;
                config.ComputeDofApertureScale = 34f;
                config.ComputeDofMaxRadiusPx = 28f;
                config.BokehHighlightBoost = 18f;
                config.BokehCatsEye = 0.55f;
                config.BokehRimBubble = 0.35f;
                config.BokehChromaticAberration = 0.25f;
                changed = true;
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("复古泡泡散景"))
            {
                config.BokehBlades = 0;
                config.BokehRotationDeg = 0f;
                config.ComputeDofApertureScale = 34f;
                config.ComputeDofMaxRadiusPx = 28f;
                config.BokehHighlightBoost = 20f;
                config.BokehCatsEye = 0.45f;
                config.BokehRimBubble = 0.90f;
                config.BokehChromaticAberration = 0.30f;
                changed = true;
            }

            var bladeIdx = Array.IndexOf(BladeValues, config.BokehBlades);
            if (bladeIdx < 0) bladeIdx = 0;
            if (ImGui.Combo("光圈形状", ref bladeIdx, BladeLabels, BladeLabels.Length))
            {
                config.BokehBlades = BladeValues[bladeIdx];
                changed = true;
            }

            var rot = config.BokehRotationDeg;
            if (ImGui.SliderFloat("光圈旋转角 (°)", ref rot, 0f, 90f, "%.0f°"))
            {
                config.BokehRotationDeg = rot;
                changed = true;
            }

            var boost = config.BokehHighlightBoost;
            if (ImGui.SliderFloat("高光光斑亮度", ref boost, 0f, 30f, "%.1f"))
            {
                config.BokehHighlightBoost = boost;
                changed = true;
            }

            var catsEye = config.BokehCatsEye;
            if (ImGui.SliderFloat("边缘猫眼口径蚀", ref catsEye, 0f, 1f, "%.2f"))
            {
                config.BokehCatsEye = catsEye;
                changed = true;
            }

            var rim = config.BokehRimBubble;
            if (ImGui.SliderFloat("泡泡散景亮边", ref rim, 0f, 1f, "%.2f"))
            {
                config.BokehRimBubble = rim;
                changed = true;
            }

            var ca = config.BokehChromaticAberration;
            if (ImGui.SliderFloat("焦外光学色散", ref ca, 0f, 1f, "%.2f"))
            {
                config.BokehChromaticAberration = ca;
                changed = true;
            }

            ImGui.EndDisabled();
        }

        // Phase 3: Compute Shader Half-Res SSGI + Contact SSAO
        if (ImGui.CollapsingHeader("Phase 3: 实时全局光照与接触遮蔽（Compute SSGI）", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var ssgi = hook.Ssgi;
            var ssgiStatus = ssgi.IsReady
                ? (ssgi.HasCapturedGBuffer
                    ? $"Compute 运行中 ({ssgi.HalfWidth}x{ssgi.HalfHeight}, 调度 {ssgi.DispatchCount} 次 | {ssgi.CaptureInfo})"
                    : "Compute 管线就绪（等待 G-Buffer 捕获）")
                : "Compute 着色器未加载";
            ImGui.TextDisabled(ssgiStatus);

            var ssgiOn = config.SsgiEnabled;
            if (ImGui.Checkbox("启用半分辨率 SSGI 间接光溢出 + 接触 SSAO", ref ssgiOn))
            {
                config.SsgiEnabled = ssgiOn;
                changed = true;
            }

            ImGui.BeginDisabled(!config.SsgiEnabled);

            var bounce = config.SsgiBounceIntensity;
            if (ImGui.SliderFloat("间接光溢出强度 (GI)", ref bounce, 0f, 3.0f, "%.2f"))
            {
                config.SsgiBounceIntensity = bounce;
                changed = true;
            }

            var ao = config.SsgiAoIntensity;
            if (ImGui.SliderFloat("接触环境光遮蔽 (AO)", ref ao, 0f, 1.5f, "%.2f"))
            {
                config.SsgiAoIntensity = ao;
                changed = true;
            }

            var ssgiRad = config.SsgiRadiusPx;
            if (ImGui.SliderFloat("追踪半径 (px)", ref ssgiRad, 16f, 180f, "%.0f px"))
            {
                config.SsgiRadiusPx = ssgiRad;
                changed = true;
            }

            var maxDist = config.SsgiMaxDistance;
            if (ImGui.SliderFloat("最大作用距离 (m)", ref maxDist, 1.0f, 12.0f, "%.1f m"))
            {
                config.SsgiMaxDistance = maxDist;
                changed = true;
            }

            var thick = config.SsgiThickness;
            if (ImGui.SliderFloat("深度厚度阈值 (m)", ref thick, 0.25f, 4.0f, "%.2f m"))
            {
                config.SsgiThickness = thick;
                changed = true;
            }

            var dbgIdx = Math.Clamp(config.SsgiDebugMode, 0, 2);
            if (ImGui.Combo("SSGI 调试视图", ref dbgIdx, SsgiDebugLabels, SsgiDebugLabels.Length))
            {
                config.SsgiDebugMode = dbgIdx;
                changed = true;
            }

            ImGui.EndDisabled();
        }

        ImGui.EndDisabled();

        ImGui.Separator();

        // Auto scene profiles
        if (ImGui.CollapsingHeader("场景自动切换", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var auto = config.EnableAutoProfiles;
            if (ImGui.Checkbox("启用场景自动联动", ref auto))
            {
                config.EnableAutoProfiles = auto;
                changed = true;
            }

            ImGui.BeginDisabled(!config.EnableAutoProfiles);
            var dutyShadowOff = config.AutoDisableShadowsInDuty;
            if (ImGui.Checkbox("进入副本时自动关闭法线阴影（省 GPU）", ref dutyShadowOff))
            {
                config.AutoDisableShadowsInDuty = dutyShadowOff;
                changed = true;
            }

            var dutySsgiOff = config.AutoDisableSsgiInDuty;
            if (ImGui.Checkbox("进入副本时自动关闭 Compute SSGI（省 GPU）", ref dutySsgiOff))
            {
                config.AutoDisableSsgiInDuty = dutySsgiOff;
                changed = true;
            }

            var dutyBypass = config.AutoBypassInDuty;
            if (ImGui.Checkbox("进入副本时完全旁路回原版（极限性能）", ref dutyBypass))
            {
                config.AutoBypassInDuty = dutyBypass;
                changed = true;
            }

            var gposeBoost = config.AutoBoostInGPose;
            if (ImGui.Checkbox("进入 GPose 时自动开启强散景 + 法线阴影", ref gposeBoost))
            {
                config.AutoBoostInGPose = gposeBoost;
                changed = true;
            }
            ImGui.EndDisabled();
        }

        // Diagnostics & live shader execution table
        if (ImGui.CollapsingHeader("着色器匹配监控与诊断"))
        {
            var scan = _plugin.Scanner.LastSummary;
            ImGui.TextDisabled($"最近扫描：资源 {scan.ResourcesVisited}（ShCd={scan.ShcdVisited}, ShPk={scan.ShpkVisited}），命中 {scan.MatchedShaders}");
            ImGui.SameLine();
            if (ImGui.SmallButton("清零计数"))
                hook.ResetHitCounters();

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
            var diagBokeh = config.DiagnosticBokehPurple;
            if (ImGui.Checkbox("诊断：GPose 景深模糊染紫", ref diagBokeh))
            {
                config.DiagnosticBokehPurple = diagBokeh;
                changed = true;
            }

            var diagSun = config.DiagnosticStripDirectSun;
            if (ImGui.Checkbox("诊断：去除太阳直射光", ref diagSun))
            {
                config.DiagnosticStripDirectSun = diagSun;
                changed = true;
            }
        }

        if (changed)
        {
            _plugin.SaveConfigAndSync();
        }
    }
}
