# r13 接入复测记录

## 2026-12-28 00:22 最终离线复核（UTC+8）

**建议进入真机验收。294 条断言全部通过，插件 Release 构建 0 警告、0 错误。** 本轮未发现阻塞真机测试的问题。尚无真机或发布验收结论。下方 00:17 的阻塞判断仅适用于当时的快照。

### 可复现快照

- 原工作区 `next/r13`，HEAD `a0a44e0e1f619038800da2c4cb1e1d4d87915da1`，包含未提交的九份主源码。相对 00:17，Dx11ShaderHook.cs、DxbcInspector.cs、ResourceShaderScanner.cs 的 SHA-256 前缀分别更新为 `F5EC358F9695`、`8D94A627094A`、`8A64B6FEEF19`，其余六份不变。前后比对 32 个输入的完整 SHA-256 无变化，范围为主项目和测试项目顶层 C#、项目文件、测试替身文本与 Shaders 下的 bin。
- 本阶段保留并行修改，仅扩充 tests/SMSM.Tests 下的 ProbeHost.cs.txt、ProductionPaths.cs、R13Regression.cs 和本报告。SDK 11.0.100，在根目录使用默认输出。00:21:03–07 首轮 211/211，构建 0 警告、0 错误。增加偏好覆盖后于 00:22:13–17 再次依次执行以下命令。

| 命令 | 退出码 | 结果 |
|---|---:|---|
| `dotnet run --project tests/SMSM.Tests/SMSM.Tests.csproj -c Release` | 0 | 294 通过、0 失败，未见警告或错误。S01 36、S02 197、S03 55、内置 LUT 6，含按主题归类的生产方法断言 |
| `dotnet build src/SMSM.Dalamud/SMSM.Dalamud.csproj -c Release` | 0 | 0 警告、0 错误，0.14 秒 |

`src/SMSM.Dalamud/bin/Release/SMSM.Dalamud.dll` 为 **193536 字节**，SHA-256 为 `267424e0afb92ee4b01b203e197a41b8ef0918c4f4c83dddecdd49901a83127f`，大小和完整指纹均与 Gemini 交接相符。

### S03 三条失败的处置

1. **拒绝冲突**。离线执行 Dx11ShaderHook.cs:229–257 的生产方法，传入同指针不同目标槽。返回 false，验证次数增加，注册和匹配总数不增加。失败原因有记录，未被误判为重复。
2. **保护元数据**。分别测试被拒绝槽原先为空、已绑定另一指针。两种情况下原映射、双方 LastOriginalPointer 和 DiscoverySource 均保持不变。同槽重复调用仍成功且保留首次发现来源。
3. **纠正优先捕获预期**。已执行 `git show f3560f2 -- src/SMSM.Dalamud/Dx11ShaderHook.cs`。该提交移除 `_gbufferTriggerPointers.ContainsKey` 和旧 pending 标志，保留未捕获时的通用 Draw 回退。上一轮将照明候选等同于优先触发的断言错误。当前 Hook:100–103、149、261–270 仅维护候选集合并读取数量，执行路径不按集合成员匹配。按现行 HandlePSSetShader 和 OnBeforeDraw（584–672）执行离线断言，普通 Draw 在缺捕时发起回退，已捕获时普通指针和候选均不重复捕获。候选在缺捕时也仅走普通回退。shadows 在普通捕获后仍可通过 pending=1 请求优先捕获，恢复替换着色器也能触发，tone 按 pending=2 调度。这里统计的是调用请求，未断言 GPU 实际捕获成功。

**分账与去重**。ResourceShaderScanner.cs:73、184–188、252–256 每轮新建计数器并传入真实指针。测试使用同样的带 ptr 重载及合成指针，执行 DxbcInspector.cs:523–617。相同哈希和指针两次 SHCD 只匹配一次，DuplicateSkipped=1，随后同对 SHPK 也跳过。新扫描可重新计一次，Hook 唯一映射仍为一。回退冲突、另一指针成功、该成功项重复三次合计 FallbackVerified=3、FallbackRegistered=1。候选首次新增计一，重复、空指针与跨轮已登记计零，不进入 MatchedShaders。ScanSummary.LightingCaptureTriggers 名称易误解，代表本轮新增的候选数。DuplicateSkipped 见扫描日志，未进入 ScanSummary。

### S02 偏好覆盖范围

- **逐项离线验证**。R13Regression.PreservedPreferences 以独立列出的 36 个名称核对 Configuration.cs:399–439 集合完全一致。逐项改变偏好，确认视觉比较忽略偏好但能检测 BloomIntensity 改动，持久化副本与分享码导入均恢复视觉值并保留该偏好。36 项均在配置层验证，未逐项操作真实 UI。
- **执行 UI 与保存方法**。除此前三个开关外，增加 StudioAnchorMode、StudioRimDirMode、ComputeDofTrackTarget（MainWindow.cs:420–425、447–452、589–594）及 LutFilePath（884–912）。分别在自动渐变中点与完成后执行选定控件分支、页签汇总、Draw 保存分支及 Plugin 方法。已启用 LUT 时只换路径、已禁用时清空已有路径均保留手动值，偏好保存且不中断渐变，关闭地图规则恢复 A。LUT 文件加载成功由替身返回，未访问真实文件或 GPU。重复点击同值的清晨薄雾（504–512）不保存、不中断渐变。ImGui 输入、可见性及实际落盘仍未验证。
- **静态复核**。Plugin.cs:840–877 仅在拖动量达到阈值且发生移动后保存，899–908 选焦点按视觉差异分类。LUT 从关到开或从开到关仍视作视觉修改。MainWindow.cs:71–86 的显式预设和 320–325 的有效分享码导入会直接标记视觉修改，即使值相同也可能接管手动基线。该行为与只改辅助偏好不同，建议实机确认是否符合显式应用预设时的预期。未将所有点击路径概括为无变化就不保存。

### 剩余边界

仍需实机验证实际 ResourceGraph 扫描、指针生命周期、即时与延迟上下文、G-Buffer 资源新鲜度、真实 Map 失败、瞬切和过图、UI 交互及 Dalamud 重载。S01 同轮普通捕获被优先捕获替代时序号可能跳进，旧输入下缺捕计数也可能重复，建议对照历史使用标志观察。未操作游戏、部署、打包或发布。

---

## 00:17 历史接入快照（已由上方复核取代）

**2026-12-28 00:17（UTC+8）暂缓进入真机验收。** 本轮最后一次 Release 测试 199 条断言，196 通过，3 失败，退出码 1。失败均在 S03。插件构建退出码 0，0 警告、0 错误。S02 三个辅助偏好在补修快照中均通过。尚无 S03 补修后结论。

## 接入复核快照

分支 `next/r13`，HEAD `a0a44e0e1f619038800da2c4cb1e1d4d87915da1`，未提交工作区。在下方模块复测记录的基础上，本阶段还新增测试文件 `ProductionPaths.cs`、`ProbeHost.cs.txt`，改动测试项目、Program.cs、R13Regression.cs 和本报告。每次依次执行以下命令，均使用默认输出。测试输出未见编译警告或错误。每轮前后主项目顶层 C# 文件 SHA-256 前缀一致，轮次之间有并行修改。

1. `dotnet run --project tests/SMSM.Tests/SMSM.Tests.csproj -c Release`
2. `dotnet build src/SMSM.Dalamud/SMSM.Dalamud.csproj -c Release`

| 时间 | 快照 | 测试通过 / 失败 | 测试退出码 | 构建退出码 / 警告 / 错误 |
|---|---|---:|---:|---:|
| 00:15:06–12 | Gemini 原交接 | 164 / 16 | 1 | 0 / 0 / 0 |
| 00:15:44–49 | 原交接，增加 11 条签名、资源及计数断言 | 175 / 16 | 1 | 0 / 0 / 0 |
| 00:17:03–08 | S02 补修，增加 8 条 Hook 断言并从 UI 关闭地图自动化 | 196 / 3 | 1 | 0 / 0 / 0 |

- 原交接九份源码与下方指纹表完全一致。`src/SMSM.Dalamud/bin/Release/SMSM.Dalamud.dll` SHA-256 为 `49697f72895ae9b32eb83adeb8c072eb6fe985f196bda166306919ea9a272e90`，与 Gemini 报告一致。
- 00:17 快照的源码前缀变化为 Configuration.cs `62986074E9E4`、MainWindow.cs `054B3D5C26EE`、Plugin.cs `8C0C9DA932E3`、PresetRuleEvaluator.cs `1672B6C96D92`，其余五份同原交接。DLL 为 `1c95708da3086d8d21b25e1a6cb56fa7a23c8c0bda6b6d2d822debbe6418b250`。这是并行补修中的本地快照。按主题汇总 S01 36/36、S02 114/114、S03 40/43、LUT 6/6。

### 测试边界

测试用 SDK 自带 Roslyn 从工作区提取选定生产方法并在内存编译。UI 执行选定复选框赋值分支、页签汇总、Draw 调用及保存分支，替代 ImGui 点击，跳过布局和可见性判断。执行 Plugin 实际渐变与保存方法，用内存 JSON 保存替代 Dalamud。Hook 使用合成槽位与指针标识，Draw 记录调用意图，WriteCb 模拟成功或失败。未加载游戏或直接运行 DLL，DLL 哈希只用于核对构建产物。

### S01 捕获链

- **静态证据**。00:17 的 Plugin.cs:211–215、578–600 在更新区域和过场后读取相机，以 LookAt 减位置得到朝向，无相机清空历史。SsgiPipeline.cs:375–404 调用 TemporalHistoryTracker.cs:20–21、115–140。位置跳跃大于 6、方向点积小于 0.70710678、换区、过场变化或无效向量触发失效。
- **离线断言**。位置 6 与 6.1、转向 44° 与 46° 及丢失相机符合预期。SsgiPipeline.cs:1016–1046 两次写入分别注入失败，方法返回 false，失败计数增加且历史失效。成功时新鲜捕获写 HasHistory=1，过期写 0。
- **静态证据与残余风险**。426–484 校验 CB、深度、法线并复制后递增序号，504–513 消费新鲜标记。560 行允许两次缺捕沿用旧输入。666–733 在目标或 CB 更新失败时跳过 SSGI 调度并绑定回退，706–709 只有新鲜时写历史，817–828 只有新鲜时更新上一相机。旧输入参与成功调度时 713、824 两处可能重复记一次缺捕。普通捕获再被优先捕获覆盖可使同一轮序号增加两次，严格连续条件可能额外拒用历史。未测真实 Map、CopyResource、GPU 输出、多上下文及游戏相机坐标语义。

### S02 保存链

- **旧版复现**。MainWindow.cs:418、473、584 将 StudioOnlyInGPose、ShowLightGizmo、ComputeDofOnlyInGPose 汇入 changed，121、129、151–154 以视觉修改保存。Plugin.cs:152–166 和 PresetRuleEvaluator.cs:224–249 随之更新手动基线。三项各测渐变中与完成后，偏好本身保存成功，但手动 BloomIntensity 0.2 被中点 0.5 或终点 0.8 覆盖。关闭自动化后仍是错误值，渐变中还会取消过渡，共 15 条失败。旧版关闭自动化直接调用非视觉保存，三个辅助开关均执行真实 UI 路由。
- **补修实测**。MainWindow.cs:418、473、587 改走 prefChanged，121、129 传引用，151–154 进入 Plugin.cs:153–169 的非视觉路径。保存副本后重新求值，652–684 校验分享码，407–459、461–512 实际运行 0.2 秒过渡，每步 0.1 秒。六场景均检查保存的 A、偏好持久化及关闭自动化后的现场和保存值，三个中点场景还检查渐变继续。关闭地图规则也经 MainWindow.cs:258–264、362 的复选框及汇总分支。无效同名过场码回落地图 B，修正后及再次换码均能切换。未验证真实点击、帧调度或磁盘重载。

### S03 分账与阻塞

- **通过**。Configuration.cs:199 默认关闭，Plugin 初始化与重新扫描传入配置。DxbcInspector.cs:231–289、302–389 拒绝 CB、纹理和采样器绑定数量不足、输入输出掩码缺失及等数量异语义，允许覆盖所需通道的输出。ResourceShaderScanner.cs:168–191、211–249 通过 ShaderScanAccounting 分别记录精确匹配、验证、注册、拒绝、照明登记。离线回调失败时仅验证增加，MatchedShaders 仅累加精确成功与回退成功。未实际遍历游戏资源图。
- **失败 1、2**。Dx11ShaderHook.cs:219–237 对同一指针先注册槽 1，再尝试槽 2。TryAdd 失败后仍返回 true，FallbackRegistered 错加，槽 2 的 LastOriginalPointer 和 DiscoverySource 被写入。原映射和槽 1 元数据保持不变。同槽位重复扫描两次计 ExactMatched=2，唯一映射仍为 1。当前统计是成功返回次数，无法推断新增唯一映射数。
- **失败 3**。照明指针重复登记两次均返回 true，唯一键为 1。Dx11ShaderHook.cs:100、240–246、872 仅声明、写入与清空该字典，未读取。HandlePSSetShader:559–612 中 shadows 映射或还原设置 pending=1，tone 设置 2。OnBeforeDraw:620–648 消费 1 时请求优先捕获，普通 Draw 仅在未捕获时请求回退。离线执行这两个方法，shadows、普通回退及已捕获跳过均符合预期。已捕获后再绑定登记的照明指针未请求优先捕获。登记数不能代表实际触发或捕获成功次数。
- **放行条件**。拒绝冲突且不污染任一槽位，明确重复登记计数语义，确认照明指针能走优先调用后再复跑。真实驱动资源、Hook 安装、游戏渲染和热重载都未验证。未操作游戏、部署、打包或发布。

---

# 早期模块复测记录（历史快照）

2026-12-28（UTC+8）。**130 条离线断言通过，0 失败。插件 Release 构建成功，0 警告、0 错误。** 本轮验证 [初审](audit.md) 指出的模块边界。Plugin、UI、管线和扫描器已有并行接入改动，仍待 Gemini 完成交接后复核最终版本。未验收游戏或发布包。

## 快照与复现

- 原仓库根目录，Windows x64，.NET SDK 11.0.100，测试目标 net10.0。分支 `next/r13`，HEAD `a0a44e0e1f619038800da2c4cb1e1d4d87915da1`，暂存区为空。结果依赖未提交工作区，单独检出 HEAD 无法复现。
- 运行时已有未暂存的 `docs/COLLABORATION.md` 和下表九份源码，已有未跟踪的 `docs/validation/r13/{audit,baseline,实机测试}.md`、`tools/Test-R13Migration.ps1`。本轮仅修改 `tests/SMSM.Tests/{Program.cs,SMSM.Tests.csproj}`，新增同目录的 `R13Regression.cs`、`OfflineConfigurationContract.cs` 和本报告，均未提交。
- 最终两道命令前后比较 `src/SMSM.Dalamud/*.cs` 顶层文件的 SHA-256 前 12 位，无变化。以下为九份改动文件的指纹。

| 文件 | SHA-256 前缀 | 文件 | SHA-256 前缀 |
|---|---|---|---|
| Configuration.cs | 247A25BDAD05 | PresetRuleEvaluator.cs | 4E2983B91FB5 |
| TemporalHistoryTracker.cs | 5D2A1A835C70 | DxbcInspector.cs | 3C6B61878F48 |
| Plugin.cs | FC1AF848C65B | MainWindow.cs | 7BC320C81174 |
| SsgiPipeline.cs | 2F157FA8D005 | Dx11ShaderHook.cs | 7761CC4A590C |
| ResourceShaderScanner.cs | E624E5911084 | | |

按 [协作指南](../../COLLABORATION.md) 在根目录依次执行，使用获准的默认本地输出。

| 顺序 | 命令 | 最终退出码 | 最终结果 |
|---|---|---:|---|
| 1 | `dotnet run --project tests/SMSM.Tests/SMSM.Tests.csproj -c Release` | 0 | 130 通过，0 失败，未见警告或错误，run 未单列编译统计 |
| 2 | `dotnet build src/SMSM.Dalamud/SMSM.Dalamud.csproj -c Release` | 0 | 0 警告，0 错误，0.18 秒，输出 `src/SMSM.Dalamud/bin/Release/SMSM.Dalamud.dll` |

00:10:30–00:10:33 首轮 127/127，构建 0 警告、0 错误，两条退出码均为 0。补充过场渐变中换区的 3 条断言后，00:10:57–00:11:00 完整复跑。下表按最终控制台 PASS 行分组，多条断言可能属于同一场景。

| 分组 | 原有 | 新增 | 合计 |
|---|---:|---:|---:|
| S01 | 7 | 21 | 28 |
| S02 | 11 | 64 | 75 |
| S03 | 11 | 10 | 21 |
| 内置 LUT | 6 | 0 | 6 |
| 总计 | 35 | 95 | 130 |

## 离线证据与接入复核清单

### S01 捕获与瞬切

- `R13Regression.History` 直接调用 TemporalHistoryTracker。帧号 10、捕获号 30 写齐后，11/31 可用。过期标记、切镜标记、零号、重复、跳号、相机错帧或错捕获号均拒用。漏捕一至两次清空历史及相机，首个有效帧拒用旧值，写齐后恢复。记录 CB 写入失败后也拒用。
- 位移 6 且方向等比例缩放保持连续。位移 6.1、转向 90°、换区、切换过场、非有限位置及零方向触发失效。转向后稳定帧可复用新历史。
- 待复核管线实际递增捕获号的时机、框架相机与渲染帧对应关系、真实 Map 失败和 GPU HasHistory。低于阈值的瞬切仍可能漏判，模块测试未制造 GPU 故障。

### S02 自动化停用、渐变中断与保存

- 测试直接链接生产 Configuration 和 PresetBaselineCoordinator。仅用离线接口提供 Dalamud 的 Version 契约。通过 ExportShareCode 生成 A、B，BloomIntensity / FogDensity 分别为 0.2 / 0.1 与 0.8 / 0.3。地图、雨天各测立即套用、渐变中点 0.5 / 0.2、渐变完成后关闭自动化。
- 非视觉保存时 PlanUserSave 选择 A。CreatePersistenceCopyWithVisualShareCode 创建的副本经内存 JSON 往返后保留 A、关闭的开关、新热键偏好及预设字典，未改写现场。切回 A 后实际导入值匹配，下一次求值稳定。恢复渐变期间再次保存仍选择 A。
- 另测过场渐变被新区规则替代，先应用 B 再恢复 A。无效码回落、同名修正及换码、失败回滚重试、手动视觉修改取消自动渐变均通过。
- 中间值由测试注入，未执行 Plugin 的逐帧插值。待复核 UI 是否把每处开关传作非视觉修改、切换规则的调用顺序及 Dalamud 实际落盘和重载。JSON 往返仅覆盖内存样本与所列字段。旧分享码迁移另行验证。

### S03 同数量异语义

- `R13Regression.Outputs` 使用仓库 ToneMapping 二进制反射得到的 SV_TARGET0、o0、掩码 0xF。复制输出列表，保持数量分别改语义名、索引、寄存器、掩码或清空语义，均拒绝且原因指向输出。
- EvaluateShcdCandidate 对同一二进制及合成路径，关闭回退得到 NoMatch，原布局为 VerifiedFallback，等数量异语义基线为 RejectedFallback，精确哈希优先命中 ExactHash。
- 尚未调用游戏资源扫描或注册接口。需复核实际注册成功数、拒绝原因与光照捕获计数。签名一致仍无法证明同尺寸 CB 内部字段语义一致。

## 真机结果

本轮未操作游戏、部署或发布，无真机、热重载、性能或画面对照结果。待接入交接后针对最终快照复核上述调用链并重跑两道检查，实机记录由原会话维护。
