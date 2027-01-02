# r18 原生降雨接管 · R0 离线研究

2027-01-02 · [v5.3 交接](R18-HANDOFF-v5.3.md)续篇 · 仅静态分析

**建议先追踪 VS0 + PS0/PS1。** 这组沿运动方向拉长几何，最符合雨丝。PS0 是首选单输出实验对象。PS1 还有景深输出，隔离风险更高。两者都读取屋顶图。可以独立画雨，能否干净替换原雨仍取决于它们在实际帧里画了什么、何时画、写到哪里。当前维持增强模式。

## 取证范围与复核

- 分支 next/r18，HEAD 3f306d099172879c7462eb58ce7ef8b4d66e535a，领先本地远端记录 4 提交。研究前有 12 个已跟踪文件变化、9 份未跟踪文档与 2 个 CSV。未见更新提交。保留工作区 v5.1–5.3，两个仓库计算着色器 bin 的 SHA256 与交接页一致。没有验证游戏实际加载版本。
- 本机 Steam 客户端 ffxivgame.ver 为 2026.11.25.0000.0000。用 tools/ShaderAudit 已有 Lumina.dll 在独立临时目录离线读取 sqpack 中 shader/sm5/shpk/weather.shpk。包长 71509 字节，SHA256 为 `23865C6EB89DD4278EEC63520AC45D613610C6DBD0F8045300AC6BE2D24A18B0`。未运行游戏、插件或原项目构建。
- 复核方式见本机临时目录 `%TEMP%\smsm-r0-34268c92-072021` 中 Program.cs、inspect0.py、parse.py。临时目录可能被系统清理。按相邻项目 WorldTextureEnhancement/artifacts/references/ShpkFile.cs 的 ReadShaderArray、ReadNodeArray、ReadPassArray 解析 0x0E01 版。此样本描述表始于 0x58，blob 基址 0x18A0，VS 跳过 8 字节前缀，PS 无前缀。逐个与按 DXBC 长度切出的 20 份字节码比较，全部一致。用 Windows Kits 10.0.26100.0 x64 fxc /dumpbin 反汇编，检查资源槽、输出和 discard。未将原始资源放进仓库。
- 0xB50 起 12 个节点各一遍，pass ID 均为 28B01A96，HS/DS/GS 索引均为 FFFFFFFF。另有 12 个别名，指向节点 0–3。以下编号均从 0 起，表示包内排列。不能据此推断一帧绘制次数或天气 ID。

## 变体证据

|节点及 PS|对应 VS（按顺序）|子视图键 1|形状和附加资源|PS DXBC SHA256 前 12 位|
|---|---|---|---|---|
|0 / 1|0 / 0|3624FA8F|沿轨迹延展，雨丝首选|64e39ef71e30 / 7b398542856e|
|2 / 3|1 / 2|B7F5D591|柔圆点，雪或其他飘粒候选|5bdf1f3568ca / df4b54e7aee7|
|4 / 5|2 / 2|1536FAC1|柔圆点叠周期颜色变化|147e99b8a9aa / 6552b244c3dd|
|6 / 7|3 / 3|1536FAC1|同类，采样阴影|080cd60bfa96 / f78891897092|
|8 / 9|4 / 5|1536FAC1|动画图集粒子|9495d95d81da / eb2e7cc35042|
|10 / 11|6 / 7|1536FAC1|动画图集加阴影|9bbaa5d7ab2f / b59840d1ae22|

VS0–7 的 DXBC SHA256 前缀依次为 768eb183c4d7、10f0ec0589f3、32546542ce0e、402cce5d0012、db985bf9f135、1666b4c36d1e、bd14e9084fb7、8ed9051d6fa0。前缀只供对照。版本变更需重验完整包和实际绑定。

- VS0 用 GeometryParam 与 v1.xz 组合运动向量，取周期相位推进 v0.xyz，再按视距、v1.y 和 v1.w 沿反方向偏移顶点。PS0/1 以相位两端、视距四次方衰减和 v1.w 的非对称峰值塑形。未见动画贴图。PS2 则对二维中心距离平方取指数衰减，VS1 带正弦偏摆。VS2 同时用于 PS3、4、5，仅看 VS 会混类。
- 本机相邻 FFXIVClientStructs 的 Client/Graphics/Render/Manager.cs 第 25–27 行列出 RainRenderer、未知项、DustRenderer。WeatherRenderer.cs 将 Snow 标作 unused。该注释不能证明雪的实际路径，更不能把枚举值映射到节点。雪、尘、雷雨与其他 VFX 都需负对照。若雪天没有此包命中，仍要记录可见雪和其他路径未知。
- 两个场景键 F9C71291、0BD07791 的值变化分别与阴影、动画纹理对应。子视图键 2 从 A8F9FFCC 变为 93D399FA 时出现景深 LUT。键名及实际选择条件未确认。

### 资源与输出

逐项核对 [扫描器](../src/SMSM.Dalamud/ResourceShaderScanner.cs#L247)，当前 12 个 PS 和 8 个 VS 的屋顶槽均匹配。扫描器按序号硬编码且未知序号有默认槽，不能直接用来授权隐藏。

|PS|Roof SRV / MaterialParam|额外采样|
|---|---|---|
|0、2、4、8|t0 / b1|8 有 Anim t1|
|1、3、5、9|t1 / b2|DofLut t0，9 有 Anim t2|
|6、10|t1 / b1|Shadow t0，10 有 Anim t2|
|7、11|t2 / b2|Shadow t0、DofLut t1，11 有 Anim t3|

VS0 的 WorldView、WorldViewProj、RoofMatrix、GeometryParam 依次在 b0–3。VS1/2/4/5 为 b1–4，VS3/6/7 为 b2–5。后两组在 GeometryParam 后另有 MaterialParam。PS 的 CommonParameter 为 b0，奇数 PS 的 DofCocParam 为 b1。

所有 PS 均先采 Roof RG，按每通道 0.5 − 0.069315 × log2(1/x − 1) 解码，与 MaterialParam[3].xy 点乘后比较投影深度并 discard，另有透明度裁剪。未见显式深度输出或 UAV 写。固定管线仍可能写深度、模板或覆盖率。**此包采样屋顶图。** 生成屋顶图的绘制已于 2027-01-02 定位：river / water / bg / terrain 四个 shpk 的 PS/VS 以 `ONE+ONE/MIN` 写入 256×256 屋顶图资源，详见 `docs/R18-ENGINE-DATA-AND-SHPK.md` §2.1；同日实现并实机验证了把 4 组生产者重定向到自建 2048×2048 RTV、本包屋顶槽改采 2048 图的方案（§2.2，配置项 `RoofMapHiResRedirect`，默认开）。

偶数 PS 只声明 o0，奇数还声明 o1。PS1 将同一透明度写入 o0.w 和 o1.w，o1.x 来自按视深查表的景深值，yz 为零。实际 RTV 是否绑定、混合和后续消费仍未知。直接将 RGB 清零可能画出黑线，清 alpha 也可能改变裁剪与景深。修改材质常量还可能污染采集。

## R0 绘制覆盖与遮雨依赖

1. [PS 入口](../src/SMSM.Dalamud/Dx11ShaderHook.cs#L650) 在 HandlePSSetShader 前登记请求值。[TrackVelocityShader](../src/SMSM.Dalamud/Dx11ShaderHook.cs#L316) 先清上下文 pending，再登记。绘制前 TryRemove，随后查当前 VS。绑定一次 → Draw A → Draw B 只有 A 尝试采图，即使 A 缺资源，B 也无机会。连续两次绑定无绘制仅留后者。间接绘制若未观察，pending 可能延后落在后续直接绘制上。
2. [安装及动态补挂](../src/SMSM.Dalamud/Dx11ShaderHook.cs#L454) 涵盖 Draw、DrawIndexed、DrawInstanced、DrawIndexedInstanced，检查立即上下文与临时延迟上下文入口，并对遇到的地址补挂。DrawAuto、DrawIndexedInstancedIndirect、DrawInstancedIndirect 仅见槽号 38–40，未见对应拦截。未见完整 ClearState、FinishCommandList、ExecuteCommandList 跟踪。记录命令与实际执行可能一对多或根本未执行，不能以录制次数报帧内次数。
3. [采图](../src/SMSM.Dalamud/GBufferCapture.cs#L359) 在 [管线就绪及锁内](../src/SMSM.Dalamud/SsgiPipeline.cs#L465) 只接受更高等级，优先主方向光之后。要求 128–512 方图、指定格式及两个 64 B 常量缓冲。只对矩阵和材质执行 CopyResource，纹理持有 SRV 引用，内容仍可能被复用。采图成功数与绘制数需分列。
4. [配对规则](../src/SMSM.Dalamud/RoofTemporalTracker.cs#L62) 比 HasRoofMap 的两帧容忍更严。图龄 0 且主方向光后用当前相机，龄 0 的较早采集或龄 1 的主方向光后采集需连续上一帧相机，龄 2 不可用。还要求新鲜 GBuffer。[合成入口](../src/SMSM.Dalamud/SsgiPipeline.cs#L801) 条件失败会清零雨幕与雾并停止更新檐口。未知遮挡不能当露天。

**下一步只读探针** 放在诊断与开发 → 风雨实验室，默认关闭。保留原采图逻辑，另建按上下文和生命周期独立的持续绑定统计。记录实际生效 PS、VS、绑定序号、每次 Draw 类型及直接参数，间接调用仅记参数缓冲匿名编号和偏移，实例数未知留空。按帧聚合，区分录制、提交、重放、未知。状态清空、还原、上下文复用时重建或标未知。延迟上下文优先跟踪设置调用，不能假设 Get 可还原录制状态。

只采候选与少量对照的拓扑、视口、RTV/DSV 格式与数量、独立混合、写掩码、采样掩码、深度模板、资源槽及尺寸、图龄、采图结果、相机配对和相对 ToneMapping 的次序。记录未覆盖入口与丢样数。限制采样窗口，避免每 Draw 分配、刷日志或同步读回。离线先回放 A/B 同绑定、空绑定、换 VS、间接后直接、命令列表重放和状态恢复。

## R1–R3 决策

|阶段|建议与门槛|失败处理|
|---|---|---|
|R1 单次隔离|仅在确认独立用途的立即上下文 VS0+PS0、单目标、无其他副作用时试验。采图后保留原 Draw，暂时只屏蔽目标 0 的 RGB 写入，保留原 alpha 掩码、混合因子、样本掩码及深度模板。检查 alpha 下游影响。PS1 先排除，单独验证景深残影|缓存兼容混合状态，异常也恢复原状态并释放引用，原 Draw 只执行一次。未知版本、混用、延迟录制、双源混合、未确认目标和状态一律透传|
|R2 自绘|先以 [v5.3](../src/SMSM.Dalamud/Shaders/Source/studio_fx_compute.hlsl#L475) 两轴各三层、3–17.5 m 为对照。近景水珠和中景短雨优先试 GPU 实例化，世界坐标稳定，按雨强改变出生率。风场驱动轨迹，檐口先聚珠再断流。远景按块筛选露天区域，低频移动雨带，避免全屏灰雾。撞击只落在确认的可见表面|实例化需解决透明过绘、深度兼容和状态恢复。分块计算可复用深度与 Roof，需限制每块列表并防边缘漏雨。先独立测两条路径，再决定是否混合|
|R3 回退|以原生为默认。切区、超时、禁用、看原版、设备重建、资源失配或超预算即解除隔离。新场景重新确认|若雨先画、后处理才知配对成功，下一帧恢复无法补回本帧。未证明可在同帧完成替代前，仅开放短时诊断，日常保留原雨|

**建议试验预算，未经测量。** 1080p、60 Hz 下以原生为基线，新增 GPU P95 目标 ≤1.0 ms，先分给雨丝 0.5、撞击 0.3、雨带 0.2 ms。R0 CPU 每帧 P95 目标 ≤0.2 ms。固定场景预热后各采 600 帧，用异步时间戳分开统计锚点、合成和新增绘制，另测 1440p（像素数约 1.78 倍）。超预算先减远景和撞击，再减实例。保留遮雨校验。缺少可靠 GPU 计时时标未知。

## 最小实测清单（本轮未执行）

1. 延夏茨菰村 X30.8 Y19.5 木廊，固定时间、镜头和预设，手动湿润归零，关闭自绘、雾和定位线，保留采集。晴、阴、雨 7、暴雨 8、转晴各记录过渡和稳定段。雷雨、雪与尘在支持的场景补测。模拟与自然天气分表。此前模拟 Rain 全零无法判定自然雨量固定。
2. 每组比较 VS0+PS0/1、其余节点及未覆盖绘制。开关景深，做一次廊内外移动及高低视角转动。若候选缺席时仍有雨、同一签名也画雪尘、执行次序不明或图龄异常，暂停隔离并追查其他来源。
3. R0 通过后才短时对比原生、仅消隐、自绘叠加、隔离加自绘。逐项核对雨丝消失范围、梁下干区、Roof 采集率、[湿润材质 t4.a](../src/SMSM.Dalamud/Shaders/Source/ssr_compute.hlsl#L25)、地面反射、天空、闪电、雷声与雨声、雪和景深。状态不变只是预期，声音无法从 DXBC 验证。
4. 同机位关雾验收，室外能辨阵雨、木梁和人物清楚，檐口数秒内可见聚珠、拉长、脱落和间歇短流，无固定长白线。断图、切区和关插件后验证原雨恢复。恢复原天气、预设与诊断开关。
