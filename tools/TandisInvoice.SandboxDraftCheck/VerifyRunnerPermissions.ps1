# Read-only. Run as the real dedicated Windows user, not SQL impersonation.
# Standard input contains only names from SQL server catalog metadata, no secrets.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Data
$c=$null
function ReadRows([string]$sql) {
    $q=$c.CreateCommand();$q.CommandText=$sql;$q.CommandTimeout=15;$r=$null
    $rows=New-Object 'System.Collections.Generic.List[object]'
    try {$r=$q.ExecuteReader();while($r.Read()){$row=[ordered]@{};for($i=0;$i -lt $r.FieldCount;$i++){if($r.IsDBNull($i)){$row[$r.GetName($i)]=$null}else{$row[$r.GetName($i)]=$r.GetValue($i)}};$rows.Add([pscustomobject]$row)}}
    finally {if($r){$r.Dispose()};$q.Dispose()}
    return $rows.ToArray()
}
try {
    $inputData=[Console]::ReadLine() | ConvertFrom-Json
    if($null -eq $inputData -or $inputData.Approved -ne 'ReadOnlyPermissionVerification'){throw 'Verification payload missing.'}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    if(-not $identity.IsAuthenticated -or $identity.Name -ine ([Environment]::MachineName+'\TandisSandboxRunner')){throw 'Unexpected Windows identity.'}
    if(([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator token rejected.'}
    $c=New-Object System.Data.SqlClient.SqlConnection 'Data Source=lpc:.\TANDIS_TEST;Initial Catalog=TandisWeb_Sandbox;Integrated Security=True;Connect Timeout=5;Pooling=False;ApplicationIntent=ReadOnly'
    $c.Open()
    $target=@(ReadRows "SELECT DB_NAME() AS [DbName],CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')) AS [InstanceName],CONVERT(nvarchar(128),SERVERPROPERTY('MachineName')) AS [MachineName],CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')) AS [Transport],CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme')) AS [AuthScheme],ORIGINAL_LOGIN() AS [OriginalLogin],SUSER_SNAME() AS [CurrentLogin],SUSER_SID() AS [LoginSid],IS_SRVROLEMEMBER('sysadmin') AS [Sysadmin],IS_ROLEMEMBER('TandisSandboxDraftApplication') AS [DraftRole]")[0]
    if($target.DbName -cne 'TandisWeb_Sandbox' -or $target.InstanceName -cne 'TANDIS_TEST' -or $target.MachineName -ine [Environment]::MachineName -or $target.Transport -ne 'Shared memory' -or $target.AuthScheme -notin @('NTLM','KERBEROS') -or $target.OriginalLogin -ine $identity.Name -or $target.CurrentLogin -ine $identity.Name -or $target.Sysadmin -ne 0 -or $target.DraftRole -ne 1){throw 'Target/authentication/SQL role mismatch.'}
    if([Security.Principal.SecurityIdentifier]::new([byte[]]$target.LoginSid,0).Value -ne $identity.User.Value){throw 'Windows/SQL SID mismatch.'}
    $server=@(ReadRows "SELECT permission_name AS [PermissionName] FROM sys.fn_my_permissions(NULL,'SERVER') WHERE permission_name<>N'CONNECT SQL'")
    if($server.Count){throw 'Unexpected effective server permission.'}
    $control=@(ReadRows "SELECT HAS_PERMS_BY_NAME(DB_NAME(),'DATABASE','CONTROL') AS [CanControl]")[0]
    if($control.CanControl -ne 0){throw 'Unexpected database CONTROL permission.'}
    $roles=@(ReadRows "SELECT name AS [RoleName] FROM sys.user_token WHERE type=N'DATABASE ROLE'")
    if(@(Compare-Object @('public','TandisSandboxDraftApplication') @($roles | ForEach-Object {$_.RoleName})).Count){throw 'Unexpected database role.'}
    $grants=@(ReadRows "SELECT name AS [ObjectName] FROM sys.procedures WHERE schema_id=SCHEMA_ID('dbo') AND HAS_PERMS_BY_NAME(N'dbo.'+name,'OBJECT','EXECUTE')=1")
    if(@(Compare-Object @('OpenSandboxDraftTransaction','ReadSandboxInvoice','ReadSandboxDraftRequest','SaveSandboxDraft') @($grants | ForEach-Object {$_.ObjectName})).Count){throw 'Required-only procedure EXEC mismatch.'}
    $q=$c.CreateCommand();$q.CommandTimeout=15
    try {
        $q.CommandText='SELECT ISNULL(HAS_PERMS_BY_NAME(@object,''OBJECT'',@permission),0)'
        $null=$q.Parameters.Add('@object',[Data.SqlDbType]::NVarChar,128)
        $null=$q.Parameters.Add('@permission',[Data.SqlDbType]::NVarChar,32)
        foreach($table in @('Invoices','InvoiceItems','InvoiceReplacements','AuditLogs','InvoiceStatusHistory','SandboxDraftRequests','CompanySettings')) {
            foreach($permission in @('SELECT','INSERT','UPDATE','DELETE','ALTER','REFERENCES','TAKE OWNERSHIP')) {
                $q.Parameters['@object'].Value='dbo.'+$table;$q.Parameters['@permission'].Value=$permission
                if([int]$q.ExecuteScalar() -ne 0){throw 'Unexpected direct table permission.'}
            }
        }
        $q.Parameters['@object'].Value='dbo.AllocateSandboxPersistenceId';$q.Parameters['@permission'].Value='EXECUTE'
        if([int]$q.ExecuteScalar() -ne 0){throw 'Internal allocator EXEC allowed.'}
        $q.Parameters.Clear();$q.CommandText='SELECT HAS_DBACCESS(@database)'
        $null=$q.Parameters.Add('@database',[Data.SqlDbType]::NVarChar,128)
        foreach($name in $inputData.OtherUserDatabases) {
            $q.Parameters['@database'].Value=$name
            $access=$q.ExecuteScalar()
            if($access -is [DBNull] -or [int]$access -ne 0){throw 'Unexpected or unverifiable access to another user database.'}
        }
    } finally {$q.Dispose()}
    [pscustomobject]@{Passed=$true;WindowsIdentity=$identity.Name;Sysadmin=$false;DatabaseRole='TandisSandboxDraftApplication';ProcedureExecCount=4;DirectTableAccess=$false;OtherUserDatabaseAccess=$false;ApplicationDataWritten=$false} | ConvertTo-Json -Compress
} catch {
    [pscustomobject]@{Passed=$false;Error=$_.Exception.Message} | ConvertTo-Json -Compress
    exit 1
} finally {if($c){$c.Dispose()}}
