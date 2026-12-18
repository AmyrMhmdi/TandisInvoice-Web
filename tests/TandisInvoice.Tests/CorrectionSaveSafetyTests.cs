using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class CorrectionSaveSafetyTests
{
    [Fact]
    public void RepeatedSubmissionsAreIgnoredAndDispatcherRemainsResponsiveDuringBackup()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var backups=f.Backups;var corrections=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,backups);
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var release=new ManualResetEventSlim();
        var uiThread=Environment.CurrentManagedThreadId;var workerThread=uiThread;var confirmations=0;
        backups.Checkpoint=phase=>
        {
            if(phase!="Database")return;workerThread=Environment.CurrentManagedThreadId;ready.TrySetResult();
            if(!release.Wait(TimeSpan.FromSeconds(15)))throw new TimeoutException("Test did not release backup.");
        };
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,
            corrections:corrections,confirmCorrection:_=>{confirmations++;return true;});
        await model.InitializeAsync();model.BeginCorrectionCommand.Execute(null);model.Notes="Saved once";model.CorrectionReason="Requested change";
        var save=model.CommitCorrectionAsync();
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));Assert.True(model.IsBusy);Assert.False(model.CanCommitCorrection);
            Assert.False(model.CommitCorrectionCommand.CanExecute(null));Assert.False(model.CanEdit);Assert.NotEqual(uiThread,workerThread);
            for(var i=0;i<5;i++){model.CommitCorrectionCommand.Execute(null);await model.CommitCorrectionAsync();}
            var heartbeat=false;await Dispatcher.CurrentDispatcher.InvokeAsync(()=>heartbeat=true,DispatcherPriority.Background);
            Assert.True(heartbeat);Assert.Contains("پشتیبان",model.BusyMessage);Assert.Equal(1,confirmations);
        }
        finally {release.Set();await save;}
        Assert.False(model.IsError,model.Message);Assert.False(model.IsBusy);Assert.False(model.IsCorrecting);
        Assert.Single(corrections.History(f.Original.Id));Assert.Equal("Saved once",f.Invoices.Get(f.Original.Id).Notes);
    });

    [Theory]
    [InlineData("Database")][InlineData("Verified")][InlineData("SnapshotSaved")]
    public void InterruptedSavePreservesOriginalAndAllowsOneExplicitRetry(string boundary)=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var backups=f.Backups;var corrections=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,backups);
        backups.Checkpoint=phase=>{if(phase==boundary)throw new IOException("Isolated interruption");};
        corrections.Checkpoint=phase=>{if(phase==boundary)throw new IOException("Isolated interruption");};
        var before=JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id));
        var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,f.Original.Id,corrections:corrections,confirmCorrection:_=>true);
        await model.InitializeAsync();model.BeginCorrectionCommand.Execute(null);model.Notes="Retry this change";model.CorrectionReason="Isolated retry";
        await model.CommitCorrectionAsync();Assert.True(model.IsError);Assert.False(model.IsBusy);Assert.True(model.CanCommitCorrection);
        Assert.Equal("Retry this change",model.Notes);Assert.Equal(before,JsonSerializer.Serialize(f.Invoices.Get(f.Original.Id)));
        Assert.Empty(corrections.History(f.Original.Id));Assert.Equal(101L,f.Sql("SELECT NextInvoiceNumber FROM CompanySettings"));
        backups.Checkpoint=null;corrections.Checkpoint=null;await model.CommitCorrectionAsync();
        Assert.False(model.IsError,model.Message);Assert.Single(corrections.History(f.Original.Id));
        Assert.Equal("100",f.Invoices.Get(f.Original.Id).InvoiceNumber);
    });
}
