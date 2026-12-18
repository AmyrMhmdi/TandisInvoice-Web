using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

// DB-independent transport rows, not a schema or persistence implementation.
// Required members avoid silently inventing values when a future adapter reads columns.
public sealed record InvoiceRow
{
    public required long Id { get; init; }
    public required long Revision { get; init; }
    public required int ItemCount { get; init; }
    public required int ReplacementCount { get; init; }
    public required string Status { get; init; }
    public required string? InvoiceNumber { get; init; }
    public required long? ProposedInvoiceNumber { get; init; }
    public required long? BankAccountId { get; init; }
    public required bool RequiresRevisedOutput { get; init; }
    public required string? ExcelState { get; init; }
    public required string? ExcelError { get; init; }
    public required string? ExcelWorkbookPath { get; init; }
    public required string? ExcelUpdatedAt { get; init; }
    public required bool? ExcelNeedsRecovery { get; init; }
    public required string? CancelledAt { get; init; }
    public required string CancellationReason { get; init; }
    public required string CancelledBy { get; init; }
    public required long? ReplacesInvoiceId { get; init; }
    public required long? ParentReferenceId { get; init; }
    public required string? ParentReferenceNumber { get; init; }
    public required string? ParentReferenceStatus { get; init; }
    public required DateOnly Date { get; init; }
    public required long? CustomerId { get; init; }
    public required string CustomerName { get; init; }
    public required string CustomerPersonType { get; init; }
    public required string CustomerNationalIdentifier { get; init; }
    public required string CustomerEconomicNumber { get; init; }
    public required string CustomerPostalCode { get; init; }
    public required string CustomerProvince { get; init; }
    public required string CustomerCounty { get; init; }
    public required string CustomerCity { get; init; }
    public required string CustomerAddress { get; init; }
    public required string CustomerPhone { get; init; }
    public required string CompanySnapshotJson { get; init; }
    public required int TaxBasisPoints { get; init; }
    public required string ContractNumber { get; init; }
    public required string Description { get; init; }
    public required string SaleType { get; init; }
    public required string Notes { get; init; }
    public required long Gross { get; init; }
    public required long Discount { get; init; }
    public required long Net { get; init; }
    public required long Tax { get; init; }
    public required long Final { get; init; }
}

// InvoiceLine has no item identity: do not invent an Id. Position is explicit.
public sealed record InvoiceItemRow(long InvoiceId, int LineNumber, long? ProductId,
    string ProductName, string ProductCode, string Sstid, string Unit,
    long QuantityMicros, long UnitPriceRials, long DiscountRials,
    long? StoredGross, long? StoredDiscount, long? StoredNet, long? StoredTax, long? StoredFinal);

// Relationship display snapshots are separate from the authoritative ReplacesInvoiceId.
public sealed record InvoiceReplacementRow(long InvoiceId, int Position, long RelatedInvoiceId,
    string? InvoiceNumber, string Status);

public sealed record InvoiceRelationalRows(InvoiceRow Invoice, IReadOnlyList<InvoiceItemRow> Items,
    IReadOnlyList<InvoiceReplacementRow> Replacements);

public static class InvoiceRowMapper
{
    public static InvoiceRelationalRows ToRows(InvoiceDocument document)
    {
        var c = document.Customer;
        var t = document.Totals;
        var row = new InvoiceRow
        {
            Id = document.Id, Revision = document.Revision, Status = Name(document.Status),
            ItemCount = document.Items.Count, ReplacementCount = document.Replacements.Count,
            InvoiceNumber = document.InvoiceNumber, ProposedInvoiceNumber = document.ProposedInvoiceNumber,
            BankAccountId = document.BankAccountId, RequiresRevisedOutput = document.RequiresRevisedOutput,
            ExcelState = document.ExcelSync is { } sync ? Name(sync.State) : null,
            ExcelError = document.ExcelSync?.Error, ExcelWorkbookPath = document.ExcelSync?.WorkbookPath,
            ExcelUpdatedAt = document.ExcelSync?.UpdatedAt, ExcelNeedsRecovery = document.ExcelSync?.NeedsRecovery,
            CancelledAt = document.CancelledAt, CancellationReason = document.CancellationReason, CancelledBy = document.CancelledBy,
            ReplacesInvoiceId = document.ReplacesInvoiceId, ParentReferenceId = document.ReplacesInvoice?.Id,
            ParentReferenceNumber = document.ReplacesInvoice?.InvoiceNumber,
            ParentReferenceStatus = document.ReplacesInvoice is { } parent ? Name(parent.Status) : null,
            Date = document.Date, CustomerId = c.CustomerId, CustomerName = c.Name, CustomerPersonType = c.PersonType,
            CustomerNationalIdentifier = c.NationalIdentifier, CustomerEconomicNumber = c.EconomicNumber,
            CustomerPostalCode = c.PostalCode, CustomerProvince = c.Province, CustomerCounty = c.County,
            CustomerCity = c.City, CustomerAddress = c.Address, CustomerPhone = c.Phone,
            CompanySnapshotJson = document.CompanySnapshotJson, TaxBasisPoints = document.TaxBasisPoints,
            ContractNumber = document.ContractNumber, Description = document.Description,
            SaleType = Name(document.SaleType), Notes = document.Notes,
            Gross = t.Gross, Discount = t.Discount, Net = t.Net, Tax = t.Tax, Final = t.Final
        };
        return new(row, document.Items.Select((item, index) => new InvoiceItemRow(document.Id, checked(index + 1),
            item.ProductId, item.ProductName, item.ProductCode, item.Sstid, item.Unit,
            item.QuantityMicros, item.UnitPriceRials, item.DiscountRials,
            item.StoredAmounts?.Gross, item.StoredAmounts?.Discount, item.StoredAmounts?.Net,
            item.StoredAmounts?.Tax, item.StoredAmounts?.Final)).ToArray(),
            document.Replacements.Select((reference, index) => new InvoiceReplacementRow(document.Id,
                checked(index + 1), reference.Id, reference.InvoiceNumber, Name(reference.Status))).ToArray());
    }

    public static InvoiceDocument FromRows(InvoiceRelationalRows rows)
    {
        var r = rows.Invoice;
        var items = rows.Items.OrderBy(item => item.LineNumber).ToArray();
        var replacements = rows.Replacements.OrderBy(reference => reference.Position).ToArray();
        if (items.Length != r.ItemCount || replacements.Length != r.ReplacementCount
            || items.Where((item, index) => item.InvoiceId != r.Id || item.LineNumber != index + 1).Any()
            || replacements.Where((reference, index) => reference.InvoiceId != r.Id || reference.Position != index + 1).Any())
            throw new ArgumentException("Foreign, duplicate or non-contiguous child rows.", nameof(rows));
        var excelPresent = r.ExcelState is not null;
        if (excelPresent
            ? r.ExcelError is null || r.ExcelWorkbookPath is null || r.ExcelUpdatedAt is null || r.ExcelNeedsRecovery is null
            : r.ExcelError is not null || r.ExcelWorkbookPath is not null || r.ExcelUpdatedAt is not null || r.ExcelNeedsRecovery is not null)
            throw new ArgumentException("Incomplete ExcelSync row.", nameof(rows));
        if (r.ParentReferenceId is null
            ? r.ParentReferenceNumber is not null || r.ParentReferenceStatus is not null
            : r.ParentReferenceStatus is null)
            throw new ArgumentException("Incomplete parent reference row.", nameof(rows));
        return new()
        {
            Id = r.Id, Revision = r.Revision, Status = Parse<InvoiceStatus>(r.Status),
            InvoiceNumber = r.InvoiceNumber, ProposedInvoiceNumber = r.ProposedInvoiceNumber,
            BankAccountId = r.BankAccountId, RequiresRevisedOutput = r.RequiresRevisedOutput,
            ExcelSync = excelPresent ? new(Parse<ExcelSyncState>(r.ExcelState!), r.ExcelError!,
                r.ExcelWorkbookPath!, r.ExcelUpdatedAt!) { NeedsRecovery = r.ExcelNeedsRecovery!.Value } : null,
            CancelledAt = r.CancelledAt, CancellationReason = r.CancellationReason, CancelledBy = r.CancelledBy,
            ReplacesInvoiceId = r.ReplacesInvoiceId,
            ReplacesInvoice = r.ParentReferenceId is { } parentId
                ? new(parentId, r.ParentReferenceNumber, Parse<InvoiceStatus>(r.ParentReferenceStatus!)) : null,
            Replacements = replacements.Select(reference => new InvoiceReference(reference.RelatedInvoiceId,
                reference.InvoiceNumber, Parse<InvoiceStatus>(reference.Status))).ToArray(),
            Date = r.Date,
            Customer = new()
            {
                CustomerId = r.CustomerId, Name = r.CustomerName, PersonType = r.CustomerPersonType,
                NationalIdentifier = r.CustomerNationalIdentifier, EconomicNumber = r.CustomerEconomicNumber,
                PostalCode = r.CustomerPostalCode, Province = r.CustomerProvince, County = r.CustomerCounty,
                City = r.CustomerCity, Address = r.CustomerAddress, Phone = r.CustomerPhone
            },
            CompanySnapshotJson = r.CompanySnapshotJson, TaxBasisPoints = r.TaxBasisPoints,
            ContractNumber = r.ContractNumber, Description = r.Description, SaleType = Parse<SaleType>(r.SaleType),
            Notes = r.Notes, Totals = new(r.Gross, r.Discount, r.Net, r.Tax, r.Final),
            Items = items.Select(item => new InvoiceLine
            {
                ProductId = item.ProductId, ProductName = item.ProductName, ProductCode = item.ProductCode,
                Sstid = item.Sstid, Unit = item.Unit, QuantityMicros = item.QuantityMicros,
                UnitPriceRials = item.UnitPriceRials, DiscountRials = item.DiscountRials,
                StoredAmounts = Amounts(item)
            }).ToArray()
        };
    }

    private static LineAmounts? Amounts(InvoiceItemRow item)
    {
        long?[] values = [item.StoredGross, item.StoredDiscount, item.StoredNet, item.StoredTax, item.StoredFinal];
        if (values.All(value => value is null)) return null;
        if (values.Any(value => value is null)) throw new ArgumentException("Incomplete stored line amounts.", nameof(item));
        return new(item.StoredGross!.Value, item.StoredDiscount!.Value, item.StoredNet!.Value,
            item.StoredTax!.Value, item.StoredFinal!.Value);
    }

    private static string Name<T>(T value) where T : struct, Enum =>
        Enum.GetName(value) ?? throw new ArgumentException("Unknown " + typeof(T).Name + " value.");

    private static T Parse<T>(string value) where T : struct, Enum =>
        Enum.TryParse<T>(value, false, out var parsed) && Enum.IsDefined(parsed) && Name(parsed) == value
            ? parsed : throw new ArgumentException("Unknown " + typeof(T).Name + " row value.");
}
