using System.IO;
using System.Windows.Controls;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class BackupUiTests
{
    [Fact]
    public void RecoveryStartupBypassesDamagedLiveDatabaseAndHonorsCancellation()
    {
        using var original=new TestDatabase(); var originalService=new BackupRecoveryService(new(original.Paths)); var backup=originalService.Create();
        var broken=new ApplicationPaths(Path.Combine(original.Paths.RootDirectory,"DamagedHost")); broken.EnsureDirectories(); File.WriteAllText(broken.DatabasePath,"damaged live database - preserve for support");
        var service=new BackupRecoveryService(new(broken));
        Assert.Null(RecoveryStartup.RestoreBackup(service,backup.Directory,_=>false)); Assert.False(Directory.Exists(broken.RestoreDirectory));
        var paths=RecoveryStartup.RestoreBackup(service,backup.Directory,_=>true); Assert.NotNull(paths); new DatabaseInitializer(paths).Initialize();
        Assert.True(DeploymentPolicy.IsRestricted(new(paths))); Assert.Equal("damaged live database - preserve for support",File.ReadAllText(broken.DatabasePath));
    }
    [Fact]
    public void FreshOfficeInstallationClearlyShowsProductionIssuanceDisabled()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); var fresh=new ApplicationPaths(Path.Combine(db.Paths.RootDirectory,"Fresh")); new DatabaseInitializer(fresh).Initialize();
        var window=new MainWindow(fresh); await window.CurrentPageLoad; Assert.Contains("صدور تولیدی غیرفعال",window.Title); window.Close();
    });
    [Fact]
    public void OfficeBackupVerifyRestoreRequiresConfirmationAndNeverSwitchesLiveDatabase()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase(); var service=new BackupRecoveryService(new(db.Paths)); var allow=false; var prompts=0;
        var model=new BackupViewModel(service,text=>{prompts++; Assert.Contains("جداگانه",text);return allow;}); _=new BackupView(model);
        await model.InitializeAsync(); Assert.True(model.CanBackup); model.KeepLastText="۲"; Assert.True(model.HasUnsavedChanges); Assert.False(model.CanBackup);
        await model.SaveAsync(); Assert.False(model.IsError,model.Message); Assert.Equal(2,service.Options().KeepLast);
        await model.BackupAsync(); Assert.False(model.IsError,model.Message); Assert.True(Directory.Exists(model.SelectedBackup));
        await model.VerifyAsync(); Assert.False(model.IsError,model.Message);
        await model.RestoreAsync(); Assert.Empty(model.RestoredRoot); Assert.Equal(NotificationSeverity.Warning,model.FeedbackSeverity); Assert.Equal(1,prompts);
        allow=true; await model.RestoreAsync(); Assert.False(model.IsError,model.Message); Assert.NotEqual(db.Paths.RootDirectory,model.RestoredRoot);
        Assert.Contains("مشاهده",model.RestoreReport); Assert.Equal(7L,db.Scalar("PRAGMA user_version"));
        var restored=RestoreReview.OpenPaths(model.RestoredRoot); var window=new MainWindow(restored);
        Assert.Contains("صدور غیرفعال",window.Title); var navigation=(ListBox)window.FindName("Navigation");
        navigation.SelectedIndex=2; await window.CurrentPageLoad; Assert.IsType<InvoiceListViewModel>(window.ActiveEditor); window.Close();
    });
    [Fact]
    public void RestoredDraftPresentationCannotSaveIssueCancelOrSync()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(false); var draft=f.Invoices.SaveDraft(f.Draft());
        var service=new BackupRecoveryService(f.Connections,f.Files); var review=service.RestoreIsolated(service.Create().Directory); var paths=RestoreReview.OpenPaths(review.RootDirectory);
        var factory=new SqliteConnectionFactory(paths); var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(factory),new SqliteInvoiceStore(factory),draft.Id,readOnlyEnvironment:true);
        await model.InitializeAsync(); Assert.True(model.IsReadOnly); Assert.False(model.CanEdit); Assert.False(model.IssueCommand.CanExecute(null)); Assert.False(model.SaveDraftCommand.CanExecute(null)); Assert.False(model.CanCancel); Assert.False(model.CanSyncExcel);
    });
    [Fact]
    public void RestoredInvoiceShowsHistoricalExcelFailureWithoutEnablingRetry()=>WpfTest.Run(async()=>
    {
        using var f=new ExcelPilotFixture(); var invoice=f.Issue();
        using(var locked=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) f.Sync.Synchronize(invoice.Id);
        var service=new BackupRecoveryService(f.Connections,f.Files); var review=service.RestoreIsolated(service.Create().Directory); var paths=RestoreReview.OpenPaths(review.RootDirectory);
        var factory=new SqliteConnectionFactory(paths); var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(factory),new SqliteInvoiceStore(factory),invoice.Id,readOnlyEnvironment:true);
        await model.InitializeAsync(); Assert.True(model.HasExcelService); Assert.NotEmpty(model.ExcelSyncError); Assert.False(model.CanSyncExcel);
    });
}
