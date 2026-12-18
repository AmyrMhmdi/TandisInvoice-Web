using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;
public sealed class ProductManagementTests
{
    [Fact] public async Task DeactivationFailureLogsOnlySafeMetadataAndPreserves503()
    {
        using var logs=new DeactivationLogs();
        var store=new Store{UnitManagementEnabled=true,UnitDeactivationEnabled=true,Failure=new DeactivationSqlFailure()};
        var key=Guid.NewGuid().ToString("D");
        var body=JsonSerializer.Serialize(new ProductWriteRequest("DeactivateUnit",Id:5,Unit:"private-unit"),SandboxDraftApi.WireJson);
        var response=await Request(store,true,true,raw:body,key:key,logs:logs);
        Assert.Equal(503,response.Status);Assert.DoesNotContain("009",response.Body);
        var fields=Assert.Single(logs.Entries);
        Assert.Equal(key,fields["RequestKey"]?.ToString());Assert.Equal("store_write",fields["Stage"]);
        Assert.True((long)fields["ElapsedMs"]!>=0);
        Assert.Equal(typeof(DeactivationSqlFailure).FullName,fields["ExceptionType"]);
        var chain=(string)fields["Exceptions"]!;
        Assert.Contains("\"sqlNumber\":-2",chain);Assert.Contains("\"nativeError\":258",chain);
        Assert.Contains(typeof(System.ComponentModel.Win32Exception).FullName!,chain);
        Assert.DoesNotContain("secret",chain);Assert.DoesNotContain("private-unit",chain);
        Assert.Null(logs.Exception);
        await Request(store,true,true,logs:logs); // Other product operations must not emit this diagnostic.
        Assert.Single(logs.Entries);
    }
    [Fact] public async Task DeferredDeletionIsRejectedBeforeAnyStoreWrite()
    {
        var store=new Store{UnitManagementEnabled=true,Failure=new DeactivationSqlFailure()};
        var body=JsonSerializer.Serialize(new ProductWriteRequest("DeleteUnit",Id:8,Unit:"private-unit"),SandboxDraftApi.WireJson);
        var response=await Request(store,true,true,raw:body);
        Assert.Equal(400,response.Status);Assert.Contains("unit_delete_deferred",response.Body);Assert.Equal(0,store.Writes);
        using var json=JsonDocument.Parse((await Request(store,true,true,write:false)).Body);
        Assert.False(json.RootElement.GetProperty("unitDeleteEnabled").GetBoolean());
    }
    private sealed class DeactivationSqlFailure():System.Data.Common.DbException("secret SQL payload",new System.ComponentModel.Win32Exception(258,"secret inner payload"))
    {public int Number=>-2;}
    private sealed class DeactivationLogs:ILoggerProvider,ILogger
    {
        public List<Dictionary<string,object?>> Entries {get;}=[];
        public Exception? Exception {get;private set;}
        public ILogger CreateLogger(string category)=>category is "TandisInvoice.UnitDeactivation" or "TandisInvoice.UnitDeletion"?this:Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public bool IsEnabled(LogLevel level)=>true;
        public IDisposable? BeginScope<TState>(TState state)where TState:notnull=>null;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
        {Assert.Equal(LogLevel.Error,level);Exception=exception;Entries.Add(((IEnumerable<KeyValuePair<string,object?>>)state!).ToDictionary(x=>x.Key,x=>x.Value));}
        public void Dispose(){}
    }
    [Fact] public async Task Pending020DeactivationIsGatedAndPreservesCanonicalRequestsAndHistoryContract()
    {
        var input=new ProductWriteRequest("DeactivateUnit",Id:5,Unit:"  عدد   تست ");
        var command=input.Prepare();Assert.Equal("عدد تست",command.Unit);Assert.Equal(5,command.Id);
        Assert.Throws<DataValidationException>(()=>new ProductWriteRequest("DeactivateUnit",Id:0,Unit:"عدد").Prepare());
        var body=JsonSerializer.Serialize(input,SandboxDraftApi.WireJson);
        var off=new Store{UnitManagementEnabled=true};Assert.Equal(503,(await Request(off,true,true,raw:body)).Status);Assert.Equal(0,off.Writes);
        var connected=false;var real=new SandboxProductStore(()=>{connected=true;throw new Exception("No SQL allowed");},true,true);
        Assert.Throws<InvalidOperationException>(()=>real.Write(Guid.NewGuid(),"offline",command));Assert.False(connected);
        var on=new Store{UnitManagementEnabled=true,UnitDeactivationEnabled=true};
        Assert.Equal(403,(await Request(on,false,true,raw:body)).Status);Assert.Equal(503,(await Request(on,true,false,raw:body)).Status);
        Assert.Equal(403,(await Request(on,true,true,raw:body,origin:"http://other.invalid")).Status);Assert.Equal(0,on.Writes);
        var reply=await Request(on,true,true,raw:body);Assert.Equal(200,reply.Status);Assert.Equal("DeactivateUnit",on.Command!.Operation);Assert.Equal("trusted-server",on.Actor);
        using(var response=JsonDocument.Parse(reply.Body))Assert.Equal(long.MaxValue.ToString(),response.RootElement.GetProperty("unitId").GetString());
        using(var list=JsonDocument.Parse((await Request(on,true,true,write:false)).Body))Assert.True(list.RootElement.GetProperty("unitDeactivateEnabled").GetBoolean());
        using(var canonical=JsonDocument.Parse(DraftStorageJson.Encode(new ProductWriteRequest("AddUnit",Unit:"عدد تست").Prepare())))
        {Assert.Equal(9,canonical.RootElement.EnumerateObject().Count());Assert.Equal(JsonValueKind.Null,canonical.RootElement.GetProperty("Expected").ValueKind);Assert.Equal("",canonical.RootElement.GetProperty("Name").GetString());Assert.Equal("عدد تست",canonical.RootElement.GetProperty("Unit").GetString());}
        var directory=new DirectoryInfo(AppContext.BaseDirectory);string? root=null;
        while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"docs","020_ExecutionPlan.md"))){root=directory.FullName;break;}directory=directory.Parent;}
        Assert.NotNull(root);var active=Path.Combine(root!,"src","TandisInvoice.SqlServer","Migrations","020_UnitDeactivation.sql");var draft=File.ReadAllText(File.Exists(active)?active:Path.Combine(root!,"src","TandisInvoice.SqlServer","PendingMigrations","020_UnitDeactivation.sql"));
        Assert.Contains("IsActive bit NOT NULL CONSTRAINT DF_Units_IsActive DEFAULT(1)",draft);
        Assert.Contains("SELECT Id,Name FROM dbo.Units WHERE IsActive=1",draft);
        Assert.True(draft.IndexOf("IF @response IS NOT NULL",StringComparison.Ordinal)<draft.IndexOf("AND IsActive=1",StringComparison.Ordinal));
        foreach(var guard in new[]{"q.UnitId=@id AND q.ProductId IS NULL","FROM OPENJSON(j.P))=9","FROM OPENJSON(j.R))=3","[type]<>0","[type]<>1","WITH(UPDLOCK,HOLDLOCK)","sys.foreign_key_columns","#technicalUnitRequests x WHERE x.RequestKey=e.RequestKey","INSERT dbo.SandboxProductRequests","INSERT dbo.AuditLogs","ROLLBACK TRANSACTION","Products_InactiveUnitGuard","InvoiceItems_InactiveUnitGuard"})Assert.Contains(guard,draft);
        Assert.DoesNotContain("DELETE FROM dbo.",draft);Assert.DoesNotContain("UPDATE dbo.SandboxProductRequests",draft);
        Assert.DoesNotContain("ALTER PROCEDURE dbo.SaveSandboxUnit",draft);Assert.DoesNotContain("ALTER PROCEDURE dbo.CommitSandboxExcel",draft);
        if(File.Exists(active)){using var baseline=JsonDocument.Parse(File.ReadAllText(Path.Combine(root!,"tools","TandisInvoice.LocalHost","SqlSourceBaseline.json")));Assert.Contains(baseline.RootElement.EnumerateArray(),e=>e.GetProperty("Name").GetString()=="020_UnitDeactivation.sql"&&e.GetProperty("SHA256").GetString()==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(active))));}
        Assert.Equal("482D53C98B3CF0D0788E4A2AEFDDDF410A3E59070EF49E2D86434EFF72C48BA2",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root!,"src","TandisInvoice.SqlServer","Migrations","018_UnitManagement.sql")))));
        Assert.Equal("1A5AFBA4C93A3BEC625F3ACF9B8207C3060395708E66CDF04E6B50265CC4F90E",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root!,"src","TandisInvoice.SqlServer","Migrations","019_HistoricalSummaryImport.sql")))));
    }
    [Fact] public async Task RestoredUnitManagementKeepsUninstalledSqlInactiveAndArchivedContractsIntact()
    {
        var input=new ProductWriteRequest("DeleteUnit",Id:long.MaxValue,Unit:"  يک  ١ ");
        var command=input.Prepare();Assert.Equal("یک 1",command.Unit);Assert.Equal(long.MaxValue,command.Id);
        var body=JsonSerializer.Serialize(input,SandboxDraftApi.WireJson);
        var disabled=new Store();
        Assert.Equal(400,(await Request(disabled,true,true,raw:body)).Status);Assert.Equal(0,disabled.Writes);
        using(var json=JsonDocument.Parse((await Request(disabled,true,true,write:false)).Body))Assert.False(json.RootElement.GetProperty("unitDeleteEnabled").GetBoolean());
        var connected=false;var real=new SandboxProductStore(()=>{connected=true;throw new Exception("Must not connect");},true);
        Assert.False(real.UnitManagementEnabled);
        Assert.Throws<InvalidOperationException>(()=>real.Write(Guid.NewGuid(),"offline",command));Assert.False(connected);
        // Reuse the archived authorization/actor/Int64 assertions, now with explicit deployment opt-in.
        var enabled=new Store{UnitManagementEnabled=true};
        Assert.Equal(403,(await Request(enabled,false,true,raw:body)).Status);
        Assert.Equal(503,(await Request(enabled,true,false,raw:body)).Status);
        Assert.Equal(403,(await Request(enabled,true,true,raw:body,origin:"http://other.invalid")).Status);Assert.Equal(0,enabled.Writes);
        var reply=await Request(enabled,true,true,raw:body);Assert.Equal(400,reply.Status);Assert.Equal(0,enabled.Writes);
        using(var json=JsonDocument.Parse(reply.Body))Assert.Equal("unit_delete_deferred",json.RootElement.GetProperty("code").GetString());
        Assert.Equal(200,(await Request(disabled,true,true,raw:JsonSerializer.Serialize(new ProductWriteRequest("AddUnit",Unit:"عدد"),SandboxDraftApi.WireJson))).Status);
        Assert.Equal(200,(await Request(disabled,true,true)).Status);
    }
    private static Product P(long id,string name="نمونه",string? code="")=>new(){Id=id,Name=name,ProductCode=code!,Category=ProductCategories.Concrete,Unit="عدد",DefaultUnitPriceMinor=long.MaxValue,Sstid="LEGACY"};
    private static ProductWriteRequest Save()=>new("Save",Name:"  نمونه ",ProductCode:" AbC ",Category:ProductCategories.Concrete,Unit:" متر   مربع ",PriceText:"۹٬۲۲۳٬۳۷۲٬۰۳۶٬۸۵۴٬۷۷۵٬۸۰۷",IsActive:true);
    [Fact]
    public void SearchMatchesWpfNameCodeAndCategoryIncludingInactiveWithoutMutation()
    {
        var row=P(long.MaxValue,"علی",null) with {IsActive=false};
        var rows=new[]{row,P(2,"نام دوم","۱۲۳%_"),P(3) with {Category=ProductCategories.Temporary}};
        Assert.Equal(long.MaxValue,Assert.Single(ProductSearch.Search(rows,"علي")).Id);
        Assert.Equal(2,Assert.Single(ProductSearch.Search(rows,"١٢٣%_")).Id);
        Assert.Equal(2,ProductSearch.Search(rows).Count);
        Assert.Equal(3,ProductSearch.Search(rows,"",ProductSearch.AllCategories).Count);
        Assert.Empty(ProductSearch.Search(rows,"LEGACY"));
        var mapped=Assert.Single(ProductSearch.Search(rows,"علي"));Assert.False(mapped.IsActive);Assert.Equal("",mapped.ProductCode);Assert.Null(row.ProductCode);
        Assert.Throws<DataValidationException>(()=>ProductSearch.Search(rows,category:"Unknown"));
    }
    [Fact]
    public void NameOrderingIsAsciiNoCaseUtf8WithIdTiesAndUnitOrderIsBinary()
    {
        var ordered=ProductSearch.Search([P(3,"alpha"),P(2,"Alpha"),P(4,"Ä"),P(1,"ä")]);
        Assert.Equal(new long[]{2,3,4,1},ordered.Select(p=>p.Id));
        Assert.Equal(new long[]{3,1,2},ProductSearch.Search([P(2,"a\0y"),P(1,"a\0x"),P(3,"a")]).Select(p=>p.Id));
        Assert.Equal(new[]{"A","B","a","a\0x","a\0y","Ä"},new[]{"a\0y","Ä","a","B","a\0x","A"}.OrderBy(x=>x,ProductSearch.UnitOrder));
    }
    [Fact]
    public void SaveUsesCorePriceUnitAndCodeRulesWhileKeepingHiddenOriginal()
    {
        var original=P(7) with {Sstid="historical raw tax ID",IsActive=false};
        var command=(Save() with {Id=7,Expected=original,ProductCode=" A\0 ",IsActive=false}).Prepare();
        Assert.Equal("نمونه",command.Name);Assert.Equal("A\0",command.ProductCode);Assert.Equal("متر مربع",command.Unit);
        Assert.Equal(long.MaxValue,command.PriceRials);Assert.False(command.IsActive);Assert.Same(original,command.Expected);
        Assert.Equal("historical raw tax ID",command.Expected!.Sstid);
        var active=new ProductWriteRequest("SetActive",7,original,IsActive:true).Prepare();
        Assert.Equal("",active.Name);Assert.Equal("",active.Unit);Assert.Null(active.PriceRials);Assert.Same(original,active.Expected);
        Assert.Equal("یک 1",new ProductWriteRequest("AddUnit",Unit:"  يک ١  ").Prepare().Unit);
    }
    [Theory]
    [InlineData("")][InlineData("-1")][InlineData("1.5")][InlineData("1e3")][InlineData("1,,000")][InlineData("9223372036854775808")]
    public void InvalidPricesCannotBecomeCommands(string price)=>Assert.Throws<DataValidationException>(()=>(Save() with {PriceText=price}).Prepare());
    [Fact]
    public void InvalidIdentityCategoryNameAndUnitNeverReachStorage()
    {
        Assert.Throws<DataValidationException>(()=>(Save() with {Id=0}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Save() with {Id=1}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Save() with {Category=""}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Save() with {Name=" "}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Save() with {Unit=""}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Save() with {IsActive=null}).Prepare());
        var connected=false;var store=new SandboxProductStore(()=>{connected=true;throw new Exception();});
        Assert.Throws<InvalidOperationException>(()=>store.Write(Guid.NewGuid(),"actor",Save().Prepare()));Assert.False(connected);
    }
    [Fact]
    public async Task ListIsAuthorizedReadOnlyAndInt64Safe()
    {
        var store=new Store {Rows=new([P(long.MaxValue) with {IsActive=false}],[new(long.MaxValue,"واحد بدون کالا")])};
        var denied=await Request(store,false,false,write:false);Assert.Equal(403,denied.Status);Assert.Equal(0,store.Reads);
        var allowed=await Request(store,true,false,write:false);Assert.Equal(200,allowed.Status);
        using var json=JsonDocument.Parse(allowed.Body);var p=json.RootElement.GetProperty("products")[0];
        Assert.Equal(long.MaxValue.ToString(),p.GetProperty("id").GetString());
        Assert.Equal(long.MaxValue.ToString(),p.GetProperty("defaultUnitPriceMinor").GetString());Assert.False(p.GetProperty("isActive").GetBoolean());
        Assert.Equal("واحد بدون کالا",json.RootElement.GetProperty("units")[0].GetProperty("name").GetString());
        Assert.False(json.RootElement.GetProperty("unitDeleteEnabled").GetBoolean());
    }
    [Fact]
    public async Task WriteChecksAuthorizationOptInOriginAndServerActor()
    {
        var store=new Store();Assert.Equal(403,(await Request(store,false,true)).Status);
        Assert.Equal(503,(await Request(store,true,false)).Status);
        Assert.Equal(403,(await Request(store,true,true,origin:"http://other.invalid")).Status);Assert.Equal(0,store.Writes);
        var key=Guid.NewGuid();var result=await Request(store,true,true,key:key.ToString("D"));Assert.Equal(200,result.Status);
        Assert.Equal(key,store.Key);Assert.Equal("trusted-server",store.Actor);Assert.Equal(long.MaxValue,store.Command!.PriceRials);
    }
    [Fact]
    public async Task ExistingProductWireSnapshotRetainsHiddenSstidForSaveAndActivation()
    {
        var original=P(long.MaxValue) with {Sstid="raw legacy metadata",IsActive=false};
        var store=new Store();
        var save=Save() with {Id=original.Id,Expected=original};
        Assert.Equal(200,(await Request(store,true,true,raw:JsonSerializer.Serialize(save,SandboxDraftApi.WireJson))).Status);
        Assert.Equal("raw legacy metadata",store.Command!.Expected!.Sstid);
        var toggle=new ProductWriteRequest("SetActive",original.Id,original,IsActive:true);
        Assert.Equal(200,(await Request(store,true,true,raw:JsonSerializer.Serialize(toggle,SandboxDraftApi.WireJson))).Status);
        Assert.Equal("SetActive",store.Command.Operation);Assert.Null(store.Command.PriceRials);Assert.Equal("",store.Command.Unit);
    }
    [Fact]
    public async Task AddUnitReturnsCanonicalNameAndInt64StringId()
    {
        var store=new Store();var input=new ProductWriteRequest("AddUnit",Unit:"  يک  ١  ");
        var result=await Request(store,true,true,raw:JsonSerializer.Serialize(input,SandboxDraftApi.WireJson));
        Assert.Equal(200,result.Status);using var json=JsonDocument.Parse(result.Body);
        Assert.Equal("یک 1",json.RootElement.GetProperty("unit").GetString());
        Assert.Equal(long.MaxValue.ToString(),json.RootElement.GetProperty("unitId").GetString());
        Assert.Equal(JsonValueKind.Null,json.RootElement.GetProperty("product").ValueKind);
    }
    [Theory]
    [InlineData("{broken")][InlineData("{\"operation\":\"Save\",\"sstid\":\"mutate\"}")][InlineData("{\"operation\":\"Save\",\"actor\":\"spoof\"}")]
    public async Task InvalidOrHiddenWriteFieldsAreRejected(string raw)
    {var store=new Store();Assert.Equal(400,(await Request(store,true,true,raw:raw)).Status);Assert.Equal(0,store.Writes);}
    [Fact]
    public async Task DistinctConflictsAndUnknownOutcomeDoNotAutoRetry()
    {
        foreach(var (error,expected,code) in new(Exception,int,string?)[]{(new DuplicateProductCodeException(),409,"duplicate_code"),(new ProductWriteConflictException(),409,"stale"),(new ProductRequestConflictException(),409,"request_conflict"),(new TimeoutException(),503,null)})
        {
            var store=new Store {Failure=error};var response=await Request(store,true,true);Assert.Equal(expected,response.Status);Assert.Equal(1,store.Writes);
            if(code is not null){using var json=JsonDocument.Parse(response.Body);Assert.Equal(code,json.RootElement.GetProperty("code").GetString());}
        }
    }
    [Fact]
    public void UnexecutedMigrationRetainsExactUniquenessNullSafetyAndAtomicReplayContract()
    {
        var d=new DirectoryInfo(AppContext.BaseDirectory);string? path=null;
        while(d is not null){var candidate=Path.Combine(d.FullName,"src","TandisInvoice.SqlServer","Migrations","009_ProductManagement.sql");if(File.Exists(candidate)){path=candidate;break;}d=d.Parent;}
        Assert.NotNull(path);var sql=File.ReadAllText(path!);
        Assert.Contains("DATALENGTH(COALESCE(v.actual,N''))<>DATALENGTH(v.original)",sql);
        Assert.Contains("CONVERT(varbinary(max),ProductCode)=CONVERT(varbinary(max),@code)",sql);
        Assert.Contains("DATALENGTH(ProductCode)=DATALENGTH(@code)",sql);Assert.Contains("IF DATALENGTH(@code)=0 SET @code=NULL",sql);
        Assert.Contains("COMMIT TRANSACTION;SELECT @response;RETURN",sql);Assert.Contains("IF XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        var update=sql[sql.IndexOf("UPDATE dbo.Products SET Name",StringComparison.Ordinal)..];update=update[..update.IndexOf("WHERE Id=@id",StringComparison.Ordinal)];
        Assert.DoesNotContain("Sstid=",update);Assert.Contains("UPDATE dbo.Products SET IsActive=@active WHERE Id=@id",sql);
        Assert.DoesNotContain("DELETE dbo.Products",sql);Assert.DoesNotContain("UPDATE dbo.Invoices",sql);
    }
    private static async Task<(int Status,string Body)> Request(Store store,bool allowed,bool enabled,bool write=true,string? raw=null,string? origin=null,string? key=null,ILoggerProvider? logs=null)
    {
        using var services=new ServiceCollection().AddLogging(b=>{if(logs is not null)b.AddProvider(logs);}).AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"trusted-server")],"offline"))};
        c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);c.Request.Headers["Idempotency-Key"]=key??Guid.NewGuid().ToString("D");
        if(origin is not null)c.Request.Headers.Origin=origin;
        using var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw??JsonSerializer.Serialize(Save(),SandboxDraftApi.WireJson)));c.Request.Body=input;
        using var output=new MemoryStream();c.Response.Body=output;
        var result=write?await SandboxProductApi.Write(c,new Authorization(allowed),store,enabled):await SandboxProductApi.List(c,new Authorization(allowed),store,enabled);
        await result.ExecuteAsync(c);return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }
    private sealed class Store:ISandboxProductStore
    {
        public bool UnitManagementEnabled {get;init;}
        public bool UnitDeactivationEnabled {get;init;}
        public int Reads,Writes;public Guid Key;public string? Actor;public ProductWriteCommand? Command;
        public ProductCatalog Rows {get;init;}=new([],[]);public Exception? Failure {get;init;}
        public ProductCatalog Read(){Reads++;return Rows;}
        public ProductWriteResult Write(Guid key,string actor,ProductWriteCommand command)
        {Writes++;Key=key;Actor=actor;Command=command;if(Failure is {} e)throw e;return command.Operation is "AddUnit" or "DeleteUnit" or "DeactivateUnit"?new(null,command.Unit,long.MaxValue):new(P(long.MaxValue),null,null);}
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        private Task<AuthorizationResult> Result()=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Result();}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Result();
    }
}
