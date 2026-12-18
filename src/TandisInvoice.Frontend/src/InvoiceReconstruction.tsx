import {useEffect,useRef,useState} from 'react';
import type {DraftEditor} from './draftPersistence';
import {readDraft} from './draftPersistence';
type Pending={actor:string;key:string;body:string};
export default function InvoiceReconstruction({mode,actor,loaded,dirty,busy,setBusy,onPending,onDone}:{mode:boolean;actor:string;loaded:DraftEditor|null;dirty:boolean;busy:boolean;setBusy:(v:boolean)=>void;onPending:(v:boolean)=>void;onDone:(v:DraftEditor)=>void}){
 const [enabled,setEnabled]=useState(false),[numbers,setNumbers]=useState<{number:string;date:string|null;status:string|null;parent:string|null}[]>([]),[number,setNumber]=useState(''),[tax,setTax]=useState(''),[evidence,setEvidence]=useState(''),[pending,setPending]=useState<Pending|null>(null),[error,setError]=useState(''),[rejected,setRejected]=useState(false);
 const lock=useRef(false),storage='tandis.reconstruction.'+actor;
 useEffect(()=>{if(!actor)return;let alive=true;
  try{const raw=localStorage.getItem(storage);if(raw){const p=JSON.parse(raw);if(p.actor!==actor||!/^[-0-9a-f]{36}$/i.test(p.key)||typeof p.body!=='string')throw Error('درخواست بازسازی قبلی معتبر نیست؛ مسئول سیستم بررسی کند.');setPending(p);onPending(true);}}
  catch(e){setError(e instanceof Error?e.message:'درخواست قبلی خوانده نشد.');onPending(true);}
  void fetch('/api/sandbox/reconstruction',{credentials:'same-origin',cache:'no-store'}).then(async r=>{const v=await r.json();if(!alive)return;if(!r.ok)throw Error(v.error??'دفتر رزرو خوانده نشد.');setEnabled(v.enabled===true&&v.state?.Reconciled===true);if(v.enabled)setNumbers((v.missing??[]).map((n:{Number:string;OriginalDate:string|null;OriginalStatus:string|null;ParentNumber?:string|null})=>({number:n.Number,date:n.OriginalDate,status:n.OriginalStatus,parent:n.ParentNumber??null})));}).catch(e=>{if(alive)setError(e instanceof Error?e.message:'دفتر رزرو خوانده نشد.');});return()=>{alive=false;};
 },[actor,storage,onPending,mode]);
 async function reconstruct(retry?:Pending){
  if(lock.current||busy||!actor||!retry&&(!mode||!enabled||!loaded||dirty||loaded.document.status!=='Draft'||!number||!tax||!evidence.trim()||pending))return;
  lock.current=true;setBusy(true);setError('');setRejected(false);
  try{
   let p=retry;
   if(!p){if(!window.confirm(`بازسازی فاکتور شمارهٔ ${number} با تاریخ، خریدار، اقلام و مبالغ پیش‌نویس ذخیره‌شده تأیید می‌شود؟ اطلاعات را با نسخهٔ چاپی یا PDF/Excel تطبیق دهید. وضعیت انتخاب‌شده فقط ثبت محلی است و ارسال به سامانه انجام نمی‌شود.`))return;
    p={actor,key:crypto.randomUUID(),body:JSON.stringify({id:loaded!.document.id,revision:loaded!.document.revision,number,taxStatus:tax,evidence:evidence.trim()})};localStorage.setItem(storage,JSON.stringify(p));setPending(p);onPending(true);
   }
   const r=await fetch('/api/sandbox/reconstruction',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Content-Type':'application/json','Idempotency-Key':p.key},body:p.body});const v=await r.json();if(!r.ok){setRejected(v.code==='reconstruction_rejected');throw Error(v.error??'نتیجه نامشخص است؛ همان درخواست را بررسی کنید.');}
   if(!v.document||!['Issued','Cancelled'].includes(v.document.status))throw Error('پاسخ بازسازی معتبر نیست؛ کلید حفظ شد.');
   const fresh=await readDraft(v.document.id);onDone(fresh);localStorage.removeItem(storage);setPending(null);onPending(false);setNumbers(n=>n.filter(x=>x.number!==number));setNumber('');setEvidence('');setTax('');
  }catch(e){setError(e instanceof Error?e.message:'بازسازی تأیید نشد؛ درخواست حفظ شد.');}finally{lock.current=false;setBusy(false);}
 }
 if(!mode&&!pending)return error?<p role="alert">{error}</p>:null;
 if((!enabled||numbers.length===0)&&!pending&&!error)return null;
 return <details className="card" dir="rtl" open><summary>بازسازی فاکتور مفقود پس از بازیابی</summary><p>ابتدا اطلاعات نسخهٔ اصلی را در همین فرم وارد و پیش‌نویس را ذخیره کنید. این شماره‌ها برای صدور معمولی آزاد نیستند. برای فاکتور جایگزین، ابتدا اصل باطل‌شده را بازسازی کنید و از همان مسیر معمول ساخت پیش‌نویس جایگزین استفاده کنید.</p>
  <label>شمارهٔ رزروشده<select value={number} disabled={busy||!!pending} onChange={e=>setNumber(e.target.value)}><option value="">انتخاب کنید</option>{numbers.map(n=><option key={n.number} value={n.number}>{n.number}{n.date?' — '+n.date:''}{n.status==='Cancelled'?' — باطل‌شده':''}{n.parent?' — جایگزین '+n.parent:''}</option>)}</select></label>
  <label>وضعیت ثبت در سامانهٔ مالیاتی<select value={tax} disabled={busy||!!pending} onChange={e=>setTax(e.target.value)}><option value="">صریحاً انتخاب کنید</option><option value="اعلام نشده">ارسال نشده</option><option value="اعلام شده">ارسال شده</option></select></label>
  <label>مرجع مدرک اصلی<input value={evidence} maxLength={1000} disabled={busy||!!pending} onChange={e=>setEvidence(e.target.value)} placeholder="مثلاً نسخهٔ چاپی یا نام فایل PDF/Excel"/></label>
  <button type="button" disabled={busy||!mode||!enabled||!loaded||dirty||loaded.document.status!=='Draft'||!number||!tax||!evidence.trim()||!!pending} onClick={()=>void reconstruct()}>تأیید و ثبت بازسازی</button>
  {pending&&<button type="button" disabled={busy} onClick={()=>void reconstruct(pending)}>بررسی نتیجه با همان درخواست بازسازی</button>}
  {pending&&rejected&&<button type="button" disabled={busy} onClick={()=>{try{const archived=storage+'.rejected.'+pending.key,body=JSON.stringify(pending);localStorage.setItem(archived,body);if(localStorage.getItem(archived)!==body)throw Error('ثبت سابقه انجام نشد.');localStorage.removeItem(storage);setPending(null);onPending(false);setRejected(false);setError('درخواست ردشده محفوظ ماند؛ پیش‌نویس را اصلاح و دوباره ذخیره کنید.');}catch(e){setError(e instanceof Error?e.message:'درخواست قبلی حفظ شد.');}}}>بازگشت به ویرایش پس از رد قطعی</button>}
  {error&&<p role="alert">{error}</p>}
 </details>;
}

export function ordinaryIssuanceVisible(reconstructionMode:boolean,correcting:boolean){return !reconstructionMode&&!correcting;}
export function ReconstructionEntryView({eligible,unresolved,busy,onOpen}:{eligible:boolean;unresolved:boolean;busy:boolean;onOpen:()=>void}){
 if(!eligible&&!unresolved)return null;
 return <section className="backup-section"><h2>بازسازی فاکتور مفقود</h2><p>اطلاعات نسخهٔ چاپی یا PDF/Excel را در فرم موجود وارد کنید. شماره‌های رزروشده برای صدور معمولی آزاد نیستند.</p>
  <button type="button" disabled={busy} onClick={onOpen}>{unresolved?'ادامه و بررسی درخواست بازسازی قبلی':'بازکردن فرم بازسازی'}</button>
 </section>;
}
export function ReconstructionEntry({actor,busy,onOpen}:{actor:string;busy:boolean;onOpen:(id:string|null)=>void}){
 const [eligible,setEligible]=useState(false),[unresolved,setUnresolved]=useState(false),[draftId,setDraftId]=useState<string|null>(null),[error,setError]=useState('');
 useEffect(()=>{
  const controller=new AbortController();let generation=0;
  async function refresh(){
   const current=++generation;setError('');setEligible(false);setDraftId(null);
   try{
    const raw=localStorage.getItem('tandis.reconstruction.'+actor);setUnresolved(raw!==null);
    if(raw){try{const p=JSON.parse(raw),body=JSON.parse(p.body);if(p.actor===actor&&typeof body.id==='string'&&/^[1-9][0-9]*$/.test(body.id))setDraftId(body.id);}catch{/* Preserve unresolved requests for the existing guarded retry controls. */}}
   }catch{setUnresolved(true);setError('درخواست قبلی قابل خواندن نیست؛ مسئول سیستم بررسی کند.');}
   try{
    const response=await fetch('/api/sandbox/reconstruction',{credentials:'same-origin',cache:'no-store',signal:controller.signal}),value=await response.json();
    if(controller.signal.aborted||current!==generation)return;
    if(!response.ok)throw Error(value.error??'دفتر رزرو خوانده نشد.');
    setEligible(value.enabled===true&&value.state?.Reconciled===true&&Array.isArray(value.missing)&&value.missing.length>0);
   }catch(e){if(!controller.signal.aborted&&current===generation)setError(e instanceof Error?e.message:'دفتر رزرو خوانده نشد.');}
  }
  void refresh();const focus=()=>{void refresh();};window.addEventListener('focus',focus);window.addEventListener('storage',focus);
  return()=>{controller.abort();window.removeEventListener('focus',focus);window.removeEventListener('storage',focus);};
 },[actor]);
 return <><ReconstructionEntryView eligible={eligible} unresolved={unresolved} busy={busy} onOpen={()=>onOpen(draftId)}/>{error&&<p role="alert">{error}</p>}</>;
}
