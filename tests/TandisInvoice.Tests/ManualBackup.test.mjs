import test from 'node:test';
import assert from 'node:assert/strict';
import {readFileSync} from 'node:fs';
import {createRequire} from 'node:module';
import {pathToFileURL} from 'node:url';
const path=new URL('../../src/TandisInvoice.Frontend/src/manualBackup.ts',import.meta.url),require=createRequire(path);
const {transformWithOxc}=await import(pathToFileURL(require.resolve('vite')).href);
const {code}=await transformWithOxc(readFileSync(path,'utf8'),'manualBackup.ts');
const api=await import('data:text/javascript;base64,'+Buffer.from(code).toString('base64'));
const id='1029cd51-2127-455b-8577-2b19eebadf18';
const queued={id,state:'Queued',stage:'Queued',coverage:'DATABASE-ONLY',length:null,sha256:null,downloadName:null};
const ready={...queued,state:'Ready',stage:'Complete',length:3,sha256:'A'.repeat(64),downloadName:'Tandis-Database-20261125-120000-UTC.bak'};
test('manual backup transports only a request key; polling and download never start another backup',async()=>{
 const old=globalThis.fetch,calls=[];
 globalThis.fetch=async(url,options)=>{calls.push({url,options});if(url.endsWith('/file'))return new Response(new Uint8Array([1,2,3]),{headers:{'content-type':'application/octet-stream'}});return Response.json(url.endsWith(id)?ready:queued);};
 try{
  assert.deepEqual(await api.requestBackup(id),queued);assert.equal(calls[0].options.method,'POST');assert.equal(calls[0].options.headers['Idempotency-Key'],id);assert.equal(calls[0].options.body,undefined);
  assert.deepEqual(await api.readBackup(id),ready);const file=await api.backupFile(ready);assert.equal(file.blob.size,3);assert.equal(file.name,ready.downloadName);
  assert.equal(calls.filter(c=>c.options.method==='POST').length,1);
  for(const call of calls){assert.equal(call.options.credentials,'same-origin');assert.equal(call.options.cache,'no-store');assert.ok(call.url.startsWith('/api/sandbox/backup/manual'));}
 }finally{globalThis.fetch=old;}
});
test('unready, corrupted and path-like downloads fail closed without simulated success',async()=>{
 const old=globalThis.fetch;let calls=0;
 globalThis.fetch=async()=>{calls++;return new Response(new Uint8Array([1]),{headers:{'content-type':'application/octet-stream'}});};
 try{
  await assert.rejects(api.backupFile(queued));assert.equal(calls,0);
  await assert.rejects(api.requestBackup('../secret.bak'));assert.equal(calls,0);
  await assert.rejects(api.backupFile({...ready,downloadName:'../secret.bak'}));assert.equal(calls,0);
  await assert.rejects(api.backupFile(ready));assert.equal(calls,1);
  globalThis.fetch=async()=>Response.json({...ready,state:'Processing'});await assert.rejects(api.readBackup(id));
  globalThis.fetch=async()=>new Response('<html>login</html>',{status:403});await assert.rejects(api.readBackup(id),/دسترسی/);
 }finally{globalThis.fetch=old;}
});
test('backup UI preserves real receipt checking and contains no operator command or local path',()=>{
 const source=readFileSync(new URL('BackupRestore.tsx',path),'utf8');
 assert.match(source,/دریافت فایل پشتیبان/);assert.match(source,/فایل‌های بیرونی/);assert.match(source,/\/api\/sandbox\/backup\/status/);
 assert.match(source,/checks\.map/);assert.doesNotMatch(source,/\.exe|C:\\|D:\\|--backup-restore-operator|setInterval/);
});
