import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const base=new URL('../../src/TandisInvoice.Frontend/',import.meta.url),require=createRequire(new URL('package.json',base));
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const source=readFileSync(new URL('src/singleInvoiceExcel.ts',base),'utf8');
const editor=readFileSync(new URL('src/InvoiceDemo.tsx',base),'utf8');
const out=await transformWithOxc(source,'singleInvoiceExcel.ts');
const {downloadSingleInvoiceExcel}=await import('data:text/javascript;base64,'+Buffer.from(out.code).toString('base64'));
test('saved invoice download uses authenticated GET, Persian filename and preserves Int64 ID',async()=>{
 const names=['fetch','document'],old=names.map(k=>globalThis[k]),create=URL.createObjectURL,revoke=URL.revokeObjectURL;let called,clicked=false,removed=false,revoked=false;
 try{
  globalThis.fetch=async(url,options)=>{called={url,options};return new Response('PK fixture',{headers:{'content-disposition':"attachment; filename*=UTF-8''"+encodeURIComponent('فاکتور-2131.xlsx')}});};
  const link={click(){clicked=true;},remove(){removed=true;}};
  globalThis.document={createElement:()=>link,body:{append(){}}};URL.createObjectURL=()=> 'blob:test';URL.revokeObjectURL=()=>{revoked=true;};
  await downloadSingleInvoiceExcel('9223372036854775807');
  assert.equal(called.url,'/api/sandbox/invoices/9223372036854775807/excel');assert.equal(called.options.credentials,'same-origin');assert.equal(called.options.body,undefined);
  assert.equal(link.download,'فاکتور-2131.xlsx');assert.ok(clicked&&removed);
  await new Promise(resolve=>setTimeout(resolve,1050));assert.ok(revoked);
  globalThis.fetch=async()=>new Response('{"error":"اجازه ندارید"}',{status:403,headers:{'content-type':'application/json'}});
  await assert.rejects(downloadSingleInvoiceExcel('3'),/اجازه ندارید/);
  // Parse the touched editor, without building/deploying the frontend.
  await transformWithOxc(editor,'InvoiceDemo.tsx');assert.match(editor,/downloadSingleInvoiceExcel\(loaded.document.id\)/);
 }finally{names.forEach((k,i)=>{globalThis[k]=old[i];});URL.createObjectURL=create;URL.revokeObjectURL=revoke;}
});
