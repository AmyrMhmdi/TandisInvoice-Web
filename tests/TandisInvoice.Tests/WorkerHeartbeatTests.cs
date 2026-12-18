using System.ComponentModel;

public sealed class WorkerHeartbeatTests
{
    [Fact]
    public async Task OverlapIsSkippedAndDisposeJoinsBeforeLeaseRelease()
    {
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var calls=0;
        using var heartbeat=new WorkerHeartbeat(()=>true,()=>{Interlocked.Increment(ref calls);entered.Set();Assert.True(release.Wait(5000));},()=>{},()=>{},TextWriter.Null);
        var callback=Task.Run(heartbeat.Tick);
        Assert.True(entered.Wait(5000));heartbeat.Tick();Assert.Equal(1,calls);
        var leaseReleased=false;
        var shutdown=Task.Run(()=>{heartbeat.Dispose();leaseReleased=true;});
        try{await Task.Delay(50);Assert.False(leaseReleased);}finally{release.Set();}
        await Task.WhenAll(callback,shutdown);Assert.True(leaseReleased);
        heartbeat.Tick();Assert.Equal(1,calls);
    }
    [Theory]
    [InlineData("host-validation")]
    [InlineData("normal-heartbeat")]
    [InlineData("import-heartbeat")]
    public void FailureIsSanitizedAndCannotSucceed(string stage)
    {
        var log=new StringWriter();var cancelled=false;
        void Fail()=>throw new IOException("sensitive-payload",new Win32Exception(32,"private-path"));
        using var heartbeat=new WorkerHeartbeat(()=>{if(stage=="host-validation")Fail();return true;},()=>{if(stage=="normal-heartbeat")Fail();},()=>{if(stage=="import-heartbeat")Fail();},()=>cancelled=true,log);
        heartbeat.Tick();heartbeat.Dispose();Assert.True(cancelled);
        Assert.Throws<InvalidOperationException>(heartbeat.ThrowIfFailed);
        Assert.Contains(stage,log.ToString());Assert.Contains("native=32",log.ToString());Assert.Contains("hresult=",log.ToString());
        Assert.DoesNotContain("sensitive-payload",log.ToString());Assert.DoesNotContain("private-path",log.ToString());
    }
    [Fact]
    public void NormalShutdownIsSuccessfulWithoutPublication()
    {
        var log=new StringWriter();var cancelled=false;
        using var heartbeat=new WorkerHeartbeat(()=>false,()=>throw new Exception(),()=>throw new Exception(),()=>cancelled=true,log);
        heartbeat.Tick();heartbeat.Dispose();heartbeat.ThrowIfFailed();Assert.True(cancelled);Assert.Contains("normal-host-shutdown",log.ToString());
    }
    [Fact]
    public void MaintenanceHandoffStopsPublications()
    {
        var log=new StringWriter();var calls=0;
        using var heartbeat=new WorkerHeartbeat(()=>true,()=>calls++,()=>{},()=>{},log);
        heartbeat.Tick();heartbeat.Dispose();heartbeat.ThrowIfFailed();heartbeat.MaintenanceHandoff();heartbeat.Tick();Assert.Equal(1,calls);Assert.Contains("maintenance-handoff",log.ToString());
    }
    [Fact]
    public async Task FailureDoesNotCancelInFlightOperation()
    {
        using var admission=new CancellationTokenSource();using var finish=new ManualResetEventSlim();
        var operation=Task.Run(()=>{Assert.True(finish.Wait(5000));return 42;});
        using var heartbeat=new WorkerHeartbeat(()=>true,()=>throw new IOException(),()=>{},()=>admission.Cancel(),TextWriter.Null);
        heartbeat.Tick();Assert.True(admission.IsCancellationRequested);Assert.False(operation.IsCompleted);
        finish.Set();Assert.Equal(42,await operation);heartbeat.Dispose();Assert.Throws<InvalidOperationException>(heartbeat.ThrowIfFailed);
    }
}
