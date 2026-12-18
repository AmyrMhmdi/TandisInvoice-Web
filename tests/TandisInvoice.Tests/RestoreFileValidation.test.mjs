import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/restoreValidation.ts',import.meta.url),require=createRequire(path);
const {frontendModule}=await import('./FrontendTestModule.mjs');
const api=await import(await frontendModule('restoreValidation.ts'));
const id='1029cd51-2127-455b-8577-2b19eebadf18';
test('synthetic upload preserves bytes, SHA-256 and same request key; polls never upload',async()=>{
 const file=new File([new Uint8Array(1024)],'آزمایش.bak');const metadata=await api.describeRestore(file,id);
 assert.equal(metadata.sha256,'5F70BF18A086007016E948B04AED3B82103A36BEA41755B6CDDFAF10ACE3C6EF');
 const old=globalThis.fetch,calls=[];globalThis.fetch=async(url,options)=>{calls.push({url,options});return Response.json({id,state:'Queued',stage:'Queued',summary:null,error:null});};
 try{await api.uploadRestore(file,metadata);await api.readRestore(id);assert.equal(calls[0].options.body,file);assert.equal(calls[0].options.headers['X-File-Sha256'],metadata.sha256);assert.equal(calls[0].options.headers['Idempotency-Key'],id);assert.equal(calls[1].options.method,undefined);assert.ok(calls[0].url.includes(encodeURIComponent(file.name)));}
 finally{globalThis.fetch=old;}
});
test('invalid selection or fake restore success cannot be accepted',async()=>{
 await assert.rejects(api.describeRestore(new File([new Uint8Array(1024)],'bad.xlsx'),id));
 await assert.rejects(api.describeRestore(new File(['x'],'small.bak'),id));
 assert.equal(api.validRestoreUpload({id,name:'../private.bak',length:1024,sha256:'A'.repeat(64)}),false);
 const old=globalThis.fetch;globalThis.fetch=async()=>Response.json({id,state:'FileVerified',stage:'FileVerified',summary:{headerPassed:true,checksumVerified:true,isolatedPlanPrepared:true,isolatedRestoreVerified:true,checkDbPassed:true,liveRestoreEnabled:true}});
 try{await assert.rejects(api.readRestore(id));}finally{globalThis.fetch=old;}
});
