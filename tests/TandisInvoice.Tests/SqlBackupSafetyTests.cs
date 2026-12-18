using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using TandisInvoice.Api;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;
public sealed class SqlBackupSafetyTests
{
    private static readonly string Hash=new('A',64);
    [Theory]
    [InlineData(@"C:\",true,true,true)]
    [InlineData(@"C:\ProgramData",true,true,true)]
    [InlineData(@"C:\ProgramData",true,false,false)]
    [InlineData(@"C:\ProgramData",false,true,false)]
    [InlineData(@"C:\ProgramData\TandisInvoice-SandboxProofs",true,true,false)]
    [InlineData(@"C:\Windows",true,true,false)]
    [InlineData(@"D:\",true,true,false)]
    public void TrustedInstallerAncestorIsLimitedToReviewedSystemOwnerScope(string path,bool directory,bool ancestor,bool expected)
    {
        const string trusted="S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
        Assert.Equal(expected,SqlSandboxBackup.TrustedInstallerAncestor(path,trusted,directory,ancestor));
        Assert.False(SqlSandboxBackup.TrustedInstallerAncestor(path,"S-1-5-21-123",directory,ancestor));
    }
    [Theory][InlineData(DriveType.Network)][InlineData(DriveType.Unknown)][InlineData(DriveType.Removable)]
    public void NonLocalOrUnverifiedDriveCannotBeBackupRestoreDestination(DriveType type)=>Assert.Throws<InvalidOperationException>(()=>SqlBackupPlan.ValidateDrive(type));
    [Theory][InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)][InlineData(5)]
    public void IncompleteOrChangedEvidenceNeverCompletes(int missing)
    {
        var e=new SqlBackupEvidence(Hash,missing==4?new string('B',64):Hash,missing==5?new string('C',64):Hash,missing!=0,missing!=1,missing!=2,missing!=3);
        Assert.Throws<InvalidOperationException>(e.RequireComplete);
    }
    [Fact] public void ApprovalGuardRunsBeforeProviderOrFilesystemAccess()
    {
        var called=false;var service=new SqlSandboxBackup(()=>{called=true;throw new Exception("No SQL allowed");});
        Assert.Throws<InvalidOperationException>(()=>service.Execute(new("Import",@"C:\not-accessed","not-accessed"),false));Assert.False(called);
    }
    [Theory][InlineData("Import",1)][InlineData("Sync",0)][InlineData("Correction",0)][InlineData("Other",1)]
    public void WrongPurposeAndInvoiceScopeAreRejected(string purpose,long id)=>Assert.Throws<InvalidOperationException>(()=>new SqlBackupPlan(purpose,AppContext.BaseDirectory,"not-accessed",id).Validate());
    [Fact] public void RestoreNamesCannotTargetActiveOrUserSuppliedDatabases()
    {
        var id=Guid.Parse("11111111-1111-1111-1111-111111111111");
        Assert.Equal("TandisWeb_RestoreCheck_"+id.ToString("N"),new SqlBackupPlan("Import","","service").RestoreName(id));
        Assert.Equal("TandisWeb_RestoreVerify_"+id.ToString("N"),new SqlBackupPlan("Correction","","service",1).RestoreName(id));
    }
    [Fact] public void RestoredDigestUsesTheExactReviewedUnitAwareDataSchemaAndSecurityContract()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var sql=File.ReadAllText(Path.Combine(root,"src/TandisInvoice.SqlServer/Migrations/021_UnitLifecycle.sql")).Replace("\r\n","\n");
        const string guard="IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>CASE WHEN OBJECT_ID(N'dbo.UnitIdentities',N'U') IS NULL THEN 27 ELSE 28 END";
        var start=sql.IndexOf(guard,StringComparison.Ordinal);Assert.True(start>=0);
        const string end="SET @stateHash=CONVERT(varchar(64),HASHBYTES('SHA2_256',@hashes),2);";
        var last=sql.IndexOf(end,start,StringComparison.Ordinal);Assert.True(start>=0&&last>start);
        using var stream=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("TandisInvoice.Infrastructure.Backup.SqlSandboxDigest.sql")!;using var reader=new StreamReader(stream);
        var actual=reader.ReadToEnd().Replace("\r\n","\n");
        var actualStart=actual.IndexOf(guard,StringComparison.Ordinal);Assert.True(actualStart>=0);
        var actualLast=actual.IndexOf(end,actualStart,StringComparison.Ordinal);Assert.True(actualLast>actualStart);
        Assert.Equal(sql[start..(last+end.Length)],actual[actualStart..(actualLast+end.Length)]);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task StatusNeverAccessesStorageWithoutAuthenticationAndConfiguredProof(bool authenticated)
    {
        var c=new DefaultHttpContext();if(authenticated)c.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"));
        var result=await SandboxBackupApi.Read(c,new Auth(),new ConfigurationBuilder().Build(),new NoStore());
        if(!authenticated)Assert.Equal(403,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        else {var json=JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);Assert.Contains("\"verified\":false",json);Assert.Contains("\"configured\":false",json);}
    }
    private sealed class NoStore:IExcelPersistence {public T Atomic<T>(Func<IExcelTransaction,T> action)=>throw new Exception("No SQL allowed");}
    private sealed class Auth:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(AuthorizationResult.Success());
    }
}
