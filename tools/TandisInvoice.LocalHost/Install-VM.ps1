param(
    [string]$PackageRoot=$PSScriptRoot,
    [switch]$EnableRecovery,
    [string]$DomainRunnerIdentity='',
    [string]$SqlServiceIdentity='NT Service\MSSQL$TANDIS_TEST',
    [switch]$EnableHistoricalImport,
    [switch]$EnableAutomaticStartup,
    [switch]$EnableLanAccess,
    [switch]$ConfirmInternalOnlyLan,
    [string]$LanHostname='',
    [string]$LanAddress='',
    [int]$LanPort=5191,
    [string]$LanCertificateThumbprint='',
    [string[]]$LanClientAddresses=@(),
    [ValidateSet('Domain','Private')][string]$LanFirewallProfile='Private',
    [Parameter(Mandatory)][ValidatePattern('^[A-F0-9]{64}$')][string]$PackageInventorySha256
)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'VM-Contracts.ps1')
Assert-VMIdentity -Elevated -CleanInstall
$target=Assert-VMPath 'D:\TandisInvoice-Web'
if(Test-Path -LiteralPath $target){throw 'Installation target already exists; stop without changing it.'}
$package=Assert-VMPath $PackageRoot
$entries=Read-VMPackage $package $PackageInventorySha256
. (Join-Path $package 'existing-tools\TandisInvoice.LocalHost\SecureLan.ps1')
$lanProfile=@{Enabled=$false}
if($EnableLanAccess){
    $lanProfile=New-SecureLanProfile $LanHostname $LanAddress $LanPort $LanCertificateThumbprint $LanClientAddresses $LanFirewallProfile -InternalOnlyConfirmed:$ConfirmInternalOnlyLan
    Assert-SecureLanCertificate $lanProfile
}
function Select-VMOdbcSqlcmd([object[]]$Candidates) {
    # Supported Microsoft ODBC installations; rank executable versions, not PATH order.
    $selected=$Candidates|Where-Object {
        $_.Source -match '\\ODBC\\(170|180)\\Tools\\Binn\\sqlcmd\.exe$' -and
        $_.Version -is [version] -and $_.Version.Major -in @(16,17)
    }|Sort-Object -Property @{Expression={$_.Version};Descending=$true},@{Expression={$_.Source};Ascending=$true}|Select-Object -First 1
    if(!$selected){throw 'Compatible Microsoft ODBC sqlcmd (16/17, ODBC 170/180) and its driver are separate prerequisites.'}
    return [string]$selected.Source
}
$script:Sqlcmd=Select-VMOdbcSqlcmd @(Get-Command sqlcmd.exe -All -CommandType Application -ErrorAction SilentlyContinue)
$help=& $script:Sqlcmd '-?'
if(($help -join "`n") -notmatch 'SQL Server Command Line Tool'){throw 'Microsoft ODBC sqlcmd and its driver are separate prerequisites.'}
$runtimes=& dotnet.exe --list-runtimes
if($LASTEXITCODE -ne 0){throw '.NET runtime discovery failed.'}
foreach($framework in @('Microsoft.NETCore.App','Microsoft.AspNetCore.App')){
    if(!@($runtimes|Where-Object {$_ -match ('^'+[regex]::Escape($framework)+' 10\.0\.(1[5-9]|[2-9][0-9]|[1-9][0-9]{2,}) ')}).Count){throw '.NET and ASP.NET Core 10.0.15 or newer 10.0 patch required.'}
}
$domainRole=[int](Get-CimInstance Win32_ComputerSystem -ErrorAction Stop).DomainRole
if($domainRole -in @(4,5) -and !$DomainRunnerIdentity){throw 'Domain Controller requires explicit pre-provisioned domain runner; no local account operations.'}
if(!$DomainRunnerIdentity -and (Get-LocalUser -Name TandisSandboxRunner -ErrorAction SilentlyContinue)){throw 'Runner account exists; no reset/adoption.'}
$who=[Security.Principal.WindowsIdentity]::GetCurrent()
$profile=Get-Content -LiteralPath (Join-Path $package 'configuration\InstallationProfile.template.json') -Raw|ConvertFrom-Json
$profile.ExpectedMachine=$env:COMPUTERNAME;$profile.OperatorIdentity=$who.Name
if($profile.SqlServiceIdentity -ine 'NT Service\MSSQL$TANDIS_TEST' -or $profile.DataProtectionKeyDirectory -ne ''){throw 'Unexpected SQL/key profile.'}
$profile.SqlServiceIdentity=$SqlServiceIdentity
foreach($path in @($profile.ProofRoot,$profile.ChannelRoot)){[void](Assert-VMPath $path);if(Test-Path -LiteralPath $path){throw 'Private store already exists; no adoption.'}}
$runner=$env:COMPUTERNAME+'\TandisSandboxRunner'
if($DomainRunnerIdentity){
    if($DomainRunnerIdentity -notmatch '^[^\\\r\n"''\x00]+\\[^\\\r\n"''\x00]+$' -or ($DomainRunnerIdentity.Split('\')[0] -ieq $env:COMPUTERNAME)){throw 'Explicit pre-provisioned DOMAIN\account required.'}
    $runnerSid=([Security.Principal.NTAccount]::new($DomainRunnerIdentity)).Translate([Security.Principal.SecurityIdentifier])
    $runner=$runnerSid.Translate([Security.Principal.NTAccount]).Value
    $operatorSid=$who.User.Value
    $serviceSid=([Security.Principal.NTAccount]::new($profile.SqlServiceIdentity)).Translate([Security.Principal.SecurityIdentifier]).Value
    if($runnerSid.Value -ceq $operatorSid -or $runnerSid.Value -ceq $serviceSid){throw 'Runner/operator/SQL identities must be separate.'}
    $profile|Add-Member -NotePropertyName RunnerIdentity -NotePropertyValue $runner
    $profile|Add-Member -NotePropertyName RunnerSid -NotePropertyValue $runnerSid.Value
}
. (Join-Path $package 'existing-tools\TandisInvoice.LocalHost\InstallationProfile.ps1')
$sqlService=Resolve-InstallationSqlService $SqlServiceIdentity $env:COMPUTERNAME $domainRole -ForInstallation
# Existing compiled protection compares service_account text. Capture that exact representation,
# and verify it resolves to the same actual Windows service/process SID before any provisioning.
$sqlAccounts=@(& $script:Sqlcmd -S 'lpc:.\TANDIS_TEST' -E -C -I -b -f 65001 -l 15 -d master -h -1 -W -Q "SET NOCOUNT ON; SELECT CONVERT(nvarchar(4000),service_account) FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)';" |Where-Object {![string]::IsNullOrWhiteSpace($_)})
if($LASTEXITCODE -ne 0 -or $sqlAccounts.Count -ne 1){throw 'Exact SQL service account metadata unavailable.'}
$profile.SqlServiceIdentity=$sqlAccounts[0].Trim();$profile.SqlServiceSid=$sqlService.Sid
if((Get-InstallationAccountSid $profile.SqlServiceIdentity) -cne $sqlService.Sid){throw 'SQL metadata and Windows service SID differ.'}
$profileValues=@{};foreach($property in $profile.PSObject.Properties){$profileValues[$property.Name]=$property.Value}
$profile=Resolve-InstallationProfile $profileValues $env:COMPUTERNAME
Test-NativeAtomic ([IO.Path]::GetPathRoot($target))
$sqlPreflight=@'
SET NOCOUNT ON;
IF SERVERPROPERTY('MachineName')<>N'INSTALL_HOST' OR SERVERPROPERTY('InstanceName')<>N'TANDIS_TEST'
 OR TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion'))<>16 OR CONNECTIONPROPERTY('net_transport')<>N'Shared memory'
 OR ORIGINAL_LOGIN()<>N'INSTALL_HOST\INSTALL_OPERATOR' OR ISNULL(IS_SRVROLEMEMBER('sysadmin'),0)<>1
 THROW 53000,N'Exact local VM SQL2022 and independent sysadmin operator required.',1;
IF DB_ID(N'TandisWeb_Sandbox') IS NOT NULL OR SUSER_ID(N'INSTALL_HOST\TandisSandboxRunner') IS NOT NULL
 THROW 53000,N'Existing database/login; no adoption or overwrite.',1;
IF NOT EXISTS(SELECT 1 FROM sys.dm_server_services WHERE servicename=N'SQL Server (TANDIS_TEST)' AND service_account=N'INSTALL_SQL_SERVICE')
 THROW 53000,N'SQL service identity mismatch.',1;
SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath')) AS DataPath,
 CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath')) AS LogPath;
'@
$sqlPreflight=$sqlPreflight.Replace('INSTALL_HOST\INSTALL_OPERATOR',$who.Name).Replace('INSTALL_HOST',$env:COMPUTERNAME).Replace($env:COMPUTERNAME+'\TandisSandboxRunner',$runner)
$sqlPreflight=$sqlPreflight.Replace('INSTALL_SQL_SERVICE',$profile.SqlServiceIdentity.Replace("'","''"))
Invoke-VMSql master $sqlPreflight
# Check default file volumes locally before CREATE DATABASE; no UNC/mapped disk.
$paths=& $script:Sqlcmd -S 'lpc:.\TANDIS_TEST' -E -C -I -b -f 65001 -d master -h -1 -W -Q "SET NOCOUNT ON; SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultDataPath')) UNION ALL SELECT CONVERT(nvarchar(4000),SERVERPROPERTY('InstanceDefaultLogPath'));"
if($LASTEXITCODE -ne 0 -or @($paths|Where-Object {$_ -and $_.Trim()}).Count -ne 2){throw 'SQL default paths unavailable.'}
foreach($path in $paths){[void](Assert-VMPath $path.Trim())}
$sequence=(Get-Content -LiteralPath (Join-Path $package 'sql\CleanSequence.json') -Raw|ConvertFrom-Json).Sequence
$expected=@(1..28|Where-Object {$_ -ne 4}|ForEach-Object {'{0:D3}' -f $_})
if($sequence.Count -ne 27 -or (($sequence|ForEach-Object {$_.Substring(0,3)}) -join ',') -cne ($expected -join ',') -or @($sequence|Where-Object {$_ -notmatch '^\d{3}_[A-Za-z0-9]+\.sql$'}).Count){throw 'Unexpected clean migration sequence.'}
$baseline=@(Get-Content -LiteralPath (Join-Path $package 'sql\SqlSourceBaseline.template.json') -Raw|ConvertFrom-Json)
foreach($entry in $baseline){if((Get-FileHash -LiteralPath (Join-Path $package ('sql\Migrations\'+$entry.Name))).Hash -cne $entry.SHA256){throw 'Baseline/migration mismatch.'}}
# Everything below runs only on the VM. Partial failure is retained, never retried/removed.
New-VMDirectory $target
$pendingPath=Join-Path $target 'InstallationPending.json'
$completionPath=Join-Path $target 'InstallationCompleted.json'
$installationProof=@{Version=1;State='Pending';PackageInventorySha256=$PackageInventorySha256;Machine=$env:COMPUTERNAME;OperatorSid=$who.User.Value}
Invoke-NativeAtomic $pendingPath ([Text.Encoding]::UTF8.GetBytes(($installationProof|ConvertTo-Json -Depth 8)))
[void][IO.Directory]::CreateDirectory((Join-Path $target 'tools'))
foreach($name in @('TandisInvoice.LocalHost','TandisInvoice.SandboxDraftCheck')){Copy-Item -LiteralPath (Join-Path $package ('existing-tools\'+$name)) -Destination (Join-Path $target 'tools') -Recurse}
Assert-VMCopied $entries 'existing-tools' (Join-Path $target 'tools')
$hostTools=Join-Path $target 'tools\TandisInvoice.LocalHost'
$runnerTools=Join-Path $target 'tools\TandisInvoice.SandboxDraftCheck'
foreach($name in @('VM-Contracts.ps1','Start-VM.ps1')){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $target}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Provision-ProofRoot.ps1') -Destination $runnerTools -Force
[IO.File]::WriteAllText((Join-Path $hostTools 'InstallationProfile.json'),($profile|ConvertTo-Json -Depth 10),[Text.UTF8Encoding]::new($false))
# Reuse the runner helper and Credential Manager vault; never put passwords in arguments/files.
if($DomainRunnerIdentity){
    . (Join-Path $hostTools 'InstallationProfile.ps1')
    . (Join-Path $runnerTools 'SandboxRunnerCredential.ps1')
    $prepared=Get-Credential -UserName $runner -Message 'رمز حساب دامنهٔ اجرا؛ حساب از قبل آماده شده است'
    if($null -eq $prepared){throw 'Runner credential required.'}
    try{
        if(([Security.Principal.NTAccount]::new($prepared.UserName)).Translate([Security.Principal.SecurityIdentifier]).Value -cne $profile.RunnerSid){throw 'Runner credential identity mismatch.'}
        Save-SandboxRunnerCredential $prepared.Password
    }finally{$prepared.Password.Dispose()}
}
$pipeName='TandisVM-'+[guid]::NewGuid().ToString('N')
$pipe=[IO.Pipes.NamedPipeServerStream]::new($pipeName,[IO.Pipes.PipeDirection]::In,1,[IO.Pipes.PipeTransmissionMode]::Byte,[IO.Pipes.PipeOptions]::CurrentUserOnly)
try{
    $child=Start-Process -FilePath (Get-Command pwsh.exe).Source -WindowStyle Hidden -PassThru -ArgumentList (@('-NoProfile','-NonInteractive','-File',('"'+(Join-Path $runnerTools 'ProvisionWindowsRunner.ps1')+'"'),'-ResultPipe',$pipeName,'-ExpectedOwnerSid',[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)+$(if($DomainRunnerIdentity){@('-UsePreparedCredential')}else{@()}))
    $connection=$pipe.WaitForConnectionAsync()
    if(!$connection.Wait(30000)){throw 'Runner provisioning pipe timeout; no retry.'}
    $reader=[IO.StreamReader]::new($pipe);$read=$reader.ReadLineAsync()
    if(!$read.Wait(30000)){throw 'Runner provisioning result timeout; no retry.'}
    $result=$read.Result|ConvertFrom-Json
    if(!$child.WaitForExit(10000) -or $child.ExitCode -ne 0 -or !$result.Passed){throw 'Runner provisioning failed; retain state and inspect.'}
}finally{$pipe.Dispose()}
$sid=([Security.Principal.NTAccount]::new($runner)).Translate([Security.Principal.SecurityIdentifier]).Value
# Runner reads application files; only operator/system/administrators mutate them.
$acl=Get-Acl -LiteralPath $target
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
Set-Acl -LiteralPath $target -AclObject $acl
. Import-VMLauncher
. (Join-Path $runnerTools 'SandboxRunnerCredential.ps1')
$credential=Get-SandboxRunnerCredential
try{
    # Initialize the real Windows profile once; no credential export or synthetic Temp path.
    $profileProcess=Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\cmd.exe') -ArgumentList @('/d','/c','exit','0') -Credential $credential -LoadUserProfile -WindowStyle Hidden -WorkingDirectory $target -PassThru
    if(!$profileProcess.WaitForExit(15000) -or $profileProcess.ExitCode -ne 0){throw 'Windows profile initialization failed; no retry.'}
    [void](Get-RunnerPrivateTemp $credential)
}finally{$credential.Password.Dispose()}
$id=[guid]::NewGuid().ToString('N');$folder=Join-Path $script:Releases $id
[void][IO.Directory]::CreateDirectory($folder)
foreach($name in @('api','operator')){Copy-Item -LiteralPath (Join-Path $package $name) -Destination $folder -Recurse}
$front=Join-Path $folder 'TandisInvoice.Frontend';[void][IO.Directory]::CreateDirectory($front)
foreach($file in Get-ChildItem -LiteralPath (Join-Path $package 'frontend') -Force){Copy-Item -LiteralPath $file.FullName -Destination $front -Recurse}
foreach($name in @('api','operator')){Assert-VMCopied $entries $name (Join-Path $folder $name)}
Assert-VMCopied $entries 'frontend' $front
if(!(Test-Path -LiteralPath (Join-Path $front 'dist\index.html') -PathType Leaf)){throw 'Installed frontend entry point missing.'}
$config=Get-Content -LiteralPath (Join-Path $package 'configuration\appsettings.Development.template.json') -Raw|ConvertFrom-Json -AsHashtable
if($config.Recovery.Enabled -or $config.Recovery.AllowLiveCutover){throw 'Initial recovery must remain disabled.'}
if(!$config.ContainsKey('SandboxDraft')){$config.SandboxDraft=@{}}
$config.SandboxDraft.Lan=$lanProfile
$recoveryProfile=New-VMRecoveryProfile ([bool]$EnableRecovery)
$config.Recovery.Enabled=$recoveryProfile.Enabled
$config.Recovery.AllowLiveCutover=$recoveryProfile.AllowLiveCutover
Assert-VMRecoveryProfile $recoveryProfile $config $config
$historicalImportProfile=@{Version=1;Enabled=[bool]$EnableHistoricalImport}
Set-HistoricalImportConfiguration $config $historicalImportProfile.Enabled $profile.ProofRoot
Assert-HistoricalImportProfile $historicalImportProfile $config $config $profile.ProofRoot
foreach($name in @('api','operator')){Write-LauncherJson (Join-Path $folder ($name+'\appsettings.Development.json')) $config}
& (Join-Path $runnerTools 'Provision-ProofRoot.ps1') -ValidatorPath (Join-Path $folder 'operator\TandisInvoice.Infrastructure.dll') -ValidatorSha256 (Get-FileHash -LiteralPath (Join-Path $folder 'operator\TandisInvoice.Infrastructure.dll')).Hash
if($historicalImportProfile.Enabled){
    $proofJournal=Join-Path $script:RuntimeRoot 'ImportProofReader';New-VMDirectory $proofJournal
    $operatorSid=([Security.Principal.NTAccount]::new($profile.OperatorIdentity)).Translate([Security.Principal.SecurityIdentifier]).Value
    $serviceSid=([Security.Principal.NTAccount]::new($profile.SqlServiceIdentity)).Translate([Security.Principal.SecurityIdentifier]).Value
    Invoke-ProofReaderProvision $profile.ProofRoot $sid $operatorSid $serviceSid (Join-Path $proofJournal 'AclReceipt.json')
}
New-VMDirectory $profile.ChannelRoot $sid
New-VMDirectory (Join-Path $profile.ChannelRoot 'Requests') $sid Request
New-VMDirectory (Join-Path $profile.ChannelRoot 'Results') $sid
& netsh.exe http add urlacl url=http://127.0.0.1:5190/ user=$runner listen=yes delegate=no
if($LASTEXITCODE -ne 0){throw 'HTTP.sys reservation failed; no replacement/retry.'}
if($EnableLanAccess){Install-SecureLan $lanProfile $runner}
$sqlRoot=Join-Path $target 'sql';Copy-Item -LiteralPath (Join-Path $package 'sql') -Destination $target -Recurse
Assert-VMCopied $entries 'sql' $sqlRoot
Invoke-VMSql master "IF DB_ID(N'TandisWeb_Sandbox') IS NOT NULL THROW 53000,N'Database appeared; stop.',1; CREATE DATABASE [TandisWeb_Sandbox];"
$driver=Join-Path $target 'CleanInstall.sql'
$lines=@(':ON ERROR EXIT','SET XACT_ABORT ON; SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; BEGIN TRANSACTION;','GO')
foreach($name in $sequence){$lines+=(':r "'+(Join-Path $sqlRoot ('Migrations\'+$name))+'"');$lines+='GO'}
$lines+=@(
    "CREATE USER [$runner] FOR LOGIN [$runner];",
    "ALTER ROLE TandisSandboxDraftApplication ADD MEMBER [$runner];",
    "IF NOT EXISTS(SELECT 1 FROM dbo.RecoveryState WHERE Id=1 AND Reconciled=1) OR EXISTS(SELECT 1 FROM dbo.Invoices) OR EXISTS(SELECT 1 FROM dbo.SandboxInvoiceNumbers) THROW 53000,N'Clean recovery/numbering state invalid.',1;",
    "IF ISNULL(HASHBYTES('SHA2_256',REPLACE(TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.CommitSandboxExcel'))),NCHAR(13),N'')),0x)<>0xCF12495AEF3B97BAA1E1A0F85B5875DB2C71DF64F5E05FC861FEBA1A55CD03EE THROW 53000,N'027 commit definition mismatch.',1;",
    "IF ISNULL(HASHBYTES('SHA2_256',REPLACE(TRIM(NCHAR(10)+NCHAR(13)+N' ' FROM OBJECT_DEFINITION(OBJECT_ID(N'dbo.ReadSandboxExcelContext'))),NCHAR(13),N'')),0x)<>0x40CB0A65BF2B049D2259A48D6EC6EC719AC82A595E070F6172ABEDDF33382743 THROW 53000,N'027 context definition mismatch.',1;",
    "EXECUTE AS USER=N'$runner';",
    "IF ISNULL(IS_ROLEMEMBER('TandisSandboxDraftApplication'),0)<>1 OR ISNULL(IS_ROLEMEMBER('db_owner'),1)<>0 OR ISNULL(HAS_PERMS_BY_NAME('dbo.CommitSandboxIssue','OBJECT','EXECUTE'),0)<>1 OR ISNULL(HAS_PERMS_BY_NAME('dbo.CommitSandboxExcel','OBJECT','EXECUTE'),0)<>1 OR ISNULL(HAS_PERMS_BY_NAME('dbo.Invoices','OBJECT','UPDATE'),1)<>0 THROW 53000,N'Runner permissions invalid.',1;",
    "REVERT; IF @@TRANCOUNT<>1 THROW 53000,N'Unexpected migration transaction count.',1; COMMIT TRANSACTION;"
)
[IO.File]::WriteAllLines($driver,$lines,[Text.UTF8Encoding]::new($false))
Invoke-VMSql master "IF SUSER_ID(N'$runner') IS NOT NULL THROW 53000,N'Runner login appeared; stop.',1; CREATE LOGIN [$runner] FROM WINDOWS;"
Invoke-VMSql TandisWeb_Sandbox -InputFile $driver
# Register only after the transactional sequence and schema/permission guards succeed.
$finalizationLock=Enter-LauncherLock
try{
Write-LauncherJson (Join-Path $hostTools 'SqlSourceBaseline.json') $baseline
$manifest=@{ReleaseId=$id;Source=$PackageInventorySha256;Artifacts=(Get-ArtifactVersion $folder);BuiltUtc=[DateTime]::UtcNow.ToString('o')}
Write-LauncherJson (Join-Path $folder 'Manifest.json') $manifest
Write-LauncherJson (Join-Path $script:RuntimeRoot 'Deployment.json') @{ReleaseId=$id;Source=$manifest.Source;ActivatedUtc=$null}
$pins=@{PackageInventorySha256=$PackageInventorySha256;ReleaseId=$id;Source=$manifest.Source;Artifacts=$manifest.Artifacts;RecoveryProfile=$recoveryProfile;HistoricalImportProfile=$historicalImportProfile;InstallationComplete=$false;Files=@()}
foreach($file in @((Get-Item -LiteralPath (Join-Path $target 'Start-VM.ps1')),(Get-Item -LiteralPath (Join-Path $target 'VM-Contracts.ps1')))+@(Get-ChildItem -LiteralPath (Join-Path $target 'tools') -Recurse -File)){
    $pins.Files+=@{Path=[IO.Path]::GetRelativePath($target,$file.FullName);SHA256=(Get-FileHash -LiteralPath $file.FullName).Hash}
}
$identityPath=Join-Path $target 'InstallationIdentity.json'
Write-LauncherJson $identityPath @{Machine=$env:COMPUTERNAME;Operator=$who.Name;OperatorSid=$who.User.Value}
$pins.Files+=@{Path='InstallationIdentity.json';SHA256=(Get-FileHash $identityPath).Hash}
Write-LauncherJson (Join-Path $target 'VMInstallation.json') $pins
$channel=[TandisInvoice.Infrastructure.Backup.ManualBackupChannel]::Open($profile.ChannelRoot,$profile.OperatorIdentity,$true)
$lease=$channel.AcquireOperatorLease();try{$channel.InitializeMaintenance();$maintenance=$channel.ReadMaintenance();if($null -eq $maintenance -or $maintenance.State -cne 'Released'){throw 'Maintenance initialization failed.'}}finally{$lease.Dispose()}
& (Join-Path $hostTools 'Install-DesktopShortcuts.ps1')

if($EnableAutomaticStartup){& (Join-Path $hostTools 'AutomaticStartup.ps1') -Register}
$installationProof.State='Completed';$installationProof.ReleaseId=$id
Invoke-NativeAtomic $pendingPath ([Text.Encoding]::UTF8.GetBytes(($installationProof|ConvertTo-Json -Depth 8)))
$pins.InstallationComplete=$true;$pins.CompletionProofSha256=(Get-FileHash -LiteralPath $pendingPath).Hash
Write-LauncherJson (Join-Path $target 'VMInstallation.json') $pins
[IO.File]::Move($pendingPath,$completionPath) # Final commit, no overwrite; retain the proof permanently.
Assert-InstallationStartupReady
Write-Host ('نصب کامل شد؛ برنامه اجرا نشده است. بازیابی: '+$recoveryProfile.Enabled+'؛ هر بازیابی به تأیید جداگانه نیاز دارد.')
}finally{$finalizationLock.ReleaseMutex();$finalizationLock.Dispose()}
