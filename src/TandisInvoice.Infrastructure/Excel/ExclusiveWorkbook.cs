using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TandisInvoice.Infrastructure.Excel;

// Hold one Windows handle throughout validation and publication. Denying read/write/delete
// sharing prevents Excel or another process from changing/replacing the checked file.
internal sealed class ExclusiveWorkbook : IDisposable
{
    public FileStream Stream { get; }
    public ExclusiveWorkbook(string path)
    {
        if(!OperatingSystem.IsWindows()) throw new IOException("Excel pilot synchronization requires Windows.");
        var handle=CreateFile(path,0x80010000,0,IntPtr.Zero,3,0x08000000,IntPtr.Zero); // GENERIC_READ | DELETE; OPEN_EXISTING
        if(handle.IsInvalid) {var error=Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("Workbook is locked or unavailable.",new Win32Exception(error));}
        Stream=new FileStream(handle,FileAccess.Read);
    }
    public string Hash() {Stream.Position=0; var hash=Convert.ToHexString(SHA256.HashData(Stream)); Stream.Position=0; return hash;}
    public void RenameTo(string destination)
    {
        var name=Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
        var offset=IntPtr.Size==8 ? 20 : 12;
        var bytes=new byte[offset+name.Length+2];
        BitConverter.GetBytes(name.Length).CopyTo(bytes,offset-4); name.CopyTo(bytes,offset);
        var buffer=Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes,0,buffer,bytes.Length);
            // ReplaceIfExists is FALSE: even a file created during the publication gap is retained.
            if(!SetFileInformationByHandle(Stream.SafeFileHandle,3,buffer,(uint)bytes.Length))
                throw new IOException("Workbook publication rename failed.",new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally {Marshal.FreeHGlobal(buffer);}
    }
    public void Dispose()=>Stream.Dispose();
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int informationClass,IntPtr information,uint size);
}
