# CodexRadar 对接核对与交付证据

版本：2.0.1.20；作者：Codex；检查日期：2026-11-11（Asia/Tokyo）。
范围：Codex IQ、Reset / Speed、缓存、模型目录、状态投影；保留既有布局，不修改个人额度读取与并发代理的布局工作。当前实现规则见 [Radar 架构 owner](../../CodexRadar-Architecture.md)，本文仅存本次证据。

## 官网与历史结论复核

| 公开来源 | 本次证据 | 处置 |
|---|---|---|
| [官网首页](https://codexradar.com/) | 主 IQ 图已是四项、46 档、150 分；STATUS 为 hard_reset / banked_reset 双轨。嵌入任务画廊后的正文实测 2,137,446 字节，大于旧 2 MiB 上限 | 对齐主图，不再依赖故障 preview；仅 Radar HTML 预算设为有限 4 MiB |
| [四项摘要](https://codexradar.com/data/codex-four-task-summary.json) | protocol=codex-four-weighted-150-v2；round_id=codex-four-20261110-newaccount-5c；46 行；author_test_interval.completed_at=2026-11-10T13:31:50.255709Z | IQ 权威源；整轮费用/耗时，不推算题数/token |
| [current.json](https://codexradar.com/current.json) | schema 2；monitored_at=2026-11-05T10:10:58.739373Z，但其 IQ 仍为 9 月 13 日；窗口 closed/completed，completion_observation 指向 10 月 28 日同一次 Day 23 | 继续保留窗口、RSS 与兼容回退；旧 IQ 不能覆盖 last-good 新基准 |
| [旧静态效率缓存](https://codexradar.com/data/intelligence-efficiency.json) | 9 MB 以上，schema 2，source_updated_at=2026-10-01T23:00:27+08:00；超出 JSON 上限且不符合此前 schema-3 适配 | 不再作为正常 IQ 主源 |
| 旧 intelligence-efficiency API / 首页 preview metrics API | 前者 404，后者 502；不代表官网主图摘要不可用 | 不修改远端，不让独立旧 feed 阻塞当前 IQ |

不能因历史硬重置仍显示 Day 23 就断言漏读：本次官网硬重置仍是 Day 23，Banked 2/2 是发卡，不是新硬重置。STATUS 的共享更新时间为 **2026-11-11T00:09:00.914730Z**。首页展示的轮次区间末时刻与摘要作者完成时间有秒级差异；客户端明确采用后者，未用抓取时刻伪造更新。

## 验证

- ARM64 正式源码提交：`e6e57bf`（含先行实现提交 `52b4d9b`）；使用 `Build-Arm64.ps1 -RequireTrackedSources`，只取 `Build-Sources.json`。
- 正式产物的 `--test`、`--test-layout`、`--test-settings-bindings`、`--test-logger`、`--test-display-recovery`、`--test-radar-display-lifecycle` 全部退出 0，stderr 为空；显示生命周期 50 轮通过。
- 新增回归覆盖缺失来源时间、未知协议/费用种类、空 effort、重复键、越界/非有限数值、跨基准历史隔离、失败保留缓存与完整 STATUS 对；发卡不会产生硬重置事件。
- 实网采用生产有界 HTTP 路径，health=Normal、IQ 刷新成功、46 档、ResetRadarKnown=true、Banked 2/2。Astra medium=128.298387 / USD 1.91887 / 700.242383 秒；6.1 Terra max=136.5；6.1 Sol low=103.791346，均与公开摘要一致。
- 三个模型的隔离磁盘缓存写入/读回保持 Benchmark、来源时间、46 档及单轮历史，不虚构 passed/tasks。正式启动后实际用户缓存也已写入新协议、46 档与上述来源时间。
- `--render-operation`、`--render-resetspeedboard` 及实网数据 200% 渲染完成；Astra 强调色、版本标签、整轮费用标注正确；Reset 两句“本轮是硬重置，不会发新卡”“官方重置窗口已开启”完整可见。
- 文档 Gate PASS，220 条历史警告（修正本次命中的一个过期入口，较原 221 条减少一条）；`git diff --check` 无错误。
- 详细本机测试输出及渲染在忽略目录 `_build/codexradar-20261111/`，可复跑诊断脚本 `Verify-Live.ps1`；不把临时产物当成持久文档入口。

## 部署与可恢复性

- 旧版 2.0.1.19 备份：`_build/backups/DesktopCodexAssistant-2.0.1.19-pre-2.0.1.20-20261111-122038.exe`。
- 旧版 SHA-256：`D3A318ABA047B4E870293C6C0F3257DD014961E299649672D4E2E249C2659C58`。
- 新版正式构建、根 exe 与 `Release/DesktopCodexAssistant-arm64.exe` SHA-256 一致：`DDB257E444A396AB73F872BBDF23E098F6D4647A21530F683A2766AB6F07BE19`。
- 使用 `--stop` 停旧实例，经 `Start-DesktopAssistant.ps1` 脱离终端启动；交付观察 PID 18704、父进程 WmiPrvSE.exe、Session 1、Responding=true、版本 2.0.1.20。运行缓存 2026-11-11T03:20:46.2603725Z 已更新，新启动后 error.log 未新增写入。

## 后续边界

官网未公开 token/通过数的指标显示未知；46 档密集散点的既有排布不在本次改造范围。以后巡检须同时跑生产传输、解析、缓存与投影，不能只靠下载后单独解析判定修复完成。官网再增长超过 4 MiB 时仍应拒绝并保留缓存，再核实来源后做有限预算调整。
