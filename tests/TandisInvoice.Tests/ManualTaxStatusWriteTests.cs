using System.Security.Claims;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

// Contract acceptance with a test-only durable-in-memory store, never SQL.
public sealed class ManualTaxStatusWriteTests
{
    private static ExcelPersistenceOptions Options(bool enabled=true)=>new(true,false,false,false,false,"",false,"","",false,enabled);
    private static DefaultHttpContext Context(ExcelTaxStatusRequest request,Guid key,bool signed=true)
    {
        var c=new DefaultHttpContext();if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"HOST\\staff")],"Windows"));
        c.Request.Scheme="http";c.Request.Host=new("127.0.0.1:5190");c.Request.Headers.Origin="http://127.0.0.1:5190";
        c.Request.Headers["Idempotency-Key"]=key.ToString("D");c.Request.ContentType="application/json";
        c.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request,SandboxDraftApi.WireJson)));return c;
    }
    private static ExcelTaxStatusRequest Request(long revision=9,string original="",string status="اعلام شده",string kind="Application")=>new(revision,new(kind,1,original,status,true));
    private static int Code(IResult r)=>Assert.IsAssignableFrom<IStatusCodeHttpResult>(r).StatusCode??200;
    private static Task<IResult> Save(Store s,ExcelTaxStatusRequest request,Guid key)=>SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(1,Context(request,key),new Auth(true),s.App,Options());

    [Fact] public async Task EnabledApplicationPermissionSavesReopensAndPreservesFinancialDocument()
    {
        var s=new Store();var before=DraftStorageJson.Encode(s.Document);var numbers=DraftStorageJson.Encode(s.State.Numbered);var first=Guid.NewGuid();
        Assert.Equal(200,Code(await Save(s,Request(),first)));
        Assert.Equal("ارسال شده",s.App.ReadInvoiceTaxStatus(1,7).LocalStatus);Assert.Equal("HOST\\staff",s.Actor);
        Assert.Equal(200,Code(await Save(s,Request(10,"اعلام شده","اعلام نشده"),Guid.NewGuid())));
        // A new application instance reopens the same persisted test-store state.
        var reopened=new ExcelPersistenceApplication(s,new UnavailableExcelBackup()).ReadInvoiceTaxStatus(1,7);
        Assert.Equal("ارسال نشده",reopened.LocalStatus);Assert.True(reopened.EverReported);Assert.Equal(2,s.Commits);Assert.Equal(2,s.Audits);
        Assert.Equal(before,DraftStorageJson.Encode(s.Document));Assert.Equal(numbers,DraftStorageJson.Encode(s.State.Numbered));
    }
    [Fact] public async Task ExactReplayUsesSameRequestAndChangedPayloadOrStaleRevisionCannotWrite()
    {
        var s=new Store();var key=Guid.NewGuid();var request=Request();Assert.Equal(200,Code(await Save(s,request,key)));
        Assert.Equal(200,Code(await Save(s,request,key)));Assert.Equal(1,s.Commits);Assert.Single(s.Requests);
        Assert.Equal(409,Code(await Save(s,request with{Change=request.Change with{Status="اعلام نشده"}},key)));
        Assert.Equal(409,Code(await Save(s,Request(9,"اعلام شده","اعلام نشده"),Guid.NewGuid())));Assert.Equal(1,s.Commits);
    }
    [Theory][InlineData(InvoiceStatus.Draft)][InlineData(InvoiceStatus.Cancelled)]
    public async Task NonIssuedInvoicesAreRejectedBeforeCommit(InvoiceStatus status)
    {var s=new Store();s.Document.Status=status;Assert.Equal(400,Code(await Save(s,Request(),Guid.NewGuid())));Assert.Equal(0,s.Commits);}
    [Fact] public async Task HistoricalRecordsAndMismatchedRouteAreRejectedBeforeStorage()
    {
        var s=new Store();Assert.Equal(403,Code(await Save(s,Request(kind:"Historical"),Guid.NewGuid())));Assert.Equal(0,s.Transactions);
        var mismatch=await SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(2,Context(Request(),Guid.NewGuid()),new Auth(true),s.App,Options());Assert.Equal(400,Code(mismatch));Assert.Equal(0,s.Transactions);
    }
    [Fact] public async Task AuthenticationOriginAndIndependentPermissionFailClosedBeforeStorage()
    {
        var s=new Store();var r=Request();var key=Guid.NewGuid();
        Assert.Equal(403,Code(await SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(1,Context(r,key,false),new Auth(false),s.App,Options())));
        Assert.Equal(503,Code(await SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(1,Context(r,key),new Auth(true),s.App,Options(false))));
        var cross=Context(r,key);cross.Request.Headers.Origin="https://other.invalid";Assert.Equal(403,Code(await SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(1,cross,new Auth(true),s.App,Options())));
        Assert.Equal(503,Code(await SandboxExcelPersistenceApi.InvoiceTaxStatusWriteAsync(1,Context(r,key),new Auth(true),s.App,Options() with{Storage=false})));
        Assert.Equal(0,s.Transactions);Assert.Equal(0,s.Commits);
    }
    [Fact] public async Task NewPermissionIsAdvertisedButDoesNotEnableLegacyHistoricalWriter()
    {
        var s=new Store();var r=Request();var c=Context(r,Guid.NewGuid());
        var read=await SandboxExcelPersistenceApi.InvoiceTaxStatusAsync(1,7,c,new Auth(true),s.App,Options());
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(read).Value,SandboxDraftApi.WireJson));Assert.True(json.RootElement.GetProperty("writesEnabled").GetBoolean());
        var transactions=s.Transactions;
        Assert.Equal(503,Code(await SandboxExcelPersistenceApi.TaxStatusAsync(Context(Request(kind:"Historical"),Guid.NewGuid()),new Auth(true),s.App,Options())));
        Assert.Equal(transactions,s.Transactions);Assert.Equal(0,s.Commits);Assert.False(Options(false).ApplicationTaxStatusWrites);
    }
    [Fact] public async Task StorageFailureGivesStatusSpecificUncertainFeedbackWithoutFakeBackupRequirements()
    {
        var s=new Store(){FailCommit=true};var result=await Save(s,Request(),Guid.NewGuid());Assert.Equal(503,Code(result));
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value,SandboxDraftApi.WireJson));
        var message=json.RootElement.GetProperty("error").GetString()!;Assert.Contains("وضعیت محلی",message);Assert.Contains("درخواست قبلی را حفظ",message);Assert.DoesNotContain("پشتیبان",message);Assert.Equal(0,s.Commits);
    }
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
    private sealed class Store:IExcelPersistence,IExcelTransaction
    {
        public InvoiceDocument Document=WebExcelWorkflowTests.Document();
        public ExcelPersistentState State=new(new(9,null,null,null),[],[],[],[],[],null){Numbered=[new(1,"1010")]};
        public Dictionary<Guid,(string Actor,string Payload,ExcelOutcome Result)> Requests=[];
        public int Transactions,Commits,Audits;public string Actor="";public bool FailCommit;
        public Store(){Document.Id=1;Document.Revision=7;}
        public ExcelPersistenceApplication App=>new(this,new UnavailableExcelBackup());
        public T Atomic<T>(Func<IExcelTransaction,T> action){Transactions++;return action(this);}
        public ExcelPersistentState Read(bool digest=false)=>State;
        public InvoicePersistenceDocument? ReadInvoice(long id)=>id==1?new(Document,new(1,null,null,"created","updated","IRR"),[]):null;
        public ExcelOutcome? Replay(Guid key,string actor,string payload)
        {if(!Requests.TryGetValue(key,out var saved))return null;if(saved.Actor!=actor||saved.Payload!=payload)throw new ExcelKeyConflictException();return saved.Result;}
        public ExcelOutcome Commit(Guid key,string actor,string payload,ExcelMutation mutation,DateTimeOffset at)
        {
            if(FailCommit)throw new IOException("Synthetic storage failure; no writes performed.");
            Assert.Equal("TaxStatus",mutation.Kind);var change=mutation.Data.Deserialize<ExcelTaxStatusChange>(DraftStorageJson.Options)!;
            var previous=State.Reporting.SingleOrDefault(r=>r.RecordId==1);var next=State.Settings.Revision+1;
            State=State with{Settings=State.Settings with{Revision=next},Reporting=[new("Application",1,change.Status,previous?.EverReported==1||change.Status=="اعلام شده"?1:0,next)]};
            Actor=actor;Commits++;Audits++;var result=new ExcelOutcome(next,0,0,0,"ثبت محلی انجام شد.");Requests.Add(key,(actor,payload,result));return result;
        }
    }
}
