# SQL sandbox backup / isolated restore verification

## Standalone database-only operator mode — offline implementation

`--backup-restore-operator --backup-only-session <protected-root> <actual-SQL-service-account>` creates only one uniquely named `TandisWeb_Sandbox_<UTC timestamp>_UTC_<operation>.bak`. It uses the existing Windows operator identity, fixed local shared-memory sandbox connection, trusted-path/ACL/service-account/capacity guards and a fresh **Backup** approval through `Approve-BackupStage.ps1`. Normal API identity remains rejected and receives no permissions. No web endpoint or download channel is added.

The shared SQL implementation performs COPY_ONLY/CHECKSUM/STOP_ON_ERROR/NOINIT, exact single-set HEADERONLY identity/family/checksum checks, VERIFYONLY with checksum and a SHA-256 file hash. There is no RESTORE DATABASE, CHECKDB, digest-based recovery authorization or receipt insertion in this mode. It does not require create/restore-database or receipt-INSERT privileges. Existing full checkpoint, isolated restore and receipt-only modes retain their commands and safeguards.

`BackupOnlyStarted.json` and `BackupOnlyCompleted.json` remain inside the unique operation directory. Completion explicitly says `DATABASE-ONLY`, `RestoreVerified=false`, `CheckDbPassed=false`, `ReceiptCreated=false`; it cannot substitute for a protected recovery receipt. External workbooks, templates, proof files, configuration and application files are **not included**. The SQL backup includes the database's stored business/audit/request data at SQL Server's backup-consistent recovery point, not a claimed unchanged-state application checkpoint. Failed/partial files are retained with sanitized failure metadata; no retries, deletion or restore occur automatically.

Prepare only, **not authorization to execute**:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\SqlBackup\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --backup-only-session 'C:\ProgramData\TandisInvoice-SandboxProofs' 'NT Service\MSSQL$TANDIS_TEST'
# After separately approving the exact Backup action, use the existing helper
# with the pending path/hash printed by the still-running operator:
# pwsh -NoProfile -File tools/TandisInvoice.SandboxDraftCheck/Approve-BackupStage.ps1 -PendingPath '<printed path>' -PendingSha256 '<printed hash>'
```

Real backup execution and SQL/filesystem acceptance of this new mode remain unverified until separately authorized. HEADERONLY/VERIFYONLY are file-verification commands; neither restores a database nor establishes restore-tested recovery.

## Final receipt-only acceptance — PASS, 2026-11-21

The existing verified backup, VERIFYONLY, isolated restore and CHECKDB evidence was reused without rerunning any stage, test or build. The existing operator build ran `--receipt-only-session Import` against local `TANDIS_TEST / TandisWeb_Sandbox` as `AMYR\Amyr`. Protected ACLs, pinned evidence/backup hashes, source/restore identity and family, restored isolation, unchanged source/restored digests and duplicate protection passed before the fresh approval boundary and were rechecked as implemented before the final transaction.

Fresh session `e6228e26777f4c91984b84c091c3695b`, PID9104, received separate explicit Receipt approval. Operator exit code 0; receipt `68858d3d-8451-47b3-8467-85eb04f45224` was committed at `2026-11-21T10:00:18.8225639+03:30`. A fresh read-only SQL connection verified every stored receipt field, actor, timestamp and exactly ONE matching Import receipt. Manifest and original backup file hashes were independently rechecked and matched.

- Protected manifest: `C:\ProgramData\TandisInvoice-SandboxProofs\e6228e26777f4c91984b84c091c3695b.json`; SHA-256 `84CB0854396FF8A8F47B23456531574D1EB700A6E6BDE6610BED77014D08977C`.
- Original backup: `fbaef8fccc764e66bc6487b820c048a4.bak`; SHA-256 `AC52DCA343DB90C8012868607CF89BAB4F3791BB8F13A013835D13C44C12888B`.
- State: `5241D3A23983EB6E1D9AAB0182AF0CD548825D0054444914E452EB1F92DDD215`; existing restored target: `TandisWeb_RestoreCheck_051c5f3cca974371a0713a429cd0d56e`.
- Retained evidence pins (Started / BackupVerified / RestoreVerified): `4DE7566CF6510EAC0AF30977197FFB3C81F54A366BBEE71D60D7E393A916BB73` / `3993DADBD570A26721F2DE953086252980C92D184487082D41840FA3635C1578` / `F2493FA614A0DB3251936E75F5F7D61837280F7954D7BDFA64475C789747CE5C`.
- Fresh `ReceiptSource.json`, pending/approval evidence and `Completed.json` remain in the session directory. Original evidence and failed-session history remain untouched; no logs were reconstructed.

Acceptance is complete for this unchanged-state **Import receipt only**. No source financial/history/numbering records or permissions were changed, no migration/deployment occurred, and Excel import or other sensitive operations were NOT enabled. Web proof-folder access remains ungranted. Sync/correction require their own purpose-specific evidence and authorization; this receipt does not authorize them. Earlier blocked/pending sections below are retained historical checkpoints, superseded by this result.

## Independent receipt-only capability — implemented, not executed

The existing operator now accepts:

```text
--backup-restore-operator --receipt-only-session Import <protected-root> <SQL-service-account> <retained-operation-N> <Started-SHA256> <BackupVerified-SHA256> <RestoreVerified-SHA256> <backup-SHA256>
```

This path supports the retained Import scope only. It does not call the full/restore-only workflow or execute BACKUP, RESTORE, VERIFYONLY or CHECKDB. It pins all three existing evidence files and the original backup, validates protected paths/ACLs, the authenticated operator, actual local SQL identity/service, family, restored isolation and current source/restored digests. Evidence/backup read leases prevent concurrent file replacement. Existing source write-gate and serializable transaction protect the final digest, duplicate check and receipt insertion.

A fresh operation directory records `ReceiptSource.json` binding the retained evidence hashes, actor, restored database and state to a NEW Receipt pending request. The existing PID/start-time/executable/token/15-minute approval mechanism applies; old approval markers are never reused. Following approval, isolation/backup/state/duplicate guards run again; a new protected manifest and Import checkpoint are recorded, followed by `Completed.json`. No automatic retry, cleanup, permission change or feature enablement. A failure or uncertain commit must be reconciled read-only before any further attempt.

Focused offline verification: 15 new cases confirmed (14 passed in the focused run; the single source-guard assertion used the wrong local variable name, was corrected and passed alone). Initial test compilation also required an explicit System.IO import. Existing passed tests were not rerun. One operator Debug build with --no-restore to TestOutput/SqlBackup/operator passed with 0 warnings/errors; scoped diff check passed. These checks do not claim live receipt acceptance.

No receipt-only operator session or SQL write was executed during implementation. Existing real backup/restore/CHECKDB evidence remains unchanged. Next action: separately authorize preparation of the receipt-only session with pinned existing evidence, then explicitly approve its fresh Receipt stage. Protected Excel and other sensitive operations remain disabled independently.

## Final receipt checkpoint — BLOCKED, 2026-11-21

Existing backup/VERIFYONLY/isolated RESTORE/CHECKDB evidence was reused; none of those stages was rerun. `RestoreVerified.json` exists for operation `051c5f3cca974371a0713a429cd0d56e`. The original backup SHA-256 still matches `AC52DCA343DB90C8012868607CF89BAB4F3791BB8F13A013835D13C44C12888B`. Fresh read-only SQL confirmed local `TANDIS_TEST / TandisWeb_Sandbox`, operator `AMYR\Amyr`, source ONLINE/read-write/MULTI_USER, and the exact RestoreCheck target ONLINE/READ_ONLY/RESTRICTED_USER. No Import receipt existed for source state `5241D3A23983EB6E1D9AAB0182AF0CD548825D0054444914E452EB1F92DDD215` at the pre-approval check.

The Receipt pending hash was verified and its operator was initially live, but the separately approved existing stage approver then failed closed: `Process with an Id of 13160 is not running.` It published no `Receipt.allow`; the final manifest and `Completed.json` remain absent. Retained `Failed.txt` reports incomplete/uncertain verification and requires evidence inspection before further action. No receipt write was authorized to the waiting operator by this attempt; no successful receipt is claimed. The exact process-exit cause is not established by that generic failure file.

STOP boundary: the existing process-bound receipt session is no longer usable. Do not reuse its marker, rerun completed SQL stages, or fabricate logs. A separately scoped, reviewed receipt-only continuation from retained evidence is required before another write approval. Protected operations remain disabled; web proof-folder access is still not granted. No new tests, backup, restore, CHECKDB, migration, permission change or deployment occurred in this finalization attempt.

## Isolated RESTORE acceptance — PASS, 2026-11-21; STOPPED before CHECKDB

After explicit Restore-only approval, fresh session PID13160 passed pending SHA/process/expiry checks, source identity/family and ONLINE guards, existing backup SHA, target nonexistence and unused/no-reparse MDF/LDF location checks. Only `TandisWeb_RestoreCheck_051c5f3cca974371a0713a429cd0d56e` was restored from the original verified backup. No new backup, WITH REPLACE, source restore/DML, permissions/ACL change or automatic retry.

Fresh read-only postcheck PASS: source `TandisWeb_Sandbox` ONLINE/read-write/MULTI_USER; isolated target ONLINE/READ_ONLY/RESTRICTED_USER, Service Broker disabled. Separate target files: operation directory `051c5f3cca974371a0713a429cd0d56e/restore-0.mdf` and `restore-1.ldf`. TargetPreflight.txt and RestorePostcheck.txt retained in that directory. Do NOT rerun this successful restore.

The operator is awaiting separate **CheckDb** approval. Pending SHA-256: `8951C1B84E4C546A4992A4090F19C0ADE03A3244F8039F4E76491F6539FA5802`. CheckDb.allow absent and Receipt request not created at postcheck. CHECKDB, restored-versus-source digest completion and protected receipt are NOT RUN/NOT VERIFIED. Validate live session/15-minute expiry before further approval; never replay a stale marker or recreate the restored database. Receipt still needs another independent approval after successful integrity checks. Protected application features remain OFF; evidence and isolated database retained.

## Fresh restore-only preparation — 2026-11-21 (not executed)

Existing backup `fbaef8fccc764e66bc6487b820c048a4.bak` SHA-256 confirmed unchanged. Minimal `--restore-only-session` support skips BACKUP, pins original Started.json/BackupVerified.json hashes, checks the current source state/family against the retained checkpoint and uses a NEW operation folder/target. No old approval marker is consumed. Independent Restore, CheckDb and Receipt approval boundaries now exist. Only the changed operator was compiled; no prior test suite rerun.

Prepared target: `TandisWeb_RestoreCheck_051c5f3cca974371a0713a429cd0d56e`; separate restore files under `C:\ProgramData\TandisInvoice-SandboxProofs\051c5f3cca974371a0713a429cd0d56e\`. Fresh read-only SQL guard confirmed exact TANDIS_TEST/TandisWeb_Sandbox and target DB_ID NULL. Scope/ACL/header/VERIFYONLY and snapshot guards reached the Restore approval boundary. As of preparation: operator PID13160, pendingAt `2026-11-20T23:05:22.6321615+00:00`, no Restore.allow, no SQL restore/CHECKDB/receipt executed. Pending request is valid for 15 minutes only; after expiry prepare another fresh restore-only session from the SAME backup, never restart backup creation or overwrite markers.

Restore.pending.json SHA-256: `0449E753B7089678C6DE1A293F59496AEE390A802337C1CB6C165CAC5A794E31`. Any execution requires NEW explicit approval for this exact live session. Target absence/backup hash and file nonexistence are checked again immediately after approval, before SQL RESTORE; no WITH REPLACE. CheckDb and Receipt remain separately unapproved.

## Approval-marker race correction — offline PASS, 2026-11-21

The shared approver now writes a unique same-directory temporary file, flushes to disk, closes it, and publishes with non-overwriting atomic File.Move. The existing pending SHA-256, stage/token, process image/start-time, path and timeout binding checks remain intact. No automatic retry, overwrite, ACL change or old marker removal. The production marker reader permits Read|Delete sharing only to allow the rename handle to finish (NOT concurrent writes); length must be exactly 32 bytes and the original exact-token check still follows. Invalid/incomplete/locked/inaccessible markers fail closed.

One focused offline regression scenario PASS: 100 concurrent-reader publications using the actual reader, exact contents, no retry, conflict/no-overwrite, partial-token and writer-locked-file rejection. The initial regression exposed that a reader without delete sharing can still collide with the Windows rename handle; the corrected reader then passed. Only the changed operator was compiled, 0 warnings/errors; no implementation suite repeated. Existing real backup SHA-256 was re-read and remains `AC52DCA343DB90C8012868607CF89BAB4F3791BB8F13A013835D13C44C12888B`.

Resume boundary: the old process 9620 already exited; its retained markers/session must NOT be reactivated or overwritten. Marker handling is ready, but a fresh restore-only continuation with new session binding and immediate identity/hash/absence guards must be prepared and separately approved. Reusing the all-at-once/initial approval-session command would create another backup and is NOT authorized. Reuse the verified `fbaef8fccc764e66bc6487b820c048a4.bak`; restore/CHECKDB and receipt still need independent fresh approval. No real approval marker, SQL, new backup, restore, CHECKDB or receipt was executed in this correction batch.

## First controlled real acceptance — STOPPED after backup, 2026-11-21

Three separate approval boundaries were added to the existing operator (`--approval-session`); the previous all-at-once mode was NOT used. New operator code was compiled only; old offline tests were not repeated. Immediate source identity/permissions/protected-path checks passed. Operation `fbaef8fccc764e66bc6487b820c048a4`, purpose Import, operator process 9620. One separately approved COPY_ONLY/checksummed backup completed; HEADERONLY, VERIFYONLY and file-list validation passed. Backup: `C:\ProgramData\TandisInvoice-SandboxProofs\fbaef8fccc764e66bc6487b820c048a4.bak`, 10,276,864 bytes, SHA-256 `AC52DCA343DB90C8012868607CF89BAB4F3791BB8F13A013835D13C44C12888B`.

After separate Restore approval, the process exited 1 while reading `Restore.allow`: sharing violation because the approval writer used FileShare.None and the waiter observed the file before its writer closed. The waiter failed BEFORE returning from the approval boundary; no RESTORE DATABASE command ran, no DBCC ran, no receipt approval was requested and no checkpoint/manifest was published. RestoreVerified.json, Receipt.pending.json and Completed.json are absent; Started.json, pending/approval files, BackupVerified.json and Failed.txt are retained in the operation subfolder. Final source-versus-restored integrity comparison remains NOT RUN. No automatic retry, cleanup, SQL grants or app proof access.

Do NOT recreate the backup or blindly rerun this failed session. Minimum subsequent correction: atomically publish each approval signal only after closing its temporary file, without overwriting an existing signal. Then prepare a separately approved continuation from this SAME verified backup with fresh target/hash/absence guards; restore/CHECKDB and receipt remain independently approved. No protected feature may be enabled from this incomplete acceptance.

## Protected-destination checkpoint — 2026-11-21

After separate creation/ACL approval, `C:\ProgramData\TandisInvoice-SandboxProofs` was created ONCE by the static project-local `tools/TandisInvoice.SandboxDraftCheck/Provision-ProofRoot.ps1`. Native CreateDirectoryW receives the protected descriptor at creation and fails if the destination exists, including a race; no existing directory ACL is overwritten. Postcheck PASS: owner AMYR\Amyr; inheritance disabled; exactly four explicit inheritable Allow rules (operator/actual SQL service Modify; SYSTEM/Administrators Full Control); no web/Users/Authenticated Users grant. C:\ and C:\ProgramData owner/DACL/group SDDL unchanged, no reparse point, free capacity 15,946,096,640 bytes versus retained preflight minimum 251,658,240. Actual backup recalculates its space guard.

Minimal validator correction accepts genuine TrustedInstaller SID `S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464` ONLY as directory OWNER of reviewed `C:\` / `C:\ProgramData` ancestors, not as a writer and never as evidence-directory owner. The original writer allowlist/checks are unchanged. Seven NEW focused owner-scope/forged-SID cases PASS; only the changed security dependency/operator was compiled (0 warnings/errors); old SQL/backup tests and frontend build not repeated.

Reviewed provisioning script SHA-256: `86D32C150FC5B5AA78CBD63B2331E4D9A436B89B66FA23FCF081BA84D94F39D1`; validator DLL SHA-256: `5F5AC59DE02ACDBAEF0E1561A4BB8CC0F97C3148491D280282A46B9CB16F0D01`. Script must NOT be rerun: destination now exists. No SQL connection/permission change, backup, restore, CHECKDB or receipt INSERT occurred during provisioning. The protected path is ready for a separately approved operator acceptance; actual service I/O and SQL verification are still untested. The app deliberately has NO proof access: consuming a receipt from web requires separate narrowly scoped read permission, and sensitive feature gates remain OFF. Do not grant app access to restored MDF/LDF files.

Earlier offline implementation checkpoint (before the provisioning recorded above): 2026-11-21. **No real SQL backup, restore, connection, receipt insertion, permission/ACL change or verification PASS was performed in that implementation batch.** Offline tests cannot establish operational readiness. SQLite/WPF backup packages and their online-backup rules remain unchanged.

## Operator boundary

`Infrastructure/Backup/SqlSandboxBackup.cs` is an operator-only service, not a privileged web service. The existing SandboxDraftCheck executable has a separate `--backup-restore-operator` mode; all original standard-runner modes remain. The operator uses their own Windows integrated identity, never TandisSandboxRunner, SQL passwords, /netonly, execution-policy bypass or automatic elevation. There is no web backup/restore POST and no permission grant code.

The Persian Backup page provides purpose selection, operator instructions and authenticated GET receipt checking at `/api/sandbox/backup/status`. It never launches an executable or accepts a claimed successful backup. GET checks existing protected SQL/file evidence using the original verifier and current digest; no receipt root means explicitly unverified. Browser acceptance remains pending. Correction evidence is still checked through the existing lifecycle consumer; the status page does not enable correction or any Excel write gate.

## Existing resources / exact prerequisites to verify separately

- Exact local shared-memory `TANDIS_TEST / TandisWeb_Sandbox`, SQL Server 2022+, standard application identity still non-owner/non-sysadmin/non-dbcreator. Deferred 004 remains unused. Existing 014/016 receipt tables and normal read contracts must be present. No migrations are run.
- A **separate authorized operator** needs BACKUP DATABASE, new isolated-database creation/restore rights, DBCC rights on that owned isolated database, source digest SELECT/metadata visibility and narrow INSERT access to the appropriate existing checkpoint table. Reading the real SQL service account requires the applicable SQL2022 server-security metadata permission. No missing permission is automatically supplied; actual permissions are not inspected yet.
- A precreated LOCAL protected proof folder with sufficient free space (conservative three-times database-file-size budget). Its ancestors must not be reparse paths or allow untrusted replacement. Operator/SYSTEM/Administrators and the confirmed real SQL service account may write; the application must have only needed read access and cannot own/change/delete proofs. Service-account identity is cross-checked against SQL, not trusted from browser input. Unknown writable ACLs/owners fail closed. Root, ancestors, inherited file ACLs and actual SQL-service filesystem access need separate operational verification; no ACL is changed by code.
- Backup source must be ONLINE with TRUSTWORTHY and DB_CHAINING OFF. Existing app identity must not gain restricted-restore access through db_owner/dbcreator/sysadmin/ownership.

## Prepared command — NOT authorized to run by this document

Use the built operator executable under `TestOutput/SqlBackup/operator` after separate approval of the actual folder, service identity, purpose and expected new restore DB/receipt. Placeholders are intentionally not runnable values:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\SqlBackup\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --execute-approved Import '<protected-local-folder>' '<actual-SQL-service-account>'
# Sync uses a separate purpose-bound receipt. Correction also requires a positive invoice ID:
# ... --backup-restore-operator --execute-approved Correction '<folder>' '<service-account>' <invoice-id>
```

The flag is an accidental-execution guard, not a substitute for user approval/SQL permissions. The executable is not invoked by this batch's builds/tests. Do not run the old standard-runner synthetic modes for backup verification.

## Execution / failure contract

1. Validate fixed identity, source options, operator permissions, protected paths, free space and installed schema contract. Capture the exact 016 data/schema/security digest in the existing exclusive transaction gate, without allocating IDs. Correction additionally captures the full invoice persistence/hash/revision.
2. Produce a unique COPY_ONLY full backup with CHECKSUM/STOP_ON_ERROR/NOINIT. No existing filename is selected for overwrite. HEADERONLY must show a single full copy-only, checksummed, undamaged set from the exact database/server and matching family GUID; run VERIFYONLY with checksum. VERIFYONLY alone never authorizes a receipt.
3. FILELISTONLY supplies logical names; only data/log files are supported. Map every file to new GUID-operation paths. Check the generated restore name is absent. Restore **without REPLACE** to `TandisWeb_RestoreCheck_<guid>` (Import/Sync) or `TandisWeb_RestoreVerify_<guid>` (Correction), RESTRICTED_USER; then READ_ONLY. No active DB reset/restore, repair, deletion or automatic cleanup exists.
4. Verify restored identity/family, ONLINE + restricted/read-only state and disabled Service Broker. Run full CHECKDB with tabular errors and require no errors. Compare all protected data/schema/security with the source using the exact embedded digest from installed 016. Its 27-table guard is intentionally strict. Future schema changes require a versioned review, never weakening the count/hash checks.
5. Hold backup/manifest read leases, reacquire the source write gate, compare current source digest with both the pre-backup and restored digest. A concurrent normal CRUD edit makes this run ineligible; it does not stop users or overwrite them. Write a new purpose-bound manifest and insert the protected receipt in the same final transaction only after every check passes. Unique backup/manifest basenames share the configured proof root; operation logs and restore data/log files are in a unique child folder. No financial/history/numbering row is updated.
6. Complete/failed evidence is retained. A failure after an uncertain SQL commit must be reconciled read-only before any retry. Partial manifests without a committed matching protected SQL receipt confer no authority. No automatic retry, drop, repair or retention deletion. Existing identical-state Excel receipts are not overwritten or duplicated; an existing receipt is a review blocker, preserving the verifier's exactly-one rule. SQL backup/restore also generates normal SQL Server/msdb history; this is part of the separately approved operational scope.

## Dependent-feature readiness

| Feature | What this delivers / still required |
|---|---|
| Historical Excel import | Real producer and read-side verifier for existing Import receipt contract. Requires actual successful operator run, protected root configured, unchanged state, independent import flag and separate import acceptance. No import implemented/enabled in this batch. |
| TEST sync/recovery | Purpose-bound SQL receipt producer only. Compatible approved TEST workbook, dedicated TestOutput, file backup/staging/hash/lock/recovery evidence and their independent gates still required. SQL backup is not workbook backup. |
| Same-number correction | Existing exact invoice/revision/hash receipt format and RestoreVerify prefix. Needs real successful run, protected root, existing output lock and independent correction authorization. Existing 15-minute freshness applies; no fake checkpoint, automatic renewal or correction write. |
| Everyday backup/restore UI | Operator command plus read-only Persian status/instructions provided. An authenticated standard web account cannot perform privileged backup/restore. Automated scheduling, restored-data browsing and production recovery activation remain separate work. |

Microsoft references used for header/family identity and restore options: https://learn.microsoft.com/en-us/sql/t-sql/statements/restore-statements-headeronly-transact-sql and https://learn.microsoft.com/en-us/sql/t-sql/statements/restore-statements-arguments-transact-sql . `FamilyGUID` survives restore; `BindingID`/database GUID can change and is not used as a false identity-equality test.

## Offline verification checkpoint

18 distinct focused C# cases PASS: incomplete evidence and changed hashes, approval-before-provider guard, purpose/invoice scope, isolated naming, exact installed-016 digest equivalence, anonymous/unconfigured GET without storage access, and nonlocal/unknown/removable-drive rejection. One new React SSR case PASS. Operator/API Debug offline build: 0 warnings/errors; frontend TypeScript/Vite build PASS. Outputs isolated under TestOutput/SqlBackup. No operator executable run, SQL connection, backup/restore, receipt INSERT, migration, permission change, server/deployment or commit. Diff review PASS. Real SQL syntax/permissions/header/DBCC/metadata behavior, filesystem/service-account ACLs, protected-reader compatibility and browser results remain UNVERIFIED until separately approved operations.
