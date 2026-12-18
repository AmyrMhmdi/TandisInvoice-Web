using System.Globalization;
using System.Text.RegularExpressions;

namespace TandisInvoice.Core.Invoicing;

public sealed record LineAmounts(long Gross, long Discount, long Net, long Tax, long Final);
public sealed record InvoiceTotals(long Gross, long Discount, long Net, long Tax, long Final)
{
    public static InvoiceTotals Zero { get; } = new(0, 0, 0, 0, 0);
}

public static class InvoiceCalculator
{
    public const long QuantityScale = 1_000_000;

    public static long ParseQuantity(string text)
    {
        // In the quantity field only, slash is an alternate decimal separator, never division.
        var normalized = PersianInput.NormalizeDigits(text).Replace('٫', '.').Replace('/', '.');
        if (!Regex.IsMatch(normalized, @"^[0-9]+(?:\.[0-9]{1,6})?$") ||
            !decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity) || quantity <= 0)
            throw new DataValidationException("مقدار باید بیشتر از صفر و حداکثر دارای شش رقم اعشار باشد.");
        try { return checked((long)(quantity * QuantityScale)); }
        catch (OverflowException) { throw new DataValidationException("مقدار واردشده بیش از محدودهٔ مجاز است."); }
    }

    public static LineAmounts Calculate(InvoiceLine line, int taxBasisPoints)
    {
        if (line.QuantityMicros <= 0) throw new DataValidationException("مقدار کالا باید بیشتر از صفر باشد.");
        if (line.UnitPriceRials < 0 || line.DiscountRials < 0) throw new DataValidationException("قیمت و تخفیف نمی‌توانند منفی باشند.");
        if (taxBasisPoints is < 0 or > 10000) throw new DataValidationException("درصد مالیات باید بین صفر و صد باشد.");
        try
        {
            // Round gross to whole rials first; subtract integer discount; then round tax.
            // Half-rial values round away from zero. Invoice totals sum the rounded rows.
            var gross = checked((long)decimal.Round(checked((decimal)line.QuantityMicros / QuantityScale * line.UnitPriceRials), 0, MidpointRounding.AwayFromZero));
            if (line.DiscountRials > gross) throw new DataValidationException("تخفیف نمی‌تواند از مبلغ کالا پیش از تخفیف بیشتر باشد.");
            var net = checked(gross - line.DiscountRials);
            var tax = checked((long)decimal.Round((decimal)net * taxBasisPoints / 10000m, 0, MidpointRounding.AwayFromZero));
            return new(gross, line.DiscountRials, net, tax, checked(net + tax));
        }
        catch (OverflowException) { throw new DataValidationException("مبلغ محاسبه‌شده بیش از محدودهٔ مجاز ریال است."); }
    }

    public static InvoiceTotals Sum(IEnumerable<LineAmounts> rows)
    {
        long gross = 0, discount = 0, net = 0, tax = 0, final = 0;
        try
        {
            foreach (var row in rows)
            {
                gross = checked(gross + row.Gross); discount = checked(discount + row.Discount);
                net = checked(net + row.Net); tax = checked(tax + row.Tax); final = checked(final + row.Final);
            }
            return new(gross, discount, net, tax, final);
        }
        catch (OverflowException) { throw new DataValidationException("جمع فاکتور بیش از محدودهٔ مجاز ریال است."); }
    }

    public static InvoiceTotals Calculate(InvoiceDocument document)
    {
        if (!Enum.IsDefined(document.SaleType)) throw new DataValidationException("نوع فروش معتبر نیست.");
        InvoiceDates.ReportingPeriod(document.Date);
        if (document.TaxBasisPoints is < 0 or > 10000) throw new DataValidationException("درصد مالیات معتبر نیست.");
        foreach (var item in document.Items)
            if (string.IsNullOrWhiteSpace(item.ProductName) || string.IsNullOrWhiteSpace(item.Unit))
                throw new DataValidationException("نام و واحد هر ردیف کالا الزامی است.");
        return Sum(document.Items.Select(item => Calculate(item, document.TaxBasisPoints)));
    }
}
