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

public sealed class SandboxCustomerApiTests
{
    [Fact]
    public async Task UnauthorizedRequestNeverReadsSql()
    {
        var called=false;
        var response=await Get(false,()=>{called=true;throw new Exception("Must not run");});
        Assert.Equal(403,response.Status);
        Assert.False(called);
    }

    [Fact]
    public async Task StorageFailureDoesNotReturnDemoCustomers()
    {
        var response=await Get(true,()=>throw new InvalidOperationException("Unavailable catalogue"));
        Assert.Equal(503,response.Status);
        Assert.DoesNotContain("customers",response.Body);
    }

    [Theory]
    [InlineData("علي", "name")]
    [InlineData("۱۲۳", "national")]
    [InlineData("٩٨٧", "economic")]
    public async Task SearchUsesOriginalThreeFieldsIncludingInactive(string search,string field)
    {
        var row=new Customer { Id=long.MaxValue,Name=field=="name"?"علی":"نام نمونه",
            NationalIdentifier=field=="national"?"123":"",EconomicNumber=field=="economic"?"987":"",IsActive=false };
        var response=await Get(true,()=>new([new Customer {Id=1,Name="نام دیگر"},row],[]),search);
        Assert.Equal(200,response.Status);
        using var json=JsonDocument.Parse(response.Body);
        var customers=json.RootElement.GetProperty("customers");
        Assert.Equal(1,customers.GetArrayLength());
        Assert.Equal(long.MaxValue.ToString(),customers[0].GetProperty("id").GetString());
        Assert.False(customers[0].GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task EmptySearchKeepsAllDetailsNullMappingAndCoreOrderWithoutMutation()
    {
        var original=new Customer {Id=long.MaxValue,Name="alpha",PersonType=null!,Notes=null!,
            Province="استان",City="شهر",Address="نشانی",Phone="۰۱۲۳",PostalCode="۰۰۱",EconomicNumber="E",IsActive=false};
        var response=await Get(true,()=>new([original,new Customer {Id=1,Name="Alpha"}],[]));
        Assert.Equal(200,response.Status);
        Assert.Equal("no-store",response.Cache);
        using var json=JsonDocument.Parse(response.Body);
        Assert.True(json.RootElement.GetProperty("readOnly").GetBoolean());
        Assert.Equal("local-sql-sandbox",json.RootElement.GetProperty("scope").GetString());
        var customers=json.RootElement.GetProperty("customers");
        Assert.Equal(2,customers.GetArrayLength());
        Assert.Equal("1",customers[0].GetProperty("id").GetString());
        var last=customers[1];
        Assert.Equal(long.MaxValue.ToString(),last.GetProperty("id").GetString());
        Assert.Equal("",last.GetProperty("personType").GetString());
        Assert.Equal("",last.GetProperty("notes").GetString());
        Assert.Equal("۰۱۲۳",last.GetProperty("phone").GetString());
        Assert.Equal("۰۰۱",last.GetProperty("postalCode").GetString());
        Assert.Equal("نشانی",last.GetProperty("address").GetString());
        Assert.Null(original.PersonType);
        Assert.Null(original.Notes);
    }

    [Fact]
    public async Task NoMatchReturnsEmptySuccess()
    {
        var response=await Get(true,()=>new([new Customer {Id=1,Name="نمونه"}],[]),"%_");
        Assert.Equal(200,response.Status);
        using var json=JsonDocument.Parse(response.Body);
        Assert.Equal(0,json.RootElement.GetProperty("customers").GetArrayLength());
    }

    private static async Task<(int Status,string Body,string Cache)> Get(bool allowed,Func<SandboxCatalogRows> read,string search="")
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context=new DefaultHttpContext {RequestServices=services};
        context.Request.QueryString=new QueryString("?search="+Uri.EscapeDataString(search));
        using var body=new MemoryStream();context.Response.Body=body;
        var result=await SandboxCustomerApi.HandleAsync(context,new Authorization(allowed),read);
        await result.ExecuteAsync(context);
        return(context.Response.StatusCode,System.Text.Encoding.UTF8.GetString(body.ToArray()),context.Response.Headers.CacheControl.ToString());
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        private Task<AuthorizationResult> Result()=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Result();}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Result();
    }
}
