# SMSM r16 覆雪探针复核 · 8dc60ef

范围为 `28bc8e1..8dc60ef`，对应[上一轮 F06–F08](REVIEW-r16-28bc8e1.md)。以下行号以本次提交为准。

**普通模式的按需复制已修复。自动捕获更新序号后，旧快照不再配对。覆雪诊断仍需处理完全漏采和面板误报两种情况。**

## 修复核对

| 编号 | 已核实的行为 | 验收边界 |
|---|---|---|
| F06 | [模式开关](../src/SMSM.Dalamud/SsgiPipeline.cs#L358)仅在内部模式 3 请求快照。[捕获端](../src/SMSM.Dalamud/GBufferCapture.cs#L206)还要求优先光照。镜头雨滴改为九次单点查询，覆雪仍用四点 PCF | 代码检查通过。待实测普通模式复制计数不增长、退出后释放和 GPU 耗时 |
| F07 | 成功复制后记录捕获序号。自动捕获替换、复制校验失败、退出模式和切区均有作废路径。新增单 mip、单数组层、非 MSAA 检查 | 上轮自动捕获场景通过。完全漏采时仍有两帧宽限，见 F09 |
| F08 | [候选遮罩](../src/SMSM.Dalamud/Shaders/Source/studio_fx_compute.hlsl#L547)在通过坡度等前置筛选后，以黄色表示材质不可用、青色表示缺水面快照、洋红表示屋顶未知 | 着色器缺输入分支通过代码检查。面板状态见 F10。尚未验证材质 ID 阈值与水面识别准确率 |

## F09 · P2　完全漏采时仍接受旧快照

[BeginToneFrame](../src/SMSM.Dalamud/GBufferCapture.cs#L232) 在完全没有新捕获时保留序号，前两帧仍允许通用 3D 效果运行。[水面配对](../src/SMSM.Dalamud/SsgiPipeline.cs#L598)使用 canUse3D，未要求 freshGBuffer。实时深度是持有的资源视图，快照是独立副本。若游戏复写同一资源，序号相同也无法证明两者来自同一帧。

离线直接加载生产类 [PreWaterDepthTracker](../src/SMSM.Dalamud/PreWaterDepthTracker.cs)，执行 RecordCopySuccess(7)，保持快照请求开启。按生产代码的宽限规则模拟已有 G-Buffer 的情况。

| 输入 | 配对返回值 |
|---|---|
| 序号 7，当帧有捕获 | true |
| 序号 7，漏采第 1、2 帧 | true |
| 序号 7，漏采第 3 帧 | false |
| 新的自动捕获序号 8，旧快照仍为 7 | false |

上述实验只验证配对判定，未复现游戏内水面误判。建议仅给水面比较增加 freshGBuffer 条件，保留其他效果的宽限。补测优先捕获 → 完全漏采两帧 → 恢复优先捕获，要求漏采期间不绑定旧快照。

## F10 · P2　面板可能误报“四项齐全”

[面板](../src/SMSM.Dalamud/MainWindow.cs#L1195)通过 [HasMaterialBuffer](../src/SMSM.Dalamud/GBufferCapture.cs#L95) 判断材质和分类表是否就绪，该属性只检查 MaterialSrv。[调度端](../src/SMSM.Dalamud/SsgiPipeline.cs#L593)还要求 HasShaderTypeTable。若材质与屋顶、水面快照存在，但分类表缺失，面板可显示齐全，符合坡度条件的候选像素却显示黄。面板的水面属性也没有使用调度端的全部有效性条件。

建议由渲染端记录本次调度实际使用的材质、分类表、屋顶和水面状态，面板读取同一份结果。关闭探针时显示“未请求”。分别断开分类表和水面快照，确认文字与颜色一致。

## 离线验收

- Release 构建 0 警告、0 错误。SMSM.Tests 408/408，配置迁移 48/48，git diff --check 通过。
- StudioFX 使用 cs_5_0 重编译，112,212 字节，与仓库二进制逐字节一致。HLSL 第 812 行仍有 X3577。
- [回归测试](../tests/SMSM.Tests/R16Regression.cs#L185)覆盖变化序号的自动捕获。现有 canUse3D=false 断言在 Invalidate 之后执行，建议在快照仍有效时单独验证该条件。
- 未运行游戏客户端。实景仍需对照相机移动、漏采、切区和缺分类表时的面板、遮罩及复制计数。
