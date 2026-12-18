using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Views;

public partial class TaxSystemView : UserControl
{
    private readonly TaxSystemViewModel _model;
    public TaxSystemView(TaxSystemViewModel model) {InitializeComponent();DataContext=_model=model;}
    private async void ExportDetails_Click(object sender,RoutedEventArgs e)
    {
        if(!_model.CanExport)return;
        var save=new Microsoft.Win32.SaveFileDialog {Title="ذخیره جزئیات مودیان با نام تازه",Filter="Excel (*.xlsx)|*.xlsx",DefaultExt=".xlsx",AddExtension=true,OverwritePrompt=false,FileName=$"اطلاعات کل مودیان-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx"};
        if(save.ShowDialog(Window.GetWindow(this))==true)await _model.ExportDetailsAsync(save.FileName);
    }
    private async void Export_Click(object sender,RoutedEventArgs e)
    {
        if(!_model.CanExport)return;
        var save=new Microsoft.Win32.SaveFileDialog {Title="ذخیره خروجی سامانه با نام تازه",Filter="Excel (*.xlsx)|*.xlsx",DefaultExt=".xlsx",AddExtension=true,OverwritePrompt=false,FileName=$"جزئیات مودیان-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx"};
        if(save.ShowDialog(Window.GetWindow(this))==true)await _model.ExportAsync(save.FileName);
    }
}
