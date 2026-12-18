using System.Globalization;
namespace TandisInvoice.Core.Invoicing;

public static class FinalAmountDisplay
{
    // One rial is exactly one tenth of a toman. This is presentation only, never stored money.
    public static decimal Tomans(long rials)
    {
        if (rials < 0) throw new ArgumentOutOfRangeException(nameof(rials));
        return rials / 10m;
    }
    public static string TomanNumber(long rials) => Tomans(rials).ToString("#,0.#", CultureInfo.InvariantCulture);
    public static string TomanWords(long rials)
    {
        Tomans(rials);
        var whole = rials / 10; var tenth = rials % 10;
        return PersianNumberWords.ToWords(whole) + (tenth == 0 ? "" : " و " + PersianNumberWords.ToWords(tenth) + " دهم") + " تومان";
    }
}
