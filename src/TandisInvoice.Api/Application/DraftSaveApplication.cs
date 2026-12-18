using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api.Application;

// No endpoint or production repository is registered. An adapter must serialize the
// callback and atomically commit document, draft identity and audit, or roll back all.
public interface IDraftSaveRepository
{
    T Atomic<T>(Func<IDraftSaveTransaction, T> operation);
}

public interface IDraftSaveTransaction
{
    InvoiceDocument? Read(long id);
    long AllocateDraftId(); // Document identity only; never an invoice number.
    void Write(InvoiceDocument document);
    void AppendAudit(DraftSavedAudit audit);
}

public sealed record DraftSavedAudit(string Actor, DateTimeOffset At, InvoiceDocument Document)
{
    public string Action => "DraftSaved";
}

public sealed class DraftSaveApplication(IDraftSaveRepository repository)
{
    public const string RevisionConflictMessage = "فاکتور تغییر کرده یا دیگر پیش‌نویس نیست. آن را از فهرست دوباره باز کنید.";
    public InvoiceDocument SaveDraft(InvoiceDocument proposal, string actor, DateTimeOffset at)
        => SavePreparedDraft(Prepare(proposal), actor, at);

    internal static InvoiceDocument Prepare(InvoiceDocument proposal)
    {
        var input = Detach(proposal);
        // Match SqliteInvoiceStore.Validate(issuing: false), using existing Core rules.
        _ = MasterDataValidation.BuyerIdentifier(input.Customer.NationalIdentifier, input.Customer.PersonType);
        if (input.Id < 0 || input.Revision < 0 || input.Status != InvoiceStatus.Draft) throw Stale();
        if (input.ProposedInvoiceNumber is <= 0)
            throw new DataValidationException("شمارهٔ پیشنهادی فاکتور باید یک عدد صحیح مثبت باشد.");
        if (input.CompanySnapshotJson.Length > 0)
        {
            try { using var json = JsonDocument.Parse(input.CompanySnapshotJson); }
            catch (JsonException) { throw new DataValidationException("اطلاعات شرکت در فاکتور معتبر نیست."); }
        }
        var totals = InvoiceCalculator.Calculate(input);
        foreach (var item in input.Items)
            if (!string.IsNullOrWhiteSpace(item.Sstid)) _ = TaxSystemExport.Identifier(item.Sstid);
        return input with { Totals = totals };
    }

    internal InvoiceDocument SavePreparedDraft(InvoiceDocument input, string actor, DateTimeOffset at)
    {
        return repository.Atomic(transaction =>
        {
            var existing = input.Id == 0 ? null : transaction.Read(input.Id);
            if (input.Id > 0 && (existing is null || existing.Status != InvoiceStatus.Draft || existing.Revision != input.Revision))
                throw Stale();
            if (existing is not null && input.ReplacesInvoiceId != existing.ReplacesInvoiceId)
                throw new DataValidationException("رابطهٔ فاکتور جایگزین قابل تغییر نیست.");
            if (existing is null && input.ReplacesInvoiceId is { } parent && transaction.Read(parent)?.Status != InvoiceStatus.Cancelled)
                throw new DataValidationException("فاکتور اصلی باید باطل‌شده باشد.");
            var id = existing?.Id ?? transaction.AllocateDraftId();
            if (id <= 0) throw new InvalidOperationException("Repository returned an invalid draft identity.");
            long revision;
            try { revision = existing is null ? 0 : checked(existing.Revision + 1); }
            catch (OverflowException) { throw Stale(); }
            var saved = input with
            {
                Id = id, Revision = revision, InvoiceNumber = existing?.InvoiceNumber,
                CompanySnapshotJson = input.CompanySnapshotJson.Length == 0 ? "{}" : input.CompanySnapshotJson,
                Totals = input.Totals
            };
            transaction.Write(Detach(saved));
            transaction.AppendAudit(new(actor, at, Detach(saved)));
            return Detach(saved);
        });
    }

    // Immutable records may be shared; detach mutable snapshots/rows and containers.
    public static InvoiceDocument Detach(InvoiceDocument document) => document with
    {
        Customer = document.Customer with { },
        Items = document.Items.Select(item => item with { }).ToArray(),
        Replacements = document.Replacements.ToArray()
    };

    private static DataValidationException Stale() => new(RevisionConflictMessage);
}
