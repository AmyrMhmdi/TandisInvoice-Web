using System.IO;
using System.Text.Json;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

public sealed class LegacyHistoryImportTests
{
    private static SqliteConnectionFactory Factory(TestDatabase db)=>new(db.Paths);
    private static SqliteLegacyHistoryImportStore Store(TestDatabase db)=>new(Factory(db));
    private static InvoiceDocument Issue(TestDatabase db,string number="4001")
    {
        var settings=db.Store.GetCompanySettings();
        if(settings.NextInvoiceNumber is null){settings.CompanyName="Synthetic company";settings.NextInvoiceNumber=long.Parse(number,System.Globalization.CultureInfo.InvariantCulture);db.Store.SaveCompanySettings(settings);}
        var customer=db.Store.SaveCustomer(new() {Name="Synthetic buyer"});
        var product=db.Store.SaveProduct(new() {Name="Synthetic item",Unit="عدد",DefaultUnitPriceMinor=1000});
        var store=new SqliteInvoiceStore(Factory(db));var issued=store.Issue(new() {Customer=CustomerSnapshot.From(customer),ProposedInvoiceNumber=long.Parse(number,System.Globalization.CultureInfo.InvariantCulture),TaxBasisPoints=1000,
            Items=[new() {ProductId=product.Id,ProductName=product.Name,ProductCode=product.ProductCode,Unit="عدد",QuantityMicros=1000000,UnitPriceRials=1000}]},number);
        return store.Get(issued.Id);
    }
    [Fact]
    public void AtomicHistoryPersistsOfflineAlongsideExistingAndFutureApplicationInvoices()
    {
        using var db=new TestDatabase();using var source=new DetailFixture();var original=Issue(db);var originalJson=JsonSerializer.Serialize(original);
        var next=db.Scalar("SELECT NextInvoiceNumber FROM CompanySettings");var sourceHash=ExcelPilotFixture.Hash(source.PathName);
        var store=Store(db);Assert.True(store.CanImport);Assert.False(new SqliteHistoricalSummaryStore(Factory(db)).CanImport);
        var result=store.Import(store.Prepare(source.PathName));Assert.Equal(2,result.Imported);Assert.Equal(0,result.Errors);Assert.Equal(next,db.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal(originalJson,JsonSerializer.Serialize(new SqliteInvoiceStore(Factory(db)).Get(original.Id)));
        var rows=new SqliteInvoiceSummaryReader(new(db.Paths)).List().Rows;Assert.Equal(3,rows.Count);Assert.Equal(3,rows.Select(r=>r.Number).Distinct().Count());
        var historical=rows.Single(r=>r.Number==3001);Assert.True(historical.HasStoredDetails);Assert.False(rows.Single(r=>r.Number==3002).HasStoredDetails);
        var offline=source.PathName+".offline";File.Move(source.PathName,offline);
        try
        {
            var detail=new SqliteHistoricalDetailStore(new(db.Paths)).Get(historical)!;Assert.Equal("0000012345",detail.Snapshot.Cells["J9"]);Assert.Equal("1.25",Assert.Single(detail.Snapshot.Items).Cells["F"]);
            Assert.Equal(3,new SqliteInvoiceSummaryReader(new(db.Paths)).List().Rows.Count);
        }
        finally {File.Move(offline,source.PathName);}
        var future=Issue(db,"4002");var reloaded=new SqliteInvoiceSummaryReader(new(db.Paths)).List();Assert.Equal(4,reloaded.Rows.Count);Assert.Single(reloaded.Rows,r=>r.ApplicationInvoiceId==future.Id);
        Assert.Equal(sourceHash,ExcelPilotFixture.Hash(source.PathName));
    }
    [Fact]
    public void ExactAndRenamedCopiesSkipAndAnotherWorkbookAddsOnlyNewGlobalNumbers()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();using var extra=new SummaryFixture();var store=Store(db);
        Assert.Equal(2,store.Import(store.Prepare(source.PathName)).Imported);
        Assert.Equal(2,Store(db).Import(Store(db).Prepare(source.PathName)).Skipped);
        var copy=Path.Combine(source.Root,"renamed.xlsx");File.Copy(source.PathName,copy);Assert.Equal(2,store.Import(store.Prepare(copy)).Skipped);
        extra.Edit(d=>Value(d,"C3","3003"));var result=store.Import(store.Prepare(extra.PathName));Assert.Equal(1,result.Imported);Assert.Equal(1,result.Skipped);Assert.Equal(0,result.Conflicts);
        Assert.Equal(3,new SqliteInvoiceSummaryReader(Factory(db)).List().Rows.Count);
    }
    [Fact]
    public void IdenticalDetailSnapshotsSkipEvenWhenWorkbookPathChanges()
    {
        using var db=new TestDatabase();using var source=new DetailFixture();var store=Store(db);Assert.Equal(2,store.Import(store.Prepare(source.PathName)).Imported);
        var copy=Path.Combine(source.Source.Root,"copy.xlsx");File.Copy(source.PathName,copy);var result=store.Import(store.Prepare(copy));Assert.Equal(2,result.Skipped);Assert.Equal(0,result.Conflicts);
        Assert.Equal(1L,db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    [Fact]
    public void ChangedRecordConflictPreventsAllNewRowsAndPreservesStoredHistory()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();using var other=new SummaryFixture();var store=Store(db);Assert.Equal(2,store.Import(store.Prepare(source.PathName)).Imported);
        var before=JsonSerializer.Serialize(new SqliteInvoiceSummaryReader(Factory(db)).List());
        other.Edit(d=>{Value(d,"D2","Different buyer");Value(d,"C3","3003");});var result=store.Import(store.Prepare(other.PathName));
        Assert.Equal(1,result.Conflicts);Assert.Equal(0,result.Imported);Assert.Equal(before,JsonSerializer.Serialize(new SqliteInvoiceSummaryReader(Factory(db)).List()));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ApplicationNumberConflictsProtectIssuedAndCancelledInvoices(bool cancel)
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();var original=Issue(db,"3001");
        if(cancel)original=new SqliteInvoiceStore(Factory(db)).Cancel(original.Id,original.Revision,"Synthetic cancellation");
        var before=JsonSerializer.Serialize(original);var store=Store(db);var result=store.Import(store.Prepare(source.PathName));Assert.Equal(1,result.Conflicts);Assert.Equal(0,result.Imported);
        Assert.Equal(before,JsonSerializer.Serialize(new SqliteInvoiceStore(Factory(db)).Get(original.Id)));Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Theory]
    [InlineData("Schema")][InlineData("Batch")][InlineData("Summary")][InlineData("Detail")][InlineData("BeforeCommit")]
    public void FailureRollsBackOptionalSchemasSummaryAndDetailsTogether(string point)
    {
        using var db=new TestDatabase();using var source=new DetailFixture();var store=Store(db);var plan=store.Prepare(source.PathName);
        store.Checkpoint=p=>{if(p==point)throw new IOException("Injected interruption");};var result=store.Import(plan);Assert.Equal(1,result.Errors);Assert.Equal(0,result.Imported);
        Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));Assert.False(HistoricalDetailDemo.HasSchema(Factory(db)));
        store.Checkpoint=null;Assert.Equal(2,store.Import(plan).Imported);Assert.Equal(2,store.Import(plan).Skipped);
    }
    [Fact]
    public void InvalidDetailsChangedSourceAndStandaloneFilesNeverWrite()
    {
        using var db=new TestDatabase();using var detail=new DetailFixture();using var summary=new SummaryFixture();var store=Store(db);
        var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);detail.Edit(d=>Value(d,"M16",999));Assert.Throws<DataValidationException>(()=>store.Prepare(detail.PathName));
        var plan=store.Prepare(summary.PathName);summary.Edit(d=>Value(d,"G2","Changed after approval"));Assert.Equal(1,store.Import(plan).Errors);
        summary.Edit(d=>d.Descendants(S+"sheet").Single().SetAttributeValue("name","3001"),"xl/workbook.xml");Assert.Throws<DataValidationException>(()=>store.Prepare(summary.PathName));
        Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void SummaryValidationReportsExactPreviewErrorsAndNeverWrites()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();
        source.Edit(d=>Value(d,"K2","999"));
        var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);var sourceHash=ExcelPilotFixture.Hash(source.PathName);
        var preview=new HistoricalSummaryReader().Read(source.PathName);
        Assert.Contains(preview.Issues,i=>i.IsError && i.Row==2 && i.Column=="K");
        var error=Assert.Throws<DataValidationException>(()=>Store(db).Prepare(source.PathName));
        Assert.Contains("برگهٔ «فاکتور کل»",error.Message);
        Assert.Contains("ردیف 2، ستون K",error.Message);
        Assert.Contains("مبلغ قبل از ارزش افزوده به‌علاوهٔ مالیات",error.Message);
        Assert.All(preview.Issues.Where(i=>i.IsError),i=>Assert.Contains(i.Label,error.Message));
        Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.Equal(sourceHash,ExcelPilotFixture.Hash(source.PathName));
        Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void WorkbookTotalValidationIsNotWeakenedAndReportsItsCell()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();source.Edit(d=>Value(d,"K4","9999"));
        var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        var error=Assert.Throws<DataValidationException>(()=>Store(db).Prepare(source.PathName));
        Assert.Contains("ردیف 4، ستون K",error.Message);Assert.Contains("با جمع ردیف‌ها",error.Message);
        Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void MissingTaxStatusRemainsBlockingWithSpecificRowAndColumn()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();source.Edit(d=>Value(d,"E2",""));
        var preview=new HistoricalSummaryReader().Read(source.PathName);
        Assert.Equal(2,preview.Rows.Count);Assert.Equal(1,preview.Rejected);
        var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        var error=Assert.Throws<DataValidationException>(()=>Store(db).Prepare(source.PathName));
        Assert.Contains("ردیف 2، ستون E",error.Message);Assert.Contains("وضعیت باید اعلام شده، اعلام نشده یا باطل شده باشد",error.Message);
        Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void OptionalReportedCompanyWorkbookReportsMissingStatusWithoutChangingSource()
    {
        var path=Environment.GetEnvironmentVariable("TANDIS_LEGACY_VALIDATION_FIXTURE");if(string.IsNullOrEmpty(path))return;
        using var db=new TestDatabase();using var copy=new SummaryFixture();var before=ExcelPilotFixture.Hash(path);
        File.Copy(path,copy.PathName,true);
        var preview=new HistoricalSummaryReader().Read(copy.PathName);
        Assert.Equal(50,preview.Rows.Count);Assert.Equal(1,preview.Rejected);
        var issue=Assert.Single(preview.Issues,i=>i.IsError);Assert.Equal(37,issue.Row);Assert.Equal("E",issue.Column);
        Assert.Equal(1994,preview.Rows.Single(r=>r.ExcelRow==37).Number);
        var dbHash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        var error=Assert.Throws<DataValidationException>(()=>Store(db).Prepare(copy.PathName));Assert.Contains(issue.Label,error.Message);
        Assert.Equal(dbHash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.Equal(before,ExcelPilotFixture.Hash(path));
        Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void RecoveryReviewCannotEnableNormalImport()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();using(var c=Factory(db).OpenConnection())using(var q=c.CreateCommand()){q.CommandText="UPDATE DeploymentState SET Mode='RestoreReview'";q.ExecuteNonQuery();}
        var store=Store(db);Assert.False(store.CanImport);Assert.Equal(1,store.Import(store.Prepare(source.PathName)).Errors);Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));
    }
    [Fact]
    public void DatabaseChangeDuringBackupAbortsInsteadOfUsingStaleRecoveryPoint()
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();var store=Store(db);
        store.Checkpoint=p=>{if(p!="Backup")return;using var c=Factory(db).OpenConnection();using var q=c.CreateCommand();q.CommandText="UPDATE CompanySettings SET CompanyName='Concurrent edit'";q.ExecuteNonQuery();};
        Assert.Equal(1,store.Import(store.Prepare(source.PathName)).Errors);Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));Assert.Equal("Concurrent edit",db.Store.GetCompanySettings().CompanyName);
    }
    [Fact]
    public void ImportedSnapshotsSurviveVerifiedBackupAndIsolatedReadOnlyRestore()
    {
        using var db=new TestDatabase();using var source=new DetailFixture();var store=Store(db);Assert.Equal(2,store.Import(store.Prepare(source.PathName)).Imported);
        var backups=new BackupRecoveryService(Factory(db));var saved=backups.CreatePreservingExisting();backups.Verify(saved.Directory);
        var restored=backups.RestoreIsolated(saved.Directory);var factory=new SqliteConnectionFactory(RestoreReview.OpenPaths(restored.RootDirectory));
        var rows=new SqliteInvoiceSummaryReader(factory).List().Rows;Assert.Equal(2,rows.Count);Assert.NotNull(new SqliteHistoricalDetailStore(factory).Get(rows.Single(r=>r.Number==3001)));
        Assert.False(new SqliteLegacyHistoryImportStore(factory).CanImport);
        using var connection=factory.OpenConnection();using var query=connection.CreateCommand();query.CommandText="PRAGMA integrity_check";Assert.Equal("ok",query.ExecuteScalar());
    }
    [Fact]
    public void ExplicitUiActionPersistsWhilePreviewStaysReadOnlyAndDuplicateClicksAreIgnored()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();using var source=new DetailFixture();var existing=Issue(db);var factory=Factory(db);var confirmations=0;
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(factory),details:new HistoricalInvoiceDetailReader(),detailImports:new SqliteHistoricalDetailStore(factory),
            legacyImports:Store(db),confirmLegacy:_=>{confirmations++;return true;});
        var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);await model.OpenAsync(source.PathName);Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(factory));
        var first=model.ImportLegacyAsync(source.PathName);await model.ImportLegacyAsync(source.PathName);await first;
        Assert.False(model.IsError,model.Message);Assert.Equal(1,confirmations);Assert.Equal(3,model.Rows.Cast<HistoricalSummaryRow>().Count());Assert.Equal("",model.SourcePath);
        Assert.Empty(model.ReadinessIssues);Assert.Equal("",model.ReadinessReport);
        var history=model.Rows.Cast<HistoricalSummaryRow>().Single(r=>r.Number==3001);await model.LoadStoredDetailAsync(history);Assert.NotNull(model.DetailFor(history));
        var reopened=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(new(db.Paths)));await reopened.InitializeAsync();Assert.Equal(3,reopened.Rows.Cast<HistoricalSummaryRow>().Count());
        var after=ExcelPilotFixture.Hash(db.Paths.DatabasePath);await model.OpenAsync(source.PathName);Assert.Equal(after,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.Equal(2,model.Rows.Cast<HistoricalSummaryRow>().Count());
        await model.LoadStoredAsync();Assert.Single(model.Rows.Cast<HistoricalSummaryRow>(),r=>r.ApplicationInvoiceId==existing.Id);
    });
    [Fact]
    public void CancelledConfirmationKeepsPreviewAndDatabaseUnchanged()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();using var source=new SummaryFixture();var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(Factory(db)),legacyImports:Store(db),confirmLegacy:_=>false);
        await model.OpenAsync(source.PathName);var preview=model.Preview;var hash=ExcelPilotFixture.Hash(db.Paths.DatabasePath);
        await model.ImportLegacyAsync(source.PathName);Assert.Same(preview,model.Preview);Assert.Equal(hash,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(Factory(db)));Assert.False(model.IsBusy);
    });
    [Fact]
    public void UnavailableDatabaseDisablesImportEligibilityWithoutThrowingOrCreatingData()
    {
        var paths=new ApplicationPaths(Path.Combine(Path.GetTempPath(),"TandisInvoice-Missing-"+Guid.NewGuid().ToString("N")));var factory=new SqliteConnectionFactory(paths);
        Assert.False(new SqliteHistoricalSummaryStore(factory).CanImport);Assert.False(new SqliteLegacyHistoryImportStore(factory).CanImport);Assert.False(Directory.Exists(paths.RootDirectory));
    }
}
