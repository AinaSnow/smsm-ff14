# r13 本地验收基线

游戏内操作见[实机测试单](实机测试.md)。请使用修复后重新打包的候选版，以下初版快照仅作对照。

## 12 月 28 日追加离线检查

在 a0a44e0 上叠加 Configuration、PresetRuleEvaluator、TemporalHistoryTracker 和 DxbcInspector 的工作区修改后，原有 35 项通过，Release 构建 0 警告、0 错误，WARP 接受 13 个着色器。该轮尚未覆盖最终 UI 和渲染管线接入。

用 [Test-R13Migration.ps1](../../../tools/Test-R13Migration.ps1) 从 r12.7 提交读取旧版配置类，分别生成默认、性能和人像预设分享码。48 项断言全部通过，覆盖色温、饱和度、补光颜色、规则与绑定保留、错误码拒绝，以及模拟渐变中间值和最终值时的手动基线保存副本、字典隔离与标量序列化往返。测试使用合成配置，未读取用户配置或调用 Dalamud 的实际保存流程。

## 12 月 27 日初版

2026-12-27，next/r13 @ a0a44e0e1f619038800da2c4cb1e1d4d87915da1。对照标签 r12.7 @ 0d56406。离线检查通过，真机回归待验，暂缓发布。

## 可重现检查

- `dotnet run --project tests/SMSM.Tests/SMSM.Tests.csproj -c Release` 通过 35 项，失败 0 项。
- `dotnet build src/SMSM.Dalamud/SMSM.Dalamud.csproj -c Release --artifacts-path artifacts/r13-check-a0a44e0` 使用 SDK 11.0.100，0 警告、0 错误。本轮另做隔离输出用于比对。
- 本地快照 `artifacts/r13-check-a0a44e0/SMSM-r13-a0a44e0-local.zip`，SHA-256 `332096DBBA9A5BE6D9F8593BE36992EFC9110C83BF6D1E60AD1AE36135E92185`。逐项核对 DLL、清单、deps 和 13 个着色器，共 16 项与隔离输出相同。保留原始版本 1.12.7.0，不能用版本号区分 r12.7 和 r13。正式发布前需更新版本和描述。
- 用 tools/shader_compile.py 的 Compiler.compile 以 main、O3 编译 Shaders/Source 下 9 份 HLSL。7 个 cs_5_0 同名输出，两个 ps_5_0 分别将 tonemapping_r12、dof_bokeh_d2 映射到 72a656df、00f2b606 开头的替换文件。9/9 字节一致，覆盖相对 r12.7 变更的全部 5 个 bin。HLSL 仍有 X3577、X3571、X3206 等警告，独立于 .NET 构建结果。
- 另外 4 个像素着色器和 r12.7 相同。根目录 ShaderFixes 中 782e9957、91f970e6 对应 txt 直接编译结果与原生版不同，不能当作原生版可复现源码。两个太阳阴影文件也未确认源码重建路径。
- 本地 `artifacts/r13-check-a0a44e0/warp.py` 由 tools/validate_d3d11.py 适配，使用系统 D3D11 WARP 创建 6 个 Pixel Shader 和 7 个 Compute Shader，13/13 成功。未验证真实资源绑定、画面和硬件耗时。

## 已有客户端证据

游戏版本文件 2026.11.25.0000.0000，系统检测到 NVIDIA GeForce RTX 5060 Ti，驱动 32.0.16.2147。桌面报告 1920×1080，FFXIV.cfg 记录 3840×2160、ScreenMode 2、GraphicsRezoScale 100、AntiAliasing_DX11 3。实际渲染和输出尺寸待从客户端确认。

本地时间 23:08:03–23:08:06 的旧加载记录早于 e4c5aa3 提交，不计入本轮。另见 [Astra 审计](audit.md)。

用户确认当前游戏加载线上版，本地构建与日志中的重载没有已验证的因果关系。Astra 在隔离通知到达前于 23:58:05 写入默认 Release 输出，DLL SHA-256 为 `45CE7F63A53D8157274B9C382C5A64350AEA28C528A8B2521073FC792713A985`。Dalamud 日志显示 23:58:06.220 开始卸载，23:58:09.262 完成加载。扫描 263 项，命中 6 项，fallbackOk 和 fallbackRejected 均为 0。仅确认加载流程完成，未验证画面。日志未给出载入 DLL 哈希，隔离快照 DLL 的哈希也与默认输出不同，不将此次加载视作该 ZIP 的实机验收。本地可正常构建。

## 真机待验

| 项目 | 复现与判定 | 状态 |
|---|---|---|
| S01 | 移动镜头时开关 SSGI、降档恢复、过图、瞬切、改分辨率，观察历史失效后首帧和拖影 | 未测 |
| S02 | 从手动、地图、天气进入过场，打断渐变、移除预设、关闭自动化，退出后对照有效规则或手动基线 | 未测 |
| S03 | 分别覆盖布局不匹配、深度或法线或相机缺失，记录拒绝原因、原生回退与 UI | 未测 |
| 画面对照 | 固定机位、曝光、天气与模块参数，采集原版、r12.7、候选包的 GPose、雨夜、战斗、过场，覆盖外部窗口和热重载 | 未测 |
| 性能 | 区分 ToneExec Imm/Def，记录帧时间中位数、P95、显存峰值和异常帧。缺失的 GPU 样本单列 | 未测 |

出现异常先关闭相关模块，必要时停用插件恢复原生，保留日志和配置副本。复测记录需绑定候选包哈希。
