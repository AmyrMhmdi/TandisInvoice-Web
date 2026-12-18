using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.DemoTools;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class DemoReleaseTests
{
    [Theory]
    [InlineData("DEMO-LIGHT-001")]
    [InlineData("DEMO-CABLE-LONG-PRODUCT-CODE-001-002-003")]
    public void ProductCodesKeepTheirExactLatinOrderAndWrapInsideTheRtlList(string productCode)=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();
        db.Store.SaveProduct(new() {Name="کالای نمایشی برای بررسی کد",ProductCode=productCode,Unit="عدد",DefaultUnitPriceMinor=1000});
        var model=new ProductsViewModel(db.Store); var view=new ProductsView(model); await model.InitializeAsync();
        view.Measure(new Size(800,720)); view.Arrange(new Rect(0,0,800,720)); view.UpdateLayout();
        var grid=(DataGrid)view.FindName("RecordsGrid");
        var code=Assert.IsType<TextBlock>(grid.Columns[1].GetCellContent(model.Items.Single()));
        Assert.Equal(FlowDirection.RightToLeft,view.FlowDirection);
        Assert.Equal(productCode,code.Text); Assert.Equal(FlowDirection.LeftToRight,code.FlowDirection);
        Assert.Equal(TextWrapping.Wrap,code.TextWrapping);
        Assert.True(code.ActualWidth>=140); Assert.True(code.ActualWidth<grid.ActualWidth);
        Assert.Equal(productCode,db.Store.SearchProducts().Single().ProductCode);
    });
    [Fact]
    public void DemoCannotReconnectToAnOlderTestWorkbook()
    {
        using var f=new ExcelPilotFixture(); var existing=f.Sync.Connection().WorkbookPath;
        var sync=new ExcelSynchronization(f.Connections,f.Files,f.Working);
        Assert.Throws<DataValidationException>(()=>sync.Connect(Path.Combine(f.Files.OutputDirectory,"older-pilot.xlsx")));
        Assert.Equal(existing,sync.Connection().WorkbookPath); sync.Connect(f.Working); Assert.True(sync.Connection().IsReady);
    }
    [Fact]
    public void PackagedExecutableFailsClosedWithoutBindingAndCannotChooseAnotherWritableRoot()
    {
        using var f=new ExcelPilotFixture(); var application=Path.Combine(f.Root,"App"); Directory.CreateDirectory(application);
        Assert.Null(DemoStartup.Open("TandisInvoice.App.exe",application,[],f.Files));
        Assert.Throws<DataValidationException>(()=>DemoStartup.Open("TandisInvoice-DEMO.exe",application,[],f.Files));
        Assert.Throws<DataValidationException>(()=>DemoStartup.Open("TandisInvoice-DEMO.exe",application,["--pilot-data-root",f.Db.Paths.RootDirectory],f.Files));
        File.WriteAllText(Path.Combine(application,DemoEnvironment.BindingFileName),"not JSON");
        Assert.Throws<DataValidationException>(()=>DemoStartup.Open("TandisInvoice.App.exe",application,[],f.Files));
    }
    [Fact]
    public void DemoBindingRequiresExistingPilotIdentityAndTestOnlyWorkbook()
    {
        using var f=new ExcelPilotFixture(); var paths=new ApplicationPaths(Path.Combine(f.Files.OutputDirectory,"BoundPilot"));
        var seeded=SinglePcDemo.Seed(paths,f.Files,f.Working,2129); var factory=new SqliteConnectionFactory(paths);
        var configuration=Path.Combine(paths.RootDirectory,DemoEnvironment.BindingFileName); DemoEnvironment.Write(configuration,factory,f.Files);
        var binding=DemoEnvironment.Open(configuration,f.Files); Assert.Equal(paths.RootDirectory,binding.DatabaseRoot);
        Assert.NotNull(DemoStartup.Open("TandisInvoice-DEMO.exe",paths.RootDirectory,[],f.Files));
        Assert.Throws<IOException>(()=>DemoEnvironment.Write(configuration,factory,f.Files));
        var before=BackupPackage.Hash(paths.DatabasePath);
        File.WriteAllText(configuration,JsonSerializer.Serialize(binding with {DatabaseId=Guid.NewGuid().ToString("N")}));
        Assert.Throws<DataValidationException>(()=>DemoEnvironment.Open(configuration,f.Files)); Assert.Equal(before,BackupPackage.Hash(paths.DatabasePath));
        File.WriteAllText(configuration,JsonSerializer.Serialize(binding with {WorkbookPath=ExcelPilotFixture.Reference}));
        Assert.Throws<DataValidationException>(()=>DemoEnvironment.Open(configuration,f.Files));
        File.WriteAllText(configuration,JsonSerializer.Serialize(binding with {DatabaseRoot=Path.Combine(f.Files.OutputDirectory,"Missing")}));
        Assert.Throws<DataValidationException>(()=>DemoEnvironment.Open(configuration,f.Files)); Assert.False(Directory.Exists(Path.Combine(f.Files.OutputDirectory,"Missing")));
    }
    [Fact]
    public void FictionalDemoExercisesSnapshotsNumberingCancellationReplacementSyncBackupAndReopening()
    {
        using var f=new ExcelPilotFixture(); var old=BackupPackage.Hash(f.Db.Paths.DatabasePath);
        var paths=new ApplicationPaths(Path.Combine(f.Files.OutputDirectory,"Stage7Demo")); var seeded=SinglePcDemo.Seed(paths,f.Files,f.Working,2129);
        var factory=new SqliteConnectionFactory(paths); var store=new SqliteInvoiceStore(factory,f.Files); var masters=new SqliteMasterDataStore(factory);
        Assert.Equal(3,masters.SearchCustomers().Count); Assert.Equal(4,masters.SearchProducts().Count);
        var invoices=store.List(); Assert.Equal(4,invoices.Count); Assert.Equal(1,invoices.Count(i=>i.Status==InvoiceStatus.Cancelled));
        Assert.All(invoices.Where(i=>i.Status!=InvoiceStatus.Draft),i=>Assert.Equal(ExcelSyncState.Completed,i.ExcelSync!.State));
        var cancelled=invoices.Single(i=>i.Status==InvoiceStatus.Cancelled); Assert.Single(store.Get(cancelled.Id).Replacements);
        var draft=store.Get(seeded.DraftId); Assert.Null(draft.InvoiceNumber); Assert.Equal(2132,draft.ProposedInvoiceNumber);
        Assert.Throws<DataValidationException>(()=>store.Issue(draft,"2128")); Assert.Throws<DataValidationException>(()=>store.Issue(draft,"2130")); Assert.Equal(2132,masters.GetCompanySettings().NextInvoiceNumber);
        var captured=draft.Customer.Name; var customer=masters.SearchCustomers().Single(c=>c.Id==draft.Customer.CustomerId); customer.Name="نام تازهٔ ساختگی"; masters.SaveCustomer(customer);
        Assert.Equal(captured,store.Get(draft.Id).Customer.Name);
        new DatabaseInitializer(paths).Initialize(); var reopened=new SqliteInvoiceStore(new(paths),f.Files); Assert.Equal(4,reopened.List().Count); Assert.Equal(2132,reopened.Get(seeded.DraftId).ProposedInvoiceNumber);
        var backups=new BackupRecoveryService(factory,f.Files); backups.SaveOptions(new(Path.Combine(paths.RootDirectory,"SeparateBackups"))); var backup=backups.Create(); backups.Verify(backup.Directory);
        var review=backups.RestoreIsolated(backup.Directory); Assert.Equal(4,new SqliteInvoiceStore(new(RestoreReview.OpenPaths(review.RootDirectory))).List().Count);
        Assert.Throws<DataValidationException>(()=>SinglePcDemo.Seed(paths,f.Files,f.Working,2129)); Assert.Equal(old,BackupPackage.Hash(f.Db.Paths.DatabasePath));
    }
    [Fact]
    public void DemoDashboardAndInvoicePresentationKeepExplicitTestIdentity()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(); var window=new MainWindow(f.Db.Paths,pilotFiles:f.Files,demoWorkbook:f.Working);
        Assert.Contains("DEMO",window.Title); Assert.Contains("DEMO",((System.Windows.Controls.TextBlock)window.FindName("WorkspaceStatus")).Text);
        Assert.Equal(f.Working,((System.Windows.Controls.TextBlock)window.FindName("WorkspaceWorkbookPath")).Text);
        Assert.False(((System.Windows.Controls.Expander)window.FindName("WorkspaceDetails")).IsExpanded);
        var navigation=(System.Windows.Controls.ListBox)window.FindName("Navigation"); navigation.SelectedIndex=1; await window.CurrentPageLoad;
        var editor=Assert.IsType<InvoiceEditorViewModel>(window.ActiveEditor); Assert.True(editor.CanEdit); Assert.Empty(editor.Customer.Name); window.Close();
    });
}
