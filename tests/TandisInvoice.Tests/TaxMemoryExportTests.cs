using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class TaxMemoryExportTests
{
    [Theory] [InlineData("tax")] [InlineData("tax-details")]
    public void MemoryTaxPackagesMatchOriginalFormatsWithoutChangingSnapshotsOrStatuses(string kind)
    {
        var docs=new[]{WebExcelWorkflowTests.Document(1,"2131"),WebExcelWorkflowTests.Document(2,"2132")};
        var statuses=new Dictionary<long,string>{{1,"اعلام شده"},{2,"اعلام نشده"}};
        var before=JsonSerializer.Serialize(docs);var statusBefore=JsonSerializer.Serialize(statuses);
        const string identifier="0000000000123",seller="12345678901";
        var ids=docs.Select(d=>new ExcelIdentifier(d.Id,1,new string('۰',10)+"۱۲۳")).ToArray();
        var file=WebExcelWorkflows.Export(docs,kind,[],kind=="tax"?ids:[],seller,statuses);
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../TestOutput/TaxMemoryExports",Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);var original=Path.Combine(root,"original.xlsx");
        if(kind=="tax")new TaxSystemExcelExport().Save(original,TaxSystemExport.Build(docs).Select(r=>r with{ItemIdentifier=identifier}).ToArray());
        else new TaxInvoiceDetailsExcelExport().Save(original,docs,seller);
        File.WriteAllBytes(Path.Combine(root,kind+"-memory.xlsx"),file.Bytes);
        using var expected=ZipFile.OpenRead(original);using var memory=new MemoryStream(file.Bytes,false);
        using var actual=new ZipArchive(memory,ZipArchiveMode.Read);
        Assert.Equal(expected.Entries.Select(e=>e.FullName).Order(),actual.Entries.Select(e=>e.FullName).Order());
        foreach(var part in expected.Entries)
            Assert.True(XNode.DeepEquals(ExcelXml.Load(expected,part.FullName),ExcelXml.Load(actual,part.FullName)),part.FullName);
        XNamespace s=ExcelXml.S;var sheet=ExcelXml.Load(actual,"xl/worksheets/sheet1.xml");
        XElement Cell(string address)=>sheet.Descendants(s+"c").Single(c=>(string?)c.Attribute("r")==address);
        Assert.Equal("2131",ExcelXml.Text(Cell("A5"),[]));Assert.Equal("2132",ExcelXml.Text(Cell("A6"),[]));
        Assert.Contains("B Nazanin",ExcelXml.Load(actual,"xl/styles.xml").ToString());
        Assert.Equal(kind+".xlsx",file.Name);
        if(kind=="tax")
        {
            Assert.Equal(identifier,ExcelXml.Text(Cell("C5"),[]));Assert.Equal("inlineStr",(string?)Cell("C5").Attribute("t"));
            Assert.Equal("1100000",ExcelXml.Text(Cell("L5"),[]));
            Assert.Equal("ROUND(D5*F5,0)",Cell("G5").Element(s+"f")?.Value);
            Assert.Equal("ROUND(I5*J5/100,0)",Cell("K5").Element(s+"f")?.Value);
        }
        else
        {
            Assert.Equal(seller,ExcelXml.Text(Cell("D5"),[]));
            Assert.Equal(docs[0].Customer.Name,ExcelXml.Text(Cell("G5"),[]));
            Assert.Null(Cell("G5").Element(s+"f"));
        }
        Assert.Equal(before,JsonSerializer.Serialize(docs));Assert.Equal(statusBefore,JsonSerializer.Serialize(statuses));
    }
    [Theory]
    [InlineData("tax","identifier")] [InlineData("tax","product-conflict")]
    [InlineData("tax","financial")] [InlineData("tax-details","financial")]
    [InlineData("tax","cancelled")] [InlineData("tax-details","cancelled")]
    public void MemoryTaxExportsKeepExistingIdentifierFinancialAndEligibilityGuards(string kind,string failure)
    {
        var doc=WebExcelWorkflowTests.Document();
        if(failure=="financial")doc.Totals=new(doc.Totals.Gross,doc.Totals.Discount,doc.Totals.Net,doc.Totals.Tax,doc.Totals.Final+1);
        if(failure=="cancelled")doc.Status=InvoiceStatus.Cancelled;
        var docs=failure=="product-conflict"?new[]{doc,WebExcelWorkflowTests.Document(2,"1011")}:new[]{doc};
        var ids=docs.Select(d=>new ExcelIdentifier(d.Id,1,failure=="identifier"?"123456789012":d.Id==2?"0000000000124":"0000000000123")).ToArray();
        var before=JsonSerializer.Serialize(docs);
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Export(docs,kind,[],ids,"12345678901"));
        Assert.Equal(before,JsonSerializer.Serialize(docs));
    }
}
