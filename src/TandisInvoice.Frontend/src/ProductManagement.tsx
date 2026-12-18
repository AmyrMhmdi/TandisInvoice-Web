import {useEffect,useRef,useState} from 'react';
import type {FormEvent,ReactNode} from 'react';
import TableValueFilters,{matchesValueSelections} from './TableValueFilters';
import type {ValueSelections} from './TableValueFilters';

type Product={id:string;name:string;productCode:string;category:string;unit:string;defaultUnitPriceMinor:string;isActive:boolean;sstid:string;priceDisplay:string};
type Unit={id:string;name:string;isActive?:boolean;revision?:string};
type Catalog={scope:string;actor:string;writesEnabled:boolean;unitDeleteEnabled?:boolean;unitDeactivateEnabled?:boolean;unitLifecycleEnabled?:boolean;managementUnits?:Unit[]|null;products:Product[];units:Unit[];categories:string[];categoryFilters:string[]};
type Form={category:string;name:string;productCode:string;unit:string;priceText:string;isActive:boolean};
type Pending={key:string;body:string;actor:string};
const pendingKey=(actor:string)=>`tandis.pendingProduct.${actor}`;
const isId=(v:unknown):v is string=>typeof v==='string'&&/^-?[0-9]+$/.test(v);
const positive=(v:string)=>/^[1-9][0-9]*$/.test(v);
function isProduct(v:unknown):v is Product{
  if(!v||typeof v!=='object')return false;const p=v as Record<string,unknown>;
  return isId(p.id)&&typeof p.isActive==='boolean'&&['name','productCode','category','unit','defaultUnitPriceMinor','sstid','priceDisplay'].every(k=>typeof p[k]==='string');
}
export function UnitChoices({units,selectedId,blocked,onSelect}:{units:Unit[];selectedId:string;blocked:boolean;onSelect:(id:string)=>void}){
 return <><label htmlFor="sql-unit-list">فهرست واحدها</label><select id="sql-unit-list" size={8} className="wide-field" value={selectedId} disabled={blocked||units.length===0} onChange={e=>onSelect(e.target.value)}>{units.map(unit=><option key={unit.id} value={unit.id}>{unit.name}{unit.isActive===false?' — غیرفعال':''}</option>)}</select>{units.length===0&&<p role="status">واحدی ثبت نشده است.</p>}</>;
}
export function UnitActions({unit,enabled,blocked,newName,onAction,deleteEnabled=false}:{unit:Unit|undefined;enabled:boolean;blocked:boolean;newName:string;onAction:(operation:string)=>void;deleteEnabled?:boolean}){
 const unavailable=!enabled||blocked||!unit||!positive(unit.id);
 return <div className="customer-toolbar"><button type="button" disabled={unavailable||!newName.trim()||newName===unit?.name} onClick={()=>{if(window.confirm('نام واحد و واحد کالاهای مرتبط برای استفاده‌های آینده تغییر کند؟ اطلاعات فاکتورهای ثبت‌شده تغییر نمی‌کند.'))onAction('RenameUnit');}}>ذخیره نام واحد</button>
 <button type="button" disabled={unavailable} onClick={()=>{if(unit&&window.confirm(unit.isActive===false?`واحد «${unit.name}» دوباره برای انتخاب فعال شود؟`:`واحد «${unit.name}» غیرفعال شود؟ سوابق حفظ می‌شوند و وجود استفادهٔ واقعی مانع عملیات است.`))onAction(unit.isActive===false?'ReactivateUnit':'DeactivateUnit');}}>{unit?.isActive===false?'فعال‌سازی مجدد':'غیرفعال کردن'}</button>
 {deleteEnabled&&<button type="button" disabled={unavailable} onClick={()=>{if(unit&&window.confirm(`واحد «${unit.name}» برای همیشه حذف شود؟ فقط واحد بدون استفادهٔ تجاری یا تاریخی حذف می‌شود؛ سوابق درخواست‌ها حفظ می‌شوند.`))onAction('DeleteUnit');}}>حذف دائمی واحد</button>}</div>;
}
function Modal({open,label,blocked,onClose,children}:{open:boolean;label:string;blocked:boolean;onClose:()=>void;children:ReactNode}){
  const ref=useRef<HTMLDialogElement>(null),opener=useRef<HTMLElement|null>(null);
  useEffect(()=>{const d=ref.current;if(!d)return;if(open&&!d.open){opener.current=document.activeElement as HTMLElement;d.showModal();}else if(!open&&d.open)d.close();},[open]);
  return <dialog ref={ref} dir="rtl" className="invoice-dialog customers customer-modal customer-modal-editor product-modal" aria-labelledby={label} aria-modal="true"
    onCancel={e=>{e.preventDefault();if(!blocked)onClose();}} onClose={()=>{if(open&&blocked){ref.current?.showModal();return;}if(open)onClose();if(opener.current?.isConnected)opener.current.focus();}}>{children}</dialog>;
}
export function ProductFields({value,categories,units,blocked,onChange,onManage}:{value:Form;categories:string[];units:Unit[];blocked:boolean;onChange:(f:Form)=>void;onManage:()=>void}){
  const known=categories.includes(value.category);
  return <fieldset className="customer-form-grid" disabled={blocked}>
    <div className="wide-field"><label htmlFor="sql-product-category">دستهٔ کالا *</label><select autoFocus id="sql-product-category" value={value.category} onChange={e=>onChange({...value,category:e.target.value})}><option value="">انتخاب کنید</option>{categories.map(c=><option key={c}>{c}</option>)}</select></div>
    <fieldset className="customer-form-grid wide-field" disabled={!known}>
      <div><label htmlFor="sql-product-name">نام کالا *</label><input id="sql-product-name" value={value.name} onChange={e=>onChange({...value,name:e.target.value})}/></div>
      <div><label htmlFor="sql-product-code">کد کالا (اختیاری)</label><input id="sql-product-code" dir="ltr" value={value.productCode} onChange={e=>onChange({...value,productCode:e.target.value})}/></div>
      <div><label htmlFor="sql-product-unit">واحد *</label><select id="sql-product-unit" value={value.unit} onChange={e=>onChange({...value,unit:e.target.value})}><option value="">انتخاب کنید</option>{units.map(u=><option key={u.id} value={u.name}>{u.name}</option>)}{value.unit&&!units.some(u=>u.name===value.unit)&&<option value={value.unit}>{value.unit} — مقدار ثبت‌شده</option>}</select><button type="button" className="product-manage-units" onClick={onManage}>مدیریت واحدها</button></div>
      <div><label htmlFor="sql-product-price">قیمت پیش‌فرض (ریال) *</label><input id="sql-product-price" dir="ltr" inputMode="numeric" value={value.priceText} onChange={e=>onChange({...value,priceText:e.target.value})} onBlur={e=>{if(/^[0-9۰-۹٠-٩]+$/.test(e.target.value))onChange({...value,priceText:e.target.value.replace(/([0-9۰-۹٠-٩])(?=(?:[0-9۰-۹٠-٩]{3})+$)/g,'$1٬')});}}/></div>
      <label><input type="checkbox" checked={value.isActive} onChange={e=>onChange({...value,isActive:e.target.checked})}/>کالا فعال است</label>
    </fieldset>
  </fieldset>;
}
export default function ProductManagement({active}:{active:boolean}){
  const [data,setData]=useState<Catalog|null>(null),[state,setState]=useState<'loading'|'ready'|'error'>('loading');
  const [search,setSearch]=useState(''),[query,setQuery]=useState(''),[category,setCategory]=useState('قطعات بتنی'),[reload,setReload]=useState(0);
  const [selectedId,setSelectedId]=useState<string|null>(null),[editor,setEditor]=useState<Form|null>(null),[original,setOriginal]=useState<Product|null>(null);
  const [unitManager,setUnitManager]=useState(false),[unitText,setUnitText]=useState(''),[selectedUnitId,setSelectedUnitId]=useState('');
  const [unitRename,setUnitRename]=useState('');
  const [busy,setBusy]=useState(false),[pending,setPending]=useState<Pending|null>(null),[stale,setStale]=useState(false),[message,setMessage]=useState('');
  const [recoverySafe,setRecoverySafe]=useState(true);
  const [valueFilters,setValueFilters]=useState<ValueSelections>({});
  const visibleProducts=data?.products.filter(p=>matchesValueSelections({name:p.name,productCode:p.productCode,unit:p.unit,status:p.isActive?'فعال':'غیرفعال'},valueFilters))??[];
  const selected=data?.products.find(p=>p.id===selectedId);
  const managementUnits=data?.unitLifecycleEnabled?data.managementUnits??[]:data?.units??[];
  const selectedUnit=managementUnits.find(u=>u.id===selectedUnitId)??managementUnits[0];
  useEffect(()=>setUnitRename(selectedUnit?.name??''),[selectedUnit?.id,selectedUnit?.name]);
  function closeUnits(){setUnitManager(false);setUnitText('');}
  const canWrite=state==='ready'&&!!data?.writesEnabled&&recoverySafe;
  const blocked=busy||!!pending;
  useEffect(()=>{
    if(!active)return;const abort=new AbortController();setState('loading');
    const params=new URLSearchParams({search:query,category});
    void fetch('/api/sandbox/products?'+params,{credentials:'same-origin',cache:'no-store',signal:abort.signal}).then(async r=>{
      const v=await r.json() as Catalog&{error?:string};if(!r.ok)throw new Error(v.error??'ورود ویندوز و میزبان SQL آزمایشی لازم است.');
      if(v.scope!=='local-sql-sandbox'||typeof v.actor!=='string'||typeof v.writesEnabled!=='boolean'||!Array.isArray(v.products)||!v.products.every(isProduct)||!Array.isArray(v.units)||!v.units.every(u=>isId(u.id)&&typeof u.name==='string')||!Array.isArray(v.categories)||!Array.isArray(v.categoryFilters))throw new Error('پاسخ کالا/واحد معتبر نیست؛ شناسه و مبلغ باید رشته باشند.');
      if(v.unitLifecycleEnabled&&(!Array.isArray(v.managementUnits)||!v.managementUnits.every(u=>isId(u.id)&&typeof u.name==='string'&&typeof u.isActive==='boolean'&&isId(u.revision))||v.units.some(u=>u.isActive===false)))throw new Error('وضعیت یا نسخهٔ واحدها معتبر نیست؛ ثبت غیرفعال ماند.');
      if(abort.signal.aborted)return;
      setData(v);setSelectedId(id=>v.products.some(p=>p.id===id)?id:v.products[0]?.id??null);setState('ready');
      try{
        const raw=localStorage.getItem(pendingKey(v.actor));const saved=raw?JSON.parse(raw) as Pending:null;
        if(saved&&(saved.actor!==v.actor||typeof saved.body!=='string'||! /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(saved.key)))throw new Error('Invalid recovery');
        setPending(saved);setRecoverySafe(true);
      }catch{setRecoverySafe(false);setMessage('کلید بازیابی معتبر نیست؛ ثبت غیرفعال ماند.');}
    }).catch(e=>{if(!abort.signal.aborted){setState('error');setMessage(e instanceof Error?e.message:'دریافت کالاها انجام نشد.');}});
    return()=>abort.abort();
  },[active,query,category,reload]);
  function open(p?:Product){
    if(blocked||!data||state!=='ready'||(p&&!positive(p.id)))return;
    setOriginal(p?{...p}:null);setStale(false);setMessage('');
    setEditor(p?{category:p.category,name:p.name,productCode:p.productCode,unit:p.unit,priceText:p.priceDisplay,isActive:p.isActive}:
      {category:'',name:'',productCode:'',unit:data.units.some(u=>u.name==='عدد')?'عدد':data.units[0]?.name??'',priceText:'0',isActive:true});
  }
  function cancel(){if(blocked)return;setEditor(null);setOriginal(null);setStale(false);setMessage('تغییرات ذخیره‌نشده کنار گذاشته شد.');}
  async function write(body:unknown,retry?:Pending){
    if(!canWrite||!data||busy||(!retry&&pending))return;
    // Refuse deletion before creating/replacing any pending request.
    if((JSON.parse(retry?.body??JSON.stringify(body)) as {operation?:string})?.operation==='DeleteUnit'&&data.unitDeleteEnabled!==true){setMessage('حذف دائمی واحد در این نسخه غیرفعال است؛ درخواست قبلی را برای بررسی حفظ کنید.');return;}
    let operation:Pending;
    try{operation=retry??{actor:data.actor,key:crypto.randomUUID(),body:JSON.stringify(body)};if(operation.actor!==data.actor)throw new Error('Actor changed');localStorage.setItem(pendingKey(data.actor),JSON.stringify(operation));setPending(operation);}
    catch{setMessage('نگهداری کلید تکرار انجام نشد؛ هیچ درخواستی ارسال نشد.');return;}
    setBusy(true);setMessage('');
    try{
      const r=await fetch('/api/sandbox/products',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
      const v=await r.json() as {product:Product|null;unit:string|null;unitId:string|null;error?:string;code?:string};
      if(!r.ok){if(r.status===400||(r.status===409&&v.code!=='request_conflict')){localStorage.removeItem(pendingKey(data.actor));setPending(null);if(v.code==='stale')setStale(true);}throw new Error(v.error??'نتیجهٔ ذخیره نامشخص است؛ فقط همان درخواست را تکرار کنید.');}
      const command=JSON.parse(operation.body) as {operation:string;id?:string;unit?:string};
      if(command.operation==='AddUnit'){
        if(typeof v.unit!=='string'||!isId(v.unitId))throw new Error('پاسخ واحد نامعتبر است؛ همان درخواست را تکرار کنید.');
        setSelectedUnitId(v.unitId);
        // Final WPF ManageUnits reloads choices while preserving the product's selected unit.
        setUnitText('');setMessage('واحد ثبت شد و در فهرست انتخاب واحد در دسترس است؛ اطلاعات کالا هنوز ذخیره نشده است.');
      }else if(['DeleteUnit','DeactivateUnit','RenameUnit','ReactivateUnit'].includes(command.operation)){
        if(typeof v.unit!=='string'||!isId(v.unitId)||v.unitId!==command.id)throw new Error('پاسخ عملیات واحد نامعتبر است؛ همان درخواست را حفظ کنید.');
        if(command.operation==='DeactivateUnit'||command.operation==='DeleteUnit')setEditor(value=>value?.unit===v.unit?{...value,unit:''}:value);
        if(command.operation==='RenameUnit')setEditor(value=>value&&value.unit===command.unit?{...value,unit:v.unit!}:value);
        setSelectedUnitId('');setUnitText('');setMessage(command.operation==='RenameUnit'?'نام واحد ذخیره شد؛ فاکتورهای قبلی تغییر نکردند.':command.operation==='ReactivateUnit'?'واحد دوباره فعال شد.':command.operation==='DeactivateUnit'?'واحد از فهرست فعال کنار گذاشته شد؛ رکورد و سوابق آن حفظ شدند.':'واحد بدون مرجع حذف شد؛ سوابق کالا و فاکتور تغییر نکردند.');
      }else{
        if(!isProduct(v.product))throw new Error('پاسخ کالا نامعتبر است؛ همان درخواست را تکرار کنید.');
        setSelectedId(v.product.id);if(category!=='همه')setCategory(v.product.category);setQuery('');setSearch('');setEditor(null);setOriginal(null);setStale(false);setMessage('اطلاعات کالا در SQL ثبت شد.');
      }
      localStorage.removeItem(pendingKey(data.actor));setPending(null);setReload(n=>n+1);
    }catch(e){setMessage(e instanceof Error?e.message:'نتیجهٔ ذخیره نامشخص است؛ همان درخواست را تکرار کنید.');}
    finally{setBusy(false);}
  }
  function save(e:FormEvent){e.preventDefault();if(editor&&!stale)void write({operation:'Save',id:original?.id??null,expected:original,...editor});}
  const informationalMessage=[
    'تغییرات ذخیره‌نشده کنار گذاشته شد.',
    'واحد ثبت شد و در فهرست انتخاب واحد در دسترس است؛ اطلاعات کالا هنوز ذخیره نشده است.',
    'واحد از فهرست فعال کنار گذاشته شد؛ رکورد و سوابق آن حفظ شدند.',
    'واحد بدون مرجع حذف شد؛ سوابق کالا و فاکتور تغییر نکردند.',
    'اطلاعات کالا در SQL ثبت شد.'
  ].includes(message);
  const feedback=(inDialog=false)=><>{message&&(!informationalMessage||inDialog)&&<p role={informationalMessage?'status':'alert'}>{message}</p>}{pending&&<p role="alert">ثبت معلق است؛ درخواست تازه نسازید. <button type="button" disabled={busy||!canWrite} onClick={()=>void write(null,pending)}>تکرار همان درخواست</button></p>}</>;
  return <section hidden={!active} className="card customers products products-page" aria-labelledby="sql-products-heading">
    <h2 id="sql-products-heading" className="product-visually-hidden">کالاها</h2>
    {!canWrite&&<p>ثبت کالا/واحد پیش‌فرض غیرفعال است؛ نصب جداگانهٔ 009 و تأیید آزمون نوشتن لازم است.</p>}
    <form className="customer-toolbar product-toolbar" onSubmit={e=>{e.preventDefault();setSelectedId(null);setQuery(search);setReload(n=>n+1);}}>
      <label>دستهٔ کالا<select disabled={blocked||!!editor} value={category} onChange={e=>{setCategory(e.target.value);setSelectedId(null);}}>{(data?.categoryFilters??['همه','قطعات بتنی','کالای موقت']).map(c=><option key={c}>{c}</option>)}</select></label>
      <label>جستجو با نام یا کد کالا<input value={search} disabled={blocked||!!editor} onChange={e=>setSearch(e.target.value)}/></label><button disabled={blocked||!!editor}>جستجو</button>
      <button type="button" className="primary" disabled={state!=='ready'||blocked||!!editor} onClick={()=>open()}>افزودن کالا</button>
    </form>
    {data&&<TableValueFilters disabled={blocked||!!editor} fields={[{key:'name',label:'نام کالا',choices:data.products.map(p=>p.name)},{key:'productCode',label:'کد کالا',choices:data.products.map(p=>p.productCode)},{key:'unit',label:'واحد',choices:data.products.map(p=>p.unit)},{key:'status',label:'وضعیت',choices:data.products.map(p=>p.isActive?'فعال':'غیرفعال')}]} value={valueFilters} onApply={next=>{setValueFilters(next);setSelectedId(null);}}/>}
    {state==='loading'&&<p role="status">در حال دریافت کالا و واحدها…</p>}{state==='error'&&<p role="alert">فهرست در دسترس نیست؛ اتصال یا مجوز جداگانهٔ 009 را بررسی کنید.</p>}
    {state==='ready'&&data&&<><div className="customer-table-scroll"><table className="customer-table" role="grid" aria-multiselectable="false"><caption className="product-visually-hidden">فهرست کالاها</caption>
      <thead><tr>{['نام کالا','کد کالا','واحد','قیمت پیش‌فرض (ریال)','وضعیت'].map(s=><th scope="col" key={s}>{s}</th>)}</tr></thead>
      <tbody>{visibleProducts.map((p,index)=><tr key={p.id} className={selectedId===p.id?'selected':''} aria-selected={selectedId===p.id} tabIndex={selectedId===p.id||(!selectedId&&index===0)?0:-1}
        onClick={e=>{if(!blocked&&!editor){setSelectedId(p.id);e.currentTarget.focus();}}} onKeyDown={e=>{if(blocked||editor)return;if(e.key==='Enter'||e.key===' '){e.preventDefault();e.currentTarget.click();}if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();const row=e.key==='ArrowDown'?e.currentTarget.nextElementSibling:e.currentTarget.previousElementSibling;if(row instanceof HTMLElement){row.click();row.focus();}}}}>
        <th scope="row">{p.name}</th><td><bdi dir="ltr">{p.productCode}</bdi></td><td>{p.unit}</td><td><bdi dir="ltr">{p.priceDisplay}</bdi></td><td>{p.isActive?'فعال':'غیرفعال'}</td></tr>)}</tbody></table></div>
      {!visibleProducts.length&&<p role="status">کالا برای نمایش وجود ندارد؛ عبارت جستجو یا دسته را تغییر دهید.</p>}
      <div className="customer-toolbar"><button type="button" disabled={!selected||!positive(selected.id)||blocked} onClick={()=>open(selected)}>ویرایش</button>
        <button type="button" disabled={!selected||!positive(selected.id)||!canWrite||blocked} onClick={()=>{if(selected&&window.confirm(`کالای «${selected.name}» ${selected.isActive?'غیرفعال':'فعال'} شود؟ سوابق حفظ می‌شوند.`))void write({operation:'SetActive',id:selected.id,expected:selected,isActive:!selected.isActive});}}>{selected?.isActive===false?'فعال کردن':'غیرفعال کردن'}</button>
        <button type="button" disabled={blocked} onClick={()=>setUnitManager(true)}>مدیریت واحدها</button></div>
    </>}{feedback()}
    <Modal open={editor!==null} blocked={blocked} label="sql-product-editor-title" onClose={cancel}>{editor&&<form noValidate onSubmit={save} onKeyDown={e=>{if(e.key==='Enter'&&(e.target as HTMLElement).tagName==='INPUT')e.preventDefault();}}>
      <h3 id="sql-product-editor-title">{original?'ویرایش کالا':'افزودن کالا'}</h3>
      <ProductFields value={editor} categories={data?.categories??[]} units={data?.units??[]} blocked={blocked} onChange={setEditor} onManage={()=>setUnitManager(true)}/>
      {feedback(true)}<div className="customer-toolbar"><button type="submit" className="primary" disabled={!canWrite||blocked||stale}>ذخیره</button><button type="button" disabled={blocked} onClick={cancel}>انصراف</button></div>
    </form>}</Modal>
    <Modal open={unitManager} blocked={blocked} label="sql-product-units-title" onClose={closeUnits}>
      <h3 id="sql-product-units-title">مدیریت واحدها</h3><UnitChoices units={managementUnits} selectedId={selectedUnit?.id??''} blocked={blocked||state!=='ready'} onSelect={setSelectedUnitId}/>
      <div className="customer-toolbar"><button type="button" disabled={blocked||state==='loading'} onClick={()=>setReload(n=>n+1)}>بارگذاری دوبارهٔ واحدها</button>{editor&&<button type="button" disabled={blocked||state!=='ready'||!selectedUnit||selectedUnit.isActive===false} onClick={()=>{if(selectedUnit&&selectedUnit.isActive!==false){setEditor({...editor,unit:selectedUnit.name});closeUnits();}}}>انتخاب برای این کالا</button>}</div>
      {data?.unitLifecycleEnabled&&<><label>نام واحد انتخاب‌شده<input value={unitRename} disabled={blocked||!selectedUnit} onChange={e=>setUnitRename(e.target.value)}/></label><UnitActions unit={selectedUnit} deleteEnabled={data?.unitDeleteEnabled===true} enabled={canWrite} blocked={blocked} newName={unitRename} onAction={operation=>{if(selectedUnit)void write({operation,id:selectedUnit.id,unit:selectedUnit.name,name:operation==='RenameUnit'?unitRename:undefined,isActive:selectedUnit.isActive,unitRevision:selectedUnit.revision});}}/></>}
      <form className="unit-create-form" onSubmit={e=>{e.preventDefault();void write({operation:'AddUnit',unit:unitText,...(data?.unitLifecycleEnabled?{unitRevision:'0',isActive:true}:{})});}} onKeyDown={e=>{if(e.key==='Enter'&&(e.target as HTMLElement).tagName==='INPUT')e.preventDefault();}}>
        <label>نام واحد جدید<input value={unitText} disabled={blocked} onChange={e=>setUnitText(e.target.value)}/></label><button className="primary" disabled={!canWrite||blocked}>افزودن واحد</button>
      </form>{!data?.unitLifecycleEnabled&&(data?.unitDeactivateEnabled?<button type="button" disabled={!canWrite||blocked||state!=='ready'||!selectedUnit||!positive(selectedUnit.id)} title="فقط واحد بدون استفادهٔ کسب‌وکاری کنار گذاشته می‌شود؛ درخواست ایجاد و سوابق حذف نمی‌شوند." onClick={()=>{if(selectedUnit&&window.confirm(`واحد «${selectedUnit.name}» از انتخاب‌های جدید کنار گذاشته شود؟ رکورد و سوابق آن حفظ می‌شوند؛ هر استفادهٔ واقعی مانع عملیات است.`))void write({operation:'DeactivateUnit',id:selectedUnit.id,unit:selectedUnit.name});}}>کنارگذاشتن واحد بلااستفاده</button>:(data?.unitDeleteEnabled&&<button type="button" disabled={!canWrite||!data?.unitDeleteEnabled||blocked||state!=='ready'||!selectedUnit||!positive(selectedUnit.id)} title={data?.unitDeleteEnabled?'فقط واحد بدون مرجع در کالا، فاکتور و تمام سوابق قابل حذف است.':'حذف واحد تا اثبات کامل نبود مرجع و فعال‌سازی مدیریت واحدها غیرفعال است.'} onClick={()=>{if(selectedUnit&&window.confirm(`واحد «${selectedUnit.name}» حذف شود؟ وجود هر مرجع یا سابقه مانع حذف است.`))void write({operation:'DeleteUnit',id:selectedUnit.id,unit:selectedUnit.name});}}>{data?.unitDeleteEnabled?'حذف واحد':'حذف واحد — غیرفعال'}</button>))}
      {feedback(true)}<button type="button" className="unit-close-action" disabled={blocked} onClick={closeUnits}>بستن</button>
    </Modal>
  </section>;
}
