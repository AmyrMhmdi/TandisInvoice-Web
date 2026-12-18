param([switch]$Register)
function Resolve-StartupSid([string]$Identity){
 try{
  if([string]::IsNullOrWhiteSpace($Identity) -or $Identity -match '[\r\n\x00*?\[\]@/]'){throw 'Invalid identity.'}
  if($Identity -match '^S-1-'){
   $sid=[Security.Principal.SecurityIdentifier]::new($Identity)
   [void]$sid.Translate([Security.Principal.NTAccount])
   return $sid.Value
  }
  if(!$Identity.Contains('\')){
   # Scheduler may return a short LOCAL account name. Never resolve it against an implicit domain.
   $users=@(Get-LocalUser -Name $Identity -ErrorAction Stop|Where-Object {$_.Name -ieq $Identity})
   if($users.Count -ne 1){throw 'Ambiguous local identity.'}
   return $users[0].SID.Value
  }
  if($Identity.StartsWith('.\')){$Identity=$env:COMPUTERNAME+$Identity.Substring(1)}
  if($Identity -notmatch '^[^\\]+\\[^\\]+$'){throw 'Qualified identity required.'}
  return ([Security.Principal.NTAccount]::new($Identity)).Translate([Security.Principal.SecurityIdentifier]).Value
 }catch{throw 'Startup principal SID resolution failed; no adoption or enable.'}
}
function Assert-StartupPrincipal($Task,[string]$OperatorIdentity,[string]$PinnedOperatorSid){
 $expected=Resolve-StartupSid $OperatorIdentity
 if($expected -cne $PinnedOperatorSid -or (Resolve-StartupSid $Task.Principal.UserId) -cne $expected -or $Task.Principal.LogonType -ne 'Password' -or $Task.Principal.RunLevel -ne 'Highest'){throw 'Startup principal SID/logon/run-level mismatch.'}
}
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$root='D:\TandisInvoice-Web'
. "$root\VM-Contracts.ps1"
Assert-VMIdentity -Elevated
if($PSScriptRoot -ine "$root\tools\TandisInvoice.LocalHost"){throw 'Run only the installed pinned helper.'}
$pins=Get-Content "$root\VMInstallation.json" -Raw|ConvertFrom-Json
foreach($entry in $pins.Files){
 $path=Assert-VMPath (Join-Path $root $entry.Path)
 if(!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash -LiteralPath $path).Hash -cne $entry.SHA256){throw 'Installed integrity pin mismatch.'}
}
$self=@($pins.Files|Where-Object Path -IEQ 'tools\TandisInvoice.LocalHost\AutomaticStartup.ps1')
if($self.Count -ne 1 -or $self[0].SHA256 -cne (Get-FileHash $PSCommandPath).Hash){throw 'Automatic startup helper must be installed and pinned.'}
. Import-VMLauncher
. (Join-Path $PSScriptRoot 'OptionalResources.ps1')
$installation=Get-InstallationProfile
$identity=Get-Content "$root\InstallationIdentity.json" -Raw|ConvertFrom-Json
$taskName='TandisInvoice-Web Startup'
if($Register){
 if(Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction SilentlyContinue){throw 'Startup task already exists; no replacement.'}
 $credential=Get-Credential -UserName $installation.OperatorIdentity -Message 'رمز حساب مسئول برای اجرای خودکار پس از روشن‌شدن سرور'
 if($null -eq $credential -or $credential.UserName -ine $installation.OperatorIdentity){throw 'Exact existing operator credential required.'}
 try{
  $pwsh=[Environment]::ProcessPath
  if([IO.Path]::GetFileName($pwsh) -ine 'pwsh.exe'){throw 'Register from PowerShell7.'}
  $action=New-ScheduledTaskAction -Execute $pwsh -Argument ('-NoProfile -NonInteractive -File "'+$PSCommandPath+'"') -WorkingDirectory $root
  $trigger=New-ScheduledTaskTrigger -AtStartup
  $trigger.Delay='PT30S'
  $settings=New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
  # Password-backed Task Scheduler logon, never S4U/SYSTEM/runner; no password in task arguments or files.
  Invoke-OptionalCreate 'StartupTask' 'Task' $taskName {
  Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Action $action -Trigger $trigger -Settings $settings -User $installation.OperatorIdentity -Password $credential.GetNetworkCredential().Password -RunLevel Highest -Description 'Pinned Tandis launcher; existing operator and separate runner; no cutover.' | Out-Null
  }
  $task=Get-ScheduledTask -TaskName $taskName -TaskPath '\'
  try{Assert-StartupPrincipal $task $installation.OperatorIdentity $identity.OperatorSid}catch{Disable-ScheduledTask -TaskName $taskName -TaskPath '\'|Out-Null;throw 'Task principal verification failed; task disabled.'}
 }finally{if($null -ne $credential){$credential.Password.Dispose();$credential=$null}}
 Write-Host 'Automatic startup registered; application not started. Verify reboot without login.'
 return
}
# Bounded readiness wait only; do not start SQL or replay/retry any application operation.
$deadline=[DateTime]::UtcNow.AddMinutes(2)
while((Get-Service -Name 'MSSQL$TANDIS_TEST').Status -ne 'Running'){
 if([DateTime]::UtcNow -ge $deadline){throw 'SQL service not ready; startup stopped.'}
 Start-Sleep -Seconds 2
}
& "$root\Start-VM.ps1" -PackageInventorySha256 $pins.PackageInventorySha256
if(!$?){throw 'Pinned startup failed.'}
$managed=Find-VMManagedHost
if(!$managed -or !$managed.State.OwnsHost -or !(Test-LauncherProcess $managed.State.Host)){throw 'Verified managed host missing.'}
# Keep the scheduled action alive with the verified child. Normal graceful stop ends it without a restart loop.
while(Test-LauncherProcess $managed.State.Host){Start-Sleep -Seconds 5}
