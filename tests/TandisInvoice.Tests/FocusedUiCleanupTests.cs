using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class FocusedUiCleanupTests
{
    [Fact]
    public void BuyerFormLimitsFollowTypeAndPreserveLegacyValues()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var vm=new CustomersViewModel(db.Store);var view=new CustomersEditorView(vm);
        await vm.InitializeAsync();vm.AddCommand.Execute(null);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var type=(ComboBox)view.FindName("PersonTypeInput");var input=Assert.IsType<DigitTextBox>(view.FindName("NationalIdentifierInput"));
        type.SelectedValue="Legal";await Dispatcher.Yield();Assert.Equal(11,input.DigitLimit);
        InputControlTests.Paste(input,"۰۰۱۲۳۴۵۶۷۸۹");Assert.Equal("00123456789",input.Text);InputControlTests.Type(input,"0");Assert.Equal(11,input.Text.Length);
        type.SelectedValue="Natural";await Dispatcher.Yield();Assert.Equal(10,input.DigitLimit);Assert.Equal(11,input.Text.Length);
        vm.Editor.Name="خریدار";await vm.SaveAsync();Assert.True(vm.IsError);Assert.Empty(db.Store.SearchCustomers());
        input.SelectAll();InputControlTests.Paste(input,"۰۰۱۲۳۴۵۶۷۸");await vm.SaveAsync();Assert.False(vm.IsError,vm.Message);Assert.Equal("0012345678",Assert.Single(db.Store.SearchCustomers()).NationalIdentifier);
        var list=new CustomersView(vm);var grid=(DataGrid)list.FindName("RecordsGrid");Assert.Equal(4,grid.Columns.Count);Assert.DoesNotContain(grid.Columns,c=>Equals(c.Header,"وضعیت"));
    });

    [Fact]
    public void SnapshotIdentifierRejectsOverlongPaste()=>WpfTest.Run(async()=>
    {
        var vm=new CustomerSnapshotEditorViewModel(new() {PersonType="Natural",NationalIdentifier="0012345678",EconomicNumber="123"},_=>{});
        var view=new CustomerSnapshotDialog(vm);var input=Assert.IsType<DigitTextBox>(view.FindName("CustomerNationalIdentifierInput"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(10,input.DigitLimit);input.SelectAll();InputControlTests.Paste(input,"12345678901");Assert.Equal("0012345678",input.Text);
        view.Close();
    });

    [Fact]
    public void BankDigitsSaveOnePrefixAndKeepHiddenInformationAndIssuedSnapshot()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);
        var saved=workflow.SaveBankAccount(new() {BankName="بانک",IBAN="IR"+new string('1',24),CardNumber=new string('2',16),Information="اطلاعات قدیمی"});
        var before=f.Invoices.Get(f.Original.Id).CompanySnapshotJson;var vm=new SettingsViewModel(new SqliteMasterDataStore(f.Factory),workflow:workflow);var view=new SettingsView(vm);await vm.InitializeAsync();await Dispatcher.Yield();
        var dialog=new BankAccountDialog(vm);await Dispatcher.Yield();var input=Assert.IsType<DigitTextBox>(dialog.FindName("AccountIbanInput"));Assert.Equal(24,input.DigitLimit);Assert.Equal("IR",((TextBlock)dialog.FindName("AccountIbanPrefix")).Text);Assert.Equal(new string('1',24),input.Text);Assert.Null(dialog.FindName("BankInformationInput"));
        input.SelectAll();InputControlTests.Paste(input,new string('۳',25));Assert.Equal(new string('1',24),input.Text);
        input.SelectAll();InputControlTests.Paste(input,new string('۳',24));await vm.SaveBankAsync();Assert.False(vm.IsError,vm.Message);
        var bank=Assert.Single(workflow.BankAccounts());Assert.Equal("IR"+new string('3',24),bank.IBAN);Assert.Equal(saved.Information,bank.Information);Assert.Equal(before,f.Invoices.Get(f.Original.Id).CompanySnapshotJson);
        vm.BankIbanDigits="123";await vm.SaveBankAsync();Assert.True(vm.IsError);Assert.Equal(bank,Assert.Single(workflow.BankAccounts()));
        vm.BankIbanDigits=new string('4',24);vm.BankEditor.CardNumber="123";await vm.SaveBankAsync();Assert.True(vm.IsError);Assert.Equal(bank,Assert.Single(workflow.BankAccounts()));
    });

    [Fact]
    public void DetailTaxActionsAreConfirmedAuditedAndKeepEverReportedRestriction()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);var confirm=false;
        var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,workflow:workflow,summaries:new SqliteInvoiceSummaryReader(f.Factory),corrections:f.Corrections,confirmTax:_=>confirm,requestCancellation:_=>"علت آزمون");
        var view=new InvoiceEditorView(vm);await vm.InitializeAsync();Assert.True(vm.CanChangeTaxStatus);Assert.Equal("اعلام نشده",vm.TaxStatusLabel);
        var button=(Button)view.FindName("ChangeTaxStatusButton");Assert.Equal("تغییر وضعیت مؤدیان",button.Content);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Assert.True(button.ContextMenu.IsOpen);Assert.Same(vm,button.ContextMenu.DataContext);button.ContextMenu.IsOpen=false;
        await vm.ChangeTaxStatusAsync("اعلام شده");Assert.Equal("اعلام نشده",vm.TaxStatusLabel);Assert.Equal(0L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='TaxReportingStatusChanged'")!);
        confirm=true;await vm.ChangeTaxStatusAsync("اعلام شده");Assert.False(vm.IsError,vm.Message);Assert.Equal("اعلام شده",vm.TaxStatusLabel);Assert.False(vm.CanBeginCorrection);
        await vm.ChangeTaxStatusAsync("اعلام نشده");Assert.False(vm.IsError,vm.Message);Assert.False(vm.CanBeginCorrection);Assert.Equal(2L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='TaxReportingStatusChanged'")!);
        await vm.CancelInvoiceAsync();Assert.Equal("باطل شده",vm.TaxStatusLabel);Assert.False(vm.CanChangeTaxStatus);await vm.ChangeTaxStatusAsync("اعلام شده");Assert.True(vm.IsError);
    });

    [Fact]
    public void DetailTaxActionsRejectConcurrentCancellationAndReadOnlyEnvironment()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);
        var restricted=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,workflow:workflow,summaries:new SqliteInvoiceSummaryReader(f.Factory),readOnlyEnvironment:true,confirmTax:_=>true);await restricted.InitializeAsync();Assert.False(restricted.CanChangeTaxStatus);await restricted.ChangeTaxStatusAsync("اعلام شده");Assert.True(restricted.IsError);
        var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,workflow:workflow,summaries:new SqliteInvoiceSummaryReader(f.Factory),confirmTax:_=>true);await vm.InitializeAsync();f.Invoices.Cancel(f.Original.Id,f.Original.Revision,"ابطال هم‌زمان");await vm.ChangeTaxStatusAsync("اعلام شده");Assert.True(vm.IsError);Assert.Equal(0L,(long)f.Sql("SELECT count(*) FROM AuditLogs WHERE Action='TaxReportingStatusChanged'")!);
    });
}
