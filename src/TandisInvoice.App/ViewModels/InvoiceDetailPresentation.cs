using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.App.ViewModels;

public sealed record DetailField(string Label,string Value)
{
    public bool IsLtr {get;init;}
}
public sealed record DetailItem(string Product,string Code,string Quantity,string Unit,string Price,string Discount,string Net,string Tax,string Final)
{
    public string Gross {get;init;}="";
    public string RowNumber {get;init;}="";
}

// Reusable screen presentation, independent of printing and database writes.
public sealed class InvoiceDetailPresentation
{
    // Print metadata comes from the document/source, never from current company settings.
    public decimal? PrintTaxRate {get;init;}
    public SaleType? PrintSaleType {get;init;}
    public string? PrintBuyerPersonType {get;init;}
    public string PrintVersion {get;init;}="";
    public string PrintWarning {get;init;}="تاریخی — فقط اطلاعات واقعی موجود";
    public string PrintCaution {get;init;}="";
    public bool FitAmountWordsToLine {get;init;}
    public Func<InvoiceDetailPresentation>? ReloadForPrint {get;init;}
    public Func<InvoiceDetailPresentation>? ReloadForExcel {get;init;}
    public InvoiceDocument? ExcelExportDocument {get;init;}
    public bool CanExportExcel {get;init;}
    public string PaymentTerms {get;init;}="شرایط پرداخت / انتخاب نوع فروش در سابقهٔ موجود تأیید نشده است.";
    private const string Missing="در سابقهٔ موجود ثبت نشده است.";
    public string Heading {get;init;}="";
    public string SourceDescription {get;init;}="";
    public string Seller {get;init;}=Missing;
    public string Buyer {get;init;}=Missing;
    public string Notes {get;init;}=Missing;
    public string Banking {get;init;}=Missing;
    public string? BankPaymentInstruction {get;init;}
    public string AmountWords {get;init;}=Missing;
    public string StatusLabel {get;init;}="";
    public string Availability {get;init;}="";
    public string DiagnosticReport {get;init;}="";
    public string Report=>DiagnosticReport.Length==0 ? SourceDescription : DiagnosticReport;
    public IReadOnlyList<DetailField> SourceFields {get;init;}=[];
    public IReadOnlyList<DetailField> HeaderFields {get;init;}=[];
    public IReadOnlyList<DetailField> SellerFields {get;init;}=[];
    public IReadOnlyList<DetailField> BuyerFields {get;init;}=[];
    public string Signatures {get;init;}="تصویر یا تأیید امضا در پایگاه داده ذخیره نشده است.";
    public string ItemsNotice {get;init;}="";
    public IReadOnlyList<DetailItem> Items {get;init;}=[];
    public IReadOnlyList<DetailField> Totals {get;init;}=[];
    public IReadOnlyList<DetailField> Breakdown=>Totals.Take(Math.Max(0,Totals.Count-1)).ToArray();
    public string FinalAmount=>Totals.LastOrDefault()?.Value ?? Missing;
    public IReadOnlyList<DetailField> SummaryFields {get;init;}=[];
    public bool HasSummaryFields=>SummaryFields.Count>0;
    public bool HasBack=>BackCommand is not null;
    public ICommand? BackCommand {get;init;}
    private static string Amount(long? value)=>value is null ? Missing : PersianInput.FormatRials(value.Value)+" ریال";
    private static string Present(string value)=>string.IsNullOrWhiteSpace(value) ? Missing : value;
    private static bool TryStoredRials(string value,out long amount)
    {
        var normalized=PersianInput.NormalizeDigits(value).Replace('٬',',').Trim();
        if(decimal.TryParse(normalized,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var parsed) && parsed>=0 && parsed<=long.MaxValue && decimal.Truncate(parsed)==parsed)
        {amount=(long)parsed;return true;}
        amount=0;return false;
    }
    private static string HistoricalAmountWords(HistoricalSummaryRow row,HistoricalInvoiceDetail detail)
    {
        if(!row.Accepted || detail.TotalRow<16)return Missing;
        var summaryTotal=row.Total;
        if(summaryTotal is null && row.Cells.Length>10 && TryStoredRials(row.Cells[10],out var storedSummaryTotal))summaryTotal=storedSummaryTotal;
        return summaryTotal is { } total && TryStoredRials(detail.Text("N"+detail.TotalRow),out var detailTotal) && detailTotal==total
            ? PersianNumberWords.ToRials(total) : Missing;
    }
    private static DetailField Field(string label,string value,bool ltr=false)=>new(label,Present(value)) {IsLtr=ltr};
    private static string Fields(params (string Label,string Value)[] fields)=>Present(string.Join("\n",fields.Where(f=>!string.IsNullOrWhiteSpace(f.Value)).Select(f=>f.Label+": "+f.Value)));
    private static DetailItem ApplicationItem(InvoiceLine line,int index,int taxBasisPoints)
    {
        // Persisted row amounts always win. Unsaved/in-memory application rows can use
        // the existing calculator for display; Excel-origin rows never enter this path.
        var amounts=line.StoredAmounts;
        if(amounts is null && !string.IsNullOrWhiteSpace(line.ProductName) && !string.IsNullOrWhiteSpace(line.Unit))
        {
            try {amounts=InvoiceCalculator.Calculate(line,taxBasisPoints);}
            catch(DataValidationException) { /* Keep invalid/missing financial data explicit. */ }
        }
        return new(Present(line.ProductName),Present(line.ProductCode),(line.QuantityMicros/1000000m).ToString("0.######",CultureInfo.InvariantCulture),Present(line.Unit),Amount(line.UnitPriceRials),Amount(line.DiscountRials),Amount(amounts?.Net),Amount(amounts?.Tax),Amount(amounts?.Final))
        {Gross=Amount(amounts?.Gross),RowNumber=(index+1).ToString(CultureInfo.InvariantCulture)};
    }
    private static string PaymentInstruction(CompanySettings? snapshot)
    {
        if(snapshot is null)return Missing;
        var destinations=new List<string>();
        var name=snapshot.BankName?.Trim() ?? "";
        var bank=name.Length==0 ? "" : " "+(name.StartsWith("بانک ",StringComparison.Ordinal) || name=="بانک" ? name : "بانک "+name);
        if(!string.IsNullOrWhiteSpace(snapshot.IBAN))destinations.Add("شماره شبا"+bank+" "+snapshot.IBAN);
        if(!string.IsNullOrWhiteSpace(snapshot.CardNumber))destinations.Add("شماره کارت"+(destinations.Count==0 ? bank : "")+" "+snapshot.CardNumber);
        if(destinations.Count==0)return Fields(("بانک",name),("اطلاعات حساب",snapshot.BankInformation));
        return "لطفآ مبلغ فوق را به "+string.Join(" و ",destinations)+(string.IsNullOrWhiteSpace(snapshot.CompanyName) ? "" : " به نام "+snapshot.CompanyName)+" واریز نمایید .";
    }
    public static InvoiceDetailPresentation FromDocument(InvoiceDocument document,string context="",Func<InvoiceDocument>? reload=null)
    {
        var seller=Missing;
        CompanySettings? snapshot=null;
        try
        {
            var s=JsonSerializer.Deserialize<CompanySettings>(document.CompanySnapshotJson);
            snapshot=s;
            if(s is not null)seller=Fields(("نام",s.CompanyName),("شناسهٔ ملی",s.NationalIdentifier),("شمارهٔ اقتصادی",s.EconomicNumber),("نشانی",s.Address),("تلفن",s.Phone),("بانک",s.BankName),("اطلاعات حساب",s.BankInformation),("شبا",s.IBAN),("کارت",s.CardNumber));
        }
        catch(JsonException) {seller="اسنپ‌شات فروشنده قابل خواندن نیست؛ اطلاعات جاری جایگزین آن نشده است.";}
        var buyer=document.Customer;
        return new()
        {
            PrintTaxRate=document.TaxBasisPoints/10000m,PrintSaleType=document.SaleType,PrintBuyerPersonType=buyer.PersonType is "Legal" or "Natural" ? buyer.PersonType : null,BankPaymentInstruction=PaymentInstruction(snapshot),
            PrintVersion=$"app:{document.Id}:{document.Revision}:{document.Status}",
            ReloadForPrint=reload is null ? null : ()=>FromDocument(reload(),context,reload),
            ReloadForExcel=reload is null ? null : ()=>FromDocument(reload(),context,reload),
            ExcelExportDocument=document,
            CanExportExcel=document.Status==InvoiceStatus.Issued && !context.Contains("تعارض",StringComparison.Ordinal),
            PrintWarning=context.Contains("نسخهٔ تاریخی اصلاح",StringComparison.Ordinal) ? "نسخهٔ بایگانی‌شده — نسخهٔ جاری نیست؛ برای فروش معتبر استفاده نشود" : document.Status==InvoiceStatus.Cancelled ? "باطل‌شده — فاقد اعتبار فروش" : document.Status==InvoiceStatus.Draft ? "پیش‌نویس — فاقد اعتبار صدور" : document.RequiresRevisedOutput ? $"اصلاح‌شده — نسخهٔ جاری {document.Revision}؛ خروجی Excel قبلی به‌روز نیست" : "فاکتور صادرشده — نسخهٔ جاری",
            PrintCaution=context.Contains("تعارض",StringComparison.Ordinal) ? "شماره دارای تعارض است؛ برای فروش معتبر استفاده نشود." : snapshot is null ? seller : "",
            PaymentTerms=document.SaleType==SaleType.Cash ? "شرایط پرداخت / نوع فروش: نقدی" : "شرایط پرداخت / نوع فروش: غیر نقدی",
            Heading=$"جزئیات فاکتور {document.InvoiceNumber ?? "پیش‌نویس"}",
            StatusLabel="برنامه — "+(document.Status switch {InvoiceStatus.Cancelled=>"باطل‌شده؛ فقط خواندنی",InvoiceStatus.Issued=>"صادرشده؛ فقط خواندنی",_=>"پیش‌نویس"}),
            HeaderFields=[Field("شماره",document.InvoiceNumber ?? "" ,true),Field("تاریخ",InvoiceDates.ToPersian(document.Date),true),Field("نوع فروش",document.SaleType==SaleType.Cash ? "نقدی" : "غیر نقدی"),Field("قرارداد",document.ContractNumber,true),Field("شرح",document.Description),Field("نرخ مالیات بر ارزش افزوده",(document.TaxBasisPoints/100m).ToString("0.##",CultureInfo.InvariantCulture)+"٪",true)],
            SellerFields=[Field("نام",snapshot?.CompanyName ?? ""),Field("شناسهٔ ملی",snapshot?.NationalIdentifier ?? "",true),Field("شمارهٔ اقتصادی",snapshot?.EconomicNumber ?? "",true),Field("استان",snapshot?.Province ?? ""),Field("شهر",snapshot?.City ?? ""),Field("کد پستی",snapshot?.PostalCode ?? "",true),Field("نشانی",snapshot?.Address ?? ""),Field("تلفن",snapshot?.Phone ?? "",true)],
            BuyerFields=[Field("نام",buyer.Name),Field(buyer.PersonType=="Natural" ? "کد ملی" : "شناسهٔ ملی",buyer.NationalIdentifier,true),Field("استان",buyer.Province),Field("شهرستان",buyer.County),Field("شهر",buyer.City),Field("کد پستی",buyer.PostalCode,true),Field("نشانی",buyer.Address),Field("تلفن",buyer.Phone,true)],
            Banking=Fields(("بانک",snapshot?.BankName ?? ""),("اطلاعات حساب",snapshot?.BankInformation ?? ""),("شبا",snapshot?.IBAN ?? ""),("کارت",snapshot?.CardNumber ?? "")),
            AmountWords=PersianNumberWords.ToRials(document.Totals.Final),
            Availability=context.Contains("تعارض",StringComparison.Ordinal) ? "این فاکتور در خلاصه دارای تعارض است؛ جزئیات منبع را بررسی کنید. اطلاعات اصلی تغییر نکرده‌اند." : snapshot is null ? seller : "اطلاعات از اسنپ‌شات زمان ثبت فاکتور؛ فیلدهای خالی مشخص شده‌اند.",
            SourceDescription=$"برنامه — فاکتور کامل #{document.Id}؛ {document.Status switch {InvoiceStatus.Cancelled=>"باطل‌شده",InvoiceStatus.Issued=>"صادرشده",_=>"پیش‌نویس"}}"+(context.Length==0 ? "" : "\nمنبع هنگام بازکردن از فاکتور کل:\n"+context),
            Seller=seller,Buyer=Fields(("نام",buyer.Name),(buyer.PersonType=="Natural" ? "کد ملی" : "شناسهٔ ملی",buyer.NationalIdentifier),("کد پستی",buyer.PostalCode),("نشانی",buyer.Address),("تلفن",buyer.Phone)),Notes=Present(document.Notes),
            Items=document.Items.Select((line,index)=>ApplicationItem(line,index,document.TaxBasisPoints)).ToArray(),
            Totals=[new("جمع کالاها",Amount(document.Totals.Gross)),new("تخفیف",Amount(document.Totals.Discount)),new("پیش از مالیات",Amount(document.Totals.Net)),new("مالیات بر ارزش افزوده",Amount(document.Totals.Tax)),new("مبلغ نهایی",Amount(document.Totals.Final))],
            SummaryFields=[new("تاریخ",InvoiceDates.ToPersian(document.Date)),new("قرارداد",Present(document.ContractNumber)),new("شرح",Present(document.Description)),new("نوع فروش",document.SaleType==SaleType.Cash ? "نقدی" : "غیر نقدی")]
        };
    }
    public static InvoiceDetailPresentation FromSummary(HistoricalSummaryRow row,IReadOnlyList<string> headers,Action? back=null)=>new()
    {
        PrintTaxRate=row.Rate,
        PrintWarning=row.Cancelled ? "باطل‌شده — سابقهٔ تاریخی؛ فاقد اعتبار فروش" : "تاریخی — فقط خلاصه؛ جزئیات اقلام موجود نیست",
        PrintCaution=row.IsDuplicate ? "شماره دارای تعارض است؛ برای فروش معتبر استفاده نشود." : "فقط خلاصه موجود است؛ اطلاعات مفقود ساخته نشده‌اند.",
        Heading=$"خلاصهٔ تاریخی شمارهٔ {row.Cells[2]} — فقط خواندنی",SourceDescription=row.Details,
            StatusLabel="تاریخی — فقط خلاصه؛ وضعیت اعلام: "+row.TaxStatusDisplay,
        HeaderFields=[Field("شماره",row.Cells[2],true),Field("تاریخ",row.Cells[7],true),Field("قرارداد",row.Cells[5],true),Field("شرح",row.Cells[6])],
        SellerFields=[Field("اطلاعات فروشنده","")],BuyerFields=[Field("نام / پروژه",row.Cells[3])],
        Availability=(row.IsDuplicate ? "شمارهٔ فاکتور دارای تعارض است؛ جزئیات منبع را بررسی کنید. " : "")+"فقط خلاصه موجود است؛ جزئیات اقلام، فروشنده و امضا در این سابقه موجود نیست.",
        Buyer=Present(row.Cells[3]),ItemsNotice="این رکورد فقط خلاصهٔ تاریخی است؛ اقلام، تعداد و قیمت ردیف‌ها موجود نیست و ساخته نشده است. برای خواندن جزئیات، به فاکتور کل برگردید و فایل Excel منبع را انتخاب کنید.",
        Totals=[new("پیش از مالیات",Amount(row.Net)),new("مالیات بر ارزش افزوده",Amount(row.Tax)),new("مبلغ نهایی",Amount(row.Total))],
        SummaryFields=headers.Select((header,index)=>new DetailField(header,index==4 ? Present(row.TaxStatusDisplay) : index==11 && row.Rate is { } rate ? rate.ToString("0.##%",CultureInfo.InvariantCulture) : Present(row.Cells[index]))).ToArray(),
        BackCommand=back is null ? null : new RelayCommand(back)
    };
    public static InvoiceDetailPresentation FromExtraction(HistoricalSummaryRow row,IReadOnlyList<string> headers,HistoricalInvoiceDetail d,HistoricalDetailPreview source,Action? back=null)
    {
        string Party(int name,int address)=>Fields(("نام",d.Text("C"+name)),("شمارهٔ اقتصادی / شناسه (متن اصلی)",d.Text("J"+name)),("استان",d.Text("C"+(name+1))),("شهرستان",d.Text("G"+(name+1))),("شهر",d.Text("N"+(name+1))),("کد پستی",d.Text("J"+(name+1))),("نشانی",d.Text("C"+address)),("تلفن",d.Text("L"+address)));
        DetailField[] PartyFields(int name,int address)=>[Field("نام",d.Text("C"+name)),Field("شمارهٔ اقتصادی / شناسه (متن اصلی)",d.Text("J"+name),true),Field("استان",d.Text("C"+(name+1))),Field("شهرستان",d.Text("G"+(name+1))),Field("شهر",d.Text("N"+(name+1))),Field("کد پستی",d.Text("J"+(name+1)),true),Field("نشانی",d.Text("C"+address)),Field("تلفن",d.Text("L"+address),true)];
        return new()
        {
            PrintTaxRate=decimal.TryParse(PersianInput.NormalizeDigits(d.Text("P16")),NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var printRate) && printRate is >=0 and <=1 ? printRate : null,
            PrintWarning=row.Cancelled ? "باطل‌شده" : "",
            // Internal validation and source provenance remain in the application report, not on the customer-facing document.
            PrintCaution="",
            FitAmountWordsToLine=true,
            Heading=$"جزئیات تاریخی شمارهٔ {d.SheetName} — {(source.FromStorage ? "ذخیره‌شده در SQLite؛ فقط خواندنی" : "پیش‌نمایش فقط خواندنی")}",
            StatusLabel="تاریخی — فقط خواندنی؛ وضعیت اعلام: "+row.TaxStatusDisplay,
            HeaderFields=[Field("شماره",row.Cells[2],true),Field("تاریخ",row.Cells[7],true),Field("قرارداد (خلاصه)",row.Cells[5],true),Field("شرح (خلاصه)",row.Cells[6]),Field("نرخ مالیات داخل برگه",d.Text("P16"),true)],
            SellerFields=PartyFields(5,7),BuyerFields=PartyFields(9,11).Select(f=>f.Label.Contains("اقتصادی",StringComparison.Ordinal) ? Field("شناسه / کد ملی","شناسهٔ تفکیک‌شده در سابقه موجود نیست؛ متن اصلی بدون تغییر در دادهٔ تاریخی محفوظ است.") : f).ToArray(),
            Availability=row.IsDuplicate ? "شمارهٔ فاکتور دارای تعارض است؛ جزئیات منبع را بررسی کنید. مقادیر اصلی تغییر نکرده‌اند." : d.Mismatched ? "اطلاعات دارای مغایرت است؛ جزئیات بررسی را باز کنید. مقادیر اصلی تغییر نکرده‌اند." : d.Incomplete ? "اطلاعات تاریخی ناقص است؛ فیلدهای ناموجود مشخص شده‌اند. جزئیات بررسی در پایین است." : "اطلاعات اصلی برگه؛ فیلدهای ناموجود مشخص شده‌اند.",
            Banking=Present(d.Text("A"+(d.TotalRow+3))),AmountWords=HistoricalAmountWords(row,d),
            SourceDescription=row.Details+"\n"+source.Report+"\nمنبع: "+System.IO.Path.GetFileName(source.SourcePath)+"\nSHA-256: "+source.SourceSha256,
            DiagnosticReport=row.Details+"\n"+source.Report,
            SourceFields=[Field("فایل منبع",source.SourcePath,true),Field("SHA-256",source.SourceSha256,true)],
            Seller=Party(5,7),Buyer=Fields(("نام",d.Text("C9")),("نشانی",d.Text("C11")),("تلفن",d.Text("L11"))),
            ItemsNotice=string.Join("\n",d.Issues.Select(i=>i.Label)),
            Items=d.Items.Select(i=>new DetailItem(Present(i.Cells["C"]),Present(i.Cells["B"]),Present(i.Cells["F"]),Present(i.Cells["H"]),Present(i.Cells["I"]),Present(i.Cells["K"]),Present(i.Cells["L"]),Present(i.Cells["M"]),Present(i.Cells["N"])) {Gross=Present(i.Cells["J"]),RowNumber=Present(i.Cells["A"])}).ToArray(),
            Totals=new[]{("J","جمع کالاها"),("K","تخفیف"),("L","پیش از مالیات"),("M","مالیات بر ارزش افزوده"),("N","مبلغ نهایی")}.Select(t=>new DetailField(t.Item2,Present(d.Text(t.Item1+d.TotalRow)))).ToArray(),
            SummaryFields=new[]{new DetailField("شمارهٔ داخل برگه",Present(d.Text("N2"))),new("تاریخ داخل برگه",Present(d.Text("N3"))),new("نرخ مالیات داخل برگه",Present(d.Text("P16")))}.Concat(FromSummary(row,headers).SummaryFields).ToArray(),
            Notes=Present(d.Text("J"+(d.TotalRow+1))),
            Signatures="فقط عنوان‌های امضا خوانده شده‌اند؛ وجود امضا یا تأیید آن بررسی نشده است.\n"+Fields(("فروشنده",d.Text("A"+(d.TotalRow+2))),("خریدار",d.Text("J"+(d.TotalRow+2)))),
            BackCommand=back is null ? null : new RelayCommand(back)
        };
    }
}
