# SMSM r18 风雨交接 · v5.3 本地候选

**接手先读此页。** 用户希望从暗廊往外看，有明显的室内外反差。木梁与人物保持清晰，檐口水珠聚大、拉长、脱落，偶见短水流。院外有阵风扫过的斜雨和落地反馈。用户说的“屋檐挂壁”指顺着房檐流下和滴落，不含沿墙湿痕。

## 现场与恢复

- 仓库 E:\SapphireServer\Dalamud Dev\smsm-ff14，分支 next/r18。写档时 HEAD 为 3f306d099172879c7462eb58ce7ef8b4d66e535a，领先本地记录的 origin/next/r18 四个提交。**HEAD 只到 v5。v5.1–v5.3 在工作区，尚未提交。** v5.x 仅为实验迭代号，无正式发版。
- 先执行 git status -sb、git log -5 --oneline、git diff --stat，检查其他协作者是否已有新修改。仅检出 HEAD 会丢失本轮成果。未跟踪文件也要看，尤其是本页、[v5 交接稿](R18-HANDOFF-REVIEW.md)、[独立评审](REVIEW-r18-3f306d0.md)和[离线氛围概念稿](R18-Rain-Study.html)。[设计与历次实测](R18-WIND-RAIN.md)末尾是 v5.3 说明。早期计划与实测冲突时，以当前源码和新证据为准。
- 本地加载目录为 src/SMSM.Dalamud/bin/Release，DLL 和两个计算着色器已同步。未确认游戏实际加载的版本。识别方法是风雨实验室显示“屋檐 v5.3 · 断流与落珠”，有独立檐外雨丝与雨雾浓度滑块。普通 Release 构建可能触发 Dalamud 自动重载并清掉临时调试状态及采集缓存。游戏进行中优先使用隔离输出。用户关心额度，优先同机位截图与数值记录，少用连续 Skydive 截图。
- 实验功能集中在 /smsm → 诊断与开发 → 风雨实验室，验收且获准发版后才移回环境与天气。探针留在诊断页。未获授权不发布、不推送、不打标签。保留本地 CSV 和旧评审稿，不随包分发。

| 本地候选 | SHA256 |
|---|---|
| SMSM.Dalamud.dll | 3D095620E612BA5756D29FFD8BE83C280F5C629AA43426AB43673C12FCAE7C08 |
| Shaders/eave_anchors.bin | 3A6F0F34CF76E1A8F5123B9731D655C9B2F7E18253746ADC984A9EE2FBB388EB |
| Shaders/studio_fx_compute.bin | 7E3D627BF8641FB1225B16396202F2FFA5ED97AD9B06658EEB625C7C0CE87CE5 |

## 已做与未验收

| 阶段 | 已做 | 验收边界 |
|---|---|---|
| P0 | 原生 Rain、天气 ID、过渡与模拟量采集。延夏 Anamnesis 约 500 秒共 2004 行，区域 614，天气 1→2→3→7→8→7→2，Rain 全零，过渡约 20 秒 | 有效文件是本地 rain-recovered.csv。rain-yanxia.csv 只有命令文本。不能推断自然雨量恒定。尚未确认游戏风向风速 |
| v1–v3 | 屋顶图、世界网格、32 米动态遍历、GPU 双缓冲锚点 | 延夏高机位整排消失已改善。有限视距、遮挡与候选变化是不同问题 |
| v4–v5 | 屋面坡度外推、地坪验证、树冠过滤、排水与风偏 | 旧测试未覆盖发射跳相。斜檐缺口、树旁误判和近景视差仍要复查 |
| v5.1 | 蓄水随模拟雨量变化，固定发射时隙，限制风偏，暗处局部高光 | 5 分钟离线普通雨输出 0.174–0.626，强度滑块 1.0。单点总发射周期固定，尚非按雨量决定出生数量的粒子模拟 |
| v5.2 | 斜檐线性残差、边界二分估高、挂珠细颈、庭院雾 | 用户实测浓度 1.5 从内往外像阴天，水流仍是竖线。不能把增加雾量当成雨势增强 |
| v5.3 | 新增两组世界平面，每组最多三层短雨丝，3–17.5 米，采样遮雨与场景深度。薄雾上限 47%→24%。檐口短流与单滴共用发射时钟，短流持续 0.10–0.27 秒，最迟在檐下 1.36 米消退 | **仅离线通过，尚未收到 v5.3 实机反馈。** 仍叠加原生雨。雨丝基础倾角固定，风力只调制漂移。近景木地板白色倒影、露天地面普遍溅水和多地图性能尚未解决 |

### 复现与判据

延夏茨菰村 X30.8 Y19.5 附近木廊，夜晚暴雨 8，手动湿润归零，关定位调试线。固定时间、机位和预设。A 为插件关，B 为屋檐 1.0、檐外雨丝 0、雾 0，C 在 B 上加雨丝 0.85，D 在 C 上加雾 0.45。每步记录模拟雨强，尽量选择相近值，避免把阵雨波动算成版本差异。

- 比较 B 与 A，观察挂珠与下坠是否分离、是否仍有整条固定白线。静帧不能判定运动，若有必要只录同一机位数秒。
- 比较 C 与 B，检查室外斜雨、屋内漏雨、穿梁、视角条带和与原生雨双重叠加。比较 D 与 C，山石稍柔，人物和木梁不发灰。
- 暴雨转晴记录屋顶图最后有效帧和最后一滴。CPU 有余水不能保证缺图后还能绘制。转镜头观察换点、风偏跨格和树旁误判。反射异常先单独关 SSR 复核。
- 同机位测开关 GPU 帧时中位数与 P95，1080p 后再测 1440p，记录锚点与全屏合成开销。帧率上限 60 不能代替 GPU 计时。恢复时关闭庭院雨幕、屋檐及调试线，恢复原预设和天气。

## 下一步 · 能否完全接管视觉降雨

**可独立生成自定义降雨。完整替换的前置条件是准确隔离原生雨丝的颜色贡献。** 保留游戏天气 ID、过渡、场景光照、湿润、雷电和声音。不要直接停掉整个天气包。用户当前询问的是可行性，本轮没有改变原生绘制。

### 已核实的代码路径

1. [ResourceShaderScanner.cs](../src/SMSM.Dalamud/ResourceShaderScanner.cs#L247) 按 weather.shpk 及屋顶资源槽注册 PS 和 VS。仅证明找到屋顶资源的使用者，不能证明所有雨丝都在这些变体中，也无法排除雪和其他天气共用。
2. [Dx11ShaderHook.cs](../src/SMSM.Dalamud/Dx11ShaderHook.cs#L316) 在绑定时记录 pending，绘制前 TryRemove 后读取当前 VS 并捕获。一个绑定下可能有多次 Draw。原有计数不等于雨丝总绘制数。新增只读统计需按上下文追踪持续绑定，核实直接、实例化、间接调用的实际覆盖。
3. [GBufferCapture.cs](../src/SMSM.Dalamud/GBufferCapture.cs#L359) 读取屋顶纹理和矩阵。[SsgiPipeline.cs](../src/SMSM.Dalamud/SsgiPipeline.cs#L800) 要求新鲜且配对的相机。图失效时当前自绘雨丝、雾和屋檐会暂停。仅取消某次颜色绘制能否保留所有这些输入，须实测。
4. [SSR](../src/SMSM.Dalamud/Shaders/Source/ssr_compute.hlsl#L190) 还使用材质 alpha 推算原生湿润。地面反光、天空、原生雨丝、音效需要分开验证。不能靠后处理从已混合的画面无损扣除原生雨。
5. [主着色器](../src/SMSM.Dalamud/Shaders/Source/studio_fx_compute.hlsl) 的 RainStreaks 和 ApplyRainHaze 是额外雨层。ProbeEave、UpdateEaveAnchors 和 ApplyEaveRainDrips 处理屋檐。v5.3 的局部雨层单独使用仍缺远景与地面响应。

### 实验顺序

| 编号 | 工作 | 通过条件与回退 |
|---|---|---|
| R0 只读归因 | 同机位晴、阴、雨、暴雨、雷雨、雪对照。记录 VS/PS 变体、绘制类型与次数、实例数、目标格式、深度与混合状态、资源槽、屋顶图龄。模拟与自然天气分开 | 能列出疑似雨丝通道、共用通道和未知通道。只统计，默认关，不在每次 Draw 写日志 |
| R1 原雨隔离 | 在诊断页短时只隐藏已确认雨丝的颜色输出，保留资源捕获与状态恢复。先核对是否同时写其他渲染目标、深度或模板 | 原雨丝消失且屋顶图、湿润、雾、雷电、雪、声音正常。未知版本、未识别绘制、切区、禁用、看原版、超时均恢复原生。若作用混杂暂停替换 |
| R2 自绘试验 | 保持原生开关独立，先做可对照的近景水珠、中景短雨、远处移动雨带和露天撞击。用统一风场和雨强，保留檐下干区。评估 GPU 实例化与分块合成 | 同一雨天能从疏雨渐变到阵雨。原生、自绘、叠加三档仅供诊断。挡雨和强风转镜头测试通过，不以灰雾替代雨丝 |
| R3 自动回退 | 验证着色器与资源就绪、性能保护和绘制顺序。如果原雨先于后处理，需在决定隐藏前确认本帧可替代性 | 缺资源、低帧、切场景或绘制失败不能持续无雨。无法可靠保证时默认保留原生，只开放增强模式 |

**优先级** 先做 R0，保留 v5.3 做 A/B 基线。若能直接调节独立雨丝强度，先对比低强度原生加自绘与纯自绘，按画面、兼容性和成本选路线。

## 离线复核

当前记录为 561 项离线测试、48 项迁移检查通过。主着色器仍有 X3577。两份计算着色器共用源文件，C# 与 HLSL 的 RainParams 必须配套。以下命令只输出到新临时目录。dotnet build 自身只复制仓库中的 bin，必须另比对 fxc 输出。

~~~powershell
$out = Join-Path $env:TEMP ("smsm-review-" + [guid]::NewGuid().ToString("N"))
$dir = "src/SMSM.Dalamud/Shaders"
dotnet build src/SMSM.Dalamud -c Release -o $out
dotnet run --project tests/SMSM.Tests -c Release
& ./tools/Test-R13Migration.ps1
foreach ($entry in "UpdateEaveAnchors","main") {
    $name = if ($entry -eq "main") { "studio_fx_compute" } else { "eave_anchors" }
    fxc /nologo /T cs_5_0 /O3 /E $entry /Fo "$out/$name.bin" "$dir/Source/studio_fx_compute.hlsl"
    if ($LASTEXITCODE -ne 0) { throw "fxc failed" }
    if ((Get-FileHash "$out/$name.bin").Hash -ne (Get-FileHash "$dir/$name.bin").Hash) { throw "$name mismatch" }
}
~~~

若 fxc 不在 PATH，本机使用 Windows Kits 10 的 10.0.26100.0 x64 版本。进入下一轮前先确认工作区变化及用户是否正在正常游戏。
