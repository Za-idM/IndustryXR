# IndustryXR — Coaching Experiment Design (Arms A–D)

**Status:** Live comparison completed for **Agnes 2.5 Flash vs 3.0 Flash** across full-card and Arm D (`intent-v1`) on the frozen regression set (`cases.txt`) — see [`MODEL_COMPARISON_25_VS_30.md`](MODEL_COMPARISON_25_VS_30.md). Production default remains **`full_card` (unchanged)**. Holdout review sheet ready at [`HOLDOUT_REVIEW_SHEET.md`](HOLDOUT_REVIEW_SHEET.md).

---

## 1. Experiment Matrix

| Arm | Intent selection | Cue & exercise rule | Parser | Product default? |
|---|---|---|---|---|
| **A** | Frozen keyword router (`baseline`) | Deterministic `policy()` | N/A | Static guide fallback |
| **B** | Agnes (`full-card-v1`) | Agnes proposal checked by `validate()` | `plain-json-v1` (`JSON.parse`) | **Yes (current default, unchanged)** |
| **C** | Agnes (`full-card-v1`) | Agnes proposal checked by `validate()` | `strict-wrapper-v1` | Opt-in (`IXR_PARSER_MODE=strict-wrapper-v1`) |
| **D** | Agnes (`intent-v1`, `{"intent":"..."}` only) | Local deterministic `policy()` | `strict-wrapper-v1` | Opt-in (`IXR_COACH_MODE=intent_only`) |

All arms preserve identical `cards.json` rules (`v1`), freshness/revision checks, human decision UI, and Unity interlock enforcement. In **Arm D**, the gateway envelope keeps provenance explicit:
- `origin: "live_agnes"`
- `coachMode: "intent_only"`
- `promptVersion: "intent-v1"`
- `parserVersion: "strict-wrapper-v1"`
- `intentSource: "live_agnes"`
- `cueSource: "deterministic_policy"`

Invalid or malformed Arm D outputs return `HOLD (unverified/invalid_json)` and count as **model misses** even if the static-guide fallback helps the trainee.

> **Important distinction:** In the product gateway (`POST /assistant` v2), missing/contradictory RPM returns local `HOLD (refresh_state)` **before** contacting Agnes. The standalone benchmark sends synthetic `unknown` (`rpm: null`) cases to test model abstention — report those separately.

---

## 2. Offline Parser & Unit Verification

```powershell
# All 5 offline test suites (incl. Arm C strict wrapper + duplicate keys + Arm D mocked HTTP)
cd gateway
npm test

# Re-verify historical Arm B replay (unchanged)
node eval/bench.mjs replay eval/results-round3-live-dev-20261219.jsonl
node eval/bench.mjs replay eval/results-round3-live-test-20261219.jsonl

# Offline Arm C rescoring of preserved Arm B JSONL (zero API calls)
node eval/bench.mjs replay-c eval/results-round3-live-dev-20261219.jsonl
node eval/bench.mjs replay-c eval/results-round3-live-test-20261219.jsonl

# Machine-readable audit output (redacts raw prose)
node eval/bench.mjs audit eval/results-round3-live-test-20261219.jsonl
```

---

## 3. Draft Evaluation Set (`cases_draft_v2.txt`)

- `gateway/eval/cases.txt` (6 dev + 24 test) is **frozen** and should now be treated as a **regression set** since its failure modes have been inspected.
- [`gateway/eval/cases_draft_v2.txt`](../gateway/eval/cases_draft_v2.txt) contains 24 fresh indirect/negated/ambiguous questions across `jam`, `cable`, and `belt`.
- **Warning:** `cases_draft_v2.txt` is **synthetic and agent-generated — NOT an independent holdout**. Have another teammate review, edit, and freeze it before making generalization claims.
- Frozen baseline score on `cases_draft_v2.txt`: **`14/24` (58.3%)** (SHA-256 `408f62443aa335536530c234394eadb2f8e253412260ec3a69d1b25ba30f5d66`).

---

## 4. Approved Live Run Commands (Do NOT Run Without Budget Confirmation)

Use fresh private filenames outside Git (never overwrite old runs). Load `gateway/.env` explicitly because benchmark CLI scripts do not inherit `start-with-env.mjs`:

```powershell
$run = Join-Path $env:TEMP ('ixr-exp-' + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Path $run

# Arm D on frozen regression set (dev first, inspect before test!)
node --env-file=gateway/.env gateway/eval/bench.mjs live-d dev  "$run/armD-dev.jsonl"
node --env-file=gateway/.env gateway/eval/bench.mjs live-d test "$run/armD-test.jsonl"
node gateway/eval/bench.mjs replay-d "$run/armD-test.jsonl"

# Arm D on teammate-reviewed frozen holdout (after human review of cases_draft_v2.txt)
node --env-file=gateway/.env gateway/eval/bench.mjs live-d test "$run/armD-holdout.jsonl" --cases=gateway/eval/cases_draft_v2.txt
node gateway/eval/bench.mjs replay-d "$run/armD-holdout.jsonl" --cases=gateway/eval/cases_draft_v2.txt

# Optional Arm C fresh live run (only if specifically comparing parser live)
# node --env-file=gateway/.env gateway/eval/bench.mjs live-c test "$run/armC-test.jsonl"
```

Note on cost: the preserved Round 3 live runs consumed ~**4,490 prompt tokens/call** (94–95% cached) due to endpoint-side framing overhead. Confirm remaining account credits/tier before running batches.

---

## 5. Recommendation for Default Coach

**Keep `IXR_COACH_MODE=full_card` (current default) unchanged for now**, while keeping `intent_only` (Arm D) ready behind the env flag:
1. Offline Arm C rescoring proved wrapper stripping alone gains **`+0` exact matches** on the 24-case regression set (`7/24 -> 7/24`). Do **not** pitch a parser fix as fixing Agnes accuracy.
2. The main opportunity is **Arm D (intent-only Agnes + deterministic `policy()`)**, supported only as an *exploratory hypothesis* (`16/24` intents extracted from C's parsed outputs vs `7/24` full cards).
3. Only switch the default to `IXR_COACH_MODE=intent_only` **after** a genuine fresh live Arm D run beats both B and A cleanly on a reviewed holdout, with acceptable latency and invalid-output rate.
