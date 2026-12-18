import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import MultiValueFilter from './MultiValueFilter';
import {InvoicePrintPreview,isPrintSheet} from './InvoicePrintPreview';
import type {Sheet} from './InvoicePrintPreview';

export type ColumnFilter={column:number;text:string;exact:string|null;from:string;to:string;values?:string[]|null};
export type ReportQuery={search:string;year:string;period:string;taxStatus:string;source:string;onlyProblems:boolean;filters:ColumnFilter[];sortColumn:number;descending:boolean;page:number;pageSize:number};
export type ReportRow={key:string;revision:string|null;source:'Application'|'Historical';invoiceId:string|null;historyId:string|null;values:string[];cancelled:boolean;accepted:boolean;isDuplicate:boolean;problem:string;hasStoredDetails:boolean;lifecycle:string|null;canOpen:boolean;localTaxStatus?:string|null};
export type ReportData={readOnly:true;token:string;headers:string[];choices:string[][];matched:string;validCount:string;cancelledCount:string;problemCount:string;validTotal:string;page:string;pageSize:string;rows:ReportRow[]};
const initial:ReportQuery={search:'',year:'',period:'',taxStatus:'',source:'',onlyProblems:false,filters:[],sortColumn:2,descending:false,page:0,pageSize:50};
export function reportExportBody(query:ReportQuery,token:string,columns:number[],selected:string[],all:boolean){
 return {query,token,columns:[...columns],keys:all?null:[...selected]};
}
export const allReportColumns=(headers:string[])=>headers.map((_,i)=>i);
const reportStatusCaption=(value:string)=>value==='اعلام شده'?'ارسال شده':value==='اعلام نشده'?'ارسال نشده':value;
export function canViewReportRow(row:ReportRow){return row.source==='Historical'?typeof row.historyId==='string'&&/^[1-9][0-9]*$/.test(row.historyId):row.canOpen&&row.invoiceId!==null;}
export async function readHistoricalInvoice(id:string,signal?:AbortSignal):Promise<Sheet>{
 if(!/^[1-9][0-9]*$/.test(id)||id.length>19||BigInt(id)>9223372036854775807n)throw Error('شناسهٔ سابقه معتبر نیست.');
 const r=await fetch('/api/sandbox/excel/history/'+encodeURIComponent(id)+'/print-preview',{method:'GET',credentials:'same-origin',cache:'no-store',signal});
 const v=await r.json();if(!r.ok)throw Error(v.error??'سابقهٔ تاریخی دریافت نشد.');
 if(!isPrintSheet(v,'historical:'+id)||!['Historical','Cancelled'].includes(v.status)||!['HistoricalSummary','HistoricalDetail'].includes(v.documentKind??'')||(v.documentKind==='HistoricalSummary'&&v.rows.length!==0))throw Error('اطلاعات تأییدشدهٔ سابقه در دسترس نیست.');
 return v;
}
const historicalSellerLabels:Record<string,string>={CompanyName:'نام',HistoricalIdentifier:'شناسهٔ اصلی (تاریخی)',NationalIdentifier:'شناسه ملی',Province:'استان',County:'شهرستان (تاریخی)',City:'شهر',PostalCode:'کد پستی',Address:'نشانی',Phone:'تلفن'};
export function HistoricalInvoiceView({sheet}:{sheet:Sheet}){
 const fields=(title:string,values:Record<string,string>,labels:Record<string,string>={})=><section><h4>{title}</h4><dl className="customer-form-grid">{Object.entries(values).map(([key,value])=><div key={key}><dt>{labels[key]??key}</dt><dd><bdi>{value||'—'}</bdi></dd></div>)}</dl></section>;
 return <>
  <p role="status">{sheet.status==='Cancelled'?'باطل‌شده — فاقد اعتبار فروش':'سابقهٔ تاریخی — فقط خواندنی'}</p>
  {sheet.caution&&<p role="alert">{sheet.caution}</p>}
  {fields('اطلاعات فاکتور',{'شماره فاکتور':sheet.number??'','تاریخ':sheet.date,'قرارداد':sheet.contract,'شرح':sheet.description})}
  {fields('فروشندهٔ ثبت‌شده',sheet.seller,historicalSellerLabels)}{fields('خریدار ثبت‌شده',sheet.buyer)}
  {sheet.documentKind==='HistoricalSummary'?<p>فقط خلاصه موجود است؛ اطلاعات فروشنده و اقلامِ ناموجود ساخته نمی‌شوند.</p>:<>
   <h4>اقلام ثبت‌شده</h4>{sheet.rows.length===0?<p>اقلامی در این سابقه ثبت نشده است.</p>:<div className="table-scroll"><table className="customer-table report-table"><thead><tr>{['ردیف','کد کالا','شرح کالا','مقدار','واحد','قیمت واحد','مبلغ کل','تخفیف','خالص','مالیات','جمع (ریال)'].map(label=><th key={label}>{label}</th>)}</tr></thead><tbody>{sheet.rows.map((row,i)=><tr key={i}>{row.map((value,c)=><td key={c}><bdi dir={c===2||c===4?'auto':'ltr'}>{value}</bdi></td>)}</tr>)}</tbody></table></div>}
  </>}
  {fields('مبالغ ثبت‌شده (ریال)',Object.fromEntries(['جمع کالاها','تخفیف','خالص','مالیات','مبلغ نهایی'].map((label,i)=>[label,sheet.totals[i]])))}
  {sheet.amountWords&&<p>{sheet.amountWords}</p>}{fields('توضیحات و بانک',{'یادداشت':sheet.notes,'اطلاعات بانکی':sheet.bankText??''})}
 </>;
}
export function HistoricalInvoiceDetails({id,onClose,onEvidence,onPrint}:{id:string;onClose:()=>void;onEvidence?:()=>void;onPrint?:()=>void}){
 const dialog=useRef<HTMLDialogElement>(null),[attempt,setAttempt]=useState(0);
 const [state,setState]=useState<{key:string;sheet?:Sheet;error?:string}|null>(null),key=JSON.stringify({id,attempt});
 useEffect(()=>{dialog.current?.showModal();},[]);
 useEffect(()=>{const c=new AbortController();void readHistoricalInvoice(id,c.signal).then(sheet=>{if(!c.signal.aborted)setState({key,sheet});}).catch(e=>{if(!c.signal.aborted)setState({key,error:e instanceof Error?e.message:'سابقه دریافت نشد.'});});return()=>c.abort();},[key,id]);
 const current=state?.key===key?state:null;
 return <dialog ref={dialog} className="invoice-dialog customer-modal-editor" aria-labelledby="historical-detail-heading" onCancel={e=>{e.preventDefault();onClose();}}>
  <h3 id="historical-detail-heading">مشاهدهٔ فاکتور تاریخی</h3><div className="customer-toolbar"><button type="button" onClick={onClose}>بازگشت به گزارش</button><button type="button" disabled={!current} onClick={()=>setAttempt(n=>n+1)}>بازخوانی</button>{current?.sheet&&onPrint&&<button type="button" onClick={onPrint}>پیش‌نمایش چاپ</button>}{current?.sheet?.documentKind==='HistoricalDetail'&&onEvidence&&<button type="button" onClick={onEvidence}>مشاهدهٔ متن اصلی سابقه</button>}</div>
  {!current&&<p role="status">در حال دریافت سابقه…</p>}{current?.error&&<p role="alert">{current.error}</p>}{current?.sheet&&<HistoricalInvoiceView sheet={current.sheet}/>}
 </dialog>;
}
export function ReportExportOptions({headers,columns,selectedCount,busy,error,onChange,onExport,onClose,onDisplay}:{headers:string[];columns:number[];selectedCount:number;busy:boolean;error:string;onChange:(v:number[])=>void;onExport:()=>void;onClose:()=>void;onDisplay:()=>void}){
 return <form onSubmit={e=>{e.preventDefault();if(columns.length&&selectedCount&&!busy)onExport();}}>
  <h3 id="custom-export-heading">خروجی سفارشی</h3><p>{selectedCount} فاکتور انتخاب‌شده؛ ستون‌های مورد نیاز را نگه دارید.</p>
  <fieldset className="report-export-columns" disabled={busy}><legend>ستون‌های فایل Excel</legend>{headers.map((header,i)=><label key={i}><input type="checkbox" checked={columns.includes(i)} onChange={()=>onChange(columns.includes(i)?columns.filter(c=>c!==i):[...columns,i].sort((a,b)=>a-b))}/>{header}</label>)}</fieldset>
  {columns.length===0&&<p role="alert">حداقل یک ستون انتخاب کنید.</p>}{error&&<p role="alert">{error}</p>}
  <div className="customer-toolbar"><button type="button" disabled={busy} onClick={()=>onChange(allReportColumns(headers))}>همهٔ ستون‌ها</button><button type="button" disabled={busy||columns.length===0} onClick={onDisplay}>نمایش همین ستون‌ها در جدول</button></div>
  <div className="customer-toolbar"><button type="submit" className="primary" disabled={busy||columns.length===0||selectedCount===0}>{busy?'در حال ساخت فایل…':'دریافت Excel انتخاب‌ها'}</button><button type="button" disabled={busy} onClick={onClose}>انصراف</button></div>
 </form>;
}
export const columnKind=(column:number)=>[0,1,4].includes(column)?'exact':[3,5,6].includes(column)?'text':column===7?'date':'number';
export function reportCell(value:string,column:number){return column>=8&&column<=10?value.replace(/^(-?)([0-9]+)(.*)$/,(_,sign,digits,tail)=>sign+digits.replace(/\B(?=([0-9]{3})+(?![0-9]))/g,'٬')+tail):value;}
export function validReport(v:unknown):v is ReportData{
 const d=v as ReportData|null;
 return !!d&&d.readOnly===true&&typeof d.token==='string'&&/^[A-F0-9]{64}$/i.test(d.token)&&Array.isArray(d.headers)&&d.headers.length===12&&d.headers.every(x=>typeof x==='string')&&
  Array.isArray(d.choices)&&d.choices.length===12&&d.choices.every(x=>Array.isArray(x)&&x.every(v=>typeof v==='string'))&&
  ['matched','validCount','cancelledCount','problemCount','page','pageSize'].every(k=>typeof d[k as keyof ReportData]==='string'&&/^[0-9]+$/.test(d[k as keyof ReportData] as string)&&BigInt(d[k as keyof ReportData] as string)<=2147483647n)&&
  typeof d.validTotal==='string'&&/^[0-9]+$/.test(d.validTotal)&&Array.isArray(d.rows)&&d.rows.length<=100&&d.rows.every(r=>
   r&&/^(Application|Historical):-?[0-9]+$/.test(r.key)&&['Application','Historical'].includes(r.source)&&[r.revision,r.invoiceId,r.historyId].every(x=>x===null||typeof x==='string'&&/^-?[0-9]+$/.test(x))&&
   Array.isArray(r.values)&&r.values.length===12&&r.values.every(x=>typeof x==='string')&&(r.localTaxStatus===undefined||r.localTaxStatus===null||typeof r.localTaxStatus==='string')&&typeof r.problem==='string'&&['accepted','cancelled','isDuplicate','hasStoredDetails','canOpen'].every(k=>typeof r[k as keyof ReportRow]==='boolean'))&&new Set(d.rows.map(r=>r.key)).size===d.rows.length;
}
export function ReportColumnFilterPopover({criterion,title,choices,anchor,busy,error,onChange,onApply,onClear,onClose}:{criterion:ColumnFilter;title:string;choices:string[];anchor:HTMLButtonElement;busy:boolean;error:string;onChange:(value:ColumnFilter)=>void;onApply:()=>void;onClear:()=>void;onClose:()=>void}){
 const panel=useRef<HTMLDivElement>(null),close=useRef(onClose);close.current=onClose;
 useLayoutEffect(()=>{
  const node=panel.current;if(!node)return;
  node.showPopover();
  function position(){
   if(!node)return;const rect=anchor.getBoundingClientRect();
   if(!anchor.isConnected||rect.bottom<0||rect.top>window.innerHeight||rect.right<0||rect.left>window.innerWidth){close.current();return;}
   node.style.left=Math.max(8,Math.min(rect.right-node.offsetWidth,window.innerWidth-node.offsetWidth-8))+'px';
   node.style.top=Math.max(8,Math.min(rect.bottom+4+node.offsetHeight<=window.innerHeight?rect.bottom+4:rect.top-node.offsetHeight-4,window.innerHeight-node.offsetHeight-8))+'px';
  }
  position();node.querySelector<HTMLElement>('input,select')?.focus();
  const resize=new ResizeObserver(position);resize.observe(node);
  window.addEventListener('resize',position);window.addEventListener('scroll',position,true);
  return()=>{resize.disconnect();window.removeEventListener('resize',position);window.removeEventListener('scroll',position,true);};
 },[anchor]);
 const kind=columnKind(criterion.column);
 return <div ref={panel} popover="auto" role="dialog" aria-label={'فیلتر '+title} className="report-filter-popover" dir="rtl" onToggle={e=>{if(e.newState==='closed'&&e.currentTarget.isConnected)onClose();}} onKeyDown={e=>{if(e.key==='Escape')anchor.focus();}}>
  <form onSubmit={e=>{e.preventDefault();if(!busy)onApply();}}><fieldset disabled={busy}>{(kind==='number'||kind==='date')&&<legend>فیلتر {title}</legend>}
   {(kind==='text'||kind==='exact')&&<MultiValueFilter showActions={false} label={title} choices={choices} selected={criterion.values??(criterion.exact===null?null:[criterion.exact])} caption={v=>criterion.column===4?reportStatusCaption(v):reportCell(v,criterion.column)} onChange={values=>onChange({...criterion,text:'',exact:null,values})}/>}
   {(kind==='text'||kind==='exact')?null:<><label>{kind==='date'?'از تاریخ':criterion.column===11?'از درصد':criterion.column===2?'از شماره':'از مبلغ'}<input dir="ltr" inputMode={kind==='number'?'decimal':undefined} value={criterion.from} placeholder={kind==='date'?'1405/01/01':''} onChange={e=>onChange({...criterion,from:e.target.value})}/></label><label>{kind==='date'?'تا تاریخ':criterion.column===11?'تا درصد':criterion.column===2?'تا شماره':'تا مبلغ'}<input dir="ltr" inputMode={kind==='number'?'decimal':undefined} value={criterion.to} placeholder={kind==='date'?'1405/12/29':''} onChange={e=>onChange({...criterion,to:e.target.value})}/></label><small>{criterion.column===11?'درصد بدون علامت %؛ مثلاً ۹٫۵':'هر دو حد شامل بازه هستند.'}</small></>}
   {error&&<p role="alert">{error}</p>}<div className="report-filter-actions"><button type="submit">اعمال</button><button type="button" onClick={onClear}>پاک کردن فیلتر</button><button type="button" onClick={()=>{onClose();anchor.focus();}}>بستن</button></div>
  </fieldset></form>
 </div>;
}
export function ReportTable({data,columns,selected,onSelect,onOpen,onSort,onFilter,onPrint,disabled=false,sortColumn=2,descending=false,filteredColumns=[],filterColumn=null}:{data:ReportData;columns:number[];selected:string[];onSelect:(key:string)=>void;onOpen:(row:ReportRow)=>void;onSort:(column:number)=>void;onFilter:(column:number,anchor:HTMLButtonElement)=>void;onPrint?:(row:ReportRow)=>void;disabled?:boolean;sortColumn?:number;descending?:boolean;filteredColumns?:number[];filterColumn?:number|null}){
 const weights=[4,4,6,13,7,6,16,8,11,10,11,4],total=17+columns.reduce((sum,c)=>sum+weights[c],0),width=(weight:number)=>({width:weight/total*100+'%'});
 return <div className="table-scroll excel-table-scroll"><table className="excel-table report-table report-compact"><caption>فاکتورهای برنامه و سوابق تاریخی</caption>
  <colgroup><col style={width(3)}/><col style={width(6)}/>{columns.map(c=><col key={c} style={width(weights[c])}/>)}<col style={width(8)}/></colgroup>
  <thead><tr><th>انتخاب</th><th>نوع / وضعیت</th>{columns.map(c=><th key={c} aria-sort={c===sortColumn?(descending?'descending':'ascending'):'none'}><button className="report-sort-button" type="button" disabled={disabled} onClick={()=>onSort(c)}>{data.headers[c]}{c===sortColumn?(descending?' ▼':' ▲'):''}</button><button className="report-filter-button" type="button" aria-pressed={filteredColumns.includes(c)} aria-expanded={filterColumn===c} aria-haspopup="dialog" aria-label={'فیلتر '+data.headers[c]} title={filteredColumns.includes(c)?'فیلتر فعال — '+data.headers[c]:'فیلتر '+data.headers[c]} disabled={disabled} onClick={e=>onFilter(c,e.currentTarget)}><svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true"><path d="M3 4h18l-7 8v7l-4 2v-9z"/></svg></button></th>)}<th>مشاهده</th></tr></thead>
  <tbody>{data.rows.map(row=><tr key={row.key} className={row.accepted?(row.cancelled?'report-cancelled':''):'report-problem'} title={row.problem||undefined} onDoubleClick={()=>!disabled&&onOpen(row)}><td><input type="checkbox" disabled={disabled} checked={selected.includes(row.key)} aria-label={'انتخاب '+row.values[2]+' '+(row.source==='Application'?'برنامه':'تاریخی')} onChange={()=>onSelect(row.key)}/></td><td>{row.source==='Historical'?'تاریخی':row.cancelled?'باطل‌شده':'صادرشده'}{!row.accepted&&<small role="status">نیازمند بررسی</small>}</td>{columns.map(c=><td key={c}><bdi dir={[3,4,5,6].includes(c)?'auto':'ltr'}>{reportCell(row.values[c],c)}</bdi></td>)}<td><button type="button" disabled={disabled||!row.canOpen} onClick={()=>onOpen(row)}>مشاهده</button>{onPrint&&<button type="button" disabled={disabled||row.invoiceId===null&&row.historyId===null} onClick={()=>onPrint(row)}>چاپ / PDF</button>}{!row.canOpen&&row.source==='Historical'&&<small>فقط خلاصه</small>}</td></tr>)}</tbody>
 </table></div>;
}
export default function UnifiedInvoiceReport({active,onOpen}:{active:boolean;onOpen:(id:string)=>void}){
 const [query,setQuery]=useState(initial),[search,setSearch]=useState(''),[reload,setReload]=useState(0),[state,setState]=useState<{key:string;data?:ReportData;error?:string}|null>(null);
 const [selected,setSelected]=useState<string[]>([]),[columns,setColumns]=useState<number[]>(()=>{try{const v=JSON.parse(localStorage.getItem('tandis.reportColumns')??'null');if(Array.isArray(v)&&v.length>0&&v.every(x=>Number.isInteger(x)&&x>=0&&x<12)&&new Set(v).size===v.length)return v.sort((a,b)=>a-b);}catch{/* A missing UI preference is not report data. */}return Array.from({length:12},(_,i)=>i);});
 const [criterion,setCriterion]=useState<ColumnFilter|null>(null),[busy,setBusy]=useState(false),[error,setError]=useState(''),[message,setMessage]=useState('');
 const filterAnchor=useRef<HTMLButtonElement|null>(null);
 const [detail,setDetail]=useState<{cells:Record<string,string>;items:{excelRow:string;cells:Record<string,string>}[]}|null>(null);
 const [historical,setHistorical]=useState<ReportRow|null>(null);
 useEffect(()=>{if(!active)setHistorical(null);},[active]);
 const [print,setPrint]=useState<{id:string;source:'application'|'historical'}|null>(null);
 const [exportOpen,setExportOpen]=useState(false),[exportColumns,setExportColumns]=useState<number[]>([]);
 const exportDialog=useRef<HTMLDialogElement>(null);
 useEffect(()=>{if(exportOpen)exportDialog.current?.showModal();},[exportOpen]);
 useEffect(()=>{if(!active)setExportOpen(false);},[active]);
 function openPrint(row:ReportRow){if(row.historyId!==null)setPrint({id:row.historyId,source:'historical'});else if(row.invoiceId!==null)setPrint({id:row.invoiceId,source:'application'});}
 const request=useRef(0),action=useRef(false);const key=JSON.stringify({query,reload}),current=state?.key===key?state:null,data=current?.data;
 const loading=!current,disabled=busy||loading;
 function change(next:ReportQuery){setSelected([]);setMessage('');setQuery({...next,page:0});}
 useEffect(()=>{if(!active||query.search===search)return;const timer=setTimeout(()=>{setSelected([]);setQuery(q=>({...q,search,page:0}));},250);return()=>clearTimeout(timer);},[active,search,query.search]);
 useEffect(()=>{try{localStorage.setItem('tandis.reportColumns',JSON.stringify(columns));}catch{/* Report export still uses explicit columns. */}},[columns]);
 useEffect(()=>{
  if(!active)return;const c=new AbortController(),n=++request.current;
  void fetch('/api/sandbox/reports/summary/query',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(query),signal:c.signal}).then(async r=>{const v=await r.json();if(!r.ok)throw Error(v.error??'گزارش دریافت نشد.');if(!validReport(v))throw Error('پاسخ گزارش معتبر نیست.');if(n===request.current&&!c.signal.aborted)setState({key,data:v});}).catch(e=>{if(n===request.current&&!c.signal.aborted)setState({key,error:e.message});});
  return()=>{c.abort();request.current++;};
 },[active,key]);
 async function applyColumn(){if(!criterion||action.current)return;action.current=true;setBusy(true);setError('');try{
  const r=await fetch('/api/sandbox/reports/summary/filter',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify(criterion)});const v=await r.json();if(!r.ok)throw Error(v.error??'فیلتر معتبر نیست.');
  change({...query,filters:[...query.filters.filter(f=>f.column!==criterion.column),criterion]});setCriterion(null);
 }catch(e){setError((e as Error).message);}finally{action.current=false;setBusy(false);}}
 async function exportRows(all:boolean,outputColumns=columns){if(!data||disabled||action.current||outputColumns.length===0||(!all&&selected.length===0))return;action.current=true;setBusy(true);setError('');setMessage('');try{
  const r=await fetch('/api/sandbox/reports/summary/export',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify(reportExportBody(query,data.token,outputColumns,selected,all))});
  if(!r.ok){const v=await r.json();throw Error(v.error??'خروجی ساخته نشد.');}const url=URL.createObjectURL(await r.blob());const a=document.createElement('a');a.href=url;a.download='گزارش فاکتور کل.xlsx';a.click();setTimeout(()=>URL.revokeObjectURL(url),1000);setMessage('فایل دریافت شد.');if(!all)setExportOpen(false);
 }catch(e){setError((e as Error).message);}finally{action.current=false;setBusy(false);}}
 async function open(row:ReportRow){if(disabled)return;if(row.invoiceId!==null&&row.canOpen){onOpen(row.invoiceId);return;}if(!row.hasStoredDetails||row.historyId===null)return;setBusy(true);setError('');try{
  const r=await fetch('/api/sandbox/excel/history/'+encodeURIComponent(row.historyId),{credentials:'same-origin',cache:'no-store'});const v=await r.json();if(!r.ok)throw Error(v.error??'جزئیات خوانده نشد.');
  const d=v.snapshot;if(!d||!d.cells||!Array.isArray(d.items)||Object.values(d.cells).some(x=>typeof x!=='string')||d.items.some((i:{cells:unknown})=>!i.cells||Object.values(i.cells).some(x=>typeof x!=='string')))throw Error('جزئیات ذخیره‌شده معتبر نیست.');setDetail(d);
 }catch(e){setError((e as Error).message);}finally{setBusy(false);}}
 if(!active)return null;
 return <section className="card customers unified-report" aria-busy={disabled}>
  <div className="customer-toolbar unified-report-filters"><label>جستجو<input type="search" maxLength={128} disabled={busy} value={search} onChange={e=>setSearch(e.target.value)}/></label>
   <label>سال<select value={query.year} disabled={disabled} onChange={e=>change({...query,year:e.target.value})}><option value="">همه</option>{data?.choices[0].filter(Boolean).map(v=><option key={v}>{v}</option>)}</select></label>
   <label>دوره<select value={query.period} disabled={busy} onChange={e=>change({...query,period:e.target.value})}><option value="">همه</option>{['اول','دوم','سوم','چهارم'].map((v,i)=><option key={v} value={String(i+1)}>{v}</option>)}</select></label>
   <label>وضعیت محلی مؤدیان<select value={query.taxStatus} disabled={disabled} onChange={e=>change({...query,taxStatus:e.target.value})}><option value="">همه</option>{data?.choices[4].filter(Boolean).map(v=><option key={v} value={v}>{reportStatusCaption(v)}</option>)}</select></label>
   <label>نوع سابقه<select value={query.source} disabled={busy} onChange={e=>change({...query,source:e.target.value})}><option value="">همه</option><option value="Application">برنامه</option><option value="Historical">تاریخی</option></select></label>
   <div className="unified-filter-actions"><label className="unified-problems-toggle"><input type="checkbox" disabled={busy} checked={query.onlyProblems} onChange={e=>change({...query,onlyProblems:e.target.checked})}/>فقط مسئله‌دار</label>
    <div className="unified-filter-buttons"><button type="button" disabled={busy} onClick={()=>{setSearch('');change(initial);setCriterion(null);setError('');}}>پاک‌کردن فیلترها</button><button type="button" disabled={busy} onClick={()=>{setSelected([]);setReload(n=>n+1);}}>بازخوانی</button></div>
   </div></div>
  {query.filters.length>0&&<div className="report-filter-tags">{query.filters.map(f=><button type="button" key={f.column} disabled={busy} onClick={()=>change({...query,filters:query.filters.filter(x=>x.column!==f.column)})}>{data?.headers[f.column]??'فیلتر ستون'} ×</button>)}</div>}
  {criterion&&data&&filterAnchor.current&&<ReportColumnFilterPopover key={criterion.column} criterion={criterion} title={data.headers[criterion.column]} choices={data.choices[criterion.column]} anchor={filterAnchor.current} busy={busy} error={error} onChange={setCriterion} onApply={()=>void applyColumn()} onClear={()=>{change({...query,filters:query.filters.filter(f=>f.column!==criterion.column)});setCriterion(null);}} onClose={()=>{setCriterion(null);setError('');}}/>}
  {loading&&<p role="status">در حال دریافت گزارش…</p>}{current?.error&&<p role="alert">{current.error}</p>}
  {data&&<><ReportTable data={{...data,headers:data.headers.map((v,c)=>c===4?'مؤدیان — ثبت محلی':v),rows:data.rows.map(r=>({...r,canOpen:r.source==='Historical'?canViewReportRow(r):r.canOpen,values:r.values.map((v,c)=>c===4?r.localTaxStatus??v:v)}))}} columns={columns} selected={selected} disabled={busy} sortColumn={query.sortColumn} descending={query.descending} filteredColumns={query.filters.map(f=>f.column)} filterColumn={criterion?.column} onSelect={k=>setSelected(v=>v.includes(k)?v.filter(x=>x!==k):[...v,k])} onOpen={r=>{if(r.source==='Historical')setHistorical(r);else void open(r);}} onPrint={openPrint} onSort={c=>{setMessage('');setQuery(q=>({...q,sortColumn:c,descending:q.sortColumn===c?!q.descending:false,page:0}));}} onFilter={(c,anchor)=>{filterAnchor.current=anchor;setError('');setCriterion(query.filters.find(f=>f.column===c)??{column:c,text:'',exact:null,from:'',to:''});}}/>
   {data.rows.length===0&&<p>رکوردی یافت نشد.</p>}
   <p className="report-totals">نمایش: {data.matched}؛ معتبر: {data.validCount}؛ باطل‌شده: {data.cancelledCount}؛ نیازمند بررسی: {data.problemCount}؛ جمع معتبر بدون ابطال: <bdi dir="ltr">{reportCell(data.validTotal,10)}</bdi> ریال</p>
   <div className="unified-report-footer">
    <div className="unified-footer-navigation">
     <div className="unified-pagination"><button type="button" disabled={disabled||query.page===0} onClick={()=>setQuery(q=>({...q,page:q.page-1}))}>قبلی</button><span>صفحه {query.page+1} از {Math.max(1,Math.ceil(Number(data.matched)/query.pageSize))}</span><button type="button" disabled={disabled||(query.page+1)*query.pageSize>=Number(data.matched)} onClick={()=>setQuery(q=>({...q,page:q.page+1}))}>بعدی</button></div>
     <label className="unified-page-size">تعداد در صفحه<select value={query.pageSize} disabled={disabled} onChange={e=>setQuery(q=>({...q,pageSize:Number(e.target.value),page:0}))}>{[25,50,100].map(n=><option key={n}>{n}</option>)}</select></label>
     <div className="unified-selection-actions"><button type="button" disabled={disabled||data.rows.length===0} onClick={()=>setSelected(v=>[...new Set([...v,...data.rows.map(r=>r.key)])])}>انتخاب همین صفحه</button><button type="button" disabled={busy||selected.length===0} onClick={()=>setSelected([])}>پاک‌کردن انتخاب</button></div>
    </div>
    <div className="unified-export-actions"><button type="button" className="primary" title="خروجی همهٔ نتایج با ستون‌های فعلی جدول" disabled={disabled||data.matched==='0'} onClick={()=>void exportRows(true)}>Excel همهٔ فاکتورهای فیلترشده</button><button type="button" title="انتخاب ستون‌های جدول و دریافت Excel ردیف‌های انتخاب‌شده" disabled={disabled} onClick={()=>{setExportColumns(allReportColumns(data.headers));setError('');setExportOpen(true);}}>ستون‌ها و Excel انتخاب‌ها ({selected.length})</button></div>
   </div>
   {data.problemCount!=='0'&&<p>ردیف‌های مسئله‌دار و باطل‌شده حذف نمی‌شوند و در جمع فروش معتبر منظور نمی‌شوند.</p>}</>}
  {historical?.historyId&&<HistoricalInvoiceDetails key={historical.historyId} id={historical.historyId} onClose={()=>setHistorical(null)} onPrint={()=>{setHistorical(null);openPrint(historical);}} onEvidence={historical.hasStoredDetails?()=>{setHistorical(null);void open(historical);}:undefined}/>}
  {detail&&<details open><summary>جزئیات تاریخی — فقط خواندنی</summary><button type="button" onClick={()=>setDetail(null)}>بستن جزئیات</button><table className="customer-table"><tbody>{Object.entries(detail.cells).map(([address,value])=><tr key={address}><th dir="ltr">{address}</th><td>{value}</td></tr>)}</tbody></table>{detail.items.map((item,i)=><div key={i}><h4>ردیف {item.excelRow}</h4><dl>{Object.entries(item.cells).map(([address,value])=><div key={address}><dt dir="ltr">{address}</dt><dd>{value}</dd></div>)}</dl></div>)}</details>}
  {exportOpen&&data&&<dialog ref={exportDialog} className="invoice-dialog report-export-dialog" aria-labelledby="custom-export-heading" onCancel={e=>{e.preventDefault();if(!busy)setExportOpen(false);}}>
   <ReportExportOptions headers={data.headers} columns={exportColumns} selectedCount={selected.length} busy={busy} error={error} onChange={setExportColumns} onExport={()=>void exportRows(false,exportColumns)} onClose={()=>setExportOpen(false)} onDisplay={()=>setColumns([...exportColumns])}/>
  </dialog>}
  {print&&<InvoicePrintPreview id={print.id} source={print.source} close={()=>setPrint(null)}/>}
  {busy&&<p role="status">در حال بررسی…</p>}{error&&<p role="alert">{error}</p>}{message&&<p role="status">{message}</p>}
 </section>;
}
