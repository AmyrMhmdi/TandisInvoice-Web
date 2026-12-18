# 005 guarded execution plan — NOT EXECUTED

Separate execution approval is required. Do not execute 004, enroll a runtime SQL user, enable API persistence, or insert synthetic invoices in this schema-only step.

005 depends on installed 001–003, not 004. It defines its own allocator. SQL Server 2022+, compatibility >=130, the shared exclusive transaction gate, trusted bank FK and enabled audit/history protection are mandatory. Its fail-fast checks reject partial installations and unexpected invoice triggers. DDL, request evidence and permissions are transactional.

## One execution path

Run on this development PC from D:\TandisInvoice-Web, with the API stopped. The complete 005 file must have SHA-256 F19FC336595896281122630D072B9AEE6EEF9071C83B593A6ADD747895CA3356.

Before the sole invocation, use a fresh Windows-authenticated local connection to verify ONLINE/Shared memory/TANDIS_TEST/TandisWeb_Sandbox; installed 001–003 definitions; absence of all 005 objects/role and both 004 procedures; empty invoice/item/replacement/bank/audit/history tables. Preserve the SHA-256 hashes of 001–004. Record row counts and full-row SHA-256 fingerprints of all ten original tables (ordered by primary key). Compute JSON hashes inside SQL; return only short hashes/counts through SqlDataReader, not long SQLCMD JSON.

Use this guarded command ONLY after those checks pass:

~~~powershell
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath 'D:\TandisInvoice-Web'
$sqlcmd = 'C:\Program Files\Microsoft SQL Server\Client SDK\ODBC\170\Tools\Binn\SQLCMD.EXE'
$file = 'D:\TandisInvoice-Web\src\TandisInvoice.SqlServer\Migrations\005_SandboxDraftPersistence.sql'
$expected = 'F19FC336595896281122630D072B9AEE6EEF9071C83B593A6ADD747895CA3356'
if (!(Test-Path -LiteralPath $sqlcmd)) { throw 'Verified Microsoft sqlcmd unavailable.' }
if ((Get-FileHash -LiteralPath $file).Hash -cne $expected) { throw '005 changed: review again.' }
foreach ($line in ((Get-Content -LiteralPath $file -Raw) -split '\r?\n')) {
    $value = $line.Trim()
    if (($value.StartsWith(':') -and $value -cne ':ON ERROR EXIT') -or
        $value.StartsWith('!!') -or $value -match '^USE\s') { throw 'Unexpected command/database switch.' }
}
$common = @('-S','lpc:.\TANDIS_TEST','-E','-d','TandisWeb_Sandbox','-f','65001','-b','-V','11','-r','1','-l','5')
$precheck = @'
SET NOCOUNT ON;
IF DB_NAME()<>N'TandisWeb_Sandbox'
 OR ISNULL(CONVERT(nvarchar(128),SERVERPROPERTY('InstanceName')),N'')<>N'TANDIS_TEST'
 OR ISNULL(CONVERT(nvarchar(40),CONNECTIONPROPERTY('net_transport')),N'')<>N'Shared memory'
 OR CONVERT(nvarchar(60),DATABASEPROPERTYEX(DB_NAME(),'Status'))<>N'ONLINE'
 THROW 51400,N'Wrong/offline/nonlocal sandbox.',1;
IF DATABASE_PRINCIPAL_ID(N'TandisSandboxDraftApplication') IS NOT NULL
 OR OBJECT_ID(N'dbo.SandboxDraftRequests') IS NOT NULL
 OR OBJECT_ID(N'dbo.SaveSandboxDraft') IS NOT NULL
 OR OBJECT_ID(N'dbo.AllocateSandboxPersistenceId') IS NOT NULL
 OR OBJECT_ID(N'dbo.OpenSandboxDraftTransaction') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxInvoice') IS NOT NULL
 OR OBJECT_ID(N'dbo.ReadSandboxDraftRequest') IS NOT NULL
 OR OBJECT_ID(N'dbo.SaveBankAccount') IS NOT NULL
 OR OBJECT_ID(N'dbo.AllocateBankWriteId') IS NOT NULL
 THROW 51401,N'Unexpected 004 or partial/existing 005 objects.',1;
IF EXISTS(SELECT 1 FROM dbo.Invoices) OR EXISTS(SELECT 1 FROM dbo.InvoiceItems)
 OR EXISTS(SELECT 1 FROM dbo.InvoiceReplacements) OR EXISTS(SELECT 1 FROM dbo.BankAccounts)
 OR EXISTS(SELECT 1 FROM dbo.AuditLogs) OR EXISTS(SELECT 1 FROM dbo.InvoiceStatusHistory)
 THROW 51402,N'Sandbox is no longer empty; review required.',1;
SELECT N'Prechecks passed';
'@
& $sqlcmd @common -Q $precheck
if ($LASTEXITCODE -ne 0) { throw 'STOP: precheck failed; no migration executed.' }
if ((Get-FileHash -LiteralPath $file).Hash -cne $expected) { throw '005 changed after precheck.' }

# The only migration invocation; no loop, retry, repair or reset.
& $sqlcmd @common -i $file
$code = $LASTEXITCODE
Write-Output ('005 SQLCMD exit code: ' + $code)
if ($code -ne 0) { throw 'STOP: inspect rollback state using a fresh read-only connection. Never rerun.' }
if ((Get-FileHash -LiteralPath $file).Hash -cne $expected) { throw '005 file changed.' }
~~~

-b -V 11 makes severity >=11 fatal, including severity-15 compile errors. SQLCMD :ON ERROR EXIT closes the connection on a failing batch; any still-open migration transaction rolls back. DDL syntax/behavior is not proven by text review.

## Fresh-connection read-only verification

After exit code 0, verify once using SqlDataReader:

- Exactly five new procedures: AllocateSandboxPersistenceId, OpenSandboxDraftTransaction, ReadSandboxInvoice, ReadSandboxDraftRequest, SaveSandboxDraft; EXECUTE AS OWNER.
- New empty SandboxDraftRequests table; its PK, trusted non-cascade invoice FK, two enabled JSON checks and enabled INSTEAD OF UPDATE/DELETE append-only trigger.
- TandisSandboxDraftApplication has four EXECUTE grants, one allocator EXECUTE denial, and 49 direct-table permission denials across seven tables. No role members, no direct table grants.
- All ten original table row counts/fingerprints match the retained pre-execution baseline. Original primary-key order: Id, except InvoiceItems(InvoiceId,LineNumber) and InvoiceReplacements(InvoiceId,Position).
- CompanySettings.NextInvoiceNumber unchanged, no invoices/items/audits/history/request records created, no 004 objects, and 001–005 file hashes unchanged.

On ANY execution or verification failure: STOP. Fresh read-only inspection may establish database/object/rollback state. Never retry, repair, reset, drop or recreate automatically. Do not execute 004.

## Later runtime prerequisites (separate authorization)

The API needs Microsoft.Data.SqlClient 7.1.2 and its required NuGet dependencies, referenced by TandisInvoice.Api. It is not locally cached; nothing has been downloaded or added to package/lock files. Windows authentication does not require the optional Azure authentication extension.

Keep SandboxDraft:Enabled false. A later approved runtime test must use the fixed local sandbox, trusted Windows identity/SID allowlist and a least-privileged SQL user enrolled in the draft role. Do not use a browser-supplied actor or enable production access.

Each logical POST must retain one UUID Idempotency-Key across network retries and process restarts, with the same actor and unchanged request. A new edit uses a new key. The original response is durable and immutable even after later revisions. Different actor/payload with the same key returns 409; uncertain commit returns 503 with instructions to reuse the key. Failed transactions consume neither key, draft identity nor invoice number. No evidence expiry/cleanup is implemented.

