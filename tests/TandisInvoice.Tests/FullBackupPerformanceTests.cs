using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure.Backup;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class FullBackupPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void MeasureRepresentativeFullBackupWithExistingBackupAndRepeatedWorkbookContents()
    {
        using var f=new RevisionFixture();f.Files.PrepareDirectories();
        for(var i=1;i<17;i++)f.Invoices.Issue(f.Original with {Id=0,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null},(100+i).ToString());
        var workbook=Path.Combine(f.Files.OutputDirectory,"full-backup.xlsx");var versions=new List<(string Path,string Hash)>();
        for(var i=0;i<15;i++)
        {
            var path=i==14 ? workbook : Path.Combine(f.Files.BackupDirectory,$"historical-{i}.xlsx");
            File.Copy(ExcelPilotFixture.Reference,path);
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            using(var writer=new StreamWriter(zip.CreateEntry("docProps/isolated-backup-version.xml").Open()))writer.Write($"<version>{i}</version>");
            versions.Add((path,ExcelPilotFixture.Hash(path)));
        }
        string Esc(string value)=>value.Replace("'","''");
        f.Sql($"INSERT INTO ExcelConnection VALUES(1,'{Esc(workbook)}','{versions[14].Hash}')");
        for(var i=0;i<17;i++)
        {
            var invoice=f.Invoices.List().OrderBy(v=>v.Id).ElementAt(i);
            if(i>=14) {f.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt) VALUES({invoice.Id},'Failed','{Esc(workbook)}','','Isolated')");continue;}
            var retired=Path.Combine(f.Files.StageDirectory,$"retired-{i}.xlsx");File.Copy(versions[i].Path,retired);
            var temporary=Path.Combine(f.Files.StageDirectory,$"absent-{i}.xlsx");
            f.Sql($"INSERT INTO ExcelSyncJobs(InvoiceId,Status,WorkbookPath,Error,UpdatedAt,BaseHash,OutputHash,BackupPath,TemporaryPath,RetiredPath) VALUES({invoice.Id},'Completed','{Esc(workbook)}','','Isolated','{versions[i].Hash}','{versions[i+1].Hash}','{Esc(versions[i].Path)}','{Esc(temporary)}','{Esc(retired)}')");
        }
        var sources=Directory.GetFiles(f.Files.OutputDirectory,"*.xlsx",SearchOption.AllDirectories).ToDictionary(p=>p,ExcelPilotFixture.Hash);
        Assert.Equal(29,sources.Count);Assert.Equal(15,sources.Values.Distinct().Count());
        var before=ExcelPilotFixture.Hash(f.Paths.DatabasePath);
        var measures=new Dictionary<string,double>();var backups=f.Backups;
        var label="seed";
        backups.Timing=(phase,time)=>
        {
            var key=label+"."+phase;measures[key]=measures.GetValueOrDefault(key)+time.TotalMilliseconds;
            var progress=Environment.GetEnvironmentVariable("TANDIS_FULL_BACKUP_PROGRESS");
            if(progress is not null)File.WriteAllText(progress,JsonSerializer.Serialize(measures));
        };
        var seed=backups.CreatePreservingExisting();label="measured";
        var timer=Stopwatch.StartNew();var result=backups.Create();timer.Stop();measures["measured.Wall"]=timer.Elapsed.TotalMilliseconds;
        var manifest=JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(Path.Combine(result.Directory,"manifest.json")),BackupPackage.Json)!;
        Assert.Equal("Full",manifest.Purpose);Assert.Equal(30,manifest.Files.Count);
        Assert.Equal(1,manifest.Files.Count(p=>p.Kind=="Workbook"));Assert.Equal(28,manifest.Files.Count(p=>p.Kind=="SyncArtifact"));
        Assert.Equal(29,Directory.GetFiles(Path.Combine(result.Directory,"files"),"*.xlsx").Length);
        Assert.True(Directory.Exists(seed.Directory));
        foreach(var file in manifest.Files)Assert.Equal(file.Sha256,BackupPackage.Hash(BackupPackage.Resolve(result.Directory,file.RelativePath)));
        foreach(var source in sources)Assert.Equal(source.Value,ExcelPilotFixture.Hash(source.Key));
        Assert.Equal(before,ExcelPilotFixture.Hash(f.Paths.DatabasePath));
        var report=new {TimesMs=measures,SourceFiles=sources.Count,DistinctContents=sources.Values.Distinct().Count(),SourceBytes=sources.Keys.Sum(p=>new FileInfo(p).Length),DatabaseBytes=new FileInfo(f.Paths.DatabasePath).Length,Payloads=manifest.Files.Count};
        output.WriteLine(JsonSerializer.Serialize(report));
        var destination=Environment.GetEnvironmentVariable("TANDIS_FULL_BACKUP_REPORT");
        if(destination is not null)File.WriteAllText(destination,JsonSerializer.Serialize(report));
    }
}
