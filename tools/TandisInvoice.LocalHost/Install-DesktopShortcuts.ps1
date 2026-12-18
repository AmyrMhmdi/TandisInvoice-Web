$ErrorActionPreference='Stop'
$root='D:\TandisInvoice-Web'
. "$root\VM-Contracts.ps1"
Assert-VMIdentity -Elevated
$pins=Get-Content "$root\VMInstallation.json" -Raw|ConvertFrom-Json
foreach($entry in $pins.Files){$path=Assert-VMPath (Join-Path $root $entry.Path);if(!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash $path).Hash -cne $entry.SHA256){throw 'Installed pin mismatch.'}}
$helper="$root\tools\TandisInvoice.LocalHost\DesktopAction.ps1"
if(@($pins.Files|Where-Object Path -IEQ 'tools\TandisInvoice.LocalHost\DesktopAction.ps1').Count -ne 1){throw 'Pinned desktop action missing.'}
$desktop=[Environment]::GetFolderPath('Desktop')
if(![IO.Path]::IsPathFullyQualified($desktop) -or !(Test-Path -LiteralPath $desktop -PathType Container)){throw 'Operator desktop directory unavailable.'}
$items=@(@{Name='Start Tandis';Action='Start'},@{Name='Stop Tandis';Action='Stop'})
foreach($item in $items){if(Test-Path (Join-Path $desktop ($item.Name+'.lnk'))){throw 'Shortcut exists; no overwrite/adoption.'}}
$shell=New-Object -ComObject WScript.Shell
foreach($item in $items){
 $path=Join-Path $desktop ($item.Name+'.lnk')
 $link=$shell.CreateShortcut($path)
 $link.TargetPath=[Environment]::ProcessPath
 $link.Arguments='-NoProfile -File "'+$helper+'" -Action '+$item.Action
 $link.WorkingDirectory=$root;$link.Description=$item.Name;$link.Save()
 # Standard Shell Link RunAsUser flag requests UAC elevation; no saved credentials.
 $bytes=[IO.File]::ReadAllBytes($path)
 if($bytes.Length -lt 76 -or [BitConverter]::ToUInt32($bytes,0) -ne 76){throw 'Unexpected shortcut format.'}
 $flags=[BitConverter]::ToUInt32($bytes,20) -bor 0x2000
 [BitConverter]::GetBytes([uint32]$flags).CopyTo($bytes,20)
 [IO.File]::WriteAllBytes($path,$bytes)
 $saved=$shell.CreateShortcut($path)
 $actual=[IO.File]::ReadAllBytes($path)
 if($saved.TargetPath -ine $link.TargetPath -or $saved.Arguments -cne $link.Arguments -or $saved.WorkingDirectory -ine $root -or ([BitConverter]::ToUInt32($actual,20) -band 0x2000) -eq 0){throw 'Shortcut readback mismatch; stop and retain evidence.'}
}
