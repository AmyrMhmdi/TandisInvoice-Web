import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {frontendModule} from './FrontendTestModule.mjs';
const require=createRequire(new URL('../../src/TandisInvoice.Frontend/src/InvoiceReconstruction.tsx',import.meta.url));
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const ui=await import(await frontendModule('InvoiceReconstruction.tsx'));
const source=name=>readFileSync(new URL('../../src/TandisInvoice.Frontend/src/'+name,import.meta.url),'utf8');
const entry=(eligible,unresolved)=>renderToStaticMarkup(React.createElement(ui.ReconstructionEntryView,{eligible,unresolved,busy:false,onOpen:()=>{}}));
test('reconstruction entry is hidden without eligible reservations or unresolved requests',()=>{
 assert.equal(entry(false,false),'');assert.match(entry(true,false),/بازکردن فرم بازسازی/);
 assert.match(source('InvoiceReconstruction.tsx'),/value.enabled===true&&value.state\?.Reconciled===true&&Array.isArray\(value.missing\)&&value.missing.length>0/);
});
test('pending reconstruction remains accessible when reservations have cleared',()=>{
 assert.match(entry(false,true),/ادامه و بررسی درخواست بازسازی قبلی/);
 const component=source('InvoiceReconstruction.tsx');
 assert.ok(component.includes('if(!mode&&!pending)'));assert.ok(component.includes('onClick={()=>void reconstruct(pending)}'));
 assert.ok(component.includes("'Idempotency-Key':p.key"));assert.ok(component.includes('body:p.body'));
 assert.ok(source('App.tsx').includes('ادامهٔ درخواست در پشتیبان'));
});
test('ordinary issuance is unavailable in reconstruction mode and existing guards remain',()=>{
 for(const correcting of [false,true])assert.equal(ui.ordinaryIssuanceVisible(true,correcting),false);
 assert.equal(ui.ordinaryIssuanceVisible(false,false),true);assert.equal(ui.ordinaryIssuanceVisible(false,true),false);
 const editor=source('InvoiceDemo.tsx');
 assert.ok(editor.includes('ordinaryIssuanceVisible(reconstructionMode,correcting)&&<InvoiceIssueControls'));
 assert.ok(editor.includes('const issueBlocked=issuePending||reconstructionPending;'));
 assert.ok(editor.includes('const navigationBlocked=persistBusy||!!pendingWrite||issueBlocked||lifecycleBlocked||correcting||dirty;'));
 assert.ok(source('App.tsx').includes("origin:'backup',reconstruction:true"));
});
