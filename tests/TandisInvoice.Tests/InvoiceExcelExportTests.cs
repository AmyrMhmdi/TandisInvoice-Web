using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

public sealed class InvoiceExcelExportTests : IDisposable
{
    [Theory]
    [InlineData(110500000,"110.5","Tahoma")][InlineData(500000,"0.5","Tahoma")][InlineData(100000000,"100","B Nazanin")]
    [InlineData(123456,"0.123456","B Nazanin")]
    public void QuantityGlyphFontKeepsNumericPrecisionAndFormulaInputs(long quantity,string expected,string family)
    {
        var source=Issue();var line=source.Items[0] with {QuantityMicros=quantity};line=line with {StoredAmounts=InvoiceCalculator.Calculate(line,source.TaxBasisPoints)};var invoice=source with {Items=[line],Totals=InvoiceCalculator.Sum([line.StoredAmounts!])};
        var path=Path.Combine(_root,"decimal-font.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var cell=Cell(sheet,"F16");
        Assert.Equal(expected,cell.Element(S+"v")!.Value);Assert.NotEqual("inlineStr",(string?)cell.Attribute("t"));Assert.NotEqual("s",(string?)cell.Attribute("t"));Assert.Null(cell.Element(S+"f"));
        var styles=Load(zip,"xl/styles.xml");var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)cell.Attribute("s")!);var font=styles.Root.Element(S+"fonts")!.Elements().ElementAt((int)xf.Attribute("fontId")!);
        Assert.Equal(family,(string?)font.Element(S+"name")!.Attribute("val"));Assert.Equal("12",(string?)font.Element(S+"sz")!.Attribute("val"));Assert.Equal("ROUND(ROUND(F16*I16,6),0)",Cell(sheet,"J16").Element(S+"f")!.Value);
        Assert.Equal(line.StoredAmounts!.Final.ToString(System.Globalization.CultureInfo.InvariantCulture),Cell(sheet,"N16").Element(S+"v")!.Value);
    }
    private static readonly XNamespace S = ExcelXml.S;
    private readonly TestDatabase _database = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "TandisInvoice.InvoiceExcelTests", Guid.NewGuid().ToString("N"));
    private string Template => Path.Combine(FindRepositoryRoot(), "Reference", "فاکتور ها.xlsx");
    private SqliteInvoiceStore Invoices => new(new SqliteConnectionFactory(_database.Paths));

    public InvoiceExcelExportTests() => Directory.CreateDirectory(_root);

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(directory.FullName, "Reference")))
                return directory.FullName;
        throw new DirectoryNotFoundException("Project reference workbook not found.");
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private InvoiceDocument Issue()
    {
        _database.Store.SaveCompanySettings(new CompanySettings
        {
            CompanyName = "Snapshot seller", Address = "Seller address", BankName = "Snapshot bank",
            BankInformation = "Account info", IBAN = "IR000000000000000000000000", NextInvoiceNumber = 2129,
            DefaultTaxBasisPoints = 1000
        });
        var buyer = _database.Store.SaveCustomer(new Customer { Name = "Snapshot buyer", Address = "Buyer address", NationalIdentifier = "00123" });
        var product = _database.Store.SaveProduct(new Product { Name = "Snapshot product", ProductCode = "001", Unit = "عدد", DefaultUnitPriceMinor = 1001 });
        var draft = new InvoiceDocument
        {
            Customer = CustomerSnapshot.From(buyer), TaxBasisPoints = 1000, ContractNumber = "Contract", Description = "Description", Notes = "Notes", SaleType = SaleType.Credit,
            Items = [new InvoiceLine { ProductId = product.Id, ProductName = product.Name, ProductCode = product.ProductCode, Unit = product.Unit, UnitPriceRials = 1001, QuantityMicros = 2500000, DiscountRials = 1 }]
        };
        var id = Invoices.Issue(draft, "2129").Id;
        return Invoices.Get(id);
    }

    [Fact]
    public void ExportCreatesOneInvoiceSheetUsingThe2128TemplateWithoutChangingSourceOrDatabase()
    {
        var invoice = Issue();
        var referenceHash = Hash(Template);
        var databaseHash = Hash(_database.Paths.DatabasePath);
        var destination = Path.Combine(_root, "invoice.xlsx");
        new InvoiceExcelExport(Template).Save(destination, invoice);

        using var workbook = ZipFile.OpenRead(destination);
        var sheets = Sheets(workbook);
        var sheetName = Assert.Single(sheets.Keys);
        Assert.Equal(invoice.InvoiceNumber, sheetName);
        Assert.DoesNotContain("فاکتور کل", sheets.Keys);
        Assert.DoesNotContain(workbook.Entries, entry => entry.FullName == "xl/worksheets/sheet4.xml" || entry.FullName.StartsWith("xl/tables/", StringComparison.Ordinal));
        Assert.Contains(workbook.Entries, entry => entry.FullName.StartsWith("xl/drawings/", StringComparison.Ordinal));

        var sheet = Load(workbook, sheets[sheetName]);
        var strings = Strings(workbook);
        Assert.Equal("2129", Text(Cell(sheet, "N2"), strings));
        Assert.Equal(InvoiceDates.ToPersian(invoice.Date), Text(Cell(sheet, "N3"), strings));
        Assert.Equal("نام شخص حقوقی:  Snapshot seller", Text(Cell(sheet, "A5"), strings));
        Assert.Equal("نام شخص حقوقی / حقیقی:  Snapshot buyer", Text(Cell(sheet, "A9"), strings));
        Assert.Equal("Snapshot product", Text(Cell(sheet, "C16"), strings));
        Assert.Equal("ROUND(ROUND(F16*I16,6),0)",Cell(sheet, "J16").Element(S + "f")!.Value);
        Assert.Equal(invoice.Items[0].StoredAmounts!.Gross.ToString(System.Globalization.CultureInfo.InvariantCulture), Cell(sheet, "J16").Element(S + "v")!.Value);
        Assert.Equal("J16-K16", Cell(sheet, "L16").Element(S + "f")!.Value);
        Assert.Equal("L16+M16", Cell(sheet, "N16").Element(S + "f")!.Value);
        Assert.Equal(invoice.Totals.Final.ToString(System.Globalization.CultureInfo.InvariantCulture), Cell(sheet, "N17").Element(S + "v")!.Value);
        Assert.Contains(sheet.Descendants(S + "mergeCell"), merge => (string?)merge.Attribute("ref") == "C16:E16");
        Assert.Contains(sheet.Descendants(S + "mergeCell"), merge => (string?)merge.Attribute("ref") == "C17:I17");
        Assert.Equal("جمع کل :", Text(Cell(sheet, "A17"), strings));
        Assert.Equal(64m/96,(decimal)sheet.Root!.Element(S + "pageMargins")!.Attribute("left")!);
        Assert.Equal(referenceHash, Hash(Template));
        Assert.Equal(databaseHash, Hash(_database.Paths.DatabasePath));
    }

    [Theory]
    [InlineData(1)][InlineData(5)][InlineData(10)]
    public void StandaloneAppearanceMatchesPartyLabelsMarginsAndFooterWithoutChangingSnapshots(int count)
    {
        var source=Issue();var seller=System.Text.Json.JsonSerializer.Deserialize<CompanySettings>(source.CompanySnapshotJson)!;
        seller.NationalIdentifier="00123456789";seller.EconomicNumber="ECONOMIC-DO-NOT-PRINT";seller.Province="تهران";seller.City="تهران";seller.PostalCode="0012345678";
        var items=Enumerable.Range(0,count).Select(_=>source.Items[0] with {}).ToArray();
        var invoice=source with {Items=items,Totals=InvoiceCalculator.Sum(items.Select(i=>i.StoredAmounts!)),CompanySnapshotJson=System.Text.Json.JsonSerializer.Serialize(seller),Customer=source.Customer with {Phone="",County="COUNTY-DO-NOT-PRINT",EconomicNumber="ECONOMIC-DO-NOT-PRINT",City="اراک",Province="مرکزی",PostalCode="0098765432"}};
        var before=System.Text.Json.JsonSerializer.Serialize(invoice);var path=Path.Combine(_root,$"appearance-{count}.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var strings=Strings(zip);var styles=Load(zip,"xl/styles.xml");var total=16+count;
        string At(string address)=>Text(Cell(sheet,address),strings);
        Assert.Equal("نام شخص حقوقی:  Snapshot seller",At("A5"));Assert.Equal("نام شخص حقوقی / حقیقی:  Snapshot buyer",At("A9"));
        Assert.Equal("شناسه ملی:  00123456789",At("I5"));Assert.Equal("شهر:  اراک",At("I10"));Assert.Equal("کد پستی:  0098765432",At("I11"));Assert.Equal("تلفن:  ",At("K11"));Assert.StartsWith("نشانی دفتر مرکزی:",At("A7"));
        foreach(var address in new[]{"A5","I5","A6","I6","A7","I7","A9","I9","A10","I10","A11","I11"})
        {
            var runs=Cell(sheet,address).Descendants(S+"r").ToArray();Assert.Equal("0",(string?)runs[0].Element(S+"rPr")!.Element(S+"b")!.Attribute("val"));
            Assert.Equal("1",(string?)runs[1].Element(S+"rPr")!.Element(S+"b")!.Attribute("val"));
        }
        foreach(var row in new[]{5,6,7,9,10,11})Assert.True((decimal)Row(sheet,row).Attribute("ht")!>=16.5m);
        foreach(var range in new[]{"A5:H5","I5:J5","K5:N5","A9:H9","I9:J9","K11:N11",$"J{total+1}:N{total+1}",$"A{total+2}:I{total+2}"})Assert.Contains(sheet.Descendants(S+"mergeCell"),m=>(string?)m.Attribute("ref")==range);
        var text=string.Join("\n",sheet.Descendants(S+"c").Select(c=>Text(c,strings)));Assert.DoesNotContain("ECONOMIC-DO-NOT-PRINT",text);Assert.DoesNotContain("COUNTY-DO-NOT-PRINT",text);
        Assert.Equal("توضیحات: Notes",At($"J{total+1}"));Assert.DoesNotContain("Contract",At($"J{total+1}"));Assert.StartsWith("لطفآ مبلغ فوق را به شماره شبا بانک Snapshot bank IR",At($"A{total+3}"));
        Assert.Equal("مهر و امضای فروشنده",At($"A{total+2}"));Assert.Equal("مهر و امضای خریدار",At($"J{total+2}"));Assert.True((decimal)Row(sheet,total+2).Attribute("ht")!>=94.5m);
        Assert.Equal("J16-K16",Cell(sheet,"L16").Element(S+"f")!.Value);Assert.Equal("L16+M16",Cell(sheet,"N16").Element(S+"f")!.Value);Assert.Equal("ROUND(ROUND(F16*I16,6),0)",Cell(sheet,"J16").Element(S+"f")!.Value);Assert.Equal("ROUND(ROUND(L16*$P$16,4),0)",Cell(sheet,"M16").Element(S+"f")!.Value);
        Assert.Equal("100",(string?)sheet.Root!.Element(S+"pageSetup")!.Attribute("scale"));Assert.Equal(32m/96,(decimal)sheet.Root.Element(S+"pageMargins")!.Attribute("top")!);
        Assert.Equal(before,System.Text.Json.JsonSerializer.Serialize(invoice));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void StandaloneLongTextWrapsWithPrintFontsAndNoInternalPartyDividers(bool longText)
    {
        var source=Issue();var seller=System.Text.Json.JsonSerializer.Deserialize<CompanySettings>(source.CompanySnapshotJson)!;
        var address=longText?string.Join(" ",Enumerable.Repeat("خیابان نمونه پلاک ده طبقه دوم",4)):"نشانی کوتاه";
        seller.Address=address;var invoice=source with {CompanySnapshotJson=System.Text.Json.JsonSerializer.Serialize(seller),Customer=source.Customer with {Address=address}};
        var path=Path.Combine(_root,$"wrapped-{longText}.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var styles=Load(zip,"xl/styles.xml");var strings=Strings(zip);
        XElement Format(string a)=>styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,a).Attribute("s")!);
        XElement Font(string a)=>styles.Root!.Element(S+"fonts")!.Elements().ElementAt((int)Format(a).Attribute("fontId")!);
        Assert.Equal("B Nazanin",(string?)Font("A5").Element(S+"name")!.Attribute("val"));Assert.Equal("12",(string?)Font("A5").Element(S+"sz")!.Attribute("val"));
        Assert.Equal("21",(string?)Font("A2").Element(S+"sz")!.Attribute("val"));Assert.Equal("15",(string?)Font("A4").Element(S+"sz")!.Attribute("val"));Assert.Equal("10.5",(string?)Font("C14").Element(S+"sz")!.Attribute("val"));
        Assert.Equal("1",(string?)Format("A7").Element(S+"alignment")!.Attribute("wrapText"));Assert.Equal("right",(string?)Format("A7").Element(S+"alignment")!.Attribute("horizontal"));
        Assert.EndsWith(address,Text(Cell(sheet,"A7"),strings));Assert.EndsWith(address,Text(Cell(sheet,"A11"),strings));
        if(longText){Assert.True((decimal)Row(sheet,7).Attribute("ht")!>16.5m);Assert.True((decimal)Row(sheet,11).Attribute("ht")!>16.5m);}
        var middleBorder=styles.Root!.Element(S+"borders")!.Elements().ElementAt((int)Format("I5").Attribute("borderId")!);
        Assert.Null(middleBorder.Element(S+"left")!.Attribute("style"));Assert.Null(middleBorder.Element(S+"right")!.Attribute("style"));
        var fill=styles.Root!.Element(S+"fills")!.Elements().ElementAt((int)Format("A4").Attribute("fillId")!);Assert.Equal("FFB4C6E7",(string?)fill.Descendants(S+"fgColor").Single().Attribute("rgb"));
        Assert.Equal("1",(string?)sheet.Descendants(S+"sheetView").First().Attribute("rightToLeft"));
    }

    [Theory]
    [InlineData(false,SaleType.Cash)]
    [InlineData(true,SaleType.Credit)]
    public void StandaloneHeaderAddressPhoneAndSalesCellsHaveStableAlignment(bool fitAddress,SaleType saleType)
    {
        var source=Issue();var seller=System.Text.Json.JsonSerializer.Deserialize<CompanySettings>(source.CompanySnapshotJson)!;
        seller.Address=fitAddress?new string('ن',36):"نشانی کوتاه";seller.Phone="02112345678";
        var invoice=source with {SaleType=saleType,CompanySnapshotJson=System.Text.Json.JsonSerializer.Serialize(seller),Customer=source.Customer with {Phone="09121234567"},Notes="توضیحات فارسی برای بررسی راست‌چین"};
        var path=Path.Combine(_root,$"alignment-{fitAddress}.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var styles=Load(zip,"xl/styles.xml");var strings=Strings(zip);var total=17;
        XElement Alignment(string a)=>styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,a).Attribute("s")!).Element(S+"alignment")!;
        string At(string a)=>Text(Cell(sheet,a),strings);
        Assert.Equal("right",(string?)Alignment("A2").Attribute("horizontal"));Assert.Equal("صورتحساب فروش کالا و خدمات",At("A2"));
        Assert.Contains(sheet.Descendants(S+"mergeCell"),m=>(string?)m.Attribute("ref")=="A2:K3");
        Assert.Equal("",At("A1"));Assert.Equal(invoice.InvoiceNumber,At("N2"));Assert.Equal(InvoiceDates.ToPersian(invoice.Date),At("N3"));
        Assert.Equal("2",(string?)Alignment("A2").Attribute("readingOrder"));
        Assert.True((decimal)Row(sheet,2).Attribute("ht")!+(decimal)Row(sheet,3).Attribute("ht")!>=21m*1.2m);
        Assert.Equal($"'{invoice.InvoiceNumber}'!$A$1:$N$20",Load(zip,"xl/workbook.xml").Descendants(S+"definedName").Single(n=>(string?)n.Attribute("name")=="_xlnm.Print_Area").Value);
        var runs=Cell(sheet,"A7").Descendants(S+"r").ToArray();
        Assert.Equal(12m,(decimal)runs[0].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val")!);
        var size=(decimal)runs[1].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val")!;
        Assert.Equal(10m,size);Assert.Equal(16.5m,(decimal)Row(sheet,7).Attribute("ht")!);
        var addressFormat=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,"A7").Attribute("s")!);
        Assert.Equal(size,(decimal)styles.Root.Element(S+"fonts")!.Elements().ElementAt((int)addressFormat.Attribute("fontId")!).Element(S+"sz")!.Attribute("val")!);
        Assert.EndsWith(seller.Address,At("A7"));Assert.Equal("12",(string?)Cell(sheet,"A11").Descendants(S+"r").Last().Element(S+"rPr")!.Element(S+"sz")!.Attribute("val"));
        foreach(var a in new[]{"K7","K11"}){Assert.Equal("center",(string?)Alignment(a).Attribute("horizontal"));Assert.Equal("2",(string?)Alignment(a).Attribute("readingOrder"));}
        Assert.Equal("تلفن:  02112345678",At("K7"));Assert.Equal("تلفن:  09121234567",At("K11"));
        Assert.Equal("شرایط و نحوه فروش:",At($"A{total+1}"));Assert.Equal(saleType==SaleType.Cash?"■ نقدی":"□ نقدی",At($"D{total+1}"));Assert.Equal(saleType==SaleType.Credit?"■ غیر نقدی":"□ غیر نقدی",At($"G{total+1}"));
        foreach(var a in new[]{$"D{total+1}",$"G{total+1}"})Assert.Equal("center",(string?)Alignment(a).Attribute("horizontal"));
        Assert.Equal("right",(string?)Alignment($"J{total+1}").Attribute("horizontal"));Assert.Equal("2",(string?)Alignment($"J{total+1}").Attribute("readingOrder"));Assert.Equal("1",(string?)Alignment($"J{total+1}").Attribute("wrapText"));Assert.Equal("توضیحات: "+invoice.Notes,At($"J{total+1}"));
        foreach(var drawing in zip.Entries.Where(e=>e.FullName.StartsWith("xl/drawings/",StringComparison.Ordinal)&&e.FullName.EndsWith(".xml",StringComparison.Ordinal)))Assert.Empty(Load(zip,drawing.FullName).Root!.Elements());
    }

    [Theory]
    [InlineData(1)][InlineData(5)][InlineData(10)]
    public void StandaloneFramesCoverMergedEdgesWithoutInternalPartyOrTermsDividers(int count)
    {
        var source=Issue();var items=Enumerable.Range(0,count).Select(_=>source.Items[0] with {}).ToArray();
        var invoice=source with {Items=items,Totals=InvoiceCalculator.Sum(items.Select(i=>i.StoredAmounts!))};
        var path=Path.Combine(_root,$"borders-{count}.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var styles=Load(zip,"xl/styles.xml");var total=16+count;
        string? Edge(string address,string edge)
        {
            var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,address).Attribute("s")!);
            return (string?)styles.Root.Element(S+"borders")!.Elements().ElementAt((int)xf.Attribute("borderId")!).Element(S+edge)!.Attribute("style");
        }
        void Frame(char first,char last,int top,int bottom,bool logicalParty=false)
        {
            for(var c=first;c<=last;c++){Assert.Equal("thin",Edge($"{c}{top}","top"));Assert.Equal("thin",Edge($"{c}{bottom}","bottom"));}
            for(var r=top;r<=bottom;r++){Assert.Equal("thin",Edge($"{first}{r}",logicalParty?"left":"right"));Assert.Equal("thin",Edge($"{last}{r}",logicalParty?"right":"left"));}
        }
        Frame('A','N',4,4);Frame('A','N',5,7,true);Frame('A','N',8,8);Frame('A','N',9,11,true);
        foreach(var r in new[]{6,10})foreach(var c in new[]{'H','I','J'}){Assert.Null(Edge($"{c}{r}","left"));Assert.Null(Edge($"{c}{r}","right"));Assert.Null(Edge($"{c}{r}","bottom"));}
        for(var r=12;r<=total;r++)Frame('A','N',r,r);
        for(var r=16;r<total;r++){Frame('C','E',r,r);Frame('F','G',r,r);}
        Frame('A','B',total,total);Frame('C','I',total,total);
        Frame('A','I',total+1,total+1);Frame('J','N',total+1,total+1);Frame('A','I',total+2,total+2);Frame('J','N',total+2,total+2);
        foreach(var c in new[]{'C','D','F'}){Assert.Null(Edge($"{c}{total+1}","left"));Assert.Null(Edge($"{c}{total+1}","right"));}
        // Read the complete frame from the merge anchor as Excel printing may do.
        foreach(var (a,left,right) in new[]{("A4",true,true),("A5",true,false),("K5",false,true),("A8",true,true),("K9",false,true),("A12",true,true),("C16",true,true),("F16",true,true),($"C{total}",true,true),($"G{total+1}",true,false),($"J{total+1}",true,true),($"A{total+2}",true,true),($"J{total+2}",true,true)})
        {Assert.Equal(left?"thin":null,Edge(a,"left"));Assert.Equal(right?"thin":null,Edge(a,"right"));}
        Assert.Equal("100",(string?)sheet.Root!.Element(S+"pageSetup")!.Attribute("scale"));
    }

    [Fact]
    public void StandaloneFinancialFormulasRecalculateInputsAndSumRoundedRows()
    {
        var source=Issue();
        InvoiceLine Line(long quantity,long price,long discount=0)
        {
            var line=source.Items[0] with {QuantityMicros=quantity,UnitPriceRials=price,DiscountRials=discount};
            return line with {StoredAmounts=InvoiceCalculator.Calculate(line,1000)};
        }
        var items=new[]{Line(500000,1),Line(1000000,5),Line(1005000,100,1),Line(1234567,1850000,500)};
        var invoice=source with {Items=items,Totals=InvoiceCalculator.Sum(items.Select(i=>i.StoredAmounts!))};
        var before=System.Text.Json.JsonSerializer.Serialize(invoice);var path=Path.Combine(_root,"formulas.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var total=20;
        // Evaluate the exported formula dependency graph, not the cached results. Native Excel
        // is deliberately not automated; this small evaluator accepts only this export's grammar.
        decimal Evaluate(string expression)
        {
            var round=System.Text.RegularExpressions.Regex.Match(expression,@"^ROUND\((.*),(\d+)\)$");
            if(round.Success)return decimal.Round(Evaluate(round.Groups[1].Value),int.Parse(round.Groups[2].Value),MidpointRounding.AwayFromZero);
            var sum=System.Text.RegularExpressions.Regex.Match(expression,@"^SUM\(([A-Z]+)(\d+):([A-Z]+)(\d+)\)$");
            if(sum.Success){Assert.Equal(sum.Groups[1].Value,sum.Groups[3].Value);return Enumerable.Range(int.Parse(sum.Groups[2].Value),int.Parse(sum.Groups[4].Value)-int.Parse(sum.Groups[2].Value)+1).Sum(r=>Evaluate(sum.Groups[1].Value+r));}
            var binary=System.Text.RegularExpressions.Regex.Match(expression,@"^(\$?[A-Z]+\$?\d+)([+*\-])(\$?[A-Z]+\$?\d+)$");
            if(binary.Success){var left=Evaluate(binary.Groups[1].Value);var right=Evaluate(binary.Groups[3].Value);return binary.Groups[2].Value switch {"+"=>left+right,"-"=>left-right,_=>left*right};}
            var cell=Cell(sheet,expression.Replace("$","",StringComparison.Ordinal));
            return cell.Element(S+"f") is { } formula?Evaluate(formula.Value):decimal.Parse(cell.Element(S+"v")!.Value,System.Globalization.CultureInfo.InvariantCulture);
        }
        for(var r=16;r<total;r++)
        {
            Assert.Equal($"ROUND(ROUND(F{r}*I{r},6),0)",Cell(sheet,$"J{r}").Element(S+"f")!.Value);Assert.Equal($"ROUND(ROUND(L{r}*$P$16,4),0)",Cell(sheet,$"M{r}").Element(S+"f")!.Value);
            foreach(var c in new[]{'J','K','L','M','N'})Assert.Equal(decimal.Parse(Cell(sheet,$"{c}{r}").Element(S+"v")!.Value,System.Globalization.CultureInfo.InvariantCulture),Evaluate($"{c}{r}"));
            foreach(var c in new[]{'F','I','K'}){Assert.Null(Cell(sheet,$"{c}{r}").Element(S+"f"));Assert.Null(Cell(sheet,$"{c}{r}").Attribute("t"));}
        }
        Assert.Equal(1, Evaluate("J16"));Assert.Equal(1,Evaluate("M17"));Assert.Equal(101,Evaluate("J18"));Assert.Equal(10,Evaluate("M18"));
        foreach(var c in new[]{'J','K','L','M','N'})Assert.Equal(decimal.Parse(Cell(sheet,$"{c}{total}").Element(S+"v")!.Value,System.Globalization.CultureInfo.InvariantCulture),Evaluate($"{c}{total}"));
        Value(sheet,"F16",2.5m);Value(sheet,"I16",101);Value(sheet,"K16",2);
        Assert.Equal(253,Evaluate("J16"));Assert.Equal(251,Evaluate("L16"));Assert.Equal(25,Evaluate("M16"));Assert.Equal(276,Evaluate("N16"));
        Assert.Equal(invoice.Totals.Final-items[0].StoredAmounts!.Final+276,Evaluate("N20"));
        Value(sheet,"P16",.095m);Assert.Equal(24,Evaluate("M16"));Assert.Equal(275,Evaluate("N16"));
        var calc=Load(zip,"xl/workbook.xml").Root!.Element(S+"calcPr")!;Assert.Equal("auto",(string?)calc.Attribute("calcMode"));Assert.Equal("1",(string?)calc.Attribute("forceFullCalc"));
        Assert.Equal(before,System.Text.Json.JsonSerializer.Serialize(invoice));
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void StandaloneRejectsIncompatibleSnapshotOrUnsafeFormulaPrecision(bool precision)
    {
        var source=Issue();var line=precision?source.Items[0] with {QuantityMicros=1000001,UnitPriceRials=10000000001}:source.Items[0];
        var amounts=InvoiceCalculator.Calculate(line,source.TaxBasisPoints);
        if(!precision)amounts=amounts with {Tax=amounts.Tax+1,Final=amounts.Final+1};
        line=line with {StoredAmounts=amounts};var invoice=source with {Items=[line],Totals=InvoiceCalculator.Sum([amounts])};var path=Path.Combine(_root,"unsafe-formulas.xlsx");
        Assert.Throws<DataValidationException>(()=>new InvoiceExcelExport(Template).Save(path,invoice));Assert.False(File.Exists(path));Assert.Empty(Directory.GetFiles(_root,".TandisInvoice-*.xlsx"));
    }

    [Theory]
    [InlineData(1,0)][InlineData(5,0)][InlineData(6,4)][InlineData(7,4)]
    [InlineData(8,5)][InlineData(9,5)][InlineData(10,7)]
    public void StandaloneA4PagesRepeatHeadersAndKeepFinalFooterAndFormulaRows(int count,int first)
    {
        var source=Issue();var items=Enumerable.Range(0,count).Select(i=>source.Items[0] with {ProductName="کالا "+i}).ToArray();
        var invoice=source with {Items=items,Totals=InvoiceCalculator.Sum(items.Select(i=>i.StoredAmounts!))};
        var path=Path.Combine(_root,$"pages-{count}.xlsx");new InvoiceExcelExport(Template).Save(path,invoice);
        using var zip=ZipFile.OpenRead(path);Assert.Single(Sheets(zip));var sheet=Load(zip,Sheets(zip).Single().Value);var total=16+count;
        var breaks=sheet.Descendants(S+"brk").Select(b=>(int)b.Attribute("id")!).ToArray();
        Assert.True(breaks.SequenceEqual(first==0?Array.Empty<int>():[15+first]),"Unexpected breaks: "+string.Join(",",breaks)+"; row heights: "+string.Join(",",Enumerable.Range(1,total+3).Select(r=>$"{r}={(decimal?)Row(sheet,r).Attribute("ht")}")));
        var setup=sheet.Root!.Element(S+"pageSetup")!;Assert.Equal("100",(string?)setup.Attribute("scale"));Assert.Null(setup.Attribute("fitToHeight"));Assert.Null(setup.Attribute("fitToWidth"));Assert.Equal("landscape",(string?)setup.Attribute("orientation"));Assert.Equal("9",(string?)setup.Attribute("paperSize"));
        Assert.Equal("0",(string?)sheet.Root.Element(S+"sheetPr")!.Element(S+"pageSetUpPr")!.Attribute("fitToPage"));Assert.Empty(sheet.Descendants(S+"colBreaks"));
        var names=Load(zip,"xl/workbook.xml").Descendants(S+"definedName").ToArray();Assert.Equal($"'{invoice.InvoiceNumber}'!$1:$15",names.Single(n=>(string?)n.Attribute("name")=="_xlnm.Print_Titles").Value);
        Assert.Equal($"'{invoice.InvoiceNumber}'!$A$1:$N${total+3}",names.Single(n=>(string?)n.Attribute("name")=="_xlnm.Print_Area").Value);
        var margins=sheet.Root.Element(S+"pageMargins")!;Assert.Equal(64m/96,(decimal)margins.Attribute("left")!);
        // No header picture, image relationship or TBM payload on any printed page.
        Assert.Null(sheet.Root.Element(S+"headerFooter"));Assert.Null(sheet.Root.Element(S+"legacyDrawingHF"));
        Assert.Equal(.1m,(decimal)margins.Attribute("header")!);Assert.Equal(32m/96,(decimal)margins.Attribute("top")!);
        Assert.DoesNotContain(zip.Entries,e=>e.FullName.Contains("invoice-logo",StringComparison.OrdinalIgnoreCase));
        foreach(var entry in zip.Entries.Where(e=>e.FullName.EndsWith(".rels",StringComparison.Ordinal)))Assert.DoesNotContain(Load(zip,entry.FullName).Root!.Elements(),e=>(string?)e.Attribute("Id")=="rIdInvoiceLogo");
        var width=sheet.Root.Element(S+"cols")!.Elements().Where(c=>(int)c.Attribute("min")!<=14).Sum(c=>decimal.Ceiling((decimal)c.Attribute("width")!*7+5)*.75m);
        Assert.Equal("صورتحساب فروش کالا و خدمات",Text(Cell(sheet,"A2"),Strings(zip)));
        Assert.Equal(1m,(decimal)Row(sheet,1).Attribute("ht")!);Assert.Equal(16m,(decimal)Row(sheet,2).Attribute("ht")!);Assert.Equal(18m,(decimal)Row(sheet,3).Attribute("ht")!);
        Assert.True(width<=297m/25.4m*72-((decimal)margins.Attribute("left")!+(decimal)margins.Attribute("right")!)*72-1);
        var strings=Strings(zip);
        for(var i=0;i<count;i++)
        {
            var r=16+i;Assert.Equal("کالا "+i,Text(Cell(sheet,$"C{r}"),strings));Assert.True((decimal)Row(sheet,r).Attribute("ht")!>=24);
            Assert.Equal($"ROUND(ROUND(F{r}*I{r},6),0)",Cell(sheet,$"J{r}").Element(S+"f")!.Value);Assert.Equal($"ROUND(ROUND(L{r}*$P$16,4),0)",Cell(sheet,$"M{r}").Element(S+"f")!.Value);
        }
        Assert.Single(sheet.Descendants(S+"c"),c=>Text(c,strings)=="جمع کل :");
        foreach(var col in new[]{'J','K','L','M','N'})Assert.Equal($"SUM({col}16:{col}{total-1})",Cell(sheet,$"{col}{total}").Element(S+"f")!.Value);
        Assert.Equal("مهر و امضای فروشنده",Text(Cell(sheet,$"A{total+2}"),strings));Assert.StartsWith("لطفآ",Text(Cell(sheet,$"A{total+3}"),strings));
        var pageStarts=new[]{16}.Concat(breaks.Select(b=>b+1)).ToArray();var pageEnds=breaks.Concat([total+3]).ToArray();
        var headerHeight=Enumerable.Range(1,15).Sum(r=>(decimal)Row(sheet,r).Attribute("ht")!);
        foreach(var r in new[]{4,8,12})Assert.Equal(18m,(decimal)Row(sheet,r).Attribute("ht")!);
        Assert.Equal(13.5m,(decimal)Row(sheet,15).Attribute("ht")!);
        for(var p=0;p<pageStarts.Length;p++)Assert.True(headerHeight+Enumerable.Range(pageStarts[p],pageEnds[p]-pageStarts[p]+1).Sum(r=>(decimal)Row(sheet,r).Attribute("ht")!)<=210m/25.4m*72-42-2);
    }

    [Fact]
    public void StandaloneLongItemsOverflowBeforeCompleteFooterWithoutLosingValues()
    {
        var source=Issue();var text=string.Join(" ",Enumerable.Repeat("شرح طولانی کالا",7));
        var items=Enumerable.Range(0,6).Select(_=>source.Items[0] with {ProductName=text}).ToArray();
        var invoice=source with {Items=items,Totals=InvoiceCalculator.Sum(items.Select(i=>i.StoredAmounts!))};var path=Path.Combine(_root,"overflow.xlsx");
        new InvoiceExcelExport(Template).Save(path,invoice);using var zip=ZipFile.OpenRead(path);var sheet=Load(zip,Sheets(zip).Single().Value);var strings=Strings(zip);
        var breaks=sheet.Descendants(S+"brk").Select(b=>(int)b.Attribute("id")!).ToArray();Assert.True(breaks.Length>=2);
        Assert.DoesNotContain(breaks,b=>b>=22); // The complete footer (22:25) stays together.
        for(var r=16;r<22;r++){Assert.Equal(text,Text(Cell(sheet,$"C{r}"),strings));Assert.True((decimal)Row(sheet,r).Attribute("ht")!>=90);}
    }

    [Fact]
    public void StandaloneRejectsUnreadableWidthWithoutPublishingOrShrinkingFonts()
    {
        var source=Issue();var line=source.Items[0] with {QuantityMicros=1000000,UnitPriceRials=99999999999999,DiscountRials=0};
        line=line with {StoredAmounts=InvoiceCalculator.Calculate(line,source.TaxBasisPoints)};
        var invoice=source with {Items=[line],Totals=InvoiceCalculator.Sum([line.StoredAmounts!])};var path=Path.Combine(_root,"too-wide.xlsx");
        var error=Assert.Throws<DataValidationException>(()=>new InvoiceExcelExport(Template).Save(path,invoice));Assert.Contains("عرض",error.Message);
        Assert.False(File.Exists(path));Assert.Empty(Directory.GetFiles(_root,".TandisInvoice-*.xlsx"));
    }

    [Fact]
    public void ReportedSevenItemWorkbookRepaginatesReadOnlyWithMeasuredPartyText()
    {
        var fixture=Environment.GetEnvironmentVariable("TANDIS_INVOICE_LAYOUT_FIXTURE");if(fixture is null)return;
        var hash=Hash(fixture);using var zip=ZipFile.OpenRead(fixture);var sheet=Load(zip,Sheets(zip).Single().Value);var styles=Load(zip,"xl/styles.xml");
        var borders=styles.Root!.Element(S+"borders")!.ToString();var formulas=sheet.Descendants(S+"f").Select(f=>f.Value).ToArray();var strings=Strings(zip);
        var values=sheet.Descendants(S+"c").ToDictionary(c=>(string)c.Attribute("r")!,c=>Text(c,strings));
        Assert.Equal(new[]{19,21},sheet.Descendants(S+"brk").Select(b=>(int)b.Attribute("id")!).ToArray());
        InvoicePrintLayout.ConfigurePages(sheet,styles,23);
        Assert.Equal(new[]{19},sheet.Descendants(S+"brk").Select(b=>(int)b.Attribute("id")!).ToArray());
        Assert.Equal(borders,styles.Root.Element(S+"borders")!.ToString());Assert.Equal(formulas,sheet.Descendants(S+"f").Select(f=>f.Value));
        foreach(var c in sheet.Descendants(S+"c"))Assert.Equal(values[(string)c.Attribute("r")!],Text(c,strings));
        var addressRuns=Cell(sheet,"A7").Descendants(S+"r").ToArray();Assert.Equal("12",(string?)addressRuns[0].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val"));
        Assert.Equal("0",(string?)addressRuns[0].Element(S+"rPr")!.Element(S+"b")!.Attribute("val"));Assert.Equal("1",(string?)addressRuns[1].Element(S+"rPr")!.Element(S+"b")!.Attribute("val"));
        Assert.Equal(8m,(decimal)addressRuns[1].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val")!);
        Assert.True((decimal)Row(sheet,7).Attribute("ht")!<=20);Assert.True((decimal)Row(sheet,9).Attribute("ht")!<=20);
        decimal Height(int first,int last)=>Enumerable.Range(first,last-first+1).Sum(r=>(decimal)Row(sheet,r).Attribute("ht")!);
        Assert.True(Height(1,19)<=551.28m);Assert.True(Height(1,15)+Height(20,26)<=551.28m);
        Assert.True(Height(16,19)>120);Assert.Equal(hash,Hash(fixture));
    }

    [Fact]
    public void MarkedPreviewPartyEdgesAndAddressChangeWithoutChangingBalancedPages()
    {
        var fixture=Environment.GetEnvironmentVariable("TANDIS_INVOICE_APPEARANCE_FIXTURE");if(fixture is null)return;
        var hash=Hash(fixture);using var zip=ZipFile.OpenRead(fixture);var sheet=Load(zip,Sheets(zip).Single().Value);var styles=Load(zip,"xl/styles.xml");
        XElement Border(string a){var xf=styles.Root!.Element(S+"cellXfs")!.Elements().ElementAt((int)Cell(sheet,a).Attribute("s")!);return styles.Root.Element(S+"borders")!.Elements().ElementAt((int)xf.Attribute("borderId")!);}
        var before=sheet.Descendants(S+"c").ToDictionary(c=>(string)c.Attribute("r")!,c=>new XElement(Border((string)c.Attribute("r")!)));
        var heights=sheet.Descendants(S+"row").Select(r=>(string?)r.Attribute("ht")).ToArray();var formulas=sheet.Descendants(S+"f").Select(f=>f.Value).ToArray();var breaks=sheet.Root!.Element(S+"rowBreaks")!.ToString();
        InvoiceExcelAppearance.RepairPartyEdges(sheet,styles);InvoicePrintLayout.FitPartyRows(sheet,styles);
        foreach(var cell in sheet.Descendants(S+"c"))
        {
            var a=(string)cell.Attribute("r")!;var row=InvoiceSheetBuilder.RowNumber(a);var party=row is 5 or 6 or 7 or 9 or 10 or 11;
            if(!party)Assert.Equal(before[a].ToString(),Border(a).ToString());
            else foreach(var edge in new[]{"top","bottom"})Assert.Equal(before[a].Element(S+edge)!.ToString(),Border(a).Element(S+edge)!.ToString());
        }
        foreach(var r in new[]{5,6,7,9,10,11})
        {
            Assert.Null(Border($"K{r}").Element(S+"left")!.Attribute("style"));Assert.Equal("thin",(string?)Border($"K{r}").Element(S+"right")!.Attribute("style"));
            Assert.Equal("thin",(string?)Border($"A{r}").Element(S+"left")!.Attribute("style"));Assert.Equal("thin",(string?)Border($"N{r}").Element(S+"right")!.Attribute("style"));
        }
        var runs=Cell(sheet,"A7").Descendants(S+"r").ToArray();Assert.Equal("12",(string?)runs[0].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val"));Assert.Equal(8m,(decimal)runs[1].Element(S+"rPr")!.Element(S+"sz")!.Attribute("val")!);
        Assert.DoesNotContain('\n',runs[1].Element(S+"t")!.Value);Assert.DoesNotContain('\r',runs[1].Element(S+"t")!.Value);
        using var metrics=new InvoicePartyTextMetrics();var label=metrics.Measure(runs[0].Element(S+"t")!.Value,12,false);var value=metrics.Measure(runs[1].Element(S+"t")!.Value,8,true);
        Assert.NotNull(label);Assert.NotNull(value);Assert.True(label.GetValueOrDefault().Width+value.GetValueOrDefault().Width<290);
        Assert.Equal(heights,sheet.Descendants(S+"row").Select(r=>(string?)r.Attribute("ht")));Assert.Equal(formulas,sheet.Descendants(S+"f").Select(f=>f.Value));Assert.Equal(breaks,sheet.Root.Element(S+"rowBreaks")!.ToString());Assert.Equal(hash,Hash(fixture));
    }

    [Theory]
    [InlineData(InvoiceStatus.Draft)]
    [InlineData(InvoiceStatus.Cancelled)]
    public void DraftAndCancelledInvoicesAreRejectedWithoutPublishing(InvoiceStatus status)
    {
        var invoice = Issue() with { Status = status };
        var destination = Path.Combine(_root, "rejected.xlsx");
        Assert.Throws<DataValidationException>(() => { new InvoiceExcelExport(Template).Save(destination, invoice); });
        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(_root, ".TandisInvoice-*.xlsx"));
    }

    [Fact]
    public void ExistingDestinationsAndReferenceFolderAreNeverOverwritten()
    {
        var invoice = Issue();
        var exporter = new InvoiceExcelExport(Template);
        var existing = Path.Combine(_root, "existing.xlsx");
        File.WriteAllText(existing, "preserve existing bytes");
        Assert.Throws<DataValidationException>(() => { exporter.Save(existing, invoice); });
        Assert.Equal("preserve existing bytes", File.ReadAllText(existing));

        var referenceFolder = Path.Combine(_root, "Reference");
        Directory.CreateDirectory(referenceFolder);
        var unsafePath = Path.Combine(referenceFolder, "invoice.xlsx");
        Assert.Throws<DataValidationException>(() => { exporter.Save(unsafePath, invoice); });
        Assert.False(File.Exists(unsafePath));
    }

    [Fact]
    public void OnlyCurrentIssuedApplicationDetailsExposeNormalExcelExport()
    {
        var issued = Issue();
        Assert.True(InvoiceDetailPresentation.FromDocument(issued).CanExportExcel);
        Assert.False(InvoiceDetailPresentation.FromDocument(issued with { Status = InvoiceStatus.Cancelled }).CanExportExcel);
        Assert.False(InvoiceDetailPresentation.FromDocument(issued with { Status = InvoiceStatus.Draft }).CanExportExcel);
        Assert.False(InvoiceDetailPresentation.FromSummary(new HistoricalSummaryRow { ExcelRow = 1, Cells = Enumerable.Repeat("", 12).ToArray() }, Enumerable.Repeat("", 12).ToArray()).CanExportExcel);
    }

    public void Dispose()
    {
        _database.Dispose();
        var expected = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TandisInvoice.InvoiceExcelTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_root).StartsWith(expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unsafe invoice export test cleanup.");
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
