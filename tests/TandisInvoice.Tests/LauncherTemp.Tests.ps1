# Offline source/ACL tests only; no registry, credentials, probes, host or filesystem mutation.
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$deployment=Join-Path $root 'tools\TandisInvoice.LocalHost\Deployment.ps1'
$startup=Join-Path $root 'tools\TandisInvoice.LocalHost\Run-TandisWeb.ps1'
$source=[IO.File]::ReadAllText($deployment);$run=[IO.File]::ReadAllText($startup)
function Assert-Launcher($Condition,[string]$Message){if(!$Condition){throw $Message}}
function Reject([scriptblock]$Action){$rejected=$false;try{& $Action}catch{$rejected=$true};Assert-Launcher $rejected 'Unsafe input accepted.'}
$tokens=$null;$errorsFound=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($deployment,[ref]$tokens,[ref]$errorsFound)
Assert-Launcher (!$errorsFound.Count) 'Deployment syntax invalid.'
foreach($name in @('Assert-RunnerTempAcl','Assert-PinnedRelease')){
    $definition=$ast.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($definition.Extent.Text))
}
$null=[Management.Automation.Language.Parser]::ParseFile($startup,[ref]$tokens,[ref]$errorsFound)
Assert-Launcher (!$errorsFound.Count) 'Startup syntax invalid.'
$runner='S-1-5-21-111-222-333-1001'
function New-AclFixture([string]$Owner){
    $acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetOwner([Security.Principal.SecurityIdentifier]::new($Owner))
    foreach($sid in @($runner,'S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),[Security.AccessControl.FileSystemRights]::FullControl,[Security.AccessControl.AccessControlType]::Allow))}
    return ,$acl
}
foreach($right in @('Read','ReadAndExecute','ExecuteFile')){
    $acl=New-AclFixture 'S-1-5-32-544'
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-15-3-1'),[Security.AccessControl.FileSystemRights]$right,[Security.AccessControl.AccessControlType]::Allow))
    Assert-RunnerTempAcl $acl $runner @($runner) $false $false
}
Assert-RunnerTempAcl (New-AclFixture $runner) $runner @($runner) $true $true
foreach($right in @('Write','Delete','DeleteSubdirectoriesAndFiles','ChangePermissions','TakeOwnership')){
    $acl=New-AclFixture $runner
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-1-0'),[Security.AccessControl.FileSystemRights]$right,[Security.AccessControl.AccessControlType]::Allow))
    Reject {Assert-RunnerTempAcl $acl $runner @($runner) $true $true}
}
Reject {Assert-RunnerTempAcl (New-AclFixture 'S-1-1-0') $runner @($runner) $false $false}
$release=[pscustomobject]@{Manifest=@{ReleaseId=('a'*32);Source=('B'*64);Artifacts=('C'*64)}}
Assert-PinnedRelease $release ('a'*32) ('B'*64) ('C'*64)
Reject {Assert-PinnedRelease $null ('a'*32) ('B'*64) ('C'*64)}
Reject {Assert-PinnedRelease $release ('d'*32) ('B'*64) ('C'*64)}
Reject {Assert-PinnedRelease $release ('a'*32) ('D'*64) ('C'*64)}
Reject {Assert-PinnedRelease $release ('a'*32) ('B'*64) ('D'*64)}
foreach($text in @('$launchOptions.Environment.ASPNETCORE_TEMP=Get-RunnerPrivateTemp $credential','$startParameters.Environment=$launchOptions.Environment','-Credential $credential -LoadUserProfile','ProfileList','ReparsePoint')){Assert-Launcher ($source.Contains($text)) ('Missing guard: '+$text)}
foreach($text in @('if(!$pinned){$release=Select-Release $source}','Assert-Launcher (!$NoBuild)','Assert-PinnedRelease $release','Source=$release.Manifest.Source','Confirm-MaintenanceHttp','Start-ManagedBackupWorker')){Assert-Launcher ($run.Contains($text)) ('Missing pinned startup guard: '+$text)}
Assert-Launcher ($source -notmatch 'Start-Process[^\r\n]*-ExpectedSid|\$env:ASPNETCORE_TEMP\s*=|Set-Acl') 'Probe/global environment/ACL mutation introduced.'
'PASS: offline Temp ACL, child-only environment and pinned/no-build guards.'
