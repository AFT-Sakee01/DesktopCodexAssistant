# Desktop Codex Assistant（UX3407N / UX3607O 专调版）

适用版本：2.0.1.37

A Windows-on-Arm desktop workspace for AI-assisted development: thirteen right-edge metric/quota tiles, ten left-edge dock tabs and boards, a centre widget section with a clock, an operation panel, and an on-demand settings window. Sampling and Radar coordination run in hidden owners. Tuned for ASUS UX3407N / UX3607O; ARM64 is the formal build target.

本程序把 AI 辅助开发时最常盯的信息固定到桌面两侧：右侧 13 个独立指标方块，左侧 10 个停靠标签/看板，屏幕中央一个独立的小组件板块（目前是一枚时钟），另有操作面板与按需打开的设置窗口。`WidgetForm` 只做隐藏协调，`CodexRadarForm` 与 `PowerThermalForm` 只做永久 headless 数据所有者；它们不再作为可见窗口。整个项目由 AI 编写与维护——OpenAI Codex 主创，Anthropic Claude（Opus / Fable）参与功能开发、审查与修复。

## 运行表面与数据所有者

| 类别 | 当前内容 |
|---|---|
| 右侧 13 个方块 | CPU、MEM、DISK、NET、GPU、NPU、PWR、GUARD、Codex 额度、Claude 额度、DeepSeek 余额、Antigravity Gemini 额度、Antigravity GPT/CLD 额度；每项是独立 `MetricTileForm`；悬停详情共用一套栅格——左上标签与主数值、右上限定语、右侧唯一结论、全宽曲线、底部脚注条承载次要数值与图例、最下一条纯色带，文字一律不压在曲线或色带上；MEM 展示物理占用与绿/黄/红三态压力，NET 以上下两条横向通道显示蓝色下行与红色上行，每行从左到右依次是方向、放大的实时位速率和最近五个样本的微脉冲，不再用圆环伪装链路占比；PWR 保持电量外圈，功率数字锚定环的几何中心，小号 `W` 独立放在数字下方的环内留白区，展开后以电量主数值、锚在曲线峰值上的功率标记、续航结论和一条脚注条呈现近 24 小时状态，PWR 只读显示充电目标，手动暂停与恢复入口位于 GUARD 看板和操作盘 |
| 左侧 10 个停靠位 | Network、Workbench、GUARD、Codex IQ、重置与速蹬、系统日记、字幕、ERRORS、日历、WSL & GIT；常驻 tab 与展开 board 组成一套停靠拓扑 |
| 重置与速蹬看板 | 展示 Codex 最近 7 天周额度余量、自然/硬/重置卡事件、速蹬窗口倒计时、重置卡余量与最近到期时间，并在近期重置右半区显示 Codex Radar 的“发重置卡/硬重置”状态和说明；官网当前发布的“已确认重置”也进入同一事件投影；只读 Radar owner 的缓存投影 |
| 系统日记看板 | 用统一时间轴查看今天、最近 24 小时或最近一周的工作/空闲/睡眠、性能峰值、电量红升青降、功耗、预计充满/耗尽时间与命名热区；顶部摘要卡以放大的标题、主数值和说明字号突出当天概况，完整相关样本按日保存在本机 JSONL |
| Network 看板 | 接口、DNS、公网连通性、GFW、云服务、PathPing、固定 Ping，以及共享 Clean IP 出口画像；只以 Dock 形态展示 |
| Operation | 同时按住 D、C、A 两秒打开中央星盘。顶部直达程序设置，点选分类在外圈操作。星盘显示时任务栏出现 DCA。短按 Esc 返回上一级，在首圈按 Esc 或长按 Esc 收起。单击圆心收起，双击圆心切换两侧窗格。 |
| 中央小组件 | 独立于左右两列的第三种模块，目前只有一枚时钟，位于主显示器正中，可选七种样式：刻度带（默认，时间下方一条流过的分钟刻度尺）、地平线、轻重、天文环、东方、镂空，以及最初的紧凑版「经典」；无底板、点击穿透、不进入布局编辑，全部参与防烧屏的变暗与像素位移。按系统时间的整秒边界对齐触发，不累积漂移；默认待在桌面层，被应用窗口自然盖住，可在设置里改为置顶。见 [Fable5-CenterWidgets-Architecture.md](Docs/Fable5-CenterWidgets-Architecture.md) |
| Settings | Win11 风格设置窗口，按需显示；全局布局编辑只编辑上述 13 个方块、10 个 tab，共 23 项 |
| ERRORS 故障看板 | 本程序状态、程序异常和 Windows 系统事件的缓存快照，支持分区翻页和一键复制全部异常；采集与隐私边界见 [ErrorsBoard-Architecture.md](Docs/ErrorsBoard-Architecture.md) |
| WSL & GIT | 悬停查看运行中的 WSL、Podman 应用和 Git 分支。点“配置仓库”填写多个 WSL 本地路径，在看板内用箭头切换。见 [WSL & GIT 看板](Docs/WslGitBoard-Architecture.md) |
| 日历看板 | 只读日程，时间轴与月历两种视图互切；可选接入 Google / Microsoft 的 ICS 私密订阅链接（在设置中粘贴），并把夜间时段、GUARD 定时与额度重置时刻叠在同一条轴上；链路与隐私边界见 [CalendarBoard-Architecture.md](Docs/CalendarBoard-Architecture.md) |
| 隐藏协调与采样 | `WidgetForm` 是隐藏宿主；`CodexRadarForm` 维护 Codex 公共 Radar 与 Codex/Claude 官方额度/服务状态，`PowerThermalForm` 维护功耗/温度；可见表面只读缓存快照 |

右侧方块的自动排列仍以“主显示器/主工作区”设置为基线；这些设置继续服务当前 tile 拓扑。

## 硬件支持

本分支以 ASUS UX3407N / UX3607O（Windows on Arm）为主要校准对象，正式构建与验收默认只覆盖 ARM64。其他 Windows 机器可以运行，但温度、NPU、GPU、电池与厂商控制类数据可能缺失或降级；x64 仅在明确要求时单独构建。详见 [Hardware-Support.md](Docs/Hardware-Support.md)。

## 构建与运行

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-Arm64.ps1

.\Release\DesktopCodexAssistant-arm64.exe
```

零第三方依赖：直接用 Roslyn csc 编译，运行时为 Windows 自带 .NET Framework，单 exe 分发。正式源码集合由 `Build-Sources.json` 精确登记；发布前使用 `Build-Arm64.ps1 -RequireTrackedSources` 验证所有源码已进入本地 Git 提交。

代理或终端部署后用 `powershell -NoProfile -ExecutionPolicy Bypass -File .\Start-DesktopAssistant.ps1` 启动根目录正式程序，使常驻实例独立于启动它的工具会话。启动与退出诊断见 [运行时架构](Docs/Performance-And-Window-Runtime.md)。

安装 / 卸载（写入 / 移除 HKCU 自启动项）：

```powershell
.\Install.cmd      # 或 DesktopCodexAssistant.exe --install [--no-start]
.\Uninstall.cmd    # 或 DesktopCodexAssistant.exe --uninstall
DesktopCodexAssistant.exe --stop   # 停止正在运行的实例
```

## 命令行入口一览

| 类别 | 参数 |
|---|---|
| 帮助 | `help` / `--help` / `-h` / `/?`：显示全局入口；`--guard help` / `--guard --help`：显示 GUARD 命令、退出码与自动化检查要点；均不要求常驻实例运行 |
| 运行模式 | `--desktop-parent` / `--workerw`（桌面宿主层）、`--night-proof`、`--restart-after-pid <pid>` |
| 自检 | `--test`、`--test-logger`、`--test-layout`、`--test-settings-bindings`、`--test-display-recovery`、`--test-operation-panel`、`--test-errorsboard-live`（只读本机事件/进程并验证临时元数据）、`--test-codex-task-monitor`、`--test-specboard-manager`、`--test-settings-open-close [--iterations N]`、`--test-radar-display-lifecycle [--iterations N]`。所有 `--test*` 默认转到私有隐藏桌面上的子进程运行，收不到用户输入也不会抢前台；自检的日志、历史与缓存写在每次运行独立的临时目录并在结束时删除，不读写正式数据目录；退出码 `3` 表示隔离本身失败、自检未运行；`--selftest-user-desktop` 改回当前桌面（仅调试） |
| WSL 实机自检 | `--test-wslgit-live [--repo <WSL本地路径>]` |
| 渲染采样（离屏出 PNG） | `--render-networkmonitor` / `--render-operation` / `--render-tilecolumn` / `--render-resetspeedboard` / `--render-systemdayboard` / `--render-errorsboard` / `--render-calendarboard` / `--render-wslgitboard` / `--render-centerclock`，以及带模式参数的 `--render-specboard <sample|current>`、`--render-specboardmanager <sample|current>`、`--render-guard <sample|current>`；均支持 `--out <目录>` |
| 数据共享 | `--balances`：从正在运行的正式实例读取 Codex、Claude、DeepSeek 与 Antigravity 当前余额快照，stdout 输出单行 JSON；不刷新数据、不读取凭据 |
| Antigravity 只读查询 | `--antigravity-quota`：直接读取正在运行的本机 Antigravity；不要求 DCA 驻留。返回两组 `five_hour` / `weekly` 窗口，未知数值为 `null`；成功退出 `0`，不可读取退出 `2`。`--test-antigravity-quota` 为离线自检。 |
| GUARD 控制 | `--guard status`、`--guard sleep <on\|off>`、`--guard display <start [1..24]\|stop\|hours 1..24>`、`--guard power mode <saver\|balanced\|performance>`、`--guard power saver <on\|off>`、`--guard power schedule <start [1..24]\|stop>`：查询或控制正在运行实例的防睡眠、亮屏计时、小时预设、电源模式快速切换/定时锁定与省电模式强制开关，stdout 输出单行 JSON |
| 诊断 | `--diagnose-idle-cpu [--diagnose-minutes N]`、`--diagnose-radar-runtime [--diagnose-seconds N]`、`--dump-codex-tasks`（只读，输出任务状态 / 模型 / token 数字与官方会话标题，不含提示词、回复或完整会话路径） |

其他本机程序可直接调用：`DesktopCodexAssistant.exe --balances`。成功退出码为 `0`；常驻实例未运行或本机只读管道不可用时为 `2`。Codex/Claude 字段单位是 `percent_remaining`，DeepSeek 使用返回币种；未知值为 JSON `null`，并保留 `known` 与来源时间供调用方判断。

GUARD CLI 也通过正在运行的实例执行，确保 Windows 电源请求由常驻 UI 线程持有。例如：

```powershell
DesktopCodexAssistant.exe --guard status
DesktopCodexAssistant.exe --guard sleep on
DesktopCodexAssistant.exe --guard display hours 6
DesktopCodexAssistant.exe --guard display start 8
DesktopCodexAssistant.exe --guard display stop
DesktopCodexAssistant.exe --guard sleep off
DesktopCodexAssistant.exe --guard power mode performance
DesktopCodexAssistant.exe --guard power schedule start 2
DesktopCodexAssistant.exe --guard power saver on
DesktopCodexAssistant.exe --guard power saver off
```

亮屏与防睡眠彼此独立：`display start` 只阻止屏幕熄灭，不会隐式开启 `sleep on`；若两者都需要，代理应分别开启。`display start` 不带小时数时使用已保存的预设；设置或启动时长只接受 1–24 的整数小时。完整命令、退出码、JSON 字段与代理调用示例见 [GUARD CLI 使用说明](Docs/Guard-CLI.md)。

## 数据与隐私

- 设置、日志与缓存全部位于 `%LOCALAPPDATA%\DesktopCodexAssistant`，不写注册表（自启动项除外）、不上传任何数据。
- 系统日记写入 `%LOCALAPPDATA%\DesktopCodexAssistant\system-day\system-day-YYYY-MM-DD.jsonl`，保存最近 8 天的本机性能、电池、工作/睡眠状态与完整热区样本，供时间关联分析使用。
- Claude setup-token 与可选 DeepSeek API Key 均以 Windows DPAPI（当前用户范围）加密存储在本地；无凭据 DeepSeek 服务探测与账户余额读取保持独立。
- “大陆出口保护”默认开启：出口未知或结果过期时静默阻断本程序自身的 OpenAI/Anthropic 请求；明确检测到中国大陆出口或 GFW 墙内信号时显示可暂时隐藏 60 秒的全屏警告。它不修改 hosts、不提权，也不拦截其它程序。
- 下节列出的全部网络请求均为只读探测 / 查询，可在设置中逐项关闭。
- 旧版本目录（`CodexDeveloperAssistantWindowOnWOA`、`DesktopPerfWidget-Lite`）的数据首次启动时自动迁移，不覆盖新文件。

## 引用的网站与在线服务

本程序运行时会访问以下第三方站点与服务，在此一并致谢。URL 与持久化资源的唯一权威登记见 [INTERFACE_INDEX.jsonl](Docs/Interfaces/INTERFACE_INDEX.jsonl)，调度见 [组件刷新规则](Docs/Component-Refresh-Rules.md)，Radar 数据所有权见两份现行 Radar 架构文档。

**AI 服务状态与社区数据**

| 服务 | 用途 |
|---|---|
| [Codex Radar](https://codexradar.com/)（codexradar.com） | Codex 公共状态、模型 IQ、速蹬窗口、重置事件与 RSS；IQ 主源为官网 `/data/codex-four-task-summary.json` 四项加权 150 分制，费用与耗时按整轮展示，未提供的 token/通过数不推算；`current.json` 保留窗口、RSS 和兼容回退，但失败时不覆盖已缓存的新基准成绩。首页 STATUS 双轨判断与 Banked 卡分开解析，来源和缓存边界见 Radar 架构 owner |
| [OpenAI Status](https://status.openai.com/) | OpenAI 官方服务状态（Statuspage v2 API） |
| [Anthropic Status](https://status.claude.com/) | Claude 官方服务状态（Statuspage v2 API） |
| [DeepSeek API](https://api.deepseek.com/) | 无凭据服务可达性探测；另可选使用用户配置的 DPAPI 加密 API Key 读取官方余额 |

**个人账户额度（需用户自行绑定凭据）**

| 服务 | 用途 |
|---|---|
| [Anthropic API](https://api.anthropic.com/)（`/api/oauth/usage`，`/v1/messages` 限额头兜底） | Claude Code setup-token 个人额度 |
| [ChatGPT 后端](https://chatgpt.com/)（`backend-api/wham/*`） | Codex / ChatGPT 个人额度与重置积分 |

**网络探测基础设施**

| 服务 | 用途 |
|---|---|
| [Microsoft NCSI](http://www.msftconnecttest.com/connecttest.txt) | 联网 / 强制门户检测（与 Windows 系统同款机制） |
| [ipify](https://api.ipify.org/) | 公网 IP 查询 |
| [cleanip.io](https://cleanip.io/) | 出口 IP 画像（纯净度评分 / 原生 IP / 住宅 IP） |
| [Cloudflare DoH](https://cloudflare-dns.com/dns-query) | DNS over HTTPS 解析（出境探测） |

云厂商健康探测站点与固定 ping 目标均可在设置中自定义增删，默认目标清单不在此列出，见接口索引登记。

## 借鉴与互操作的第三方程序

- **[Seelen UI](https://github.com/eythaann/Seelen-UI)**（AGPL-3.0）：本项目**不包含、不修改、不链接、不再分发** Seelen UI 的任何代码。可选的联动功能仅通过进程/窗口检测和用户已安装的 `slu.exe` 命令行与独立安装的 Seelen UI 实例互操作（电源菜单触发、Dock 拉前、唤醒后重启、Z-order 协调）；全屏窗口的判定策略也参考了 Seelen UI 的同类做法。Seelen UI 名称仅用于描述互操作关系。
  - *This project does not include, modify, link, or redistribute Seelen UI code. Optional actions only interoperate with a separately installed instance through process/window detection and the installed `slu.exe` CLI. Seelen UI is a separate AGPL-3.0 project; its name is used only to describe interoperability.*
- **OpenAI Codex CLI**：额度计划功能通过 `codex app-server`（stdio JSON 协议）读取和暂停/恢复 goal；任务看板以只读方式解析 `~/.codex/sessions` 的会话 rollout 文件格式。
- **Anthropic Claude Code CLI**：额度链路使用其 `setup-token` 授权流程与 `statusLine` 配置桥（本程序生成一个只读桥接脚本，把状态行额度数据落到本地缓存）。
- **[codex-monitor-hud](https://github.com/LH-03/codex-monitor-hud)**（LH-03，MIT License，Copyright (c) 2026 Codex Monitor HUD Contributors）：Codex 用量/状态桌面 HUD 的先行实现，本项目的 Codex 监控 HUD 形态与部分实现思路参考了它。
- **[codex-island](https://github.com/ericjypark/codex-island)**（ericjypark，MIT License，Copyright © 2026 Eric Park）：灵动岛式 Codex 状态浮窗，界面形态与功能取舍上有所参考。
- **Claude / Codex 用量监控实践**：Claude 以官方 OAuth usage 为权威额度源，并以 Claude Code statusline 桥接缓存作为无额外请求路径。
- **Windows `pathping`**：网络停靠板的逐跳诊断借鉴其"路径发现 + 逐跳统计"语义，并重写了归因逻辑——区分中间路由器对 ICMP 的限速与真实链路丢包，避免传统 traceroute 式误报。
- **MyASUS / ASUS System Control Interface**：电池保养暂停 / 恢复通过 ASUS 键盘宿主程序转发 `acin_set` / `acin80` 指令实现，行为与 MyASUS 的 24 小时暂停语义一致。
- **CodexSleepGuard**（作者前作 PowerShell 工具）：GUARD 电源守护板是它的进程内 C# 重实现，补充了倒计时环形界面。
- **OpenAI Codex 桌面宠物**：Z-order 保护会识别其浮层窗口并保持其显示在本程序小窗之上（可在设置关闭）。
- **Atlassian Statuspage**：多个厂商状态页共用其 v2 API 格式，状态解析按该格式实现。

## 技术文档

- [维护历史](Docs/Maintenance/CHANGELOG.jsonl)
- [硬件支持策略](Docs/Hardware-Support.md)
- [性能采样与可见表面运行时](Docs/Performance-And-Window-Runtime.md)
- [组件刷新规则](Docs/Component-Refresh-Rules.md)
- [Codex / Claude Radar 数据所有者架构](Docs/CodexRadar-Architecture.md)
- [Claude CLD 官方额度链架构](Docs/Codex-ClaudeRadar-Architecture.md)
- [功耗温度数据所有者架构](Docs/PowerThermal-Architecture.md)
- [系统日记看板架构](Docs/SystemDayBoard-Architecture.md)
- [网络监控停靠架构](Docs/NetworkMonitor-Architecture.md)
- [中央小组件架构](Docs/Fable5-CenterWidgets-Architecture.md)
- [Spec Board 架构](Docs/SpecBoard-Architecture.md)
- [GUARD 看板架构](Docs/GuardBoard-Architecture.md)
- [接口与可复用资源](Docs/Interface-And-Reuse-Resources.md)
- [机器可读接口索引](Docs/Interfaces/INTERFACE_INDEX.jsonl)
- [机器可读功能索引](Docs/Indexes/FEATURE_INDEX.jsonl)

当前可见拓扑以本页的“13 + 10 + 中央时钟 + Operation + Settings”为准；隐藏宿主与 headless owners 只提供协调和数据。Dock 启动器、Launchpad、顶栏与 Direct2D 工程不属于本产品范围。

历史设计快照（superseded，仅供追溯，不作为当前实现依据）：[旧数据源与缓存说明](Docs/Fable5-Data-Sources-And-Caching-Technical.md)、[旧多悬浮窗渲染规程](Docs/Fable5-Frontend-Rendering-Technical.md)、[旧 EvenRow 表盘说明](Docs/Claude-EvenRow-DialCard-Technical.md)。

字幕翻译由独立的 **DCA-Livetranslator** 提供，DCA 负责显示和控制。使用方式与数据边界见 [字幕架构](Docs/Captions-Translator-Architecture.md)。
