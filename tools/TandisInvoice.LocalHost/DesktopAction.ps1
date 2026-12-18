param([Parameter(Mandatory)][ValidateSet('Start','Stop')][string]$Action)
$ErrorActionPreference='Stop'
try{
 $root='D:\TandisInvoice-Web'
 . "$root\VM-Contracts.ps1"
 Assert-VMIdentity -Elevated
 $pins=Get-Content "$root\VMInstallation.json" -Raw|ConvertFrom-Json
 foreach($entry in $pins.Files){$path=Assert-VMPath (Join-Path $root $entry.Path);if(!$path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash $path).Hash -cne $entry.SHA256){throw 'Installed integrity pin mismatch.'}}
 $self=@($pins.Files|Where-Object Path -IEQ 'tools\TandisInvoice.LocalHost\DesktopAction.ps1')
 if($self.Count -ne 1 -or $self[0].SHA256 -cne (Get-FileHash $PSCommandPath).Hash){throw 'Desktop action must be installed and pinned.'}
 $pwsh=[Environment]::ProcessPath
 if($Action -eq 'Start'){
  & $pwsh -NoProfile -NonInteractive -File "$root\Start-VM.ps1" -PackageInventorySha256 $pins.PackageInventorySha256
 }else{
  & $pwsh -NoProfile -NonInteractive -File "$root\tools\TandisInvoice.LocalHost\Stop-TandisWeb.ps1" -NonInteractive
 }
 if($LASTEXITCODE -ne 0){throw "عملیات ناموفق بود؛ کد خروج: $LASTEXITCODE"}
 Write-Host 'عملیات تندیس با موفقیت پایان یافت.' -ForegroundColor Green
}catch{Write-Host ('خطا: '+$_.Exception.Message) -ForegroundColor Red;$global:LASTEXITCODE=1}
finally{Write-Host 'گزارش‌های موجود: D:\TandisInvoice-Web\.local\TandisWebLauncher';[void](Read-Host 'برای بستن پنجره Enter را بزنید')}
