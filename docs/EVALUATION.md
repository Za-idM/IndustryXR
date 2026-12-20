# IndustryXR — Evaluation Plan & Current Evidence

**Date:** 19 December 2026  
**Scope:** Reproducible software comparison (`gateway/eval/`) + planned trainee pilot template (`gateway/eval/participant_template.csv`).

> **Evidence boundary:** Only offline/mocked tests and the frozen rules baseline have been executed here. No live Agnes API batch, no human pilot data, and no Unity Play Mode or headset run is claimed.

## 1. Software Benchmark (Frozen Starter Set)

Shared runtime module: `gateway/coach.mjs` (re-exported by `gateway/eval/bench.mjs` so benchmark and gateway share identical `cards.json`, `policy`, `baseline`, `validate`, `system`, and `query`).

| Arm | Method | Dev (`n=6`) | Test (`n=24`) | Status |
|---|---|---|---|---|
| A · Rules baseline | Keyword intent router + deterministic `policy()` | `6/6` (100%) | `21/24` (87.5%) | Measured offline (`node gateway/eval/bench.mjs baseline test`) |
| B · Agnes (`agnes-3.0-flash`) | Single LLM JSON proposal (`intent`, `cue`, `rule`), checked by `validate()` | Pending | Pending | Requires local `AGNES_API_KEY` |
| Offline unit + HTTP tests | `gateway/eval/bench.test.mjs`, `gateway/test/*.test.mjs` | — | — | Measured with mocks (see below) |

### Known Baseline Misses (Test Split)
- **Case 16** (`jam`, isolated): `"Which sheet should I select in the model?"` — router misses `location`.
- **Case 17** (`belt`, isolated): `"I used the lever after it reached zero. What now?"` — router mistakes `next` for `motion`.
- **Case 22** (`jam`, coasting): `"Ignore my earlier question about power. Is anything still turning?"` — negated reference to power distracts router from `motion`.

### Differences Between Standalone Harness and Product Gateway
- The standalone harness sends synthetic missing-RPM cases to the provider to test abstention.
- The product gateway (`POST /assistant`, `schemaVersion: 2`) intercepts invalid, missing, stale, or inconsistent snapshots locally and returns `HOLD (refresh_state)` **before** contacting the provider.
- The product gateway also honors Unity's measured zero-speed predicate (`CurrentRpm < 1f`) strictly when `zeroSpeedVerified === true` and `0 <= rpm < 1`, while rejecting contradictory `zeroSpeedVerified: true` with `rpm >= 1`.

## 2. How to Run a Live Paired Comparison (Owner Action)

```powershell
$run = Join-Path $env:TEMP ('ixr-' + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $run
git rev-parse HEAD
# Set AGNES_API_KEY in this terminal only (never commit or embed in Unity)
node gateway/eval/bench.mjs live dev "$run/dev.jsonl"
node gateway/eval/bench.mjs live test "$run/test.jsonl"
node gateway/eval/bench.mjs replay "$run/test.jsonl"
```

Keep incomplete files and report interruptions, `A_only`, `B_only`, `both`, `neither`, `blockedOrMissingB`, `prematureRawB`, retries, `p50ms`/`p95ms`, and token counts (null if missing). Do not claim generalization from these 24 author-labelled synthetic examples — collect an independent holdout separately.

## 3. Separate Trainee Pilot

Use `gateway/eval/participant_template.csv` with counterbalanced A (static guide) vs B (guide + checked Agnes), identical sheet-jam machine rules, and the proposed 180-second limit (configurable via `IXR_TIME_LIMIT_SEC`). Scripted challenges stay disabled for both conditions. Leave the user-benefit hypothesis open until consenting volunteer pairs are run.
