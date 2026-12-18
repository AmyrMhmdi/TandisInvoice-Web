using System.Text.RegularExpressions;

namespace TandisInvoice.Core;

public static class UnitNames
{
    public static string Normalize(string? value)
    {
        var result = Regex.Replace(PersianInput.SearchKey(value), @"\s+", " ").Trim();
        if (result.Length == 0) throw new DataValidationException("وارد کردن نام واحد الزامی است.");
        return result;
    }
}
