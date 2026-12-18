using Microsoft.Data.SqlClient;
using TandisInvoice.Infrastructure.Backup;

internal static class BackupRestoreOperator
{
    public static int Run(string[] args)
    {
        System.Data.Common.DbProviderFactories.RegisterFactory("Microsoft.Data.SqlClient",SqlClientFactory.Instance);

        if(args is ["--backup-restore-operator","--execute-isolated-027",var historicalBackup,var historicalHash,var historicalRoot,var historicalService])return RecoveryRehearsal.RunHistorical027(historicalBackup,historicalHash,historicalRoot,historicalService);
        if(args.Length>=3&&args[1]=="--activation-check")return ActivationCheck.Run(args[2..]);
        if(args is ["--backup-restore-operator","--recovery-unicode-rehearsal",var unicodeFixture])return RecoveryRehearsal.RunUnicode(unicodeFixture);
        if(args is ["--backup-restore-operator","--recovery-rehearsal",var inputBackup,var testRoot,var testService])return RecoveryRehearsal.Run(inputBackup,testRoot,testService);
        if(args is ["--backup-restore-operator","--recovery-rehearsal-resume",var resumeBackup,var resumeRoot,var resumeService,var resumeFixture])return RecoveryRehearsal.Run(resumeBackup,resumeRoot,resumeService,resumeFixture);
        if(args is ["--backup-restore-operator",var managedMode,var managedRoot,var managedProof,var managedService,var hostText,var ticksText]
            &&managedMode is "--managed-backup-channel" or "--managed-recovery-channel" or "--managed-live-recovery-channel" or "--managed-import-backup-channel" or "--managed-import-recovery-channel" or "--managed-import-live-recovery-channel"
            &&int.TryParse(hostText,out var hostId)&&long.TryParse(ticksText,out var hostTicks))
            return ManagedBackupWorker.Run(managedRoot,managedProof,managedService,hostId,hostTicks,managedMode.Replace("--managed-import-","--managed-")!="--managed-backup-channel",managedMode.Replace("--managed-import-","--managed-")=="--managed-live-recovery-channel",managedMode.StartsWith("--managed-import-",StringComparison.Ordinal));

        if(args is ["--backup-restore-operator","--recovery-rollback-session",var rollbackChannel,var rollbackProof,var rollbackService])
        {
            try
            {
                if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
                using var who=System.Security.Principal.WindowsIdentity.GetCurrent();
                var mailbox=ManualBackupChannel.Open(rollbackChannel,who.Name,true);using var lease=mailbox.AcquireOperatorLease();
                mailbox.RollbackInterruptedRecovery(rollbackProof,rollbackService);Console.WriteLine("Protected rollback verified; maintenance released. No blind retry.");return 0;
            }
            catch(Exception e){Console.Error.WriteLine("Rollback blocked; maintenance retained. Type="+e.GetType().Name);return 1;}
        }
        if(args.Length is 3 or 4&&args[0]=="--backup-restore-operator"&&args[1] is "--maintenance-initialize" or "--maintenance-session" or "--maintenance-release")
        {
            try
            {
                if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows operator required.");
                using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
                var channel=ManualBackupChannel.Open(args[2],identity.Name,true);
                // Request first; the managed listener then finishes its current job
                // and yields. No SQL/exclusion work before the global lease is held.
                RestoreMaintenanceState? requested=null;
                if(args[1]=="--maintenance-session")
                {
                    if(args.Length==3)requested=channel.RequestMaintenance();
                    else if(Guid.TryParseExact(args[3],"D",out var resume)&&resume!=Guid.Empty)
                    {
                        requested=channel.ReadMaintenance();
                        if(requested?.Id!=resume||requested.State is not ("Requested" or "Ready"))throw new InvalidOperationException("Exact pending maintenance ID required.");
                    }
                    else throw new InvalidOperationException("Invalid maintenance resume ID.");
                    Console.WriteLine("MAINTENANCE REQUESTED: "+requested.Id+". Waiting for operator handoff; no SQL authorized.");Console.Out.Flush();
                }
                using var operatorLease=AcquireMaintenanceOperator(channel,requested is not null);
                if(args[1]=="--maintenance-initialize"&&args.Length==3)
                {channel.InitializeMaintenance();Console.WriteLine("Maintenance initialized RELEASED. No SQL or database replacement.");return 0;}
                if(args[1]=="--maintenance-release"&&args.Length==4&&Guid.TryParseExact(args[3],"D",out var release)&&release!=Guid.Empty)
                {channel.ReleaseMaintenance(release);Console.WriteLine("Explicit coordination-only maintenance release recorded. No SQL.");return 0;}
                if(args[1]!="--maintenance-session")throw new InvalidOperationException("Invalid maintenance command.");
                var state=requested??throw new InvalidOperationException("Maintenance request missing.");
                Console.WriteLine("MAINTENANCE REQUESTED: "+state.Id+". Awaiting API drain; no SQL operation is authorized.");
                using var stop=new CancellationTokenSource();
                ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;stop.Cancel();};Console.CancelKeyPress+=cancel;
                try
                {
                    FileStream? access=null;var deadline=DateTimeOffset.UtcNow.AddMinutes(1);
                    try
                    {
                        while(!stop.IsCancellationRequested&&DateTimeOffset.UtcNow<deadline)
                        {access=channel.TryAcquireMaintenanceReady(state.Id);if(access is not null)break;stop.Token.WaitHandle.WaitOne(200);}
                        if(access is null)throw new InvalidOperationException("API drain not proved. Durable maintenance remains pending; no automatic release.");
                        Console.WriteLine("MAINTENANCE READY: "+state.Id+". Single enrolled API drained; exclusion lease held. Database replacement remains disabled. Ctrl+C retains durable maintenance.");
                        stop.Token.WaitHandle.WaitOne();return 0;
                    }
                    finally{access?.Dispose();}
                }
                finally{Console.CancelKeyPress-=cancel;}
            }
            catch(Exception e){Console.Error.WriteLine($"Maintenance BLOCKED; no automatic release/retry. Type={e.GetType().FullName}; HResult=0x{e.HResult:X8}");return 1;}
        }
        if(args is ["--backup-restore-operator",var channelMode,var channelRoot,var proofRoot,var sqlService]&&channelMode is "--backup-channel-session" or "--backup-and-validate-channel-session")
        {
            try
            {
                if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("Windows operator required.");
                using var identity=System.Security.Principal.WindowsIdentity.GetCurrent();
                var channel=ManualBackupChannel.Open(channelRoot,identity.Name,true);
                using var lease=channel.AcquireOperatorLease();using var stop=new CancellationTokenSource();
                ConsoleCancelEventHandler cancel=(_,e)=>{e.Cancel=true;stop.Cancel();};Console.CancelKeyPress+=cancel;
                try
                {
                    Console.WriteLine("BACKUP CHANNEL READY: this explicit operator session authorizes fresh authenticated application requests for DATABASE-ONLY backup. No restore/receipt or scheduled backups.");
                    if(channelMode=="--backup-and-validate-channel-session")Console.WriteLine("Uploaded file validation enabled: HEADERONLY / CHECKSUM / VERIFYONLY and isolated plan only. No database restore, CHECKDB or receipt.");
                    while(!stop.IsCancellationRequested)
                    {
                        // A restarted channel worker must not begin SQL jobs while durable
                        // maintenance is pending. Invalid/inaccessible state stops it closed.
                        if(channel.ReadMaintenance() is {State:"Requested" or "Ready"}){stop.Token.WaitHandle.WaitOne(1000);continue;}
                        var worked=channel.ProcessNext(proofRoot,(approval,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).ExecuteBackupOnly(proofRoot,sqlService,true,approval,progress),stop.Token);
                        if(channelMode=="--backup-and-validate-channel-session")worked=channel.ProcessRestoreNext((file,length,hash,progress)=>new SqlSandboxBackup(()=>new SqlConnection()).ValidateUploadedBackup(file,length,hash,proofRoot,sqlService,progress),stop.Token,e=>e is SqlException sql?sql.Number:null)||worked;
                        if(!worked)stop.Token.WaitHandle.WaitOne(1000);
                    }
                }
                finally{Console.CancelKeyPress-=cancel;}
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine($"Backup channel stopped without retry. Type={e.GetType().FullName}; HResult=0x{e.HResult:X8}");return 1;}
        }
        if(args is ["--backup-restore-operator","--backup-only-session",var root,var service])
        {
            try
            {
                var result=new SqlSandboxBackup(()=>new SqlConnection()).ExecuteBackupOnly(root,service,true,AwaitApproval);
                Console.WriteLine("DATABASE-ONLY: CHECKSUM / HEADERONLY / VERIFYONLY passed. No restore, CHECKDB or recovery receipt; external files are not included.");
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));return 0;
            }
            catch(Exception e)
            {
                // Provider messages can contain connection details; emit metadata only.
                Console.Error.WriteLine($"Backup-only failed; no automatic retry/cleanup. Type={e.GetType().FullName}; HResult=0x{e.HResult:X8}; SQL error={(e is SqlException sql?sql.Number.ToString():"n/a")}");return 1;
            }
        }
        if(args is ["--backup-restore-operator","--prepare-recovery-candidate",var candidateFile,var candidateHash,var candidateRoot,var candidateService])
        {
            try
            {
                if(!Path.IsPathFullyQualified(candidateFile)||!Path.GetExtension(candidateFile).Equals(".bak",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Explicit local backup file required.");
                var path=Path.GetFullPath(candidateFile);
                new SqlBackupPlan("Import",Path.GetDirectoryName(path)!,candidateService).Validate();
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("Reparse backup file refused.");
                using var input=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                var result=new SqlSandboxBackup(()=>new SqlConnection()).PrepareRecoveryCandidate(
                    input,input.Length,candidateHash,candidateRoot,candidateService,true,
                    step=>{Console.WriteLine("VERIFY "+step);Console.Out.Flush();});
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));return 0;
            }
            catch(Exception e)
            {
                Console.Error.WriteLine($"Isolated candidate failed; no automatic retry/cleanup. Type={e.GetType().FullName}; HResult=0x{e.HResult:X8}; SQL error={(e is SqlException sql?sql.Number.ToString():"n/a")}");return 1;
            }
        }
        if(args.Length==10&&args[1]=="--receipt-only-session")
        {
            try
            {
                var resume=new SqlReceiptResume(Guid.ParseExact(args[5],"N"),args[6],args[7],args[8],args[9]);
                var result=new SqlSandboxBackup(()=>new SqlConnection()).ExecuteReceiptOnly(new(args[2],args[3],args[4]),resume,true,AwaitApproval);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));return 0;
            }
            catch(Exception e){Console.Error.WriteLine("Receipt-only stopped; no automatic retry/cleanup: "+e.Message);return 1;}
        }
        if(args.Length==9&&args[1]=="--restore-only-session")
        {
            try
            {
                var resume=new SqlBackupResume(Guid.ParseExact(args[5],"N"),args[6],args[7],args[8]);
                var result=new SqlSandboxBackup(()=>new SqlConnection()).Execute(new(args[2],args[3],args[4]),true,AwaitApproval,resume);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));return 0;
            }
            catch(Exception e){Console.Error.WriteLine("Restore-only stopped; no automatic retry/cleanup: "+e.Message);return 1;}
        }
        if(args.Length is not (5 or 6)||args[1] is not ("--execute-approved" or "--approval-session"))
        {Console.WriteLine("اجرا نشد: مجوز جداگانهٔ backup، دیتابیس restore جدید و درج رسید لازم است.\n--backup-restore-operator --execute-approved Import|Sync|Correction <پوشه محافظت‌شده> <حساب واقعی سرویس SQL> [شناسه فاکتور برای Correction]\nDatabase-only (separate Backup approval; no restore/receipt): --backup-restore-operator --backup-only-session <protected-folder> <SQL-service-account>");return 2;}
        try
        {
            long? id=args.Length==6?long.Parse(args[5],System.Globalization.CultureInfo.InvariantCulture):null;
            var result=new SqlSandboxBackup(()=>new SqlConnection()).Execute(new(args[2],args[3],args[4],id),true,args[1]=="--approval-session"?AwaitApproval:null);
            Console.WriteLine("تأیید واقعی backup، restore جدا، CHECKDB و ثبت رسید کامل شد.");
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));return 0;
        }
        catch(Exception e){Console.Error.WriteLine("تأیید کامل نشد؛ تکرار یا پاک‌سازی خودکار انجام نشد. "+e.Message);return 1;}
    }
    private static IDisposable AcquireMaintenanceOperator(ManualBackupChannel channel,bool wait)
    {
        var until=DateTimeOffset.UtcNow.AddSeconds(wait?60:0);
        while(true)
        {
            try{return channel.AcquireOperatorLease();}
            catch(IOException e)when(wait&&ManualBackupChannel.IsMaintenanceSharingViolation(e)&&DateTimeOffset.UtcNow<until){Thread.Sleep(100);}
        }
    }
    private static void AwaitApproval(string stage,string folder)
    {
        var token=Guid.NewGuid().ToString("N");using var process=System.Diagnostics.Process.GetCurrentProcess();
        var pending=Path.Combine(folder,stage+".pending.json");
        var executable=process.MainModule!.FileName;
        using(var file=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            System.Text.Json.JsonSerializer.Serialize(file,new{stage,token,processId=process.Id,startTicks=process.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),executable,pendingAt=DateTimeOffset.UtcNow});
        using(var file=File.OpenRead(pending))Console.WriteLine("AWAITING "+stage+" approval: "+pending+" SHA256="+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)));
        Console.Out.Flush();var until=DateTimeOffset.UtcNow.AddMinutes(15);var allow=Path.Combine(folder,stage+".allow");
        while(!File.Exists(allow)){if(DateTimeOffset.UtcNow>=until)throw new TimeoutException("Separate "+stage+" approval timeout; no automatic retry.");Thread.Sleep(300);}
        if(ApprovalMarkerReader.Read(allow)!=token)throw new InvalidOperationException("Stage approval does not match this operation.");
        Console.WriteLine("APPROVED "+stage+"; executing only this stage until the next approval boundary.");Console.Out.Flush();
    }
}
