using System.Windows.Media;

namespace TandisInvoice.App.Controls;

// UI fonts are application resources; invoice typography is deliberately independent.
public static class AppTypography
{
    public static FontFamily Family { get; } = CreateUiFamily();
    private static FontFamily CreateUiFamily()
    {
        // Register WPF's pack URI parser even when typography is used before a window.
        _=System.Windows.Navigation.BaseUriHelper.GetBaseUri(new System.Windows.DependencyObject());
        return new(new Uri("pack://application:,,,/TandisInvoice.App;component/"),
            "./Assets/Fonts/Vazirmatn/#Vazirmatn, Tahoma");
    }
    public static FontFamily PrintFamily { get; } = new("B Nazanin, Tahoma");
    public static bool HasNazanin { get; } = Fonts.SystemFontFamilies.Any(font =>
        font.Source.Equals("B Nazanin", StringComparison.OrdinalIgnoreCase) ||
        font.FamilyNames.Values.Any(name => name.Equals("B Nazanin", StringComparison.OrdinalIgnoreCase)));
    public static double BodySize => 16;
    public static double PrintSize => HasNazanin ? 16 : 13;
    public static double PrintHeaderSize => HasNazanin ? 14 : 12;
}
