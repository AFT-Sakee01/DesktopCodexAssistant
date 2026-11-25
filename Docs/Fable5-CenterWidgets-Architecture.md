# 中央小组件架构

适用版本：2.0.1.22
一句话定位：屏幕中央的小组件板块及其唯一成员——中央时钟——的版式、对时、层级、显隐与成本边界的唯一事实源。

## 1. 板块定位

中央小组件是继右侧 13 个指标方块、左侧 9 个停靠位之后的第三种模块，三者互不从属：

| 性质 | 中央小组件 |
| --- | --- |
| 位置 | 主显示器（`MainDisplayDeviceName`，空则系统主屏）的整屏 `Bounds` 正中；不用 work area，任务栏或 Seelen 工具条占边不会让"屏幕中央"移位 |
| 布局 | 不占左右列的队列槽，不进入全局布局编辑器（23 项不变） |
| 输入 | 全程 `WS_EX_TRANSPARENT` + `WS_EX_NOACTIVATE`，不接受点击、不抢焦点、无悬停行为 |
| 数据 | 不拥有数据源，不发起任何 I/O；显示内容只来自系统时钟 |
| 生命周期 | `WidgetForm.ApplyCenterClockPresentation` 首次需要时创建，随宿主关闭释放；关闭状态下从不创建窗口 |

当前成员只有 `CenterClockWidgetForm`（`Core/CenterClockWidgetForm.cs` 负责生命周期、对时与层级，`Core/CenterClockWidgetForm.Layout.cs` 负责版式、绘制、自测与样张）。新增中央小组件时在本文登记，并沿用下面的层级与成本规则。

## 2. 版式

```
          14:27            时:分，大号细体，一眼读到的唯一内容
    ━━━━━━━━━━━──────────   与时间等宽的细线，随本分钟进度从左向右填充
    11月26日 星期四     38   左端下方是日期与星期，右端下方是秒
```

- 无底板、无边框。可读性靠一层贴合字形的柔和暗色投影（`StrokeGlow`：多道由宽到窄的圆角描边叠加）加一道偏移阴影；深色壁纸上不可见，亮色壁纸上不形成可辨认的色块。
- **等宽格**：每个数字居中画在"最宽数字"宽度的格子里，`TimeWidth = DigitCell × 4 + ColonCell`。时间块宽度恒定，11:11 变 12:00 时冒号和其余数字都不动。秒数同理使用 `SecondsCell`。
- 窗口尺寸只取决于设置与缩放，与所显示的时间无关（自测 `VerifyLayoutStability` 固定此性质）。
- 冒号按数字墨迹的垂直中心抬升（`ColonLiftY`），不沿用文本字体里偏低的小写冒号位置。
- 底行两种字体共用一条基线：日期用 `DesignTokens.UiFontFamily`，秒用 Segoe UI Semibold，各自按 `基线 − 自身 ascent` 定位。
- 时间字体按 `Segoe UI Semilight → Segoe UI Light → Segoe UI → UiFontFamily` 逐级回退。所有高度与间距由实测字体度量累加，不写死像素。
- 星期与日期文字固定为中文，不随系统显示语言变化。
- `CenterClockShowSeconds = false`：去掉细线与秒，日期居中。`CenterClockShowDate = false`：去掉日期。两者都关只剩时:分。

## 3. 对时（精确）

唯一 timer 是 `CenterClockWidgetForm.clockTimer`；间隔与触发条件的数值表见 `Docs/Component-Refresh-Rules.md` §3"中央时钟"。本文只说明原理：

- 不用固定 1000 ms 间隔。固定间隔相对墙上时钟持续漂移，最坏会让某一秒晚显示接近一整秒。
- 每次 tick 从 `DateTime.Now` 重新计算到下一个整秒（或整分）边界的剩余时间并重新装表（`ComputeDelayToNextBoundaryMs`）。迟到的 tick 只缩短下一次等待，误差不累积。
- 早到容差：`WM_TIMER` 可能比目标边界早几毫秒到达。`ResolveDisplayedTime` 把容差内的早到 tick 直接显示为即将到来的值，避免先画旧值再补一次近零间隔的 tick。
- `SystemEvents.TimeChanged`（改时间、换时区、对时服务校正）触发 `Resync`，并先 `TimeZoneInfo.ClearCachedData()`：.NET Framework 在进程生命周期内缓存本地时区，不清则换时区后时钟停在旧偏移上。
- 显示恢复、休眠唤醒走宿主的 `SetCenterClockDisplaySuspended(false)`，重新装表。

## 4. 成本

- 隐藏即零成本：关闭、全局隐藏、布局编辑、显示挂起时停表且不绘制。
- 秒关闭时每分钟只唤醒一次。
- **分钟层缓存**：一分钟内不变的内容（投影、时:分、日期、细线底轨）画进 `minuteLayer` 位图，键为 `布局键 | 分钟 | 变暗百分比`。秒 tick 只做一次同尺寸 `SourceCopy` 拷贝，再画两个秒数字和一段进度矩形。
- 秒的投影不随秒变化：在分钟层里按字形 `88` 画一次，覆盖任意两位数字。
- 防烧屏变暗在取色时完成（`ResolveDimPercent` → `Dim`），`PresentationLuminancePercent` 恒为 100，避免基类在空闲期每秒遍历整张位图；夜间时段仍走基类路径。
- 桌面层的遮挡由系统 Z 序完成，本进程不为它开启跨进程对象事件，也不轮询。

实测口径由 `--render-centerclock` 输出：单次绘制耗时（秒 tick / 分钟 tick）与真实 timer 的边界对齐偏差。

## 5. 层级与显隐

| 模式 | Z 序 | 何时不可见 |
| --- | --- | --- |
| 桌面层（默认，`CenterClockAlwaysOnTop = false`） | 非置顶，`HWND_BOTTOM`，紧贴桌面之上 | 被任何应用窗口自然遮住；全局隐藏热键；布局编辑 |
| 置顶（`CenterClockAlwaysOnTop = true`） | 与右侧方块相同的 Seelen/Codex 感知置顶插入位 | 同上两项，另加 `VisibilityMode` 的全屏/最大化/遮挡策略 |

- **显示桌面（Win+D）**：系统不最小化窗口，而是把桌面外壳窗口（`Progman`/`WorkerW`）抬到所有非置顶窗口之上，会盖住桌面层时钟。`NotifyForegroundChanged` 在前台窗口是桌面外壳、且它位于时钟之上（`NativeMethods.IsRaisedDesktopShellWindowAbove`）时把时钟临时抬入置顶带；前台换成其他窗口即放回 `HWND_BOTTOM`。普通地点一下桌面不会触发抬升。
- 驱动来源只有宿主已在接收的前台事件，以及既有 Win+D 恢复定时器的一次补判；不新增钩子。
- "隐藏两侧表面"开关不作用于中央小组件。
- `VisibilityMode = AlwaysVisible` 时跟踪器只收前台事件，置顶时钟与方块一样始终可见。

## 6. 防烧屏

- 位置：`BurnInProtection.ApplyRuntimeOffset` + `CenterClockSalt = 149`，与其他常驻表面同一套 7 分钟像素微迁移；到新时隙时由 tick 顺带重定位。
- 亮度：共享防烧屏级别非 Normal 时按 `BurnInProtection.LevelOneLuminancePercent = 45` 变暗，宿主在级别变化时调用 `NotifyBurnInLevelChanged` 立即重绘。时钟不随鼠标悬停单独恢复。

## 7. 设置键

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `CenterClockEnabled` | `true` | 总开关 |
| `CenterClockShowSeconds` | `true` | 秒与分钟进度线；关闭后每分钟唤醒一次 |
| `CenterClockShowDate` | `true` | 日期与星期 |
| `CenterClockAlwaysOnTop` | `false` | 桌面层 / 置顶 |
| `CenterClockScalePercent` | `100` | 50–200，只缩放时钟，以屏幕中心为锚 |

设置窗口"中央小组件"页承载以上五项。设置版本 113 引入，升级时按默认值启用。应用整体透明度（`ApplicationTransparencyPercent`）与分辨率兼容缩放不作用于时钟。

## 8. 验证入口

- `--test`：`CenterClockWidgetForm.RunSelfTest`（边界对齐、等宽格版式、分钟层缓存、显隐门控、桌面层/置顶层、居中几何）。
- `--test-settings-bindings`：五个键的默认值、往返、边界与 v112→v113 迁移，以及设置页绑定。
- `--render-centerclock [--out <目录>]`：深/中/亮底样张、变暗、各开关组合、2880×1800 桌面预览，并打印绘制耗时与真实 timer 对齐偏差。
