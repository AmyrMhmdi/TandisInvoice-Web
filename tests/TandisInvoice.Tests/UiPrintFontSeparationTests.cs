using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TandisInvoice.App.Controls;

namespace TandisInvoice.Tests;

public sealed class UiPrintFontSeparationTests
{
    [Theory]
    [InlineData(400)][InlineData(600)][InlineData(700)]
    public void EmbeddedUiFacesResolvePersianLatinAndDigitsWithoutInstallation(int weight)=>WpfTest.Run(()=>
    {
        var typeface=new Typeface(AppTypography.Family,FontStyles.Normal,FontWeight.FromOpenTypeWeight(weight),FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var glyph));
        Assert.Contains(glyph.FamilyNames.Values,name=>name.Contains("Vazirmatn",StringComparison.Ordinal));
        Assert.Equal(weight,glyph.Weight.ToOpenTypeWeight());
        Assert.Contains("tandisinvoice.app",glyph.FontUri.AbsoluteUri.ToLowerInvariant());
        foreach(var character in "فاکتور خریدار مبلغ نهایی 0123456789۱۲۳۴۵۶۷۸۹IR")
            Assert.True(glyph.CharacterToGlyphMap.ContainsKey(character),$"Missing glyph {character}");
        Assert.Equal("B Nazanin, Tahoma",AppTypography.PrintFamily.Source);
        Assert.NotEqual(AppTypography.Family,AppTypography.PrintFamily);
        return Task.CompletedTask;
    });

    [Fact]
    public void PackagedLicenseAndSharedUiStylesAreAvailable()=>WpfTest.Run(()=>
    {
        // Initialize WPF's pack URI handling without creating an Application/window.
        _=System.Windows.Navigation.BaseUriHelper.GetBaseUri(new DependencyObject());
        foreach(var notice in new[]{"OFL.txt","AUTHORS.txt"})
        {
            var uri=new Uri("pack://application:,,,/TandisInvoice.App;component/Assets/Fonts/Vazirmatn/"+notice);
            using var stream=Application.GetResourceStream(uri)!.Stream;
            Assert.True(stream.Length>100);
        }
        var styles=new ResourceDictionary {Source=new Uri("pack://application:,,,/TandisInvoice.App;component/Styles.xaml")};
        foreach(var type in new[]{typeof(Button),typeof(TextBox),typeof(ComboBox),typeof(CheckBox),typeof(DataGrid),typeof(Label),typeof(ToolTip),typeof(ContextMenu),typeof(MenuItem)})
            Assert.Contains(((Style)styles[type]).Setters.OfType<Setter>(),s=>s.Property==Control.FontFamilyProperty && Equals(s.Value,AppTypography.Family));
        return Task.CompletedTask;
    });
}
