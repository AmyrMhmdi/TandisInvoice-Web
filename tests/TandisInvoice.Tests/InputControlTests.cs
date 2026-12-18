using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TandisInvoice.App.Controls;
using TandisInvoice.App.ViewModels;
using TandisInvoice.App.Views;
using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class InputControlTests
{
    internal static void Type(TextBox box, string text) => box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice,
        new TextComposition(InputManager.Current, box, text)) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });

    internal static void Paste(TextBox box, string text)
    {
        var data = new DataObject(DataFormats.UnicodeText, text);
        box.RaiseEvent(new DataObjectPastingEventArgs(data, false, DataFormats.UnicodeText));
    }

    [Theory]
    [InlineData(24)]
    [InlineData(16)]
    [InlineData(10)]
    [InlineData(11)]
    public void DigitControl_RejectsWholeOverLimitPasteAndTypingWithoutTruncation(int limit) => WpfTest.Run(() =>
    {
        var box = new DigitTextBox { DigitLimit = limit };
        Type(box, new string('۱', limit));
        Assert.Equal(new string('1', limit), box.Text);
        Type(box, "2");
        Assert.Equal(new string('1', limit), box.Text);
        box.SelectAll();
        Paste(box, new string('3', limit + 1));
        Assert.Equal(new string('1', limit), box.Text);
        box.SelectAll();
        Paste(box, new string('٠', limit));
        Assert.Equal(new string('0', limit), box.Text);
        box.SelectAll();
        Paste(box, "IR123");
        Assert.Equal(new string('0', limit), box.Text);
        box.Text = new string('9', limit + 2); // A legacy or externally bound value must remain intact.
        Assert.Equal(limit + 2, box.Text.Length);
        return Task.CompletedTask;
    });

    [Fact]
    public void PriceControl_TypesGroupsPastesAndKeepsCaretWhileEditing() => WpfTest.Run(() =>
    {
        var box = new RialTextBox();
        foreach (var digit in "1045000") Type(box, digit.ToString());
        Assert.Equal("1,045,000", box.Text);
        Assert.Equal(box.Text.Length, box.CaretIndex);
        box.SelectAll();
        Paste(box, "6,400,000");
        Assert.Equal("6,400,000", box.Text);
        box.SelectAll();
        Paste(box, "٤٬٠٠٠٬٠٠٠٬٠٠٠");
        Assert.Equal("4,000,000,000", box.Text);
        box.Select(2, 1); // Replace a middle digit without jumping to the end.
        Type(box, "5");
        Assert.Equal("4,500,000,000", box.Text);
        Assert.Equal(3, box.CaretIndex);
        box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new FakePresentationSource(), 0, Key.Back) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Assert.Equal("400,000,000", box.Text);
        return Task.CompletedTask;
    });

    // KeyEventArgs needs a presentation source, but these offscreen tests must not open a desktop window.
    private sealed class FakePresentationSource : PresentationSource
    {
        public override System.Windows.Media.Visual RootVisual { get; set; } = new Grid();
        public override bool IsDisposed => false;
        protected override System.Windows.Media.CompositionTarget? GetCompositionTargetCore() => null;
    }

    [Fact]
    public void Settings_LoadsExistingIbanAndSavesOnePrefixWithBottomFeedback() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveCompanySettings(new CompanySettings { CompanyName = "نام", IBAN = "IR" + new string('1', 24) });
        var model = new SettingsViewModel(database.Store);
        var view = new SettingsView(model);
        await model.InitializeAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(new string('1', 24), model.IbanDigits);
        Assert.Equal("IR", Assert.IsType<TextBlock>(view.FindName("IBANPrefix")).Text);
        var iban = Assert.IsType<DigitTextBox>(view.FindName("IBANInput"));
        Assert.Equal(24, iban.DigitLimit);
        iban.SelectAll();
        Paste(iban, new string('۲', 24));
        await model.SaveAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.False(model.IsError, model.Message);
        Assert.Equal("IR" + new string('2', 24), database.Store.GetCompanySettings().IBAN);
        var feedback = Assert.IsType<TextBlock>(view.FindName("FormFeedback"));
        Assert.Equal(model.Message, feedback.Text);
        Assert.Same(view.FindName("FormFeedbackPanel"), feedback.Parent);
        var card = Assert.IsType<DigitTextBox>(view.FindName("CardNumberInput"));
        card.Text = new string('3', 17); // Simulate pre-existing invalid data, bypassing interactive limits.
        await model.SaveAsync();
        Assert.True(model.IsError);
        Assert.Contains("۱۶", model.Message);
        Assert.Equal(17, card.Text.Length);
    });

    [Fact]
    public void FormattedExistingPrice_CanBeSavedWithoutEditingAndCustomUnitIsSelectable() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        database.Store.SaveProduct(new Product { Name = "کالا", Unit = "عدد", DefaultUnitPriceMinor = 6400000 });
        var model = new ProductsViewModel(database.Store);
        var view = new ProductsEditorView(model);
        await model.InitializeAsync();
        model.EditCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var price = Assert.IsType<RialTextBox>(view.FindName("PriceInput"));
        Assert.Equal("6,400,000", price.Text);
        await model.SaveAsync();
        Assert.False(model.IsError, model.Message);
        Assert.Equal(6400000L, Assert.Single(database.Store.SearchProducts()).DefaultUnitPriceMinor);
        model.EditCommand.Execute(null);
        model.AddUnitCommand.Execute(null);
        model.NewUnitName = "  متر   طول ";
        await model.SaveUnitAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.False(model.IsError, model.Message);
        Assert.Equal("متر طول", Assert.IsType<ComboBox>(view.FindName("UnitInput")).SelectedItem);
        await model.SaveAsync();
        Assert.False(model.IsError, model.Message);
        Assert.Equal("متر طول", Assert.Single(database.Store.SearchProducts()).Unit);
        Assert.Contains("متر طول", database.Store.GetUnits());
    });

    [Fact]
    public void Customers_UseDigitLimitsAndShowValidationAtTheFormBottom() => WpfTest.Run(async () =>
    {
        using var database = new TestDatabase();
        var model = new CustomersViewModel(database.Store);
        var view = new CustomersEditorView(model);
        await model.InitializeAsync();
        model.AddCommand.Execute(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        model.Editor.Name = "نام";
        Assert.Equal(10, Assert.IsType<DigitTextBox>(view.FindName("PostalCodeInput")).DigitLimit);
        var phone = Assert.IsType<DigitTextBox>(view.FindName("PhoneInput"));
        Assert.Equal(11, phone.DigitLimit);
        phone.Text = "091234567890";
        await model.SaveAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(model.IsError);
        var feedback = Assert.IsType<TextBlock>(view.FindName("FormFeedback"));
        Assert.Equal(model.Message, feedback.Text);
        Assert.Same(view.FindName("FormFeedbackPanel"), feedback.Parent);
        Assert.Empty(database.Store.SearchCustomers());
    });
}
