using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

// Null means create; zero is deliberately not an editable historical identity.
// Actor is absent from this client-facing value and supplied separately by the server.
public sealed record BankSaveRequest(long? Id, long Revision, string BankName,
    string IBAN, string CardNumber, string Information, bool IsDefault);

public interface ISandboxBankStore
{
    Task<CompanyBankAccount> SaveAsync(BankSaveRequest normalized, string actor,
        CancellationToken cancellationToken = default);
}

public sealed class BankRevisionConflictException() : Exception("حساب تغییر کرده است؛ دوباره بارگذاری کنید.");
