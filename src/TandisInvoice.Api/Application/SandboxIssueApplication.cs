using System.Text.Json.Nodes;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

public sealed record SavedIssueRequest(long Id, long Revision, string ConfirmedNumber);
public sealed class SandboxIssueApplication(ISandboxIssueStorage storage)
{
    public InvoiceDocument Preview(long id, long revision, string actor) => Execute(null, new(id, revision, ""), actor, DateTimeOffset.UtcNow);
    public InvoiceDocument PreviewProposal(InvoiceDocument proposal,string actor,DateTimeOffset at)
    {
        InvoiceLifecycleRules.RequireShape(proposal);
        var prepared=DraftSaveApplication.Prepare(proposal);
        return storage.Atomic(session=>new InvoiceIssueApplication(new Repository(session,
            session.Context(prepared.Customer.CustomerId??0,prepared.BankAccountId),actor,previewOnly:true)).Preview(prepared,actor,at));
    }
    internal InvoiceDocument IssueWithRequest(Guid key,SavedIssueRequest request,string actor,DateTimeOffset at,string canonical)
        =>Execute(key,request,actor,at,canonical);
    public InvoiceDocument Issue(Guid key, SavedIssueRequest request, string actor, DateTimeOffset at)
    {
        if (key == Guid.Empty || string.IsNullOrWhiteSpace(request.ConfirmedNumber)) throw new DataValidationException("تأیید شمارهٔ فاکتور الزامی است.");
        return Execute(key, request, actor, at);
    }
    public InvoiceDocument Reconstruct(Guid key,SavedIssueRequest request,string actor,DateTimeOffset at,string canonical)=>Execute(key,request,actor,at,canonical);
    private InvoiceDocument Execute(Guid? key, SavedIssueRequest request, string actor, DateTimeOffset at,string? canonicalOverride=null)
    {
        if (request.Id <= 0 || request.Revision < 0 || string.IsNullOrWhiteSpace(actor)) throw new DataValidationException("شناسه، نسخه و هویت معتبر لازم است.");
        var canonical = canonicalOverride??DraftStorageJson.Encode(new { Operation = "Issue", request.Id, request.Revision, request.ConfirmedNumber });
        return storage.Atomic(session =>
        {
            if (key is { } replayKey && session.Replay(replayKey, actor, canonical) is { } replay) return replay;
            var before = session.Read(request.Id) ?? throw new DataValidationException("پیش‌نویس یافت نشد.");
            if (before.Status != InvoiceStatus.Draft || before.Revision != request.Revision)
                throw new DataValidationException(DraftSaveApplication.RevisionConflictMessage);
            var context = session.Context(before.Customer.CustomerId ?? 0, before.BankAccountId);
            var adapter = new Repository(session, context, actor);
            var application = new InvoiceIssueApplication(adapter);
            var issued = key is null ? application.Preview(before, actor, at)
                : application.Issue(before, request.ConfirmedNumber, actor, at);
            // V1 PersistDraft writes freshly calculated per-line amounts and a
            // normalized SSTID before the status transition. Freeze those values
            // into BOTH the persisted response and the eventual reopen result.
            issued = issued with { Items = issued.Items.Select(line => line with
            {
                Sstid = string.IsNullOrWhiteSpace(line.Sstid) ? "" : TaxSystemExport.Identifier(line.Sstid),
                StoredAmounts = InvoiceCalculator.Calculate(line, issued.TaxBasisPoints)
            }).ToArray() };
            if (key is { } writeKey) session.Commit(writeKey, actor, canonical, before, issued, context.Next, adapter.NextInvoiceNumber, at);
            return issued;
        });
    }
    private sealed class Repository(ISandboxIssueSession session, SandboxIssueContext context, string actor,bool previewOnly=false)
        : IInvoiceIssueRepository, IInvoiceIssueTransaction
    {
        public long? NextInvoiceNumber { get; set; } = context.Next;
        public T Atomic<T>(Func<IInvoiceIssueTransaction,T> operation) => operation(this);
        public void EnsureIssuingAuthorized() { if (string.IsNullOrWhiteSpace(actor)) throw new UnauthorizedAccessException(); }
        public InvoiceDocument? Read(long id) => session.Read(id);
        public IReadOnlyList<InvoiceNumberReservation> ReadNumberedInvoices() => context.Numbered.Select(n => new InvoiceNumberReservation(n.Id,n.Number)).ToArray();
        public IReadOnlySet<long> ReadHistoricalNumbers() => context.Historical.Select(n => n.Number).ToHashSet();
        public bool CustomerExists(long id) => context.CustomerExists;
        public IssueSellerSnapshot CaptureSellerAndBank(long? selected)
        {
            if (string.IsNullOrEmpty(context.CompanyJson)) throw new DataValidationException("تنظیمات شرکت یافت نشد.");
            if (selected is not null && context.Bank?.Id != selected) throw new DataValidationException("حساب انتخاب‌شده موجود نیست؛ صدور انجام نشد.");
            var snapshot=context.CompanyJson;
            if(context.Bank is { } bank)
            {
                // Shared issue/reconstruction capture; preserve all other saved seller fields.
                var company=JsonNode.Parse(snapshot) as JsonObject??throw new DataValidationException("snapshot فروشنده معتبر نیست.");
                company[nameof(CompanySettings.BankName)]=bank.BankName;
                company[nameof(CompanySettings.IBAN)]=bank.IBAN;
                company[nameof(CompanySettings.CardNumber)]=bank.CardNumber;
                company[nameof(CompanySettings.BankInformation)]=bank.Information;
                snapshot=company.ToJsonString();
            }
            return new(context.Bank?.Id,InvoicePrintFormat.StampNewIssue(snapshot));
        }
        // Core preview requires a positive internal placeholder, never allocated/persisted/exposed as an invoice number.
        public long AllocateDocumentId() => previewOnly?1:throw new InvalidOperationException("Only saved drafts may issue.");
        public void Write(InvoiceDocument document) { }
        public void AppendAudit(InvoiceIssuedAudit audit) { }
    }
}
