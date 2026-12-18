using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class SqliteCorrectionRecoveryTests
{
    private static Dictionary<string,string> Rows(SqliteConnection connection)
    {
        var tables=new List<string>();using(var q=connection.CreateCommand())
        {
            q.CommandText="SELECT name FROM sqlite_master WHERE type='table' AND name<>'DeploymentState' ORDER BY name";
            using var r=q.ExecuteReader();while(r.Read())tables.Add(r.GetString(0));
        }
        var result=new Dictionary<string,string>();
        foreach(var table in tables)
        {
            using var q=connection.CreateCommand();q.CommandText="SELECT * FROM \""+table.Replace("\"","\"\"")+"\" ORDER BY rowid";
            using var r=q.ExecuteReader();var rows=new List<object?[]>();
            while(r.Read()){var values=new object[r.FieldCount];r.GetValues(values);rows.Add(values.Select(v=>v is DBNull ? null : v).ToArray());}
            result[table]=JsonSerializer.Serialize(rows);
        }
        return result;
    }

    [Fact]
    public void DatabaseOnlyCheckpointRestoresAllAuthoritativeTablesIncludingWalAndLegacyMetadata()
    {
        using var f=new RevisionFixture();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);
        var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);
        workflow.SaveBankAccount(new(){BankName="Synthetic account",IBAN="IR"+new string('1',24),CardNumber=new string('2',16),IsDefault=true});
        var row=new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single();workflow.SetTaxStatus(row,"اعلام شده",row.Status,true);
        var first=f.Corrections.Correct(f.Change(),"Earlier version",true);
        var other=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null},"101");
        f.Invoices.Cancel(other.Id,other.Revision,"Synthetic cancellation");
        var hash=new string('0',64);
        f.Sql($"INSERT INTO ExcelConnection VALUES(1,'unavailable.xlsx','{hash}'); INSERT INTO ExcelSyncJobs(InvoiceId,WorkbookPath,Status,UpdatedAt) VALUES({first.Id},'unavailable.xlsx','Pending','Synthetic')");
        using var source=f.Factory.OpenConnection();BackupPackage.Scalar(source,"PRAGMA journal_mode=WAL");
        BackupPackage.Scalar(source,"CREATE TABLE WalRecoveryProbe(Value TEXT);INSERT INTO WalRecoveryProbe VALUES('Committed only in WAL')");
        var expected=Rows(source);var original=JsonSerializer.Serialize(f.Invoices.Get(first.Id));
        var changed=f.Corrections.Correct(first with {Notes="New current revision"},"Independent correction",true);
        var history=f.Corrections.History(first.Id);Assert.Equal(2,history.Count);
        var manifest=BackupPackage.ReadVerified(history[0].BackupPath);Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);
        Assert.Equal("Database",Assert.Single(manifest.Files).Kind);Assert.Empty(manifest.UnavailableArtifacts!);
        var restored=f.Backups.RestoreIsolated(history[0].BackupPath);var paths=RestoreReview.OpenPaths(restored.RootDirectory);
        using(var review=BackupPackage.OpenDatabase(paths.DatabasePath))
        {
            var actual=Rows(review);Assert.Equal(expected.Keys,actual.Keys);foreach(var table in expected.Keys)Assert.Equal(expected[table],actual[table]);
            Assert.Equal("RestoreReview",BackupPackage.Scalar(review,"SELECT Mode FROM DeploymentState"));
            Assert.Equal("ok",BackupPackage.Scalar(review,"PRAGMA integrity_check"));
        }
        var factory=new SqliteConnectionFactory(paths);var recovered=new SqliteInvoiceStore(factory);
        Assert.Equal(original,JsonSerializer.Serialize(recovered.Get(first.Id)));
        Assert.Single(new SqliteInvoiceCorrectionStore(factory).History(first.Id));
        Assert.Throws<DataValidationException>(()=>recovered.Issue(new(),"102"));
        Assert.False(new SqliteInvoiceCorrectionStore(factory).Access(first.Id).Allowed);
        Assert.Throws<DataValidationException>(()=>new ExcelSynchronization(factory,f.Files).Synchronize(first.Id));
        Assert.Equal("اعلام شده",new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single(r=>r.ApplicationInvoiceId==changed.Id).Status);
        Assert.Contains("پشتیبان کامل",restored.Report);
    }

    [Fact]
    public void LockedOriginalAndRecoveryWorkbooksRemainUntouchedAndFullBackupsStayStrict()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(false);f.Files.PrepareDirectories();
        var workbook=Path.Combine(f.Files.OutputDirectory,"untouched.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);sync.Synchronize(f.Original.Id);
        var files=Directory.GetFiles(f.Files.OutputDirectory,"*.xlsx",SearchOption.AllDirectories).ToDictionary(p=>p,ExcelPilotFixture.Hash);
        var metadata=JsonSerializer.Serialize(sync.Get(f.Original.Id));var held=new List<FileStream>();
        try
        {
            foreach(var file in files.Keys)held.Add(new(file,FileMode.Open,FileAccess.Read,FileShare.None));
            Assert.Throws<DataValidationException>(()=>f.Backups.Create());
            var result=f.Corrections.Correct(f.Change(),"No workbook involvement",true);
            var manifest=BackupPackage.ReadVerified(f.Corrections.History(result.Id)[0].BackupPath);
            Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);Assert.Single(manifest.Files);
            Assert.Equal(metadata,JsonSerializer.Serialize(sync.Get(f.Original.Id)));
        }
        finally {foreach(var stream in held)stream.Dispose();}
        foreach(var file in files)Assert.Equal(file.Value,ExcelPilotFixture.Hash(file.Key));
        var full=BackupPackage.ReadVerified(f.Backups.Create().Directory);
        Assert.Equal("Full",full.Purpose);Assert.Contains(full.Files,f=>f.Kind=="Workbook");Assert.Contains(full.Files,f=>f.Kind=="SyncArtifact");
    }

    [Fact]
    public void DatabaseOnlyScopeCannotBeUsedToHideAnExternalPayload()
    {
        using var f=new RevisionFixture();var backup=f.Backups.CreateCorrectionDatabaseCheckpoint();
        var path=Path.Combine(backup.Directory,"manifest.json");var json=JsonNode.Parse(File.ReadAllText(path))!;
        json["Files"]!.AsArray().Add(new JsonObject { ["Kind"]="Workbook",["RelativePath"]="files/extra.xlsx",["OriginalPath"]="untouched.xlsx",["Sha256"]=new string('0',64),["Length"]=0 });
        File.WriteAllText(path,json.ToJsonString());File.WriteAllText(Path.Combine(backup.Directory,"manifest.sha256"),BackupPackage.Hash(path));
        Assert.Throws<DataValidationException>(()=>f.Backups.Verify(backup.Directory));
        Assert.Throws<DataValidationException>(()=>f.Backups.RestoreIsolated(backup.Directory));
    }
}
