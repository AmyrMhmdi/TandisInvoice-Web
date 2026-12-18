using System.ComponentModel;
using System.Windows;
using TandisInvoice.App.ViewModels;

namespace TandisInvoice.App.Dialogs;

public partial class SummaryExcelExportDialog : DialogWindow
{
    private readonly SummaryExcelExportViewModel _model;
    public SummaryExcelExportDialog(SummaryExcelExportViewModel model)
    {InitializeComponent();DataContext=_model=model;}
    protected override void OnClosing(CancelEventArgs e)
    {if(_model.IsBusy)e.Cancel=true;base.OnClosing(e);}
    private async void Export_Click(object sender,RoutedEventArgs e)
    {
        if(!_model.CanExport)return;
        var save=new Microsoft.Win32.SaveFileDialog {Title="ذخیره گزارش با نام تازه",Filter="Excel (*.xlsx)|*.xlsx",DefaultExt=".xlsx",AddExtension=true,FileName=$"گزارش فاکتور کل-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx",OverwritePrompt=false};
        if(save.ShowDialog(this)!=true)return;
        await _model.ExportAsync(save.FileName);
        if(!_model.IsError)DialogResult=true;
    }
}
