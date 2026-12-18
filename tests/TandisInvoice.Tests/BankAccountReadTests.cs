using System.Data;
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

public sealed class BankAccountReadTests
{
    [Fact]
    public void ReaderMapsEveryV1FieldWithoutNormalizingRawTextOrHistoricalIds()
    {
        using var table=new DataTable();
        foreach(var (name,type) in new[]{("Id",typeof(long)),("BankName",typeof(string)),("IBAN",typeof(string)),("CardNumber",typeof(string)),("IsDefault",typeof(bool)),("Revision",typeof(long)),("Information",typeof(string))})table.Columns.Add(name,type);
        table.Rows.Add(long.MinValue," نام بانک\0 "," IR001 ","00001234",true,long.MaxValue,"سطر اول\nدوم");
        using var r=table.CreateDataReader();Assert.True(r.Read());var value=SandboxBankAccountReader.ReadRow(r);
        Assert.Equal(long.MinValue,value.Id);Assert.Equal(long.MaxValue,value.Revision);Assert.True(value.IsDefault);
        Assert.Equal(" نام بانک\0 ",value.BankName);Assert.Equal(" IR001 ",value.IBAN);
        Assert.Equal("00001234",value.CardNumber);Assert.Equal("سطر اول\nدوم",value.Information);
    }

    [Fact]
    public void DisabledBankReadsNeverCreateAConnection()
    {
        var calls=0;var reader=new SandboxBankAccountReader(()=>{calls++;throw new Exception("No SQL");});
        Assert.Throws<InvalidOperationException>(()=>reader.Read());Assert.Equal(0,calls);
    }

    [Fact]
    public async Task AuthorizationPrecedesStorage()
    {
        var reader=new Reader(()=>throw new Exception("Must not read"));
        var response=await Get(false,reader);Assert.Equal(403,response.Status);Assert.Equal(0,reader.Calls);
    }

    [Fact]
    public async Task EmptyBanksAreAnEmptyReadOnlyListNotLegacyOrDemoAccounts()
    {
        var response=await Get(true,new Reader(()=>[]));Assert.Equal(200,response.Status);
        using var json=JsonDocument.Parse(response.Body);
        Assert.Equal(0,json.RootElement.GetProperty("banks").GetArrayLength());
        Assert.True(json.RootElement.GetProperty("readOnly").GetBoolean());Assert.Equal("no-store",response.Cache);
        Assert.DoesNotContain("DEMO",response.Body);
    }

    [Fact]
    public async Task WpfDefaultFirstThenSignedIdOrderAndLongStringTransportArePreserved()
    {
        var a=new CompanyBankAccount{Id=long.MaxValue,Revision=long.MaxValue,BankName="default",IsDefault=true,Information="raw\0"};
        var zero=new CompanyBankAccount{Id=0,BankName="historical zero"};
        var negative=new CompanyBankAccount{Id=-1,BankName="historical negative"};
        var rows=new[]{zero,a,negative};var response=await Get(true,new Reader(()=>rows));Assert.Equal(200,response.Status);
        using var json=JsonDocument.Parse(response.Body);var banks=json.RootElement.GetProperty("banks");
        Assert.Equal(long.MaxValue.ToString(),banks[0].GetProperty("id").GetString());
        Assert.Equal(long.MaxValue.ToString(),banks[0].GetProperty("revision").GetString());
        Assert.Equal("-1",banks[1].GetProperty("id").GetString());Assert.Equal("0",banks[2].GetProperty("id").GetString());
        Assert.Equal("raw\0",banks[0].GetProperty("information").GetString());
        Assert.Equal(a.Label,banks[0].GetProperty("label").GetString());Assert.Same(zero,rows[0]);
    }

    [Fact]
    public async Task MissingReadProcedureDoesNotBecomeEmptySuccessOrExposeSqlDetails()
    {
        var response=await Get(true,new Reader(()=>throw new DataException("internal sql details")));
        Assert.Equal(503,response.Status);Assert.DoesNotContain("internal sql details",response.Body);
        Assert.DoesNotContain("\"banks\"",response.Body);
    }

    private static async Task<(int Status,string Body,string Cache)> Get(bool allowed,Reader reader)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext{RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxBankReadApi.ReadAsync(c,new Authorization(allowed),reader);await result.ExecuteAsync(c);
        return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(output.ToArray()),c.Response.Headers.CacheControl.ToString());
    }
    private sealed class Reader(Func<IReadOnlyList<CompanyBankAccount>> read):ISandboxBankAccountReader
    {public int Calls;public IReadOnlyList<CompanyBankAccount> Read(){Calls++;return read();}}
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
}
