using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Backup.BackupPackage;

namespace TandisInvoice.Infrastructure.Backup;

// Publication is a same-volume, no-overwrite directory rename. Never edits a live DB.
public sealed class RecoveryActivation
{
    internal Action<string>? Checkpoint {get;set;}
    internal sealed record Context(int Format,string DatabaseId,string Root,string Mode,string BackupDate,string ManifestSha256,long NextNumber,string Actor,string Host,string ActivatedAt,bool OldMachineStopped,bool ReconciliationAcknowledged,bool ReconciliationVerified,string? PreviousBackupDestination,IReadOnlyList<BackupFile> Artifacts);
    private static void EmptyDestination(string destination,string backup)
    {
        DeploymentPolicy.RequireLocal(destination);ExcelPilotFiles.CheckPath(destination);
        if(Directory.Exists(destination) || File.Exists(destination))throw new DataValidationException("مقصد باید پوشه‌ای تازه و هنوز ایجادنشده باشد؛ هیچ نصب موجود، حتی نصب خالی، جایگزین نمی‌شود.");
        var parent=Path.GetDirectoryName(destination);if(parent is null || !Directory.Exists(parent))throw new DataValidationException("پوشهٔ والد مقصد باید موجود باشد.");
        for(var p=new DirectoryInfo(parent);p is not null;p=p.Parent)
            if(File.Exists(Path.Combine(p.FullName,"manifest.sha256")) || File.Exists(Path.Combine(p.FullName,"Data","company.db")) || File.Exists(Path.Combine(p.FullName,PortablePaths.MarkerFile)))
                throw new DataValidationException("مقصد نباید داخل نصب یا بستهٔ پشتیبان موجود باشد.");
        if(destination.StartsWith(backup+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new DataValidationException("مقصد داخل پشتیبان مجاز نیست.");
    }
    public RecoveryActivationPlan Prepare(string backupDirectory,string destinationRoot)
    {
        var backup=Path.GetFullPath(backupDirectory);var destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot));EmptyDestination(destination,backup);
        var manifest=ReadVerified(backup);if(manifest.Purpose!="Full")throw new DataValidationException("فعال‌سازی فقط از پشتیبان کاملِ نصب اصلی مجاز است؛ checkpoint یا خروجی محیط بررسی کافی نیست.");
        using var db=OpenDatabase(Resolve(backup,"database/company.db"));
        using var q=db.CreateCommand();q.CommandText="SELECT Mode,HostName FROM DeploymentState WHERE Id=1";
        string mode;using(var r=q.ExecuteReader())
        {if(!r.Read() || r.GetString(0) is not ("Active" or "Pilot") || r.GetString(1)=="PORTABLE-PILOT")throw new DataValidationException("از پشتیبان کامل نصب اصلی استفاده کنید؛ محیط بررسی یا DEMO قابل حمل فعال نمی‌شود.");mode=r.GetString(0);}
        var numbers=InvoiceNumbers.RecoverySequence(db);
        return new(backup,destination,Hash(Path.Combine(backup,"manifest.json")),manifest.DatabaseId,manifest.CreatedAt,mode,numbers.Next,numbers.Invoices,numbers.History);
    }
    public ApplicationPaths Activate(RecoveryActivationPlan approved,RecoveryAcknowledgements acknowledgements)
    {
        if(!acknowledgements.Activate || !acknowledgements.OldMachineStopped || !acknowledgements.PostBackupInvoicesReconciled)
            throw new DataValidationException("فعال‌سازی، توقف صدور مبدأ و تطبیق سوابق پس از پشتیبان باید صریحاً تأیید شوند؛ این تأییدها مدرک تطبیق نیستند.");
        var current=Prepare(approved.BackupDirectory,approved.DestinationRoot);if(current!=approved)throw new DataValidationException("پشتیبان یا طرح فعال‌سازی تغییر کرده است؛ دوباره بررسی و تأیید کنید.");
        var target=new ApplicationPaths(current.DestinationRoot);var parent=Path.GetDirectoryName(target.RootDirectory)!;
        var temporary=Path.Combine(parent,"."+Path.GetFileName(target.RootDirectory)+".recovery-"+Guid.NewGuid().ToString("N"));
        var held=new List<FileStream>();
        try
        {
            var manifest=ReadVerified(current.BackupDirectory);
            foreach(var path in manifest.Files.Select(f=>Resolve(current.BackupDirectory,f.RelativePath)).Append(Path.Combine(current.BackupDirectory,"manifest.json")).Append(Path.Combine(current.BackupDirectory,"manifest.sha256")))
                held.Add(new(path,FileMode.Open,FileAccess.Read,FileShare.Read));
            if(Prepare(current.BackupDirectory,current.DestinationRoot)!=current)throw new DataValidationException("پشتیبان پس از تأیید تغییر کرد.");
            Directory.CreateDirectory(temporary);
            var restored=RestoreReview.Create(new ApplicationPaths(temporary),current.BackupDirectory,Checkpoint,target.RootDirectory);
            var stage=restored.RootDirectory;var database=Path.Combine(stage,"Data","company.db");
            var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(stage,"RecoveryFiles.json")),Json)!;
            var artifacts=manifest.Files.Where(f=>f.Kind!="Database").Select(f=>f with {OriginalPath=mapping[f.OriginalPath]}).ToArray();
            foreach(var file in artifacts)
            {
                var physical=Resolve(stage,Path.GetRelativePath(target.RootDirectory,file.OriginalPath).Replace('\\','/'));
                if(Hash(physical)!=file.Sha256)throw new DataValidationException("فایل نگاشت‌شده پیش از انتشار تغییر کرده است.");
            }
            Context context;
            using(var db=OpenDatabase(database,true))using(var tx=db.BeginTransaction())using(var q=db.CreateCommand())
            {
                var numbers=InvoiceNumbers.RecoverySequence(db,tx);if(numbers.Next!=current.NextNumber)throw new DataValidationException("شمارهٔ بعدی پس از آماده‌سازی تغییر کرده است.");
                q.Transaction=tx;q.CommandText="SELECT Destination FROM BackupPreferences WHERE Id=1";var previous=q.ExecuteScalar() as string;
                context=new(1,current.DatabaseId,target.RootDirectory,current.Mode,current.BackupDate,current.ManifestSha256,current.NextNumber,Environment.UserName,Environment.MachineName,DateTimeOffset.UtcNow.ToString("O"),true,true,false,previous,artifacts);
                q.CommandText="UPDATE CompanySettings SET NextInvoiceNumber=$next WHERE Id=1";q.Parameters.AddWithValue("$next",current.NextNumber);if(q.ExecuteNonQuery()!=1)throw new DataValidationException("تنظیمات شرکت در پشتیبان کامل نیست.");
                q.Parameters.Clear();q.CommandText="UPDATE DeploymentState SET Mode=$mode,HostName=$host,DataRoot=$root WHERE Id=1 AND Mode='RestoreReview'";
                q.Parameters.AddWithValue("$mode",current.Mode);q.Parameters.AddWithValue("$host",Environment.MachineName);q.Parameters.AddWithValue("$root",target.RootDirectory);if(q.ExecuteNonQuery()!=1)throw new DataValidationException("وضعیت کپی آمادهٔ فعال‌سازی نیست.");
                q.Parameters.Clear();q.CommandText="UPDATE BackupPreferences SET Destination=$destination WHERE Id=1";q.Parameters.AddWithValue("$destination",target.BackupDirectory);q.ExecuteNonQuery();
                q.Parameters.Clear();q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES('Deployment',$id,'RecoveryActivated',$actor,$json)";
                q.Parameters.AddWithValue("$id",current.DatabaseId);q.Parameters.AddWithValue("$actor",Environment.UserName);q.Parameters.AddWithValue("$json",JsonSerializer.Serialize(context,Json));q.ExecuteNonQuery();Checkpoint?.Invoke("BeforeActivationCommit");tx.Commit();
            }
            ValidateDatabase(database);
            File.Delete(Path.Combine(stage,"RecoveryReview.json")); // Only our private, unpublished copy.
            BackupRecoveryService.WriteFlushed(Path.Combine(stage,"RecoveryActivation.json"),JsonSerializer.Serialize(context,Json));
            BackupRecoveryService.WriteFlushed(Path.Combine(stage,"ActivationWarning.txt"),"تأیید اپراتور مدرک تطبیق نیست. ممکن است فاکتورهای پس از تاریخ پشتیبان در این داده‌ها موجود نباشند. مبدأ باید صدور را متوقف نگه دارد. Excel بازیابی‌شده آرشیو است؛ صدور فقط در SQLite انجام می‌شود.");
            EmptyDestination(target.RootDirectory,current.BackupDirectory);Checkpoint?.Invoke("BeforeActivationPublish");
            Directory.Move(stage,target.RootDirectory);return target;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException or JsonException)
        {throw new DataValidationException("فعال‌سازی کامل نشد؛ مقصد موجود جایگزین نشد و پشتیبان اصلی محفوظ است. "+e.Message);}
        finally
        {
            foreach(var file in held)file.Dispose();
            // Checked generated sibling only. Failure after publication cannot turn a
            // successful atomic rename into a reported activation failure.
            if(Path.GetDirectoryName(Path.GetFullPath(temporary))==parent && Path.GetFileName(temporary).StartsWith("."+Path.GetFileName(target.RootDirectory)+".recovery-",StringComparison.Ordinal))
                try {if(Directory.Exists(temporary))Directory.Delete(temporary,true);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Trace.TraceWarning("Recovery workspace retained: {0}",e.Message);}
        }
    }
    internal static Context? ReadContext(SqliteConnection db,ApplicationPaths paths)
    {
        using var q=db.CreateCommand();q.CommandText="SELECT DetailsJson FROM AuditLogs WHERE Action='RecoveryActivated' AND EntityType='Deployment' ORDER BY Id DESC LIMIT 1";
        if(q.ExecuteScalar() is not string json)return null;
        // Review copies retain the old activation audit as historical evidence.
        q.CommandText="SELECT Mode,DatabaseId,HostName,DataRoot FROM DeploymentState WHERE Id=1";
        using var r=q.ExecuteReader();if(!r.Read())throw new DataValidationException("وضعیت استقرار موجود نیست.");if(r.GetString(0)=="RestoreReview")return null;
        var context=JsonSerializer.Deserialize<Context>(json,Json) ?? throw new DataValidationException("ممیزی بازیابی معتبر نیست.");
        if(context.Format!=1 || !string.Equals(context.Root,paths.RootDirectory,StringComparison.OrdinalIgnoreCase) || context.DatabaseId!=r.GetString(1) || !string.Equals(context.Host,Environment.MachineName,StringComparison.OrdinalIgnoreCase) || !string.Equals(r.GetString(2),context.Host,StringComparison.OrdinalIgnoreCase) || !string.Equals(r.GetString(3),context.Root,StringComparison.OrdinalIgnoreCase) || r.GetString(0)!=context.Mode)
            throw new DataValidationException("محل یا رایانهٔ نصب بازیابی‌شده با ممیزی فعال‌سازی مطابقت ندارد.");
        return context;
    }
    public static ApplicationPaths OpenPaths(string root)
    {
        var paths=new ApplicationPaths(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));DeploymentPolicy.RequireLocal(paths.RootDirectory);ExcelPilotFiles.CheckPath(paths.DatabasePath);ValidateDatabase(paths.DatabasePath);
        using var db=OpenDatabase(paths.DatabasePath);if(ReadContext(db,paths) is null)throw new DataValidationException("این پوشه از گردش‌کار فعال‌سازی بازیابی ایجاد نشده است.");return paths;
    }
    public static string? Mode(ApplicationPaths paths)
    {using var db=new SqliteConnectionFactory(paths).OpenConnection();return ReadContext(db,paths)?.Mode;}
    internal static void GuardLegacyExcel(SqliteConnectionFactory factory)
    {if(Mode(factory.Paths) is not null)throw new DataValidationException("Excel بازیابی‌شده آرشیو است؛ اتصال یا همگام‌سازی قدیمی در نصب بازیابی‌شده فعال نمی‌شود. صدور در SQLite ادامه دارد.");}
}
