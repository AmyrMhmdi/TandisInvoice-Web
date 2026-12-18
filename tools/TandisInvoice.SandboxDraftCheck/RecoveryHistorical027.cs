using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

// Compiled preparation only; requires an explicit --execute-isolated-027 operator command.
// Never uses PrepareRecoveryCandidate, the live channel or an active-database connection.
internal static partial class RecoveryRehearsal
{
    private static HashSet<string>? historical027Targets;
    private static readonly List<string> historical027Connections=[];
    private static void Historical027Target(string name)
    {
        if(historical027Targets is null)return; // Existing unrelated rehearsal modes retain their behavior.
        if(!historical027Targets.Contains(name)||name!="master"&&!Isolated(name))throw new InvalidOperationException("027 exact disposable database allowlist rejected a connection.");
        historical027Connections.Add(name);
    }
    public static int RunHistorical027(string backup,string expectedHash,string proofRoot,string sqlService)
    {
        var errors=new List<string>();var passed=false;
        try
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            using var who=WindowsIdentity.GetCurrent();
            if(!who.IsAuthenticated||who.Name.EndsWith(@"\TandisSandboxRunner",StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Independent operator required.");
            root=Path.GetFullPath(proofRoot);service=sqlService;new SqlBackupPlan("Import",root,service).Validate();
            if(!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(root),"^Recovery027_[0-9a-f]{32}$")||Directory.EnumerateFileSystemEntries(root).Any())throw new InvalidOperationException("Separate pre-provisioned empty Recovery027_<guid> proof directory required.");
            var input=Path.GetFullPath(backup);
            foreach(var path in new[]{root,input})
            {
                if(path.Contains("TandisInvoice-BackupChannel",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Live channel path refused.");
                for(var item=new FileInfo(path) as FileSystemInfo;item is not null;item=item is DirectoryInfo d?d.Parent:new FileInfo(item.FullName).Directory)
                    if((item.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Redirected rehearsal paths refused.");
            }
            var sqlSid=((SecurityIdentifier)new NTAccount(service).Translate(typeof(SecurityIdentifier))).Value;
            SqlSandboxBackup.CheckProtectedAcl(root,who.User!.Value,sqlSid,true);
            SqlSandboxBackup.CheckProtectedAcl(input,who.User.Value,sqlSid,false);
            using var original=File.Open(input,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(!System.Text.RegularExpressions.Regex.IsMatch(expectedHash,"^[A-Fa-f0-9]{64}$")||Convert.ToHexString(SHA256.HashData(original))!=expectedHash.ToUpperInvariant())throw new InvalidDataException("Retained isolated backup hash mismatch.");
            historical027Targets=new(StringComparer.Ordinal){"master"};checks.Clear();databases.Clear();historical027Connections.Clear();
            Stage("isolated backup origin and restore");
            using(var master=Open("master"))using(var q=Command(master,"RESTORE HEADERONLY FROM DISK=@file WITH FILE=1;",("@file",input)))using(var header=q.ExecuteReader())
                Check(header.Read()&&Isolated((string)header["DatabaseName"]),"input backup originated from an isolated database, not the active database");
            var initial=RestoreClone(input);var source=initial.Database;
            using(var c=Open(source))
            {
                Execute(c,"ALTER DATABASE "+Quote(source)+" SET READ_WRITE WITH NO_WAIT;");BindTestGuard(c,source);
                Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers WHERE Number BETWEEN 3000 AND 5199;"))==0,"fixture historical interval is unoccupied");
                Check(Convert.ToInt64(Scalar(c,"SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;"))<3000,"fixture supports the explicit numbering scenario");
            }
            // Backup predates027 AND the import; candidate upgrade is exercised during both recoveries.
            var preImport=BackupClone(source);
            using(var c=Open(source))
            {
                var before=DataFingerprint(c);var permissions=Permissions027(c);
                // Outer SQL transaction retains027's inner COMMIT until all preservation checks pass.
                Execute(c,"BEGIN TRANSACTION;");
                try{SqlSandboxBackup.InstallHistoricalRecoveryPolicy(c);Check(DataFingerprint(c)==before&&Permissions027(c)==permissions,"027 preserves every existing row and permission before commit");Execute(c,"COMMIT;");}
                catch{Execute(c,"IF XACT_STATE()<>0 ROLLBACK;");throw;}
                SqlSandboxBackup.InstallHistoricalRecoveryPolicy(c);
                Check(DataFingerprint(c)==before&&Permissions027(c)==permissions,"027 healthy re-entry preserves data and permissions");
            }
            var factory=new Func<DbConnection>(()=>new Historical027Connection(source));
            var store=new SandboxExcelPersistence(factory,true);var proof=new Historical027Proof(source,store,who.Name);
            var application=new ExcelPersistenceApplication(store,proof,true);
            var planA=Workbook027("A");var planB=Workbook027("B");
            ExcelOutcome Import(ExcelImportPlan plan)
            {
                proof.Prepare();var revision=store.Atomic(t=>t.Read()).Settings.Revision;
                return application.Execute(Guid.NewGuid(),who.Name,"Import",revision,plan,DateTimeOffset.UtcNow);
            }
            Check(Import(planA).Imported==2200,"first historical import persists2200 rows through the existing atomic import path");
            var drafts=new IsolatedDraftStorage(source);long templateId;
            using(var c=Open(source))templateId=Convert.ToInt64(Scalar(c,"SELECT TOP(1) Id FROM dbo.Invoices WHERE Status=N'Issued' AND ItemCount>0 AND ReplacesInvoiceId IS NULL ORDER BY Id DESC;"));
            var template=drafts.Atomic(t=>t.Read(templateId)!.Document);var issue=new SandboxIssueApplication(new SandboxIssueSqlStore(factory,true));
            var finalized=new List<long>();
            for(var i=0;i<2;i++)
            {
                var at=DateTimeOffset.UtcNow;
                var saved=new SandboxDraftSaveApplication(drafts).SaveDraft(Guid.NewGuid(),template with{Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=null,CancelledAt=null,CancellationReason="",CancelledBy="",ReplacesInvoiceId=null,ReplacesInvoice=null,Replacements=[],ExcelSync=null,RequiresRevisedOutput=false},who.Name,at);
                var preview=issue.Preview(saved.Id,saved.Revision,who.Name);
                var issued=issue.Issue(Guid.NewGuid(),new(saved.Id,saved.Revision,preview.InvoiceNumber!),who.Name,at);
                finalized.Add(long.Parse(issued.InvoiceNumber!,CultureInfo.InvariantCulture));
            }
            Recover027(source,preImport);
            using(var c=Open(source))
            {
                Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.HistoricalInvoiceSummaries WHERE Number BETWEEN 3000 AND 5199;"))==0,"pre-import restore loses the imported historical rows");
                Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.SandboxInvoiceNumbers WHERE Number BETWEEN 3000 AND 5199;"))==0,"lost historical-only reservations are not retained");
                Check(Convert.ToInt64(Scalar(c,"SELECT NextInvoiceNumber FROM dbo.CompanySettings WHERE Id=1;"))==finalized.Max()+1,"next number follows finalized invoices, not discarded history");
                foreach(var number in finalized)Check(Convert.ToInt32(Scalar(c,"SELECT COUNT(*) FROM dbo.RecoveryReservations WHERE Number=@n AND Kind='Missing';",("@n",number)))==1,"missing finalized number remains reserved");
            }
            Check(Import(planA).Imported==2200,"same workbook reimports after recovery");
            var duplicate=Import(planA);Check(duplicate.Imported==0&&duplicate.Skipped==2200,"identical repeat skips all2200 rows");
            Recover027(source,preImport);
            Check(planA.SourceSha256!=planB.SourceSha256&&Import(planB).Imported==2200,"different valid workbook reimports after recovery");
            var conflict=Workbook027("conflict",finalized[0]);proof.Prepare();
            string fingerprint;using(var c=Open(source))fingerprint=DataFingerprint(c);
            try{application.Execute(Guid.NewGuid(),who.Name,"Import",store.Atomic(t=>t.Read()).Settings.Revision,conflict,DateTimeOffset.UtcNow);throw new InvalidOperationException("Finalized overlap accepted.");}
            catch(DataValidationException){using var c=Open(source);Check(DataFingerprint(c)==fingerprint,"finalized overlap rejects the entire import without changing rows, audits, IDs or counter");}
            Check(historical027Connections.All(n=>n=="master"||historical027Targets.Contains(n)&&Isolated(n)),"all connections remained on the exact disposable allowlist");passed=true;
        }
        catch(Exception e){errors.Add(e.ToString());Console.Error.WriteLine("BLOCKED "+stage+" "+e.GetType().Name);}
        finally
        {
            if(historical027Targets is not null)
            {
                foreach(var name in historical027Targets.Where(Isolated).ToArray())
                {
                    try{using var master=Open("master");if(Convert.ToInt32(Scalar(master,"SELECT COALESCE(DB_ID(@name),0);",("@name",name)))>0)Execute(master,"ALTER DATABASE "+Quote(name)+" SET READ_ONLY WITH NO_WAIT;");}
                    catch(Exception e){errors.Add("Readonly retention: "+e.GetType().Name);passed=false;}
                }
                File.WriteAllText(Path.Combine(root,"Rehearsal027.json"),JsonSerializer.Serialize(new{passed,checks,databases=historical027Targets.Where(Isolated).ToArray(),connections=historical027Connections,errors,activeDatabaseAccessed=false,liveChannelAccessed=false},new JsonSerializerOptions{WriteIndented=true}));
            }
            historical027Targets=null;
        }
        return passed?0:1;
    }
    private static string Permissions027(SqlConnection c)=>Hash((string)Scalar(c,"SELECT (SELECT class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type,state FROM sys.database_permissions ORDER BY class,major_id,minor_id,grantee_principal_id,grantor_principal_id,type FOR JSON PATH,INCLUDE_NULL_VALUES);"));
    private static void Recover027(string source,string backup)
    {
        Stage("isolated pre-import recovery");var candidate=RestoreClone(backup);
        using(var current=Open(source))using(var restored=Open(candidate.Database))SqlSandboxBackup.EnsureCandidateRecoverySchema(current,restored,candidate.Database);
        using(var c=Open(candidate.Database))candidate=SqlSandboxBackup.InspectRehearsalCandidate(c,candidate.BackupSha256);
        var operation=Guid.NewGuid();var rollback="TandisWeb_RestoreCheck_"+operation.ToString("N");historical027Targets!.Add(rollback);
        // Supply the operation ID to the existing native switch, so its rollback name is allowlisted BEFORE SQL.
        // Its live=false/source-pattern/operator/protected-root/identity/NO_WAIT guards are unchanged.
        var method=typeof(SqlSandboxBackup).GetMethod("SwitchRecovery",BindingFlags.Instance|BindingFlags.NonPublic)??throw new MissingMethodException();
        var op=new SqlSandboxBackup(()=>new Historical027Connection());
        RecoverySwitchResult result;
        try{result=(RecoverySwitchResult)method.Invoke(op,[source,candidate,root,service,false,operation,(Action<string>)(s=>Stage(s)),null])!;}
        catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        Check(result.Reconciled&&!result.RolledBack,"existing native isolated switch completes with reconciled numbering");
        using var c2=Open(source);Execute(c2,"ALTER DATABASE "+Quote(source)+" SET READ_WRITE WITH NO_WAIT;");
    }
    private sealed class Historical027Proof(string source,SandboxExcelPersistence store,string actor):IExcelBackupPrerequisite
    {
        private ExcelBackupReceipt? receipt;
        private string? backupFile;
        public void Prepare()
        {
            var state=store.Atomic(t=>t.Read(true));
            var backup=BackupClone(source);var restored=RestoreClone(backup);
            using(var c=Open(restored.Database)){SqlSandboxBackup.CheckRecoveryCandidate(c);using var original=Open(source);Check(DataFingerprint(c)==DataFingerprint(original),"real independent import backup restore and integrity match");}
            var at=DateTimeOffset.UtcNow;var id=Guid.NewGuid();backupFile=backup;
            string hash;using(var input=File.OpenRead(backup))hash=Convert.ToHexString(SHA256.HashData(input));
            var name="ImportProof027-"+id.ToString("N")+".json";
            var manifest=JsonSerializer.Serialize(new{scope="isolated:TANDIS_TEST/"+source,purpose="Import",state.StateHash,backupSha256=hash,restoredDatabase=restored.Database,checkDbPassed=true,verifiedAt=at,verifiedBy=actor});
            File.WriteAllText(Path.Combine(root,name),manifest,new UTF8Encoding(false));
            var manifestHash=Hash(manifest);receipt=new(id,"Import",state.StateHash!,name,manifestHash,hash,InvoiceLifecycleRules.Utc(at),actor);
            using var db=Open(source);
            Execute(db,"INSERT dbo.SandboxExcelCheckpoints(ReceiptId,Purpose,StateHash,ManifestName,ManifestHash,BackupHash,VerifiedAt,VerifiedBy) VALUES(@id,'Import',@state,@name,@manifest,@backup,@at,@by);",("@id",id),("@state",state.StateHash!),("@name",name),("@manifest",manifestHash),("@backup",hash),("@at",receipt.VerifiedAt),("@by",actor));
        }
        public ExcelBackupReceipt Verify(ExcelPersistentState state,string purpose)
        {
            if(receipt is null||purpose!="Import"||state.StateHash!=receipt.StateHash||!state.Receipts.Any(r=>r==receipt))throw new InvalidOperationException("Matching real isolated backup proof required.");
            if(Hash(File.ReadAllText(Path.Combine(root,receipt.ManifestName)))!=receipt.ManifestHash)throw new InvalidDataException("Manifest changed.");
            using var input=File.OpenRead(backupFile!);if(Convert.ToHexString(SHA256.HashData(input))!=receipt.BackupHash)throw new InvalidDataException("Backup changed.");
            return receipt;
        }
    }
    private static ExcelImportPlan Workbook027(string tag,long? overlap=null)
    {
        using var bytes=new MemoryStream();using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
        {
            void Text(string part,string value){using var w=new StreamWriter(zip.CreateEntry(part).Open(),new UTF8Encoding(false));w.Write(value);}
            Text("xl/workbook.xml","<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"فاکتور کل\" r:id=\"s\"/></sheets></workbook>");
            Text("xl/_rels/workbook.xml.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"s\" Target=\"worksheets/s.xml\"/></Relationships>");
            using var part=zip.CreateEntry("xl/worksheets/s.xml").Open();using var xml=XmlWriter.Create(part,new(){Encoding=new UTF8Encoding(false)});
            xml.WriteStartElement("worksheet","http://schemas.openxmlformats.org/spreadsheetml/2006/main");xml.WriteStartElement("sheetData");
            void Row(int number,IEnumerable<string> values){xml.WriteStartElement("row");xml.WriteAttributeString("r",number.ToString(CultureInfo.InvariantCulture));var column=0;foreach(var value in values){xml.WriteStartElement("c");xml.WriteAttributeString("r",((char)('A'+column++)).ToString()+number.ToString(CultureInfo.InvariantCulture));xml.WriteAttributeString("t","inlineStr");xml.WriteStartElement("is");xml.WriteElementString("t",value);xml.WriteEndElement();xml.WriteEndElement();}xml.WriteEndElement();}
            Row(1,HistoricalSummaryReader.ExpectedHeaders);
            for(var i=0;i<2200;i++)Row(i+2,["1405","سوم",(i==0&&overlap.HasValue?overlap.Value:3000+i).ToString(CultureInfo.InvariantCulture),"خریدار مصنوعی","اعلام نشده","009","شرح مصنوعی "+tag,"1405/08/28","1000","100","1100","0.1"]);
            xml.WriteEndElement();xml.WriteEndElement();
        }
        return ExcelImportPlanning.Prepare(bytes.ToArray(),"synthetic027-"+tag+".xlsx",false);
    }
    private sealed class Historical027Connection(string? applicationTarget=null):DbConnection
    {
        private readonly SqlConnection inner=new();
        [AllowNull] public override string ConnectionString
        {
            get=>inner.ConnectionString;
            set{
                var b=new SqlConnectionStringBuilder(value);var expected=new SqlConnectionStringBuilder(SandboxDraftSqlStore.ConnectionString);
                if(b.DataSource!=expected.DataSource||!b.IntegratedSecurity)throw new InvalidOperationException("Local integrated rehearsal identity required.");
                if(applicationTarget is not null){Historical027Target(applicationTarget);b.InitialCatalog=applicationTarget;}
                Historical027Target(b.InitialCatalog);b.Pooling=false;inner.ConnectionString=b.ConnectionString;
            }
        }
        public override void Open(){Historical027Target(inner.Database);inner.Open();if(inner.Database!="master")Historical027Target(inner.Database);}
        public override string Database=>inner.Database;public override string DataSource=>inner.DataSource;public override string ServerVersion=>inner.ServerVersion;public override ConnectionState State=>inner.State;
        public override void Close()=>inner.Close();public override void ChangeDatabase(string name)=>throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>inner.BeginTransaction(level);protected override DbCommand CreateDbCommand()=>inner.CreateCommand();
        protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
    }
}
