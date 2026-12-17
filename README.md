# SMSM for FF14

面向《最终幻想 14》的原生 Shader 画质改进包（基于官方 3DMigoto 1.3.16）。

与外挂后处理滤镜不同，SMSM 直接在游戏原生渲染管线中改进色调映射、去色带、锐化、光束、GPose 景深散景与法线阴影——**不影响 UI 界面，无需配置预设，解压后双击即可安装**（自带嵌入式 Python，无需额外安装运行环境）。

- **当前版本**：**r11.1**（[前往 Releases 下载](https://github.com/AinaSnow/smsm-ff14/releases) · [完整发布说明](docs/RELEASE-r11.md)）
- **已验证客户端**：国际服 `2026.11.03`（支持其他版本，详见下方“游戏更新后”）

---

## 画质改进一览

所有效果均经游戏内实景对比选定默认值，且支持在游戏内随时热键开关对比：

| 效果 | 默认档位 | 画面改进说明 |
| :--- | :---: | :--- |
| **色调映射** | `A` | 改善高光发白与色相偏移，亮灯、彩色玻璃等高光区域保留更自然的色彩层次 |
| **去色带抖动** | 开 | 加入微弱抖动噪点，消除天空与暗部过渡时的色阶条纹（Banding） |
| **自适应锐化** | 轻 | 增强画面细节清晰度，并在灯光、太阳等高亮区域自动减弱以避免过锐白边 |
| **太阳光束** | `SMSM` | 改进径向模糊采样，使太阳光芒过渡更柔和、光束更修长自然 |
| **GPose 景深散景** | 强 | 提升焦外亮点的权重，让 GPose 景深中的背景灯光更明亮饱满 |
| **法线细节阴影** | 开 | 在阳光照射下的衣褶、石缝等表面微结构处补充更贴合的接触阴影 |

> 游戏原版的 **Bloom（泛光）** 与 **反射** 保持不变。

---

## 快速安装

发布包内已自带官方嵌入式 Python，**不需要**提前在电脑上安装 Python。

1. 从 [Releases](https://github.com/AinaSnow/smsm-ff14/releases) 下载最新压缩包并解压到任意文件夹。
2. **完全退出游戏**，双击运行 **`Install.cmd`**。安装程序会自动完成以下步骤：
   - 自动检测游戏目录（依次查找 XIVLauncher 配置 → Steam 库 → Square Enix 默认路径）；
   - 自动将 Dalamud 的外部窗口设为关闭（`IsDisableViewport=true`，避免与 3DMigoto 冲突崩溃），修改前会自动备份原配置；
   - 自动备份安装前的游戏文件，并将画质包部署到 `%LOCALAPPDATA%\SMSM`。
3. 正常启动游戏即可生效（安装完成后可以删除解压文件夹）。

### 附带脚本说明

| 脚本 | 作用 |
| :--- | :--- |
| `Install.cmd` | 安装或重新安装全部默认效果 |
| `Status.cmd` | 查看已检测到的游戏目录、版本匹配状态与当前安装情况 |
| `Uninstall.cmd` | 卸载并恢复游戏原版文件（Dalamud 窗口设置保持关闭） |
| `Rollback.cmd` | 撤销上一次安装、卸载或回退操作 |

> **手动指定路径**：若未能自动找到游戏目录，可在命令行执行：  
> `Install.cmd --client-root "<包含 game 文件夹的游戏根目录>"`  
> 若仅想安装运行库而不启用画质效果，可附加 `--profile vanilla`。

---

## 游戏内快捷键

无需开启 Hunting 模式，进入游戏后即可实时切换效果：

| 快捷键 | 功能 |
| :--- | :--- |
| `Ctrl + F7` | 显示 / 隐藏左上角状态标签：`A`（色调）`D`（抖动）`S`（锐化）`R`（光束）`B`（散景）`N`（法线阴影） |
| `Ctrl + F8` | 切换色调：`A` / `R10` |
| `Ctrl + F6` | 开关去色带抖动 |
| `Ctrl + F4` | 切换锐化：`关` / `轻`（绿）/ `中`（浅蓝）/ `强`（橙） |
| `Ctrl + F5` | 切换光束：`SMSM` / 游戏原版 |
| `Ctrl + F2` | 切换 GPose 散景：`关` / `普通`（淡黄）/ `强`（橙） |
| `Ctrl + F1` | 开关法线细节阴影 |

- 状态标签默认隐藏；截图对比时建议先按 `Ctrl + F7` 显示当前开启的档位。
- 快捷键切换状态不会持久化，重启游戏后恢复默认值。
- 如与其他软件热键冲突，或想修改启动默认档位，可编辑游戏目录下 `game/d3dx.ini` 末尾的配置（详细段落名见 [修改按键说明](docs/RELEASE-r11.md#修改按键)）。
- `Ctrl + F3`（GPose 模糊通道染紫）与 `Ctrl + F11`（去除太阳直射）为排错诊断键，日常游玩无需使用。

---

## 常见问题与注意事项

- **Dalamud / XIVLauncher 兼容性**  
  3DMigoto 与 Dalamud 的“外部窗口”功能存在 DirectComposition 冲突会导致崩溃。`Install.cmd` 会自动在 `dalamudConfig.json` 中设置 `IsDisableViewport=true`，请保持插件窗口留在游戏内，不要重新开启外部窗口。
- **游戏更新后还能用吗？**  
  可以。3DMigoto 按 Shader 内容哈希精确匹配：游戏更新未改动的 Shader 效果照常生效；若某项 Shader 在更新中被官方修改，对应效果会自动失效，不会导致替换错位或画面异常。若发现某项效果消失，等待维护者适配新版本即可。
- **安装器提示路径过长？**  
  当数据目录（`%LOCALAPPDATA%\SMSM`）路径超过约 130 字符时，安装器会拒绝执行以避开 Windows 260 字符路径限制。
- **已知画面特性**  
  色调 `A` 整体略亮于早期 `R10`；轻度锐化在雨天湿地场景下仍可能轻微放大细碎反光；GPose 散景主打更亮更饱满的高光权重，并非硬边圆盘散景。

---

## 进阶与开发者文档

如需手动命令行部署、查看各效果的技术验证记录或参与版本维护，请查阅：

- [r11.1 完整发布说明与维护流程](docs/RELEASE-r11.md)
- [3DMigoto / Dalamud 兼容性说明](docs/3DMIGOTO-COMPATIBILITY.md)
- [命令行管理工具说明](docs/MANAGEMENT.md) · [后续维护计划](docs/PLAN-NEXT.md)
- 单项技术记录：[色调 T1](docs/TONE-PRESETS-T1.md) · [抖动 T2](docs/DITHER-T2.md) · [锐化 S1](docs/SHARPEN-S1.md) · [光束 T2](docs/RADIAL-T2.md) · [景深 D1](docs/DOF-D1.md) · [法线阴影 N1](docs/SHADOW-N1.md)

---

## 来源与许可

- 本项目源自 [Silent's Messy Shader Mod](https://github.com/s-ilent/smsm-ff14)。
- 项目自有代码遵循 [MIT License](LICENSE)。
- 3DMigoto 运行库遵循 [GPLv3](COPYING)（对应源码：[bo3b/3Dmigoto 1.3.16](https://github.com/bo3b/3Dmigoto/tree/1.3.16)）。
- 发布包自带的官方嵌入式 Python 遵循 PSF License。
