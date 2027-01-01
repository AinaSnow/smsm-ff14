# SMSM Native Shader Studio — 双搭档精简协作指南

> **发布规则**　项目负责人明确批准发版前，线上仅允许推送 Git 分支。不得创建或发布 Release、推送发布标签、触发自动发版或更新线上插件分发。可以在本地构建 Release 配置、打包和验收。下文各阶段的发版计划均须遵守这条规则。

> 适用于当前实际协作阵容：**项目负责人（你） + 两位 AI 搭档**。
> 完整产品愿景见 [ROADMAP-NATIVE.md](ROADMAP-NATIVE.md)；若未来扩展到多并发 Agent，可按需查阅细粒度参考表 [docs/parallel/README.md](parallel/README.md)。

## 开发期与发版时的界面分工

- 新功能原型、未验收控件和调试工具统一放在「诊断与开发」，按功能分组。开发文档标明正式归属页，已发布的正常设置保留原位。
- 功能验收通过且获准正式发版时，将用户设置移回所属标签页。探针、调试线、原始缓冲信息和采样导出留在诊断页。
- 发版复核入口唯一、原配置和预设可用、视觉变更仍同步渲染、纯诊断操作不修改视觉预设，并同步实测手册。

---

## 一、双搭档双轨分工

不切 56 个微任务、不填冗长派工单，按**“能进游戏看到实际效果的一整块”**推进：

| 轨道 | 职责范围 | 典型任务 |
| :--- | :--- | :--- |
| **主研发 / 集成轨** | `src/SMSM.Dalamud/` 核心渲染、HLSL、UI 与 Release 打包 | 管线拆分、新 Compute Pass、Shader 编译与真机调优、版本发版 |
| **审计 / 工具 / 专项轨** | 代码审查、边界 Bug 挖掘、`tests/`、`tools/` 或独立垂直模块 | 像 `S01/S02/S03` 这种高价值边界审计、FF14 8.0 `ShaderAudit` 差异比对、独立原型模块 |

### 只留 3 条硬规矩
1. **单人写主入口**：同一时间只有一方修改主集成文件（`Plugin.cs`、`SsgiPipeline.cs`、`MainWindow.cs`、`Configuration.cs`），另一方做审计、工具、测试或独立新文件，避免合并冲突。
2. **两道自动化门禁**：每次提交前必须通过：
   - 离线测试全绿：`dotnet run --project tests/SMSM.Tests/SMSM.Tests.csproj -c Release`
   - 插件 Release 编译零警告零错误：`dotnet build src/SMSM.Dalamud/SMSM.Dalamud.csproj -c Release`
3. **先真机探明再固化接口**：涉及 FF14 内部缓冲（`r14` 材质槽位、`r15` 运动矢量、`8.0` 适配）一律先做真机只读探测，拿到真实格式和语义再写正式效果，无可靠数据时自动回退原生。

---

## 二、80/20 轻量引擎拆分策略（`r13.x`）

当前插件总共 ~6100 行 C#，**不推倒重写、不提前交架构税**，只拆真正臃肿的 `SsgiPipeline.cs`（~1440 行）：

1. **只切 4 刀（1 个回合完成，保持输出 100% 等价）**：
   - `GBufferCapture.cs`：专管 Depth / Normal /（未来 Material、MotionVector）/ Cur & Prev Camera 快照捕获；
   - `GpuProfiler.cs`：抽出 3 帧异步 DX11 Timestamp Query；
   - `GpuTargetSet.cs`：收拢重复的 Texture2D / UAV / SRV / Dynamic CB 创建与释放；
   - `SsgiPipeline.cs`（瘦身至 ~600 行）：专注按顺序调度各 Compute Pass 并绑定最终资源。
2. **暂缓过早抽象（按需演进）**：
   - **暂不做**字符串 ID 动态参数注册表与撤销/重做（`Configuration.cs` 强类型属性目前仅 ~476 行，留到 `r18` 时间轴关键帧真正需要时再引入）；
   - **暂不做**全套动态拓扑 `RenderGraph`（目前 5–6 个 Pass 物理顺序固定，清晰直调零开销；留到 `r19` 热插拔外部 `.hlsl` 时再升级）；
   - `MainWindow.cs` / `Plugin.cs` / `Dx11ShaderHook.cs` 保持现状，后续超过 ~1300 行时直接用 C# `partial class` 轻切文件，零重构风险。

---

## 三、精简 8 阶段路线

| 阶段 | 核心交付 | 状态 / 进入条件 |
| :--- | :--- | :--- |
| **r13** | Temporal SSGI、接触阴影、35mm 红晕、3D 体积光、三灯拖拽、面部锚点、过场模式、地图预设、内置 6 LUT、快捷键、性能保护 + `S01/S02/S03` 修复与 35 项离线测试 | **代码已就绪（`next/r13`）**，待真机走完验收清单后合并 `main` 发版 |
| **r13.x** | 上述 `SsgiPipeline.cs` 4 文件轻量拆分 | `r13` 发版后 1 回合完成 |
| **r14** | 真机探测 FF14 7.x G-Buffer 材质槽位 → **材质感知 SSR** + **皮肤次表面散射 (SSSS)** + 深度/骨骼球局部蒙版（真·逐对象 Stencil 分离降为独立研究，不阻塞发布） | 依赖 `r13.x` |
| **r15** | 真机探测 FF14 7.x **Motion Vector** → 零拖影动态 Temporal SSGI/SSR + 可选逐物体运动模糊 | 依赖 `r13.x`（可与 `r14` 交叉验证） |
| **r16** | **3D Froxel 体素体积雾**（160×90×64，含 3 盏虚拟灯散射）+ 世界坐标实时积雪 + 屋檐感知镜头雨滴 | 依赖 `r14` |
| **r17** | GPose 专业摄影棚（真骨骼锚点、多灯组预设、一键无损对比导出与工程保存） | 可随需求穿插提前做 |
| **r18 ~ r19** | 时间轴关键帧与进阶调色；热插拔本地 `.hlsl` 节点扩展（此时引入 RenderGraph 与参数绑定） | 按需推进 |
| **8.0 适配（独立支线）** | 复用 `tools/ShaderAudit` 与 DXBC 布局校验，随 8.0 Benchmark / 正式服样本按需触发 | 独立于 SMSM 版本号 |
