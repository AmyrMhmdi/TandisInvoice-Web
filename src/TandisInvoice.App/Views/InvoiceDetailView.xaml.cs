using System.Windows.Controls;
using System.Windows;
using TandisInvoice.App;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
namespace TandisInvoice.App.Views;
public partial class InvoiceDetailView : UserControl
{
    private void PrintPreview_Click(object sender,System.Windows.RoutedEventArgs e)
    {
        if(DataContext is InvoiceDetailPresentation model)Printing.InvoicePrintPreview.Open(model,System.Windows.Window.GetWindow(this));
    }
    private async void ExportExcel_Click(object sender,RoutedEventArgs e)
    {
        if(DataContext is not InvoiceDetailPresentation selected)return;
        var current=selected.ReloadForExcel?.Invoke() ?? selected;
        if(current.PrintVersion!=selected.PrintVersion)
        {
            DataContext=current;NotificationCenter.Publish("فاکتور تغییر کرده است؛ جزئیات تازه را بررسی کنید و دوباره خروجی بگیرید.",NotificationSeverity.Warning);return;
        }
        if(!current.CanExportExcel || current.ExcelExportDocument is not { } document)
        {NotificationCenter.Publish("خروجی Excel فقط برای فاکتور جاریِ صادرشده در دسترس است.",NotificationSeverity.Warning);return;}
        var dialog=new Microsoft.Win32.SaveFileDialog {Title="ذخیره Excel فاکتور",Filter="Excel (*.xlsx)|*.xlsx",DefaultExt=".xlsx",AddExtension=true,OverwritePrompt=false,FileName="فاکتور-"+document.InvoiceNumber+".xlsx"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
        var latest=current.ReloadForExcel?.Invoke() ?? current;
        if(latest.PrintVersion!=current.PrintVersion || !latest.CanExportExcel || latest.ExcelExportDocument is not { } latestDocument)
        {DataContext=latest;NotificationCenter.Publish("وضعیت فاکتور تغییر کرده است؛ خروجی ساخته نشد. جزئیات تازه را بررسی کنید.",NotificationSeverity.Warning);return;}
        IsEnabled=false;
        try
        {
            await Task.Run(()=>new InvoiceExcelExport(InvoiceExcelExport.FindApplicationTemplate()).Save(dialog.FileName,latestDocument));
            NotificationCenter.Publish("فایل Excel فاکتور ذخیره شد.",NotificationSeverity.Success);
        }
        catch(Exception error)
        {NotificationCenter.Publish(error is DataValidationException ? error.Message : "خروجی Excel ذخیره نشد؛ مسیر و دسترسی فایل را بررسی کنید.",NotificationSeverity.Error);}
        finally{IsEnabled=true;}
    }
    public InvoiceDetailView() {InitializeComponent();}
    public InvoiceDetailView(InvoiceDetailPresentation model) : this() {DataContext=model;}
}
