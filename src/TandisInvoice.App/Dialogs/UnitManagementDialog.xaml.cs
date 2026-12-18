using System.ComponentModel;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Dialogs;
public partial class UnitManagementDialog : DialogWindow
{
    private readonly UnitManagementViewModel _model;
    public UnitManagementDialog(UnitManagementViewModel model) { InitializeComponent(); DataContext = _model = model; }
    protected override void OnClosing(CancelEventArgs e) { if (_model.IsBusy) e.Cancel = true; base.OnClosing(e); }
}
