using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

// Metadata absent from Core. Values must come from the source, never from clock,
// user identity or currency defaults. Empty TEXT is distinct from missing/NULL.
public sealed record InvoiceHistoricalMetadata(long InvoiceId, string? IssuedAt, string? IssuedBy,
    string CreatedAt, string UpdatedAt, string CurrencyCode);
public sealed record InvoiceItemHistoricalMetadata(long InvoiceId, int LineNumber, string CreatedAt, string UpdatedAt);
public sealed record InvoicePersistenceDocument(InvoiceDocument Document, InvoiceHistoricalMetadata Metadata,
    IReadOnlyList<InvoiceItemHistoricalMetadata> ItemMetadata);

// Each wrapper describes one SQL row: existing mapped columns plus historical columns.
// These are DB-independent values, not a provider, reader or persistence implementation.
public sealed record InvoicePersistenceRow(InvoiceRow Invoice, string? IssuedAt, string? IssuedBy,
    string CreatedAt, string UpdatedAt, string CurrencyCode);
public sealed record InvoiceItemPersistenceRow(InvoiceItemRow Item, string CreatedAt, string UpdatedAt);
public sealed record InvoicePersistenceRows(InvoicePersistenceRow Invoice,
    IReadOnlyList<InvoiceItemPersistenceRow> Items, IReadOnlyList<InvoiceReplacementRow> Replacements);

public static class InvoicePersistenceMapper
{
    public static InvoicePersistenceRows ToRows(InvoicePersistenceDocument source)
    {
        var rows = InvoiceRowMapper.ToRows(source.Document);
        var m = source.Metadata;
        if (m.InvoiceId != rows.Invoice.Id) throw new ArgumentException("Metadata belongs to another invoice.", nameof(source));
        RequiredText(m.CreatedAt, m.UpdatedAt, m.CurrencyCode);
        var items = source.ItemMetadata.OrderBy(item => item.LineNumber).ToArray();
        if (items.Length != rows.Items.Count
            || items.Where((item, index) => item.InvoiceId != rows.Invoice.Id || item.LineNumber != index + 1).Any())
            throw new ArgumentException("Missing, foreign, duplicate or non-contiguous item metadata.", nameof(source));
        foreach (var item in items) RequiredText(item.CreatedAt, item.UpdatedAt);
        return new(new(rows.Invoice, m.IssuedAt, m.IssuedBy, m.CreatedAt, m.UpdatedAt, m.CurrencyCode),
            rows.Items.Select((item, index) => new InvoiceItemPersistenceRow(item, items[index].CreatedAt, items[index].UpdatedAt)).ToArray(),
            rows.Replacements);
    }

    public static InvoicePersistenceDocument FromRows(InvoicePersistenceRows rows)
    {
        var r = rows.Invoice;
        RequiredText(r.CreatedAt, r.UpdatedAt, r.CurrencyCode);
        var items = rows.Items.OrderBy(item => item.Item.LineNumber).ToArray();
        foreach (var item in items) RequiredText(item.CreatedAt, item.UpdatedAt);
        // The existing mapper validates ownership/counts/order without changing behavior.
        var document = InvoiceRowMapper.FromRows(new(r.Invoice, items.Select(item => item.Item).ToArray(), rows.Replacements));
        return new(document, new(r.Invoice.Id, r.IssuedAt, r.IssuedBy, r.CreatedAt, r.UpdatedAt, r.CurrencyCode),
            items.Select(item => new InvoiceItemHistoricalMetadata(item.Item.InvoiceId, item.Item.LineNumber,
                item.CreatedAt, item.UpdatedAt)).ToArray());
    }

    private static void RequiredText(params string[] values)
    {
        if (values.Any(value => value is null))
            throw new ArgumentException("Required historical TEXT is NULL; no default was substituted.");
    }
}
