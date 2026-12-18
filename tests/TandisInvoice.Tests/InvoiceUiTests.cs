using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.App.Dialogs;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceUiTests
{
    [Fact]
    public void LiveTotalsDraftReopenAndConfirmedIssueWorkThroughPresentationModels() => WpfTest.Run(async ()=>
    {
        using var database=new TestDatabase();
        database.Store.SaveCompanySettings(new CompanySettings {CompanyName="Company",NextInvoiceNumber=2129,DefaultTaxBasisPoints=1000});
        database.Store.SaveCustomer(new Customer {Name="Buyer",Address="Master address"});
        database.Store.SaveCustomer(new Customer {Name="Inactive",IsActive=false});
        database.Store.SaveProduct(new Product {Name="Product",Unit="عدد",DefaultUnitPriceMinor=1000});
        database.Store.SaveProduct(new Product {Name="Inactive product",Unit="تن",IsActive=false});
        var store=new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths));
        var model=new InvoiceEditorViewModel(database.Store,store,confirmIssue:_=>true);
        var view=new InvoiceEditorView(model);
        await model.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Single(model.Customers); Assert.Single(model.Products);
        Assert.False(model.HasUnsavedChanges);
        var selector=Assert.IsAssignableFrom<ComboBox>(view.FindName("CustomerSelector"));
        selector.SelectedIndex=0;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal("Buyer",model.Customer.Name);
        var snapshot=model.CreateSnapshotEditor();
        var snapshotDialog=new CustomerSnapshotDialog(snapshot);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var address=Assert.IsType<TextBox>(snapshotDialog.FindName("CustomerAddressInput"));
        address.Text="Invoice address";
        Assert.Equal("Invoice address",snapshot.Customer.Address);
        snapshot.SaveCommand.Execute(null);
        Assert.Equal("Invoice address",model.Customer.Address);
        var itemEditor=model.CreateItemEditor();
        itemEditor.SelectedCategory=ProductCategories.Concrete;itemEditor.Row.SelectedProduct=model.Products[0];
        await itemEditor.SubmitAsync();
        var row=Assert.Single(model.Items);
        row.SelectedProduct=model.Products[0];
        row.DiscountText="";
        Assert.Equal(1100L,model.Totals!.Final);
        row.QuantityText="۲۵٫۵"; row.DiscountText="500";
        Assert.Equal(25000L,model.Totals!.Net);
        Assert.Equal(27500L,model.Totals.Final);
        itemEditor=model.CreateItemEditor();itemEditor.SelectedCategory=ProductCategories.Concrete;itemEditor.Row.SelectedProduct=model.Products[0];
        await itemEditor.SubmitAsync();
        var second=model.Items[1];second.SelectedProduct=model.Products[0];second.QuantityText="2";
        Assert.Equal(29700L,model.Totals!.Final);
        model.RemoveItemCommand.Execute(second);
        Assert.Equal(27500L,model.Totals!.Final);
        var saving=model.SaveDraftAsync();
        Assert.True(model.IsBusy);Assert.Contains("ذخیرهٔ پیش‌نویس",model.BusyMessage);Assert.False(model.SaveDraftCommand.CanExecute(null));
        await saving;Assert.False(model.IsBusy);
        Assert.False(model.IsError,model.Message);
        Assert.True(model.InvoiceId>0);
        Assert.False(model.HasUnsavedChanges);
        Assert.Equal("Master address",database.Store.SearchCustomers("Buyer")[0].Address);
        var reopened=new InvoiceEditorViewModel(database.Store,store,model.InvoiceId,preview=>
        {
            Assert.Equal("2129",preview.InvoiceNumber); Assert.Equal(27500L,preview.TotalRials); return true;
        });
        await reopened.InitializeAsync();
        Assert.Equal("Invoice address",reopened.Customer.Address);
        var issuing=reopened.IssueAsync();
        Assert.True(reopened.IsBusy);Assert.Contains("شماره",reopened.BusyMessage);Assert.False(reopened.IssueCommand.CanExecute(null));
        await issuing;Assert.False(reopened.IsBusy);
        Assert.False(reopened.IsError,reopened.Message);
        Assert.True(reopened.IsReadOnly);
        Assert.False(reopened.IssueCommand.CanExecute(null));
        Assert.False(reopened.SaveDraftCommand.CanExecute(null));
        Assert.Contains("2129",reopened.Message);
        Assert.Equal(2130L,database.Store.GetCompanySettings().NextInvoiceNumber);
        var list=new InvoiceListViewModel(store,_=>{});await list.InitializeAsync();
        Assert.Equal(InvoiceStatus.Issued,Assert.Single(list.Items).Status);
    });

    [Fact]
    public void RejectedIssueConfirmationAndInvalidQuantityDoNotConsumeNumbers() => WpfTest.Run(async ()=>
    {
        using var database=new TestDatabase();
        database.Store.SaveCompanySettings(new CompanySettings {CompanyName="Company",NextInvoiceNumber=2129});
        database.Store.SaveCustomer(new Customer {Name="Buyer"});
        database.Store.SaveProduct(new Product {Name="Product",Unit="عدد",DefaultUnitPriceMinor=1});
        var store=new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths));
        var model=new InvoiceEditorViewModel(database.Store,store,confirmIssue:_=>false);
        await model.InitializeAsync();model.SelectedCustomer=model.Customers[0];
        var itemEditor=model.CreateItemEditor();itemEditor.SelectedCategory=ProductCategories.Concrete;itemEditor.Row.SelectedProduct=model.Products[0];await itemEditor.SubmitAsync();
        model.Items[0].SelectedProduct=model.Products[0];model.Items[0].QuantityText="0";
        Assert.Null(model.Totals);
        await model.IssueAsync();Assert.True(model.IsError);
        model.Items[0].QuantityText="1";
        await model.IssueAsync();Assert.False(model.IsError,model.Message);
        Assert.Empty(store.List());Assert.Equal(2129L,database.Store.GetCompanySettings().NextInvoiceNumber);
    });

    [Fact]
    public void UnitDeletionAsksForConfirmationAndUsedUnitsShowInlineFailure() => WpfTest.Run(async ()=>
    {
        using var database=new TestDatabase();
        database.Store.SaveProduct(new Product {Name="Product",Unit="عدد"});
        var confirmations=0;
        var model=new ProductsViewModel(database.Store,_=>{confirmations++;return true;});
        await model.InitializeAsync();model.EditCommand.Execute(null);
        await model.DeleteUnitAsync();
        Assert.Equal(1,confirmations);Assert.True(model.IsError);Assert.Contains("استفاده شده",model.Message);
        database.Store.AddUnit("Unused");model.Editor.Unit="Unused";
        await model.DeleteUnitAsync();Assert.False(model.IsError,model.Message);
        Assert.DoesNotContain("Unused",database.Store.GetUnits());
        Assert.Equal("عدد",Assert.Single(database.Store.SearchProducts()).Unit);
    });
}
