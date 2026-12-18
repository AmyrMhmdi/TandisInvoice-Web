using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TandisInvoice.Infrastructure.Backup;
namespace TandisInvoice.Tests;
public sealed class Import028CompatibilityTests
{
    private const string Old="72D8054591D6AAE82191DBC7C85ECE5C57D113C4B83790513D0C5881979B7EF0";
    private const string New="CF12495AEF3B97BAA1E1A0F85B5875DB2C71DF64F5E05FC861FEBA1A55CD03EE";
    private static string Root
    {
        get
        {
            for(var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent)
                if(Directory.Exists(Path.Combine(d.FullName,"src","TandisInvoice.SqlServer","Migrations")))return Path.Combine(d.FullName,"src","TandisInvoice.SqlServer","Migrations");
            throw new DirectoryNotFoundException("Reviewed migration sources unavailable.");
        }
    }
    private static string Resource(string name){using var s=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream(name)??throw new InvalidOperationException(name);using var r=new StreamReader(s);return r.ReadToEnd();}
    private static string Module(string sql,string prefix)=>Regex.Match(sql,Regex.Escape(prefix)+"'([\\s\\S]*?END;)'[);]").Groups[1].Value.Replace("''","'",StringComparison.Ordinal);
    private static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(Regex.Replace(s,"^ALTER PROCEDURE","CREATE PROCEDURE").Replace("\r","",StringComparison.Ordinal).Trim('\n',' '))));
    [Fact] public void MigrationChangesExactlyOneJoinAndPreservesCanonicalParserAndGuards()
    {
        var old=Module(File.ReadAllText(Path.Combine(Root,"027_BackupAuthoritativeHistoricalRecovery.sql")),"EXEC(N");
        var sql=File.ReadAllText(Path.Combine(Root,"028_MaterializeImportApplicationNumbers.sql"));var next=Module(sql,"EXEC sys.sp_executesql N");
        Assert.NotEmpty(old);Assert.NotEmpty(next);Assert.Equal(Old,Hash(old));Assert.Equal(New,Hash(next));
        const string join="IF EXISTS(SELECT 1 FROM #rows r JOIN dbo.Invoices i ON dbo.ParseSandboxInvoiceNumber(i.InvoiceNumber)=r.Number)";
        var replacement="SELECT dbo.ParseSandboxInvoiceNumber(i.InvoiceNumber) AS Number INTO #importApplicationNumbers FROM dbo.Invoices i;\n   IF EXISTS(SELECT 1 FROM #rows r JOIN #importApplicationNumbers i ON i.Number=r.Number)";
        Assert.Equal(old.Replace(join,replacement,StringComparison.Ordinal),next);
        Assert.Contains("SET XACT_ABORT ON",sql);Assert.Contains("ROLLBACK TRANSACTION",sql);Assert.Contains("dbo.OpenSandboxDraftTransaction @Allocate=0",sql);Assert.Contains("#Permissions028 EXCEPT",sql);
        Assert.DoesNotContain("NOLOCK",sql);Assert.DoesNotContain("GRANT ",sql);
    }
    [Fact] public void EmbeddedHistoricalPolicyStrictlyAccepts028WithoutDowngradingIt()
    {
        var sql=Resource("Recovery027.sql");Assert.Equal(3,Regex.Matches(sql,New).Count);
        Assert.Contains("IF @CommitSandboxExcelHash NOT IN(0x"+Old+",0x"+New+")",sql);
        Assert.Contains("Unexpected CommitSandboxExcel definition; stop.",sql);
        Assert.Contains("sys.crypt_properties",sql);Assert.Contains("FinalizedReserved",sql);
    }
    [Fact] public void Embedded028HasExactSameModuleAndPredecessorGuard()
    {
        var sql=Resource("Recovery028.sql");Assert.Equal(New,Hash(Module(sql,"EXEC sys.sp_executesql N")));
        Assert.Contains("<>0x"+Old,sql);Assert.Contains("<>0x"+New,sql);
        Assert.DoesNotContain("GRANT ",sql);Assert.DoesNotContain("CREATE TABLE",sql);
    }
    [Theory]
    [InlineData(false)][InlineData(true)]
    public void RepresentativeMaterializationKeepsNullDuplicateAndOverlapSemantics(bool overlap)
    {
        // Relational equivalence only: not a SQL execution/performance claim.
        long?[] documents=Enumerable.Range(1000,1005).Select(n=>(long?)n).Append(null).ToArray();
        long[] rows=Enumerable.Range(overlap?1500:3000,2200).Select(n=>(long)n).ToArray();
        Assert.Equal(1006,documents.Length);Assert.Equal(2200,rows.Length);
        var nested=rows.Any(r=>documents.Any(n=>n==r));var materialized=documents.Where(n=>n.HasValue).ToHashSet();
        Assert.Equal(nested,rows.Any(r=>materialized.Contains(r)));Assert.Equal(overlap,nested);
    }
}
