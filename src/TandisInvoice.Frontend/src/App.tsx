import { useEffect, useState } from 'react';
import type { FormEvent } from 'react';
import InvoiceDemo from './InvoiceDemo';
import InvoiceList from './InvoiceList';
import Dashboard from './Dashboard';
import companyLogo from './assets/TBM-logo-web.png';
import ExcelManagement from './ExcelManagement';
import UnifiedInvoiceReport from './UnifiedInvoiceReport';
import Reports from './Reports';
import ProductManagement from './ProductManagement';
import TableValueFilters,{matchesValueSelections} from './TableValueFilters';
import type {ValueSelections} from './TableValueFilters';
import BackupRestore from './BackupRestore';
import CompanySettings from './CompanySettings';
import BankAccounts,{BankDigitInput} from './BankAccounts';
import {CompanyFields,companyFields} from './CompanyFields';
import type {CompanyForm} from './CompanyFields';
import {CustomerDetailsDialog,CustomerEditorDialog,customerFields,personTypeLabel} from './CustomerDialogs';
import type {CustomerForm,FormErrors} from './CustomerDialogs';

type Customer = {
  id: number | string; name: string; isActive: boolean; personType?: string;
  nationalIdentifier?: string; economicNumber?: string; postalCode?: string;
  province?: string; county?:string; city?: string; phone?: string; address?: string; notes?: string;
};
type PendingCustomer={key:string;body:string;actor:string};
const customerPendingKey=(actor:string)=>`tandis.pendingCustomer.${actor}`;

// Demo form feedback only; persistence and authoritative Core validation are not enabled.
function formDigits(value: string): string {
  return value.trim().replace(/[۰-۹٠-٩]/g, digit =>
    String(digit.charCodeAt(0) - (digit >= '۰' && digit <= '۹' ? 0x06f0 : 0x0660)));
}
type CustomerDemo = { demo: true; synthetic: true; customers: Customer[] };
function isSqlCustomers(value:unknown):value is {customers:Customer[]} {
  if(!value||typeof value!=='object')return false;
  const result=value as {scope?:unknown;readOnly?:unknown;customers?:unknown};
  return result.scope==='local-sql-sandbox'&&result.readOnly===true&&Array.isArray(result.customers)&&result.customers.every((row:unknown)=>{
    if(!row||typeof row!=='object')return false;
    const customer=row as Record<string,unknown>;
    return typeof customer.id==='string'&&/^-?[0-9]+$/.test(customer.id)&&typeof customer.isActive==='boolean'&&
      ['name','personType','nationalIdentifier','economicNumber','postalCode','province','city','phone','address','notes'].every(field=>typeof customer[field]==='string');
  });
}
type CustomerState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'success'; customers: Customer[] };

type Product = {
  id: number | null; name: string; code: string; category: string;
  unit: string; priceRials: string; isActive: boolean;
};
type ProductErrors = Partial<Record<'name' | 'code' | 'category' | 'unit' | 'priceRials', string>>;
const productCategories = ['قطعات بتنی', 'کالای موقت'];
const productUnits = ['عدد', 'متر مربع', 'سرویس'];
// Fixed, synthetic catalogue only. Prices never pass through JavaScript Number.
const demoProducts: Product[] = [
  { id: 1, name: 'DEMO - جدول بتنی', code: 'TB-001', category: 'قطعات بتنی', unit: 'عدد', priceRials: '6400000', isActive: true },
  { id: 4, name: 'DEMO - خدمات حمل', code: '', category: 'کالای موقت', unit: 'سرویس', priceRials: '1320000', isActive: true },
  { id: 3, name: 'DEMO - قطعه قدیمی', code: 'OLD-003', category: 'قطعات بتنی', unit: 'عدد', priceRials: '9223372036854775807', isActive: false },
  { id: 2, name: 'DEMO - کفپوش', code: 'KF-002', category: 'قطعات بتنی', unit: 'متر مربع', priceRials: '1250000', isActive: true },
];
function demoProductKey(value: string): string {
  return formDigits(value).replace(/ي/g, 'ی').replace(/ك/g, 'ک').toUpperCase();
}

const demoCompany: CompanyForm = {
  companyName: 'DEMO - شرکت نمونهٔ تندیس', economicNumber: '00000000001',
  nationalIdentifier: '00000000001', postalCode: '0000000001',
  province: 'استان نمونه', city: 'شهر نمونه', phone: '00000000000',
  address: 'DEMO - نشانی ساختگی برای نمایش', taxPercentage: '10',
};
// Deliberately outside every editable form and preview payload.
const demoNextInvoiceNumber = '1001';
type DemoBank = { id: number | null; bankName: string; ibanDigits: string; cardNumber: string; isDefault: boolean };
const demoBanks: DemoBank[] = [
  { id: 1, bankName: 'DEMO - بانک نمونهٔ یک', ibanDigits: '000000000000000000000001', cardNumber: '0000000000000001', isDefault: true },
  { id: 2, bankName: 'DEMO - بانک نمونهٔ دو', ibanDigits: '', cardNumber: '', isDefault: false },
];

type Page = 'dashboard' | 'customers' | 'products' | 'settings' | 'invoice' | 'invoices' | 'excel-summary' | 'excel-tax' | 'backup' | 'reports';
const navigation: { label: string; page?: Page }[] = [
  { label: 'داشبورد', page: 'dashboard' },
  { label: 'فاکتور جدید', page: 'invoice' },
  { label: 'فاکتورها', page: 'invoices' },
  { label: 'خریداران', page: 'customers' },
  { label: 'کالاها', page: 'products' },
  { label: 'گزارش‌ها', page:'reports' },
  { label: 'تنظیمات', page: 'settings' },
  { label: 'پشتیبان‌گیری',page:'backup' },
  { label: 'فاکتور کل', page:'excel-summary' },
  { label: 'سامانه', page:'excel-tax' },
];

function isCustomerDemo(value: unknown): value is CustomerDemo {
  return typeof value === 'object' && value !== null &&
    'demo' in value && value.demo === true &&
    'synthetic' in value && value.synthetic === true &&
    'customers' in value && Array.isArray(value.customers) &&
    value.customers.every((customer: unknown) =>
      typeof customer === 'object' && customer !== null &&
      'id' in customer && typeof customer.id === 'number' && Number.isSafeInteger(customer.id) &&
      'name' in customer && typeof customer.name === 'string' &&
      'isActive' in customer && typeof customer.isActive === 'boolean' &&
      ['personType', 'nationalIdentifier', 'economicNumber', 'postalCode',
        'province', 'city', 'phone', 'address', 'notes'].every(key =>
        !(key in customer) || typeof (customer as Record<string, unknown>)[key] === 'string'));
}

const persianDigits: Record<string, string> = {
  '0': '۰', '1': '۱', '2': '۲', '3': '۳', '4': '۴',
  '5': '۵', '6': '۶', '7': '۷', '8': '۸', '9': '۹',
};

// Presentation only: preserve the API's monetary string without numeric conversion.
function formatRials(value: string): string {
  const grouped = value.replace(/\B(?=([0-9]{3})+(?![0-9]))/g, '٬');
  return `${grouped.replace(/[0-9]/g, digit => persianDigits[digit])} ریال`;
}

function productDisplayFields(product: Product): [string, string][] {
  return [
    ['شناسهٔ نمایشی', product.id === null ? 'هنوز تخصیص داده نشده' : String(product.id)],
    ['نام کالا', product.name], ['کد کالا', product.code || '—'], ['دستهٔ کالا', product.category],
    ['واحد', product.unit], ['قیمت پیش‌فرض (ریال)', formatRials(product.priceRials)],
    ['وضعیت', product.isActive ? 'فعال' : 'غیرفعال'],
  ];
}

export default function App() {
  const [page, setPage] = useState<Page>('dashboard');
  const [settingsSource, setSettingsSource] = useState<'sql' | 'demo'>('sql');
  const [settingsBlocked,setSettingsBlocked]=useState(false);
  const [bankBlocked,setBankBlocked]=useState(false);
  const [invoiceOpen,setInvoiceOpen]=useState<{id:string|null;key:string;origin?:Exclude<Page,'invoice'>;reconstruction?:boolean}|null>(null);
  const invoiceOrigin=invoiceOpen?.origin??'invoices';
  const [invoiceBlocked,setInvoiceBlocked]=useState(false);
  const [reconstructionAccess,setReconstructionAccess]=useState(false);
  const [showExcelTools,setShowExcelTools]=useState(false);
  const [search, setSearch] = useState('');
  const [customerSource,setCustomerSource]=useState<'sql'|'demo'>('sql');
  const [customerWrites,setCustomerWrites]=useState(false),[customerActor,setCustomerActor]=useState('');
  const [customerBusy,setCustomerBusy]=useState(false),[customerMessage,setCustomerMessage]=useState('');
  const [customerPending,setCustomerPending]=useState<PendingCustomer|null>(null),[customerReload,setCustomerReload]=useState(0);
  const [customerOriginal,setCustomerOriginal]=useState<Customer|null>(null);
  const [customerDetails,setCustomerDetails]=useState<Customer|null>(null);
  const [customerState, setCustomerState] = useState<CustomerState>({ status: 'loading' });
  const [customerValueFilters,setCustomerValueFilters]=useState<ValueSelections>({});
  const visibleCustomers=customerState.status==='success'?customerState.customers.filter(c=>matchesValueSelections({name:c.name,nationalIdentifier:c.nationalIdentifier??'',phone:c.phone??'',personType:personTypeLabel(c.personType)},customerValueFilters)):[];
  const [selectedId, setSelectedId] = useState<Customer['id'] | null>(null);
  const [editor, setEditor] = useState<CustomerForm | null>(null);
  const [editingId, setEditingId] = useState<Customer['id'] | null>(null);
  const [errors, setErrors] = useState<FormErrors>({});
  const [preview, setPreview] = useState<(CustomerForm & { id: Customer['id'] | null }) | null>(null);
  const selected = customerState.status === 'success'
    ? customerState.customers.find(customer => customer.id === selectedId) : undefined;
  const [productSearch, setProductSearch] = useState('');
  const [productSource,setProductSource]=useState<'sql'|'demo'>('sql');
  const [productQuery, setProductQuery] = useState('');
  const [productCategory, setProductCategory] = useState('قطعات بتنی');
  const [selectedProductId, setSelectedProductId] = useState<number | null>(null);
  const [productEditor, setProductEditor] = useState<Product | null>(null);
  const [productErrors, setProductErrors] = useState<ProductErrors>({});
  const [productPreview, setProductPreview] = useState<{ kind: 'add' | 'edit' | 'activation'; product: Product } | null>(null);
  const productKey = demoProductKey(productQuery);
  const visibleProducts = demoProducts.filter(product =>
    (productCategory === 'همه' || product.category === productCategory) &&
    (demoProductKey(product.name).includes(productKey) || demoProductKey(product.code).includes(productKey)));
  const selectedProduct = visibleProducts.find(product => product.id === selectedProductId);
  const [companyEditor, setCompanyEditor] = useState<CompanyForm | null>(null);
  const [companyErrors, setCompanyErrors] = useState<Partial<Record<keyof CompanyForm, string>>>({});
  const [companyPreview, setCompanyPreview] = useState<CompanyForm | null>(null);
  const [selectedBankId, setSelectedBankId] = useState(1);
  const [bankEditor, setBankEditor] = useState<DemoBank | null>(null);
  const [bankErrors, setBankErrors] = useState<Partial<Record<'bankName' | 'ibanDigits' | 'cardNumber', string>>>({});
  const [bankPreview, setBankPreview] = useState<DemoBank | null>(null);
  const selectedBank = demoBanks.find(bank => bank.id === selectedBankId)!;
  const companyValues = companyEditor ?? demoCompany;

  function previewCompany(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!companyEditor) return;
    const value: CompanyForm = {
      ...companyEditor, companyName: companyEditor.companyName.trim(),
      economicNumber: formDigits(companyEditor.economicNumber), nationalIdentifier: formDigits(companyEditor.nationalIdentifier),
      postalCode: formDigits(companyEditor.postalCode), phone: formDigits(companyEditor.phone),
      province: companyEditor.province.trim(), city: companyEditor.city.trim(), address: companyEditor.address.trim(),
      taxPercentage: formDigits(companyEditor.taxPercentage).replace(/٫/g, '.'),
    };
    const nextErrors: Partial<Record<keyof CompanyForm, string>> = {};
    if (!value.companyName) nextErrors.companyName = 'وارد کردن نام شرکت الزامی است.';
    if (!/^[0-9]{0,11}$/.test(value.economicNumber)) nextErrors.economicNumber = 'شمارهٔ اقتصادی باید فقط شامل رقم و حداکثر ۱۱ رقم باشد.';
    if (!/^[0-9]{0,20}$/.test(value.nationalIdentifier)) nextErrors.nationalIdentifier = 'شناسهٔ ملی باید فقط شامل رقم و حداکثر ۲۰ رقم باشد.';
    if (value.postalCode && !/^[0-9]{10}$/.test(value.postalCode)) nextErrors.postalCode = 'کد پستی باید ۱۰ رقم باشد.';
    if (!/^[0-9]{0,11}$/.test(value.phone)) nextErrors.phone = 'تلفن باید فقط شامل رقم و حداکثر ۱۱ رقم باشد.';
    // Validate the percentage text without floating-point arithmetic or tax calculations.
    const [whole, fraction = ''] = value.taxPercentage.split('.');
    const integer = whole.replace(/^0+/, '') || '0';
    if (!/^[0-9]+(?:\.[0-9]{1,2})?$/.test(value.taxPercentage) || integer.length > 3 ||
        (integer.length === 3 && integer > '100') || (integer === '100' && /[1-9]/.test(fraction))) {
      nextErrors.taxPercentage = 'درصد مالیات باید بین صفر و صد و حداکثر با دو رقم اعشار باشد.';
    }
    setCompanyErrors(nextErrors);
    if (Object.keys(nextErrors).length > 0) return;
    setCompanyPreview(value);
    setCompanyEditor(null);
  }

  function openBankEditor(create: boolean) {
    setBankEditor(create ? { id: null, bankName: '', ibanDigits: '', cardNumber: '', isDefault: false } : { ...selectedBank });
    setBankErrors({});
    setBankPreview(null);
  }

  function previewBank(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!bankEditor) return;
    const value = {
      ...bankEditor, bankName: bankEditor.bankName.trim(), ibanDigits: formDigits(bankEditor.ibanDigits),
      cardNumber: formDigits(bankEditor.cardNumber),
      isDefault: bankEditor.isDefault || demoBanks.some(bank => bank.id === bankEditor.id && bank.isDefault),
    };
    const nextErrors: typeof bankErrors = {};
    if (!value.bankName) nextErrors.bankName = 'نام بانک الزامی است.';
    if (value.ibanDigits && !/^[0-9]{24}$/.test(value.ibanDigits)) nextErrors.ibanDigits = 'شمارهٔ شبا باید شامل IR و ۲۴ رقم باشد.';
    if (value.cardNumber && !/^[0-9]{16}$/.test(value.cardNumber)) nextErrors.cardNumber = 'شمارهٔ کارت باید ۱۶ رقم باشد.';
    setBankErrors(nextErrors);
    if (Object.keys(nextErrors).length > 0) return;
    setBankPreview(value);
    setBankEditor(null);
  }

  function searchProducts(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setProductQuery(productSearch);
    setSelectedProductId(null);
    setProductPreview(null);
  }

  function openProductEditor(product?: Product) {
    setProductEditor(product ? { ...product } : {
      id: null, name: '', code: '', category: productCategory === 'همه' ? 'قطعات بتنی' : productCategory,
      unit: '', priceRials: '0', isActive: true,
    });
    setProductErrors({});
    setProductPreview(null);
  }

  function previewProduct(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!productEditor) return;
    const priceText = formDigits(productEditor.priceRials).replace(/٬/g, ',');
    const price = priceText.replace(/,/g, '').replace(/^0+(?=[0-9])/, '');
    const value = { ...productEditor, name: productEditor.name.trim(), code: productEditor.code.trim(), priceRials: price };
    const nextErrors: ProductErrors = {};
    if (!value.name) nextErrors.name = 'وارد کردن نام کالا الزامی است.';
    if (!productCategories.includes(value.category)) nextErrors.category = 'دستهٔ کالا را انتخاب کنید.';
    if (!productUnits.includes(value.unit)) nextErrors.unit = 'واحد کالا را انتخاب کنید.';
    if (value.code && demoProducts.some(product => product.id !== value.id && product.code === value.code)) {
      nextErrors.code = 'کد کالا تکراری است؛ کد دیگری وارد کنید یا آن را خالی بگذارید.';
    }
    if (!/^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)$/.test(priceText) ||
        price.length > 19 || (price.length === 19 && price > '9223372036854775807')) {
      nextErrors.priceRials = 'قیمت باید یک عدد صحیح نامنفی و در محدودهٔ مجاز باشد (به ریال).';
    }
    setProductErrors(nextErrors);
    if (Object.keys(nextErrors).length > 0) return;
    setProductPreview({ kind: value.id === null ? 'add' : 'edit', product: value });
    setProductEditor(null);
  }

  function openEditor(customer?: Customer) {
    if(customerSource==='sql'&&(!customerActor||customerBusy||customerPending))return;
    setCustomerOriginal(customer??null);setCustomerMessage('');
    setEditingId(customer?.id ?? null);
    setEditor({
      name: customer?.name ?? '', personType: customer?.personType ?? '',
      nationalIdentifier: customer?.nationalIdentifier ?? '', postalCode: customer?.postalCode ?? '',
      province: customer?.province ?? '', city: customer?.city ?? '', phone: customer?.phone ?? '',
      address: customer?.address ?? '', notes: customer?.notes ?? '',
    });
    setErrors({});
    setPreview(null);
  }

  function cancelCustomer(){
    if(customerBusy||customerPending)return;
    setEditor(null);setCustomerOriginal(null);setErrors({});setCustomerMessage('تغییرات ذخیره‌نشده کنار گذاشته شد.');
  }

  function previewCustomer(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!editor) return;
    if(customerSource==='sql'){void saveSqlCustomer();return;}
    const value: CustomerForm = {
      ...editor, name: editor.name.trim(), nationalIdentifier: formDigits(editor.nationalIdentifier),
      postalCode: formDigits(editor.postalCode), phone: formDigits(editor.phone),
      province: editor.province.trim(), city: editor.city.trim(),
      address: editor.address.trim(), notes: editor.notes.trim(),
    };
    const nextErrors: FormErrors = {};
    if (!value.name) nextErrors.name = 'وارد کردن نام خریدار الزامی است.';
    if (!['', 'Natural', 'Legal'].includes(value.personType)) nextErrors.personType = 'نوع شخص معتبر نیست.';
    const identifierLength = value.personType === 'Natural' ? 10 : value.personType === 'Legal' ? 11 : 0;
    if (!/^[0-9]*$/.test(value.nationalIdentifier) || value.nationalIdentifier.length > 20 ||
        (value.nationalIdentifier && identifierLength > 0 && value.nationalIdentifier.length !== identifierLength)) {
      nextErrors.nationalIdentifier = identifierLength
        ? `شناسهٔ اختیاری باید ${identifierLength === 10 ? '۱۰' : '۱۱'} رقم باشد.`
        : 'شناسه باید فقط شامل رقم و حداکثر ۲۰ رقم باشد.';
    }
    if (value.postalCode && !/^[0-9]{10}$/.test(value.postalCode)) nextErrors.postalCode = 'کد پستی اختیاری باید ۱۰ رقم باشد.';
    if (!/^[0-9]{0,11}$/.test(value.phone)) nextErrors.phone = 'تلفن باید فقط شامل رقم و حداکثر ۱۱ رقم باشد.';
    setErrors(nextErrors);
    if (Object.keys(nextErrors).length > 0) return;
    setPreview({ ...value, id: editingId });
    setEditor(null);
  }

  async function saveSqlCustomer(retry?:PendingCustomer){
    if(!customerWrites||!customerActor||customerBusy||(!retry&&customerPending)||(!retry&&!editor))return;
    let operation:PendingCustomer;
    try{
      operation=retry??{key:crypto.randomUUID(),actor:customerActor,body:JSON.stringify({id:editingId,expected:customerOriginal,...editor})};
      if(operation.actor!==customerActor)throw new Error('هویت درخواست معلق تغییر کرده است.');
      localStorage.setItem(customerPendingKey(customerActor),JSON.stringify(operation));setCustomerPending(operation);
    }catch{setCustomerMessage('نگهداری امن کلید تکرار انجام نشد؛ هیچ درخواستی ارسال نشد.');return;}
    setCustomerBusy(true);setCustomerMessage('');
    try{
      const response=await fetch('/api/sandbox/customers',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json','Idempotency-Key':operation.key},body:operation.body});
      const result=await response.json() as {customer?:Customer;error?:string};
      if(!response.ok){
        if(response.status===400||response.status===409){localStorage.removeItem(customerPendingKey(customerActor));setCustomerPending(null);}
        throw new Error(result.error??'نتیجهٔ ثبت نامشخص است؛ فقط همان درخواست را تکرار کنید.');
      }
      if(!isSqlCustomers({scope:'local-sql-sandbox',readOnly:true,customers:[result.customer]}))throw new Error('پاسخ ثبت معتبر نیست؛ فقط همان درخواست را تکرار کنید.');
      localStorage.removeItem(customerPendingKey(customerActor));setCustomerPending(null);
      setEditor(null);setErrors({});setSearch('');setSelectedId(result.customer!.id);setCustomerReload(v=>v+1);
      setCustomerMessage(`خریدار با شناسه ${result.customer!.id} در SQL ثبت شد.`);
    }catch(error){setCustomerMessage(error instanceof Error?error.message:'نتیجهٔ ثبت نامشخص است؛ همان درخواست را تکرار کنید.');}
    finally{setCustomerBusy(false);}
  }

  useEffect(() => {
    if(page!=='customers')return;
    const controller = new AbortController();
    setCustomerWrites(false);
    setCustomerState({ status: 'loading' });
    async function loadCustomers() {
      try {
        const query = new URLSearchParams({ search });
        const response = await fetch(`/api/${customerSource==='sql'?'sandbox':'demo'}/customers?${query}`, {
          headers: { Accept: 'application/json' },
          credentials:'same-origin',cache:'no-store',
          signal: controller.signal,
        });
        if (!response.ok) throw new Error('HTTP response failed');
        const result: unknown = await response.json();
        if (!(customerSource==='sql'?isSqlCustomers(result):isCustomerDemo(result))) throw new Error('Invalid customer response');
        if (!controller.signal.aborted) {
          const capabilities=result as {writesEnabled?:boolean;actor?:string};
          setCustomerActor(customerSource==='sql'?capabilities.actor??'':'');
          if(customerSource==='sql'&&capabilities.actor){
            try{
              const stored=localStorage.getItem(customerPendingKey(capabilities.actor));
              const pending=stored?JSON.parse(stored) as PendingCustomer:null;
              if(pending&&(pending.actor!==capabilities.actor||typeof pending.body!=='string'||! /^[0-9a-f-]{36}$/i.test(pending.key)))throw new Error('Invalid pending request');
              setCustomerPending(pending);setCustomerWrites(capabilities.writesEnabled===true);
            }catch{setCustomerMessage('کلید بازیابی خریدار معتبر نیست؛ ثبت غیرفعال ماند.');}
          }
          setCustomerState({ status: 'success', customers: (result as {customers:Customer[]}).customers });
        }
      } catch {
        if (!controller.signal.aborted) setCustomerState({ status: 'error' });
      }
    }
    void loadCustomers();
    return () => controller.abort();
  }, [search,customerSource,page,customerReload]);

  return (
    <div className={`app-shell${page==='dashboard'?' dashboard-shell':''}`} dir="rtl">
      <header className="app-header">
        <div>
          <p className="brand-title">تندیس</p>
          <p className="brand-subtitle">سامانه مدیریت فاکتور</p>
        </div>
        <img className="dashboard-company-logo" src={companyLogo} alt="تندیس بتن مرکزی" width="64" height="64"/>
      </header>
      <div className="app-body">
        <nav className="sidebar" aria-label="بخش‌های برنامه">
          <ul>
            {navigation.map(item => (
              <li key={item.label}>
                <button
                  type="button"
                  disabled={!item.page || editor !== null || productEditor !== null || companyEditor !== null || bankEditor !== null || settingsBlocked || bankBlocked||invoiceBlocked}
                  aria-current={item.page === (page==='invoice'&&invoiceOpen?.id?invoiceOrigin:page) ? 'page' : undefined}
                  title={item.page ? undefined : 'این بخش هنوز در نسخهٔ وب پیاده‌سازی نشده است.'}
                  onClick={() => { if(item.page==='invoice')setInvoiceOpen({id:null,key:crypto.randomUUID()});if (item.page) setPage(item.page); }}
                >
                  <span>{item.label}</span>
                  {!item.page && <span className="unfinished">آماده نیست</span>}
                </button>
              </li>
            ))}
          </ul>
        </nav>
        <main className="page-content">
          <h1>{page === 'dashboard' ? 'داشبورد' : page === 'customers' ? 'خریداران' : page === 'products' ? 'کالاها' : page === 'invoices' ? 'فاکتورها' : page === 'invoice' ? invoiceOpen?.reconstruction?'بازسازی فاکتور مفقود':invoiceOpen?.id?'ویرایش فاکتور':'صدور فاکتور' : page==='reports'?'گزارش‌ها':page==='excel-summary'?'فاکتور کل':page==='excel-tax'?'سامانه':page==='backup'?'پشتیبان‌گیری':'تنظیمات'}</h1>
          {page==='reports'&&<Reports active onOpen={id=>{setInvoiceOpen({id,key:crypto.randomUUID(),origin:'reports'});setPage('invoice');}}/>}
          <UnifiedInvoiceReport active={page==='excel-summary'} onOpen={id=>{setInvoiceOpen({id,key:crypto.randomUUID(),origin:'excel-summary'});setPage('invoice');}}/>
          <details className="report-file-tools" hidden={page!=='excel-summary'} onToggle={e=>setShowExcelTools(e.currentTarget.open)}><summary>مدیریت فایل و سوابق</summary>{showExcelTools&&<ExcelManagement active={page==='excel-summary'} mode="summary"/>}</details>
          <ExcelManagement active={page==='excel-tax'} mode="tax"/>
          {reconstructionAccess&&page!=='invoice'&&page!=='backup'&&<p role="status">درخواست بازسازی قبلی حفظ شده است. <button type="button" onClick={()=>setPage('backup')}>ادامهٔ درخواست در پشتیبان</button></p>}
          {page==='backup'&&<BackupRestore onReconstruct={id=>{setInvoiceOpen({id,key:crypto.randomUUID(),origin:'backup',reconstruction:true});setPage('invoice');}}/>}
          <InvoiceList active={page==='invoices'} onOpen={id=>{setInvoiceOpen({id,key:crypto.randomUUID(),origin:'invoices'});setPage('invoice');}} onNew={()=>{setInvoiceOpen({id:null,key:crypto.randomUUID()});setPage('invoice');}}/>
          <div hidden={page !== 'invoice'}><InvoiceDemo onPendingRecovery={()=>setPage('invoice')} onReconstructionAccessChange={setReconstructionAccess} active={page==='invoice'} onBlockedChange={setInvoiceBlocked} onIdentityChange={id=>setInvoiceOpen(current=>!current||current.id===id?current:{...current,id})} openRequest={invoiceOpen} products={demoProducts} banks={demoBanks} companySnapshotJson={JSON.stringify({
            CompanyName: demoCompany.companyName, EconomicNumber: demoCompany.economicNumber,
            NationalIdentifier: demoCompany.nationalIdentifier, PostalCode: demoCompany.postalCode,
            Province: demoCompany.province, City: demoCompany.city, Address: demoCompany.address,
            Phone: demoCompany.phone, DefaultTaxBasisPoints: 1000
          })} /><button className="invoice-back" type="button" disabled={invoiceBlocked} onClick={()=>setPage(invoiceOrigin)}>بازگشت</button></div>
          <Dashboard active={page==='dashboard'} blocked={invoiceBlocked||settingsBlocked||bankBlocked}
            onOpen={id=>{setInvoiceOpen({id,key:crypto.randomUUID(),origin:'dashboard'});setPage('invoice');}}
            onNew={()=>{setInvoiceOpen({id:null,key:crypto.randomUUID()});setPage('invoice');}}/>
          <section className="card customers buyers-page" hidden={page !== 'customers'} aria-labelledby="customers-heading">
            <h2 id="customers-heading" className="buyers-visually-hidden">خریداران</h2>
            <div hidden><label>منبع اطلاعات<select value={customerSource} disabled={editor!==null||customerBusy||!!customerPending} onChange={event=>{setCustomerSource(event.target.value as 'sql'|'demo');setSelectedId(null);setPreview(null);setCustomerState({status:'loading'});}}><option value="sql">SQL آزمایشی</option><option value="demo">DEMO — فرم‌های پیش‌نمایش</option></select></label></div>
            {customerSource==='sql'&&!customerWrites&&<p role="status">ثبت و ویرایش در این نشست غیرفعال است.</p>}
            {customerMessage&&<p role="status">{customerMessage}</p>}
            {customerSource==='sql'&&customerPending&&<p role="alert">نتیجهٔ ثبت معلق است؛ درخواست تازه نسازید. <button type="button" disabled={!customerWrites||customerBusy} onClick={()=>void saveSqlCustomer(customerPending)}>تکرار همان درخواست</button></p>}
            <label htmlFor="customer-search">جست‌وجوی نام، شناسهٔ ملی یا شمارهٔ اقتصادی</label>
            <div className="customer-toolbar">
              <input
                id="customer-search"
                type="search"
                value={search}
                disabled={editor !== null}
                onChange={event => { setSearch(event.target.value); setSelectedId(null); setPreview(null); }}
              />
              <button type="button" className="primary" disabled={(customerSource==='sql'&&(!customerActor||!!customerPending||customerBusy))||editor !== null} onClick={() => openEditor()}>افزودن خریدار{customerSource==='demo'?' (DEMO)':''}</button>
              <button type="button" disabled={(customerSource==='sql'&&(!customerActor||!!customerPending||customerBusy||! /^[1-9][0-9]*$/.test(String(selected?.id))))||!selected || editor !== null} onClick={() => openEditor(selected)}>ویرایش{customerSource==='demo'?' (DEMO)':''}</button>
            </div>
            {customerState.status==='success'&&<TableValueFilters disabled={editor!==null||customerBusy||!!customerPending} fields={[{key:'name',label:'نام خریدار',choices:customerState.customers.map(c=>c.name)},{key:'personType',label:'نوع شخص',choices:customerState.customers.map(c=>personTypeLabel(c.personType))},{key:'nationalIdentifier',label:'شناسه ملی / کد ملی',choices:customerState.customers.map(c=>c.nationalIdentifier??'')},{key:'phone',label:'تلفن',choices:customerState.customers.map(c=>c.phone??'')}]} value={customerValueFilters} onApply={next=>{setCustomerValueFilters(next);setSelectedId(null);setPreview(null);}}/>}
            {customerState.status === 'loading' && <p role="status">در حال دریافت خریداران…</p>}
            {customerState.status === 'error' && (
              <p role="alert">دریافت خریداران انجام نشد. ورود ویندوز و اتصال به API را بررسی کنید؛ خطای SQL با دادهٔ DEMO جایگزین نمی‌شود.</p>
            )}
            {customerState.status === 'success' && (
              visibleCustomers.length === 0
                ? <p role="status">خریداری با این عبارت پیدا نشد.</p>
                : <>
                    <p role="status">تعداد خریداران: {visibleCustomers.length.toLocaleString('fa-IR',{useGrouping:false})}</p>
                    <div className="customer-table-scroll">
                    <table className="customer-table" role="grid" aria-multiselectable="false" aria-label="فهرست خریداران">
                      <caption className="buyers-visually-hidden">برای مشاهدهٔ جزئیات روی ردیف دوبار کلیک کنید یا Enter را بزنید.</caption>
                      <thead><tr><th scope="col">نام خریدار</th><th scope="col">نوع شخص</th><th scope="col">شناسه / کد ملی</th><th scope="col">تلفن</th></tr></thead>
                      <tbody>
                      {visibleCustomers.map((customer,index) => (
                        <tr key={customer.id} className={selectedId === customer.id ? 'selected' : undefined}
                          aria-selected={selectedId===customer.id}
                          tabIndex={!editor&&(selectedId===null?index===0:selectedId===customer.id)?0:-1}
                          onKeyDown={event=>{
                            if(editor)return;
                            if(event.key==='Enter'){event.preventDefault();if(!customerBusy&&!customerPending){setSelectedId(customer.id);setCustomerDetails({...customer});}}
                            else if(event.key===' '){event.preventDefault();event.currentTarget.click();}
                            if(event.key==='ArrowDown'||event.key==='ArrowUp'){
                              event.preventDefault();
                              const row=event.key==='ArrowDown'?event.currentTarget.nextElementSibling:event.currentTarget.previousElementSibling;
                              if(row instanceof HTMLElement){row.click();row.focus();}
                            }
                          }}
                          onDoubleClick={()=>{if(!editor&&!customerBusy&&!customerPending)setCustomerDetails({...customer});}}
                          onClick={event => { if (!editor) { setSelectedId(customer.id);setPreview(null);event.currentTarget.focus(); } }}>
                          <th scope="row"><bdi>{customer.name}</bdi></th>
                          <td>{personTypeLabel(customer.personType)}</td>
                          <td><bdi>{customer.nationalIdentifier || '—'}</bdi></td>
                          <td><bdi>{customer.phone || '—'}</bdi></td>
                        </tr>
                      ))}
                      </tbody>
                    </table>
                    </div>
                  </>
            )}
            <CustomerDetailsDialog customer={customerDetails} onDismiss={()=>setCustomerDetails(null)}/>
            <CustomerEditorDialog value={editor} editing={editingId!==null} sql={customerSource==='sql'} canWrite={customerWrites}
              busy={customerBusy} pending={!!customerPending} message={customerMessage} errors={errors} onChange={setEditor}
              onSubmit={previewCustomer} onCancel={cancelCustomer} onRetry={()=>{if(customerPending)void saveSqlCustomer(customerPending);}}/>
            {preview && (
              <section className="customer-details" aria-labelledby="customer-preview-heading">
                <h3 id="customer-preview-heading">پیش‌نمایش {preview.id === null ? 'افزودن' : 'ویرایش'} خریدار (DEMO)</h3>
                <p role="status">فقط پیش‌نمایش ساخته شد؛ فهرست و داده‌های سرور تغییر نکرده‌اند.</p>
                <dl>
                  <div><dt>نوع شخص</dt><dd>{personTypeLabel(preview.personType)}</dd></div>
                  {customerFields.map(field => <div key={field.key}><dt>{field.label.replace(' *', '')}</dt><dd><bdi>{preview[field.key] || '—'}</bdi></dd></div>)}
                </dl>
                <button type="button" onClick={() => setPreview(null)}>بستن پیش‌نمایش</button>
              </section>
            )}
          </section>
          {page==='products'&&<section hidden className="card customers"><label>منبع کالاها<select disabled={productEditor!==null} value={productSource} onChange={e=>setProductSource(e.target.value as 'sql'|'demo')}><option value="sql">SQL آزمایشی</option><option value="demo">DEMO — پیش‌نمایش ساختگی</option></select></label></section>}
          <ProductManagement active={page==='products'&&productSource==='sql'}/>
          <section className="card customers products" hidden={page !== 'products'||productSource!=='demo'} aria-labelledby="products-heading">
            <h2 id="products-heading">اطلاعات کالاها (DEMO)</h2>
            <p>با انتخاب یک ردیف، اطلاعات آن را مشاهده کنید. برای تغییر اطلاعات، ویرایش را بزنید.</p>
            <p id="product-demo-note">تمام کالاها ساختگی‌اند. افزودن، ویرایش و فعال‌سازی فقط پیش‌نمایش هستند؛ فهرست تغییر نمی‌کند و هیچ اطلاعاتی ذخیره یا ارسال نمی‌شود.</p>
            <form className="customer-toolbar product-search" onSubmit={searchProducts}>
              <div>
                <label htmlFor="product-category-filter">دستهٔ کالا</label>
                <select id="product-category-filter" value={productCategory} disabled={productEditor !== null}
                  onChange={event => { setProductCategory(event.target.value); setSelectedProductId(null); setProductPreview(null); }}>
                  <option value="همه">همه</option>
                  {productCategories.map(category => <option key={category}>{category}</option>)}
                </select>
              </div>
              <div className="product-search-field">
                <label htmlFor="product-search">جستجو با نام یا کد کالا</label>
                <input id="product-search" type="search" value={productSearch} disabled={productEditor !== null}
                  onChange={event => setProductSearch(event.target.value)} aria-describedby="product-demo-note" />
              </div>
              <button type="submit" disabled={productEditor !== null}>جستجو</button>
              <button type="button" className="primary" disabled={productEditor !== null} onClick={() => openProductEditor()}>افزودن کالا (DEMO)</button>
            </form>
            <p role="status">تعداد کالاهای نمایشی: {visibleProducts.length.toLocaleString('fa-IR',{useGrouping:false})}</p>
            {visibleProducts.length === 0
              ? <p role="status">کالا برای نمایش وجود ندارد. برای پیش‌نمایش مورد جدید، افزودن کالا را بزنید یا عبارت جستجو را تغییر دهید.</p>
              : <div className="customer-table-scroll">
                  <table className="customer-table product-table">
                    <caption>فهرست کالاهای ساختگی — شامل کالاهای غیرفعال</caption>
                    <thead><tr><th scope="col">انتخاب</th><th scope="col">نام کالا</th><th scope="col">کد کالا</th><th scope="col">واحد</th><th scope="col">قیمت پیش‌فرض (ریال)</th><th scope="col">وضعیت</th></tr></thead>
                    <tbody>{visibleProducts.map(product => (
                      <tr key={product.id} className={selectedProductId === product.id ? 'selected' : undefined}
                        onClick={() => { if (!productEditor) { setSelectedProductId(product.id); setProductPreview(null); } }}>
                        <td><input type="radio" name="selected-product" checked={selectedProductId === product.id}
                          disabled={productEditor !== null} aria-label={`انتخاب ${product.name}`}
                          onChange={() => { setSelectedProductId(product.id); setProductPreview(null); }} /></td>
                        <th scope="row"><bdi>{product.name}</bdi></th>
                        <td><bdi dir="ltr">{product.code || '—'}</bdi></td><td>{product.unit}</td>
                        <td><bdi dir="ltr">{formatRials(product.priceRials)}</bdi></td>
                        <td>{product.isActive ? 'فعال' : 'غیرفعال'}</td>
                      </tr>
                    ))}</tbody>
                  </table>
                </div>}
            <div className="customer-toolbar">
              <button type="button" disabled={!selectedProduct || productEditor !== null} onClick={() => openProductEditor(selectedProduct)}>ویرایش کالا (DEMO)</button>
              <button type="button" disabled={!selectedProduct || productEditor !== null}
                onClick={() => { if (selectedProduct) setProductPreview({ kind: 'activation', product: { ...selectedProduct, isActive: !selectedProduct.isActive } }); }}>
                پیش‌نمایش {selectedProduct?.isActive === false ? 'فعال کردن' : 'غیرفعال کردن'} (DEMO)
              </button>
            </div>
            <p>برای خارج کردن کالا از انتخاب‌های فاکتور جدید، آن را غیرفعال کنید. کالا و سوابق فاکتورهای قبلی حفظ می‌شوند؛ فعال‌سازی دوباره نیز ممکن است. در این DEMO فقط وضعیت پیشنهادی نمایش داده می‌شود.</p>
            {selectedProduct && !productEditor && (
              <section className="customer-details" aria-labelledby="product-details-heading">
                <h3 id="product-details-heading">جزئیات کالای انتخاب‌شده (DEMO)</h3>
                <dl>{productDisplayFields(selectedProduct).map(([label, value]) => <div key={label}><dt>{label}</dt><dd><bdi>{value}</bdi></dd></div>)}</dl>
              </section>
            )}
            {productEditor && (
              <form className="customer-editor" onSubmit={previewProduct} noValidate aria-labelledby="product-form-heading">
                <h3 id="product-form-heading">{productEditor.id === null ? 'افزودن کالا' : 'ویرایش کالا'} — فقط پیش‌نمایش (DEMO)</h3>
                <div className="customer-form-grid">
                  <div>
                    <label htmlFor="product-form-category">دستهٔ کالا *</label>
                    <select id="product-form-category" value={productEditor.category} required
                      aria-invalid={!!productErrors.category} aria-describedby={productErrors.category ? 'product-category-error' : undefined}
                      onChange={event => setProductEditor({ ...productEditor, category: event.target.value })}>
                      <option value="">انتخاب کنید</option>
                      {productCategories.map(category => <option key={category}>{category}</option>)}
                    </select>
                    {productErrors.category && <p id="product-category-error" className="field-error">{productErrors.category}</p>}
                  </div>
                  <fieldset className="customer-form-grid wide-field product-fields" disabled={!productCategories.includes(productEditor.category)}>
                    <legend className="sr-only">اطلاعات کالای نمونه</legend>
                    <div>
                      <label htmlFor="product-form-name">نام کالا *</label>
                      <input id="product-form-name" value={productEditor.name} required autoFocus
                        aria-invalid={!!productErrors.name} aria-describedby={productErrors.name ? 'product-name-error' : undefined}
                        onChange={event => setProductEditor({ ...productEditor, name: event.target.value })} />
                      {productErrors.name && <p id="product-name-error" className="field-error">{productErrors.name}</p>}
                    </div>
                    <div>
                      <label htmlFor="product-form-code">کد کالا (اختیاری)</label>
                      <input id="product-form-code" value={productEditor.code} dir="ltr"
                        aria-invalid={!!productErrors.code} aria-describedby={productErrors.code ? 'product-code-error' : undefined}
                        onChange={event => setProductEditor({ ...productEditor, code: event.target.value })} />
                      {productErrors.code && <p id="product-code-error" className="field-error">{productErrors.code}</p>}
                    </div>
                    <div>
                      <label htmlFor="product-form-unit">واحد *</label>
                      <select id="product-form-unit" value={productEditor.unit} required
                        aria-invalid={!!productErrors.unit} aria-describedby={productErrors.unit ? 'product-unit-error' : undefined}
                        onChange={event => setProductEditor({ ...productEditor, unit: event.target.value })}>
                        <option value="">انتخاب کنید</option>
                        {productUnits.map(unit => <option key={unit}>{unit}</option>)}
                      </select>
                      {productErrors.unit && <p id="product-unit-error" className="field-error">{productErrors.unit}</p>}
                      <button type="button" disabled title="مدیریت واحدها هنوز در این DEMO پیاده‌سازی نشده است.">مدیریت واحدها — آماده نیست</button>
                    </div>
                    <div>
                      <label htmlFor="product-form-price">قیمت پیش‌فرض (ریال) *</label>
                      <input id="product-form-price" value={productEditor.priceRials} dir="ltr" inputMode="numeric" required
                        aria-invalid={!!productErrors.priceRials} aria-describedby={productErrors.priceRials ? 'product-price-error' : undefined}
                        onChange={event => setProductEditor({ ...productEditor, priceRials: event.target.value })} />
                      {productErrors.priceRials && <p id="product-price-error" className="field-error">{productErrors.priceRials}</p>}
                    </div>
                    <label className="product-active"><input type="checkbox" checked={productEditor.isActive}
                      onChange={event => setProductEditor({ ...productEditor, isActive: event.target.checked })} />کالا فعال است</label>
                  </fieldset>
                </div>
                {Object.keys(productErrors).length > 0 && <p role="alert">پیش‌نمایش آماده نشد؛ فیلدهای مشخص‌شده را اصلاح کنید.</p>}
                <div className="customer-toolbar">
                  <button type="submit" className="primary">پیش‌نمایش تغییرات کالا (DEMO)</button>
                  <button type="button" onClick={() => { setProductEditor(null); setProductErrors({}); }}>انصراف</button>
                </div>
              </form>
            )}
            {productPreview && (
              <section className="customer-details" aria-labelledby="product-preview-heading">
                <h3 id="product-preview-heading">پیش‌نمایش {productPreview.kind === 'add' ? 'افزودن کالا' : productPreview.kind === 'edit' ? 'ویرایش کالا' : 'تغییر وضعیت کالا'} (DEMO)</h3>
                <p role="status">این فقط پیش‌نمایش است؛ هیچ کالا، قیمت یا وضعیتی در فهرست تغییر نکرده و چیزی ذخیره یا ارسال نشده است.</p>
                <dl>{productDisplayFields(productPreview.product).map(([label, value]) => <div key={label}><dt>{label}</dt><dd><bdi>{value}</bdi></dd></div>)}</dl>
                <button type="button" onClick={() => setProductPreview(null)}>بستن پیش‌نمایش کالا</button>
              </section>
            )}
          </section>
          {page === 'settings' && <><section hidden className="card customers"><label>منبع تنظیمات<select value={settingsSource} disabled={companyEditor !== null || bankEditor !== null || settingsBlocked || bankBlocked} onChange={e => setSettingsSource(e.target.value as 'sql' | 'demo')}><option value="sql">SQL آزمایشی — شرکت و مالیات</option><option value="demo">DEMO — پیش‌نمایش ساختگی</option></select></label></section>{settingsSource === 'sql' && <CompanySettings active={true} onBlockedChange={setSettingsBlocked} externalBlocked={bankBlocked} bankPanel={<BankAccounts active={true} blocked={settingsBlocked} onBlockedChange={setBankBlocked}/>} />}</>}
          <section className="card customers settings" hidden={page !== 'settings' || settingsSource !== 'demo'} aria-labelledby="settings-heading">
            <div className="settings-header">
              <h2 id="settings-heading">اطلاعات شرکت (DEMO)</h2>
              <button type="button" disabled={companyEditor !== null || bankEditor !== null}
                onClick={() => { setCompanyPreview(null); setBankPreview(null); setSelectedBankId(1); }}>بارگذاری دوباره</button>
            </div>
            <p>تمام اطلاعات شرکت و حساب‌ها ساختگی‌اند. ذخیره فقط پیش‌نمایش می‌سازد؛ هیچ تنظیم، حساب یا شماره‌ای ذخیره یا به سرور ارسال نمی‌شود.</p>
            <form onSubmit={previewCompany} noValidate>
              <CompanyFields value={companyValues} readOnly={!companyEditor} disabled={bankEditor !== null} errors={companyErrors} onChange={setCompanyEditor}/>
              {Object.keys(companyErrors).length > 0 && <p role="alert">پیش‌نمایش تنظیمات آماده نشد؛ فیلدهای مشخص‌شده را اصلاح کنید.</p>}
              <div className="customer-toolbar">
                {companyEditor
                  ? <>
                      <button type="submit" className="primary">ذخیره تنظیمات — پیش‌نمایش (DEMO)</button>
                      <button type="button" onClick={() => { setCompanyEditor(null); setCompanyErrors({}); }}>انصراف</button>
                    </>
                  : <button type="button" disabled={bankEditor !== null}
                      onClick={event => { event.preventDefault(); setCompanyEditor({ ...demoCompany }); setCompanyErrors({}); setCompanyPreview(null); }}>ویرایش اطلاعات شرکت (DEMO)</button>}
              </div>
            </form>
            {companyPreview && (
              <section className="customer-details" aria-labelledby="company-preview-heading">
                <h3 id="company-preview-heading">پیش‌نمایش تنظیمات شرکت (DEMO)</h3>
                <p role="status">اطلاعات اصلی و شمارهٔ فاکتور بعدی تغییر نکرده‌اند؛ این فقط پیش‌نمایش است.</p>
                <dl>{companyFields.map(field => <div key={field.key}><dt>{field.label.replace(' *', '')}</dt><dd><bdi>{companyPreview[field.key] || '—'}</bdi></dd></div>)}</dl>
                <button type="button" onClick={() => setCompanyPreview(null)}>بستن پیش‌نمایش تنظیمات</button>
              </section>
            )}
            <section className="customer-details" aria-labelledby="bank-accounts-heading">
              <h3 id="bank-accounts-heading">حساب‌های بانکی (DEMO)</h3>
              <label htmlFor="settings-bank-selection">حساب بانکی</label>
              <select id="settings-bank-selection" value={selectedBankId} disabled={companyEditor !== null || bankEditor !== null}
                onChange={event => { const bank = demoBanks.find(item => String(item.id) === event.target.value); if (bank?.id !== null && bank?.id !== undefined) setSelectedBankId(bank.id); setBankPreview(null); }}>
                {demoBanks.map(bank => <option key={bank.id} value={bank.id!}>{bank.bankName}{bank.isDefault ? ' — پیش‌فرض' : ''}</option>)}
              </select>
              <dl>
                <div><dt>نام بانک</dt><dd>{selectedBank.bankName}</dd></div>
                <div><dt>شمارهٔ شبا</dt><dd><bdi dir="ltr">{selectedBank.ibanDigits ? `IR${selectedBank.ibanDigits}` : '—'}</bdi></dd></div>
                <div><dt>شمارهٔ کارت</dt><dd><bdi dir="ltr">{selectedBank.cardNumber || '—'}</bdi></dd></div>
                <div><dt>حساب پیش‌فرض صدور</dt><dd>{selectedBank.isDefault ? 'بله' : 'خیر'}</dd></div>
              </dl>
              <div className="customer-toolbar">
                <button type="button" disabled={companyEditor !== null || bankEditor !== null} onClick={() => openBankEditor(true)}>افزودن حساب (DEMO)</button>
                <button type="button" disabled={companyEditor !== null || bankEditor !== null} onClick={() => openBankEditor(false)}>ویرایش حساب (DEMO)</button>
              </div>
            </section>
            {bankEditor && (
              <form className="customer-editor" onSubmit={previewBank} noValidate aria-labelledby="bank-form-heading">
                <h3 id="bank-form-heading">{bankEditor.id === null ? 'افزودن حساب' : 'ویرایش حساب'} — فقط پیش‌نمایش (DEMO)</h3>
                <div className="customer-form-grid">
                  <div>
                    <label htmlFor="bank-name">نام بانک *</label>
                    <input id="bank-name" value={bankEditor.bankName} required autoFocus
                      aria-invalid={!!bankErrors.bankName} aria-describedby={bankErrors.bankName ? 'bank-name-error' : undefined}
                      onChange={event => setBankEditor({ ...bankEditor, bankName: event.target.value })} />
                    {bankErrors.bankName && <p id="bank-name-error" className="field-error">{bankErrors.bankName}</p>}
                  </div>
                  <div>
                    <label htmlFor="bank-iban">شمارهٔ شبا — فقط ۲۴ رقم پس از IR</label>
                    <div className="iban-input" dir="ltr"><span aria-hidden="true">IR</span>
                      <BankDigitInput id="bank-iban" value={bankEditor.ibanDigits} limit={24}
                        aria-invalid={!!bankErrors.ibanDigits} aria-describedby={bankErrors.ibanDigits ? 'bank-iban-error' : undefined}
                        onChange={ibanDigits => setBankEditor({ ...bankEditor, ibanDigits })} />
                    </div>
                    {bankErrors.ibanDigits && <p id="bank-iban-error" className="field-error">{bankErrors.ibanDigits}</p>}
                  </div>
                  <div>
                    <label htmlFor="bank-card">شمارهٔ کارت</label>
                    <BankDigitInput id="bank-card" value={bankEditor.cardNumber} limit={16}
                      aria-invalid={!!bankErrors.cardNumber} aria-describedby={bankErrors.cardNumber ? 'bank-card-error' : undefined}
                      onChange={cardNumber => setBankEditor({ ...bankEditor, cardNumber })} />
                    {bankErrors.cardNumber && <p id="bank-card-error" className="field-error">{bankErrors.cardNumber}</p>}
                  </div>
                  <label className="bank-default"><input type="checkbox" checked={bankEditor.isDefault}
                    disabled={demoBanks.some(bank => bank.id === bankEditor.id && bank.isDefault)}
                    onChange={event => setBankEditor({ ...bankEditor, isDefault: event.target.checked })} />حساب پیش‌فرض صدور</label>
                </div>
                {Object.keys(bankErrors).length > 0 && <p role="alert">پیش‌نمایش حساب آماده نشد؛ فیلدهای مشخص‌شده را اصلاح کنید.</p>}
                <div className="customer-toolbar">
                  <button type="submit" className="primary">ذخیره حساب — پیش‌نمایش (DEMO)</button>
                  <button type="button" onClick={() => { setBankEditor(null); setBankErrors({}); }}>انصراف</button>
                </div>
              </form>
            )}
            {bankPreview && (
              <section className="customer-details" aria-labelledby="bank-preview-heading">
                <h3 id="bank-preview-heading">پیش‌نمایش حساب بانکی (DEMO)</h3>
                <p role="status">حساب‌ها و حساب پیش‌فرض فعلی تغییر نکرده‌اند؛ هیچ اطلاعاتی ذخیره نشده است.</p>
                <dl>
                  <div><dt>نام بانک</dt><dd>{bankPreview.bankName}</dd></div>
                  <div><dt>شمارهٔ شبا</dt><dd><bdi dir="ltr">{bankPreview.ibanDigits ? `IR${bankPreview.ibanDigits}` : '—'}</bdi></dd></div>
                  <div><dt>شمارهٔ کارت</dt><dd><bdi dir="ltr">{bankPreview.cardNumber || '—'}</bdi></dd></div>
                  <div><dt>حساب پیش‌فرض صدور</dt><dd>{bankPreview.isDefault ? 'بله' : 'خیر'}</dd></div>
                </dl>
                <button type="button" onClick={() => setBankPreview(null)}>بستن پیش‌نمایش حساب</button>
              </section>
            )}
            <details className="settings-advanced">
              <summary>تنظیمات پیشرفته</summary>
              <label htmlFor="settings-next-number">شماره فاکتور بعدی — فقط خواندنی (DEMO)</label>
              <input id="settings-next-number" value={demoNextInvoiceNumber} readOnly dir="ltr" aria-describedby="settings-number-note" />
              <p id="settings-number-note">شمارهٔ شروع و ادامهٔ صدور؛ شماره‌های قبلی قابل استفاده نیستند. تغییر شماره و صدور در این DEMO فعال نیست.</p>
            </details>
          </section>
        </main>
      </div>
    </div>
  );
}
