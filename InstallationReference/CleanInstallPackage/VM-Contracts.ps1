# Package-only adapter; existing launcher functions own process and security behavior.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
function Assert-VMIdentity([switch]$Elevated,[switch]$CleanInstall) {
 if(!$IsWindows -or $PSVersionTable.PSVersion -lt [version]'7.6'){throw 'Windows/PowerShell7.6 required.'}
 $who=[Security.Principal.WindowsIdentity]::GetCurrent()
 if(!$who.IsAuthenticated -or $who.Name -ieq ($env:COMPUTERNAME+'\TandisSandboxRunner') -or $who.Name.Contains("'")){throw 'Independent authenticated operator required.'}
 if($CleanInstall){
  if(Test-Path 'D:\TandisInvoice-Web'){throw 'Clean target must not exist.'}
 }else{
  $path='D:\TandisInvoice-Web\InstallationIdentity.json'
  $pins=Get-Content 'D:\TandisInvoice-Web\VMInstallation.json' -Raw|ConvertFrom-Json
  $rows=@($pins.Files|Where-Object Path -CEQ 'InstallationIdentity.json')
  if($rows.Count -ne 1 -or (Get-FileHash $path).Hash -cne $rows[0].SHA256){throw 'Installed identity pin mismatch.'}
  $identity=Get-Content $path -Raw|ConvertFrom-Json
  if($identity.Machine -ine $env:COMPUTERNAME -or $identity.OperatorSid -cne $who.User.Value -or $identity.Operator -ine $who.Name){throw 'Exact installed machine/operator required.'}
 }
 if(($Elevated -or $CleanInstall) -and !([Security.Principal.WindowsPrincipal]::new($who)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Elevated independent operator required.'}
}
function Assert-VMPath([string]$Path) {
    if($Path -notmatch '^[A-Za-z]:\\' -or $Path -match '["\r\n\x00]' -or $Path.Substring(2).Contains(':')){throw 'Local absolute path required.'}
    $full=[IO.Path]::GetFullPath($Path)
    if([IO.DriveInfo]::new([IO.Path]::GetPathRoot($full)).DriveType -ne 'Fixed'){throw 'Local fixed disk required.'}
    for($p=$full;$p;$p=Split-Path -Parent $p){if((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Redirected path refused.'}}
    return $full
}
function Read-VMPackage([string]$Root,[string]$InventorySha256) {
    $rootPath=Assert-VMPath $Root
    $inventory=Join-Path $rootPath 'PackageHashes.json'
    if((Get-FileHash -LiteralPath $inventory).Hash -cne $InventorySha256){throw 'Package inventory pin mismatch.'}
    $entries=@(Get-Content -LiteralPath $inventory -Raw|ConvertFrom-Json)
    $trees=@('api','operator','frontend','configuration','existing-tools','sql')
    $rootFiles=@('README.txt','PackageStatus.json','Install-VM.ps1','Start-VM.ps1','VM-Contracts.ps1','Provision-ProofRoot.ps1','FinalCorrectionsProvenance.json')
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($entry in $entries){
        if(($entry.Path -notmatch '^(api|operator|frontend|configuration|existing-tools|sql)/' -and $entry.Path -cnotin $rootFiles) -or $entry.Path -match '(^|/)\.\.?(/|$)|[:\\"\r\n]' -or !$seen.Add($entry.Path)){throw 'Unsafe or duplicate inventory entry.'}
        if($entry.SHA256 -cnotmatch '^[A-F0-9]{64}$' -or $entry.Length -lt 0){throw 'Invalid inventory hash/length.'}
        $path=Assert-VMPath (Join-Path $rootPath $entry.Path)
        $item=Get-Item -LiteralPath $path
        if($item.PSIsContainer -or $item.Length -ne $entry.Length -or (Get-FileHash -LiteralPath $path).Hash -cne $entry.SHA256){throw ('Package mismatch: '+$entry.Path)}
    }
    foreach($name in $rootFiles){if(!$seen.Contains($name)){throw ('Required inventory entry missing: '+$name)}}
    foreach($name in $trees){if(!(Test-Path -LiteralPath (Join-Path $rootPath $name) -PathType Container)){throw 'Required payload tree missing.'}}
    # Inventory covers the entire package except itself (its SHA256 is supplied separately).
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($rootPath)
    while($pending.Count){foreach($item in Get-ChildItem -LiteralPath $pending.Pop() -Force){
        [void](Assert-VMPath $item.FullName)
        if($item.PSIsContainer){
            if($item.Parent.FullName -eq $rootPath -and $item.Name -cnotin $trees){throw 'Unexpected package directory.'}
            $pending.Push($item.FullName)
        }elseif($item.FullName -ine $inventory -and !$seen.Contains([IO.Path]::GetRelativePath($rootPath,$item.FullName).Replace('\','/'))){throw 'Unlisted package file.'}
    }}
    return $entries
}
function New-VMDirectory([string]$Path,[string]$RunnerSid='', [ValidateSet('Read','Request')][string]$Access='Read') {
    function Assert-VMDirectoryAcl($Actual,$Expected) {
        # Windows may supply a primary group and reorder equivalent ACEs. Compare
        # owner and the complete protected, canonical DACL, not descriptor text.
        $sidType=[Security.Principal.SecurityIdentifier]
        if($Actual.GetOwner($sidType).Value -cne $Expected.GetOwner($sidType).Value -or
           !$Actual.AreAccessRulesProtected -or !$Expected.AreAccessRulesProtected -or
           !$Actual.AreAccessRulesCanonical -or !$Expected.AreAccessRulesCanonical){throw 'Private ACL owner/protection/canonical rules differ; retain for inspection.'}
        $sets=@()
        foreach($descriptor in @($Expected,$Actual)){
            $raw=[Security.AccessControl.RawSecurityDescriptor]::new($descriptor.GetSecurityDescriptorBinaryForm(),0)
            $rules=@($descriptor.GetAccessRules($true,$true,$sidType))
            if($null -eq $raw.DiscretionaryAcl -or $raw.DiscretionaryAcl.Count -ne $rules.Count){throw 'Unexpected private ACL entries; retain for inspection.'}
            foreach($ace in $raw.DiscretionaryAcl){
                if($ace -isnot [Security.AccessControl.CommonAce] -or $ace.IsCallback -or
                   $ace.AceType -notin @([Security.AccessControl.AceType]::AccessAllowed,[Security.AccessControl.AceType]::AccessDenied) -or
                   (([int]$ace.AceFlags -band (-bnot 31)) -ne 0)){throw 'Unsupported private ACL entry; retain for inspection.'}
            }
            $keys=@($rules|ForEach-Object {
                $_.IdentityReference.Value+'|'+[int64]$_.FileSystemRights+'|'+[int]$_.AccessControlType+'|'+
                [int]$_.InheritanceFlags+'|'+[int]$_.PropagationFlags+'|'+[int]$_.IsInherited
            }|Sort-Object -CaseSensitive)
            $sets+= ,$keys
        }
        if($sets[0].Count -ne $sets[1].Count -or ($sets[0] -join "`n") -cne ($sets[1] -join "`n")){throw 'Private ACL permissions differ; retain for inspection.'}
    }
    $path=Assert-VMPath $Path
    if(Test-Path -LiteralPath $path){throw ('Destination exists; no adoption or ACL repair: '+$path)}
    $owner=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false);$acl.SetOwner($owner)
    $inherit=[Security.AccessControl.InheritanceFlags]'ContainerInherit,ObjectInherit'
    foreach($value in @($owner.Value,'S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($value),'FullControl',$inherit,'None','Allow'))}
    if($RunnerSid){
        $sid=[Security.Principal.SecurityIdentifier]::new($RunnerSid)
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'ReadAndExecute',$inherit,'None','Allow'))
        if($Access -eq 'Request'){
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'ReadAndExecute,Write,Synchronize','None','None','Allow'))
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'Modify',$inherit,'InheritOnly','Allow'))
        }
    }
    [void][IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($path),$acl)
    Assert-VMDirectoryAcl (Get-Acl -LiteralPath $path) $acl
}
function Invoke-VMSql([string]$Database,[string]$Query='', [string]$InputFile='') {
    $arguments=@('-S','lpc:.\TANDIS_TEST','-E','-C','-I','-b','-V','16','-r','1','-f','65001','-l','15','-d',$Database)
    if($InputFile){$arguments+=@('-i',$InputFile)}else{$arguments+=@('-Q',$Query)}
    & $script:Sqlcmd @arguments
    if($LASTEXITCODE -ne 0){throw 'SQL failed; retain the partial installation. No retry, reset or deletion.'}
}
function Assert-VMCopied($Entries,[string]$Prefix,[string]$Destination) {
    foreach($entry in $Entries|Where-Object {$_.Path.StartsWith($Prefix+'/',[StringComparison]::Ordinal)}){
        $path=Assert-VMPath (Join-Path $Destination $entry.Path.Substring($Prefix.Length+1))
        if((Get-Item -LiteralPath $path).Length -ne $entry.Length -or (Get-FileHash -LiteralPath $path).Hash -cne $entry.SHA256){throw 'Copied payload differs from the pinned package.'}
    }
}
function Import-VMLauncher {
    . 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\Common.ps1'
    . 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\Deployment.ps1'
    . 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\BackupWorker.ps1'
}
function Find-VMManagedHost {
    $session=Read-LauncherSession
    $live=$session -and $session.State.OwnsHost -and $session.State.Host -and (Test-LauncherProcess $session.State.Host)
    foreach($process in @(Get-CimInstance Win32_Process -Filter "Name='TandisInvoice.Api.exe'"|Where-Object {$_.ExecutablePath -and $_.ExecutablePath.StartsWith($script:ProjectRoot+'\',[StringComparison]::OrdinalIgnoreCase)})){
        Assert-Launcher ($live -and $process.ProcessId -eq $session.State.Host.ProcessId) 'میزبان بدون شواهد مالکیت پیدا شد؛ هیچ فرایندی متوقف نشد.'
    }
    if($live){Assert-RunnerOwner $session.State.Host;return $session}
    return $null
}
function New-VMRecoveryProfile([bool]$Enabled) {
    return [pscustomobject]@{Version=1;Enabled=$Enabled;AllowLiveCutover=$Enabled}
}
function Assert-VMRecoveryProfile($Profile,$Api,$Operator) {
    if($null -eq $Profile -or $Profile.Version -ne 1 -or $Profile.Enabled -isnot [bool] -or $Profile.AllowLiveCutover -isnot [bool] -or $Profile.Enabled -ne $Profile.AllowLiveCutover){throw 'Invalid pinned recovery profile.'}
    foreach($config in @($Api,$Operator)){
        if($config.Recovery.Enabled -isnot [bool] -or $config.Recovery.AllowLiveCutover -isnot [bool] -or $config.Recovery.Enabled -ne $Profile.Enabled -or $config.Recovery.AllowLiveCutover -ne $Profile.AllowLiveCutover){throw 'Recovery configuration differs from pinned profile.'}
        if($Profile.Enabled -and ($config.ManualBackup.Enabled -ne $true -or $config.ManualRestoreValidation.Enabled -ne $true)){throw 'Recovery requires the existing backup/upload validation channel.'}
    }
}
