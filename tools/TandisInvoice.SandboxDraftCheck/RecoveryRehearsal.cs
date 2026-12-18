using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

// Explicit operator command. Every write target is a fresh RESTRICTED_USER clone.
// No DROP, live restore, deployment, permissions grant or maintenance on the real channel.
internal static partial class RecoveryRehearsal
{
    private static string root="",service="",stage="start";
    private static readonly List<string> checks=[];
    private static readonly List<string> databases=[];
    private static bool Isolated(string name)=>Regex.IsMatch(name,"^TandisWeb_RestoreCheck_[0-9a-f]{32}$");
    private static string Quote(string name){if(!Isolated(name))throw new InvalidOperationException("Active target refused.");return "["+name+"]";}
    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);checks.Add(name);Console.WriteLine("PASS "+name);}
    private static void Stage(string name){stage=name;Console.WriteLine("CHECK "+name);}
    public static int Run(string backup,string proofRoot,string sqlService,string? resumeFixture=null)
    {
        try
        {
            root=Path.GetFullPath(proofRoot);service=sqlService;new SqlBackupPlan("Import",root,service).Validate();
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            using var who=WindowsIdentity.GetCurrent();if(who.Name.EndsWith(@"\TandisSandboxRunner",StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException();
            Stage("restore isolated old-schema fixture");
            var op=new SqlSandboxBackup(()=>new SqlConnection());RecoveryCandidateEvidence fixture;
            using(var file=File.Open(backup,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var hash=Convert.ToHexString(SHA256.HashData(file));file.Position=0;
                if(resumeFixture is null)fixture=op.PrepareRecoveryCandidate(file,file.Length,hash,root,service,true,_=>{});
                else
                {
                    if(!Isolated(resumeFixture))throw new InvalidOperationException("Only the recorded isolated fixture may resume.");
                    var prior=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","RecoveryRehearsal.json"));
                    using var evidence=JsonDocument.Parse(File.ReadAllText(prior));
                    if(evidence.RootElement.GetProperty("passed").GetBoolean()||evidence.RootElement.GetProperty("databases")[0].GetString()!=resumeFixture||evidence.RootElement.GetProperty("checks").GetArrayLength()<2)
                        throw new InvalidOperationException("Validated fixture checkpoint missing.");
                    foreach(var value in evidence.RootElement.GetProperty("checks").EnumerateArray())checks.Add(value.GetString()!);
                    foreach(var value in evidence.RootElement.GetProperty("databases").EnumerateArray())databases.Add(value.GetString()!);
                    if(checks.Contains("unified report includes reconstructed invoice")&&checks.Contains("full schema fingerprint detects a late module change"))
                        return RunRemaining(resumeFixture,who.Name);
                    using var c=Open(resumeFixture);Execute(c,"ALTER DATABASE "+Quote(resumeFixture)+" SET READ_ONLY WITH NO_WAIT;");
                    fixture=SqlSandboxBackup.InspectRehearsalCandidate(c,hash);
                }
            }
            var source=fixture.Database;databases.Add(source);
            Stage("migration preservation and rollback");
            using(var c=Open(source))
            {
                Execute(c,"ALTER DATABASE "+Quote(source)+" SET READ_WRITE WITH NO_WAIT;");
                if(resumeFixture is null)
                {
                var before=DataFingerprint(c);var modules=ModuleFingerprint(c);
                try{SqlSandboxBackup.InstallRecoverySchema(c,true);throw new InvalidOperationException("Expected migration rollback.");}
                catch(SqlException e)when(e.Number==52999){}
                Check(Convert.ToInt32(Scalar(c,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==0&&DataFingerprint(c)==before&&ModuleFingerprint(c)==modules,"migration failure preserves data/schema");
                SqlSandboxBackup.InstallRecoverySchema(c);
                Check(LegacyFingerprint(c)==before,"migration success preserves every legacy table");
                BindTestGuard(c,source);
                }
            }
            using(var scoped=Open(source))BindTestGuard(scoped,source);
            Stage("old backup schema upgrade and API permissions");
            var stagedBackup=Path.Combine(root,source["TandisWeb_RestoreCheck_".Length..],"Uploaded.bak");
            if((File.GetAttributes(stagedBackup)&FileAttributes.ReparsePoint)!=0||(File.GetAttributes(Path.GetDirectoryName(stagedBackup)!)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Redirected protected input.");
            var sqlSid=((System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(service).Translate(typeof(System.Security.Principal.SecurityIdentifier))).Value;
            SqlSandboxBackup.CheckProtectedAcl(stagedBackup,who.User!.Value,sqlSid,false);
            using var stagedLease=File.Open(stagedBackup,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(Convert.ToHexString(SHA256.HashData(stagedLease))!=fixture.BackupSha256)throw new InvalidOperationException("Protected input hash changed.");
            if(!checks.Contains("old downloaded backup upgrades with complete schema/security and JSON in isolation"))
            {
            var oldCandidate=RestoreClone(stagedBackup);
            using(var current=Open(source))using(var legacy=Open(oldCandidate.Database))
            {
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_WRITE WITH NO_WAIT;");BindTestGuard(legacy,source);
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_ONLY WITH NO_WAIT;");
                SqlSandboxBackup.EnsureCandidateRecoverySchema(current,legacy,oldCandidate.Database);
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_WRITE WITH NO_WAIT;");BindTestGuard(legacy,source);
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_ONLY WITH NO_WAIT;");
                Execute(current,"ALTER DATABASE "+Quote(source)+" SET READ_ONLY WITH NO_WAIT;");
                var sourceShape=SqlSandboxBackup.InspectRehearsalCandidate(current,new string('A',64));
                var upgraded=SqlSandboxBackup.InspectRehearsalCandidate(legacy,new string('A',64));
                Check(sourceShape.SchemaSha256==upgraded.SchemaSha256,"old downloaded backup upgrades with complete schema/security and JSON in isolation");
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_WRITE WITH NO_WAIT;");
                Execute(legacy,"CREATE PROCEDURE dbo.ZzzRecoveryRehearsalTail AS SELECT 1;");
                Execute(legacy,"ALTER DATABASE "+Quote(oldCandidate.Database)+" SET READ_ONLY WITH NO_WAIT;");
                Check(SqlSandboxBackup.InspectRehearsalCandidate(legacy,new string('A',64)).SchemaSha256!=upgraded.SchemaSha256,"full schema fingerprint detects a late module change");
                Execute(current,"ALTER DATABASE "+Quote(source)+" SET READ_WRITE WITH NO_WAIT;");
            }
            }
            using(var current=Open(source))
            {
                var user=(string)Scalar(current,"SELECT name FROM sys.database_principals WHERE sid=SUSER_SID(@login);",("@login",Environment.MachineName+@"\TandisSandboxRunner"));
                // No issuing database is exposed: read-only is enforced before temporarily allowing the API token to inspect permissions.
                Execute(current,"ALTER DATABASE "+Quote(source)+" SET READ_ONLY WITH NO_WAIT; ALTER DATABASE "+Quote(source)+" SET MULTI_USER WITH NO_WAIT;");
                var impersonated=false;
                try
                {
                    Execute(current,"EXECUTE AS USER=N'"+user.Replace("'","''",StringComparison.Ordinal)+"';");impersonated=true;
                    Check(Convert.ToInt32(Scalar(current,"SELECT CASE WHEN HAS_PERMS_BY_NAME(N'dbo.RecoveryClaims','OBJECT','SELECT')=0 AND HAS_PERMS_BY_NAME(N'dbo.RecoveryClaims','OBJECT','INSERT')=0 AND HAS_PERMS_BY_NAME(N'dbo.RecoveryState','OBJECT','UPDATE')=0 AND HAS_PERMS_BY_NAME(N'dbo.CommitSandboxReconstruction','OBJECT','EXECUTE')=1 THEN 1 ELSE 0 END;"))==1,"API role can execute atomic commit but cannot read/write protected recovery tables");
                }
                finally
                {
                    if(impersonated)Execute(current,"REVERT;");
                    Execute(current,"ALTER DATABASE "+Quote(source)+" SET RESTRICTED_USER WITH NO_WAIT;");
                }
                Execute(current,"ALTER DATABASE "+Quote(source)+" SET READ_WRITE WITH NO_WAIT;");
            }
            var baseline=BackupClone(source);
            var factory=new Func<DbConnection>(()=>new RedirectedConnection(source));
            var drafts=new IsolatedDraftStorage(source);var actor=who.Name;var at=DateTimeOffset.UtcNow;
            long templateId;using(var c=Open(source))templateId=Convert.ToInt64(Scalar(c,"SELECT TOP(1) Id FROM dbo.Invoices WHERE Status=N'Issued' AND ItemCount>0 AND ReplacesInvoiceId IS NULL ORDER BY Id DESC;"));
            var template=drafts.Atomic(tx=>tx.Read(templateId)!.Document);
            InvoiceDocument Draft(long? manual=null)=>new SandboxDraftSaveApplication(drafts).SaveDraft(Guid.NewGuid(),template with{Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=manual,CancelledAt=null,CancellationReason="",CancelledBy="",ReplacesInvoiceId=null,ReplacesInvoice=null,Replacements=[],ExcelSync=null,RequiresRevisedOutput=false},actor,at);
            long Reserve(string originalStatus="Issued",long? parent=null)
            {
                using var c=Open(source);var number=Convert.ToInt64(Scalar(c,"SELECT COALESCE(MAX(Number),0)+10 FROM dbo.SandboxInvoiceNumbers;"));
                Execute(c,"INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@n,NULL); INSERT dbo.RecoveryReservations(Number,Kind,Epoch,OriginalStatus,OriginalDate,OriginalParentNumber) SELECT @n,'Missing',Epoch,@status,@date,@parent FROM dbo.RecoveryState WHERE Id=1; UPDATE dbo.CompanySettings SET NextInvoiceNumber=@next WHERE Id=1;",("@n",number),("@status",originalStatus),("@date",template.Date.ToDateTime(TimeOnly.MinValue)),("@parent",(object?)parent??DBNull.Value),("@next",number+100));return number;
            }
            InvoiceDocument Reconstruct(InvoiceDocument saved,long number,Guid key,string tax="اعلام شده")
            {
                var input=new ReconstructionRequest(saved.Id,saved.Revision,number.ToString(),tax,"Synthetic isolated reconstruction evidence");
                return new SandboxIssueApplication(new SandboxReconstructionStore(factory,key,input,actor,at)).Reconstruct(key,new(saved.Id,saved.Revision,number.ToString()),actor,at,DraftStorageJson.Encode(new{Operation="Reconstruct",Input=input}));
            }
            Stage("database-owned reconstruction atomicity");
            var reserved=Reserve();var saved=Draft(reserved);var issuedCandidate=saved with{Status=InvoiceStatus.Issued,Revision=saved.Revision+2,InvoiceNumber=reserved.ToString(),Items=saved.Items.Select(i=>i with{StoredAmounts=InvoiceCalculator.Calculate(i,saved.TaxBasisPoints)}).ToArray()};
            try{new SandboxIssueApplication(new SandboxIssueSqlStore(factory,true)).Issue(Guid.NewGuid(),new(saved.Id,saved.Revision,reserved.ToString()),actor,at);throw new InvalidOperationException("Reserved number issued normally.");}catch(DataValidationException){}
            using(var c=Open(source))
            {
                var before=DataFingerprint(c);
                using var tx=c.BeginTransaction(IsolationLevel.Serializable);var normal=new SandboxIssueSqlStore.Session(c,tx);
                using(var gate=c.CreateCommand()){gate.Transaction=tx;gate.CommandText="DECLARE @unused bigint; EXEC dbo.OpenSandboxDraftTransaction @Allocate=0,@Id=@unused OUTPUT;";gate.ExecuteNonQuery();}
                using var command=normal.IssueCommand(Guid.NewGuid(),actor,"{}",saved,issuedCandidate,CompanyNext(c,tx),CompanyNext(c,tx),at,"dbo.CommitSandboxReconstruction");
                normal.Add(command,"@Evidence",DbType.String,"Synthetic failed commit");normal.Add(command,"@TaxStatus",DbType.String,"اعلام شده");
                command.Parameters["@ResponseJson"].Value=JsonSerializer.Serialize(issuedCandidate with{Status=(InvoiceStatus)999},DraftStorageJson.Options);
                tx.Commit();command.Transaction=null;
                try{command.ExecuteScalar();throw new InvalidOperationException("Invalid response accepted.");}catch(SqlException e)when(e.Number==51406){}
                Check(DataFingerprint(c)==before,"late SQL failure rolls back claim, draft, number, audit and tax together");
                using var outer=c.BeginTransaction();command.Transaction=outer;
                try{command.ExecuteScalar();throw new InvalidOperationException("Ambient transaction accepted.");}catch(SqlException e)when(e.Number==52906){}
                try{outer.Rollback();}catch(InvalidOperationException){}
                command.Transaction=null;Check(DataFingerprint(c)==before,"direct call cannot leave a provisional reconstruction in an outer transaction");
            }
            var key=Guid.NewGuid();var reconstructed=Reconstruct(saved,reserved,key);var again=Reconstruct(saved,reserved,key);
            Check(reconstructed.Id==again.Id&&reconstructed.InvoiceNumber==reserved.ToString()&&reconstructed.Date==saved.Date&&reconstructed.Totals==saved.Totals&&reconstructed.CompanySnapshotJson==saved.CompanySnapshotJson,"reconstruction preserves original snapshots, date, money and exact-key replay");
            using(var c=Open(source))
            {
                Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.RecoveryClaims WHERE Number=@n;",("@n",reserved)))==1&&(string)Scalar(c,"SELECT Status FROM dbo.InvoiceReportingStates WHERE Kind=N'Application' AND RecordId=@id;",("@id",reconstructed.Id))=="اعلام شده","single durable claim and explicitly selected local tax status");
            }
            try{Reconstruct(saved,reserved,Guid.NewGuid());throw new InvalidOperationException("Duplicate reconstructed.");}catch(DataValidationException){}
            Stage("ordinary issue, correction, cancellation and replacement compatibility");
            var normalDraft=Draft();var ordinary=new SandboxIssueApplication(new SandboxIssueSqlStore(factory,true));var preview=ordinary.Preview(normalDraft.Id,normalDraft.Revision,actor);var normalIssued=ordinary.Issue(Guid.NewGuid(),new(normalDraft.Id,normalDraft.Revision,preview.InvoiceNumber!),actor,at);
            Check(normalIssued.Status==InvoiceStatus.Issued,"ordinary issuance retained");
            var output=new SandboxInvoiceOutputGate(factory,true);var life=new InvoiceLifecycleApplication(new SandboxInvoiceLifecycleStore(factory,true,output,true),new UnavailableInvoiceLifecycleBackup());
            var corrected=life.Execute(Guid.NewGuid(),actor,new("Correct",reconstructed.Id,reconstructed.Revision,"اصلاح آزمایشی بازیابی",true,reconstructed with{Description=reconstructed.Description+" آزمون"}),at).Document;
            Check(corrected.InvoiceNumber==reconstructed.InvoiceNumber&&corrected.Totals==reconstructed.Totals,"reconstructed invoice supports existing atomic correction");
            var cancelled=life.Execute(Guid.NewGuid(),actor,new("Cancel",corrected.Id,corrected.Revision,"ابطال آزمایشی بازیابی",true,null),at).Document;
            Check(cancelled.Status==InvoiceStatus.Cancelled&&cancelled.InvoiceNumber==reserved.ToString(),"existing cancellation preserves consumed number");
            var childNumber=Reserve(parent:reserved);var replacement=life.Execute(Guid.NewGuid(),actor,new("Replace",cancelled.Id,cancelled.Revision,"",true,null),at).Document;
            replacement=new SandboxDraftSaveApplication(drafts).SaveDraft(Guid.NewGuid(),replacement with{Date=template.Date},actor,at);
            var child=Reconstruct(replacement,childNumber,Guid.NewGuid());Check(child.ReplacesInvoiceId==cancelled.Id,"reconstruction reuses standard replacement-draft relationship");
            var lists=new SandboxInvoiceSummaryStore(factory,true,true).Read(new(PageSize:100));Check(lists.Any(v=>v.Id==child.Id),"standard invoice list includes reconstructed invoice");
            var snapshot=new SandboxUnifiedInvoiceReport(factory,true).Read(v=>v);Check(snapshot.Entries.Any(v=>v.Row.ApplicationInvoiceId==child.Id),"unified report includes reconstructed invoice");
            VerifyPersistedPrintAndExcel(source,child.Id);
            Stage("database issuance protection");
            var blockedDraft=Draft();using(var c=Open(source))Execute(c,"UPDATE dbo.RecoveryState SET Reconciled=0 WHERE Id=1;");
            var blockedPreview=ordinary.Preview(blockedDraft.Id,blockedDraft.Revision,actor);using(var c=Open(source))
            {
                var before=DataFingerprint(c);try{ordinary.Issue(Guid.NewGuid(),new(blockedDraft.Id,blockedDraft.Revision,blockedPreview.InvoiceNumber!),actor,at);throw new InvalidOperationException("Unknown ledger issued.");}catch(SqlException e)when(e.Number==52904){}
                Check(DataFingerprint(c)==before,"unreconciled ledger blocks SQL issuance without consuming a number");Execute(c,"UPDATE dbo.RecoveryState SET Reconciled=1 WHERE Id=1;");
            }
            Stage("isolated cutover and repeat recovery of a lost reconstruction");
            var rewind=RestoreClone(baseline);var switchResult=op.RehearseRecovery(source,rewind,root,service,_=>{});Check(switchResult.Reconciled,"isolated cutover reconciles every consumed number");
            var rebuilt=Reconstruct(Draft(),reserved,Guid.NewGuid(),"اعلام نشده");Check(rebuilt.InvoiceNumber==reserved.ToString()&&rebuilt.Status==InvoiceStatus.Cancelled,"lost reconstruction can be recovered in a new epoch without reviving a cancelled invoice");
            using(var c=Open(source))Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.Invoices WHERE TRY_CONVERT(bigint,InvoiceNumber)=@n;",("@n",reserved)))==1,"repeated recovery contains exactly one invoice per reserved number");
            Stage("automatic rollback after cutover failure");
            var bad=RestoreClone(baseline);string old;using(var c=Open(source))old=SqlSandboxBackup.RecoveryDigest(c);
            try{op.RehearseRecovery(source,bad,root,service,_=>{},s=>{if(s=="CandidateActivated")throw new IOException("Synthetic isolated post-cutover failure");});throw new InvalidOperationException("Injected cutover failure accepted.");}catch(RecoveryRolledBackException){}
            using(var c=Open(source))Check(SqlSandboxBackup.RecoveryDigest(c)==old,"post-cutover failure restores exact original digest");
            Stage("interruption rollback from durable mapping");
            var interrupted=RestoreClone(baseline);var operation=Guid.NewGuid();var rollback="TandisWeb_RestoreCheck_"+operation.ToString("N");var directory=Path.Combine(root,operation.ToString("N"));Directory.CreateDirectory(directory);
            using(var master=Open("master"))
            {
                var originalId=Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",source)));var candidateId=Convert.ToInt32(Scalar(master,"SELECT DB_ID(@name);",("@name",interrupted.Database)));
                var journal=new RecoverySwitchJournal(source,interrupted.Database,rollback,originalId,candidateId,old,interrupted.StateSha256,operation.ToString("D"),"RESTRICTED_USER");
                using(var file=new FileStream(Path.Combine(directory,"SwitchJournal.json"),FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(file,journal,DraftStorageJson.Options);file.Flush(true);}
                Execute(master,"ALTER DATABASE "+Quote(source)+" SET READ_ONLY WITH NO_WAIT; ALTER DATABASE "+Quote(source)+" MODIFY NAME="+Quote(rollback)+"; ALTER DATABASE "+Quote(interrupted.Database)+" MODIFY NAME="+Quote(source)+";");
            }
            op.RollbackInterruptedRehearsal(root,service,operation);using(var c=Open(source))Check(SqlSandboxBackup.RecoveryDigest(c)==old,"durable interrupted cutover rolls back with exact original identity/content");
            try{op.RehearseRecovery("TandisWeb_Sandbox",interrupted,root,service,_=>{});throw new InvalidOperationException("Active database accepted by rehearsal.");}catch(InvalidOperationException e)when(e.Message=="Tests may not replace the active database."){}
            Check(true,"rehearsal rejects active database before SQL");
            WriteEvidence(true,null);return 0;
        }
        catch(Exception e){WriteEvidence(false,new{type=e.GetType().FullName,sql=e is SqlException sql?sql.Number:(int?)null,stage,frames=e.StackTrace});Console.Error.WriteLine("BLOCKED "+stage+" type="+e.GetType().Name+" sql="+(e is SqlException s?s.Number.ToString():"n/a"));return 1;}
    }
    private static void WriteEvidence(bool passed,object? error)
    {
        var output=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","RecoveryRehearsal.json"));
        File.WriteAllText(output,JsonSerializer.Serialize(new{passed,checks,databases=databases.Distinct().ToArray(),error,activeDatabaseReplaced=false},new JsonSerializerOptions{WriteIndented=true}));
    }
    public static int RunUnicode(string target)
    {
        try
        {
            if(!OperatingSystem.IsWindows()||!Isolated(target))throw new InvalidOperationException("Existing isolated Windows fixture required.");
            using var master=Open("master");using var c=Open(target);
            Check((string)Scalar(c,"SELECT CONCAT(is_read_only,':',user_access_desc,':',is_broker_enabled) FROM sys.databases WHERE database_id=DB_ID();")=="1:RESTRICTED_USER:0"
                &&Convert.ToInt32(Scalar(c,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==0,"existing readonly pre025 isolated fixture");
            var before=DataFingerprint(c);var modules=ModuleFingerprint(c);
            string Permissions()=>Hash((string)Scalar(c,"SELECT (SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions ORDER BY class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FOR JSON PATH,INCLUDE_NULL_VALUES);"));
            string ModuleState()=>Hash((string)Scalar(c,"SELECT (SELECT m.object_id,m.definition,o.modify_date,m.uses_ansi_nulls,m.uses_quoted_identifier,m.execute_as_principal_id FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id ORDER BY m.object_id FOR JSON PATH,INCLUDE_NULL_VALUES);"));
            string HealthyModules()=>Hash((string)Scalar(c,"SELECT (SELECT m.object_id,m.definition,o.modify_date,m.uses_ansi_nulls,m.uses_quoted_identifier,m.execute_as_principal_id FROM sys.sql_modules m JOIN sys.objects o ON o.object_id=m.object_id WHERE o.name NOT IN(N'CommitSandboxIssue',N'CommitSandboxReconstruction',N'ReadSandboxLifecycleEligibility',N'RecoveryIssuanceGuard') ORDER BY m.object_id FOR JSON PATH,INCLUDE_NULL_VALUES);"));
            var permissionsBefore=Permissions();
            using var input=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery025.sql")??throw new InvalidOperationException("025 resource missing.");
            using var reader=new StreamReader(input,new UTF8Encoding(false,true));var source=reader.ReadToEnd();
            var names=new[]{"CommitSandboxIssue","CommitSandboxReconstruction","ReadSandboxLifecycleEligibility","RecoveryIssuanceGuard"};
            var intended=new Dictionary<string,string>();
            foreach(var batch in Regex.Split(source,@"(?im)^GO\s*$"))
            {
                var match=Regex.Match(batch.Trim(),@"^(?:CREATE|ALTER) (?:PROCEDURE|TRIGGER) dbo\.(\w+)");
                if(match.Success&&names.Contains(match.Groups[1].Value))intended.Add(match.Groups[1].Value,Regex.Replace(batch.Trim(),@"\AALTER\b","CREATE"));
            }
            Check(intended.Count==4,"four intended Unicode definitions read independently from025 resource");
            string UnicodeHash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
            void VerifyUnicode()
            {
                foreach(var name in names)Check(UnicodeHash(((string)Scalar(c,"SELECT OBJECT_DEFINITION(OBJECT_ID(@name));",("@name","dbo."+name))).Trim())==UnicodeHash(intended[name]),"intended Unicode hash "+name);
            }
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            string Corrupted(string name)=>Encoding.GetEncoding(1252).GetString(Encoding.UTF8.GetBytes(Regex.Replace(intended[name],@"\ACREATE\b","ALTER")));
            c.Close();Execute(master,"ALTER DATABASE "+Quote(target)+" SET READ_WRITE WITH NO_WAIT;");c.Open();
            try
            {
                Execute(c,"BEGIN TRANSACTION;");SqlSandboxBackup.InstallRecoverySchema(c);
                Check(Convert.ToInt32(Scalar(c,"SELECT @@TRANCOUNT;"))==1,"complete025 then one026 remains in caller rollback transaction");
                VerifyUnicode();Check(LegacyFingerprint(c)==before,"025-to026 chain preserves every legacy row");
                var permissions=Permissions();var clean=ModuleState();var healthy=HealthyModules();
                SqlSandboxBackup.InstallRecoveryUnicodeRepair(c);
                Check(ModuleState()==clean&&Permissions()==permissions,"healthy026 skips ALTER and preserves permissions/settings");
                foreach(var name in names)Execute(c,Corrupted(name));
                SqlSandboxBackup.InstallRecoveryUnicodeRepair(c);VerifyUnicode();
                Check(HealthyModules()==healthy&&Permissions()==permissions&&LegacyFingerprint(c)==before,"existing025 repair preserves other modules, data and permissions");
                Execute(c,Corrupted(names[0]));Execute(c,Corrupted(names[1]));
                Execute(c,Regex.Replace(intended[names[2]],@"\ACREATE\b","ALTER")+"\n-- deliberate isolated unknown definition");
                try{SqlSandboxBackup.InstallRecoveryUnicodeRepair(c);throw new InvalidOperationException("Unknown definition accepted.");}
                catch(SqlException e)when(e.Number==52926){}
                Check(Convert.ToInt32(Scalar(c,"SELECT @@TRANCOUNT;"))==0
                    &&Convert.ToInt32(Scalar(c,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==0
                    &&DataFingerprint(c)==before&&ModuleFingerprint(c)==modules&&Permissions()==permissionsBefore,
                    "unknown definition rejects and rolls back partial repairs and entire isolated chain");
            }
            finally
            {
                Execute(c,"IF XACT_STATE()<>0 ROLLBACK;");c.Close();
                Execute(master,"ALTER DATABASE "+Quote(target)+" SET READ_ONLY WITH NO_WAIT;");
            }
            Check((string)Scalar(master,"SELECT CONCAT(is_read_only,':',user_access_desc) FROM sys.databases WHERE name=@name;",("@name",target))=="1:RESTRICTED_USER","isolated fixture retained readonly");
            Console.WriteLine(JsonSerializer.Serialize(new{passed=true,target,checks,activeDatabaseAccessed=false}));return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.ToString());return 1;}
    }
    private static SqlConnection Open(string name)
    {
        if(name!="master"&&!Isolated(name))throw new InvalidOperationException("Test connection refuses active database.");
        Historical027Target(name);
        var c=new SqlConnection(new SqlConnectionStringBuilder(SandboxDraftSqlStore.ConnectionString){InitialCatalog=name,Pooling=false}.ConnectionString);c.Open();return c;
    }
    private static SqlCommand Command(SqlConnection c,string sql,params (string,object)[] args)
    {var q=c.CreateCommand();q.CommandText=sql;q.CommandTimeout=120;foreach(var (name,value) in args)q.Parameters.AddWithValue(name,value);return q;}
    private static object Scalar(SqlConnection c,string sql,params (string,object)[] args){using var q=Command(c,sql,args);return q.ExecuteScalar()??throw new InvalidOperationException("SQL evidence missing.");}
    private static void Execute(SqlConnection c,string sql,params (string,object)[] args){using var q=Command(c,sql,args);q.ExecuteNonQuery();}
    private static long CompanyNext(SqlConnection c,SqlTransaction tx){using var q=c.CreateCommand();q.Transaction=tx;q.CommandText="SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;";return Convert.ToInt64(q.ExecuteScalar());}
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string ModuleFingerprint(SqlConnection c)=>Hash((string)Scalar(c,"SELECT (SELECT OBJECT_SCHEMA_NAME(object_id) [Schema],OBJECT_NAME(object_id) Name,definition FROM sys.sql_modules ORDER BY OBJECT_SCHEMA_NAME(object_id),OBJECT_NAME(object_id) FOR JSON PATH,INCLUDE_NULL_VALUES);"));
    private static string DataFingerprint(SqlConnection c,bool legacy=false)
    {
        var tables=new List<(string,string)>();using(var q=Command(c,"SELECT QUOTENAME(SCHEMA_NAME(t.schema_id))+'.'+QUOTENAME(t.name),(SELECT STRING_AGG(QUOTENAME(c.name),',') WITHIN GROUP(ORDER BY ic.key_ordinal) FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE i.object_id=t.object_id AND i.is_primary_key=1) FROM sys.tables t WHERE t.is_ms_shipped=0 ORDER BY SCHEMA_NAME(t.schema_id),t.name;"))using(var reader=q.ExecuteReader())while(reader.Read())tables.Add((reader.GetString(0),reader.IsDBNull(1)?throw new InvalidOperationException("Unkeyed legacy table."):reader.GetString(1)));
        return Hash(string.Join("|",tables.Where(t=>!legacy||!t.Item1.StartsWith("[dbo].[Recovery",StringComparison.Ordinal)).Select(t=>t.Item1+":"+Hash((string)Scalar(c,"SELECT COALESCE((SELECT * FROM "+t.Item1+" ORDER BY "+t.Item2+" FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]');")))));
    }
    private static string LegacyFingerprint(SqlConnection c)=>DataFingerprint(c,true);
    private static string BackupClone(string name)
    {using var c=Open(name);var path=Path.Combine(root,"RecoveryRehearsal_"+Guid.NewGuid().ToString("N")+".bak");Execute(c,"BACKUP DATABASE "+Quote(name)+" TO DISK=@file WITH COPY_ONLY,CHECKSUM,STOP_ON_ERROR,NOINIT;",("@file",path));Execute(c,"RESTORE VERIFYONLY FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR;",("@file",path));return path;}
    private static RecoveryCandidateEvidence RestoreClone(string backup)
    {
        var name="TandisWeb_RestoreCheck_"+Guid.NewGuid().ToString("N");historical027Targets?.Add(name);var directory=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        using var master=Open("master");var rows=new List<(string,string)>();using(var q=Command(master,"RESTORE FILELISTONLY FROM DISK=@file WITH FILE=1;",("@file",backup)))using(var reader=q.ExecuteReader())while(reader.Read()){var type=(string)reader["Type"];if(type is not ("D" or "L"))throw new InvalidOperationException("Unsupported test file type.");rows.Add(((string)reader["LogicalName"],Path.Combine(directory,rows.Count+(type=="L"?".ldf":".mdf"))));}
        var args=new List<(string,object)>{("@file",backup)};var moves=new List<string>();foreach(var (logical,path) in rows){var i=moves.Count;moves.Add("MOVE @logical"+i+" TO @target"+i);args.Add(("@logical"+i,logical));args.Add(("@target"+i,path));}
        Execute(master,"RESTORE DATABASE "+Quote(name)+" FROM DISK=@file WITH FILE=1,CHECKSUM,STOP_ON_ERROR,RECOVERY,RESTRICTED_USER,"+string.Join(',',moves)+"; ALTER DATABASE "+Quote(name)+" SET DISABLE_BROKER; ALTER DATABASE "+Quote(name)+" SET READ_ONLY;",args.ToArray());databases.Add(name);
        using var c=Open(name);using var input=File.OpenRead(backup);return SqlSandboxBackup.InspectRehearsalCandidate(c,Convert.ToHexString(SHA256.HashData(input)));
    }
    private static void BindTestGuard(SqlConnection connection,string expected)
    {
        if(!Isolated(connection.Database)||!Isolated(expected))throw new InvalidOperationException("Test-only guard cannot target the active database.");
        if(Convert.ToInt32(Scalar(connection,"SELECT CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END;"))==1)
        using(var resource=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery025.sql")??throw new InvalidOperationException("Recovery source missing."))
        using(var reader=new StreamReader(resource))
        {
            var batches=Regex.Split(reader.ReadToEnd(),@"(?im)^GO\s*$");
            foreach(var name in new[]{"CommitSandboxRoutineInvoiceCorrection","ReadSandboxIssueContext"})
            {
                var batch=batches.Single(value=>value.TrimStart().StartsWith("ALTER PROCEDURE dbo."+name,StringComparison.Ordinal));
                Execute(connection,batch); // Explicit 025 deltas applied only to the isolated checkpoint.
            }
            var catalog=batches.Single(value=>value.TrimStart().StartsWith("CREATE PROCEDURE dbo.ListRecoveryReservations",StringComparison.Ordinal));
            Execute(connection,catalog.Replace("CREATE PROCEDURE dbo.ListRecoveryReservations","ALTER PROCEDURE dbo.ListRecoveryReservations",StringComparison.Ordinal));
        }
        Execute(connection,"ALTER PROCEDURE dbo.AssertSandboxLifecycle WITH EXECUTE AS OWNER AS BEGIN SET NOCOUNT ON; IF DB_NAME()<>N'"+expected+"' OR SERVERPROPERTY('InstanceName')<>N'TANDIS_TEST' OR CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport'))<>N'Shared memory' OR XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(N'public',N'Tandis.BaseTextUniqueness.v1',N'Transaction'),N'NoLock')<>N'Exclusive' THROW 52600,N'Isolated test gate required.',1; END;");
        Execute(connection,"ALTER PROCEDURE dbo.OpenSandboxInvoiceOutput @Id bigint,@Exclusive bit=0 WITH EXECUTE AS OWNER AS BEGIN SET NOCOUNT ON; IF @Id<=0 OR @Id IS NULL OR @Exclusive IS NULL OR DB_NAME()<>N'"+expected+"' OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST' OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory' THROW 52600,N'Isolated output scope required.',1; DECLARE @result int,@resource nvarchar(255)=N'Tandis.InvoiceOutput.'+CONVERT(nvarchar(30),@Id),@mode varchar(32)=CASE WHEN @Exclusive=1 THEN 'Exclusive' ELSE 'Shared' END; EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode=@mode,@LockOwner='Session',@DbPrincipal='public',@LockTimeout=5000; IF @result<0 THROW 52604,N'Output lock unavailable; nothing written.',1; END;");
    }
    // Test-only outer adapter. Production SandboxDraftSqlStore's active-database guard is unchanged.
    // Core and the real SQL session/gate/persistence are exercised against an explicitly restricted clone.
    private sealed class IsolatedDraftStorage(string target):IIdempotentSandboxDraftStorage
    {
        public T Atomic<T>(Func<ISandboxDraftTransaction,T> action)
        {
            using var c=Open(target);
            if((string)Scalar(c,"SELECT CONVERT(nvarchar(32),DATABASEPROPERTYEX(DB_NAME(),'UserAccess'));")!="RESTRICTED_USER")throw new InvalidOperationException("Non-issuing fixture required.");
            using var tx=c.BeginTransaction(IsolationLevel.Serializable);var session=new SandboxDraftSqlStore.Session(c,tx);session.Gate(false);
            var result=action(session);session.Flush();tx.Commit();return result;
        }
        public InvoiceDocument SaveOnce(Guid key,string actor,string request,Func<ISandboxDraftTransaction,InvoiceDocument> action)=>Atomic(tx=>
        {
            var session=(SandboxDraftSqlStore.Session)tx;if(session.Replay(key,actor,request) is {} replay)return replay;
            var document=action(tx);session.RecordRequest(key,actor,request,document);return document;
        });
    }
    private sealed class RedirectedConnection(string target):DbConnection
    {
        private readonly SqlConnection inner=new();
        [AllowNull] public override string ConnectionString{get=>inner.ConnectionString;set{if(!Isolated(target))throw new InvalidOperationException("Only isolated adapters allowed.");var b=new SqlConnectionStringBuilder(value){InitialCatalog=target,Pooling=false};if(b.DataSource!=new SqlConnectionStringBuilder(SandboxDraftSqlStore.ConnectionString).DataSource||!b.IntegratedSecurity)throw new InvalidOperationException("Local integrated test connection required.");inner.ConnectionString=b.ConnectionString;}}
        public override string Database=>inner.Database;public override string DataSource=>inner.DataSource;public override string ServerVersion=>inner.ServerVersion;public override ConnectionState State=>inner.State;
        public override void Open()=>inner.Open();public override void Close()=>inner.Close();public override void ChangeDatabase(string name)=>throw new NotSupportedException();protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>inner.BeginTransaction(level);protected override DbCommand CreateDbCommand()=>inner.CreateCommand();protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
    }
}
