using System.Globalization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Api;

public static class DemoInvoiceDate
{
    public sealed record Response(bool Demo, bool Synthetic, string DateText, bool Valid,
        string? PersianDate, string? GregorianDate, int? ReportingYear, int? ReportingPeriod, string? Error);

    public static IResult Validate(string? dateText)
    {
        try
        {
            var date = InvoiceDates.ParsePersian(dateText ?? "");
            var period = InvoiceDates.ReportingPeriod(date);
            return Results.Ok(new Response(true, true, dateText ?? "", true,
                InvoiceDates.ToPersian(date), date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                period.Year, period.Period, null));
        }
        catch (DataValidationException exception)
        {
            return Results.BadRequest(new Response(true, true, dateText ?? "", false,
                null, null, null, null, exception.Message));
        }
    }
}
