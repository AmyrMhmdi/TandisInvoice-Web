using System.Globalization;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

// Owned temporary test DB only: reproduces an already-existing pre-8.4.1 conflict.
// New application issuance must NEVER create this state through its service API.
internal static class LegacySummaryConflict
{
    internal static InvoiceDocument Seed(ImportFixture f,string number="3001",bool cancel=false)
    {
        var masters=new SqliteMasterDataStore(f.Factory);var customer=masters.SaveCustomer(new() {Name="خریدار زمان صدور"});
        var product=masters.SaveProduct(new() {Name="جدول بتنی",Unit="عدد",DefaultUnitPriceMinor=2000});var invoices=new SqliteInvoiceStore(f.Factory);
        var draft=invoices.SaveDraft(new() {ProposedInvoiceNumber=long.Parse(number,CultureInfo.InvariantCulture),Customer=CustomerSnapshot.From(customer),Date=InvoiceDates.ParsePersian("1404/04/02"),TaxBasisPoints=1000,
            Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit="عدد",QuantityMicros=1000000,UnitPriceRials=2000,DiscountRials=300}]});
        using(var db=f.Factory.OpenConnection())using(var q=db.CreateCommand())
        {
            q.CommandText="UPDATE Invoices SET InvoiceNumber=$number,Status='Issued',IssuedAt='2026-10-21',IssuedBy='Pre-fix fixture' WHERE Id=$id";
            q.Parameters.AddWithValue("$number",number);q.Parameters.AddWithValue("$id",draft.Id);q.ExecuteNonQuery();
        }
        var invoice=invoices.Get(draft.Id);return cancel ? invoices.Cancel(invoice.Id,invoice.Revision,"ابطال سابقهٔ قدیمی آزمایشی") : invoice;
    }
}
