using System.Windows.Controls;
using System.Windows;
using TandisInvoice.App.Dialogs;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Views;
public partial class InvoiceEditorView : UserControl
{
    private void DraftPrint_Click(object sender,RoutedEventArgs e)
    {
        try {if(DataContext is InvoiceEditorViewModel model)Printing.InvoicePrintPreview.Open(model.DraftPrintPresentation(),Window.GetWindow(this));}
        catch(TandisInvoice.Core.DataValidationException error) {NotificationCenter.Publish(error.Message,NotificationSeverity.Error);}
    }
    private void TaxStatus_Click(object sender,RoutedEventArgs e)
    {
        if(sender is Button {ContextMenu: { } menu} button) {menu.PlacementTarget=button;menu.IsOpen=true;}
    }
    private bool _dialogOpen;
    public InvoiceEditorView(InvoiceEditorViewModel viewModel)
    {
        InitializeComponent(); DataContext = viewModel;
        viewModel.ItemEditRequested += model =>
        {
            if (!IsLoaded || _dialogOpen) return;
            _dialogOpen = true;
            try
            {
                var dialog = new InvoiceItemDialog(model);
                dialog.Loaded += async (_, _) => await model.InitializeAsync();
                dialog.Open(Window.GetWindow(this));
            }
            finally { _dialogOpen = false; }
        };
        viewModel.SnapshotEditRequested += model =>
        {
            if (!IsLoaded || _dialogOpen) return;
            _dialogOpen = true;
            try { new CustomerSnapshotDialog(model).Open(Window.GetWindow(this)); }
            finally { _dialogOpen = false; }
        };
    }
}
