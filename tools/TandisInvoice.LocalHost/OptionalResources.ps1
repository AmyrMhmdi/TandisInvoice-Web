# Private, native-atomic ownership receipts. Never adopt an existing OS resource.
function Get-OptionalReceiptPath([string]$Name){
 if($Name -notin @('LanUrl','LanTls','LanFirewall','StartupTask')){throw 'Unknown optional resource.'}
 $dir=Join-Path $script:RuntimeRoot 'OptionalResources'
 if(!(Test-Path $dir)){New-VMDirectory $dir}
 $acl=Get-Acl $dir;$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
 if(!$acl.AreAccessRulesProtected -or ([Security.Principal.NTAccount]::new($acl.Owner)).Translate([Security.Principal.SecurityIdentifier]).Value -cne $sid){throw 'Private receipt ownership/protection mismatch.'}
 $trusted=@($sid,'S-1-5-18','S-1-5-32-544')
 foreach($ace in $acl.Access){if($ace.AccessControlType -ne 'Allow' -or $ace.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -notin $trusted){throw 'Unexpected receipt ACL.'}}
 return Join-Path $dir ($Name+'.json')
}
function Test-OptionalHttpResource([string]$Kind,[string]$Key){
 if(!('TandisOptional.HttpQuery' -as [type])){
 Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
namespace TandisOptional {
 public static class HttpQuery {
  [StructLayout(LayoutKind.Sequential)] struct Version {public ushort Major, Minor;}
  [StructLayout(LayoutKind.Sequential)] struct Query {public int Type; public IntPtr Key; public uint Token;}
  [DllImport("httpapi.dll")] static extern uint HttpInitialize(Version version,uint flags,IntPtr reserved);
  [DllImport("httpapi.dll")] static extern uint HttpTerminate(uint flags,IntPtr reserved);
  [DllImport("httpapi.dll")] static extern uint HttpQueryServiceConfiguration(IntPtr service,int id,ref Query query,int size,IntPtr output,int length,out int required,IntPtr overlapped);
  public static bool Exists(bool url,string key) {
   uint status=HttpInitialize(new Version{Major=2,Minor=0},2,IntPtr.Zero);
   if(status!=0)throw new Win32Exception((int)status,"HTTP configuration initialization failed.");
   IntPtr memory=IntPtr.Zero;
   try {
    if(url)memory=Marshal.StringToHGlobalUni(key);
    else {
     int split=key.LastIndexOf(':'); IPAddress ip; ushort port;
     if(split<0||!IPAddress.TryParse(key.Substring(0,split),out ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||!ushort.TryParse(key.Substring(split+1),out port)||port==0)throw new ArgumentException("Exact IPv4 endpoint required.");
     byte[] address=new byte[16];address[0]=2;address[2]=(byte)(port>>8);address[3]=(byte)port;Array.Copy(ip.GetAddressBytes(),0,address,4,4);
     memory=Marshal.AllocHGlobal(16);Marshal.Copy(address,0,memory,16);
    }
    var query=new Query{Type=0,Key=memory,Token=0};int required;
    status=HttpQueryServiceConfiguration(IntPtr.Zero,url?2:1,ref query,Marshal.SizeOf<Query>(),IntPtr.Zero,0,out required,IntPtr.Zero);
    if(status==2)return false;
    if(status==122&&required>0)return true;
    throw new Win32Exception((int)status,"HTTP configuration query uncertain; no resource changes permitted.");
   } finally {if(memory!=IntPtr.Zero)Marshal.FreeHGlobal(memory);HttpTerminate(2,IntPtr.Zero);}
  }
 }
}
'@
 }
 return [TandisOptional.HttpQuery]::Exists(($Kind -ceq 'Url'),$Key)
}
function Get-OptionalSnapshot([string]$Kind,[string]$Key){
 switch($Kind){
  'Task'{try{$value=Export-ScheduledTask -TaskName $Key -TaskPath '\' -ErrorAction Stop}catch{if($_.CategoryInfo.Category -eq 'ObjectNotFound'){return $null};throw}}
  'Firewall'{try{$r=Get-NetFirewallRule -Name $Key -ErrorAction Stop}catch{if($_.CategoryInfo.Category -eq 'ObjectNotFound'){return $null};throw};$value=[Management.Automation.PSSerializer]::Serialize(@($r,($r|Get-NetFirewallAddressFilter),($r|Get-NetFirewallPortFilter),($r|Get-NetFirewallApplicationFilter),($r|Get-NetFirewallServiceFilter),($r|Get-NetFirewallInterfaceFilter),($r|Get-NetFirewallSecurityFilter)),8)}
  'Url'{if(!(Test-OptionalHttpResource $Kind $Key)){return $null};$out=& netsh.exe http show urlacl "url=$Key" 2>&1;$code=$LASTEXITCODE;$value=$out -join "`n";if($code -or $value.IndexOf($Key,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw 'URLACL query failed or ambiguous; no changes permitted.'}}
  'Tls'{if(!(Test-OptionalHttpResource $Kind $Key)){return $null};$out=& netsh.exe http show sslcert "ipport=$Key" 2>&1;$code=$LASTEXITCODE;$value=$out -join "`n";if($code -or $value.IndexOf($Key,[StringComparison]::OrdinalIgnoreCase) -lt 0){throw 'SSL query failed or ambiguous; no changes permitted.'}}
  default{throw 'Unknown OS resource kind.'}
 }
 return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes([string]$value)))
}
function Invoke-OptionalCreate([string]$Name,[string]$Kind,[string]$Key,[scriptblock]$Create){
 $path=Get-OptionalReceiptPath $Name
 if((Test-Path $path) -or $null -ne (Get-OptionalSnapshot $Kind $Key)){throw 'Resource/receipt already exists; no adoption or replacement.'}
 $r=@{Version=1;Machine=$env:COMPUTERNAME;OperatorSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value;Name=$Name;Kind=$Kind;Key=$Key;Before=$null;After=$null;State='Attempted'}
 Invoke-NativeAtomic $path ([Text.Encoding]::UTF8.GetBytes(($r|ConvertTo-Json -Depth 8)))
 & $Create
 $r.After=Get-OptionalSnapshot $Kind $Key
 if(!$r.After){throw 'Created resource readback missing; retain receipt.'}
 $r.State='Created';Invoke-NativeAtomic $path ([Text.Encoding]::UTF8.GetBytes(($r|ConvertTo-Json -Depth 8)))
}
function Undo-OptionalResources {
 foreach($name in @('StartupTask','LanFirewall','LanTls','LanUrl')){
  $path=Get-OptionalReceiptPath $name;if(!(Test-Path $path)){continue}
  $r=Get-Content $path -Raw|ConvertFrom-Json
  if($r.Machine -ine $env:COMPUTERNAME -or $r.OperatorSid -cne [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -or $r.Name -cne $name -or $null -ne $r.Before){throw 'Receipt identity mismatch.'}
  if($r.State -eq 'RolledBack'){if($null -ne (Get-OptionalSnapshot $r.Kind $r.Key)){throw 'Resource reappeared after rollback.'};continue}
  if($r.State -ne 'Created' -or !$r.After -or (Get-OptionalSnapshot $r.Kind $r.Key) -cne $r.After){throw 'Uncertain/changed resource; no removal. Preserve evidence.'}
  switch($name){
   'StartupTask'{if($r.Kind -cne 'Task' -or $r.Key -cne 'TandisInvoice-Web Startup'){throw 'Task binding mismatch.'};$task=Get-ScheduledTask -TaskName $r.Key -TaskPath '\';if($task.State -eq 'Running'){throw 'Gracefully stop application first; never kill scheduled children.'};Unregister-ScheduledTask -TaskName $r.Key -TaskPath '\' -Confirm:$false}
   'LanFirewall'{if($r.Kind -cne 'Firewall' -or $r.Key -cne 'TandisInvoice-Web HTTPS'){throw 'Firewall binding mismatch.'};Remove-NetFirewallRule -Name $r.Key}
   'LanTls'{if($r.Kind -cne 'Tls' -or $r.Key -notmatch '^\d{1,3}(?:\.\d{1,3}){3}:\d+$'){throw 'TLS binding mismatch.'};& netsh.exe http delete sslcert "ipport=$($r.Key)";if($LASTEXITCODE){throw 'TLS rollback failed.'}}
   'LanUrl'{if($r.Kind -cne 'Url' -or $r.Key -notmatch '^https://[a-z0-9.-]+:\d+/$'){throw 'URL binding mismatch.'};& netsh.exe http delete urlacl "url=$($r.Key)";if($LASTEXITCODE){throw 'URLACL rollback failed.'}}
  }
  if($null -ne (Get-OptionalSnapshot $r.Kind $r.Key)){throw 'Rollback readback failed.'}
  $r.State='RolledBack';Invoke-NativeAtomic $path ([Text.Encoding]::UTF8.GetBytes(($r|ConvertTo-Json -Depth 8)))
 }
}
