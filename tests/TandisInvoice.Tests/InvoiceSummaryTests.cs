using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceSummaryTests
{
    private static InvoiceSummaryRow Row(long id, InvoiceStatus status=InvoiceStatus.Draft) =>
        new(id,null,status,long.MaxValue,new DateOnly(2026,11,15),
            new CustomerSnapshot { CustomerId=null,Name="خریدار تاریخی",County="شهرستان قدیمی" },
            new InvoiceTotals(long.MaxValue,0,long.MaxValue,0,long.MaxValue));

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void RejectsUnboundedPages(int size) =>
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryQuery(PageSize:size).Normalize());

    [Fact]
    public void NormalizesSearchUsingCoreAndKeepsLiteralWildcards()
    {
        const string raw="  علي ١۲ %_  ";
        Assert.Equal(PersianInput.SearchKey(raw),new InvoiceSummaryQuery(raw).Normalize().Search);
        Assert.Contains("%_",new InvoiceSummaryQuery(raw).Normalize().Search);
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryQuery("a\0b").Normalize());
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryQuery(new string('a',129)).Normalize());
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryQuery(From:new(2026,2,2),To:new(2026,1,1)).Normalize());
        Assert.Throws<DataValidationException>(()=>new InvoiceSummaryQuery(Status:(InvoiceStatus)99).Normalize());
    }

    [Fact]
    public void KeysetPreservesInt64AndUsesLastRetainedRow()
    {
        var page=InvoiceSummaryPage.Create(new(PageSize:2),[Row(long.MaxValue),Row(long.MaxValue-1),Row(1)]);
        Assert.Equal(2,page.Items.Count);
        Assert.True(page.HasMore);
        Assert.Equal(long.MaxValue-1,page.NextCursor);
        Assert.Equal("شهرستان قدیمی",page.Items[0].Buyer.County);
        var final=InvoiceSummaryPage.Create(new(BeforeId:1,PageSize:2),[Row(0),Row(long.MinValue)]);
        Assert.False(final.HasMore);
        Assert.Null(final.NextCursor);
        Assert.Empty(InvoiceSummaryPage.Create(new(),[]).Items);
    }

    [Fact]
    public void RejectsDuplicateOutOfOrderOrUnboundedResults()
    {
        Assert.Throws<InvalidOperationException>(()=>InvoiceSummaryPage.Create(new(),[Row(2),Row(2)]));
        Assert.Throws<InvalidOperationException>(()=>InvoiceSummaryPage.Create(new(BeforeId:2),[Row(2)]));
        Assert.Throws<InvalidOperationException>(()=>InvoiceSummaryPage.Create(new(PageSize:1),[Row(3),Row(2),Row(1)]));
    }

    [Fact]
    public void DisabledOrInvalidQueryNeverCreatesConnection()
    {
        var called=false;
        var store=new SandboxInvoiceSummaryStore(()=>{called=true;throw new Exception("No SQL permitted");});
        Assert.Throws<InvalidOperationException>(()=>store.Read(new()));
        Assert.Throws<DataValidationException>(()=>store.Read(new(PageSize:0)));
        Assert.False(called);
    }

    [Fact]
    public void ParsesJalaliDatesAndInt64CursorWithoutPrecisionLoss()
    {
        var query=SandboxInvoiceListApi.Parse(new QueryCollection(new Dictionary<string,Microsoft.Extensions.Primitives.StringValues>
        { ["beforeId"]=long.MaxValue.ToString(),["pageSize"]="۲۵",["from"]="1405/01/01",["status"]="Issued" }));
        Assert.Equal(long.MaxValue,query.BeforeId);
        Assert.Equal(25,query.PageSize);
        Assert.Equal(InvoiceDates.ParsePersian("1405/01/01"),query.From);
        Assert.Equal(InvoiceStatus.Issued,query.Status);
    }

    [Fact]
    public async Task AuthorizationRunsBeforeParsingOrStorage()
    {
        var reader=new Reader();
        var result=await Invoke(false,reader,"?pageSize=bad");
        Assert.Equal(403,result.Status);
        Assert.Equal(0,reader.Calls);
    }

    [Theory]
    [InlineData("?pageSize=101")]
    [InlineData("?beforeId=9223372036854775808")]
    [InlineData("?status=Unknown")]
    [InlineData("?from=1405/13/01")]
    public async Task InvalidFiltersNeverReachStorage(string query)
    {
        var reader=new Reader();
        Assert.Equal(400,(await Invoke(true,reader,query)).Status);
        Assert.Equal(0,reader.Calls);
    }

    [Fact]
    public async Task MissingProcedureFailsClosedWithoutDemoFallback()
    {
        var reader=new Reader { Failure=new InvalidOperationException("Not installed") };
        Assert.Equal(503,(await Invoke(true,reader)).Status);
    }

    [Fact]
    public async Task WirePreservesStoredSnapshotsTotalsAndInt64Strings()
    {
        var response=await Invoke(true,new Reader { Rows=[Row(long.MaxValue,InvoiceStatus.Issued),Row(1,InvoiceStatus.Cancelled)] });
        Assert.Equal(200,response.Status);
        using var json=JsonDocument.Parse(response.Body);
        var items=json.RootElement.GetProperty("items");
        var first=items[0];
        Assert.Equal(long.MaxValue.ToString(),first.GetProperty("id").GetString());
        Assert.Equal(long.MaxValue.ToString(),first.GetProperty("revision").GetString());
        Assert.Equal(long.MaxValue.ToString(),first.GetProperty("totals").GetProperty("final").GetString());
        Assert.Equal("0",first.GetProperty("totals").GetProperty("tax").GetString());
        Assert.Equal("شهرستان قدیمی",first.GetProperty("buyer").GetProperty("county").GetString());
        Assert.Equal(JsonValueKind.Null,first.GetProperty("buyer").GetProperty("customerId").ValueKind);
        Assert.True(first.GetProperty("canReopen").GetBoolean());
        Assert.False(items[1].GetProperty("canReopen").GetBoolean());
    }

    private static async Task<(int Status,string Body)> Invoke(bool allowed,Reader reader,string query="")
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context=new DefaultHttpContext { RequestServices=services };
        context.Request.QueryString=new QueryString(query);
        using var body=new MemoryStream();context.Response.Body=body;
        var result=await SandboxInvoiceListApi.HandleAsync(context,new Authorization(allowed),reader);
        await result.ExecuteAsync(context);
        return(context.Response.StatusCode,System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
    private sealed class Reader:ISandboxInvoiceSummaryReader
    {
        public int Calls {get;private set;}
        public IReadOnlyList<InvoiceSummaryRow> Rows {get;init;}=[];
        public Exception? Failure {get;init;}
        public IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery query)
        { Calls++;if(Failure is {} error)throw error;return Rows; }
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        private Task<AuthorizationResult> Result()=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        { Assert.Equal(SandboxDraftApi.Policy,policyName);return Result(); }
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Result();
    }
}
