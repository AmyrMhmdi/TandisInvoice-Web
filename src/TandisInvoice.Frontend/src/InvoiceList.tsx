import {useEffect,useState} from 'react';
import type {FormEvent} from 'react';
import TableValueFilters from './TableValueFilters';

type Summary={id:string;number:string|null;status:'Draft'|'Issued'|'Cancelled';revision:string;
  buyer:Record<string,string|null>;date:string;persianDate:string|null;totals:Record<string,string>;finalRialsText:string;canReopen:boolean;taxStatusAvailable?:boolean;taxStatusOriginal?:string|null;localTaxStatus?:string|null};
type Page={items:Summary[];nextCursor:string|null;hasMore:boolean;choices?:{names:string[];statuses:string[]}};
type Filters={search:string;status:string;from:string;to:string;pageSize:string;names:string;statuses:string};
const initial:Filters={search:'',status:'',from:'',to:'',pageSize:'25',names:'null',statuses:'null'};
const statusLabel={Draft:'پیش‌نویس',Issued:'صادرشده',Cancelled:'باطل‌شده'};
export function invoiceListTaxStatus(row:Pick<Summary,'status'|'localTaxStatus'|'taxStatusAvailable'|'taxStatusOriginal'>){
 return row.status!=='Issued'?'—':row.localTaxStatus??(row.taxStatusAvailable?'وضعیت قدیمی: '+(row.taxStatusOriginal??''):'در دسترس نیست');
}
export default function InvoiceList({active,onOpen,onNew}:{active:boolean;onOpen:(id:string)=>void;onNew:()=>void}){
  const [draft,setDraft]=useState(initial),[filters,setFilters]=useState(initial);
  const [cursors,setCursors]=useState<(string|null)[]>([null]),[reload,setReload]=useState(0);
  const [state,setState]=useState<{key:string;page?:Page;error?:string}|null>(null);
  const [selected,setSelected]=useState('');
  const [showTechnical,setShowTechnical]=useState(false);
  const before=cursors[cursors.length-1];
  const key=JSON.stringify({filters,before,reload});const current=state?.key===key?state:null;
  useEffect(()=>{
    if(!active)return;
    const controller=new AbortController();setState(null);
    const query=new URLSearchParams({...filters,facets:'1'});if(before!==null)query.set('beforeId',before);
    void fetch('/api/sandbox/invoices?'+query.toString(),{credentials:'same-origin',cache:'no-store',signal:controller.signal})
      .then(async response=>{
        const value=await response.json() as Page&{error?:string};
        if(!response.ok)throw new Error(response.status===401||response.status===403?'ورود ویندوز و میزبان SQL آزمایشیِ فعال لازم است.':value.error||'فهرست دریافت نشد.');
        if(!Array.isArray(value.items)||typeof value.hasMore!=='boolean'||(value.nextCursor!==null&&typeof value.nextCursor!=='string')||
          value.items.some(row=>typeof row.id!=='string'||! /^-?[0-9]+$/.test(row.id)||typeof row.revision!=='string'||
            !['Draft','Issued','Cancelled'].includes(row.status)||typeof row.finalRialsText!=='string'||!row.buyer||typeof row.canReopen!=='boolean'||
            (row.taxStatusAvailable!==undefined&&typeof row.taxStatusAvailable!=='boolean')||[row.localTaxStatus,row.taxStatusOriginal].some(x=>x!==undefined&&x!==null&&typeof x!=='string')))
          throw new Error('پاسخ فهرست معتبر نیست؛ شناسه‌ها باید رشته باشند.');
        if(!controller.signal.aborted){setState({key,page:value});setSelected(id=>value.items.some(row=>row.id===id)?id:value.items[0]?.id??'');}
      }).catch(error=>{if(!controller.signal.aborted)setState({key,error:error instanceof Error?error.message:'دریافت فهرست انجام نشد.'});});
    return ()=>controller.abort();
  },[active,key,before,filters]);
  function search(event:FormEvent){event.preventDefault();setFilters({...draft});setCursors([null]);setReload(value=>value+1);}
  const selectedRow=current?.page?.items.find(row=>row.id===selected);
  return <section className="card customers invoice-list" aria-labelledby="invoice-list-heading" hidden={!active}>
    <h2 id="invoice-list-heading">فاکتورها</h2>
    <div hidden><div className="customer-toolbar"><button type="button" onClick={onNew}>فاکتور جدید</button><button type="button" disabled={!selectedRow?.canReopen} onClick={()=>selectedRow&&onOpen(selectedRow.id)}>بازکردن فاکتور انتخاب‌شده</button></div></div>
    <form onSubmit={search} className="customer-toolbar invoice-list-filters">
      <label>جستجو<input type="search" maxLength={128} value={draft.search} onChange={e=>setDraft({...draft,search:e.target.value})}/></label>

      <label>از تاریخ شمسی<input dir="ltr" placeholder="1405/01/01" value={draft.from} onChange={e=>setDraft({...draft,from:e.target.value})}/></label>
      <label>تا تاریخ شمسی<input dir="ltr" placeholder="1405/12/29" value={draft.to} onChange={e=>setDraft({...draft,to:e.target.value})}/></label>
      <label>تعداد در صفحه<select value={draft.pageSize} onChange={e=>setDraft({...draft,pageSize:e.target.value})}>{['25','50','100'].map(value=><option key={value}>{value}</option>)}</select></label>
      <button type="submit">جستجو / تازه‌سازی</button>
    </form>
    {current?.page?.choices&&<TableValueFilters fields={[{key:'names',label:'خریدار',choices:current.page.choices.names},{key:'statuses',label:'وضعیت',choices:current.page.choices.statuses,caption:v=>statusLabel[v as keyof typeof statusLabel]??v}]} value={{names:JSON.parse(filters.names),statuses:JSON.parse(filters.statuses)}} onApply={values=>{const next={...draft,names:JSON.stringify(values.names??null),statuses:JSON.stringify(values.statuses??null)};setDraft(next);setFilters(next);setSelected('');setCursors([null]);}}/>}
    <details hidden><summary>اطلاعات تکمیلی</summary><label><input type="checkbox" checked={showTechnical} onChange={e=>setShowTechnical(e.target.checked)}/>نمایش شناسهٔ داخلی و نسخه</label></details>
    {!current&&<p role="status">در حال دریافت فهرست…</p>}{current?.error&&<p role="alert">{current.error}</p>}
    {current?.page&&<><div className="customer-table-scroll"><table className="customer-table"><caption>صفحهٔ {cursors.length} — {current.page.items.length} رکورد</caption>
      <thead><tr>{['وضعیت','شماره فاکتور','تاریخ شمسی','خریدار','مبلغ نهایی (ریال)','مؤدیان — ثبت محلی','عملیات',...(showTechnical?['شناسهٔ داخلی','نسخه']:[])].map(label=><th key={label}>{label}</th>)}</tr></thead>
      <tbody>{current.page.items.map(row=><tr key={row.id} tabIndex={0} aria-selected={row.id===selected} onClick={()=>setSelected(row.id)} onDoubleClick={event=>{if(row.canReopen&&!(event.target as HTMLElement).closest('button'))onOpen(row.id);}} onKeyDown={event=>{if(event.target===event.currentTarget&&event.key==='Enter'&&row.canReopen){event.preventDefault();onOpen(row.id);}}}><td>{statusLabel[row.status]}</td><td><bdi>{row.number??'پیش‌نویس'}</bdi></td><td><bdi>{row.persianDate??row.date}</bdi></td>
        <td>{row.buyer.name||'—'}</td>
        <td><bdi>{row.finalRialsText}</bdi></td><td>{invoiceListTaxStatus(row)}</td><td><button type="button" disabled={!row.canReopen} onClick={()=>onOpen(row.id)}>{row.status==='Issued'?'مشاهدهٔ صادرشده':'بازکردن'}</button>{!row.canReopen&&<small>بازکردن این سابقه پشتیبانی نمی‌شود.</small>}</td>{showTechnical&&<><td><bdi>{row.id}</bdi></td><td><bdi>{row.revision}</bdi></td></>}</tr>)}</tbody>
    </table></div>{current.page.items.length===0&&<p role="status">فاکتوری با این فیلترها پیدا نشد.</p>}
      <div className="customer-toolbar"><button type="button" disabled={cursors.length===1} onClick={()=>setCursors(values=>values.slice(0,-1))}>صفحهٔ قبل</button><button type="button" disabled={!current.page.hasMore||current.page.nextCursor===null} onClick={()=>{const cursor=current.page?.nextCursor;if(cursor!==null&&cursor!==undefined)setCursors(values=>[...values,cursor]);}}>صفحهٔ بعد</button></div>
    </>}
  </section>;
}
