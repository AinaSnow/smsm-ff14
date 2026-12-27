# SMSM Native Shader Studio for FF14 (r12)

面向《最终幻想 14》的**纯 Dalamud 原生 DX11 Shader 画质工作室**。

从 **r12** 起，SMSM 彻底摆脱了传统 `d3d11.dll` / 3DMigoto 代理注入：直接通过 Dalamud 插件与游戏原生渲染管线协作，**不污染游戏目录、不劫持 DirectComposition、完整兼容 Dalamud 外部窗口与热重载、完全不影响 UI 界面**，所有画质模块均在游戏内通过 `/smsm` 实时调节。

- **当前版本**：**r12.7 (`v1.12.7.0`)**（[前往 Releases 下载](https://github.com/AinaSnow/smsm-ff14/releases)）
- **运行要求**：Dalamud API Level 15（FF14 7.x DX11 客户端）
- **性能开销**：全套 Compute 光影管线（SSGI + 3D 雾 + SSR + Bloom + 调色）在 1080p 下 GPU 总耗时约 **0.9–1.3 ms**（内置实时 GPU 耗时监控）

---

## 核心功能一览

### 1. 原生 Shader 画质基础（完整保留 r11.1 全部 6 项改进）
- **色调映射（ToneMapping）**：改善高光发白与色相偏移，高光区域保留更自然的色彩层次。
- **去色带抖动（Dither）**：消除天空与暗部过渡的色阶断层。
- **自适应锐化（Adaptive Sharpen）**：增强细节清晰度并在高光区自动收弱避免白边。
- **太阳光束（RadialBlur）**：更柔和修长的径向光束过渡。
- **法线细节阴影（Normal Shadows）**：在阳光照射下的衣褶、石缝补充更贴合的接触阴影。

### 2. Compute DX11 次世代光影与电影级后处理（r12 新增）
- **实时全局光照与接触遮蔽（Compute SSGI + Contact SSAO）**：半分辨率屏幕空间间接光反弹 + 5×5 双边滤波，补足暗部环境光与物体接地感。
- **3D 摄影棚补光 & 轮廓光（Studio Fill / Rim Light）**：基于真实 3D 深度与法线的正面柔光反光板和电影轮廓光，拯救“死亡顶光”，支持仅在 GPose 生效。
- **3D 深度高度雾（Atmosphere Fog）**：线性空间 3D 距离与高度衰减雾效，内置清晨薄雾 / 黄昏暖金 / 幽蓝夜雾预设。
- **雨天联动湿地反射（Compute SSR + Weather）**：半分辨率屏幕空间反射 + 4 步二分搜索精化；自动读取游戏天气系统，下雨时地面石板自动变湿泛镜面反光，晴天自动变干（也支持手动滑条预览）。
- **物理电影景深（Compute Cinema DoF）**：全分辨率 64-tap 多边形光圈散景 + 5×5 CoC 滤波，支持**屏幕点击对焦**与**锁定目标自动追焦**，替代容易产生鬼影的原版景深。
- **物理泛光与变形镜头眩光（Cinema Bloom + Anamorphic Flare）**：1/4 分辨率物理泛光 + 独立线性采样器 `s15`（杜绝马赛克光晕），内置多种风格化泛光预设。
- **胶片调色、3D `.cube` LUT 与 A/B 分屏对比**：色温/色调/对比度/饱和度/暗角/胶片颗粒/高光阴影分离色调、导入标准 `.cube` 3D LUT、实时拖动 **A/B 分屏对比线**。

### 3. 智能预设与分享
- **官方四时/天气套装**：一键载入并绑定 `官方·晴日通透`、`官方·黄金日落`、`官方·霓虹星夜`、`官方·雨夜镜面`，按艾欧泽亚昼夜时间（ET）与雨天自动平滑切换。
- **一键预设分享码**：支持将当前全套参数导出为 `SMSM1:...` 短码，粘贴即可一键复现。

---

## 快速安装

### 方式一：通过 Dalamud 自定义插件源安装（推荐）
1. 打开游戏内 `/xlsettings` → **实验性（Experimental）** → **自定义插件仓库（Custom Plugin Repositories）**。
2. 添加以下仓库地址并勾选启用、保存：
   ```text
   https://raw.githubusercontent.com/AinaSnow/FFXIV-Dalamud-Plugins/main/pluginmaster.json
   ```
3. 打开 `/xlplugins`，搜索 **SMSM Native Shader Studio** 并安装。
4. 在聊天栏输入 **`/smsm`** 即可打开控制面板（在 GPose 中同样可见）。

### 方式二：手动安装 Release 压缩包
1. 从 [GitHub Releases](https://github.com/AinaSnow/smsm-ff14/releases) 下载 `SMSM.Dalamud-1.12.7.0.zip` 并解压到任意目录。
2. 在 `/xlsettings` → **实验性** → **开发插件位置** 中添加解压目录（或使用本地插件加载）。

> **从旧版 r11.1（3DMigoto）升级**：请先卸载/删除游戏 `game/` 目录下的旧版 `d3d11.dll`、`d3dx.ini`、`d3dcompiler_46.dll`、`ShaderFixes/` 等文件，即可恢复开启 Dalamud 外部窗口。

---

## 常用指令

| 指令 | 作用 |
| :--- | :--- |
| `/smsm` | 打开 / 关闭 SMSM Native Shader Studio 控制面板 |
| `/smsm toggle` | 快速全局开关 SMSM 效果 |
| `/smsm rescan` | 手动重新扫描已加载的游戏 Shader 资源 |

---

## 旧版 3DMigoto 分支说明

如需继续使用旧版 3DMigoto 1.3.16 安装包（r11.1），可在 [Releases](https://github.com/AinaSnow/smsm-ff14/releases/tag/r11.1) 下载历史版本或查阅 `docs/RELEASE-r11.md`。

---

## 开发者与路线文档

- [原生版产品需求与开发路线（r13～r20）](docs/ROADMAP-NATIVE.md) · [双搭档精简协作与轻量拆分指南](docs/COLLABORATION.md) · [早期技术方案](docs/PLAN-R14-NEXTGEN.md)
- [细粒度并行任务归档](docs/parallel/README.md) · [开发线路图](docs/parallel/delivery.svg) · [运行时架构图](docs/parallel/architecture.svg)

---

## 来源与许可

- 原版 Shader 调优思路源自 [Silent's Messy Shader Mod](https://github.com/s-ilent/smsm-ff14)。
- 本项目自有代码（包含 r12 Dalamud 插件与全部 Compute HLSL 着色器）遵循 [MIT License](LICENSE)。
