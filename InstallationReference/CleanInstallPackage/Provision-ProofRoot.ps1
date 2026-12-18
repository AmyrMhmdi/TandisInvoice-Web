param([Parameter(Mandatory)][ValidatePattern('^[0-9A-F]{64}$')][string]$ValidatorSha256,[Parameter(Mandatory)][string]$ValidatorPath,[switch]$VerifyOnly)
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
$project=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if($project -ine 'D:\TandisInvoice-Web'){throw 'Unexpected project path.'}
. (Join-Path $PSScriptRoot '..\TandisInvoice.LocalHost\InstallationProfile.ps1')
$installation=Get-InstallationProfile
$root=$installation.ProofRoot
if(Test-Path -LiteralPath $root){throw 'Destination already exists; STOP. Nothing modified.'}
$operator=$installation.OperatorIdentity;$service=$installation.SqlServiceIdentity
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if($identity.Name -ine $operator){throw 'Run as the configured independent operator; no impersonation or privilege change.'}
function Sid([string]$name){return ([Security.Principal.NTAccount]::new($name)).Translate([Security.Principal.SecurityIdentifier])}
$operatorSid=Sid $operator;$serviceSid=Sid $service
$trustedSid=(Sid 'NT SERVICE\TrustedInstaller').Value
if($trustedSid -cne 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'){throw 'TrustedInstaller SID mismatch.'}
$validator=[IO.Path]::GetFullPath($ValidatorPath)
if(!$validator.StartsWith($project+'\.local\TandisWebLauncher\releases\',[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($validator) -cne 'TandisInvoice.Infrastructure.dll'){throw 'Installed pinned validator required.'}
if((Get-FileHash -LiteralPath $validator -Algorithm SHA256).Hash -cne $ValidatorSha256){throw 'Reviewed validator hash changed.'}
[void][Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $validator) 'TandisInvoice.Core.dll'))
[void][Reflection.Assembly]::LoadFrom($validator)
$parents=@();for($parent=Split-Path -Parent $root;$parent;$parent=Split-Path -Parent $parent){$parents+= $parent};$before=@{}
foreach($parent in $parents){
 if((Get-Item -LiteralPath $parent -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected system ancestor.'}
 $before[$parent]=(Get-Acl -LiteralPath $parent).Sddl
 [TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($parent,$operatorSid.Value,$serviceSid.Value,$true,$true)
}
$drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($root))
if($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.AvailableFreeSpace -lt 251658240){throw 'Local fixed drive / retained 240 MiB minimum capacity guard failed.'}

# Build a protected descriptor BEFORE the single atomic CreateDirectoryW call.
$acl=[Security.AccessControl.DirectorySecurity]::new();$acl.SetAccessRuleProtection($true,$false);$acl.SetOwner($operatorSid)
$inherit=[Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [Security.AccessControl.InheritanceFlags]::ObjectInherit
$expected=@{}
foreach($entry in @(@($operatorSid,[Security.AccessControl.FileSystemRights]::Modify),@($serviceSid,[Security.AccessControl.FileSystemRights]::Modify),@([Security.Principal.SecurityIdentifier]::new('S-1-5-18'),[Security.AccessControl.FileSystemRights]::FullControl),@([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'),[Security.AccessControl.FileSystemRights]::FullControl))){
 $rule=[Security.AccessControl.FileSystemAccessRule]::new($entry[0],$entry[1],$inherit,[Security.AccessControl.PropagationFlags]::None,[Security.AccessControl.AccessControlType]::Allow)
 $acl.AddAccessRule($rule);$expected[$entry[0].Value]=[int64]$rule.FileSystemRights
}
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class TandisProofDirectory {
 [StructLayout(LayoutKind.Sequential)] struct SecurityAttributes { public int Size;public IntPtr Descriptor;[MarshalAs(UnmanagedType.Bool)]public bool Inherit; }
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)] static extern bool CreateDirectoryW(string path,ref SecurityAttributes attributes);
 public static void CreateNew(string path,byte[] descriptor) {
  var pin=GCHandle.Alloc(descriptor,GCHandleType.Pinned);
  try {var attributes=new SecurityAttributes {Size=Marshal.SizeOf<SecurityAttributes>(),Descriptor=pin.AddrOfPinnedObject(),Inherit=false};
   if(!CreateDirectoryW(path,ref attributes))throw new Win32Exception(Marshal.GetLastWin32Error());
  }finally{pin.Free();}
 }
}
'@
if($VerifyOnly){if($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]).Count -ne 4 -or !$acl.AreAccessRulesProtected){throw 'Prepared security descriptor invalid.'};'PASS: genuine SID, trusted ancestors, absent destination, reviewed validator, capacity and native secure-create helper. No evidence folder or ACL written.';exit 0}
if(Test-Path -LiteralPath $root){throw 'Destination appeared; STOP. No existing ACL modified.'}
[TandisProofDirectory]::CreateNew($root,$acl.GetSecurityDescriptorBinaryForm())

# Only read-back below. On failure retain the new folder; never retry, delete or repair.
$actual=Get-Acl -LiteralPath $root
if(!$actual.AreAccessRulesProtected -or $actual.GetOwner([Security.Principal.SecurityIdentifier]).Value -cne $operatorSid.Value){throw 'Created owner/inheritance mismatch; retained for inspection.'}
$rules=@($actual.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
if($rules.Count -ne 4){throw 'Unexpected rule count; nothing repaired.'}
foreach($rule in $rules){
 if(!$expected.ContainsKey($rule.IdentityReference.Value) -or $rule.IsInherited -or $rule.AccessControlType -ne 'Allow' -or [int64]$rule.FileSystemRights -ne $expected[$rule.IdentityReference.Value] -or $rule.InheritanceFlags -ne $inherit -or $rule.PropagationFlags -ne 'None'){throw 'Unexpected ACL entry; nothing repaired.'}
}
[TandisInvoice.Infrastructure.Backup.SqlSandboxBackup]::CheckProtectedAcl($root,$operatorSid.Value,$serviceSid.Value,$true,$false)
if((Get-Item -LiteralPath $root -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Created destination redirected.'}
foreach($parent in $parents){if((Get-Acl -LiteralPath $parent).Sddl -cne $before[$parent]){throw 'Ancestor metadata changed; STOP.'}}
$free=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).AvailableFreeSpace
if($free -lt 251658240){throw 'Postcheck capacity below retained minimum.'}
'PASS: protected folder created once; configured operator owner; exact four noninherited rules; ancestors unchanged; no app/Users/Authenticated Users grants.'
'Destination: '+$root
'FreeBytes: '+$free
'No SQL, backup, restore or receipt write executed. Web proof-reader access remains OFF.'
