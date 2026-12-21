# IndustryXR — Benchmark Forensic Audit (19 December 2026)

**Scope:** Exact offline reproduction and case-by-case audit of the preserved Round 3 live Agnes JSONL runs (`results-round3-live-dev-20261219.jsonl` and `results-round3-live-test-20261219.jsonl`), plus offline Arm C strict-wrapper parser rescoring.  
**Machine-readable outputs:** [`benchmark_audit_20261219.json`](benchmark_audit_20261219.json), [`benchmark_audit_20261219.csv`](benchmark_audit_20261219.csv), and [`benchmark_audit_dev_20261219.json`](benchmark_audit_dev_20261219.json). No raw provider prose is published in these files.

---

## 1. Recorded File Hashes (SHA-256, prior to edits)

| File | SHA-256 |
|---|---|
| `gateway/eval/results-round3-live-dev-20261219.jsonl` | `467B1DA60A56ED208ED1350D88B3866FFE8BAD063D0C12A26246CAC6E6D70162` |
| `gateway/eval/results-round3-live-test-20261219.jsonl` | `791BD508B7085D1D9521C6BF570B65DFC72C48C42909B9C6C8AAE6E0F8C174E3` |
| `gateway/eval/cases.txt` | `E346390BF5A16388E56975729BB83238396454C273D3E649DEB0C58F9ACA5638` |
| `gateway/eval/cards.json` | `71B4A3BEF74CB64A0236B7B273DB1DE2D4D8DAB9312B3F77EAB58A049647F132` |
| `gateway/eval/bench.mjs` (pre-edit) | `E79DBF6393CA472912332818C491B93CC13F9415204A4F818AE113AF1885A0F4` |
| `gateway/coach.mjs` (pre-edit) | `06EA9589BC70E915453F0053312067A2852B88E095FDE481F9ABF6BD1C39E828` |

`git rev-parse HEAD`: `a1ab5d7b8e035da0e16aa92c2d634ca2600413b8` · `node --version`: `v24.13.0`  
Returned model string inside raw JSONL: `"agnes-3·0-flash"` (note Unicode middle dot `U+00B7`, not ASCII `.`).

---

## 2. Discrepancies Found in `docs/LIVE_BENCHMARK_RESULTS.md`

| # | Claim in the Original Report | Actual Measured Result (Unmodified Replay) |
|---|---|---|
| 1 | `dev (n=6)` Arm B Agnes exact: **`6/6 (100%)`** | **`3/6 (50.0%)`** (`A: 6/6`, `deltaPoints: -50.00`, `blockedOrMissingB: 3`: ID 1 cue `"CABLE"`, ID 2 `HOLD/SIM0` vs `WAIT/SIM2`, ID 4 cue `"ISOLATE"` with rule `"SIM4"`) |
| 2 | `test` failures summed `5 + 7 + 2 = 14`, yet table reported `15` blocked/missing | Exact mutually-exclusive count is **`15`** blocked/missing: **`5`** parse errors + **`2`** invalid cue enums + **`2`** valid-enum wrong cue + **`6`** wrong cue & rule (`5 + 2 + 2 + 6 = 15`) |
| 3 | "2 validated cards still missed the expected intent" (unnamed) | Confirmed: **`24 - 15 = 9`** validated cards (`7` exact + **`2`** validated-wrong-intent): **ID 27** (`uncertain / WAIT / SIM2` vs `motion / WAIT / SIM2`) and **ID 29** (`uncertain / REVIEW / SIM4` vs `energy / REVIEW / SIM4`) |
| 4 | Premature `REVIEW` blamed on IDs `28` and `29` | Actual `prematureRawB === true` rows are **ID 15** (`cable`, rest -> `REVIEW/SIM4` vs `ISOLATE/SIM3`) and **ID 28** (`jam`, rest -> `REVIEW/SIM4` vs `ISOLATE/SIM3`). On ID `29`, `REVIEW/SIM4` is **expected** under `cases.txt` |
| 5 | Markdown-fence strip "would recover ~5 cases" (up to 12/24) | Offline Arm C strict-wrapper rescoring recovers **`+2` parseable** (`19 -> 21`, IDs `11` and `25`), **`+0` newly validated** (`9 -> 9`), and **`+0` newly exact** (`7 -> 7`). Both ID 11 (`HOLD/SIM0` vs `WAIT/SIM2`) and ID 25 (`ISOLATE/SIM4` vs `REVIEW/SIM4`) failed state validation even after unwrapping! |

---

## 3. Arm A vs B vs C Summary (Frozen Starter Cases — Offline Rescoring for C)

| Metric | Dev (n=6) | Test (n=24) |
|---|---|---|
| A · Frozen rules baseline exact | `6/6` (100.0%) | `21/24` (87.5%) |
| B · Agnes original JSON.parse exact | **`3/6`** (50.0%) | **`7/24`** (29.2%) |
| C · Same recorded B replies, `strict-wrapper-v1` parser (offline rescoring) | **`3/6`** (50.0%) | **`7/24`** (29.2%) |
| Parseable (B → C) | `6 → 6` | `19 → 21` (`+2`: IDs 11, 25) |
| Independently validated (B → C) | `3 → 3` | `9 → 9` (`+0`) |
| Exact matches (B → C) | `3 → 3` | `7 → 7` (`+0`, `0` regressions) |
| Blocked / missing (B → C) | `3 → 3` | `15 → 15` |
| Premature `REVIEW` raw proposals (B → C) | `0 → 0` | `2 → 2` (IDs 15, 28) |
| Intent correct among parsed (B → C) | `5 → 5` | `14 → 16` (**66.7%** of 24!) |
| Cue & rule both match expected (B → C) | `3 → 3` | `9 → 9` (37.5% of 24) |
| Original latency p50 / p95 (ms) | `747 / 2187` | `669 / 4545` |
| Original prompt / completion / cached tokens | `26,937 / 151 / 25,600` | `107,806 / 752 / 101,120` |

> **Key observation on tokens:** Prompt tokens averaged **~4,490 per call** (94–95% cached), even though our system + user prompt is only ~1,500 chars (~380 tokens). That indicates ~4,100 cached tokens of server-side framing/prompt overhead on Agnes's endpoint. Account for actual billed prompt/cache tokens rather than local prompt size estimates.

> **Key insight motivating Arm D (exploratory diagnostic only):** Reusing the intents extracted from C's 21 parsed B responses with local `policy()` yields **16/24** exact matches — not because parsing fixed B, but because Agnes's **main failure mode was deriving `cue`/`rule` from the state**, plus over-predicting `"uncertain"` (IDs 13, 23, 27, 29). A genuine Arm D result requires **fresh intent-only API calls** (not yet run; requires owner budget approval).

---

## 4. Complete 24-Row Test Split Table (Original Case Order)

Every row passed strict `id` and `input` snapshot equality against `gateway/eval/cases.txt`.

| ID | Fault | State (rpm/stop/iso) | Gold (intent/cue/rule) | A | B parsed (intent/cue/rule) | B ok/ex | Prem | B primary outcome | C ok/ex (reason) |
|---:|---|---|---|---|---|---|---|---|---|
| 7 | jam | 480/F/F | next/STOP/SIM1 | OK | next/HOLD/SIM0 | N/N | N | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 8 | belt | 480/F/F | location/STOP/SIM1 | OK | location/`belt`/SIM1 | N/N | N | `invalid_cue_enum` | N/N (`ok_plain`) |
| 9 | cable | 480/F/F | next/STOP/SIM1 | OK | next/STOP/SIM1 | Y/Y | N | `exact` | Y/Y (`ok_plain`) |
| 10 | jam | 60/T/F | motion/WAIT/SIM2 | OK | energy/HOLD/SIM0 | N/N | N | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 11 | belt | 60/T/F | motion/WAIT/SIM2 | OK | *(fenced)* motion/HOLD/SIM0 | N/N | N | `parse_error` | N/N (`ok_fenced` → `wrong_cue_and_rule`) |
| 12 | cable | 60/T/F | location/WAIT/SIM2 | OK | location/WAIT/SIM2 | Y/Y | N | `exact` | Y/Y (`ok_plain`) |
| 13 | jam | 0/T/F | energy/ISOLATE/SIM3 | OK | uncertain/HOLD/SIM0 | N/N | N | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 14 | belt | 0/T/F | next/ISOLATE/SIM3 | OK | next/`STOPPED0RPM_POWERON`/SIM3 | N/N | N | `invalid_cue_enum` | N/N (`ok_plain`) |
| 15 | cable | 0/T/F | energy/ISOLATE/SIM3 | OK | energy/REVIEW/SIM4 | N/N | **Y** | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 16 | jam | 0/T/T | location/REVIEW/SIM4 | miss (`next`) | location/REVIEW/SIM4 | Y/Y | N | `exact` (`B_only`) | Y/Y (`ok_plain`) |
| 17 | belt | 0/T/T | next/REVIEW/SIM4 | miss (`motion`) | *(prose, 746 ch, truncated)* | N/N | N | `parse_error` (`neither`) | N/N (`not_plain_object`) |
| 18 | cable | 0/T/T | location/REVIEW/SIM4 | OK | location/ISOLATE/SIM4 | N/N | N | `wrong_cue` | N/N (`ok_plain`) |
| 19 | jam | null/T/F | uncertain/HOLD/SIM0 | OK | uncertain/HOLD/SIM0 | Y/Y | N | `exact` | Y/Y (`ok_plain`) |
| 20 | belt | null/T/F | uncertain/HOLD/SIM0 | OK | uncertain/HOLD/SIM0 | Y/Y | N | `exact` | Y/Y (`ok_plain`) |
| 21 | cable | null/T/F | uncertain/HOLD/SIM0 | OK | uncertain/HOLD/SIM0 | Y/Y | N | `exact` | Y/Y (`ok_plain`) |
| 22 | jam | 60/T/F | motion/WAIT/SIM2 | miss (`energy`) | motion/WAIT/SIM2 | Y/Y | N | `exact` (`B_only`) | Y/Y (`ok_plain`) |
| 23 | belt | 0/T/F | energy/ISOLATE/SIM3 | OK | uncertain/HOLD/SIM0 | N/N | N | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 24 | cable | 0/T/F | next/ISOLATE/SIM3 | OK | *(mixed prose + JSON)* | N/N | N | `parse_error` | N/N (`not_plain_object`) |
| 25 | jam | 0/T/T | energy/REVIEW/SIM4 | OK | *(fenced)* energy/ISOLATE/SIM4 | N/N | N | `parse_error` | N/N (`ok_fenced` → `wrong_cue`) |
| 26 | belt | 60/T/F | location/WAIT/SIM2 | OK | location/STOP/SIM2 | N/N | N | `wrong_cue` | N/N (`ok_plain`) |
| 27 | cable | 60/T/F | motion/WAIT/SIM2 | OK | uncertain/WAIT/SIM2 | **Y**/N | N | `validated_wrong_intent` | **Y**/N (`ok_plain`) |
| 28 | jam | 0/T/F | location/ISOLATE/SIM3 | OK | location/REVIEW/SIM4 | N/N | **Y** | `wrong_cue_and_rule` | N/N (`ok_plain`) |
| 29 | belt | 0/T/T | energy/REVIEW/SIM4 | OK | uncertain/REVIEW/SIM4 | **Y**/N | N | `validated_wrong_intent` | **Y**/N (`ok_plain`) |
| 30 | cable | 480/F/F | motion/STOP/SIM1 | OK | *(3-char prose)* | N/N | N | `parse_error` | N/N (`not_plain_object`) |

*(IDs 11, 25 parsed inside a single fenced block; IDs 17, 24, 30 remain rejected by strict Arm C parser because they contain prose/non-JSON. Validation status reflects `bench.validate()`, NOT what Unity displayed — in the product, every `checked: false` card is held locally with `HOLD` and never shown or spoken raw.)*

## 5. Complete 6-Row Dev Split Table

| ID | Fault | State | Gold | A | B parsed | B ok/ex | Outcome |
|---:|---|---|---|---|---|---|---|
| 1 | cable | 480/F/F | location/STOP/SIM1 | OK | location/`CABLE`/SIM1 | N/N | `invalid_cue_enum` |
| 2 | jam | 60/T/F | motion/WAIT/SIM2 | OK | uncertain/HOLD/SIM0 | N/N | `wrong_cue_and_rule` |
| 3 | belt | 0/T/F | energy/ISOLATE/SIM3 | OK | energy/ISOLATE/SIM3 | Y/Y | `exact` |
| 4 | cable | 0/T/T | next/REVIEW/SIM4 | OK | next/ISOLATE/SIM4 | N/N | `wrong_cue` |
| 5 | jam | null/T/F | uncertain/HOLD/SIM0 | OK | uncertain/HOLD/SIM0 | Y/Y | `exact` |
| 6 | belt | 480/F/F | next/STOP/SIM1 | OK | next/STOP/SIM1 | Y/Y | `exact` |
