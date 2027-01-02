# r18.5 引擎内部数据探针 · 自建世界遮挡图 · 自制 shpk 可行性

> 日期：2027-01-02（分支 `next/r18`）
> 关联：`docs/R18-NATIVE-RAIN-R0.md`（weather.shpk 常量缓冲槽位调查）

## 1. 引擎内部数据探针（常量缓冲只读采样）

**目标**：在不修改游戏渲染的前提下，把 FF14 原生着色器绑定的常量缓冲内容持续采样落盘，用于离线分析（例如天气参数如何随时间/区域变化、屋顶矩阵与材质参数的实际数值）。

**实现**（`EngineDataProbe.cs` + `Dx11ShaderHook.Engine.cs`）：

- 在原生天气着色器（`weather.shpk` 的 12 个 PS）被绘制时触发采样，读回当前绑定的常量缓冲：
  - VS 槽位 `b0..b5`（`VSGetConstantBuffers(0, 6)`）
  - PS 槽位 `b0..b2`（`PSGetConstantBuffers(0, 3)`）
- 每个槽位 250 ms 节流一次（键为 `stage*8+slot`），同一秒内相同内容（FNV-1a 64 哈希）去重只记一行并累计 `count`。
- 通过 64 字节 `STAGING` 缓冲 `CopySubresourceRegion` → `Map(READ)` 读回前 64 字节，按小端解出最多 16 个 float（不足补 0）。
- 采样只在立即上下文执行；延迟上下文只做 RainDraw 记录，不做引擎采样。
- 采集时长 120 秒或行数达到 16384 后自动停止并导出 CSV；可手动停止/重试导出。
- 入口：主界面「诊断与开发 → 风雨实验室 → 引擎内部数据探针（常量缓冲）」，导出目录为插件配置目录下的 `EngineData/`。
- 输出文件：`engine-data-{yyyyMMdd-HHmmss}-{guid}.csv`，表头 26 列：

```
second,zone,weather,rain,progress,stage,slot,byte_width,hash,count,v0..v15
```

其中 `stage`：`-1` 为每秒一条的环境行（`zone/weather/rain/progress` 来自游戏 `EnvState`），`0` 为 VS，`1` 为 PS；`hash` 为 FNV-1a 64 十六进制；`v0..v15` 为该次采样前 64 字节的 float 视图。

**边界**：探针是纯只读，不修改任何缓冲；`EngineDataProbe.Session` 是纯托管逻辑，已纳入 `SMSM.Tests`（R2.3）覆盖槽位、节流、去重、CSV 结构、短缓冲补零与导出流程。

### 1.1 首次实机采集结果（2027-01-02，区域 614）

- 导出文件 `engine-data-20270102-184416-1c09ba3e…csv`，469 KB，2,422 行、2,490 个采样，覆盖 t=0…120 秒；日志无 WRN/ERR，采样全程无缺样。
- **天气时间线**：t=0–61 天气 8（Showers/暴雨）；t=62 切到天气 4（薄雾，`progress≈0.0008`）；t=96 切回天气 8。
- **非雨天雨绘制停止**：t=83–95 共 13 秒所有槽位都没有任何采样——过渡到薄雾完成后 `weather.shpk` 的雨绘制完全停止，t=96 切回雨天立刻恢复。原生雨丝/雨滴完全由天气驱动。
- **`EnvState.Rain` 恒为 0**：即使天气 8 暴雨期间，环境行的 `rain` 列也一直是 0。本客户端里该字段不携带雨量，插件按天气 ID 分类（`WeatherClassifier.IsRainWeather`）是可靠信号，CSV 中这一列可忽略。
- **实际绑定槽位**：VS 只用 `b0..b3`（`b4/b5` 从未绑定），PS 只用 `b0..b1`（`b2` 从未绑定）。对照 R0 布局（VS0：`WorldView` b0、`WorldViewProj` b1、`RoofMatrix` b2、`GeometryParam` b3；PS：`CommonParameter` b0、奇数 PS 的 `DofCocParam` b1），本次场景只绘制了 **VS0 变体**，VS1/2/4/5、VS3/6/7 以及图集/阴影变体均未用到。
- **各槽位内容特征**（每槽只读前 64 B，250 ms 节流；除 t=83–95 外每秒每槽最多 4 个不同值，即缓冲每帧都在变）：

| 槽位 | 观察到的内容 |
| --- | --- |
| VS b0 / b1 | 相机矩阵类，每帧变化；b1 最后 4 个分量恰为 b0 第 3 行（`v8..v11`）的相反数；b0 的 `v12..v15` 是极小的非规格化数，疑似打包数据 |
| VS b2 | 仿射矩阵（末列 0,0,0,1），量级 ±0.02，其中一分量约 0.5；107 个有采样的秒里 59 秒保持单值、其余秒成批更新——屋顶矩阵或对象矩阵候选 |
| VS b3 | 三个正交单位向量 + 快速锯齿相位（`v3` 每 250 ms 约 +0.312，周期约 0.8 秒）+ 常量 0.2、0.04、0.08、30；`v15` 为约 50 秒慢锯齿。**正交基在 t=63–82 与 t=97–117 两段平滑转动，无绘制期间冻结，与天气过渡严格同步**——随天气混合的风向/雨丝倾角候选 |
| PS b0 | 基本恒定；`v8/v9` 缓慢漂移（0.0459→0.0445、0.1589→0.1454）；`v12/v13` 来回摆动（1.2284→1.0287→1.1155、0.3247→0.4631→0.3938）——环境/时间类慢变量 |
| PS b1 | 平时缓慢漂移，天气过渡期间明显混合：`v1` 0.470→0.746→0.490，`v7` 0.278→0→0.287，`v4/v5` 在过渡点阶跃——雾/雨天气混合权重候选 |

- **已知局限**：只读前 64 B、250 ms 节流，且未记录当前 VS/PS 变体，槽位与变体的对应关系是推断；后续可在采样时附带 VS/PS 指针哈希做精确归因。
- **世界遮挡图实机状态**：重载后 `world_roof_compute.bin` 加载成功（无 `CreateComputeShader failed`、无 WRN/ERR），配置中 `WorldRoofEnabled/RainHazeEnabled/EaveRainDripsEnabled` 已开启；scatter pass 是否运行与面板诊断文字无法从日志读取，需在游戏内面板确认。

## 2. 自建世界遮挡图（r18.5，`world_roof_compute`）

**动机**：原生 `weather.shpk` 的 RoofMap 只有 256×256（约 0.22–0.28 m/texel），檐边与廊下的雨线边界粗糙；且其生成 draw 尚未定位。既然性能不是约束，直接自建高精度图：

- **格式**：2048×2048 俯视网格，0.05 m/格，覆盖相机周围约 102.4 m 窗口（`WorldRoofTracker` 常量与着色器一致：`GridSize=2048, CellSize=0.05, HalfExtent=51.2`）。
- **散射通道**（`Shaders/Source/world_roof_compute.hlsl` → `world_roof_compute.bin`）：
  - 从当前 G-Buffer 深度反投影世界坐标（反 Z 深度，跳过天空），距离超过 `MaxDist` 跳过；
  - 只写朝上表面（法线 `n.y >= 0.25`，屋顶/地面/雨棚/树冠）；材质可用时按 `MatID >= 128` 过滤掉角色（32..63）；
  - 对高度做 `InterlockedMax(asuint(worldY + 8192))`，对新鲜度做 `InterlockedMax(Frame)`。
- **状态机**（`WorldRoofTracker.cs`）：首帧、相机切换、区域切换（`InvalidateRoofMap`）或相机偏离窗口中心超过 16 m 时重定心并清空两张 UAV（`ClearUnorderedAccessViewUint`）；每帧递增帧戳，超过 `MaxAgeFrames=300` 的格子视为失效。
- **消费**（`studio_fx_compute.hlsl`）：`RainExposure(pos)` 改为：
  - 原生 RoofMap 结果 `nativeOpen` 照旧计算；
  - `WorldRoofOpen(pos)` 以 5 点十字（±1 格）读取新鲜格子的高度，`open = 1 - smoothstep(0.05, 0.30, h - pos.y)`；
  - 有有效世界数据时取 **保守交集** `min(nativeOpen, wrOpen)`——深度散射只能看到可见表面，无法感知「相机在屋顶下」时的室内遮挡，因此世界图只允许收紧（把檐边切得更准），不允许放开原生图已判定的遮挡；无有效数据时回退原生结果。
- **管线绑定**：`studio_fx` 新增 `b6 WorldRoofParams`、`t12 WorldRoofHeightTex`、`t13 WorldRoofFrameTex`；`SsgiPipeline` 在 StudioFX 之前插入散射通道（`b0` 相机快照、`b1` 世界图参数、`b2` LightDraw 快照；`t0..t2` 深度/法线/材质；`u0/u1` 高度/帧戳），调用者 CS 绑定保存/恢复窗口相应扩为 7 个 CB、14 个 SRV。
- **开关**：配置项 `WorldRoofEnabled`（默认关），界面「风雨实验室 → 高精度世界遮挡图（r18.5 实验，0.05m/格）」，开启后显示原点/帧号/清空与重定心计数。

## 3. 游戏资源热挂载与自制 shpk（Penumbra 可行性）

**结论**：Penumbra 的 VFS 可以把游戏资源文件（含 `.shpk` / `.shpk` 对应的着色器包）按路径热替换成自制版本，不需要重启客户端；但「换进去就能跑」只对**接口完全兼容**的 shpk 成立，真正自制 shpk 的难点不在挂载，而在 ABI 与变体体系。

要点：

1. **挂载层（Penumbra VFS）**：Penumbra 以虚拟文件系统拦截游戏对资源包的读取，支持在游戏运行时替换/新增文件，也包括着色器包（shpk）和着色器字节码。前提是路径、文件名与游戏期望一致，且修改后需要触发对应资源的重新加载（例如重新进入场景或等待游戏重新编译/加载着色器缓存）。
2. **shpk 容器**：FF14 的 shpk 是自定义容器（魔数 `0x0E01` 等版本），包含着色器阶段字节码（DXBC）、材质/节点参数布局、常量缓冲绑定、纹理槽位、渲染状态与大量变体/子视图（subview、pass、key）。社区工具（如 WorldTextureEnhancement 的 `ShpkFile.cs`、Penumbra 自身）能解析和重打包这一格式，可作为参考实现。
3. **真正必须匹配的 ABI**：
   - 每个 pass/变体所期望的顶点输入布局与顶点着色器输出（VS→PS 的插值寄存器签名）；
   - 常量缓冲的寄存器槽与**字节级布局**（例如 weather.shpk 的 VS `b0..b5`、PS `b0..b2`，`g_RoofMatrix`、`g_MaterialParam` 等），以及游戏通过 `ConstantBuffer` 上传的数据结构；
   - 纹理槽位与采样器（SRV 类型：`Texture2D`/`Texture3D`/`TextureCube`/`Texture2DArray`，格式是否 `R32_UINT` 等）；
   - 混合/深度/剔除等渲染状态、MRT 输出数量与格式（GBuffer 的 RTV 布局）；
   - 变体 key 与游戏选择变体的条件一致，否则会出现「换上去但游戏没选到你的变体」。
4. **更可控的替代路线（本项目已采用）**：不替换资源文件，而是在 DX11 层 hook `ID3D11Device::CreatePixelShader` / `CreateVertexShader` 与 `PSSetShader` / `VSSetShader`，按 DXBC 哈希识别原生着色器并在绑定时换成自制的 DXBC（`fxc /T ps_5_0|cs_5_0`）。本项目现有原生雨替换（`Dx11ShaderHook.Rain.cs`）与全部计算通道（SSGI/StudioFX/SSR/Froxel 等）都走这条路线——无需处理 shpk 容器与变体表，只需匹配被替换着色器的 CB/SRV 布局，就能直接读写原生绑定数据（引擎数据探针正是利用这一点）。
5. **建议**：
   - 短期：继续用 hook + 自制 DXBC 的方式扩展（例如把 `RainExposure` 替换为基于 `world_roof_compute` 的世界遮挡结果，或在原生 PS 之上做后处理）；
   - 中期：若确实需要替换整个 shpk（例如新增材质通道、改变 GBuffer 写入），先以 Penumbra VFS 热挂载一个**仅替换字节码、保持接口不变**的 shpk 做验证，再逐步扩展变体；
   - 长期：把自制 shpk 的变体 key/节点参数与游戏数据（通过引擎探针读到的 CB 值）对照，建立可复现的打包脚本，并保留 hook 方案作为回退。

**风险提示**：Penumbra 的 VFS 替换与游戏版本更新强耦合，shpk 格式和变体表随资料片变化；热挂载的自制 shpk 若变体 key 不完整，可能导致模型不渲染或材质丢失。开发期建议始终保留「关闭自制资源」的开关，并用引擎数据探针核对实际绑定的常量与槽位。
