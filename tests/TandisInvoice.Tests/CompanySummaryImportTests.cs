using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class CompanySummaryImportTests
{
    private static readonly XNamespace S="http://schemas.openxmlformats.org/spreadsheetml/2006/main",R="http://schemas.openxmlformats.org/officeDocument/2006/relationships",P="http://schemas.openxmlformats.org/package/2006/relationships";
    private static byte[] Fixture(string name="Sheet1",bool blank=true,bool duplicateSheet=false,bool badHeader=false,bool duplicateNumber=false,string? unsupported=null)
    {
        using var data=new MemoryStream();using(var zip=new ZipArchive(data,ZipArchiveMode.Create,true))
        {
            void Write(string part,XDocument xml){using var stream=zip.CreateEntry(part).Open();xml.Save(stream);}
            var names=duplicateSheet?new[]{name,"Other"}:new[]{name};
            Write("xl/workbook.xml",new(new XElement(S+"workbook",new XAttribute(XNamespace.Xmlns+"r",R),new XElement(S+"sheets",names.Select((n,i)=>new XElement(S+"sheet",new XAttribute("name",n),new XAttribute("sheetId",i+1),new XAttribute(R+"id","r"+i)))))));
            Write("xl/_rels/workbook.xml.rels",new(new XElement(P+"Relationships",names.Select((n,i)=>new XElement(P+"Relationship",new XAttribute("Id","r"+i),new XAttribute("Type",R.NamespaceName+"/worksheet"),new XAttribute("Target","worksheets/sheet"+i+".xml"))))));
            XElement Row(int row,IEnumerable<string> values)=>new(S+"row",new XAttribute("r",row),values.Select((v,c)=>new XElement(S+"c",new XAttribute("r",((char)('A'+c)).ToString()+row),new XAttribute("t","inlineStr"),new XElement(S+"is",new XElement(S+"t",new XAttribute(XNamespace.Xml+"space","preserve"),v)))));
            foreach(var i in Enumerable.Range(0,names.Length))
            {
                var headers=HistoricalSummaryReader.ExpectedHeaders.ToArray();if(badHeader)headers[11]="اشتباه";
                var rows=new List<XElement>{Row(1,headers)};
                for(var row=2;row<=51;row++)rows.Add(Row(row,["1405","اول",(duplicateNumber?1001:1000+row).ToString(),"خریدار نمونه",unsupported??(blank&&row==37?"":"اعلام شده "),"","خلاصهٔ آزمایشی","1405/01/01","1000","100","1100","0.1"]));
                Write("xl/worksheets/sheet"+i+".xml",new(new XElement(S+"worksheet",new XElement(S+"sheetData",rows))));
            }
        }
        return data.ToArray();
    }
    [Fact] public void FiftySummaryRowsPreserveBlankStatusExactAmountsAndActualWorksheetWithoutItems()
    {
        var bytes=Fixture();var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var plan=ExcelImportPlanning.Prepare(bytes,"Book1.xlsx",false);
        Assert.Equal(50,plan.Rows.Length);Assert.Equal("Sheet1",plan.SourceSheet);Assert.True(plan.RequiresSummaryCompatibility);
        Assert.Equal(49,plan.Rows.Count(r=>r.Status=="اعلام شده"));Assert.Equal("",plan.Rows.Single(r=>r.SourceRow==37).Status);
        Assert.Equal("اعلام شده ",JsonSerializer.Deserialize<string[]>(plan.Rows[0].RawCellsJson)![4]);
        Assert.Equal("",JsonSerializer.Deserialize<string[]>(plan.Rows.Single(r=>r.SourceRow==37).RawCellsJson)![4]);
        Assert.Equal(50000,plan.Rows.Sum(r=>r.Net));Assert.Equal(5000,plan.Rows.Sum(r=>r.Tax));Assert.Equal(55000,plan.Rows.Sum(r=>r.Total));
        Assert.All(plan.Rows,r=>{Assert.Null(r.Detail);Assert.Null(r.DetailComparable);Assert.Equal("",r.Contract);Assert.Equal("0.1",r.Rate);});
        Assert.Equal(hash,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        Assert.NotEqual(plan.Digest,ExcelImportPlanning.PlanDigest(plan with{SourceSheet="Other"}));
    }
    [Fact] public void UploadedPreviewReadsFiftyRowsWithoutTemporaryFilesOrInventedDetails()
    {
        var sample=Environment.GetEnvironmentVariable("TANDIS_PREVIEW_SAMPLE");
        var bytes=sample is null?Fixture():File.ReadAllBytes(sample);
        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        var temp=Environment.GetEnvironmentVariable("TEMP");var tmp=Environment.GetEnvironmentVariable("TMP");
        var unavailable=Path.Combine(Path.GetTempPath(),"TandisPreview-MustNotCreate-"+Guid.NewGuid().ToString("N"));
        try
        {
            Environment.SetEnvironmentVariable("TEMP",unavailable);Environment.SetEnvironmentVariable("TMP",unavailable);
            var preview=WebExcelWorkflows.Preview(bytes);
            Assert.Equal("Sheet1",preview.Summary.SourceSheet);Assert.Equal(50,preview.Summary.Rows.Count);
            Assert.Equal(50,preview.Summary.Accepted);Assert.Equal(0,preview.Summary.Rejected);
            Assert.Equal(49,preview.Summary.Rows.Count(r=>r.Status=="اعلام شده"));
            Assert.Equal("",preview.Summary.Rows.Single(r=>r.ExcelRow==37).Status);
            Assert.Empty(preview.Details.Sheets);Assert.Equal("",preview.Details.SourcePath);
            Assert.Equal(hash,preview.Details.SourceSha256);
            Assert.False(Directory.Exists(unavailable));
            Assert.Equal(hash,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
            if(sample is not null)Assert.Equal(179126597056m,preview.Summary.ValidTotal);
        }
        finally{Environment.SetEnvironmentVariable("TEMP",temp);Environment.SetEnvironmentVariable("TMP",tmp);}
    }
    [Fact] public void HeaderDiscoveryRejectsAmbiguityWrongHeadersUnsupportedStatusAndDuplicateNumbers()
    {
        Assert.Throws<DataValidationException>(()=>ExcelImportPlanning.Prepare(Fixture(duplicateSheet:true),"test.xlsx",false));
        Assert.Throws<DataValidationException>(()=>ExcelImportPlanning.Prepare(Fixture(badHeader:true),"test.xlsx",false));
        Assert.Throws<DataValidationException>(()=>ExcelImportPlanning.Prepare(Fixture(unsupported:"وضعیت ناشناخته"),"test.xlsx",false));
        Assert.Throws<DataValidationException>(()=>ExcelImportPlanning.Prepare(Fixture(duplicateNumber:true),"test.xlsx",false));
    }
    [Fact] public void OriginalNamedWorksheetAndLegacyDigestRemainCompatible()
    {
        var plan=ExcelImportPlanning.Prepare(Fixture("فاکتور کل",blank:false,duplicateSheet:true),"old.xlsx",false);
        Assert.Null(plan.SourceSheet);Assert.False(plan.RequiresSummaryCompatibility);
        Assert.Equal(ExcelImportPlanning.Hash(DraftStorageJson.Encode(new{Source=plan.SourceSha256,Headers=plan.HeadersJson,Rows=plan.Rows})),plan.Digest);
        Assert.DoesNotContain("SourceSheet",DraftStorageJson.Encode(plan));
    }
    [Fact] public void DefaultGateAndDigestTamperingStopBeforeAnyStorageBackupOrWrite()
    {
        var store=new ForbiddenStore();var app=new ExcelPersistenceApplication(store,new UnavailableExcelBackup());
        var plan=ExcelImportPlanning.Prepare(Fixture(),"test.xlsx",false);
        Assert.Throws<InvalidOperationException>(()=>app.Execute(Guid.NewGuid(),"trusted staff","Import",0,plan,DateTimeOffset.UtcNow));
        Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"trusted staff","Import",0,plan with{SourceSheet="tampered"},DateTimeOffset.UtcNow));
        Assert.Equal(0,store.Calls);
        var legacy=ExcelImportPlanning.Prepare(Fixture("فاکتور کل",blank:false),"old.xlsx",false);
        Assert.Throws<InvalidOperationException>(()=>app.Execute(Guid.NewGuid(),"trusted staff","Import",0,legacy,DateTimeOffset.UtcNow));
        Assert.Equal(1,store.Calls); // Original plans still reach their existing storage/backup workflow.
    }
    [Fact] public void Installed019PreservesSqlDefinitionSecurityAndRegisteredHashes()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"tools","TandisInvoice.LocalHost","SqlSourceBaseline.json")))root=root.Parent;
        Assert.NotNull(root);var basePath=root!.FullName;
        var original=File.ReadAllText(Path.Combine(basePath,"src","TandisInvoice.SqlServer","Migrations","016_ExcelManagement.sql")).Replace("\r","");
        var draft=File.ReadAllText(Path.Combine(basePath,"src","TandisInvoice.SqlServer","Migrations","019_HistoricalSummaryImport.sql")).Replace("\r","");
        static string Procedure(string source,string start){var a=source.IndexOf(start,StringComparison.Ordinal);Assert.True(a>=0);var b=source.IndexOf("\nGO",a,StringComparison.Ordinal);Assert.True(b>a);return source[a..b].Trim();}
        var old=Procedure(original,"CREATE PROCEDURE dbo.CommitSandboxExcel ");var next=Procedure(draft,"ALTER PROCEDURE dbo.CommitSandboxExcel ");
        var guardStart=next.IndexOf("  -- Optional v2 argument",StringComparison.Ordinal);var guardEnd=next.IndexOf("  IF @Key IS NULL",guardStart,StringComparison.Ordinal);
        Assert.True(guardStart>0&&guardEnd>guardStart);next=next.Remove(guardStart,guardEnd-guardStart);
        var expected=old.Replace("CREATE PROCEDURE dbo.CommitSandboxExcel ","ALTER PROCEDURE dbo.CommitSandboxExcel ",StringComparison.Ordinal)
            .Replace("@At nvarchar(max) WITH EXECUTE AS OWNER AS","@At nvarchar(max),@ImportSourceSheet nvarchar(max)=NULL WITH EXECUTE AS OWNER AS",StringComparison.Ordinal)
            .Replace("@length,N'فاکتور کل',@digest","@length,COALESCE(@ImportSourceSheet,N'فاکتور کل'),@digest",StringComparison.Ordinal);
        Assert.Equal(expected,next);Assert.Contains("CHECK(DATALENGTH(Status)=0 OR",draft);Assert.Contains("WITH CHECK ADD CONSTRAINT",draft);
        Assert.DoesNotContain("ALTER COLUMN",draft);Assert.DoesNotContain("GRANT ",draft);Assert.DoesNotContain("CREATE TABLE",draft);
        Assert.True(File.Exists(Path.Combine(basePath,"src","TandisInvoice.SqlServer","Migrations","019_HistoricalSummaryImport.sql")));
        var baseline=JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(basePath,"tools","TandisInvoice.LocalHost","SqlSourceBaseline.json")));
        Assert.Equal(26,baseline.GetArrayLength());
        Assert.Contains(baseline.EnumerateArray(),e=>e.GetProperty("Name").GetString()=="019_HistoricalSummaryImport.sql"&&e.GetProperty("SHA256").GetString()=="1A5AFBA4C93A3BEC625F3ACF9B8207C3060395708E66CDF04E6B50265CC4F90E");
        foreach(var entry in baseline.EnumerateArray())
        {var file=Path.Combine(basePath,"src","TandisInvoice.SqlServer","Migrations",entry.GetProperty("Name").GetString()!);Assert.Equal(entry.GetProperty("SHA256").GetString(),Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));}
    }
    private sealed class ForbiddenStore:IExcelPersistence
    {public int Calls;public T Atomic<T>(Func<IExcelTransaction,T> action){Calls++;throw new InvalidOperationException("Storage must not run.");}}
}
