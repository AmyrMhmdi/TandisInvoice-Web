# Manual database backup: protected application/operator channel

Source implementation only. No provisioning, operator session, backup, restore or live acceptance was executed by this batch. Existing full-checkpoint/restore/receipt workflows and API SQL permissions are unchanged. This channel uses the existing **fixed local `TANDIS_TEST / TandisWeb_Sandbox`, SQL Server 2022+** operator; production target generalization remains separate.

## Contract

All authenticated application users use the existing `TandisSandboxDraftPersistence` policy, equally; there is no administrator/user role split. Requests contain only a server-created ID, authenticated actor, timestamp and the fixed `DatabaseBackupOnly` operation. Clients cannot select SQL, paths, executables or operator identities. POST requires same-origin/custom idempotency header; status and download require authentication and the request's actor. No listing of other users' requests exists.

The normal API identity can write **Requests only**. Results/downloads are operator-written and API-read-only. Root/ancestor ACLs, owners, explicit protected directory ACLs, allowed readers/writers, actual process identities and reparse paths are checked fail-closed. The API service must remain the restricted `MACHINE\TandisSandboxRunner`, not an administrator or operator. Temporary messages/files are flushed, closed and renamed within their directory before publication. Invalid, partial or inaccessible messages grant no authority.

The separately and deliberately started operator session delegates **Backup-only approval** to fresh requests from this protected channel, for any authenticated Tandis user. It invokes `ExecuteBackupOnly`, retaining its independent SQL identity, fixed-target/family, permissions, path/ACL/capacity, CHECKSUM, HEADERONLY and VERIFYONLY safeguards. It does not authorize Restore, CHECKDB or receipt stages. The old `--backup-only-session` marker-approval workflow is unchanged. The listener waits for explicit user requests; it is not an automatic backup schedule.

A global operator lease prevents concurrent listeners. A durable started marker prevents automatic re-execution after an uncertain interruption. Requests older than 15 minutes expire. At most four pending requests can be queued. Duplicate request keys return the same job. Partial backups/results are retained, never automatically deleted or retried. Restarting the operator marks interrupted work rather than running it again.

Only a verified backup under the operator-configured proof root is copied to a request-ID-derived result filename. The copy is hashed before `Ready` is published. Download is a leased read stream with length/SHA-256 revalidation, an invariant date/time filename, no-store/nosniff and no arbitrary paths or range handling. Status JSON exposes no filesystem paths, commands or provider messages. Coverage is **DATABASE-ONLY**; external workbooks/templates/proofs/configuration/application files are excluded. No restore-tested receipt is fabricated.

## Separately approved Windows provisioning — NOT executed

Choose the actual independent Windows operator account (for example the existing authorized SQL operator), and provision these **new** directories on the trusted local NTFS system path. Create with inheritance disabled from creation, using the existing protected-folder security procedure; do not first expose an inherited writable directory. Do not modify `C:\`, `C:\ProgramData`, the existing proof-root ACLs, SQL permissions or server services.

| Directory | SYSTEM / Administrators | Actual operator account | `MACHINE\TandisSandboxRunner` |
|---|---|---|---|
| `C:\ProgramData\TandisInvoice-BackupChannel` | Full Control | Modify, inherited to children where allowed | RX on directory only |
| `...\Requests` | Full Control | Modify | Directory RX + Write; files inherit Modify for atomic create/read/rename; no access elsewhere |
| `...\Results` | Full Control | Modify | Directory RX; files inherit Read only |

All three directory DACLs must be protected/explicit; owners must be operator, SYSTEM or Administrators. No broad Users/Authenticated Users entries, Creator Owner wildcard grants, SQL-service writes to the channel, or API write/delete/ownership/permission-changing access to root/Results. Request files may be API-owned. SQL service access to the **existing proof root** remains as already provisioned. Allow enough additional disk capacity for the copied download file. This task creates no ACL or permission-management tool and grants nothing automatically.

## Separately approved activation

1. Provision and verify the directories/ACLs above under an authorized Windows account. Reuse the existing operator SQL BACKUP and service-metadata permissions; do not grant backup/restore SQL rights to the API.
2. Configure the three existing .NET settings in `src/TandisInvoice.Api/appsettings.Development.json` (shipped disabled): `ManualBackup:Enabled=true`, `ManualBackup:ChannelRoot=C:\ProgramData\TandisInvoice-BackupChannel`, `ManualBackup:OperatorIdentity=<actual Windows operator account>`. Equivalent process-scoped .NET environment overrides are supported; do not set global machine credentials/settings. Activate through the normal approved build/launcher procedure while preserving all current launcher options. No automatic restart is part of this batch.
3. After explicit authorization to service user-requested backups, manually run the built operator **as that independent account**:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\SqlBackup\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --backup-channel-session 'C:\ProgramData\TandisInvoice-BackupChannel' 'C:\ProgramData\TandisInvoice-SandboxProofs' 'NT Service\MSSQL$TANDIS_TEST'
```

The API never starts this process. Ctrl+C stops the listener after the current operation completes; it does not stop the web server. Do not start multiple sessions or retry failed/uncertain requests automatically. Provisioning a Windows service is optional future deployment work, not performed here.

4. Separately approve one real browser acceptance: request, real progress, verified `.bak` download, matching hash/size, and restricted/unauthenticated access rejection. No live replacement/restore is implemented. SQL Server may write its normal backup/msdb history during this later authorized test; no invoice/numbering data is edited.

The browser download follows the existing Blob-based download pattern; large-database browser memory/transfer behavior still needs deployment-scale acceptance. Backend copying/hashing/downloading uses streams. A completed database-only backup is not a current-state Import/Sync/Correction recovery receipt.

## Managed launcher activation (2026-11-29)

The normal Windows launcher now builds and hashes a release-local operator, launches it hidden under the configured independent operator account, and waits up to 15 seconds for a protected, host-bound heartbeat. The API never launches executables or receives SQL privileges. The existing channel-wide exclusive lease remains authoritative: an old manual listener blocks activation; it is never killed automatically. A healthy managed listener can be reused. The worker checks the API PID, creation time and exact release image using limited process-query access. On host exit it stops taking work and finishes in-flight work without cancelling SQL. Transient queue I/O failures have a bounded three-attempt limit; fatal security/identity errors stop closed and require rerunning the launcher, rather than silently relaxing protection.

Only the operator writes the readiness heartbeat in protected Results. Fresh requests require a heartbeat less than ten seconds old; an existing idempotency key remains readable/recoverable even if the worker is unavailable. A second active request for the same actor is rejected under the existing enqueue lock. Durable started markers and existing CHECKSUM/HEADERONLY/VERIFYONLY, maintenance, actor ownership, hash-verified streaming download and ACL checks remain unchanged. Existing uploaded-file validation is preserved; no restoration or schedule is added. Browser polling retries transient read errors using GET and the same job ID, never creates a new request automatically. Failure messages remain Persian and expose no paths or provider errors.

Activation is a separately approved launcher deployment with all existing profile switches preserved. No backup is created by launcher startup: SQL backup runs only following an authenticated explicit manual request. Routine browser acceptance, including actual automatic download, remains with the user.
