# Audit Retention Policy

Applies to the Audit Service's `AuditEntries` table (Phase 9). Status: simulation policy, drafted for review.

## Policy

**Entries are retained indefinitely.** Nothing deletes, archives or compacts audit entries in this project, and the system is built so that nothing *can* in normal operation:

- the running service connects as the `audit_writer` Postgres role, which has only `SELECT` and `INSERT` on `AuditEntries`;
- database triggers reject `UPDATE`, `DELETE` and `TRUNCATE` for every role, including the table owner;
- the hash chain means any removal of a historical row is detected by `GET /api/v1/audit/verify`.

"Keep forever" is a deliberate simplification for a local simulation, not a recommendation. Volume is small (measured: 50,000 entries query in 1–8 ms and verify in under a second), so there is no storage pressure that would force a retention decision.

## Why not delete old entries?

Deleting from a hash chain breaks it: every later entry's `PreviousHash` points at a row that no longer exists. Retention for a hash-chained log therefore cannot be "delete rows older than N days" — it has to be designed around the chain.

## What a production policy would look like (not implemented)

| Concern | Approach |
|---|---|
| Regulatory minimum retention | Set by the applicable regime (financial records commonly 5–7 years, often longer); the policy would name the period per event class, with `EventType` as the discriminator. |
| Storage growth | Partition `AuditEntries` by `OccurredAtUtc` (monthly). Old partitions are detached and archived to cold, write-once storage (e.g. object storage with retention lock), not deleted. |
| Keeping the chain verifiable across archival | Verify and record each segment's final hash before archiving; verification then proceeds segment by segment, and the next live segment's first `PreviousHash` must equal the archived segment's recorded final hash. |
| Tamper-evidence strength | The head hash is published to the log every five minutes (`Audit chain anchor`) and `verify` can check it, so a full rewrite with recomputed hashes is exposed. A production deployment would publish anchors to a write-once target (object-lock storage or a transparency log) and keep their retention at least as long as the audit log's. Anchor log events must be retained for as long as the entries they anchor. |
| Personal data in payloads | Event payloads are stored exactly as received. If events ever carry personal data, that conflicts with erasure obligations; the usual resolution is to keep PII out of events (reference by id) rather than to edit an immutable log. Today's events carry ids, amounts and references only. |
| Access | Reading requires the `audit:read` permission; no role grants it yet, so access is deliberately closed until an operator model exists. |
| Backup and restore | Audit data is covered by the standard Postgres backup; the restore runbook (Phase 17, Day 88) must include running chain verification after a restore. |

## Review triggers

Revisit this policy if any of these become true: events start carrying personal data; the platform is deployed anywhere real; entry volume reaches the point where verification or storage matters (hundreds of millions of rows); a regulator or auditor specifies a retention period.
