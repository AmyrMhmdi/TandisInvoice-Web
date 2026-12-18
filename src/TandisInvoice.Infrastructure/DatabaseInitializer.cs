using TandisInvoice.Core;

namespace TandisInvoice.Infrastructure;

public sealed class DatabaseInitializer(ApplicationPaths paths, bool pilot = false) : IDatabaseInitializer
{
    internal Action? BeforeCommit {get;set;}
    public void Initialize()
    {
        DeploymentPolicy.RequireLocal(paths.RootDirectory);
        if (paths.IsProduction && pilot)
            throw new InvalidOperationException("TEST cannot use production storage.");
        if (paths.IsProduction) DeploymentPolicy.RequireLocal(paths.DatabasePath);
        if (paths.IsProduction && !File.Exists(paths.DatabasePath) &&
            new[] { "-wal", "-shm", "-journal" }.Any(suffix => File.Exists(paths.DatabasePath + suffix)))
            throw new InvalidOperationException("فایل‌های بازیابی پایگاه داده موجود است؛ ایجاد پایگاه تازه متوقف شد. با پشتیبانی تماس بگیرید.");
        if (File.Exists(paths.DatabasePath))
        {
            if (paths.IsProduction)
            {
                ProductionStorage.ValidateExisting(paths);
                return;
            }
            using var existing=new SqliteConnectionFactory(paths).OpenConnection();
            if (DeploymentPolicy.IsRestricted(existing,paths))
            {
                using var verify=existing.CreateCommand(); verify.CommandText="PRAGMA user_version";
                if (Convert.ToInt64(verify.ExecuteScalar())!=7) throw new InvalidOperationException("Recovery review requires schema 7.");
                verify.CommandText="PRAGMA integrity_check"; if ((string?)verify.ExecuteScalar()!="ok") throw new InvalidOperationException("Recovery database integrity failed.");
                return;
            }
        }
        if (paths.IsProduction)
            throw new DataValidationException("نصب تولیدی هنوز راه‌اندازی نشده است؛ فقط برای نصب کاملاً تازه روی رایانهٔ تعیین‌شده، برنامه را با --setup-production اجرا کنید. برای دادهٔ قبلی از پشتیبانی و مسیر بازیابی استفاده کنید.");
        paths.EnsureDirectories();
        using var connection = new SqliteConnectionFactory(paths).OpenConnection();
        // SQLite table replacement requires foreign keys off before BEGIN. The complete database is
        // checked before COMMIT, and every ordinary application connection still enables foreign keys.
        using (var foreignKeys = connection.CreateCommand())
        { foreignKeys.CommandText = "PRAGMA foreign_keys=OFF"; foreignKeys.ExecuteNonQuery(); }
        // IMMEDIATE serializes schema checks and migration across simultaneous launches.
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar());
        var fresh = version == 0;
        if (version > 7)
            throw new InvalidOperationException("This database requires a newer version of TandisInvoice.");
        if (version == 0)
        {
            command.CommandText = InitialSchema.Sql;
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
            version = 1;
        }
        if (version == 1)
        {
            UnitsMigration.Apply(connection, transaction);
            command.CommandText = "PRAGMA user_version = 2;";
            command.ExecuteNonQuery();
            version = 2;
        }
        if (version == 2)
        {
            InvoiceMigration.Apply(connection, transaction);
            command.CommandText = "PRAGMA user_version=3";
            command.ExecuteNonQuery();
            version = 3;
        }
        if (version == 3)
        {
            ProposedNumberMigration.Apply(connection, transaction);
            command.CommandText = "PRAGMA user_version=4";
            command.ExecuteNonQuery();
            version = 4;
        }
        if (version == 4)
        {
            CancellationMigration.Apply(connection, transaction);
            command.CommandText = "PRAGMA user_version=5";
            command.ExecuteNonQuery();
            version = 5;
        }
        if (version == 5)
        {
            ExcelSyncMigration.Apply(connection, transaction);
            command.CommandText = "PRAGMA user_version=6";
            command.ExecuteNonQuery();
            version = 6;
        }
        if (version == 6)
        {
            DeploymentPolicy.Migrate(connection,transaction,paths,pilot ? "Pilot" : fresh ? "Unconfigured" : "Active");
            command.CommandText="PRAGMA user_version=7"; command.ExecuteNonQuery();
        }
        ProductCategoryMigration.Apply(connection, transaction);
        ProductSstidMigration.Apply(connection, transaction);
        InvoiceRevisionEnvironment.Apply(connection, transaction);
        command.CommandText = "PRAGMA foreign_key_check";
        using (var violations = command.ExecuteReader())
            if (violations.Read()) throw new InvalidOperationException("Database foreign-key validation failed; migration rolled back.");
        BeforeCommit?.Invoke();transaction.Commit();
    }
}
