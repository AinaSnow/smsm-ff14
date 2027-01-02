# r18.5 引擎内部数据探针 · 自建世界遮挡图 · 自制 shpk 可行性

> 日期：2027-01-02（分支 `next/r18`）；2027-01-03 增补 §2.4 验证顺延与 §4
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

**动机**：原生 `weather.shpk` 的 RoofMap 只有 256×256（约 0.22–0.28 m/texel），檐边与廊下的雨线边界粗糙；其生成 draw 已定位（见 §2.1）。既然性能不是约束，直接自建高精度图：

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

## 2.1 原生屋顶图生成绘制定位（r18 Route A 第一步，2027-01-02）

**目标**：找到写入原生屋顶图资源的全部绘制，为后续把屋顶图重定向到自建 2048×2048 RTV 做准备。诊断全部只读（`Dx11ShaderHook.RoofDiag.cs` + `RoofMapDiagnostics.cs`），不影响渲染。

**原生屋顶图资源**（本次会话内指针稳定，重启游戏后会变）：

- 256×256 `B8G8R8A8_UNORM`，本会话资源指针 `0x1AEE2EEB960`；雨天每帧由 `ClearRenderTargetView` 清为 `(1,1,1,1)`（约 60 次/秒 = 1 次/帧），白色表示露天。
- `weather.shpk` 的 12 个 PS 只作为采样方读取它（`rainSample` 绘制约 60 次/秒）；屋顶图生成绘制从不经过 weather.shpk 的 PS 路径（`kind=RoofTarget` 始终为 0）。

**生成绘制（只在雨天出现，晴天完全不绘制）**：写入屋顶图资源的绘制共有 4 组 PS/VS，共用同一套固定管线状态——仅 1 个 RTV（RTV0 = 屋顶图资源）、视口 1 个 256×256、无 DSV、深度关闭、混合开启 `ONE+ONE / MIN`、写掩码 15、无 GS：

| PS | VS | Draw 类型 |
| --- | --- | --- |
| `shader/sm5/shpk/river.shpk[ps0]` | `river.shpk[vs0]` | DrawIndexed |
| `shader/sm5/shpk/water.shpk[ps0]` | `water.shpk[vs0]` | DrawIndexed |
| `shader/sm5/shpk/bg.shpk[ps1]` | `bg.shpk[vs2]` | DrawIndexed + DrawIndexedInstanced |
| `shader/sm5/shpk/terrain.shpk[ps1]` | `terrain.shpk[vs2]` | DrawIndexed |

- 没有副本搬运：`CopyResource` / `CopySubresourceRegion` / `ResolveSubresource` 针对屋顶图或小方形目标的计数为 0；没有延迟上下文生成绘制（`producerDeferred=0`）。
- 即屋顶图内容 = 清屏白色 + river / water / bg / terrain 四个包用 MIN 混合写入的值，单层 256×256 顶视高度图。

**检测方法**：

- Hook `ID3D11DeviceContext` vtable：`OMSetRenderTargets`(33)、`OMSetRenderTargetsAndUnorderedAccessViews`(34)、`CopySubresourceRegion`(46)、`CopyResource`(47)、`ClearRenderTargetView`(50)、`ResolveSubresource`(57)、`DrawAuto`(38)、`DrawIndexedInstancedIndirect`(39)、`DrawInstancedIndirect`(40)；另对每实例/延迟上下文的独立 vtable 变体做动态 hook（`Draw`/`DrawIndexed`/`DrawIndexedInstanced`/`DrawInstanced` 复用既有绘制钩子）。
- 判定规则：`OMSetRenderTargets` 时 RTV0 的资源是已学习的屋顶图资源，或尺寸为 128..512 的正方形（`IsSmallSquare`），即把该上下文标为 pending；随后的绘制记录 PS/VS/GS 指针、RTV0 尺寸/格式/资源、视口、DSV、混合与深度状态，并按完整签名去重（同一签名只记一次，名称变化会产生新签名）。
- 同一检测器在雨天还会抓到另外两个小方形目标（不是屋顶图）：256×256 `0x1AEE2EECCA0`（PS `shader/sm5/posteffect/CloudShadow.shcd` + VS `shader/sm5/posteffect/VSSampling4.shcd`，Draw，混合关，每帧清为 `(1,1,0,0)`，`0x1AEE2EEC1A0` 是同色清屏的 256×256 资源）；352×352 `0x1D4379E39A0`（PS `shader/sm5/shcd/PrimitiveUIPS.shcd` + VS `PrimitiveUIVS.shcd`，DrawIndexed，`SRC_ALPHA+INV_SRC_ALPHA/ADD`，每帧清为 `(0,0,0,0)`）。
- 雨天候选计数（含上述非屋顶图小目标）：候选 RTV 绑定约 240 次/秒，候选绘制约 4850 次/秒。

**着色器命名（只读诊断）**：

- `ResourceShaderScanner` 扫描 `ResourceCategory.Shader` 的全部 20 个 category map：运行时加载 60 个 `.shpk` + 203 个 `.shcd`（游戏数据共 64 个 ShaderPackage + 255 个 ShaderCode 文件），把每个 PS/VS 的 `DirectXObject` 指针登记为 `路径[psN]` / `路径[vsN]`。
- `VertexShader` 包装体的 `DirectXObject` 在偏移 0x70，`PixelShader`/`ComputeShader` 在 0x60：`.shcd` 顶点着色器必须按 DXBC stage tag 选择布局，否则登记到无效指针（表现为 VS 永远无名）。
- 名字表上限原为 8192，60 个 shpk 包的实际着色器对象总数超过 3 万，扫描途中被占满导致部分包（river / water / bg）没有名字——这正是早先 3 组 producer 显示未命名的原因。上限已提到 131072，并额外遍历 `Render.Manager.ShaderManager.ShaderPackageResourceHandles`（60 槽固定表）；修正后一次扫描登记 34246 个名字，4 组 producer 全部命名。

**下一步**：在 `OMSetRenderTargets` / `ClearRenderTargetView` 钩子里把屋顶图资源替换为自建 2048×2048 `B8G8R8A8_UNORM` RTV（同步把视口从 256×256 换成 2048×2048），并让高分辨率屋顶图进入雨着色器消费；原生 256×256 资源保留兼容回退。→ 已实现并实机验证，见 §2.2。

## 2.2 屋顶图 2048×2048 RTV 重定向（r18 Route A 实现，2027-01-02）

**思路**：不替换任何游戏资源，只在 DX11 层把原生屋顶图生产者的 RTV/视口/裁剪/清屏改到自建的 2048×2048 目标上，再把采样方（`weather.shpk` 雨着色器、工作室采图）的屋顶图 SRV 换成高分辨率版本。全部按「资源指针」识别，不依赖具体 shpk 名，对 4 组 producer 一视同仁。

**纯逻辑**（`src/SMSM.Dalamud/RoofRedirectPlan.cs`，链接进离线测试）：

- `HiResSize = 2048`；`ShouldRedirect(...)` 要求立即上下文、开关开启、高分辨率目标已建、RTV0 资源是已学习的原生屋顶图资源、原生尺寸为 128..512 的正方形且 `2048 % nativeWidth == 0`（256 → ×8）。
- `TryScaleViewport`：只缩放 `Width/Height > 0` 且不超过原生尺寸 + 0.5 的视口；大于原生尺寸的视口（如 1920×1080）原样透传。
- `TryScaleScissor`：只缩放落在原生边界内的非空裁剪矩形（floor/ceil）。
- `ShouldSwapRoofSrv`：仅在「重定向未激活」时把屋顶图 SRV 换成高分辨率 SRV（激活期间生产者若采样旧屋顶图不会被替换）。
- `IsAcceptableRoofCaptureSize`：128..2048 的正方形，供 `GBufferCapture.TryCaptureRoofMap` 放宽原有的 512 上限。

**Hook 与状态**（`src/SMSM.Dalamud/Dx11ShaderHook.RoofRedirect.cs`，`RoofDiag.cs` 调用）：

- 资源：`Initialize` 时 `EnsureRoofRedirectResources()` 创建 2048×2048 `B8G8R8A8_UNORM`（`DEFAULT`，`RENDER_TARGET | SHADER_RESOURCE`）纹理、RTV、SRV，清为 `(1,1,1,1)`，并 `RoofDiagnostics.NoteRoofResource` 登记（此后该资源上的采样也会被归类为 `RainSample`）。日志 `[SMSM] RoofRedirect ready 2048x2048 ... tex=.. rtv=.. srv=..`。
- 新 hook（`ID3D11DeviceContext` vtable）：`PSSetShaderResources`(8)、`RSSetViewports`(44)、`RSSetScissorRects`(45)；复用已有的 `OMSetRenderTargets`(33) / `OMSetRenderTargetsAndUnorderedAccessViews`(34) / `ClearRenderTargetView`(50) 钩子。
- `OMSetRenderTargets` / `AndUAV`：命中 `ShouldRedirect` 时把 RTV0 替换为高分辨率 RTV（其余 RTV 不变），置 `redirectActive`；否则置非激活并原样透传。`numViews == 0xFFFFFFFF` 原样透传不改状态。
- `ClearRenderTargetView`：清原生屋顶图时额外对高分辨率 RTV 执行同一清屏；原生清屏照常执行，原生 256×256 目标始终是有效回退。
- `RSSetViewports` / `RSSetScissorRects`：记录原始值；`redirectActive` 时把 256 视口/裁剪缩放为 2048 再下发；激活/取消切换时立即用缩放值/原始值重设一次，避免残留旧状态。
- `PSSetShaderResources`：`redirectActive == false` 时把任何指向原生屋顶图资源的 SRV 换成高分辨率 SRV（按 16 个一组分块，`srv → resource` 指针做缓存，上限 4096 条）。雨着色器 12 个 PS 的屋顶槽由此拿到 2048 图。
- 安全边界：所有替换只在立即上下文、开关开启、目标已建时生效；释放时先禁用三个新 hook，再等回调归零后释放 SRV/RTV/纹理与缓存。
- 开关：配置项 `RoofMapHiResRedirect`（默认开）；`Plugin.OnFrameworkUpdate` 每帧 `ShaderHook.SetRoofHiResRedirect(Config.RoofMapHiResRedirect)`；界面「风雨实验室」复选框「原生屋顶图 2048×2048 重定向（r18 Route A 实验）」，开启时显示「2048×2048 目标已就绪 / 未创建（回退原生 256×256）」与 `3D 屋顶图` 信息。
- 诊断：心跳行末尾新增 `redirect=(binds=.. clears=.. vp=.. scissor=.. srv=.. act=..)`（`RoofMapDiagnostics` 的 `RedirectBinds/Clears/ViewportScales/ScissorScales/SrvSwaps/Activations`）。

**实机验证（2027-01-02，延夏下雨，日志 `dalamud.log`）**：

- 构建 Release 0 警告 0 错误；离线测试 662 通过 0 失败（新增 R2.7：`RoofRedirectPlan` 各判定、2048 SRV 未登记为 `Other` / 登记后归类 `RainSample`、心跳计数格式）。
- 插件重载后日志：`RoofRedirect ready 2048x2048 B8G8R8A8_UNORM tex=0x1B30542C3A0 rtv=0x1B358534E20 srv=0x1B3287523A8`。
- 4 组 producer 的绘制记录全部变成 `rtv0=2048x2048 B8G8R8A8_UNORM res=0x1B30542C3A0 vp=1:2048x2048`（原生 256 的 `producer#10..#13` 只在学习到屋顶图资源之前短暂出现，属预期）。
- 雨着色器绘制记录：`new#2 kind=RainSample ... srv=2048x2048 B8G8R8A8_UNORM res=0x1B30542C3A0`，即 `weather.shpk` 的屋顶槽已采到高分辨率图。
- 心跳（5 s 窗口）：`redirect=(binds=2014 clears=2014 vp=2014 scissor=2014 srv=6040 act=2014)` ≈ 每秒 60 次 RTV 替换 / 清屏镜像 / 视口缩放 / 裁剪缩放（= 每帧 1 次），每帧约 3 次 SRV 替换（12 个雨 PS 中实际绘制的那些）；重载后无 warn/error/exception。
- 首版构建每帧记录 `RoofRedirect active/inactive`（约 120 行/秒，屋顶通道每帧开/关一次），已改为只记录前 4 次切换（提交 `da6422f`）。

**已知限制与后续**：

- 视觉收益（檐边/廊下雨线边界是否更细）尚未由用户目视确认；重定向只提高屋顶图分辨率，不改雨着色器本身。用户实机反馈「不太明显」，原因与后续见 §2.3。
- 工作室着色器与分辨率无关（`GetDimensions` / 归一化 UV），但 `roof_temporal` 的 PCF 核（±2 texel）与域扭曲（`0.90 / size`）在 2048 下世界空间尺度细了 8 倍，可能需要在视觉评估后重新调参；`GBufferCapture` 已接受 2048 采图，界面「3D 屋顶图」文本尚未单独核对。
- 生产者现在按 64 倍像素数着色（2048² vs 256²），按用户「不考虑性能」的约束暂不优化；如以后需要，可只对 bg/terrain 等重负载降级或加开关。
- 原生 256×256 目标仍每帧清屏并被写入（未重定向的绘制或关闭开关时），回退路径完整。

## 2.3 为什么 2048 重定向实机「不太明显」：消费链路分析（2027-01-02）

实机确认重定向生效（§2.2 日志：producer 写 2048、weather 采样 2048 SRV），但肉眼观感变化很小。逐条核对屋顶图的所有消费方后，原因如下（按影响大小排列）：

1. **只有屋顶轮廓（檐口）边界会变，内部和露天区域完全一样**。屋顶图是单层顶视高度图，只用于「这一点在屋顶上方还是下方」的遮挡判定；256→2048 不改变高度值本身，只把屋顶断崖（cliff）两侧的双线性过渡带从 1 个旧纹素（≈0.22 m，256 图覆盖约 56 m 窗口）缩到 ≈0.03 m。判定边界的位置变化最多约半个旧纹素（≈0.1 m），雨线是细、半透明、运动的，在 5–15 m 视距上只对应几个像素的截断线移动。
2. **高度精度没有变**：格式仍是 `B8G8R8A8_UNORM` + logit 编码，8-bit 量化步进不变（`studio_fx_compute.hlsl` 注释记录的约 0.35 m）。檐口检测里「屋顶高度 / 檐底高度」的误差主要来自这个垂直量化，而不是水平纹素大小；水平加密 8 倍不减少它。
3. **工作室自绘雨与檐滴的算法用不到 8 倍精度**：
   - `ProbeEave`（`studio_fx_compute.hlsl`）的采样步长有世界空间下限：`stepEdge = max(0.38, texelM*1.50)`、`stepMid = max(0.58, …)`、`stepDeep = max(0.94, …)`、`stepOut1 = max(0.30, …)`、`stepOut2 = max(0.62, …)`。256 图 texelM≈0.22 m 时乘出来已接近下限，2048 图 texelM≈0.03 m 时全部落在下限上——**步长完全不变**（0.38/0.58/0.94/0.30/0.62 m）。唯一变化是切向容差 `clamp(0.11 + texelM*0.44, 0.15, 0.24)` 从 ≈0.21 m 收紧到 0.15 m，对斜檐反而更严（可能少认几个锚点，不会多）。
   - 檐滴锚点按世界网格 `EAVE_CELL = 0.42 m`（160×160 环形单元）布置，位置量化在 0.42 m 格子上，远粗于 256 图的 0.22 m 纹素；屋顶图再细也不会移动锚点。
   - `RainExposure`（雨丝、雨雾、落地水花的露天判定）对原生图只做单次双线性采样 + `smoothstep(-0.002, 0.008, z - rc.z)`；开启 `WorldRoofEnabled`（当前配置为开）时取 `min(nativeOpen, wrOpen)`，而自建世界图（0.05 m/格）的 `smoothstep(0.05, 0.30, h - pos.y)` 有 25 cm 的软过渡带，边界柔和度由它主导；且雨丝/雨雾只在少量平面上做稀疏采样。
4. **21-tap PCF / 稳定化屋顶图 / 时间稳定器在雨天不运行**：`wantRoofTemporal` 要求 `SnowAccumulationAmount > 0.005` 或 `DebugViewMode` 为 2/3；`SampleFf14RoofOpenPcfWithEdge`、`SampleStabilizedRoof`、`roof_temporal.hlsl` 只服务于积雪覆盖率和调试视图。雨天走的是单次双线性采样（`RainExposure`、SSR 的 `SampleRoofOpenSsr`）。注意：若在雪天启用，2048 图会让 21-tap 核的笔刷范围从 ±2 旧纹素（≈±0.44 m）缩到 ≈±0.055 m、域扭曲 ±0.9 纹素从 ≈0.2 m 缩到 ≈0.025 m，届时积雪边缘的抗闪烁特性会改变，需要重新调核宽。
5. **SSR 遮蔽**（`ssr_compute.hlsl` `ComputeRoofShelterOpenness`）：5 个采样点固定在 ±0.42 m 十字偏移上，单次双线性采样，`smoothstep(0.08, 0.88, avg)`；分辨率变化只让雨湿/积水边界挪 ≈0.1 m，反射遮罩本身是平滑的。
6. **原生雨（`weather.shpk` 12 个 PS）**：屋顶图只用于每条雨丝的深度遮挡 discard；分辨率只改变檐口截断线的锐度（≈0.22 m 斜坡 → ≈0.03 m），不改变整体雨量、雨丝形状、亮度和运动。
7. **镜头雨滴**（`SampleFf14RoofOpenSingle`）当前配置关闭（`LensRaindropsEnabled=false`），不参与观感。

**结论**：2048 重定向把「屋顶图数据源」这一环修对了（生产、清屏、采样、采图全链路都是 2048），但当前消费方都是按 256 图设计的——步长下限、0.42 m 锚点网格、25–30 cm 的平滑带、8-bit 高度量化共同把收益吃掉了。要把它变成可见的改善，需要让消费方真正用上更细的纹素：

- **檐滴锚点细化**（最直接）：`EAVE_CELL` 0.42 m → 0.15–0.20 m，`ProbeEave` 各步长下限按 2048 纹素缩小（如 0.38 → 0.12–0.15 m），二分檐唇定位相应加密；同时把切向容差下限从 0.15 m 按新纹素重标定，避免斜檐被误杀。
- **提高高度精度**（消除 0.35 m 量化）：把高分辨率目标改为浮点格式（`R16G16B16A16_FLOAT` 或 `R32G32B32A32_FLOAT`）的 RTV/SRV——生产者着色器输出的 logit 编码值本来就是浮点，`ONE+ONE/MIN` 混合在浮点目标上同样成立，`GBufferCapture.TryCaptureRoofMap` 已接受 `R16G16B16A16_FLOAT`。这样垂直精度从 8-bit 提到 16-bit 以上，檐口高度/檐底高度估计才会真正变准。需要实机确认浮点 RTV 的 MIN 混合行为与原生雨着色器采样浮点 SRV 的结果一致。
- **雨露天判定**：`RainExposure` 中世界图的 0.05–0.30 m 软带收窄，或改为只在世界图无有效格时回退原生图，让更锐的檐口边界传递到雨丝/雨雾。
- **验证手段**：游戏内调试视图 Mode 2（Roof Exposure，`DebugViewMode=2`）直接显示屋顶图开合度，可用来确认 2048 图确实更锐；界面「3D 屋顶图」应显示 `2048x2048 B8G8R8A8_UNORM …`（采图已放宽到 2048）。
- 原生雨部分无法调阈值（原生着色器），它的收益上限就是檐口截断线变锐；若目标是明显的雨天观感提升，应把力气放在工作室自绘雨层和檐滴上。

## 2.4 消费端细化（r18.6，2027-01-02）

针对 §2.3 的清单，把工作室消费方真正切到 2048 精度上（纯逻辑 `EaveAnchorPlan` 放在 `RoofRedirectPlan.cs`，链接进离线测试；HLSL 常量与 C# 一一对应并写注释）。

**1. 高分辨率屋顶图改浮点格式**

- `Dx11ShaderHook.RoofRedirect.cs`：2048 目标由 `B8G8R8A8_UNORM` 改为 `R16G16B16A16_FLOAT`（`RoofRedirectPlan.HiResFormatName`），清屏仍为 `(1,1,1,1)`；就绪日志变为 `RoofRedirect ready 2048x2048 R16G16B16A16_FLOAT tex=.. rtv=.. srv=..`。生产者 PS 输出与 `ONE+ONE/MIN` 混合不变，浮点目标直接保留 PS 输出的 logit 编码高度，去掉 8-bit 量化（约 0.35 m 的垂直步进）。
- `R16G16B16A16_FLOAT` 可线性过滤（原生雨与工作室均用线性采样），`GBufferCapture.TryCaptureRoofMap` 原本就接受该格式；界面「3D 屋顶图」会显示 `2048x2048 R16G16B16A16_FLOAT …`。未选 `R32G32B32A32_FLOAT`：D3D11 下不可线性过滤。

**2. 檐滴锚点细化**（`studio_fx_compute.hlsl` + `GpuTargetSet.EaveSide`）

- 世界锚点格 `EAVE_CELL` 0.42 → **0.18 m**，环形缓存 `EAVE_SIDE` 160 → **384**（384×0.18 = 69.12 m，半幅 34.56 m ≥ 32 m 有效距离；384/8 = 48 组，dispatch 48×48；两张 RGBA32F 纹理合计约 4.7 MB）。`EaveAnchorPlan.CoversRange` 与 R2.8 测试保证覆盖与 8×8 整除。
- `ProbeEave` 步长下限按新格子/纹素重标定（texelM≈0.027 m 时全落在下限）：`stepEdge` 0.38 → **0.20**（≥ 0.18 格，保证檐唇二分区间 `[0, stepEdge]` 覆盖格内任意檐唇），`stepMid` 0.58 → **0.27**（÷√2 = 0.19 ≥ 0.18 格，8 向断崖探测无轴对齐盲区），`stepDeep = stepMid + max(0.36, texelM*1.15)`（0.63；坡度基线保持 0.36 m），`stepOut1` 0.30 → **0.13**，`stepOut2` 0.62 → **0.28**，`reStep` 0.36 → **0.15**。256 图（texelM≈0.219）时仍按纹素倍率放大（0.33 / 0.50 / 0.86 / 0.27 / 0.54 / 0.32）。
- 檐唇二分 3 → **4 次**（0.20 m 区间 → 0.0125 m 精度，约半个 2048 纹素）；`lipDist` 下限 0.12 → 0.05；檐底偏移 `roofLipTop - 0.14` → `- 0.12`，夹取下界 `-0.22` → `-0.18`、上界 `-0.10` → `-0.06`（浮点高度下不再需要为 8-bit 噪声留大余量）。
- 切向线性拟合容差 `clamp(0.11 + texelM*0.44, 0.15, 0.24)` → `clamp(0.06 + texelM*0.50, 0.08, 0.22)`：2048 下 0.15 → **0.08 m**，256 下 0.21 → 0.17 m。
- 锚点持久匹配容差 `(0.55, 0.40)` → **(0.30, 0.25)**（`EaveAnchorPlan.MatchEave/MatchGround`）。
- 发射密度守恒：`r2` 角色阈值乘 `EAVE_DENSITY = 0.18/0.42`，0.18 m 格上的雨帘/水珠世界空间密度与旧 0.42 m 格一致（每米约 1.76 个发射点）。
- 副作用：DDA 风偏上限 `reach` 被格边距限制，`WindMargin` 最小 0.18×0.18 = 0.032 m，风偏最大约 6.4 cm（旧 0.42 m 格约 18 cm）；落珠仍会随风弯曲，但更快到达夹取上限。

**3. 雨露天判定**（`RainExposure`）

- `WorldRoofOpen` 的软带 `1 - smoothstep(0.05, 0.30, h - pos.y)` 收窄为 **`smoothstep(0.02, 0.10, h - pos.y)`**（25 cm → 8 cm；叠加 5 点十字 ±0.05 m 后总过渡约 0.15 m），`RainExposure` 的 `min(nativeOpen, wrOpen)` 保守融合与无有效格回退原生图的规则不变。
- 原生项 `smoothstep(-0.002, 0.008, z - rc.z)` 未改：该窗口是正交深度单位，按 8-bit 量化步进 ≈0.35 m 反推约 1–2 m 的垂直淡入带，但缺少实机 `dzPerMeter` 标定，留待下一步（见下）。

**4. 构建与验证**

- fxc（Windows Kits 10.0.26100.0 x64，`/T cs_5_0 /O3`）重新编译两个入口：`eave_anchors.bin` SHA-256 `40a24548…c4bbb7`（68040 B），`studio_fx_compute.bin` `e2061a92…49ee7e4c`（478348 B）；主着色器仍有原有 X3577，无新增告警。
- Release 构建 0 警告 0 错误；离线测试 **672 通过 0 失败**（新增 R2.8 共 10 项：格式名、环形覆盖、2048/256/非法 texel 步长、容差、持久容差、锚点抖动、密度守恒、风偏边距）。
- 部署到 `artifacts/r18-r1-trial`（DLL + 两份 bin，哈希一致）；插件重载日志：`[SMSM] RoofRedirect ready 2048x2048 R16G16B16A16_FLOAT tex=0x1B2F5112920 rtv=0x1B3053B2E20 srv=0x1D4397FEF28`，无报错。重载时未在下雨，心跳未出现——**浮点 RTV 的 MIN 混合、原生雨采样浮点 SRV、檐滴与雨线观感均待下雨实机确认**。
- 2027-01-03 用户选择「稍后再测」，本轮不安排下雨实机验证；部署包与配置保持现状，待下次下雨时直接观察日志与面板。以上待确认项全部顺延。
- 待确认项：若原生雨在浮点 SRV 上无输出/全遮挡，先看心跳 `redirect=(binds=.. srv=..)` 与「3D 屋顶图」格式；可把 `EnsureRoofRedirectResources` 的格式退回 `B8G8R8A8_UNORM` 做 A/B。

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

## 4. 放开性能约束后可解锁的扩展规模（2027-01-03 对话整理）

> 这部分原先是 2027-01-02 对话中的口头回答，没有落盘；2027-01-03 按当前代码常量（提交 `823c4c7`）重新核对整理。前提是用户约束「目前不考虑性能问题」：下列扩展基本都是改尺寸常量或循环上限，不需要改架构；代价按全屏 compute / 全屏 PS 的「像素数 × 采样数」线性估算。

| 环节 | 当前规模（性能取向） | 放开后可扩到 | 代价与前置条件 |
| --- | --- | --- | --- |
| 原生屋顶图重定向（§2.2/§2.4） | 2048² `R16G16B16A16_FLOAT`，原生约 56 m 窗口（≈0.027 m/纹素）；4 组生产者按 64× 原生像素着色（2048² vs 256²），无降级开关 | 4096²（≈0.0137 m/纹素，256× 原生像素数） | 显存 32→128 MiB、生产者着色像素 4×；窗口由原生 `RoofMatrix` 固定，再高只增密度不扩范围；需同步 `RoofRedirectPlan.HiResSize` / `MaxCaptureSize` 与视口/裁剪缩放（`ScaleFactor` 已是通用公式，×16） |
| 自建世界遮挡图（§2） | 2048² × 0.05 m = 102.4 m 窗口，高度/帧戳两张 R32 共 32 MiB；每帧全屏散射 65,536 个 8×8 组；`MaxAge` 300 帧，`MaxDist` 90 m | 4096²：同 0.05 m 得 204.8 m 窗口，或 0.025 m 保持窗口提密度；也可放宽 `MaxAge`/`MaxDist` | 128 MiB，每帧散射像素 4×；`WorldRoofTracker` 常量与 `WorldRoofParams` 需同步 |
| 檐滴锚点（§2.4） | 384² 格 × 0.18 m（±34.56 m），约 4 Hz 更新（0.25 s 节流），每格 `ProbeEave` 约 20–40 次离散采样；主着色器 DDA 每像素最多约 253 格 | 0.09 m 格（768²，约 19 MiB 两张 RGBA32F）、每帧更新、更多二分/持久化迭代 | DDA 步数再翻倍（约 500 格/像素）；格边距更小会进一步压低风偏上限（`WindReach`），需同时改风偏方案 |
| 自绘雨与檐滴 | 近中景 DDA 28 格覆盖 1–20 m，远景 7 层 × 3.8 m 各向异性雨幕，近景 3 层平面；水帘每像素一次 HDR 背景折射采样；落地溅水 6 方向；镜头雨滴默认关（9-tap） | 近中景步数/密度加倍、远景层数加倍、每层多雨丝、镜头雨滴常开并加采样、落地溅水/涟漪更多方向 | 主着色器为全分辨率全屏 compute，按采样数线性增长 |
| SSGI | 半分辨率，8 方向 × 4 步 = 32 采样/像素 | 全分辨率、方向/步数加倍（64–128 采样）、多弹射 | 像素数 ×4、采样 ×2–4 |
| SSR | 半分辨率，32 步单射线 + 6 点圆盘，时间累积 | 全分辨率、2–4 射线/像素、64–128 步、更多圆盘采样 | 像素数 ×4、步数/射线 ×2–4 |
| 体积雾（Froxel） | 160×90×64（约 92 万体素），每体素 3 盏虚拟灯 | 320×180×128（8×）或更高深度切片 | 3D 纹理与每帧 dispatch 线性增长 |
| 泛光 / 景深 / 屋顶时间稳定 | 泛光 1/4 分辨率；景深全分辨率有限核；屋顶 PCF 半分辨率 21-tap（仅雪/调试运行） | 泛光 1/2、景深更大核/更多层、屋顶 PCF 全分辨率并加宽核 | 均按像素数线性增长；屋顶 PCF 核宽在 2048 下需按世界尺度重标定（§2.3 第 4 条） |
| 输出分辨率与累积 | 跟随游戏输出分辨率，无超采样、无静态多帧累积 | 1.5–2× 超采样后降采样；摄影档静态多帧累积（抖动 + 累积降噪） | `ROADMAP-NATIVE.md` 已列「多帧降噪与超分辨率分开验收」 |

补充：

- 现有唯一的分档设施是 `EnableDynamicPerfGuard`（默认关，`PerfGuardMinFps = 45`）；`ROADMAP-NATIVE.md` §7 的分档预算（1080p 增量 ≤0.6 / 1.2 / 2.0 / 3.5 ms，摄影档可更高）只是设计口径，尚未校准；`R18-NATIVE-RAIN-R0.md` 的试验预算（新增 GPU P95 ≤1.0 ms）同样未经测量。
- 真正受架构而非性能限制的只有两处：原生屋顶图的覆盖窗口由游戏 `RoofMatrix` 决定（重定向只能提密度），以及 `world_roof_compute` 只能看到当前深度缓冲里可见的表面（所以 `RainExposure` 只能与原生图取 `min`，§2）。
- 本轮（2027-01-02/03）已落地的部分：屋顶图 2048 重定向（§2.2）、消费端细化（§2.4，实机观感待下雨验证）。
