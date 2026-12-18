using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.Printing;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class DecimalQuantity971Tests
{
    [Theory]
    [InlineData("105.5",105500000L)][InlineData("۱۰۵٫۵",105500000L)]
    [InlineData("105/5",105500000L)][InlineData("۱۰۵/۵",105500000L)][InlineData("١٠٥/٥",105500000L)]
    [InlineData("105/123456",105123456L)][InlineData("0/000001",1L)]
    [InlineData("9223372036854/775807",long.MaxValue)]
    public void DecimalSeparatorsNormalizeToExactMicros(string text,long micros)
        =>Assert.Equal(micros,InvoiceCalculator.ParseQuantity(text));

    [Theory]
    [InlineData("105/5.0")][InlineData("105/5/2")][InlineData("105٫5/0")]
    [InlineData("105/1234567")][InlineData("105.5000000")][InlineData("0/0")]
    [InlineData("-105/5")][InlineData("1,000/5")][InlineData("1e2")][InlineData("105/")]
    [InlineData("9223372036854/775808")]
    public void AmbiguousInvalidAndOverPreciseInputIsRejectedInFull(string text)
        =>Assert.Throws<DataValidationException>(()=>InvoiceCalculator.ParseQuantity(text));

    [Theory]
    [InlineData("105.5")][InlineData("۱۰۵٫۵")][InlineData("105/5")]
    public void ExactQuantitySurvivesDraftIssueSameNumberCorrectionAndHistory(string input)
    {
        using var f=new RevisionFixture();var row=new InvoiceLineViewModel(f.Original.Items[0],()=>1000)
            {QuantityText=input,PriceText="1,850,000",DiscountText="0"};
        Assert.Equal(new LineAmounts(195175000,0,195175000,19517500,214692500),row.Amounts);
        var draft=f.Invoices.SaveDraft(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=101,Items=[row.ToLine()]});
        Assert.Equal(105500000,f.Invoices.Get(draft.Id).Items[0].QuantityMicros);
        var issued=f.Invoices.Issue(f.Invoices.Get(draft.Id),"101");
        Assert.Equal(new InvoiceTotals(195175000,0,195175000,19517500,214692500),issued.Totals);
        Assert.Equal("105.5",InvoiceDetailPresentation.FromDocument(issued).Items[0].Quantity);
        row.QuantityText="105/500001";var corrected=f.Corrections.Correct(issued with {Items=[row.ToLine()]},"اصلاح مقدار اعشاری",true);
        Assert.Equal("101",corrected.InvoiceNumber);Assert.Equal(105500001,corrected.Items[0].QuantityMicros);
        Assert.Equal(new InvoiceTotals(195175002,0,195175002,19517500,214692502),corrected.Totals);
        var history=Assert.Single(f.Corrections.History(issued.Id));
        Assert.Equal(105500000,history.Before.Items[0].QuantityMicros);Assert.Equal(issued.Totals,history.Before.Totals);
        Assert.Equal(105500001L,f.Sql($"SELECT QuantityMicros FROM InvoiceItems WHERE InvoiceId={issued.Id}"));
        Assert.Equal(102L,f.Sql("SELECT NextInvoiceNumber FROM CompanySettings"));
    }

    [Theory]
    [InlineData(ProductCategories.Concrete)][InlineData(ProductCategories.Temporary)]
    public void ItemDialogKeepsTypedSlashDecimalRejectsInvalidEditAndPreservesPriceAndCategory(string category)=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var product=db.Store.SaveProduct(new() {Name="کالای اعشاری",ProductCode="P-105",Unit="متر مربع",Category=category,DefaultUnitPriceMinor=1850000});
        InvoiceLine? applied=null;var editor=new InvoiceItemEditorViewModel(db.Store,new(),1000,true,line=>applied=line);
        var dialog=new InvoiceItemDialog(editor);await editor.InitializeAsync();editor.SelectedCategory=category;editor.Row.SelectedProduct=product;
        var input=Assert.IsType<TextBox>(dialog.FindName("QuantityInput"));input.SetCurrentValue(TextBox.TextProperty,"105/5");
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        Assert.Equal("105/5",editor.Row.QuantityText);Assert.Equal(214692500,editor.Row.Amounts!.Final);
        await editor.SubmitAsync();Assert.False(editor.IsError,editor.Message);Assert.Equal(105500000,applied!.QuantityMicros);Assert.Equal(1850000,applied.UnitPriceRials);
        applied=null;var editing=new InvoiceItemEditorViewModel(db.Store,editor.Row.ToLine(),1000,false,line=>applied=line);
        await editing.InitializeAsync();Assert.Equal(category,editing.SelectedCategory);
        editing.Row.QuantityText="105/1234567";await editing.SubmitAsync();Assert.True(editing.IsError);Assert.Null(applied);
        Assert.Equal("105/1234567",editing.Row.QuantityText); // Invalid decimals are neither truncated nor applied.
        editing.Row.QuantityText="۱۰۵٫۵";editing.Row.PriceText="1,850,001";await editing.SubmitAsync();Assert.False(editing.IsError,editing.Message);
        Assert.Equal(105500000,applied!.QuantityMicros);Assert.Equal(1850001,applied.UnitPriceRials);dialog.Close();
    });

    [Fact]
    public void EditorKeepsCodeDescriptionAndActionsDistinctAndOnlyIncreasesTotalValueGap()=>WpfTest.Run(async()=>
    {
        using var db=new TestDatabase();var vm=new InvoiceEditorViewModel(db.Store,new TandisInvoice.Infrastructure.SqliteInvoiceStore(new(db.Paths)));
        var view=new InvoiceEditorView(vm);await vm.InitializeAsync();
        var grid=(DataGrid)view.FindName("InvoiceItems");
        var columns=grid.Columns.OfType<DataGridTextColumn>().ToArray();
        Assert.Equal("ProductCode",((Binding)columns[0].Binding).Path.Path);Assert.Equal("کد کالا",columns[0].Header);
        Assert.Equal("ProductName",((Binding)columns[1].Binding).Path.Path);Assert.Equal("شرح کالا و خدمات",columns[1].Header);
        Assert.Single(grid.Columns.OfType<DataGridTemplateColumn>());
        var totals=(Border)view.FindName("EditorTotalsSection");var panel=(WrapPanel)((StackPanel)totals.Child).Children[1];
        Assert.Equal(5,panel.Children.Count);
        foreach(var metric in panel.Children)
        {
            var stack=metric is Border border ? (StackPanel)border.Child : (StackPanel)metric;
            Assert.Equal(6,((TextBlock)stack.Children[1]).Margin.Top);
        }
        totals.Measure(new Size(820,double.PositiveInfinity));totals.Arrange(new Rect(0,0,820,totals.DesiredSize.Height));totals.UpdateLayout();
        var positions=panel.Children.OfType<FrameworkElement>().Select(e=>e.TransformToAncestor(panel).Transform(new Point()).Y).ToArray();
        Assert.InRange(positions.Max()-positions.Min(),0,4);
    });
}
