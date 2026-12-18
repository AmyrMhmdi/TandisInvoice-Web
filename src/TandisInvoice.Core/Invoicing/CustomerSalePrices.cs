namespace TandisInvoice.Core.Invoicing;

public sealed record LastSalePrice(long UnitPriceRials, long InvoiceId, string InvoiceNumber, DateOnly InvoiceDate);

public interface ICustomerSalePriceReader
{
    IReadOnlyDictionary<long, LastSalePrice> LastSalePrices(long customerId);
}
