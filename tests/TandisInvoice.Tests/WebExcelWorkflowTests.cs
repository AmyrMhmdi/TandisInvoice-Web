using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class WebExcelWorkflowTests
{
    internal static InvoiceDocument Document(long id=1,string number="1010")=>new()
    {
        Id=id,Revision=9007199254740993,InvoiceNumber=number,Status=InvoiceStatus.Issued,Date=new(2026,11,16),TaxBasisPoints=1000,
        Customer=new(){Name="=SUM(A1:A2) خریدار",County="شهرستان تاریخی",NationalIdentifier="0012345678"},CompanySnapshotJson="{\"County\":\"قدیمی\"}",
        Items=[new(){ProductId=7,ProductName="کالای فارسی",Unit="عدد",Sstid="0000000000123",QuantityMicros=1000001,UnitPriceRials=1000000,DiscountRials=1,StoredAmounts=new(1000001,1,1000000,100000,1100000)}],
        Totals=new(1000001,1,1000000,100000,1100000)
    };
    private static XDocument Sheet(ExcelDownload file)
    {using var input=new MemoryStream(file.Bytes);using var zip=new ZipArchive(input,ZipArchiveMode.Read);using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();return XDocument.Load(stream);}
    private static XNamespace S=>"http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static string Value(XDocument sheet,string address)=>sheet.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address).Element(S+"v")!.Value;
    internal static byte[] LegacyFixture(InvoiceDocument d)
    {
        // Canonical V1 import layout differs from the four-heading-row display report.
        using var bytes=new MemoryStream();using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
        {
            void Write(string name,XDocument xml){using var stream=zip.CreateEntry(name).Open();xml.Save(stream);}
            XNamespace r="http://schemas.openxmlformats.org/officeDocument/2006/relationships",p="http://schemas.openxmlformats.org/package/2006/relationships";
            Write("xl/workbook.xml",new(new XElement(S+"workbook",new XAttribute(XNamespace.Xmlns+"r",r),new XElement(S+"sheets",new XElement(S+"sheet",new XAttribute("name","فاکتور کل"),new XAttribute("sheetId",1),new XAttribute(r+"id","rId1"))))));
            Write("xl/_rels/workbook.xml.rels",new(new XElement(p+"Relationships",new XElement(p+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type",r.NamespaceName+"/worksheet"),new XAttribute("Target","worksheets/sheet1.xml")))));
            XElement Row(int n,IEnumerable<string> values)=>new(S+"row",new XAttribute("r",n),values.Select((v,i)=>new XElement(S+"c",new XAttribute("r",((char)('A'+i)).ToString()+n),new XAttribute("t","inlineStr"),new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),v)))));
            var (year,period)=InvoiceDates.ReportingPeriod(d.Date);
            string[] cells=[year.ToString(CultureInfo.InvariantCulture),new[]{"اول","دوم","سوم","چهارم"}[period-1],d.InvoiceNumber!,d.Customer.Name,d.Status==InvoiceStatus.Cancelled?"باطل شده":"اعلام نشده",d.ContractNumber,d.Description,InvoiceDates.ToPersian(d.Date),d.Totals.Net.ToString(CultureInfo.InvariantCulture),d.Totals.Tax.ToString(CultureInfo.InvariantCulture),d.Totals.Final.ToString(CultureInfo.InvariantCulture),(d.TaxBasisPoints/10000m).ToString(CultureInfo.InvariantCulture)];
            Write("xl/worksheets/sheet1.xml",new(new XElement(S+"worksheet",new XElement(S+"sheetData",Row(1,HistoricalSummaryReader.ExpectedHeaders),Row(2,cells)))));
        }
        return bytes.ToArray();
    }
    [Fact] public void OriginalTaxWriterCachesFixedSixDecimalDiscountAndTaxGoldenAmounts()
    {
        var doc=Document();var original=JsonSerializer.Serialize(doc);
        var file=WebExcelWorkflows.Export([doc],"tax",[],[new(doc.Id,1,"0000000000123")],"");var sheet=Sheet(file);
        Assert.Equal("1.000001",Value(sheet,"D5"));Assert.Equal("1000001",Value(sheet,"G5"));Assert.Equal("1",Value(sheet,"H5"));
        Assert.Equal("1000000",Value(sheet,"I5"));Assert.Equal("100000",Value(sheet,"K5"));Assert.Equal("1100000",Value(sheet,"L5"));
        Assert.Equal("inlineStr",(string?)sheet.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")=="C5").Attribute("t"));
        Assert.Equal(original,JsonSerializer.Serialize(doc));
    }
    [Fact] public void IndependentHalfRialAndHalfTaxRoundAwayFromZero()
    {
        var d=Document();d.TaxBasisPoints=5000;d.Items=[d.Items[0] with{QuantityMicros=1,UnitPriceRials=5000000,DiscountRials=0,StoredAmounts=new(5,0,5,3,8)}];d.Totals=new(5,0,5,3,8);
        Assert.Equal("3",Value(Sheet(WebExcelWorkflows.Export([d],"tax",[],[new(1,1,"2720000057757")],"")),"K5"));
        d.TaxBasisPoints=0;d.Items=[d.Items[0] with{UnitPriceRials=500000,StoredAmounts=new(1,0,1,0,1)}];d.Totals=new(1,0,1,0,1);
        Assert.Equal("1",Value(Sheet(WebExcelWorkflows.Export([d],"tax",[],[new(1,1,"2720000057757")],"")),"G5"));
    }
    [Theory] [InlineData("۱۰۱۰")] [InlineData("١٠١٠")] [InlineData("0001010")] [InlineData("1010\0")]
    public void EquivalentNumberSpellingsCannotEvadeDuplicateProtection(string number)
        =>Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Financial([Document(),Document(2,number)]));
    [Fact] public void CancelledInvoiceRemainsInSummaryAndReservedButCannotBeTaxExported()
    {
        var cancelled=Document();cancelled.Status=InvoiceStatus.Cancelled;
        var before=JsonSerializer.Serialize(cancelled);var snapshot=WebExcelWorkflows.Summary([cancelled]);
        Assert.True(snapshot.Rows[0].Cancelled);Assert.False(snapshot.Rows[0].IncludedInSales);Assert.Equal("باطل شده",snapshot.Rows[0].Values[4]);
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([cancelled],"tax",[],[new(1,1,"2720000057757")],""));
        var sheet=Sheet(WebExcelWorkflows.Export([cancelled],"summary",Enumerable.Range(0,12).ToArray(),[],""));
        Assert.Equal("1100000",Value(sheet,"K5"));Assert.Equal("0",Value(sheet,"K7"));
        var preview=WebExcelWorkflows.Preview(LegacyFixture(cancelled));
        Assert.Single(preview.Summary.Rows);Assert.Equal(1,preview.Summary.Cancelled);Assert.Equal(0m,preview.Summary.ValidTotal);Assert.Equal(1010,preview.Summary.Rows[0].Number);
        Assert.Throws<DataValidationException>(()=>InvoiceNumberingRules.Validate(new(2131,4,[new(1,"1010"),new(4,"2130")],[]),new(2131,4,"1010")));
        Assert.Equal(before,JsonSerializer.Serialize(cancelled));
    }
    [Fact] public void SummaryPreservesInt64SnapshotsAndRejectsUnsafeExcelNumericPrecision()
    {
        var d=Document();const long large=9007199254740993;d.TaxBasisPoints=0;d.Items=[d.Items[0] with{QuantityMicros=1000000,UnitPriceRials=large,DiscountRials=0,StoredAmounts=new(large,0,large,0,large)}];d.Totals=new(large,0,large,0,large);
        var statuses=new Dictionary<long,string>{{1,"اعلام نشده"}};
        Assert.Equal(large,WebExcelWorkflows.Summary([d],statuses).Rows[0].Values[10]);
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([d],"summary",Enumerable.Range(0,12).ToArray(),[],"",statuses));
        var preview=WebExcelWorkflows.Preview(LegacyFixture(d));var row=Assert.Single(preview.Summary.Rows);
        Assert.Equal(large,row.Total);Assert.Equal("=SUM(A1:A2) خریدار",row.Cells[3]);Assert.Equal("اعلام نشده",row.Status);
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([d],"tax",[],[new(1,1,"2720000057757")],""));
        d=Document();var file=WebExcelWorkflows.Export([d],"summary",Enumerable.Range(0,12).ToArray(),[],"",statuses);
        Assert.DoesNotContain(Sheet(file).Descendants(S+"f"),f=>f.Value.Contains("SUM(A1:A2)",StringComparison.Ordinal));
    }
    [Fact] public void CorruptStoredFinancialsOverflowAndDraftsNeverProduceTaxOrSummaryDownloads()
    {
        var d=Document();d.Totals=InvoiceTotals.Zero;Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Financial([d]));
        d=Document();d.Status=InvoiceStatus.Draft;Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Financial([d]));
        d=Document();d.Items=[d.Items[0] with{QuantityMicros=long.MaxValue,UnitPriceRials=long.MaxValue}];
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Financial([d]));
    }
    [Fact] public void TaxIdentifiersMustCoverExactRowsAndAgreeForSharedProduct()
    {
        var docs=new[]{Document(),Document(2,"1011")};
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export(docs,"tax",[],[new(1,1,"2720000057757")],""));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export(docs,"tax",[],[new(1,1,"2720000057757"),new(2,1,"0000000000123")],""));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([docs[0]],"tax",[],[new(1,1,"bad")],""));
    }
    [Fact] public void SelectedColumnsKeepWpfOrderAndCannotBeEmptyOrRepeated()
    {
        var d=Document();var file=WebExcelWorkflows.Export([d],"summary",[10,3,2],[],"");
        var heading=Sheet(file).Descendants(S+"row").Single(r=>(string?)r.Attribute("r")=="4");
        Assert.Equal(3,heading.Elements(S+"c").Count());Assert.Equal(HistoricalSummaryReader.ExpectedHeaders[2],heading.Elements(S+"c").First().Value);
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([d],"summary",[],[],""));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export([d],"summary",[2,2],[],""));
    }
    [Fact] public void UploadRejectsExternalRelationshipsDuplicatesAndInvalidPackages()
    {
        Assert.ThrowsAny<Exception>(()=>WebExcelWorkflows.Package([1,2,3]));
        using var output=new MemoryStream();
        using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)){using var writer=new StreamWriter(zip.CreateEntry("_rels/.rels").Open());writer.Write("<Relationships><Relationship TargetMode=\"External\" Target=\"file:///C:/secret\"/></Relationships>");}
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Package(output.ToArray()));
        using var duplicate=new MemoryStream();using(var zip=new ZipArchive(duplicate,ZipArchiveMode.Create,true)){zip.CreateEntry("a.xml");zip.CreateEntry("A.xml");}
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Package(duplicate.ToArray()));
    }
    [Theory] [InlineData(false,"",403)] [InlineData(true,"http://other.invalid",403)]
    public async Task AuthorizationAndOriginRejectBeforeAnyStorage(bool signed,string origin,int expected)
    {
        var c=new DefaultHttpContext();if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"TEST\\staff")],"Windows"));c.Request.Scheme="http";c.Request.Host=new("127.0.0.1:5190");c.Request.Headers.Origin=origin;
        var result=await SandboxExcelApi.SelectedAsync(c,new Auth(signed),new NoSource(),null,false);
        Assert.Equal(expected,((IStatusCodeHttpResult)result).StatusCode);
    }
    [Fact] public void ExpandedWorksheetResourceBudgetIsEnforcedBeforeLegacyReadersAllocatePreviewRows()
    {
        using var output=new MemoryStream();using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true))
        {using var writer=new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml").Open());writer.Write("<worksheet><sheetData>");for(var i=0;i<10001;i++)writer.Write("<row/>");writer.Write("</sheetData></worksheet>");}
        using var budget=new ExcelImportBudget(64*1024,default).Enter();
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Package(output.ToArray()));
    }
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? resource,string policy)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
    private sealed class NoSource:IWebExcelSource
    {public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action)=>throw new Exception("Unauthorized storage access");}
}
