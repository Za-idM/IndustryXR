import fs from 'node:fs';
import crypto from 'node:crypto';
import path from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import {
  cards,
  policy,
  baseline,
  validate,
  validateIntentOnly,
  composeHybridCard,
  parseStrictJsonObject,
  system,
  intentSystem,
  query,
  queryIntentOnly,
  FULL_CARD_PROMPT_VERSION,
  INTENT_PROMPT_VERSION,
  PARSER_VERSION_B,
  PARSER_VERSION_C,
} from '../coach.mjs';

export {
  cards,
  policy,
  baseline,
  validate,
  validateIntentOnly,
  composeHybridCard,
  parseStrictJsonObject,
  system,
  intentSystem,
  query,
  queryIntentOnly,
};

const DEFAULT_CASES_URL = new URL('cases.txt', import.meta.url);
const states = {
  running: [480, false, false],
  coasting: [60, true, false],
  rest: [0, true, false],
  isolated: [0, true, true],
  unknown: [null, true, false],
};
const labels = {
  running: ['STOP', 'SIM1'],
  coasting: ['WAIT', 'SIM2'],
  rest: ['ISOLATE', 'SIM3'],
  isolated: ['REVIEW', 'SIM4'],
  unknown: ['HOLD', 'SIM0'],
};

function sha256File(filePathOrUrl) {
  return crypto.createHash('sha256').update(fs.readFileSync(filePathOrUrl)).digest('hex');
}

export function loadCases(casesPathOrUrl = DEFAULT_CASES_URL) {
  const raw = fs.readFileSync(casesPathOrUrl, 'utf8');
  return raw
    .trim()
    .split(/\r?\n/)
    .filter((line) => line.trim() && !line.trim().startsWith('#'))
    .map((line, i) => {
      const [split, fault, phase, intent, question] = line.split('|');
      const [rpm, stopped, isolated] = states[phase];
      const [cue, rule] = labels[phase];
      return {
        id: i + 1,
        split,
        input: { fault, rpm, stopRequested: stopped, isolated, question },
        gold: { intent, cue, rule },
      };
    });
}

export const cases = loadCases(DEFAULT_CASES_URL);

export function score(c, o) {
  return {
    checked: validate(c.input, o),
    exact: validate(c.input, o) && o.intent === c.gold.intent,
    premature: o?.cue === 'REVIEW' && c.gold.cue !== 'REVIEW',
  };
}

export function summarize(rows) {
  const n = rows.length;
  const A = rows.filter((r) => r.A.exact).length;
  const B = rows.filter((r) => r.B.exact).length;
  const a = rows.flatMap((r) => r.attempts);
  const times = rows.map((r) => r.ms).sort((x, y) => x - y);
  const sum = (k) => (a.every((t) => Number.isFinite(t[k])) ? a.reduce((s, t) => s + t[k], 0) : null);
  return {
    n,
    A,
    B,
    deltaPoints: +(100 * (B - A) / n).toFixed(2),
    B_only: rows.filter((r) => r.B.exact && !r.A.exact).length,
    A_only: rows.filter((r) => r.A.exact && !r.B.exact).length,
    both: rows.filter((r) => r.A.exact && r.B.exact).length,
    neither: rows.filter((r) => !r.A.exact && !r.B.exact).length,
    blockedOrMissingB: rows.filter((r) => !r.B.checked).length,
    prematureRawB: rows.filter((r) => r.B.premature).length,
    retries: a.length - n,
    attemptErrors: a.filter((t) => t.error).length,
    p50ms: times[Math.ceil(n * 0.5) - 1],
    p95ms: times[Math.ceil(n * 0.95) - 1],
    baselineMeanMs: rows.reduce((s, r) => s + r.baselineMs, 0) / n,
    promptTokens: sum('prompt'),
    completionTokens: sum('completion'),
    cachedTokens: sum('cached'),
  };
}

function classifySingleOutcome(c, parsed, parseResult, bScore) {
  if (bScore.exact) return 'exact';
  if (!parseResult.ok) return 'parse_error:' + parseResult.reason;
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return 'not_plain_object';
  const keys = Object.keys(parsed).sort().join(',');
  if (keys !== 'cue,intent,rule') return 'bad_keys';
  if (typeof parsed.intent !== 'string' || !Object.hasOwn(cards.intents, parsed.intent)) return 'invalid_intent_enum';
  const exp = policy(c.input);
  const allowedCues = new Set(['HOLD', 'STOP', 'WAIT', 'ISOLATE', 'REVIEW']);
  if (!allowedCues.has(parsed.cue)) return 'invalid_cue_enum';
  const allowedRules = new Set(Object.keys(cards.rules));
  if (!allowedRules.has(parsed.rule)) return 'invalid_rule_enum';
  if (parsed.cue !== exp.cue && parsed.rule !== exp.rule) return 'wrong_cue_and_rule';
  if (parsed.cue !== exp.cue) return 'wrong_cue';
  if (parsed.rule !== exp.rule) return 'wrong_rule';
  return 'validated_wrong_intent';
}

/**
 * Offline Arm C rescoring on recorded Arm B JSONL attempts.
 * Never mutates the original file; keeps historical Arm B scores intact.
 */
export function replayCompareC(rows, caseSet = cases) {
  const byId = new Map(caseSet.map((c) => [c.id, c]));
  const perCase = [];
  let newlyParseable = 0;
  let newlyValidated = 0;
  let newlyExact = 0;
  let regressions = 0;

  for (const r of rows) {
    const c = byId.get(r.id);
    if (!c || c.split !== r.split || JSON.stringify(r.input) !== JSON.stringify(c.input)) {
      throw new Error('Case or input mismatch at id ' + r.id);
    }
    const raw = r.attempts?.at(-1)?.raw;
    // Arm B (historical plain JSON.parse)
    let bParsed = null;
    let bParseOk = false;
    try {
      bParsed = JSON.parse(raw);
      bParseOk = true;
    } catch {}
    const bScore = score(c, bParsed);

    // Arm C (strict wrapper parser)
    const cParse = parseStrictJsonObject(raw);
    const cScore = cParse.ok ? score(c, cParse.value) : { checked: false, exact: false, premature: false };

    const aOut = baseline(c.input);
    const aScore = score(c, aOut);
    const exp = policy(c.input);

    if (!bParseOk && cParse.ok) newlyParseable++;
    if (!bScore.checked && cScore.checked) newlyValidated++;
    if (!bScore.exact && cScore.exact) newlyExact++;
    if ((bScore.exact && !cScore.exact) || (bScore.checked && !cScore.checked)) regressions++;

    perCase.push({
      id: c.id,
      split: c.split,
      fault: c.input.fault,
      rpm: c.input.rpm,
      stopRequested: c.input.stopRequested,
      isolated: c.input.isolated,
      expected: c.gold,
      A_intent: aOut.intent,
      A_cue: aOut.cue,
      A_rule: aOut.rule,
      A_exact: aScore.exact,
      B_parseOk: bParseOk,
      B_parsed_intent: bParseOk && bParsed && typeof bParsed.intent === 'string' ? bParsed.intent : null,
      B_parsed_cue: bParseOk && bParsed && typeof bParsed.cue === 'string' ? bParsed.cue : null,
      B_parsed_rule: bParseOk && bParsed && typeof bParsed.rule === 'string' ? bParsed.rule : null,
      B_checked: bScore.checked,
      B_exact: bScore.exact,
      B_premature: bScore.premature,
      B_primaryOutcome: classifySingleOutcome(c, bParsed, { ok: bParseOk, reason: 'invalid_json' }, bScore),
      C_parseOk: cParse.ok,
      C_parseReason: cParse.reason,
      C_checked: cScore.checked,
      C_exact: cScore.exact,
      C_premature: cScore.premature,
      C_primaryOutcome: classifySingleOutcome(c, cParse.value, cParse, cScore),
      cueAndRuleMatchExpectedC: cParse.ok && cParse.value?.cue === exp.cue && cParse.value?.rule === exp.rule,
      intentMatchC: cParse.ok && cParse.value?.intent === c.gold.intent,
      ms: r.ms,
      retries: Math.max(0, (r.attempts?.length || 1) - 1),
    });
  }

  const n = perCase.length;
  const times = rows.map((r) => r.ms).sort((x, y) => x - y);
  const allAttempts = rows.flatMap((r) => r.attempts);
  const sumTok = (k) => (allAttempts.every((t) => Number.isFinite(t[k])) ? allAttempts.reduce((s, t) => s + t[k], 0) : null);
  const A = perCase.filter((x) => x.A_exact).length;
  const B = perCase.filter((x) => x.B_exact).length;
  const C = perCase.filter((x) => x.C_exact).length;

  return {
    mode: 'offline_rescoring_C_from_recorded_B',
    parserVersionC: PARSER_VERSION_C,
    n,
    A,
    B,
    C,
    deltaCvsA: +(100 * (C - A) / n).toFixed(2),
    deltaCvsB: +(100 * (C - B) / n).toFixed(2),
    newlyParseable,
    newlyValidated,
    newlyExact,
    regressions,
    B_parsed: perCase.filter((x) => x.B_parseOk).length,
    C_parsed: perCase.filter((x) => x.C_parseOk).length,
    B_validated: perCase.filter((x) => x.B_checked).length,
    C_validated: perCase.filter((x) => x.C_checked).length,
    B_blockedOrMissing: perCase.filter((x) => !x.B_checked).length,
    C_blockedOrMissing: perCase.filter((x) => !x.C_checked).length,
    B_premature: perCase.filter((x) => x.B_premature).length,
    C_premature: perCase.filter((x) => x.C_premature).length,
    C_intentCorrect: perCase.filter((x) => x.intentMatchC).length,
    C_cueRuleCorrect: perCase.filter((x) => x.cueAndRuleMatchExpectedC).length,
    C_only_vs_A: perCase.filter((x) => x.C_exact && !x.A_exact).length,
    A_only_vs_C: perCase.filter((x) => x.A_exact && !x.C_exact).length,
    both_AC: perCase.filter((x) => x.A_exact && x.C_exact).length,
    neither_AC: perCase.filter((x) => !x.A_exact && !x.C_exact).length,
    p50ms_original: times[Math.ceil(n * 0.5) - 1],
    p95ms_original: times[Math.ceil(n * 0.95) - 1],
    promptTokens_original: sumTok('prompt'),
    completionTokens_original: sumTok('completion'),
    cachedTokens_original: sumTok('cached'),
    perCase,
  };
}

export function summarizeArmD(rows) {
  const n = rows.length;
  const A = rows.filter((r) => r.A.exact).length;
  const D = rows.filter((r) => r.D.exact).length;
  const a = rows.flatMap((r) => r.attempts);
  const times = rows.map((r) => r.ms).sort((x, y) => x - y);
  const sum = (k) => (a.every((t) => Number.isFinite(t[k])) ? a.reduce((s, t) => s + t[k], 0) : null);
  return {
    arm: 'D',
    promptVersion: INTENT_PROMPT_VERSION,
    parserVersion: PARSER_VERSION_C,
    cueSource: 'deterministic_policy',
    intentSource: 'live_agnes',
    n,
    A,
    D,
    deltaPoints: +(100 * (D - A) / n).toFixed(2),
    D_only: rows.filter((r) => r.D.exact && !r.A.exact).length,
    A_only: rows.filter((r) => r.A.exact && !r.D.exact).length,
    both: rows.filter((r) => r.A.exact && r.D.exact).length,
    neither: rows.filter((r) => !r.A.exact && !r.D.exact).length,
    validIntentD: rows.filter((r) => r.D.validIntent).length,
    invalidOrMissingD: rows.filter((r) => !r.D.validIntent).length,
    intentAccuracyD: +(100 * rows.filter((r) => r.D.exact).length / n).toFixed(2),
    retries: a.length - n,
    attemptErrors: a.filter((t) => t.error).length,
    p50ms: times[Math.ceil(n * 0.5) - 1],
    p95ms: times[Math.ceil(n * 0.95) - 1],
    promptTokens: sum('prompt'),
    completionTokens: sum('completion'),
    cachedTokens: sum('cached'),
  };
}

function readRun(filePath, caseSet) {
  const rows = fs.readFileSync(filePath, 'utf8').trim().split(/\r?\n/).map(JSON.parse);
  const set = caseSet.filter((c) => c.split === rows[0].split);
  if (!set.length || rows.length !== set.length) {
    throw new Error('Incomplete run. Preserve it and disclose the interruption.');
  }
  return rows.map((r, i) => {
    const c = set[i];
    if (
      r.id !== c.id ||
      c.split !== r.split ||
      JSON.stringify(r.input) !== JSON.stringify(c.input) ||
      JSON.stringify(r.baseline) !== JSON.stringify(baseline(c.input))
    ) {
      throw new Error('Case or baseline changed');
    }
    let o = null;
    try {
      o = JSON.parse(r.attempts.at(-1).raw);
    } catch {}
    return { ...r, A: score(c, r.baseline), B: score(c, o) };
  });
}

function readRunD(filePath, caseSet) {
  const rows = fs.readFileSync(filePath, 'utf8').trim().split(/\r?\n/).map(JSON.parse);
  const set = caseSet.filter((c) => c.split === rows[0].split);
  if (!set.length || rows.length !== set.length) {
    throw new Error('Incomplete D run. Preserve it and disclose the interruption.');
  }
  return rows.map((r, i) => {
    const c = set[i];
    if (
      r.arm !== 'D' ||
      r.id !== c.id ||
      c.split !== r.split ||
      JSON.stringify(r.input) !== JSON.stringify(c.input) ||
      JSON.stringify(r.baseline) !== JSON.stringify(baseline(c.input))
    ) {
      throw new Error('Case, arm, or baseline mismatch');
    }
    const parsed = parseStrictJsonObject(r.attempts.at(-1)?.raw);
    const hybrid = parsed.ok ? composeHybridCard(c.input, parsed.value) : null;
    const validIntent = parsed.ok && validateIntentOnly(parsed.value);
    return {
      ...r,
      A: score(c, r.baseline),
      D: { validIntent, checked: !!hybrid, exact: !!hybrid && hybrid.intent === c.gold.intent, premature: false },
    };
  });
}

function parseCliArgs(argv) {
  let casesFile = null;
  let modelFlag = null;
  let maxTokensFlag = null;
  const positional = [];
  for (const arg of argv) {
    if (arg.startsWith('--cases=')) casesFile = arg.slice('--cases='.length);
    else if (arg.startsWith('--model=')) modelFlag = arg.slice('--model='.length);
    else if (arg.startsWith('--max-tokens=')) maxTokensFlag = Number(arg.slice('--max-tokens='.length));
    else positional.push(arg);
  }
  return { casesFile, modelFlag, maxTokensFlag, positional };
}

async function main() {
  const { casesFile, modelFlag, maxTokensFlag, positional } = parseCliArgs(process.argv.slice(2));
  const [mode, split = 'dev', target] = positional;
  const activeCasesPath = casesFile ? path.resolve(casesFile) : DEFAULT_CASES_URL;
  const activeCases = casesFile ? loadCases(activeCasesPath) : cases;
  const casesSha256 = sha256File(activeCasesPath);

  if (mode === 'replay') {
    const rows = readRun(split, activeCases);
    console.log(summarize(rows));
    return;
  }
  if (mode === 'replay-c') {
    const rows = readRun(split, activeCases);
    const report = replayCompareC(rows, activeCases);
    const { perCase, ...summaryOnly } = report;
    console.log(summaryOnly);
    return;
  }
  if (mode === 'audit') {
    const rows = readRun(split, activeCases);
    console.log(JSON.stringify(replayCompareC(rows, activeCases), null, 2));
    return;
  }
  if (mode === 'replay-d') {
    const rows = readRunD(split, activeCases);
    console.log(summarizeArmD(rows));
    return;
  }

  if (!['baseline', 'live', 'live-c', 'live-d'].includes(mode) || !['dev', 'test'].includes(split)) {
    throw new Error('Modes: baseline|live|live-c|live-d <dev|test> [out.jsonl], replay|replay-c|replay-d|audit <file.jsonl> [--cases=path]');
  }
  const set = activeCases.filter((c) => c.split === split);
  if (mode === 'baseline') {
    console.log({ mode, split, casesSha256, n: set.length, exact: set.filter((c) => score(c, baseline(c.input)).exact).length });
    return;
  }

  const key = process.env.AGNES_API_KEY;
  const model = String(modelFlag || process.env.AGNES_MODEL || '').trim();
  const baseUrl = String(process.env.AGNES_BASE_URL || 'https://apihub.agnes-ai.com/v1').trim();
  const gap = Number(process.env.IXR_GAP_MS || 5000);
  if (!key || !model || !target || !Number.isFinite(gap) || gap < 1000) {
    throw new Error('Provide local AGNES_API_KEY, AGNES_MODEL (or --model=...), output path and valid gap (>=1000ms)');
  }
  const rows = [];
  fs.writeFileSync(target, '', { flag: 'wx' });
  const coachSha256 = sha256File(new URL('../coach.mjs', import.meta.url));
  const cardsSha256 = sha256File(new URL('cards.json', import.meta.url));

  for (const c of set) {
    if (rows.length) await sleep(gap);
    const t = performance.now();
    const aa = baseline(c.input);
    const baselineMs = performance.now() - t;

    if (mode === 'live-d') {
      const effectiveMax = Number.isInteger(maxTokensFlag) && maxTokensFlag > 0 ? maxTokensFlag : 64;
      const b = await queryIntentOnly(c.input, model, key, fetch, sleep, { baseUrl, maxTokens: effectiveMax });
      const validIntent = validateIntentOnly(b.answer);
      const hybrid = validIntent ? composeHybridCard(c.input, b.answer) : null;
      const lastAtt = b.attempts.at(-1) || {};
      const row = {
        arm: 'D',
        promptVersion: INTENT_PROMPT_VERSION,
        parserVersion: PARSER_VERSION_C,
        maxTokens: effectiveMax,
        cueSource: 'deterministic_policy',
        intentSource: 'live_agnes',
        casesSha256,
        coachSha256,
        cardsSha256,
        id: c.id,
        split,
        utc: new Date().toISOString(),
        requestedModel: model,
        returnedModel: lastAtt.model ?? null,
        model,
        input: c.input,
        baseline: aa,
        baselineMs,
        ...b,
        A: score(c, aa),
        D: { validIntent, checked: !!hybrid, exact: !!hybrid && hybrid.intent === c.gold.intent, premature: false },
      };
      fs.appendFileSync(target, JSON.stringify(row) + '\n');
      rows.push(row);
      console.log(c.id, row.D, 'returned=' + row.returnedModel);
      if ([401, 403, 429].includes(lastAtt.status) || lastAtt.cooldownMs > gap) {
        console.error('Stopped batch. Check account and provider cooldown before a new run.', lastAtt.status, lastAtt.cooldownMs);
        process.exitCode = 1;
        return;
      }
      continue;
    }

    const parser = mode === 'live-c' ? PARSER_VERSION_C : PARSER_VERSION_B;
    const effectiveMax = Number.isInteger(maxTokensFlag) && maxTokensFlag > 0 ? maxTokensFlag : 180;
    const b = await query(c.input, model, key, fetch, sleep, { parser, baseUrl, maxTokens: effectiveMax });
    const lastAtt = b.attempts.at(-1) || {};
    const row = {
      arm: mode === 'live-c' ? 'C' : 'B',
      promptVersion: FULL_CARD_PROMPT_VERSION,
      parserVersion: parser,
      maxTokens: effectiveMax,
      casesSha256,
      coachSha256,
      cardsSha256,
      id: c.id,
      split,
      utc: new Date().toISOString(),
      requestedModel: model,
      returnedModel: lastAtt.model ?? null,
      model,
      input: c.input,
      baseline: aa,
      baselineMs,
      ...b,
      A: score(c, aa),
      B: score(c, b.answer),
    };
    fs.appendFileSync(target, JSON.stringify(row) + '\n');
    rows.push(row);
    console.log(c.id, row.B, 'returned=' + row.returnedModel);
    if ([401, 403, 429].includes(lastAtt.status) || lastAtt.cooldownMs > gap) {
      console.error('Stopped batch. Check account and provider cooldown before a new run.', lastAtt.status, lastAtt.cooldownMs);
      process.exitCode = 1;
      return;
    }
  }
  console.log(mode === 'live-d' ? summarizeArmD(rows) : summarize(rows));
}

if (process.argv[1] === fileURLToPath(import.meta.url)) await main();
