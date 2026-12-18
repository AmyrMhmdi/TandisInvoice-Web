import { useEffect, useRef, useState } from 'react';
import type {ReactNode} from 'react';
import {CompanyFields,companyFields} from './CompanyFields';
import InvoiceNumbering from './InvoiceNumbering';
import type {CompanyForm} from './CompanyFields';

const fields = [
  ['companyName', 'نام شرکت', false], ['economicNumber', 'شمارهٔ اقتصادی', true],
  ['nationalIdentifier', 'شناسهٔ ملی', true], ['postalCode', 'کد پستی', true],
  ['province', 'استان', false], ['city', 'شهر', false], ['address', 'آدرس', false], ['phone', 'تلفن', true],
  ['bankName', 'نام بانک', false], ['bankInformation', 'اطلاعات بانکی', false],
  ['iban', 'شمارهٔ شبا', true], ['cardNumber', 'شمارهٔ کارت', true],
] as const;
type Settings = Record<typeof fields[number][0], string> & { defaultTaxBasisPoints: string; nextInvoiceNumber: string | null };
type Result = { scope: 'local-sql-sandbox'; readOnly: true; settings: Settings; taxPercentText: string; actor?:string; writesEnabled?:boolean };
type Pending={actor:string;key:string;body:string};
type FieldErrors=Partial<Record<keyof CompanyForm,string>>;
const recoveryKey=(actor:string)=>`tandis.pendingCompanySettings.${actor}`;
export function companyFieldErrors(value:unknown):FieldErrors{
  if(!value||typeof value!=='object')return {};
  return Object.fromEntries(companyFields.flatMap(f=>{
    const message=(value as Record<string,unknown>)[f.key];
    return typeof message==='string'&&message.length>0?[[f.key,message]]:[];
  }));
}
export function isLegacyBlankCompany(settings:Settings){return settings.companyName.trim().length===0;}
export function composeCompanySave(settings:Settings,input:CompanyForm){
  const original=Object.fromEntries(companyFields.filter(f=>f.key!=='taxPercentage').map(f=>[f.key,settings[f.key as keyof Settings]]));
  return {original:{...original,defaultTaxBasisPoints:settings.defaultTaxBasisPoints},input:{...input}};
}
export function companyFormFrom(value:Result):CompanyForm{
  return Object.fromEntries(companyFields.map(f=>[f.key,f.key==='taxPercentage'?value.taxPercentText:value.settings[f.key]])) as CompanyForm;
}
export function isCompanySettings(value: unknown): value is Result {
  if (!value || typeof value !== 'object') return false;
  const v = value as Partial<Result>, s = v.settings;
  return v.scope === 'local-sql-sandbox' && v.readOnly === true && !!s &&
    (v.writesEnabled===undefined||typeof v.writesEnabled==='boolean') && (v.actor===undefined||typeof v.actor==='string') &&
    fields.every(([key]) => typeof s[key] === 'string') &&
    typeof s.defaultTaxBasisPoints === 'string' && /^-?\d+$/.test(s.defaultTaxBasisPoints) &&
    (s.nextInvoiceNumber === null || typeof s.nextInvoiceNumber === 'string' && /^-?\d+$/.test(s.nextInvoiceNumber)) &&
    typeof v.taxPercentText === 'string';
}
export function CompanySettingsView({ value }: { value: Result }) {
  return <dl className="customer-form-grid settings-fields">
    {fields.map(([key, label, ltr]) => <div key={key}><dt>{label}</dt><dd><bdi dir={ltr ? 'ltr' : 'auto'}>{value.settings[key]}</bdi></dd></div>)}
    <div><dt>درصد مالیات پیش‌فرض</dt><dd><bdi dir="ltr">{value.taxPercentText}%</bdi></dd></div>
    <div><dt>شماره فاکتور بعدی — فقط خواندنی</dt><dd><bdi dir="ltr">{value.settings.nextInvoiceNumber ?? 'تعیین نشده'}</bdi></dd></div>
  </dl>;
}
export default function CompanySettings({ active,onBlockedChange,bankPanel,externalBlocked:parentBlocked=false }: { active: boolean;onBlockedChange?:(blocked:boolean)=>void;bankPanel?:ReactNode;externalBlocked?:boolean }) {
  const [reload, setReload] = useState(0);
  const [result, setResult] = useState<{ key: number; value?: Result; error?: string } | null>(null);
  const [editor,setEditor]=useState<CompanyForm|null>(null),[busy,setBusy]=useState(false);
  const [pending,setPending]=useState<Pending|null>(null),[recoveryError,setRecoveryError]=useState('');
  const [feedback,setFeedback]=useState(''),[stale,setStale]=useState(false);
  const [fieldErrors,setFieldErrors]=useState<FieldErrors>({});
  const mutation=useRef(false);
  const editing=editor!==null;
  const [numberingBlocked,setNumberingBlocked]=useState(false);
  const externalBlocked=parentBlocked||numberingBlocked;
  const companyBlocked=busy||!!pending||!!editor||!!recoveryError;
  const blocked=companyBlocked||numberingBlocked;
  useEffect(()=>{onBlockedChange?.(blocked);return ()=>onBlockedChange?.(false);},[blocked,onBlockedChange]);
  useEffect(()=>{
    if(!blocked)return;
    const guard=(e:BeforeUnloadEvent)=>{e.preventDefault();};
    window.addEventListener('beforeunload',guard);
    return()=>window.removeEventListener('beforeunload',guard);
  },[blocked]);
  useEffect(()=>{if(editing)document.getElementById('sql-company-companyName')?.focus();},[editing]);
  useEffect(()=>{
    const first=companyFields.find(f=>fieldErrors[f.key]);
    if(first)document.getElementById(`sql-company-${first.key}`)?.focus();
  },[fieldErrors]);
  useEffect(() => {
    if (!active) return;
    const abort = new AbortController();
    void fetch('/api/sandbox/company-settings', { credentials: 'same-origin', cache: 'no-store', signal: abort.signal })
      .then(async response => {
        const value: unknown = await response.json();
        if (!response.ok) throw new Error(response.status === 401 || response.status === 403 ? 'ورود ویندوز برای خواندن تنظیمات لازم است.' : 'تنظیمات SQL در دسترس نیست؛ دادهٔ DEMO جایگزین نشد.');
        if (!isCompanySettings(value)) throw new Error('پاسخ تنظیمات معتبر نیست؛ شماره‌ها باید رشته باشند.');
        if (!abort.signal.aborted) {
          setResult({ key: reload, value });setStale(false);
          if(value.actor){try{
            const raw=localStorage.getItem(recoveryKey(value.actor)),saved=raw?JSON.parse(raw) as Pending:null;
            if(saved&&(saved.actor!==value.actor||typeof saved.body!=='string'||!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(saved.key)))throw new Error('Invalid recovery');
            setPending(saved);setRecoveryError('');
          }catch{setRecoveryError('درخواست معلق بررسی نشد؛ ذخیره غیرفعال است. دادهٔ بازیابی را حذف نکنید.');}}
        }
      }).catch(error => { if (!abort.signal.aborted) setResult({ key: reload, error: error instanceof Error ? error.message : 'خواندن انجام نشد.' }); });
    return () => abort.abort();
  }, [active, reload]);
  const current = result?.key === reload ? result : null;
  const value=current?.value,canWrite=value?.writesEnabled===true&&!!value.actor&&!recoveryError;
  async function validate(){
    if(!editor||mutation.current||busy||pending||externalBlocked)return;
    mutation.current=true;setBusy(true);setFeedback('');setFieldErrors({});
    try{
      const r=await fetch('/api/sandbox/company-settings/validate',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify(editor)});
      const v=await r.json() as {valid?:boolean;error?:string;fieldErrors?:unknown};
      if(!r.ok)setFieldErrors(companyFieldErrors(v.fieldErrors));
      if(!r.ok||v.valid!==true)throw new Error(v.error??'اعتبارسنجی انجام نشد.');
      setFeedback('اعتبارسنجی Core موفق است؛ هنوز چیزی ذخیره نشده است.');
    }catch(e){setFeedback(e instanceof Error?e.message:'اعتبارسنجی انجام نشد.');}finally{mutation.current=false;setBusy(false);}
  }
  async function save(retry?:Pending){
    if(!value||!canWrite||mutation.current||busy||externalBlocked||(!retry&&stale)||(!retry&&pending)||(!retry&&!editor))return;
    if(!retry&&isLegacyBlankCompany(value.settings)&&!window.confirm('نام فعلی شرکت خالی است. نام معتبرِ واردشده فقط با این ذخیره در تنظیمات فعلی ثبت می‌شود؛ فاکتورها و اطلاعات تاریخی بازنویسی نمی‌شوند. ادامه می‌دهید؟'))return;
    mutation.current=true;
    let operation:Pending;
    try{
      operation=retry??{actor:value.actor!,key:crypto.randomUUID(),body:JSON.stringify(composeCompanySave(value.settings,editor!))};
      if(operation.actor!==value.actor)throw new Error('Actor changed');
      localStorage.setItem(recoveryKey(operation.actor),JSON.stringify(operation));setPending(operation);
    }catch{mutation.current=false;setFeedback('بازیابی امن ثبت نشد؛ هیچ ذخیره‌ای ارسال نشد.');return;}
    setBusy(true);setFeedback('');setFieldErrors({});let confirmed=false;
    try{
      const r=await fetch('/api/sandbox/company-settings',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
      const v=await r.json() as {saved?:boolean;code?:string;error?:string;fieldErrors?:unknown};
      if(!r.ok){
        setFieldErrors(companyFieldErrors(v.fieldErrors));
        if(r.status===400||(r.status===409&&v.code==='stale')){localStorage.removeItem(recoveryKey(operation.actor));setPending(null);if(v.code==='stale')setStale(true);}
        throw new Error(v.error??'نتیجه نامشخص است؛ فقط همان درخواست را تکرار کنید.');
      }
      if(v.saved!==true)throw new Error('پاسخ ذخیره معتبر نیست؛ همان درخواست را نگه دارید.');
      confirmed=true;localStorage.removeItem(recoveryKey(operation.actor));setPending(null);setEditor(null);
      const fresh=await fetch('/api/sandbox/company-settings',{credentials:'same-origin',cache:'no-store'});
      const data:unknown=await fresh.json();if(!fresh.ok||!isCompanySettings(data))throw new Error('ذخیره تأیید شد؛ خواندن مجدد انجام نشد. بارگذاری دوباره را بزنید.');
      if(data.actor!==operation.actor)throw new Error('ذخیره تأیید شد؛ هویت نشست تغییر کرده است. دوباره بخوانید.');
      setResult({key:reload,value:data});setFeedback('تنظیمات شرکت ذخیره شد.');setStale(false);
    }catch(e){if(confirmed)setStale(true);setFeedback(e instanceof Error?e.message:'نتیجه نامشخص است؛ همان درخواست را نگه دارید.');}
    finally{mutation.current=false;setBusy(false);}
  }
  return <section className="card customers settings settings-page" aria-labelledby="sql-company-heading">
    <div className="settings-header"><h2 id="sql-company-heading">اطلاعات شرکت</h2><button type="button" disabled={externalBlocked||busy||!!pending||!!recoveryError} onClick={() => {if(editor&&!window.confirm('ویرایش محلی کنار گذاشته و تنظیمات دوباره خوانده شود؟'))return;setEditor(null);setFieldErrors({});setFeedback('');setReload(n => n + 1);}}>بارگذاری دوباره</button></div>
    {!canWrite&&<p role="status">ذخیرهٔ تنظیمات شرکت در این نشست غیرفعال است.</p>}
    {!current && <p role="status">در حال خواندن تنظیمات…</p>}
    {current?.error && <p role="alert">{current.error}</p>}
    {recoveryError&&<p role="alert">{recoveryError}</p>}
    {value&&<>
      {isLegacyBlankCompany(value.settings)&&<p role="status">نام ذخیره‌شدهٔ شرکت خالی است؛ مقدار ساختگی جایگزین نشده است. برای ثبت تنظیمات، نام معتبر را در ویرایش وارد کنید. انصراف نام خالی و تمام داده‌های قبلی را حفظ می‌کند.</p>}
      <form noValidate onSubmit={e=>{e.preventDefault();void save();}} onKeyDown={e=>{if(e.key==='Enter'&&(e.target as HTMLElement).tagName==='INPUT')e.preventDefault();}}>
        <CompanyFields value={editor??companyFormFrom(value)} readOnly={!editor} disabled={externalBlocked||busy||!!pending} errors={fieldErrors} prefix="sql-company" onChange={v=>{setEditor(v);setFieldErrors({});setFeedback('');}}/>
        <div className="customer-toolbar">{editor?<>
          <button hidden type="button" disabled={externalBlocked||busy||!!pending} onClick={()=>void validate()}>بررسی با Core — بدون ذخیره</button>
          <button key="company-save" type="submit" className="primary" disabled={!canWrite||externalBlocked||busy||!!pending||stale}>ذخیره تنظیمات شرکت</button>
          <button type="button" disabled={busy||!!pending} onClick={()=>{setEditor(null);setFieldErrors({});setFeedback('');}}>انصراف</button>
        </>:<button key="company-edit" type="button" className="ui-edit-action" disabled={externalBlocked||busy||!!pending||stale||!!recoveryError} onClick={()=>{setEditor(companyFormFrom(value));setFieldErrors({});setFeedback('');}}>ویرایش اطلاعات شرکت</button>}</div>
      </form>
      <details hidden className="customer-details"><summary>اطلاعات بانکی قدیمی شرکت — فقط خواندنی؛ جدا از فهرست حساب‌ها</summary>
        <dl>{fields.filter(([key])=>['bankName','bankInformation','iban','cardNumber'].includes(key)).map(([key,label,ltr])=><div key={key}><dt>{label}</dt><dd><bdi dir={ltr?'ltr':'auto'}>{value.settings[key]}</bdi></dd></div>)}</dl>
      </details>
      <InvoiceNumbering actor={value.actor??''} fallbackNext={value.settings.nextInvoiceNumber} blocked={parentBlocked||companyBlocked} onBlocked={setNumberingBlocked} onSaved={()=>setReload(n=>n+1)}/>
    </>}
    {busy&&<p role="status">در حال بررسی یا ارتباط با SQL…</p>}
    {feedback&&<p role={feedback==='تنظیمات شرکت ذخیره شد.'?'status':'alert'} className={feedback==='تنظیمات شرکت ذخیره شد.'?'settings-feedback-success':undefined}>{feedback}</p>}
    {stale&&<p role="alert">ویرایش ذخیره نشد یا نمایش قدیمی است؛ پیش از ادامه دوباره بخوانید. شماره و حساب‌ها بازنویسی نمی‌شوند.</p>}
    {pending&&<p role="alert">نتیجهٔ درخواست معلق است؛ درخواست تازه نسازید. <button type="button" disabled={!canWrite||externalBlocked||busy} onClick={()=>void save(pending)}>تکرار همان درخواست</button></p>}
    {bankPanel}
  </section>;
}
