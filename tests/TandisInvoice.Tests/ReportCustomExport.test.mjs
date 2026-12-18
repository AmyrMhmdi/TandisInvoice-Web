import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('UnifiedInvoiceReport.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),React=require('react'),{renderToStaticMarkup}=require('react-dom/server');
async function load(name,overrides={}){const path=new URL(name,base),out=await transformWithOxc(readFileSync(path,'utf8'),name);return 'data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,dep)=>'from '+JSON.stringify(overrides[dep]??(dep.startsWith('.')?new URL(dep+'.ts',path).href:pathToFileURL(require.resolve(dep)).href)))).toString('base64');}
const ui=await import(await load('UnifiedInvoiceReport.tsx',{'./MultiValueFilter':await load('MultiValueFilter.tsx'),'./InvoicePrintPreview':await load('InvoicePrintPreview.tsx')}));
const headers=Array.from({length:12},(_,i)=>'ستون '+i);
const props={headers,columns:ui.allReportColumns(headers),selectedCount:2,busy:false,error:'',onChange:()=>{},onExport:()=>{},onClose:()=>{},onDisplay:()=>{}};
function elements(node,type){if(!node||typeof node!=='object')return [];return [...(node.type===type?[node]:[]),...React.Children.toArray(node.props?.children).flatMap(child=>elements(child,type))];}

test('custom export starts with every available column selected, independent of old table preferences',()=>{
 const html=renderToStaticMarkup(React.createElement(ui.ReportExportOptions,props));
 assert.equal((html.match(/checked=""/g)??[]).length,12);assert.match(html,/خروجی سفارشی/);assert.match(html,/2 فاکتور/);
 assert.deepEqual(ui.allReportColumns(headers),Array.from({length:12},(_,i)=>i));
});
test('unchecking export columns preserves original order, selection keys and the full query',()=>{
 let columns;const tree=ui.ReportExportOptions({...props,onChange:v=>{columns=v;}});
 elements(tree,'input')[3].props.onChange();assert.deepEqual(columns,[0,1,2,4,5,6,7,8,9,10,11]);
 const keys=['Application:9007199254740993','Historical:9223372036854775807'];
 const query={search:'خریدار',page:3,pageSize:25,sortColumn:2,descending:true,filters:[]};
 const body=ui.reportExportBody(query,'A'.repeat(64),columns,keys,false);
 assert.deepEqual(body.keys,keys);assert.deepEqual(body.columns,columns);assert.deepEqual(body.query,query);
 assert.equal(ui.reportExportBody(query,body.token,columns,keys,true).keys,null);
 assert.equal(props.columns.length,12);assert.equal(keys.length,2);
});
test('empty columns, no selected invoices and busy state prevent export; cancel is a non-submit action',()=>{
 for(const changes of [{columns:[]},{selectedCount:0},{busy:true}]){
  let exports=0;const tree=ui.ReportExportOptions({...props,...changes,onExport:()=>exports++});tree.props.onSubmit({preventDefault(){}});assert.equal(exports,0);
  const submit=elements(tree,'button').find(x=>x.props.type==='submit');assert.equal(submit.props.disabled,true);
 }
 let closed=0,exported=0;const tree=ui.ReportExportOptions({...props,onClose:()=>closed++,onExport:()=>exported++});
 const cancel=elements(tree,'button').find(x=>x.props.children==='انصراف');assert.equal(cancel.props.type,'button');cancel.props.onClick();assert.equal(closed,1);assert.equal(exported,0);
 tree.props.onSubmit({preventDefault(){}});assert.equal(exported,1);
});
test('long buyer/description text, all filters, selection and print actions remain in the report',()=>{
 const long='شرح بلند بدون حذف اطلاعات '.repeat(80),values=headers.map((_,i)=>i===3||i===6?long:String(i));
 const row={key:'Application:9007199254740993',invoiceId:'9007199254740993',historyId:null,source:'Application',cancelled:false,accepted:true,canOpen:true,values,problem:''};
 const html=renderToStaticMarkup(React.createElement(ui.ReportTable,{data:{headers,rows:[row]},columns:ui.allReportColumns(headers),selected:[row.key],onSelect:()=>{},onOpen:()=>{},onSort:()=>{},onFilter:()=>{},onPrint:()=>{}}));
 assert.equal((html.match(/aria-label="فیلتر /g)??[]).length,12);assert.ok(html.includes(long));assert.match(html,/checked=""/);assert.match(html,/چاپ \/ PDF/);
});
