using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;

namespace TandisInvoice.Tests;

public sealed class CompanySettingsWriteTests
{
    private static CompanyEditInput Input(string tax="۹٫۲۵") => new(" شرکت DEMO ", "", "00123", "", "استان", "شهر", " نشانی ", "", tax);
    private static CompanyEditable Original() => new("قدیمی", "", "00123", "", "استان", "شهر", "", "", 1000);
    private static CompanySaveRequest Request() => new(Original(), Input());

    [Fact]
    public async Task CompletionLegacyBlankNameIsOnlyReplacedByExplicitValidatedInput()
    {
        var original = Original() with { CompanyName = "", Phone = "  ", DefaultTaxBasisPoints = 0 };
        var input = Input() with { CompanyName = " نام تأییدشده ", TaxPercentage = "۰" };
        var store = new Writer();
        var result = await Call(store, true, true, JsonSerializer.Serialize(new CompanySaveRequest(original, input), SandboxDraftApi.WireJson));
        Assert.Equal(200, result.Status);
        Assert.Equal(1, store.Calls);
        Assert.Equal("", original.CompanyName);
        Assert.Equal("  ", store.Command!.Original.Phone);
        Assert.Equal("", store.Command.Original.CompanyName);
        Assert.Equal("نام تأییدشده", store.Command.Value.CompanyName);
        Assert.Equal(0, store.Command.Value.DefaultTaxBasisPoints);
        Assert.DoesNotContain("Validation", result.Body);
    }

    [Fact]
    public void CompletionFieldFeedbackUsesExactCoreMessagesForEachInvalidField()
    {
        var cases = new (string Key, CompanyEditInput Value)[]
        {
            ("companyName", Input() with { CompanyName = " " }),
            ("economicNumber", Input() with { EconomicNumber = "123456789012" }),
            ("nationalIdentifier", Input() with { NationalIdentifier = "abc" }),
            ("postalCode", Input() with { PostalCode = "123" }),
            ("phone", Input() with { Phone = "123456789012" }),
            ("taxPercentage", Input() with { TaxPercentage = "100.01" })
        };
        foreach (var (key, value) in cases)
        {
            var expected = Assert.Throws<DataValidationException>(() => value.Normalize());
            var errors = value.ValidateFields();
            Assert.Single(errors);
            Assert.Equal(expected.Message, errors[key]);
        }
        Assert.Empty(Input().ValidateFields());
    }

    [Fact]
    public void CompletionAllNullFieldsHaveFeedbackWithoutThrowingOrMutatingInput()
    {
        var value = new CompanyEditInput(null!, null!, null!, null!, null!, null!, null!, null!, null!);
        Assert.Equal(9, value.ValidateFields().Count);
        Assert.Null(value.CompanyName);
        Assert.Null(value.TaxPercentage);
        Assert.Throws<DataValidationException>(() => value.Normalize());
    }

    [Fact]
    public async Task CompletionInvalidSaveReturnsMultipleFieldErrorsBeforeStorage()
    {
        var store = new Writer();
        var input = Input() with { CompanyName = "", PostalCode = "1", TaxPercentage = "-1" };
        var result = await Call(store, true, true, JsonSerializer.Serialize(new CompanySaveRequest(Original(), input), SandboxDraftApi.WireJson));
        Assert.Equal(400, result.Status);
        Assert.Equal(0, store.Calls);
        using var json = JsonDocument.Parse(result.Body);
        var errors = json.RootElement.GetProperty("fieldErrors");
        Assert.Equal(3, errors.EnumerateObject().Count());
        Assert.True(errors.TryGetProperty("companyName", out _));
        Assert.True(errors.TryGetProperty("postalCode", out _));
        Assert.True(errors.TryGetProperty("taxPercentage", out _));
    }

    [Fact]
    public async Task CompletionReadOnlyValidationReturnsFieldErrorsWithoutSaveWriter()
    {
        using var services = new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c = new DefaultHttpContext { RequestServices = services };
        using var output = new MemoryStream(); c.Response.Body = output;
        c.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Input() with { EconomicNumber = "abc", Phone = "bad" }, SandboxDraftApi.WireJson));
        var result = await SandboxCompanySettingsApi.ValidateAsync(c, new Authorization(true));
        await result.ExecuteAsync(c);
        Assert.Equal(400, c.Response.StatusCode);
        using var json = JsonDocument.Parse(output.ToArray());
        var errors = json.RootElement.GetProperty("fieldErrors");
        Assert.Equal(2, errors.EnumerateObject().Count());
        Assert.True(errors.TryGetProperty("economicNumber", out _));
        Assert.True(errors.TryGetProperty("phone", out _));
    }

    [Fact]
    public void NormalizationUsesCoreAndDoesNotNormalizeOriginalSnapshot()
    {
        var raw = Original() with { CompanyName=" خام\0 ", Phone="  " };
        var command = new CompanySaveRequest(raw, Input()).Prepare();
        Assert.Same(raw, command.Original); Assert.Equal(" خام\0 ", command.Original.CompanyName);
        Assert.Equal("شرکت DEMO", command.Value.CompanyName); Assert.Equal("نشانی", command.Value.Address);
        Assert.Equal(925, command.Value.DefaultTaxBasisPoints);
    }

    [Theory]
    [InlineData("-1")] [InlineData("100.01")] [InlineData("1.234")] [InlineData("9999999999999999999999")]
    public void InvalidTaxIsRejectedByOriginalCore(string tax) => Assert.Throws<DataValidationException>(()=>Input(tax).Normalize());

    [Fact]
    public void EmptyNameAndExplicitNullsAreRejected()
    {
        Assert.Throws<DataValidationException>(()=>(Input() with {CompanyName=" "}).Normalize());
        Assert.Throws<DataValidationException>(()=>new CompanySaveRequest(Original() with {Phone=null!},Input()).Prepare());
        Assert.Throws<DataValidationException>(()=>new CompanySaveRequest(Original(),Input() with {Phone=null!}).Prepare());
    }

    [Fact]
    public void ProtectedFieldsCannotEnterWriteContract()
    {
        var json=JsonSerializer.Serialize(Request(),SandboxDraftApi.WireJson);
        foreach(var property in new[]{"nextInvoiceNumber","bankName","iban","cardNumber","county","actor"})
        {
            var bad=json[..^1]+",\""+property+"\":\"forbidden\"}";
            Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<CompanySaveRequest>(bad,SandboxDraftApi.WireJson));
        }
        Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<CompanyEditable>("{}",SandboxDraftApi.WireJson));
        var wire=DraftStorageJson.Encode(Request().Prepare());
        Assert.DoesNotContain("Bank",wire); Assert.DoesNotContain("NextInvoiceNumber",wire);
    }

    [Fact]
    public void DisabledWriterNeverCreatesConnection()
    {
        var connections=0;
        var writer=new SandboxCompanySettingsWriter(()=>{connections++;throw new Exception("No connection");});
        Assert.Throws<InvalidOperationException>(()=>writer.Save(Guid.NewGuid(),"server",Request().Prepare()));
        Assert.Equal(0,connections);
    }

    [Fact]
    public async Task GateAndAuthorizationPrecedeBodyAndStorage()
    {
        var store=new Writer();
        Assert.Equal(403,(await Call(store,false,true,"{")).Status);
        Assert.Equal(503,(await Call(store,true,false,"{")).Status);
        Assert.Equal(0,store.Calls);
    }

    [Fact]
    public async Task SameOriginKeyAndSchemaAreRequiredBeforeStorage()
    {
        var store=new Writer();
        Assert.Equal(403,(await Call(store,true,true,origin:"http://elsewhere")).Status);
        Assert.Equal(400,(await Call(store,true,true,key:"not-guid")).Status);
        Assert.Equal(400,(await Call(store,true,true,"{}")).Status);
        Assert.Equal(400,(await Call(store,true,true,"{")).Status);
        Assert.Equal(0,store.Calls);
    }

    [Fact]
    public async Task EnabledSaveUsesTrustedActorAndReturnsOnlyEditableFields()
    {
        var store=new Writer();var key=Guid.NewGuid().ToString("D");
        var result=await Call(store,true,true,key:key);
        Assert.Equal(200,result.Status);Assert.Equal("SERVER\\operator",store.Actor);Assert.Equal(Guid.Parse(key),store.Key);
        Assert.Equal(925,store.Command!.Value.DefaultTaxBasisPoints);
        Assert.Contains("\"saved\":true",result.Body);Assert.Contains("\"defaultTaxBasisPoints\":\"925\"",result.Body);
        Assert.DoesNotContain("nextInvoiceNumber",result.Body);
    }

    [Theory]
    [InlineData("stale",409)] [InlineData("request_conflict",409)] [InlineData("unknown",503)]
    public async Task ConflictAndUnknownOutcomesAreExplicit(string type,int status)
    {
        var result=await Call(new Writer {Failure=type switch{"stale"=>new CompanySettingsStaleException(),"request_conflict"=>new CompanySettingsRequestConflictException(),_=>new TimeoutException("internal-details")}},true,true);
        Assert.Equal(status,result.Status);Assert.DoesNotContain("internal-details",result.Body);
        if(status==409)Assert.Contains(type,result.Body);
    }

    [Fact]
    public async Task CoreValidationEndpointDoesNotRequireWriteStorage()
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        c.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Input(),SandboxDraftApi.WireJson));
        var result=await SandboxCompanySettingsApi.ValidateAsync(c,new Authorization(true));await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);Assert.Contains("\"valid\":true",System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task ReadContractKeepsAllStoredFieldsAndNullableInt64WhenWriteCapabilityChanges(bool enabled)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services};using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxCompanySettingsApi.ReadAsync(c,new Authorization(true),new Reader(),enabled);await result.ExecuteAsync(c);
        Assert.Equal(200,c.Response.StatusCode);
        using var json=JsonDocument.Parse(output.ToArray());var root=json.RootElement;
        Assert.True(root.GetProperty("readOnly").GetBoolean());Assert.Equal(enabled,root.GetProperty("writesEnabled").GetBoolean());
        Assert.Equal(long.MaxValue.ToString(),root.GetProperty("settings").GetProperty("nextInvoiceNumber").GetString());
        Assert.Equal("legacy bank",root.GetProperty("settings").GetProperty("bankName").GetString());
    }

    [Fact]
    public void MigrationUpdatesOnlyEditableFieldsAndPreservesUnchangedStoredNulls()
    {
        var d=new DirectoryInfo(AppContext.BaseDirectory);string? path=null;
        while(d is not null){var p=Path.Combine(d.FullName,"src","TandisInvoice.SqlServer","Migrations","010_CompanySettingsWrites.sql");if(File.Exists(p)){path=p;break;}d=d.Parent;}
        Assert.NotNull(path);var sql=File.ReadAllText(path!);
        var update=sql[sql.IndexOf("  UPDATE c SET",StringComparison.Ordinal)..];update=update[..update.IndexOf("  IF @@ROWCOUNT",StringComparison.Ordinal)];
        foreach(var field in new[]{"NextInvoiceNumber","BankName","BankInformation","BankAccountNumber","IBAN","CardNumber","CurrencyCode","UpdatedAt","CreatedAt"})Assert.DoesNotContain(field,update);
        Assert.Contains("THEN c.Phone ELSE v.Phone END",update);
        Assert.Contains("DATALENGTH(COALESCE(x.actual,N''))<>DATALENGTH(x.original)",sql);
        Assert.Contains("COMMIT TRANSACTION;SELECT @response;RETURN",sql);
        Assert.Contains("IF XACT_STATE()<>0 ROLLBACK TRANSACTION",sql);
        Assert.DoesNotContain("UPDATE dbo.Invoices",sql);Assert.DoesNotContain("INSERT dbo.CompanySettings",sql);
    }

    private static async Task<(int Status,string Body)> Call(Writer store,bool allowed,bool enabled,string? raw=null,string? origin=null,string? key=null)
    {
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var c=new DefaultHttpContext {RequestServices=services,User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\operator")],"offline"))};
        c.Request.Scheme="http";c.Request.Host=new HostString("127.0.0.1",5190);if(origin is not null)c.Request.Headers.Origin=origin;
        c.Request.Headers["Idempotency-Key"]=key??Guid.NewGuid().ToString("D");
        c.Request.Body=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw??JsonSerializer.Serialize(Request(),SandboxDraftApi.WireJson)));
        using var output=new MemoryStream();c.Response.Body=output;
        var result=await SandboxCompanySettingsApi.SaveAsync(c,new Authorization(allowed),store,enabled);await result.ExecuteAsync(c);
        return(c.Response.StatusCode,System.Text.Encoding.UTF8.GetString(output.ToArray()));
    }
    private sealed class Writer:ISandboxCompanySettingsWriter
    {
        public int Calls;public Guid Key;public string? Actor;public CompanySaveCommand? Command;public Exception? Failure;
        public CompanyEditable Save(Guid key,string actor,CompanySaveCommand command)
        {Calls++;Key=key;Actor=actor;Command=command;if(Failure is {} e)throw e;return command.Value;}
    }
    private sealed class Reader:ISandboxCompanySettingsReader
    { public CompanySettings Read()=>new(){CompanyName="DEMO",BankName="legacy bank",NextInvoiceNumber=long.MaxValue}; }
    private sealed class Authorization(bool allowed):IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policyName)
        {Assert.Equal(SandboxDraftApi.Policy,policyName);return Task.FromResult(allowed?AuthorizationResult.Success():AuthorizationResult.Failed());}
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>throw new NotSupportedException();
    }
}
