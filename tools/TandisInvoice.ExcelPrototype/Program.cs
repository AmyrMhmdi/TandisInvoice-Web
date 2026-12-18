using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using TandisInvoice.Infrastructure.Backup;

// Manual developer tool only. The desktop application does not reference this command.
try
{
    var options=args.Select((value,index)=>(value,index)).Where(x=>x.value.StartsWith("--",StringComparison.Ordinal)).ToDictionary(x=>x.value,x=>x.index+1<args.Length && !args[x.index+1].StartsWith("--",StringComparison.Ordinal)?args[x.index+1]:"");
    if(!options.TryGetValue("--project-root",out var root) || root.Length==0) throw new DataValidationException("Use --project-root D:\\TandisInvoice and either --demo or --database-root <existing root> --invoice-id <issued ID>.");
    if(options.ContainsKey("--profile")) PerformanceTrace.Sink=(phase,time)=>Console.WriteLine($"TIMING {phase}: {time.TotalMilliseconds:F1} ms");
    if(options.TryGetValue("--detail-import-demo",out var detailDemo))
    {
        if(!options.ContainsKey("--confirm-historical-details-import"))throw new DataValidationException("Explicit --confirm-historical-details-import is required for the isolated DEMO detail import.");
        var files=new ExcelPilotFiles(detailDemo);
        var demo=DemoEnvironment.Open(Path.Combine(detailDemo,"App",DemoEnvironment.BindingFileName),files);
        var store=new SqliteHistoricalDetailStore(new SqliteConnectionFactory(demo.Paths),files);
        var source=options["--history-source"];var parsed=new HistoricalInvoiceDetailReader().Read(source,new HistoricalSummaryReader().Read(source));
        var detailImportResult=store.Import(store.Prepare(parsed),confirmed:true);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(detailImportResult,new System.Text.Json.JsonSerializerOptions {WriteIndented=true}));
        if(detailImportResult.Errors+detailImportResult.Conflicts+detailImportResult.Rejected>0)return 1;
        var summaries=new SqliteHistoricalSummaryStore(new SqliteConnectionFactory(demo.Paths)).List();
        if(summaries.Rows.Count(r=>store.Get(r) is not null)!=parsed.Sheets.Count)throw new DataValidationException("Stored detail restart verification failed.");
        return 0;
    }
    if(options.TryGetValue("--historical-detail-preview",out var detailPath))
    {
        var summary=new HistoricalSummaryReader().Read(detailPath);
        var details=new HistoricalInvoiceDetailReader().Read(detailPath,summary);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {details.Report,Found=details.Sheets.Count,details.Matched,details.Parsed,details.Incomplete,details.Mismatched,details.SourceSha256,SummaryErrors=summary.Issues.Count(i=>i.IsError),Issues=details.Issues},new System.Text.Json.JsonSerializerOptions {WriteIndented=true}));
        return 0; // A validation report may contain historical discrepancies; no writes occur.
    }
    if(options.TryGetValue("--historical-import-check",out var importSource))
    {
        if(!options.ContainsKey("--confirm-demo-import"))throw new DataValidationException("Explicit --confirm-demo-import is required for the isolated import acceptance test.");
        TandisInvoice.DemoTools.HistoricalImportValidation.Run(root,importSource);return 0;
    }
    if(options.TryGetValue("--summary-preview",out var summaryPath))
    {
        var summary=new HistoricalSummaryReader().Read(summaryPath,Path.GetFileName(summaryPath)=="Tandis_100_Invoices_Clean.xlsx" ? SummaryExpectation.CleanSample : null);
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {summary.Report,summary.Accepted,summary.Rejected,summary.Duplicates,summary.Cancelled,summary.NonCancelled,summary.ValidTotal,Issues=summary.Issues.Select(i=>new {i.Row,i.Column,i.Message,i.IsError})},new System.Text.Json.JsonSerializerOptions {WriteIndented=true}));
        return summary.Issues.Any(i=>i.IsError) ? 1 : 0;
    }
    if(options.ContainsKey("--lightweight-demo"))
    {
        Console.WriteLine(TandisInvoice.DemoTools.LightweightDemo.Create(root,options["--app-source"],revisions:options.ContainsKey("--invoice-revisions-test"),printing:options.ContainsKey("--native-print-test")));return 0;
    }
    if(options.TryGetValue("--enable-business-workflow-test",out var workflowRoot))
    {
        if(!options.ContainsKey("--confirm-existing-test-migration"))throw new DataValidationException("Explicit --confirm-existing-test-migration is required; no demo data will be created.");
        var factory=new SqliteConnectionFactory(new ApplicationPaths(workflowRoot));
        Console.WriteLine(BusinessWorkflowMigration.ApplyExistingTest(factory,new ExcelPilotFiles(root)));return 0;
    }
    if(options.TryGetValue("--portable-package",out var packageRoot))
    {
        var unified=options.ContainsKey("--unified-summary-demo");
        if(unified && !options.ContainsKey("--history-source"))throw new DataValidationException("Use --history-source with --unified-summary-demo for the new fictional presentation package.");
        Console.WriteLine(TandisInvoice.DemoTools.PortableDemo.Create(root,options["--app-source"],packageRoot,unified || options.ContainsKey("--historical-import-demo"),unified ? options["--history-source"] : null,historicalDetails:options.ContainsKey("--historical-details-demo"))); return 0;
    }
    if(options.TryGetValue("--verify-portable",out var portableRoot)) {TandisInvoice.DemoTools.PortableDemo.VerifyMoved(portableRoot);return 0;}
    if(options.ContainsKey("--single-pc-demo") || options.ContainsKey("--fresh-single-pc-demo"))
    {
        var demo=TandisInvoice.DemoTools.SinglePcDemo.Create(root,options.GetValueOrDefault("--app-source",""),options.GetValueOrDefault("--tool-source",""),options.ContainsKey("--fresh-single-pc-demo"));
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(demo,new System.Text.Json.JsonSerializerOptions {WriteIndented=true}));
        if(options.ContainsKey("--open")) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(demo.Executable) {UseShellExecute=false});
        return 0;
    }
    var exporter=new ExcelPrototypeExporter(root);
    if(options.ContainsKey("--numbers")) { Console.WriteLine(string.Join(", ",new ExcelInvoiceNumberReader().ReadUsedNumbers(exporter.ReferencePath).Order())); return 0; }
    var recovery=options.ContainsKey("--backup-demo");
    var pilot=options.ContainsKey("--pilot-demo") || recovery;
    ApplicationPaths paths; long id;
    if(options.ContainsKey("--demo") || pilot)
    {
        paths=new ApplicationPaths(Path.Combine(exporter.TestOutputDirectory,(pilot ? "PilotDemo-" : "Demo-")+Guid.NewGuid().ToString("N")));
        new DatabaseInitializer(paths,pilot:true).Initialize(); var masters=new SqliteMasterDataStore(new SqliteConnectionFactory(paths));
        masters.SaveCompanySettings(new CompanySettings { CompanyName="شرکت نمونه آزمایش نرم‌افزار", NextInvoiceNumber=2129, DefaultTaxBasisPoints=1000, Province="استان نمونه",City="شهر نمونه",Address="نشانی آزمایشی فروشنده",BankName="بانک نمونه",BankInformation="اطلاعات حساب آزمایشی",IBAN="IR000000000000000000000000",CardNumber="0000000000000000" });
        var customer=masters.SaveCustomer(new Customer { Name="خریدار نمونه آزمایش سازگاری",Address="نشانی آزمایشی خریدار", Province="استان نمونه",County="شهرستان نمونه",City="شهر نمونه",NationalIdentifier="0000000000" });
        var product=masters.SaveProduct(new Product {Name="کالای آزمایشی",Unit="عدد",DefaultUnitPriceMinor=1045000});
        var draft=new InvoiceDocument {Customer=CustomerSnapshot.From(customer),Date=new DateOnly(2026,10,17),TaxBasisPoints=1000,SaleType=SaleType.Credit,ContractNumber="TEST-5A",Description="آزمایش سازگاری قالب فاکتور",Notes="هفت ردیف آزمایشی؛ قابل استفاده برای عملیات واقعی نیست.",Items=Enumerable.Range(1,7).Select(i=>new InvoiceLine {ProductId=product.Id,ProductName=i==7 ? "آخرین ردیف آزمایشی" : product.Name+" "+i,ProductCode="TEST-"+i,Unit=product.Unit,QuantityMicros=i*1000000L+500000,UnitPriceRials=1045000+i,DiscountRials=i*1000}).ToArray()};
        if(pilot)
        {
            var files=new ExcelPilotFiles(root); var working=files.CreateWorkingCopy(options.GetValueOrDefault("--output","فاکتور ها - آزمایش اتصال Stage5B.xlsx"));
            var factory=new SqliteConnectionFactory(paths); var sync=new ExcelSynchronization(factory,files); sync.Connect(working);
            var store=new SqliteInvoiceStore(factory,files);
            if(options.ContainsKey("--profile")) store.PreviewIssue(draft);
            var first=store.Issue(draft,"2129");
            if(sync.Synchronize(first.Id).State!=ExcelSyncState.Completed) throw new DataValidationException(sync.Get(first.Id)!.Error);
            var second=store.Issue(draft with {ProposedInvoiceNumber=2130,Items=draft.Items.Take(2).ToArray()},"2130");
            if(sync.Synchronize(second.Id).State!=ExcelSyncState.Completed) throw new DataValidationException(sync.Get(second.Id)!.Error);
            var third=store.Issue(draft with {ProposedInvoiceNumber=2131,Items=draft.Items.Take(1).ToArray()},"2131");
            using(var locked=new FileStream(working,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                if(sync.Synchronize(third.Id).State!=ExcelSyncState.Failed) throw new InvalidOperationException("Pilot lock test did not fail safely.");
            Console.WriteLine($"TEST workbook: {working}\nValidated sheets: 2129, 2130\nIsolated pilot database root: {paths.RootDirectory}\nInvoice 2131: Issued, Excel Failed intentionally for manual retry acceptance\nNext proposed number: 2132");
            if(recovery)
            {
                store.Cancel(first.Id,first.Revision,"آزمایش حفظ سابقهٔ ابطال در بازیابی");
                store.CreateReplacement(first.Id);
                var backups=new BackupRecoveryService(factory,files);
                backups.SaveOptions(new(Path.Combine(exporter.TestOutputDirectory,"Stage6A-Backups")));
                var backup=backups.Create(); backups.Verify(backup.Directory);
                var restored=backups.RestoreIsolated(backup.Directory); RestoreReview.OpenPaths(restored.RootDirectory);
                Console.WriteLine($"Verified backup: {backup.Directory}\nRead-only restore: {restored.RootDirectory}\nRecovery mapping: {Path.Combine(restored.RootDirectory,"RecoveryFiles.json")}\nCancelled 2129, replacement draft, Completed and Failed Excel states preserved; no live database opened.");
            }
            return 0;
        }
        id=new SqliteInvoiceStore(new SqliteConnectionFactory(paths)).Issue(draft,"2129").Id;
    }
    else
    {
        if(!options.TryGetValue("--database-root",out var databaseRoot) || databaseRoot.Length==0 || !options.TryGetValue("--invoice-id",out var invoiceId) || !long.TryParse(invoiceId,out id)) throw new DataValidationException("Specify --database-root and --invoice-id, or --demo.");
        paths=new ApplicationPaths(databaseRoot); if(!File.Exists(paths.DatabasePath)) throw new DataValidationException("Existing database not found. No database was created or migrated.");
    }
    var invoices=new SqliteInvoiceStore(new SqliteConnectionFactory(paths));
    var name=options.GetValueOrDefault("--output","فاکتور ها - تست نرم افزار.xlsx");
    var result=exporter.Export(invoices.Get(id),invoices.List(),name);
    Console.WriteLine($"Test workbook: {result.WorkbookPath}\nRecovery copy: {result.RecoveryCopyPath}\nSheet: {result.InvoiceSheet}\nSummary row: {result.SummaryRow}\nReference SHA-256: {result.SourceSha256}\nSQLite source: {paths.DatabasePath}");
    return 0;
}
catch(Exception error) when(error is DataValidationException or IOException or UnauthorizedAccessException)
{ Console.Error.WriteLine(error.Message); return 1; }
