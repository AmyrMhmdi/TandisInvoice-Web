using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TandisInvoice.App;
using TandisInvoice.App.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.DemoTools;

namespace TandisInvoice.Tests;

public sealed class Stage71Tests
{
    private sealed class Interrupted : Exception;
    internal static (string Root,ApplicationPaths Paths,ExcelPilotFiles Files,string Workbook) Portable(ExcelPilotFixture f)
    {
        var root=Path.Combine(f.Root,"Portable-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var id=Guid.NewGuid().ToString("N"); File.WriteAllText(Path.Combine(root,PortablePaths.MarkerFile),JsonSerializer.Serialize(new PortableMarker(1,id)));
        var files=new ExcelPilotFiles(root); Directory.CreateDirectory(files.OutputDirectory); var workbook=Path.Combine(files.OutputDirectory,"Presentation-DEMO.xlsx"); File.Copy(f.Working,workbook);
        var paths=new ApplicationPaths(Path.Combine(files.OutputDirectory,"Demo","Environment"),root,id);
        SinglePcDemo.Seed(paths,files,workbook,2129,concrete:true);
        Directory.CreateDirectory(Path.Combine(root,"App")); DemoEnvironment.Write(Path.Combine(root,"App",DemoEnvironment.BindingFileName),new(paths),files);
        return(root,paths,files,workbook);
    }
    [Fact]
    public void PortableMovePreservesRelativeJournalNumberingSnapshotsAndSafeBackups()
    {
        using var f=new ExcelPilotFixture(false); var p=Portable(f); var oldRoot=p.Root;
        var service=new BackupRecoveryService(new(p.Paths),p.Files); service.SaveOptions(new(Path.Combine(p.Root,"Backups"))); var before=service.Create();
        var moved=Path.Combine(f.Root,"Different folder","Moved DEMO"); Directory.CreateDirectory(Path.GetDirectoryName(moved)!); Directory.Move(p.Root,moved);
        var files=new ExcelPilotFiles(moved); var binding=DemoEnvironment.Open(Path.Combine(moved,"App",DemoEnvironment.BindingFileName),files); var factory=new SqliteConnectionFactory(binding.Paths);
        new DatabaseInitializer(binding.Paths).Initialize(); Assert.False(DeploymentPolicy.IsRestricted(factory));
        var store=new SqliteInvoiceStore(factory,files); Assert.Equal(4,store.List().Count);
        var masters=new SqliteMasterDataStore(factory); Assert.Contains(masters.SearchProducts(),x=>x.ProductCode=="DEMO-CURB-001"); Assert.Equal(2132,masters.GetCompanySettings().NextInvoiceNumber);
        using(var db=factory.OpenConnection())
        using(var query=db.CreateCommand())
        {query.CommandText="SELECT WorkbookPath,TemporaryPath,BackupPath,RetiredPath FROM ExcelSyncJobs"; using var reader=query.ExecuteReader(); while(reader.Read()) for(var i=0;i<4;i++) Assert.StartsWith("portable:",reader.GetString(i));}
        var draft=store.Get(store.List().Single(i=>i.Status==InvoiceStatus.Draft).Id); Assert.Throws<DataValidationException>(()=>store.Issue(draft,"2128"));
        var issued=store.Issue(draft,"2132"); Assert.Equal(ExcelSyncState.Completed,new ExcelSynchronization(factory,files).Synchronize(issued.Id).State);
        var backups=new BackupRecoveryService(factory,files); Assert.Equal(Path.Combine(moved,"Backups"),backups.Options().Destination);
        var oldBackup=Path.Combine(moved,Path.GetRelativePath(oldRoot,before.Directory)); backups.Verify(oldBackup);
        var backup=backups.Create(); var review=backups.RestoreIsolated(backup.Directory); Assert.True(DeploymentPolicy.IsRestricted(new(RestoreReview.OpenPaths(review.RootDirectory))));
        Assert.False(Directory.Exists(oldRoot)); Assert.Equal(2133,masters.GetCompanySettings().NextInvoiceNumber);
        Assert.Throws<DataValidationException>(()=>backups.SaveOptions(new(Path.Combine(f.Root,"OutsidePackage"))));
        Assert.Throws<DataValidationException>(()=>PortablePaths.Resolve(moved,"../escape"));
        Assert.Throws<DataValidationException>(()=>new SqliteInvoiceStore(new(new ApplicationPaths(binding.DatabaseRoot)),files).Issue(draft,"2133"));
    }
    [Fact]
    public void PreparedExcelRecoveryWorksAfterMovingThePortablePackage()
    {
        using var f=new ExcelPilotFixture(false); var p=Portable(f); var factory=new SqliteConnectionFactory(p.Paths); var store=new SqliteInvoiceStore(factory,p.Files);
        var invoice=store.Issue(store.Get(store.List().Single(i=>i.Status==InvoiceStatus.Draft).Id),"2132");
        var sync=new ExcelSynchronization(factory,p.Files) {Checkpoint=point=> {if(point=="Prepared") throw new Interrupted();}};
        Assert.Throws<Interrupted>(()=>sync.Synchronize(invoice.Id));
        var moved=Path.Combine(f.Root,"RelocatedPending"); Directory.Move(p.Root,moved);
        var files=new ExcelPilotFiles(moved); var binding=DemoEnvironment.Open(Path.Combine(moved,"App",DemoEnvironment.BindingFileName),files);
        var recovered=new ExcelSynchronization(new(binding.Paths),files); recovered.Recover(); Assert.Equal(ExcelSyncState.Completed,recovered.Get(invoice.Id)!.State);
        recovered.Recover(); Assert.Equal(ExcelSyncState.Completed,recovered.Get(invoice.Id)!.State);
        Assert.Contains(2132,new ExcelInvoiceNumberReader().ReadUsedNumbers(binding.WorkbookPath));
    }
    [Theory]
    [InlineData(ExcelSyncState.Completed,"ثبت‌شده در Excel")]
    [InlineData(ExcelSyncState.Pending,"در انتظار ثبت")]
    [InlineData(ExcelSyncState.Failed,"نیاز به بررسی")]
    public void OfficeStatusesAreClear(ExcelSyncState state,string expected)=>Assert.Equal(expected,new ExcelSyncInfo(state,"","","").Label);

    [Fact]
    public void ReselectingAnActiveSectionReturnsFromInvoiceDetailsAndBrandingIsEmbedded()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(false); f.Issue(); var window=new MainWindow(f.Db.Paths,pilotFiles:f.Files);
        var nav=(ListBox)window.FindName("Navigation"); nav.SelectedIndex=2; await window.CurrentPageLoad;
        var list=Assert.IsType<InvoiceListViewModel>(window.ActiveEditor); list.OpenCommand.Execute(null); await window.CurrentPageLoad; Assert.IsType<InvoiceEditorViewModel>(window.ActiveEditor);
        window.NavigateSelectedSection(); await window.CurrentPageLoad; Assert.IsType<InvoiceListViewModel>(window.ActiveEditor); Assert.Equal(2,nav.SelectedIndex);
        foreach(var name in new[]{"HeaderLogo","DashboardLogo"}) {var logo=Assert.IsType<Image>(window.FindName(name)); Assert.NotNull(logo.Source); Assert.Equal(Stretch.Uniform,logo.Stretch); Assert.InRange(logo.Width,60,112);}
        window.Close();
    });
    [Fact]
    public void DoubleClickOpensTheClickedInvoiceButNotTheGridHeader()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(false); f.Issue(); f.Issue(2130); long opened=0;
        var model=new InvoiceListViewModel(f.Invoices,id=>opened=id); var view=new InvoiceListView(model); await model.InitializeAsync();
        view.Measure(new Size(900,600)); view.Arrange(new Rect(0,0,900,600)); view.UpdateLayout();
        var grid=(DataGrid)view.FindName("InvoiceGrid"); var invoice=model.Items.Last(); var source=grid.Columns[0].GetCellContent(invoice);
        grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Control.MouseDoubleClickEvent,Source=source}); Assert.Equal(invoice.Id,opened);
        opened=0; grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Control.MouseDoubleClickEvent,Source=grid}); Assert.Equal(0,opened);
    });
    [Fact]
    public void WheelOverClosedSelectorScrollsPageWithoutChangingSelectionAndOpenDropdownIsUntouched()=>WpfTest.Run(async()=>
    {
        var combo=new ComboBox {ItemsSource=new[]{"A","B","C"},SelectedIndex=1}; var stack=new StackPanel(); stack.Children.Add(combo); stack.Children.Add(new Border {Height=1500});
        var outer=new ScrollViewer {Content=stack}; var host=new Window {Content=outer,Width=400,Height=180,ShowInTaskbar=false}; host.Show();
        try {
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle); outer.UpdateLayout();
        var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120) {RoutedEvent=Mouse.PreviewMouseWheelEvent,Source=combo}; WheelScrolling.Handle(outer,wheel); outer.UpdateLayout();
        Assert.True(wheel.Handled); Assert.True(outer.VerticalOffset>0); Assert.Equal(1,combo.SelectedIndex);
        combo.IsDropDownOpen=true; var position=outer.VerticalOffset;
        Assert.True(combo.IsDropDownOpen);
        wheel=new(Mouse.PrimaryDevice,0,-120) {RoutedEvent=Mouse.PreviewMouseWheelEvent,Source=combo}; WheelScrolling.Handle(outer,wheel); outer.UpdateLayout();
        Assert.False(wheel.Handled); Assert.Equal(position,outer.VerticalOffset); combo.IsDropDownOpen=false;
        } finally {host.Close();}
    });
    [Fact]
    public void WheelAtNestedScrollBoundaryContinuesIntoTheOuterPage()=>WpfTest.Run(()=>
    {
        var content=new Border {Height=600}; var inner=new ScrollViewer {Content=content,Height=120}; var stack=new StackPanel(); stack.Children.Add(inner); stack.Children.Add(new Border {Height=1000});
        var outer=new ScrollViewer {Content=stack}; outer.Measure(new Size(400,200)); outer.Arrange(new Rect(0,0,400,200)); outer.UpdateLayout(); inner.ScrollToBottom(); outer.UpdateLayout();
        var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120) {RoutedEvent=Mouse.PreviewMouseWheelEvent,Source=content}; WheelScrolling.Handle(outer,wheel); outer.UpdateLayout(); Assert.True(outer.VerticalOffset>0); return Task.CompletedTask;
    });
    [Fact]
    public void VerifiedNumberCacheIsContentBoundAndCannotRetainAStaleNumberSet()
    {
        using var f=new ExcelPilotFixture();
        IReadOnlySet<long> Read()
        {
            var hash=BackupPackage.Hash(f.Working); using var zip=System.IO.Compression.ZipFile.OpenRead(f.Working); return ExcelInvoiceNumberReader.ReadVerified(zip,hash);
        }
        var original=Read(); Assert.DoesNotContain(2129,original); var invoice=f.Issue(); f.Sync.Synchronize(invoice.Id);
        Assert.Contains(2129,Read()); Assert.DoesNotContain(2129,original);
        using(var held=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) Assert.Throws<DataValidationException>(()=>f.Invoices.PreviewIssue(f.Draft(2130)));
    }
    private sealed class SlowSync(IExcelSynchronization inner) : IExcelSynchronization
    {
        internal readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly ManualResetEventSlim Release=new(false);
        public ExcelConnectionInfo Connection()=>inner.Connection();
        public void Connect(string path)=>inner.Connect(path);
        public ExcelSyncInfo? Get(long id)=>inner.Get(id);
        public void Recover()=>inner.Recover();
        public ExcelSyncInfo Synchronize(long id) {Started.SetResult(); Release.Wait(TimeSpan.FromSeconds(10));return inner.Synchronize(id);}
    }
    [Fact]
    public void SlowExcelWriteShowsProgressAndCannotSubmitTheInvoiceTwice()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(); var draft=f.Invoices.SaveDraft(f.Draft()); var slow=new SlowSync(f.Sync);
        var model=new InvoiceEditorViewModel(f.Db.Store,f.Invoices,draft.Id,_=>true,excel:slow); await model.InitializeAsync();
        var first=model.IssueAsync();
        try
        {
            await slow.Started.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.True(model.IsBusy); Assert.Contains("محفوظ",model.BusyMessage);
            Assert.False(model.IssueCommand.CanExecute(null)); await model.IssueAsync(); Assert.Single(f.Invoices.List()); Assert.Equal(2130,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
        }
        finally {slow.Release.Set(); await first; slow.Release.Dispose();}
        Assert.False(model.IsError,model.Message); Assert.Equal(ExcelSyncState.Completed,f.Invoices.Get(draft.Id).ExcelSync!.State);
    });
}
