using System.ComponentModel;

// Owns only the heartbeat timer, never SQL work or the operator lease.
internal sealed class WorkerHeartbeat : IDisposable
{
    private readonly object gate=new();
    private readonly Timer timer;
    private readonly Func<bool> hostAlive;
    private readonly Action normal, import, cancel;
    private readonly TextWriter diagnostics;
    private Exception? failure;
    private bool ending;
    internal WorkerHeartbeat(Func<bool> hostAlive,Action normal,Action import,Action cancel,TextWriter diagnostics)
    {
        this.hostAlive=hostAlive;this.normal=normal;this.import=import;this.cancel=cancel;this.diagnostics=diagnostics;
        timer=new Timer(_=>Tick(),null,Timeout.Infinite,Timeout.Infinite);
    }
    internal void Start()=>timer.Change(2000,2000);
    internal void Tick()
    {
        if(!Monitor.TryEnter(gate))return;
        var stage="host-validation";
        try
        {
            if(ending)return;
            if(!hostAlive()){ending=true;Report("normal-host-shutdown");cancel();return;}
            stage="normal-heartbeat";normal();
            stage="import-heartbeat";import();
        }
        catch(Exception e)
        {
            failure=e;ending=true;
            Report("unexpected-heartbeat-failure stage="+stage);
            for(Exception? current=e;current is not null;current=current.InnerException)
                Report($"type={current.GetType().FullName} hresult=0x{current.HResult:X8}"+(current is Win32Exception native?$" native={native.NativeErrorCode}":""));
            cancel();
        }
        finally{Monitor.Exit(gate);}
    }
    private void Report(string value){try{diagnostics.WriteLine("Managed worker: "+value);diagnostics.Flush();}catch{ /* Reporting must not prevent cancellation/join. */ }}
    internal void MaintenanceHandoff()=>Report("maintenance-handoff");
    public void Dispose()
    {
        timer.DisposeAsync().AsTask().GetAwaiter().GetResult();
        lock(gate){ending=true;}
    }
    internal void ThrowIfFailed()
    {
        if(failure is not null)throw new InvalidOperationException("Heartbeat publication failed; worker stopped accepting work. See sanitized stage diagnostics.",failure);
    }
}
