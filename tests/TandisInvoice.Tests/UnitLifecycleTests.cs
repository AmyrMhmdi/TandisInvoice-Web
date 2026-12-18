using System.IO;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class UnitLifecycleTests
{
    private static string Root()
    {var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!Directory.Exists(Path.Combine(d.FullName,"src","TandisInvoice.SqlServer")))d=d.Parent;return d?.FullName??throw new IOException("Project not found");}
    private static string Draft=>File.ReadAllText(Path.Combine(Root(),"src","TandisInvoice.SqlServer","PendingMigrations","021_UnitLifecycle.sql"));
    [Theory][InlineData("RenameUnit")][InlineData("ReactivateUnit")][InlineData("DeactivateUnit")][InlineData("DeleteUnit")]
    public void UnitLifecycleNormalizesButPreservesExpectedRevisionStateAndId(string operation)
    {
        var request=new ProductWriteRequest(operation,Id:long.MaxValue,Name:"  متر  مربع ",Unit:" يک ١ ",IsActive:false,UnitRevision:7);
        var command=request.Prepare();Assert.Equal(long.MaxValue,command.Id);Assert.Equal(7,command.UnitRevision);Assert.False(command.IsActive);Assert.Equal("یک 1",command.Unit);
        Assert.Equal(operation=="RenameUnit"?"متر مربع":"",command.Name);Assert.Null(command.Expected);Assert.Null(command.PriceRials);
    }
    [Fact] public void LegacyCanonicalRequestBytesKeepTheirNineFieldShape()
    {
        var command=new ProductWriteRequest("AddUnit",Unit:"عدد").Prepare();var text=DraftStorageJson.Encode(command);
        using var json=JsonDocument.Parse(text);Assert.Equal(9,json.RootElement.EnumerateObject().Count());Assert.False(json.RootElement.TryGetProperty("UnitRevision",out _));
        Assert.Equal(text,DraftStorageJson.Encode(new ProductWriteCommand("AddUnit",null,null,"","","","عدد",null,null)));
        var modern=new ProductWriteRequest("AddUnit",Unit:"عدد",IsActive:true,UnitRevision:0).Prepare();using var next=JsonDocument.Parse(DraftStorageJson.Encode(modern));Assert.Equal("0",next.RootElement.GetProperty("UnitRevision").GetString());
    }
    [Fact] public void MissingOrInvalidExpectedUnitNeverEnablesNewWrites()
    {
        foreach(var request in new[]{new ProductWriteRequest("RenameUnit",Id:5,Unit:"عدد",Name:"متر"),new ProductWriteRequest("ReactivateUnit",Id:5,Unit:"عدد",IsActive:false),new ProductWriteRequest("RenameUnit",Id:0,Unit:"عدد",Name:"متر",IsActive:true,UnitRevision:0),new ProductWriteRequest("DeleteUnit",Id:5,Unit:"عدد",UnitRevision:-1,IsActive:true)})Assert.Throws<DataValidationException>(()=>request.Prepare());
        var accessed=false;var store=new SandboxProductStore(()=>{accessed=true;throw new Exception("Must not connect");},true,true,true);
        Assert.False(store.UnitLifecycleEnabled);Assert.Throws<InvalidOperationException>(()=>store.Write(Guid.NewGuid(),"staff",new ProductWriteRequest("RenameUnit",Id:5,Unit:"عدد",Name:"متر",UnitRevision:0,IsActive:true).Prepare()));Assert.False(accessed);
    }
    [Theory][InlineData(false,true,403)][InlineData(true,false,503)][InlineData(true,true,200)]
    public async Task ApiRequiresExistingAuthorizationAndExplicitLifecycleGate(bool authorized,bool lifecycle,int expected)
    {
        var store=new Store{UnitLifecycleEnabled=lifecycle};var c=Context();
        var body=JsonSerializer.Serialize(new ProductWriteRequest("RenameUnit",Id:5,Unit:"عدد",Name:"متر",IsActive:true,UnitRevision:3),SandboxDraftApi.WireJson);c.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(body));
        var result=await SandboxProductApi.Write(c,new Authorization(authorized),store,true);await result.ExecuteAsync(c);Assert.Equal(expected,c.Response.StatusCode);
        Assert.Equal(expected==200?1:0,store.Writes);if(expected==200){Assert.Equal("trusted-staff",store.Actor);Assert.Equal(3,store.Command!.UnitRevision);Assert.Equal("متر",store.Command.Name);}
    }
    [Fact] public async Task ManagementListIncludesInactiveWithoutAddingThemToAssignmentChoices()
    {
        var store=new Store{UnitLifecycleEnabled=true};var c=Context();var result=await SandboxProductApi.List(c,new Authorization(true),store,true);await result.ExecuteAsync(c);
        using var json=JsonDocument.Parse(((MemoryStream)c.Response.Body).ToArray());var value=json.RootElement;
        Assert.True(value.GetProperty("unitLifecycleEnabled").GetBoolean());Assert.Single(value.GetProperty("units").EnumerateArray());Assert.Equal(2,value.GetProperty("managementUnits").GetArrayLength());
        Assert.False(value.GetProperty("managementUnits")[1].GetProperty("isActive").GetBoolean());Assert.Equal("4",value.GetProperty("managementUnits")[1].GetProperty("revision").GetString());
    }
    [Fact] public void SqlPreservesRequestPayloadFkAndIdentityWhilePhysicallyDeletingOnlyTheUnit()
    {
        var sql=Draft;Assert.Contains("REFERENCES dbo.UnitIdentities(Id) ON DELETE NO ACTION",sql);Assert.Contains("WITH CHECK ADD CONSTRAINT FK_SandboxProductRequests_Unit",sql);
        Assert.Contains("DELETE FROM dbo.Units WHERE Id=@id",sql);Assert.Contains("SET IsDeleted=1",sql);Assert.Contains("MAX(Id) FROM dbo.UnitIdentities",sql);
        Assert.DoesNotContain("DELETE FROM dbo.SandboxProductRequests",sql);Assert.DoesNotContain("UPDATE dbo.SandboxProductRequests",sql);Assert.DoesNotContain("DELETE FROM dbo.AuditLogs",sql);
        Assert.Contains("COMMIT TRANSACTION;SELECT @response;RETURN",sql);Assert.True(sql.IndexOf("IF @response IS NOT NULL",StringComparison.Ordinal)<sql.IndexOf("Stale unit name/state/revision",StringComparison.Ordinal));
        Assert.Contains("IsDeleted",sql);Assert.Contains("Retained unit identity/name cannot be silently reused",sql);
    }
    [Fact] public void SqlChecksEveryAliasAndUnfilteredHistoryAtomicallyAndKeepsKnownTechnicalExceptionNarrow()
    {
        var sql=Draft;Assert.Contains("EXEC dbo.AcquireBaseTextWriteLock",sql);Assert.Contains("WITH(UPDLOCK,HOLDLOCK)",sql);Assert.Contains("ManagementRevision=@expectedRevision",sql);
        Assert.Contains("INSERT #aliases",sql);Assert.Contains("FROM #aliases",sql);Assert.Contains("dbo.UnitTextReferences",sql);Assert.Contains("sys.foreign_key_columns",sql);Assert.Contains("sys.tables t JOIN sys.columns",sql);
        Assert.Contains("q.ProductId IS NULL AND q.UnitId=@id",sql);Assert.Contains("COUNT(DISTINCT [key]",sql);Assert.Contains("CONVERT(varbinary(max),q.Payload)=CONVERT(varbinary(max),e.DetailsJson)",sql);
        Assert.Contains("XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);Assert.DoesNotContain("WHERE Status='Issued'",sql);Assert.DoesNotContain("WHERE IsActive=1",sql);
    }
    [Fact] public void RenameOnlyChangesCurrentMasterUnitAndHistoricalSnapshotPathsStayIndependent()
    {
        var sql=Draft;Assert.Contains("UPDATE dbo.Products SET Unit=@newName",sql);
        foreach(var table in new[]{"Invoices","InvoiceItems","HistoricalInvoiceSummaries","HistoricalInvoiceDetails","SandboxInvoiceLifecycleEvents"})Assert.DoesNotMatch(@"(?i)\b(?:UPDATE|DELETE\s+FROM)\s+dbo\."+table+@"\b",sql);
        Assert.Contains("line.Unit",File.ReadAllText(Path.Combine(Root(),"src","TandisInvoice.Api","InvoicePrintProjection.cs")));
        var invoiceUi=File.ReadAllText(Path.Combine(Root(),"src","TandisInvoice.Frontend","src","InvoiceDemo.tsx"));Assert.Contains("unit: item.unit",invoiceUi);
        Assert.DoesNotContain("UPDATE dbo.InvoiceItems",sql);Assert.Contains("JSON_MODIFY(NamesJson,'append $'",sql);
    }
    [Fact] public void DraftIsInactiveAndAllInstalledMigrationHashesStillMatchProtectedBaseline()
    {
        var root=Root();Assert.False(File.Exists(Path.Combine(root,"src","TandisInvoice.SqlServer","Migrations","021_UnitLifecycle.sql")));
        using var baseline=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"tools","TandisInvoice.LocalHost","SqlSourceBaseline.json")));
        foreach(var entry in baseline.RootElement.EnumerateArray())
        {var path=Path.Combine(root,"src","TandisInvoice.SqlServer","Migrations",entry.GetProperty("Name").GetString()!);Assert.Equal(entry.GetProperty("SHA256").GetString(),Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));}
        Assert.Contains("Current context definition differs from reviewed effective source",Draft);
        Assert.Contains("OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 27 ELSE 28",File.ReadAllText(Path.Combine(root,"src","TandisInvoice.Infrastructure","Backup","SqlSandboxDigest.sql")));
        Assert.DoesNotMatch(@"(?i)ISJSON\([^\r\n]*,\s*(OBJECT|ARRAY|SCALAR|VALUE)\s*\)",Draft);
    }
    private static DefaultHttpContext Context()
    {
        var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"trusted-staff")],"offline"))};
        c.Request.Scheme="http";c.Request.Host=new("127.0.0.1",5190);c.Request.Headers["Idempotency-Key"]=Guid.NewGuid().ToString("D");c.Response.Body=new MemoryStream();return c;
    }
    private sealed class Store:ISandboxProductStore
    {
        public bool UnitManagementEnabled=>true;public bool UnitLifecycleEnabled{get;init;}public int Writes;public string? Actor;public ProductWriteCommand? Command;
        public ProductCatalog Read()=>new([], [new(1,"عدد")], [new(1,"عدد",true,2),new(5,"عدد تست",false,4)]);
        public ProductWriteResult Write(Guid key,string actor,ProductWriteCommand command){Writes++;Actor=actor;Command=command;return new(null,command.Name,command.Id);}
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policy)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
}
