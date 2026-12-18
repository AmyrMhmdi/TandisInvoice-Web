using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class ExcelAccountTempTests
{
    [Fact] public void ExportRootUsesExplicitAccountKnownFolderRatherThanInheritedOperatorTemp()
    {
        var runnerLocal=Path.Combine(Path.GetPathRoot(AppContext.BaseDirectory)!,"Users","TandisSandboxRunner","AppData","Local");
        Assert.Equal(Path.Combine(runnerLocal,"Temp"),WebExcelWorkflows.UserExportTempRoot(runnerLocal));
    }
    [Theory][InlineData("")][InlineData("relative")][InlineData(@"\\server\share")]
    public void MissingOrNonLocalKnownFolderCannotFallBackToAnotherUsersTemp(string value)
        =>Assert.Throws<InvalidOperationException>(()=>WebExcelWorkflows.UserExportTempRoot(value));
    [Fact] public void ChangedStoragePathStillProducesOpenableSyntheticSummaryAndBothTaxFiles()
    {
        // Real local XLSX files with synthetic in-memory data; NOT API/runner acceptance.
        var invoice=WebExcelWorkflowTests.Document();var before=JsonSerializer.Serialize(invoice);
        var files=new[]{
            (Name:"synthetic-selected-columns.xlsx",File:WebExcelWorkflows.ExportSnapshot(WebExcelWorkflows.Summary([invoice]),[2,3,10])),
            (Name:"synthetic-tax.xlsx",File:WebExcelWorkflows.Export([invoice],"tax",[],[new(invoice.Id,1,"0000000000123")],"")),
            (Name:"synthetic-tax-complete.xlsx",File:WebExcelWorkflows.Export([invoice],"tax-details",[],[],"12345678901"))};
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../TestOutput/ExcelExportDiagnostics/synthetic-xlsx"));Directory.CreateDirectory(root);
        XNamespace s="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        foreach(var entry in files){var path=Path.Combine(root,Guid.NewGuid().ToString("N")+"-"+entry.Name);File.WriteAllBytes(path,entry.File.Bytes);using var zip=ZipFile.OpenRead(path);
            var sheet=XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());Assert.True(sheet.Descendants(s+"row").Any());
            var styles=XDocument.Load(zip.GetEntry("xl/styles.xml")!.Open());Assert.Contains(styles.Descendants(s+"name"),n=>(string?)n.Attribute("val")=="B Nazanin");
            string Cell(string address){var cell=sheet.Descendants(s+"c").Single(c=>(string?)c.Attribute("r")==address);return cell.Element(s+"v")?.Value??string.Concat(cell.Descendants(s+"t").Select(t=>t.Value));}
            if(entry.Name=="synthetic-selected-columns.xlsx"){Assert.Equal(invoice.InvoiceNumber,Cell("A5"));Assert.Equal(invoice.Customer.Name,Cell("B5"));Assert.Equal("1100000",Cell("C5"));Assert.Equal(3,sheet.Descendants(s+"row").Single(r=>(string?)r.Attribute("r")=="5").Elements(s+"c").Count());}
            if(entry.Name=="synthetic-tax.xlsx"){Assert.Equal("0000000000123",Cell("C5"));Assert.Equal("1100000",Cell("L5"));}
            if(entry.Name=="synthetic-tax-complete.xlsx")Assert.Equal(invoice.InvoiceNumber,Cell("A5"));
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));
    }
}
