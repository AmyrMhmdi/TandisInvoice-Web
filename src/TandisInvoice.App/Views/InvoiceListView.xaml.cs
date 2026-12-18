using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Views;
public partial class InvoiceListView : UserControl
{
    public InvoiceListView(InvoiceListViewModel viewModel) { InitializeComponent(); DataContext = viewModel; }
    private void Invoice_DoubleClick(object sender,MouseButtonEventArgs e)
    {
        if(e.ChangedButton!=MouseButton.Left || e.OriginalSource is not DependencyObject source || DataContext is not InvoiceListViewModel model) return;
        if(ItemsControl.ContainerFromElement(InvoiceGrid,source) is not DataGridRow {Item:InvoiceListEntry invoice}) return;
        model.Selected=invoice;
        if(model.OpenCommand.CanExecute(null)) {model.OpenCommand.Execute(null); e.Handled=true;}
    }
}
