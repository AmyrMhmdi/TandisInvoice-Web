import {initializeDatabaseSession} from './databaseEpoch';
import { createRoot } from 'react-dom/client';
import { useState } from 'react';
import App from './App';
import { InvoicePrintPreview } from './InvoicePrintPreview';
import { tenItemFixturePath, tenItemPrintFixture } from './invoicePrintFixture';
import './styles.css';

function PrintFixture(){
  const [open,setOpen]=useState(true);
  return <><main className="card" dir="rtl"><h1>نمونهٔ ساختگی چاپ — ۱۰ ردیف</h1>
    <p>فقط‌خواندنی و حافظه‌ای؛ بدون درخواست API یا دسترسی SQL. شماره PRINT-10 واقعی نیست. انتظار WPF: ۷ ردیف صفحهٔ اول و ۳ ردیف صفحهٔ آخر، مشروط به ارتفاع واقعی متن.</p>
    <button type="button" onClick={()=>setOpen(true)}>نمایش دوبارهٔ نمونهٔ چاپ</button></main>
    {open&&<InvoicePrintPreview id={tenItemPrintFixture.id} fixture={tenItemPrintFixture} close={()=>setOpen(false)}/>}</>;
}
// Bypass App entirely on this exact fixture URL, including its normal API effects.
const root=document.getElementById('root')!;
if(window.location.pathname===tenItemFixturePath)createRoot(root).render(<PrintFixture/>);
else void initializeDatabaseSession(window.fetch.bind(window),window.localStorage,window.location.origin).then(guarded=>{
  window.fetch=guarded;createRoot(root).render(<App/>);
}).catch(error=>{
  root.setAttribute('dir','rtl');const message=document.createElement('p');message.setAttribute('role','alert');message.textContent=error instanceof Error?error.message:'برنامه آماده نیست.';
  const retry=document.createElement('button');retry.type='button';retry.textContent='بارگذاری دوبارهٔ برنامه';retry.onclick=()=>window.location.reload();root.replaceChildren(message,retry);
});
