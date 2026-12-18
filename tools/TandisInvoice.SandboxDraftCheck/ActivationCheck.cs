using System.Data;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.HttpSys;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Data.SqlClient;
using TandisInvoice.Api;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Backup;

// Explicit isolated operator tool, never an endpoint or a production hosting switch.
internal static class ActivationCheck
{
    private static void Root(string root)
    {
        var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"TandisInvoice-ActivationCheck_");
        if(!Path.GetFullPath(root).StartsWith(expected,StringComparison.OrdinalIgnoreCase)||!Regex.IsMatch(Path.GetFullPath(root)[expected.Length..],"^[a-f0-9]{32}$"))throw new InvalidOperationException("Isolated activation root required.");
    }
    public static int Run(string[] args)
    {
        try
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            if(args.Length<3)throw new InvalidOperationException("Explicit test mode, root and operator required.");
            Root(args[1]);
            if(args[0]=="serve")return Serve(args[1],args[2]).GetAwaiter().GetResult();
            using var who=WindowsIdentity.GetCurrent();var channel=ManualBackupChannel.Open(args[1],args[2],true);
            if(args[0]=="probe-lease")
            {
                try{using var lease=channel.AcquireOperatorLease();Console.WriteLine("LEASE AVAILABLE");return 0;}
                catch(IOException e)when(ManualBackupChannel.IsMaintenanceSharingViolation(e)){Console.WriteLine("LEASE HELD");return 2;}
            }
            if(args[0]=="worker")
            {
                using var lease=channel.AcquireOperatorLease();using var stop=new CancellationTokenSource();
                var ticks=Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
                channel.PublishWorkerHeartbeat(Environment.ProcessId,ticks);
                using var heartbeat=new Timer(_=>channel.PublishWorkerHeartbeat(Environment.ProcessId,ticks),null,250,250);
                File.WriteAllText(Path.Combine(args[1],"Results","worker.entered"),"in-flight isolated job; no SQL");
                var until=DateTimeOffset.UtcNow.AddSeconds(40);
                while(!File.Exists(Path.Combine(args[1],"Requests","worker.release"))&&DateTimeOffset.UtcNow<until)Thread.Sleep(25);
                if(!File.Exists(Path.Combine(args[1],"Requests","worker.release")))throw new TimeoutException("Isolated operator work not released.");
                if(!ManagedBackupWorker.YieldForMaintenance(channel,heartbeat,stop,Environment.ProcessId,ticks))throw new InvalidOperationException("Expected maintenance handoff.");
                return 0;
            }
            if(args[0]=="ledger")
            {
                using var c=new SqlConnection(new SqlConnectionStringBuilder(SandboxDraftSqlStore.ConnectionString){Pooling=false}.ConnectionString);c.Open();
                var proof=PreActivationLedger.Capture(c);
                var path=Path.Combine(args[1],"Results","NumberLedgerEvidence.json");File.WriteAllText(path,proof.GetRawText());
                // One contradictory source must fail even if unrelated counter/flag claims look valid.
                var invalid=System.Text.Json.Nodes.JsonNode.Parse(proof.GetRawText())!;invalid["AuditWithoutLedger"]=1;invalid["Reconciled"]=true;
                try{PreActivationLedger.Validate(invalid.ToJsonString());throw new Exception("Conflicting evidence accepted.");}catch(InvalidOperationException){}
                Console.WriteLine("PASS source-linked ledger proof and contradictory-evidence rejection");return 0;
            }
            if(args[0]=="contracts")return Contracts();
            throw new InvalidOperationException("Unknown isolated mode.");
        }
        catch(Exception e){Console.Error.WriteLine(e.ToString());return 1;}
    }
    private static async Task<int> Serve(string root,string op)
    {
        if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
        using var who=WindowsIdentity.GetCurrent();
        if(!who.Name.Equals(Environment.MachineName+@"\TandisSandboxRunner",StringComparison.OrdinalIgnoreCase)||new WindowsPrincipal(who).IsInRole(WindowsBuiltInRole.Administrator))throw new UnauthorizedAccessException("Nonadministrator API identity required.");
        _=ManualBackupChannel.Open(root,op);
        var denied=false;try{File.WriteAllText(Path.Combine(root,"Results","forbidden-api-write"),"must fail");}catch(UnauthorizedAccessException){denied=true;}
        if(!denied)throw new UnauthorizedAccessException("API can write operator results.");
        File.WriteAllText(Path.Combine(root,"Requests","server.identity.json"),JsonSerializer.Serialize(new{name=who.Name,administrator=false,processId=Environment.ProcessId}));
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName=Environments.Development,ContentRootPath=AppContext.BaseDirectory});
        builder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>{
            ["ManualBackup:ChannelRoot"]=root,["ManualBackup:OperatorIdentity"]=op,["SandboxDraft:Enabled"]="true",["SandboxDraft:WindowsHttp"]="true",["Recovery:Enabled"]="false",["Recovery:AllowLiveCutover"]="false"});
        builder.WebHost.UseHttpSys(options=>{options.UrlPrefixes.Add("http://127.0.0.1:5191/");options.Authentication.Schemes=AuthenticationSchemes.NTLM;options.Authentication.AllowAnonymous=false;});
        builder.Services.AddProblemDetails();builder.Services.AddSandboxDrafts(builder.Configuration,builder.Environment);builder.Services.AddRestoreMaintenance(builder.Configuration);
        var app=builder.Build();app.UseExceptionHandler();app.UseRestoreMaintenance();app.UseAuthentication();app.UseAuthorization();
        app.MapGet("/",()=>Results.Text("isolated authenticated pipeline; no business SQL" )).RequireAuthorization(SandboxDraftApi.Policy);
        app.MapPost("/api/sandbox/activation/write",()=>Results.Ok(new{accepted=true})).RequireAuthorization(SandboxDraftApi.Policy);
        app.MapGet("/api/sandbox/activation/hold",async(HttpContext context)=>{
            File.WriteAllText(Path.Combine(root,"Requests","hold.entered"),"request admitted");var until=DateTimeOffset.UtcNow.AddSeconds(40);
            while(!File.Exists(Path.Combine(root,"Requests","hold.release"))&&DateTimeOffset.UtcNow<until)await Task.Delay(25,context.RequestAborted);
            if(!File.Exists(Path.Combine(root,"Requests","hold.release")))throw new TimeoutException("Isolated request not released.");
            await context.Response.WriteAsync("original in-flight request completed");
        }).RequireAuthorization(SandboxDraftApi.Policy);
        await app.StartAsync();File.WriteAllText(Path.Combine(root,"Requests","server.started."+Environment.ProcessId),"started");var deadline=DateTimeOffset.UtcNow.AddSeconds(120);
        while(!File.Exists(Path.Combine(root,"Requests","server.stop"))&&DateTimeOffset.UtcNow<deadline)await Task.Delay(50);
        using var shutdown=new CancellationTokenSource(TimeSpan.FromSeconds(10));await app.StopAsync(shutdown.Token);await app.DisposeAsync();return 0;
    }
    private static int Contracts()
    {
        const string source="TandisWeb_RestoreCheck_b6d9385dfba04d81957e56be2a09e35e";
        using var c=new SqlConnection(new SqlConnectionStringBuilder(SandboxDraftSqlStore.ConnectionString){InitialCatalog=source,Pooling=false}.ConnectionString);c.Open();
        using(var q=c.CreateCommand())
        {
            q.CommandText="SELECT CONCAT(is_read_only,':',user_access_desc,':',CASE WHEN OBJECT_ID(N'dbo.RecoveryState') IS NULL THEN 0 ELSE 1 END) FROM sys.databases WHERE database_id=DB_ID();";
            if((string)q.ExecuteScalar()! != "1:RESTRICTED_USER:1")throw new InvalidOperationException("Schema025 readonly clone required.");
        }
        using var resource=typeof(SqlSandboxBackup).Assembly.GetManifestResourceStream("Recovery025.sql")??throw new InvalidOperationException("Packaged schema contract missing.");
        using var bytes=new MemoryStream();resource.CopyTo(bytes);
        if(Convert.ToHexString(SHA256.HashData(bytes.ToArray()))!="BDE7DE54880A7F74640D4F2192DCE8BCE9F5F95FE46A95EB7B5DDEC1A4518FCA")throw new InvalidOperationException("Unreviewed schema contract.");
        var script=Encoding.UTF8.GetString(bytes.ToArray());var definitions=Regex.Matches(script,@"(?ms)^(?:CREATE|ALTER) PROCEDURE dbo\.(\w+)(.*?)\bWITH EXECUTE AS OWNER\b");
        if(definitions.Count!=10)throw new InvalidOperationException("Expected explicit procedure contracts.");
        foreach(Match definition in definitions)
        {
            var expected=Regex.Matches(definition.Groups[2].Value,@"@(\w+)").Select(m=>"@"+m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();
            var actual=new List<string>();using var q=c.CreateCommand();q.CommandText="SELECT name FROM sys.parameters WHERE object_id=OBJECT_ID(@name);";q.Parameters.AddWithValue("@name","dbo."+definition.Groups[1].Value);
            using var reader=q.ExecuteReader();while(reader.Read())actual.Add(reader.GetString(0));
            if(!expected.SequenceEqual(actual.Order(StringComparer.Ordinal)))throw new InvalidOperationException("Rollback procedure signature differs: "+definition.Groups[1].Value);
        }
        if(typeof(RecoveryApi).GetMethod("TryHandleStatus") is null||typeof(RestoreMaintenanceMiddleware).GetMethod("InvokeAsync") is null)throw new InvalidOperationException("Epoch/maintenance middleware missing.");
        Console.WriteLine("PASS packaged API/operator schema025 contracts and epoch/maintenance types");return 0;
    }
}
