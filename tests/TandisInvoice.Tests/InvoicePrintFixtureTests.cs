using TandisInvoice.Api;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class InvoicePrintFixtureTests
{
    [Fact]
    public void TenItemBrowserFixtureMatchesCoreGoldenAmounts()
    {
        var document=new InvoiceDocument
        {
            Date=new(2026,11,15),TaxBasisPoints=1000,
            Items=Enumerable.Range(1,10).Select(i=>new InvoiceLine
            {
                ProductName="کالای نمونه",ProductCode=$"F-{i:000}",Unit="عدد",
                QuantityMicros=1_234_567,UnitPriceRials=1_000_000,DiscountRials=34_567
            }).ToArray()
        };
        document=document with {Totals=InvoiceCalculator.Calculate(document)};
        Assert.Equal(new InvoiceTotals(12_345_670,345_670,12_000_000,1_200_000,13_200_000),document.Totals);
        var sheet=InvoicePrintProjection.Create(document);
        Assert.Equal(10,sheet.Rows.Length);
        Assert.All(sheet.Rows,row=>Assert.Equal(new[]{"1.234567","عدد","1,000,000","1,234,567","34,567","1,200,000","120,000","1,320,000"},row[3..]));
        Assert.Equal(new[]{"12,345,670","345,670","12,000,000","1,200,000","13,200,000"},sheet.Totals);
        Assert.Equal("1405/08/24",sheet.Date);
        Assert.Equal("سیزده میلیون و دویست هزار ریال",sheet.AmountWords);
        Assert.Equal("(9×10%)",sheet.TaxFormula);
        Assert.Equal("Cash",sheet.SaleType);
    }
}
