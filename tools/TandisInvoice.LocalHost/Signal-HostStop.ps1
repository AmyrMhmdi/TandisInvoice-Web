param([Parameter(Mandatory)][int]$ProcessId,[Parameter(Mandatory)][string]$ImagePath,[Parameter(Mandatory)][string]$StartFileTime,[Parameter(Mandatory)][string]$DiagnosticPath)
$ErrorActionPreference='Stop';$clock=[Diagnostics.Stopwatch]::StartNew();$stage='load-common';$logValidated=$false
function Record([string]$Text){[IO.File]::AppendAllText($DiagnosticPath,([DateTime]::UtcNow.ToString('O')+' '+$Text+"`r`n"))}
try{
    . "$PSScriptRoot\Common.ps1"
    Assert-LocalPath $DiagnosticPath
    if((Split-Path -Parent $DiagnosticPath) -ine $script:RuntimeRoot -or (Split-Path -Leaf $DiagnosticPath) -cnotmatch '^Stop-[a-f0-9]{32}\.log\.signal$'){throw 'Invalid stop diagnostic path.'}
    $logValidated=$true
    Record ('phase=common-loaded elapsedMs='+$clock.ElapsedMilliseconds+' processAgeMs='+[int]([DateTime]::UtcNow-[Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime()).TotalMilliseconds)
    $identity=[pscustomobject]@{ProcessId=$ProcessId;ImagePath=$ImagePath;StartFileTime=$StartFileTime}
    . "$PSScriptRoot\Deployment.ps1"
    Record ('phase=deployment-loaded elapsedMs='+$clock.ElapsedMilliseconds)
    Record ('phase=identity-owner-begin elapsedMs='+$clock.ElapsedMilliseconds)
    $stage='identity-owner';Assert-ManagedIdentity $identity;Assert-RunnerOwner $identity
    Record ('phase=identity-owner-end elapsedMs='+$clock.ElapsedMilliseconds)
    $stage='native-signal'
    # A .NET delegate writes independently of console handles and PowerShell callbacks.
    Record ('phase=native-signal-begin elapsedMs='+$clock.ElapsedMilliseconds)
    $writer=[IO.StreamWriter]::new($DiagnosticPath,$true);$writer.AutoFlush=$true
    try{
        $trace=[Action[string]][Delegate]::CreateDelegate([Action[string]],$writer,'WriteLine')
        [TandisLocal.Native]::SignalStop($ProcessId,$ImagePath,$StartFileTime,$trace)
    }finally{$writer.Dispose()}
    Record ('phase=native-signal-and-writer-dispose-end elapsedMs='+$clock.ElapsedMilliseconds)
    Record ('helper-result=success elapsedMs='+$clock.ElapsedMilliseconds)
}catch{
    try{if($logValidated){for($e=$_.Exception;$null -ne $e;$e=$e.InnerException){Record ('stage='+$stage+' type='+$e.GetType().FullName+' hresult='+$e.HResult+' native='+$(if($e -is [ComponentModel.Win32Exception]){$e.NativeErrorCode}else{'n/a'})+' elapsedMs='+$clock.ElapsedMilliseconds)}}}catch{}
    exit 1
}
