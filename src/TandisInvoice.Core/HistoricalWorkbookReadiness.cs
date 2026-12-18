namespace TandisInvoice.Core;

public enum HistoricalReadinessSeverity { Blocking, Warning }

public sealed record HistoricalReadinessIssue(long? InvoiceNumber,string Message,HistoricalReadinessSeverity Severity)
{
    public string Label => (Severity==HistoricalReadinessSeverity.Blocking ? "مانع بررسی: " : "هشدار: ")+Message;
}

/// <summary>Read-only assessment for a future historical import decision; never creates InvoiceDocuments.</summary>
public static class HistoricalWorkbookReadiness
{
    public static IReadOnlyList<HistoricalReadinessIssue> Assess(
        HistoricalSummaryPreview summary,
        HistoricalDetailPreview details,
        IEnumerable<HistoricalSummaryRow> existingRecords,
        IEnumerable<Customer> customers,
        IEnumerable<Product> products)
    {
        var issues=new List<HistoricalReadinessIssue>();
        var existing=existingRecords.Where(r=>r.Source is SummaryRecordSource.Application or SummaryRecordSource.Historical)
            .Where(r=>r.Number.HasValue).GroupBy(r=>r.Number!.Value).ToDictionary(g=>g.Key,g=>g.ToArray());
        var customerRows=customers.ToArray();var productRows=products.ToArray();
        foreach(var issue in summary.Issues.Where(i=>i.IsError))
            issues.Add(new(null,issue.Label,HistoricalReadinessSeverity.Blocking));
        foreach(var row in summary.Rows)
        {
            if(row.Number is not {} number)continue;
            if(existing.TryGetValue(number,out var collisions))
            {
                var sources=string.Join("، ",collisions.Select(r=>r.Source==SummaryRecordSource.Application ? $"فاکتور برنامه #{r.ApplicationInvoiceId}" : "سابقهٔ تاریخی ذخیره‌شده"));
                issues.Add(new(number,$"شمارهٔ {number} از ردیف {row.ExcelRow} با {sources} تعارض دارد؛ ادغام یا بازنویسی انجام نشد.",HistoricalReadinessSeverity.Blocking));
            }
            if(!row.Accepted)continue;
            var detail=details.Sheets.Where(d=>d.Number==number && d.SummaryRow==row.ExcelRow).ToArray();
            if(detail.Length!=1)
            {
                issues.Add(new(number,$"برگهٔ جزئیاتِ یکتای متصل به صورتحساب {number} در دسترس نیست؛ اقلام و نگاشت‌ها قابل تأیید نیستند.",HistoricalReadinessSeverity.Blocking));
                continue;
            }
            var invoice=detail[0];
            foreach(var problem in invoice.Issues.Where(i=>i.Kind is DetailIssueKind.Incomplete or DetailIssueKind.Mismatch))
                issues.Add(new(number,problem.Label,HistoricalReadinessSeverity.Blocking));

            var buyerName=invoice.Text("C9");var buyer=Normalize(buyerName);var economicNumberText=invoice.Text("J9");var economicNumber=Normalize(economicNumberText);
            Customer[] buyerMatches=economicNumber.Length>0
                ? customerRows.Where(c=>Normalize(c.EconomicNumber)==economicNumber).ToArray()
                : buyer.Length==0 ? Array.Empty<Customer>() : customerRows.Where(c=>Normalize(c.Name)==buyer).ToArray();
            if(buyerMatches.Length==0)
                issues.Add(new(number,economicNumber.Length>0 ? $"شمارهٔ اقتصادی خریدار «{economicNumberText}» در فهرست مشتریان پیدا نشد؛ تطبیق صرفاً با نام انجام نشد." : $"خریدار «{buyerName}» با نام دقیق در فهرست مشتریان پیدا نشد؛ شناسهٔ مشتری از فایل قابل استنتاج نیست.",HistoricalReadinessSeverity.Blocking));
            else if(buyerMatches.Length>1)
                issues.Add(new(number,economicNumber.Length>0 ? $"شمارهٔ اقتصادی خریدار «{economicNumberText}» به {buyerMatches.Length} مشتری می‌خورد؛ نگاشت مبهم است." : $"نام خریدار «{buyerName}» به {buyerMatches.Length} مشتری می‌خورد؛ نگاشت مبهم است.",HistoricalReadinessSeverity.Blocking));
            else
                issues.Add(new(number,economicNumber.Length>0 ? $"شمارهٔ اقتصادی خریدار «{economicNumberText}» یک مشتری را نشان می‌دهد؛ شناسهٔ پایدار مشتری در فایل نیست و تأیید انسانی لازم است." : $"مشتری «{buyerName}» فقط یک نامزد دارد، اما فایل شناسهٔ پایدار مشتری ندارد؛ تأیید انسانی لازم است.",HistoricalReadinessSeverity.Warning));

            foreach(var item in invoice.Items)
            {
                var codeText=item.Cells.GetValueOrDefault("B","");var nameText=item.Cells.GetValueOrDefault("C","");var unitText=item.Cells.GetValueOrDefault("H","");
                var code=Normalize(codeText);var name=Normalize(nameText);var unit=Normalize(unitText);
                var candidates=code.Length>0
                    ? productRows.Where(p=>Normalize(p.ProductCode)==code).ToArray()
                    : productRows.Where(p=>Normalize(p.Name)==name && Normalize(p.Unit)==unit).ToArray();
                var identity=code.Length>0 ? $"کد «{codeText}»" : $"شرح/واحد «{nameText} / {unitText}»";
                if(candidates.Length==0)
                    issues.Add(new(number,$"کالای {identity} در فهرست محصولات پیدا نشد؛ شناسهٔ محصول از فایل قابل استنتاج نیست.",HistoricalReadinessSeverity.Blocking));
                else if(candidates.Length>1)
                    issues.Add(new(number,$"کالای {identity} به {candidates.Length} محصول می‌خورد؛ نگاشت مبهم است.",HistoricalReadinessSeverity.Blocking));
                else
                    issues.Add(new(number,$"کالای {identity} یک نامزد دارد، اما فایل شناسهٔ پایدار محصول ندارد؛ تأیید انسانی لازم است.",HistoricalReadinessSeverity.Warning));
            }
        }
        if(summary.Rows.Count>0)
            issues.Add(new(null,"وضعیت ستون سامانه، وضعیت گزارش‌دهی تاریخی است و به‌تنهایی چرخهٔ عمر/ابطال فاکتور را اثبات نمی‌کند؛ نوع فروش و شناسه‌های پایدار نیز در همهٔ برگه‌ها موجود نیستند.",HistoricalReadinessSeverity.Warning));
        return issues;
    }

    private static string Normalize(string? value)=>PersianInput.SearchKey(value ?? "").Trim();
}
