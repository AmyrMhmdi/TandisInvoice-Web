const empty='00000000-0000-0000-0000-000000000000';
const guid=(v:string)=>/^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(v);
// Called ONCE, before App is mounted. This epoch is immutable for the lifetime of the loaded application.
export async function initializeDatabaseSession(nativeFetch:typeof fetch,storage:Storage,origin:string):Promise<typeof fetch>{
 const response=await nativeFetch('/api/sandbox/backup/recovery/epoch',{credentials:'same-origin',cache:'no-store'});
 if(!response.ok)throw Error('برنامه هنوز آماده نیست یا در حال نگه‌داری است؛ اطلاعات قابل‌ویرایش بارگذاری نشد.');
 const value=await response.json();if(typeof value?.epoch!=='string'||!guid(value.epoch))throw Error('دورهٔ دیتابیس تأیید نشد.');
 const pinned=value.epoch.toLowerCase(),previous=storage.getItem('tandis.databaseEpoch')??empty;
 const operationKey=(key:string)=>'tandis.databaseOperation.'+key.toLowerCase();
 // Retain pending bodies verbatim. Unknown legacy requests are never relabelled as belonging to a recovered database.
 const pendingKeys=Array.from({length:storage.length},(_,i)=>storage.key(i)).filter((k):k is string=>!!k&&(k.startsWith('tandis.pending')||k.startsWith('tandis.reconstruction.')));
 for(const name of pendingKeys){let pending:unknown;try{pending=JSON.parse(storage.getItem(name)??'null');}catch{continue;}
  if(pending&&typeof pending==='object'&&'key' in pending&&typeof pending.key==='string'&&guid(pending.key)){
   const key=operationKey(pending.key);if(storage.getItem(key)===null)storage.setItem(key,previous===empty&&pinned!==empty?'unverified':previous);
  }
 }
 storage.setItem('tandis.databaseEpoch',pinned);
 return async(input,init)=>{
  const url=new URL(input instanceof Request?input.url:String(input),origin),method=(init?.method??(input instanceof Request?input.method:'GET')).toUpperCase();
  if(url.origin!==origin||!url.pathname.startsWith('/api/sandbox/')||['GET','HEAD','OPTIONS'].includes(method))return nativeFetch(input,init);
  const headers=new Headers(init?.headers??(input instanceof Request?input.headers:undefined)),key=headers.get('Idempotency-Key');
  if(key){const name=operationKey(key),bound=storage.getItem(name);if(bound!==null&&bound!==pinned)throw Error('این درخواست مربوط به قبل از بازیابی یا دورهٔ نامشخص است؛ آن را دوباره ارسال نکنید و نتیجه را بررسی کنید.');storage.setItem(name,pinned);}
  headers.set('X-Tandis-Database-Epoch',pinned);return nativeFetch(input,{...init,headers});
 };
}
