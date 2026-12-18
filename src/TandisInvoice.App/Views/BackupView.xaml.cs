using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using TandisInvoice.App.ViewModels;
namespace TandisInvoice.App.Views;
public partial class BackupView : UserControl
{
    public BackupView(BackupViewModel model)
    {
        InitializeComponent(); DataContext=model;
        model.OpenReviewRequested+=root=>
        {
            try
            {
                var process=new ProcessStartInfo(Environment.ProcessPath!) {UseShellExecute=false}; process.ArgumentList.Add("--restore-review-root"); process.ArgumentList.Add(root); Process.Start(process);
            }
            catch(Exception error) {System.Diagnostics.Trace.TraceError("Review launch failed: {0}",error); model.ShowInputError("بازکردن محیط بازیابی انجام نشد؛ مسیر گزارش بازیابی را به پشتیبانی بدهید.");}
        };
    }
    private void Destination_Click(object sender,RoutedEventArgs e)
    {if(DataContext is BackupViewModel model && Choose("انتخاب مقصد پشتیبان") is { } path) model.Destination=path;}
    private void Source_Click(object sender,RoutedEventArgs e)
    {if(DataContext is BackupViewModel model && Choose("انتخاب پوشهٔ پشتیبان کامل") is { } path) model.SelectedBackup=path;}
    private string? Choose(string title)
    {var dialog=new Microsoft.Win32.OpenFolderDialog {Title=title,Multiselect=false}; return dialog.ShowDialog(Window.GetWindow(this))==true ? dialog.FolderName : null;}
}
