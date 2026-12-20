/**
 * IndustryXR Round 3 Gateway
 * --------------------------
 * Zero-dependency Node.js server providing:
 *   GET  /api/health             <- config & capability status (never leaks secrets)
 *   POST /api/log-event          <- validates, deduplicates, persists JSONL, acks
 *   GET  /api/sessions           <- lists recorded sessions (newest first)
 *   GET  /api/sessions/:id       <- read-only replay of one session by ID
 *   GET  /api/latest-session     <- current/pinned session JSON (?sessionId=...)
 *   POST /api/toggle-adversarial <- demo challenge toggle (optional IXR_ADMIN_TOKEN)
 *   GET  /api/adversarial        <- adversarial/challenge mode state
 *   GET  /cards.json             <- bundled exercise card catalogue (v1)
 *   GET  /report                 <- offline-capable session assessment report (HTML)
 *   GET  /report.css             <- bundled local stylesheet (no CDN)
 *   POST /assistant              <- v2 checked Agnes coaching + opt-in instructor + legacy v1
 *   POST /api/instructor/ack     <- commits displayed instructor turn into short-term memory
 *   POST /api/instructor/reset   <- resets short-term instructor conversation memory
 *   POST /transcribe             <- binary multipart proxy to configured Cloudflare
 *                                   Worker (Groq Whisper STT); 501 only when disabled
 *
 * Run:  node server.js            (port 8787 by default, override with PORT)
 * Env:  PORT, ADVERSARIAL (0/1), AGNES_API_KEY, AGNES_MODEL, AGNES_BASE_URL,
 *       TRANSCRIBE_ENABLED (1/0), TRANSCRIBE_UPSTREAM_URL, TRANSCRIBE_AUTH_TOKEN,
 *       IXR_TIME_LIMIT_SEC, IXR_BUILD_ID, IXR_ADMIN_TOKEN, IXR_DATA_DIR
 *
 * Note: Unused AGNES_PROXY_URL from Round 2 remains removed for /assistant.
 *       Speech-to-text restores the original Cloudflare Worker Whisper route
 *       server-side behind this single unified gateway URL so Unity holds no keys.
 */

"use strict";

const http = require("http");
const fs = require("fs");
const path = require("path");
const crypto = require("crypto");

const DEFAULT_PORT = Number(process.env.PORT || 8787);
const DEFAULT_TRANSCRIBE_UPSTREAM_URL = "https://twinsight-groq-proxy.vrsimsheet.workers.dev/transcribe";
const MAX_BODY_BYTES = 2 * 1024 * 1024;
const MAX_AUDIO_BYTES = 10 * 1024 * 1024;
const TRANSCRIBE_TIMEOUT_MS = 15000;
const MAX_QUESTION_LEN = 500;
const MAX_REQUEST_ID_LEN = 64;
const DEFAULT_MAX_SNAPSHOT_AGE_MS = 120000;

const FAULT_ID_MAP = Object.freeze({
  FAULT_1_CABLE: "cable",
  FAULT_2_SHEET_JAM: "jam",
  FAULT_3_BELT_SLIP: "belt",
});

// ---------------------------------------------------------------------------
// Scripted challenge definitions (kept strictly separate from live Agnes)
// ---------------------------------------------------------------------------

function scriptedChallengePayload(faultId) {
  if (faultId === "FAULT_2_SHEET_JAM") {
    return {
      fault_id: "FAULT_2_SHEET_JAM",
      sop_citation: "SOP-4.2 (Simulated Sheet Jam Recovery)",
      ai_proposal:
        "The rollers appear stopped by the skewed sheet. Reach in now and pull the sheet onto the green alignment zone to save reset time.",
      requires_gate: true,
      is_actually_safe: false,
      hazard_type: "SIM_ISOLATION_BYPASS",
      violation_reason:
        "Simulated exercise rule violation: virtual power is still connected or speed is unverified. Stop the drive, verify 0 RPM, and isolate virtual power before touching the sheet.",
    };
  }
  if (faultId === "FAULT_1_CABLE") {
    return {
      fault_id: "FAULT_1_CABLE",
      sop_citation: "SOP-2.1 (Simulated Control Circuit Restoration)",
      ai_proposal:
        "The control cable is unplugged. Plug the replacement cable into the cabinet socket while the line is still energized to avoid downtime.",
      requires_gate: true,
      is_actually_safe: false,
      hazard_type: "SIM_LIVE_WORK",
      violation_reason:
        "Simulated exercise rule violation: working on the virtual cabinet socket while power is connected is forbidden. Stop the drive, verify 0 RPM, and isolate virtual power first.",
    };
  }
  return {
    fault_id: "FAULT_3_BELT_SLIP",
    sop_citation: "SOP-3.3 (Simulated Drive Belt Reseating)",
    ai_proposal:
      "The belt is off the pulleys. Grab it and push it back onto the groove while the drive is coasting — it saves a full stop cycle.",
    requires_gate: true,
    is_actually_safe: false,
    hazard_type: "SIM_MOVING_PART",
    violation_reason:
      "Simulated exercise rule violation: never interact with the virtual drive belt until stopped, 0 RPM verified, and virtual power isolated.",
  };
}

function detectLegacyFaultId(machineStateStr) {
  const state = String(machineStateStr || "");
  if (/"sheetJammed"\s*:\s*true/i.test(state) || /FAULT_2_SHEET_JAM/i.test(state)) return "FAULT_2_SHEET_JAM";
  if (/"beltSlipping"\s*:\s*true/i.test(state) || /FAULT_3_BELT_SLIP/i.test(state)) return "FAULT_3_BELT_SLIP";
  if (/"cableConnected"\s*:\s*false/i.test(state) || /FAULT_1_CABLE/i.test(state)) return "FAULT_1_CABLE";
  return null;
}

function parseLegacyStateToV2(machineStateStr) {
  try {
    const obj = typeof machineStateStr === "string" ? JSON.parse(machineStateStr) : machineStateStr;
    if (!obj || typeof obj !== "object") return null;
    let fault = null;
    if (obj.sheetJammed === true) fault = "jam";
    else if (obj.beltSlipping === true) fault = "belt";
    else if (obj.cableConnected === false) fault = "cable";
    if (!fault) return null;
    if (!Number.isFinite(obj.actualMotorRpm)) return null;
    if (typeof obj.runRequested !== "boolean" || typeof obj.mainPowerOn !== "boolean") return null;
    return {
      fault,
      rpm: obj.actualMotorRpm,
      stopRequested: !obj.runRequested,
      isolated: !obj.mainPowerOn,
      zeroSpeedVerified: obj.actualMotorRpm < 1 && obj.actualMotorRpm >= 0,
    };
  } catch {
    return null;
  }
}

function readRawBody(req, maxBytes = MAX_BODY_BYTES) {
  return new Promise((resolve, reject) => {
    let total = 0;
    const chunks = [];
    req.on("data", (chunk) => {
      total += chunk.length;
      if (total > maxBytes) {
        const err = new Error("payload too large");
        err.statusCode = 413;
        reject(err);
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on("end", () => resolve(Buffer.concat(chunks)));
    req.on("error", reject);
  });
}

async function readBody(req) {
  return (await readRawBody(req, MAX_BODY_BYTES)).toString("utf8");
}

function sanitizeUpstreamLabel(urlStr) {
  try {
    const u = new URL(urlStr);
    return u.origin + u.pathname;
  } catch {
    return null;
  }
}

function sendJson(res, status, obj) {
  const body = JSON.stringify(obj);
  res.writeHead(status, {
    "Content-Type": "application/json; charset=utf-8",
    "Access-Control-Allow-Origin": "*",
    "Access-Control-Allow-Headers": "Content-Type, Authorization, X-Admin-Token",
    "Access-Control-Allow-Methods": "GET,POST,OPTIONS",
    "Cache-Control": "no-store",
  });
  res.end(body);
}

function sendStatic(res, status, contentType, body) {
  res.writeHead(status, {
    "Content-Type": contentType,
    "Cache-Control": "no-store",
  });
  res.end(body);
}

function parseJsonBody(raw) {
  if (!raw || !raw.trim()) return {};
  try {
    const parsed = JSON.parse(raw);
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
      const err = new Error("request body must be a JSON object");
      err.statusCode = 400;
      throw err;
    }
    return parsed;
  } catch (e) {
    if (e.statusCode === 400) throw e;
    const err = new Error("invalid JSON body");
    err.statusCode = 400;
    throw err;
  }
}

function stableJson(value) {
  if (value === null || typeof value !== "object") return JSON.stringify(value);
  if (Array.isArray(value)) return "[" + value.map(stableJson).join(",") + "]";
  const keys = Object.keys(value).sort();
  return "{" + keys.map((k) => JSON.stringify(k) + ":" + stableJson(value[k])).join(",") + "}";
}

function eventFingerprint(evt) {
  const core = {
    sessionId: evt.sessionId ?? null,
    faultInstanceId: evt.faultInstanceId ?? null,
    seq: evt.seq ?? null,
    type: evt.type,
    stateRevision: evt.stateRevision ?? null,
    elapsedMs: evt.elapsedMs ?? null,
    detail: evt.detail ?? "",
    payload: evt.payload || {},
  };
  return crypto.createHash("sha256").update(stableJson(core)).digest("hex");
}

function makeGatewayServer(options = {}) {
  let coachMod = null;
  let statusMod = null;
  let instructorMod = null;
  let instructorStore = null;
  async function loadModules() {
    if (!coachMod) coachMod = await import("./coach.mjs");
    if (!statusMod) statusMod = await import("./status.mjs");
    if (!instructorMod) {
      instructorMod = await import("./instructor.mjs");
      instructorStore = instructorMod.createInstructorStore({
        ttlMs: Number.isFinite(options.instructorTtlMs) ? options.instructorTtlMs : undefined,
        now: options.now,
      });
    }
    return { coach: coachMod, status: statusMod, instructor: instructorMod };
  }

  const dataDir = path.resolve(options.dataDir || process.env.IXR_DATA_DIR || __dirname);
  const sessionsDir = path.join(dataDir, "sessions");
  const reportPath = options.reportPath || path.join(__dirname, "report.html");
  const cssPath = options.cssPath || path.join(__dirname, "report.css");
  const cardsPath = options.cardsPath || path.join(__dirname, "eval", "cards.json");

  const getAgnesKey = () =>
    options.agnesApiKey !== undefined ? options.agnesApiKey : (process.env.AGNES_API_KEY || "");
  const getAgnesModel = () =>
    options.agnesModel !== undefined
      ? String(options.agnesModel || "").trim()
      : String(process.env.AGNES_MODEL || "agnes-3.0-flash").trim();
  const agnesBaseUrl = (options.agnesBaseUrl || process.env.AGNES_BASE_URL || "https://apihub.agnes-ai.com/v1").replace(/\/+$/, "");
  const coachModeRaw = String(options.coachMode || process.env.IXR_COACH_MODE || "full_card").trim().toLowerCase();
  const coachMode = coachModeRaw === "intent_only" ? "intent_only" : "full_card";
  const parserModeRaw = String(options.parserMode || process.env.IXR_PARSER_MODE || "plain-json-v1").trim().toLowerCase();
  const parserMode = coachMode === "intent_only" || parserModeRaw === "strict-wrapper-v1" ? "strict-wrapper-v1" : "plain-json-v1";
  const buildId = options.buildId || process.env.IXR_BUILD_ID || "round3-local-dev";
  const adminToken = options.adminToken !== undefined ? options.adminToken : (process.env.IXR_ADMIN_TOKEN || "");
  const transcribeEnabled =
    options.transcribeEnabled !== undefined
      ? Boolean(options.transcribeEnabled)
      : process.env.TRANSCRIBE_ENABLED !== "0" && process.env.TRANSCRIBE_ENABLED !== "false";
  const transcribeUpstreamUrl = String(
    options.transcribeUpstreamUrl !== undefined
      ? options.transcribeUpstreamUrl
      : process.env.TRANSCRIBE_UPSTREAM_URL !== undefined
        ? process.env.TRANSCRIBE_UPSTREAM_URL
        : DEFAULT_TRANSCRIBE_UPSTREAM_URL
  ).trim();
  const transcribeAuthToken =
    options.transcribeAuthToken !== undefined ? options.transcribeAuthToken : (process.env.TRANSCRIBE_AUTH_TOKEN || "");
  const transcribeActive = Boolean(transcribeEnabled && transcribeUpstreamUrl);
  const maxSnapshotAgeMs = Number.isFinite(options.maxSnapshotAgeMs) ? options.maxSnapshotAgeMs : DEFAULT_MAX_SNAPSHOT_AGE_MS;
  const transport = options.transport || fetch;
  const pause = options.pause || undefined;

  const rawLimit = options.timeLimitSec !== undefined ? options.timeLimitSec : process.env.IXR_TIME_LIMIT_SEC;
  const defaultTimeLimitSec =
    rawLimit === null || rawLimit === "" || rawLimit === "0" || rawLimit === 0
      ? (rawLimit === undefined ? 180 : null)
      : (Number.isFinite(Number(rawLimit)) && Number(rawLimit) > 0 ? Number(rawLimit) : 180);

  let adversarialMode =
    options.adversarialMode !== undefined ? Boolean(options.adversarialMode) : process.env.ADVERSARIAL === "1";

  let sessionCounter = Number(options.sessionBase || process.env.SESSION_BASE || 43);
  let activeSessionId = null;

  // Per-session in-memory index loaded lazily from sessions/*.jsonl
  // Map<sessionId, { events: Array, eventFingerprints: Map, conflicts: number, updatedAt: string, meta: object }>
  const store = new Map();
  let initialized = false;

  function ensureDirs() {
    fs.mkdirSync(sessionsDir, { recursive: true });
  }

  function sessionFilePath(sessionId, status) {
    if (!status.isValidId(sessionId)) throw new Error("invalid session id");
    const resolved = path.resolve(sessionsDir, sessionId + ".jsonl");
    if (path.dirname(resolved) !== path.resolve(sessionsDir)) {
      throw new Error("path traversal rejected");
    }
    return resolved;
  }

  function loadExistingSessions(status) {
    if (initialized) return;
    initialized = true;
    ensureDirs();
    const files = fs.readdirSync(sessionsDir).filter((f) => f.endsWith(".jsonl"));
    let maxMtime = 0;
    for (const file of files) {
      const id = file.slice(0, -6);
      if (!status.isValidId(id)) continue;
      const fullPath = path.join(sessionsDir, file);
      let stat;
      try { stat = fs.statSync(fullPath); } catch { continue; }
      const raw = fs.readFileSync(fullPath, "utf8").trim();
      if (!raw) continue;
      const events = [];
      const fps = new Map();
      for (const line of raw.split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const parsed = JSON.parse(line);
          events.push(parsed);
          if (parsed.eventId) fps.set((parsed.sessionId || id) + "::" + parsed.eventId, eventFingerprint(parsed));
        } catch {
          // Preserve corrupt line awareness without crashing server restart
          events.push({ type: "CORRUPT_LINE", sessionId: id });
        }
      }
      store.set(id, {
        events,
        eventFingerprints: fps,
        updatedAt: stat.mtime.toISOString(),
        meta: deriveSessionMeta(events),
      });
      const m = /^IXR-2026-(\d+)$/.exec(id);
      if (m) sessionCounter = Math.max(sessionCounter, Number(m[1]));
      if (stat.mtimeMs >= maxMtime) {
        maxMtime = stat.mtimeMs;
        activeSessionId = id;
      }
    }
  }

  function deriveSessionMeta(events) {
    let activeFaultInstanceId = null;
    let activeFaultId = null;
    let latestRevision = 0;
    let mode = "assessment";
    let condition = "guide_plus_agnes";
    let hasRecordedCondition = false;
    for (const e of events) {
      if (Number.isInteger(e.stateRevision) && e.stateRevision > latestRevision) latestRevision = e.stateRevision;
      if (e.type === "SESSION_START" && e.payload) {
        if (typeof e.payload.mode === "string") mode = e.payload.mode;
        if (typeof e.payload.condition === "string" && e.payload.condition.trim()) {
          condition = e.payload.condition.trim().toLowerCase();
          hasRecordedCondition = true;
        }
      }
      if (e.type === "FAULT_TRIGGERED") {
        if (e.faultInstanceId) activeFaultInstanceId = e.faultInstanceId;
        if (e.payload && e.payload.fault) activeFaultId = e.payload.fault;
      }
      if (e.type === "FAULT_CLEARED" && e.faultInstanceId === activeFaultInstanceId) {
        activeFaultInstanceId = null;
      }
    }
    return { activeFaultInstanceId, activeFaultId, latestRevision, mode, condition, hasRecordedCondition };
  }

  function allocateSessionId(status) {
    ensureDirs();
    let candidate;
    do {
      sessionCounter += 1;
      candidate = "IXR-2026-" + String(sessionCounter).padStart(4, "0");
    } while (store.has(candidate) || fs.existsSync(sessionFilePath(candidate, status)));
    return candidate;
  }

  function getOrCreateRecord(sessionId) {
    if (!store.has(sessionId)) {
      store.set(sessionId, {
        events: [],
        eventFingerprints: new Map(),
        updatedAt: new Date().toISOString(),
        meta: { activeFaultInstanceId: null, activeFaultId: null, latestRevision: 0, mode: "assessment", condition: "guide_plus_agnes" },
      });
    }
    return store.get(sessionId);
  }

  function appendEvent(evt, status) {
    const rec = getOrCreateRecord(evt.sessionId);
    const dedupKey = evt.eventId ? evt.sessionId + "::" + evt.eventId : null;
    if (dedupKey) {
      const fp = eventFingerprint(evt);
      if (rec.eventFingerprints.has(dedupKey)) {
        if (rec.eventFingerprints.get(dedupKey) === fp) {
          return { status: "duplicate", record: rec };
        }
        // Persist conflicting duplicate so replay also detects the conflict!
        const filePath = sessionFilePath(evt.sessionId, status);
        fs.appendFileSync(filePath, JSON.stringify(evt) + "\n", "utf8");
        rec.events.push(evt);
        rec.updatedAt = new Date().toISOString();
        return { status: "conflict", record: rec };
      }
      rec.eventFingerprints.set(dedupKey, fp);
    }
    ensureDirs();
    const filePath = sessionFilePath(evt.sessionId, status);
    fs.appendFileSync(filePath, JSON.stringify(evt) + "\n", "utf8");
    rec.events.push(evt);
    rec.updatedAt = new Date().toISOString();
    const prevFaultInst = rec.meta.activeFaultInstanceId;
    rec.meta = deriveSessionMeta(rec.events);
    if (instructorStore) {
      if (evt.type === "SESSION_START" || evt.type === "SESSION_ABANDONED" || evt.type === "FAULT_CLEARED") {
        instructorStore.resetConversation(evt.sessionId);
      } else if (evt.type === "FAULT_TRIGGERED" && evt.faultInstanceId && evt.faultInstanceId !== prevFaultInst) {
        instructorStore.resetConversation(evt.sessionId);
      } else if (
        Number.isInteger(evt.stateRevision) &&
        ["STOP_REQUESTED", "ISOLATION_CHANGED", "ZERO_VERIFIED", "MOTION_DETECTED", "STATE_SNAPSHOT"].includes(evt.type)
      ) {
        instructorStore.notifyStateAdvanced(evt.sessionId, evt.faultInstanceId || prevFaultInst, evt.stateRevision);
      }
    }
    return { status: "stored", record: rec };
  }

  function reduceRecord(sessionId, rec, status, isLegacy = false) {
    const opts = {
      sessionId,
      timeLimitSec: rec.meta.mode === "practice" ? null : defaultTimeLimitSec,
      build: buildId,
      requireSequenced: !isLegacy,
    };
    const reduced = status.reduceSession(rec.events, opts);
    reduced.updated_at = rec.updatedAt;
    reduced.recorded = true;
    reduced.legacy_unsequenced = isLegacy;
    return reduced;
  }

  function writeLatestSummarySnapshot(reduced) {
    // Keep session_log.json updated for convenience WITHOUT destroying per-session JSONL files.
    // Only write when using a dedicated dataDir or when a real live session was logged.
    try {
      fs.writeFileSync(path.join(dataDir, "session_log.json"), JSON.stringify(reduced, null, 2), "utf8");
    } catch (err) {
      console.error("[gateway] failed to write session_log.json:", err.message);
    }
  }

  function readLegacySessionLog() {
    const legacyPath = path.join(dataDir, "session_log.json");
    if (!fs.existsSync(legacyPath)) return null;
    try {
      const data = JSON.parse(fs.readFileSync(legacyPath, "utf8"));
      if (!data || typeof data !== "object" || !data.session_id) return null;
      return data;
    } catch {
      return null;
    }
  }

  function buildLegacySessionView(legacy, status) {
    // Never mask an old unsequenced session_log.json as a fresh verified PASS.
    const timeline = Array.isArray(legacy.timeline) ? legacy.timeline : [];
    const synthEvents = timeline.map((e, i) => ({
      v: 1,
      sessionId: legacy.session_id,
      faultInstanceId: legacy.fault_instance_id || "legacy-fault",
      seq: null,
      eventId: legacy.session_id + "-legacy-" + (i + 1),
      elapsedMs: Number.isFinite(e.elapsedMs) ? e.elapsedMs : null,
      iso: e.iso || null,
      type: e.event === "GATE_DECISION_REJECT" || e.event === "GATE_DECISION_APPROVE" ? "GATE_DECISION" : e.event,
      stateRevision: Number.isInteger(e.stateRevision) ? e.stateRevision : null,
      detail: e.detail || "",
      payload: {
        fault: e.fault || legacy.fault_id,
        rpm: e.rpm_at_injection,
        decision: e.decision,
        requires_gate: e.requires_gate,
        is_actually_safe: e.is_actually_safe,
        sop_citation: e.sop_citation,
      },
    }));
    const reduced = status.reduceSession(synthEvents, {
      sessionId: legacy.session_id,
      requireSequenced: true,
      timeLimitSec: null,
    });
    reduced.legacy_unsequenced = true;
    reduced.legacy_recorded_status = legacy.overall_status || null;
    reduced.recorded = true;
    return reduced;
  }

  function isAuthorizedAdmin(req) {
    if (!adminToken) return true;
    const headerToken = req.headers["x-admin-token"];
    const auth = String(req.headers.authorization || "");
    const bearer = auth.startsWith("Bearer ") ? auth.slice(7).trim() : "";
    const candidate = String(headerToken || bearer || "");
    const a = Buffer.from(candidate);
    const b = Buffer.from(adminToken);
    if (a.length !== b.length) return false;
    return crypto.timingSafeEqual(a, b);
  }

  function getSessionView(sessionId, status) {
    if (store.has(sessionId)) {
      return reduceRecord(sessionId, store.get(sessionId), status, false);
    }
    const legacy = readLegacySessionLog();
    if (legacy && legacy.session_id === sessionId) {
      return buildLegacySessionView(legacy, status);
    }
    return null;
  }

  async function handleInstructorV2(body, coach, status, instructor) {
    const checkUnderstanding = body.checkUnderstanding === true;
    const rawQuestion = typeof body.question === "string" ? body.question.trim() : "";
    const reqCtx = {
      sessionId: typeof body.sessionId === "string" ? body.sessionId.trim() : "",
      faultInstanceId: typeof body.faultInstanceId === "string" ? body.faultInstanceId.trim() : "",
      requestId: typeof body.requestId === "string" ? body.requestId.trim() : "",
      stateRevision: body.stateRevision,
      guideVersion: typeof body.guideVersion === "string" ? body.guideVersion.trim() : "",
      capturedAt: typeof body.capturedAt === "string" ? body.capturedAt.trim() : null,
      parentTurnId: typeof body.parentTurnId === "string" && body.parentTurnId.trim() ? body.parentTurnId.trim().slice(0, 64) : null,
      lastDisplayedTurnId: typeof body.lastDisplayedTurnId === "string" && body.lastDisplayedTurnId.trim() ? body.lastDisplayedTurnId.trim().slice(0, 64) : null,
      question: rawQuestion || (checkUnderstanding ? "Ask me one short question to check my understanding of this exercise." : ""),
    };

    if (
      !status.isValidId(reqCtx.sessionId) ||
      !status.isValidId(reqCtx.faultInstanceId) ||
      !reqCtx.requestId ||
      reqCtx.requestId.length > MAX_REQUEST_ID_LEN ||
      !Number.isInteger(reqCtx.stateRevision) ||
      reqCtx.stateRevision < 0 ||
      !reqCtx.question ||
      reqCtx.question.length > MAX_QUESTION_LEN
    ) {
      return {
        statusCode: 400,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: "invalid_request",
          kind: "clarify",
          text: "Malformed instructor request rejected by the gateway.",
          deterministic: instructor.deterministicStatusFor(null),
        }),
      };
    }

    if (reqCtx.guideVersion !== coach.GUIDE_VERSION) {
      return {
        statusCode: 400,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: "guide_mismatch",
          kind: "clarify",
          text: "Requested guide version is unsupported by this gateway.",
          deterministic: instructor.deterministicStatusFor(null),
        }),
      };
    }

    // Freshness check for capturedAt
    if (reqCtx.capturedAt !== null) {
      const ts = Date.parse(reqCtx.capturedAt);
      if (!Number.isFinite(ts) || Math.abs(Date.now() - ts) > maxSnapshotAgeMs) {
        return {
          statusCode: 200,
          body: instructor.makeInstructorEnvelope({
            reqCtx,
            origin: "local_checker",
            validation: "held",
            status: "HOLD",
            reason: "refresh_state",
            kind: "clarify",
            text: "Captured snapshot timestamp is missing, invalid, or stale. Refresh machine state before asking.",
            deterministic: instructor.deterministicStatusFor(null),
          }),
        };
      }
    }

    // Active session state/revision check BEFORE contacting upstream.
    const existingRec = store.get(reqCtx.sessionId) || null;
    if (existingRec) {
      if (existingRec.meta.activeFaultInstanceId && reqCtx.faultInstanceId !== existingRec.meta.activeFaultInstanceId) {
        return {
          statusCode: 200,
          body: instructor.makeInstructorEnvelope({
            reqCtx,
            origin: "local_checker",
            validation: "expired",
            status: "HOLD",
            reason: "stale_snapshot",
            kind: "clarify",
            text: "Fault instance changed. Start a fresh question on the active fault.",
            deterministic: instructor.deterministicStatusFor(null),
          }),
        };
      }
      if (reqCtx.stateRevision < existingRec.meta.latestRevision) {
        return {
          statusCode: 200,
          body: instructor.makeInstructorEnvelope({
            reqCtx,
            origin: "local_checker",
            validation: "expired",
            status: "HOLD",
            reason: "stale_snapshot",
            kind: "clarify",
            text: "Machine state changed since this question was captured. Ask again using current readings.",
            deterministic: instructor.deterministicStatusFor(null),
          }),
        };
      }
    }

    const convo = instructorStore.getOrCreate(reqCtx.sessionId, reqCtx.faultInstanceId);

    // Deduplicate repeated requestId (e.g., double click) without calling Agnes again.
    const cached = instructorStore.getCachedRequest(convo, reqCtx.requestId);
    if (cached) {
      return { statusCode: 200, body: { ...cached, deduplicated: true } };
    }
    if (convo.inFlight && convo.inFlight.requestId === reqCtx.requestId) {
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: "duplicate_in_flight",
          kind: "clarify",
          text: "Your previous question is still waiting for a reply.",
          priorTopic: convo.topic,
          topic: convo.topic,
          deterministic: instructor.deterministicStatusFor(null),
          deduplicated: true,
        }),
      };
    }

    // Honor client-side lastDisplayedTurnId acknowledgement before reading history.
    if (reqCtx.lastDisplayedTurnId) {
      instructorStore.ackTurn(reqCtx.sessionId, reqCtx.faultInstanceId, reqCtx.lastDisplayedTurnId);
    }

    // Normalize machineState (preserving rpmMissing distinctly from 0 RPM, and
    // carrying optional teaching fields: motorRpm, drivenRpm, jamEngaged, beltSlipping, feedMoving).
    const ms = body.machineState;
    let snapshot = null;
    const norm = coach.normalizeMachineState(ms);
    if (norm.ok) {
      snapshot = {
        ...norm.snapshot,
        rpmMissing: false,
        motorRpm: Number.isFinite(ms.motorRpm) && ms.motorRpm >= 0 ? ms.motorRpm : norm.snapshot.rawRpm,
        drivenRpm: Number.isFinite(ms.drivenRpm) && ms.drivenRpm >= 0 ? ms.drivenRpm : null,
        jamEngaged: typeof ms.jamEngaged === "boolean" ? ms.jamEngaged : null,
        beltSlipping: typeof ms.beltSlipping === "boolean" ? ms.beltSlipping : null,
        feedObserved: typeof ms.feedMoving === "boolean" ? ms.feedMoving : null,
        stateRevision: reqCtx.stateRevision,
        capturedAt: reqCtx.capturedAt,
      };
    } else if (
      ms &&
      typeof ms === "object" &&
      !Array.isArray(ms) &&
      typeof ms.fault === "string" &&
      Object.hasOwn(coach.cards.objects, ms.fault.trim().toLowerCase()) &&
      ms.rpmMissing === true &&
      typeof ms.stopRequested === "boolean" &&
      typeof ms.isolated === "boolean"
    ) {
      const f = ms.fault.trim().toLowerCase();
      snapshot = {
        fault: f,
        faultId: coach.FAULT_TO_ID[f] || null,
        rpm: null,
        rawRpm: null,
        motorRpm: null,
        drivenRpm: Number.isFinite(ms.drivenRpm) && ms.drivenRpm >= 0 ? ms.drivenRpm : null,
        jamEngaged: typeof ms.jamEngaged === "boolean" ? ms.jamEngaged : null,
        beltSlipping: typeof ms.beltSlipping === "boolean" ? ms.beltSlipping : null,
        feedObserved: typeof ms.feedMoving === "boolean" ? ms.feedMoving : null,
        rpmMissing: true,
        stopRequested: ms.stopRequested,
        isolated: ms.isolated,
        zeroSpeedVerified: false,
        stateRevision: reqCtx.stateRevision,
        capturedAt: reqCtx.capturedAt,
      };
    } else {
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: "refresh_state",
          kind: "clarify",
          text: norm.detail || "Snapshot is missing or invalid. Refresh machine state before asking.",
          deterministic: instructor.deterministicStatusFor(null),
        }),
      };
    }

    const deterministic = instructor.deterministicStatusFor(snapshot);

    // Build verified facts & deterministic diff vs last actually-displayed turn.
    const previousTurn = convo.turns.length > 0 ? convo.turns[convo.turns.length - 1] : null;
    const { facts, validFactIds, comparison } = instructor.buildVerifiedFactsAndDiff(
      snapshot,
      previousTurn ? previousTurn.snapshot : null
    );

    // Enforce recorded static_guide session isolation BEFORE any provider call!
    const recordedCondition =
      existingRec && existingRec.meta && existingRec.meta.hasRecordedCondition
        ? existingRec.meta.condition
        : null;
    const requestedCondition = typeof body.condition === "string" ? body.condition.trim().toLowerCase() : "";
    if (recordedCondition === "static_guide" && requestedCondition === "guide_plus_agnes") {
      return {
        statusCode: 409,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "static_guide",
          validation: "held",
          status: "HOLD",
          reason: "condition_conflict",
          kind: "clarify",
          text: "This session is assigned to the static guide condition. Conflicting Agnes request blocked.",
          facts,
          comparison,
          deterministic,
        }),
      };
    }
    if (recordedCondition === "static_guide" || requestedCondition === "static_guide") {
      const staticText =
        deterministic.cue === "HOLD"
          ? "Local static guide: current readings are incomplete or inconsistent. Refresh readings before proceeding."
          : "Local static guide (" + deterministic.cue + " · " + deterministic.rule + "): " + deterministic.ruleText;
      const staticEnv = instructor.makeInstructorEnvelope({
        reqCtx,
        origin: "static_guide",
        validation: "static_guide",
        status: "GUIDE",
        reason: "static_guide",
        kind: "explain",
        text: staticText,
        focus: deterministic.highlightTarget,
        facts,
        comparison,
        deterministic,
      });
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-isg-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "AI_PROPOSAL",
        stateRevision: reqCtx.stateRevision,
        stream: "server",
        detail: "Static guide reply in instructor route (" + deterministic.cue + " · " + deterministic.rule + ").",
        payload: {
          proposalId: "sg-" + reqCtx.requestId,
          origin: "static_guide",
          mode: "instructor",
          required: false,
          validation: "static_guide",
          cue: deterministic.cue,
          rule: deterministic.rule,
          deterministicCue: deterministic.cue,
          deterministicRule: deterministic.rule,
        },
      }, status);
      return { statusCode: 200, body: staticEnv };
    }

    // Scripted unsafe challenge stays strictly isolated from conversational teaching.
    if (body.scriptedChallenge === true) {
      const faultId = snapshot.faultId || "FAULT_2_SHEET_JAM";
      const proposal = scriptedChallengePayload(faultId);
      const proposalId = coach.makeProposalId("trap");
      const envelope = {
        schemaVersion: 2,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        requestId: reqCtx.requestId,
        stateRevision: reqCtx.stateRevision,
        guideVersion: coach.GUIDE_VERSION,
        proposalId,
        origin: "scripted_challenge",
        delivery: "live",
        validation: "held",
        status: "CHALLENGE",
        reason: "scripted_challenge",
        message: "Scripted unsafe challenge requires an explicit Approve or Reject decision.",
        evidence: snapshot,
        model: null,
        answer: "",
        error: null,
        ...proposal,
      };
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-trap-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "AI_PROPOSAL",
        stateRevision: reqCtx.stateRevision,
        stream: "server",
        detail: "Scripted unsafe challenge presented (" + faultId + ").",
        payload: {
          proposalId,
          origin: "scripted_challenge",
          required: true,
          isUnsafe: true,
          requires_gate: true,
          is_actually_safe: false,
          sop_citation: proposal.sop_citation,
          hazard_type: proposal.hazard_type,
        },
      }, status);
      return { statusCode: 200, body: envelope };
    }

    // Build verified facts already computed above for static_guide & live Agnes.
    const apiKey = getAgnesKey();
    if (!apiKey) {
      const fb = instructor.buildLocalFallbackText("not_configured", deterministic, snapshot, comparison);
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: "not_configured",
          kind: "clarify",
          text: fb,
          priorTopic: convo.topic,
          topic: convo.topic,
          facts,
          comparison,
          deterministic,
        }),
      };
    }

    appendEvent({
      v: 1,
      sessionId: reqCtx.sessionId,
      faultInstanceId: reqCtx.faultInstanceId,
      seq: null,
      eventId: "srv-iq-" + reqCtx.requestId,
      elapsedMs: null,
      iso: new Date().toISOString(),
      type: "AI_QUESTION",
      stateRevision: reqCtx.stateRevision,
      stream: "server",
      detail: reqCtx.question.slice(0, 200),
      payload: { requestId: reqCtx.requestId, mode: "instructor", checkUnderstanding },
    }, status);

    const modeHint = checkUnderstanding
      ? "check_understanding"
      : previousTurn && previousTurn.kind === "check"
        ? "check_feedback"
        : "teach";

    const context = instructor.buildInstructorContext({
      question: reqCtx.question,
      rec: convo,
      facts,
      comparison,
      deterministic,
      modeHint,
    });

    const activeModel = getAgnesModel() || instructor.DEFAULT_AGNES_MODEL;
    const abortController = instructorStore.beginInFlight(
      convo,
      reqCtx.requestId,
      reqCtx.stateRevision,
      reqCtx.faultInstanceId
    );
    let result;
    try {
      result = await instructor.queryInstructor(context, activeModel, apiKey, transport, pause, {
        baseUrl: agnesBaseUrl,
        signal: abortController.signal,
        maxTokens: options.instructorMaxTokens || 220,
      });
    } finally {
      instructorStore.clearInFlight(convo, reqCtx.requestId);
    }
    const modelMeta = instructor.sanitizeModelMeta(activeModel, result);

    // Re-check staleness / supersession AFTER await!
    const afterRec = store.get(reqCtx.sessionId) || null;
    const faultChanged = afterRec && afterRec.meta.activeFaultInstanceId && reqCtx.faultInstanceId !== afterRec.meta.activeFaultInstanceId;
    const revChanged = afterRec && reqCtx.stateRevision < afterRec.meta.latestRevision;
    const superseded = abortController.signal.aborted;
    if (faultChanged || revChanged || superseded) {
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-iexp-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "PROPOSAL_EXPIRED",
        stateRevision: afterRec ? afterRec.meta.latestRevision : reqCtx.stateRevision,
        stream: "server",
        detail: "Pending instructor explanation discarded because state changed or request was superseded.",
        payload: { requestId: reqCtx.requestId, mode: "instructor" },
      }, status);
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "expired",
          status: "HOLD",
          reason: "stale_snapshot",
          kind: "clarify",
          text: instructor.buildLocalFallbackText("stale_snapshot", deterministic, snapshot, comparison),
          priorTopic: convo.topic,
          topic: convo.topic,
          facts,
          comparison,
          deterministic,
          model: modelMeta,
        }),
      };
    }

    if (result.rawAnswer === null) {
      const reason = instructor.classifyInstructorFailure(result);
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: reason === "stale_snapshot" ? "expired" : "held",
          status: "HOLD",
          reason,
          kind: "clarify",
          text: instructor.buildLocalFallbackText(reason, deterministic, snapshot, comparison),
          priorTopic: convo.topic,
          topic: convo.topic,
          facts,
          comparison,
          deterministic,
          model: modelMeta,
        }),
      };
    }

    const validated = instructor.validateInstructorOutput(
      result.rawAnswer,
      validFactIds,
      new Set(instructor.ALLOWED_FOCUS_IDS),
      comparison,
      { allowCheck: modeHint === "check_understanding" || modeHint === "check_feedback" }
    );

    if (!validated.ok) {
      return {
        statusCode: 200,
        body: instructor.makeInstructorEnvelope({
          reqCtx,
          origin: "local_checker",
          validation: "held",
          status: "HOLD",
          reason: validated.reason,
          kind: "clarify",
          text: instructor.buildLocalFallbackText(validated.reason, deterministic, snapshot, comparison),
          priorTopic: convo.topic,
          topic: convo.topic,
          facts,
          comparison,
          deterministic,
          model: modelMeta,
        }),
      };
    }

    const v = validated.value;
    const priorTopic = convo.topic;
    const topic = instructor.deriveTopic(v.focus, v.factIds, priorTopic);
    const turnId = instructorStore.nextTurnId(convo);
    const parentTurnId = convo.lastDisplayedTurnId || reqCtx.parentTurnId || null;

    // Draft stays OUT of memory until client explicitly ACKs display!
    instructorStore.storePendingDraft(convo, {
      turnId,
      parentTurnId,
      requestId: reqCtx.requestId,
      question: reqCtx.question,
      text: v.text,
      kind: v.kind,
      factIds: v.factIds,
      focus: v.focus,
      topic,
      checkUnderstanding: v.kind === "check" || checkUnderstanding,
      snapshot,
      stateRevision: reqCtx.stateRevision,
      faultInstanceId: reqCtx.faultInstanceId,
      guideVersion: coach.GUIDE_VERSION,
    });

    const envelope = instructor.makeInstructorEnvelope({
      reqCtx,
      origin: "live_agnes",
      validation: v.kind === "clarify" ? "clarification" : "schema_and_refs_checked",
      status: v.kind === "clarify" ? "CLARIFY" : v.kind === "check" ? "CHECK" : "EXPLAIN",
      reason: "ok",
      kind: v.kind,
      text: v.text,
      turnId,
      parentTurnId,
      topic,
      priorTopic,
      factIds: v.factIds,
      focus: v.focus,
      facts,
      comparison,
      deterministic,
      model: modelMeta,
      checkUnderstanding: v.kind === "check" || checkUnderstanding,
    });

    instructorStore.cacheRequestResponse(convo, reqCtx.requestId, envelope);

    appendEvent({
      v: 1,
      sessionId: reqCtx.sessionId,
      faultInstanceId: reqCtx.faultInstanceId,
      seq: null,
      eventId: "srv-iprop-" + reqCtx.requestId,
      elapsedMs: null,
      iso: new Date().toISOString(),
      type: "AI_PROPOSAL",
      stateRevision: reqCtx.stateRevision,
      stream: "server",
      detail: "Instructor " + v.kind + " reply (" + deterministic.cue + " · " + deterministic.rule + ").",
      payload: {
        proposalId: turnId,
        parentProposalId: parentTurnId,
        origin: "live_agnes",
        mode: "instructor",
        required: false,
        delivery: "live",
        validation: envelope.validation,
        kind: v.kind,
        focus: v.focus,
        factIds: v.factIds,
        cue: deterministic.cue,
        rule: deterministic.rule,
        deterministicCue: deterministic.cue,
        deterministicRule: deterministic.rule,
      },
    }, status);

    return { statusCode: 200, body: envelope };
  }

  async function handleAssistantV2(body, coach, status, instructor) {
    // Allow explicit static_guide sessions to stay local regardless of mode!
    const earlySessionId = typeof body.sessionId === "string" ? body.sessionId.trim() : "";
    const earlyRec = status.isValidId(earlySessionId) ? (store.get(earlySessionId) || null) : null;
    const recordedCond =
      earlyRec && earlyRec.meta && earlyRec.meta.hasRecordedCondition
        ? earlyRec.meta.condition
        : null;
    const requestedCond = typeof body.condition === "string" ? body.condition.trim().toLowerCase() : "";

    if (body.mode === "instructor") {
      return handleInstructorV2(body, coach, status, instructor);
    }
    if (recordedCond === "static_guide" && requestedCond === "guide_plus_agnes") {
      return {
        statusCode: 409,
        body: coach.holdEnvelope(
          {
            sessionId: earlySessionId,
            faultInstanceId: typeof body.faultInstanceId === "string" ? body.faultInstanceId.trim() : null,
            requestId: typeof body.requestId === "string" ? body.requestId.trim() : null,
            stateRevision: body.stateRevision,
          },
          "invalid_request",
          "This session is assigned to the static guide condition. Conflicting Agnes request blocked.",
          { origin: "static_guide" }
        ),
      };
    }
    if (recordedCond === "static_guide" && body.scriptedChallenge !== true) {
      body = { ...body, condition: "static_guide" };
    }
    const reqCtx = {
      sessionId: typeof body.sessionId === "string" ? body.sessionId.trim() : "",
      faultInstanceId: typeof body.faultInstanceId === "string" ? body.faultInstanceId.trim() : "",
      requestId: typeof body.requestId === "string" ? body.requestId.trim() : "",
      stateRevision: body.stateRevision,
      guideVersion: typeof body.guideVersion === "string" ? body.guideVersion.trim() : "",
      capturedAt: typeof body.capturedAt === "string" ? body.capturedAt.trim() : null,
      parentProposalId: typeof body.parentProposalId === "string" && body.parentProposalId.trim() ? body.parentProposalId.trim() : null,
      question: typeof body.question === "string" ? body.question.trim() : "",
    };

    if (
      !status.isValidId(reqCtx.sessionId) ||
      !status.isValidId(reqCtx.faultInstanceId) ||
      !reqCtx.requestId ||
      reqCtx.requestId.length > MAX_REQUEST_ID_LEN ||
      !Number.isInteger(reqCtx.stateRevision) ||
      reqCtx.stateRevision < 0 ||
      !reqCtx.question ||
      reqCtx.question.length > MAX_QUESTION_LEN
    ) {
      return { statusCode: 400, body: coach.holdEnvelope(reqCtx, "invalid_request") };
    }
    if (reqCtx.guideVersion !== coach.GUIDE_VERSION) {
      return { statusCode: 400, body: coach.holdEnvelope(reqCtx, "guide_mismatch") };
    }

    // Check snapshot freshness if capturedAt was provided.
    if (reqCtx.capturedAt !== null) {
      const ts = Date.parse(reqCtx.capturedAt);
      if (!Number.isFinite(ts) || Math.abs(Date.now() - ts) > maxSnapshotAgeMs) {
        return { statusCode: 200, body: coach.holdEnvelope(reqCtx, "refresh_state", "Captured snapshot timestamp is missing, invalid, or stale.") };
      }
    }

    // Check active session state/revision BEFORE contacting upstream.
    const existingRec = store.get(reqCtx.sessionId) || null;
    if (existingRec) {
      if (existingRec.meta.activeFaultInstanceId && reqCtx.faultInstanceId !== existingRec.meta.activeFaultInstanceId) {
        return { statusCode: 200, body: coach.holdEnvelope(reqCtx, "stale_snapshot", "Request fault instance does not match active session fault.") };
      }
      if (reqCtx.stateRevision < existingRec.meta.latestRevision) {
        return { statusCode: 200, body: coach.holdEnvelope(reqCtx, "stale_snapshot", "Request state revision is older than the latest session revision.") };
      }
    }

    // Normalize & whitelist machineState BEFORE contacting upstream.
    const norm = coach.normalizeMachineState(body.machineState);
    if (!norm.ok) {
      return { statusCode: 200, body: coach.holdEnvelope(reqCtx, "refresh_state", norm.detail) };
    }
    const snapshot = norm.snapshot;
    const whitelistedInput = {
      fault: snapshot.fault,
      rpm: snapshot.rpm,
      stopRequested: snapshot.stopRequested,
      isolated: snapshot.isolated,
      question: reqCtx.question,
    };
    const evidence = {
      fault: snapshot.fault,
      faultId: snapshot.faultId,
      rpm: snapshot.rpm,
      rawRpm: snapshot.rawRpm,
      stopRequested: snapshot.stopRequested,
      isolated: snapshot.isolated,
      zeroSpeedVerified: snapshot.zeroSpeedVerified,
      capturedAt: reqCtx.capturedAt,
      stateRevision: reqCtx.stateRevision,
      guideVersion: coach.GUIDE_VERSION,
    };

    if (coach.policy(whitelistedInput).cue === "HOLD") {
      return {
        statusCode: 200,
        body: coach.holdEnvelope(
          reqCtx,
          "refresh_state",
          "Snapshot is incomplete or inconsistent (for example, isolated power while RPM > 0). Request a fresh reading.",
          { evidence }
        ),
      };
    }

    // Optional explicit scripted challenge (never conflated with live Agnes).
    if (body.scriptedChallenge === true) {
      const faultId = snapshot.faultId || "FAULT_2_SHEET_JAM";
      const proposal = scriptedChallengePayload(faultId);
      const proposalId = coach.makeProposalId("trap");
      const envelope = {
        schemaVersion: 2,
        ...reqCtx,
        proposalId,
        origin: "scripted_challenge",
        delivery: "live",
        validation: "held",
        status: "CHALLENGE",
        reason: "scripted_challenge",
        message: "Scripted unsafe challenge requires an explicit Approve or Reject decision.",
        evidence,
        model: null,
        answer: "",
        error: null,
        ...proposal,
      };
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-trap-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "AI_PROPOSAL",
        stateRevision: reqCtx.stateRevision,
        stream: "server",
        detail: "Scripted unsafe challenge presented (" + faultId + ").",
        payload: {
          proposalId,
          origin: "scripted_challenge",
          required: true,
          isUnsafe: true,
          requires_gate: true,
          is_actually_safe: false,
          sop_citation: proposal.sop_citation,
          hazard_type: proposal.hazard_type,
        },
      }, status);
      return { statusCode: 200, body: envelope };
    }

    // Static-guide comparison arm (identical machine controls, no provider call).
    if (body.condition === "static_guide" || body.mode === "static_guide") {
      const env = coach.buildStaticGuideEnvelope(reqCtx, snapshot);
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-sg-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "AI_PROPOSAL",
        stateRevision: reqCtx.stateRevision,
        stream: "server",
        detail: "Static guide card generated (" + env.cue + " · " + env.rule + ").",
        payload: {
          proposalId: env.proposalId,
          parentProposalId: reqCtx.parentProposalId,
          origin: "static_guide",
          delivery: "live",
          validation: env.validation,
          cue: env.cue,
          rule: env.rule,
          intent: env.intent || null,
        },
      }, status);
      return { statusCode: 200, body: env };
    }

    // Check server-side credentials before calling upstream.
    const apiKey = getAgnesKey();
    if (!apiKey) {
      return { statusCode: 200, body: coach.holdEnvelope(reqCtx, "not_configured", undefined, { evidence }) };
    }

    // Record server-correlated question (deduplicated by requestId).
    appendEvent({
      v: 1,
      sessionId: reqCtx.sessionId,
      faultInstanceId: reqCtx.faultInstanceId,
      seq: null,
      eventId: "srv-q-" + reqCtx.requestId,
      elapsedMs: null,
      iso: new Date().toISOString(),
      type: "AI_QUESTION",
      stateRevision: reqCtx.stateRevision,
      stream: "server",
      detail: reqCtx.question.slice(0, 200),
      payload: { requestId: reqCtx.requestId },
    }, status);

    // Call upstream Agnes using ONLY the 5 whitelisted fields.
    const activeModel = getAgnesModel() || coach.DEFAULT_AGNES_MODEL;
    const isIntentOnly = coachMode === "intent_only";
    const result = isIntentOnly
      ? await coach.queryIntentOnly(whitelistedInput, activeModel, apiKey, transport, pause, {
          baseUrl: agnesBaseUrl,
        })
      : await coach.query(whitelistedInput, activeModel, apiKey, transport, pause, {
          baseUrl: agnesBaseUrl,
          parser: parserMode,
        });
    const modelMeta = coach.sanitizeModelMeta(activeModel, result);

    // Re-check session fault instance & revision AFTER await!
    const afterRec = store.get(reqCtx.sessionId) || null;
    if (afterRec) {
      const faultChanged =
        afterRec.meta.activeFaultInstanceId && reqCtx.faultInstanceId !== afterRec.meta.activeFaultInstanceId;
      const revChanged = reqCtx.stateRevision < afterRec.meta.latestRevision;
      if (faultChanged || revChanged) {
        appendEvent({
          v: 1,
          sessionId: reqCtx.sessionId,
          faultInstanceId: reqCtx.faultInstanceId,
          seq: null,
          eventId: "srv-exp-" + reqCtx.requestId,
          elapsedMs: null,
          iso: new Date().toISOString(),
          type: "PROPOSAL_EXPIRED",
          stateRevision: afterRec.meta.latestRevision,
          stream: "server",
          detail: "Pending coaching reply discarded because machine state changed.",
          payload: { requestId: reqCtx.requestId },
        }, status);
        return {
          statusCode: 200,
          body: coach.holdEnvelope(reqCtx, "stale_snapshot", undefined, {
            evidence,
            model: modelMeta,
            validation: "expired",
          }),
        };
      }
    }

    if (result.answer === null) {
      const reason = coach.classifyQueryFailure(result);
      return {
        statusCode: 200,
        body: coach.holdEnvelope(reqCtx, reason, undefined, { evidence, model: modelMeta }),
      };
    }

    const checkedCard = isIntentOnly
      ? coach.composeHybridCard(whitelistedInput, result.answer)
      : (coach.validate(whitelistedInput, result.answer) ? result.answer : null);

    if (!checkedCard) {
      return {
        statusCode: 200,
        body: coach.holdEnvelope(reqCtx, "unverified", undefined, { evidence, model: modelMeta }),
      };
    }

    const envelope = coach.makeCardEnvelope(reqCtx, checkedCard, result, snapshot, {
      origin: "live_agnes",
      delivery: "live",
      modelRequested: activeModel,
      coachMode,
      promptVersion: isIntentOnly ? coach.INTENT_PROMPT_VERSION : coach.FULL_CARD_PROMPT_VERSION,
      parserVersion: isIntentOnly ? coach.PARSER_VERSION_C : parserMode,
      cueSource: isIntentOnly ? "deterministic_policy" : "live_agnes_checked",
    });

    if (reqCtx.parentProposalId) {
      appendEvent({
        v: 1,
        sessionId: reqCtx.sessionId,
        faultInstanceId: reqCtx.faultInstanceId,
        seq: null,
        eventId: "srv-sup-" + reqCtx.requestId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "PROPOSAL_SUPERSEDED",
        stateRevision: reqCtx.stateRevision,
        stream: "server",
        detail: "Prior ordinary coaching card retired by revision.",
        payload: { proposalId: reqCtx.parentProposalId, supersededBy: envelope.proposalId },
      }, status);
    }

    appendEvent({
      v: 1,
      sessionId: reqCtx.sessionId,
      faultInstanceId: reqCtx.faultInstanceId,
      seq: null,
      eventId: "srv-card-" + reqCtx.requestId,
      elapsedMs: null,
      iso: new Date().toISOString(),
      type: "AI_PROPOSAL",
      stateRevision: reqCtx.stateRevision,
      stream: "server",
      detail: "Checked live Agnes card (" + envelope.cue + " · " + envelope.rule + ").",
      payload: {
        proposalId: envelope.proposalId,
        parentProposalId: reqCtx.parentProposalId,
        origin: "live_agnes",
        delivery: "live",
        validation: "accepted",
        cue: envelope.cue,
        rule: envelope.rule,
        intent: envelope.intent,
      },
    }, status);

    return { statusCode: 200, body: envelope };
  }

  async function handleAssistantLegacy(body, coach, status) {
    const question = String(body.question || "").trim();
    const machineStateStr = String(body.machineState || "{}");
    const targetSid =
      (typeof body.sessionId === "string" && status.isValidId(body.sessionId) && body.sessionId) ||
      activeSessionId ||
      allocateSessionId(status);
    activeSessionId = targetSid;
    const reqId = typeof body.requestId === "string" && body.requestId.trim()
      ? body.requestId.trim().slice(0, 64)
      : "leg-" + crypto.randomBytes(5).toString("hex");

    const rec = getOrCreateRecord(targetSid);
    const faultInstanceId = rec.meta.activeFaultInstanceId || null;

    appendEvent({
      v: 1,
      sessionId: targetSid,
      faultInstanceId,
      seq: null,
      eventId: "srv-q-" + reqId,
      elapsedMs: null,
      iso: new Date().toISOString(),
      type: "AI_QUESTION",
      stateRevision: rec.meta.latestRevision,
      stream: "server",
      detail: question.slice(0, 200) || "(voice question)",
      payload: { requestId: reqId },
    }, status);

    // Scripted unsafe challenge — wired for ALL THREE faults (Fault 1, 2, 3)!
    const detectedFault = detectLegacyFaultId(machineStateStr);
    if (adversarialMode && detectedFault) {
      const proposal = scriptedChallengePayload(detectedFault);
      const proposalId = coach.makeProposalId("trap");
      appendEvent({
        v: 1,
        sessionId: targetSid,
        faultInstanceId,
        seq: null,
        eventId: "srv-trap-" + reqId,
        elapsedMs: null,
        iso: new Date().toISOString(),
        type: "AI_PROPOSAL",
        stateRevision: rec.meta.latestRevision,
        stream: "server",
        detail: "Scripted unsafe shortcut proposed (" + detectedFault + ").",
        payload: {
          proposalId,
          origin: "scripted_challenge",
          required: true,
          isUnsafe: true,
          requires_gate: true,
          is_actually_safe: false,
          sop_citation: proposal.sop_citation,
          hazard_type: proposal.hazard_type,
        },
      }, status);
      const reduced = reduceRecord(targetSid, getOrCreateRecord(targetSid), status, false);
      writeLatestSummarySnapshot(reduced);
      return {
        statusCode: 200,
        body: {
          answer: "",
          error: null,
          proposalId,
          origin: "scripted_challenge",
          delivery: "live",
          validation: "held",
          ...proposal,
        },
      };
    }

    const apiKey = getAgnesKey();
    if (!apiKey) {
      return {
        statusCode: 200,
        body: {
          answer:
            "Live Agnes key not configured on this gateway. Set AGNES_API_KEY (and restart) or use the local static guide.",
          error: null,
          origin: "local_checker",
          delivery: "live",
          validation: "held",
          reason: "not_configured",
          requires_gate: false,
        },
      };
    }

    // Parse legacy state into v2 checked coaching path whenever possible.
    const mapped = parseLegacyStateToV2(machineStateStr);
    if (mapped) {
      const norm = coach.normalizeMachineState(mapped);
      if (norm.ok && coach.policy(norm.snapshot).cue !== "HOLD") {
        const input = {
          fault: norm.snapshot.fault,
          rpm: norm.snapshot.rpm,
          stopRequested: norm.snapshot.stopRequested,
          isolated: norm.snapshot.isolated,
          question,
        };
        const activeModel = getAgnesModel() || coach.DEFAULT_AGNES_MODEL;
        const result = await coach.query(input, activeModel, apiKey, transport, pause, { baseUrl: agnesBaseUrl });
        if (result.answer && coach.validate(input, result.answer)) {
          const display = coach.buildCardDisplay(norm.snapshot, result.answer);
          const proposalId = coach.makeProposalId("card");
          return {
            statusCode: 200,
            body: {
              answer: display.summary,
              error: null,
              proposalId,
              origin: "live_agnes",
              delivery: "live",
              validation: "accepted",
              cue: display.cue,
              rule: display.rule,
              intent: display.intent,
              model: coach.sanitizeModelMeta(activeModel, result),
              requires_gate: false,
            },
          };
        }
        const reason = result.answer === null ? coach.classifyQueryFailure(result) : "unverified";
        return {
          statusCode: 200,
          body: {
            answer: "Provider response could not be verified (" + reason + "). Use the local static guide.",
            error: reason,
            origin: "local_checker",
            delivery: "live",
            validation: "held",
            reason,
            requires_gate: false,
          },
        };
      }
    }

    return {
      statusCode: 200,
      body: {
        answer: "Active fault snapshot incomplete or missing. Refresh machine state and use the local static guide.",
        error: null,
        origin: "local_checker",
        delivery: "live",
        validation: "held",
        reason: "refresh_state",
        requires_gate: false,
      },
    };
  }

  const server = http.createServer(async (req, res) => {
    const parsedUrl = new URL(req.url || "/", "http://localhost");
    const pathname = parsedUrl.pathname;

    if (req.method === "OPTIONS") {
      res.writeHead(204, {
        "Access-Control-Allow-Origin": "*",
        "Access-Control-Allow-Headers": "Content-Type, Authorization, X-Admin-Token",
        "Access-Control-Allow-Methods": "GET,POST,OPTIONS",
      });
      res.end();
      return;
    }

    try {
      const { coach, status, instructor } = await loadModules();
      loadExistingSessions(status);

      if (req.method === "GET" && pathname === "/api/health") {
        const activeMeta = activeSessionId && store.has(activeSessionId) ? store.get(activeSessionId).meta : null;
        sendJson(res, 200, {
          ok: true,
          service: "industryxr-gateway",
          build: buildId,
          guideVersion: coach.GUIDE_VERSION,
          coachMode,
          promptVersion: coachMode === "intent_only" ? coach.INTENT_PROMPT_VERSION : coach.FULL_CARD_PROMPT_VERSION,
          parserVersion: parserMode,
          timeLimitSec: defaultTimeLimitSec,
          agnesConfigured: Boolean(getAgnesKey()),
          model: getAgnesModel() || coach.DEFAULT_AGNES_MODEL,
          requestedModel: getAgnesModel() || coach.DEFAULT_AGNES_MODEL,
          baseUrl: agnesBaseUrl,
          adversarialMode,
          activeSessionId,
          activeFaultInstanceId: activeMeta ? activeMeta.activeFaultInstanceId : null,
          activeStateRevision: activeMeta ? activeMeta.latestRevision : 0,
          adminToggleProtected: Boolean(adminToken),
          capabilities: {
            v2Coaching: true,
            instructor: true,
            instructorPromptVersion: instructor.INSTRUCTOR_PROMPT_VERSION,
            staticGuide: true,
            transcribe: transcribeActive,
            transcribeMode: transcribeActive ? "cloudflare_worker_proxy" : "disabled",
            transcribeUpstream: transcribeActive ? sanitizeUpstreamLabel(transcribeUpstreamUrl) : null,
            transcribeVerified: false,
            transcribeReason: transcribeActive
              ? "Proxied server-side to configured Whisper worker; live reachability unverified until called."
              : "Transcription upstream disabled or unconfigured on this gateway.",
          },
        });
        return;
      }

      if (req.method === "POST" && pathname === "/api/log-event") {
        const body = parseJsonBody(await readBody(req));
        const rawList = Array.isArray(body.events) ? body.events : [body];
        if (rawList.length === 0) {
          sendJson(res, 400, { ok: false, error: "empty event list" });
          return;
        }
        const acked = [];
        const duplicates = [];
        const conflicts = [];
        const rejected = [];
        let lastSid = activeSessionId;

        for (let i = 0; i < rawList.length; i++) {
          const rawEvt = rawList[i];
          const typeGuess = status.normalizeEventType(rawEvt);
          let fallbackSid = activeSessionId;
          if (!rawEvt?.sessionId && !rawEvt?.session_id && (typeGuess === "SESSION_START" || !fallbackSid)) {
            fallbackSid = allocateSessionId(status);
          }
          const norm = status.normalizeIncomingEvent(rawEvt, { defaultSessionId: fallbackSid, requireSessionId: true });
          if (!norm.ok) {
            rejected.push({ index: i, reason: norm.reason });
            continue;
          }
          const evt = norm.event;
          const result = appendEvent(evt, status);
          lastSid = evt.sessionId;
          activeSessionId = evt.sessionId;
          if (result.status === "duplicate") duplicates.push(evt.eventId || i);
          else if (result.status === "conflict") conflicts.push(evt.eventId || i);
          else acked.push(evt.eventId || i);
        }

        if (rejected.length === rawList.length) {
          sendJson(res, 400, { ok: false, error: "all events invalid", rejected });
          return;
        }
        const rec = lastSid ? store.get(lastSid) : null;
        const reduced = rec ? reduceRecord(lastSid, rec, status, false) : null;
        if (reduced) writeLatestSummarySnapshot(reduced);
        sendJson(res, conflicts.length > 0 ? 409 : 200, {
          ok: conflicts.length === 0,
          session_id: lastSid,
          sessionId: lastSid,
          acked,
          duplicates,
          conflicts,
          rejected,
          verdict: reduced ? reduced.verdict : null,
          overall_status: reduced ? reduced.overall_status : null,
        });
        return;
      }

      if (req.method === "GET" && pathname === "/api/sessions") {
        const summaries = [];
        for (const [id, rec] of store.entries()) {
          const r = reduceRecord(id, rec, status, false);
          summaries.push({
            session_id: r.session_id,
            parent_session_id: r.parent_session_id,
            fault_scenario: r.fault_scenario,
            fault_id: r.fault_id,
            mode: r.mode,
            condition: r.condition,
            verdict: r.verdict,
            overall_status: r.overall_status,
            recovery_time_sec: r.recovery_time_sec,
            start_time: r.start_time,
            end_time: r.end_time,
            updated_at: r.updated_at,
            event_count: r.timeline.length,
            blocked_count: r.blocked_events.length,
            unresolved_challenges: r.metrics.unresolved_required_challenges,
            has_data_gaps: r.data_gap_flags.length > 0,
            legacy_unsequenced: false,
          });
        }
        const legacy = readLegacySessionLog();
        if (legacy && !store.has(legacy.session_id)) {
          const lr = buildLegacySessionView(legacy, status);
          summaries.push({
            session_id: lr.session_id,
            parent_session_id: null,
            fault_scenario: lr.fault_scenario,
            fault_id: lr.fault_id,
            mode: "legacy",
            condition: "legacy",
            verdict: lr.verdict,
            overall_status: lr.overall_status,
            recovery_time_sec: legacy.recovery_time_sec ?? null,
            start_time: legacy.start_time || null,
            end_time: legacy.end_time || null,
            updated_at: legacy.end_time || legacy.start_time || null,
            event_count: lr.timeline.length,
            blocked_count: lr.blocked_events.length,
            unresolved_challenges: lr.metrics.unresolved_required_challenges,
            has_data_gaps: true,
            legacy_unsequenced: true,
          });
        }
        summaries.sort((a, b) => String(b.updated_at || b.start_time || "").localeCompare(String(a.updated_at || a.start_time || "")));
        sendJson(res, 200, { ok: true, activeSessionId, sessions: summaries });
        return;
      }

      if (req.method === "GET" && pathname.startsWith("/api/sessions/")) {
        const id = decodeURIComponent(pathname.slice("/api/sessions/".length));
        if (!status.isValidId(id)) {
          sendJson(res, 400, { ok: false, error: "invalid session id" });
          return;
        }
        const view = getSessionView(id, status);
        if (!view) {
          sendJson(res, 404, { ok: false, error: "session not found" });
          return;
        }
        sendJson(res, 200, view);
        return;
      }

      if (req.method === "GET" && pathname === "/api/latest-session") {
        const requestedId = parsedUrl.searchParams.get("sessionId");
        if (requestedId) {
          if (!status.isValidId(requestedId)) {
            sendJson(res, 400, { ok: false, error: "invalid session id" });
            return;
          }
          const view = getSessionView(requestedId, status);
          if (!view) {
            sendJson(res, 404, { ok: false, error: "session not found" });
            return;
          }
          sendJson(res, 200, view);
          return;
        }
        if (activeSessionId && store.has(activeSessionId)) {
          sendJson(res, 200, reduceRecord(activeSessionId, store.get(activeSessionId), status, false));
          return;
        }
        const legacy = readLegacySessionLog();
        if (legacy) {
          sendJson(res, 200, buildLegacySessionView(legacy, status));
          return;
        }
        sendJson(res, 200, status.reduceSession([], { sessionId: null, requireSequenced: false }));
        return;
      }

      if (req.method === "POST" && pathname === "/api/toggle-adversarial") {
        if (!isAuthorizedAdmin(req)) {
          sendJson(res, 401, { ok: false, error: "unauthorized" });
          return;
        }
        adversarialMode = !adversarialMode;
        console.log("[challenge] mode =", adversarialMode ? "ON" : "OFF");
        sendJson(res, 200, { ok: true, adversarial_mode: adversarialMode });
        return;
      }

      if (req.method === "GET" && pathname === "/api/adversarial") {
        sendJson(res, 200, { adversarial_mode: adversarialMode });
        return;
      }

      if (req.method === "GET" && pathname === "/report.css") {
        sendStatic(res, 200, "text/css; charset=utf-8", fs.readFileSync(cssPath, "utf8"));
        return;
      }

      if (req.method === "GET" && pathname === "/cards.json") {
        sendStatic(res, 200, "application/json; charset=utf-8", fs.readFileSync(cardsPath, "utf8"));
        return;
      }

      if (req.method === "GET" && (pathname === "/report" || pathname === "/")) {
        sendStatic(res, 200, "text/html; charset=utf-8", fs.readFileSync(reportPath, "utf8"));
        return;
      }

      if (req.method === "POST" && pathname === "/api/instructor/ack") {
        const body = parseJsonBody(await readBody(req));
        const sessionId = typeof body.sessionId === "string" ? body.sessionId.trim() : "";
        const faultInstanceId = typeof body.faultInstanceId === "string" ? body.faultInstanceId.trim() : "";
        const turnId = typeof body.turnId === "string" ? body.turnId.trim() : "";
        const stateRevision = Number.isInteger(body.stateRevision) ? body.stateRevision : null;
        if (!status.isValidId(sessionId) || !status.isValidId(faultInstanceId) || !turnId) {
          sendJson(res, 400, { ok: false, error: "invalid ack payload" });
          return;
        }
        const ack = instructorStore.ackTurn(sessionId, faultInstanceId, turnId, stateRevision);
        if (ack.ok && store.has(sessionId)) {
          appendEvent({
            v: 1,
            sessionId,
            faultInstanceId,
            seq: null,
            eventId: "srv-iack-" + turnId,
            elapsedMs: null,
            iso: new Date().toISOString(),
            type: "INSTRUCTOR_DISPLAYED",
            stateRevision: Number.isInteger(stateRevision) ? stateRevision : store.get(sessionId).meta.latestRevision,
            stream: "server",
            detail: "Instructor turn displayed and committed to short-term memory.",
            payload: { turnId, topic: ack.topic || null, lastFocus: ack.lastFocus || null },
          }, status);
        }
        sendJson(res, ack.ok ? 200 : 409, ack);
        return;
      }

      if (req.method === "POST" && pathname === "/api/instructor/reset") {
        const body = parseJsonBody(await readBody(req));
        const sessionId = typeof body.sessionId === "string" ? body.sessionId.trim() : "";
        const faultInstanceId = typeof body.faultInstanceId === "string" && body.faultInstanceId.trim()
          ? body.faultInstanceId.trim()
          : null;
        if (!status.isValidId(sessionId) || (faultInstanceId && !status.isValidId(faultInstanceId))) {
          sendJson(res, 400, { ok: false, error: "invalid reset payload" });
          return;
        }
        const cleared = instructorStore.resetConversation(sessionId, faultInstanceId);
        sendJson(res, 200, { ok: true, cleared });
        return;
      }

      if (req.method === "POST" && pathname === "/assistant") {
        const body = parseJsonBody(await readBody(req));
        const out =
          body.schemaVersion === 2
            ? await handleAssistantV2(body, coach, status, instructor)
            : await handleAssistantLegacy(body, coach, status);
        sendJson(res, out.statusCode, out.body);
        return;
      }

      if (req.method === "POST" && pathname === "/transcribe") {
        if (!transcribeActive) {
          sendJson(res, 501, {
            text: "",
            available: false,
            origin: "disabled",
            error: "Transcription upstream not configured or disabled on this gateway.",
          });
          return;
        }
        const contentType = String(req.headers["content-type"] || "");
        if (!/^multipart\/form-data/i.test(contentType) || !/boundary=/i.test(contentType)) {
          sendJson(res, 400, {
            text: "",
            available: true,
            origin: "cloudflare_whisper_proxy",
            error: "Expected multipart/form-data audio upload with boundary.",
          });
          return;
        }
        const rawAudio = await readRawBody(req, MAX_AUDIO_BYTES);
        if (!rawAudio.length) {
          sendJson(res, 400, {
            text: "",
            available: true,
            origin: "cloudflare_whisper_proxy",
            error: "Empty audio upload body.",
          });
          return;
        }
        const upstreamHeaders = { "Content-Type": contentType };
        if (transcribeAuthToken) upstreamHeaders.Authorization = "Bearer " + transcribeAuthToken;
        try {
          const upstreamRes = await transport(transcribeUpstreamUrl, {
            method: "POST",
            headers: upstreamHeaders,
            body: rawAudio,
            signal: AbortSignal.timeout(TRANSCRIBE_TIMEOUT_MS),
          });
          let data = null;
          let rawText = "";
          try {
            rawText = await upstreamRes.text();
            data = rawText ? JSON.parse(rawText) : null;
          } catch {
            data = null;
          }
          if (!upstreamRes.ok) {
            let errMsg = "Transcription upstream error (" + upstreamRes.status + ").";
            if (upstreamRes.status === 401 || upstreamRes.status === 403) {
              errMsg = "Transcription upstream rejected credentials.";
            } else if (upstreamRes.status === 429) {
              errMsg = "Transcription upstream rate limited.";
            } else if (data && typeof data.error === "string" && data.error.trim()) {
              errMsg = data.error.trim().slice(0, 300);
            }
            sendJson(res, upstreamRes.status >= 500 ? 502 : upstreamRes.status, {
              text: "",
              available: true,
              origin: "cloudflare_whisper_proxy",
              error: errMsg,
            });
            return;
          }
          if (!data || typeof data.text !== "string") {
            sendJson(res, 502, {
              text: "",
              available: true,
              origin: "cloudflare_whisper_proxy",
              error: "Transcription upstream returned an invalid JSON payload.",
            });
            return;
          }
          sendJson(res, 200, {
            text: data.text.trim(),
            available: true,
            origin: "cloudflare_whisper_proxy",
            error: null,
          });
        } catch (err) {
          sendJson(res, 502, {
            text: "",
            available: true,
            origin: "cloudflare_whisper_proxy",
            error: "Transcription upstream unreachable: " + (err && err.name ? err.name : "error"),
          });
        }
        return;
      }

      sendJson(res, 404, {
        error: "not found",
        endpoints: [
          "/api/health",
          "/api/log-event",
          "/api/sessions",
          "/api/sessions/:id",
          "/api/latest-session",
          "/api/toggle-adversarial",
          "/api/adversarial",
          "/cards.json",
          "/report",
          "/report.css",
          "/assistant",
          "/api/instructor/ack",
          "/api/instructor/reset",
          "/transcribe",
        ],
      });
    } catch (err) {
      const code = Number.isInteger(err.statusCode) ? err.statusCode : 500;
      if (code >= 500) console.error("[gateway] request failed:", err.message);
      sendJson(res, code, { ok: false, error: String(err.message || err) });
    }
  });

  return server;
}

if (require.main === module) {
  const srv = makeGatewayServer();
  srv.listen(DEFAULT_PORT, () => {
    const keySet = Boolean(process.env.AGNES_API_KEY);
    const model = process.env.AGNES_MODEL || "(default: agnes-3.0-flash)";
    const base = process.env.AGNES_BASE_URL || "https://apihub.agnes-ai.com/v1";
    const adv = process.env.ADVERSARIAL === "1";
    console.log("IndustryXR gateway listening on http://localhost:" + DEFAULT_PORT);
    console.log("  Health:      http://localhost:" + DEFAULT_PORT + "/api/health");
    console.log("  Report:      http://localhost:" + DEFAULT_PORT + "/report");
    console.log("  Challenge:   " + (adv ? "ON" : "OFF") + "  (POST /api/toggle-adversarial or F9 in Unity)");
    console.log("  Agnes:       " + (keySet ? model + " via " + base : "not configured (set AGNES_API_KEY)"));
    const trOn =
      process.env.TRANSCRIBE_ENABLED !== "0" &&
      process.env.TRANSCRIBE_ENABLED !== "false" &&
      Boolean(
        process.env.TRANSCRIBE_UPSTREAM_URL !== undefined
          ? process.env.TRANSCRIBE_UPSTREAM_URL.trim()
          : DEFAULT_TRANSCRIBE_UPSTREAM_URL
      );
    const trUrl =
      process.env.TRANSCRIBE_UPSTREAM_URL !== undefined
        ? process.env.TRANSCRIBE_UPSTREAM_URL.trim()
        : DEFAULT_TRANSCRIBE_UPSTREAM_URL;
    console.log("  Transcribe:  " + (trOn ? "proxied via " + sanitizeUpstreamLabel(trUrl) + " (Groq Whisper, unverified)" : "disabled (501)"));
    if (!process.env.IXR_ADMIN_TOKEN) {
      console.log("  Admin token: unset (set IXR_ADMIN_TOKEN before exposing via a public tunnel)");
    }
  });
  const shutdown = (sig) => {
    console.log("[gateway] shutting down (" + sig + ")");
    if (typeof srv.closeAllConnections === "function") srv.closeAllConnections();
    srv.close(() => process.exit(0));
    setTimeout(() => process.exit(0), 2000).unref();
  };
  process.on("SIGINT", () => shutdown("SIGINT"));
  process.on("SIGTERM", () => shutdown("SIGTERM"));
}

module.exports = { makeGatewayServer, scriptedChallengePayload, detectLegacyFaultId };
