# IndustryXR — TwinSight Bulankotron Sheet-Straightener Simulation

**Repository:** <https://github.com/Sam008055/IndustryXR.git>

An interactive **Unity XR (Meta Quest / OpenXR + Desktop)** industrial digital-twin training simulation for the **Bulankotron sheet-straightener** machine. Trainees operate physical virtual interlocks and controls, diagnose and recover three simulated fault scenarios, ask a checked coaching assistant (`agnes-3.0-flash` via the local Node.js gateway, or the offline static guide), and review replayable session assessment reports.

> **Scope disclaimer:** Simulation assessment prototype only. A `PASS` verdict refers solely to this software exercise and does not certify real equipment, workplace safety, a hazardous-energy / LOTO procedure, or an operator.

---

## Measured Scene Inventory (Last Unity BuildReport: 13 Dec 2026)

From `Assets/TwinSight/BuildReport.txt`:
- **364 selectable components**
- **360 colliders**
- **11 physical interactions**
- **Existing APK:** `Build/TwinSightQuest.apk` (118,939,374 bytes, built 13 Dec 2026 — predates Round 3 changes; rebuild required before headset testing of Round 3 features)

---

## Architecture & What Changed in Round 3

| Layer | File(s) | Responsibility |
|---|---|---|
| Unity simulator | `MachineSimulation.cs`, `MachineFaultController.cs`, `MachineStateRegistry.cs` | Deterministic physics/interlocks, authoritative zero-speed predicate (`CurrentRpm < 1f`), discrete `StateRevision`, pre-mutation `REPAIR_ATTEMPT` logging |
| Unity telemetry | `SessionTelemetry.cs` | Fault-scoped sequenced JSON events (`v: 1`), monotonic `elapsedMs`, bounded retry queue, power-restore readiness invalidation, practice retry with new `sessionId` + `parentSessionId` |
| Unity review UI | `GroqAssistantController.cs`*, `SafetyGateUi.cs`, `QuestAssistantPopup.cs`, `Resources/cards.json` | Single configured `gatewayBaseUrl`, `schemaVersion: 2` coaching cards (source label, evidence, Accept / Revise / Reject, Why? rule lookup, stale-reply expiry), separate one-shot scripted challenge modal, VR-accessible preset bar, offline static guide, Whisper STT routed via gateway `/transcribe` |
| Node gateway | `gateway/server.js`, `gateway/coach.mjs`, `gateway/status.mjs` | Zero-dep server: `/api/health`, `/api/log-event` (validate, dedup, JSONL persist, ack), `/api/sessions`, `/api/sessions/:id`, `/api/latest-session`, `/assistant` (v2 checked Agnes adapter + legacy v1 for Faults 1/2/3), `/transcribe` (binary multipart proxy to Cloudflare Worker Groq Whisper; 501 only when disabled) |
| Offline report | `gateway/report.html`, `gateway/report.css` | Local stylesheet (no CDN), pinned read-only session replay, blocked-event inspector, `PASS` / `FAIL` / `INCOMPLETE` / `IN PROGRESS` precedence, safe `textContent` rendering |
| Eval & tests | `gateway/eval/*`, `gateway/test/*.test.mjs`, `Assets/TwinSight/Editor/SimulationInterlockTests.cs` | Shared policy/prompt/validation between benchmark and gateway; offline `node --test` suites; EditMode C# tests (run inside Unity Test Runner) |

*\* Legacy class/file name `GroqAssistantController` is intentionally retained to preserve Unity scene and prefab `.meta` GUID references.*

### Models & External Services

| Feature | Backing | Notes |
|---|---|---|
| Text coaching (`POST /assistant`) | `agnes-3.0-flash` via `AGNES_BASE_URL` (server-side `AGNES_API_KEY`) | Optional; without a key, gateway returns `HOLD (not_configured)` and Unity falls back to the bundled static guide |
| Scripted unsafe challenge | Deterministic local payload (`scriptedChallengePayload`) | Strictly labeled `origin: "scripted_challenge"` — never counted as live Agnes output |
| Static guide | `gateway/eval/cards.json` / `Assets/TwinSight/Resources/cards.json` | Offline rule & card catalogue (`guideVersion: "v1"`) |
| Voice STT (`POST /transcribe`) | **Cloudflare Worker (Groq Whisper)** via `TRANSCRIBE_UPSTREAM_URL` (proxied behind gateway) | Default: `https://twinsight-groq-proxy.vrsimsheet.workers.dev/transcribe` (Groq key stays in the Worker, never in Unity). Live reachability is **unverified** in this offline environment (`transcribeVerified: false`). Set `TRANSCRIBE_ENABLED=0` to return `501` |

---

## Quick Start (Gateway & Tests)

Requires **Node.js 22 or 24** (verified locally on `v24.13.0`). No `npm install` is needed.

```powershell
# Run all offline gateway, reducer, coach, and benchmark tests
cd gateway
npm test

# Run the frozen rules baseline on the starter evaluation set
node eval/bench.mjs baseline dev    # expected: 6/6
node eval/bench.mjs baseline test   # expected: 21/24

# Start the gateway (optional: copy .env.example to local env vars)
node server.js
```

Open **http://localhost:8787/report** for the offline-capable simulation assessment report, and **http://localhost:8787/api/health** for configuration status (keys are never exposed).

---

## Controls

### Desktop / Unity Editor
- **Click cabinet door:** Open / close electrical cabinet
- **Click yellow cabinet lever:** Switch virtual main power ON / OFF
- **Drag yellow handwheel (while stopped):** Tighten sheet-loading coil grip
- **Press red `START / STOP` button:** Start or stop the drive
- **Drag `LINE SPEED / RPM` knob:** Adjust requested RPM (`10–90 RPM`)
- **Instructor panel (`FAULT 1`, `FAULT 2`, `FAULT 3`):** Trigger fault scenarios (Sheet Jam / Fault 2 is the primary Round 3 demo path)
- **AI Assistant text box + presets (`Stop?`, `Power?`, `Part?`, `Guide`, `Retry`):** Query gateway, open offline static guide, or launch a practice retry with a new session ID
- **`F9`:** Toggle scripted challenge mode on the gateway (protected by `IXR_ADMIN_TOKEN` if set)
- **Right-drag / Mouse wheel / `F`:** Orbit / zoom / reset camera

### Meta Quest (VR / OpenXR)
- **Left / Right thumbstick:** Move / turn
- **Thumb + index pinch:** Grab / operate control or repair object
- **Controller `X` / `Y`:** Open/toggle assistant or hide popup (uses gateway `/transcribe` Whisper proxy when available; VR preset bar `Stop?` / `Power?` / `Part?` / `Guide` / `Retry` stays visible in the popup so headset users can ask, revise, and retry without voice or a keyboard)

---

## Building & Setup Guides

- [gateway/README.md](gateway/README.md) — gateway endpoints, env vars, v2 contract, verdict precedence
- [gateway/QUEST_APK_TUNNEL.md](gateway/QUEST_APK_TUNNEL.md) — HTTPS tunnel + single `IXR_GATEWAY_URL` APK build workflow
- [BUILD_QUEST_APK.md](BUILD_QUEST_APK.md) — Unity `6000.6.8f1` batchmode Android APK notes
- [QUEST_SETUP.md](QUEST_SETUP.md) — OpenXR setup and current gateway contract
- [Assets/TwinSight/README.md](Assets/TwinSight/README.md) — runtime simulation overview
- [docs/EVALUATION.md](docs/EVALUATION.md) — benchmark baseline, methodology, and pending live/pilot runs
- [docs/DEMO_SCRIPT.md](docs/DEMO_SCRIPT.md) — 3-minute live demo flow and failure fallbacks
- [docs/PROVENANCE.md](docs/PROVENANCE.md) — asset/code provenance and known limitations

---

## Known Limitations

- Unity compilation, Play Mode checks, `SimulationInterlockTests.cs`, and a fresh Quest APK build have **not** been executed for the Round 3 C# edits in this headless/sandboxed environment.
- Live Agnes API benchmarks and volunteer trainee pilot rows are **pending** (no live key or participants in this run).
- `POST /transcribe` proxies binary multipart audio to the configured Cloudflare Worker (Groq Whisper); live reachability against the deployed Worker is **unverified** here (`transcribeVerified: false` on `/api/health`).
- `MachineSimulation.State` now matches `IsZeroSpeed` / `SafeForHands` (`< 1f` RPM) and `SafeForHands` also requires `HasValidRpmReading`.
- Reachable Unity state `isolated = true` with `rpm > 0` (flipping the power lever OFF while still coasting) intentionally maps to `HOLD / SIM0` until speed reaches zero.
- Never commit `.env` files, `AGNES_API_KEY`, private `gateway/sessions/*.jsonl`, or APK binaries.
