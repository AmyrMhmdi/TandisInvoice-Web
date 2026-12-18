using System.Windows.Controls;
using System.Windows;
using TandisInvoice.App.Dialogs;
using TandisInvoice.Core;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Views;

public partial class CustomersView : UserControl
{
    private void Buyer_DoubleClick(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        if(DataContext is not CustomersViewModel {CanBrowse:true,Selected:{ } buyer})return;
        if(e.OriginalSource is not DependencyObject source || ItemsControl.ContainerFromElement(RecordsGrid,source) is not DataGridRow)return;
        e.Handled=true;new CustomerDetailsDialog(buyer with {}).Open(Window.GetWindow(this));
    }
    public CustomersView(CustomersViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.EditRequested += (_, _) =>
        {
            if (IsLoaded) new MasterEditorDialog<Customer>(viewModel.Editor.Id == 0 ? "افزودن خریدار" : "ویرایش خریدار",
                new CustomersEditorView(viewModel), viewModel).Open(Window.GetWindow(this));
        };
    }
}
