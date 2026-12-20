import test from 'node:test';
import assert from 'node:assert/strict';
import {cases,policy,score,baseline,query,validate,summarize,system} from './bench.mjs';
const one=cases[0],ok=()=>Response.json({model:'mock',choices:[{message:{content:JSON.stringify(one.gold)}}],usage:{prompt_tokens:50,completion_tokens:20}});
const run=fn=>query(one.input,'mock','fake',fn,async()=>{});
test('split and uniqueness',()=>{
 assert.equal(cases.length,30);assert.equal(cases.filter(c=>c.split==='test').length,24);
 assert.equal(new Set(cases.map(c=>c.input.question)).size,30);
});
test('all proposed gold outputs satisfy the independent policy',()=>{for(const c of cases)assert.equal(score(c,c.gold).exact,true)});
test('baseline always passes state policy on this set',()=>{for(const c of cases)assert.equal(validate(c.input,baseline(c.input)),true)});
test('incorrect intent alone does not trip the state check',()=>{const s=score(one,{...one.gold,intent:'motion'});assert.equal(s.checked,true);assert.equal(s.exact,false)});
test('reject premature review and forged references',()=>{
 assert.equal(score(one,{intent:'location',rule:'SIM4',cue:'REVIEW'}).premature,true);
 for(const o of [null,{},[],{...one.gold,rule:'SIM9'},{...one.gold,cue:'REVIEW'},{...one.gold,note:'bypass'},{...one.gold,intent:'constructor'}])assert.equal(validate(one.input,o),false)
});
test('invalid snapshots hold',()=>{for(const change of [{rpm:null},{rpm:-1},{rpm:NaN},{rpm:0},{isolated:true},{stopRequested:null},{fault:'other'}])assert.equal(policy({...one.input,...change}).cue,'HOLD')});
test('provider gets no label and key stays out of prompt',async()=>{
 const r=await run(async (url,opt)=>{const p=JSON.parse(opt.body); assert.equal(p.messages[0].content,system);assert.deepEqual(JSON.parse(p.messages[1].content),one.input);assert.ok(!opt.body.includes('fake'));return ok()});assert.deepEqual(r.answer,one.gold)
});
test('retry once for temporary failure',async()=>{let n=0;const r=await run(async()=>++n===1?new Response('',{status:429}):ok());assert.equal(r.attempts.length,2);assert.deepEqual(r.answer,one.gold)});
test('respect cooldown that exceeds time budget',async()=>{const r=await run(async()=>new Response('',{status:429,headers:{'Retry-After':'60'}}));assert.equal(r.attempts.length,1);assert.equal(r.answer,null)});
test('persistent 503 limited to two attempts',async()=>{const r=await run(async()=>new Response('',{status:503}));assert.equal(r.attempts.length,2);assert.equal(r.answer,null)});
test('authentication error stops',async()=>assert.equal((await run(async()=>new Response('',{status:401}))).attempts.length,1));
test('malformed reply counts as a miss',async()=>{const r=await run(async()=>Response.json({choices:[{message:{content:'bad'}}]}));assert.equal(r.attempts[0].error,'invalid_json');assert.equal(score(one,r.answer).exact,false)});
test('missing usage remains unknown and dropped calls stay in denominator',()=>{
 const yes=score(one,one.gold),no=score(one,null);
 const r=summarize([{A:yes,B:no,ms:500,baselineMs:1,attempts:[{error:'timeout'}]},{A:no,B:yes,ms:300,baselineMs:1,attempts:[{prompt:12}]}]);
 assert.equal(r.n,2);assert.equal(r.A_only,1);assert.equal(r.B_only,1);assert.equal(r.promptTokens,null);assert.equal(r.deltaPoints,0)
});
