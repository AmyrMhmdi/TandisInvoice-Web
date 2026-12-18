import {useEffect,useRef,useState} from 'react';

type State={next:string|null;revision:string;maximumUsed:string|null;automaticNumber:string|null;notice:string};
type View={scope:string;actor:string;writesEnabled:boolean;state:State};
type Pending={actor:string;key:string;body:string};
const optionalNumber=(v:unknown)=>v===null||(typeof v==='string'&&/^[0-9]+$/.test(v));
export function isNumberingState(v:unknown):v is State{
 if(!v||typeof v!=='object')return false;const s=v as Record<string,unknown>;
 return optionalNumber(s.next)&&typeof s.revision==='string'&&/^[0-9]+$/.test(s.revision)&&optionalNumber(s.maximumUsed)&&optionalNumber(s.automaticNumber)&&typeof s.notice==='string';
}
export function numberingBody(state:State,nextText:string){return {originalNext:state.next,originalRevision:state.revision,nextText};}
export async function readAutomaticInvoiceNumber(actor:string,signal?:AbortSignal):Promise<string|null>{
 const r=await fetch('/api/sandbox/invoice-numbering',{credentials:'same-origin',cache:'no-store',signal});
 const v=await r.json() as View&{error?:string};
 if(!r.ok||v.scope!=='local-sql-sandbox'||v.actor!==actor||!isNumberingState(v.state))throw new Error(v.error??'خواندن شمارهٔ پیشنهادی ممکن نشد.');
 return v.state.automaticNumber;
}
export default function InvoiceNumbering({actor,fallbackNext,blocked=false,onBlocked,onSaved}:{actor:string;fallbackNext:string|null;blocked?:boolean;onBlocked:(v:boolean)=>void;onSaved:()=>void}){
 const [view,setView]=useState<View|null>(null),[text,setText]=useState<string|null>(null),[busy,setBusy]=useState(false),[pending,setPending]=useState<Pending|null>(null);
 const [error,setError]=useState(''),[feedback,setFeedback]=useState(''),[broken,setBroken]=useState(false),[reload,setReload]=useState(0);
 const lock=useRef(false);const storageKey=`tandis.pendingNumbering.${actor}`;
 const ownBlocked=busy||text!==null||!!pending||broken;
 useEffect(()=>{onBlocked(ownBlocked);return()=>onBlocked(false);},[ownBlocked,onBlocked]);
 useEffect(()=>{
  if(!actor)return;
  try{const raw=localStorage.getItem(`tandis.pendingNumbering.${actor}`);if(raw){const p=JSON.parse(raw) as Pending;const b=JSON.parse(p.body);
   if(p.actor!==actor||!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(p.key)||!optionalNumber(b.originalNext)||typeof b.originalRevision!=='string'||!/^\d+$/.test(b.originalRevision)||typeof b.nextText!=='string')throw new Error();setPending(p);
  }}catch{setBroken(true);setError('درخواست شماره‌گذاری معلق نامعتبر است؛ حذف یا با کلید تازه جایگزین نشود.');}
 },[actor]);
 useEffect(()=>{
  const c=new AbortController();
  void fetch('/api/sandbox/invoice-numbering',{credentials:'same-origin',cache:'no-store',signal:c.signal}).then(async r=>{
   const v=await r.json() as View&{error?:string};if(!r.ok||v.scope!=='local-sql-sandbox'||v.actor!==actor||!isNumberingState(v.state))throw new Error(v.error??'پاسخ شماره‌گذاری معتبر نیست.');
   if(!c.signal.aborted){setView(v);setError('');}
  }).catch(e=>{if(!c.signal.aborted){setView(null);setError(e instanceof Error?e.message:'خواندن شماره‌گذاری ممکن نشد.');}});
  return()=>c.abort();
 },[actor,reload]);
 async function operate(save:boolean,retry?:Pending){
  if(lock.current||blocked||broken||!view||(!retry&&text===null)||(!retry&&pending)||(save&&!view.writesEnabled))return;
  lock.current=true;setBusy(true);setError('');setFeedback('');
  try{
   let p=retry;
   const body=p?.body??JSON.stringify(numberingBody(view.state,text!));
   if(!p){
    const r=await fetch('/api/sandbox/invoice-numbering/validate',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body});
    const v=await r.json() as {state?:State;error?:string};if(!r.ok||!isNumberingState(v.state))throw new Error(v.error??'بررسی شماره انجام نشد.');
    if(!save){setFeedback(`شمارهٔ پیشنهادی: ${v.state.next??'خالی — توقف صدور'}؛ ${v.state.notice}`);return;}
    if(!window.confirm(v.state.next===null?'شمارهٔ بعدی خالی شود؟ صدور خودکار و دستی متوقف می‌شود. شماره‌ها و سوابق قبلی تغییر نمی‌کنند.':`شمارهٔ بعدی به ${v.state.next} تغییر کند؟ شماره‌ها و سوابق قبلی تغییر نمی‌کنند.`))return;
    p={actor,key:crypto.randomUUID(),body};localStorage.setItem(storageKey,JSON.stringify(p));setPending(p);
   }
   if(p.actor!==actor)throw new Error('هویت درخواست تغییر کرده است؛ کلید حفظ شود.');
   const r=await fetch('/api/sandbox/invoice-numbering',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':p.key},body:p.body});
   const v=await r.json() as {code?:string;error?:string;state?:State};
   if(!r.ok){if(r.status===400||(r.status===409&&v.code==='stale')){localStorage.removeItem(storageKey);setPending(null);}throw new Error(v.error??'نتیجه نامشخص است؛ فقط همان کلید و محتوا حفظ شود.');}
   if(!isNumberingState(v.state))throw new Error('پاسخ ذخیره نامعتبر است؛ کلید حفظ شد.');
   const fresh=await fetch('/api/sandbox/invoice-numbering',{credentials:'same-origin',cache:'no-store'});const current=await fresh.json() as View;
   if(!fresh.ok||current.actor!==actor||!isNumberingState(current.state))throw new Error('ذخیره پاسخ داد ولی بازخوانی تأیید نشد؛ همان کلید حفظ شد.');
   setView(current);setText(null);localStorage.removeItem(storageKey);setPending(null);setFeedback('شماره‌گذاری ذخیره و دوباره خوانده شد.');onSaved();
  }catch(e){setError(e instanceof Error?e.message:'شماره ذخیره نشد؛ خودکار تکرار نمی‌شود.');}
  finally{lock.current=false;setBusy(false);}
 }
 return <details className="settings-advanced invoice-numbering-settings" open><summary>شماره‌گذاری فاکتور</summary>
  <label className="numbering-next-field">شماره فاکتور بعدی<input dir="ltr" inputMode="numeric" value={text??(view?view.state.next??'':fallbackNext??'')} disabled={!view||blocked||busy||!!pending||broken} onChange={e=>{setText(e.target.value);setFeedback('');}}/></label>
  <div className="customer-toolbar">
    <button type="button" className="primary" disabled={text===null||!view?.writesEnabled||blocked||busy||!!pending||broken} onClick={()=>void operate(true)}>ذخیره شماره‌گذاری</button>
    {text!==null&&<button type="button" disabled={busy||!!pending} onClick={()=>{setText(null);setError('');setFeedback('');}}>انصراف</button>}
   <button type="button" disabled={blocked||ownBlocked} onClick={()=>setReload(n=>n+1)}>بازخوانی شماره</button>
  </div>
  {!view?.writesEnabled&&<p>ثبت شماره‌گذاری غیرفعال است؛ مجوز مستقل لازم است.</p>}
  {busy&&<p role="status">در حال بررسی شماره‌گذاری…</p>}{error&&<p role="alert">{error}</p>}{feedback&&<p role="status">{feedback}</p>}
  {pending&&<p role="alert">درخواست معلق؛ کلید تازه نسازید. <button type="button" disabled={!view?.writesEnabled||blocked||busy||broken} onClick={()=>void operate(true,pending)}>تکرار همان درخواست</button></p>}
 </details>;
}
