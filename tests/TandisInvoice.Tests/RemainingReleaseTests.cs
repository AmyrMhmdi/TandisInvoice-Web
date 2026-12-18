using System.IO;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;
public sealed class RemainingReleaseTests
{
    private static string WorkbookText(InvoicePrintProjection.Sheet sheet){using var stream=new MemoryStream(InvoicePrintExcelApi.CreateBytes(sheet));using var zip=new ZipArchive(stream);using var reader=new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());return reader.ReadToEnd();}
    [Fact] public void SavedFormatMarkerPreservesLegacyAndHistoricalOutputWhileNewIssuesHideOnlySupplementaryFields()
    {
        var old=WebExcelWorkflowTests.Document(901,"8901");old.ContractNumber="CONTRACT-RETAIN";old.Description="DESCRIPTION-RETAIN";old.Notes="CUSTOMER-NOTES";
        var before=JsonSerializer.Serialize(old);var legacy=InvoicePrintProjection.Create(old);
        Assert.False(legacy.HideSupplementaryFields);Assert.Contains("CONTRACT-RETAIN",WorkbookText(legacy));Assert.Contains("DESCRIPTION-RETAIN",WorkbookText(legacy));
        var current=old with{CompanySnapshotJson=InvoicePrintFormat.StampNewIssue(old.CompanySnapshotJson)};
        // Persist/reopen through the existing invoice serializer, not date/number cutoffs.
        current=JsonSerializer.Deserialize<InvoiceDocument>(JsonSerializer.Serialize(current))!;
        var printed=InvoicePrintProjection.Create(current);
        Assert.True(printed.HideSupplementaryFields);Assert.Equal(old.ContractNumber,printed.Contract);Assert.Equal(old.Description,printed.Description);
        var xml=WorkbookText(printed);Assert.DoesNotContain("CONTRACT-RETAIN",xml);Assert.DoesNotContain("DESCRIPTION-RETAIN",xml);Assert.Contains("CUSTOMER-NOTES",xml);
        Assert.Equal(legacy.Totals,printed.Totals);Assert.Equal(legacy.Rows.SelectMany(x=>x),printed.Rows.SelectMany(x=>x));Assert.Equal(before,JsonSerializer.Serialize(old));
        Assert.True(InvoicePrintProjection.Create(current with{Revision=current.Revision+1,Description="changed"}).HideSupplementaryFields);
        Assert.False(legacy.HideSupplementaryFields);Assert.DoesNotContain(InvoicePrintFormat.VersionKey,printed.Seller.Keys);
        Assert.Throws<DataValidationException>(()=>InvoicePrintFormat.HideSupplementaryFields("{\"TandisPrintFormatVersion\":99}"));
        var historical=new HistoricalSummaryRow{ExcelRow=1,Cells=["1405","اول","1994","خریدار","","قرارداد","شرح","1405/01/01","100","10","110","0.1"]};
        Assert.False(InvoicePrintProjection.Historical(historical,null).HideSupplementaryFields);
    }
    [Fact] public void MultiValueAndNumericRangesKeepAndSemanticsAndExactFinancialTotals()
    {
        var a=WebExcelWorkflowTests.Document(901,"8901");a.Customer.Name="الف";
        var b=DraftSaveApplication.Detach(a);b.Id=902;b.InvoiceNumber="8902";b.Customer.Name="ب";
        var state=new TandisInvoice.Infrastructure.Excel.ExcelPersistentState(new(0,null,null,null),[],[],[],[],[],null);
        var snapshot=UnifiedInvoiceReport.Create([a,b],state);
        var min=a.Totals.Final.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(2,UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(3,Values:["الف","ب"]),new(10,From:min,To:min)])).Count);
        Assert.Empty(UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(10,From:(a.Totals.Final+1).ToString())])));
        Assert.Throws<DataValidationException>(()=>UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(10,From:"invalid")])));
    }
    [Fact] public async Task InvoiceListChoicesCoverEntireDatasetAndFiltersRunBeforeKeysetPagination()
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"staff")],"test"))};
        context.Request.QueryString=new QueryString("?facets=1&pageSize=1&names=%5B%22B%22%5D");context.Response.Body=new MemoryStream();
        var source=new Reader();await (await SandboxInvoiceListApi.HandleAsync(context,new Authorization(),source)).ExecuteAsync(context);
        Assert.Equal(200,context.Response.StatusCode);
        using var json=JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());var root=json.RootElement;
        Assert.Equal("2",Assert.Single(root.GetProperty("items").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(3,root.GetProperty("choices").GetProperty("names").GetArrayLength());Assert.True(source.AllRead);Assert.Equal(0,source.PageReads);
    }
    private sealed class Reader:ISandboxInvoiceSummaryReader
    {
        public bool AllRead;public int PageReads;
        public IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery query){PageReads++;throw new Exception("Page must not supply complete filter choices");}
        public IReadOnlyList<InvoiceSummaryRow> ReadAll(InvoiceSummaryQuery query){AllRead=true;return new[]{(3L,"A"),(2L,"B"),(1L,"C")}.Select(x=>new InvoiceSummaryRow(x.Item1,x.Item1.ToString(),InvoiceStatus.Issued,1,new(2026,11,28),new(){Name=x.Item2},InvoiceTotals.Zero)).ToArray();}
    }
    private sealed class Authorization:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,string p)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,IEnumerable<IAuthorizationRequirement> p)=>Task.FromResult(AuthorizationResult.Success());
    }
}
