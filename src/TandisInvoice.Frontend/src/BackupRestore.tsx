import {useEffect,useRef,useState} from 'react';
import {backupCapabilities,backupFile,backupId,backupStages,readBackup,requestBackup} from './manualBackup';
import type {BackupCapabilities,BackupJob} from './manualBackup';
import RestoreFileValidation from './RestoreFileValidation';
import {ReconstructionEntry} from './InvoiceReconstruction';
type EvidenceCheck={purpose:string;verified:boolean;message:string};

export default function BackupRestore({onReconstruct}:{onReconstruct:(id:string|null)=>void}){
 const [cap,setCap]=useState<BackupCapabilities|null>(null),[id,setId]=useState(''),[job,setJob]=useState<BackupJob|null>(null);
 const [busy,setBusy]=useState(false),[error,setError]=useState(''),[message,setMessage]=useState(''),[poll,setPoll]=useState(0),[broken,setBroken]=useState(false);
 const [evidence,setEvidence]=useState(''),[checking,setChecking]=useState(false);
 const [checks,setChecks]=useState<EvidenceCheck[]>([]),[evidenceError,setEvidenceError]=useState('');
 const automaticDownload=useRef(false),operation=useRef(false);
 const storageKey=cap?'tandis.manualBackup.'+cap.actor:'';
 useEffect(()=>{const c=new AbortController();void backupCapabilities(c.signal).then(v=>{
  if(c.signal.aborted)return;setCap(v);
  try{const saved=localStorage.getItem('tandis.manualBackup.'+v.actor);if(saved){if(!backupId(saved))throw Error('کلید درخواست قبلی معتبر نیست؛ مسئول سیستم بررسی کند.');setId(saved);}}
  catch(e){setBroken(true);throw e;}
 }).catch(e=>{if(!c.signal.aborted)setError(e instanceof Error?e.message:'پشتیبان در دسترس نیست.');});return()=>c.abort();},[]);
 useEffect(()=>{
  if(!id||!cap?.enabled||job&&['Ready','Failed','Expired','Interrupted'].includes(job.state))return;
  const c=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;
  async function refresh(){try{const next=await readBackup(id,c.signal);if(c.signal.aborted)return;setJob(next);setError('');if(next.state==='Queued'||next.state==='Processing')timer=setTimeout(()=>void refresh(),2000);}catch(e){if(!c.signal.aborted){setError(e instanceof Error?e.message:'نتیجه دریافت نشد؛ درخواست تازه خودکار ارسال نشد.');timer=setTimeout(()=>void refresh(),5000);}}}
  void refresh();return()=>{c.abort();clearTimeout(timer);};
 },[id,cap?.enabled,job?.state,poll]);
 async function download(value:BackupJob){
  if(operation.current)return;operation.current=true;setBusy(true);setError('');automaticDownload.current=false;
  try{const file=await backupFile(value),url=URL.createObjectURL(file.blob),a=document.createElement('a');a.href=url;a.download=file.name;a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);localStorage.removeItem(storageKey);setId('');setJob(null);setMessage('فایل پشتیبان دیتابیس برای ذخیره به مرورگر تحویل شد.');}
  catch(e){setError(e instanceof Error?e.message:'دریافت فایل انجام نشد؛ همان فایل آماده را دوباره دریافت کنید.');}
  finally{operation.current=false;setBusy(false);}
 }
 useEffect(()=>{if(job?.state==='Ready'&&automaticDownload.current)void download(job);},[job]);
 async function start(){
  if(!cap?.enabled||operation.current||broken)return;
  if(job?.state==='Ready'){await download(job);return;}
  if(job?.state==='Interrupted'&&!window.confirm('نتیجهٔ پشتیبان قبلی تأیید نشده است. درخواست پشتیبان جدید ایجاد شود؟ فایل‌های قبلی حذف نمی‌شوند.'))return;
  operation.current=true;setBusy(true);setError('');setMessage('');automaticDownload.current=true;
  try{const key=id&&(!job||job.state==='Queued'||job.state==='Processing')?id:crypto.randomUUID();localStorage.setItem(storageKey,key);const next=await requestBackup(key);setId(key);setJob(next);setPoll(n=>n+1);}
  catch(e){automaticDownload.current=false;try{const saved=localStorage.getItem(storageKey);if(saved&&backupId(saved))setId(saved);}catch{setBroken(true);}setError(e instanceof Error?e.message:'درخواست تأیید نشد؛ کلید قبلی حفظ شد.');}
  finally{operation.current=false;setBusy(false);}
 }
 async function checkEvidence(){setChecking(true);setEvidenceError('');setEvidence('');setChecks([]);try{const r=await fetch('/api/sandbox/backup/status',{credentials:'same-origin',cache:'no-store'}),v=await r.json();if(!r.ok)throw Error(v.error??'شواهد بازیابی بررسی نشد.');setEvidence(v.message??'بررسی انجام شد.');setChecks(v.checks??[]);}catch(e){setEvidenceError(e instanceof Error?e.message:'بررسی انجام نشد.');}finally{setChecking(false);}}
 const pending=!!id&&(!job||job.state==='Queued'||job.state==='Processing');
 return <section className="card customers backup-page" dir="rtl">
  <section className="backup-section" aria-labelledby="manual-backup-heading"><h2 id="manual-backup-heading">پشتیبان دیتابیس</h2>
   <p>این فایل فقط داده‌های دیتابیس را پوشش می‌دهد؛ فایل‌های بیرونی برنامه داخل آن نیستند.</p>
   <div className="customer-toolbar"><button className="primary" type="button" disabled={!cap?.enabled||broken||busy||(pending&&!error)} onClick={()=>void start()}>دریافت فایل پشتیبان</button>{pending&&cap?.enabled&&<button type="button" disabled={busy} onClick={()=>{setError('');setPoll(n=>n+1);}}>بررسی نتیجه</button>}</div>
   {!cap&&!error&&<p role="status">در حال بررسی دسترسی…</p>}{cap&&!cap.enabled&&<p role="status">{cap.message}</p>}
   {job&&<p role={['Failed','Expired','Interrupted'].includes(job.state)?'alert':'status'}>{backupStages[job.stage]}</p>}
   {id&&!job&&<p role="status">نتیجه هنوز تأیید نشده است؛ کلید درخواست حفظ شده است.</p>}
   {busy&&<p role="status">در حال ارتباط یا دریافت فایل…</p>}{message&&<p role="status">{message}</p>}{error&&<p role="alert">{error}</p>}
  </section>
  {cap?.actor&&<ReconstructionEntry actor={cap.actor} busy={busy||pending} onOpen={onReconstruct}/>}
  <section className="backup-section"><RestoreFileValidation/><details><summary>بررسی شواهد بازیابی</summary><button type="button" disabled={checking} onClick={()=>void checkEvidence()}>بررسی شواهد موجود</button>{evidence&&<p role="status">{evidence}</p>}{checks.map(check=><p key={check.purpose}>{check.purpose==='Import'?'ورود سوابق':'Excel آزمایشی'}: {check.verified?'شواهد فعلی تأیید شد':'تأیید نشد'} — {check.message}</p>)}{evidenceError&&<p role="alert">{evidenceError}</p>}</details></section>
 </section>;
}
