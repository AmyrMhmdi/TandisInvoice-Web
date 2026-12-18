import {useEffect,useRef,useState} from 'react';
import type {DraftEditor} from './draftPersistence';
import {invoiceActionExplanation} from './invoiceActionExplanation';

type State={id:string;invoiceRevision:string;invoiceStatus:'Draft'|'Issued'|'Cancelled';revision:string;status:string;original:string;everReported:boolean;canChange:boolean;reason:string;localStatus?:string|null};
type View={scope:string;actor:string;writesEnabled:boolean;state:State};
type Pending={actor:string;key:string;body:string;invoiceRevision:string};
export const taxStatuses=['اعلام شده','اعلام نشده'] as const;
export const localTaxStatusLabels:Record<string,string>={'اعلام شده':'ارسال شده','اعلام نشده':'ارسال نشده'};
const integer=(v:unknown)=>typeof v==='string'&&/^\d+$/.test(v);
export function validInvoiceTaxStatus(v:unknown,actor:string,id:string,revision:string):v is View{
 const x=v as View|null,s=x?.state;
 return !!x&&x.scope==='local-sql-sandbox'&&x.actor===actor&&typeof x.writesEnabled==='boolean'&&!!s&&s.id===id&&s.invoiceRevision===revision&&integer(s.id)&&integer(s.invoiceRevision)&&integer(s.revision)&&['Draft','Issued','Cancelled'].includes(s.invoiceStatus)&&['status','original','reason'].every(k=>typeof s[k as keyof State]==='string')&&(s.localStatus===undefined||s.localStatus===null||['ارسال شده','ارسال نشده'].includes(s.localStatus))&&typeof s.canChange==='boolean'&&typeof s.everReported==='boolean';
}
export function invoiceTaxStatusBody(state:State,status:string){
 if(!taxStatuses.some(v=>v===status))throw new Error('وضعیت دستی معتبر نیست.');
 return {revision:state.revision,change:{kind:'Application',id:state.id,original:state.original,status,confirmed:true}};
}
export function parsePendingTaxStatus(raw:string,actor:string):Pending{
 const p=JSON.parse(raw) as Pending,b=JSON.parse(p.body);
 if(p.actor!==actor||!integer(p.invoiceRevision)||!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(p.key)||!integer(b.revision)||b.change?.kind!=='Application'||!integer(b.change.id)||typeof b.change.original!=='string'||!taxStatuses.includes(b.change.status)||b.change.confirmed!==true)throw new Error('درخواست معلق وضعیت مؤدیان معتبر نیست؛ کلید را حفظ کنید.');
 return p;
}
export function postInvoiceTaxStatus(p:Pending){
 const id=JSON.parse(p.body).change.id as unknown;
 if(typeof id!=='string'||!integer(id))throw Error('شناسهٔ درخواست وضعیت معتبر نیست؛ درخواست حفظ شد.');
 return fetch(`/api/sandbox/invoices/${encodeURIComponent(id)}/tax-status`,{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':p.key},body:p.body});
}
export async function readInvoiceTaxStatus(actor:string,id:string,revision:string,signal?:AbortSignal):Promise<View>{
 const r=await fetch(`/api/sandbox/invoices/${encodeURIComponent(id)}/tax-status?revision=${encodeURIComponent(revision)}`,{credentials:'same-origin',cache:'no-store',signal});
 const v=await r.json();if(!r.ok||!validInvoiceTaxStatus(v,actor,id,revision))throw new Error(v.error??'وضعیت مؤدیان خوانده نشد؛ فاکتور را دوباره باز کنید.');return v;
}
export function InvoiceTaxStatusSummary({state}:{state:State}){
 return <><p>وضعیت مؤدیان: <strong>{state.localStatus??state.status}</strong></p><small>ثبت دستی محلی؛ به معنی ارسال یا تأیید سامانهٔ مؤدیان نیست.</small>{state.invoiceStatus==='Issued'&&state.localStatus===null&&state.original&&<p>وضعیت قدیمی بدون تبدیل خودکار نگهداری شده است.</p>}{state.everReported&&<p className="tax-status-history">سابقهٔ ثبت وضعیت محفوظ است.</p>}</>;
}
export function InvoiceTaxStatusAvailability({writesEnabled,canChange,reason,busy}:{writesEnabled:boolean;canChange:boolean;reason:string;busy:boolean}){
 return <>{!writesEnabled&&<p>مجوز ثبت دستی وضعیت مؤدیان برای این اجرا فعال نشده است.</p>}{!canChange&&<p>{invoiceActionExplanation(reason,'وضعیت فعلی فاکتور اجازهٔ تغییر وضعیت مؤدیان را نمی‌دهد.')}</p>}{writesEnabled&&canChange&&busy&&<p>ابتدا عملیات یا ویرایش باز را به پایان برسانید.</p>}</>;
}
export default function InvoiceTaxStatusControls({actor,loaded,busy,onPending,onChanged}:{actor:string;loaded:DraftEditor|null;busy:boolean;onPending:(v:boolean)=>void;onChanged:()=>void}){
 const [view,setView]=useState<View|null>(null),[pending,setPending]=useState<Pending|null>(null),[working,setWorking]=useState(false),[broken,setBroken]=useState(false),[message,setMessage]=useState(''),[error,setError]=useState(''),[reload,setReload]=useState(0);
 const lock=useRef(false),storageKey=`tandis.pendingInvoiceTax.${actor}`;
 const targetId=loaded?.document.id??(pending?JSON.parse(pending.body).change.id as string:null),targetRevision=loaded?.document.revision??pending?.invoiceRevision;
 useEffect(()=>{onPending(working||!!pending||broken);return()=>onPending(false);},[working,pending,broken,onPending]);
 useEffect(()=>{
  if(!actor)return;
  try{const raw=localStorage.getItem(`tandis.pendingInvoiceTax.${actor}`);if(raw)setPending(parsePendingTaxStatus(raw,actor));}
  catch(e){setBroken(true);setError(e instanceof Error?e.message:'درخواست معلق قابل خواندن نیست.');}
 },[actor]);
 useEffect(()=>{
  setView(null);setError('');if(!actor||!targetId||!targetRevision)return;const c=new AbortController();
  void readInvoiceTaxStatus(actor,targetId,targetRevision,c.signal).then(v=>{if(!c.signal.aborted)setView(v);}).catch(e=>{if(!c.signal.aborted)setError(e instanceof Error?e.message:'وضعیت خوانده نشد.');});
  return()=>c.abort();
 },[actor,targetId,targetRevision,loaded?.document.status,reload]);
 async function save(status?:string,retry?:Pending){
  if(busy||lock.current||broken||!actor||(!retry&&(!loaded||!view||!view.writesEnabled||!view.state.canChange||pending||!status)))return;
  lock.current=true;setWorking(true);setError('');setMessage('');let p=retry;
  try{
   if(!p){
    if(!window.confirm(`وضعیت محلی فاکتور ${String(loaded?.document.invoiceNumber??view!.state.id)} از «${view!.state.localStatus??view!.state.status}» به «${localTaxStatusLabels[status!]??status}» تغییر کند؟\nاین فقط ثبت دستی است؛ ارسال به سامانه انجام نمی‌شود و سابقه محفوظ می‌ماند.`))return;
    p={actor,key:crypto.randomUUID(),invoiceRevision:loaded!.document.revision,body:JSON.stringify(invoiceTaxStatusBody(view!.state,status!))};localStorage.setItem(storageKey,JSON.stringify(p));setPending(p);
   }
   if(p.actor!==actor)throw new Error('هویت درخواست تغییر کرده است؛ کلید را حفظ کنید.');
   const savedId=JSON.parse(p.body).change.id as string;
   const r=await postInvoiceTaxStatus(p);
   const result=await r.json();
   if(!r.ok){if(r.status===400||(r.status===409&&result.code==='stale')){localStorage.removeItem(storageKey);setPending(null);setReload(n=>n+1);}throw new Error(result.error??'نتیجه نامشخص است؛ فقط همان درخواست را بازیابی کنید.');}
   if(!integer(result.revision))throw new Error('پاسخ ثبت معتبر نیست؛ درخواست حفظ شد.');
   // A valid committed response resolves the write, even if a concurrent edit
   // makes the subsequent read stale. Do not trap a known success in replay.
   localStorage.removeItem(storageKey);setPending(null);setMessage('ثبت توسط سرور تأیید شد؛ در حال بازخوانی وضعیت…');onChanged();
   // Confirm the current persisted status on a fresh GET; never fabricate local success.
   const fresh=await readInvoiceTaxStatus(actor,savedId,p.invoiceRevision);if(savedId===targetId)setView(fresh);setMessage('ثبت تأیید شد؛ وضعیت فعلی دوباره خوانده شد.');
  }catch(e){setError(e instanceof Error?e.message:'ثبت انجام نشد؛ تکرار خودکار وجود ندارد.');}
  finally{lock.current=false;setWorking(false);}
 }
 if(!actor||(!loaded&&!pending&&!broken&&!message))return null;
 const current=view?.state.id===targetId&&view.state.invoiceRevision===targetRevision?view:null;
 return <section className="invoice-tax-status" aria-label="وضعیت مؤدیان">
  {current?<InvoiceTaxStatusSummary state={current.state}/>:!error&&<p role="status">در حال خواندن وضعیت مؤدیان…</p>}
  {loaded&&current?.state.invoiceStatus==='Issued'&&<div className="customer-toolbar">{taxStatuses.map(status=><button type="button" key={status} disabled={busy||working||!!pending||broken||!current.writesEnabled||!current.state.canChange} onClick={()=>void save(status)}>{localTaxStatusLabels[status]}</button>)}</div>}
  {current&&<InvoiceTaxStatusAvailability writesEnabled={current.writesEnabled} canChange={current.state.canChange} reason={current.state.reason} busy={busy}/>}
  <button type="button" disabled={busy||working||!!pending||broken} onClick={()=>setReload(n=>n+1)}>بازخوانی وضعیت</button>
  {message&&<p role="status">{message}</p>}{error&&<p role="alert">{invoiceActionExplanation(error,'وضعیت مؤدیان دریافت یا ثبت نشد؛ درخواست قبلی را حفظ کنید.')}</p>}
  {broken&&<p role="alert">درخواست معلق وضعیت مؤدیان قابل خواندن نیست؛ کلید را حذف یا جایگزین نکنید.</p>}
  {pending&&<p role="alert">درخواست معلق وضعیت مؤدیان؛ کلید جدید نسازید. <button type="button" disabled={busy||working||broken||!current?.writesEnabled} onClick={()=>void save(undefined,pending)}>بازیابی همان درخواست</button></p>}
 </section>;
}
