import {frontendModule} from './FrontendTestModule.mjs';
import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('InvoiceTaxStatusControls.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function load(name){return import(await frontendModule(name));}
const tax=await load('InvoiceTaxStatusControls.tsx'),list=await load('InvoiceList.tsx');
const actor='HOST\\staff',state={id:'9007199254740993',invoiceRevision:'7',invoiceStatus:'Issued',revision:'9',status:'ثبت نشده',original:'',everReported:false,canChange:true,reason:'',localStatus:'ارسال نشده'};
test('new local labels retain the canonical persisted status and exact original/revision payload',()=>{
 assert.deepEqual(tax.localTaxStatusLabels,{'اعلام شده':'ارسال شده','اعلام نشده':'ارسال نشده'});
 const before=JSON.stringify(state),body=tax.invoiceTaxStatusBody(state,'اعلام شده');assert.equal(body.change.status,'اعلام شده');assert.equal(body.change.original,'');assert.equal(body.change.id,state.id);assert.equal(body.revision,'9');assert.equal(JSON.stringify(state),before);
});
test('issued default is clearly local and never claims actual tax submission',()=>{
 const html=renderToStaticMarkup(React.createElement(tax.InvoiceTaxStatusSummary,{state}));assert.match(html,/ارسال نشده/);assert.match(html,/به معنی ارسال یا تأیید سامانهٔ مؤدیان نیست/);assert.doesNotMatch(html,/>ثبت نشده</);
});
test('unknown legacy status and permanent reported history are preserved without false binary conversion',()=>{
 const html=renderToStaticMarkup(React.createElement(tax.InvoiceTaxStatusSummary,{state:{...state,status:'وضعیت قبلی',original:'وضعیت قبلی',localStatus:null,everReported:true}}));
 assert.match(html,/وضعیت قبلی/);assert.match(html,/بدون تبدیل خودکار/);assert.match(html,/سابقهٔ ثبت وضعیت محفوظ/);assert.doesNotMatch(html,/>ارسال نشده<|>ارسال شده</);
});
test('pending canonical requests remain recoverable after the user-facing label change',()=>{
 const p={actor,invoiceRevision:'7',key:'3207183c-8ef4-4708-bcdd-1550a34c0051',body:JSON.stringify(tax.invoiceTaxStatusBody(state,'اعلام نشده'))};assert.deepEqual(tax.parsePendingTaxStatus(JSON.stringify(p),actor),p);
 const v={scope:'local-sql-sandbox',actor,writesEnabled:false,state};assert.equal(tax.validInvoiceTaxStatus(v,actor,state.id,'7'),true);assert.equal(tax.validInvoiceTaxStatus({...v,state:{...state,localStatus:'تأیید رسمی'}},actor,state.id,'7'),false);
});
test('invoice list distinguishes unavailable reads, known local state, cancelled records and unknown originals',()=>{
 assert.equal(list.invoiceListTaxStatus({status:'Issued',taxStatusAvailable:true,localTaxStatus:'ارسال شده',taxStatusOriginal:'اعلام شده'}),'ارسال شده');
 assert.equal(list.invoiceListTaxStatus({status:'Issued',taxStatusAvailable:false}),'در دسترس نیست');
 assert.equal(list.invoiceListTaxStatus({status:'Issued',taxStatusAvailable:true,localTaxStatus:null,taxStatusOriginal:'قدیمی'}),'وضعیت قدیمی: قدیمی');
 assert.equal(list.invoiceListTaxStatus({status:'Cancelled',localTaxStatus:'ارسال شده'}),'—');
});
