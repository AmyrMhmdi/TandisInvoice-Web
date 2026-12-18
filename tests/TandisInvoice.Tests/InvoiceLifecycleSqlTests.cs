using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

namespace TandisInvoice.Tests;

public sealed class InvoiceLifecycleSqlTests
{
    [Fact] public void RoutineCorrectionSqlPreservesReviewedValidatorExceptExplicitRecoveryAndJsonChanges()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"src","TandisInvoice.SqlServer")))root=root.Parent;
        Assert.NotNull(root);var path=Path.Combine(root!.FullName,"src","TandisInvoice.SqlServer","Migrations");
        var old=File.ReadAllText(Path.Combine(path,"014_InvoiceLifecycle.sql")).Replace("\r\n","\n");
        var sql=File.ReadAllText(Path.Combine(path,"017_RoutineInvoiceCorrection.sql")).Replace("\r\n","\n");
        string Body(string value,string name){var start=value.IndexOf("CREATE PROCEDURE dbo."+name+"\n",StringComparison.Ordinal);Assert.True(start>=0);return value[start..value.IndexOf("\nGO",start,StringComparison.Ordinal)];}
        var expected=Body(old,"CommitSandboxInvoiceLifecycle");var actual=Body(sql,"CommitSandboxRoutineInvoiceCorrection");
        actual=actual.Replace("CREATE PROCEDURE dbo.CommitSandboxRoutineInvoiceCorrection\n","CREATE PROCEDURE dbo.CommitSandboxInvoiceLifecycle\n");
        actual=actual.Replace("  EXEC dbo.AssertSandboxLifecycle;\n  IF ISNULL(JSON_VALUE(@Archive,'$.Action'),N'')<>N'InvoiceCorrected' OR @ParentAfter IS NOT NULL\n   THROW 52601,N'Only same-ID routine correction is allowed.',1;","  EXEC dbo.AssertSandboxLifecycle;");
        var from=expected.IndexOf("   DECLARE @resource nvarchar(255)=N'Tandis.InvoiceOutput.'",StringComparison.Ordinal);
        const string finish="    THROW 52604,N'Verified isolated-restore checkpoint and exclusive output lock required.',1;";
        var to=expected.IndexOf(finish,from,StringComparison.Ordinal)+finish.Length;
        var replacementStart=actual.IndexOf("   -- Routine recovery is the full immutable before/after event and audit",StringComparison.Ordinal);
        const string replacementEnd="    THROW 52604,N'Routine correction must not claim a backup attestation.',1;";
        var replacementStop=actual.IndexOf(replacementEnd,replacementStart,StringComparison.Ordinal)+replacementEnd.Length;
        Assert.True(from>=0&&to>from&&replacementStart>=0&&replacementStop>replacementStart);
        actual=actual[..replacementStart]+expected[from..to]+actual[replacementStop..];
        foreach(var v in new[]{"@Payload","@Before","@After","@Archive"})
            actual=actual.Replace($"(CASE WHEN {v} IS NULL THEN NULL WHEN ISJSON({v})=1 AND UNICODE(LEFT(LTRIM(REPLACE(REPLACE(REPLACE({v},NCHAR(9),N' '),NCHAR(10),N' '),NCHAR(13),N' ')),1))=123 THEN 1 ELSE 0 END)",$"ISJSON({v},OBJECT)");
        Assert.Equal(expected,actual); // All row/schema, identity, hash-chain and DML guards survive byte-for-byte.
        Assert.Contains("LAG(ArchiveHash)",sql);Assert.Contains("XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        Assert.Contains("APPLOCK_MODE(N'public',@resource,N'Session')",sql);Assert.Contains("N'Exclusive'",sql);
        Assert.Contains("GRANT EXECUTE ON OBJECT::dbo.CommitSandboxRoutineInvoiceCorrection TO TandisSandboxDraftApplication",sql);
        Assert.DoesNotContain("CREATE OR ALTER",sql);Assert.DoesNotContain("GRANT INSERT",sql);
        Assert.DoesNotContain("ISJSON(@Payload,OBJECT)",sql);Assert.DoesNotContain("ISJSON(@Before,OBJECT)",sql);
        foreach(var table in new[]{"CompanySettings","SandboxInvoiceNumbers","InvoiceReportingStates","Customers","BankAccounts"})
            foreach(var verb in new[]{"UPDATE dbo.","DELETE dbo.","INSERT dbo."})Assert.DoesNotContain(verb+table,sql);
    }
    [Fact] public void RoutineCorrectionAdapterUsesDedicatedProcedureOnlyForCorrectionsAndKeepsOutputSession()
    {
        var c=new Connection();var gate=new SandboxInvoiceOutputGate(()=>c,true);
        var store=new SandboxInvoiceLifecycleStore(()=>throw new Exception("fresh connection forbidden"),true,gate,true);
        Assert.True(store.AtomicCorrectionAvailable);
        using(store.AcquireCorrectionGate(9007199254740993))
        {
            var commit=Commit();commit=commit with{Archive=commit.Archive with{Action="InvoiceCorrected"}};
            store.Atomic(tx=>{tx.Commit(Guid.NewGuid(),"server","{}",commit);return true;});
            Assert.Equal("dbo.CommitSandboxRoutineInvoiceCorrection",c.Commands.Last().CommandText);
            Assert.Same(c.Tx,c.Commands.Last().Transaction);Assert.False(c.WasDisposed);
        }
        Assert.True(c.WasDisposed);Assert.True(c.Tx!.Committed);
        Assert.False(new SandboxInvoiceLifecycleStore(()=>throw new Exception(),true).AtomicCorrectionAvailable);
        Assert.False(new SandboxInvoiceLifecycleStore(()=>throw new Exception(),true,gate).AtomicCorrectionAvailable);
    }
    private static InvoiceLifecycleCommit Commit()
    {
        var before=new InvoicePersistenceDocument(new(){Id=9007199254740993,Revision=2,Status=InvoiceStatus.Issued,InvoiceNumber="۰۰۱۰",CompanySnapshotJson="{}"},
            new(9007199254740993,null,"","created","updated","IRR"),[]);
        var after=before with{Document=before.Document with{Status=InvoiceStatus.Cancelled}};
        var b=InvoiceLifecycleRules.Encode(before);var a=InvoiceLifecycleRules.Encode(after);
        return new(before,after,null,new("InvoiceCancelled","HOST\\staff","علت\0","2026-11-16T12:00:00Z",b,a,InvoiceLifecycleRules.Hash(b),InvoiceLifecycleRules.Hash(a),null,null,"Issued","Cancelled"));
    }
    [Fact] public void DefaultOffNeverCreatesAConnection()
    {
        var called=false;var store=new SandboxInvoiceLifecycleStore(()=>{called=true;throw new Exception();});
        Assert.Throws<InvalidOperationException>(()=>store.Atomic(_=>true));Assert.False(called);
    }
    [Fact] public void SqlAdapterBindsFullRawEvidenceAndOneTransactionWithoutDirectDml()
    {
        var c=new Connection();var store=new SandboxInvoiceLifecycleStore(()=>c,true);var key=Guid.NewGuid();var commit=Commit();
        store.Atomic(tx=>{Assert.Null(tx.Replay(key,"HOST\\staff","raw ' فارسی"));tx.Commit(key,"HOST\\staff","raw ' فارسی",commit);return true;});
        Assert.Equal(SandboxDraftSqlStore.ConnectionString,c.ConnectionString);Assert.True(c.Tx!.Committed);Assert.True(c.WasDisposed);
        Assert.Equal(new[]{"dbo.OpenSandboxDraftTransaction","dbo.ReadSandboxLifecycleRequest","dbo.CommitSandboxInvoiceLifecycle"},c.Commands.Select(q=>q.CommandText));
        var q=c.Commands[2];Assert.Equal("raw ' فارسی",q.Parameters["@Payload"].Value);Assert.Equal("HOST\\staff",q.Parameters["@Actor"].Value);
        Assert.Equal(InvoiceLifecycleRules.Encode(commit.Before),q.Parameters["@Before"].Value);Assert.Equal(-1,q.Parameters["@Before"].Size);
        Assert.Equal(DBNull.Value,q.Parameters["@ParentAfter"].Value);
        Assert.All(c.Commands,q=>{Assert.Equal(CommandType.StoredProcedure,q.CommandType);Assert.Same(c.Tx,q.Transaction);});
    }
    [Theory] [InlineData(52602)] [InlineData(52603)]
    public void SqlConflictsRollBackWithoutAutomaticRetry(int number)
    {
        var c=new Connection{Failure=number};var store=new SandboxInvoiceLifecycleStore(()=>c,true);
        var error=Record.Exception(()=>store.Atomic(tx=>{tx.Commit(Guid.NewGuid(),"actor","{}",Commit());return true;}));
        if(number==52602)Assert.IsType<InvoiceLifecycleRequestConflictException>(error);else Assert.IsType<InvoiceLifecycleConflictException>(error);
        Assert.False(c.Tx!.Committed);Assert.True(c.Tx.Disposed);Assert.True(c.WasDisposed);Assert.Equal(2,c.Commands.Count);
    }
    [Fact] public void CorrectionBorrowsExclusiveNonPooledSessionUntilLeaseIsDisposed()
    {
        var c=new Connection();var gate=new SandboxInvoiceOutputGate(()=>c,true);var store=new SandboxInvoiceLifecycleStore(()=>throw new Exception("Must reuse output session"),true,gate);
        using(gate.Acquire(9007199254740993,true))
        {
            Assert.Same(c,gate.Current);Assert.Contains("Pooling=False",c.ConnectionString);
            Assert.True(Assert.IsType<bool>(c.Commands[0].Parameters["@Exclusive"].Value));Assert.Equal(9007199254740993L,c.Commands[0].Parameters["@Id"].Value);
            store.Atomic(tx=>{tx.Commit(Guid.NewGuid(),"actor","{}",Commit());return true;});
            Assert.False(c.WasDisposed);Assert.True(c.Tx!.Committed);
        }
        Assert.True(c.WasDisposed);Assert.Null(gate.Current);
    }
    [Fact] public void FailedOutputLeaseClosesConnectionAndNeverLeavesAmbientOwnership()
    {
        var c=new Connection{OutputFailure=true};var gate=new SandboxInvoiceOutputGate(()=>c,true);
        Assert.Throws<IOException>(()=>gate.Acquire(1,true));Assert.True(c.WasDisposed);Assert.Null(gate.Current);
    }
    [Theory]
    [InlineData("valid")] [InlineData("database")] [InlineData("revision")] [InlineData("checkdb")]
    [InlineData("backup_tamper")] [InlineData("manifest_tamper")] [InlineData("path")]
    public void OnlyBoundIntactIsolatedRestoreEvidenceIsAccepted(string mode)
    {
        var dir=Directory.CreateTempSubdirectory("TandisLifecycleEvidence-");
        try
        {
            var bytes=Encoding.UTF8.GetBytes("SYNTHETIC bytes, NOT a SQL backup");var hash=Convert.ToHexString(SHA256.HashData(bytes));
            File.WriteAllBytes(Path.Combine(dir.FullName,"synthetic.bak"),bytes);
            var at=new DateTimeOffset(2026,11,16,12,0,0,TimeSpan.Zero);
            var m=new SqlRestoreManifest("local:TANDIS_TEST/TandisWeb_Sandbox",1,2,"before","synthetic.bak",hash,"TandisWeb_RestoreVerify_DEMO",at,"trusted operator",true);
            m=mode switch{"database"=>m with{Scope="production"},"revision"=>m with{Revision=3},"checkdb"=>m with{CheckDbPassed=false},_=>m};
            var manifest=Encoding.UTF8.GetBytes(DraftStorageJson.Encode(m));var mh=Convert.ToHexString(SHA256.HashData(manifest));
            File.WriteAllBytes(Path.Combine(dir.FullName,"manifest.json"),manifest);
            if(mode=="backup_tamper")File.AppendAllText(Path.Combine(dir.FullName,"synthetic.bak"),"changed");
            if(mode=="manifest_tamper")File.AppendAllText(Path.Combine(dir.FullName,"manifest.json")," ");
            void Verify()=>SqlRestoreEvidence.Verify(dir.FullName,mode=="path"?"../manifest.json":"manifest.json",mh,hash,1,2,"before",at);
            if(mode=="valid")Verify();else Assert.Throws<InvalidOperationException>(Verify);
        }
        finally{dir.Delete(true);} // This test's newly created synthetic temp directory only.
    }
    [Fact] public void MigrationCoversEveryMappedColumnAndProtectsFinancialEvidenceAndNumbering()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"src","TandisInvoice.SqlServer")))root=root.Parent;
        Assert.NotNull(root);var sql=File.ReadAllText(Path.Combine(root!.FullName,"src","TandisInvoice.SqlServer","Migrations","014_InvoiceLifecycle.sql"));
        foreach(var p in typeof(InvoiceRow).GetProperties())Assert.Contains("["+p.Name+"]",sql);
        foreach(var p in typeof(InvoiceItemRow).GetProperties())Assert.Contains("["+p.Name+"]",sql);
        foreach(var f in new[]{"IssuedAt","IssuedBy","CreatedAt","UpdatedAt","CurrencyCode","CustomerCounty"})Assert.Contains("["+f+"]",sql);
        Assert.Contains("LAG(ArchiveHash)",sql);Assert.Contains("XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        Assert.Contains("@LockOwner='Session'",sql);Assert.Contains("IF @result<0",sql);Assert.Contains("VerifiedAt>=DATEADD(minute,-15",sql);
        Assert.Contains("DENY SELECT,INSERT,UPDATE,DELETE,ALTER,REFERENCES,TAKE OWNERSHIP ON OBJECT::dbo.SandboxLifecycleCheckpoints",sql);
        foreach(var table in new[]{"CompanySettings","SandboxInvoiceNumbers","InvoiceReportingStates","Customers","BankAccounts"})
            foreach(var verb in new[]{"UPDATE dbo.","DELETE dbo.","INSERT dbo."})Assert.DoesNotContain(verb+table,sql);
        Assert.DoesNotContain("MAPPED_",sql);Assert.DoesNotContain("CREATE OR ALTER",sql);Assert.DoesNotContain("GRANT INSERT",sql);
    }
    [Theory] [InlineData("Cancel")] [InlineData("Replace")] [InlineData("Correct")]
    public void ApplicationReachesControlledSqlWithSnapshotsAndNoNumberAllocator(string operation)
    {
        var at=new DateTimeOffset(2026,11,16,12,0,0,TimeSpan.Zero);
        var d=Commit().Before with{Document=Commit().Before.Document with{
            Status=operation=="Replace"?InvoiceStatus.Cancelled:InvoiceStatus.Issued,
            Date=new DateOnly(2026,11,15),Customer=new(){CustomerId=1,Name="خریدار",County="قدیمی\0"},
            Items=[new(){ProductId=2,ProductName="کالا",Unit="عدد",QuantityMicros=1000000,UnitPriceRials=1000}],
            Totals=new(1000,0,1000,0,1000)},ItemMetadata=[new(9007199254740993,1,"item created","item updated")]};
        var connections=new List<Connection>();
        DbConnection Factory(){var c=new Connection{Snapshot=InvoiceLifecycleRules.Encode(d)};connections.Add(c);return c;}
        var output=new SandboxInvoiceOutputGate(Factory,true);
        var application=new InvoiceLifecycleApplication(new SandboxInvoiceLifecycleStore(Factory,true,output),new Checkpoint(output));
        var saved=application.Execute(Guid.NewGuid(),"HOST\\staff",new(operation,d.Document.Id,2,"علت",true,
            operation=="Correct"?d.Document with{Notes="اصلاح"}:null),at);
        Assert.Equal(d.Document.CompanySnapshotJson,saved.Document.CompanySnapshotJson);Assert.Equal(d.Document.Customer,saved.Document.Customer);
        Assert.Equal(operation=="Correct"?3:operation=="Replace"?0:2,saved.Document.Revision);
        Assert.Equal(operation=="Replace"?null:d.Document.InvoiceNumber,saved.Document.InvoiceNumber);
        var committed=Assert.Single(connections.SelectMany(c=>c.Commands),q=>q.CommandText=="dbo.CommitSandboxInvoiceLifecycle");
        Assert.Equal("HOST\\staff",committed.Parameters["@Actor"].Value);
        Assert.DoesNotContain(connections.SelectMany(c=>c.Commands),q=>q.CommandText.Contains("CommitSandboxIssue",StringComparison.Ordinal));
        Assert.All(connections,c=>Assert.True(c.WasDisposed));Assert.Null(output.Current);
    }
    [Fact] public async Task AuthenticationAndCrossOriginChecksRejectBeforeSql()
    {
        var calls=0;DbConnection Factory(){calls++;throw new Exception("Must not access SQL");}
        var app=new InvoiceLifecycleApplication(new SandboxInvoiceLifecycleStore(Factory,true),new UnavailableInvoiceLifecycleBackup());
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        foreach(var allowed in new[]{false,true})
        {
            var c=new DefaultHttpContext{RequestServices=services,User=new(new ClaimsIdentity([new Claim(ClaimTypes.Name,"HOST\\staff")],"offline"))};
            c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);c.Request.Headers.Origin="https://foreign.invalid";
            using var body=new MemoryStream();c.Response.Body=body;
            var result=await SandboxInvoiceLifecycleApi.WriteAsync(c,new Auth(allowed),app,true,DateTimeOffset.UtcNow);
            await result.ExecuteAsync(c);Assert.Equal(403,c.Response.StatusCode);
        }
        Assert.Equal(0,calls);
    }
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
    private sealed class Checkpoint(SandboxInvoiceOutputGate output):IVerifiedInvoiceLifecycleBackup
    {
        public bool Available=>true;public string Blocker=>"";public IDisposable AcquireOutputGate(long id)=>output.Acquire(id,true);
        public LifecycleBackupProof CreateAndVerify(InvoicePersistenceDocument d,string hash,DateTimeOffset at)=>new("local:TANDIS_TEST/TandisWeb_Sandbox",d.Document.Id,d.Document.Revision,hash,"offline receipt",new('A',64),at);
    }
    [Fact] public void WebExcelBatchLocksAreOrderedSharedAndHeldUntilOutputIsDisposed()
    {
        var c=new Connection();var gate=new SandboxInvoiceOutputGate(()=>c,true);
        using(var lease=gate.AcquireMany([9,3,9]))
        {
            Assert.Same(c,gate.Current);Assert.False(c.WasDisposed);
            Assert.Equal(new long[]{3,9},c.Commands.Select(q=>(long)q.Parameters["@Id"].Value!));
            Assert.All(c.Commands,q=>{Assert.Equal("dbo.OpenSandboxInvoiceOutput",q.CommandText);Assert.Equal(false,q.Parameters["@Exclusive"].Value);});
            Assert.Contains("Pooling=False",c.ConnectionString);
            Assert.Throws<InvalidOperationException>(()=>gate.Acquire(3,false));
        }
        Assert.Null(gate.Current);Assert.True(c.WasDisposed);
    }
    [Fact] public void WebExcelInvalidOrFailedBatchDoesNotLeaveAnOutputLease()
    {
        var c=new Connection{OutputFailure=true};var calls=0;var gate=new SandboxInvoiceOutputGate(()=>{calls++;return c;},true);
        Assert.Throws<ArgumentException>(()=>gate.AcquireMany([0]));Assert.Equal(0,calls);
        Assert.Throws<IOException>(()=>gate.AcquireMany([3,9]));Assert.Null(gate.Current);Assert.True(c.WasDisposed);
    }
    [Fact] public void ExcelPersistenceIssuingGuardBlocksBeforeApplicationOrNumberConsumption()
    {
        var c=new Connection();var called=false;var store=new SandboxIssueSqlStore(()=>c,true,new RejectExcelGuard());
        Assert.Throws<DataValidationException>(()=>store.Atomic(s=>{s.Context(1,null);called=true;return 0;}));
        Assert.False(called);Assert.NotNull(c.Tx);Assert.False(c.Tx.Committed);Assert.True(c.Tx.Disposed);Assert.True(c.WasDisposed);
        var q=Assert.Single(c.Commands);Assert.Equal("dbo.OpenSandboxDraftTransaction",q.CommandText);Assert.Equal(false,q.Parameters["@Allocate"].Value);
    }
    private sealed class RejectExcelGuard:TandisInvoice.Infrastructure.Excel.IExcelIssueGuard
    {public bool Enabled=>true;public TandisInvoice.Infrastructure.Excel.IExcelIssueLease Acquire(DbConnection c,DbTransaction t)=>throw new DataValidationException("synthetic changed workbook");}
    [Fact] public void ExcelPersistenceSuccessfulIssueReplayDoesNotRequireWritableWorkbook()
    {
        var expected=TandisInvoice.Tests.WebExcelWorkflowTests.Document();var c=new Connection{Replay=DraftStorageJson.Encode(expected)};
        var store=new SandboxIssueSqlStore(()=>c,true,new RejectExcelGuard());var actual=store.Atomic(s=>s.Replay(Guid.NewGuid(),"staff","same payload"));
        Assert.NotNull(actual);Assert.Equal(expected.Id,actual.Id);Assert.Equal(expected.InvoiceNumber,actual.InvoiceNumber);Assert.True(c.Tx!.Committed);
        Assert.Equal(new[]{"dbo.OpenSandboxDraftTransaction","dbo.ReadSandboxDraftRequest"},c.Commands.Select(q=>q.CommandText));
    }
    private sealed class Connection:DbConnection
    {
        public readonly List<Command> Commands=[];public Transaction? Tx;public bool WasDisposed,OutputFailure;public int Failure;public string? Snapshot,Replay;
        [AllowNull] public override string ConnectionString{get;set;}="";
        public override string Database=>"TandisWeb_Sandbox";public override string DataSource=>"local";public override string ServerVersion=>"16";
        public override ConnectionState State=>ConnectionState.Closed;
        public override void Open(){} public override void Close(){} public override void ChangeDatabase(string databaseName)=>throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel level)=>Tx=new(this);
        protected override DbCommand CreateDbCommand(){var c=new Command(this);Commands.Add(c);return c;}
        protected override void Dispose(bool disposing){WasDisposed=true;base.Dispose(disposing);}
    }
    private sealed class Transaction(Connection c):DbTransaction
    {public bool Committed,Disposed;public override IsolationLevel IsolationLevel=>IsolationLevel.Serializable;protected override DbConnection DbConnection=>c;
     public override void Commit()=>Committed=true;public override void Rollback(){}protected override void Dispose(bool disposing){Disposed=true;base.Dispose(disposing);}}
    private sealed class Command(Connection owner):DbCommand
    {
        private readonly Parameters p=new();[AllowNull]public override string CommandText{get;set;}="";
        public override int CommandTimeout{get;set;}public override CommandType CommandType{get;set;}public override bool DesignTimeVisible{get;set;}public override UpdateRowSource UpdatedRowSource{get;set;}
        protected override DbConnection? DbConnection{get;set;}=owner;protected override DbTransaction? DbTransaction{get;set;}protected override DbParameterCollection DbParameterCollection=>p;
        public override void Cancel(){}public override void Prepare(){}protected override DbParameter CreateDbParameter()=>new Parameter();
        public override object ExecuteScalar()=>throw new NotSupportedException();
        public override int ExecuteNonQuery(){if(CommandText=="dbo.OpenSandboxDraftTransaction"&&p["@Allocate"].Value is true)p["@Id"].Value=9007199254740994L;
            if(CommandText=="dbo.OpenSandboxInvoiceOutput"&&owner.OutputFailure)throw new IOException("synthetic lease failure");
            if(CommandText=="dbo.CommitSandboxInvoiceLifecycle"&&owner.Failure!=0)throw new SqlError(owner.Failure);return 1;}
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var t=new DataTable();
            if(CommandText=="dbo.ReadSandboxInvoice"&&owner.Snapshot is {} s){t.Columns.Add("Json",typeof(string));t.Rows.Add(s);}
            if(CommandText=="dbo.ReadSandboxDraftRequest"&&owner.Replay is {} replay){t.Columns.Add("Json",typeof(string));t.Rows.Add(replay);}
            if(CommandText=="dbo.ReadSandboxLifecycleEligibility")
            {t.Columns.Add("Status",typeof(string));foreach(var name in new[]{"Issued","Complete","Conflict"})t.Columns.Add(name,typeof(bool));
             t.Columns.Add("Date",typeof(DateTime));t.Columns.Add("Tax",typeof(string));t.Columns.Add("Reported",typeof(bool));
             t.Rows.Add("Issued",true,true,false,new DateTime(2026,11,15),"اعلام نشده",false);}
            return t.CreateDataReader();
        }
    }
    private sealed class SqlError(int number):DbException{public int Number=>number;}
    private sealed class Parameter:DbParameter
    {
        public override DbType DbType{get;set;}public override ParameterDirection Direction{get;set;}=ParameterDirection.Input;public override bool IsNullable{get;set;}
        [AllowNull]public override string ParameterName{get;set;}="";[AllowNull]public override string SourceColumn{get;set;}="";public override object? Value{get;set;}
        public override bool SourceColumnNullMapping{get;set;}public override int Size{get;set;}public override void ResetDbType(){}
    }
    private sealed class Parameters:DbParameterCollection
    {
        private readonly List<DbParameter> v=[];public override int Count=>v.Count;public override object SyncRoot=>this;
        public override int Add(object value){v.Add((DbParameter)value);return v.Count-1;}public override void AddRange(Array values){foreach(var x in values)Add(x!);}
        public override void Clear()=>v.Clear();public override bool Contains(object value)=>v.Contains((DbParameter)value);public override bool Contains(string value)=>IndexOf(value)>=0;
        public override void CopyTo(Array array,int index)=>((ICollection)v).CopyTo(array,index);public override IEnumerator GetEnumerator()=>v.GetEnumerator();
        public override int IndexOf(object value)=>v.IndexOf((DbParameter)value);public override int IndexOf(string name)=>v.FindIndex(p=>p.ParameterName==name);
        public override void Insert(int index,object value)=>v.Insert(index,(DbParameter)value);public override void Remove(object value)=>v.Remove((DbParameter)value);
        public override void RemoveAt(int index)=>v.RemoveAt(index);public override void RemoveAt(string name)=>RemoveAt(IndexOf(name));
        protected override DbParameter GetParameter(int index)=>v[index];protected override DbParameter GetParameter(string name)=>v[IndexOf(name)];
        protected override void SetParameter(int index,DbParameter value)=>v[index]=value;protected override void SetParameter(string name,DbParameter value)=>v[IndexOf(name)]=value;
    }
}
