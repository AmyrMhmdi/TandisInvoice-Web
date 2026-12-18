using System.IO.Compression;
using System.Security.Cryptography;
using TandisInvoice.Core;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Infrastructure.Excel;

public sealed class ExcelPilotFiles(string projectRoot)
{
    public string OutputDirectory { get; }=Path.Combine(Path.GetFullPath(projectRoot),"TestOutput");
    internal string BackupDirectory=>Path.Combine(OutputDirectory,"ExcelBackups");
    internal string StageDirectory=>Path.Combine(OutputDirectory,"ExcelStaging");
    public static ExcelPilotFiles ForApplication()
    {
        for(var directory=new DirectoryInfo(AppContext.BaseDirectory);directory is not null;directory=directory.Parent)
        {
            if(File.Exists(Path.Combine(directory.FullName,PortablePaths.MarkerFile)) && Directory.Exists(Path.Combine(directory.FullName,"TestOutput"))) return new(directory.FullName);
            if(File.Exists(Path.Combine(directory.FullName,"AGENTS.md")) && Directory.Exists(Path.Combine(directory.FullName,"Reference"))) return new(directory.FullName);
        }
        throw new DataValidationException("حالت آزمایشی Excel فقط از پوشهٔ پروژه با TestOutput قابل استفاده است.");
    }
    public string CreateWorkingCopy(string outputName)
    {
        var output=WorkingPath(Path.Combine(OutputDirectory,outputName)); PrepareDirectories();
        var temporary=Path.Combine(StageDirectory,"copy-"+Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            var reference=Path.Combine(Path.GetFullPath(projectRoot),"Reference","فاکتور ها.xlsx"); CheckPath(reference);
            using var input=new FileStream(reference,FileMode.Open,FileAccess.Read,FileShare.Read);
            var hash=Convert.ToHexString(SHA256.HashData(input));
            if(hash!="EA13BAA94178EE6FC2DF95793FB3D7FDA320857280F32C1E88380B9875015B5E") throw new DataValidationException("هش فایل Reference با نسخهٔ اصلی یکسان نیست؛ ساخت کپی آزمایشی متوقف شد.");
            VerifiedCopy(input,temporary,hash);
            using(var candidate=File.OpenRead(temporary)) ValidateConnection(candidate);
            File.Move(temporary,output,overwrite:false); return output;
        }
        finally {if(File.Exists(temporary)) File.Delete(temporary);}
    }
    public string ValidatePilotDatabaseRoot(string root)
    {
        var full=Path.GetFullPath(root);
        if(!full.StartsWith(OutputDirectory+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(full,"Data","company.db"))) throw new DataValidationException("پایگاه دادهٔ آزمایشی موجود در TestOutput را انتخاب کنید.");
        CheckPath(Path.Combine(full,"Data","company.db")); return full;
    }
    internal string WorkingPath(string path)
    {
        var full=Path.GetFullPath(path);
        if(!string.Equals(Path.GetDirectoryName(full),OutputDirectory,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(full),".xlsx",StringComparison.OrdinalIgnoreCase) || Path.GetFileName(full).StartsWith('~') ||
            Path.GetFileName(full).Contains(".source-",StringComparison.OrdinalIgnoreCase) || full.IndexOf(':',2)>=0)
            throw new DataValidationException("فقط فایل کاری xlsx در پوشهٔ TestOutput مجاز است؛ اتصال به فایل اصلی یا Reference مجاز نیست.");
        CheckPath(full); return full;
    }
    internal void PrepareDirectories()
    {
        CheckPath(OutputDirectory); Directory.CreateDirectory(OutputDirectory);
        CheckPath(BackupDirectory); Directory.CreateDirectory(BackupDirectory);
        CheckPath(StageDirectory); Directory.CreateDirectory(StageDirectory);
    }
    internal void CheckArtifact(string path,string directory)
    {
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),directory,StringComparison.OrdinalIgnoreCase))
            throw new DataValidationException("مسیر فایل بازیابی Excel معتبر نیست.");
        CheckPath(path);
    }
    internal static void CheckPath(string path)
    {
        for(var current=Path.GetFullPath(path);current is not null;current=Path.GetDirectoryName(current))
            if((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                throw new DataValidationException("مسیر پیوندی برای Excel آزمایشی مجاز نیست.");
    }
    internal static void ValidateConnection(Stream stream)
    {
        stream.Position=0; using var zip=new ZipArchive(stream,ZipArchiveMode.Read,leaveOpen:true);
        var sheets=Sheets(zip);
        if(!sheets.ContainsKey("2128") || !sheets.ContainsKey("فاکتور کل")) throw new InvalidDataException("Company template sheets missing.");
        _=SummarySheetBuilder.TotalRow(Load(zip,"xl/tables/table1.xml"));
        _=ExcelInvoiceNumberReader.Read(zip); stream.Position=0;
    }
    internal static void VerifiedCopy(Stream input,string target,string expected,Action<string,TimeSpan>? timing=null)
    {
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        input.Position=0;
        using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {input.CopyTo(output); output.Flush(true);}
        timing?.Invoke("CopyAndFlush",System.Diagnostics.Stopwatch.GetElapsedTime(started));
        started=System.Diagnostics.Stopwatch.GetTimestamp();
        using var copied=File.OpenRead(target);
        if(Convert.ToHexString(SHA256.HashData(copied))!=expected) throw new InvalidDataException("Backup hash mismatch.");
        timing?.Invoke("DestinationHash",System.Diagnostics.Stopwatch.GetElapsedTime(started));
        input.Position=0;
    }
}
