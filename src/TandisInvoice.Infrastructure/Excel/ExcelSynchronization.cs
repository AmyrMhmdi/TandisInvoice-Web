using System.IO.Compression;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Backup;
using static TandisInvoice.Infrastructure.Excel.ExcelSyncRepository;

namespace TandisInvoice.Infrastructure.Excel;

public sealed class ExcelSynchronization(SqliteConnectionFactory connections,ExcelPilotFiles files,string? pinnedWorkbook = null) : IExcelSynchronization
{
    // Used by fault-injection tests at durable boundaries; never configured by production UI.
    internal Action<string>? Checkpoint { get; set; }
    public ExcelConnectionInfo Connection()
    {
        using var connection=connections.OpenConnection(); var configured=ExcelSyncRepository.Connection(connection);
        if(DeploymentPolicy.IsRestricted(connection,connections.Paths)) return new(configured?.Path ?? "","محیط بازیابی / فقط مشاهده — اتصال و نوشتن Excel غیرفعال است.",false);
        if(RecoveryActivation.ReadContext(connection,connections.Paths) is not null)return new(configured?.Path ?? "","Excel بازیابی‌شده آرشیو است؛ همگام‌سازی قدیمی غیرفعال است.",false);
        if(configured is null) return new("","حالت TEST — فایل آزمایشی متصل نیست؛ صدور فقط در برنامه ثبت می‌شود.",false);
        try
        {
            using var workbook=new ExclusiveWorkbook(files.WorkingPath(configured.Path));
            if(workbook.Hash()!=configured.Hash) throw ChangedWorkbook();
            return new(configured.Path,"حالت TEST — فایل آزمایشی متصل است؛ همگام‌سازی فقط در TestOutput انجام می‌شود.",true);
        }
        catch(DataValidationException error) {return new(configured.Path,error.Message,false);}
        catch(Exception error) when(IsFileError(error)) {return new(configured.Path,"حالت TEST — فایل باز، در دسترس نیست یا بازیابی ناتمام دارد؛ فایل را ببندید و «تلاش مجدد» را بزنید.",false);}
    }
    public void Connect(string workbookPath)
    {
        RecoveryActivation.GuardLegacyExcel(connections);
        if(pinnedWorkbook is not null && !string.Equals(files.WorkingPath(workbookPath),files.WorkingPath(pinnedWorkbook),StringComparison.OrdinalIgnoreCase))
            throw new DataValidationException("نسخهٔ DEMO فقط به فایل Excel اختصاصی خود متصل می‌شود؛ فایل‌های آزمایشی قبلی را انتخاب نکنید.");
        DeploymentPolicy.EnsureWritable(connections);
        try
        {
            var path=files.WorkingPath(workbookPath); files.PrepareDirectories();
            using var connection=connections.OpenConnection(); using var transaction=connection.BeginTransaction(deferred:false);
            var existing=ExcelSyncRepository.Connection(connection,transaction);
            using var pending=Command(connection,transaction,"SELECT count(*) FROM ExcelSyncJobs x JOIN Invoices i ON i.Id=x.InvoiceId WHERE x.Status<>'Completed' AND (i.Status='Issued' OR x.OutputHash IS NOT NULL)");
            if(existing?.Path!=path && Convert.ToInt64(pending.ExecuteScalar())>0)
                throw new DataValidationException("پیش از تغییر فایل کاری، همگام‌سازی فاکتورهای در انتظار یا ناموفق را کامل کنید.");
            using var lease=new ExclusiveWorkbook(path); var hash=lease.Hash();
            if(existing is not null && string.Equals(existing.Path,path,StringComparison.OrdinalIgnoreCase) && existing.Hash!=hash) throw ChangedWorkbook();
            ExcelPilotFiles.ValidateConnection(lease.Stream);
            using var save=Command(connection,transaction,"INSERT INTO ExcelConnection(Id,WorkbookPath,ExpectedSha256) VALUES(1,$path,$hash) ON CONFLICT(Id) DO UPDATE SET WorkbookPath=$path,ExpectedSha256=$hash",("path",path),("hash",hash));
            save.ExecuteNonQuery(); transaction.Commit();
        }
        catch(DataValidationException) {throw;}
        catch(Exception error) when(IsFileError(error)) {throw new DataValidationException("اتصال Excel آزمایشی انجام نشد؛ فایل xlsx سازگار را در TestOutput انتخاب کنید و آن را در Excel ببندید.");}
    }
    public ExcelSyncInfo? Get(long invoiceId)
    {using var connection=connections.OpenConnection(); return Job(connection,invoiceId)?.Info;}
    public ExcelSyncInfo Synchronize(long invoiceId)
    {
        RecoveryActivation.GuardLegacyExcel(connections);
        using var totalTiming=PerformanceTrace.Measure("Excel.Total");
        DeploymentPolicy.EnsureWritable(connections);
        using var outputGate=InvoiceOutputGate.Acquire(connections.Paths);
        using(var revisionCheck=connections.OpenConnection())
            if(InvoiceRevisionEnvironment.HasRevisions(revisionCheck,invoiceId))throw new DataValidationException("این فاکتور اصلاح شده است؛ Excel قبلی مربوط به نسخهٔ پیشین است. خروجی جدید نیازمند روال جداگانه است و بازنویسی خودکار مسدود است.");
        EnsureQueued(invoiceId);
        try
        {
            files.PrepareDirectories();
            // Serializes recovery, journal reads and publication across app instances. A stale
            // lock filename is harmless after a crash: Windows releases its exclusive handle.
            var lockPath=Path.Combine(files.StageDirectory,"pilot.lock"); ExcelPilotFiles.CheckPath(lockPath);
            using var gate=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            using var connection=connections.OpenConnection(); var job=Job(connection,invoiceId)!;
            var configured=ExcelSyncRepository.Connection(connection) ?? throw new DataValidationException("ابتدا فایل Excel آزمایشی را در تنظیمات متصل کنید.");
            var path=files.WorkingPath(job.Path);
            if(!string.Equals(configured.Path,path,StringComparison.OrdinalIgnoreCase)) throw new DataValidationException("فایل مقصد این فاکتور با اتصال فعلی متفاوت است.");
            using(var other=Command(connection,null,"SELECT count(*) FROM ExcelSyncJobs WHERE InvoiceId<>$id AND Status<>'Completed' AND OutputHash IS NOT NULL",("id",invoiceId)))
                if(Convert.ToInt64(other.ExecuteScalar())>0) throw new DataValidationException("ابتدا فاکتور دارای همگام‌سازی ناتمام را با «تلاش مجدد» بازیابی کنید.");
            var invoice=new SqliteInvoiceStore(connections,files).Get(invoiceId);
            if(invoice.RequiresRevisedOutput)throw new DataValidationException("فاکتور اصلاح شده است؛ بازنویسی Excel قبلی مجاز نیست.");
            if(job.OutputHash is not null && job.State!=ExcelSyncState.Completed)
                RecoverPrepared(connection,job,configured,invoice);
            else
            {
                using var working=new ExclusiveWorkbook(path);
                if(working.Hash()!=configured.Hash) throw ChangedWorkbook();
                if(job.State==ExcelSyncState.Completed)
                {
                    ExcelPrototypeExporter.ValidatePackage(working.Stream,invoice); return job.Info;
                }
                ExcelPrototypeExporter.ValidateInvoice(invoice);
                using(var source=new ZipArchive(working.Stream,ZipArchiveMode.Read,leaveOpen:true))
                    if(ExcelInvoiceNumberReader.ReadVerified(source,configured.Hash).Contains(ExcelXml.Number(invoice.InvoiceNumber!)!.Value))
                        throw new DataValidationException("شماره در Excel وجود دارد ولی ثبت همگام‌سازی معتبر برای این فاکتور یافت نشد؛ برای جلوگیری از تکرار، ارسال متوقف شد.");
                var run=Guid.NewGuid().ToString("N");
                var backup=Path.Combine(files.BackupDirectory,$"invoice-{invoiceId}-{run}.xlsx");
                var temporary=Path.Combine(files.StageDirectory,$"stage-{run}.xlsx");
                var retired=Path.Combine(files.StageDirectory,$"previous-{run}.xlsx");
                using(PerformanceTrace.Measure("Excel.VerifiedBackup")) ExcelPilotFiles.VerifiedCopy(working.Stream,backup,configured.Hash);
                Checkpoint?.Invoke("Backup");
                var prepared=false;
                try
                {
                    working.Stream.Position=0;
                    using(PerformanceTrace.Measure("Excel.Build"))
                    using(var source=new ZipArchive(working.Stream,ZipArchiveMode.Read,leaveOpen:true)) ExcelPrototypeExporter.Build(source,temporary,invoice);
                    using var staged=new ExclusiveWorkbook(temporary);
                    using(PerformanceTrace.Measure("Excel.Validate")) ExcelPrototypeExporter.ValidatePackage(staged.Stream,invoice);
                    var outputHash=staged.Hash();
                    Checkpoint?.Invoke("Validated");
                    using(var transaction=connection.BeginTransaction(deferred:false))
                    {
                        VerifyConfiguration(connection,transaction,configured);
                        using(var status=Command(connection,transaction,"SELECT Status FROM Invoices WHERE Id=$id",("id",invoiceId)))
                            if((string?)status.ExecuteScalar()!="Issued") throw new DataValidationException("فاکتور پیش از ارسال باطل شده است؛ فایل Excel تغییر نکرد.");
                        using var save=Command(connection,transaction,"""
                            UPDATE ExcelSyncJobs SET Status='Pending',Error='',BaseHash=$base,OutputHash=$output,
                            TemporaryPath=$temp,BackupPath=$backup,RetiredPath=$retired,UpdatedAt=$time WHERE InvoiceId=$id
                            """,("base",configured.Hash),("output",outputHash),("temp",temporary),("backup",backup),("retired",retired),("time",DateTime.UtcNow.ToString("O")),("id",invoiceId));
                        save.ExecuteNonQuery(); transaction.Commit(); prepared=true;
                    }
                    Checkpoint?.Invoke("Prepared");
                    working.RenameTo(retired); Checkpoint?.Invoke("Retired");
                    staged.RenameTo(path); Checkpoint?.Invoke("Published");
                    Complete(connection,invoiceId,configured,outputHash);
                }
                finally {if(!prepared && File.Exists(temporary)) File.Delete(temporary);}
            }
            return Job(connection,invoiceId)!.Info;
        }
        catch(Exception error) when(error is DataValidationException || IsFileError(error))
        {
            var message=error is DataValidationException ? error.Message : "فاکتور در برنامه محفوظ است؛ همگام‌سازی Excel انجام نشد. فایل را ببندید، دسترسی و نسخهٔ کاری را بررسی کنید و «تلاش مجدد» را بزنید.";
            using var connection=connections.OpenConnection();
            // A historical Completed record is not evidence that a changed/current destination
            // validated successfully on this call. Report the error instead of false success.
            if(Job(connection,invoiceId)?.State==ExcelSyncState.Completed) throw new DataValidationException(message);
            using var fail=Command(connection,null,"UPDATE ExcelSyncJobs SET Status='Failed',Error=$error,UpdatedAt=$time WHERE InvoiceId=$id AND Status<>'Completed'",("error",message),("time",DateTime.UtcNow.ToString("O")),("id",invoiceId));
            fail.ExecuteNonQuery(); return Job(connection,invoiceId)!.Info;
        }
    }
    private void RecoverPrepared(SqliteConnection connection,ExcelSyncJob job,ExcelConnectionRecord configured,InvoiceDocument invoice)
    {
        if(configured.Hash!=job.BaseHash) throw ChangedWorkbook();
        files.CheckArtifact(job.TemporaryPath!,files.StageDirectory); files.CheckArtifact(job.RetiredPath!,files.StageDirectory); files.CheckArtifact(job.BackupPath!,files.BackupDirectory);
        if(File.Exists(job.Path))
        {
            using var working=new ExclusiveWorkbook(job.Path); var hash=working.Hash();
            if(hash==job.OutputHash)
            {
                ExcelPrototypeExporter.ValidatePackage(working.Stream,invoice); Complete(connection,invoice.Id,configured,hash); return;
            }
            if(hash!=job.BaseHash) throw ChangedWorkbook();
            using var staged=OpenPrepared(job,invoice);
            working.RenameTo(job.RetiredPath!); Checkpoint?.Invoke("Retired");
            staged.RenameTo(job.Path); Checkpoint?.Invoke("Published");
            Complete(connection,invoice.Id,configured,job.OutputHash!);
        }
        else
        {
            using var previous=new ExclusiveWorkbook(job.RetiredPath!);
            if(previous.Hash()!=job.BaseHash) throw ChangedWorkbook();
            using var staged=OpenPrepared(job,invoice);
            staged.RenameTo(job.Path); Checkpoint?.Invoke("Published");
            Complete(connection,invoice.Id,configured,job.OutputHash!);
        }
    }
    private static ExclusiveWorkbook OpenPrepared(ExcelSyncJob job,InvoiceDocument invoice)
    {
        using(var backup=new ExclusiveWorkbook(job.BackupPath!)) if(backup.Hash()!=job.BaseHash) throw new InvalidDataException("Recovery backup changed.");
        var staged=new ExclusiveWorkbook(job.TemporaryPath!);
        try
        {
            if(staged.Hash()!=job.OutputHash) throw new InvalidDataException("Prepared workbook changed.");
            ExcelPrototypeExporter.ValidatePackage(staged.Stream,invoice); return staged;
        }
        catch {staged.Dispose(); throw;}
    }
    private void EnsureQueued(long id)
    {
        using var connection=connections.OpenConnection(); using var transaction=connection.BeginTransaction(deferred:false);
        if(InvoiceRevisionEnvironment.HasRevisions(connection,id,transaction))throw new DataValidationException("نسخهٔ اصلاحی نیاز به خروجی جدید دارد؛ ثبت خودکار در Excel قبلی مسدود است.");
        if(Job(connection,id,transaction) is null)
        {
            var configured=ExcelSyncRepository.Connection(connection,transaction) ?? throw new DataValidationException("ابتدا فایل Excel آزمایشی را در تنظیمات متصل کنید.");
            using var status=Command(connection,transaction,"SELECT Status FROM Invoices WHERE Id=$id",("id",id));
            if((string?)status.ExecuteScalar()!="Issued") throw new DataValidationException("فقط فاکتور صادرشده قابل ارسال به Excel است.");
            Queue(connection,transaction,id,configured.Path);
        }
        transaction.Commit();
    }
    private void Complete(SqliteConnection connection,long id,ExcelConnectionRecord configured,string hash)
    {
        using var transaction=connection.BeginTransaction(deferred:false); VerifyConfiguration(connection,transaction,configured);
        using var update=Command(connection,transaction,"UPDATE ExcelConnection SET ExpectedSha256=$hash WHERE Id=1",("hash",hash)); update.ExecuteNonQuery();
        using var complete=Command(connection,transaction,"UPDATE ExcelSyncJobs SET Status='Completed',Error='',UpdatedAt=$time WHERE InvoiceId=$id",("time",DateTime.UtcNow.ToString("O")),("id",id)); complete.ExecuteNonQuery();
        transaction.Commit(); Checkpoint?.Invoke("Completed");
    }
    private static void VerifyConfiguration(SqliteConnection connection,SqliteTransaction transaction,ExcelConnectionRecord configured)
    {
        if(ExcelSyncRepository.Connection(connection,transaction)!=configured) throw ChangedWorkbook();
    }
    public void Recover()
    {
        if(DeploymentPolicy.IsRestricted(connections)) return;
        if(RecoveryActivation.Mode(connections.Paths) is not null)return;
        List<long> pending=[];
        using(var connection=connections.OpenConnection())
        using(var command=Command(connection,null,"SELECT InvoiceId FROM ExcelSyncJobs WHERE Status='Pending' ORDER BY OutputHash IS NULL,InvoiceId"))
        using(var reader=command.ExecuteReader()) while(reader.Read()) pending.Add(reader.GetInt64(0));
        foreach(var id in pending) Synchronize(id);
    }
    internal static bool IsFileError(Exception error)=>error is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException or OverflowException or IndexOutOfRangeException;
}
