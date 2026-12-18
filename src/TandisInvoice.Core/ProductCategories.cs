namespace TandisInvoice.Core;

public static class ProductCategories
{
    public const string Concrete = "قطعات بتنی";
    public const string Temporary = "کالای موقت";
    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[] { Concrete, Temporary });
    public static bool IsValid(string? category) => category is Concrete or Temporary;
}
