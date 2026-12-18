using System.Text.Json;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class BusinessWorkflowTests
{
    private static SqliteBusinessWorkflowStore Enable(RevisionFixture f) {BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);return new(f.Factory,f.Files);}
    private static HistoricalSummaryRow Row(RevisionFixture f,long id)=>new SqliteInvoiceSummaryReader(f.Factory).List().Rows.Single(r=>r.ApplicationInvoiceId==id);
    private static CompanyBankAccount Bank(string name,bool primary=false)=>new() {BankName=name,IBAN="IR"+new string('0',24),CardNumber=new string('1',16),Information="متن مستقل حساب "+name,IsDefault=primary};
    [Theory]
    [InlineData("Legal","۰۰۱۲۳۴۵۶۷۸۹","00123456789")][InlineData("Natural","۰۰۱۲۳۴۵۶۷۸","0012345678")][InlineData("Natural","","")]
    public void BuyerIdentifiersUseTypeLengthAndNormalizePersianDigits(string kind,string text,string expected)=>Assert.Equal(expected,MasterDataValidation.Normalize(new Customer {Name="نمونه",PersonType=kind,NationalIdentifier=text}).NationalIdentifier);
    [Theory]
    [InlineData("Legal","1234567890")][InlineData("Natural","12345678901")][InlineData("Legal","abcdef12345")]
    public void IncorrectBuyerIdentifierLengthsAndCharactersAreRejected(string kind,string text)=>Assert.Throws<DataValidationException>(()=>MasterDataValidation.Normalize(new Customer {Name="نمونه",PersonType=kind,NationalIdentifier=text}));
    [Fact]
    public void MigrationPreservesExistingRecordsAndIsIdempotentWithVerifiedBackup()
    {
        using var f=new RevisionFixture();var before=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));var masters=new SqliteMasterDataStore(f.Factory);var customers=JsonSerializer.Serialize(masters.SearchCustomers());var products=JsonSerializer.Serialize(masters.SearchProducts());var company=masters.GetCompanySettings();masters.SaveCompanySettings(company with {BankName="حساب قدیمی",BankInformation="متن قدیمی",IBAN="IR"+new string('0',24)});
        var backup=BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);f.Backups.Verify(backup);var store=new SqliteBusinessWorkflowStore(f.Factory,f.Files);Assert.True(store.Available);var bank=Assert.Single(store.BankAccounts());Assert.True(bank.IsDefault);Assert.Equal("متن قدیمی",bank.Information);Assert.Equal(before,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));Assert.Equal(customers,JsonSerializer.Serialize(masters.SearchCustomers()));Assert.Equal(products,JsonSerializer.Serialize(masters.SearchProducts()));Assert.Equal(101L,(long)f.Sql("SELECT NextInvoiceNumber FROM CompanySettings")!);
        Assert.Equal("Already enabled",BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files));Assert.Single(store.BankAccounts());Assert.Equal(7L,(long)f.Sql("PRAGMA user_version")!);
    }
    [Fact]
    public void MigrationFailureRollsBackAllDdlAndKeepsExistingInvoices()
    {
        using var f=new RevisionFixture();f.Sql("CREATE TRIGGER FailWorkflow BEFORE INSERT ON AuditLogs WHEN NEW.Action='WorkflowExtensionEnabled' BEGIN SELECT RAISE(ABORT,'fail'); END");var before=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));Assert.Throws<SqliteException>(()=>Enable(f));Assert.Equal(0L,(long)f.Sql("SELECT count(*) FROM sqlite_master WHERE name='BusinessWorkflowSchema'")!);Assert.Equal(0L,(long)f.Sql("SELECT count(*) FROM pragma_table_info('Invoices') WHERE name='BankAccountId'")!);Assert.Equal(before,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
    }
    [Fact]
    public void SelectedBankPersistsWithDraftAndSnapshotsOnlyChosenAccountAtIssuance()
    {
        using var f=new RevisionFixture();var store=Enable(f);var first=store.SaveBankAccount(Bank("اول"));var second=store.SaveBankAccount(Bank("دوم",true));Assert.True(first.IsDefault);Assert.Single(store.BankAccounts(),a=>a.IsDefault);
        var draft=f.Invoices.SaveDraft(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,BankAccountId=first.Id,Notes="یادداشت جدا"});Assert.Equal(first.Id,f.Invoices.Get(draft.Id).BankAccountId);
        var issued=f.Invoices.Issue(f.Invoices.Get(draft.Id),"101");var snapshot=JsonSerializer.Deserialize<CompanySettings>(issued.CompanySnapshotJson)!;Assert.Equal(first.BankName,snapshot.BankName);Assert.Equal(first.Information,snapshot.BankInformation);Assert.Equal("یادداشت جدا",issued.Notes);Assert.Equal("اعلام نشده",Row(f,issued.Id).Status);
        var current=store.BankAccounts().Single(a=>a.Id==first.Id);store.SaveBankAccount(current with {BankName="ویرایش بعدی",Information="اطلاعات بعدی"});Assert.Equal(issued.CompanySnapshotJson,f.Invoices.Get(issued.Id).CompanySnapshotJson);Assert.Throws<SqliteException>(()=>f.Sql($"UPDATE Invoices SET BankAccountId={second.Id} WHERE Id={issued.Id}"));
        var next=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,BankAccountId=null},"102");Assert.Equal(second.Id,next.BankAccountId);Assert.Equal(second.BankName,JsonSerializer.Deserialize<CompanySettings>(next.CompanySnapshotJson)!.BankName);
    }
    [Fact]
    public void InvalidBankOrAuditFailureCannotIssueOrConsumeNumbers()
    {
        using var f=new RevisionFixture();Enable(f);var draft=f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,BankAccountId=999};Assert.Throws<DataValidationException>(()=>f.Invoices.Issue(draft,"101"));Assert.Equal(101L,(long)f.Sql("SELECT NextInvoiceNumber FROM CompanySettings")!);Assert.Single(f.Invoices.List());
        f.Sql("CREATE TRIGGER FailIssue BEFORE INSERT ON InvoiceReportingStates BEGIN SELECT RAISE(ABORT,'fail'); END");Assert.Throws<SqliteException>(()=>f.Invoices.Issue(draft with {BankAccountId=null},"101"));Assert.Single(f.Invoices.List());Assert.Equal(101L,(long)f.Sql("SELECT NextInvoiceNumber FROM CompanySettings")!);
    }
    [Fact]
    public void TaxStatusAndReportedHistoryPersistIndependentlyOfCorrections()
    {
        using var f=new RevisionFixture();var store=Enable(f);var row=Row(f,f.Original.Id);Assert.Equal("اعلام نشده",row.Status);store.SetTaxStatus(row,"اعلام شده",row.Status,true);Assert.Equal("اعلام شده",Row(f,row.ApplicationInvoiceId!.Value).TaxStatusDisplay);Assert.True(f.Corrections.Access(f.Original.Id).Allowed);
        Assert.Throws<DataValidationException>(()=>store.SetTaxStatus(row,"اعلام نشده","اعلام نشده",true));var fresh=Row(f,f.Original.Id);store.SetTaxStatus(fresh,"اعلام نشده",fresh.Status,true);Assert.Equal("اعلام نشده",Row(f,f.Original.Id).Status);Assert.True(f.Corrections.Access(f.Original.Id).Allowed);Assert.Equal(2L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='TaxReportingStatusChanged'")!);
        f.Invoices.Cancel(f.Original.Id,f.Original.Revision,"ابطال");var cancelled=Row(f,f.Original.Id);Assert.Equal("باطل شده",cancelled.TaxStatusDisplay);Assert.Equal(0m,new SqliteInvoiceSummaryReader(f.Factory).List().ValidTotal);Assert.Throws<DataValidationException>(()=>store.SetTaxStatus(cancelled,"اعلام شده",cancelled.Status,true));Assert.Equal("اعلام نشده",cancelled.Status);
    }
    [Theory]
    [InlineData("باطل شده",true)][InlineData("اعلام شده",false)][InlineData("other",true)]
    public void InvalidOrUnconfirmedTaxTransitionsAreRejected(string target,bool confirm)
    {
        using var f=new RevisionFixture();var store=Enable(f);var hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>store.SetTaxStatus(Row(f,f.Original.Id),target,"اعلام نشده",confirm));Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    }
    [Fact]
    public void NewUnreportedInvoicesRemainEligibleAndTaxAuditRollbackIsAtomic()
    {
        using var f=new RevisionFixture();var store=Enable(f);var issued=f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null},"101");Assert.True(f.Corrections.Access(issued.Id).Allowed);
        f.Sql("CREATE TRIGGER FailTax BEFORE INSERT ON AuditLogs WHEN NEW.Action='TaxReportingStatusChanged' BEGIN SELECT RAISE(ABORT,'fail'); END");Assert.Throws<SqliteException>(()=>store.SetTaxStatus(Row(f,issued.Id),"اعلام شده","اعلام نشده",true));Assert.Equal("اعلام نشده",Row(f,issued.Id).Status);Assert.True(f.Corrections.Access(issued.Id).Allowed);
    }
    [Fact]
    public void BackupRestoreRetainsAccountsSelectionsAndTaxStatusReadOnly()
    {
        using var f=new RevisionFixture();var store=Enable(f);store.SaveBankAccount(Bank("حساب"));store.SetTaxStatus(Row(f,f.Original.Id),"اعلام شده","اعلام نشده",true);var backup=f.Backups.Create();var restored=f.Backups.RestoreIsolated(backup.Directory);var paths=TandisInvoice.Infrastructure.Backup.RestoreReview.OpenPaths(restored.RootDirectory);var recovered=new SqliteBusinessWorkflowStore(new(paths),f.Files);Assert.False(recovered.Available);Assert.Single(recovered.BankAccounts());Assert.Equal("اعلام شده",new SqliteInvoiceSummaryReader(new(paths)).List().Rows.Single().Status);Assert.Throws<DataValidationException>(()=>recovered.SaveBankAccount(Bank("غیرمجاز")));
    }
    [Fact]
    public void DateYearQuarterNotesAndBankSelectionRemainIndependentOnSave()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var workflow=Enable(f);var bank=workflow.SaveBankAccount(Bank("حساب"));var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,workflow:workflow);await vm.InitializeAsync();vm.SelectedCustomer=vm.Customers[0];vm.DateText="۱۴۰۵/۰۴/۰۱";Assert.Contains("دوم",vm.PeriodLabel);vm.Description="شرح";vm.Notes="یادداشت دستی";vm.SelectedBankAccountId=bank.Id;await vm.SaveDraftAsync();Assert.False(vm.IsError,vm.Message);var draft=f.Invoices.Get(vm.InvoiceId);Assert.Equal(bank.Id,draft.BankAccountId);Assert.Equal("شرح",draft.Description);Assert.Equal("یادداشت دستی",draft.Notes);Assert.Equal(1405L,(long)f.Sql($"SELECT ReportingYear FROM Invoices WHERE Id={draft.Id}")!);Assert.Equal(2L,(long)f.Sql($"SELECT ReportingPeriod FROM Invoices WHERE Id={draft.Id}")!);
        vm.DateText="1405/10/01";Assert.Contains("چهارم",vm.PeriodLabel);await vm.SaveDraftAsync();Assert.Equal(4L,(long)f.Sql($"SELECT ReportingPeriod FROM Invoices WHERE Id={draft.Id}")!);
    });
    [Fact]
    public void BuyerUiHidesEconomicAndActivityFieldsButRetainsLegacyValues()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var masters=new SqliteMasterDataStore(f.Factory);var old=masters.SearchCustomers()[0];masters.SaveCustomer(old with {IsActive=false,EconomicNumber="00123"});var vm=new CustomersViewModel(masters);await vm.InitializeAsync();vm.EditCommand.Execute(null);var view=new CustomersEditorView(vm);Assert.Null(view.FindName("EconomicNumberInput"));vm.Editor.Name="نام جدید";await vm.SaveAsync();var saved=masters.SearchCustomers()[0];Assert.False(saved.IsActive);Assert.Equal("00123",saved.EconomicNumber);Assert.DoesNotContain(InvoiceDetailPresentation.FromDocument(f.Original with {Customer=CustomerSnapshot.From(saved)}).BuyerFields,p=>p.Label.Contains("اقتصادی"));
    });
    [Fact]
    public void HistoricalManualStatusPreservesRawImportIdentityReimportAndTotals()
    {
        using var f=new ImportFixture();Assert.Equal(2,f.Store.Import(f.Store.Prepare(f.Source.PathName)).Imported);var original=f.Store.List();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);var reader=new SqliteInvoiceSummaryReader(f.Factory);var row=reader.List().Rows.Single(r=>!r.Cancelled);var cells=row.Cells.ToArray();workflow.SetTaxStatus(row,"اعلام شده",row.Status,true);var after=reader.List();Assert.Equal("اعلام شده",after.Rows.Single(r=>!r.Cancelled).TaxStatusDisplay);Assert.Equal(cells,after.Rows.Single(r=>!r.Cancelled).Cells);Assert.Equal(original.ValidTotal,after.ValidTotal);Assert.Equal(2,f.Store.Import(f.Store.Prepare(f.Source.PathName)).Skipped);Assert.Equal("اعلام شده",reader.List().Rows.Single(r=>!r.Cancelled).Status);
        var cancelled=after.Rows.Single(r=>r.Cancelled);Assert.Throws<DataValidationException>(()=>workflow.SetTaxStatus(cancelled,"اعلام نشده",cancelled.Status,true));Assert.Equal(original.Rows.Single(r=>r.Cancelled).Cells,cancelled.Cells);
    }
    [Fact]
    public void BankValidationStaleEditsAndDefaultChangeRollbackAreSafe()
    {
        using var f=new RevisionFixture();var workflow=Enable(f);var first=workflow.SaveBankAccount(Bank("اول"));Assert.Throws<DataValidationException>(()=>workflow.SaveBankAccount(Bank("نامعتبر") with {IBAN="IR123"}));var second=workflow.SaveBankAccount(Bank("دوم"));workflow.SaveBankAccount(first with {BankName="نام جدید"});Assert.Throws<DataValidationException>(()=>workflow.SaveBankAccount(first));
        f.Sql("CREATE TRIGGER FailBank BEFORE INSERT ON AuditLogs WHEN NEW.Action='BankAccountSaved' BEGIN SELECT RAISE(ABORT,'fail'); END");Assert.Throws<SqliteException>(()=>workflow.SaveBankAccount(second with {IsDefault=true}));Assert.Equal(first.Id,workflow.BankAccounts().Single(a=>a.IsDefault).Id);
    }
    [Fact]
    public void NormalDatabasesAndFilePreviewsCannotActivateOrChangeWorkflow()
    {
        using var f=new TestDatabase();var files=new TandisInvoice.Infrastructure.Excel.ExcelPilotFiles(System.IO.Path.GetTempPath());var factory=new SqliteConnectionFactory(f.Paths);var hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.Throws<DataValidationException>(()=>BusinessWorkflowMigration.ApplyExistingTest(factory,files));Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
        using var test=new RevisionFixture();var workflow=Enable(test);var row=Row(test,test.Original.Id);var preview=new HistoricalSummaryRow {ExcelRow=2,Cells=row.Cells,Number=row.Number};Assert.Throws<DataValidationException>(()=>workflow.SetTaxStatus(preview,"اعلام شده","اعلام نشده",true));
        var missing=new ApplicationPaths(System.IO.Path.Combine(test.Root,"TestOutput","Missing"));System.IO.Directory.CreateDirectory(missing.DataDirectory);Assert.Throws<DataValidationException>(()=>BusinessWorkflowMigration.ApplyExistingTest(new(missing),test.Files));Assert.False(System.IO.File.Exists(missing.DatabasePath));
    }
    [Fact]
    public void SettingsAccountSaveIsIndependentAndDoesNotDiscardUnsavedBankFields()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var workflow=Enable(f);var vm=new SettingsViewModel(new SqliteMasterDataStore(f.Factory),workflow:workflow);var view=new SettingsView(vm);await vm.InitializeAsync();Assert.True(vm.HasBankAccountsFeature);Assert.Null(view.FindName("AccountCardInput"));var dialog=new TandisInvoice.App.Dialogs.BankAccountDialog(vm);Assert.Equal(System.Windows.Visibility.Visible,((System.Windows.FrameworkElement)dialog.FindName("AccountCardInput")).Visibility);vm.BankEditor.BankName="حساب دستی";vm.BankEditor.IBAN="IR"+new string('1',24);vm.BankEditor.CardNumber=new string('2',16);await vm.SaveAsync();Assert.True(vm.IsError);Assert.Empty(workflow.BankAccounts());await vm.SaveBankAsync();Assert.False(vm.IsError,vm.Message);Assert.Single(workflow.BankAccounts());Assert.True(vm.BankEditor.IsDefault);Assert.False(vm.HasUnsavedChanges);
    });
    [Fact]
    public void SnapshotBuyerValidationKeepsLegacyEconomicDataAndUsesPersianLabels()
    {
        var source=new CustomerSnapshot {PersonType="Natural",NationalIdentifier="12345678901",EconomicNumber="00123"};CustomerSnapshot? result=null;var vm=new CustomerSnapshotEditorViewModel(source,value=>result=value);Assert.Contains("کد ملی",vm.IdentifierLabel);vm.SaveCommand.Execute(null);Assert.False(vm.Accepted);Assert.Null(result);Assert.Contains("۱۰",vm.Error);vm.Customer.NationalIdentifier="۱۲۳۴۵۶۷۸۹۰";vm.SaveCommand.Execute(null);Assert.True(vm.Accepted);Assert.Equal("1234567890",result!.NationalIdentifier);Assert.Equal("00123",result.EconomicNumber);Assert.Equal("12345678901",source.NationalIdentifier);
    }
    [Fact]
    public void ManualTaxUiKeepsFiltersSortingAndChecksCurrentCancellation()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var workflow=Enable(f);var vm=new HistoricalSummaryViewModel(new TandisInvoice.Infrastructure.Excel.HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(f.Factory),workflow:workflow,confirmTax:_=>true);await vm.InitializeAsync();vm.Status="اعلام نشده";vm.Rows.SortDescriptions.Add(new("Number",System.ComponentModel.ListSortDirection.Descending));var row=Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());await vm.ChangeTaxStatusAsync(row,"اعلام شده");Assert.False(vm.IsError,vm.Message);Assert.Equal("اعلام نشده",vm.Status);Assert.Empty(vm.Rows.Cast<HistoricalSummaryRow>());Assert.Single(vm.Rows.SortDescriptions);vm.Status="همه";var current=Assert.Single(vm.Rows.Cast<HistoricalSummaryRow>());f.Invoices.Cancel(f.Original.Id,f.Original.Revision,"ابطال هم‌زمان");await vm.ChangeTaxStatusAsync(current,"اعلام نشده");Assert.True(vm.IsError);Assert.Equal("باطل شده",Row(f,f.Original.Id).TaxStatusDisplay);
    });
    [Fact]
    public void MigrationBackupDoesNotPruneOlderVerifiedBackups()
    {
        using var f=new RevisionFixture();f.Backups.SaveOptions(new(System.IO.Path.Combine(f.Root,"Backups"),2));var first=f.Backups.Create();var second=f.Backups.Create();var migration=BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);f.Backups.Verify(first.Directory);f.Backups.Verify(second.Directory);f.Backups.Verify(migration);Assert.Equal(3,System.IO.Directory.GetDirectories(System.IO.Path.Combine(f.Root,"Backups"),"TandisBackup-*").Length);
    }
}
