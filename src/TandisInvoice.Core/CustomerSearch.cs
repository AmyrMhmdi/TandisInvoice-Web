using System.Text;

namespace TandisInvoice.Core;

// In-memory V1.1.3 read behavior; persisted customers are never modified.
public static class CustomerSearch
{
    private static readonly IComparer<string> NameOrder = Comparer<string>.Create(CompareNames);

    public static IReadOnlyList<Customer> Search(IEnumerable<Customer> customers, string? search = "")
    {
        ArgumentNullException.ThrowIfNull(customers);
        var key = PersianInput.SearchKey(search).ToUpperInvariant();
        return customers
            .Where(customer => key.Length == 0 || Matches(customer.Name, key)
                || Matches(customer.NationalIdentifier, key) || Matches(customer.EconomicNumber, key))
            .OrderBy(customer => customer.Name, NameOrder)
            .ThenBy(customer => customer.Id)
            .Select(customer => customer with
            {
                Name = customer.Name ?? "", PersonType = customer.PersonType ?? "",
                NationalIdentifier = customer.NationalIdentifier ?? "",
                EconomicNumber = customer.EconomicNumber ?? "", PostalCode = customer.PostalCode ?? "",
                Province = customer.Province ?? "", County = customer.County ?? "", City = customer.City ?? "",
                Address = customer.Address ?? "", Phone = customer.Phone ?? "", Notes = customer.Notes ?? ""
            })
            .ToArray();
    }

    private static bool Matches(string? value, string key) =>
        PersianInput.SearchKey(value).ToUpperInvariant().Contains(key, StringComparison.Ordinal);

    private static int CompareNames(string? left, string? right)
    {
        // SQLite NOCASE folds only ASCII A-Z and compares UTF-8 bytes.
        // Embedded NUL stops content comparison; full byte lengths then break ties.
        var x = Encoding.UTF8.GetBytes(left ?? "");
        var y = Encoding.UTF8.GetBytes(right ?? "");
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var a = FoldAscii(x[i]);
            var b = FoldAscii(y[i]);
            if (a != b) return a.CompareTo(b);
            if (a == 0) break;
        }
        return x.Length.CompareTo(y.Length);
    }

    private static byte FoldAscii(byte value) =>
        value >= (byte)'A' && value <= (byte)'Z' ? (byte)(value + ('a' - 'A')) : value;
}
