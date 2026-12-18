using System.Data;
using System.Data.Common;
using TandisInvoice.Core.Invoicing;

namespace TandisInvoice.Infrastructure;

public interface ISandboxSubmissionTransaction
{
    IIdempotentSandboxDraftStorage Drafts {get;}
    ISandboxIssueStorage Issuing {get;}
}
public interface ISandboxInvoiceSubmissionStore { T Atomic<T>(Func<ISandboxSubmissionTransaction,T> operation); }

// Reuse installed 005/006/016 contracts on ONE connection/transaction. No new SQL/grant.
public sealed class SandboxInvoiceSubmissionStore(Func<DbConnection> factory,bool enabled=false,Excel.IExcelIssueGuard? guard=null):ISandboxInvoiceSubmissionStore
{
    public T Atomic<T>(Func<ISandboxSubmissionTransaction,T> operation)
    {
        if(!enabled)throw new InvalidOperationException("Direct invoice submission is disabled.");
        using var c=factory();c.ConnectionString=SandboxDraftSqlStore.ConnectionString;c.Open();
        using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        var draft=new SandboxDraftSqlStore.Session(c,tx);draft.Gate(false);
        using var issue=new SandboxIssueSqlStore.Session(c,tx,guard);
        var result=operation(new Bound(draft,issue));tx.Commit();return result;
    }
    private sealed class Bound(SandboxDraftSqlStore.Session draft,ISandboxIssueSession issue):ISandboxSubmissionTransaction,IIdempotentSandboxDraftStorage,ISandboxIssueStorage
    {
        public IIdempotentSandboxDraftStorage Drafts=>this;
        public ISandboxIssueStorage Issuing=>this;
        T ISandboxDraftStorage.Atomic<T>(Func<ISandboxDraftTransaction,T> action)=>action(draft);
        T ISandboxIssueStorage.Atomic<T>(Func<ISandboxIssueSession,T> action)=>action(issue);
        public InvoiceDocument SaveOnce(Guid key,string actor,string request,Func<ISandboxDraftTransaction,InvoiceDocument> action)
        {
            if(draft.Replay(key,actor,request) is {} replay)return replay;
            var saved=action(draft);draft.RecordRequest(key,actor,request,saved);draft.Flush();return saved;
        }
    }
}
