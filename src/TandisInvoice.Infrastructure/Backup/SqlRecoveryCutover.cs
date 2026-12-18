using System.Data.Common;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using TandisInvoice.Core.Invoicing;
namespace TandisInvoice.Infrastructure.Backup;

public sealed record RecoverySwitchResult(string JournalDirectory,bool Reconciled,long? NextNumber,bool RolledBack);
internal sealed record RecoveryLedgerRow(long Number,RecoveryReservationKind Kind,string? Status,DateOnly? Date,string? CancelledAt,string? CancellationReason,string? CancelledBy,long? ParentNumber);
internal sealed record RecoveryLedger(bool Complete,long? Next,RecoveryLedgerRow[] Rows);
internal sealed record RecoverySwitchJournal(string Source,string Candidate,string Rollback,int SourceId,int CandidateId,string OriginalDigest,string CandidateDigest,string MaintenanceId,string OriginalAccess);
public sealed class RecoveryRolledBackException(Exception? primary=null):Exception("Recovery failed and the protected original was restored.",primary);

public sealed partial class SqlSandboxBackup
{
    public RecoverySwitchResult ExecuteConfirmedRecovery(ManualBackupChannel channel,RecoveryCandidateEvidence candidate,string root,string service,bool separatelyApproved,Guid maintenanceId,FileStream exclusion,Action<string> progress)
    {
        Require(separatelyApproved&&maintenanceId!=Guid.Empty&&exclusion.CanRead&&exclusion.CanWrite,"Separate live approval and held maintenance exclusion required.");
        channel.AssertRecoveryExclusion(maintenanceId,exclusion);
        return SwitchRecovery(Source,candidate,root,service,true,maintenanceId,progress,null);
    }
    internal RecoverySwitchResult RehearseRecovery(string isolatedSource,RecoveryCandidateEvidence candidate,string root,string service,Action<string> progress,Action<string>? fault=null)
    {
        Require(IsIsolatedName(isolatedSource),"Tests may not replace the active database.");
        return SwitchRecovery(isolatedSource,candidate,root,service,false,Guid.NewGuid(),progress,fault);
    }
    private static bool IsIsolatedName(string name)=>Regex.IsMatch(name,"^TandisWeb_RestoreCheck_[0-9a-f]{32}$");
    private DbConnection OpenRecoveryMaster()
    {
        var c=factory();var b=new DbConnectionStringBuilder{ConnectionString=SandboxDraftSqlStore.ConnectionString};b["Initial Catalog"]="master";b["Pooling"]=false;c.ConnectionString=b.ConnectionString;
        try{c.Open();Run(c,"SET LOCK_TIMEOUT 5000;");return c;}catch{c.Dispose();throw;}
    }
    private static string QuoteRecovery(string name)
    {Require(name==Source||IsIsolatedName(name),"Invalid recovery database identifier.");return "["+name+"]";}
    private static int DatabaseId(DbConnection master,string name)=>Convert.ToInt32(Scalar(master,"SELECT COALESCE(DB_ID(@name),0);",null,("@name",name)));
    private RecoverySwitchResult SwitchRecovery(string sourceName,RecoveryCandidateEvidence candidate,string root,string service,bool live,Guid maintenanceId,Action<string> progress,Action<string>? fault)
    {
        Require((live&&sourceName==Source||!live&&IsIsolatedName(sourceName))&&IsIsolatedName(candidate.Database)&&sourceName!=candidate.Database&&candidate.CheckDbPassed&&candidate.ReadOnly,"Verified non-issuing candidate required.");
        var plan=new SqlBackupPlan("Import",root,service);plan.Validate();
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var actor=WindowsIdentity.GetCurrent();Require(actor.IsAuthenticated&&!actor.Name.Equals(InstallationRunner.Name,StringComparison.OrdinalIgnoreCase),"Independent operator required.");
        var sid=actor.User!.Value;var sqlSid=((SecurityIdentifier)new NTAccount(service).Translate(typeof(SecurityIdentifier))).Value;
        for(var d=new DirectoryInfo(Path.GetFullPath(root));d is not null;d=d.Parent)CheckProtectedAcl(d.FullName,sid,sqlSid,true,d.FullName!=Path.GetFullPath(root));
        var operation=maintenanceId;var folder=Path.Combine(Path.GetFullPath(root),operation.ToString("N"));Require(!Directory.Exists(folder)&&!File.Exists(folder),"Recovery journal already exists; never repeat uncertain work.");Directory.CreateDirectory(folder);CheckProtectedAcl(folder,sid,sqlSid,true);
        using var master=OpenRecoveryMaster();
        Require(string.Equals((string)Scalar(master,"SELECT CONCAT(CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')),':',CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),':',CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),':',ORIGINAL_LOGIN());"),Environment.MachineName+":TANDIS_TEST:Shared memory:"+actor.Name,StringComparison.OrdinalIgnoreCase),"Exact local operator SQL identity required.");
        var sourceId=DatabaseId(master,sourceName);var candidateId=DatabaseId(master,candidate.Database);var rollback="TandisWeb_RestoreCheck_"+operation.ToString("N");
        Require(sourceId>0&&candidateId>0&&DatabaseId(master,rollback)==0,"Recovery target conflict.");
        RecoverySwitchJournal? journal=null;var sourceFrozen=false;
        void Stage(string stage){WriteNew(Path.Combine(folder,stage+".json"),new{stage,at=DateTimeOffset.UtcNow});progress(stage);fault?.Invoke(stage);}
        try
        {
            using(var source=Open(sourceName))using(var check=Open(candidate.Database))
            {
                Require((string)Scalar(source,"SELECT CONCAT(state_desc,':',is_read_only,':',user_access_desc,':',is_trustworthy_on,':',is_db_chaining_on) FROM sys.databases WHERE database_id=DB_ID();")=="ONLINE:0:"+(live?"MULTI_USER":"RESTRICTED_USER")+":0:0","Original database state is not safe.");
                Require((string)Scalar(check,"SELECT CONCAT(state_desc,':',is_read_only,':',user_access_desc,':',is_broker_enabled) FROM sys.databases WHERE database_id=DB_ID();")=="ONLINE:1:RESTRICTED_USER:0","Candidate no longer isolated.");
                Require(HasHistoricalRecoveryPolicy(source)&&HasHistoricalRecoveryPolicy(check),"Recovery policy migration 027 required; no cutover performed.");
                Require(RecoverySchema(source)==candidate.SchemaSha256&&RecoverySchema(check)==candidate.SchemaSha256&&Digest(check)==candidate.StateSha256,"Candidate/schema changed after verification.");
                Require((Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();")== (Guid)Scalar(check,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();"),"Database family differs.");
            }
            using(var capacitySource=Open(sourceName))using(var capacityCandidate=Open(candidate.Database))
            {
                var currentFiles=RecoveryFiles(capacitySource);
                var reserve=checked(RecoveryAllocation(currentFiles)*3);
                var budget=RecoveryWorkspace(capacitySource,currentFiles);
                budget.AddRange(RecoveryWorkspace(capacityCandidate,RecoveryFiles(capacityCandidate)));
                budget.Add((root,reserve));RestoreCapacity.RequireSpace(budget);
            }
            WriteNew(Path.Combine(folder,"SwitchIntent.json"),new RecoverySwitchJournal(sourceName,candidate.Database,rollback,sourceId,candidateId,"",candidate.StateSha256,maintenanceId.ToString("D"),live?"MULTI_USER":"RESTRICTED_USER"));
            // NO_WAIT never kills or rolls back someone else's transaction.
            Run(master,"ALTER DATABASE "+QuoteRecovery(sourceName)+" SET READ_ONLY WITH NO_WAIT;");sourceFrozen=true;Stage("Frozen");
            RecoveryLedger before;RecoveryLedger restored;string originalDigest;
            using(var source=Open(sourceName))using(var check=Open(candidate.Database))
            {before=CaptureRecoveryLedger(source);restored=CaptureRecoveryLedger(check);originalDigest=Digest(source);}
            WriteNew(Path.Combine(folder,"ProtectedNumberLedger.json"),before);
            Stage("PreBackup");
            if(live)
            {
                var backup=ExecuteBackupOnly(root,service,true,(stage,_)=>Require(stage=="Backup","Only pre-recovery backup approved."));
                WriteNew(Path.Combine(folder,"PreRecoveryBackup.json"),backup);
            }
            else
            {
                var path=Path.Combine(folder,"PreRecovery.bak");using var source=Open(sourceName);
                Run(source,"BACKUP DATABASE "+QuoteRecovery(sourceName)+" TO DISK=@file WITH COPY_ONLY,CHECKSUM,STOP_ON_ERROR,NOINIT;",null,("@file",path));
                VerifyIsolatedPreBackup(source,path,sourceName);CheckProtectedAcl(path,sid,sqlSid,false);
                WriteNew(Path.Combine(folder,"PreRecoveryBackup.json"),new{path,sha256=Hash(path),verified=true});
            }
            Stage("Reconcile");
            var numberPlan=RecoveryNumberPolicy.Reconcile(before.Rows.Select(v=>new RecoveryReservation(v.Number,v.Kind)),restored.Rows.Select(v=>new RecoveryReservation(v.Number,v.Kind)),before.Complete,before.Next,restored.Next);
            Run(master,"ALTER DATABASE "+QuoteRecovery(candidate.Database)+" SET READ_WRITE WITH NO_WAIT;");
            using(var check=Open(candidate.Database))
            {
                using(var tx=check.BeginTransaction(System.Data.IsolationLevel.Serializable))
                {
                    var epoch=operation;
                    Run(check,"UPDATE dbo.RecoveryState SET Reconciled=0,Epoch=@epoch,LedgerSha256=NULL WHERE Id=1;",tx,("@epoch",epoch));
                    foreach(var reservation in numberPlan.Reservations)
                    {
                        var metadata=before.Rows.FirstOrDefault(v=>v.Number==reservation.Number)??restored.Rows.Single(v=>v.Number==reservation.Number);
                        var present=restored.Rows.Any(v=>v.Number==reservation.Number&&v.Kind is RecoveryReservationKind.Issued or RecoveryReservationKind.Reconstructed);
                        var kind=present?"Present":reservation.Kind==RecoveryReservationKind.Historical?"Historical":"Missing";
                        Run(check,"IF NOT EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers WHERE Number=@n) INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@n,NULL); IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryReservations WHERE Number=@n) INSERT dbo.RecoveryReservations(Number,Kind,Epoch) VALUES(@n,@kind,@epoch); UPDATE dbo.RecoveryReservations SET Kind=@kind,Epoch=@epoch,OriginalStatus=@status,OriginalDate=@date,CancelledAt=@cancelAt,CancellationReason=@reason,CancelledBy=@by,OriginalParentNumber=@parent WHERE Number=@n;",tx,("@n",reservation.Number),("@kind",kind),("@epoch",epoch),("@status",(object?)metadata.Status??DBNull.Value),("@date",metadata.Date is {} date?date.ToDateTime(TimeOnly.MinValue):DBNull.Value),("@cancelAt",(object?)metadata.CancelledAt??DBNull.Value),("@reason",(object?)metadata.CancellationReason??DBNull.Value),("@by",(object?)metadata.CancelledBy??DBNull.Value),("@parent",(object?)metadata.ParentNumber??DBNull.Value));
                    }
                    var ledgerHash=Hash(Path.Combine(folder,"ProtectedNumberLedger.json"));
                    Run(check,"UPDATE dbo.CompanySettings SET NextInvoiceNumber=@next WHERE Id=1; UPDATE dbo.RecoveryState SET Reconciled=@complete,LedgerSha256=@hash WHERE Id=1;",tx,("@next",(object?)numberPlan.NextNumber??DBNull.Value),("@complete",numberPlan.Reconciled),("@hash",ledgerHash));tx.Commit();
                }
                CheckRecoveryCandidate(check);
                var prepared=Digest(check);journal=new(sourceName,candidate.Database,rollback,sourceId,candidateId,originalDigest,prepared,maintenanceId.ToString("D"),live?"MULTI_USER":"RESTRICTED_USER");
                WriteNew(Path.Combine(folder,"SwitchJournal.json"),journal);
            }
            Stage("ReadyToSwitch");
            Require(DatabaseId(master,sourceName)==sourceId&&DatabaseId(master,candidate.Database)==candidateId&&DatabaseId(master,rollback)==0,"Database mapping changed.");
            RenameRecoveryDatabase(master,sourceName,rollback,sourceId,true);Stage("OriginalRetained");
            RenameRecoveryDatabase(master,candidate.Database,sourceName,candidateId,false);Stage("CandidateActivated");
            using(var active=Open(sourceName)){CheckRecoveryCandidate(active);Require(Digest(active)==journal.CandidateDigest,"Post-recovery state differs.");Require(RecoverySchema(active)==candidate.SchemaSha256,"Post-recovery security/schema differs.");}
            Stage("PostVerified");
            if(live)Run(master,"ALTER DATABASE "+QuoteRecovery(sourceName)+" SET MULTI_USER WITH NO_WAIT;");
            WriteNew(Path.Combine(folder,"Completed.json"),new{operation,numberPlan.Reconciled,at=DateTimeOffset.UtcNow});
            return new(folder,numberPlan.Reconciled,numberPlan.NextNumber,false);
        }
        catch(Exception primary)
        {
            Exception? rollbackError=null;var restored=false;var errors=new List<Exception>{primary};
            void Record(string file,bool verified)
            {
                var path=Path.Combine(folder,file);
                WriteNew(path,new{primary=RecoveryError(primary),rollback=rollbackError is null?null:RecoveryError(rollbackError),verifiedRollback=verified,at=DateTimeOffset.UtcNow});
                CheckProtectedAcl(path,sid,sqlSid,false);
            }
            try{Record("PrimaryFailure.json",false);}catch(Exception evidenceError){errors.Add(evidenceError);}
            try
            {
                fault?.Invoke("BeforeRollback"); // Internal isolated failure injection; always null for live calls.
                if(journal is not null)
                {
                    RollbackRecoveryMapping(master,journal);
                    Run(master,"ALTER DATABASE "+QuoteRecovery(sourceName)+" SET READ_ONLY WITH NO_WAIT;");
                    // Close the verification connection BEFORE master changes its database mode.
                    using(var original=Open(sourceName))Require(Digest(original)==journal.OriginalDigest,"Rollback verification failed; maintenance must remain held.");
                    Run(master,"ALTER DATABASE "+QuoteRecovery(sourceName)+" SET READ_WRITE WITH NO_WAIT; ALTER DATABASE "+QuoteRecovery(sourceName)+" SET "+journal.OriginalAccess+" WITH NO_WAIT;");
                    WriteNew(Path.Combine(folder,"RolledBack.json"),new{at=DateTimeOffset.UtcNow,verified=true});restored=true;
                }
                else if(sourceFrozen&&DatabaseId(master,sourceName)==sourceId)
                {
                    Run(master,"ALTER DATABASE "+QuoteRecovery(sourceName)+" SET READ_WRITE WITH NO_WAIT;");
                    WriteNew(Path.Combine(folder,"OriginalUnchanged.json"),new{sourceId,at=DateTimeOffset.UtcNow});restored=true;
                }
            }
            catch(Exception rollbackFailure){rollbackError=rollbackFailure;errors.Add(rollbackFailure);}
            try{Record("RecoveryFailure.json",restored);}catch(Exception evidenceError){errors.Add(evidenceError);}
            if(errors.Count>1)
            {
                var failure=new AggregateException("Recovery or rollback verification failed; retain maintenance and protected evidence.",errors);
                failure.Data["RecoveryJournalDirectory"]=folder;throw failure;
            }
            if(restored)
            {
                var failure=new RecoveryRolledBackException(primary);failure.Data["RecoveryJournalDirectory"]=folder;throw failure;
            }
            throw;
        }
    }
    private static object RecoveryError(Exception error)=>new{type=error.GetType().FullName,sql=error is DbException?error.GetType().GetProperty("Number")?.GetValue(error):null,detail=error.ToString()};
    internal static void RenameRecoveryDatabase(DbConnection master,string source,string target,int expectedId,bool retainedReadOnly)
    {
        Require(DatabaseId(master,source)==expectedId&&expectedId>0&&DatabaseId(master,target)==0,"Recovery rename identity/destination changed.");
        // SQL 902: a rename must be able to checkpoint. Keep API exclusion and
        // RESTRICTED_USER throughout the brief writable rename window. No DML,
        // forced disconnects or transaction rollback; restore retained readonly protection.
        Run(master,"ALTER DATABASE "+QuoteRecovery(source)+" SET RESTRICTED_USER WITH NO_WAIT; ALTER DATABASE "+QuoteRecovery(source)+" SET READ_WRITE WITH NO_WAIT;");
        Run(master,"ALTER DATABASE "+QuoteRecovery(source)+" MODIFY NAME="+QuoteRecovery(target)+";");
        Require(DatabaseId(master,target)==expectedId&&DatabaseId(master,source)==0,"Recovery rename postcheck failed.");
        if(retainedReadOnly)Run(master,"ALTER DATABASE "+QuoteRecovery(target)+" SET READ_ONLY WITH NO_WAIT;");
    }
    internal static void RollbackRecoveryMapping(DbConnection master,RecoverySwitchJournal journal)
    {
        var source=DatabaseId(master,journal.Source);var candidate=DatabaseId(master,journal.Candidate);var rollback=DatabaseId(master,journal.Rollback);
        if(source==journal.CandidateId&&rollback==journal.SourceId&&candidate==0)
        {
            RenameRecoveryDatabase(master,journal.Source,journal.Candidate,journal.CandidateId,true);source=0;
        }
        if(source==0&&rollback==journal.SourceId&&DatabaseId(master,journal.Candidate)==journal.CandidateId)
        {RenameRecoveryDatabase(master,journal.Rollback,journal.Source,journal.SourceId,true);return;}
        Require(source==journal.SourceId&&candidate==journal.CandidateId&&rollback==0,"Ambiguous recovery mapping; no automatic action.");
    }
    internal static RecoveryReservationKind ClassifyRecoveryNumber(bool hasInvoice,string? status,string? reservationKind,bool hasClaim,bool hasHistoricalRow)
    {
        if(hasInvoice&&(status is "Issued" or "Cancelled")&&!hasHistoricalRow)
            return hasClaim?RecoveryReservationKind.Reconstructed:RecoveryReservationKind.Issued;
        if(!hasInvoice&&!hasClaim&&!hasHistoricalRow&&reservationKind=="Missing"&&(status is "Issued" or "Cancelled"))
            return RecoveryReservationKind.Missing;
        if(!hasInvoice&&!hasClaim&&hasHistoricalRow&&(reservationKind is null or "Historical"))
            return RecoveryReservationKind.Historical;
        throw new TandisInvoice.Core.DataValidationException("مالکیت شماره قابل اثبات نیست؛ بازیابی و آزادسازی شماره متوقف شد.");
    }
    private static RecoveryLedger CaptureRecoveryLedger(DbConnection connection)
    {
        var complete=Convert.ToInt32(Scalar(connection,"SELECT CONVERT(int,Reconciled) FROM dbo.RecoveryState WHERE Id=1;"))==1;
        var nextValue=Scalar(connection,"SELECT COALESCE(NextInvoiceNumber,0) FROM dbo.CompanySettings WHERE Id=1;");var next=Convert.ToInt64(nextValue);var rows=new List<RecoveryLedgerRow>();
        Require(Convert.ToInt32(Scalar(connection,"SELECT COUNT(*) FROM dbo.Invoices i WHERE i.InvoiceNumber IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=i.Id AND n.Number=TRY_CONVERT(bigint,TRANSLATE(i.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789')));"))==0,"Consumed number ownership is incomplete.");
        using var q=Command(connection,"SELECT n.Number,COALESCE(i.Status,r.OriginalStatus),COALESCE(i.Date,r.OriginalDate),COALESCE(i.CancelledAt,r.CancelledAt),COALESCE(i.CancellationReason,r.CancellationReason),COALESCE(i.CancelledBy,r.CancelledBy),r.Kind,CASE WHEN c.Number IS NULL THEN 0 ELSE 1 END,COALESCE(TRY_CONVERT(bigint,TRANSLATE(parent.InvoiceNumber,N'۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩',N'01234567890123456789')),r.OriginalParentNumber),CASE WHEN i.Id IS NULL THEN 0 ELSE 1 END,CASE WHEN h.Id IS NULL THEN 0 ELSE 1 END FROM dbo.SandboxInvoiceNumbers n LEFT JOIN dbo.RecoveryIssuedNumbers owner ON owner.Number=n.Number LEFT JOIN dbo.Invoices i ON i.Id=owner.InvoiceId LEFT JOIN dbo.RecoveryReservations r ON r.Number=n.Number LEFT JOIN dbo.RecoveryClaims c ON c.Number=n.Number LEFT JOIN dbo.HistoricalInvoiceSummaries h ON h.Number=n.Number LEFT JOIN dbo.Invoices parent ON parent.Id=i.ReplacesInvoiceId ORDER BY n.Number;");
        using var reader=q.ExecuteReader();while(reader.Read())
        {
            string? Text(int index)=>reader.IsDBNull(index)?null:reader.GetString(index);
            var status=Text(1);var kind=ClassifyRecoveryNumber(reader.GetInt32(9)==1,status,Text(6),reader.GetInt32(7)==1,reader.GetInt32(10)==1);
            rows.Add(new(reader.GetInt64(0),kind,status,reader.IsDBNull(2)?null:DateOnly.FromDateTime(reader.GetDateTime(2)),Text(3),Text(4),Text(5),reader.IsDBNull(8)?null:reader.GetInt64(8)));
        }
        Require(rows.Select(v=>v.Number).Distinct().Count()==rows.Count,"Duplicate consumed numbers.");return new(complete,next==0?null:next,rows.ToArray());
    }
    private static void VerifyIsolatedPreBackup(DbConnection source,string file,string name)
    {
        var family=(Guid)Scalar(source,"SELECT family_guid FROM sys.database_recovery_status WHERE database_id=DB_ID();");
        using(var q=Command(source,"RESTORE HEADERONLY FROM DISK=@file;",null,("@file",file)))using(var r=q.ExecuteReader())
            Require(r.Read()&&(string)r["DatabaseName"]==name&&(Guid)r["FamilyGUID"]==family&&Convert.ToBoolean(r["HasBackupChecksums"])&&Convert.ToBoolean(r["IsCopyOnly"])&&!Convert.ToBoolean(r["IsDamaged"])&&!r.Read(),"Pre-recovery backup identity failed.");
        Run(source,"RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR;",null,("@file",file));
    }
}
