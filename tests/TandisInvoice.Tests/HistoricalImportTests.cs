using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

internal sealed class ImportFixture : IDisposable
{
    internal SummaryFixture Source {get;}=new();
    internal string Root {get;}
    internal ApplicationPaths Paths {get;}
    internal SqliteConnectionFactory Factory=>new(Paths);
    internal ExcelPilotFiles Files=>new(Root);
    internal BackupRecoveryService Backups=>new(Factory,Files);
    internal SqliteHistoricalSummaryStore Store=>new(Factory,Files);
    internal ImportFixture(bool feature=true,bool details=false)
    {
        Root=Path.Combine(Source.Root,"NewDemo");Directory.CreateDirectory(Root);var id=Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(Root,PortablePaths.MarkerFile),JsonSerializer.Serialize(new PortableMarker(1,id)));
        HistoricalImportDemo.MarkNewPackage(Root,id);
        if(details)HistoricalDetailDemo.MarkNewPackage(Root,id);
        Paths=new(Path.Combine(Root,"TestOutput","Demo","Environment"),Root,id);new DatabaseInitializer(Paths,pilot:true).Initialize();
        new SqliteMasterDataStore(Factory).SaveCompanySettings(new() {CompanyName="فقط DEMO",NextInvoiceNumber=3000});
        if(feature)HistoricalImportDemo.InitializeNewDemo(Factory);
        if(details)HistoricalDetailDemo.InitializeNewDemo(Factory);
        Directory.CreateDirectory(Path.Combine(Root,"Backups"));Backups.SaveOptions(new(Path.Combine(Root,"Backups")));
    }
    internal long Scalar(string sql) {using var db=Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText=sql;return Convert.ToInt64(q.ExecuteScalar());}
    public void Dispose()=>Source.Dispose();
}

public sealed class HistoricalImportTests
{
    [Fact]
    public void PersistsAllTwelveOriginalFieldsAndMetadataWithoutCreatingInvoiceDetailsOrChangingNumbers()
    {
        using var f=new ImportFixture();f.Source.Edit(d=>Value(d,"C2","۰۰۳۰۰۱"));var store=f.Store;var plan=store.Prepare(f.Source.PathName);var sourceHash=ExcelPilotFixture.Hash(f.Source.PathName);
        var result=store.Import(plan);Assert.Equal(2,result.Imported);Assert.Equal(0,result.Errors);Assert.NotEmpty(result.BackupPath);f.Backups.Verify(result.BackupPath);
        var reopened=f.Store.List();Assert.Equal(2,reopened.Rows.Count);Assert.Equal(1,reopened.Cancelled);Assert.Equal(1100m,reopened.ValidTotal);
        Assert.Equal(plan.Preview.Rows[0].Cells,reopened.Rows[0].Cells);Assert.Equal("۰۰۳۰۰۱",reopened.Rows[0].Cells[2]);Assert.Contains("بدون اقلام",reopened.Rows[0].SourceInfo);Assert.Contains(plan.SourceSha256,reopened.Rows[0].SourceInfo);
        Assert.Equal(0,f.Scalar("SELECT count(*) FROM Invoices"));Assert.Equal(0,f.Scalar("SELECT count(*) FROM InvoiceItems"));Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));Assert.NotEmpty(result.NumberingWarning);
        Assert.Equal(7,f.Scalar("PRAGMA user_version"));Assert.Equal(1,f.Scalar("SELECT Version FROM HistoricalImportSchema"));Assert.Equal(sourceHash,ExcelPilotFixture.Hash(f.Source.PathName));
        using var db=f.Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText="SELECT SourceSha256,SourceLength,ImportedBy,ImportedAt,BackupPath,BackupManifestSha256,HeadersJson,SourceSheet FROM HistoricalImportBatches";using var r=q.ExecuteReader();Assert.True(r.Read());
        Assert.Equal(plan.SourceSha256,r.GetString(0));Assert.Equal(plan.SourceLength,r.GetInt64(1));Assert.NotEmpty(r.GetString(2));Assert.NotEmpty(r.GetString(3));Assert.StartsWith("portable:",r.GetString(4));Assert.Equal(64,r.GetString(5).Length);Assert.Equal(HistoricalSummaryReader.ExpectedHeaders,JsonSerializer.Deserialize<string[]>(r.GetString(6)));Assert.Equal("فاکتور کل",r.GetString(7));
    }
    [Fact]
    public void SameFileAndRenamedCopyAreIdempotentAndEveryAttemptHasVerifiedBackup()
    {
        using var f=new ImportFixture();var store=f.Store;var plan=store.Prepare(f.Source.PathName);Assert.Equal(2,store.Import(plan).Imported);
        Assert.Equal(2,store.Import(plan).Skipped);var copy=Path.Combine(f.Source.Root,"renamed.xlsx");File.Copy(f.Source.PathName,copy);
        var result=store.Import(store.Prepare(copy));Assert.Equal(2,result.Skipped);Assert.Equal(0,result.Imported);Assert.Equal(1,f.Scalar("SELECT count(*) FROM HistoricalImportBatches"));Assert.Equal(2,store.List().Rows.Count);
        var backups=Directory.GetDirectories(Path.Combine(f.Root,"Backups"),"TandisBackup-*");Assert.Equal(3,backups.Length);foreach(var backup in backups)f.Backups.Verify(backup);
    }
    [Fact]
    public void ChangedFileWithIdenticalRowsSkipsInsteadOfDuplicatingThem()
    {
        using var f=new ImportFixture();var store=f.Store;Assert.Equal(2,store.Import(store.Prepare(f.Source.PathName)).Imported);
        f.Source.Edit(d=>Row(d,99).SetAttributeValue("ht","18"));var result=store.Import(store.Prepare(f.Source.PathName));Assert.Equal(2,result.Skipped);Assert.Equal(0,result.Errors);Assert.Equal(2,store.List().Rows.Count);Assert.Equal(2,f.Scalar("SELECT count(*) FROM HistoricalImportBatches"));
    }
    [Fact]
    public void AnyPriorImportConflictRollsBackTheWholeFileIncludingUnrelatedNewRows()
    {
        using var f=new ImportFixture();var store=f.Store;store.Import(store.Prepare(f.Source.PathName));
        f.Source.Edit(d=> {Value(d,"F2","changed contract");Value(d,"C3","3003");});
        var result=store.Import(store.Prepare(f.Source.PathName));Assert.Equal(1,result.Conflicts);Assert.Equal(0,result.Imported);Assert.Equal(0,result.Errors);Assert.Equal(2,store.List().Rows.Count);Assert.Equal(1,f.Scalar("SELECT count(*) FROM HistoricalImportBatches"));Assert.DoesNotContain(store.List().Rows,r=>r.Number==3003);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void ExistingIssuedAndCancelledInvoiceNumbersConflictAndRemainUntouched(bool cancel)
    {
        using var f=new ImportFixture();var masters=new SqliteMasterDataStore(f.Factory);var customer=masters.SaveCustomer(new() {Name="نمونه"});var product=masters.SaveProduct(new() {Name="بتن",Unit="عدد",DefaultUnitPriceMinor=1000});
        var invoices=new SqliteInvoiceStore(f.Factory);var invoice=invoices.Issue(new() {ProposedInvoiceNumber=3001,Customer=TandisInvoice.Core.Invoicing.CustomerSnapshot.From(customer),Items=[new() {ProductId=product.Id,ProductName="بتن",Unit="عدد",QuantityMicros=1000000,UnitPriceRials=1000}]},"3001");
        if(cancel)invoice=invoices.Cancel(invoice.Id,invoice.Revision,"آزمایش ابطال");var before=JsonSerializer.Serialize(invoices.Get(invoice.Id));var audit=f.Scalar("SELECT count(*) FROM AuditLogs");
        var result=f.Store.Import(f.Store.Prepare(f.Source.PathName));Assert.Equal(1,result.Conflicts);Assert.Equal(0,result.Imported);Assert.Empty(f.Store.List().Rows);Assert.Equal(before,JsonSerializer.Serialize(invoices.Get(invoice.Id)));Assert.Equal(audit,f.Scalar("SELECT count(*) FROM AuditLogs"));Assert.Equal(3002,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    }
    [Theory]
    [InlineData("Batch")][InlineData("Row")][InlineData("BeforeCommit")]
    public void WriteFailureRollsBackBatchAndRowsAndCanBeRetriedSafely(string point)
    {
        using var f=new ImportFixture();var store=f.Store;var plan=store.Prepare(f.Source.PathName);store.Checkpoint=p=> {if(p==point)throw new IOException("interrupted");};
        var result=store.Import(plan);Assert.Equal(1,result.Errors);Assert.Equal(0,result.Imported);Assert.Equal(0,f.Scalar("SELECT count(*) FROM HistoricalImportBatches"));Assert.Empty(store.List().Rows);f.Backups.Verify(result.BackupPath);
        store.Checkpoint=null;Assert.Equal(2,store.Import(plan).Imported);Assert.Equal(2,store.Import(plan).Skipped);Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    }
    private sealed class FailingBackup(IBackupRecovery real,bool verify) : IBackupRecovery
    {
        public BackupOptions Options()=>real.Options();public void SaveOptions(BackupOptions o)=>real.SaveOptions(o);
        public BackupResult Create()=>verify ? real.Create() : throw new DataValidationException("آزمایش شکست پشتیبان");
        public BackupResult Verify(string path)=>throw new DataValidationException("آزمایش شکست اعتبارسنجی");
        public RestoreResult RestoreIsolated(string path)=>real.RestoreIsolated(path);public BackupResult? CreateIfDue()=>real.CreateIfDue();
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void BackupOrVerificationFailurePreventsAllWrites(bool verify)
    {
        using var f=new ImportFixture();var store=new SqliteHistoricalSummaryStore(f.Factory,f.Files,new FailingBackup(f.Backups,verify));
        var result=store.Import(store.Prepare(f.Source.PathName));Assert.Equal(1,result.Errors);Assert.Empty(store.List().Rows);Assert.Equal(0,f.Scalar("SELECT count(*) FROM HistoricalImportBatches"));Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    }
    [Fact]
    public void SourceChangeAndTamperedPreviewRequireNewConfirmation()
    {
        using var f=new ImportFixture();var store=f.Store;var plan=store.Prepare(f.Source.PathName);plan.Preview.Rows[0].Total=999;Assert.Equal(1,store.Import(plan).Errors);
        plan=store.Prepare(f.Source.PathName);f.Source.Edit(d=>Value(d,"F2","updated source"));Assert.Equal(1,store.Import(plan).Errors);Assert.Empty(store.List().Rows);Assert.Empty(Directory.GetDirectories(Path.Combine(f.Root,"Backups"),"TandisBackup-*"));
    }
    [Fact]
    public void InvalidPreviewCannotImportEvenThroughTheService()
    {
        using var f=new ImportFixture();f.Source.Edit(d=>Value(d,"I2","bad"));var result=f.Store.Import(f.Store.Prepare(f.Source.PathName));Assert.True(result.Errors>0);Assert.Empty(f.Store.List().Rows);
    }
    [Fact]
    public void ConcurrentDatabaseChangeAfterBackupAbortsImportRatherThanUsingAnOlderSnapshot()
    {
        using var f=new ImportFixture();var store=f.Store;store.Checkpoint=p=> {if(p=="Backup")new SqliteMasterDataStore(f.Factory).SaveCustomer(new() {Name="تغییر همزمان"});};
        var result=store.Import(store.Prepare(f.Source.PathName));Assert.Equal(1,result.Errors);Assert.Contains(result.Details,d=>d.Contains("پس از تهیه"));Assert.Empty(store.List().Rows);Assert.Equal(1,f.Scalar("SELECT count(*) FROM Customers"));
    }
    [Fact]
    public void ImportedRowsAreImmutableAndRestoredOfflineIncludingCancelledTotals()
    {
        using var f=new ImportFixture();f.Store.Import(f.Store.Prepare(f.Source.PathName));
        using(var db=f.Factory.OpenConnection())using(var q=db.CreateCommand()) {q.CommandText="DELETE FROM HistoricalInvoiceSummaries";Assert.Throws<SqliteException>(()=>q.ExecuteNonQuery());q.CommandText="UPDATE HistoricalInvoiceSummaries SET Total=0";Assert.Throws<SqliteException>(()=>q.ExecuteNonQuery());}
        var backup=f.Backups.Create();var review=f.Backups.RestoreIsolated(backup.Directory);var restored=new SqliteHistoricalSummaryStore(new(RestoreReview.OpenPaths(review.RootDirectory)));
        Assert.False(restored.CanImport);Assert.Equal(2,restored.List().Rows.Count);Assert.Equal(1,restored.List().Cancelled);Assert.Equal(1100m,restored.List().ValidTotal);
        var renamed=f.Source.PathName+".away";File.Move(f.Source.PathName,renamed);try {Assert.Equal(1100m,f.Store.List().ValidTotal);}finally {File.Move(renamed,f.Source.PathName);}
        Assert.Equal(1,restored.Import(f.Store.Prepare(f.Source.PathName)).Errors);
    }
    [Fact]
    public void NormalDatabasesCannotBeEnabledOrImportedAndFeatureMigrationRollsBackSafely()
    {
        using var source=new SummaryFixture();using var db=new TestDatabase();var store=new SqliteHistoricalSummaryStore(new(db.Paths));var before=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        Assert.False(store.CanImport);Assert.False(HistoricalImportDemo.HasSchema(new(db.Paths)));Assert.Equal(1,store.Import(store.Prepare(source.PathName)).Errors);Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));
        using var f=new ImportFixture(false);using(var connection=f.Factory.OpenConnection())using(var q=connection.CreateCommand()) {q.CommandText="CREATE TABLE HistoricalInvoiceSummaries(Id INTEGER); INSERT INTO HistoricalInvoiceSummaries VALUES(42)";q.ExecuteNonQuery();}
        Assert.Throws<SqliteException>(()=>HistoricalImportDemo.InitializeNewDemo(f.Factory));Assert.False(HistoricalImportDemo.HasSchema(f.Factory));Assert.Equal(42,f.Scalar("SELECT Id FROM HistoricalInvoiceSummaries"));Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Throws<DataValidationException>(()=>HistoricalImportDemo.MarkNewPackage(f.Root,f.Paths.PortableDatabaseId!));
    }
    [Fact]
    public void ExplicitConfirmationAndStoredPageReloadDoNotRequireSelectingExcelAgain()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var allow=false;var prompts=0;var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store,_=> {prompts++;return allow;});await model.InitializeAsync();Assert.Empty(model.Rows.Cast<HistoricalSummaryRow>());
        await model.OpenAsync(f.Source.PathName);Assert.True(model.CanImport);await model.ImportAsync();Assert.Equal(1,prompts);Assert.Empty(f.Store.List().Rows);Assert.Empty(Directory.GetDirectories(Path.Combine(f.Root,"Backups"),"TandisBackup-*"));
        allow=true;await model.ImportAsync();Assert.False(model.IsError,model.Message);Assert.Contains("واردشده: 2",model.ImportReport);Assert.False(model.CanImport);Assert.Equal(2,model.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Contains("اقلام",model.DataMode);Assert.Empty(model.SourcePath);
        var reopened=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Store);await reopened.InitializeAsync();Assert.Equal(2,reopened.Rows.Cast<HistoricalSummaryRow>().Count());reopened.Status="باطل شده";Assert.Contains("0 ریال",reopened.FilteredTotals);Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    });
}
