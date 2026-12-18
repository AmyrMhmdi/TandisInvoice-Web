using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Dialogs;
public partial class CustomerSnapshotDialog : DialogWindow
{
    public CustomerSnapshotDialog(CustomerSnapshotEditorViewModel model)
    {
        InitializeComponent(); DataContext = model;
        void CloseRequested(object? sender, EventArgs e) { if (IsVisible) DialogResult = model.Accepted; }
        model.CloseRequested += CloseRequested;
        Closed += (_, _) => model.CloseRequested -= CloseRequested;
    }
}
