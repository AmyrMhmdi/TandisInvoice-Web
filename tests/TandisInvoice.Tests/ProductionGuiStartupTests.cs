using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using TandisInvoice.App;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class ProductionGuiStartupTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"TandisInvoice.GuiStartup",Guid.NewGuid().ToString("N"));
    private ApplicationPaths Paths=>ApplicationPaths.ForProduction(Path.Combine(root,"Local"),Path.Combine(root,"Install"));
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static object? Sql(ApplicationPaths paths,string text)
    {using var db=new SqliteConnectionFactory(paths).OpenConnection(false);using var q=db.CreateCommand();q.CommandText=text;return q.ExecuteScalar();}
    private ApplicationPaths Existing(string mode="Active")
    {
        var paths=Paths;new DatabaseInitializer(new ApplicationPaths(paths.RootDirectory)).Initialize();Sql(paths,$"UPDATE DeploymentState SET Mode='{mode}'");return paths;
    }
    private static InvoiceDocument Issue(ApplicationPaths paths)
    {
        var masters=new SqliteMasterDataStore(new(paths));masters.SaveCompanySettings(new() {CompanyName="فروشندهٔ ساختگی",NextInvoiceNumber=7000,BankName="بانک ساختگی",BankInformation="اطلاعات حساب ساختگی"});
        var buyer=masters.SaveCustomer(new() {Name="خریدار ساختگی"});var product=masters.SaveProduct(new() {Name="کالای ساختگی",Unit="عدد",DefaultUnitPriceMinor=1000});
        return new SqliteInvoiceStore(new(paths)).Issue(new() {Customer=CustomerSnapshot.From(buyer),Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit=product.Unit,QuantityMicros=1250000,UnitPriceRials=1000}]},"7000");
    }
    [Theory]
    [InlineData(1)][InlineData(2)]
    public void CancellingEitherFreshGuiConfirmationCreatesNothing(int cancelAt)
    {
        var paths=Paths;var calls=0;Assert.Equal(ProductionStartupState.Fresh,new ProductionSetup().Inspect(paths));Assert.False(Directory.Exists(root));
        Assert.Null(ProductionStartup.OpenNormal(paths,text=>{calls++;Assert.DoesNotContain("--",text);return calls!=cancelAt;}));Assert.Equal(cancelAt,calls);Assert.False(Directory.Exists(root));
    }
    [Fact]
    public void FreshGuiSetupIsEmptySchemaSevenAndRestartNeverPromptsOrChangesBytes()
    {
        var paths=Paths;var calls=0;Assert.Same(paths,ProductionStartup.OpenNormal(paths,text=>{calls++;Assert.DoesNotContain("--",text);return true;}));Assert.Equal(2,calls);
        Assert.Equal(7L,Sql(paths,"PRAGMA user_version"));Assert.Equal(DBNull.Value,Sql(paths,"SELECT NextInvoiceNumber FROM CompanySettings"));
        foreach(var table in new[]{"Invoices","InvoiceItems","Customers","Products","ExcelConnection","ExcelSyncJobs"})Assert.Equal(0L,Sql(paths,"SELECT count(*) FROM "+table));
        Assert.True(new SqliteBusinessWorkflowStore(new(paths)).Available);Assert.Equal(0L,Sql(paths,"SELECT count(*) FROM sqlite_master WHERE name LIKE 'Proforma%'"));
        var hash=Hash(paths.DatabasePath);Assert.Same(paths,ProductionStartup.OpenNormal(paths,_=>throw new InvalidOperationException("Unexpected prompt")));new DatabaseInitializer(paths).Initialize();Assert.Equal(hash,Hash(paths.DatabasePath));
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void ExistingIssuedProductionMayDeclineOrEnableWorkflowWithVerifiedBackup(bool enable)
    {
        var paths=Existing();var issued=Issue(paths);var invoices=new SqliteInvoiceStore(new(paths));var original=JsonSerializer.Serialize(invoices.Get(issued.Id));var hash=Hash(paths.DatabasePath);var calls=0;
        Assert.Same(paths,ProductionStartup.OpenNormal(paths,text=>{calls++;Assert.Contains("پشتیبان",text);Assert.Contains("انصراف",text);return enable;}));Assert.Equal(1,calls);
        var workflow=new SqliteBusinessWorkflowStore(new(paths));Assert.Equal(enable,workflow.Available);Assert.Equal(7L,Sql(paths,"PRAGMA user_version"));
        Assert.Equal(original,JsonSerializer.Serialize(invoices.Get(issued.Id)));Assert.Equal(7001L,Sql(paths,"SELECT NextInvoiceNumber FROM CompanySettings"));
        if(!enable) {Assert.Equal(hash,Hash(paths.DatabasePath));Assert.Empty(Directory.GetFileSystemEntries(paths.BackupDirectory));return;}
        Assert.Single(workflow.BankAccounts());var backups=new BackupRecoveryService(new(paths));var backup=Directory.GetDirectories(paths.BackupDirectory).Single();backups.Verify(backup);
        var restored=RestoreReview.OpenPaths(backups.RestoreIsolated(backup).RootDirectory);Assert.Equal(original,JsonSerializer.Serialize(new SqliteInvoiceStore(new(restored)).Get(issued.Id)));
        hash=Hash(paths.DatabasePath);ProductionStartup.OpenNormal(paths,_=>throw new InvalidOperationException("Unexpected repeat prompt"));Assert.Equal(hash,Hash(paths.DatabasePath));
    }
    [Fact]
    public void FailedGuiBackupCannotEnableWorkflowAndCanRetrySafely()
    {
        var paths=Existing();var issued=Issue(paths);var backup=new BackupRecoveryService(new(paths));var blocked=Path.Combine(root,"backup-is-a-file");File.WriteAllText(blocked,"synthetic sentinel");backup.SaveOptions(new(blocked));var hash=Hash(paths.DatabasePath);
        Assert.Throws<DataValidationException>(()=>ProductionStartup.OpenNormal(paths,_=>true));Assert.Equal(hash,Hash(paths.DatabasePath));Assert.False(new SqliteBusinessWorkflowStore(new(paths)).Available);Assert.Equal("synthetic sentinel",File.ReadAllText(blocked));
        backup.SaveOptions(new(paths.BackupDirectory));ProductionStartup.OpenNormal(paths,_=>true);Assert.True(new SqliteBusinessWorkflowStore(new(paths)).Available);Assert.Equal("7000",new SqliteInvoiceStore(new(paths)).Get(issued.Id).InvoiceNumber);
    }
    [Theory]
    [InlineData("empty-directory")][InlineData("orphan-wal")][InlineData("legacy")][InlineData("ambiguous-backup")]
    public void AmbiguousDataBlocksBeforeAnySetupPrompt(string kind)
    {
        var paths=Paths;var file=kind switch
        {
            "legacy"=>Path.Combine(Path.GetDirectoryName(paths.RootDirectory)!,"Data","company.db"),
            "ambiguous-backup"=>Path.Combine(Path.GetDirectoryName(paths.RootDirectory)!,"Backups","keep.txt"),
            _=>paths.DatabasePath+"-wal"
        };
        if(kind=="empty-directory")Directory.CreateDirectory(paths.RootDirectory);
        else {Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"synthetic existing data");}
        var hash=kind=="empty-directory" ? "" : Hash(file);var calls=0;
        Assert.ThrowsAny<Exception>(()=>ProductionStartup.OpenNormal(paths,_=>{calls++;return true;}));Assert.Equal(0,calls);
        if(kind!="empty-directory")Assert.Equal(hash,Hash(file));Assert.False(File.Exists(paths.DatabasePath));
    }
    [Theory]
    [InlineData("Pilot")][InlineData("Unconfigured")][InlineData("moved")][InlineData("newer")][InlineData("corrupt")][InlineData("empty")][InlineData("unknown-workflow")]
    public void InvalidExistingDatabaseNeverFallsBackToFreshSetup(string kind)
    {
        var paths=Existing();
        if(kind is "Pilot" or "Unconfigured")Sql(paths,$"UPDATE DeploymentState SET Mode='{kind}'");
        if(kind=="moved")Sql(paths,"UPDATE DeploymentState SET HostName='ANOTHER-SYNTHETIC-HOST'");
        if(kind=="newer")Sql(paths,"PRAGMA user_version=8");
        if(kind=="unknown-workflow")Sql(paths,"CREATE TABLE BusinessWorkflowSchema(Id INTEGER,Version INTEGER); INSERT INTO BusinessWorkflowSchema VALUES(1,2)");
        if(kind is "corrupt" or "empty")File.WriteAllText(paths.DatabasePath,kind=="empty" ? "" : "synthetic invalid database");
        var hash=Hash(paths.DatabasePath);var calls=0;Assert.ThrowsAny<Exception>(()=>ProductionStartup.OpenNormal(paths,_=>{calls++;return true;}));Assert.Equal(0,calls);Assert.Equal(hash,Hash(paths.DatabasePath));
    }
    [Fact]
    public void GuiConfirmationDoesNotOverrideDataThatAppearsDuringSetup()
    {
        var paths=Paths;var sentinel=Path.Combine(paths.RootDirectory,"keep.txt");var calls=0;
        Assert.Throws<DataValidationException>(()=>ProductionStartup.OpenNormal(paths,_=>{if(++calls==1) {Directory.CreateDirectory(paths.RootDirectory);File.WriteAllText(sentinel,"synthetic concurrent data");}return true;}));
        Assert.Equal("synthetic concurrent data",File.ReadAllText(sentinel));Assert.False(File.Exists(paths.DatabasePath));
    }
    [Fact]
    public void TestEnvironmentIsNeverRoutedThroughProductionGuiSetup()
    {
        var test=new ApplicationPaths(Path.Combine(root,"Pilot"));new DatabaseInitializer(test,pilot:true).Initialize();var hash=Hash(test.DatabasePath);
        Assert.Throws<DataValidationException>(()=>ProductionStartup.OpenNormal(test,_=>throw new InvalidOperationException("Must not prompt")));Assert.Equal(hash,Hash(test.DatabasePath));
    }
    [Fact]
    public void V1AssembliesExcludeV2ProformaTypes()
    {
        Assert.Null(typeof(InvoiceDocument).Assembly.GetType("TandisInvoice.Core.Invoicing.ProformaDocument"));
        Assert.Null(typeof(ProductionSetup).Assembly.GetType("TandisInvoice.Infrastructure.SqliteProformaStore"));
        Assert.Null(typeof(ProductionStartup).Assembly.GetType("TandisInvoice.App.Views.ProformaView"));
    }
    public void Dispose()
    {
        var target=Path.GetFullPath(root);var parent=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"TandisInvoice.GuiStartup"))+Path.DirectorySeparatorChar;
        if(!target.StartsWith(parent,StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(Path.GetFileName(target),"N",out _))throw new InvalidOperationException("Unsafe test cleanup.");
        if(Directory.Exists(target))Directory.Delete(target,true);
    }
}
