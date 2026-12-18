using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TandisInvoice.App;
using TandisInvoice.App.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
namespace TandisInvoice.Tests;

public sealed class Stage32UxTests
{
    [Theory]
    [InlineData(0L,"0","صفر تومان")]
    [InlineData(1L,"0.1","صفر و یک دهم تومان")]
    [InlineData(10L,"1","یک تومان")]
    [InlineData(101L,"10.1","ده و یک دهم تومان")]
    [InlineData(4400731500L,"440,073,150","چهارصد و چهل میلیون و هفتاد و سه هزار و صد و پنجاه تومان")]
    [InlineData(long.MaxValue,"922,337,203,685,477,580.7",null)]
    public void RialToTomanPresentationIsExact(long rials, string number, string? words)
    {
        Assert.Equal((decimal)rials, FinalAmountDisplay.Tomans(rials) * 10m);
        Assert.Equal(number, FinalAmountDisplay.TomanNumber(rials));
        if (words is not null) Assert.Equal(words, FinalAmountDisplay.TomanWords(rials));
        else Assert.EndsWith(" و هفت دهم تومان", FinalAmountDisplay.TomanWords(rials));
    }
    [Theory]
    [InlineData(NotificationSeverity.Success,"#14603A",3)]
    [InlineData(NotificationSeverity.Warning,"#925F00",7)]
    [InlineData(NotificationSeverity.Error,"#AC2424",10)]
    public void NotificationsMapSeverityToColorAndAutoDismissDuration(NotificationSeverity severity, string color, int seconds)
    {
        var message = new Notification("پیام", severity);
        Assert.Equal(color, message.Color); Assert.Equal(TimeSpan.FromSeconds(seconds), message.Duration);
    }
    [Fact]
    public void OperationFeedbackMapsSuccessValidationAndCancellation() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var manager = new UnitManagementViewModel(database.Store, _ => false);
        await manager.InitializeAsync(); manager.NewUnitName = ""; await manager.AddAsync();
        Assert.Equal(NotificationSeverity.Error, manager.FeedbackSeverity);
        manager.NewUnitName = "تست"; await manager.AddAsync();
        Assert.Equal(NotificationSeverity.Success, manager.FeedbackSeverity);
        await manager.DeleteAsync(); Assert.Equal(NotificationSeverity.Warning, manager.FeedbackSeverity);
        Assert.Contains("تست", database.Store.GetUnits());
    });
    [Fact]
    public void DraftEditorDefaultsNumberAndRestoresManualProposalAndExactFinalDisplay() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveCompanySettings(new CompanySettings { CompanyName = "Company", NextInvoiceNumber = 2129 });
        database.Store.SaveProduct(new Product { Name = "Product", Unit = "عدد", DefaultUnitPriceMinor = 101 });
        var store = new SqliteInvoiceStore(new SqliteConnectionFactory(database.Paths));
        var model = new InvoiceEditorViewModel(database.Store, store);
        await model.InitializeAsync(); Assert.Equal("2129", model.ProposedNumberText); Assert.False(model.HasUnsavedChanges);
        model.ProposedNumberText = "۲۰۰۰";
        var item = model.CreateItemEditor(); item.SelectedCategory = ProductCategories.Concrete; item.Row.SelectedProduct = model.Products[0]; await item.SubmitAsync();
        Assert.Equal("101", model.FinalLabel); Assert.Equal("صد و یک ریال", model.AmountInWords);
        await model.SaveDraftAsync(); Assert.False(model.IsError, model.Message);
        var reopened = new InvoiceEditorViewModel(database.Store, store, model.InvoiceId); await reopened.InitializeAsync();
        Assert.Equal("2000", reopened.ProposedNumberText); Assert.False(reopened.HasUnsavedChanges);
        Assert.Equal(2129L, database.Store.GetCompanySettings().NextInvoiceNumber);
        reopened.ProposedNumberText = "0"; await reopened.SaveDraftAsync(); Assert.True(reopened.IsError);
        Assert.Equal(2000L, store.Get(model.InvoiceId).ProposedInvoiceNumber);
    });
    [Fact]
    public void SelectorFocusAndFilteringOpenSuggestionsWithoutChoosing() => WpfTest.Run(async () =>
    {
        var buyer = new Customer { Id = 1, Name = "Alpha" };
        var selector = new SuggestionComboBox { ItemsSource = new ObservableCollection<Customer> { buyer, new() { Id = 2, Name = "Beta" } }, DisplayMemberPath = "Name" };
        var window = new Window { Content = selector, Width = 400, Height = 200, Opacity = 0, ShowInTaskbar = false };
        try
        {
            window.Show(); selector.Focus(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            selector.OpenSuggestions(); Assert.True(selector.IsDropDownOpen); Assert.Null(selector.SelectedItem);
            selector.FilterSuggestions("Al"); Assert.Single(selector.Items); Assert.Null(selector.SelectedItem);
            selector.SelectedItem = buyer; Assert.Same(buyer, selector.SelectedItem);
            selector.SelectedItem = null; selector.FilterSuggestions("Missing"); Assert.False(selector.IsDropDownOpen); Assert.Null(selector.SelectedItem);
            selector.FilterSuggestions(""); Assert.Equal(2, selector.Items.Count); Assert.Null(selector.SelectedItem);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void ProductSuggestionsMatchCodeWithoutSelecting() => WpfTest.Run(() =>
    {
        var selector = new SuggestionComboBox { ItemsSource = new ObservableCollection<Product>
            { new() { Name = "Table", ProductCode = "۱۲۳" }, new() { Name = "Other", ProductCode = "456" } } };
        selector.FilterSuggestions("123"); Assert.Single(selector.Items); Assert.Null(selector.SelectedItem);
        return Task.CompletedTask;
    });
    [Fact]
    public void EnterInNormalTextIsHandledBeforeDefaultButtonButMultilineAndTabArePreserved() => WpfTest.Run(() =>
    {
        var input = new TextBox(); var panel = new StackPanel(); panel.Children.Add(input);
        var window = new Window { Content = panel };
        FormKeyboard.Install(window);
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestPresentationSource(), 0, Key.Return) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(key); Assert.True(key.Handled);
        input.AcceptsReturn = true;
        key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestPresentationSource(), 0, Key.Return) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(key); Assert.False(key.Handled);
        key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestPresentationSource(), 0, Key.Tab) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(key); Assert.False(key.Handled);
        window.Close(); return Task.CompletedTask;
    });
    [Fact]
    public void EscapeCancelsMasterDialogWithoutSaving() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase(); var model = new CustomersViewModel(database.Store);
        await model.InitializeAsync(); model.AddCommand.Execute(null); model.Editor.Name = "Unsaved";
        var dialog = new MasterEditorDialog<Customer>("خریدار", new TandisInvoice.App.Views.CustomersEditorView(model), model) { Opacity = 0 };
        dialog.Loaded += (_, _) => dialog.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new TestPresentationSource(), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Assert.False(dialog.Open(null)); Assert.Empty(database.Store.SearchCustomers()); Assert.False(model.IsEditing);
    });
    private sealed class TestPresentationSource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new Grid();
        public override bool IsDisposed => false;
        protected override System.Windows.Media.CompositionTarget? GetCompositionTargetCore() => null;
    }
}
