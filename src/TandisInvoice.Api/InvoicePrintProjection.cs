using System.Globalization;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api;

// Read-only projection of the SAVED snapshot. No current master data or writes.
public static class InvoicePrintProjection
{
    public sealed record Sheet(string Id, string Revision, string Status, string? Number, string Date,
        Dictionary<string,string> Seller, Dictionary<string,string> Buyer, string[][] Rows, string[] Totals,
        string Notes, string Contract, string Description)
    {
        public string AmountWords { get; init; } = "";
        public string TaxFormula { get; init; } = "";
        public string? SaleType { get; init; }
        public string TaxCaption { get; init; } = "جمع مالیات و عوارض";
        public string BankText { get; init; } = "";
        public string Caution { get; init; } = "";
        public string DocumentKind { get; init; } = "Application";
        public bool FirstPageTargets { get; init; } = true;
        public bool FitAmountWords { get; init; }
        public bool HideSupplementaryFields { get; init; }
        public string Token { get; init; } = "";
    }
    private static Sheet Seal(Sheet sheet)=>sheet with{Token=TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(JsonSerializer.Serialize(sheet with{Token=""}))};
    private static string TaxCaption(decimal? rate)=>"جمع مالیات و عوارض"+(rate is null?"":" "+string.Concat((rate.Value*100).ToString("0.############################",CultureInfo.InvariantCulture).Select(c=>char.IsAsciiDigit(c)?(char)('۰'+c-'0'):c))+"٪");
    private static string Payment(IReadOnlyDictionary<string,string> seller)
    {
        string V(string key)=>seller.GetValueOrDefault(key)??"";
        var name=V("BankName").Trim();var bank=name.Length==0?"":" "+(name.StartsWith("بانک ",StringComparison.Ordinal)||name=="بانک"?name:"بانک "+name);
        var targets=new List<string>();
        if(!string.IsNullOrWhiteSpace(V("IBAN")))targets.Add("شماره شبا"+bank+" "+V("IBAN"));
        if(!string.IsNullOrWhiteSpace(V("CardNumber")))targets.Add("شماره کارت"+(targets.Count==0?bank:"")+" "+V("CardNumber"));
        return targets.Count==0?string.Join("\n",new[]{name.Length>0?"بانک: "+name:"",V("BankInformation").Length>0?"اطلاعات حساب: "+V("BankInformation"):""}.Where(s=>s.Length>0)):
            "لطفآ مبلغ فوق را به "+string.Join(" و ",targets)+(string.IsNullOrWhiteSpace(V("CompanyName"))?"":" به نام "+V("CompanyName"))+" واریز نمایید .";
    }
    public static Sheet Create(InvoiceDocument d,IReadOnlyList<TandisInvoice.Infrastructure.InvoiceLifecycleArchive>? history=null)
    {
        string Text(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        var seller = new Dictionary<string,string>();
        var cautions=new List<string>();
        try{using var snapshot=JsonDocument.Parse(d.CompanySnapshotJson);if(snapshot.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException();foreach(var p in snapshot.RootElement.EnumerateObject())if(p.Name!=InvoicePrintFormat.VersionKey)seller[p.Name]=p.Value.ValueKind==JsonValueKind.Null?"":p.Value.ToString();}
        catch(JsonException){cautions.Add("اطلاعات فروشندهٔ ثبت‌شده قابل خواندن نیست؛ اطلاعات جاری جایگزین نشده است.");}
        var c = d.Customer;
        var buyer = new Dictionary<string,string> { ["نام خریدار"]=c.Name,["شناسه ملی / کد ملی"]=c.NationalIdentifier,
            ["شماره اقتصادی"]=c.EconomicNumber,["استان"]=c.Province,["شهرستان (تاریخی)"]=c.County,["شهر"]=c.City,
            ["نشانی"]=c.Address,["کد پستی"]=c.PostalCode,["تلفن"]=c.Phone };
        var rows = d.Items.Select((line,i) =>
        {
            var a = line.StoredAmounts;
            if(a is null&&d.Status==InvoiceStatus.Draft&&!string.IsNullOrWhiteSpace(line.ProductName)&&!string.IsNullOrWhiteSpace(line.Unit))
                try{a=InvoiceCalculator.Calculate(line,d.TaxBasisPoints);}catch(DataValidationException){/* Missing values remain blank. */}
            if(a is null)cautions.Add("بخشی از مبالغ ردیف‌ها در سابقه موجود نیست.");
            return new[] { (i+1).ToString(CultureInfo.InvariantCulture),line.ProductCode,line.ProductName,
                ((decimal)line.QuantityMicros/InvoiceCalculator.QuantityScale).ToString("0.######",CultureInfo.InvariantCulture),line.Unit,
                Text(line.UnitPriceRials),a is null?"":Text(a.Gross),a is null?Text(line.DiscountRials):Text(a.Discount),a is null?"":Text(a.Net),a is null?"":Text(a.Tax),a is null?"":Text(a.Final) };
        }).ToArray();
        var t=d.Totals;
        return Seal(new(d.Id.ToString(CultureInfo.InvariantCulture),d.Revision.ToString(CultureInfo.InvariantCulture),d.Status.ToString(),d.InvoiceNumber,
            InvoiceDates.ToPersian(d.Date),seller,buyer,rows,[Text(t.Gross),Text(t.Discount),Text(t.Net),Text(t.Tax),Text(t.Final)],
            CustomerNotes(d,history),d.ContractNumber,d.Description)
        {
            // Exact WPF InvoiceDetailPresentation.FromDocument / print legend conventions.
            // Use saved rials, not editor/current-master data or a recalculated invoice total.
            HideSupplementaryFields=InvoicePrintFormat.HideSupplementaryFields(d.CompanySnapshotJson),
            AmountWords=PersianNumberWords.ToRials(t.Final),
            TaxFormula=d.TaxBasisPoints is >=0 and <=10000
                ? "(9×"+(d.TaxBasisPoints/100m).ToString("0.############################",CultureInfo.InvariantCulture)+"%)" : "",
            SaleType=Enum.IsDefined(d.SaleType)?d.SaleType.ToString():null,
            TaxCaption=TaxCaption(d.TaxBasisPoints is >=0 and <=10000?d.TaxBasisPoints/10000m:null),BankText=Payment(seller),Caution=string.Join(" ",cautions.Distinct())
        });
    }
    // Existing historical cells are evidence, never a reconstructed issuing document.
    public static Sheet Historical(HistoricalSummaryRow row,HistoricalDetailSnapshot? detail)
    {
        if(row.Cells.Length!=12)throw new DataValidationException("خلاصهٔ تاریخی معتبر نیست.");
        string Cell(string address)=>detail?.Cells.GetValueOrDefault(address)??"";
        string Money(string value)
        {
            var text=PersianInput.NormalizeDigits(value.Replace(" ریال","",StringComparison.Ordinal)).Replace('٬',',').Replace('٫','.');
            return decimal.TryParse(text,NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var number)?number.ToString("#,##0.############################",CultureInfo.InvariantCulture):value;
        }
        string Quantity(string value)=>decimal.TryParse(PersianInput.NormalizeDigits(value).Replace('٬',',').Replace('٫','.'),NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var n)?n.ToString("0.############################",CultureInfo.InvariantCulture):value;
        Dictionary<string,string> Seller()=>new(){["CompanyName"]=Cell("C5"),["HistoricalIdentifier"]=Cell("J5"),["NationalIdentifier"]="",["Province"]=Cell("C6"),["County"]=Cell("G6"),["City"]=Cell("N6"),["PostalCode"]=Cell("J6"),["Address"]=Cell("C7"),["Phone"]=Cell("L7")};
        var buyer=new Dictionary<string,string>{["نام خریدار"]=detail is null?row.Cells[3]:Cell("C9"),["شناسه ملی / کد ملی"]="",["شناسه اصلی (تاریخی)"]=Cell("J9"),["استان"]=Cell("C10"),["شهرستان (تاریخی)"]=Cell("G10"),["شهر"]=Cell("N10"),["کد پستی"]=Cell("J10"),["نشانی"]=Cell("C11"),["تلفن"]=Cell("L11")};
        var rows=detail?.Items.Select(i=>{string V(string key)=>i.Cells.GetValueOrDefault(key)??"";return new[]{V("A"),V("B"),V("C"),Quantity(V("F")),V("H"),Money(V("I")),Money(V("J")),Money(V("K")),Money(V("L")),Money(V("M")),Money(V("N"))};}).ToArray()??[];
        string Total(long? v)=>v is {} n?n.ToString("N0",CultureInfo.InvariantCulture):"";
        var totals=detail is null?new[]{"","",Total(row.Net),Total(row.Tax),Total(row.Total)}:new[]{"J","K","L","M","N"}.Select(c=>Money(Cell(c+detail.TotalRow))).ToArray();
        var rate=detail is null?row.Rate:decimal.TryParse(PersianInput.NormalizeDigits(Cell("P16")),NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var parsed)&&parsed is >=0 and <=1?(decimal?)parsed:null;
        var words="";
        if(detail is {TotalRow:>=16}&&row.Accepted&&row.Total is {} total&&decimal.TryParse(PersianInput.NormalizeDigits(Cell("N"+detail.TotalRow)).Replace('٬',','),NumberStyles.Float|NumberStyles.AllowThousands,CultureInfo.InvariantCulture,out var stored)&&stored>=0&&stored<=long.MaxValue&&decimal.Truncate(stored)==stored&&stored==total)words=PersianNumberWords.ToRials(total);
        var caution=row.IsDuplicate?"شماره دارای تعارض است؛ برای فروش معتبر استفاده نشود.":detail is null?"فقط خلاصه موجود است؛ جزئیات اقلام و اطلاعات مفقود ساخته نشده‌اند.":detail.Number!=row.Number||detail.Issues.Any(i=>i.Kind==DetailIssueKind.Mismatch)?"خلاصه و جزئیات تاریخی دارای مغایرت‌اند؛ مقادیر اصلی بدون تغییر نمایش داده شده‌اند.":"";
        return Seal(new("historical:"+row.HistoricalSummaryId?.ToString(CultureInfo.InvariantCulture),"0",row.Cancelled?"Cancelled":"Historical",row.Cells[2],row.Cells[7],Seller(),buyer,rows,totals,
            detail is null?"":Cell("J"+(detail.TotalRow+1)),row.Cells[5],row.Cells[6])
        {DocumentKind=detail is null?"HistoricalSummary":"HistoricalDetail",FirstPageTargets=false,FitAmountWords=detail is not null,AmountWords=words,
            TaxCaption=TaxCaption(rate),TaxFormula=rate is {} r?"(9×"+(r*100).ToString("0.############################",CultureInfo.InvariantCulture)+"%)":"",BankText=detail is null?"":Cell("A"+(detail.TotalRow+3)),Caution=caution});
    }
    // Never edit persisted Notes. Strip only the exact server-appended suffix of
    // a hash-verified correction snapshot; carry that provenance through retained
    // full-note prefixes. Ambiguous legacy edits stop printing, not erase notes.
    private static string CustomerNotes(InvoiceDocument document,IReadOnlyList<TandisInvoice.Infrastructure.InvoiceLifecycleArchive>? history)
    {
        const string marker="علت اصلاح: ";
        const string unavailable="تفکیک یادداشت مشتری از علت داخلی اصلاح قابل تأیید نیست؛ چاپ متوقف شد. سوابق اصلاح را بررسی کنید.";
        // A newly confirmed correction explicitly owns its complete customer-note
        // field. Legacy text is not stripped or guessed; all old archives remain.
        if(history is not null)
        {
            foreach(var entry in history.Where(h=>h.Action=="InvoiceCorrected"))
                if(TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.BeforeJson)!=entry.BeforeHash||TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.AfterJson)!=entry.AfterHash
                    ||entry.PrintableNotesContract is not (null or "IndependentCustomerNotes.v1"))throw new DataValidationException(unavailable);
            var current=history.Where(h=>h.Action=="InvoiceCorrected"&&h.PrintableNotesContract=="IndependentCustomerNotes.v1")
                .Where(h=>TandisInvoice.Infrastructure.DraftStorageJson.Decode(h.AfterJson).Document.Revision==document.Revision).ToArray();
            if(current.Length>1)throw new DataValidationException(unavailable);
            if(current.Length==1)
            {
                var entry=current[0];
                if(TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.BeforeJson)!=entry.BeforeHash||TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.AfterJson)!=entry.AfterHash)
                    throw new DataValidationException(unavailable);
                var before=TandisInvoice.Infrastructure.DraftStorageJson.Decode(entry.BeforeJson).Document;
                var after=TandisInvoice.Infrastructure.DraftStorageJson.Decode(entry.AfterJson).Document;
                if(before.Id!=document.Id||after.Id!=document.Id||before.Revision==long.MaxValue||after.Revision!=before.Revision+1||before.InvoiceNumber!=after.InvoiceNumber||after.InvoiceNumber!=document.InvoiceNumber||after.Notes!=document.Notes)
                    throw new DataValidationException(unavailable);
                return document.Notes;
            }
        }
        if(history is null)
        {
            if(document.Notes.Contains(marker,StringComparison.Ordinal))throw new DataValidationException(unavailable);
            return document.Notes;
        }
        var corrections=new List<(InvoiceDocument Before,InvoiceDocument After,string Reason)>();
        foreach(var entry in history.Where(h=>h.Action=="InvoiceCorrected"))
        {
            if(TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.BeforeJson)!=entry.BeforeHash
                ||TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(entry.AfterJson)!=entry.AfterHash)
                throw new DataValidationException(unavailable);
            var before=TandisInvoice.Infrastructure.DraftStorageJson.Decode(entry.BeforeJson).Document;
            var after=TandisInvoice.Infrastructure.DraftStorageJson.Decode(entry.AfterJson).Document;
            if(before.Id!=document.Id||after.Id!=document.Id)continue;
            if(after.Revision<=document.Revision)corrections.Add((before,after,entry.Reason));
        }
        string? previousRaw=null,previousClean=null;
        string WithoutPrevious(string notes)
        {
            if(previousRaw is null||previousRaw==previousClean)return notes;
            if(notes.StartsWith(previousRaw,StringComparison.Ordinal))return previousClean+notes[previousRaw.Length..];
            if(notes.Contains(marker,StringComparison.Ordinal))throw new DataValidationException(unavailable);
            return notes;
        }
        foreach(var entry in corrections.OrderBy(c=>c.After.Revision))
        {
            if(entry.Before.Revision==long.MaxValue||entry.After.Revision!=entry.Before.Revision+1
                ||entry.Before.InvoiceNumber!=entry.After.InvoiceNumber)
                throw new DataValidationException(unavailable);
            var raw=entry.After.Notes;var suffix=marker+entry.Reason.Trim();
            var start=raw.Length-suffix.Length;
            var proven=start>=0&&raw.EndsWith(suffix,StringComparison.Ordinal)&&(start==0||raw[start-1]=='\n')
                &&raw!=entry.Before.Notes;
            // Older corrections that did not append a reason must keep ordinary
            // notes, including user text containing the same words, intact.
            var customer=WithoutPrevious(proven?raw[..start]:raw);
            if(!proven&&raw!=entry.Before.Notes&&raw.Contains(marker,StringComparison.Ordinal))
                throw new DataValidationException(unavailable);
            previousRaw=raw;previousClean=customer;
        }
        if(corrections.Count==0&&document.RequiresRevisedOutput&&document.Notes.Contains(marker,StringComparison.Ordinal))
            throw new DataValidationException(unavailable);
        return WithoutPrevious(document.Notes);
    }
    public static Sheet Archive(long sourceId,int index,TandisInvoice.Infrastructure.InvoiceLifecycleArchive archive,
        IReadOnlyList<TandisInvoice.Infrastructure.InvoiceLifecycleArchive>? history=null)
    {
        if(index<0||TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(archive.BeforeJson)!=archive.BeforeHash||TandisInvoice.Infrastructure.InvoiceLifecycleRules.Hash(archive.AfterJson)!=archive.AfterHash)
            throw new DataValidationException("نسخهٔ بایگانی قابل تأیید نیست.");
        var d=TandisInvoice.Infrastructure.DraftStorageJson.Decode(archive.BeforeJson).Document;
        if(d.Id!=sourceId)throw new DataValidationException("نسخهٔ بایگانی متعلق به این فاکتور نیست.");
        var sheet=Create(d,history);
        return Seal(sheet with{Id="archive:"+sourceId.ToString(CultureInfo.InvariantCulture)+":"+index.ToString(CultureInfo.InvariantCulture),Status="Archived",DocumentKind="Archive",
            Caution=sheet.Caution+(d.Status==InvoiceStatus.Cancelled?" نسخهٔ منبع باطل‌شده است.":"")});
    }
}
