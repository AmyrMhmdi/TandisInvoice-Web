import type { Sheet } from './InvoicePrintPreview';

export const tenItemFixturePath='/print-fixtures/ten-items';
// Fixed V1/Core golden row: quantity 1.234567, unit price 1000000,
// discount 34567, tax 1000 basis points. All expected amounts are literals.
// InvoicePrintFixtureTests independently verifies ten rows with the real Core.
export const tenItemPrintFixture:Sheet={
  id:'synthetic-print-10',revision:'0',status:'Issued',number:'PRINT-10',date:'1405/08/24',
  amountWords:'سیزده میلیون و دویست هزار ریال',taxFormula:'(9×10%)',saleType:'Cash',
  taxCaption:'جمع مالیات و عوارض ۱۰٪',firstPageTargets:true,
  seller:{CompanyName:'فروشندهٔ نمونه — فقط بررسی چاپ',NationalIdentifier:'',Province:'استان نمونه',City:'شهر نمونه',
    Address:'نشانی ساختگی',PostalCode:'',Phone:'',BankName:'بانک نمونه',BankInformation:'فقط بررسی چاپ؛ برای پرداخت معتبر نیست'},
  buyer:{'نام خریدار':'خریدار نمونه — دادهٔ ساختگی','شناسه ملی / کد ملی':'','استان':'استان نمونه','شهر':'شهر نمونه',
    'نشانی':'نشانی ساختگی','کد پستی':'','تلفن':''},
  rows:Array.from({length:10},(_,i)=>[String(i+1),'F-'+String(i+1).padStart(3,'0'),'کالای نمونه','1.234567','عدد',
    '1,000,000','1,234,567','34,567','1,200,000','120,000','1,320,000']),
  totals:['12,345,670','345,670','12,000,000','1,200,000','13,200,000'],
  notes:'نمونهٔ فقط‌خواندنی؛ هیچ ذخیره یا صدوری انجام نشده است.',contract:'',description:''
};
for(const row of tenItemPrintFixture.rows)Object.freeze(row);
Object.freeze(tenItemPrintFixture.rows);Object.freeze(tenItemPrintFixture.totals);
Object.freeze(tenItemPrintFixture.seller);Object.freeze(tenItemPrintFixture.buyer);Object.freeze(tenItemPrintFixture);
