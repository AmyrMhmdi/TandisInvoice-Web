using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Infrastructure;

internal static class ProductionStorage
{
    internal static string ResolveRoot(string localData, string applicationDirectory)
    {
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData))
            throw new DataValidationException("مسیر محلی داده‌های کاربر معتبر نیست؛ راه‌اندازی متوقف شد.");
        var legacy = Path.GetFullPath(Path.Combine(localData, "TandisInvoice"));
        var root = Path.Combine(legacy, "Production");
        DeploymentPolicy.RequireLocal(root);
        var install = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationDirectory));
        if (root.Equals(install, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(install + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new DataValidationException("پوشهٔ دادهٔ تولیدی باید خارج از پوشهٔ نصب برنامه باشد.");
        if (File.Exists(Path.Combine(legacy, "Data", "company.db")))
            throw new DataValidationException("پایگاه دادهٔ قبلی موجود است؛ برای جلوگیری از ایجاد پایگاه موازی، راه‌اندازی متوقف شد. انتقال خودکار انجام نمی‌شود؛ با پشتیبانی هماهنگ کنید.");
        return root;
    }

    // Never migrate, seed, rebind or repair an existing production database on startup.
    internal static void ValidateExisting(ApplicationPaths paths)
    {
        BackupPackage.ValidateDatabase(paths.DatabasePath);
        using var connection = BackupPackage.OpenDatabase(paths.DatabasePath);
        _=BusinessWorkflowMigration.HasSchema(connection); // Optional v1; reject unknown newer extensions without migration.
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Mode FROM DeploymentState WHERE Id=1";
        if (command.ExecuteScalar() is not string mode || mode is not ("Unconfigured" or "Active") ||
            DeploymentPolicy.IsRestricted(connection, paths) ||
            File.Exists(Path.Combine(paths.RootDirectory, "RecoveryReview.json")) ||
            !ProductCategoryMigration.HasSchema(connection) || !ProductSstidMigration.HasSchema(connection) ||
            !InvoiceRevisionEnvironment.IsNormalSchema(connection))
            throw new DataValidationException("پایگاه موجود برای راه‌اندازی تولیدی معتبر نیست؛ هیچ انتقال یا تغییر داده‌ای انجام نشد. با پشتیبانی تماس بگیرید.");
    }
}
