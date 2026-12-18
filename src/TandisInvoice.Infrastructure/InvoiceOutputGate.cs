using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// Prevent a deliberate legacy export from publishing an obsolete revision concurrently with a correction.
internal static class InvoiceOutputGate
{
    internal static FileStream Acquire(ApplicationPaths paths)
    {
        try {return new FileStream(Path.Combine(paths.RootDirectory,"invoice-output.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException) {throw new DataValidationException("عملیات دیگری روی خروجی یا اصلاح فاکتور در حال اجراست؛ دوباره تلاش کنید.");}
    }
}
