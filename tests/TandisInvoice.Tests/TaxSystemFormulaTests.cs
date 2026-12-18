using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class TaxSystemFormulaTests
{
    [Fact]
    public void ServiceIdentifiersUseWholeNumberFormatAndProtectExcelPrecision()
    {
        Assert.Equal(999999999999999L,TaxSystemExcelExport.IdentifierValue("999999999999999"));
        Assert.Equal("1234567890123456",TaxSystemExcelExport.IdentifierValue("1234567890123456"));
        using var output=new Output();new TaxSystemExcelExport().Save(output.FileName,[Row() with {ItemIdentifier="2720000057757"}]);
        using var zip=ZipFile.OpenRead(output.FileName);var sheet=Sheet(output.FileName);var cell=Cell(sheet,"C5");
        Assert.Null(cell.Attribute("t"));Assert.Equal("2720000057757",cell.Element(S+"v")!.Value);
        var styles=ExcelXml.Load(zip,"xl/styles.xml");var format=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)cell.Attribute("s")!);Assert.Equal("1",(string?)format.Attribute("numFmtId"));
        Assert.True((decimal)sheet.Descendants(S+"col").Single(c=>(string?)c.Attribute("min")=="3").Attribute("width")!>=20);
        Assert.Empty(sheet.Descendants(S+"pane"));
    }
    private static readonly XNamespace S=ExcelXml.S;
    private static TaxExportRow Row(long quantity=105500000,long fee=1850000,long discount=0,int rate=1000)
    {
        var amounts=InvoiceCalculator.Calculate(new InvoiceLine {QuantityMicros=quantity,UnitPriceRials=fee,DiscountRials=discount},rate);
        return new(1,3,1,"0002145","=literal description","0000000000123",quantity/1000000m,"متر مربع",fee,amounts,rate/100m);
    }
    private sealed class Output : IDisposable
    {
        public string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisTaxFormulas",Guid.NewGuid().ToString("N"));
        public string FileName=>Path.Combine(Root,"formulas.xlsx");
        public Output()=>Directory.CreateDirectory(Root);
        public void Dispose()=>Directory.Delete(Root,true);
    }
    private static XDocument Sheet(string file) {using var zip=ZipFile.OpenRead(file);return ExcelXml.Load(zip,"xl/worksheets/sheet1.xml");}
    private static XElement Cell(XDocument sheet,string address)=>sheet.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);

    [Fact]
    public void FormulaReferencesCachesAndAutomaticCalculationRemainNumericAndFormulaSafe()
    {
        using var output=new Output();var rows=new[]{Row(),Row(1250000,101,1,950) with {InvoiceId=2,InvoiceNumber="0002146"}};
        new TaxSystemExcelExport().Save(output.FileName,rows);var sheet=Sheet(output.FileName);
        for(var i=0;i<rows.Length;i++)
        {
            var n=i+5;var values=rows[i].Amounts;
            var expected=new Dictionary<string,(string Formula,long Amount)> {
                ["G"]=($"ROUND(D{n}*F{n},0)",values.Gross),["I"]=($"G{n}-H{n}",values.Net),
                ["K"]=($"ROUND(I{n}*J{n}/100,0)",values.Tax),["L"]=($"I{n}+K{n}",values.Final)};
            foreach(var (column,value) in expected)
            {
                var cell=Cell(sheet,column+n);Assert.Equal(value.Formula,cell.Element(S+"f")!.Value);
                Assert.Equal(value.Amount.ToString(CultureInfo.InvariantCulture),cell.Element(S+"v")!.Value);Assert.Null(cell.Attribute("t"));
            }
            foreach(var column in "DFHJ") {Assert.Null(Cell(sheet,$"{column}{n}").Element(S+"f"));Assert.Null(Cell(sheet,$"{column}{n}").Attribute("t"));}
            foreach(var column in "ABCE")Assert.Null(Cell(sheet,$"{column}{n}").Element(S+"f"));
        }
        Assert.Equal("105.5",Cell(sheet,"D5").Element(S+"v")!.Value);
        Assert.Equal("0000000000123",ExcelXml.Text(Cell(sheet,"C5"),[]));Assert.Equal("inlineStr",(string?)Cell(sheet,"C5").Attribute("t"));
        Assert.Equal("=literal description",ExcelXml.Text(Cell(sheet,"B5"),[]));
        using var zip=ZipFile.OpenRead(output.FileName);var calculation=ExcelXml.Load(zip,"xl/workbook.xml").Root!.Element(S+"calcPr")!;
        Assert.Equal("auto",(string?)calculation.Attribute("calcMode"));
        foreach(var name in new[]{"fullCalcOnLoad","forceFullCalc","calcOnSave","fullPrecision"})Assert.Equal("1",(string?)calculation.Attribute(name));
    }

    [Fact]
    public void EntireWorksheetUsesNazaninCenteredCellsAndNativeNumberFormats()
    {
        using var output=new Output();new TaxSystemExcelExport().Save(output.FileName,[Row()]);using var zip=ZipFile.OpenRead(output.FileName);
        var styles=ExcelXml.Load(zip,"xl/styles.xml");var fonts=styles.Root!.Element(S+"fonts")!.Elements().ToArray();
        Assert.All(fonts,font=> {Assert.Equal("B Nazanin",(string?)font.Element(S+"name")!.Attribute("val"));Assert.NotNull(font.Element(S+"b"));Assert.Equal("11",(string?)font.Element(S+"sz")!.Attribute("val"));});
        var formats=styles.Root.Element(S+"cellXfs")!.Elements().ToArray();
        Assert.All(formats,format=>
        {
            Assert.InRange((int)format.Attribute("fontId")!,0,fonts.Length-1);var alignment=format.Element(S+"alignment")!;
            Assert.Equal("center",(string?)alignment.Attribute("horizontal"));Assert.Equal("center",(string?)alignment.Attribute("vertical"));Assert.Equal("1",(string?)alignment.Attribute("wrapText"));
        });
        Assert.Empty(styles.Descendants(S+"numFmt"));Assert.Equal("1",(string?)formats[2].Attribute("numFmtId"));Assert.Equal("0",(string?)formats[3].Attribute("numFmtId"));
        var sheet=Sheet(output.FileName);Assert.Equal("0",(string?)sheet.Descendants(S+"sheetView").Single().Attribute("rightToLeft"));
        Assert.All(sheet.Descendants(S+"row"),row=>Assert.True((int)row.Attribute("ht")!>=30));
        Assert.Equal(12,sheet.Descendants(S+"col").Count());Assert.All(sheet.Descendants(S+"c"),cell=>Assert.InRange((int)cell.Attribute("s")!,0,formats.Length-1));
        Assert.Equal("Ks=Is*J\nJ : نرخ مالیات بر ارزش افزوده\nIs : مبلغ بعد از تخفیف",ExcelXml.Text(Cell(sheet,"K4"),[]));
        // Localization is formatting only. Machine-readable numeric literals stay ASCII.
        Assert.All(sheet.Descendants(S+"v"),v=>Assert.All(v.Value,c=>Assert.True(char.IsAsciiDigit(c) || c=='.')));
        Assert.Equal(4,styles.Descendants(S+"border").Last().Elements().Count());
    }

    [Theory]
    [InlineData("100",1850000,1000)]
    [InlineData("105.5",1850000,1000)]
    [InlineData("0.5",1850000,1000)]
    [InlineData("108.25",1850000,950)]
    [InlineData("125.75",1850000,1000)]
    [InlineData("1.234567",1850000,1000)]
    [InlineData("1",0,0)]
    [InlineData("1",123456789012345,1000)]
    public void IntegersZeroFractionsAndLargeRialsUseNativeFormatsWithoutLiteralDecimalSeparators(string quantity,long fee,int rate)
    {
        var row=Row(InvoiceCalculator.ParseQuantity(quantity),fee,rate:rate);using var output=new Output();new TaxSystemExcelExport().Save(output.FileName,[row]);
        var sheet=Sheet(output.FileName);using var zip=ZipFile.OpenRead(output.FileName);var styles=ExcelXml.Load(zip,"xl/styles.xml");
        var formats=styles.Root!.Element(S+"cellXfs")!.Elements().ToArray();Assert.Empty(styles.Descendants(S+"numFmt"));
        var expected=new Dictionary<char,decimal> {{'D',row.Quantity},{'F',row.Fee},{'G',row.Amounts.Gross},{'H',row.Amounts.Discount},{'I',row.Amounts.Net},{'J',row.VatPercent},{'K',row.Amounts.Tax},{'L',row.Amounts.Final}};
        foreach(var (column,number) in expected)
        {
            var cell=Cell(sheet,$"{column}5");Assert.Null(cell.Attribute("t"));
            Assert.Equal(number,decimal.Parse(cell.Element(S+"v")!.Value,CultureInfo.InvariantCulture));
            var format=formats[(int)cell.Attribute("s")!];Assert.Equal(column is 'D' or 'J' ? 0 : 1,(int)format.Attribute("numFmtId")!);
            if(column is 'D' or 'F' or 'H' or 'J')Assert.Null(cell.Element(S+"f"));else Assert.NotNull(cell.Element(S+"f"));
        }
        Assert.Equal(quantity,Cell(sheet,"D5").Element(S+"v")!.Value);
        Assert.Equal("0000000000123",ExcelXml.Text(Cell(sheet,"C5"),[]));Assert.Equal("inlineStr",(string?)Cell(sheet,"C5").Attribute("t"));
        var root=Environment.GetEnvironmentVariable("TANDIS_SAMANEH_FORMAT_FIXTURE");
        if(root is not null) {Directory.CreateDirectory(root);File.Copy(output.FileName,Path.Combine(root,$"number-{quantity}-{fee}-{rate}.xlsx"),true);}
    }

    [Theory]
    [InlineData(500000,1,0,1000,1,0,1)]
    [InlineData(1000000,5,0,1000,5,1,6)]
    [InlineData(1250000,101,1,950,126,12,137)]
    [InlineData(1,500000,0,10000,1,1,2)]
    public void HalfRialRoundingAndSixDecimalQuantitiesPreserveVerifiedCaches(long quantity,long fee,long discount,int rate,long gross,long tax,long final)
    {
        var row=Row(quantity,fee,discount,rate);using var output=new Output();new TaxSystemExcelExport().Save(output.FileName,[row]);var sheet=Sheet(output.FileName);
        Assert.Equal(gross.ToString(CultureInfo.InvariantCulture),Cell(sheet,"G5").Element(S+"v")!.Value);
        Assert.Equal(tax.ToString(CultureInfo.InvariantCulture),Cell(sheet,"K5").Element(S+"v")!.Value);
        Assert.Equal(final.ToString(CultureInfo.InvariantCulture),Cell(sheet,"L5").Element(S+"v")!.Value);
        Assert.Equal((quantity/1000000m).ToString("0.######",CultureInfo.InvariantCulture),Cell(sheet,"D5").Element(S+"v")!.Value);
    }

    [Theory]
    [InlineData("gross")][InlineData("net")][InlineData("tax")][InlineData("final")][InlineData("quantity")][InlineData("rate")]
    public void MismatchedFormulaSourcesOrCachesNeverPublishAWorkbook(string kind)
    {
        var row=Row();row=kind switch {
            "gross"=>row with {Amounts=row.Amounts with {Gross=1}},"net"=>row with {Amounts=row.Amounts with {Net=1}},
            "tax"=>row with {Amounts=row.Amounts with {Tax=1}},"final"=>row with {Amounts=row.Amounts with {Final=1}},
            "quantity"=>row with {Quantity=1.0000001m},_=>row with {VatPercent=10.001m}};
        using var output=new Output();Assert.Throws<DataValidationException>(()=>new TaxSystemExcelExport().Save(output.FileName,[row]));Assert.Empty(Directory.GetFiles(output.Root));
    }

    [Fact]
    public void RecalculationFixtureKeepsSnapshotsAndProvidesIndependentEditExpectations()
    {
        var rows=new[]{Row(),Row(500000,1),Row(1000000,5),Row(1250000,101,1,950)};
        var before=JsonSerializer.Serialize(rows);using var output=new Output();new TaxSystemExcelExport().Save(output.FileName,rows);
        Assert.Equal(before,JsonSerializer.Serialize(rows));
        var target=Environment.GetEnvironmentVariable("TANDIS_SAMANEH_FORMULA_FIXTURE");if(target is null)return;
        Directory.CreateDirectory(target);File.Copy(output.FileName,Path.Combine(target,"original.xlsx"),true);
        var cases=new[]{
            new {Name="quantity-and-price",Row=5,Inputs=new Dictionary<string,decimal>{{"D5",106.75m},{"F5",1950001m},{"H5",1000m},{"J5",9.5m}},Expected=Row(106750000,1950001,1000,950).Amounts},
            new {Name="gross-half-rial",Row=6,Inputs=new Dictionary<string,decimal>{{"D6",0.25m},{"F6",2m}},Expected=Row(250000,2).Amounts},
            new {Name="vat-half-rial",Row=7,Inputs=new Dictionary<string,decimal>{{"D7",2.5m},{"F7",2m}},Expected=Row(2500000,2).Amounts},
            new {Name="six-decimal-quantity",Row=8,Inputs=new Dictionary<string,decimal>{{"D8",1.234567m},{"F8",1850000m},{"H8",500m},{"J8",10m}},Expected=Row(1234567,1850000,500,1000).Amounts}};
        File.WriteAllText(Path.Combine(target,"expectations.json"),JsonSerializer.Serialize(new {Initial=rows.Select((r,i)=>new {Row=i+5,Expected=r.Amounts}),Cases=cases}));
    }
}
