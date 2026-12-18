param([string]$DeliveryRoot='D:\TandisInvoice-Web\TestOutput\CompanyDomainSqlServiceDelivery-20261213')
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$base='D:\TandisInvoice-Web\TestOutput\FinalCompanyDelivery-20261210\CleanInstallPackage'
. "$base\VM-Contracts.ps1"
. 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\InstallationProfile.ps1'
Add-Type -Path "$base\operator\TandisInvoice.Core.dll"
Add-Type -Path "$base\operator\TandisInvoice.Infrastructure.dll"
$passed=0
function Check([bool]$Value){if(!$Value){throw "Native ACL assertion failed after $script:passed checks"};$script:passed++}
$operatorSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
# Synthetic domain SID values in actual native descriptors; no accounts are created/impersonated.
$sqlSid='S-1-5-21-111-222-333-1101';$runnerSid='S-1-5-21-111-222-333-1103';$otherSid='S-1-5-21-111-222-333-1104'
$folder=Join-Path $DeliveryRoot ('NativeAcl-'+[guid]::NewGuid().ToString('N'))
New-VMDirectory $folder
$acl=Get-Acl $folder
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sqlSid),'Modify','ContainerInherit,ObjectInherit','None','Allow'))
Set-ProofReaderDacl $folder $acl
$before=Get-Acl $folder
$expected=Get-ProofReaderAcl $before $runnerSid $true
Set-ProofReaderDacl $folder $expected
$after=Get-Acl $folder
Check ($after.GetOwner([Security.Principal.SecurityIdentifier]).Value -ceq $operatorSid)
Check ($after.AreAccessRulesProtected)
Check ((Get-ProofNonReaderRules $before $runnerSid) -ceq (Get-ProofNonReaderRules $after $runnerSid))
[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($folder,$operatorSid,$sqlSid,$true);Check $true
$file=Join-Path $folder 'Inherited.txt';[IO.File]::WriteAllText($file,'Disposable ACL fixture only')
$rules=@((Get-Acl $file).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
$sql=@($rules|Where-Object {$_.IdentityReference.Value -ceq $sqlSid})
$runner=@($rules|Where-Object {$_.IdentityReference.Value -ceq $runnerSid})
Check ($sql.Count -eq 1 -and $sql[0].IsInherited -and ($sql[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::Modify) -eq [Security.AccessControl.FileSystemRights]::Modify)
$mutation=[Security.AccessControl.FileSystemRights]::WriteData -bor [Security.AccessControl.FileSystemRights]::AppendData -bor [Security.AccessControl.FileSystemRights]::WriteAttributes -bor [Security.AccessControl.FileSystemRights]::WriteExtendedAttributes -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
Check ($runner.Count -eq 1 -and $runner[0].IsInherited -and ($runner[0].FileSystemRights -band $mutation) -eq 0)
Check (($runner[0].FileSystemRights -band [Security.AccessControl.FileSystemRights]::ReadPermissions) -ne 0)
[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($file,$operatorSid,$sqlSid,$false);Check $true
$acl=Get-Acl $file;$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($otherSid),'Write','Allow'));Set-ProofReaderDacl $file $acl
$rejected=$false;try{[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($file,$operatorSid,$sqlSid,$false)}catch{$rejected=$true};Check $rejected
@{Passed=$passed;Failed=0;Directory=$folder;Scope='Actual Windows ACL creation/readback/inheritance and accepted compiled ACL validator; synthetic SQL/Runner SIDs, no real Domain tokens, SQL or installed ACL changes'}|ConvertTo-Json|Set-Content (Join-Path $DeliveryRoot 'NativeAclValidation.json')
Get-Content (Join-Path $DeliveryRoot 'NativeAclValidation.json')
