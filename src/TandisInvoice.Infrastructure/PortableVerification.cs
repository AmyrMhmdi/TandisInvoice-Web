using System.Runtime.InteropServices;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Infrastructure;

public static class PortableVerification
{
    // Release-validation entry point: no windows, financial writes or fallback DB.
    public static void Run(DemoBinding demo,string applicationDirectory)
    {
        if(demo.PortableRoot is null || RuntimeInformation.ProcessArchitecture!=Architecture.X64) throw new DataValidationException("Portable Windows x64 package required.");
        var runtime=PortablePaths.Relative(demo.PortableRoot,RuntimeEnvironment.GetRuntimeDirectory());
        var factory=new SqliteConnectionFactory(demo.Paths); var files=new ExcelPilotFiles(demo.PortableRoot);
        var sync=new ExcelSynchronization(factory,files,demo.WorkbookPath);
        if(DeploymentPolicy.IsRestricted(factory) || !sync.Connection().IsReady) throw new DataValidationException("Portable binding/workbook validation failed.");
        var store=new SqliteInvoiceStore(factory,files); var invoices=store.List();
        var draft=invoices.FirstOrDefault(i=>i.Status==InvoiceStatus.Draft);
        if(draft is not null) store.PreviewIssue(store.Get(draft.Id));
        var backups=new BackupRecoveryService(factory,files); var sets=Directory.GetDirectories(backups.Options().Destination,"TandisBackup-*");
        foreach(var backup in sets) backups.Verify(backup);
        var report=new {Success=true,Architecture="X64",Runtime=runtime,Database=PortablePaths.Relative(demo.PortableRoot,demo.Paths.DatabasePath),Workbook=PortablePaths.Relative(demo.PortableRoot,demo.WorkbookPath),Backups=PortablePaths.Relative(demo.PortableRoot,backups.Options().Destination),Invoices=invoices.Count,VerifiedBackups=sets.Length};
        var output=Path.Combine(applicationDirectory,"portable-check-"+Guid.NewGuid().ToString("N")+".json");
        using var stream=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None); JsonSerializer.Serialize(stream,report,new JsonSerializerOptions {WriteIndented=true}); stream.Flush(true);
    }
}
