using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.DemoTools;

public static class HistoricalImportValidation
{
    // Explicit developer acceptance run. Always provisions a brand-new isolated
    // database; never accepts an existing database root or activates a restore.
    public static void Run(string projectRoot,string source)
    {
        var root=Path.Combine(new ExcelPilotFiles(projectRoot).OutputDirectory,"HistoricalImportValidation-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);var id=Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(root,PortablePaths.MarkerFile),JsonSerializer.Serialize(new PortableMarker(1,id)));HistoricalImportDemo.MarkNewPackage(root,id);
        var paths=new ApplicationPaths(Path.Combine(root,"TestOutput","Demo","Environment"),root,id);new DatabaseInitializer(paths,pilot:true).Initialize();
        var factory=new SqliteConnectionFactory(paths);HistoricalImportDemo.InitializeNewDemo(factory);
        var masters=new SqliteMasterDataStore(factory);masters.SaveCompanySettings(new() {CompanyName="آزمایش واردکردن — فقط DEMO",NextInvoiceNumber=2129});
        var files=new ExcelPilotFiles(root);var backups=new BackupRecoveryService(factory,files);backups.SaveOptions(new(Path.Combine(root,"Backups")));
        var store=new SqliteHistoricalSummaryStore(factory,files);var plan=store.Prepare(source);var imported=store.Import(plan);
        if(imported.Errors!=0 || imported.Conflicts!=0 || imported.Imported!=plan.Preview.Rows.Count)throw new DataValidationException(imported.Report+string.Join("\n",imported.Details));
        var retry=store.Import(store.Prepare(source));if(retry.Skipped!=imported.Imported || retry.Errors!=0 || retry.Conflicts!=0)throw new DataValidationException("Reimport verification failed.");
        var stored=new SqliteHistoricalSummaryStore(factory,files).List();
        if(stored.Rows.Count!=plan.Preview.Rows.Count || stored.Cancelled!=plan.Preview.Cancelled || stored.ValidTotal!=plan.Preview.ValidTotal || masters.GetCompanySettings().NextInvoiceNumber!=2129 || new SqliteInvoiceStore(factory).List().Count!=0)throw new DataValidationException("Persistence/numbering isolation verification failed.");
        var backup=backups.Create();var review=backups.RestoreIsolated(backup.Directory);var restored=new SqliteHistoricalSummaryStore(new(RestoreReview.OpenPaths(review.RootDirectory)));
        if(restored.CanImport || restored.List().Rows.Count!=stored.Rows.Count || restored.List().ValidTotal!=stored.ValidTotal || restored.List().Cancelled!=stored.Cancelled)throw new DataValidationException("Read-only recovery verification failed.");
        if(store.Prepare(source).SourceSha256!=plan.SourceSha256)throw new DataValidationException("Source preservation failed.");
        Console.WriteLine(JsonSerializer.Serialize(new {Root=root,Database=paths.DatabasePath,imported.Imported,ReimportSkipped=retry.Skipped,stored.Cancelled,stored.NonCancelled,stored.ValidTotal,NextInvoiceNumber=2129,CompleteInvoices=0,VerifiedBackup=backup.Directory,ReadOnlyRestore=review.RootDirectory,SourceSha256=plan.SourceSha256},new JsonSerializerOptions {WriteIndented=true}));
    }
}
