using System.Windows;
namespace TandisInvoice.App.Controls;

// Retained for existing view markup; feedback is now shown by the shared toast presenter.
public static class FormFeedback
{
    public static readonly DependencyProperty RevealOnResultProperty = DependencyProperty.RegisterAttached(
        "RevealOnResult", typeof(bool), typeof(FormFeedback), new PropertyMetadata(false));
    public static void SetRevealOnResult(DependencyObject value, bool enabled) => value.SetValue(RevealOnResultProperty, enabled);
    public static bool GetRevealOnResult(DependencyObject value) => (bool)value.GetValue(RevealOnResultProperty);
}
