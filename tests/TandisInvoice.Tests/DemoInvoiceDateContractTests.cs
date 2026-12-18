using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;

namespace TandisInvoice.Tests;

public sealed class DemoInvoiceDateContractTests
{
    [Theory]
    [InlineData("۱۴۰۵/۰۷/۲۴", "1405/07/24", "2026-10-16", 1405, 3)]
    [InlineData(" ١٤٠٥/٧/٢٤ ", "1405/07/24", "2026-10-16", 1405, 3)]
    [InlineData("1399/12/30", "1399/12/30", "2021-03-20", 1399, 4)]
    [InlineData("1400/1/1", "1400/01/01", "2021-03-21", 1400, 1)]
    [InlineData("1405/04/01", "1405/04/01", "2026-06-22", 1405, 2)]
    public void ValidDatesReturnCoreCalendarAndPeriod(string raw, string persian, string gregorian, int year, int period)
    {
        var result = DemoInvoiceDate.Validate(raw);
        Assert.Equal(200, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var value = Assert.IsType<DemoInvoiceDate.Response>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.True(value.Demo); Assert.True(value.Synthetic); Assert.True(value.Valid);
        Assert.Equal(raw, value.DateText);
        Assert.Equal(persian, value.PersianDate); Assert.Equal(gregorian, value.GregorianDate);
        Assert.Equal(year, value.ReportingYear); Assert.Equal(period, value.ReportingPeriod);
        Assert.Null(value.Error);
    }

    [Theory]
    [InlineData("1400/12/30", "تاریخ شمسی معتبر نیست.")]
    [InlineData("1404/12/30", "تاریخ شمسی معتبر نیست.")]
    [InlineData("1405/08/31", "تاریخ شمسی معتبر نیست.")]
    [InlineData("1405/13/01", "تاریخ شمسی معتبر نیست.")]
    [InlineData("0000/01/01", "تاریخ شمسی معتبر نیست.")]
    [InlineData("9999/01/01", "تاریخ شمسی معتبر نیست.")]
    [InlineData("1405-07-24", "تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۲۴ وارد کنید.")]
    [InlineData("1405/07/24 extra", "تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۲۴ وارد کنید.")]
    [InlineData("", "تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۲۴ وارد کنید.")]
    [InlineData(null, "تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۲۴ وارد کنید.")]
    public void InvalidDatesReturn400AndOriginalCoreMessage(string? raw, string error)
    {
        var result = DemoInvoiceDate.Validate(raw);
        Assert.Equal(400, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var value = Assert.IsType<DemoInvoiceDate.Response>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.False(value.Valid); Assert.Equal(error, value.Error);
        Assert.Equal(raw ?? "", value.DateText);
        Assert.Null(value.PersianDate); Assert.Null(value.GregorianDate);
        Assert.Null(value.ReportingYear); Assert.Null(value.ReportingPeriod);
    }
}
