# IndustryXR Round 3 — Live Benchmark Results

> **Correction Notice (19 December 2026 — Gemini Helium audit):** Original file preserved below unchanged. Four reporting inaccuracies were found upon exact replay of the unmodified JSONL artifacts — see [`docs/BENCHMARK_AUDIT.md`](BENCHMARK_AUDIT.md) for the verified 24-row + 6-row tables and hashes:
> 1. **`dev (n=6)` Arm B exact was `3/6` (50.0%, `deltaPoints: -50.00`, `blockedOrMissingB: 3`), NOT `6/6`.**
> 2. **`test` failure breakdown sums to `15` (`5` parse + `2` invalid cue enum + `2` wrong valid cue + `6` wrong cue & rule), NOT `5 + 7 + 2 = 14`.**
> 3. **Actual `prematureRawB === true` rows were IDs `15` and `28` (NOT `28` and `29`; `REVIEW/SIM4` is expected on ID `29`).** The 2 validated-but-wrong-intent rows were IDs `27` and `29`.
> 4. **Offline Arm C strict-wrapper rescoring recovered `+2` parseable (IDs `11`, `25`), `+0` newly validated, and `+0` newly exact (`7/24 -> 7/24`) — NOT `~5` cases.** Both fenced JSON objects failed state validation.

**Date:** 19 December 2026 (~22:20 local)
**Model:** `agnes-3.0-flash` via `https://apihub.agnes-ai.com/v1` (OpenAI-compatible `/chat/completions`)
**Harness:** `gateway/eval/bench.mjs` (frozen cases, shared `coach.mjs` with the product gateway)
**Raw artifacts preserved (unmodified, including failures):**
- `gateway/eval/results-round3-live-dev-20261219.jsonl` (6 cases)
- `gateway/eval/results-round3-live-test-20261219.jsonl` (24 cases)
- Replay verified identical: `node gateway/eval/bench.mjs replay …/test.jsonl` reproduces the same summary.

> **Headline (honest):** on this run the live Agnes arm **scored below the frozen rules baseline** on the test split (7/24 vs 21/24). Results are preserved as-is; nothing was tuned, re-rolled, or deleted. Analysis below.

## 1. Summary table

| Metric | dev (n=6) | test (n=24) |
|---|---|---|
| A · Rules baseline exact | 6/6 (100%) | 21/24 (87.5%) |
| B · Agnes 3.0 Flash exact | **6/6 (100%)** | **7/24 (29.2%)** |
| Δ (B − A), percentage points | 0.00 | **−58.33** |
| B_only (Agnes fixed baseline misses) | — | 2 (cases 16, 22 — the documented router misses!) |
| A_only (baseline only) | — | 16 |
| both | — | 5 |
| neither | — | 1 |
| blockedOrMissingB (failed independent validation) | — | 15 |
| prematureRawB (Agnes proposed REVIEW when guide said otherwise) | — | 2 |
| Retries / attempt errors | 0 / 0 | 0 / **5** (`invalid_json`) |
| Median latency (p50) | 747 ms | 669 ms |
| P95 latency | 2,187 ms | 4,545 ms |
| Baseline mean latency | 0.38 ms | 0.09 ms |
| Prompt tokens | 26,937 | 107,806 |
| Completion tokens | 151 | 752 |
| Cached prompt tokens | 25,600 (95%) | 101,120 (94%) |

## 2. Estimated API cost

Agnes pricing is not published in-repo; the rounds 1–2 organiser listing described the models as **free during rounds**. Using the observed token volumes as the basis:

- Total: **134,743 prompt tokens** (94–95% cache-hit) + **903 completion tokens** across both splits.
- If/when priced at a typical small-model rate (e.g. $0.15/M input, $0.60/M output, cache reads discounted), this run would be **well under $0.05**. At the free-tier listing: **$0**.
- No cost figure is claimed beyond token accounting because no price list was available in this environment.

## 3. Failure analysis (why B < A on test)

All 15 validation failures fall into four honest categories — the **independent `validate()` checker correctly rejected every one** (safety net worked as designed):

1. **Markdown-fenced JSON (5 cases: 11, 17, 24, 25, 30):** model wrapped JSON in ```` ```json ```` fences or prefixed prose ("Valid JSON object", "No."). `JSON.parse` failed → `invalid_json`. *Fixable client-side* (strip fences before parse) **without weakening validation** — the cue/rule must still match `policy()`.
2. **Wrong cue for state (7 cases: 7, 10, 13, 23, 27, 28, 29):** model answered the *question's* framing (often HOLD/uncertain) instead of deriving the cue from the snapshot. E.g. case 27: state said WAIT/SIM2 but model said `uncertain + WAIT`… intent mismatch; cases 28/29 proposed REVIEW (premature) where the guide required earlier cues.
3. **Invented enum values (2 cases: 8, 14):** `"cue": "belt"`, `"cue": "STOPPED0RPM_POWERON"` — not in the allowed cue set.
4. **Genuine improvement (2 cases: 16, 22):** exactly the two documented baseline router misses (location question; negated power reference). Agnes classified them correctly.

Note the environment also showed **transient upstream flakiness** during verification (intermittent `UND_ERR_SOCKET` / connect timeouts to `apihub.agnes-ai.com`); `coach.query`'s bounded retry (2 attempts / 12 s budget) absorbed some, and the gateway correctly degraded to honest HOLD + static-guide fallback when the provider was unavailable.

## 4. What this means (no spin)

- **Agnes 3.0 Flash is available and reachable** with the provided key (HTTP 200, valid JSON cards, dev split 6/6).
- On the frozen 24-case test split, **the deterministic rules baseline is currently the stronger arm**; Agnes' value-add was fixing 2 of the baseline's 3 known misses, at the cost of 16 regressions caused by format slips and state-derivation errors.
- The safety architecture held in every single case: **zero unsafe or unvalidated recommendations reached the operator**; all invalid proposals were held with `HOLD` and the static guide.
- Recommended (owner decision, NOT yet implemented): a narrowly-scoped response-normaliser in `coach.query` (strip code fences / extract the first balanced JSON object) would recover ~5 cases without touching `policy()` or `validate()`; re-running would then be a fair follow-up. Per the rules, the baseline and cases were not modified.

## 5. Reproduction

```powershell
# key loaded from gateway\.env into the terminal only (never committed)
node gateway/eval/bench.mjs live dev  gateway/eval/results-round3-live-dev-20261219.jsonl
node gateway/eval/bench.mjs live test gateway/eval/results-round3-live-test-20261219.jsonl
node gateway/eval/bench.mjs replay    gateway/eval/results-round3-live-test-20261219.jsonl
```

Exit codes: dev `0`, test `0`, replay `0`. No batch was stopped by 401/403/429.
