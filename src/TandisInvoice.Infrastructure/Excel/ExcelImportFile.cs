using System.IO.Compression;
using System.Security.Cryptography;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Infrastructure.Excel;

// A single authenticated import owns its disk/memory budget until its HTTP response completes.
// Workbook models are retained for existing validation; compressed uploads are never buffered in RAM.
public sealed class ExcelImportFile : IDisposable
{
    private static readonly SemaphoreSlim Admission=new(1,1);
    private readonly string directory;
    private FileStream file;
    private readonly Func<string,long> available;
    private readonly ExcelImportBudget budget;
    private readonly bool ownsAdmission;
    private bool disposed,received;
    internal string FilePath {get;}
    public long MaximumUploadBytes {get;}
    public long Length {get;private set;}
    public string Sha256 {get;private set;}="";
    internal CancellationToken Cancellation=>budget.Cancellation;
    private ExcelImportFile(string temp,CancellationToken cancellation,Func<string,long> available,long memoryBytes,bool ownsAdmission)
    {
        this.available=available;this.ownsAdmission=ownsAdmission;
        if(!Directory.Exists(temp)||!Path.IsPathFullyQualified(temp)||temp.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Private Excel temporary directory unavailable.");
        for(var d=new DirectoryInfo(temp);d is not null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Redirected Excel temporary directory rejected.");
        var free=available(temp);MaximumUploadBytes=UploadBudget(free);
        budget=new(memoryBytes,cancellation);
        directory=Path.Combine(temp,"TandisExcelImport-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(directory)||File.Exists(directory))throw new IOException("Temporary import already exists.");
        // Inherit only the actual account's private Temp ACL, never another profile or a shared path.
        if(OperatingSystem.IsWindows())Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        FilePath=Path.Combine(directory,"upload.xlsx");
        try{file=new(FilePath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);}
        catch{Directory.Delete(directory);throw;}
    }
    public static async Task<ExcelImportFile> CreateAsync(CancellationToken cancellation)
    {
        if(!await Admission.WaitAsync(TimeSpan.FromSeconds(30),cancellation))throw new DataValidationException("پردازش فایل Excel دیگری در جریان است؛ پس از پایان آن دوباره اقدام کنید.");
        try
        {
            var temp=TempRoot(Environment.GetEnvironmentVariable("ASPNETCORE_TEMP"),()=>OperatingSystem.IsWindows()?WebExcelWorkflows.UserExportTempRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)):Path.GetTempPath());
            return new(temp,cancellation,RestoreCapacity.Available,ExcelImportBudget.AvailableMemory(),true);
        }
        catch{Admission.Release();throw;}
    }
    internal static string TempRoot(string? configured,Func<string> fallback)
    {
        var path=string.IsNullOrEmpty(configured)?fallback():configured;
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException("Private local Excel temporary directory required.");
        return path;
    }
    internal static ExcelImportFile CreateForTest(string temp,long memoryBytes,Func<string,long> available,CancellationToken cancellation=default)
        =>new(temp,cancellation,available,memoryBytes,false);
    internal static long UploadBudget(long free)
    {
        if(free<=0)throw new DataValidationException("فضای کافی برای بارگذاری امن Excel موجود نیست.");
        var result=checked(free-Math.Max(64L*1024*1024,free/10));
        if(result<1)throw new DataValidationException("فضای کافی برای بارگذاری امن Excel موجود نیست.");
        return result;
    }
    public async Task ReceiveAsync(Stream source,long? expectedLength=null)
    {
        if(received||Length!=0)throw new InvalidOperationException("Only one workbook per upload.");
        if(expectedLength is <1||expectedLength>MaximumUploadBytes)throw new DataValidationException("اندازهٔ فایل با ظرفیت موقت سازگار نیست.");
        var bytes=new byte[65536];long nextSpaceCheck=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while(true)
        {
            Cancellation.ThrowIfCancellationRequested();
            var read=await source.ReadAsync(bytes,Cancellation);if(read==0)break;
            var next=checked(Length+read);
            if(next>MaximumUploadBytes||expectedLength is {} expected&&next>expected)throw new DataValidationException("اندازهٔ واقعی فایل از ظرفیت یا اندازهٔ اعلام‌شده بیشتر است.");
            if(next>=nextSpaceCheck)
            {
                // Free space already reflects bytes written; reserve the remaining declared bytes, or the next chunk.
                var remaining=expectedLength is {} size?checked(size-Length):bytes.Length;
                if(remaining>UploadBudget(available(directory)))throw new DataValidationException("فضای موقت کافی نیست؛ بارگذاری Excel متوقف شد.");
                nextSpaceCheck=checked(next+4L*1024*1024);
            }
            await file.WriteAsync(bytes.AsMemory(0,read),Cancellation);hash.AppendData(bytes,0,read);Length=next;
        }
        if(Length<1||expectedLength is {} exact&&Length!=exact)throw new DataValidationException("اندازهٔ واقعی فایل Excel با درخواست یکسان نیست.");
        await file.FlushAsync(Cancellation);Cancellation.ThrowIfCancellationRequested();
        Sha256=Convert.ToHexString(hash.GetHashAndReset());
        // Legacy readers open FileShare.Read. Drop the writer before pinning the completed input read-only.
        file.Dispose();file=new(FilePath,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        if(file.Length!=Length)throw new DataValidationException("اندازهٔ فایل موقت Excel تغییر کرده است.");
        Cancellation.ThrowIfCancellationRequested();received=true;
    }
    internal IDisposable Reading()
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        if(!received)throw new InvalidOperationException("Incomplete upload.");
        return budget.Enter();
    }
    internal FileStream OpenRead()=>new(FilePath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite,65536,FileOptions.SequentialScan);
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try{file.Dispose();File.Delete(FilePath);Directory.Delete(directory);}
        finally{if(ownsAdmission)Admission.Release();}
    }
}

// This scope affects import readers only; template/export limits retain their original behavior.
internal sealed class ExcelImportBudget
{
    private static readonly AsyncLocal<ExcelImportBudget?> Context=new();
    internal static ExcelImportBudget? Current=>Context.Value;
    private readonly long memoryBytes;
    internal CancellationToken Cancellation {get;}
    internal ExcelImportBudget(long memoryBytes,CancellationToken cancellation)
    {
        if(memoryBytes<64)throw new DataValidationException("حافظهٔ کافی برای پردازش امن Excel موجود نیست.");
        this.memoryBytes=memoryBytes;Cancellation=cancellation;ExpandedBytes=memoryBytes/64;
    }
    // Covers XML DOMs, retained rows/details, indexes and confirmation JSON, not just UTF-8 bytes.
    internal long ExpandedBytes {get;}
    private readonly long initialMemory=GC.GetTotalMemory(false);
    internal static long AvailableMemory()
    {
        var info=GC.GetGCMemoryInfo();
        var headroom=checked(info.TotalAvailableMemoryBytes-GC.GetTotalMemory(false));
        if(info.HighMemoryLoadThresholdBytes>0)headroom=Math.Min(headroom,checked(info.HighMemoryLoadThresholdBytes-info.MemoryLoadBytes));
        if(headroom<=0)throw new DataValidationException("حافظهٔ کافی برای پردازش امن Excel موجود نیست.");
        return headroom/2;
    }
    private int memoryCheck;
    internal void Check()
    {
        Cancellation.ThrowIfCancellationRequested();
        memoryCheck=(memoryCheck+1)&1023;
        if(ExpandedBytes<1||memoryCheck==0&&checked(GC.GetTotalMemory(false)-initialMemory)>memoryBytes)throw new DataValidationException("ظرفیت حافظهٔ پردازش Excel کافی نیست؛ هیچ داده‌ای ثبت نشد.");
    }
    internal void Declared(IEnumerable<ZipArchiveEntry> entries)
    {
        DeclaredSizes(entries.Select(e=>e.Length));
    }
    internal void DeclaredSizes(IEnumerable<long> sizes)
    {
        long total=0;foreach(var size in sizes){Check();if(size<0)throw new DataValidationException("اندازهٔ منفی در بستهٔ Excel معتبر نیست.");total=checked(total+size);}
        if(total>ExpandedBytes)throw new DataValidationException("حجم بازشدهٔ Excel از ظرفیت امن پردازش بیشتر است؛ هیچ داده‌ای ثبت نشد.");
    }
    internal IDisposable Enter()
    {
        Check();var previous=Context.Value;Context.Value=this;return new Scope(()=>Context.Value=previous);
    }
    private sealed class Scope(Action restore):IDisposable{public void Dispose()=>restore();}
    internal Stream Open(ZipArchiveEntry entry)=>new Counted(entry.Open(),entry.Length,this);
    internal sealed class Counted(Stream input,long expected,ExcelImportBudget budget):Stream
    {
        private long bytes;
        public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        {
            budget.Check();var n=input.Read(buffer);bytes=checked(bytes+n);
            if(bytes>expected||bytes>budget.ExpandedBytes||n==0&&bytes!=expected)throw new DataValidationException("اندازهٔ واقعی دادهٔ بازشدهٔ Excel معتبر نیست.");
            return n;
        }
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>expected;public override long Position{get=>bytes;set=>throw new NotSupportedException();}
        public override void Flush()=>throw new NotSupportedException();public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing)input.Dispose();base.Dispose(disposing);}
    }
    internal static string Hash(Stream stream)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var bytes=new byte[65536];int n;
        while(true){Current?.Check();n=stream.Read(bytes,0,bytes.Length);if(n==0)break;hash.AppendData(bytes,0,n);}
        Current?.Check();return Convert.ToHexString(hash.GetHashAndReset());
    }
}
