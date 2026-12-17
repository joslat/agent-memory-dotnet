# Agent Memory for .NET - Neo4j Schema Reference

## Optional protected local pack knowledge

The [`pack-local-state`](extensions/pack-local-state.md) extension owns `PackLocalMount`,
`PackLocalChange`, `PackLocalRevision` and `PackLocalGate`, separately from shared publisher labels. Mounts hold scoped protection,
automatic-learning permission, digest and revision. Changes retain typed assertion payloads and
actor; prior versions keep `invalidated_at`, `valid_until` and the existing `SUPERSEDED_BY` relation.
Policy revisions retain the exact temporal base pin. The pack gate coordinates trusted withdrawal with local writers.
The extension owns its constraints, indexes and additional properties. Its schema is absent by default;
see the handover page for exact shape, Cypher and parity. Detach retains shared records and history.

**Status:** Current, code-aligned schema reference
**Last updated:** 2026-09-28
**Implementation sources:** `SchemaConstants.cs`, `SchemaQueries.cs`, repository query classes, migrations

This document records the active Neo4j schema used by the shipped preview. The implementation source remains authoritative for exact Cypher text; this file summarizes the graph shape, compatibility intent, and bootstrap objects.

## Compatibility Model

The schema is a .NET superset of the Python `neo4j-labs/agent-memory` schema. It preserves the Python labels, relationship types, and snake_case property conventions where applicable, and adds .NET-specific capabilities for owner isolation, temporal invalidation, consolidation, GraphRAG/fulltext retrieval, and operational migrations.

Compatibility is enforced as a guardrail, not a runtime compatibility layer. `agentmemory schema-parity` compares the .NET descriptor against embedded upstream snapshots and a versioned divergence policy. Behavioral compatibility is tracked separately through `neo4j-labs/agent-memory-tck` or mirrored .NET integration scenarios. Snapshot refreshes should follow tagged upstream releases or material Bolt/schema changes, not docs-only upstream churn.

## Node Labels

| Label | Purpose | Notes |
|---|---|---|
| `Conversation` | Short-term conversation container | Carries `session_id`, title, metadata, optional `user_id`, and consolidation archive fields. |
| `Message` | Short-term message | Carries `conversation_id`, `session_id`, role, content, timestamp, metadata, optional embedding, and `invalidated_at` once forgotten (kept for history, never recalled). |
| `Entity` | Long-term named entity | Supports POLE+O type/subtype, aliases, attributes, location point, embeddings, provenance, owner scope (`owner_id`, `owner_key`), invalidation. |
| `Fact` | Long-term subject/predicate/object assertion | MERGE key is `{subject, predicate, object, owner_key}`; carries `owner_id`, `owner_key`, valid-time with its stated precision, the day an event happened (`occurred_on`), transaction-time invalidation, category, provenance. |
| `Preference` | Long-term preference | Carries category, preference text, context, owner scope, invalidation, provenance, embedding. |
| `ReasoningTrace` | Reasoning memory root | Carries session, owner, task, `task_embedding`, outcome, success, timestamps, metadata. |
| `ReasoningStep` | Ordered reasoning step | Carries trace id, step number, thought/action/observation, timestamp, embedding, metadata. |
| `ToolCall` | Tool invocation inside a reasoning step | Carries tool name, arguments/result JSON, status, duration, error, timestamp, metadata. |
| `Tool` | Tool aggregate | Tracks total/success/failed calls, total duration, last-used timestamp, description. |
| `Extractor` | Extraction provenance source | Unique by name. |
| `Schema` | Versioned custom entity-schema document | Managed through `ISchemaManager`/`Neo4jSchemaManager`. |
| `Migration` | Applied migration marker | Used by `MigrationRunner`; has `version` uniqueness. |
| `ConsolidationRun` | Applied memory-hygiene audit record | Written by applied consolidation runs. |
| `MemoryReadAudit` | Read/access audit record | Created when long-term access timestamps are updated; carries read kind, memory id, owner, access count, and read time. |

The optional experimental [`module-bookkeeping`](extensions/module-bookkeeping.md) declaration
owns `ModuleMigration` separately from the base `Migration` ledger. It is off by default and ships
no core migration scripts. Selecting its metadata adds no database calls or DDL; module application
is an explicit storage-adapter operation for generated and authorized handwritten statements. The
SDK-owned `completed_statements` property records committed progress; backfill data and its counter
commit together. Hostless CLI integration remains unfinished; see [module application](extensions/modules.md#explicit-module-schema-application).

Entity nodes may also receive type/subtype labels such as `PERSON`, `ORGANIZATION`, `LOCATION`, `EVENT`, and `OBJECT`.

## Relationship Types

| Relationship | Direction | Purpose |
|---|---|---|
| `HAS_MESSAGE` | `Conversation -> Message` | Conversation contains a message. |
| `FIRST_MESSAGE` | `Conversation -> Message` | Start of message chain. |
| `NEXT_MESSAGE` | `Message -> Message` | Ordered message chain. |
| `MENTIONS` | `Message -> Entity` | Message mentions entity; carries confidence, positions, context, created time. |
| `RELATED_TO` | `Entity -> Entity` | Domain relationship; carries id, relation type, owner, valid-time, metadata, attributes, provenance. |
| `ABOUT` | `Fact/Preference -> Entity` | Long-term memory concerns an entity. |
| `SAME_AS` | `Entity -> Entity` | Potential or confirmed duplicate/equivalent entity. |
| `SUPERSEDED_BY` | `Fact/Preference -> Fact/Preference` | Non-destructive supersession; loser is invalidated and points to winner. |
| `HAS_STEP` | `ReasoningTrace -> ReasoningStep` | Trace contains ordered step. |
| `USES_TOOL` | `ReasoningStep -> ToolCall` | Step invoked tool. |
| `INSTANCE_OF` | `ToolCall -> Tool` | Tool call updates aggregate tool node. |
| `TOUCHED` | `ReasoningStep -> Entity` | Reasoning step read or acted on an entity; carries `recorded_at`. |
| `HAS_TRACE` | `Conversation -> ReasoningTrace` | Conversation has trace. |
| `IN_SESSION` | `ReasoningTrace -> Conversation` | Reverse traversal convenience for trace/session linkage. |
| `INITIATED_BY` | `ReasoningTrace -> Message` | Trace initiated by message. |
| `TRIGGERED_BY` | `ToolCall -> Message` | Tool call triggered by message. |
| `EXTRACTED_FROM` | `Entity/Fact/Preference -> Message` | Provenance back to source message. |
| `EXTRACTED_BY` | `Entity -> Extractor` | Provenance back to extractor. |
| `HAS_FACT` | `Conversation -> Fact` | Convenience link from conversation to fact. |
| `HAS_PREFERENCE` | `Conversation -> Preference` | Convenience link from conversation to preference. |

## Core Properties

All Neo4j property names are snake_case. C# domain models use PascalCase at the boundary.

Important cross-cutting properties:

- `id`: stable identifier for node or edge records that need identity.
- `created_at`, `updated_at`, `timestamp`: native Neo4j `datetime()` values.
- `metadata`: JSON string for extensibility.
- `embedding`: vector property where applicable.
- `owner_id`: nullable user/owner scope; null means shared/global.
- `owner_key`: non-null owner key, `coalesce(owner_id, '*')`, on facts and entities. On facts it keeps shared and owned triples distinct in the merge key; on both it lets "own or shared" reads seek the shared half (`owner_key = '*'`), which `owner_id IS NULL` cannot. Entities written before it existed are backfilled at bootstrap.
- `invalidated_at`: transaction-time clock; live recall excludes invalidated rows, as-of recall can include earlier beliefs.
- `valid_from`, `valid_until`: valid-time window for facts and relationships.
- `valid_from_precision`, `valid_until_precision` (facts): how precisely each date was stated, as `"year"`, `"month"`, `"day"` or `"instant"` (`DatePrecision`); absent means unspecified (rows written before precision was recorded) and renders as a day. "March 2024" is stored as 2024-03-01 with precision `"month"` and renders `2024-03`.
- `occurred_on`, `occurred_on_precision` (facts): the day a one-off event happened ("yesterday I went hiking"), written under `TemporalValidityMode.Extract`; absent for a state. An event keeps no validity window of its own and renders `(on 2026-09-26)`.
- `source_message_ids`: extracted-memory provenance list (a fact said again keeps the latest messages it was said in).
- `last_accessed_at`, `access_count`: long-term access reinforcement fields used by decay/reranking.
- `kind`, `memory_id`, `read_at`: read-audit fields on `MemoryReadAudit`; `owner_id` is copied from the read memory node.

## Bootstrap Constraints

`SchemaQueries.Constraints` creates these uniqueness constraints:

| Name | Target |
|---|---|
| `conversation_id` | `Conversation.id` |
| `message_id` | `Message.id` |
| `entity_id` | `Entity.id` |
| `fact_id` | `Fact.id` |
| `preference_id` | `Preference.id` |
| `reasoning_trace_id` | `ReasoningTrace.id` |
| `reasoning_step_id` | `ReasoningStep.id` |
| `tool_call_id` | `ToolCall.id` |
| `tool_name` | `Tool.name` |
| `extractor_name` | `Extractor.name` |
| `consolidation_run_id` | `ConsolidationRun.id` |
| `memory_read_audit_id` | `MemoryReadAudit.id` |

`MigrationRunner` additionally ensures `migration_version` on `Migration.version` for migration tracking.

## Bootstrap Indexes

Fulltext indexes:

| Name | Target |
|---|---|
| `message_content` | `Message.content` |
| `entity_name` | `Entity.name`, `Entity.description` |
| `fact_content` | `Fact.subject`, `Fact.predicate`, `Fact.object` |

Vector indexes, all cosine and configured with `Neo4jOptions.EmbeddingDimensions`:

| Name | Target |
|---|---|
| `message_embedding_idx` | `Message.embedding` |
| `entity_embedding_idx` | `Entity.embedding` |
| `preference_embedding_idx` | `Preference.embedding` |
| `fact_embedding_idx` | `Fact.embedding` |
| `reasoning_step_embedding_idx` | `ReasoningStep.embedding` |
| `task_embedding_idx` | `ReasoningTrace.task_embedding` |

Range/point/relationship indexes:

| Name | Target |
|---|---|
| `conversation_session_idx` | `Conversation.session_id` |
| `message_timestamp_idx` | `Message.timestamp` |
| `message_role_idx` | `Message.role` |
| `message_session_idx` | `Message.session_id` — backs the primary short-term recall path, which filters `session_id` alone |
| `message_session_timestamp_idx` | `Message.session_id`, `Message.timestamp` composite — backs session reads that also bound time |
| `entity_type_idx` | `Entity.type` |
| `entity_name_idx` | `Entity.name` |
| `entity_canonical_idx` | `Entity.canonical_name` |
| `fact_category` | `Fact.category` |
| `preference_category_idx` | `Preference.category` |
| `trace_session_idx` | `ReasoningTrace.session_id` |
| `trace_success_idx` | `ReasoningTrace.success` |
| `trace_kind_idx` | `ReasoningTrace.trace_kind` |
| `reasoning_step_timestamp` | `ReasoningStep.timestamp` |
| `tool_call_status_idx` | `ToolCall.status` |
| `schema_name_idx` | `Schema.name` |
| `schema_version_idx` | `Schema.version` |
| `entity_location_idx` | `Entity.location` point index |
| `fact_owner_idx` | `Fact.owner_id` |
| `fact_merge_key_idx` | `Fact.subject_key`, `Fact.object_key`, `Fact.predicate_key`, `Fact.owner_key` composite — backs the fact merge key and the triple lookup |
| `fact_owner_key_idx` | `Fact.owner_key` — backs duplicate detection, which filters `owner_key` alone |
| `fact_predicate_key_idx` | `Fact.predicate_key` — backs relation-completeness retrieval |

> **Composite indexes need every column, not a prefix.** Measured on Neo4j 5.26 with 20,000 facts:
> filtering all four columns of `fact_merge_key_idx` plans a `NodeIndexSeek`; filtering three of the
> four contiguous columns plans a `NodeByLabelScan`, as does filtering one. This is why
> `fact_owner_key_idx` and `fact_predicate_key_idx` exist as single-column indexes even though both
> columns already appear inside the composite — a composite serves only queries that constrain **all**
> of its columns.
| `entity_owner_idx` | `Entity.owner_id` |
| `entity_owner_key_idx` | `Entity.owner_key` — lets entity resolution's "own or shared" candidate read seek the shared half by `owner_key = '*'` |
| `preference_owner_idx` | `Preference.owner_id` |
| `trace_owner_idx` | `ReasoningTrace.owner_id` |
| `rel_owner_idx` | `RELATED_TO.owner_id` relationship-property index |
| `conversation_archived_idx` | `Conversation.archived` |
| `memory_read_audit_kind_idx` | `MemoryReadAudit.kind` |
| `memory_read_audit_memory_id_idx` | `MemoryReadAudit.memory_id` — backs the history read-back |

## Fact Merge Semantics

Facts are idempotent by owner-scoped triple, not by incoming id:

```cypher
MERGE (f:Fact {subject: ..., predicate: ..., object: ..., owner_key: ...})
```

On create, the incoming id becomes the persisted `id`. On match, the existing id is retained, mutable fields are updated, valid windows are coalesced, and `invalidated_at` is reset for live re-assertion.

Before the merge, a predicate that ends with its own object's words (with or without a leading article) is trimmed, so a model's `Daniel | is a chef | chef` is stored as `Daniel | is a | chef` and renders "Daniel is a chef" once. `works at | Acme` is unchanged, and a predicate is never trimmed to empty.

## Temporal Semantics

The schema separates two clocks:

- valid time: `valid_from` / `valid_until`, meaning when a fact or relationship is true in the modeled world;
- transaction time: `created_at` / `invalidated_at`, meaning when the system believed the record.

Live recall excludes invalidated records. As-of recall can answer what was believed at a past system time and what was true at a valid time.

## Schema Operations

- `ISchemaBootstrapper.BootstrapAsync()` creates constraints/indexes idempotently, applies the migration scripts (since
  2.3.0; `Neo4jOptions.ApplyMigrationsOnBootstrap`, default true) and validates vector dimensions.
- `IMigrationRunner` applies versioned `.cypher` migrations (the base sequence, then each active extension's) and records
  applied versions in `(:Migration)` nodes; bootstrap calls it, and an operator who owns the schema calls it directly.
- `agentmemory schema-check` compares live database objects with `SchemaConformance.ExpectedObjectNames(dimensions)`.
- `agentmemory schema-parity` compares the .NET schema descriptor against embedded upstream Python snapshots.


### Experimental module record bookkeeping

The optional `module-bookkeeping` declaration also owns `ModuleKey`: `id`, `module_id`, `type`,
`owner_id`, `key`, `version`, `current_id` and the transient `lock_token`. Its unique `module_key_id`
constraint is applied only through the held module migrator. The default base schema is unchanged.
Module type labels/properties/relations are owned by the resolved manifest and migration namespace
claims. Version records use the SDK-reserved `id`, `key_id`, `key`, `owner_id`, `created_at`,
`invalidated_at`, `superseded_by`, `source_session_id`, `source_message_ids` and `source_excerpt` fields,
and the existing `SUPERSEDED_BY` relationship between versions. No core record is relabeled.
See [module writes and limits](extensions/modules.md#transactional-neo4j-module-writes).

The opt-in [identity-evidence extension](extensions/identity-evidence.md) owns host assertions and bounded candidate lookup. It does not activate the new extraction resolver; durable decisions and review remain under implementation.

Reserved owner storage keys escape a leading `*` by adding one `*`; shared remains `*`, ordinary
owner keys remain unchanged. Owner IDs themselves are unchanged. Apply migration
`0012_reserved_owner_storage_keys` before using existing reserved-owner data. Shared reads also
require null owner_id, and writes fail closed on foreign pre-upgrade key collisions. The migration
does not reconstruct provenance already mixed by an earlier collision. Source and integration
qualification of this correction remain in progress.


Evidence-based ingestion wiring (implementation in progress): configure
`services.Configure<IdentityResolutionOptions>(o => o.Enabled = true)` and enable the
`identity-evidence` Neo4j schema extension before ingesting. Pipeline construction rejects a
backend without bounded candidates, the enabled schema or atomic scoped ingestion. Defaults
remain off and do not resolve identity backends or issue identity queries. In the enabled mode,
model/candidate/embedding work precedes the transaction; owner/shared identity locks precede
fact writes. Original subject/object words remain stored, confirmed targets are not upserted,
and decision-owned bindings use the repository-returned final Fact ID. A failure rolls back
the whole enabled ingestion; there is no best-effort replay. Same-surface ambiguous observations
remain separate and receive no guessed fact or relationship endpoint binding. Source context
and mentions are bounded (MaxContextUtf8Bytes, MaxMentionsPerIngestion). Review/revocation,
contextual activation, event evidence and final acceptance remain tracked as unfinished work.

The enabled ingestion owns its outer transaction boundary: starting it inside a caller-owned
write transaction is rejected before extraction, embedding or contextual model work. Idempotent
identity scope-lock rows are infrastructure and may remain after an unsuccessful attempt. New
facts, observations, decisions and fact-role support commit together. Optional writer-named
closings are a separate best-effort follow-up after that commit, like other post-write consequences:
model failure or cancellation can leave the new facts committed and the older facts still live.
A missing commit acknowledgement does not start that follow-up; retry uses stable source keys.
This composition and the split lock-acquisition correction are currently awaiting compilation
and their dedicated regression runs; no final delivery claim is made here.


### Original relationship assertion ownership (under implementation)

The opt-in identity-evidence extension version 4 declares IdentityRelationshipObservation with
SOURCE_IDENTITY/TARGET_IDENTITY links to its own scoped IdentityDecision records. The original
assertion is retained separately from current endpoint identity; decision RESOLVES_TO links select
current anchors. The ordinary RELATED_TO shape is unchanged. The original-record contract/payload
and native ingestion/read/review/erasure are qualified; full identity portability remains separate. See the
[owned extension contract](extensions/identity-evidence.md#version-4-original-relationship-observations-under-implementation).

Version 7 adds two optional properties on `IdentityRelationshipObservation` for competing role
claims. `identity_role_fact_id` references the original role fact. `identity_role_root_id`
references the later source message for the competing claim. Each property has a composite index
with `owner_id` as its first key. See the [competing role claim contract](extensions/identity-evidence.md#competing-role-claims-in-version-7).

Version 8 adds the optional `identity_reassertion_root_id` on `IdentityDecisionRevision` and a
composite index on `(owner_id, identity_reassertion_root_id)` for finding original repeated-role
receipts, including identity-only additions under a repeated role. See the
[receipt lookup and backfill contract](extensions/identity-evidence.md#repeated-role-receipt-lookup-in-version-8).

### Event-detail retrieval and portability compatibility

The opt-in event-detail read reuses the identity-evidence v4 fact-binding shapes; it adds no labels,
properties, relationship types or migrations. Full identity portability is separate. The legacy owner
export/import service refuses use before I/O while identity-evidence is enabled, so the old format
cannot silently stand in for a representation of decisions, revisions and owned support. These new
source paths compile and pass current unit and actual Neo4j controls; full identity portability remains separate.
