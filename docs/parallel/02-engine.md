# r13.x 引擎拆分与接线

[返回并行开发索引](README.md) · [任务依赖图](delivery.svg) · [运行时架构](architecture.svg)

S05 交付离线基线后先做 E00。公共接口仅由集成负责人修改。迁移期间沿用原始 Studio → DoF → SSGI → SSR → Bloom → ToneMapping 顺序。提取任务在新文件交付可独立验证的实现，接线任务再切换调用点，避免多方同时编辑原文件。

写入范围相对 `src/SMSM.Dalamud/`，`@` 表示仓库根目录。每项另有独立测试与交接目录，详见索引。依赖列列出直接前置，空格表示全部满足。

| ID | 依赖 | 独占写入范围 | 工作与交付物 | 验收及边界 |
|---|---|---|---|---|
| **E00** | S05 | `Contracts/`、`@tests/NativeHarness/` | 固定帧输入、资源所有权、Pass 描述、参数元数据和诊断事件的首版契约，提供最小离线测试宿主和示例 Pass | 用假帧运行缺资源直通、正常执行、释放三个用例。公布构建命令、测试发现规则、接口版本及示例输出 |
| **E01** | E00 | `Rendering/Resources/` | 从 EnsureTarget、CreatePingPongTarget、ReleaseTarget 提取纹理池。键包含尺寸、格式、用途，分离历史与临时资源 | 重复申请复用、部分创建失败、尺寸变化、关闭和重复释放。历史不可与同帧写入目标别名 |
| **E02** | E00 | `Rendering/Profiler/` | 从 CreateGpuTimerQueries、TryReadOldestGpuTimer 抽出异步计时和分段计数，输出采样覆盖状态 | 即时上下文延迟读取，延迟上下文无查询。缺样、失效和耗时为零可区分 |
| **E03** | E00 | `Rendering/Scene/`、`Shaders/Source/Common/` | 抽离 CaptureGBufferOnRenderThread 与相机快照语义，输出标准深度、法线、HDR、矩阵和有效性。定义公共 HLSL 读取函数 | 已知投影往返测试，资源缺失、尺寸不匹配、陈旧帧均可识别，不覆盖已有 Common.h |
| **E04** | E00 | `Rendering/History/` | 把 S01 的连续性规则提取为按效果和视图区分的历史管理，关联相机与数据帧 | 两种效果独立重置，跳帧、变分辨率和失效后不读旧数据 |
| **E05** | E00 | `Rendering/Graph/` | 实现 Pass 依赖图、稳定排序、必需及可选输入、裁剪和失败回退。先用假资源测试 | 发现环与重复写入，关闭无消费者效果不申请专属资源，缺输入不污染后续输出 |
| **E06** | E00 | `Parameters/`、`Configuration.cs` | 注册稳定 ID、默认值、单位、范围、插值及迁移。隔离手动值和临时值，兼容旧分享码 | 旧配置往返、缺字段、越界、未知 ID、自动化和追踪偏好不丢失。提交参数列表供 UI 使用 |
| **E07** | E00 | `Rendering/Passes/Studio/`、`Rendering/Passes/Dof/` | 迁移 Studio 和 DoF 的常量、输入输出、双阶段调度，保留上游颜色直通路径 | 四组开关组合下下游颜色来源正确，景深中间纹理不误用 |
| **E08** | E00 | `Rendering/Passes/Gi/`、`Rendering/Passes/Ssr/` | 迁移 SSGI、双边滤波和 SSR，使用历史接口和独立输出槽 | 关闭 GI 不影响 SSR。半分辨率与奇数尺寸边界正确，无历史时只读当前帧 |
| **E09** | E00 | `Rendering/Passes/Bloom/`、`Rendering/Passes/Composite/` | 迁移 Bloom、Halation、LUT 与最终合成绑定，保留原生替换接口 | 无深度、无 LUT、关闭泛光和全关时均有确定输出。检查 UI 前合成 |
| **E10** | E01 E02 E03 E04 E05 E07 E08 E09 | `SsgiPipeline.cs`、`RenderSettings.cs`、`Rendering/Engine/` | 负责人分批接入资源和各 Pass。保留原入口，先同序对照，验证后收拢重复实现 | 逐 Pass 比较绑定、调度次数与画面，检查上下文状态恢复。单项失败能切回上次通过的实现 |
| **E11** | E06 | `Automation/Rules/` | 实现规则求值、进入退出、冷却、渐变和来源查询，使用 S02 的反例集 | 手动锁定优先，时间轴退出恢复，地图天气冲突可解释，降档不写回用户配置 |
| **E12** | E02 E06 | `Quality/` | 独立质量控制器。结合有效 GPU 计时与 FPS 逐级调采样、分辨率、开关 | 短暂掉帧不振荡，CPU 受限和缺样时保留原因记录，恢复事件通知历史系统 |
| **E13** | E10 E11 E12 | `Plugin.cs`、`MainWindow.cs`、`Ui/Host/` | 负责人接入规则、质量控制和诊断，拆出简易、专业、开发面板入口，维护唯一注册点 | 同一参数由 UI、规则、分享码操作时最终值一致。全关、热重载、原版对比和旧预设回归 |
| **D01** | E02 E03 E05 | `Ui/Diagnostics/` | 提供资源、Pass 顺序、逐项耗时与缺失原因视图，用假数据独立预览 | 缺样不显示 0 ms，关闭诊断不继续读回。交给集成人注册 |
