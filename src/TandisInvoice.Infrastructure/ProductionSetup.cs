using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Infrastructure;

public sealed record ProductionSetupAcknowledgements(bool DesignatedHost, bool NoExistingCompanyData);
public enum ProductionStartupState { Fresh, Ready, WorkflowDisabled }

// Only a new private sibling is initialized. Publication never replaces an existing root.
public sealed class ProductionSetup
{
    internal Action<string>? Checkpoint {get;set;}
    private sealed record Receipt(int Format,string DatabaseId,string Host,string Root,bool DesignatedHost,bool NoExistingCompanyData);
    private static DataValidationException Blocked()=>new("داده یا پوشهٔ نصب قبلی/مبهم موجود است؛ راه‌اندازی تازه مجاز نیست. هیچ داده‌ای تغییر نکرد. برای بررسی و انتقال کنترل‌شده یا بازیابی با پشتیبانی هماهنگ کنید؛ فایل‌ها را حذف نکنید.");

    // Read-only preflight for ordinary GUI startup. Never creates, adopts or upgrades data.
    public ProductionStartupState Inspect(ApplicationPaths paths)
    {
        if(!paths.IsProduction || paths.PortableRoot is not null)throw Blocked();
        DeploymentPolicy.RequireLocal(paths.DatabasePath);
        if(File.Exists(paths.DatabasePath))
        {
            ProductionStorage.ValidateExisting(paths);
            using var db=BackupPackage.OpenDatabase(paths.DatabasePath);using var q=db.CreateCommand();
            q.CommandText="SELECT Mode FROM DeploymentState WHERE Id=1";
            // An old unconfigured database is not proof of a genuinely fresh installation.
            if((string?)q.ExecuteScalar()!="Active")throw Blocked();
            return BusinessWorkflowMigration.HasSchema(db) ? ProductionStartupState.Ready : ProductionStartupState.WorkflowDisabled;
        }
        CheckDestination(paths,Path.GetDirectoryName(paths.RootDirectory)!);
        if(Path.Exists(paths.RootDirectory))throw Blocked();
        return ProductionStartupState.Fresh;
    }

    public ApplicationPaths Initialize(ApplicationPaths paths,ProductionSetupAcknowledgements acknowledgements)
    {
        if(!paths.IsProduction || paths.PortableRoot is not null || !acknowledgements.DesignatedHost || !acknowledgements.NoExistingCompanyData)
            throw new DataValidationException("راه‌اندازی تولیدی فقط با تأیید صریح رایانه/حساب اصلی و نبود دادهٔ قبلی شرکت مجاز است.");
        DeploymentPolicy.RequireLocal(paths.DatabasePath);
        var company=Path.GetDirectoryName(paths.RootDirectory)!;
        var localData=Path.GetDirectoryName(company)!;
        Directory.CreateDirectory(localData);
        // All setup invocations for this user serialize, including first publication.
        var gatePath=Path.Combine(localData,".TandisInvoice.production-setup.lock");DeploymentPolicy.RequireLocal(gatePath);
        using var gate=new FileStream(gatePath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        CheckDestination(paths,company);
        if(Directory.Exists(paths.RootDirectory))
        {
            // Idempotent only for this workflow's already published, host/root-bound installation.
            try {ProductionStorage.ValidateExisting(paths);}
            catch(Exception error) when(error is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or DataValidationException) {throw Blocked();}
            using var db=BackupPackage.OpenDatabase(paths.DatabasePath);using var q=db.CreateCommand();
            q.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1 AND Mode='Active'";
            var id=q.ExecuteScalar() as string;
            q.CommandText="SELECT DetailsJson FROM AuditLogs WHERE EntityType='Deployment' AND EntityId=$id AND Action='ProductionSetupCompleted'";
            q.Parameters.AddWithValue("$id",id ?? "");
            using var reader=q.ExecuteReader();
            if(!reader.Read() || reader.IsDBNull(0) || reader.GetString(0)!=JsonSerializer.Serialize(new Receipt(1,id!,Environment.MachineName,paths.RootDirectory,true,true)) || reader.Read())throw Blocked();
            return paths;
        }
        var stage=new ApplicationPaths(Path.Combine(localData,".TandisInvoice-setup-"+Guid.NewGuid().ToString("N")));
        // Reserve exclusively. Abandoned attempts are retained and NEVER opened or resumed on retry.
        if(Path.Exists(stage.RootDirectory))throw Blocked();
        stage.EnsureDirectories();
        DeploymentPolicy.RequireLocal(stage.DatabasePath);
        using(var reservation=new FileStream(stage.DatabasePath,FileMode.CreateNew,FileAccess.Write,FileShare.None))reservation.Flush(true);
        Checkpoint?.Invoke("StageCreated");
        new DatabaseInitializer(stage) {BeforeCommit=()=>Checkpoint?.Invoke("BeforeSchemaCommit")}.Initialize();
        Checkpoint?.Invoke("SchemaReady");
        using(var db=new SqliteConnectionFactory(stage).OpenConnection())
        using(var tx=db.BeginTransaction(deferred:false))
        using(var q=db.CreateCommand())
        {
            BusinessWorkflowMigration.ApplySchema(db,tx);
            q.Transaction=tx;q.CommandText="SELECT DatabaseId FROM DeploymentState WHERE Id=1 AND Mode='Unconfigured'";
            var id=q.ExecuteScalar() as string ?? throw Blocked();
            // The private attempt is non-issuing both before and after this commit: its
            // Active binding points only to the as-yet unpublished final root.
            q.CommandText="UPDATE DeploymentState SET Mode='Active',DataRoot=$root WHERE Id=1 AND Mode='Unconfigured'";
            q.Parameters.AddWithValue("$root",paths.RootDirectory);if(q.ExecuteNonQuery()!=1)throw Blocked();
            q.Parameters.Clear();q.CommandText="INSERT INTO AuditLogs(EntityType,EntityId,Action,Actor,DetailsJson) VALUES('Deployment',$id,'ProductionSetupCompleted',$actor,$receipt)";
            q.Parameters.AddWithValue("$id",id);q.Parameters.AddWithValue("$actor",Environment.UserName);
            q.Parameters.AddWithValue("$receipt",JsonSerializer.Serialize(new Receipt(1,id,Environment.MachineName,paths.RootDirectory,true,true)));
            q.ExecuteNonQuery();Checkpoint?.Invoke("BeforeAuthorizationCommit");tx.Commit();
        }
        BackupPackage.ValidateDatabase(stage.DatabasePath);
        CheckDestination(paths,company);if(Directory.Exists(paths.RootDirectory))throw Blocked();
        Directory.CreateDirectory(company);
        Checkpoint?.Invoke("BeforePublish");
        CheckDestination(paths,company);
        Directory.Move(stage.RootDirectory,paths.RootDirectory);
        Checkpoint?.Invoke("Published");
        return paths;
    }

    private static void CheckDestination(ApplicationPaths paths,string company)
    {
        DeploymentPolicy.RequireLocal(paths.DatabasePath);
        if(File.Exists(paths.RootDirectory) || Directory.Exists(company) && Directory.EnumerateFileSystemEntries(company)
            .Any(entry=>!string.Equals(entry,paths.RootDirectory,StringComparison.OrdinalIgnoreCase)))throw Blocked();
    }
}
