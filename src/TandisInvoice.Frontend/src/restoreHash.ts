import {sha256} from '@noble/hashes/sha2.js';
export const restoreHashChunkBytes=256*1024;
async function yieldForRestoreHash(signal?:AbortSignal){
 signal?.throwIfAborted();
 await new Promise<void>((resolve,reject)=>{
  const abort=()=>{clearTimeout(timer);signal?.removeEventListener('abort',abort);reject(signal?.reason??new DOMException('Aborted','AbortError'));};
  const timer=setTimeout(()=>{signal?.removeEventListener('abort',abort);resolve();},0);
  signal?.addEventListener('abort',abort,{once:true});if(signal?.aborted)abort();
 });
 signal?.throwIfAborted();
}
export async function hashRestoreFile(file:Blob,signal?:AbortSignal,onProgress?:(done:number,total:number)=>void):Promise<string>{
 if(!Number.isSafeInteger(file.size)||file.size<0)throw Error('اندازهٔ فایل قابل پردازش امن نیست.');
 signal?.throwIfAborted();const hash=sha256.create();let offset=0;
 try{
  while(offset<file.size){
   signal?.throwIfAborted();const end=offset+Math.min(restoreHashChunkBytes,file.size-offset);
   const chunk=new Uint8Array(await file.slice(offset,end).arrayBuffer());signal?.throwIfAborted();
   if(chunk.byteLength!==end-offset)throw Error('اندازهٔ فایل هنگام محاسبهٔ هش تغییر کرد.');
   hash.update(chunk);offset=end;onProgress?.(offset,file.size);
   await yieldForRestoreHash(signal);
  }
  signal?.throwIfAborted();return Array.from(hash.digest(),n=>n.toString(16).padStart(2,'0')).join('').toUpperCase();
 }finally{hash.destroy();}
}
