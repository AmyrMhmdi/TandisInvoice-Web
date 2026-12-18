using System.IO;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TandisInvoice.Infrastructure.Backup;

namespace TandisInvoice.Api;

public static class RestoreMaintenanceRegistration
{
    public static void AddRestoreMaintenance(this IServiceCollection services,IConfiguration configuration)
    {
        var root=configuration["ManualBackup:ChannelRoot"];
        var identity=configuration["ManualBackup:OperatorIdentity"]??"";
        // Reuse the protected channel configuration. No switch can silently disable a
        // pending maintenance request while retaining that same configured channel.
        services.AddSingleton(_=>new RestoreMaintenanceCoordinator(string.IsNullOrWhiteSpace(root)?null:()=>ManualBackupChannel.Open(root,identity),ClearSqlPools));
        services.AddHostedService<RestoreMaintenanceWorker>();
    }
    private static void ClearSqlPools()
    {
        try
        {
            var assembly=System.Data.Common.DbProviderFactories.GetFactory("Microsoft.Data.SqlClient").GetType().Assembly;
            var method=assembly.GetType("Microsoft.Data.SqlClient.SqlConnection")?.GetMethod("ClearAllPools",System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.Static)
                ??throw new InvalidOperationException("SQL pool drain unavailable.");
            method.Invoke(null,null);
        }
        catch(Exception e){throw new InvalidOperationException("SQL pool drain failed closed.",e);}
    }
    public static void UseRestoreMaintenance(this WebApplication app)=>app.UseMiddleware<RestoreMaintenanceMiddleware>();
}

public sealed class RestoreMaintenanceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context,RestoreMaintenanceCoordinator coordinator)
    {
        if(await RecoveryApi.TryHandleStatus(context))return;
        if(!coordinator.TryEnter(out var operation))
        {
            context.Response.StatusCode=503;
            context.Response.Headers.CacheControl="no-store";
            context.Response.Headers.RetryAfter="5";
            await context.Response.WriteAsJsonAsync(new{error="برنامه برای نگهداری موقتاً در دسترس نیست؛ پس از اعلام مسئول سیستم دوباره تلاش کنید.",code="Maintenance"});
            return;
        }
        // Includes authentication/authorization, handlers and response streaming;
        // GET, exports and every write are covered, not just UI-visible actions.
        using(operation)
        {
            Guid epoch;
            try{epoch=coordinator.DatabaseEpoch;}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException)
            {context.Response.StatusCode=503;await context.Response.WriteAsJsonAsync(new{error="دورهٔ دیتابیس تأیید نشد؛ عملیات انجام نشد."});return;}
            context.Response.Headers["X-Tandis-Database-Epoch"]=epoch.ToString("D");
            if(epoch!=Guid.Empty&&context.Request.Path.StartsWithSegments("/api/sandbox")&&!HttpMethods.IsGet(context.Request.Method)&&!HttpMethods.IsHead(context.Request.Method)
                &&(context.Request.Headers["X-Tandis-Database-Epoch"].Count!=1||context.Request.Headers["X-Tandis-Database-Epoch"]!=epoch.ToString("D")))
            {context.Response.StatusCode=409;await context.Response.WriteAsJsonAsync(new{error="دیتابیس بازیابی شده است؛ برنامه را دوباره باز کنید و درخواست قبلی را خودکار تکرار نکنید.",code="DatabaseEpochChanged"});return;}
            await next(context);
        }
    }
}

internal sealed class RestoreMaintenanceWorker(RestoreMaintenanceCoordinator coordinator):BackgroundService
{
    public override Task StartAsync(CancellationToken cancellationToken)
    {coordinator.Start();return base.StartAsync(cancellationToken);}
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while(await timer.WaitForNextTickAsync(stoppingToken))coordinator.Poll();
    }
    public override async Task StopAsync(CancellationToken cancellationToken)
    {coordinator.Dispose();await base.StopAsync(cancellationToken);}
}
