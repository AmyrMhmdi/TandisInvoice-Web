import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('Reports.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function load(name,links={}){const out=await transformWithOxc(readFileSync(new URL(name,base),'utf8'),name);return 'data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(links[d]??pathToFileURL(require.resolve(d)).href))).toString('base64');}
const multi=await load('MultiValueFilter.tsx');
const unified=await load('UnifiedInvoiceReport.tsx',{'./MultiValueFilter':multi,'./InvoicePrintPreview':'data:text/javascript,export function InvoicePrintPreview(){throw Error("No print in report checks")};export function isPrintSheet(){throw Error("No historical request in report checks")};'});
const ui=await import(await load('Reports.tsx',{'./MultiValueFilter':multi,'./UnifiedInvoiceReport':unified}));
const row={key:'Application:9007199254740993',revision:'7',source:'Application',invoiceId:'9007199254740993',historyId:null,values:['1405','سوم','1010','خریدار','ثبت نشده','','','1405/08/25','1000000','100000','1100000','10%'],cancelled:false,accepted:true,isDuplicate:false,problem:'',hasStoredDetails:false,lifecycle:'Issued',canOpen:true};
const data={readOnly:true,token:'A'.repeat(64),headers:Array(12).fill('ستون'),choices:Array.from({length:12},()=>[]),matched:'51',validCount:'49',cancelledCount:'2',problemCount:'0',validTotal:'9007199254740993',page:'1',pageSize:'25',rows:[row]};
test('report query sends raw buyer/date and independent lifecycle/source filters to existing engine',()=>{
 const q=ui.invoiceReportQuery({buyer:'علي',from:'۱۴۰۵/۰۱/۰۱',to:'1405/12/29',lifecycle:'Issued',source:'Application'},2);
 assert.equal(q.lifecycle,'Issued');assert.equal(q.source,'Application');assert.equal(q.page,2);assert.equal(q.filters[0].text,'علي');assert.equal(q.filters[1].from,'۱۴۰۵/۰۱/۰۱');assert.equal(q.sortColumn,7);
});
test('report transport uses authenticated read-only query and retains Int64/whole-result totals',async()=>{
 const original=globalThis.fetch;let calls=0;globalThis.fetch=async(url,o)=>{calls++;assert.equal(url,'/api/sandbox/reports/summary/query');assert.equal(o.credentials,'same-origin');assert.equal(o.cache,'no-store');assert.equal(JSON.parse(o.body).lifecycle,'');return {ok:true,json:async()=>data};};
 try{const value=await ui.readInvoiceReport(ui.invoiceReportQuery({buyer:'',from:'',to:'',lifecycle:'',source:''}));assert.equal(value.rows[0].invoiceId,row.invoiceId);assert.equal(value.validTotal,data.validTotal);assert.equal(calls,1);}finally{globalThis.fetch=original;}
});
test('report loading/error states never expose retained totals and empty results are explicit',()=>{
 const render=result=>renderToStaticMarkup(React.createElement(ui.InvoiceReportResults,{result,onOpen:()=>{},onPage:()=>{}}));
 assert.match(render({loading:true,data}),/در حال دریافت/);assert.doesNotMatch(render({loading:true,data}),/9٬007/);
 assert.match(render({loading:false,error:'دسترسی فراهم نیست'}),/role="alert"/);
 assert.match(render({loading:false,data:{...data,rows:[],matched:'0',validTotal:'0'}}),/فاکتوری مطابق/);
});
test('report displays server totals, lifecycle and snapshot fields with exact IDs and no export actions',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.InvoiceReportResults,{result:{loading:false,data:{...data,rows:[row,{...row,key:'Historical:3',source:'Historical',invoiceId:null,historyId:'3',cancelled:true}] }},onOpen:()=>{},onPage:()=>{}}));
 assert.match(html,/9٬007٬199٬254٬740٬993/);assert.match(html,/باطل‌شده/);assert.match(html,/خریدار/);assert.match(html,/مشاهده فاکتور/);assert.match(html,/جزئیات در فاکتور کل/);assert.doesNotMatch(html,/Excel|DEMO|خروجی سفارشی/);
});
