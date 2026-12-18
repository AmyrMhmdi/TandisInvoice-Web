import {hashRestoreFile} from './restoreHash';
export const restoreStages:Record<string,string>={Queued:'منتظر اپراتور بررسی فایل…',Copy:'در حال آماده‌سازی نسخهٔ محافظت‌شده…',Header:'در حال بررسی هویت و سازگاری پشتیبان…',VerifyOnly:'در حال بررسی یکپارچگی و CHECKSUM…',Plan:'در حال بررسی مقصد جداگانهٔ بازیابی…',FileVerified:'بررسی فایل موفق بود؛ بازیابی و CHECKDB هنوز انجام نشده‌اند.',Failed:'بررسی فایل تأیید نشد.',Expired:'مهلت پردازش تمام شد؛ فایل دوباره خودکار ارسال نشد.',Interrupted:'بررسی قطع شده است؛ مسئول سیستم شواهد را بررسی کند.'};
export type RestoreSummary={database:string;sqlVersion:string;backupDate:string;length:number;sha256:string;headerPassed:boolean;checksumVerified:boolean;isolatedPlanPrepared:boolean;isolatedRestoreVerified:false;checkDbPassed:false;liveRestoreEnabled:false};
export type RestoreJob={id:string;state:'Queued'|'Processing'|'FileVerified'|'Failed'|'Expired'|'Interrupted';stage:string;summary:RestoreSummary|null;error:string|null};
export type RestoreUpload={id:string;name:string;length:number;sha256:string};
const base='/api/sandbox/backup/restore-validation';
const key=(v:string)=>/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(v)&&v!=='00000000-0000-0000-0000-000000000000';
export function validRestoreUpload(v:RestoreUpload){return !!v&&key(v.id)&&typeof v.name==='string'&&v.name.length<=160&&!/[\\/:]/.test(v.name)&&/\.bak$/i.test(v.name)&&Number.isSafeInteger(v.length)&&v.length>=512&&/^[A-F0-9]{64}$/.test(v.sha256);}
export async function describeRestore(file:File,id:string,signal?:AbortSignal,onProgress?:(done:number,total:number)=>void):Promise<RestoreUpload>{
 if(!/\.bak$/i.test(file.name)||!Number.isSafeInteger(file.size)||file.size<512)throw Error('فایل .bak با اندازهٔ حداقل ۵۱۲ بایت انتخاب کنید.');
 if(!globalThis.crypto?.subtle)throw Error('مرورگر امکان بررسی امن فایل را ندارد؛ از نشانی محلی یا HTTPS استفاده کنید.');
 const sha256=await hashRestoreFile(file,signal,onProgress);
 const value={id,name:file.name,length:file.size,sha256};
 if(!validRestoreUpload(value))throw Error('نام یا مشخصات فایل معتبر نیست.');return value;
}
async function json(r:Response){const v=await r.json().catch(()=>null);if(!r.ok)throw Error(v?.error??([401,403].includes(r.status)?'دسترسی به بررسی فایل تأیید نشد.':'ارتباط با بررسی فایل انجام نشد.'));return v;}
export async function restoreCapabilities(signal?:AbortSignal):Promise<{enabled:boolean;actor:string}>{const v=await json(await fetch(base,{credentials:'same-origin',cache:'no-store',signal}));if(typeof v?.enabled!=='boolean'||typeof v.actor!=='string'||v.maxBytes!==null||v.liveRestoreEnabled!==false)throw Error('پاسخ بررسی فایل معتبر نیست.');return v;}
function checked(v:RestoreJob,id:string){
 if(!v||v.id!==id||!Object.hasOwn(restoreStages,v.stage)||!['Queued','Processing','FileVerified','Failed','Expired','Interrupted'].includes(v.state))throw Error('نتیجهٔ بررسی معتبر نیست.');
 if(v.state==='Processing'?!['Copy','Header','VerifyOnly','Plan'].includes(v.stage):v.stage!==v.state)throw Error('مرحلهٔ بررسی معتبر نیست.');
 if(v.state==='FileVerified'&&(!v.summary?.headerPassed||!v.summary.checksumVerified||!v.summary.isolatedPlanPrepared||v.summary.isolatedRestoreVerified!==false||v.summary.checkDbPassed!==false||v.summary.liveRestoreEnabled!==false))throw Error('شواهد بررسی فایل کامل نیست.');return v;
}
export async function readRestore(id:string,signal?:AbortSignal){if(!key(id))throw Error('کلید بررسی معتبر نیست.');return checked(await json(await fetch(base+'/'+id,{credentials:'same-origin',cache:'no-store',signal})),id);}
export async function uploadRestore(file:File,v:RestoreUpload,signal?:AbortSignal){
 signal?.throwIfAborted();
 if(!validRestoreUpload(v)||file.name!==v.name||file.size!==v.length)throw Error('فایل باید با همان درخواست قبلی تطابق داشته باشد.');
 return checked(await json(await fetch(base+'?name='+encodeURIComponent(v.name),{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Content-Type':'application/octet-stream','Idempotency-Key':v.id,'X-File-Length':String(v.length),'X-File-Sha256':v.sha256},body:file,signal})),v.id);
}
export function restoreError(code:string|null){return ({InvalidMedia:'فایل، پشتیبان معتبر SQL Server نیست.',FullBackupRequired:'فقط پشتیبان کامل و مستقل دیتابیس پذیرفته می‌شود.',WrongDatabase:'هویت دیتابیس فایل با محیط جاری مطابقت ندارد.',WrongServer:'پشتیبان متعلق به سرور مجاز این محیط نیست.',ChecksumRequired:'پشتیبان دارای CHECKSUM معتبر نیست.',NewerSqlVersion:'نسخهٔ SQL فایل از سرور جاری جدیدتر است.',SingleBackupRequired:'فایل باید فقط یک مجموعهٔ پشتیبان داشته باشد.',UnsupportedFiles:'ساختار فایل‌های دیتابیس برای این روش پشتیبانی نمی‌شود.',TargetExists:'مقصد جداگانهٔ برنامه‌ریزی‌شده آزاد نیست؛ چیزی جایگزین نشد.',Capacity:'فضای کافی برای بازیابی جداگانه موجود نیست.',OperatorFailure:'اپراتور نتوانست بررسی را کامل کند؛ دسترسی سرویس SQL، مجوز بررسی یا سلامت فایل باید بررسی شود.'} as Record<string,string>)[code??'']??'نتیجه تأیید نشد؛ مسئول سیستم شواهد اپراتور را بررسی کند.';}
