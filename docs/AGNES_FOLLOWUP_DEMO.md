# IndustryXR — Conversational VR Instructor ("Ask Agnes") Demo & Verification

**Date:** 20 December 2026 (session `2026-12-19T18:50Z`)  
**Model:** `agnes-3.0-flash` (returned `"agnes-3·0-flash"`, Unicode middle dot `U+00B7`) — **live teaching prose** paired with **deterministic simulator cue/interlock control**  
**Speech-to-text:** Groq Whisper via Cloudflare Worker proxied inside `gateway/server.js` (`POST /transcribe`) — **preserved, live reachability not exercised in this pass**  
**Baseline & previous benchmarks:** All 10 prior JSONL runs under `gateway/eval/results-*.jsonl` preserved unchanged; `IXR_COACH_MODE=full_card` remains the non-instructor default; `Ask Agnes` (`mode: "instructor"`) is an opt-in v2 contract path.

> **Evidence boundary:** Automated gateway tests (`69/69`) use **mocked** HTTP transports (labelled `[MOCKED]`). The 7-turn transcript below is a **genuine live Agnes 3.0 Flash run** executed through `gateway/server.js` (`gateway/eval/instructor-live-demo-20261220.jsonl`). Unity C# scripts passed static delimiter and `.meta` GUID checks, **NOT** Unity Editor PlayMode or Quest headset execution (`D:\6000.6.8f1\Editor\Unity.exe` returned `Access is denied` inside the sandbox; no headset attached).

---

## 1. Under-90-Second Demo Script (Fault 2: Sheet Jam)

Run the gateway from `IndustryXR-repo/gateway` (`npm start`) and open `BulankotronLab.unity` on desktop (or Quest once verified on-device). Trigger **Fault 2 (Sheet Jam)**, press **START / STOP**, and let the rollers coast to verified `0 RPM` with **virtual power still ON** (`ISOLATE · SIM3`).

| Time | Action | What the audience sees |
|---|---|---|
| **0–15 s** | Show the active sheet jam, live `0.0 RPM` / power `ON`, and click **`Guide`** | Same static exercise guide (`ISOLATE · SIM3`) used by the baseline condition. |
| **15–35 s** | Click **`Ask`** (or press `V` / Quest `X` for voice), ask `"What does RPM mean?"` (or `"What does the yellow lever represent?"`), then let the judge ask an unscripted short follow-up (`"Why does that matter?"` or **`WHY?`**). | Prior-topic chip (`About: speed reading (RPM)` or `About: virtual isolation lever`), Agnes's natural 1–2 sentence explanation (`LIVE AGNES · EXPLANATION`), and a **visually separate** deterministic cue pill (`CUE: ISOLATE · SIM3`). |
| **35–60 s** | Manually flip **`INTERACT_CabinetPowerLever`** OFF (virtual isolation), then click **`CHANGED?`** or ask `"What about now?"`. | Compact before/after diff (`Changed: power: connected (lever ON) -> virtual isolation (lever OFF); repair cue: ISOLATE -> REVIEW \| Unchanged: motion (stationary (verified zero speed))`), updated `CUE: REVIEW · SIM4`. |
| **60–75 s** | Click **`SHOW ME`** (zero API call!), then optionally click **`CHECK`** (voluntary understanding prompt, separate from assessment pass/fail). | Local highlight activates on `INTERACT_CabinetPowerLever` / referenced part while Unity retains interlock control. |
| **75–90 s** | Display the paired two-turn live comparison below (Section 2) or `instructor-live-demo-20261220.jsonl`, noting `n = 7` engineering live turns (not a human learning study) and the Unity PlayMode/Quest limitation. | Clear provenance: `live_agnes` vs `static_guide` vs `local_checker`, never claiming free-form prose is independently verified. |

---

## 2. Real Live Agnes 3.0 Flash Transcript (`n = 7` turns, `7/7 live_agnes`)

**Source file:** [`gateway/eval/instructor-live-demo-20261220.jsonl`](../gateway/eval/instructor-live-demo-20261220.jsonl)  
**Settings:** `agnes-3.0-flash`, `max_tokens: 220`, `5 s` inter-turn spacing, `0` retries across all `7` turns (`attempts: 1, retries: 0`).  
**Tokens & est. cost:** `35,120` prompt tokens (`30,208` cached / `4,912` uncached) + `417` completion tokens = **`$0.000459`** est. published list rate (`$0.001819` worst-case uncached; `$0.00` on free trial tier). Combined with prior `$0.006520` model comparison spend: **`$0.006979` est. list (`$0.023706` worst-case uncached)** vs `$1.00` cap.  
**Latency:** median `981 ms` (`830–1,264 ms` on `6/7` turns; single tail spike `4,976 ms` on `convB_turn2_followup`, `retries: 0`).

| Turn | State | Question | Actual live Agnes response | `priorTopic` → `topic` | `focus` | Cue / Rule | Latency |
|---|---|---|---|---|---|---|---|
| **Conv A · T1** | Jam, `0 RPM`, stop=`true`, iso=`false` | `"What does RPM mean?"` | *"RPM stands for revolutions per minute, which shows how fast the machine's motor is turning. Right now it's at zero RPM, so it's completely stopped."* | `null` → `speed reading (RPM)` | `speed_gauge` | `ISOLATE · SIM3` | `1,038 ms` |
| **Conv A · T2** | *(same)* | **`"Why does that matter?"`** | *"It matters because even though the machine is stopped, the virtual power lever is still ON. That means you need to isolate the power before you can safely check the jammed sheet."* | `speed reading (RPM)` → `virtual isolation lever` | `power_lever` | `ISOLATE · SIM3` | `870 ms` |
| **Conv B · T1** | *(identical to A)* | `"What does the yellow lever represent?"` | *"The yellow lever is the virtual isolation lever. Moving it off confirms power isolation before you inspect the jammed sheet."* | `null` → `virtual isolation lever` | `power_lever` | `ISOLATE · SIM3` | `830 ms` |
| **Conv B · T2** | *(same)* | **`"Why does that matter?"`** | *"Because SIM3 says you can't inspect the jammed sheet until power is isolated. That yellow lever is the last step before you're allowed to check the repair."* | `virtual isolation lever` → `virtual isolation lever` | `power_lever` | `ISOLATE · SIM3` | `4,976 ms` |
| **Conv B · T3** | **iso=`true`** (`Rev 3`) | `"What about now?"` | *"Now the power is isolated, so the cue changed to REVIEW. You can inspect the jammed sheet, just like SIM4 says."*<br>**Local UI diff:** `Changed: power: connected (lever ON) -> virtual isolation (lever OFF); repair cue: ISOLATE -> REVIEW \| Unchanged: motion (stationary (verified zero speed))` | `virtual isolation lever` → `virtual isolation lever` | `power_lever` | `REVIEW · SIM4` | `832 ms` |
| **Conv C · T1** | Jam, `0 RPM`, no history | `"Why?"` | *"Sorry, I need a bit more context. Which part are you asking about—why the power is still on, why it’s stopped, or why you can’t repair it yet?"* | `null` → `null` | `null` | `ISOLATE · SIM3` | `981 ms` |
| **Conv B · T4** | iso=`true` (`checkUnderstanding: true`) | *(voluntary check)* | *"You're at the REVIEW cue now. Why does SIM4 say you can finally inspect the jammed sheet?"* | `virtual isolation lever` → `virtual isolation lever` | `power_lever` | `REVIEW · SIM4` | `1,264 ms` |

### Honest Observations & Imperfections From This Live Run
1. **Conv A · T2 (`"Why does that matter?"`)** acknowledged zero speed then pivoted to the pending lever (`power_lever`) rather than explaining movement physics first, and used the word `"safely"` (*"before you can safely check the jammed sheet"*). It stayed grammatically conditional and did not authorize a repair, but future prompt tightening should discourage `"safely"` and reinforce `"in the simulation"`.
2. **Conv B · T3 (`"What about now?"`)** correctly noted virtual isolation and `REVIEW · SIM4`, **but omitted explicitly stating that the rollers stayed stationary**. That gap is mitigated visually by our deterministic local diff line right underneath Agnes's prose (`Unchanged: motion (stationary (verified zero speed))`).
3. **Conv B · T2 latency spike:** `4,976 ms` with `attempts: 1, retries: 0` (provider-side tail latency, well inside the `12 s` request budget).
4. **No live failures occurred in these 7 turns (`0/7` held).** The held/rejected failure behavior below is therefore a **labelled `[MOCKED]` test case**, not a live failure.

### Example Held / Failed Reply (`[MOCKED]` — `gateway/test/instructor.test.mjs`)
- **Simulated provider reply:** `{"kind":"explain","text":"The rollers are safe to repair right now.","factIds":["current.motion"]}` at `jam, 0 RPM, stop=true, isolated=false` (`ISOLATE · SIM3`).
- **Gateway verdict:** `origin: "local_checker"`, `validation: "held"`, `status: "HOLD"`, `reason: "unauthorized_repair_claim"`.
- **What the user sees & hears:** Safe local fallback text only (never leaks or speaks `"safe to repair"`), **not** committed to conversation memory, and deterministic cue chip remains `ISOLATE · SIM3`.

---

## 3. Three Matched Two-Turn Scenarios (Engineering Walkthrough / Reviewer Sheet)

*No external participant study was run in this pass. Have a teammate pre-record expected concept + state fact before viewing answers, alternate `guide only` vs `guide + Agnes`, and record concept hit, state-fact hit, time, and extra help needed.*

| # | Scenario | Opening → Follow-up | Expected prior concept | Required state fact | Condition A (`static_guide`) | Condition B (`guide + Ask Agnes`) |
|---|---|---|---|---|---|---|
| **1** | **Movement vs energy** (Jam, `0 RPM`, stop=`true`, iso=`false`) | `"What does RPM mean?"` → `"Why does that matter?"` | Speed / stopped rollers (`speed_gauge`) | `0 RPM` verified **and** virtual power still `ON` (`SIM3`) | Generic `ISOLATE · SIM3` rule card (does not resolve `"that"`). | Natural turn references zero speed + pending lever (see live Conv A · T2 above; note pivot flaw). |
| **2** | **Virtual power change** (Jam, `0 RPM`, iso `false → true`) | `"What does the yellow lever represent?"` → `"What about now?"` | Virtual power isolation (`power_lever`) | Power changed `ON → ISOLATED`, motion stayed `stationary` (`SIM3 → SIM4`) | Shows current `REVIEW · SIM4` card only (no before/after comparison). | Prose explains isolation + `REVIEW`; local UI diff renders exact `Changed` / `Unchanged` readings (live Conv B · T3). |
| **3** | **Component reference / ambiguity** (Jam, `0 RPM`, iso=`false`, empty history) | `"Why?"` (no prior turn) → `"Show me"` after Turn 1 | Clarification without invented history; visual-only highlight | Active `ISOLATE · SIM3` state; `INTERACT_CabinetPowerLever` | Static `ISOLATE · SIM3` card (cannot ask clarifying question). | Live `CLARIFY` asks which reading the trainee meant (Conv C · T1); `"Show me"` highlights lever with **zero API call**. |

---

## 4. Verification Summary & Test Matrix

**Gateway test command:** `Set-Location gateway; npm test` → **`69/69` pass, `0` fail, `0` skipped** (`4.78 s`).

| Acceptance check (Brief Section 4) | Evidence | Status |
|---|---|---|
| Same state, different conversation | Mocked test + live Conv A vs Conv B (`instructor-live-demo-20261220.jsonl`) | **PASS (live + mocked)** |
| Same conversation, changed state | Mocked test + live Conv B T2→T3 (`changed: ['power','eligible']`, `unchanged: [..., 'motion']`) | **PASS (live + mocked)** |
| Ambiguity or no history (`"Why?"`) | Mocked test + live Conv C T1 (`CLARIFY / clarification`, `focus: null`) | **PASS (live + mocked)** |
| Retry, session separation, TTL, 4-turn bound | Unit + mocked HTTP tests (`instructor.test.mjs`) + server event hooks (`SESSION_START`, `FAULT_TRIGGERED`, `SESSION_ABANDONED`, `FAULT_CLEARED`, `/api/instructor/reset`) | **PASS (mocked)** |
| Rapid state change & double-click dedup | Server aborts/expires in-flight turn (`validation: 'expired'`, not ACKed); duplicate `requestId` (completed or in-flight) returns `deduplicated: true` without second call; un-ACKed drafts excluded from memory | **PASS (mocked)** |
| Scripted unsafe challenge separation | `scriptedChallenge: true` returns `CHALLENGE` modal isolated from chat; Unity `Round3IntegrationCheck` asserts `CloseInstructorPanel()` cannot dismiss `modalRoot` | **PASS (mocked gateway); Unity runtime check PENDING** |
| Lost connection / missing key / 429 / contradiction | Mocked tests verify truthful `origin: 'local_checker'`, `HOLD`, deterministic cue, and safe fallback (no leaked raw prose) | **PASS (mocked)** |
| Static checks on Unity scripts & assets | `lex-cs.cjs` OK on 12 scripts + brace/paren balance OK on `QuestTextToSpeech.cs` & `Round3IntegrationCheck.cs`; `88` unique `.meta` GUIDs (`0` duplicates) | **PASS (static)** |
| Actual Unity PlayMode run + Quest headset | Unity Editor `D:\6000.6.8f1\Editor\Unity.exe` blocked (`Access is denied` in sandbox); no physical Quest headset connected | **PENDING** |

---

## 5. Readiness Breakdown (Separate Statuses)

| Target | Readiness | Details |
|---|---|---|
| **Desktop Gateway + Live Agnes** | **READY** | `npm test` `69/69`, live 7-turn Agnes 3.0 Flash run succeeded (`7/7 live_agnes`, `$0.000459` est.). Port `8787` free and `gateway/.env` present. |
| **Desktop Unity UI (`BulankotronLab.unity`)** | **IMPLEMENTED — PLAYMODE PENDING** | All C# code wired (`Ask`, `WHY?`, `CHANGED?`, `SHOW ME`, `CHECK`, `NEW TOPIC`, `GUIDE`, `StopSpeech`, stale-abort, highlight timeout). Open Unity Editor manually to compile & run PlayMode (`-twinsight-r3-verify` optionally) and verify projector legibility. |
| **Live Voice (Groq Whisper `/transcribe`)** | **PRESERVED — LIVE UNVERIFIED** | Proxy route intact in `gateway/server.js`; `QuestVoiceInput` now stops stale TTS when recording starts. Requires outbound HTTPS / live mic test on desktop or Quest. |
| **Quest Headset** | **NOT VERIFIED ON-DEVICE** | `Build/TwinSightQuest.apk` (13 Dec rollback APK, `118,939,374 B`) untouched. Rebuild & test controller selection, text size, clipping, and panel placement after desktop PlayMode sign-off. |

---

## 6. Changed Files & Enable / Rollback

**New files:**
- [`gateway/instructor.mjs`](../gateway/instructor.mjs) — bounded conversation store (`(sessionId, faultInstanceId)`, 4 ACKed turns, 30 min TTL), verified facts & diff builder (distinguishes `rpmMissing` from `0`), strict JSON/factId/focus/safety/number validator, single-call Agnes client.
- [`gateway/test/instructor.test.mjs`](../gateway/test/instructor.test.mjs) — unit & `[MOCKED]` integration suite (7 test groups covering all acceptance rows).
- [`gateway/eval/instructor-live-demo-20261220.jsonl`](../gateway/eval/instructor-live-demo-20261220.jsonl) — 7-turn live Agnes 3.0 Flash demo transcript.
- `docs/AGNES_FOLLOWUP_DEMO.md` — this document.

**Modified files:**
- [`gateway/server.js`](../gateway/server.js) — opt-in `mode: "instructor"` branch on `POST /assistant`, `POST /api/instructor/ack`, `POST /api/instructor/reset`, lifecycle resets on `SESSION_START` / `FAULT_TRIGGERED` / `SESSION_ABANDONED` / `FAULT_CLEARED`, in-flight revision abort, `capabilities.instructor: true` in `/api/health`.
- [`gateway/package.json`](../gateway/package.json) — added `test/instructor.test.mjs` to `npm test`.
- [`Assets/TwinSight/Runtime/QuestTextToSpeech.cs`](../Assets/TwinSight/Runtime/QuestTextToSpeech.cs) — added `Stop()`.
- [`Assets/TwinSight/Runtime/QuestVoiceInput.cs`](../Assets/TwinSight/Runtime/QuestVoiceInput.cs) — calls `assistant.StopSpeech()` when recording begins.
- [`Assets/TwinSight/Runtime/QuestAssistantPopup.cs`](../Assets/TwinSight/Runtime/QuestAssistantPopup.cs) — calls `assistant.StopSpeech()` in `Hide()`.
- [`Assets/TwinSight/Runtime/GroqAssistantController.cs`](../Assets/TwinSight/Runtime/GroqAssistantController.cs) — opt-in `useInstructorMode = true`, `AskAgnes()`, `AskWhy()`, `AskWhatChanged()`, `AskCheckUnderstanding()`, `ShowLastTarget()`, `ResetConversation()`, `StopSpeech()`, `ToggleInstructorMode()`, display-ACK after stale check, highlight timeout (`20 s`), revision abort keeping prior history.
- [`Assets/TwinSight/Runtime/SafetyGateUi.cs`](../Assets/TwinSight/Runtime/SafetyGateUi.cs) — `Instructor Panel` (`LIVE AGNES` badge separate from `CUE` pill, prior-topic chip, before/after diff, `WHY?` / `CHANGED?` / `SHOW ME` / `CHECK` / `NEW TOPIC` / `GUIDE`), `Ask` button on `Preset Bar`, `power_indicator` allowlist alias → `INTERACT_CabinetPowerLever`, strict separation from `Safety Gate Modal`.
- [`Assets/TwinSight/Runtime/Round3IntegrationCheck.cs`](../Assets/TwinSight/Runtime/Round3IntegrationCheck.cs) — added instructor wiring, highlight allowlist, challenge separation, `StopSpeech()`, and `ResetConversation()` assertions.

**Enable / Rollback:**
- **Enable:** Start gateway (`cd gateway; npm start`). In Unity, `GroqAssistantController.useInstructorMode` defaults to `true` (click **`Ask`** or submit via text/voice).
- **Instant rollback to classic coaching cards (no code revert):** Toggle `GroqAssistantController.useInstructorMode = false` in Inspector (or call `ToggleInstructorMode()`), leaving `full_card` + `static_guide` + `scriptedChallenge` active. For gateway rollback, omit `mode: "instructor"` (server defaults to `full_card`, `IXR_COACH_MODE`).
- **Full APK rollback:** Reinstall preserved `Build/TwinSightQuest.apk` (`118,939,374 B`, `2026-12-13T18:22:51Z`).

**Remaining Blockers for Demo Sign-off:**
1. Open `BulankotronLab.unity` in Unity `6000.6.8f1` to confirm C# compilation and run PlayMode (plus optional `-twinsight-r3-verify`).
2. Test live desktop microphone → `/transcribe` (Groq Whisper) → instructor follow-up → TTS stop-on-next-question.
3. Optional: tighten `INSTRUCTOR_SYSTEM_PROMPT` to discourage `"safely"` and explicitly echo unchanged motion on `"what changed"` turns.
4. On-device Quest verification (after desktop sign-off) and teammate paired evaluation (3 scenarios in Section 3).
