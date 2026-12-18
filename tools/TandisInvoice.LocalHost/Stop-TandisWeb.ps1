param([switch]$NonInteractive)
$ErrorActionPreference='Stop';$lock=$null;$exitCode=0
try{
    . "$PSScriptRoot\Common.ps1"
    . "$PSScriptRoot\Deployment.ps1"
    $lock=Enter-LauncherLock
    if(Test-Path -LiteralPath (Join-Path $script:ProjectRoot 'VMInstallation.json') -PathType Leaf){
        . (Join-Path $script:ProjectRoot 'VM-Contracts.ps1')
        Assert-VMIdentity
        $managed=Find-VMManagedHost
    }else{$managed=Find-ManagedHost}
    if(!$managed){
        Assert-Launcher (!(Test-LauncherPort)) 'پورت اشغال است ولی میزبانِ متعلق به پروژه تأیید نشد؛ هیچ فرایندی متوقف نشد.'
        $session=Read-LauncherSession
        if($session -and $session.State.OwnsHost){Complete-HostStop $session}
        Write-Host 'سرور پروژه قبلاً متوقف شده است.'
    }else{Complete-HostStop $managed}
}catch{
    $exitCode=1;$message='توقف امن تندیس انجام نشد: '+$_.Exception.Message
    if(!$NonInteractive -and (Get-Command Show-LauncherMessage -ErrorAction SilentlyContinue)){Show-LauncherMessage $message $true}else{Write-Host $message}
}finally{if($lock){$lock.ReleaseMutex();$lock.Dispose()}}
exit $exitCode
