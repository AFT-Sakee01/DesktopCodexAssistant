# 日历看板（左缘第九看板）执行规格

- 规格版本：v2.0.1.08
- 创建时间：2026-09-17 02:53:00（Asia/Tokyo）
- 生成模型：Fable5
- 目标：左侧停靠区新增第九个看板「日历」，提供时间轴模式与日历模式互切，可选接入 Google / Microsoft 日历（在设置窗口链接），并把 DCA 自身的时间信息合并到同一条轴上。

本文是快照，开始执行后正文不再修改。需求变化另发新规格。

## 1. 需求映射

| 用户要求 | 落点 |
|---|---|
| 左侧再接入一个日历面板 | 新增 `EdgeDockTabRole.Calendar` 与 `CalendarBoardForm`，成为左缘第 9 个 tab/board；全局布局可编辑项由 22 增至 23 |
| 时间轴模式 / 日历模式可切换 | 看板头部分段开关「时间轴 / 日历」，状态持久化到 `CalendarBoardViewMode` |
| 可选接入 Google、微软日历 | ICS 私密订阅链接：Google「iCal 格式的私密地址」、Outlook「发布日历 ICS 链接」；两条链路各自独立开关 |
| 在设置中链接 | 设置窗口「操作面板」页新增两个命令按钮 `CalendarGoogleIcsCommand` / `CalendarMicrosoftIcsCommand`，各自打开粘贴/清除对话框 |
| DCA 自身时间信息合并显示 | `CalendarInternalAgendaBuilder` 从既有 cache-only 快照派生内部条目，叠加到同一时间轴/日历 |

## 2. 实现范围

### 2.1 新增源码

| 文件 | 职责 |
|---|---|
| `Core/CalendarBoardSnapshot.cs` | 事件/内部条目数据契约、`CreateEmpty()`、`Clone()`、签名 |
| `Core/IcsCalendarParser.cs` | RFC 5545 子集解析：折行还原、转义、`VEVENT`、`DTSTART/DTEND/DURATION`、全天 `VALUE=DATE`、`SUMMARY/LOCATION/STATUS`、`RRULE`（FREQ/INTERVAL/COUNT/UNTIL/BYDAY/BYMONTHDAY/BYMONTH）、`EXDATE`、`RECURRENCE-ID`、`VTIMEZONE` 的 TZID→Windows 时区回退 |
| `Core/CalendarAgendaCollector.cs` | 后台拉取两条 ICS、解析、在窗口内展开重复、合并排序、发布 clone；单飞 + generation 失效 |
| `Core/CalendarInternalAgendaBuilder.cs` | 纯函数：settings + ResetSpeed 快照 + GuardRuntime 只读态 → 内部条目列表 |
| `Core/CalendarIcsLinkStore.cs` | 两条订阅链接的 DPAPI 读写（`SecretStore`），落在 `%LOCALAPPDATA%\DesktopCodexAssistant` |
| `Core/CalendarBoardForm.cs` | 看板壳：停靠/悬停展开/外点收起/全屏抑制/挂起恢复/防烧屏，与其余八块一致 |
| `Core/CalendarBoardForm.Layout.cs` | 两种模式的全部绘制 |
| `Core/CalendarBoardForm.RenderSample.cs` | `--render-calendarboard` 离屏样张 |
| `Core/OperationForm.CalendarBoard.cs` | 归属与跨窗路由，含内部条目合并 |

### 2.2 改动点

`Core/EdgeDockTabForm.cs`（角色枚举/口音/队列）、`Core/LeftDockLayout.cs`（默认队列、透明度/缩放/中心 Y/启用位/标签、自检扩到九角色）、`Core/OperationForm.SpecBoard.cs`（`LeftDockBoardKind.Calendar` 与互斥成员）、`Core/OperationForm.cs`（构造/全屏/挂起/恢复/释放）、`Core/WidgetForm.cs`（采集器所有权与 Tick）、`Core/GlobalLayoutEditorForm.cs`（第 23 个可编辑面）、`Core/BurnInProtection.cs`（两个盐）、`Core/DesignTokens.cs`（角色口音）、`Settings/WidgetSettings.cs`（11 个新键 + schema 112 迁移）、`Settings/Win11SettingsForm.cs`（设置分组、标题、提示、范围、两个链接对话框）、`DesktopCodexAssistant.cs`（渲染 CLI 与自检登记）、`Build-Sources.json`。

## 3. 架构与数据流

```
ICS URL (DPAPI 文件)                    既有 cache-only 快照
      │                                  ResetSpeedBoardSnapshot
      ▼                                  GuardRuntime(只读)
CalendarAgendaCollector                  WidgetSettings(夜间时段)
  ThreadPool 拉取/解析/展开                        │
      │ 发布 clone                                 ▼
      ▼                            CalendarInternalAgendaBuilder(纯函数)
WidgetForm(所有者) ──► OperationForm.ResolveCalendarSnapshot() ──► CalendarBoardForm
```

- 看板构造与绘制不得发起 I/O 或采样；只读取 collector 已发布的 clone。
- collector 只在看板可见时刷新（`SetVisible`），与 `ErrorsBoardCollector` 同一契约。
- 内部条目在投影时合并，是纯函数，不新增任何采样源。

## 4. 数据契约

```
CalendarEventKind { External, Internal }
CalendarInternalKind { Night, GuardDisplay, GuardPowerMode, BatteryCarePause,
                       QuotaFiveHourReset, QuotaWeeklyReset, SpeedWindow, ResetCreditExpiry }
CalendarSourceKind { Google, Microsoft, Internal }

CalendarBoardEvent: Key, Kind, Source, InternalKind, Title, Location,
                    StartLocal, EndLocal, AllDay, PointInTime, Cancelled
CalendarBoardSourceState: Source, Enabled, Configured, Available, UnavailableReason,
                          EventCount, FetchedKnown, FetchedLocal
CalendarBoardSnapshot: Events, Sources, UpdatedKnown, UpdatedLocal, WindowStartLocal, WindowEndLocal
```

窗口固定为 `[今天-7 天, 今天+60 天]`，重复事件只在该窗口内展开，单条 ICS 展开上限 2000 实例。

## 5. 两种模式

### 5.1 时间轴模式（默认）

- 单日垂直时间轴。左列为小时刻度，纵向范围自适应：取当日全部条目的最早/最晚时刻并外扩 1 小时，下限 6 小时跨度，无条目时显示 08:00–22:00。
- 事件块按时刻定位；同时段重叠事件横向等分。全天事件置于轴顶的全天带。
- 内部条目走独立窄泳道（轴左侧），区间型画条、时刻型画刻度标记，与外部事件配色分离。
- 「现在」线只在显示当天时绘制。
- 头部 `‹ 今天 ›` 三键翻日；底部脚注显示来源状态与刷新时间，右侧为刷新/关闭。

### 5.2 日历模式

- 6×7 月网格，周起始由 `CalendarWeekStartsMonday` 决定。
- 每格：日期数字、最多 3 条事件条（超出显示 `+N`）、内部条目以底部小点表示。
- 今天描边高亮，选中日填充高亮；点击某日选中并在网格下方显示该日紧凑议程条。
- 头部 `‹ 年月 ›` 翻月。

两模式共用头部左侧的分段开关、右上的刷新与关闭热区、底部脚注。

## 6. 设置键（11 个 + 2 个命令）

| 键 | 类型 | 默认 | 范围 |
|---|---|---|---|
| `CalendarBoardLeftDockEnabled` | bool | true | — |
| `CalendarBoardTransparencyOverridePercent` | int | -1 | -1 / 0–90 |
| `CalendarBoardScaleOverridePercent` | int | -1 | -1 / 40–200 |
| `CalendarBoardLeftDockTabCenterY` | int | 自动 | 自动或屏幕 Y |
| `CalendarBoardAutoHideSeconds` | int | 30 | 0–600 |
| `CalendarBoardViewMode` | enum | Timeline | Timeline / Month |
| `CalendarGoogleIcsEnabled` | bool | false | — |
| `CalendarMicrosoftIcsEnabled` | bool | false | — |
| `CalendarRefreshMinutes` | int | 15 | 5–240 |
| `CalendarInternalAgendaEnabled` | bool | true | — |
| `CalendarWeekStartsMonday` | bool | true | — |

命令项：`CalendarGoogleIcsCommand`、`CalendarMicrosoftIcsCommand`。

订阅链接本身**不入 settings.ini**：它等同凭据，按 `SecretStore` DPAPI 加密写入
`%LOCALAPPDATA%\DesktopCodexAssistant\calendar-google-ics.bin` 与 `calendar-microsoft-ics.bin`。

## 7. 日志与隐私边界

- 日历事件标题、地点、参与人属用户隐私数据：**不落盘、不进日志、不进任何快照文件**，只在内存中存在，与字幕文本同级。
- 日志只记录计数、耗时、HTTP 状态码与错误码，禁止记录 URL（含 token 段）与事件正文。
- 解析失败、HTTP 失败只更新对应 `CalendarBoardSourceState.UnavailableReason`，不抛到 UI 线程。

## 8. 安全与兼容

- 只接受 `https://` 订阅地址；拒绝其它协议并给出可读原因。
- 单次响应上限 2 MiB，请求 15 秒硬截止，走 `BoundedHttpTextReader`。
- 既有八看板的 tab 顺序、坐标、隐藏位不得被本次变更改写；schema 112 只追加，靠 `NormalizeColumnButtonOrder` 把 `Calendar` 追加到队尾。
- `PowerThermalIntegratedEnabled` 等既有兼容位不受影响。

## 9. 验证

| 命令 | 覆盖 |
|---|---|
| `--test` | 解析器、重复展开、内部条目派生、快照 clone、互斥成员自检 |
| `--test-layout` | 九角色停靠队列、混合缩放、间距、23 面布局计划 |
| `--test-settings-bindings` | 11 个新键的默认/克隆/存取/归一化/迁移/设置 UI 绑定 |
| `--test-logger` / `--test-display-recovery` / `--test-operation-panel` | 无回归 |
| `--render-calendarboard` | 时间轴、日历、未链接空状态、紧凑宽度四张样张 |
| `python Docs/validate_docs.py` + `git diff --check` | 文档 Gate |

## 10. 限制

- 只读：不创建、不修改、不删除远端日历事件。
- 不做 OAuth / 不注册应用；接入代价是用户在 Google 日历设置里取一次「iCal 格式的私密地址」、在 Outlook 里发布一次日历。
- 不支持 `VTODO` / `VJOURNAL` / 附件 / 参与人列表。
- `RRULE` 的 `BYSETPOS`、`BYWEEKNO`、`BYYEARDAY` 不展开，遇到时按单次事件处理并在来源状态里标注降级。
