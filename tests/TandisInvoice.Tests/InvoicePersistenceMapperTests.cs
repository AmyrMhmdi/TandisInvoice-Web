using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoicePersistenceMapperTests
{
    private const long Id = 9007199254740993;
    private static InvoicePersistenceDocument Source() => new(
        new InvoiceDocument
        {
            Id = Id, Revision = 17, Status = InvoiceStatus.Issued, InvoiceNumber = "۰۰۰٢۱۲۹",
            Date = new(2026, 10, 16), BankAccountId = 0, ProposedInvoiceNumber = null,
            Customer = new() { CustomerId = 0, Name = "DEMO خریدار", County = "شهرستان تاریخی" },
            CompanySnapshotJson = """ { "County":"legacy seller", "DEMO":true } """,
            ExcelSync = new(ExcelSyncState.Failed, "DEMO", "", "") { NeedsRecovery = true },
            ReplacesInvoiceId = 3, ReplacesInvoice = new(3, null, InvoiceStatus.Cancelled),
            Replacements = [new(7, "۰۰۷", InvoiceStatus.Draft)],
            Notes = "یادداشت\0😃",
            Items = [
                new() { ProductId = null, ProductName = "DEMO اول", Unit = "عدد", QuantityMicros = 1234567, UnitPriceRials = long.MaxValue },
                new() { ProductId = 0, ProductName = "DEMO دوم", Unit = "متر مربع", QuantityMicros = 1, UnitPriceRials = 0 }]
        },
        new(Id, "2026-10-16T12:34:56.1234567+03:30", " DEMO کاربر\0😃 ",
            " 2001-02-03 04:05:06.007Z ", "2002-03-04T05:06:07Z", "IRR"),
        // Deliberately unsorted: attach by key, never by arrival order.
        [new(Id, 2, "second-created", "second-updated"), new(Id, 1, "first-created", "first-updated")]);

    [Fact]
    public void FullDocumentAndHistoricalMetadataRoundTripWithShuffledSqlRows()
    {
        var source = Source();
        var originalDocument = JsonSerializer.Serialize(source.Document);
        var rows = InvoicePersistenceMapper.ToRows(source);
        Assert.Equal(Id, rows.Invoice.Invoice.Id);
        Assert.Equal(source.Metadata.IssuedAt, rows.Invoice.IssuedAt);
        Assert.Equal(source.Metadata.IssuedBy, rows.Invoice.IssuedBy);
        Assert.Equal("first-created", rows.Items[0].CreatedAt);
        Assert.Equal("second-created", rows.Items[1].CreatedAt);
        Assert.Equal(new[] { 1, 2 }, rows.Items.Select(item => item.Item.LineNumber));
        var restored = InvoicePersistenceMapper.FromRows(rows with { Items = rows.Items.Reverse().ToArray() });
        Assert.Equal(originalDocument, JsonSerializer.Serialize(restored.Document));
        Assert.Equal(source.Metadata, restored.Metadata);
        Assert.Equal(source.ItemMetadata.OrderBy(item => item.LineNumber).ToArray(), restored.ItemMetadata.ToArray());
        Assert.Equal(originalDocument, JsonSerializer.Serialize(source.Document));
        restored.Document.Customer.County = "changed";
        restored.Document.Items[0].UnitPriceRials = 99;
        Assert.Equal(originalDocument, JsonSerializer.Serialize(InvoicePersistenceMapper.FromRows(rows).Document));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData(null, "DEMO actor")]
    [InlineData(" unparsed legacy time\0😃 ", null)]
    public void OptionalIssueMetadataPreservesNullEmptyAndRawText(string? issuedAt, string? issuedBy)
    {
        var source = Source();
        source = source with { Metadata = source.Metadata with { IssuedAt = issuedAt, IssuedBy = issuedBy } };
        var restored = InvoicePersistenceMapper.FromRows(InvoicePersistenceMapper.ToRows(source));
        Assert.Equal(source.Metadata, restored.Metadata);
        Assert.Equal(issuedAt, restored.Metadata.IssuedAt);
        Assert.Equal(issuedBy, restored.Metadata.IssuedBy);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" IRR ")]
    [InlineData("ریال\0😃")]
    public void RequiredTextIsNotNormalizedParsedOrDefaulted(string text)
    {
        var source = Source();
        source = source with
        {
            Metadata = source.Metadata with { CreatedAt = text, UpdatedAt = text, CurrencyCode = text },
            ItemMetadata = source.ItemMetadata.Select(item => item with { CreatedAt = text, UpdatedAt = text }).ToArray()
        };
        var restored = InvoicePersistenceMapper.FromRows(InvoicePersistenceMapper.ToRows(source));
        Assert.Equal(source.Metadata, restored.Metadata);
        Assert.All(restored.ItemMetadata, item => { Assert.Equal(text, item.CreatedAt); Assert.Equal(text, item.UpdatedAt); });
    }

    [Fact]
    public void IncompleteDraftWithoutItemsOrIssueMetadataNeedsNoFabricatedValues()
    {
        var source = new InvoicePersistenceDocument(
            new() { Date = new(2026, 10, 16) }, new(0, null, null, "", "", ""), []);
        var restored = InvoicePersistenceMapper.FromRows(InvoicePersistenceMapper.ToRows(source));
        Assert.Equal(source.Metadata, restored.Metadata);
        Assert.Empty(restored.ItemMetadata);
        Assert.Empty(restored.Document.Items);
        Assert.Null(restored.Metadata.IssuedAt);
        Assert.Null(restored.Metadata.IssuedBy);
    }

    [Theory]
    [InlineData("headerId")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("foreign")]
    [InlineData("position")]
    public void InvalidMetadataOwnershipOrPositionsCannotBeSilentlyDropped(string fault)
    {
        var source = Source();
        var items = source.ItemMetadata.OrderBy(item => item.LineNumber).ToArray();
        if (fault == "headerId") source = source with { Metadata = source.Metadata with { InvoiceId = Id - 1 } };
        if (fault == "missing") items = items[..^1];
        if (fault == "duplicate") items[1] = items[1] with { LineNumber = 1 };
        if (fault == "foreign") items[0] = items[0] with { InvoiceId = Id - 1 };
        if (fault == "position") items[0] = items[0] with { LineNumber = 0 };
        source = source with { ItemMetadata = items };
        Assert.Throws<ArgumentException>(() => InvoicePersistenceMapper.ToRows(source));
    }

    [Theory]
    [InlineData("created")]
    [InlineData("updated")]
    [InlineData("currency")]
    [InlineData("itemCreated")]
    [InlineData("itemUpdated")]
    public void NullRequiredTextIsRejectedInBothDirections(string field)
    {
        var source = Source();
        var rows = InvoicePersistenceMapper.ToRows(source);
        var metadata = source.Metadata;
        var inputItems = source.ItemMetadata.ToArray();
        var header = rows.Invoice;
        var outputItems = rows.Items.ToArray();
        if (field == "created") { metadata = metadata with { CreatedAt = null! }; header = header with { CreatedAt = null! }; }
        if (field == "updated") { metadata = metadata with { UpdatedAt = null! }; header = header with { UpdatedAt = null! }; }
        if (field == "currency") { metadata = metadata with { CurrencyCode = null! }; header = header with { CurrencyCode = null! }; }
        if (field == "itemCreated") { inputItems[0] = inputItems[0] with { CreatedAt = null! }; outputItems[0] = outputItems[0] with { CreatedAt = null! }; }
        if (field == "itemUpdated") { inputItems[0] = inputItems[0] with { UpdatedAt = null! }; outputItems[0] = outputItems[0] with { UpdatedAt = null! }; }
        Assert.Throws<ArgumentException>(() => InvoicePersistenceMapper.ToRows(source with { Metadata = metadata, ItemMetadata = inputItems }));
        Assert.Throws<ArgumentException>(() => InvoicePersistenceMapper.FromRows(rows with { Invoice = header, Items = outputItems }));
    }

    [Fact]
    public void ReadingIncompleteOrForeignCombinedRowsStillUsesExistingMapperGuards()
    {
        var rows = InvoicePersistenceMapper.ToRows(Source());
        Assert.Throws<ArgumentException>(() => InvoicePersistenceMapper.FromRows(rows with { Items = rows.Items.Take(1).ToArray() }));
        var items = rows.Items.ToArray();
        items[0] = items[0] with { Item = items[0].Item with { InvoiceId = Id - 1 } };
        Assert.Throws<ArgumentException>(() => InvoicePersistenceMapper.FromRows(rows with { Items = items }));
    }
}
