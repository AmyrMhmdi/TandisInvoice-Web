using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.DemoTools;

// Development-only launcher: use the current framework-dependent build, no publish/copy of App.
public static class LightweightDemo
{
    public static string Create(string projectRoot,string appDirectory,bool revisions=false,bool printing=false)
    {
        if(printing)revisions=true;
        projectRoot=Path.GetFullPath(projectRoot);appDirectory=Path.GetFullPath(appDirectory);
        var expected=Path.Combine(projectRoot,"src","TandisInvoice.App","bin","Release","net10.0-windows");
        if(!string.Equals(appDirectory,expected,StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(appDirectory,DemoEnvironment.BindingFileName)))
            throw new DataValidationException("فقط پوشهٔ ساخت Release همین پروژه، بدون اتصال به DEMO دیگر، مجاز است.");
        var app=Path.Combine(appDirectory,"TandisInvoice.App.exe");
        foreach(var file in new[]{app,Path.Combine(appDirectory,"TandisInvoice.App.dll"),Path.Combine(appDirectory,"TandisInvoice.App.runtimeconfig.json")})
            if(!File.Exists(file))throw new DataValidationException("ابتدا ساخت Release برنامه را تکمیل کنید: "+file);
        var name=(printing ? "Stage91-Print-TEST-" : revisions ? "Stage89-Revisions-TEST-" : "Stage88-Correction-DEMO-")+Guid.NewGuid().ToString("N")[..10];
        var files=new ExcelPilotFiles(projectRoot);var root=Path.Combine(files.OutputDirectory,name);
        if(Directory.Exists(root) || File.Exists(root))throw new DataValidationException("پوشهٔ DEMO از قبل وجود دارد؛ هیچ داده‌ای بازنویسی نشد.");
        var workbook=files.CreateWorkingCopy(name+".xlsx");
        var paths=new ApplicationPaths(Path.Combine(root,"Environment"));
        var first=checked(new ExcelInvoiceNumberReader().ReadUsedNumbers(workbook).Max()+1);
        SinglePcDemo.Seed(paths,files,workbook,first,concrete:true,provision:revisions ? f=>InvoiceRevisionEnvironment.InitializeNewTest(f,files) : null);
        if(revisions)
        {
            var revisionFactory=new SqliteConnectionFactory(paths);
            var invoices=new SqliteInvoiceStore(revisionFactory).List().Where(i=>i.Status==InvoiceStatus.Issued).OrderBy(i=>i.Id).ToArray();
            InvoiceRevisionEnvironment.SeedFictionalTaxState(revisionFactory,files,invoices[0].Id,false);
            InvoiceRevisionEnvironment.SeedFictionalTaxState(revisionFactory,files,invoices[1].Id,true);
        }
        var backups=new BackupRecoveryService(new SqliteConnectionFactory(paths),files);
        backups.SaveOptions(new(Path.Combine(root,"Backups")));
        if(printing)
        {
            var factory=new SqliteConnectionFactory(paths);var store=new SqliteInvoiceStore(factory,files);
            var original=store.Get(store.List().First(i=>i.InvoiceNumber==first.ToString(System.Globalization.CultureInfo.InvariantCulture)).Id);
            var next=first+3;
            foreach(var count in new[]{6,7,10,13})
            {
                var sample=original with {Id=0,Revision=0,InvoiceNumber=null,ProposedInvoiceNumber=null,Status=InvoiceStatus.Draft,ExcelSync=null,RequiresRevisedOutput=false,
                    Notes=$"نمونهٔ ساختگی چاپ مستقل، {count} ردیف — فاقد اعتبار تجاری",Items=Enumerable.Range(0,count).Select(i=>original.Items[i%original.Items.Count] with {StoredAmounts=null}).ToArray()};
                store.Issue(sample,(next++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var draft=store.List().Single(i=>i.Status==InvoiceStatus.Draft);store.SaveDraft(store.Get(draft.Id) with {ProposedInvoiceNumber=next});
            new SqliteInvoiceCorrectionStore(factory,files).Correct(original with {Notes="نسخهٔ اصلاح‌شده برای آزمایش چاپ مستقل — فایل Excel قبلی تغییر نکرده است."},"آزمون ساختگی چاپ آخرین نسخه",true);
        }
        var backup=backups.Create();backups.Verify(backup.Directory);
        File.WriteAllText(Path.Combine(root,"Start-DEMO.cmd"),$"@echo off\r\nstart \"TandisInvoice TEST\" \"{app}\" --pilot-data-root \"{paths.RootDirectory}\"\r\n");
        File.WriteAllText(Path.Combine(root,"DEMO-PATHS.txt"),$"TEST only; requires this repository's Release build and .NET 10 Windows Desktop Runtime.\nLauncher: {Path.Combine(root,"Start-DEMO.cmd")}\nDatabase: {paths.DatabasePath}\nExcel: {workbook}\nBackups: {Path.Combine(root,"Backups")}\nIssued: {first}; cancelled: {first+1}; issued replacement: {first+2}; ready draft next: {first+(printing ? 7 : 3)}.\nNo application files were published or copied. Do not move this developer environment or use production files.\n");
        if(printing)File.AppendAllText(Path.Combine(root,"DEMO-PATHS.txt"),$"Native print fixtures: {first}=2 items/revised, {first+3}=6 items, {first+4}=7 items, {first+5}=10 items, {first+6}=13 items. Draft proposed number: {first+7}. The dense fixtures intentionally remain pending in Excel; native printing does not export or synchronize them.\n");
        return root;
    }
}
