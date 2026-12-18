import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/databaseEpoch.ts',import.meta.url),require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const {code}=await transformWithOxc(readFileSync(path,'utf8'),'databaseEpoch.ts');
const {initializeDatabaseSession}=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
const old='00000000-0000-0000-0000-000000000000',next='11111111-1111-4111-8111-111111111111',key='22222222-2222-4222-8222-222222222222';
class Storage{values=new Map();get length(){return this.values.size;}key(i){return [...this.values.keys()][i]??null;}getItem(k){return this.values.get(k)??null;}setItem(k,v){this.values.set(k,String(v));}}
test('initialization precedes editable App mount and pins epoch before every first write',async()=>{
 const s=new Storage(),calls=[];const native=async(url,init)=>{calls.push({url,init});return Response.json({epoch:next});};
 const guarded=await initializeDatabaseSession(native,s,'http://local.test');assert.equal(calls.length,1);assert.equal(calls[0].url,'/api/sandbox/backup/recovery/epoch');
 s.setItem('tandis.databaseEpoch',old);await guarded('/api/sandbox/invoices/issue',{method:'POST',headers:{'Idempotency-Key':key}});
 assert.equal(calls[1].init.headers.get('X-Tandis-Database-Epoch'),next);
 const main=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/main.tsx',import.meta.url),'utf8');assert.ok(main.indexOf('initializeDatabaseSession(window.fetch')<main.indexOf('createRoot(root).render(<App/>'));assert.match(main,/then\(guarded=>/);
});
test('pending bodies are preserved, never rebound to a new database epoch or silently resent',async()=>{
 const s=new Storage();const body=JSON.stringify({actor:'staff',key,body:'original immutable request'});s.setItem('tandis.pendingIssue.staff',body);s.setItem('tandis.databaseEpoch',old);
 let calls=0;const guarded=await initializeDatabaseSession(async()=>{calls++;return Response.json({epoch:next});},s,'http://local.test');
 await assert.rejects(guarded('/api/sandbox/invoices/issue',{method:'POST',headers:{'Idempotency-Key':key}}),/قبل از بازیابی|نامشخص/);assert.equal(calls,1);assert.equal(s.getItem('tandis.pendingIssue.staff'),body);
});
test('initialization failure is fail closed; non-company fetches remain unchanged',async()=>{
 const s=new Storage();await assert.rejects(initializeDatabaseSession(async()=>new Response('',{status:503}),s,'http://local.test'));
 let mutation;const guarded=await initializeDatabaseSession(async(url,init)=>{mutation=init;return Response.json({epoch:old});},s,'http://local.test');
 const init={method:'POST'};await guarded('https://external.test/data',init);assert.equal(mutation,init);
});
