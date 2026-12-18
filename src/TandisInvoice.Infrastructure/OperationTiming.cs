using System.Diagnostics;

namespace TandisInvoice.Infrastructure;

// Phase timings contain no invoice data or paths. Observers are only used by isolated diagnostics/tests.
internal sealed class OperationTiming(string operation,Action<string,TimeSpan>? observer) : IDisposable
{
    private readonly long _start=Stopwatch.GetTimestamp();
    private long _last=Stopwatch.GetTimestamp();
    internal void Mark(string phase)
    {
        var now=Stopwatch.GetTimestamp();var elapsed=Stopwatch.GetElapsedTime(_last,now);_last=now;
        Record(phase,elapsed);
    }
    internal void Record(string phase,TimeSpan elapsed)
    {Trace.WriteLine($"{operation}.{phase}: {elapsed.TotalMilliseconds:F1} ms");observer?.Invoke(phase,elapsed);}
    public void Dispose()
    {
        var total=Stopwatch.GetElapsedTime(_start);
        Trace.WriteLine($"{operation}.Total: {total.TotalMilliseconds:F1} ms");observer?.Invoke("Total",total);
    }
}
