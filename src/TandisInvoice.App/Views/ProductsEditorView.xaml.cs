using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Views;
public partial class ProductsEditorView : UserControl
{
    private readonly ProductsViewModel _model;
    private bool _unitDialogOpen;
    public ProductsEditorView(ProductsViewModel model) { InitializeComponent(); DataContext = _model = model; }
    private async void ManageUnits_Click(object sender, RoutedEventArgs e)
    {
        if (_unitDialogOpen) return;
        _unitDialogOpen = true;
        try
        {
            var manager = _model.CreateUnitManager();
            var dialog = new UnitManagementDialog(manager);
            dialog.Loaded += async (_, _) => await manager.InitializeAsync();
            dialog.Open(Window.GetWindow(this));
            await _model.ReloadUnitsAsync();
        }
        finally { _unitDialogOpen = false; }
    }
}
