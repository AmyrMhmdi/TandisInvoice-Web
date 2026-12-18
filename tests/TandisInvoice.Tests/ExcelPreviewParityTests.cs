using System.IO;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TandisInvoice.Api;
using TandisInvoice.Core;

namespace TandisInvoice.Tests;

public sealed class ExcelPreviewParityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadedPreviewHasWpfPercentDisplayWithoutReplacingRawValuesOrCancellation(bool cancelled)
    {
        var document=WebExcelWorkflowTests.Document();
        document.Description="شرح مصنوعی برای پیش‌نمایش";
        if(cancelled)document.Status=InvoiceStatus.Cancelled;
        var bytes=WebExcelWorkflowTests.LegacyFixture(document);
        var original=bytes.ToArray();
        using var input=new MemoryStream(bytes);
        using var output=new MemoryStream();
        using var services=new ServiceCollection().AddLogging().AddOptions().BuildServiceProvider();
        var context=new DefaultHttpContext {RequestServices=services};
        context.User=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name,"SERVER\\staff")],"Windows"));
        using var staging=new ExcelImportCapacityTests.Fixture();
        ExcelImportCapacityTests.Multipart(context,bytes);
        context.Response.Body=output;

        var result=await SandboxExcelApi.WorkbookCoreAsync("preview",context,new Authorized(),staging.CreateAsync);
        await result.ExecuteAsync(context);
        staging.RetireUploads();Assert.Empty(Directory.GetDirectories(staging.Root));

        Assert.Equal(200,context.Response.StatusCode);
        using var json=JsonDocument.Parse(output.ToArray());
        var root=json.RootElement;var row=root.GetProperty("rows")[0];
        Assert.True(row.GetProperty("accepted").GetBoolean());
        Assert.Equal("0.1",row.GetProperty("values")[11].GetString());
        Assert.Equal("10%",row.GetProperty("displayValues")[11].GetString());
        Assert.Equal("1100000",row.GetProperty("values")[10].GetString());
        Assert.Equal("1100000",row.GetProperty("displayValues")[10].GetString());
        Assert.Equal(cancelled,row.GetProperty("cancelled").GetBoolean());
        Assert.Equal(cancelled?"0":"1100000",root.GetProperty("validTotal").GetString());
        Assert.True(root.GetProperty("readOnly").GetBoolean());
        Assert.False(root.GetProperty("persistenceEnabled").GetBoolean());
        Assert.Equal(original,bytes);
    }

    private sealed class Authorized:IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,IEnumerable<IAuthorizationRequirement> requirements)=>Task.FromResult(AuthorizationResult.Success());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user,object? resource,string policy)=>Task.FromResult(AuthorizationResult.Success());
    }
}
