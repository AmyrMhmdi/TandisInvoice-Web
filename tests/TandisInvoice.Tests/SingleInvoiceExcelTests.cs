using System.IO;
using System.Globalization;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class SingleInvoiceExcelTests
{
    private static readonly XNamespace S="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static InvoicePrintProjection.Sheet Sheet()=>new("9007199254740993","2","Issued","0002131","1405/09/02",
        new(){["CompanyName"]="فروشنده",["IBAN"]="IR001234567890123456789012",["CardNumber"]="0012345678901234"},
        new(){["نام خریدار"]="خریدار",["شناسه ملی / کد ملی"]="00123456789"},
        [["1","0012345678901","=کالای آزمایشی","1.234567","عدد","1,000,000","1,234,567","34,567","1,200,000","120,000","1,320,000"]],
        ["1,234,567","34,567","1,200,000","120,000","1,320,000"],"یادداشت مشتری","001","شرح قرارداد")
        {AmountWords="یک میلیون و سیصد و بیست هزار ریال",SaleType="Cash",TaxFormula="(9×10%)"};
    private static Dictionary<string,XDocument> Read(byte[] data)
    {
        using var stream=new MemoryStream(data);using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e=>e.FullName,e=>{using var part=e.Open();return XDocument.Load(part);});
    }
    private static string Text(XElement c)=>c.Element(S+"v")?.Value??string.Concat(c.Descendants(S+"t").Select(x=>x.Value));
    [Fact] public void EditablePackagePreservesElevenColumnsSnapshotsAndPrintSettings()
    {
        var source=Sheet();var before=JsonSerializer.Serialize(source);var parts=Read(InvoicePrintExcelApi.CreateBytes(source));
        Assert.Equal(6,parts.Count);Assert.DoesNotContain(parts.Keys,k=>k.Contains("media"));
        var ws=parts["xl/worksheets/sheet1.xml"];Assert.Empty(ws.Descendants(S+"f"));
        Assert.Empty(ws.Descendants(S+"sheetProtection"));Assert.Equal("1",ws.Descendants(S+"sheetView").Single().Attribute("rightToLeft")!.Value);
        var line=ws.Descendants(S+"row").Single(r=>r.Elements(S+"c").Any(c=>Text(c)=="=کالای آزمایشی"));
        var anchors=new[]{"A","B","C","F","H","I","J","K","L","M","N"};
        var cells=anchors.Select(a=>line.Elements(S+"c").Single(c=>(string)c.Attribute("r")! == a+(string)line.Attribute("r")!)).ToArray();
        Assert.Equal(11,cells.Length);Assert.Equal(14,line.Elements(S+"c").Count());
        Assert.Equal("inlineStr",cells[1].Attribute("t")!.Value);Assert.Equal("0012345678901",Text(cells[1]));
        Assert.Equal("inlineStr",cells[2].Attribute("t")!.Value);Assert.Null(cells[3].Attribute("t"));Assert.Equal("1.234567",Text(cells[3]));
        Assert.Equal("1320000",Text(cells[10]));Assert.Contains("00123456789",ws.ToString());Assert.Contains("IR001234567890123456789012",ws.ToString());
        Assert.Equal("landscape",ws.Descendants(S+"pageSetup").Single().Attribute("orientation")!.Value);
        Assert.Equal("9",ws.Descendants(S+"pageSetup").Single().Attribute("paperSize")!.Value);
        Assert.Equal("0",ws.Descendants(S+"pageSetup").Single().Attribute("fitToHeight")!.Value);
        Assert.Contains("صفحه &P از &N",ws.Descendants(S+"oddFooter").Single().Value);
        Assert.Equal(2,parts["xl/workbook.xml"].Descendants(S+"definedName").Count());
        Assert.Contains("B Nazanin",parts["xl/styles.xml"].ToString());Assert.NotEmpty(ws.Descendants(S+"mergeCell"));
        Assert.Equal(before,JsonSerializer.Serialize(source));Assert.Equal("فاکتور-0002131.xlsx",InvoicePrintExcelApi.FileName(source));
    }
    [Fact] public void CorporateGridAndBoldValuesUseOnlySavedProjectionNotReferenceData()
    {
        var parts=Read(InvoicePrintExcelApi.CreateBytes(Sheet()));var ws=parts["xl/worksheets/sheet1.xml"];
        var styles=parts["xl/styles.xml"].Root!;var formats=styles.Element(S+"cellXfs")!.Elements().ToArray();var fonts=styles.Element(S+"fonts")!.Elements().ToArray();
        XElement At(string address)=>ws.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);
        bool Bold(string address)=>fonts[(int)formats[(int)At(address).Attribute("s")!].Attribute("fontId")!].Element(S+"b") is {} b&&(string?)b.Attribute("val")!="0";
        var widths=ws.Descendants(S+"col").Select(c=>(double)c.Attribute("width")!).ToArray();
        var corporate=new[]{8.85546875,7.42578125,8.140625,8.42578125,11.42578125,4.7109375,5.7109375,11,14.140625,16.42578125,7.7109375,16.42578125,15.42578125,18.5703125};
        Assert.Equal(corporate.Take(8),widths.Take(8));
        for(var i=8;i<14;i++)Assert.True(widths[i]>=corporate[i]);
        var merges=ws.Descendants(S+"mergeCell").Select(c=>(string)c.Attribute("ref")!).ToArray();
        foreach(var merge in new[]{"A1:K3","A4:N4","C5:G5","J5:N5","A8:N8","C14:E14","F14:G14","C16:E16","F16:G16","C17:I17"})Assert.Contains(merge,merges);
        Assert.Equal("0002131",Text(At("N2")));Assert.Equal("1405/09/02",Text(At("N3")));
        foreach(var address in new[]{"N2","N3","C5","J5","C9","J9","B16","C16","F16","H16","I16","J16","K16","L16","M16","N16","C17"})Assert.True(Bold(address),address);
        Assert.False(Bold("A5"));Assert.False(Bold("H5"));
        var runs=At("J18").Descendants(S+"r").ToArray();Assert.Equal(2,runs.Length);
        Assert.Equal("0",(string?)runs[0].Element(S+"rPr")!.Element(S+"b")!.Attribute("val"));Assert.NotNull(runs[1].Element(S+"rPr")!.Element(S+"b"));
        Assert.Equal("یادداشت مشتری",runs[1].Element(S+"t")!.Value);
        Assert.Contains("$A$1:$N$",parts["xl/workbook.xml"].ToString());
        Assert.DoesNotContain("شماره اقتصادی",ws.ToString());Assert.DoesNotContain("شهرستان",ws.ToString());
    }
    [Fact] public void CorporateGuidanceAndFinancialNumberDisplayRetainExactTypesAndFitDiscounts()
    {
        var input=Sheet() with{TaxFormula="(10%×9)",Rows=[
            ["1","001","کالای آزمایشی","110.5","عدد","1,200,000","132,600,000","132,000,000","600,000","60,000","660,000"],
            ["2","002","کالای آزمایشی دوم","2057","عدد","100,000","205,700,000","0","205,700,000","20,570,000","226,270,000"]],
            Totals=["338,300,000","132,000,000","206,300,000","20,630,000","226,930,000"],AmountWords=PersianNumberWords.ToRials(226930000)};
        var original=JsonSerializer.Serialize(input);var bytes=InvoicePrintExcelApi.CreateBytes(input);var parts=Read(bytes);var ws=parts["xl/worksheets/sheet1.xml"];
        var styles=parts["xl/styles.xml"].Root!.Element(S+"cellXfs")!.Elements().ToArray();
        XElement At(string address)=>ws.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);
        foreach(var pair in new[]{("J15","(6×4)"),("L15","(7-8)"),("M15","(مجموع نرخ مالیات و عوارض ×9)"),("N15","(9+10)")})Assert.Equal(pair.Item2,Text(At(pair.Item1)));
        Assert.DoesNotContain("(10%×9)",ws.ToString());Assert.Equal("110.5",Text(At("F16")));Assert.Null(At("F16").Attribute("t"));
        var widths=ws.Descendants(S+"col").Select(c=>(double)c.Attribute("width")!).ToArray();
        foreach(var address in new[]{"I16","J16","K16","L16","M16","N16","I17","J17","K17","L17","M17","N17","J18","K18","L18","M18","N18"})
        {
            var cell=At(address);Assert.Null(cell.Attribute("t"));var style=styles[(int)cell.Attribute("s")!];
            Assert.Equal(3,(int)style.Attribute("numFmtId")!); // Built-in #,##0: no decimal placeholder.
            Assert.Equal("1",(string?)style.Element(S+"alignment")!.Attribute("readingOrder"));
            var formatted=decimal.Parse(Text(cell),CultureInfo.InvariantCulture).ToString("#,##0",CultureInfo.InvariantCulture);
            Assert.True(widths[address[0]-'A']>=Math.Ceiling(formatted.Length*1.3+2),address);
        }
        Assert.Equal("132000000",Text(At("K16")));Assert.Equal("205700000",Text(At("J17")));Assert.Equal("0",Text(At("K17")));
        Assert.Equal(original,JsonSerializer.Serialize(input));
        // Retain one synthetic workbook for optional native Excel visual acceptance.
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"src","TandisInvoice.Api")))root=root.Parent;
        Assert.NotNull(root);var output=Path.Combine(root!.FullName,"TestOutput","CorporateInvoiceFidelity");Directory.CreateDirectory(output);File.WriteAllBytes(Path.Combine(output,"single-invoice.xlsx"),bytes);
    }
    [Fact] public void GenuineFinancialFractionsRemainNumericWithoutChangingQuantityOrIdentifiers()
    {
        var input=Sheet();input.Rows[0][5]="110.5";input.Totals[0]="110.5";
        var parts=Read(InvoicePrintExcelApi.CreateBytes(input));var ws=parts["xl/worksheets/sheet1.xml"];var styles=parts["xl/styles.xml"].Root!.Element(S+"cellXfs")!.Elements().ToArray();
        foreach(var address in new[]{"I16","J17"})
        {
            var cell=ws.Descendants(S+"c").Single(c=>(string?)c.Attribute("r")==address);
            Assert.Null(cell.Attribute("t"));Assert.Equal("110.5",Text(cell));Assert.Equal(164,(int)styles[(int)cell.Attribute("s")!].Attribute("numFmtId")!);
        }
    }
    [Fact] public void BeyondExcelPrecisionIsExactTextNeverRounded()
    {
        var source=Sheet();source.Rows[0][5]="9,223,372,036,854,775,807";source.Totals[4]=source.Rows[0][5];
        var ws=Read(InvoicePrintExcelApi.CreateBytes(source))["xl/worksheets/sheet1.xml"];
        var exact=ws.Descendants(S+"c").Where(c=>Text(c)==source.Rows[0][5]).ToArray();Assert.Equal(2,exact.Length);
        Assert.All(exact,c=>Assert.Equal("inlineStr",c.Attribute("t")!.Value));
    }
    [Theory][InlineData(1)][InlineData(10)][InlineData(35)]
    public void MultipleItemsRetainAllRowsAndFinalTotalsWithoutOnePageHeightScaling(int count)
    {
        var source=Sheet();source=source with{Status="Cancelled",Rows=Enumerable.Range(1,count).Select(n=>new[]{n.ToString(),"001","شرح بلند "+new string('ک',100),"1","عدد","100","100","0","100","10","110"}).ToArray()};
        var ws=Read(InvoicePrintExcelApi.CreateBytes(source))["xl/worksheets/sheet1.xml"];
        Assert.Equal(count,ws.Descendants(S+"c").Count(c=>Text(c).StartsWith("شرح بلند ")));
        Assert.Contains("باطل‌شده",ws.ToString());Assert.Contains("مهر و امضای فروشنده",ws.ToString());
        Assert.All(ws.Descendants(S+"row"),r=>Assert.InRange((double)r.Attribute("ht")!,0,409));
    }
    [Fact] public void CorrectionPrivacyUsesVerifiedPrintProjectionWithoutChangingStoredNotes()
    {
        var before=new InvoiceDocument{Id=3,Revision=2,Status=InvoiceStatus.Issued,InvoiceNumber="2131",Date=new(2026,11,15),
            CompanySnapshotJson="{}",Customer=new(){Name="خریدار"},Totals=new(100,0,100,10,110),Notes="شرایط تحویل",Items=[]};
        const string reason="اصلاح کالای داخلی";var after=before with{Revision=3,Notes=TandisInvoice.Api.Application.InvoiceCorrectionNotes.Append(before.Notes,reason)};
        string Encode(InvoiceDocument d)=>InvoiceLifecycleRules.Encode(new(d,new(d.Id,null,null,"created","updated","IRR"),[]));
        var b=Encode(before);var a=Encode(after);
        InvoiceLifecycleArchive archive=new("InvoiceCorrected","internal actor",reason,"2026-11-23",b,a,InvoiceLifecycleRules.Hash(b),InvoiceLifecycleRules.Hash(a),null,null,null,null);
        var sheet=InvoicePrintProjection.Create(after,[archive]);var parts=Read(InvoicePrintExcelApi.CreateBytes(sheet));var xml=string.Join("\n",parts.Values);
        Assert.Contains("شرایط تحویل",xml);Assert.DoesNotContain(reason,xml);Assert.DoesNotContain("internal actor",xml);Assert.Contains(reason,after.Notes);
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(after));
    }
    [Fact] public void OversizedTextFailsClearlyInsteadOfTruncating()
    {
        var s=Sheet();Assert.Throws<DataValidationException>(()=>InvoicePrintExcelApi.CreateBytes(s with{Notes=new string('ک',50000)}));
    }
    [Fact] public async Task UnauthorizedDownloadIsDeniedBeforeStorageOrSqlAccess()
    {
        using var services=new ServiceCollection().AddSingleton<IAuthorizationService>(new Denied()).BuildServiceProvider();
        var c=new DefaultHttpContext{RequestServices=services};
        var result=await InvoicePrintExcelApi.ReadAsync(3,c,null!,new(()=>throw new Exception("SQL must not run")));
        Assert.Equal(403,Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(result).StatusCode);
    }
    private sealed class Denied:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,string policy)
        {Assert.Equal(SandboxDraftApi.Policy,policy);return Task.FromResult(AuthorizationResult.Failed());}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal u,object? r,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(AuthorizationResult.Failed());
    }
}
