using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
using System.Windows.Controls;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

internal sealed class PersistedDetailFixture : IDisposable
{
    internal ImportFixture Db {get;}=new(details:true);
    internal DetailFixture Source {get;}=new();
    internal SqliteHistoricalDetailStore Store=>new(Db.Factory,Db.Files);
    internal PersistedDetailFixture(Action<XDocument>? edit=null,bool summaries=true)
    {
        // Add the second actual invoice sheet, including its own buyer/date/totals.
        using(var zip=ZipFile.Open(Source.PathName,ZipArchiveMode.Update))
        {
            var doc=Load(zip,"xl/worksheets/detail.xml");Value(doc,"N2","3002");Value(doc,"C9","پروژهٔ خیالی");Value(doc,"N3","1403/02/01");Value(doc,"F16","2.5");
            foreach(var col in new[]{"J","L"}) {Value(doc,col+16,2000);Value(doc,col+17,2000);}
            foreach(var col in new[]{"M"}) {Value(doc,col+16,200);Value(doc,col+17,200);}
            foreach(var col in new[]{"N"}) {Value(doc,col+16,2200);Value(doc,col+17,2200);}Write(zip,"xl/worksheets/second.xml",doc);
            var wb=Load(zip,"xl/workbook.xml");wb.Root!.Element(S+"sheets")!.Add(new XElement(S+"sheet",new XAttribute("name","3002"),new XAttribute(R+"id","d2")));zip.GetEntry("xl/workbook.xml")!.Delete();Write(zip,"xl/workbook.xml",wb);
            var rels=Load(zip,"xl/_rels/workbook.xml.rels");rels.Root!.Add(new XElement(P+"Relationship",new XAttribute("Id","d2"),new XAttribute("Target","worksheets/second.xml")));zip.GetEntry("xl/_rels/workbook.xml.rels")!.Delete();Write(zip,"xl/_rels/workbook.xml.rels",rels);
        }
        if(edit is not null)Source.Edit(edit);
        if(summaries)Assert.Equal(2,Db.Store.Import(Db.Store.Prepare(Source.PathName)).Imported);
    }
    internal HistoricalDetailImportPlan Plan()=>Store.Prepare(Source.Read());
    internal HistoricalSummaryRow Row(long number=3001)=>Db.Store.List().Rows.Single(r=>r.Number==number);
    internal void Sql(string sql) {using var db=Db.Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText=sql;q.ExecuteNonQuery();}
    public void Dispose() {Source.Dispose();Db.Dispose();}
}

public sealed class HistoricalDetailPersistenceTests
{
    [Fact]
    public void PersistsLosslessSnapshotMetadataAndMissingFieldsWithoutTouchingInvoicesOrNumbers()
    {
        using var f=new PersistedDetailFixture(d=> {Value(d,"B16","");Value(d,"K16","");Value(d,"P16","");});var before=ExcelPilotFixture.Hash(f.Source.PathName);var result=f.Store.Import(f.Plan(),true);
        Assert.Equal(2,result.Imported);Assert.Equal(1,result.Incomplete);Assert.Equal(0,result.Errors);f.Db.Backups.Verify(result.BackupPath);
        var saved=f.Store.Get(f.Row())!;var d=saved.Snapshot.ToDetail();Assert.Equal("",d.Items[0].Cells["K"]);Assert.Equal("",d.Text("P16"));Assert.True(d.Incomplete);Assert.Equal("0000012345",d.Text("J9"));Assert.Equal("1.25",d.Items[0].Cells["F"]);Assert.Equal("بانک نمونه / IR000",d.Text("A20"));
        Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM Invoices"));Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM InvoiceItems"));Assert.Equal(3000,f.Db.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));Assert.Equal(7,f.Db.Scalar("PRAGMA user_version"));Assert.Equal(before,ExcelPilotFixture.Hash(f.Source.PathName));Assert.True(f.Row().HasStoredDetails);
        Assert.Equal(1100m,f.Db.Store.List().ValidTotal);Assert.True(f.Row(3002).Cancelled);
    }
    [Fact]
    public void ExplicitConfirmationIsRequiredAndCancellationMakesNoWrites()=>WpfTest.Run(async()=>
    {
        using var f=new PersistedDetailFixture();Assert.Equal(1,f.Store.Import(f.Plan()).Errors);var backups=Directory.GetDirectories(Path.Combine(f.Db.Root,"Backups")).Length;
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Db.Store,confirm:_=>false,details:new HistoricalInvoiceDetailReader(),detailImports:f.Store);await model.OpenAsync(f.Source.PathName);await model.ImportDetailsAsync();
        Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));Assert.Equal(backups,Directory.GetDirectories(Path.Combine(f.Db.Root,"Backups")).Length);
    });
    [Fact]
    public void ReimportAndIdenticalRenamedFileSkipWithoutOverwriting()
    {
        using var f=new PersistedDetailFixture();var plan=f.Plan();Assert.Equal(2,f.Store.Import(plan,true).Imported);var original=JsonSerializer.Serialize(f.Store.Get(f.Row()));Assert.Equal(2,f.Store.Import(plan,true).Skipped);
        var copy=Path.Combine(f.Source.Source.Root,"same.xlsx");File.Copy(f.Source.PathName,copy);var reader=new HistoricalInvoiceDetailReader();var result=f.Store.Import(f.Store.Prepare(reader.Read(copy,new HistoricalSummaryReader().Read(copy))),true);
        Assert.Equal(2,result.Skipped);Assert.Equal(0,result.Imported);Assert.Equal(original,JsonSerializer.Serialize(f.Store.Get(f.Row())));Assert.Equal(2,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    [Theory]
    [InlineData("C9","خریدار متفاوت")][InlineData("M16","101")][InlineData("I16","invalid")][InlineData("D5","ابهام ادغام")]
    public void MismatchInvalidAndAmbiguousDataRejectWholeSetAndPreserveReport(string cell,string value)
    {
        using var f=new PersistedDetailFixture(d=>Value(d,cell,value));var plan=f.Plan();var result=f.Store.Import(plan,true);Assert.True(result.Rejected>0);Assert.Equal(0,result.Imported);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));Assert.Contains(result.Details,t=>t.Contains(cell=="D5" ? "C5" : cell));Assert.Equal(value,plan.Preview.Sheets.Single(s=>s.Number==3001).Text(cell));
    }
    [Fact]
    public void SourceChangesAndMutatedApprovedPreviewCannotBePersisted()
    {
        using var f=new PersistedDetailFixture();var plan=f.Plan();plan.Preview.Sheets[0].Cells["C16"]="tampered";Assert.Equal(1,f.Store.Import(plan,true).Errors);
        plan=f.Plan();f.Source.Edit(d=>Value(d,"J18","changed notes"));Assert.Equal(1,f.Store.Import(plan,true).Errors);
        var result=f.Store.Import(f.Plan(),true);Assert.True(result.Conflicts>0);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    [Theory]
    [InlineData("Row")][InlineData("BeforeCommit")]
    public void InterruptedTransactionRollsBackEverySnapshotAndRetryWorks(string point)
    {
        using var f=new PersistedDetailFixture();var store=f.Store;store.Checkpoint=p=> {if(p==point)throw new IOException("interruption");};var plan=f.Plan();var failed=store.Import(plan,true);Assert.Equal(1,failed.Errors);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));f.Db.Backups.Verify(failed.BackupPath);
        Assert.Equal(2,f.Store.Import(plan,true).Imported);
    }
    [Fact]
    public void FailedBackupPreventsEveryDetailWrite()
    {
        using var f=new PersistedDetailFixture();var store=new SqliteHistoricalDetailStore(f.Db.Factory,f.Db.Files,new BrokenBackup(f.Db.Backups));Assert.Equal(1,store.Import(f.Plan(),true).Errors);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    private sealed class BrokenBackup(IBackupRecovery inner) : IBackupRecovery
    {
        public BackupOptions Options()=>inner.Options();public void SaveOptions(BackupOptions o)=>inner.SaveOptions(o);public BackupResult Create()=>inner.Create();public BackupResult Verify(string path)=>throw new DataValidationException("پشتیبان معتبر نیست");public RestoreResult RestoreIsolated(string p)=>inner.RestoreIsolated(p);public BackupResult? CreateIfDue()=>null;
    }
    [Fact]
    public void DatabaseChangeAfterBackupIsDetectedBeforeWrite()
    {
        using var f=new PersistedDetailFixture();var store=f.Store;store.Checkpoint=p=> {if(p=="Backup")f.Sql("UPDATE CompanySettings SET CompanyName='changed by another writer'");};var result=store.Import(f.Plan(),true);Assert.Equal(1,result.Errors);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    [Fact]
    public void ConflictingApplicationInvoiceBlocksAllHistoricalDetailWrites()
    {
        using var f=new PersistedDetailFixture();LegacySummaryConflict.Seed(f.Db);var result=f.Store.Import(f.Plan(),true);Assert.True(result.Conflicts>0);Assert.Equal(0,result.Imported);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
    [Fact]
    public void SummaryFromAnotherSourceNeverMatchesByNumberAlone()
    {
        using var f=new PersistedDetailFixture(summaries:false);f.Db.Store.Import(f.Db.Store.Prepare(f.Db.Source.PathName));var result=f.Store.Import(f.Plan(),true);Assert.Equal(2,result.Conflicts);Assert.Equal(0,result.Imported);
    }
    [Fact]
    public void StorageIsImmutableAndCorruptionIsReportedRatherThanReplacedFromExcel()
    {
        using var f=new PersistedDetailFixture();f.Store.Import(f.Plan(),true);Assert.Throws<SqliteException>(()=>f.Sql("UPDATE HistoricalInvoiceDetails SET SnapshotJson='{}'"));Assert.Throws<SqliteException>(()=>f.Sql("DELETE FROM HistoricalInvoiceDetails"));
        f.Sql("DROP TRIGGER HistoricalDetailsNoUpdate; UPDATE HistoricalInvoiceDetails SET PayloadSha256=printf('%064d',0)");Assert.Throws<DataValidationException>(()=>f.Store.Get(f.Row()));Assert.True(f.Store.Import(f.Plan(),true).Conflicts>0);
    }
    [Fact]
    public void OfflineRestartNavigationLoadsSQLiteDetailsAndPreservesFilters()=>WpfTest.Run(async()=>
    {
        using var f=new PersistedDetailFixture();Assert.Equal(2,f.Store.Import(f.Plan(),true).Imported);File.SetAttributes(f.Source.PathName,FileAttributes.Normal);File.WriteAllText(f.Source.PathName,"source unavailable");var window=new MainWindow(f.Db.Paths);
        try
        {
            ((ListBox)window.FindName("Navigation")).SelectedIndex=8;await window.CurrentPageLoad;var model=Assert.IsType<HistoricalSummaryViewModel>(window.ActiveEditor);model.Search="خریدار";model.OpenRecordCommand.Execute(model.Rows.Cast<HistoricalSummaryRow>().Single());await window.CurrentPageLoad;
            var presentation=Assert.IsType<InvoiceDetailPresentation>(Assert.IsType<InvoiceDetailView>(((ContentControl)window.FindName("ModuleContent")).Content).DataContext);Assert.Single(presentation.Items);Assert.Contains("SQLite",presentation.Heading);
            Assert.DoesNotContain(presentation.BuyerFields,field=>field.Label.Contains("اقتصادی",StringComparison.Ordinal));
            Assert.Contains(presentation.BuyerFields,field=>field.Label=="شناسه / کد ملی" && field.Value.Contains("تفکیک‌شده",StringComparison.Ordinal));
            Assert.Equal("0000012345",f.Store.Get(f.Row())!.Snapshot.Cells["J9"]);
            presentation.BackCommand!.Execute(null);await window.CurrentPageLoad;Assert.Same(model,window.ActiveEditor);Assert.Equal("خریدار",model.Search);
        }
        finally {window.Close();}
    });
    [Fact]
    public void BackupRestoresFullHistoricalDetailsIntoNonIssuingReview()
    {
        using var f=new PersistedDetailFixture();f.Store.Import(f.Plan(),true);var backup=f.Db.Backups.Create();var restored=f.Db.Backups.RestoreIsolated(backup.Directory);var factory=new SqliteConnectionFactory(RestoreReview.OpenPaths(restored.RootDirectory));
        var row=new SqliteHistoricalSummaryStore(factory).List().Rows.First();var store=new SqliteHistoricalDetailStore(factory);Assert.False(store.CanImport);Assert.Single(store.Get(row)!.Snapshot.Items);
    }
    [Fact]
    public void PreviousDemosAndNormalDatabasesAreNotProvisionedOrWritable()
    {
        using var db=new ImportFixture();Assert.False(new SqliteHistoricalDetailStore(db.Factory).CanImport);Assert.Throws<DataValidationException>(()=>HistoricalDetailDemo.InitializeNewDemo(db.Factory));Assert.False(HistoricalDetailDemo.HasSchema(db.Factory));
    }
    [Fact]
    public void ConfirmedUiImportReportsResultsAndPreservesVisibleSalesFilters()=>WpfTest.Run(async()=>
    {
        using var f=new PersistedDetailFixture();var asked=0;
        var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Db.Store,confirm:text=> {asked++;Assert.Contains("پشتیبان",text);return true;},details:new HistoricalInvoiceDetailReader(),detailImports:f.Store);
        await model.OpenAsync(f.Source.PathName);model.Search="خریدار";Assert.True(model.ImportDetailsCommand.CanExecute(null));await model.ImportDetailsAsync();Assert.False(model.IsError,model.Message);Assert.Equal(1,asked);Assert.Contains("واردشده: 2",model.DetailImportReport);Assert.Single(model.Rows.Cast<HistoricalSummaryRow>());Assert.Contains("1,100",model.FilteredTotals);Assert.True(model.Preview!.Rows.All(r=>r.HasStoredDetails));
        await model.LoadStoredDetailAsync(model.Rows.Cast<HistoricalSummaryRow>().Single());Assert.True(model.DetailPreview!.FromStorage);Assert.False(model.ImportDetailsCommand.CanExecute(null));
    });
    [Fact]
    public void CorruptStoredDataNeverFallsBackToUnverifiedPreview()=>WpfTest.Run(async()=>
    {
        using var f=new PersistedDetailFixture();f.Store.Import(f.Plan(),true);var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),f.Db.Store,details:new HistoricalInvoiceDetailReader(),detailImports:f.Store);await model.OpenAsync(f.Source.PathName);Assert.NotNull(model.DetailPreview);await model.LoadStoredAsync();
        f.Sql("DROP TRIGGER HistoricalDetailsNoUpdate; UPDATE HistoricalInvoiceDetails SET PayloadSha256=printf('%064d',0)");var row=model.Preview!.Rows[0];await model.LoadStoredDetailAsync(row);Assert.True(model.IsError);Assert.Null(model.DetailFor(row));Assert.Null(model.DetailPreview);
    });
    [Fact]
    public void NormalDatabaseCannotReceiveDetailTablesOrRowsEvenThroughDirectApi()
    {
        using var normal=new TestDatabase();using var source=new DetailFixture();var factory=new SqliteConnectionFactory(normal.Paths);var store=new SqliteHistoricalDetailStore(factory);var before=ExcelPilotFixture.Hash(normal.Paths.DatabasePath);
        Assert.False(store.CanImport);Assert.Equal(1,store.Import(store.Prepare(source.Read()),true).Errors);Assert.False(HistoricalDetailDemo.HasSchema(factory));Assert.Equal(before,ExcelPilotFixture.Hash(normal.Paths.DatabasePath));
    }
    [Theory]
    [InlineData("discount-formula")][InlineData("tax-rate")]
    public void UnknownFormulaResultIsNotTreatedAsAnIntentionallyMissingField(string kind)
    {
        using var f=new PersistedDetailFixture(d=>
        {
            if(kind=="tax-rate")Value(d,"P16","نامعتبر");
            else {var cell=Cell(d,"K16");cell.RemoveNodes();cell.Attribute("t")?.Remove();cell.Add(new XElement(S+"f","UNKNOWN()"));}
        });
        var result=f.Store.Import(f.Plan(),true);Assert.True(result.Rejected>0);Assert.Equal(0,result.Imported);Assert.Equal(0,f.Db.Scalar("SELECT count(*) FROM HistoricalInvoiceDetails"));
    }
}
