import { useEffect, useRef, useState } from 'react';
import type { DraftEditor, PendingDraft } from './draftPersistence';
import {readDraft} from './draftPersistence';
type PendingIssue=PendingDraft&{path?:'/api/sandbox/invoices/issue'|'/api/sandbox/invoices/submit'};

export function InvoiceIssueControls({ actor, loaded, proposal=null, dirty, busy, setBusy, onPending, onIssued }: {
  actor: string; loaded: DraftEditor | null; dirty: boolean; busy: boolean;
  proposal?:DraftEditor['document']|null;
  setBusy: (value: boolean) => void; onPending: (value: boolean) => void; onIssued: (value: DraftEditor) => void;
}) {
  const [enabled,setEnabled]=useState(false),[pending,setPending]=useState<PendingIssue|null>(null),[message,setMessage]=useState('');
  const operationLock=useRef(false);
  const storageKey=`tandis.pendingIssue.${actor}`;
  useEffect(()=>{
    let active=true;
    if(!actor)return;
    try {
      const text=localStorage.getItem(`tandis.pendingIssue.${actor}`);
      if(text){const value=JSON.parse(text) as PendingIssue;const r=JSON.parse(value.body);
        if(value.actor!==actor || !/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value.key) || !r.confirmedNumber || (value.path==='/api/sandbox/invoices/submit'?!r.document:!r.id||!r.revision)||value.path!==undefined&&!['/api/sandbox/invoices/issue','/api/sandbox/invoices/submit'].includes(value.path))throw new Error();
        setPending(value);onPending(true);}
    } catch {onPending(true);setMessage('درخواست صدور معلق قابل خواندن نیست؛ هیچ درخواست تازه‌ای ارسال نکنید.');}
    void fetch('/api/sandbox/issue/capabilities',{credentials:'same-origin',cache:'no-store'})
      .then(async r=>{if(r.ok&&active)setEnabled((await r.json()).enabled===true);}).catch(()=>{});
    return ()=>{active=false;};
  },[actor,onPending]);
  async function issue(retry?:PendingIssue){
    if(!enabled||operationLock.current||busy||!actor||(!retry&&((!proposal&&(!loaded||dirty))||pending)))return;
    operationLock.current=true;
    setBusy(true);setMessage('');let operation=retry;
    try {
      if(!operation){
        const d=proposal??loaded!.document;
        const r=proposal?await fetch('/api/sandbox/invoices/submit-preview',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify({document:d,confirmedNumber:''})}):await fetch(`/api/sandbox/invoices/${encodeURIComponent(d.id)}/issue-preview?revision=${encodeURIComponent(d.revision)}`,{credentials:'same-origin',cache:'no-store'});
        const p=await r.json();if(!r.ok)throw new Error(p.error||'پیش‌نمایش صدور دریافت نشد.');
        if((!proposal&&(p.id!==d.id||p.revision!==d.revision))||typeof p.number!=='string'||typeof p.finalRials!=='string')throw new Error('پاسخ تأیید معتبر نیست.');
        if(!window.confirm(`صدور فاکتور با شمارهٔ رسمی ${p.number} و مبلغ ${p.finalRials.replace(/\B(?=([0-9]{3})+(?![0-9]))/g,'٬')} ریال تأیید می‌شود؟`))return;
        operation={actor,key:crypto.randomUUID(),path:proposal?'/api/sandbox/invoices/submit':'/api/sandbox/invoices/issue',body:JSON.stringify(proposal?{document:d,confirmedNumber:p.number}:{id:d.id,revision:d.revision,confirmedNumber:p.number})};
        localStorage.setItem(storageKey,JSON.stringify(operation));setPending(operation);onPending(true);
      }
      const r=await fetch(operation.path??'/api/sandbox/invoices/issue',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
      const value=await r.json() as DraftEditor & {error?:string;code?:string};
      if(!r.ok){
        if(r.status===400||(r.status===409&&value.code==='revision_conflict')){localStorage.removeItem(storageKey);setPending(null);onPending(false);}
        throw new Error(value.error||'نتیجه نامشخص است؛ فقط همان درخواست را دستی تکرار کنید.');
      }
      if(!value.document||value.document.status!=='Issued'||typeof value.document.invoiceNumber!=='string'||!value.input)throw new Error('پاسخ صدور معتبر نیست؛ کلید حفظ شد.');
      const fresh=await readDraft(value.document.id);
      onIssued(fresh);localStorage.removeItem(storageKey);setPending(null);onPending(false);
      setMessage(`فاکتور شمارهٔ ${fresh.document.invoiceNumber} صادر شد.`);
    }catch(e){setMessage(e instanceof Error?e.message:'نتیجهٔ صدور نامشخص است؛ خودکار تکرار نشد.');}
    finally{operationLock.current=false;setBusy(false);}
  }
  return <div className="issue-controls"><button type="button" className="primary" disabled={!enabled||busy||(!proposal&&(dirty||!loaded))||!!pending||(loaded!==null&&loaded.document.status!=='Draft')} onClick={()=>void issue()}>تأیید و صدور فاکتور</button>
    {pending&&<button type="button" disabled={!enabled||busy} onClick={()=>void issue(pending)}>بازیابی نتیجه با همان کلید صدور</button>}
    {(message||!enabled||(!proposal&&dirty))&&<p role="status">{message||(!enabled?'صدور در این نشست غیرفعال است.':'ابتدا خطاهای فرم را اصلاح کنید.')}</p>}</div>;
}
