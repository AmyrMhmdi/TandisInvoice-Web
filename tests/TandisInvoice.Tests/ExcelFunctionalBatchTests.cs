using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class ExcelFunctionalBatchTests
{
    [Fact] public async Task ReadOnlyReportHasAllWpfColumnsExactIdsCountsAndPreservedCancelledSnapshot()
    {
        var d=WebExcelWorkflowTests.Document(9007199254740993,"1010");d.Status=InvoiceStatus.Cancelled;
        d.ContractNumber="قرارداد قدیمی";d.Description="شرح تاریخی";
        var before=DraftStorageJson.Encode(d);
        var source=new Source(d);var reader=new Reader(d);
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=Context(services);using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxExcelApi.ListAsync(c,new Auth(true),reader,source);await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);
        using var json=JsonDocument.Parse(output.ToArray());var row=json.RootElement.GetProperty("items")[0];
        Assert.Equal("9007199254740993",row.GetProperty("id").GetString());
        Assert.Equal("9007199254740993",row.GetProperty("revision").GetString());
        Assert.Equal("Cancelled",row.GetProperty("status").GetString());Assert.Equal("1",row.GetProperty("itemCount").GetString());
        var values=row.GetProperty("summaryValues");Assert.Equal(12,values.GetArrayLength());
        Assert.Equal("1010",values[2].GetString());Assert.Equal("باطل شده",values[4].GetString());
        Assert.Equal("قرارداد قدیمی",values[5].GetString());Assert.Equal("شرح تاریخی",values[6].GetString());
        Assert.Equal("1000000",values[8].GetString());Assert.Equal("100000",values[9].GetString());
        Assert.Equal("1100000",values[10].GetString());Assert.Equal("10%",values[11].GetString());
        Assert.Equal("شهرستان تاریخی",row.GetProperty("buyer").GetProperty("county").GetString());
        Assert.Equal(before,DraftStorageJson.Encode(d));Assert.Equal(1,source.Calls);
    }
    [Theory][InlineData("summary")][InlineData("tax")]
    public async Task OrdinaryReadOnlyDownloadNeedsNoUploadTemplateBackupOrWriteGate(string kind)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=Context(services);var document=WebExcelWorkflowTests.Document();var before=DraftStorageJson.Encode(document);
        var request=new ExcelRequest([new(document.Id,document.Revision)],kind,Enumerable.Range(0,12).ToArray(),[new(document.Id,1,"0000000000123")]);
        c.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(request,SandboxDraftApi.WireJson));
        var result=await SandboxExcelApi.SelectedAsync(c,new Auth(true),new Source(document),null,true,null);
        var file=Assert.IsType<FileContentHttpResult>(result);
        Assert.True(file.FileContents.Length>0);Assert.Equal(kind=="tax"?"جزئیات مؤدیان.xlsx":kind+".xlsx",file.FileDownloadName);
        Assert.Equal(before,DraftStorageJson.Encode(document));
    }
    [Fact] public async Task UnauthorizedReportNeverCallsStorage()
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=Context(services);var d=WebExcelWorkflowTests.Document();var reader=new Reader(d);var source=new Source(d);
        var result=await SandboxExcelApi.ListAsync(c,new Auth(false),reader,source);await result.ExecuteAsync(c);
        Assert.Equal(403,c.Response.StatusCode);Assert.Equal(0,reader.Calls);Assert.Equal(0,source.Calls);
    }
    [Fact] public void PercentageDisplayKeepsCoreRatePrecisionAndDoesNotGroupIdentifiersOrChangeExportValues()
    {
        object?[] values=[1405,"سوم","1010","خریدار","اعلام نشده","009","شرح","1405/08/25",1000000L,100000L,1100000L,0.1025m];
        var shown=WebExcelWorkflows.DisplayValues(values);
        Assert.Equal("10.25%",shown[11]);Assert.Equal("009",shown[5]);Assert.Equal("1100000",shown[10]);
        Assert.Equal(0.1025m,values[11]);Assert.Equal("1010",shown[2]);
    }
    private static DefaultHttpContext Context(IServiceProvider services)=>new(){RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"))};
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
    private sealed class Reader(InvoiceDocument d):ISandboxInvoiceSummaryReader
    {
        public int Calls;
        public IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery query){Calls++;return [new(d.Id,d.InvoiceNumber,d.Status,d.Revision,d.Date,d.Customer,d.Totals)];}
    }
    private sealed class Source(InvoiceDocument d):IWebExcelSource
    {
        public int Calls;
        public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action)
        {Calls++;Assert.Single(selected);Assert.Equal(d.Revision,selected[0].Revision);return action(new([d],new Dictionary<long,string>{{d.Id,"اعلام نشده"}}));}
    }
}
