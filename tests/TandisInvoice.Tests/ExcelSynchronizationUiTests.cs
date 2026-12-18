using System.IO;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class ExcelSynchronizationUiTests
{
    [Fact]
    public void SettingsShowsTestConnectionWithoutChangingCompanySettings() => WpfTest.Run(async () =>
    {
        using var f=new ExcelPilotFixture(false); var original=f.Db.Store.GetCompanySettings();
        var model=new SettingsViewModel(f.Db.Store,f.Sync,f.Files.OutputDirectory); var view=new SettingsView(model);
        await model.InitializeAsync(); Assert.Contains("TEST",model.ExcelConnectionStatus);
        await model.ConnectExcelAsync(ExcelPilotFixture.Reference); Assert.True(model.IsError); Assert.Empty(model.ExcelWorkbookPath);
        await model.ConnectExcelAsync(f.Working); Assert.False(model.IsError,model.Message); Assert.Equal(f.Working,model.ExcelWorkbookPath);
        Assert.Contains("TEST",model.ExcelConnectionStatus); Assert.False(model.HasUnsavedChanges); Assert.Equal(original,f.Db.Store.GetCompanySettings());
        Assert.IsType<ScrollViewer>(view.Content);
    });
    [Fact]
    public void IssueIsSqliteOnlyAndExplicitLegacyExportCanRetryWithoutVisualControls() => WpfTest.Run(async () =>
    {
        using var f=new ExcelPilotFixture(); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage=="Backup") throw new IOException("injected lock/write failure");};
        var confirmations=0;
        var model=new InvoiceEditorViewModel(f.Db.Store,f.Invoices,confirmIssue:_=> {confirmations++; return true;},excel:service);
        await model.InitializeAsync(); model.SelectedCustomer=model.Customers[0];
        var item=model.CreateItemEditor(); item.SelectedCategory=ProductCategories.Concrete;item.Row.SelectedProduct=model.Products[0]; await item.SubmitAsync();
        model.ProposedNumberText="2129"; await model.IssueAsync(); Assert.True(model.IsReadOnly); Assert.False(model.CanEdit);
        Assert.Equal(1,confirmations);Assert.False(model.IsError,model.Message);Assert.Null(service.Get(model.InvoiceId));
        Assert.Equal("ثبت‌شده در برنامه؛ خروجی Excel اختیاری است",model.ExcelStatusLabel); Assert.True(model.CanSyncExcel);
        Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
        var list=new InvoiceListViewModel(f.Invoices,_=>{},service); await list.InitializeAsync();
        Assert.True(list.CanSyncExcel); Assert.Equal("ثبت‌شده در برنامه",list.Items[0].ExcelSyncLabel);
        await list.SyncExcelAsync();Assert.True(list.IsError);Assert.True(list.CanSyncExcel);
        service.Checkpoint=null;await list.SyncExcelAsync(); Assert.False(list.IsError,list.Message); Assert.False(list.CanSyncExcel); Assert.Equal(ExcelSyncState.Completed,list.Items[0].ExcelSync!.State);
        var details=new InvoiceEditorViewModel(f.Db.Store,f.Invoices,model.InvoiceId,excel:f.Sync); await details.InitializeAsync();
        Assert.True(details.IsReadOnly); Assert.False(details.CanSyncExcel); Assert.Equal("ثبت‌شده در Excel",details.ExcelStatusLabel); Assert.Empty(details.ExcelSyncError);
    });
}
