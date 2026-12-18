import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
import {frontendModule} from './FrontendTestModule.mjs';
const root=new URL('../../',import.meta.url),read=p=>readFileSync(new URL(p,root),'utf8');
const source=read('src/TandisInvoice.Frontend/src/InvoiceDemo.tsx').replace(/\r\n/g,'\n');
const require=createRequire(new URL('src/TandisInvoice.Frontend/package.json',root));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const start=source.indexOf('  async function savePersisted(');
const end=source.indexOf('\n  useEffect(()=>{\n    if(!openRequest',start);
assert.ok(start>=0&&end>start,'savePersisted extraction boundaries must exist');
const snippet=source.slice(start,end);
const {code}=await transformWithOxc(snippet,'handler.ts');
const invoke=new Function('env','retry','with(env){'+code+';return savePersisted(retry);}');
const transport=await import(await frontendModule('draftPersistence.ts'));
const {initializeDatabaseSession}=await import(await frontendModule('databaseEpoch.ts'));
const actor='DEMO staff',key='22222222-2222-4222-8222-222222222222';
const doc={id:'0',revision:'0',status:'Draft',items:[],customer:{},date:'2026-12-06'};
class Storage{values=new Map();get length(){return this.values.size;}key(i){return [...this.values.keys()][i]??null;}getItem(k){return this.values.get(k)??null;}setItem(k,v){this.values.set(k,String(v));}removeItem(k){this.values.delete(k);}}
function setup(){globalThis.localStorage=new Storage();return context();}
function context(){
 const e={...transport,actor,draftWritesEnabled:true,operationLock:{current:false},persistBusy:false,conflict:false,issueBlocked:false,lifecycleBlocked:false,correcting:false,readOnly:false,loaded:null,start:null,pendingWrite:transport.readPending(actor),currentPreview:{result:{valid:true,document:doc}},items:[],crypto:globalThis.crypto};
 for(const [setter,field] of [['setPendingWrite','pendingWrite'],['setPersistBusy','persistBusy'],['setPersistError','error'],['setPersistMessage','message'],['setConflict','conflict']])e[setter]=v=>{e[field]=v;};
 e.applyEditor=value=>{e.loaded=value;};return e;
}
function server({loseResponse=false,loseRead=false}={}){
 const committed=new Map();let writes=0,posts=0,gets=0;
 globalThis.fetch=async(url,init)=>{
  if(init?.method==='POST'){
   posts++;const k=init.headers['Idempotency-Key'];const body=init.body;
   if(!committed.has(k)){writes++;committed.set(k,{body,result:{...JSON.parse(body),id:'9'}});}else assert.equal(body,committed.get(k).body);
   if(loseResponse&&posts===1)throw Error('response lost');return Response.json(committed.get(k).result);
  }
  gets++;if(loseRead&&gets===1)throw Error('reopen response lost');
  return Response.json({document:[...committed.values()][0].result,input:{dateText:'1405/09/15',items:[]}});
 };
 return {committed,get writes(){return writes;},get posts(){return posts;}};
}
test('ordinary save and existing new-write guards are unchanged',async()=>{
 const e=setup(),s=server();await invoke(e);assert.equal(s.posts,0); // No loaded/new form, no new save.
 e.start={};await invoke(e);assert.equal(s.writes,1);assert.equal(e.pendingWrite,null);assert.equal(transport.readPending(actor),null);assert.equal(e.loaded.document.id,'9');
});
test('offline save retains exact evidence; reopening does not replay; explicit retry works without form',async()=>{
 const e=setup();e.start={};globalThis.fetch=async()=>{throw Error('offline');};await invoke(e);
 const pending=transport.readPending(actor),bytes=localStorage.getItem('tandis.pendingDraft.'+actor);assert.ok(pending);
 const reopened=context(),s=server();assert.equal(s.posts,0);assert.equal(localStorage.getItem('tandis.pendingDraft.'+actor),bytes);
 await invoke(reopened,pending);assert.equal(s.writes,1);assert.equal(s.committed.get(pending.key).body,pending.body);assert.equal(reopened.pendingWrite,null);
});
test('lost committed response followed by browser reopening reuses exact key/body and creates no duplicate',async()=>{
 const e=setup();e.start={};const s=server({loseResponse:true});await invoke(e);const pending=transport.readPending(actor);assert.equal(s.writes,1);
 const reopened=context();assert.equal(s.posts,1);await invoke(reopened,pending);assert.equal(s.posts,2);assert.equal(s.writes,1);assert.equal(reopened.pendingWrite,null);
});
test('successful save with failed reopen retains evidence until explicit same-key retry',async()=>{
 const e=setup();e.start={};const s=server({loseRead:true});await invoke(e);assert.ok(e.pendingWrite);assert.equal(s.writes,1);
 await invoke(context(),transport.readPending(actor));assert.equal(s.writes,1);assert.equal(transport.readPending(actor),null);
});
test('other actors cannot pick up this pending operation',()=>{
 setup();const pending={actor,key,body:JSON.stringify(doc)};transport.keepPending(pending);assert.equal(transport.readPending('other staff'),null);assert.deepEqual(transport.readPending(actor),pending);
});
test('changed database epoch blocks explicit retry and preserves exact pending evidence',async()=>{
 setup();const pending={actor,key,body:JSON.stringify(doc)};transport.keepPending(pending);const bytes=localStorage.getItem('tandis.pendingDraft.'+actor);
 localStorage.setItem('tandis.databaseEpoch','00000000-0000-0000-0000-000000000000');let posts=0;
 globalThis.fetch=await initializeDatabaseSession(async(_url,init)=>{if(init?.method==='POST')posts++;return Response.json({epoch:'11111111-1111-4111-8111-111111111111'});},localStorage,'http://127.0.0.1:5190');
 await invoke(context(),pending);assert.equal(posts,0);assert.equal(localStorage.getItem('tandis.pendingDraft.'+actor),bytes);
});
test('restored pending request exposes its existing recovery panel without unlocking navigation',()=>{
 assert.match(source,/if\(pending\)onPendingRecovery\?\.\(\);/);
 assert.match(read('src/TandisInvoice.Frontend/src/App.tsx'),/onPendingRecovery=\{\(\)=>setPage\('invoice'\)\}/);
 assert.ok(source.includes('navigationBlocked=persistBusy||!!pendingWrite||'));
 assert.ok(source.includes('onClick={() => void savePersisted(pendingWrite)}'));
 assert.ok(source.includes('if (pendingWrite || persistBusy || issueBlocked||lifecycleBlocked||correcting) return;'));
});
