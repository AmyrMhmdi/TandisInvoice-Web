using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
namespace TandisInvoice.App.Controls;

public static class FormKeyboard
{
    public static void Install(Window window, bool escapeCloses = false) => window.PreviewKeyDown += (_, e) =>
    {
        if (escapeCloses && e.Key == Key.Escape) { e.Handled = true; window.Close(); return; }
        if (e.Key is not (Key.Enter or Key.Return)) return;
        for (var current = e.OriginalSource as DependencyObject; current is not null; current = Parent(current))
        {
            if (current is SuggestionComboBox) return; // Enter explicitly accepts/closes this suggestion list.
        }
        if (e.OriginalSource is DependencyObject source && FindTextBox(source) is { AcceptsReturn: false }) e.Handled = true;
    };
    private static TextBox? FindTextBox(DependencyObject source)
    {
        for (DependencyObject? current = source; current is not null; current = Parent(current)) if (current is TextBox text) return text;
        return null;
    }
    private static DependencyObject? Parent(DependencyObject value) => value is Visual ? VisualTreeHelper.GetParent(value) : LogicalTreeHelper.GetParent(value);
}
