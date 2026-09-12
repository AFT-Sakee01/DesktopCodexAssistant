# Caption bridge verification

Version: DCA 2.0.0.89 / DCA-Livetranslator 1.0.0.0. Date: 2026-09-13T01:51:47.413815+09:00

- Independent ARM64 compile succeeded. Unit suite PASS: settings roundtrip/normalization; dynamic logprobs and template token removal; conservative context budget; all routing modes; standby; latest completion wins; late completion after pause rejected; session/seq replay; real local pipe commands; readiness expiry; frame limit; private exception body exclusion; concurrent log writes, rotation and archive cap.
- Real GenieX: English -> Chinese 546 ms; Japanese -> Chinese 540 ms for fixed test sentences. These are observed single-request samples, not throughput guarantees.
- Two-minute desktop-permission speech fixture: Windows caption source resolved, 27 translation updates by 110 seconds and 14 committed pairs; final end-to-end assertion PASS. The initial sandboxed run could not resolve the window and failed; the desktop-permission rerun isolated that environment restriction.
- Actual independently launched process: running=false at startup; WMI broker parent and session verified. Real named-pipe readiness lease and fallback assertions PASS.
- DCA `--test` desktop-permission run PASS, including new bridge projection/replay tests and existing caption/article/layout checks. Settings bindings PASS bound=147 exempt=85; logger storage policy PASS; operation panel tests PASS. Layout and display-recovery checks PASS in their narrow runs.
- Actual DCA `--render-captionoverlay current` received translated live text and completed history from the new resident program; produced 2880x175 PNG. Fixed generated audio was used. DCA was a diagnostic display client, not the capture/translation owner.
- Standalone settings/strip renders were inspected. DPI-related clipping was corrected using scaled layout and measured font heights.

Remaining acceptance boundary: no claim of a human-reviewed varied-media translation-quality comparison. Japanese-to-Chinese HTTP translation is verified; Japanese Windows speech recognition depends on installed language packs and has not been validated with human Japanese audio. Formal tracked builds and deployment records are recorded separately after their actual completion.
