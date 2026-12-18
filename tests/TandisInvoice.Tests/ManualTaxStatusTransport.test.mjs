import test from 'node:test';import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';import {createRequire} from 'node:module';import {pathToFileURL} from 'node:url';
const file=new URL('../../src/TandisInvoice.Frontend/src/InvoiceTaxStatusControls.tsx',import.meta.url),require=createRequire(file);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href),out=await transformWithOxc(readFileSync(file,'utf8'),'InvoiceTaxStatusControls.tsx');
const ui=await import('data:text/javascript;base64,'+Buffer.from(out.code.replace(/from\s*(['"])([^'"]+)\1/g,(_,q,d)=>'from '+JSON.stringify(d.startsWith('.')?new URL(d+'.ts',file).href:pathToFileURL(require.resolve(d)).href))).toString('base64'));
const pending={actor:'HOST\\staff',invoiceRevision:'7',key:'3207183c-8ef4-4708-bcdd-1550a34c0051',body:JSON.stringify({revision:'9',change:{kind:'Application',id:'9007199254740993',original:'',status:'اعلام شده',confirmed:true}})};
test('manual status calls the real invoice-scoped save API with the exact retained body and key',async()=>{
 const original=globalThis.fetch;let calls=0;globalThis.fetch=async(url,o)=>{calls++;assert.equal(url,'/api/sandbox/invoices/9007199254740993/tax-status');assert.equal(o.method,'POST');assert.equal(o.credentials,'same-origin');assert.equal(o.headers['Idempotency-Key'],pending.key);assert.equal(o.body,pending.body);return {ok:true,json:async()=>({revision:'10'})};};
 try{assert.equal((await (await ui.postInvoiceTaxStatus(pending)).json()).revision,'10');assert.equal(calls,1);}finally{globalThis.fetch=original;}
});
test('authorization failure is returned without retries or replacement of the uncertain request',async()=>{
 const original=globalThis.fetch,before=JSON.stringify(pending);let calls=0;globalThis.fetch=async()=>{calls++;return {ok:false,status:403,json:async()=>({code:'forbidden',error:'مجوز ندارید؛ درخواست قبلی حفظ شود.'})};};
 try{assert.equal((await ui.postInvoiceTaxStatus(pending)).status,403);assert.equal(calls,1);assert.equal(JSON.stringify(pending),before);}finally{globalThis.fetch=original;}
});
