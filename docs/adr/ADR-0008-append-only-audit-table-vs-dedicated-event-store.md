# ADR-0008: Append-Only Audit Table vs. Dedicated Event Store

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Phase 9 needs "an immutable, queryable record of everything that happened, independent of any other service's database." Starter question from `ADR-Template-and-Starter-Log.md`: *what does a purpose-built event store (e.g. EventStoreDB) give you that a Postgres table with a hash chain doesn't?*

What the Audit Service actually has to do (all implemented and measured in Days 43–46):

- Consume every event published on the RabbitMQ topic exchange (bound with `#`, so future event types are audited with no change) and record each exactly once despite at-least-once delivery.
- Make history tamper-**evident**, and refuse accidental or casual modification.
- Answer filtered, cursor-paginated reads (entity, type, correlation id, time range) — `GET /api/v1/audit`.
- Run alongside four other services on one developer machine under Docker Compose, with Postgres already present.

Importantly, Audit is a **sink**, not the system of record. Wallet's ledger and Payment's state machine own business state; Audit never replays events to rebuild anything. That distinction — audit logging vs. event sourcing — drives this decision.

## Decision

Use an **append-only Postgres table with a SHA-256 hash chain**, in the Audit Service's own database (`audit`), enforced append-only at the database layer:

- Schema: `AuditEntries` (`Audit.Infrastructure/Migrations/20261126184436_AddAuditEntries.cs`), identity-ALWAYS `Sequence` defining chain order, unique `EventMessageId` (idempotency), unique `PreviousHash` (fork backstop), `Payload` as `text` so stored bytes equal hashed bytes.
- Immutability in three layers: (1) the service runs as the `audit_writer` role with only `SELECT`/`INSERT`; (2) triggers reject `UPDATE`/`DELETE`/`TRUNCATE` for every role including the owner; (3) the hash chain makes deliberate tampering by anyone who bypassed both detectable (`AuditChain.Verify`, `GET /api/v1/audit/verify`).
- Appends are serialised with a transaction-scoped advisory lock (`AuditRepository.AppendAsync`) so the chain cannot fork under concurrent consumers.

## Options Considered

### Option A: Append-Only Postgres Table (with hash chaining for tamper evidence)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low — one table, one migration, plain SQL/EF, tested with Testcontainers like every other service. Hash chain and advisory lock add ~150 lines. |
| Cost | Zero extra infrastructure: Postgres is already in the Compose stack and the team already operates it. |
| Scalability | Measured: 50,000 entries — every query shape 1–8 ms, deep keyset pages cost the same as page one (2.2 ms vs 2.2 ms), full-chain verification 0.37 s. The single advisory lock serialises appends, capping write throughput at roughly one commit round-trip per entry — far above this platform's event rate, but a real ceiling. |
| Learning value | High and transferable — DB-level privilege design, trigger guards, advisory locks, keyset pagination, hash chains, idempotency via unique constraints. |

**Pros:** no new moving part; ACID append + idempotency check in one transaction; ordinary SQL for filtering and ad-hoc investigation; the same operational story (backup, restore, Testcontainers) as everything else; a read model shaped exactly for the query API.
**Cons:** immutability is only as strong as database administration — a superuser can drop the trigger (the hash chain is what makes that visible, not what prevents it); single-writer chain limits write scale; no built-in subscriptions, projections or stream semantics.

### Option B: Dedicated Event Store (e.g. EventStoreDB)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Higher — a new database technology, client library, deployment, backup and monitoring story, and a second query model alongside Postgres. |
| Cost | An additional container to run and learn; modest on a laptop but real, and every future contributor inherits it. |
| Scalability | Purpose-built for append-only streams, per-stream ordering and very high write rates; catch-up subscriptions and projections come built in. |
| Learning value | High for event sourcing specifically — but the platform does not do event sourcing (Wallet uses an immutable ledger table; Payment uses a state machine), so most of its distinctive features would go unused. |

**Pros:** append-only is a first-class property of the store, not a convention layered on a mutable engine; native stream versioning, optimistic concurrency per stream, subscriptions and projections; scales writes without a global lock.
**Cons:** another system to operate for a sink that needs none of its replay features; filtered queries by entity/type/time/correlation would need projections into a queryable store — likely Postgres again; tamper-evidence across the whole log still needs a chain or external anchor, which the store does not provide on its own.

## Trade-off Analysis

The deciding question is **what the audit log is for**. An event store earns its keep when events are the source of truth that state is rebuilt from — replay, projections, temporal queries. Audit here is the opposite: a downstream, read-mostly record whose job is "show me what was published, prove it wasn't altered, and let an investigator filter it." That is a table with good indexes and a tamper-evidence mechanism.

Both options are "append-only by convention" at some level — Postgres through privileges and triggers, an event store through its API surface — and neither is tamper-*proof* against a privileged operator. Where they differ is operational cost and unused capability: Option B adds a technology and a second query model to gain replay and subscription features Audit never uses. Option A's real weakness (write serialisation, superuser override) is acceptable at this scale and is mitigated or disclosed rather than ignored.

## Consequences

- Immutability is layered defence, not a guarantee. A database superuser can bypass the triggers, and the chain alone only *detects* tampering. The head hash is therefore published periodically to the log pipeline (`AuditAnchorBackgroundService`) and `verify` can check an anchor, which exposes even a full rewrite with recomputed hashes; the anchor's strength is that of the log store, and a write-once target (object-lock storage, a transparency log) is the production-grade next step, not implemented.
- Audit writes are serialised: a sustained event rate beyond a few thousand per second would need chain sharding (per-entity or per-partition chains) or an event store. Not a concern at this platform's volume; noted as the known ceiling.
- The audit log is only as complete as what crosses the event bus. Audit never reads other services' databases, so an action that publishes no event is invisible to it. Correlation ids now travel with events (outbox → AMQP property → consumer context), so entries can be tied back to the originating request.
- Retention is "keep forever" in the simulation (`docs/Audit-Retention-Policy.md`); a real system would partition and archive by time, which is straightforward on a table and would need design work on a hash chain (anchored segments).
- Migrating to an event store later is feasible: entries are self-contained, ordered by `Sequence`, and the chain can be verified and exported before cut-over.

## Action Items

1. [x] Append-only schema with role grants and guard triggers (Day 43).
2. [x] Consume all events with idempotent, fork-free chain appends (Day 44).
3. [x] Cursor-paginated, filterable query API (Day 45).
4. [x] Hash-chain verification endpoint; seed 50,000 entries and measure queries, plans and verification (Day 46).
5. [x] Document the retention policy (`docs/Audit-Retention-Policy.md`).
6. [ ] Review this ADR and set Status to Accepted (or amend).
7. [x] Publish the head hash as an anchor and verify against it; propagate correlation ids through the outbox, the AMQP message and the consumer.
