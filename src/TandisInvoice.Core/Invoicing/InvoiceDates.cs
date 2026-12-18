using System.Globalization;
using System.Text.RegularExpressions;

namespace TandisInvoice.Core.Invoicing;

public static class InvoiceDates
{
    public static string ToPersian(DateOnly date)
    {
        var calendar = new PersianCalendar();
        var value = date.ToDateTime(TimeOnly.MinValue);
        return FormattableString.Invariant($"{calendar.GetYear(value):0000}/{calendar.GetMonth(value):00}/{calendar.GetDayOfMonth(value):00}");
    }

    public static DateOnly ParsePersian(string text)
    {
        var value = PersianInput.NormalizeDigits(text);
        if (!Regex.IsMatch(value, @"^[0-9]{4}/[0-9]{1,2}/[0-9]{1,2}$"))
            throw new DataValidationException("تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۲۴ وارد کنید.");
        var parts = value.Split('/').Select(int.Parse).ToArray();
        try { return DateOnly.FromDateTime(new PersianCalendar().ToDateTime(parts[0], parts[1], parts[2], 0, 0, 0, 0)); }
        catch (ArgumentOutOfRangeException) { throw new DataValidationException("تاریخ شمسی معتبر نیست."); }
    }

    public static (int Year, int Period) ReportingPeriod(DateOnly date)
    {
        try
        {
            var value = date.ToDateTime(TimeOnly.MinValue);
            var calendar = new PersianCalendar();
            return (calendar.GetYear(value), (calendar.GetMonth(value) - 1) / 3 + 1);
        }
        catch (ArgumentOutOfRangeException) { throw new DataValidationException("تاریخ فاکتور خارج از محدودهٔ تقویم شمسی است."); }
    }
}
