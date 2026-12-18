using System.Runtime.InteropServices;
using System.Text;

namespace TandisInvoice.Infrastructure.Excel;

// Memory-DC measurement only: no Excel/desktop automation. High-resolution glyph metrics
// avoid rounding half-point rich-text sizes to whole screen pixels.
internal sealed class InvoicePartyTextMetrics : IDisposable
{
    private readonly IntPtr _dc=OperatingSystem.IsWindows()?CreateCompatibleDC(IntPtr.Zero):IntPtr.Zero;
    internal (decimal Width,decimal Height)? Measure(string text,decimal size,bool bold)
    {
        if(_dc==IntPtr.Zero || text.Contains('\n') || text.Contains('\r'))return null;
        var font=CreateFontW(-(int)decimal.Round(size*600/72),0,0,0,bold?700:400,0,0,0,1,0,0,0,0,"B Nazanin");
        if(font==IntPtr.Zero)return null;
        var previous=SelectObject(_dc,font);
        try
        {
            var face=new StringBuilder(64);
            if(GetTextFaceW(_dc,64,face)==0 || !face.ToString().Equals("B Nazanin",StringComparison.OrdinalIgnoreCase))return null;
            var rect=new TextRect();
            if(text.Length>0 && DrawTextW(_dc,text,text.Length,ref rect,0x400|0x20|0x800|0x20000)==0)return null;
            return ((rect.Right-rect.Left)*72m/600,(rect.Bottom-rect.Top)*72m/600);
        }
        finally {SelectObject(_dc,previous);DeleteObject(font);}
    }
    public void Dispose(){if(_dc!=IntPtr.Zero)DeleteDC(_dc);}
    [StructLayout(LayoutKind.Sequential)]private struct TextRect {public int Left,Top,Right,Bottom;}
    [DllImport("gdi32.dll")]private static extern IntPtr CreateCompatibleDC(IntPtr source);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern IntPtr CreateFontW(int height,int width,int escape,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint output,uint clip,uint quality,uint family,string name);
    [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int GetTextFaceW(IntPtr dc,int count,StringBuilder face);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int DrawTextW(IntPtr dc,string text,int count,ref TextRect rect,uint format);
}
