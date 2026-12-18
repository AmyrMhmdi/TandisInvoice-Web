using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class NormalInvoiceCorrectionTests
{
    private sealed class Fixture : IDisposable
    {
        internal TestDatabase Db { get; } = new();
        internal SqliteConnectionFactory Factory => new(Db.Paths);
        internal SqliteInvoiceStore Invoices => new(Factory);
        internal BackupRecoveryService Backups => new(Factory);
        internal SqliteInvoiceCorrectionStore Corrections => new(Factory);
        internal InvoiceDocument Original { get; }
        internal Fixture(string state = "NotReported")
        {
            Db.Scalar("UPDATE DeploymentState SET Mode='Active'");
            Db.Store.SaveCompanySettings(new() { CompanyName = "Seller", NextInvoiceNumber = 2129, DefaultTaxBasisPoints = 1000,
                BankName = "Snapshot bank", IBAN = "IR" + new string('1',24), CardNumber = new string('2',16) });
            var buyer = Db.Store.SaveCustomer(new() { Name = "Buyer" });
            var product = Db.Store.SaveProduct(new() { Name = "Concrete", Unit = "عدد", DefaultUnitPriceMinor = 1001 });
            Original = Invoices.Get(Invoices.Issue(new() { Date = new(2026,10,16), Customer = CustomerSnapshot.From(buyer), TaxBasisPoints = 1000,
                Items = [new() { ProductId = product.Id, ProductName = product.Name, Unit = product.Unit, UnitPriceRials = 1001 }] }, "2129").Id);
            if(state != "Unknown") Db.Scalar($"INSERT INTO InvoiceTaxReview VALUES({Original.Id},'{state}','Isolated fixture evidence')");
        }
        internal InvoiceDocument Change() => Original with { Notes = "Corrected", Items = [Original.Items[0] with { UnitPriceRials = 2001, QuantityMicros = 1_500_000, DiscountRials = 2, StoredAmounts = null }] };
        public void Dispose() => Db.Dispose();
    }

    [Fact]
    public void ActiveLocalInvoiceCorrectsWithoutTestMarkerAndPreservesNumberBankAndHistory()
    {
        using var f = new Fixture(); Assert.True(f.Corrections.Access(f.Original.Id).Allowed);
        var before = JsonSerializer.Serialize(f.Original); var count = f.Db.Scalar("SELECT count(*) FROM Invoices");
        var changed = f.Corrections.Correct(f.Change() with { Date = new(2026,11,16), SaleType = SaleType.Credit,
            ContractNumber = "C-1", Description = "Corrected details" }, "Correcting order", true);
        Assert.Equal(f.Original.Id, changed.Id); Assert.Equal(f.Original.InvoiceNumber, changed.InvoiceNumber);
        Assert.Equal(f.Original.CompanySnapshotJson, changed.CompanySnapshotJson); Assert.Equal(f.Original.BankAccountId, changed.BankAccountId);
        Assert.Equal(2130L, f.Db.Store.GetCompanySettings().NextInvoiceNumber); Assert.Equal(count, f.Db.Scalar("SELECT count(*) FROM Invoices"));
        Assert.Equal(3300, changed.Totals.Final); Assert.Equal(new DateOnly(2026,11,16), changed.Date);
        Assert.Equal(SaleType.Credit, changed.SaleType); Assert.Equal("C-1", changed.ContractNumber); Assert.Equal("Corrected details", changed.Description);
        var history = Assert.Single(f.Corrections.History(changed.Id)); Assert.Equal(before, JsonSerializer.Serialize(history.Before));
        Assert.Equal(changed.Totals, history.After.Totals); f.Backups.Verify(history.BackupPath);
        Assert.Throws<SqliteException>(() => f.Db.Scalar("UPDATE InvoiceCorrections SET Reason='Tamper'"));
        Assert.Throws<SqliteException>(() => f.Db.Scalar("DELETE FROM InvoiceCorrections"));
        Assert.Throws<SqliteException>(() => f.Db.Scalar("UPDATE Invoices SET Notes='Tamper'"));
        Assert.Throws<DataValidationException>(() => f.Invoices.SaveDraft(changed));
        Assert.Throws<DataValidationException>(() => f.Db.Store.SaveCompanySettings(f.Db.Store.GetCompanySettings() with { NextInvoiceNumber = 2129 }));
    }

    [Theory]
    [InlineData("Cancelled")][InlineData("Draft")][InlineData("RestoreReview")][InlineData("Unconfigured")][InlineData("Imported")][InlineData("DuplicateNumber")]
    public void IneligibleInvoicesRemainByteIdentical(string kind)
    {
        using var f = new Fixture(kind is "Reported" or "Unknown" ? kind : "NotReported"); var target = f.Original;
        if(kind == "Cancelled") target = f.Invoices.Cancel(target.Id,target.Revision,"Fixture");
        if(kind == "Draft") target = f.Invoices.SaveDraft(new());
        if(kind is "RestoreReview" or "Unconfigured") f.Db.Scalar($"UPDATE DeploymentState SET Mode='{kind}'");
        if(kind == "DuplicateNumber") f.Db.Scalar("INSERT INTO Invoices(InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES('۰۰۰۲۱۲۹','Legacy duplicate','2026-10-16')");
        if(kind == "Imported")
        {
            f.Db.Scalar("""
                INSERT INTO Invoices(InvoiceNumber,CustomerNameSnapshot,InvoiceDate) VALUES('2128','Legacy','2026-10-16');
                UPDATE Invoices SET Status='Issued',IssuedAt='2026-10-16T12:00:00Z' WHERE InvoiceNumber='2128';
                INSERT INTO InvoiceTaxReview SELECT Id,'NotReported','Fixture' FROM Invoices WHERE InvoiceNumber='2128';
                """);
            target = f.Invoices.Get((long)f.Db.Scalar("SELECT Id FROM Invoices WHERE InvoiceNumber='2128'")!);
        }
        var hash = ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath); var access = f.Corrections.Access(target.Id);
        Assert.False(access.Allowed); Assert.False(string.IsNullOrWhiteSpace(access.Message));
        Assert.Throws<DataValidationException>(() => f.Corrections.Correct(target,"Blocked",true));
        Assert.Equal(hash, ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath));
    }

    [Theory]
    [InlineData("Connection")][InlineData("Completed")][InlineData("Pending")][InlineData("Failed")]
    public void LegacyExcelLinksDoNotBlockOrRewriteSyncMetadata(string kind)
    {
        using var f = new Fixture();
        var hashValue = new string('0',64);
        if(kind == "Connection") f.Db.Scalar($"INSERT INTO ExcelConnection(Id,WorkbookPath,ExpectedSha256) VALUES(1,'fixture.xlsx','{hashValue}')");
        else f.Db.Scalar($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt,BaseHash,OutputHash,TemporaryPath,BackupPath,RetiredPath) VALUES({f.Original.Id},'{kind}','fixture.xlsx','','Fixture','{hashValue}','{hashValue}','stage.xlsx','backup.xlsx','previous.xlsx')");
        var metadata=f.Db.Scalar("SELECT group_concat(InvoiceId||Status||WorkbookPath||UpdatedAt||coalesce(OutputHash,'')) FROM ExcelSyncJobs");
        var connection=f.Db.Scalar("SELECT group_concat(WorkbookPath||ExpectedSha256) FROM ExcelConnection");
        Assert.True(f.Corrections.Access(f.Original.Id).Allowed);
        var changed=f.Corrections.Correct(f.Change(),"Independent correction",true);
        Assert.Equal(f.Original.InvoiceNumber,changed.InvoiceNumber);Assert.Single(f.Corrections.History(changed.Id));
        Assert.Equal(metadata,f.Db.Scalar("SELECT group_concat(InvoiceId||Status||WorkbookPath||UpdatedAt||coalesce(OutputHash,'')) FROM ExcelSyncJobs"));
        Assert.Equal(connection,f.Db.Scalar("SELECT group_concat(WorkbookPath||ExpectedSha256) FROM ExcelConnection"));
    }

    [Theory]
    [InlineData("Reason")][InlineData("Confirm")][InlineData("Bank")][InlineData("Tax")][InlineData("Number")][InlineData("Stale")][InlineData("InvalidPrice")]
    public void InvalidOrStaleCorrectionsCannotPartiallyWrite(string kind)
    {
        using var f = new Fixture(); var proposal = f.Change();
        proposal = kind switch { "Bank" => proposal with { CompanySnapshotJson = "{}" }, "Tax" => proposal with { TaxBasisPoints = 2000 },
            "Number" => proposal with { InvoiceNumber = "9999" }, "Stale" => proposal with { Revision = proposal.Revision - 1 },
            "InvalidPrice" => proposal with { Items = [proposal.Items[0] with { UnitPriceRials = -1 }] }, _ => proposal };
        var hash = ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath);
        Assert.Throws<DataValidationException>(() => f.Corrections.Correct(proposal,kind == "Reason" ? " " : "Fixture",kind != "Confirm"));
        Assert.Equal(hash, ExcelPilotFixture.Hash(f.Db.Paths.DatabasePath)); Assert.Empty(f.Corrections.History(f.Original.Id));
    }

    [Fact]
    public void FinalEligibilityIsRecheckedAfterBackupAndRollbackPreservesCancellation()
    {
        using var f = new Fixture(); var backups = f.Backups;
        backups.Checkpoint = phase => { if(phase == "Verified") f.Invoices.Cancel(f.Original.Id,f.Original.Revision,"Concurrent cancellation"); };
        Assert.Throws<DataValidationException>(() => new SqliteInvoiceCorrectionStore(f.Factory,backups:backups).Correct(f.Change(),"Fixture",true));
        Assert.Equal(InvoiceStatus.Cancelled, f.Invoices.Get(f.Original.Id).Status); Assert.Empty(f.Corrections.History(f.Original.Id));
        Assert.Equal(2130, f.Db.Store.GetCompanySettings().NextInvoiceNumber);
    }

    [Fact]
    public void SelectedBankSnapshotRemainsExactEvenAfterTheMasterAccountChanges()
    {
        using var f = new RevisionFixture(); BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);
        var workflow = new SqliteBusinessWorkflowStore(f.Factory,f.Files);
        var bank = workflow.SaveBankAccount(new() { BankName = "Issued bank", IBAN = "IR" + new string('1',24), CardNumber = new string('2',16), IsDefault = true });
        var original = f.Invoices.Issue(f.Original with { Id = 0, Revision = 0, Status = InvoiceStatus.Draft, InvoiceNumber = null },"101");
        workflow.SaveBankAccount(bank with { CardNumber = new string('3',16) });
        var corrected = f.Corrections.Correct(original with { Notes = "Bank preserved" },"Fixture",true);
        Assert.Equal(bank.Id, corrected.BankAccountId); Assert.Equal(original.CompanySnapshotJson, corrected.CompanySnapshotJson);
        var history = f.Corrections.History(corrected.Id).Single();
        Assert.Equal(original.CompanySnapshotJson, history.Before.CompanySnapshotJson); Assert.Equal(original.CompanySnapshotJson, history.After.CompanySnapshotJson);
        Assert.Contains(new string('2',16), InvoiceDetailPresentation.FromDocument(f.Invoices.Get(corrected.Id)).BankPaymentInstruction!);
        Assert.Throws<DataValidationException>(() => f.Corrections.Correct(corrected with { BankAccountId = null },"Invalid bank change",true));
    }

    [Fact]
    public void ReportedStatusCommittedDuringBackupIsPreservedIndependently()
    {
        using var f = new RevisionFixture(); BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);
        var workflow = new SqliteBusinessWorkflowStore(f.Factory,f.Files); var backups = f.Backups;
        backups.Checkpoint = phase =>
        {
            if(phase != "Verified") return;
            var row = new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single(r => r.ApplicationInvoiceId == f.Original.Id);
            workflow.SetTaxStatus(row,"اعلام شده",row.Status,true);
        };
        var corrected=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,backups).Correct(f.Change(),"Race",true);
        Assert.Single(f.Corrections.History(f.Original.Id));Assert.Equal(f.Original.Revision+1,corrected.Revision);
        Assert.True(f.Corrections.Access(f.Original.Id).Allowed);
        Assert.Equal("اعلام شده",new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single().Status);
        Assert.Equal(1L,f.Sql("SELECT EverReported FROM InvoiceReportingStates WHERE Kind='Application'"));
    }

    [Fact]
    public void CurrentSummaryPricingDetailsAndPrintPresentationUseOnlyCurrentRevision()
    {
        using var f = new Fixture(); var first = f.Corrections.Correct(f.Change(),"First",true);
        var buyer = f.Db.Store.SaveCustomer(new() { Name = "New buyer" });
        var product = f.Db.Store.SaveProduct(new() { Name = "Temporary", Category = ProductCategories.Temporary, Unit = "عدد", DefaultUnitPriceMinor = 1 });
        var final = f.Corrections.Correct(first with { Customer = CustomerSnapshot.From(buyer), Items = [new() { ProductId = product.Id,
            ProductName = product.Name, Unit = product.Unit, UnitPriceRials = 4001 }], Notes = "Current note" },"Second",true);
        var summary = new SqliteInvoiceSummaryReader(f.Factory).List(); Assert.Single(summary.Rows); Assert.Equal(final.Totals.Final, summary.ValidTotal);
        Assert.Equal("New buyer", summary.Rows[0].Cells[3]); Assert.Empty(f.Invoices.LastSalePrices(f.Original.Customer.CustomerId!.Value));
        Assert.Equal(4001, f.Invoices.LastSalePrices(buyer.Id)[product.Id].UnitPriceRials);
        var presentation = InvoiceDetailPresentation.FromDocument(f.Invoices.Get(final.Id));
        Assert.Equal("Current note", presentation.Notes); Assert.Contains("Temporary", JsonSerializer.Serialize(presentation.Items));
        var earlierPresentation = InvoiceDetailPresentation.FromDocument(f.Original,reload:() => f.Invoices.Get(final.Id));
        var reloadedForPrint = earlierPresentation.ReloadForPrint!(); Assert.Equal(presentation.PrintVersion,reloadedForPrint.PrintVersion);
        Assert.Equal("Current note",reloadedForPrint.Notes);
        Assert.Equal(final.CompanySnapshotJson, f.Corrections.History(final.Id)[0].Before.CompanySnapshotJson);
        Assert.Equal(2, f.Corrections.History(final.Id).Count); Assert.Single(f.Invoices.List());
    }

    [Fact]
    public void ExistingVersionOneUpgradePreservesArchiveTaxRowsAndRollback()
    {
        using var f = new Fixture(); f.Corrections.Correct(f.Change(),"Preserved",true);
        var history = JsonSerializer.Serialize(f.Corrections.History(f.Original.Id)); var current = JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));
        f.Db.Scalar("DROP TABLE InvoiceRevisionSchema; CREATE TABLE InvoiceRevisionSchema(Id INTEGER PRIMARY KEY,Version INTEGER CHECK(Version=1)); INSERT INTO InvoiceRevisionSchema VALUES(1,1)");
        new DatabaseInitializer(f.Db.Paths).Initialize(); new DatabaseInitializer(f.Db.Paths).Initialize();
        Assert.Equal(2L, f.Db.Scalar("SELECT Version FROM InvoiceRevisionSchema")); Assert.Equal(history, JsonSerializer.Serialize(f.Corrections.History(f.Original.Id)));
        Assert.Equal(current, JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id))); Assert.True(f.Corrections.Access(f.Original.Id).Allowed);
        f.Db.Scalar("DROP TABLE InvoiceRevisionSchema; CREATE TABLE InvoiceRevisionSchema(Id INTEGER PRIMARY KEY,Version INTEGER CHECK(Version=1)); INSERT INTO InvoiceRevisionSchema VALUES(1,1)");
        using(var db = f.Factory.OpenConnection())
        {using var q = db.CreateCommand(); q.CommandText = "PRAGMA foreign_keys=OFF; INSERT INTO InvoiceItems(InvoiceId,LineNumber,ProductNameSnapshot,UnitSnapshot,QuantityMicros,UnitPriceMinor,SubtotalMinor,TotalMinor) VALUES(999,1,'Orphan','عدد',1000000,1,1,1)"; q.ExecuteNonQuery();}
        Assert.Throws<InvalidOperationException>(() => new DatabaseInitializer(f.Db.Paths).Initialize());
        Assert.Equal(1L, f.Db.Scalar("SELECT Version FROM InvoiceRevisionSchema")); Assert.Equal(history, JsonSerializer.Serialize(f.Corrections.History(f.Original.Id)));
    }

    [Fact]
    public void CorrectionModelKeepsManualPricesCategoriesAndRequiresReasonWithoutVisualControls() => WpfTest.Run(async () =>
    {
        using var f = new Fixture(); f.Db.Store.SaveProduct(new() { Name = "Temporary", Category = ProductCategories.Temporary, Unit = "عدد", DefaultUnitPriceMinor = 1 });
        var model = new InvoiceEditorViewModel(f.Db.Store,f.Invoices,f.Original.Id,corrections:f.Corrections,confirmCorrection:_ => true);
        await model.InitializeAsync(); Assert.True(model.CanBeginCorrection); model.BeginCorrectionCommand.Execute(null);
        Assert.True(model.CanEditMetadata); Assert.False(model.CanEditNumber); Assert.False(model.CanSaveDraft);
        var old = model.Items[0].PriceText; var edit = model.CreateItemEditor(model.Items[0]); await edit.InitializeAsync();
        Assert.Equal(ProductCategories.Concrete, edit.SelectedCategory); Assert.Equal(old, edit.Row.PriceText);
        edit.Row.PriceText = "2501"; await edit.SubmitAsync(); Assert.True(edit.Accepted,edit.Message);
        var add = model.CreateItemEditor(); await add.InitializeAsync(); add.SelectedCategory = ProductCategories.Temporary;
        add.Row.SelectedProduct = add.Products.Single(); add.Row.PriceText = "4201"; await add.SubmitAsync(); Assert.True(add.Accepted,add.Message);
        model.ContractNumber = "Updated"; model.Notes = "Updated"; await model.CommitCorrectionAsync(); Assert.True(model.IsError);
        Assert.True(model.IsCorrecting); Assert.Empty(f.Corrections.History(f.Original.Id));
        model.CorrectionReason = "Requested correction"; await model.CommitCorrectionAsync(); Assert.False(model.IsError,model.Message);
        Assert.True(model.IsReadOnly); Assert.False(model.IsCorrecting); Assert.Equal(2501, f.Invoices.Get(f.Original.Id).Items[0].UnitPriceRials);
        Assert.Equal(4201, f.Invoices.Get(f.Original.Id).Items[1].UnitPriceRials);
        Assert.Equal("Updated", f.Invoices.Get(f.Original.Id).ContractNumber);
    });
}
