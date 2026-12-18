param([Parameter(Mandatory)][string]$PendingPath,[Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$PendingSha256)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$path=[IO.Path]::GetFullPath($PendingPath)
. (Join-Path $PSScriptRoot '..\TandisInvoice.LocalHost\InstallationProfile.ps1')
$proofRoot=(Get-InstallationProfile).ProofRoot
if($path -notmatch ('^'+[regex]::Escape($proofRoot)+'\\[a-f0-9]{32}\\(Backup|Restore|CheckDb|Receipt)\.pending\.json$')){throw 'Unexpected stage evidence path.'}
if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $PendingSha256){throw 'Pending evidence hash changed.'}
$s=Get-Content -LiteralPath $path -Raw|ConvertFrom-Json -Depth 4 -DateKind String
if($s.stage -notin @('Backup','Restore','CheckDb','Receipt') -or $s.token -notmatch '^[a-f0-9]{32}$' -or [IO.Path]::GetFileName($path) -cne ($s.stage+'.pending.json')){throw 'Invalid stage request.'}
$exe='D:\TandisInvoice-Web\TestOutput\SqlBackup\operator\TandisInvoice.SandboxDraftCheck.exe'
$p=[Diagnostics.Process]::GetProcessById([int]$s.processId)
if($p.MainModule.FileName -ine $exe -or $s.executable -ine $exe -or $p.StartTime.ToUniversalTime().Ticks -ne [long]$s.startTicks){throw 'Operator process identity changed; no approval written.'}
if([DateTimeOffset]::UtcNow-[DateTimeOffset]::Parse($s.pendingAt) -gt [TimeSpan]::FromMinutes(15)){throw 'Approval expired.'}
$allow=Join-Path (Split-Path -Parent $path) ($s.stage+'.allow')
. "$PSScriptRoot\Publish-ApprovalMarker.ps1"
Publish-ApprovalMarker -Path $allow -Token $s.token
'Separate '+$s.stage+' approval sent to verified operator process '+$p.Id+'. No other stage authorized.'
