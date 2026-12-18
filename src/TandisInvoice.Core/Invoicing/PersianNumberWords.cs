namespace TandisInvoice.Core.Invoicing;

public static class PersianNumberWords
{
    private static readonly string[] Small = ["", "یک", "دو", "سه", "چهار", "پنج", "شش", "هفت", "هشت", "نه", "ده", "یازده", "دوازده", "سیزده", "چهارده", "پانزده", "شانزده", "هفده", "هجده", "نوزده"];
    private static readonly string[] Tens = ["", "", "بیست", "سی", "چهل", "پنجاه", "شصت", "هفتاد", "هشتاد", "نود"];
    private static readonly string[] Hundreds = ["", "صد", "دویست", "سیصد", "چهارصد", "پانصد", "ششصد", "هفتصد", "هشتصد", "نهصد"];
    private static readonly string[] Scales = ["", "هزار", "میلیون", "میلیارد", "تریلیون", "کوادریلیون", "کوینتیلیون"];
    public static string ToWords(long value)
    {
        if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        if (value == 0) return "صفر";
        var parts = new List<string>();
        for (var scale = 0; value > 0; scale++, value /= 1000)
        {
            var chunk = (int)(value % 1000);
            if (chunk == 0) continue;
            var words = new List<string>();
            if (chunk >= 100) words.Add(Hundreds[chunk / 100]);
            chunk %= 100;
            if (chunk >= 20) { words.Add(Tens[chunk / 10]); chunk %= 10; }
            if (chunk > 0) words.Add(Small[chunk]);
            parts.Insert(0, string.Join(" و ", words) + (scale > 0 ? " " + Scales[scale] : ""));
        }
        return string.Join(" و ", parts);
    }
    public static string ToRials(long value) => ToWords(value) + " ریال";
}
