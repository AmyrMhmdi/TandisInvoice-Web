using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using TandisInvoice.Core;
namespace TandisInvoice.App.Controls;

// Disable WPF's automatic text search selection. Filtering and opening never commit an item.
public sealed class SuggestionComboBox : ComboBox
{
    private TextBox? _input;
    private bool _selecting, _filtering;
    public SuggestionComboBox()
    {
        IsEditable = true; IsTextSearchEnabled = false; StaysOpenOnEdit = true;
        GotKeyboardFocus += (_, _) => OpenSuggestions();
    }
    public override void OnApplyTemplate()
    {
        if (_input is not null) { _input.TextChanged -= InputChanged; _input.PreviewMouseLeftButtonUp -= InputClicked; }
        base.OnApplyTemplate();
        _input = GetTemplateChild("PART_EditableTextBox") as TextBox;
        if (_input is not null) { _input.TextChanged += InputChanged; _input.PreviewMouseLeftButtonUp += InputClicked; }
    }
    private void InputClicked(object sender, MouseButtonEventArgs e) => OpenSuggestions();
    public void OpenSuggestions()
    {
        if (IsEnabled && Items.Count > 0) IsDropDownOpen = true;
    }
    public void FilterSuggestions(string query)
    {
        if (_filtering || ItemsSource is not IEnumerable source) return;
        _filtering = true;
        try
        {
            var key = PersianInput.SearchKey(query);
            var view = CollectionViewSource.GetDefaultView(source);
            view.Filter = value => PersianInput.SearchKey(value switch
            {
                Customer customer => customer.Name + " " + customer.NationalIdentifier + " " + customer.EconomicNumber,
                Product product => product.Name + " " + product.ProductCode,
                _ => value?.ToString() ?? ""
            }).Contains(key, StringComparison.OrdinalIgnoreCase);
            IsDropDownOpen = IsEnabled && !view.IsEmpty;
        }
        finally { _filtering = false; }
    }
    private void InputChanged(object sender, TextChangedEventArgs e)
    {
        if (_selecting || _filtering || _input?.IsKeyboardFocusWithin != true) return;
        var query = _input.Text; var caret = _input.CaretIndex;
        FilterSuggestions(query);
        // Refresh may clear a previous selection. Preserve the user's uncommitted query.
        _filtering = true;
        try { _input.Text = query; _input.CaretIndex = Math.Min(caret, query.Length); }
        finally { _filtering = false; }
    }
    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        _selecting = true;
        try { base.OnSelectionChanged(e); }
        finally { _selecting = false; }
    }
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return) { IsDropDownOpen = false; e.Handled = true; return; }
        base.OnPreviewKeyDown(e);
    }
}
