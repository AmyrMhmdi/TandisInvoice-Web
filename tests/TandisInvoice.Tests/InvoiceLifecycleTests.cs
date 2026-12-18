using System.IO;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceLifecycleTests
{
    [Fact] public void RepeatedCorrectionsKeepIndependentPrintableNotesAndCompleteInternalHistory()
    {
        var saved=Fixture();var repo=new Memory(saved){AtomicCorrectionAvailable=true};var app=new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup());
        string[] notes=["یادداشت مشتری اول","یادداشت مشتری دوم","علت اصلاح: متن واقعی مشتری","آخرین یادداشت مشتری"];
        foreach(var note in notes)
        {
            var request=new InvoiceLifecycleRequest("Correct",saved.Document.Id,saved.Document.Revision,"علت داخلی",true,saved.Document with{Notes=note});var key=Guid.NewGuid();
            saved=app.Execute(key,"staff",request,At);
            Assert.Equal(note,saved.Document.Notes);Assert.Equal(note,InvoicePrintProjection.Create(saved.Document,repo.Archive).Notes);
            Assert.Equal("IndependentCustomerNotes.v1",repo.Archive[^1].PrintableNotesContract);Assert.Equal("علت داخلی",repo.Archive[^1].Reason);
            Assert.Equal(saved.Document.Notes,app.Execute(key,"staff",request,At).Document.Notes);
        }
        Assert.Equal(4,repo.Archive.Count);Assert.Equal(4,repo.Requests.Count);Assert.Equal(77,repo.NumberCounter);
        Assert.All(repo.Archive,a=>{Assert.Equal(InvoiceLifecycleRules.Hash(a.BeforeJson),a.BeforeHash);Assert.Equal(InvoiceLifecycleRules.Hash(a.AfterJson),a.AfterHash);});
        repo.Archive[0]=repo.Archive[0] with{BeforeHash=new string('0',64)};
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(saved.Document,repo.Archive));
    }
    [Fact] public void AmbiguousLegacyNotesNeedExplicitCorrectionWithoutHistoryDeletion()
    {
        var original=Fixture();var first=InvoiceLifecycleRules.Detach(original);first.Document.Revision=3;first.Document.Notes="اصل\nعلت اصلاح: اول";
        var second=InvoiceLifecycleRules.Detach(first);second.Document.Revision=4;second.Document.Notes="ویرایش مشتری\nعلت اصلاح: اول\nعلت اصلاح: دوم";
        InvoiceLifecycleArchive Entry(InvoicePersistenceDocument b,InvoicePersistenceDocument a,string reason){var bj=InvoiceLifecycleRules.Encode(b);var aj=InvoiceLifecycleRules.Encode(a);return new("InvoiceCorrected","staff",reason,"2026-11-22T00:00:00Z",bj,aj,InvoiceLifecycleRules.Hash(bj),InvoiceLifecycleRules.Hash(aj),null,null,null,null);}
        var repo=new Memory(second){AtomicCorrectionAvailable=true};repo.Archive.Add(Entry(original,first,"اول"));repo.Archive.Add(Entry(first,second,"دوم"));
        var retained=DraftStorageJson.Encode(repo.Archive);
        Assert.DoesNotContain("PrintableNotesContract",retained);
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Create(second.Document,repo.Archive));
        var app=new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup());
        var saved=app.Execute(Guid.NewGuid(),"staff",new("Correct",10,4,"تأیید یادداشت مشتری",true,second.Document with{Notes="یادداشت تأییدشده مشتری"}),At);
        Assert.Equal("یادداشت تأییدشده مشتری",InvoicePrintProjection.Create(saved.Document,repo.Archive).Notes);
        Assert.Equal(retained,DraftStorageJson.Encode(repo.Archive.Take(2).ToArray()));Assert.Equal(3,repo.Archive.Count);
    }
    [Fact] public void RoutineCorrectionArchivesAndReplaysWithoutBackupOrNumberConsumption()
    {
        var before=Fixture();var repo=new Memory(before){AtomicCorrectionAvailable=true,ManualTaxStatus="اعلام شده",EverReported=true};
        var app=new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup());
        Assert.True(app.CorrectionReady);Assert.True(app.Access(10,"Correct",At).Allowed);
        var key=Guid.NewGuid();var request=Request("Correct",before);
        var saved=app.Execute(key,"trusted staff",request,At);
        Assert.Equal("0010",saved.Document.InvoiceNumber);Assert.Equal(3,saved.Document.Revision);
        Assert.Equal(request.Proposal!.Notes,saved.Document.Notes);Assert.True(saved.Document.RequiresRevisedOutput);
        Assert.Equal(before.Document.CompanySnapshotJson,saved.Document.CompanySnapshotJson);
        Assert.Equal(before.Document.BankAccountId,saved.Document.BankAccountId);
        Assert.Equal(before.Document.Customer.County,saved.Document.Customer.County);
        var archive=Assert.Single(repo.Archive);Assert.Null(archive.Backup);
        Assert.Equal(InvoiceLifecycleRules.Encode(before),archive.BeforeJson);
        Assert.Equal(InvoiceLifecycleRules.Encode(saved),archive.AfterJson);
        Assert.Equal(InvoiceLifecycleRules.Hash(archive.BeforeJson),archive.BeforeHash);
        Assert.Equal(InvoiceLifecycleRules.Hash(archive.AfterJson),archive.AfterHash);
        Assert.Equal(InvoiceLifecycleRules.Encode(saved),InvoiceLifecycleRules.Encode(app.Execute(key,"trusted staff",request,At)));
        Assert.Single(repo.Archive);Assert.Single(repo.Requests);Assert.Single(repo.Audits);Assert.Empty(repo.HistoryRows);
        Assert.Equal("اعلام شده",repo.ManualTaxStatus);Assert.True(repo.EverReported);
        Assert.Equal(77,repo.NumberCounter);Assert.Equal(11,repo.NextId);Assert.Equal(2,repo.ReleasedGates);
    }
    [Theory] [InlineData("rollback")] [InlineData("stale")] [InlineData("imported")]
    [InlineData("cancelled")] [InlineData("archive")] [InlineData("reason")] [InlineData("gate")]
    [InlineData("number")] [InlineData("bank")] [InlineData("tax")]
    public void RoutineCorrectionFailsClosedWithoutPartialChanges(string failure)
    {
        var before=Fixture(failure=="cancelled"?InvoiceStatus.Cancelled:InvoiceStatus.Issued);
        var repo=new Memory(before){AtomicCorrectionAvailable=true,FailAfterArchive=failure=="rollback",Damaged=failure=="archive",
            ApplicationIssued=failure!="imported",FailGate=failure=="gate"};
        var request=Request("Correct",before);
        if(failure=="stale")request=request with{Revision=1};
        if(failure=="reason")request=request with{Reason="English only"};
        if(failure=="number")request=request with{Proposal=request.Proposal! with{InvoiceNumber="11"}};
        if(failure=="bank")request=request with{Proposal=request.Proposal! with{BankAccountId=12}};
        if(failure=="tax")request=request with{Proposal=request.Proposal! with{TaxBasisPoints=900}};
        var app=new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup());
        Assert.NotNull(Record.Exception(()=>app.Execute(Guid.NewGuid(),"trusted staff",request,At)));
        Assert.Equal(InvoiceLifecycleRules.Encode(before),InvoiceLifecycleRules.Encode(repo.Documents[10]));
        Assert.Empty(repo.Archive);Assert.Empty(repo.Audits);Assert.Empty(repo.Requests);Assert.Equal(77,repo.NumberCounter);
    }
    [Fact] public void RoutineCorrectionRejectsChangedKeyPayloadAndStaleSecondWriter()
    {
        var before=Fixture();var repo=new Memory(before){AtomicCorrectionAvailable=true};
        var app=new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup());var key=Guid.NewGuid();var request=Request("Correct",before);
        app.Execute(key,"staff",request,At);
        Assert.Throws<InvoiceLifecycleRequestConflictException>(()=>app.Execute(key,"staff",request with{Reason="علت متفاوت"},At));
        Assert.Throws<InvoiceLifecycleRequestConflictException>(()=>app.Execute(key,"other staff",request,At));
        Assert.Throws<InvoiceLifecycleConflictException>(()=>app.Execute(Guid.NewGuid(),"staff",request,At));
        Assert.Single(repo.Archive);Assert.Single(repo.Requests);Assert.Single(repo.Audits);Assert.Equal(3,repo.Documents[10].Document.Revision);
    }
    [Theory] [InlineData(false,true)] [InlineData(true,false)]
    public async Task RoutineCorrectionCannotBypassExistingApiAuthorizationOrWriteGate(bool authorized,bool enabled)
    {
        var before=Fixture();var repo=new Memory(before){AtomicCorrectionAvailable=true};var context=new DefaultHttpContext();
        context.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"staff")],"Windows"));
        var result=await SandboxInvoiceLifecycleApi.WriteAsync(context,new Authorization(authorized),
            new InvoiceLifecycleApplication(repo,new UnavailableInvoiceLifecycleBackup()),enabled,At);
        Assert.Equal(authorized?503:403,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Empty(repo.Archive);Assert.Empty(repo.Requests);Assert.Equal(0,repo.ReleasedGates);
    }
    [Fact] public void IssuedCorrectionNotesPersistOnceWithSameNumberAndReportedStatusOnReplay()
    {
        var before=Fixture();before.Document.Notes="یادداشت قبلی\r\n";
        var repo=new Memory(before){ManualTaxStatus="اعلام شده",EverReported=true};var backup=new Backup();var app=new InvoiceLifecycleApplication(repo,backup);
        var request=Request("Correct",before) with{Reason=" تغییر قیمت کالا ",Proposal=Request("Correct",before).Proposal! with{Notes="توضیح ویرایش‌شده\n",Customer=before.Document.Customer with{Name="خریدار جدید"}}};
        var proposalBefore=InvoiceLifecycleRules.Encode(before);var rawProposal=DraftStorageJson.Encode(request.Proposal);var key=Guid.NewGuid();
        var saved=app.Execute(key,"SERVER\\staff",request,At);
        Assert.Equal("توضیح ویرایش‌شده\n",saved.Document.Notes);Assert.Equal("0010",saved.Document.InvoiceNumber);Assert.Equal(10,saved.Document.Id);Assert.Equal(3,saved.Document.Revision);
        Assert.Equal("خریدار جدید",saved.Document.Customer.Name);Assert.Equal(7700,saved.Document.Totals.Final);Assert.Single(repo.Documents);Assert.Equal(77,repo.NumberCounter);Assert.Equal(11,repo.NextId);
        Assert.Equal("اعلام شده",repo.ManualTaxStatus);Assert.True(repo.EverReported);Assert.Equal("تغییر قیمت کالا",Assert.Single(repo.Archive).Reason);
        Assert.Equal(proposalBefore,repo.Archive[0].BeforeJson);Assert.Equal(rawProposal,DraftStorageJson.Encode(request.Proposal));
        backup.Ready=false;var replay=app.Execute(key,"SERVER\\staff",request,At.AddMinutes(1));
        Assert.Equal(saved.Document.Notes,replay.Document.Notes);Assert.Single(repo.Archive);Assert.Single(repo.Requests);Assert.Single(repo.Audits);
    }
    [Theory][InlineData("")][InlineData("   ")][InlineData("reason 123")][InlineData("۱۲۳")]
    public void IssuedCorrectionNotesRejectMissingPersianReasonWithoutMutation(string reason)
    {
        var before=Fixture();var repo=new Memory(before);var backup=new Backup();
        Assert.Throws<DataValidationException>(()=>new InvoiceLifecycleApplication(repo,backup).Execute(Guid.NewGuid(),"staff",Request("Correct",before) with{Reason=reason},At));
        Assert.Equal(InvoiceLifecycleRules.Encode(before),InvoiceLifecycleRules.Encode(repo.Documents[10]));Assert.Empty(repo.Archive);Assert.Empty(repo.Requests);Assert.Equal(0,backup.Created);
    }
    [Fact] public void IssuedCorrectionNotesRemainProtectedByReceiptAndAtomicRollback()
    {
        var before=Fixture();before.Document.Notes="یادداشت اصلی";var initial=InvoiceLifecycleRules.Encode(before);
        var blocked=new Memory(before);Assert.Throws<InvalidOperationException>(()=>new InvoiceLifecycleApplication(blocked,new Backup(){Ready=false}).Execute(Guid.NewGuid(),"staff",Request("Correct",before),At));
        Assert.Equal(initial,InvoiceLifecycleRules.Encode(blocked.Documents[10]));Assert.Empty(blocked.Archive);
        var failing=new Memory(before){FailAfterArchive=true};Assert.Throws<IOException>(()=>new InvoiceLifecycleApplication(failing,new Backup()).Execute(Guid.NewGuid(),"staff",Request("Correct",before),At));
        Assert.Equal(initial,InvoiceLifecycleRules.Encode(failing.Documents[10]));Assert.Empty(failing.Requests);Assert.Empty(failing.Audits);Assert.Empty(failing.Archive);Assert.Equal(77,failing.NumberCounter);
    }
    private static readonly DateTimeOffset At=new(2026,11,16,12,0,0,TimeSpan.Zero);
    private static InvoicePersistenceDocument Fixture(InvoiceStatus status=InvoiceStatus.Issued)
    {
        var document=new InvoiceDocument{Id=10,Revision=2,Status=status,InvoiceNumber="0010",Date=new(2026,11,15),TaxBasisPoints=1000,
            CompanySnapshotJson="{\"BankName\":\"قدیمی\",\"County\":\"تاریخی\"}",BankAccountId=9,
            Customer=new(){CustomerId=1,Name="خریدار",County=" تاریخی\0 "},
            Items=[new(){ProductId=2,ProductName="کالا",Unit="عدد",QuantityMicros=1000001,UnitPriceRials=4001,StoredAmounts=new(4001,0,4001,400,4401)}],
            Totals=new(4001,0,4001,400,4401)};
        return new(document,new(10,null,"","created\0","old updated","IRR"),[new(10,1,"","item\0")]);
    }
    private static InvoiceLifecycleRequest Request(string op,InvoicePersistenceDocument before)=>new(op,10,2," علت ",true,
        op=="Correct"?before.Document with{Notes="اصلاح",Items=[before.Document.Items[0] with{UnitPriceRials=7000}]}:null);

    [Fact]
    public void CancelMatchesV1WithoutChangingNumberRevisionFinancialSnapshotsOrCounter()
    {
        var before=Fixture();var repo=new Memory(before);var app=new InvoiceLifecycleApplication(repo,new Backup());
        var result=app.Execute(Guid.NewGuid(),"SERVER\\staff",Request("Cancel",before),At);
        Assert.Equal(InvoiceStatus.Cancelled,result.Document.Status);Assert.Equal(2,result.Document.Revision);
        Assert.Equal("0010",result.Document.InvoiceNumber);Assert.Equal(before.Document.Totals,result.Document.Totals);
        Assert.Equal(before.Document.CompanySnapshotJson,result.Document.CompanySnapshotJson);Assert.Equal(before.Document.Customer,result.Document.Customer);
        Assert.Equal(before.Document.Items,result.Document.Items);Assert.Equal("علت",result.Document.CancellationReason);
        Assert.Equal("SERVER\\staff",result.Document.CancelledBy);Assert.Null(result.Metadata.IssuedAt);Assert.Equal("",result.Metadata.IssuedBy);
        Assert.Equal(77,repo.NumberCounter);Assert.Single(repo.Audits);Assert.Single(repo.HistoryRows);Assert.Single(repo.Archive);
        Assert.Equal("Issued->Cancelled",repo.HistoryRows[0]);Assert.Equal("InvoiceCancelled",repo.Archive[0].Action);
        Assert.Equal(InvoiceLifecycleRules.Encode(before),repo.Archive[0].BeforeJson);
        Assert.Equal(before.ItemMetadata,result.ItemMetadata);
    }

    [Fact]
    public void ReplacementClonesCancelledSnapshotsIntoFreshUnnumberedDraftAndAppendsParentLink()
    {
        var before=Fixture(InvoiceStatus.Cancelled);var repo=new Memory(before);var backup=new Backup();
        var result=new InvoiceLifecycleApplication(repo,backup).Execute(Guid.NewGuid(),"server",Request("Replace",before),At);
        Assert.Equal(11,result.Document.Id);Assert.Equal(0,result.Document.Revision);Assert.Equal(InvoiceStatus.Draft,result.Document.Status);
        Assert.Null(result.Document.InvoiceNumber);Assert.Null(result.Document.ProposedInvoiceNumber);Assert.Null(result.Document.CancelledAt);
        Assert.Equal(10,result.Document.ReplacesInvoiceId);Assert.Equal("0010",result.Document.ReplacesInvoice!.InvoiceNumber);
        Assert.Equal(before.Document.CompanySnapshotJson,result.Document.CompanySnapshotJson);Assert.Equal(before.Document.Customer,result.Document.Customer);
        Assert.Equal(1000001,result.Document.Items[0].QuantityMicros);Assert.Equal(4001,result.Document.Items[0].UnitPriceRials);
        Assert.Equal(4401,result.Document.Totals.Final);Assert.Null(result.Metadata.IssuedAt);Assert.Null(result.Metadata.IssuedBy);
        Assert.Equal(2,repo.Documents[10].Document.Revision);Assert.Equal("0010",repo.Documents[10].Document.InvoiceNumber);
        Assert.Single(repo.Documents[10].Document.Replacements);Assert.Equal(11,repo.Documents[10].Document.Replacements[0].Id);
        Assert.Equal(77,repo.NumberCounter);Assert.Equal(0,backup.Created);Assert.Equal("null->Draft",Assert.Single(repo.HistoryRows));
        Assert.Equal("ReplacementDraftCreated",Assert.Single(repo.Audits));
    }

    [Fact]
    public void CorrectionUsesCorePolicyVerifiedCheckpointAndLosslessAppendOnlyBeforeAfter()
    {
        var before=Fixture();var repo=new Memory(before);var backup=new Backup();var app=new InvoiceLifecycleApplication(repo,backup);
        var key=Guid.NewGuid();var request=Request("Correct",before);var result=app.Execute(key,"server",request,At);
        Assert.Equal(10,result.Document.Id);Assert.Equal(3,result.Document.Revision);Assert.Equal("0010",result.Document.InvoiceNumber);
        Assert.Equal(InvoiceStatus.Issued,result.Document.Status);Assert.Equal(7700,result.Document.Totals.Final);Assert.True(result.Document.RequiresRevisedOutput);
        Assert.Equal(before.Document.BankAccountId,result.Document.BankAccountId);Assert.Equal(before.Document.CompanySnapshotJson,result.Document.CompanySnapshotJson);
        Assert.Equal(before.Metadata.CreatedAt,result.Metadata.CreatedAt);Assert.Null(result.Metadata.IssuedAt);Assert.Equal("",result.Metadata.IssuedBy);
        var archive=Assert.Single(repo.Archive);Assert.Equal(InvoiceLifecycleRules.Encode(before),archive.BeforeJson);
        Assert.Equal(InvoiceLifecycleRules.Hash(archive.BeforeJson),archive.BeforeHash);Assert.Equal(InvoiceLifecycleRules.Hash(archive.AfterJson),archive.AfterHash);
        Assert.Contains("\\u0000",archive.BeforeJson);Assert.NotNull(archive.Backup);Assert.Equal(1,backup.Created);Assert.Equal(1,backup.Gates);
        Assert.Empty(repo.HistoryRows);Assert.Equal("InvoiceCorrected",Assert.Single(repo.Audits));Assert.Equal(77,repo.NumberCounter);
        backup.Ready=false;
        var replay=app.Execute(key,"server",request,At.AddMinutes(1));Assert.Equal(3,replay.Document.Revision);Assert.Equal(1,backup.Created);Assert.Single(repo.Archive);
        Assert.Throws<InvoiceLifecycleRequestConflictException>(()=>app.Execute(key,"other",request,At));
        Assert.Throws<InvoiceLifecycleRequestConflictException>(()=>app.Execute(key,"server",request with{Reason="other"},At));
    }

    [Theory]
    [InlineData("Cancel")]
    [InlineData("Replace")]
    [InlineData("Correct")]
    public void EveryCommitFailureRollsBackDocumentArchiveAuditHistoryRequestAndIdentity(string operation)
    {
        var before=Fixture(operation=="Replace"?InvoiceStatus.Cancelled:InvoiceStatus.Issued);var repo=new Memory(before){FailAfterArchive=true};
        var initial=InvoiceLifecycleRules.Encode(before);
        Assert.Throws<IOException>(()=>new InvoiceLifecycleApplication(repo,new Backup()).Execute(Guid.NewGuid(),"server",Request(operation,before),At));
        Assert.Equal(initial,InvoiceLifecycleRules.Encode(repo.Documents[10]));Assert.Single(repo.Documents);Assert.Empty(repo.Archive);
        Assert.Empty(repo.Requests);Assert.Empty(repo.HistoryRows);Assert.Empty(repo.Audits);Assert.Equal(11,repo.NextId);Assert.Equal(77,repo.NumberCounter);
    }

    [Fact]
    public async Task ConcurrentCancelAttemptsAllowExactlyOneWithoutDuplicateEvidence()
    {
        var before=Fixture();var repo=new Memory(before);var app=new InvoiceLifecycleApplication(repo,new Backup());
        var attempts=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>{try{app.Execute(Guid.NewGuid(),"server",Request("Cancel",before),At);return true;}catch(InvoiceLifecycleConflictException){return false;}})));
        Assert.Single(attempts,x=>x);Assert.Single(attempts,x=>!x);Assert.Single(repo.Archive);Assert.Single(repo.Audits);Assert.Single(repo.HistoryRows);Assert.Single(repo.Requests);
    }

    [Fact]
    public void UnsafeBackupAndRacedSourcePreventCorrectionBeforeAnyCommit()
    {
        var before=Fixture();var repo=new Memory(before);var backup=new Backup{Scope="wrong database"};
        Assert.Throws<DataValidationException>(()=>new InvoiceLifecycleApplication(repo,backup).Execute(Guid.NewGuid(),"server",Request("Correct",before),At));
        Assert.Empty(repo.Archive);Assert.Empty(repo.Requests);
        backup=new Backup{AfterVerify=()=>repo.Documents[10]=before with{Document=before.Document with{Revision=3}}};
        Assert.Throws<InvoiceLifecycleConflictException>(()=>new InvoiceLifecycleApplication(repo,backup).Execute(Guid.NewGuid(),"server",Request("Correct",before),At));
        Assert.Empty(repo.Archive);Assert.Empty(repo.Requests);
    }

    [Fact]
    public void CoreProtectedFieldsAndDamagedArchiveRejectBeforeBackupCreation()
    {
        var before=Fixture();var repo=new Memory(before);var backup=new Backup();var app=new InvoiceLifecycleApplication(repo,backup);
        var request=Request("Correct",before);
        foreach(var proposal in new[]{request.Proposal! with{TaxBasisPoints=925},request.Proposal! with{BankAccountId=8},request.Proposal! with{InvoiceNumber="11"},request.Proposal! with{CompanySnapshotJson="{}"}})
            Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"server",request with{Proposal=proposal},At));
        Assert.Equal(0,backup.Created);Assert.Empty(repo.Archive);
        repo.Damaged=true;Assert.Throws<DataValidationException>(()=>app.Execute(Guid.NewGuid(),"server",request,At));Assert.Equal(0,backup.Created);
    }

    [Fact]
    public async Task MissingSafetyAndAuthorizationFailClosedBeforeBodyOrStorage()
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        foreach(var allowed in new[]{false,true})
        {
            var c=new DefaultHttpContext{RequestServices=services,User=new(new ClaimsIdentity([new Claim(ClaimTypes.Name,"server")],"offline"))};
            c.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes("{"));using var output=new MemoryStream();c.Response.Body=output;
            var result=await SandboxInvoiceLifecycleApi.WriteAsync(c,new Authorization(allowed),new(new UnavailableInvoiceLifecycleRepository(),new UnavailableInvoiceLifecycleBackup()),true,At);
            await result.ExecuteAsync(c);Assert.Equal(allowed?503:403,c.Response.StatusCode);
        }
        Assert.False(new InvoiceLifecycleApplication(new UnavailableInvoiceLifecycleRepository(),new Backup()).StorageReady);
        Assert.False(new InvoiceLifecycleApplication(new Memory(Fixture()),new UnavailableInvoiceLifecycleBackup()).CorrectionReady);
    }

    private sealed class Backup:IVerifiedInvoiceLifecycleBackup
    {
        public bool Ready=true;public int Created,Gates;public string Scope="local:TANDIS_TEST/TandisWeb_Sandbox";public Action? AfterVerify;
        public bool Available=>Ready;public string Blocker=>"synthetic unavailable";
        public IDisposable AcquireOutputGate(long invoiceId){Gates++;return new Gate();}
        public LifecycleBackupProof CreateAndVerify(InvoicePersistenceDocument source,string beforeHash,DateTimeOffset at)
        {Created++;AfterVerify?.Invoke();return new(Scope,source.Document.Id,source.Document.Revision,beforeHash,"memory-only checkpoint",new('F',64),at);}
        private sealed class Gate:IDisposable{public void Dispose(){}}
    }
    private sealed class Memory(InvoicePersistenceDocument initial):IInvoiceLifecycleRepository,IInvoiceLifecycleTransaction
    {
        private readonly object sync=new();
        public Dictionary<long,InvoicePersistenceDocument> Documents=new(){{10,InvoiceLifecycleRules.Detach(initial)}};
        public Dictionary<Guid,(string Actor,string Payload,InvoicePersistenceDocument Result)> Requests=[];
        public List<InvoiceLifecycleArchive> Archive=[];public List<string> Audits=[],HistoryRows=[];
        public long NextId=11,NumberCounter=77;public bool FailAfterArchive,Damaged;public string ManualTaxStatus="اعلام نشده";public bool EverReported;
        public bool Available=>true;public string Blocker=>"";
        public bool AtomicCorrectionAvailable{get;set;}
        public bool ApplicationIssued=true,FailGate;public int ReleasedGates;
        public IDisposable AcquireCorrectionGate(long id)
        {if(!AtomicCorrectionAvailable||FailGate)throw new IOException("output gate unavailable");return new RoutineGate(()=>ReleasedGates++);}
        private sealed class RoutineGate(Action release):IDisposable{public void Dispose()=>release();}
        public T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> action)
        {
            lock(sync){var docs=Documents.ToDictionary(p=>p.Key,p=>InvoiceLifecycleRules.Detach(p.Value));var requests=new Dictionary<Guid,(string,string,InvoicePersistenceDocument)>(Requests);
                var archive=Archive.ToList();var audits=Audits.ToList();var history=HistoryRows.ToList();var next=NextId;
                try{return action(this);}catch{Documents=docs;Requests=requests;Archive=archive;Audits=audits;HistoryRows=history;NextId=next;throw;}}
        }
        public InvoicePersistenceDocument? Replay(Guid key,string actor,string payload)
        {if(!Requests.TryGetValue(key,out var value))return null;if(value.Actor!=actor||value.Payload!=payload)throw new InvoiceLifecycleRequestConflictException();return InvoiceLifecycleRules.Detach(value.Result);}
        public InvoicePersistenceDocument? Read(long id)=>Documents.TryGetValue(id,out var value)?InvoiceLifecycleRules.Detach(value):null;
        public CorrectionEligibility Eligibility(long id,DateOnly today)=>new(Documents[id].Document.Status,ApplicationIssued,false,true,false,Documents[id].Document.Date,ManualTaxStatus,EverReported,today);
        public void VerifyArchive(long id){if(Damaged||Archive.Any(a=>InvoiceLifecycleRules.Hash(a.BeforeJson)!=a.BeforeHash||InvoiceLifecycleRules.Hash(a.AfterJson)!=a.AfterHash))throw new DataValidationException("damaged archive");}
        public IReadOnlyList<InvoiceLifecycleArchive> History(long id)=>Archive.ToArray();
        public long AllocateDocumentId()=>NextId++;
        public void Commit(Guid key,string actor,string payload,InvoiceLifecycleCommit commit)
        {
            Documents[commit.After.Document.Id]=InvoiceLifecycleRules.Detach(commit.After);
            if(commit.ParentAfter is {} parent)Documents[parent.Document.Id]=InvoiceLifecycleRules.Detach(parent);
            Audits.Add(commit.Archive.Action);Archive.Add(commit.Archive);
            if(commit.Archive.NewStatus is {} status)HistoryRows.Add((commit.Archive.PreviousStatus??"null")+"->"+status);
            if(FailAfterArchive)throw new IOException("synthetic commit failure");
            Requests.Add(key,(actor,payload,InvoiceLifecycleRules.Detach(commit.After)));
        }
    }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
}
