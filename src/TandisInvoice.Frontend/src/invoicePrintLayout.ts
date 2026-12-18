// Layout units are CSS pixels at 96 DPI, matching WPF DIP. No financial math.
export const columnWeights = [40,82,176,54,78,92,110,74,110,114,128] as const;
const numericColumns = [3,5,6,7,8,9,10] as const;
export type PieceKind = 'item' | 'missing-items' | 'totals' | 'notes' | 'signatures' | 'bank' | 'notes-continuation';
export type PrintPiece = { kind: PieceKind; index: number; offset: number; height: number; fullHeight: number };
export type PrintPage = { pieces: PrintPiece[]; usedHeight: number };
export type PrintMeasurements = { bodyHeight: number; items: readonly number[]; totals: number; notes: number; signatures: number; bank: number; firstPageTargets?:boolean; missingItems?:number };
export const lifecycleNotice = (status: string) => status === 'Issued'||status==='Historical' ? '' : status==='Archived'?'نسخهٔ بایگانی‌شده — نسخهٔ جاری نیست؛ فاقد اعتبار فروش':status === 'Cancelled' ? 'باطل‌شده — فاقد اعتبار فروش' : 'پیش‌نویس — فاقد اعتبار صدور';
export function printSource(id:string,source:'application'|'historical'|'archive'='application'){
 if(source==='archive'){if(!/^[1-9][0-9]*\/[0-9]+$/.test(id))throw Error('شناسهٔ بایگانی معتبر نیست.');const [document,index]=id.split('/');return '/api/sandbox/invoices/'+document+'/lifecycle-history/'+index+'/print-preview';}
 return source==='historical'?'/api/sandbox/excel/history/'+encodeURIComponent(id)+'/print-preview':'/api/sandbox/invoices/'+encodeURIComponent(id)+'/print-preview';
}
export function printFileName(number:string|null,status:string){
 const value=(number||'Draft').replace(/[<>:"/\\|?*\u0000-\u001f]/g,'-').replace(/[. ]+$/g,'').slice(0,100)||'Invoice';
 return 'Invoice-'+value+(status==='Cancelled'?'-Cancelled':status==='Historical'?'-Historical':status==='Archived'?'-Archive':'');
}
export function samePrintSnapshot(a:{token?:string},b:{token?:string}){return typeof a.token==='string'&&a.token.length>0&&a.token===b.token;}
export const printDisplayText=(value:string)=>value==='ثبت نشده'||value==='در سابقهٔ موجود ثبت نشده است.'?'':value;

// This installed B Nazanin lacks U+0654 and U+06C1. Keep the exact Unicode;
// fall back for the ENTIRE joining word, never substitute heh or split a mark
// from its base. Plain U+0647 and supported precomposed U+06C0 stay in Nazanin.
export function printFontRuns(text:string):{text:string;fallback:boolean}[]{
  const runs:{text:string;fallback:boolean}[]=[];let start=0;
  for(const match of text.matchAll(/[\p{Script=Arabic}\p{M}\u200c\u200d]+/gu)){
    if(!/[\u0654\u06c1]/u.test(match[0]))continue;
    const index=match.index!; // RegExp matchAll always includes its source index.
    if(index>start)runs.push({text:text.slice(start,index),fallback:false});
    runs.push({text:match[0],fallback:true});start=index+match[0].length;
  }
  if(start<text.length)runs.push({text:text.slice(start),fallback:false});
  return runs;
}

export function numericSamples(rows: readonly (readonly string[])[], totals: readonly string[]) {
  return [...rows.flatMap(row => numericColumns.map(column => ({column,text:row[column]}))),
    ...totals.map((text,index) => ({column:index+6,text}))];
}
export function fitColumnWidths(width: number, required: readonly number[]): number[] {
  if (!Number.isFinite(width) || width < 850 || required.length !== 11 || required.some(n=>!Number.isFinite(n)||n<0))
    throw new Error('ناحیهٔ قابل چاپ یا اندازه‌گیری ستون‌ها معتبر نیست.');
  const widths = columnWeights.map(w=>w/1058*width);
  for (const column of numericColumns) {
    let extra=Math.max(0,required[column]-widths[column]); widths[column]+=extra;
    for (const [donor,minimum] of [[2,110],[1,72],[4,56],[0,28]]) {
      const take=Math.min(extra,Math.max(0,widths[donor]-minimum));widths[donor]-=take;extra-=take;
    }
    if (extra>.01) throw new Error('مبالغ یا تعداد در حداقل اندازهٔ خوانا برای A4 افقی جا نمی‌شوند؛ چاپ برای جلوگیری از برش متوقف شد.');
  }
  return widths;
}
export function pageBodyHeight(innerHeight: number, headerHeight: number): number {
  const height=Math.floor((innerHeight-24-Math.ceil(headerHeight))/18)*18;
  if (!Number.isFinite(height)||height<180) throw new Error('مشخصات تکرارشونده در صفحه جا نمی‌شود؛ چاپ ناقص متوقف شد.');
  return height;
}
const rounded=(height:number,grid=18)=>Math.ceil(height/grid)*grid;

// Direct WPF InvoicePrintDocument scheduling rules, with measured DOM heights
// supplied by the caller. Slices cover the whole source band in contiguous 18px
// intervals; only the viewport is clipped, never text/data discarded.
export function paginateInvoice(m: PrintMeasurements): PrintPage[] {
  const capacity=m.bodyHeight;
  if (!Number.isFinite(capacity)||capacity<180||capacity%18!==0||
      [...m.items,m.totals,m.notes,m.signatures,m.bank,m.missingItems??18].some(n=>!Number.isFinite(n)||n<0)||m.items.some(n=>n===0))
    throw new Error('اندازه‌گیری صفحه معتبر نیست.');
  const totals=rounded(m.totals),notes=rounded(m.notes),signatures=rounded(m.signatures),bank=rounded(m.bank);
  const anchor=totals+signatures,footer=anchor+notes+bank;
  if(anchor>capacity-36)throw new Error('جمع مبالغ و امضا در صفحه جا نمی‌شود؛ چاپ ناقص متوقف شد.');
  const pages:PrintPage[]=[];let pieces:PrintPiece[]=[],used=0,pageItems=0;
  function next(){if(pieces.length)pages.push({pieces,usedHeight:used});pieces=[];used=0;pageItems=0;}
  function put(kind:PieceKind,index:number,natural:number,split=false){
    if(natural===0)return;
    let height=rounded(natural,kind==='item'?6:18);
    if(height>capacity)height=rounded(natural);
    if(!split&&height>capacity)throw new Error('بخش ثابت در صفحه جا نمی‌شود.');
    if(height<=capacity&&height>capacity-used)next();
    if(height<=capacity){pieces.push({kind,index,offset:0,height,fullHeight:height});used+=height;return;}
    let offset=0;
    while(offset<height){
      let take=Math.min(height-offset,capacity-used);
      if(take<18){next();continue;}
      take=Math.floor(take/18)*18;
      pieces.push({kind,index,offset,height:take,fullHeight:height});used+=take;offset+=take;
      if(offset<height)next();
    }
  }
  const count=m.items.length;
  const first=m.firstPageTargets===false?0:count===6||count===7?4:count===8||count===9?5:count===10?7:0;
  const minimums=new Map<string,number>();
  for(let i=0;i<count;i++){
    const limit=first>0&&i<first?first:6;
    if(pageItems===limit||(first>0&&i===first))next();
    const groupCount=first>0?(i<first?first:count-first):Math.min(6,count-i+pageItems);
    const finalGroup=first>0?i>=first:i-pageItems+groupCount===count;
    const available=capacity-(finalGroup&&footer<=capacity?footer:0);
    let minimum=Math.min(90,Math.max(24,Math.floor(available/groupCount/6)*6));
    if(finalGroup&&footer<=capacity){
      const start=first>0?first:i-pageItems,key=start+':'+groupCount;
      const existing=minimums.get(key);
      if(existing!==undefined)minimum=existing;
      else{
        const heights=m.items.slice(start,start+groupCount).map(h=>rounded(Math.max(24,h),6));
        if(heights.reduce((a,b)=>a+b,0)<=available)
          while(minimum>24&&heights.reduce((sum,h)=>sum+Math.max(h,minimum),0)>available)minimum-=6;
        minimums.set(key,minimum);
      }
    }
    put('item',i,Math.max(minimum,m.items[i]),true);pageItems++;
  }
  if(count===0)put('missing-items',0,m.missingItems??18);
  if(footer<=capacity){
    if(footer>capacity-used)next();
    put('totals',0,totals);put('notes',0,notes);put('signatures',0,signatures);put('bank',0,bank);
  }else{
    next();put('notes',0,notes,true);put('bank',0,bank,true);
    if(anchor+18>capacity-used)next();
    put('totals',0,totals);put('notes-continuation',0,18);put('signatures',0,signatures);
  }
  next();return pages;
}
