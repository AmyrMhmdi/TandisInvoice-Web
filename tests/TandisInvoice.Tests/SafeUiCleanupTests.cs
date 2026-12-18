using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TandisInvoice.App.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Tests;

public sealed class SafeUiCleanupTests
{
    private const string Missing = "در سابقهٔ موجود ثبت نشده است.";
    private static object Screen(object value, string mode) => new InvoiceScreenTextConverter().Convert(value, typeof(string), mode, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("نشانی", "")]
    [InlineData("تلفن", "")]
    [InlineData("قرارداد", "")]
    [InlineData("نرخ مالیات داخل برگه", Missing)]
    [InlineData("نام فروشنده", Missing)]
    [InlineData("اطلاعات فروشنده", Missing)]
    [InlineData("مبلغ نهایی", Missing)]
    public void OnlyMissingOptionalScreenFieldsAreBlank(string label, string expected)
    {
        var field = new DetailField(label, Missing);
        Assert.Equal(expected, Screen(field, "Field"));
        Assert.Equal(Missing, field.Value);
        Assert.Equal("021-123", Screen(new DetailField(label, "021-123"), "Field"));
        Assert.Equal("خطای اعتبارسنجی", Screen(new DetailField(label, "خطای اعتبارسنجی"), "Field"));
    }

    [Fact]
    public void ScreenStatusDoesNotChangePrintOrSnapshotValues()
    {
        var invoice = new InvoiceDocument {Status=InvoiceStatus.Issued, InvoiceNumber="100", Notes="یادداشت اصلی", Totals=new(100,0,100,10,110)};
        var snapshot = JsonSerializer.Serialize(invoice);
        var detail = InvoiceDetailPresentation.FromDocument(invoice);
        var status = detail.StatusLabel;
        var warning = detail.PrintWarning;
        Assert.Equal("صادرشده", Screen(detail, "Status"));
        Assert.Equal("", Screen(detail.Availability, "Availability"));
        Assert.Equal("مقادیر مالی ناقص است", Screen("مقادیر مالی ناقص است", "Availability"));
        Assert.Equal(status, detail.StatusLabel);
        Assert.Equal(warning, detail.PrintWarning);
        Assert.Equal(snapshot, JsonSerializer.Serialize(invoice));
        var cancelled = InvoiceDetailPresentation.FromDocument(invoice with {Status=InvoiceStatus.Cancelled});
        Assert.Equal("باطل‌شده", Screen(cancelled,"Status"));
        var revised = InvoiceDetailPresentation.FromDocument(invoice with {RequiresRevisedOutput=true});
        Assert.Equal(revised.PrintWarning, Screen(revised,"Status"));
        var archived = InvoiceDetailPresentation.FromDocument(invoice,"نسخهٔ تاریخی اصلاح");
        Assert.Equal(archived.PrintWarning, Screen(archived,"Status"));
    }

    [Theory]
    [InlineData(null, false, false, "")]
    [InlineData(ExcelSyncState.Completed, false, false, "")]
    [InlineData(ExcelSyncState.Pending, false, true, "")]
    [InlineData(ExcelSyncState.Failed, false, true, "خطای واقعی Excel")]
    [InlineData(ExcelSyncState.Completed, true, true, "")]
    public void LegacyWarningsRemainVisibleWithoutChangingCommands(ExcelSyncState? state, bool recovery, bool attention, string error) => WpfTest.Run(async () =>
    {
        using var db = new TestDatabase();
        var store = new ReadOnlyStore(new InvoiceDocument {Id=1,InvoiceNumber="100",Status=InvoiceStatus.Issued,
            ExcelSync=state is null ? null : new(state.Value,error,"C:\\legacy.xlsx", "2026-01-01") {NeedsRecovery=recovery}});
        var editor = new InvoiceEditorViewModel(db.Store,store,1);
        var editorView = new InvoiceEditorView(editor);
        await editor.InitializeAsync();
        Assert.False(editor.IsError,editor.Message);
        Assert.Equal(attention,editor.HasExcelAttention);
        Assert.False(editor.CanSyncExcel); // No connected exporter: diagnostics must never grant permission.
        Assert.False(((Expander)editorView.FindName("LegacyExcelDetails")).IsExpanded);
        var opened = 0L;
        var list = new InvoiceListViewModel(store,id=>opened=id);
        var listView = new InvoiceListView(list);
        await list.InitializeAsync();
        Assert.Equal(attention,list.HasSelectedExcelAttention);
        if(error.Length>0) {Assert.Equal(error,editor.ExcelAttention);Assert.Equal(error,list.SelectedExcelAttention);}
        list.OpenCommand.Execute(null);
        Assert.Equal(1,opened);
        var selected = list.Selected!.Id;
        await list.InitializeAsync();
        Assert.Equal(selected,list.Selected!.Id);
        Assert.False(list.CanSyncExcel);
        Assert.False(((Expander)listView.FindName("LegacyExcelDetails")).IsExpanded);
        Assert.Equal(Visibility.Collapsed,((DataGridColumn)listView.FindName("LegacyExcelColumn")).Visibility);
        list.Selected=null;
        Assert.False(list.HasSelectedExcelAttention);
        Assert.Equal(attention,list.HasExcelAttention);
        if(attention) Assert.Contains("فاکتور",list.ExcelAttention);
        Assert.False(list.OpenCommand.CanExecute(null));
        Assert.Equal(0,store.Writes);
    });

    [Fact]
    public void DraftTotalsAndCompactNumberKeepTheirBindingsAndReadableAmounts() => WpfTest.Run(async () =>
    {
        using var db = new TestDatabase();
        var model = new InvoiceEditorViewModel(db.Store,new ReadOnlyStore(new()));
        var view = new InvoiceEditorView(model);
        await model.InitializeAsync();
        Assert.False(model.IsError,model.Message);
        var amount = (TextBlock)view.FindName("FinalAmountLabel");
        Assert.Equal("FinalLabel",BindingOperations.GetBinding(amount,TextBlock.TextProperty)!.Path.Path);
        Assert.Equal(TextWrapping.NoWrap,amount.TextWrapping);
        Assert.Equal(FlowDirection.LeftToRight,amount.FlowDirection);
        // Exercise the largest supported integer display without changing an invoice or its calculation.
        amount.SetCurrentValue(TextBlock.TextProperty,"9,223,372,036,854,775,807");
        amount.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        Assert.True(amount.DesiredSize.Width < 370);
        var totals = (Border)view.FindName("EditorTotalsSection");
        var panel = (WrapPanel)((StackPanel)totals.Child).Children[1];
        var fields = panel.Children.OfType<StackPanel>().ToArray();
        foreach(var field in fields)
            ((TextBlock)field.Children[1]).SetCurrentValue(TextBlock.TextProperty,"9,223,372,036,854,775,807");
        totals.Measure(new Size(470,double.PositiveInfinity));
        totals.Arrange(new Rect(0,0,470,totals.DesiredSize.Height));
        totals.UpdateLayout();
        Assert.True(amount.ActualWidth >= amount.DesiredSize.Width-1);
        foreach(var field in fields)
        {
            var text = (TextBlock)field.Children[1];
            Assert.True(text.ActualWidth >= text.DesiredSize.Width-1);
            Assert.True(field.TransformToAncestor(panel).TransformBounds(new Rect(field.RenderSize)).Right <= panel.ActualWidth+1);
        }
        var number = (DigitTextBox)view.FindName("ProposedNumberInput");
        Assert.Equal(19,number.DigitLimit);
        Assert.Equal("ProposedNumberText",BindingOperations.GetBinding(number,TextBox.TextProperty)!.Path.Path);
        Assert.Equal("NumberHelp",BindingOperations.GetBinding(number,FrameworkElement.ToolTipProperty)!.Path.Path);
        Assert.True(((StackPanel)view.FindName("InvoiceBankSelection")).Margin.Bottom>=12);
        Assert.NotNull(view.FindName("SaveDraftButton"));
        Assert.NotNull(view.FindName("IssueButton"));
        Assert.Same(model.CancelInvoiceCommand,((Button)view.FindName("CancelInvoiceButton")).Command);
        Assert.Equal("CanChangeTaxStatus",BindingOperations.GetBinding((Button)view.FindName("ChangeTaxStatusButton"),UIElement.IsEnabledProperty)!.Path.Path);
    });

    private sealed class ReadOnlyStore(InvoiceDocument document) : IInvoiceStore
    {
        public int Writes {get;private set;}
        public IReadOnlyList<InvoiceListEntry> List() => [new(document.Id,document.Status,document.InvoiceNumber,document.Date,document.Customer.Name,document.Totals.Final) {ExcelSync=document.ExcelSync,RequiresRevisedOutput=document.RequiresRevisedOutput}];
        public InvoiceDocument Get(long id)=>document;
        public string CheckNumber(InvoiceDocument value)=>"100";
        public IssuePreview PreviewIssue(InvoiceDocument value)=>throw new NotSupportedException();
        private InvoiceDocument Write() {Writes++;throw new InvalidOperationException("Presentation must not write.");}
        public InvoiceDocument SaveDraft(InvoiceDocument value)=>Write();
        public InvoiceDocument Issue(InvoiceDocument value,string number)=>Write();
        public InvoiceDocument Cancel(long id,long revision,string reason)=>Write();
        public InvoiceDocument CreateReplacement(long id)=>Write();
    }
}
