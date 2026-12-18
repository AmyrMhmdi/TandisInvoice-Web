using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.DemoTools;

public static class PortableDemo
{
    public static string Create(string projectRoot,string publishedApp,string packageRoot,bool historicalImport=false,string? historicalSource=null,bool historicalDetails=false)
    {
        if(historicalDetails && !historicalImport)throw new DataValidationException("Historical detail DEMO requires the historical summary extension.");
        if(historicalSource is not null && !historicalImport)throw new DataValidationException("Historical seed requires a newly provisioned historical-import DEMO.");
        projectRoot=Path.GetFullPath(projectRoot); publishedApp=Path.GetFullPath(publishedApp); packageRoot=Path.GetFullPath(packageRoot);
        if(Directory.Exists(packageRoot) || File.Exists(packageRoot)) throw new DataValidationException("پوشهٔ بسته از قبل وجود دارد؛ هیچ فایل قبلی بازنویسی نشد.");
        foreach(var dependency in new[]{"TandisInvoice.App.exe","coreclr.dll","hostfxr.dll","hostpolicy.dll","PresentationFramework.dll","e_sqlite3.dll"})
            if(!File.Exists(Path.Combine(publishedApp,dependency)) && !Directory.Exists(Path.Combine(publishedApp,dependency))) throw new DataValidationException("انتشار کامل و مستقل Windows x64 موجود نیست: "+dependency);
        Directory.CreateDirectory(packageRoot); var id=Guid.NewGuid().ToString("N");
        using(var marker=new FileStream(Path.Combine(packageRoot,PortablePaths.MarkerFile),FileMode.CreateNew,FileAccess.Write,FileShare.None)) JsonSerializer.Serialize(marker,new PortableMarker(1,id));
        if(historicalImport) HistoricalImportDemo.MarkNewPackage(packageRoot,id);
        if(historicalDetails)HistoricalDetailDemo.MarkNewPackage(packageRoot,id);
        var files=new ExcelPilotFiles(packageRoot); Directory.CreateDirectory(files.OutputDirectory);
        // Reference is read-only. Retain the new preparation copy, then operate only
        // inside this new package. No historical demo/workbook is reused or changed.
        var preparation=new ExcelPilotFiles(projectRoot).CreateWorkingCopy("Stage72-Preparation-"+id+".xlsx");
        var workbook=Path.Combine(files.OutputDirectory,"Presentation-DEMO.xlsx"); File.Copy(preparation,workbook,overwrite:false);
        var paths=new ApplicationPaths(Path.Combine(files.OutputDirectory,"Demo","Environment"),packageRoot,id);
        var first=checked(new ExcelInvoiceNumberReader().ReadUsedNumbers(workbook).Max()+1);
        SinglePcDemo.Seed(paths,files,workbook,first,concrete:true);
        var factory=new SqliteConnectionFactory(paths); var backups=new BackupRecoveryService(factory,files);
        if(historicalImport) HistoricalImportDemo.InitializeNewDemo(factory);
        if(historicalDetails)HistoricalDetailDemo.InitializeNewDemo(factory);
        backups.SaveOptions(new(Path.Combine(packageRoot,"Backups")));
        if(historicalSource is not null)
        {
            // Only this brand-new package can receive the explicit fictional seed.
            // Use the normal validated import and verified backup workflow.
            var history=new SqliteHistoricalSummaryStore(factory,files);var plan=history.Prepare(historicalSource);var result=history.Import(plan);
            if(result.Errors!=0 || result.Conflicts!=0 || result.Imported!=plan.Preview.Rows.Count)throw new DataValidationException(result.Report+string.Join("\n",result.Details));
            var unified=new SqliteInvoiceSummaryReader(factory).List();
            if(unified.Duplicates!=0 || unified.Rows.Count!=plan.Preview.Rows.Count+3 || unified.ValidTotal!=plan.Preview.ValidTotal+new SqliteInvoiceStore(factory).List().Where(i=>i.Status==InvoiceStatus.Issued).Sum(i=>(decimal)i.TotalRials))throw new DataValidationException("Unified DEMO verification failed.");
        }
        var backup=backups.Create(); backups.Verify(backup.Directory);
        var app=Path.Combine(packageRoot,"App"); Directory.CreateDirectory(app);
        foreach(var file in Directory.EnumerateFiles(publishedApp,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(publishedApp,file);
            if(relative.EndsWith(".pdb",StringComparison.OrdinalIgnoreCase)) continue;
            if(relative=="TandisInvoice.App.exe") relative="TandisInvoice-DEMO.exe";
            var target=Path.Combine(app,relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file,target,overwrite:false);
        }
        DemoEnvironment.Write(Path.Combine(app,DemoEnvironment.BindingFileName),factory,files);
        File.WriteAllText(Path.Combine(packageRoot,"Start-DEMO.cmd"),"@echo off\r\nstart \"TandisInvoice DEMO\" \"%~dp0App\\TandisInvoice-DEMO.exe\"\r\n");
        File.Copy(Path.Combine(projectRoot,"PORTABLE-DEMO-GUIDE.md"),Path.Combine(packageRoot,"DEMO-GUIDE.md"),overwrite:false);
        return packageRoot;
    }
    public static void VerifyMoved(string packageRoot)
    {
        var files=new ExcelPilotFiles(packageRoot);
        var demo=DemoEnvironment.Open(Path.Combine(packageRoot,"App",DemoEnvironment.BindingFileName),files);
        new DatabaseInitializer(demo.Paths).Initialize(); var factory=new SqliteConnectionFactory(demo.Paths);
        var store=new SqliteInvoiceStore(factory,files); var draft=store.List().Single(i=>i.Status==InvoiceStatus.Draft);
        var preview=store.PreviewIssue(store.Get(draft.Id));
        var sync=new ExcelSynchronization(factory,files,demo.WorkbookPath);
        if(!sync.Connection().IsReady) throw new DataValidationException("فایل کاری پس از جابه‌جایی معتبر نیست.");
        var backups=new BackupRecoveryService(factory,files);
        foreach(var backup in Directory.GetDirectories(backups.Options().Destination,"TandisBackup-*")) backups.Verify(backup);
        Console.WriteLine($"Moved portable package verified. Proposed number: {preview.InvoiceNumber}; invoices: {store.List().Count}; workbook and backups validated.");
    }
}
