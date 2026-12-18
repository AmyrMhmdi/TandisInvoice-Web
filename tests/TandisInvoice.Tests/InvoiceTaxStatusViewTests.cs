using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class InvoiceTaxStatusViewTests
{
    [Theory][InlineData("","ارسال نشده")][InlineData("اعلام نشده","ارسال نشده")][InlineData("اعلام شده","ارسال شده")][InlineData("وضعیت قدیمی ناشناخته",null)]
    public void LocalManualStatusUsesNewLabelsWithoutChangingStoredOriginal(string original,string? label)
    {
        var m=new Memory();m.State=m.State with{Reporting=[new("Application",1,original,1,2)]};
        var before=DraftStorageJson.Encode(m.State);var first=m.App.ReadInvoiceTaxStatus(1,7);var reopened=m.App.ReadInvoiceTaxStatus(1,7);
        Assert.Equal(label,first.LocalStatus);Assert.Equal(original,first.Original);Assert.Equal(first,reopened);Assert.True(first.EverReported);
        Assert.Equal(before,DraftStorageJson.Encode(m.State));Assert.Equal(0,m.Commits);
    }
    [Fact] public void LocalManualStatusDefaultsAreNotInventedForHistoricalUnknownOrCancelledRecords()
    {
        Assert.Null(InvoiceLocalTaxStatus.Label(""));Assert.Null(InvoiceLocalTaxStatus.Label("ثبت نشده",true));
        var m=new Memory();m.Document.Status=InvoiceStatus.Cancelled;var v=m.App.ReadInvoiceTaxStatus(1,7);
        Assert.Null(v.LocalStatus);Assert.False(v.CanChange);Assert.Equal(0,m.Commits);
    }
    [Fact] public void LocalManualStatusListProjectionPreservesSnapshotsAmountsAndUnknownValues()
    {
        var d=WebExcelWorkflowTests.Document(9007199254740993);var issued=new InvoiceSummaryRow(d.Id,d.InvoiceNumber,d.Status,d.Revision,d.Date,d.Customer,d.Totals);
        var rows=new[]{issued,issued with{Id=2,Status=InvoiceStatus.Cancelled},issued with{Id=3},issued with{Id=4}};
        var original=DraftStorageJson.Encode(rows);var result=InvoiceLocalTaxStatus.Attach(rows,[new("Application",d.Id,"اعلام شده",1,1),new("Application",3,"وضعیت ناشناخته",0,1)]);
        Assert.Equal("ارسال شده",result[0].LocalTaxStatus);Assert.Equal("اعلام شده",result[0].TaxStatusOriginal);Assert.Same(issued.Buyer,result[0].Buyer);
        Assert.False(result[1].TaxStatusAvailable);Assert.Null(result[1].LocalTaxStatus);Assert.Null(result[2].LocalTaxStatus);Assert.Equal("وضعیت ناشناخته",result[2].TaxStatusOriginal);
        Assert.Equal("ارسال نشده",result[3].LocalTaxStatus);Assert.Equal(original,DraftStorageJson.Encode(rows));Assert.Equal(issued.Totals,result[0].Totals);
    }
    [Fact] public async Task LocalManualStatusApiReadExposesLabelWithoutEnablingWriteGate()
    {
        var m=new Memory();var result=await SandboxExcelPersistenceApi.InvoiceTaxStatusAsync(1,7,Context(true),new Auth(true),m.App,Options(true));
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value,SandboxDraftApi.WireJson));
        Assert.Equal("ارسال نشده",json.RootElement.GetProperty("state").GetProperty("localStatus").GetString());
        Assert.Equal("",json.RootElement.GetProperty("state").GetProperty("original").GetString());Assert.False(json.RootElement.GetProperty("writesEnabled").GetBoolean());Assert.Equal(0,m.Commits);
    }
    [Fact] public void ReadKeepsMissingOriginalEmptyAndUsesOneTransactionWithoutCommit()
    {
        var m=new Memory();var before=DraftStorageJson.Encode(m.Document);var view=m.App.ReadInvoiceTaxStatus(1,7);
        Assert.Equal("ثبت نشده",view.Status);Assert.Equal("",view.Original);Assert.True(view.CanChange);Assert.Equal(9,view.Revision);
        Assert.Equal(1,m.Transactions);Assert.Equal(0,m.Commits);Assert.Equal(before,DraftStorageJson.Encode(m.Document));
    }
    [Theory][InlineData(InvoiceStatus.Draft,"ثبت نشده")][InlineData(InvoiceStatus.Cancelled,"باطل شده")]
    public void NonIssuedRecordsAreViewOnly(InvoiceStatus status,string display)
    {var m=new Memory();m.Document.Status=status;var view=m.App.ReadInvoiceTaxStatus(1,7);Assert.False(view.CanChange);Assert.Equal(display,view.Status);Assert.NotEmpty(view.Reason);Assert.Equal(0,m.Commits);}
    [Fact] public void ReportedHistoryIsPreservedWhenCurrentStatusIsUnreported()
    {var m=new Memory();m.State=m.State with{Reporting=[new("Application",1,"اعلام نشده",1,2)]};var v=m.App.ReadInvoiceTaxStatus(1,7);Assert.True(v.EverReported);Assert.Equal("اعلام نشده",v.Original);Assert.True(v.CanChange);Assert.Equal(0,m.Commits);}
    [Theory][InlineData(false)][InlineData(true)]
    public void NumberAliasesInOtherOrHistoricalRecordsDisableChanges(bool historical)
    {
        var m=new Memory();
        m.State=historical?m.State with{History=[new(2,1,1,"1010","hash",1405,1,"۱۰۱۰","old","باطل شده","","","1405/01/01",0,0,0,"0","[]")]}:m.State with{Numbered=[new(1,"1010"),new(2,"۰۰۱۰۱۰")]};
        Assert.False(m.App.ReadInvoiceTaxStatus(1,7).CanChange);Assert.Equal(0,m.Commits);
    }
    [Fact] public void StaleInvoiceRevisionFailsWithoutReadingReportingOrWriting()
    {var m=new Memory();Assert.Throws<ExcelStaleException>(()=>m.App.ReadInvoiceTaxStatus(1,6));Assert.Equal(0,m.Reads);Assert.Equal(0,m.Commits);}
    [Theory][InlineData(false,true,403)][InlineData(true,false,503)]
    public async Task AuthenticationAndStorageGateRunBeforeProvider(bool signed,bool storage,int status)
    {
        var m=new Memory();var c=Context(signed);var result=await SandboxExcelPersistenceApi.InvoiceTaxStatusAsync(1,7,c,new Auth(signed),m.App,Options(storage));
        Assert.Equal(status,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);Assert.Equal(0,m.Transactions);
    }
    [Fact] public async Task AuthenticatedReadWorksWithWritesOffAndKeepsInt64Strings()
    {
        var m=new Memory();m.Document.Id=9007199254740993;var c=Context(true);
        var result=await SandboxExcelPersistenceApi.InvoiceTaxStatusAsync(m.Document.Id,7,c,new Auth(true),m.App,Options(true));
        var value=Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(value,SandboxDraftApi.WireJson));
        Assert.False(json.RootElement.GetProperty("writesEnabled").GetBoolean());Assert.Equal("HOST\\staff",json.RootElement.GetProperty("actor").GetString());
        Assert.Equal("9007199254740993",json.RootElement.GetProperty("state").GetProperty("id").GetString());Assert.Equal(0,m.Commits);
    }
    private static ExcelPersistenceOptions Options(bool storage)=>new(storage,false,false,false,false,"",false,"","",false);
    private static DefaultHttpContext Context(bool signed){var c=new DefaultHttpContext();if(signed)c.User=new(new ClaimsIdentity([new(ClaimTypes.Name,"HOST\\staff")],"Windows"));return c;}
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
    private sealed class Memory:IExcelPersistence,IExcelTransaction
    {
        public InvoiceDocument Document=WebExcelWorkflowTests.Document();
        public ExcelPersistentState State=new(new(9,null,null,null),[],[],[],[],[],null);
        public int Transactions,Commits,Reads;
        public Memory(){Document.Id=1;Document.Revision=7;Document.InvoiceNumber="1010";}
        public ExcelPersistenceApplication App=>new(this,new UnavailableExcelBackup());
        public T Atomic<T>(Func<IExcelTransaction,T> action){Transactions++;return action(this);}
        public ExcelPersistentState Read(bool digest=false){Reads++;return State;}
        public InvoicePersistenceDocument? ReadInvoice(long id)=>id==Document.Id?new(Document,new(id,null,null,"created","updated","IRR"),[]):null;
        public ExcelOutcome? Replay(Guid key,string actor,string payload)=>null;
        public ExcelOutcome Commit(Guid key,string actor,string payload,ExcelMutation mutation,DateTimeOffset at){Commits++;throw new Exception("Read must never commit a write");}
    }
}
