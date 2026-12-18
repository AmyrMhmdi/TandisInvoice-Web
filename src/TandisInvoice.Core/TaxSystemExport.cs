using System.Text.RegularExpressions;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Core;

public interface ITaxExportSource
{
    IReadOnlyList<InvoiceDocument> ReadIssued();
    IReadOnlyList<InvoiceDocument> ReadSelected(IReadOnlyDictionary<long,long> revisions);
}
public interface ITaxExcelExport { void Save(string path,IReadOnlyList<TaxExportRow> rows); }
public interface ITaxInvoiceDetailsExport { void Save(string path,IReadOnlyList<InvoiceDocument> invoices,string sellerNationalIdentifier); }
public interface IProductSstidStore { void Save(IReadOnlyDictionary<long,string> identifiers); }
public interface ITaxExportDefaults { string Read(); void Save(string identifier); }

public sealed record TaxExportRow(long InvoiceId,long Revision,int LineNumber,string InvoiceNumber,string Description,
    string ItemIdentifier,decimal Quantity,string Unit,long Fee,LineAmounts Amounts,decimal VatPercent);

// Export-only projection. Uses immutable snapshots and the same rial rounding as issuance.
public static class TaxSystemExport
{
    // Transcribed by the operator; pending confirmation against the original company source.
    public const string ProvisionalDefaultIdentifier="2720000057757";
    public static readonly IReadOnlyList<string> Headers=Array.AsReadOnly(new[]{
        "شماره صورتحساب","شرح کالا/خدمت","شناسه کالا / خدمت","مقدار / تعداد",
        "واحد اندازه گیری و سنجش","مبلغ واحد (فی)","مبلغ قبل از تخفیف","مبلغ تخفیف",
        "مبلغ بعد از تخفیف","درصد مالیات بر ارزش افزوده","مبلغ مالیات بر ارزش افزوده","مبلغ کل کالا/خدمت"});
    public static readonly IReadOnlyList<string> Codes=Array.AsReadOnly(new[]{"","sstt","sstid","am","mu","fee","prdis","dis","adis","vra","vam","tsstam"});
    public static readonly IReadOnlyList<string> Requirements=Array.AsReadOnly(new[]{"اجباری","اجباری","اجباری","اجباری","اختیاری","اجباری","اجباری","اجباری","اجباری","اجباری","اجباری","اختیاری"});
    // Literal header instructions from both reference photographs, never executable formulas.
    public static readonly IReadOnlyList<string> Instructions=Array.AsReadOnly(new[]{
        "شماره فاکتور","شرح کالا/خدمت","کد ۱۳ رقمی کالا/خدمت که باید از سامانه تجارت یا مودیان اخذ کرده باشید",
        "تعداد و یا مقدار فروش قلم کالا","واحداندازه گیری","مبلغ واحد کالا/خدمات","مبلغ واحد * تعداد",
        "میزان تخفیف کالا/خدمات به ازای هر سطر فاکتور","مبلغ بعد از تخفیف","نرخ مالیات بر ارزش افزوده",
        "Ks=Is*J\nJ : نرخ مالیات بر ارزش افزوده\nIs : مبلغ بعد از تخفیف","برابر با جمع ستون مبلغ بعد از تخفیف+ستون ارزش افزوده"});
    public static string Identifier(string value)
    {
        var normalized=PersianInput.NormalizeDigits(value.Trim());
        if(!Regex.IsMatch(normalized,"^[0-9]{13}$"))throw new DataValidationException("شناسه کالا/خدمت باید دقیقاً ۱۳ رقم باشد.");
        return normalized;
    }
    public static IReadOnlyList<TaxExportRow> Build(IReadOnlyList<InvoiceDocument> documents)
    {
        if(documents.Count==0)throw new DataValidationException("حداقل یک فاکتور را انتخاب کنید.");
        if(documents.Select(d=>d.Id).Distinct().Count()!=documents.Count || documents.Select(d=>d.InvoiceNumber).Distinct().Count()!=documents.Count)
            throw new DataValidationException("فاکتور یا شماره تکراری است؛ فهرست را تازه‌سازی کنید.");
        var result=new List<TaxExportRow>();
        foreach(var document in documents)
        {
            if(document.Status!=InvoiceStatus.Issued || string.IsNullOrWhiteSpace(document.InvoiceNumber) || document.Items.Count==0 || document.Replacements.Any(r=>r.Status==InvoiceStatus.Issued))
                throw new DataValidationException("فقط آخرین نسخهٔ فاکتور صادرشده و معتبر قابل خروجی است.");
            var amounts=document.Items.Select(i=>InvoiceCalculator.Calculate(i,document.TaxBasisPoints)).ToArray();
            if(InvoiceCalculator.Sum(amounts)!=document.Totals || document.Items.Where((item,i)=>item.StoredAmounts is null || item.StoredAmounts!=amounts[i]).Any())
                throw new DataValidationException($"مبالغ ذخیره‌شدهٔ فاکتور {document.InvoiceNumber} با ردیف‌ها تطابق ندارد؛ خروجی ساخته نشد.");
            for(var n=0;n<document.Items.Count;n++)
            {
                var item=document.Items[n];
                if(string.IsNullOrWhiteSpace(item.ProductName) || string.IsNullOrWhiteSpace(item.Unit))
                    throw new DataValidationException($"شرح یا واحد ردیف {n+1} فاکتور {document.InvoiceNumber} موجود نیست.");
                result.Add(new(document.Id,document.Revision,n+1,document.InvoiceNumber,item.ProductName,"",
                    (decimal)item.QuantityMicros/InvoiceCalculator.QuantityScale,item.Unit,item.UnitPriceRials,amounts[n],document.TaxBasisPoints/100m));
            }
        }
        return result;
    }
}
