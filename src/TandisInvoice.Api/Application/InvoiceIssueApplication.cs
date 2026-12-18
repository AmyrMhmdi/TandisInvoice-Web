using System.Globalization;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api.Application;

// Offline application contract only: no endpoint, DI registration or production adapter.
// Atomic must serialize ALL reads/writes below and commit identity, document, number
// counter and audit together; exceptions (including commit failure) roll back everything.
public interface IInvoiceIssueRepository
{
    T Atomic<T>(Func<IInvoiceIssueTransaction, T> operation);
}

public interface IInvoiceIssueTransaction
{
    void EnsureIssuingAuthorized();
    InvoiceDocument? Read(long id);
    // Include every numbered application document, including cancelled and legacy drafts.
    IReadOnlyList<InvoiceNumberReservation> ReadNumberedInvoices();
    // Canonical historical number keys, including cancelled historical invoices.
    IReadOnlySet<long> ReadHistoricalNumbers();
    long? NextInvoiceNumber { get; set; }
    bool CustomerExists(long id);
    // Same transaction: capture current seller and selected/default bank as WPF Issue does.
    // Missing company or an explicitly selected missing bank must throw.
    IssueSellerSnapshot CaptureSellerAndBank(long? selectedBankId);
    long AllocateDocumentId();
    void Write(InvoiceDocument document);
    void AppendAudit(InvoiceIssuedAudit audit);
}

public sealed record InvoiceNumberReservation(long Id, string Number);
public sealed record IssueSellerSnapshot(long? BankAccountId, string CompanySnapshotJson);
public sealed record InvoiceIssuedAudit(string Actor, DateTimeOffset At, InvoiceDocument Document)
{
    public string Action => "InvoiceIssued";
}

public sealed class InvoiceIssueApplication(IInvoiceIssueRepository repository)
{
    public InvoiceDocument Issue(InvoiceDocument proposal, string confirmedNumber, string actor, DateTimeOffset at)
        => CalculateIssue(proposal, confirmedNumber, actor, at, true);

    // Caller supplies a read-only repository. Number selection is exactly the issue path.
    public InvoiceDocument Preview(InvoiceDocument proposal, string actor, DateTimeOffset at)
        => CalculateIssue(proposal, "", actor, at, false);

    private InvoiceDocument CalculateIssue(InvoiceDocument proposal, string confirmedNumber, string actor, DateTimeOffset at, bool confirm)
    {
        var input = DraftSaveApplication.Detach(proposal);
        // Reuse Core identifier, date, financial and item validation; require only what
        // SqliteInvoiceStore.Validate(issuing: true) requires (no extra master-data rules).
        _ = MasterDataValidation.BuyerIdentifier(input.Customer.NationalIdentifier, input.Customer.PersonType);
        if (input.Id < 0 || input.Revision < 0 || input.Status != InvoiceStatus.Draft) throw Stale();
        if (input.ProposedInvoiceNumber is <= 0)
            throw new DataValidationException("شمارهٔ پیشنهادی فاکتور باید یک عدد صحیح مثبت باشد.");
        if (input.Customer.CustomerId is not { } customerId || customerId <= 0 || string.IsNullOrWhiteSpace(input.Customer.Name))
            throw new DataValidationException("پیش از صدور فاکتور، خریدار را انتخاب و نام او را وارد کنید.");
        if (input.Items.Count == 0) throw new DataValidationException("حداقل یک ردیف کالا برای صدور لازم است.");
        if (input.Items.Any(item => item.ProductId is null or <= 0))
            throw new DataValidationException("کالای هر ردیف را انتخاب کنید.");
        if (input.CompanySnapshotJson.Length > 0)
        {
            try { using var json = JsonDocument.Parse(input.CompanySnapshotJson); }
            catch (JsonException) { throw new DataValidationException("اطلاعات شرکت در فاکتور معتبر نیست."); }
        }
        var totals = InvoiceCalculator.Calculate(input);
        foreach (var item in input.Items)
            if (!string.IsNullOrWhiteSpace(item.Sstid)) _ = TaxSystemExport.Identifier(item.Sstid);
        return repository.Atomic(transaction =>
        {
            transaction.EnsureIssuingAuthorized();
            var existing = input.Id == 0 ? null : transaction.Read(input.Id);
            if (input.Id > 0 && (existing is null || existing.Status != InvoiceStatus.Draft || existing.Revision != input.Revision))
                throw Stale();
            if (existing is not null && input.ReplacesInvoiceId != existing.ReplacesInvoiceId)
                throw new DataValidationException("رابطهٔ فاکتور جایگزین قابل تغییر نیست.");
            if (existing is null && input.ReplacesInvoiceId is { } parent && transaction.Read(parent)?.Status != InvoiceStatus.Cancelled)
                throw new DataValidationException("فاکتور اصلی باید باطل‌شده باشد.");

            var numbered = transaction.ReadNumberedInvoices();
            var historical = transaction.ReadHistoricalNumbers();
            var next = transaction.NextInvoiceNumber;
            // Port of SQLite ResolveNumber/InvoiceNumbers; no database-specific logic here.
            if (next is null or <= 0)
                throw new DataValidationException("شمارهٔ فاکتور بعدی را در تنظیمات شرکت تعیین کنید.");
            if (numbered.Any(row => TryNumber(row.Number, out var used) && used >= next.Value))
                throw new DataValidationException("شمارهٔ فاکتور بعدی باید از تمام شماره‌های ثبت‌شده بیشتر باشد. تنظیمات شماره‌گذاری را اصلاح کنید.");

            var legacy = existing?.InvoiceNumber;
            long chosen;
            string number;
            var advanceTo = next.Value;
            if (legacy is not null)
            {
                if (!TryNumber(legacy, out chosen) || chosen <= 0)
                    throw new DataValidationException("شمارهٔ قدیمی پیش‌نویس معتبر نیست؛ بررسی سوابق لازم است.");
                number = legacy; // Preserve legacy digit spelling, not just its numeric value.
            }
            else
            {
                chosen = input.ProposedInvoiceNumber ?? next.Value;
                if (input.ProposedInvoiceNumber is null)
                    while (historical.Contains(chosen))
                    {
                        if (chosen == long.MaxValue) throw Exhausted();
                        chosen++;
                    }
                if (chosen == long.MaxValue) throw Exhausted();
                advanceTo = chosen < next.Value ? next.Value : chosen + 1;
                number = chosen.ToString(CultureInfo.InvariantCulture);
            }
            if (historical.Contains(chosen) || numbered.Any(row =>
                (legacy is null || row.Id != input.Id) && TryNumber(row.Number, out var used) && used == chosen))
                throw new DataValidationException("این شمارهٔ فاکتور قبلاً ثبت شده است؛ شمارهٔ دیگری انتخاب کنید.");
            if (confirm && number != confirmedNumber)
                throw new DataValidationException("شمارهٔ بعدی تغییر کرده است. مبلغ و شماره را دوباره بررسی و صدور را تأیید کنید.");
            if (!transaction.CustomerExists(customerId))
                throw new DataValidationException("خریدار انتخاب‌شده یافت نشد.");
            var seller = transaction.CaptureSellerAndBank(input.BankAccountId);
            var id = existing?.Id ?? transaction.AllocateDocumentId();
            if (id <= 0) throw new InvalidOperationException("Repository returned an invalid document identity.");
            long revision;
            // WPF persists the draft first (+1 for existing), then issues it (+1).
            try { revision = existing is null ? 1 : checked(existing.Revision + 2); }
            catch (OverflowException) { throw Stale(); }
            var issued = input with
            {
                Id = id, Revision = revision, Status = InvoiceStatus.Issued, InvoiceNumber = number,
                CompanySnapshotJson = seller.CompanySnapshotJson, BankAccountId = seller.BankAccountId, Totals = totals
            };
            transaction.Write(DraftSaveApplication.Detach(issued));
            transaction.AppendAudit(new(actor, at, DraftSaveApplication.Detach(issued)));
            if (advanceTo != next.Value) transaction.NextInvoiceNumber = advanceTo;
            return DraftSaveApplication.Detach(issued);
        });
    }

    private static bool TryNumber(string value, out long number) =>
        long.TryParse(PersianInput.NormalizeDigits(value), NumberStyles.None, CultureInfo.InvariantCulture, out number);
    private static DataValidationException Stale() => new("فاکتور تغییر کرده یا دیگر پیش‌نویس نیست. آن را از فهرست دوباره باز کنید.");
    private static DataValidationException Exhausted() => new("محدودهٔ شماره‌گذاری به پایان رسیده است.");
}
