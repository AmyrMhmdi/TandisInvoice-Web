using System.Data;
using System.IO;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class DashboardTests
{
    private static InvoiceSummaryRow Row(long id,InvoiceStatus status=InvoiceStatus.Issued,string? number=null,long net=100,long tax=10,long? final=null)=>
        new(id,number??id.ToString(System.Globalization.CultureInfo.InvariantCulture),status,long.MaxValue,new(2026,11,18),
            new CustomerSnapshot{Name="نام خریدار ذخیره‌شده",County="شهرستان تاریخی"},new(net,0,net,tax,final??checked(net+tax)));
    private static HistoricalSummaryRow History(long number,string status="اعلام نشده",long net=100,long tax=10,long? final=null)=>
        new(){ExcelRow=5,Cells=Enumerable.Repeat("",12).ToArray(),Number=number,Net=net,Tax=tax,Total=final??checked(net+tax),Status=status,Source=SummaryRecordSource.Historical};

    [Fact] public void FinalWpfIdentityAndFinancialQuarantineRulesUseFullSavedSnapshot()
    {
        var invoices=new[]{Row(1,InvoiceStatus.Draft,"123"),Row(2,number:"100"),Row(3,InvoiceStatus.Cancelled,"101",200,20),
            Row(4,number:"۱۰۲",net:300,tax:30),Row(5,number:"00102",net:400,tax:40),Row(6,number:"bad"),
            Row(7,number:"103",final:999),Row(8,number:"104") with{Totals=new(10,0,11,0,11)}};
        var duplicate=History(205,net:50,tax:5);duplicate.IsDuplicate=true;
        var rejected=History(206);rejected.Issues.Add(new(5,"K","rejected synthetic row"));
        var historical=new[]{History(200,"اعلام شده",1000,100),History(201,"باطل شده",2000,200),History(100,net:500,tax:50),
            History(202,"unknown"),History(203,net:-1,tax:1),History(204,final:99),duplicate,rejected,History(207,net:100,tax:0)};
        var result=DashboardProjection.Create(invoices,historical);
        Assert.Equal(13,result.RecordedCount);Assert.Equal(1200m,result.ValidSalesRials);
        Assert.Equal(1,result.DraftCount);Assert.Equal(6,result.IssuedCount);Assert.Equal(1,result.CancelledCount);
        Assert.Equal(2,result.ConflictingNumbers);Assert.Equal(new long[]{8,7,6,5,4},result.RecentInvoices.Select(r=>r.Id));
        Assert.Equal("نام خریدار ذخیره‌شده",result.RecentInvoices[0].Buyer.Name);
        Assert.Equal("شهرستان تاریخی",result.RecentInvoices[0].Buyer.County);
        Assert.Equal(999,invoices[6].Totals.Final);Assert.Equal(11,invoices[7].Totals.Net);
        Assert.False(historical[0].IsDuplicate);Assert.True(duplicate.IsDuplicate);Assert.Single(rejected.Issues);
    }
    [Fact] public void TotalsCanExceedInt64WithoutFloatingPointOrLoss()
    {
        var s=DashboardProjection.Create([Row(long.MaxValue,number:"1",net:long.MaxValue,tax:0),Row(2,number:"2",net:long.MaxValue,tax:0)],[History(3,net:long.MaxValue,tax:0)]);
        Assert.Equal(27670116110564327421m,s.ValidSalesRials);Assert.Equal(3,s.RecordedCount);
        Assert.Equal(long.MaxValue,s.RecentInvoices[0].Id);
    }
    [Fact] public void CancelledAndDigitAliasNumbersStayCountedReservedAndExcludedWithoutMutation()
    {
        var a=Row(1,InvoiceStatus.Cancelled,"1010");var b=Row(2,number:"٠٠١٠١٠");
        var s=DashboardProjection.Create([a,b],[]);
        Assert.Equal(1,s.RecordedCount);Assert.Equal(0,s.ValidSalesRials);Assert.Equal(1,s.ConflictingNumbers);
        Assert.Equal("1010",a.Number);Assert.Equal("٠٠١٠١٠",b.Number);Assert.Equal(InvoiceStatus.Cancelled,a.Status);
    }
    [Fact] public void EveryKeysetPageContributesToTotalsAndRecentOrdering()
    {
        var source=Enumerable.Range(1,205).Select(i=>Row(long.MaxValue-i,number:i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var queries=new List<InvoiceSummaryQuery>();
        var all=SandboxDashboardStore.ReadAll(q=>{queries.Add(q);return source.Where(r=>q.BeforeId is null||r.Id<q.BeforeId).Take(q.PageSize+1).ToArray();});
        var result=DashboardProjection.Create(all,[]);
        Assert.Equal(3,queries.Count);Assert.All(queries,q=>Assert.Equal(100,q.PageSize));
        Assert.Equal(long.MaxValue-100,queries[1].BeforeId);Assert.Equal(long.MaxValue-200,queries[2].BeforeId);
        Assert.Equal(205,result.RecordedCount);Assert.Equal(22550m,result.ValidSalesRials);Assert.Equal(5,result.RecentInvoices.Count);
        Assert.Equal(long.MaxValue-1,result.RecentInvoices[0].Id);
    }
    [Fact] public void EmptyIsZeroButAmbiguousOrUnstableSourceFailsClosed()
    {
        var empty=DashboardProjection.Create([],[]);Assert.Equal(0,empty.RecordedCount);Assert.Equal(0,empty.ValidSalesRials);Assert.Empty(empty.RecentInvoices);
        Assert.Throws<DataException>(()=>DashboardProjection.Create([Row(1),Row(1)],[]));
        Assert.Throws<InvalidOperationException>(()=>SandboxDashboardStore.ReadAll(_=>[Row(2),Row(2)]));
        var opened=false;Assert.Throws<InvalidOperationException>(()=>new SandboxDashboardStore(()=>{opened=true;throw new Exception();}).Read());Assert.False(opened);
    }
    [Theory] [InlineData(false,true)] [InlineData(true,false)]
    public async Task MissingIdentityOrAuthorizationNeverReadsStorage(bool signed,bool allowed)
    {var r=new Reader();var result=await Invoke(r,signed,allowed);Assert.Equal(403,result.Status);Assert.Equal(0,r.Calls);}
    [Fact] public async Task StorageErrorIsUnavailableAndNeverInventsZeroOrDemoTotals()
    {var result=await Invoke(new Reader{Failure=new DataException("synthetic unavailable")});Assert.Equal(503,result.Status);Assert.DoesNotContain("validSalesRials",result.Body);}
    [Fact] public async Task WirePreservesLargeTotalsIdsStatusesLegacyDateAndReadonlyActions()
    {
        var invoice=Row(long.MaxValue,net:long.MaxValue,tax:0) with{Date=new(1,1,1)};
        var snapshot=DashboardProjection.Create([invoice],[History(1,net:long.MaxValue,tax:0)]);
        var result=await Invoke(new Reader{Value=snapshot});Assert.Equal(200,result.Status);
        using var json=JsonDocument.Parse(result.Body);var root=json.RootElement;
        Assert.Equal("18446744073709551614",root.GetProperty("validSalesRials").GetString());
        Assert.Equal("2",root.GetProperty("recordedCount").GetString());Assert.False(root.GetProperty("canCreateDraft").GetBoolean());
        Assert.True(root.GetProperty("readOnly").GetBoolean());var recent=root.GetProperty("recent")[0];
        Assert.Equal(long.MaxValue.ToString(),recent.GetProperty("id").GetString());Assert.Equal(long.MaxValue.ToString(),recent.GetProperty("revision").GetString());
        Assert.Equal("Issued",recent.GetProperty("status").GetString());Assert.Equal(JsonValueKind.Null,recent.GetProperty("persianDate").ValueKind);
        Assert.Equal("نام خریدار ذخیره‌شده",recent.GetProperty("customerName").GetString());
        Assert.Equal("no-store",result.Cache);
    }
    private static async Task<(int Status,string Body,string Cache)> Invoke(Reader reader,bool signed=true,bool allowed=true)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext{RequestServices=services};if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"staff")],"Windows"));
        using var body=new MemoryStream();c.Response.Body=body;
        var result=await SandboxDashboardApi.HandleAsync(c,new Auth(allowed),reader,new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"SandboxDraft:Enabled","true"},{"SandboxDraft:WritesEnabled","false"}}).Build());
        await result.ExecuteAsync(c);return(c.Response.StatusCode,Encoding.UTF8.GetString(body.ToArray()),c.Response.Headers.CacheControl.ToString());
    }
    private sealed class Reader:ISandboxDashboardReader
    {public int Calls;public DashboardSnapshot Value=DashboardProjection.Create([],[]);public Exception? Failure;public DashboardSnapshot Read(){Calls++;if(Failure is {} e)throw e;return Value;}}
    private sealed class Auth(bool allowed):IAuthorizationService
    {public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string n)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());}
}
