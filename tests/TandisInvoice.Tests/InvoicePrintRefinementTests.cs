using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class InvoicePrintRefinementTests(ITestOutputHelper output)
{
    private static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
    {if(root is T value)yield return value;for(var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++)foreach(var child in All<T>(VisualTreeHelper.GetChild(root,n)))yield return child;}
    private static string Content(TextBlock block)=>new TextRange(block.ContentStart,block.ContentEnd).Text;
    private static InvoiceDocument Invoice(int count)=>new()
    {
        InvoiceNumber="2129",Status=InvoiceStatus.Issued,TaxBasisPoints=1000,
        CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="شرکت نمونه",NationalIdentifier="00123456789",Province="تهران فروشنده",City="شهر فروشنده",PostalCode="0011111111",Address="نشانی ثبت‌شده فروشنده",Phone="02111111111"}),
        Customer=new() {Name="خریدار نمونه",PersonType="Natural",NationalIdentifier="0012345678",Province="تهران خریدار",County="شهرستان محفوظ در داده",City="شهر خریدار",PostalCode="0022222222",Address="نشانی ثبت‌شده خریدار",Phone="02122222222"},
        Notes="یادداشت تحویل سفارش",Items=Enumerable.Range(1,count).Select(i=>new InvoiceLine {ProductName="قطعه بتنی "+i,ProductCode="",Unit="متر مربع",QuantityMicros=108500000,UnitPriceRials=1000,StoredAmounts=new(108500,0,108500,10850,119350)}).ToArray(),
        Totals=new(count*108500,0,count*108500,count*10850,count*119350)
    };
    private static Grid Item(FixedPage page,string product)=>All<Grid>(page).First(g=>g.ColumnDefinitions.Count==11 && g.Children.OfType<Border>().Any(b=>b.Child is TextBlock t && t.Text==product));
    private static Border Cell(Grid row,int column)=>row.Children.OfType<Border>().Single(b=>Grid.GetColumn(b)==column);
    private static double Measure(TextBlock text)=>new FormattedText(text.Text,CultureInfo.GetCultureInfo("fa-IR"),text.FlowDirection,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1).WidthIncludingTrailingWhitespace;

    [Theory]
    [InlineData(1,1)][InlineData(2,1)][InlineData(13,3)]
    public void ShortAndMultiPageDocumentsKeepFramesFontsSafeMarginsAndFullerShortPages(int count,int pages)=>WpfTest.Run(()=>
    {
        var invoice=Invoice(count);var before=JsonSerializer.Serialize(invoice);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        output.WriteLine($"Items={count}; pages={layout.Pages.Count}; header={layout.HeaderHeight}; body={layout.BodyHeight}; used={string.Join(',',layout.Pages.Select(p=>p.UsedHeight))}");
        Assert.Equal(pages,layout.Pages.Count);Assert.Equal(64,layout.Margins.Left);Assert.Equal(32,layout.Margins.Top);
        if(count<=2)Assert.InRange(layout.BodyHeight-layout.Pages[0].UsedHeight,0,80);
        for(var n=0;n<layout.Pages.Count;n++)
        {
            var page=layout.Document.Pages[n].Child;var frame=All<Border>(page).Single(b=>b.Name=="InvoiceFrame");
            Assert.Equal(new Thickness(1),frame.BorderThickness);Assert.Equal(Brushes.Black,frame.BorderBrush);
            var top=FixedPage.GetTop(frame)-layout.Margins.Top;var banking=layout.Pages[n].Pieces.Where(p=>p.Kind=="bank").Sum(p=>p.Height);
            Assert.Equal(layout.HeaderHeight+layout.Pages[n].UsedHeight-top-banking,frame.ActualHeight,3);
            Assert.Equal(InvoicePrintDocument.PaperWidth-layout.Margins.Left-layout.Margins.Right,frame.ActualWidth,3);
            Assert.All(All<TextBlock>(page),t=>Assert.Equal(AppTypography.PrintFamily,t.FontFamily));
            foreach(var text in All<TextBlock>(page))
            {
                var bounds=text.TransformToAncestor(page).TransformBounds(new Rect(text.RenderSize));
                Assert.True(bounds.Left>=layout.Margins.Left-.1 && bounds.Right<=InvoicePrintDocument.PaperWidth-layout.Margins.Right+.1,$"Text outside frame: {Content(text)} {bounds}");
            }
            var numbering=All<TextBlock>(page).Single(t=>t.Text==$"{n+1}/{pages}");Assert.Equal(16,numbering.FontSize);Assert.Equal(TextAlignment.Left,numbering.TextAlignment);
        }
        var path=Environment.GetEnvironmentVariable("TANDIS_DOCUMENT_QA");
        if(path is not null)
        {
            Directory.CreateDirectory(path);var image=new RenderTargetBitmap(1123,794,96,96,PixelFormats.Pbgra32);image.Render(layout.Document.Pages[0].Child);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(path,count+"-items.png"));encoder.Save(file);
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void PartyRowsUseRequestedOrderAndPrintedLabelsWithoutChangingSnapshots()=>WpfTest.Run(()=>
    {
        var invoice=Invoice(2);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);var page=layout.Document.Pages[0].Child;
        var text=string.Join('\n',All<TextBlock>(page).Select(Content));Assert.DoesNotContain("شهرستان",text);Assert.Contains("شهرستان",invoice.Customer.County);
        Assert.Contains("نام شخص حقوقی:  شرکت نمونه",text);Assert.Contains("نام شخص حقوقی / حقیقی:  خریدار نمونه",text);
        Assert.Contains("نشانی دفتر مرکزی:  نشانی ثبت‌شده فروشنده",text);
        foreach(var caption in new[]{"مشخصات فروشنده","مشخصات خریدار","مشخصات کالا یا خدمات مورد معامله"})
        {var block=All<TextBlock>(page).Single(t=>t.Text==caption);Assert.Equal(FontWeights.Bold,block.FontWeight);Assert.True(block.FontSize>AppTypography.PrintSize);}
        Assert.True(All<TextBlock>(page).Single(t=>t.Text=="صورتحساب فروش کالا و خدمات").FontSize>20);
        foreach(var province in All<TextBlock>(page).Where(t=>t.Text.StartsWith("نشانی کامل استان:",StringComparison.Ordinal)))
        {
            var geography=Assert.IsType<Grid>(province.Parent);var cells=geography.Children.OfType<TextBlock>().OrderBy(Grid.GetColumn).Select(Content).ToArray();
            Assert.Equal(2,cells.Length);Assert.StartsWith("نشانی کامل استان:",cells[0]);Assert.StartsWith("شهر:",cells[1]);
            var party=Assert.IsType<StackPanel>(geography.Parent);Assert.Equal(3,party.Children.Count);Assert.Same(geography,party.Children[1]);
            Assert.All(party.Children.OfType<Grid>(),row=>Assert.True(row.ActualHeight>=20));
        }
        foreach(var block in All<TextBlock>(page).Where(t=>t.Text.StartsWith("توضیحات:",StringComparison.Ordinal) || t.Text.StartsWith("مهر و امضای",StringComparison.Ordinal)))
        {
            Assert.Equal(TextAlignment.Left,block.TextAlignment);Assert.Equal(block.Text.StartsWith("توضیحات:",StringComparison.Ordinal) ? VerticalAlignment.Center : VerticalAlignment.Top,block.VerticalAlignment);Assert.Equal(FlowDirection.RightToLeft,block.FlowDirection);
            // Check the physical leading character on the page, not merely the RTL enum.
            var start=block.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            var caret=block.TransformToAncestor(page).TransformBounds(start);
            var bounds=block.TransformToAncestor(page).TransformBounds(new Rect(block.RenderSize));
            Assert.InRange(bounds.Right-caret.Right,-1,15);
        }
        Assert.True(layout.Pages[^1].Pieces.Single(p=>p.Kind=="notes").FullHeight>=36);
        Assert.True(layout.Pages[^1].Pieces.Single(p=>p.Kind=="signatures").FullHeight>=126);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("1,234.5","1234.5")][InlineData("۱۰۸٫۵","108.5")][InlineData("عدد تأیید نشده","عدد تأیید نشده")]
    public void ItemValuesAreCenteredPaddedAndQuantitySeparatorsDoNotChangeDecimalValues(string quantity,string expected)=>WpfTest.Run(()=>
    {
        var invoice=Invoice(1);var source=InvoiceDetailPresentation.FromDocument(invoice);
        var model=new InvoiceDetailPresentation {Items=[source.Items[0] with {Quantity=quantity}],Totals=source.Totals,AmountWords=source.AmountWords};
        var layout=new InvoicePrintDocument(model);var row=Item(layout.Document.Pages[0].Child,source.Items[0].Product);
        Assert.Equal(11,row.ColumnDefinitions.Count);Assert.Equal("",((TextBlock)Cell(row,1).Child).Text);
        Assert.Equal(expected,((TextBlock)Cell(row,3).Child).Text);
        foreach(var border in row.Children.OfType<Border>())
        {var block=(TextBlock)border.Child;Assert.Equal(TextAlignment.Center,block.TextAlignment);Assert.Equal(VerticalAlignment.Center,block.VerticalAlignment);Assert.True(border.Padding.Left>=4 && border.Padding.Top>=2);}
        Assert.DoesNotContain("ریال",layout.EffectiveColumnTitles[5]);Assert.DoesNotContain("ریال",layout.EffectiveColumnTitles[6]);
        Assert.Contains("ریال",layout.EffectiveColumnTitles[10]);
        foreach(var c in new[]{5,6})Assert.DoesNotContain("ریال",((TextBlock)Cell(row,c).Child).Text);
        Assert.Equal(quantity,model.Items[0].Quantity);return Task.CompletedTask;
    });

    [Fact]
    public void DescriptionFitsOnlyWithModestReadableReductionAndLongerTextWrapsWithoutTruncation()=>WpfTest.Run(()=>
    {
        var invoice=Invoice(1);var initial=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        var cell=Cell(Item(initial.Document.Pages[0].Child,invoice.Items[0].ProductName),2);var available=cell.ActualWidth-10;
        var candidate=string.Concat(Enumerable.Repeat("قطعه بتنی ",12));
        var probe=new TextBlock {Text=candidate,FontFamily=AppTypography.PrintFamily,FontSize=AppTypography.PrintSize,FontWeight=FontWeights.Bold,FlowDirection=FlowDirection.RightToLeft};
        while(Measure(probe)>available*1.08)probe.Text=probe.Text[..^1];
        invoice.Items[0].ProductName=probe.Text;var fitted=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        var description=(TextBlock)Cell(Item(fitted.Document.Pages[0].Child,probe.Text),2).Child;
        Assert.Equal(TextWrapping.NoWrap,description.TextWrapping);Assert.InRange(description.FontSize,AppTypography.PrintSize-2,AppTypography.PrintSize);
        Assert.True(Measure(description)<=description.ActualWidth+.1);
        invoice.Items[0].ProductName="شرح سفارشی حمل و خدمات پروژه در محل تحویل";
        var wrapped=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));description=(TextBlock)Cell(Item(wrapped.Document.Pages[0].Child,invoice.Items[0].ProductName),2).Child;
        Assert.Equal(TextWrapping.Wrap,description.TextWrapping);Assert.Equal(invoice.Items[0].ProductName,description.Text);Assert.InRange(description.ActualHeight,36,72);
        return Task.CompletedTask;
    });
}
