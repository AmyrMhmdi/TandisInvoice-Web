using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

// Bridge existing application contract to Infrastructure; SQL stays out of API.
public sealed class SandboxDraftRepository(ISandboxDraftStorage storage) : IDraftSaveRepository
{
    public T Atomic<T>(Func<IDraftSaveTransaction, T> operation) =>
        storage.Atomic(transaction => Execute(transaction, operation));

    internal static T Execute<T>(ISandboxDraftTransaction transaction, Func<IDraftSaveTransaction, T> operation) =>
        operation(new Bridge(transaction));

    private sealed class Bridge(ISandboxDraftTransaction transaction) : IDraftSaveTransaction
    {
        public InvoiceDocument? Read(long id) => transaction.Read(id)?.Document;
        public long AllocateDraftId() => transaction.AllocateId();
        public void Write(InvoiceDocument document) => transaction.Write(document);
        public void AppendAudit(DraftSavedAudit audit) => transaction.Audit(audit.Actor, audit.At, audit.Document);
    }
}
