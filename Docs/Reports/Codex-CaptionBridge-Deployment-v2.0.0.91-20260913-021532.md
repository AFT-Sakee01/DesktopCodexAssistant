# ARM64 caption bridge release verification

Version: 2.0.0.91. Author: Codex. Recorded: 2026-09-13T02:15:32.995465+09:00.
Source commit: 1e4f66d. ARM64 PE SHA-256: B7C6DB1C73F5662C518B0268EDC9093B5D31F7C0CFE53897F5B36ABF1BCEAD45.
DCA source release: 2.0.0.91; independent program: 1.0.0.0.
Backup directory: E:\Codexproject\desktopdata\DesktopCodexAssistant\_build\backups\caption-bridge-20260913-020226.
Initial deployment UTC: 2026-09-12T17:02:39.6777374Z.

Both formal builds used Build-Arm64.ps1 -RequireTrackedSources after separate local source commits. New program Verify-Project.ps1 passed ARM64 machine identity, source/artifact versions, JSONL and all executable tests. Protocol copies match byte for byte. DCA formal --test, --test-settings-bindings, --test-layout, --test-display-recovery, --test-logger and --test-operation-panel all passed. The full DCA test also retained the concurrent 2.0.0.89/90 column-alignment behavior.

Standalone settings and caption renders were visually inspected at this device DPI, including two-line original and translated text. Earlier real GenieX fixed sentences passed English/Japanese to Chinese (observed 546/540 ms); a two-minute Windows English speech fixture passed capture/translation with 27 updates and 14 committed pairs by 110 seconds. Final installed process captured another nine completed pairs from fixed generated English audio, with DCA consuming the resulting history. These prove transport and execution; generated-speech recognition/translation can still produce partial or inaccurate wording.

Installed DCA-Livetranslator PID 24128 was launched by WmiPrvSE in user session 1 and began in standby. A live DCA readiness lease selected DCA output. After explicitly starting translation, exiting DCA kept the same translator PID, running=true, resolved=true, standalone_output=true. DCA was restored with Start-DesktopAssistant.ps1 and translation paused afterward. User settings are preserved. No autostart entry was created. Old LiveCaptionsTranslator PID 7520 and its exact sanitize-proxy.js listener on 18182 (PID 26660) were stopped; their files and shared GenieX process/model cache were preserved.

Windows caption collapse was verified as iconic with physical rectangle (-32000,-32000), retaining resolved UIA capture. The first test used an unaware diagnostic host and saw virtualized (-16000,-16000); matching the application's DPI awareness confirmed the physical coordinates. No application fix was required after that diagnostic correction.

Resident full.jsonl contains process 24128 start/completed/pause/settings metadata and no subtitle bodies. Its error.jsonl was empty at inspection. Reading through a detached WMI helper confirmed the resident filesystem view; the agent tool's isolated LOCALAPPDATA view initially showed earlier fixture logs. This is an inspection-environment difference, not a logging failure.

Acceptance boundary: human-reviewed varied-media quality and Japanese Windows ASR with human Japanese audio remain unclaimed. Japanese source text through the real local translator is verified. All requested implementation and automated integration checks are complete; speech-language availability remains dependent on Windows language packs. Later concurrent DCA edits are outside this source commit and are neither overwritten nor claimed as tested here.
