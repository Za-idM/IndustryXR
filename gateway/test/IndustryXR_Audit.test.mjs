import { test } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { createRequire } from 'node:module';
const { makeGatewayServer } = createRequire(import.meta.url)(path.resolve('server.js'));

for (const [label, extra] of [
  ['omitted', {}],
  ['explicit', {condition:'static_guide'}],
  ['conflict', {condition:'guide_plus_agnes'}],
]) test('static session must stay local when request condition is ' + label, async () => {
  const dataDir = fs.mkdtempSync(path.join(os.tmpdir(), 'ixr-condition-'));
  let calls = 0;
  const server = makeGatewayServer({ dataDir, agnesApiKey:'mock', agnesModel:'agnes-3.0-flash',
    transcribeEnabled:false, pause:async()=>{}, transport:async () => {
      calls++;
      const reply = {kind:'explain',text:'Virtual power is connected.',factIds:['current.power'],focus:'power_lever'};
      return new Response(JSON.stringify({model:'mock',choices:[{finish_reason:'stop',message:{content:JSON.stringify(reply)}}]}),
        {headers:{'content-type':'application/json'}});
    }});
  try {
    await new Promise(resolve=>server.listen(0, '127.0.0.1', resolve));
    const post = async (uri, obj) => {
      const res = await fetch('http://127.0.0.1:'+server.address().port+uri, {
        method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(obj)});
      return {code:res.status, data:await res.json()};
    };
    const ids = {sessionId:'static-demo', faultInstanceId:'f1'};
    for (const [seq,type,payload] of [
      [1,'SESSION_START',{condition:'static_guide',mode:'assessment'}],
      [2,'FAULT_TRIGGERED',{fault:'FAULT_2_SHEET_JAM',rpm:55,stopRequested:false,isolated:false}],
    ]) {
      const logged = await post('/api/log-event',{v:1,...ids,seq,eventId:'ev-'+seq,elapsedMs:seq*100,
        type,stateRevision:seq-1,payload});
      assert.equal(logged.code,200);
    }
    const reply = await post('/assistant',{schemaVersion:2,...ids,mode:'instructor',...extra,
      requestId:'q1',stateRevision:1,guideVersion:'v1',question:'What does RPM mean?',
      machineState:{fault:'jam',rpm:55,rpmMissing:false,stopRequested:false,isolated:false,zeroSpeedVerified:false}});
    console.log({label,calls,code:reply.code,origin:reply.data.origin});
    assert.equal(calls,0);
    assert.ok((reply.code===200 && reply.data.origin==='static_guide') ||
      (label==='conflict' && [400,409,422].includes(reply.code)));
  } finally {
    server.closeAllConnections();
    await new Promise(resolve=>server.close(resolve));
    fs.rmSync(dataDir,{recursive:true,force:true});
  }
});

import { pathToFileURL } from 'node:url';
const {buildVerifiedFactsAndDiff, validateInstructorOutput, ALLOWED_FOCUS_IDS} =
  await import(pathToFileURL(path.resolve('instructor.mjs')).href);
for (const [rpm,isolated,fact,text] of [
  [0, true, 'power','Virtual power is connected.'],
  [0, true, 'motion','The motor is moving.'],
  [55,false,'rpm','The motor reads 0 RPM.'],
]) test('reject a false present-tense claim at '+rpm+' RPM, isolated='+isolated+' / '+text, () => {
  const d=buildVerifiedFactsAndDiff({
    fault:'jam',faultId:'FAULT_2_SHEET_JAM',rpm,rawRpm:rpm,rpmMissing:false,
    zeroSpeedVerified:rpm===0,isolated,stopRequested:rpm===0,stateRevision:2
  });
  const out=validateInstructorOutput(JSON.stringify({kind:'explain',text,
    factIds:['current.'+fact],focus:fact==='power'?'power_lever':'speed_gauge'}),
    d.validFactIds,new Set(ALLOWED_FOCUS_IDS),d.comparison);
  assert.equal(out.ok,false,'A matching fact ID alone does not make this sentence correct');
});
