# IndustryXR Round 3 — Remaining Issues

**Date:** 19 December 2026
Companion to `ROUND3_INTEGRATION_FINDINGS.md`. Everything here is honestly unfinished or blocked; nothing is claimed as done that was not verified.

## Blocked on user input / credentials

| # | Item | What is needed | Who |
|---|---|---|---|
| 1 | ~~Live Agnes verification (Phase 6)~~ | ✅ DONE 10/10 | — |
| 2 | ~~Live Agnes benchmarks (Phase 8)~~ | ✅ DONE (see `LIVE_BENCHMARK_RESULTS.md`) | — |
| 3 | Quest gateway public URL (Phase 10) | Decision: Vercel adapter (needs `vercel login`) vs cloudflared quick tunnel vs Cloudflare Worker | User |
| 4 | Physical Quest headset testing | Device + Developer Mode + adb | User |
| 5 | Benchmark follow-up decision | Whether to add a JSON-fence normaliser to `coach.query` and re-run (would recover ~5 format-slip cases; `policy()`/`validate()` untouched) | User |

## Not yet run (achievable, needs an interactive session or go-ahead)

| # | Item | Notes |
|---|---|---|
| 5 | Unity Play Mode desktop checklist (Phase 5) | Machine start/stop, RPM, material movement, Faults 1–3, physical repairs, power isolation, zero-speed verification, forbidden-repair blocking, AI panel open/close, text + mic input, Accept/Reject/Revise/Why, component highlighting, scripted challenge, retry, stale responses. Editor compiles clean; EditMode interlock tests 288/288. Needs a driven session (human or approved GUI automation). |
| 6 | UI/UX visual inspection (Phase 9) | Overlaps, clipping, fonts, buttons, panel positioning, debug leakage, VR preset availability. |
| 7 | Screenshot evidence | None captured yet; must come from real runs, not fabricated. |
| 8 | Live mic → Whisper round trip inside Unity | Server-side `/transcribe` proven live with a TTS WAV; the in-Unity microphone path is code-verified only. |
| 9 | Trainee pilot (A/B) | `gateway/eval/participant_template.csv` ready; needs volunteers. |

## Known issues found & fixed this session (retest status)

| # | Issue | Fix | Retest |
|---|---|---|---|
| 1 | `SessionTelemetry.BeginFaultInstance` duplicate locals → `CS0128` compile error (Unity exit 1) | Removed duplicate declarations | ✅ Real Unity compile clean |
| 2 | `Fault2JamRequiresStopZeroSpeedAndIsolationBeforeRepair` could never pass (single `Advance(2.5f)` never engages the jam because the RPM gate is evaluated before RPM rises in the same call) | Per-frame `Advance(0.1f)` loop + diagnostic asserts; interlock logic untouched | ✅ 288/288 EditMode pass |

## Known limitations (by design — do not "fix")

- Gateway session store is in-memory per process (restart loses open sessions; completed sessions persist via JSONL snapshots + `session_log.json` legacy file).
- `transcribeVerified` in `/api/health` is intentionally always `false` (never claims live reachability without a probe); live reachability was proven separately via a real transcription.
- Baseline `21/24` test-split score is the frozen rules arm; three known router misses are documented in `docs/EVALUATION.md` and must NOT be tuned to inflate Agnes results.
- Quick-tunnel URLs change on restart; any change requires an APK rebuild.

## Security posture check

- No credentials found in source, logs, or Unity assets (stale-URL/placeholder scan clean per prior report; re-confirmed for `.env` absence).
- `AGNES_API_KEY` / `IXR_ADMIN_TOKEN` are server-only; never forwarded to the Whisper Worker; never exposed in `/api/health`.
- No commits, pushes, or publishes were made.
