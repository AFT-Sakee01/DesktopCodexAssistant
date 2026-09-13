# ERRORS 执行交付

- 交付版本：`2.0.1.02`；设置 schema：111；生成模型：Codex。
- 时间：2026-09-14T02:55:17.268897+09:00 / 2026-09-13T17:55:17.268897+00:00。
- Goal：执行既有 ERRORS 规格，接入第八个左缘 Dock、三类故障采集、完整设置并正式部署。
- SPEC：`Docs/Technical/Fable5-ErrorsBoard-SPEC-v2.0.0.98-20260914-021542.md`。
- SPEC SHA-256：`aa669dfb514da401c82d59c27673d50ed9c94d1305482e4ac4979284ff0008df`；原规格正文保持不变。
- 实现提交：`1252ac7`；基线包含 `dac2331` 的已发布额度环配色。

## 需求映射与范围

| 规格 | 实现与证据 |
|---|---|
| §2 窗口设计 | 保留四个阶段一原型文件，补齐 dock 生命周期；输出正常/空态/不可用态/窄版四张 PNG，目视没有重叠、越界。修正不可用页眉，已知故障不会因采集不完整而隐藏。 |
| §3 克隆快照、排序 | `ErrorsBoardSnapshot` 深拷贝，未确认优先、等级/时间降序；签名不变不重绘。表单构造/绘制不扫描。 |
| §4.1 自检 | Radar 发布投影、Claude 认证和失败计数、缓存/源时间、桥断开计数、既有 WMI 设备结果、GUARD 调用结果、fatal 和 IO 内存标记；无新增自检请求。读取器 STALL 使用已有 Claude 成功时间与实际期望间隔，Radar/IQ 和桥分别走 STALE/PIPE 检测。 |
| §4.2 程序 | Application 1000/1001/1026；白名单+working-set Top-8、最多64进程；连续三点内存越限、鲁棒中位数、PID重用/IO复位边界。 |
| §4.3 系统 | 限窗 provider/ID 查询、RecordId 增量、清空日志后游标回退重建、恢复/重新展开全扫；权限不足、频道错误、记录上限明确区别空态。 |
| §4.4 排重与状态 | 十分钟内系统事件滚动排重、程序崩溃按来源/应用/码聚合、过窗次数剔除；原子保存哈希/计数/游标/确认列表/基线，正文只在内存。重启重建事件正文并重算计数。 |
| §5 Dock/布局 | Errors 角色、红色、127/131 salt、浮层互斥、持久隐藏、全屏、挂起恢复、自动隐藏和布局编辑；当前22个布局项。 |
| §6 设置 | 13键 defaults/reset/clone/load/save/normalize/UI，110→111迁移；实测 roundtrip、路径拒绝和边界钳位通过。 |
| §7 调度 | Widget 既有tick，self5s/process30s/events默认60s；worker单飞、失败退避、5s手动冷却与generation拒绝迟到发布；隐藏不排队采集。 |
| §8 验收 | 七项测试、四态渲染、只读真实事件/进程、Docs Gate、正式tracked-source ARM64构建、备份替换与独立重启均完成。 |

## 架构、接口与复用

`WidgetForm → ErrorsBoardCollector → 三采集器 → 克隆快照 → OperationForm.ErrorsBoard → ErrorsBoardForm`。
Errors board 的可见事件只交付许可，手动按钮只交付待扫描标记；UI不等待worker，worker不调用UI。隐藏、设置切换、挂起和退出使用generation撤销旧发布。

复用 `internal_api.left_dock.edge_tab`、`internal_api.logger`、`internal_api.claude_code_usage_scheduler`、IQ窗口生命周期、字体/LayeredBitmapSurface、既有PDH tick与EventLogReader路径。新接口由 `internal_api.errors_board.snapshot`、`internal_api.errors_board.health`、`external_api.errors_board.windows_events`、`external_api.errors_board.process_io`、两个CLI和 `file_format.errors_board.state` 登记；功能为 `errors_board.fault_monitor`。

当前事实 owner：`Docs/ErrorsBoard-Architecture.md`；刷新语义 owner：`Docs/Component-Refresh-Rules.md`。其他窗口架构与README只登记拓扑和链接。

## 数据、日志和兼容边界

状态文件位于 `%LOCALAPPDATA%/DesktopCodexAssistant/errors-board-state.json`，schema1、16MiB上限，同目录临时文件写完原子替换。持久字段不含事件正文、账号、完整路径、命令行或字幕。EventLogQuery 仅允许Application/System；XML禁用DTD与外部解析，消息仅固定摘要与文件名/提供者。后台失败仅记错误类型，无异常正文复制和递归日志。

内存基线按应用名哈希存储；最多64项，每项2880个一天内采样。确认列表仅保留合法哈希，行保持只读。新读取器不依赖其他账号/网络探测，也不改变DCA-Livetranslator所有权。

## 验证证据

- ARM64测试构建：`Build-Arm64.ps1 -OutputPath _build/DesktopCodexAssistant-2.0.1.02.exe`。
- `--test`、`--test-operation-panel`、`--test-layout`、`--test-settings-bindings`、`--test-logger`、`--test-display-recovery`、`--test-errorsboard-live` 全部退出0。设置绑定覆盖输出 bound=160/exempt=87。
- 真实查询一轮Application153条/79行、System42条/34行；随后两频道增量0条，行数不变；后台发布、元数据roundtrip、隐藏门控、重启基线恢复通过。错误权限通过注入UnauthorizedAccessException验证，未更改系统ACL；离线/无认证通过固定缓存状态验证，未断开用户网络。
- 四张固定PNG：`_build/errors-render/errors-board.png`、`errors-board-clear.png`、`errors-board-unavailable.png`、`errors-board-compact.png`，前三张1296×800、窄版720×800；目视通过。
- `python Docs/validate_docs.py` PASS（219条既有警告）；`git diff --check` 无空白错误。源码提交前Gate通过。
- 正式构建：从本地提交1252ac7运行 `Build-Arm64.ps1 -RequireTrackedSources -OutputPath Release/DesktopCodexAssistant-arm64.exe`，正式产物操作面板自检退出0。
- 旧exe备份：`E:\Codexproject\desktopdata\DesktopCodexAssistant\_build\formal-backups\errors-2.0.1.02-20260914-025125`。正式程序和Release/镜像SHA-256均为 `71D4C46080BC64104F16F57C04BADEAF768D0D3184DA385392BBF755E8897A6B`，FileVersion `2.0.1.02`。
- 通过 `Start-DesktopAssistant.ps1` 由WmiPrvSE独立启动PID `38464`；Responding=True，只有一个常驻实例。
- 15秒常驻进程样本：部署前机器CPU占比0.127%，隐藏ERRORS部署后0.075%；短样本未见上升，不能据此推断长期精确差值。`--diagnose-idle-cpu --diagnose-minutes 5` 前后退出0，系统CPU12%→10%，均未发现明确单一元凶。隐藏状态没有创建生产errors状态文件。
- 有一次Roslyn异常退出，重新构建成功；既有Antigravity本地bounded POST测试一次瞬时失败，未改其实现/测试，完整复跑通过。

## 规格偏离与限制

1. 规格基线为11方块/20布局项；并发已发布Antigravity增加两方块，交付保留13方块/8标签/Operation=22项，版本顺延2.0.1.02，schema111。
2. 当前Logger实际为旧日志文件，并不存在规格假定的 `logs/error.jsonl` 指纹接口。本期复用未处理异常/日志写入生产者的内存健康标记与Application崩溃事件，未把故障看板扩展成全局日志格式迁移。
3. 规格既列Info事件又要求Level<=3；查询以明确provider/id筛选并保留这些Info事件，避免静默遗漏DCOM/处理器/WHEA提示。
4. 进程IO按照规格使用GetProcessIoCounters，显示为进程读写量，包含系统定义的各类I/O；不把它误称为物理磁盘独占流量。Top-N需要低频工作集枚举，重型句柄采样只限选中集合。
5. 单频道1024条上限、被保护/退出进程、缺失事件字段都可能限制覆盖；超限显示采集不完整，不声称全历史无异常。空闲CPU仅是短时现场对比。
6. 本期按规格默认决策使用固定第八标签、可编辑白名单+Top-8、只读行、元数据落盘，无闪烁/通知或详情扩展。
