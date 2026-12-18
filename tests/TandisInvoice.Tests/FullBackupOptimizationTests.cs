using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class FullBackupOptimizationTests
{
    private static void ConnectRepeatedArtifacts(RevisionFixture fixture,ExcelPilotFixture template)
    {
        fixture.Files.PrepareDirectories();var path=Path.Combine(fixture.Files.OutputDirectory,"full.xlsx");File.Copy(template.Working,path);
        new ExcelSynchronization(fixture.Factory,fixture.Files).Connect(path);
        var hash=ExcelPilotFixture.Hash(path);var backup=Path.Combine(fixture.Files.BackupDirectory,"prior.xlsx");File.Copy(path,backup);
        var retired=Path.Combine(fixture.Files.StageDirectory,"retired.xlsx");File.Copy(path,retired);
        var temporary=Path.Combine(fixture.Files.StageDirectory,"absent.xlsx");
        string Esc(string value)=>value.Replace("'","''");
        fixture.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt,BaseHash,OutputHash,BackupPath,TemporaryPath,RetiredPath) VALUES({fixture.Original.Id},'Completed','{Esc(path)}','','Isolated','{hash}','{hash}','{Esc(backup)}','{Esc(temporary)}','{Esc(retired)}')");
    }

    [Fact]
    public void FullBackupStillIncludesEveryOriginalPathAndContentProofIsOperationScoped()
    {
        using var fixture=new RevisionFixture();using var template=new ExcelPilotFixture(false);ConnectRepeatedArtifacts(fixture,template);
        var service=fixture.Backups;var first=service.Create();var scope=new WorkbookValidationScope();
        var manifest=BackupPackage.ReadVerified(first.Directory,scope);
        Assert.Equal("Full",manifest.Purpose);Assert.Equal(4,manifest.Files.Count);Assert.Equal(3,manifest.Files.Count(p=>p.Kind!="Database"));
        Assert.Equal(1,scope.ValidatedCount);Assert.Equal(4,manifest.Files.Select(p=>p.OriginalPath).Distinct().Count());
        foreach(var file in manifest.Files)Assert.Equal(file.Sha256,BackupPackage.Hash(BackupPackage.Resolve(first.Directory,file.RelativePath)));
        var second=service.Create();BackupPackage.ReadVerified(second.Directory,scope);Assert.Equal(1,scope.ValidatedCount);
        var fresh=new WorkbookValidationScope();BackupPackage.ReadVerified(second.Directory,fresh);Assert.Equal(1,fresh.ValidatedCount);
        var originals=Directory.GetFiles(fixture.Files.OutputDirectory,"*.xlsx",SearchOption.AllDirectories);
        var restored=service.RestoreIsolated(second.Directory);
        var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(restored.RootDirectory,"RecoveryFiles.json")))!;
        Assert.Equal(4,mapping.Count);
        foreach(var original in originals)
            Assert.Equal(ExcelPilotFixture.Hash(original),ExcelPilotFixture.Hash(mapping[original]));
    }

    [Theory]
    [InlineData("PayloadHash")][InlineData("RehashedXml")][InlineData("RehashedDatabase")]
    public void RetentionAndStandaloneVerifyStillRejectCorruptPriorBackupsDespiteRepeatedContents(string corruption)
    {
        using var fixture=new RevisionFixture();using var template=new ExcelPilotFixture(false);ConnectRepeatedArtifacts(fixture,template);
        var service=fixture.Backups;service.SaveOptions(new(service.Options().Destination,2));var first=service.Create();var second=service.Create();
        var manifestPath=Path.Combine(first.Directory,"manifest.json");var json=JsonNode.Parse(File.ReadAllText(manifestPath))!;
        var payload=json["Files"]!.AsArray().First(p=>(string?)p!["Kind"]==(corruption=="RehashedDatabase" ? "Database" : "Workbook"))!;
        var target=BackupPackage.Resolve(first.Directory,(string)payload["RelativePath"]!);
        if(corruption=="PayloadHash")File.AppendAllText(target,"changed");
        else
        {
            if(corruption=="RehashedXml")
            {
                using var zip=ZipFile.Open(target,ZipArchiveMode.Update);zip.GetEntry("xl/workbook.xml")!.Delete();
                using var writer=new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open());writer.Write("<broken>");
            }
            else {using var db=BackupPackage.OpenDatabase(target,writable:true);BackupPackage.Scalar(db,"PRAGMA user_version=0");}
            payload["Sha256"]=BackupPackage.Hash(target);payload["Length"]=new FileInfo(target).Length;
            File.WriteAllText(manifestPath,json.ToJsonString());File.WriteAllText(Path.Combine(first.Directory,"manifest.sha256"),BackupPackage.Hash(manifestPath));
        }
        Assert.Throws<DataValidationException>(()=>service.Verify(first.Directory));
        var latest=service.Create();
        // Corrupt/unknown packages are preserved for investigation and never counted as valid retention sets.
        Assert.True(Directory.Exists(first.Directory));Assert.True(Directory.Exists(second.Directory));Assert.True(Directory.Exists(latest.Directory));
        Assert.Equal(3,Directory.GetDirectories(service.Options().Destination,"TandisBackup-*").Length);
        service.Verify(second.Directory);service.Verify(latest.Directory);
    }
}
