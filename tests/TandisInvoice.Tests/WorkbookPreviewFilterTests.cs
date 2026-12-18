using System.IO;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class WorkbookPreviewFilterTests
{
    private static ExcelPreview Fixture()
    {
        var document=WebExcelWorkflowTests.Document();document.Description="شرح مصنوعی";
        var preview=WebExcelWorkflows.Preview(WebExcelWorkflowTests.LegacyFixture(document));
        HistoricalSummaryRow Row(int excelRow,long number,string name,string date,decimal rate,string status)=>new()
        {
            ExcelRow=excelRow,Year=1405,Period=3,Number=number,Net=1000,Tax=100,Total=1100,Rate=rate,Status=status,
            Cells=["1405","سوم",number.ToString(System.Globalization.CultureInfo.InvariantCulture),name,status,"009","شرح",date,"1000","100","1100",rate.ToString(System.Globalization.CultureInfo.InvariantCulture)]
        };
        return preview with{Summary=preview.Summary with{Rows=[Row(2,1010,"علي كريمي","1405/08/01",0.0925m,"اعلام نشده"),Row(3,1011,"علی کریمی","1405/08/02",0.1m,"باطل شده"),Row(4,1012,"خریدار دیگر","1405/08/03",0.1m,"اعلام شده")]}};
    }

    [Fact] public void CombinedWpfFiltersUseNormalizedTextExactValuesJalaliAndPercentageWithoutMutation()
    {
        var p=Fixture();var before=JsonSerializer.Serialize(p.Summary);
        var query=new WorkbookPreviewQuery([new(3,Text:"علی كريمی"),new(11,From:"۹٫۲۵",To:"9.25"),new(7,From:"۱۴۰۵/۰۸/۰۱",To:"1405/08/01"),new(1,Exact:"سوم")]);
        Assert.Equal(2,Assert.Single(WebExcelWorkflows.PreviewRows(p,query)).ExcelRow);
        Assert.Equal(3,Assert.Single(WebExcelWorkflows.PreviewRows(p,new([new(4,Exact:"باطل شده")]))).ExcelRow);
        Assert.Equal(before,JsonSerializer.Serialize(p.Summary));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.PreviewRows(p,new([new(10,From:"20",To:"10")])));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.PreviewRows(p,new([new(7,From:"1405/13/01")])));
    }

    [Fact] public void SortingPreservesInt64AndStableExcelRowOrderAndResetRestoresFileOrder()
    {
        var p=Fixture();p.Summary.Rows[0].Number=9007199254740993;p.Summary.Rows[1].Number=9007199254740992;p.Summary.Rows[2].Number=9007199254740993;
        Assert.Equal(new[]{3,2,4},WebExcelWorkflows.PreviewRows(p,new(SortColumn:2)).Select(r=>r.ExcelRow));
        Assert.Equal(new[]{2,4,3},WebExcelWorkflows.PreviewRows(p,new(SortColumn:2,Descending:true)).Select(r=>r.ExcelRow));
        Assert.Equal(new[]{2,3,4},WebExcelWorkflows.PreviewRows(p,new()).Select(r=>r.ExcelRow));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.PreviewRows(p,new(SortColumn:12)));
    }

    [Fact] public void PreviewExportUsesTheFilteredRowsAndOrderWithOriginalCancellationRules()
    {
        var p=Fixture();var file=WebExcelWorkflows.ExportPreview(p,[2,10],new([new(4,Exact:"باطل شده")]));
        using var input=new MemoryStream(file.Bytes);using var zip=new ZipArchive(input,ZipArchiveMode.Read);
        using var sheet=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();var xml=XDocument.Load(sheet);XNamespace s="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        string Value(string address)=>xml.Descendants(s+"c").Single(c=>(string?)c.Attribute("r")==address).Element(s+"v")!.Value;
        Assert.Equal("1011",Value("A5"));Assert.Equal("1100",Value("B5"));Assert.Equal("0",Value("B7"));
        Assert.Equal(3,p.Summary.Rows.Count);
    }

    [Fact] public async Task UploadedFilterIsReadOnlyAndRetainsWholeFileChoicesEvenForAnEmptyResult()
    {
        var d=WebExcelWorkflowTests.Document();d.Description="شرح مصنوعی";var bytes=WebExcelWorkflowTests.LegacyFixture(d);
        using var file=new MemoryStream(bytes);using var output=new MemoryStream();
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"))};
        c.Request.ContentType="multipart/form-data; boundary=synthetic";c.Response.Body=output;
        c.Request.Form=new FormCollection(new Dictionary<string,StringValues>{{"query","{\"filters\":[{\"column\":2,\"from\":\"1011\"}]}"}},new FormFileCollection{new FormFile(file,0,bytes.Length,"file","synthetic.xlsx")});
        var result=await SandboxExcelApi.WorkbookAsync("preview",c,new Authorized());await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);using var json=JsonDocument.Parse(output.ToArray());var root=json.RootElement;
        Assert.Equal(0,root.GetProperty("rows").GetArrayLength());Assert.Equal("1",root.GetProperty("totalRows").GetString());
        Assert.Equal("0",root.GetProperty("validTotal").GetString());Assert.Equal("اعلام نشده",root.GetProperty("choices")[4][0].GetString());
        Assert.False(root.GetProperty("persistenceEnabled").GetBoolean());
    }
    private sealed class Authorized:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(AuthorizationResult.Success());
    }
}
