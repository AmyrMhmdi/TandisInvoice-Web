using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

public sealed record InvoiceLifecycleArchive(string Action,string Actor,string Reason,string At,
    string BeforeJson,string AfterJson,string BeforeHash,string AfterHash,LifecycleBackupProof? Backup,
    string? ParentAfterJson,string? PreviousStatus,string? NewStatus)
{
    // Absent on legacy archives: never infer a customer/internal split from text.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PrintableNotesContract {get;init;}
}
public sealed record InvoiceLifecycleCommit(InvoicePersistenceDocument Before,InvoicePersistenceDocument After,
    InvoicePersistenceDocument? ParentAfter,InvoiceLifecycleArchive Archive);
public sealed class InvoiceLifecycleConflictException:Exception { }
public sealed class InvoiceLifecycleRequestConflictException:Exception { }
public interface IInvoiceLifecycleRepository
{
    bool Available{get;}
    string Blocker{get;}
    // Opt-in only after the separately reviewed routine-correction SQL contract is installed.
    bool AtomicCorrectionAvailable=>false;
    IDisposable AcquireCorrectionGate(long id)=>throw new InvalidOperationException("Atomic correction is unavailable.");
    T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> operation);
}
public interface IInvoiceLifecycleTransaction
{
    InvoicePersistenceDocument? Replay(Guid key,string actor,string payload);
    InvoicePersistenceDocument? Read(long id);
    CorrectionEligibility Eligibility(long id,DateOnly today);
    IReadOnlyDictionary<long,string> TaxStatuses(IReadOnlyList<long> ids,DateOnly today)
        =>ids.ToDictionary(id=>id,id=>Eligibility(id,today).TaxStatus);
    void VerifyArchive(long id);
    IReadOnlyList<InvoiceLifecycleArchive> History(long id);
    long AllocateDocumentId();
    void Commit(Guid key,string actor,string payload,InvoiceLifecycleCommit commit);
}
