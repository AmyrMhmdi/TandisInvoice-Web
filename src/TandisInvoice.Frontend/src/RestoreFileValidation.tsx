import {useEffect,useRef,useState} from 'react';
import RecoveryFlow from './RecoveryFlow';
import {describeRestore,readRestore,restoreCapabilities,restoreError,restoreStages,uploadRestore,validRestoreUpload} from './restoreValidation';
import type {RestoreJob,RestoreUpload} from './restoreValidation';

export default function RestoreFileValidation(){
 const [cap,setCap]=useState<{enabled:boolean;actor:string}|null>(null),[file,setFile]=useState<File|null>(null),[saved,setSaved]=useState<RestoreUpload|null>(null),[job,setJob]=useState<RestoreJob|null>(null),[busy,setBusy]=useState(false),[error,setError]=useState(''),[tick,setTick]=useState(0);
 const transfer=useRef<AbortController|null>(null);const [hashProgress,setHashProgress]=useState<number|null>(null);
 useEffect(()=>()=>transfer.current?.abort(),[]);
 const running=useRef(false);const storage=cap?'tandis.restoreValidation.'+cap.actor:'';
 const terminal=!!job&&['FileVerified','Failed','Interrupted','Expired'].includes(job.state);
 useEffect(()=>{const c=new AbortController();void restoreCapabilities(c.signal).then(v=>{
  if(c.signal.aborted)return;const raw=localStorage.getItem('tandis.restoreValidation.'+v.actor);if(raw){const previous=JSON.parse(raw);if(!validRestoreUpload(previous))throw Error('مشخصات بررسی قبلی معتبر نیست؛ مسئول سیستم بررسی کند.');setSaved(previous);}setCap(v);
 }).catch(e=>{if(!c.signal.aborted)setError(e instanceof Error?e.message:'دسترسی بررسی نشد.');});return()=>c.abort();},[]);
 useEffect(()=>{
  if(!saved||!cap?.enabled||terminal)return;const c=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;
  async function poll(){try{const next=await readRestore(saved!.id,c.signal);if(c.signal.aborted)return;setJob(next);setError('');if(['Queued','Processing'].includes(next.state))timer=setTimeout(()=>void poll(),2000);}catch(e){if(!c.signal.aborted)setError(e instanceof Error?e.message:'نتیجه دریافت نشد؛ فایل دوباره ارسال نشد.');}}
  void poll();return()=>{c.abort();clearTimeout(timer);};
 },[saved,cap?.enabled,terminal,tick]);
 async function start(){
  if(!file||!cap?.enabled||running.current)return;running.current=true;setBusy(true);setError('');setHashProgress(0);const controller=new AbortController();transfer.current=controller;
  try{const value=await describeRestore(file,saved?.id??crypto.randomUUID(),controller.signal,(done,total)=>setHashProgress(Math.floor(done/total*100)));if(saved&&(saved.name!==value.name||saved.length!==value.length||saved.sha256!==value.sha256))throw Error('همان فایل درخواست قبلی را انتخاب کنید؛ فایل جدید ارسال نشد.');controller.signal.throwIfAborted();setHashProgress(null);localStorage.setItem(storage,JSON.stringify(value));setSaved(value);setJob(await uploadRestore(file,value,controller.signal));setTick(n=>n+1);}
  catch(e){setError(controller.signal.aborted?'عملیات متوقف شد؛ درخواست قبلی حفظ شد. نتیجه را با همان کلید بررسی کنید.':e instanceof Error?e.message:'بارگذاری تأیید نشد؛ مشخصات درخواست حفظ شد.');}finally{if(transfer.current===controller)transfer.current=null;running.current=false;setBusy(false);setHashProgress(null);}
 }
 return <div className="restore-file-validation"><h3>بازیابی اطلاعات</h3><p>ابتدا فایل پشتیبان دیتابیس را بررسی کنید. در این مرحله هیچ اطلاعاتی جایگزین نمی‌شود.</p>
  <div className="customer-toolbar"><label>فایل پشتیبان (.bak)<input type="file" accept=".bak" disabled={busy||!!job&&!terminal} onChange={e=>setFile(e.target.files?.[0]??null)}/></label><button className="primary" type="button" disabled={!cap?.enabled||!file||busy||terminal||!!job&&job.state==='Processing'} onClick={()=>void start()}>بررسی فایل پشتیبان</button>
   {busy&&<button type="button" onClick={()=>transfer.current?.abort()}>توقف بارگذاری</button>}
   {saved&&<button type="button" disabled={busy} onClick={()=>setTick(n=>n+1)}>بررسی نتیجه</button>}
   {terminal&&<button type="button" onClick={()=>{localStorage.removeItem(storage);setSaved(null);setJob(null);setFile(null);setError('');}}>بررسی فایل دیگر</button>}
  </div>
  <p className="restore-note">فقط داده‌های دیتابیس؛ پذیرش فایل به فضای آزاد و ظرفیت امن بازیابی وابسته است. پسوند فایل به‌تنهایی نشانهٔ معتبر بودن آن نیست.</p>
  {cap&&!cap.enabled&&<p role="status">بررسی فایل هنوز فعال نشده است؛ آماده‌سازی اپراتور و فعال‌سازی جداگانه لازم است.</p>}
  {busy&&<p role="status">{hashProgress===null?'در حال بارگذاری امن فایل…':`در حال بررسی یکپارچگی فایل: ${hashProgress}٪`}</p>}{job&&<p role="status">{restoreStages[job.stage]}</p>}{job?.state==='Failed'&&<p role="alert">{restoreError(job.error)}</p>}{error&&<p role="alert">{error}</p>}
  {job?.state==='FileVerified'&&job.summary&&<div className="restore-summary"><h4>خلاصهٔ بررسی فایل</h4><dl><dt>دیتابیس</dt><dd>{job.summary.database}</dd><dt>نسخهٔ SQL</dt><dd>{job.summary.sqlVersion}</dd><dt>زمان ثبت‌شده در پشتیبان</dt><dd dir="ltr">{job.summary.backupDate}</dd><dt>اندازه</dt><dd>{(job.summary.length/1048576).toLocaleString('fa-IR',{maximumFractionDigits:2})} مگابایت</dd><dt>هویت و CHECKSUM / VERIFYONLY</dt><dd>تأیید شد</dd><dt>مقصد جداگانه</dt><dd>برنامه‌ریزی شد؛ هنوز بازیابی نشده</dd></dl><p>این نتیجه مجوز جایگزینی دیتابیس نیست. بازیابی جداگانه و CHECKDB، سپس هرگونه بازیابی نهایی، تأیید و بررسی مستقل لازم دارند.</p></div>}
  {job?.state==='FileVerified'&&job.summary&&cap&&saved&&<RecoveryFlow key={saved.id} id={saved.id} actor={cap.actor} sha256={job.summary.sha256} backupDate={job.summary.backupDate}/>}
 </div>;
}
