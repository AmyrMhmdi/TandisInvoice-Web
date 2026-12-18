using System.IO;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BankWriteWorkflowTests
{
    private static BankEditInput Input()=>new(null,0," بانک DEMO ","",""," یادداشت ",true);
    [Fact]
    public void CoreNormalizationIsIndependentOfTheLegacyCompanySingleton()
    {
        var value=Input().Prepare();Assert.Null(value.Id);Assert.Equal(0,value.Revision);
        Assert.Equal("بانک DEMO",value.BankName);Assert.Equal("یادداشت",value.Information);Assert.Equal("",value.IBAN);Assert.True(value.IsDefault);
    }
    [Theory]
    [InlineData(" ","","")] [InlineData("بانک","12","")] [InlineData("بانک","","123")]
    public void BankNameIbanAndCardUseExistingCoreValidation(string name,string iban,string card)=>
        Assert.Throws<DataValidationException>(()=>(Input() with {BankName=name,IbanDigits=iban,CardNumber=card}).Prepare());
    [Fact]
    public void ZeroIdentityAndUnsafeRevisionAreRejected()
    {
        Assert.Throws<DataValidationException>(()=>(Input() with {Id=0}).Prepare());
        Assert.Throws<BankRevisionConflictException>(()=>(Input() with {Revision=1}).Prepare());
        Assert.Throws<BankRevisionConflictException>(()=>(Input() with {Id=1,Revision=long.MaxValue}).Prepare());
    }
    [Fact]
    public async Task DisabledSqlAdapterNeverCreatesAConnection()
    {
        var calls=0;var store=new IdempotentSandboxBankStore(()=>{calls++;throw new Exception("No SQL");});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>store.SaveOnceAsync(Guid.NewGuid(),Input().Prepare(),"server"));Assert.Equal(0,calls);
    }
    [Fact]
    public async Task GatesAndAuthorizationPrecedeBodyAndStorage()
    {
        var store=new Store();Assert.Equal(403,(await Call(store,false,false,true,"{")).Status);
        Assert.Equal(503,(await Call(store,true,true,false,"{")).Status);
        Assert.Equal(403,(await Call(store,true,false,true)).Status);Assert.Equal(0,store.Calls);
    }
    [Fact]
    public async Task OriginKeyAndStrictPayloadAreEnforced()
    {
        var store=new Store();Assert.Equal(403,(await Call(store,true,true,true,origin:"http://elsewhere")).Status);
        Assert.Equal(400,(await Call(store,true,true,true,key:"invalid")).Status);
        Assert.Equal(400,(await Call(store,true,true,true,raw:"{}")).Status);
        var body=JsonSerializer.Serialize(Input(),SandboxDraftApi.WireJson);
        Assert.Equal(400,(await Call(store,true,true,true,body[..^1]+",\"actor\":\"client\"}")).Status);Assert.Equal(0,store.Calls);
    }
    [Fact]
    public async Task KeyedPathKeepsTrustedActorNormalizedPayloadAndInt64Result()
    {
        var store=new Store();var key=Guid.NewGuid().ToString("D");var result=await Call(store,true,true,true,key:key);
        Assert.Equal(200,result.Status);Assert.Equal(Guid.Parse(key),store.Key);Assert.Equal("SERVER\\staff",store.Actor);
        Assert.Equal("بانک DEMO",store.Request!.BankName);Assert.Equal("یادداشت",store.Request.Information);
        Assert.Contains("\"id\":\"9223372036854775807\"",result.Body);Assert.Contains("\"saved\":true",result.Body);
    }
    [Theory]
    [InlineData("stale",409)] [InlineData("request_conflict",409)] [InlineData("timeout",503)]
    public async Task KnownConflictsAndUnknownOutcomesReturnRecoverableFeedback(string type,int status)
    {
        var store=new Store{Failure=type switch{"stale"=>new BankRevisionConflictException(),"request_conflict"=>new BankRequestConflictException(),_=>new TimeoutException("internal")}};
        var result=await Call(store,true,true,true);Assert.Equal(status,result.Status);Assert.DoesNotContain("internal",result.Body);
        if(status==409)Assert.Contains(type,result.Body);Assert.Equal(1,store.Calls);
    }
    [Fact]
    public async Task PureValidationWorksWithoutWriteGateOrStorage()
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext{RequestServices=services};c.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Input(),SandboxDraftApi.WireJson));
        using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxBankWriteApi.ValidateAsync(c,new Authorization(true,true));await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);Assert.Contains("\"valid\":true",System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }
    private static async Task<(int Status,string Body)> Call(Store store,bool readAuth,bool writeAuth,bool enabled,string? raw=null,string? origin=null,string? key=null)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"offline"))};
        c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);c.Request.Headers["Idempotency-Key"]=key??Guid.NewGuid().ToString("D");if(origin is not null)c.Request.Headers.Origin=origin;
        c.Request.Body=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw??JsonSerializer.Serialize(Input(),SandboxDraftApi.WireJson)));
        using var output=new MemoryStream();c.Response.Body=output;
        var auth=new Authorization(readAuth,writeAuth);var application=new BankSaveApplication(new NoLegacyStore(),auth,new HttpContextAccessor{HttpContext=c});
        var result=await SandboxBankWriteApi.SaveAsync(c,auth,application,store,enabled);await result.ExecuteAsync(c);
        return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }
    private sealed class Store:IIdempotentSandboxBankStore
    {
        public int Calls;public Guid Key;public string? Actor;public BankSaveRequest? Request;public Exception? Failure;
        public Task<CompanyBankAccount> SaveOnceAsync(Guid key,BankSaveRequest request,string actor,CancellationToken cancellationToken=default)
        {Calls++;Key=key;Actor=actor;Request=request;if(Failure is {} e)throw e;return Task.FromResult(new CompanyBankAccount{Id=long.MaxValue,Revision=0,BankName=request.BankName,IBAN=request.IBAN,CardNumber=request.CardNumber,Information=request.Information,IsDefault=request.IsDefault});}
    }
    private sealed class NoLegacyStore:ISandboxBankStore
    {public Task<CompanyBankAccount> SaveAsync(BankSaveRequest request,string actor,CancellationToken cancellationToken=default)=>throw new Exception("Deferred 004 must never be called");}
    private sealed class Authorization(bool read,bool write):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)=>Task.FromResult((policyName==BankSaveApplication.WritePolicy?write:read)?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
}
