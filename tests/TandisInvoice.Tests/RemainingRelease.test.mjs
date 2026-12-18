import test from 'node:test';import assert from 'node:assert/strict';import {createRequire} from 'node:module';import {readFileSync} from 'node:fs';import {frontendModule} from './FrontendTestModule.mjs';
const require=createRequire(new URL('../../src/TandisInvoice.Frontend/src/MultiValueFilter.tsx',import.meta.url)),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const multi=await import(await frontendModule('MultiValueFilter.tsx')),table=await import(await frontendModule('TableValueFilters.tsx')),report=await import(await frontendModule('UnifiedInvoiceReport.tsx'));
test('one checkbox selects/deselects all immediately, distinct values and clear retain exact semantics',()=>{
 const choices=['A','B','A',''];assert.deepEqual(multi.selectAllFilterValues(choices,false),[]);assert.deepEqual(multi.selectAllFilterValues(choices,true),['A','B','']);
 assert.deepEqual(multi.toggleFilterValue(choices,[],'B',true),['B']);
 const html=renderToStaticMarkup(React.createElement(multi.default,{label:'خریدار',choices,selected:null,onChange:()=>{},onApply:()=>{}}));
 assert.equal((html.match(/type="search"/g)||[]).length,1);assert.equal((html.match(/type="checkbox"/g)||[]).length,4);assert.equal((html.match(/<button/g)||[]).length,2);assert.ok(html.includes('انتخاب همه'));assert.ok(html.includes('(خالی)'));
 assert.equal(table.matchesValueSelections({name:'A',unit:'متر'},{name:['A','B'],unit:['متر']}),true);assert.equal(table.matchesValueSelections({name:'A',unit:'عدد'},{name:['A','B'],unit:['متر']}),false);assert.equal(table.matchesValueSelections({name:'A'},{name:[]}),false);assert.equal(table.matchesValueSelections({name:'A'},{}),true);
});
test('categorical/text popovers have one search and no redundant text input; amounts have ranges only',()=>{
 const props={title:'خریدار',choices:['A','B'],anchor:{},busy:false,error:'',onChange:()=>{},onApply:()=>{},onClear:()=>{},onClose:()=>{}};
 const panel=renderToStaticMarkup(React.createElement(report.ReportColumnFilterPopover,{...props,criterion:{column:3,text:'',exact:null,from:'',to:''}}));
 assert.equal((panel.match(/type="search"/g)||[]).length,1);assert.ok(!panel.includes('شامل عبارت'));assert.equal((panel.match(/>اعمال</g)||[]).length,1);assert.equal((panel.match(/>پاک کردن فیلتر</g)||[]).length,1);
 for(const column of [8,9,10]){const html=renderToStaticMarkup(React.createElement(report.ReportColumnFilterPopover,{...props,criterion:{column,text:'',exact:null,from:'100',to:'200'}}));assert.equal((html.match(/type="checkbox"/g)||[]).length,0);assert.equal((html.match(/<input/g)||[]).length,2);assert.ok(html.includes('از مبلغ'));assert.ok(html.includes('تا مبلغ'));}
});
test('new print marker controls the standalone row and shared table filters cover the requested pages',()=>{
 const read=p=>readFileSync(new URL('../../src/TandisInvoice.Frontend/src/'+p,import.meta.url),'utf8');
 assert.ok(read('InvoicePrintPreview.tsx').includes('!sheet.hideSupplementaryFields&&(sheet.contract||sheet.description)'));
 for(const name of ['App.tsx','ProductManagement.tsx','InvoiceList.tsx'])assert.ok(read(name).includes('TableValueFilters'));
 const reports=read('Reports.tsx');
 for(const field of ['filters.buyer','filters.from','filters.to','filters.lifecycle','filters.source'])assert.ok(reports.includes(field));
 assert.ok(reports.includes('setQuery(invoiceReportQuery(next))'));assert.ok(reports.includes('پاک‌کردن فیلترها'));assert.ok(read('ProductManagement.tsx').includes("data?.unitDeleteEnabled===true"));
});
