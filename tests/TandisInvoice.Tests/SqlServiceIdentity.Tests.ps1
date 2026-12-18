param([string]$DeliveryRoot='D:\TandisInvoice-Web\TestOutput\CompanyDomainSqlServiceDelivery-20261213')
$ErrorActionPreference='Stop';Set-StrictMode -Version Latest
. 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\InstallationProfile.ps1'
$passed=0
function Check([bool]$Value){if(!$Value){throw "SQL identity assertion failed after $script:passed checks"};$script:passed++}
function Reject([scriptblock]$Body){$failed=$false;try{& $Body}catch{$failed=$true};Check $failed}
$virtual='NT Service\MSSQL$TANDIS_TEST';$virtualSid='S-1-5-80-11-22-33-44-55'
$sqlSid='S-1-5-21-111-222-333-1101';$operatorSid='S-1-5-21-111-222-333-1102';$runnerSid='S-1-5-21-111-222-333-1103'
$map=@{$virtual=$virtualSid;'DOM\sqlsvc'=$sqlSid;'dom.local\sqlsvc'=$sqlSid;'DOM\operator'=$operatorSid;'DOM\runner'=$runnerSid;'DOM\other'='S-1-5-21-111-222-333-1104';'DOM\builtin'='S-1-5-21-111-222-333-500'}
function Get-InstallationAccountSid([string]$Identity){if(!$script:map.ContainsKey($Identity)){throw 'Unresolved fixture identity'};return $script:map[$Identity]}
$script:role=2;$script:owner=$virtualSid;$script:ownerResult=0
$script:service=[pscustomobject]@{Name='MSSQL$TANDIS_TEST';StartName=$virtual;State='Running';ProcessId=1234}
function Get-CimInstance($ClassName,$Filter,$ErrorAction){
 switch($ClassName){
  'Win32_ComputerSystem'{return [pscustomobject]@{DomainRole=$script:role}}
  'Win32_Service'{if($Filter -cne "Name='MSSQL`$TANDIS_TEST'"){throw 'Wrong service queried'};return $script:service}
  'Win32_Process'{if($Filter -cne 'ProcessId=1234'){throw 'Wrong process queried'};return [pscustomobject]@{Name='sqlservr.exe'}}
  default{throw 'Unexpected CIM query'}
 }
}
function Invoke-CimMethod($InputObject,$MethodName,$ErrorAction){if($MethodName -cne 'GetOwnerSid'){throw 'Unexpected owner method'};return [pscustomobject]@{Sid=$script:owner;ReturnValue=$script:ownerResult}}
function Get-LocalUser($Name,$ErrorAction){return $null}
$v=Resolve-InstallationSqlService $virtual 'SERVER' 2
Check ($v.Sid -ceq $virtualSid)
$v=Resolve-InstallationSqlService $virtual 'SERVER' 2 -ForInstallation
Check ($v.Identity -ceq $virtual)
foreach($dc in @(4,5)){Reject {Resolve-InstallationSqlService $virtual 'SERVER' $dc}}
$script:service.StartName='DOM\sqlsvc';$script:owner=$sqlSid;$script:role=5
$s=Resolve-InstallationSqlService 'dom.local\sqlsvc' 'SERVER' 5 -ForInstallation
Check ($s.Identity -ceq 'DOM\sqlsvc' -and $s.Sid -ceq $sqlSid)
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5}
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 $runnerSid}
$values=@{ExpectedMachine='SERVER';OperatorIdentity='DOM\operator';SqlServiceIdentity='dom.local\sqlsvc';SqlServiceSid=$sqlSid;RunnerIdentity='DOM\runner';RunnerSid=$runnerSid}
$profile=Resolve-InstallationProfile $values 'SERVER'
Check ($profile.SqlServiceIdentity -ceq 'dom.local\sqlsvc' -and $profile.SqlServiceSid -ceq $sqlSid)
$script:service.State='Stopped'
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 -ForInstallation}
$profile=Resolve-InstallationProfile $values 'SERVER';Check ($profile.SqlServiceSid -ceq $sqlSid) # Automatic startup can still wait for stopped SQL.
$script:service.State='Running';$script:owner=$runnerSid
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 -ForInstallation}
$script:owner=$sqlSid;$script:ownerResult=2
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 -ForInstallation}
$script:ownerResult=0;$script:service.StartName='DOM\other'
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 -ForInstallation}
$script:service.StartName='DOM\sqlsvc';$script:service.Name='MSSQLSERVER'
Reject {Resolve-InstallationSqlService 'DOM\sqlsvc' 'SERVER' 5 -ForInstallation}
$script:service.Name='MSSQL$TANDIS_TEST'
foreach($bad in @('NT AUTHORITY\NETWORKSERVICE','NT AUTHORITY\SYSTEM','NT AUTHORITY\LOCAL SERVICE','BUILTIN\Administrators','SERVER\sqlsvc','sqlsvc','sqlsvc@dom.local','DOM\builtin','DOM\missing',"DOM\bad'name")){
 Reject {Resolve-InstallationSqlService $bad 'SERVER' 5 -ForInstallation}
}
$values.OperatorIdentity='DOM\sqlsvc';Reject {Resolve-InstallationProfile $values 'SERVER'};$values.OperatorIdentity='DOM\operator'
$map['DOM\runner']=$sqlSid;$values.RunnerSid=$sqlSid;Reject {Resolve-InstallationProfile $values 'SERVER'};$map['DOM\runner']=$runnerSid;$values.RunnerSid=$runnerSid
$values.SqlServiceSid='';Reject {Resolve-InstallationProfile $values 'SERVER'}
# Existing virtual profiles with no SID field still resolve on non-DCs.
$legacy=@{ExpectedMachine='SERVER';OperatorIdentity='DOM\operator';SqlServiceIdentity=$virtual}
$script:role=2;$script:service.StartName=$virtual;$script:owner=$virtualSid
$profile=Resolve-InstallationProfile $legacy 'SERVER';Check ($profile.SqlServiceSid -ceq '')
$legacy.SqlServiceSid=$virtualSid;$profile=Resolve-InstallationProfile $legacy 'SERVER';Check ($profile.SqlServiceSid -ceq $virtualSid)
$legacy.SqlServiceSid=$sqlSid;Reject {Resolve-InstallationProfile $legacy 'SERVER'}
$installer='D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\Install-VM.ps1'
$tokens=$null;$errors=$null;$ast=[Management.Automation.Language.Parser]::ParseFile($installer,[ref]$tokens,[ref]$errors)
Check ($errors.Count -eq 0)
$parameter=@($ast.ParamBlock.Parameters|Where-Object {$_.Name.VariablePath.UserPath -ceq 'SqlServiceIdentity'})
Check ($parameter.Count -eq 1 -and $parameter[0].DefaultValue.SafeGetValue() -ceq $virtual)
$source=Get-Content $installer -Raw
Check ($source.IndexOf('Resolve-InstallationSqlService') -lt $source.IndexOf('New-VMDirectory $target'))
Check ($source.IndexOf('SQL metadata and Windows service SID differ.') -lt $source.IndexOf('New-VMDirectory $target'))
Check ($source.Contains('$profile.SqlServiceIdentity=$sqlAccounts[0].Trim();$profile.SqlServiceSid=$sqlService.Sid'))
# Prove the existing preflight SQL guards differ only in the expected service-name placeholder.
$base=Get-Content 'D:\TandisInvoice-Web\TestOutput\FinalCompanyDelivery-20261210\CleanInstallPackage\Install-VM.ps1' -Raw
$pattern="(?s)\`$sqlPreflight=@'\r?\n(.*?)\r?\n'@"
$old=[regex]::Match($base,$pattern).Groups[1].Value
$new=[regex]::Match($source,$pattern).Groups[1].Value
Check ($old.Length -gt 100 -and $new.Replace('INSTALL_SQL_SERVICE','NT Service\MSSQL$TANDIS_TEST') -ceq $old)
@{Passed=$passed;Failed=0;Scope='Mocked SID/CIM identity and service-owner fixtures, actual profile functions and installer AST/static guard comparison; no Domain/SQL execution'}|ConvertTo-Json|Set-Content (Join-Path $DeliveryRoot 'ProfileValidation.json')
Get-Content (Join-Path $DeliveryRoot 'ProfileValidation.json')
