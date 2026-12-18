using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

// New offline contracts only. No SQL, real backup, template, working workbook or previous suite executes.
public sealed class ExcelPersistenceWorkflowTests
{
    private static readonly DateTimeOffset At=new(2026,11,18,0,0,0,TimeSpan.Zero);
    private static ExcelPersistentState Initial()=>new(new(0,null,null,null),[new(7,null),new(8,"0000000000123")],[],[],[],[],null);
    [Fact] public void DefaultUsesCoreNormalizationReplayAndRevisionWithoutTouchingInvoicesOrOtherState()
    {
        var memory=new Memory();var app=new ExcelPersistenceApplication(memory,new UnavailableExcelBackup());var key=Guid.NewGuid();
        var saved=app.Execute(key,"TEST\\staff","TaxDefault",0,"۲۷۲۰۰۰۰۰۵۷۷۵۷",At);
        Assert.Equal("2720000057757",memory.State.Settings.TaxIdentifier);Assert.Equal(1,saved.Revision);Assert.Equal(saved,app.Execute(key,"TEST\\staff","TaxDefault",0,"۲۷۲۰۰۰۰۰۵۷۷۵۷",At));Assert.Equal(1,memory.Writes);
        Assert.Throws<ExcelKeyConflictException>(()=>app.Execute(key,"other","TaxDefault",0,"۲۷۲۰۰۰۰۰۵۷۷۵۷",At));
        Assert.Throws<ExcelKeyConflictException>(()=>app.Execute(key,"TEST\\staff","TaxDefault",0,"2720000057757",At));
        Assert.Throws<ExcelStaleException>(()=>app.Execute(Guid.NewGuid(),"TEST\\staff","TaxDefault",0,"2720000057757",At));
        Assert.Null(memory.State.Products[0].Sstid);Assert.Empty(memory.State.History);Assert.Null(memory.State.Settings.WorkbookPath);
    }
    [Fact] public void ProductChangesPreserveNullsUnrelatedValuesAndRollbackWholeBatchOnConflict()
    {
        var m=new Memory();var app=new ExcelPersistenceApplication(m,new UnavailableExcelBackup());
        Assert.Throws<ExcelStaleException>(()=>app.Execute(Guid.NewGuid(),"staff","ProductIdentifiers",0,new ExcelIdentifierChange[]{new(7,null,"2720000057757"),new(8,"stale","2720000057757")},At));
        Assert.Null(m.State.Products[0].Sstid);Assert.Equal(0,m.Writes);Assert.Equal(0,m.State.Settings.Revision);
        app.Execute(Guid.NewGuid(),"staff","ProductIdentifiers",0,new ExcelIdentifierChange[]{new(7,"","۲۷۲۰۰۰۰۰۵۷۷۵۷")},At);
        Assert.Equal("2720000057757",m.State.Products[0].Sstid);Assert.Equal("0000000000123",m.State.Products[1].Sstid);
        Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"staff","ProductIdentifiers",1,new ExcelIdentifierChange[]{new(7,"2720000057757","bad")},At));
    }
    [Fact] public void ImportPlanKeepsCancelledSnapshotAndExactOriginalFingerprintAndAmounts()
    {
        var d=WebExcelWorkflowTests.Document();d.Description="شرح آزمایشی معتبر";d.Status=InvoiceStatus.Cancelled;var plan=ExcelImportPlanning.Prepare(WebExcelWorkflowTests.LegacyFixture(d),"DEMO.xlsx",false);var row=Assert.Single(plan.Rows);
        Assert.Equal("1010",row.NumberKey);Assert.Equal("1010",row.InvoiceNumberOriginal);Assert.Equal("باطل شده",row.Status);Assert.Equal(1000000,row.Net);Assert.Equal(100000,row.Tax);Assert.Equal(1100000,row.Total);Assert.Null(row.Detail);
        Assert.Contains("=SUM(A1:A2)",JsonSerializer.Deserialize<string[]>(row.RawCellsJson)![3]);
        Assert.Equal(64,row.Fingerprint.Length);Assert.Equal(64,plan.SourceSha256.Length);
        var app=new ExcelPersistenceApplication(new Memory(),new UnavailableExcelBackup());Assert.Throws<InvalidOperationException>(()=>app.Execute(Guid.NewGuid(),"staff","Import",0,plan,At));
    }
    [Fact] public void ImportRejectsInvalidSourceWithOriginalFieldLocation()
    {
        var invalid=WebExcelWorkflowTests.Document();var error=Assert.Throws<DataValidationException>(()=>ExcelImportPlanning.Prepare(WebExcelWorkflowTests.LegacyFixture(invalid),"DEMO.xlsx",false));
        Assert.Contains("G",error.Message);Assert.Contains("شرح صورتحساب لازم است",error.Message);
    }
    [Fact] public void UnavailableRealBackupAndTamperedPreviewNeverReachCommit()
    {
        var m=new Memory();var app=new ExcelPersistenceApplication(m,new UnavailableExcelBackup());var d=WebExcelWorkflowTests.Document();d.Description="شرح آزمایشی معتبر";var plan=ExcelImportPlanning.Prepare(WebExcelWorkflowTests.LegacyFixture(d),"DEMO.xlsx",false);
        Assert.Throws<InvalidOperationException>(()=>app.Execute(Guid.NewGuid(),"staff","Import",0,plan,At));Assert.Equal(0,m.Writes);
        Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"staff","Import",0,plan with{Digest=new string('0',64)},At));
        Assert.Throws<InvalidOperationException>(()=>new ProtectedExcelBackup("unavailable",false).Verify(m.State,"Import"));Assert.Equal(0,m.Writes);
    }
    [Fact] public void ApprovedTemplateUnavailableFailsBeforeReadingOrSubstitutingAnything()
        =>Assert.Throws<InvalidOperationException>(()=>new ApprovedInvoiceTemplate("",false).Export(WebExcelWorkflowTests.Document()));
    [Fact] public void RestoreAttestationCannotTargetSandboxAliasesOrBeSelfApproved()
    {
        var receipt=new ExcelBackupReceipt(Guid.NewGuid(),"Import","state","manifest.json","manifestHash","backupHash",At.ToString("O"),"operator");
        var manifest=new ExcelRestoreManifest("local:TANDIS_TEST/TandisWeb_Sandbox","Import","state","backup.bak","backupHash","tandisweb_sandbox",At,"operator",true);
        Assert.Throws<InvalidOperationException>(()=>ExcelRestoreProofRules.Validate(manifest,receipt,"state","runner",At));
        manifest=manifest with{RestoreDatabase="TandisWeb_RestoreCheck_OfflineContract"};
        Assert.Throws<InvalidOperationException>(()=>ExcelRestoreProofRules.Validate(manifest,receipt,"state","operator",At));
        Assert.Throws<InvalidOperationException>(()=>ExcelRestoreProofRules.Validate(manifest with{CheckDbPassed=false},receipt,"state","runner",At));
    }
    [Fact] public void ManualTaxStatusCannotRemoveCancellationOrAcceptAnUnconfirmedChange()
    {
        var m=new Memory();var app=new ExcelPersistenceApplication(m,new UnavailableExcelBackup());
        Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"staff","TaxStatus",0,new ExcelTaxStatusChange("Historical",1,"باطل شده","اعلام شده",false),At));
        var d=WebExcelWorkflowTests.Document();d.Description="شرح معتبر";d.Status=InvoiceStatus.Cancelled;var r=ExcelImportPlanning.Prepare(WebExcelWorkflowTests.LegacyFixture(d),"DEMO.xlsx",false).Rows[0];
        m.State=m.State with{History=[new(1,1,r.SourceRow,r.NumberKey,r.Fingerprint,r.Year,r.Period,r.InvoiceNumberOriginal,r.Customer,r.Status,r.Contract,r.Description,r.DateText,r.Net,r.Tax,r.Total,r.Rate,r.RawCellsJson)],Reporting=[new("Historical",1,"اعلام شده",1,0)]};
        Assert.True(ExcelImportPlanning.Stored(m.State).Rows[0].Cancelled);
        Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"staff","TaxStatus",0,new ExcelTaxStatusChange("Historical",1,"اعلام شده","اعلام نشده",true),At));Assert.Equal(0,m.Writes);Assert.Equal("باطل شده",m.State.History[0].Status);
    }
    [Fact] public void ConnectionReplayDoesNotCreateAnotherFileAndDoesNotRetargetPendingJobs()
    {
        var m=new Memory();var files=new Artifacts();var service=new ExcelSynchronizationApplication(m,files,new Source());var key=Guid.NewGuid();
        var result=service.Connect(key,"staff",0,[1,2,3],At);Assert.Equal(result,service.Connect(key,"staff",0,[1,2,3],At));Assert.Equal(1,files.Connections);Assert.Equal(1,m.Writes);
        m.State=m.State with{Jobs=[files.Job()]};Assert.Throws<DataValidationException>(()=>service.Connect(Guid.NewGuid(),"staff",1,[2],At));Assert.Equal(1,files.Connections);
    }
    [Fact] public void CancelledUnpreparedQueueDoesNotPermanentlyBlockConnectingAnotherWorkbook()
    {
        var m=new Memory();var files=new Artifacts();var old=files.Job() with{WorkbookPath="old.xlsx",CurrentStatus="Cancelled",OutputHash=null,BaseHash=null,TemporaryPath=null,BackupPath=null,RetiredPath=null};m.State=m.State with{Jobs=[old]};
        var service=new ExcelSynchronizationApplication(m,files,new Source());service.Connect(Guid.NewGuid(),"staff",0,[1,2,3],At);
        Assert.Equal("work.xlsx",m.State.Settings.WorkbookPath);Assert.Equal("old.xlsx",m.State.Jobs[0].WorkbookPath);Assert.Equal("Cancelled",m.State.Jobs[0].CurrentStatus);Assert.Equal(1,files.Connections);
    }
    [Fact] public void PreparedSqlCommitFailureNeverPublishesAndDisposesArtifacts()
    {
        var m=new Memory{FailCommit=true};var files=new Artifacts();var service=new ExcelSynchronizationApplication(m,files,new Source());
        Assert.Throws<IOException>(()=>service.Synchronize(Guid.NewGuid(),"staff",0,new(1,9007199254740993),false,At));
        Assert.False(files.Published);Assert.True(files.Disposed);Assert.Empty(m.State.Jobs);Assert.Equal(0,m.Writes);
    }
    [Fact] public void FailureAfterDurablePrepareRequiresExplicitRecoveryAndPreservesJournal()
    {
        var m=new Memory();var source=new Source();var files=new Artifacts{PublishFailure=true,LeaseHeld=()=>source.Held};var service=new ExcelSynchronizationApplication(m,files,source);
        Assert.Throws<IOException>(()=>service.Synchronize(Guid.NewGuid(),"staff",0,new(1,9007199254740993),false,At));
        Assert.Single(m.State.Jobs);Assert.NotNull(m.State.Jobs[0].OutputHash);Assert.Equal(1,m.State.Settings.Revision);Assert.Equal(1,m.Writes);
        Assert.Throws<DataValidationException>(()=>service.Synchronize(Guid.NewGuid(),"staff",1,new(1,9007199254740993),false,At));Assert.False(files.Published);
        var key=Guid.NewGuid();var result=service.Synchronize(key,"staff",1,new(1,9007199254740993),true,At);
        Assert.True(files.Published);Assert.Equal("Completed",m.State.Jobs[0].Status);Assert.Equal(2,result.Revision);Assert.Equal(1,files.Recoveries);Assert.Equal(2,m.Writes);
        Assert.Equal(result,service.Synchronize(key,"staff",1,new(1,9007199254740993),true,At));Assert.Equal(1,files.Recoveries);Assert.False(source.Held);
    }
    [Theory] [InlineData(false,false)] [InlineData(true,false)]
    public async Task DisabledWritesOrAnonymousIdentityCannotReachStorage(bool signed,bool writes)
    {
        var c=new DefaultHttpContext();if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"staff")],"Windows"));
        var m=new Memory();var result=await SandboxExcelPersistenceApi.JsonWrite(c,new Auth(signed),new(m,new UnavailableExcelBackup()),new(false,writes,false,false,false,"",false,"",""),"TaxDefault");
        Assert.Equal(signed?503:403,((IStatusCodeHttpResult)result).StatusCode);Assert.Equal(0,m.Reads);Assert.Equal(0,m.Writes);
    }
    [Theory]
    [InlineData(true,true,false,503)]
    [InlineData(true,false,true,400)]
    [InlineData(false,true,true,403)]
    public async Task TaxStatusGateIsIndependentOfExcelSettingsAndPrecedesStorage(bool signed,bool excel,bool tax,int expected)
    {
        var c=new DefaultHttpContext();if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"staff")],"Windows"));
        c.Request.Body=new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"revision":"0","change":{"kind":"Application","id":"77","original":"","status":"اعلام شده","confirmed":false}}"""));
        var m=new Memory();var result=await SandboxExcelPersistenceApi.TaxStatusAsync(c,new Auth(signed),new(m,new UnavailableExcelBackup()),new(true,excel,false,false,false,"",false,"","",TaxStatusWrites:tax));
        Assert.Equal(expected,((IStatusCodeHttpResult)result).StatusCode);Assert.Equal(0,m.Reads);Assert.Equal(0,m.Writes);
        Assert.False(new ExcelPersistenceOptions(true,true,false,false,false,"",false,"","").TaxStatusWrites);
    }
    [Fact] public void MigrationIsAdditiveNarrowAndPermanentlyReservesCancelledImportNumbers()
    {
        var root=Directory.GetCurrentDirectory();while(!File.Exists(Path.Combine(root,"AGENTS.md")))root=Directory.GetParent(root)!.FullName;
        var sql=File.ReadAllText(Path.Combine(root,"src/TandisInvoice.SqlServer/Migrations/016_ExcelManagement.sql"));
        Assert.DoesNotContain("ALTER PROCEDURE dbo.CommitSandboxIssue",sql);Assert.DoesNotContain("DELETE FROM dbo.Invoices",sql);Assert.DoesNotContain("DELETE FROM dbo.SandboxInvoiceNumbers",sql);
        Assert.Contains("INSERT dbo.SandboxInvoiceNumbers(Number,InvoiceId) VALUES(@number,NULL)",sql);Assert.Contains("CONVERT(varbinary(max),COALESCE(p.Sstid,N''))",sql);Assert.Contains("OutputHash IS NOT NULL AND BaseHash IS NOT NULL",sql);
        Assert.Contains("BeforeJson",sql);Assert.Contains("Purpose='Import' AND StateHash=",sql);Assert.Contains("ReadSandboxExcelContext @Digest=1",sql);Assert.Contains("CommitSandboxIssueWithExcel",sql);Assert.Contains("Invoices_ExcelRecoveryGuard",sql);
        Assert.DoesNotContain("GRANT INSERT ON",sql);Assert.DoesNotContain("GRANT SELECT ON",sql);Assert.DoesNotContain("GRANT UPDATE ON",sql);
    }
    private sealed class Auth(bool pass):IAuthorizationService
    {public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,string p)=>Task.FromResult(pass?AuthorizationResult.Success():AuthorizationResult.Failed());public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,IEnumerable<IAuthorizationRequirement> p)=>Task.FromResult(pass?AuthorizationResult.Success():AuthorizationResult.Failed());}
    private sealed class Memory:IExcelPersistence,IExcelTransaction
    {
        public ExcelPersistentState State=Initial();public int Reads,Writes;public bool FailCommit;
        private Dictionary<Guid,(string Actor,string Payload,ExcelOutcome Response)> requests=[];
        public T Atomic<T>(Func<IExcelTransaction,T> action){var before=State;var count=Writes;var keys=new Dictionary<Guid,(string,string,ExcelOutcome)>(requests);try{return action(this);}catch{State=before;Writes=count;requests=keys;throw;}}
        public ExcelPersistentState Read(bool digest=false){Reads++;return State;}
        public ExcelOutcome? Replay(Guid k,string actor,string payload){if(!requests.TryGetValue(k,out var r))return null;if(r.Actor!=actor||r.Payload!=payload)throw new ExcelKeyConflictException();return r.Response;}
        public ExcelOutcome Commit(Guid k,string actor,string payload,ExcelMutation m,DateTimeOffset at)
        {
            if(FailCommit)throw new IOException("synthetic rollback before publication");if(m.OriginalRevision!=State.Settings.Revision)throw new ExcelStaleException();
            if(m.Kind=="TaxDefault")State=State with{Settings=State.Settings with{TaxIdentifier=m.Data.GetProperty("Value").GetString()}};
            if(m.Kind=="ProductIdentifiers")foreach(var item in m.Data.GetProperty("Items").EnumerateArray())
            {var id=long.Parse(item.GetProperty("Id").GetString()!);var old=State.Products.Single(p=>p.Id==id);if((old.Sstid??"")!=(item.GetProperty("Original").GetString()??""))throw new ExcelStaleException();State=State with{Products=State.Products.Select(p=>p.Id==id?p with{Sstid=item.GetProperty("Value").GetString()}:p).ToArray()};}
            if(m.Kind=="Connect"){var c=m.Data.Deserialize<ExcelConnectionChange>(DraftStorageJson.Options)!;State=State with{Settings=State.Settings with{WorkbookPath=c.WorkbookPath,WorkbookHash=c.WorkbookHash}};}
            if(m.Kind=="SyncPrepare"){var job=m.Data.Deserialize<ExcelSyncRecord>(DraftStorageJson.Options)!;State=State with{Jobs=[job]};}
            if(m.Kind=="SyncComplete"){var job=m.Data.Deserialize<ExcelSyncRecord>(DraftStorageJson.Options)!;State=State with{Jobs=[job with{Status="Completed"}],Settings=State.Settings with{WorkbookHash=job.OutputHash}};}
            Writes++;State=State with{Settings=State.Settings with{Revision=State.Settings.Revision+1}};var result=new ExcelOutcome(State.Settings.Revision,0,0,0,"saved");requests.Add(k,(actor,payload,result));return result;
        }
    }
    private sealed class Source:IWebExcelSource
    {public bool Held;public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action){Held=true;try{return action(new([WebExcelWorkflowTests.Document()],new Dictionary<long,string>()));}finally{Held=false;}}}
    private sealed class Artifacts:IExcelTestArtifacts
    {
        public bool Available=>true;public bool PublishFailure,Published,Disposed;public int Connections,Recoveries;public Func<bool>? LeaseHeld;
        public IDisposable Lock()=>new ActionLease(()=>{});public IDisposable VerifyConnection(ExcelPreference s)=>new ActionLease(()=>{});
        public ExcelConnectionChange Connect(byte[] bytes){Connections++;return new("work.xlsx",new string('A',64),[1010]);}
        public ExcelSyncRecord Job(){var d=WebExcelWorkflowTests.Document();var json=DraftStorageJson.Encode(d);return new(d.Id,d.Revision,InvoiceLifecycleRules.Hash(json),json,"work.xlsx","Pending","",At.ToString("O"),new string('A',64),new string('B',64),"stage.xlsx","backup.xlsx","retired.xlsx");}
        public IExcelPreparedPublication Prepare(ExcelPreference s,TandisInvoice.Core.Invoicing.InvoiceDocument d,DateTimeOffset at)=>new Prepared(this);
        public void Recover(ExcelSyncRecord job){if(LeaseHeld?.Invoke()==false)throw new Exception("Recovery without output lease");Recoveries++;Published=true;}
        public void VerifyCompleted(ExcelSyncRecord job,string hash){}
        private sealed class Prepared(Artifacts files):IExcelPreparedPublication{public ExcelSyncRecord Job=>files.Job();public void Publish(){if(files.LeaseHeld?.Invoke()==false)throw new Exception("Publish without output lease");if(files.PublishFailure)throw new IOException("synthetic crash after durable prepare");files.Published=true;}public void Dispose()=>files.Disposed=true;}
    }
    private sealed class ActionLease(Action action):IDisposable{public void Dispose()=>action();}
}
