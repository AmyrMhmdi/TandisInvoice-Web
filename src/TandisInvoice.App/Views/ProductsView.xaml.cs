using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.Dialogs;
using TandisInvoice.Core;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Views;

public partial class ProductsView : UserControl
{
    public ProductsView(ProductsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.EditRequested += (_, _) =>
        {
            if (IsLoaded) new MasterEditorDialog<Product>(viewModel.Editor.Id == 0 ? "افزودن کالا" : "ویرایش کالا",
                new ProductsEditorView(viewModel), viewModel).Open(Window.GetWindow(this));
        };
    }
}
