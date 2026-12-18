using System.Globalization;
using System.Text.RegularExpressions;

namespace TandisInvoice.Core;

public static class PersianInput
{
    public static string NormalizeDigits(string? text) => string.Concat((text ?? "").Trim().Select(c =>
        c is >= '۰' and <= '۹' ? (char)('0' + c - '۰') :
        c is >= '٠' and <= '٩' ? (char)('0' + c - '٠') : c));

    public static string SearchKey(string? text) => NormalizeDigits(text).Replace('ي', 'ی').Replace('ك', 'ک');

    public static bool IsDigit(char value) => char.IsAsciiDigit(value) || value is >= '۰' and <= '۹' or >= '٠' and <= '٩';

    public static string FormatRials(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string IbanDigitsForEditing(string? value)
    {
        var normalized = NormalizeDigits(value);
        // Strip only one prefix. Malformed legacy data stays visible and must be corrected explicitly.
        return normalized.Length > 2 && normalized.StartsWith("IR", StringComparison.OrdinalIgnoreCase) ? normalized[2..] : normalized;
    }

    public static string IbanFromDigits(string digits)
    {
        var normalized = NormalizeDigits(digits);
        if (normalized.Length == 0) return "";
        if (normalized.Length > 24) throw new DataValidationException("شمارهٔ شبا پس از IR باید حداکثر ۲۴ رقم باشد.");
        if (!normalized.All(char.IsAsciiDigit)) throw new DataValidationException("بخش پس از IR در شمارهٔ شبا باید فقط شامل رقم باشد.");
        if (normalized.Length != 24) throw new DataValidationException("شمارهٔ شبا باید شامل IR و ۲۴ رقم باشد.");
        return "IR" + normalized;
    }

    public static long ParseRials(string text)
    {
        var normalized = NormalizeDigits(text).Replace('٬', ',');
        if (!Regex.IsMatch(normalized, @"^(?:[0-9]+|[0-9]{1,3}(?:,[0-9]{3})+)$") ||
            !long.TryParse(normalized.Replace(",", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw new DataValidationException("قیمت باید یک عدد صحیح نامنفی و در محدودهٔ مجاز باشد (به ریال).");
        return value;
    }

    public static int ParseTaxBasisPoints(string text)
    {
        var normalized = NormalizeDigits(text).Replace('٫', '.');
        if (!Regex.IsMatch(normalized, @"^[0-9]+(?:\.[0-9]{1,2})?$") ||
            !decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) || percent > 100)
            throw new DataValidationException("درصد مالیات باید بین صفر و صد و حداکثر با دو رقم اعشار باشد.");
        return (int)(percent * 100);
    }
}
