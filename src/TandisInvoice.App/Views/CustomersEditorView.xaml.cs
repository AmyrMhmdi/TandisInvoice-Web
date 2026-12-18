using System.Windows.Controls;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Views;
public partial class CustomersEditorView : UserControl
{
    public CustomersEditorView(CustomersViewModel model) { InitializeComponent(); DataContext = model; }
}
