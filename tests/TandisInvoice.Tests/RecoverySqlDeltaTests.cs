using System.IO;
using System.Text.RegularExpressions;
namespace TandisInvoice.Tests;
public sealed class RecoverySqlDeltaTests
{
    private static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","TandisInvoice.SqlServer","Migrations"));
    private static string Body(string file,string name)=>Regex.Match(File.ReadAllText(Path.Combine(Root,file)),@"(?m)^(?:CREATE|ALTER) PROCEDURE dbo\."+Regex.Escape(name)+@"\b[\s\S]*?(?=^GO\s*$)").Value.Replace("\r\n","\n",StringComparison.Ordinal).Trim();
    [Theory]
    [InlineData("006_SandboxInvoiceIssue.sql","CommitSandboxIssue","FROM dbo.SandboxInvoiceNumbers WHERE Number=@Number AND InvoiceId=@Id","FROM dbo.RecoveryIssuedNumbers WHERE Number=@Number AND InvoiceId=@Id")]
    [InlineData("014_InvoiceLifecycle.sql","ReadSandboxLifecycleEligibility","FROM dbo.SandboxInvoiceNumbers n WHERE n.InvoiceId=i.Id","FROM dbo.RecoveryIssuedNumbers n WHERE n.InvoiceId=i.Id")]
    [InlineData("014_InvoiceLifecycle.sql","CommitSandboxInvoiceLifecycle","FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId=@source","FROM dbo.RecoveryIssuedNumbers WHERE InvoiceId=@source")]
    [InlineData("017_RoutineInvoiceCorrection.sql","CommitSandboxRoutineInvoiceCorrection","FROM dbo.SandboxInvoiceNumbers WHERE InvoiceId=@source","FROM dbo.RecoveryIssuedNumbers WHERE InvoiceId=@source")]
    public void FinancialAndLifecycleSqlChangesOnlyTheExplicitOwnershipLookup(string file,string name,string before,string after)
    {
        var original=Body(file,name);Assert.NotEmpty(original);Assert.Single(Regex.Matches(original,Regex.Escape(before)).Cast<Match>());
        var expected=Regex.Replace(original,@"^(CREATE|ALTER) PROCEDURE","ALTER PROCEDURE").Replace(before,after,StringComparison.Ordinal);
        Assert.Equal(expected,Body("025_RecoveryReconciliation.sql",name));
    }
    [Fact] public void ExistingProceduresHaveAnExplicitSevenNameAllowlist()
    {
        var sql=File.ReadAllText(Path.Combine(Root,"025_RecoveryReconciliation.sql"));
        var names=Regex.Matches(sql,@"(?m)^ALTER PROCEDURE dbo\.(\w+)").Select(m=>m.Groups[1].Value).Order().ToArray();
        string[] expected=["ReadSandboxIssueContext","CommitSandboxIssue","ReadSandboxInvoiceNumbering","ReadSandboxLifecycleEligibility","CommitSandboxInvoiceLifecycle","ReadSandboxExcelContext","CommitSandboxRoutineInvoiceCorrection"];
        Assert.Equal(expected.Order().ToArray(),names);Assert.DoesNotContain("REPLACE(@definition",sql,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("EXEC sys.sp_executesql @changed",sql,StringComparison.OrdinalIgnoreCase);
    }
}
