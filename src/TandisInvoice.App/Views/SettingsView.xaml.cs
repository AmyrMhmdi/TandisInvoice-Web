using System.Windows.Controls;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Views;

public partial class SettingsView : UserControl
{
    private async void ExcelFile_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel model || model.IsBusy) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "انتخاب فایل Excel آزمایشی از TestOutput", Filter = "Excel (*.xlsx)|*.xlsx", InitialDirectory = model.TestOutputDirectory, CheckFileExists = true, Multiselect = false };
        if (dialog.ShowDialog(System.Windows.Window.GetWindow(this)) == true) await model.ConnectExcelAsync(dialog.FileName);
    }
    public SettingsView(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.BankEditRequested+=(_,_)=> {if(IsLoaded)new TandisInvoice.App.Dialogs.BankAccountDialog(viewModel).Open(System.Windows.Window.GetWindow(this));};
    }
}
