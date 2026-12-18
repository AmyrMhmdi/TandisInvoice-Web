using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class FontLayoutRefinementTests(ITestOutputHelper output)
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Layout(FrameworkElement view,double width=1050)
    {view.Measure(new Size(width,740));view.Arrange(new Rect(0,0,width,740));view.UpdateLayout();}
    private static InvoiceDocument Invoice(int count=2)
    {
        var value=new InvoiceDocument {Status=InvoiceStatus.Issued,InvoiceNumber="100",TaxBasisPoints=1000,
            CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings {CompanyName="فروشنده",Address="نشانی",Phone="02112345678"}),
            Customer=new() {Name="خریدار",Address="نشانی خریدار",Phone="02112345679"},
            Items=Enumerable.Range(1,count).Select(i=>new InvoiceLine {ProductName="کالای بتنی "+i,ProductCode="TB-123/"+i,Unit="عدد",QuantityMicros=1250000,UnitPriceRials=101,DiscountRials=1}).ToArray()};
        value.Totals=InvoiceCalculator.Calculate(value);return value;
    }

    [Fact]
    public void ApplicationRowsUseStoredAmountsFirstAndCalculatorOnlyForValidUnstoredRows()
    {
        var value=Invoice();var before=JsonSerializer.Serialize(value);
        var detail=InvoiceDetailPresentation.FromDocument(value);
        Assert.All(detail.Items,item=> {Assert.Equal("126 ریال",item.Gross);Assert.Equal("125 ریال",item.Net);Assert.Equal("13 ریال",item.Tax);Assert.Equal("138 ریال",item.Final);});
        Assert.Equal(before,JsonSerializer.Serialize(value));Assert.All(value.Items,item=>Assert.Null(item.StoredAmounts));
        value.Items=[value.Items[0] with {StoredAmounts=new(777,1,776,78,854)},value.Items[1] with {QuantityMicros=0}];
        detail=InvoiceDetailPresentation.FromDocument(value);
        Assert.Equal("777 ریال",detail.Items[0].Gross);Assert.Equal("854 ریال",detail.Items[0].Final);
        Assert.Contains("ثبت نشده",detail.Items[1].Final);Assert.DoesNotContain("بازگشایی",detail.Items[1].Final);
        // Historical extraction never uses the application calculator to fill absent cells.
        using var history=new DetailFixture();history.Edit(d=>TandisInvoice.Infrastructure.Excel.ExcelXml.Value(d,"P16",""));
        var parsed=history.Read();var summary=history.Source.Read();
        var historical=InvoiceDetailPresentation.FromExtraction(summary.Rows[0],summary.Headers,parsed.Sheets.Single(),parsed);
        Assert.Contains("ثبت نشده",historical.HeaderFields.Single(f=>f.Label=="نرخ مالیات داخل برگه").Value);
    }

    [Fact]
    public void InstalledFontCoversFormsControlsDetailsAndPreviewWithSafeFallback() => WpfTest.Run(async()=>
    {
        output.WriteLine("B Nazanin installed: "+AppTypography.HasNazanin);
        output.WriteLine("Font chain: "+AppTypography.Family.Source);
        Assert.Contains("#Vazirmatn",AppTypography.Family.Source);
        Assert.Equal("B Nazanin, Tahoma",AppTypography.PrintFamily.Source);
        using var db=new TestDatabase();
        var editorModel=new InvoiceEditorViewModel(db.Store,new TandisInvoice.Infrastructure.SqliteInvoiceStore(new(db.Paths)));
        var editor=new InvoiceEditorView(editorModel);await editorModel.InitializeAsync();
        var views=new FrameworkElement[] {editor,new CustomersView(new(db.Store)),new ProductsView(new(db.Store)),new SettingsView(new(db.Store)),new InvoiceDetailView(InvoiceDetailPresentation.FromDocument(Invoice()))};
        foreach(var view in views)
        {
            Layout(view);
            Assert.Equal(AppTypography.Family,view.GetValue(TextElement.FontFamilyProperty));
            Assert.All(Descendants<TextBlock>(view),text=>Assert.Equal(AppTypography.Family,text.FontFamily));
            Assert.All(Descendants<Control>(view),control=>Assert.Equal(AppTypography.Family,control.FontFamily));
        }
        foreach(var type in new[]{typeof(ToolTip),typeof(ContextMenu),typeof(MenuItem)})
        {
            var style=(Style)editor.FindResource(type);
            Assert.Contains(style.Setters.OfType<Setter>(),setter=>setter.Property==Control.FontFamilyProperty && Equals(setter.Value,AppTypography.Family));
        }
        var dialog=new DialogWindow();Assert.Equal(AppTypography.Family,dialog.FontFamily);dialog.Close();
        var preview=new InvoicePrintPreview(InvoiceDetailPresentation.FromDocument(Invoice()));Assert.Equal(AppTypography.Family,preview.FontFamily);preview.Close();
        var fallback=new TextBlock {Text="فاکتور 123",FontFamily=new("TandisMissingFont-58B399, Tahoma"),FontSize=AppTypography.BodySize};
        Layout(fallback,400);Assert.True(fallback.DesiredSize.Width>0);Assert.True(double.IsFinite(fallback.DesiredSize.Height));
    });

    [Theory]
    [InlineData(2,1)][InlineData(6,1)][InlineData(13,3)]
    public void PrintUsesSameFontForPersianHeadersNumbersAndCodesWithoutChangingPagination(int count,int pages) => WpfTest.Run(()=>
    {
        var invoice=Invoice(count);var before=JsonSerializer.Serialize(invoice);
        var layout=new InvoicePrintDocument(InvoiceDetailPresentation.FromDocument(invoice));
        output.WriteLine($"Items {count}; pages {layout.Pages.Count}; header {layout.HeaderHeight}; body {layout.BodyHeight}; Nazanin {AppTypography.HasNazanin}");
        Assert.Equal(pages,layout.Pages.Count);Assert.Equal(64,layout.Margins.Left);Assert.Equal(32,layout.Margins.Top);
        Assert.InRange(layout.Pages[0].Pieces.Count(p=>p.Kind=="item"),1,6);
        foreach(var page in layout.Document.Pages.Select(p=>p.Child))
        {
            Assert.All(Descendants<TextBlock>(page),text=>Assert.Equal(AppTypography.PrintFamily,text.FontFamily));
            foreach(var text in Descendants<TextBlock>(page).Where(t=>t.TextWrapping==TextWrapping.NoWrap))
            {
                var measured=new FormattedText(text.Text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(text.FontFamily,text.FontStyle,text.FontWeight,text.FontStretch),text.FontSize,Brushes.Black,1);
                Assert.True(measured.WidthIncludingTrailingWhitespace<=text.ActualWidth+.2,$"Clipped {text.Text}");
            }
        }
        Assert.Equal(before,JsonSerializer.Serialize(invoice));return Task.CompletedTask;
    });

    [Fact]
    public void EmptyDraftZeroWordsAreHiddenButFreeItemsKeepCorrectWords() => WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var vm=new InvoiceEditorViewModel(db.Store,new TandisInvoice.Infrastructure.SqliteInvoiceStore(new(db.Paths)));
        var view=new InvoiceEditorView(vm);await vm.InitializeAsync();
        var words=(TextBlock)view.FindName("AmountWordsLabel");
        Assert.Equal("صفر ریال",vm.AmountInWords);Assert.False(vm.ShowAmountWords);Assert.Equal(Visibility.Collapsed,words.Visibility);
        var itemEditor=vm.CreateItemEditor();await itemEditor.InitializeAsync();
        itemEditor.SelectedCategory=ProductCategories.Concrete;
        itemEditor.Row.SelectedProduct=new Product {Id=1,Name="رایگان",Unit="عدد",Category=ProductCategories.Concrete,DefaultUnitPriceMinor=0};
        await itemEditor.SubmitAsync();Assert.False(itemEditor.IsError,itemEditor.Message);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        Assert.True(vm.ShowAmountWords);Assert.Equal(Visibility.Visible,words.Visibility);Assert.Equal("صفر ریال",words.Text);
        vm.RemoveItemCommand.Execute(vm.Items[0]);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        Assert.False(vm.ShowAmountWords);Assert.Equal(Visibility.Collapsed,words.Visibility);
        var detail=InvoiceDetailPresentation.FromDocument(new());var viewer=new InvoiceDetailView(detail);
        Layout(viewer);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.DataBind);
        Assert.Equal("0",((TextBlock)viewer.FindName("ViewerFinalAmount")).Text);
        Assert.Equal(detail.AmountWords,((TextBlock)viewer.FindName("DetailAmountWords")).Text);
    });

    [Theory]
    [InlineData(470)][InlineData(820)]
    public void TotalsAlignAtWideWidthsAndWrapAtNarrowWidthsWithoutClipping(double width) => WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var vm=new InvoiceEditorViewModel(db.Store,new TandisInvoice.Infrastructure.SqliteInvoiceStore(new(db.Paths)));
        var view=new InvoiceEditorView(vm);await vm.InitializeAsync();
        var totals=(Border)view.FindName("EditorTotalsSection");
        var panel=(WrapPanel)((StackPanel)totals.Child).Children[1];
        var final=(Border)view.FindName("EditorFinalTotalPanel");
        var summary=panel.Children.OfType<StackPanel>().First();
        totals.Measure(new Size(width,double.PositiveInfinity));totals.Arrange(new Rect(0,0,width,totals.DesiredSize.Height));totals.UpdateLayout();
        Assert.True(final.Margin.Left>=8);Assert.Equal(new Thickness(0),final.BorderThickness);
        var finalY=final.TranslatePoint(new Point(),panel).Y;var summaryY=summary.TranslatePoint(new Point(),panel).Y;
        if(width>=800)Assert.InRange(Math.Abs(finalY-summaryY),0,4);
        else Assert.True(finalY>summaryY);
        var bounds=summary.TransformToAncestor(panel).TransformBounds(new Rect(summary.RenderSize));
        Assert.InRange(bounds.Right,1,panel.ActualWidth+.1);
        var viewer=new InvoiceDetailView(InvoiceDetailPresentation.FromDocument(Invoice()));
        Assert.InRange(((TextBlock)viewer.FindName("ViewerFinalAmount")).FontSize,18,20);
    });
}
