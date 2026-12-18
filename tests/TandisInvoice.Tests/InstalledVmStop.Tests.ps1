param([Parameter(Mandatory)][string]$VMContractsPath,[Parameter(Mandatory)][string]$OutputRoot)
# Offline AST/mocked-process regression only; never load credentials or signal a real process.
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$project=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$checks=[Collections.Generic.List[string]]::new()
function Check([bool]$ok,[string]$name){if(!$ok){throw $name};$checks.Add($name)}
function Reject([scriptblock]$action,[string]$name){$blocked=$false;try{& $action|Out-Null}catch{$blocked=$true};Check $blocked $name}
function Parse([string]$path){$tokens=$null;$errors=$null;$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors);if($errors.Count){throw 'Script syntax invalid.'};return $ast}
$stop=Parse (Join-Path $project 'tools\TandisInvoice.LocalHost\Stop-TandisWeb.ps1')
$deployment=Parse (Join-Path $project 'tools\TandisInvoice.LocalHost\Deployment.ps1')
$contracts=Parse $VMContractsPath
# Select by source extent; no production top-level statements are executed.
$dispatch=$stop.Find({param($n)$n -is [Management.Automation.Language.IfStatementAst] -and $n.Extent.Text.StartsWith('if(Test-Path -LiteralPath (Join-Path $script:ProjectRoot')},$true)
Check ($null -ne $dispatch) 'Installed VM dispatch exists'
$script:ProjectRoot=$OutputRoot
[void][IO.Directory]::CreateDirectory($OutputRoot)
[IO.File]::WriteAllText((Join-Path $OutputRoot 'VM-Contracts.ps1'),'$script:ImportedVmContracts=$true')
function Test-Path {param($LiteralPath,$PathType) return $script:Installed}
function Assert-VMIdentity {$script:IdentityChecked=$true}
function Find-VMManagedHost {return 'VM-owned-session'}
function Find-ManagedHost {throw 'Legacy lookup reached'}
$script:Installed=$true;$script:ImportedVmContracts=$false;$script:IdentityChecked=$false
. ([scriptblock]::Create($dispatch.Extent.Text))
Check ($managed -ceq 'VM-owned-session' -and $script:ImportedVmContracts -and $script:IdentityChecked) 'Installed shutdown uses VM contracts and identity gate without LegacyHost.json'
$script:Installed=$false
Reject {. ([scriptblock]::Create($dispatch.Extent.Text))} 'Non-VM path retains existing legacy lookup'
$script:ProjectRoot=$project;$script:Releases=Join-Path $project '.local\TandisWebLauncher\releases'
foreach($name in @('Assert-ManagedIdentity','Assert-RunnerOwner')){
    $fn=$deployment.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($fn.Extent.Text))
}
$fn=$contracts.Find({param($n)$n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Find-VMManagedHost'},$true)
. ([scriptblock]::Create($fn.Extent.Text))
function Assert-Launcher([bool]$Condition,[string]$Message){if(!$Condition){throw $Message}}
function Assert-LocalPath([string]$Path){if(!$Path.StartsWith($project+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Path outside project.'}}
function Read-LauncherSession {return $script:Session}
function Test-LauncherProcess($Identity){return $script:Matches}
function Get-CimInstance {param($ClassName,$Filter) if($Filter.StartsWith('ProcessId=')){return $script:Process};return $script:Processes}
function Invoke-CimMethod {param($InputObject,$MethodName) return $script:Owner}
$image=Join-Path $script:Releases (('a'*32)+'\api\TandisInvoice.Api.exe')
$script:Session=[pscustomobject]@{State=[pscustomobject]@{OwnsHost=$true;Host=[pscustomobject]@{ProcessId=123;ImagePath=$image;StartFileTime='12345'}};Folder='unused'}
$script:Process=[pscustomobject]@{ProcessId=123;ExecutablePath=$image}
$script:Processes=@($script:Process);$script:Matches=$true
$script:Owner=[pscustomobject]@{ReturnValue=0;Domain=$env:COMPUTERNAME;User='TandisSandboxRunner'}
Check ((Find-VMManagedHost).State.Host.ProcessId -eq 123) 'Verified installed runner session discovered'
$script:Owner.User='OtherUser';Reject {Find-VMManagedHost} 'Wrong process owner rejected';$script:Owner.User='TandisSandboxRunner'
$script:Matches=$false;Reject {Find-VMManagedHost} 'Changed/stale process identity rejected';$script:Matches=$true
$script:Processes=@([pscustomobject]@{ProcessId=456;ExecutablePath=$image});Reject {Find-VMManagedHost} 'Unregistered process rejected'
$script:Session=$null;$script:Processes=@();Check ($null -eq (Find-VMManagedHost)) 'Already stopped VM returns no managed host'
$source=$stop.Extent.Text
Check ($source.Contains('Complete-HostStop $managed') -and $source.Contains('Assert-Launcher (!(Test-LauncherPort))') -and $source -notmatch 'Stop-Process|TerminateProcess|LegacyHost\.json') 'Graceful stop routing and unowned-port refusal retained'
$result=@{Passed=$true;Checks=$checks.ToArray();RealProcessesSignaled=$false;SqlExecuted=$false}
[IO.File]::WriteAllText((Join-Path $OutputRoot 'StopTests.json'),($result|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
Write-Output ('PASS: '+$checks.Count+' focused VM shutdown assertions; no real process or SQL access.')
