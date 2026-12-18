import {useEffect,useState} from 'react';

export type BankAccount={id:string;revision:string;bankName:string;iban:string;cardNumber:string;information:string;isDefault:boolean;label:string;ibanDigits?:string};
type Catalog={scope:'local-sql-sandbox';readOnly:true;banks:BankAccount[];writesEnabled?:boolean;actor?:string};
export type BankForm={id:string|null;revision:string;bankName:string;ibanDigits:string;cardNumber:string;information:string;isDefault:boolean};
type Pending={actor:string;key:string;body:string};
const pendingKey=(actor:string)=>`tandis.pendingBank.${actor}`;
function int64(value:unknown):value is string{
  if(typeof value!=='string'||! /^-?\d+$/.test(value)||value.length>20)return false;
  const n=BigInt(value);return n>=-9223372036854775808n&&n<=9223372036854775807n;
}
export function isBankCatalog(value:unknown):value is Catalog{
  if(!value||typeof value!=='object')return false;const v=value as Partial<Catalog>;
  return v.scope==='local-sql-sandbox'&&v.readOnly===true&&Array.isArray(v.banks)&&
    (v.writesEnabled===undefined||typeof v.writesEnabled==='boolean')&&(v.actor===undefined||typeof v.actor==='string')&&
    v.banks.every(b=>b&&int64(b.id)&&int64(b.revision)&&typeof b.isDefault==='boolean'&&
      ['bankName','iban','cardNumber','information','label'].every(k=>typeof b[k as keyof BankAccount]==='string'))&&
    new Set(v.banks.map(b=>b.id)).size===v.banks.length;
}
export function bankDigits(value:string,limit:16|24):string|null{
 const normalized=value.replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)-(d>='۰'&&d<='۹'?0x06f0:0x0660))).replace(/\s/g,'');
 const digits=limit===24?normalized.replace(/^IR/i,''):normalized;
 return /^[0-9]*$/.test(digits)&&digits.length<=limit?digits:null;
}
export function BankDigitInput({value,onChange,limit,...props}:{value:string;onChange:(v:string)=>void;limit:16|24;id:string;'aria-invalid'?:boolean;'aria-describedby'?:string}){
 const [error,setError]=useState('');
 return <><input {...props} dir="ltr" inputMode="numeric" value={value} aria-invalid={!!error||props['aria-invalid']} onChange={e=>{const next=bankDigits(e.target.value,limit);if(next===null){setError(`فقط حداکثر ${limit} رقم مجاز است؛ ورودی نامعتبر پذیرفته نشد.`);return;}setError('');onChange(next);}}/>{error&&<small role="alert">{error}</small>}</>;
}
export function BankEditor({value,blocked,defaultLocked,onChange}:{value:BankForm;blocked:boolean;defaultLocked:boolean;onChange:(value:BankForm)=>void}){
  return <fieldset className="customer-form-grid" disabled={blocked}><legend>{value.id===null?'افزودن حساب':'ویرایش حساب'}</legend>
    <div><label htmlFor="sql-bank-name">نام بانک *</label><input id="sql-bank-name" value={value.bankName} required autoFocus onChange={e=>onChange({...value,bankName:e.target.value})}/></div>
    <div><label htmlFor="sql-bank-iban">شمارهٔ شبا — فقط ۲۴ رقم پس از IR</label><div className="iban-input" dir="ltr"><span aria-hidden="true">IR</span><BankDigitInput id="sql-bank-iban" limit={24} value={value.ibanDigits} onChange={ibanDigits=>onChange({...value,ibanDigits})}/></div></div>
    <div><label htmlFor="sql-bank-card">شمارهٔ کارت</label><BankDigitInput id="sql-bank-card" limit={16} value={value.cardNumber} onChange={cardNumber=>onChange({...value,cardNumber})}/></div>
    <div className="wide-field"><label htmlFor="sql-bank-info">اطلاعات حساب</label><textarea id="sql-bank-info" rows={3} value={value.information} onChange={e=>onChange({...value,information:e.target.value})}/></div>
    <label className="bank-default"><input type="checkbox" checked={value.isDefault} disabled={defaultLocked} onChange={e=>onChange({...value,isDefault:e.target.checked})}/>حساب پیش‌فرض صدور</label>
  </fieldset>;
}
export function BankAccountSelection({banks,selectedId,blocked=false,onSelect,showActions=true,bankWriteEnabled=false}:{banks:BankAccount[];selectedId:string;blocked?:boolean;onSelect:(id:string)=>void;showActions?:boolean;bankWriteEnabled?:boolean}){
  const selected=banks.find(b=>b.id===selectedId);
  return <>
    <label htmlFor="sql-bank-selection">حساب بانکی</label>
    <select id="sql-bank-selection" value={selected?.id??''} disabled={blocked||banks.length===0} onChange={e=>onSelect(e.target.value)}>
      {banks.length===0?<option value="">حسابی ثبت نشده است</option>:banks.map(b=><option key={b.id} value={b.id}>{b.label}</option>)}
    </select>
    {banks.length===0&&<p role="status">هیچ حساب بانکی ثبت نشده است؛ اطلاعات DEMO یا بانک قدیمی شرکت جایگزین نشد.</p>}
    {selected&&<dl className="bank-account-details">
      <div hidden><dt>شناسهٔ حساب</dt><dd><bdi dir="ltr">{selected.id}</bdi></dd></div>
      <div hidden><dt>نسخه</dt><dd><bdi dir="ltr">{selected.revision}</bdi></dd></div>
      <div><dt>نام بانک</dt><dd>{selected.bankName}</dd></div>
      <div><dt>شمارهٔ شبا</dt><dd><bdi dir="ltr">{selected.iban}</bdi></dd></div>
      <div><dt>شمارهٔ کارت</dt><dd><bdi dir="ltr">{selected.cardNumber}</bdi></dd></div>
      <div><dt>اطلاعات حساب</dt><dd>{selected.information}</dd></div>
      <div><dt>حساب پیش‌فرض صدور</dt><dd>{selected.isDefault?'بله':'خیر'}</dd></div>
    </dl>}
    {showActions&&<div className="customer-toolbar"><button type="button" disabled>افزودن حساب — غیرفعال</button><button type="button" disabled>ویرایش حساب — غیرفعال</button></div>}
    {!bankWriteEnabled&&<p role="status">ثبت حساب در این نشست غیرفعال است.</p>}
  </>;
}
export default function BankAccounts({active,blocked=false,onBlockedChange}:{active:boolean;blocked?:boolean;onBlockedChange?:(blocked:boolean)=>void}){
  const [reload,setReload]=useState(0),[selected,setSelected]=useState('');
  const [state,setState]=useState<{key:number;data?:Catalog;error?:string}|null>(null);
  const [editor,setEditor]=useState<BankForm|null>(null),[original,setOriginal]=useState<BankAccount|null>(null);
  const [busy,setBusy]=useState(false),[pending,setPending]=useState<Pending|null>(null),[recoveryError,setRecoveryError]=useState('');
  const [feedback,setFeedback]=useState(''),[stale,setStale]=useState(false);
  const ownBlocked=busy||!!editor||!!pending||!!recoveryError;
  useEffect(()=>{onBlockedChange?.(ownBlocked);return()=>onBlockedChange?.(false);},[ownBlocked,onBlockedChange]);
  useEffect(()=>{
    if(!active)return;const abort=new AbortController();
    void fetch('/api/sandbox/bank-accounts',{credentials:'same-origin',cache:'no-store',signal:abort.signal})
      .then(async r=>{
        const value:unknown=await r.json();
        if(!r.ok)throw new Error(r.status===401||r.status===403?'ورود ویندوز برای مشاهدهٔ حساب‌ها لازم است.':'فهرست SQL حساب‌ها در دسترس نیست؛ نصب جداگانهٔ 011 لازم است.');
        if(!isBankCatalog(value))throw new Error('پاسخ حساب‌ها معتبر نیست؛ شناسه و نسخه باید رشتهٔ Int64 باشند.');
        if(!abort.signal.aborted){
          setSelected(value.banks[0]?.id??'');setState({key:reload,data:value});setStale(false);
          if(value.actor){try{
            const raw=localStorage.getItem(pendingKey(value.actor)),saved=raw?JSON.parse(raw) as Pending:null;
            if(saved&&(saved.actor!==value.actor||typeof saved.body!=='string'||!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(saved.key)))throw Error('Invalid recovery');
            setPending(saved);setRecoveryError('');
          }catch{setRecoveryError('بازیابی درخواست حساب بررسی نشد؛ ذخیره غیرفعال است. دادهٔ بازیابی را حذف نکنید.');}}
        }
      }).catch(e=>{if(!abort.signal.aborted)setState({key:reload,error:e instanceof Error?e.message:'خواندن حساب‌ها انجام نشد.'});});
    return ()=>abort.abort();
  },[active,reload]);
  const current=state?.key===reload?state:null;
  const data=current?.data,bank=data?.banks.find(b=>b.id===selected),canWrite=data?.writesEnabled===true&&!!data.actor&&!recoveryError;
  function edit(create:boolean){
    if(!data||!canWrite||blocked||ownBlocked)return;
    if(!create&&(!bank||bank.id==='0'||typeof bank.ibanDigits!=='string')){setFeedback('شناسهٔ تاریخی صفر یا قالب ویرایش نامعتبر است؛ حساب تغییر نکرد.');return;}
    setOriginal(create?null:bank!);
    setEditor(create?{id:null,revision:'0',bankName:'',ibanDigits:'',cardNumber:'',information:'',isDefault:false}:
      {id:bank!.id,revision:bank!.revision,bankName:bank!.bankName,ibanDigits:bank!.ibanDigits!,cardNumber:bank!.cardNumber,information:bank!.information,isDefault:bank!.isDefault});
    setFeedback('');
  }
  async function validate(){
    if(!editor||busy||pending||blocked)return;setBusy(true);setFeedback('');
    try{const r=await fetch('/api/sandbox/bank-accounts/validate',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify(editor)});
      const v=await r.json() as {valid?:boolean;error?:string};if(!r.ok||v.valid!==true)throw Error(v.error??'اعتبارسنجی انجام نشد.');setFeedback('اعتبارسنجی Core موفق است؛ حساب هنوز ذخیره نشده است.');
    }catch(e){setFeedback(e instanceof Error?e.message:'اعتبارسنجی انجام نشد.');}finally{setBusy(false);}
  }
  async function save(retry?:Pending){
    if(!data||!canWrite||busy||blocked||stale||(!retry&&(!editor||pending)))return;
    if(!retry&&editor!.isDefault&&original?.isDefault!==true&&data.banks.some(b=>b.isDefault&&b.id!==editor!.id)&&!window.confirm('حساب پیش‌فرض صدورهای آینده تغییر کند؟ سوابق و فاکتورهای ذخیره‌شده تغییر نمی‌کنند.'))return;
    let operation:Pending;
    try{operation=retry??{actor:data.actor!,key:crypto.randomUUID(),body:JSON.stringify(editor)};if(operation.actor!==data.actor)throw Error('Actor changed');localStorage.setItem(pendingKey(operation.actor),JSON.stringify(operation));setPending(operation);}
    catch{setFeedback('بازیابی امن ثبت نشد؛ هیچ درخواستی ارسال نشد.');return;}
    setBusy(true);setFeedback('');let confirmed=false;
    try{
      const r=await fetch('/api/sandbox/bank-accounts',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
      const v=await r.json() as {saved?:boolean;bank?:BankAccount;code?:string;error?:string};
      if(!r.ok){if(r.status===400||(r.status===409&&v.code==='stale')){localStorage.removeItem(pendingKey(operation.actor));setPending(null);if(v.code==='stale')setStale(true);}throw Error(v.error??'نتیجه نامشخص است؛ همان درخواست را نگه دارید.');}
      if(v.saved!==true||!v.bank||!isBankCatalog({scope:'local-sql-sandbox',readOnly:true,banks:[v.bank]}))throw Error('پاسخ حساب معتبر نیست؛ همان کلید را نگه دارید.');
      confirmed=true;localStorage.removeItem(pendingKey(operation.actor));setPending(null);setEditor(null);setOriginal(null);
      const fresh=await fetch('/api/sandbox/bank-accounts',{credentials:'same-origin',cache:'no-store'}),rows:unknown=await fresh.json();
      if(!fresh.ok||!isBankCatalog(rows))throw Error('ذخیره تأیید شد؛ فهرست تازه خوانده نشد. بارگذاری دوباره را بزنید.');
      setState({key:reload,data:rows});setSelected(v.bank.id);setStale(false);setFeedback('حساب ذخیره شد.');
    }catch(e){if(confirmed)setStale(true);setFeedback(e instanceof Error?e.message:'نتیجه نامشخص است؛ همان کلید را نگه دارید.');}finally{setBusy(false);}
  }
  return <section className="customer-details bank-settings" aria-labelledby="sql-bank-heading">
    <div className="settings-header"><h3 id="sql-bank-heading">حساب‌های بانکی</h3><button type="button" disabled={blocked||busy||!!pending||!!recoveryError} onClick={()=>{if(editor&&!window.confirm('ویرایش حساب کنار گذاشته و فهرست دوباره خوانده شود؟'))return;setEditor(null);setOriginal(null);setReload(n=>n+1);}}>بارگذاری دوبارهٔ حساب‌ها</button></div>
    {!current&&<p role="status">در حال دریافت حساب‌های بانکی…</p>}
    {current?.error&&<p role="alert">{current.error} حساب DEMO جایگزین نشد.</p>}
    {data&&<>
      <BankAccountSelection banks={data.banks} selectedId={selected} blocked={blocked||ownBlocked} onSelect={setSelected} showActions={false} bankWriteEnabled={canWrite}/>
      <div className="customer-toolbar"><button type="button" className="primary" disabled={!canWrite||blocked||ownBlocked} onClick={()=>edit(true)}>افزودن حساب</button><button type="button" disabled={!canWrite||blocked||ownBlocked||!bank||bank.id==='0'||stale} onClick={()=>edit(false)}>ویرایش حساب</button></div>
      {bank?.id==='0'&&<p>شناسهٔ تاریخی صفر مبهم است؛ این حساب فقط خواندنی است.</p>}
      {editor&&<form noValidate onSubmit={e=>{e.preventDefault();void save();}} onKeyDown={e=>{if(e.key==='Enter'&&(e.target as HTMLElement).tagName==='INPUT')e.preventDefault();}}>
        {editor.id===null&&data.banks.length===0&&<p>طبق V1 اولین حساب ذخیره‌شده خودکار پیش‌فرض می‌شود.</p>}
        <BankEditor value={editor} blocked={blocked||busy||!!pending} defaultLocked={original?.isDefault===true} onChange={v=>{setEditor(v);setFeedback('');}}/>
        <div className="customer-toolbar"><button hidden type="button" disabled={blocked||busy||!!pending} onClick={()=>void validate()}>بررسی با Core</button><button type="submit" className="primary" disabled={!canWrite||blocked||busy||!!pending||stale}>ذخیره حساب</button><button type="button" disabled={busy||!!pending} onClick={()=>{setEditor(null);setOriginal(null);setFeedback('');}}>انصراف</button></div>
      </form>}
    </>}
    {busy&&<p role="status">در حال بررسی یا ذخیرهٔ حساب…</p>}
    {feedback&&<p role={feedback==='حساب ذخیره شد.'?'status':'alert'} className={feedback==='حساب ذخیره شد.'?'settings-feedback-success':undefined}>{feedback}</p>}{recoveryError&&<p role="alert">{recoveryError}</p>}
    {stale&&<p role="alert">نسخه تغییر کرده یا نمایش قدیمی است؛ پیش از ادامه دوباره بخوانید. ویرایش محلی بازنویسی نشد.</p>}
    {pending&&<p role="alert">نتیجهٔ حساب معلق است؛ کلید تازه نسازید. <button type="button" disabled={!canWrite||blocked||busy} onClick={()=>void save(pending)}>تکرار همان درخواست حساب</button></p>}
  </section>;
}
