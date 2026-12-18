using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;

namespace TandisInvoice.App.Controls;

// No MaxLength: WPF would silently truncate pasted or already-invalid values.
public sealed class DigitTextBox : TextBox
{
    public static readonly DependencyProperty DigitLimitProperty = DependencyProperty.Register(
        nameof(DigitLimit), typeof(int), typeof(DigitTextBox), new PropertyMetadata(11));
    public static readonly DependencyProperty FieldLabelProperty = DependencyProperty.Register(
        nameof(FieldLabel), typeof(string), typeof(DigitTextBox), new PropertyMetadata("این فیلد"));
    public int DigitLimit { get => (int)GetValue(DigitLimitProperty); set => SetValue(DigitLimitProperty, value); }
    public string FieldLabel { get => (string)GetValue(FieldLabelProperty); set => SetValue(FieldLabelProperty, value); }

    public DigitTextBox() => DataObject.AddPastingHandler(this, OnPaste);

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (e.Handled) return;
        e.Handled = true;
        InsertDigits(e.Text);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Space) { e.Handled = true; Reject(false); }
        base.OnPreviewKeyDown(e);
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        e.CancelCommand();
        if (e.DataObject.GetData(DataFormats.UnicodeText) is string value) InsertDigits(value);
        else Reject(false);
    }

    private void InsertDigits(string input)
    {
        var candidate = Text.Remove(SelectionStart, SelectionLength).Insert(SelectionStart, input);
        if (!candidate.All(PersianInput.IsDigit)) { Reject(false); return; }
        if (candidate.Length > DigitLimit) { Reject(true); return; }
        var caret = SelectionStart + input.Length;
        SetCurrentValue(TextProperty, PersianInput.NormalizeDigits(candidate));
        GetBindingExpression(TextProperty)?.UpdateSource();
        CaretIndex = caret;
    }

    private void Reject(bool tooLong)
    {
        var limit = string.Concat(DigitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture).Select(c => (char)('۰' + c - '0')));
        var message = tooLong ? $"{FieldLabel} باید حداکثر {limit} رقم باشد." : $"{FieldLabel} باید فقط شامل رقم باشد.";
        if (DataContext is EditorViewModel model) model.ShowInputError(message);
    }
}
