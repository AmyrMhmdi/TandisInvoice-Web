# Restore maintenance coordination — phase 1, no live activation

This implements HTTP-operation quiescence for **one enrolled API host** using the existing protected ManualBackup channel. It does not restore, back up, run CHECKDB, change SQL/ACLs, close SQL pools, kill sessions, or enable database replacement. No live maintenance command was executed during implementation.

## What is enforced

- Middleware is installed immediately after the exception handler, before authentication and every endpoint/static-file handler. It counts the entire awaited pipeline, including SQL reads, writes, exports and response streaming. A request lease is disposed in a finally-equivalent `using`, even on errors. New requests receive HTTP 503, `Cache-Control: no-store`, `Retry-After: 5` and a short Persian message during maintenance or uncertainty.
- Reuses configured `ManualBackup:ChannelRoot` and `ManualBackup:OperatorIdentity`; there is no new role or bypass flag. An unconfigured host has no coordination guarantee. With that same channel configured, turning off the Backup button does not disable maintenance enforcement.
- Results/maintenance.state.json is operator-written, API-read-only. Initialize creates Released exactly once; explicit operator request creates a fresh ID and Requested. File publication uses existing flush/close/atomic rename and ACL/reparse validation. Acknowledgment is bound to that ID and an API instance; old acknowledgments cannot authorize a new window.
- API holds an access-file read lease while requests may run. It rejects admissions on Requested/Ready, waits for its active counter to reach zero, closes that access lease, then acknowledges drain. Operator must additionally acquire an exclusive OS lease on the same file before recording Ready. A status/ACK alone is insufficient. API instance enrollment is exclusive: a second API using the same channel fails closed instead of serving SQL operations.
- API persists an enrollment marker under Requests before serving an initialized state. Missing/malformed/inaccessible state after enrollment fails closed, including restart. Faults latch until an explicit host restart after diagnosis; no automatic recovery from unknown state. The startup worker polls state every 500ms, including when no browser requests arrive.
- Interrupted/timed-out operator sessions never release the durable state. API restart during Requested/Ready stays blocked. Normal host shutdown also retains exclusion until counted requests finish. Explicit release must name the exact request and acquire exclusion; the current Ready lease must first be closed. Release records Released atomically, never deletes evidence. API resumes only after observing that release and reacquiring its access lease.
- The updated backup-channel worker pauses queued SQL jobs while Requested/Ready persists, including after worker restart. Malformed/inaccessible state stops that worker without starting another SQL job. Existing validation and backup execution remain unchanged while Released or not initialized. Maintenance commands and channel workers share the existing exclusive operator lease.

## Separately approved operational acceptance (NOT executed)

Build output for this phase: `TestOutput/RestoreMaintenance/operator/TandisInvoice.SandboxDraftCheck.exe`.

1. Deploy/start the new API and operator only with separate approval, preserving existing launcher options and identities. Existing running binaries are not protected by new source code until updated. Do not run a maintenance session alongside the backup-channel worker: the existing exclusive operator lease prevents that; close that worker normally when authorized.
2. Under the existing Windows operator, initialize once (files only, no SQL):

```powershell
& 'D:\TandisInvoice-Web\TestOutput\RestoreMaintenance\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --maintenance-initialize 'C:\ProgramData\TandisInvoice-BackupChannel'
```

3. Request a coordination-only window (separate approval; deliberately makes the app unavailable):

```powershell
& 'D:\TandisInvoice-Web\TestOutput\RestoreMaintenance\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --maintenance-session 'C:\ProgramData\TandisInvoice-BackupChannel'
```

Ready requires the new API acknowledgment and exclusive access lease. The command waits at most one minute for readiness, then retains the lease until Ctrl+C. Ctrl+C/timeout leaves Requested/Ready intact; there is no automatic expiry. **Ready means enrolled HTTP requests drained, not authorization for RESTORE.**

4. After Ctrl+C and confirming no protected operation has been attempted, explicitly release this coordination-only window using the printed ID:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\RestoreMaintenance\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --maintenance-release 'C:\ProgramData\TandisInvoice-BackupChannel' '<exact-request-ID>'
```

There is no browser endpoint for requesting/releasing maintenance. Do not edit/delete channel files, remove channel configuration, or run old/uncoordinated API binaries to escape maintenance. No permission or directory provisioning change is required beyond the already protected Requests/Results ACLs; inaccessible channels block rather than grant access.

## Exact remaining boundary

The mechanism covers this single enrolled API's awaited HTTP work. It does **not** prove exclusion of direct SQL clients, legacy operator tools, detached/background SQL work, old API binaries, or separate channels/servers. The current API has no detached SQL background service in the inspected API pipeline. Any future such work must participate in this coordinator before it can be claimed drained. Do not scale to multiple independent API instances using this single-instance contract.

Future restore execution must still: retain the Ready exclusion lease; independently verify no other SQL actors/sessions can write; handle/clear idle pools safely; bind uploaded backup hash/identity/schema compatibility and isolated restore/CHECKDB evidence; create and verify current-state recovery evidence while writes remain excluded; obtain final separately scoped authorization; implement replacement/postchecks and rollback. Unknown restore/rollback states must NOT use the phase-1 release command: the future workflow needs protected states that prevent reopening until verified. This phase accepts only Released/Requested/Ready and rejects unknown states. Live restore/replacement remains unimplemented and disabled, and a `.bak` still covers SQL data only.
