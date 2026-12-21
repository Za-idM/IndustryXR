# IndustryXR Round 3 — Demo Ready Checklist

**Date:** 19 December 2026
Updated as items are verified. ✅ = verified live this session · ⏳ = pending · ⛔ = blocked on user input.

## Desktop (PC) readiness

- [x] ✅ Project compiles in Unity 6000.6.8f1 with **zero errors** (fixed duplicate-declaration compile error in `SessionTelemetry.cs`)
- [x] ✅ EditMode interlock suite `SimulationInterlockTests` 4/4 pass; full EditMode run **288/288**
- [x] ✅ Gateway starts and serves `/api/health`, `/report`, `/api/latest-session`, `/assistant`, `/transcribe`, `/api/log-event`, `/api/sessions`
- [x] ✅ Offline gateway test suite **62/62** pass (incl. Arm C strict wrapper parser, duplicate keys, Arm D intent-only mocked adapter, Whisper binary proxy)
- [x] ✅ Live Groq Whisper transcription previously reported via real Cloudflare Worker (TTS WAV → exact text); **in-Unity mic capture still pending**
- [x] ✅ Forensic audit of Round 3 JSONL artifacts complete ([`BENCHMARK_AUDIT.md`](BENCHMARK_AUDIT.md); corrected `dev` 6/6 → 3/6, premature REVIEW 28/29 → 15/28, Arm C recovery +0 exact)
- [x] ✅ Arm C (`strict-wrapper-v1`) and Arm D (`intent-v1` + local `policy()`) implemented behind opt-in flags with unit + mocked HTTP tests ([`EXPERIMENTS.md`](EXPERIMENTS.md))
- [ ] ⏳ Fresh live Arm D benchmark run (requires owner budget approval; run `live-d dev` first)
- [ ] ⏳ Teammate review & freeze of `gateway/eval/cases_draft_v2.txt` (currently synthetic/agent-generated draft; frozen baseline scores `14/24`)
- [x] ✅ Malformed audio, non-multipart upload, and unreachable-upstream paths return honest sanitized errors (no fabricated text)
- [x] ✅ Static-guide fallback arm verified live (`origin: static_guide`, correct cue/rule)
- [x] ✅ No-key path returns honest `not_configured` HOLD (never fakes model output)
- [x] ✅ Scripted unsafe challenge arm verified live (`origin: scripted_challenge`, `requires_gate: true`)
- [x] ✅ Stale revision / stale capturedAt / missing-RPM / contradictory-state inputs all intercepted locally as HOLD before any provider call
- [x] ✅ Assessment verdict scenarios (PASS / FAIL-approve / FAIL-forbidden / INCOMPLETE-ignored / INCOMPLETE-abandoned / retry-parent-immutability / power-restore-invalidates / duplicate-dedup) verified against the live gateway with Unity-exact event schemas
- [x] ✅ Rules baseline benchmark re-verified: dev 6/6, test 21/24
- [ ] ⏳ Unity Play Mode interactive checklist (Phase 5) — needs a driven session
- [ ] ⏳ UI/UX visual inspection (Phase 9)
- [ ] ⏳ Live mic round trip inside Unity Play Mode
- [x] ✅ Live Agnes coaching verification (prior verification report: 10/10 checks with real API; dev/test JSONL independently audited here)
- [x] ✅ Live Agnes benchmarks preserved unmodified (corrected summary in [`BENCHMARK_AUDIT.md`](BENCHMARK_AUDIT.md): dev `3/6`, test `7/24`, A baseline `21/24`)
- [ ] ⏳ Screenshot evidence of successful interactions
- [x] ✅ Strict wrapper parser (Arm C) implemented and rescored offline: `19→21` parseable, `9→9` validated, `7→7` exact (`+0` exact gain; default unchanged)

## Quest (headset) readiness

- [x] ✅ Android toolchain present (JDK 17, SDK 34, NDK r27c, CMake 3.22.1, Android Build Support)
- [x] ✅ 13 Dec APK preserved (off-repo backup, SHA-256 verified identical)
- [x] ✅ APK build procedure documented and proven (`IXR_AUTOBUILD=1` batchmode; scene URLs restored in `finally`)
- [ ] ⛔ Public gateway URL decision (Vercel / cloudflared / Cloudflare Worker)
- [ ] ⏳ New Round 3 APK build (after URL decision; old APK copied to rollback name first)
- [ ] ⏳ Scene URL restoration check after build
- [ ] ⛔ Physical headset install + on-device verification (mark PENDING until actually done — never claim device verification without a device)

## Demo-day minimum viable path

1. ✅ Agnes key configured → live verification + benchmarks complete.
2. Play Mode walkthrough of the Fault 2 scenario (start → jam → stop → zero → isolate → repair → report PASS in browser).
3. Tunnel/URL decision → rebuild Round 3 APK → headset install (device pending until performed).

## Hard rules honoured

- No fabricated results or screenshots.
- No safety checks weakened to pass tests.
- No commits/pushes/publishes without permission.
- Baseline and test cases untouched; all raw results preserved including failures.
