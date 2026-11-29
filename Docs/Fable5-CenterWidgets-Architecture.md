# 中央小组件架构

适用版本：2.0.1.26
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

当前成员只有 `CenterClockWidgetForm`（`Core/CenterClockWidgetForm.cs` 负责生命周期、对时与层级，`Core/CenterClockWidgetForm.Layout.cs` 负责经典版式、分钟层缓存、自测与样张，`Core/CenterClockWidgetForm.Styles.cs` 负责六种大样式）。新增中央小组件时在本文登记，并沿用下面的层级与成本规则。

## 2. 样式

`CenterClockStyle` 选择版式，默认 `Tape`。尺寸为缩放 100% 时的逻辑像素（1440×900 桌面）。

| 值 | 名称 | 构成 | 约占 | 每秒变化的部分 |
| --- | --- | --- | --- | --- |
| `Tape` | 刻度带 | 时:分在上，下方一条分钟刻度尺从右向左流过，指针固定在正中；整点标 `HH:00`，每 10 分钟标分钟数，两端 20% 渐隐 | 1228×330 | 整条刻度带逐刻度重画并平移，加秒数 |
| `Horizon` | 地平线 | 时:分落在一条宽 960 的细线上，线下每 5 秒一个刻度；左端日期，右端秒 | 1028×319 | 线上的进度段，加秒数 |
| `Duo` | 轻重 | 小时 Segoe UI Black、分钟 Segoe UI Light，同字号无冒号；秒挂在右上角，下方细线与字距拉开的日期 | 804×339 | 细线进度段，加秒数 |
| `Orbit` | 天文环 | 60 格刻度环，外圈细弧为今天已过去的比例，环内时:分、日期、秒 | 628×628 | 秒弧、弧头光点，加秒数 |
| `Oriental` | 东方 | Yu Mincho Light 的时、分上下叠放，左侧竖排中文日期，右侧竖线与朱红印章 | 522×481 | 竖线进度段，加印章内秒数 |
| `Hollow` | 镂空 | 巨大的空心描边数字，内部水位随本分钟上涨；下方一行日期与 `HH:mm:ss` | 1037×439 | 水位（从预制位图拷贝水面以下的行），加秒数 |
| `Classic` | 经典 | 最初的紧凑版，见下节 | 339×190 | 进度线，加秒数 |

每种样式都是一个 `StyleRenderer`，必须遵守同一份约定——窗体的成本与防烧屏保证建立在它之上：

- `Measure`：窗口尺寸只取决于设置与缩放，与所显示的时间无关。
- `DrawMinute`：一分钟内不变的内容，每分钟只调用一次，画进窗体缓存的分钟层。
- `DrawSeconds`：只画一秒会改变的部分，叠在分钟层的拷贝之上。
- 取色：所有发光颜色都经 `Tone()`，由它施加共享的防烧屏变暗；只有黑色（投影、阴影）例外。
- 数字一律放进等宽格（`AddCells`），冒号按数字墨迹中心抬升。

两条实现约束：

- 镂空样式必须用静态字体（Segoe UI Bold）。Bahnschrift 这类可变字体的字形由互相重叠的轮廓拼成，填充时看不出，描边时每处重叠都会在数字内部显出一条线，水位也会在重叠处被画两遍。
- 刻度带逐刻度绘制而不是平移一张位图：两端的渐隐固定在窗口上，刻度却在移动，每个刻度要按它当前的位置取透明度。

**适配屏幕**：`ApplyGeometry` 每次都从设置重算缩放，若窗口超过所在屏幕宽或高的 94%（`MaximumScreenShare`），按比例缩小图层缩放直到放得下。刻度带在 200% 下本应宽 2456，会被缩到屏宽以内。

## 2.1 经典版式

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
- 镂空样式的水位不做裁剪填充：每分钟把数字整体填成水色存成一张位图，秒 tick 只拷贝水面以下的那些行。
- 防烧屏变暗在取色时完成（`ResolveDimPercent` → `Dim`），`PresentationLuminancePercent` 恒为 100，避免基类在空闲期每秒遍历整张位图；夜间时段仍走基类路径。
- 桌面层的遮挡由系统 Z 序完成，本进程不为它开启跨进程对象事件，也不轮询。

实测口径由 `--render-centerclock` 输出：每种样式的单次绘制耗时（秒 tick / 分钟 tick）与真实 timer 的边界对齐偏差。2.0.1.23 在本机 200% 缩放下的绘制耗时（不含向桌面提交位图）：

| 样式 | 位图 | 秒 tick | 分钟 tick |
| --- | --- | ---: | ---: |
| 刻度带 | 2456×660 | 0.92 ms | 10.0 ms |
| 地平线 | 2056×638 | 0.52 ms | 11.1 ms |
| 轻重 | 1607×677 | 0.49 ms | 12.4 ms |
| 天文环 | 1256×1256 | 0.88 ms | 9.8 ms |
| 东方 | 1044×961 | 0.41 ms | 13.2 ms |
| 镂空 | 2074×878 | 1.30 ms | 20.7 ms |
| 经典 | 677×379 | 0.12 ms | 7.0 ms |

## 5. 层级与显隐

| 模式 | Z 序 | 何时不可见 |
| --- | --- | --- |
| 桌面层（默认，`CenterClockAlwaysOnTop = false`） | 非置顶，`HWND_BOTTOM`，紧贴桌面之上 | 被任何应用窗口自然遮住；全局隐藏热键；布局编辑 |
| 置顶（`CenterClockAlwaysOnTop = true`） | 与右侧方块相同的 Seelen/Codex 感知置顶插入位 | 同上两项，另加 `VisibilityMode` 的全屏/最大化/遮挡策略 |

- **显示桌面（Win+D）**：系统不最小化窗口，而是把桌面外壳窗口（`Progman`/`WorkerW`）抬到所有非置顶窗口之上，会盖住桌面层时钟。`NotifyForegroundChanged` 把判定交给纯函数 `ShouldRaiseForShownDesktop`，三条同时成立才把时钟临时抬入置顶带：前台窗口是桌面外壳（`NativeMethods.IsDesktopShellWindow`）；外壳位于时钟之上（`NativeMethods.IsRaisedDesktopShellWindowAbove`）或时钟已处于抬升态；外壳之上没有任何与时钟矩形相交的可见应用窗口（`NativeMethods.HasApplicationWindowAboveShell`，跳过最小化、DWM 隐藏、置顶和本进程窗口）。第三条不可省：时钟沉到 `HWND_BOTTOM` 后本来就在外壳之下，只凭前两条，普通地点一下桌面就会把时钟抬到仍开着的非最大化窗口之上。每次前台事件都重新求值；前台换成其他窗口即放回 `HWND_BOTTOM`。层级切换各写一条 Info 日志。
- 驱动来源只有宿主已在接收的前台事件，以及既有 Win+D 恢复定时器的一次补判；不新增钩子。
- "隐藏两侧表面"开关不作用于中央小组件。
- `VisibilityMode = AlwaysVisible` 时跟踪器只收前台事件，置顶时钟与方块一样始终可见。

## 6. 防烧屏

- 位置：`BurnInProtection.ApplyRuntimeOffset` + `CenterClockSalt = 149`，与其他常驻表面同一套 7 分钟像素微迁移；到新时隙时由 tick 顺带重定位。
- 亮度：共享防烧屏级别非 Normal 时按 `BurnInProtection.LevelOneLuminancePercent = 45` 变暗，宿主在级别变化时调用 `NotifyBurnInLevelChanged` 立即重绘。时钟不随鼠标悬停单独恢复。
- 七种样式无一例外：位移由窗体施加在整个窗口上，样式无法绕开；变暗由 `Tone()` / `Dim()` 在取色时施加，东方样式的朱红印章、镂空样式的描边与水位同样变暗。自测 `VerifyEveryStyle` 对每种样式断言变暗后最亮像素低于正常时的 60%。

## 7. 设置键

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `CenterClockEnabled` | `true` | 总开关 |
| `CenterClockStyle` | `Tape` | 样式，见 §2；未知值回退 `Tape` |
| `CenterClockShowSeconds` | `true` | 秒与分钟进度线；关闭后每分钟唤醒一次 |
| `CenterClockShowDate` | `true` | 日期与星期 |
| `CenterClockAlwaysOnTop` | `false` | 桌面层 / 置顶 |
| `CenterClockScalePercent` | `100` | 50–200，只缩放时钟，以屏幕中心为锚 |

设置窗口"中央小组件"页承载以上六项。前五项由设置版本 113 引入，升级时按默认值启用；`CenterClockStyle` 由版本 114 引入，升级时设为 `Tape`。应用整体透明度（`ApplicationTransparencyPercent`）与分辨率兼容缩放不作用于时钟。

## 8. 验证入口

- `--test`：`CenterClockWidgetForm.RunSelfTest`（边界对齐、等宽格版式、分钟层缓存、七种样式逐一校验、显隐门控、桌面层/置顶层、居中几何）。
- `--test-settings-bindings`：六个键的默认值、往返、边界与 v112→v113→v114 迁移，以及设置页绑定。
- `--render-centerclock [--out <目录>]`：每种样式的深/中/亮底样张、变暗、仅时间、2880×1800 桌面预览，并打印各样式绘制耗时与真实 timer 对齐偏差。
