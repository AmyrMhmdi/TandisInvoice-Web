using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.Tests;
public sealed class ExcelImportCapacityTests
{
    internal sealed class Fixture:IDisposable
    {
        internal readonly string Root=Directory.CreateTempSubdirectory("TandisExcelCapacityTests-").FullName;
        internal long Memory=4L*1024*1024*1024,Free=2L*1024*1024*1024;
        private readonly List<ExcelImportFile> uploads=[];
        internal ExcelImportFile Create(CancellationToken token=default){var file=ExcelImportFile.CreateForTest(Root,Memory,_=>Free,token);uploads.Add(file);return file;}
        internal void RetireUploads(){foreach(var file in uploads){file.Dispose();Assert.False(File.Exists(file.FilePath));}uploads.Clear();}
        internal Task<ExcelImportFile> CreateAsync(CancellationToken token)=>Task.FromResult(Create(token));
        public void Dispose(){RetireUploads();Directory.Delete(Root,true);}
    }
    [Fact] public void ConfiguredAspNetTempWinsWithoutEvaluatingInheritedFallback()
    {
        using var f=new Fixture();Assert.Equal(f.Root,ExcelImportFile.TempRoot(f.Root,()=>throw new Exception("Fallback must not run")));
        Assert.Equal(f.Root,ExcelImportFile.TempRoot(null,()=>f.Root));
        Assert.Throws<IOException>(()=>ExcelImportFile.TempRoot("relative",()=>f.Root));
        Assert.Throws<IOException>(()=>ExcelImportFile.TempRoot(@"\\server\share",()=>f.Root));
    }
    [Fact] public async Task ConfiguredPrivateTempRetainsAccessCapacityAndCleanupChecks()
    {
        using var f=new Fixture();var path=ExcelImportFile.TempRoot(f.Root,()=>throw new Exception());
        using(var file=ExcelImportFile.CreateForTest(path,f.Memory,_=>f.Free))await file.ReceiveAsync(new MemoryStream(new byte[512]),512);
        Assert.Empty(Directory.GetDirectories(f.Root));
        Assert.Throws<IOException>(()=>ExcelImportFile.CreateForTest(Path.Combine(path,"missing"),f.Memory,_=>f.Free));
    }
    internal static void Workbook(Stream target,int rows,int padding=0,int firstNumber=1000)
    {
        using var zip=new ZipArchive(target,ZipArchiveMode.Create,true);
        void Text(string part,string value){using var writer=new StreamWriter(zip.CreateEntry(part).Open(),new UTF8Encoding(false));writer.Write(value);}
        Text("xl/workbook.xml","<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"فاکتور کل\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Text("xl/_rels/workbook.xml.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
        using(var sheet=zip.CreateEntry("xl/worksheets/sheet1.xml").Open())
        using(var writer=XmlWriter.Create(sheet,new(){Encoding=new UTF8Encoding(false)}))
        {
            writer.WriteStartElement("worksheet","http://schemas.openxmlformats.org/spreadsheetml/2006/main");writer.WriteStartElement("sheetData");
            void Row(int number,IEnumerable<string> values)
            {
                writer.WriteStartElement("row");writer.WriteAttributeString("r",number.ToString(System.Globalization.CultureInfo.InvariantCulture));var column=0;
                foreach(var value in values)
                {
                    writer.WriteStartElement("c");writer.WriteAttributeString("r",((char)('A'+column++)).ToString()+number.ToString(System.Globalization.CultureInfo.InvariantCulture));writer.WriteAttributeString("t","inlineStr");writer.WriteStartElement("is");writer.WriteElementString("t",value);writer.WriteEndElement();writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            Row(1,HistoricalSummaryReader.ExpectedHeaders);
            for(var i=0;i<rows;i++)Row(i+2,["1405","سوم",(firstNumber+i).ToString(System.Globalization.CultureInfo.InvariantCulture),"خریدار مصنوعی","اعلام نشده","009","شرح","1405/08/28","1000","100","1100","0.1"]);
            writer.WriteEndElement();writer.WriteEndElement();
        }
        if(padding>0)
        {
            using var extra=zip.CreateEntry("synthetic.bin",CompressionLevel.NoCompression).Open();var block=new byte[65536];
            for(var done=0;done<padding;done+=block.Length)extra.Write(block,0,Math.Min(block.Length,padding-done));
        }
    }
    [Fact] public async Task MoreThan16MiBAnd10000InvoicesStreamWithExactHashAndConfirmationPlan()
    {
        using var f=new Fixture();var source=Path.Combine(f.Root,"synthetic.xlsx");using(var create=File.Create(source))Workbook(create,10001,16*1024*1024+1);
        using var input=File.OpenRead(source);Assert.True(input.Length>16L*1024*1024);var hash=Convert.ToHexString(SHA256.HashData(input));input.Position=0;
        using var file=f.Create();await file.ReceiveAsync(input,input.Length);Assert.Equal(hash,file.Sha256);Assert.Equal(input.Length,file.Length);
        var plan=ExcelImportPlanning.Prepare(file,"synthetic.xlsx",false);
        Assert.Equal(10001,plan.Rows.Length);Assert.Equal(hash,plan.SourceSha256);Assert.Equal(input.Length,plan.SourceLength);Assert.Equal(ExcelImportPlanning.PlanDigest(plan),plan.Digest);
        Assert.Equal(10001,plan.Rows.Select(x=>x.NumberKey).Distinct().Count());Assert.All(plan.Rows,x=>{Assert.Equal(1000,x.Net);Assert.Equal(100,x.Tax);Assert.Equal(1100,x.Total);Assert.Equal("009",x.Contract);});
        Assert.Equal(2000,WebExcelWorkflows.MaximumSelection);
    }
    [Fact] public async Task StreamedAndLegacyPlansKeepIdenticalHashesSnapshotsAndConfirmationDigests()
    {
        using var f=new Fixture();var document=WebExcelWorkflowTests.Document();document.Description="شرح مصنوعی برای تطبیق هش";var bytes=WebExcelWorkflowTests.LegacyFixture(document);using var file=f.Create();await file.ReceiveAsync(new MemoryStream(bytes),bytes.Length);
        var original=ExcelImportPlanning.Prepare(bytes,"same.xlsx",false);var streamed=ExcelImportPlanning.Prepare(file,"same.xlsx",false);
        Assert.Equal(JsonSerializer.Serialize(original),JsonSerializer.Serialize(streamed));Assert.Equal(original.Digest,streamed.Digest);Assert.Equal(original.Rows[0].Fingerprint,streamed.Rows[0].Fingerprint);
    }
    [Fact] public void InsufficientDiskNegativeAndOverflowBudgetsFailClosed()
    {
        using var f=new Fixture();f.Free=64L*1024*1024;Assert.Throws<DataValidationException>(()=>f.Create());Assert.Empty(Directory.GetDirectories(f.Root));
        var budget=new ExcelImportBudget(long.MaxValue,default);Assert.Throws<OverflowException>(()=>budget.DeclaredSizes([long.MaxValue,1]));Assert.Throws<DataValidationException>(()=>budget.DeclaredSizes([-1]));
        Assert.Throws<DataValidationException>(()=>new ExcelImportBudget(64,default).DeclaredSizes([2]));
    }
    [Fact] public async Task SpaceLossTruncationAndMidUploadCancellationCleanOnlyPrivateStaging()
    {
        using var f=new Fixture();var original=Path.Combine(f.Root,"original.xlsx");await File.WriteAllTextAsync(original,"untouched");string staged;
        using(var file=f.Create()){staged=file.FilePath;f.Free=64L*1024*1024;await Assert.ThrowsAsync<DataValidationException>(()=>file.ReceiveAsync(new MemoryStream(new byte[512]),512));}
        Assert.False(File.Exists(staged));f.Free=2L*1024*1024*1024;
        using(var file=f.Create())await Assert.ThrowsAsync<DataValidationException>(()=>file.ReceiveAsync(new MemoryStream(new byte[511]),512));
        using var stop=new CancellationTokenSource();using(var file=f.Create(stop.Token))
        {
            staged=file.FilePath;var body=new CancellingStream(stop);await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>file.ReceiveAsync(body));Assert.Equal(65536,body.LargestRead);
        }
        Assert.False(File.Exists(staged));Assert.Empty(Directory.GetDirectories(f.Root));Assert.Equal("untouched",File.ReadAllText(original));
    }
    [Fact] public async Task CancellationAndActualInflationMismatchCannotProduceAnAcceptedPlan()
    {
        using var f=new Fixture();using var stop=new CancellationTokenSource();using var bytes=new MemoryStream();Workbook(bytes,1);bytes.Position=0;
        using var file=f.Create(stop.Token);await file.ReceiveAsync(bytes,bytes.Length);stop.Cancel();Assert.ThrowsAny<OperationCanceledException>(()=>ExcelImportPlanning.Prepare(file,"cancel.xlsx",false));
        var budget=new ExcelImportBudget(64*1024,default);using var expanded=new ExcelImportBudget.Counted(new MemoryStream(new byte[1025]),1024,budget);
        Assert.Throws<DataValidationException>(()=>expanded.Read(new byte[2048],0,2048));using var shortPart=new ExcelImportBudget.Counted(new MemoryStream(new byte[1]),2,budget);
        Assert.Equal(0,shortPart.ReadByte());Assert.Throws<DataValidationException>(()=>shortPart.ReadByte());
    }
    [Fact] public void LargeSharedStringsUseImportBudgetWhileTemplateGuardsRemainUnchanged()
    {
        using var bytes=new MemoryStream();using(var create=new ZipArchive(bytes,ZipArchiveMode.Create,true))
        {
            using var writer=new StreamWriter(create.CreateEntry("xl/sharedStrings.xml").Open());
            writer.Write("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            for(var i=0;i<300;i++){writer.Write("<si><t>");writer.Write(new string('x',30000));writer.Write("</t></si>");}writer.Write("</sst>");
        }
        bytes.Position=0;using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);
        Assert.Throws<InvalidDataException>(()=>ExcelXml.Strings(zip));
        using var scope=new ExcelImportBudget(4L*1024*1024*1024,default).Enter();
        Assert.Equal(300,ExcelXml.Strings(zip).Length);
    }
    [Fact] public void ArchiveMetadataBudgetIsCheckedBeforeZipEntryAllocation()
    {
        using var input=new MemoryStream(new byte[2048]);
        using var scope=new ExcelImportBudget(64*1024,default).Enter();
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Package(input));
    }
    [Fact] public void ZipBombBudgetPrecedesRowAllocation()
    {
        using var bytes=new MemoryStream();using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
        {using var writer=new StreamWriter(zip.CreateEntry("xl/sharedStrings.xml").Open());writer.Write("<sst><si><t>");writer.Write(new string('x',100000));writer.Write("</t></si></sst>");}
        using var scope=new ExcelImportBudget(64*1024,default).Enter();Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Package(bytes.ToArray()));
    }
    [Fact] public async Task MultipartPreservesMetadataHashAndWritableAuthenticatedRequestLimit()
    {
        using var f=new Fixture();var bytes=WebExcelWorkflowTests.LegacyFixture(WebExcelWorkflowTests.Document());var c=new DefaultHttpContext();Multipart(c,bytes);ExcelImportFile? file=null;
        try
        {
            var upload=await ExcelWorkbookUpload.ReadAsync(c,token=>{file=f.Create(token);return Task.FromResult(file);});
            Assert.Equal("synthetic.xlsx",upload.Name);Assert.Equal("true",upload.Form["summaryOnly"].ToString());Assert.Equal(bytes.LongLength,upload.File.Length);Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)),upload.File.Sha256);
        }
        finally{file?.Dispose();c.Request.Body.Dispose();}
        var denied=new DefaultHttpContext();Multipart(denied,bytes);denied.Features.Set<IHttpMaxRequestBodySizeFeature>(new RequestLimit{ReadOnly=true});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>ExcelWorkbookUpload.ReadAsync(denied,f.CreateAsync));Assert.Empty(Directory.GetDirectories(f.Root));denied.Request.Body.Dispose();
    }
    internal static void Multipart(HttpContext context,byte[] workbook)
    {
        var body=new MemoryStream();body.Write(Encoding.UTF8.GetBytes("--synthetic\r\nContent-Disposition: form-data; name=\"summaryOnly\"\r\n\r\ntrue\r\n--synthetic\r\nContent-Disposition: form-data; name=\"file\"; filename=\"synthetic.xlsx\"\r\nContent-Type: application/vnd.openxmlformats-officedocument.spreadsheetml.sheet\r\n\r\n"));
        body.Write(workbook);body.Write(Encoding.UTF8.GetBytes("\r\n--synthetic--\r\n"));body.Position=0;context.Request.ContentType="multipart/form-data; boundary=synthetic";context.Request.ContentLength=body.Length;context.Request.Body=body;context.Features.Set<IHttpMaxRequestBodySizeFeature>(new RequestLimit());
    }
    private sealed class RequestLimit:IHttpMaxRequestBodySizeFeature{internal bool ReadOnly;public bool IsReadOnly=>ReadOnly;public long? MaxRequestBodySize{get;set;}=30_000_000;}
    private sealed class CancellingStream(CancellationTokenSource stop):MemoryStream(new byte[200000])
    {
        internal int LargestRead;private int calls;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken token=default)
        {LargestRead=Math.Max(LargestRead,buffer.Length);if(++calls==2)stop.Cancel();token.ThrowIfCancellationRequested();return base.ReadAsync(buffer,token);}
    }
}
