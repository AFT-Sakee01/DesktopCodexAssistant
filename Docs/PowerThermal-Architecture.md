# 功耗与温度数据所有者架构

适用版本：2.0.1.37

本文说明 `PowerThermalForm` 作为永久 headless 数据所有者时的数据来源、采样、通知、缓存和快照边界。

## 1. 当前定位

`PowerThermalForm` 不再是可见功耗温度窗口。`WidgetForm.OnShown` 构造它后调用 `StartHeadlessDataOwner()`，右侧 `PWR` 方块通过 `BuildStripSnapshot()` 读取当前电池与充放电功率缓存；悬停详情只把 System Day 保存在 owner memory 中的近 24 小时投影用于曲线、峰值和趋势续航，不用历史样本替换当前值。

相关源码：

| 文件 | 职责 |
| --- | --- |
| `Core/PowerThermalForm.cs` | headless 生命周期、电源通知、单飞采样、缓存和温度状态 |
| `Core/PowerThermalForm.Snapshot.cs` | `PowerStripSnapshot` 只读投影与 `ThermalSummary` 数据汇总 |
| `Core/WidgetForm.TileColumn.cs` | 把当前功耗快照与近 24 小时 System Day 投影装入共享 `MetricTileFeed` |
| `Core/WidgetForm.SystemDay.cs` | 把同一缓存快照交给系统日记历史，并提供 5 秒缓存的 PWR 近 24 小时投影 |
| `Core/MetricTileModel.cs` / `Core/MetricTileForm.cs` | 把电池映射为单环；功率数字绘制在几何圆心，小号 `W` 独立放在数字下方的环内留白区 |
| `Core/MetricTileExpandForm.cs` | 绘制电量、功耗趋势与续航预测；不显示温度 |
| `Settings/WidgetSettings.cs` | 性能模式、测试模式和功耗数据设置 |
| `Interop/NativeMethods.cs` | Windows 电源通知与 Effective Power Mode 接口 |

## 2. Headless 生命周期

```mermaid
flowchart LR
    A["WidgetForm hidden host"] --> B["new PowerThermalForm"]
    B --> C["StartHeadlessDataOwner"]
    C --> D["创建隐藏 HWND / 注册电源通知"]
    C --> E["启动采样 scheduler"]
    E --> F["更新功耗与温度缓存"]
    F --> G["BuildStripSnapshot"]
    G --> H["MetricTileFeed 当前状态"]
    F --> L["System Day owner-memory history"]
    L --> M["5 秒缓存的近 24h 投影"]
    M --> H
    H --> I["右侧 PWR tile / 续航 expand"]
    A --> J["StopHeadlessDataOwner"]
    J --> K["停止 timer / 注销通知 / 释放资源"]
```

生命周期约束：

- `StartHeadlessDataOwner()` 在 UI 线程显式创建隐藏 HWND，使电源广播、显示状态和 `BeginInvoke` 仍可工作。
- 运行时不调用 `Show()`；`SetVisibleCore` 还会防止旧调用把 owner 重新显示。
- headless 模式不分配 layered bitmap，不定位、不执行 hover、burn-in、透明度或 Z-order 工作。
- 旧 `ThreePane`、paint、hover、定位和 renderer cache 已物理删除；类只保留抽象基类要求的空绘制覆盖，不能恢复可见能力。
- `StopHeadlessDataOwner()` 是幂等的最终清理入口；`Dispose` 与关闭路径复用同一资源释放逻辑。
- 全屏标志不控制采样。显示器关闭、会话锁定和系统挂起会暂停采样，恢复后立即使缓存过期并重新采样。

## 3. 数据语义

### 3.1 功耗与电池

瓦数来自 `root\WMI:BatteryStatus`：

- `ChargeRate` 表示充电功率。
- `DischargeRate` 表示放电功率。
- 毫瓦转换为瓦。
- 当两个速率字段可读且当前既未充电也未放电时，`0 W` 是已知的电池空闲状态，不是 unknown。

该值是电池端净充放电功率，不是插座功率，也不是 CPU、GPU 或接通外接电源时的整机总功耗。固件未公开 `BatteryStatus` 或返回 unknown sentinel 时，快照把瓦数标记为 unknown。

基础电池信息优先从 `SystemInformation.PowerStatus` 读取，包括电池百分比、AC 状态和是否存在系统电池。没有系统电池时跳过 BatteryStatus WMI 查询。

电池保养暂停没有厂商无关的 Windows 标准字段；sampler 不宣称读取厂商状态。`WidgetForm.ApplyBatteryCareRecord` 在交给 PWR 和 System Day 的克隆快照上叠加 `GuardRuntime` 的本地暂停记录及 `BatteryCarePauseUntilUtc`。默认按本设备 80% 保护上限，记录有效期间按 100%；手动暂停的记账规则见 `Docs/GuardBoard-Architecture.md`。

接通外接电源后，`BatteryDrainMonitor` 以已知电量作为基准，从首次观察到下降开始用单调时钟计时。已有样本确认下降状态超过 30 秒（`MinimumDeclineTicks`），且累计下降至少 2 个百分点（`MinimumDropPercentagePoints`）时，`PowerStripSnapshot.BatteryDrainAlertActive` 生效。判定取外接电源状态和实测电量，充电标志与瓦数不参与。电量回升、断开或切换电源、读数未知、采样中断超过 15 秒（`MaximumSampleGapTicks`）或显示/会话暂停会清除本次观察。相同的电量读数维持当前下降状态。状态仅在内存中使用。

告警期间，PWR 方块交替显示常态和红色告警样式，红点随之闪烁。悬停展开显示「掉电 / 已插电」及「已接通电源 · 电量持续下降」。闪烁由既有可见 tile 的交互 tick 驱动，见 `Docs/Component-Refresh-Rules.md` §3。

### 3.2 系统电源模式与节能

基础电源模式按以下顺序读取：

1. 注册表 AC/DC Overlay GUID。
2. `root\cimv2\power:Win32_PowerPlan`。
3. `powercfg.exe /getactivescheme`。

结果归一化为性能、平衡或省电。全局节能状态优先读取 `Windows.System.Power.PowerManager.EnergySaverStatus`，并用 `GetSystemPowerStatus().SystemStatusFlag` 兼容兜底。

`PowerThermalManualEnergySaverThresholdPercent` 只根据最近一次电池快照决定 `EnergySaverActive` 的展示兜底，不修改 Windows 电源模式，也不让全局性能档位强制进入省电。

PWR 展开详情与其余方块共用同一套栅格：左上是 `PWR` 标签、电量主数值与实时电池功率副行；右上 `DrawCaption` 只放限定语，内容就是 `PowerForecastPresentation.Source`——每个分支自带的那句，不再是充电/放电两选一的写死文案。写死版本说不出当前处在哪一种“无时长”状态，「刚开始充电还测不出斜率」会渲染成一句声称有估算依据的限定语；`Source` 此前被算出来却从未绘制。`MetricTileExpandForm.RunSelfTest` 断言每个分支都提供非空 `Source`，渲染样张另有 tileexpand-power-measuring.png 与 tileexpand-power-idle-ac.png 两张参考图覆盖这两种状态。右侧 `DrawConclusion` 只放一个结论，用紧凑时长和目标词显示耗尽、充到 80%/100%、外接供电或估算状态。三种“给不出时长”的状态必须彼此可分，`ResolvePowerForecast` 因此给出不同文案：已达上限为“已到 / 80% / 80% 电池保护上限”；刚插上电、当前充电区间内电量还没涨满 1%（`BuildBatteryEta` 求斜率的前提）为“充电 / 到80% / 刚开始充电 · 等电量涨 1%”；插电但未在充电为“外接 / 未充电 / 接通电源 · 电池未在充电”。`MetricTileExpandForm.RunSelfTest` 断言三者的说明文字互不相同，且外接态不含“耗尽/续航”字样。小方块中心的瓦数是电池侧速率、不带符号，充放电打印出的数字完全一样，因此改用颜色区分：充电时 `MetricTileData.CenterAccent` 取 `DesignTokens.Colors.Warning`（黄），放电时留空走中性白；alert 仍优先于两者，`HasVisibleChange` 把 `CenterAccent` 计入重绘比较，充放电切换才会立即重画。曲线带占满全宽，近 24 小时峰值不再画成浮在曲线上的文字：自适应量程的峰值必然落在曲线顶行，而顶行正是左上标题块与右侧结论所在，浮动徽标在多数峰值位置会压住 `PWR`/主数值或被推离峰值点。峰值读数改为脚注条里的「24h 峰值 xx.x W」段（色块即功耗曲线图例，按实测宽度放不下时整段丢弃），曲线上只在峰值样本处画一个空心圈（`powerPeakAnchor` 与 `DrawSpark` 共用同一投影，在标题/结论遮罩之前绘制，落在文字下方时随曲线一起变淡）；底部 `DrawFooterBand` 是脚注条，最下是 9 px 电量条带十等分刻度。展开面板所有文字块（标题、限定语、结论、脚注、曲线标注）的防重叠由 `MetricTileExpandForm.RunTextCollisionSelfTest`（`--test`）守护：它在紧凑与大尺寸下渲染全部十三个面板的样例值与加宽值，以及 PWR 八种状态 × 11 个峰值位置，任意两个不同文字块的字形包围盒相交或文字越出面板即失败。`DrawPowerModeIndicator` 用叶片、仪表和闪电分别表示省电、平衡与性能档位，选中项着色并加下划线；系统省电模式是脚注条里的独立色块指示段。两者都是扁平只读投影，不画轨道、选中块或胶囊开关。电池保护 chip 移除后这一带里已无任何可点控件，整条脚注都是只读的。若快照只有节能状态而不知道基础电源模式，档位指示器不选择任何档位，不能把节能兜底冒充为已知基础档位。

PWR 展开面板不含任何可点控件。原先脚注条右端那枚“80%保护 / 点击暂停 24h”可点 chip 已移除：暂停和恢复入口位于 GUARD 看板和操作盘，而当前生效的上限已由右侧结论直接说出（“到80%”/“到100%”/“已到 80%”），脚注里再放一份只读副本属于重复。`WidgetForm.TileColumn` 因此不再向面板注入 `BatteryCareRequest`，面板也不再声明自己的 `OnMouseUp`——`MetricTileExpandForm.RunSelfTest` 用反射断言这一点，防止以后又在这块只读面板上加回可点控件。充电目标仍按 `BatteryCarePauseActive` 选择：默认 80%，仅在记录显示保护已暂停时才用 100%；历史 ETA 的目标若与当前目标不一致或是放电 ETA，暂显示“充电”而不复用错误时长。

### 3.3 温度

温度来自：

```text
root\cimv2
Win32_PerfFormattedData_Counters_ThermalZoneInformation
```

优先使用 `HighPrecisionTemperature`，否则使用 `Temperature`，再从开尔文转换为摄氏度。这是 ACPI Thermal Zone，不保证等于 CPU 核心温度。传感器名会缩短为最后一段，例如 `\_SB.TZ37` 投影为 `TZ37`。

## 4. 调度、事件与单飞

功耗和温度各有 deadline，但共用一个后台采样 worker：

- timer 只判断哪些数据到期，不在 UI 线程做 WMI、注册表或 `powercfg` 读取。
- `samplingWorkerRunning` 保证任意时刻最多一个 worker。
- worker 运行时到达的强制请求合并到 `pendingPowerSample` / `pendingThermalSample`，当前任务提交后最多补一轮。
- 后台只构造 `SamplingResult`；缓存替换和状态机更新通过 `BeginInvoke` 回到 UI 线程。
- owner 已停止、generation 失效或句柄销毁后，迟到结果直接丢弃。

注册通知：

| 通知 | 行为 |
| --- | --- |
| `GUID_CONSOLE_DISPLAY_STATE` | 显示器关闭时暂停，恢复时请求完整采样 |
| `GUID_ACDC_POWER_SOURCE` | 电源来源变化后立即刷新功耗 |
| `GUID_BATTERY_PERCENTAGE_REMAINING` | 电量变化后立即刷新功耗 |
| `GUID_POWERSCHEME_PERSONALITY` | 电源计划变化后立即刷新功耗 |
| `GUID_POWER_SAVING_STATUS` | 节能状态变化后立即刷新功耗 |
| Effective Power Mode callback | 电源模式滑块变化后立即刷新功耗 |
| `SystemEvents.SessionSwitch` | 锁屏暂停、解锁恢复 |
| `PBT_APMRESUME*` | 清除挂起状态并请求完整采样 |

性能/均衡/省电的具体间隔和热状态加速表只在 `Docs/Component-Refresh-Rules.md` §5 维护。

## 5. 温度状态

普通告警使用迟滞：达到 70°C 进入告警，低于 67°C 退出。严重告警要求达到 95°C 并持续 3 秒，低于 92°C 清除；100°C 测试模式跳过等待，便于自动验证。

这些状态投影到 `PowerStripSnapshot.AlertCount`、`MaxCelsius`、`AvgCelsius`、`HotZones` 与完整 `ThermalZones`，继续供 System Day 历史、热区关联和诊断使用。`PWR` 方块与展开详情不再显示温度或温度告警；状态变化不会创建额外显示表面。

## 6. Cache-only 快照

`PowerThermalForm.BuildStripSnapshot()` 只读取 owner 缓存并返回新的 `PowerStripSnapshot`：

- 功耗：known/charging/plugged-in/watts/battery/runtime，以及插电掉电告警状态。
- 状态：energy saver、电池保养暂停、电源模式文本。
- 温度：zone 数、告警数、最高/平均温度、告警热点列表，以及带固件原始名称的完整 `ThermalZones` 克隆。

该方法不得触发采样、WMI、进程启动、磁盘或网络 I/O。`WidgetForm.BuildMetricTileFeed()` 每个控制 tick 至多取一次当前快照；`WidgetForm.BuildMetricTilePowerProjection()` 最多每 5 秒从 `SystemDayHistoryStore` 的 owner memory 重建一次近 24 小时投影。两者进入同一个 feed 后供 `PWR` 方块与展开详情消费；当前电量、状态、电池功率和电源模式只取实时 `PowerStripSnapshot`，历史投影只供曲线、峰值与趋势 ETA。消费者不能修改 sampler-owned state，也不能在 paint 中读取历史文件。系统日记为何保留完整热区及其持久化边界见 `Docs/SystemDayBoard-Architecture.md`。

## 7. 设置边界

`PowerThermalIntegratedEnabled` 只为旧 `settings.ini` 兼容保留，在设置 UI 中隐藏；无论其值为何，都不控制 owner 生命周期、采样或可见性。

数据仍会消费性能模式、温度测试模式、手动节能阈值和设备专用阈值。旧独立展示的尺寸、位置、透明度、延展方向和自动大小设置不得重新创建功耗温度表面；`PWR` 的位置和大小由右侧 tile 布局统一管理。

## 8. 故障与降级

- WMI、注册表和 `powercfg` 错误彼此隔离，不终止 UI 线程。
- 电池功率字段缺失或为 unknown sentinel 时 `WattsKnown=false`；可读的空闲 `0 W` 保持 known；温度不可读时返回空温度集合。
- Effective Power Mode 通知不可用时继续使用电源广播和 deadline 采样。
- `powercfg` 有有界超时，并始终运行在后台任务中。
- 停止 owner 后不得继续写缓存或递归记录错误。

## 9. 验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build-Arm64.ps1 -OutputPath .\_build\DesktopCodexAssistant-arm64-test.exe -Platform arm64
.\_build\DesktopCodexAssistant-arm64-test.exe --test
.\_build\DesktopCodexAssistant-arm64-test.exe --test-layout
.\_build\DesktopCodexAssistant-arm64-test.exe --test-radar-display-lifecycle
.\_build\DesktopCodexAssistant-arm64-test.exe --render-tilecolumn --out .\_build\tilecolumn
```

验收重点是：owner 始终隐藏、Start/Stop 生命周期完整、全屏不停止采样、显示/会话/挂起门控正确、快照构建无 I/O、`PWR` 方块保持单电量环，实时电池功率数字位于环的几何中心，小号 `W` 位于数字下方的环内留白且不碰环；展开详情在 522×120 内能辨认电量主数值、档位与省电指示器、脚注条中的 24h 峰值段与曲线上的峰值圈、续航结论和带刻度底条，文字不与曲线或彼此重叠，且不显示温度；兼容设置不能恢复独立表面。
