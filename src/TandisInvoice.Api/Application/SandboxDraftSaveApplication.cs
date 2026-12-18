using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

public sealed class SandboxDraftSaveApplication(IIdempotentSandboxDraftStorage storage)
{
    // Canonical typed request, BEFORE Core recalculates totals/assigns identity.
    // Replaying an old update returns its ORIGINAL response, not today's revision.
    public InvoiceDocument SaveDraft(Guid requestId, InvoiceDocument proposal, string actor, DateTimeOffset at)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("A nonempty request key is required.");
        var raw = DraftSaveApplication.Detach(proposal);
        var requestJson = DraftStorageJson.Encode(raw);
        var prepared = DraftSaveApplication.Prepare(raw); // Existing Core validation/calculation, once, before SQL.
        return storage.SaveOnce(requestId, actor, requestJson, transaction =>
            new DraftSaveApplication(new BoundRepository(transaction)).SavePreparedDraft(prepared, actor, at));
    }

    private sealed class BoundRepository(ISandboxDraftTransaction transaction) : IDraftSaveRepository
    {
        public T Atomic<T>(Func<IDraftSaveTransaction, T> operation) => SandboxDraftRepository.Execute(transaction, operation);
    }
}
