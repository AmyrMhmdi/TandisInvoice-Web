using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceNotesPolishTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotesInputSavesAndReopensNewAndExistingDraftsWithoutChangingOtherFields(bool newInvoice)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);
        var draft=newInvoice ? null : store.SaveDraft(NumberSafetyTests.Document(f,4001));
        var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,draft?.Id);var view=new InvoiceEditorView(vm);await vm.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        vm.Description="شرح مستقل سفارش";var before=vm.Totals;
        var input=(TextBox)view.FindName("NotesInput");Assert.True(input.AcceptsReturn);Assert.True(input.IsEnabled);
        input.Text="تحویل در محل پروژه\nهماهنگی پیش از ارسال: DEMO-01";
        input.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();Assert.Equal(input.Text,vm.Notes);Assert.True(vm.HasUnsavedChanges);
        await vm.SaveDraftAsync();Assert.False(vm.IsError,vm.Message);
        var reopened=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),new SqliteInvoiceStore(f.Factory),vm.InvoiceId);await reopened.InitializeAsync();
        Assert.Equal(input.Text,reopened.Notes);Assert.Equal(vm.Description,reopened.Description);Assert.Equal(before,reopened.Totals);Assert.False(reopened.HasUnsavedChanges);
        reopened.Notes="ویرایش دوم یادداشت\nخط دوم";await reopened.SaveDraftAsync();Assert.False(reopened.IsError,reopened.Message);
        var saved=store.Get(vm.InvoiceId);Assert.Equal(reopened.Notes,saved.Notes);Assert.Equal(vm.Description,saved.Description);Assert.Equal(before,saved.Totals);Assert.Equal(3000,f.Scalar("SELECT NextInvoiceNumber FROM CompanySettings"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IssuedAndCancelledNotesAreSnapshotsAndRemainReadOnly(bool cancel)=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var store=new SqliteInvoiceStore(f.Factory);var document=NumberSafetyTests.Document(f,4001);
        document.Notes="یادداشت دستی اصلی\nتحویل با هماهنگی";document.Description="شرح جداگانه";
        var line=document.Items.Single() with {QuantityMicros=1250000,UnitPriceRials=101,DiscountRials=1};document.Items=[line];document.TaxBasisPoints=1000;
        var issued=store.Issue(document,"4001");if(cancel)issued=store.Cancel(issued.Id,issued.Revision,"ابطال آزمایشی");
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);var presentation=InvoiceDetailPresentation.FromDocument(store.Get(issued.Id));
        Assert.Equal(document.Notes,presentation.Notes);Assert.DoesNotContain(document.Description,presentation.Notes);
        Assert.Equal(new InvoiceTotals(126,1,125,13,138),issued.Totals);Assert.Equal("138 ریال",presentation.FinalAmount);Assert.Contains("ریال",presentation.AmountWords);Assert.DoesNotContain("تومان",presentation.AmountWords);
        Assert.Throws<DataValidationException>(()=>store.SaveDraft(issued with {Notes="تغییر غیرمجاز"}));
        var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),store,issued.Id);var view=new InvoiceEditorView(vm);await vm.InitializeAsync();
        Assert.False(((TextBox)view.FindName("NotesInput")).IsEnabled);Assert.False(vm.SaveDraftCommand.CanExecute(null));Assert.Equal(document.Notes,vm.DetailPresentation.Notes);
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
    });

    [Fact]
    public void ViewerSeparatesNotesSignaturesAndBankingWithReadableRialTotalsOnPhysicalLeft()=>WpfTest.Run(async()=>
    {
        var model=InvoiceDetailPresentation.FromDocument(new() {InvoiceNumber="2129",Notes="یادداشت دستی",Totals=new(1000,10,990,99,1089)});
        var view=new InvoiceDetailView(model);Layout(view);await Dispatcher.Yield(DispatcherPriority.ContextIdle);view.UpdateLayout();
        Assert.True(view.FontSize>=15);var notes=(GroupBox)view.FindName("NotesSection");var signatures=(GroupBox)view.FindName("SignaturesSection");var bank=(GroupBox)view.FindName("BankingSection");var totals=(GroupBox)view.FindName("TotalsSection");
        Assert.Equal("توضیحات",notes.Header);Assert.Equal(model.Notes,((TextBlock)view.FindName("ViewerNotes")).Text);
        var parent=(Panel)notes.Parent;Assert.True(parent.Children.IndexOf(totals)<parent.Children.IndexOf(notes));Assert.True(parent.Children.IndexOf(notes)<parent.Children.IndexOf(signatures));Assert.True(parent.Children.IndexOf(signatures)<parent.Children.IndexOf(bank));
        var final=(Border)view.FindName("FinalTotalPanel");var totalsRow=(Panel)final.Parent;var finalBounds=final.TransformToAncestor(totalsRow).TransformBounds(new Rect(0,0,final.ActualWidth,final.ActualHeight));Assert.InRange(totalsRow.ActualWidth-finalBounds.Right,0,30);Assert.Equal(1,Grid.GetColumn(final));Assert.Equal(FlowDirection.RightToLeft,totalsRow.FlowDirection);
        Assert.Equal(new Thickness(0),final.BorderThickness);Assert.Null(final.BorderBrush);
        var words=(TextBlock)view.FindName("DetailAmountWords");Assert.Same(totals.Content,words.Parent);Assert.Equal(model.AmountWords,words.Text);
        var amount=(TextBlock)view.FindName("ViewerFinalAmount");Assert.Equal("1,089",amount.Text);Assert.InRange(amount.FontSize,18,20);Assert.Equal(FontWeights.Bold,amount.FontWeight);Assert.Equal(4,model.Breakdown.Count);Assert.Equal(5,model.Totals.Count);
        Assert.All(Descendants(view).OfType<TextBlock>(),t=>Assert.DoesNotContain("تومان",t.Text));
        var grid=(DataGrid)view.FindName("DetailItems");Assert.Equal(11,grid.Columns.Count);Assert.True(grid.BorderThickness.Left>=1.5);Assert.Equal(ScrollBarVisibility.Auto,ScrollViewer.GetHorizontalScrollBarVisibility(grid));
    });

    [Fact]
    public void DraftEntryUsesOnlyRialsAndKeepsNotesOutsideDescriptionAndTotals()=>WpfTest.Run(async()=>
    {
        using var f=new ImportFixture();var vm=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),new SqliteInvoiceStore(f.Factory));var view=new InvoiceEditorView(vm);await vm.InitializeAsync();Layout(view);await Dispatcher.Yield(DispatcherPriority.ContextIdle);view.UpdateLayout();
        Assert.Null(view.FindName("TomanAmountLabel"));Assert.All(Descendants(view).OfType<TextBlock>(),t=>Assert.DoesNotContain("تومان",t.Text));
        var notes=(TextBox)view.FindName("NotesInput");Assert.Equal("Notes",Assert.IsType<Binding>(BindingOperations.GetBindingBase(notes,TextBox.TextProperty)).Path.Path);Assert.Equal(1,Descendants(view).OfType<TextBox>().Count(t=>BindingOperations.GetBinding(t,TextBox.TextProperty)?.Path.Path=="Notes"));
        var final=(Border)view.FindName("EditorFinalTotalPanel");var totals=(Border)view.FindName("EditorTotalsSection");Assert.True(final.TransformToAncestor((Panel)final.Parent).TransformBounds(new Rect(0,0,final.ActualWidth,final.ActualHeight)).Left>=8);Assert.Equal(FlowDirection.RightToLeft,((Panel)final.Parent).FlowDirection);
        var notesSection=(Border)view.FindName("EditorNotesSection");var parent=(Panel)notesSection.Parent;Assert.True(parent.Children.IndexOf(totals)<parent.Children.IndexOf(notesSection));
    });

    [Fact]
    public void LongManualNotesWrapWithoutTruncatingOrChangingTheirValue()=>WpfTest.Run(async()=>
    {
        var notes=string.Join("\n",Enumerable.Repeat("یادداشت بلند پروژه؛ اطلاعات تحویل و هماهنگی مشتری — DEMO-01",80));
        var model=InvoiceDetailPresentation.FromDocument(new() {Notes=notes});var view=new InvoiceDetailView(model);Layout(view);await Dispatcher.Yield(DispatcherPriority.ContextIdle);view.UpdateLayout();
        var text=(TextBlock)view.FindName("ViewerNotes");Assert.Equal(notes,text.Text);Assert.Equal(TextWrapping.Wrap,text.TextWrapping);Assert.Equal(TextTrimming.None,text.TextTrimming);Assert.True(double.IsPositiveInfinity(text.MaxHeight));Assert.True(text.ActualHeight>400);Assert.True(((ScrollViewer)view.FindName("DetailScroll")).ScrollableHeight>0);
    });

    private static void Layout(FrameworkElement view) {view.Measure(new Size(1050,740));view.Arrange(new Rect(0,0,1050,740));view.UpdateLayout();}
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var item in Descendants(child))yield return item;}
    }
}
