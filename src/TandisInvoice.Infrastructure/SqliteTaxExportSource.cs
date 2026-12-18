using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

// One read transaction captures current invoice rows, never correction archives or Excel imports.
public sealed class SqliteTaxExportSource(SqliteConnectionFactory connections) : ITaxExportSource
{
    public IReadOnlyList<InvoiceDocument> ReadIssued()=>Read(null);
    public IReadOnlyList<InvoiceDocument> ReadSelected(IReadOnlyDictionary<long,long> revisions)=>Read(revisions);
    private IReadOnlyList<InvoiceDocument> Read(IReadOnlyDictionary<long,long>? revisions)
    {
        using var db=connections.OpenConnection();using var transaction=db.BeginTransaction(deferred:true);
        using var command=db.CreateCommand();command.Transaction=transaction;
        command.CommandText="""
            SELECT i.Id FROM Invoices i WHERE i.Status='Issued'
            AND EXISTS(SELECT 1 FROM AuditLogs a WHERE a.EntityType='Invoice' AND a.EntityId=CAST(i.Id AS TEXT) AND a.Action='InvoiceIssued')
            AND NOT EXISTS(SELECT 1 FROM Invoices successor WHERE successor.ReplacesInvoiceId=i.Id AND successor.Status='Issued')
            ORDER BY i.InvoiceDate DESC,i.Id DESC
            """;
        var ids=new List<long>();using(var reader=command.ExecuteReader())while(reader.Read())ids.Add(reader.GetInt64(0));
        if(revisions is not null && (revisions.Count==0 || revisions.Keys.Any(id=>!ids.Contains(id))))
            throw new DataValidationException("فاکتور انتخاب‌شده دیگر قابل خروجی نیست؛ فهرست را تازه‌سازی کنید.");
        IEnumerable<long> selected=revisions is null ? ids : revisions.Keys;
        var documents=selected.Select(id=>SqliteInvoiceStore.Read(db,transaction,id)).ToArray();
        if(revisions is not null && documents.Any(d=>d.Revision!=revisions[d.Id]))
            throw new DataValidationException("فاکتور پس از انتخاب اصلاح شده است؛ فهرست را تازه‌سازی و دوباره انتخاب کنید.");
        transaction.Commit();return documents;
    }
}
