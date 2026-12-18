# Invoice lifecycle: 013/014 installed, SQL/API write acceptance pending

## Routine correction alternative — source only, 2026-11-22

See `017_ExecutionPlan.md` for the UNEXECUTED correction-only procedure and
default-off `SandboxInvoiceLifecycle:AtomicCorrectionEnabled` API adapter. It
uses the existing atomic immutable full-document archive/audit/replay and output
lock for per-edit recovery. This is not a verified backup attestation or a
substitute for operator disaster recovery. The existing receipt-required route
below remains the default and is not removed. Policy/installation/integrity-
baseline/activation approvals and actual SQL/browser verification are pending.

## Explicit correction host mode — prepared offline, 2026-11-22

The backup/isolated-restore/CHECKDB/Correction-receipt producer and exact revision/hash/freshness consumer already exist. The missing operational piece was an opt-in managed-host profile: normal launcher hardcodes proof checks OFF, and passing the protected root on its already-long credential command would exceed the native limit. Added only optional `-EnableSandboxCorrection` to the existing PowerShell launcher, preserving normal BAT/default behavior, identity, source/artifact hashes, ownership checks and all other feature gates.

The opt-in uses the pre-existing protected root `C:\ProgramData\TandisInvoice-SandboxProofs`, in the CHILD environment only; removes the otherwise overriding blank CLI root and changes only VerifiedCheckpointsEnabled to true. It cannot create evidence or grant access. Actual API receipt/hash/ID/revision/15-minute/output-lock checks still decide eligibility. Session metadata records the mode, so Run without the switch restores normal OFF mode instead of reusing a correction-enabled host. No host was started or configuration activated here.

**Operator sequence — do not run without separate approvals:**

1. Choose ONE explicitly approved disposable Issued DEMO ID (not its official number). Record revision, official number, current Notes, Core totals and raw local tax status. Prepare the current deployment/necessary narrow proof-file read access before the freshness window; suspend manual data writes during checkpoint production. Never grant the web identity SQL admin, BACKUP/RESTORE or proof-file Modify.
2. Under the authorized OPERATOR identity, start the existing built producer (not under the web account). Replace the quoted placeholder only after the DEMO scope is approved:

```powershell
& 'D:\TandisInvoice-Web\TestOutput\SqlBackup\operator\TandisInvoice.SandboxDraftCheck.exe' --backup-restore-operator --approval-session Correction 'C:\ProgramData\TandisInvoice-SandboxProofs' 'NT Service\MSSQL$TANDIS_TEST' '<APPROVED_DEMO_ID>'
```

3. Each printed Backup, Restore, CheckDb and Receipt stage requires its OWN explicit approval. Use its fresh printed path/hash, never an old marker or token. Keep that operator process alive:

```powershell
pwsh -NoProfile -File 'D:\TandisInvoice-Web\tools\TandisInvoice.SandboxDraftCheck\Approve-BackupStage.ps1' -PendingPath '<CURRENT_PRINTED_PENDING_PATH>' -PendingSha256 '<CURRENT_PRINTED_SHA256>'
```

4. Retain the completed real Correction manifest/backup/isolated RestoreVerify database and immutable SandboxLifecycleCheckpoints receipt. The runner needs separately approved Read access to the necessary manifest/backup files and directory traversal/read attributes only; this tool does not grant it. Import evidence does not substitute. After separate approval of the managed-host restart/protected configuration, within 15 minutes of proof verification:

```powershell
pwsh -NoProfile -File 'D:\TandisInvoice-Web\tools\TandisInvoice.LocalHost\Run-TandisWeb.ps1' -NoBrowser -EnableSandboxCorrection
```

5. At http://127.0.0.1:5190/ reload that exact invoice; proceed only if server capabilities enable Correct. After separate approval of ONE correction write, edit allowed fields, supply Persian reason and confirm once. Fresh-read details/list/report/print: same ID/number, exactly one current invoice, revision +1, Core totals and Notes/reason updated, raw tax status/number counter/unrelated data unchanged, immutable archive/audit retained. Failure/uncertain result: STOP, retain the key/evidence, reconcile read-only; no automatic retry or deletion.
6. To return to the ordinary OFF profile, use the normal Run command without the switch (or Stop then normal Run), using the same owned-host checks. Proof expiry also prevents later corrections; never delete evidence as a way of disabling access.

Offline verification PASS: syntax, normal 25 arguments unchanged, all 25 effective configuration keys with only two explicit overrides, actual .NET environment-key parsing, Credential/Environment parameter compatibility, legacy/profile reuse isolation and native command length 1003. No C#/frontend build, SQL, credential read, ACL/configuration write or host execution was performed. Real operator stages, proof-read access and browser correction remain NOT VERIFIED.

## Current correction acceptance preparation — 2026-11-22

New corrections now append the Persian reason to current Notes as well as retaining archive Reason. Official number/identity and manual reporting state remain unchanged; prior versions remain internal archives, never new current invoices. Core/SQL still protect bank/seller/tax rate. The existing UI remains disabled without genuine proof; no live correction acceptance is claimed.

Operator-only next steps, EACH sensitive stage separately authorized; do not execute from this documentation automatically:

1. Select one explicitly approved disposable Issued DEMO invoice, record exact ID/revision/official number/notes/totals/local status, and avoid changing it while proof is created. Prepare a separately approved secure host profile and narrow proof read access; do not edit the normal launcher as part of this feature batch.
2. Use the EXISTING built backup operator's full stage-approved path (template below). `Correction` requires the invoice ID; the independent receipt-only/restore-only Import continuations cannot substitute for it. Never reuse an Import receipt or restore over the source.

```text
<existing-built-operator.exe> --backup-restore-operator --approval-session Correction <approved-protected-root> <verified-SQL-service-account> <DEMO-invoice-ID>
```

3. Separately authorize its real backup, isolated RestoreVerify, CHECKDB and protected Correction receipt stages using the existing session-bound approval tooling. Retain the resulting ProofRoot, manifest/backup hashes and `SandboxLifecycleCheckpoints` receipt; no fabricated approval, repair, retry or cleanup. No such stage was run here.
4. A separately approved secure standard-account host session must supply `SandboxInvoiceLifecycle:VerifiedCheckpointsEnabled=true` and `SandboxInvoiceLifecycle:CheckpointDirectory=<returned ProofRoot>`, alongside its existing enabled storage/writes and Windows authentication. Only the necessary read/traverse access to the verified proof files may be separately approved; never give the web account backup/restore or SQL-admin privileges. Check the launcher's command-length safeguards rather than bypassing them. This configuration/permission work is pending, not implemented or activated here.
5. Within 15 minutes of proof verification, reload capabilities for that exact current invoice revision; only if the server enables correction, edit allowed fields, enter the Persian reason and confirm ONE save. Compare fresh details/list/report/print, same exact official number and current ID, updated revision/Core amounts/Notes, unchanged tax status/numbering/unrelated records and retained archive. If proof/state changed or a result is uncertain, STOP, retain the request key/evidence and reconcile read-only; never create a new request automatically.

Latest checkpoint supersedes installation-pending notes below: 013 and 014 installation/integrity FINAL PASS; NEVER rerun. One guarded NEW-DEMO SQL/API acceptance is prepared in InvoiceLifecycleAcceptance.md, NOT run. No real restore-verified backup checkpoint exists, so correction stays disabled. Cancellation/replacement write behavior is not yet claimed PASS. 004 deferred.

Final-V1 reference: `SqliteInvoiceStore.Cancel/CreateReplacement`, `SqliteInvoiceCorrectionStore`, and Core `InvoiceCorrectionPolicy.Default`. Existing draft/issue, snapshot readers and installed migrations remain unchanged. New 014 is an UNEXECUTED versioned migration; see `src/TandisInvoice.SqlServer/014_ExecutionPlan.md` for hash, exact guarded command, expected deltas and one grouped acceptance plan.

Implemented: `InvoiceLifecycleApplication`, `InvoiceLifecycleRules`, Infrastructure storage contracts and `SandboxInvoiceLifecycleStore`, authenticated API capabilities/history/write contract and existing React controls. Parameterized stored-procedure adapter shares one serializable caller transaction and the installed exclusive write gate. New SQL events bind key/actor/payload/full response and immutable before/after archives/hash chain; mutation/audit/status/relationships commit together. Complete mapped columns preserve NULLs, full binary text/length, County, metadata and Int64 values. No numbering/reporting/master-data DML occurs. No draft/issue fallback.

Host registration uses independent default-OFF StorageEnabled/WritesEnabled/VerifiedCheckpointsEnabled settings, exact local Windows-authenticated Development sandbox and existing provider. Missing permissions/schema fail closed. Existing print GET is unchanged unless lifecycle storage is explicitly enabled; then projection uses the shared SQL output lock. Correction uses an exclusive NON-POOLED session and commits on that same session; disposal releases ownership and no uncertain commit is automatically retried.

`SandboxLifecycleCheckpoint` consumes a PRE-EXISTING privileged immutable receipt, checks exact database/document/revision/before hash/freshness and manifest/backup file hashes, and requires a manifest attesting isolated restore/DBCC verification. App cannot create receipts, grant privileges, BACKUP/RESTORE or self-attest. No automatic privileged backup/restore service is implemented: a real trusted operator verification is still an external prerequisite. Missing evidence disables correction; no fictitious backup success. The in-memory test checkpoint is never registered in the host.

## Implemented safety contract / installation prerequisites

- Infrastructure-only parameterized, controlled procedures and narrowly scoped EXECUTE grants; no direct table writes. 014 uses the existing shared transactional lock before reads, allocation or writes. Installation requires separate review/approval; installed 005/006 are not replaced.
- Durable actor/key/exact payload/response binding. Replay before revision/status checks; changed actor/payload conflicts. All document/items/relationships, immutable full before/after persistence JSON and hashes, audit/status events, request result and document-ID allocation commit atomically. Any failure rolls everything back. No invoice-number allocation/counter update in these operations.
- Cancel only Issued at the exact revision; preserve financial revision, number, snapshots, stored amounts and timestamps except the explicit cancellation/header update fields. Append exactly one InvoiceCancelled audit and Issued-to-Cancelled status event.
- Replace only Cancelled at the exact revision. New document ID/revision 0/Draft, no invoice number/proposal, copied buyer/seller/bank/tax/items, current date, cleared cancellation/output state. Append parent/child relationship atomically without rewriting parent financial fields or revision; exactly one ReplacementDraftCreated audit and initial Draft event. Preserve original history. Non-IRR historical replacements require explicit policy review, not silent conversion.
- Same-number correction: verify application-issued identity/number conflict/completeness and existing archive integrity. Apply the original Core default policy, recompute through the original calculator, increment revision once, mark revised output, retain raw number, seller/bank identity and protected fields. Append full immutable historical document AND persistence metadata, hashes, reason, trusted actor and verified checkpoint reference; status remains Issued, no duplicate status event.
- Trusted backup receipt and verifier bind the exact database/document/revision/content hash, manifest and recoverability attestation in an isolated non-issuing restore environment. SQLite's backup API is not a SQL Server backup. The output gate is shared with current print projection, writer is released during verification, then source hash/revision/eligibility and receipt are rechecked under the writer lock. Client-supplied backup flags/paths are never evidence. Without a real operator-verified receipt/files, correction stays disabled.
- Legacy pending/failed Excel synchronization jobs/output need a reviewed SQL preservation path. Current lifecycle contract blocks ambiguous non-completed states rather than pretending to update absent jobs. Completed history remains preserved.

## Verification and acceptance boundary

Prior focused tests cover Core policy, raw number/snapshots/metadata, cancellation revision, replacement relationships, same-key replay, conflicting keys/actors, concurrent cancellation, backup/source races, corrupt archives and rollback after archive insertion; those passed tests were not rerun. This continuation added 18 passing offline cases for the SQL adapter, parameter/transaction/connection lifetime, SQL error translation/no retries, bound/tampered restore evidence/path rejection, complete mapped SQL shape, application-to-adapter Cancel/Replace/Correct and authorization/cross-origin gates. Initial compile issues and missing synthetic item timestamps were corrected; validation was not weakened. API Debug build PASS, zero warnings/errors. Real competing SQL connections, installed procedure validity/durable rollback/permissions, actual verified restore and browser workflows remain UNVERIFIED.

One grouped browser acceptance is prepared in 014_ExecutionPlan.md, NOT started. Do not start until approved 013/014 installation, a valid correction checkpoint and separate synthetic-write approval. Existing IDs 1/2/3 remain protected. Do not add mock success, route lifecycle through SaveSandboxDraft/Issue, delete archives, reuse numbers or enable actions solely to pass acceptance. 004 stays deferred; 013 is an independent unexecuted read migration.
