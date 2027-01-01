# FF14 8.0 Evercold Benchmark 着色器静态审计与适配计划

- **审计日期**：2027-01-01
- **7.x 对比基线**：`E:\SteamLibrary\steamapps\common\FINAL FANTASY XIV Online`（客户端版本 `2026.11.25.0000.0000`）
- **8.0 审计样本**：`C:\Users\AinaSnow\Downloads\ffxiv-evercold-bench`（Evercold Benchmark，离线读取 `game/sqpack/ffxiv/050000.win32.index2` + `dat0`，零注入）
- **状态**：仅完成离线静态审计与适配规划；实际代码改动待 8.0 正式版与 Dalamud 就绪后实机复核落地。

---

## 1. 核心结论

1. **SMSM 90% 的管线与入口在 8.0 中逐字节未变**：主合成入口 `ToneMapping.shcd`、其余 3 枚后处理替换目标、3D 屋顶图 `weather.shpk`、水面 `water.shpk`、原生运动矢量链路以及 `g_CameraParameter`（944B）全部保持原样。
2. **唯一直接影响 SMSM 的改动集中在 `directionallighting.shpk`**：SE 将 `g_ShaderTypeParameter`（256 × 128B = 32768B 材质类型表）从 SRV `t2`（`StructuredBuffer`）迁移至 Constant Buffer `b2`，造成 `t2..t7` 与 `b2..b7` 发生对称的 ±1 槽位平移，并改变了 2 枚太阳法线阴影替换目标的哈希。
3. **S03 安全机制实战验证有效**：现有 `DxbcInspector.IsLayoutCompatibleForFallback` 在真实 8.0 `directionallighting.shpk` 样本上准确检测出 `b2`（400B → 32768B）布局差异并拒绝盲替，避免了渲染损坏。

---

## 2. 逐项静态比对明细

### 2.1 六个原生替换目标

| 目标 | 路径 / 变体 | 7.x 哈希 | 8.0 Evercold 哈希 | 判定 |
|---|---|---|---|---|
| 色调映射主入口 | `shader/sm5/posteffect/ToneMapping.shcd` | `72a656dfd52149ad` | `72a656dfd52149ad` | **逐字节一致**（`b0=16B, b1=32B`） |
| 暗角去色带抖动 | `shader/sm5/posteffect/Vignetting.shcd` | `782e995758bf001d` | `782e995758bf001d` | **逐字节一致**（`b0=32B`） |
| 太阳光束径向模糊 | `shader/sm5/posteffect/RadialBlur.shcd` | `91f970e6bbe57d99` | `91f970e6bbe57d99` | **逐字节一致**（`b0=32B, b1=16B`） |
| GPose 景深散景 | `shader/sm5/posteffect/DepthOfFieldDiscBlur_Update.shcd` | `00f2b6068017c6c6` | `00f2b6068017c6c6` | **逐字节一致**（`b0=32B`） |
| 太阳法线阴影（标准） | `directionallighting.shpk` `PS[2]` | `8b384acd7a03c836` | **`dc9f4ae6f8620b98`** | **槽位平移，需重打补丁** |
| 太阳法线阴影（高光） | `directionallighting.shpk` `PS[11]` | `e9f57e0834b642f5` | **`043fa0452839f160`** | **槽位平移，需重打补丁** |

### 2.2 核心捕获与依赖着色器

| 路径 | 7.x vs 8.0 状态 | 关键绑定与备注 |
|---|---|---|
| `shader/sm5/shpk/weather.shpk` | **逐字节一致**（12 PS / 8 VS 全部 SAME） | 3D 顶视屋顶图 `g_RoofSampler.T`、`g_RoofMatrix`、`g_MaterialParam` 完全未变 |
| `shader/sm5/shpk/water.shpk` | **逐字节一致**（777/777 PS） | PreWaterDepth 水面排除逻辑直接可用 |
| `shader/sm5/shpk/shadowmask.shpk` / `verticalfog.shpk` | **逐字节一致** | 无变化 |
| `shader/sm5/posteffect/GlareSource.shcd` | **逐字节一致** | `t2=sDepthPrev.T`, `t3=sVelocity.T` 不变 |
| `shader/sm5/posteffect/DepthOfFieldDownScale_Update.shcd` | **逐字节一致** | `t2=sVelocity.T`, `t3=sDepthPrev.T` 不变 |
| `shader/sm5/posteffect/CameraMotionBlur.shcd` / `CameraVelocity.shcd` | **逐字节一致** | 不变 |
| `shader/sm5/compute/ScreenSpaceVelocity.shcd` | **逐字节一致** | `g_CameraParameter = 944B`，矩阵布局不变 |
| `shader/sm5/compute/TscmaaProcessTAACandidatesFullScreen.shcd` / `GtaoTAA.shcd` | **逐字节一致** | 不变 |
| `shader/sm5/posteffect/Sun.shcd` / `Sky2.shcd` / `ToneAdjust.shcd` / `ToneMapLut.shcd` / `AdaptLum.shcd` | **逐字节一致** | 不变 |
| `shader/sm5/posteffect/Fog_GU.shcd` | **已修改**（`093e36b70986ae62` → `b75d53844771e32a`） | 新增 `t4=g_SamplerGBuffer1.T`，读取 `r0.w` bit 7 做提前零雾返回 |
| `bg.shpk` / `character.shpk` / `terrain.shpk` | **已重编译**（PS 数量分别保持 3850 / 1038 / 486） | SMSM 不替换这些包，仅依赖它们写入的 G-Buffer（待 8.0 实机复核 GBuffer1 位语义） |

### 2.3 `directionallighting.shpk` 槽位对照表

`directionallighting.shpk` 保持 `1 VS + 23 PS`，但 `g_ShaderTypeParameter` 从 SRV 改为 CB：

| 逻辑资源 | 7.x 槽位与类型 | 8.0 槽位与类型 | 字节大小 |
|---|---|---|---|
| `g_CommonParameter` | `b0` (CB) | `b0` (CB) | 64B（不变） |
| `g_CameraParameter` | `b1` (CB) | `b1` (CB) | 944B（不变，含 `m_ViewMatrix`~`m_JitterVelocity`） |
| `g_ShaderTypeParameter` | `t2` (StructuredBuffer SRV) | **`b2` (CB)** | **32768B**（256 × 128B，内部字段偏移不变） |
| `g_LightParam` | `b2` (CB) | **`b3` (CB)** | 400B（内部字段 392B 不变） |
| `g_LightDrawParam` | `b3` (CB) | **`b4` (CB)** | 16B（不变） |
| `g_CloudShadowMatrix` | `b4` (CB) | **`b5` (CB)** | 64B（不变） |
| `g_DirectionalShadowParameter` | `b5` (CB) | **`b6` (CB)** | 96B（不变） |
| `g_FakeSpecularParam` | `b6` (CB) | **`b7` (CB)** | 96B（不变） |
| `g_SamplerDepth.T` | `t0` (SRV) | `t0` (SRV) | 不变 |
| `g_SamplerSubsurfaceKernel.T` | `t1` (SRV) | `t1` (SRV) | 不变 |
| `g_SamplerGBuffer.T` (Normal) | `t3` (SRV) | **`t2` (SRV)** | 前移 1 槽 |
| `g_SamplerGBuffer1.T` (Material) | `t4` (SRV) | **`t3` (SRV)** | 前移 1 槽 |
| `g_SamplerGBuffer2.T` (Albedo) | `t5` (SRV) | **`t4` (SRV)** | 前移 1 槽 |
| `g_SamplerGBuffer4.T` (Tangent) | `t6` (SRV) | **`t5` (SRV)** | 前移 1 槽 |
| `g_CloudShadowSampler.T` | `t7` (SRV) | **`t6` (SRV)** | 前移 1 槽 |
| `g_SamplerShadowMask.T` | `t8` (SRV) | **`t7` (SRV)** | 前移 1 槽 |

---

## 3. 8.0 带来的红利与机会

1. **极低迁移成本**：后处理、屋顶图、水面、运动矢量与相机矩阵全数未动，8.0 上线后只需处理 `directionallighting` 的单点槽位兼容和 2 枚阴影补丁，可快速恢复全套功能。
2. **完整明文材质参数表（7.x / 8.0 通用）**：反汇编 `directionallighting.shpk` 获得了 `ShaderTypeParameter` 全部 128B 字段定义（`LightingType`、`SubSurfaceProfileID`、`SubSurfaceWidth`、`BackScatterPower`、`SheenRate`、`SheenTintRate`、`SheenAperture`、`UseSubSurfaceRate`、`HairScatterColorShift`、`HairSpecularShift`、`FurLength`、`HairRoughnessOffsetRate`、`SubSurfacePower`）。后续无需硬编码猜测，即可让 SSSS 精确读取每个材质的次表面宽度与强度，并让 SSR/高光识别丝绸光泽（Sheen）与毛绒（Fur）。
3. **原生材质感知免雾标记参考**：8.0 `Fog_GU.shcd` 引入了对 `g_SamplerGBuffer1.T` bit 7 的零雾剔除，待 8.0 正式版实机验证其语义后，SMSM 的 3D Froxel 体积雾也可直接复用，避免特殊物体被错误蒙雾。

---

## 4. 8.0 正式版适配实施计划（待 Dalamud 8.0 就绪后执行）

1. **Step 1 · `GBufferCapture` 双布局自动探测（7.x / 8.0 共存）**
   - 在 `directionallighting.shpk` 捕获入口检查 `PSGetConstantBuffers(2)` 大小：
     - `ByteWidth == 32768` → 识别为 **8.0 布局**：Normal/Material/Albedo 取 `t2/t3/t4`，`LightParam`/`LightDrawParam` 取 `b3/b4`，并将 `b2` 拷贝至 SMSM 自管 32KB `StructuredBuffer`（或 `ByteAddressBuffer`/CB）供下游统一读取；
     - 否则保持 **7.x 布局**：Normal/Material/Albedo 取 `t3/t4/t5`，`ShaderTypeParameter` 取 `t2`，`LightParam`/`LightDrawParam` 取 `b2/b3`。
   - **收益**：下游所有 Compute Shader（`studio_fx_compute`、`ssr_compute`、`ssgi_compute`、`froxel_fog_compute`、`roof_temporal`、`bloom_compute`）零改动即可同时跑在 7.x 与 8.0。
2. **Step 2 · 重打两枚太阳法线阴影替换 Shader**
   - 在 8.0 正式版 `directionallighting.shpk` 中核对 `PS[2]`（Benchmark 为 `dc9f4ae6f8620b98`）与 `PS[11]`（Benchmark 为 `043fa0452839f160`），用现有法线阴影脚本基于 8.0 字节码重编并注册为 8.0 槽位条目。
3. **Step 3 · 8.0 实机复核清单**
   - 核对正式版 `ffxiv_dx11.exe` 与 Benchmark 的 6 个目标哈希是否一致；
   - 在 `诊断与开发` 页签用 `G-Buffer 材质槽位探测` 核实 8.0 运行时 `t0..t7` 格式、分辨率以及 `GBuffer1` bit 7（`MatID >= 128`）在角色/环境/特殊材质上的语义是否保持不变；
   - 验证常规场景、副本、GPose、雨雪屋檐、过场与 FSR/DLSS/TSCMAA 下的端到端渲染与 GPU 耗时。
