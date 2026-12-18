function Start-ManagedBackupWorker($Release,$Session,[bool]$LiveRecovery=$false){
    $config=Get-Content -LiteralPath (Join-Path $Release.Folder 'api\appsettings.Development.json') -Raw|ConvertFrom-Json
    if(!$config.ManualBackup.Enabled){return}
    $installation=Get-InstallationProfile
    $config.ManualBackup.ChannelRoot=$installation.ChannelRoot
    $config.ManualBackup.OperatorIdentity=$installation.OperatorIdentity
    Assert-Launcher ([Security.Principal.WindowsIdentity]::GetCurrent().Name -ieq $config.ManualBackup.OperatorIdentity) 'راه‌انداز باید با حساب اپراتور پشتیبان اجرا شود؛ هیچ مجوزی تغییر نکرد.'
    Assert-RunnerOwner $Session.State.Host
    $hostProcess=Get-Process -Id $Session.State.Host.ProcessId
    $ticks=$hostProcess.StartTime.ToUniversalTime().Ticks
    $exe=Join-Path $Release.Folder 'operator\TandisInvoice.SandboxDraftCheck.exe';Assert-LocalPath $exe
    $mode='--managed-backup-channel'
    if($config.PSObject.Properties['Recovery'] -and $config.Recovery.Enabled){$mode=if($LiveRecovery -and $config.Recovery.AllowLiveCutover){'--managed-live-recovery-channel'}else{'--managed-recovery-channel'}}
    Assert-Launcher (!$LiveRecovery -or $mode -ceq '--managed-live-recovery-channel') 'فعال‌سازی بازیابی زنده به تنظیم تأییدشده و سوئیچ صریح نیاز دارد.'
    $baseMode=$mode
    $imports=$Session.State.PSObject.Properties['HistoricalSummaryImportEnabled'] -and $Session.State.HistoricalSummaryImportEnabled
    if($imports){$mode=$mode.Replace('--managed-','--managed-import-')}
    $arguments=@('--backup-restore-operator',$mode,('"'+$config.ManualBackup.ChannelRoot+'"'),('"'+$installation.ProofRoot+'"'),('"'+$installation.SqlServiceIdentity+'"'),[string]$hostProcess.Id,[string]$ticks)
    $worker=Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru -WorkingDirectory (Split-Path $exe) -RedirectStandardOutput (Join-Path $Session.Folder 'BackupWorker.out.log') -RedirectStandardError (Join-Path $Session.Folder 'BackupWorker.err.log')
    $until=[DateTime]::UtcNow.AddSeconds(15)
    do{
        $ready=Join-Path $config.ManualBackup.ChannelRoot 'Results\worker-ready.json'
        if(Test-Path -LiteralPath $ready){
            $value=Get-Content -LiteralPath $ready -Raw|ConvertFrom-Json -DateKind String
            $age=([DateTimeOffset]::UtcNow-[DateTimeOffset]::Parse($value.at)).TotalSeconds
            $importReady=!$imports
            $importPath=Join-Path $config.ManualBackup.ChannelRoot 'Results\import-worker-ready.json'
            if($imports -and (Test-Path -LiteralPath $importPath)){
                $importValue=Get-Content -LiteralPath $importPath -Raw|ConvertFrom-Json -DateKind String
                $importAge=([DateTimeOffset]::UtcNow-[DateTimeOffset]::Parse($importValue.at)).TotalSeconds
                $importReady=$importValue.hostId -eq $hostProcess.Id -and $importValue.ticks -eq $ticks -and $importAge -ge -2 -and $importAge -lt 10
            }
            if($importReady -and $value.hostId -eq $hostProcess.Id -and $value.hostStartTicks -eq $ticks -and $age -ge -2 -and $age -lt 10 -and ($baseMode -ceq '--managed-backup-channel' -or ($value.PSObject.Properties['recovery'] -and $value.recovery -and ($baseMode -cne '--managed-live-recovery-channel' -or $value.live)))){Write-Host 'اپراتور پشتیبان آماده است؛ فقط درخواست دستی پردازش می‌شود.';return}
        }
        Assert-Launcher (!$worker.HasExited -or $worker.ExitCode -eq 0) 'اپراتور آماده نشد؛ احتمال نشست دستی قبلی یا خطای دسترسی وجود دارد. هیچ فرایندی متوقف نشد.'
        Start-Sleep -Milliseconds 300
    }while([DateTime]::UtcNow -lt $until)
    throw 'آمادگی اپراتور در زمان مجاز تأیید نشد؛ پشتیبان تازه ثبت نمی‌شود.'
}
