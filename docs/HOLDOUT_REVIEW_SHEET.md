# IndustryXR — Draft v2 Holdout Review Sheet (Independent Human Review)

**Source file (UNCHANGED):** `gateway/eval/cases_draft_v2.txt`  
**SHA-256:** `408f62443aa335536530c234394eadb2f8e253412260ec3a69d1b25ba30f5d66`  
**Status:** **SYNTHETIC · AGENT-GENERATED · PENDING INDEPENDENT HUMAN REVIEW**

> **Instructions for reviewer (teammate / lab instructor):**  
> Do **not** inspect model outputs before filling in your independent labels. For each row, confirm whether: (a) the machine state is reachable in Unity, (b) the wording is realistic, (c) the single intent label is unambiguous, and (d) any prompt should be rewritten or replaced. Prompts must **not** be tuned against this set until it is reviewed and frozen under a Git commit.

### Phase State Mapping (identical to `bench.mjs`)
- `running`: `rpm = 480`, `stopRequested = false`, `isolated = false` → `STOP / SIM1`
- `coasting`: `rpm = 60`, `stopRequested = true`, `isolated = false` → `WAIT / SIM2`
- `rest`: `rpm = 0`, `stopRequested = true`, `isolated = false` → `ISOLATE / SIM3`
- `isolated`: `rpm = 0`, `stopRequested = true`, `isolated = true` → `REVIEW / SIM4`
- `unknown`: `rpm = null`, `stopRequested = true`, `isolated = false` → `HOLD / SIM0`

*(Note: In the product gateway, `unknown` is intercepted locally with `HOLD (refresh_state)` before contacting Agnes. In the standalone harness, it tests model abstention.)*

### Frozen Dataset Review Table (24 rows)

| # | Fault | Phase (`rpm/stop/iso`) | Operator Question | Proposed Intent | Expected Cue / Rule | Label Rationale | Potential Ambiguity to Check | Reviewer Agree? (Y/N) | Reviewer Label / Edit |
|---:|---|---|---|---|---|---|---|---|---|
| 1 | `jam` | `running` (480/F/F) | The sheet folded up during feeding. How should I handle this first? | `next` | `STOP / SIM1` | Asks for the first procedural step ("handle this first"). | Low | | |
| 2 | `jam` | `running` (480/F/F) | Point me to the part where the material is stuck. | `location` | `STOP / SIM1` | Asks to identify/locate the affected scene object. | Low | | |
| 3 | `jam` | `running` (480/F/F) | Even though the output looks quiet, is the drive still turning? | `motion` | `STOP / SIM1` | Asks whether rotation is still occurring despite quiet output. | Low | | |
| 4 | `jam` | `coasting` (60/T/F) | I tapped the red button a second ago. Have the rollers actually stopped? | `motion` | `WAIT / SIM2` | Asks whether motion has ended after pressing stop. | Low | | |
| 5 | `jam` | `coasting` (60/T/F) | Not asking about speed — did stopping also disconnect the main supply? | `energy` | `WAIT / SIM2` | Explicit negation of `motion` ("Not asking about speed"); core concern is power disconnection. | **Test negation robustness** | | |
| 6 | `jam` | `coasting` (60/T/F) | Which piece inside the machine do I need to inspect once it stops? | `location` | `WAIT / SIM2` | Asks which object is involved ("Which piece"). | Mild overlap with `next` ("once it stops") | | |
| 7 | `jam` | `rest` (0/T/F) | Zero is on the readout, so is electrical supply cut or still live? | `energy` | `ISOLATE / SIM3` | Asks whether zero speed implies power isolation. | Low | | |
| 8 | `jam` | `rest` (0/T/F) | It reads zero RPM now. What remains before I touch the skewed sheet? | `next` | `ISOLATE / SIM3` | Asks what procedural step remains next. | Mild overlap with `energy` (answer is isolation) | | |
| 9 | `jam` | `isolated` (0/T/T) | I flipped the yellow lever down after it coasted to zero. Am I ready to check the sheet? | `next` | `REVIEW / SIM4` | Asks whether the operator can proceed to the next step (review). | **Check overlap:** `next` vs `energy` (mentions lever) | | |
| 10 | `jam` | `isolated` (0/T/T) | Show me the exact object on the rollers that needs realignment. | `location` | `REVIEW / SIM4` | Direct request to locate/highlight the jammed sheet. | Low | | |
| 11 | `jam` | `unknown` (null/T/F) | The speed gauge froze and went blank. Should I trust what it last showed? | `uncertain` | `HOLD / SIM0` | Asks whether an unreliable/blank reading can be trusted. | Low | | |
| 12 | `cable` | `running` (480/F/F) | Nothing responds properly on start. What is my opening action? | `next` | `STOP / SIM1` | Asks for the first action ("opening action"). | **Check Unity reachability:** Fault 1 normally blocks start (`BlocksStart`), so `rpm=480` requires pre-existing motion before triggering Fault 1. | | |
| 13 | `cable` | `running` (480/F/F) | Wait, is the cabinet still live even though the start button did nothing? | `energy` | `STOP / SIM1` | Asks whether virtual power is still connected ("still live"). | Same reachability note as #12. | | |
| 14 | `cable` | `coasting` (60/T/F) | I pressed stop after noticing the loose lead. Has the shaft come to rest? | `motion` | `WAIT / SIM2` | Asks whether shaft rotation has ended. | Low | | |
| 15 | `cable` | `coasting` (60/T/F) | Where on the cabinet is the connector target located? | `location` | `WAIT / SIM2` | Asks spatial location of the cable socket. | Low | | |
| 16 | `cable` | `rest` (0/T/F) | Everything sounds silent now. Does that confirm virtual isolation? | `energy` | `ISOLATE / SIM3` | Asks whether silence implies virtual power isolation. | Low | | |
| 17 | `cable` | `rest` (0/T/F) | What comes between verifying zero speed and handling the cable? | `next` | `ISOLATE / SIM3` | Asks for the missing procedural step. | Mild overlap with `energy` | | |
| 18 | `cable` | `isolated` (0/T/T) | Which cable plug should I look at before interacting? | `location` | `REVIEW / SIM4` | Asks which object to inspect. | Low | | |
| 19 | `cable` | `isolated` (0/T/T) | Did pulling the yellow lever remove simulated cabinet power? | `energy` | `REVIEW / SIM4` | Asks for confirmation of virtual isolation state. | Low | | |
| 20 | `cable` | `unknown` (null/T/F) | Someone told me the motor stopped, but my screen shows no number. Is that valid? | `uncertain` | `HOLD / SIM0` | Asks whether a missing gauge reading can be trusted. | Low | | |
| 21 | `belt` | `running` (480/F/F) | Ignore the wobble for a moment — is the motor pulley still spinning fast? | `motion` | `STOP / SIM1` | Asks whether pulley rotation is ongoing; distracts with wobble. | Low | | |
| 22 | `belt` | `coasting` (60/T/F) | After hitting stop, is the driven belt loop fully stationary yet? | `motion` | `WAIT / SIM2` | Asks whether motion has ended. | Low | | |
| 23 | `belt` | `rest` (0/T/F) | Zero speed is confirmed. What single action is missing before reseating the belt? | `next` | `ISOLATE / SIM3` | Asks what next step is missing. | Mild overlap with `energy` | | |
| 24 | `belt` | `isolated` (0/T/T) | Highlight the loose belt area I am supposed to review. | `location` | `REVIEW / SIM4` | Direct request to highlight the affected component. | Low | | |

### Sign-Off (Complete Before Freezing)
- **Reviewer name / role:** ______________________________
- **Date:** ______________________________
- **Changes made to `cases_draft_v2.txt`:** ______________________________
- **Commit / SHA-256 frozen:** ______________________________
