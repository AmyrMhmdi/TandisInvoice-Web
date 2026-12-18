using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class ProductionWorkflowTests
{
    private sealed class Fixture : IDisposable
    {
        internal string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisInvoice.ProductionWorkflow",Guid.NewGuid().ToString("N"));
        internal ApplicationPaths Paths {get;}
        internal SqliteConnectionFactory Factory=>new(Paths);
        internal SqliteMasterDataStore Masters=>new(Factory);
        internal SqliteInvoiceStore Invoices=>new(Factory);
        internal BackupRecoveryService Backups=>new(Factory);
        internal SqliteBusinessWorkflowStore Workflow=>new(Factory); // No project/Excel/Pilot dependency.
        internal InvoiceDocument Original {get;}
        internal Fixture(bool fresh=false)
        {
            Paths=ApplicationPaths.ForProduction(Path.Combine(Root,"Local"),Path.Combine(Root,"Install"));
            if(fresh)new ProductionSetup().Initialize(Paths,new(true,true));
            else
            {
                // Synthetic pre-feature production schema 7, never a copied TEST database.
                new DatabaseInitializer(new ApplicationPaths(Paths.RootDirectory)).Initialize();
                Sql("UPDATE DeploymentState SET Mode='Active'");
            }
            Masters.SaveCompanySettings(new() {CompanyName="Synthetic seller",NextInvoiceNumber=7000,BankName="Original bank",IBAN="IR"+new string('1',24),CardNumber=new string('2',16)});
            var buyer=Masters.SaveCustomer(new() {Name="Synthetic buyer"});var product=Masters.SaveProduct(new() {Name="Synthetic product",Unit="عدد",DefaultUnitPriceMinor=1000});
            Original=Invoices.Get(Invoices.Issue(new() {Date=new(2026,11,6),Customer=CustomerSnapshot.From(buyer),Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit=product.Unit,QuantityMicros=1250000,UnitPriceRials=1000}]},"7000").Id);
        }
        internal object? Sql(string sql){using var db=Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText=sql;return q.ExecuteScalar();}
        internal HistoricalSummaryRow Row()=>new SqliteInvoiceSummaryReader(Factory).List().Rows.Single(r=>r.ApplicationInvoiceId==Original.Id);
        public void Dispose(){if(Directory.Exists(Root))Directory.Delete(Root,true);}
    }
    private sealed class BackupOverride(BackupRecoveryService native,Func<BackupResult> create) : IBackupRecovery
    {
        public BackupOptions Options()=>native.Options();public void SaveOptions(BackupOptions options)=>native.SaveOptions(options);
        public BackupResult Create()=>create();public BackupResult Verify(string path)=>native.Verify(path);
        public RestoreResult RestoreIsolated(string path)=>native.RestoreIsolated(path);public BackupResult? CreateIfDue()=>throw new NotSupportedException();
    }
    private static byte[] Hash(string path)=>SHA256.HashData(File.ReadAllBytes(path));
    private static CompanyBankAccount Bank(string name,bool primary=false)=>new() {BankName=name,IBAN="IR"+new string('3',24),CardNumber=new string('4',16),IsDefault=primary};

    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ExistingAndFreshProductionSupportBanksTaxSnapshotsAndReadOnlyRestart(bool fresh)
    {
        using var f=new Fixture(fresh);var original=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));
        var company=JsonSerializer.Serialize(f.Masters.GetCompanySettings());var history=f.Sql("SELECT count(*) FROM InvoiceStatusHistory");
        var backup=new ProductionWorkflowUpgrade(f.Factory).Enable(true);
        Assert.Equal(fresh,backup.Length==0);if(!fresh)f.Backups.Verify(backup);
        Assert.True(f.Workflow.Available);Assert.Equal(7L,f.Sql("PRAGMA user_version"));Assert.Equal(1L,f.Sql("SELECT Version FROM BusinessWorkflowSchema"));
        Assert.Equal(company,JsonSerializer.Serialize(f.Masters.GetCompanySettings()));Assert.Equal(history,f.Sql("SELECT count(*) FROM InvoiceStatusHistory"));
        var selected=f.Workflow.SaveBankAccount(Bank("Selected bank",true));
        var issued=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=7001,BankAccountId=selected.Id},"7001");
        var after=f.Invoices.Get(issued.Id);Assert.Equal(selected.Id,after.BankAccountId);Assert.Equal("Selected bank",JsonSerializer.Deserialize<CompanySettings>(after.CompanySnapshotJson)!.BankName);
        f.Workflow.SaveBankAccount(selected with {BankName="Changed master bank"});
        Assert.Equal("Selected bank",JsonSerializer.Deserialize<CompanySettings>(f.Invoices.Get(issued.Id).CompanySnapshotJson)!.BankName);
        Assert.Equal(original,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
        var row=f.Row();f.Workflow.SetTaxStatus(row,"اعلام شده",row.Status,true);row=f.Row();f.Workflow.SetTaxStatus(row,"اعلام نشده",row.Status,true);
        Assert.Equal(1L,f.Sql("SELECT EverReported FROM InvoiceReportingStates WHERE RecordId="+f.Original.Id));
        Assert.Equal(7002L,f.Masters.GetCompanySettings().NextInvoiceNumber);
        var bytes=Hash(f.Paths.DatabasePath);new DatabaseInitializer(f.Paths).Initialize();Assert.Equal("",new ProductionWorkflowUpgrade(f.Factory).Enable(true));
        Assert.Equal(bytes,Hash(f.Paths.DatabasePath));Assert.True(f.Workflow.Available);
        var final=f.Backups.Create();f.Backups.Verify(final.Directory);
        var restored=RestoreReview.OpenPaths(f.Backups.RestoreIsolated(final.Directory).RootDirectory);
        var restoredFactory=new SqliteConnectionFactory(restored);
        Assert.False(new SqliteBusinessWorkflowStore(restoredFactory).Available);
        Assert.Equal(JsonSerializer.Serialize(f.Workflow.BankAccounts()),JsonSerializer.Serialize(new SqliteBusinessWorkflowStore(restoredFactory).BankAccounts()));
        Assert.Equal(2,new SqliteInvoiceSummaryReader(restoredFactory).List().Rows.Count);
        Assert.Equal(original,JsonSerializer.Serialize(new SqliteInvoiceStore(restoredFactory).Get(f.Original.Id)));
        Assert.Throws<DataValidationException>(()=>new ProductionWorkflowUpgrade(restoredFactory).Enable(true));
        if(!fresh)
        {
            var before=RestoreReview.OpenPaths(f.Backups.RestoreIsolated(backup).RootDirectory);
            Assert.Equal(original,JsonSerializer.Serialize(new SqliteInvoiceStore(new(before)).Get(f.Original.Id)));
            Assert.False(new SqliteBusinessWorkflowStore(new(before)).Available);
        }
    }

    [Fact]
    public void ProductionViewModelsEnableApprovedControlsWithoutExcelPilotDependencies()=>WpfTest.Run(async()=>
    {
        using var f=new Fixture();new ProductionWorkflowUpgrade(f.Factory).Enable(true);
        var settings=new SettingsViewModel(f.Masters,workflow:f.Workflow);await settings.InitializeAsync();Assert.True(settings.HasBankAccountsFeature);Assert.Single(settings.BankAccounts);
        var editor=new InvoiceEditorViewModel(f.Masters,f.Invoices,f.Original.Id,workflow:f.Workflow,summaries:new SqliteInvoiceSummaryReader(f.Factory),confirmTax:_=>true);
        await editor.InitializeAsync();Assert.True(editor.HasBankAccounts);Assert.True(editor.CanChangeTaxStatus);
        await editor.ChangeTaxStatusAsync("اعلام شده");Assert.False(editor.IsError,editor.Message);Assert.Equal("اعلام شده",f.Row().Status);
        f.Invoices.Cancel(f.Original.Id,f.Original.Revision,"Synthetic cancellation");await editor.InitializeAsync();Assert.False(editor.CanChangeTaxStatus);
    });

    [Fact]
    public void UpgradePreservesPriorVerifiedBackupsAndConcurrentUpgradeCannotDuplicateSchema()
    {
        using var f=new Fixture();f.Backups.SaveOptions(new(f.Paths.BackupDirectory,2));var one=f.Backups.Create();var two=f.Backups.Create();
        var upgrade=new ProductionWorkflowUpgrade(f.Factory) {Checkpoint=p=>{if(p=="BackupVerified")Assert.Throws<IOException>(()=>new ProductionWorkflowUpgrade(f.Factory).Enable(true));}};
        var backup=upgrade.Enable(true);f.Backups.Verify(one.Directory);f.Backups.Verify(two.Directory);f.Backups.Verify(backup);
        Assert.Equal(3,Directory.GetDirectories(f.Paths.BackupDirectory,"TandisBackup-*").Length);
        Assert.Equal(1L,f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='ProductionWorkflowEnabled'"));
    }

    [Fact]
    public void NullableLegacyBankIsPreservedWithoutChangingExistingSnapshots()
    {
        using var f=new Fixture();f.Sql("UPDATE CompanySettings SET IBAN=NULL,CardNumber=NULL,BankInformation='Legacy information'");
        var original=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));new ProductionWorkflowUpgrade(f.Factory).Enable(true);
        var bank=Assert.Single(f.Workflow.BankAccounts());Assert.Equal("Original bank",bank.BankName);Assert.Equal("Legacy information",bank.Information);Assert.Equal("",bank.IBAN);Assert.True(bank.IsDefault);
        Assert.Equal(original,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
    }

    [Theory]
    [InlineData("Schema")][InlineData("BeforeCommit")][InlineData("Committed")]
    public void InterruptedUpgradeIsTransactionalAndRetryable(string point)
    {
        using var f=new Fixture();var original=JsonSerializer.Serialize(f.Original);var hash=Hash(f.Paths.DatabasePath);
        var upgrade=new ProductionWorkflowUpgrade(f.Factory) {Checkpoint=p=>{if(p==point)throw new IOException("Synthetic interruption");}};
        Assert.Throws<IOException>(()=>upgrade.Enable(true));
        Assert.Equal(point=="Committed",f.Workflow.Available);
        if(point!="Committed")Assert.Equal(hash,Hash(f.Paths.DatabasePath));
        new ProductionWorkflowUpgrade(f.Factory).Enable(true);Assert.True(f.Workflow.Available);
        Assert.Equal(1L,f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='ProductionWorkflowEnabled'"));
        Assert.Equal(original,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));Assert.Equal(7001L,f.Masters.GetCompanySettings().NextInvoiceNumber);
    }

    [Theory]
    [InlineData("failed")][InlineData("corrupt")][InlineData("foreign")]
    public void FailedCorruptOrForeignBackupCannotChangeSource(string kind)
    {
        using var f=new Fixture();using var other=new Fixture();var hash=Hash(f.Paths.DatabasePath);
        var recovery=new BackupOverride(f.Backups,()=>
        {
            if(kind=="failed")throw new IOException("Synthetic backup failure");
            var result=kind=="foreign"?other.Backups.Create():f.Backups.Create();
            if(kind=="corrupt")File.AppendAllText(Path.Combine(result.Directory,"database","company.db"),"Synthetic corruption");
            return result;
        });
        Assert.ThrowsAny<Exception>(()=>new ProductionWorkflowUpgrade(f.Factory,recovery).Enable(true));
        Assert.Equal(hash,Hash(f.Paths.DatabasePath));Assert.False(f.Workflow.Available);
    }

    [Fact]
    public void ConcurrentWriteAfterBackupAbortsUpgradeAndCanRetryWithFreshBackup()
    {
        using var f=new Fixture();var upgrade=new ProductionWorkflowUpgrade(f.Factory) {Checkpoint=p=>{if(p=="BackupVerified")f.Sql("UPDATE CompanySettings SET CompanyName='Concurrent synthetic edit'");}};
        Assert.Throws<DataValidationException>(()=>upgrade.Enable(true));Assert.False(f.Workflow.Available);Assert.Equal("Concurrent synthetic edit",f.Masters.GetCompanySettings().CompanyName);
        new ProductionWorkflowUpgrade(f.Factory).Enable(true);Assert.True(f.Workflow.Available);
    }

    [Theory]
    [InlineData("Pilot")][InlineData("Unconfigured")][InlineData("newer-base")][InlineData("newer-workflow")]
    public void WrongModeOrNewerVersionsAreRejectedWithoutChanges(string kind)
    {
        using var f=new Fixture();
        f.Sql(kind switch {"newer-base"=>"PRAGMA user_version=8","newer-workflow"=>"CREATE TABLE BusinessWorkflowSchema(Id INTEGER PRIMARY KEY,Version INTEGER); INSERT INTO BusinessWorkflowSchema VALUES(1,2)",_=>$"UPDATE DeploymentState SET Mode='{kind}'"});
        var hash=Hash(f.Paths.DatabasePath);Assert.ThrowsAny<Exception>(()=>new ProductionWorkflowUpgrade(f.Factory).Enable(true));Assert.Equal(hash,Hash(f.Paths.DatabasePath));
    }

    [Fact]
    public void CancellationAndMissingConfirmationDoNotTouchDatabase()
    {
        using var f=new Fixture();var hash=Hash(f.Paths.DatabasePath);Assert.Null(ProductionStartup.EnableWorkflow(f.Paths,_=>false));
        Assert.Throws<DataValidationException>(()=>new ProductionWorkflowUpgrade(f.Factory).Enable(false));Assert.Equal(hash,Hash(f.Paths.DatabasePath));
    }
}
