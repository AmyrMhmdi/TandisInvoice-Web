# Manual restore file validation (local sandbox)

This stage accepts a database-only `.bak`, never replaces a database, and never creates a restore-verified receipt. Existing backup/download behavior is unchanged.

## Activation, separately approved

- API: `ManualRestoreValidation:Enabled=true` (absent means false). Reuse `ManualBackup:ChannelRoot` and `ManualBackup:OperatorIdentity`; do not give the API SQL restore privileges.
- Explicit operator session, under the existing authorized Windows operator, using the existing protected directories:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\RestoreValidation\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --backup-and-validate-channel-session 'C:\ProgramData\TandisInvoice-BackupChannel' 'C:\ProgramData\TandisInvoice-SandboxProofs' 'NT Service\MSSQL$TANDIS_TEST'
```

The old `--backup-channel-session` remains backup-only. Do not run two sessions together; both use the existing exclusive operator lease. No session or API was started during implementation.

## Trust boundary and bounds

- Same authenticated application policy for all users; requests/results are bound to the Windows user, random request ID, length and SHA-256. No client paths or commands are accepted.
- Raw upload: 512 bytes–128 MiB, two-minute transfer timeout, 4 retained uploads maximum (512 MiB total plus protected copies). One upload at a time, published by flush/close/atomic same-directory rename. Incomplete uploads fail closed. Same-key reuploads must match the original bytes and metadata.
- Uses existing Requests API-write ACLs and Results operator-write/API-read ACLs. No ACL/owner/SQL permission changes. SQL never reads an API-writable upload directly: the operator holds it read-only, copies into a unique protected proof folder, rechecks SHA-256 and existing ACL policy, and holds the protected file against writes/deletion during SQL inspection.
- The explicit operator session is authorization for **file verification only**. It checks exact local Windows/SQL identity, full single-set backup, database family/server, supported SQL version, checksum flag, HEADERONLY, VERIFYONLY WITH CHECKSUM, FILELISTONLY and a unique nonexisting isolated database/MDF/LDF plan. Arbitrary SQL backup files from other databases/servers are rejected. Compatibility is deliberately limited to the existing local sandbox identity.
- No public file path, operator command, credentials or SQL error text is returned. Safe validation categories are shown in Persian. Provider/ACL failures remain failed, never verified. Operator needs its existing metadata/backup inspection permissions and SQL service needs read access to the protected copy; if either is missing, stop for the existing operator provisioning procedure. No automatic grants.
- Retained staging/proof evidence is not automatically deleted. At 4 uploads the operator must review and separately authorize retirement of completed staging files; do not delete pending/uncertain requests or overwrite evidence. This limit is intentional, not an unlimited upload service.

## Results and next boundary

`Queued` is only a successfully hashed upload, not a valid backup. `FileVerified` means SQL file checks passed and a private isolated plan exists. `IsolatedRestoreVerified`, `CheckDbPassed` and `LiveRestoreEnabled` always remain false. No actual restore, CHECKDB, backup or receipt insertion is possible through these endpoints.

After separately approved activation, select the downloaded Tandis backup and check it once. Retain `RestoreFileValidated.json` and `IsolatedRestorePlan.json` in the generated protected proof folder. A **separately authorized** future isolated restore must revalidate the hash, backup identity, current SQL identity and target/file nonexistence, restore without REPLACE, then verify identity, read-only isolation, DBCC CHECKDB and database consistency using existing operator safeguards. This stage does not claim those checks passed. Active database replacement/reconnection remains unimplemented and disabled.

The file covers SQL database records only; application binaries/configuration, credentials, external workbooks and other external files are not included. No real SQL or browser acceptance was performed in this coding task.
