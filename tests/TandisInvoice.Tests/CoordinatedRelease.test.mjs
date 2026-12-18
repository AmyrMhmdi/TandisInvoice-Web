import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const root=new URL('../../',import.meta.url),path=new URL('src/TandisInvoice.Frontend/src/MultiValueFilter.tsx',root),require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
async function compile(source,name){const {code}=await transformWithOxc(source,name);const linked=code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,n)=>'from '+JSON.stringify(pathToFileURL(require.resolve(n)).href));return import('data:text/javascript;base64,'+Buffer.from(linked).toString('base64'));}
const filter=await compile(readFileSync(path,'utf8'),'MultiValueFilter.tsx');
test('distinct checkbox choices preserve empty values and OR selection without changing source data',()=>{
 const choices=['الف','ب','الف',''];const before=JSON.stringify(choices);
 assert.deepEqual(filter.distinctFilterValues(choices),['الف','ب','']);
 assert.deepEqual(filter.toggleFilterValue(choices,null,'الف',false),['ب','']);
 assert.deepEqual(filter.toggleFilterValue(choices,['الف'],'ب',true),['الف','ب']);
 const html=renderToStaticMarkup(React.createElement(filter.default,{label:'خریدار',choices,selected:null,onChange:()=>{}}));
 assert.equal((html.match(/type="checkbox"/g)||[]).length,4);assert.ok(html.includes('(خالی)'));assert.ok(html.includes('انتخاب همه'));assert.ok(html.includes('پاک کردن فیلتر'));assert.equal(JSON.stringify(choices),before);
});
const print=readFileSync(new URL('src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',root),'utf8');
const snippet=print.slice(print.indexOf('export function fitPrintedText('),print.indexOf('export function InvoicePrintPreview('));
const fit=await compile(snippet,'printFit.ts');
test('money fitting shrinks to available width, never wraps and fails closed below readable minimum',()=>{
 const oldDocument=globalThis.document,oldStyle=globalThis.getComputedStyle;
 let node;
 try{
  globalThis.document={createRange:()=>({selectNodeContents(){},getBoundingClientRect(){return {width:parseFloat(node.style.fontSize)*25};},detach(){}})};
  globalThis.getComputedStyle=()=>({paddingLeft:'0',paddingRight:'0'});
  node={dataset:{fitPrint:'money',minFont:'11'},style:{},clientWidth:300,textContent:'123,456,789'};
  fit.fitPrintedText({querySelectorAll:()=>[node]},true);
  assert.equal(node.style.whiteSpace,'nowrap');assert.equal(parseFloat(node.style.fontSize),12);
  node={...node,style:{},clientWidth:100};
  assert.throws(()=>fit.fitPrintedText({querySelectorAll:()=>[node]},true),/حداقل اندازه/);assert.equal(node.style.whiteSpace,'nowrap');
 }finally{globalThis.document=oldDocument;globalThis.getComputedStyle=oldStyle;}
});
test('preview keeps only close/print controls and privacy projection and date validation remain connected',()=>{
 const start=print.indexOf('<div className="print-actions">');const toolbar=print.slice(start,print.indexOf('{notice&&',start));
 assert.equal((toolbar.match(/<button/g)||[]).length,2);assert.ok(toolbar.includes('چاپ و ذخیره'));assert.ok(!toolbar.includes('تنظیمات چاپ'));assert.ok(print.includes('window.print()'));
 const invoice=readFileSync(new URL('src/TandisInvoice.Frontend/src/InvoiceDemo.tsx',root),'utf8');
 assert.ok(invoice.includes('currentDateCheck.periodCaption'));assert.ok(invoice.includes('value.reportingPeriod'));assert.ok(invoice.includes('شرح صورتحساب (اختیاری)'));assert.ok(invoice.includes('توضیحات (اختیاری)'));
 const projection=readFileSync(new URL('src/TandisInvoice.Api/InvoicePrintProjection.cs',root),'utf8');assert.ok(projection.includes('CustomerNotes(d,history),d.ContractNumber,d.Description'));
 const api=readFileSync(new URL('src/TandisInvoice.Api/UnifiedInvoiceReportApi.cs',root),'utf8');assert.ok(api.includes('snapshot.Entries.Select(e=>ReportColumnPredicate.ExactValue'));assert.ok(!api.includes('page.Select(e=>ReportColumnPredicate.ExactValue'));
});
