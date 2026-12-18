using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Xps.Packaging;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class InvoicePrint971Tests(ITestOutputHelper output)
{
    private static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
    {if(root is T value)yield return value;for(var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++)foreach(var child in All<T>(VisualTreeHelper.GetChild(root,n)))yield return child;}
    private static string Text(TextBlock value)=>new TextRange(value.ContentStart,value.ContentEnd).Text;
    private static Rect Bounds(FrameworkElement value,Visual parent)=>value.TransformToAncestor(parent).TransformBounds(new Rect(value.RenderSize));
    private static Rect Characters(TextBlock text,Visual parent)
    {
        var result=Rect.Empty;
        for(var position=text.ContentStart;position is not null && position.CompareTo(text.ContentEnd)<0;position=position.GetPositionAtOffset(1,LogicalDirection.Forward))
        {
            var rect=position.GetCharacterRect(LogicalDirection.Forward);
            if(!rect.IsEmpty)result.Union(text.TransformToAncestor(parent).TransformBounds(rect));
        }
        return result;
    }
    private static InvoiceDocument Invoice(int count,string type="Legal")
    {
        var invoice=new InvoiceDocument {InvoiceNumber="2145",Status=InvoiceStatus.Issued,TaxBasisPoints=1000,
            CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="فروشنده نمونه",NationalIdentifier="00123456789",Province="تهران",City="شهر نمونه",PostalCode="0012345678",Address="دفتر مرکزی در نشانی ثبت‌شده",Phone="02111111111",IBAN="IR001234567890123456789012",CardNumber="0012345678901234",BankName="بانک نمونه"}),
            Customer=new() {Name="خریدار نمونه",PersonType=type,NationalIdentifier="00987654321",Province="تهران",City="شهر خریدار",PostalCode="0098765432",Address="نشانی تحویل خریدار",Phone="02122222222",County="شهرستان محفوظ"},
            Notes="یادداشت نمونه سفارش",Items=Enumerable.Range(1,count).Select(i=>new InvoiceLine {ProductName="محصول نمونه "+i,ProductCode="",Unit="متر مربع",QuantityMicros=105500000,UnitPriceRials=1850000}).ToArray()};
        invoice.Totals=InvoiceCalculator.Calculate(invoice);return invoice;
    }

    [Theory]
    [InlineData(1,1)][InlineData(2,1)][InlineData(7,2)][InlineData(13,3)]
    public void BodyFrameExcludesRightAlignedTitleAndBankAndCodeDividerRemainsContinuous(int count,int expected)=>WpfTest.Run(()=>
    {
        var invoice=Invoice(count);var before=JsonSerializer.Serialize(invoice);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);
        output.WriteLine($"Items={count}; pages={layout.Pages.Count}; header={layout.HeaderHeight}; body={layout.BodyHeight}");Assert.Equal(expected,layout.Pages.Count);
        Assert.Equal(1,layout.Pages.SelectMany(p=>p.Pieces).Count(p=>p.Kind=="totals"));Assert.Equal(1,layout.Pages.SelectMany(p=>p.Pieces).Count(p=>p.Kind=="signatures"));
        Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="totals");Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="signatures");
        for(var n=0;n<layout.Pages.Count;n++)
        {
            var page=layout.Document.Pages[n].Child;var frame=All<Border>(page).Single(b=>b.Name=="InvoiceFrame");var frameBounds=Bounds(frame,page);
            var title=All<TextBlock>(page).Single(t=>t.Text=="صورتحساب فروش کالا و خدمات");var titleBounds=Bounds(title,page);
            Assert.True(titleBounds.Bottom<=frameBounds.Top+.1);Assert.True(title.FontSize>=26);Assert.Equal(FontWeights.Bold,title.FontWeight);
            var caret=title.TransformToAncestor(page).TransformBounds(title.ContentStart.GetCharacterRect(LogicalDirection.Forward));
            Assert.InRange(InvoicePrintDocument.PaperWidth-layout.Margins.Right-caret.Right,6,18);
            foreach(var heading in new[]{"مشخصات فروشنده","مشخصات خریدار","مشخصات کالا یا خدمات مورد معامله"})
            {var block=All<TextBlock>(page).Single(t=>t.Text==heading);Assert.True(block.FontSize>=20);Assert.Equal(FontWeights.Bold,block.FontWeight);}
            foreach(var divider in All<Rectangle>(page).Where(r=>Equals(r.Tag,"CodeDescriptionDivider")))
            {
                var row=(Grid)divider.Parent;var code=row.Children.OfType<Border>().Single(b=>Grid.GetColumn(b)==1);var description=row.Children.OfType<Border>().Single(b=>Grid.GetColumn(b)==2);
                var line=Bounds(divider,page);Assert.InRange(line.Width,.9,1.1);Assert.Equal(row.ActualHeight,line.Height,2);
                Assert.InRange(Math.Abs(line.Right-Bounds(description,page).Right),0,1.1);Assert.InRange(Math.Abs(line.Right-Bounds(code,page).Left),0,1.1);
            }
        }
        var last=layout.Document.Pages[^1].Child;var bank=All<TextBlock>(last).Single(t=>Text(t)==model.BankPaymentInstruction);
        Assert.Equal(new Thickness(0),((Border)bank.Parent).BorderThickness);
        Assert.True(Bounds(bank,last).Top>=Bounds(All<Border>(last).Single(b=>b.Name=="InvoiceFrame"),last).Bottom);
        Assert.Equal(before,JsonSerializer.Serialize(invoice));
        var root=Environment.GetEnvironmentVariable("TANDIS_DOCUMENT_QA");
        if(root is not null)
        {
            Directory.CreateDirectory(root);
            foreach(var index in new[]{0,layout.Pages.Count-1}.Distinct())
            {
                var bitmap=new RenderTargetBitmap(1123,794,96,96,PixelFormats.Pbgra32);bitmap.Render(layout.Document.Pages[index].Child);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(System.IO.Path.Combine(root,$"971-{count}-items-{index+1}.png"));png.Save(file);
            }
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("Legal")][InlineData("Natural")][InlineData("Unknown")]
    public void PartyThreeColumnsAlignWithFixedPrintedLabelsRegardlessOfPersonType(string type)=>WpfTest.Run(()=>
    {
        var invoice=Invoice(1,type);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);var page=layout.Document.Pages[0].Child;
        Assert.Contains(All<TextBlock>(page),t=>Text(t)=="نام شخص حقوقی:  فروشنده نمونه");
        Assert.Contains(All<TextBlock>(page),t=>Text(t)=="نام شخص حقوقی / حقیقی:  خریدار نمونه");Assert.DoesNotContain(All<TextBlock>(page),t=>Text(t).Contains("شهرستان",StringComparison.Ordinal));
        var ids=All<TextBlock>(page).Where(t=>Text(t).StartsWith("شناسه ملی:",StringComparison.Ordinal) || Text(t).StartsWith("کد ملی:",StringComparison.Ordinal)).OrderBy(t=>Bounds(t,page).Top).ToArray();
        var postal=All<TextBlock>(page).Where(t=>Text(t).StartsWith("کد پستی:",StringComparison.Ordinal)).OrderBy(t=>Bounds(t,page).Top).ToArray();
        var phones=All<TextBlock>(page).Where(t=>Text(t).StartsWith("تلفن:",StringComparison.Ordinal)).OrderBy(t=>Bounds(t,page).Top).ToArray();
        Assert.Equal(2,ids.Length);Assert.Equal(2,postal.Length);Assert.Equal(2,phones.Length);
        for(var n=0;n<2;n++)
        {
            Assert.Equal(Bounds(ids[n],page).Right,Bounds(postal[n],page).Right,2);
            var available=InvoicePrintDocument.PaperWidth-layout.Margins.Left-layout.Margins.Right;
            Assert.InRange(Bounds(ids[n],page).Right,layout.Margins.Left+available*.59,layout.Margins.Left+available*.61);
            Assert.InRange(Bounds(phones[n],page).Left-layout.Margins.Left,16,18);
            var party=(StackPanel)((Grid)((Grid)ids[n].Parent).Parent).Parent;
            var rows=party.Children.OfType<Grid>().ToArray();Assert.Equal(3,rows.Length);
            Assert.All(rows,row=>Assert.Equal(new[]{4d,2d,4d},row.ColumnDefinitions.Select(c=>c.Width.Value)));
            Assert.Equal(1,Grid.GetColumn((Grid)ids[n].Parent));Assert.Equal(1,Grid.GetColumn(postal[n]));Assert.Same(rows[2],postal[n].Parent);Assert.Same(rows[2],phones[n].Parent);Assert.Equal(2,Grid.GetColumn(phones[n]));
            Assert.All(new[]{rows[0],rows[1]},row=>Assert.DoesNotContain(row.Children.OfType<FrameworkElement>(),cell=>Grid.GetColumn(cell)==2));
            var city=rows[1].Children.OfType<TextBlock>().Single(t=>Text(t).StartsWith("شهر:",StringComparison.Ordinal));
            Assert.Equal(1,Grid.GetColumn(city));Assert.InRange((Bounds(city,page).Left+Bounds(city,page).Right)/2,layout.Margins.Left+available*.49,layout.Margins.Left+available*.51);
            Assert.Equal(TextAlignment.Center,phones[n].TextAlignment);
            foreach(var centered in new[]{ids[n],city,postal[n]})
            {
                Assert.Equal(TextAlignment.Left,centered.TextAlignment);var characters=Characters(centered,page);
                Assert.InRange(Math.Abs(characters.Right-Characters(ids[n],page).Right),0,3);
            }
            var phoneCharacters=Characters(phones[n],page);var phoneBounds=Bounds(phones[n],page);
            Assert.InRange(Math.Abs((phoneCharacters.Left+phoneCharacters.Right)/2-(phoneBounds.Left+phoneBounds.Right)/2),0,3);
            Assert.Equal(22,Bounds(city,page).Top-Bounds(ids[n],page).Top,2);Assert.Equal(22,Bounds(postal[n],page).Top-Bounds(city,page).Top,2);
            Assert.All(rows.SelectMany(row=>All<TextBlock>(row)),cell=>{Assert.Equal(FlowDirection.RightToLeft,cell.FlowDirection);Assert.True(cell.ActualHeight<=rows[0].ActualHeight);});
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1,1)][InlineData(2,1)][InlineData(13,3)]
    public void HeaderRefinementsKeepIdentityHeightPartySectionsAndPaginationUnchanged(int count,int expected)=>WpfTest.Run(()=>
    {
        var invoice=Invoice(count);var before=JsonSerializer.Serialize(invoice);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        Assert.Equal(expected,layout.Pages.Count);Assert.Equal(346,layout.HeaderHeight);Assert.Equal(360,layout.BodyHeight);
        foreach(var entry in layout.Document.Pages.Select((page,index)=>(page.Child,index)))
        {
            var page=entry.Child;var title=All<TextBlock>(page).Single(t=>t.Text=="صورتحساب فروش کالا و خدمات");Assert.Equal(28,title.FontSize);Assert.Equal(FontWeights.Bold,title.FontWeight);
            var identity=(Grid)title.Parent;Assert.Equal(36,identity.ActualHeight);var numberDate=identity.Children.OfType<StackPanel>().Single();var number=(TextBlock)numberDate.Children[0];var date=(TextBlock)numberDate.Children[1];
            Assert.Equal(4,Bounds(date,page).Top-Bounds(number,page).Bottom,2);Assert.Equal(16,number.LineHeight);Assert.Equal(16,date.LineHeight);
            foreach(var heading in new[]{"مشخصات فروشنده","مشخصات خریدار"})
            {
                var label=All<TextBlock>(page).Single(t=>t.Text==heading);var section=(Border)((StackPanel)label.Parent).Parent;
                Assert.Equal(94,section.ActualHeight);Assert.Equal(new Thickness(1),section.BorderThickness);
                var party=(StackPanel)((StackPanel)label.Parent).Children[1];
                foreach(var field in All<TextBlock>(party))
                {
                    var runs=field.Inlines.OfType<Run>().ToArray();Assert.Equal(2,runs.Length);Assert.Equal(FontWeights.Normal,runs[0].FontWeight);Assert.EndsWith(":  ",runs[0].Text);Assert.Equal(FontWeights.Bold,runs[1].FontWeight);Assert.Equal(AppTypography.PrintFamily,field.FontFamily);
                    Assert.Equal(16,field.LineHeight);Assert.Equal(2,field.Margin.Top);Assert.Equal(2,field.Margin.Bottom);
                }
            }
            var pageNumber=All<TextBlock>(page).Single(t=>t.Text==$"{entry.index+1}/{expected}");Assert.Equal(16,pageNumber.FontSize);Assert.Equal(19,pageNumber.LineHeight);
            Assert.Equal(layout.Margins.Left,Bounds(pageNumber,page).Left,2);Assert.True(Bounds(pageNumber,page).Bottom<InvoicePrintDocument.PaperHeight-layout.Margins.Bottom);
        }
        Assert.All(layout.Pages,p=>Assert.InRange(p.Pieces.Count(piece=>piece.Kind=="item"),1,6));
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void MissingInformationIsNeverEmphasizedAsAnActualSnapshotValue()=>WpfTest.Run(()=>
    {
        var invoice=Invoice(1);invoice.Customer.City="";invoice.Customer.PostalCode="";var before=JsonSerializer.Serialize(invoice);
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));var placeholders=All<TextBlock>(layout.Document.Pages[0].Child)
            .Where(t=>Text(t).StartsWith("شهر:",StringComparison.Ordinal) || Text(t).StartsWith("کد پستی:",StringComparison.Ordinal))
            .SelectMany(t=>t.Inlines.OfType<Run>()).Where(run=>run.Text=="ثبت نشده").ToArray();
        Assert.Equal(2,placeholders.Length);Assert.All(placeholders,run=>Assert.Equal(FontWeights.Normal,run.FontWeight));
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void PrintedIdentifierCaptionHasNoUnsupportedCombiningMarkOrMissingGlyphAndSnapshotsStayIntact()=>WpfTest.Run(()=>
    {
        var invoice=Invoice(1);var before=JsonSerializer.Serialize(invoice);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);
        var face=new Typeface(AppTypography.PrintFamily,FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
        if(face.TryGetGlyphTypeface(out var font))output.WriteLine("U+0654 available in resolved face: "+font.CharacterToGlyphMap.ContainsKey(0x0654));
        Assert.Contains(model.SellerFields,f=>f.Label=="شناسهٔ ملی"); // Shared/stored labels and values are not normalized away.
        var labels=All<TextBlock>(layout.Document.Pages[0].Child).Where(t=>Text(t).StartsWith("شناسه ملی:",StringComparison.Ordinal)).ToArray();Assert.Equal(2,labels.Length);
        var file=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"Tandis971-"+Guid.NewGuid().ToString("N")+".xps");
        try
        {
            using(var xps=new XpsDocument(file,FileAccess.ReadWrite))XpsDocument.CreateXpsDocumentWriter(xps).Write(layout.Document.DocumentPaginator);
            using var read=new XpsDocument(file,FileAccess.Read);var paginator=read.GetFixedDocumentSequence().DocumentPaginator;var page=paginator.GetPage(0);var root=(FrameworkElement)page.Visual;
            root.Measure(page.Size);root.Arrange(new Rect(page.Size));root.UpdateLayout();
            var glyphs=All<Glyphs>(root).Where(g=>(g.UnicodeString ?? "").Contains("شناسه",StringComparison.Ordinal)).ToArray();Assert.NotEmpty(glyphs);
            foreach(var glyph in glyphs)
            {Assert.DoesNotContain('\u0654',glyph.UnicodeString);Assert.DoesNotContain((ushort)0,glyph.ToGlyphRun()!.GlyphIndices);Assert.Contains(glyph.ToGlyphRun()!.GlyphTypeface.FamilyNames.Values,f=>f.Contains(AppTypography.HasNazanin ? "Nazanin" : "Tahoma",StringComparison.OrdinalIgnoreCase));}
        }
        finally {File.Delete(file);}
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void SaleCaptionChoicesNotesAndSignatureInsetsAreBalancedWithoutChangingSaleType()=>WpfTest.Run(()=>
    {
        var invoice=Invoice(2);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));var page=layout.Document.Pages[^1].Child;
        var caption=All<TextBlock>(page).Single(t=>t.Text=="شرایط و نحوه فروش: ");var termsBorder=(Border)((Grid)caption.Parent).Parent;
        var leading=caption.TransformToAncestor(page).TransformBounds(caption.ContentStart.GetCharacterRect(LogicalDirection.Forward));
        Assert.InRange(Bounds(termsBorder,page).Right-leading.Right,5,15);
        var cash=All<TextBlock>(page).Single(t=>t.Text=="نقدی");var credit=All<TextBlock>(page).Single(t=>t.Text=="غیر نقدی");
        Assert.True(Bounds(credit,page).Right+12<Bounds(cash,page).Left);Assert.True(Bounds(cash,page).Right+12<Bounds(caption,page).Left);
        Assert.Equal(Brushes.Black,All<Border>(page).Single(b=>Equals(b.Tag,"نقدی")).Background);
        Assert.Equal(Brushes.White,All<Border>(page).Single(b=>Equals(b.Tag,"غیر نقدی")).Background);
        var notes=All<TextBlock>(page).Single(t=>t.Text.StartsWith("توضیحات:",StringComparison.Ordinal));var noteBounds=Bounds(notes,page);var noteCell=Bounds((Border)notes.Parent,page);
        Assert.Equal(VerticalAlignment.Center,notes.VerticalAlignment);Assert.InRange(Math.Abs((noteBounds.Top+noteBounds.Bottom-noteCell.Top-noteCell.Bottom)/2),0,1);
        foreach(var signature in All<TextBlock>(page).Where(t=>t.Text.StartsWith("مهر و امضای",StringComparison.Ordinal)))
        {var cell=(Border)signature.Parent;Assert.True(cell.Padding.Top>=6 && cell.Padding.Right>=6);Assert.Equal(VerticalAlignment.Top,signature.VerticalAlignment);}
        return Task.CompletedTask;
    });
}
