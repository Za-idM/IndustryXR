import test from 'node:test';
import assert from 'node:assert/strict';
import {
  normalizeMachineState,
  policy,
  buildCardDisplay,
  describeRuleForState,
  classifyQueryFailure,
  sanitizeModelMeta,
  holdEnvelope,
  makeCardEnvelope,
} from '../coach.mjs';

test('normalizeMachineState honors measured zeroSpeedVerified only when 0 <= rawRpm < 1', () => {
  const okZero = normalizeMachineState({ fault: 'jam', rpm: 0.4, stopRequested: true, isolated: false, zeroSpeedVerified: true });
  assert.equal(okZero.ok, true);
  assert.equal(okZero.snapshot.rpm, 0);
  assert.deepEqual(policy(okZero.snapshot), { cue: 'ISOLATE', rule: 'SIM3' });

  const notVerified = normalizeMachineState({ fault: 'jam', rpm: 0.4, stopRequested: true, isolated: false, zeroSpeedVerified: false });
  assert.equal(notVerified.ok, true);
  assert.equal(notVerified.snapshot.rpm, 0.4);
  assert.deepEqual(policy(notVerified.snapshot), { cue: 'WAIT', rule: 'SIM2' });

  const contradiction = normalizeMachineState({ fault: 'jam', rpm: 15, stopRequested: true, isolated: false, zeroSpeedVerified: true });
  assert.equal(contradiction.ok, false);
  assert.equal(contradiction.reason, 'refresh_state');
});

test('normalizeMachineState rejects missing rpm flag, negative rpm, unknown fault', () => {
  assert.equal(normalizeMachineState({ fault: 'jam', rpm: 0, rpmMissing: true, stopRequested: true, isolated: true }).ok, false);
  assert.equal(normalizeMachineState({ fault: 'jam', rpm: -1, stopRequested: true, isolated: false }).ok, false);
  assert.equal(normalizeMachineState({ fault: 'pump', rpm: 10, stopRequested: false, isolated: false }).ok, false);
  assert.equal(normalizeMachineState(null).ok, false);
});

test('buildCardDisplay uses safe templates and maps highlight targets', () => {
  const s = normalizeMachineState({ fault: 'jam', rpm: 60, stopRequested: true, isolated: false }).snapshot;
  const d = buildCardDisplay(s, { intent: 'motion', cue: 'WAIT', rule: 'SIM2' });
  assert.equal(d.highlightTarget, 'speed_gauge');
  assert.match(d.summary, /60 RPM/);
  assert.match(d.title, /WAIT · SIM2/);

  const rev = normalizeMachineState({ fault: 'jam', rpm: 0, stopRequested: true, isolated: true }).snapshot;
  assert.equal(buildCardDisplay(rev, { intent: 'next', cue: 'REVIEW', rule: 'SIM4' }).highlightTarget, 'jammed_sheet');
});

test('classifyQueryFailure maps auth, rate limit, timeout, and bad json', () => {
  assert.equal(classifyQueryFailure({ attempts: [{ status: 401, error: 'http_401' }] }), 'auth_error');
  assert.equal(classifyQueryFailure({ attempts: [{ status: 429, error: 'http_429' }] }), 'rate_limited');
  assert.equal(classifyQueryFailure({ attempts: [{ status: 503, error: 'http_503' }] }), 'upstream_unavailable');
  assert.equal(classifyQueryFailure({ attempts: [{ error: 'TimeoutError' }] }), 'upstream_unavailable');
  assert.equal(classifyQueryFailure({ attempts: [{ status: 200, error: 'invalid_json' }] }), 'invalid_json');
});

test('sanitizeModelMeta omits raw model content and keeps missing usage null', () => {
  const meta = sanitizeModelMeta('agnes-3.0-flash', {
    ms: 320,
    attempts: [{ model: 'agnes-3.0-flash', raw: 'secret raw text', prompt: 100 }],
  });
  assert.equal(meta.returned, 'agnes-3.0-flash');
  assert.equal(meta.promptTokens, 100);
  assert.equal(meta.completionTokens, null);
  assert.equal('raw' in meta, false);
});

test('envelopes keep origin, delivery and validation separate', () => {
  const req = { sessionId: 's1', faultInstanceId: 'f1', requestId: 'q1', stateRevision: 2, capturedAt: '2026-12-19T12:00:00Z' };
  const h = holdEnvelope(req, 'not_configured');
  assert.equal(h.origin, 'local_checker');
  assert.equal(h.delivery, 'live');
  assert.equal(h.validation, 'held');
  assert.equal(h.cue, 'HOLD');
  assert.equal(h.rule, 'SIM0');

  const s = normalizeMachineState({ fault: 'jam', rpm: 60, stopRequested: true, isolated: false }).snapshot;
  const c = makeCardEnvelope(req, { intent: 'motion', cue: 'WAIT', rule: 'SIM2' }, { ms: 200, attempts: [{ model: 'agnes-3.0-flash', prompt: 10, completion: 5, cached: 0 }] }, s, { origin: 'live_agnes', modelRequested: 'agnes-3.0-flash' });
  assert.equal(c.origin, 'live_agnes');
  assert.equal(c.delivery, 'live');
  assert.equal(c.validation, 'accepted');
  assert.equal(c.status, 'CARD');
  assert.equal(c.evidence.rawRpm, 60);
});

test('describeRuleForState explains SIM2 and SIM3 accurately', () => {
  assert.equal(describeRuleForState({ fault: 'jam', rpm: 60, stopRequested: true, isolated: false }).rule, 'SIM2');
  assert.match(describeRuleForState({ fault: 'jam', rpm: 0, stopRequested: true, isolated: false }).blockedReason, /lever state/i);
});
