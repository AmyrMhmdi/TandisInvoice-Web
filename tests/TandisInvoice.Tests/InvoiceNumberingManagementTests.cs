using System.IO;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceNumberingManagementTests
{
    private static NumberingContext State()=>new(2131,0,[new(3,"2129"),new(4,"۲۱۳۰"),new(6,"1010")],[]);
    [Theory]
    [InlineData("۲۱۳۱",2131L)] [InlineData("٢١٣١",2131L)] [InlineData(" 002131 ",2131L)]
    [InlineData("\u20002131\u3000",2131L)] [InlineData("9223372036854775807",long.MaxValue)]
    public void UsesExactWpfPositiveInt64Parser(string raw,long expected)=>Assert.Equal(expected,InvoiceNumberingRules.Parse(raw));
    [Theory]
    [InlineData("")] [InlineData(" \t\n")] [InlineData("\u0085\u2000\u3000")]
    public void EmptyAndWhitespaceDisableIssuingWithNull(string raw)=>Assert.Null(InvoiceNumberingRules.Parse(raw));
    [Theory]
    [InlineData("0")] [InlineData("-1")] [InlineData("+2131")] [InlineData("2,131")]
    [InlineData("2131.0")] [InlineData("9223372036854775808")] [InlineData("\u200B2131")]
    public void RejectsInvalidSignsGroupingDecimalsOverflowAndExtraBytes(string raw)=>Assert.Throws<DataValidationException>(()=>InvoiceNumberingRules.Parse(raw));
    [Fact] public void WpfTrailingNullCompatibilityIsPreservedButEmbeddedNullCannotChangeANumber()
    {
        foreach(var raw in new[]{"2131\0","2131\0\0"," ۲۱۳۱\0 ","0002131\0"})Assert.Equal(2131,InvoiceNumberingRules.Parse(raw));
        foreach(var raw in new[]{"21\0"+"31","2131 \0","\02131","2131\0x"})Assert.Throws<DataValidationException>(()=>InvoiceNumberingRules.Parse(raw));
    }
    [Fact] public void Cancelled1010NeverLowersTheRequiredCounterBelow2130()
    {
        var s=State();Assert.Equal(2130,InvoiceNumberingRules.Maximum(s));
        Assert.Equal(2131,InvoiceNumberingRules.Validate(s,new(2131,0,"۲۱۳۱")));
        foreach(var raw in new[]{"1010","1011","2129","2130"})Assert.Throws<DataValidationException>(()=>InvoiceNumberingRules.Validate(s,new(2131,0,raw)));
        Assert.Null(InvoiceNumberingRules.Validate(s,new(2131,0,"")));
        Assert.Equal(2131,s.Next);Assert.Equal("1010",s.Numbered[2].Number);
    }
    [Fact] public void OriginalNullValueAndManagementRevisionAreSeparateConcurrencyChecks()
    {
        var s=State();Assert.Throws<NumberingConflictException>(()=>InvoiceNumberingRules.Validate(s,new(null,0,"2132")));
        Assert.Throws<NumberingConflictException>(()=>InvoiceNumberingRules.Validate(s,new(2131,1,"2132")));
        var disabled=s with{Next=null};Assert.Equal(2131,InvoiceNumberingRules.Validate(disabled,new(null,0,"2131")));
        Assert.Throws<NumberingConflictException>(()=>InvoiceNumberingRules.Validate(disabled,new(0,0,"2131")));
    }
    [Fact] public void AutomaticPreviewSkipsHistoricalReservationsWithoutConsumingThem()
    {
        var s=State() with{Historical=[new(2131),new(2132)]};var view=InvoiceNumberingRules.View(s);
        Assert.Equal(2133,view.AutomaticNumber);Assert.Equal(2131,s.Next);
        Assert.Null(InvoiceNumberingRules.View(s with{Next=null}).AutomaticNumber);
        Assert.Null(InvoiceNumberingRules.View(s with{Next=long.MaxValue}).AutomaticNumber);
        Assert.Null(InvoiceNumberingRules.View(s with{Next=2130}).AutomaticNumber);
    }
    [Fact] public async Task ConcurrentSettingsSavesCommitExactlyOneAndReplayDoesNotApplyTwice()
    {
        var memory=new Memory();var edit=new NumberingEdit(2131,0,"۲۱۳۲");var keys=new[]{Guid.NewGuid(),Guid.NewGuid()};
        var results=await Task.WhenAll(keys.Select(key=>Task.Run(()=>{try{return(key,Ok:true,Value:memory.Save(key,"staff",edit,DateTimeOffset.UtcNow));}catch(NumberingConflictException){return(key,Ok:false,Value:(NumberingView?)null);}})));
        var won=Assert.Single(results,r=>r.Ok);Assert.Single(results,r=>!r.Ok);Assert.Equal(2132,memory.Context.Next);Assert.Single(memory.Requests);Assert.Equal(1,memory.Audits);
        Assert.Equal(won.Value,memory.Save(won.key,"staff",edit,DateTimeOffset.UtcNow));Assert.Single(memory.Requests);
        Assert.Throws<NumberingRequestConflictException>(()=>memory.Save(won.key,"other",edit,DateTimeOffset.UtcNow));
        Assert.Throws<NumberingRequestConflictException>(()=>memory.Save(won.key,"staff",edit with{NextText="2132"},DateTimeOffset.UtcNow));
        var prior=memory.Context;memory.Fail=true;Assert.Throws<IOException>(()=>memory.Save(Guid.NewGuid(),"staff",new(2132,1,"2133"),DateTimeOffset.UtcNow));
        Assert.Equal(prior,memory.Context);Assert.Single(memory.Requests);Assert.Equal(1,memory.Audits);
    }
    [Fact] public void ExistingIssueEngineKeeps1010ReservedAndAllowsFreeManual1009WithoutReducing2131()
    {
        var session=new IssueSession();var app=new SandboxIssueApplication(session);
        Assert.Throws<DataValidationException>(()=>app.Preview(7,0,"staff"));Assert.Equal(0,session.Commits);
        session.Draft=session.Draft with{ProposedInvoiceNumber=1009};var result=app.Issue(Guid.NewGuid(),new(7,0,"1009"),"staff",DateTimeOffset.UtcNow);
        Assert.Equal("1009",result.InvoiceNumber);Assert.Equal(2131,session.Next);Assert.Equal(1320000,result.Totals.Final);Assert.Equal(1,session.Commits);
        session.Next=null;Assert.Throws<DataValidationException>(()=>app.Preview(7,0,"staff"));
    }
    [Theory] [InlineData(false,true,403)] [InlineData(true,false,503)]
    public async Task AuthAndDefaultOffGateRejectBeforeBodyOrStorage(bool allowed,bool writes,int status)
    {
        var store=new Memory();var response=await Call(store,allowed,writes,"{");Assert.Equal(status,response.Status);Assert.Equal(0,store.Calls);
    }
    [Fact] public async Task WebSaveUsesServerActorExactRawTextAndInt64Strings()
    {
        var store=new Memory();var edit=new NumberingEdit(2131,0,"۹۰۰۷۱۹۹۲۵۴۷۴۰۹۹۳");
        var response=await Call(store,true,true,JsonSerializer.Serialize(edit,SandboxDraftApi.WireJson));
        Assert.Equal(200,response.Status);Assert.Equal("HOST\\staff",store.Actor);Assert.Equal("۹۰۰۷۱۹۹۲۵۴۷۴۰۹۹۳",store.Last!.NextText);
        using var json=JsonDocument.Parse(response.Body);Assert.Equal("9007199254740993",json.RootElement.GetProperty("state").GetProperty("next").GetString());
        Assert.Equal(403,(await Call(new Memory(),true,true,"{}","https://foreign.invalid")).Status);
        Assert.Equal(400,(await Call(new Memory(),true,true,"{\"originalNext\":\"2131\",\"originalRevision\":\"0\",\"nextText\":\"2132\",\"actor\":\"forged\"}")).Status);
    }
    [Fact] public void SqlWhitespaceParserAndPermissionsMatchTheWpfContractWithoutTouchingInvoiceNumbers()
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!Directory.Exists(Path.Combine(root.FullName,"src","TandisInvoice.SqlServer")))root=root.Parent;
        Assert.NotNull(root);var sql=File.ReadAllText(Path.Combine(root!.FullName,"src","TandisInvoice.SqlServer","Migrations","015_InvoiceNumbering.sql"));
        var list=Regex.Matches(sql,@"@code NOT IN\(([^)]+)\)");Assert.Equal(2,list.Count);
        var whitespace=Enumerable.Range(0,65536).Where(n=>char.IsWhiteSpace((char)n)).ToArray();
        Assert.Equal(whitespace,list[0].Groups[1].Value.Split(',').Select(int.Parse));Assert.Equal(list[0].Value,list[1].Value);
        Assert.Contains("DATALENGTH(@text)/2",sql);Assert.Contains("@number>922337203685477580",sql);Assert.Contains("@digit>7",sql);
        Assert.Contains("@revision<>@OriginalRevision",sql);Assert.Contains("DATALENGTH(Payload)=DATALENGTH(@Payload)",sql);
        Assert.Contains("UPDATE dbo.CompanySettings SET NextInvoiceNumber=@Next WHERE Id=1",sql);
        foreach(var table in new[]{"Invoices","InvoiceItems","SandboxInvoiceNumbers","InvoiceStatusHistory","BankAccounts","Customers"})
            foreach(var verb in new[]{"UPDATE dbo.","DELETE dbo.","INSERT dbo."})Assert.DoesNotContain(verb+table,sql);
        Assert.Contains("EXEC dbo.AssertSandboxLifecycle",sql);Assert.Contains("ROLLBACK TRANSACTION",sql);Assert.DoesNotContain("CREATE OR ALTER",sql);
    }
    private static async Task<(int Status,string Body)> Call(Memory store,bool allowed,bool writes,string raw,string? origin=null)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();var c=new DefaultHttpContext{RequestServices=services,User=new(new ClaimsIdentity([new Claim(ClaimTypes.Name,"HOST\\staff")],"offline"))};
        c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);if(origin is not null)c.Request.Headers.Origin=origin;
        c.Request.Headers["Idempotency-Key"]=Guid.NewGuid().ToString("D");c.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(raw));using var body=new MemoryStream();c.Response.Body=body;
        var response=await SandboxNumberingApi.EditAsync(c,new Auth(allowed),store,writes,false);await response.ExecuteAsync(c);return(c.Response.StatusCode,Encoding.UTF8.GetString(body.ToArray()));
    }
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policy)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
    private sealed class Memory:ISandboxNumberingStore
    {
        public NumberingContext Context=State();public readonly Dictionary<Guid,(string Actor,string Payload,NumberingView Value)> Requests=[];
        public int Audits,Calls;public bool Fail;public string? Actor;public NumberingEdit? Last;private readonly object gate=new();
        public NumberingView Read()=>InvoiceNumberingRules.View(Context);
        public NumberingView Validate(NumberingEdit edit){Calls++;return InvoiceNumberingRules.View(Context with{Next=InvoiceNumberingRules.Validate(Context,edit)});}
        public NumberingView Save(Guid key,string actor,NumberingEdit edit,DateTimeOffset at)
        {
            lock(gate){Calls++;Actor=actor;Last=edit;var raw=DraftStorageJson.Encode(edit);
                if(Requests.TryGetValue(key,out var old)){if(old.Actor!=actor||old.Payload!=raw)throw new NumberingRequestConflictException();return old.Value;}
                var next=InvoiceNumberingRules.Validate(Context,edit);var prior=Context;var count=Audits;
                try{Context=Context with{Next=next,Revision=Context.Revision+1};Audits++;if(Fail)throw new IOException("synthetic commit failure");var view=Read();Requests.Add(key,(actor,raw,view));return view;}
                catch{Context=prior;Audits=count;throw;}}
        }
    }
    private sealed class IssueSession:ISandboxIssueStorage,ISandboxIssueSession
    {
        public InvoiceDocument Draft=new(){Id=7,Revision=0,Status=InvoiceStatus.Draft,ProposedInvoiceNumber=1010,CompanySnapshotJson="{}",TaxBasisPoints=1000,
            Customer=new(){CustomerId=1,Name="DEMO"},Items=[new(){ProductId=2,ProductName="DEMO",Unit="عدد",QuantityMicros=1000000,UnitPriceRials=1200000}]};
        public long? Next=2131;public int Commits;public T Atomic<T>(Func<ISandboxIssueSession,T> action)=>action(this);
        public InvoiceDocument? Replay(Guid key,string actor,string request)=>null;public InvoiceDocument? Read(long id)=>Draft;
        public SandboxIssueContext Context(long customerId,long? bankId)=>new(Next,true,"{\"CompanyName\":\"DEMO\"}",null,[new(3,"2129"),new(4,"2130"),new(6,"1010")],[]);
        public void Commit(Guid key,string actor,string request,InvoiceDocument before,InvoiceDocument issued,long? oldNext,long? next,DateTimeOffset at){Commits++;Next=next;}
    }
}
