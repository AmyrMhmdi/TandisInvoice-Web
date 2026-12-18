using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.DemoTools;

public sealed record DemoSeedResult(long FirstNumber,long DraftId,long NextNumber);
public sealed record DemoRelease(string Root,string Executable,string Workbook,string Database,string Backups,string BackupSet);

public static class SinglePcDemo
{
    public static DemoSeedResult Seed(ApplicationPaths paths,ExcelPilotFiles files,string workbook,long firstNumber,bool concrete=false,Action<SqliteConnectionFactory>? provision=null)
    {
        // Creation only: never re-seed, migrate or reset any pre-existing environment.
        if(Directory.Exists(paths.RootDirectory) || File.Exists(paths.RootDirectory)) throw new DataValidationException("پوشهٔ داده از قبل وجود دارد؛ هیچ داده‌ای بازنویسی نشد.");
        new DatabaseInitializer(paths,pilot:true).Initialize();
        var factory=new SqliteConnectionFactory(paths);provision?.Invoke(factory); var masters=new SqliteMasterDataStore(factory);
        masters.AddUnit("متر");
        masters.SaveCompanySettings(new() {CompanyName="شرکت خیالی تندیس — فقط نمایش",Province="استان نمونه",City="شهر نمونه",Address="نشانی ساختگی فروشنده برای نمایش نرم‌افزار",BankName="بانک نمایشی",BankInformation="اطلاعات بانکی ساختگی — پرداخت واقعی انجام نشود",DefaultTaxBasisPoints=1000,NextInvoiceNumber=firstNumber});
        var customer=masters.SaveCustomer(new() {Name="شرکت خیالی آفتاب — مشتری نمایشی",PersonType="Legal",Province="استان نمونه",County="شهرستان نمونه",City="شهر نمونه",Address="نشانی ساختگی پروژهٔ آفتاب",Notes="این مشتری واقعی نیست."});
        masters.SaveCustomer(new() {Name="مشتری خیالی بهار — نمونهٔ دوم",PersonType="Natural",Address="نشانی ساختگی برای تمرین ورود اطلاعات"});
        masters.SaveCustomer(new() {Name="مشتری غیرفعال نمایشی",IsActive=false});
        var first=masters.SaveProduct(new() {Name=concrete ? "جدول بتنی ۳۰×۵۰" : "چراغ نمایشی",ProductCode=concrete ? "DEMO-CURB-001" : "DEMO-LIGHT-001",Unit="عدد",DefaultUnitPriceMinor=concrete ? 450000 : 1045001});
        var second=masters.SaveProduct(new() {Name=concrete ? "جدول بتنی ۵۰×۵۰" : "کابل نمایشی",ProductCode=concrete ? "DEMO-CURB-002" : "DEMO-CABLE-002",Unit=concrete ? "عدد" : "متر",DefaultUnitPriceMinor=concrete ? 680000 : 465000});
        masters.SaveProduct(new() {Name=concrete ? "کفپوش بتنی ۴۰×۴۰ طوسی" : "کلید نمایشی",ProductCode=concrete ? "DEMO-PAVER-003" : "DEMO-SWITCH-003",Unit=concrete ? "متر مربع" : "عدد",DefaultUnitPriceMinor=concrete ? 1850000 : 275000});
        if(concrete)
        {
            masters.SaveProduct(new() {Name="کفپوش بتنی ۲۰×۲۰ قرمز",ProductCode="DEMO-PAVER-004",Unit="متر مربع",DefaultUnitPriceMinor=1950000});
            masters.SaveProduct(new() {Name="کفپوش مخصوص نابینایان",ProductCode="DEMO-TACTILE-005",Unit="متر مربع",DefaultUnitPriceMinor=2250000});
        }
        masters.SaveProduct(new() {Name="کالای غیرفعال نمایشی",ProductCode="DEMO-INACTIVE",Unit="عدد",IsActive=false});
        var sync=new ExcelSynchronization(factory,files); sync.Connect(workbook); var invoices=new SqliteInvoiceStore(factory,files);
        var document=new InvoiceDocument {Customer=CustomerSnapshot.From(customer),Date=DateOnly.FromDateTime(DateTime.Today),TaxBasisPoints=1000,SaleType=SaleType.Credit,ContractNumber="DEMO-ONLY",Description="پروژهٔ خیالی؛ فقط نمایش نرم‌افزار",Notes="فاکتور نمایشی — فاقد اعتبار تجاری؛ پرداخت واقعی انجام نشود.",Items=[
            new() {ProductId=first.Id,ProductName=first.Name,ProductCode=first.ProductCode,Unit=first.Unit,QuantityMicros=concrete ? 20000000 : 1500000,UnitPriceRials=first.DefaultUnitPriceMinor,DiscountRials=1000},
            new() {ProductId=second.Id,ProductName=second.Name,ProductCode=second.ProductCode,Unit=second.Unit,QuantityMicros=concrete ? 12000000 : 3250000,UnitPriceRials=second.DefaultUnitPriceMinor,DiscountRials=0}]};
        void Export(InvoiceDocument invoice)
        {
            var result=sync.Synchronize(invoice.Id);
            if(result.State!=ExcelSyncState.Completed) throw new DataValidationException(result.Error);
        }
        var issued=invoices.Issue(document,firstNumber.ToString(CultureInfo.InvariantCulture)); Export(issued);
        var cancelled=invoices.Issue(document,checked(firstNumber+1).ToString(CultureInfo.InvariantCulture)); Export(cancelled);
        invoices.Cancel(cancelled.Id,cancelled.Revision,"نمونهٔ نمایشی ابطال؛ اصلاح سفارش خیالی");
        var replacement=invoices.CreateReplacement(cancelled.Id);
        Export(invoices.Issue(replacement,checked(firstNumber+2).ToString(CultureInfo.InvariantCulture)));
        var draft=invoices.SaveDraft(document with {ProposedInvoiceNumber=checked(firstNumber+3),Description="پیش‌نویس آمادهٔ تمرین — با بازکردن آن ادامه دهید"});
        return new(firstNumber,draft.Id,checked(firstNumber+3));
    }

    public static DemoRelease Create(string projectRoot,string appSource,string toolSource,bool fresh=false)
    {
        projectRoot=Path.GetFullPath(projectRoot); appSource=Path.GetFullPath(appSource); toolSource=Path.GetFullPath(toolSource);
        var files=new ExcelPilotFiles(projectRoot);
        var name=fresh ? "TandisInvoice-DEMO-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8] : "TandisInvoice-DEMO";
        var root=Path.Combine(files.OutputDirectory,name); var workbook=Path.Combine(files.OutputDirectory,name+".xlsx");
        if(Directory.Exists(root) || File.Exists(root) || File.Exists(workbook)) throw new DataValidationException("محیط DEMO از قبل وجود دارد؛ از ساخت نسخهٔ تازه استفاده کنید. هیچ فایل یا داده‌ای بازنویسی نشد.");
        if(!File.Exists(Path.Combine(appSource,"TandisInvoice.App.exe")) && !File.Exists(Path.Combine(appSource,"TandisInvoice-DEMO.exe"))) throw new DataValidationException("خروجی انتشار برنامه موجود نیست.");
        if(!File.Exists(Path.Combine(toolSource,"TandisInvoice.ExcelPrototype.exe"))) throw new DataValidationException("خروجی انتشار ابزار آماده‌سازی موجود نیست.");
        var guide=Path.Combine(projectRoot,"DEMO-GUIDE.md"); if(!File.Exists(guide)) throw new DataValidationException("راهنمای DEMO موجود نیست.");
        // All artifacts are new paths. An interrupted preparation is retained for inspection.
        workbook=files.CreateWorkingCopy(name+".xlsx");
        var first=checked(new ExcelInvoiceNumberReader().ReadUsedNumbers(workbook).DefaultIfEmpty(0).Max()+1);
        Console.WriteLine("Creating new fictional demo data and validated Excel invoices...");
        var paths=new ApplicationPaths(Path.Combine(root,"Environment")); var seed=Seed(paths,files,workbook,first);
        var factory=new SqliteConnectionFactory(paths); var destination=Path.Combine(root,"Backups");
        var backups=new BackupRecoveryService(factory,files); backups.SaveOptions(new(destination,14));
        Console.WriteLine("Creating and validating the initial complete backup...");
        var backup=backups.Create(); backups.Verify(backup.Directory);
        CopyTree(appSource,Path.Combine(root,"App"),application:true); CopyTree(toolSource,Path.Combine(root,"Tools"),application:false);
        DemoEnvironment.Write(Path.Combine(root,"App",DemoEnvironment.BindingFileName),factory,files);
        File.Copy(guide,Path.Combine(root,"DEMO-GUIDE.md"),overwrite:false);
        WriteNew(Path.Combine(root,"Start-DEMO.cmd"),"@echo off\r\nstart \"TandisInvoice DEMO\" \"%~dp0App\\TandisInvoice-DEMO.exe\"\r\n");
        WriteNew(Path.Combine(root,"Create-Fresh-DEMO.cmd"),"@echo off\r\nsetlocal\r\necho Close the demo and Excel first. A NEW separate demo will be created. Existing data will be preserved.\r\nchoice /C YN /N /M \"Create a fresh demo? [Y/N] \"\r\nif errorlevel 2 exit /b 0\r\n\"%~dp0Tools\\TandisInvoice.ExcelPrototype.exe\" --project-root \"%~dp0..\\..\" --fresh-single-pc-demo --app-source \"%~dp0App\" --tool-source \"%~dp0Tools\" --open\r\npause\r\n");
        var result=new DemoRelease(root,Path.Combine(root,"App","TandisInvoice-DEMO.exe"),workbook,paths.DatabasePath,destination,backup.Directory);
        WriteNew(Path.Combine(root,"DEMO-PATHS.txt"),$"DEMO / TEST only\nLaunch: {result.Executable}\nExcel: {workbook}\nDatabase: {paths.DatabasePath}\nBackups: {destination}\nFirst sample number: {seed.FirstNumber}\nReady draft ID: {seed.DraftId}\nNext number at creation: {seed.NextNumber}\nAll earlier TestOutput artifacts are retained.\n");
        WriteNew(Path.Combine(root,"DemoReady.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions {WriteIndented=true}));
        return result;
    }
    private static void WriteNew(string path,string value)
    {using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None); using var writer=new StreamWriter(stream); writer.Write(value); writer.Flush(); stream.Flush(true);}
    private static void CopyTree(string source,string target,bool application)
    {
        // Do not traverse links or merge into any existing release.
        if(Directory.Exists(target) || File.Exists(target)) throw new IOException("Release destination exists.");
        Directory.CreateDirectory(target);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            for(var current=file;current is not null;current=Path.GetDirectoryName(current))
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0) throw new IOException("Linked release input is not allowed.");
            var relative=Path.GetRelativePath(source,file);
            if(relative==DemoEnvironment.BindingFileName || Path.GetExtension(relative)==".pdb") continue;
            if(application && relative=="TandisInvoice.App.exe") relative="TandisInvoice-DEMO.exe";
            var output=Path.Combine(target,relative); Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.Copy(file,output,overwrite:false);
        }
    }
}
