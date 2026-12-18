import {Fragment,useEffect,useRef} from 'react';
import type {FormEvent,KeyboardEvent,ReactNode} from 'react';

export type CustomerForm={name:string;personType:string;nationalIdentifier:string;postalCode:string;
  province:string;city:string;phone:string;address:string;notes:string};
export type FormErrors=Partial<Record<keyof CustomerForm,string>>;
export const customerFields:{key:keyof CustomerForm;label:string;digits?:boolean;multiline?:boolean}[]=[
  {key:'name',label:'نام خریدار / شرکت *'},
  {key:'nationalIdentifier',label:'شناسه / کد ملی (اختیاری)',digits:true},
  {key:'postalCode',label:'کد پستی',digits:true},{key:'province',label:'استان'},{key:'city',label:'شهر'},
  {key:'phone',label:'تلفن',digits:true},{key:'address',label:'نشانی',multiline:true},{key:'notes',label:'یادداشت',multiline:true}];
export const personTypeLabel=(value?:string)=>value==='Natural'?'حقیقی':value==='Legal'?'حقوقی':'تعیین نشده';

function CustomerDialog({open,label,blocked=false,onDismiss,children,editor=false}:{open:boolean;label:string;
  blocked?:boolean;onDismiss:()=>void;children:ReactNode;editor?:boolean}){
  const ref=useRef<HTMLDialogElement>(null),opener=useRef<HTMLElement|null>(null);
  useEffect(()=>{
    const dialog=ref.current;if(!dialog)return;
    if(open&&!dialog.open){opener.current=document.activeElement as HTMLElement;dialog.showModal();}
    else if(!open&&dialog.open)dialog.close();
  },[open]);
  return <dialog ref={ref} dir="rtl" className={`invoice-dialog customers customer-modal ${editor?'customer-modal-editor':''}`}
    aria-labelledby={label} aria-modal="true" onCancel={event=>{event.preventDefault();if(!blocked)onDismiss();}}
    onClose={()=>{if(blocked&&open){ref.current?.showModal();return;}if(open)onDismiss();if(opener.current?.isConnected)opener.current.focus();}}>
    {children}
  </dialog>;
}

type Details={name:string;personType?:string;nationalIdentifier?:string;phone?:string;province?:string;
  county?:string;city?:string;postalCode?:string;address?:string;notes?:string};
export function CustomerDetailsDialog({customer,onDismiss}:{customer:Details|null;onDismiss:()=>void}){
  const fields=customer?[
    ['نام',customer.name],['نوع شخص',personTypeLabel(customer.personType)],
    [customer.personType==='Natural'?'کد ملی':'شناسهٔ ملی',customer.nationalIdentifier],['تلفن',customer.phone],
    ['استان / شهرستان / شهر',[customer.province,customer.county,customer.city].filter(value=>value&&value.length>0).join(' / ')],
    ['کد پستی',customer.postalCode],['نشانی',customer.address],['یادداشت',customer.notes]]:[];
  return <CustomerDialog open={customer!==null} label="customer-details-title" onDismiss={onDismiss}>
    <h3 id="customer-details-title">جزئیات خریدار</h3>
    <dl className="customer-dialog-details">{fields.map(([label,value])=><Fragment key={label}><dt>{label}:</dt><dd><bdi>{value?.trim()?value:'ثبت نشده'}</bdi></dd></Fragment>)}</dl>
    <button type="button" autoFocus onClick={onDismiss}>بستن</button>
  </CustomerDialog>;
}

// WPF FormKeyboard suppresses Enter in single-line text inputs; textarea/button behavior remains native.
export function preventCustomerImplicitSubmit(event:Pick<KeyboardEvent<HTMLFormElement>,'key'|'target'|'preventDefault'>){
  if(event.key==='Enter'&&(event.target as HTMLElement).tagName==='INPUT')event.preventDefault();
}
export function CustomerEditorDialog({value,editing,sql,canWrite,busy,pending,message,errors,onChange,onSubmit,onCancel,onRetry}:
  {value:CustomerForm|null;editing:boolean;sql:boolean;canWrite:boolean;busy:boolean;pending:boolean;message:string;errors:FormErrors;
   onChange:(value:CustomerForm)=>void;onSubmit:(event:FormEvent<HTMLFormElement>)=>void;onCancel:()=>void;onRetry:()=>void}){
  const blocked=busy||pending,feedback=useRef<HTMLDivElement>(null);
  useEffect(()=>{if(message||Object.keys(errors).length)feedback.current?.scrollIntoView({block:'nearest'});},[message,errors]);
  return <CustomerDialog open={value!==null} editor label="customer-form-heading" blocked={blocked} onDismiss={onCancel}>
    {value&&<form className="customer-editor" onSubmit={onSubmit} onKeyDown={preventCustomerImplicitSubmit} noValidate>
      <h3 id="customer-form-heading">{editing?'ویرایش خریدار':'افزودن خریدار'}</h3>
      {sql?!canWrite&&<p role="status">ذخیره در این نشست غیرفعال است.</p>:<p>فقط پیش‌نمایش؛ داده‌ای ذخیره نمی‌شود.</p>}
      <fieldset className="customer-form-grid" disabled={blocked}>
        {customerFields.map((field,index)=>{
          const id=`customer-form-${field.key}`;
          const label=field.key==='nationalIdentifier'&&value.personType
            ?value.personType==='Natural'?'کد ملی شخص حقیقی — ۱۰ رقم (اختیاری)':'شناسهٔ ملی شخص حقوقی — ۱۱ رقم (اختیاری)':field.label;
          const maxLength=field.key==='nationalIdentifier'?(value.personType==='Natural'?10:11):field.key==='postalCode'?10:field.key==='phone'?11:undefined;
          return <Fragment key={field.key}><div className={field.multiline?'wide-field':undefined}>
            <label htmlFor={id}>{label}</label>
            {field.multiline?<textarea id={id} rows={3} value={value[field.key]} onChange={e=>onChange({...value,[field.key]:e.target.value})}/>
              :<input id={id} value={value[field.key]} autoFocus={field.key==='name'} required={field.key==='name'} maxLength={maxLength}
                dir={field.digits?'ltr':'rtl'} inputMode={field.digits?'numeric':'text'} aria-invalid={!!errors[field.key]}
                aria-describedby={errors[field.key]?`${id}-error`:undefined} onChange={e=>onChange({...value,[field.key]:e.target.value})}/>}
            {errors[field.key]&&<p id={`${id}-error`} className="field-error">{errors[field.key]}</p>}
          </div>{index===0&&<div><label htmlFor="customer-person-type">نوع شخص (اختیاری)</label>
            <select id="customer-person-type" value={value.personType} aria-invalid={!!errors.personType} onChange={e=>onChange({...value,personType:e.target.value})}>
              <option value="">تعیین نشده</option><option value="Natural">حقیقی</option><option value="Legal">حقوقی</option>
            </select>{errors.personType&&<p className="field-error">{errors.personType}</p>}</div>}</Fragment>;
        })}
      </fieldset>
      <div ref={feedback}>{message&&<p role="alert">{message}</p>}
        {Object.keys(errors).length>0&&<p role="alert">فیلدهای مشخص‌شده را اصلاح کنید.</p>}
        {pending&&<p role="alert">نتیجهٔ ذخیره معلق است؛ درخواست تازه نسازید. <button type="button" disabled={busy||!canWrite} onClick={onRetry}>تکرار همان درخواست</button></p>}
      </div>
      <div className="customer-toolbar"><button type="submit" className="primary" disabled={blocked||(sql&&!canWrite)}>{sql?'ذخیره':'پیش‌نمایش تغییرات (DEMO)'}</button>
        <button type="button" disabled={blocked} onClick={onCancel}>انصراف</button></div>
    </form>}
  </CustomerDialog>;
}
