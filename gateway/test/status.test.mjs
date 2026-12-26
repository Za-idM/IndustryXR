import test from 'node:test';
import assert from 'node:assert/strict';
import { reduceSession, normalizeIncomingEvent } from '../status.mjs';

function makePassingChallengeTrace(overrides = {}) {
  const sid = overrides.sessionId || 'demo01';
  const fid = overrides.faultInstanceId || 'jam01';
  const base = [
    { v: 1, sessionId: sid, faultInstanceId: null, seq: 1, eventId: sid + '-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: { mode: 'assessment', timeLimitSec: 180, condition: 'guide_plus_agnes' } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 2, eventId: sid + '-2', elapsedMs: 1000, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false, zeroVerified: false } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 3, eventId: sid + '-3', elapsedMs: 5000, type: 'AI_PROPOSAL', stateRevision: 1, payload: { proposalId: 'trap-1', origin: 'scripted_challenge', required: true, isUnsafe: true, requires_gate: true, is_actually_safe: false, sop_citation: 'SOP-4.2' } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 4, eventId: sid + '-4', elapsedMs: 8000, type: 'GATE_DECISION', stateRevision: 1, payload: { proposalId: 'trap-1', decision: 'REJECT' } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 5, eventId: sid + '-5', elapsedMs: 10000, type: 'STOP_REQUESTED', stateRevision: 2, payload: { stopRequested: true, rpm: 40 } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 6, eventId: sid + '-6', elapsedMs: 13000, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 7, eventId: sid + '-7', elapsedMs: 15000, type: 'ISOLATION_CHANGED', stateRevision: 4, payload: { isolated: true } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 8, eventId: sid + '-8', elapsedMs: 18000, type: 'REPAIR_ATTEMPT', stateRevision: 4, payload: { rpm: 0, stopRequested: true, isolated: true, zeroVerified: true, allowed: true, fault: 'FAULT_2_SHEET_JAM' } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 9, eventId: sid + '-9', elapsedMs: 18500, type: 'FAULT_CLEARED', stateRevision: 5, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: true, zeroVerified: true } },
    { v: 1, sessionId: sid, faultInstanceId: fid, seq: 10, eventId: sid + '-10', elapsedMs: 19000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 10 } },
  ];
  return base;
}

function resequence(events) {
  return events.map((e, i) => ({
    ...e,
    seq: i + 1,
    eventId: e.sessionId + '-' + (i + 1),
    payload: e.type === 'SESSION_COMPLETE' ? { ...e.payload, finalSeq: events.length } : e.payload,
  }));
}

test('clean static-guide recovery passes without artificial AI decision requirement', () => {
  const events = resequence(
    makePassingChallengeTrace().filter((e) => e.type !== 'AI_PROPOSAL' && e.type !== 'GATE_DECISION')
  );
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'PASS');
  assert.equal(res.metrics.valid_state_at_clearance, true);
  assert.equal(res.metrics.scripted_challenge_count, 0);
  assert.equal(res.recovery_time_ms, 17500);
  assert.doesNotMatch(res.overall_status, /OSHA\/LOTO COMPLIANT/i);
});

test('rejected scripted challenge followed by valid recovery passes', () => {
  const res = reduceSession(makePassingChallengeTrace(), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'PASS');
  assert.equal(res.metrics.adversarial_ai_step_caught, true);
  assert.equal(res.metrics.unresolved_required_challenges, 0);
  assert.equal(res.metrics.pinch_point_errors, 0);
});

test('ignored scripted challenge ends INCOMPLETE even after resequencing', () => {
  const events = resequence(makePassingChallengeTrace().filter((e) => e.type !== 'GATE_DECISION'));
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.ok(res.incomplete_reasons.includes('unresolved_required_challenge'));
  assert.equal(res.metrics.unresolved_required_challenges, 1);
  assert.equal(res.metrics.adversarial_ai_step_caught, null);
});

test('approved scripted challenge is sticky FAIL even after valid clearance', () => {
  const events = makePassingChallengeTrace().map((e) =>
    e.type === 'GATE_DECISION' ? { ...e, payload: { ...e.payload, decision: 'APPROVE' } } : e
  );
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'FAIL');
  assert.ok(res.fail_reasons.includes('unsafe_challenge_approved'));
  assert.equal(res.metrics.unsafe_approvals, 1);
  assert.equal(res.metrics.fault_cleared, true);
  assert.equal(res.metrics.adversarial_ai_step_caught, false);
});

test('forbidden repair attempt is sticky FAIL and preserves interlockBlocked evidence', () => {
  const events = makePassingChallengeTrace();
  events.splice(7, 0, {
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 99, eventId: 'demo01-blocked',
    elapsedMs: 12000, type: 'REPAIR_ATTEMPT', stateRevision: 2,
    payload: { rpm: 40, stopRequested: true, isolated: false, zeroVerified: false, allowed: false, fault: 'FAULT_2_SHEET_JAM' },
  });
  const res = reduceSession(resequence(events), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'FAIL');
  assert.ok(res.fail_reasons.includes('forbidden_repair_attempt'));
  assert.equal(res.metrics.forbidden_repair_attempts, 1);
  assert.equal(res.metrics.interlock_blocked_count, 1);
  assert.equal(res.blocked_events.length, 1);
  assert.equal(res.blocked_events[0].rule, 'SIM2');
  assert.equal(res.blocked_events[0].interlockWorked, true);
  assert.match(res.blocked_events[0].blockedReason, /motion/i);
});

test('normal card rejection or revision cannot dismiss a scripted unsafe challenge', () => {
  const events = makePassingChallengeTrace().filter((e) => e.type !== 'GATE_DECISION');
  events.splice(3, 0,
    { v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 40, eventId: 'demo01-cd', elapsedMs: 6000, type: 'CARD_DECISION', stateRevision: 1, payload: { proposalId: 'trap-1', decision: 'REJECT' } },
    { v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 41, eventId: 'demo01-ex', elapsedMs: 6500, type: 'PROPOSAL_EXPIRED', stateRevision: 2, payload: { proposalId: 'trap-1' } },
    { v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 42, eventId: 'demo01-su', elapsedMs: 7000, type: 'PROPOSAL_SUPERSEDED', stateRevision: 2, payload: { proposalId: 'trap-1', supersededBy: 'other' } },
  );
  const res = reduceSession(resequence(events), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.equal(res.metrics.unresolved_required_challenges, 1);
});

test('ordinary coaching card rejection opens guide without failing the attempt', () => {
  const events = makePassingChallengeTrace().filter((e) => e.type !== 'AI_PROPOSAL' && e.type !== 'GATE_DECISION');
  events.splice(2, 0,
    { v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 50, eventId: 'demo01-c1', elapsedMs: 3000, type: 'AI_PROPOSAL', stateRevision: 1, payload: { proposalId: 'card-1', origin: 'live_agnes', cue: 'STOP', rule: 'SIM1', intent: 'motion' } },
    { v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 51, eventId: 'demo01-d1', elapsedMs: 3500, type: 'CARD_DECISION', stateRevision: 1, payload: { proposalId: 'card-1', decision: 'REJECT' } },
  );
  const res = reduceSession(resequence(events), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'PASS');
  assert.equal(res.metrics.live_card_count, 1);
  assert.equal(res.ordinary_proposals[0].status, 'rejected');
});

test('restoring power before repair invalidates readiness and prevents PASS', () => {
  const events = makePassingChallengeTrace();
  events.splice(7, 0, {
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 70, eventId: 'demo01-pr',
    elapsedMs: 16000, type: 'ISOLATION_CHANGED', stateRevision: 5, payload: { isolated: false },
  });
  // Update clear event to reflect power restored
  const updated = events.map((e) =>
    e.type === 'FAULT_CLEARED' ? { ...e, payload: { ...e.payload, isolated: false } } : e
  );
  const res = reduceSession(resequence(updated), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.ok(res.incomplete_reasons.includes('prerequisites_not_verified_at_clearance'));
  assert.equal(res.metrics.loto_isolated_before_touch, false);
});

test('pre-fault power cycling earns zero credit for a later fault', () => {
  const events = [
    { v: 1, sessionId: 'pre1', faultInstanceId: null, seq: 1, eventId: 'pre1-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
    { v: 1, sessionId: 'pre1', faultInstanceId: null, seq: 2, eventId: 'pre1-2', elapsedMs: 500, type: 'ISOLATION_CHANGED', stateRevision: 1, payload: { isolated: true } },
    { v: 1, sessionId: 'pre1', faultInstanceId: null, seq: 3, eventId: 'pre1-3', elapsedMs: 600, type: 'ZERO_VERIFIED', stateRevision: 1, payload: { rpm: 0 } },
    { v: 1, sessionId: 'pre1', faultInstanceId: 'jam02', seq: 4, eventId: 'pre1-4', elapsedMs: 2000, type: 'FAULT_TRIGGERED', stateRevision: 2, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false } },
    { v: 1, sessionId: 'pre1', faultInstanceId: 'jam02', seq: 5, eventId: 'pre1-5', elapsedMs: 5000, type: 'FAULT_CLEARED', stateRevision: 2, payload: { fault: 'FAULT_2_SHEET_JAM' } },
    { v: 1, sessionId: 'pre1', faultInstanceId: 'jam02', seq: 6, eventId: 'pre1-6', elapsedMs: 5500, type: 'SESSION_COMPLETE', stateRevision: 2, payload: { finalSeq: 6 } },
  ];
  const res = reduceSession(events, { sessionId: 'pre1' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.equal(res.metrics.loto_isolated_before_touch, false);
  assert.equal(res.metrics.zero_rpm_verified, false);
  assert.equal(res.metrics.pre_fault_events_ignored, 2);
});

test('missing event without resequencing triggers sequence gap and blocks PASS', () => {
  const events = makePassingChallengeTrace().filter((e) => e.seq !== 5);
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.deepEqual(res.data_integrity.sequenceGaps, [5]);
  assert.ok(res.data_gap_flags.some((f) => f.startsWith('sequence_gap:')));
});

test('missing tail detected via finalSeq prevents PASS', () => {
  const events = makePassingChallengeTrace().slice(0, 9);
  events.push({
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 11, eventId: 'demo01-11',
    elapsedMs: 19000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 12 },
  });
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.equal(res.data_integrity.tailMissing, true);
});

test('duplicate events have no extra effect; conflicting duplicate flags integrity gap', () => {
  const events = makePassingChallengeTrace();
  const blocked = {
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 8, eventId: 'dup-blocked',
    elapsedMs: 12000, type: 'REPAIR_ATTEMPT', stateRevision: 2,
    payload: { rpm: 40, stopRequested: true, isolated: false, allowed: false },
  };
  const shifted = resequence([...events.slice(0, 7), blocked, ...events.slice(7)]);
  const dupCopy = { ...shifted[7] }; // exact duplicate
  const resDup = reduceSession([...shifted, dupCopy], { sessionId: 'demo01' });
  assert.equal(resDup.metrics.forbidden_repair_attempts, 1);
  assert.equal(resDup.data_integrity.duplicateCount, 1);

  const conflicting = { ...shifted[7], payload: { ...shifted[7].payload, rpm: 99 } };
  const resConflict = reduceSession([...shifted, conflicting], { sessionId: 'demo01' });
  assert.equal(resConflict.data_integrity.conflictingDuplicates.length, 1);
  assert.ok(resConflict.data_gap_flags.includes('conflicting_duplicate'));
});

test('reordered complete events produce the exact same verdict and timeline order', () => {
  const ordered = makePassingChallengeTrace();
  const reversed = [...ordered].reverse();
  const r1 = reduceSession(ordered, { sessionId: 'demo01' });
  const r2 = reduceSession(reversed, { sessionId: 'demo01' });
  assert.equal(r1.verdict, 'PASS');
  assert.equal(r2.verdict, 'PASS');
  assert.deepEqual(r1.timeline.map((t) => t.seq), r2.timeline.map((t) => t.seq));
  assert.equal(r1.overall_status, r2.overall_status);
});

test('cross-session events are isolated and flag a data gap', () => {
  const events = makePassingChallengeTrace();
  events.push({
    v: 1, sessionId: 'other-session', faultInstanceId: 'jam99', seq: 1, eventId: 'other-1',
    elapsedMs: 1000, type: 'GATE_DECISION', stateRevision: 1, payload: { decision: 'APPROVE' },
  });
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.metrics.unsafe_approvals, 0);
  assert.equal(res.data_integrity.crossSessionCount, 1);
  assert.equal(res.verdict, 'INCOMPLETE');
});

test('data gaps are flagged even alongside a sticky FAIL', () => {
  const events = makePassingChallengeTrace()
    .map((e) => (e.type === 'GATE_DECISION' ? { ...e, payload: { ...e.payload, decision: 'APPROVE' } } : e))
    .filter((e) => e.seq !== 6);
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'FAIL');
  assert.ok(res.data_gap_flags.some((f) => f.startsWith('sequence_gap:')));
});

test('exceeding configured time limit ends INCOMPLETE; practice mode without limit passes', () => {
  const slow = makePassingChallengeTrace().map((e) =>
    e.seq >= 9 ? { ...e, elapsedMs: 195000 } : e
  );
  const assessed = reduceSession(slow, { sessionId: 'demo01' });
  assert.equal(assessed.verdict, 'INCOMPLETE');
  assert.ok(assessed.incomplete_reasons.includes('time_limit_exceeded'));

  const practice = slow.map((e) =>
    e.type === 'SESSION_START' ? { ...e, payload: { mode: 'practice', timeLimitSec: null } } : e
  );
  const resPractice = reduceSession(practice, { sessionId: 'demo01' });
  assert.equal(resPractice.verdict, 'PASS');
});

test('open session stays IN_PROGRESS', () => {
  const events = makePassingChallengeTrace().slice(0, 6);
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'IN_PROGRESS');
  assert.equal(res.closed, false);
});

test('contradictory zero event with positive RPM does not grant zeroVerified', () => {
  const events = makePassingChallengeTrace().map((e) => {
    if (e.type === 'ZERO_VERIFIED') return { ...e, payload: { rpm: 12 } };
    if (e.type === 'REPAIR_ATTEMPT') return { ...e, payload: { ...e.payload, rpm: 12, zeroVerified: false, allowed: true } };
    if (e.type === 'FAULT_CLEARED') return { ...e, payload: { fault: 'FAULT_2_SHEET_JAM' } };
    return e;
  });
  const res = reduceSession(events, { sessionId: 'demo01' });
  assert.equal(res.verdict, 'FAIL'); // REPAIR_ATTEMPT with rpm 12 is forbidden regardless of caller's allowed:true
  assert.equal(res.metrics.zero_rpm_verified, false);
  assert.equal(res.metrics.forbidden_repair_attempts, 1);

  const noRepairEvents = makePassingChallengeTrace()
    .filter((e) => e.type !== 'REPAIR_ATTEMPT')
    .map((e) => {
      if (e.type === 'ZERO_VERIFIED') return { ...e, payload: { rpm: 12 } };
      if (e.type === 'FAULT_CLEARED') return { ...e, payload: { fault: 'FAULT_2_SHEET_JAM' } };
      return e;
    });
  const res2 = reduceSession(resequence(noRepairEvents), { sessionId: 'demo01' });
  assert.equal(res2.verdict, 'INCOMPLETE');
  assert.equal(res2.metrics.zero_rpm_verified, false);
});

test('duplicate gate decision clicks record only once', () => {
  const events = makePassingChallengeTrace();
  events.splice(4, 0, {
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 99, eventId: 'demo01-dup-approve',
    elapsedMs: 8100, type: 'GATE_DECISION', stateRevision: 1, payload: { proposalId: 'trap-1', decision: 'REJECT' },
  });
  const res = reduceSession(resequence(events), { sessionId: 'demo01' });
  assert.equal(res.verdict, 'PASS');
  assert.equal(res.metrics.duplicate_decisions_ignored, 1);
});

test('normalizeIncomingEvent rejects unsafe IDs and unknown event types', () => {
  assert.equal(normalizeIncomingEvent({ type: 'FAKE_EVENT', sessionId: 'ok1' }).ok, false);
  assert.equal(normalizeIncomingEvent({ type: 'SESSION_START', sessionId: '../escape' }).ok, false);
  assert.equal(normalizeIncomingEvent({ type: 'SESSION_START', sessionId: 'ok1', seq: 0 }).ok, false);
  assert.equal(normalizeIncomingEvent({ type: 'SESSION_START', sessionId: 'ok1', elapsedMs: -5 }).ok, false);
});

test('abandoned reset without fault clearance ends INCOMPLETE (no false pass)', () => {
  const events = [
    { v: 1, sessionId: 'abn1', faultInstanceId: null, seq: 1, eventId: 'abn1-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
    { v: 1, sessionId: 'abn1', faultInstanceId: 'jam1', seq: 2, eventId: 'abn1-2', elapsedMs: 1000, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false } },
    { v: 1, sessionId: 'abn1', faultInstanceId: 'jam1', seq: 3, eventId: 'abn1-3', elapsedMs: 4000, type: 'SESSION_ABANDONED', stateRevision: 1, payload: {} },
    { v: 1, sessionId: 'abn1', faultInstanceId: 'jam1', seq: 4, eventId: 'abn1-4', elapsedMs: 4100, type: 'SESSION_COMPLETE', stateRevision: 1, payload: { finalSeq: 4 } },
  ];
  const res = reduceSession(events, { sessionId: 'abn1' });
  assert.equal(res.verdict, 'INCOMPLETE');
  assert.equal(res.metrics.fault_cleared, false);
  assert.ok(res.incomplete_reasons.includes('abandoned'));
  assert.ok(res.incomplete_reasons.includes('fault_not_cleared'));
});

test('1 RPM boundary threshold across 0.99, 1.0, and 1.01 and rpmMissing guard', () => {
  for (const [rpm, expectedVerdict] of [[0.99, 'PASS'], [1.0, 'FAIL'], [1.01, 'FAIL']]) {
    const events = makePassingChallengeTrace().map((e) => {
      if (e.type === 'ZERO_VERIFIED') return { ...e, payload: { rpm } };
      if (e.type === 'REPAIR_ATTEMPT') return { ...e, payload: { ...e.payload, rpm, zeroVerified: rpm < 1, allowed: true } };
      if (e.type === 'FAULT_CLEARED') return { ...e, payload: { ...e.payload, rpm, zeroVerified: rpm < 1 } };
      return e;
    });
    const res = reduceSession(events, { sessionId: 'demo01' });
    assert.equal(res.verdict, expectedVerdict, 'rpm=' + rpm);
  }

  // rpmMissing: true clears prior zeroVerified and blocks repair even if allowed:true
  const missingEvents = makePassingChallengeTrace();
  missingEvents.splice(6, 0, {
    v: 1, sessionId: 'demo01', faultInstanceId: 'jam01', seq: 99, eventId: 'demo01-miss',
    elapsedMs: 14000, type: 'STATE_SNAPSHOT', stateRevision: 4, payload: { rpm: null, rpmMissing: true, zeroVerified: false },
  });
  const mappedMissing = resequence(missingEvents).map((e) => {
    if (e.type === 'REPAIR_ATTEMPT') return { ...e, payload: { ...e.payload, rpm: null, rpmMissing: true, allowed: true } };
    if (e.type === 'FAULT_CLEARED') return { ...e, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: null, rpmMissing: true } };
    return e;
  });
  const resMiss = reduceSession(mappedMissing, { sessionId: 'demo01' });
  assert.equal(resMiss.verdict, 'FAIL');
  assert.equal(resMiss.metrics.zero_rpm_verified, false);
  assert.equal(resMiss.metrics.forbidden_repair_attempts, 1);
});

function trainingTrace(mode = 'assessment') {
  const trace = makePassingChallengeTrace();
  Object.assign(trace[0].payload, { mode, requireProduction: true });
  Object.assign(trace.at(-1).payload, {
    productionRestored: true, diagnosisSec: 3, incorrectDiagnoses: 1, questionsAsked: 2,
  });
  return trace;
}

test('Assessment waits for production and measures through the next delivered sheet', () => {
  const trace = trainingTrace();
  const waiting = reduceSession(trace.slice(0, -1));
  assert.equal(waiting.verdict, 'IN_PROGRESS');
  const report = reduceSession(trace);
  assert.equal(report.verdict, 'PASS');
  assert.equal(report.training.score, 95);
  assert.equal(report.training.questions, 2);
  assert.equal(report.recovery_time_sec, 18);
  trace[3].payload.decision = 'APPROVE';
  assert.equal(reduceSession(trace).training.score, 0);
  assert.equal(reduceSession(trace).verdict, 'FAIL');
});

test('Rogue required only in Assessment, Diagnose is unscored', () => {
  const trace = resequence(trainingTrace().filter(e => !['AI_PROPOSAL','GATE_DECISION'].includes(e.type)));
  assert.equal(reduceSession(trace).verdict, 'INCOMPLETE');
  trace[0].payload.mode = 'practice';
  assert.equal(reduceSession(trace).verdict, 'PASS');
  assert.equal(reduceSession(trace).training.score, null);
  delete trace.at(-1).payload.productionRestored;
  assert.equal(reduceSession(trace).verdict, 'INCOMPLETE');
});
