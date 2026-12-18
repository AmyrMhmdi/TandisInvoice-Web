using System.Security.Cryptography;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

public sealed record InvoiceSubmissionRequest(InvoiceDocument Document,string ConfirmedNumber);
public sealed class InvoiceSubmissionApplication(ISandboxInvoiceSubmissionStore store)
{
    public InvoiceDocument Submit(Guid key,InvoiceSubmissionRequest request,string actor,DateTimeOffset at)
    {
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor)||string.IsNullOrWhiteSpace(request.ConfirmedNumber))throw new DataValidationException("هویت، کلید و تأیید شماره لازم است.");
        InvoiceLifecycleRules.RequireShape(request.Document);
        var raw=DraftSaveApplication.Detach(request.Document);
        var canonical=DraftStorageJson.Encode(new{Operation="SubmitInvoice",Document=raw,request.ConfirmedNumber});
        var stageBytes=SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("Tandis.InvoiceStage.v1:"+key.ToString("D")));
        var stageKey=new Guid(stageBytes.AsSpan(0,16));
        if(stageKey==Guid.Empty||stageKey==key)throw new InvalidOperationException("Invalid internal stage key.");
        return store.Atomic(tx=>
        {
            if(tx.Issuing.Atomic(s=>s.Replay(key,actor,canonical)) is {} replay)return replay;
            var saved=new SandboxDraftSaveApplication(tx.Drafts).SaveDraft(stageKey,raw,actor,at);
            // Existing saved-draft revision/audit semantics remain unchanged; staging is not a separate commit.
            return new SandboxIssueApplication(tx.Issuing).IssueWithRequest(key,new(saved.Id,saved.Revision,request.ConfirmedNumber),actor,at,canonical);
        });
    }
}
