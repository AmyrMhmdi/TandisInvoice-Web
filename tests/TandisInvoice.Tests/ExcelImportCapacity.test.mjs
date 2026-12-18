import test from 'node:test';import assert from 'node:assert/strict';import {createHash} from 'node:crypto';import {readFileSync} from 'node:fs';
import {frontendModule} from './FrontendTestModule.mjs';
const {hashRestoreFile,restoreHashChunkBytes}=await import(await frontendModule('restoreHash.ts'));
test('Excel retry hashing above 16 MiB uses bounded reviewed SHA-256 and yields to the browser',async()=>{
 const size=16*1024*1024+513;let maximum=0,turned=false;
 const file={size,name:'synthetic.xlsx',arrayBuffer:()=>{throw Error('Whole-file buffering forbidden');},slice:(a,b)=>{maximum=Math.max(maximum,b-a);return new Blob([new Uint8Array(b-a)]);}};
 const native=createHash('sha256');for(let n=0;n<size;n+=restoreHashChunkBytes)native.update(new Uint8Array(Math.min(restoreHashChunkBytes,size-n)));
 const timer=setTimeout(()=>{turned=true;},0);try{assert.equal(await hashRestoreFile(file),native.digest('hex').toUpperCase());assert.equal(turned,true);assert.ok(maximum<=restoreHashChunkBytes);}finally{clearTimeout(timer);}
});
test('Excel hashing cancellation cannot create a completed retry identity',async()=>{
 const stop=new AbortController();stop.abort();await assert.rejects(hashRestoreFile(new File(['x'],'cancel.xlsx'),stop.signal),e=>e.name==='AbortError');
});
test('Capacity changes retain pending replay permission digest and export selection protections',()=>{
 const read=name=>readFileSync(new URL('../../'+name,import.meta.url),'utf8');const panel=read('src/TandisInvoice.Frontend/src/ExcelPersistencePanel.tsx'),api=read('src/TandisInvoice.Api/SandboxExcelPersistenceApi.cs'),workflow=read('src/TandisInvoice.Infrastructure/Excel/WebExcelWorkflows.cs');
 assert.ok(panel.includes('hashRestoreFile(file,uploadAbort.current?.signal)'));assert.ok(!panel.includes('file.arrayBuffer()'));assert.ok(panel.includes('request.form.fileHash'));assert.ok(panel.includes('request.actor!==state.actor'));assert.ok(panel.includes('Idempotency-Key'));assert.ok(panel.includes('excelWriteAllowed(state,retry?.path??path)'));
 assert.ok(api.includes('!await Allowed(c,auth)||!Origin(c)'));assert.ok(api.includes('u.Form["digest"]!=plan.Digest'));assert.ok(api.includes('!o.Writes||!o.Imports'));
 assert.ok(workflow.includes('public const int MaximumSelection=2000'));assert.ok(workflow.includes('budget.Declared(zip.Entries)'));assert.ok(workflow.includes('actualTotal=checked(actualTotal+stream.Position)'));assert.ok(!workflow.includes('MaximumUpload'));assert.ok(!read('src/TandisInvoice.Frontend/src/ExcelManagement.tsx').includes('حداکثر ۱۶ مگابایت'));
});
