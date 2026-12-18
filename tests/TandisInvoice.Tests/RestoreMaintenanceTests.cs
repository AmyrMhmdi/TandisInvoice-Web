using System.IO;
using Microsoft.AspNetCore.Http;
using TandisInvoice.Api;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Tests;

public sealed class RestoreMaintenanceTests
{
    [Fact] public void InactiveChannelPreservesNormalAdmissionAndOperatorTransitionsAreRestricted()
    {
        using var f=new Fixture();using var api=f.Start();
        Assert.Null(f.Operator.ReadMaintenance());using(var operation=Enter(api))Assert.Equal(1,api.Active);
        Assert.Equal(0,api.Active);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.InitializeMaintenance());
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.RequestMaintenance());
        Assert.Throws<UnauthorizedAccessException>(()=>f.Api.ReleaseMaintenance(Guid.NewGuid()));
    }
    [Fact] public async Task InflightPipelineDrainsBeforeReadyAndAllNewRequestsAreBlocked()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var finish=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var middleware=new RestoreMaintenanceMiddleware(async _=>{entered.SetResult();await finish.Task;});
        var inflight=middleware.InvokeAsync(Context("GET","/api/invoices"),api);await entered.Task;
        try
        {
            var request=f.Operator.RequestMaintenance();api.Poll();Assert.Equal(1,api.Active);Assert.Null(f.Operator.TryAcquireMaintenanceReady(request.Id));
            var calls=0;var blocked=new RestoreMaintenanceMiddleware(_=>{calls++;return Task.CompletedTask;});
            foreach(var (method,path) in new[]{("GET","/api/reports"),("POST","/api/invoices"),("GET","/")})
            {
                var context=Context(method,path);await blocked.InvokeAsync(context,api);Assert.Equal(503,context.Response.StatusCode);Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());Assert.Equal("5",context.Response.Headers.RetryAfter.ToString());
                context.Response.Body.Position=0;Assert.Contains("Maintenance",await new StreamReader(context.Response.Body).ReadToEndAsync());
            }
            Assert.Equal(0,calls);finish.SetResult();await inflight;
            using var ready=f.Operator.TryAcquireMaintenanceReady(request.Id);Assert.NotNull(ready);Assert.Equal(0,api.Active);Assert.Equal("Ready",f.Operator.ReadMaintenance()!.State);
            Assert.False(api.TryEnter(out _));Assert.Throws<IOException>(()=>f.Api.AcquireMaintenanceApiAccess());
        }
        finally{finish.TrySetResult();await inflight;}
    }
    [Fact] public async Task ConcurrentUsersDrainWithoutLosingOperations()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var operations=Enumerable.Range(0,16).Select(_=>Enter(api)).ToArray();
        var tasks=operations.Select(async op=>{await release.Task;op.Dispose();}).ToArray();
        try
        {
            var state=f.Operator.RequestMaintenance();api.Poll();Assert.Equal(16,api.Active);Assert.Null(f.Operator.TryAcquireMaintenanceReady(state.Id));Assert.False(api.TryEnter(out _));
            release.SetResult();await Task.WhenAll(tasks);Assert.Equal(0,api.Active);using var ready=f.Operator.TryAcquireMaintenanceReady(state.Id);Assert.NotNull(ready);
        }
        finally{release.TrySetResult();await Task.WhenAll(tasks);}
    }
    [Fact] public async Task PipelineExceptionsReleaseOnlyTheirOwnOperation()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();
        var middleware=new RestoreMaintenanceMiddleware(_=>throw new InvalidOperationException("offline failure"));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>middleware.InvokeAsync(Context("POST","/api/save"),api));Assert.Equal(0,api.Active);
        var state=f.Operator.RequestMaintenance();api.Poll();using var ready=f.Operator.TryAcquireMaintenanceReady(state.Id);Assert.NotNull(ready);
    }
    [Fact] public void OperatorInterruptionAndApiRestartNeverAutomaticallyReleaseMaintenance()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();var api=f.Start();
        try
        {
            var state=f.Operator.RequestMaintenance();api.Poll();var ready=f.Operator.TryAcquireMaintenanceReady(state.Id);Assert.NotNull(ready);ready.Dispose();
            Assert.False(api.TryEnter(out _));api.Dispose();using var restarted=f.Start();Assert.False(restarted.TryEnter(out _));Assert.Equal("Ready",f.Operator.ReadMaintenance()!.State);
            Assert.Throws<InvalidOperationException>(()=>f.Operator.ReleaseMaintenance(Guid.NewGuid()));
            f.Operator.ReleaseMaintenance(state.Id);restarted.Poll();using var resumed=Enter(restarted);Assert.Equal("Released",f.Operator.ReadMaintenance()!.State);
        }
        finally{api.Dispose();}
    }
    [Fact] public void MissingApiAcknowledgmentAndStatusAloneCannotProveReady()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();var state=f.Operator.RequestMaintenance();
        Assert.Null(f.Operator.TryAcquireMaintenanceReady(state.Id));Assert.Equal("Requested",f.Operator.ReadMaintenance()!.State);
        f.Operator.ReleaseMaintenance(state.Id);using var api=f.Start();using var operation=Enter(api);
        state=f.Operator.RequestMaintenance();f.Api.AcknowledgeMaintenance(state.Id,Guid.NewGuid(),0);
        Assert.Null(f.Operator.TryAcquireMaintenanceReady(state.Id)); // The OS exclusion lease still detects the running request.
    }
    [Theory][InlineData("missing")][InlineData("malformed")][InlineData("unknown-state")]
    public void InvalidDurableStateFailsClosedIncludingAfterApiRestart(string kind)
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();var api=f.Start();
        try
        {
            if(kind=="missing")File.Delete(f.StatePath);
            else File.WriteAllText(f.StatePath,kind=="malformed"?"{":"{\"version\":1,\"id\":\""+Guid.NewGuid()+"\",\"state\":\"Replacing\",\"at\":\"2026-11-25T10:00:00Z\"}");
            api.Poll();Assert.True(api.Faulted);Assert.False(api.TryEnter(out _));api.Dispose();
            using var restarted=f.Start();Assert.True(restarted.Faulted);Assert.False(restarted.TryEnter(out _));
        }
        finally{api.Dispose();}
    }
    [Fact] public void AccessFailureStaysClosedUntilDiagnosedAndHostRestarted()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();f.DenyState=true;
        api.Poll();Assert.True(api.Faulted);Assert.False(api.TryEnter(out _));f.DenyState=false;api.Poll();Assert.False(api.TryEnter(out _));
    }
    [Fact] public void SecondApiInstanceCannotEnterOrPublishFalseDrainEvidence()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var first=f.Start();using var second=f.Start();
        Assert.True(second.Faulted);Assert.False(second.TryEnter(out _));using var operation=Enter(first);
        var state=f.Operator.RequestMaintenance();second.Poll();first.Poll();Assert.Null(f.Operator.TryAcquireMaintenanceReady(state.Id));
    }
    [Fact] public void ShutdownRetainsExclusionUntilLastOperationFinishes()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();var operation=Enter(api);
        try
        {
            var state=f.Operator.RequestMaintenance();api.Dispose();Assert.False(api.TryEnter(out _));Assert.Null(f.Operator.TryAcquireMaintenanceReady(state.Id));
            operation.Dispose();Assert.Equal(0,api.Active);using var ready=f.Operator.TryAcquireMaintenanceReady(state.Id);Assert.NotNull(ready);
        }
        finally{operation.Dispose();}
    }
    [Fact] public void ReleaseCannotBypassActiveRequestsOrAnotherOperatorExclusionLease()
    {
        using var f=new Fixture();f.Operator.InitializeMaintenance();using var api=f.Start();var operation=Enter(api);var state=f.Operator.RequestMaintenance();
        try{api.Poll();Assert.Throws<IOException>(()=>f.Operator.ReleaseMaintenance(state.Id));}finally{operation.Dispose();}
        using(var ready=f.Operator.TryAcquireMaintenanceReady(state.Id)){Assert.NotNull(ready);Assert.Throws<IOException>(()=>f.Operator.ReleaseMaintenance(state.Id));}
        f.Operator.ReleaseMaintenance(state.Id);using var resumed=Enter(api);
    }
    [Fact] public async Task UnconfiguredHostDoesNotAcquireChannelOrAlterNormalResponses()
    {
        using var api=new RestoreMaintenanceCoordinator(null);api.Start();var calls=0;
        var middleware=new RestoreMaintenanceMiddleware(_=>{calls++;return Task.CompletedTask;});await middleware.InvokeAsync(Context("GET","/"),api);Assert.Equal(1,calls);Assert.Equal(0,api.Active);
    }
    private static DefaultHttpContext Context(string method,string path)
    {var c=new DefaultHttpContext();c.Request.Method=method;c.Request.Path=path;c.Response.Body=new MemoryStream();return c;}
    private static IDisposable Enter(RestoreMaintenanceCoordinator api)
    {Assert.True(api.TryEnter(out var operation));Assert.NotNull(operation);return operation;}
    private sealed class Fixture:IDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetTempPath(),"TandisMaintenanceTests-"+Guid.NewGuid().ToString("N"));
        public string StatePath=>Path.Combine(Root,"Results","maintenance.state.json");
        public bool DenyState{get;set;}
        public ManualBackupChannel Api{get;}public ManualBackupChannel Operator{get;}
        public Fixture()
        {
            Directory.CreateDirectory(Path.Combine(Root,"Requests"));Directory.CreateDirectory(Path.Combine(Root,"Results"));
            Api=new(Root,(path,_,_)=>{if(DenyState&&path==StatePath)throw new UnauthorizedAccessException("offline denial");});Operator=new(Root,(_,_,_)=>{},true);
        }
        public RestoreMaintenanceCoordinator Start(){var api=new RestoreMaintenanceCoordinator(()=>Api);api.Start();return api;}
        public void Dispose(){if(Path.GetFullPath(Root).StartsWith(Path.Combine(Path.GetTempPath(),"TandisMaintenanceTests-"),StringComparison.Ordinal))Directory.Delete(Root,true);}
    }
}
