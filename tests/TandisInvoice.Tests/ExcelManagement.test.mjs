import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/ExcelManagement.tsx',import.meta.url);
const require=createRequire(path),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
import {frontendModule} from './FrontendTestModule.mjs';
const ui=await import(await frontendModule('ExcelManagement.tsx'));

test('tax batch selection reads all keyset pages beyond 200 with exact IDs and no partial/invalid selection',async()=>{
 const rows=Array.from({length:201},(_,i)=>({id:String(9007199254741999n-BigInt(i)),revision:'9007199254740993',number:String(1000+i),status:'Issued',buyer:{name:'خریدار'},totals:{final:'1100000'},canTaxExport:i!==5}));
 let calls=0;const selected=await ui.readTaxSelection({search:'خریدار'},async q=>{
  assert.equal(q.get('status'),'Issued');assert.equal(q.get('search'),'خریدار');const index=q.get('beforeId')?rows.findIndex(r=>r.id===q.get('beforeId'))+1:0;
  const page=rows.slice(index,index+100);calls++;const more=index+100<rows.length;return {items:page,hasMore:more,nextCursor:more?page.at(-1).id:null};
 });
 assert.equal(calls,3);assert.equal(selected.length,200);assert.equal(selected[0].id,'9007199254741999');assert.equal(selected.at(-1).id,rows.at(-1).id);assert.equal(selected[0].revision,'9007199254740993');
 await assert.rejects(()=>ui.readTaxSelection({},async()=>({items:rows.slice(0,1),hasMore:true,nextCursor:'bad'})),/نشانگر/);
 await assert.rejects(()=>ui.readTaxSelection({},async()=>({items:[rows[1],rows[0]],hasMore:false,nextCursor:null})),/ترتیب/);
});

test('functional batch reports all WPF columns; money alone grouped and direct summary export needs only selection',()=>{
 const row={id:'9007199254740993',revision:'9007199254740993',number:'1010',status:'Issued',buyer:{name:'خریدار'},persianDate:'1405/08/28',totals:{final:'1100000'},itemCount:'1000',summaryValues:['1405','سوم','1010','خریدار','اعلام نشده','009','شرح','1405/08/28','1000000','100000','1100000','10%']};
 const before=JSON.stringify(row),html=renderToStaticMarkup(React.createElement('table',null,React.createElement('tbody',null,React.createElement(ui.SummaryInvoiceRow,{row,disabled:false,selected:true,onToggle:()=>{}}))));
 assert.equal((html.match(/<td/g)??[]).length,14);for(const text of ['1٬100٬000','1010','1000','10%','009','شرح'])assert.ok(html.includes(text),text);
 assert.equal(ui.excelCell('12345678901234567890',10),'12٬345٬678٬901٬234٬567٬890');
 for(const column of [0,1,2,3,4,5,6,7,11])assert.equal(ui.excelCell('123456',column),'123456');
 assert.equal(ui.canDownloadSummary(1,false,12),true);assert.equal(ui.canDownloadSummary(0,false,12),false);assert.equal(ui.canDownloadSummary(2001,false,12),false);assert.equal(ui.canDownloadSummary(1,true,12),false);
 assert.equal(JSON.stringify(row),before);
});
test('selected invoice IDs/revisions remain exact strings without mutation',()=>{
 const rows=[{id:'9223372036854775807',revision:'9007199254740993'}],before=JSON.stringify(rows);
 assert.deepEqual(ui.excelSelection(rows),rows);assert.equal(JSON.stringify(rows),before);
});
test('buyer snapshot runtime regression renders real API rows in both Excel workflows',()=>{
 const row={id:'9223372036854775807',revision:'2',number:'1010',status:'Cancelled',buyer:{name:'خریدار ذخیره‌شده',county:'legacy'},persianDate:'1405/08/27',totals:{final:'1320000'}};
 assert.throws(()=>renderToStaticMarkup(React.createElement('td',null,row.buyer)),/Objects are not valid as a React child/);
 const before=JSON.stringify(row);assert.equal(ui.excelInvoiceRows({items:[row]})[0],row);
 const html=renderToStaticMarkup(React.createElement('table',null,React.createElement('tbody',null,React.createElement(ui.ExcelInvoiceRow,{row,disabled:false,selected:false,onToggle:()=>{}}))));
 assert.match(html,/خریدار ذخیره‌شده/);assert.match(html,/1٬320٬000/);assert.equal(JSON.stringify(row),before);
 assert.throws(()=>ui.excelInvoiceRows({items:[{...row,buyer:'incorrect string'}]}),/snapshot/);
 assert.throws(()=>ui.excelInvoiceRows({}),/snapshot/);
});
test('one product override propagates without mutating snapshots or unrelated rows',()=>{
 const rows=[{productId:'7',value:'001'},{productId:'7',value:'002'},{productId:null,value:'003'}],before=JSON.stringify(rows);
 const changed=ui.identifierChange(rows,0,'0000000000123');assert.equal(changed[0].value,changed[1].value);assert.equal(changed[2].value,'003');assert.equal(JSON.stringify(rows),before);
});
test('UI exposes real read/export actions and explicitly blocks unsafe persistence/sync',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.default,{active:true,mode:'summary'}));
 assert.match(html,/پیش‌نمایش/);assert.match(html,/محافظت‌شده/);assert.match(html,/پشتیبان معتبر/);
 const tax=renderToStaticMarkup(React.createElement(ui.default,{active:true,mode:'tax'}));assert.match(tax,/شناسه کالاها را پیش از دریافت خروجی بررسی کنید/);assert.match(tax,/فقط فایل؛ بدون ارسال به سامانه/);
});
