using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class InvoiceCalculationTests
{
    [Theory]
    [InlineData(1000000L,1045000L,0L,1000,1045000L,1045000L,104500L,1149500L)]
    [InlineData(25500000L,1045000L,647500L,1000,26647500L,26000000L,2600000L,28600000L)]
    [InlineData(500000L,1L,0L,5000,1L,1L,1L,2L)]
    [InlineData(1500000L,1L,0L,5000,2L,2L,1L,3L)]
    [InlineData(1000000L,4000665000L,0L,1000,4000665000L,4000665000L,400066500L,4400731500L)]
    public void CalculatesQuantityDiscountTaxAndFinalWithExplicitHalfAwayRounding(long quantity, long price, long discount, int rate, long gross, long net, long tax, long final)
    {
        var row = InvoiceCalculator.Calculate(new InvoiceLine { QuantityMicros=quantity, UnitPriceRials=price, DiscountRials=discount },rate);
        Assert.Equal(new LineAmounts(gross,discount,net,tax,final),row);
    }

    [Theory]
    [InlineData(0L,100L,0L,0)]
    [InlineData(-1L,100L,0L,0)]
    [InlineData(1000000L,-1L,0L,0)]
    [InlineData(1000000L,100L,-1L,0)]
    [InlineData(1000000L,100L,101L,0)]
    [InlineData(1000000L,100L,0L,10001)]
    [InlineData(1000000L,100L,0L,-1)]
    [InlineData(long.MaxValue,long.MaxValue,0L,0)]
    public void InvalidFinancialInputsAndOverflowAreRejected(long quantity,long price,long discount,int rate) =>
        Assert.Throws<DataValidationException>(()=>InvoiceCalculator.Calculate(new InvoiceLine {QuantityMicros=quantity,UnitPriceRials=price,DiscountRials=discount},rate));

    [Fact]
    public void TotalsSumRoundedRowsAndDetectOverflow()
    {
        var row=InvoiceCalculator.Calculate(new InvoiceLine {QuantityMicros=500000,UnitPriceRials=1},5000);
        Assert.Equal(new InvoiceTotals(2,0,2,2,4),InvoiceCalculator.Sum([row,row]));
        var huge=new LineAmounts(long.MaxValue,0,long.MaxValue,0,long.MaxValue);
        Assert.Throws<DataValidationException>(()=>InvoiceCalculator.Sum([huge,huge]));
    }

    [Theory]
    [InlineData("۲۵٫۵",25500000L)]
    [InlineData("١١٨٧",1187000000L)]
    [InlineData("0.000001",1L)]
    public void QuantitySupportsSixExactDecimalPlaces(string text,long expected) => Assert.Equal(expected,InvoiceCalculator.ParseQuantity(text));

    [Theory]
    [InlineData("0")][InlineData("-1")][InlineData("1.0000001")][InlineData("not a quantity")][InlineData("9999999999999999999999999")]
    public void InvalidQuantityIsRejected(string text) => Assert.Throws<DataValidationException>(()=>InvoiceCalculator.ParseQuantity(text));

    [Theory]
    [InlineData(0L,"صفر")]
    [InlineData(55L,"پنجاه و پنج")]
    [InlineData(1000L,"یک هزار")]
    [InlineData(1000001L,"یک میلیون و یک")]
    [InlineData(4400731500L,"چهار میلیارد و چهارصد میلیون و هفتصد و سی و یک هزار و پانصد")]
    public void PersianAmountWordsAreReusable(long value,string expected)
    {
        Assert.Equal(expected,PersianNumberWords.ToWords(value));
        Assert.Equal(expected+" ریال",PersianNumberWords.ToRials(value));
    }

    [Theory]
    [InlineData("1405/01/01",1)][InlineData("1405/04/01",2)][InlineData("1405/07/24",3)][InlineData("1405/10/01",4)]
    public void ReportingPeriodsUseJalaliMonths(string date,int period)
    {
        var value=InvoiceDates.ParsePersian(date);
        Assert.Equal((1405,period),InvoiceDates.ReportingPeriod(value));
        Assert.Equal(date,InvoiceDates.ToPersian(value));
    }

    [Fact]
    public void DatesUseBuiltInPersianCalendarAndReliableGregorianStorage()
    {
        Assert.Equal(new DateOnly(2026,10,16),InvoiceDates.ParsePersian("۱۴۰۵/۰۷/۲۴"));
        Assert.Throws<DataValidationException>(()=>InvoiceDates.ParsePersian("1404/12/30"));
        Assert.Throws<DataValidationException>(()=>InvoiceDates.ParsePersian("1405/13/01"));
        Assert.False(string.IsNullOrWhiteSpace(PersianNumberWords.ToWords(long.MaxValue)));
    }
}
