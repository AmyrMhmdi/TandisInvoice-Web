using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.Tests;

public sealed class BackupRecoveryTests
{
    private sealed class Crash : Exception;
    private static BackupRecoveryService Service(TestDatabase db)=>new(new SqliteConnectionFactory(db.Paths));
    private static string Hash(string path)=>BackupPackage.Hash(path);
    private static string Rows(SqliteConnection db,string table,IReadOnlyDictionary<string,string>? mapping=null)
    {
        using var command=db.CreateCommand(); command.CommandText="SELECT * FROM "+table+" ORDER BY 1"; using var reader=command.ExecuteReader(); var result=new List<object?[]>();
        while(reader.Read()) {var values=new object[reader.FieldCount]; reader.GetValues(values);
            if(mapping is not null && table is "ExcelConnection" or "ExcelSyncJobs")
                for(var i=0;i<values.Length;i++)if(reader.GetName(i) is "WorkbookPath" or "TemporaryPath" or "BackupPath" or "RetiredPath" && values[i] is string path && mapping.TryGetValue(path,out var mapped))values[i]=mapped;
            result.Add(values.Select(v=>v is DBNull ? null : v).ToArray());}
        return JsonSerializer.Serialize(result);
    }
    [Fact]
    public void OnlineBackupIncludesCommittedWalDataWithoutCopyingALiveDatabaseFile()
    {
        using var db=new TestDatabase(); using var source=new SqliteConnectionFactory(db.Paths).OpenConnection();
        using var command=source.CreateCommand(); command.CommandText="PRAGMA journal_mode=WAL"; command.ExecuteScalar();
        command.CommandText="CREATE TABLE WalProbe(Value TEXT); INSERT INTO WalProbe VALUES('committed in WAL')"; command.ExecuteNonQuery();
        Assert.True(new FileInfo(db.Paths.DatabasePath+"-wal").Length>0);
        var result=Service(db).Create(); Service(db).Verify(result.Directory);
        using var backup=BackupPackage.OpenDatabase(Path.Combine(result.Directory,"database","company.db"));
        Assert.Equal("committed in WAL",BackupPackage.Scalar(backup,"SELECT Value FROM WalProbe"));
        Assert.False(File.Exists(Path.Combine(result.Directory,"database","company.db-wal")));
    }
    [Fact]
    public void CompleteRestorePreservesInvoicesSnapshotsCountersCancellationLinksHistoryAndSyncStates()
    {
        using var f=new ExcelPilotFixture(); var first=f.Issue(); f.Sync.Synchronize(first.Id); f.Invoices.Cancel(first.Id,first.Revision,"علت تاریخی");
        var replacement=f.Invoices.CreateReplacement(first.Id); var second=f.Invoices.Issue(replacement,"2130"); f.Sync.Synchronize(second.Id);
        f.Issue(2131); var fourth=f.Issue(2132);
        using(var locked=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) Assert.Equal(ExcelSyncState.Failed,f.Sync.Synchronize(fourth.Id).State);
        var service=new BackupRecoveryService(f.Connections,f.Files); var original=Hash(f.Working); var result=service.Create(); var restore=service.RestoreIsolated(result.Directory);
        using var live=BackupPackage.OpenDatabase(f.Db.Paths.DatabasePath); using var restored=BackupPackage.OpenDatabase(Path.Combine(restore.RootDirectory,"Data","company.db"));
        var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(restore.RootDirectory,"RecoveryFiles.json")))!;
        foreach(var table in new[]{"Invoices","InvoiceItems","CompanySettings","InvoiceStatusHistory","AuditLogs","ExcelConnection","ExcelSyncJobs"}) Assert.Equal(Rows(live,table,mapping),Rows(restored,table));
        Assert.Equal(2133L,BackupPackage.Scalar(restored,"SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal("RestoreReview",BackupPackage.Scalar(restored,"SELECT Mode FROM DeploymentState"));
        Assert.Equal(original,Hash(mapping[f.Working])); Assert.Equal(original,Hash(f.Working)); Assert.NotEqual(f.Working,mapping[f.Working]);
        var paths=RestoreReview.OpenPaths(restore.RootDirectory); new DatabaseInitializer(paths).Initialize();
        var factory=new SqliteConnectionFactory(paths); Assert.True(DeploymentPolicy.IsRestricted(factory));
        var store=new SqliteInvoiceStore(factory,f.Files);
        Assert.Throws<DataValidationException>(()=>store.Issue(f.Draft(2133),"2133"));
        Assert.Throws<DataValidationException>(()=>new ExcelSynchronization(factory,f.Files).Synchronize(second.Id));
        using var queryOnly=factory.OpenConnection(); using var write=queryOnly.CreateCommand(); write.CommandText="UPDATE CompanySettings SET NextInvoiceNumber=1"; Assert.Throws<SqliteException>(()=>write.ExecuteNonQuery());
        Assert.Equal(original,Hash(f.Working));
    }
    [Theory]
    [InlineData("Prepared")][InlineData("Retired")][InlineData("Published")]
    public void InterruptedSynchronizationBackupRestoresCompleteJournalAndRecoveryArtifacts(string stage)
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var sync=f.Sync; sync.Checkpoint=point=> {if(point==stage) throw new Crash();};
        Assert.Throws<Crash>(()=>sync.Synchronize(issued.Id));
        var service=new BackupRecoveryService(f.Connections,f.Files); var backup=service.Create(); var restored=service.RestoreIsolated(backup.Directory);
        using var review=BackupPackage.OpenDatabase(Path.Combine(restored.RootDirectory,"Data","company.db"));
        Assert.Equal("Pending",BackupPackage.Scalar(review,"SELECT Status FROM ExcelSyncJobs"));
        var map=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(restored.RootDirectory,"RecoveryFiles.json")))!;
        using var command=review.CreateCommand(); command.CommandText="SELECT BackupPath,RetiredPath,TemporaryPath FROM ExcelSyncJobs"; using var reader=command.ExecuteReader(); Assert.True(reader.Read());
        Assert.Contains(reader.GetString(0),map.Values);Assert.True(File.Exists(reader.GetString(0)));
        if(stage=="Retired") {Assert.False(File.Exists(f.Working)); Assert.Contains(reader.GetString(1),map.Values);Assert.Contains(reader.GetString(2),map.Values);Assert.True(File.Exists(reader.GetString(1))); Assert.True(File.Exists(reader.GetString(2)));}
        f.Sync.Recover(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Get(issued.Id)!.State);
        Assert.Equal("Pending",BackupPackage.Scalar(review,"SELECT Status FROM ExcelSyncJobs"));
    }
    [Theory]
    [InlineData("Database")][InlineData("Files")][InlineData("Verified")]
    public void FailedBackupsDoNotPublishPartialSetsOrDeleteGoodBackupsOrChangeLiveData(string boundary)
    {
        using var db=new TestDatabase(); var service=Service(db); var good=service.Create(); var before=Hash(db.Paths.DatabasePath);
        service.Checkpoint=point=> {if(point==boundary) throw new IOException("injected failure");};
        Assert.Throws<DataValidationException>(()=>service.Create()); Assert.Equal(before,Hash(db.Paths.DatabasePath)); Service(db).Verify(good.Directory);
        Assert.Single(Directory.GetDirectories(db.Paths.BackupDirectory,"TandisBackup-*"));
    }
    [Theory]
    [InlineData("manifest.json")][InlineData("manifest.sha256")][InlineData("database/company.db")][InlineData("unexpected.txt")]
    public void CorruptOrUnexpectedBackupFilesAreRejectedBeforeAnyRestore(string relative)
    {
        using var db=new TestDatabase(); var service=Service(db); var backup=service.Create(); var original=Hash(db.Paths.DatabasePath);
        File.AppendAllText(Path.Combine(backup.Directory,relative.Replace('/',Path.DirectorySeparatorChar)),"corruption");
        Assert.Throws<DataValidationException>(()=>service.Verify(backup.Directory)); Assert.Throws<DataValidationException>(()=>service.RestoreIsolated(backup.Directory));
        Assert.Equal(original,Hash(db.Paths.DatabasePath)); Assert.False(Directory.Exists(db.Paths.RestoreDirectory));
    }
    [Fact]
    public void RehashedManifestCannotEscapeItsDirectory()
    {
        using var db=new TestDatabase(); var service=Service(db); var backup=service.Create(); var manifest=Path.Combine(backup.Directory,"manifest.json");
        var json=JsonNode.Parse(File.ReadAllText(manifest))!; json["Files"]![0]!["RelativePath"]="../../company.db"; File.WriteAllText(manifest,json.ToJsonString()); File.WriteAllText(Path.Combine(backup.Directory,"manifest.sha256"),Hash(manifest));
        Assert.Throws<DataValidationException>(()=>service.RestoreIsolated(backup.Directory)); Assert.False(Directory.Exists(db.Paths.RestoreDirectory));
    }
    [Fact]
    public void LockedExcelFailsBackupSafelyAndRetryCreatesACompleteSet()
    {
        using var f=new ExcelPilotFixture(); var service=new BackupRecoveryService(f.Connections,f.Files); var original=Hash(f.Working);
        using(var held=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) Assert.Throws<DataValidationException>(()=>service.Create());
        Assert.Equal(original,Hash(f.Working)); Assert.Empty(Directory.GetDirectories(f.Db.Paths.BackupDirectory,"TandisBackup-*"));
        service.Verify(service.Create().Directory);
    }
    [Fact]
    public void SeparateDestinationAndRetentionKeepNewestValidSetsAndNeverDeleteUnknownData()
    {
        using var first=new TestDatabase(); using var second=new TestDatabase(); var destination=Path.Combine(first.Paths.RootDirectory,"SeparateDriveStandIn");
        var service=Service(first); service.SaveOptions(new(destination,2));
        var foreign=Service(second); foreign.SaveOptions(new(destination,2)); var other=foreign.Create();
        var oldest=service.Create(); var next=service.Create(); var newest=service.Create();
        Assert.False(Directory.Exists(oldest.Directory)); Assert.True(Directory.Exists(next.Directory)); Assert.True(Directory.Exists(newest.Directory)); Assert.True(Directory.Exists(other.Directory));
        var unknown=Path.Combine(destination,"TandisBackup-user-data"); Directory.CreateDirectory(unknown); File.WriteAllText(Path.Combine(unknown,"keep.txt"),"user data");
        service.Create(); Assert.True(File.Exists(Path.Combine(unknown,"keep.txt"))); Assert.True(Directory.Exists(other.Directory));
    }
    [Fact]
    public void InvalidDestinationsAndRetentionAreRejectedWithoutTouchingData()
    {
        using var db=new TestDatabase(); var service=Service(db);
        Assert.Throws<DataValidationException>(()=>service.SaveOptions(new(db.Paths.DataDirectory,14)));
        Assert.Throws<DataValidationException>(()=>service.SaveOptions(new(db.Paths.BackupDirectory,1)));
        Assert.Throws<DataValidationException>(()=>service.SaveOptions(new(db.Paths.BackupDirectory,14,true,0)));
        var blocked=Path.Combine(db.Paths.RootDirectory,"not-a-folder"); File.WriteAllText(blocked,"existing file"); service.SaveOptions(new(blocked));
        Assert.Throws<DataValidationException>(()=>service.Create()); Assert.Equal("existing file",File.ReadAllText(blocked));
    }
    [Fact]
    public void RestoreAlwaysCreatesANewNonIssuingEnvironmentAndFailedRestoreDoesNotAffectLiveData()
    {
        using var db=new TestDatabase(); var service=Service(db); var backup=service.Create(); var before=Hash(db.Paths.DatabasePath);
        var first=service.RestoreIsolated(backup.Directory); var second=service.RestoreIsolated(backup.Directory); Assert.NotEqual(first.RootDirectory,second.RootDirectory); Assert.NotEqual(db.Paths.RootDirectory,first.RootDirectory);
        service.Checkpoint=step=> {if(step=="RestoreCopied") throw new IOException("injected");}; Assert.Throws<DataValidationException>(()=>service.RestoreIsolated(backup.Directory));
        Assert.Equal(before,Hash(db.Paths.DatabasePath)); Assert.Equal(7L,db.Scalar("PRAGMA user_version"));
        foreach(var root in Directory.GetDirectories(db.Paths.RestoreDirectory).Where(root=>!File.Exists(Path.Combine(root,"RecoveryReview.json")))) Assert.Throws<DataValidationException>(()=>RestoreReview.OpenPaths(root));
    }
    [Fact]
    public void AutomaticBackupsRespectOptInAndInterval()
    {
        using var db=new TestDatabase(); var service=Service(db); Assert.Null(service.CreateIfDue());
        service.SaveOptions(new(db.Paths.BackupDirectory,14,true,24)); Assert.NotNull(service.CreateIfDue()); Assert.Null(service.CreateIfDue());
    }
    [Fact]
    public void UnpublishedBackupDoesNotSuppressTheNextAutomaticAttempt()
    {
        using var db=new TestDatabase(); var service=Service(db); service.SaveOptions(new(db.Paths.BackupDirectory,14,true,24));
        var first=service.Create(); Directory.Move(first.Directory,first.Directory+".incomplete");
        var completed=service.CreateIfDue(); Assert.NotNull(completed); Assert.True(Directory.Exists(first.Directory+".incomplete")); service.Verify(completed.Directory);
    }
    [Fact]
    public void NetworkLiveDatabaseAndMovedClonesCannotIssueOrChangeTheSharedSequence()
    {
        Assert.Throws<DataValidationException>(()=>new ApplicationPaths(@"\\server\share\TandisInvoice").EnsureDirectories());
        using var f=new ExcelPilotFixture(false); f.Issue(); var copy=new ApplicationPaths(Path.Combine(f.Root,"CopiedData")); copy.EnsureDirectories();
        using(var source=BackupPackage.OpenDatabase(f.Db.Paths.DatabasePath))
        using(var destination=new SqliteConnection(new SqliteConnectionStringBuilder {DataSource=copy.DatabasePath,Pooling=false}.ToString())) {destination.Open(); source.BackupDatabase(destination);}
        new DatabaseInitializer(copy).Initialize(); var factory=new SqliteConnectionFactory(copy); Assert.True(DeploymentPolicy.IsRestricted(factory));
        Assert.Throws<DataValidationException>(()=>new SqliteInvoiceStore(factory).Issue(f.Draft(2130),"2130"));
        using var connection=factory.OpenConnection(); using var write=connection.CreateCommand(); write.CommandText="UPDATE CompanySettings SET NextInvoiceNumber=1"; Assert.Throws<SqliteException>(()=>write.ExecuteNonQuery());
        Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void FreshIndependentInstallationCannotIssueProductionNumbers()
    {
        using var f=new ExcelPilotFixture(false); var fresh=new ApplicationPaths(Path.Combine(f.Root,"FreshOfficeInstall")); new DatabaseInitializer(fresh).Initialize();
        var factory=new SqliteConnectionFactory(fresh); var masters=new SqliteMasterDataStore(factory);
        masters.SaveCompanySettings(new() {CompanyName="Second PC",NextInvoiceNumber=2129});
        Assert.Throws<DataValidationException>(()=>new SqliteInvoiceStore(factory).Issue(f.Draft(),"2129"));
        Assert.Equal(2129L,masters.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void AdditiveSchemaSevenMigrationPreservesDataAndRollsBackOnFailure()
    {
        using var db=new TestDatabase(6); db.Scalar("CREATE TABLE BackupPreferences(Conflict INTEGER)");
        Assert.Throws<SqliteException>(()=>new DatabaseInitializer(db.Paths).Initialize()); Assert.Equal(6L,db.Scalar("PRAGMA user_version")); Assert.Equal(0L,db.Scalar("SELECT count(*) FROM sqlite_master WHERE name='DeploymentState'"));
        db.Scalar("DROP TABLE BackupPreferences"); new DatabaseInitializer(db.Paths).Initialize(); new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(7L,db.Scalar("PRAGMA user_version")); Assert.Equal(1L,db.Scalar("SELECT count(*) FROM DeploymentState")); Assert.Equal("Active",db.Scalar("SELECT Mode FROM DeploymentState"));
    }
}
