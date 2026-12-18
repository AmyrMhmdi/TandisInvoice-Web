using Microsoft.Data.Sqlite;
using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure.Excel;

internal sealed record ExcelConnectionRecord(string Path,string Hash);
internal sealed record ExcelSyncJob(long InvoiceId,string Path,ExcelSyncState State,string Error,string UpdatedAt,
    string? BaseHash,string? OutputHash,string? TemporaryPath,string? BackupPath,string? RetiredPath)
{
    internal ExcelSyncInfo Info=>new(State,Error,Path,UpdatedAt) { NeedsRecovery=OutputHash is not null && State!=ExcelSyncState.Completed };
}
internal static class ExcelSyncRepository
{
    internal static SqliteCommand Command(SqliteConnection connection,SqliteTransaction? transaction,string sql,params (string Name,object? Value)[] parameters)
    {
        var command=connection.CreateCommand(); command.Transaction=transaction; command.CommandText=sql;
        foreach(var (name,value) in parameters)
        {
            var stored=value is string path && (name is "path" or "temp" or "backup" or "retired") ? PortablePaths.Store(connection,path) : value;
            command.Parameters.AddWithValue("$"+name,stored ?? DBNull.Value);
        }
        return command;
    }
    internal static ExcelConnectionRecord? Connection(SqliteConnection connection,SqliteTransaction? transaction=null)
    {
        using var command=Command(connection,transaction,"SELECT WorkbookPath,ExpectedSha256 FROM ExcelConnection WHERE Id=1");
        using var reader=command.ExecuteReader(); return reader.Read() ? new(PortablePaths.Load(connection,reader.GetString(0)),reader.GetString(1)) : null;
    }
    internal static ExcelSyncJob? Job(SqliteConnection connection,long id,SqliteTransaction? transaction=null)
    {
        using var command=Command(connection,transaction,"SELECT InvoiceId,WorkbookPath,Status,Error,UpdatedAt,BaseHash,OutputHash,TemporaryPath,BackupPath,RetiredPath FROM ExcelSyncJobs WHERE InvoiceId=$id",("id",id));
        using var r=command.ExecuteReader();
        string? FilePath(int ordinal)=>Optional(r,ordinal) is { } path ? PortablePaths.Load(connection,path) : null;
        return !r.Read() ? null : new(r.GetInt64(0),PortablePaths.Load(connection,r.GetString(1)),Enum.Parse<ExcelSyncState>(r.GetString(2)),r.GetString(3),r.GetString(4),Optional(r,5),Optional(r,6),FilePath(7),FilePath(8),FilePath(9));
    }
    private static string? Optional(SqliteDataReader reader,int ordinal)=>reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    internal static void Queue(SqliteConnection connection,SqliteTransaction transaction,long id,string path)
    {
        using var command=Command(connection,transaction,"""
            INSERT INTO ExcelSyncJobs(InvoiceId,WorkbookPath,Status,UpdatedAt) VALUES($id,$path,'Pending',$time)
            """,("id",id),("path",path),("time",DateTime.UtcNow.ToString("O")));
        command.ExecuteNonQuery();
    }
    internal static ExclusiveWorkbook? GuardIssue(SqliteConnection connection,SqliteTransaction transaction,string number,ExcelPilotFiles? files)
    {
        var configured=Connection(connection,transaction); if(configured is null) return null;
        using var journal=Command(connection,transaction,"SELECT count(*) FROM ExcelSyncJobs WHERE Status<>'Completed' AND OutputHash IS NOT NULL");
        if(Convert.ToInt64(journal.ExecuteScalar())>0) throw new DataValidationException("همگام‌سازی ناتمام Excel را از فهرست فاکتورها با «تلاش مجدد» بازیابی کنید؛ سپس فاکتور جدید صادر کنید.");
        files ??= ExcelPilotFiles.ForApplication();
        ExclusiveWorkbook? lease=null;
        try
        {
            using var timing=PerformanceTrace.Measure("Issue.ExcelDuplicateGuard");
            lease=new ExclusiveWorkbook(files.WorkingPath(configured.Path));
            if(lease.Hash()!=configured.Hash) throw ChangedWorkbook();
            using(var zip=new System.IO.Compression.ZipArchive(lease.Stream,System.IO.Compression.ZipArchiveMode.Read,leaveOpen:true))
                if(ExcelInvoiceNumberReader.ReadVerified(zip,configured.Hash).Contains(ExcelXml.Number(number)!.Value))
                    throw new DataValidationException("شمارهٔ فاکتور قبلاً در Excel آزمایشی استفاده شده است؛ شمارهٔ استفاده‌نشدهٔ دیگری انتخاب کنید.");
            lease.Stream.Position=0; return lease;
        }
        catch(DataValidationException) {lease?.Dispose(); throw;}
        catch(Exception error) when(ExcelSynchronization.IsFileError(error))
        {lease?.Dispose(); throw new DataValidationException("بررسی Excel پیش از صدور انجام نشد. فایل آزمایشی را ببندید و اتصال را در تنظیمات بررسی کنید؛ شماره مصرف نشد.");}
    }
    internal static DataValidationException ChangedWorkbook()=>new("فایل Excel خارج از برنامه تغییر کرده است. برای حفظ تغییرات شما، بازنویسی متوقف شد؛ نسخهٔ کاری و پشتیبان را بررسی کنید.");
}
