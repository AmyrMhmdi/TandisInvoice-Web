using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Core.Invoicing;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class InvoiceWorkflowCompletionTests
{
    [Fact]
    public void NewDocumentCapturesCurrentCompanyTaxDateAndDefaultWithoutMutatingMasters()
    {
        var company = new CompanySettings { CompanyName="شرکت جدید",DefaultTaxBasisPoints=925,NextInvoiceNumber=long.MaxValue,BankName="بانک قدیمی" };
        var banks = new[] { new CompanyBankAccount { Id=3,BankName="ب",IsDefault=false },new CompanyBankAccount {Id=long.MaxValue,BankName="الف",IsDefault=true,Revision=17} };
        var result=SandboxInvoiceEditorApi.Project(company,banks,new DateOnly(2026,11,16));
        Assert.Equal(925,result.TaxBasisPoints);
        Assert.Equal("1405/08/25",result.DateText);
        Assert.Equal(long.MaxValue,result.DefaultBankId);
        Assert.Equal(long.MaxValue,result.NextInvoiceNumber);
        Assert.Equal(long.MaxValue,result.Banks[0].Id);
        Assert.Equal(company,JsonSerializer.Deserialize<CompanySettings>(result.CompanySnapshotJson));
        Assert.Equal(3,banks[0].Id);
        Assert.False(banks[0].IsDefault);
    }

    [Fact]
    public void EmptyBankListAndLegacyBlankCompanyDoNotInventDataOrSelectLegacyTextAsBank()
    {
        var company=new CompanySettings {CompanyName="",DefaultTaxBasisPoints=0,BankName="legacy text",NextInvoiceNumber=null};
        var result=SandboxInvoiceEditorApi.Project(company,[],new DateOnly(2026,11,16));
        Assert.Null(result.DefaultBankId);Assert.Null(result.NextInvoiceNumber);Assert.Empty(result.Banks);
        Assert.Equal(0,result.TaxBasisPoints);
        Assert.Equal("",JsonSerializer.Deserialize<CompanySettings>(result.CompanySnapshotJson)!.CompanyName);
        Assert.Contains("legacy text",result.CompanySnapshotJson);
    }

    [Fact]
    public async Task AuthorizationPrecedesAllInitializationReads()
    {
        var company=new CompanyReader(()=>throw new Exception("Must not read"));
        var banks=new BankReader(()=>throw new Exception("Must not read"));
        var result=await Read(false,company,banks);
        Assert.Equal(403,result.Status);Assert.Equal(0,company.Calls);Assert.Equal(0,banks.Calls);
    }

    [Fact]
    public async Task StartWireKeepsInt64StringsAndDoesNotAllocateOrPersist()
    {
        var result=await Read(true,new CompanyReader(()=>new(){CompanyName="شرکت",DefaultTaxBasisPoints=0,NextInvoiceNumber=long.MaxValue}),
            new BankReader(()=>[new(){Id=long.MaxValue,Revision=long.MaxValue,IsDefault=true,BankName="بانک"}]));
        Assert.Equal(200,result.Status);
        using var json=JsonDocument.Parse(result.Body);var root=json.RootElement;
        Assert.Equal("0",root.GetProperty("taxBasisPoints").GetString());
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("defaultBankId").GetString());
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("nextInvoiceNumber").GetString());
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("banks")[0].GetProperty("revision").GetString());
        Assert.Equal("local-sql-sandbox",root.GetProperty("scope").GetString());
        Assert.DoesNotContain("DEMO",result.Body);
    }

    [Fact]
    public async Task InitializationFailureReturnsNoSyntheticFallbackOrInternalDetails()
    {
        var result=await Read(true,new CompanyReader(()=>throw new InvalidOperationException("internal secret")),new BankReader(()=>[]));
        Assert.Equal(503,result.Status);Assert.DoesNotContain("internal secret",result.Body);Assert.DoesNotContain("companySnapshotJson",result.Body);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CoreWordsDistinguishEmptyInvoiceFromLegitimateZeroPricedLine(bool hasLine)
    {
        var items=hasLine?new[]{new{clientRowId="1",name="نمونه",unit="عدد",quantityText="1",unitPriceText="0",discountText="0"}}:[];
        var result=await Calculate(new {requestId="fixed",taxBasisPoints=925,items});
        Assert.Equal(200,result.Status);
        using var json=JsonDocument.Parse(result.Body);var root=json.RootElement;
        Assert.Equal(hasLine?"صفر ریال":"",root.GetProperty("amountInWords").GetString());
        Assert.Equal("9.25",root.GetProperty("taxPercentText").GetString());
        Assert.Equal("0",root.GetProperty("totals").GetProperty("finalRials").GetString());
    }

    [Fact]
    public async Task CoreCalculationKeepsFixedGoldenAmountAndPersianWords()
    {
        var result=await Calculate(new {requestId="fixed",taxBasisPoints=1000,items=new[]{new{clientRowId="1",name="نمونه",unit="عدد",quantityText="1.2",unitPriceText="1000000",discountText="0"}}});
        using var json=JsonDocument.Parse(result.Body);var root=json.RootElement;
        Assert.Equal("1320000",root.GetProperty("totals").GetProperty("finalRials").GetString());
        Assert.Equal(PersianNumberWords.ToRials(1320000),root.GetProperty("amountInWords").GetString());
    }

    [Fact]
    public void SavedEditorMetadataUsesHistoricalTotalsAndDoesNotRefreshMasterSnapshots()
    {
        var document=new InvoiceDocument{Id=17,Status=InvoiceStatus.Issued,TaxBasisPoints=925,CompanySnapshotJson="{\"BankName\":\"قدیمی\"}",
            Items=[new(){ProductName="محفوظ",Unit="عدد",QuantityMicros=1000000,UnitPriceRials=0}],
            Totals=new(100,0,100,9,109)};
        var result=SandboxDraftApi.ToEditor(document);
        Assert.Same(document,result.Document);
        Assert.Equal(document.CompanySnapshotJson,result.Input.CompanySnapshotJson);
        Assert.Equal(PersianNumberWords.ToRials(109),result.AmountInWords);
        Assert.Equal("9.25",result.TaxPercentText);
    }

    [Fact]
    public void SalePriceReadGateAndInvalidBuyerNeverOpenConnections()
    {
        var calls=0;
        System.Data.Common.DbConnection Factory(){calls++;throw new Exception("No connection");}
        Assert.Throws<InvalidOperationException>(()=>new SandboxCustomerSalePriceReader(Factory).LastSalePrices(1));
        Assert.Empty(new SandboxCustomerSalePriceReader(Factory,true).LastSalePrices(0));
        Assert.Empty(new SandboxCustomerSalePriceReader(Factory,true).LastSalePrices(-1));
        Assert.Equal(0,calls);
    }

    [Fact]
    public void CancelledEditorPreservesCancellationAndReplacementEvidenceForReadOnlyDisplay()
    {
        var document=new InvoiceDocument{Id=19,Status=InvoiceStatus.Cancelled,Revision=7,InvoiceNumber="0019",Date=new DateOnly(2026,11,16),
            CancellationReason="علت محفوظ",CancelledBy="actor",CancelledAt="2026-11-16T10:00:00Z",ReplacesInvoiceId=17,
            CompanySnapshotJson="{\"County\":\"تاریخی\"}"};
        var result=SandboxDraftApi.ToEditor(document);
        Assert.Same(document,result.Document);Assert.Equal(InvoiceStatus.Cancelled,result.Document.Status);
        Assert.Equal("علت محفوظ",result.Document.CancellationReason);Assert.Equal("actor",result.Document.CancelledBy);
        Assert.Equal("2026-11-16T10:00:00Z",result.Document.CancelledAt);
        Assert.Equal("17",result.Input.ReplacesInvoiceId);Assert.Equal(document.CompanySnapshotJson,result.Input.CompanySnapshotJson);
        Assert.Equal(7,result.Document.Revision);Assert.Equal("0019",result.Document.InvoiceNumber);
    }

    [Theory]
    [InlineData(false,403)]
    [InlineData(true,200)]
    public async Task SaleHistoryIsAuthorizedAndPreservesZeroPriceAndInt64s(bool allowed,int status)
    {
        using var services=Services();var c=new DefaultHttpContext{RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        var reader=new Prices();var result=await SandboxInvoiceEditorApi.PricesAsync(long.MaxValue,c,new Authorization(allowed),reader);await result.ExecuteAsync(c);
        Assert.Equal(status,c.Response.StatusCode);Assert.Equal(allowed?1:0,reader.Calls);
        if(!allowed)return;
        using var json=JsonDocument.Parse(output.ToArray());var root=json.RootElement;
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("customerId").GetString());
        Assert.Equal("0",root.GetProperty("prices")[0].GetProperty("unitPriceRials").GetString());
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("prices")[0].GetProperty("productId").GetString());
        Assert.Equal("issued-sql-history",root.GetProperty("source").GetString());
    }

    private sealed class Prices:ICustomerSalePriceReader
    {public int Calls;public IReadOnlyDictionary<long,LastSalePrice> LastSalePrices(long customerId){Calls++;Assert.Equal(long.MaxValue,customerId);return new Dictionary<long,LastSalePrice>{{long.MaxValue,new(0,12,"0012",new DateOnly(2026,11,16))}};}}

    private static ServiceProvider Services()=>new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
    private static async Task<(int Status,string Body)> Read(bool allowed,CompanyReader company,BankReader banks)
    {
        using var services=Services();var c=new DefaultHttpContext{RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxInvoiceEditorApi.ReadAsync(c,new Authorization(allowed),company,banks);await result.ExecuteAsync(c);
        return(c.Response.StatusCode,Encoding.UTF8.GetString(output.ToArray()));
    }
    private static async Task<(int Status,string Body)> Calculate(object input)
    {
        using var services=Services();var c=new DefaultHttpContext{RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        c.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(input));
        var result=await DemoInvoiceCalculation.HandleAsync(c);await result.ExecuteAsync(c);
        return(c.Response.StatusCode,Encoding.UTF8.GetString(output.ToArray()));
    }
    private sealed class CompanyReader(Func<CompanySettings> read):ISandboxCompanySettingsReader
    {public int Calls;public CompanySettings Read(){Calls++;return read();}}
    private sealed class BankReader(Func<IReadOnlyList<CompanyBankAccount>> read):ISandboxBankAccountReader
    {public int Calls;public IReadOnlyList<CompanyBankAccount> Read(){Calls++;return read();}}
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());}
        public Task<AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
}
