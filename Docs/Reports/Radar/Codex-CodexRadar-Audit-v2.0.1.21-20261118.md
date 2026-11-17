# CodexRadar 每周对接核对与交付证据

版本：2.0.1.21；作者：Codex；检查与交付：2026-11-17 至 2026-11-18（Asia/Tokyo）。
范围：Codex IQ、Reset / Speed、缓存、模型目录、状态投影和显示；不修改个人额度读取和既有布局。当前规则见 [Radar 架构 owner](../../CodexRadar-Architecture.md)。本文为本次归档证据，不替代 owner。

## 历史复核与本轮公开来源

已复核上次 2.0.1.20 巡检、维护日志、接口/功能索引和任务记忆：四项摘要为当前 IQ 主源，current.json 的旧 IQ 不能覆盖新基准；保留有限 4 MiB 首页预算、来源时间/抓取时间分离和发卡/硬重置隔离。Astra 的目录与强调色已有适配，未重复改造。

| 来源 | 本次证据 | 判断 |
|---|---|---|
| [首页](https://codexradar.com/) | 2,066,729 字节；主 IQ 图为四项、46 档、150 分，页面提示新规则和环境不与旧轮直接可比；STATUS 改为 headline + qr-confirmation | 生产传输仍在有限预算内；修正新确认说明解析 |
| [四项摘要](https://codexradar.com/data/codex-four-task-summary.json) | protocol=codex-four-weighted-150-v2；round_id=codex-four-20261116-current-auth-5c-r2；46 行；author_test_interval.completed_at=2026-11-16T21:51:30.125146Z | 继续作为 IQ 主源；同协议不再被当作可跨轮合并的充分证据 |
| [官网当前趋势接口](https://codexradar.com/data/intelligence-trends.json) | 官网 intelligence-trends-boot.mjs 从页面 data-source 读取；988,825 字节、schema=intelligence-trends/1、25 批；connect_policy 限相邻有效且 compatibility_key 相同 | 仅核对，不扩展为新的客户端历史数据特性 |
| [current.json](https://codexradar.com/current.json) | schema=2，monitored_at=2026-11-05T10:10:58.739373Z，IQ 仍停留 9 月 13 日；closed/completed 窗口的 completion_observation 仍为 10 月 28 日 Day 23 | 保留窗口/RSS/兼容回退，不让旧 IQ 覆盖 last-good |
| 旧效率 API 与 preview metrics API | 分别返回 404 / 502 | 不让独立旧 feed 阻塞官网仍正常提供的当前摘要 |

官网趋势接口中，11 月 10 日批次 compatibility_key 为 `205e40b9a96114b049be490617120b4a51602c9fc25cb1edd7d10afa41cdfd38`，当前批次为 `a2bdc466b0fe96cb66d279502659b339dafbf1998c6f70dbf58748fa006cc097`。虽然 protocol 相同，二者不可直接接线。摘要本身没有这个兼容性证明，因此客户端保守仅合并相同 round_id。

当前 STATUS 来源更新时间为 **2026-11-15T07:27:49.819516Z**：硬重置为 Day 23 完成、官方 2026-10-28 确认；发卡为 2026-11-13 官方宣布启动、站长确认已发卡。页面栏目标题不是确认说明，发卡不是新硬重置；没有证据时不生成硬重置事件。

## 最小修复

- 适配新 STATUS 的 qr-confirmation，保留旧徽章/legacy 兼容；新结构缺确认说明时拒绝伪填。明确 completed 的硬重置用短状态“已完成”，完整 Day 标题与日期放现有全宽说明行，避免状态槽省略。
- RoundId 贯穿解析、Clone、Copy、内容签名和缓存；同协议不同轮不混接趋势。缺 RoundId 的旧缓存保留分数/模型目录，但不发布来源不明的历史点。限定单行 ASCII 标识，拒绝换行注入。
- 不改布局、不改个人额度读取、不新增远端写入，不把 46 档测试名单误当完整可用性目录；未知 token/通过题数仍显示未知。

## 验证与明确未通过项

- 正式 ARM64 源码提交 `9c458e0`；`Build-Arm64.ps1 -RequireTrackedSources` 成功，仅使用 Build-Sources.json。
- 正式产物 `--test-layout`、`--test-settings-bindings`、`--test-logger`、`--test-display-recovery`、`--test-radar-display-lifecycle` 全部退出 0，stderr 为空。新增回归覆盖新旧 STATUS、缺说明拒绝、同/不同轮趋势、缺 RoundId 旧缓存、签名变化和非法 RoundId；显示生命周期 50 轮，handles_delta=5、gdi_delta=0、user_delta=0。
- **全量 `--test` 未通过**：在 `WidgetForm.AssertRuntimeAlive` 报“Physical side-surface hide must keep Operation visible while blocking its seven left-dock surfaces”。用未修改的 2.0.1.20 对照同样失败；新版本更换启动方式、停掉常驻后仍复现。不能宣称全量测试全绿，也没有为此扩大到被排除的 Operation/布局区域。相关 Radar 回归独立通过。
- 生产有界 HTTP 路径实测 health=Normal、刷新成功、46 档、当前 RoundId、完整双轨 STATUS。Astra medium IQ=124.292934782609、整轮 USD 2.110658、780.564417647198 秒；6.1 Terra max=130.725；6.1 Sol low=119.613461538462；均与官网摘要一致。
- 三模型隔离缓存写入/读回、缺 RoundId 旧缓存迁移通过；保留源时间与整轮单位，不伪造 token/题数。`--render-operation`、`--render-resetspeedboard` 及实网两看板 200% 渲染通过；短状态、完整 Day 23 日期和发卡说明均可见。既有密集散点排布未改。
- 文档 Gate 与 git diff --check 验证见本次维护部署记录；详细本机日志和渲染存于忽略目录 `_build/codexradar-20261117/`。

## 备份、部署与常驻验证

- 旧 2.0.1.20 备份：`_build/backups/DesktopCodexAssistant-2.0.1.20-pre-2.0.1.21-20261118-000025.exe`；SHA-256=`DDB257E444A396AB73F872BBDF23E098F6D4647A21530F683A2766AB6F07BE19`。
- 新正式构建、根 exe 和 Release/DesktopCodexAssistant-arm64.exe 的 SHA-256 相同：`3B9256BA505C4460A0AFAE6933ED27F63BEB09E3533C2B49EBA96EC43D70714B`。
- 通过 --stop 停旧常驻；在记录上述已复现的基线限制后，仅部署已通过相关检查的本次修复。使用 Start-DesktopAssistant.ps1/WMI 脱离终端重启：PID 22512、父 WmiPrvSE.exe、Session 1、版本 2.0.1.21、Responding=true。
- 2026-11-18T00:01:23+09:00 实际运行缓存已写入当前 RoundId、Benchmark、46 档和 source=2026-11-16T21:51:30.125146Z；单轮历史仅一个真实来源点，完整硬重置/发卡说明与 STATUS 源时间正确。
- 00:02:01+09:00 再查常驻仍响应；error.log 最后写入 00:00:57，早于新常驻 00:01:18 启动，未新增错误写入。

## 后续事项

后续继续按官网当前公开请求检查，而不因旧 API 故障中断。若需要跨不同 round_id 连线，应另行审核公开 compatibility_key 及缺点断线语义，不放松为“同 protocol 即兼容”。Operation 全量自测失败留作独立范围核查，不在本轮顺带修改布局。
