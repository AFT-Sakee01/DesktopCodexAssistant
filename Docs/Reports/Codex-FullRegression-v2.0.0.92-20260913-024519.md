# 全量 ARM64 回归测试

记录时间：2026-09-13T02:45:19.034232+09:00。执行模型：Codex。
独立程序版本：1.0.0.0；DCA 最终测试版本：2.0.0.92，源码提交 035510c。
最终结果：15 项程序检查全部通过。平台为 ARM64（PE Machine AA64）。

| 检查 | 结果 | 耗时（秒） |
|---|---|---:|
| dca--test | PASS | 20.79 |
| dca--test-codex-task-monitor | PASS | 0.39 |
| dca--test-logger | PASS | 0.82 |
| dca--test-layout | PASS | 3.78 |
| dca--test-settings-bindings | PASS | 5.13 |
| dca--test-specboard-manager | PASS | 2.34 |
| dca--test-settings-open-close | PASS | 16.0 |
| dca--test-display-recovery | PASS | 0.41 |
| dca--test-radar-display-lifecycle | PASS | 3.39 |
| dca--test-operation-panel | PASS | 0.84 |
| translator-test | PASS | 3.13 |
| translator-smoke | PASS | 1.59 |
| translator-render | PASS | 0.58 |
| translator-live | PASS | 120.35 |
| translator-japanese-live-arm64 | PASS | 106.45 |

## 关键证据

- DCA 全部 10 个已登记 --test 入口均退出 0，覆盖主自检、任务监视、日志、布局、设置绑定、Spec Board、窗口开关、显示恢复、Radar 生命周期和操作面板。
- 设置开关与 Radar 生命周期分别使用默认 50 次循环；最终详细资源增量见测试输出。
- 独立程序自检覆盖四种显示模式、管道帧与期限、真实本机管道、启动待命、会话序列排重、最新结果优先、暂停取消、上下文预算、设置、日志脱敏/排重/滚动。
- 英译中与日译中通过真实 GenieX 调用，单次观测分别为 558 ms、564 ms；这些是固定测试句样本，不是性能保证。
- 英语系统合成语音连续运行 120 秒，110 秒时已观察到 29 次译文更新、18 对定稿记录，最终端到端断言通过。
- 日语使用 Microsoft Haruka Desktop 合成语音，经 Windows 日语实时字幕进入同一生产 TranslationEngine，识别到假名原文与中文字符译文，共 12 次更新，原识别语言恢复断言通过。
- 独立设置窗口和字幕条图片已重新检查，无裁切。两个项目 BridgeProtocol.cs 字节一致。

## 检查中发现的前置条件与非通过尝试

首次脚本未等待 GUI 程序退出，未产生有效退出码；修正测试启动等待后完整重跑，未将该次启动视为通过。PowerShell 反射补测也出现参数封装错误，日语最终验证使用由相同生产源码编译的原生 ARM64 专用入口。
日语最初停在 Windows 的“日文（日本）→ 继续”初始化页面，没有 CaptionsTextBlock，因此补测未通过。完成该页后约 50 秒进入可读取状态；首次推理阶段曾报告翻译失败，现有自动重试随后恢复并产生连续译文。最终 100 秒日语采样加恢复共约 106.4 秒，端到端通过。另一次 20 秒冷启动探测恢复了字幕窗口，但没有在该短时限内产生译文，未作为通过证据。

## 版本与范围

测试期间 DCA 提交了界面修改，因此本报告的 DCA 结果来自提交 035510c 的重新构建和第二轮全部 10 项自检。正式构建使用 -RequireTrackedSources。独立程序源码未改变。本轮没有程序修复或版本升级，机器上的日语 Windows 字幕首次初始化已完成。正式应用保持原有设置和暂停状态；测试字幕属于隔离测试引擎。
DCA 构建 SHA-256：5b54dcc6173fcd0127a7c2ac181f18968d54d4d4ceb2951f7f07e33a7eb360f6。
独立程序构建 SHA-256：270ef14c468171f15d8e16e7d3d20d6c420ea1e9d6470dc1ecc9f810146d0d36。
源码清单内容标识：[{"root": "E:\\Codexproject\\desktopdata\\DesktopCodexAssistant", "version": "2.0.0.92", "source_count": 148, "source_manifest_content_sha256": "cb19840fa360f9114b3b79b61b4bede8347c511cfe7253af7ab1f4862d90c5fc"}, {"root": "E:\\Codexproject\\desktopdata\\DCA-Livetranslator", "version": "1.0.0.0", "source_count": 13, "source_manifest_content_sha256": "36728027e79f2c81a030783349b168b1e9da63e88e6e9e1e011ec97de5fbc31d"}]。
详细命令输出保存在 E:/Codexproject/desktopdata/DesktopCodexAssistant/_build/full-regression-20260913。源文件清单、JSONL 与文档路径校验通过；DCA 文档校验仍有历史警告，未将它们描述为零警告。

验收边界：语音链路使用系统合成语音；真人、多媒体、不同口音和长时间翻译质量不由本轮自动测试证明。
