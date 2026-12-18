namespace TandisInvoice.Core.Invoicing;

public enum SaleType { Cash, Credit }

public sealed record CustomerSnapshot
{
    public long? CustomerId { get; set; }
    public string Name { get; set; } = "";
    public string PersonType { get; set; } = "";
    public string NationalIdentifier { get; set; } = "";
    public string EconomicNumber { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string Province { get; set; } = "";
    public string County { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public string Phone { get; set; } = "";

    public static CustomerSnapshot From(Customer value) => new()
    {
        CustomerId = value.Id, Name = value.Name, PersonType = value.PersonType, NationalIdentifier = value.NationalIdentifier,
        EconomicNumber = value.EconomicNumber, PostalCode = value.PostalCode, Province = value.Province,
        County = value.County, City = value.City, Address = value.Address, Phone = value.Phone
    };
}

public sealed record InvoiceLine
{
    public long? ProductId { get; set; }
    public string ProductName { get; set; } = "";
    public string ProductCode { get; set; } = "";
    public string Sstid { get; set; } = "";
    public string Unit { get; set; } = "";
    public long QuantityMicros { get; set; } = 1_000_000;
    public long UnitPriceRials { get; set; }
    public long DiscountRials { get; set; }
    public LineAmounts? StoredAmounts { get; set; }
}

public sealed record InvoiceDocument
{
    public long? BankAccountId {get;set;}
    public bool RequiresRevisedOutput {get;set;}
    public ExcelSyncInfo? ExcelSync { get; set; }
    public long Id { get; set; }
    public long Revision { get; set; }
    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;
    public string? InvoiceNumber { get; set; }
    public long? ProposedInvoiceNumber { get; set; }
    public string? CancelledAt { get; set; }
    public string CancellationReason { get; set; } = "";
    public string CancelledBy { get; set; } = "";
    public long? ReplacesInvoiceId { get; set; }
    public InvoiceReference? ReplacesInvoice { get; set; }
    public IReadOnlyList<InvoiceReference> Replacements { get; set; } = [];
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public CustomerSnapshot Customer { get; set; } = new();
    public string CompanySnapshotJson { get; set; } = "{}";
    public int TaxBasisPoints { get; set; }
    public string ContractNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public SaleType SaleType { get; set; }
    public string Notes { get; set; } = "";
    public IReadOnlyList<InvoiceLine> Items { get; set; } = [];
    public InvoiceTotals Totals { get; set; } = InvoiceTotals.Zero;
}

public sealed record InvoiceListEntry(long Id, InvoiceStatus Status, string? InvoiceNumber, DateOnly Date, string CustomerName, long TotalRials)
{
    public bool RequiresRevisedOutput {get;init;}
    public ExcelSyncInfo? ExcelSync { get; init; }
    public string ExcelSyncLabel => RequiresRevisedOutput ? "اصلاح‌شده؛ نیاز به خروجی جدید" : ExcelSync?.Label ?? (Status == InvoiceStatus.Draft ? "—" : "ثبت‌شده در برنامه");
    public string StatusLabel => Status switch { InvoiceStatus.Draft => "پیش‌نویس", InvoiceStatus.Issued => "صادرشده", _ => "باطل‌شده" };
    public string NumberLabel => InvoiceNumber ?? "پیش‌نویس";
    public string DateLabel => InvoiceDates.ToPersian(Date);
    public string TotalLabel => PersianInput.FormatRials(TotalRials);
}

public sealed record IssuePreview(string InvoiceNumber, string CustomerName, long TotalRials);
public sealed record InvoiceReference(long Id, string? InvoiceNumber, InvoiceStatus Status)
{
    public string Label => InvoiceNumber is null ? $"پیش‌نویس #{Id}" : $"فاکتور شمارهٔ {InvoiceNumber}";
    public string DisplayLabel => Label + " — " + (Status == InvoiceStatus.Draft ? "پیش‌نویس" : Status == InvoiceStatus.Issued ? "صادرشده" : "باطل‌شده");
}

public interface IInvoiceStore
{
    IReadOnlyList<InvoiceListEntry> List();
    InvoiceDocument Get(long id);
    InvoiceDocument SaveDraft(InvoiceDocument document);
    string CheckNumber(InvoiceDocument document);
    IssuePreview PreviewIssue(InvoiceDocument document);
    InvoiceDocument Issue(InvoiceDocument document, string confirmedNumber);
    InvoiceDocument Cancel(long id, long revision, string reason);
    InvoiceDocument CreateReplacement(long cancelledInvoiceId);
}
