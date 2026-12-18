namespace TandisInvoice.Core;

public enum DetailIssueKind { Information, Incomplete, Mismatch }
public sealed record HistoricalDetailIssue(string Sheet,string Cell,string Message,DetailIssueKind Kind,bool BlocksPersistence=true)
{
    public string Label=>$"برگهٔ {Sheet}"+(Cell.Length==0 ? "" : $"، خانهٔ {Cell}")+": "+Message;
}
// Original cell text and formula caches are evidence, never a replacement InvoiceDocument.
public sealed record HistoricalDetailItem(int ExcelRow,IReadOnlyDictionary<string,string> Cells);
public sealed class HistoricalInvoiceDetail
{
    public required string SheetName {get;init;}
    public required long Number {get;init;}
    public bool Parsed {get;set;}
    public int? SummaryRow {get;set;}
    public int TotalRow {get;set;}
    public Dictionary<string,string> Cells {get;}=new(StringComparer.Ordinal);
    public List<HistoricalDetailItem> Items {get;}=[];
    public List<HistoricalDetailIssue> Issues {get;}=[];
    public bool Incomplete=>Issues.Any(i=>i.Kind==DetailIssueKind.Incomplete);
    public bool Mismatched=>Issues.Any(i=>i.Kind==DetailIssueKind.Mismatch);
    public string Text(string address)=>Cells.GetValueOrDefault(address,"");
}
public sealed record HistoricalDetailPreview(string SourcePath,string SourceSha256,IReadOnlyList<HistoricalInvoiceDetail> Sheets,IReadOnlyList<HistoricalDetailIssue> Issues,bool FromStorage=false)
{
    public int Matched=>Sheets.Count(s=>s.SummaryRow.HasValue);
    public int Parsed=>Sheets.Count(s=>s.Parsed);
    public int Incomplete=>Sheets.Count(s=>s.Incomplete);
    public int Mismatched=>Sheets.Count(s=>s.Mismatched);
    public string Report=>$"جزئیات {(FromStorage ? "ذخیره‌شده در SQLite" : "Excel")} — برگه‌ها: {Sheets.Count}؛ تطبیق با خلاصه: {Matched}؛ خوانده‌شده: {Parsed}؛ ناقص: {Incomplete}؛ دارای مغایرت: {Mismatched}؛ خلاصهٔ بدون برگه: {Issues.Count(i=>i.Sheet=="فاکتور کل")}. "+(FromStorage ? "فقط خواندنی؛ مستقل از فایل Excel." : "پیش‌نمایش؛ ذخیره فقط با تأیید جداگانه در DEMO مجاز است.");
}
public interface IHistoricalInvoiceDetailReader
{
    HistoricalDetailPreview Read(string path,HistoricalSummaryPreview summary);
}
