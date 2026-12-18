using System.Diagnostics;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.SqlClient;
using TandisInvoice.Infrastructure.Backup;
using TandisInvoice.Infrastructure;
using TandisInvoice.Infrastructure.Excel;
using System.Text.Json;

internal static class ManagedBackupWorker
{
    [DllImport("kernel32.dll",SetLastError=true)] private static extern IntPtr OpenProcess(uint access,bool inherit,int id);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr handle,uint flags,StringBuilder text,ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    private static string? ImagePath(int id)
    {
        var handle=OpenProcess(0x1000,false,id);if(handle==IntPtr.Zero)return null;
        try{var text=new StringBuilder(32768);var size=text.Capacity;return QueryFullProcessImageName(handle,0,text,ref size)?text.ToString():null;}
        finally{CloseHandle(handle);}
    }
    internal static bool YieldForMaintenance(ManualBackupChannel channel,Timer heartbeat,CancellationTokenSource stop,int hostId,long ticks)
    {
        if(channel.ReadMaintenance() is not {State:"Requested" or "Ready"})return false;
        stop.Cancel();heartbeat.DisposeAsync().AsTask().GetAwaiter().GetResult();
        channel.WithdrawWorkerHeartbeat(hostId,ticks);return true;
    }
    public static int Run(string root,string proof,string service,int hostId,long hostTicks,bool recoveryEnabled=false,bool liveRecovery=false,bool importProtection=false)
    {
        try
        {
            if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
            using var identity=WindowsIdentity.GetCurrent();
            var channel=ManualBackupChannel.Open(root,identity.Name,true);
            bool HostAlive()
            {
                Process host;
                try{host=Process.GetProcessById(hostId);}catch(ArgumentException){return false;}
                using(host)
                {
                    if(host.HasExited)return false;
                    if(host.StartTime.ToUniversalTime().Ticks!=hostTicks||!string.Equals(ImagePath(hostId),Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","api","TandisInvoice.Api.exe")),StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Host identity validation failed.");
                    return true;
                }
            }
            if(!HostAlive())throw new InvalidOperationException("Host identity mismatch.");
            IDisposable lease;
            try{lease=channel.AcquireOperatorLease();}
            catch(IOException){return channel.WorkerReady(hostId,hostTicks)&&(!recoveryEnabled||channel.RecoveryWorkerReady(liveRecovery))?0:2;}
            using(lease)
            using(var stop=new CancellationTokenSource())
            {
                // Heartbeat loss stops accepting work. Never cancel an in-flight SQL backup.
                using var heartbeat=new WorkerHeartbeat(HostAlive,
                    ()=>channel.PublishWorkerHeartbeat(hostId,hostTicks,recoveryEnabled,liveRecovery),
                    ()=>{if(importProtection)channel.PublishImportWorker(hostId,hostTicks);},()=>stop.Cancel(),Console.Error);
                try
                {
                heartbeat.Tick();heartbeat.ThrowIfFailed();heartbeat.Start();
                var failures=0;
                while(!stop.IsCancellationRequested)
                {
                    try
                    {
                        if(channel.ReadMaintenance() is {State:"Requested" or "Ready"})
                        {
                            stop.Cancel();heartbeat.Dispose();heartbeat.ThrowIfFailed();
                            heartbeat.MaintenanceHandoff();channel.WithdrawWorkerHeartbeat(hostId,hostTicks);return 0;
                        }
                        if(importProtection&&channel.ProcessImportProtectionNext((request,progress)=>
                        {
                            var state=new ExcelPersistenceApplication(new SandboxExcelPersistence(()=>new SqlConnection(),true),new UnavailableExcelBackup()).ReadImportState();
                            if(state.Settings.Revision!=request.Revision||state.StateHash!=request.StateHash)throw new ExcelStaleException();
                            var result=new SqlSandboxBackup(()=>new SqlConnection()).Execute(new("Import",proof,service),true,(stage,_)=>
                            {if(stage is not ("Backup" or "Restore" or "CheckDb" or "Receipt"))throw new InvalidOperationException();progress(stage);});
                            var manifest=Path.Combine(result.ProofRoot,Path.GetFileName(result.Directory)+".json");
                            var verified=JsonSerializer.Deserialize<ExcelRestoreManifest>(File.ReadAllText(manifest),DraftStorageJson.Options)??throw new InvalidDataException();
                            if(verified.StateHash!=request.StateHash||verified.Purpose!="Import"||!verified.CheckDbPassed)throw new InvalidDataException();
                            return result.ReceiptId;
                        },CancellationToken.None))continue;
                        var worked=recoveryEnabled&&channel.ProcessRecoveryNext(
                            (file,length,hash,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).PrepareRecoveryCandidate(file,length,hash,proof,service,true,progress),
                            (candidate,id,access,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).ExecuteConfirmedRecovery(channel,candidate,proof,service,liveRecovery,id,access,progress),liveRecovery,CancellationToken.None);
                        worked=channel.ProcessNext(proof,(approval,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).ExecuteBackupOnly(proof,service,true,approval,progress),CancellationToken.None)||worked;
                        // Preserve already enabled upload validation; never restore a database.
                        worked=channel.ProcessRestoreNext((file,length,hash,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).ValidateUploadedBackup(file,length,hash,proof,service,progress),CancellationToken.None,e=>e is SqlException sql?sql.Number:null)||worked;
                        failures=0;if(!worked)stop.Token.WaitHandle.WaitOne(1000);
                    }
                    catch(IOException){if(++failures>=3)throw;stop.Token.WaitHandle.WaitOne(1000);}
                }
                }
                finally{heartbeat.Dispose();heartbeat.ThrowIfFailed();}
            }
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine($"Managed backup stopped safely: {e.GetType().Name}; 0x{e.HResult:X8}");return 1;}
    }
}
