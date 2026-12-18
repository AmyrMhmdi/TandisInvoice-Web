using System.Windows.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class ViewModelTests
{
    [Fact]
    public void Settings_BindingSavesExactTaxAndCancelRestoresSavedValues() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new SettingsViewModel(database.Store);
        var view = new SettingsView(model);
        await model.InitializeAsync();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert.True(model.CanEdit);
        var name = Assert.IsType<TextBox>(view.FindName("CompanyNameInput"));
        name.SetCurrentValue(TextBox.TextProperty, "شرکت آزمایشی");
        Assert.Equal("شرکت آزمایشی", model.Editor.CompanyName);
        var tax = Assert.IsType<TextBox>(view.FindName("TaxPercentageInput"));
        tax.SetCurrentValue(TextBox.TextProperty, "۹٫۲۵");
        Assert.True(model.HasUnsavedChanges);
        await model.SaveAsync();
        Assert.False(model.IsError, model.Message);
        Assert.Equal(925, database.Store.GetCompanySettings().DefaultTaxBasisPoints);
        Assert.False(model.HasUnsavedChanges);
        model.Editor.CompanyName = "تغییر ذخیره‌نشده";
        model.CancelCommand.Execute(null);
        Assert.Equal("شرکت آزمایشی", model.Editor.CompanyName);
        Assert.False(model.HasUnsavedChanges);
    });

    [Fact]
    public void BuyerEditorOmitsCountyAndPreservesHiddenLegacyValue()=>WpfTest.Run(async()=>
    {
        using var database=new TestDatabase();
        var original=database.Store.SaveCustomer(new() {Name="خریدار",PersonType="Legal",NationalIdentifier="00123456789",County="شهرستان",Province="استان",City="شهر",Address="نشانی",Phone="02112345678",PostalCode="0012345678",Notes="یادداشت"});
        database.Scalar("UPDATE Customers SET County='  شهرستان تاریخی  '");
        var model=new CustomersViewModel(database.Store);var view=new CustomersEditorView(model);await model.InitializeAsync();
        Assert.Null(view.FindName("CountyInput"));
        model.EditCommand.Execute(null);Assert.Equal("  شهرستان تاریخی  ",model.Editor.County);
        model.Editor.Name="نام جدید";await model.SaveAsync();Assert.False(model.IsError,model.Message);
        Assert.Equal(original with {Name="نام جدید",County="  شهرستان تاریخی  "},Assert.Single(database.Store.SearchCustomers()));
        model.AddCommand.Execute(null);model.Editor.Name="";await model.SaveAsync();Assert.True(model.IsError);
        model.Editor.Name="جدید";model.Editor.PersonType="Legal";model.Editor.NationalIdentifier="123";await model.SaveAsync();Assert.True(model.IsError);
        model.Editor.NationalIdentifier="00123456789";await model.SaveAsync();Assert.False(model.IsError,model.Message);
        Assert.Equal("",database.Store.SearchCustomers().Single(c=>c.Name=="جدید").County);
        var root=new System.IO.DirectoryInfo(AppContext.BaseDirectory);while(root is not null && !System.IO.File.Exists(System.IO.Path.Combine(root.FullName,"AGENTS.md")))root=root.Parent;
        var xaml=System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(root!.FullName,"src/TandisInvoice.App/Views/CustomersEditorView.xaml"));
        Assert.DoesNotContain(xaml.Descendants(),e=>(string?)e.Attribute("Content")=="شهرستان" || ((string?)e.Attribute("Text"))?.Contains("Editor.County",StringComparison.Ordinal)==true);
    });

    [Fact]
    public void Customer_EmptyStateAddViewEditCancelAndDeactivateWork() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new CustomersViewModel(database.Store, _ => true);
        var view = new CustomersEditorView(model);
        await model.InitializeAsync();
        Assert.True(model.IsEmpty);
        Assert.False(model.CanEdit);
        model.AddCommand.Execute(null);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        await model.SaveAsync();
        Assert.True(model.IsError);
        Assert.True(model.IsEditing);
        Assert.Contains("نام خریدار", model.Message);
        var name = Assert.IsType<TextBox>(view.FindName("NameInput"));
        name.SetCurrentValue(TextBox.TextProperty, "خریدار آزمایشی");
        await model.SaveAsync();
        Assert.False(model.IsError, model.Message);
        Assert.False(model.IsEmpty);
        Assert.False(model.IsEditing);
        model.EditCommand.Execute(null);
        model.Editor.Name = "ذخیره نشده";
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal("خریدار آزمایشی", model.Selected!.Name);
        Assert.False(model.SearchCommand.CanExecute(null));
        model.CancelCommand.Execute(null);
        Assert.Equal("خریدار آزمایشی", model.Editor.Name);
        model.EditCommand.Execute(null);
        model.Editor.Name = "خریدار ویرایش‌شده";
        await model.SaveAsync();
        Assert.Equal("خریدار ویرایش‌شده", model.Selected!.Name);
        model.ToggleActiveCommand.Execute(null);
        while (model.IsBusy) await Task.Delay(10);
        Assert.False(model.Selected!.IsActive);
        Assert.Single(database.Store.SearchCustomers());
    });

    [Fact]
    public void Product_InvalidPricePreservesInputAndSuccessfulSaveFormatsRials() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new ProductsViewModel(database.Store);
        var view = new ProductsEditorView(model);
        await model.InitializeAsync();
        model.AddCommand.Execute(null);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        model.EditorCategory = ProductCategories.Concrete; model.Editor.Name = "کالای آزمایشی";
        model.Editor.Unit = "مترمربع";
        var price = Assert.IsAssignableFrom<TextBox>(view.FindName("PriceInput"));
        price.SetCurrentValue(TextBox.TextProperty, "-1");
        await model.SaveAsync();
        Assert.True(model.IsError);
        Assert.Equal("-1", model.PriceText);
        Assert.True(model.IsEditing);
        Assert.Empty(database.Store.SearchProducts());
        price.SetCurrentValue(TextBox.TextProperty, "۱۲۳۴۵۶۷");
        model.FormatPrice();
        Assert.Equal("1,234,567", model.PriceText);
        await model.SaveAsync();
        Assert.False(model.IsError, model.Message);
        Assert.Equal(1234567L, Assert.Single(database.Store.SearchProducts()).DefaultUnitPriceMinor);
        model.EditCommand.Execute(null);
        model.PriceText = "2,000,000";
        Assert.True(model.HasUnsavedChanges);
        model.CancelCommand.Execute(null);
        Assert.Equal("1,234,567", model.PriceText);
        Assert.False(model.HasUnsavedChanges);
    });

    [Fact]
    public void SuccessfulSaveWithFailedRefresh_ReportsCommittedDataAndPreventsDuplicateSave() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new FailingRefreshViewModel(database.Store);
        await model.InitializeAsync();
        model.AddCommand.Execute(null);
        model.Editor.Name = "کالا";
        model.Editor.Unit = "عدد";
        await model.SaveAsync();
        Assert.True(model.IsError);
        Assert.Contains("ثبت شد", model.Message);
        Assert.Single(database.Store.SearchProducts());
        Assert.False(model.IsEditing);
        Assert.False(model.SaveCommand.CanExecute(null));
        model.FailSearch = false;
        await model.InitializeAsync();
        Assert.False(model.IsError, model.Message);
        Assert.Single(model.Items);
    });

    private sealed class FailingRefreshViewModel(IMasterDataStore store) : MasterListViewModel<Product>
    {
        public bool FailSearch { get; set; }
        protected override Product Copy(Product value) => value with { };
        protected override long Id(Product value) => value.Id;
        protected override bool IsActive(Product value) => value.IsActive;
        protected override IReadOnlyList<Product> Search(string search) => FailSearch ? throw new InvalidOperationException("Simulated read failure") : store.SearchProducts(search);
        protected override Product Save(Product value) { var saved = store.SaveProduct(value); FailSearch = true; return saved; }
        protected override void SetActive(long id, bool active) => store.SetProductActive(id, active);
    }

    [Fact]
    public void Settings_FailedLoadDisablesSaveAndShowsPersianError() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Scalar("DELETE FROM CompanySettings");
        var model = new SettingsViewModel(database.Store);
        await model.InitializeAsync();
        Assert.True(model.IsError);
        Assert.False(model.SaveCommand.CanExecute(null));
        Assert.Contains("عملیات انجام نشد", model.Message);
    });
}
