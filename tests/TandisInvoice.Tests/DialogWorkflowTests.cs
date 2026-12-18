using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;

public sealed class DialogWorkflowTests
{
    [Theory]
    [InlineData("صدور فاکتور")]
    [InlineData("حذف واحد")]
    [InlineData("غیرفعال کردن")]
    public void ConfirmationHasExplicitPhysicalPositionsAndCorrectActions(string affirmative) => WpfTest.Run(() =>
    {
        var dialog = new ConfirmationDialog("پیام آزمایشی", affirmative);
        var confirm = Assert.IsType<Button>(dialog.FindName("ConfirmButton"));
        var cancel = Assert.IsType<Button>(dialog.FindName("CancelButton"));
        Assert.Equal(affirmative, confirm.Content);
        Assert.Equal("انصراف", cancel.Content);
        Assert.Equal(1, Grid.GetColumn(confirm)); Assert.Equal(0, Grid.GetColumn(cancel));
        Assert.Equal(FlowDirection.LeftToRight, ((Grid)confirm.Parent).FlowDirection);
        Assert.False(confirm.IsDefault); Assert.True(cancel.IsDefault); Assert.True(cancel.IsCancel);
        Assert.False(dialog.Confirmed);
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.True(dialog.Confirmed);
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.False(dialog.Confirmed);
        dialog.Close(); Assert.False(dialog.Confirmed);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    public void MasterDialogSaveClosesAndRefreshesWhileCancelOrCloseDiscards(bool customer, bool save, bool closeWithX) => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        if (customer)
        {
            var model = new CustomersViewModel(database.Store);
            await model.InitializeAsync(); model.AddCommand.Execute(null);
            var dialog = new MasterEditorDialog<Customer>("افزودن خریدار", new CustomersEditorView(model), model) { Opacity = 0 };
            dialog.Loaded += async (_, _) =>
            {
                model.Editor.Name = "Buyer";
                if (save) { await model.SaveAsync(); if (dialog.IsVisible) dialog.Close(); }
                else if (closeWithX) dialog.Close();
                else model.CancelCommand.Execute(null);
            };
            Assert.Equal(save, dialog.Open(null));
            Assert.Equal(save ? 1 : 0, database.Store.SearchCustomers().Count);
            Assert.Equal(save ? 1 : 0, model.Items.Count);
            Assert.False(model.IsEditing); Assert.False(model.HasUnsavedChanges);
        }
        else
        {
            var model = new ProductsViewModel(database.Store);
            await model.InitializeAsync(); model.AddCommand.Execute(null);
            var dialog = new MasterEditorDialog<Product>("افزودن کالا", new ProductsEditorView(model), model) { Opacity = 0 };
            dialog.Loaded += async (_, _) =>
            {
                model.EditorCategory = ProductCategories.Concrete; model.Editor.Name = "Product"; model.PriceText = "6,400,000";
                if (save) { await model.SaveAsync(); if (dialog.IsVisible) dialog.Close(); }
                else if (closeWithX) dialog.Close();
                else model.CancelCommand.Execute(null);
            };
            Assert.Equal(save, dialog.Open(null));
            Assert.Equal(save ? 1 : 0, database.Store.SearchProducts().Count);
            Assert.Equal(save ? 1 : 0, model.Items.Count);
            Assert.False(model.IsEditing); Assert.False(model.HasUnsavedChanges);
        }
    });

    [Fact]
    public void RepeatedAddCannotOpenDuplicateMasterEditors() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new CustomersViewModel(database.Store);
        await model.InitializeAsync();
        var requested = 0; model.EditRequested += (_, _) => requested++;
        model.AddCommand.Execute(null); model.AddCommand.Execute(null); model.EditCommand.Execute(null);
        Assert.Equal(1, requested);
        model.CancelCommand.Execute(null); Assert.Empty(database.Store.SearchCustomers());
    });

    [Fact]
    public void CancelledUnitDeleteAndActivationPerformNoWrite() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.AddUnit("Unused");
        var manager = new UnitManagementViewModel(database.Store, _ => false);
        await manager.InitializeAsync(); manager.Selected = "Unused"; await manager.DeleteAsync();
        Assert.Contains("Unused", database.Store.GetUnits());
        database.Store.SaveCustomer(new Customer { Name = "Buyer" });
        var customers = new CustomersViewModel(database.Store, _ => false);
        await customers.InitializeAsync(); customers.ToggleActiveCommand.Execute(null);
        Assert.True(Assert.Single(database.Store.SearchCustomers()).IsActive);
    });

    [Fact]
    public void UnitManagerAddsNormalizesAndRejectsUsedUnitDeletion() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveProduct(new Product { Name = "Used", Unit = "عدد", IsActive = false });
        var manager = new UnitManagementViewModel(database.Store, _ => true);
        await manager.InitializeAsync(); manager.NewUnitName = "  متر   طول  "; await manager.AddAsync();
        Assert.Equal("متر طول", manager.Selected);
        await manager.DeleteAsync(); Assert.DoesNotContain("متر طول", database.Store.GetUnits());
        manager.Selected = "عدد"; await manager.DeleteAsync();
        Assert.True(manager.IsError); Assert.Contains("استفاده شده", manager.Message);
        Assert.Equal("عدد", Assert.Single(database.Store.SearchProducts()).Unit);
    });

    [Fact]
    public void InvoiceItemDialogsApplyOnlyOnSubmitAndKeepFinancialRules() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveCompanySettings(new CompanySettings { CompanyName = "Company", DefaultTaxBasisPoints = 1000 });
        database.Store.SaveProduct(new Product { Name = "Product", Unit = "عدد", DefaultUnitPriceMinor = 1001 });
        var store = new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths));
        var invoice = new InvoiceEditorViewModel(database.Store, store);
        await invoice.InitializeAsync();
        var editor = invoice.CreateItemEditor(); await editor.InitializeAsync(); editor.SelectedCategory = ProductCategories.Concrete;
        editor.Row.SelectedProduct = Assert.Single(editor.Products); editor.Row.QuantityText = "1.5"; editor.Row.DiscountText = "2";
        Assert.Equal(1502L, editor.Row.Amounts!.Gross); Assert.Equal(1650L, editor.Row.Amounts.Final);
        Assert.Empty(invoice.Items); editor.CancelCommand.Execute(null); Assert.Empty(invoice.Items);
        editor = invoice.CreateItemEditor(); await editor.InitializeAsync(); editor.SelectedCategory = ProductCategories.Concrete;
        editor.Row.SelectedProduct = Assert.Single(editor.Products); editor.Row.QuantityText = "1.5"; editor.Row.DiscountText = "2";
        await editor.SubmitAsync(); Assert.True(editor.Accepted); Assert.Equal(1650L, invoice.Totals!.Final);
        var row = Assert.Single(invoice.Items);
        editor = invoice.CreateItemEditor(row); editor.Row.QuantityText = "2";
        Assert.Equal(1650L, invoice.Totals.Final); editor.CancelCommand.Execute(null);
        Assert.Same(row, Assert.Single(invoice.Items)); Assert.Equal("1.5", row.QuantityText);
        editor = invoice.CreateItemEditor(row); editor.Row.QuantityText = "2"; await editor.SubmitAsync();
        Assert.Single(invoice.Items); Assert.Equal(2200L, invoice.Totals.Final);
        Assert.Equal(1001L, Assert.Single(database.Store.SearchProducts()).DefaultUnitPriceMinor);
        invoice.RemoveItemCommand.Execute(invoice.Items[0]); Assert.Empty(invoice.Items); Assert.Equal(0L, invoice.Totals.Final);
    });

    [Fact]
    public void InvalidItemStaysInDialogAndSnapshotSaveNeverUpdatesMaster() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveCustomer(new Customer { Name = "Buyer", Address = "Master" });
        var invoice = new InvoiceEditorViewModel(database.Store, new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths)));
        await invoice.InitializeAsync(); invoice.SelectedCustomer = Assert.Single(invoice.Customers);
        var snapshot = invoice.CreateSnapshotEditor(); snapshot.Customer.Address = "Cancelled"; snapshot.CancelCommand.Execute(null);
        Assert.Equal("Master", invoice.Customer.Address);
        snapshot = invoice.CreateSnapshotEditor(); snapshot.Customer.Address = "Invoice"; snapshot.SaveCommand.Execute(null);
        Assert.Equal("Invoice", invoice.Customer.Address); Assert.Equal("Master", Assert.Single(database.Store.SearchCustomers()).Address);
        var item = invoice.CreateItemEditor(); item.Row.QuantityText = "0"; await item.SubmitAsync();
        Assert.True(item.IsError); Assert.False(item.Accepted); Assert.Empty(invoice.Items);
    });
}
