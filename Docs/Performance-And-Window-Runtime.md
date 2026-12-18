# 性能采样、可见表面与运行时架构

适用版本：2.0.1.36

本文说明性能采样、隐藏宿主、headless 数据所有者、左右边缘可见表面、分层渲染、可见性、显示恢复与布局编辑的现行边界。

## 1. 当前可见拓扑

常驻运行时只有下列用户表面：

| 区域 | 数量 | 表面 |
| --- | ---: | --- |
| 右侧方块列 | 13 | CPU、MEM、DISK、NET、GPU、NPU、PWR、GUARD、Codex 额度、Claude 额度、DeepSeek 余额、Antigravity Gemini 额度、Antigravity GPT/CLD 额度；每项是独立 `MetricTileForm` |
| 左侧停靠列 | 10 | Network、Workbench、GUARD、Codex IQ、重置与速蹬、系统日记、字幕、ERRORS、日历、WSL & GIT 的 tab；每个 tab 控制对应 board |
| 中央星盘 | 按需 | `OperationForm` |
| 中央小组件 | 1 | `CenterClockWidgetForm`：主显示器正中的时钟，点击穿透，不参与边缘排列与布局编辑；版式、对时与层级见 `Fable5-CenterWidgets-Architecture.md` |
| 设置 | 按需 | `Win11SettingsForm`，是任务栏和 Alt+Tab 中的普通设置窗口 |

隐藏运行时对象不属于可见拓扑：

| 对象 | 角色 |
| --- | --- |
| `WidgetForm` | 隐藏消息循环、性能采样与生命周期协调宿主 |
| `CodexRadarForm` | 永久 headless 的 Codex/Claude 双 family 数据所有者 |
| `PowerThermalForm` | 永久 headless 的功耗/电池/温度数据所有者 |

`NetworkMonitorForm` 只提供 Dock board 与其 tab，不提供浮动网络表面。Clean IP 画像作为 Network board 的一部分展示。设置窗口按需显示，不参与常驻边缘排列。

## 2. 所有权与数据流

```mermaid
flowchart LR
    A["WidgetForm hidden host"] --> B["PdhSampler / histories"]
    A --> C["PowerThermalForm headless owner"]
    A --> D["CodexRadarForm headless owner"]
    A --> E["NetworkMonitorForm Dock owner"]
    A --> F["OperationForm"]
    A --> G["Win11SettingsForm on demand"]
    B --> H["MetricTileFeed"]
    C --> I["BuildStripSnapshot cache-only"]
    D --> J["Codex + Claude tile snapshots cache-only"]
    I --> H
    J --> H
    H --> K["10 MetricTileForm instances"]
    K --> L["MetricTileExpandForm on hover"]
    D --> M["Codex IQ / task / service snapshots"]
    M --> N["Codex IQ / Codex Task boards"]
    E --> O["Network reader + CleanIpConnectionReader.Shared"]
    O --> P["Network Dock board"]
```

关键边界：

- 数据 owner 决定采样、请求、缓存和单飞；可见表面只消费快照。
- snapshot builder 可以 clone、格式化和映射，但不能发起 I/O。
- `WidgetForm` 统一分发设置、全屏状态、显示挂起/恢复、前台层级和退出清理。
- board 与 tab 是一个模块的两个表面；全局布局只编辑 tab 的结构位置，不把展开 board 重复计数。

## 3. 隐藏宿主 `WidgetForm`

`WidgetForm.OnShown` 完成一次启动编排后保持自身隐藏。它保留 HWND 和 WinForms message loop，用于：

- 主 PDH tick、设置热加载与性能快照历史。
- 全屏/遮挡/手动隐藏协调。
- 显示器、会话、电源恢复与全局热键。
- 创建和释放 visible surfaces 与 headless owners。
- `ForceRefreshAllModules()`、设置预览和正式保存分发。
- 统一 Z-order、Win+D/SeelenUI 恢复和退出。

`ApplicationWindowStateTracker` 始终只保留低频前台窗口 Hook；全屏/最大化/遮挡可见性策略启用时才动态注册对象 Hook，并执行主采样周期的完整窗口枚举。回调只进入有界合并器，`WidgetForm` 每 125 ms 在 UI 线程批量消费并至多执行一次可见性更新；同产品辅助进程会在入队前过滤。命名停止事件由 ThreadPool 注册等待直接向宿主 HWND 投递 `WM_CLOSE`，退出不依赖可能被消息风暴饿死的 `WM_TIMER`。

隐藏宿主不创建 layered bitmap，不参与屏幕定位、hover、burn-in 或全局布局编辑，也不能被桌面宿主模式重新设为 `WS_VISIBLE`。

### 常驻进程启动与退出证据

代理/终端部署后的常驻启动入口是 `Start-DesktopAssistant.ps1`。脚本通过本机 `Win32_Process.Create` 代理创建进程，指定隐藏启动及 `CREATE_BREAKAWAY_FROM_JOB`，检查同一交互会话、WMI 父进程和短期存活；有实例时拒绝重复启动，创建失败时直接报错。不会回退到继承代理/终端进程组的直接子进程。Windows 仍可能给进程分配系统 Job，因此不能把“属于任意 Job”直接判成启动失败。API 语义见 [Microsoft Win32_ProcessStartup](https://learn.microsoft.com/en-us/windows/win32/cimwin32prov/win32-processstartup)。

`Program.Main` 在 owner 启动前立即刷新包含 PID/版本的运行日志；`WidgetForm.OnStopEventSignaled` 记录命名停止请求，`OnFormClosed` 在清理前记录 `CloseReason`。外部强制结束不会执行托管退出回调或 fatal restart，因此缺失退出记录只说明异常中断，不能单凭这一点认定某个模块崩溃。

## 4. Headless 数据所有者

### 4.1 Radar owner

`WidgetForm.EnsureCodexRadarWindow()` 构造 `CodexRadarForm` 后调用 `StartHeadlessDataOwner()`。owner 显式创建隐藏 HWND、启动 backend scheduler，并同时维护 Codex 与 Claude 两个隔离 family。关闭时必须先 `StopHeadlessDataOwner()` 再 `Dispose()`。

可见消费者只调用：

- `BuildRadarTileSnapshot(Codex)`
- `BuildRadarTileSnapshot(Claude)`
- `BuildCodexIqBoardSnapshot()`
- `BuildServiceHealth()`
- `CodexTaskPresentation.SnapshotProvider`

以上 API 只读缓存。详细规则见 `Docs/CodexRadar-Architecture.md` 与 `Docs/Codex-ClaudeRadar-Architecture.md`。

### 4.2 Power/Thermal owner

`WidgetForm.OnShown` 构造 `PowerThermalForm` 后调用 `StartHeadlessDataOwner()`。owner 通过隐藏 HWND 接收电源广播，在单飞 worker 中采样，再由 `BuildStripSnapshot()` 把缓存投影给 `PWR` tile。关闭时调用 `StopHeadlessDataOwner()`。

owner 不显示、不定位、不渲染，也不参加 hover、burn-in 或 Z-order。详细规则见 `Docs/PowerThermal-Architecture.md`。

### 4.3 生命周期门控

headless owners 永不调用 `Show()`。全屏状态只隐藏可见表面，不停止这两个 backend；显示器关闭、会话锁定和系统挂起仍会暂停有外部成本的采样/轮询，恢复后使相关缓存到期并错峰续跑。具体刷新规则只在 `Docs/Component-Refresh-Rules.md` 维护。

## 5. 右侧 13 个指标方块

`Core/MetricTileModel.cs` 定义稳定顺序：

```text
Cpu, Memory, Disk, Network, Gpu, Npu, Power, Guard, CodexQuota, ClaudeQuota, DeepSeekQuota, AntigravityGeminiQuota, AntigravityClaudeGptQuota
```

每个 ID 对应一个独立 `MetricTileForm`。`WidgetForm.BuildMetricTileFeed()` 在控制 tick 中组装一次输入：

- 当前 `PerfSnapshot`。
- CPU/内存/磁盘/网络/GPU/NPU 历史缓冲。
- `PowerThermalForm.BuildStripSnapshot()` 的缓存副本。
- GUARD 状态。
- Codex 与 Claude 的 `RadarTileSnapshot`，以及 DeepSeek balance/service 的缓存快照。

`PushMetricTileFeed()` 把同一个 feed 推给全部 tile；方块不自行采样。鼠标悬停时 `MetricTileExpandForm` 使用同一 feed 和相同 tile ID 展开详情，也不建立 reader 或 timer。

CPU、MEM、DISK 与 NET 展开详情使用现有 tile 角色色绘制标题和窗口边框。CPU 的总占用曲线与每核柱共用 `MetricTileExpandForm.ResolvePlotY()` 的 0–100 投影，100% 柱顶与 100 参考线落在同一像素行；频率、基准频率、核心数与峰值核心显示在标题下方，不再保留曲线/柱说明图例。MEM 外环和中心数字继续显示物理内存占用率；内环改为 `MemoryPressureTracker` 投影的绿/黄/红三态服务效率压力。压力以可用物理内存和 10 秒平滑后的 `Memory\\Pages Output/sec` 换出速率为主，Commit 低于 90% 不加分，90% 以上只作为接近分配上限的安全下限。展开窗仍以紫色显示已用历史、黄色显示 GPU/NPU 共享内存历史，底部改为按真实时间保留最近 60 秒状态的压力色带；当前状态、Commit 风险和换出速率分栏显示，不能把物理占用、文件映射页读入、页文件占用或 GPU/NPU 共享量直接等同于压力。NET 小 tile 不进入通用圆环分支：上方蓝色下行、下方红色上行组成两条横向通道，每行从左到右依次绘制方向箭头、放大的 K/M/G 位速率和五段微脉冲；微脉冲只按该方向最近五个样本的局部峰值表达节奏，不表示链路容量占比，也不用于比较上下行绝对大小。断网时双通道失色、读数显示 `--` 并启用红色告警边框。NET 展开窗继续以蓝色下行、红色上行绘制镜像曲线，当前值使用 Kbps/Mbps/Gbps 位速率；DISK 以黄色写入、绿色读取绘制共享刻度曲线，当前值使用 KB/s/MB/s/GB/s 字节速率。两组当前值都在左侧连续显示。上述 tile/展开窗只读同一 `MetricTileFeed`，不得在绘制路径另行采样。

PWR 小方块只保留电量单环，不再把温度混入第二个环或告警点；当前电池充放电功率数字锚定环的几何中心，小号 `W` 独立放在数字下方的环内留白区，单位不能把主数值整体上推。功率精度沿用 v1：100 W 以下一位小数、100 W 及以上整数；unknown 显示 `--`，可读的电池空闲状态显示 `0.0 W`。展开详情采用与额度面板一致的“左侧当前状态 / 背景趋势 / 右侧预测 / 底部余量”层级：左侧显示电量与当前瓦数，背景绘制近 24 小时黄色功耗曲线和红升/青降电量曲线，右侧优先显示 Windows 当前续航、再回退到 System Day 近三小时电量斜率，底部显示当前电量与近 24 小时功耗峰值。温度继续由 headless owner 采样并进入 System Day 历史，但不在 PWR tile 或展开详情呈现。PWR 绘制只读同一 `MetricTileFeed` 中的当前 `PowerStripSnapshot` 和 5 秒缓存的 `SystemDayBoardSnapshot`，不得同步采样或读历史文件。

Codex/CLD 展开详情保留各自绿色/黄色角色色与边框。周额度历史占图表前 68%，右侧预测区显示预计耗尽或撑到 reset 的结论，5 小时额度在底条独立显示同类判断；两者仍只读同一 `MetricTileFeed`。DeepSeek 展开详情使用蓝色余额曲线、黄色 24 小时消耗和底条，并根据本地余额下降历史给出预计可用时长；UI 不在绘制路径发起 API 请求。二级防烧屏继续隐藏白色/中性色文字，并反转额度曲线、预测结论和底条的角色色。

`QuotaEasterEggTracker` 只在 Codex/Claude 已知额度从空恢复到非空时登记一次复活；启动时的 unknown→known、仅绑定凭据或未绑定状态不会误触发。常驻 tile 不绘制彩蛋文字，继续只显示本身的额度环和中心值；只有展开详情会先降低原内容亮度，再以占满可用高度的左对齐大字显示黄色单方“陨落”或红色双方“已经陨落”。恢复后只在第一次展开该 family 时显示同样布局的蓝色斜体复活提示。`GeniusProgrammerEasterEggEnabled` 默认开启并可整体关闭。

两级防烧屏由 `WidgetForm.UpdateBurnInProtectionTriggers()` 统一发布。一级通过 `LayeredWidgetFormBase.PresentationLuminancePercent` 把 13 个 tile 与当前展开窗按同一亮度策略处理；`WidgetForm.UpdateMetricTileBurnInPresentation()` 命中任意一个右侧 tile 或展开窗时，整组临时恢复亮度和原始强调色。进入二级的边沿会立即调用 `HideMetricTileExpand()` 收起当前展开窗并清除其 tile owner；非悬停时由 `MetricTileForm.ResolveBurnInRingColor()` 反转圆环或 NET 双通道的角色色，`MetricTileForm.ShouldDrawCenterText()` 抑制 tile 中心/NET 速率白字、`MetricTileExpandForm.ShouldDrawNeutralText()` 抑制展开窗的白色/中性色文字，避免把整个位图做全局反色。悬停时 `BurnInProtection.ResolvePresentedVisualLevel()` 让 tile 与展开窗按 Normal 呈现，亮度、原色和文字一次性全部恢复；`SetBurnInVisualState` 存的是呈现级别，所有绘制分支因此一致，不会出现「亮度已恢复、文字与部分反色仍在」的半恢复帧。

右列排列由 `RightTileButtonOrder`、启用状态、0–100 分布间距、整组 Y 偏移和目标工作区解析。分布值 0 时相邻 tile 紧贴；100 时首个 tile 贴工作区顶部、末个贴底部，其余可用空白在 12 个间隔间均匀分摊；中间值线性使用对应比例的可用空白。自动排列保持整列贴住工作区右缘；防烧屏只对整组应用共享 Y 偏移，不能让 13 个方块各自漂移而破坏列结构。`RightTileMouseClickThroughEnabled` 默认开启，通过 layered window 的 `WS_EX_TRANSPARENT` 同时覆盖 13 个小窗与展开窗；悬停仍由共享光标轮询判定。

“主显示器/主工作区”设置仍是右侧 tile 的布局基线。目标显示器断开时按设置决定回退到主显示器或保留上次工作区；这些设置不依赖隐藏宿主是否可见。

## 6. 左侧 10 个停靠位

默认角色顺序如下。

```text
Network, SpecBoard, Guard, CodexIq, ResetSpeed, SystemDay, Captions, Errors, Calendar, WslGit
```

`LeftDockLayout` 根据启用项、稳定顺序、真实 DPI 尺寸、0–100 分布间距和整组 Y 偏移计算最多 10 个 tab。分布值 0 时梯形按钮紧挨；100 时整列覆盖工作区完整高度；整数余数在可见项间隔间均匀分摊，任意两个间隔最多相差 1 像素。`EdgeDockTabForm` 负责：

- 左缘绝对可达的梯形 tab。
- 悬停展开与离开/外部点击收起。
- 固定角色色、隐藏态透明度、两级防烧屏 tab 配色和 board 内描边。
- 共享 120 ms 交互 tick，不建立全局 mouse hook。
- `ApplyRuntimeOffsetWithPinnedX`：X 固定在工作区左缘，只允许整组 Y 微位移。

展开 board 的 X 统一固定为 `workArea.Left + tab.Width`，因此十块 board 水平对齐。board 之间按产品规则互斥；后打开者收起其它 board。每个 board 仍拥有自己的数据和显示 tick，tab 不复制业务 reader。重置与速蹬看板只读取 `CodexRadarForm.BuildResetSpeedBoardSnapshot()` 的缓存投影；系统日记复用现有性能与 Power/Thermal 快照，细节见 `Docs/SystemDayBoard-Architecture.md`。

采用底部操作轨的看板统一从左缘（`S(10)`）开始、贴底边留 `S(10)`，行高统一为 `MeasureLineHeight(smallFont@S(8.4f), S(5))`（默认缩放下恰为 `S(16)`）：按钮按实测字体宽度加左右各 14 逻辑像素留白且不窄于 42，按钮间距为 4，状态区再留 5。Network、Spec Board、Codex Task 保留刷新、管理和视图切换；GUARD 使用设置（`Success` 绿）+ 关闭（`Danger` 红）两枚。System Day 是从左到右 标记（`Success` 绿）→ 关闭（`Danger` 红）→ 平滑开/关（`Accent`/`GlyphMuted`）→ 范围循环（”今天 → 24 小时 → 近一周”，`Success` 绿）四枚，关闭按用户要求排在第二个而不是行尾；标记会在共享图表当前时间处画一条红色虚线，线上方贴一个红色十六进制编号（`SystemDayBoardForm.marks`，board 本地内存态、不落盘、不参与快照，超过 `MaxMarks`(64) 先淘汰最旧的一条；落在当前所选范围之外的标记只是跳过不画，切换范围能找回）；四枚按钮宽度仍是固定字面量而非实测，因为 `GetMarkActionBounds`/`GetCloseBounds`/`GetSmoothingActionBounds`/`GetRangeActionBounds` 同时被 `OnMouseUp` 直接调用做命中测试，那里没有 `Graphics` 可供测量。Codex IQ 与重置/速蹬使用 cache-only 刷新（`Success` 绿）+ 关闭；Captions 是 翻译设置 → 启动/暂停翻译（主操作） → 关闭，三枚左对齐，GenieX/实时字幕两个服务状态芯片右对齐在同一行——原来贴在标题下方的整行服务状态已经并入这一行，不再单占一行。WSL & GIT 的刷新、收起按钮在标题栏，配置入口位于底部，见 [WSL & GIT 看板](WslGitBoard-Architecture.md)。

各看板共同采用提高后的可读性下限：标题、正文、辅助信息、图表标签和底栏分别按所在 board 的真实宽度分级放大；固定 648×400、Network 240×400、Spec 480×640、GUARD 640×800 与 Codex Task 300×400 样张必须保持无串栏。字号仍从窗口级 `UiFontCache` 取得，行高和按钮宽度按字体实测，长文本只在自己的矩形内省略；放大字号不改变 board footprint、命中区语义、数据 owner 或刷新周期。

Network 是 Dock-only；其采样、PathPing、固定 Ping、Clean IP 和 board 缓存规则见 `Docs/NetworkMonitor-Architecture.md`。

## 7. Operation 与 Settings

左右列的排序与显示由 `Win11SettingsForm.ColumnOrderEditorControl` 管理：先点击名称选择稳定 ID，再用固定工具栏上移、下移、置顶或置底；列表独立滚动，移动后保持选中模块并让它进入视口。默认顺序只恢复排序，不改显示状态。标签和强调色按 ID 解析，左侧复用 `LeftDockLayout.GetRoleLabel` / `TryParseRoleId`，右侧解析 `MetricTileId` 后读取模型；未知 ID 不得冒充系统日记。

每行“隐藏 / 显示”写入 `LeftDockHiddenIds` / `RightTileHiddenIds`；在手动布局模式也可操作。隐藏项仍留在排序列表，自动排列只计算显示项，恢复后回到保留的相对顺序。左侧同时收回 board 和 tab，右侧同时收回 tile 和它的展开窗；后台数据 owner 保留。持久隐藏与全屏、整列临时隐藏和显示恢复独立组合；设置预览、保存、取消沿用同一份 draft/baseline。schema 109 为旧设置默认显示全部模块，不改变原排序，schema 110 追加 Antigravity 模块。

AI 额度行没有数值时亮起黄色隐藏按钮及“暂无读数，可隐藏”；已隐藏时说明“暂无读数 · 已隐藏”。Codex/Claude 依据 `QuotaKnown`，DeepSeek 依据 `Known`，Antigravity 各池任一额度窗口有数值即算有读数；零额度属于有效值，服务在线或只有重置时间不算读数。设置提示的调度见 [组件刷新规则](Component-Refresh-Rules.md)。


同时按住键盘 D、C、A 满两秒后，`GlobalWinDWatcher.DcaHeld` 通知 `WidgetForm`，由 `OperationForm.OpenRadialMenu()` 在目标显示器正中央展开深色星盘。首圈顶部直达程序设置，顺时针依次为系统工具、电源管理、辅助功能、桌面维护、AI 与额度。无电池保护入口时直接提供电源菜单。开启“星盘扩展菜单”组件（`OperationSettingsLogicExtensionEnabled`）后，首圈再增加额度保护、数据探测、启动显示和星盘调试，AI 与额度增加自动阻断和自动恢复。

带短弧的分类在外圈展开，再点同一分类收回外圈。按钮常显图标和名称，滑块右绿为开、左红为关。星盘从首次展开就按两圈所需的直径和屏幕短边计算比例，打开外圈时首圈大小和位置保持稳定。绘制与点击共用圆形边界。用 `--render-operation` 检查基础菜单、白底扩展菜单和八项额度保护开关。

短按 Esc 返回上一级，位于首圈时收起星盘。长按 Esc 从任一层直接收起，计时规则见 [组件刷新规则](Component-Refresh-Rules.md)。仅可见星盘接收单独按下的 Esc。组合键、布局编辑、正在输入的设置窗口和模态确认对话框保留原有键盘操作。按下时绑定本次展开，松键不会影响后来重新打开的星盘。

星盘使用应用图标和窗口标题 DCA。`OperationForm.CreateParams` 保留分层和不激活样式，使用 WS_EX_APPWINDOW，随窗口显示与隐藏进出任务栏。任务栏关闭操作只收起星盘，宿主退出才释放协调看板的窗体。

单击圆心关闭星盘，双击切换两侧窗格的可见性。闲置收起和末端按钮行为沿用已有设置。启动和显示恢复后，星盘等待下次召出。隐藏的 Operation 继续协调左侧看板与 GUARD。

`Win11SettingsForm` 按需创建，`ShowInTaskbar=true`。设置预览经 75 ms debounce 应用；保存写 `settings.ini`，取消或异常关闭恢复打开时 baseline。设置窗口不是 layered edge surface，不参加 burn-in，也不进入 23 项全局布局清单。布局与位置页的“两侧边缘平衡”分组是常驻的统一间距模式（`UnifiedColumnSpacingEnabled` / `UnifiedColumnSpacingPercent`，**默认开启**，取代了原来一次性的“侦测并对齐”按钮；2.0.0.85 曾以 schema 107 把它按当时的默认关闭写进 settings.ini，schema 108 专门把那一代文件翻开，因为已落盘的 `False` 会盖过新默认值）。开启后两列先同取统一百分比，占用高度较小的一列把自己的百分比单向抬高，直到整列高度最接近较大的一列；随后两列共用同一条中线。但百分比只能取整数，一档在常见工作区上就是十几像素的整列高度，较矮的一列落不到和较高的一列刚好等高（自检实测这个下限是 7 像素），所以最后一步直接解算像素级空白：整列高度 = 各成员高度之和 + 摊开的空白，成员高度之和正是百分比为 0 时的整列高度，所需空白因此是精确算术而非搜索；结果写进 `WidgetSettings.UnifiedLeftDockWhitespaceOverride` / `UnifiedRightTileWhitespaceOverride` 两个 internal 字段（不持久化、不进设置界面、不参与全量往返自检，每次 `ApplyUnifiedColumnSpacing` 重算并在方法开头清零），两列上下端因此精确落在同一像素。较高的一列始终严格使用统一百分比。**另外，两列必须共用同一个防烧屏盐**：每条表面默认各有各的盐，按 7 分钟一个时隙从 -3..+3 的位移表取值，两列会各自上下漂、相对差最大 6 像素且不断变化，间距解算得再准也会被它抵消。统一模式下两列都走 `BurnInProtection.ResolveEdgeColumnSalt` 取到同一个盐（113），一起漂；模式关闭时各自保留原盐（83 / 61）。该模式下 `LeftDockButtonGapPixels` / `RightTileButtonGapPixels` / `LeftDockGroupOffsetY` / `RightTileGroupOffsetY` 变成派生值并被写回 settings.ini，设置界面里这四个编辑器置灰，统一间距滑块反过来只在模式开启时可用；开启模式会一并打开左右自动排列。解算入口是 `SideColumnBalance.ApplyUnifiedColumnSpacing()`，调用点是 `WidgetSettings.LoadFromPath`、`WidgetForm.ApplyRuntimeSettings`、`WidgetForm.SaveSettings` 和 `Win11SettingsForm.ReadSettings`——即「一份设置开始生效」的每一处。**不要把它挪进 `Normalize()`**：`CreateDefaults()` 和各处纯钳位场景也走 `Normalize()`，在那里改写会让「默认值」不再是默认值，也会让 schema 90 以来「迁移必须保留既有间距」的约定失效。两列中任一侧处于手动摆位时该模式整体跳过，不会推翻用户存下来的逐项坐标。

## 8. 性能模式

用户可选性能、均衡和省电；内部 `Smooth` 是“性能”的兼容枚举名。模式影响：

- 主 PDH 和普通调度检查频率。
- GPU/NPU 等昂贵计数器的独立采样频率。
- hover 动画与静止交互轮询频率。
- 网络本地枚举、连通性、PING、DNS 与公网 IP 节流。
- 功耗和温度 deadline。
- 进程优先级与 Windows Power Throttling。

所有具体间隔、单飞、冷却、网络事件和暂停恢复表只在 `Docs/Component-Refresh-Rules.md` 维护。架构文档只保留所有权和边界，避免出现第二份会漂移的数字表。

## 9. 可见性与全屏

`WidgetForm` 统一计算全屏、最大化、遮挡和手动物理隐藏。规则按表面类型分开：

| 类型 | 全屏/隐藏行为 |
| --- | --- |
| 右侧 tile / expand | 隐藏可见表面；feed owner 可继续维护必要缓存 |
| 左侧 tab / board | 隐藏或收起可见表面；board 自身按模块规则停止不必要绘制 |
| Operation | 停止动画/FPS 等展示工作并隐藏 |
| 中央小组件 | 默认桌面层：不置顶、位于 Z 序最底部，由应用窗口自然遮住，不做遮挡判定；只在全局隐藏和布局编辑时主动隐藏。设为置顶后套用 tile 的全屏/最大化/遮挡策略。「隐藏两侧表面」不作用于它 |
| Settings | 用户任务窗口，不被 edge-widget 物理可见性规则当作布局表面 |
| headless Radar/Power owners | 不因全屏标志停止 backend；仍服从显示关闭、会话锁定和系统挂起 |
| hidden Widget host | 始终保持消息循环与协调职责 |

普通 hover 命中、click-through 和防烧屏局部显现只作用于有命中表面的可见 layered forms。不得把 headless owner 加入展示交互轮询清单；hidden host 只协调共享状态。

外部最小化防护：Claude computer use 等自动化会对非白名单进程的每个可见顶层窗口执行 `ShowWindow(SW_MINIMIZE)`。除星盘外的常驻 layered 表面都是 `WS_EX_TOOLWINDOW`、没有任务栏按钮，Windows 会把它们排进屏幕底部的经典最小化占位框，表现为所有模块挤到底部并横向拉长。`LayeredWidgetFormBase.WndProc` 吞掉 `SC_MINIMIZE`，并在 `WM_SIZE(SIZE_MINIMIZED)` 后异步用 `NativeMethods.RestoreMinimizedWindowWithoutActivation()`（`SW_SHOWNOACTIVATE`，不抢焦点）还原到最后一次非最小化外框并重画；最小化期间 `RenderLayeredWindow` 不提交位图。日志每窗口每 10 分钟最多一条汇总。回归由 `--test-layout` 的 `RunExternalMinimizeSelfTest` 覆盖。

## 10. 显示挂起与恢复

显示关闭或系统显示栈恢复时，协调顺序为：

1. 标记 display suspend，停止可见表面的动画/绘制并释放 layered render resources。
2. 通知需要暂停外部采样的 owner/reader。
3. 恢复后延迟执行多轮显示器/work-area 重新枚举。
4. 重建可见表面的 bitmap、Graphics、字体缓存和命中区。
5. 按右列/左列结构重新定位，再恢复 tab 和 board，星盘等待下次召出。
6. 使数据缓存到期，由各 owner 的单飞规则错峰刷新。
7. 重申 TopMost 组顺序，并按设置处理 SeelenUI 与进程重启流程。

迟到的后台结果必须验证 owner 状态、generation、接口或请求 key，不能在恢复后覆盖新显示/网络状态。Radar owner 的 Stop/挂起会先失效并取消 generation，恢复只建立一个新 generation 并 prime 一轮，避免 refresh storm 或双 timer。

## 11. 分层渲染资源

可见 layered forms 统一复用：

- `NativeMethods.LayeredBitmapSurface`
- `UiFontCache`
- `DesignTokens`
- `BurnInProtection` 的像素微迁移、两级视觉状态、强调色反转和右列降亮处理

内容变化时才重建像素；仅整体透明度变化时复用现有位图提交 Alpha。尺寸变化、显示挂起和关闭必须释放 Bitmap、Graphics、字体、Region 与原生句柄。绘制失败可记录诊断并降级，但不能在 paint 路径同步访问网络、WMI、文件或外部进程。

headless owners 不拥有展示缓冲。Codex/Power 的旧 renderer 已删除，只保留抽象基类要求的空 `DrawWindowContent` 和恒 false 的 `CanRenderLayeredWindow()`；hidden `WidgetForm` 同样不提交 layered bitmap。

## 12. Burn-in、交互与 Z-order

- 右侧 13 个 tile 在自动模式使用同一个列 salt 和 Y 偏移。
- 左侧 10 个 tab 在自动模式使用同一个列 salt；X 始终钉住 work-area 左缘。
- 展开 board 可以使用自己的 named salt，但固定相同展开 X。
- 星盘圆心固定在目标显示器中央。
- `WidgetForm` hidden host 只拥有两级空闲状态，不绘制防烧屏像素；headless owners 完全不参与。`OperationForm` 在一级或二级时都通过独立的 `hiddenForBurnIn` 可见性来源执行 `Hide()`，不绘制也不占用鼠标；再次长按组合键可在显示策略允许时重新打开。
- 一级下，左侧 `EdgeDockTabForm` 静止态绘制深灰色梯形与角色色箭头，悬停只恢复当前梯形的角色色；右侧 tile/expand 使用 `BurnInProtection.LevelOneLuminancePercent = 45`，命中任意右侧窗口时整组恢复亮度和原始强调色。
- 进入二级时先强制收起当前右侧展开窗并清除其 tile owner；二级视觉保持一级结构，非悬停时只反转左箭头与右 tile 环形强调色。鼠标命中任意右侧小窗或展开窗时，整个右侧组临时按 Normal 呈现（亮度、原色、中心白字与展开窗中性文字全部恢复），但真实级别不退出二级；离开后立即重新变暗、反色并隐藏文字。左 tab 悬停时箭头与梯形一起恢复原色。角色色标签、灰色轨道、board 内容和 Operation 不做全位图反相。
- 鼠标移动在保护激活后是局部显现手势，不退出状态；点击、滚轮或键盘输入会退出并重启两级计时。显示挂起、布局编辑和关闭也归零状态。
- 夜间计划与防烧屏亮度在 `LayeredWidgetFormBase` 内相乘，任一策略都不能把另一策略已压低的像素重新提亮。
- 旧 `BurnInHiddenModeColorProtectionEnabled` 永久保留为 schema 88 退休输入；schema 89 的 `BurnInProtectionEnabled`、`BurnInLevelOneIdleSeconds` 与 `BurnInLevelTwoDelaySeconds` 是独立新设置，迁移不读取旧布尔值。

TopMost 恢复只遍历当前可见 forms，保持组内顺序，并把本程序表面放在受保护的 Codex 宠物/SeelenUI 层级策略所要求的位置。不得维护包含已删除表面的固定列表。

## 13. 全局布局编辑

`GlobalLayoutEditorForm.BuildEditableSurfaceIds()` 的规范集合恰好 23 项：

```text
LeftDockTab.Network
LeftDockTab.SpecBoard
LeftDockTab.Guard
LeftDockTab.CodexIq
LeftDockTab.ResetSpeed
LeftDockTab.SystemDay
LeftDockTab.Captions
LeftDockTab.Errors
LeftDockTab.Calendar
LeftDockTab.WslGit
MetricTile.Cpu
MetricTile.Memory
MetricTile.Disk
MetricTile.Network
MetricTile.Gpu
MetricTile.Npu
MetricTile.Power
MetricTile.Guard
MetricTile.CodexQuota
MetricTile.ClaudeQuota
MetricTile.DeepSeekQuota
MetricTile.AntigravityGeminiQuota
MetricTile.AntigravityClaudeGptQuota
```

进入编辑时，50% 黑色遮罩临时禁用环境隐藏，把这 23 个结构表面保持在遮罩上方。拖拽只修改位置、整列偏移或目标显示器；Enter 保存，Esc 恢复 baseline。

不得加入：

- 中央星盘和 10 个展开 board（由各自 tab 代表）。
- `Win11SettingsForm`。
- `WidgetForm` hidden host。
- Radar/Power headless owners。
- hover expand 临时表面。

`--test-layout` 必须断言规范 ID 集合、稳定顺序、启用过滤、列偏移边界和编辑前后可见性恢复。

## 14. 设置兼容边界

- `PowerThermalIntegratedEnabled` 仅兼容读取，在设置 UI 隐藏；它不能控制采样、owner 生命周期或显示。
- 旧独立展示的尺寸、位置、透明度、缩放和变体值不能创建额外表面。
- Network 始终按 Dock 结构运行；旧浮动展示选项不能改变 topology。
- Radar 设置控制 Codex 公共数据、Codex/Claude 官方额度、DeepSeek DPAPI 凭据入口、服务健康和测试；不包含 Claude 社区模型/fallback，也不控制 owner 可见性。
- 主显示/work-area 设置继续作为右 tile 列基线；不能因为 hidden host 没有画面而删除。
- 两级防烧屏的配色投影只作用于十个左 tab 与右侧 tile/expand；Operation 不参与配色而是在一级、二级均物理隐藏，board、Settings、hidden host 和 headless owners 不进入配色投影。
- schema 91 保留 `LeftDockButtonGapPixels` / `RightTileButtonGapPixels` 旧键名以兼容既有 `settings.ini`，但语义为 0–100 分布值；设置页左右两项都提供滑块与数字输入，既有 0–80 数值迁移时原样保留。schema 91 同时补齐 ResetSpeed 的 tab、透明度、缩放和自动收回设置。
- schema 92 补齐 SystemDay 的 tab、透明度、缩放和自动收回设置；schema 93 把 DeepSeek 余额 tile 追加到既有右列顺序。
- schema 94 退休 `OperationDoubleClickSpecialMenuEnabled`；旧键只作为迁移输入识别并在规范化保存时移除，双击行为不再可切回已删除的启动器。

新设置若影响可见表面，必须覆盖 defaults、clone、load/save、normalize、UI、migration 和 `--test-settings-bindings`；兼容键不得重新进入设置 UI。

## 15. 命令行与验证

当前离屏渲染入口：

```text
--render-networkmonitor
--render-tilecolumn
--render-operation
--render-resetspeedboard
--render-systemdayboard
--render-specboard <sample|current>
--render-specboardmanager <sample|current>
--render-guard <sample|current>
```

这些入口只渲染仍存在的可见表面或 board。所有样张数据都应由固定 fixture 或当前只读快照提供，不启动正式后台 owner。

建议验证：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-Arm64.ps1 -OutputPath .\_build\DesktopCodexAssistant-arm64-test.exe -Platform arm64
.\_build\DesktopCodexAssistant-arm64-test.exe --test
.\_build\DesktopCodexAssistant-arm64-test.exe --test-layout
.\_build\DesktopCodexAssistant-arm64-test.exe --test-settings-bindings
.\_build\DesktopCodexAssistant-arm64-test.exe --test-display-recovery
.\_build\DesktopCodexAssistant-arm64-test.exe --test-radar-display-lifecycle
.\_build\DesktopCodexAssistant-arm64-test.exe --test-operation-panel
```

人工核对重点：右侧恰好 13 个独立 tile、左侧恰好 10 个 tab/board、Operation 正常、Settings 可从任务栏/Alt+Tab 返回、全局编辑恰好 23 项、Network 只有 Dock 展示，以及三个隐藏对象从未出现在桌面、任务栏、布局编辑器或渲染样张中。

## 9. 自检期的离屏呈现与启动期不露面

自检要验证的正是真实的显示/隐藏策略，断言直接读 `Visible`（例如「侧表面隐藏后十一个磁贴都不可见、Operation 仍可见」），
所以那些窗口不能改成隐藏创建。但它们是回归测试而不是给用户看的界面：`--test` 系列一跑，桌面上就会依次闪过右侧磁贴列、
巨大的展开面板、左侧操作面板和左缘停靠标签，再加上 `--test-settings-bindings` 在屏幕左上角闪几下设置窗口，
看起来就像程序启动时的一串丑陋加载。

现行边界：

- `LayeredWidgetFormBase.OffscreenPresentationForSelfTest` 由 `Program.Main` 在检测到任意 `--test*` 参数时打开，
  正常启动永远为 false。
- 可见层在**最终落笔**处调用 `ApplySelfTestOffscreenOffset`：十一个磁贴、展开面板、操作面板、左缘停靠标签，
  以及八个看板的 `this.Location = BurnInProtection.*` 落点。`Visible` 仍为 true，断言不受影响。
- 仅靠落点还不够：不少定位分支要求 `owner` 非空（左侧停靠路径尤其如此），自检里 `owner == null` 时
  `PositionForDisplay()` 会直接早返回、**根本不设 Location**，窗口于是停在默认位置露在桌面上。
  因此 `LayeredWidgetFormBase.SetVisibleCore` 在窗口真正转为可见的那一刻再强制一次离屏坐标兜底。
  只在转可见时触发，所以不显示窗口的几何断言完全不受影响。
- 不要试图改在 `SetBoundsCore` 上一刀切：那样会同时改掉几何自检看到的坐标，实测会打坏
  展开面板贴边、Dock 钉边、管理窗命中目标与覆盖条悬停淡出四处断言。
- **几何计算必须保持纯净**：`ResolveRuntimeTileLocation`、`PinToLeftEdge`、`BurnInProtection.ApplyRuntimeOffset`
  与 `MetricTileExpandForm.ShowForTileGeometryForTest` 一律不带偏移，否则会把断言坐标的自检改坏。
  这是这套机制的关键约束——偏移只加在 `this.Location` 赋值那一步。
- `Win11SettingsForm` 的绑定覆盖率自检必须真的 `Show()` 才能枚举到已实例化的控件行，
  因此改为先 `MoveSelfTestWindowOffscreen` 再显示；它自己的 `ApplyDynamicResolutionSizing` 会在构造与
  分辨率变化时重新居中，把离屏坐标覆写掉，所以那一步也要带上偏移。`SpecBoardManagerForm.PositionForCapture`
  同理——但只在 `--test*` 下偏移，`--render-*` 仍要居中拍照。
- 两处自检因此改成与窗口实际落点无关：覆盖条悬停用例的光标点改为从 `form.Bounds` 推导（原本写死 `(500,260)`），
  管理窗的命中目标改用 `DrawToBitmap` 取得——命中目标在绘制时填充，而移出屏幕的窗口收不到真正的重绘，
  `Refresh()` 会静默变成空操作、算出 0 个命中目标。
- 启动期不再「先显示再隐藏」：`EnsureMetricTileWindows` 以前对十一个磁贴和展开面板做 `Show(this)` + `HideTile()/HidePanel()`，
  而那一刻窗口还没定位（构造里只设了 `Size`、没设 `Location`）、图层内容也没渲染过。现在改为 `PrepareHiddenChildWindow`：
  只设属主并触发 `Form.Handle` 建句柄，`Visible` 保持 false。真正的显示路径一律遵循
  **先定位、再 `Show`、再 `SetWindowPos`**。

验证方式是枚举进程的可见顶层窗口并读取坐标：修复前 `--test` 期间有 20 个窗口落在屏幕内（右侧 120×120 磁贴列、
左缘 10×60 停靠标签），修复后只剩 2 个——1 个 2×2 的隐藏宿主点和 1 个存在约 19ms 的几何自检窗口。

### 自检的桌面隔离

离屏只解决「看不见」。留在用户的交互桌面上，自检窗口仍可能成为前台窗口：`Win11SettingsForm` 这类可激活窗口的
默认焦点在搜索框，用户在别处敲的键会被它吃掉并改写过滤条件，随后某条无关断言失败（历史上表现为
`--test-settings-bindings` 偶发 `WinUI settings page wheel scroll failed`，失败率随用户是否在打字而变）。
现行做法由 `SelfTestDesktopIsolation` 负责：

- `Program.Main` 对任意 `--test*` 命令先调用 `SelfTestDesktopIsolation.TryRelay`，它排在存储迁移、日志初始化和
  任何窗口创建之前。转交进程用 `CreateDesktop` 建一个名为 `DcaSelfTest-<pid>` 的私有桌面，把同一条命令行加上
  `--selftest-isolated-child` 启动到该桌面，等待并原样返回子进程退出码；标准输入/输出/错误句柄一并交给子进程。
- 系统只把键盘和鼠标输入送给输入桌面，私有桌面永远不是输入桌面。因此隔离对整个子进程的所有线程、所有窗口成立，
  不依赖各窗体自己配合，被测窗口也不需要为自检改成「不激活」而与正式窗口不一致。
- 子进程以**线程实际所在的桌面名**为准校验自己确实被隔离，而不是以标记参数为准；校验失败或桌面/进程创建失败时
  以 `IsolationFailureExitCode`（3）退出且不运行自检，不静默退回用户桌面。
- 私有桌面上没有系统的输入法服务进程，文本输入框架会在子进程内加载（实测约多出 26 个模块、140 个句柄，一次性）。
  `SettleInputStack` 用一个原生窗口触发它，并等进程资源计数连续 `SettleQuietMilliseconds`（600 ms）没有再增长才开始自检，
  上限 `SettleMaximumMilliseconds`（4000 ms）；否则资源增量类自检（如 `--test-radar-display-lifecycle`）会把这笔
  一次性开销算成泄漏。实测初始化主体在约 90 ms 内完成，约 355 ms 还有一步延迟初始化（GDI +6），之后只有回落，
  所以安静窗口必须长于那段约 270 ms 的间隔；每条自检命令因此多出约 1 秒。
  这一步只能用原生窗口：自检随后要调用 `Application.SetCompatibleTextRenderingDefault`。
- 那个原生窗口同时是**前台锚**，保留到进程退出。真实桌面上总有别的程序占着前台，不激活的被测窗口显示或隐藏不会
  改变前台；空的私有桌面上每次显示都会让前台易主，进程内的输入框架随之再做一轮延迟初始化（约 270 ms 后 GDI +6）。
  实测保留锚窗口后 `--test-radar-display-lifecycle` 的 GDI 增量由 6-9 回到 0，与真实桌面基线一致。
- 子进程挂在 `KILL_ON_JOB_CLOSE` 作业上，外部超时杀掉转交进程时不会在看不见的桌面上留下孤儿进程。
- `--selftest-user-desktop` 显式改回当前交互桌面运行，仅用于调试或无权创建桌面的环境；此时不再有输入隔离保证。
- 桌面隔离只覆盖窗口与输入；运行数据目录由下一节的 `SelfTestDataIsolation` 隔离。注册表、命名管道和命名互斥量
  与正式进程相同。`--render-*` 两种隔离都不走。

`--test` 末尾的 `SelfTestDesktopIsolation.RunSelfTest` 输出当前桌面与输入桌面的名称作为证据。

### 自检的运行数据隔离

自检进程与常驻实例原本共用 `%LOCALAPPDATA%\DesktopCodexAssistant`。自检里预期内的异常（如
`CodexTaskPresentation.RunSelfTest` 故意抛的 `provider failure`）和任何失败的自检都会经 `Program.LogException`
落进正式的 `error.log`，排障时读这份日志的人和代理会把它们当成真实故障；`--test` 还会创建真实的 `WidgetForm`
并启动 headless Radar owner，把自己的样本追加进常驻实例的历史 JSONL 和探测日志（实测一次 `--test` 写入
`DesktopCodexAssistant.log`、`error.log`、`gfw-probe.log`、`network-check-history.jsonl` 与当日 `system-day` 文件）。
现行做法由 `SelfTestDataIsolation` 负责：

- 数据根目录只有一个来源 `Logger.DirectoryPath`，日志、历史 JSONL、缓存、设置、状态文件和 DPAPI 凭据文件的路径
  全部由它派生。新增持久化文件必须沿用这一点，不得再直接拼 `Environment.SpecialFolder.LocalApplicationData`，
  否则该文件会漏出隔离。
- 转交进程在 `SelfTestDesktopIsolation.RunIsolatedChild` 里、启动子进程之前调用
  `SelfTestDataIsolation.TryCreateForChild`：在系统临时目录下建 `DesktopCodexAssistant-SelfTestData-<guid>`，
  经环境变量 `DCA_SELFTEST_DATA_DIRECTORY` 交给子进程；子进程退出、作业句柄关闭之后由转交进程删除。
  删除方活得比写入方久，所以子进程崩溃或被作业终止也照样清理。
- 执行自检的进程在 `Program.Main` 里 `TryRelay` 返回 `false` 之后立刻调用 `SelfTestDataIsolation.TryActivate`，
  它排在存储迁移、历史日志初始化和第一条日志之前，通过 `Logger.RedirectStorageForSelfTest` 把数据根目录换成隔离目录。
  环境变量只是声明：只有指向「临时目录的直接子目录且带本程序前缀」的现存目录才被接受。
- `--selftest-user-desktop` 没有转交进程，执行进程自己创建隔离目录并在 `ProcessExit` 时尽力删除。
- 读写一起隔离：自检看不到正式的 `settings.ini`、缓存和凭据文件（Claude setup-token、DeepSeek key、日历订阅链接），
  等同于一台全新机器；自检需要的输入必须自己构造。`MigrateLegacyStorage` 在自检进程里直接跳过。
- 建不出隔离目录时以 `IsolationFailureExitCode`（3）退出且不运行自检，绝不退回正式目录。
- 转交进程被外部强杀时没有人清理；下一次创建隔离目录时顺带删除创建时间早于 `StaleDirectoryAge`（24 小时）的遗留目录。
- 不在隔离范围内：其他程序的文件（`~/.codex`、`~/.claude`、翻译器）、注册表、命名管道与命名互斥量
  （包括 `Logger` 的追加/轮转互斥量，自检写隔离目录时仍与常驻实例短暂共用它）；以及调用方用 `--out` 显式指定的输出路径。

`--test` 与 `--test-logger` 末尾的 `SelfTestDataIsolation.RunSelfTest` 断言 14 个默认路径解析结果都落在隔离目录内、
没有一个落在正式目录内，并走一遍真实的 `Logger.Error` 写入路径确认 `error.log` 写在隔离目录里。

## 10. 启动耗时与 PDH 计数器的后台初始化

窗口出现之前的一切都跑在启动的 UI 线程上，用户看到的就是这段黑屏。为免再靠猜，
`Program.Main` 与 `WidgetForm` 的子窗口生命周期各记一行分段耗时（`Startup profile` / `Child lifecycle profile`），
`PdhSampler` 构造内部再记一行 `PDH ctor profile`。

实测（本机 ARM64）：`PdhSampler` 构造占 **2652ms**，而窗口前总耗时才 2778ms——它一个就是 95%。
构造内部没有单一热点：CPU 的 WMI 查询约 300ms、每核计数器约 440ms、NPU 探测约 520ms，
其余约 1.1s 散在几十处 `AddFirstAvailable` 的 PDH 枚举里。

因此把整段初始化挪到后台线程：

- 构造函数只启动 `PdhSamplerInit` 线程，立刻返回；原构造体成为 `InitializeCountersCore()`。
- 所有字段由该线程一次性写入，完成后 `Volatile.Write(ref initialized, 1)`；读取侧先 `Volatile.Read`
  再访问这些字段，由此获得所需的内存序，不必给每个字段单独加锁。这些字段的 `readonly` 也因此去掉。
- `Sample()` 在未就绪时返回空 `PerfSnapshot`，`RequestDiskUsageRefresh()` 静默跳过——
  查询句柄和计数器此时都还不存在，碰它们是未定义行为。UI 先画出来，下一拍就有真实读数。
- `Dispose()` 先 `Join` 初始化线程（5 秒上限）再关句柄；等待超时则不去动那两个句柄。
- 需要真实读数的路径用 `WaitUntilReady(timeoutMs)` 等待，磁贴运行时自检就是这么做的，
  以免把「还没初始化完」误判成「采集不到」。

结果：窗口前耗时 **2778ms → 109ms**，首个可见窗口 **5150ms → 1157ms**。

## 11. 启动入场动画

右侧可见磁贴自屏幕外缘依次滑入并淡入（每枚错开 32ms、单枚 280ms、缓出三次曲线），
中央时钟在磁贴进场后原位淡入。由 `StartupIntroAnimationEnabled` 控制，默认开启。

代价被刻意压到最低：动画只改 `UpdateLayeredWindow` 的目标落点与整窗 alpha
（`LayeredWidgetFormBase.ApplyIntroFrame` / `ClearIntroFrame`），`refreshNativeBitmap` 为 false，
内容位图原样复用，因此没有任何表面在动画期间重绘。

**帧由 `StartStartupIntro` 同步驱动，不要改回 WinForms 定时器。** 实测定时器方案的首帧要等 645ms：
启动期这条 UI 线程被各看板的维护定时器和主采样定时器占满，16ms 的入场帧根本抢不到，
磁贴会以起始帧（alpha 0）静止半秒以上——比没有动画更糟。分层窗口靠 `UpdateLayeredWindow` 直接更新、
不经过 `WM_PAINT`，所以入场根本不需要消息循环。同步驱动期间 UI 线程被占住 640ms，
那正是「入场」本身，之后启动工作立刻继续；`UiHangWatchdog` 的阈值是 10 秒，远不触发。

`CompleteStartupAfterIntro()` 把 `StartGuardControlServer` / 主采样定时器 / Seelen 脉冲 / WinD 恢复监视
推迟到入场收尾后再启动，避免它们和动画抢线程；PDH 计数器本来也要几秒才就绪，首次采样早跑只会拿到空快照。
关闭动画时这几步立即执行，顺序不变。

自检覆盖缓动端点精确为 0/1、单调性、缓出（中点过半）、按磁贴序号错开、总时长取两条线里晚的那条，
以及同步入场的时长上限 900ms。

## Antigravity 额度呈现

`MetricTileModel` 追加两个稳定 ID：`AntigravityGeminiQuota`（青色 AG GEM）和 `AntigravityClaudeGptQuota`（紫色 AG C/G）。两者复用 `MetricTileForm` 的分层位图、点击穿透、烧屏保护、列排列及共享 hover expand；每个窗口的五小时余量为同色系浅青/浅紫内圈（比外圈细，保持完整圆环透明度和清晰间距），每周余量为青色/紫色外圈，中心数值为周余量；中心字号为内圈留出空间。未知窗口独立抑制圆环，0 为已耗尽。`MetricTileExpandForm.Antigravity.cs` 以两个并列窗口显示百分比、剩余条、当地重置时间和倒计时；文本尺寸来自实际字体，字体缓存随挂起和销毁释放。

设置 schema 110 通过扩展现有位置数组与顺序 ID 保留前 11 项，新增两项默认自动位置。数据契约见 `Docs/CodexRadar-Architecture.md`，刷新策略见 `Docs/Component-Refresh-Rules.md`。

ERRORS 看板的三分区投影与采集边界见 `Docs/ErrorsBoard-Architecture.md`；窗口沿用 IQ 的 Dock 生命周期与共享持久隐藏门控。
