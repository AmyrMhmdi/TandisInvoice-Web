using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class CorrectionBackupValidationTests
{
    private static string ConnectSmallWorkbook(RevisionFixture f,ExcelPilotFixture template)
    {
        f.Files.PrepareDirectories();var workbook=Path.Combine(f.Files.OutputDirectory,"validation.xlsx");
        File.Copy(template.Working,workbook);new ExcelSynchronization(f.Factory,f.Files).Connect(workbook);return workbook;
    }

    [Fact]
    public void IdenticalContentProofIsSharedOnlyWithinOneSaveAndAllCopiesStillExist()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);ConnectSmallWorkbook(f,template);
        var scope=new WorkbookValidationScope();var backups=f.Backups;var result=backups.CreateForCorrection(scope);
        Assert.Equal(1,scope.ValidatedCount);backups.VerifyForCorrection(result.Directory,scope);
        Assert.Equal(1,scope.ValidatedCount);Assert.Equal(2,BackupPackage.ReadVerified(result.Directory,scope).Files.Count);
        var freshScope=new WorkbookValidationScope();backups.VerifyForCorrection(result.Directory,freshScope);Assert.Equal(1,freshScope.ValidatedCount);
        backups.Verify(result.Directory); // Standalone verification retains the complete, uncached checks.
    }

    [Theory]
    [InlineData("Checksum")][InlineData("ManifestSeal")][InlineData("DatabaseWithNewSeal")]
    public void TamperingAfterCreationStillBlocksSavingBeforeAnyRevision(string kind)
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);var workbook=ConnectSmallWorkbook(f,template);
        var original=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));var sourceHash=ExcelPilotFixture.Hash(workbook);var backups=f.Backups;
        backups.Checkpoint=phase=>
        {
            if(phase!="Verified")return;
            var stage=Directory.GetDirectories(backups.Options().Destination,"*.incomplete").Single();
            var path=Path.Combine(stage,"manifest.json");var manifest=JsonNode.Parse(File.ReadAllText(path))!;
            var payload=manifest["Files"]!.AsArray().Single(p=>(string?)p!["Kind"]=="Database")!;
            var target=BackupPackage.Resolve(stage,(string)payload["RelativePath"]!);
            if(kind=="ManifestSeal")File.AppendAllText(path,"changed after validation");
            else if(kind=="Checksum")File.AppendAllText(target,"changed after validation");
            else
            {
                {
                    using var db=BackupPackage.OpenDatabase(target,writable:true);BackupPackage.Scalar(db,"PRAGMA user_version=0");
                }
                payload["Sha256"]=BackupPackage.Hash(target);payload["Length"]=new FileInfo(target).Length;
                File.WriteAllText(path,manifest.ToJsonString());File.WriteAllText(Path.Combine(stage,"manifest.sha256"),BackupPackage.Hash(path));
            }
        };
        var corrections=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,backups);
        Assert.Throws<DataValidationException>(()=>corrections.Correct(f.Change(),"Must not save",true));
        Assert.Equal(original,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));Assert.Empty(corrections.History(f.Original.Id));
        Assert.Equal(sourceHash,ExcelPilotFixture.Hash(workbook));Assert.Equal(101L,f.Sql("SELECT NextInvoiceNumber FROM CompanySettings"));
        backups.Checkpoint=null;corrections.Correct(f.Change(),"Explicit retry",true);Assert.Single(corrections.History(f.Original.Id));
    }

    [Fact]
    public void LegacyWorkbookCheckpointStillRejectsChangedXmlEvenWithARepairedSeal()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);ConnectSmallWorkbook(f,template);
        var backups=f.Backups;var scope=new WorkbookValidationScope();var backup=backups.CreateForCorrection(scope);
        var path=Path.Combine(backup.Directory,"manifest.json");var manifest=JsonNode.Parse(File.ReadAllText(path))!;
        var payload=manifest["Files"]!.AsArray().Single(p=>(string?)p!["Kind"]=="Workbook")!;
        var target=BackupPackage.Resolve(backup.Directory,(string)payload["RelativePath"]!);
        using(var zip=ZipFile.Open(target,ZipArchiveMode.Update))
        {
            zip.GetEntry("xl/workbook.xml")!.Delete();
            using var writer=new StreamWriter(zip.CreateEntry("xl/workbook.xml").Open());writer.Write("<broken>");
        }
        payload["Sha256"]=BackupPackage.Hash(target);payload["Length"]=new FileInfo(target).Length;
        File.WriteAllText(path,manifest.ToJsonString());File.WriteAllText(Path.Combine(backup.Directory,"manifest.sha256"),BackupPackage.Hash(path));
        Assert.Throws<DataValidationException>(()=>backups.VerifyForCorrection(backup.Directory,scope));
        Assert.Throws<DataValidationException>(()=>backups.Verify(backup.Directory));
    }
}
