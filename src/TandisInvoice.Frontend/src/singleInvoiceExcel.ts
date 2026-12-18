// Saved projection only; no editor data, mutation, or client-side financial calculation.
export async function downloadSingleInvoiceExcel(id:string):Promise<void>{
  const response=await fetch(`/api/sandbox/invoices/${encodeURIComponent(id)}/excel`,{credentials:'same-origin',cache:'no-store'});
  if(!response.ok){
    let message=response.status===403?'اجازهٔ دریافت فایل این فاکتور را ندارید.':'دریافت فایل فاکتور انجام نشد.';
    try{const error=await response.json();if(typeof error.error==='string')message=error.error;}catch{/* Keep the HTTP error message. */}
    throw new Error(message);
  }
  const disposition=response.headers.get('content-disposition')??'';
  const encoded=/filename\*=UTF-8''([^;]+)/i.exec(disposition);
  const plain=/filename="([^"]+)"/i.exec(disposition);
  let name='فاکتور.xlsx';
  try{name=encoded?decodeURIComponent(encoded[1]):plain?.[1]??name;}catch{/* Safe fallback filename. */}
  const blob=await response.blob(),url=URL.createObjectURL(blob),link=document.createElement('a');
  try{link.href=url;link.download=name;document.body.append(link);link.click();}
  finally{link.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);}
}
