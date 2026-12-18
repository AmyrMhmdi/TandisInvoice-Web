import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('InvoiceTaxStatusControls.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function compile(name,links={}){const out=await transformWithOxc(readFileSync(new URL(name,base),'utf8'),name);return 'data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(links[d]??pathToFileURL(require.resolve(d)).href))).toString('base64');}
const reasonUrl=await compile('invoiceActionExplanation.ts'),explain=await import(reasonUrl);
const tax=await import(await compile('InvoiceTaxStatusControls.tsx',{'./invoiceActionExplanation':reasonUrl}));
test('correction evidence failures have concise Persian explanations without exposing raw technical resources',()=>{
 const raw='A privileged SQL backup, isolated restore/DBCC verification and protected manifest/receipt are required for this exact revision.';
 assert.equal(explain.invoiceActionExplanation(raw),explain.correctionProofExplanation);
 assert.doesNotMatch(explain.invoiceActionExplanation('Access denied C:\\protected\\proof.json'),/Access|protected|proof.json/);
});
test('Persian state and permission restrictions remain distinguishable rather than replaced by a backup assumption',()=>{
 const policy='شمارهٔ فاکتور نامعتبر یا دارای تعارض است؛ اصلاح تا بررسی سابقه مسدود است.';
 assert.equal(explain.invoiceActionExplanation(policy),policy);
 assert.equal(explain.invoiceActionExplanation('ثبت lifecycle در این session غیرفعال است.'),'ثبت عملیات فاکتور در این نشست غیرفعال است.');
 assert.notEqual(explain.invoiceActionExplanation('ثبت lifecycle در این session غیرفعال است.'),explain.correctionProofExplanation);
});
test('manual tax status explains independent authorization, record eligibility and transient editing separately',()=>{
 const render=props=>renderToStaticMarkup(React.createElement(tax.InvoiceTaxStatusAvailability,{writesEnabled:true,canChange:true,reason:'',busy:false,...props}));
 assert.match(render({writesEnabled:false}),/مجوز ثبت دستی وضعیت مؤدیان/);
 assert.match(render({canChange:false,reason:'شمارهٔ فاکتور با سابقهٔ دیگری تعارض دارد.'}),/تعارض دارد/);
 assert.match(render({busy:true}),/عملیات یا ویرایش باز/);
 assert.equal(render({}), '');assert.doesNotMatch(render({writesEnabled:false}),/<button|ارسال شد|تأیید رسمی/);
});
test('shared table alignment excludes print grids and changes no table geometry or fonts',()=>{
 const css=readFileSync(new URL('styles.css',base),'utf8');
 const rule=css.match(/table:not\(\.print-grid\) :is\(th, td\)\s*\{([^}]+)\}/)?.[1];
 assert.ok(rule);assert.match(rule,/text-align:\s*center/);assert.match(rule,/vertical-align:\s*middle/);assert.doesNotMatch(rule,/padding|height|width|font|direction/);
 assert.match(css,/table:not\(\.print-grid\) :is\(th, td\) bdi\[dir="auto"\]\s*\{[^}]*text-align:\s*inherit/);
 assert.match(css,/table:not\(\.print-grid\) :is\(th, td\) \.customer-toolbar\s*\{[^}]*justify-content:\s*center/);
});
