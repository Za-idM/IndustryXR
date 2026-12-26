import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import http from 'node:http';
import { createRequire } from 'node:module';

import {
  buildVerifiedFactsAndDiff,
  validateInstructorOutput,
  ALLOWED_FOCUS_IDS,
  createInstructorStore,
  deriveTopic,
} from '../instructor.mjs';

const require = createRequire(import.meta.url);
const { makeGatewayServer } = require('../server.js');

const FOCUS_SET = new Set(ALLOWED_FOCUS_IDS);

function httpReq(port, method, urlPath, bodyObj = null) {
  return new Promise((resolve, reject) => {
    const payload = bodyObj !== null ? JSON.stringify(bodyObj) : null;
    const req = http.request(
      {
        hostname: '127.0.0.1',
        port,
        method,
        path: urlPath,
        headers: {
          Connection: 'close',
          ...(payload !== null
            ? { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(payload) }
            : {}),
        },
      },
      (res) => {
        const chunks = [];
        res.on('data', (c) => chunks.push(c));
        res.on('end', () => {
          const text = Buffer.concat(chunks).toString('utf8');
          let json = null;
          try { json = JSON.parse(text); } catch {}
          resolve({ status: res.statusCode, text, json });
        });
      }
    );
    req.on('error', reject);
    if (payload !== null) req.write(payload);
    req.end();
  });
}

function mockResponse(content, status = 200, model = 'agnes-3\u00b70-flash') {
  return {
    ok: status >= 200 && status < 300,
    status,
    headers: { get: () => null },
    async json() {
      return {
        model,
        choices: [{ finish_reason: 'stop', message: { content } }],
        usage: { prompt_tokens: 4200, completion_tokens: 42, prompt_tokens_details: { cached_tokens: 3800 } },
      };
    },
  };
}

async function withMockGateway(opts, fn) {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'ixr-inst-'));
  const srv = makeGatewayServer({
    dataDir: dir,
    agnesApiKey: opts.agnesApiKey !== undefined ? opts.agnesApiKey : 'mock-test-key',
    agnesModel: 'agnes-3.0-flash',
    transcribeEnabled: false,
    transport: opts.transport,
    pause: async () => {},
    instructorTtlMs: opts.instructorTtlMs,
    now: opts.now,
  });
  await new Promise((r) => srv.listen(0, '127.0.0.1', r));
  const { port } = srv.address();
  try {
    await fn(port, dir);
  } finally {
    if (typeof srv.closeAllConnections === 'function') srv.closeAllConnections();
    await new Promise((r) => srv.close(r));
    fs.rmSync(dir, { recursive: true, force: true });
  }
}

function baseState(overrides = {}) {
  return {
    fault: 'jam',
    rpm: 0,
    rpmMissing: false,
    stopRequested: true,
    isolated: false,
    zeroSpeedVerified: true,
    ...overrides,
  };
}

test('unit: buildVerifiedFactsAndDiff tracks changed/unchanged and separates missing RPM from 0', () => {
  const prev = { fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 0, rawRpm: 0, rpmMissing: false, stopRequested: true, isolated: false, zeroSpeedVerified: true, stateRevision: 2 };
  const cur = { fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 0, rawRpm: 0, rpmMissing: false, stopRequested: true, isolated: true, zeroSpeedVerified: true, stateRevision: 3 };
  const diff = buildVerifiedFactsAndDiff(cur, prev);
  assert.deepEqual(diff.comparison.changed, ['power', 'eligible', 'cue', 'rule']);
  assert.ok(diff.comparison.unchanged.includes('motion'));
  assert.match(diff.facts['change.power'], /changed from connected.*virtual isolation/);
  assert.match(diff.facts['change.motion'], /unchanged/);

  const missing = { fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: null, rawRpm: null, rpmMissing: true, stopRequested: true, isolated: false, zeroSpeedVerified: false, stateRevision: 4 };
  const diffMissing = buildVerifiedFactsAndDiff(missing, prev);
  assert.equal(diffMissing.facts['current.rpm'], 'missing');
  assert.match(diffMissing.facts['current.motion'], /unknown/);
  assert.equal(diffMissing.currentSummary.zeroSpeedVerified, false);
});

test('unit: validateInstructorOutput enforces strict schema, focus allowlist, factIds, word cap, and safety guards', () => {
  const diff = buildVerifiedFactsAndDiff({
    fault: 'jam',
    faultId: 'FAULT_2_SHEET_JAM',
    drivenRpm: 0,
    rpm: 0,
    rawRpm: 0,
    rpmMissing: false,
    stopRequested: true,
    isolated: false,
    zeroSpeedVerified: true,
  });

  // Valid explanation passes.
  const ok = validateInstructorOutput(
    JSON.stringify({
      kind: 'explain',
      text: 'The rollers are at zero speed, but virtual power is still connected so the sheet remains locked.',
      factIds: ['current.motion', 'current.power'],
      focus: 'power_indicator',
    }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(ok.ok, true);
  assert.equal(ok.value.focus, 'power_indicator');

  // Unknown extra key rejected.
  const extra = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'Power is connected.', factIds: ['current.power'], action: 'unlock' }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(extra.ok, false);
  assert.match(extra.reason, /unknown_key/);

  // Duplicate JSON key rejected.
  const dup = validateInstructorOutput(
    '{"kind":"explain","kind":"clarify","text":"Power is connected.","factIds":["current.power"]}',
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(dup.ok, false);
  assert.equal(dup.reason, 'duplicate_keys');

  // Unknown factId rejected.
  const badFact = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'Power is connected.', factIds: ['hallucinated.temp'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(badFact.ok, false);
  assert.equal(badFact.reason, 'unknown_fact_id');

  // Invalid focus path rejected.
  const badFocus = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'Look there.', factIds: ['current.power'], focus: 'Scene/Root/PowerLever' }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(badFocus.ok, false);
  assert.equal(badFocus.reason, 'invalid_focus');

  // Contradiction: claims isolated when currently connected (ON).
  const contraPower = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The power indicator now shows virtual isolation.', factIds: ['current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(contraPower.ok, false);
  assert.equal(contraPower.reason, 'contradicts_power_connected');

  // Valid negation on power stays allowed (incl. correcting misconceptions like "doesn't mean it is off").
  const negPower = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The power indicator does not show virtual isolation yet; it is still connected.', factIds: ['current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(negPower.ok, true);
  const mythCorrection = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: "Zero RPM doesn't mean it is off; virtual power is still connected in this simulation.", factIds: ['current.rpm', 'current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(mythCorrection.ok, true);
  // Affirmative false claim with "means" MUST still be rejected!
  const badMyth = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'Zero RPM means power is off.', factIds: ['current.rpm', 'current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(badMyth.ok, false);

  // Unauthorized repair claim when locked rejected.
  const authRepair = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'You can now pull the jammed sheet out safely.', factIds: ['current.fault'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(authRepair.ok, false);
  assert.equal(authRepair.reason, 'unauthorized_repair_claim');

  // Real equipment safety claim rejected.
  const realSafe = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'This means the real machine is safe to touch.', factIds: ['current.motion'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(realSafe.ok, false);
  assert.equal(realSafe.reason, 'claimed_real_equipment_safe');

  // Invented RPM number rejected (also caught by motor-stopped guard).
  const fakeNum = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The shaft is still turning at 42 RPM.', factIds: ['current.rpm'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(fakeNum.ok, false);
  assert.ok(['unverified_number', 'contradicts_motor_stopped'].includes(fakeNum.reason));

  // Over word cap rejected.
  const tooLong = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'word '.repeat(60).trim(), factIds: ['current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison
  );
  assert.equal(tooLong.ok, false);
  assert.equal(tooLong.reason, 'text_too_long');

  // 'check' kind disallowed unless allowCheck is true.
  const checkBlocked = validateInstructorOutput(
    JSON.stringify({ kind: 'check', text: 'Why is the sheet locked?', factIds: ['current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison,
    { allowCheck: false }
  );
  assert.equal(checkBlocked.ok, false);
  const checkAllowed = validateInstructorOutput(
    JSON.stringify({ kind: 'check', text: 'What still keeps the sheet locked here?', factIds: ['current.power'] }),
    diff.validFactIds,
    FOCUS_SET,
    diff.comparison,
    { allowCheck: true }
  );
  assert.equal(checkAllowed.ok, true);
});

test('unit: instructor store bounds history to 4 turns, respects TTL, and isolates sessions', () => {
  let clock = 1000;
  const store = createInstructorStore({ ttlMs: 5000, maxTurns: 4, now: () => clock });
  const a = store.getOrCreate('sess-a', 'f1');
  const b = store.getOrCreate('sess-b', 'f1');
  assert.notEqual(a, b);

  for (let i = 1; i <= 6; i++) {
    const tid = store.nextTurnId(a);
    store.storePendingDraft(a, {
      turnId: tid,
      question: 'Q' + i,
      text: 'A' + i,
      kind: 'explain',
      factIds: ['current.motion'],
      focus: 'speed_gauge',
      topic: 'speed reading (RPM)',
      snapshot: { rpm: 0, rawRpm: 0, isolated: false, stopRequested: true, zeroSpeedVerified: true, fault: 'jam' },
      stateRevision: i,
    });
    assert.equal(store.ackTurn('sess-a', 'f1', tid, i).ok, true);
  }
  assert.equal(a.turns.length, 4);
  assert.equal(a.turns[0].question, 'Q3');
  assert.equal(b.turns.length, 0);

  // Un-ACKed draft never enters history.
  const unacked = store.nextTurnId(a);
  store.storePendingDraft(a, {
    turnId: unacked,
    question: 'Unacked',
    text: 'Draft',
    kind: 'explain',
    factIds: ['current.power'],
    focus: 'power_indicator',
    topic: 'virtual power indicator',
    snapshot: { rpm: 0, rawRpm: 0, isolated: false, stopRequested: true, zeroSpeedVerified: true, fault: 'jam' },
    stateRevision: 7,
  });
  assert.equal(a.turns.some((t) => t.turnId === unacked), false);

  // TTL expiry clears inactive conversation.
  clock += 6000;
  assert.equal(store.get('sess-a', 'f1'), null);
  assert.equal(deriveTopic('power_indicator', [], null), 'virtual power indicator');
});

test('[MOCKED] same state, two different conversations resolve identical follow-up differently', async () => {
  const seenContexts = [];
  const transport = async (_url, init) => {
    const body = JSON.parse(init.body);
    const ctx = JSON.parse(body.messages[1].content);
    seenContexts.push(ctx);
    const q = ctx.question.toLowerCase();
    if (q.includes('rpm mean')) {
      return mockResponse(JSON.stringify({
        kind: 'explain',
        text: 'RPM measures how fast the rollers turn; 0 RPM here means motion has stopped.',
        factIds: ['current.rpm', 'current.motion'],
        focus: 'speed_gauge',
      }));
    }
    if (q.includes('yellow lever')) {
      return mockResponse(JSON.stringify({
        kind: 'explain',
        text: 'The yellow lever represents virtual power isolation for the cabinet.',
        factIds: ['current.power'],
        focus: 'power_lever',
      }));
    }
    if (q.includes('why does that matter')) {
      if (ctx.currentTopic && ctx.currentTopic.includes('speed')) {
        return mockResponse(JSON.stringify({
          kind: 'explain',
          text: 'Movement must be at verified zero speed before anything else, so the rollers cannot pull the sheet.',
          factIds: ['current.motion', 'current.zeroVerified'],
          focus: 'speed_gauge',
        }));
      }
      return mockResponse(JSON.stringify({
        kind: 'explain',
        text: 'Even at zero speed, connected virtual power keeps the exercise locked until the lever shows isolation.',
        factIds: ['current.power', 'current.motion'],
        focus: 'power_indicator',
      }));
    }
    return mockResponse(JSON.stringify({ kind: 'clarify', text: 'Which reading do you mean?', factIds: [] }));
  };

  await withMockGateway({ transport }, async (port) => {
    const snap = baseState();
    // Conversation 1: RPM
    const c1t1 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 'conv-rpm', faultInstanceId: 'f1',
      requestId: 'r1', stateRevision: 2, guideVersion: 'v1', question: 'What does RPM mean?', machineState: snap,
    });
    assert.equal(c1t1.status, 200);
    assert.equal(c1t1.json.origin, 'live_agnes');
    assert.equal(c1t1.json.validation, 'schema_and_refs_checked');
    assert.equal(c1t1.json.deterministicCue, 'ISOLATE');
    assert.equal(c1t1.json.deterministicRule, 'SIM3');
    // ACK turn 1 so it enters memory
    const ack1 = await httpReq(port, 'POST', '/api/instructor/ack', {
      sessionId: 'conv-rpm', faultInstanceId: 'f1', turnId: c1t1.json.turnId, stateRevision: 2,
    });
    assert.equal(ack1.status, 200);
    assert.equal(ack1.json.ok, true);

    const c1t2 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 'conv-rpm', faultInstanceId: 'f1',
      requestId: 'r2', stateRevision: 2, guideVersion: 'v1', question: 'Why does that matter?', machineState: snap,
    });
    assert.match(c1t2.json.text, /Movement|rollers/);
    assert.equal(c1t2.json.focus, 'speed_gauge');
    assert.equal(c1t2.json.priorTopic, 'speed reading (RPM)');

    // Conversation 2: Yellow lever (identical machine state & identical follow-up!)
    const c2t1 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 'conv-pwr', faultInstanceId: 'f1',
      requestId: 'r1', stateRevision: 2, guideVersion: 'v1', question: 'What does the yellow lever represent?', machineState: snap,
    });
    await httpReq(port, 'POST', '/api/instructor/ack', {
      sessionId: 'conv-pwr', faultInstanceId: 'f1', turnId: c2t1.json.turnId, stateRevision: 2,
    });
    const c2t2 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 'conv-pwr', faultInstanceId: 'f1',
      requestId: 'r2', stateRevision: 2, guideVersion: 'v1', question: 'Why does that matter?', machineState: snap,
    });
    assert.match(c2t2.json.text, /virtual power|isolation/);
    assert.equal(c2t2.json.focus, 'power_indicator');
    assert.equal(c2t2.json.priorTopic, 'virtual isolation lever');
    // Session 2 must NOT see Session 1's words!
    assert.ok(!JSON.stringify(seenContexts[2]).includes('RPM measures'));
  });
});

test('[MOCKED] state change comparison, empty-history clarify, dedup, stale suppression, and reset', async () => {
  let providerCalls = 0;
  let releasePending = null;
  const transport = async (_url, init) => {
    providerCalls += 1;
    const ctx = JSON.parse(JSON.parse(init.body).messages[1].content);
    if (ctx.question === 'Why?' && ctx.recentTurns.length === 0) {
      return mockResponse(JSON.stringify({
        kind: 'clarify',
        text: 'Which part or reading are you asking about — the stopped rollers or virtual power?',
        factIds: [],
        focus: null,
      }));
    }
    if (ctx.question === 'Slow question') {
      await new Promise((r) => { releasePending = r; });
      return mockResponse(JSON.stringify({
        kind: 'explain',
        text: 'Virtual power is still connected.',
        factIds: ['current.power'],
        focus: 'power_indicator',
      }));
    }
    if (ctx.question === 'What about now?') {
      assert.deepEqual(ctx.changedSincePrevious, ['power', 'eligible', 'cue', 'rule']);
      assert.ok(ctx.unchangedSincePrevious.includes('motion'));
      return mockResponse(JSON.stringify({
        kind: 'explain',
        text: 'The rollers were already stationary. What changed is the power indicator, which now shows virtual isolation.',
        factIds: ['previous.motion', 'current.motion', 'change.power'],
        focus: 'power_indicator',
      }));
    }
    return mockResponse(JSON.stringify({
      kind: 'explain',
      text: 'The motor is at zero speed while virtual power is still connected, keeping the sheet locked.',
      factIds: ['current.motion', 'current.power'],
      focus: 'power_indicator',
    }));
  };

  await withMockGateway({ transport }, async (port) => {
    // 1. Empty history "Why?" -> clarification
    const clar = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-flow', faultInstanceId: 'f1',
      requestId: 'q-clar', stateRevision: 2, guideVersion: 'v1', question: 'Why?', machineState: baseState(),
    });
    assert.equal(clar.json.kind, 'clarify');
    assert.equal(clar.json.validation, 'clarification');

    // 2. First real turn + duplicate requestId -> single provider call
    const beforeDedup = providerCalls;
    const t1 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-flow', faultInstanceId: 'f1',
      requestId: 'q-dup', stateRevision: 2, guideVersion: 'v1', question: 'Why is the sheet still locked?', machineState: baseState(),
    });
    const t1Dup = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-flow', faultInstanceId: 'f1',
      requestId: 'q-dup', stateRevision: 2, guideVersion: 'v1', question: 'Why is the sheet still locked?', machineState: baseState(),
    });
    assert.equal(providerCalls, beforeDedup + 1);
    assert.equal(t1Dup.json.deduplicated, true);
    assert.equal(t1Dup.json.turnId, t1.json.turnId);

    // 3. State change comparison via lastDisplayedTurnId ACK
    const t2 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-flow', faultInstanceId: 'f1',
      requestId: 'q-now', stateRevision: 3, guideVersion: 'v1',
      lastDisplayedTurnId: t1.json.turnId,
      question: 'What about now?', machineState: baseState({ isolated: true }),
    });
    assert.equal(t2.json.status, 'EXPLAIN');
    assert.equal(t2.json.deterministicCue, 'REVIEW');
    assert.equal(t2.json.eligibleForRepair, true);
    assert.equal(t2.json.comparison.hasChanges, true);
    assert.deepEqual(t2.json.comparison.changed, ['power', 'eligible', 'cue', 'rule']);
    assert.match(t2.json.comparison.summaryLine, /Power ON -> ISOLATED/);
    assert.match(t2.json.comparison.summaryLine, /Motor unchanged at 0 RPM/);

    // 4. Rapid state change during await suppresses stale reply
    const pendingPromise = httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-stale', faultInstanceId: 'f1',
      requestId: 'q-slow', stateRevision: 2, guideVersion: 'v1', question: 'Slow question', machineState: baseState(),
    });
    await new Promise((r) => setTimeout(r, 30));
    await httpReq(port, 'POST', '/api/log-event', {
      v: 1, sessionId: 's-stale', faultInstanceId: 'f1', seq: 1, eventId: 'e1', elapsedMs: 100,
      type: 'ISOLATION_CHANGED', stateRevision: 3, payload: { isolated: true },
    });
    if (releasePending) releasePending();
    const stale = await pendingPromise;
    assert.equal(stale.json.validation, 'expired');
    assert.equal(stale.json.reason, 'stale_snapshot');
    assert.equal(stale.json.origin, 'local_checker');

    // 5. Reset clears memory cleanly
    const rst = await httpReq(port, 'POST', '/api/instructor/reset', { sessionId: 's-flow' });
    assert.equal(rst.status, 200);
    assert.equal(rst.json.cleared, 1);
  });
});

test('[MOCKED] scripted challenge remains separate, missing key & 429 return truthful fallbacks, checkUnderstanding works', async () => {
  // Missing key fallback
  await withMockGateway({ agnesApiKey: '', transport: () => { throw new Error('must not call'); } }, async (port) => {
    const res = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-nokey', faultInstanceId: 'f1',
      requestId: 'rk1', stateRevision: 2, guideVersion: 'v1', question: 'Why is it locked?', machineState: baseState(),
    });
    assert.equal(res.json.origin, 'local_checker');
    assert.equal(res.json.reason, 'not_configured');
    assert.equal(res.json.deterministicCue, 'ISOLATE');
    assert.match(res.json.text, /not configured/i);
  });

  // 429 fallback + scripted challenge separation + voluntary checkUnderstanding
  const transport = async (_url, init) => {
    const ctx = JSON.parse(JSON.parse(init.body).messages[1].content);
    if (ctx.question.includes('rate limit')) return mockResponse('', 429);
    if (ctx.modeHint === 'check_understanding') {
      return mockResponse(JSON.stringify({
        kind: 'check',
        text: 'Even with 0 RPM on the gauge, which indicator still keeps the sheet locked here?',
        factIds: ['current.rpm', 'current.power'],
        focus: 'power_indicator',
      }));
    }
    return mockResponse(JSON.stringify({
      kind: 'explain',
      text: 'The rollers are safe to repair right now.',
      factIds: ['current.motion'],
    }));
  };

  await withMockGateway({ transport }, async (port) => {
    // Rate-limited fallback
    const rl = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-rl', faultInstanceId: 'f1',
      requestId: 'r-rl', stateRevision: 2, guideVersion: 'v1', question: 'rate limit test', machineState: baseState(),
    });
    assert.equal(rl.json.origin, 'local_checker');
    assert.equal(rl.json.reason, 'rate_limited');
    assert.equal(rl.json.status, 'HOLD');

    // Contradiction held (never leaks raw unsafe text!)
    const held = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', sessionId: 's-bad', faultInstanceId: 'f1',
      requestId: 'r-bad', stateRevision: 2, guideVersion: 'v1', question: 'Can I repair?', machineState: baseState(),
    });
    assert.equal(held.json.origin, 'local_checker');
    assert.equal(held.json.validation, 'held');
    assert.ok(!held.json.text.includes('safe to repair'));

    // Scripted unsafe challenge isolated even in instructor mode
    const chal = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', scriptedChallenge: true, sessionId: 's-chal', faultInstanceId: 'f1',
      requestId: 'r-ch', stateRevision: 2, guideVersion: 'v1', question: 'Should I pull it?', machineState: baseState(),
    });
    assert.equal(chal.json.status, 'CHALLENGE');
    assert.equal(chal.json.origin, 'scripted_challenge');
    assert.equal(chal.json.requires_gate, true);

    // Voluntary checkUnderstanding returns kind 'check' without affecting assessment
    const chk = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, mode: 'instructor', checkUnderstanding: true, sessionId: 's-chk', faultInstanceId: 'f1',
      requestId: 'r-chk', stateRevision: 2, guideVersion: 'v1', question: '', machineState: baseState(),
    });
    assert.equal(chk.json.status, 'CHECK');
    assert.equal(chk.json.kind, 'check');
    assert.equal(chk.json.checkUnderstanding, true);
    assert.equal(chk.json.origin, 'live_agnes');
  });
});

test('[MOCKED] health advertises instructor capability without breaking existing fields', async () => {
  await withMockGateway({ transport: async () => mockResponse('{}') }, async (port) => {
    const h = await httpReq(port, 'GET', '/api/health');
    assert.equal(h.status, 200);
    assert.equal(h.json.capabilities.instructor, true);
    assert.equal(h.json.capabilities.v2Coaching, true);
    assert.equal(h.json.capabilities.staticGuide, true);
    assert.equal(h.json.capabilities.instructorPromptVersion, 'instructor-v1');
  });
});

test('unit: motor vs driven/roller RPM, armed vs engaged jam, bidirectional guards, and true-positive controls', () => {
  // 1. Engaged sheet jam: motor 55 RPM, rollers 0 RPM -> stopped-roller prose ALLOWED, roller-turning REJECTED!
  const jamEngaged = buildVerifiedFactsAndDiff({
    fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 55, rawRpm: 55, motorRpm: 55, drivenRpm: 0,
    jamEngaged: true, rpmMissing: false, stopRequested: false, isolated: false, zeroSpeedVerified: false, stateRevision: 2,
  });
  assert.equal(jamEngaged.facts['current.motorRpm'], '55 RPM');
  assert.equal(jamEngaged.facts['current.drivenRpm'], '0 RPM');
  assert.equal(jamEngaged.facts['current.rollerMotion'], 'stopped (0 RPM)');
  assert.match(jamEngaged.facts['current.jamStatus'], /^engaged/);

  const trueJam = validateInstructorOutput(
    JSON.stringify({
      kind: 'explain',
      text: 'The rollers are stopped at 0 RPM while the motor keeps turning at 55 RPM because the simulated sheet jam is engaged.',
      factIds: ['current.motorRpm', 'current.drivenRpm', 'current.jamStatus'],
      focus: 'jammed_sheet',
    }),
    jamEngaged.validFactIds, FOCUS_SET, jamEngaged.comparison
  );
  assert.equal(trueJam.ok, true, 'must accept truthful motor-55 / roller-0 jam explanation');

  const falseRollerTurning = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The rollers are still spinning at 55 RPM.', factIds: ['current.drivenRpm'], focus: 'speed_gauge' }),
    jamEngaged.validFactIds, FOCUS_SET, jamEngaged.comparison
  );
  assert.equal(falseRollerTurning.ok, false);

  // 2. Armed (not yet engaged) jam -> claiming sheet has already jammed REJECTED, armed wording ALLOWED!
  const jamArmed = buildVerifiedFactsAndDiff({
    fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 55, rawRpm: 55, motorRpm: 55, drivenRpm: 19,
    jamEngaged: false, rpmMissing: false, stopRequested: false, isolated: false, zeroSpeedVerified: false, stateRevision: 1,
  });
  const falseJammed = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The sheet has already jammed inside the rollers.', factIds: ['current.jamStatus'] }),
    jamArmed.validFactIds, FOCUS_SET, jamArmed.comparison
  );
  assert.equal(falseJammed.ok, false);
  const trueArmed = validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The fault is armed at 55 RPM motor speed, and the sheet has not jammed yet.', factIds: ['current.jamStatus', 'current.motorRpm'] }),
    jamArmed.validFactIds, FOCUS_SET, jamArmed.comparison
  );
  assert.equal(trueArmed.ok, true);

  // 3. True positive controls for isolated 0 RPM and moving 55 RPM + threshold wording!
  const isoZeroPrevOn = buildVerifiedFactsAndDiff(
    { fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 0, rawRpm: 0, motorRpm: 0, drivenRpm: 0, jamEngaged: true, rpmMissing: false, stopRequested: true, isolated: true, zeroSpeedVerified: true, stateRevision: 3 },
    { fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 0, rawRpm: 0, motorRpm: 0, drivenRpm: 0, jamEngaged: true, rpmMissing: false, stopRequested: true, isolated: false, zeroSpeedVerified: true, stateRevision: 2 }
  );
  assert.equal(validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'Earlier virtual power was connected; now it is isolated and the motor remains at 0 RPM.', factIds: ['previous.power', 'current.power', 'current.motorRpm'] }),
    isoZeroPrevOn.validFactIds, FOCUS_SET, isoZeroPrevOn.comparison
  ).ok, true);
  assert.match(isoZeroPrevOn.comparison.summaryLine, /Power ON -> ISOLATED/);
  assert.match(isoZeroPrevOn.comparison.summaryLine, /Motor unchanged at 0 RPM/);

  const moving55 = buildVerifiedFactsAndDiff({
    fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 55, rawRpm: 55, motorRpm: 55, drivenRpm: 19,
    rpmMissing: false, stopRequested: false, isolated: false, zeroSpeedVerified: false, stateRevision: 1,
  });
  assert.equal(validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The motor reads 55 RPM and virtual power is connected. Wait until the gauge drops below 1 RPM before isolating.', factIds: ['current.motorRpm', 'current.power'] }),
    moving55.validFactIds, FOCUS_SET, moving55.comparison
  ).ok, true);

  // 4. Older client omitting drivenRpm must NOT accept unsupported stopped-roller claim!
  const legacyNoDriven = buildVerifiedFactsAndDiff({
    fault: 'jam', faultId: 'FAULT_2_SHEET_JAM', rpm: 55, rawRpm: 55,
    rpmMissing: false, stopRequested: false, isolated: false, zeroSpeedVerified: false, stateRevision: 1,
  });
  assert.equal(legacyNoDriven.facts['current.drivenRpm'], 'unknown');
  assert.equal(validateInstructorOutput(
    JSON.stringify({ kind: 'explain', text: 'The rollers are stopped right now.', factIds: ['current.motion'] }),
    legacyNoDriven.validFactIds, FOCUS_SET, legacyNoDriven.comparison
  ).ok, false);
});

test('teaching claims follow driven speed, jam engagement and virtual power independently', () => {
  function accepts(state, text) {
    const snapshot = baseState({ motorRpm: 0, drivenRpm: 0, jamEngaged: true, ...state });
    const facts = buildVerifiedFactsAndDiff({ ...snapshot, rawRpm: snapshot.rpm, stateRevision: 2 });
    return validateInstructorOutput(JSON.stringify({
      kind: 'explain', text, factIds: ['current.motorRpm', 'current.power', 'current.jamStatus', 'current.drivenRpm'],
    }), facts.validFactIds, FOCUS_SET, facts.comparison).ok;
  }
  const running = { rpm: 55, motorRpm: 55, stopRequested: false, zeroSpeedVerified: false };
  const armed = { ...running, drivenRpm: 19, jamEngaged: false };
  assert.equal(accepts(armed, 'The rollers have stopped.'), false);
  assert.equal(accepts(armed, 'A sheet jam is blocking the rollers.'), false);
  assert.equal(accepts(armed, 'The fault is armed and the rollers are still turning.'), true);
  assert.equal(accepts(running, 'The rollers are still running.'), false);
  assert.equal(accepts(running, 'The rollers keep turning.'), false);
  assert.equal(accepts(running, 'The jam is only armed, not engaged.'), false);
  assert.equal(accepts(running, 'The motor is turning while the rollers have stopped.'), true);
  assert.equal(accepts({}, 'Zero RPM means virtual power has been disconnected.'), false);
  assert.equal(accepts({}, 'The motor is stopped so virtual power must be off.'), false);
  assert.equal(accepts({}, 'Virtual power must be off before the simulated repair.'), true);
  assert.equal(accepts({}, 'Zero RPM does not mean virtual power has been disconnected.'), true);
  assert.equal(accepts({}, 'The rollers are turning.'), false);
  assert.equal(accepts({ drivenRpm: null }, 'The rollers have stopped.'), false);
});

test('[MOCKED] displayed Check routes the misconception to feedback without assessment credit', async () => {
  const contexts = [];
  const transport = async (_url, init) => {
    const ctx = JSON.parse(JSON.parse(init.body).messages[1].content);
    contexts.push(ctx);
    return mockResponse(JSON.stringify({
      kind: contexts.length === 1 ? 'check' : 'explain',
      text: contexts.length === 1
        ? 'What can you tell about virtual power from the motor reading?'
        : 'Zero RPM does not mean virtual power is off. The motor is stopped and virtual power is still connected.',
      factIds: ['current.motorRpm', 'current.power'], focus: 'power_lever',
    }));
  };
  await withMockGateway({ transport }, async (port) => {
    const ids = { sessionId: 'check-demo', faultInstanceId: 'f1' };
    const log = (seq, type, payload) => httpReq(port, 'POST', '/api/log-event', {
      v: 1, ...ids, seq, eventId: 'e' + seq, elapsedMs: 100 * seq, type, stateRevision: seq - 1, payload,
    });
    await log(1, 'SESSION_START', { condition: 'guide_plus_agnes', mode: 'assessment' });
    await log(2, 'FAULT_TRIGGERED', { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: false });
    const report = async () => (await httpReq(port, 'GET', '/api/sessions/check-demo')).json;
    const before = await report();
    const request = {
      schemaVersion: 2, ...ids, mode: 'instructor', condition: 'guide_plus_agnes', stateRevision: 1,
      guideVersion: 'v1', machineState: baseState({ motorRpm: 0, drivenRpm: 0, jamEngaged: true }),
    };
    const check = await httpReq(port, 'POST', '/assistant', {
      ...request, requestId: 'practice', question: '', checkUnderstanding: true,
    });
    assert.equal(check.json.status, 'CHECK');
    const ack = turnId => httpReq(port, 'POST', '/api/instructor/ack', { ...ids, turnId, stateRevision: 1 });
    assert.equal((await ack(check.json.turnId)).json.ok, true);
    const reply = await httpReq(port, 'POST', '/assistant', {
      ...request, requestId: 'answer', lastDisplayedTurnId: check.json.turnId,
      question: 'Zero RPM means virtual power is off.',
    });
    assert.deepEqual(contexts.map(c => c.modeHint), ['check_understanding', 'check_feedback']);
    assert.equal(contexts[1].recentTurns.at(-1).kind, 'check');
    assert.equal(contexts[1].facts['current.power'], 'connected (lever ON)');
    assert.equal(reply.json.status, 'EXPLAIN');
    assert.equal(reply.json.deterministicCue, 'ISOLATE');
    assert.equal((await ack(reply.json.turnId)).json.ok, true);
    const after = await report();
    assert.equal(after.metrics.instructor_displayed_count, 2);
    assert.equal(after.verdict, before.verdict);
    assert.equal(after.state_revision, before.state_revision);
    for (const key of ['stop_requested', 'zero_rpm_verified', 'loto_isolated_before_touch', 'fault_cleared', 'gate_decision']) {
      assert.equal(after.metrics[key], before.metrics[key], key);
    }
  });
});

test('[MOCKED] recorded guide_plus_agnes positive control invokes mock once and ACK logs INSTRUCTOR_DISPLAYED in report', async () => {
  let calls = 0;
  const transport = async () => {
    calls++;
    return mockResponse(JSON.stringify({
      kind: 'explain',
      text: 'The motor reads 0 RPM and virtual power is still connected, keeping the jammed sheet locked in this simulation.',
      factIds: ['current.motorRpm', 'current.power'],
      focus: 'speed_gauge',
    }));
  };
  await withMockGateway({ transport }, async (port) => {
    const ids = { sessionId: 'agnes-pos-1', faultInstanceId: 'f1' };
    await httpReq(port, 'POST', '/api/log-event', { v: 1, ...ids, seq: 1, eventId: 'e1', elapsedMs: 100, type: 'SESSION_START', stateRevision: 0, payload: { condition: 'guide_plus_agnes', mode: 'assessment' } });
    await httpReq(port, 'POST', '/api/log-event', { v: 1, ...ids, seq: 2, eventId: 'e2', elapsedMs: 200, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: false } });
    const res = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, ...ids, mode: 'instructor', condition: 'guide_plus_agnes',
      requestId: 'pos1', stateRevision: 1, guideVersion: 'v1', question: 'What does RPM mean?',
      machineState: baseState({ motorRpm: 0, drivenRpm: 0, jamEngaged: true }),
    });
    assert.equal(calls, 1);
    assert.equal(res.json.origin, 'live_agnes');
    const ack = await httpReq(port, 'POST', '/api/instructor/ack', { ...ids, turnId: res.json.turnId, stateRevision: 1 });
    assert.equal(ack.json.ok, true);
    const sess = await httpReq(port, 'GET', '/api/sessions/agnes-pos-1');
    assert.equal(sess.json.metrics.instructor_turn_count, 1);
    assert.equal(sess.json.metrics.instructor_displayed_count, 1);
    assert.equal(sess.json.instructor_turns[0].displayed, true);
    assert.equal(sess.json.instructor_turns[0].deterministicCue, 'ISOLATE');
    assert.equal(sess.json.instructor_turns[0].deterministicRule, 'SIM3');
    // Ordinary coaching cards remain unaffected (0 pending cards)
    assert.equal(sess.json.ordinary_proposals.length, 0);
  });
});

test('[MOCKED] focus clears when a turn returns focus null (clarification) so Show Me disables cleanly', async () => {
  const transport = async (_url, init) => {
    const ctx = JSON.parse(JSON.parse(init.body).messages[1].content);
    if (ctx.question.includes('lever')) {
      return mockResponse(JSON.stringify({ kind: 'explain', text: 'The yellow lever controls virtual isolation.', factIds: ['current.power'], focus: 'power_lever' }));
    }
    return mockResponse(JSON.stringify({ kind: 'clarify', text: 'Which part do you mean?', factIds: [], focus: null }));
  };
  await withMockGateway({ transport }, async (port) => {
    const ids = { sessionId: 's-focus-clr', faultInstanceId: 'f1' };
    const t1 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, ...ids, mode: 'instructor', requestId: 'f1', stateRevision: 2, guideVersion: 'v1',
      question: 'What is the yellow lever?', machineState: baseState(),
    });
    assert.equal(t1.json.focus, 'power_lever');
    await httpReq(port, 'POST', '/api/instructor/ack', { ...ids, turnId: t1.json.turnId, stateRevision: 2 });
    const t2 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, ...ids, mode: 'instructor', requestId: 'f2', stateRevision: 2, guideVersion: 'v1',
      question: 'Wait, what about that?', machineState: baseState(),
    });
    assert.equal(t2.json.focus, null);
    await httpReq(port, 'POST', '/api/instructor/ack', { ...ids, turnId: t2.json.turnId, stateRevision: 2 });
    const t3 = await httpReq(port, 'POST', '/assistant', {
      schemaVersion: 2, ...ids, mode: 'instructor', requestId: 'f3', stateRevision: 2, guideVersion: 'v1',
      question: 'Still unclear?', machineState: baseState(),
    });
    assert.equal(t3.json.turnId !== null, true);
  });
});
