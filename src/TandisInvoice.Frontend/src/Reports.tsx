import {useEffect,useState} from 'react';
import {reportCell,validReport,HistoricalInvoiceDetails,canViewReportRow} from './UnifiedInvoiceReport';
import type {ReportData,ReportQuery} from './UnifiedInvoiceReport';

type Filters={buyer:string;from:string;to:string;lifecycle:''|'Issued'|'Cancelled';source:''|'Application'|'Historical'};
const empty:Filters={buyer:'',from:'',to:'',lifecycle:'',source:''};
export function invoiceReportQuery(filters:Filters,page=0):ReportQuery&{lifecycle:string}{
 return {search:'',year:'',period:'',taxStatus:'',source:filters.source,lifecycle:filters.lifecycle,onlyProblems:false,
  filters:[{column:3,text:filters.buyer,exact:null,from:'',to:''},{column:7,text:'',exact:null,from:filters.from,to:filters.to}],
  sortColumn:7,descending:true,page,pageSize:25};
}
export async function readInvoiceReport(query:ReturnType<typeof invoiceReportQuery>,signal?:AbortSignal):Promise<ReportData>{
 const r=await fetch('/api/sandbox/reports/summary/query',{method:'POST',credentials:'same-origin',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(query),signal});
 const data=await r.json();if(!r.ok)throw Error(data.error??'گزارش دریافت نشد.');
 if(!validReport(data))throw Error('پاسخ گزارش معتبر نیست.');return data;
}
type Result={loading:boolean;data?:ReportData;error?:string};
export function InvoiceReportResults({result,onOpen,onPage,onHistory}:{result:Result;onOpen:(id:string)=>void;onPage:(page:number)=>void;onHistory?:(id:string)=>void}){
 const data=result.loading?undefined:result.data;
 return <div aria-busy={result.loading}>
  {result.loading&&<p role="status">در حال دریافت گزارش…</p>}
  {result.error&&<p role="alert">{result.error}</p>}
  {data&&<>
   <dl className="reports-summary">
    <div className="reports-kpi"><dt>تعداد نتایج</dt><dd><bdi dir="ltr">{data.matched}</bdi></dd></div>
    <div className="reports-kpi reports-kpi-valid"><dt>فاکتور معتبر غیر باطل</dt><dd><bdi dir="ltr">{data.validCount}</bdi></dd></div>
    <div className="reports-kpi reports-kpi-cancelled"><dt>باطل‌شده</dt><dd><bdi dir="ltr">{data.cancelledCount}</bdi></dd></div>
    <div className="reports-kpi reports-kpi-total"><dt>فروش معتبر (ریال)</dt><dd><bdi dir="ltr">{reportCell(data.validTotal,10)}</bdi></dd></div>
   </dl>
   {data.problemCount!=='0'&&<p role="alert">{data.problemCount} سابقه نیازمند بررسی است؛ مبلغ آن‌ها در جمع معتبر نیست.</p>}
   {data.rows.length===0?<p role="status">فاکتوری مطابق این فیلترها پیدا نشد.</p>:<div className="table-scroll"><table className="customer-table report-table">
    <caption>گزارش فاکتورهای ذخیره‌شده</caption><thead><tr>{['شماره فاکتور','تاریخ','خریدار','شرح صورتحساب','وضعیت / سابقه','مؤدیان — ثبت محلی','مبلغ خالص (ریال)','مالیات (ریال)','جمع (ریال)','مشاهده'].map(v=><th key={v}>{v}</th>)}</tr></thead>
    <tbody>{data.rows.map(row=><tr key={row.key} className={row.cancelled?'report-cancelled':!row.accepted?'report-problem':''}>
     {[2,7,3].map(c=><td key={c}><bdi dir={c===3?'auto':'ltr'}>{row.values[c]}</bdi></td>)}
     <td>{row.values[6]}</td><td>{row.cancelled?'باطل‌شده':row.source==='Historical'?'تاریخی':'صادرشده'}{!row.accepted&&<small>{row.problem||'نیازمند بررسی'}</small>}</td>
     <td>{row.cancelled?'—':row.localTaxStatus??row.values[4]}</td>{[8,9,10].map(c=><td key={c}><bdi dir="ltr">{reportCell(row.values[c],c)}</bdi></td>)}
     <td>{row.source==='Application'&&row.canOpen&&row.invoiceId!==null?<button type="button" onClick={()=>onOpen(row.invoiceId!)}>مشاهده فاکتور</button>:row.source==='Historical'&&onHistory&&canViewReportRow(row)?<button className="reports-history-button" type="button" onClick={()=>onHistory(row.historyId!)}>مشاهده سابقه تاریخی</button>:<span>خلاصهٔ تاریخی؛ جزئیات در فاکتور کل</span>}</td>
    </tr>)}</tbody></table></div>}
   <div className="customer-toolbar reports-pagination"><button type="button" disabled={data.page==='0'} onClick={()=>onPage(Number(data.page)-1)}>صفحه قبل</button><span>صفحه {Number(data.page)+1}</span><button type="button" disabled={(BigInt(data.page)+1n)*BigInt(data.pageSize)>=BigInt(data.matched)} onClick={()=>onPage(Number(data.page)+1)}>صفحه بعد</button></div>
  </>}
 </div>;
}
export default function Reports({active,onOpen}:{active:boolean;onOpen:(id:string)=>void}){
 const [historical,setHistorical]=useState<string|null>(null);
 const [filters,setFilters]=useState(empty),[query,setQuery]=useState(()=>invoiceReportQuery(empty)),[reload,setReload]=useState(0);
 const [state,setState]=useState<{key:string;result:Result}|null>(null);const key=JSON.stringify({query,reload});
 useEffect(()=>{if(!active)return;const c=new AbortController();
  void readInvoiceReport(query,c.signal).then(data=>{if(!c.signal.aborted)setState({key,result:{loading:false,data}});}).catch(e=>{if(!c.signal.aborted)setState({key,result:{loading:false,error:e instanceof Error?e.message:'گزارش دریافت نشد.'}});});
  return()=>c.abort();
 },[active,key]);
 if(!active)return null;
 const result=state?.key===key?state.result:{loading:true};
 return <section className="card customers reports-page" aria-labelledby="reports-heading">
  <div className="settings-header reports-header"><h2 id="reports-heading">گزارش فاکتورها</h2><button type="button" disabled={result.loading} onClick={()=>setReload(n=>n+1)}>بازخوانی</button></div>
  <form className="customer-toolbar reports-filters" onSubmit={e=>{e.preventDefault();setQuery(invoiceReportQuery(filters));setReload(n=>n+1);}}>
   <label>از تاریخ شمسی<input dir="ltr" maxLength={128} placeholder="1405/01/01" value={filters.from} onChange={e=>setFilters({...filters,from:e.target.value})}/></label>
   <label>تا تاریخ شمسی<input dir="ltr" maxLength={128} placeholder="1405/12/29" value={filters.to} onChange={e=>setFilters({...filters,to:e.target.value})}/></label>
   <label>نام خریدار<input type="search" maxLength={128} value={filters.buyer} onChange={e=>setFilters({...filters,buyer:e.target.value})}/></label>
   <label>وضعیت<select value={filters.lifecycle} onChange={e=>{const next={...filters,lifecycle:e.target.value as Filters['lifecycle']};setFilters(next);setQuery(invoiceReportQuery(next));}}><option value="">همهٔ سوابق نهایی</option><option value="Issued">صادرشده در برنامه</option><option value="Cancelled">باطل‌شده</option></select></label>
   <label>نوع سابقه<select value={filters.source} onChange={e=>{const next={...filters,source:e.target.value as Filters['source']};setFilters(next);setQuery(invoiceReportQuery(next));}}><option value="">همه</option><option value="Application">برنامه</option><option value="Historical">تاریخی</option></select></label>
   <div className="reports-actions"><button type="submit" className="primary">نمایش گزارش</button><button type="button" onClick={()=>{setFilters(empty);setQuery(invoiceReportQuery(empty));setReload(n=>n+1);}}>پاک‌کردن فیلترها</button></div>
  </form>
  <InvoiceReportResults result={result} onOpen={onOpen} onHistory={setHistorical} onPage={page=>setQuery(q=>({...q,page}))}/>
  {historical&&<HistoricalInvoiceDetails key={historical} id={historical} onClose={()=>setHistorical(null)}/>}
 </section>;
}
