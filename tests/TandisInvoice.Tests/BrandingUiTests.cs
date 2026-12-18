using System.Windows.Controls;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TandisInvoice.App;

namespace TandisInvoice.Tests;

public sealed class BrandingUiTests
{
    [Fact]
    public void SuppliedPngIsPackagedDecodedAndUsedWithoutStretching()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var window=new MainWindow(db.Paths);
        try
        {
            await window.CurrentPageLoad;
            var icon=Assert.IsAssignableFrom<BitmapFrame>(window.Icon);
            Assert.EndsWith("TandisInvoice.ico",icon.ToString());
            var resource=Application.GetResourceStream(new Uri("/TandisInvoice.App;component/Assets/TandisInvoice.ico",UriKind.Relative));Assert.NotNull(resource);
            using(var stream=resource.Stream)
            {
                var decoder=new IconBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                Assert.Equal(new[]{16,24,32,48,64,128,256},decoder.Frames.Select(f=>f.PixelWidth));Assert.All(decoder.Frames,f=>Assert.Equal(f.PixelWidth,f.PixelHeight));
            }
            foreach(var name in new[]{"HeaderLogo","DashboardLogo"})
            {
                var image=Assert.IsType<Image>(window.FindName(name));var source=Assert.IsAssignableFrom<BitmapSource>(image.Source);
                Assert.EndsWith("TandisBetonMarkazi-Logo.png",source.ToString());
                Assert.True(source.PixelWidth>0);Assert.True(source.PixelHeight>0);Assert.Equal(Stretch.Uniform,image.Stretch);
            }
        }
        finally {window.Close();}
    });
}
