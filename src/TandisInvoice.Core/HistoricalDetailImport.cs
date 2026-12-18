namespace TandisInvoice.Core;

public sealed record HistoricalDetailImportPlan(HistoricalDetailPreview Preview,string Digest);
public sealed record HistoricalDetailImportResult(int Imported,int Skipped,int Incomplete,int Conflicts,int Rejected,int Errors,IReadOnlyList<string> Details,string BackupPath="")
{
    public string Report=>$"واردشده: {Imported}؛ تکرار بدون تغییر: {Skipped}؛ دارای اطلاعات ناقص: {Incomplete}؛ تعارض: {Conflicts}؛ ردشده: {Rejected}؛ خطا: {Errors}";
}
// A lossless historical document, separate from current invoices and their numbering.
public sealed record HistoricalDetailSnapshot(string SheetName,long Number,int SummaryRow,int TotalRow,IReadOnlyDictionary<string,string> Cells,IReadOnlyList<HistoricalDetailItem> Items,IReadOnlyList<HistoricalDetailIssue> Issues)
{
    public static HistoricalDetailSnapshot From(HistoricalInvoiceDetail d)=>new(d.SheetName,d.Number,d.SummaryRow!.Value,d.TotalRow,d.Cells,d.Items,d.Issues);
    public HistoricalInvoiceDetail ToDetail()
    {
        var d=new HistoricalInvoiceDetail {SheetName=SheetName,Number=Number,SummaryRow=SummaryRow,TotalRow=TotalRow,Parsed=true};
        foreach(var cell in Cells)d.Cells.Add(cell.Key,cell.Value);d.Items.AddRange(Items);d.Issues.AddRange(Issues);return d;
    }
}
public sealed record StoredHistoricalDetail(HistoricalDetailSnapshot Snapshot,string SourceSha256,string SourceName,string ImportedAt)
{
    public HistoricalDetailPreview AsPreview()=>new(SourceName,SourceSha256,[Snapshot.ToDetail()],Snapshot.Issues,FromStorage:true);
}
public interface IHistoricalDetailImportStore
{
    bool CanImport {get;}
    HistoricalDetailImportPlan Prepare(HistoricalDetailPreview preview);
    HistoricalDetailImportResult Import(HistoricalDetailImportPlan plan,bool confirmed=false);
    StoredHistoricalDetail? Get(HistoricalSummaryRow row);
}
