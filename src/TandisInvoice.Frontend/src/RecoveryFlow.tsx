import {useEffect,useRef,useState} from 'react';
type Status={id:string;state:string;stage:string;confirmationToken:string|null;canConfirm:boolean;reconciled:boolean|null;error:string|null};
const labels:Record<string,string>={Queued:'درخواست بررسی ثبت شد.',IsolatedRestore:'در حال بازیابی آزمایشی در محیط جداگانه…',Schema:'در حال بررسی سازگاری ساختار و دسترسی‌ها…',CheckDb:'در حال بررسی سلامت دیتابیس جداگانه…',Completeness:'در حال بررسی کامل بودن اطلاعات…',AwaitingConfirmation:'بررسی جداگانه موفق بود؛ تأیید نهایی لازم است.',Draining:'منتظر پایان عملیات جاری برای بازیابی امن…',Frozen:'در حال محافظت از وضعیت فعلی…',PreBackup:'در حال ساخت و بررسی پشتیبان پیش از بازیابی…',Reconcile:'در حال محفوظ نگه‌داشتن شماره‌های مصرف‌شده…',ReadyToSwitch:'پیش‌نیازهای بازیابی تأیید شد.',OriginalRetained:'نسخهٔ قبلی برای بازگشت امن محفوظ ماند.',CandidateActivated:'در حال بررسی اطلاعات بازیابی‌شده…',PostVerified:'بررسی نهایی انجام شد.',Complete:'بازیابی کامل شد؛ برنامه را دوباره باز کنید.',RolledBack:'بازیابی نهایی تأیید نشد؛ نسخهٔ پیشین با موفقیت برگردانده شد.',Failed:'بازیابی تأیید نشد.',Interrupted:'عملیات قطع شده است؛ مسئول سیستم نتیجه را بررسی کند.'};
export default function RecoveryFlow({id,actor,sha256,backupDate}:{id:string;actor:string;sha256:string;backupDate:string}){
 const [enabled,setEnabled]=useState(false),[status,setStatus]=useState<Status|null>(null),[pending,setPending]=useState(false),[busy,setBusy]=useState(false),[error,setError]=useState(''),[confirmation,setConfirmation]=useState('');
 const lock=useRef(false),base='/api/sandbox/backup/recovery/'+id,storage='tandis.recovery.'+actor+'.'+id;
 useEffect(()=>{const c=new AbortController();try{setPending(localStorage.getItem(storage)==='1');}catch{setError('وضعیت درخواست قبلی خوانده نشد.');}
  void fetch('/api/sandbox/backup/recovery',{credentials:'same-origin',cache:'no-store',signal:c.signal}).then(async r=>{if(!r.ok)throw Error('دسترسی بازیابی تأیید نشد.');const v=await r.json();if(!c.signal.aborted)setEnabled(v.enabled===true);}).catch(e=>{if(!c.signal.aborted)setError(e instanceof Error?e.message:'بازیابی آماده نیست.');});return()=>c.abort();
 },[id,storage]);
 useEffect(()=>{if(!pending)return;const c=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;
  async function poll(){try{const r=await fetch(base,{credentials:'same-origin',cache:'no-store',signal:c.signal}),v=await r.json();if(!r.ok)throw Error(v.error??'نتیجه دریافت نشد؛ درخواست تازه ارسال نشد.');if(v.id!==id||!['Queued','Processing','AwaitingConfirmation','Complete','Failed','RolledBack','Interrupted'].includes(v.state))throw Error('وضعیت بازیابی معتبر نیست.');if(c.signal.aborted)return;setStatus(v);setError('');if(!['Complete','Failed','RolledBack','Interrupted'].includes(v.state))timer=setTimeout(()=>void poll(),2000);}catch(e){if(!c.signal.aborted){setError(e instanceof Error?e.message:'ارتباط قطع شد؛ درخواست قبلی حفظ شد.');timer=setTimeout(()=>void poll(),5000);}}}
  void poll();return()=>{c.abort();clearTimeout(timer);};
 },[pending,base,id]);
 async function send(confirm:boolean){if(lock.current||busy||!enabled)return;lock.current=true;setBusy(true);setError('');
  try{
   if(confirm&&(!status?.canConfirm||confirmation!=='بازیابی'))return;
   if(!confirm){localStorage.setItem(storage,'1');setPending(true);}
   const r=await fetch(base+(confirm?'/confirm':'/prepare'),{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Idempotency-Key':id,...(confirm?{'Content-Type':'application/json'}:{})},...(confirm?{body:JSON.stringify({token:status!.confirmationToken,sha256,confirmationText:confirmation})}:{})});
   const v=await r.json();if(!r.ok)throw Error(v.error??'درخواست تأیید نشد؛ نتیجه را بررسی کنید.');setStatus(v);
  }catch(e){setError(e instanceof Error?e.message:'نتیجه تأیید نشد.');}finally{lock.current=false;setBusy(false);}
 }
 if(!enabled&&!pending&&!error)return null;
 return <section className="card" dir="rtl"><h4>بازیابی امن اطلاعات</h4><p>زمان پشتیبان انتخاب‌شده: <span dir="ltr">{backupDate}</span></p>
  {!pending&&<button type="button" disabled={!enabled||busy} onClick={()=>void send(false)}>بررسی کامل با بازیابی در محیط جداگانه</button>}
  {status&&<p role="status">{labels[status.stage]??'در حال بررسی ایمنی و سلامت فایل…'}</p>}
  {status?.state==='AwaitingConfirmation'&&<><p role="alert">تراکنش‌ها و تغییرات ثبت‌شده پس از زمان این پشتیبان ممکن است از دیتابیس جاری حذف شوند. ابتدا از وضعیت فعلی پشتیبان محافظت‌شده و تأییدشده تهیه می‌شود. شماره‌های قبلاً مصرف‌شده محفوظ می‌مانند.</p>
   {status.canConfirm?<><label>برای تأیید، واژهٔ «بازیابی» را بنویسید<input value={confirmation} disabled={busy} onChange={e=>setConfirmation(e.target.value)}/></label><button type="button" disabled={busy||confirmation!=='بازیابی'} onClick={()=>void send(true)}>تأیید نهایی و بازیابی اطلاعات</button></>:<p>بازیابی نهایی در این نشست فعال نیست.</p>}</>}
  {status?.error==='MaintenanceHeld'&&<p role="alert">برنامه برای حفاظت از اطلاعات در حالت نگه‌داری مانده است؛ مسئول سیستم باید نتیجه و امکان بازگشت امن را بررسی کند. درخواست تازه نفرستید.</p>}
  {status?.state==='Complete'&&status.reconciled===false&&<p role="alert">صدور فاکتور جدید تا تطبیق مطمئن شماره‌های قبلی مسدود است.</p>}
  {['Complete','RolledBack'].includes(status?.state??'')&&<button type="button" onClick={()=>window.location.reload()}>بازکردن دوبارهٔ برنامه</button>}
  {error&&<p role="alert">{error}</p>}
 </section>;
}
