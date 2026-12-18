namespace TandisInvoice.Infrastructure.Backup;
// One streaming operation owns this timer. No total-duration deadline, buffer growth or background task.
internal sealed class RestoreUploadInactivity:IDisposable
{
    internal static readonly TimeSpan Window=TimeSpan.FromMinutes(2);
    internal const int MeaningfulBytes=65536;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource idle,linked;
    private long lastProgress,bytesSinceRenewal;
    internal CancellationToken Token{get;}
    internal RestoreUploadInactivity(CancellationToken cancellation,TimeProvider? timeProvider=null)
    {
        clock=timeProvider??TimeProvider.System;lastProgress=clock.GetTimestamp();
        idle=new CancellationTokenSource(Window,clock);
        linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,idle.Token);Token=linked.Token;
    }
    internal void Progress(int bytes)
    {
        Token.ThrowIfCancellationRequested();
        if(bytes<0)throw new ArgumentOutOfRangeException(nameof(bytes));
        if(bytes==0)return; // EOF, polling and headers cannot renew the window.
        if(clock.GetElapsedTime(lastProgress)>=Window)
        {
            // A delayed timer callback must not let late/trickle progress revive an expired window.
            idle.Cancel();Token.ThrowIfCancellationRequested();
        }
        bytesSinceRenewal=checked(bytesSinceRenewal+bytes);
        if(bytesSinceRenewal<MeaningfulBytes)return;
        idle.CancelAfter(Window);lastProgress=clock.GetTimestamp();bytesSinceRenewal=0;
        Token.ThrowIfCancellationRequested();
    }
    public void Dispose(){linked.Dispose();idle.Dispose();}
}
