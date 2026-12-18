import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('InvoiceLifecycleControls.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function load(name){const p=new URL(name,base),out=await transformWithOxc(readFileSync(p,'utf8'),name);return import('data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(d==='./draftPersistence'?'data:text/javascript,export async function readDraft(){throw Error("No network in offline rendering")};':d.startsWith('.')?new URL(d+'.ts',p).href:pathToFileURL(require.resolve(d)).href))).toString('base64'));}
const tax=await load('InvoiceTaxStatusControls.tsx'),lifecycle=await load('InvoiceLifecycleControls.tsx');
const actor='HOST\\staff',state={id:'9007199254740993',invoiceRevision:'7',invoiceStatus:'Issued',revision:'9223372036854775807',status:'ثبت نشده',original:'',everReported:false,canChange:true,reason:''};
const view={scope:'local-sql-sandbox',actor,writesEnabled:false,state};
test('only state-applicable lifecycle actions are exposed; draft and historical records cannot masquerade as issued',()=>{
 assert.deepEqual(lifecycle.lifecycleOperations('Issued'),['Correct','Cancel']);assert.deepEqual(lifecycle.lifecycleOperations('Cancelled'),['Replace']);
 assert.deepEqual(lifecycle.lifecycleOperations('Draft'),[]);assert.deepEqual(lifecycle.lifecycleOperations('Historical'),[]);
});
test('manual status envelope retains raw empty original, exact Int64 and no client actor or proof',()=>{
 const body=tax.invoiceTaxStatusBody(state,'اعلام شده');assert.deepEqual(body,{revision:state.revision,change:{kind:'Application',id:state.id,original:'',status:'اعلام شده',confirmed:true}});
 assert.throws(()=>tax.invoiceTaxStatusBody(state,'باطل شده'));assert.equal(state.original,'');
});
test('fresh status reads require matching actor, ID and revision and never substitute numeric IDs',async()=>{
 const original=globalThis.fetch;let calls=0;globalThis.fetch=async(url,options)=>{calls++;assert.match(url,/9007199254740993\/tax-status\?revision=7$/);assert.equal(options.credentials,'same-origin');assert.equal(options.cache,'no-store');assert.equal(options.method,undefined);return {ok:true,json:async()=>view};};
 try{assert.deepEqual(await tax.readInvoiceTaxStatus(actor,state.id,'7'),view);assert.equal(calls,1);}finally{globalThis.fetch=original;}
 assert.equal(tax.validInvoiceTaxStatus({...view,actor:'other'},actor,state.id,'7'),false);assert.equal(tax.validInvoiceTaxStatus({...view,state:{...state,invoiceRevision:'8'}},actor,state.id,'7'),false);assert.equal(tax.validInvoiceTaxStatus({...view,state:{...state,id:1}},actor,state.id,'7'),false);
});
test('pending status request remains actor- and invoice-revision-bound with exact key and payload',()=>{
 const p={actor,invoiceRevision:'7',key:'3207183c-8ef4-4708-bcdd-1550a34c0051',body:JSON.stringify(tax.invoiceTaxStatusBody(state,'اعلام نشده'))};
 assert.deepEqual(tax.parsePendingTaxStatus(JSON.stringify(p),actor),p);assert.throws(()=>tax.parsePendingTaxStatus(JSON.stringify(p),'other'));
 assert.throws(()=>tax.parsePendingTaxStatus(JSON.stringify({...p,invoiceRevision:7}),actor));
 assert.throws(()=>tax.parsePendingTaxStatus(JSON.stringify({...p,body:JSON.stringify({revision:'1',change:{kind:'Historical',id:'3',original:'',status:'اعلام شده',confirmed:true}})}),actor));
});
test('local status and permanent reported history never claim external submission',()=>{
 const html=renderToStaticMarkup(React.createElement(tax.InvoiceTaxStatusSummary,{state:{...state,status:'اعلام نشده',everReported:true}}));
 assert.match(html,/اعلام نشده/);assert.match(html,/سابقهٔ ثبت وضعیت محفوظ/);assert.match(html,/به معنی ارسال یا تأیید سامانهٔ مؤدیان نیست/);
});
test('lifecycle recovery stays visible before reopening and retries only by explicit click',()=>{
 const pending={actor,key:'3207183c-8ef4-4708-bcdd-1550a34c0051',body:JSON.stringify({operation:'Cancel',id:state.id,revision:'7',reason:'علت',confirmed:true,proposal:null})};
 const before=JSON.stringify(pending);let calls=0;
 const element=lifecycle.InvoiceLifecycleRecovery({pending,broken:false,disabled:false,onRetry:()=>calls++});
 const html=renderToStaticMarkup(element);assert.match(html,/بازیابی همان درخواست/);assert.doesNotMatch(html,/disabled=/);assert.equal(calls,0);
 element.props.children[1].props.onClick();assert.equal(calls,1);assert.equal(JSON.stringify(pending),before);
});

test('lifecycle recovery cannot send a broken or busy retained request',()=>{
 const pending={actor,key:'3207183c-8ef4-4708-bcdd-1550a34c0051',body:'{}'};
 const broken=renderToStaticMarkup(React.createElement(lifecycle.InvoiceLifecycleRecovery,{pending,broken:true,disabled:true,onRetry:()=>assert.fail('No automatic request')}));
 assert.match(broken,/قابل خواندن نیست/);assert.doesNotMatch(broken,/<button/);
 const busy=renderToStaticMarkup(React.createElement(lifecycle.InvoiceLifecycleRecovery,{pending,broken:false,disabled:true,onRetry:()=>assert.fail('No automatic request')}));assert.match(busy,/disabled=""/);
 assert.equal(lifecycle.InvoiceLifecycleRecovery({pending:null,broken:false,disabled:false,onRetry:()=>{}}),null);
});

test('the initial invoice status panel is fail-closed and provides no fake actionable status',()=>{
 const html=renderToStaticMarkup(React.createElement(tax.default,{actor,loaded:{document:{id:state.id,revision:'7',status:'Issued'}},busy:false,onPending:()=>{},onChanged:()=>{}}));
 assert.match(html,/در حال خواندن وضعیت/);assert.doesNotMatch(html,/>اعلام شده<|>اعلام نشده<|DEMO/);
});
