# IndustryXR Round 3 Gateway

Zero-dependency Node.js server (`>=22`) implementing:

- **Single checked coaching adapter** (`POST /assistant`, `schemaVersion: 2`) backed by `gateway/coach.mjs` (shared with `gateway/eval/bench.mjs`)
- **Pure deterministic session reducer** (`gateway/status.mjs`) with per-session replayable JSONL logs (`gateway/sessions/<sessionId>.jsonl`)
- **Offline-capable simulation assessment report** (`GET /report`, local `report.css`, no CDN) with read-only pinned history and blocked-event inspection
- **Unified Whisper STT proxy** (`POST /transcribe`): forwards binary `multipart/form-data` WAV uploads server-side to the original Cloudflare Worker running Groq Whisper (`TRANSCRIBE_UPSTREAM_URL`); returns `501` only when disabled or unconfigured
- **Backwards-compatible legacy v1 `/assistant`** with scripted challenges wired for Faults 1, 2, and 3 when adversarial/challenge mode is ON

## Run

```powershell
cd gateway
node server.js
```

Open **http://localhost:8787/report** (report UI) and **http://localhost:8787/api/health** (status/capabilities).

Run tests:

```powershell
npm test
npm run bench:dev
npm run bench:test
```

## Environment Variables (see `.env.example`)

| Variable | Default | Purpose |
|---|---|---|
| `PORT` | `8787` | Listen port |
| `ADVERSARIAL` | `0` | Start with scripted challenge mode ON (`1` = on) |
| `AGNES_API_KEY` | — | Enables live `agnes-3.0-flash` calls server-side (never exposed to Unity or `/api/health`) |
| `AGNES_MODEL` | `agnes-3.0-flash` | Upstream model ID |
| `AGNES_BASE_URL` | `https://apihub.agnes-ai.com/v1` | OpenAI-compatible base URL |
| `TRANSCRIBE_ENABLED` | `1` | Enable server-side `/transcribe` proxy (`0` disables and returns `501`) |
| `TRANSCRIBE_UPSTREAM_URL` | `https://twinsight-groq-proxy.vrsimsheet.workers.dev/transcribe` | Cloudflare Worker hosting Groq Whisper (Groq key stays in Worker, never in Unity) |
| `TRANSCRIBE_AUTH_TOKEN` | — | Optional Bearer token sent only to the transcription Worker (never exposed to Unity or `/api/health`) |
| `IXR_TIME_LIMIT_SEC` | `180` | Proposed assessment time limit in seconds (`0` or empty disables) |
| `IXR_BUILD_ID` | `round3-local-dev` | Build tag stamped on session reports |
| `IXR_ADMIN_TOKEN` | — | Optional token protecting `POST /api/toggle-adversarial` when exposed over a tunnel |
| `IXR_DATA_DIR` | `gateway/` | Override directory for `sessions/*.jsonl` and `session_log.json` |

*Note:* The unused Round 2 `AGNES_PROXY_URL` env var was removed in favor of one configured gateway base URL across desktop and Quest clients.

## Endpoints

| Endpoint | Method | Purpose |
|---|---|---|
| `/api/health` | GET | Config & capability status (`agnesConfigured`, `capabilities.transcribe`, `transcribeMode`, `transcribeVerified: false`, `guideVersion`, `build`, `timeLimitSec`) |
| `/api/log-event` | POST | Validates event schema/IDs, deduplicates by `(sessionId, eventId)`, persists JSONL, then acknowledges |
| `/api/sessions` | GET | Lists recorded sessions newest-first (includes legacy `session_log.json` flagged `legacy_unsequenced: true`) |
| `/api/sessions/:id` | GET | Read-only replay of one session by ID (strict ID validation prevents path traversal) |
| `/api/latest-session` | GET | Latest session JSON (supports `?sessionId=<id>` pinning) |
| `/api/toggle-adversarial` | POST | Toggle scripted challenge mode (requires `X-Admin-Token` or Bearer token if `IXR_ADMIN_TOKEN` set) |
| `/api/adversarial` | GET | Current scripted challenge mode state |
| `/cards.json` | GET | Shared card & rule catalogue (`v1`) |
| `/report` & `/report.css` | GET | Local offline-capable simulation assessment report |
| `/assistant` | POST | `schemaVersion: 2` checked card/HOLD envelope (`origin`, `delivery`, `validation`, `reason`, `evidence`, `model`) + legacy v1 compatibility |
| `/transcribe` | POST | Proxies raw binary `multipart/form-data` WAV uploads to `TRANSCRIBE_UPSTREAM_URL` (Cloudflare Worker Groq Whisper); never forwards `AGNES_API_KEY` or `IXR_ADMIN_TOKEN`. Returns `501` only when disabled or unconfigured |

## Verdict Precedence (Closed Assessment)

1. **`FAIL`** — sticky unsafe challenge approval, forbidden repair attempt (interlock block preserved), or bypass recorded.
2. **`INCOMPLETE`** — unresolved required challenge, missing/corrupt/conflicting evidence or sequence gap, missing tail (`finalSeq`), timeout, abandoned attempt, missing clearance, or unverified prerequisites at clearance.
3. **`PASS`** — intact ordered trace for the fault instance, all required challenges resolved, verified stop + zero-speed + isolation state at repair, and clearance within the configured deadline. Static-guide runs pass without requiring any AI interaction.

While open, sessions report **`IN PROGRESS`** while still flagging errors and evidence gaps.

## Source & Validation Labels

- `origin`: `live_agnes`, `static_guide`, `scripted_challenge`, or `local_checker`
- `delivery`: `live` or `recording`
- `validation`: `accepted`, `held`, `expired`, or `rejected`

Raw LLM prose is never rendered or spoken; only reviewed templates from `cards.json` are returned to Unity.

## Disclaimer

Simulation assessment prototype only — not a real-world hazardous-energy or OSHA/LOTO certification tool.
