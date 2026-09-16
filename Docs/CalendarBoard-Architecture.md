适用版本：2.0.1.08
左缘第九看板「日历」的数据链路、两种视图、订阅凭据与隐私边界。

## 表面与所有权

| 角色 | 承担者 |
|---|---|
| 停靠标签 | `EdgeDockTabRole.Calendar`，口音 `DesignTokens.Colors.CalendarAccent`（薄荷绿），防烧屏盐 `BurnInProtection.CalendarBoardDockTabSalt` |
| 看板窗口 | `CalendarBoardForm`（`.cs` 壳 + `.Layout.cs` 公共骨架 + `.Views.cs` 两种视图 + `.RenderSample.cs`），防烧屏盐 `CalendarBoardSalt` |
| 数据所有者 | `CalendarAgendaCollector`，由 `WidgetForm` 构造、Tick、Dispose |
| 跨窗路由 | `OperationForm.CalendarBoard.cs` |
| 订阅链接 | `CalendarIcsLinkStore`（DPAPI 文件，不入 settings.ini） |

看板参与与其余八块完全相同的停靠契约：悬停展开、外点收起、失焦自动收回、全屏抑制、显示挂起/恢复、`LeftDockBoardKind` 互斥。展开时 `PrepareForCalendarBoardOverlayShow()` 收起其余八块。

## 数据流

```
ICS 订阅链接（DPAPI 文件）          既有 cache-only 快照
        │                        ResetSpeedBoardSnapshot / GuardRuntime / WidgetSettings
        ▼                                     │
CalendarAgendaCollector                       ▼
  ThreadPool 拉取 → 解析 → 展开     CalendarInternalAgendaBuilder（纯函数）
        │ 发布 clone                          │
        └──────► OperationForm.ResolveCalendarSnapshot() ◄──┘
                              │
                              ▼
                      CalendarBoardForm
```

- 看板构造与绘制不得发起 I/O 或采样，只读取已发布的 clone；`RequestRefresh` 只推进 owner 的令牌。
- `CalendarAgendaCollector` 只在看板可见时刷新（`SetVisible`），与 `ErrorsBoardCollector` 同一 generation / 单飞 / 可见性契约。
- 内部条目在投影时由纯函数合并，输入是 `CalendarInternalAgendaInput` + `ResetSpeedBoardSnapshot`，不新增任何采样源。

## 外部日历接入

只支持 ICS 私密订阅链接，只读：

| 来源 | 取链接位置 |
|---|---|
| Google | 日历设置 → 选择日历 → 「日历的私密地址」→ iCal 格式 |
| Microsoft | Outlook 网页版 → 日历 → 共享 → 发布日历 → ICS 链接 |

- 设置窗口「操作面板 → 日历看板」两个命令按钮 `CalendarGoogleIcsCommand` / `CalendarMicrosoftIcsCommand` 负责粘贴与清除；对话框从不回显已保存的链接，只显示主机名与长度。
- 链接等同凭据，经 `SecretStore` 以当前用户 DPAPI 加密写入 `%LOCALAPPDATA%\DesktopCodexAssistant\calendar-google-ics.bin` 与 `calendar-microsoft-ics.bin`；`settings.ini` 只保存两个启用开关。
- 只接受 `https://`，`webcal://` 自动改写为 `https://`；长度上限 2048 字符。
- 请求走 `BoundedHttpTextReader`，响应上限 2 MiB、硬截止 15 秒、最多 5 次重定向；响应必须含 `BEGIN:VCALENDAR`。
- 连续失败按 `CalendarRefreshMinutes × 2^失败次数` 退避，上限 60 分钟。

## ICS 解析范围

`IcsCalendarParser` 实现 RFC 5545 的一个只读子集：折行还原、TEXT 转义、`VEVENT`、`DTSTART/DTEND/DURATION`、`VALUE=DATE` 全天、`SUMMARY/LOCATION`、`STATUS:CANCELLED`、`EXDATE`、`RDATE`、`RECURRENCE-ID` 覆盖，以及 `RRULE` 的 `FREQ/INTERVAL/COUNT/UNTIL/BYDAY/BYMONTHDAY/BYMONTH/WKST`。

时区按 `TZID` → Windows 时区 → 内置 IANA 映射 → 该 ICS 自身 `VTIMEZONE` 的 `STANDARD` 固定偏移 的顺序解析；全部失败按浮动本地时间处理。`DATE` 值永远不跨时区换算。

不实现：`VTODO` / `VJOURNAL` / 参与人 / 附件 / 提醒，以及 `BYSETPOS` / `BYWEEKNO` / `BYYEARDAY`。命中后者时该系列降级为只显示首次，并在来源状态里标注「部分重复规则降级」——错误的系列比诚实的降级更有害。

展开窗口固定为 `[今天-7 天, 今天+60 天]`（`CalendarBoardSnapshot.WindowPastDays/WindowFutureDays`），单系列上限 2000 个实例、单次解析上限 6000 条。无 `COUNT` 的规则先按周期算术跳到窗口起点再逐个展开，否则一条 2015 年起的每日日程会在到达今天前耗尽迭代预算而整条消失。

## 两种视图

头部左侧是「时间轴 / 日历」分段开关，切换即写回 `CalendarBoardViewMode`；中间是 `‹ 标题 ›` 与「今天」；底部是「刷新 / 关闭」与逐来源状态。

**时间轴**：单日垂直轴。纵向范围按当日条目自动取景（最早-1h 至最晚+1h，最小 6 小时跨度，空日回落 08:00–22:00），当天还会纳入「现在」。夜间时段刻意不参与取景：它每天覆盖 22:30–07:00，否则每条时间轴都会被钉死成 0–24 小时视图。全天事件在轴顶的全天带；外部事件按重叠簇等分列宽；内部区间走轴左的独立窄泳道；内部时刻画虚线加右对齐标签；当天画红色「现在」线。

**日历**：6×7 月网格，周起点由 `CalendarWeekStartsMonday` 决定。每格显示日期、事件条（放不下时退化为计数）、以及非夜间内部条目的小圆点。今天用红环、选中日用薄荷填充；点击某日同时移动时间轴焦点。网格下方一行是选中日摘要。

两种视图的每一处行高都由 `MeasureLineHeight` 按实际字体测量后累加，月格能放几条事件条由格子自身矩形反算——机器字体度量不同不会造成重叠。

## 内部日程

`CalendarInternalAgendaBuilder` 由 `CalendarInternalAgendaEnabled` 控制，全部读既有缓存：

| 条目 | 来源 |
|---|---|
| 夜间时段 | `NightScheduleEnabled` + 起止分钟，跨午夜按次日结束 |
| GUARD 亮屏 / 电源模式锁定 / 电池保养暂停 | `OperationForm.PeekGuardRuntime()` 的只读状态 |
| 5 小时与周额度重置时刻、速蹬窗口、重置卡到期 | `ResetSpeedBoardSnapshot` |

## 隐私边界

日历标题、地点属用户隐私数据：只存在于内存快照中，**不落盘、不写日志、不进任何状态文件**，与 `CaptionTranscript` 同级。`CalendarBoardSnapshot.Signature()` 刻意只用键的哈希与时间戳，不含标题。日志只记录条数、HTTP 状态码与错误码，永不记录订阅 URL。

## 设置键

`CalendarBoardLeftDockEnabled`、`CalendarBoardViewMode`、`CalendarGoogleIcsEnabled`、`CalendarMicrosoftIcsEnabled`、`CalendarRefreshMinutes`、`CalendarInternalAgendaEnabled`、`CalendarWeekStartsMonday`、`CalendarBoardTransparencyOverridePercent`、`CalendarBoardScaleOverridePercent`、`CalendarBoardLeftDockTabCenterY`、`CalendarBoardAutoHideSeconds`。迁移版本 112 只追加队列成员并强制两个账户开关为关。

## 验证

`--test`（快照 / 解析器 / 重复展开 / 内部条目 / 采集器状态机）、`--test-layout`（九角色停靠队列）、`--test-settings-bindings`（十一个键的默认/克隆/存取/归一化/迁移/UI 绑定）、`--test-operation-panel`（`CalendarBoardForm.RunSelfTest`）、`--render-calendarboard`（时间轴 / 日历 / 未链接 / 紧凑四张样张）。
