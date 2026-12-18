using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

internal sealed class RevisionFixture : IDisposable
{
    internal string Root {get;}=Path.Combine(Path.GetTempPath(),"TandisInvoice.RevisionTests",Guid.NewGuid().ToString("N"));
    internal ApplicationPaths Paths {get;}
    internal SqliteConnectionFactory Factory=>new(Paths);
    internal ExcelPilotFiles Files=>new(Root);
    internal SqliteInvoiceStore Invoices=>new(Factory,Files);
    internal BackupRecoveryService Backups=>new(Factory,Files);
    internal SqliteInvoiceCorrectionStore Corrections=>new(Factory,Files);
    internal InvoiceDocument Original {get;}
    internal RevisionFixture(string state="NotReported")
    {
        Paths=new(Path.Combine(Root,"TestOutput","Environment"));new DatabaseInitializer(Paths,pilot:true).Initialize();InvoiceRevisionEnvironment.InitializeNewTest(Factory,Files);
        var masters=new SqliteMasterDataStore(Factory);masters.SaveCompanySettings(new() {CompanyName="فروشنده TEST",NextInvoiceNumber=100,DefaultTaxBasisPoints=1000});
        var customer=masters.SaveCustomer(new() {Name="خریدار پیشین",Address="نشانی پیشین"});var product=masters.SaveProduct(new() {Name="جدول بتنی",ProductCode="TB-01",Unit="عدد",DefaultUnitPriceMinor=101});
        Original=Invoices.Get(Invoices.Issue(new() {Customer=CustomerSnapshot.From(customer),Notes="یادداشت پیشین",TaxBasisPoints=1000,Items=[new() {ProductId=product.Id,ProductName=product.Name,ProductCode=product.ProductCode,Unit=product.Unit,QuantityMicros=1000000,UnitPriceRials=101}]},"100").Id);
        if(state!="Unknown")InvoiceRevisionEnvironment.SeedFictionalTaxState(Factory,Files,Original.Id,state=="Reported");
        Backups.SaveOptions(new(Path.Combine(Root,"Backups")));
    }
    internal InvoiceDocument Change(InvoiceDocument? source=null)=> (source ?? Original) with {Customer=(source ?? Original).Customer with {Name="خریدار اصلاح‌شده",Address="نشانی جدید"},Notes="یادداشت جدید",Items=[Original.Items[0] with {QuantityMicros=1250000,UnitPriceRials=101,DiscountRials=1,StoredAmounts=null}]};
    internal object? Sql(string sql) {using var db=Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText=sql;return q.ExecuteScalar();}
    public void Dispose() {if(Directory.Exists(Root))Directory.Delete(Root,true);}
}

public sealed class InvoiceRevisionTests
{
    [Fact]
    public void CorrectsSameNumberWithVerifiedBackupImmutableBeforeAfterAuditAndCurrentSummary()
    {
        using var f=new RevisionFixture();var original=JsonSerializer.Serialize(f.Original);var result=f.Corrections.Correct(f.Change(),"اصلاح نشانی و مقدار",true);
        Assert.Equal("100",result.InvoiceNumber);Assert.Equal(f.Original.Id,result.Id);Assert.Equal(InvoiceStatus.Issued,result.Status);Assert.Equal(f.Original.Revision+1,result.Revision);Assert.Equal(new InvoiceTotals(126,1,125,13,138),result.Totals);Assert.True(result.RequiresRevisedOutput);Assert.Equal(101L,(long)f.Sql("SELECT NextInvoiceNumber FROM CompanySettings")!);
        var history=Assert.Single(f.Corrections.History(result.Id));Assert.Equal(original,JsonSerializer.Serialize(history.Before));Assert.Equal(result.Totals,history.After.Totals);Assert.Equal(Environment.UserName,history.Actor);Assert.Contains("اصلاح نشانی",history.Reason);f.Backups.Verify(history.BackupPath);
        Assert.Equal(1L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCorrected' AND json_extract(DetailsJson,'$.Reason')='اصلاح نشانی و مقدار'")!);
        var summary=new SqliteInvoiceSummaryReader(f.Factory).List();Assert.Single(summary.Rows);Assert.Equal(138m,summary.ValidTotal);Assert.Equal("خریدار اصلاح‌شده",summary.Rows[0].Cells[3]);Assert.Equal(result.Totals.Final,f.Invoices.List()[0].TotalRials);Assert.Contains("خروجی جدید",f.Invoices.List()[0].ExcelSyncLabel);
        Assert.Equal("خریدار پیشین",new SqliteMasterDataStore(f.Factory).SearchCustomers()[0].Name);
        Assert.Throws<SqliteException>(()=>f.Sql("UPDATE InvoiceCorrections SET Reason='tampered'"));Assert.Throws<SqliteException>(()=>f.Sql("DELETE FROM InvoiceCorrections"));Assert.Throws<SqliteException>(()=>f.Sql("UPDATE Invoices SET Notes='unsafe'"));
        Assert.Equal("یادداشت جدید",f.Invoices.Get(result.Id).Notes);
    }
    [Fact]
    public void RepeatedCorrectionsRetainEveryVersionAndStaleOrRenumberedRequestsAreRejected()
    {
        using var f=new RevisionFixture();var first=f.Corrections.Correct(f.Change(),"اول",true);var second=f.Corrections.Correct(f.Change(first) with {Notes="دوم"},"دوم",true);
        var history=f.Corrections.History(first.Id);Assert.Equal(2,history.Count);Assert.Equal(first.Notes,history[0].Before.Notes);Assert.Equal("یادداشت پیشین",history[1].Before.Notes);Assert.Equal("دوم",history[0].After.Notes);
        Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Change(),"درخواست قدیمی",true));Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(second with {InvoiceNumber="101"},"تغییر شماره",true));Assert.Equal(2,f.Corrections.History(first.Id).Count);Assert.Equal("100",f.Invoices.Get(first.Id).InvoiceNumber);
    }
    [Theory]
    [InlineData("Cancelled")][InlineData("Draft")]
    public void CancelledAndDraftInvoicesCannotBeCorrected(string state)
    {
        using var f=new RevisionFixture(state is "Reported" or "Unknown" ? state : "NotReported");var target=f.Original;
        if(state=="Cancelled")target=f.Invoices.Cancel(target.Id,target.Revision,"ابطال");
        if(state=="Draft")target=f.Invoices.SaveDraft(target with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=null});
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.False(f.Corrections.Access(target.Id).Allowed);Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Change(target),"اصلاح",true));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
    [Theory]
    [InlineData(false,"reason")][InlineData(true,"")][InlineData(true,"   ")]
    public void ConfirmationAndReasonAreRequired(bool confirm,string reason)
    {
        using var f=new RevisionFixture();var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Change(),reason,confirm));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
    [Fact]
    public void AuditFailureRollsBackSnapshotAmountsAndItemsWithoutConsumingNumber()
    {
        using var f=new RevisionFixture();f.Sql("CREATE TRIGGER FailCorrection BEFORE INSERT ON AuditLogs WHEN NEW.Action='InvoiceCorrected' BEGIN SELECT RAISE(ABORT,'fail'); END");var original=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));
        Assert.Throws<SqliteException>(()=>f.Corrections.Correct(f.Change(),"rollback",true));Assert.Equal(original,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));Assert.Empty(f.Corrections.History(f.Original.Id));Assert.Equal(101L,(long)f.Sql("SELECT NextInvoiceNumber FROM CompanySettings")!);Assert.NotEmpty(Directory.GetDirectories(Path.Combine(f.Root,"Backups"),"TandisBackup-*"));
    }
    [Fact]
    public void BackupFailureAndInterruptedWritePreserveTheCurrentInvoice()
    {
        using var f=new RevisionFixture();var before=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));var service=f.Corrections;service.Checkpoint=_=>throw new InvalidOperationException("interrupted");Assert.Throws<InvalidOperationException>(()=>service.Correct(f.Change(),"interrupt",true));Assert.Empty(service.History(f.Original.Id));Assert.Equal(before,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
        var failing=f.Backups;failing.Checkpoint=phase=> {if(phase=="Database")throw new IOException("backup unavailable");};service=new(f.Factory,f.Files,failing);Assert.Throws<DataValidationException>(()=>service.Correct(f.Change(),"backup fail",true));Assert.Equal(before,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
    }
    [Fact]
    public void RestartCancellationAndReplacementUseLatestValuesAndKeepPriorVersions()
    {
        using var f=new RevisionFixture();var revised=f.Corrections.Correct(f.Change(),"اصلاح",true);var restarted=new SqliteInvoiceStore(new SqliteConnectionFactory(f.Paths));Assert.Equal(revised.Totals,restarted.Get(revised.Id).Totals);Assert.Single(new SqliteInvoiceCorrectionStore(f.Factory,f.Files).History(revised.Id));
        Assert.Throws<DataValidationException>(()=>restarted.Cancel(revised.Id,f.Original.Revision,"قدیمی"));var cancelled=restarted.Cancel(revised.Id,revised.Revision,"ابطال پس از اصلاح");Assert.Equal(0m,new SqliteInvoiceSummaryReader(f.Factory).List().ValidTotal);var replacement=restarted.CreateReplacement(cancelled.Id);Assert.False(replacement.RequiresRevisedOutput);Assert.Equal(revised.Notes,replacement.Notes);Assert.Equal(revised.Customer,replacement.Customer);Assert.Equal("100",cancelled.InvoiceNumber);Assert.Single(f.Corrections.History(revised.Id));
    }
    [Fact]
    public void BackupRestoreRetainsVersionsButCannotEnableCorrectionInRecovery()
    {
        using var f=new RevisionFixture();f.Corrections.Correct(f.Change(),"اصلاح",true);var backup=f.Backups.Create();f.Backups.Verify(backup.Directory);var restored=f.Backups.RestoreIsolated(backup.Directory);var paths=RestoreReview.OpenPaths(restored.RootDirectory);var service=new SqliteInvoiceCorrectionStore(new(paths),f.Files);Assert.Single(service.History(f.Original.Id));Assert.False(service.Access(f.Original.Id).Allowed);Assert.Throws<DataValidationException>(()=>service.Correct(f.Change(),"restore",true));
    }
    [Fact]
    public void NormalDatabaseAndOldPilotCannotBeOptedInOrWrittenSilently()
    {
        using var normal=new TestDatabase();var factory=new SqliteConnectionFactory(normal.Paths);var files=new ExcelPilotFiles(Path.GetTempPath());var before=ExcelPilotFixture.Hash(normal.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>InvoiceRevisionEnvironment.InitializeNewTest(factory,files));Assert.False(new SqliteInvoiceCorrectionStore(factory,files).Access(1).Allowed);Assert.Equal(before,ExcelPilotFixture.Hash(normal.Paths.DatabasePath));
        using var old=new ExcelPilotFixture();old.Issue();before=ExcelPilotFixture.Hash(old.Db.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>InvoiceRevisionEnvironment.InitializeNewTest(old.Connections,old.Files));Assert.Equal(before,ExcelPilotFixture.Hash(old.Db.Paths.DatabasePath));
    }
    [Fact]
    public void CorrectionEditorReusesItemsAndBuyerWhileLockingNumberAndMetadata()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var confirmations=0;var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,corrections:f.Corrections,confirmCorrection:_=> {confirmations++;return true;});var view=new InvoiceEditorView(model);await model.InitializeAsync();Assert.True(model.CanBeginCorrection);model.BeginCorrectionCommand.Execute(null);Assert.True(model.IsCorrecting);Assert.True(model.CanEdit);Assert.False(model.CanEditNumber);Assert.True(model.CanEditMetadata);Assert.False(model.SaveDraftCommand.CanExecute(null));Assert.False(model.IssueCommand.CanExecute(null));Assert.False(model.CanCancel);
        model.Notes="اصلاح در رابط";model.Items[0].QuantityText="2";model.CorrectionReason="علت رابط";await model.CommitCorrectionAsync();Assert.False(model.IsError,model.Message);Assert.Equal(1,confirmations);Assert.False(model.IsCorrecting);Assert.True(model.IsReadOnly);Assert.Single(model.CorrectionHistory);Assert.Equal("100",f.Invoices.Get(model.InvoiceId).InvoiceNumber);Assert.Contains("خروجی",model.ExcelStatusLabel);Assert.False(model.CanSyncExcel);
        model.ViewRevisionCommand.Execute(model.CorrectionHistory[0].Before);Assert.NotNull(model.HistoryPresentation);Assert.Equal("یادداشت پیشین",model.HistoryPresentation.Notes);Assert.Equal(11,((DataGrid)((InvoiceDetailView)view.FindName("FinalizedViewer")).FindName("DetailItems")).Columns.Count);
    });
    [Fact]
    public void DecliningConfirmationAndDiscardingCorrectionNeverWritesInvoice()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,corrections:f.Corrections,confirmCorrection:_=>false);await model.InitializeAsync();var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);model.BeginCorrectionCommand.Execute(null);model.Notes="not saved";model.CorrectionReason="reason";await model.CommitCorrectionAsync();Assert.True(model.IsCorrecting);Assert.Empty(model.CorrectionHistory);Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));await model.DiscardCorrectionAsync();Assert.False(model.IsCorrecting);Assert.Equal("یادداشت پیشین",model.Notes);Assert.False(model.HasUnsavedChanges);
    });
    [Fact]
    public void RevisedInvoiceCannotOverwriteOrQueueAgainstPreviouslyExportedExcel()
    {
        using var f=new RevisionFixture();using var template=new ExcelPilotFixture(connect:false);
        var workbook=Path.Combine(f.Files.OutputDirectory,"revisions.xlsx");File.Copy(template.Working,workbook,overwrite:false);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);Assert.Equal(ExcelSyncState.Completed,sync.Synchronize(f.Original.Id).State);
        var original=f.Invoices.Get(f.Original.Id);var hash=ExcelPilotFixture.Hash(workbook);var job=JsonSerializer.Serialize(sync.Get(original.Id));
        Assert.True(f.Corrections.Access(original.Id).Allowed);
        var corrected=f.Corrections.Correct(f.Change(original),"اصلاح پس از خروجی",true);
        Assert.Equal(original.InvoiceNumber,corrected.InvoiceNumber);Assert.Equal(hash,ExcelPilotFixture.Hash(workbook));Assert.Equal(job,JsonSerializer.Serialize(sync.Get(original.Id)));
        Assert.Throws<DataValidationException>(()=>sync.Synchronize(original.Id));Assert.Equal(hash,ExcelPilotFixture.Hash(workbook));
    }
    [Fact]
    public void CorrectedInvoiceCannotBeQueuedIntoLaterConnectedLegacyExcel()
    {
        using var f=new RevisionFixture();var corrected=f.Corrections.Correct(f.Change(),"اصلاح پیش از اتصال",true);
        using var template=new ExcelPilotFixture(connect:false);var workbook=Path.Combine(f.Files.OutputDirectory,"later.xlsx");File.Copy(template.Working,workbook);
        var sync=new ExcelSynchronization(f.Factory,f.Files);sync.Connect(workbook);var hash=ExcelPilotFixture.Hash(workbook);
        Assert.Throws<DataValidationException>(()=>sync.Synchronize(corrected.Id));Assert.Null(sync.Get(corrected.Id));
        Assert.Equal(hash,ExcelPilotFixture.Hash(workbook));Assert.Equal(corrected.Totals,f.Invoices.Get(corrected.Id).Totals);
    }
    [Fact]
    public async Task ConcurrentCorrectionsHaveOnlyOneWinner()
    {
        using var f=new RevisionFixture();var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=> {try {f.Corrections.Correct(f.Change(),"همزمان",true);return true;}catch(DataValidationException) {return false;}})));
        Assert.Equal(1,results.Count(x=>x));Assert.Single(f.Corrections.History(f.Original.Id));Assert.Equal(1L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='InvoiceCorrected'")!);
    }
    [Theory]
    [InlineData("mode")][InlineData("history-conflict")]
    public void InvalidEnvironmentAndHistoricalConflictBlockWithoutChangingInvoices(string kind)
    {
        using var f=new RevisionFixture(kind=="unknown-tax" ? "Unknown" : "NotReported");
        if(kind=="mode")f.Sql("UPDATE DeploymentState SET Mode='RestoreReview'");
        if(kind=="history-conflict")f.Sql("CREATE TABLE HistoricalInvoiceSummaries(NumberKey TEXT);INSERT INTO HistoricalInvoiceSummaries VALUES('100')");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.False(f.Corrections.Access(f.Original.Id).Allowed);Assert.Throws<DataValidationException>(()=>f.Corrections.Correct(f.Change(),"blocked",true));Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
}
