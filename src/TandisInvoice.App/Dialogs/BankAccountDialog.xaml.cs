using System.ComponentModel;
using System.Windows;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Dialogs;

public partial class BankAccountDialog : DialogWindow
{
    private readonly SettingsViewModel _model;
    private bool _saved;
    public BankAccountDialog(SettingsViewModel model) {InitializeComponent();DataContext=_model=model;}
    private async void Save_Click(object sender,RoutedEventArgs e)
    {
        await _model.SaveBankAsync();
        if(!_model.IsError) {_saved=true;DialogResult=true;}
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if(_model.IsBusy)e.Cancel=true;
        else if(!_saved)_model.CancelBankEdit();
        base.OnClosing(e);
    }
}
