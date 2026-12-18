export type BackupJob={id:string;state:'Queued'|'Processing'|'Ready'|'Failed'|'Interrupted'|'Expired';stage:string;coverage:'DATABASE-ONLY';length:number|null;sha256:string|null;downloadName:string|null};
export type BackupCapabilities={enabled:boolean;actor:string;coverage:'DATABASE-ONLY';message:string};
export const backupStages:Record<string,string>={Queued:'درخواست ثبت شد؛ در حال آماده‌سازی پشتیبان…',Validating:'در حال بررسی پیش‌نیازها…',Backup:'در حال ایجاد پشتیبان دیتابیس…',Header:'در حال بررسی هویت فایل…',VerifyOnly:'در حال بررسی یکپارچگی فایل…',Publishing:'در حال آماده‌سازی دانلود…',Complete:'فایل پشتیبان دیتابیس آماده است.',Failed:'تهیهٔ فایل تأیید نشد؛ مسئول سیستم نتیجهٔ اپراتور را بررسی کند.',Interrupted:'نتیجهٔ عملیات قبلی نامشخص است؛ تکرار خودکار انجام نشده است.',Expired:'درخواست در زمان مجاز پردازش نشد.'};
const base='/api/sandbox/backup/manual';
export const backupId=(value:string)=>/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value)&&value!=='00000000-0000-0000-0000-000000000000';
async function json(response:Response){const value=await response.json().catch(()=>null);if(!response.ok)throw Error(value?.error??([401,403].includes(response.status)?'دسترسی به پشتیبان تأیید نشد.':'ارتباط با پشتیبان انجام نشد.'));if(!value||typeof value!=='object')throw Error('پاسخ پشتیبان معتبر نیست.');return value;}
export async function backupCapabilities(signal?:AbortSignal):Promise<BackupCapabilities>{
 const v=await json(await fetch(base,{credentials:'same-origin',cache:'no-store',signal}));
 if(typeof v.enabled!=='boolean'||typeof v.actor!=='string'||typeof v.message!=='string'||v.coverage!=='DATABASE-ONLY')throw Error('پاسخ پشتیبان معتبر نیست.');return v;
}
function job(value:BackupJob,id:string){
 if(!value||value.id!==id||value.coverage!=='DATABASE-ONLY'||!['Queued','Processing','Ready','Failed','Interrupted','Expired'].includes(value.state)||!Object.hasOwn(backupStages,value.stage))throw Error('وضعیت پشتیبان معتبر نیست.');
 const expected={Queued:'Queued',Ready:'Complete',Failed:'Failed',Interrupted:'Interrupted',Expired:'Expired'};
 if(value.state==='Processing'?!['Validating','Backup','Header','VerifyOnly','Publishing'].includes(value.stage):value.stage!==expected[value.state])throw Error('مرحلهٔ پشتیبان معتبر نیست.');
 if(value.state==='Ready'&&(!Number.isSafeInteger(value.length)||(value.length??0)<=0||! /^[A-F0-9]{64}$/.test(value.sha256??'')||! /^Tandis-Database-[0-9]{8}-[0-9]{6}-UTC\.bak$/.test(value.downloadName??'')))throw Error('فایل تأییدشده در دسترس نیست.');return value;
}
export async function requestBackup(id:string):Promise<BackupJob>{
 if(!backupId(id))throw Error('کلید درخواست معتبر نیست.');
 return job(await json(await fetch(base,{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Idempotency-Key':id}})),id);
}
export async function readBackup(id:string,signal?:AbortSignal):Promise<BackupJob>{
 if(!backupId(id))throw Error('کلید درخواست معتبر نیست.');return job(await json(await fetch(base+'/'+id,{credentials:'same-origin',cache:'no-store',signal})),id);
}
export async function backupFile(status:BackupJob):Promise<{blob:Blob;name:string}>{
 job(status,status.id);if(status.state!=='Ready'||!backupId(status.id))throw Error('پشتیبان هنوز آماده نیست.');
 const response=await fetch(base+'/'+status.id+'/file',{credentials:'same-origin',cache:'no-store'});
 if(!response.ok){await json(response);throw Error('دریافت فایل انجام نشد.');}
 if(!response.headers.get('content-type')?.startsWith('application/octet-stream'))throw Error('پاسخ فایل پشتیبان معتبر نیست.');
 const blob=await response.blob();if(blob.size!==status.length)throw Error('فایل به‌طور کامل دریافت نشد.');
 return {blob,name:status.downloadName!};
}
