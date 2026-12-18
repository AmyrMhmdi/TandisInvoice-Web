using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class CorrectionSavePerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void MeasureSaveWithRepresentativeTestArtifactHistory()
    {
        using var f=new RevisionFixture();f.Files.PrepareDirectories();
        // Match the observed TEST shape using ONLY synthetic invoices and read-only Reference copies:
        // 20 invoices, 69 rows, 2 prior revisions, 17 legacy jobs, 29 files / 15 unique contents.
        for(var i=1;i<20;i++)
        {
            f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,
                Items=Enumerable.Range(0,i<=11 ? 4 : 3).Select(_=>f.Original.Items[0] with {StoredAmounts=null}).ToArray()},(100+i).ToString());
        }
        var first=f.Corrections.Correct(f.Original with {Notes="Synthetic earlier correction"},"Fixture history",true);
        f.Corrections.Correct(first with {Notes="Synthetic second correction"},"Fixture history",true);
        var workbook=Path.Combine(f.Files.OutputDirectory,"performance.xlsx");var versions=new List<(string Path,string Hash)>();
        for(var i=0;i<15;i++)
        {
            var path=i==14 ? workbook : Path.Combine(f.Files.BackupDirectory,$"old-{i}.xlsx");File.Copy(ExcelPilotFixture.Reference,path);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            using(var writer=new StreamWriter(zip.CreateEntry("docProps/synthetic-version.xml").Open()))writer.Write($"<version>{i}</version>");
            versions.Add((path,ExcelPilotFixture.Hash(path)));
        }
        string Esc(string value)=>value.Replace("'","''");
        f.Sql($"INSERT INTO ExcelConnection VALUES(1,'{Esc(workbook)}','{versions[14].Hash}')");
        for(var i=0;i<17;i++)
        {
            var invoice=f.Invoices.List().OrderBy(x=>x.Id).ElementAt(i);
            if(i>=14){f.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt) VALUES({invoice.Id},'Failed','{Esc(workbook)}','','Synthetic')");continue;}
            var retired=Path.Combine(f.Files.StageDirectory,$"retired-{i}.xlsx");File.Copy(versions[i].Path,retired);
            var temporary=Path.Combine(f.Files.StageDirectory,$"stage-{i}.xlsx");
            f.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt,BaseHash,OutputHash,BackupPath,TemporaryPath,RetiredPath) VALUES({invoice.Id},'Completed','{Esc(workbook)}','','Synthetic','{versions[i].Hash}','{versions[i+1].Hash}','{Esc(versions[i].Path)}','{Esc(temporary)}','{Esc(retired)}')");
        }
        var before=f.Invoices.Get(f.Original.Id);var hashes=Directory.GetFiles(f.Files.OutputDirectory,"*.xlsx",SearchOption.AllDirectories).ToDictionary(p=>p,ExcelPilotFixture.Hash);
        var measures=new Dictionary<string,double>();var backups=f.Backups;
        backups.Timing=(phase,time)=>measures["Backup."+phase]=measures.GetValueOrDefault("Backup."+phase)+time.TotalMilliseconds;
        var corrections=new SqliteInvoiceCorrectionStore(f.Factory,f.Files,backups);
        corrections.Timing=(phase,time)=>measures["Save."+phase]=time.TotalMilliseconds;
        var timer=Stopwatch.StartNew();var corrected=corrections.Correct(f.Change(before) with {Items=[..f.Change(before).Items,f.Original.Items[0] with {StoredAmounts=null}]},"Isolated representative measurement",true);
        timer.Stop();measures["MeasuredWall"]=timer.Elapsed.TotalMilliseconds;
        output.WriteLine(JsonSerializer.Serialize(measures));
        output.WriteLine($"DatabaseBytes={new FileInfo(f.Paths.DatabasePath).Length}; SourceFiles={hashes.Count}; SourceBytes={hashes.Keys.Sum(p=>new FileInfo(p).Length)}; DistinctContents={hashes.Values.Distinct().Count()}");
        Assert.Equal(2,corrected.Items.Count);Assert.Equal(3,corrections.History(corrected.Id).Count);
        foreach(var entry in hashes)Assert.Equal(entry.Value,ExcelPilotFixture.Hash(entry.Key));
        Assert.Equal(20L,f.Sql("SELECT count(*) FROM Invoices"));Assert.Equal(70L,f.Sql("SELECT count(*) FROM InvoiceItems"));
        var manifest=BackupPackage.ReadVerified(corrections.History(corrected.Id)[0].BackupPath);
        Assert.Equal("SqliteCorrectionCheckpoint",manifest.Purpose);Assert.Equal("Database",Assert.Single(manifest.Files).Kind);
        Assert.Equal(0,measures["Backup.WorkbookHash"]);Assert.Equal(0,measures["Backup.WorkbookCopyAndDestinationHash"]);Assert.Equal(0,measures["Backup.WorkbookXml"]);
        // Measure UI-model completion against the same representative environment, without windows/controls.
        corrections.Timing=null;backups.Timing=null;using var traceText=new StringWriter();using var listener=new TextWriterTraceListener(traceText);
        Trace.Listeners.Add(listener);
        try
        {
            WpfTest.Run(async()=>
            {
                var model=new InvoiceEditorViewModel(new SqliteMasterDataStore(f.Factory),f.Invoices,corrected.Id,corrections:corrections,confirmCorrection:_=>true);
                await model.InitializeAsync();model.BeginCorrectionCommand.Execute(null);model.Notes="Synthetic UI completion";model.CorrectionReason="Synthetic timing";
                var uiTimer=Stopwatch.StartNew();await model.CommitCorrectionAsync();uiTimer.Stop();
                output.WriteLine($"CompleteUiSaveMs={uiTimer.Elapsed.TotalMilliseconds:F3}");Assert.False(model.IsError,model.Message);Assert.False(model.IsBusy);Assert.False(model.IsCorrecting);
            });
            listener.Flush();output.WriteLine(string.Join(Environment.NewLine,traceText.ToString().Split(Environment.NewLine).Where(s=>s.StartsWith("InvoiceCorrection.UI."))));
        }
        finally {Trace.Listeners.Remove(listener);}
    }
}
