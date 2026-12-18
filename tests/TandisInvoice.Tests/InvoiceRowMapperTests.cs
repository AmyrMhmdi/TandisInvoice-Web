using System.Reflection;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceRowMapperTests
{
    private const long LargeId = 9007199254740993;
    private static string Json(InvoiceDocument document) => JsonSerializer.Serialize(document);
    private static InvoiceDocument Full() => new()
    {
        Id = LargeId, Revision = long.MaxValue - 1, Status = InvoiceStatus.Cancelled,
        InvoiceNumber = "۰۰۰٢۱۲۹", ProposedInvoiceNumber = long.MaxValue, BankAccountId = 0,
        RequiresRevisedOutput = true,
        ExcelSync = new(ExcelSyncState.Failed, "DEMO خطا\0😃", "DEMO-only-path.xlsx", "2026-10-16T12:34:56.1234567Z")
            { NeedsRecovery = true },
        CancelledAt = "2026-10-17T01:02:03.4567890Z", CancellationReason = " علت DEMO ", CancelledBy = "DEMO کاربر",
        ReplacesInvoiceId = LargeId - 1, ReplacesInvoice = new(LargeId - 1, null, InvoiceStatus.Cancelled),
        Replacements = [new(23, "۰۰۳", InvoiceStatus.Draft), new(11, null, InvoiceStatus.Issued)],
        Date = new(2026, 10, 16), TaxBasisPoints = 9999, SaleType = SaleType.Credit,
        ContractNumber = "۰۱۲۳", Description = "شرح ي ک 😃", Notes = " line1\nline2\0 ",
        CompanySnapshotJson = """ { "County":"شهرستان قدیمی", "zero":0, "null":null, "id":"001" } """,
        Customer = new()
        {
            CustomerId = LargeId - 2, Name = "خریدار DEMO ي ك", PersonType = "Legal",
            NationalIdentifier = "00123456789", EconomicNumber = "۰۰۰123", PostalCode = "0012345678",
            Province = "استان", County = "شهرستان تاریخی", City = "شهر", Address = " نشانی\0😃 ", Phone = "۰۲۱"
        },
        // Deliberately not recalculated: a storage mapper must preserve the given values.
        Totals = new(long.MaxValue, 3, 17, 23, long.MaxValue - 1),
        Items = [
            new()
            {
                ProductId = LargeId - 3, ProductName = "کالای اول", ProductCode = "0001", Sstid = "0012345678901",
                Unit = "متر مربع", QuantityMicros = long.MaxValue, UnitPriceRials = long.MaxValue,
                DiscountRials = 9007199254740995, StoredAmounts = new(long.MaxValue, 2, 7, 11, 13)
            },
            new()
            {
                ProductId = null, ProductName = "کالای دوم", ProductCode = "", Sstid = "", Unit = "عدد",
                QuantityMicros = 1234567, UnitPriceRials = 0, DiscountRials = 0, StoredAmounts = null
            },
            new()
            {
                ProductId = 0, ProductName = "کالای سوم", ProductCode = " %_ ", Sstid = "", Unit = "واحد\0",
                QuantityMicros = 1, UnitPriceRials = 0, DiscountRials = 0, StoredAmounts = new(0, 0, 0, 0, 0)
            }]
    };

    [Theory]
    [InlineData(InvoiceStatus.Draft, SaleType.Cash)]
    [InlineData(InvoiceStatus.Issued, SaleType.Credit)]
    [InlineData(InvoiceStatus.Cancelled, SaleType.Cash)]
    public void FullDocumentRoundTripPreservesEveryValueAndExplicitOrdering(InvoiceStatus status, SaleType saleType)
    {
        var original = Full() with { Status = status, SaleType = saleType };
        var rows = InvoiceRowMapper.ToRows(original);
        Assert.Equal(LargeId, rows.Invoice.Id);
        Assert.Equal(long.MaxValue - 1, rows.Invoice.Revision);
        Assert.Equal("شهرستان تاریخی", rows.Invoice.CustomerCounty);
        Assert.Equal("۰۰۰٢۱۲۹", rows.Invoice.InvoiceNumber);
        Assert.Equal(long.MaxValue, rows.Items[0].QuantityMicros);
        Assert.Equal(long.MaxValue, rows.Items[0].UnitPriceRials);
        Assert.Equal(9007199254740995, rows.Items[0].DiscountRials);
        Assert.Equal(new[] { 1, 2, 3 }, rows.Items.Select(item => item.LineNumber));
        Assert.All(rows.Items, item => Assert.Equal(LargeId, item.InvoiceId));
        Assert.Null(rows.Items[1].StoredGross);
        Assert.Equal(0, rows.Items[2].StoredGross);
        // A relational query is not guaranteed to return rows in their stored order.
        var shuffled = rows with { Items = rows.Items.Reverse().ToArray(), Replacements = rows.Replacements.Reverse().ToArray() };
        Assert.Equal(Json(original), Json(InvoiceRowMapper.FromRows(shuffled)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", 0L)]
    [InlineData("۰۰۰۱", 1L)]
    public void OptionalValuesEmptyDraftAndZeroAreNotCoalesced(string? number, long? id)
    {
        var original = new InvoiceDocument
        {
            Date = new(2026, 10, 16), InvoiceNumber = number, CancelledAt = number,
            ProposedInvoiceNumber = id, BankAccountId = id, ReplacesInvoiceId = id,
            Customer = new() { CustomerId = id },
            CompanySnapshotJson = "", Items = [], Replacements = []
        };
        var rows = InvoiceRowMapper.ToRows(original);
        Assert.Equal(number, rows.Invoice.InvoiceNumber);
        Assert.Equal(id, rows.Invoice.CustomerId);
        Assert.Null(rows.Invoice.ExcelState);
        Assert.Null(rows.Invoice.ParentReferenceId);
        Assert.Empty(rows.Items);
        Assert.Empty(rows.Replacements);
        Assert.Equal(Json(original), Json(InvoiceRowMapper.FromRows(rows)));
    }

    [Theory]
    [InlineData(ExcelSyncState.Pending, false)]
    [InlineData(ExcelSyncState.Completed, true)]
    [InlineData(ExcelSyncState.Failed, true)]
    public void AllExcelMetadataIsPreservedWithoutOpeningAnyFile(ExcelSyncState state, bool recovery)
    {
        var original = Full() with { ExcelSync = new(state, "", "", "") { NeedsRecovery = recovery } };
        Assert.Equal(Json(original), Json(InvoiceRowMapper.FromRows(InvoiceRowMapper.ToRows(original))));
    }

    [Fact]
    public void RelationshipSnapshotsArePreservedIndependentlyOfAuthoritativeLink()
    {
        var original = Full() with { ReplacesInvoiceId = null, ReplacesInvoice = new(0, "", InvoiceStatus.Draft) };
        var restored = InvoiceRowMapper.FromRows(InvoiceRowMapper.ToRows(original));
        Assert.Null(restored.ReplacesInvoiceId);
        Assert.Equal(original.ReplacesInvoice, restored.ReplacesInvoice);
        Assert.Equal(original.Replacements.ToArray(), restored.Replacements.ToArray());
    }

    [Fact]
    public void MappingDoesNotAliasOrMutateMutableCustomerOrItems()
    {
        var original = Full();
        var before = Json(original);
        var rows = InvoiceRowMapper.ToRows(original);
        var restored = InvoiceRowMapper.FromRows(rows);
        Assert.Equal(before, Json(original));
        restored.Customer.County = "changed";
        restored.Items[0].UnitPriceRials = 0;
        Assert.Equal(before, Json(original));
        original.Customer.Name = "changed caller";
        original.Items[0].QuantityMicros = 99;
        var again = InvoiceRowMapper.FromRows(rows);
        Assert.Equal(before, Json(again));
    }

    [Theory]
    [InlineData("foreignItem")]
    [InlineData("duplicateItem")]
    [InlineData("missingItem")]
    [InlineData("missingLastItem")]
    [InlineData("missingReference")]
    [InlineData("foreignReference")]
    [InlineData("duplicateReference")]
    [InlineData("partialAmounts")]
    [InlineData("partialExcel")]
    [InlineData("orphanExcel")]
    [InlineData("partialParent")]
    [InlineData("orphanParent")]
    [InlineData("status")]
    [InlineData("saleType")]
    [InlineData("excelState")]
    [InlineData("parentStatus")]
    [InlineData("referenceStatus")]
    public void CorruptOrUnknownRowValuesAreRejectedInsteadOfDefaulted(string fault)
    {
        var rows = InvoiceRowMapper.ToRows(Full());
        var items = rows.Items.ToArray();
        var references = rows.Replacements.ToArray();
        var header = rows.Invoice;
        if (fault == "foreignItem") items[0] = items[0] with { InvoiceId = 9 };
        if (fault == "duplicateItem") items[1] = items[1] with { LineNumber = 1 };
        if (fault == "missingItem") items[1] = items[1] with { LineNumber = 4 };
        if (fault == "missingLastItem") items = items[..^1];
        if (fault == "missingReference") references = references[..^1];
        if (fault == "foreignReference") references[0] = references[0] with { InvoiceId = 9 };
        if (fault == "duplicateReference") references[1] = references[1] with { Position = 1 };
        if (fault == "partialAmounts") items[0] = items[0] with { StoredFinal = null };
        if (fault == "partialExcel") header = header with { ExcelNeedsRecovery = null };
        if (fault == "orphanExcel") header = header with { ExcelState = null };
        if (fault == "partialParent") header = header with { ParentReferenceStatus = null };
        if (fault == "orphanParent") header = header with { ParentReferenceId = null };
        if (fault == "status") header = header with { Status = "issued" };
        if (fault == "saleType") header = header with { SaleType = "0" };
        if (fault == "excelState") header = header with { ExcelState = "Unknown" };
        if (fault == "parentStatus") header = header with { ParentReferenceStatus = "Unknown" };
        if (fault == "referenceStatus") references[0] = references[0] with { Status = "Unknown" };
        Assert.Throws<ArgumentException>(() => InvoiceRowMapper.FromRows(new(header, items, references)));
    }

    [Fact]
    public void UnknownModelEnumsCannotBeSilentlySerializedAsDefaults()
    {
        var invalid = Full() with { Status = (InvoiceStatus)999 };
        Assert.Throws<ArgumentException>(() => InvoiceRowMapper.ToRows(invalid));
    }

    [Fact]
    public void CorePropertyInventoryMakesNewUnreviewedFieldsVisible()
    {
        // An added persisted Core property requires an explicit mapping/parity review.
        Inventory<InvoiceDocument>("BankAccountId RequiresRevisedOutput ExcelSync Id Revision Status InvoiceNumber ProposedInvoiceNumber CancelledAt CancellationReason CancelledBy ReplacesInvoiceId ReplacesInvoice Replacements Date Customer CompanySnapshotJson TaxBasisPoints ContractNumber Description SaleType Notes Items Totals");
        Inventory<CustomerSnapshot>("CustomerId Name PersonType NationalIdentifier EconomicNumber PostalCode Province County City Address Phone");
        Inventory<InvoiceLine>("ProductId ProductName ProductCode Sstid Unit QuantityMicros UnitPriceRials DiscountRials StoredAmounts");
        Inventory<InvoiceTotals>("Gross Discount Net Tax Final");
        Inventory<LineAmounts>("Gross Discount Net Tax Final");
        Inventory<ExcelSyncInfo>("State Error WorkbookPath UpdatedAt NeedsRecovery");
        Inventory<InvoiceReference>("Id InvoiceNumber Status");
    }

    private static void Inventory<T>(string expected) => Assert.Equal(
        expected.Split(' ').OrderBy(name => name, StringComparer.Ordinal).ToArray(),
        typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.SetMethod is not null)
            .Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal).ToArray());
}
