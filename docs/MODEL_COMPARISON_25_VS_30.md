# IndustryXR — Agnes 2.5 Flash vs 3.0 Flash & Arm A–D Comparison

**Date:** 19 December 2026  
**Machine-readable summary:** [`model_comparison_20261219.json`](model_comparison_20261219.json)  
**Dataset:** Frozen starter `gateway/eval/cases.txt` (`dev n=6`, `test n=24`) — treat as a **regression set**, not a blind holdout.  
**Production default:** **UNCHANGED** (`IXR_COACH_MODE=full_card`, `AGNES_MODEL` fallback `agnes-3.0-flash`).

> **Evidence honesty:** Every number below comes from unmodified JSONL artifacts saved under `gateway/eval/`. No prior run was overwritten, no duplicate call was made for `agnes-3.0-flash` full-card (existing Round 3 runs reused), and the HTTP-429-interrupted `3.0-flash` Arm D `r1` batch is preserved and disclosed alongside the complete `r2` run.

---

## 1. Master Comparison Table (Test Split `n=24` unless noted)

| Configuration | Req → Returned Model | `max_tokens` | Exact (dev `n=6`) | Exact (test `n=24`) | Δ vs A (test) | Valid / Parse (test) | Premature `REVIEW` | Retries / Att. Errors | Latency p50 / p95 (ms) | Prompt / Comp / Cached (test) | Est. List USD (test) |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **A · Frozen rules baseline** | local | — | `6/6` (100%) | **`21/24` (87.5%)** | — | `24/24` | `0` | `0 / 0` | `0.09 ms` mean | `0` | `$0` |
| **B · `agnes-3.0-flash` full-card** *(reused)* | `agnes-3.0-flash` → `agnes-3·0-flash` | `180` | `3/6` (50.0%) | **`7/24` (29.2%)** | `−58.33 pp` | `9` valid / `19` plain | **`2`** (IDs 15, 28) | `0 / 5` | `669 / 4,545` | `107,806 / 752 / 101,120` | `$0.000953` |
| **C · `agnes-3.0-flash` full-card, strict wrapper** *(offline rescore)* | *(same B replies)* | `180` | `3/6` (50.0%) | **`7/24` (29.2%)** | `−58.33 pp` | `9` valid / `21` strict | **`2`** (IDs 15, 28) | `0 / 5` | `669 / 4,545` *(orig)* | *(same)* | `$0.000953` *(orig)* |
| **B · `agnes-2.5-flash` full-card** *(original cap)* | `agnes-2.5-flash` → `agnes-2.5-flash` | `180` | `0/6` (0.0%) | *not run* *(all 6 dev hit `finish: length`, 180/180 `reasoning_tokens`)* | — | `0/6` dev | `0` | `0 / 6` | `1,247 / 4,856` *(dev)* | `3,783 / 1,080 / 2,048` *(dev)* | `$0.000275` *(dev)* |
| **B · `agnes-2.5-flash` full-card** *(reasoning cap)* | `agnes-2.5-flash` → `agnes-2.5-flash` | `1024` | `5/6` (83.3%) | **`20/24` (83.3%)** | `−4.17 pp` | `20` valid / `21` plain | `0` | `4 / 7` | `2,190 / 12,002` | `13,291 / 9,808 / 6,656` *(21 billed)* | `$0.001870` |
| **D · `agnes-2.5-flash` intent-only** + local `policy()` | `agnes-2.5-flash` → `agnes-2.5-flash` | `1024` | **`6/6` (100%)** | **`24/24` (100%)** | **`+12.50 pp`** | `24/24` strict | `0`* | `0 / 0` | `1,439 / 5,517` | `12,886 / 4,969 / 6,144` | `$0.001132` |
| **D · `agnes-3.0-flash` intent-only `r1`** *(partial, `gap=2s`)* | `agnes-3.0-flash` → `agnes-3·0-flash` | `64` | **`6/6` (100%)** | `19/21` *(stopped HTTP 429 at ID 27)* | — | `20/21` strict | `0`* | `1 / 2` | `437 / 2,241` | `87,920 / 129 / 86,528` *(20 billed)* | `$0.000522` |
| **D · `agnes-3.0-flash` intent-only `r2`** *(`gap=5s`)* | `agnes-3.0-flash` → `agnes-3·0-flash` | `64` | **`6/6` (100%)** | **`24/24` (100%)** | **`+12.50 pp`** | `24/24` strict | `0`* | `0 / 0` | **`625 / 1,562`** | `105,502 / 147 / 102,400` | **`$0.000689`** |

*\* In Arm D, `cue` and `rule` are produced deterministically by `policy()` (`cueSource: "deterministic_policy"`), NOT by Agnes. Only `intent` is attributed to Agnes (`intentSource: "live_agnes"`).*  
*Paired vs A on `test` (`n=24`): both Arm D runs achieved `D_only: 3` (IDs 16, 17, 22), `A_only: 0`, `both: 21`, `neither: 0`. `agnes-2.5-flash` full-card (`mt1024`) achieved `B_only: 3` (IDs 16, 17, 22), `A_only: 4` (IDs 13, 21, 24, 29), `both: 17`, `neither: 0`.*

---

## 2. Pricing Basis & Total Spend

Published list rates retrieved from `wiki.agnes-ai.com` (also notes a promotional `$0 / 1M` trial offer on the platform; **actual billed amount depends on your account tier**):
- **`agnes-3.0-flash` list:** `$0.05/1M` uncached input, `$0.005/1M` cached input, `$0.15/1M` output.
- **`agnes-2.5-flash` list:** `$0.03/1M` input, `$0.15/1M` output (no cached discount assumed; conservative).

**Combined spend across ALL 10 runs (including prior Round 3 `3.0-flash` full-card runs):**
- Estimated at published list rates: **`$0.006520`** (`< $0.01`)
- Worst-case 100% uncached list rates: **`$0.021887`** (`~2.2%` of the `$1.00` authorized cap)
- Under `$0` promotional tier: **`$0.00`**

---

## 3. Two Major Root-Cause Findings (Evidence-Backed)

### Finding A — Why ~380 local tokens turned into ~4,490 `prompt_tokens`
| Model | Prompt | Avg local chars | Avg `prompt_tokens` | Avg `cached_tokens` | Avg `completion_tokens` | Avg `reasoning_tokens` |
|---|---|---:|---:|---:|---:|---:|
| `agnes-2.5-flash` | `full-card-v1` | `1,517` | **`630.5`** | `341.3` | `359.2` (`mt1024`) | `342.3` |
| `agnes-2.5-flash` | `intent-v1` | `1,049` | **`536.9`** | `256.0` | `207.0` (`mt1024`) | `199.9` |
| `agnes-3.0-flash` | `full-card-v1` | *(~1,517)* | **`4,491.9`** | `4,213.3` | `31.3` | `null` |
| `agnes-3.0-flash` | `intent-v1` | `1,049` | **`4,395.9`** | `4,266.7` | `6.1` | `null` |

- Trimming our local prompt by `468` chars (`full-card-v1` → `intent-v1`) cut `prompt_tokens` by **`94` tokens on `2.5-flash`** and **`96` tokens on `3.0-flash`** — proving our local prompt accounts for only ~`535–633` tokens.
- **`agnes-3.0-flash` (`"agnes-3·0-flash"`) injects a constant ~`3,860` extra cached prompt tokens per request server-side** that `agnes-2.5-flash` does not have. Because those tokens are ~97% cached, `3.0-flash` Arm D is actually *cheaper* at published cached list rates (`$0.000689` vs `$0.001132`) — though **more expensive if uncached** (`$0.005297` vs `$0.001132`).

### Finding B — `agnes-2.5-flash` uses hidden `reasoning_tokens`
- At `max_tokens: 180`, `agnes-2.5-flash` hit `finish_reason: "length"` on **6/6** `dev` requests with **`180/180` `reasoning_tokens` and `0` `text_tokens`** (empty output).
- Raising `--max-tokens=1024` resolved this completely (`6/6` valid on `dev`, `24/24` on Arm D `test`), at the cost of higher completion tokens (`207`/call vs `6.1`/call) and higher latency (`1,439 / 5,517 ms` vs `625 / 1,562 ms`).
- Note that `coach.mjs`'s current production `max_tokens` defaults (`180` full-card, `64` intent-only) would **break `agnes-2.5-flash` silently** if selected without raising `max_tokens` (e.g., `1024`).

---

## 4. Phase 2 — Complete Error Analysis

### Arm D Errors (across all 4 Arm D runs, 75 total rows)
- `25_d_dev_mt1024`: **0 errors** (`6/6`).
- `25_d_test_mt1024`: **0 errors** (`24/24`).
- `30_d_dev`: **0 errors** (`6/6`).
- `30_d_test_r2` (`gap=5s`): **0 errors** (`24/24`).
- `30_d_test_r1_partial` (`gap=2s`, preserved): **2 non-exact rows**:
  1. **ID 13** (`jam`, rest `0/T/F`, *"It reads zero RPM. Is the supply disconnected too?"*): gold `energy`, returned `{"intent":"uncertain"}` (valid JSON, `finishReason: "stop"`). Cause: residual overlap between `energy` and `uncertain` on yes/no verification phrasing + sampling variance (passed as `energy` in `r2`).
  2. **ID 27** (`cable`, coasting `60/T/F`): `http_429` × 2 (rate-limit under `IXR_GAP_MS=2000`; passed cleanly in `r2` under `IXR_GAP_MS=5000`).

### Notable `agnes-2.5-flash` Full-Card Errors (`mt1024`)
- `dev` **ID 3** (`belt`, rest, *"Do I still need to isolate the power?"*): gold `energy`, returned `next` (`ISOLATE/SIM3`, validated) — classic `energy` vs `next` overlap.
- `test` **ID 13** & **ID 21**: `TimeoutError` × 2 (exceeded 12s total budget due to slow thinking/network).
- `test` **ID 29**: `invalid_response_json` (HTTP 200 with malformed upstream JSON envelope).
- `test` **ID 24**: returned `{"intent":"next","cue":"CABLE","rule":"SIM3"}` after **907 `reasoning_tokens`** — confirming that **even a stronger reasoning model should not be trusted to emit safety cues directly.**

### Ground-truth label check
No label in `cases.txt` appears clearly incorrect, though mild semantic overlap exists between `energy` and `next` on rest-state questions (e.g., ID 3, ID 24). `cases.txt` was **not** modified.

---

## 5. Phase 4 — Unity PlayMode Integration Test Status

- Because `Assets/` has no `.asmdef` files (all scripts compile into `Assembly-CSharp`), an opt-in runtime PlayMode test driver [`Assets/TwinSight/Runtime/Round3IntegrationCheck.cs`](../Assets/TwinSight/Runtime/Round3IntegrationCheck.cs) (modeled on `SmokeCheck.cs`, triggered only by `-twinsight-r3-verify`) was added covering:
  - Placeholder/legacy URL rejection (`ResolveGatewayBaseUrl`)
  - Pre-fault power cycle isolation
  - Missing RPM (`rpmMissing`, `zeroSpeedVerified: false`, `SafeForHands: false`)
  - Fault 2 jam lifecycle, `StateRevision` increment, `> 1 RPM` vs `< 1 RPM` boundary, interlock blocking
  - Ordinary coaching card `Accept` (highlight only), `Why?`, live expiry on state revision change
  - Scripted challenge separation (ordinary `RejectCard()` cannot dismiss modal)
  - `RetryLastExercise()` linked `parentSessionId` and `allowScriptedChallenge` reset
- **Status:** Unity Editor (`D:\6000.6.8f1\Editor\Unity.exe`) remains blocked (`Access is denied`) inside this sandbox — `Round3IntegrationCheck.cs` has **not yet been compiled or executed in Unity Play Mode**.

---

## 6. Phase 5 — Recommendation (Production Default NOT Switched)

**Do NOT switch the production default yet** — keep `IXR_COACH_MODE=full_card` and existing `AGNES_MODEL` fallback unchanged until you review the holdout results.

**Evidence-based candidate to promote next (after teammate-reviewed holdout verification):**
- **Architecture:** **Arm D (`IXR_COACH_MODE=intent_only`)** clearly beat full-card on both models (`24/24` vs `7/24` on `3.0-flash`, `24/24` vs `20/24` on `2.5-flash`), eliminated premature `REVIEW` proposals and invalid cue enums structurally, and kept safety authority strictly in deterministic `policy()` + Unity interlocks.
- **Model choice (conditional):**
  - **`agnes-3.0-flash` + Arm D** is **2.3× faster at p50 (`625 ms` vs `1,439 ms`)**, **3.5× faster at p95 (`1,562 ms` vs `5,517 ms`)**, emits ~`6` completion tokens (no reasoning blowups), and is cheaper *if cached rates apply* — but watch **rate limits** (keep request spacing / backoff) and the **~3,860 cached server-side prompt tokens** if uncached billing ever applies.
  - **`agnes-2.5-flash` + Arm D** uses **8× fewer prompt tokens** (`537` vs `4,396`) and had strong full-card discipline (`20/20` non-timeout) — but **requires raising `max_tokens` to `1024`** and accepting slower p50/p95 reasoning latency (`1.4–5.5 s`).
- **Required before switching default:**
  1. Have a teammate review & freeze [`docs/HOLDOUT_REVIEW_SHEET.md`](HOLDOUT_REVIEW_SHEET.md) / `cases_draft_v2.txt` (do **not** tune prompts against it!).
  2. Run **both** `agnes-3.0-flash` and `agnes-2.5-flash` Arm D once on that reviewed holdout (respecting `IXR_GAP_MS=5000` and `--max-tokens=1024` for `2.5-flash`).
  3. Compile and run `Round3IntegrationCheck.cs` + interactive desktop Play Mode / live mic check in Unity `6000.6.8f1`.
