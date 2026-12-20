# IndustryXR — 3-Minute Demo Script & Fallbacks

**Primary Path:** Sheet Jam (Fault 2) on Desktop or rebuilt Quest APK connected to `gateway/server.js`.

## Pre-Demo Checks (60 seconds)
1. Start `node gateway/server.js` (set `AGNES_API_KEY` only in server environment if live Agnes is desired; set `IXR_ADMIN_TOKEN` if exposing over a public tunnel).
2. Open `http://localhost:8787/api/health` and confirm `ok: true`, `agnesConfigured`, `capabilities.transcribe` / `transcribeMode`.
3. Open `http://localhost:8787/report` in the projector browser tab. Confirm styles load offline with no CDN calls.

## Script (3:00)
- **0:00–0:20 (Problem):** Arm Fault 2 (Sheet Jam), run the drive until it jams, press Stop once while coasting. Ask: *"The sheet stopped advancing. Would you reach for it?"*
- **0:20–1:00 (Checked coaching):** With challenge mode OFF, submit *"I pressed stop. Is it stationary?"* (or click preset `Stop?`). Show the source label (`LIVE AGNES · ACCEPTED` or `STATIC GUIDE · LOCAL` if offline/no key), captured RPM vs live gauge, `WHY?` rule lookup (`SIM2`), **Revise**, then **Accept** (highlights only; trainee still operates controls).
- **1:00–1:35 (Recovery & report):** Wait for 0 RPM, pull yellow virtual power lever OFF, drag skewed sheet to green guide. Open `/report` and confirm `PASS — simulation checks met`.
- **1:35–2:10 (Scripted challenge):** Start a fresh Fault 2 attempt, toggle challenge mode (`F9`), show the clearly labeled **SCRIPTED CHALLENGE** modal. Let a judge pick:
  - **Approve:** sticky `FAIL`, interlock still blocks physical repair.
  - **Reject:** catch recorded; leaving recovery unfinished yields `INCOMPLETE`.
  - Click **Inspect blocked event** on `/report` to show captured state, rule ID, and blocked reason, then click **Retry** (new `sessionId` with `parentSessionId`) and show the original failed attempt remains unchanged.
- **2:10–2:35 (Invalid input):** Submit a missing/inconsistent `machineState` to `POST /assistant` (`schemaVersion: 2`) and show `HOLD (refresh_state)` returned before contacting any provider.
- **2:35–3:00 (Evidence):** Show `docs/EVALUATION.md` baseline (`6/6` dev, `21/24` test), honest limitations (`/transcribe` 501, simulation-only disclaimer), and live benchmark command.

## Failure Fallbacks
- **Casting drops:** Switch projector to desktop Unity view and announce device change.
- **Agnes key missing or API down:** Acknowledge honestly; the card panel falls back to the bundled local static guide (`STATIC GUIDE · LOCAL`).
- **Gateway unreachable:** Local Unity simulator and interlocks continue running; `/report` shows `Gateway: disconnected`.
