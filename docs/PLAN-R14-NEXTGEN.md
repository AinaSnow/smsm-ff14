# SMSM Native Shader Studio — 下一代渲染引擎开发规划（r14 ~ r17）

> **早期技术方案**。当前排期、依赖和验收标准见 [原生版产品需求与开发路线](ROADMAP-NATIVE.md)。本文保留原始设计供研究。候选槽位、缓冲格式、性能预算和“零拖影”等目标均待验证。内部 RenderGraph 提前到 r13.x，外部 Shader 扩展归入 r19。

> **当前基线**：`r12.7`（`main` 稳定版） / `r13-dev`（`next/r13` 分支，已完成 Temporal SSGI、屏幕空间接触阴影、35mm 胶片红晕、3D 体积光柱、3 盏可拖拽 3D 摄影棚灯、头部/面部打光锚点、过场电影模式、地图预设、内置 6 套 3D LUT、全局快捷键、帧率自适应保护与路径容灾回退）。
>
> **核心定位**：零外部 `d3d11.dll` 注入、运行于游戏 UI 之前、原生感知 FF14 语义（相机/骨骼/天气/ET/过场/地图）的下一代 DX11 Compute 渲染扩展引擎。

---

## 一、下一代管线总览架构

```mermaid
flowchart LR
    subgraph FF14["FF14 7.x 原生 DX11 管线"]
        GB["G-Buffer 捕获\nDepth (t0) / Normal (t3)\n+ Material/Roughness (r14)\n+ MotionVector (r14)"]
        CAM["CameraParameter (b1)\nCur + Prev 双帧快照"]
        HDR["ToneMapping 前\nLinear HDR (t0)"]
    end

    subgraph SMSM["SMSM Modular Compute Graph (r14~r17)"]
        P1["Pass 1: Weather Surface\n世界积雪 / 雨天湿润"]
        P2["Pass 2: Studio & SSSS\n多灯摄影棚 / 皮肤次表面散射 / 接触阴影"]
        P3["Pass 3: Froxel Volumetric\n160×90×64 3D 体素雾 + 光源散射"]
        P4["Pass 4: Temporal GI & SSR\nMotionVector 零拖影 SSGI + 材质感知 SSR"]
        P5["Pass 5: Optics & Lens\n64-tap DoF / Bloom / Halation / GodRays / 屋檐感知雨滴"]
        P6["Pass 6: Custom HLSL Nodes\n热插拔用户 .hlsl 节点管线"]
    end

    subgraph OUT["ToneMapping Replacement (ps_5_0)"]
        TM["ToneMapping + 3D LUT + Letterbox\n(UI 之前输出，零污染界面)"]
    end

    GB --> P1 & P2 & P3 & P4 & P5
    CAM --> P1 & P2 & P3 & P4 & P5
    HDR --> P1 --> P2 --> P3 --> P4 --> P5 --> P6 --> TM
```

---

## 二、分阶段技术路线图

### Phase A（r14）：完整 G-Buffer 材质解码 + 皮肤次表面散射 + 材质感知 SSR

**目标**：从“仅靠法线朝上判断地面”升级为“逐像素理解金属、大理石、布料、皮肤的真实物理材质”。

1. **G-Buffer 材质通道探测与捕获（`SsgiPipeline.cs`）**
   - 在 `directionallighting.shpk` 绑定阶段，除 `t0`（Depth）与 `t3`（World Normal）外，探测并捕获 `t1` / `t2`（FF14 7.x 延迟渲染的 Albedo/Roughness/Specular/MaterialID 缓冲），在 `监控与诊断` 页打印各槽位 `DXGI_FORMAT` 与尺寸供验证。
   - **安全约束**：若某些副本/特殊场景未绑定材质 RT，自动回退到现有法线阈值逻辑，确保零黑屏/零闪烁。
2. **真·材质感知 Compute SSR（`ssr_compute.hlsl`）**
   - 解码逐像素 `Roughness` 与 `Specular/Metallic`：
     - 低粗糙度表面（金属盔甲、大理石地砖、玻璃、水面）在晴天也自动获得柔和物理反射；
     - 雨天时仅对朝上暴露表面降低有效粗糙度（`roughness = lerp(roughness, 0.06, puddleMask)`），彻底告别草地、毛绒布料错误反光；
     - 根据 `Roughness` 动态调制反射模糊半径与菲涅尔权重。
3. **屏幕空间皮肤次表面散射（SSSS — `studio_fx_compute.hlsl`）**
   - 识别 FF14 皮肤材质通道（或结合近景面部锚点 + 肤色色域与低粗糙度双保险掩码）。
   - 在逆光或暖光源照射下，沿深度连续邻域做 5-tap 窄半径暖红渗色扩散（模拟光线穿透耳尖、脸颊、指尖的红润通透感），保留眼睫毛与发丝锐度。

- **预算目标**：新增 GPU 耗时 `< 0.25 ms`（1080p）。

---

### Phase B（r15）：FF14 7.x 原生 Motion Vector 捕获 + 动态零拖影时域重建 + 物体运动模糊

**目标**：打通动态物体像素级运动矢量，让奔跑、挥剑、坐骑飞行时的时域降噪做到真正的 **0 拖影**。

1. **原生 Velocity / Motion Vector Buffer 捕获**
   - 在 FF14 7.x 后处理 / DLSS / FSR / TAA 前置 Pass 中定位并捕获全分辨率 `R16G16_FLOAT` 运动矢量 SRV（同时支持关闭 DLSS/FSR 时的相机矩阵重投影自动回退）。
   - 在 `监控与诊断` 新增 `仅显示运动矢量` 调试视图验证精度。
2. **MotionVector 驱动的 Temporal SSGI & Temporal SSR**
   - `ssgi_blur.hlsl` 与新增 `ssr_temporal.hlsl` 优先读取原生 `MotionVectorTex` 计算 `prevUV = uv - velocity`；
   - 结合深度不连续拒绝（Disocclusion Rejection）+ 方差钳制（Variance Clamping），实现**静态/动态物体双零拖影**，大幅提升 SSR 在雨夜移动时的稳定度。
3. **可选：电影级逐物体运动模糊（Per-Object Motion Blur）**
   - 仅对**物体自身速度减去相机旋转速度**后的净运动矢量施加 6-tap 方向模糊：挥舞武器、冲刺技能带出电影级动态残影，而镜头转动与背景保持清晰不晕 3D。

- **预算目标**：Temporal SSR + Motion Blur 合计 `< 0.35 ms`。

---

### Phase C（r16）：3D 视锥体素体积雾（Froxel Volumetric Fog）+ 动态天气表面演化

**目标**：将空气透视与天气互动拉升到 3A 级沉浸感。

1. **3D 视锥体素体积雾（`froxel_inject.hlsl` + `froxel_raymarch.hlsl`）**
   - 使用 `160 × 90 × 64` 的 `R16G16B16A16_FLOAT` `Texture3D`（指数深度切片覆盖 `0.5m ~ 120m`）：
     - **Pass 1（密度与光源注入）**：写入高度雾密度、3D 噪声流动云雾、艾欧泽亚太阳方向光（带 Mie 前向散射相位函数），以及我们 **3 盏 3D 摄影棚虚拟灯**（后续可扩展读取游戏内存中附近真实点光源）；
     - **Pass 2（沿深度前缀积分）**：64 层沿视线累计散射光与透射率，生成体积查找表；
     - **Pass 3（合成）**：在 `studio_fx_compute.hlsl` 中按像素深度直接三线性采样 `Texture3D` 一步合成。
   - **效果**：每一盏虚拟灯与强光源都会在雾气中形成真实立体的光晕球和体积光柱。
2. **动态天气表面演化**
   - **世界坐标实时积雪（World-Space Snow + Sparkle）**：在下雪/暴雪天气下，利用 `ViewToWorldPos` + `worldNormal.y` + 3D 噪声，在屋顶、石板、岩石朝上表面平滑铺上一层带视角闪烁晶粒（Micro-Sparkle）的薄雪，晴天平滑融化。
   - **屋檐/室内感知镜头雨滴（Screen-Space Raindrop Refraction）**：下雨时在画面边缘生成带法线折射与重力滑落轨迹的镜头水滴；利用垂直上方深度/场景检测判断头顶遮挡，走进屋檐或室内自动停雨、镜面水滴自然滑干。

- **预算目标**：Froxel 体积雾 `< 0.40 ms`（3D 体素网格分辨率极低，计算量远小于全屏 Raymarch），积雪/雨滴 `< 0.15 ms`。

---

### Phase D（r17）：模块化 RenderGraph 管线与热插拔 `.hlsl` 扩展框架

**目标**：将 SMSM 从固定功能插件演进为可长期扩展的 **FF14 原生 DX11 Shader 平台**。

1. **声明式 Pass Graph（`RenderPassGraph.cs`）**
   - 将现有固定顺序的 `StudioFX → DoF → SSGI → SSR → Bloom` 抽离为标准 `IRenderPass` 接口（统一管理输入/输出纹理、常量缓冲、GPU Timestamp 独立耗时条与依赖自动剔除）。
   - 未启用的 Pass 自动零显存分配、零调度开销。
2. **外部 `.hlsl` 节点热加载**
   - 支持从插件配置目录 `CustomShaders/*.hlsl` 自动通过 `D3DCompile` 编译并热重载自定义 Compute/Pixel Shader。
   - 统一向自定义 Shader 暴露标准资源绑定表：
     - `t0`: Linear HDR 场景、`t1`: Depth、`t2`: World Normal、`t3`: Material/Roughness、`t4`: MotionVector
     - `b0`: FF14 实时 `CameraParameter`、`b1`: `SmsmEnvCb`（ET 时间、天气 ID、湿度、太阳方向、角色/目标 3D 坐标、GPose/过场状态）
   - 内置 UI 参数注解解析（类似 ReShade `uniform` 元数据），自动在 `/smsm` 中生成滑条、颜色选择器与预设序列化支持。

---

## 三、全阶段工程红线（不可打破的稳定性原则）

1. **零外挂 DLL 原则**：始终保持纯 Dalamud 插件形态，绝不引入 `d3d11.dll` / `dxgi.dll` 代理，保证 Dalamud 外部窗口与热重载 100% 稳定。
2. **全零中立 Fail-Safe 编码**：任何新增的 Constant Buffer 与 SRV 槽位在未绑定或全零 `(0,0,0,0)` 时必须严格表现为“无效果直通”，杜绝标题界面/过图灰屏、黑屏。
3. **DX11 多线程与可变 vtable 兼容**：所有新增 Pass 必须兼容 `ImmediateContext`、`DeferredContext` 与 `CContext` 动态切换的 vtable 变体；GPU Timestamp 仅在 `isImmediateContext` 触发；动态 CB 禁止在同一 Deferred CommandList 中对同一 Buffer 二次 `Map(WRITE_DISCARD)`。
4. **总 GPU 耗时守门**：默认日常画质配置下，1080p 全部开启的总 GPU 耗时控制在 **`<= 2.0 ms`**；高开销新特性（Froxel / SSSS / 积雪）全部接入 `DynamicPerfGuard` 自动降档与副本自动豁免。
5. **分支与发布纪律**：所有大特性在 `next/r14` 等开发分支完成实景验收后再合并 `main`、打标签、发布 GitHub Release 并同步更新 `AinaSnow/FFXIV-Dalamud-Plugins`。
