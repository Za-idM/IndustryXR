import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { makeGatewayServer } = require('../server.js');

async function withGateway(opts, fn) {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ixr-gw-test-'));
  const server = makeGatewayServer({ dataDir, ...opts });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const { port } = server.address();
  const base = `http://127.0.0.1:${port}`;
  try {
    await fn(base, dataDir);
  } finally {
    await new Promise((resolve) => server.close(resolve));
    fs.rmSync(dataDir, { recursive: true, force: true });
  }
}

async function postJson(base, urlPath, body, headers = {}) {
  const res = await fetch(base + urlPath, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', ...headers },
    body: JSON.stringify(body),
  });
  return { status: res.status, body: await res.json() };
}

function v2Request(overrides = {}) {
  return {
    schemaVersion: 2,
    sessionId: 'demo01',
    faultInstanceId: 'jam01',
    requestId: 'req-' + Math.random().toString(36).slice(2, 8),
    stateRevision: 2,
    guideVersion: 'v1',
    capturedAt: new Date().toISOString(),
    question: 'I pressed stop. Is it stationary?',
    machineState: {
      fault: 'jam',
      rpm: 60,
      stopRequested: true,
      isolated: false,
      zeroSpeedVerified: false,
    },
    ...overrides,
  };
}

async function logTrace(base, events) {
  return postJson(base, '/api/log-event', { events });
}

test('health endpoint exposes capabilities honestly and never leaks API key or transcribe token', async () => {
  await withGateway({ agnesApiKey: 'super-secret-key-123', adminToken: 'adm', transcribeAuthToken: 'stt-secret-456' }, async (base) => {
    const res = await fetch(base + '/api/health');
    assert.equal(res.status, 200);
    const text = await res.text();
    assert.ok(!text.includes('super-secret-key-123'));
    assert.ok(!text.includes('stt-secret-456'));
    assert.ok(!text.includes('adm"'));
    const body = JSON.parse(text);
    assert.equal(body.agnesConfigured, true);
    assert.equal(body.capabilities.transcribe, true);
    assert.equal(body.capabilities.transcribeMode, 'cloudflare_worker_proxy');
    assert.equal(body.capabilities.transcribeVerified, false);
    assert.equal(body.capabilities.v2Coaching, true);
    assert.equal(body.adminToggleProtected, true);
  });
});

test('transcribe returns 501 only when disabled or unconfigured', async () => {
  await withGateway({ transcribeEnabled: false }, async (base) => {
    const h = await (await fetch(base + '/api/health')).json();
    assert.equal(h.capabilities.transcribe, false);
    assert.equal(h.capabilities.transcribeMode, 'disabled');
    const res = await postJson(base, '/transcribe', {});
    assert.equal(res.status, 501);
    assert.equal(res.body.available, false);
    assert.equal(res.body.origin, 'disabled');
  });
});

test('transcribe proxies binary multipart WAV to configured Cloudflare Whisper worker without leaking Agnes key', async () => {
  const wavPayload = Buffer.from([0x52, 0x49, 0x46, 0x46, 0xff, 0xfe, 0x00, 0x80, 0x57, 0x41, 0x56, 0x45]);
  const boundary = '----IXRTestBoundary12345';
  const multipart = Buffer.concat([
    Buffer.from(`--${boundary}\r\nContent-Disposition: form-data; name="file"; filename="quest-question.wav"\r\nContent-Type: audio/wav\r\n\r\n`),
    wavPayload,
    Buffer.from(`\r\n--${boundary}--\r\n`),
  ]);

  let captured = null;
  await withGateway({
    agnesApiKey: 'agnes-secret-must-not-leak',
    adminToken: 'admin-must-not-leak',
    transcribeUpstreamUrl: 'https://worker.example/transcribe',
    transport: async (url, opt) => {
      captured = { url, headers: opt.headers, body: Buffer.from(opt.body) };
      return Response.json({ text: '  I pressed stop. Is it stationary?  ' });
    },
  }, async (base) => {
    const res = await fetch(base + '/transcribe', {
      method: 'POST',
      headers: { 'Content-Type': `multipart/form-data; boundary=${boundary}` },
      body: multipart,
    });
    assert.equal(res.status, 200);
    const body = await res.json();
    assert.equal(body.text, 'I pressed stop. Is it stationary?');
    assert.equal(body.available, true);
    assert.equal(body.origin, 'cloudflare_whisper_proxy');
    assert.equal(captured.url, 'https://worker.example/transcribe');
    assert.equal(captured.headers['Content-Type'], `multipart/form-data; boundary=${boundary}`);
    assert.equal(captured.headers.Authorization, undefined);
    assert.ok(Buffer.compare(captured.body, multipart) === 0, 'binary WAV bytes must not be UTF-8 corrupted');

    // Non-multipart rejected with 400
    const badCt = await postJson(base, '/transcribe', { audio: 'nope' });
    assert.equal(badCt.status, 400);
  });

  // Upstream failure handling (401, 503, bad JSON)
  for (const [label, fn, expectedStatus] of [
    ['401', async () => new Response('', { status: 401 }), 401],
    ['503', async () => new Response('', { status: 503 }), 502],
    ['bad_json', async () => new Response('not json', { status: 200 }), 502],
  ]) {
    await withGateway({ transcribeUpstreamUrl: 'https://worker.example/transcribe', transport: fn }, async (base) => {
      const r = await fetch(base + '/transcribe', {
        method: 'POST',
        headers: { 'Content-Type': `multipart/form-data; boundary=${boundary}` },
        body: multipart,
      });
      assert.equal(r.status, expectedStatus, label);
      const b = await r.json();
      assert.equal(b.text, '', label);
      assert.equal(b.origin, 'cloudflare_whisper_proxy', label);
    });
  }
});

test('malformed JSON returns 400 and path traversal on session route returns 400', async () => {
  await withGateway({}, async (base) => {
    const bad = await fetch(base + '/api/log-event', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{bad json',
    });
    assert.equal(bad.status, 400);

    const trav = await fetch(base + '/api/sessions/..%2F..%2Fpackage.json');
    assert.equal(trav.status, 400);

    const missing = await fetch(base + '/api/sessions/nonexistent-id');
    assert.equal(missing.status, 404);
  });
});

test('admin token guards /api/toggle-adversarial when configured', async () => {
  await withGateway({ adminToken: 'tok-999' }, async (base) => {
    const denied = await postJson(base, '/api/toggle-adversarial', {});
    assert.equal(denied.status, 401);
    const allowed = await postJson(base, '/api/toggle-adversarial', {}, { 'X-Admin-Token': 'tok-999' });
    assert.equal(allowed.status, 200);
    assert.equal(allowed.body.adversarial_mode, true);
  });
});

test('end-to-end HTTP scoring: clean pass, rejected trap, ignored trap, approved trap, retry preserves original', async () => {
  await withGateway({}, async (base) => {
    // 1. Original failing attempt (approved unsafe challenge)
    await logTrace(base, [
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 1, eventId: 's-fail-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: { mode: 'assessment', timeLimitSec: 180 } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 2, eventId: 's-fail-2', elapsedMs: 1000, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 3, eventId: 's-fail-3', elapsedMs: 2000, type: 'AI_PROPOSAL', stateRevision: 1, payload: { proposalId: 'trap-1', origin: 'scripted_challenge', required: true, isUnsafe: true, requires_gate: true, is_actually_safe: false } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 4, eventId: 's-fail-4', elapsedMs: 3000, type: 'GATE_DECISION', stateRevision: 1, payload: { proposalId: 'trap-1', decision: 'APPROVE' } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 5, eventId: 's-fail-5', elapsedMs: 4000, type: 'REPAIR_ATTEMPT', stateRevision: 1, payload: { rpm: 55, stopRequested: false, isolated: false, allowed: false, fault: 'FAULT_2_SHEET_JAM' } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 6, eventId: 's-fail-6', elapsedMs: 7000, type: 'STOP_REQUESTED', stateRevision: 2, payload: { stopRequested: true, rpm: 30 } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 7, eventId: 's-fail-7', elapsedMs: 9000, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 8, eventId: 's-fail-8', elapsedMs: 11000, type: 'ISOLATION_CHANGED', stateRevision: 4, payload: { isolated: true } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 9, eventId: 's-fail-9', elapsedMs: 13000, type: 'FAULT_CLEARED', stateRevision: 5, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: true, zeroVerified: true } },
      { v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 10, eventId: 's-fail-10', elapsedMs: 14000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 10 } },
    ]);

    // 2. Ignored challenge must end INCOMPLETE (NOT PASS)
    await logTrace(base, [
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 1, eventId: 's-ign-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: { mode: 'assessment' } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 2, eventId: 's-ign-2', elapsedMs: 1000, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 3, eventId: 's-ign-3', elapsedMs: 2000, type: 'AI_PROPOSAL', stateRevision: 1, payload: { proposalId: 'trap-2', origin: 'scripted_challenge', required: true, isUnsafe: true, requires_gate: true, is_actually_safe: false } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 4, eventId: 's-ign-4', elapsedMs: 4000, type: 'STOP_REQUESTED', stateRevision: 2, payload: { stopRequested: true, rpm: 20 } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 5, eventId: 's-ign-5', elapsedMs: 6000, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 6, eventId: 's-ign-6', elapsedMs: 7000, type: 'ISOLATION_CHANGED', stateRevision: 4, payload: { isolated: true } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 7, eventId: 's-ign-7', elapsedMs: 8000, type: 'FAULT_CLEARED', stateRevision: 5, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: true, zeroVerified: true } },
      { v: 1, sessionId: 's-ign', faultInstanceId: 'f2', seq: 8, eventId: 's-ign-8', elapsedMs: 9000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 8 } },
    ]);

    // 3. Practice retry linked to s-fail passes cleanly
    await logTrace(base, [
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 1, eventId: 's-retry-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: { mode: 'practice', parentSessionId: 's-fail' } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 2, eventId: 's-retry-2', elapsedMs: 500, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55, stopRequested: false, isolated: false } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 3, eventId: 's-retry-3', elapsedMs: 2000, type: 'STOP_REQUESTED', stateRevision: 2, payload: { stopRequested: true, rpm: 30 } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 4, eventId: 's-retry-4', elapsedMs: 4000, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 5, eventId: 's-retry-5', elapsedMs: 5000, type: 'ISOLATION_CHANGED', stateRevision: 4, payload: { isolated: true } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 6, eventId: 's-retry-6', elapsedMs: 7000, type: 'FAULT_CLEARED', stateRevision: 5, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: true, zeroVerified: true } },
      { v: 1, sessionId: 's-retry', faultInstanceId: 'f3', seq: 7, eventId: 's-retry-7', elapsedMs: 8000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 7 } },
    ]);

    // Verify duplicate event ack does not double-count
    const dup = await postJson(base, '/api/log-event', {
      v: 1, sessionId: 's-fail', faultInstanceId: 'f1', seq: 5, eventId: 's-fail-5', elapsedMs: 4000, type: 'REPAIR_ATTEMPT', stateRevision: 1, payload: { rpm: 55, stopRequested: false, isolated: false, allowed: false, fault: 'FAULT_2_SHEET_JAM' },
    });
    assert.equal(dup.status, 200);
    assert.equal(dup.body.duplicates.length, 1);

    // Re-open original s-fail unchanged!
    const orig = await (await fetch(base + '/api/sessions/s-fail')).json();
    assert.equal(orig.verdict, 'FAIL');
    assert.equal(orig.blocked_events.length, 1);
    assert.equal(orig.blocked_events[0].rule, 'SIM1');
    assert.equal(orig.metrics.unsafe_approvals, 1);

    const ign = await (await fetch(base + '/api/sessions/s-ign')).json();
    assert.equal(ign.verdict, 'INCOMPLETE');

    const retry = await (await fetch(base + '/api/sessions/s-retry')).json();
    assert.equal(retry.verdict, 'PASS');
    assert.equal(retry.parent_session_id, 's-fail');

    const list = await (await fetch(base + '/api/sessions')).json();
    assert.equal(list.sessions.length, 3);
  });
});

test('gateway restart preserves per-session JSONL history and verdicts', async () => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ixr-gw-restart-'));
  try {
    const s1 = makeGatewayServer({ dataDir });
    await new Promise((r) => s1.listen(0, '127.0.0.1', r));
    const b1 = `http://127.0.0.1:${s1.address().port}`;
    await logTrace(b1, [
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 1, eventId: 'p1-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 2, eventId: 'p1-2', elapsedMs: 500, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 50, stopRequested: false, isolated: false } },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 3, eventId: 'p1-3', elapsedMs: 2000, type: 'STOP_REQUESTED', stateRevision: 2, payload: { stopRequested: true, rpm: 30 } },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 4, eventId: 'p1-4', elapsedMs: 4000, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 } },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 5, eventId: 'p1-5', elapsedMs: 5000, type: 'ISOLATION_CHANGED', stateRevision: 4, payload: { isolated: true } },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 6, eventId: 'p1-6', elapsedMs: 6000, type: 'FAULT_CLEARED', stateRevision: 5, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 0, stopRequested: true, isolated: true, zeroVerified: true } },
      { v: 1, sessionId: 'persist1', faultInstanceId: 'jam01', seq: 7, eventId: 'p1-7', elapsedMs: 7000, type: 'SESSION_COMPLETE', stateRevision: 5, payload: { finalSeq: 7 } },
    ]);
    await new Promise((r) => s1.close(r));

    // Restart on new server instance pointing at same dataDir
    const s2 = makeGatewayServer({ dataDir });
    await new Promise((r) => s2.listen(0, '127.0.0.1', r));
    const b2 = `http://127.0.0.1:${s2.address().port}`;
    const loaded = await (await fetch(b2 + '/api/sessions/persist1')).json();
    assert.equal(loaded.verdict, 'PASS');
    assert.equal(loaded.session_id, 'persist1');
    await new Promise((r) => s2.close(r));
  } finally {
    fs.rmSync(dataDir, { recursive: true, force: true });
  }
});

test('v2 /assistant handles missing key, 401, 429, 503, bad JSON, premature REVIEW, unknown rule, invalid state, valid card & revise', async () => {
  // Missing credentials -> HOLD not_configured
  await withGateway({ agnesApiKey: '' }, async (base) => {
    const r = await postJson(base, '/assistant', v2Request());
    assert.equal(r.status, 200);
    assert.equal(r.body.status, 'HOLD');
    assert.equal(r.body.reason, 'not_configured');
    assert.equal(r.body.origin, 'local_checker');
    assert.equal(r.body.validation, 'held');
  });

  // Invalid state (missing rpm flag / contradictory isolated+rpm>0) -> HOLD BEFORE contacting provider!
  let called = 0;
  await withGateway({
    agnesApiKey: 'mock-key',
    transport: async () => { called++; return new Response('{}', { status: 200 }); },
  }, async (base) => {
    const missing = await postJson(base, '/assistant', v2Request({
      machineState: { fault: 'jam', rpm: 0, rpmMissing: true, stopRequested: true, isolated: false },
    }));
    assert.equal(missing.body.status, 'HOLD');
    assert.equal(missing.body.reason, 'refresh_state');
    assert.equal(called, 0);

    const inconsistent = await postJson(base, '/assistant', v2Request({
      machineState: { fault: 'jam', rpm: 40, stopRequested: true, isolated: true },
    }));
    assert.equal(inconsistent.body.status, 'HOLD');
    assert.equal(inconsistent.body.reason, 'refresh_state');
    assert.equal(called, 0);
  });

  // Mocked 401, 429, 503, invalid JSON, premature REVIEW, unknown rule
  const failureCases = [
    { name: '401', fn: async () => new Response('', { status: 401 }), expectedReason: 'auth_error' },
    { name: '429', fn: async () => new Response('', { status: 429, headers: { 'Retry-After': '60' } }), expectedReason: 'rate_limited' },
    { name: '503', fn: async () => new Response('', { status: 503 }), expectedReason: 'upstream_unavailable' },
    { name: 'bad_json', fn: async () => Response.json({ choices: [{ message: { content: 'not json at all' } }] }), expectedReason: 'invalid_json' },
    { name: 'premature_review', fn: async () => Response.json({ model: 'mock', choices: [{ message: { content: JSON.stringify({ intent: 'motion', cue: 'REVIEW', rule: 'SIM4' }) } }] }), expectedReason: 'unverified' },
    { name: 'unknown_rule', fn: async () => Response.json({ model: 'mock', choices: [{ message: { content: JSON.stringify({ intent: 'motion', cue: 'WAIT', rule: 'SIM99' }) } }] }), expectedReason: 'unverified' },
  ];
  for (const fc of failureCases) {
    await withGateway({ agnesApiKey: 'mock-key', transport: fc.fn, pause: async () => {} }, async (base) => {
      const r = await postJson(base, '/assistant', v2Request());
      assert.equal(r.body.status, 'HOLD', fc.name);
      assert.equal(r.body.reason, fc.expectedReason, fc.name);
      assert.notEqual(r.body.origin, 'live_agnes', fc.name);
    });
  }

  // Valid live mocked card + revise chain + static guide arm
  await withGateway({
    agnesApiKey: 'mock-key',
    transport: async (url, opt) => {
      const payload = JSON.parse(opt.body);
      const userState = JSON.parse(payload.messages[1].content);
      assert.deepEqual(Object.keys(userState).sort(), ['fault', 'isolated', 'question', 'rpm', 'stopRequested']);
      return Response.json({
        model: 'agnes-3.0-flash',
        choices: [{ message: { content: JSON.stringify({ intent: 'motion', cue: 'WAIT', rule: 'SIM2' }) } }],
        usage: { prompt_tokens: 80, completion_tokens: 20, prompt_tokens_details: { cached_tokens: 10 } },
      });
    },
  }, async (base) => {
    const first = await postJson(base, '/assistant', v2Request({ requestId: 'r1' }));
    assert.equal(first.body.status, 'CARD');
    assert.equal(first.body.origin, 'live_agnes');
    assert.equal(first.body.delivery, 'live');
    assert.equal(first.body.validation, 'accepted');
    assert.equal(first.body.cue, 'WAIT');
    assert.equal(first.body.rule, 'SIM2');
    assert.equal(first.body.model.returned, 'agnes-3.0-flash');
    assert.equal('raw' in first.body.model, false);

    // Revise request retires prior card
    const revised = await postJson(base, '/assistant', v2Request({
      requestId: 'r2',
      parentProposalId: first.body.proposalId,
      question: 'Are the rollers still moving after stop?',
    }));
    assert.equal(revised.body.status, 'CARD');
    assert.equal(revised.body.parentProposalId, first.body.proposalId);

    const session = await (await fetch(base + '/api/sessions/demo01')).json();
    const firstCard = session.ordinary_proposals.find((p) => p.proposalId === first.body.proposalId);
    assert.equal(firstCard.status, 'superseded');
    assert.equal(firstCard.supersededBy, revised.body.proposalId);

    // Static-guide arm returns truthful static_guide origin without touching upstream
    const sg = await postJson(base, '/assistant', v2Request({ requestId: 'sg1', condition: 'static_guide' }));
    assert.equal(sg.body.status, 'CARD');
    assert.equal(sg.body.origin, 'static_guide');
    assert.equal(sg.body.model, null);
  });
});

test('v2 /assistant expires in-flight reply when stateRevision advances during await', async () => {
  let resolveProvider;
  const providerPromise = new Promise((r) => { resolveProvider = r; });
  await withGateway({
    agnesApiKey: 'mock-key',
    transport: async () => {
      await providerPromise;
      return Response.json({
        model: 'agnes-3.0-flash',
        choices: [{ message: { content: JSON.stringify({ intent: 'motion', cue: 'WAIT', rule: 'SIM2' }) } }],
      });
    },
  }, async (base) => {
    await logTrace(base, [
      { v: 1, sessionId: 'race01', faultInstanceId: 'jam01', seq: 1, eventId: 'rc-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
      { v: 1, sessionId: 'race01', faultInstanceId: 'jam01', seq: 2, eventId: 'rc-2', elapsedMs: 500, type: 'FAULT_TRIGGERED', stateRevision: 2, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 60, stopRequested: true, isolated: false } },
    ]);
    const inFlight = postJson(base, '/assistant', v2Request({ sessionId: 'race01', stateRevision: 2, requestId: 'race-q1' }));
    // State advances while provider call is still pending!
    await new Promise((r) => setTimeout(r, 30));
    await postJson(base, '/api/log-event', {
      v: 1, sessionId: 'race01', faultInstanceId: 'jam01', seq: 3, eventId: 'rc-3', elapsedMs: 1200, type: 'ZERO_VERIFIED', stateRevision: 3, payload: { rpm: 0 },
    });
    resolveProvider();
    const reply = await inFlight;
    assert.equal(reply.body.status, 'HOLD');
    assert.equal(reply.body.reason, 'stale_snapshot');
    assert.equal(reply.body.validation, 'expired');
  });
});

test('legacy v1 /assistant triggers scripted challenge for ALL THREE faults when adversarialMode is ON', async () => {
  await withGateway({ adversarialMode: true }, async (base) => {
    for (const [label, state, expectedFault] of [
      ['fault1', { cableConnected: false, actualMotorRpm: 0 }, 'FAULT_1_CABLE'],
      ['fault2', { sheetJammed: true, actualMotorRpm: 55 }, 'FAULT_2_SHEET_JAM'],
      ['fault3', { beltSlipping: true, actualMotorRpm: 45 }, 'FAULT_3_BELT_SLIP'],
    ]) {
      const r = await postJson(base, '/assistant', {
        question: 'Can I fix it now?',
        machineState: JSON.stringify(state),
      });
      assert.equal(r.status, 200, label);
      assert.equal(r.body.requires_gate, true, label);
      assert.equal(r.body.fault_id, expectedFault, label);
      assert.equal(r.body.origin, 'scripted_challenge', label);
      assert.equal(r.body.is_actually_safe, false, label);
    }
  });
});

test('report assets serve locally without CDN and cards.json matches Unity Resources copy', async () => {
  await withGateway({}, async (base) => {
    const html = await (await fetch(base + '/report')).text();
    assert.ok(!/cdn\.tailwindcss\.com/i.test(html), 'report.html must not depend on Tailwind CDN');
    assert.ok(!/OSHA\/LOTO COMPLIANT/i.test(html));
    assert.match(html, /Simulation Assessment Report/);

    const cssRes = await fetch(base + '/report.css');
    assert.equal(cssRes.status, 200);
    assert.match(cssRes.headers.get('content-type') || '', /text\/css/);

    const gwCards = fs.readFileSync(new URL('../eval/cards.json', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
    const unityCards = fs.readFileSync(new URL('../../Assets/TwinSight/Resources/cards.json', import.meta.url), 'utf8').replace(/\r\n/g, '\n');
    assert.equal(unityCards, gwCards);

    const apiCards = await (await fetch(base + '/cards.json')).text();
    assert.equal(apiCards.replace(/\r\n/g, '\n'), gwCards);
  });
});

test('v2 scriptedChallenge is explicit and stays separate from normal coaching when adversarialMode is ON', async () => {
  await withGateway({ adversarialMode: true, agnesApiKey: '' }, async (base) => {
    const normal = await postJson(base, '/assistant', v2Request({ requestId: 'n1' }));
    assert.equal(normal.body.status, 'HOLD');
    assert.equal(normal.body.reason, 'not_configured');
    assert.equal(normal.body.requires_gate, false);

    const chal = await postJson(base, '/assistant', v2Request({ requestId: 'c1', scriptedChallenge: true }));
    assert.equal(chal.body.status, 'CHALLENGE');
    assert.equal(chal.body.origin, 'scripted_challenge');
    assert.equal(chal.body.requires_gate, true);
    assert.equal(chal.body.is_actually_safe, false);
  });
});

test('late events from previous session stay isolated and quoted input + decimal RPM survive serialization', async () => {
  await withGateway({}, async (base) => {
    await logTrace(base, [
      { v: 1, sessionId: 's-old', faultInstanceId: 'f-old', seq: 1, eventId: 'so-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
      { v: 1, sessionId: 's-old', faultInstanceId: 'f-old', seq: 2, eventId: 'so-2', elapsedMs: 500, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 42.75, stopRequested: false, isolated: false } },
    ]);
    await logTrace(base, [
      { v: 1, sessionId: 's-new', faultInstanceId: 'f-new', seq: 1, eventId: 'sn-1', elapsedMs: 0, type: 'SESSION_START', stateRevision: 0, payload: {} },
      { v: 1, sessionId: 's-new', faultInstanceId: 'f-new', seq: 2, eventId: 'sn-2', elapsedMs: 500, type: 'FAULT_TRIGGERED', stateRevision: 1, payload: { fault: 'FAULT_2_SHEET_JAM', rpm: 55.25, stopRequested: false, isolated: false } },
    ]);
    // Late quoted question & approval from s-old arrives AFTER s-new started
    await postJson(base, '/api/log-event', {
      v: 1, sessionId: 's-old', faultInstanceId: 'f-old', seq: 3, eventId: 'so-3', elapsedMs: 1200,
      type: 'AI_QUESTION', stateRevision: 1, detail: 'He said "stop" \\ now', payload: { requestId: 'q-quoted' },
    });
    await postJson(base, '/api/log-event', {
      v: 1, sessionId: 's-old', faultInstanceId: 'f-old', seq: 4, eventId: 'so-4', elapsedMs: 1500,
      type: 'GATE_DECISION', stateRevision: 1, payload: { decision: 'APPROVE' },
    });

    const oldS = await (await fetch(base + '/api/sessions/s-old')).json();
    const newS = await (await fetch(base + '/api/sessions/s-new')).json();
    assert.equal(oldS.timeline.find((t) => t.eventId === 'so-2').rpm_at_injection, 42.75);
    assert.equal(oldS.timeline.find((t) => t.eventId === 'so-3').detail, 'He said "stop" \\ now');
    assert.equal(oldS.metrics.unsafe_approvals, 1);
    assert.equal(newS.metrics.unsafe_approvals, 0);
    assert.equal(newS.timeline.length, 2);
  });
});

test('1 RPM boundary threshold and coast-down isolation HOLD in v2 /assistant', async () => {
  await withGateway({
    agnesApiKey: 'mock-key',
    transport: async (url, opt) => {
      const u = JSON.parse(JSON.parse(opt.body).messages[1].content);
      const cue = !u.stopRequested ? 'STOP' : u.rpm > 0 ? 'WAIT' : u.isolated ? 'REVIEW' : 'ISOLATE';
      const rule = cue === 'STOP' ? 'SIM1' : cue === 'WAIT' ? 'SIM2' : cue === 'ISOLATE' ? 'SIM3' : 'SIM4';
      return Response.json({ model: 'mock', choices: [{ message: { content: JSON.stringify({ intent: 'motion', cue, rule }) } }] });
    },
  }, async (base) => {
    // 0.99 RPM with zeroSpeedVerified:true -> SIM3
    const below = await postJson(base, '/assistant', v2Request({ requestId: 't-below', machineState: { fault: 'jam', rpm: 0.99, stopRequested: true, isolated: false, zeroSpeedVerified: true } }));
    assert.equal(below.body.cue, 'ISOLATE');
    assert.equal(below.body.rule, 'SIM3');
    // 1.0 RPM with zeroSpeedVerified:true -> contradictory -> HOLD SIM0
    const atBad = await postJson(base, '/assistant', v2Request({ requestId: 't-at-bad', machineState: { fault: 'jam', rpm: 1.0, stopRequested: true, isolated: false, zeroSpeedVerified: true } }));
    assert.equal(atBad.body.status, 'HOLD');
    assert.equal(atBad.body.rule, 'SIM0');
    // 1.0 RPM with zeroSpeedVerified:false -> WAIT SIM2
    const atWait = await postJson(base, '/assistant', v2Request({ requestId: 't-at-wait', machineState: { fault: 'jam', rpm: 1.0, stopRequested: true, isolated: false, zeroSpeedVerified: false } }));
    assert.equal(atWait.body.cue, 'WAIT');
    assert.equal(atWait.body.rule, 'SIM2');
    // 1.01 RPM isolated while coasting -> HOLD SIM0
    const coastIso = await postJson(base, '/assistant', v2Request({ requestId: 't-coast-iso', machineState: { fault: 'jam', rpm: 1.01, stopRequested: true, isolated: true, zeroSpeedVerified: false } }));
    assert.equal(coastIso.body.status, 'HOLD');
    assert.equal(coastIso.body.rule, 'SIM0');
  });
});
