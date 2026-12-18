using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class RestorePathRemappingTests
{
    private sealed class Fixture : IDisposable
    {
        internal RevisionFixture Data {get;}=new();
        private readonly SummaryFixture workbook=new();private readonly DetailFixture history=new();
        internal string Working=>Path.Combine(Data.Files.OutputDirectory,"working.xlsx");
        internal string Base=>Path.Combine(Data.Files.BackupDirectory,"base.xlsx");
        internal string Retired=>Path.Combine(Data.Files.BackupDirectory,"retired.xlsx");
        internal string Temp=>Path.Combine(Data.Files.StageDirectory,"output.xlsx");
        internal Fixture(string phase)
        {
            Data.Corrections.Correct(Data.Change(),"Synthetic path-remap test",true);
            var importer=new SqliteLegacyHistoryImportStore(Data.Factory,Data.Files);Assert.Equal(2,importer.Import(importer.Prepare(history.PathName)).Imported);
            Data.Files.PrepareDirectories();File.Copy(workbook.PathName,Base);var baseHash=BackupPackage.Hash(Base);
            workbook.Edit(d=>ExcelXml.Value(d,"G2","Synthetic newer workbook"));var outputHash=BackupPackage.Hash(workbook.PathName);
            if(phase!="retired")File.Copy(phase=="prepared"?Base:workbook.PathName,Working);
            if(phase is "prepared" or "retired")File.Copy(workbook.PathName,Temp);
            if(phase is "retired" or "published")File.Copy(Base,Retired);
            using var db=Data.Factory.OpenConnection();using var q=db.CreateCommand();q.CommandText="""
                INSERT INTO ExcelConnection VALUES(1,$working,$expected);
                INSERT INTO ExcelSyncJobs(InvoiceId,WorkbookPath,Status,UpdatedAt,BaseHash,OutputHash,TemporaryPath,BackupPath,RetiredPath)
                VALUES($id,$working,$status,'Synthetic',$base,$output,$temp,$backup,$retired);
                """;
            q.Parameters.AddWithValue("$working",Working);q.Parameters.AddWithValue("$expected",phase=="completed"?outputHash:baseHash);q.Parameters.AddWithValue("$id",Data.Original.Id);
            q.Parameters.AddWithValue("$status",phase=="completed"?"Completed":"Pending");q.Parameters.AddWithValue("$base",baseHash);q.Parameters.AddWithValue("$output",outputHash);
            q.Parameters.AddWithValue("$temp",Temp);q.Parameters.AddWithValue("$backup",Base);q.Parameters.AddWithValue("$retired",Retired);q.ExecuteNonQuery();
        }
        public void Dispose(){history.Dispose();workbook.Dispose();Data.Dispose();}
    }
    private static string Snapshot(string path)
    {
        using var db=BackupPackage.OpenDatabase(path);var tables=new List<string>();using(var q=db.CreateCommand()){q.CommandText="SELECT name FROM sqlite_master WHERE type='table' AND name<>'DeploymentState' ORDER BY name";using var r=q.ExecuteReader();while(r.Read())tables.Add(r.GetString(0));}
        var data=new Dictionary<string,List<object?[]>>();foreach(var table in tables)
        {
            using var q=db.CreateCommand();q.CommandText="SELECT * FROM \""+table.Replace("\"","\"\"")+"\" ORDER BY rowid";using var r=q.ExecuteReader();var rows=new List<object?[]>();while(r.Read())
            {var row=new object[r.FieldCount];r.GetValues(row);if(table is "ExcelConnection" or "ExcelSyncJobs")for(var i=0;i<row.Length;i++)if(r.GetName(i) is "WorkbookPath" or "TemporaryPath" or "BackupPath" or "RetiredPath")row[i]="<operational path>";rows.Add(row.Select(v=>v is DBNull?null:v).ToArray());}data[table]=rows;
        }
        return JsonSerializer.Serialize(data);
    }
    private static Dictionary<string,string> Hashes(string root)=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).ToDictionary(p=>Path.GetRelativePath(root,p),BackupPackage.Hash);
    [Theory]
    [InlineData("completed")][InlineData("prepared")][InlineData("retired")][InlineData("published")]
    public void RemapsOnlyOperationalPathsAndCanBackUpAgainWithoutOriginalMachine(string phase)
    {
        using var f=new Fixture(phase);var service=f.Data.Backups;var saved=service.Create();var original=BackupPackage.Hash(f.Data.Paths.DatabasePath);var package=Hashes(saved.Directory);var business=Snapshot(f.Data.Paths.DatabasePath);
        var sourceFiles=Directory.GetFiles(f.Data.Files.OutputDirectory,"*.xlsx",SearchOption.AllDirectories).ToDictionary(p=>p,BackupPackage.Hash);
        var restore=service.RestoreIsolated(saved.Directory);var paths=RestoreReview.OpenPaths(restore.RootDirectory);var mapping=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(restore.RootDirectory,"RecoveryFiles.json")))!;
        var manifest=BackupPackage.ReadVerified(saved.Directory);foreach(var file in manifest.Files.Where(p=>p.Kind!="Database"))
        {Assert.StartsWith(paths.RootDirectory+Path.DirectorySeparatorChar,mapping[file.OriginalPath]);Assert.Equal(file.Sha256,BackupPackage.Hash(mapping[file.OriginalPath]));}
        Assert.Equal(business,Snapshot(paths.DatabasePath));Assert.Equal(original,BackupPackage.Hash(f.Data.Paths.DatabasePath));
        using(var db=BackupPackage.OpenDatabase(paths.DatabasePath))
        {
            Assert.Equal(mapping[f.Working],BackupPackage.Scalar(db,"SELECT WorkbookPath FROM ExcelConnection"));Assert.Equal(mapping[f.Working],BackupPackage.Scalar(db,"SELECT WorkbookPath FROM ExcelSyncJobs"));
            Assert.Equal(mapping[f.Base],BackupPackage.Scalar(db,"SELECT BackupPath FROM ExcelSyncJobs"));Assert.Equal("RestoreReview",BackupPackage.Scalar(db,"SELECT Mode FROM DeploymentState"));
            if(phase=="completed"){Assert.Equal(f.Temp,BackupPackage.Scalar(db,"SELECT TemporaryPath FROM ExcelSyncJobs"));Assert.Equal(f.Retired,BackupPackage.Scalar(db,"SELECT RetiredPath FROM ExcelSyncJobs"));}
            using var source=BackupPackage.OpenDatabase(f.Data.Paths.DatabasePath);Assert.Equal(BackupPackage.Scalar(source,"SELECT sql FROM sqlite_master WHERE name='ExcelSync_TargetImmutable'"),BackupPackage.Scalar(db,"SELECT sql FROM sqlite_master WHERE name='ExcelSync_TargetImmutable'"));
        }
        var held=new List<FileStream>();var restoredHash=BackupPackage.Hash(paths.DatabasePath);var copies=new BackupRecoveryService(new(paths));
        try
        {
            foreach(var path in sourceFiles.Keys.Append(f.Data.Paths.DatabasePath).Concat(Directory.GetFiles(saved.Directory,"*",SearchOption.AllDirectories)))held.Add(new(path,FileMode.Open,FileAccess.Read,FileShare.None));
            var second=copies.Create();copies.Verify(second.Directory);Assert.StartsWith(paths.BackupDirectory+Path.DirectorySeparatorChar,second.Directory);
            Assert.Equal("Full",BackupPackage.ReadVerified(second.Directory).Purpose);Assert.Equal(restoredHash,BackupPackage.Hash(paths.DatabasePath));
            var again=copies.RestoreIsolated(second.Directory);Assert.Equal(business,Snapshot(RestoreReview.OpenPaths(again.RootDirectory).DatabasePath));
            using var readonlyDb=new SqliteConnectionFactory(paths).OpenConnection();using var write=readonlyDb.CreateCommand();write.CommandText="UPDATE CompanySettings SET NextInvoiceNumber=1";Assert.Throws<SqliteException>(()=>write.ExecuteNonQuery());
            Assert.Throws<DataValidationException>(()=>copies.SaveOptions(new(paths.BackupDirectory)));Assert.Null(copies.CreateIfDue());
        }
        finally {foreach(var handle in held)handle.Dispose();}
        Assert.Equal(original,BackupPackage.Hash(f.Data.Paths.DatabasePath));Assert.Equal(package,Hashes(saved.Directory));foreach(var file in sourceFiles)Assert.Equal(file.Value,BackupPackage.Hash(file.Key));
    }
    private static string Tampered(Fixture f,string source,Action<JsonObject,string> edit)
    {
        var root=Path.Combine(f.Data.Root,"Tampered-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        foreach(var file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){var target=Path.Combine(root,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
        var path=Path.Combine(root,"manifest.json");var json=JsonNode.Parse(File.ReadAllText(path))!.AsObject();edit(json,root);
        File.WriteAllText(path,json.ToJsonString());File.WriteAllText(Path.Combine(root,"manifest.sha256"),BackupPackage.Hash(path));return root;
    }
    [Theory]
    [InlineData("missing")][InlineData("ambiguous")][InlineData("unsafe")][InlineData("hash")]
    public void InvalidMappingsFailWithoutPublishingOrChangingSource(string kind)
    {
        using var f=new Fixture("prepared");var service=f.Data.Backups;var saved=service.Create();var original=BackupPackage.Hash(f.Data.Paths.DatabasePath);var package=Hashes(saved.Directory);
        var invalid=Tampered(f,saved.Directory,(json,root)=>
        {
            var files=json["Files"]!.AsArray();
            if(kind=="missing") {var item=files.Single(n=>n!["OriginalPath"]!.GetValue<string>()==f.Temp)!;File.Delete(BackupPackage.Resolve(root,item["RelativePath"]!.GetValue<string>()));files.Remove(item);}
            else if(kind=="unsafe")files[1]!["RelativePath"]="../../escape.xlsx";
            else
            {
                var database=Path.Combine(root,"database","company.db");using(var db=BackupPackage.OpenDatabase(database,true))using(var q=db.CreateCommand())
                {q.CommandText=kind=="ambiguous"?"UPDATE ExcelSyncJobs SET TemporaryPath=BackupPath":"UPDATE ExcelSyncJobs SET BaseHash='"+new string('0',64)+"'";q.ExecuteNonQuery();}
                var item=files.Single(n=>n!["Kind"]!.GetValue<string>()=="Database")!;item["Sha256"]=BackupPackage.Hash(database);item["Length"]=new FileInfo(database).Length;
            }
        });
        Assert.Throws<DataValidationException>(()=>service.RestoreIsolated(invalid));Assert.Equal(original,BackupPackage.Hash(f.Data.Paths.DatabasePath));Assert.Equal(package,Hashes(saved.Directory));
        if(Directory.Exists(f.Data.Paths.RestoreDirectory))Assert.All(Directory.GetDirectories(f.Data.Paths.RestoreDirectory),p=>Assert.False(File.Exists(Path.Combine(p,"RecoveryReview.json"))));
    }
    [Fact]
    public void InterruptedPathUpdateRollsBackAndRestoresImmutableTrigger()
    {
        using var f=new Fixture("completed");var service=f.Data.Backups;var saved=service.Create();var original=BackupPackage.Hash(f.Data.Paths.DatabasePath);
        service.Checkpoint=p=>{if(p=="RestoreRemapped")throw new IOException("Synthetic interruption");};Assert.Throws<DataValidationException>(()=>service.RestoreIsolated(saved.Directory));
        var root=Assert.Single(Directory.GetDirectories(f.Data.Paths.RestoreDirectory));Assert.False(File.Exists(Path.Combine(root,"RecoveryReview.json")));
        using var db=BackupPackage.OpenDatabase(Path.Combine(root,"Data","company.db"));Assert.Equal(f.Working,BackupPackage.Scalar(db,"SELECT WorkbookPath FROM ExcelSyncJobs"));Assert.NotNull(BackupPackage.Scalar(db,"SELECT sql FROM sqlite_master WHERE name='ExcelSync_TargetImmutable'"));Assert.Equal(original,BackupPackage.Hash(f.Data.Paths.DatabasePath));
    }
    [Fact]
    public void ChangedLocalMappingCannotExportAnExternalFile()
    {
        using var f=new Fixture("completed");var saved=f.Data.Backups.Create();var restored=f.Data.Backups.RestoreIsolated(saved.Directory);var paths=RestoreReview.OpenPaths(restored.RootDirectory);var before=BackupPackage.Hash(paths.DatabasePath);
        var path=Path.Combine(paths.RootDirectory,"RecoveryFiles.json");var map=JsonNode.Parse(File.ReadAllText(path))!;map[f.Working]=f.Working;File.WriteAllText(path,map.ToJsonString());
        Assert.Throws<DataValidationException>(()=>new BackupRecoveryService(new(paths)).Create());Assert.Equal(before,BackupPackage.Hash(paths.DatabasePath));Assert.False(Directory.Exists(paths.BackupDirectory));
    }
}
