# 日历看板实现与正式部署交付

- goal：左侧再接入一个日历面板，时间轴模式与日历模式可切换，可选接入 Google / 微软日历（在设置中链接）
- spec：`Docs/Technical/Fable5-CalendarBoard-SPEC-v2.0.1.08-20260917-025300.md`
- spec SHA-256：`c35993a0754c46ed734e632f45072274f6c0ba63e8c8fff5f5566781663fa2bd`
- 版本：2.0.1.08
- 生成模型：Fable5
- 时间：2026-09-17 03:12:58（Asia/Tokyo）

## 1. 需求映射

| 规格条目 | 实现 | 证据 |
|---|---|---|
| 左缘新增第九个停靠面板 | `EdgeDockTabRole.Calendar` + `CalendarBoardForm`；`LeftDockBoardKind.Calendar` 进入互斥成员 | `--test` 打印「Left-dock mutual exclusion: PASS 9 boards share one collapse membership」 |
| 时间轴 / 日历双模式可切换 | 看板头部分段开关，写回 `CalendarBoardViewMode` | `--render-calendarboard` 四张样张；`--test-operation-panel` 的「Calendar layout: PASS overlap packing, axis framing…」 |
| 可选接入 Google / Microsoft 日历 | ICS 私密订阅链接，两条来源各自独立开关与凭据文件 | `--test` 的「Calendar link store / Calendar collector」两条 PASS |
| 在设置中链接 | 设置「操作面板 → 日历看板」分组新增两个链接对话框与九个可绑定键 | `--test-settings-bindings`：bound=171 exempt=87，「Calendar board settings: PASS …migrate(v111->v112)」 |
| DCA 自身日程合并到同一条轴 | `CalendarInternalAgendaBuilder` 纯函数 | `--test` 的「Calendar internal agenda: PASS midnight-crossing night band, guard spans and quota moments」 |

## 2. 实现范围

新增 `Core/CalendarBoardSnapshot.cs`、`IcsCalendarParser.cs`（含 `RecurrenceExpander`）、`CalendarIcsLinkStore.cs`、`CalendarAgendaCollector.cs`、`CalendarInternalAgendaBuilder.cs`、`CalendarBoardForm.cs` / `.Layout.cs` / `.Views.cs` / `.RenderSample.cs`、`OperationForm.CalendarBoard.cs`。

改动 `EdgeDockTabForm`、`LeftDockLayout`、`OperationForm`(+`.SpecBoard`)、`GlobalLayoutEditorForm`、`WidgetForm`、`BurnInProtection`、`DesignTokens`、`ProductIdentity`、`WidgetSettings`、`Win11SettingsForm`、`DesktopCodexAssistant.cs`、`Build-Sources.json`。

全局布局可编辑面由 22 项增至 23 项（13 磁贴 + 9 停靠 tab + Operation）。

## 3. 架构与流程

见 `Docs/CalendarBoard-Architecture.md`（本主题 owner 文档）。要点：`WidgetForm` 持有 `CalendarAgendaCollector` 并在既有 PDH tick 推进；只有看板展开时才拉取；UI 只读克隆投影；内部日程在投影时由纯函数合并；看板构造与绘制不发起任何 I/O。

## 4. 关键模块与接口

| 接口 ID | 说明 |
|---|---|
| `external_api.calendar.ics_subscription` | 只读 GET 用户粘贴的 https ICS 地址；不登记具体 URL |
| `internal_api.calendar_board.snapshot` | `GetSnapshot / SetVisible / RequestRefresh / Tick` |
| `file_format.calendar.ics_link` | `calendar-google-ics.bin` / `calendar-microsoft-ics.bin`（DPAPI） |
| `command.calendar_board.render_sample` | `--render-calendarboard [--out 目录]` |

## 5. 复用的既有能力

`LayeredWidgetFormBase`、`EdgeDockTabForm`、`LeftDockLayout`、`BurnInProtection`、`UiFontCache`、`DesignTokens`、`OutsideClickDismissalMonitor`、`BoundedHttpTextReader`、`SecretStore`、`TimingStats`。未新增第三方依赖，未新增 timer。

## 6. 数据、配置与日志

十一个新设置键 + schema 112 迁移（迁移只追加队列成员并强制两个账户开关为关）。订阅链接以 DPAPI 落在 `%LOCALAPPDATA%`，不入 `settings.ini`。日历事件标题与地点只在内存，不落盘、不进日志；日志只记录条数、HTTP 状态码与错误码。

## 7. 安全与兼容

只接受 `https://`（`webcal://` 自动改写），长度上限 2048；响应上限 2 MiB、硬截止 15 秒、最多 5 次重定向、必须含 `BEGIN:VCALENDAR`。既有八个停靠位的顺序、坐标与隐藏位未被改写。只读：不创建、修改或删除远端日历事件。

## 8. 验证证据

| 命令 | 结果 |
|---|---|
| `Build-Arm64.ps1 -RequireTrackedSources` | 成功，`_formal/candidate-2.0.1.08`，FileVersion=2.0.1.08，SHA256=`E8E03C54A1A0E010764D100AF19C0FCE55CAA0FEC01FE942697E97257B5F59E3` |
| `--test` | ExitCode=0（新增 CalendarBoardSnapshot / IcsCalendarParser / CalendarAgendaCollector 三个具名自检共六条 PASS） |
| `--test-logger` | ExitCode=0 |
| `--test-layout` | ExitCode=0（九角色队列、混合缩放、23 面布局计划） |
| `--test-settings-bindings` | ExitCode=0（250 持久化属性、bound=171 exempt=87、v111→v112 迁移） |
| `--test-display-recovery` | ExitCode=0 |
| `--test-operation-panel` | ExitCode=0（含 `CalendarBoardForm.RunSelfTest`） |
| `--render-calendarboard` | 四张样张（时间轴 / 月历 / 未链接 / 紧凑），断言页眉控件顺序不重叠、页脚不越界、42 个日格全部落在板内 |
| `python Docs/validate_docs.py` | PASS（219 条历史越表警告，均与本次无关） |
| `git diff --check` | 无输出 |
| 部署后 | `--guard status` 返回 `product_version: 2.0.1.08`，`ok: true`；PID 14748，父进程 WmiPrvSE.exe |

## 9. 与 spec 的偏离

无功能性偏离。两处实现细节在规格之外补充：

1. 规格第 5.1 节写「纵向范围自适应」，实现额外把**夜间时段排除在取景输入之外**。夜间带每天覆盖 22:30–07:00，若参与取景会把每条时间轴钉死成 0–24 小时视图，一小时的会议被压到几像素高且标题绘不下。
2. 规格未规定无 `COUNT` 的长期重复规则如何处理起点远早于窗口的情形。实现按周期算术先跳到窗口起点再逐个展开，否则一条 2015 年起的每日日程会在到达今天前耗尽迭代预算而整条消失。

## 10. 限制与残留风险

- ICS 解析尚未在真实 Google / Outlook 订阅上验证：本机没有已配置的订阅链接，首次链接后需人工确认重复事件与时区落点。
- `TZID` 既不是 Windows id 又不在内置 IANA 映射表内时，回退到该 ICS 自身 `VTIMEZONE` 的 `STANDARD` 固定偏移，夏令时期间可能偏一小时。
- `BYSETPOS` / `BYWEEKNO` / `BYYEARDAY` 规则只显示首次，来源状态标注「部分重复规则降级」。
- 本次未合并 `claude/antigravity-selftest-determinism`。`--test` 中 `AntigravityQuotaSelfTest.TestPostTransport` 的本机 POST 传输用例本来就不确定：在**未改动的 2.0.1.07 正式 exe 上四次运行两次失败**，与本次改动无关。
- 备份时根目录 `DesktopCodexAssistant.exe` 的目录项已不存在（常驻进程 PID 22036 仍在从被删除的映像运行），备份目录因此只含 `DesktopCodexAssistant-arm64.exe`；两个正式目标在 2.0.1.07 时哈希相同，该副本可还原任一目标。原因未定位，已在备份目录 `NOTE.txt` 记录。
