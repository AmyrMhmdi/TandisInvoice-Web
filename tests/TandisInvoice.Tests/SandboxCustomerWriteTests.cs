using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class SandboxCustomerWriteTests
{
    private static CustomerSaveRequest Request()=>new(null,null,"  خریدار  ","Natural","۰۰۱۲۳۴۵۶۷۸","۱۲۳۴۵۶۷۸۹۰"," استان "," شهر "," نشانی ","۰۹۱۲۳۴۵۶۷۸۹"," یادداشت ");

    [Fact]
    public void CoreNormalizationMatchesEditableFieldsAndKeepsExpectedLegacyData()
    {
        var original=new Customer {Id=long.MaxValue,IsActive=false,EconomicNumber="۹۸۷",County="قدیمی"};
        var result=(Request() with {Id=original.Id,Expected=original}).Prepare();
        Assert.Equal("خریدار",result.Name);
        Assert.Equal("0012345678",result.NationalIdentifier);
        Assert.Equal("1234567890",result.PostalCode);
        Assert.Equal("09123456789",result.Phone);
        Assert.Equal("استان",result.Province);
        Assert.Same(original,result.Expected);
        Assert.False(result.Expected!.IsActive);
        Assert.Equal("۹۸۷",result.Expected.EconomicNumber);
        Assert.Equal("قدیمی",result.Expected.County);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1)]
    public void InvalidOrMissingOriginalIdIsRejected(long id)=>
        Assert.Throws<DataValidationException>(()=>(Request() with {Id=id}).Prepare());

    [Fact]
    public void InvalidFieldsUseCoreAndDoNotTouchStorage()
    {
        Assert.Throws<DataValidationException>(()=>(Request() with {Name=" "}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Request() with {NationalIdentifier="123"}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Request() with {PostalCode="1"}).Prepare());
        Assert.Throws<DataValidationException>(()=>(Request() with {PersonType="Unknown"}).Prepare());
        var called=false;
        var disabled=new SandboxCustomerWriteStore(()=>{called=true;throw new Exception();});
        Assert.Throws<InvalidOperationException>(()=>disabled.Save(Guid.NewGuid(),"server",Request()));
        var enabled=new SandboxCustomerWriteStore(()=>{called=true;throw new Exception();},true);
        Assert.Throws<DataValidationException>(()=>enabled.Save(Guid.Empty,"server",Request()));
        Assert.Throws<DataValidationException>(()=>enabled.Save(Guid.NewGuid(),"server",Request() with {Name=""}));
        Assert.False(called);
    }

    [Fact]
    public async Task AuthorizationAndDisabledFlagPreventCalls()
    {
        var writer=new Writer();
        Assert.Equal(403,(await Send(writer,Request(),allowed:false)).Status);
        Assert.Equal(503,(await Send(writer,Request(),enabled:false)).Status);
        Assert.Equal(0,writer.Calls);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"name\":\"x\",\"actor\":\"spoofed\"}")]
    [InlineData("{\"name\":\"x\",\"isActive\":false}")]
    [InlineData("{\"name\":\"x\",\"economicNumber\":\"123\"}")]
    [InlineData("{\"name\":\"x\",\"county\":\"x\"}")]
    public async Task MalformedOrNonEditableInputsAreRejected(string body)
    {
        var writer=new Writer();
        Assert.Equal(400,(await Send(writer,Request(),raw:body)).Status);
        Assert.Equal(0,writer.Calls);
    }

    [Fact]
    public async Task SameOriginAndRequestKeyAreRequired()
    {
        var writer=new Writer();
        Assert.Equal(403,(await Send(writer,Request(),origin:"https://other.invalid")).Status);
        Assert.Equal(400,(await Send(writer,Request(),key:"")).Status);
        Assert.Equal(0,writer.Calls);
    }

    [Fact]
    public async Task ServerActorAndSameRetryKeyReachWriterWithInt64SafeResponse()
    {
        var writer=new Writer();var key=Guid.NewGuid().ToString("D");
        var original=new Customer {Id=long.MaxValue,Name="اصل",IsActive=false,EconomicNumber="۱۲۳"};
        var request=Request() with {Id=original.Id,Expected=original};
        var first=await Send(writer,request,key:key);
        var second=await Send(writer,request,key:key);
        Assert.Equal(200,first.Status);Assert.Equal(first.Body,second.Body);
        Assert.Equal(2,writer.Calls);
        Assert.Equal(Guid.Parse(key),writer.Key);
        Assert.Equal("trusted-server-user",writer.Actor);
        Assert.Equal("خریدار",writer.Request!.Name);
        Assert.False(writer.Request.Expected!.IsActive);
        using var json=JsonDocument.Parse(first.Body);
        Assert.Equal(long.MaxValue.ToString(),json.RootElement.GetProperty("customer").GetProperty("id").GetString());
    }

    [Fact]
    public async Task ConflictIs409AndUnknownOutcomeIs503()
    {
        Assert.Equal(409,(await Send(new Writer {Failure=new CustomerWriteConflictException()},Request())).Status);
        Assert.Equal(503,(await Send(new Writer {Failure=new TimeoutException()},Request())).Status);
        Assert.Equal(400,(await Send(new Writer(),Request() with {Name=" "})).Status);
    }

    private static async Task<(int Status,string Body)> Send(Writer writer,CustomerSaveRequest request,bool allowed=true,bool enabled=true,string? raw=null,string? key=null,string? origin=null)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"trusted-server-user")],"offline-test"))};
        c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);
        c.Request.Headers["Idempotency-Key"]=key??Guid.NewGuid().ToString("D");
        if(origin is not null)c.Request.Headers.Origin=origin;
        using var input=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw??JsonSerializer.Serialize(request,SandboxDraftApi.WireJson)));
        c.Request.Body=input;using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxCustomerApi.SaveAsync(c,new Authorization(allowed),writer,enabled);
        await result.ExecuteAsync(c);return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }
    private sealed class Writer:ISandboxCustomerWriter
    {
        public int Calls;public Guid Key;public string? Actor;public CustomerSaveRequest? Request;
        public Exception? Failure {get;init;}
        public Customer Save(Guid key,string actor,CustomerSaveRequest request)
        {Calls++;Key=key;Actor=actor;Request=request;if(Failure is {} e)throw e;return new Customer {Id=request.Id??long.MaxValue,Name=request.Name,IsActive=request.Expected?.IsActive??true};}
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        private Task<AuthorizationResult> Result()=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Result();}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Result();
    }
}
