# IndustryXR — Provenance & Boundaries

## Source Material & Stages
- **Base Unity Simulation (prior commit `a1ab5d7`):** Bulankotron FBX model, `MachineSimulation`, `MachineFaultController`, `MachineStateRegistry`, XR hand/controller bridges, material profiles, desktop inspection UI, and original scene/prefab assets.
- **Round 2 Uncommitted Local Changes (preserved):** `gateway/server.js`, `gateway/report.html`, `gateway/session_log.json` (genuine 12 Dec sample run `IXR-2026-0043`), `SafetyGateUi.cs`, `SessionTelemetry.cs`, `TwinSightQuestApk.cs`, `BUILD_QUEST_APK.md`, embedded XR packages, and Gradle AGP namespace fix.
- **Round 3 Changes (this update):**
  - Restored `gateway/eval/*` starter kit from `IndustryXR_Agent_Handoff.md`.
  - Extracted `gateway/coach.mjs` (shared runtime coaching policy, card catalogue, validator, and bounded-retry provider adapter) imported by both `gateway/server.js` and `gateway/eval/bench.mjs`.
  - Added pure deterministic reducer `gateway/status.mjs` and per-session JSONL store in `gateway/server.js`.
  - Added offline stylesheet `gateway/report.css` and rebuilt `gateway/report.html` with read-only pinned session replay, blocked-event inspector, and `textContent` rendering.
  - Updated Unity runtime/editor scripts and bundled `Assets/TwinSight/Resources/cards.json` for single gateway URL resolution, fault-scoped sequenced telemetry, checked v2 coaching review UI, live expiry, and honest voice-disabled state when `/transcribe` returns 501.
  - Added automated Node tests (`gateway/test/coach.test.mjs`, `gateway/test/status.test.mjs`, `gateway/test/server.test.mjs`) and Unity EditMode test source (`Assets/TwinSight/Editor/SimulationInterlockTests.cs`).
- **Round 3 Verification Pass (this update):**
  - Confirmed Round 3 had disconnected the original Cloudflare Worker Groq Whisper `/transcribe` path; restored it as a server-side binary multipart proxy in `gateway/server.js` (`TRANSCRIBE_UPSTREAM_URL`, default `https://twinsight-groq-proxy.vrsimsheet.workers.dev/transcribe`) while keeping one unified `gatewayBaseUrl` in Unity and zero keys in clients.
  - Aligned `MachineSimulation.State` to `< 1f` (`IsZeroSpeed`), required `HasValidRpmReading` inside `SafeForHands` and `SessionTelemetry` (preventing missing RPM from defaulting to `0`), cleared `lastKnownRpm`/`zeroVerified` on `rpmMissing: true` in `gateway/status.mjs`, made `allowScriptedChallenge` one-shot and reset it on `RetryLastExercise()`, and kept the `Preset Bar` visible inside `QuestAssistantPopup` for headset-only asking/revision without voice.

## Data & Disclaimer
- `gateway/eval/cases.txt` contains synthetic, author-labelled operator questions (not blind user data).
- `gateway/session_log.json` is the preserved Round 2 sample run (`legacy_unsequenced: true` under the Round 3 reducer).
- All exercise rules (`SIM0–SIM4`) describe a simplified virtual simulation prototype. They do not certify real equipment, hazardous-energy control, OSHA/LOTO compliance, or trainee competence.
