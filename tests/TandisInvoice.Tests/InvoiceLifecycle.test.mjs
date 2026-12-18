import {frontendModule} from './FrontendTestModule.mjs';
// Synthetic offline contract/render checks only. No browser/HTTP/SQL.
import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/InvoiceLifecycleControls.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const ui=await import(await frontendModule('InvoiceLifecycleControls.tsx'));
const loaded={document:{id:'9223372036854775807',revision:'7',status:'Issued',invoiceNumber:'0019',items:[],totals:{final:'1320000'},companySnapshotJson:'{"County":"تاریخی"}'},input:{}};
test('cancel/replacement envelopes retain exact identities and never accept client actor or backup',()=>{
 for(const op of ['Cancel','Replace']){
  const value=ui.lifecycleBody(op,loaded,' علت\0 ',{malicious:'ignored'});
  assert.equal(value.id,'9223372036854775807');assert.equal(value.revision,'7');assert.equal(value.reason,' علت\0 ');
  assert.equal(value.proposal,null);assert.equal(value.confirmed,true);
  assert.deepEqual(Object.keys(value).sort(),['operation','id','revision','reason','confirmed','proposal'].sort());
 }
});
test('same-number correction preserves the detached proposal and hidden legacy snapshot',()=>{
 const proposal={...loaded.document,notes:'اصلاح',bankAccountId:'9',replacesInvoiceId:null};
 const before=JSON.stringify(proposal);const value=ui.lifecycleBody('Correct',loaded,'علت',proposal);
 assert.equal(value.proposal.companySnapshotJson,'{"County":"تاریخی"}');assert.equal(value.proposal.invoiceNumber,'0019');
 assert.equal(JSON.stringify(proposal),before);assert.equal(value.operation,'Correct');
});
test('unverified capabilities render all mutation/history controls disabled without network calls',()=>{
 const original=globalThis.fetch;let calls=0;
 try{
  globalThis.fetch=()=>{calls++;throw Error('No network');};
  const html=renderToStaticMarkup(React.createElement(ui.default,{actor:'SERVER\\staff',loaded,busy:false,correcting:false,proposal:null,newFinalRials:null,
   onBeginCorrection:()=>{},onDiscardCorrection:()=>{},onPending:()=>{},onCommitted:()=>{}}));
  for(const label of ['ابطال فاکتور','اصلاح فاکتور','تاریخچهٔ آرشیوشده'])assert.ok(html.includes(label));
  assert.ok(!html.includes('ساخت پیش‌نویس جایگزین'));assert.equal((html.match(/disabled=""/g)||[]).length,3);assert.equal(calls,0);
 }finally{globalThis.fetch=original;}
});
