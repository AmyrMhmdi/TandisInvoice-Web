$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$root='D:\TandisInvoice-Web'
. "$root\VM-Contracts.ps1"
Assert-VMIdentity -Elevated
$pins=Get-Content "$root\VMInstallation.json" -Raw|ConvertFrom-Json
foreach($entry in $pins.Files){$path=Assert-VMPath (Join-Path $root $entry.Path);if(!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash $path).Hash -cne $entry.SHA256){throw 'Installed integrity mismatch.'}}
. Import-VMLauncher
. "$PSScriptRoot\InstallationProfile.ps1"
. "$PSScriptRoot\OptionalResources.ps1"
$lock=Enter-LauncherLock
try{if((Find-VMManagedHost) -or (Test-LauncherPort)){throw 'Gracefully stop application first.'};Undo-OptionalResources}finally{$lock.ReleaseMutex();$lock.Dispose()}
