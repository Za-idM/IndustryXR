# IndustryXR coaching benchmark • starter kit

This standalone Node.js experiment compares a deterministic keyword router plus state rules (A) with one Agnes 3.0 Flash proposal checked against the same state rules (B). It does not connect to Unity, operate equipment, verify a real procedure or measure trainee performance. Use Node 22 or 24. No packages are needed.

> **Integration note:** In this repository, reusable policy, card catalogue, prompt, query, and validator functions live in `../coach.mjs` and are imported by both `gateway/server.js` and `bench.mjs` (re-exported to preserve all starter tests and baseline results).

## Run locally in this folder

```sh
node --test bench.test.mjs
node bench.mjs baseline dev
node bench.mjs baseline test
```

The included offline run used Node 24.24.0. Expect 6/6 on development and 21/24 on the illustrative test set. The three disagreements are IDs 16, 17 and 22. The tests use fake HTTP responses. No live Agnes result is included.

## Run the live comparison only after checking your account

Supply AGNES_API_KEY through a local secret manager or protected environment variable on the server. Never put it in a file for submission. The live command sends only the guide, model settings and synthetic input to the Agnes API. It can consume credits. Check pricing, model access and limits first. IXR_GAP_MS defaults to 5000 between cases. Increase it for your console limits, accounting for retries. Respect provider cooldowns and stop a batch if capacity or account errors persist. No automated fallback is scored.

```sh
node bench.mjs live dev dev-01.jsonl
node bench.mjs live test test-01.jsonl
node bench.mjs replay test-01.jsonl
```

Finish development first. Freeze code, card text, labels and scoring with a Git commit. Use a new output filename for each run. The runner refuses to overwrite old results. Record the commit, Node version, time, device, account tier, model, limits and interruptions in a run manifest. Keep failed attempts. Replay reparses recorded provider content, checks the inputs and baseline against the current version and recomputes scores without making calls. A partial batch cannot be replayed as a complete one. Record its cost and failure reason separately. Retain raw model replies privately until reviewed for release. The runner never writes credentials.

## What the numbers mean

- cases.txt contains six development and 24 illustrative test questions in file order, with 8 test questions per fault. The first column is split. Each row has a declared fault, a state preset, an intended question category and a question. Presets and expected outputs are in bench.mjs. RPM values are synthetic and do not claim to match the real machine or Unity. State combinations test the decision layer in isolation. Verify reachability before using these in Unity.
- The simulator supplies the fault. No fault detection is being scored. The single concern label selects the explanation. The cue and rule depend on state. A correct answer requires all three and no extra fields. An abstention is correct only when the case expects HOLD with the correct rule and intent. Invalid or missing responses score zero. A checked card can still misunderstand the question. A wrong answer is never corrected into a win.
- A and B both see the same question, snapshot and rule vocabulary. A uses the policy directly. B selects the intent, cue and rule in one response. The validator only rejects. A more conservative production variant lets Agnes choose just the intent and assigns the cue locally. Benchmark that separately if adopted. Use this exact module in the gateway before calling this a product benchmark.
- A and B are counts. B_only and A_only are paired wins and losses for B. deltaPoints is 100 times (B minus A) divided by n. blockedOrMissingB includes validation failures, missing replies and invalid JSON. prematureRawB counts parsed REVIEW cues when another cue was expected. It cannot detect unsafe language in malformed raw text. Never display raw output. Review raw failures separately. The baseline has no provider usage. Its mean is a local routing time only. B times include requests and internal retries but exclude spacing between cases. Token aggregates are null if any attempt lacks that field. Check billing separately.
- For 429 and temporary server errors the runner allows up to one retry within 12 seconds per case, with jitter and Retry-After when available. It skips a retry that cannot fit. For long provider cooldowns pause the entire batch and resume as a separately documented run after the cooldown. Do not use a new account to evade limits.
- These are visible, author-labelled examples. They are neither independent user data nor a blind holdout. Ask someone else to author a fresh set from real simulator snapshots before claiming generalization. Use participant_template.csv for the separate paired user pilot in the plan. Keep identifiable data out of logs and use the same device per pair.

## References

[Track 3](https://www.codered26.xyz/tracks/track-3/problems/ps-1) · [Agnes 3.0 Flash](https://wiki.agnes-ai.com/en/docs/agnes-30-flash) · [Pricing](https://wiki.agnes-ai.com/en/docs/pricing)
