using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;
using Xunit.Abstractions;

namespace TandisInvoice.Tests;

public sealed class InstallerSafetyTests(ITestOutputHelper output)
{
    private const string AuditKey=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\TandisInvoice.Audit.9BB05E0B-923E-4DA3-B81D-60CB3244D12C_is1";
    private static int Run(string executable,params string[] arguments)
    {
        var start=new ProcessStartInfo(executable) {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
        foreach(var argument in arguments)start.ArgumentList.Add(argument);
        using var process=Process.Start(start)!;
        if(!process.WaitForExit(120000)){process.Kill(entireProcessTree:true);throw new TimeoutException("Synthetic installer process timed out.");}
        return process.ExitCode;
    }
    private static Dictionary<string,string> Hashes(string root)=>Directory.GetFiles(root,"*",SearchOption.AllDirectories)
        .ToDictionary(p=>Path.GetRelativePath(root,p),p=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
    private static void Unchanged(Dictionary<string,string> expected,string root)
    {
        var actual=Hashes(root);Assert.Equal(expected.Count,actual.Count);
        foreach(var (path,hash) in expected)Assert.Equal(hash,actual[path]);
    }
    private static string? InstalledVersion()
    {using var key=Registry.CurrentUser.OpenSubKey(AuditKey);return key?.GetValue("DisplayVersion") as string;}

    private static string InstallerDirectory()
    {
        for(var root=new DirectoryInfo(AppContext.BaseDirectory);root is not null;root=root.Parent)
            if(File.Exists(Path.Combine(root.FullName,"installer","TandisInvoice.iss")))return Path.Combine(root.FullName,"installer");
        throw new DirectoryNotFoundException("Installer sources not found.");
    }
    [Fact]
    public void V113PackagingPinsApprovedV1SourceAndPreservesInstallerIdentity()
    {
        var directory=InstallerDirectory();var script=File.ReadAllText(Path.Combine(directory,"TandisInvoice.iss"));var build=File.ReadAllText(Path.Combine(directory,"Build-V1.ps1"));var guidance=File.ReadAllText(Path.Combine(directory,"Prerequisites.txt"));
        Assert.Contains("TandisInvoice.93CB6C0E-6877-4686-A438-434B7B5F112B",script);Assert.Contains("AppVersion \"1.1.3\"",script);Assert.Contains("{autopf}\\TandisInvoice",script);
        foreach(var forbidden in new[]{"[Run]","[InstallDelete]","[UninstallDelete]","[Registry]","{localappdata}","{userappdata}"})Assert.DoesNotContain(forbidden,script,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$installerVersion = '1.1.3'",build);Assert.Contains("codex/v1-release",build);Assert.Contains("dd9a308675fee72719f6831bab27afae52b1cdec",build);Assert.Contains("diff --quiet $sourceCommit -- src",build);
        Assert.Contains("Installer already exists; nothing will be overwritten",build);Assert.Contains("B Nazanin",guidance);Assert.Contains("GUI confirmations",guidance);
        Assert.DoesNotContain("--setup-production",guidance);Assert.DoesNotContain("--enable-production-workflow",guidance);
    }
    [Fact]
    public void V113PublishedPayloadHasCorrectVersionGuiEntryAndNoV2Code()
    {
        var payload=Environment.GetEnvironmentVariable("TANDIS_V113_PAYLOAD");if(payload is null)return;
        using(var provenance=JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(payload)!,"build-provenance.json"))))
        {
            Assert.Equal("1.1.3",provenance.RootElement.GetProperty("InstallerVersion").GetString());Assert.Equal(7,provenance.RootElement.GetProperty("Schema").GetInt32());
            Assert.Equal("dd9a308675fee72719f6831bab27afae52b1cdec",provenance.RootElement.GetProperty("SourceCommit").GetString());Assert.Equal("codex/v1-release",provenance.RootElement.GetProperty("SourceBranch").GetString());
        }
        foreach(var name in new[]{"TandisInvoice.App","TandisInvoice.Core","TandisInvoice.Infrastructure"})
        {
            var path=Path.Combine(payload,name+".dll");Assert.Equal("1.1.3+dd9a308675fee72719f6831bab27afae52b1cdec",FileVersionInfo.GetVersionInfo(path).ProductVersion);
            using var file=File.OpenRead(path);using var pe=new PEReader(file);var metadata=pe.GetMetadataReader();
            var types=metadata.TypeDefinitions.Select(h=>metadata.GetString(metadata.GetTypeDefinition(h).Name)).ToArray();Assert.DoesNotContain(types,t=>t.Contains("Proforma",StringComparison.OrdinalIgnoreCase));
            if(name=="TandisInvoice.App")Assert.Contains(metadata.MethodDefinitions,h=>metadata.GetString(metadata.GetMethodDefinition(h).Name)=="OpenNormal");
            if(name=="TandisInvoice.Infrastructure")Assert.Contains("ProductionStartupState",types);
        }
        using(var runtime=JsonDocument.Parse(File.ReadAllText(Path.Combine(payload,"TandisInvoice.App.runtimeconfig.json"))))
            Assert.Contains(runtime.RootElement.GetProperty("runtimeOptions").GetProperty("includedFrameworks").EnumerateArray(),f=>f.GetProperty("name").GetString()=="Microsoft.WindowsDesktop.App" && f.GetProperty("version").GetString()=="10.0.13");
        var sqlite=NativeLibrary.Load(Path.Combine(payload,"e_sqlite3.dll"));try {Assert.NotEqual(IntPtr.Zero,NativeLibrary.GetExport(sqlite,"sqlite3_libversion"));}finally {NativeLibrary.Free(sqlite);}
        Assert.DoesNotContain(Directory.GetFiles(payload,"*",SearchOption.AllDirectories),p=>Path.GetExtension(p).ToLowerInvariant() is ".db" or ".ttf" or ".otf" or ".sqlite");
    }

    [Fact]
    public void SyntheticInstallReinstallUpgradeAndUninstallPreserveDataAndRejectDowngrade()
    {
        // Deliberately opt-in: this creates ONLY a separate HKCU audit registration and
        // a temporary simulated Program Files tree. It NEVER runs the production installer/app.
        if(Environment.GetEnvironmentVariable("TANDIS_INSTALLER_AUDIT")!="1")return;
        Assert.Null(InstalledVersion());
        var compiler=Environment.GetEnvironmentVariable("TANDIS_INNO_COMPILER") ?? @"C:\Program Files (x86)\Inno Setup 6\ISCC.exe";
        Assert.True(File.Exists(compiler));
        var repository=new DirectoryInfo(AppContext.BaseDirectory);
        while(repository is not null && !File.Exists(Path.Combine(repository.FullName,"installer","TandisInvoice.iss")))repository=repository.Parent;
        Assert.NotNull(repository);
        var script=Path.Combine(repository!.FullName,"installer","TandisInvoice.iss");
        var root=Path.Combine(Path.GetTempPath(),"TandisInvoice.InstallerAudit",Guid.NewGuid().ToString("N"));
        var install=Path.Combine(root,"ProgramFiles","TandisInvoice");
        var profiles=Path.Combine(root,"Profiles");var local=Path.Combine(profiles,"Office","Local");
        var payload=Path.Combine(root,"payload");Directory.CreateDirectory(payload);
        var include=Path.Combine(root,"Files.iss");var component=Path.Combine(payload,"TandisInvoice.App.exe");
        File.WriteAllText(include,$"Source: \"{component}\"; DestDir: \"{{app}}\"; Flags: ignoreversion");
        var one=Path.Combine(root,"AuditInstall.exe");var two=Path.Combine(root,"AuditUpgrade.exe");
        string[] Quiet()=>["/VERYSILENT","/SUPPRESSMSGBOXES","/NORESTART","/SP-"];
        var uninstalled=false;var passed=false;
        try
        {
            foreach(var (version,name) in new[]{("1.1.2","AuditInstall"),("1.1.3","AuditUpgrade")})
            {
                File.WriteAllText(component,"Synthetic component "+version+"; never executed");
                Assert.Equal(0,Run(compiler,"/Q","/DSyntheticAudit=1","/DAuditDir="+install,"/DPayloadFiles="+include,"/DOutputRoot="+root,"/DAppVersion="+version,"/DOutputName="+name,script));
            }
            // Simulate an existing V1 production database WITHOUT the workflow extension.
            // Installer execution must not migrate it even when upgrading to V1.1.3.
            var paths=ApplicationPaths.ForProduction(local,install);
            new DatabaseInitializer(new ApplicationPaths(paths.RootDirectory)).Initialize();
            using(var db=new SqliteConnectionFactory(paths).OpenConnection())using(var command=db.CreateCommand())
            {command.CommandText="UPDATE DeploymentState SET Mode='Active'";command.ExecuteNonQuery();}
            Assert.False(new SqliteBusinessWorkflowStore(new(paths)).Available);
            var masters=new SqliteMasterDataStore(new(paths));masters.SaveCompanySettings(new() {CompanyName="Synthetic installer audit",NextInvoiceNumber=9000});
            var buyer=masters.SaveCustomer(new() {Name="Synthetic buyer"});var product=masters.SaveProduct(new() {Name="Synthetic item",Unit="عدد",DefaultUnitPriceMinor=1000});
            var invoices=new SqliteInvoiceStore(new(paths));var invoice=invoices.Issue(new() {Date=new(2026,11,6),Customer=CustomerSnapshot.From(buyer),
                Items=[new() {ProductId=product.Id,ProductName=product.Name,Unit=product.Unit,QuantityMicros=1250000,UnitPriceRials=1000}]},"9000");
            var backups=new BackupRecoveryService(new(paths));backups.Create();
            File.WriteAllText(Path.Combine(local,"user-settings.json"),"Synthetic user settings");
            // A second, configured schema-7 profile also exercises bank/taxpayer/history retention.
            var configured=ApplicationPaths.ForProduction(Path.Combine(profiles,"Configured","Local"),install);
            new ProductionSetup().Initialize(configured,new(true,true));var configuredFactory=new SqliteConnectionFactory(configured);
            var configuredMasters=new SqliteMasterDataStore(configuredFactory);configuredMasters.SaveCompanySettings(new() {CompanyName="Synthetic configured seller",NextInvoiceNumber=9100});
            var configuredBuyer=configuredMasters.SaveCustomer(new() {Name="Synthetic configured buyer"});var configuredProduct=configuredMasters.SaveProduct(new() {Name="Synthetic item",Unit="عدد",DefaultUnitPriceMinor=1000});
            var workflow=new SqliteBusinessWorkflowStore(configuredFactory);var account=workflow.SaveBankAccount(new() {BankName="Synthetic bank",IBAN="IR"+new string('1',24),CardNumber=new string('2',16),IsDefault=true});
            new SqliteInvoiceStore(configuredFactory).Issue(new() {Date=new(2026,11,7),BankAccountId=account.Id,Customer=CustomerSnapshot.From(configuredBuyer),Items=[new() {ProductId=configuredProduct.Id,ProductName=configuredProduct.Name,Unit=configuredProduct.Unit,UnitPriceRials=1000}]},"9100");
            var reported=new SqliteInvoiceSummaryReader(configuredFactory).List().Rows.Single();workflow.SetTaxStatus(reported,"اعلام شده",reported.Status,true);
            new BackupRecoveryService(configuredFactory).Create();
            var expected=Hashes(profiles);
            // A caller cannot redirect even the audit installer into user data.
            Assert.NotEqual(0,Run(one,Quiet().Append("/DIR="+paths.RootDirectory).ToArray()));Unchanged(expected,profiles);
            Directory.CreateDirectory(install);File.WriteAllText(Path.Combine(install,"TandisInvoice.App.exe"),"Synthetic unregistered existing file");
            Assert.NotEqual(0,Run(one,Quiet()));Assert.Equal("Synthetic unregistered existing file",File.ReadAllText(Path.Combine(install,"TandisInvoice.App.exe")));
            File.Delete(Path.Combine(install,"TandisInvoice.App.exe")); // Our own synthetic fixture only.
            Assert.Equal(0,Run(one,Quiet()));Assert.Equal("1.1.2",InstalledVersion());Unchanged(expected,profiles);
            Assert.True(File.Exists(Path.Combine(install,"AuditStartMenu","TandisInvoice.lnk")));
            File.WriteAllText(Path.Combine(install,"user-file.keep"),"Synthetic unknown file must survive uninstall");
            Assert.Equal(0,Run(one,Quiet()));Unchanged(expected,profiles);
            Assert.Equal(0,Run(two,Quiet()));Assert.Equal("1.1.3",InstalledVersion());Unchanged(expected,profiles);
            Assert.Contains("1.1.3",File.ReadAllText(Path.Combine(install,"TandisInvoice.App.exe")));
            Assert.False(new SqliteBusinessWorkflowStore(new(paths)).Available);
            Assert.NotEqual(0,Run(one,Quiet()));Assert.Equal("1.1.3",InstalledVersion());Unchanged(expected,profiles);
            Assert.Equal(0,Run(Path.Combine(install,"unins000.exe"),Quiet()));uninstalled=true;
            Assert.Null(InstalledVersion());Assert.False(File.Exists(Path.Combine(install,"TandisInvoice.App.exe")));
            Assert.Equal("Synthetic unknown file must survive uninstall",File.ReadAllText(Path.Combine(install,"user-file.keep")));
            Unchanged(expected,profiles);new DatabaseInitializer(paths).Initialize();Assert.Equal(invoice.Totals,invoices.Get(invoice.Id).Totals);
            Assert.Single(workflow.BankAccounts());Assert.Equal("اعلام شده",new SqliteInvoiceSummaryReader(configuredFactory).List().Rows.Single().TaxStatusDisplay);
            output.WriteLine("PASS: same script, isolated HKCU identity, install/reinstall/upgrade/uninstall/downgrade/path protections; all SQLite/settings/online-backup SHA-256 values unchanged.");
            passed=true;
        }
        finally
        {
            // Do not remove the fixture while its uninstall entry still exists, and never
            // uninstall a registration whose location is not this uniquely generated root.
            using var key=Registry.CurrentUser.OpenSubKey(AuditKey);
            if(!uninstalled && key?.GetValue("InstallLocation") is string registered && string.Equals(Path.TrimEndingDirectorySeparator(registered),install,StringComparison.OrdinalIgnoreCase))
                Run(Path.Combine(install,"unins000.exe"),Quiet());
            if(passed && InstalledVersion() is null && Directory.Exists(root))Directory.Delete(root,true);
            else output.WriteLine("Retained synthetic diagnostics: "+root);
        }
    }
}
