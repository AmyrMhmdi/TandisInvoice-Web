using System.IO;
using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.DemoTools;

namespace TandisInvoice.Tests;

public sealed class Stage72Tests
{
    [Fact]
    public void DashboardUsesStoredStatusesAndRefreshesWithoutChangingInvoices()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(false);
        var paths=new ApplicationPaths(Path.Combine(f.Files.OutputDirectory,"ManagementDemo"));
        SinglePcDemo.Seed(paths,f.Files,f.Working,2129,concrete:true);
        var store=new SqliteInvoiceStore(new(paths),f.Files); long opened=0;
        var model=new DashboardViewModel(store,()=>{},id=>opened=id,false,new SqliteInvoiceSummaryReader(new(paths))); await model.InitializeAsync();
        Assert.False(model.IsError,model.Message); Assert.Equal(1,model.DraftCount); Assert.Equal(2,model.IssuedCount); Assert.Equal(1,model.CancelledCount);
        model.RecentInvoices[1].OpenCommand.Execute(null); Assert.Equal(model.RecentInvoices[1].Invoice.Id,opened);
        store.SaveDraft(new InvoiceDocument()); await model.InitializeAsync(); Assert.Equal(2,model.DraftCount);
        Assert.Equal(2132,new SqliteMasterDataStore(new(paths)).GetCompanySettings().NextInvoiceNumber);
        var names=new SqliteMasterDataStore(new(paths)).SearchProducts().Where(p=>p.IsActive).Select(p=>p.Name);
        Assert.Equal(new[]{"جدول بتنی ۳۰×۵۰","جدول بتنی ۵۰×۵۰","کفپوش بتنی ۴۰×۴۰ طوسی","کفپوش بتنی ۲۰×۲۰ قرمز","کفپوش مخصوص نابینایان"}.Order(),names.Order());
        Assert.All(store.List().Where(i=>i.Status!=InvoiceStatus.Draft),i=>Assert.Equal(TandisInvoice.Core.ExcelSyncState.Completed,i.ExcelSync!.State));
    });
    [Fact]
    public void EmptyDashboardHasNoInventedStatistics()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); var created=0;
        var model=new DashboardViewModel(new SqliteInvoiceStore(new(db.Paths)),()=>created++,_=>{},false,new SqliteInvoiceSummaryReader(new(db.Paths))); await model.InitializeAsync();
        Assert.True(model.IsEmpty); Assert.Equal(0,model.DraftCount+model.IssuedCount+model.CancelledCount); Assert.Empty(model.RecentInvoices);
        model.NewInvoiceCommand.Execute(null); Assert.Equal(1,created);
    });
    [Fact]
    public void DashboardShowsOnlyFiveMostRecentlyCreatedInvoices()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); var store=new SqliteInvoiceStore(new(db.Paths));
        for(var i=0;i<8;i++) store.SaveDraft(new InvoiceDocument {Date=new DateOnly(2020,1,8-i)});
        var model=new DashboardViewModel(store,()=>{},_=>{},false,new SqliteInvoiceSummaryReader(new(db.Paths))); await model.InitializeAsync();
        Assert.Equal(8,model.DraftCount); Assert.Equal(store.List().OrderByDescending(i=>i.Id).Take(5).Select(i=>i.Id),model.RecentInvoices.Select(i=>i.Invoice.Id));
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DashboardQuickActionHonorsReadOnlyEnvironment(bool review)=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(false); f.Invoices.SaveDraft(f.Draft());
        var paths=f.Db.Paths;
        if(review) {var backups=new BackupRecoveryService(f.Connections,f.Files); paths=RestoreReview.OpenPaths(backups.RestoreIsolated(backups.Create().Directory).RootDirectory);}
        var window=new MainWindow(paths,pilotFiles:f.Files,demoWorkbook:review ? null : f.Working);
        try
        {
            await window.CurrentPageLoad;
            if(!review){var status=(TextBlock)window.FindName("WorkspaceStatus");Assert.Contains("TEST",status.Text);Assert.Equal(Visibility.Visible,status.Visibility);}
            var panel=(StackPanel)window.FindName("DashboardPanel"); var model=Assert.IsType<DashboardViewModel>(panel.DataContext);
            Assert.Equal(1,model.DraftCount); Assert.Equal(!review,model.NewInvoiceCommand.CanExecute(null));
            Assert.DoesNotContain(paths.RootDirectory,((TextBlock)window.FindName("PageDescription")).Text);
            foreach(var name in new[]{"WorkspaceDatabasePath","WorkspaceWorkbookPath"})
            {var text=(TextBlock)window.FindName(name); Assert.Equal(FlowDirection.LeftToRight,text.FlowDirection); Assert.Equal(TextAlignment.Left,text.TextAlignment);}
            Assert.False(((Expander)window.FindName("WorkspaceDetails")).IsExpanded);
            if(!review) {model.NewInvoiceCommand.Execute(null); await window.CurrentPageLoad; Assert.IsType<InvoiceEditorViewModel>(window.ActiveEditor);}
            else {model.RecentInvoices[0].OpenCommand.Execute(null); await window.CurrentPageLoad; Assert.False(Assert.IsType<InvoiceEditorViewModel>(window.ActiveEditor).CanEdit);}
        }
        finally {window.Close();}
    });
    [Fact]
    public void ProductCodesKeepTheirLatinOrderInEditingAndInvoiceDialogs()=>WpfTest.Run(()=>
    {
        using var db=new TestDatabase(); var view=new ProductsEditorView(new ProductsViewModel(db.Store));
        var input=(TextBox)view.FindName("ProductCodeInput"); Assert.Equal(FlowDirection.LeftToRight,input.FlowDirection); Assert.Equal(TextAlignment.Left,input.TextAlignment);
        var dialog=new InvoiceItemDialog(new InvoiceItemEditorViewModel(db.Store,new InvoiceLine {ProductCode="DEMO-PAVER-004"},1000,false,_=>{}));
        var code=(TextBlock)dialog.FindName("ProductCodeDisplay"); Assert.Equal(FlowDirection.LeftToRight,code.FlowDirection); Assert.Equal(TextAlignment.Left,code.TextAlignment); Assert.Equal(TextWrapping.Wrap,code.TextWrapping); dialog.Close();
        return Task.CompletedTask;
    });
    [Fact]
    public void BackupAndRestorePathsAreSeparateFromPersianMessages()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); var model=new BackupViewModel(new BackupRecoveryService(new(db.Paths)),_=>true); await model.InitializeAsync();
        await model.BackupAsync(); Assert.False(model.IsError,model.Message); Assert.DoesNotContain(model.SelectedBackup,model.LastBackup);
        await model.RestoreAsync(); Assert.False(model.IsError,model.Message); Assert.NotEmpty(model.RestoredRoot); Assert.DoesNotContain(model.RestoredRoot,model.RestoreReport);
        var view=new BackupView(model);
        foreach(var name in new[]{"BackupDestinationPath","SelectedBackupPath","RestoredEnvironmentPath"})
        {var path=(TextBox)view.FindName(name); Assert.Equal(FlowDirection.LeftToRight,path.FlowDirection); Assert.Equal(TextAlignment.Left,path.TextAlignment);}
    });
}
