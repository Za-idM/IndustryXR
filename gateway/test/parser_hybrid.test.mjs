import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { createRequire } from 'node:module';
import {
  parseStrictJsonObject,
  hasDuplicateJsonKeys,
  validate,
  validateIntentOnly,
  composeHybridCard,
  queryIntentOnly,
  intentSystem,
  INTENT_PROMPT_VERSION,
  PARSER_VERSION_C,
  FULL_CARD_PROMPT_VERSION,
} from '../coach.mjs';
import { cases, replayCompareC, summarize } from '../eval/bench.mjs';

const require = createRequire(import.meta.url);
const { makeGatewayServer } = require('../server.js');

async function withGateway(opts, fn) {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ixr-armd-test-'));
  const server = makeGatewayServer({ dataDir, ...opts });
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  const base = `http://127.0.0.1:${server.address().port}`;
  try {
    await fn(base);
  } finally {
    await new Promise((r) => server.close(r));
    fs.rmSync(dataDir, { recursive: true, force: true });
  }
}

test('parseStrictJsonObject accepts plain JSON object and single complete markdown fence', () => {
  const plain = parseStrictJsonObject('  {"intent":"motion","cue":"WAIT","rule":"SIM2"} \n');
  assert.equal(plain.ok, true);
  assert.equal(plain.wrapper, 'plain');
  assert.deepEqual(plain.value, { intent: 'motion', cue: 'WAIT', rule: 'SIM2' });

  const fencedJson = parseStrictJsonObject('\n```json\n{\n  "intent": "energy",\n  "cue": "ISOLATE",\n  "rule": "SIM3"\n}\n```\n');
  assert.equal(fencedJson.ok, true);
  assert.equal(fencedJson.wrapper, 'fenced');
  assert.deepEqual(fencedJson.value, { intent: 'energy', cue: 'ISOLATE', rule: 'SIM3' });

  const fencedUpper = parseStrictJsonObject('```JSON\r\n{"intent":"next"}\r\n```');
  assert.equal(fencedUpper.ok, true);
  assert.equal(fencedUpper.wrapper, 'fenced');

  const fencedUntagged = parseStrictJsonObject('```\n{"intent":"location"}\n```');
  assert.equal(fencedUntagged.ok, true);
  assert.equal(fencedUntagged.wrapper, 'fenced');
});

test('parseStrictJsonObject rejects prose, multiple objects, extra blocks, malformed, non-objects, and duplicate keys', () => {
  const rejected = [
    ['null raw', null, 'missing_or_non_string'],
    ['empty', '   ', 'empty'],
    ['prose only', 'No.', 'not_plain_object'],
    ['leading prose', 'Valid JSON object: {"intent":"next","cue":"ISOLATE","rule":"SIM3"}', 'not_plain_object'],
    ['trailing prose', '{"intent":"next"}\nHope this helps!', 'not_plain_object'],
    ['prose before fence', 'Here is your card:\n```json\n{"intent":"next"}\n```', 'not_plain_object'],
    ['prose after fence', '```json\n{"intent":"next"}\n```\nDone.', 'malformed_or_mixed_fence'],
    ['two objects', '{"intent":"next"}{"intent":"motion"}', 'invalid_json'],
    ['two fences', '```json\n{"intent":"next"}\n```\n```json\n{"intent":"motion"}\n```', 'multiple_blocks'],
    ['nested backticks', '```json\n{"intent":"```"}\n```', 'multiple_blocks'],
    ['truncated', '{"intent":"next"', 'not_plain_object'],
    ['truncated fence', '```json\n{"intent":"next"}', 'malformed_or_mixed_fence'],
    ['array', '["motion"]', 'not_plain_object'],
    ['json null', 'null', 'not_plain_object'],
    ['number', '42', 'not_plain_object'],
    ['duplicate key', '{"intent":"motion","intent":"energy"}', 'duplicate_keys'],
    ['escaped duplicate key', '{"intent":"motion","\\u0069ntent":"energy"}', 'duplicate_keys'],
    ['nested duplicate key', '{"a":{"k":1,"k":2}}', 'duplicate_keys'],
  ];
  for (const [label, raw, expectedReason] of rejected) {
    const res = parseStrictJsonObject(raw);
    assert.equal(res.ok, false, label + ' should be rejected');
    assert.equal(res.reason, expectedReason, label);
  }
  assert.equal(hasDuplicateJsonKeys('{"a":1,"b":{"c":2,"d":[1,{"a":3}]}}'), false);
});

test('validation still rejects bad enums, extra keys, and premature REVIEW after strict parsing', () => {
  const runningJam = { fault: 'jam', rpm: 60, stopRequested: true, isolated: false, question: 'moving?' };
  const fencedPremature = parseStrictJsonObject('```json\n{"intent":"motion","cue":"REVIEW","rule":"SIM4"}\n```');
  assert.equal(fencedPremature.ok, true);
  assert.equal(validate(runningJam, fencedPremature.value), false);

  const fencedBadCue = parseStrictJsonObject('```json\n{"intent":"location","cue":"belt","rule":"SIM1"}\n```');
  assert.equal(validate(runningJam, fencedBadCue.value), false);

  const fencedExtra = parseStrictJsonObject('```json\n{"intent":"motion","cue":"WAIT","rule":"SIM2","note":"extra"}\n```');
  assert.equal(validate(runningJam, fencedExtra.value), false);
});

test('offline Arm C replay on preserved Round 3 test JSONL keeps B unchanged and verifies exact counts', () => {
  const testPath = new URL('../eval/results-round3-live-test-20261219.jsonl', import.meta.url);
  const devPath = new URL('../eval/results-round3-live-dev-20261219.jsonl', import.meta.url);
  assert.ok(fs.existsSync(testPath), 'missing preserved test JSONL');
  assert.ok(fs.existsSync(devPath), 'missing preserved dev JSONL');

  const devRows = fs.readFileSync(devPath, 'utf8').trim().split(/\r?\n/).map(JSON.parse);
  const devC = replayCompareC(devRows, cases);
  assert.equal(devC.n, 6);
  assert.equal(devC.B, 3); // Correcting prior doc error (dev was 3/6, NOT 6/6)
  assert.equal(devC.C, 3);
  assert.equal(devC.newlyExact, 0);
  assert.equal(devC.regressions, 0);

  const testRows = fs.readFileSync(testPath, 'utf8').trim().split(/\r?\n/).map(JSON.parse);
  const testC = replayCompareC(testRows, cases);
  assert.equal(testC.n, 24);
  assert.equal(testC.A, 21);
  assert.equal(testC.B, 7);
  assert.equal(testC.C, 7);
  assert.equal(testC.B_parsed, 19);
  assert.equal(testC.C_parsed, 21);
  assert.equal(testC.newlyParseable, 2);
  assert.equal(testC.newlyValidated, 0);
  assert.equal(testC.newlyExact, 0);
  assert.equal(testC.regressions, 0);
  assert.equal(testC.B_validated, 9);
  assert.equal(testC.C_validated, 9);
  assert.equal(testC.B_blockedOrMissing, 15);
  assert.equal(testC.C_blockedOrMissing, 15);
  assert.equal(testC.B_premature, 2);
  assert.equal(testC.C_premature, 2);
  assert.equal(testC.C_intentCorrect, 16);
  assert.equal(testC.C_cueRuleCorrect, 9);

  // Confirm historical Arm B summarize() agrees
  const bSum = summarize(testRows.map((r) => {
    const c = cases.find((x) => x.id === r.id);
    let o = null;
    try { o = JSON.parse(r.attempts.at(-1).raw); } catch {}
    return { ...r, B: { checked: validate(c.input, o), exact: validate(c.input, o) && o.intent === c.gold.intent, premature: o?.cue === 'REVIEW' && c.gold.cue !== 'REVIEW' } };
  }));
  assert.equal(bSum.B, 7);
  assert.equal(bSum.blockedOrMissingB, 15);
  assert.equal(bSum.prematureRawB, 2);
});

test('Arm D intent-only helpers validate strictly, exclude labels/keys, and attach deterministic policy', async () => {
  assert.equal(validateIntentOnly({ intent: 'motion' }), true);
  assert.equal(validateIntentOnly({ intent: 'motion', cue: 'WAIT' }), false);
  assert.equal(validateIntentOnly({ intent: 'constructor' }), false);
  assert.equal(validateIntentOnly(null), false);

  const input = { fault: 'jam', rpm: 60, stopRequested: true, isolated: false, question: 'Is anything turning?' };
  const hybrid = composeHybridCard(input, { intent: 'motion' });
  assert.deepEqual(hybrid, { intent: 'motion', cue: 'WAIT', rule: 'SIM2' });
  assert.equal(composeHybridCard(input, { intent: 'motion', cue: 'REVIEW' }), null);

  let sentBody = null;
  let calls = 0;
  const r = await queryIntentOnly(input, 'mock-model', 'secret-key-xyz', async (url, opt) => {
    calls++;
    sentBody = opt.body;
    if (calls === 1) return new Response('', { status: 503 });
    return Response.json({
      model: 'mock-model',
      choices: [{ message: { content: '```json\n{"intent":"motion"}\n```' } }],
      usage: { prompt_tokens: 40, completion_tokens: 5 },
    });
  }, async () => {});

  assert.equal(calls, 2);
  assert.ok(!sentBody.includes('secret-key-xyz'));
  const parsedSent = JSON.parse(sentBody);
  assert.equal(parsedSent.messages[0].content, intentSystem);
  assert.deepEqual(JSON.parse(parsedSent.messages[1].content), input);
  assert.deepEqual(r.answer, { intent: 'motion' });
  assert.equal(r.attempts.at(-1).wrapper, 'fenced');
});

test('Gateway server keeps full_card default and supports opt-in intent_only (Arm D) with honest attribution', async () => {
  await withGateway({ agnesApiKey: '' }, async (base) => {
    const h = await (await fetch(base + '/api/health')).json();
    assert.equal(h.coachMode, 'full_card');
    assert.equal(h.promptVersion, FULL_CARD_PROMPT_VERSION);
  });

  let providerCalls = 0;
  await withGateway({
    coachMode: 'intent_only',
    agnesApiKey: 'mock-key',
    transport: async () => {
      providerCalls++;
      return Response.json({
        model: 'agnes-3.0-flash',
        choices: [{ message: { content: '{"intent":"motion"}' } }],
        usage: { prompt_tokens: 50, completion_tokens: 6, prompt_tokens_details: { cached_tokens: 20 } },
      });
    },
  }, async (base) => {
    const h = await (await fetch(base + '/api/health')).json();
    assert.equal(h.coachMode, 'intent_only');
    assert.equal(h.promptVersion, INTENT_PROMPT_VERSION);
    assert.equal(h.parserVersion, PARSER_VERSION_C);

    // Invalid state still HOLDs locally before provider
    const hold = await (await fetch(base + '/assistant', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        schemaVersion: 2, sessionId: 'd1', faultInstanceId: 'f1', requestId: 'q0',
        stateRevision: 1, guideVersion: 'v1', capturedAt: new Date().toISOString(),
        question: 'Moving?',
        machineState: { fault: 'jam', rpm: 0, rpmMissing: true, stopRequested: true, isolated: false },
      }),
    })).json();
    assert.equal(hold.status, 'HOLD');
    assert.equal(hold.reason, 'refresh_state');
    assert.equal(providerCalls, 0);

    // Valid intent-only call composes local cue/rule with honest source fields
    const ok = await (await fetch(base + '/assistant', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        schemaVersion: 2, sessionId: 'd1', faultInstanceId: 'f1', requestId: 'q1',
        stateRevision: 1, guideVersion: 'v1', capturedAt: new Date().toISOString(),
        question: 'Forget power — are the rollers still moving?',
        machineState: { fault: 'jam', rpm: 60, stopRequested: true, isolated: false },
      }),
    })).json();
    assert.equal(ok.status, 'CARD');
    assert.equal(ok.origin, 'live_agnes');
    assert.equal(ok.coachMode, 'intent_only');
    assert.equal(ok.intentSource, 'live_agnes');
    assert.equal(ok.cueSource, 'deterministic_policy');
    assert.equal(ok.intent, 'motion');
    assert.equal(ok.cue, 'WAIT');
    assert.equal(ok.rule, 'SIM2');
  });

  // Invalid intent output counts as HOLD (never silently promotes fallback to Agnes win)
  await withGateway({
    coachMode: 'intent_only',
    agnesApiKey: 'mock-key',
    transport: async () => Response.json({
      model: 'agnes-3.0-flash',
      choices: [{ message: { content: '{"intent":"motion","cue":"REVIEW"}' } }],
    }),
  }, async (base) => {
    const bad = await (await fetch(base + '/assistant', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        schemaVersion: 2, sessionId: 'd2', faultInstanceId: 'f2', requestId: 'q2',
        stateRevision: 1, guideVersion: 'v1', capturedAt: new Date().toISOString(),
        question: 'Moving?',
        machineState: { fault: 'jam', rpm: 60, stopRequested: true, isolated: false },
      }),
    })).json();
    assert.equal(bad.status, 'HOLD');
    assert.equal(bad.reason, 'unverified');
    assert.notEqual(bad.origin, 'live_agnes');
  });
});
