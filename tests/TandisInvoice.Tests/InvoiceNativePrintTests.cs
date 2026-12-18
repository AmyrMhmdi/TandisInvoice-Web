using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps.Packaging;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class InvoiceNativePrintTests
{
    [Theory]
    [InlineData(1)][InlineData(7)]
    public void OnlyExposedFrameCornersChangePixelsAndInternalBordersStaySquare(int count)=>WpfTest.Run(()=>
    {
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(Sample(count)));
        foreach(var page in layout.Document.Pages.Select(p=>p.Child))
        {
            Assert.Null(page.Clip);
            var frames=page.Children.OfType<System.Windows.Shapes.Path>().Where(p=>p.Name.StartsWith("InvoiceFrame",StringComparison.Ordinal)).ToArray();Assert.NotEmpty(frames);
            var masks=page.Children.OfType<System.Windows.Shapes.Path>().Where(p=>p.Name.StartsWith("InvoiceCornerMask",StringComparison.Ordinal)).ToArray();Assert.Equal(frames.Length,masks.Length);
            Assert.All(Descendants<Border>(page),b=>Assert.Equal(new CornerRadius(),b.CornerRadius));
            var corners=new List<Rect>();
            foreach(var frame in frames)
            {
                var ring=Assert.IsType<CombinedGeometry>(frame.Data);var outer=Assert.IsType<RectangleGeometry>(ring.Geometry1);var inner=Assert.IsType<RectangleGeometry>(ring.Geometry2);
                Assert.Equal(GeometryCombineMode.Exclude,ring.GeometryCombineMode);Assert.Equal(5.5,outer.RadiusX);Assert.Equal(5.5,outer.RadiusY);Assert.Equal(4.5,inner.RadiusX);
                Assert.Equal(new Rect(0,0,frame.Width,frame.Height),outer.Rect);Assert.Equal(new Rect(1,1,frame.Width-2,frame.Height-2),inner.Rect);Assert.Null(frame.Stroke);Assert.Equal(Colors.Black,Assert.IsType<SolidColorBrush>(frame.Fill).Color);
                Assert.True(ring.FillContains(new Point(5.5-5/Math.Sqrt(2),5.5-5/Math.Sqrt(2))));
                var left=FixedPage.GetLeft(frame);var top=FixedPage.GetTop(frame);Assert.Equal(layout.Margins.Left,left);Assert.Equal(InvoicePrintDocument.PaperWidth-layout.Margins.Left-layout.Margins.Right,frame.Width);
                foreach(var x in new[]{left,left+frame.Width-5.5})foreach(var y in new[]{top,top+frame.Height-5.5})corners.Add(new Rect(x-1,y-1,7.5,7.5));
            }
            const double scale=1.5;var width=(int)Math.Ceiling(page.Width*scale);var height=(int)Math.Ceiling(page.Height*scale);
            byte[] Render()
            {page.UpdateLayout();var image=new RenderTargetBitmap(width,height,96*scale,96*scale,PixelFormats.Pbgra32);image.Render(page);var pixels=new byte[width*height*4];image.CopyPixels(pixels,width*4,0);return pixels;}
            var rounded=Render();var controls=new List<Border>();byte[] square;
            try
            {
                foreach(var mask in masks)mask.Visibility=Visibility.Hidden;
                foreach(var frame in frames)
                {
                    frame.Visibility=Visibility.Hidden;var control=new Border {Width=frame.Width,Height=frame.Height,BorderBrush=Brushes.Black,BorderThickness=new(1),SnapsToDevicePixels=true};controls.Add(control);page.Children.Add(control);FixedPage.SetLeft(control,FixedPage.GetLeft(frame));FixedPage.SetTop(control,FixedPage.GetTop(frame));
                }
                square=Render();
            }
            finally {foreach(var control in controls)page.Children.Remove(control);foreach(var mask in masks)mask.Visibility=Visibility.Visible;foreach(var frame in frames)frame.Visibility=Visibility.Visible;page.UpdateLayout();}
            var changed=0;
            for(var i=0;i<rounded.Length;i+=4)
                if(rounded[i]!=square[i] || rounded[i+1]!=square[i+1] || rounded[i+2]!=square[i+2] || rounded[i+3]!=square[i+3])
                {changed++;var pixel=new Point((i/4%width+.5)/scale,(i/4/width+.5)/scale);Assert.True(corners.Exists(r=>r.Contains(pixel)),"Unexpected pixel change outside corners: "+pixel);}
            Assert.True(changed>0);
            foreach(var frame in frames)foreach(var x in new[]{FixedPage.GetLeft(frame)+.5,FixedPage.GetLeft(frame)+frame.Width-.5})foreach(var y in new[]{FixedPage.GetTop(frame)+.5,FixedPage.GetTop(frame)+frame.Height-.5})
            {
                var pixel=((int)(y*scale)*width+(int)(x*scale))*4;Assert.Equal(new byte[]{255,255,255,255},rounded[pixel..(pixel+4)]);
            }
        }
        return Task.CompletedTask;
    });
    [Fact]
    public void InvoiceOutputAssemblyDoesNotEmbedTBMLogo()=>Assert.DoesNotContain(typeof(CompanySettings).Assembly.GetManifestResourceNames(),name=>name.Contains("InvoiceLogo",StringComparison.Ordinal));
    [Theory]
    [InlineData(100500000,"100.5")][InlineData(110500000,"110.5")]
    public void DecimalQuantityKeepsExactTextAndUsesClearDotOnly(long quantityMicros,string expected)=>WpfTest.Run(()=>
    {
        var invoice=Sample(1);var line=invoice.Items[0] with {QuantityMicros=quantityMicros};line=line with {StoredAmounts=InvoiceCalculator.Calculate(line,invoice.TaxBasisPoints)};
        invoice=invoice with {Items=[line],Totals=InvoiceCalculator.Sum([line.StoredAmounts!])};var before=JsonSerializer.Serialize(invoice);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        var quantity=Assert.Single(Descendants<TextBlock>(layout.Document.Pages[0].Child),t=>t.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.Text=="."));
        Assert.Equal(expected,new System.Windows.Documents.TextRange(quantity.ContentStart,quantity.ContentEnd).Text);var dot=quantity.Inlines.OfType<System.Windows.Documents.Run>().Single(r=>r.Text==".");Assert.Equal("Tahoma",dot.FontFamily.Source);Assert.Equal(TextWrapping.NoWrap,quantity.TextWrapping);
        var printSize=TandisInvoice.App.Controls.AppTypography.PrintSize;Assert.Equal(TandisInvoice.App.Controls.AppTypography.HasNazanin?12.5:printSize,dot.FontSize);
        Assert.All(quantity.Inlines.OfType<System.Windows.Documents.Run>().Where(r=>r!=dot),r=>Assert.Equal(printSize,r.FontSize));
        if(TandisInvoice.App.Controls.AppTypography.HasNazanin)
        {
            double InkHeight(string family,double size)
            {
                Assert.True(new Typeface(new FontFamily(family),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal).TryGetGlyphTypeface(out var glyph));return glyph.GetGlyphOutline(glyph.CharacterToGlyphMap['.'],size,size).Bounds.Height;
            }
            var midpoint=(InkHeight("B Nazanin",printSize)+InkHeight("Tahoma",printSize))/2;
            Assert.InRange(InkHeight("Tahoma",dot.FontSize),midpoint*.95,midpoint*1.05);
        }
        var precise=line with {QuantityMicros=123456};precise=precise with {StoredAmounts=InvoiceCalculator.Calculate(precise,invoice.TaxBasisPoints)};
        var preciseDocument=invoice with {Items=[precise],Totals=InvoiceCalculator.Sum([precise.StoredAmounts!])};var preciseLayout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(preciseDocument));
        Assert.Single(Descendants<TextBlock>(preciseLayout.Document.Pages[0].Child),t=>t.Text=="0.123456" && t.FontFamily.Source==TandisInvoice.App.Controls.AppTypography.PrintFamily.Source);
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });
    private static InvoiceDocument Sample(int count)
    {
        var invoice=new InvoiceDocument {Id=1,Revision=1,InvoiceNumber="2129",Status=InvoiceStatus.Issued,TaxBasisPoints=1000,
            CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="شرکت خیالی تندیس",NationalIdentifier="00000123456",EconomicNumber="00001234",Province="استان نمونه",City="شهر نمونه",PostalCode="0000012345",Address="نشانی ساختگی فروشنده",Phone="0000000000",BankName="بانک نمونه",BankInformation="حساب ساختگی، پرداخت واقعی انجام نشود"}),
            Customer=new() {CustomerId=1,Name="مشتری خیالی آفتاب",NationalIdentifier="00000123456",EconomicNumber="00001234",Province="استان نمونه",County="شهرستان نمونه",City="شهر نمونه",PostalCode="0000012345",Address="نشانی ساختگی خریدار",Phone="0000000000"},
            Description="پروژهٔ خیالی",ContractNumber="TEST-001",Notes="یادداشت دستی نمایشی",Items=Enumerable.Range(1,count).Select(i=>new InvoiceLine {ProductId=1,ProductName="جدول بتنی ۳۰×۵۰ — نمونهٔ "+i,ProductCode="TB-000"+i+"/A",Unit="عدد",QuantityMicros=1250000,UnitPriceRials=800001,DiscountRials=1000}).ToArray()};
        invoice.Items=invoice.Items.Select(i=>i with {StoredAmounts=InvoiceCalculator.Calculate(i,invoice.TaxBasisPoints)}).ToArray();invoice.Totals=InvoiceCalculator.Calculate(invoice);return invoice;
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static string PageText(InvoicePrintDocument layout,int i)=>string.Join("\n",Descendants<TextBlock>(layout.Document.Pages[i].Child).Select(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text));
    [Theory]
    [InlineData(1,1)][InlineData(2,1)][InlineData(3,1)][InlineData(4,1)][InlineData(5,1)][InlineData(6,2)][InlineData(7,2)][InlineData(8,2)][InlineData(9,2)][InlineData(10,2)]
    public void A4LandscapePaginationRepeatsIdentityAndPartiesAndKeepsAllElevenColumns(int count,int expected)=>WpfTest.Run(()=>
    {
        var invoice=Sample(count);var before=JsonSerializer.Serialize(invoice);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);
        var earlyRender=Environment.GetEnvironmentVariable("TANDIS_PRINT_QA");
        if(earlyRender is not null && count==6) {Directory.CreateDirectory(earlyRender);var bitmap=new RenderTargetBitmap(1123,794,96,96,PixelFormats.Pbgra32);bitmap.Render(layout.Document.Pages[0].Child);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(earlyRender,"six-items-first.png"));png.Save(output);}
        Assert.True(expected==layout.Pages.Count,$"Expected {expected}, actual {layout.Pages.Count}; header {layout.HeaderHeight}; body {layout.BodyHeight}; plan {JsonSerializer.Serialize(layout.Pages)}");Assert.Equal(new Size(InvoicePrintDocument.PaperWidth,InvoicePrintDocument.PaperHeight),layout.Document.DocumentPaginator.PageSize);
        var partyRows=Descendants<StackPanel>(layout.Document.Pages[0].Child).Where(stack=>stack.Children.OfType<Grid>().Count()==3 && stack.Children.OfType<Grid>().All(row=>row.ColumnDefinitions.Count==3)).ToArray();Assert.Equal(2,partyRows.Length);
        foreach(var stack in partyRows)
        {
            var rows=stack.Children.OfType<Grid>().ToArray();
            for(var index=0;index<rows.Length;index++)
            {
                var row=rows[index];Assert.Equal(22,row.MinHeight);Assert.True(row.ActualHeight>=22);
                Assert.All(Descendants<TextBlock>(row),cell=>
                {
                    Assert.Equal(16,cell.LineHeight);Assert.Equal(2,cell.Margin.Top);Assert.Equal(2,cell.Margin.Bottom);
                    Assert.Equal(VerticalAlignment.Center,cell.VerticalAlignment);
                });
            }
        }
        Assert.All(partyRows,stack=> {Assert.IsType<StackPanel>(stack.Parent);Assert.Equal(new Thickness(),stack.Margin);});
        var expectedSplit=count switch {6=>new[]{4,2},7=>new[]{4,3},8=>new[]{5,3},9=>new[]{5,4},10=>new[]{7,3},_=>new[]{count}};
        Assert.Equal(expectedSplit,layout.Pages.Select(page=>page.Pieces.Count(p=>p.Kind=="item")));Assert.Equal(Enumerable.Range(0,count),layout.Pages.SelectMany(p=>p.Pieces).Where(p=>p.Kind=="item").Select(p=>p.ItemIndex));
        for(var p=0;p<layout.Pages.Count;p++)
        {
            var text=PageText(layout,p);Assert.Contains("2129",text);Assert.Contains(InvoiceDates.ToPersian(invoice.Date),text);Assert.Contains("شرکت خیالی تندیس",text);Assert.Contains("مشتری خیالی آفتاب",text);Assert.Contains($"{p+1}/{layout.Pages.Count}",text);
            foreach(var title in InvoicePrintDocument.ColumnTitles)Assert.Contains(title,text);
            Assert.All(Descendants<Grid>(layout.Document.Pages[p].Child).Where(g=>g.ColumnDefinitions.Count==11),g=>Assert.Equal(InvoicePrintDocument.PaperWidth-layout.Margins.Left-layout.Margins.Right,g.ActualWidth,3));
            var page=layout.Document.Pages[p].Child;
            Assert.Empty(Descendants<Image>(page));
            var invoiceTitle=Descendants<TextBlock>(page).Single(t=>t.Text=="صورتحساب فروش کالا و خدمات");var titleBounds=invoiceTitle.TransformToAncestor(page).TransformBounds(new Rect(invoiceTitle.RenderSize));
            Assert.Equal(1,Grid.GetColumn(invoiceTitle));Assert.Equal(1,Grid.GetColumnSpan(invoiceTitle));Assert.Equal(TextAlignment.Left,invoiceTitle.TextAlignment);
            Assert.Equal(layout.Margins.Left+(InvoicePrintDocument.PaperWidth-layout.Margins.Left-layout.Margins.Right)/4+8,titleBounds.Left,3);
            Assert.Equal(layout.Margins.Top+2,titleBounds.Top,3);Assert.Equal(28,invoiceTitle.FontSize);Assert.Equal(FontWeights.Bold,invoiceTitle.FontWeight);
            foreach(var block in Descendants<TextBlock>(page.Children[0]))
            {
                var bounds=block.TransformToAncestor(page).TransformBounds(new Rect(block.RenderSize));
                Assert.True(bounds.Left>=layout.Margins.Left-.1 && bounds.Top>=layout.Margins.Top-.1 && bounds.Right<=InvoicePrintDocument.PaperWidth-layout.Margins.Right+.1 && bounds.Bottom<=layout.Margins.Top+layout.HeaderHeight+.1,$"Header text escaped page: {block.Text}: {bounds}");
            }
            Assert.InRange(layout.Pages[p].UsedHeight,1,layout.BodyHeight);Assert.DoesNotContain(layout.Pages[p].Pieces,piece=>piece.Height<=0 || piece.Offset+piece.Height>piece.FullHeight+.01);
            if(p<layout.Pages.Count-1)Assert.DoesNotContain(layout.Pages[p].Pieces,piece=>piece.Kind is "totals" or "notes" or "bank" or "signatures");
        }
        var last=PageText(layout,layout.Pages.Count-1);Assert.Contains(model.FinalAmount.Replace(" ریال",""),last);Assert.Contains(model.AmountWords,last);Assert.Contains(invoice.Notes,last);Assert.Contains("مهر و امضای فروشنده",last);Assert.Contains((model.BankPaymentInstruction ?? model.Banking).Replace("\n","  "),last);Assert.Equal(before,JsonSerializer.Serialize(invoice));
        // Optional local render for visual QA; never writes into DEMO/source workbooks.
        var renderRoot=Environment.GetEnvironmentVariable("TANDIS_PRINT_QA");
        if(renderRoot is not null)
        {
            Directory.CreateDirectory(renderRoot);
            for(var p=0;p<layout.Pages.Count;p++)
            {
                var bitmap=new RenderTargetBitmap(1684,1191,144,144,PixelFormats.Pbgra32);bitmap.Render(layout.Document.Pages[p].Child);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(renderRoot,$"{count}-items-page-{p+1}.png"));png.Save(file);
            }
            using(var package=System.IO.Packaging.Package.Open(Path.Combine(renderRoot,$"{count}-items.xps"),FileMode.Create,FileAccess.ReadWrite))
            using(var xps=new XpsDocument(package,System.IO.Packaging.CompressionOption.Normal))XpsDocument.CreateXpsDocumentWriter(xps).Write(layout.Document.DocumentPaginator);
        }
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(0,4,1)][InlineData(1,4,1)][InlineData(0,5,1)][InlineData(1,5,1)][InlineData(0,6,2)][InlineData(1,6,2)]
    public void TwoItemsWithMultilineDescriptionUseActualHeightBudget(int multilineIndex,int lines,int expectedPages)=>WpfTest.Run(async()=>
    {
        var invoice=Sample(2) with {InvoiceNumber="2147"};
        invoice.Items[multilineIndex].ProductName=string.Join("\n",Enumerable.Range(1,lines).Select(i=>"شرح ساختگی کالا — بخش "+i));
        var before=JsonSerializer.Serialize(invoice);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);
        Assert.True(layout.Pages.Count==expectedPages,$"body {layout.BodyHeight}; plan {JsonSerializer.Serialize(layout.Pages)}");
        var pieces=layout.Pages.SelectMany(p=>p.Pieces).ToArray();Assert.Equal(2,pieces.Count(p=>p.Kind=="item"));
        foreach(var kind in new[]{"totals","notes","signatures","bank"})Assert.Single(layout.Pages[^1].Pieces,p=>p.Kind==kind);
        Assert.All(pieces,p=>Assert.Equal(p.FullHeight,p.Height));Assert.All(layout.Pages,p=>Assert.InRange(p.UsedHeight,1,layout.BodyHeight));
        Assert.Equal(lines*18+6,pieces.Single(p=>p.Kind=="item" && p.ItemIndex==multilineIndex).Height);
        var text=string.Join("\n",Enumerable.Range(0,layout.Pages.Count).Select(p=>PageText(layout,p)));Assert.Contains(invoice.Items[multilineIndex].ProductName,text);Assert.Contains(model.AmountWords,text);Assert.Contains(model.FinalAmount.Replace(" ریال",""),text);
        Assert.Contains("مهر و امضای فروشنده",text);Assert.Contains((model.BankPaymentInstruction ?? model.Banking).Replace("\n","  "),text);
        Assert.Equal(before,JsonSerializer.Serialize(invoice));
        var root=Environment.GetEnvironmentVariable("TANDIS_PRINT_PDF_QA");
        if(root is not null)
        {
            Directory.CreateDirectory(root);
            await InvoicePdfExporter.SaveAsync(layout,Path.Combine(root,$"2147-synthetic-{multilineIndex}-{lines}.pdf"));
        }
    });
    [Fact]
    public void RevisedAndSelectedArchivedDocumentsPrintContentsWithoutRevisionAnnotations()=>WpfTest.Run(()=>
    {
        var original=Sample(10);var revised=original with {Revision=3,RequiresRevisedOutput=true};
        var normal=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(original));
        var model=InvoiceDetailPresentation.FromDocument(revised);var before=JsonSerializer.Serialize(revised);
        var layout=new InvoicePrintDocument(model);
        Assert.Equal(normal.Pages.Count,layout.Pages.Count);Assert.Equal(normal.HeaderHeight,layout.HeaderHeight);
        for(var i=0;i<layout.Pages.Count;i++)Assert.Equal(PageText(normal,i),PageText(layout,i));
        Assert.Equal(before,JsonSerializer.Serialize(revised));Assert.Contains("اصلاح",model.PrintWarning);
        var selected=original with {Revision=2,RequiresRevisedOutput=true,Notes="یادداشت انتخابی"};
        var archive=InvoiceDetailPresentation.FromDocument(selected,"نسخهٔ تاریخی اصلاح — فقط خواندنی");
        var archivedLayout=new InvoicePrintDocument(archive);var text=string.Join("\n",Enumerable.Range(0,archivedLayout.Pages.Count).Select(i=>PageText(archivedLayout,i)));
        Assert.Contains(original.InvoiceNumber!,text);Assert.Contains(selected.Notes,text);Assert.Contains(archive.AmountWords,text);
        Assert.DoesNotContain("اصلاح",text);Assert.DoesNotContain("نسخه",text);Assert.DoesNotContain("فقط خواندنی",text);
        return Task.CompletedTask;
    });

    [Fact]
    public void AllActualPartyValuesAreBoldWithNormalCaptionsIncludingHistoricalFallback()=>WpfTest.Run(()=>
    {
        void Check(InvoicePrintDocument layout)
        {
            foreach(var page in layout.Document.Pages)
            foreach(var party in Descendants<StackPanel>(page.Child).Where(s=>s.Children.OfType<Grid>().Count()==3 && s.Children.OfType<Grid>().All(g=>g.ColumnDefinitions.Count==3)))
            foreach(var block in Descendants<TextBlock>(party))
            {
                var runs=block.Inlines.OfType<System.Windows.Documents.Run>().ToArray();Assert.Equal(2,runs.Length);Assert.Equal(FontWeights.Normal,runs[0].FontWeight);
                if(!string.IsNullOrWhiteSpace(runs[1].Text) && runs[1].Text is not ("ثبت نشده" or "تفکیک نشده در سابقه"))Assert.Equal(FontWeights.Bold,runs[1].FontWeight);
            }
        }
        Check(new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(Sample(10))));
        Check(new InvoicePrintDocument(new InvoiceDetailPresentation {SellerFields=[new("اطلاعات فروشنده","فروشنده تاریخی")],BuyerFields=[new("نام / پروژه","خریدار تاریخی")]}));
        return Task.CompletedTask;
    });

    [Fact]
    public void MissingBuyerPhonePrintsBlankAndKeepsSnapshotUnchanged()=>WpfTest.Run(()=>
    {
        var invoice=Sample(5);invoice.Customer.Phone="";var before=JsonSerializer.Serialize(invoice);
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        foreach(var page in layout.Document.Pages)
        {
            var phones=Descendants<TextBlock>(page.Child).Where(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.StartsWith("تلفن:",StringComparison.Ordinal)).ToArray();
            Assert.Equal(2,phones.Length);Assert.Contains(phones,t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Trim()=="تلفن:");
            Assert.DoesNotContain(phones,t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Contains("ثبت نشده",StringComparison.Ordinal));
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void LongPartyAddressAndProvinceFitOneLineWithoutChangingShortFieldFont()=>WpfTest.Run(() =>
    {
        var invoice=Sample(2);var longAddress="نشانی دفتر مرکزی خیابان نمونه پلاک دوازده، طبقه سوم، بخش اداری";var longProvince="استان و محدوده جغرافیایی نمونه، شهرستان مرکزی";
        var company=JsonSerializer.Deserialize<CompanySettings>(invoice.CompanySnapshotJson)!;invoice.CompanySnapshotJson=JsonSerializer.Serialize(company with {Address=longAddress,Province=longProvince});
        invoice.Customer.Address=longAddress;invoice.Customer.Province=longProvince;
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));var page=layout.Document.Pages[0].Child;
        TextBlock Find(string caption,string value)=>Assert.Single(Descendants<TextBlock>(page),block=>
        {
            var content=new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text;
            return content.Contains(caption,StringComparison.Ordinal) && content.Contains(value,StringComparison.Ordinal);
        });
        var addressBlocks=Descendants<TextBlock>(page).Where(block=>new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text.Contains(longAddress,StringComparison.Ordinal)).ToArray();Assert.Collection(addressBlocks,block=>Assert.Contains("نشانی دفتر مرکزی",new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text),block=>Assert.Contains("نشانی:",new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text));
        var sellerAddress=addressBlocks[0];var buyerAddress=addressBlocks[1];
        var provinces=Descendants<TextBlock>(page).Where(block=>new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text.Contains("نشانی کامل استان",StringComparison.Ordinal) && new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text.Contains(longProvince,StringComparison.Ordinal)).ToArray();Assert.Collection(provinces,_=>{},_=>{});
        var sellerProvince=provinces[0];var buyerProvince=provinces[1];var shortName=Find("نام شخص حقوقی","شرکت خیالی تندیس");var cities=Descendants<TextBlock>(page).Where(block=>new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text.Contains("شهر",StringComparison.Ordinal) && new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text.Contains("شهر نمونه",StringComparison.Ordinal)).ToArray();Assert.NotEmpty(cities);
        foreach(var block in new[]{sellerAddress,buyerAddress,sellerProvince,buyerProvince})
        {
            Assert.Equal(TextWrapping.NoWrap,block.TextWrapping);Assert.InRange(block.FontSize,12,shortName.FontSize);
            Assert.Contains(block==sellerAddress || block==buyerAddress ? longAddress : longProvince,new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text);
        }
        Assert.True(sellerAddress.FontSize<shortName.FontSize);Assert.True(buyerAddress.FontSize<shortName.FontSize);
        Assert.All(cities,city=>Assert.Equal(shortName.FontSize,city.FontSize));Assert.Contains(longAddress,new System.Windows.Documents.TextRange(buyerAddress.ContentStart,buyerAddress.ContentEnd).Text);Assert.Single(layout.Pages);
        return Task.CompletedTask;
    });
    [Theory]
    [InlineData(2,"2146",false)][InlineData(7,"2148",false)][InlineData(2,"2146",true)][InlineData(7,"2148",true)]
    public void SellerCentralAddressFitsOneMeasuredLineWithoutChangingOtherSections(int count,string number,bool narrow)=>WpfTest.Run(async()=>
    {
        const string address="تهرانپارس خیابان سفر رنگ خیابان شهید اصغر شفاعتی (220) پلاک 157";
        var margins=narrow ? new Thickness(128,32,128,24) : InvoicePrintDocument.DefaultMargins;
        var invoice=Sample(count) with {InvoiceNumber=number};var baseline=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice),margins);
        var company=JsonSerializer.Deserialize<CompanySettings>(invoice.CompanySnapshotJson)!;invoice.CompanySnapshotJson=JsonSerializer.Serialize(company with {Address=address});
        var before=JsonSerializer.Serialize(invoice);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice),margins);
        if(!narrow)
        {
            Assert.Equal(count==2 ? 1 : 2,layout.Pages.Count);
            if(count==7)Assert.Equal(new[]{4,3},layout.Pages.Select(p=>p.Pieces.Count(x=>x.Kind=="item")));
        }
        Assert.Equal(baseline.HeaderHeight,layout.HeaderHeight);Assert.Equal(JsonSerializer.Serialize(baseline.Pages),JsonSerializer.Serialize(layout.Pages));
        var pageIndex=0;
        foreach(var page in layout.Document.Pages.Select(p=>p.Child))
        {
            var location=Assert.Single(Descendants<TextBlock>(page),t=>new TextRange(t.ContentStart,t.ContentEnd).Text.Contains(address,StringComparison.Ordinal));
            var fullText=new TextRange(location.ContentStart,location.ContentEnd).Text;
            Assert.Contains("نشانی دفتر مرکزی",fullText);Assert.Equal(FlowDirection.RightToLeft,location.FlowDirection);Assert.Equal(TextTrimming.None,location.TextTrimming);
            Assert.True(location.TextWrapping==TextWrapping.NoWrap,$"Wrapping: {location.TextWrapping}; font: {location.FontSize}; size: {location.ActualWidth} x {location.ActualHeight}; max: {location.MaxWidth}");
            Assert.InRange(location.FontSize,11,TandisInvoice.App.Controls.AppTypography.PrintSize);Assert.InRange(location.ActualHeight,1,16.1);
            var probe=(TextBlock)System.Windows.Markup.XamlReader.Parse(System.Windows.Markup.XamlWriter.Save(location));
            probe.Margin=new Thickness();probe.MaxWidth=double.PositiveInfinity;probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Assert.True(probe.DesiredSize.Width<=location.ActualWidth+.1,$"Text needs {probe.DesiredSize.Width}, available {location.ActualWidth}");
            var row=Assert.IsType<Grid>(location.Parent);var bounds=location.TransformToAncestor(page).TransformBounds(new Rect(location.RenderSize));
            Assert.Equal(new[]{4d,2d,4d},row.ColumnDefinitions.Select(c=>c.Width.Value));
            var baselinePage=baseline.Document.Pages[pageIndex].Child;
            var baselineSeller=Descendants<FrameworkElement>(baselinePage).Single(e=>Equals(e.Tag,"SellerSection"));
            var baselineRow=Descendants<Grid>(baselineSeller).Last(g=>g.ColumnDefinitions.Count==3);
            Assert.All(row.Children.OfType<TextBlock>().Where(t=>t!=location),other=>
            {
                var otherBounds=other.TransformToAncestor(page).TransformBounds(new Rect(other.RenderSize));Assert.False(bounds.IntersectsWith(otherBounds));
                var original=baselineRow.Children.OfType<TextBlock>().Single(t=>Grid.GetColumn(t)==Grid.GetColumn(other));
                Assert.Equal(original.FontSize,other.FontSize);Assert.Equal(original.TransformToAncestor(baselinePage).TransformBounds(new Rect(original.RenderSize)),otherBounds);
            });
            Assert.InRange(bounds.Right,layout.Margins.Left,InvoicePrintDocument.PaperWidth-layout.Margins.Right);
            var seller=Descendants<FrameworkElement>(page).Single(e=>Equals(e.Tag,"SellerSection"));var sellerBounds=seller.TransformToAncestor(page).TransformBounds(new Rect(seller.RenderSize));Assert.True(bounds.Bottom<=sellerBounds.Bottom);
            var changedArea=bounds;changedArea.Inflate(2,2);
            const int pixelWidth=1123,pixelHeight=794;
            byte[] Pixels(FixedPage value)
            {
                value.UpdateLayout();var bitmap=new RenderTargetBitmap(pixelWidth,pixelHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(value);
                var data=new byte[pixelWidth*pixelHeight*4];bitmap.CopyPixels(data,pixelWidth*4,0);return data;
            }
            var oldPixels=Pixels(baseline.Document.Pages[pageIndex++].Child);var newPixels=Pixels(page);
            for(var i=0;i<oldPixels.Length;i+=4)
                if(!changedArea.Contains(new Point(i/4%pixelWidth+.5,i/4/pixelWidth+.5)))
                    Assert.True(oldPixels[i]==newPixels[i] && oldPixels[i+1]==newPixels[i+1] && oldPixels[i+2]==newPixels[i+2] && oldPixels[i+3]==newPixels[i+3],"Pixels changed outside the seller-address cell.");
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));
        var root=Environment.GetEnvironmentVariable("TANDIS_SELLER_ADDRESS_PDF_QA");
        if(root is not null) {Directory.CreateDirectory(root);await InvoicePdfExporter.SaveAsync(layout,Path.Combine(root,$"synthetic-{number}{(narrow ? "-narrow" : "")}.pdf"));}
    });
    [Fact]
    public void LongDescriptionsCodesAndNotesContinueWithoutLosingMeasuredContent()=>WpfTest.Run(()=>
    {
        var invoice=Sample(7);invoice.Items[0].ProductName=string.Join(" ",Enumerable.Repeat("شرح بسیار طولانی جدول بتنی و محل تحویل پروژه",120));invoice.Items[0].ProductCode=new string('X',150);invoice.Notes=string.Join("\n",Enumerable.Repeat("توضیحات بلند واقعی — تمام متن باید حفظ شود",90));
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));Assert.True(layout.Pages.Count>3);
        foreach(var group in layout.Pages.SelectMany(p=>p.Pieces).GroupBy(p=>(p.Kind,p.ItemIndex)))
        {
            double end=0;foreach(var piece in group) {Assert.Equal(end,piece.Offset);end+=piece.Height;}Assert.Equal(group.First().FullHeight,end);
        }
        Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="totals");Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="signatures");Assert.Contains("پیشین",PageText(layout,layout.Pages.Count-1));return Task.CompletedTask;
    });
    [Theory]
    [InlineData(InvoiceStatus.Draft,"پیش‌نویس")][InlineData(InvoiceStatus.Cancelled,"باطل‌شده")]
    public void LifecycleAndRevisedLabelsAreRepeatedOnEveryPrintedPage(InvoiceStatus state,string label)=>WpfTest.Run(()=>
    {
        var invoice=Sample(7) with {Status=state,RequiresRevisedOutput=true,Revision=2};var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));for(var p=0;p<layout.Pages.Count;p++)Assert.Contains(label,PageText(layout,p));return Task.CompletedTask;
    });
    [Fact]
    public void PreviewLoadsLatestRevisionAndArchivedVersionsAreNeverLabelledCurrent()=>WpfTest.Run(()=>
    {
        var old=Sample(2);var latest=old with {Revision=2,RequiresRevisedOutput=true,Notes="آخرین یادداشت"};var calls=0;
        var model=InvoiceDetailPresentation.FromDocument(old,reload:()=> {calls++;return latest;});var preview=new InvoicePrintPreview(model);Assert.Equal(1,calls);Assert.Contains(latest.Notes,PageText(preview.Layout,0));Assert.DoesNotContain("اصلاح‌شده",PageText(preview.Layout,0));preview.Close();
        var archive=InvoiceDetailPresentation.FromDocument(old,"نسخهٔ تاریخی اصلاح — فقط خواندنی");Assert.Contains("نسخهٔ جاری نیست",archive.PrintWarning);return Task.CompletedTask;
    });
    [Fact]
    public void HistoricalMissingAndCancelledValuesStayExplicitWithoutFabrication()=>WpfTest.Run(()=>
    {
        var row=new HistoricalSummaryRow {ExcelRow=2,Cells=["1405","اول","3006","خریدار تاریخی","باطل شده","","","1405/01/01","100","10","110","0.1"],Status="باطل شده",Net=100,Tax=10,Total=110};
        var model=InvoiceDetailPresentation.FromSummary(row,Enumerable.Range(1,12).Select(i=>"ستون "+i).ToArray());var layout=new InvoicePrintDocument(model);var text=PageText(layout,0);Assert.Contains("باطل‌شده",text);Assert.Contains("ثبت نشده",text);Assert.Contains("خریدار تاریخی",text);Assert.Empty(model.Items);Assert.Contains("110",text);return Task.CompletedTask;
    });
    [Fact]
    public void ExcessiveHeaderOrUnprintableAreaFailsClearlyInsteadOfClipping()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);invoice.Customer.Address=string.Join("\n",Enumerable.Repeat("نشانی خیلی بلند",100));Assert.Throws<DataValidationException>(()=>new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice)));Assert.Throws<DataValidationException>(()=>new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(Sample(2)),new Thickness(180)));return Task.CompletedTask;
    });
    [Fact]
    public void NativeXpsPrintPipelineRetainsAllPagesAndPersianContent()=>WpfTest.Run(()=>
    {
        var path=Path.Combine(Path.GetTempPath(),"TandisPrint-"+Guid.NewGuid().ToString("N")+".xps");
        try
        {
            var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(Sample(13)));
            using(var xps=new XpsDocument(path,FileAccess.ReadWrite))XpsDocument.CreateXpsDocumentWriter(xps).Write(layout.Document.DocumentPaginator);
            using(var xps=new XpsDocument(path,FileAccess.Read))
            {
                var paginator=xps.GetFixedDocumentSequence().DocumentPaginator;paginator.ComputePageCount();Assert.Equal(layout.Pages.Count,paginator.PageCount);for(var i=0;i<paginator.PageCount;i++)Assert.Equal(new Size(InvoicePrintDocument.PaperWidth,InvoicePrintDocument.PaperHeight),paginator.GetPage(i).Size);
            }
        }
        finally {if(File.Exists(path))File.Delete(path);}
        return Task.CompletedTask;
    });
    [Fact]
    public void PrintingReloadsCorrectionsAndCancellationsWithoutWritingToDatabase()=>WpfTest.Run(()=>
    {
        using var f=new RevisionFixture();var source=InvoiceDetailPresentation.FromDocument(f.Original,reload:()=>f.Invoices.Get(f.Original.Id));var preview=new InvoicePrintPreview(source);
        var revised=f.Corrections.Correct(f.Change(),"آزمون چاپ",true);var hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.True(preview.RefreshLatest());Assert.Contains(revised.Notes,PageText(preview.Layout,0));Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.False(preview.RefreshLatest());
        f.Invoices.Cancel(revised.Id,revised.Revision,"آزمون ابطال چاپ");hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);Assert.True(preview.RefreshLatest());Assert.Contains("باطل‌شده",PageText(preview.Layout,0));Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));preview.Close();return Task.CompletedTask;
    });
    [Fact]
    public void UnsavedDraftPreviewUsesExistingCalculatorWithoutSavingOrConsumingNumbers()=>WpfTest.Run(async()=>
    {
        using var f=new RevisionFixture();var draft=f.Invoices.SaveDraft(f.Original with {Id=0,Revision=0,InvoiceNumber=null,ProposedInvoiceNumber=101,Status=InvoiceStatus.Draft,ExcelSync=null});
        var editor=new InvoiceEditorViewModel(new TandisInvoice.Infrastructure.SqliteMasterDataStore(f.Factory),f.Invoices,draft.Id);await editor.InitializeAsync();editor.Items[0].QuantityText="2";editor.Notes="یادداشت ذخیره‌نشده";var hash=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var model=editor.DraftPrintPresentation();var layout=new InvoicePrintDocument(model);Assert.Contains("پیش‌نویس",PageText(layout,0));Assert.Contains(editor.Notes,PageText(layout,0));Assert.Equal(editor.FinalLabel+" ریال",model.FinalAmount);Assert.Equal("222 ریال",model.Items[0].Final);Assert.Equal(hash,ExcelPilotFixture.Hash(f.Paths.DatabasePath));Assert.Equal("یادداشت پیشین",f.Invoices.Get(draft.Id).Notes);Assert.True(editor.HasUnsavedChanges);
    });
    [Fact]
    public void ParsedHistoricalDetailsPrintOriginalValuesWithoutRecalculationOrSourceWrites()=>WpfTest.Run(()=>
    {
        using var f=new DetailFixture();var hash=ExcelPilotFixture.Hash(f.PathName);var summary=f.Source.Read();var parsed=f.Read();var model=InvoiceDetailPresentation.FromExtraction(summary.Rows[0],summary.Headers,parsed.Sheets.Single(),parsed);
        var layout=new InvoicePrintDocument(model);var text=string.Join("\n",Enumerable.Range(0,layout.Pages.Count).Select(i=>PageText(layout,i)));Assert.Contains("شماره: 3001",text);Assert.Contains("تاریخ: 1403/01/01",text);Assert.DoesNotContain("فاکتور تاریخی",text);Assert.Contains(model.Items[0].Product,text);Assert.Contains(model.Items[0].Quantity,text);Assert.Contains("1,100",text);Assert.Equal("1100",model.FinalAmount);Assert.Contains(model.AmountWords,text);Assert.Contains("یادداشت واقعی",text);Assert.Equal(hash,ExcelPilotFixture.Hash(f.PathName));return Task.CompletedTask;
    });
    [Fact]
    public void PrinterMarginsUpdatePreviewBeforeSubmissionAndInvalidMarginsKeepPriorLayout()=>WpfTest.Run(()=>
    {
        var preview=new InvoicePrintPreview(InvoiceDetailPresentation.FromDocument(Sample(7)));var old=preview.Layout;Assert.True(preview.ApplyPrintableMargins(new Thickness(40)));Assert.NotSame(old,preview.Layout);Assert.False(preview.ApplyPrintableMargins(new Thickness(40)));var current=preview.Layout;Assert.Throws<DataValidationException>(()=>preview.ApplyPrintableMargins(new Thickness(190)));Assert.Same(current,preview.Layout);preview.Close();return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1000,"۱۰٪")][InlineData(900,"۹٪")][InlineData(950,"۹.۵٪")][InlineData(0,"۰٪")]
    public void TaxHeaderUsesActualSnapshotRateAndStandardPersianLabels(int basisPoints,string label)=>WpfTest.Run(()=>
    {
        var invoice=Sample(2) with {TaxBasisPoints=basisPoints};var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        Assert.Equal("جمع مالیات و عوارض "+label,layout.EffectiveColumnTitles[9]);Assert.Contains("واحد اندازه‌گیری",PageText(layout,0));
        var unknown=new InvoicePrintDocument(new InvoiceDetailPresentation());Assert.Equal("جمع مالیات و عوارض",unknown.EffectiveColumnTitles[9]);return Task.CompletedTask;
    });

    [Fact]
    public void ExcelTotalCellsAlignWithItemMonetaryColumnsAndRetainStoredValues()=>WpfTest.Run(()=>
    {
        var invoice=Sample(6);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);var page=layout.Document.Pages[^1].Child;
        var total=Descendants<Grid>(page).Single(g=>g.ColumnDefinitions.Count==11 && g.Children.OfType<Border>().Any(b=>b.Child is TextBlock t && t.Text=="جمع کل :"));
        var numeric=total.Children.OfType<Border>().Where(b=>Grid.GetColumn(b)>=6).OrderBy(Grid.GetColumn).ToArray();Assert.Equal(5,numeric.Length);
        var stored=new[]{invoice.Totals.Gross,invoice.Totals.Discount,invoice.Totals.Net,invoice.Totals.Tax,invoice.Totals.Final};
        for(var i=0;i<5;i++)
        {
            Assert.Equal(PersianInput.FormatRials(stored[i]),((TextBlock)numeric[i].Child).Text);
            var itemPage=layout.Document.Pages[0].Child;var item=Descendants<Grid>(itemPage).First(g=>g.ColumnDefinitions.Count==11 && g.Children.OfType<Border>().Any(b=>b.Child is TextBlock t && t.Text==invoice.Items[0].ProductName));
            var cell=item.Children.OfType<Border>().Single(b=>Grid.GetColumn(b)==i+6);
            Assert.Equal(cell.TransformToAncestor(itemPage).Transform(new Point()).X,numeric[i].TransformToAncestor(page).Transform(new Point()).X,3);Assert.Equal(cell.ActualWidth,numeric[i].ActualWidth,3);
        }
        var words=total.Children.OfType<Border>().Single(b=>b.Child is TextBlock t && t.Text==model.AmountWords);Assert.Equal(2,Grid.GetColumn(words));Assert.Equal(4,Grid.GetColumnSpan(words));Assert.Equal(0,Grid.GetRow(words));Assert.Empty(total.RowDefinitions);
        var notes=layout.Pages[^1].Pieces.Single(p=>p.Kind=="notes");var bank=layout.Pages[^1].Pieces.Single(p=>p.Kind=="bank");
        Assert.True(layout.Pages[^1].Pieces.ToList().IndexOf(notes)<layout.Pages[^1].Pieces.ToList().IndexOf(bank));Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="signatures");return Task.CompletedTask;
    });

    [Fact]
    public void BinderMarginCannotBeRemovedAndAmountsAreMeasuredBeforeRendering()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);invoice.Items[0].DiscountRials=9876543210;invoice.Items[0].StoredAmounts=new(10000000000,9876543210,123456790,12345679,135802469);invoice.Totals=new(10000000000,9876543210,123456790,12345679,135802469);
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice),new Thickness(0));Assert.Equal(64,layout.Margins.Left);Assert.Equal(24,layout.Margins.Right);Assert.Equal(32,layout.Margins.Top);
        foreach(var page in layout.Document.Pages.Select(p=>p.Child))foreach(var text in Descendants<TextBlock>(page).Where(t=>t.TextWrapping==TextWrapping.NoWrap && t.Text.Length>0))
        {
            var measured=new FormattedText(text.Text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1);
            Assert.True(measured.WidthIncludingTrailingWhitespace<=text.ActualWidth+.1,$"Clipped amount: {text.Text}");
        }
        Assert.Throws<DataValidationException>(()=>new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice),new Thickness(double.NaN)));return Task.CompletedTask;
    });

    [Fact]
    public void Original2128PrintsReadOnlyWithItsActualColumnTotalsAndBanking()=>WpfTest.Run(()=>
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null && !Directory.Exists(Path.Combine(directory.FullName,"Reference")))directory=directory.Parent;
        var path=Path.Combine(directory!.FullName,"Reference","فاکتور ها.xlsx");var before=ExcelPilotFixture.Hash(path);
        // Read only the small invoice sheet. The unrelated million-row summary tail is not a print fixture.
        using var zip=System.IO.Compression.ZipFile.OpenRead(path);var sheet=TandisInvoice.Infrastructure.Excel.ExcelXml.Load(zip,TandisInvoice.Infrastructure.Excel.ExcelXml.Sheets(zip)["2128"]);var strings=TandisInvoice.Infrastructure.Excel.ExcelXml.Strings(zip);
        var detail=new HistoricalInvoiceDetail {SheetName="2128",Number=2128,TotalRow=21,Parsed=true};
        foreach(var cell in sheet.Descendants(TandisInvoice.Infrastructure.Excel.ExcelXml.S+"c"))detail.Cells.Add(cell.Attribute("r")!.Value,TandisInvoice.Infrastructure.Excel.ExcelXml.Text(cell,strings));
        Assert.Equal("جمع کل :",detail.Text("A21").Trim());
        var columns=new[]{"A","B","C","F","H","I","J","K","L","M","N"};for(var r=16;r<21;r++)detail.Items.Add(new(r,columns.ToDictionary(c=>c,c=>detail.Text(c+r))));
        var row=new HistoricalSummaryRow {ExcelRow=4,Number=2128,Cells=["","","2128",detail.Text("C9"),"","","",detail.Text("N3"),detail.Text("L21"),detail.Text("M21"),detail.Text("N21"),detail.Text("P16")]};
        var parsed=new HistoricalDetailPreview(path,before,[detail],[]);
        var model=InvoiceDetailPresentation.FromExtraction(row,Enumerable.Range(1,12).Select(i=>"ستون "+i).ToArray(),detail,parsed);var layout=new InvoicePrintDocument(model);var last=PageText(layout,layout.Pages.Count-1);
        Assert.Equal(5,model.Items.Count);Assert.Single(layout.Pages);Assert.Contains(model.AmountWords,last);Assert.Contains("4,400,731,500",last);Assert.Contains("4,000,665,000",last);Assert.Contains("400,066,500",last);Assert.Contains("IR150180000000177016574692",last);Assert.Equal("جمع مالیات و عوارض ۱۰٪",layout.EffectiveColumnTitles[9]);Assert.DoesNotContain("10861186578",string.Join("\n",Enumerable.Range(0,layout.Pages.Count).Select(i=>PageText(layout,i))));
        Assert.Equal(before,ExcelPilotFixture.Hash(path));
        var renderRoot=Environment.GetEnvironmentVariable("TANDIS_PRINT_QA");
        if(renderRoot is not null)for(var p=0;p<layout.Pages.Count;p++)
        {
            Directory.CreateDirectory(renderRoot);var bitmap=new RenderTargetBitmap(1684,1191,144,144,PixelFormats.Pbgra32);bitmap.Render(layout.Document.Pages[p].Child);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var output=File.Create(Path.Combine(renderRoot,$"reference-2128-page-{p+1}.png"));png.Save(output);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void PreviewHasSeparatePdfChoiceAndNotesRemainBesideSnapshotPaymentTerms()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);var seller=JsonSerializer.Deserialize<CompanySettings>(invoice.CompanySnapshotJson)!;
        invoice.Customer.EconomicNumber="990011223344";
        invoice.CompanySnapshotJson=JsonSerializer.Serialize(seller with {BankName="بانک اسنپ‌شات",IBAN="IR001234567890123456789012",CardNumber="0012345678901234"});
        var before=JsonSerializer.Serialize(invoice);var preview=new InvoicePrintPreview(InvoiceDetailPresentation.FromDocument(invoice));
        Assert.Equal(FlowDirection.LeftToRight,preview.FlowDirection);Assert.Equal(FlowDirection.RightToLeft,((DockPanel)preview.Content).FlowDirection);
        var toolbar=((DockPanel)preview.Content).Children.OfType<WrapPanel>().Single();Assert.Contains(toolbar.Children.OfType<Button>(),b=>Equals(b.Content,"ذخیره PDF…"));Assert.Contains(toolbar.Children.OfType<Button>(),b=>Equals(b.Content,"چاپ…"));
        var page=preview.Layout.Document.Pages[^1].Child;var notes=Descendants<TextBlock>(page).Single(t=>t.Text=="توضیحات: "+invoice.Notes);var cell=Assert.IsType<Border>(notes.Parent);Assert.Equal(6,Grid.GetColumn(cell));Assert.Equal(5,Grid.GetColumnSpan(cell));
        var text=PageText(preview.Layout,preview.Layout.Pages.Count-1);Assert.Contains("بانک اسنپ‌شات",text);Assert.Contains("IR001234567890123456789012",text);Assert.Contains("0012345678901234",text);Assert.DoesNotContain(invoice.Customer.EconomicNumber,text);
        var snapshot=InvoiceDetailPresentation.FromDocument(invoice);Assert.Contains("بانک اسنپ‌شات",snapshot.Banking);Assert.Contains("IR001234567890123456789012",snapshot.Banking);Assert.Contains("0012345678901234",snapshot.Banking);
        Assert.Equal(before,JsonSerializer.Serialize(invoice));preview.Close();return Task.CompletedTask;
    });

    [Fact]
    public void ReferenceCorrectionsRemoveOnlyPrintClutterAndLeaveWritingSpace()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);var text=PageText(layout,0);var page=layout.Document.Pages[0].Child;
        Assert.DoesNotContain("فاکتور صادرشده",text);Assert.DoesNotContain("اقتصادی",text);Assert.DoesNotContain(invoice.ContractNumber,text);Assert.DoesNotContain(invoice.Description,text);
        Assert.Contains("مشخصات کالا یا خدمات مورد معامله",text);Assert.DoesNotContain("— مبالغ به ریال",text);
        var legend=Descendants<Grid>(page).Single(g=>g.Children.OfType<Border>().Any(b=>b.Child is TextBlock t && t.Text=="نحوه محاسبه بر اساس شماره ستون"));
        foreach(var (column,formula) in new[]{(6,"(6×4)"),(8,"(7−8)"),(9,"(9×10%)"),(10,"(9+10)")})
            Assert.Contains(legend.Children.OfType<Border>(),b=>Grid.GetColumn(b)==column && b.Child is TextBlock t && t.Text==formula && t.FlowDirection==FlowDirection.LeftToRight);
        var number=Descendants<TextBlock>(page).Single(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Contains("شماره: ",StringComparison.Ordinal));
        Assert.InRange(number.TransformToAncestor(page).TransformBounds(new Rect(number.RenderSize)).Left,layout.Margins.Left,layout.Margins.Left+8);
        var words=Descendants<TextBlock>(page).Single(t=>t.Text==model.AmountWords);Assert.True(words.ActualHeight>=InvoicePrintDocument.LineHeight);Assert.True(words.FontSize>=13);
        Assert.Contains(layout.Pages[^1].Pieces,p=>p.Kind=="signatures");Assert.Contains("مهر و امضای خریدار",text);Assert.DoesNotContain("ذخیره‌شده",text);
        Assert.All(layout.Pages[0].Pieces.Where(p=>p.Kind=="item"),p=>Assert.InRange(p.FullHeight,54,72));
        foreach(var block in Descendants<TextBlock>(page))
        {
            var bounds=block.TransformToAncestor(page).TransformBounds(new Rect(block.RenderSize));
            Assert.True(bounds.Left>=layout.Margins.Left-.1 && bounds.Right<=InvoicePrintDocument.PaperWidth-layout.Margins.Right+.1,$"Text escaped invoice: {block.Text}: {bounds}");
        }
        // Rendering must not remove fields from the reusable detail presentation.
        Assert.Contains(model.SellerFields,f=>f.Label=="شمارهٔ اقتصادی");Assert.Contains(model.HeaderFields,f=>f.Value==invoice.ContractNumber);
        return Task.CompletedTask;
    });

    [Fact]
    public void LongAmountWordsWrapAtReadableSizeWithoutClipping()=>WpfTest.Run(()=>
    {
        var words=string.Join(" و ",Enumerable.Repeat("نهصد و نود و نه میلیارد",20));var layout=new InvoicePrintDocument(new InvoiceDetailPresentation {AmountWords=words});
        var block=Descendants<TextBlock>(layout.Document.Pages[^1].Child).Single(t=>t.Text==words);Assert.True(block.FontSize>=13);Assert.True(block.ActualHeight>18);Assert.Equal(TextWrapping.Wrap,block.TextWrapping);return Task.CompletedTask;
    });

    [Fact]
    public void PrintFooterIsExactSingleLineAndOnlyReferenceSectionsAreBlue()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);var seller=JsonSerializer.Deserialize<CompanySettings>(invoice.CompanySnapshotJson)!;invoice.CompanySnapshotJson=JsonSerializer.Serialize(seller with {IBAN="IR001234567890123456789012",CardNumber="0012345678901234"});
        var model=InvoiceDetailPresentation.FromDocument(invoice);var layout=new InvoicePrintDocument(model);var page=layout.Document.Pages[^1].Child;
        var bank=Descendants<TextBlock>(page).Single(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text==model.BankPaymentInstruction);
        Assert.Equal(18,bank.DesiredSize.Height,1);Assert.True(bank.ActualHeight<36);Assert.True(bank.FontSize>=12);Assert.Equal(8,Assert.IsType<Border>(bank.Parent).Padding.Top);
        Assert.Equal(FlowDirection.RightToLeft,bank.FlowDirection);Assert.Contains(bank.Inlines.OfType<System.Windows.Documents.Run>(),r=>r.Text=="IR001234567890123456789012" && r.FlowDirection==FlowDirection.LeftToRight);
        static bool Blue(Brush? brush)=>brush is SolidColorBrush b && b.Color==Color.FromRgb(180,198,231);
        var sectionTitles=Descendants<TextBlock>(page).Where(t=>Blue(t.Background)).Select(t=>t.Text).ToArray();
        Assert.Equal(new[]{"مشخصات فروشنده","مشخصات خریدار","مشخصات کالا یا خدمات مورد معامله"},sectionTitles);
        var colored=Descendants<Border>(page).Where(b=>Blue(b.Background)).ToArray();Assert.Equal(7,colored.Length);
        Assert.All(colored,b=>Assert.Contains(Descendants<TextBlock>(b),t=>t.Text=="جمع کل :" || t.Text==InvoiceDetailPresentation.FromDocument(Sample(2)).AmountWords || char.IsAsciiDigit(t.Text[0])));
        var parties=Descendants<StackPanel>(page).Where(stack=>stack.Children.OfType<Grid>().Count()==3 && stack.Children.OfType<Grid>().All(row=>row.ColumnDefinitions.Count==3)).ToArray();Assert.Equal(2,parties.Length);
        var partyColumns=parties.Select(stack=>stack.Children.OfType<Grid>().First().ColumnDefinitions.ToArray()).ToArray();
        foreach(var columns in partyColumns)
        {
            Assert.All(columns,c=>Assert.Equal(GridUnitType.Star,c.Width.GridUnitType));Assert.Equal(new[]{4d,2d,4d},columns.Select(c=>c.Width.Value));
            Assert.InRange(columns[0].ActualWidth,100,layout.Document.DocumentPaginator.PageSize.Width*.6);Assert.Equal(columns[0].ActualWidth,columns[2].ActualWidth,2);Assert.Equal(columns[0].ActualWidth/2,columns[1].ActualWidth,2);
        }
        Assert.Equal(partyColumns[0][0].ActualWidth,partyColumns[1][0].ActualWidth,2);
        return Task.CompletedTask;
    });

    [Fact]
    public void BankSentenceUsesOnlyIssuedSnapshotAndLongBankingWrapsReadably()=>WpfTest.Run(()=>
    {
        var invoice=Sample(2);var seller=new CompanySettings {CompanyName="دارندهٔ حساب ثبت‌شده",BankName="بانک اسنپ‌شات",IBAN="IR"+new string('7',24),CardNumber=new string('8',16)};
        invoice.CompanySnapshotJson=JsonSerializer.Serialize(seller);var before=JsonSerializer.Serialize(invoice);var model=InvoiceDetailPresentation.FromDocument(invoice);
        Assert.Equal("لطفآ مبلغ فوق را به شماره شبا بانک اسنپ‌شات "+seller.IBAN+" و شماره کارت "+seller.CardNumber+" به نام "+seller.CompanyName+" واریز نمایید .",model.BankPaymentInstruction);
        var layout=new InvoicePrintDocument(model);Assert.Contains(model.BankPaymentInstruction!,PageText(layout,layout.Pages.Count-1));Assert.Equal(before,JsonSerializer.Serialize(invoice));
        seller.CompanyName=string.Join(" ",Enumerable.Repeat("نام بلند دارندهٔ حساب",16));invoice.CompanySnapshotJson=JsonSerializer.Serialize(seller);model=InvoiceDetailPresentation.FromDocument(invoice);layout=new InvoicePrintDocument(model);
        var bank=Descendants<TextBlock>(layout.Document.Pages[^1].Child).Single(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text==model.BankPaymentInstruction);Assert.True(bank.FontSize>=12);Assert.True(bank.DesiredSize.Height>18);Assert.Equal(TextWrapping.Wrap,bank.TextWrapping);
        Assert.All(layout.Pages[^1].Pieces.Where(p=>p.Kind=="signatures"),p=>Assert.True(p.Height>=108));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(2)][InlineData(13)]
    public void ExplicitPdfExportUsesTheSameNativePagesWhenLocalQaIsRequested(int count)=>WpfTest.Run(async()=>
    {
        var root=Environment.GetEnvironmentVariable("TANDIS_PRINT_PDF_QA");if(root is null)return;
        Directory.CreateDirectory(root);var invoice=Sample(count);var before=JsonSerializer.Serialize(invoice);var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        var path=Path.Combine(root,$"{count}-items.pdf");await InvoicePdfExporter.SaveAsync(layout,path);
        var bytes=File.ReadAllBytes(path);Assert.True(bytes.Length>1000);Assert.Equal("%PDF-",System.Text.Encoding.ASCII.GetString(bytes,0,5));Assert.Equal(before,JsonSerializer.Serialize(invoice));
        await Assert.ThrowsAsync<DataValidationException>(()=>InvoicePdfExporter.SaveAsync(layout,Path.Combine(root,"invalid.txt")));
    });
}
