import {useEffect,useRef,useState} from 'react';
import {readDraft} from './draftPersistence';
import type {DraftDocument,DraftEditor,PendingDraft} from './draftPersistence';
import {invoiceActionExplanation} from './invoiceActionExplanation';
import {archiveActionLabel,archiveLocalDate} from './historyPresentation';

type Operation='Cancel'|'Replace'|'Correct';
type Capability={enabled:boolean;reason:string};
type ArchiveEntry={action:string;actor:string;reason:string;at:string;[key:string]:unknown};
type Capabilities={id:string;revision:string;cancel:Capability;replace:Capability;correct:Capability;backupReady:boolean;backupBlocker:string;historyAvailable:boolean};
const titles={Cancel:'ابطال فاکتور',Replace:'ساخت پیش‌نویس جایگزین',Correct:'اصلاح فاکتور (ویرایش)'};
export const lifecycleOperations=(status:string):Operation[]=>status==='Issued'?['Correct','Cancel']:status==='Cancelled'?['Replace']:[];
export const validCorrectionReason=(reason:string)=>Array.from(reason).some(c=>c>='\u0600'&&c<='\u06ff'&&/\p{L}/u.test(c));
export const correctionLocalWarning='اصلاح فقط محلی است؛ وضعیت مؤدیان تغییر نمی‌کند. اگر فاکتور «ارسال شده» است، اصلاح اطلاعات بیرونی باید جداگانه پیگیری شود.';
export function CorrectionLocalNotice(){return <p role="alert">{correctionLocalWarning}</p>;}
export function lifecycleBody(operation:Operation,loaded:DraftEditor,reason:string,proposal:DraftDocument|null){
  return {operation,id:loaded.document.id,revision:loaded.document.revision,reason,confirmed:true,proposal:operation==='Correct'?proposal:null};
}
export function InvoiceLifecycleRecovery({pending,broken,disabled,onRetry}:{pending:PendingDraft|null;broken:boolean;disabled:boolean;onRetry:()=>void}){
 if(broken)return <p role="alert">درخواست قبلی قابل خواندن نیست؛ برای بررسی پشتیبانی، اطلاعات آن را حفظ کنید.</p>;
 if(!pending)return null;
 return <p role="alert">نتیجهٔ درخواست قبلی مشخص نیست. <button type="button" disabled={disabled} onClick={onRetry}>بازیابی همان درخواست</button></p>;
}
export default function InvoiceLifecycleControls({actor,loaded,busy,correcting,proposal,newFinalRials,onBeginCorrection,onDiscardCorrection,onPending,onCommitted,onPrintArchive,refreshVersion=0}:{
 actor:string;loaded:DraftEditor|null;busy:boolean;correcting:boolean;proposal:DraftDocument|null;newFinalRials:string|null;
 onBeginCorrection:()=>void;onDiscardCorrection:()=>void;onPending:(value:boolean)=>void;onCommitted:(value:DraftEditor)=>void;onPrintArchive?:(index:number)=>void;refreshVersion?:number;
}){
 const [cap,setCap]=useState<Capabilities|null>(null),[message,setMessage]=useState(''),[mode,setMode]=useState<Operation|null>(null);
 const [reason,setReason]=useState(''),[working,setWorking]=useState(false),[pending,setPending]=useState<PendingDraft|null>(null),[broken,setBroken]=useState(false);
 const [history,setHistory]=useState<ArchiveEntry[]|null>(null),[historyLoading,setHistoryLoading]=useState(false);const lock=useRef(false),currentId=useRef(loaded?.document.id);currentId.current=loaded?.document.id;
 const storageKey=`tandis.pendingLifecycle.${actor}`;
 useEffect(()=>{onPending(working||!!pending||broken);return()=>onPending(false);},[working,pending,broken,onPending]);
 useEffect(()=>{
  if(!actor)return;
  try{
   const raw=localStorage.getItem(`tandis.pendingLifecycle.${actor}`);
   if(raw){const value=JSON.parse(raw) as PendingDraft;const body=JSON.parse(value.body);
    if(value.actor!==actor||!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value.key)||!['Cancel','Replace','Correct'].includes(body.operation)||typeof body.id!=='string'||typeof body.revision!=='string')throw new Error();
    setPending(value);
   }
  }catch{setBroken(true);setMessage('درخواست قبلی عملیات فاکتور معتبر نیست؛ اطلاعات آن را حذف یا جایگزین نکنید.');}
 },[actor]);
 useEffect(()=>{
  setCap(null);setHistory(null);
  if(!actor||!loaded)return;
  const c=new AbortController();
  void fetch(`/api/sandbox/invoices/${encodeURIComponent(loaded.document.id)}/lifecycle`,{credentials:'same-origin',cache:'no-store',signal:c.signal})
   .then(async r=>{const value=await r.json();if(!r.ok)throw new Error(value.error??'پیش‌نیازهای lifecycle خوانده نشد.');
    if(value.id!==loaded.document.id||value.revision!==loaded.document.revision||!['cancel','replace','correct'].every(k=>typeof value[k]?.enabled==='boolean'&&typeof value[k]?.reason==='string'))throw new Error('نسخهٔ قابلیت‌ها معتبر نیست؛ فاکتور را دوباره باز کنید.');
    if(!c.signal.aborted)setCap(value);
   }).catch(e=>{if(!c.signal.aborted)setMessage(invoiceActionExplanation(e instanceof Error?e.message:undefined,'بررسی مجوز عملیات ممکن نشد؛ دوباره فاکتور را باز کنید.'));});
  return()=>c.abort();
 },[actor,loaded?.document.id,loaded?.document.revision,loaded?.document.status,refreshVersion]);
 const currentCap=cap?.id===loaded?.document.id&&cap?.revision===loaded?.document.revision?cap:null;
 function capability(op:Operation){return op==='Cancel'?currentCap?.cancel:op==='Replace'?currentCap?.replace:currentCap?.correct;}
 async function execute(retry?:PendingDraft){
  if(!actor||busy||lock.current||broken||(!retry&&(!loaded||!mode||pending)))return;
  if(!retry&&!capability(mode!)?.enabled)return;
  if(!retry&&mode==='Correct'&&!validCorrectionReason(reason)){setMessage('علت اصلاح را به فارسی وارد کنید.');return;}
  if(!retry&&mode==='Correct'&&(!proposal||newFinalRials===null)){setMessage('ابتدا خطاهای Core را اصلاح کنید.');return;}
  const oldFinal=(loaded?.document.totals as {final?:string}|undefined)?.final??'—';
  if(!retry&&!window.confirm(`${titles[mode!]} — فاکتور ${String(loaded!.document.invoiceNumber??loaded!.document.id)}؟\n${mode==='Correct'?`مبلغ قبلی: ${oldFinal} ریال — مبلغ جدید: ${newFinalRials} ریال\n`:''}علت: ${reason}\nشمارهٔ قبلی محفوظ است؛ تاریخچه حذف نمی‌شود.${mode==='Correct'?'\nیادداشت مشتری دقیقاً مطابق متن ویرایش‌شده ذخیره و چاپ می‌شود؛ علت داخلی فقط در تاریخچه می‌ماند. متن یادداشت قدیمی را بررسی کنید؛ حذف خودکار انجام نمی‌شود.\n'+correctionLocalWarning:''}`))return;
  lock.current=true;setWorking(true);setMessage('');let operation=retry;
  try{
   if(!operation){operation={actor,key:crypto.randomUUID(),body:JSON.stringify(lifecycleBody(mode!,loaded!,reason,proposal))};
    localStorage.setItem(storageKey,JSON.stringify(operation));setPending(operation);}
   if(operation.actor!==actor)throw new Error('هویت درخواست تغییر کرده است؛ هیچ درخواست تازه‌ای نفرستید.');
   const r=await fetch('/api/sandbox/invoices/lifecycle',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
   const value=await r.json() as DraftEditor&{code?:string;error?:string};
   if(!r.ok){
    if(r.status===400||(r.status===409&&value.code==='revision_conflict')){localStorage.removeItem(storageKey);setPending(null);}
    throw new Error(value.error??'نتیجه نامشخص است؛ فقط همان کلید و محتوا را دستی بازیابی کنید.');
   }
   if(!value.document||typeof value.document.id!=='string')throw new Error('پاسخ معتبر نیست؛ کلید نگه داشته شد.');
   const fresh=await readDraft(value.document.id);
   onCommitted(fresh);localStorage.removeItem(storageKey);setPending(null);setMode(null);setReason('');setMessage('عملیات تأیید و نسخهٔ فعلی دوباره باز شد.');
  }catch(e){setMessage(invoiceActionExplanation(e instanceof Error?e.message:undefined,'نتیجه مشخص نیست؛ همان درخواست را حفظ کنید. تکرار خودکار انجام نشد.'));}
  finally{lock.current=false;setWorking(false);}
 }
 async function readHistory(){
  if(!loaded||!cap?.historyAvailable||lock.current||historyLoading)return;
  if(history!==null){setHistory(null);return;}
  setHistoryLoading(true);
  try{const r=await fetch(`/api/sandbox/invoices/${encodeURIComponent(loaded.document.id)}/lifecycle-history`,{credentials:'same-origin',cache:'no-store'});
   const value=await r.json();if(!r.ok||!Array.isArray(value.history)||value.history.some((h:ArchiveEntry)=>!h||['action','actor','reason','at'].some(k=>typeof h[k]!=='string')))throw new Error(value.error??'تاریخچهٔ تأییدشده خوانده نشد.');if(value.id===currentId.current)setHistory(value.history);
  }catch(e){setMessage(invoiceActionExplanation(e instanceof Error?e.message:undefined,'تاریخچه خوانده نشد.'));}
  finally{setHistoryLoading(false);}
 }
 const recovery=<InvoiceLifecycleRecovery pending={pending} broken={broken} disabled={busy||working||broken} onRetry={()=>void execute(pending??undefined)}/>;
 // A retained request blocks opening another invoice. Keep its exact-key recovery
 // available even after refresh, before any invoice has been loaded.
 if(!loaded)return pending||broken?<section className="customer-details" aria-label="بازیابی عملیات فاکتور">{recovery}{message&&<p role="alert">{message}</p>}</section>:null;
 return <section className="customer-details" aria-labelledby="invoice-lifecycle-heading">
  <h3 id="invoice-lifecycle-heading">اقدامات و تاریخچهٔ فاکتور</h3>
  <div className="customer-toolbar">{lifecycleOperations(loaded.document.status).map(op=><button key={op} type="button" className={op==='Cancel'?'invoice-cancel-action':undefined} disabled={busy||working||!!pending||broken||!!mode||!capability(op)?.enabled}
   title={capability(op)?.enabled?undefined:invoiceActionExplanation(capability(op)?.reason)} onClick={()=>{setMode(op);setReason('');setMessage('');if(op==='Correct')onBeginCorrection();}}>{titles[op]}</button>)}
   <button type="button" aria-expanded={history!==null} disabled={!cap?.historyAvailable||busy||working||historyLoading} onClick={()=>void readHistory()}>{historyLoading?'در حال خواندن تاریخچه…':history!==null?'بستن تاریخچه':'تاریخچهٔ آرشیوشده'}</button>
  </div>
  {currentCap&&<ul>{lifecycleOperations(loaded.document.status).filter(op=>!capability(op)?.enabled).map(op=><li key={op}>{titles[op]}: {invoiceActionExplanation(capability(op)?.reason||(op==='Correct'&&!currentCap.backupReady?currentCap.backupBlocker:undefined))}</li>)}</ul>}
  {mode&&<div><h4>{titles[mode]}</h4>{mode!=='Replace'&&<label>{mode==='Correct'?'علت داخلی اصلاح به فارسی — فقط در تاریخچه ثبت می‌شود':'علت اجباری'}<textarea value={reason} disabled={working||!!pending} onChange={e=>setReason(e.target.value)}/></label>}
   {correcting&&<p>شمارهٔ اصلی حفظ می‌شود. بانک، فروشنده و نرخ مالیات در مسیر فعلی قابل تغییر نیستند؛ سایر مبالغ دوباره محاسبه می‌شوند.</p>}
   {correcting&&<CorrectionLocalNotice/>}
   <div className="customer-toolbar"><button type="button" disabled={busy||working||!!pending||(mode!=='Replace'&&!reason.trim())||(mode==='Correct'&&(!validCorrectionReason(reason)||!proposal||newFinalRials===null))} onClick={()=>void execute()}>ثبت با تأیید صریح</button>
    <button type="button" disabled={working||!!pending} onClick={()=>{if(mode==='Correct')onDiscardCorrection();setMode(null);setReason('');}}>انصراف</button></div></div>}
  {message&&<p role="alert">{message}</p>}
  {recovery}
  {history&&<section><h4>نسخه‌های پیشین — فقط خواندنی</h4>{history.length===0&&<p>نسخهٔ بایگانی‌شده‌ای وجود ندارد.</p>}{history.map((entry,index)=><article key={index}><p>{archiveActionLabel(entry.action)} — {archiveLocalDate(entry.at)} — {entry.actor}</p><p>{entry.reason}</p>{onPrintArchive&&<button type="button" disabled={busy||working} onClick={()=>onPrintArchive(index)}>چاپ / PDF نسخهٔ پیشین</button>}</article>)}<details><summary>دسترسی فنی به شواهد بایگانی</summary><a href={`/api/sandbox/invoices/${encodeURIComponent(loaded.document.id)}/lifecycle-history`} target="_blank" rel="noopener noreferrer">مشاهدهٔ شواهد از مسیر احراز هویت‌شده</a></details></section>}
 </section>;
}
