import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/UnifiedInvoiceReport.tsx',import.meta.url),require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
const source=readFileSync(path,'utf8'),out=await transformWithOxc(source,'UnifiedInvoiceReport.tsx');
const printPath=new URL('../../src/TandisInvoice.Frontend/src/InvoicePrintPreview.tsx',import.meta.url);
const printCode=await transformWithOxc(readFileSync(printPath,'utf8'),'InvoicePrintPreview.tsx');
const printUrl='data:text/javascript;base64,'+Buffer.from(printCode.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(name.startsWith('.')?new URL(name+'.ts',printPath).href:pathToFileURL(require.resolve(name)).href))).toString('base64');
const multiCode=await transformWithOxc(readFileSync(new URL('../../src/TandisInvoice.Frontend/src/MultiValueFilter.tsx',import.meta.url),'utf8'),'MultiValueFilter.tsx');
const multiUrl='data:text/javascript;base64,'+Buffer.from(multiCode.code.replace(/from\s*(['\"])([^'\"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(pathToFileURL(require.resolve(name)).href))).toString('base64');
const code=out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,name)=>'from '+JSON.stringify(name==='./InvoicePrintPreview'?printUrl:name==='./MultiValueFilter'?multiUrl:pathToFileURL(require.resolve(name)).href));
const ui=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
const row={key:'Application:9007199254740993',revision:'9007199254740993',source:'Application',invoiceId:'9007199254740993',historyId:null,values:['1405','سوم','1010','خریدار اصلی','اعلام نشده','009','شرح','1405/08/25','1000000','100000','1100000','10%'],cancelled:false,accepted:true,isDuplicate:false,problem:'',hasStoredDetails:false,lifecycle:'Issued',canOpen:true};
const data={readOnly:true,token:'A'.repeat(64),headers:Array.from({length:12},(_,i)=>'ستون '+i),choices:Array.from({length:12},()=>[]),matched:'1',validCount:'1',cancelledCount:'0',problemCount:'0',validTotal:'1100000',page:'0',pageSize:'50',rows:[row]};
test('unified report keeps exact keys/amount strings and refuses numeric IDs or malformed columns',()=>{
 const before=JSON.stringify(data);assert.equal(ui.validReport(data),true);assert.equal(ui.validReport({...data,rows:[{...row,invoiceId:9007199254740993}]}),false);
 assert.equal(ui.validReport({...data,rows:[{...row,values:['missing']}]}),false);assert.equal(ui.validReport({...data,validTotal:1100000}),false);assert.equal(JSON.stringify(data),before);
});
test('column selection affects table only; money grouped, identifiers exact, advanced filters available',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.ReportTable,{data,columns:[2,3,10],selected:[],onSelect:()=>{},onOpen:()=>{},onSort:()=>{},onFilter:()=>{}}));
 assert.equal((html.match(/<td/g)??[]).length,6);assert.match(html,/1٬100٬000/);assert.match(html,/1010/);assert.doesNotMatch(html,/9007199254740993|DEMO|SQL/);assert.match(html,/aria-label="فیلتر ستون 2"/);
 assert.equal(ui.reportCell('9223372036854775807',10),'9٬223٬372٬036٬854٬775٬807');assert.equal(ui.reportCell('001010',2),'001010');assert.equal(ui.reportCell('10.25%',11),'10.25%');
 assert.deepEqual(Array.from({length:12},(_,i)=>ui.columnKind(i)),['exact','exact','number','text','exact','text','text','date','number','number','number','number']);
});
test('normal screen keeps approved concise UI without development labels or write controls',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.default,{active:true,onOpen:()=>{}}));
 assert.match(html,/جستجو/);assert.doesNotMatch(html,/محیط آزمایشی/);assert.doesNotMatch(html,/DEMO|SQL|restore|DBCC|ذخیره|صدور/);assert.match(html,/در حال دریافت گزارش/);
 assert.equal(renderToStaticMarkup(React.createElement(ui.default,{active:false,onOpen:()=>{}})),'');
});
test('print actions expose immutable historical summaries even when original line details are absent',()=>{
 const summary={...row,key:'Historical:2',source:'Historical',invoiceId:null,historyId:'2',canOpen:false,revision:null};
 const html=renderToStaticMarkup(React.createElement(ui.ReportTable,{data:{...data,rows:[summary]},columns:[2,3,10],selected:[],onSelect:()=>{},onOpen:()=>{},onPrint:()=>{},onSort:()=>{},onFilter:()=>{}}));
 assert.match(html,/فقط خلاصه/);assert.match(html,/<button type="button">چاپ \/ PDF<\/button>/);assert.doesNotMatch(html,/ذخیره|صدور/);
});

test('compact report headers and anchored filters preserve every column, mixed records and existing actions',()=>{
 const historical={...row,key:'Historical:2',source:'Historical',invoiceId:null,historyId:'2',revision:null};
 const calls=[],anchor={};
 const props={data:{...data,rows:[row,historical]},columns:ui.allReportColumns(data.headers),selected:[row.key],sortColumn:2,descending:true,filteredColumns:[3],filterColumn:3,onSelect:()=>{},onOpen:()=>{},onSort:c=>calls.push(['sort',c]),onFilter:(c,a)=>calls.push(['filter',c,a])};
 const html=renderToStaticMarkup(React.createElement(ui.ReportTable,props));
 assert.equal((html.match(/<th(?:\s|>)/g)??[]).length,15);assert.equal((html.match(/<td(?:\s|>)/g)??[]).length,30);
 assert.equal((html.match(/aria-haspopup="dialog"/g)??[]).length,12);
 assert.match(html,/aria-sort="descending"/);assert.match(html,/aria-expanded="true"/);assert.match(html,/aria-pressed="true"/);
 assert.match(html,/تاریخی/);assert.match(html,/صادرشده/);assert.match(html,/1٬100٬000/);assert.match(html,/1010/);
 assert.doesNotMatch(html,/>فیلتر<\/button>/);
 function buttons(node){if(!node||typeof node!=='object')return [];return [...(node.type==='button'?[node]:[]),...React.Children.toArray(node.props?.children).flatMap(buttons)];}
 const controls=buttons(ui.ReportTable(props));
 controls.find(b=>b.props['aria-label']==='فیلتر ستون 3').props.onClick({currentTarget:anchor});
 controls.filter(b=>b.props.className==='report-sort-button')[2].props.onClick();
 assert.deepEqual(calls,[['filter',3,anchor],['sort',2]]);
 for(const column of [3,8,7,4]){
  const criterion={column,text:'عبارت',exact:null,from:'',to:''};
  const panel=renderToStaticMarkup(React.createElement(ui.ReportColumnFilterPopover,{criterion,title:data.headers[column],choices:['','اعلام شده','اعلام نشده'],anchor,busy:false,error:'',onChange:()=>{},onApply:()=>{},onClear:()=>{},onClose:()=>{}}));
  assert.match(panel,/popover="auto"/);assert.match(panel,/role="dialog"/);assert.match(panel,/>اعمال<\/button>/);assert.match(panel,/>پاک کردن فیلتر<\/button>/);
  if(column===3){assert.match(panel,/type="search"/);assert.doesNotMatch(panel,/شامل عبارت/);}
  if(column===8)assert.match(panel,/inputMode="decimal"/i);
  if(column===7)assert.match(panel,/1405\/01\/01/);
  if(column===4){assert.match(panel,/ارسال شده/);assert.match(panel,/\(خالی\)/);}
 }
 const css=readFileSync(new URL('../../src/TandisInvoice.Frontend/src/styles.css',import.meta.url),'utf8');
 assert.match(css,/\.unified-report \.report-compact \{[^}]*table-layout: fixed;[^}]*min-width: 980px/);
 assert.match(css,/\.report-filter-popover \{ position: fixed;/);
 assert.doesNotMatch(source,/<fieldset className="report-column-filter"/);
});
