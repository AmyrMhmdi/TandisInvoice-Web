namespace TandisInvoice.Core;

public enum ExcelSyncState { Pending, Completed, Failed }
public sealed record ExcelSyncInfo(ExcelSyncState State, string Error, string WorkbookPath, string UpdatedAt)
{
    public bool NeedsRecovery { get; init; }
    public string Label => State switch { ExcelSyncState.Pending => "در انتظار ثبت", ExcelSyncState.Completed => "ثبت‌شده در Excel", _ => "نیاز به بررسی" };
}
public sealed record ExcelConnectionInfo(string WorkbookPath, string Status, bool IsReady);
public interface IExcelSynchronization
{
    ExcelConnectionInfo Connection();
    void Connect(string workbookPath);
    ExcelSyncInfo? Get(long invoiceId);
    ExcelSyncInfo Synchronize(long invoiceId);
    void Recover();
}
