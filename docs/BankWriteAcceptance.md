# Bank-write API/SQL acceptance — FINAL PASS; browser integrity blocked

Browser session: operator reported UI PASS. Final read-only postcheck stopped at `Bank count changed` (expected exactly two existing banks); later checks did not complete and no BrowserPostcheck PASS evidence was written. Owned browser host was stopped/already exited and port 5190 verified free before that failure. The follow-up narrow bank-count/ID SELECT was rejected before execution, so the actual bank/request delta remains UNKNOWN. Do not repeat any POSTs or repair/delete rows. Next: separately approved narrow read-only bank/request reconciliation, then finish outstanding integrity checks. Earlier API acceptance remains valid at its captured checkpoint; do not claim browser data-integrity acceptance.

012 installation/postcheck FINAL PASS. Do not rerun migrations or completed tests. Evidence: `C:\Users\Amyr\AppData\Local\Temp\Tandis012-Preflight-fce9cf98044840019de1dd133561baa6\Post012Evidence.json`, SHA-256 `503158494D171F92644E925B1C7BD5B97EC0F639D1AEC8643412C8CE0235E1DB`.

Executed approved API session FINAL PASS: eight POSTs, HTTP statuses 200/200/200/200/200/409/409/400. Retained bank IDs 1 and 2, both revision 1; ID 2 default. Exactly +2 banks/+3 requests/+3 BankAccountSaved audits; original data/security unchanged; actor/payload/response/audit and effective least-privilege checks PASS. Owned host cleanup PASS, port free. Evidence: `C:\Users\Amyr\AppData\Local\Temp\TandisBankWriteAcceptance-012\Result.json`, `Before.json`, `After.json`, `HttpEvidence.json`, `PermissionEvidence.json`, `Cleanup.txt`. Do not repeat these writes/tests. True concurrent-connection races and injected mid-transaction failures were not exercised.

## Separate write approval: one bounded API session

- Existing standard-account Windows-authenticated runner; only `lpc:.\TANDIS_TEST / TandisWeb_Sandbox`, loopback `127.0.0.1:5190`, maximum 15 minutes. Bound readiness; retain concise logs; stop only PID/path/start-time-verified owned host on failure or expiry. No new credentials or permissions.
- Only `SandboxBank:WritesEnabled=true`; customer, company, product, draft-write and issuance gates OFF. Existing sandbox read/authentication flags remain enabled. No direct DML, migrations or fallback to 004.
- Before POSTs: free port, exact target and installed 012 hash, retained postcheck evidence, fresh baseline of all 17 tables and relevant permissions. Require bank list EMPTY, all five keys absent and ordinary positive MAX+1 allocation available. Stop if the isolation assumptions differ; never modify existing banks/defaults to fit this scenario.
- Authenticated bank GET succeeds; anonymous GET denied. Under the standard SQL identity, read-only effective-permission queries must show save EXECUTE allowed, private allocator EXECUTE denied and direct bank/audit/request DML denied. Do not attempt forbidden writes to test permissions.

## Exact synthetic requests

Endpoint: `POST /api/sandbox/bank-accounts`, same-origin authenticated HTTP, `Idempotency-Key` header. IDs/revisions are JSON strings; create ID is JSON null. Raw fields: `id`, `revision`, `bankName`, `ibanDigits`, `cardNumber`, `information`, `isDefault`. Empty optional banking fields are Core-valid; never use real financial details. Capture exact UTF-8 request bodies, server actor and responses privately before moving to the next operation. No client actor.

Keys:

| Use | Key |
| --- | --- |
| Create A | `01200000-0000-4000-8000-000000000001` |
| Create B | `01200000-0000-4000-8000-000000000002` |
| Edit/switch B | `01200000-0000-4000-8000-000000000003` |
| Rejected stale A | `01200000-0000-4000-8000-000000000004` |
| Rejected invalid input | `01200000-0000-4000-8000-000000000005` |

Exactly eight POSTs, stop immediately on any unexpected status/content; no automatic retries:

1. Create `DEMO BANK 012 A`, null ID, revision `0`, empty IBAN/card, information `Synthetic acceptance 012 A`, default false; key 1. Expect 200, new A revision `0`, default **true** under V1 first-account rule.
2. Create `DEMO BANK 012 B`, null ID, revision `0`, empty IBAN/card, information `Synthetic acceptance 012 B`, default false; key 2. Expect 200, B revision `0`, default false.
3. Edit the captured B ID at revision `0`, name `DEMO BANK 012 B EDITED`, information `Synthetic acceptance 012 B edited`, optional fields still empty, default true; key 3. Expect 200, B revision `1`, default true; fresh GET shows A revision `1`, default false. Exactly one default.
4. Replay the byte-identical create-A body with key 1. Expect 200 and the ORIGINAL immutable create response, although A's current default/revision changed. Fresh GET must still show the switched state.
5. Replay byte-identical edit-B body/key 3. Expect 200 and identical stored response despite the stale input revision. No additional demotion, revision or audit.
6. Reuse key 1 with only A information changed. Expect 409 `request_conflict`; no new request/audit or row changes.
7. Edit captured A ID with its old revision `0` and request default true; key 4. Expect 409 `stale`. B must remain default, both revisions unchanged. This verifies conflict rejection before default demotion; it does not simulate a mid-transaction storage failure.
8. New null ID, revision `0`, empty bank name, optional fields empty, default false; key 5. Expect Core validation 400; no SQL mutation or request/audit.

## Fresh-connection integrity checks

- Exactly +2 banks, +3 durable requests, +3 `BankAccountSaved` audits; keys 4/5 absent. No new invoice history or number reservations. Every original row in every table matches its captured deterministic fingerprint (original AuditLogs subset compared separately from the three additions).
- A revision `1`/nondefault; B edited fields/revision `1`/default. All text/zero/NULL conventions and Int64 strings correct. Ordinary bank IDs are the first two available MAX+1 values, audit IDs the next three; no identity/sequence or invoice counter consumed.
- Each request links the exact new bank and audit, trusted runner actor, Core-normalized payload and immutable stored response. Audits: create A Before null/After A-default; create B Before null/After B-nondefault; edit B Before B-nondefault/After B-default. A demotion is atomic but must NOT produce a fourth audit. Keep captured evidence without printing full payloads or identities.
- CompanySettings (including bank text and NextInvoiceNumber), invoice/item snapshots, invoice history, all existing audit rows, existing master records and all other requests unchanged. Permission/principal/membership sets unchanged.
- Save PASS evidence only after all assertions; on failure retain concise failure evidence and stop. Never repeat uncertain writes or repair automatically.

## Isolation, rollback and retention

This is a dedicated sandbox, not a rollback-to-empty test. Successful DEMO banks and their append-only audit/request history remain intentionally retained; B remains the sandbox default. Approval must explicitly include that residual state. No deletion, transaction wrapping across HTTP calls, direct SQL restoration, or unrelated default-account changes. Rejected requests must leave zero deltas; SQL's transaction provides per-operation rollback. A true injected mid-transaction failure/concurrent-connection race is NOT claimed by this acceptance and needs its own narrowly approved scenario if required.

## Grouped browser acceptance AFTER API PASS

Prepare one separately approved bounded session using these SAME two DEMO records, not more fixtures: real list/details, selector and default badge; Add/Edit modal, Core validation/Cancel, confirmation, fresh reload, conflict/recovery feedback and disabled other writes. Read-only/Cancel interactions need no bank mutations. Any browser Save or default switch must have its own exact approved operation list, baseline and expected audit/request/revision deltas; do not silently repeat the API writes. Browser acceptance remains pending until the operator confirms it.

Prepared static command, NOT STARTED (separate Allow approval required):

```powershell
& 'C:\Users\Amyr\AppData\Local\Temp\TandisBankWriteAcceptance-012\Start-BankBrowserAcceptance.ps1'
```

One 15-minute session, only bank writes ON, existing secure runner/watchdog. No automatic POSTs. Open Settings/SQL bank section; inspect both rows/details/default badge, select each, open Add and test validation then Cancel (no third account), open Edit and Cancel, confirm unrelated writes remain disabled. Then exactly TWO approved manual Saves: (1) edit existing A, append ` browser` to Information and set default true; (2) reload, edit B, append ` browser` to Information and set default true again. Confirm each default-switch warning, success, fresh GET/reload persistence and retained field values. No extra Save/retry without a stop/review. Expected final A/B revisions 3/3, B default; bank count stays 2, +2 requests/+2 audits, no original data changes. Post-session read-only checks compare BrowserBefore.json/accepted After.json against new records and verify cleanup. Browser UI feedback/layout is pending manual acceptance; no browser automation.
