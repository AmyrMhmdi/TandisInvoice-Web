import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { bindInvoicePrintShortcut } from './invoicePrintShortcut';
import { createPortal } from 'react-dom';
import { columnWeights, fitColumnWidths, lifecycleNotice, numericSamples, pageBodyHeight, paginateInvoice, printFontRuns, printSource, printFileName, samePrintSnapshot, printDisplayText } from './invoicePrintLayout';
import type { PrintPage, PrintPiece, PieceKind } from './invoicePrintLayout';
export type Sheet={id:string;revision:string;status:string;number:string|null;date:string;seller:Record<string,string>;buyer:Record<string,string>;rows:string[][];totals:string[];notes:string;contract:string;description:string;amountWords?:string;taxFormula?:string;saleType?:'Cash'|'Credit'|null;taxCaption?:string;bankText?:string;caution?:string;documentKind?:string;firstPageTargets?:boolean;fitAmountWords?:boolean;hideSupplementaryFields?:boolean;token?:string};
export function isPrintSheet(v:unknown,id:string,requireToken=true):v is Sheet{
 const s=v as Sheet|null;return !!s&&s.id===id&&typeof s.revision==='string'&&/^[0-9]+$/.test(s.revision)&&['Issued','Cancelled','Draft','Historical','Archived'].includes(s.status)&&
  (s.number===null||typeof s.number==='string')&&['date','notes','contract','description'].every(k=>typeof s[k as keyof Sheet]==='string')&&
  [s.seller,s.buyer].every(d=>d&&typeof d==='object'&&!Array.isArray(d)&&Object.values(d).every(v=>typeof v==='string'))&&
  Array.isArray(s.rows)&&s.rows.every(r=>Array.isArray(r)&&r.length===11&&r.every(v=>typeof v==='string'))&&Array.isArray(s.totals)&&s.totals.length===5&&s.totals.every(v=>typeof v==='string')&&
  ['amountWords','taxFormula','taxCaption','bankText','caution','documentKind'].every(k=>s[k as keyof Sheet]===undefined||typeof s[k as keyof Sheet]==='string')&&
  (s.saleType===undefined||s.saleType===null||['Cash','Credit'].includes(s.saleType))&&['firstPageTargets','fitAmountWords','hideSupplementaryFields'].every(k=>s[k as keyof Sheet]===undefined||typeof s[k as keyof Sheet]==='boolean')&&
  (!requireToken||typeof s.token==='string'&&/^[A-F0-9]{64}$/i.test(s.token));
}
const columns=['ردیف','کد کالا','شرح کالا و خدمات','تعداد / مقدار','واحد اندازه‌گیری','مبلغ واحد','مبلغ کل','مبلغ تخفیف','مبلغ کل پس از تخفیف','جمع مالیات و عوارض','جمع مبلغ کل بعلاوه مالیات و عوارض (ریال)'];
// Printed formulas are WPF captions only. Amounts come unchanged from Core.
const legend=['نحوه محاسبه بر اساس شماره ستون','','','','','','(6×4)','','(7-8)','(مجموع نرخ مالیات و عوارض ×9)','(9+10)'];
function PrintText({text}:{text:string}){
  return <>{printFontRuns(printDisplayText(text)).map((run,i)=>run.fallback?<span key={i} className="print-font-fallback" lang="fa">{run.text}</span>:run.text)}</>;
}
function PrintValue({text}:{text:string}){return <strong className="print-value"><PrintText text={text}/></strong>;}
function Field({label,value,ltr=false,minimum}:{label:string;value?:string;ltr?:boolean;minimum?:number}){
  return <div className="print-party-field" data-fit-print={minimum?'party':undefined} data-min-font={minimum}><span><PrintText text={label}/>: </span><strong className="print-value"><bdi dir={ltr?'ltr':'auto'}><PrintText text={value ?? ''}/></bdi></strong></div>;
}
function Party({values,buyer=false}:{values:Record<string,string>;buyer?:boolean}){
  const v=(sellerKey:string,buyerKey:string)=>values[buyer?buyerKey:sellerKey];
  return <section className="print-party"><h2>{buyer?'مشخصات خریدار':'مشخصات فروشنده'}</h2>
    <div className="print-party-row"><Field minimum={12} label={buyer?'نام شخص حقوقی / حقیقی':'نام شخص حقوقی'} value={v('CompanyName','نام خریدار')}/><Field minimum={12} label={buyer?'شناسه ملی / کد ملی':'شناسه ملی'} value={v('NationalIdentifier','شناسه ملی / کد ملی')} ltr/></div>
    <div className="print-party-row"><Field minimum={12} label="نشانی کامل استان" value={v('Province','استان')}/><Field minimum={12} label="شهر" value={v('City','شهر')}/></div>
    <div className="print-party-row"><Field minimum={buyer?12:11} label={buyer?'نشانی':'نشانی دفتر مرکزی'} value={v('Address','نشانی')}/><Field minimum={12} label="کد پستی" value={v('PostalCode','کد پستی')} ltr/><Field minimum={12} label="تلفن" value={v('Phone','تلفن')} ltr/></div>
  </section>;
}

type Plan={widths:number[];pages:PrintPage[];bodyHeight:number};
const bankLabels:Record<string,string>={BankName:'بانک',BankAccountNumber:'شماره حساب',IBAN:'شبا',CardNumber:'شماره کارت',BankInformation:'اطلاعات بانکی'};
function Cols({widths}:{widths:number[]|null}){
  return <colgroup>{columnWeights.map((w,i)=><col key={i} style={{width:widths?widths[i]+'px':w/1058*100+'%'}}/>)}</colgroup>;
}
function NumberText({text,quantity=false}:{text:string;quantity?:boolean}){
  const value=printDisplayText(text);return <strong className="print-value"><bdi dir="ltr">{quantity&&value.includes('.')?<>{value.split('.')[0]}<span className="print-decimal">.</span>{value.split('.').slice(1).join('.')}</>:value}</bdi></strong>;
}
function Identity({sheet}:{sheet:Sheet}){
  const notice=lifecycleNotice(sheet.status);
  return <><header className="print-identity"><div><Field label="شماره" value={sheet.number||undefined} ltr/><Field label="تاریخ" value={sheet.date} ltr/></div><h1><strong>صورتحساب فروش کالا و خدمات</strong></h1></header>
    {notice&&<p className="print-status">{notice}</p>}{sheet.caution&&<p className="print-caution"><PrintText text={sheet.caution}/></p>}</>;
}
function FrameHeader({sheet,widths}:{sheet:Sheet;widths:number[]|null}){
  return <><Party values={sheet.seller}/><Party values={sheet.buyer} buyer/><h2 className="print-goods-band">مشخصات کالا یا خدمات مورد معامله</h2>
    <table className="print-grid print-items-table"><Cols widths={widths}/><thead>
      <tr className="print-column-numbers">{columns.map((_,i)=><th key={i} scope="col"><bdi dir="ltr">{i+1}</bdi></th>)}</tr>
      <tr className="print-column-titles">{columns.map((v,i)=><th key={v} scope="col">{i===9?(sheet.taxCaption??v):v}</th>)}</tr>
      <tr className="print-legend"><td colSpan={6}>{legend[0]}</td>{legend.slice(6).map((v,i)=><td key={i}><bdi dir={i===3?'rtl':'ltr'}>{v}</bdi></td>)}</tr>
    </thead></table></>;
}
function Band({kind,index=0,sheet,widths,height,split=false}:{kind:PieceKind;index?:number;sheet:Sheet;widths:number[]|null;height?:number;split?:boolean}){
  if(kind==='bank'){
    if(sheet.bankText)return <section className={'print-banking'+(split?' print-split-bank':'')} data-fit-print="bank" data-min-font="12" aria-label="اطلاعات بانکی">{sheet.bankText.replace(/\n/g,'  ').split(/(IR[0-9]+|[0-9]{10,})/).map((part,i)=><bdi key={i} dir={/^(IR[0-9]+|[0-9]{10,})$/.test(part)?'ltr':'auto'}><PrintValue text={part}/></bdi>)}</section>;
    const bank=Object.entries(bankLabels).filter(([key])=>sheet.seller[key]);
    return bank.length?<section className={'print-banking'+(split?' print-split-bank':'')} aria-label="اطلاعات بانکی نسخهٔ ذخیره‌شده">{bank.map(([key,label],i)=><span key={key}>{i>0?' — ':''}{label}: <bdi dir={['IBAN','CardNumber','BankAccountNumber'].includes(key)?'ltr':'auto'}><PrintValue text={sheet.seller[key]}/></bdi></span>)}</section>:null;
  }
  if(kind==='notes-continuation')return <p className="print-continuation-note">توضیحات و اطلاعات بانکی در بخش‌های پیشین این فاکتور ادامه یافته‌اند.</p>;
  return <table className={'print-grid'+(kind==='item'?' print-items-table':'')+(split?' print-split-source':'')}><Cols widths={widths}/><tbody>
    {kind==='item'&&<tr style={{height:height??24}}>{sheet.rows[index].map((v,j)=><td key={j} data-fit-print={j===2?'description':j===3||j>=5?'money':undefined} data-min-font={j===3||j>=5?11:undefined} className={j===2?'print-description':j===3||j>=5?'print-number':''}>{j===3||j>=5?<NumberText text={v} quantity={j===3}/>:<bdi dir={j===0?'ltr':'auto'}><PrintValue text={v}/></bdi>}</td>)}</tr>}
    {kind==='missing-items'&&<tr><td colSpan={11}>اقلام در نسخهٔ ذخیره‌شده موجود نیست.</td></tr>}
    {kind==='totals'&&<tr className="print-totals"><th colSpan={2}>جمع کل :</th><td colSpan={4} className="print-amount-words" data-fit-print="money" data-min-font="11" aria-label="مبلغ به حروف (ریال)"><PrintValue text={sheet.amountWords??''}/></td>{sheet.totals.map((v,i)=><td className="print-number" data-fit-print="money" data-min-font="11" key={i} aria-label={['جمع کالاها','تخفیف','پیش از مالیات','مالیات بر ارزش افزوده','مبلغ نهایی'][i]}><NumberText text={v}/></td>)}</tr>}
    {kind==='notes'&&<><tr className="print-terms"><td colSpan={6} className="print-sale"><div className="print-sale-content"><span>شرایط و نحوه فروش:</span><span className="print-sale-options">{(sheet.saleType==='Cash'||sheet.saleType==='Credit')?(['Cash','Credit'] as const).map((kind,i)=><span className="print-sale-option" key={kind}><PrintValue text={i===0?'نقدی':'غیر نقدی'}/><span role="img" aria-label={sheet.saleType===kind?'انتخاب شده':'انتخاب نشده'} className={'print-sale-mark'+(sheet.saleType===kind?' selected':'')}/></span>):'در سابقه تأیید نشده است.'}</span></div></td><td colSpan={5} className="print-notes">توضیحات: <PrintValue text={sheet.notes.replace(/^\s*توضیحات\s*[:：]\s*/,'')}/></td></tr>
      {!sheet.hideSupplementaryFields&&(sheet.contract||sheet.description)&&<tr><td colSpan={11} className="print-extra">{sheet.contract&&<div>شماره قرارداد: <bdi dir="ltr"><PrintValue text={sheet.contract}/></bdi></div>}{sheet.description&&<div><PrintValue text={sheet.description}/></div>}</td></tr>}</>}
    {kind==='signatures'&&<tr className="print-signatures"><td colSpan={6}>مهر و امضای فروشنده</td><td colSpan={5}>مهر و امضای خریدار</td></tr>}
  </tbody></table>;
}
function Slice({piece,sheet,plan}:{piece:PrintPiece;sheet:Sheet;plan:Plan}){
  const split=piece.fullHeight>plan.bodyHeight;
  return <div className="print-piece-viewport" style={{height:piece.height}} data-kind={piece.kind} data-offset={piece.offset}>
    <div className="print-piece-source" style={{height:piece.fullHeight,transform:'translateY(-'+piece.offset+'px)'}}>
      <Band kind={piece.kind} index={piece.index} sheet={sheet} widths={plan.widths} height={piece.fullHeight} split={split}/>
    </div>
  </div>;
}
function Page({page,index,sheet,plan,nazanin}:{page:PrintPage;index:number;sheet:Sheet;plan:Plan;nazanin:boolean}){
  // Banking is outside the frame, as in WPF. A continued footer can reopen it.
  const groups:{bank:boolean;pieces:PrintPiece[]}[]=[{bank:false,pieces:[]}];
  for(const piece of page.pieces){
    const bank=piece.kind==='bank';
    if(groups.at(-1)!.bank!==bank)groups.push({bank,pieces:[]});
    groups.at(-1)!.pieces.push(piece);
  }
  return <article className={'invoice-print-sheet'+(nazanin?' has-nazanin':'')} lang="fa" aria-label={'صفحه '+(index+1)+' از '+plan.pages.length}>
    <div className="print-page-main"><Identity sheet={sheet}/>{groups.map((group,g)=>group.bank
      ?<div key={g}>{group.pieces.map((piece,i)=><Slice key={i} piece={piece} sheet={sheet} plan={plan}/>)}</div>
      :<div key={g} className="print-frame">{g===0&&<FrameHeader sheet={sheet} widths={plan.widths}/>}
        {group.pieces.map((piece,i)=><Slice key={i} piece={piece} sheet={sheet} plan={plan}/>)}</div>)}</div>
    <footer className="print-page-number" dir="ltr">{index+1}/{plan.pages.length}</footer>
  </article>;
}
export function fitPrintedText(root:HTMLElement,nazanin:boolean){
  const base=nazanin?16:13;
  for(const node of root.querySelectorAll<HTMLElement>('[data-fit-print]')){
    const kind=node.dataset.fitPrint,minimum=kind==='description'?Math.max(12,base-2):Number(node.dataset.minFont??12);
    node.style.fontSize=base+'px';
    if(kind!=='money'&&/[\r\n]/.test(node.textContent??'')){node.style.whiteSpace='pre-wrap';continue;}
    node.style.whiteSpace='nowrap';const range=document.createRange();range.selectNodeContents(node);
    const style=getComputedStyle(node),available=node.clientWidth-parseFloat(style.paddingLeft)-parseFloat(style.paddingRight);
    let size=base;
    while(size>minimum&&range.getBoundingClientRect().width>available+.5){size=Math.max(minimum,size-.5);node.style.fontSize=size+'px';}
    if(kind==='money'&&range.getBoundingClientRect().width>available+.5){range.detach();throw new Error('مبلغ در حداقل اندازهٔ خوانا در یک خط جا نمی‌شود؛ چاپ برای جلوگیری از برش متوقف شد.');}
    if(range.getBoundingClientRect().width>available+.5){node.style.whiteSpace=kind==='party'?'normal':'pre-wrap';if(kind==='description'||kind==='words')node.style.fontSize=base+'px';}
    range.detach();
  }
}
export function InvoicePrintPreview({id,close,fixture,source='application'}:{id:string;close:()=>void;fixture?:Sheet;source?:'application'|'historical'|'archive'}){
  const [sheet,setSheet]=useState<Sheet|null>(null),[error,setError]=useState('');
  const [nazanin,setNazanin]=useState(false),[fontsReady,setFontsReady]=useState(false);
  const [widths,setWidths]=useState<number[]|null>(null),[plan,setPlan]=useState<Plan|null>(null);
  const [layoutError,setLayoutError]=useState(''),[ready,setReady]=useState(false);
  const [printing,setPrinting]=useState(false),[notice,setNotice]=useState('');
  const authorized=useRef(false),alive=useRef(true),printInFlight=useRef(false),printCleanup=useRef<(()=>void)|null>(null),printRequest=useRef<AbortController|null>(null);
  const paper=useRef<HTMLElement>(null),header=useRef<HTMLDivElement>(null),numeric=useRef<HTMLDivElement>(null),pages=useRef<HTMLDivElement>(null);
  const bands=useRef(new Map<string,HTMLDivElement>());
  useEffect(()=>{
    alive.current=true;
    const before=()=>{if(pages.current)pages.current.dataset.authorized=authorized.current?'true':'false';};
    const after=()=>printCleanup.current?.();
    window.addEventListener('beforeprint',before);window.addEventListener('afterprint',after);
    return()=>{alive.current=false;printRequest.current?.abort();printCleanup.current?.();window.removeEventListener('beforeprint',before);window.removeEventListener('afterprint',after);};
  },[]);
  async function loadSheet(signal:AbortSignal){
    const r=await fetch(printSource(id,source),{credentials:'same-origin',cache:'no-store',signal});
    const raw=await r.text();let v;try{v=JSON.parse(raw);}catch{throw Error(r.status===401||r.status===403?'برای چاپ ورود ویندوز لازم است.':r.status===404?'نسخهٔ ذخیره‌شده یافت نشد.':'پاسخ پیش‌نمایش قابل خواندن نیست.');}if(!r.ok)throw Error(v.error??'خواندن نسخهٔ ذخیره‌شده انجام نشد.');
    if(!isPrintSheet(v,source==='historical'?'historical:'+id:source==='archive'?'archive:'+id.replace('/',':'):id))throw Error('پاسخ چاپ معتبر نیست.');return v;
  }
  async function requestPrint(){
    if(!sheet||!ready||!plan||layoutError||error||printing||printInFlight.current)return;
    printInFlight.current=true;setPrinting(true);setNotice('');const c=new AbortController();printRequest.current=c;
    try{
      if(!fixture){const fresh=await loadSheet(c.signal);if(!alive.current)return;
        if(!samePrintSnapshot(sheet,fresh)){printInFlight.current=false;setSheet(fresh);setWidths(null);setPlan(null);setReady(false);setPrinting(false);setNotice('فاکتور تغییر کرده است؛ نسخهٔ تازه نمایش داده شد. پس از بررسی دوباره چاپ را بزنید.');return;}}
      if(!alive.current)return;
      const previousTitle=document.title;document.title=printFileName(sheet.number,sheet.status);authorized.current=true;
      if(pages.current)pages.current.dataset.authorized='true';
      const timeout=setTimeout(()=>printCleanup.current?.(),120000);
      printCleanup.current=()=>{clearTimeout(timeout);authorized.current=false;printInFlight.current=false;if(pages.current)pages.current.dataset.authorized='false';document.title=previousTitle;printCleanup.current=null;if(alive.current)setPrinting(false);};
      window.print();
    }catch(e){printCleanup.current?.();printInFlight.current=false;if(alive.current){setPrinting(false);setReady(false);setError(e instanceof Error?e.message:'چاپ آماده نشد؛ دوباره بارگذاری کنید.');}}
  }
  useEffect(()=>bindInvoicePrintShortcut(window,()=>void requestPrint()),[sheet,ready,plan,layoutError,error,printing]);
  useEffect(()=>{
    let active=true;
    void document.fonts.ready.then(()=>{
      if(!active)return;
      const ctx=document.createElement('canvas').getContext('2d');
      if(ctx){
        const sample='صورتحساب فروش کالا 0123456789';
        ctx.font='16px "B Nazanin", monospace';const a=ctx.measureText(sample).width;
        ctx.font='16px "B Nazanin", serif';const b=ctx.measureText(sample).width;setNazanin(a===b);
      }
      setFontsReady(true);
    });
    return ()=>{active=false;};
  },[]);
  useEffect(()=>{
    const c=new AbortController();setSheet(null);setError('');setWidths(null);setPlan(null);setLayoutError('');setReady(false);
    if(fixture){
      if(!isPrintSheet(fixture,id,false))setError('نمونهٔ چاپ معتبر نیست.');else setSheet(fixture);
      return ()=>c.abort(); // Fixture path performs NO API or SQL request.
    }
    void loadSheet(c.signal)
      .then(v=>{
        if(!c.signal.aborted)setSheet(v);
      }).catch(e=>{if(!c.signal.aborted)setError(String(e.message));});
    return ()=>c.abort();
  },[id,fixture,source]);
  useLayoutEffect(()=>{
    if(!sheet||!fontsReady||!paper.current||!header.current||!numeric.current||window.matchMedia('print').matches)return;
    try{
      setReady(false);
      if(!widths){
        const required=Array(11).fill(0) as number[];
        for(const sample of numeric.current.children){
          const column=Number((sample as HTMLElement).dataset.column);
          required[column]=Math.max(required[column],sample.getBoundingClientRect().width+10);
        }
        const table=header.current.querySelector('table')!;
        setWidths(fitColumnWidths(table.getBoundingClientRect().width,required));return;
      }
      fitPrintedText(paper.current,nazanin);
      const height=(key:string)=>{
        const element=bands.current.get(key);
        if(!element)throw new Error('اندازه‌گیری بخش چاپ کامل نیست.');
        return element.getBoundingClientRect().height;
      };
      const style=getComputedStyle(paper.current);
      const inner=paper.current.getBoundingClientRect().height-parseFloat(style.paddingTop)-parseFloat(style.paddingBottom);
      // Two pixels reserve the additional frame when a bank continuation splits it.
      const capacity=pageBodyHeight(inner,header.current.getBoundingClientRect().height+2);
      const result=paginateInvoice({bodyHeight:capacity,items:sheet.rows.map((_,i)=>height('item:'+i)),
        totals:height('totals'),notes:height('notes'),signatures:height('signatures'),bank:height('bank'),firstPageTargets:sheet.firstPageTargets,missingItems:height('missing-items')});
      setLayoutError('');setPlan({widths,pages:result,bodyHeight:capacity});
    }catch(e){setPlan(null);setLayoutError(e instanceof Error?e.message:'اندازه‌گیری چاپ انجام نشد.');}
  },[sheet,fontsReady,nazanin,widths]);
  useLayoutEffect(()=>{
    if(!plan||!pages.current)return;
    try{
      fitPrintedText(pages.current,nazanin);
      for(const page of Array.from(pages.current.querySelectorAll<HTMLElement>('.invoice-print-sheet'))){
        const style=getComputedStyle(page);
        const available=page.getBoundingClientRect().height-parseFloat(style.paddingTop)-parseFloat(style.paddingBottom)-24;
        if(page.querySelector('.print-page-main')!.getBoundingClientRect().height>available+1)
          throw new Error('ارتفاع واقعی صفحه با اندازه‌گیری برابر نیست؛ چاپ ناقص متوقف شد.');
      }
      for(const cell of Array.from(pages.current.querySelectorAll<HTMLElement>('.print-number')))
        if(cell.scrollWidth>cell.clientWidth+1)throw new Error('ستون عددی هنوز جا نمی‌شود؛ هیچ مقدار بریده یا کوچک نشد.');
      setReady(true);
    }catch(e){setReady(false);setLayoutError(e instanceof Error?e.message:'چاپ قابل تأیید نیست.');}
  },[plan]);
  const samples=sheet?numericSamples(sheet.rows,sheet.totals):[];
  return createPortal(<div className="invoice-print-overlay" dir="rtl" role="dialog" aria-modal="true" aria-label="پیش‌نمایش چاپ فاکتور" onKeyDown={e=>{if(e.key==='Escape'&&!printing)close();}}>
    <div className="print-actions"><button type="button" autoFocus disabled={printing} onClick={close}>بستن</button><button type="button" disabled={!ready||!!layoutError||!!error||!plan||printing} onClick={()=>void requestPrint()}>چاپ و ذخیره</button>
      {notice&&<p role="status">{notice}</p>}
      {(error||layoutError)&&<p role="alert">{error||layoutError}</p>}
      {sheet&&!plan&&!layoutError&&<p role="status">در حال اندازه‌گیری صفحه‌ها…</p>}
    </div>
    {!sheet&&!error&&<p role="status">در حال دریافت…</p>}
    {sheet&&<article ref={paper} className={'invoice-print-sheet print-measurements'+(nazanin?' has-nazanin':'')} lang="fa" aria-hidden="true">
      <div ref={header}><Identity sheet={sheet}/><div className="print-frame"><FrameHeader sheet={sheet} widths={widths}/></div></div>
      <div ref={numeric} className="print-numeric-measure">{samples.map((sample,i)=><span className="print-numeric-probe" style={{fontSize:11}} data-column={sample.column} key={i}><NumberText text={sample.text} quantity={sample.column===3}/></span>)}</div>
      {sheet.rows.map((_,i)=><div key={i} style={{width:widths?widths.reduce((a,b)=>a+b,0):undefined}} ref={el=>{if(el)bands.current.set('item:'+i,el);else bands.current.delete('item:'+i);}}><Band kind="item" index={i} sheet={sheet} widths={widths}/></div>)}
      {(['totals','notes','signatures','bank','missing-items'] as const).map(kind=><div key={kind} style={{width:widths?widths.reduce((a,b)=>a+b,0):undefined}} ref={el=>{if(el)bands.current.set(kind,el);else bands.current.delete(kind);}}><Band kind={kind} sheet={sheet} widths={widths}/></div>)}
    </article>}
    <div ref={pages} className="print-actual-pages" data-authorized="false" data-ready={ready&&!layoutError&&!error?'true':'false'}>{sheet&&plan&&plan.pages.map((page,index)=><Page key={index} page={page} index={index} sheet={sheet} plan={plan} nazanin={nazanin}/>)}</div>
    <p className="print-layout-failure">برای چاپ از دکمهٔ چاپ پیش‌نمایش استفاده کنید؛ نسخه و صفحه‌بندی باید تأیید شوند. هیچ بخش ناقصی چاپ نشده است.</p>
  </div>,document.body);
}
