using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public sealed class SqliteInvoiceCorrectionStore(SqliteConnectionFactory factory,ExcelPilotFiles? files=null,IBackupRecovery? backups=null,InvoiceCorrectionPolicy? policy=null) : IInvoiceCorrectionStore
{
    private readonly InvoiceCorrectionPolicy _policy=policy ?? InvoiceCorrectionPolicy.Default;
    internal Action<string>? Checkpoint {get;set;}
    internal Action<string,TimeSpan>? Timing {get;set;}
    private IBackupRecovery Backups=>backups ?? new BackupRecoveryService(factory,files);
    private static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private void Check(SqliteConnection db,SqliteTransaction tx,long id)
    {
        DeploymentPolicy.EnsureWritable(db,factory.Paths);
        if(!InvoiceRevisionEnvironment.IsNormalSchema(db,tx))throw new DataValidationException("ساختار اصلاح به‌روز نیست؛ برنامه را دوباره اجرا کنید.");
        using(var mode=db.CreateCommand())
        {mode.Transaction=tx;mode.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";if((string?)mode.ExecuteScalar() is not ("Active" or "Pilot"))throw new DataValidationException("این نصب مجوز ثبت اصلاح ندارد.");}
        using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="SELECT i.Status,i.InvoiceDate,t.State FROM Invoices i LEFT JOIN InvoiceTaxReview t ON t.InvoiceId=i.Id WHERE i.Id=$id";q.Parameters.AddWithValue("$id",id);
        InvoiceStatus status;DateOnly date;string tax;
        using(var reader=q.ExecuteReader())
        {
            if(!reader.Read())throw new DataValidationException("فاکتور یافت نشد.");
            status=Enum.Parse<InvoiceStatus>(reader.GetString(0));
            DateOnly.TryParseExact(reader.GetString(1),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
            tax=reader.IsDBNull(2) ? "" : reader.GetString(2) switch {"Reported"=>"اعلام شده","NotReported"=>"اعلام نشده",_=>""};
        }
        tax=SqliteBusinessWorkflowStore.TaxStatus(db,tx,"Application",id,tax,out var everReported);
        q.CommandText="SELECT count(*) FROM AuditLogs WHERE EntityType='Invoice' AND EntityId=CAST($id AS TEXT) AND Action='InvoiceIssued'";
        var application=Convert.ToInt64(q.ExecuteScalar())>0;
        var complete=false;
        if(application && status==InvoiceStatus.Issued && date!=DateOnly.MinValue)
        {
            try {SqliteInvoiceStore.Validate(SqliteInvoiceStore.Read(db,tx,id) with {Status=InvoiceStatus.Draft},issuing:true);complete=true;}
            catch(DataValidationException) { /* Remain read-only until incomplete data is reviewed. */ }
        }
        q.CommandText="SELECT InvoiceNumber FROM Invoices WHERE Id=$id";
        var validNumber=long.TryParse(PersianInput.NormalizeDigits(q.ExecuteScalar() as string ?? ""),NumberStyles.None,CultureInfo.InvariantCulture,out var number) && number>0;
        var conflict=!validNumber;
        if(validNumber)
        {
            try {InvoiceNumbers.EnsureUnused(db,tx,number,id);} catch(DataValidationException) {conflict=true;}
            q.CommandText="SELECT count(*) FROM sqlite_master WHERE name='HistoricalInvoiceSummaries'";
            if(Convert.ToInt64(q.ExecuteScalar())>0)
            {q.CommandText="SELECT count(*) FROM HistoricalInvoiceSummaries WHERE NumberKey=$key";q.Parameters.AddWithValue("$key",number.ToString(CultureInfo.InvariantCulture));conflict|=Convert.ToInt64(q.ExecuteScalar())>0;}
        }
        // Historical Excel records have no verified adapter to the revision mechanism yet.
        var access=_policy.Access(new(status,application,false,complete,conflict,date,tax,everReported,DateOnly.FromDateTime(DateTime.Today)));
        if(!access.Allowed)throw new DataValidationException(access.Message);
    }
    public CorrectionAccess Access(long id)
    {
        try {using var db=factory.OpenConnection();using var tx=db.BeginTransaction(deferred:true);Check(db,tx,id);return new(true,"اصلاح داخلی با حفظ شماره و نسخه‌های قبلی مجاز است؛ وضعیت مودیان تغییر نمی‌کند.");}
        catch(DataValidationException e) {return new(false,e.Message);}
    }
    public IReadOnlyList<InvoiceCorrectionRecord> History(long id)
    {
        using var db=factory.OpenConnection();if(!InvoiceRevisionEnvironment.HasSchema(db))return [];
        using var q=db.CreateCommand();q.CommandText="SELECT Number,At,Actor,Reason,BackupPath,BeforeJson,AfterJson,BeforeHash,AfterHash FROM InvoiceCorrections WHERE InvoiceId=$id ORDER BY Number DESC";q.Parameters.AddWithValue("$id",id);
        using var r=q.ExecuteReader();List<InvoiceCorrectionRecord> result=[];
        while(r.Read())
        {
            if(Hash(r.GetString(5))!=r.GetString(7) || Hash(r.GetString(6))!=r.GetString(8))throw new DataValidationException("تمامیت نسخهٔ اصلاحی معتبر نیست؛ هیچ نسخه‌ای جایگزین نشد.");
            var before=JsonSerializer.Deserialize<InvoiceDocument>(r.GetString(5))!;var after=JsonSerializer.Deserialize<InvoiceDocument>(r.GetString(6))!;
            if(before.Id!=id || after.Id!=id || before.InvoiceNumber!=after.InvoiceNumber)throw new DataValidationException("هویت نسخهٔ اصلاحی معتبر نیست.");
            result.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),before,after));
        }
        return result;
    }
    public InvoiceDocument Correct(InvoiceDocument proposal,string reason,bool confirmed)
    {
        using var timing=new OperationTiming("InvoiceCorrection.Save",Timing);
        if(!confirmed || string.IsNullOrWhiteSpace(reason))throw new DataValidationException("تأیید صریح و علت اصلاح الزامی است.");
        var access=Access(proposal.Id);if(!access.Allowed)throw new DataValidationException(access.Message);
        _=History(proposal.Id); // Detect damaged historical evidence before backup/write.
        using var outputGate=InvoiceOutputGate.Acquire(factory.Paths);
        timing.Mark("EligibilityHistoryGate");
        var recovery=Backups;
        var backup=recovery is BackupRecoveryService native ? native.CreateCorrectionDatabaseCheckpoint() : recovery.Create();
        timing.Mark("BackupCreate");
        var verified=recovery.Verify(backup.Directory);
        timing.Mark("BackupVerify");
        using var db=factory.OpenConnection();using var tx=db.BeginTransaction(deferred:false);Check(db,tx,proposal.Id);
        timing.Mark("WriterAndRecheck");
        var before=SqliteInvoiceStore.Read(db,tx,proposal.Id);
        var wanted=_policy.Prepare(before,proposal);
        var totals=SqliteInvoiceStore.Validate(wanted with {Status=InvoiceStatus.Draft},issuing:true);
        db.CreateFunction("tandis_revision_gate",()=>1);
        _=SqliteInvoiceStore.PersistDraft(db,tx,wanted,totals,correcting:true);
        var after=SqliteInvoiceStore.Read(db,tx,proposal.Id) with {RequiresRevisedOutput=true};
        timing.Mark("ValidatePersist");
        var beforeJson=JsonSerializer.Serialize(before);var afterJson=JsonSerializer.Serialize(after);var at=DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture);
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            INSERT INTO InvoiceCorrections VALUES($id,(SELECT coalesce(max(Number),0)+1 FROM InvoiceCorrections WHERE InvoiceId=$id),$at,$actor,$reason,$before,$after,$bh,$ah,$backup,$backupHash);
            """;
        q.Parameters.AddWithValue("$id",proposal.Id);q.Parameters.AddWithValue("$at",at);q.Parameters.AddWithValue("$actor",Environment.UserName);q.Parameters.AddWithValue("$reason",reason.Trim());q.Parameters.AddWithValue("$before",beforeJson);q.Parameters.AddWithValue("$after",afterJson);q.Parameters.AddWithValue("$bh",Hash(beforeJson));q.Parameters.AddWithValue("$ah",Hash(afterJson));q.Parameters.AddWithValue("$backup",verified.Directory);
        using(var seal=File.OpenRead(Path.Combine(verified.Directory,"manifest.json")))q.Parameters.AddWithValue("$backupHash",Convert.ToHexString(SHA256.HashData(seal)));
        q.ExecuteNonQuery();Checkpoint?.Invoke("SnapshotSaved");
        q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES('Invoice',CAST($id AS TEXT),'InvoiceCorrected',$actor,$details)";
        q.Parameters.AddWithValue("$details",JsonSerializer.Serialize(new {At=at,Reason=reason.Trim(),Before=before,After=after,Backup=verified.Directory}));q.ExecuteNonQuery();
        timing.Mark("SnapshotAudit");tx.Commit();timing.Mark("Commit");return after;
    }
}
