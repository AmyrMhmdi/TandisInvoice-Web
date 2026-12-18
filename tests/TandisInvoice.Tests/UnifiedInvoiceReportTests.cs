using System.IO;
using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Api.Application;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class UnifiedInvoiceReportTests
{
    [Fact] public void MultiValueColumnsUseOrWithinAndAcrossWithIdenticalTotalsAndExport()
    {
        var a=WebExcelWorkflowTests.Document(801,"7801");a.Customer.Name="الف";a.Description="طرح اول";
        var b=DraftSaveApplication.Detach(a);b.Id=802;b.InvoiceNumber="7802";b.Customer.Name="ب";b.Description="طرح دوم";
        var c=DraftSaveApplication.Detach(a);c.Id=803;c.InvoiceNumber="7803";c.Customer.Name="ج";
        var snapshot=UnifiedInvoiceReport.Create([a,b,c],State());
        var query=new ReportQuery(Filters:[new(3,Values:["الف","ب"]),new(6,Values:["طرح اول"])]);
        var rows=UnifiedInvoiceReport.Filter(snapshot,query);Assert.Equal("Application:801",Assert.Single(rows).Key);
        Assert.Equal(a.Totals.Final,UnifiedInvoiceReport.ValidTotal(rows));
        Assert.Single(UnifiedInvoiceReport.Export(snapshot,query,snapshot.Token,null).Rows);
        Assert.Equal(2,UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(3,Values:["الف","ب"])] )).Count);
        Assert.Empty(UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(3,Values:[])])));
        Assert.Equal(3,UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(3,Values:null)])).Count);
        Assert.Throws<DataValidationException>(()=>UnifiedInvoiceReport.Filter(snapshot,new(Filters:[new(3,Values:[null!])])));
    }
    [Fact] public void ReportsLifecycleCombinesSnapshotBuyerJalaliDatesAndStatusWithoutChangingHistory()
    {
        var issued=WebExcelWorkflowTests.Document(101,"7101");issued.Customer.Name="علی کریمی";issued.Date=InvoiceDates.ParsePersian("1405/08/25");
        var cancelled=DraftSaveApplication.Detach(issued);cancelled.Id=102;cancelled.InvoiceNumber="7102";cancelled.Status=InvoiceStatus.Cancelled;
        var draft=DraftSaveApplication.Detach(issued);draft.Id=103;draft.Status=InvoiceStatus.Draft;draft.InvoiceNumber=null;
        var state=State(History(104,"7104"));var before=DraftStorageJson.Encode(new{issued,cancelled,draft,state});
        var snapshot=UnifiedInvoiceReport.Create([issued,cancelled,draft],state);
        var query=new ReportQuery(Lifecycle:"Issued",Filters:[new(3,Text:"علي كريمي"),new(7,From:"۱۴۰۵/۰۸/۲۵",To:"1405/08/25")]);
        Assert.Equal("Application:101",Assert.Single(UnifiedInvoiceReport.Filter(snapshot,query)).Key);
        var cancelledRows=UnifiedInvoiceReport.Filter(snapshot,query with{Lifecycle="Cancelled"});
        Assert.Equal("Application:102",Assert.Single(cancelledRows).Key);Assert.Equal(0m,UnifiedInvoiceReport.ValidTotal(cancelledRows));
        Assert.Equal(3,UnifiedInvoiceReport.Filter(snapshot,new()).Count);
        Assert.Empty(UnifiedInvoiceReport.Filter(snapshot,query with{Source="Historical"}));
        Assert.Equal(before,DraftStorageJson.Encode(new{issued,cancelled,draft,state}));
    }
    [Theory][InlineData("Draft")][InlineData("Unknown")][InlineData(null)]
    public void ReportsLifecycleRejectsUnsupportedStatusBeforeStorage(string? status)
    {
        Assert.Throws<DataValidationException>(()=>UnifiedInvoiceReport.Filter(new([],""),new(Lifecycle:status!)));
    }
    private static ExcelPersistentState State(params ExcelHistoricalRow[] history)=>new(new(0,null,null,null),[],history,[],[],[],null);
    private static ExcelHistoricalRow History(long id=2,string number="۱۰۱۰",string buyer="خریدار تاریخی")
    {
        string[] cells=["1405","سوم",number,buyer,"اعلام نشده","009","شرح قدیمی","1405/08/25","1000000","100000","1100000","0.1"];
        return new(id,1,8,PersianInput.NormalizeDigits(number),"retained",1405,3,number,buyer,"اعلام نشده","009","شرح قدیمی","1405/08/25",1000000,100000,1100000,"0.1",JsonSerializer.Serialize(cells));
    }
    [Fact] public void UnifiedIdentitiesQuarantineHiddenCanonicalDuplicatesAndKeepCancelledHistory()
    {
        var a=WebExcelWorkflowTests.Document();var b=WebExcelWorkflowTests.Document(3,"1011");var cancelled=WebExcelWorkflowTests.Document(4,"1012");cancelled.Status=InvoiceStatus.Cancelled;
        var state=State(History());var before=DraftStorageJson.Encode(new{state,a,b,cancelled});
        var s=UnifiedInvoiceReport.Create([a,b,cancelled],state);Assert.Equal(4,s.Entries.Count);
        Assert.Equal(2,s.Entries.Count(e=>e.Row.IsDuplicate));Assert.Equal(1100000m,UnifiedInvoiceReport.ValidTotal(s.Entries));
        var filtered=UnifiedInvoiceReport.Filter(s,new(Source:"Application"));Assert.Equal(3,filtered.Count);Assert.Equal(1100000m,UnifiedInvoiceReport.ValidTotal(filtered));
        Assert.Contains(filtered,e=>e.Row.Cancelled&&e.Row.Number==1012);Assert.Equal(before,DraftStorageJson.Encode(new{state,a,b,cancelled}));
    }
    [Theory]
    [InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)][InlineData(5)]
    [InlineData(6)][InlineData(7)][InlineData(8)][InlineData(9)][InlineData(10)][InlineData(11)]
    public void EveryColumnMatchesActualFinalWpfPredicate(int column)
    {
        var rows=UnifiedInvoiceReport.Create([WebExcelWorkflowTests.Document()],State(History(2,"1011"))).Entries.Select(e=>e.Row).ToArray();
        var kind=ReportColumnPredicate.Kind(column);
        var spec=new ReportColumn(column,Text:kind=="text"?"قديمی":"",Exact:kind=="exact"?(column==0?"۱۴۰۵":column==1?"سوم":""):null,
            From:kind=="date"?"۱۴۰۵/۰۸/۲۵":kind=="number"?(column==11?"۹٫۵":column==2?"۱٬۰۱۰":"100000"):"",
            To:kind=="date"?"1405/08/26":kind=="number"?(column==11?"10":column==2?"1011":"1,100,000"):"");
        var wpf=new SummaryColumnFilter(column);wpf.Apply(spec.Text,spec.Exact,spec.From,spec.To);
        var web=new ReportColumnPredicate(spec);
        Assert.Equal(rows.Select(wpf.Matches),rows.Select(web.Matches));
    }
    [Theory][InlineData(2,"1,2","")][InlineData(8,"20","10")][InlineData(11,"10%","")][InlineData(7,"1405/13/01","")]
    public void InvalidBoundsRejectLikeWpfWithoutReplacingPriorFilter(int column,string from,string to)
    {
        var original=new SummaryColumnFilter(column);original.Apply();
        Assert.Throws<DataValidationException>(()=>original.Apply(from:from,to:to));
        Assert.False(original.IsActive);Assert.Throws<DataValidationException>(()=>new ReportColumnPredicate(new(column,From:from,To:to)));
    }
    [Fact] public void PagingDoesNotTruncateGlobalTotalsOrFilteredSortedExport()
    {
        var documents=Enumerable.Range(0,135).Select(i=>WebExcelWorkflowTests.Document(i+1,(1000+i).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var s=UnifiedInvoiceReport.Create(documents,State());var q=new ReportQuery(Page:2,PageSize:25);
        Assert.Equal(135,UnifiedInvoiceReport.Filter(s,q).Count);Assert.Equal(148500000m,UnifiedInvoiceReport.ValidTotal(UnifiedInvoiceReport.Filter(s,q)));
        var exported=UnifiedInvoiceReport.Export(s,q,s.Token,null);Assert.Equal(135,exported.Rows.Count);
        var file=WebExcelWorkflows.ExportSnapshot(exported,[2,3,10]);
        using var bytes=new MemoryStream(file.Bytes);using var zip=new ZipArchive(bytes,ZipArchiveMode.Read);using var sheet=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();var xml=XDocument.Load(sheet);
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        string Cell(string address)=>xml.Descendants(ns+"c").Single(c=>(string?)c.Attribute("r")==address).Element(ns+"v")!.Value;
        Assert.Equal("1000",Cell("A5"));Assert.Equal("1134",Cell("A139"));Assert.Equal("1100000",Cell("C139"));
    }
    [Fact] public void ExactEmptyIsDifferentFromNoFilterAndLargeMoneyNeverBecomesDouble()
    {
        const long large=9007199254740993;
        var d=WebExcelWorkflowTests.Document(large,"9");d.TaxBasisPoints=0;d.Items=[d.Items[0] with{QuantityMicros=1000000,UnitPriceRials=long.MaxValue,DiscountRials=0,StoredAmounts=new(long.MaxValue,0,long.MaxValue,0,long.MaxValue)}];d.Totals=new(long.MaxValue,0,long.MaxValue,0,long.MaxValue);
        var e=DraftSaveApplication.Detach(d);e.Id=large+1;e.InvoiceNumber="10";
        var s=UnifiedInvoiceReport.Create([d,e],State());
        Assert.Equal(2m*long.MaxValue,UnifiedInvoiceReport.ValidTotal(s.Entries));
        Assert.Equal("9",UnifiedInvoiceReport.Filter(s,new())[0].Row.Cells[2]);
        Assert.Equal(2,UnifiedInvoiceReport.Filter(s,new(Filters:[new(4,Exact:"")])).Count);
        Assert.Empty(UnifiedInvoiceReport.Filter(s,new(Filters:[new(4,Exact:"اعلام شده")])));
    }
    [Fact] public void ChangedRevisionOrTaxStatusInvalidatesExportAndSelectionCannotEscapeFilters()
    {
        var d=WebExcelWorkflowTests.Document();var s=UnifiedInvoiceReport.Create([d],State());
        var before=DraftStorageJson.Encode(d);Assert.Single(UnifiedInvoiceReport.Export(s,new(),s.Token,["Application:1"]).Rows);
        Assert.Throws<DataValidationException>(()=>UnifiedInvoiceReport.Export(s,new(Source:"Historical"),s.Token,["Application:1"]));
        Assert.Throws<DataValidationException>(()=>UnifiedInvoiceReport.Export(s,new(),s.Token,["Application:1","Application:1"]));
        d.Revision++;var fresh=UnifiedInvoiceReport.Create([d],State());Assert.Throws<InvoiceLifecycleConflictException>(()=>UnifiedInvoiceReport.Export(fresh,new(),s.Token,null));
        d.Revision--;Assert.Equal(before,DraftStorageJson.Encode(d));
        var status=State() with{Reporting=[new("Application",d.Id,"اعلام شده",1,1)]};
        Assert.NotEqual(s.Token,UnifiedInvoiceReport.Create([d],status).Token);
    }
    [Fact] public void InvalidStoredMoneyIsVisibleButExcludedWithoutSilentRepair()
    {
        var d=WebExcelWorkflowTests.Document();d.Totals=InvoiceTotals.Zero;var before=DraftStorageJson.Encode(d);
        var s=UnifiedInvoiceReport.Create([d],State());var e=Assert.Single(UnifiedInvoiceReport.Filter(s,new(OnlyProblems:true)));
        Assert.False(e.Row.Accepted);Assert.NotEmpty(e.Row.Problem);Assert.Equal(0m,UnifiedInvoiceReport.ValidTotal(s.Entries));Assert.Equal(before,DraftStorageJson.Encode(d));
    }
    [Fact] public async Task AuthenticatedReadOnlyApiReturnsWholeFilterTotalsAndInt64Strings()
    {
        var d=WebExcelWorkflowTests.Document(9007199254740993);var source=new Source(UnifiedInvoiceReport.Create([d],State()));
        var result=await Invoke(source,new ReportQuery(),true);Assert.Equal(200,result.Status);
        using var json=JsonDocument.Parse(result.Body);var root=json.RootElement;
        Assert.True(root.GetProperty("readOnly").GetBoolean());Assert.Equal("1100000",root.GetProperty("validTotal").GetString());
        Assert.Equal("9007199254740993",root.GetProperty("rows")[0].GetProperty("invoiceId").GetString());Assert.Equal("1",root.GetProperty("matched").GetString());
        Assert.Equal("10%",root.GetProperty("rows")[0].GetProperty("values")[11].GetString());
    }
    [Fact] public async Task AnonymousAndInvalidQueryNeverReadStorage()
    {
        var source=new Source(new([],new string('A',64)));
        Assert.Equal(403,(await Invoke(source,new ReportQuery(),false)).Status);
        Assert.Equal(400,(await Invoke(source,new ReportQuery(Filters:[new(2,From:"bad")]),true)).Status);Assert.Equal(0,source.Calls);
    }
    [Fact] public async Task ExportEndpointRejectsStaleSnapshotInsteadOfSilentlyExportingNewRows()
    {
        var snapshot=UnifiedInvoiceReport.Create([WebExcelWorkflowTests.Document()],State());var source=new Source(snapshot);
        var result=await Invoke(source,new ReportExportRequest(new(),new string('0',64),[2,10]),true,true);
        Assert.Equal(409,result.Status);Assert.Contains("دوباره",result.Body);
    }
    [Fact] public void TaxBatchHasExplicitBoundAboveOldTwoHundredWithoutWeakeningIdentityChecks()
    {
        WebExcelWorkflows.Selection(Enumerable.Range(1,201).Select(i=>new ExcelSelection(i,0)).ToArray());
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Selection(Enumerable.Range(1,2001).Select(i=>new ExcelSelection(i,0)).ToArray()));
        Assert.Throws<DataValidationException>(()=>WebExcelWorkflows.Selection([new(1,0),new(1,0)]));
    }
    [Fact] public async Task CorruptUnselectedInvoiceDoesNotBlankTaxListOrBecomeExportable()
    {
        var good=WebExcelWorkflowTests.Document(1,"1010");var bad=WebExcelWorkflowTests.Document(2,"1011");bad.Totals=InvoiceTotals.Zero;
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();using var body=new MemoryStream();
        var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"))};c.Response.Body=body;
        var result=await SandboxExcelApi.ListAsync(c,new Auth(true),new HeaderReader([bad,good]),new Documents([bad,good]));await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);using var json=JsonDocument.Parse(body.ToArray());var rows=json.RootElement.GetProperty("items");
        Assert.Equal(2,rows.GetArrayLength());Assert.False(rows[0].GetProperty("accepted").GetBoolean());Assert.False(rows[0].GetProperty("canTaxExport").GetBoolean());
        Assert.True(rows[1].GetProperty("canTaxExport").GetBoolean());Assert.Equal("0",rows[0].GetProperty("summaryValues")[10].GetString());
    }
    private static async Task<(int Status,string Body)> Invoke(Source source,object q,bool allowed,bool export=false)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();using var body=new MemoryStream();
        var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(allowed?new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"):new ClaimsIdentity())};
        c.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(q,SandboxDraftApi.WireJson));c.Response.Body=body;
        var result=await UnifiedInvoiceReportApi.Handle(c,new Auth(allowed),source,export);await result.ExecuteAsync(c);
        return (c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
    private sealed class Source(UnifiedReportSnapshot snapshot):IUnifiedInvoiceReportSource{public int Calls;public T Read<T>(Func<UnifiedReportSnapshot,T> f){Calls++;return f(snapshot);}}
    private sealed class HeaderReader(InvoiceDocument[] docs):ISandboxInvoiceSummaryReader
    {public IReadOnlyList<InvoiceSummaryRow> Read(InvoiceSummaryQuery q)=>docs.Select(d=>new InvoiceSummaryRow(d.Id,d.InvoiceNumber,d.Status,d.Revision,d.Date,d.Customer,d.Totals)).ToArray();}
    private sealed class Documents(InvoiceDocument[] docs):IWebExcelSource
    {public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action)=>action(new(selected.Select(s=>docs.Single(d=>d.Id==s.Id&&d.Revision==s.Revision)).ToArray(),new Dictionary<long,string>()));}
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
}
