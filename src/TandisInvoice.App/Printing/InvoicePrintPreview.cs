using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;

namespace TandisInvoice.App.Printing;

public sealed class InvoicePrintPreview : Window
{
    private InvoiceDetailPresentation _source;
    private Thickness _margins=InvoicePrintDocument.DefaultMargins;
    private readonly StackPanel _pages=new();
    private readonly TextBlock _status=new() {TextWrapping=TextWrapping.Wrap,Margin=new(8)};
    public InvoicePrintDocument Layout {get;private set;}
    public InvoicePrintPreview(InvoiceDetailPresentation source)
    {
        _source=source.ReloadForPrint?.Invoke() ?? source;Layout=new(_source);
        Title="پیش‌نمایش چاپ فاکتور — A4 افقی";Width=1180;Height=820;MinWidth=700;MinHeight=500;
        FlowDirection=FlowDirection.LeftToRight;FontFamily=Controls.AppTypography.Family;FontSize=Controls.AppTypography.BodySize;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel {FlowDirection=FlowDirection.RightToLeft};var toolbar=new WrapPanel {Background=Brushes.White};DockPanel.SetDock(toolbar,Dock.Top);
        var print=new Button {Content="چاپ…",Padding=new(12,7,12,7),Margin=new(6)};print.Click+=(_,_)=>Print();toolbar.Children.Add(print);
        var pdf=new Button {Content="ذخیره PDF…",ToolTip="انتخاب نام و محل ذخیرهٔ PDF",Padding=new(12,7,12,7),Margin=new(6)};pdf.Click+=async(_,_)=>await SavePdf();toolbar.Children.Add(pdf);
        var close=new Button {Content="بستن",Padding=new(12,7,12,7),Margin=new(6),IsCancel=true};close.Click+=(_,_)=>Close();toolbar.Children.Add(close);
        toolbar.Children.Add(_status);root.Children.Add(toolbar);
        root.Children.Add(new ScrollViewer {Content=_pages,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,Background=Brushes.DimGray});Content=root;ShowPages();
    }
    private void ShowPages()
    {
        _pages.Children.Clear();
        for(var i=0;i<Layout.Pages.Count;i++)
        {
            var page=new DocumentPageView {DocumentPaginator=Layout.Document.DocumentPaginator,PageNumber=i,Width=InvoicePrintDocument.PaperWidth,Height=InvoicePrintDocument.PaperHeight};
            _pages.Children.Add(new Border {Child=new Viewbox {Child=page,Width=1050,Stretch=Stretch.Uniform},Margin=new(16),Background=Brushes.White});
        }
        _status.Text=$"{Layout.Pages.Count} صفحه"+(_source.PrintWarning.Length==0 ? "" : " — "+_source.PrintWarning);
    }
    public static void Open(InvoiceDetailPresentation source,Window? owner)
    {
        try {var preview=new InvoicePrintPreview(source);if(owner is not null)preview.Owner=owner;preview.ShowDialog();}
        catch(Exception e) {NotificationCenter.Publish(e is DataValidationException ? e.Message : "پیش‌نمایش چاپ آماده نشد؛ اطلاعات و دسترسی چاپگر را بررسی کنید.",NotificationSeverity.Error);}
    }
    public bool RefreshLatest()
    {
        var current=_source.ReloadForPrint?.Invoke() ?? _source;
        if(current.PrintVersion==_source.PrintVersion)return false;
        var layout=new InvoicePrintDocument(current,_margins);_source=current;Layout=layout;ShowPages();
        _status.Text="فاکتور تغییر کرده است؛ نسخهٔ تازه نمایش داده شد. پس از بررسی دوباره چاپ را بزنید.";return true;
    }
    public bool ApplyPrintableMargins(Thickness margins)
    {
        margins=InvoicePrintDocument.SafeMargins(margins);
        if(margins==_margins)return false;
        var layout=new InvoicePrintDocument(_source,margins);_margins=margins;Layout=layout;ShowPages();
        _status.Text="حاشیهٔ واقعی چاپگر در پیش‌نمایش اعمال شد؛ صفحات را بررسی کنید و دوباره چاپ را بزنید.";return true;
    }
    private async Task SavePdf()
    {
        try
        {
            if(RefreshLatest())return;
            var dialog=new Microsoft.Win32.SaveFileDialog {Title="ذخیره PDF فاکتور",Filter="PDF (*.pdf)|*.pdf",DefaultExt=".pdf",AddExtension=true,OverwritePrompt=true,FileName="Invoice.pdf"};
            if(dialog.ShowDialog(this)!=true)return;
            if(RefreshLatest())return;
            IsEnabled=false;
            await InvoicePdfExporter.SaveAsync(Layout,dialog.FileName);
            _status.Text="PDF ذخیره شد.";
        }
        catch(Exception e) {_status.Text=e is DataValidationException ? e.Message : "PDF ذخیره نشد؛ مسیر فایل و Microsoft Print to PDF را بررسی کنید.";NotificationCenter.Publish(_status.Text,NotificationSeverity.Error);}
        finally {IsEnabled=true;}
    }
    private void Print()
    {
        try
        {
            // Reload immediately before opening the native dialog, including cancellation/revision state.
            if(RefreshLatest())return;
            var dialog=new PrintDialog {PrintTicket=new PrintTicket {PageMediaSize=new(PageMediaSizeName.ISOA4),PageOrientation=PageOrientation.Landscape,PageScalingFactor=100},UserPageRangeEnabled=false};
            if(dialog.ShowDialog()!=true)return;
            var ticket=dialog.PrintQueue.MergeAndValidatePrintTicket(dialog.PrintTicket,new PrintTicket {PageMediaSize=new(PageMediaSizeName.ISOA4),PageOrientation=PageOrientation.Landscape,PageScalingFactor=100}).ValidatedPrintTicket;
            if(ticket.PageOrientation!=PageOrientation.Landscape || ticket.PageMediaSize?.PageMediaSizeName!=PageMediaSizeName.ISOA4)throw new DataValidationException("چاپگر A4 افقی را تأیید نکرد؛ هیچ فاکتوری ارسال نشد.");
            dialog.PrintTicket=ticket;var area=dialog.PrintQueue.GetPrintCapabilities(ticket).PageImageableArea;
            var margins=InvoicePrintDocument.SafeMargins(area is null ? new Thickness(40) : new Thickness(area.OriginWidth+2,area.OriginHeight+2,Math.Max(0,InvoicePrintDocument.PaperWidth-area.OriginWidth-area.ExtentWidth+2),Math.Max(0,InvoicePrintDocument.PaperHeight-area.OriginHeight-area.ExtentHeight+2)));
            // The native dialog may remain open while another window changes the invoice.
            if(RefreshLatest())return;
            if(ApplyPrintableMargins(margins))return;
            dialog.PrintDocument(Layout.Document.DocumentPaginator,"TandisInvoice — "+_source.Heading);
            _status.Text="فاکتور با درخواست شما به چاپگر ارسال شد؛ تکمیل چاپ را در Windows بررسی کنید.";
        }
        catch(Exception e) {_status.Text=e is DataValidationException ? e.Message : "چاپ انجام نشد یا لغو شد؛ چاپگر و صف Windows را بررسی کنید.";NotificationCenter.Publish(_status.Text,NotificationSeverity.Error);}
    }
}
