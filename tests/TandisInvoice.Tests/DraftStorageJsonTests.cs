using System.Text.Json;
using System.Text.Json.Nodes;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class DraftStorageJsonTests
{
    private static InvoicePersistenceDocument Source(bool withItem = false, bool withReplacement = false)
    {
        var document = new InvoiceDocument
        {
            Id = 1, Date = new(2026, 11, 15),
            Customer = new() { Name = "DEMO", County = "شهرستان تاریخی\0" },
            Items = withItem ? [new() { ProductName = "DEMO کالا", Unit = "عدد", QuantityMicros = 1_234_567 }] : [],
            Replacements = withReplacement ? [new(2, null, InvoiceStatus.Draft)] : []
        };
        return new(document, new(1, null, null, " original-created ", "original-updated", "IRR"),
            withItem ? [new(1, 1, "item-created", "item-updated")] : []);
    }

    private static JsonNode Json(InvoicePersistenceDocument source) =>
        JsonSerializer.SerializeToNode(InvoicePersistenceMapper.ToRows(source), DraftStorageJson.Options)!;

    [Fact]
    public void NullEmptyReplacementsPreserveTheCompleteInvoiceAndMetadata()
    {
        var source = Source(withItem: true);
        var json = Json(source);
        json["Replacements"] = null;
        var result = DraftStorageJson.Decode(json.ToJsonString());
        Assert.Empty(result.Document.Replacements);
        Assert.Equal(DraftStorageJson.Encode(source), DraftStorageJson.Encode(result));
    }

    [Fact]
    public void NullEmptyItemsAndReplacementsBecomeEmptyCollections()
    {
        var source = Source();
        var json = Json(source);
        json["Items"] = null;
        json["Replacements"] = null;
        var result = DraftStorageJson.Decode(json.ToJsonString());
        Assert.Empty(result.Document.Items);
        Assert.Empty(result.ItemMetadata);
        Assert.Empty(result.Document.Replacements);
        Assert.Equal(DraftStorageJson.Encode(source), DraftStorageJson.Encode(result));
    }

    [Fact]
    public void NullItemsCannotHideDeclaredNonemptyItems()
    {
        var json = Json(Source(withItem: true));
        json["Items"] = null;
        Assert.Throws<ArgumentException>(() => DraftStorageJson.Decode(json.ToJsonString()));
    }

    [Fact]
    public void NullReplacementsCannotHideDeclaredNonemptyRelationships()
    {
        var json = Json(Source(withReplacement: true));
        json["Replacements"] = null;
        Assert.Throws<ArgumentException>(() => DraftStorageJson.Decode(json.ToJsonString()));
    }
}
