import {frontendModule} from './FrontendTestModule.mjs';
import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
import {bindInvoicePrintShortcut} from '../../src/TandisInvoice.Frontend/src/invoicePrintShortcut.ts';
const base=new URL('../../src/TandisInvoice.Frontend/src/',import.meta.url),require=createRequire(new URL('InvoiceNumbering.tsx',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
async function load(name,overrides={}){
 const file=new URL(name,base),out=await transformWithOxc(readFileSync(file,'utf8'),name),links=new Map();
 for(const match of out.code.matchAll(/from\s*(['"])([^'"]+)\1/g)){
  const dep=match[2];if(links.has(dep))continue;
  if(overrides[dep])links.set(dep,overrides[dep]);
  else if(dep.startsWith('.')){let found;for(const extension of ['.tsx','.ts']){try{readFileSync(new URL(dep+extension,file));found=dep+extension;break;}catch(e){if(e.code!=='ENOENT')throw e;}}if(!found)throw Error('Missing test dependency '+dep);links.set(dep,await frontendModule(found.replace(/^\.\//,'')));}
  else links.set(dep,pathToFileURL(require.resolve(dep)).href);
 }
 return 'data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,dep)=>'from '+JSON.stringify(links.get(dep)))).toString('base64');
}
const printer=await load('InvoicePrintPreview.tsx');
const report=await import(await load('UnifiedInvoiceReport.tsx',{'./InvoicePrintPreview':printer}));
const numbering=await import(await load('InvoiceNumbering.tsx'));
function key(target,options={}){const e=new Event('keydown',{cancelable:true});Object.assign(e,{key:'p',code:'KeyP',ctrlKey:true,metaKey:false,altKey:false,...options});target.dispatchEvent(e);return e;}

test('Ctrl+P opens the invoice workflow once; mounted preview owns the shortcut regardless of focus',()=>{
 const target=new EventTarget();let preview=false,opened=0,printed=0;
 const removeEditor=bindInvoicePrintShortcut(target,()=>{opened++;preview=true;},()=>!preview);
 assert.equal(key(target).defaultPrevented,true);assert.equal(opened,1);
 const removePreview=bindInvoicePrintShortcut(target,()=>printed++);
 assert.equal(key(target).defaultPrevented,true);assert.equal(opened,1);assert.equal(printed,1);
 assert.equal(key(target,{key:'ح'}).defaultPrevented,true);assert.equal(printed,2);
 removeEditor();removePreview();assert.equal(key(target).defaultPrevented,false);
});
test('ordinary typing, Alt shortcuts and already handled events never invoke print',()=>{
 const target=new EventTarget();let count=0;const dispose=bindInvoicePrintShortcut(target,()=>count++);
 assert.equal(key(target,{ctrlKey:false}).defaultPrevented,false);assert.equal(key(target,{altKey:true}).defaultPrevented,false);
 assert.equal(key(target,{code:'KeyS',key:'s'}).defaultPrevented,false);assert.equal(count,0);
 key(target,{ctrlKey:false,metaKey:true});assert.equal(count,1);dispose();
});
test('selected export retains all cross-page Int64 keys and chosen columns; all-filtered uses null keys',()=>{
 const query={page:2,pageSize:25,search:'علی',filters:[],sortColumn:2,descending:true};
 const selected=['Application:9007199254740993','Historical:9223372036854775807'],columns=[2,3,10];
 const body=report.reportExportBody(query,'A'.repeat(64),columns,selected,false);
 assert.deepEqual(body,{query,token:'A'.repeat(64),columns:[2,3,10],keys:selected});
 body.columns.pop();body.keys.pop();assert.equal(selected.length,2);assert.equal(columns.length,3);
 const all=report.reportExportBody(query,'A'.repeat(64),columns,selected,true);assert.equal(all.keys,null);assert.deepEqual(all.query,query);assert.deepEqual(all.columns,columns);
});
test('number settings show the editable field and Save without an Edit or Validate step',()=>{
 const {renderToStaticMarkup}=require('react-dom/server'),{createElement}=require('react');
 const html=renderToStaticMarkup(createElement(numbering.default,{actor:'HOST\\staff',fallbackNext:'9007199254740993',onBlocked:()=>{},onSaved:()=>{}}));
 assert.match(html,/input[^>]*value="9007199254740993"/);assert.match(html,/ذخیره شماره‌گذاری/);
 assert.doesNotMatch(html,/ویرایش شماره‌گذاری|بررسی شماره<|بزرگ‌ترین شماره/);assert.match(html,/خالی یعنی توقف صدور/);assert.match(html,/باطل‌شده/);
});
test('current and historical print retain shared regular-label/bold-value semantics and B Nazanin',()=>{
 const print=readFileSync(new URL('InvoicePrintPreview.tsx',base),'utf8'),css=readFileSync(new URL('styles.css',base),'utf8');
 assert.match(print,/<span><PrintText text=\{label\}/);assert.match(print,/<strong className="print-value"><bdi dir=\{ltr\?'ltr':'auto'\}/);
 assert.match(css,/\.print-party-field > span \{ font-weight: normal; \}/);assert.match(css,/\.print-party-field > strong \{ font-weight: bold; \}/);
 assert.match(css,/\.invoice-print-sheet[^\n]+font-family: "B Nazanin"/);assert.match(css,/font-family: Vazir, Vazirmatn/);
});
