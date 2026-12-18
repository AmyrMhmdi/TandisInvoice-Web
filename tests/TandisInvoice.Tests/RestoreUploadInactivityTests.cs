using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class RestoreUploadInactivityTests
{
    [Fact] public void MeaningfulProgressAllowsUploadsBeyondTwoMinutesTotal()
    {
        var clock=new Clock();using var upload=new RestoreUploadInactivity(default,clock);
        for(var n=0;n<10;n++){clock.Advance(TimeSpan.FromSeconds(100));upload.Progress(RestoreUploadInactivity.MeaningfulBytes);Assert.False(upload.Token.IsCancellationRequested);}
        Assert.True(clock.GetTimestamp()>TimeSpan.FromMinutes(2).Ticks);
    }
    [Fact] public void StalledUploadExpiresAtTheBoundedWindow()
    {
        var clock=new Clock();using var upload=new RestoreUploadInactivity(default,clock);
        clock.Advance(TimeSpan.FromSeconds(119));Assert.False(upload.Token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(1));Assert.True(upload.Token.IsCancellationRequested);
        Assert.ThrowsAny<OperationCanceledException>(()=>upload.Progress(65536));
    }
    [Fact] public void TrickleAndZeroProgressDoNotKeepTheResourceOccupied()
    {
        var clock=new Clock();using var upload=new RestoreUploadInactivity(default,clock);
        for(var n=0;n<3;n++){clock.Advance(TimeSpan.FromSeconds(30));upload.Progress(1);upload.Progress(0);}
        clock.Advance(TimeSpan.FromSeconds(30));Assert.True(upload.Token.IsCancellationRequested);
    }
    [Fact] public void PartialReadsAccumulateOnlyUntilMeaningfulProgress()
    {
        var clock=new Clock();using var upload=new RestoreUploadInactivity(default,clock);
        clock.Advance(TimeSpan.FromSeconds(50));upload.Progress(32768);
        clock.Advance(TimeSpan.FromSeconds(50));upload.Progress(32768);
        clock.Advance(TimeSpan.FromSeconds(119));Assert.False(upload.Token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(1));Assert.True(upload.Token.IsCancellationRequested);
    }
    [Fact] public void LateProgressCannotReviveAnExpiredWindowWhenTimerDispatchIsDelayed()
    {
        var clock=new Clock();using var upload=new RestoreUploadInactivity(default,clock);
        clock.JumpWithoutDispatch(TimeSpan.FromMinutes(2));
        Assert.ThrowsAny<OperationCanceledException>(()=>upload.Progress(65536));Assert.True(upload.Token.IsCancellationRequested);
    }
    [Fact] public void RequestCancellationIsIndependentAndCannotBeRenewed()
    {
        var clock=new Clock();using var request=new CancellationTokenSource();using var upload=new RestoreUploadInactivity(request.Token,clock);
        upload.Progress(65536);request.Cancel();Assert.True(upload.Token.IsCancellationRequested);
        Assert.ThrowsAny<OperationCanceledException>(()=>upload.Progress(65536));
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task OutstandingIoIsCancelledWithoutARealWait(bool requestAbort)
    {
        var clock=new Clock();using var request=new CancellationTokenSource();using var upload=new RestoreUploadInactivity(request.Token,clock);
        var outstanding=Task.Delay(Timeout.Infinite,upload.Token);
        if(requestAbort)request.Cancel();else clock.Advance(RestoreUploadInactivity.Window);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>outstanding);
    }
    [Fact] public void DisposalRetiresTimersAndInvalidProgressDoesNotRenewThem()
    {
        var clock=new Clock();var upload=new RestoreUploadInactivity(default,clock);
        Assert.Throws<ArgumentOutOfRangeException>(()=>upload.Progress(-1));
        upload.Dispose();Assert.Equal(0,clock.ActiveTimers);clock.Advance(TimeSpan.FromHours(1));
    }
    private sealed class Clock:TimeProvider
    {
        private long ticks;private readonly List<ManualTimer> timers=[];
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>ticks;
        public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UnixEpoch.AddTicks(ticks);
        public int ActiveTimers=>timers.Count(t=>!t.Disposed&&t.Due!=long.MaxValue);
        public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period)
        {var timer=new ManualTimer(this,callback,state);timers.Add(timer);timer.Change(dueTime,period);return timer;}
        public void JumpWithoutDispatch(TimeSpan elapsed)=>ticks=checked(ticks+elapsed.Ticks);
        public void Advance(TimeSpan elapsed)
        {
            var target=checked(ticks+elapsed.Ticks);
            while(true)
            {
                var next=timers.Where(t=>!t.Disposed&&t.Due<=target).OrderBy(t=>t.Due).FirstOrDefault();
                if(next is null)break;ticks=next.Due;next.Due=long.MaxValue;next.Callback(next.State);
            }
            ticks=target;
        }
        private sealed class ManualTimer(Clock clock,TimerCallback callback,object? state):ITimer
        {
            public readonly TimerCallback Callback=callback;public readonly object? State=state;
            public long Due=long.MaxValue;public bool Disposed;
            public bool Change(TimeSpan dueTime,TimeSpan period)
            {
                if(Disposed)return false;
                Assert.Equal(Timeout.InfiniteTimeSpan,period);
                Due=dueTime==Timeout.InfiniteTimeSpan?long.MaxValue:checked(clock.ticks+dueTime.Ticks);return true;
            }
            public void Dispose(){Disposed=true;Due=long.MaxValue;}
            public ValueTask DisposeAsync(){Dispose();return ValueTask.CompletedTask;}
        }
    }
}
