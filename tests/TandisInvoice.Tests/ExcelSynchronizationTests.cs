using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using static TandisInvoice.Infrastructure.Excel.ExcelXml;

namespace TandisInvoice.Tests;

internal sealed class ExcelPilotFixture : IDisposable
{
    internal TestDatabase Db { get; }=new();
    internal string Root { get; }=Path.Combine(Path.GetTempPath(),"TandisInvoice.PilotTests",Guid.NewGuid().ToString("N"));
    internal ExcelPilotFiles Files=>new(Root);
    internal string Working=>Path.Combine(Files.OutputDirectory,"pilot.xlsx");
    internal SqliteConnectionFactory Connections=>new(Db.Paths);
    internal SqliteInvoiceStore Invoices=>new(Connections,Files);
    internal ExcelSynchronization Sync=>new(Connections,Files);
    internal static string Reference
    {
        get
        {
            for(var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent)
                if(File.Exists(Path.Combine(d.FullName,"Reference","فاکتور ها.xlsx"))) return Path.Combine(d.FullName,"Reference","فاکتور ها.xlsx");
            throw new FileNotFoundException();
        }
    }
    internal ExcelPilotFixture(bool connect=true)
    {
        Directory.CreateDirectory(Files.OutputDirectory);
        using(var source=ZipFile.OpenRead(Reference))
        using(var fixture=ZipFile.Open(Working,ZipArchiveMode.Create))
        foreach(var entry in source.Entries)
        {
            using var destination=fixture.CreateEntry(entry.FullName).Open();
            if(entry.FullName=="xl/worksheets/sheet4.xml")
            {
                using var input=new StreamReader(entry.Open()); var buffer=new char[65536]; var count=input.ReadBlock(buffer,0,buffer.Length); var head=new string(buffer,0,count);
                var end=head.IndexOf("</row>",head.IndexOf("<row r=\"12\"",StringComparison.Ordinal),StringComparison.Ordinal)+6;
                using var writer=new StreamWriter(destination,new UTF8Encoding(false),leaveOpen:true); writer.Write(head[..end]);
                writer.Write("<row r=\"100\"><c r=\"C100\"><v>9999</v></c></row></sheetData><pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/><tableParts count=\"1\"><tablePart xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:id=\"rId1\"/></tableParts></worksheet>");
            }
            else {using var input=entry.Open(); input.CopyTo(destination);}
        }
        Db.Store.SaveCompanySettings(new CompanySettings {CompanyName="فروشنده آزمایشی",NextInvoiceNumber=2129,DefaultTaxBasisPoints=1000});
        Db.Store.SaveCustomer(new Customer {Name="خریدار آزمایشی",Address="نشانی تاریخی"});
        Db.Store.SaveProduct(new Product {Name="کالای آزمایشی",ProductCode="TEST-001",Unit="عدد",DefaultUnitPriceMinor=1001});
        if(connect) Sync.Connect(Working);
    }
    internal InvoiceDocument Draft(long number=2129)
    {
        var customer=Db.Store.SearchCustomers()[0]; var product=Db.Store.SearchProducts()[0];
        return new() {ProposedInvoiceNumber=number,Customer=CustomerSnapshot.From(customer),TaxBasisPoints=1000,Notes="یادداشت تاریخی",Items=[new() {ProductId=product.Id,ProductName=product.Name,ProductCode=product.ProductCode,Unit=product.Unit,QuantityMicros=2500000,UnitPriceRials=1001,DiscountRials=1}]};
    }
    internal InvoiceDocument Issue(long number=2129)=>Invoices.Get(Invoices.Issue(Draft(number),number.ToString(System.Globalization.CultureInfo.InvariantCulture)).Id);
    internal void QueueLegacy(long id)
    {using var db=Connections.OpenConnection();using var tx=db.BeginTransaction();ExcelSyncRepository.Queue(db,tx,id,Working);tx.Commit();}
    internal static string Hash(string path) {using var input=File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(input));}
    internal void ModifyWorking()
    {
        using var zip=ZipFile.Open(Working,ZipArchiveMode.Update); var part=Load(zip,"docProps/core.xml");
        part.Root!.Add(new XElement("ExternalChange",Guid.NewGuid().ToString())); zip.GetEntry("docProps/core.xml")!.Delete(); Write(zip,"docProps/core.xml",part);
    }
    public void Dispose() {Db.Dispose(); if(Directory.Exists(Root)) Directory.Delete(Root,true);}
}

public sealed class ExcelSynchronizationTests
{
    private sealed class Crash : Exception;
    [Theory]
    [InlineData(2128)][InlineData(9999)]
    public void WorkbookOnlyNumbersDoNotOverrideSqliteNumberAuthority(long number)
    {
        using var f=new ExcelPilotFixture();var hash=ExcelPilotFixture.Hash(f.Working);var draft=f.Draft(number);
        Assert.Equal(number.ToString(),f.Invoices.PreviewIssue(draft).InvoiceNumber);var issued=f.Issue(number);
        Assert.Equal(number.ToString(),issued.InvoiceNumber);Assert.Null(issued.ExcelSync);
        Assert.Equal(Math.Max(2129,number+1),f.Db.Store.GetCompanySettings().NextInvoiceNumber);Assert.Equal(hash,ExcelPilotFixture.Hash(f.Working));
    }
    [Fact]
    public void TestCopyCreationPreservesReferenceAndRefusesOverwrite()
    {
        using var f=new ExcelPilotFixture(false);
        var reference=Path.Combine(f.Root,"Reference","فاکتور ها.xlsx"); Directory.CreateDirectory(Path.GetDirectoryName(reference)!); File.Copy(ExcelPilotFixture.Reference,reference);
        var hash=ExcelPilotFixture.Hash(reference); var output=f.Files.CreateWorkingCopy("fresh-copy.xlsx");
        Assert.Equal(hash,ExcelPilotFixture.Hash(output)); Assert.Equal(hash,ExcelPilotFixture.Hash(reference));
        Assert.Throws<IOException>(()=>f.Files.CreateWorkingCopy("fresh-copy.xlsx")); Assert.Equal(hash,ExcelPilotFixture.Hash(output));
        Assert.Throws<DataValidationException>(()=>f.Files.CreateWorkingCopy("../outside.xlsx"));
        Assert.Equal(hash,ExcelPilotFixture.Hash(ExcelPilotFixture.Reference));
    }
    [Fact]
    public void IsolatedDesktopPilotDatabaseOptionRejectsCompanyDataOutsideTestOutput()
    {
        using var f=new ExcelPilotFixture(false);
        Assert.Throws<DataValidationException>(()=>f.Files.ValidatePilotDatabaseRoot(f.Db.Paths.RootDirectory));
        var pilot=new ApplicationPaths(Path.Combine(f.Files.OutputDirectory,"PilotDemo-test")); new DatabaseInitializer(pilot).Initialize();
        Assert.Equal(pilot.RootDirectory,f.Files.ValidatePilotDatabaseRoot(pilot.RootDirectory));
    }
    [Fact]
    public void PathsOutsideTestOutputReferenceAndTraversalAreRejected()
    {
        using var f=new ExcelPilotFixture(false); var before=ExcelPilotFixture.Hash(ExcelPilotFixture.Reference);
        Assert.Throws<DataValidationException>(()=>f.Sync.Connect(ExcelPilotFixture.Reference));
        Assert.Throws<DataValidationException>(()=>f.Sync.Connect(Path.Combine(f.Root,"production.xlsx")));
        Assert.Throws<DataValidationException>(()=>f.Sync.Connect(Path.Combine(f.Files.OutputDirectory,"..","production.xlsx")));
        Assert.False(f.Sync.Connection().IsReady); Assert.Equal(before,ExcelPilotFixture.Hash(ExcelPilotFixture.Reference));
    }
    [Fact]
    public void ExternalWorkbookChangeDoesNotBlockIssueButCannotBeAdoptedByLegacyExport()
    {
        using var f=new ExcelPilotFixture(); var draft=f.Draft(); var preview=f.Invoices.PreviewIssue(draft); f.ModifyWorking(); var changed=ExcelPilotFixture.Hash(f.Working);
        Assert.Equal(preview.InvoiceNumber,f.Invoices.Issue(draft,preview.InvoiceNumber).InvoiceNumber);
        Assert.Throws<DataValidationException>(()=>f.Sync.Connect(f.Working)); Assert.False(f.Sync.Connection().IsReady);
        Assert.Equal(changed,ExcelPilotFixture.Hash(f.Working));Assert.Single(f.Invoices.List());Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void IssuanceDoesNotDependOnOrCreateAnExcelQueue()
    {
        using var f=new ExcelPilotFixture();
        f.Db.Scalar("CREATE TRIGGER FailQueue BEFORE INSERT ON ExcelSyncJobs BEGIN SELECT RAISE(ABORT,'injected queue failure'); END");
        var issued=f.Issue();Assert.Null(issued.ExcelSync);Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Throws<SqliteException>(()=>f.Sync.Synchronize(issued.Id));Assert.Equal(InvoiceStatus.Issued,f.Invoices.Get(issued.Id).Status);
        f.Db.Scalar("DROP TRIGGER FailQueue");Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
    }
    [Fact]
    public void SyncCreatesVerifiedBackupAndValidatedSheetSummaryAndIdempotentRetry()
    {
        using var f=new ExcelPilotFixture(); var original=ExcelPilotFixture.Hash(f.Working); var issued=f.Issue(); var history=f.Db.Scalar("SELECT count(*) FROM InvoiceStatusHistory"); var audit=f.Db.Scalar("SELECT count(*) FROM AuditLogs");
        var result=f.Sync.Synchronize(issued.Id); Assert.Equal(ExcelSyncState.Completed,result.State);
        var backup=Assert.Single(Directory.GetFiles(f.Files.BackupDirectory,"*.xlsx")); Assert.Equal(original,ExcelPilotFixture.Hash(backup));
        using(var zip=ZipFile.OpenRead(f.Working)) {Assert.Equal(5,Sheets(zip).Count); Assert.Equal("A1:L6",(string?)Load(zip,"xl/tables/table1.xml").Root!.Attribute("ref"));}
        var hash=ExcelPilotFixture.Hash(f.Working); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
        Assert.Equal(hash,ExcelPilotFixture.Hash(f.Working)); Assert.Single(Directory.GetFiles(f.Files.BackupDirectory,"*.xlsx"));
        Assert.Equal(issued.Totals,f.Invoices.Get(issued.Id).Totals); Assert.Equal(history,f.Db.Scalar("SELECT count(*) FROM InvoiceStatusHistory")); Assert.Equal(audit,f.Db.Scalar("SELECT count(*) FROM AuditLogs"));
        Assert.True(f.Sync.Connection().IsReady);
    }
    [Theory]
    [InlineData(2125,2129)][InlineData(2500,2501)]
    public void ConnectedManualNumbersKeepExistingCounterRules(long chosen,long next)
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(chosen);
        Assert.Equal(next,f.Db.Store.GetCompanySettings().NextInvoiceNumber); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
        Assert.Equal(next,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Fact]
    public void TemplatePrintSettingsArePreservedWhileNewSheetUsesAcceptedLandscapeSettings()
    {
        using var f=new ExcelPilotFixture(false); byte[] prior;
        using(var zip=ZipFile.Open(f.Working,ZipArchiveMode.Update))
        {
            var sheet=Load(zip,"xl/worksheets/sheet3.xml");
            sheet.Root!.Element(S+"pageMargins")!.AddAfterSelf(new XElement(S+"pageSetup",new XAttribute("orientation","portrait"),new XAttribute("paperSize",1)));
            zip.GetEntry("xl/worksheets/sheet3.xml")!.Delete(); Write(zip,"xl/worksheets/sheet3.xml",sheet);
        }
        using(var zip=ZipFile.OpenRead(f.Working)) {using var stream=zip.GetEntry("xl/worksheets/sheet3.xml")!.Open(); using var bytes=new MemoryStream(); stream.CopyTo(bytes); prior=bytes.ToArray();}
        f.Sync.Connect(f.Working); var issued=f.Issue(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
        using(var zip=ZipFile.OpenRead(f.Working))
        {
            using var stream=zip.GetEntry("xl/worksheets/sheet3.xml")!.Open(); using var bytes=new MemoryStream(); stream.CopyTo(bytes); Assert.Equal(prior,bytes.ToArray());
            Assert.Equal("landscape",(string?)Load(zip,Sheets(zip)["2129"]).Root!.Element(S+"pageSetup")!.Attribute("orientation"));
        }
    }
    [Fact]
    public void MultipleExportsAppendWithoutChangingEarlierSheetOrPrintSettingsAndCanRevalidateEarlierJob()
    {
        using var f=new ExcelPilotFixture(); var first=f.Issue(); f.Sync.Synchronize(first.Id); byte[] prior;
        using(var zip=ZipFile.OpenRead(f.Working)) {using var stream=zip.GetEntry(Sheets(zip)["2129"])!.Open(); using var bytes=new MemoryStream(); stream.CopyTo(bytes); prior=bytes.ToArray();}
        var second=f.Issue(2130); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(second.Id).State);
        using(var zip=ZipFile.OpenRead(f.Working))
        {
            Assert.Equal(6,Sheets(zip).Count); Assert.Equal("A1:L7",(string?)Load(zip,"xl/tables/table1.xml").Root!.Attribute("ref"));
            using var stream=zip.GetEntry(Sheets(zip)["2129"])!.Open(); using var bytes=new MemoryStream(); stream.CopyTo(bytes); Assert.Equal(prior,bytes.ToArray());
            var setup=Load(zip,Sheets(zip)["2130"]).Root!.Element(S+"pageSetup")!; Assert.Equal("landscape",(string?)setup.Attribute("orientation"));
            Assert.Equal(2,Load(zip,"xl/workbook.xml").Descendants(S+"definedName").Count(n=>(string?)n.Attribute("name")=="_xlnm.Print_Area"));
        }
        Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(first.Id).State);
    }
    [Fact]
    public void HistoricalCompletedStatusCannotMaskExternalWorkbookChangesOnRetry()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
        f.ModifyWorking(); var external=ExcelPilotFixture.Hash(f.Working);
        Assert.Throws<DataValidationException>(()=>f.Sync.Synchronize(issued.Id)); Assert.False(f.Sync.Connection().IsReady);
        Assert.Equal(external,ExcelPilotFixture.Hash(f.Working));
    }
    [Fact]
    public void LockedWorkingFileFailsSafelyAndRetryRetainsIssuedInvoiceAndNumber()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working);
        using(var held=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {Assert.Equal(ExcelSyncState.Failed,f.Sync.Synchronize(issued.Id).State); Assert.False(f.Sync.Connection().IsReady);}
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Working)); Assert.Equal(InvoiceStatus.Issued,f.Invoices.Get(issued.Id).Status); Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
        Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
    }
    [Fact]
    public void LockedWorkingFileDoesNotBlockSqliteIssuance()
    {
        using var f=new ExcelPilotFixture(); using var held=new FileStream(f.Working,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        Assert.Null(f.Issue().ExcelSync);Assert.Single(f.Invoices.List());Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
    }
    [Theory]
    [InlineData("Backup")][InlineData("Validated")][InlineData("Prepared")][InlineData("Retired")][InlineData("Published")][InlineData("Completed")]
    public void DurableRecoveryAtEveryBoundaryDoesNotDuplicateOrLoseIssuedInvoice(string boundary)
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage==boundary) throw new Crash();};
        Assert.Throws<Crash>(()=>service.Synchronize(issued.Id));
        Assert.Equal(boundary=="Completed" ? ExcelSyncState.Completed : ExcelSyncState.Pending,f.Sync.Get(issued.Id)!.State);
        if(boundary=="Retired") Assert.False(File.Exists(f.Working));
        f.Sync.Recover(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Get(issued.Id)!.State);
        Assert.Equal(InvoiceStatus.Issued,f.Invoices.Get(issued.Id).Status); Assert.Equal(2130L,f.Db.Store.GetCompanySettings().NextInvoiceNumber);
        using var zip=ZipFile.OpenRead(f.Working); Assert.Equal(5,Sheets(zip).Count);
        var summary=Load(zip,Sheets(zip)["فاکتور کل"]);
        Assert.Single(summary.Descendants(S+"c"),c=>((string?)c.Attribute("r"))?.StartsWith('C')==true && Text(c,Strings(zip))=="2129");
    }
    [Fact]
    public void PreparedRecoveryAfterCancellationPreservesCancelledStatusAndReservedNumber()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var service=f.Sync; service.Checkpoint=stage=> {if(stage=="Retired") throw new Crash();};
        Assert.Throws<Crash>(()=>service.Synchronize(issued.Id));
        var cancelled=f.Invoices.Cancel(issued.Id,issued.Revision,"ابطال هنگام بازیابی"); Assert.True(cancelled.ExcelSync!.NeedsRecovery);
        f.Sync.Recover(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Get(issued.Id)!.State); Assert.Equal(InvoiceStatus.Cancelled,f.Invoices.Get(issued.Id).Status);
        Assert.Throws<DataValidationException>(()=>f.Invoices.Issue(f.Draft(),"2129"));
    }
    [Fact]
    public async Task ConcurrentRetryCannotDuplicateOrDowngradeCompletedSynchronization()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); using var ready=new ManualResetEventSlim(); using var release=new ManualResetEventSlim(); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage=="Prepared") {ready.Set(); if(!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();}};
        var first=Task.Run(()=>service.Synchronize(issued.Id));
        try {Assert.True(ready.Wait(TimeSpan.FromSeconds(10))); Assert.Throws<DataValidationException>(()=>f.Sync.Synchronize(issued.Id));}
        finally {release.Set();}
        Assert.Equal(ExcelSyncState.Completed,(await first).State); Assert.Equal(ExcelSyncState.Completed,f.Sync.Get(issued.Id)!.State);
        using var zip=ZipFile.OpenRead(f.Working); Assert.Equal(5,Sheets(zip).Count); Assert.Single(Directory.GetFiles(f.Files.BackupDirectory,"*.xlsx"));
    }
    [Theory]
    [InlineData("Backup")][InlineData("Validated")][InlineData("Prepared")]
    public void WriteFailuresRetainWorkingFileAndCanBeRetried(string boundary)
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage==boundary) throw new IOException("injected");};
        Assert.Equal(ExcelSyncState.Failed,service.Synchronize(issued.Id).State); Assert.Equal(before,ExcelPilotFixture.Hash(f.Working));
        Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
    }
    [Fact]
    public void CancellationDuringBuildStopsPublicationWithoutChangingWorkbook()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage=="Validated") f.Invoices.Cancel(issued.Id,issued.Revision,"ابطال هم‌زمان");};
        Assert.Equal(ExcelSyncState.Failed,service.Synchronize(issued.Id).State); Assert.Equal(before,ExcelPilotFixture.Hash(f.Working));
        Assert.Equal(InvoiceStatus.Cancelled,f.Invoices.Get(issued.Id).Status); Assert.False(f.Sync.Get(issued.Id)!.NeedsRecovery);
    }
    [Fact]
    public void PublicationCollisionNeverOverwritesUnexpectedFileAndRetainsBackupAndRecovery()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working); var service=f.Sync;
        service.Checkpoint=stage=> {if(stage=="Retired") File.WriteAllText(f.Working,"external file created during publication");};
        Assert.Equal(ExcelSyncState.Failed,service.Synchronize(issued.Id).State); var external=ExcelPilotFixture.Hash(f.Working);
        Assert.Equal(ExcelSyncState.Failed,f.Sync.Synchronize(issued.Id).State); Assert.Equal(external,ExcelPilotFixture.Hash(f.Working));
        Assert.Contains(Directory.GetFiles(f.Files.BackupDirectory,"*.xlsx"),p=>ExcelPilotFixture.Hash(p)==before); Assert.Equal(InvoiceStatus.Issued,f.Invoices.Get(issued.Id).Status);
    }
    [Theory]
    [InlineData("Prepared")][InlineData("Published")]
    public void UnexpectedExternalChangesDuringInterruptedRecoveryAreNotOverwritten(string boundary)
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var service=f.Sync; service.Checkpoint=stage=> {if(stage==boundary) throw new Crash();};
        Assert.Throws<Crash>(()=>service.Synchronize(issued.Id)); f.ModifyWorking(); var external=ExcelPilotFixture.Hash(f.Working);
        f.Sync.Recover(); Assert.Equal(ExcelSyncState.Failed,f.Sync.Get(issued.Id)!.State); Assert.Equal(external,ExcelPilotFixture.Hash(f.Working));
    }
    [Fact]
    public void ExclusiveHandleBlocksExternalWritesAndRenamesUntilPublish()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var service=f.Sync;
        service.Checkpoint=stage=>
        {
            if(stage!="Validated") return;
            Assert.Throws<IOException>(()=>File.WriteAllText(f.Working,"overwrite"));
            Assert.Throws<IOException>(()=>File.Move(f.Working,Path.Combine(f.Files.OutputDirectory,"stolen.xlsx")));
        };
        Assert.Equal(ExcelSyncState.Completed,service.Synchronize(issued.Id).State);
    }
    [Fact]
    public void CorruptStagedRecoveryCannotBePublished()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working); var service=f.Sync; service.Checkpoint=stage=> {if(stage=="Prepared") throw new Crash();};
        Assert.Throws<Crash>(()=>service.Synchronize(issued.Id));
        var temporary=(string)f.Db.Scalar("SELECT TemporaryPath FROM ExcelSyncJobs")!; File.WriteAllText(temporary,"broken staged output");
        Assert.Equal(ExcelSyncState.Failed,f.Sync.Synchronize(issued.Id).State); Assert.Equal(before,ExcelPilotFixture.Hash(f.Working));
    }
    [Fact]
    public void OldIssuedInvoiceCanBeManuallyQueuedButCancelledNumberRemainsReserved()
    {
        using var f=new ExcelPilotFixture(false); var issued=f.Issue(); Assert.Null(issued.ExcelSync); f.Sync.Connect(f.Working);
        Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
        var cancelled=f.Invoices.Cancel(issued.Id,issued.Revision,"آزمایش ابطال"); Assert.Equal(InvoiceStatus.Cancelled,cancelled.Status);
        Assert.Throws<DataValidationException>(()=>f.Invoices.Issue(f.Draft(),"2129")); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(issued.Id).State);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void SparseOrSelfClosingSummaryBlankRowsCanBeExtended(bool selfClosing)
    {
        using var f=new ExcelPilotFixture(false);
        using(var zip=ZipFile.Open(f.Working,ZipArchiveMode.Update))
        {
            var summary=Load(zip,"xl/worksheets/sheet4.xml");
            summary.Root!.Element(S+"sheetData")!.Elements(S+"row").Where(row=>(int)row.Attribute("r")!>=6 && (int)row.Attribute("r")!<100).Remove();
            if(selfClosing) Row(summary,5).AddAfterSelf(new XElement(S+"row",new XAttribute("r",6)));
            zip.GetEntry("xl/worksheets/sheet4.xml")!.Delete(); Write(zip,"xl/worksheets/sheet4.xml",summary);
        }
        f.Sync.Connect(f.Working); var first=f.Issue(); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(first.Id).State);
        var second=f.Issue(2130); Assert.Equal(ExcelSyncState.Completed,f.Sync.Synchronize(second.Id).State);
    }
    [Fact]
    public void CancellationBeforeSyncRetainsFailedJobAndReservedNumberWithoutCreatingSheet()
    {
        using var f=new ExcelPilotFixture(); var issued=f.Issue(); var before=ExcelPilotFixture.Hash(f.Working);
        f.QueueLegacy(issued.Id);f.Invoices.Cancel(issued.Id,issued.Revision,"آزمایش قبل از ارسال");
        Assert.Equal(ExcelSyncState.Failed,f.Sync.Synchronize(issued.Id).State); Assert.Equal(before,ExcelPilotFixture.Hash(f.Working));
        Assert.Throws<DataValidationException>(()=>f.Invoices.Issue(f.Draft(),"2129"));
        Assert.Equal(InvoiceStatus.Cancelled,f.Invoices.Get(issued.Id).Status);
    }
    [Fact]
    public void ChangingConnectionCannotStrandPendingJob()
    {
        using var f=new ExcelPilotFixture(); f.QueueLegacy(f.Issue().Id); var other=Path.Combine(f.Files.OutputDirectory,"other.xlsx"); File.Copy(f.Working,other);
        Assert.Throws<DataValidationException>(()=>f.Sync.Connect(other)); Assert.Equal(f.Working,f.Sync.Connection().WorkbookPath);
    }
    [Fact]
    public void SchemaSixPreservesSnapshotsNumbersCancellationRelationshipsAndRollsBackOnFailure()
    {
        using var db=new TestDatabase(5);
        db.Scalar("""
            INSERT INTO Invoices(InvoiceNumber,Status,IssuedAt,CancelledAt,CancelledBy,CancellationReason,InvoiceDate,Notes,CustomerNameSnapshot)
            VALUES('90','Cancelled','2026-10-16','2026-10-17','actor','reason','2026-10-16','historical','buyer');
            INSERT INTO Invoices(ReplacesInvoiceId,InvoiceDate,ProposedInvoiceNumber,CustomerNameSnapshot) VALUES(1,'2026-10-17',91,'buyer');
            INSERT INTO AuditLogs(EntityType,EntityId,Action) VALUES('Invoice','1','old');
            CREATE TABLE ExcelSyncJobs(Conflict INTEGER);
            """);
        Assert.Throws<SqliteException>(()=>new DatabaseInitializer(db.Paths).Initialize());
        Assert.Equal(5L,db.Scalar("PRAGMA user_version")); Assert.Equal(0L,db.Scalar("SELECT count(*) FROM sqlite_master WHERE name='ExcelConnection'"));
        db.Scalar("DROP TABLE ExcelSyncJobs"); new DatabaseInitializer(db.Paths).Initialize(); new DatabaseInitializer(db.Paths).Initialize();
        Assert.Equal(7L, db.Scalar("PRAGMA user_version")); Assert.Equal("historical",db.Scalar("SELECT Notes FROM Invoices WHERE Id=1"));
        Assert.Equal("reason",db.Scalar("SELECT CancellationReason FROM Invoices WHERE Id=1")); Assert.Equal(1L,db.Scalar("SELECT ReplacesInvoiceId FROM Invoices WHERE Id=2"));
        Assert.Equal(91L,db.Scalar("SELECT ProposedInvoiceNumber FROM Invoices WHERE Id=2")); Assert.Equal(2L,db.Scalar("SELECT count(*) FROM InvoiceStatusHistory")); Assert.Equal(1L,db.Scalar("SELECT count(*) FROM AuditLogs"));
        Assert.Equal("ok",db.Scalar("PRAGMA integrity_check"));
    }
}
