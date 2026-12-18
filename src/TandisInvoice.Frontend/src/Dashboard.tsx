import {useEffect,useRef,useState} from 'react';

type Recent={id:string;revision:string;numberLabel:string;status:'Draft'|'Issued'|'Cancelled';statusLabel:string;date:string;persianDate:string|null;customerName:string;finalRials:string;finalRialsText:string;canReopen:boolean};
export type DashboardData={scope:'local-sql-sandbox';readOnly:true;currency:'IRR';canCreateDraft:boolean;recordedCount:string;validSalesRials:string;validSalesText:string;draftCount:string;issuedCount:string;cancelledCount:string;conflictingNumbers:string;invalidRecords:string;recent:Recent[]};
export type DashboardState={status:'loading'}|{status:'error';message:string}|{status:'ready';data:DashboardData};
type Actions={onOpen:(id:string)=>void;onNew:()=>void;onReload:()=>void;blocked?:boolean};
export function isDashboard(value:unknown):value is DashboardData{
 if(!value||typeof value!=='object')return false;const v=value as Record<string,unknown>;
 if(v.scope!=='local-sql-sandbox'||v.readOnly!==true||v.currency!=='IRR'||typeof v.canCreateDraft!=='boolean'||typeof v.validSalesText!=='string'||!Array.isArray(v.recent)||v.recent.length>5)return false;
 if(!['recordedCount','validSalesRials','draftCount','issuedCount','cancelledCount','conflictingNumbers','invalidRecords'].every(k=>typeof v[k]==='string'&&/^[0-9]+$/.test(v[k] as string)))return false;
 return v.recent.every((r:Recent)=>r&&typeof r.id==='string'&&/^-?[0-9]+$/.test(r.id)&&typeof r.revision==='string'&&/^[0-9]+$/.test(r.revision)&&
  ['Draft','Issued','Cancelled'].includes(r.status)&&typeof r.numberLabel==='string'&&typeof r.statusLabel==='string'&&typeof r.date==='string'&&(r.persianDate===null||typeof r.persianDate==='string')&&
  typeof r.customerName==='string'&&typeof r.finalRials==='string'&&/^-?[0-9]+$/.test(r.finalRials)&&typeof r.finalRialsText==='string'&&typeof r.canReopen==='boolean');
}
// Presentation only: no Number/parseFloat/monetary arithmetic, including decimal totals > Int64.
export function dashboardDigits(value:string){return value.replace(/[0-9]/g,d=>'۰۱۲۳۴۵۶۷۸۹'[d.charCodeAt(0)-48]);}
export function DashboardView({state,onOpen,onReload,blocked=false}:Actions&{state:DashboardState}){
 const data=state.status==='ready'?state.data:null;
 return <section className="card dashboard" aria-labelledby="dashboard-heading" aria-busy={state.status==='loading'}>
  <div className="dashboard-header"><h2 id="dashboard-heading">نمای کلی فاکتورها</h2><button type="button" disabled={blocked||state.status==='loading'} onClick={onReload}>به‌روزرسانی</button></div>
  <div className="dashboard-overview">
   <div className="dashboard-metric" title="سوابق ذخیره‌شده و فاکتورهای نهایی برنامه؛ هر شماره یک بار، بدون پیش‌نویس"><span>کل فاکتورهای ثبت‌شده</span><strong><bdi dir="ltr">{data?dashboardDigits(data.recordedCount):'—'}</bdi></strong></div>
   <div className="dashboard-metric dashboard-valid" title="بدون ابطال، مبالغ نامعتبر و شماره‌های متعارض"><span>فروش معتبر کل (ریال)</span><strong><bdi dir="ltr">{data?dashboardDigits(data.validSalesText):'—'}</bdi></strong></div>
  </div>
  <div className="dashboard-counts">{([['پیش‌نویس','draftCount',''],['صادرشده در برنامه','issuedCount','dashboard-valid'],['باطل‌شده در برنامه','cancelledCount','dashboard-cancelled']] as const).map(([label,key,color])=><div className={'dashboard-metric '+color} key={key}><span>{label}</span><strong>{data?dashboardDigits(data[key]):'—'}</strong></div>)}</div>
  {state.status==='loading'&&<p role="status">در حال دریافت اطلاعات…</p>}
  {state.status==='error'&&<p role="alert">{state.message}</p>}
  {data&&(data.conflictingNumbers!=='0'||data.invalidRecords!=='0')&&<p role="alert">شماره‌های متعارض: {dashboardDigits(data.conflictingNumbers)}؛ رکوردهای نامعتبر: {dashboardDigits(data.invalidRecords)}. مبالغ مسئله‌دار از فروش معتبر حذف شده‌اند؛ داده‌ای تغییر نکرده است.</p>}
  <section className="dashboard-activity" aria-labelledby="dashboard-recent-heading">
  <h3 id="dashboard-recent-heading">آخرین فاکتورها</h3>
  {data&&data.recent.length===0&&<p>هنوز فاکتوری در برنامه ثبت نشده است.</p>}
  {!!data?.recent.length&&<div className="dashboard-recent-labels" aria-hidden="true"><span>شماره فاکتور</span><span>تاریخ</span><span>خریدار</span><span>وضعیت</span><span>مبلغ (ریال)</span><span>عملیات</span></div>}
  {data?.recent.map(row=><article className="dashboard-recent" key={row.id} data-invoice-id={row.id}>
   <strong data-label="شماره فاکتور"><bdi dir="ltr">{row.numberLabel}</bdi></strong>
   <span data-label="تاریخ"><bdi dir="ltr">{row.persianDate??row.date}</bdi></span>
   <span className="dashboard-buyer" data-label="خریدار">{row.customerName}</span>
   <span data-label="وضعیت"><span className="dashboard-status" data-status={row.status}>{row.statusLabel}</span></span>
   <span className="dashboard-amount" data-label="مبلغ (ریال)"><bdi dir="ltr">{dashboardDigits(row.finalRialsText)}</bdi></span>
   <button type="button" disabled={blocked||!row.canReopen} title={row.canReopen?undefined:'شناسهٔ تاریخی در مسیر فعلی بازگشایی پشتیبانی نمی‌شود.'} onClick={()=>onOpen(row.id)}>بازکردن</button>
  </article>)}
  </section>
 </section>;
}
export default function Dashboard({active,onOpen,onNew,blocked=false}:{active:boolean;onOpen:(id:string)=>void;onNew:()=>void;blocked?:boolean}){
 const [state,setState]=useState<DashboardState>({status:'loading'}),[reload,setReload]=useState(0);const sequence=useRef(0);
 useEffect(()=>{if(!active)return;const controller=new AbortController(),token=++sequence.current;setState({status:'loading'});
  void(async()=>{try{const r=await fetch('/api/sandbox/dashboard',{method:'GET',credentials:'same-origin',cache:'no-store',signal:controller.signal});const data:unknown=await r.json();if(!r.ok)throw new Error('دریافت داشبورد SQL انجام نشد.');if(!isDashboard(data))throw new Error('پاسخ داشبورد یا قرارداد Int64 معتبر نیست.');if(!controller.signal.aborted&&token===sequence.current)setState({status:'ready',data});}
   catch(e){if(!controller.signal.aborted&&token===sequence.current)setState({status:'error',message:e instanceof Error?e.message:'داشبورد در دسترس نیست.'});}})();
  return()=>{controller.abort();sequence.current++;};
 },[active,reload]);
 return <div hidden={!active}><DashboardView state={state} onOpen={onOpen} onNew={onNew} blocked={blocked} onReload={()=>setReload(v=>v+1)}/></div>;
}
