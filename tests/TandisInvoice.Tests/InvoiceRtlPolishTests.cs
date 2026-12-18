using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class InvoiceRtlPolishTests
{
    private static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T value)yield return value;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Children<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static void Layout(FrameworkElement view,double width)
    {view.Measure(new Size(width,double.PositiveInfinity));view.Arrange(new Rect(0,0,width,view.DesiredSize.Height));view.UpdateLayout();}
    [Fact]
    public void ProposedNumberHasExplicitGapWithUnchangedBindingAndKeyboardTarget()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var model=new InvoiceEditorViewModel(db.Store,new SqliteInvoiceStore(new(db.Paths)));var view=new InvoiceEditorView(model);await model.InitializeAsync();
        var label=(Label)view.FindName("ProposedNumberCaption");var input=(TextBox)view.FindName("ProposedNumberInput");var panel=(Border)view.FindName("ProposedNumberPanel");Layout(panel,900);
        Assert.Same(input,label.Target);Assert.Equal(2,Grid.GetColumn(input));Assert.Equal(8,((Grid)label.Parent).ColumnDefinitions[1].ActualWidth);
        var a=label.TransformToAncestor(panel).TransformBounds(new Rect(label.RenderSize));var b=input.TransformToAncestor(panel).TransformBounds(new Rect(input.RenderSize));Assert.True(Math.Max(a.Left-b.Right,b.Left-a.Right)>=8-.1,$"Caption {a}; input {b}");
        Assert.Equal("ProposedNumberText",BindingOperations.GetBinding(input,TextBox.TextProperty)!.Path.Path);Assert.Equal(210,input.Width);Assert.Equal(FlowDirection.LeftToRight,input.FlowDirection);
    });
    [Theory]
    [InlineData(380)][InlineData(1050)][InlineData(1400)]
    public void DisplayTotalsStayAssociatedInRtlRowAndWrapSafelyOnNarrowWidths(double width)=>WpfTest.Run(()=>
    {
        var data=InvoiceDetailPresentation.FromDocument(new() {Totals=new(123456789,1234,123455555,12345556,135801111)});var view=new InvoiceDetailView(data);
        var section=(GroupBox)view.FindName("TotalsSection");Layout(section,width);
        var row=(Grid)view.FindName("DisplayTotalsRow");var items=(ItemsControl)view.FindName("DisplayBreakdown");var final=(Border)view.FindName("FinalTotalPanel");Assert.Equal(FlowDirection.RightToLeft,row.FlowDirection);
        var finalBounds=final.TransformToAncestor(row).TransformBounds(new Rect(final.RenderSize));
        Assert.Equal(data.Breakdown,items.Items.Cast<DetailField>());Assert.True(double.IsNaN(items.Width));
        var blocks=Children<StackPanel>(items).Where(p=>p.DataContext is DetailField && p.Children.Count==2 && p.Children[0] is TextBlock).ToArray();Assert.Equal(4,blocks.Length);
        foreach(var block in blocks)
        {
            var field=(DetailField)block.DataContext;Assert.Equal(field.Label,((TextBlock)block.Children[0]).Text);Assert.Equal(field.Value,((TextBlock)block.Children[1]).Text);
            var bounds=block.TransformToAncestor(row).TransformBounds(new Rect(block.RenderSize));Assert.InRange(bounds.Left,-.1,row.ActualWidth);Assert.InRange(bounds.Right,0,row.ActualWidth+.1);
            Assert.True(bounds.Right<=finalBounds.Left+.1 || bounds.Left>=finalBounds.Right-.1,$"Summary {bounds}; final {finalBounds}");
        }
        var ys=blocks.Select(p=>p.TranslatePoint(new Point(),row).Y).Distinct().ToArray();if(width>=1000)Assert.Single(ys);else Assert.True(ys.Length>1);
        Assert.Equal(data.FinalAmount.Replace(" ریال",""),((TextBlock)view.FindName("ViewerFinalAmount")).Text);Assert.Equal(data.AmountWords,((TextBlock)view.FindName("DetailAmountWords")).Text);
        return Task.CompletedTask;
    });
    private sealed class BankSelection
    {
        public CompanyBankAccount[] BankAccounts {get;}=[new() {Id=1,BankName="بانک آزمایشی",IBAN="IR001234567890123456789012",CardNumber="0012345678901234"},new() {Id=2,BankName="بانک دوم",IBAN="IR009876543210987654321098",CardNumber="0098765432109876"}];
        public long? SelectedBankAccountId {get;set;}=1;
    }
    [Fact]
    public void BankSelectionAndDropdownStyleAreRightAlignedWithoutChangingDigitsOrSelection()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var model=new InvoiceEditorViewModel(db.Store,new SqliteInvoiceStore(new(db.Paths)));var view=new InvoiceEditorView(model);await model.InitializeAsync();
        var combo=(ComboBox)view.FindName("BankAccountSelector");var selection=new BankSelection();combo.DataContext=selection;Layout(combo,850);
        var settings=new SettingsView(new SettingsViewModel(db.Store));var settingsCombo=(ComboBox)settings.FindName("BankAccountSelection");
        Assert.Equal(FlowDirection.RightToLeft,combo.FlowDirection);Assert.Equal(HorizontalAlignment.Stretch,combo.HorizontalContentAlignment);
        Assert.Same(combo.FindResource("BankAccountComboBox"),combo.Style);Assert.Same(settingsCombo.FindResource("BankAccountComboBox"),settingsCombo.Style);
        Assert.Equal(settingsCombo.FlowDirection,combo.FlowDirection);Assert.Equal(settingsCombo.HorizontalContentAlignment,combo.HorizontalContentAlignment);
        Assert.Same(combo.ItemTemplate,combo.SelectionBoxItemTemplate);
        Assert.Equal("Id",combo.SelectedValuePath);Assert.Equal(1L,combo.SelectedValue);combo.SetCurrentValue(ComboBox.SelectedValueProperty,2L);Assert.Equal(2L,selection.SelectedBankAccountId);
        foreach(var account in selection.BankAccounts)
        {
            var item=new ComboBoxItem {Content=account,ContentTemplate=combo.ItemTemplate,Style=combo.ItemContainerStyle};Layout(item,850);Assert.Equal(FlowDirection.RightToLeft,item.FlowDirection);Assert.Equal(HorizontalAlignment.Stretch,item.HorizontalContentAlignment);
            var text=Assert.Single(Children<TextBlock>(item),t=>t.Text==account.Label);Assert.Equal(FlowDirection.RightToLeft,text.FlowDirection);Assert.Equal(TextAlignment.Left,text.TextAlignment);
            var settingsText=(TextBlock)settingsCombo.ItemTemplate.LoadContent();Assert.Equal(settingsText.TextAlignment,text.TextAlignment);Assert.Equal(settingsText.FlowDirection,text.FlowDirection);
            Assert.Contains(account.IBAN,text.Text);Assert.Contains(account.CardNumber,text.Text);Assert.StartsWith("IR00",account.IBAN);Assert.StartsWith("00",account.CardNumber);
        }
    });
    [Fact]
    public void BankSelectionAndDropdownGlyphsReachPhysicalRightEdge()=>WpfTest.Run(()=>
    {
        using var db=new TestDatabase();var settings=new SettingsView(new SettingsViewModel(db.Store));var style=(Style)settings.FindResource("BankAccountComboBox");var account=new BankSelection().BankAccounts[0];
        var combo=new ComboBox {Style=style,ItemsSource=new[]{account},SelectedIndex=0};
        void Check(FrameworkElement control,string kind)
        {
            var host=new Border {FlowDirection=FlowDirection.LeftToRight,Child=control};Layout(host,850);
            // Off-screen WPF drawing only; no desktop/window/popup or image file.
            var bitmap=new RenderTargetBitmap(850,(int)Math.Ceiling(host.ActualHeight),96,96,PixelFormats.Pbgra32);bitmap.Render(host);
            var text=Assert.Single(Children<TextBlock>(control),t=>t.Text==account.Label);var drawing=VisualTreeHelper.GetDrawing(text);Assert.NotNull(drawing);
            var bounds=text.TransformToAncestor(host).TransformBounds(drawing.Bounds);
            Assert.True(host.ActualWidth-bounds.Right is >=0 and <=20,$"{kind}: glyphs {bounds}; text width {text.ActualWidth}; right inset {host.ActualWidth-bounds.Right}");
            Assert.Equal(account.Label,text.Text);Assert.Contains(account.IBAN,text.Text);Assert.Contains(account.CardNumber,text.Text);
        }
        Check(combo,"selected");Check(new ComboBoxItem {Style=combo.ItemContainerStyle,Content=account,ContentTemplate=combo.ItemTemplate},"dropdown");
        return Task.CompletedTask;
    });
    [Fact]
    public void TemporaryPreviewIsRenamedAndStillReadOnlySeparateFromPersistentImport()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();using var file=new SummaryFixture();var model=new HistoricalSummaryViewModel(new HistoricalSummaryReader(),summaries:new SqliteInvoiceSummaryReader(new(db.Paths)),legacyImports:new SqliteLegacyHistoryImportStore(new(db.Paths)));var view=new HistoricalSummaryView(model);Layout(view,1000);
        var buttons=Children<Button>(view).ToArray();Assert.Single(buttons,b=>Equals(b.Content,"نمایش موقت Excel"));Assert.Single(buttons,b=>Equals(b.Content,"افزودن سوابق از Excel"));Assert.DoesNotContain(buttons,b=>Equals(b.Content,"پیش‌نمایش Excel"));
        var before=ExcelPilotFixture.Hash(db.Paths.DatabasePath);await model.OpenAsync(file.PathName);Assert.False(model.IsError,model.Message);Assert.Equal(2,model.Preview!.Rows.Count);Assert.True(((DataGrid)view.FindName("SummaryGrid")).IsReadOnly);Assert.Equal(before,ExcelPilotFixture.Hash(db.Paths.DatabasePath));Assert.False(HistoricalImportDemo.HasSchema(new SqliteConnectionFactory(db.Paths)));
    });
}
