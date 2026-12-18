using System.ComponentModel;
using System.Windows.Controls;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Dialogs;
public partial class InvoiceItemDialog : DialogWindow
{
    private readonly InvoiceItemEditorViewModel _model;
    public InvoiceItemDialog(InvoiceItemEditorViewModel model)
    {
        InitializeComponent(); DataContext = _model = model;
        model.CloseRequested += CloseRequested;
        model.PropertyChanged += CategoryChanged;
        Closed += (_, _) => { model.CloseRequested -= CloseRequested; model.PropertyChanged -= CategoryChanged; };
    }
    private void CategoryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InvoiceItemEditorViewModel.SelectedCategory))
            ProductSelector.SetCurrentValue(ComboBox.TextProperty, "");
    }
    private void CloseRequested(object? sender, EventArgs e) { if (IsVisible) DialogResult = _model.Accepted; }
    protected override void OnClosing(CancelEventArgs e) { if (_model.IsBusy) e.Cancel = true; base.OnClosing(e); }
}
