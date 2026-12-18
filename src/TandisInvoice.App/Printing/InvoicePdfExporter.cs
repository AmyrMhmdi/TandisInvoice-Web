using System.IO;
using System.IO.Packaging;
using System.Printing;
using System.Runtime.InteropServices;
using System.Windows.Xps.Packaging;
using TandisInvoice.Core;

namespace TandisInvoice.App.Printing;

// Sends the existing vector/paginated XPS to Windows' PDF driver with an explicit output
// path. No default-printer changes, physical printing, or second filename prompt.
public static class InvoicePdfExporter
{
    public const string PrinterName="Microsoft Print to PDF";
    public static async Task SaveAsync(InvoicePrintDocument layout,string path)
    {
        path=Path.GetFullPath(path);
        if(!path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase))throw new DataValidationException("پسوند فایل باید PDF باشد.");
        using var server=new LocalPrintServer();
        using var queue=server.GetPrintQueues().FirstOrDefault(q=>q.Name.Equals(PrinterName,StringComparison.OrdinalIgnoreCase))
            ?? throw new DataValidationException("Microsoft Print to PDF در Windows در دسترس نیست؛ آن را فعال کنید.");
        var ticket=queue.MergeAndValidatePrintTicket(queue.DefaultPrintTicket,new PrintTicket {PageMediaSize=new(PageMediaSizeName.ISOA4),PageOrientation=PageOrientation.Landscape,PageScalingFactor=100}).ValidatedPrintTicket;
        if(ticket.PageOrientation!=PageOrientation.Landscape || ticket.PageMediaSize?.PageMediaSizeName!=PageMediaSizeName.ISOA4)throw new DataValidationException("چاپگر PDF تنظیم A4 افقی را تأیید نکرد.");
        using var xpsBytes=new MemoryStream();
        using(var package=Package.Open(xpsBytes,FileMode.Create,FileAccess.ReadWrite))
        using(var xps=new XpsDocument(package,CompressionOption.Normal))XpsDocument.CreateXpsDocumentWriter(xps).Write(layout.Document.DocumentPaginator,ticket);
        var data=xpsBytes.ToArray();
        // Keep an existing destination intact until Windows finishes a valid PDF.
        var staged=Path.Combine(Path.GetDirectoryName(path)!,".TandisPdf-"+Guid.NewGuid().ToString("N")+".pdf");
        try
        {
            await Task.Run(()=>Convert(data,staged));
            using(var pdf=File.OpenRead(staged))
            {
                Span<byte> magic=stackalloc byte[5];
                if(pdf.Read(magic)!=5 || !magic.SequenceEqual("%PDF-"u8))throw new IOException("Windows did not produce a PDF.");
            }
            File.Move(staged,path,true);
        }
        finally {if(File.Exists(staged))File.Delete(staged);}
    }
    private static void Convert(byte[] data,string path)
    {
        using var completed=new EventWaitHandle(false,EventResetMode.ManualReset);
        IXpsPrintJob? job=null;IXpsPrintJobStream? document=null;
        try
        {
            // NULL ticket stream uses the A4/landscape ticket embedded in the XPS.
            Marshal.ThrowExceptionForHR(StartXpsPrintJob(PrinterName,"TandisInvoice PDF",path,IntPtr.Zero,completed.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0,out job,out document,IntPtr.Zero));
            document.Write(data,(uint)data.Length,out var written);
            if(written!=data.Length)throw new IOException("Incomplete XPS stream.");
            document.Close();Marshal.ReleaseComObject(document);document=null;
            if(!completed.WaitOne(TimeSpan.FromSeconds(60)))
            {job.Cancel();throw new DataValidationException("ساخت PDF به پایان نرسید؛ وضعیت Microsoft Print to PDF را بررسی کنید.");}
            job.GetJobStatus(out var status);
            if(status.Completion!=1 || status.Error<0)throw new IOException("Windows PDF job failed: "+status.Error);
        }
        catch {if(job is not null)try {job.Cancel();}catch(Exception) {}throw;}
        finally
        {
            if(document is not null) {try {document.Close();}finally {Marshal.ReleaseComObject(document);}}
            if(job is not null)Marshal.ReleaseComObject(job);
        }
    }
    [DllImport("XpsPrint.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int StartXpsPrintJob(string printerName,string jobName,string outputFileName,IntPtr progressEvent,IntPtr completionEvent,IntPtr pages,uint pageCount,out IXpsPrintJob job,out IXpsPrintJobStream document,IntPtr ticket);
    [ComImport,Guid("7a77dc5f-45d6-4dff-9307-d8cb846347ca"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IXpsPrintJobStream
    {
        void Read(IntPtr buffer,uint count,out uint read);
        void Write([MarshalAs(UnmanagedType.LPArray,SizeParamIndex=1)] byte[] buffer,uint count,out uint written);
        void Close();
    }
    [ComImport,Guid("5ab89b06-8194-425f-ab3b-d7a96e350161"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IXpsPrintJob
    {
        void Cancel();
        void GetJobStatus(out JobStatus status);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct JobStatus {public uint Id;public int Document,Page,PageTotal,Completion,Error;}
}
