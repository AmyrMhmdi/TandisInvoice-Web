using System.Text.Json;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Infrastructure;

// Explicit schema-7 additive upgrade; neither startup nor installer invokes it automatically.
public sealed class ProductionWorkflowUpgrade(SqliteConnectionFactory factory,IBackupRecovery? backupService=null)
{
    internal Action<string>? Checkpoint {get;set;}
    private static long Version(SqliteConnection db,SqliteTransaction? tx=null)
    {using var q=db.CreateCommand();q.Transaction=tx;q.CommandText="PRAGMA data_version";return Convert.ToInt64(q.ExecuteScalar());}
    public string Enable(bool confirmed)
    {
        if(!confirmed)throw new DataValidationException("فعال‌سازی حساب‌های متعدد و وضعیت مؤدیان به تأیید صریح و پشتیبان معتبر نیاز دارد.");
        ProductionStorage.ValidateExisting(factory.Paths);
        using var db=factory.OpenConnection(createIfMissing:false);
        BusinessWorkflowMigration.RequireProduction(db,factory);
        if(BusinessWorkflowMigration.HasSchema(db))return "";
        var lockPath=Path.Combine(factory.Paths.RootDirectory,"workflow-upgrade.lock");DeploymentPolicy.RequireLocal(lockPath);
        using var gate=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var version=Version(db);
        var backups=backupService ?? new BackupRecoveryService(factory);
        var backup=backupService is null?((BackupRecoveryService)backups).CreatePreservingExisting():backups.Create();
        backups.Verify(backup.Directory);
        var manifest=BackupPackage.ReadVerified(backup.Directory);
        using(var q=db.CreateCommand())
        {
            q.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1";
            if(manifest.Purpose!="Full" || manifest.DatabaseId!=(string?)q.ExecuteScalar() || !string.Equals(manifest.SourceRoot,factory.Paths.RootDirectory,StringComparison.OrdinalIgnoreCase))
                throw new DataValidationException("پشتیبان کامل به همین پایگاه و مسیر تعلق ندارد؛ ارتقا انجام نشد.");
        }
        var seal=BackupPackage.Hash(Path.Combine(backup.Directory,"manifest.json"));
        Checkpoint?.Invoke("BackupVerified");
        using var tx=db.BeginTransaction(deferred:false);
        if(Version(db,tx)!=version)throw new DataValidationException("داده پس از آماده‌سازی پشتیبان تغییر کرد؛ بدون ثبت تغییرات ارتقا، دوباره تلاش کنید.");
        if(BusinessWorkflowMigration.HasSchema(db,tx))return "";
        BusinessWorkflowMigration.ApplySchema(db,tx);Checkpoint?.Invoke("Schema");
        using(var q=db.CreateCommand())
        {
            q.Transaction=tx;q.CommandText="PRAGMA foreign_key_check";using(var r=q.ExecuteReader())if(r.Read())throw new DataValidationException("اعتبارسنجی ارتقا ناموفق بود؛ تغییرات برگردانده شدند.");
            q.CommandText="PRAGMA integrity_check";if((string?)q.ExecuteScalar()!="ok")throw new DataValidationException("تمامیت پایگاه تأیید نشد؛ ارتقا برگردانده شد.");
            q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES('Workflow','1','ProductionWorkflowEnabled',$actor,$details)";
            q.Parameters.AddWithValue("$actor",Environment.UserName);
            q.Parameters.AddWithValue("$details",JsonSerializer.Serialize(new {Schema=7,WorkflowVersion=1,Backup=backup.Directory,BackupManifestSha256=seal}));q.ExecuteNonQuery();
        }
        Checkpoint?.Invoke("BeforeCommit");tx.Commit();Checkpoint?.Invoke("Committed");return backup.Directory;
    }
}
