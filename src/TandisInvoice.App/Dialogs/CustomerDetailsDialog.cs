using System.Windows;
using System.Windows.Controls;
using TandisInvoice.Core;

namespace TandisInvoice.App.Dialogs;

public sealed class CustomerDetailsDialog : DialogWindow
{
    public CustomerDetailsDialog(Customer customer)
    {
        Title="جزئیات خریدار";Width=620;Height=460;MinHeight=320;
        var panel=new StackPanel {FlowDirection=FlowDirection.RightToLeft,Margin=new(20)};
        var grid=new Grid();grid.ColumnDefinitions.Add(new() {Width=GridLength.Auto});grid.ColumnDefinitions.Add(new() {Width=new(1,GridUnitType.Star)});
        var fields=new[]{("نام",customer.Name),("نوع شخص",customer.PersonTypeLabel),(customer.PersonType=="Natural" ? "کد ملی" : "شناسهٔ ملی",customer.NationalIdentifier),("تلفن",customer.Phone),("استان / شهرستان / شهر",string.Join(" / ",new[]{customer.Province,customer.County,customer.City}.Where(v=>v.Length>0))),("کد پستی",customer.PostalCode),("نشانی",customer.Address),("یادداشت",customer.Notes)};
        foreach(var (label,value) in fields)
        {
            var row=grid.RowDefinitions.Count;grid.RowDefinitions.Add(new() {Height=GridLength.Auto});
            var heading=new TextBlock {Text=label+":",FontWeight=FontWeights.Bold,Margin=new(0,5,0,5)};
            var text=new TextBlock {Text=string.IsNullOrWhiteSpace(value) ? "ثبت نشده" : value,TextWrapping=TextWrapping.Wrap,Margin=new(14,5,0,5)};
            grid.Children.Add(heading);grid.Children.Add(text);Grid.SetRow(heading,row);Grid.SetRow(text,row);Grid.SetColumn(text,1);
        }
        panel.Children.Add(grid);var close=new Button {Content="بستن",IsCancel=true,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,12,0,0)};close.Click+=(_,_)=>Close();panel.Children.Add(close);
        Content=new ScrollViewer {Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
}
