import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const file=new URL('../../src/TandisInvoice.Frontend/src/InvoiceLifecycleControls.tsx',import.meta.url),require=createRequire(file);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const out=await transformWithOxc(readFileSync(file,'utf8'),'InvoiceLifecycleControls.tsx');
const ui=await import('data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(d==='./draftPersistence'?'data:text/javascript,export async function readDraft(){throw Error("No network in offline correction checks")};':d.startsWith('.')?new URL(d+'.ts',file).href:pathToFileURL(require.resolve(d)).href))).toString('base64'));
test('correction requires a Persian reason, not empty text, digits or an English-only note',()=>{
 for(const reason of ['', '  ', 'reason 123', '۱۲۳'])assert.equal(ui.validCorrectionReason(reason),false);
 for(const reason of ['تغییر قیمت کالا','اصلاح ردیف ABC 1010'])assert.equal(ui.validCorrectionReason(reason),true);
});
test('correction explicitly warns that sent status and external tax records are not updated',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.CorrectionLocalNotice));assert.match(html,/role="alert"/);assert.match(html,/اصلاح فقط محلی/);assert.match(html,/وضعیت مؤدیان تغییر نمی‌کند/);assert.match(html,/ارسال شده/);assert.match(html,/جداگانه پیگیری/);
});
test('correction keeps exact identity and unmodified proposal; reason is appended authoritatively by the server',()=>{
 const loaded={document:{id:'9007199254740993',revision:'7',status:'Issued',invoiceNumber:'001010'}};
 const proposal={...loaded.document,notes:'یادداشت اصلی',bankAccountId:'9',taxBasisPoints:'1000'},before=JSON.stringify(proposal);
 const body=ui.lifecycleBody('Correct',loaded,'تغییر قیمت',proposal);assert.equal(body.id,loaded.document.id);assert.equal(body.proposal.invoiceNumber,'001010');assert.equal(body.proposal.notes,'یادداشت اصلی');assert.equal(body.reason,'تغییر قیمت');assert.equal(JSON.stringify(proposal),before);assert.equal(body.proposal.bankAccountId,'9');assert.equal(body.proposal.taxBasisPoints,'1000');
});
