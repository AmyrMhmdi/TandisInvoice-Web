using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

internal static partial class RecoveryRehearsal
{
    // Resume the validated fixture at the failed print boundary. No rerun of the
    // migration, role, atomicity, issuance, correction, cancellation or report checks.
    private static int RunRemaining(string source,string actor)
    {
        var errors=new List<object>();
        var prior=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","RecoveryRehearsal.json"));
        var archive=prior+".before-remaining";if(!File.Exists(archive))File.Copy(prior,archive);
        bool Group(string label,Action action)
        {
            Stage(label);
            try{action();return true;}
            catch(Exception e)
            {
                errors.Add(new{stage,type=e.GetType().FullName,sql=e is SqlException q?q.Number:(int?)null,frames=e.StackTrace});
                Console.Error.WriteLine("BLOCKED "+stage+" type="+e.GetType().Name+" sql="+(e is SqlException sqlError?sqlError.Number.ToString():"n/a"));return false;
            }
        }
        RecoverySwitchJournal? recoveredCheckpoint=null;
        using(var previous=JsonDocument.Parse(File.ReadAllText(prior)))
        {
            var failure=previous.RootElement.GetProperty("error");
            if(failure.ValueKind==JsonValueKind.Array&&failure.GetArrayLength()==1&&failure[0].GetProperty("sql").ValueKind==JsonValueKind.Number&&failure[0].GetProperty("sql").GetInt32()==5070)
            {
                Group("verify retained journal identities and recover isolated fixture",()=>
                {
                    var operation=Guid.Parse("c3394448-cf7c-4299-ba54-f49fb4a1406a");
                    var path=Path.Combine(root,operation.ToString("N"),"SwitchJournal.json");
                    var journal=JsonSerializer.Deserialize<RecoverySwitchJournal>(File.ReadAllText(path),DraftStorageJson.Options)??throw new InvalidOperationException("Retained journal missing.");
                    if(journal.Source!=source||journal.SourceId!=13||journal.CandidateId!=18||journal.Candidate!="TandisWeb_RestoreCheck_3065eaa034b54f67a79bf1dc8ee6ddc0"||journal.MaintenanceId!=operation.ToString("D"))throw new InvalidOperationException("Retained checkpoint scope changed.");
                    using(var master=Open("master"))
                    {
                        if(Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",source)))!=journal.SourceId||Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",journal.Candidate)))!=journal.CandidateId||Convert.ToInt32(Scalar(master,"SELECT COALESCE(DB_ID(@name),0);",("@name",journal.Rollback)))!=0)throw new InvalidOperationException("Retained database identities differ.");
                    }
                    using(var original=Open(source))if(SqlSandboxBackup.RecoveryDigest(original)!=journal.OriginalDigest)throw new InvalidOperationException("Protected original digest differs.");
                    using(var candidate=Open(journal.Candidate))if(SqlSandboxBackup.RecoveryDigest(candidate)!=journal.CandidateDigest)throw new InvalidOperationException("Protected candidate digest differs.");
                    // The production interruption path verifies ACLs, exact mapping,
                    // operator identity and original digest again before mode changes.
                    new SqlSandboxBackup(()=>new SqlConnection()).RollbackInterruptedRehearsal(root,service,operation);
                    using(var master=Open("master"))Execute(master,"ALTER DATABASE "+Quote(journal.Candidate)+" SET READ_ONLY WITH NO_WAIT;");
                    using(var original=Open(source))Check(SqlSandboxBackup.RecoveryDigest(original)==journal.OriginalDigest&&Convert.ToInt32(Scalar(original,"SELECT DB_ID();"))==journal.SourceId&&(string)Scalar(original,"SELECT CONCAT(is_read_only,':',user_access_desc) FROM sys.databases WHERE database_id=DB_ID();")=="0:RESTRICTED_USER","retained protected journal restores exact original identity/content/access");
                    recoveredCheckpoint=journal;
                });
                if(errors.Count>0){WriteEvidence(false,errors);return 1;}
            }
        }
        using(var c=Open(source))
            if((string)Scalar(c,"SELECT CONCAT(state_desc,':',is_read_only,':',user_access_desc,':',is_trustworthy_on,':',is_db_chaining_on) FROM sys.databases WHERE database_id=DB_ID();")!="ONLINE:0:RESTRICTED_USER:0:0")throw new InvalidOperationException("Recorded isolated fixture state changed.");
        var factory=new Func<DbConnection>(()=>new RedirectedConnection(source));
        var drafts=new IsolatedDraftStorage(source);var at=DateTimeOffset.UtcNow;
        long printId;using(var c=Open(source))printId=Convert.ToInt64(Scalar(c,"SELECT TOP(1) c.InvoiceId FROM dbo.RecoveryClaims c JOIN dbo.Invoices i ON i.Id=c.InvoiceId WHERE c.Actor=@actor AND c.Evidence=N'Synthetic isolated reconstruction evidence' AND i.ReplacesInvoiceId IS NOT NULL AND i.Status=N'Issued' ORDER BY c.At DESC,c.InvoiceId DESC;",("@actor",actor)));
        if(!checks.Contains("print and all four Excel outputs preserve notes and every database table"))Group("persisted reconstruction print and Excel",()=>VerifyPersistedPrintAndExcel(source,printId));
        long templateId;using(var c=Open(source))templateId=Convert.ToInt64(Scalar(c,"SELECT TOP(1) Id FROM dbo.Invoices WHERE Status=N'Issued' AND ItemCount>0 AND ReplacesInvoiceId IS NULL ORDER BY Id DESC;"));
        var template=drafts.Atomic(tx=>tx.Read(templateId)!.Document);
        InvoiceDocument Draft()=>new SandboxDraftSaveApplication(drafts).SaveDraft(Guid.NewGuid(),template with{Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=null,CancelledAt=null,CancellationReason="",CancelledBy="",ReplacesInvoiceId=null,ReplacesInvoice=null,Replacements=[],ExcelSync=null,RequiresRevisedOutput=false},actor,at);
        var ordinary=new SandboxIssueApplication(new SandboxIssueSqlStore(factory,true));
        if(!checks.Contains("unreconciled ledger blocks SQL issuance without consuming a number"))Group("unreconciled-number database issuance protection",()=>
        {
            var draft=Draft();var preview=ordinary.Preview(draft.Id,draft.Revision,actor);
            using var c=Open(source);Execute(c,"UPDATE dbo.RecoveryState SET Reconciled=0 WHERE Id=1;");
            try
            {
                var before=DataFingerprint(c);
                try{ordinary.Issue(Guid.NewGuid(),new(draft.Id,draft.Revision,preview.InvoiceNumber!),actor,at);throw new InvalidOperationException("Unreconciled ledger issued.");}catch(SqlException e)when(e.Number==52904){}
                Check(DataFingerprint(c)==before,"unreconciled ledger blocks SQL issuance without consuming a number");
            }
            finally{Execute(c,"UPDATE dbo.RecoveryState SET Reconciled=1 WHERE Id=1;");}
        });
        Group("isolated recovery, protected backup, repeat reconstruction and rollback",()=>
        {
            var op=new SqlSandboxBackup(()=>new SqlConnection());
            long Reserve()
            {
                using var c=Open(source);var n=Convert.ToInt64(Scalar(c,"SELECT COALESCE(MAX(Number),0)+10 FROM dbo.SandboxInvoiceNumbers;"));
                Execute(c,"INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@n,NULL); INSERT dbo.RecoveryReservations(Number,Kind,Epoch,OriginalStatus,OriginalDate) SELECT @n,'Missing',Epoch,N'Issued',@date FROM dbo.RecoveryState WHERE Id=1; UPDATE dbo.CompanySettings SET NextInvoiceNumber=CASE WHEN NextInvoiceNumber>@next THEN NextInvoiceNumber ELSE @next END WHERE Id=1;",("@n",n),("@date",template.Date.ToDateTime(TimeOnly.MinValue)),("@next",n+100));return n;
            }
            InvoiceDocument Reconstruct(InvoiceDocument saved,long n,Guid key)
            {
                var input=new ReconstructionRequest(saved.Id,saved.Revision,n.ToString(CultureInfo.InvariantCulture),"اعلام نشده","Synthetic remaining recovery evidence");
                return new SandboxIssueApplication(new SandboxReconstructionStore(factory,key,input,actor,at)).Reconstruct(key,new(saved.Id,saved.Revision,input.Number),actor,at,DraftStorageJson.Encode(new{Operation="Reconstruct",Input=input}));
            }
            // Retain one pre-existing Missing reservation in the candidate, then
            // create a reconstruction AFTER its backup so recovery must lose it.
            long unfilled,number;RecoveryCandidateEvidence rewind;
            using(var checkpoint=JsonDocument.Parse(File.ReadAllText(prior)))
            {
                var error=checkpoint.RootElement.GetProperty("error");
                var reuse=recoveredCheckpoint is not null||(error.ValueKind==JsonValueKind.Array&&error.GetArrayLength()==1
                    &&error[0].GetProperty("frames").GetString()!.Contains("SqlRecoveryCutover.cs:line 46",StringComparison.Ordinal));
                if(reuse)
                {
                    // The recorded failure preceded freeze/intent/rename. Reuse
                    // that exact candidate and synthetic cancelled reconstruction.
                    using var c=Open(source);
                    number=Convert.ToInt64(Scalar(c,"SELECT TOP(1) c.Number FROM dbo.RecoveryClaims c JOIN dbo.Invoices i ON i.Id=c.InvoiceId WHERE c.Evidence=N'Synthetic remaining recovery evidence' AND c.Actor=@actor AND i.Status=N'Cancelled' AND i.ReplacesInvoiceId IS NULL ORDER BY c.At DESC,c.InvoiceId DESC;",("@actor",actor)));
                    unfilled=number-10;
                    var names=checkpoint.RootElement.GetProperty("databases");var candidate=recoveredCheckpoint?.Candidate??names[names.GetArrayLength()-1].GetString()!;
                    if(candidate==source||!Isolated(candidate))throw new InvalidOperationException("Recorded candidate scope mismatch.");
                    using var existing=Open(candidate);
                    if(Convert.ToInt32(Scalar(existing,"SELECT COUNT(*) FROM dbo.RecoveryReservations WHERE Number=@n AND Kind='Missing';",("@n",unfilled)))!=1)throw new InvalidOperationException("Recorded reservation missing.");
                    rewind=SqlSandboxBackup.InspectRehearsalCandidate(existing,new string('A',64));
                }
                else
                {
                    unfilled=Reserve();var baseline=BackupClone(source);number=Reserve();
                    var first=Reconstruct(Draft(),number,Guid.NewGuid());var output=new SandboxInvoiceOutputGate(factory,true);
                    var life=new InvoiceLifecycleApplication(new SandboxInvoiceLifecycleStore(factory,true,output,true),new UnavailableInvoiceLifecycleBackup());
                    _=life.Execute(Guid.NewGuid(),actor,new("Cancel",first.Id,first.Revision,"ابطال آزمایشی بازیابی",true,null),at);rewind=RestoreClone(baseline);
                }
            }
            string beforeDigest;long beforeNext;long[] consumed;Guid beforeEpoch;
            using(var c=Open(source))
            {
                beforeDigest=SqlSandboxBackup.RecoveryDigest(c);beforeNext=Convert.ToInt64(Scalar(c,"SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;"));beforeEpoch=(Guid)Scalar(c,"SELECT Epoch FROM dbo.RecoveryState WHERE Id=1;");
                var rows=new List<long>();using(var q=Command(c,"SELECT Number FROM dbo.SandboxInvoiceNumbers ORDER BY Number;"))using(var r=q.ExecuteReader())while(r.Read())rows.Add(r.GetInt64(0));consumed=rows.ToArray();
            }
            Stage("isolated cutover and durable number reconciliation");
            var stages=new List<string>();var result=op.RehearseRecovery(source,rewind,root,service,stages.Add);
            Check(result.Reconciled&&stages.Contains("PostVerified")&&File.Exists(Path.Combine(result.JournalDirectory,"Completed.json")),"isolated cutover completes integrity/schema/content postchecks");
            using(var c=Open(source))
            {
                Check(Convert.ToInt64(Scalar(c,"SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;"))>=beforeNext&&(Guid)Scalar(c,"SELECT Epoch FROM dbo.RecoveryState WHERE Id=1;")!=beforeEpoch,"recovery changes epoch and never rewinds the numbering counter");
                foreach(var n in consumed)if(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers WHERE Number=@n;",("@n",n)))!=1)throw new InvalidOperationException("Consumed number lost.");
                Check(true,"every previously consumed number survives isolated cutover");
            }
            var catalog=ReconstructionCatalog.Read(factory);
            var missing=catalog.Missing.EnumerateArray().Select(x=>x.GetProperty("Number").GetString()).ToHashSet();
            Check(missing.Contains(unfilled.ToString(CultureInfo.InvariantCulture))&&missing.Contains(number.ToString(CultureInfo.InvariantCulture)),"existing Missing metadata is not mistaken for a present invoice");
            Stage("protected pre-recovery backup verification");
            using(var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(result.JournalDirectory,"PreRecoveryBackup.json"))))
            {
                var file=receipt.RootElement.GetProperty("path").GetString()!;
                using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))Check(receipt.RootElement.GetProperty("verified").GetBoolean()&&Convert.ToHexString(SHA256.HashData(lease))==receipt.RootElement.GetProperty("sha256").GetString(),"protected pre-recovery backup matches verified checksum evidence");
                var restored=RestoreClone(file);
                using var c=Open(restored.Database);Check(SqlSandboxBackup.RecoveryDigest(c)==beforeDigest,"pre-recovery backup restores independently with CHECKDB and exact original content");
            }
            Stage("repeat reconstruction after recovery");
            var rebuilt=Reconstruct(Draft(),number,Guid.NewGuid());
            Check(rebuilt.InvoiceNumber==number.ToString(CultureInfo.InvariantCulture)&&rebuilt.Status==InvoiceStatus.Cancelled,"lost reconstruction can be recovered in a new epoch without reviving a cancelled invoice");
            var duplicateDraft=Draft();try{Reconstruct(duplicateDraft,number,Guid.NewGuid());throw new InvalidOperationException("Duplicate reconstruction accepted.");}catch(DataValidationException){}
            using(var c=Open(source))Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.Invoices WHERE TRY_CONVERT(bigint,InvoiceNumber)=@n;",("@n",number)))==1&&Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.RecoveryClaims WHERE Number=@n;",("@n",number)))==1,"repeat recovery permits exactly one current document and claim per number");
            // Backup the current isolated state to rehearse rollback without
            // rerunning any of the already accepted reconstruction checks.
            var rollbackBaseline=BackupClone(source);string original;
            using(var c=Open(source))original=SqlSandboxBackup.RecoveryDigest(c);
            Stage("automatic rollback after isolated cutover failure");
            var bad=RestoreClone(rollbackBaseline);var injected=false;
            try{op.RehearseRecovery(source,bad,root,service,_=>{},s=>{if(s=="CandidateActivated"){injected=true;throw new IOException("Synthetic isolated post-cutover failure");}});throw new InvalidOperationException("Injected failure accepted.");}catch(RecoveryRolledBackException){}
            using(var c=Open(source))Check(injected&&SqlSandboxBackup.RecoveryDigest(c)==original,"post-cutover failure restores exact protected original content");
            Stage("preserve both primary and rollback failures in protected evidence");
            var uncertain=RestoreClone(rollbackBaseline);string? interruptedFolder=null;
            try
            {
                op.RehearseRecovery(source,uncertain,root,service,_=>{},point=>
                {
                    if(point=="CandidateActivated")throw new IOException("Synthetic primary cutover failure");
                    if(point=="BeforeRollback")throw new IOException("Synthetic rollback failure");
                });
                throw new InvalidOperationException("Dual failure injection accepted.");
            }
            catch(AggregateException failure)
            {
                if(failure.InnerExceptions.Count!=2)throw;
                interruptedFolder=failure.Data["RecoveryJournalDirectory"] as string??throw new InvalidOperationException("Protected failure location missing.");
                if(Path.GetDirectoryName(interruptedFolder)!=Path.GetFullPath(root))throw new InvalidOperationException("Failure path scope differs.");
                using var detail=JsonDocument.Parse(File.ReadAllText(Path.Combine(interruptedFolder,"RecoveryFailure.json")));
                Check(detail.RootElement.GetProperty("primary").GetProperty("detail").GetString()!.Contains("Synthetic primary cutover failure",StringComparison.Ordinal)&&detail.RootElement.GetProperty("rollback").GetProperty("detail").GetString()!.Contains("Synthetic rollback failure",StringComparison.Ordinal)&&!detail.RootElement.GetProperty("verifiedRollback").GetBoolean()&&!File.Exists(Path.Combine(interruptedFolder,"Completed.json"))&&!File.Exists(Path.Combine(interruptedFolder,"RolledBack.json")),"protected evidence retains both failures without a false success receipt");
            }
            var interruptedOperation=Guid.ParseExact(Path.GetFileName(interruptedFolder!),"N");
            op.RollbackInterruptedRehearsal(root,service,interruptedOperation);
            using(var restored=Open(source))Check(SqlSandboxBackup.RecoveryDigest(restored)==original,"actual interrupted CandidateActivated journal restores exact original content");
            Stage("durable interruption rollback at each mapping boundary");
            var interrupted=RestoreClone(rollbackBaseline);
            foreach(var boundary in new[]{"FrozenIntent","OriginalRetained"})
            {
                var operation=Guid.NewGuid();var retained="TandisWeb_RestoreCheck_"+operation.ToString("N");var directory=Path.Combine(root,operation.ToString("N"));Directory.CreateDirectory(directory);
                int sourceId;
                using(var master=Open("master"))
                {
                    sourceId=Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",source)));var candidateId=Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",interrupted.Database)));
                    var journal=new RecoverySwitchJournal(source,interrupted.Database,retained,sourceId,candidateId,boundary=="FrozenIntent"?"":original,interrupted.StateSha256,operation.ToString("D"),"RESTRICTED_USER");
                    using(var file=new FileStream(Path.Combine(directory,boundary=="FrozenIntent"?"SwitchIntent.json":"SwitchJournal.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,journal,DraftStorageJson.Options);file.Flush(true);}
                    Execute(master,"ALTER DATABASE "+Quote(source)+" SET READ_ONLY WITH NO_WAIT;");
                    if(boundary!="FrozenIntent")SqlSandboxBackup.RenameRecoveryDatabase(master,source,retained,sourceId,true);
                }
                op.RollbackInterruptedRehearsal(root,service,operation);
                using(var c=Open(source))Check(SqlSandboxBackup.RecoveryDigest(c)==original&&Convert.ToInt32(Scalar(c,"SELECT DB_ID();"))==sourceId&&(string)Scalar(c,"SELECT CONCAT(is_read_only,':',user_access_desc) FROM sys.databases WHERE database_id=DB_ID();")=="0:RESTRICTED_USER","durable interruption rollback preserves exact identity/content at "+boundary);
            }
            try{op.RehearseRecovery("TandisWeb_Sandbox",interrupted,root,service,_=>{});throw new InvalidOperationException("Active database accepted by rehearsal.");}catch(InvalidOperationException e)when(e.Message=="Tests may not replace the active database."){}
            Check(true,"rehearsal rejects active database before SQL");
        });
        if(errors.Count==0){using var master=Open("master");Execute(master,"ALTER DATABASE "+Quote(source)+" SET READ_ONLY WITH NO_WAIT;");}
        WriteEvidence(errors.Count==0,errors.Count==0?null:errors);return errors.Count==0?0:1;
    }
    private static void VerifyPersistedPrintAndExcel(string source,long id)
    {
        var factory=new Func<DbConnection>(()=>new RedirectedConnection(source));var output=new SandboxInvoiceOutputGate(factory,true);
        var repository=new SandboxInvoiceLifecycleStore(factory,true,output,true);string before;
        using(var c=Open(source))before=DataFingerprint(c);
        var selected=new ExcelSelection[1];
        var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","ReconstructionOutputs-"+Guid.NewGuid().ToString("N")));Directory.CreateDirectory(folder);
        void Workbook(string name,byte[] bytes,string number)
        {
            WebExcelWorkflows.Package(bytes);
            using var file=new MemoryStream(bytes,false);using var zip=new ZipArchive(file,ZipArchiveMode.Read);
            var content=string.Join("\n",zip.Entries.Where(e=>e.FullName.StartsWith("xl/",StringComparison.Ordinal)&&e.FullName.EndsWith(".xml",StringComparison.Ordinal)).SelectMany(e=>{using var input=e.Open();return XDocument.Load(input).Descendants().Where(n=>!n.HasElements).Select(n=>n.Value).ToArray();}));
            Check(content.Contains(number,StringComparison.Ordinal),name+" workbook contains the saved reconstructed number");File.WriteAllBytes(Path.Combine(folder,name+".xlsx"),bytes);
        }
        using(var lease=output.Acquire(id,false))repository.Atomic(tx=>
        {
            var saved=tx.Read(id)?.Document??throw new InvalidOperationException("Saved reconstruction missing.");var history=tx.History(id);
            var sheet=InvoicePrintProjection.Create(saved,history);selected[0]=new(saved.Id,saved.Revision);
            Check(sheet.Number==saved.InvoiceNumber&&sheet.Rows.Length==saved.Items.Count&&sheet.Totals[^1]==saved.Totals.Final.ToString("N0",CultureInfo.InvariantCulture),"persisted invoice plus actual lifecycle history produces the unchanged print projection");
            Workbook("single-invoice",InvoicePrintExcelApi.CreateBytes(sheet),saved.InvoiceNumber!);
            File.WriteAllText(Path.Combine(folder,"PrintProjection.json"),JsonSerializer.Serialize(sheet,DraftStorageJson.Options));return 0;
        });
        var sourceReader=new SandboxWebExcelSource(repository,output);
        sourceReader.Read(selected,snapshot=>
        {
            var saved=snapshot.Documents[0];var number=saved.InvoiceNumber!;
            Workbook("summary",WebExcelWorkflows.ExportSnapshotInMemory(WebExcelWorkflows.Summary(snapshot.Documents,snapshot.TaxStatuses),Enumerable.Range(0,12).ToArray()).Bytes,number);
            // Same explicit per-line export confirmation as the existing UI;
            // synthetic overrides affect exported bytes only, never invoice data.
            var identifiers=saved.Items.Select((line,i)=>new ExcelIdentifier(saved.Id,i+1,string.IsNullOrWhiteSpace(line.Sstid)?"1234567890123":line.Sstid)).ToArray();
            Workbook("tax",WebExcelWorkflows.Export(snapshot.Documents,"tax",[],identifiers,"12345678901234",snapshot.TaxStatuses).Bytes,number);
            Workbook("tax-details",WebExcelWorkflows.Export(snapshot.Documents,"tax-details",[],[],"12345678901234",snapshot.TaxStatuses).Bytes,number);return 0;
        });
        using(var c=Open(source))Check(DataFingerprint(c)==before,"print and all four Excel outputs preserve notes and every database table");
    }
}
