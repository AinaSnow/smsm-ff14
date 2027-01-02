# SMSM r18 风雨与屋檐滴水 · 当前进展、实测瓶颈与交叉评审议题

> **分支**：`next/r18`（当前 HEAD：`3f306d0`，基于 `r17` 正式版 `0057a38`）  
> **状态**：Release 构建 0 警告 0 错误；`SMSM.Tests` 543/543 全绿；迁移测试 48/48 全绿；`eave_anchors.bin` 与 `studio_fx_compute.bin` 已与 `bin/Release/Shaders/` 哈希同步。  
> **目的**：整理 P0–P3 已完成实现、v3→v5 实机截图暴露的真实上限与痛点，供 Astra 交叉评审与共同制定下一步技术路线。

---

## 一、已完成内容（按提交脉络）

| 提交 | 内容摘要 |
|---|---|
| `eafc5ed` | 初版 3D 世界坐标屋檐雨帘/滴水原型（`studio_fx_compute.hlsl` DDA + RoofMap 高度断崖探测）。 |
| `94165bd` | **Astra P0 + P1 v1–v3 落盘**：`docs/R18-WIND-RAIN.md`；UI 统一收口到「诊断与开发 → 风雨实验室」；`WeatherProbe.cs` + `WindRainPreview.cs` + `tools/analyze_weather.py`；延夏 2,004 条 Anamnesis 实采（证实 `EnvState.Rain` 全程为 0、过渡固定 20s）；`160×160` RGBA32F GPU 环形锚点缓存 `UpdateEaveAnchors`（`eave_anchors.bin`）+ 32m 动态步数 + 双侧复核。 |
| `164cca0` | **P1 v4 + P2/P3 核心**：8 方向平滑内法线 `N` + 纹素米距 `texelM` 自适应采样 + 屋面坡度外推（修洋红偏低）+ 檐外双点地坪贴合（修金色悬空）+ 切向连续性树冠过滤 + 收紧旋转防抖回退；`WeatherStateTracker` 补齐 P2 帧率无关动态雨量、阵风 `LiveWindXZ` 与屋檐排水 `LiveEaveDrainage`（严格退场顺序：空中雨丝 ~1.4s → 屋檐排水 ~5.5s → 地面变干 ~9.1s）；`ApplyEaveRainDrips` 升级为 O(1) 逆运动学多水滴物理（2m/5m/10m+ 零半空消失）+ 抛物线风偏（檐口锚点 0 偏移）。 |
| `efc3308` | **v4.1 精修**：将 8 方向检测从 `stepNear (~0.28m)` 移至 `stepMid (~0.58m)`，消除轴对齐屋檐斜向投影仅 `0.20m` 导致的 `highCount < 2` 死区（修复门廊正面缺口）；水珠改为背景折射 + 弯月暗边 + 亮度自适应高光。 |
| `3f306d0` | **v5 檐底与氛围重构**：屋面坡度外推到最外檐口后再下移 `-0.14m` 对齐檐板底沿、渲染上限收死 `+0.005m`；切向过滤拉长至 `0.55 / 1.10 / 1.65m` 三点 + 深层屋顶验证；引入世界低频聚流噪声 `runoffCluster` 将连续水柱压缩为 11–14% 稀疏自然汇流丝滑玻璃水帘 + 落地持续微雾；独立水珠改为 `g = 5.4` 与 2:1–3.2:1 饱满玻璃水珠比例。 |

### 核心代码落点
- **GPU 锚点缓存与渲染**：`src/SMSM.Dalamud/Shaders/Source/studio_fx_compute.hlsl`
  - `ProbeEave`：`L506–L695`
  - `UpdateEaveAnchors`：`L699–L723`（入口编译为 `eave_anchors.bin`）
  - `ApplyEaveRainDrips`：`L725–L948`（入口在 `main` `L1802` 调用）
- **管线与常量缓冲**：`src/SMSM.Dalamud/SsgiPipeline.cs`（`StudioAtmoParamsCb` 新增 `EaveWindX, EaveWindZ, EaveStreamRatio, EavePad`）、`src/SMSM.Dalamud/GpuTargetSet.cs`（双缓冲 `160×160 RGBA32F`）、`src/SMSM.Dalamud/IniParamsState.cs`
- **P2 风雨与排水状态机**：`src/SMSM.Dalamud/WeatherStateTracker.cs`、`src/SMSM.Dalamud/WindRainPreview.cs`、`src/SMSM.Dalamud/Plugin.cs`
- **UI 与测试**：`src/SMSM.Dalamud/MainWindow.cs`（风雨实验室）、`tests/SMSM.Tests/R18Regression.cs`（共 37 项 r18 专项断言）

---

## 二、已通过实机验证的效果（延夏·茨菰村，暴雨）

1. **大面积静态误判显著改善**：v4 之后，草地、低矮灌木、岩石、普通树木的误识别基本消失；金色落点贴地稳定，不再悬在门槛上方。
2. **锚点缓存与视距稳定**：32m 视距 + `160×160` 世界坐标环形缓存有效消除了拉远/俯视整排消失与转镜头掉线。
3. **夜景檐下向外的氛围已初具雏形**：在夜晚站于木梁/门廊下方往外看时，前景木梁自然遮挡屋檐上沿，几道半透明垂落水帘在暗背景衬托下已较接近参考视频中的“雨夜避雨”观感。
4. **P2 逻辑与离线回归完整**：雨停退场顺序（雨丝 → 屋檐细流先停、单滴缓停 → 地面变干）、60/120 FPS 帧率无关性、换区清零、2/5/10m 落差水滴飞行完整性均通过离线验证。

---

## 三、当前碰到的核心问题与硬瓶颈

结合延夏白天近景、松树旁、门廊木拱与夜晚仰视四组实机截图，暴露出 **4 个结构性痛点**：

### 问题 1：`RoofMapTex`（256×256 8-bit 顶视深度图）的 25cm 精度与语义硬上限
- FF14 屋顶图每纹素约 **0.22–0.28m**，且屋顶、宽大松树枝冠、岩石悬崖全部混在同一张单层顶视高度图里，没有任何材质 ID 或模型分类。
- **滤树 vs 留斜檐的两难**：
  - v4.1 放宽切向高度容差到 `0.42 / 0.65m` 时，门廊飞檐能出，但**宽大松树冠 + 岩壁悬崖**也会漏出几道连续水柱；
  - v5 收严到 `1.65m` 水平切向（`0.25 / 0.36 / 0.50m`）后，松树被压住了，但**带斜坡的山墙侧檐（沿切向自身呈 25–35° 爬升）**被整排误杀，导致木拱屋檐大片空缺。
- **近看仰视视差穿帮**：由于 `dripXZ` 与真实檐板外沿总存在 5–30cm 水平量化误差，当玩家站在廊外/低机位仰视飞檐时，视差会让水帘最上端微微高出木檐底边、露在天空或瓦片上（而在廊内被前景横梁挡住顶部时则不明显）。

### 问题 2：夜景/暗部下独立水珠与水花几乎“隐身”
- v4.1/v5 为解决暗处水珠偏乳白的问题，把水珠和落地水花亮度强绑定到场景线性亮度 `bgLum`。
- 在**夜晚暗雨场景**（`bgLum ≈ 0.01–0.03`）下，饱满水珠和地面微溅水几乎完全暗掉，肉眼只能看到几道微弱竖向水帘，缺乏“晶莹雨珠滴落 + 溅起水花”的生命力；反之若提高常量加白，白天阴影里又会重新显得像假白点。

### 问题 3：整体“雨夜/雨天氛围感”单靠屋檐滴水撑不起来
- 对比用户参考的 Minecraft 演示（暗色低频木屋 + 室外柔和明亮水汽雨帘 + 大尺寸晶莹水滴 + 活跃水面水花），FF14 的高噪点原生斜雨丝 + 高频石板/木纹贴图会迅速吞掉小尺寸水滴。
- 当前画面中**廊外庭院空气过“干”**、**湿润地面缺少雨滴砸地溅起的动态小水花**，仅有稀疏几根屋檐垂线时，用户直观反馈是“氛围还是差点意思”。

### 问题 4：性能与渲染架构尚未做实机压测与收口
- 目前 `ApplyEaveRainDrips` 仍是全屏每像素 2D DDA 步进（`visitLimit` 最远 32m，约 80–110 步），尚未在 1080p/1440p 记录开/关的 GPU 帧时差值。
- 尚未验证高密度主城（如格里达尼亚、黄金港、海都）多栋复杂建筑叠加下的帧时与误判率。

---

## 四、希望与 Astra 集思广益的 5 个核心问题

1. **斜山墙 vs 树冠的几何判定**：
   - 在 `ProbeEave` 仅靠 `RoofMapTex` 的前提下，把切向高度检验从「绝对水平差 `|hr - hIn2|`」改为「**切向一阶线性拟合残差**（允许沿檐口恒定斜率爬升，但要求二阶曲率/残差 `|hr2 - (2*hr1 - hIn2)| < 0.18m` 且 3 点断崖连续）」，是否能在**放过斜山墙木檐**的同时继续稳定拦住不规则松树冠？
   - 或者，是否值得评估在 `studio_fx_compute.hlsl`（或独立轻量 pass）中结合**屏幕可见深度/法线/材质 ID**，甚至客户端侧轻量射线碰撞（`BGCollisionModule`）作为更精准的屋檐真源？成本与稳定性是否划算？

2. **产品方向取舍：屋檐滴水该“深挖”还是“降级为点缀 + 转向整体风雨氛围”？**
   - 考虑到 `256×256` RoofMap 的 25cm 物理天花板，是否应该：
     - **把屋檐滴水定位为中近景氛围点缀**（接受近贴仰视时的轻微 RoofMap 量化限制，或只在柔和雨帘+饱满挂珠上打磨，避免强行追求 MC 体素级严丝合缝）；
     - 同时把 r18 主力效果转向 **RoofMap 100% 拿手且零穿帮的三大氛围层**：
       1. **檐外分层 3D 风驱动雨雾与微光雨帘**（复用 r17 100% 稳定的 `StabilizedRoofTex`，檐内干爽通透、檐外有阵风斜扫的立体雨幕与灯笼/光源局部散射）；
       2. **室外地面实时雨滴溅水微雾 + 积水涟漪强化**（紧贴深度缓冲，只在 `roofOpen > 0.5` 的露天地面/水面触发，零悬空、零树冠误判）；
       3. **完整 P2 动态风雨曲线联动**（细雨 → 阵风骤雨 → 雨停缓干）。

3. **夜景水珠既不隐身、又不发假白的着色方案**：
   - 在线性 HDR 下，如何基于屏幕全局/天空环境光估算（或 `FogAutoSkyMatch` 类似的顶部天空采样 + 局部高光邻域 max 亮度）给水珠与水花做**昼夜自适应镜面反射底光**，避免白天死白、夜晚隐身？

4. **渲染架构演进（DDA vs 实例化/屏幕空间网格）**：
   - 既然 `UpdateEaveAnchors` 已经在 GPU 上维护了 `160×160` 世界锚点图，后续如果保留屋檐滴水并加入动态风偏，是否应从**全屏每像素 2D DDA** 改为 **AppendBuffer/IndirectDraw 实例化 3D Billboard/Ribbon（深度测试）**，既把像素开销压到近乎 0，又彻底消除 DDA 2D 单元格宽度对强风斜吹的限制（目前 `windShift` 被限死在 `±0.18m` 以免跨格裁剪）？

5. **原生雨丝叠加冲突**：
   - FF14 原生 `weather.shpk` 雨丝密度固定且偏杂乱；在 r18 动态雨量系统下（如小雨 20% vs 暴雨 100%），是否值得调研通过替换/调制 `weather.shpk` 参数来真正控制原生雨丝密度与风偏，而不是只做加法叠加？

---

## 五、快速复现与查阅路径

- **设计总纲与实测记录**：[R18-WIND-RAIN.md](./R18-WIND-RAIN.md)
- **关键源码**：
  - [studio_fx_compute.hlsl](../src/SMSM.Dalamud/Shaders/Source/studio_fx_compute.hlsl)（`ProbeEave` / `UpdateEaveAnchors` / `ApplyEaveRainDrips`）
  - [WeatherStateTracker.cs](../src/SMSM.Dalamud/WeatherStateTracker.cs) & [WindRainPreview.cs](../src/SMSM.Dalamud/WindRainPreview.cs)
  - [SsgiPipeline.cs](../src/SMSM.Dalamud/SsgiPipeline.cs) & [IniParamsState.cs](../src/SMSM.Dalamud/IniParamsState.cs)
  - [R18Regression.cs](../tests/SMSM.Tests/R18Regression.cs)
- **实测场景**：延夏 · 茨菰村（Zone 614，X30.8 Y19.5 附近，Anamnesis 切暴雨 #8，分别测白天与夜晚、廊外俯视与廊内仰视）。
