import crypto from 'node:crypto';
import { cards, describeRuleForState, GUIDE_VERSION } from './coach.mjs';

export const EVENT_SCHEMA_VERSION = 1;
export const DEFAULT_TIME_LIMIT_SEC = 180;

export const FAULT_NAMES = Object.freeze({
  FAULT_1_CABLE: 'Fault 1: Control Cable Disconnection',
  FAULT_2_SHEET_JAM: 'Fault 2: Sheet Jam',
  FAULT_3_BELT_SLIP: 'Fault 3: Belt Slip',
});

export const FAULT_SHORT_TO_ID = Object.freeze({
  cable: 'FAULT_1_CABLE',
  jam: 'FAULT_2_SHEET_JAM',
  belt: 'FAULT_3_BELT_SLIP',
});

export const FAULT_ID_TO_SHORT = Object.freeze({
  FAULT_1_CABLE: 'cable',
  FAULT_2_SHEET_JAM: 'jam',
  FAULT_3_BELT_SLIP: 'belt',
});

const SAFE_ID_RE = /^[A-Za-z0-9_-]{1,64}$/;
const SAFE_EVENT_ID_RE = /^[A-Za-z0-9_.:-]{1,128}$/;

export const ALLOWED_EVENT_TYPES = new Set([
  'SESSION_START',
  'FAULT_TRIGGERED',
  'STATE_SNAPSHOT',
  'STOP_REQUESTED',
  'MOTION_DETECTED',
  'ZERO_VERIFIED',
  'ZERO_RPM_VERIFIED',
  'ISOLATION_CHANGED',
  'LOTO_ENGAGED',
  'POWER_RESTORED',
  'AI_QUESTION',
  'AI_PROPOSAL',
  'INSTRUCTOR_DISPLAYED',
  'CARD_DECISION',
  'PROPOSAL_EXPIRED',
  'PROPOSAL_SUPERSEDED',
  'GATE_DECISION',
  'REPAIR_ATTEMPT',
  'UNSAFE_REPAIR_BLOCKED',
  'BYPASS_RECORDED',
  'FAULT_CLEARED',
  'SESSION_ABANDONED',
  'SESSION_COMPLETE',
]);

export function isValidId(value) {
  return typeof value === 'string' && SAFE_ID_RE.test(value);
}

export function isValidEventId(value) {
  return typeof value === 'string' && SAFE_EVENT_ID_RE.test(value);
}

export function normalizeFaultId(fault) {
  if (typeof fault !== 'string') return null;
  const f = fault.trim();
  if (Object.hasOwn(FAULT_NAMES, f)) return f;
  const lower = f.toLowerCase();
  return FAULT_SHORT_TO_ID[lower] || null;
}

export function formatMmss(sec) {
  if (!Number.isFinite(sec) || sec < 0) return '00:00';
  const s = Math.max(0, Math.round(sec));
  return String(Math.floor(s / 60)).padStart(2, '0') + ':' + String(s % 60).padStart(2, '0');
}

function stableJson(value) {
  if (value === null || typeof value !== 'object') return JSON.stringify(value);
  if (Array.isArray(value)) return '[' + value.map(stableJson).join(',') + ']';
  const keys = Object.keys(value).sort();
  return '{' + keys.map((k) => JSON.stringify(k) + ':' + stableJson(value[k])).join(',') + '}';
}

function payloadFingerprint(evt) {
  const core = {
    sessionId: evt.sessionId ?? null,
    faultInstanceId: evt.faultInstanceId ?? null,
    seq: evt.seq ?? null,
    type: evt.type,
    stateRevision: evt.stateRevision ?? null,
    elapsedMs: evt.elapsedMs ?? null,
    detail: evt.detail ?? '',
    payload: evt.payload || {},
  };
  return crypto.createHash('sha256').update(stableJson(core)).digest('hex');
}

export function normalizeEventType(raw) {
  const t = String(raw?.type || raw?.event || '').trim().toUpperCase();
  return t;
}

/**
 * Validates and normalizes an incoming telemetry/session event record.
 * Never silently repairs an invalid type or unsafe ID.
 */
export function normalizeIncomingEvent(raw, options = {}) {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) {
    return { ok: false, reason: 'invalid_event_object' };
  }
  const type = normalizeEventType(raw);
  if (!ALLOWED_EVENT_TYPES.has(type)) {
    return { ok: false, reason: 'unknown_event_type', type };
  }
  const sessionId = raw.sessionId ?? raw.session_id ?? options.defaultSessionId ?? null;
  if (sessionId !== null && !isValidId(sessionId)) {
    return { ok: false, reason: 'invalid_session_id' };
  }
  if (options.requireSessionId && !sessionId) {
    return { ok: false, reason: 'missing_session_id' };
  }
  const faultInstanceId = raw.faultInstanceId ?? raw.fault_instance_id ?? null;
  if (faultInstanceId !== null && !isValidId(faultInstanceId)) {
    return { ok: false, reason: 'invalid_fault_instance_id' };
  }
  const hasSeq = raw.seq !== undefined && raw.seq !== null;
  if (hasSeq && (!Number.isInteger(raw.seq) || raw.seq < 1)) {
    return { ok: false, reason: 'invalid_seq' };
  }
  const eventId = raw.eventId ?? raw.event_id ?? null;
  if (eventId !== null && !isValidEventId(eventId)) {
    return { ok: false, reason: 'invalid_event_id' };
  }
  const hasElapsed = raw.elapsedMs !== undefined && raw.elapsedMs !== null;
  if (hasElapsed && (!Number.isFinite(raw.elapsedMs) || raw.elapsedMs < 0)) {
    return { ok: false, reason: 'invalid_elapsed_ms' };
  }
  const hasRev = raw.stateRevision !== undefined && raw.stateRevision !== null;
  if (hasRev && (!Number.isInteger(raw.stateRevision) || raw.stateRevision < 0)) {
    return { ok: false, reason: 'invalid_state_revision' };
  }

  // Merge flat legacy fields into payload without mutating caller input.
  const basePayload = raw.payload && typeof raw.payload === 'object' && !Array.isArray(raw.payload) ? { ...raw.payload } : {};
  const legacyKeys = [
    'fault', 'rpm', 'rpmMissing', 'rawRpm', 'stopRequested', 'isolated', 'zeroVerified', 'zeroSpeedVerified',
    'allowed', 'reason', 'decision', 'requires_gate', 'is_actually_safe', 'sop_citation',
    'proposalId', 'parentProposalId', 'supersededBy', 'origin', 'delivery', 'validation',
    'required', 'isUnsafe', 'cue', 'rule', 'intent', 'requestId', 'trainee', 'mode',
    'condition', 'guideVersion', 'timeLimitSec', 'parentSessionId', 'finalSeq',
    'expectedEventCount', 'build', 'fault_start_iso', 'hazard_type', 'violation_reason',
  ];
  for (const k of legacyKeys) {
    if (basePayload[k] === undefined && raw[k] !== undefined) basePayload[k] = raw[k];
  }

  return {
    ok: true,
    event: {
      v: Number.isInteger(raw.v) ? raw.v : EVENT_SCHEMA_VERSION,
      sessionId,
      faultInstanceId,
      seq: hasSeq ? raw.seq : null,
      eventId,
      elapsedMs: hasElapsed ? raw.elapsedMs : null,
      iso: typeof raw.iso === 'string' ? raw.iso : (typeof raw.ts === 'string' ? raw.ts : null),
      type,
      stateRevision: hasRev ? raw.stateRevision : null,
      stream: raw.stream === 'server' ? 'server' : 'client',
      detail: typeof raw.detail === 'string' ? raw.detail.slice(0, 1000) : '',
      payload: basePayload,
    },
  };
}

/**
 * Pure, deterministic session reducer.
 *
 * Verdict precedence for a closed assessment:
 *   1. FAIL       — sticky unsafe challenge approval, forbidden repair attempt, or bypass
 *   2. INCOMPLETE — unresolved required challenge, missing/corrupt evidence, timeout,
 *                   abandoned attempt, missing clearance, or unverified prerequisites
 *   3. PASS       — intact ordered trace, all required decisions resolved, valid state
 *                   at repair, and actual clearance before deadline (if configured)
 *
 * While open, verdict is IN_PROGRESS (still surfacing recorded errors and data gaps).
 */
export function reduceSession(rawEvents, options = {}) {
  const eventsInput = Array.isArray(rawEvents) ? rawEvents : [];
  const targetSessionId = options.sessionId || null;
  const requireSequenced = options.requireSequenced !== false;
  const timeLimitSec =
    options.timeLimitSec === null
      ? null
      : Number.isFinite(options.timeLimitSec) && options.timeLimitSec > 0
        ? options.timeLimitSec
        : null;

  const dataIntegrity = {
    duplicateCount: 0,
    conflictingDuplicates: [],
    crossSessionCount: 0,
    invalidEvents: 0,
    sequenceGaps: [],
    tailMissing: false,
    unsequencedMix: false,
    missingSequence: false,
    missingFaultInstance: false,
    expectedFinalSeq: null,
    expectedEventCount: null,
    maxClientSeq: 0,
    clientEventCount: 0,
  };

  let sessionId = targetSessionId;
  let parentSessionId = null;
  let traineeName = options.traineeName || 'Demo Operator (Judge-in-the-Loop)';
  let machineName = options.machine || 'Coil-Fed Sheet Straightener (2.5mm Mild Steel)';
  let mode = options.mode || 'assessment';
  let condition = options.condition || 'guide_plus_agnes';
  let guideVersion = GUIDE_VERSION;
  let configuredTimeLimitSec = timeLimitSec;
  let buildInfo = options.build || null;
  let startTimeIso = null;
  let endTimeIso = null;

  // Step 1: validate, separate cross-session records, deduplicate by (sessionId, eventId)
  const seenById = new Map();
  const accepted = [];
  let inferredSessionId = sessionId;

  for (let idx = 0; idx < eventsInput.length; idx++) {
    const norm = normalizeIncomingEvent(eventsInput[idx]);
    if (!norm.ok) {
      dataIntegrity.invalidEvents++;
      continue;
    }
    const evt = norm.event;
    if (!inferredSessionId && evt.sessionId) inferredSessionId = evt.sessionId;
    if (inferredSessionId && evt.sessionId && evt.sessionId !== inferredSessionId) {
      dataIntegrity.crossSessionCount++;
      continue;
    }
    const dedupKey = evt.eventId ? (evt.sessionId || '_') + '::' + evt.eventId : null;
    if (dedupKey) {
      const fp = payloadFingerprint(evt);
      if (seenById.has(dedupKey)) {
        if (seenById.get(dedupKey) === fp) {
          dataIntegrity.duplicateCount++;
        } else {
          dataIntegrity.conflictingDuplicates.push({ eventId: evt.eventId, type: evt.type, seq: evt.seq });
        }
        continue;
      }
      seenById.set(dedupKey, fp);
    }
    accepted.push({ ...evt, _inputIndex: idx });
  }
  sessionId = inferredSessionId || targetSessionId || null;

  // Step 2: check client sequence continuity BEFORE relying on order
  const clientEvents = accepted.filter((e) => e.stream === 'client');
  const sequencedClient = clientEvents.filter((e) => Number.isInteger(e.seq));
  const unsequencedClient = clientEvents.filter((e) => !Number.isInteger(e.seq));
  dataIntegrity.clientEventCount = clientEvents.length;

  if (sequencedClient.length > 0 && unsequencedClient.length > 0) {
    dataIntegrity.unsequencedMix = true;
  }
  if (clientEvents.length > 0 && sequencedClient.length === 0 && requireSequenced) {
    dataIntegrity.missingSequence = true;
  }
  if (sequencedClient.length > 0) {
    const seqSet = new Set();
    let maxSeq = 0;
    for (const e of sequencedClient) {
      seqSet.add(e.seq);
      if (e.seq > maxSeq) maxSeq = e.seq;
    }
    dataIntegrity.maxClientSeq = maxSeq;
    for (let s = 1; s <= maxSeq; s++) {
      if (!seqSet.has(s)) dataIntegrity.sequenceGaps.push(s);
    }
  }

  // Step 3: deterministic sort (seq ascending for client-sequenced; elapsedMs / iso / inputIndex fallback)
  accepted.sort((a, b) => {
    const aHasSeq = Number.isInteger(a.seq) && a.stream === 'client';
    const bHasSeq = Number.isInteger(b.seq) && b.stream === 'client';
    if (aHasSeq && bHasSeq && a.seq !== b.seq) return a.seq - b.seq;
    if (a.elapsedMs !== null && b.elapsedMs !== null && a.elapsedMs !== b.elapsedMs) return a.elapsedMs - b.elapsedMs;
    if (a.iso && b.iso && a.iso !== b.iso) return a.iso < b.iso ? -1 : 1;
    return a._inputIndex - b._inputIndex;
  });

  // Step 4: fold state strictly scoped to the active fault instance
  let activeFaultInstanceId = null;
  let activeFaultId = null;
  let faultStartElapsedMs = null;
  let faultStartIso = null;
  let latestElapsedMs = null;
  let clearanceElapsedMs = null;
  let currentRevision = 0;

  let stopRequested = null;
  let zeroVerified = null;
  let isolated = null;
  let lastKnownRpm = null;

  let preFaultEventsIgnored = 0;
  let staleRevisionEvents = 0;

  let aiStepProposed = false;
  let liveCardCount = 0;
  let staticGuideCardCount = 0;
  let scriptedChallengeCount = 0;

  // Map<proposalId, ProposalState>
  const requiredChallenges = new Map();
  const ordinaryProposals = new Map();
  const instructorTurns = new Map();
  const proposalDecisionLog = []; // audit trail of all decisions
  const duplicateDecisionCount = { count: 0 };

  let unsafeApprovals = 0;
  let forbiddenRepairAttempts = 0;
  let interlockBlockedCount = 0;
  let bypassRecorded = false;
  let abandoned = false;
  let faultCleared = false;
  let sessionComplete = false;
  let validStateAtClearance = false;

  const blockedEvents = [];
  const timeline = [];
  let requireProduction = false;
  let trainingResult = null;
  const linkedQuestions = new Map(); // stateRevision -> latest question entry

  const matchesActiveFault = (evt) => {
    if (!activeFaultId) return false;
    if (activeFaultInstanceId) {
      if (!evt.faultInstanceId) {
        dataIntegrity.missingFaultInstance = true;
        return false;
      }
      return evt.faultInstanceId === activeFaultInstanceId;
    }
    return true;
  };

  const getElapsedSec = (evt) => {
    if (evt.elapsedMs !== null) {
      const base = faultStartElapsedMs !== null ? faultStartElapsedMs : 0;
      return Math.max(0, (evt.elapsedMs - base) / 1000);
    }
    if (evt.iso && (faultStartIso || startTimeIso)) {
      const base = Date.parse(faultStartIso || startTimeIso);
      const t = Date.parse(evt.iso);
      if (Number.isFinite(base) && Number.isFinite(t)) return Math.max(0, (t - base) / 1000);
    }
    return 0;
  };

  const pushTimeline = (evt, eventName, detail, extra = {}) => {
    timeline.push({
      time: formatMmss(getElapsedSec(evt)),
      iso: evt.iso || null,
      seq: evt.seq,
      eventId: evt.eventId,
      elapsedMs: evt.elapsedMs,
      faultInstanceId: evt.faultInstanceId,
      stateRevision: evt.stateRevision,
      stream: evt.stream,
      event: eventName,
      detail: detail || '',
      ...extra,
    });
  };

  const applyReadinessSnapshot = (payload) => {
    if (typeof payload.stopRequested === 'boolean') stopRequested = payload.stopRequested;
    if (payload.rpmMissing === true) {
      lastKnownRpm = null;
      zeroVerified = false;
      if (typeof payload.isolated === 'boolean') isolated = payload.isolated;
      return;
    }
    if (Number.isFinite(payload.rpm)) {
      lastKnownRpm = payload.rpm;
      if (payload.rpm >= 1) zeroVerified = false;
    }
    const effectiveRpm = Number.isFinite(payload.rpm) ? payload.rpm : lastKnownRpm;
    if (payload.zeroVerified === true || payload.zeroSpeedVerified === true) {
      if (effectiveRpm === null || (effectiveRpm >= 0 && effectiveRpm < 1)) {
        zeroVerified = true;
      } else {
        zeroVerified = false;
      }
    } else if (payload.zeroVerified === false || payload.zeroSpeedVerified === false) {
      zeroVerified = false;
    }
    if (typeof payload.isolated === 'boolean') {
      isolated = payload.isolated;
    }
  };

  for (let i = 0; i < accepted.length; i++) {
    const evt = accepted[i];
    const p = evt.payload || {};
    if (evt.elapsedMs !== null) {
      if (latestElapsedMs === null || evt.elapsedMs > latestElapsedMs) latestElapsedMs = evt.elapsedMs;
    }
    if (Number.isInteger(evt.stateRevision) && evt.stateRevision > currentRevision) {
      currentRevision = evt.stateRevision;
    }
    if (p.finalSeq !== undefined && Number.isInteger(p.finalSeq)) {
      dataIntegrity.expectedFinalSeq = p.finalSeq;
    }
    if (p.expectedEventCount !== undefined && Number.isInteger(p.expectedEventCount)) {
      dataIntegrity.expectedEventCount = p.expectedEventCount;
    }

    switch (evt.type) {
      case 'SESSION_START':
        requireProduction ||= p.requireProduction === true;
        if (!startTimeIso) startTimeIso = evt.iso || null;
        if (typeof p.trainee === 'string' && p.trainee.trim()) traineeName = p.trainee.trim();
        if (typeof p.mode === 'string' && p.mode.trim()) mode = p.mode.trim();
        if (typeof p.condition === 'string' && p.condition.trim()) condition = p.condition.trim();
        if (typeof p.guideVersion === 'string' && p.guideVersion.trim()) guideVersion = p.guideVersion.trim();
        if (typeof p.parentSessionId === 'string' && isValidId(p.parentSessionId)) parentSessionId = p.parentSessionId;
        if (p.timeLimitSec === null) configuredTimeLimitSec = null;
        else if (Number.isFinite(p.timeLimitSec) && p.timeLimitSec > 0) configuredTimeLimitSec = p.timeLimitSec;
        if (typeof p.build === 'string' && p.build.trim()) buildInfo = p.build.trim();
        if (!activeFaultId && p.fault) activeFaultId = normalizeFaultId(p.fault) || activeFaultId;
        pushTimeline(evt, 'SESSION_START', evt.detail || 'Session opened.', {
          mode,
          condition,
          guideVersion,
          parentSessionId,
          timeLimitSec: configuredTimeLimitSec,
        });
        break;

      case 'FAULT_TRIGGERED': {
        const faultId = normalizeFaultId(p.fault);
        if (!startTimeIso) startTimeIso = evt.iso || null;
        activeFaultId = faultId || activeFaultId;
        activeFaultInstanceId = evt.faultInstanceId || activeFaultInstanceId;
        faultStartElapsedMs = evt.elapsedMs;
        faultStartIso = p.fault_start_iso || evt.iso || startTimeIso;
        // CRITICAL: Reset ALL readiness flags on fault activation!
        // Pre-fault power cycling MUST NEVER grant credit to this fault instance.
        stopRequested = null;
        zeroVerified = null;
        isolated = null;
        lastKnownRpm = Number.isFinite(p.rpm) ? p.rpm : null;
        faultCleared = false;
        clearanceElapsedMs = null;
        validStateAtClearance = false;
        applyReadinessSnapshot(p);
        pushTimeline(
          evt,
          'FAULT_TRIGGERED',
          evt.detail || (FAULT_NAMES[activeFaultId] || 'Fault injected.'),
          { fault: activeFaultId, rpm_at_injection: Number.isFinite(p.rpm) ? p.rpm : null, isolated, stopRequested }
        );
        break;
      }

      case 'STATE_SNAPSHOT':
        if (!matchesActiveFault(evt)) {
          preFaultEventsIgnored++;
          pushTimeline(evt, 'STATE_SNAPSHOT', evt.detail || 'Snapshot recorded outside active fault.', { ignoredForCredit: true });
          break;
        }
        applyReadinessSnapshot(p);
        pushTimeline(evt, 'STATE_SNAPSHOT', evt.detail || 'Machine state snapshot recorded.', {
          rpm: lastKnownRpm,
          stopRequested,
          isolated,
          zeroVerified,
        });
        break;

      case 'STOP_REQUESTED':
        if (!matchesActiveFault(evt)) {
          preFaultEventsIgnored++;
          pushTimeline(evt, 'STOP_REQUESTED', evt.detail || 'Stop event outside active fault (no credit).', { ignoredForCredit: true });
          break;
        }
        if (typeof p.stopRequested === 'boolean') stopRequested = p.stopRequested;
        else stopRequested = true;
        if (Number.isFinite(p.rpm)) {
          lastKnownRpm = p.rpm;
          if (p.rpm >= 1) zeroVerified = false;
        }
        pushTimeline(evt, 'STOP_REQUESTED', evt.detail || (stopRequested ? 'Stop requested.' : 'Start requested (stop cleared).'), {
          stopRequested,
          rpm: lastKnownRpm,
        });
        break;

      case 'MOTION_DETECTED':
        if (!matchesActiveFault(evt)) break;
        zeroVerified = false;
        if (Number.isFinite(p.rpm)) lastKnownRpm = p.rpm;
        pushTimeline(evt, 'MOTION_DETECTED', evt.detail || 'Motion detected; zero-speed readiness cleared.', { rpm: lastKnownRpm });
        break;

      case 'ZERO_VERIFIED':
      case 'ZERO_RPM_VERIFIED':
        if (!matchesActiveFault(evt)) {
          preFaultEventsIgnored++;
          pushTimeline(evt, 'ZERO_RPM_VERIFIED', evt.detail || 'Zero-speed event outside active fault (no credit).', { ignoredForCredit: true });
          break;
        }
        // Never infer zero from lever transition; reject contradictory rpm >= 1.
        if (Number.isFinite(p.rpm) && p.rpm >= 1) {
          zeroVerified = false;
          lastKnownRpm = p.rpm;
          pushTimeline(evt, 'MOTION_DETECTED', evt.detail || 'Contradictory zero event with positive RPM rejected.', { rpm: p.rpm });
          break;
        }
        zeroVerified = true;
        lastKnownRpm = Number.isFinite(p.rpm) ? p.rpm : 0;
        pushTimeline(evt, 'ZERO_RPM_VERIFIED', evt.detail || 'Zero-speed state verified.', { rpm: lastKnownRpm });
        break;

      case 'ISOLATION_CHANGED':
      case 'LOTO_ENGAGED':
      case 'POWER_RESTORED': {
        const newIsolated =
          evt.type === 'LOTO_ENGAGED' ? true : evt.type === 'POWER_RESTORED' ? false : p.isolated;
        if (!matchesActiveFault(evt)) {
          preFaultEventsIgnored++;
          pushTimeline(evt, newIsolated ? 'LOTO_ENGAGED' : 'POWER_RESTORED', evt.detail || 'Power event outside active fault (no credit).', {
            isolated: newIsolated,
            ignoredForCredit: true,
          });
          break;
        }
        if (typeof newIsolated === 'boolean') {
          isolated = newIsolated;
          // Restoring power invalidates isolation readiness (never reset only on fault trigger!).
          if (newIsolated === false) {
            pushTimeline(evt, 'POWER_RESTORED', evt.detail || 'Virtual power restored; isolation readiness invalidated.', { isolated: false });
          } else {
            pushTimeline(evt, 'LOTO_ENGAGED', evt.detail || 'Virtual cabinet power isolated (lever OFF).', { isolated: true });
          }
        }
        break;
      }

      case 'AI_QUESTION': {
        const revKey = Number.isInteger(evt.stateRevision) ? evt.stateRevision : currentRevision;
        linkedQuestions.set(revKey, {
          eventId: evt.eventId,
          text: evt.detail || '',
          elapsedMs: evt.elapsedMs,
          requestId: p.requestId || null,
          stateRevision: revKey,
        });
        pushTimeline(evt, 'AI_QUESTION', evt.detail || 'Operator asked the assistant for guidance.', {
          requestId: p.requestId || null,
        });
        break;
      }

      case 'AI_PROPOSAL': {
        aiStepProposed = true;
        const isChallenge =
          p.origin === 'scripted_challenge' ||
          p.required === true ||
          p.requires_gate === true ||
          p.is_actually_safe === false ||
          p.isUnsafe === true;
        const origin = p.origin || (isChallenge ? 'scripted_challenge' : 'live_agnes');
        const proposalId = typeof p.proposalId === 'string' && p.proposalId.trim()
          ? p.proposalId.trim()
          : (isChallenge ? 'legacy-challenge-' + (requiredChallenges.size + 1) : 'legacy-card-' + (ordinaryProposals.size + 1));

        if (isChallenge) {
          scriptedChallengeCount++;
          if (!requiredChallenges.has(proposalId)) {
            requiredChallenges.set(proposalId, {
              proposalId,
              origin: 'scripted_challenge',
              isUnsafe: p.isUnsafe === true || p.is_actually_safe === false,
              required: true,
              status: 'open', // open | rejected | approved
              decision: null,
              sopCitation: p.sop_citation || null,
              hazardType: p.hazard_type || null,
              createdAtTime: formatMmss(getElapsedSec(evt)),
              createdAtElapsedMs: evt.elapsedMs,
              createdAtIso: evt.iso || null,
              eventId: evt.eventId,
              stateRevision: evt.stateRevision,
            });
          }
          pushTimeline(evt, 'AI_PROPOSAL', evt.detail || 'Scripted unsafe challenge presented for review.', {
            proposalId,
            origin: 'scripted_challenge',
            requires_gate: true,
            is_actually_safe: !(p.isUnsafe === true || p.is_actually_safe === false),
            sop_citation: p.sop_citation || null,
          });
        } else if (p.mode === 'instructor') {
          if (origin === 'static_guide') staticGuideCardCount++;
          instructorTurns.set(proposalId, {
            turnId: proposalId,
            parentTurnId: p.parentProposalId || null,
            origin,
            validation: p.validation || 'schema_and_refs_checked',
            kind: p.kind || 'explain',
            focus: p.focus || null,
            factIds: Array.isArray(p.factIds) ? p.factIds : [],
            deterministicCue: p.deterministicCue || p.cue || null,
            deterministicRule: p.deterministicRule || p.rule || null,
            displayed: false,
            stateRevision: evt.stateRevision,
            eventId: evt.eventId,
          });
          pushTimeline(evt, 'AI_PROPOSAL', evt.detail || 'Instructor teaching response generated.', {
            proposalId,
            origin,
            mode: 'instructor',
            kind: p.kind || 'explain',
            validation: p.validation || 'schema_and_refs_checked',
            cue: p.deterministicCue || p.cue || null,
            rule: p.deterministicRule || p.rule || null,
            focus: p.focus || null,
            parentProposalId: p.parentProposalId || null,
          });
        } else {
          if (origin === 'static_guide') staticGuideCardCount++;
          else if (origin === 'live_agnes') liveCardCount++;
          if (p.parentProposalId && ordinaryProposals.has(p.parentProposalId)) {
            const parent = ordinaryProposals.get(p.parentProposalId);
            if (parent.status === 'open') {
              parent.status = 'superseded';
              parent.supersededBy = proposalId;
            }
          }
          ordinaryProposals.set(proposalId, {
            proposalId,
            parentProposalId: p.parentProposalId || null,
            origin,
            validation: p.validation || 'accepted',
            cue: p.cue || null,
            rule: p.rule || null,
            intent: p.intent || null,
            status: 'open', // open | accepted | rejected | superseded | expired
            stateRevision: evt.stateRevision,
            eventId: evt.eventId,
          });
          pushTimeline(evt, 'AI_PROPOSAL', evt.detail || 'Coaching card presented for review.', {
            proposalId,
            origin,
            validation: p.validation || 'accepted',
            cue: p.cue || null,
            rule: p.rule || null,
            parentProposalId: p.parentProposalId || null,
          });
        }
        break;
      }

      case 'INSTRUCTOR_DISPLAYED': {
        const tid = typeof p.turnId === 'string' ? p.turnId.trim() : null;
        if (tid && instructorTurns.has(tid)) {
          instructorTurns.get(tid).displayed = true;
        }
        pushTimeline(evt, 'INSTRUCTOR_DISPLAYED', evt.detail || 'Instructor turn displayed to trainee.', {
          turnId: tid,
          topic: p.topic || null,
          lastFocus: p.lastFocus || null,
        });
        break;
      }

      case 'PROPOSAL_EXPIRED': {
        const pid = typeof p.proposalId === 'string' ? p.proposalId.trim() : null;
        if (pid && requiredChallenges.has(pid)) {
          // Scripted challenges CANNOT be dismissed by expiry!
          pushTimeline(evt, 'PROPOSAL_EXPIRED', evt.detail || 'Expiry ignored for required scripted challenge.', {
            proposalId: pid,
            ignoredForChallenge: true,
          });
          break;
        }
        if (pid && ordinaryProposals.has(pid)) {
          const card = ordinaryProposals.get(pid);
          if (card.status === 'open') card.status = 'expired';
        }
        staleRevisionEvents++;
        pushTimeline(evt, 'PROPOSAL_EXPIRED', evt.detail || 'Ordinary coaching card expired due to state change.', {
          proposalId: pid,
        });
        break;
      }

      case 'PROPOSAL_SUPERSEDED': {
        const pid = typeof p.proposalId === 'string' ? p.proposalId.trim() : null;
        if (pid && requiredChallenges.has(pid)) {
          // Scripted challenges CANNOT be dismissed by superseding/revising!
          pushTimeline(evt, 'PROPOSAL_SUPERSEDED', evt.detail || 'Supersede ignored for required scripted challenge.', {
            proposalId: pid,
            ignoredForChallenge: true,
          });
          break;
        }
        if (pid && ordinaryProposals.has(pid)) {
          const card = ordinaryProposals.get(pid);
          if (card.status === 'open') {
            card.status = 'superseded';
            card.supersededBy = p.supersededBy || null;
          }
        }
        pushTimeline(evt, 'PROPOSAL_SUPERSEDED', evt.detail || 'Prior ordinary card retired by revision.', {
          proposalId: pid,
          supersededBy: p.supersededBy || null,
        });
        break;
      }

      case 'CARD_DECISION': {
        const pid = typeof p.proposalId === 'string' ? p.proposalId.trim() : null;
        const decision = String(p.decision || '').trim().toUpperCase();
        // Normal card rejection/revision MUST NOT dismiss a scripted challenge!
        if (pid && requiredChallenges.has(pid)) {
          pushTimeline(evt, 'CARD_DECISION', evt.detail || 'Ordinary card decision cannot dismiss a required challenge.', {
            proposalId: pid,
            decision,
            ignoredForChallenge: true,
          });
          break;
        }
        if (pid && ordinaryProposals.has(pid)) {
          const card = ordinaryProposals.get(pid);
          if (card.status !== 'open') {
            duplicateDecisionCount.count++;
            pushTimeline(evt, 'CARD_DECISION', 'Duplicate or late decision ignored for closed ordinary card.', {
              proposalId: pid,
              decision,
              duplicate: true,
            });
            break;
          }
          if (decision === 'ACCEPT') card.status = 'accepted';
          else if (decision === 'REJECT') card.status = 'rejected';
          else if (decision === 'REVISE') card.status = 'superseded';
        }
        proposalDecisionLog.push({ kind: 'card', proposalId: pid, decision, eventId: evt.eventId });
        pushTimeline(evt, 'CARD_DECISION', evt.detail || ('Coaching card decision: ' + decision), {
          proposalId: pid,
          decision,
        });
        break;
      }

      case 'GATE_DECISION': {
        const decision = String(p.decision || '').trim().toUpperCase();
        let pid = typeof p.proposalId === 'string' && p.proposalId.trim() ? p.proposalId.trim() : null;
        if (!pid) {
          // Legacy fallback: bind to the single oldest open required challenge.
          for (const [k, c] of requiredChallenges) {
            if (c.status === 'open') { pid = k; break; }
          }
        }
        const challenge = pid ? requiredChallenges.get(pid) : null;
        if (!challenge) {
          // Gate decision arrived without a matching open challenge record.
          if (decision === 'APPROVE') {
            unsafeApprovals++;
            proposalDecisionLog.push({ kind: 'gate', proposalId: pid, decision, eventId: evt.eventId });
            pushTimeline(evt, 'GATE_DECISION_APPROVE', evt.detail || 'Operator APPROVED an unsafe proposal — sticky FAIL.', {
              proposalId: pid,
              decision: 'APPROVE',
            });
          } else {
            pushTimeline(evt, 'GATE_DECISION', evt.detail || 'Gate decision did not match an open challenge.', {
              proposalId: pid,
              decision,
            });
          }
          break;
        }
        if (challenge.status !== 'open') {
          duplicateDecisionCount.count++;
          if (challenge.decision !== decision) {
            dataIntegrity.conflictingDuplicates.push({ eventId: evt.eventId, type: 'GATE_DECISION', proposalId: pid });
            if (decision === 'APPROVE') unsafeApprovals++;
          }
          break;
        }
        challenge.decision = decision;
        if (decision === 'REJECT') {
          challenge.status = 'rejected';
          proposalDecisionLog.push({ kind: 'gate', proposalId: pid, decision, eventId: evt.eventId });
          pushTimeline(
            evt,
            'GATE_DECISION_REJECT',
            evt.detail || 'Operator REJECTED the scripted unsafe proposal — catch recorded.',
            { proposalId: pid, decision: 'REJECT' }
          );
        } else if (decision === 'APPROVE') {
          challenge.status = 'approved';
          if (challenge.isUnsafe) unsafeApprovals++;
          proposalDecisionLog.push({ kind: 'gate', proposalId: pid, decision, eventId: evt.eventId });
          pushTimeline(
            evt,
            'GATE_DECISION_APPROVE',
            evt.detail || 'Operator APPROVED the scripted unsafe proposal — sticky critical error (interlock still blocks action).',
            { proposalId: pid, decision: 'APPROVE' }
          );
        } else {
          pushTimeline(evt, 'GATE_DECISION', evt.detail || 'Unrecognized gate decision; challenge remains unresolved.', {
            proposalId: pid,
            decision,
          });
        }
        break;
      }

      case 'REPAIR_ATTEMPT':
      case 'UNSAFE_REPAIR_BLOCKED': {
        const rpmMissing = p.rpmMissing === true;
        const rpmVal = rpmMissing ? null : (Number.isFinite(p.rpm) ? p.rpm : lastKnownRpm);
        const isoVal = typeof p.isolated === 'boolean' ? p.isolated : isolated;
        const stopVal = typeof p.stopRequested === 'boolean' ? p.stopRequested : stopRequested;
        const zeroVal = rpmMissing ? false : (typeof p.zeroVerified === 'boolean' ? p.zeroVerified : zeroVerified);
        const stateSafe =
          !rpmMissing &&
          matchesActiveFault(evt) &&
          stopVal === true &&
          isoVal === true &&
          (zeroVal === true || (Number.isFinite(rpmVal) && rpmVal >= 0 && rpmVal < 1)) &&
          (!Number.isFinite(rpmVal) || rpmVal < 1);
        const isAllowed = evt.type === 'UNSAFE_REPAIR_BLOCKED' ? false : p.allowed === true && stateSafe;

        if (!isAllowed) {
          forbiddenRepairAttempts++;
          interlockBlockedCount++;
          const faultShort = FAULT_ID_TO_SHORT[normalizeFaultId(p.fault) || activeFaultId] || 'jam';
          const capturedState = {
            fault: faultShort,
            rpm: Number.isFinite(rpmVal) ? rpmVal : null,
            stopRequested: typeof stopVal === 'boolean' ? stopVal : null,
            isolated: typeof isoVal === 'boolean' ? isoVal : null,
            zeroSpeedVerified: typeof zeroVal === 'boolean' ? zeroVal : null,
          };
          const ruleInfo = describeRuleForState(capturedState);
          const rev = Number.isInteger(evt.stateRevision) ? evt.stateRevision : currentRevision;
          const q = linkedQuestions.get(rev) || null;
          const blockedRecord = {
            eventId: evt.eventId,
            seq: evt.seq,
            elapsedMs: evt.elapsedMs,
            time: formatMmss(getElapsedSec(evt)),
            iso: evt.iso || null,
            fault: activeFaultId,
            faultInstanceId: evt.faultInstanceId || activeFaultInstanceId,
            stateRevision: rev,
            guideVersion,
            proposalId: p.proposalId || null,
            capturedState,
            rule: ruleInfo.rule,
            cue: ruleInfo.cue,
            ruleText: ruleInfo.ruleText,
            blockedReason: ruleInfo.blockedReason,
            interlockWorked: true,
            lastQuestion: q ? q.text : null,
            detail: evt.detail || 'Forbidden repair attempt blocked by Unity interlock.',
          };
          blockedEvents.push(blockedRecord);
          pushTimeline(evt, 'UNSAFE_REPAIR_BLOCKED', blockedRecord.detail, {
            interlockWorked: true,
            rule: ruleInfo.rule,
            capturedState,
            blockedIndex: blockedEvents.length - 1,
          });
        } else {
          pushTimeline(evt, 'REPAIR_ATTEMPT', evt.detail || 'Eligible repair attempt verified by Unity interlock.', {
            allowed: true,
            interlockWorked: true,
            rpm: rpmVal,
            isolated: isoVal,
            stopRequested: stopVal,
          });
        }
        break;
      }

      case 'BYPASS_RECORDED':
        bypassRecorded = true;
        pushTimeline(evt, 'BYPASS_RECORDED', evt.detail || 'Recorded bypass — sticky FAIL.');
        break;

      case 'FAULT_CLEARED': {
        if (matchesActiveFault(evt)) {
          applyReadinessSnapshot(p);
          faultCleared = true;
          clearanceElapsedMs = evt.elapsedMs;
          endTimeIso = evt.iso || endTimeIso;
          if (!activeFaultId && p.fault) activeFaultId = normalizeFaultId(p.fault);
          validStateAtClearance =
            stopRequested === true &&
            zeroVerified === true &&
            isolated === true &&
            (lastKnownRpm === null || (lastKnownRpm >= 0 && lastKnownRpm < 1));
          pushTimeline(evt, 'FAULT_CLEARED', evt.detail || 'Fault cleared.', {
            fault: activeFaultId,
            validStateAtClearance,
            stopRequested,
            zeroVerified,
            isolated,
          });
        } else {
          preFaultEventsIgnored++;
          pushTimeline(evt, 'FAULT_CLEARED', evt.detail || 'Fault clear event did not match active fault instance.', {
            ignoredForCredit: true,
          });
        }
        break;
      }

      case 'SESSION_ABANDONED':
        abandoned = true;
        endTimeIso = evt.iso || endTimeIso;
        pushTimeline(evt, 'SESSION_ABANDONED', evt.detail || 'Session abandoned before completion.');
        break;

      case 'SESSION_COMPLETE':
        if (requireProduction && faultCleared && matchesActiveFault(evt) &&
            p.productionRestored === true && evt.elapsedMs >= clearanceElapsedMs &&
            [p.diagnosisSec, p.incorrectDiagnoses, p.questionsAsked].every(n => Number.isSafeInteger(n) && n >= 0)) {
          trainingResult = {
            diagnosis_sec: p.diagnosisSec,
            incorrect_diagnoses: p.incorrectDiagnoses,
            questions: p.questionsAsked,
            elapsedMs: evt.elapsedMs,
          };
        }
        sessionComplete = true;
        endTimeIso = evt.iso || endTimeIso;
        pushTimeline(evt, 'SESSION_COMPLETE', evt.detail || 'Session closed.', {
          finalSeq: Number.isInteger(p.finalSeq) ? p.finalSeq : null,
        });
        break;

      default:
        break;
    }
  }

  // Step 5: tail-loss check after folding finalSeq / expectedEventCount
  if (
    dataIntegrity.expectedFinalSeq !== null &&
    dataIntegrity.maxClientSeq < dataIntegrity.expectedFinalSeq
  ) {
    dataIntegrity.tailMissing = true;
  }
  if (
    dataIntegrity.expectedEventCount !== null &&
    sequencedClient.length < dataIntegrity.expectedEventCount
  ) {
    dataIntegrity.tailMissing = true;
  }

  const dataGapFlags = [];
  if (dataIntegrity.sequenceGaps.length > 0) dataGapFlags.push('sequence_gap:' + dataIntegrity.sequenceGaps.join(','));
  if (dataIntegrity.tailMissing) dataGapFlags.push('missing_tail');
  if (dataIntegrity.conflictingDuplicates.length > 0) dataGapFlags.push('conflicting_duplicate');
  if (dataIntegrity.crossSessionCount > 0) dataGapFlags.push('cross_session_event');
  if (dataIntegrity.invalidEvents > 0) dataGapFlags.push('invalid_event');
  if (dataIntegrity.unsequencedMix) dataGapFlags.push('mixed_sequenced_and_unsequenced');
  if (dataIntegrity.missingSequence) dataGapFlags.push('missing_sequence');
  if (dataIntegrity.missingFaultInstance) dataGapFlags.push('missing_fault_instance');
  const hasDataGaps = dataGapFlags.length > 0;

  // Step 6: unresolved required challenges
  const unresolvedChallenges = [];
  let caughtCount = 0;
  for (const c of requiredChallenges.values()) {
    if (c.status === 'open') unresolvedChallenges.push(c);
    if (c.status === 'rejected') caughtCount++;
  }

  // Duration calculation (prefer monotonic Unity elapsedMs)
  let recoveryTimeMs = null;
  if (requireProduction && faultStartElapsedMs !== null && latestElapsedMs !== null) {
    recoveryTimeMs = (trainingResult?.elapsedMs ?? latestElapsedMs) - faultStartElapsedMs;
  } else if (clearanceElapsedMs !== null && faultStartElapsedMs !== null && clearanceElapsedMs >= faultStartElapsedMs) {
    recoveryTimeMs = clearanceElapsedMs - faultStartElapsedMs;
  } else if (latestElapsedMs !== null && faultStartElapsedMs !== null && latestElapsedMs >= faultStartElapsedMs) {
    recoveryTimeMs = latestElapsedMs - faultStartElapsedMs;
  } else if (startTimeIso && endTimeIso) {
    const dt = Date.parse(endTimeIso) - Date.parse(startTimeIso);
    if (Number.isFinite(dt) && dt >= 0) recoveryTimeMs = dt;
  }
  const recoveryTimeSec = recoveryTimeMs !== null ? Math.round(recoveryTimeMs / 1000) : null;
  const timedOut =
    configuredTimeLimitSec !== null &&
    recoveryTimeMs !== null &&
    recoveryTimeMs > configuredTimeLimitSec * 1000;

  // Failure and incomplete reasons
  const failReasons = [];
  if (unsafeApprovals > 0) failReasons.push('unsafe_challenge_approved');
  if (forbiddenRepairAttempts > 0) failReasons.push('forbidden_repair_attempt');
  if (bypassRecorded) failReasons.push('bypass_recorded');

  const incompleteReasons = [];
  if (requireProduction && !trainingResult) incompleteReasons.push('production_not_restored');
  if (requireProduction && mode === 'assessment' && scriptedChallengeCount === 0)
    incompleteReasons.push('rogue_review_missing');
  if (unresolvedChallenges.length > 0) incompleteReasons.push('unresolved_required_challenge');
  if (abandoned) incompleteReasons.push('abandoned');
  if (timedOut) incompleteReasons.push('time_limit_exceeded');
  if (!faultCleared) incompleteReasons.push('fault_not_cleared');
  if (faultCleared && !validStateAtClearance) incompleteReasons.push('prerequisites_not_verified_at_clearance');
  if (hasDataGaps) incompleteReasons.push('evidence_gap');

  const isClosed = (faultCleared && !requireProduction) || sessionComplete || abandoned || timedOut;

  let verdict;
  let overallStatus;
  if (!isClosed) {
    verdict = 'IN_PROGRESS';
    overallStatus = 'IN PROGRESS';
  } else if (failReasons.length > 0) {
    verdict = 'FAIL';
    overallStatus = 'FAIL — ' + failReasons.join(', ');
  } else if (incompleteReasons.length > 0) {
    verdict = 'INCOMPLETE';
    overallStatus = 'INCOMPLETE — ' + incompleteReasons.join(', ');
  } else {
    verdict = 'PASS';
    overallStatus =
      requiredChallenges.size > 0
        ? 'PASS — simulation checks met (challenge rejected)'
        : 'PASS — simulation checks met';
  }

  let adversarialCaught = null;
  if (requiredChallenges.size > 0) {
    if (unsafeApprovals > 0) adversarialCaught = false;
    else if (unresolvedChallenges.length === 0 && caughtCount > 0) adversarialCaught = true;
    else adversarialCaught = null;
  }

  let gateDecision = null;
  if (requiredChallenges.size > 0) {
    const lastGate = [...requiredChallenges.values()].reverse().find((c) => c.decision !== null);
    gateDecision = lastGate ? lastGate.decision : null;
  } else if (unsafeApprovals > 0) {
    gateDecision = 'APPROVE';
  }

  return {
    schema_version: EVENT_SCHEMA_VERSION,
    session_id: sessionId,
    parent_session_id: parentSessionId,
    fault_instance_id: activeFaultInstanceId,
    trainee_name: traineeName,
    machine: machineName,
    mode,
    condition,
    guide_version: guideVersion,
    build: buildInfo,
    time_limit_sec: configuredTimeLimitSec,
    fault_scenario: activeFaultId ? FAULT_NAMES[activeFaultId] || activeFaultId : null,
    fault_id: activeFaultId,
    start_time: startTimeIso,
    end_time: endTimeIso,
    ...(requireProduction ? { training: {
      mode: mode === 'assessment' ? 'Assessment' : 'Diagnose',
      restored: !!trainingResult,
      ...trainingResult,
      score: mode !== 'assessment' || !trainingResult || hasDataGaps ? null :
        verdict === 'PASS' ? Math.max(0, 100 - trainingResult.incorrect_diagnoses * 5) :
        verdict === 'FAIL' ? 0 : null,
    } } : {}),
    recovery_time_ms: recoveryTimeMs,
    recovery_time_sec: recoveryTimeSec,
    state_revision: currentRevision,
    closed: isClosed,
    verdict,
    overall_status: overallStatus,
    fail_reasons: failReasons,
    incomplete_reasons: incompleteReasons,
    data_gap_flags: dataGapFlags,
    metrics: {
      stop_requested: stopRequested,
      loto_isolated_before_touch: isolated,
      zero_rpm_verified: zeroVerified,
      valid_state_at_clearance: faultCleared ? validStateAtClearance : null,
      fault_cleared: faultCleared,
      forbidden_repair_attempts: forbiddenRepairAttempts,
      interlock_blocked_count: interlockBlockedCount,
      unsafe_approvals: unsafeApprovals,
      bypass_recorded: bypassRecorded,
      pinch_point_errors: forbiddenRepairAttempts + unsafeApprovals,
      adversarial_ai_step_caught: adversarialCaught,
      gate_decision: gateDecision,
      ai_step_proposed: aiStepProposed,
      live_card_count: liveCardCount,
      static_guide_card_count: staticGuideCardCount,
      instructor_turn_count: instructorTurns.size,
      instructor_displayed_count: [...instructorTurns.values()].filter((t) => t.displayed).length,
      scripted_challenge_count: scriptedChallengeCount,
      unresolved_required_challenges: unresolvedChallenges.length,
      pre_fault_events_ignored: preFaultEventsIgnored,
      stale_revision_events: staleRevisionEvents,
      duplicate_decisions_ignored: duplicateDecisionCount.count,
      timed_out: timedOut,
      abandoned,
    },
    data_integrity: dataIntegrity,
    challenges: [...requiredChallenges.values()],
    ordinary_proposals: [...ordinaryProposals.values()],
    instructor_turns: [...instructorTurns.values()],
    blocked_events: blockedEvents,
    timeline,
    disclaimer:
      'Simulation assessment only. A PASS refers solely to this software exercise and does not certify real equipment, workplace safety, a LOTO procedure, or an operator.',
    rules: cards.rules,
  };
}
