using System.Diagnostics;

namespace TandisInvoice.Infrastructure;

// Optional per-operation diagnostics. AsyncLocal keeps parallel exports/tests isolated.
public static class PerformanceTrace
{
    private static readonly AsyncLocal<Action<string,TimeSpan>?> Current=new();
    public static Action<string,TimeSpan>? Sink {get=>Current.Value;set=>Current.Value=value;}
    public static IDisposable Measure(string phase)=>new Measurement(phase,Sink);
    private sealed class Measurement(string phase,Action<string,TimeSpan>? sink) : IDisposable
    {
        private readonly Stopwatch _clock=Stopwatch.StartNew();
        public void Dispose() {if(sink is null)return; try {sink(phase,_clock.Elapsed);} catch(Exception error) {Trace.TraceWarning("Timing observer failed: {0}",error.Message);}}
    }
}
