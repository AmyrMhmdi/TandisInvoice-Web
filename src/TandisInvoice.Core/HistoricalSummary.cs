using System.Globalization;

namespace TandisInvoice.Core;

public enum SummaryRecordSource { WorkbookPreview, Historical, Application }
public interface IInvoiceSummaryReader
{
    HistoricalSummaryPreview List();
}
public sealed record SummaryIssue(int Row,string Column,string Message,bool IsError=true)
{
    public string Label => (Row>0 ? $"ردیف {Row}"+(Column.Length>0 ? $"، ستون {Column}: " : ": ") : "")+Message;
}
public sealed class HistoricalSummaryRow
{
    public required int ExcelRow {get;init;}
    public required string[] Cells {get;init;}
    public int? Year {get;set;}
    public int? Period {get;set;}
    public long? Number {get;set;}
    public long? Net {get;set;}
    public long? Tax {get;set;}
    public long? Total {get;set;}
    public decimal? Rate {get;set;}
    public string Status {get;set;}="";
    public bool IsDuplicate {get;set;}
    public List<SummaryIssue> Issues {get;}=[];
    public bool Accepted=>Issues.All(i=>!i.IsError);
    public SummaryRecordSource Source {get;init;}
    public long? ApplicationInvoiceId {get;init;}
    public long? HistoricalSummaryId {get;init;}
    public bool HasStoredDetails {get;init;}
    public InvoiceStatus? LifecycleStatus {get;init;}
    // Manual historical tax status and application lifecycle are independent.
    public bool Cancelled=>Source==SummaryRecordSource.Application ? LifecycleStatus==InvoiceStatus.Cancelled : Status=="باطل شده";
    // Display projection only: cancellation never rewrites the stored manual tax status.
    public string TaxStatusDisplay=>Cancelled ? "باطل شده" : Status;
    public string SourceLabel=>Source switch {SummaryRecordSource.Application=>"برنامه — فاکتور کامل",SummaryRecordSource.Historical=>HasStoredDetails ? "تاریخی — جزئیات ذخیره‌شده؛ فقط خواندنی" : "تاریخی — فقط خلاصه؛ بدون اقلام",_=>"پیش‌نمایش Excel"};
    public string LifecycleLabel=>LifecycleStatus switch {InvoiceStatus.Issued=>"صادرشده",InvoiceStatus.Cancelled=>"باطل‌شده",_=>"چرخهٔ داخلی ندارد"};
    public string RowHeaderLabel=>Source switch {SummaryRecordSource.Application=>"برنامه\n"+LifecycleLabel,SummaryRecordSource.Historical=>"تاریخی",_=>ExcelRow.ToString(CultureInfo.InvariantCulture)};
    public string RecordLabel=>SourceLabel+(Source==SummaryRecordSource.Historical ? $" (ردیف Excel {ExcelRow})" : Source==SummaryRecordSource.Application ? $" #{ApplicationInvoiceId}" : "")+$"؛ {LifecycleLabel}؛ وضعیت مودیان: {(Status.Length==0 ? "ثبت نشده" : Status)}";
    public string SourceInfo {get;init;}="";
    public string SourceWorkbookPath {get;init;}="";
    public string SourceWorkbookSha256 {get;init;}="";
    public string Problem=>string.Join("\n",Issues.Select(i=>i.Label));
    public string Details=>string.Join("\n",new[]{RecordLabel,Problem,SourceInfo}.Where(s=>s.Length>0));
    public object?[] Values=>[Year ?? (object)Cells[0],Cells[1],Number ?? (object)Cells[2],Cells[3],TaxStatusDisplay,Cells[5],Cells[6],Cells[7],Net ?? (object)Cells[8],Tax ?? (object)Cells[9],Total ?? (object)Cells[10],Rate ?? (object)Cells[11]];
}
public sealed record SummaryExpectation(int Count,int Cancelled,long FirstNumber,long LastNumber,decimal ValidTotal)
{
    public static SummaryExpectation CleanSample {get;}=new(100,12,3001,3100,12559606972m);
}
public sealed record HistoricalSummaryPreview(IReadOnlyList<string> Headers,IReadOnlyList<HistoricalSummaryRow> Rows,IReadOnlyList<SummaryIssue> Issues,int TotalsRows,int FormulaCells)
{
    public string? SourceSheet {get;init;}
    public int Accepted=>Rows.Count(r=>r.Accepted);
    public int Rejected=>Rows.Count-Accepted;
    public int Duplicates=>Rows.Count(r=>r.IsDuplicate);
    public int Cancelled=>Rows.Count(r=>r.Cancelled);
    public int NonCancelled=>Rows.Count(r=>r.Source==SummaryRecordSource.Application ? !r.Cancelled : r.Status is "اعلام شده" or "اعلام نشده" or "");
    public decimal ValidTotal=>Rows.Where(r=>r.Accepted && !r.Cancelled).Sum(r=>(decimal)r.Total!.Value);
    public string Report=>$"ردیف‌ها: {Rows.Count}؛ معتبر: {Accepted}؛ ردشده: {Rejected}؛ ردیف‌های تکراری: {Duplicates}؛ باطل‌شده: {Cancelled}؛ غیرباطل: {NonCancelled}\nجمع معتبر بدون ابطال: {ValidTotal.ToString("N0",CultureInfo.InvariantCulture)} ریال؛ ردیف جمع: {TotalsRows}";
}
public interface IHistoricalSummaryReader
{
    HistoricalSummaryPreview Read(string path,SummaryExpectation? expectation=null);
}
