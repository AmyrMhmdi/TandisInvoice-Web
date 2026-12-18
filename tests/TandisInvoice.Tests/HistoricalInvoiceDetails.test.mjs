import {frontendModule} from './FrontendTestModule.mjs';
import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('UnifiedInvoiceReport.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function compile(source,name,overrides={}){
 const out=await transformWithOxc(source,name),links=new Map();
 for(const match of out.code.matchAll(/from\s*(['"])([^'"]+)\1/g)){
  const dep=match[2];if(links.has(dep))continue;
  if(overrides[dep])links.set(dep,overrides[dep]);
  else if(dep.startsWith('.')){let found;for(const extension of ['.tsx','.ts']){try{readFileSync(new URL(dep+extension,base));found=dep+extension;break;}catch(e){if(e.code!=='ENOENT')throw e;}}if(!found)throw Error('Missing test dependency '+dep);links.set(dep,await frontendModule(found.replace(/^\.\//,'')));}
  else links.set(dep,pathToFileURL(require.resolve(dep)).href);
 }
 return 'data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,dep)=>'from '+JSON.stringify(links.get(dep)))).toString('base64');
}
// Reuse the real saved-sheet validator, without invoking print/export/browser code.
const print=readFileSync(new URL('InvoicePrintPreview.tsx',base),'utf8');
const validator=print.slice(print.indexOf('export function isPrintSheet('),print.indexOf('\nconst columns='));assert.ok(validator.startsWith('export function'));
const printUrl=await compile(validator+'\nexport function InvoicePrintPreview(){throw Error("Print is outside this check");}','validator.ts');
const unifiedUrl=await compile(readFileSync(new URL('UnifiedInvoiceReport.tsx',base),'utf8'),'UnifiedInvoiceReport.tsx',{'./InvoicePrintPreview':printUrl}),ui=await import(unifiedUrl);
const reports=await import(await compile(readFileSync(new URL('Reports.tsx',base),'utf8'),'Reports.tsx',{'./UnifiedInvoiceReport':unifiedUrl}));
const id='9007199254740993';
const summary={id:'historical:'+id,revision:'0',status:'Historical',number:'001010',date:'1405/08/25',seller:{CompanyName:'',HistoricalIdentifier:'',County:''},buyer:{'نام خریدار':'خریدار تاریخی'},rows:[],totals:['','','1000000','100000','1100000'],notes:'',contract:'009',description:'شرح',token:'A'.repeat(64),documentKind:'HistoricalSummary',caution:'فقط خلاصه موجود است.'};
const view=sheet=>renderToStaticMarkup(React.createElement(ui.HistoricalInvoiceView,{sheet}));
test('historical read uses one authenticated GET and preserves the exact saved identity/token',async()=>{
 const original=globalThis.fetch;let calls=0;const controller=new AbortController();globalThis.fetch=async(url,o)=>{calls++;assert.equal(url,'/api/sandbox/excel/history/'+id+'/print-preview');assert.equal(o.method,'GET');assert.equal(o.credentials,'same-origin');assert.equal(o.cache,'no-store');assert.equal(o.signal,controller.signal);assert.equal(o.body,undefined);return {ok:true,json:async()=>summary};};
 try{assert.deepEqual(await ui.readHistoricalInvoice(id,controller.signal),summary);assert.equal(calls,1);}finally{globalThis.fetch=original;}
});
test('invalid historical identities fail before access; invalid/mismatched evidence never becomes a fabricated summary',async()=>{
 const original=globalThis.fetch;let calls=0;globalThis.fetch=async()=>{calls++;return {ok:true,json:async()=>({...summary,id:'historical:2'})};};
 try{for(const invalid of ['0','-1','../1','9223372036854775808'])await assert.rejects(ui.readHistoricalInvoice(invalid));assert.equal(calls,0);await assert.rejects(ui.readHistoricalInvoice(id));assert.equal(calls,1);
  globalThis.fetch=async()=>({ok:true,json:async()=>({...summary,token:undefined})});await assert.rejects(ui.readHistoricalInvoice(id));
 }finally{globalThis.fetch=original;}
});
test('missing or unauthorized historical records do not trigger retry or synthetic data',async()=>{
 const original=globalThis.fetch;let calls=0;globalThis.fetch=async()=>{calls++;return {ok:false,json:async()=>({error:'دسترسی مجاز نیست'})};};
 try{await assert.rejects(ui.readHistoricalInvoice(id),/دسترسی مجاز نیست/);assert.equal(calls,1);}finally{globalThis.fetch=original;}
});
test('summary-only and cancelled history display preserved summary amounts without invented items or validity',()=>{
 const before=JSON.stringify(summary),html=view({...summary,status:'Cancelled'});assert.match(html,/فاقد اعتبار فروش/);assert.match(html,/فقط خلاصه موجود است/);assert.match(html,/1100000/);assert.doesNotMatch(html,/<tbody|ذخیره|صدور فاکتور/);assert.equal(JSON.stringify(summary),before);
});
test('historical detail keeps County, unsplit legacy identifiers, precision, banking and original snapshots',()=>{
 const detail={...summary,documentKind:'HistoricalDetail',seller:{CompanyName:'فروشنده قدیمی',County:'شهرستان قدیمی',HistoricalIdentifier:'0012345'},buyer:{'نام خریدار':'خریدار قدیمی','شهرستان (تاریخی)':'شهرستان خریدار'},bankText:'IR001234567890123456789012',notes:'یادداشت اصلی',rows:[['1','0007','<کالای قدیمی>','1.000001','عدد','9,007,199,254,740,993','1000001','1','1000000','100000','1100000']]};
 const before=JSON.stringify(detail),html=view(detail);assert.match(html,/شهرستان قدیمی/);assert.match(html,/0012345/);assert.match(html,/1\.000001/);assert.match(html,/9,007,199,254,740,993/);assert.match(html,/&lt;کالای قدیمی&gt;/);assert.match(html,/IR001234567890123456789012/);assert.equal(JSON.stringify(detail),before);assert.doesNotMatch(html,/<input|<textarea|type="submit"/);
});
test('both report entry points can open a stored summary even without detailed cells',()=>{
 const row={key:'Historical:'+id,historyId:id,invoiceId:null,source:'Historical',canOpen:false,hasStoredDetails:false,values:Array(12).fill(''),cancelled:false,accepted:true};const before=JSON.stringify(row);
 assert.equal(ui.canViewReportRow(row),true);assert.equal(ui.canViewReportRow({...row,historyId:null}),false);assert.equal(JSON.stringify(row),before);
 const data={rows:[row],matched:'1',validCount:'1',cancelledCount:'0',problemCount:'0',validTotal:'1100000',page:'0',pageSize:'25'};
 const html=renderToStaticMarkup(React.createElement(reports.InvoiceReportResults,{result:{loading:false,data},onOpen:()=>{},onPage:()=>{},onHistory:()=>{}}));assert.match(html,/مشاهده سابقه تاریخی/);
});
