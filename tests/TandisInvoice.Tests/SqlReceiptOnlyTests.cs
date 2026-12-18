using System.IO;
using System.Text.Json.Nodes;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class SqlReceiptOnlyTests
{
    private static readonly Guid Operation=Guid.Parse("051c5f3c-ca97-4371-a071-3a429cd0d56e");
    private static readonly Guid Original=Guid.Parse("fbaef8fc-cc76-4e66-bc64-87b820c048a4");
    private static readonly string Hash=new('A',64);
    private static readonly string Root=Path.GetFullPath(Path.Combine(Path.GetTempPath(),"receipt-offline"));
    private static SqlReceiptResume Resume=>new(Operation,Hash,Hash,Hash,Hash);
    private static (JsonObject S,JsonObject B,JsonObject R) Evidence()
    {
        var family=Guid.Parse("913079e5-b5cd-4897-b306-b275116bc414").ToString();
        var restore="TandisWeb_RestoreCheck_"+Operation.ToString("N");
        return(new(){["operation"]=Operation.ToString(),["resumedFrom"]=Original.ToString(),["Purpose"]="Import",["sourceDatabase"]="TandisWeb_Sandbox",["instance"]="TANDIS_TEST",["restore"]=restore,["proofRoot"]=Root,["beforeHash"]=Hash,["family"]=family},
            new(){["database"]="TandisWeb_Sandbox",["instance"]="TANDIS_TEST",["family"]=family,["sha256"]=Hash,["backup"]=Path.Combine(Root,Original.ToString("N")+".bak"),["headerPassed"]=true,["verifyOnlyPassed"]=true},
            new(){["restore"]=restore,["family"]=family,["restoredHash"]=Hash,["checkDbPassed"]=true,["isolatedReadOnly"]=true});
    }
    [Fact] public void ResumedEvidenceUsesOriginalBackupAndExistingRestore()
    {
        var e=Evidence();var result=Resume.ReadEvidence(e.S.ToJsonString(),e.B.ToJsonString(),e.R.ToJsonString(),Root);
        Assert.Equal(Hash,result.State);Assert.Equal(Path.Combine(Root,Original.ToString("N")+".bak"),result.Backup);
        Assert.Equal("TandisWeb_RestoreCheck_"+Operation.ToString("N"),result.Restore);
    }
    [Theory]
    [InlineData("Purpose")][InlineData("sourceDatabase")][InlineData("instance")][InlineData("restore")]
    public void WrongRetainedScopeIsRejected(string field)
    {
        var e=Evidence();e.S[field]="WRONG";
        Assert.Throws<InvalidOperationException>(()=>Resume.ReadEvidence(e.S.ToJsonString(),e.B.ToJsonString(),e.R.ToJsonString(),Root));
    }
    [Theory][InlineData("headerPassed")][InlineData("verifyOnlyPassed")][InlineData("checkDbPassed")][InlineData("isolatedReadOnly")]
    public void MissingVerifiedStageIsRejected(string field)
    {
        var e=Evidence();(field is "headerPassed" or "verifyOnlyPassed"?e.B:e.R)[field]=false;
        Assert.Throws<InvalidOperationException>(()=>Resume.ReadEvidence(e.S.ToJsonString(),e.B.ToJsonString(),e.R.ToJsonString(),Root));
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void ChangedBackupOrRestoredDigestIsRejected(bool backup)
    {
        var e=Evidence();(backup?e.B:e.R)[backup?"sha256":"restoredHash"]=new string('B',64);
        Assert.Throws<InvalidOperationException>(()=>Resume.ReadEvidence(e.S.ToJsonString(),e.B.ToJsonString(),e.R.ToJsonString(),Root));
    }
    [Theory][InlineData(false,true)][InlineData(true,false)]
    public void MissingIndependentApprovalFailsBeforeAnyProviderOrFilesystemAccess(bool approved,bool callback)
    {
        var called=false;var service=new SqlSandboxBackup(()=>{called=true;throw new Exception("No SQL allowed");});
        Assert.Throws<InvalidOperationException>(()=>service.ExecuteReceiptOnly(new("Import","not-accessed","not-accessed"),Resume,approved,callback?(_,_)=>throw new Exception("Not reached"):null));
        Assert.False(called);
    }
    [Fact] public void InvalidEvidencePinsFailBeforeProviderAccess()
    {
        var called=false;var service=new SqlSandboxBackup(()=>{called=true;throw new Exception("No SQL allowed");});
        Assert.Throws<InvalidOperationException>(()=>service.ExecuteReceiptOnly(new("Import","not-accessed","not-accessed"),Resume with{RestoreEvidenceSha256=""},true,(_,_)=>{}));Assert.False(called);
    }
    [Fact] public void ReceiptOnlyEntryCannotCallCompletedSqlStagesAndRetainsAtomicDuplicateGuards()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var source=File.ReadAllText(Path.Combine(root,"src/TandisInvoice.Infrastructure/Backup/SqlReceiptContinuation.cs"));
        Assert.DoesNotContain("BACKUP DATABASE",source);Assert.DoesNotContain("RESTORE DATABASE",source);Assert.DoesNotContain("DBCC CHECKDB",source);
        Assert.DoesNotContain(".Execute(",source);Assert.Contains("approveStage!(\"Receipt\",folder)",source);
        Assert.Contains("IsolationLevel.Serializable",source);Assert.Contains("Gate(source,finalTx)",source);
        Assert.Contains("Matching receipt exists; no duplicate allowed.",source);Assert.Contains("finalTx.Commit()",source);
    }
}
