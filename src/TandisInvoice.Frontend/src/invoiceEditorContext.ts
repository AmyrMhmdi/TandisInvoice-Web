// Transport and detached state only. Core owns dates, quantities, money and numbering.
export type InvoiceBank={id:string;revision:string;bankName:string;iban:string;cardNumber:string;information:string;isDefault:boolean;label:string};
export type InvoiceStart={scope:'local-sql-sandbox';dateText:string;taxBasisPoints:string;companySnapshotJson:string;
  defaultBankId:string|null;nextInvoiceNumber:string|null;banks:InvoiceBank[]};
export function int64Text(value:unknown):value is string{
  return typeof value==='string'&&/^-?(0|[1-9][0-9]*)$/.test(value)&&BigInt(value)>=-9223372036854775808n&&BigInt(value)<=9223372036854775807n;
}
export function parseInvoiceStart(value:unknown):InvoiceStart{
  if(!value||typeof value!=='object')throw new Error('پاسخ شروع فاکتور معتبر نیست.');
  const v=value as InvoiceStart;
  if(v.scope!=='local-sql-sandbox'||typeof v.dateText!=='string'||!/^\d{4}\/\d{2}\/\d{2}$/.test(v.dateText)||
    !int64Text(v.taxBasisPoints)||BigInt(v.taxBasisPoints)<0n||BigInt(v.taxBasisPoints)>10000n||
    typeof v.companySnapshotJson!=='string'||!v.companySnapshotJson||
    (v.defaultBankId!==null&&!int64Text(v.defaultBankId))||(v.nextInvoiceNumber!==null&&!int64Text(v.nextInvoiceNumber))||
    !Array.isArray(v.banks)||v.banks.some(b=>!int64Text(b.id)||!int64Text(b.revision)||
      !['bankName','iban','cardNumber','information','label'].every(k=>typeof b[k as keyof InvoiceBank]==='string')||typeof b.isDefault!=='boolean')||
    new Set(v.banks.map(b=>b.id)).size!==v.banks.length||v.banks.filter(b=>b.isDefault).length>1||
    (v.defaultBankId!==null&&!v.banks.some(b=>b.id===v.defaultBankId&&b.isDefault)))throw new Error('پاسخ شروع فاکتور یا شناسه‌های Int64 معتبر نیست.');
  return v;
}
export async function readInvoiceStart(signal?:AbortSignal):Promise<InvoiceStart>{
  const r=await fetch('/api/sandbox/invoice-editor/start',{credentials:'same-origin',cache:'no-store',signal});
  const value=await r.json();
  if(!r.ok)throw new Error(value.error??'تنظیمات واقعی شروع فاکتور خوانده نشد.');
  return parseInvoiceStart(value);
}
export function storedAmounts(value:unknown){
  if(!value||typeof value!=='object')return null;
  const v=value as Record<string,unknown>;
  if(!['gross','discount','net','tax','final'].every(k=>int64Text(v[k])))return null;
  return {grossRials:v.gross as string,discountRials:v.discount as string,netRials:v.net as string,taxRials:v.tax as string,finalRials:v.final as string};
}
export function snapshotBank(json:string){
  try{
    const value=JSON.parse(json) as Record<string,unknown>;
    if(!value||typeof value!=='object')return null;
    return {bankName:typeof value.BankName==='string'?value.BankName:'',iban:typeof value.IBAN==='string'?value.IBAN:'',
      cardNumber:typeof value.CardNumber==='string'?value.CardNumber:'',information:typeof value.BankInformation==='string'?value.BankInformation:''};
  }catch{return null;}
}
export async function readLastSalePrices(customerId:string,signal?:AbortSignal):Promise<Record<string,string>>{
  if(!int64Text(customerId)||BigInt(customerId)<=0n)throw new Error('شناسهٔ خریدار معتبر نیست.');
  const r=await fetch(`/api/sandbox/invoice-editor/last-sale-prices/${encodeURIComponent(customerId)}`,{credentials:'same-origin',cache:'no-store',signal});
  const v=await r.json();
  if(!r.ok)throw new Error(v.error??'سابقهٔ قیمت دریافت نشد؛ قیمت دستی لازم است.');
  if(v.customerId!==customerId||v.source!=='issued-sql-history'||!Array.isArray(v.prices)||v.prices.some((p:Record<string,unknown>)=>
    !int64Text(p.productId)||!int64Text(p.unitPriceRials)||BigInt(p.unitPriceRials)<0n)||new Set(v.prices.map((p:{productId:string})=>p.productId)).size!==v.prices.length)throw new Error('پاسخ سابقهٔ قیمت معتبر نیست.');
  return Object.fromEntries(v.prices.map((p:{productId:string;unitPriceRials:string})=>[p.productId,p.unitPriceRials]));
}
// UI source selection only: zero/manual/saved text is never interpreted as money.
export function selectPriceText(preserve:boolean,current:string,lastSale:string|null,defaultPrice:string){
  return preserve?current:lastSale??defaultPrice;
}
export function relatedInvoiceIds(document:Record<string,unknown>):string[]{
  const parent=document.replacesInvoice as {id?:unknown}|null;
  const replacements=Array.isArray(document.replacements)?document.replacements:[];
  return [...new Set([document.replacesInvoiceId,parent?.id,...replacements.map(value=>(value as {id?:unknown})?.id)]
    .filter((id):id is string=>int64Text(id)&&BigInt(id)>0n))];
}
