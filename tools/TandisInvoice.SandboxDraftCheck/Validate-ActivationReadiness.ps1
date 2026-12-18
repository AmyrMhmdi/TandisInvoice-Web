# One bounded isolated runtime/packaging validation. Never calls the active launcher or migration.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$project='D:\TandisInvoice-Web'
$out=Join-Path $project 'TestOutput\ActivationReadiness'
$build=Join-Path $out 'build'
$op=[Security.Principal.WindowsIdentity]::GetCurrent().Name
$apiIdentity=$env:COMPUTERNAME+'\TandisSandboxRunner'
$root=Join-Path $env:ProgramData ('TandisInvoice-ActivationCheck_'+[guid]::NewGuid().ToString('N'))
$checks=[Collections.Generic.List[string]]::new()
$server=$null;$worker=$null;$exclusion=$null;$operatorLease=$null;$credential=$null;$stage='provision isolated protected channel'
function Check([bool]$ok,[string]$message){if(!$ok){throw $message};$checks.Add($message);Write-Host ('PASS '+$message)}
function Wait-File([string]$path){$until=[DateTime]::UtcNow.AddSeconds(15);while(!(Test-Path -LiteralPath $path)){if([DateTime]::UtcNow -gt $until){throw ('Timeout: '+[IO.Path]::GetFileName($path))};Start-Sleep -Milliseconds 50}}
function New-ProtectedDirectory([string]$path,[string]$apiRights){
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false)
    $owner=([Security.Principal.NTAccount]::new($op)).Translate([Security.Principal.SecurityIdentifier]);$acl.SetOwner($owner)
    foreach($name in @('S-1-5-18','S-1-5-32-544',$owner.Value)){
        $sid=[Security.Principal.SecurityIdentifier]::new($name)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit',[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
    }
    $apiSid=([Security.Principal.NTAccount]::new($apiIdentity)).Translate([Security.Principal.SecurityIdentifier])
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($apiSid,[Security.AccessControl.FileSystemRights]::ReadAndExecute,[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit',[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
    if($apiRights -eq 'request'){
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($apiSid,[Security.AccessControl.FileSystemRights]'ReadAndExecute,Write,Synchronize',[Security.AccessControl.InheritanceFlags]::None,[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow))
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($apiSid,[Security.AccessControl.FileSystemRights]::Modify,[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit',[Security.AccessControl.PropagationFlags]::InheritOnly,[Security.AccessControl.AccessControlType]::Allow))
    }
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($path),$acl)
}
function Invoke-CheckTool([string]$mode,[int]$expected=0){
    & $script:exe --backup-restore-operator --activation-check $mode $root $op
    if($LASTEXITCODE -ne $expected){throw ('Isolated tool failed: '+$mode+' exit '+$LASTEXITCODE)}
}
function Start-IsolatedServer {
    $stopPath=Join-Path $root 'Requests\server.stop'
    if(Test-Path -LiteralPath $stopPath){Remove-Item -LiteralPath $stopPath}
    $args=@('--backup-restore-operator','--activation-check','serve',('"'+$root+'"'),('"'+$op+'"'))
    $started=Start-Process -FilePath $script:exe -ArgumentList $args -Credential $credential -LoadUserProfile -WindowStyle Hidden -WorkingDirectory (Split-Path $script:exe) -RedirectStandardOutput (Join-Path $root 'Results\server.out.log') -RedirectStandardError (Join-Path $root 'Results\server.err.log') -PassThru
    $until=[DateTime]::UtcNow.AddSeconds(15)
    while(@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -eq 5191).Count -eq 0){
        if($started.HasExited -or [DateTime]::UtcNow -gt $until){throw 'Isolated API did not start; inspect private server logs.'};Start-Sleep -Milliseconds 50
    }
    Wait-File (Join-Path $root ('Requests\server.started.'+$started.Id))
    return $started
}
function Stop-IsolatedServer($process){[IO.File]::WriteAllText((Join-Path $root 'Requests\server.stop'),'stop test host');if(!$process.WaitForExit(10000)){throw 'Isolated API graceful stop not complete; no force kill.'}}
function Request([string]$path,[string]$method='GET'){
    $message=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method),'http://127.0.0.1:5191'+$path)
    try{return $script:client.SendAsync($message).GetAwaiter().GetResult()}finally{$message.Dispose()}
}
try{
    if(@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -eq 5191).Count){throw 'Isolated port is already occupied; nothing stopped.'}
    New-ProtectedDirectory $root 'read';New-ProtectedDirectory (Join-Path $root 'Requests') 'request';New-ProtectedDirectory (Join-Path $root 'Results') 'read'
    $stage='stage schema025-compatible recovery-disabled rollback artifacts'
    $package=Join-Path $root 'RollbackPackage';New-ProtectedDirectory $package 'read'
    foreach($name in @('api','operator')){
        $destination=Join-Path $package $name;[void][IO.Directory]::CreateDirectory($destination)
        foreach($entry in Get-ChildItem -LiteralPath $build -Force){Copy-Item -LiteralPath $entry.FullName -Destination $destination -Recurse}
    }
    $front=Join-Path $project 'TestOutput\RecoveryCompletion\frontend'
    if(!(Test-Path -LiteralPath (Join-Path $front 'index.html'))){throw 'Verified frontend artifact missing.'}
    $index=(Get-Item -LiteralPath (Join-Path $front 'index.html')).LastWriteTimeUtc
    if(@(Get-ChildItem -LiteralPath (Join-Path $project 'src\TandisInvoice.Frontend\src') -Recurse -File | Where-Object {$_.Extension -in @('.ts','.tsx','.css') -and $_.LastWriteTimeUtc -gt $index}).Count){throw 'Frontend source is newer than the retained artifact; no redundant rebuild attempted.'}
    $frontDestination=Join-Path $package 'TandisInvoice.Frontend\dist';[void][IO.Directory]::CreateDirectory($frontDestination)
    foreach($entry in Get-ChildItem -LiteralPath $front -Force){Copy-Item -LiteralPath $entry.FullName -Destination $frontDestination -Recurse}
    foreach($name in @('api','operator')){
        $config=Get-Content -LiteralPath (Join-Path $package ($name+'\appsettings.Development.json')) -Raw|ConvertFrom-Json
        Check (!$config.Recovery.Enabled -and !$config.Recovery.AllowLiveCutover) ($name+' rollback configuration keeps recovery disabled')
    }
    $script:exe=Join-Path $package 'operator\TandisInvoice.SandboxDraftCheck.exe'
    # Load the same staged Infrastructure assembly; operator identity and real ACL guards stay enabled.
    Add-Type -Path (Join-Path $package 'operator\TandisInvoice.Core.dll')
    Add-Type -Path (Join-Path $package 'operator\TandisInvoice.Infrastructure.dll')
    $channel=[TandisInvoice.Infrastructure.Backup.ManualBackupChannel]::Open($root,$op,$true)
    $operatorLease=$channel.AcquireOperatorLease();$channel.InitializeMaintenance();$operatorLease.Dispose();$operatorLease=$null
    $stage='new reliable provenance proof (read-only active SQL; no business writes)'
    Invoke-CheckTool 'ledger'
    $checks.Add('source-linked numbering evidence sealed; contradictory evidence rejected without trusting MAX/Reconciled')
    $stage='packaged schema025 contract compatibility (readonly generated clone)'
    Invoke-CheckTool 'contracts';$checks.Add('rollback packaged API/operator contracts match readonly schema025 clone')
    $stage='real NTLM standard-user runtime and operator handoff'
    . (Join-Path $project 'tools\TandisInvoice.SandboxDraftCheck\SandboxRunnerCredential.ps1')
    $credential=Get-SandboxRunnerCredential
    $server=Start-IsolatedServer
    $handler=[Net.Http.HttpClientHandler]::new();$handler.UseDefaultCredentials=$true;$handler.UseProxy=$false;$handler.AllowAutoRedirect=$false
    $script:client=[Net.Http.HttpClient]::new($handler);$script:client.Timeout=[TimeSpan]::FromSeconds(30)
    $anonymousHandler=[Net.Http.HttpClientHandler]::new();$anonymousHandler.UseProxy=$false;$anonymous=[Net.Http.HttpClient]::new($anonymousHandler)
    try{$r=$anonymous.GetAsync('http://127.0.0.1:5191/').GetAwaiter().GetResult();Check ([int]$r.StatusCode -in @(401,403)) 'anonymous access denied by real Windows authentication';$r.Dispose()}finally{$anonymous.Dispose()}
    $r=Request '/';Check ([int]$r.StatusCode -eq 200) 'authenticated isolated API responds';$r.Dispose()
    $identity=Get-Content -LiteralPath (Join-Path $root 'Requests\server.identity.json') -Raw|ConvertFrom-Json
    Check ($identity.name -ieq $apiIdentity -and !$identity.administrator -and [int]$identity.processId -eq $server.Id) 'actual API identity is nonadministrator; operator Results writes were denied'
    $workerArgs=@('--backup-restore-operator','--activation-check','worker',('"'+$root+'"'),('"'+$op+'"'))
    $worker=Start-Process -FilePath $script:exe -ArgumentList $workerArgs -WindowStyle Hidden -RedirectStandardOutput (Join-Path $root 'Results\worker.out.log') -RedirectStandardError (Join-Path $root 'Results\worker.err.log') -PassThru
    Wait-File (Join-Path $root 'Results\worker.entered');Invoke-CheckTool 'probe-lease' 2
    $hold=$script:client.GetAsync('http://127.0.0.1:5191/api/sandbox/activation/hold');Wait-File (Join-Path $root 'Requests\hold.entered')
    $state=$channel.RequestMaintenance()
    Invoke-CheckTool 'probe-lease' 2
    Check (!$hold.IsCompleted) 'maintenance preserves the original in-flight request'
    $r=Request '/api/sandbox/activation/write' 'POST';Check ([int]$r.StatusCode -eq 503) 'maintenance blocks new writes before handlers';$r.Dispose()
    $r=Request '/api/sandbox/backup/recovery/readiness';Check ([int]$r.StatusCode -eq 503) 'no premature maintenance readiness while a request runs';$r.Dispose()
    [IO.File]::WriteAllText((Join-Path $root 'Requests\worker.release'),'complete isolated operator job')
    Check ($worker.WaitForExit(10000) -and $worker.ExitCode -eq 0) 'operator finishes work and yields its real process lease'
    $operatorLease=$channel.AcquireOperatorLease();Check (!$channel.WorkerReady()) 'retired heartbeat cannot authorize fresh backup requests'
    $exclusion=$channel.TryAcquireMaintenanceReady($state.Id);Check ($null -eq $exclusion) 'exclusive access is unavailable until the in-flight HTTP request ends'
    [IO.File]::WriteAllText((Join-Path $root 'Requests\hold.release'),'complete request')
    $held=$hold.GetAwaiter().GetResult();Check ([int]$held.StatusCode -eq 200) 'original request finishes without cancellation';$held.Dispose()
    $until=[DateTime]::UtcNow.AddSeconds(5)
    while($null -eq $exclusion -and [DateTime]::UtcNow -lt $until){$exclusion=$channel.TryAcquireMaintenanceReady($state.Id);if($null -eq $exclusion){Start-Sleep -Milliseconds 50}}
    Check ($null -ne $exclusion) 'drained ACK and exclusive operator access established'
    . (Join-Path $project 'tools\TandisInvoice.LocalHost\Common.ps1')
    . (Join-Path $project 'tools\TandisInvoice.LocalHost\Deployment.ps1')
    $script:AppUrl='http://127.0.0.1:5191/'
    Confirm-MaintenanceHttp $server.Id $state.Id;$checks.Add('launcher accepts only authenticated exact maintenance readiness')
    $rejected=$false;try{Confirm-MaintenanceHttp $server.Id ([guid]::NewGuid())}catch{$rejected=$true};Check $rejected 'launcher rejects a different maintenance ID'
    $firstPid=$server.Id;Stop-IsolatedServer $server;$server=$null
    $server=Start-IsolatedServer
    Confirm-MaintenanceHttp $server.Id $state.Id
    Check ($server.Id -ne $firstPid) 'replacement isolated API acknowledges the same pending maintenance'
    $rejected=$false;try{Confirm-MaintenanceHttp $firstPid $state.Id}catch{$rejected=$true};Check $rejected 'launcher rejects stale host identity'
    $r=Request '/api/sandbox/activation/write' 'POST';Check ([int]$r.StatusCode -eq 503) 'restart under maintenance keeps writes blocked';$r.Dispose()
    $exclusion.Dispose();$exclusion=$null;$channel.ReleaseMaintenance($state.Id)
    $r=Request '/api/sandbox/activation/write' 'POST';Check ([int]$r.StatusCode -eq 200) 'only explicit release restores ordinary request admission';$r.Dispose()
    Stop-IsolatedServer $server;$server=$null;$operatorLease.Dispose();$operatorLease=$null
    $stage='seal rollback package and validation evidence'
    $files=@(Get-ChildItem -LiteralPath $package -Recurse -File | ForEach-Object {[pscustomobject]@{Path=[IO.Path]::GetRelativePath($package,$_.FullName);SHA256=(Get-FileHash -LiteralPath $_.FullName).Hash}})
    $manifest=[pscustomobject]@{Kind='Schema025-compatible-recovery-disabled-fallback';Validated=$true;LiveRecoveryEnabled=$false;MigrationsExecuted=$false;BaselineRegistered=$false;Schema025Sha256='BDE7DE54880A7F74640D4F2192DCE8BCE9F5F95FE46A95EB7B5DDEC1A4518FCA';Files=$files}
    $manifestPath=Join-Path $package 'RollbackManifest.json';[IO.File]::WriteAllText($manifestPath,($manifest|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    $evidence=[pscustomobject]@{Passed=$true;Checks=$checks;IsolatedRoot=$root;RollbackPackage=$package;ManifestSha256=(Get-FileHash -LiteralPath $manifestPath).Hash;ActiveDatabaseModified=$false;Deployed=$false;LiveRecoveryEnabled=$false}
    [IO.File]::WriteAllText((Join-Path $out 'ActivationEvidence.json'),($evidence|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    Write-Host 'PASS activation-blocker batch; no live activation or deployment.'
}catch{
    [IO.File]::WriteAllText((Join-Path $out 'ActivationEvidence.json'),([pscustomobject]@{Passed=$false;Stage=$stage;Error=$_.Exception.Message;Checks=$checks;IsolatedRoot=$root;ActiveDatabaseModified=$false;Deployed=$false}|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    throw
}finally{
    if($exclusion){$exclusion.Dispose()};if($operatorLease){$operatorLease.Dispose()}
    if($server -and !$server.HasExited){[IO.File]::WriteAllText((Join-Path $root 'Requests\server.stop'),'stop isolated host');[void]$server.WaitForExit(10000)}
    if($worker -and !$worker.HasExited){[IO.File]::WriteAllText((Join-Path $root 'Requests\worker.release'),'finish isolated job');[void]$worker.WaitForExit(10000)}
    if($credential){$credential.Password.Dispose()};if(Get-Variable client -Scope Script -ErrorAction SilentlyContinue){$script:client.Dispose()}
}
