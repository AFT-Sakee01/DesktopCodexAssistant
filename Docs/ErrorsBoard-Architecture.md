# ERRORS 故障看板

适用版本：2.0.1.06
本文负责 ERRORS 的三分区数据、采集边界、隐私、设置和窗口入口；刷新策略唯一 owner 为 `Docs/Component-Refresh-Rules.md`。

## 所有权与窗口

`WidgetForm.errorsCollector` 协调自检、进程监视、Application/System 事件读取。`OperationForm.ErrorsBoard.cs` 挂载快照、可见许可和手动请求；`ErrorsBoardForm` 只 clone 已发布状态。构造/绘制不得触发 I/O。第八角色 `EdgeDockTabRole.Errors` 使用 Danger 红色、独立透明度/缩放与防烧屏 salt 127/131，复用 IQ 的悬停、外部点击、自动收起、显示恢复和全屏门控。

`LeftDockLayout` 同时检查 `ErrorsBoardLeftDockEnabled` 和 `LeftDockHiddenIds`；默认顺序末尾为 Errors。全局布局是 13 tiles + 8 tabs + Operation，共 22 项，board 本身不入布局。ERRORS 详情行只读，不增加通知、闪烁、确认按钮或事件查看器启动操作。

各分区在记录超出可见行数时，于标题右侧显示独立上一页/下一页和页码。页大小由实测字体与卡片高度决定；刷新或缩放后将页码夹紧到有效范围，页码仅驻留内存。边界翻页点击不收起窗口。

底部“复制异常”一次复制当前缓存快照的全部分区与所有页，保留完整摘要、时间、级别、来源、错误码和重复次数，以及采集不完整说明。成功显示“已复制”，剪贴板占用时显示“复制失败”供再次点击；快照更新或翻页后恢复按钮标题。只在用户点击时写剪贴板，不读原始事件、不重新采集、不落盘、不记录复制内容，不新增定时器。

## 三分区

- 自检：`ErrorsSelfCheckCollector` 从 Radar 的发布投影读取缓存/源时间、Claude 凭据状态与实际失败计数；字幕桥只在上次已确认 running 的会话失败时累计断连，待命/未启动轮询不报警，成功恢复或确认停止清零；设备校准匹配复用 Operation 启动时既有 WMI 结果。GUARD 读取已有调用结果。日志写失败、设置保存失败及未处理异常入口只更新内存健康标记，不产生递归日志。读取到本程序的 Application 崩溃事件也回填 fatal 标记。无凭据和离线显示分区采集不完整，已有故障行仍可见。
- 程序：`ErrorsProcessWatchCollector` 按白名单与 working-set Top-8 选取最多 64 个进程。内存以按应用名哈希的过去一天样本中位数为基线，超过 max(倍数×中位数, 1 GiB) 连续三点报警；PID/启动时刻变化重置 streak 与 IO 差分。IO 为 `GetProcessIoCounters` 读写传输字节，包含进程级 I/O，不声称是物理磁盘独占流量。Application Error 1000、WER 1001、.NET Runtime 1026 由事件日志确认崩溃；同 provider/id/应用/异常码聚合计数。
- 系统：`ErrorsSystemEventCollector` 仅读 System/Application；支持 Kernel-Power、BugCheck、SCM、disk/Ntfs/storahci、WHEA、Display、Kernel-Processor-Power 和 DCOM 的规格事件。查询显式匹配 provider/id，保留规定的 Info 事件。事件参数只用于内存解析及哈希；展示固定摘要、应用/服务文件名、提供者和受限错误码，不调用 FormatDescription，不读取 Security。

权限错误、频道缺失、采样失败、设置禁用或记录上限均与“未检测到异常”区分。程序资源读取失败不阻止系统频道；频道失败不抹掉其他分区。

Models IQ 与 Reset/速蹬网站检测分别记录每轮读取结果。IQ 标记连接/HTTP 失败或 schema/模型字段解析失败；Reset 检查当轮（包括允许的 HTML 回退）是否取得重置与速蹬字段。元数据仅在当前 owner generation、当前模型的结果被接受时发布，且在合并历史缓存之前判定，因此一端成功、首次无缓存或旧缓存有效都不会掩盖另一端失败。禁用的数据源不产生故障；成功后清除对应故障。错误条目位于“本程序状态”，不把网站问题伪装成进程崩溃，不增加探测请求或写入网站正文。

## 快照与状态文件

`ErrorsBoardSnapshot`、`ErrorsBoardSectionState`、`ErrorsBoardEntry` 深拷贝；按未确认优先、等级降序、时间降序绘制。系统事件以 provider/id/规范化参数哈希分组，十分钟内重复计数；跨时间边界亦合并，超窗出现新组。保留发生时间以便增量扫描移除回看窗口外的重复次数。

`%LOCALAPPDATA%/DesktopCodexAssistant/errors-board-state.json` 是 schema 1 JSON 对象，16 MiB 读写上限；仅包含 `timestamp_utc`、两频道 record id、哈希指纹计数、哈希确认列表与内存基线（最多 64 名×2880 样本）。没有事件正文、路径、命令行、账号或字幕。临时文件同目录写完后 Replace/Move。重启恢复基线/确认元数据，并重新查询全窗口还原事件正文和计数；不得从保存的游标开始伪造“无异常”。确认列表为兼容数据字段，当前行只读。

## 设置

`WidgetSettings` schema 111 在既有配置上补默认值、归一化 Errors 排序 ID，保留用户的既有隐藏和排列设置。全部键覆盖 defaults/reset/clone/load/save/normalize/UI 和测试：

| 键 | 默认/范围 |
|---|---|
| ErrorsBoardLeftDockEnabled | true |
| ErrorsBoardLeftDockTabCenterY | AutoLeftDockTabCenterY |
| ErrorsBoardTransparencyOverridePercent | -1 跟随全局；0–90 |
| ErrorsBoardScaleOverridePercent | -1 跟随全局；40–200 |
| ErrorsBoardAutoHideSeconds | 30；0–600 |
| ErrorsScanIntervalSeconds | 60；30–3600 |
| ErrorsWindowHours | 24；1–168 |
| ErrorsSelfCheckEnabled / ErrorsProcessWatchEnabled / ErrorsSystemEventEnabled | true |
| ErrorsProcessWatchList | Codex,ChatGPT,Claude,SeelenUI,Code,DCA-Livetranslator,msedge,chrome,firefox；最多32个可执行文件基本名，拒绝路径/命令 |
| ErrorsMemoryBaselineMultiplier | 2；2–10 |
| ErrorsDiskBurstGib | 4；1–128 GiB |

## 验证入口

`--test-operation-panel` 包含离线采集/布局/去重/不可用/取消/内存阈值测试。`--test-settings-bindings` 覆盖13键 roundtrip 与110→111迁移。`--test-errorsboard-live` 仅读本机事件/进程、验证后台发布和临时元数据 roundtrip 后清理临时文件，不改生产状态。`--render-errorsboard --out <dir>` 输出正常、第二页、空态、不可用态与窄版固定样本，并检查按钮命中框。
