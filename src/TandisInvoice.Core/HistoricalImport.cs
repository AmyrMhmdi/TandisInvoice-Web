namespace TandisInvoice.Core;

public sealed record HistoricalImportPlan(string Path,string SourceSha256,long SourceLength,string SummarySha256,HistoricalSummaryPreview Preview);
public sealed record HistoricalImportResult(int Imported,int Skipped,int Conflicts,int Errors,IReadOnlyList<string> Details,string BackupPath="",string NumberingWarning="")
{
    public string Report=>$"واردشده: {Imported}؛ تکرار بدون تغییر: {Skipped}؛ تعارض: {Conflicts}؛ خطا: {Errors}";
}
public interface IHistoricalSummaryImportStore
{
    bool CanImport {get;}
    HistoricalImportPlan Prepare(string path);
    HistoricalImportResult Import(HistoricalImportPlan approved);
    HistoricalSummaryPreview List();
    string NumberingWarning();
}

// Separate explicit action; preview and DEMO-only entry points keep their original contracts.
public sealed record LegacyHistoryImportPlan(HistoricalImportPlan Summary,HistoricalDetailPreview Details,string Digest);
public interface ILegacyHistoryImportStore
{
    bool CanImport {get;}
    LegacyHistoryImportPlan Prepare(string path);
    HistoricalImportResult Import(LegacyHistoryImportPlan approved);
}
