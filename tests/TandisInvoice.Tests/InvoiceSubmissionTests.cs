using System.Text.Json;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceSubmissionTests
{
    private static readonly DateTimeOffset At=new(2026,11,18,0,0,0,TimeSpan.Zero);
    private static InvoiceDocument Proposal()=>new(){Date=new(2026,11,18),TaxBasisPoints=1000,Customer=new(){CustomerId=1,Name="DEMO buyer",County="legacy county",EconomicNumber="legacy economic"},CompanySnapshotJson="{}",Items=[new(){ProductId=7,ProductName="DEMO product",Unit="عدد",QuantityMicros=1234567,UnitPriceRials=1000000,DiscountRials=34567}]};
    [Fact] public void SingleActionStagesIssuesAndExactReplayPreservesAllSnapshotsAndOneNumber()
    {
        var m=new Memory();var app=new InvoiceSubmissionApplication(m);var key=Guid.NewGuid();var input=new InvoiceSubmissionRequest(Proposal(),"2131");
        var issued=app.Submit(key,input,"staff",At);var replay=app.Submit(key,input,"staff",At.AddDays(1));
        Assert.Equal(DraftStorageJson.Encode(issued),DraftStorageJson.Encode(replay));Assert.Equal(1320000,issued.Totals.Final);
        Assert.Equal(InvoiceStatus.Issued,issued.Status);Assert.Equal("2131",issued.InvoiceNumber);Assert.Equal(2132,m.Next);
        Assert.Equal(2,issued.Revision);Assert.Equal("legacy county",issued.Customer.County);Assert.Equal("legacy economic",issued.Customer.EconomicNumber);
        Assert.NotNull(issued.Items[0].StoredAmounts);Assert.Single(m.Documents);Assert.Equal(2,m.Requests.Count);Assert.Equal(new[]{"DraftSaved","InvoiceIssued"},m.Audits);
        Assert.Throws<DraftRequestConflictException>(()=>app.Submit(key,input with{Document=input.Document with{Notes="changed"}},"staff",At));
        Assert.Equal(2,m.Audits.Count);Assert.Equal(2132,m.Next);
    }
    [Fact] public void FailedIssueCommitRollsBackStageIdentityRequestsAuditAndCounter()
    {
        var m=new Memory{FailIssue=true};var app=new InvoiceSubmissionApplication(m);
        Assert.Throws<InvalidOperationException>(()=>app.Submit(Guid.NewGuid(),new(Proposal(),"2131"),"staff",At));
        Assert.Empty(m.Documents);Assert.Empty(m.Requests);Assert.Empty(m.Audits);Assert.Equal(2131,m.Next);Assert.Equal(1,m.NextId);
    }
    [Theory] [InlineData("2132",null)] [InlineData("1010",1010L)]
    public void ChangedConfirmationOrReservedCancelledNumberLeavesNoPartialDraft(string confirmed,long? manual)
    {
        var m=new Memory();m.Reserved.Add(1010);var p=Proposal() with{ProposedInvoiceNumber=manual};
        Assert.Throws<DataValidationException>(()=>new InvoiceSubmissionApplication(m).Submit(Guid.NewGuid(),new(p,confirmed),"staff",At));
        Assert.Empty(m.Documents);Assert.Empty(m.Audits);Assert.Empty(m.Requests);Assert.Equal(2131,m.Next);
    }
    [Fact] public void ProposalPreviewIsReadOnlyAndUsesOriginalCoreTotals()
    {
        var m=new Memory();var result=new SandboxIssueApplication(m).PreviewProposal(Proposal(),"staff",At);
        Assert.Equal("2131",result.InvoiceNumber);Assert.Equal(1320000,result.Totals.Final);
        Assert.Empty(m.Documents);Assert.Empty(m.Audits);Assert.Empty(m.Requests);Assert.Equal(1,m.NextId);Assert.Equal(2131,m.Next);
    }
    [Fact] public async Task ConcurrentExactRetriesIssueOnlyOnce()
    {
        var m=new Memory();var app=new InvoiceSubmissionApplication(m);var key=Guid.NewGuid();var p=new InvoiceSubmissionRequest(Proposal(),"2131");
        var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>app.Submit(key,p,"staff",At))));
        Assert.Equal(results[0].Id,results[1].Id);Assert.Single(m.Documents);Assert.Equal(2,m.Audits.Count);Assert.Equal(2132,m.Next);
    }
    [Fact] public void ExistingDraftStaleRevisionCannotBeOverwrittenOrDoubleIssued()
    {
        var m=new Memory();var draft=Proposal() with{Id=9,Revision=4};m.Documents[9]=draft;m.NextId=10;
        var app=new InvoiceSubmissionApplication(m);var issued=app.Submit(Guid.NewGuid(),new(draft,"2131"),"staff",At);
        Assert.Equal(7,issued.Revision); // Existing save +1 and installed issue +2; no SQL revision rule changed.
        Assert.Throws<DataValidationException>(()=>app.Submit(Guid.NewGuid(),new(draft,"2132"),"staff",At));
        Assert.Equal(DraftStorageJson.Encode(issued),DraftStorageJson.Encode(m.Documents[9]));Assert.Equal(2,m.Audits.Count);Assert.Equal(2132,m.Next);
    }
    [Theory] [InlineData("123456789012345",24)] [InlineData("12345678901234567",24)] [InlineData("1234567890123456",23)] [InlineData("1234567890123456",25)]
    public void BankRejectsIncorrectNonemptyLengths(string card,int ibanLength)=>
        Assert.Throws<DataValidationException>(()=>new BankEditInput(null,0,"DEMO",new string('1',ibanLength),card,"",false).Prepare());
    [Fact] public void BankNormalizesDigitScriptsAndWhitespaceWithoutGroupingIdentifiers()
    {
        var bank=new BankEditInput(null,0,"DEMO","۱۲۳۴ ۵۶۷۸ ۹۰۱۲ ۳۴۵۶ ۷۸۹۰ ۱۲۳۴","۰۰۱۲ ۳۴۵۶\u00a0۷۸۹۰ ۱۲۳۴","",false).Prepare();
        Assert.Equal("IR123456789012345678901234",bank.IBAN);Assert.Equal("0012345678901234",bank.CardNumber);
        Assert.Equal("",new BankEditInput(null,0,"DEMO","","","",false).Prepare().CardNumber);
    }
    private sealed class Memory:ISandboxInvoiceSubmissionStore,ISandboxSubmissionTransaction,IIdempotentSandboxDraftStorage,ISandboxIssueStorage,ISandboxDraftTransaction,ISandboxIssueSession
    {
        private readonly object gate=new();public Dictionary<long,InvoiceDocument> Documents=[];public Dictionary<Guid,(string Actor,string Body,InvoiceDocument Result)> Requests=[];
        public List<string> Audits=[];public HashSet<long> Reserved=[];public long? Next=2131;public long NextId=1;public bool FailIssue;
        public IIdempotentSandboxDraftStorage Drafts=>this;public ISandboxIssueStorage Issuing=>this;
        public T Atomic<T>(Func<ISandboxSubmissionTransaction,T> action){lock(gate){var docs=Documents.ToDictionary(p=>p.Key,p=>DraftSaveApplication.Detach(p.Value));var req=Requests.ToDictionary();var audits=Audits.ToList();var next=Next;var id=NextId;try{return action(this);}catch{Documents=docs;Requests=req;Audits=audits;Next=next;NextId=id;throw;}}}
        T ISandboxDraftStorage.Atomic<T>(Func<ISandboxDraftTransaction,T> action)=>action(this);
        T ISandboxIssueStorage.Atomic<T>(Func<ISandboxIssueSession,T> action)=>action(this);
        InvoicePersistenceDocument? ISandboxDraftTransaction.Read(long id)=>Documents.TryGetValue(id,out var d)?new(d,new(id,null,null,"t","t","IRR"),[]):null;
        public InvoiceDocument? Read(long id)=>Documents.GetValueOrDefault(id);
        public long AllocateId()=>NextId++;
        public void Write(InvoiceDocument d)=>Documents[d.Id]=DraftSaveApplication.Detach(d);
        public void Audit(string actor,DateTimeOffset at,InvoiceDocument d)=>Audits.Add("DraftSaved");
        public InvoiceDocument? Replay(Guid key,string actor,string body){if(!Requests.TryGetValue(key,out var r))return null;if(r.Actor!=actor||r.Body!=body)throw new DraftRequestConflictException();return DraftSaveApplication.Detach(r.Result);}
        public InvoiceDocument SaveOnce(Guid key,string actor,string body,Func<ISandboxDraftTransaction,InvoiceDocument> action){if(Replay(key,actor,body) is {} replay)return replay;var d=action(this);Requests.Add(key,(actor,body,DraftSaveApplication.Detach(d)));return d;}
        public SandboxIssueContext Context(long customer,long? bank)=>new(Next,customer==1,JsonSerializer.Serialize(new CompanySettings{CompanyName="DEMO seller",NextInvoiceNumber=Next}),null,Documents.Values.Where(d=>d.InvoiceNumber is not null).Select(d=>new IssueNumberRow(d.Id,d.InvoiceNumber!)).ToArray(),Reserved.Select(n=>new HistoricalNumberRow(n)).ToArray());
        public void Commit(Guid key,string actor,string body,InvoiceDocument before,InvoiceDocument issued,long? oldNext,long? next,DateTimeOffset at){if(FailIssue)throw new InvalidOperationException("synthetic commit failure");if(Documents[before.Id].Revision!=before.Revision||Documents[before.Id].Status!=InvoiceStatus.Draft)throw new DataValidationException(DraftSaveApplication.RevisionConflictMessage);Documents[issued.Id]=DraftSaveApplication.Detach(issued);Next=next;Requests.Add(key,(actor,body,DraftSaveApplication.Detach(issued)));Audits.Add("InvoiceIssued");}
    }
}
