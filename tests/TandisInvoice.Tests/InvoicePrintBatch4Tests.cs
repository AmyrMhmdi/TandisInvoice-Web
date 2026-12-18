using System.Globalization;
using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.App.ViewModels;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class InvoicePrintBatch4Tests
{
    private static InvoiceDocument Document()=>new(){Id=long.MaxValue,Revision=9007199254740993,InvoiceNumber="001010",Status=InvoiceStatus.Issued,Date=new(2026,11,16),TaxBasisPoints=1000,
        Customer=new(){Name="خریدار اصلی",NationalIdentifier="0012345678",County="شهرستان قدیمی",EconomicNumber="000099"},
        CompanySnapshotJson=JsonSerializer.Serialize(new CompanySettings{CompanyName="شرکت خانهٔ اصلی",BankName="نمونه",IBAN="IR000000000000000000000001",CardNumber="0000123456789012",BankInformation="اطلاعات اصلی"}),
        Items=[new(){ProductName="شرح اصلی",ProductCode="۰۰۱",Unit="عدد",QuantityMicros=1234567,UnitPriceRials=1000000,DiscountRials=34567,StoredAmounts=new(1234567,34567,1200000,120000,1320000)}],Totals=new(1234567,34567,1200000,120000,1320000)};
    private static HistoricalSummaryRow Row()=>new(){ExcelRow=8,HistoricalSummaryId=2,Cells=["1405","سوم","1010","خریدار خلاصه","اعلام نشده","009","شرح خلاصه","1405/08/25","1200000","120000","1320000","0.1"],Year=1405,Period=3,Number=1010,Net=1200000,Tax=120000,Total=1320000,Rate=.1m,Source=SummaryRecordSource.Historical,Status="اعلام نشده"};
    private static HistoricalDetailSnapshot Detail()
    {
        var cells=new Dictionary<string,string>{{"C5","فروشندهٔ اصلی"},{"J5","شناسهٔ مبهم 001"},{"C6","استان اصلی"},{"N6","شهر اصلی"},{"C7","نشانی اصلی"},{"C9","خریدار داخل برگه"},{"J9","متن اقتصادی اصلی"},{"G10","شهرستان قدیمی"},{"N2","1010"},{"N3","1405/08/25"},{"P16","0.1"},{"J17","1,234,567"},{"K17","34,567"},{"L17","1,200,000"},{"M17","120,000"},{"N17","1,320,000"},{"J18","توضیحات: متن اصلی"},{"A20","اطلاعات پرداخت اصلی IR000000000000000000000001"}};
        return new("1010",1010,8,17,cells,[new(16,new Dictionary<string,string>{{"A","۱"},{"B","۰۰۱"},{"C","شرح داخل برگه"},{"F","۱٫۲۳۴۵۶۷"},{"H","عدد"},{"I","1000000"},{"J","1234567"},{"K","34567"},{"L","1200000"},{"M","120000"},{"N","1320000"}})],[]);
    }
    [Fact] public void ApplicationPrintMatchesFinalWpfFrozenFieldsPaymentAndElevenColumns()
    {
        var d=Document();var before=DraftStorageJson.Encode(d);var wpf=InvoiceDetailPresentation.FromDocument(d);var sheet=InvoicePrintProjection.Create(d);
        Assert.Equal(wpf.BankPaymentInstruction,sheet.BankText);Assert.Equal(wpf.AmountWords,sheet.AmountWords);
        Assert.Equal("جمع مالیات و عوارض ۱۰٪",sheet.TaxCaption);Assert.Equal("(9×10%)",sheet.TaxFormula);
        Assert.Equal(new[]{"1","۰۰۱","شرح اصلی","1.234567","عدد","1,000,000","1,234,567","34,567","1,200,000","120,000","1,320,000"},Assert.Single(sheet.Rows));
        Assert.Equal(wpf.Totals.Select(t=>t.Value.Replace(" ریال","",StringComparison.Ordinal)),sheet.Totals);
        Assert.Equal("9223372036854775807",sheet.Id);Assert.Equal("001010",sheet.Number);Assert.Equal(before,DraftStorageJson.Encode(d));
        Assert.Equal("شهرستان قدیمی",sheet.Buyer["شهرستان (تاریخی)"]);Assert.Equal("000099",sheet.Buyer["شماره اقتصادی"]);
    }
    [Fact] public void TokenTracksCancellationRevisionAndFrozenBankDataWithoutCurrentMasterReads()
    {
        var d=Document();var first=InvoicePrintProjection.Create(d);Assert.Equal(first.Token,InvoicePrintProjection.Create(d).Token);
        Assert.NotEqual(first.Token,InvoicePrintProjection.Create(d with{Status=InvoiceStatus.Cancelled}).Token);
        Assert.NotEqual(first.Token,InvoicePrintProjection.Create(d with{Revision=d.Revision+1}).Token);
        var changed=d with{CompanySnapshotJson=d.CompanySnapshotJson.Replace("0000123456789012","0000123456789013",StringComparison.Ordinal)};
        Assert.NotEqual(first.Token,InvoicePrintProjection.Create(changed).Token);Assert.Contains("0000123456789012",first.BankText);Assert.Contains("خانهٔ",first.BankText);
    }
    [Fact] public void MissingFinalizedRowAmountsStayUnknownRatherThanRecalculatingFrozenInvoice()
    {
        var d=Document();d.Items=[d.Items[0] with{StoredAmounts=null}];var before=DraftStorageJson.Encode(d);var sheet=InvoicePrintProjection.Create(d);
        Assert.Equal("",sheet.Rows[0][6]);Assert.Equal("",sheet.Rows[0][8]);Assert.Equal("1,320,000",sheet.Totals[4]);Assert.Contains("مبالغ ردیف",sheet.Caution);Assert.Equal(before,DraftStorageJson.Encode(d));
    }
    [Fact] public void IncompleteDraftAndUnreadableSellerDoNotInventAmountsOrCurrentSeller()
    {
        var d=Document() with{Status=InvoiceStatus.Draft,CompanySnapshotJson="broken"};d.Items=[d.Items[0] with{ProductName="",Unit="",StoredAmounts=null}];
        var sheet=InvoicePrintProjection.Create(d);Assert.Empty(sheet.Seller);Assert.Contains("قابل خواندن نیست",sheet.Caution);Assert.Equal("",sheet.Rows[0][10]);Assert.Equal("1,320,000",sheet.Totals[4]);
    }
    [Fact] public void HistoricalOriginalCellsMapExactlyWithoutAmbiguousIdentifierInference()
    {
        var row=Row();var detail=Detail();var before=DraftStorageJson.Encode(new{row,detail});var sheet=InvoicePrintProjection.Historical(row,detail);
        var source=new HistoricalDetailPreview("","",[detail.ToDetail()],[],FromStorage:true);var wpf=InvoiceDetailPresentation.FromExtraction(row,HistoricalSummaryReader.ExpectedHeaders,detail.ToDetail(),source);
        Assert.Equal(wpf.AmountWords,sheet.AmountWords);Assert.Equal(wpf.Banking,sheet.BankText);Assert.Equal("HistoricalDetail",sheet.DocumentKind);Assert.False(sheet.FirstPageTargets);Assert.True(sheet.FitAmountWords);
        Assert.Equal("Historical",sheet.Status);Assert.Equal("خریدار داخل برگه",sheet.Buyer["نام خریدار"]);Assert.Equal("",sheet.Buyer["شناسه ملی / کد ملی"]);Assert.Equal("متن اقتصادی اصلی",sheet.Buyer["شناسه اصلی (تاریخی)"]);
        Assert.Equal("",sheet.Seller["NationalIdentifier"]);Assert.Equal("شناسهٔ مبهم 001",sheet.Seller["HistoricalIdentifier"]);
        Assert.Equal(new[]{"۱","۰۰۱","شرح داخل برگه","1.234567","عدد","1,000,000","1,234,567","34,567","1,200,000","120,000","1,320,000"},sheet.Rows[0]);
        Assert.Equal("یک میلیون و سیصد و بیست هزار ریال",sheet.AmountWords);Assert.Equal(before,DraftStorageJson.Encode(new{row,detail}));
    }
    [Fact] public void HistoricalSummaryPrintLeavesUnknownGrossDiscountSellerAndPaymentBlank()
    {
        var sheet=InvoicePrintProjection.Historical(Row(),null);Assert.Empty(sheet.Rows);Assert.Equal(new[]{"","","1,200,000","120,000","1,320,000"},sheet.Totals);
        Assert.Equal("",sheet.Seller["CompanyName"]);Assert.Null(sheet.SaleType);Assert.Equal("",sheet.AmountWords);Assert.Contains("فقط خلاصه",sheet.Caution);Assert.Equal("historical:2",sheet.Id);
    }
    [Fact] public void CancelledAndConflictingHistoryRetainsItsValuesAndNeverBecomesAValidSale()
    {
        var row=Row();row.Status="باطل شده";row.IsDuplicate=true;var sheet=InvoicePrintProjection.Historical(row,Detail());
        Assert.Equal("Cancelled",sheet.Status);Assert.Contains("تعارض",sheet.Caution);Assert.Equal("1,320,000",sheet.Totals[4]);Assert.Equal("1010",sheet.Number);
    }
    [Fact] public void HistoricalFractionalCachedValuesKeepPrecisionAndWordsRequireMatchingIntegerTotal()
    {
        var detail=Detail();var cells=detail.Items[0].Cells.ToDictionary(p=>p.Key,p=>p.Value);cells["I"]="۱٬۲۳۴٫۵۰۰۰۰۱";cells["F"]="1.23456789";
        detail=detail with{Items=[new(16,cells)]};var row=Row();row.Total=1;var sheet=InvoicePrintProjection.Historical(row,detail);
        Assert.Equal("1,234.500001",sheet.Rows[0][5]);Assert.Equal("1.23456789",sheet.Rows[0][3]);Assert.Equal("",sheet.AmountWords);Assert.Equal("1,320,000",sheet.Totals[4]);
    }
    [Fact] public async Task HistoricalPrintGetChecksHashAndAuthorizationWithoutWritesOrBackupPrerequisite()
    {
        var row=Row();var history=new ExcelHistoricalRow(2,1,8,"1010","fp",1405,3,"1010",row.Cells[3],row.Status,"009","شرح",row.Cells[7],1200000,120000,1320000,"0.1",JsonSerializer.Serialize(row.Cells));
        var json=DraftStorageJson.Encode(Detail());var detail=new ExcelHistoricalDetail(2,"sha","1010",1,json,InvoiceLifecycleRules.Hash(json),"date","actor","host","old-path","old-manifest");
        var state=new ExcelPersistentState(new(0,null,null,null),[],[history],[detail],[],[],null);var memory=new Memory(state);
        Assert.Equal(403,(await Read(memory,false)).Status);Assert.Equal(0,memory.Reads);
        var result=await Read(memory,true);Assert.Equal(200,result.Status);Assert.Contains("historical:2",result.Body);Assert.Equal(1,memory.Reads);
        var corrupt=new Memory(state with{Details=[detail with{PayloadSha256=new string('0',64)}]});Assert.Equal(503,(await Read(corrupt,true)).Status);
    }
    private static InvoicePersistenceDocument Persisted(InvoiceDocument d)=>new(d,new(d.Id,"issued","actor","created","updated","IRR"),d.Items.Select((_,i)=>new InvoiceItemHistoricalMetadata(d.Id,i+1,"created","updated")).ToArray());
    private static InvoiceLifecycleArchive ArchiveEntry(InvoiceDocument d)
    {
        var before=DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(Persisted(d)));var after=DraftStorageJson.Encode(InvoicePersistenceMapper.ToRows(Persisted(d with{Status=InvoiceStatus.Cancelled,Revision=d.Revision+1})));
        return new("Cancel","actor","علت ثبت‌شده","at",before,after,InvoiceLifecycleRules.Hash(before),InvoiceLifecycleRules.Hash(after),null,null,"Issued","Cancelled");
    }
    [Fact] public void ArchiveProjectionVerifiesBothHashesAndSourceBeforeShowingObsoleteFrozenValues()
    {
        var d=Document();var entry=ArchiveEntry(d);var sheet=InvoicePrintProjection.Archive(d.Id,0,entry);
        Assert.Equal("Archived",sheet.Status);Assert.Equal("Archive",sheet.DocumentKind);Assert.Equal("archive:9223372036854775807:0",sheet.Id);Assert.Equal("001010",sheet.Number);Assert.Equal("1,320,000",sheet.Totals[4]);
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Archive(d.Id,0,entry with{BeforeHash="bad"}));
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Archive(d.Id,0,entry with{AfterHash="bad"}));
        Assert.Throws<DataValidationException>(()=>InvoicePrintProjection.Archive(d.Id-1,0,entry));
    }
    [Fact] public async Task ArchivePrintApiUsesOnlyVerifiedReadHistoryAndNeedsNoCorrectionBackupOrWrite()
    {
        var d=Document();var repo=new ArchiveReader(Persisted(d),ArchiveEntry(d));
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();using var body=new MemoryStream();
        var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"))};c.Response.Body=body;
        var denied=await SandboxInvoiceLifecycleApi.ArchivePrintAsync(d.Id,0,c,new Auth(false),repo);await denied.ExecuteAsync(c);Assert.Equal(403,c.Response.StatusCode);Assert.Equal(0,repo.Reads);
        var result=await SandboxInvoiceLifecycleApi.ArchivePrintAsync(d.Id,0,c,new Auth(true),repo);c.Response.StatusCode=200;await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);Assert.Equal(1,repo.Reads);using var json=JsonDocument.Parse(body.ToArray());Assert.Equal("Archived",json.RootElement.GetProperty("status").GetString());
    }
    private sealed class ArchiveReader(InvoicePersistenceDocument document,InvoiceLifecycleArchive entry):IInvoiceLifecycleRepository,IInvoiceLifecycleTransaction
    {
        public int Reads;public bool Available=>true;public string Blocker=>"";public T Atomic<T>(Func<IInvoiceLifecycleTransaction,T> f)=>f(this);
        public InvoicePersistenceDocument? Read(long id)=>id==document.Document.Id?document:null;
        public IReadOnlyList<InvoiceLifecycleArchive> History(long id){Reads++;return [entry];}
        public InvoicePersistenceDocument? Replay(Guid key,string actor,string payload)=>throw new Exception("Unexpected write/replay.");
        public CorrectionEligibility Eligibility(long id,DateOnly today)=>throw new Exception("No correction prerequisite needed for readonly archive.");
        public void VerifyArchive(long id)=>throw new Exception("History must not be read twice.");public long AllocateDocumentId()=>throw new Exception("Unexpected allocation.");
        public void Commit(Guid key,string actor,string payload,InvoiceLifecycleCommit commit)=>throw new Exception("Unexpected write.");
    }
    private static async Task<(int Status,string Body)> Read(Memory memory,bool allowed)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();using var body=new MemoryStream();
        var c=new DefaultHttpContext{RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"))};c.Response.Body=body;
        var result=await SandboxExcelPersistenceApi.HistoricalPrintAsync(2,c,new Auth(allowed),new ExcelPersistenceApplication(memory,new UnavailableExcelBackup()));await result.ExecuteAsync(c);
        return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(body.ToArray()));
    }
    private sealed class Memory(ExcelPersistentState state):IExcelPersistence,IExcelTransaction
    {
        public int Reads;public T Atomic<T>(Func<IExcelTransaction,T> f)=>f(this);public ExcelPersistentState Read(bool digest=false){Reads++;return state;}
        public ExcelOutcome? Replay(Guid key,string actor,string payload)=>throw new Exception("Unexpected replay/write.");
        public ExcelOutcome Commit(Guid key,string actor,string payload,ExcelMutation mutation,DateTimeOffset at)=>throw new Exception("Unexpected write.");
    }
    private sealed class Auth(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());
    }
}
