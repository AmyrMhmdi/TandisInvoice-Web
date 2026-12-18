import { useEffect, useRef, useState } from 'react';
import {SearchChoice,NumericEntry,formatEntry} from './EditorInputs';
import type { FormEvent } from 'react';
import { clearPending, composeDraft, DraftHttpError, keepPending, readDraft, readPending, sendDraft } from './draftPersistence';
import type { DraftEditor, PendingDraft } from './draftPersistence';
import { InvoiceIssueControls } from './InvoiceIssueControls';
import InvoiceReconstruction, {ordinaryIssuanceVisible} from './InvoiceReconstruction';
import { readAutomaticInvoiceNumber } from './InvoiceNumbering';
import { InvoicePrintPreview } from './InvoicePrintPreview';
import { downloadSingleInvoiceExcel } from './singleInvoiceExcel';
import { bindInvoicePrintShortcut } from './invoicePrintShortcut';
import InvoiceLifecycleControls from './InvoiceLifecycleControls';
import InvoiceTaxStatusControls from './InvoiceTaxStatusControls';
import {readInvoiceStart,readLastSalePrices,storedAmounts,snapshotBank,selectPriceText,relatedInvoiceIds} from './invoiceEditorContext';
import type {InvoiceStart} from './invoiceEditorContext';

type Product = { id: number | string | null; name: string; code: string; category: string; unit: string; priceRials: string; isActive: boolean; sstid?: string };
type Bank = { id: number | null; bankName: string; ibanDigits: string; cardNumber: string; isDefault: boolean };
type Item = { id: number; productId: string; name: string; code: string; category: string; unit: string; quantity: string; price: string; discount: string; preservePrice: boolean; priceSource: string; sstid?: string };
// Fixed, already-selected DEMO suggestions, not real invoice history or a sales query.
const demoLastSalePrices: { customerId: string; productId: string; unitPriceRials: string | null }[] = [
  { customerId: '1', productId: '1', unitPriceRials: '4001' },
  { customerId: '1', productId: '4', unitPriceRials: '0' },
  { customerId: '3', productId: '1', unitPriceRials: '5001' },
  { customerId: '3', productId: '2', unitPriceRials: null },
];
type BuyerSnapshot = { customerId: string; name: string; personType: string; nationalIdentifier: string;
  economicNumber: string; postalCode: string; province: string; county: string; city: string; address: string; phone: string };
const buyers: (BuyerSnapshot & { isActive: boolean })[] = [
  { customerId: '1', name: 'DEMO - علي كريمي', personType: 'Natural', nationalIdentifier: '0012345678',
    economicNumber: '', postalCode: '0000000001', province: 'استان نمونه', county: 'DEMO - شهرستان قدیمی',
    city: 'شهر نمونه', address: 'DEMO - نشانی ساختگی خریدار حقیقی', phone: '00000000001', isActive: true },
  { customerId: '3', name: 'DEMO - شرکت نمونه', personType: 'Legal', nationalIdentifier: '12345678901',
    economicNumber: '123450000', postalCode: '0000000003', province: 'استان نمونه', county: '',
    city: 'شهر نمونه', address: 'DEMO - نشانی ساختگی خریدار حقوقی', phone: '00000000003', isActive: true },
  { customerId: '2', name: 'DEMO - خریدار غیرفعال', personType: '', nationalIdentifier: '', economicNumber: '',
    postalCode: '', province: '', county: '', city: '', address: '', phone: '', isActive: false },
];
const buyerFields = [['customerId', 'شناسهٔ خریدار'], ['name', 'نام خریدار'], ['nationalIdentifier', 'شناسه / کد ملی'],
  ['postalCode', 'کد پستی'], ['province', 'استان'], ['city', 'شهر'], ['phone', 'تلفن'], ['address', 'نشانی']] as const;
const buyerEditFields = [['name', 'نام خریدار *'], ['nationalIdentifier', 'شناسهٔ ملی'], ['postalCode', 'کد پستی'],
  ['province', 'استان'], ['city', 'شهر'], ['phone', 'تلفن'], ['address', 'نشانی']] as const;
const personLabel = (value: string) => value === 'Natural' ? 'حقیقی' : value === 'Legal' ? 'حقوقی' : 'تعیین نشده';
const initialDetails = { buyer: '', date: '1405/08/22', sale: 'Cash', contract: '', description: '', notes: '', bank: '1' };
const blankItem: Item = { id: 0, productId: '', name: '', code: '', category: '', unit: '', quantity: '1', price: '0', discount: '0', preservePrice: false, priceSource: '' };
const digits = (value: string) => value.trim().replace(/[۰-۹٠-٩]/g, digit =>
  String(digit.charCodeAt(0) - (digit >= '۰' && digit <= '۹' ? 0x06f0 : 0x0660)));
const moneyText = (value: string) => formatEntry(value);
const pending = '—';
type Amounts = { grossRials: string; discountRials: string; netRials: string; taxRials: string; finalRials: string };
type CalculationRow = { clientRowId: string; amounts: Amounts | null; error: string | null };
type Calculation = { demo: true; synthetic: true; currency: 'IRR'; requestId: string; taxBasisPoints: number; items: CalculationRow[]; totals: Amounts | null; error: string | null;amountInWords?:string|null;taxPercentText?:string|null };
const taxBasisPoints = 1000; // Fixed DEMO invoice rate, independent of editable company previews.
const totalFields = [['grossRials', 'جمع کالاها'], ['discountRials', 'جمع تخفیف'], ['netRials', 'مبلغ پس از تخفیف'], ['taxRials', 'مالیات بر ارزش افزوده'], ['finalRials', 'مبلغ نهایی']] as const;
type DateCheck = { text: string; valid: boolean; message: string; periodCaption?:string };
type DraftPreview = { requestId: string; valid: boolean; notice: string; errors: { field: string; message: string }[]; document: Record<string, unknown> | null };
// This screen creates a new, unsaved DEMO draft; these are not server-assigned identities.
const draftIdentity = { id: '0', revision: '0', proposedInvoiceNumber: null, replacesInvoiceId: null };
function isDraftPreview(value: unknown): value is DraftPreview {
  if (typeof value !== 'object' || value === null) return false;
  const result = value as Record<string, unknown>;
  return result.demo === true && result.synthetic === true && result.previewOnly === true &&
    result.numberingValidated === false && result.concurrencyValidated === false && result.issuePermissionValidated === false &&
    typeof result.requestId === 'string' && typeof result.valid === 'boolean' && typeof result.notice === 'string' &&
    Array.isArray(result.errors) && result.errors.every((error: unknown) => typeof error === 'object' && error !== null &&
      'field' in error && typeof error.field === 'string' && 'message' in error && typeof error.message === 'string') &&
    (result.valid ? result.errors.length === 0 && typeof result.document === 'object' && result.document !== null && !Array.isArray(result.document) : result.document === null);
}
function draftFieldLabel(field: string): string {
  const labels: Record<string, string> = { request: 'درخواست', id: 'شناسهٔ پیش‌نویس', revision: 'نسخه', dateText: 'تاریخ شمسی',
    taxBasisPoints: 'نرخ مالیات', saleType: 'نوع فروش', 'customer.nationalIdentifier': 'شناسه / کد ملی خریدار',
    companySnapshotJson: 'اطلاعات فروشنده', bankAccountId: 'حساب بانکی', proposedInvoiceNumber: 'شمارهٔ پیشنهادی',
    replacesInvoiceId: 'فاکتور مرجع جایگزینی', items: 'کالاها', totals: 'جمع فاکتور', productId: 'شناسهٔ کالا',
    quantityText: 'مقدار', unitPriceText: 'قیمت واحد', discountText: 'تخفیف' };
  const row = /^items\[([0-9]+)\](?:\.(.*))?$/.exec(field);
  return row ? `ردیف ${Number(row[1]) + 1}${row[2] ? ` — ${labels[row[2]] ?? row[2]}` : ''}` : labels[field] ?? field;
}
function isAmounts(value: unknown): value is Amounts {
  return typeof value === 'object' && value !== null && totalFields.every(([key]) =>
    key in value && typeof (value as Record<string, unknown>)[key] === 'string' && /^[0-9]+$/.test((value as Record<string, string>)[key]));
}
function isCalculation(value: unknown, expectedRate = taxBasisPoints): value is Calculation {
  if (typeof value !== 'object' || value === null) return false;
  const result = value as Record<string, unknown>;
  return result.demo === true && result.synthetic === true && result.currency === 'IRR' &&
    typeof result.requestId === 'string' && result.taxBasisPoints === expectedRate &&
    (result.error === null || typeof result.error === 'string') &&
    (result.totals === null || isAmounts(result.totals)) && Array.isArray(result.items) &&
    result.items.every((row: unknown) => {
      if (typeof row !== 'object' || row === null) return false;
      const item = row as Record<string, unknown>;
      return typeof item.clientRowId === 'string' &&
        ((item.error === null && isAmounts(item.amounts)) || (typeof item.error === 'string' && item.amounts === null));
    }) && (result.totals === null || (result.error === null && result.items.every(row => row.error === null)));
}

// Raw text crosses the transport unchanged. Only Core parses, validates and calculates it.
function useCalculation(items: Item[] | null, rate = taxBasisPoints) {
  const key = items === null ? null : JSON.stringify({ taxBasisPoints: rate, items: items.map(item => ({ clientRowId: String(item.id),
    name: item.name, unit: item.unit, quantityText: item.quantity, unitPriceText: item.price, discountText: item.discount })) });
  const version = useRef(0);
  const [state, setState] = useState<{ key: string; result?: Calculation; error?: string } | null>(null);
  useEffect(() => {
    if (key === null) return;
    const controller = new AbortController();
    const requestId = String(++version.current);
    let active = true;
    setState(null);
    const timer = setTimeout(async () => {
      try {
        const parsed = JSON.parse(key) as { taxBasisPoints: number; items: { clientRowId: string }[] };
        const inputs = parsed.items;
        const response = await fetch('/api/demo/invoice-calculation', { method: 'POST',
          headers: { 'Content-Type': 'application/json' }, signal: controller.signal,
          body: JSON.stringify({ requestId, ...parsed }) });
        if (!response.ok) throw new Error('HTTP');
        const result: unknown = await response.json();
        if (!isCalculation(result, parsed.taxBasisPoints) || result.requestId !== requestId || result.items.length !== inputs.length ||
            result.items.some((row, index) => row.clientRowId !== inputs[index].clientRowId)) throw new Error('Contract');
        if (active) setState({ key, result });
      } catch {
        if (active) setState({ key, error: 'دریافت محاسبه از Core انجام نشد؛ اتصال به API را بررسی کنید.' });
      }
    }, 200);
    return () => { active = false; clearTimeout(timer); controller.abort(); };
  }, [key]);
  // Never show a previous input's amounts, including before the effect cleanup runs.
  const current = state?.key === key ? state : null;
  return { result: current?.result, error: current?.error, loading: key !== null && current === null };
}

export default function InvoiceDemo({ products: demoProducts, banks, companySnapshotJson: initialCompanySnapshotJson, openRequest, active=true,onPendingRecovery,onBlockedChange,onIdentityChange,onReconstructionAccessChange }: { products: Product[]; banks: Bank[]; companySnapshotJson: string; openRequest?:{id:string|null;key:string;reconstruction?:boolean}|null;active?:boolean;onPendingRecovery?:()=>void;onBlockedChange?:(blocked:boolean)=>void;onIdentityChange?:(id:string|null)=>void;onReconstructionAccessChange?:(available:boolean)=>void }) {
  const reconstructionMode=openRequest?.reconstruction===true;
  const lastOpenRequest=useRef<string|null>(null);
  const operationLock=useRef(false),documentVersion=useRef(0);
  const [start,setStart]=useState<InvoiceStart|null>(null),[newCompanySnapshot,setNewCompanySnapshot]=useState('');
  const [draftWritesEnabled,setDraftWritesEnabled]=useState(false);
  const [actor, setActor] = useState('');
  const [loaded, setLoaded] = useState<DraftEditor | null>(null);
  const [openId, setOpenId] = useState('1');
  const [persistBusy, setPersistBusy] = useState(false);
  const [issuePending, setIssueBlocked] = useState(false);
  const [reconstructionPending,setReconstructionPending]=useState(false);
  const issueBlocked=issuePending||reconstructionPending;
  const [lifecyclePending,setLifecycleBlocked]=useState(false),[correcting,setCorrecting]=useState(false);
  const [taxBlocked,setTaxBlocked]=useState(false),[lifecycleRefresh,setLifecycleRefresh]=useState(0);
  const lifecycleBlocked=lifecyclePending||taxBlocked;
  const [printId, setPrintId] = useState<string | null>(null);
  const [excelBusy,setExcelBusy]=useState(false),[excelError,setExcelError]=useState('');
  const [archivePrint,setArchivePrint]=useState<string|null>(null);
  const [sqlBuyers,setSqlBuyers]=useState<(BuyerSnapshot & {isActive:boolean})[]>([]);
  const [sqlProducts,setSqlProducts]=useState<Product[]>([]);
  const [sqlUnits,setSqlUnits]=useState<string[]>([]);
  const [catalogError,setCatalogError]=useState('');
  const products=actor ? sqlProducts : demoProducts;
  const buyerChoices=actor ? sqlBuyers : buyers;
  const [persistError, setPersistError] = useState('');
  const [persistMessage, setPersistMessage] = useState('');
  const [pendingWrite, setPendingWrite] = useState<PendingDraft | null>(null);
  const [conflict, setConflict] = useState(false);
  const [proposal, setProposal] = useState('');
  const [numberEdited,setNumberEdited]=useState(false);
  const [automaticNumber,setAutomaticNumber]=useState<string|null>(null);
  const [numberError,setNumberError]=useState('');
  const [numberLoading,setNumberLoading]=useState(false);
  useEffect(()=>{
    if(!actor||!active)return;
    const controller=new AbortController();setAutomaticNumber(null);setNumberError('');setNumberLoading(true);
    void readAutomaticInvoiceNumber(actor,controller.signal).then(number=>{
      if(!controller.signal.aborted)setAutomaticNumber(number);
    }).catch(error=>{
      if(!controller.signal.aborted)setNumberError(error instanceof Error?error.message:'خواندن شمارهٔ پیشنهادی ممکن نشد.');
    }).finally(()=>{if(!controller.signal.aborted)setNumberLoading(false);});
    return()=>controller.abort();
  },[actor,active,start,loaded?.document.id,loaded?.document.revision]);
  const [taxBasisPoints, setTaxBasisPoints] = useState(1000);
  const companySnapshotJson = loaded?.input.companySnapshotJson ?? (actor?newCompanySnapshot:initialCompanySnapshotJson);
  const currentIdentity = loaded ? { id: loaded.document.id, revision: loaded.document.revision,
    proposedInvoiceNumber: proposal || null, replacesInvoiceId: loaded.document.replacesInvoiceId ?? null } :
    { ...draftIdentity, proposedInvoiceNumber: proposal || null };
  const [details, setDetails] = useState(initialDetails);
  const [items, setItems] = useState<Item[]>([]);
  const [buyerQuery, setBuyerQuery] = useState('');
  useEffect(()=>{
    if(!actor||!active||start||openRequest?.id===null)return;
    const c=new AbortController(),version=documentVersion.current;
    void readInvoiceStart(c.signal).then(value=>{
      if(c.signal.aborted)return;
      setStart(value);
      if(documentVersion.current===version&&!loaded&&!openRequest){applyNew(value);}
    }).catch(e=>{if(!c.signal.aborted)setPersistError(e instanceof Error?e.message:'شروع فاکتور خوانده نشد.');});
    return()=>c.abort();
  },[actor,active,start]);
  useEffect(()=>{
    if(!actor||!active)return;
    const c=new AbortController();
    const timer=setTimeout(()=>{void fetch(`/api/sandbox/invoice-catalog?search=${encodeURIComponent(buyerQuery)}`,{credentials:'same-origin',cache:'no-store',signal:c.signal})
      .then(async r=>{if(!r.ok)throw new Error('فهرست واقعی SQL دریافت نشد؛ نصب مهاجرت 006 لازم است.');return r.json();})
      .then(v=>{if(!c.signal.aborted){setSqlBuyers(v.buyers);setSqlProducts(v.products);setCatalogError('');}})
      .catch(e=>{if(!c.signal.aborted){setSqlBuyers([]);setSqlProducts([]);setCatalogError(String(e.message));}});},200);
    return ()=>{clearTimeout(timer);c.abort();};
  },[actor,buyerQuery,active]);
  const [buyerSnapshot, setBuyerSnapshot] = useState<BuyerSnapshot | null>(null);
  const [buyerEditor, setBuyerEditor] = useState<BuyerSnapshot | null>(null);
  const [productQuery, setProductQuery] = useState('');
  const [draft, setDraft] = useState<Item | null>(null);
  useEffect(()=>{if(!actor||!active)return;const c=new AbortController();void fetch('/api/sandbox/products',{credentials:'same-origin',cache:'no-store',signal:c.signal}).then(async r=>{const v=await r.json();if(!r.ok||!Array.isArray(v.units)||v.units.some((u:{name:unknown})=>typeof u.name!=='string'))throw new Error('فهرست واحدهای معتبر خوانده نشد.');if(!c.signal.aborted)setSqlUnits(v.units.map((u:{name:string})=>u.name));}).catch(e=>{if(!c.signal.aborted){setSqlUnits([]);setCatalogError(String(e.message));}});return()=>c.abort();},[actor,active,draft!==null]);
  const [priceBuyerId, setPriceBuyerId] = useState<string | null>(null);
  const [priceHistory,setPriceHistory]=useState<Record<string,string>>({}),[priceLoading,setPriceLoading]=useState(false),[priceError,setPriceError]=useState('');
  const priceRequest=useRef<AbortController|null>(null),priceVersion=useRef(0);
  useEffect(()=>()=>priceRequest.current?.abort(),[]);
  const [deleting, setDeleting] = useState<Item | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [feedback, setFeedback] = useState('');
  const [previewAttempt, setPreviewAttempt] = useState(0);
  const [draftPreview, setDraftPreview] = useState<{ key: string; result?: DraftPreview; error?: string } | null>(null);
  const previewVersion = useRef(0);
  const previewKey = JSON.stringify({ ...currentIdentity, customer: buyerSnapshot ? {
    ...buyerSnapshot, customerId: buyerSnapshot.customerId === '' ? null : buyerSnapshot.customerId } : null,
    companySnapshotJson, dateText: details.date, taxBasisPoints, saleType: details.sale,
    bankAccountId: details.bank === '' ? null : details.bank, contractNumber: details.contract,
    description: details.description, notes: details.notes, items: items.map(item => ({
      productId: item.productId === '' ? null : item.productId, name: item.name, productCode: item.code,
      sstid: item.sstid ?? '', unit: item.unit, quantityText: item.quantity, unitPriceText: item.price, discountText: item.discount
    })) });
  const currentPreview = draftPreview?.key === previewKey ? draftPreview : null;
  useEffect(() => {
    if (!active||previewAttempt === 0) return;
    const controller = new AbortController();
    const requestId = `draft-${++previewVersion.current}`;
    let alive = true;
    setDraftPreview(null);
    const timer = setTimeout(async () => {
      try {
        const response = await fetch('/api/demo/draft-validation', { method: 'POST', signal: controller.signal,
          headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ requestId, draft: JSON.parse(previewKey) }) });
        if (response.status !== 200 && response.status !== 400) throw new Error('HTTP');
        const result: unknown = await response.json();
        if (!isDraftPreview(result) || result.requestId !== requestId) throw new Error('Contract');
        if (alive) setDraftPreview({ key: previewKey, result });
      } catch {
        if (alive) setDraftPreview({ key: previewKey, error: 'بررسی پیش‌نویس انجام نشد؛ اتصال به API را بررسی و دوباره تلاش کنید.' });
      }
    }, 200);
    return () => { alive = false; clearTimeout(timer); controller.abort(); };
  }, [previewKey, previewAttempt,active]);
  const [dateCheck, setDateCheck] = useState<DateCheck | null>(null);
  const currentDateCheck = dateCheck?.text === details.date ? dateCheck : null;
  useEffect(() => {
    if(!active)return;
    const text = details.date;
    const controller = new AbortController();
    let alive = true;
    setDateCheck(null);
    const timer = setTimeout(async () => {
      try {
        const response = await fetch(`/api/demo/invoice-date?dateText=${encodeURIComponent(text)}`, { signal: controller.signal });
        if (response.status !== 200 && response.status !== 400) throw new Error('HTTP');
        const result: unknown = await response.json();
        if (typeof result !== 'object' || result === null) throw new Error('Contract');
        const value = result as Record<string, unknown>;
        if (value.demo !== true || value.synthetic !== true || value.dateText !== text ||
            typeof value.valid !== 'boolean') throw new Error('Contract');
        let message: string;
        if (response.ok && value.valid && typeof value.persianDate === 'string' &&
            Number.isInteger(value.reportingYear) && Number.isInteger(value.reportingPeriod) &&
            (value.reportingPeriod as number) >= 1 && (value.reportingPeriod as number) <= 4) {
          message = `تاریخ تأییدشدهٔ Core: ${value.persianDate} — سال ${value.reportingYear} — دورهٔ ${['اول', 'دوم', 'سوم', 'چهارم'][(value.reportingPeriod as number) - 1]}`;
        } else if (response.status === 400 && !value.valid && typeof value.error === 'string') {
          message = value.error;
        } else throw new Error('Contract');
        if (alive) setDateCheck({ text, valid: value.valid, message, periodCaption:response.ok&&value.valid?'سال '+new Intl.NumberFormat('fa-IR',{useGrouping:false}).format(Number(value.reportingYear))+' — دوره '+['اول','دوم','سوم','چهارم'][Number(value.reportingPeriod)-1]:undefined });
      } catch {
        if (alive) setDateCheck({ text, valid: false, message: 'بررسی تاریخ با Core انجام نشد؛ اتصال به API را بررسی کنید.' });
      }
    }, 200);
    return () => { alive = false; clearTimeout(timer); controller.abort(); };
  }, [details.date,active]);
  const dialog = useRef<HTMLDialogElement>(null);
  const nextId = useRef(1);
  const opener = useRef<HTMLElement | null>(null);
  const buyer = buyerSnapshot;
  const bank = banks.find(value => String(value.id) === details.bank);
  const sqlBank=start?.banks.find(value=>value.id===details.bank);
  const searchKey = (value: string) => digits(value).replace(/ي/g, 'ی').replace(/ك/g, 'ک').toUpperCase();
  const choices = products.filter(value => value.isActive && (!actor || sqlUnits.includes(value.unit)) && value.category === draft?.category &&
    (searchKey(value.name).includes(searchKey(productQuery)) || searchKey(value.code).includes(searchKey(productQuery))));
  const readOnly=!!loaded&&loaded.document.status!=='Draft'&&!correcting;
  const frozenBank=readOnly||correcting;
  const printedBank=frozenBank?snapshotBank(companySnapshotJson):null;
  const invoiceCalculation = useCalculation(!active||readOnly?null:items, taxBasisPoints);
  const displayedTotals=readOnly?storedAmounts(loaded?.document.totals):invoiceCalculation.result?.totals;
  const draftCalculation = useCalculation(active&&draft ? [draft] : null, taxBasisPoints);
  const draftRow = draftCalculation.result?.items[0];
  const draftAmounts = draftRow?.error === null ? draftRow.amounts : null;
  const showAmount = (amounts: Amounts | null | undefined, key: keyof Amounts) => amounts ? moneyText(amounts[key]) : pending;
  const dirty=readOnly?false:!!draft||!!buyerEditor||!!deleting||(loaded?
    !currentPreview?.result?.valid||!currentPreview.result.document||JSON.stringify(composeDraft(loaded.document,currentPreview.result.document,items.map(item=>item.id)))!==JSON.stringify(loaded.document):
    items.length>0||Object.values(buyerSnapshot??{}).some(value=>value!=='')||details.sale!==initialDetails.sale||!!details.contract||!!details.description||!!details.notes||!!proposal||
      (!!start&&(details.date!==start.dateText||details.bank!==(start.defaultBankId??'')||taxBasisPoints!==Number(start.taxBasisPoints))));
  const navigationBlocked=persistBusy||!!pendingWrite||issueBlocked||lifecycleBlocked||correcting||dirty;
  const reconstructionAccess=reconstructionPending&&!persistBusy&&!pendingWrite&&!issuePending&&!lifecycleBlocked&&!correcting&&!dirty;
  useEffect(()=>{onReconstructionAccessChange?.(reconstructionAccess);return()=>onReconstructionAccessChange?.(false);},[reconstructionAccess,onReconstructionAccessChange]);
  useEffect(()=>{onBlockedChange?.(navigationBlocked);return()=>onBlockedChange?.(false);},[navigationBlocked,onBlockedChange]);
  useEffect(()=>{
    if(!navigationBlocked)return;
    const guard=(event:BeforeUnloadEvent)=>event.preventDefault();window.addEventListener('beforeunload',guard);
    return()=>window.removeEventListener('beforeunload',guard);
  },[navigationBlocked]);

  useEffect(() => {
    if (!draft && !deleting && !buyerEditor) return;
    const element = dialog.current;
    const trigger = opener.current;
    element?.showModal();
    return () => { element?.close(); trigger?.focus(); };
  }, [draft !== null, deleting !== null, buyerEditor !== null]);

  function openItem(item?: Item) {
    opener.current = document.activeElement as HTMLElement;
    setDraft(item ? { ...item, preservePrice: true, priceSource: 'قیمت ثبت‌شده' } : { ...blankItem });
    // WPF captures history for the selected buyer only when opening a new row.
    setPriceBuyerId(item ? null : buyer?.customerId ?? null);
    priceRequest.current?.abort();const version=++priceVersion.current;
    setPriceHistory({});setPriceError('');setPriceLoading(false);
    if(actor&&!item&&buyer?.customerId){
      const controller=new AbortController();priceRequest.current=controller;setPriceLoading(true);
      void readLastSalePrices(buyer.customerId,controller.signal).then(value=>{
        if(version===priceVersion.current&&!controller.signal.aborted)setPriceHistory(value);
      }).catch(e=>{if(version===priceVersion.current&&!controller.signal.aborted)setPriceError(e instanceof Error?e.message:'سابقهٔ قیمت دریافت نشد.');})
        .finally(()=>{if(version===priceVersion.current&&!controller.signal.aborted)setPriceLoading(false);});
    }
    setProductQuery(''); setErrors([]); setFeedback('');
  }
  function clearItemProduct(category: string) {
    if (!draft) return;
    setDraft({ ...draft, category, productId: '', name: '', code: '', sstid: '', unit: '', discount: '0',
      price: draft.preservePrice ? draft.price : '0', priceSource: draft.preservePrice ? draft.priceSource : '' });
  }
  function selectItemProduct(productId: string) {
    if (!draft) return;
    const product = products.find(value => String(value.id) === productId && value.isActive && (!actor || sqlUnits.includes(value.unit)) && value.category === draft.category);
    if (!product) { clearItemProduct(draft.category); return; }
    const history = priceBuyerId === null ? null : actor ? priceHistory[productId]??null :
      demoLastSalePrices.find(value => value.customerId === priceBuyerId && value.productId === productId)?.unitPriceRials ?? null;
    setDraft({ ...draft, productId, name: product.name, code: product.code, sstid: product.sstid ?? '', unit: product.unit, discount: '0',
      price: selectPriceText(draft.preservePrice||!!priceError,draft.price,history,product.priceRials),
      priceSource: draft.preservePrice ? draft.priceSource : priceError?'سابقه دریافت نشد؛ قیمت دستی لازم است':history === null ? 'قیمت پیش‌فرض کالا' : 'آخرین فروش به این خریدار' });
  }
  function changeItemText(key: 'quantity' | 'price' | 'discount', text: string) {
    if (!draft) return;
    setDraft({ ...draft, [key]: key==='quantity'?text.replace(/\//g,'.'):text, ...(key === 'price'
      ? { preservePrice: true, priceSource: 'قیمت دستی' } : {}) });
  }
  function closeDialog() {priceRequest.current?.abort();priceVersion.current++;setPriceLoading(false);setPriceError('');setDraft(null); setDeleting(null); setBuyerEditor(null); setErrors([]); }
  function selectBuyer(id: string) {
    const customer = buyerChoices.find(value => value.customerId === id && value.isActive);
    // Explicit detached snapshot: catalogue status and notes are not invoice snapshot fields.
    setBuyerSnapshot(customer ? {
      customerId: customer.customerId, name: customer.name, personType: customer.personType,
      nationalIdentifier: customer.nationalIdentifier, economicNumber: customer.economicNumber,
      postalCode: customer.postalCode, province: customer.province, county: customer.county,
      city: customer.city, address: customer.address, phone: customer.phone
    } : null);
    setDetails({ ...details, buyer: id }); setFeedback('');
  }
  function changeBuyerField(key: typeof buyerEditFields[number][0], text: string) {
    if (!buyerEditor) return;
    // Match DigitTextBox: reject the entire invalid edit, never truncate legacy values.
    const limit = key === 'nationalIdentifier' ? (buyerEditor.personType === 'Natural' ? 10 : 11) : key === 'postalCode' ? 10 : key === 'phone' ? 11 : null;
    if (limit !== null && (!/^[0-9۰-۹٠-٩]*$/.test(text) || text.length > limit)) {
      setErrors([`${key === 'nationalIdentifier' ? 'شناسه / کد ملی' : key === 'postalCode' ? 'کد پستی' : 'تلفن'} باید فقط شامل رقم و حداکثر ${limit} رقم باشد.`]);
      return;
    }
    setErrors([]); setBuyerEditor({ ...buyerEditor, [key]: limit === null ? text : digits(text) });
  }
  function applyBuyer(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!buyerEditor) return;
    // Snapshot acceptance validates only BuyerIdentifier; do not normalize master data here.
    const identifier = digits(buyerEditor.nationalIdentifier);
    const label = buyerEditor.personType === 'Natural' ? 'کد ملی شخص حقیقی (۱۰ رقم)' : buyerEditor.personType === 'Legal' ? 'شناسهٔ ملی شخص حقوقی (۱۱ رقم)' : 'شناسه / کد ملی';
    const length = buyerEditor.personType === 'Natural' ? 10 : buyerEditor.personType === 'Legal' ? 11 : 0;
    if (!/^[0-9]*$/.test(identifier) || identifier.length > 20) { setErrors([`${label} باید فقط شامل رقم و حداکثر ۲۰ رقم باشد.`]); return; }
    if (identifier.length && length && identifier.length !== length) { setErrors([`${label} باید دقیقاً با طول مشخص‌شده وارد شود.`]); return; }
    setBuyerSnapshot({ ...buyerEditor, nationalIdentifier: identifier });
    closeDialog(); setFeedback('پیش‌نمایش اطلاعات فقط برای همین فاکتور تغییر کرد؛ اطلاعات اصلی خریدار تغییر نکرده‌اند. هیچ ذخیره‌ای انجام نشد.');
  }
  function applyItem(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!draft) return;
    const problems: string[] = [];
    if((priceLoading||priceError)&&!draft.preservePrice)problems.push(priceError||'ابتدا خواندن سابقهٔ قیمت کامل شود.');
    if (!draft.name || !draft.unit || (!actor && !draft.productId)) problems.push('نام و واحد کالا را وارد کنید یا کالا را انتخاب کنید.');
    if (!draftAmounts || draftCalculation.result?.error) problems.push(draftRow?.error || draftCalculation.error || 'ابتدا نتیجهٔ معتبر محاسبهٔ Core را دریافت کنید.');
    setErrors(problems);
    if (problems.length) return;
    const accepted = { ...draft, id: draft.id || nextId.current++ };
    setItems(current => draft.id ? current.map(item => item.id === draft.id ? accepted : item) : [...current, accepted]);
    closeDialog(); setFeedback('ردیف به‌روزرسانی شد؛ برای ثبت، فاکتور را ذخیره یا صادر کنید.');
  }
  function resetDraft() {
    if (pendingWrite || persistBusy || issueBlocked||lifecycleBlocked||correcting) return;
    if (loaded) { applyEditor(loaded); setPersistMessage('تغییرات محلی کنار گذاشته شد؛ نسخهٔ بازشده بازیابی شد.'); return; }
    if(actor&&start){applyNew(start);return;}
    setDetails({ ...initialDetails }); setBuyerSnapshot(null); setItems([]); setBuyerQuery('');
    setPreviewAttempt(0); setDraftPreview(null); setFeedback('تغییرات محلی کنار گذاشته شد.');
  }

  function blankBuyer(): BuyerSnapshot {
    return { customerId: '', name: '', personType: '', nationalIdentifier: '', economicNumber: '', postalCode: '',
      province: '', county: '', city: '', address: '', phone: '' };
  }
  function applyNew(value:InvoiceStart){
    documentVersion.current++;
    setLoaded(null);onIdentityChange?.(null);setTaxBasisPoints(Number(value.taxBasisPoints));setNewCompanySnapshot(value.companySnapshotJson);
    setDetails({...initialDetails,buyer:'',bank:value.defaultBankId??'',date:value.dateText});
    setBuyerSnapshot(blankBuyer());setItems([]);setBuyerQuery('');setProposal('');setNumberEdited(false);setConflict(false);setOpenId('');
    nextId.current=1;setPreviewAttempt(1);setDraftPreview(null);setFeedback('فاکتور جدید آماده است.');closeDialog();
  }
  async function newInvoice(){
    if(!actor||operationLock.current||persistBusy||pendingWrite||issueBlocked||lifecycleBlocked||correcting)return;
    if(dirty&&!window.confirm('تغییرات ذخیره‌نشده کنار گذاشته شود و فاکتور جدید ساخته شود؟'))return;
    operationLock.current=true;setPersistBusy(true);setPersistError('');setPersistMessage('');
    try{const value=await readInvoiceStart();setStart(value);applyNew(value);}
    catch(e){setPersistError(e instanceof Error?e.message:'فاکتور جدید ساخته نشد.');}
    finally{operationLock.current=false;setPersistBusy(false);}
  }
  useEffect(() => {
    let active = true;
    void fetch('/api/sandbox/drafts/capabilities', { credentials: 'same-origin', cache: 'no-store' })
      .then(async response => {
        if (!response.ok) return;
        const value = await response.json() as { enabled?: boolean; writesEnabled?:boolean;actor?: string; scope?: string };
        if (!active || !value.enabled || !value.actor || value.scope !== 'local-sql-sandbox') return;
        const pending = readPending(value.actor);
        setActor(value.actor);setDraftWritesEnabled(value.writesEnabled===true); setPendingWrite(pending); setPreviewAttempt(1);
        if(pending)onPendingRecovery?.();
        setDetails(current => ({ ...current, bank: '' }));
        setBuyerSnapshot(current => current ?? blankBuyer());
      }).catch(() => { if (active) { setActor(''); setPersistError('اتصال امن یا درخواست معلق بررسی نشد؛ ذخیره غیرفعال است.'); } });
    return () => { active = false; };
  }, []);
  function applyEditor(value: DraftEditor) {
    setCorrecting(false);
    documentVersion.current++;
    const input = value.input;
    const rate = Number(input.taxBasisPoints); // Bounded rate only; money and quantities stay strings.
    if (!Number.isSafeInteger(rate) || rate < 0 || rate > 10000) throw new Error('نرخ مالیات سرور معتبر نیست.');
    const snapshot = blankBuyer();
    for (const key of Object.keys(snapshot) as (keyof BuyerSnapshot)[]) snapshot[key] = input.customer[key] ?? '';
    setLoaded(value);onIdentityChange?.(value.document.id); setTaxBasisPoints(rate); setProposal(input.proposedInvoiceNumber ?? '');setNumberEdited(false);
    setBuyerSnapshot(snapshot); setBuyerQuery('');
    setDetails({ buyer: snapshot.customerId, date: input.dateText, sale: input.saleType, contract: input.contractNumber,
      description: input.description, notes: input.notes, bank: input.bankAccountId ?? '' });
    setItems(input.items.map((item, index) => ({ id: index + 1, productId: item.productId ?? '', name: item.name,
      code: item.productCode, category: '', unit: item.unit, quantity: item.quantityText, price: item.unitPriceText,
      discount: item.discountText, sstid: item.sstid, preservePrice: true, priceSource: 'قیمت ثبت‌شده' })));
    nextId.current = input.items.length + 1; setPreviewAttempt(1); setDraftPreview(null); setConflict(false);
    setOpenId(value.document.id); setFeedback(''); closeDialog();
  }
  async function openPersisted(requestedId=openId) {
    if (!actor || operationLock.current||persistBusy || pendingWrite || issueBlocked||lifecycleBlocked||correcting) { setPersistError('بازکردن فعلاً ممکن نیست؛ ورود و درخواست ذخیره/صدور معلق را بررسی کنید.'); return; }
    if (dirty && !window.confirm('تغییرات ذخیره‌نشده کنار گذاشته شوند و فاکتور از SQL باز شود؟')) { setPersistMessage('بازکردن لغو شد؛ تغییرات فعلی حفظ شد.'); return; }
    const id = digits(requestedId);
    if (!/^[1-9][0-9]*$/.test(id)) { setPersistError('شناسهٔ پیش‌نویس باید عدد صحیح مثبت باشد.'); return; }
    operationLock.current=true;setPersistBusy(true); setPersistError(''); setPersistMessage('');
    try { const editor=await readDraft(id); applyEditor(editor); setPersistMessage('فاکتور باز شد.'); }
    catch (error) { setPersistError(error instanceof Error ? error.message : 'بازکردن انجام نشد.'); }
    finally { operationLock.current=false;setPersistBusy(false); }
  }
  async function savePersisted(retry?: PendingDraft) {
    if (!actor ||!draftWritesEnabled||operationLock.current||persistBusy || conflict || issueBlocked||lifecycleBlocked||correcting||readOnly||(!retry&&!loaded&&!start)|| (!retry && pendingWrite)) return;
    const preview = currentPreview?.result;
    if (!retry && (!preview?.valid || !preview.document)) { setPersistError('ابتدا خطاهای Core را اصلاح کنید.'); return; }
    operationLock.current=true;
    let operation: PendingDraft;
    try {
      operation = retry ?? { key: crypto.randomUUID(), actor,
        body: JSON.stringify(composeDraft(loaded?.document ?? null, preview!.document!, items.map(item => item.id))) };
      keepPending(operation); setPendingWrite(operation);
    } catch {operationLock.current=false; setPersistError('کلید بازیابی ذخیره نشد؛ هیچ درخواستی ارسال نشد.'); return; }
    setPersistBusy(true); setPersistError(''); setPersistMessage('');
    try {
      const result = await sendDraft(operation);
      const editor = await readDraft(result.id);
      applyEditor(editor); clearPending(actor); setPendingWrite(null);
      setPersistMessage('پیش‌نویس ذخیره شد.');
    } catch (error) {
      if (error instanceof DraftHttpError && (error.status === 400 || error.code === 'revision_conflict')) {
        clearPending(actor); setPendingWrite(null); setConflict(error.code === 'revision_conflict');
      }
      setPersistError(error instanceof Error ? error.message : 'نتیجهٔ ذخیره نامشخص است؛ فقط همان درخواست را دوباره ارسال کنید.');
    } finally {operationLock.current=false; setPersistBusy(false); }
  }

  useEffect(()=>{
    if(!openRequest||!actor||lastOpenRequest.current===openRequest.key)return;
    lastOpenRequest.current=openRequest.key;
    if(openRequest.id===null)void newInvoice();else void openPersisted(openRequest.id);
  },[openRequest,actor]);

  useEffect(()=>{
    if(!active)return;
    return bindInvoicePrintShortcut(window,()=>{
      if(!loaded||persistBusy||issueBlocked||lifecycleBlocked||correcting||pendingWrite){setPersistError('برای چاپ، نسخهٔ ذخیره‌شده را باز کنید و منتظر پایان عملیات بمانید.');return;}
      setPrintId(loaded.document.id);
    },()=>!document.querySelector('.invoice-print-overlay'));
  },[active,loaded,persistBusy,issueBlocked,lifecycleBlocked,correcting,pendingWrite]);

  return <section className="card customers invoice-demo" aria-labelledby="invoice-demo-heading">
    <h2 id="invoice-demo-heading" className="invoice-visually-hidden">{reconstructionMode?'بازسازی فاکتور مفقود':loaded?'ویرایش فاکتور':'صدور فاکتور'}</h2>
    {reconstructionMode&&<p role="status">حالت بازسازی: اطلاعات نسخهٔ اصلی را وارد و ذخیره کنید؛ صدور معمولی در این حالت غیرفعال است.</p>}
    {loaded && <p role="status">وضعیت: {loaded.document.status==='Cancelled'?'باطل‌شده — فقط خواندنی':loaded.document.status==='Issued'?'صادرشده — فقط خواندنی':'در حال تکمیل'}{typeof loaded.document.invoiceNumber==='string'&&<> — شمارهٔ رسمی: <bdi>{loaded.document.invoiceNumber}</bdi></>}</p>}
    <div className={loaded||taxBlocked||lifecyclePending?'invoice-top-actions':undefined}>
      <InvoiceLifecycleControls actor={actor} loaded={loaded} busy={persistBusy||!!pendingWrite||issueBlocked||taxBlocked||!!draft||!!buyerEditor||!!deleting} correcting={correcting} refreshVersion={lifecycleRefresh}
        newFinalRials={invoiceCalculation.result?.totals?.finalRials??null}
        proposal={correcting&&loaded&&currentPreview?.result?.valid&&currentPreview.result.document?composeDraft(loaded.document,currentPreview.result.document,items.map(item=>item.id)):null}
        onBeginCorrection={()=>{setCorrecting(true);setPreviewAttempt(n=>n+1);setDraftPreview(null);}}
        onDiscardCorrection={()=>{if(loaded)applyEditor(loaded);}} onPending={setLifecycleBlocked} onCommitted={applyEditor} onPrintArchive={index=>{if(loaded)setArchivePrint(loaded.document.id+'/'+index);}}/>
      <InvoiceTaxStatusControls actor={actor} loaded={loaded} busy={persistBusy||!!pendingWrite||issueBlocked||lifecyclePending||correcting||!!draft||!!buyerEditor||!!deleting} onPending={setTaxBlocked} onChanged={()=>setLifecycleRefresh(n=>n+1)}/>
    </div>
    {loaded?.document.status==='Cancelled'&&<section className="customer-details"><h3>اطلاعات ابطال ثبت‌شده</h3><p>{String(loaded.document.cancellationReason??'')}</p><p>زمان: <bdi dir="ltr">{String(loaded.document.cancelledAt??'')}</bdi> — ثبت‌کننده: <bdi>{String(loaded.document.cancelledBy??'')}</bdi></p><p>این صفحه فقط سابقه را می‌خواند؛ ابطال یا تغییر وضعیت انجام نمی‌دهد.</p></section>}
    {loaded&&relatedInvoiceIds(loaded.document).length>0&&<section className="customer-details"><h3>فاکتورهای مرتبط</h3>{relatedInvoiceIds(loaded.document).map(id=><button type="button" key={id} disabled={persistBusy||!!pendingWrite||issueBlocked} onClick={()=>void openPersisted(id)}>بازکردن فاکتور #{id}</button>)}</section>}
    <section className="invoice-status-panel" hidden={!persistBusy&&!persistMessage&&!persistError&&!conflict&&!pendingWrite} aria-label="وضعیت ذخیره و بازکردن فاکتور">
      <details hidden><summary>بازیابی با شناسهٔ داخلی — پیشرفته</summary><label htmlFor="sql-draft-id">شناسهٔ داخلی؛ شمارهٔ رسمی فاکتور نیست</label><input id="sql-draft-id" dir="ltr" value={openId} disabled={persistBusy || !!pendingWrite} onChange={event => setOpenId(event.target.value)} />
      <button type="button" disabled={!actor || persistBusy || !!pendingWrite||lifecycleBlocked||correcting} onClick={() => void openPersisted()}>بازکردن از SQL</button>
      <p>شناسه: <bdi>{currentIdentity.id}</bdi> — نسخه: <bdi>{currentIdentity.revision}</bdi>{actor && <> — کاربر: <bdi>{actor}</bdi></>}</p>
      </details>{persistBusy && <p role="status">در حال ارتباط با SQL…</p>}
      {persistMessage && <p role="status">{persistMessage}</p>}
      {persistError && <p role="alert">{persistError}</p>}
      {conflict && <p role="alert">نسخه تغییر کرده است؛ برای ادامه آخرین نسخه را از SQL باز کنید. ویرایش محلی بازنویسی نشد.</p>}
      {pendingWrite && <><p role="alert">درخواست ذخیره معلق است؛ ویرایش تازه تا مشخص‌شدن نتیجه متوقف شد.</p><button type="button" disabled={persistBusy||!draftWritesEnabled||issueBlocked} onClick={() => void savePersisted(pendingWrite)}>تلاش مجدد همان درخواست</button></>}
    </section>
    {!draftWritesEnabled&&actor&&<p role="status">ذخیرهٔ پیش‌نویس در این session غیرفعال است؛ مشاهده، محاسبه و چاپ داده‌ای را تغییر نمی‌دهند.</p>}
    {navigationBlocked&&<p role="status">پیش از خروج، تغییرات را ذخیره یا با «انصراف» کنار بگذارید؛ درخواست معلق را با همان کلید تعیین تکلیف کنید.</p>}
    <fieldset className="invoice-edit-fields" disabled={persistBusy || !!pendingWrite || issueBlocked||lifecycleBlocked || readOnly || (!!actor&&!loaded&&!start)}>
    {!readOnly&&!correcting&&actor&&numberError&&<p role="alert">{numberError} — شماره هنگام تأیید صدور دوباره بررسی می‌شود.</p>}
    {!readOnly&&!correcting&&<><label htmlFor="invoice-number">شماره فاکتور</label><input id="invoice-number" dir="ltr" inputMode="numeric" disabled={correcting} value={proposal||(numberEdited?'':automaticNumber??'')} onChange={event => {setNumberEdited(true);setProposal(event.target.value);}} placeholder={numberLoading?'در حال دریافت شماره…':automaticNumber??'شماره دلخواه'} /></>}
    <section className="customer-details"><h3>1. خریدار</h3>
      {actor&&catalogError&&<p role="alert">{catalogError}</p>}
      <SearchChoice id="invoice-buyer" label="جستجو و انتخاب خریدار *" query={buyerQuery} selectedLabel={buyerSnapshot?.name??''} onQuery={setBuyerQuery} onPick={selectBuyer} options={buyerChoices.filter(value=>value.isActive&&(actor||searchKey(value.name+' '+value.nationalIdentifier+' '+value.economicNumber).includes(searchKey(buyerQuery)))).map(value=>({id:value.customerId,label:value.name}))}/>
      {buyer ? <div className="customer-details"><h4>اطلاعات خریدار این فاکتور {actor?'':'(DEMO)'}</h4><dl><div><dt>نوع شخص — فقط خواندنی</dt><dd>{personLabel(buyer.personType)}</dd></div>{buyerFields.map(([key, label]) => <div key={key}><dt>{label}</dt><dd><bdi>{buyer[key] || '—'}</bdi></dd></div>)}</dl></div> : <p>خریدار را از فهرست انتخاب کنید.</p>}
      <button type="button" className="invoice-section-action ui-edit-action" disabled={!buyer} onClick={() => { if (buyer) { opener.current = document.activeElement as HTMLElement; setBuyerEditor({ ...buyer }); setErrors([]); } }}>ویرایش اطلاعات خریدار این فاکتور</button>
    </section>
    <section className="customer-details"><h3>2. کالاهای فاکتور</h3>
      <button type="button" className="primary invoice-section-action" onClick={() => openItem()}>+ افزودن کالا</button>
      <div className="customer-table-scroll"><table className="customer-table product-table"><caption>کالاهای فاکتور {actor?'':'— DEMO'}؛ همهٔ مبالغ ریال</caption>
        <thead><tr>{['کد کالا', 'شرح کالا و خدمات', 'تعداد', 'واحد اندازه‌گیری', 'قیمت واحد', 'تخفیف', 'مبلغ نهایی', 'عملیات'].map(label => <th key={label} scope="col">{label}</th>)}</tr></thead>
        <tbody>{items.map((item, index) => <tr key={item.id}><td><bdi>{item.code || '—'}</bdi></td><th scope="row">{item.name}</th><td><bdi>{formatEntry(item.quantity,true)}</bdi></td><td>{item.unit}</td><td><bdi>{moneyText(item.price)}</bdi><div><small>{item.priceSource}{actor?'':' — DEMO'}</small></div></td><td><bdi>{moneyText(item.discount)}</bdi></td><td><bdi>{showAmount(readOnly?storedAmounts(loaded?.document.items[index]?.storedAmounts):invoiceCalculation.result?.items[index]?.amounts, 'finalRials')}</bdi>{invoiceCalculation.result?.items[index]?.error && <p role="alert">{invoiceCalculation.result.items[index].error}</p>}</td>
          <td><div className="invoice-row-actions"><button type="button" aria-label={`ویرایش ${item.name}`} onClick={() => openItem(item)}>ویرایش</button><button type="button" aria-label={`حذف ${item.name}`} onClick={() => { opener.current = document.activeElement as HTMLElement; setDeleting(item); }}>حذف</button></div></td></tr>)}
          {!items.length && <tr><td colSpan={8}>هنوز کالایی افزوده نشده است.</td></tr>}</tbody>
      </table></div>
    </section>
    <section className="customer-details invoice-totals"><h3>3. جمع فاکتور (ریال)</h3>
      <dl>{totalFields.map(([key, label]) => <div key={key}><dt>{label}</dt><dd><bdi>{showAmount(displayedTotals, key)}</bdi></dd></div>)}</dl>
      {!!(readOnly?loaded?.amountInWords:invoiceCalculation.result?.amountInWords)&&<p>{readOnly?loaded?.amountInWords:invoiceCalculation.result?.amountInWords}</p>}
      {invoiceCalculation.loading && <p role="status">در حال دریافت محاسبهٔ Core…</p>}
      {(invoiceCalculation.error || invoiceCalculation.result?.error) && <p role="alert">{invoiceCalculation.error || invoiceCalculation.result?.error}</p>}
      {invoiceCalculation.result?.items.some(row => row.error) && <p role="alert">خطای ردیف‌ها را اصلاح کنید؛ جمع فاکتور معتبر نیست.</p>}
      <p>نرخ مالیات: {(readOnly?loaded?.taxPercentText:invoiceCalculation.result?.taxPercentText)??'—'}٪</p>
    </section>
    <section className="customer-details"><h3>4. اطلاعات تکمیلی</h3>
      <label htmlFor="invoice-bank">حساب بانکی این فاکتور</label><select id="invoice-bank" disabled={correcting} value={details.bank} onChange={event => setDetails({ ...details, bank: event.target.value })}><option value="">بدون انتخاب حساب</option>{actor ? frozenBank?<option value={details.bank}>حساب نسخهٔ ذخیره‌شده: {printedBank?.bankName??''}</option>:<>{start?.banks.map(value=><option key={value.id} value={value.id}>{value.label}</option>)}{details.bank&&!start?.banks.some(value=>value.id===details.bank)&&<option value={details.bank}>حساب تاریخی فاکتور #{details.bank}</option>}</> : banks.map(value => <option key={value.id} value={String(value.id)}>{value.bankName}{value.isDefault ? ' — پیش‌فرض' : ''}</option>)}</select>
      <p>{actor ? <>شمارهٔ شبا: <bdi dir="ltr">{(frozenBank?printedBank:sqlBank)?.iban??''}</bdi> — کارت: <bdi dir="ltr">{(frozenBank?printedBank:sqlBank)?.cardNumber??''}</bdi></> : <><bdi dir="ltr">{bank?.ibanDigits ? `IR${bank.ibanDigits}` : '—'}</bdi> — کارت: <bdi dir="ltr">{bank?.cardNumber || '—'}</bdi></>}</p>
      <div className="customer-form-grid">
        <div><label htmlFor="invoice-date">تاریخ شمسی (سال/ماه/روز) *</label><input id="invoice-date" dir="ltr" value={details.date} onChange={event => { setDetails({ ...details, date: event.target.value }); setFeedback(''); }} aria-invalid={currentDateCheck ? !currentDateCheck.valid : undefined} aria-describedby="invoice-date-help" /><small id="invoice-date-help" role={currentDateCheck && !currentDateCheck.valid ? 'alert' : 'status'}>{!currentDateCheck?'در حال بررسی تاریخ…':!currentDateCheck.valid?currentDateCheck.message:currentDateCheck.periodCaption??''}</small></div>
        <div><label htmlFor="invoice-sale">نوع فروش</label><select id="invoice-sale" value={details.sale} onChange={event => setDetails({ ...details, sale: event.target.value })}><option value="Cash">نقدی</option><option value="Credit">غیر نقدی</option></select></div>
        <div><label htmlFor="invoice-contract">شمارهٔ قرارداد (اختیاری)</label><input id="invoice-contract" value={details.contract} onChange={event => setDetails({ ...details, contract: event.target.value })} /></div>
      </div>
      <label htmlFor="invoice-description">شرح صورتحساب (اختیاری)</label><input id="invoice-description" value={details.description} onChange={event => setDetails({ ...details, description: event.target.value })} />
    </section>
    <section className="customer-details"><label htmlFor="invoice-notes">توضیحات (اختیاری)</label><textarea id="invoice-notes" rows={3} value={details.notes} onChange={event => setDetails({ ...details, notes: event.target.value })} /></section>
    {!readOnly&&previewAttempt>0&&<div className="invoice-validation">
      {!currentPreview?<p role="status">در حال بررسی اطلاعات…</p>:currentPreview.error?<p role="alert">{currentPreview.error}</p>:!!currentPreview.result?.errors.length&&<ul role="alert">{currentPreview.result.errors.map((error,index)=><li key={index}>{draftFieldLabel(error.field)}: {error.message}</li>)}</ul>}
    </div>}
    </fieldset>
    {feedback&&<p role="status">{feedback}</p>}<div className="invoice-actions"><div className="customer-toolbar"><button type="button" disabled={!actor ||!draftWritesEnabled||(!loaded&&!start)||persistBusy || !!pendingWrite || issueBlocked||lifecycleBlocked||correcting ||readOnly|| conflict || !currentPreview?.result?.valid || !!draft || !!buyerEditor || !!deleting} onClick={() => void savePersisted()}>ذخیره پیش‌نویس</button>{!readOnly&&!correcting&&<button type="button" disabled={persistBusy||!!pendingWrite||issueBlocked||lifecycleBlocked} onClick={resetDraft}>انصراف</button>}</div>
    {ordinaryIssuanceVisible(reconstructionMode,correcting)&&<InvoiceIssueControls actor={actor} loaded={loaded} busy={reconstructionPending||persistBusy||!!pendingWrite||lifecycleBlocked||!!draft||!!buyerEditor||!!deleting} setBusy={setPersistBusy} onPending={setIssueBlocked} onIssued={applyEditor}
      proposal={!readOnly&&draftWritesEnabled&&currentPreview?.result?.valid&&currentPreview.result.document?composeDraft(loaded?.document??null,currentPreview.result.document,items.map(item=>item.id)):null} dirty={!loaded||dirty} />}
    {!correcting&&<InvoiceReconstruction mode={reconstructionMode} actor={actor} loaded={loaded} dirty={!loaded||dirty} busy={persistBusy||issuePending||lifecycleBlocked||!!pendingWrite} setBusy={setPersistBusy} onPending={setReconstructionPending} onDone={applyEditor}/>}
    <button type="button" disabled={!loaded || persistBusy || issueBlocked||lifecycleBlocked||correcting || !!pendingWrite} onClick={()=>loaded && setPrintId(loaded.document.id)}>پیش‌نمایش چاپ نسخهٔ ذخیره‌شده</button>
    <button type="button" disabled={!loaded||excelBusy||persistBusy||issueBlocked||lifecycleBlocked||correcting||!!pendingWrite} onClick={async()=>{
      if(!loaded||excelBusy)return;setExcelBusy(true);setExcelError('');
      try{await downloadSingleInvoiceExcel(loaded.document.id);}catch(e){setExcelError(e instanceof Error?e.message:'دریافت فایل فاکتور انجام نشد.');}finally{setExcelBusy(false);}
    }}>{excelBusy?'در حال ساخت فایل…':'Excel فاکتور ذخیره‌شده'}</button>
    {excelError&&<p role="alert">{excelError}</p>}
    </div>
    {printId && <InvoicePrintPreview id={printId} close={()=>setPrintId(null)} />}
    {archivePrint&&<InvoicePrintPreview id={archivePrint} source="archive" close={()=>setArchivePrint(null)}/>}
    <dialog ref={dialog} className="invoice-dialog" aria-labelledby="invoice-dialog-title" onCancel={event => { event.preventDefault(); closeDialog(); }}>
      {buyerEditor && <form onSubmit={applyBuyer} noValidate><h3 id="invoice-dialog-title">ویرایش اطلاعات این فاکتور {actor?'':'— DEMO'}</h3>
        <p>نوع شخص: {personLabel(buyerEditor.personType)}</p>
        <div className="customer-form-grid">{buyerEditFields.map(([key, label]) => <div key={key}>
          <label htmlFor={`snapshot-${key}`}>{key === 'nationalIdentifier' ? buyerEditor.personType === 'Natural' ? 'کد ملی شخص حقیقی — ۱۰ رقم' : buyerEditor.personType === 'Legal' ? 'شناسهٔ ملی شخص حقوقی — ۱۱ رقم' : 'شناسه / کد ملی (نوع شخص در اطلاعات خریدار تعیین می‌شود)' : label}</label>
          {key === 'address' ? <textarea id={`snapshot-${key}`} rows={3} value={buyerEditor[key]} onChange={event => changeBuyerField(key, event.target.value)} /> : <input autoFocus={key === 'name'} id={`snapshot-${key}`} value={buyerEditor[key]} dir={['nationalIdentifier', 'postalCode', 'phone'].includes(key) ? 'ltr' : 'rtl'} inputMode={['nationalIdentifier', 'postalCode', 'phone'].includes(key) ? 'numeric' : 'text'} onChange={event => changeBuyerField(key, event.target.value)} />}
        </div>)}</div>
        {!!errors.length && <div role="alert"><ul>{errors.map(error => <li key={error}>{error}</li>)}</ul></div>}
        <div className="customer-toolbar"><button type="submit" className="primary">اعمال در همین فاکتور{actor?'':' (DEMO)'}</button><button type="button" onClick={closeDialog}>انصراف</button></div>
      </form>}
      {draft && <form onSubmit={applyItem} noValidate><h3 id="invoice-dialog-title">{draft.id ? 'ویرایش کالای فاکتور' : 'افزودن کالا به فاکتور'} {actor?'':'— DEMO'}</h3>
        {priceLoading&&<p role="status">در حال خواندن سابقهٔ قیمت…</p>}{priceError&&<p role="alert">{priceError}</p>}
        <label htmlFor="invoice-item-category">دستهٔ کالا</label><select autoFocus id="invoice-item-category" value={draft.category} onChange={event => { clearItemProduct(event.target.value); setProductQuery(''); }}><option value="">انتخاب کنید</option>{['قطعات بتنی', 'کالای موقت'].map(value => <option key={value}>{value}</option>)}</select>
        <SearchChoice id="invoice-item-product" label="جستجو و انتخاب کالا با نام یا کد" query={productQuery} selectedLabel={draft.name} disabled={!draft.category||priceLoading} onQuery={setProductQuery} onPick={selectItemProduct} options={choices.map(value=>({id:String(value.id),label:value.name+(value.code?' — '+value.code:'')}))}/>
        <label htmlFor="invoice-item-unit">واحد اندازه‌گیری</label><select id="invoice-item-unit" value={draft.unit} onChange={e=>setDraft({...draft,unit:e.target.value})}><option value="">انتخاب کنید</option>{(actor?sqlUnits:[...new Set(products.map(p=>p.unit))]).map(unit=><option key={unit}>{unit}</option>)}{draft.unit&&!(actor?sqlUnits:products.map(p=>p.unit)).includes(draft.unit)&&<option value={draft.unit}>{draft.unit} — مقدار ثبت‌شدهٔ قبلی</option>}</select>
        <p>واحد اندازه‌گیری: {draft.unit || '—'} — کد: <bdi>{draft.code || '—'}</bdi></p>
        <div className="customer-form-grid">{([['quantity', 'تعداد / مقدار *'], ['price', 'قیمت واحد (ریال) *'], ['discount', 'تخفیف (ریال، اختیاری)']] as const).map(([key, label]) => <div key={key}><label htmlFor={`invoice-item-${key}`}>{label}</label><NumericEntry id={`invoice-item-${key}`} quantity={key==='quantity'} value={draft[key]} aria-describedby={key==='price'?'invoice-price-source':undefined} onChange={value=>changeItemText(key,value)}/>{key === 'price' && <small id="invoice-price-source">{draft.priceSource || 'کالا را انتخاب کنید.'}{actor?'':' — DEMO، دادهٔ ساختگی'}</small>}</div>)}</div>
        {!!errors.length && <div role="alert"><ul>{errors.map(error => <li key={error}>{error}</li>)}</ul></div>}
        {draftCalculation.loading && <p role="status">در حال دریافت محاسبهٔ ردیف از Core…</p>}
        {(draftCalculation.error || draftRow?.error || draftCalculation.result?.error) && <p role="alert">{draftCalculation.error || draftRow?.error || draftCalculation.result?.error}</p>}
        <div className="invoice-totals"><dl>{([['grossRials', 'قبل از تخفیف'], ['netRials', 'پس از تخفیف'], ['taxRials', 'مالیات بر ارزش افزوده'], ['finalRials', 'مبلغ نهایی ردیف']] as const).map(([key, label]) => <div key={key}><dt>{label}</dt><dd><bdi>{showAmount(draftAmounts, key)}</bdi></dd></div>)}</dl></div>
        <div className="customer-toolbar"><button type="submit" className="primary" disabled={!draftAmounts || !!draftCalculation.result?.error||((priceLoading||!!priceError)&&!draft.preservePrice)}>{draft.id ? 'اعمال تغییرات ردیف' : 'افزودن کالا'}{actor?'':' (DEMO)'}</button><button type="button" onClick={closeDialog}>انصراف</button></div>
      </form>}
      {deleting && <div><h3 id="invoice-dialog-title">حذف ردیف — DEMO</h3><p>«{deleting.name}» فقط از پیش‌نویس حافظه حذف شود؟ هیچ کالایی از فهرست کالاها حذف نمی‌شود.</p><div className="customer-toolbar"><button type="button" onClick={() => { setItems(current => current.filter(item => item.id !== deleting.id)); closeDialog(); setFeedback('ردیف فقط از حافظه حذف شد.'); }}>حذف ردیف از حافظه</button><button type="button" autoFocus onClick={closeDialog}>انصراف</button></div></div>}
    </dialog>
  </section>;
}
