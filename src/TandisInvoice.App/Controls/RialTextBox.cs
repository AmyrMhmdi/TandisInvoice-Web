using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TandisInvoice.Core;

namespace TandisInvoice.App.Controls;

// One editing implementation for typing, paste, selection, deletion, caret placement and display.
// Financial parsing remains in Core and persistence receives only Int64 rials.
public sealed class RialTextBox : TextBox
{
    private bool _formatting;
    public RialTextBox() => DataObject.AddPastingHandler(this, OnPaste);

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        base.OnPreviewTextInput(e);
        if (!e.Handled && e.Text.Length > 0 && e.Text.All(PersianInput.IsDigit) && TryRaw(out var raw))
        {
            e.Handled = true;
            ReplaceDigits(raw, PersianInput.NormalizeDigits(e.Text));
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Back or Key.Delete && TryRaw(out var raw))
        {
            var start = DigitCount(Text[..SelectionStart]);
            var end = DigitCount(Text[..(SelectionStart + SelectionLength)]);
            if (SelectionLength == 0)
            {
                if (e.Key == Key.Back && start > 0) start--;
                else if (e.Key == Key.Delete && end < raw.Length) end++;
            }
            e.Handled = true;
            Apply(raw.Remove(start, end - start), start);
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (_formatting || Text.Length == 0) return;
        try
        {
            var formatted = PersianInput.FormatRials(PersianInput.ParseRials(Text));
            if (formatted != Text) Apply(Text, DigitCount(Text[..CaretIndex]));
        }
        catch (DataValidationException) { /* Invalid data stays visible; Save reports the error. */ }
    }

    private void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is not string value) return;
        // Valid grouped clipboard data is accepted as a number. Invalid paste is left visible for validation.
        if (!TryRaw(out var raw)) return;
        try
        {
            var digits = value.Length == 0 ? "" : PersianInput.ParseRials(value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            e.CancelCommand();
            ReplaceDigits(raw, digits);
        }
        catch (DataValidationException) { }
    }

    private bool TryRaw(out string raw)
    {
        raw = "";
        if (Text.Length == 0) return true;
        try { PersianInput.ParseRials(Text); raw = PersianInput.NormalizeDigits(Text).Replace(",", "").Replace("٬", ""); return true; }
        catch (DataValidationException) { return false; }
    }

    private void ReplaceDigits(string raw, string inserted)
    {
        var start = DigitCount(Text[..SelectionStart]);
        var end = DigitCount(Text[..(SelectionStart + SelectionLength)]);
        Apply(raw.Remove(start, end - start).Insert(start, inserted), start + inserted.Length);
    }

    private void Apply(string candidate, int digitsBeforeCaret)
    {
        var formatted = candidate;
        try { if (candidate.Length > 0) formatted = PersianInput.FormatRials(PersianInput.ParseRials(candidate)); }
        catch (DataValidationException) { /* Preserve overflows or malformed values without truncation. */ }
        _formatting = true;
        try
        {
            SetCurrentValue(TextProperty, formatted);
            GetBindingExpression(TextProperty)?.UpdateSource();
            var caret = 0;
            while (caret < Text.Length && digitsBeforeCaret > 0)
            {
                if (PersianInput.IsDigit(Text[caret])) digitsBeforeCaret--;
                caret++;
            }
            CaretIndex = caret;
        }
        finally { _formatting = false; }
    }

    private static int DigitCount(string value) => value.Count(PersianInput.IsDigit);
}
