using System.Text.Json.Serialization;
using System.Data.Common;
using System.IO;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Api.Application;

public sealed record InvoiceLifecycleRequest(
    [property:JsonRequired] string Operation,[property:JsonRequired] long Id,[property:JsonRequired] long Revision,
    [property:JsonRequired] string Reason,[property:JsonRequired] bool Confirmed,
    [property:JsonRequired] InvoiceDocument? Proposal);
public static class InvoiceCorrectionNotes
{
    public static bool ValidReason(string? reason)=>!string.IsNullOrWhiteSpace(reason)&&reason.Any(c=>char.IsLetter(c)&&c>='\u0600'&&c<='\u06ff');
    public static string Append(string notes,string reason)
    {
        if(!ValidReason(reason))throw new DataValidationException("علت اصلاح را به فارسی وارد کنید.");
        return notes+(notes.Length==0||notes.EndsWith('\n')?"":"\n")+"علت اصلاح: "+reason.Trim();
    }
}
public sealed class UnavailableInvoiceLifecycleRepository:IInvoiceLifecycleRepository
{
    public bool Available=>false;
    public string Blocker=>"SQL فاقد writer کنترل‌شدهٔ lifecycle، آرشیو append-only کامل و request/replay اتمیک این عملیات است؛ draft/issue جایگزین آن نیست.";
    public T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> operation)=>throw new InvalidOperationException(Blocker);
}

public sealed class InvoiceLifecycleApplication(IInvoiceLifecycleRepository repository,IVerifiedInvoiceLifecycleBackup backup,TimeProvider? clock=null)
{
    public bool StorageReady=>repository.Available;
    public bool CorrectionReady=>repository.Available&&(repository.AtomicCorrectionAvailable||backup.Available);
    public string StorageBlocker=>repository.Blocker;
    public string BackupBlocker=>repository.AtomicCorrectionAvailable?"":backup.Blocker;
    public CorrectionAccess Access(long id,string operation,DateTimeOffset at)
    {
        if(!repository.Available)return new(false,repository.Blocker);
        if(operation=="Correct"&&!repository.AtomicCorrectionAvailable&&!backup.Available)return new(false,backup.Blocker);
        try{return repository.Atomic(tx=>{
            var source=tx.Read(id);if(source is null)return new CorrectionAccess(false,"فاکتور یافت نشد.");
            var expected=operation=="Replace"?InvoiceStatus.Cancelled:InvoiceStatus.Issued;
            if(source.Document.Status!=expected)return new CorrectionAccess(false,"وضعیت فاکتور برای این عملیات مناسب نیست.");
            tx.VerifyArchive(id);
            if(source.Document.ExcelSync is {State:not ExcelSyncState.Completed})
                return new CorrectionAccess(false,"وضعیت قدیمی Excel به بررسی ایمن نیاز دارد.");
            if(operation=="Correct")
            {
                var access=InvoiceCorrectionPolicy.Default.Access(tx.Eligibility(id,DateOnly.FromDateTime(at.LocalDateTime)));
                if(!access.Allowed)return access;
                _=InvoiceLifecycleRules.Calculate(source.Document,true);
                if(!repository.AtomicCorrectionAvailable&&backup.BlockerFor(source,at) is {} missing)return new(false,missing);
            }
            else if(source.Document.ExcelSync is {State:not ExcelSyncState.Completed})
                return new CorrectionAccess(false,"وضعیت قدیمی Excel به بررسی ایمن نیاز دارد.");
            return new CorrectionAccess(true,"");
        });}catch(DataValidationException e){return new(false,e.Message);}
        catch(Exception e)when(e is DbException or IOException or TimeoutException or UnauthorizedAccessException)
        {return new(false,"بررسی SQL/آرشیو/پشتیبان ممکن نشد؛ عملیات غیرفعال است.");}
    }

    public InvoicePersistenceDocument Execute(Guid key,string actor,InvoiceLifecycleRequest request,DateTimeOffset at)
    {
        if(!repository.Available)throw new InvalidOperationException(repository.Blocker);
        if(key==Guid.Empty||string.IsNullOrWhiteSpace(actor)||request.Id<=0||request.Revision<0||!request.Confirmed)
            throw new DataValidationException("کلید، هویت، نسخه و تأیید صریح معتبر لازم است.");
        if(request.Operation is not ("Cancel" or "Replace" or "Correct"))throw new DataValidationException("عملیات فاکتور معتبر نیست.");
        if(request.Reason is null)throw new DataValidationException("علت باید صریح باشد.");
        var reason=request.Reason.Trim();
        if(request.Operation!="Replace"&&reason.Length==0)throw new DataValidationException("علت عملیات را وارد کنید.");
        if((request.Operation=="Correct")!=(request.Proposal is not null))throw new DataValidationException("مدل اصلاح فقط برای اصلاح هم‌شماره لازم است.");
        var payload=DraftStorageJson.Encode(request);
        if(request.Operation=="Correct"&&repository.AtomicCorrectionAvailable)
        {
            // Recovery is the lossless, immutable before/after archive committed with the
            // current row, audit and exact-key response. No fabricated backup attestation.
            using var gate=repository.AcquireCorrectionGate(request.Id);
            return repository.Atomic(tx=>{
                if(tx.Replay(key,actor,payload) is {} replay)return InvoiceLifecycleRules.Detach(replay);
                var before=Read(tx,request,InvoiceStatus.Issued);tx.VerifyArchive(request.Id);
                var writeAt=clock?.GetUtcNow()??at;
                var wanted=CheckCorrection(tx,before,request.Proposal!,reason,writeAt);
                long revision;try{revision=checked(before.Document.Revision+1);}catch(OverflowException){throw new InvoiceLifecycleConflictException();}
                var document=wanted with{Revision=revision,RequiresRevisedOutput=true};
                var time=InvoiceLifecycleRules.Utc(writeAt);
                var after=new InvoicePersistenceDocument(document,before.Metadata with{UpdatedAt=time},
                    document.Items.Select((_,i)=>new InvoiceItemHistoricalMetadata(document.Id,i+1,time,time)).ToArray());
                return Commit(tx,key,actor,payload,before,after,null,"InvoiceCorrected",reason,writeAt,null,null,null);
            });
        }
        if(request.Operation=="Correct")
        {
            var inspected=repository.Atomic(tx=>{
                if(tx.Replay(key,actor,payload) is {} replay)return (Source:replay,Replay:true);
                var before=Read(tx,request,InvoiceStatus.Issued);tx.VerifyArchive(before.Document.Id);
                CheckCorrection(tx,before,request.Proposal!,reason,at);return(Source:before,Replay:false);
            });
            if(inspected.Replay)return InvoiceLifecycleRules.Detach(inspected.Source);
            if(!backup.Available)throw new InvalidOperationException(backup.Blocker);
            using var outputGate=backup.AcquireOutputGate(request.Id);
            var hash=InvoiceLifecycleRules.Hash(InvoiceLifecycleRules.Encode(inspected.Source));
            // Trusted SERVER service only. No client-supplied path/verified flag.
            var proof=backup.CreateAndVerify(InvoiceLifecycleRules.Detach(inspected.Source),hash,at);
            var verifiedAt=clock?.GetUtcNow()??at;
            if(proof.Scope!="local:TANDIS_TEST/TandisWeb_Sandbox"||proof.InvoiceId!=request.Id||proof.Revision!=request.Revision
                ||proof.BeforeHash!=hash||string.IsNullOrWhiteSpace(proof.Reference)||proof.ManifestSha256 is not {Length:64}
                ||!proof.ManifestSha256.All(Uri.IsHexDigit)||proof.VerifiedAt>verifiedAt||verifiedAt-proof.VerifiedAt>TimeSpan.FromMinutes(15))
                throw new DataValidationException("پشتیبان تأییدشده با همین نسخه و دیتابیس مطابقت ندارد؛ اصلاح انجام نشد.");
            return repository.Atomic(tx=>{
                if(tx.Replay(key,actor,payload) is {} replay)return InvoiceLifecycleRules.Detach(replay);
                var before=Read(tx,request,InvoiceStatus.Issued);tx.VerifyArchive(request.Id);
                var writeAt=clock?.GetUtcNow()??verifiedAt;
                if(writeAt-proof.VerifiedAt>TimeSpan.FromMinutes(15))throw new DataValidationException("پشتیبان پیش از ثبت منقضی شد.");
                if(InvoiceLifecycleRules.Hash(InvoiceLifecycleRules.Encode(before))!=hash)throw new InvoiceLifecycleConflictException();
                var wanted=CheckCorrection(tx,before,request.Proposal!,reason,writeAt);
                long revision;try{revision=checked(before.Document.Revision+1);}catch(OverflowException){throw new InvoiceLifecycleConflictException();}
                var document=wanted with{Revision=revision,RequiresRevisedOutput=true};
                var time=InvoiceLifecycleRules.Utc(writeAt);
                var after=new InvoicePersistenceDocument(document,before.Metadata with{UpdatedAt=time},
                    document.Items.Select((_,i)=>new InvoiceItemHistoricalMetadata(document.Id,i+1,time,time)).ToArray());
                return Commit(tx,key,actor,payload,before,after,null,"InvoiceCorrected",reason,writeAt,proof,null,null);
            });
        }
        return repository.Atomic(tx=>{
            if(tx.Replay(key,actor,payload) is {} replay)return InvoiceLifecycleRules.Detach(replay);
            var before=Read(tx,request,request.Operation=="Cancel"?InvoiceStatus.Issued:InvoiceStatus.Cancelled);
            tx.VerifyArchive(request.Id);
            if(before.Document.ExcelSync is {State:not ExcelSyncState.Completed})
                throw new DataValidationException("وضعیت قدیمی همگام‌سازی Excel به بررسی output/job نیاز دارد؛ مسیر ایمن SQL آن موجود نیست.");
            var time=InvoiceLifecycleRules.Utc(at);
            if(request.Operation=="Cancel")
            {
                // Exact V1: status/reason/actor/time change; financial revision stays unchanged.
                var document=before.Document with{Status=InvoiceStatus.Cancelled,CancelledAt=time,CancellationReason=reason,CancelledBy=actor};
                var after=before with{Document=document,Metadata=before.Metadata with{UpdatedAt=time}};
                return Commit(tx,key,actor,payload,before,after,null,"InvoiceCancelled",reason,at,null,"Issued","Cancelled");
            }
            if(before.Metadata.CurrencyCode!="IRR")throw new DataValidationException("واحد پول تاریخی برای جایگزین نیاز به بررسی دارد؛ تبدیل ضمنی مجاز نیست.");
            var id=tx.AllocateDocumentId();if(id<=0)throw new InvalidOperationException("Invalid new document identity.");
            var draft=InvoiceLifecycleRules.Calculate(before.Document with{
                Id=id,Revision=0,Status=InvoiceStatus.Draft,InvoiceNumber=null,ProposedInvoiceNumber=null,
                Date=DateOnly.FromDateTime(at.LocalDateTime),CancelledAt=null,CancellationReason="",CancelledBy="",
                ExcelSync=null,RequiresRevisedOutput=false,ReplacesInvoiceId=before.Document.Id,
                ReplacesInvoice=new(before.Document.Id,before.Document.InvoiceNumber,before.Document.Status),Replacements=[]
            },false);
            var saved=new InvoicePersistenceDocument(draft,new(id,null,null,time,time,"IRR"),
                draft.Items.Select((_,i)=>new InvoiceItemHistoricalMetadata(id,i+1,time,time)).ToArray());
            var parent=before with{Document=before.Document with{Replacements=[..before.Document.Replacements,new(id,null,InvoiceStatus.Draft)]}};
            return Commit(tx,key,actor,payload,before,saved,parent,"ReplacementDraftCreated",reason,at,null,null,"Draft");
        });
    }

    private static InvoicePersistenceDocument Read(IInvoiceLifecycleTransaction tx,InvoiceLifecycleRequest request,InvoiceStatus status)
    {
        var before=tx.Read(request.Id)??throw new InvoiceLifecycleConflictException();
        if(before.Document.Status!=status||before.Document.Revision!=request.Revision)throw new InvoiceLifecycleConflictException();
        return InvoiceLifecycleRules.Detach(before);
    }
    private static InvoiceDocument CheckCorrection(IInvoiceLifecycleTransaction tx,InvoicePersistenceDocument before,InvoiceDocument proposal,string reason,DateTimeOffset at)
    {
        if(before.Document.ExcelSync is {State:not ExcelSyncState.Completed})throw new DataValidationException("وضعیت قدیمی Excel به بررسی ایمن نیاز دارد.");
        InvoiceLifecycleRules.RequireShape(proposal);
        var policy=InvoiceCorrectionPolicy.Default;
        var access=policy.Access(tx.Eligibility(before.Document.Id,DateOnly.FromDateTime(at.LocalDateTime)));
        if(!access.Allowed)throw new DataValidationException(access.Message);
        var prepared=policy.Prepare(before.Document,proposal);
        if(!InvoiceCorrectionNotes.ValidReason(reason))throw new DataValidationException("علت اصلاح را به فارسی وارد کنید.");
        return InvoiceLifecycleRules.Calculate(prepared,true);
    }
    private static InvoicePersistenceDocument Commit(IInvoiceLifecycleTransaction tx,Guid key,string actor,string payload,
        InvoicePersistenceDocument before,InvoicePersistenceDocument after,InvoicePersistenceDocument? parent,string action,string reason,
        DateTimeOffset at,LifecycleBackupProof? proof,string? previous,string? next)
    {
        var b=InvoiceLifecycleRules.Encode(before);var a=InvoiceLifecycleRules.Encode(after);
        var archive=new InvoiceLifecycleArchive(action,actor,reason,InvoiceLifecycleRules.Utc(at),b,a,
            InvoiceLifecycleRules.Hash(b),InvoiceLifecycleRules.Hash(a),proof,parent is null?null:InvoiceLifecycleRules.Encode(parent),previous,next)
        {PrintableNotesContract=action=="InvoiceCorrected"?"IndependentCustomerNotes.v1":null};
        tx.Commit(key,actor,payload,new(InvoiceLifecycleRules.Detach(before),InvoiceLifecycleRules.Detach(after),
            parent is null?null:InvoiceLifecycleRules.Detach(parent),archive));
        return InvoiceLifecycleRules.Detach(after);
    }
}
