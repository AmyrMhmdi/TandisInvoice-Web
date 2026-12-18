using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.App;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class RecoveryActivationTests
{
    private sealed class Fixture : IDisposable
    {
        internal RevisionFixture Source {get;}=new();private readonly DetailFixture history=new();private readonly SummaryFixture workbook=new();
        internal string Destination {get;}=Path.Combine(Path.GetTempPath(),"TandisInvoice-Activated-"+Guid.NewGuid().ToString("N"));
        internal InvoiceDocument Invoice {get;}
        internal Fixture(bool imported=false,bool excel=false,bool pilot=false)
        {
            BusinessWorkflowMigration.ApplyExistingTest(Source.Factory,Source.Files);var banks=new SqliteBusinessWorkflowStore(Source.Factory,Source.Files);
            var bank=banks.SaveBankAccount(new(){BankName="Synthetic bank",IBAN="IR"+new string('1',24),CardNumber=new string('2',16),IsDefault=true});
            Source.Corrections.Correct(Source.Change(),"Synthetic revision",true);
            Invoice=Source.Invoices.Get(Source.Invoices.Issue(Source.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=1010,BankAccountId=bank.Id},"1010").Id);
            if(imported){var store=new SqliteLegacyHistoryImportStore(Source.Factory,Source.Files);Assert.Equal(2,store.Import(store.Prepare(history.PathName)).Imported);}
            if(excel)
            {
                Source.Files.PrepareDirectories();var path=Path.Combine(Source.Files.OutputDirectory,"legacy.xlsx");File.Copy(workbook.PathName,path);var hash=BackupPackage.Hash(path);
                using var db=Source.Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText="""
                    INSERT INTO ExcelConnection VALUES(1,$path,$hash);
                    INSERT INTO ExcelSyncJobs(InvoiceId,WorkbookPath,Status,UpdatedAt,BaseHash,OutputHash,TemporaryPath,BackupPath,RetiredPath)
                    VALUES($id,$path,'Completed','Synthetic',$hash,$hash,$temp,$backup,$retired);
                    """;
                var backup=Path.Combine(Source.Files.BackupDirectory,"base.xlsx");File.Copy(path,backup);
                q.Parameters.AddWithValue("$path",path);q.Parameters.AddWithValue("$hash",hash);q.Parameters.AddWithValue("$id",Invoice.Id);q.Parameters.AddWithValue("$temp",Path.Combine(Source.Files.StageDirectory,"consumed.xlsx"));q.Parameters.AddWithValue("$backup",backup);q.Parameters.AddWithValue("$retired",Path.Combine(Source.Files.BackupDirectory,"retired.xlsx"));q.ExecuteNonQuery();
            }
            if(!pilot)Source.Sql("UPDATE DeploymentState SET Mode='Active'");
        }
        internal InvoiceDocument Draft(long number)=>Invoice with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=number,Items=Invoice.Items.Select(i=>i with {StoredAmounts=null}).ToArray()};
        public void Dispose()
        {
            if(!Path.GetFullPath(Destination).StartsWith(Path.GetFullPath(Path.GetTempPath())+"TandisInvoice-Activated-",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Unsafe test cleanup.");
            if(Directory.Exists(Destination))Directory.Delete(Destination,true);history.Dispose();workbook.Dispose();Source.Dispose();
        }
    }
    private static Dictionary<string,string> Hashes(string root)=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).ToDictionary(p=>Path.GetRelativePath(root,p),BackupPackage.Hash);
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ActivatesFreshRootAtomicallyPreservesRecordsAndRejects1010(bool pilot)
    {
        using var f=new Fixture(excel:true,pilot:pilot);var backup=f.Source.Backups.Create();var package=Hashes(backup.Directory);var original=BackupPackage.Hash(f.Source.Paths.DatabasePath);
        var documents=f.Source.Invoices.List().Select(i=>f.Source.Invoices.Get(i.Id)).ToArray();var revisions=JsonSerializer.Serialize(f.Source.Corrections.History(f.Source.Original.Id));
        var masters=new SqliteMasterDataStore(f.Source.Factory);var buyers=JsonSerializer.Serialize(masters.SearchCustomers());var products=JsonSerializer.Serialize(masters.SearchProducts());var settings=masters.GetCompanySettings();
        var accounts=JsonSerializer.Serialize(new SqliteBusinessWorkflowStore(f.Source.Factory,f.Source.Files).BankAccounts());
        var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);Assert.Equal(1011,plan.NextNumber);
        var paths=service.Activate(plan,new(true,true,true));Assert.Equal(f.Destination,paths.RootDirectory);Assert.False(File.Exists(Path.Combine(paths.RootDirectory,"RecoveryReview.json")));
        Assert.Equal(paths.RootDirectory,RecoveryActivation.OpenPaths(paths.RootDirectory).RootDirectory);var factory=new SqliteConnectionFactory(paths);Assert.False(DeploymentPolicy.IsRestricted(factory));
        Assert.Equal(paths.RootDirectory,RecoveryActivation.OpenPaths(paths.RootDirectory.ToUpperInvariant()+Path.DirectorySeparatorChar).RootDirectory,ignoreCase:true);
        Assert.Equal(pilot?"Pilot":"Active",RecoveryActivation.Mode(paths));var invoices=new SqliteInvoiceStore(factory);
        var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(paths.RootDirectory,"RecoveryFiles.json")))!;
        var expected=documents.Select(d=>d.ExcelSync is { } sync && mapping.TryGetValue(sync.WorkbookPath,out var path)?d with {ExcelSync=sync with {WorkbookPath=path}}:d);
        Assert.Equal(JsonSerializer.Serialize(expected),JsonSerializer.Serialize(invoices.List().Select(i=>invoices.Get(i.Id))));Assert.Equal(revisions,JsonSerializer.Serialize(new SqliteInvoiceCorrectionStore(factory).History(f.Source.Original.Id)));
        var restoredMasters=new SqliteMasterDataStore(factory);Assert.Equal(buyers,JsonSerializer.Serialize(restoredMasters.SearchCustomers()));Assert.Equal(products,JsonSerializer.Serialize(restoredMasters.SearchProducts()));Assert.Equal(JsonSerializer.Serialize(settings),JsonSerializer.Serialize(restoredMasters.GetCompanySettings()));
        Assert.Equal(accounts,JsonSerializer.Serialize(new SqliteBusinessWorkflowStore(factory,new(paths.RootDirectory)).BankAccounts()));
        Assert.Throws<DataValidationException>(()=>invoices.Issue(f.Draft(1010),"1010"));Assert.Equal("1011",invoices.Issue(f.Draft(1011),"1011").InvoiceNumber);
        var sync=new ExcelSynchronization(factory,new(paths.RootDirectory));Assert.False(sync.Connection().IsReady);Assert.Throws<DataValidationException>(()=>sync.Synchronize(f.Invoice.Id));sync.Recover();
        using(var db=factory.OpenConnection())
        {
            var context=RecoveryActivation.ReadContext(db,paths)!;Assert.False(context.ReconciliationVerified);Assert.True(context.ReconciliationAcknowledged);Assert.True(context.OldMachineStopped);Assert.Equal(f.Source.Backups.Options().Destination,context.PreviousBackupDestination);
            Assert.All(context.Artifacts,a=>{Assert.StartsWith(paths.RootDirectory+Path.DirectorySeparatorChar,a.OriginalPath);Assert.Equal(a.Sha256,BackupPackage.Hash(a.OriginalPath));});
        }
        var second=new BackupRecoveryService(factory);Assert.Equal(paths.BackupDirectory,second.Options().Destination);var saved=second.Create();second.Verify(saved.Directory);
        var review=second.RestoreIsolated(saved.Directory);var reviewPaths=RestoreReview.OpenPaths(review.RootDirectory);Assert.True(DeploymentPolicy.IsRestricted(new(reviewPaths)));Assert.Throws<DataValidationException>(()=>new SqliteInvoiceStore(new(reviewPaths)).Issue(f.Draft(1012),"1012"));
        Assert.Equal(original,BackupPackage.Hash(f.Source.Paths.DatabasePath));Assert.Equal(package,Hashes(backup.Directory));
    }
    [Fact]
    public void HistoricalIdentitiesAndSavedCounterProvideConservativeNextNumber()
    {
        using var f=new Fixture(imported:true);f.Source.Sql("UPDATE CompanySettings SET NextInvoiceNumber=2999");var saved=f.Source.Backups.Create();var service=new RecoveryActivation();var plan=service.Prepare(saved.Directory,f.Destination);Assert.Equal(3003,plan.NextNumber);Assert.Equal(2,plan.HistoricalCount);
        var source=new SqliteInvoiceSummaryReader(f.Source.Factory).List();var paths=service.Activate(plan,new(true,true,true));var restored=new SqliteInvoiceSummaryReader(new(paths)).List();Assert.Equal(source.Rows.Select(r=>r.Cells),restored.Rows.Select(r=>r.Cells));
        var historical=restored.Rows.Single(r=>r.Number==3001);Assert.NotNull(new SqliteHistoricalDetailStore(new(paths)).Get(historical));Assert.Equal(3003,new SqliteMasterDataStore(new(paths)).GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void HigherSavedSequenceIsNeverLowered()
    {
        using var f=new Fixture();f.Source.Sql("UPDATE CompanySettings SET NextInvoiceNumber=7000");var backup=f.Source.Backups.Create();Assert.Equal(7000,new RecoveryActivation().Prepare(backup.Directory,f.Destination).NextNumber);
    }
    [Theory]
    [InlineData("1")][InlineData("NULL")]
    public void PersistedIdentitiesRecoverMissingOrLowSequenceWithoutEditingSource(string counter)
    {
        using var f=new Fixture();f.Source.Sql("UPDATE CompanySettings SET NextInvoiceNumber="+counter);var backup=f.Source.Backups.Create();var before=BackupPackage.Hash(f.Source.Paths.DatabasePath);
        Assert.Equal(1011,new RecoveryActivation().Prepare(backup.Directory,f.Destination).NextNumber);Assert.Equal(before,BackupPackage.Hash(f.Source.Paths.DatabasePath));
    }
    [Fact]
    public void CheckpointsAndReadOnlyExportsCannotBePromoted()
    {
        using var f=new Fixture();var checkpoint=f.Source.Backups.CreateCorrectionDatabaseCheckpoint();Assert.Throws<DataValidationException>(()=>new RecoveryActivation().Prepare(checkpoint.Directory,f.Destination));
        var backup=f.Source.Backups.Create();var review=f.Source.Backups.RestoreIsolated(backup.Directory);var paths=RestoreReview.OpenPaths(review.RootDirectory);var exported=new BackupRecoveryService(new(paths)).Create();
        Assert.Throws<DataValidationException>(()=>new RecoveryActivation().Prepare(exported.Directory,f.Destination));Assert.False(Directory.Exists(f.Destination));
    }
    [Fact]
    public void ActivatedPilotStartsWithVisibleTestIdentity()=>WpfTest.Run(async()=>
    {
        using var f=new Fixture(pilot:true);var backup=f.Source.Backups.Create();var service=new RecoveryActivation();var paths=service.Activate(service.Prepare(backup.Directory,f.Destination),new(true,true,true));var window=new MainWindow(paths);
        try {await window.CurrentPageLoad;Assert.Contains("TEST",window.Title);var status=(System.Windows.Controls.TextBlock)window.FindName("WorkspaceStatus");Assert.Contains("TEST",status.Text);Assert.Equal(System.Windows.Visibility.Visible,status.Visibility);}
        finally {await window.CurrentPageLoad;window.Close();}
    });
    [Theory]
    [InlineData(false,true,true)][InlineData(true,false,true)][InlineData(true,true,false)]
    public void EveryAcknowledgementIsRequiredWithoutCreatingDestination(bool activate,bool stopped,bool reconciled)
    {
        using var f=new Fixture();var backup=f.Source.Backups.Create();var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);Assert.Throws<DataValidationException>(()=>service.Activate(plan,new(activate,stopped,reconciled)));Assert.False(Directory.Exists(f.Destination));
    }
    [Theory]
    [InlineData(1)][InlineData(2)][InlineData(3)]
    public void StartupCancellationAtEveryConfirmationNeverActivates(int cancelAt)
    {
        using var f=new Fixture();var backup=f.Source.Backups.Create();var calls=0;Assert.Null(RecoveryStartup.ActivateBackup(new(),backup.Directory,f.Destination,text=>{calls++;if(calls==2)Assert.Contains("مدرک",text);return calls!=cancelAt;}));Assert.Equal(cancelAt,calls);Assert.False(Directory.Exists(f.Destination));
    }
    [Theory]
    [InlineData("RestoreCopied")][InlineData("RestoreRemapped")][InlineData("BeforeActivationCommit")][InlineData("BeforeActivationPublish")]
    public void InterruptedActivationLeavesDestinationAbsentAndSourceRecoverable(string stage)
    {
        using var f=new Fixture(excel:true);var backup=f.Source.Backups.Create();var original=BackupPackage.Hash(f.Source.Paths.DatabasePath);var hashes=Hashes(backup.Directory);var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);
        service.Checkpoint=p=>{if(p==stage)throw new IOException("Synthetic interruption");};Assert.Throws<DataValidationException>(()=>service.Activate(plan,new(true,true,true)));Assert.False(Directory.Exists(f.Destination));Assert.Equal(original,BackupPackage.Hash(f.Source.Paths.DatabasePath));Assert.Equal(hashes,Hashes(backup.Directory));f.Source.Backups.Verify(backup.Directory);
    }
    [Fact]
    public void ExistingDestinationIsNeverOverwritten()
    {
        using var f=new Fixture();var backup=f.Source.Backups.Create();var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);
        Directory.CreateDirectory(f.Destination);var file=Path.Combine(f.Destination,"existing.txt");File.WriteAllText(file,"preserved");Assert.Throws<DataValidationException>(()=>service.Activate(plan,new(true,true,true)));Assert.Equal("preserved",File.ReadAllText(file));
    }
    [Fact]
    public void DestinationCreatedConcurrentlyAtPublishIsNeverOverwritten()
    {
        using var f=new Fixture();var backup=f.Source.Backups.Create();var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);
        service.Checkpoint=step=>{if(step=="BeforeActivationPublish"){Directory.CreateDirectory(f.Destination);File.WriteAllText(Path.Combine(f.Destination,"other-installation.txt"),"preserved");}};
        Assert.Throws<DataValidationException>(()=>service.Activate(plan,new(true,true,true)));Assert.Equal("preserved",File.ReadAllText(Path.Combine(f.Destination,"other-installation.txt")));Assert.False(File.Exists(Path.Combine(f.Destination,"Data","company.db")));
    }
    [Theory]
    [InlineData("invalid")][InlineData("conflict")][InlineData("noncanonical")]
    public void MissingOrConflictingHistoricalIdentitiesBlockActivation(string kind)
    {
        using var f=new Fixture(imported:true);var key=kind switch {"invalid"=>"invalid","noncanonical"=>"003333",_=>"1010"};
        f.Source.Sql($"INSERT INTO HistoricalInvoiceSummaries(BatchId,SourceRow,NumberKey,Fingerprint,Year,Period,InvoiceNumberOriginal,Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson) SELECT BatchId,99,'{key}',Fingerprint,Year,Period,'{key}',Customer,Status,Contract,Description,DateText,Net,Tax,Total,Rate,RawCellsJson FROM HistoricalInvoiceSummaries LIMIT 1");
        var backup=f.Source.Backups.Create();Assert.Throws<DataValidationException>(()=>new RecoveryActivation().Prepare(backup.Directory,f.Destination));Assert.False(Directory.Exists(f.Destination));
    }
    [Fact]
    public void CorruptionAndChangedApprovalBlockBeforePublication()
    {
        using var f=new Fixture();var backup=f.Source.Backups.Create();var service=new RecoveryActivation();var plan=service.Prepare(backup.Directory,f.Destination);Assert.Throws<DataValidationException>(()=>service.Activate(plan with {NextNumber=22},new(true,true,true)));
        File.AppendAllText(Path.Combine(backup.Directory,"database","company.db"),"synthetic corruption");Assert.Throws<InvalidDataException>(()=>service.Prepare(backup.Directory,f.Destination));Assert.False(Directory.Exists(f.Destination));
    }
}
