import test from 'node:test';import assert from 'node:assert/strict';import {createHash} from 'node:crypto';
import {readFileSync} from 'node:fs';import {frontendModule} from './FrontendTestModule.mjs';
const hashing=await import(await frontendModule('restoreHash.ts')),api=await import(await frontendModule('restoreValidation.ts'));
const id='1029cd51-2127-455b-8577-2b19eebadf18';
function virtualFile(size,onRead=()=>{}){return {size,name:'synthetic.bak',arrayBuffer:()=>{throw Error('Whole-file buffering forbidden');},slice:(start,end)=>{assert.ok(end-start<=hashing.restoreHashChunkBytes);return {arrayBuffer:async()=>{onRead();return new Uint8Array(end-start).buffer;}};}};}
test('greater than 128 MiB uses bounded chunks and matches independent native SHA-256',async()=>{
 const size=128*1024*1024+513;let reads=0,progress=0,turned=false;
 const native=createHash('sha256');for(let offset=0;offset<size;offset+=hashing.restoreHashChunkBytes)native.update(new Uint8Array(Math.min(hashing.restoreHashChunkBytes,size-offset)));
 const timer=setTimeout(()=>{turned=true;},0);
 try{const hash=await hashing.hashRestoreFile(virtualFile(size,()=>reads++),undefined,(done,total)=>{assert.equal(total,size);assert.ok(done>progress);progress=done;});assert.equal(hash,native.digest('hex').toUpperCase());assert.equal(progress,size);assert.equal(reads,Math.ceil(size/hashing.restoreHashChunkBytes));assert.equal(turned,true);}finally{clearTimeout(timer);}
 assert.equal(api.validRestoreUpload({id,name:'synthetic.bak',length:size,sha256:'A'.repeat(64)}),true);
});
test('standard SHA-256 vectors use the reviewed implementation',async()=>{
 assert.equal(await hashing.hashRestoreFile(new Blob(['abc'])),'BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD');
 assert.equal(await hashing.hashRestoreFile(new Blob([])),'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855');
});
test('cancellation before and during hashing prevents completion and preserves pending upload identity',async()=>{
 for(const during of [false,true]){const stop=new AbortController();let reads=0;if(!during)stop.abort();await assert.rejects(hashing.hashRestoreFile(virtualFile(1024*1024,()=>{reads++;if(during)stop.abort();}),stop.signal),e=>e.name==='AbortError');assert.equal(reads,during?1:0);}
 const stop=new AbortController();stop.abort();let called=false;const old=globalThis.fetch;globalThis.fetch=async()=>{called=true;throw Error('Must not upload');};
 try{await assert.rejects(api.uploadRestore(new File([new Uint8Array(1024)],'synthetic.bak'),{id,name:'synthetic.bak',length:1024,sha256:'A'.repeat(64)},stop.signal));assert.equal(called,false);}finally{globalThis.fetch=old;}
});
test('unsafe sizes and changed/truncated slices fail before returning an integrity claim',async()=>{
 for(const size of [Number.MAX_SAFE_INTEGER+1,-1,Infinity])await assert.rejects(hashing.hashRestoreFile(virtualFile(size)));
 await assert.rejects(hashing.hashRestoreFile({size:512,slice:()=>new Blob([new Uint8Array(511)])}),/اندازهٔ فایل/);
});
test('authenticated API remains exact-length bounded and all downstream verification remains in place',()=>{
 const read=name=>readFileSync(new URL('../../'+name,import.meta.url),'utf8');
 const api=read('src/TandisInvoice.Api/RestoreFileValidationApi.cs'),channel=read('src/TandisInvoice.Infrastructure/Backup/RestoreValidationChannel.cs');
 assert.ok(api.indexOf('if(!await Allowed')<api.indexOf('limit.MaxRequestBodySize=length'));
 assert.ok(api.includes('if(limit is null||limit.IsReadOnly)return Unavailable()'));assert.ok(api.includes('c.RequestAborted'));assert.ok(!api.includes('CancelAfter('));
 const idle=read('src/TandisInvoice.Infrastructure/Backup/RestoreUploadInactivity.cs');
 assert.ok(idle.includes('TimeSpan.FromMinutes(2)'));assert.ok(idle.includes('MeaningfulBytes=65536'));
 assert.ok(channel.includes('using var inactivity=new RestoreUploadInactivity(cancellation)'));assert.ok(channel.includes('inactivity.Progress(count)'));
 assert.ok(channel.includes('body.ReadAsync(buffer,inactivity.Token)'));assert.ok(channel.includes('await output.FlushAsync(inactivity.Token)'));
 assert.ok(channel.includes('total=checked(total+count)'));assert.ok(channel.includes('total!=length||Convert.ToHexString(hash.GetHashAndReset())!=sha256'));
 assert.ok(channel.includes('cancellation.ThrowIfCancellationRequested()'));assert.ok(channel.includes('active>=4'));
 const recovery=read('src/TandisInvoice.Infrastructure/Backup/SqlRecoveryCutover.cs');assert.ok(recovery.includes('channel.AssertRecoveryExclusion'));assert.ok(recovery.includes('PreRecoveryBackup.json'));assert.ok(recovery.includes('RecoveryNumberPolicy.Reconcile'));
});
