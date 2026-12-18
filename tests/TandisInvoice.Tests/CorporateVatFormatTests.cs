using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class CorporateVatFormatTests
{
    [Theory]
    [InlineData("0.1",9)]
    [InlineData("0",9)]
    [InlineData("1",9)]
    [InlineData("0.1000000000001",9)]
    [InlineData("0.105",164)]
    [InlineData("0.0925",164)]
    public void RateDisplayHasNoIntegerDecimalDotAndRetainsOriginalFractionAndLifecycleStyle(string text,int expectedFormat)
    {
        XNamespace s="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rate=decimal.Parse(text,CultureInfo.InvariantCulture);var values=new object?[12];values[11]=rate;
        var headers=Enumerable.Repeat("ستون",12).ToArray();
        var snapshot=new SummaryExportSnapshot(headers,[new(values,false,true),new(values,true,false),new(values,false,false)]);
        using var bytes=new MemoryStream(new InvoiceSummaryExcelExport().CreateBytes(snapshot,[11]));using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);
        XDocument Part(string path){using var stream=zip.GetEntry(path)!.Open();return XDocument.Load(stream);}
        var styles=Part("xl/styles.xml").Root!.Element(s+"cellXfs")!.Elements().ToArray();var sheet=Part("xl/worksheets/sheet1.xml");
        for(var i=0;i<3;i++)
        {
            var cell=sheet.Descendants(s+"c").Single(c=>(string?)c.Attribute("r")=="A"+(i+5));
            Assert.Null(cell.Attribute("t"));Assert.Equal(text,cell.Element(s+"v")!.Value);
            var format=styles[(int)cell.Attribute("s")!];Assert.Equal(expectedFormat,(int)format.Attribute("numFmtId")!);
            Assert.Equal(new[]{0,3,4}[i],(int)format.Attribute("fillId")!);Assert.Equal(i==1?2:0,(int)format.Attribute("fontId")!);
        }
        Assert.DoesNotContain(sheet.Descendants(s+"f"),f=>f.Value.Contains("100",StringComparison.Ordinal));
    }
}
