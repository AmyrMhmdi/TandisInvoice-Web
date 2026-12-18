param([string]$PinnedReleaseId,[string]$PinnedSource,[string]$PinnedArtifacts,[switch]$NoBuild,[guid]$MaintenanceId=[guid]::Empty,[switch]$EnableLiveRecovery,[switch]$CheckOnly,[switch]$NoBrowser,[switch]$EnableSandboxCorrection,[switch]$EnableRoutineCorrection,[switch]$EnableHistoricalSummaryImport,[switch]$EnableHistoricalTaxStatus,[switch]$EnableUnitDeactivation)
$ErrorActionPreference='Stop';$lock=$null;$exitCode=0
try{
    . "$PSScriptRoot\Common.ps1"
    . "$PSScriptRoot\Deployment.ps1"
    Assert-Launcher (!($EnableSandboxCorrection -and $EnableRoutineCorrection)) 'حالت اصلاح عادی و اصلاح با رسید را هم‌زمان انتخاب نکنید.'
    $lock=Enter-LauncherLock
    Assert-InstallationStartupReady
    Assert-SqlSourceContract
    if($EnableUnitDeactivation){
        $verified=@((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SqlSourceBaseline.json') -Raw|ConvertFrom-Json -DateKind String)|Where-Object {$_.Name -ceq '020_UnitDeactivation.sql' -and $_.SHA256 -ceq '8B61B551E651E8C4DF878224F1468E1395F81EBD0A12BE7B47026CADBEC94064'})
        Assert-Launcher ($verified.Count -eq 1) 'فعال‌سازی کنارگذاشتن واحد به ثبت تأییدشدهٔ migration 020 نیاز دارد.'
    }
    $source=Get-SourceVersion
    $release=$null
    $pinned=![string]::IsNullOrEmpty($PinnedReleaseId)
    Assert-Launcher ($pinned -or (!$PinnedSource -and !$PinnedArtifacts)) 'شناسهٔ نسخهٔ ثابت لازم است.'
    if($pinned){
        Assert-Launcher ([bool]$NoBuild) 'اجرای نسخهٔ ثابت به NoBuild نیاز دارد.'
        Assert-PinnedRelease ([pscustomobject]@{Manifest=@{ReleaseId=$PinnedReleaseId;Source=$PinnedSource;Artifacts=$PinnedArtifacts}}) $PinnedReleaseId $PinnedSource $PinnedArtifacts
        $release=Select-Release $PinnedSource
        Assert-PinnedRelease $release $PinnedReleaseId $PinnedSource $PinnedArtifacts
    }
    if($CheckOnly){Write-Host ('PASS: input checkpoint; source '+$source+'. No build, host, credential, browser or SQL access.');exit 0}
    if($EnableSandboxCorrection -or $EnableHistoricalSummaryImport){Assert-Launcher (Test-Path -LiteralPath 'C:\ProgramData\TandisInvoice-SandboxProofs' -PathType Container) 'پوشهٔ شواهد محافظت‌شده آماده نیست؛ هیچ میزبان قبلی متوقف نشد.'}
    $browserPath=if(!$NoBrowser){Find-LauncherBrowser}else{$null}
    $managed=Find-ManagedHost
    if(!$managed){Assert-Launcher (!(Test-LauncherPort)) 'پورت متعلق به میزبان ثبت‌شده نیست؛ هیچ فرایندی متوقف نشد.'}
    if(!$pinned){$release=Select-Release $source}
    if(!$release){
        Assert-Launcher (!$NoBuild) 'نسخهٔ مطابق و تأییدشده موجود نیست؛ build خودکار در حالت NoBuild انجام نمی‌شود.'
        $release=Build-Release $source
    }
    Set-ReleasePaths $release
    $reuse=$managed -and $managed.State.PSObject.Properties['ReleaseId'] -and $managed.State.ReleaseId -ceq $release.Manifest.ReleaseId -and $managed.State.Host.ImagePath -ieq $script:ApiPath
    $reuse=$reuse -and (Test-CorrectionProfileMatch $(if($managed){$managed.State}else{$null}) ([bool]$EnableSandboxCorrection) ([bool]$EnableRoutineCorrection) ([bool]$EnableHistoricalSummaryImport) ([bool]$EnableHistoricalTaxStatus) ([bool]$EnableUnitDeactivation))
    $reuse=$reuse -and $managed.State.PSObject.Properties['UnitManagementEnabled'] -and $managed.State.UnitManagementEnabled -eq $true
    if($reuse){if($MaintenanceId -ne [guid]::Empty){Confirm-MaintenanceHttp $managed.State.Host.ProcessId $MaintenanceId}else{Confirm-LauncherHttp -EnableHistoricalSummaryImport:([bool]$EnableHistoricalSummaryImport) -EnableHistoricalTaxStatus:([bool]$EnableHistoricalTaxStatus) -EnableUnitDeactivation:([bool]$EnableUnitDeactivation)};Write-Host 'نسخهٔ منبع و حالت اجرا با استقرار فعال برابر است؛ build یا restart لازم نیست.'}
    else{
        Assert-Launcher ((Get-SourceVersion) -ceq $source) 'منبع تغییر کرده است؛ نسخهٔ قبلی متوقف نشد. دوباره Run کنید.'
        if($managed){Complete-HostStop $managed}
        $until=[DateTime]::UtcNow.AddSeconds(5)
        while(Test-LauncherPort){Assert-Launcher ([DateTime]::UtcNow -lt $until) 'پورت پس از توقف آزاد نشد؛ میزبان دیگری متوقف نمی‌شود.';Start-Sleep -Milliseconds 200}
        $managed=Start-ReleaseHost $release -MaintenanceId $MaintenanceId -EnableCorrection:$EnableSandboxCorrection -EnableAtomicCorrection:$EnableRoutineCorrection -EnableHistoricalSummaryImport:$EnableHistoricalSummaryImport -EnableHistoricalTaxStatus:$EnableHistoricalTaxStatus -EnableUnitDeactivation:$EnableUnitDeactivation
        Write-LauncherJson (Join-Path $script:RuntimeRoot 'Deployment.json') @{ReleaseId=$release.Manifest.ReleaseId;Source=$release.Manifest.Source;ActivatedUtc=[DateTime]::UtcNow.ToString('o')}
    }
    if($MaintenanceId -eq [guid]::Empty){
        . "$PSScriptRoot\BackupWorker.ps1"
        Start-ManagedBackupWorker $release $managed -LiveRecovery:([bool]$EnableLiveRecovery)
    }
    Assert-Launcher ((Get-SourceVersion) -ceq $source) 'پس از استقرار، منبع دوباره تغییر کرد؛ نسخهٔ فعال جدیدترین منبع نیست. پس از پایان ویرایش Run کنید.'
    if($MaintenanceId -ne [guid]::Empty){Write-Host 'MAINTENANCE READY — نوشتن بسته است؛ اپراتور پس از آزادسازی صریح و بررسی کامل راه‌اندازی می‌شود.'}else{Write-Host ('READY '+$script:AppUrl+' — source '+$source.Substring(0,12))}
    Write-Host 'سرور بدون مهلت ۸ ساعته فعال می‌ماند؛ بستن مرورگر آن را خاموش نمی‌کند. برای توقف از Stop-TandisWeb.bat استفاده کنید.'
    if(!$NoBrowser -and $MaintenanceId -eq [guid]::Empty){
        $profile=Join-Path $script:RuntimeRoot 'BrowserProfile';Assert-LocalPath $profile
        [void](Start-Process -FilePath $browserPath -ArgumentList @(('--app='+$script:AppUrl),('--user-data-dir="'+$profile+'"'),'--no-first-run','--no-default-browser-check','--disable-background-mode') -PassThru)
    }
}catch{
    $exitCode=1;$message='اجرای تندیس ناموفق بود: '+$_.Exception.Message
    if(!$NoBrowser -and (Get-Command Show-LauncherMessage -ErrorAction SilentlyContinue)){Show-LauncherMessage $message $true}else{Write-Host $message}
}finally{if($lock){$lock.ReleaseMutex();$lock.Dispose()}}
exit $exitCode
