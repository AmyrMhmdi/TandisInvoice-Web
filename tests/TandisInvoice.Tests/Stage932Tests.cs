using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class Stage932Tests
{
    [Fact]
    public void CompanyEconomicDigitsAreLimitedAtInputAndSaveWithoutTruncatingLegacy()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();db.Store.SaveCompanySettings(new() {CompanyName="شرکت",EconomicNumber="00123456789"});
        var vm=new SettingsViewModel(db.Store);await vm.InitializeAsync();var view=new SettingsView(vm);await Dispatcher.Yield();
        var input=Assert.IsType<DigitTextBox>(view.FindName("EconomicNumberInput"));Assert.Equal(11,input.DigitLimit);
        InputControlTests.Type(input,"1");Assert.Equal("00123456789",vm.Editor.EconomicNumber);
        input.SelectAll();InputControlTests.Paste(input,"۰۰۱۲۳۴۵۶۷۸۹");Assert.Equal("00123456789",input.Text);
        vm.Editor.EconomicNumber="123456789012";await vm.SaveAsync();Assert.True(vm.IsError);Assert.Equal("00123456789",db.Store.GetCompanySettings().EconomicNumber);Assert.Equal("123456789012",vm.Editor.EconomicNumber);
        input.SetCurrentValue(TextBox.TextProperty,"123456789012");await Dispatcher.Yield();Assert.Equal(12,input.Text.Length);
        vm.Editor.EconomicNumber="1234567890";await vm.SaveAsync();Assert.False(vm.IsError,vm.Message);
        Assert.Throws<DataValidationException>(()=>MasterDataValidation.Normalize(new CompanySettings {CompanyName="X",EconomicNumber="abc"}));
        db.Scalar("UPDATE CompanySettings SET EconomicNumber='123456789012'");await vm.InitializeAsync();await Dispatcher.Yield();Assert.Equal("123456789012",input.Text);
        await vm.SaveAsync();Assert.True(vm.IsError);Assert.Equal("123456789012",db.Store.GetCompanySettings().EconomicNumber);
    });

    [Fact]
    public void BankDialogCancelRetainsCompanyEditsAndSelectedAccountAndSaveKeepsSnapshots()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();BusinessWorkflowMigration.ApplyExistingTest(f.Factory,f.Files);var workflow=new SqliteBusinessWorkflowStore(f.Factory,f.Files);
        var original=workflow.SaveBankAccount(new() {BankName="بانک اول",IBAN="IR"+new string('1',24),CardNumber=new string('2',16),Information="اطلاعات قدیمی"});
        var snapshot=f.Invoices.Get(f.Original.Id).CompanySnapshotJson;
        var vm=new SettingsViewModel(new SqliteMasterDataStore(f.Factory),workflow:workflow);await vm.InitializeAsync();vm.Editor.Address="تغییر ذخیره‌نشدهٔ شرکت";
        vm.BeginBankEdit(false);var dialog=new BankAccountDialog(vm) {Opacity=0};dialog.Loaded+=(_,_)=> {vm.BankEditor.BankName="کنار گذاشته";dialog.Close();};dialog.Open(null);
        Assert.Equal(original.BankName,vm.BankEditor.BankName);Assert.Equal("تغییر ذخیره‌نشدهٔ شرکت",vm.Editor.Address);Assert.Equal(original,Assert.Single(workflow.BankAccounts()));
        vm.BeginBankEdit(true);dialog=new BankAccountDialog(vm) {Opacity=0};dialog.Loaded+=(_,_)=>dialog.Close();dialog.Open(null);Assert.Equal(original.Id,vm.SelectedBank!.Id);Assert.Single(workflow.BankAccounts());
        vm.BeginBankEdit(false);dialog=new BankAccountDialog(vm) {Opacity=0};
        dialog.Loaded+=async(_,_)=> {vm.BankEditor.CardNumber="bad";await vm.SaveBankAsync();Assert.True(vm.IsError);Assert.True(dialog.IsVisible);vm.BankEditor.CardNumber=new string('3',16);((Button)dialog.FindName("SaveBankButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
        Assert.True(dialog.Open(null));Assert.Equal(new string('3',16),Assert.Single(workflow.BankAccounts()).CardNumber);Assert.Equal(original.Information,Assert.Single(workflow.BankAccounts()).Information);Assert.True(Assert.Single(workflow.BankAccounts()).IsDefault);
        Assert.Equal(snapshot,f.Invoices.Get(f.Original.Id).CompanySnapshotJson);
    });

    [Fact]
    public void AdvancedSettingsAreCollapsedAndBuyerDetailsHaveNoEditors()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var settings=new SettingsViewModel(db.Store);await settings.InitializeAsync();var view=new SettingsView(settings);
        var advanced=Assert.IsType<Expander>(view.FindName("AdvancedSettings"));Assert.False(advanced.IsExpanded);
        var number=Assert.IsType<DigitTextBox>(view.FindName("NextInvoiceNumberInput"));Assert.True(IsInside(number,advanced));Assert.Null(view.FindName("AccountIbanInput"));
        var buyer=db.Store.SaveCustomer(new() {Name="خریدار",NationalIdentifier="12345678901",PersonType="Legal",Phone="123",Notes="یادداشت",IsActive=false});
        var model=new CustomersViewModel(db.Store);await model.InitializeAsync();Assert.False(model.IsEditing);
        var dialog=new CustomerDetailsDialog(buyer);Assert.Empty(Descendants<TextBox>(dialog));Assert.Contains(Descendants<TextBlock>(dialog),b=>b.Text==buyer.Name);Assert.Contains(Descendants<TextBlock>(dialog),b=>b.Text==buyer.Notes);Assert.False(model.IsEditing);Assert.Equal(buyer,Assert.Single(db.Store.SearchCustomers()));dialog.Close();
        Assert.Equal(TimeSpan.FromSeconds(3),new Notification("ذخیره شد",NotificationSeverity.Success).Duration);Assert.Equal(TimeSpan.FromSeconds(10),new Notification("خطا",NotificationSeverity.Error).Duration);
    });
    private static bool IsInside(DependencyObject value,DependencyObject parent) {for(var p=LogicalTreeHelper.GetParent(value);p is not null;p=LogicalTreeHelper.GetParent(p))if(p==parent)return true;return false;}
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T found)yield return found;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())foreach(var foundChild in Descendants<T>(child))yield return foundChild;
    }
}
