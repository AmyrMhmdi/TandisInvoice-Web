# 022 — targeted unit-reference normalization CPU fix (source only)

## Confirmed runtime evidence

Synthetic Unit 7 request `38293f56-d290-492a-aad4-272c6631ef57` returned 503 after 20,031 ms, SqlException -2 / native 258. Prior focused SELECT confirmed it did not commit (unit active, revision 1, no request/audit row). It was NOT retried.

Query Store captured query_id 1040, plan 516: the `AuditLogs.DetailsJson` reference query aborted after 13,199.66 ms with 13,181.20 ms CPU and 28,246 logical reads. Recorded waits were CPU 68 ms and Memory 108 ms; no Lock category was recorded, and no active blocker was present at inspection. AuditLogs contained only 44 rows, largest DetailsJson 109,146 bytes (320,800 total). This is CPU-intensive reference evaluation rather than evidence of lock contention. Query Store's captured statement time is not the whole 20-second procedure time.

`ManageSandboxUnit` calls existing `UnitTextReferences` for each text column/alias. That helper unconditionally calls the character-by-character `UnitNameKey` over an entire JSON document (and nested JSON/container text) before parsing it. This is needless for a large document that cannot possibly normalize to a short unit name.

## Minimal change

Only the private helper is ALTERed by `PendingMigrations/022_UnitReferencePerformance.sql`; installed 018/021 are unchanged. Translate the exact existing whitespace set to ordinary spaces, then compute the UTF-16 length excluding those spaces. This is a LOWER BOUND on `UnitNameKey` length: digit/yeh/kaf mappings do not shrink it; normalization may only add separating spaces. Only when that bound exceeds the target name length is the expensive full equality normalization skipped. Otherwise the original normalizer/comparison runs, including whole-JSON-looking unit names and arbitrarily padded short names.

JSON traversal is NEVER skipped. JSON prefixes use the equivalent first non-whitespace character; valid/nested/encoded JSON, malformed/deep/oversized fail-closed behavior, UnitId checks, all aliases/columns/tables, technical-only exclusions, transaction/write locks and atomic deletion remain unchanged. No timeout increase, substring-based reference exclusion, new table/index/framework, permission, API or UI change.

The draft pins the existing helper's normalized source definition, requires installed 021/28-table contract and takes the existing shared write gate transactionally. The ordinary StateHash already covers SQL module definitions; no digest/baseline regeneration is made. New schema/security state after any future approved installation requires the normal evidence policy; old receipts are not fabricated or relabeled.

## Remaining boundary

No SQL update, deployment, live helper execution or deactivation was performed in this task. Offline checks prove source preservation and the normalization/prefix fast-path invariants using synthetic data; actual post-install SQL performance is NOT VERIFIED. Installation and source-baseline reconciliation require separate approval. After installation, reconcile the original pending key read-only before any separately approved retry; never clear it or make a new unit/request automatically. Preserve Unit 7 and all existing history.

Offline validation: four targeted Node checks passed in total (three initially; one incorrect assertion compared all Unicode prefix values instead of only the three JSON-delimiter classifications used by SQL, was corrected once and passed alone). Coverage includes exact reversal to the old SQL body outside the fast path, all 65,536 BMP characters, the original whitespace/mapping set, null/empty/NUL/surrogate/Arabic/quoted/malformed JSON cases, padded short names, a large synthetic JSON document, preservation of recursive safety checks and all active baseline hashes. No build or unrelated suite was needed or run. Draft SHA-256: `0491BC2E0A3D3CB547E6C32F080BE35CF2FDA291FFA4163A5F47C2EC052E7855`.
