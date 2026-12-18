import {useEffect,useRef,useState} from 'react';
import type {FormEvent} from 'react';
import ExcelPersistencePanel from './ExcelPersistencePanel';

type Invoice={id:string;revision:string;number:string|null;status:string;buyer:{name:string};persianDate:string|null;totals:{final:string};summaryValues?:string[];itemCount?:string;accepted?:boolean;problem?:string;canTaxExport?:boolean};
type Item={invoiceId:string;number:string;lineNumber:number;productId:string|null;name:string;value:string;source:string};
type PreviewRow={excelRow:number;values:string[];displayValues?:string[];cancelled:boolean;isDuplicate:boolean;accepted:boolean;problem:string};
type Detail={sheetName:string;number:string;parsed:boolean;incomplete:boolean;mismatched:boolean;cells:Record<string,string>;items:{excelRow:number;cells:Record<string,string>}[];issues:string[]};
type PreviewFilter={column:number;text:string;exact:string|null;from:string;to:string};
type PreviewQuery={filters:PreviewFilter[];sortColumn:number|null;descending:boolean};
type Workbook={headers:string[];report:string;validTotal:string;totalRows?:string;choices?:string[][];rows:PreviewRow[];issues:string[];details:{report:string;sheets:Detail[]};limits:string};
const initialPreviewQuery:PreviewQuery={filters:[],sortColumn:null,descending:false};
export function WorkbookPreviewTools({book,query,blocked,onApply}:{book:Workbook;query:PreviewQuery;blocked:boolean;onApply:(q:PreviewQuery)=>void}){
 const blank=(column:number):PreviewFilter=>({column,text:'',exact:null,from:'',to:''});
 const [filter,setFilter]=useState<PreviewFilter>(query.filters.find(f=>f.column===0)??blank(0)),[sort,setSort]=useState(query.sortColumn),[descending,setDescending]=useState(query.descending);
 const kind=[0,1,4].includes(filter.column)?'exact':[3,5,6].includes(filter.column)?'text':filter.column===7?'date':'number';
 const choices=book.choices?.[filter.column]??[];
 return <form onSubmit={e=>{e.preventDefault();const filters=query.filters.filter(f=>f.column!==filter.column);if(filter.text||filter.exact!==null||filter.from||filter.to)filters.push(filter);onApply({filters,sortColumn:sort,descending});}}>
  <fieldset disabled={blocked}><legend>فیلتر و مرتب‌سازی فایل انتخاب‌شده</legend><div className="customer-toolbar">
   <label>ستون فیلتر<select value={filter.column} onChange={e=>{const column=Number(e.target.value);setFilter(query.filters.find(f=>f.column===column)??blank(column));}}>{book.headers.map((h,i)=><option key={i} value={i}>{h}</option>)}</select></label>
   {kind==='exact'?<label>مقدار دقیق<select value={filter.exact===null?'':String(choices.indexOf(filter.exact)+1)} onChange={e=>setFilter({...filter,exact:e.target.value===''?null:choices[Number(e.target.value)-1]})}><option value="">همه</option>{choices.map((value,i)=><option key={i} value={i+1}>{value||'(خالی)'}</option>)}</select></label>:kind==='text'?<label>شامل عبارت<input value={filter.text} onChange={e=>setFilter({...filter,text:e.target.value})}/></label>:<><label>از<input dir="ltr" value={filter.from} onChange={e=>setFilter({...filter,from:e.target.value})}/></label><label>تا<input dir="ltr" value={filter.to} onChange={e=>setFilter({...filter,to:e.target.value})}/></label><small>{kind==='date'?'تاریخ شمسی؛ نمونه ۱۴۰۵/۰۱/۰۱':filter.column===11?'درصد بدون %؛ نمونه ۹٫۵':'بازهٔ صحیح؛ دو حد شامل هستند.'}</small></>}
   <label>مرتب‌سازی<select value={sort??''} onChange={e=>setSort(e.target.value===''?null:Number(e.target.value))}><option value="">ترتیب اصلی فایل</option>{book.headers.map((h,i)=><option key={i} value={i}>{h}</option>)}</select></label><label><input type="checkbox" checked={descending} onChange={e=>setDescending(e.target.checked)}/>نزولی</label>
   <button type="submit">اعمال روی پیش‌نمایش</button><button type="button" onClick={()=>onApply(initialPreviewQuery)}>پاک‌کردن فیلترها و ترتیب</button>
  </div>{query.filters.map(f=><button type="button" key={f.column} onClick={()=>onApply({...query,filters:query.filters.filter(x=>x.column!==f.column)})}>{book.headers[f.column]} ×</button>)}</fieldset>
 </form>;
}
type Selection={id:string;revision:string};
const fallbackHeaders=['سال','دوره','شماره صورتحساب','نام خریدار / پروژه','وضعیت در سامانه مودیان','شماره قرارداد','شرح صورتحساب','تاریخ صورتحساب','مبلغ قبل از ارزش افزوده','مبلغ ارزش افزوده','مبلغ کل صورتحساب','درصد ارزش افزوده'];
export function excelInvoiceRows(value:unknown):Invoice[]{
 const data=value as {items?:Invoice[]}|null;
 if(!data||!Array.isArray(data.items)||data.items.some(r=>!r||typeof r.id!=='string'||typeof r.revision!=='string'||!r.buyer||typeof r.buyer.name!=='string'||!r.totals||typeof r.totals.final!=='string'))throw new Error('پاسخ فهرست فاکتورها معتبر نیست؛ snapshot خریدار و مبالغ رشته‌ای لازم‌اند.');
 return data.items;
}
export function ExcelInvoiceRow({row,disabled,selected,onToggle}:{row:Invoice;disabled:boolean;selected:boolean;onToggle:()=>void}){
 return <tr><td><input type="checkbox" aria-label={'انتخاب فاکتور '+row.id} disabled={disabled||row.status==='Draft'} checked={selected} onChange={onToggle}/></td><td dir="ltr">{row.number??'—'}</td><td>{row.buyer.name}</td><td>{row.status==='Issued'?'صادرشده':row.status==='Cancelled'?'باطل‌شده':'پیش‌نویس — بدون خروجی'}</td><td dir="ltr">{row.persianDate}</td><td dir="ltr">{row.totals.final.replace(/\B(?=([0-9]{3})+(?![0-9]))/g,'٬')}</td><td dir="ltr">{row.revision}</td></tr>;
}
export function excelCell(value:string,column:number){return column>=8&&column<=10?value.replace(/^(-?)([0-9]+)(.*)$/,(_,sign,digits,tail)=>sign+digits.replace(/\B(?=([0-9]{3})+(?![0-9]))/g,'٬')+tail):value;}
export function WorkbookPreviewRow({row}:{row:PreviewRow}){
 return <tr>{(row.displayValues??row.values).map((value,column)=><td key={column}><bdi dir={column===3||column===4||column===5||column===6?'auto':'ltr'}>{excelCell(value,column)}</bdi></td>)}<td>{row.cancelled?'باطل‌شده؛ شماره محفوظ. ':''}{row.problem}</td></tr>;
}
export function SummaryInvoiceRow({row,disabled,selected,onToggle}:{row:Invoice;disabled:boolean;selected:boolean;onToggle:()=>void}){
 if(!row.summaryValues||row.summaryValues.length!==12||typeof row.itemCount!=='string')throw new Error('ستون‌های گزارش SQL کامل نیست؛ دادهٔ ساختگی جایگزین نمی‌شود.');
 return <tr className={row.accepted===false?'report-problem':''} title={row.problem||undefined}><td><input type="checkbox" aria-label={'انتخاب فاکتور '+row.number} disabled={disabled||row.accepted===false} checked={selected} onChange={onToggle}/></td>{row.summaryValues.map((value,column)=><td key={column}><bdi dir={column===3||column===5||column===6||column===4?'auto':'ltr'}>{excelCell(value,column)}</bdi></td>)}<td>{row.itemCount}</td></tr>;
}
export const excelSelectionLimit=2000;
export function canDownloadSummary(selectedCount:number,busy:boolean,columnCount:number){return selectedCount>0&&selectedCount<=excelSelectionLimit&&!busy&&columnCount>0;}
export async function readTaxSelection(query:Record<string,string>,read:(query:URLSearchParams)=>Promise<unknown>):Promise<Invoice[]>{
 const selected:Invoice[]=[];let cursor:string|null=null;
 do{
  const raw=await read(new URLSearchParams({...query,status:'Issued',pageSize:'100',beforeId:cursor??''})),rows=excelInvoiceRows(raw),page=raw as {hasMore:boolean;nextCursor:string|null};
  if(typeof page.hasMore!=='boolean'||page.hasMore!==(page.nextCursor!==null)||page.nextCursor!==null&&typeof page.nextCursor!=='string')throw Error('صفحه‌بندی گزارش معتبر نیست.');
  let previous=cursor;
  for(const row of rows){if(!/^-?[0-9]+$/.test(row.id)||BigInt(row.id)<-9223372036854775808n||BigInt(row.id)>9223372036854775807n||previous!==null&&BigInt(row.id)>=BigInt(previous))throw Error('ترتیب گزارش تغییر کرده است؛ دوباره بخوانید.');previous=row.id;if(row.canTaxExport===true)selected.push(row);}
  if(selected.length>excelSelectionLimit)throw Error('بیش از ۲۰۰۰ فاکتور؛ بازهٔ جستجو را در چند خروجی تقسیم کنید.');
  if(page.hasMore&&(rows.length===0||page.nextCursor!==rows[rows.length-1].id))throw Error('نشانگر گزارش معتبر نیست.');
  cursor=page.nextCursor;
 }while(cursor!==null);
 return selected;
}
export function excelSelection(rows:Invoice[]):Selection[]{return rows.map(r=>({id:r.id,revision:r.revision}));}
export function identifierChange(items:Item[],index:number,value:string):Item[]{const target=items[index];return items.map((x,i)=>i===index||(target.productId!==null&&target.productId!=='0'&&!target.productId.startsWith('-')&&x.productId===target.productId)?{...x,value,source:'انتخاب این نوبت — بدون تغییر کالا/فاکتور'}:x);}
type SavedIdentifier={id:string;sstid:string|null};
type SelectionDocument={id:string;number:string;items:{lineNumber:number;productId:string|null;productName:string;sstid:string|null}[]};
function validIdentifier(value:string|null|undefined){return typeof value==='string'&&/^[0-9]{13}$/.test(value.trim().replace(/[۰-۹٠-٩]/g,d=>String(d.charCodeAt(0)-(d>='۰'&&d<='۹'?0x06f0:0x0660)))) ;}
export function initializeTaxItems(documents:SelectionDocument[],previous:Item[],products:SavedIdentifier[],defaultId:string):Item[]{
 return documents.flatMap(invoice=>invoice.items.map(i=>{
  const old=previous.find(p=>p.invoiceId===invoice.id&&p.lineNumber===i.lineNumber);
  const override=old?.source.startsWith('انتخاب')?old:i.productId&&i.productId!=='0'&&!i.productId.startsWith('-')?previous.find(p=>p.productId===i.productId&&p.source.startsWith('انتخاب')):undefined;
  const saved=i.productId&&i.productId!=='0'&&!i.productId.startsWith('-')?products.find(p=>p.id===i.productId)?.sstid:null;
  const explicit=validIdentifier(i.sstid),stored=validIdentifier(saved);
  return {invoiceId:invoice.id,lineNumber:i.lineNumber,productId:i.productId,name:i.productName,number:invoice.number,
   value:override?override.value:explicit?i.sstid!:stored?saved!:defaultId,
   source:override?override.source:explicit?'اسنپ‌شات فاکتور':stored?'شناسهٔ ذخیره‌شدهٔ کالا':'پیش‌فرض موقت — نیازمند تأیید'};
 }));
}
export function showSnapshotRetry(failed:boolean,ready:boolean,busy:boolean,count:number,eligible:boolean){return failed&&!ready&&!busy&&count>0&&eligible;}
export default function ExcelManagement({active,mode}:{active:boolean;mode:'summary'|'tax'}){
 const [rows,setRows]=useState<Invoice[]>([]),[selected,setSelected]=useState<Invoice[]>([]),[search,setSearch]=useState(''),[status,setStatus]=useState(mode==='tax'?'Issued':''),[query,setQuery]=useState({search:'',status:mode==='tax'?'Issued':'',beforeId:''}),[next,setNext]=useState<string|null>(null);
 const [operationBusy,setBusy]=useState(false),[persistenceBlocked,setPersistenceBlocked]=useState(false),[loading,setLoading]=useState(false),[error,setError]=useState(''),[message,setMessage]=useState(''),[items,setItems]=useState<Item[]>([]),[ready,setReady]=useState(false),[defaultId,setDefaultId]=useState('2720000057757');
 const busy=operationBusy||persistenceBlocked;
 const [defaultReady,setDefaultReady]=useState(false);
 const [savedProducts,setSavedProducts]=useState<SavedIdentifier[]|null>(null),[selectionFailed,setSelectionFailed]=useState(false);
 const [headers,setHeaders]=useState(fallbackHeaders),[columns,setColumns]=useState<number[]>(fallbackHeaders.map((_,i)=>i)),[file,setFile]=useState<File|null>(null),[workbook,setWorkbook]=useState<Workbook|null>(null),[sheet,setSheet]=useState(''),[previewPage,setPreviewPage]=useState(0);
 const generation=useRef(0);
 const [previewQuery,setPreviewQuery]=useState(initialPreviewQuery);
 const allPages=useRef<AbortController|null>(null);
 const workbookUpload=useRef<AbortController|null>(null);
 useEffect(()=>()=>{allPages.current?.abort();workbookUpload.current?.abort();},[active]);
 useEffect(()=>{if(!active)return;const timer=setTimeout(()=>setQuery(q=>q.search===search?q:{...q,search,beforeId:''}),250);return()=>clearTimeout(timer);},[active,search]);
 useEffect(()=>{if(!active)return;const c=new AbortController();setLoading(true);setError('');
  const q=new URLSearchParams({...query,pageSize:'100'});
  void fetch('/api/sandbox/excel/invoices?'+q,{credentials:'same-origin',cache:'no-store',signal:c.signal}).then(async r=>{const data=await r.json();if(!r.ok)throw new Error(data.error??'خواندن فاکتورها ممکن نشد.');const list=excelInvoiceRows(data);if(list.some(row=>!Array.isArray(row.summaryValues)||row.summaryValues.length!==12||row.summaryValues.some(v=>typeof v!=='string')||typeof row.itemCount!=='string'))throw new Error('ستون‌های گزارش SQL معتبر نیست.');if(!c.signal.aborted){setRows(list);setNext(data.nextCursor??null);}}).catch(e=>{if(!c.signal.aborted){setRows([]);setNext(null);setError(e.message);}}).finally(()=>{if(!c.signal.aborted)setLoading(false);});return()=>c.abort();
 },[active,query]);
 useEffect(()=>{if(!active||mode!=='tax'||!defaultReady||savedProducts===null||selected.length===0)return;void operate('selection');},[active,mode,selected,defaultReady,savedProducts]);
 function toggle(row:Invoice){generation.current++;setSelected(v=>v.some(x=>x.id===row.id)?v.filter(x=>x.id!==row.id):v.length<excelSelectionLimit?[...v,row]:v);setReady(false);setMessage('');}
 async function selectAll(){if(busy)return;const c=new AbortController();allPages.current=c;const token=++generation.current;setBusy(true);setError('');try{
  const all=await readTaxSelection(query,async q=>{const r=await fetch('/api/sandbox/excel/invoices?'+q,{credentials:'same-origin',cache:'no-store',signal:c.signal});const v=await r.json();if(!r.ok)throw Error(v.error??'فهرست خوانده نشد.');return v;});
  if(!c.signal.aborted&&token===generation.current){setReady(false);setSelected(all);setMessage(all.length+' فاکتور واجد شرایط انتخاب شد.');}
 }catch(e){if(!c.signal.aborted)setError((e as Error).message);}finally{setBusy(false);}}
 async function operate(kind:'selection'|'summary'|'tax'|'tax-details'|'invoice'){
  if(mode==='tax'&&kind==='selection'&&(!defaultReady||savedProducts===null)){setError('شناسهٔ پیش‌فرض ذخیره‌شده خوانده شود یا مقدار این خروجی را وارد کنید.');return;}
  const token=++generation.current;setBusy(true);setError('');setMessage('');
  if(kind==='selection'){setReady(false);setSelectionFailed(false);}
  try{
   const r=await fetch('/api/sandbox/excel/'+(kind==='selection'?'selection':'export'),{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify({selection:excelSelection(selected),kind:kind==='selection'?'summary':kind,columns,identifiers:items.map(x=>({invoiceId:x.invoiceId,lineNumber:x.lineNumber,value:x.value}))})});
   if(!r.ok){const d=await r.json();throw new Error(d.error??'خروجی ساخته نشد.');}if(token!==generation.current)return;
   if(kind==='selection'){
    const d=await r.json();setHeaders(d.headers);setItems(previous=>initializeTaxItems(d.documents,previous,savedProducts??[],defaultId));setReady(true);setMessage(d.limits);
   }else{download(await r.blob(),kind==='tax'?'جزئیات مؤدیان.xlsx':kind==='tax-details'?'اطلاعات کل مؤدیان.xlsx':kind+'.xlsx');setMessage('فایل دریافت شد؛ این کار به معنی ارسال به سامانه یا تغییر فاکتور نیست.');}
  }catch(e){if(token===generation.current){if(kind==='selection'){setReady(false);setSelectionFailed(true);}setError(e instanceof Error?e.message:'عملیات انجام نشد.');}}finally{if(token===generation.current)setBusy(false);}
 }
 function download(blob:Blob,name:string){const url=URL.createObjectURL(blob);const a=document.createElement('a');a.href=url;a.download=name;a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);}
 async function upload(operation:'preview'|'summary-export',criteria=previewQuery){
  if(!file)return;const token=++generation.current;setBusy(true);setError('');setMessage('');const controller=new AbortController();workbookUpload.current=controller;
  try{const body=new FormData();body.append('file',file);body.append('columns',JSON.stringify(columns));body.append('query',JSON.stringify(criteria));const r=await fetch('/api/sandbox/excel/workbook/'+operation,{method:'POST',credentials:'same-origin',body,signal:controller.signal});if(!r.ok){const d=await r.json().catch(()=>null);throw new Error(d?.error??(r.status===401||r.status===403?'دسترسی به پیش‌نمایش مجاز نیست؛ ورود و مجوز کاربری را بررسی کنید.':r.status===413?'فایل بیش از ظرفیت مجاز است؛ فایل کوچک‌تری انتخاب کنید.':r.status>=500?'پیش‌نمایش به‌علت خطای سرور انجام نشد؛ خطای ساختار فایل تأیید نشده است.':'درخواست پیش‌نمایش معتبر نیست؛ فایل xlsx و فیلترها را بررسی کنید.'));}if(token!==generation.current)return;
   if(operation==='preview'){const d=await r.json() as Workbook;setWorkbook(d);setPreviewQuery(criteria);setHeaders(d.headers);setSheet(d.details.sheets[0]?.sheetName??'');setPreviewPage(0);}else download(await r.blob(),'summary-preview.xlsx');
  }catch(e){if(token===generation.current)setError(e instanceof Error?e.message:'فایل خوانده نشد.');}finally{if(token===generation.current)setBusy(false);}
 }
 if(!active)return null;
 const detail=workbook?.details.sheets.find(s=>s.sheetName===sheet);
 return <section className={`card customers excel-workspace ${mode==='tax'?'samaneh-page':'file-tools-page'}`} dir="rtl">
  <div className="excel-workspace-header"><h2>{mode==='summary'?'ابزارهای Excel':'خروجی سامانه'}</h2>{mode==='tax'&&<span className="excel-output-indicator">فقط فایل؛ بدون ارسال به سامانه</span>}</div>
  <section className="excel-functional-group">
  <form className="customer-toolbar excel-filter-bar" onSubmit={(e:FormEvent)=>{e.preventDefault();setQuery({search,status,beforeId:''});}}>
   <label>جست‌وجو<input value={search} disabled={busy} onChange={e=>setSearch(e.target.value)}/></label><label>وضعیت<select value={status} disabled={busy||mode==='tax'} onChange={e=>{setStatus(e.target.value);setQuery({search,status:e.target.value,beforeId:''});}}><option value="">همه</option><option value="Issued">صادرشده</option><option value="Cancelled">باطل‌شده</option></select></label><button disabled={busy||loading}>جست‌وجو / بارگذاری دوباره</button>
  </form>
  {loading&&<p role="status">در حال خواندن…</p>}
  <div className="table-scroll excel-table-scroll"><table className="excel-table"><thead><tr><th>انتخاب خروجی</th>{fallbackHeaders.map((header,i)=><th key={i}>{header}</th>)}<th>تعداد اقلام</th></tr></thead><tbody>{rows.map(r=><SummaryInvoiceRow key={r.id} row={r} disabled={busy||loading||mode==='tax'&&r.canTaxExport!==true} selected={selected.some(s=>s.id===r.id)} onToggle={()=>toggle(r)}/>)}</tbody></table></div>
  {!loading&&rows.length===0&&<p>فاکتوری پیدا نشد.</p>}
  <div className="excel-selection-actions"><button disabled={busy||loading||rows.length===0||new Set([...selected,...rows].map(r=>r.id)).size>excelSelectionLimit} onClick={()=>{generation.current++;setReady(false);setSelected([...new Map([...selected,...rows.filter(r=>r.accepted!==false&&(mode!=='tax'||r.canTaxExport===true))].map(row=>[row.id,row])).values()]);}}>انتخاب همین صفحه</button>{mode==='tax'&&<button disabled={busy||loading} onClick={()=>void selectAll()}>انتخاب همهٔ نتایج جستجو</button>}</div>
  <div className="customer-toolbar excel-selection-toolbar"><button disabled={busy||loading||!next} onClick={()=>setQuery(q=>({...q,beforeId:next!}))}>صفحه بعد</button><button disabled={busy||loading||!query.beforeId} onClick={()=>setQuery(q=>({...q,beforeId:''}))}>صفحه اول</button><span className="excel-selection-count">{selected.length} فاکتور انتخاب‌شده</span><button disabled={busy||selected.length===0} onClick={()=>{generation.current++;setSelected([]);setItems([]);setReady(false);}}>پاک‌کردن انتخاب (بدون حذف داده)</button>{showSnapshotRetry(selectionFailed,ready,busy,selected.length,active&&mode==='tax'&&defaultReady&&savedProducts!==null)&&<button type="button" onClick={()=>void operate('selection')}>بررسی مجدد</button>}</div>
  {mode==='summary'?<><fieldset className="excel-column-options" disabled={busy}><legend>ستون‌های خروجی Excel</legend>{headers.map((h,i)=><label key={i}><input type="checkbox" checked={columns.includes(i)} onChange={()=>setColumns(v=>v.includes(i)?v.filter(x=>x!==i):[...v,i])}/>{h} </label>)}</fieldset><button className="primary" disabled={!canDownloadSummary(selected.length,busy,columns.length)} onClick={()=>void operate('summary')}>دریافت Excel انتخاب‌ها</button><p className="excel-compact-note">خروجی فقط شامل انتخاب‌هاست؛ سوابق باطل‌شده حفظ می‌شوند.</p></>:<section className="excel-identifiers">
   <label className="excel-default-identifier">شناسه پیش‌فرض کالا/خدمت<input dir="ltr" value={defaultId} disabled={busy} onChange={e=>{setDefaultId(e.target.value);setDefaultReady(true);}}/></label><p className="excel-compact-note">شناسه کالاها را پیش از دریافت خروجی بررسی کنید.</p>{!defaultReady&&<p role="status">در انتظار شناسهٔ ذخیره‌شده؛ یا مقدار این خروجی را وارد کنید.</p>}
   <button disabled={busy||!ready} onClick={()=>setItems(v=>v.map(x=>x.source.startsWith('پیش‌فرض')?{...x,value:defaultId}:x))}>اعمال پیش‌فرض به ردیف‌های بدون شناسه</button>
   <div className="table-scroll excel-table-scroll"><table className="excel-table identifier-table"><thead><tr><th>شماره صورتحساب / ردیف</th><th>شرح</th><th>شناسه کالا / خدمت (۱۳ رقم)</th><th title="منشأ مقدار شناسه">منبع</th></tr></thead><tbody>{ready&&items.map((x,i)=><tr key={x.invoiceId+':'+x.lineNumber}><td dir="ltr">{x.number} / {x.lineNumber}</td><td>{x.name}</td><td><input aria-label={'شناسه ردیف '+(i+1)} dir="ltr" disabled={busy} value={x.value} onChange={e=>setItems(v=>identifierChange(v,i,e.target.value))}/></td><td>{x.source}</td></tr>)}</tbody></table></div>
   <div className="customer-toolbar excel-download-actions"><button className="primary" disabled={busy||!ready} onClick={()=>void operate('tax')}>جزئیات مودیان</button><button className="primary" disabled={busy||!ready} onClick={()=>void operate('tax-details')}>اطلاعات کل مودیان</button></div>
  </section>}
  </section>
  {mode==='summary'&&<section className="excel-functional-group"><h3>پیش‌نمایش فایل و سوابق</h3><p className="excel-compact-note">فایل XLSX؛ پذیرش بر اساس فضای موقت و ظرفیت امن پردازش است. فایل اصلی تغییر نمی‌کند؛ فرمول‌ها اجرا نمی‌شوند.</p><div className="excel-file-actions"><input aria-label="فایل Excel آزمایشی" type="file" accept=".xlsx" disabled={busy} onChange={e=>{generation.current++;setFile(e.target.files?.[0]??null);setWorkbook(null);setPreviewQuery(initialPreviewQuery);}}/><button disabled={busy||!file} onClick={()=>void upload('preview')}>پیش‌نمایش و بررسی جزئیات</button></div>
   {workbook&&<><WorkbookPreviewTools key={JSON.stringify(previewQuery)} book={workbook} query={previewQuery} blocked={busy} onApply={q=>void upload('preview',q)}/><p>نمایش {workbook.rows.length} از {workbook.totalRows??workbook.rows.length} ردیف فایل؛ خروجی پیش‌نمایش با همین فیلتر و ترتیب ساخته می‌شود.</p><p role="status">{workbook.report}</p><p>جمع معتبر بدون ابطال: <bdi dir="ltr">{excelCell(workbook.validTotal,10)}</bdi> ریال</p><p>{workbook.limits}</p><div className="table-scroll excel-table-scroll"><table className="excel-table"><thead><tr>{workbook.headers.map((h,i)=><th key={i}>{h}</th>)}<th>خطا / تعارض</th></tr></thead><tbody>{workbook.rows.slice(previewPage*100,(previewPage+1)*100).map(row=><WorkbookPreviewRow key={row.excelRow} row={row}/>)}</tbody></table></div><button disabled={busy||previewPage===0} onClick={()=>setPreviewPage(v=>v-1)}>۱۰۰ ردیف قبل</button><button disabled={busy||(previewPage+1)*100>=workbook.rows.length} onClick={()=>setPreviewPage(v=>v+1)}>۱۰۰ ردیف بعد</button><button disabled={busy||columns.length===0} onClick={()=>void upload('summary-export')}>دریافت گزارش ستون‌های انتخابی از پیش‌نمایش</button>
    <p>{workbook.details.report}</p><select aria-label="برگه جزئیات" value={sheet} onChange={e=>setSheet(e.target.value)}>{workbook.details.sheets.map(s=><option key={s.sheetName} value={s.sheetName}>{s.sheetName}</option>)}</select>{detail&&<details><summary>متن اصلی و اقلام برگه {detail.sheetName} — فقط خواندنی</summary>{detail.issues.map((s,i)=><p key={i}>{s}</p>)}<table><tbody>{Object.entries(detail.cells).map(([address,text])=><tr key={address}><th dir="ltr">{address}</th><td>{text}</td></tr>)}</tbody></table>{detail.items.map((row,i)=><p key={i}>ردیف {row.excelRow}: {Object.entries(row.cells).map(([k,v])=>k+': '+v).join(' | ')}</p>)}</details>}
   </>}
   <p className="excel-compact-note">ثبت و همگام‌سازی نیازمند مجوز و پیش‌نیازهای تأییدشدهٔ بخش پیشرفته است.</p>
  </section>}
  <ExcelPersistencePanel onProducts={setSavedProducts} mode={mode} file={file} selected={excelSelection(selected)} invoiceStatuses={selected.map(r=>({id:r.id,status:r.status}))} items={items} defaultValue={defaultId} onDefault={value=>{setDefaultId(value);setDefaultReady(true);}} onCancel={()=>{generation.current++;setSelected([]);setItems([]);setReady(false);}} onTemplate={()=>void operate('invoice')} blocked={operationBusy} onBlocked={setPersistenceBlocked} columns={columns}/>
  {busy&&<p role="status">در حال اعتبارسنجی و ساخت فایل…</p>}{error&&<p role="alert">{error}</p>}{message&&<p role="status">{message}</p>}
 </section>;
}
