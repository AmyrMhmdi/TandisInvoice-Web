using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure.Excel;

public interface IExcelPreparedPublication:IDisposable { ExcelSyncRecord Job {get;} void Publish(); }
public interface IExcelTestArtifacts
{
    bool Available {get;}
    IDisposable Lock();
    ExcelConnectionChange Connect(byte[] workbook);
    ExcelConnectionChange Connect(ExcelImportFile workbook)=>throw new NotSupportedException("Streaming connection unavailable.");
    IDisposable VerifyConnection(ExcelPreference settings);
    IExcelPreparedPublication Prepare(ExcelPreference settings,InvoiceDocument invoice,DateTimeOffset at);
    void Recover(ExcelSyncRecord job);
    void VerifyCompleted(ExcelSyncRecord job,string expectedCurrentHash);
}
public sealed class ExcelTestArtifacts(string root):IExcelTestArtifacts
{
    public bool Available=>!string.IsNullOrWhiteSpace(root);
    private string Root()
    {
        if(!Available)throw new InvalidOperationException("Dedicated local TestOutput root is not configured.");
        var full=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);var approved=@"D:\TandisInvoice-Web\TestOutput";
        if(!string.Equals(full,approved,StringComparison.OrdinalIgnoreCase)&&!full.StartsWith(approved+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Excel TEST artifacts must remain inside this worktree's TestOutput.");
        for(var p=new DirectoryInfo(full);p is not null;p=p.Parent)if(p.Exists&&(p.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Reparse/redirected artifact roots are forbidden.");
        Directory.CreateDirectory(full);return full;
    }
    private string PathInRoot(string name)
    {
        if(name!=Path.GetFileName(name)||string.IsNullOrWhiteSpace(name)||name.Contains(':')||name.Contains('\\')||name.Contains('/')||name is "." or "..")throw new InvalidOperationException("Managed artifact name required.");
        var p=Path.Combine(Root(),name);if(File.Exists(p)&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Artifact cannot be a reparse point.");return p;
    }
    public IDisposable Lock()=>new FileStream(Path.Combine(Root(),"excel-web.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    public ExcelConnectionChange Connect(byte[] bytes)
    {
        WebExcelWorkflows.Package(bytes);var name="workbook-"+Guid.NewGuid().ToString("N")+".xlsx";var p=PathInRoot(name);
        using(var f=new FileStream(p,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(bytes);f.Flush(true);}
        using var lease=new ExclusiveWorkbook(p);ExcelPilotFiles.ValidateConnection(lease.Stream);var hash=lease.Hash();
        using var zip=new ZipArchive(lease.Stream,ZipArchiveMode.Read,true);
        return new(name,hash,ExcelInvoiceNumberReader.ReadVerified(zip,hash).Order().ToArray());
    }
    public ExcelConnectionChange Connect(ExcelImportFile workbook)
    {
        using var scope=workbook.Reading();
        using(var input=workbook.OpenRead())WebExcelWorkflows.Package(input);
        var name="workbook-"+Guid.NewGuid().ToString("N")+".xlsx";var path=PathInRoot(name);
        using(var source=workbook.OpenRead())
        using(var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            var bytes=new byte[65536];int count;
            try
            {
                while((count=source.Read(bytes,0,bytes.Length))>0)
                {
                    workbook.Cancellation.ThrowIfCancellationRequested();
                    TandisInvoice.Infrastructure.Backup.RestoreCapacity.RequireSpace([(path,(long)count)]);
                    target.Write(bytes,0,count);
                }
                target.Flush(true);
            }
            catch{target.Dispose();File.Delete(path);throw;}
        }
        using var lease=new ExclusiveWorkbook(path);ExcelPilotFiles.ValidateConnection(lease.Stream);var hash=lease.Hash();
        if(hash!=workbook.Sha256)throw new InvalidDataException("Connected workbook hash mismatch.");
        using var zip=new ZipArchive(lease.Stream,ZipArchiveMode.Read,true);
        return new(name,hash,ExcelInvoiceNumberReader.ReadVerified(zip,hash).Order().ToArray());
    }
    public IDisposable VerifyConnection(ExcelPreference settings)
    {
        if(settings.WorkbookPath is null||settings.WorkbookHash is null)throw new InvalidOperationException("No TEST workbook connected.");
        var lease=new ExclusiveWorkbook(PathInRoot(settings.WorkbookPath));
        try{if(lease.Hash()!=settings.WorkbookHash)throw new DataValidationException("فایل TEST خارج از برنامه تغییر کرده است؛ صدور و نوشتن متوقف شد.");ExcelPilotFiles.ValidateConnection(lease.Stream);return lease;}
        catch{lease.Dispose();throw;}
    }
    public IExcelPreparedPublication Prepare(ExcelPreference settings,InvoiceDocument invoice,DateTimeOffset at)
    {
        if(invoice.RequiresRevisedOutput)throw new DataValidationException("نسخهٔ اصلاحی به خروجی جدید نیاز دارد؛ Excel قبلی بازنویسی نمی‌شود.");
        WebExcelWorkflows.Financial([invoice]);ExcelPrototypeExporter.ValidateInvoice(invoice);
        var working=(ExclusiveWorkbook)VerifyConnection(settings);ExclusiveWorkbook? staged=null;
        try
        {
            using(var z=new ZipArchive(working.Stream,ZipArchiveMode.Read,true))
                if(ExcelInvoiceNumberReader.ReadVerified(z,settings.WorkbookHash!).Contains(InvoiceNumberingRules.Parse(invoice.InvoiceNumber!)!.Value))throw new DataValidationException("شماره در Excel موجود است و بدون سابقهٔ همگام‌سازی معتبر دوباره ثبت نمی‌شود.");
            var run=Guid.NewGuid().ToString("N");var backup="backup-"+run+".xlsx";var stage="stage-"+run+".xlsx";var retired="retired-"+run+".xlsx";
            ExcelPilotFiles.VerifiedCopy(working.Stream,PathInRoot(backup),settings.WorkbookHash!);
            working.Stream.Position=0;using(var zip=new ZipArchive(working.Stream,ZipArchiveMode.Read,true))ExcelPrototypeExporter.Build(zip,PathInRoot(stage),invoice);
            staged=new ExclusiveWorkbook(PathInRoot(stage));ExcelPrototypeExporter.ValidatePackage(staged.Stream,invoice);
            var json=DraftStorageJson.Encode(invoice);
            var job=new ExcelSyncRecord(invoice.Id,invoice.Revision,InvoiceLifecycleRules.Hash(json),json,settings.WorkbookPath!,"Pending","",InvoiceLifecycleRules.Utc(at),settings.WorkbookHash,staged.Hash(),stage,backup,retired);
            return new Prepared(this,working,staged,job);
        }
        catch{staged?.Dispose();working.Dispose();throw;}
    }
    private sealed class Prepared(ExcelTestArtifacts files,ExclusiveWorkbook working,ExclusiveWorkbook staged,ExcelSyncRecord job):IExcelPreparedPublication
    {
        public ExcelSyncRecord Job=>job;
        public void Publish(){using var backup=new ExclusiveWorkbook(files.PathInRoot(job.BackupPath!));if(backup.Hash()!=job.BaseHash||working.Hash()!=job.BaseHash||staged.Hash()!=job.OutputHash)throw new InvalidDataException("Prepared/backup hash changed.");working.RenameTo(files.PathInRoot(job.RetiredPath!));staged.RenameTo(files.PathInRoot(job.WorkbookPath));}
        public void Dispose(){staged.Dispose();working.Dispose();}
    }
    private static InvoiceDocument Snapshot(ExcelSyncRecord job)
    {
        if(InvoiceLifecycleRules.Hash(job.SnapshotJson)!=job.SnapshotHash)throw new InvalidDataException("Journal snapshot hash mismatch.");
        var d=JsonSerializer.Deserialize<InvoiceDocument>(job.SnapshotJson,DraftStorageJson.Options)??throw new InvalidDataException("Missing snapshot.");
        if(d.Id!=job.InvoiceId||d.Revision!=job.Revision)throw new InvalidDataException("Journal identity mismatch.");return d;
    }
    public void VerifyCompleted(ExcelSyncRecord job,string expectedCurrentHash)
    {using var file=new ExclusiveWorkbook(PathInRoot(job.WorkbookPath));if(file.Hash()!=expectedCurrentHash)throw new DataValidationException("Excel کامل‌شده تغییر کرده است؛ موفقیت تکراری اعلام نشد.");ExcelPrototypeExporter.ValidatePackage(file.Stream,Snapshot(job));}
    public void Recover(ExcelSyncRecord job)
    {
        var doc=Snapshot(job);if(job.OutputHash is null||job.BackupPath is null||job.TemporaryPath is null||job.RetiredPath is null)throw new DataValidationException("فایل آمادهٔ معتبر برای بازیابی موجود نیست.");
        using var backup=new ExclusiveWorkbook(PathInRoot(job.BackupPath));if(backup.Hash()!=job.BaseHash)throw new InvalidDataException("Recovery backup changed.");
        var path=PathInRoot(job.WorkbookPath);
        if(File.Exists(path))
        {
            using var current=new ExclusiveWorkbook(path);
            if(current.Hash()==job.OutputHash){ExcelPrototypeExporter.ValidatePackage(current.Stream,doc);return;}
            if(current.Hash()!=job.BaseHash)throw new DataValidationException("فایل مقصد تغییر کرده است؛ بازیابی چیزی را بازنویسی نکرد.");
            using var staged=new ExclusiveWorkbook(PathInRoot(job.TemporaryPath));if(staged.Hash()!=job.OutputHash)throw new InvalidDataException("Stage changed.");ExcelPrototypeExporter.ValidatePackage(staged.Stream,doc);
            current.RenameTo(PathInRoot(job.RetiredPath));staged.RenameTo(path);
        }
        else
        {
            using var retired=new ExclusiveWorkbook(PathInRoot(job.RetiredPath));if(retired.Hash()!=job.BaseHash)throw new InvalidDataException("Retired workbook changed.");
            using var staged=new ExclusiveWorkbook(PathInRoot(job.TemporaryPath));if(staged.Hash()!=job.OutputHash)throw new InvalidDataException("Stage changed.");ExcelPrototypeExporter.ValidatePackage(staged.Stream,doc);staged.RenameTo(path);
        }
    }
}

public sealed class ExcelSynchronizationApplication(IExcelPersistence store,IExcelTestArtifacts files,IWebExcelSource invoices)
{
    private static string Payload(string kind,long revision,object data)=>DraftStorageJson.Encode(new{Kind=kind,OriginalRevision=revision,Data=data});
    public ExcelOutcome Connect(Guid key,string actor,long revision,byte[] bytes,DateTimeOffset at)
        =>ConnectCore(key,actor,revision,Convert.ToHexString(SHA256.HashData(bytes)),()=>files.Connect(bytes),at);
    public ExcelOutcome Connect(Guid key,string actor,long revision,ExcelImportFile workbook,DateTimeOffset at)
        =>ConnectCore(key,actor,revision,workbook.Sha256,()=>files.Connect(workbook),at);
    private ExcelOutcome ConnectCore(Guid key,string actor,long revision,string sourceHash,Func<ExcelConnectionChange> connect,DateTimeOffset at)
    {
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new UnauthorizedAccessException();
        // Bind replay to exact uploaded bytes, not the newly generated server filename.
        var payload=Payload("Connect",revision,new{Sha256=sourceHash});
        using var gate=files.Lock();
        return store.Atomic(t=>{if(t.Replay(key,actor,payload) is {} replay)return replay;var state=t.Read();if(state.Settings.Revision!=revision)throw new ExcelStaleException();if(state.Jobs.Any(j=>j.Status!="Completed"&&(j.CurrentStatus!="Cancelled"||j.OutputHash is not null)))throw new DataValidationException("ابتدا همگام‌سازی ناتمام را بازیابی کنید.");var connection=connect();return t.Commit(key,actor,payload,new("Connect",revision,JsonSerializer.SerializeToElement(connection,DraftStorageJson.Options)),at);});
    }
    public ExcelOutcome Synchronize(Guid key,string actor,long originalRevision,ExcelSelection selected,bool recovery,DateTimeOffset at)
    {
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor))throw new UnauthorizedAccessException();
        var completionKey=new Guid(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.ToString("D")+"/complete"))[..16]);
        var request=Payload(recovery?"Recover":"Synchronize",originalRevision,selected);
        using var gate=files.Lock();
        var existing=store.Atomic(t=>new{Replay=t.Replay(completionKey,actor,request),State=t.Read()});
        if(existing.Replay is {} done)return done;
        if(existing.State.Settings.Revision!=originalRevision)throw new ExcelStaleException();
        var job=existing.State.Jobs.SingleOrDefault(j=>j.InvoiceId==selected.Id);
        if(job?.Status=="Completed"){files.VerifyCompleted(job,existing.State.Settings.WorkbookHash??throw new InvalidOperationException("Connection hash missing."));return new(existing.State.Settings.Revision,0,1,0,"Excel قبلاً کامل شده و دوباره اعتبارسنجی شد.");}
        if(job?.OutputHash is not null)
        {
            if(!recovery)throw new DataValidationException("کار آمادهٔ ناتمام موجود است؛ بازیابی صریح را انتخاب کنید.");
            return invoices.Read([selected],_=>{files.Recover(job);return Finish(completionKey,actor,request,originalRevision,job,at);});
        }
        if(recovery)throw new DataValidationException("کار آماده‌ای برای بازیابی وجود ندارد.");
        IExcelPreparedPublication? staged=null;
        try
        {
            return invoices.Read([selected],snapshot=>
            {
                var prepared=store.Atomic(t=>
                {
                    if(t.Replay(key,actor,request) is not null)throw new DataValidationException("نتیجهٔ آماده‌سازی قبلاً ثبت شده است؛ بازیابی صریح لازم است.");
                    var state=t.Read();if(state.Settings.Revision!=originalRevision)throw new ExcelStaleException();
                    staged=files.Prepare(state.Settings,snapshot.Documents.Single(),at);
                    return t.Commit(key,actor,request,new("SyncPrepare",originalRevision,JsonSerializer.SerializeToElement(staged.Job,DraftStorageJson.Options)),at);
                });
                staged!.Publish();return Finish(completionKey,actor,request,prepared.Revision,staged.Job,at);
            });
        }
        finally{staged?.Dispose();}
    }
    private ExcelOutcome Finish(Guid key,string actor,string payload,long revision,ExcelSyncRecord job,DateTimeOffset at)
        =>store.Atomic(t=>t.Replay(key,actor,payload)??t.Commit(key,actor,payload,new("SyncComplete",revision,JsonSerializer.SerializeToElement(job,DraftStorageJson.Options)),at));
}
