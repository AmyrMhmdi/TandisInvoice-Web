using System.Windows;
namespace TandisInvoice.App.Dialogs;

public partial class ConfirmationDialog : DialogWindow
{
    public bool Confirmed { get; private set; }
    private readonly bool _requireReason;
    public string Reason => ReasonInput.Text.Trim();
    public ConfirmationDialog(string message, string affirmative, string cancel = "انصراف", bool requireReason = false)
    {
        InitializeComponent(); Prompt.Text = message; ConfirmButton.Content = affirmative; CancelButton.Content = cancel;
        _requireReason = requireReason;
        if (requireReason) { Title = "ابطال فاکتور"; Height = 440; ReasonPanel.Visibility = Visibility.Visible; }
    }
    private void Confirm_Click(object sender, RoutedEventArgs e) => Choose(true);
    private void Cancel_Click(object sender, RoutedEventArgs e) => Choose(false);
    private void Choose(bool confirmed)
    {
        if (confirmed && _requireReason && Reason.Length == 0)
        {
            NotificationCenter.Publish("علت ابطال فاکتور را وارد کنید.", NotificationSeverity.Error);
            ReasonInput.Focus(); return;
        }
        Confirmed = confirmed; if (IsVisible) DialogResult = confirmed;
    }
}
