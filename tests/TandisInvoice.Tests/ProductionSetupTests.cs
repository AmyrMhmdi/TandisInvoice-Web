using System.IO;
using System.Security.Cryptography;
using TandisInvoice.App;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class ProductionSetupTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"TandisInvoice.SetupTests",Guid.NewGuid().ToString("N"));
    private ApplicationPaths Paths=>ApplicationPaths.ForProduction(Path.Combine(root,"Local"),Path.Combine(root,"Install"));
    private static byte[] Hash(string file)=>SHA256.HashData(File.ReadAllBytes(file));
    private static object? Sql(ApplicationPaths paths,string sql)
    {using var db=new SqliteConnectionFactory(paths).OpenConnection();using var q=db.CreateCommand();q.CommandText=sql;return q.ExecuteScalar();}

    [Fact]
    public void OrdinaryFirstRunRequiresExplicitSetupWithoutCreatingDatabase()
    {
        var paths=Paths;Assert.Throws<DataValidationException>(()=>new DatabaseInitializer(paths).Initialize());
        Assert.False(Directory.Exists(paths.RootDirectory));
    }

    [Fact]
    public void AuthorizedFreshSetupPublishesEmptyActiveDatabaseAndRestartIsReadOnly()
    {
        var paths=Paths;new ProductionSetup().Initialize(paths,new(true,true));
        Assert.Equal("Active",Sql(paths,"SELECT Mode FROM DeploymentState"));
        Assert.Equal(paths.RootDirectory,Sql(paths,"SELECT DataRoot FROM DeploymentState"));
        Assert.False(DeploymentPolicy.IsRestricted(new(paths)));
        Assert.Equal(DBNull.Value,Sql(paths,"SELECT NextInvoiceNumber FROM CompanySettings"));
        foreach(var table in new[]{"Invoices","InvoiceItems","Customers","Products","ExcelConnection","ExcelSyncJobs"})
            Assert.Equal(0L,Sql(paths,"SELECT count(*) FROM "+table));
        var masters=new SqliteMasterDataStore(new(paths));
        masters.SaveCompanySettings(new() {CompanyName="Synthetic seller",NextInvoiceNumber=7000});
        var buyer=masters.SaveCustomer(new() {Name="Synthetic historical snapshot"});
        var product=masters.SaveProduct(new() {Name="Synthetic product",Unit="عدد",DefaultUnitPriceMinor=1000});
        var issued=new SqliteInvoiceStore(new(paths)).Issue(new() {Date=new(2026,11,6),Customer=CustomerSnapshot.From(buyer),
            Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit=product.Unit,QuantityMicros=1000000,UnitPriceRials=1000}]},"7000");
        Assert.Equal("7000",issued.InvoiceNumber);Assert.Equal(InvoiceStatus.Issued,issued.Status);
        var hash=Hash(paths.DatabasePath);
        new DatabaseInitializer(Paths).Initialize();new ProductionSetup().Initialize(Paths,new(true,true));
        Assert.Equal(hash,Hash(paths.DatabasePath));
        Assert.Equal(7001L,Sql(paths,"SELECT NextInvoiceNumber FROM CompanySettings"));
        Assert.Equal("Synthetic historical snapshot",Sql(paths,"SELECT CustomerNameSnapshot FROM Invoices"));
        Assert.Equal(1L,Sql(paths,"SELECT count(*) FROM AuditLogs WHERE Action='ProductionSetupCompleted'"));
    }

    [Theory]
    [InlineData("StageCreated")][InlineData("BeforeSchemaCommit")][InlineData("SchemaReady")]
    [InlineData("BeforeAuthorizationCommit")][InlineData("BeforePublish")][InlineData("Published")]
    public void InterruptedSetupIsRetryableWithoutChangingOrResumingAbandonedAttempts(string boundary)
    {
        var paths=Paths;var setup=new ProductionSetup {Checkpoint=phase=>{if(phase==boundary)throw new IOException("Synthetic interruption");}};
        Assert.Throws<IOException>(()=>setup.Initialize(paths,new(true,true)));
        Assert.Equal(boundary=="Published",Directory.Exists(paths.RootDirectory));
        var attempts=Directory.GetDirectories(Path.Combine(root,"Local"),".TandisInvoice-setup-*");
        var hashes=attempts.ToDictionary(p=>p,p=>Hash(new ApplicationPaths(p).DatabasePath));
        foreach(var attempt in attempts)
        {
            var stage=new ApplicationPaths(attempt);
            // Completed schemas remain either Unconfigured or bound away from the private attempt.
            if(Convert.ToInt64(Sql(stage,"PRAGMA user_version"))==7)
                Assert.True(DeploymentPolicy.IsUnconfigured(new(stage)) || DeploymentPolicy.IsRestricted(new(stage)));
        }
        new ProductionSetup().Initialize(Paths,new(true,true));
        foreach(var (attempt,hash) in hashes)Assert.Equal(hash,Hash(new ApplicationPaths(attempt).DatabasePath));
        var final=Hash(paths.DatabasePath);new ProductionSetup().Initialize(Paths,new(true,true));
        Assert.Equal(final,Hash(paths.DatabasePath));
        Assert.False(DeploymentPolicy.IsRestricted(new(paths)));
    }

    [Theory]
    [InlineData("Active")][InlineData("Unconfigured")][InlineData("Pilot")][InlineData("Invalid")][InlineData("Empty")]
    public void ExistingDatabasesAreNeverAdoptedChangedOrMigrated(string mode)
    {
        var paths=Paths;var existing=new ApplicationPaths(paths.RootDirectory);existing.EnsureDirectories();
        if(mode is "Invalid" or "Empty")File.WriteAllText(paths.DatabasePath,mode=="Empty"?"":"Synthetic unknown data");
        else {new DatabaseInitializer(existing,pilot:mode=="Pilot").Initialize();if(mode=="Active")Sql(existing,"UPDATE DeploymentState SET Mode='Active'");}
        var hash=Hash(paths.DatabasePath);
        Assert.Throws<DataValidationException>(()=>new ProductionSetup().Initialize(paths,new(true,true)));
        Assert.Equal(hash,Hash(paths.DatabasePath));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root,"Local"),".TandisInvoice-setup-*"));
    }

    [Theory]
    [InlineData("Data/company.db")][InlineData("Data/company.db-wal")][InlineData("TestOutput/pilot.db")][InlineData("Backups/keep.txt")]
    public void LegacyOrAmbiguousCompanyDataBlocksSetupWithoutTouchingIt(string relative)
    {
        var paths=Paths;var file=Path.Combine(Path.GetDirectoryName(paths.RootDirectory)!,relative.Replace('/',Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,"Synthetic existing data");var hash=Hash(file);
        Assert.Throws<DataValidationException>(()=>new ProductionSetup().Initialize(paths,new(true,true)));
        Assert.Equal(hash,Hash(file));Assert.False(Directory.Exists(paths.RootDirectory));
    }

    [Theory]
    [InlineData(false,false)][InlineData(true,false)][InlineData(false,true)]
    public void MissingAcknowledgementsDoNotCreateAnyData(bool host,bool empty)
    {
        var paths=Paths;Assert.Throws<DataValidationException>(()=>new ProductionSetup().Initialize(paths,new(host,empty)));
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(1)][InlineData(2)]
    public void CancelledStartupConfirmationCreatesNothing(int cancelAt)
    {
        var paths=Paths;var seen=0;Assert.Null(ProductionStartup.Initialize(paths,_=>++seen!=cancelAt));
        Assert.Equal(cancelAt,seen);Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void ExplicitTestRootCannotBeUsedForProductionSetup()
    {
        var test=new ApplicationPaths(Path.Combine(root,"TestOutput","Pilot"));
        Assert.Throws<DataValidationException>(()=>new ProductionSetup().Initialize(test,new(true,true)));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void ConcurrentSetupCannotCreateASecondAuthorityAndRetryUsesPublishedIdentity()
    {
        var paths=Paths;
        var setup=new ProductionSetup {Checkpoint=phase=>{if(phase=="BeforePublish")Assert.Throws<IOException>(()=>new ProductionSetup().Initialize(paths,new(true,true)));}};
        setup.Initialize(paths,new(true,true));
        var id=Sql(paths,"SELECT DatabaseId FROM DeploymentState");
        new ProductionSetup().Initialize(paths,new(true,true));
        Assert.Equal(id,Sql(paths,"SELECT DatabaseId FROM DeploymentState"));
        Assert.Empty(Directory.GetDirectories(Path.Combine(root,"Local"),".TandisInvoice-setup-*"));
    }

    [Fact]
    public void ConcurrentDestinationCreationCannotBeOverwritten()
    {
        var paths=Paths;var sentinel=Path.Combine(paths.RootDirectory,"keep.txt");
        var setup=new ProductionSetup {Checkpoint=phase=>{if(phase=="BeforePublish"){Directory.CreateDirectory(paths.RootDirectory);File.WriteAllText(sentinel,"Synthetic concurrent data");}}};
        Assert.Throws<IOException>(()=>setup.Initialize(paths,new(true,true)));
        Assert.Equal("Synthetic concurrent data",File.ReadAllText(sentinel));Assert.False(File.Exists(paths.DatabasePath));
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
