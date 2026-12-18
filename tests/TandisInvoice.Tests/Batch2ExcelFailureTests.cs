using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TandisInvoice.Api;
using TandisInvoice.Core;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;

namespace TandisInvoice.Tests;

public sealed class Batch2ExcelFailureTests
{
    [Theory][InlineData(false,"snapshot_read")][InlineData(true,"company_read")]
    public async Task ExportFailureIdentifiesStageWithoutLeakingDataOrRetrying(bool companyFailure,string expected)
    {
        var log=new RecordingLogger();using var services=new ServiceCollection().AddLogging(b=>b.AddProvider(log)).BuildServiceProvider();
        var context=new DefaultHttpContext{RequestServices=services,TraceIdentifier="export-trace"};
        context.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"HOST\\staff")],"Windows"));
        context.Request.Body=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new ExcelRequest([new(1,0)],companyFailure?"tax-details":"tax"),SandboxDraftApi.WireJson));
        var source=new FailedSource();
        var result=await SandboxExcelApi.SelectedAsync(context,new Auth(),source,new FailedCompany(),true);
        Assert.Equal(503,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        var json=JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains(expected,json);Assert.Contains("export-trace",json);Assert.DoesNotContain("SECRET",json);
        Assert.Equal(companyFailure?0:1,source.Calls);Assert.Contains(expected,log.Message);Assert.DoesNotContain("SECRET",log.Message);
    }
    private sealed class FailedSource:IWebExcelSource
    {public int Calls;public T Read<T>(IReadOnlyList<ExcelSelection> selected,Func<ExcelSavedSnapshot,T> action){Calls++;throw new InvalidOperationException("SECRET snapshot or credentials");}}
    private sealed class FailedCompany:ISandboxCompanySettingsReader
    {public CompanySettings Read()=>throw new IOException("SECRET file path");}
    private sealed class Auth:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,IEnumerable<IAuthorizationRequirement> q)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal p,object? r,string q)=>Task.FromResult(AuthorizationResult.Success());
    }
    private sealed class RecordingLogger:ILoggerProvider,ILogger
    {
        public string Message="";public ILogger CreateLogger(string categoryName)=>this;public void Dispose(){}
        public IDisposable? BeginScope<TState>(TState state)where TState:notnull=>null;public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId id,TState state,Exception? error,Func<TState,Exception?,string> formatter)=>Message=formatter(state,error);
    }
}
