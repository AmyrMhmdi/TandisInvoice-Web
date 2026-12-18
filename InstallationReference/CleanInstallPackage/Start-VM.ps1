param([Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$PackageInventorySha256)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'VM-Contracts.ps1')
Assert-VMIdentity
if($PSScriptRoot -ine 'D:\TandisInvoice-Web'){throw 'Run the installed entry point in D:\TandisInvoice-Web.'}
$target=Assert-VMPath $PSScriptRoot
$pin=Get-Content -LiteralPath (Join-Path $target 'VMInstallation.json') -Raw|ConvertFrom-Json -AsHashtable
if($pin.PackageInventorySha256 -cne $PackageInventorySha256 -or $pin.Source -cne $PackageInventorySha256){throw 'Installation package pin mismatch.'}
foreach($entry in $pin.Files){
    $path=Assert-VMPath (Join-Path $target $entry.Path)
    if(!$path.StartsWith($target+'\',[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash -LiteralPath $path).Hash -cne $entry.SHA256){throw 'Installed helper/configuration changed; stop.'}
}
. Import-VMLauncher
$lock=Enter-LauncherLock
try{
    Assert-InstallationStartupReady
    $installation=Get-InstallationProfile
    $release=Select-Release $pin.Source
    Assert-PinnedRelease $release $pin.ReleaseId $pin.Source $pin.Artifacts
    Set-ReleasePaths $release
    $config=Get-Content -LiteralPath (Join-Path $release.Folder 'api\appsettings.Development.json') -Raw|ConvertFrom-Json -AsHashtable
    $operatorConfig=Get-Content -LiteralPath (Join-Path $release.Folder 'operator\appsettings.Development.json') -Raw|ConvertFrom-Json -AsHashtable
    Assert-VMRecoveryProfile $pin.RecoveryProfile $config $operatorConfig
    Assert-HistoricalImportProfile $pin.HistoricalImportProfile $config $operatorConfig $installation.ProofRoot
    $imports=$pin.HistoricalImportProfile.Enabled
    $managed=Find-VMManagedHost
    if($managed){
        Assert-Launcher ($managed.State.ReleaseId -ceq $pin.ReleaseId -and $managed.State.Source -ceq $pin.Source -and $managed.State.Host.ImagePath -ieq $script:ApiPath -and (Test-CorrectionProfileMatch $managed.State $false $true $imports $true $false)) 'نشست فعال با نصب ثابت یکسان نیست؛ توقف یا جایگزینی انجام نشد.'
        Confirm-LauncherHttp -EnableHistoricalSummaryImport $imports -EnableHistoricalTaxStatus $true
    }else{
        Assert-Launcher (!(Test-LauncherPort)) 'پورت اشغال است؛ هیچ فرایندی متوقف نشد.'
        $managed=Start-ReleaseHost $release -EnableAtomicCorrection -EnableHistoricalTaxStatus -EnableHistoricalSummaryImport:$imports
    }
    Start-ManagedBackupWorker $release $managed -LiveRecovery:($pin.RecoveryProfile.AllowLiveCutover)
    Write-Host ('آماده: '+$script:AppUrl+' — بازیابی: '+$pin.RecoveryProfile.Enabled+'؛ هر بازیابی به تأیید جداگانه نیاز دارد.')
}finally{$lock.ReleaseMutex();$lock.Dispose()}
