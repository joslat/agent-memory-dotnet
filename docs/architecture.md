# Architecture Overview — Agent Memory for .NET

The optional Python speech adapter opens a read-only native client with per-request ownership. A deployment can exercise a dedicated canary on that client during startup. Independently, the provider can send a synthetic input directly to the configured embedding endpoint on startup and every 90 seconds during its lifespan. MDS owns profile activation and the speech host owns the per-turn deadline. [Speech adapter](../integrations/agentmemory-mds/README.md)

## Experimental Mind application convention

`AgentMemory.Extensibility.Ampack.MindReader.Read(verifiedFamily)` is an explicit, data-only reader for
`agentmemory.mind/2.0`. It validates signed behaviour/values/relationship members, native type ownership,
closed embedded JSON schemas, references and version ranges. Structured role fields are canonical JSON
strings in native scalar properties. A deterministic core and exact signed stage variants are generated
outside ranked retrieval, with a combined 16,000-byte ceiling; excessive input is refused, never truncated.
The reader uses JsonSchema.Net 9.4.0 for closed contract validation, with no external schema resolution.

There is no automatic DI registration, database migration, tool registration or model call. Existing
hosts never call this reader unless explicitly enabled. The reader neither activates a Mind nor grants
tool access. It does not prove natural-language consistency, model behaviour or corpus completeness.
Behaviour evaluation uses separately versioned signed assets; current retrieval Trial/Certify formats
are unchanged. Native E0 remains data-only; this convention adds no Rust/WASM execution.

## Experimental pack inspection and local knowledge

Verified native packs expose their exact `assets/` bytes through `LoadedPack.Assets`. This is data
access after normal signature, policy and format admission; it does not activate code or insert
instructions. An application recognising a signed profile must select it explicitly, bound its
asset sizes, validate its convention and role map, and bind only its own registered capabilities.
DemoBrain's optional Swiss Tutor binding is an application example, not a normative ampack execution
profile or an E2 WebAssembly runtime.

Loaded packs expose `PackDerivationInfo` projected from the verifier's strict parser. Making-of
provenance is independent of composition and never inherits parent trust. `PackMemory.WithLocalChanges`
builds an effective graph before lookup, search, filters and traversal, preserving the signed base.
`PackArchiveUpdates.MergeAttestations` is an explicit pure operation: both archives verify whole,
signed content must be identical, and earlier carried evidence is retained. Hosts own atomic archive
replacement and recovery. Fresh withdrawals remain authoritative for writes and history as well as reads.

The optional [pack-local-state extension](extensions/pack-local-state.md) stores owner/brain-scoped
policies and amendment history. Writers and protection changes serialize on the same mount lock,
then check policy revision, actor, ownership and digest. User/system assertions have their own
provenance; restore retains history. Historical effective reads resolve the exact retained verified
base and then apply past assertions before filters, search or traversal. Missing bases are unavailable.
Current trust, signed revocations, usage admission and erasure tombstones remain authoritative at every clock.
Optional canonical withdrawal and local writes serialize on a pack gate; withdrawal removes personal payload copies.
Upgrade preflight retains the old effective revision on conflict and never downgrades another brain's shared baseline.

`ContextCompiler.ApplicabilityPolicy` is null by default: no policy resolution, descriptors or judge
requests. An explicit policy runs after isolation resolution and before eligible contributors;
invalid identities and failures preserve exhaustive reads. `SystemOneApplicabilityJudge` uses a
separate prompt and configured endpoints; post-retrieval judging is unchanged. Gate and Extensibility
continue to reference Abstractions independently. A finite synthetic target evaluation is recorded
by DemoBrain; normal pruning requires its matching current receipt and qualified stack size. It is
not a universal coverage or production-workload latency guarantee.

An observation-only policy starts independently of exhaustive contribution and cannot apply exclusions.
The host's descriptor bridge uses published metadata and a bounded, content-free local status batch;
packs with unsummarized personal assertions remain eligible. Scope/revision changes during judging
fall back broadly. Applicability has its own endpoint deadlines and response bound; ordinary record
judging retains its original protocol and transport branch.

**Last Updated:** 2026-11-11 (calendar identity integrity; broader identity work remains in progress)
**Author:** Jose Luis Latorre Millas
**Canonical Specification:** [specification.md](specification.md)

---

## 1. Vision & Goals

### Calendar values before name matching

`CalendarValues` recognises bounded, whole calendar literals in Core. For OBJECT and explicit temporal
types, supported complete dates compare by year/month/day before the resolver's name matcher chain.
Missing precision is retained; invalid or ambiguous recognised shapes never fall through to fuzzy or
semantic name identity. Exact, fuzzy, partial and semantic matchers also protect their direct entry
points, and batch pre-warming does not embed these literals. `FactNames` preserves their original
spelling instead of substituting an entity display name. This integrity correction applies to the
existing resolver, independently of the planned opt-in identity engine.

The current grammar covers ISO `yyyy-MM-dd` and `yyyy-MM`, full English/Spanish month names with
day/year or day without year, and month/year. An optional known weekday is checked against a complete
date. Slash dates and ISO instants are recognised as unresolved shapes rather than interpreted using
process culture or reduced to a date. Other languages, arbitrary natural language, time-zone inference
and general interval interpretation are outside this grammar. No year comes from the machine clock.

Complete date candidates retain the existing repository candidate lookup in this correction; the
new bounded candidate backend belongs to the separate [identity design](evidence-based-identity-design.md).
The [acceptance matrix](evidence-based-identity-test-matrix.md) separates red/green focused evidence,
full-suite checks and live persistence verification.

**2.0 API stability:** the selected writer, Recommended composition and ordinary gate/update-judge
contracts are stable. Compound planner types, its options and the planner-taking assembler
constructor retain `AMGATE001`; the option stays off with no planner or extra call when disabled.
This boundary changes diagnostics, not storage/recall behavior, provider discovery or low-level
compatibility defaults. [Migration and host choices](migration-2.0.md).

**Retrieval composition:** Recommended disables automatic core query splitting; the frozen
Conversational preset and explicit request subqueries retain their behavior. The general MCP host
installs the optional gate only when `AgentMemory:RetrievalRouter` is explicitly configured.
Coding mode uses its strict JSON settings: `useRetrievalGate` controls Judge versus Floor,
independently of storage closing permission; `automaticQuerySplitting` is an explicit override.
Adapters consume the shared host registrations without adding provider dependencies.

**Judge response boundary:** the shared System One client rejects missing configured credentials
before transport and validates each requested probability as finite and within `[0, 1]`. An invalid
response fails that call rather than becoming a score. Existing per-type retrieval blending/floor
fallback and named-closing host-model fallback apply; valid negative verdicts are preserved.
Missing credentials participate in the existing cooldown and can recover on a later attempt.

**Recommended adapter composition:** `AgentFrameworkOptions.ApplyRecommended()`
disables question-turn deferral without resetting other host settings. This keeps the adapter's
ordinary extraction requests compatible with the single-user-turn writer when migrating from
Conversational. It introduces no provider dependencies or automatic registrations. Conversational
and unconfigured adapter behavior remain unchanged; explicit overrides apply after the preset.

**Agent Framework pending-turn visibility:** `AgentFrameworkOptions.IncludePendingTurns` is an opt-in
projection from the existing `BackgroundExtractionQueue`. `TurnExtraction` registers user turns with
their application, owner and session; completion removes them even on failure or shutdown cancellation.
The shared `PendingTurnContext` applies history admission, deduplication and a bounded rendering budget
for the context provider, history provider and facade. Snapshotting before recall covers completion
racing with recall. No new repository, schema or model calls are involved. Off, turns are not tracked
and prompt content is unchanged. Custom schedulers and durable retry are outside this capability.
See [configuration and lifecycle](agent-framework.md#reading-a-turn-while-it-is-still-being-learned).

### What It Is

Agent Memory for .NET is a **native .NET implementation of graph-native persistent memory for AI agents**, backed by Neo4j. It provides three memory layers — short-term (conversations), long-term (entities, facts, preferences, relationships), and reasoning (traces, steps, tool calls) — that persist across agent sessions and runs. The system is designed as a **framework-agnostic core** with an adapter model that enables integration with Microsoft Agent Framework, GraphRAG, MCP, and future frameworks. *(Spec §1.2–1.3)*

### What It Provides

- **Three-layer memory model**: short-term, long-term, and reasoning memory — each with dedicated domain types, repositories, and services *(Spec §3.1)*
- **Framework-agnostic core**: the memory engine has zero dependencies on MAF, GraphRAG SDKs, or any AI framework *(Spec §2.4)*
- **Adapter model**: MAF, GraphRAG, and MCP are thin adapter layers that depend inward on the core — never the reverse *(Plan §7.4)*
- **Neo4j graph-native persistence**: direct Neo4j driver usage, no ORM, with schema bootstrapping and migration support *(Plan §7.3)*
- **Context assembly**: configurable recall with budget enforcement and truncation strategies *(Spec §3.4, Plan §14)*
- **A projection layer between assembly and the prompt**: one place where a rendering decision is made,
  read by all three rendering surfaces, so a fix lands once instead of three times or rots in two
  (§3.2.8)
- **Extraction pipeline**: pluggable extraction from conversations to structured long-term memory *(Plan §13)*
- **Schema extensions**: named, versioned, **additive-only** schema modules, so a new memory capability
  can bring its own labels, properties, relationship types and migrations without editing the base
  schema every deployment shares — with an ownership report that fails when a shape has no owner
  (§4.3.1, §4.7, [`docs/extensions/`](extensions/README.md))
- **An off-by-default posture for everything added recently**: valid-time gating, prospective firing,
  the projection layer, delta recall, legible forgetting, derived/arithmetic memory, the working-memory
  tier and the access-tracking queue all ship dark, and "off" means byte-identical (§3.6)
- **Owner/store scoping**: `MemoryScope`/`owner_id` isolation runs through the repository, recall,
  GraphRAG, reasoning, and maintenance layers, but it is opt-in per call — a null scope (the
  backward-compatible default) is global, not isolated. Multi-tenant hosts must establish an owner scope
  for every agent run; see [Owner isolation](getting-started.md#owner-isolation) and the
  [threat model](security/threat-model.md) for exactly which isolation properties hold today, which are
  partial, and which are open gaps with an owner and a plan.

### What It Does NOT Do

- **No Python runtime** — purely .NET, no Python bridge or subprocess *(Spec §1.4)*
- **No bundled LLM** — extraction and embedding providers are pluggable interfaces *(Decision D5)*
- **No fork of upstream Python agent-memory** — inspired by its architecture, not a port *(Spec §0.1)*
- **Not an official Neo4j product** — independent community project *(Spec §1.1)*

---

## 2. Layered Architecture

### 2.1 Package Dependency Diagram

```
┌─────────────────────────────────────────────────────────────────────┐
│                        ADAPTERS (Phase 3–6)                         │
│                                                                     │
│  ┌─────────────────────┐  ┌──────────────────────┐  ┌───────────┐  │
│  │ AgentMemory.        │  │ AgentMemory.          │  │ AgentMem. │  │
│  │ AgentFramework      │  │ SemanticKernel        │  │ McpServer │  │
│  │                     │  │                       │  │           │  │
│  │ + Microsoft.Agents  │  │ + Microsoft.          │  │ + MCP SDK │  │
│  │   .AI.*             │  │   SemanticKernel.*    │  │           │  │
│  └────────┬────────────┘  └─────────┬─────────────┘  └─────┬─────┘  │
│           │                         │                       │        │
│           └─────────────┬───────────┘───────────────────────┘        │
│                         │  depends inward                            │
│                         ▼                                            │
├─────────────────────────────────────────────────────────────────────┤
│                 EXTENSIONS & CROSS-CUTTING (Phase 4–5)               │
│                                                                     │
│  ┌───────────────────────────────────────────────────────────────┐ │
│  │ AgentMemory.Analytics  (optional GDS: PageRank + Louvain)     │ │
│  │ deps: Abstractions + Neo4j; graceful no-op w/o GDS plugin     │ │
│  └───────────────────────────────────────────────────────────────┘ │
│                                                                     │
│  ┌──────────────────────┐  ┌──────────────────────┐  ┌───────────┐ │
│  │ Observability        │  │ Extraction.          │  │Enrichment │ │
│  │ (OTel decorators)    │  │ AzureLanguage        │  │(Geocoding)│ │
│  │                      │  │ (Azure Text Analytics│  │           │ │
│  │ + OpenTelemetry.Api  │  │                      │  │ + Nominat │ │
│  │   1.15.3             │  │ + Azure.AI.TextAnal) │  │ + Wikimed │ │
│  └──────────┬───────────┘  └──────────┬───────────┘  └─────┬─────┘ │
│             │                         │                    │         │
│             └─────────────┬───────────┘────────────────────┘         │
│                           │  decorates / extends                     │
│                           ▼                                          │
├─────────────────────────────────────────────────────────────────────┤
│                    INFRASTRUCTURE (Phase 1)                          │
│                                                                     │
│  ┌──────────────────────────────────────────────────────────────┐   │
│  │  AgentMemory.Neo4j                                    │   │
│  │  (persistence — repositories, Cypher, schema, transactions) │   │
│  │                                                              │   │
│  │  + Neo4j.Driver 6.3.0                                       │   │
│  │  + Microsoft.Extensions.DI/Logging/Options 10.0.12           │   │
│  └──────────────────────┬───────────────────────────────────────┘   │
│                         │  depends on                               │
│                         ▼                                           │
├─────────────────────────────────────────────────────────────────────┤
│                    ORCHESTRATION (Phase 1)                           │
│                                                                     │
│  ┌──────────────────────────────────────────────────────────────┐   │
│  │  AgentMemory.Core                                     │   │
│  │  (services, stubs, validation, context assembly, projection)│   │
│  │                                                              │   │
│  │  + Microsoft.Extensions.DI/Logging/Options 10.0.12           │   │
│  └──────────────────────┬───────────────────────────────────────┘   │
│                         │  depends on                               │
│                         ▼                                           │
├─────────────────────────────────────────────────────────────────────┤
│                    FOUNDATION (Phase 1)                              │
│                                                                     │
│  ┌──────────────────────────────────────────────────────────────┐   │
│  │  AgentMemory.Abstractions                             │   │
│  │  (domain models, service interfaces, repository interfaces, │   │
│  │   configuration options — IGeocodingService,                │   │
│  │   IEnrichmentService added Phase 5)                         │   │
│  │                                                              │   │
│  │  One approved external dep: M.E.AI.Abstractions 10.10.1     │   │
│  └──────────────────────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────────────────────┘
```

> **Note (2026-08-15):** This diagram predates the **NAMS package trio** shipped with NuGet 1.3.0 —
> `AgentMemory.Nams` (framework-free hosted-backend client), `AgentMemory.AgentFramework.Nams`
> (MAF/NAMS provider), and `AgentMemory.McpServer.Nams` (NAMS MCP tools). They form a separate,
> self-contained branch beside the layers above (B9–B11 in §5 define their boundaries; §3.5 describes
> them) and are deliberately not drawn into this diagram.

> **Note (2026-08-16):** Two additions since the diagram was drawn sit *inside* existing boxes rather
> than beside them, which is the point of both. The **projection layer** (`MemoryContextProjector`,
> `IProjectionFeature`, `ProjectionRenderer` — §3.2.8) lives in `AgentMemory.Core`, downstream of
> context assembly and upstream of every rendering surface; it introduces no package and no dependency.
> The **schema-extension system** (`ISchemaExtension`, `SchemaExtensionRegistry` — §4.3.1) lives in
> `AgentMemory.Neo4j` beside `SchemaBootstrapper`/`MigrationRunner`, because an optional schema module
> is a persistence concern and nothing above the Neo4j layer needs to know it exists.

### 2.2 Dependency Direction Rule

**Dependencies flow strictly inward.** Adapters (MAF, SemanticKernel, Observability, MCP) depend directly
on Core, never on Neo4j or on each other. Neo4j depends on Core and Abstractions as its own, separate
branch. Core depends on Abstractions. Never the reverse. See the diagram below.

**One deliberate exception: layered adapters.** An adapter may depend on another adapter when its
whole purpose is to *extend* it rather than to reimplement it. Two exist:
`AgentMemory.AgentFramework.Nams` → `AgentMemory.AgentFramework`, and
`AgentMemory.Extensibility.AgentFramework` → `AgentMemory.AgentFramework`. The second is the sharper
case: it *inherits* the shipped MAF provider so the core context block comes from `base`, which is
what makes an empty module set byte-identical rather than merely equivalent. The alternative — a
parallel provider that re-renders core memory — is the second rendering path this codebase has
already recorded as the place the #92 admission gate drifts.

The module adapter uses supported protected methods on `Neo4jMemoryContextProvider`, with no
friend-assembly grant: `RenderAdmittedBlock` admits each untrusted item using the effective policy
and security options, then shares the existing delimiter/escaping implementation. `StoredMessageId`
only maps an existing provider ID; it neither persists a message nor proves a source exists.
`QuestionOf` gives core and module retrieval the same last non-empty user question, even when
an assistant/tool message follows. Empty modules still delegate the unchanged core output.

Built-in schema extensions and the experimental SDK share internal dependency closure/order through
`shared/DependencyOrder.cs`, linked into both projects. This preserves built-in ready-batch order
and diagnostics without giving the SDK a Neo4j dependency or exposing a public registry.
The SDK's version/range and owned-ID validators are documented under [modules](extensions/modules.md);
the bounded data-only manifest reader rejects ambiguous/unsupported wire fields. Complete semantic
resolution is available; the runtime host remains unfinished. Parsing does not grant activation permission.
Assembly-file/image discovery inspects PE metadata and bounded embedded resources without loading
implementation code. It checks manifest/informational-version agreement but does not authenticate
publishers or grant trust. The already-loaded assembly overload reads attribute metadata only.
Local manifest validation now checks owned ontology names, provenance reservations, relationships,
render templates, numeric constraints and typed views. It returns all problems without database or
provider calls. The pure complete-set resolver freezes caller data, checks ranges, dependencies,
cross-module names/targets and cycles, and returns no partial set on failure. Its metadata fingerprint
excludes future profile/configuration/trust identities. Feature inputs do not prove DI registrations;
Pure profile composition now reconciles explicit entries, version intervals and store/provider
bindings against planning inputs, refusing graph links across distinct stores. Its hash includes exact
profile bytes; options values, trust and source identity remain activation obligations. Explicit CLI migration wiring is available; dynamic runtime DI wiring, host probes and activation remain unfinished; static ingestion registration is available. Derived schema descriptors now carry stable
constraint/index names and exact label/property identities. Local and complete-set guards reject
collisions with each other or reserved actual base/built-in/upstream objects. Packaged standalone
editor schemas complement runtime validation; they add no production dependency or schema writes.

The held module storage adapter references `Abstractions` directly for `IMemoryIsolationPolicy` and
read scopes; it does not reference Core or a framework SDK.
Framework-facing layered adapters still never depend on `Neo4j`. The experimental
`AgentMemory.Extensibility.Neo4j` storage adapter is a separate storage-specific branch: it
references the module SDK and public Neo4j APIs, without a Core friend-assembly escape. Its current
implementation derives deterministic migration statements/keys/hashes and explicitly plans/applies
generated schema with recoverable ownership intents. Embedded handwritten-source discovery and an
internal compiler with owned-namespace and operation checks are built. Explicit handwritten
execution uses exact database assessment and atomic backfill progress; explicit profile CLI wiring uses
the same engine.
Built-in extension lint is linked into the storage adapter through
`shared/AdditiveMigrationLint.cs`, preserving existing diagnostics for script validation. Generated
DDL uses fixed templates and validated identifiers, so quoted keyword properties remain valid.

Typed ingestion proposals and pure admission live in the SDK's `Ingestion` namespace. The admission
helper shares scalar validation with manifest filters, but evaluates no filter placeholders in stored
values. It deep-copies accepted JSON/collections and checks provider/type ownership, property bounds,
source-ID membership and explicit shared-write selection. It performs no database or model calls.
Provider orchestration now explicitly binds authorized providers and stores, resolves the owner first,
awaits each batch in dependency order and replays frozen inputs without provider/current-clock calls.
The store contract requires a transaction per admitted batch, and uncertain acknowledgements remain
unknown rather than assumed rollback. The held Neo4j store now verifies source provenance and writes versioned records/links in one provider
transaction. Its SDK-owned key constraint is prepared by explicit migration application, with no core
schema changes when disabled. Explicit scoped reads and shared views are implemented in the held SDK/Neo4j adapter; explicit framework ingestion and view contribution are wired;
shape acceptance alone must never stand in for storage checks. See [proposal admission](extensions/modules.md#typed-proposals-and-pure-admission).

The portable `AgentMemory.Extensibility` itself depends on `Abstractions` alone, asserted by a test over assembly
references rather than left to intention.

```mermaid
graph TD
    MAF["MAF Adapter<br/>(Phase 3)"] --> Core
    SK["SemanticKernel Adapter<br/>(Phase 6)"] --> Core
    OBS["Observability<br/>(Phase 4)"] --> Core
    MCP["MCP Server<br/>(Phase 6)"] --> Core
    Neo4j["AgentMemory.Neo4j<br/>(+ GraphRAG retrieval)"] --> Core
    Neo4j --> Abs
    ModuleStore["Extensibility.Neo4j<br/>(held storage adapter)"] --> Neo4j
    ModuleStore --> ModuleSdk["Extensibility SDK"]
    ModuleSdk --> Abs
    Core["AgentMemory.Core"] --> Abs
    Abs["AgentMemory.Abstractions<br/>(M.E.AI.Abstractions only)"]
    OBS -. decorates .-> MAF
    OBS -. decorates .-> Neo4j
```

### 2.3 Target Frameworks (.NET 10)

The repository targets **net10.0 everywhere** — apps, tools, tests, samples (root
`Directory.Build.props`) — **except the shipped library packages, which multi-target
`net10.0;net9.0;net8.0`**, so consuming `AgentMemory.*` from .NET 8/9 is unchanged. The one
consumer-visible consequence: `agent-memory-mcp` ships as a DotnetTool, so installing or updating it
now requires the .NET 10 runtime. The move surfaced three known-vulnerable transitives under net10
resolution (fixed: Testcontainers.Neo4j 4.11.0→4.14.0, two pinned patches; none reached a shipped
package). **No net9→net10 performance claim is made or supportable**: the hermetic perf harness gates
on query counts (unchanged, 3/3 passing) and two runs of identical code differed by 12 points of wall
time in an internal comparison.

---

## 3. Package Responsibilities

### 3.1 AgentMemory.Abstractions

| Attribute | Value |
|---|---|
| **Purpose** | Domain contracts — all models, interfaces, and configuration types shared across the system |
| **Dependencies** | **Microsoft.Extensions.AI.Abstractions** 10.10.1 (approved, D-AR2-1) — .NET BCL otherwise (multi-targets net8.0/net9.0/net10.0) |
| **MUST NOT reference** | Neo4j.Driver, Microsoft.Agents.*, any GraphRAG SDK, any MCP SDK, any NuGet package **except** Microsoft.Extensions.AI.Abstractions |
| **Key types** | 120 domain records (`IdentityNameFiling`, `ListedMention`, `UnresolvedMention`, `PersonHolder`, `PersonNamesPage`, `NamedPersonDetails`, `IdentityResolution`, `IdentityResolutionStep`, `IdentitySeparation`, `RecalledItemEntity`, `MemoryOperationReceipt`, `PersonIdentity`, `OwnerIdentityState`, `OwnerGraphNode`, `OwnerGraphEdge`, `OwnerGraphValue`, `ExtractedEntityReference`, `IdentityReviewRequest`, `IdentityReviewEntry`, `IdentityReviewResult`, `IdentityRelationshipObservation`, `IdentityAdjudicationEvidence`, `IdentityAdjudicationCitation`, `TimeWindow`, `MemoryWhyNot`, `OwnerMemoryExport`, `OwnerErasure`, `OwnerImportResult`, `MemoryLink`, `MemoryIntegrityReport`, `MemoryIntegrityRule`, `MemoryRoute`, `MemoryRoutePlan`, `RecalledRelationship`, Conversation, Message, Entity, Fact, Preference, Relationship, MemoryHistoryQuery, MemoryHistoryRecord, ReasoningTrace, ReasoningStep, ToolCall, ToolCallStats, IngestionItemOutcome, MemoryContextRankedItem, MemoryContextSectionDiagnostics, UnifiedExtractionResult, ExtractionWindow, EntitySummary, MemoryBlock, BulkIngestionResult, `ProjectedContext`, `ProjectedItemAnnotation`, `ProjectedBlock`, `SupersededFact`, `WorkingMemoryBlock`, `MemoryDelta`, `MemoryDeltaRequest`, `SupersededFactPair`, `SupersededPreferencePair`, `FactDeltaRows`, `PreferenceDeltaRows`, `ProspectiveDueResult`, `ForgottenTopicSummary`, `RecallSubQuery`, `SubQueryYield`, `RecallFanOutReport`, etc.), 64 service interfaces (incl. `IPassageRelevanceScorer`, `IMemoryDoctor`, `IIdentitySourceProvider`, `IMemoryClosingApprover`, `IPreferenceSourceCheck`, `IMemoryUpdateJudgeFallback`, `IMemoryTiers`, `IMemoryTierSource`, `IMemoryWriter`, `IMemoryGate`, `IMemoryUpdateJudge`, `IMemoryRecallExplainer`, `IMemoryOwnerDataService`, `IMemoryIntegrityService`, `IMemoryRouter`, `IMemoryAccessTracker`, `IWorkingMemoryService`) (incl. `IMemoryIsolationPolicy`, `IUnifiedMemoryExtractor`, `IMultiSessionUnifiedMemoryExtractor`, and `IMemoryReranker`, `IEntitySummaryService`), 16 repository interfaces (incl. `IOwnedMessageReader`, `IMemoryOperationReceiptStore`), 20 configuration types (incl. `DerivedMemoryOptions`, `WorkingMemoryOptions`) (incl. `MemoryRankingOptions`, `MemoryIsolationOptions`, `MemoryProjectionOptions`, and `ReasoningMemoryOptions` with its `DefaultTraceTrustLevel`), 46 enums (incl. `MemoryDoctorSeverity`, `IdentityReviewAction`, `IdentityAdjudicationVerdict`, `MemoryPreset`, `ExtractionPath`, `ExtractionInputMode`, `FactClosureReason`, `DatePrecision`, `DerivedFactMode`, `DerivationOperators`, `MemoryProfile`, `RankingIntent`, `DuplicateStatus`, `EntityMatchType`, `MemoryNodeKind`, `MemoryOperationAccess`, `MemoryIsolationMode`, `IngestionStatus`, `IngestionStage`, `IngestionItemStatus`, `MemoryItemKind`, `IngestionFailureMode`, `MemoryTrustLevel`, `AssistantContentMode`, `TemporalValidityMode`, `ValidTimeMode`, `TraceKind`, `ExtractionProvenanceMode`, `TemporalQueryClocks`, `ProjectedBlockKind`, `MemoryTypeAffinity`) |

**Namespace structure:**
```
AgentMemory.Abstractions.Domain        — records and enums
AgentMemory.Abstractions.Services      — service interfaces
AgentMemory.Abstractions.Repositories  — repository interfaces
AgentMemory.Abstractions.Options       — configuration records
```

### 3.2 AgentMemory.Core

**Strict chat reads.** With `StrictMultiTenant`, the assembler carries the resolved owner
through recent messages, scored and unscored searches, fan-out and historical requests.
The short-term service caps the recent limit and forwards to `IOwnedMessageReader`.
When either layer lacks that capability, strict recall returns empty chat sections.
Neo4j checks the conversation owner, both session IDs, the message's recorded conversation
and its sole parent before applying either limit. The historical path uses the transaction
instant for both sections. Live recall excludes invalidated messages. No schema change
or identity extension is required. The session-only paths in other modes are unchanged.

**Explicit ingestion intent.** `ExtractionRequest.InputMode` separates caller intent from provider
configuration. `Unspecified` retains the existing entry points and provider/prompt paths.
`ConversationTurn` validates one target user message and requires an enabled writer; `Import` bypasses
writers and uses configured extractors. Core validates mode/deferral conflicts before service work,
and all batch requests before a multi-session call. Explicit live turns cannot be coalesced into that
batch API. The internal extraction stage carries intent; public service and extractor interfaces are
unchanged. Core's no-op stubs are excluded from explicit-mode provider availability checks. Writer
failure fallback, provenance, scope, trust and persistence policies otherwise retain their contracts.
This is an additive selection API, not a provider preset or a measured policy improvement.

**Private evidence for explicit turns.** With
`IdentityResolutionOptions.UseOwnerOnlyConversationEvidence`, the built-in
pipeline authorizes each `ConversationTurn` before loading its history.
The service skips its usual session-only context read. The pipeline
requires the policy's tenant read owner, write owner and request user
to agree. It narrows the authorized scope to private rows. The writer,
candidate planner, fact-end checks and persistence receive that scope.
Recall retains its own policy and options.

The owned message reader checks a single recent session page, bounded by
`ShortTerm.MaxMessagesPerQuery`. The stored target and any supplied context
must match IDs, conversation, session, role, content and tool call IDs.
Stored timestamps and metadata take precedence. Automatic context keeps
earlier messages in that conversation up to the configured turn count.
Explicit context must be distinct, earlier and in order. Unsupported
storage, an absent user, a missing or disputed message and an invalid
window fail before a provider sees the turn. The stored target cannot be
dated ahead of the host clock. For a clock lead of up to 32 ms the
reader can wait twice if a timer returns early. It requests up to 34 ms
of delay in total and checks the clock again after each wait. It never
advances the timestamp or the clock. Keep the database
and application clocks in sync. Before persistence, the Neo4j identity transaction locks the
conversation and the messages used for extraction. It rechecks ownership,
the parent link, session, clock, speaker, text, tool IDs and liveness.
An edit during extraction prevents the write. Existing identity restrictions
on applied-once operation IDs still apply.

The option defaults off. Off adds no message read, provider call or
prompt change. Unspecified inputs and imports keep their previous paths.
Batch validation already excludes explicit conversation turns.

Core's `ExtractBatchAsync` resolves every request's read scope and write owner before extraction or
persistence, including when no multi-session extractor is enabled. A late policy rejection fails the
whole batch before work starts. Those exact resolutions are reused during processing, so custom
policies run once per request. This is validation before side effects, not an all-or-nothing database
transaction: later provider or persistence failures retain the existing outcome/transaction behavior.
Custom pipeline implementations still own their own validation; the default interface fallback has
no isolation-policy dependency.

| Attribute | Value |
|---|---|
| **Purpose** | Orchestration — service implementations, extraction pipeline, context assembly, stubs |
| **Dependencies** | Abstractions (project ref), Microsoft.Extensions.AI.Abstractions 10.10.1, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.12, Microsoft.Extensions.Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12, FuzzySharp |
| **MUST NOT reference** | Neo4j.Driver, Microsoft.Agents.*, any GraphRAG SDK |
| **Key types** | SystemClock, GuidIdGenerator, StubEmbeddingGenerator, EmbeddingOrchestrator, StubExtractionPipeline, StubEntityExtractor, StubFactExtractor, StubPreferenceExtractor, StubRelationshipExtractor, StubEntityResolver, `MemoryContextFormatter` (#92 Phase 6), `InstructionLikeContentDetector`/`RecalledMemoryDelimiter`/`RecalledMessageRoleGate` (shared by the Agent Framework and Semantic Kernel adapters, #92 Phases 6-7), `MemoryContextProjector`/`IProjectionFeature`/`ProjectionRenderer` (§3.2.8) |

#### 3.2.1 Ingestion outcomes (#101)

`PersistenceStage` delegates writer-confirmed repeats to the internal `ConfirmedMemoryReinforcement`
component. It runs after core persistence and corrected-name propagation, outside the core transaction,
and before the working-memory rebuild. Only live facts/preferences belonging to the same owner are
reinforced, once per confirmed ID; failures remain best-effort and caller cancellation propagates.
This separation does not change extraction prompts, closing rules or repository operations.

`MemoryEmbeddingPreparation` owns both batch and individual embedding preparation before the storage
transaction starts. Invalid or failed batch responses retain the existing item-by-item fallback.
Its prepared data is passed into persistence and reused after a confirmed rollback.
`PersistenceOutcomes` shares success/failure recording between preparation and persistence, including
the same fail-fast exception and accumulated outcomes. Neither component depends on a storage provider.

`EntityPersistence` writes entities and returns their name/alias lookup and distinct persisted count.
It retains batch fallback, explicit provenance and speaker-name embedding at their existing position
inside persistence. `MemoryUserNames` supplies the shared speaker/name vocabulary to extraction,
the writer and context assembly; these callers no longer depend on the persistence orchestrator.
`PersistenceMetadata` shares monotonic trust and repository-owned provenance rules across item types.

`PreferencePersistence` and `RelationshipPersistence` own their typed writes and deterministic
replacement handling within the same transaction. Their results retain source-key mappings and
persisted/created IDs for the subsequent writer-named or similarity-judge closing step. Relationship
resolution reuses the entity map and owner-scoped lookups; replacement edges end only after their
successors were persisted. These components preserve the existing policy differences between writer
and extractor turns.

`FactNames` supplies one naming rule for fact preparation, correction matching and batch identity.
`FactPreparation` preserves owner-scoped trust and per-item provenance when constructing a write;
it still runs inside persistence where the existing-fact lookup belongs. The pure
`WithinExtractionFactDeduplication` step runs before the transaction and keeps its existing number,
negation, validity and source-role safeguards.

`JudgedMemoryClosings` discovers writer-named and similarity candidates. One internal `ClosingPolicy`
owns judge availability, batch evaluation, named-only host-model fallback and score approval. It keeps
the two paths' existing request text, thresholds and fallback rules. Both require a finite score in
`[0, 1]` before applying their threshold; invalid or missing scores leave the corresponding stored
memory open. The original judge dictionary is retained, including custom key lookup semantics.
Candidate filtering, source-local duplicate precedence and application order remain in the source.
Within-extraction fact merging retains additional named closing targets on the prepared fact.
Persistence writes the merged statement once, then presents each retained target to the closing
judge using that persisted statement. This preserves all proposals without inflating mention counts.
The writer maps a relationship-shaped replacement of a stored fact back to a fact, retaining its
target and correction flag without requiring new entity endpoints. Actual relationship replacements
continue through the relationship path.
Every automatic ingestion closing now reaches one internal
`ClosingPipeline` as a typed `ClosingProposal`: fact supersession carries its temporal reason and
clock, preference supersession carries its successor, and relationship ending carries its end time
with optional successor attribution. The pipeline owns repository application and successful journal
recording. Fact withdrawal and post-merge entity retirement are separate proposal types using their
existing invalidation APIs without a successor or a new journal entry. The pipeline preserves
source-specific outcome attribution, repository refusals, cancellation and
exceptions. It adds no judge call, global deduplication or new decision rule. `PersistenceClosingJournal` retains
the existing asynchronous operation lifetime. `EdgeEnding` runs after relationship writes inside persistence.
`CorrectedNamePropagation` runs after the core transaction, before confirmation reinforcement and
the working-memory rebuild. This decomposition preserves their existing call order and failure rules.
When a corrected-name merge is declined by the store, propagation stops for that name pair: the source
entity stays live, its facts are not restated, and the target embedding is not refreshed.

`FactPersistence` owns fact writes and their batch fallback. Its per-operation `FactWriteSet` tracks
the current-value decision, source order and written/created IDs. `FactReplacementResolver` applies
deterministic replacements only after the writes finish and returns edge-ending work to the stage.
Only confirmed fact closings schedule that work. Declined corrections stay in the live support set;
an event date is protected while any incoming relationship remains live after edge-ending attempts.
Speaker-name lookup belongs to `EntityPersistence`. The stage coordinates these components and
transaction/replay boundaries; writer-turn selection now uses the extraction result explicitly.

`ExtractAndPersistAsync`/`IMemoryExtractionPipeline.ExtractAsync` extract and persist independent
items (entities, facts, preferences, relationships) from a batch of messages. Individual items can
fail at any stage — an extractor throws, an entity fails validation or resolution, a node fails to
persist, or its `EXTRACTED_FROM` provenance edge fails after the node itself succeeded — and by
default (`IngestionFailureMode.BestEffort`) the pipeline keeps going: one bad item must not discard
several good ones. `ExtractionResult` makes that visible instead of only logging it:

- `Status` (`IngestionStatus`: `Succeeded` / `PartiallySucceeded` / `Failed`) — derived from
  `Outcomes`: any `Failed` item outcome makes it at least `PartiallySucceeded`; `Failed` overall only
  when *nothing* succeeded. Nothing to ingest is `Succeeded`, not `Failed`.
- `Outcomes` (`IReadOnlyList<IngestionItemOutcome>`) — one entry per meaningful event (a success, a
  validation/resolution skip, or a failure), each carrying `Kind` (entity/fact/preference/
  relationship), `Stage` (extraction/validation/resolution/persistence/provenance/relationship-
  persistence), a stable `ErrorCode` (`MemoryErrorCodes`, all `MEMORY_`-prefixed), and `Retryable`.
  Routine confidence-threshold filtering is deliberately **not** recorded — it's expected pipeline
  behavior, not a failure or a meaningful skip.

Set `ExtractionOptions.FailureMode = IngestionFailureMode.FailFast` to instead stop at the first
failure and throw `MemoryIngestionException`, which carries every `IngestionItemOutcome` completed
before the failure (`CompletedOutcomes`) so a caller can see exactly how far ingestion got. The four
extractor categories (entity/fact/preference/relationship) run concurrently and can't be pre-empted
mid-flight, so fail-fast takes effect at the next stoppable point: once all four finish, or inside
the sequential per-item resolution/persistence loops. `OperationCanceledException` always propagates
as itself — under either mode — never converted into a partial or failed outcome.

Item-level transactionality (e.g. a fact and its provenance edges committing atomically) is an
explicit non-goal of #101 — Neo4j write ordering here is still best-effort, not atomic, and nothing
in the API claims otherwise.

#### 3.2.2 Monotonic trust for facts on re-extraction (#92 Phase 5)

Phase 3 made entity trust monotonic (re-resolving onto an already-`ApplicationTrusted` entity never
silently downgrades it) but explicitly deferred the same protection for facts and preferences, since
neither has an equivalent pre-fetch step: entity resolution hands `PersistenceStage` the existing,
previously-persisted record for free when it resolves a mention onto a known entity, but facts and
preferences flow straight from extraction into `PersistenceStage` with no such lookup.

Phase 5 closes this gap **for facts only**: `Neo4jFactRepository.UpsertAsync` MERGEs on the exact
`{subject, predicate, object, owner}` triple, and its Cypher `ON MATCH SET` unconditionally overwrites
`metadata` — so re-extracting the identical triple at a lower trust level (e.g. an ordinary later chat
turn re-stating a fact originally imported at `ApplicationTrusted`) would otherwise silently erase the
earlier elevation. `PersistenceStage` now pre-fetches any existing fact with the same triple via
`IFactRepository.FindByTripleAsync` before persisting, and takes the higher of the existing fact's trust
level and the current call's — the same `MaxTrustLevel` logic Phase 3 already established for entities,
preserving any other pre-existing `Metadata` keys along the way.

**Deliberately scoped to owner-scoped facts only, and deliberately excludes shared facts from the
pre-fetch itself.** `FindByTripleAsync`'s `MemoryScope?` parameter follows the read/recall convention
where an owner-less lookup means "search across every owner" — the opposite of what a `null` `ownerId`
means on the write side (the shared/global bucket). Pre-fetching with an owner-less scope for a
shared/global fact would risk adopting a *different* owner's trust level into a shared fact — a
cross-tenant leak. Unlike `FindDuplicateAsync` (whose raw `ownerId` parameter is documented as "null →
shared bucket only"), no existing repository primitive supports a safe shared-bucket-only lookup, so the
pre-fetch is skipped entirely when `ownerId` is null-or-empty (`string.IsNullOrEmpty`, matching
`DefaultMemoryIsolationPolicy`'s own null/empty treatment — an early version checked `ownerId is null`
only, missing the empty-string case); shared/global facts keep today's fresh-stamp behavior. This is a
disclosed, narrower-than-ideal limitation, not a silent gap.

For owner-scoped facts, the pre-fetch also passes `includeShared: false` — the opposite of
`MemoryScope.For`'s own default. The default (include shared) is right for reads (surface everything the
caller may see), but wrong here: `FindByTriple`'s Cypher has no `ORDER BY` before its `LIMIT 1`, so with
the default, a shared fact and this owner's own fact could both match the same triple and which one comes
back is unspecified — silently grafting an *unrelated* shared record's entire `Metadata` (not just its
trust level) onto this owner's fact. Excluding shared facts from the pre-fetch confines it to "does this
owner already have their own copy of this exact fact," which is the only question this fix needs to ask.

`FindByTripleAsync` also matches case-insensitively, while `Upsert`'s Cypher `MERGE` key is an
exact-string match. If a match is found, the fact actually persisted reuses the **existing** record's
`Subject`/`Predicate`/`Object` (not the freshly-extracted casing) — otherwise a same-triple,
different-casing re-extraction would `MERGE` onto a *different* node than the one just found, creating an
unwanted duplicate that also inherits the found record's trust level instead of updating it in place.

**Preferences are unaffected by this specific issue and don't need the same fix.** Unlike facts,
`Neo4jPreferenceRepository`'s MERGE key is the freshly-generated `PreferenceId` (`MERGE (p:Preference
{id: $id})`), not a natural key — so `PersistenceStage`'s extraction-time upsert never collides with an
existing preference node in the first place; every extracted preference becomes a genuinely new node.
The only path that reinforces an *existing* preference (`LongTermMemoryService`'s vector-similarity
dedup-on-create, via `MarkDeduplicatedAsync`) only touches `confidence`, never `metadata` — so it carries
no trust-downgrade risk either. (An earlier, less precise description of this limitation grouped facts
and preferences together; this section supersedes it.)

Proven live-Neo4j, not just at the mocked-repository unit level (`ExtractionOwnerStampIntegrationTests.
FullExtractionPipeline_FactReExtractedAtLowerTrust_DoesNotDowngradeExistingHigherTrust`): the same
"Ada works_at Acme" triple is extracted twice — first at `ApplicationTrusted`, then at a lower
`UserProvided` — and the surviving node (confirmed to be the *same* node, not a duplicate) keeps its
higher trust level.

#### 3.2.3 Trust boundaries for the Semantic Kernel adapter (#92 Phase 6)

A post-Phase-5 holistic audit of #92 (not a single phase's own self-review, which only ever sees that
phase's diff — a fresh, whole-subsystem read) found that `AgentMemory.SemanticKernel`'s `Neo4jMemoryPlugin`/
`MemoryContextFormatter` had **none** of Phases 1-3's protections: every recalled entity/fact/preference/
GraphRAG block rendered as plain, unescaped Markdown text, with no delimiting, no instruction-like-content
admission, and no trust-level awareness at all — a completely separate code path from
`AgentMemory.AgentFramework.Mapping.MafTypeMapper` that no earlier phase had touched.

Phase 6 closes this gap, reusing rather than duplicating Phases 1-3's security-sensitive logic:

- **Relocated, not duplicated:** `InstructionLikeContentDetector` (the regex-based instruction-like-content
  detector) and a new `RecalledMemoryDelimiter` (extracted from `MafTypeMapper`'s `WrapUntrustedContent`/
  escaping logic) moved from `AgentMemory.AgentFramework.Security` into `AgentMemory.Core.Security` —
  both were already adapter-agnostic (pure string-in, bool/string-out, no MAF-specific types), and
  `AgentMemory.Core`'s `InternalsVisibleTo` already granted both `AgentMemory.AgentFramework` and
  `AgentMemory.SemanticKernel` visibility into its internals, so no project reference changes were needed.
  `MafTypeMapper.WrapUntrustedContent` now delegates to the relocated `RecalledMemoryDelimiter`, eliminating
  the duplicate copy rather than leaving two independent implementations to drift apart. Both were already
  `internal`, so this is not a public-API change.
- **`MemoryContextFormatter.FormatRecallResult`** gained an optional `MemoryContextFormatterOptions`
  parameter (internal — Core cannot reference an adapter's public option types, the wrong dependency
  direction) with `Strict` (default `false`) and `MinimumTrustForAdmissionBypass` (default
  `ApplicationTrusted`). Every recalled entity/fact/preference/GraphRAG block is now delimited via
  `RecalledMemoryDelimiter.Wrap` regardless of mode (matching Phase 1); each item is evaluated by the same
  `InstructionLikeContentDetector` (Phase 2), with a trust-level bypass (Phase 3) using the already-shared
  `MemoryTrustLevel`/`GetTrustLevel()` (no relocation needed — always lived in `AgentMemory.Abstractions.Domain`).
  Delimiting/admission is block-level per category (matching MAF's granularity for the joined-text
  categories) but item-level for admission — a single flagged fact must not drop unrelated facts rendered
  in the same category block. Recalled conversation history (`RecentMessages`/`RelevantMessages`) is
  intentionally NOT delimited or evaluated, matching the Agent Framework adapter's own disclosed scope.
- **New public surface in `AgentMemory.SemanticKernel`:** `MemoryContextSecurityMode` (`Permissive`/`Strict`
  — a distinct type from `AgentMemory.AgentFramework.Security.MemoryContextSecurityMode`, since neither
  adapter references the other and duplicating a two-value enum is far lower risk than relocating an
  already-public type across a SemVer-locked package boundary) and `MemoryRecallSecurityOptions`
  (`SecurityMode`, `MinimumTrustForAdmissionBypass`). `Neo4jMemoryPlugin`'s constructor gained an optional
  trailing `IOptions<MemoryRecallSecurityOptions>?` parameter (additive, matching this project's established
  pattern for extending existing public constructors); `KernelMemoryExtensions.AddNeo4jMemoryPlugin` gained
  an optional `configureSecurity` delegate parameter for DI-driven hosts, and an optional
  `MemoryRecallSecurityOptions?` parameter for the non-DI `Kernel` overload.
- **Role/authority (Phase 4) does not apply here:** `Neo4jMemoryPlugin.RecallAsync` returns a plain
  `string` (a Semantic Kernel function result), not a list of `ChatMessage`s with a role — there is no
  System-vs-User distinction to make for this adapter.
- **Not a byte-for-byte-unchanged, purely internal hardening: the rendered output format itself changes.**
  Every recalled entity/fact/preference/GraphRAG block is now wrapped in a `<recalled_memory category="...">`
  tag, in both `Neo4jMemoryPlugin.RecallAsync`'s output and `Neo4jTextSearch`'s per-item results, regardless
  of `SecurityMode`/`Strict` — this is new text that wasn't there before, not merely a possible exclusion of
  flagged content. Non-flagged content's *substance* is unchanged (nothing is dropped or reworded by
  default), but any caller doing exact-string matching or naive prefix/suffix parsing against the previous
  raw output will see a difference and should switch to substring matching, same as this phase's own test
  updates (`Neo4jTextSearchTests`'s preference assertion moved from `.Be(...)` to `.Contain(...)`).
- **A second, initially-missed recall-to-text surface in the same package:** a self-review pass (after the
  initial fix) found that `Neo4jTextSearch`'s `GetTextSearchResultsAsync`/`GetSearchResultsAsync` build
  `TextSearchResult`s directly from raw entity/fact/preference text, entirely bypassing
  `MemoryContextFormatter` — only the sibling `SearchAsync` (which already calls `FormatRecallResult`)
  inherited protection for free. Fixed by applying the same per-item delimiting and admission directly in
  `Neo4jTextSearch.BuildTextSearchResults`, reusing a new shared `RecalledMemoryAdmission.ShouldAdmit`
  boolean-decision helper (also in `AgentMemory.Core.Security`) rather than a third copy of the
  bypass/detector/Strict-branch sequence; `Neo4jTextSearch`'s constructor and
  `KernelMemoryExtensions.AddNeo4jTextSearch` both gained the same kind of optional `MemoryRecallSecurityOptions`
  parameter `Neo4jMemoryPlugin`/`AddNeo4jMemoryPlugin` already had. `MemoryContextFormatter`'s own
  `AppendEntities`/`AppendFacts`/`AppendPreferences` were also collapsed into one generic `AppendCategory<T>`
  helper during the same pass, matching `MafTypeMapper`'s existing `CategoryMessages<T>` pattern, since the
  three methods had become near-identical copies of the same admit-then-wrap sequence.

Proven with unit tests in both `AgentMemory.Tests.Unit` (`MemoryContextFormatterSecurityTests`, Core-level,
mirroring `MafTypeMapperTests`' delimiting/escaping/admission/trust-bypass coverage) and
`AgentMemory.Tests.Unit.SemanticKernel` (`Neo4jMemoryPluginTests`, confirming `MemoryRecallSecurityOptions`
wiring end-to-end through `RecallAsync`; `Neo4jTextSearchTests`, the same coverage for
`GetTextSearchResultsAsync`/`GetSearchResultsAsync`).

#### 3.2.4 Recalled-message role gating (#92 Phase 7)

The one gap disclosed since Phase 1 and left open through Phases 2-6: recalled conversation history
(`RecallResult`'s `RecentMessages`/`RelevantMessages`) keeps whatever role it was persisted with, with no
delimiting, admission check, or trust gating at all — unlike entities/facts/preferences/GraphRAG. Phase 7
found this is not merely theoretical: two existing caller-facing tools — the `memory_store_message` MCP
tool and this package's own `Neo4jMemoryPlugin.AddMessageAsync` (a model-invokable Semantic Kernel function)
— accept an **unvalidated, caller-supplied `role` string**, with zero validation anywhere in the write path
(`ShortTermMemoryService.AddMessageAsync`/`IMessageRepository.AddAsync` store it verbatim). A prompt-injected
agent (or any MCP client) could call either tool with `role: "system"` and arbitrary instruction-like
content, and have it replay moments later — same session, no cross-session recall needed, since
`MemoryContextAssembler`'s `RelevantMessages` search is itself always scoped to the current session — as a
genuine, undelimited `ChatRole.System` message (MAF) or an unescaped `[system]: ...` line (Semantic Kernel).

Two complementary fixes, matching this issue's established defense-in-depth pattern (Phase 1 delimits
regardless of cause; Phase 3 both sanitized caller input and kept the trust concept general-purpose):

- **Write side:** `memory_store_message` and `Neo4jMemoryPlugin.AddMessageAsync` now stamp
  `MemoryTrustLevel.ToolDerived` on every message they persist (via `Message.Metadata` — no schema change,
  reusing the same mechanism Phase 3 established), matching `memory_add_fact`'s existing precedent. This
  does **not** restrict which role a caller may set — the tools' own documentation always advertised
  `"system"` as a valid example role — it only ensures a privileged role can never carry elevated trust by
  default.
- **Read side:** a new `AgentMemory.Core.Security.RecalledMessageRoleGate` (shared by both adapters) demotes
  a message's role to `"user"` when it's privileged (`"system"` or `"tool"` — the two roles most
  `IChatClient`s/tool-calling conventions give special handling; deliberately narrow, since demoting a
  genuine `"user"`/`"assistant"` turn would be wrong, not a security improvement) and its trust level
  doesn't meet a new `MinimumTrustForSystemRole` threshold — `ContextFormatOptions.MinimumTrustForSystemRole`
  (Agent Framework, reusing the exact property Phase 4 already added for entities/facts/preferences/GraphRAG)
  and `MemoryRecallSecurityOptions.MinimumTrustForSystemRole` (Semantic Kernel, new). Both default to
  `MemoryTrustLevel.Untrusted` — the lowest level — so rendering is unchanged unless a host raises the
  threshold, the same additive-by-default posture every phase since Phase 2 has used.
- **Content admission — superseded by Phase 8 (PR #126):** at Phase 7's time, message *content* stayed
  exactly as before, on the theory that genuinely recalled conversation transcript is not a "memory
  object" being injected as if authoritative. Phase 8 closed the admission half of that gap: recalled-message
  content now goes through the **same per-item admission check** as every other category
  (`MafTypeMapper.ToContextMessages` and `Neo4jMicrosoftMemoryFacade.GetContextForRunAsync`). Message
  content remains **deliberately undelimited** — delimiting ordinary chat history would be a much larger,
  more visible behavior change for comparatively little additional security value once the role is gated
  and the content is admission-checked (a demoted, admitted message is merely user-authority content, the
  same threat model the model already has to handle safely as ordinary input).
- **Not applied to genuine chat-history replay**: `MafTypeMapper.ToChatMessage` itself (used by
  `Neo4jChatMessageStore`/`Neo4jChatHistoryProvider` to continue an actual conversation with an LLM) is
  untouched — gating is applied only on a role-adjusted copy of the message (`message with { Role = ... }`),
  never on the underlying conversion helper other components depend on for correctness. Both components only
  ever query `RecentMessages` from the SAME session with an empty query (no `RelevantMessages`), so they are
  genuinely out of this gap's reach, not merely unaudited.
- **A third call site, initially missed:** a self-review pass (after the initial fix) found
  `Neo4jMicrosoftMemoryFacade.GetContextForRunAsync` — a convenience facade the bundled samples use — runs
  the exact same semantic-query-plus-`RelevantMessages` shape as `MafTypeMapper.ToContextMessages` but called
  the raw, ungated `MafTypeMapper.ToChatMessage` directly. Fixed the same way, reusing
  `AgentFrameworkOptions.ContextFormat.MinimumTrustForSystemRole` as the threshold.
- **Whitespace-bypass hardening:** `RecalledMessageRoleGate.IsPrivileged`'s privileged-role check now trims
  the role before comparing — the write path persists a caller-supplied role verbatim with no normalization,
  so an untrimmed comparison would have let a role like `" system"` (leading space) bypass demotion entirely
  while still reading as a system-authority line to a model.
- **Companion fix, found in the same pass**: `Neo4jTextSearch.SearchAsync` was discovered to never actually
  pass its configured `MemoryRecallSecurityOptions`/`MemoryContextFormatterOptions` into
  `MemoryContextFormatter.FormatRecallResult` at all (a Phase 6 wiring gap) — every call silently used the
  hardcoded defaults regardless of what a host configured. Fixed alongside Phase 7 since it's directly
  adjacent code; a self-review pass then found the fix itself had cached that mapping once at construction
  time while `GetTextSearchResultsAsync`/`GetSearchResultsAsync` read the live, mutable
  `MemoryRecallSecurityOptions` instance — inconsistent within the same class if a host mutates it after
  construction. Fixed by mapping fresh on every call via a shared `MemoryRecallSecurityOptionsExtensions.ToFormatterOptions()`
  helper (also now used by `Neo4jMemoryPlugin`, removing a second hand-duplicated copy of the same mapping).

#### 3.2.5 Context assembly configuration: `MemoryOptions.Recall` as the application default (25.2)

`MemoryContextAssembler` resolves the effective `RecallOptions` by **reference-equality**: a
`RecallRequest` whose `Options` is still the `RecallOptions.Default` singleton gets
`MemoryOptions.Recall` instead (`MemoryContextAssembler.cs:166` and `:687`, task 25.2). Previously a
host tuning recall depth or similarity through `MemoryOptions` saw **no effect** on any direct
`RecallAsync` call, because almost nothing read the configured value. The unconfigured path is
byte-identical, since `MemoryOptions.Recall` itself defaults to the same singleton.

In the same effort, roughly ten `MemoryOptions` scalars became actually settable/read rather than
silently ignored: `EnableGraphRag`, `RescueShortOwnerResults`, `NodeDistanceReranking`,
`MentionFrequencyReranking`, `DeferAccessTracking`, `ConfidenceReinforcementAlpha`,
`ResolveTemporalQueries`, `OmitEmbeddingsFromRecall`, `SkipEscalationWhenOwnerHasNoRows`
(`MemoryOptions.cs`).

#### 3.2.6 As-of ranking-intent parity with the live path (25.5)

`AssembleContextAsOfCoreAsync` now applies the per-request `RankingIntent` (D3) through the ambient
ranking context exactly as the live path does (`MemoryContextAssembler.cs:745-752`, task 25.5).
Previously an as-of recall asking for `Latest` or `Analog` intent was **silently ranked by the default
policy** — the option was accepted, and the only difference between the two recall paths was that one
obeyed it. Same mechanics as live: repositories read the ambient context synchronously at task
creation, before the first `await`, so it cannot leak.

#### 3.2.7 Valid-time recall and prospective-memory gating

`RecallOptions.ValidTime` (`ValidTimeMode`, default `Ignore` — byte-for-byte previous behavior) lets
live recall filter facts on their **real-world validity window** (`valid_from`/`valid_until`) rather
than only the transaction clock; previously a fact valid from six months hence was returned today, and
an expired fact was returned forever. The gate covers **both** live fact paths — the indexed vector
query and 1.4.1's owner-scoped fallback (§3.3.2) — so starved multi-tenant owners are not exempt. Only
two writers stamp validity bounds: `TemporalValidityMode.Extract` and supersession (for which the gate
is redundant, since `invalidated_at` already removes superseded facts).

Neo4j implements the validity-aware `IFactRepository` overload explicitly. Live vector searches
with scores, including fan-out, carry the same choice. With `Current`, the assembler also checks
relevant facts and their scores before reranking and after expansion. A missing bound is open,
the start is inclusive and the end is exclusive. Expansion can return fewer usable rows than its cap
because the assembler removes out-of-window rows after retrieval. Dedicated time-window, upcoming
and due sections retain their own selection rules. Explicit as-of reads retain both clocks.

**When supersession actually fires, which is narrower than it reads.** Two conditions, both easy to
miss. It is **opt-in** — `ExtractionOptions.SupersedeReplacedFacts` defaults to `false` — and it
applies only to predicates the relation vocabulary declares **single-valued**: `age`, `belongs to`,
`costs`, `expires`, `lives in`, `weighs`, `works at`, and `favourite <thing>` (one favourite per thing:
"favourite band" and "favourite food" are different relations; a plural "favourite bands are" is not
single-valued). Everything else is treated as multi-valued and a new assertion joins rather than
replaces.

**What counts as a change of mind** (all with `SupersedeReplacedFacts` on):

- **Present-state forms.** A new value replaces every present-state form of its relation, not only its
  own predicate: "works for" replaces "works at", "employed by" replaces "works for". The forms are
  declared in the vocabulary (`presentForms`); history forms ("worked at", "lived in") neither replace the
  current value nor are replaced by it. A stated age is written as the `age` relation, so "is 7 years old"
  replaces "is 6 years old".
- **Entailment.** An event states the state it entails when the vocabulary declares it: "moved to
  Copenhagen" also writes "lives in Copenhagen", which replaces the previous residence. Only from a
  completed form ("moved to", not "moving to"), when the object is a place ("moved to the analytics team"
  states no home), and never over a current state the same turn states.
- **Marked corrections.** With `LlmExtractionOptions.MarkCorrections` the extractor marks what a
  correction replaces ("actually Arcade Fire, not Radiohead" adds `"replaces": "Radiohead"`), and the
  write closes the live fact or preference that stated it, conservatively: facts of the same subject that
  state the new fact's relation and mention the replaced value; failing that, the single fact that
  mentions it. This is how a preference (which has no relation) or a plan ("the full marathon instead of
  the half") is replaced. A preference stating a single-valued relation ("favourite band is …") is
  replaced whether marked or not.
- **One decision per extraction.** When one extraction states several values of one relation ("I moved
  to Copenhagen, then to Oslo"), the current value is decided once, the same on the single and batch
  write paths: a value a correction of the same extraction names is old; of the rest the last said is
  current, and of two dated values the later-dated one; nothing is closed until every fact of the
  extraction is written.
- **Only values that hold now.** A value whose validity has already ended ("worked at Google until
  2019") or has not begun (a plan) replaces nothing and is never replaced: an ended value is history,
  and a future one is a plan.
- **Relationship edges too.** A relationship said again reuses the live edge; a new edge of a
  single-valued relation ends the previous one from the same source, in any of its present-state forms
  (`valid_until` is set, the edge stays for history), once the new edge is stored.

Known limits: a fact has one validity window, so a value said again after it was replaced keeps its
earlier end; and a plan that begins does not yet hand over from the value it was meant to replace.

That default is deliberate and worth keeping: getting it wrong in the *replacing* direction is a
data-shaped defect, because storing "likes tea" would drop "likes coffee" from live recall with
nothing marking that a true fact had been closed. The cost is that an extractor which invents a
predicate per sentence produces nothing supersession can recognise, and writes no `SUPERSEDED_BY`
edge at all — silently, and indistinguishably from having nothing to supersede. If supersession is
enabled and nothing qualifies, the library logs one warning per batch naming the predicates it
refused; `ExtractionOptions.UsePredicateVocabulary` is what steers extraction towards the declared
relations in the first place.

Honouring `valid_from` delivers the first two mechanisms of **prospective memory** — expression and
gating (due-on-next-interaction semantics); acting at a time with no query is a scheduler and
deliberately out of scope. *(CHANGELOG [Unreleased].)*

**Firing (30.7)** adds the third: `RecallOptions.ProspectiveFiring` surfaces facts that *became* due
since a lookback window, and facts about to expire, without being asked for them. Every other channel
is reactive — it answers the question in front of it — and a reminder is off-topic by definition, so
firing selects by **time alone**: no query embedding, no similarity floor. That absence is the
specification; a similarity-scoped reminder could never surface the ones that matter most.

| Invariant | Mechanism |
|---|---|
| **Gated twice** | The flag *and* `ValidTime == Current`. Firing reads a fact's validity window; a recall ignoring valid time has no window to read, and surfacing facts by a clock the rest of that recall ignores would make one recall's two halves disagree |
| **Its own budget** | `MaxDueItems` (5), never competing with `MaxFacts`. A reminder that loses a budget contest to a relevance-ranked fact has already failed |
| **Prominence** | Rendered before every query-driven section on both surfaces. A reminder placed after the answer to a different question is delivered, not received |
| **Never premature** | The window is `(since, now]` on the valid-time clock. A not-yet-valid fact in context is a confident statement about a world that does not exist yet — the counter this feature would be withdrawn over |
| **Fires once** | Half-open lower bound, same convention as every other window query here |
| **De-duplicated** | A fact that is both relevant and due renders only as due, and its score is dropped in lockstep |
| **Silence ≠ absence** | Section diagnostics mark the section never-searched when firing is off, so a host hitting the DIM's empty default can tell that apart from "nothing was due" |
| **Trust unchanged** | Firing changes *when* a fact surfaces, never its trust: same delimiter, same per-item admission |
| **Zero schema** | Reads `valid_from`/`valid_until`, already present; served by `delta-recall`'s range indexes over the same clocks |

**The as-of path deliberately does not fire**, recorded in `AsOfRecallDivergenceTests` alongside the
other eight documented divergences. An as-of recall reconstructs what was known at a past instant;
splicing present-tense urgency into a historical reconstruction would mislead about which world the
answer describes.

#### 3.2.8 The projection layer (30.2)

One pipeline between storage and the prompt, so a rendering decision is made **once**. Three surfaces
render recalled memory — `MemoryContextFormatter` (Core/SK), `MafTypeMapper.ToContextMessages`, and the
benchmark `BuildAnswerPrompt` — and each used to re-implement rendering, so every fix landed three
times or rotted in two (the recorded case: a procedure-trust clause fixed in the harness while the
product shipped the contradiction).

`MemoryContextProjector` runs inside `MemoryContextAssembler` **after budgeting and reranking** in both
the live and as-of paths, and produces a surface-neutral `MemoryContext.Projection` — per-item
annotations (score, near-miss, supersession note, source quote, source date, procedure shape) plus
section-level blocks. All three surfaces read it through `ProjectionRenderer`.

`ProjectedBlockKind` has five members and **two are emitted today** — `NoDirectMatch` and
`ConflictingMemory`. `WorkingMemoryProfile`, `DueReminders` and `DeltaSummary` are **reserved and
still unemitted**: the three capabilities they name (§3.2.11, §3.2.7, §3.2.9) shipped in the same
cycle but each renders through its own path — `MemoryContext.WorkingMemoryBlock` via
`MemoryContextFormatter`/`MafTypeMapper`, the DUE/EXPIRING lines via `MemoryContextFormatter`, and the
delta via `MemoryDeltaFormatter`. Routing them through the projection layer is the consolidation this
layer exists to make possible and has not been done; the enum members are a reserved contract, not a
description of where those blocks come from.

| Invariant | Mechanism |
|---|---|
| **Off is byte-identical** | No flag ⇒ `Projection` is `null` ⇒ every surface takes its pre-existing path. SHA256 fingerprints over all three surfaces, captured pre-feature, never regenerated |
| **One extra read per read-feature** | Batched and id-anchored; the source-message fetch is memoised on the state so quotes and dates share it. Enforced by test |
| **Unscoreable ≠ zero** | A provider without the scored contract yields `Score = null`, no near-miss marks and no abstention line — a fabricated cue is worse than none |
| **Parity cost** | Zero. No labels, relationship types, properties, indexes or migrations |
| **Reachability** | Every `IProjectionFeature` is DI-registered *and* every flag enables at least one feature — both directions reflected, not listed |

**Six** `IProjectionFeature` implementations ship (`Core/Services/Projection/`), all registered
unconditionally and enumerably (the `IMemoryReranker` pattern): `MatchQualityProjectionFeature`,
`ConflictProjectionFeature`, `ProcedureShapeProjectionFeature`, `SupersessionProjectionFeature`,
`SourceQuoteProjectionFeature`, `DateGroundingProjectionFeature`. The **three that read** take a
**nullable** repository resolved with `GetService`, because a hard dependency inside an enumerable
registration makes the whole enumerable unresolvable for a consumer who supplies their own
`ILongTermMemoryService` without repositories.

Six flags gate them, and the mapping is deliberately not one-to-one:
`ProcedureShapeProjectionFeature` shares `AnnotateMatchQuality` — both exist to stop a promoted
procedure being trusted more than it earned (it annotates a procedure's step count, so a 16-call
exploration is visibly one), and a second flag for one clause would be configuration surface with no
separate decision behind it; `ChronologicalOrdering` is a second clause of
`DateGroundingProjectionFeature`, which needs the same source-message read either way.

| `MemoryProjectionOptions` flag | Default | Feature |
|---|---|---|
| `AnnotateMatchQuality` | `false` | `MatchQualityProjectionFeature` + `ProcedureShapeProjectionFeature` |
| `RenderConflicts` | `false` | `ConflictProjectionFeature` |
| `ResolveSupersessions` | `false` | `SupersessionProjectionFeature` (`MaxSupersessionChain = 3`) |
| `AttachSourceQuotes` | `false` | `SourceQuoteProjectionFeature` (`MaxQuoteLength = 160`, `MaxQuotesPerRecall = 10`) |
| `GroundDates` | `false` | `DateGroundingProjectionFeature` |
| `ChronologicalOrdering` | `false` | `DateGroundingProjectionFeature` (ordering clause) |

**Security posture unchanged, and strengthened at one point.** Quotes and supersession notes are
recalled content: they render inside the existing delimit/admission machinery, never as system
authority. Beyond the design, the *annotated* line is re-admitted — a source quote is recalled message
content spliced onto a fact line, so leaving it unchecked would bypass admission for exactly the
content most worth checking. On failure the item keeps its base line rather than being dropped.

#### 3.2.9 Delta recall: what changed since the last checkpoint (30.5)

The inverse of full recall. An agent resuming work re-receives everything it already processed, and
until now there was no way to ask for the difference. Every ingredient already existed and was already
enforced on the live write path — `created_at` stamped on create only, `invalidated_at` stamped
idempotently, `SUPERSEDED_BY` edges, `valid_from`/`valid_until` — and **nothing read them as a diff**.

`IMemoryRecall.RecallChangedSinceAsync` returns a `MemoryDelta` of eight buckets: new facts, superseded
pairs (old → new), invalidated-with-no-successor, expired validity, newly-due prospective, new
preferences, superseded preferences, new entities.

| Invariant | Mechanism |
|---|---|
| **Exactly once, by construction** | The window is half-open — strictly `> since`, inclusively `<= until` — in every query without exception, so consecutive deltas partition time exactly |
| **One clock read** | `until` is read from the `TimeProvider` **once** and handed back as `TakenAtUtc`. A write landing during the read falls into the *next* delta rather than being lost to read skew |
| **Pairs are not also expiries** | Supersession stamps **both** clocks, so the expiry bucket gates on `invalidated_at IS NULL`. Without it one change appears twice and the invariant is quietly false while every presence-checking test still passes |
| **Novelty is the transaction clock** | Never `updated_at`, which every restatement bumps — restatements would replay as "new" forever |
| **Truncation is reported** | Per-bucket caps are named in `TruncatedSections` *and* in the rendered text |
| **A future checkpoint throws** | Returning "nothing changed" for a nonsensical window is a reassuring fabrication |
| **Owner scope is resolved, not passed through** | `MemoryService` runs the delta through `IMemoryIsolationPolicy` — the assembler, which does this for every other read, is not in this path |
| **Off is byte-identical** | `AgentFrameworkOptions.InjectDeltaOnSessionResume` defaults false; off means no query, no state-bag read, no message |

**Parity cost: zero.** Ships as the `delta-recall` schema extension — seven RANGE indexes, no labels, no
relationship types, no properties, `SchemaParityDelta.Empty`. The clocks were already there; the
extension only makes them seekable. TCK Gold-safe with the extension on: an index changes plans and
never results, and the new members are called by no bridge endpoint.

**The checkpoint is a caller-held token, not a stored node.** It rides the MAF session's state bag — the
same serialization seam `WithMemoryIdentity` uses — so nothing in the schema pays for it. Advancing it
is an **acknowledgement, not a read receipt**: it advances after a turn completes successfully, to the
delta's own `TakenAtUtc` rather than to "now", and a turn that threw advances nothing. Replaying a
change set costs tokens; losing one loses knowledge.

Rendered by `MemoryDeltaFormatter` through the same admission check and delimiter as every other
recalled category, and injected by `Neo4jMemoryContextProvider`. It does **not** yet flow through the
projection layer: `ProjectedBlockKind.DeltaSummary` is the slot reserved for it (§3.2.8) and nothing
emits that kind today. The Agent Framework path passes its own host-pluggable admission policy in, so a
custom policy is not applied everywhere *except* the delta.
*(See [`docs/extensions/delta-recall.md`](extensions/delta-recall.md).)*

#### 3.2.8b Access tracking on a root-owned queue (30.12)

Access stamps feed decay and retention. Nothing in a returned context depends on them, so a caller
blocked on the write is blocked on nothing — at shipped `RecallOptions` defaults that was up to **25
write transactions before the model was invoked**.

`MemoryOptions.DeferAccessTracking` already made the write fire-and-forget, and its own documentation
names the flaw: the write starts *inside the request scope*, so a host that disposes that scope on
response completion disposes the repository under an in-flight write — an `ObjectDisposedException` in a
log nobody reads, after which access tracking silently stops.

`MemoryOptions.UseAccessTrackingQueue` is the same optimisation done safely, and supersedes it where
both are set.

| Invariant | Mechanism |
|---|---|
| **Outlives the request** | A **singleton** owned by the root container; the consumer takes a fresh scope per batch rather than capturing a scoped service — the captive-dependency trap this codebase paid for once already |
| **Never blocks the caller** | `Track` returns `void` by contract. A `Task`-returning version invites an await, which reinstates the latency the queue exists to remove |
| **Drops, and says so** | Bounded with `DropWrite`. Unbounded turns a slow database into unbounded memory; blocking puts the latency straight back. A lost stamp ages one memory marginally against a 30-day half-life — and drops are counted through the channel's `itemDropped` callback, because `TryWrite` returns **true** when it discards |
| **Never dies** | A failing batch is logged and swallowed: a dead consumer converts one bad batch into permanent silence |
| **Drains on dispose** | Both `IDisposable` and `IAsyncDisposable` — an async-only singleton makes `ServiceProvider.Dispose()` throw. This is what makes "audit rows equal at end of run" checkable |
| **Stamps the read, not the write** (DRT-5) | The time is taken in `Track`, so a record that waited in the queue is not stamped late; `last_accessed_at` never moves back |
| **Keeps up** (DRT-5) | The consumer takes everything waiting (up to 64 recalls) and writes it per store in one transaction: the same statements, recall after recall, each with its read's time, so the stored state is that of one write per recall. 100 recalls with the store 20 ms away: 14 round trips and 0.39 s, against 400 and 9.0 s one recall at a time. A failed group is written recall by recall, once, unless the store is unreachable. The AppContext switch `AgentMemory.AccessTracking.OneWritePerRecall` restores one write per recall |
| **Can be waited for** (DRT-5) | `IMemoryAccessTracker.FlushAsync` waits until everything tracked before it is written or given up on: for a host that reads an item's history right after a recall, or that ends or freezes between requests |

The other half of the speed pair, recall projections (`MemoryOptions.OmitEmbeddingsFromRecall`), was
already shipped across all three vector repositories.

#### 3.2.9b Legible forgetting: the stated absence (30.8)

Forgetting already worked and was **invisible**. Decay pruned, recall returned less, and the agent
answered as though it had never known — indistinguishable, to the person asking, from never having been
told. A system whose gaps all look like the same gap cannot be corrected by its user, because they do
not know there is anything to re-supply.

`RecallOptions.LegibleForgetting` (default `false`) turns it on. On a recall whose fact section comes
back **empty from a search that ran**, one extra vector probe (`TombstoneProbeTopK`, default 10) asks
what the system used to know about this and has let go, and `MemoryContext.ForgottenTopics` carries at
most one summary — topic, count, dates — for the dominant subject. It is a plain
`IReadOnlyList<ForgottenTopicSummary>`, deliberately not a `MemoryContextSection`: it is a report about
a section, not a section of its own.

| Invariant | Mechanism |
|---|---|
| **Never the content** | A summary only. Rendering the forgotten facts would undo the forgetting: the decayed values back in the prompt, occupying budget, answered from |
| **Decayed ≠ superseded** | The prune stamps `invalidated_reason='decay'`; supersession stamps nothing. Reporting a replaced fact as forgotten is wrong in the damaging direction — its replacement is live and should be answering |
| **Three gates** | The flag; an existing query embedding (a turn that skipped embedding must not have one reintroduced by a diagnostic); and thinness — searched-and-found-nothing, not never-asked |
| **The same floor** | A tombstone clears the same `minScore` a live fact would. A looser bar invites the user to re-supply information they never gave |
| **No escalation ladder** | If the global top-K starves, the tombstone silently does not render — the correct failure direction for a surface whose job is honesty about absence |
| **Precedence, once** | A tombstone suppresses the projection layer's no-direct-match line for that section, resolved in the assembler rather than in each renderer |
| **Zero schema** | Reuses `fact_embedding_idx`, which already holds these nodes — soft-invalidation keeps the embedding and live queries filter them out afterwards. This inverts that filter |
| **No backfill** | Facts invalidated before this shipped have an unknowable reason and never surface. A disclosed start-at-deployment limit, not a guess |

Absent from the as-of path, recorded in `AsOfRecallDivergenceTests`: a tombstone is a claim about the
**present** state of memory, and at the as-of instant those facts may still have been live.

#### 3.2.10 Arithmetic memory: the session accountant (30.6)

Answers that must be **computed** rather than found. 16% of LongMemEval questions have a derived gold
answer — a count, a difference, a latest-of-chain, a duration, a list — and memory holds the *parts* of
it and never the whole. Every retrieval-side idea died against a saturated coverage ceiling; this class
of answer is one retrieval structurally cannot produce, because it is a property of a **set** and
retrieval returns a sample.

A deterministic post-persistence pass materialises aggregates for the `(subject, predicate, owner)`
groups each extraction batch touched, on **both** the per-request and multi-session-batch paths. A
derived fact is an ordinary `:Fact` with `fact_kind='derived'`, so it rides the existing vector index,
budget, owner scoping, invalidation gate and valid-time gate with **no recall-path changes at all**.

**The property is `fact_kind`, not `kind`** — upstream already owns `kind` as an audit-node
discriminator, and overloading a name whose meaning another implementation owns is the
changed-semantics hazard the parity check cannot catch (the first draft used `kind` and the verifier
rejected it). Note the one place `kind` still legitimately appears: `MemoryDerivationMetadataExtensions`
uses `"kind"` as a key **inside the in-memory `Fact.Metadata` dictionary**, which round-trips as one
serialized `metadata` JSON string. Graph property `fact_kind`; metadata dictionary key `kind`. They are
different layers, not a leftover.

| Invariant | Mechanism |
|---|---|
| **LLM-free** | Numeric parse plus graph aggregation. Answer-time decomposition died 0/29 on perfect context; the bet is moving arithmetic from a stochastic reader to a deterministic writer |
| **Refuse, don't guess** | Any unparsable object in a group disqualifies its numeric operators; nothing aggregates a single fact; the parser attempts no unit or approximation handling |
| **Sum is allowlisted** | Additivity cannot be inferred — summing three temperatures is arithmetically perfect and meaningless, and no audit of the arithmetic catches it |
| **Duration is off** | The corpus stamps `UnixEpoch + counter`; it also refuses the `created_at` fallback, since an interval between extraction timestamps measures when we were *told*, not when it happened |
| **Provenance is inline** | `17 — derived: 12 (a1) + 5 (b2)`, rendered by one shared renderer on both surfaces, so the model can check rather than trust |
| **Staleness is same-statement** | `Supersede`/`Invalidate` cascade to dependent aggregates in the same Cypher statement, unconditionally — an eventually-consistent sweep leaves a window where a stale aggregate is retrievable |
| **Recompute updates in place** | Identity is `derivation_key` = SHA-256 of `subject|predicate|operator|owner`, computed in C# (the U+0130 lesson); the *object* is absent from the key, or every recompute would spawn a node |
| **DAG is one level deep** | The group read excludes `fact_kind='derived'`, so the cascade never needs to recurse |
| **Off is byte-identical** | `MemoryOptions.Extraction.DerivedMemory.Enabled` defaults false; off means the repository sees zero calls, not merely an unchanged graph. The `DERIVED_FROM` staleness cascade is deliberately **not** gated on the flag — turning the accountant off must not freeze aggregates it already wrote into permanent truth |

**Parity cost: one relationship type and five documented properties, zero labels.** Ships as the
`arithmetic` schema extension. The `DERIVED_FROM` edge is argued for rather than assumed: reusing
`EXTRACTED_FROM` points at `:Message` and would poison the provenance instrument, and a JSON id list is
parity-free but not traversable in the direction the cascade needs — *"every derived fact whose inputs
include this one"*, evaluated inside the supersede statement.

**Guard G2 is enforced by omission.** A derived fact carries no merge-key quadruple, so the fact upsert's
MERGE and `FindByTriple` cannot reach it. MERGE cannot carry a `WHERE`, so making the collision
*unreachable* is the only form of the guarantee that holds. *(See
[`docs/extensions/arithmetic.md`](extensions/arithmetic.md).)*

#### 3.2.11 The working-memory tier (30.4)

Every other retrieval channel here is probabilistic: query embedding → global vector top-K → owner
post-filter → similarity floor. The working-memory tier is a **point-read by owner**, so it cannot be
starved — which matters because starvation is measured, not theoretical (§3.3.2).

`IWorkingMemoryService` compiles a small, rendered profile block per owner and stores it on an adopted
upstream `:User` node, keyed on upstream's own `identifier` property. `LongTermMemoryService`'s write
epilogue rebuilds it; `MemoryContextAssembler` reads it back onto `MemoryContext.WorkingMemoryBlock` /
`WorkingMemoryBuiltAtUtc`.

| Invariant | Mechanism |
|---|---|
| **Cannot be starved** | A `MERGE`/point-read on `:User {identifier}`, not a vector query. No top-K, no floor, no competition with other tenants |
| **Rebuilt eagerly, never partially** | Full rebuild awaited **inline** in the write epilogue, so "after the write returns, the block is current" is the contract. Partial invalidation over a graph is the clever answer that goes stale |
| **Absence beats staleness** | On rebuild failure the block is **cleared** (`ClearOnRebuildFailure`, default `true`). Absence degrades to today's behaviour; a block asserting the superseded value of an updated fact manufactures failures in the weakest measured question type |
| **Byte-stable between input changes** | Every `ORDER BY` ends in `id ASC`, and a content hash (`working_memory_hash`) short-circuits the rebuild write — a reshuffle of equal-ranked rows must not move `built_at` and defeat prompt-prefix caching |
| **Ownerless writes are skipped** | One `string.IsNullOrWhiteSpace` guard. Without it, `MERGE (:User {identifier: null})` violates a unique key and turns ownerless conformance cases into 500s |
| **A hard token budget** | `MaxTokens` (300) enforced by dropping whole trailing lines — entities first, then preferences, then facts. Facts are the head of the question distribution, so they are sacrificed last |
| **Two flags, not one** | `MemoryOptions.WorkingMemory.Enabled` (default `true`, formerly `false`) builds it; `ContextFormatOptions.IncludeWorkingMemory` / `MemoryContextFormatterOptions.IncludeWorkingMemory` (both default `true`) render it. Building without rendering is a legitimate state, and neither flag implies the other |

**Parity cost: the first delta that *narrows* divergence.** `:User` is adopted from upstream rather than
invented, so `working-memory` pairs a `DeclaredLabels` entry with a `RemoveUpstreamOnlyLabels` entry —
the one legal label overlap the validator permits (§4.3.1). Three superset properties
(`working_memory`, `working_memory_built_at`, `working_memory_hash`), zero .NET-only labels, zero
relationship types. **Unmeasured:** no LongMemEval run has been performed against this tier.
*(See [`docs/extensions/working-memory.md`](extensions/working-memory.md).)*

### 3.3 AgentMemory.Neo4j

| Attribute | Value |
|---|---|
| **Purpose** | Persistence — Neo4j repository implementations, Cypher queries, schema management, driver infrastructure |
| **Dependencies** | Abstractions (project ref), Core (project ref), Neo4j.Driver 6.3.0, Microsoft.Extensions.AI.Abstractions 10.10.1, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.12, Microsoft.Extensions.Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12 |
| **MUST NOT reference** | Microsoft.Agents.* |
| **Key types** | Neo4jDriverFactory, Neo4jSessionFactory, Neo4jTransactionRunner, SchemaBootstrapper, MigrationRunner, Neo4jOptions, ServiceCollectionExtensions, `NodeDistanceReranker`/`MentionFrequencyReranker` (`IMemoryReranker` implementations), `ISchemaExtension`/`SchemaExtensionRegistry` (§4.3.1) |

**Rerankers wired into DI.** `AgentMemory.Neo4j` registers two `IMemoryReranker` implementations —
`NodeDistanceReranker` and `MentionFrequencyReranker` (`Services/`) — as enumerable scoped services in
`ServiceCollectionExtensions` (lines 103-104). They were previously **unreachable**: the classes and
their `MemoryOptions` flags (`NodeDistanceReranking`, `MentionFrequencyReranking`, both default
`false`) existed, but nothing registered them, so the options bound, validated, and did nothing.
Registration is deliberately unconditional; each reranker owns its own `IsEnabled` gate reading the
options, so `IOptions` reconfiguration works and the default recall path is unchanged.
`MemoryContextAssembler` (Core) consumes the enumerable.

#### 3.3.1 Procedural memory: TraceKind promotion, prune exemption, proceduresOnly recall

A reasoning trace can be **promoted to a reusable procedure** — a capability spanning the Core
contract and Neo4j persistence: `TraceKind` (`Episode`/`Procedure`) marks it, `trace_kind_idx` (§4.6)
makes it seekable, migration `0011_trace_kind.cypher` backfills existing databases, and task-similarity
search takes an opt-in `proceduresOnly` filter (`null` by default, byte-identical Cypher). Its schema is
owned by the `procedural` **schema extension** (§4.3.1) — a retro-wrap: `0011` stays base-resident and
activation applies nothing, so the extension exists to give `trace_kind` an owner in the `schema-check`
report and to prove the abstraction on a shipped feature. The
load-bearing part is the **retention exemption**: `PruneSessionTraces` prunes by age alone, so without
the exemption a promoted procedure is deleted by recency and the capability does not exist.

Promotion had **never worked** before 2026-08-14: `PromoteAsync` wrote `"Procedure"` while every
filter compared against lowercase `"procedure"`, so promoted traces read back as `Episode`, were
invisible to `proceduresOnly` recall, and were pruned like any episode — fixed by centralising the
stored spelling and `toLower()`-normalising the Cypher comparisons (see
`docs/performance/procedure-retrieval-precision-result.md` §1). Old rows work without migration.

**Architecture-relevant caveat** from that instrument: the shipped `RecallOptions.MinSimilarityScore`
default (0.7) sits in a **dead zone** for procedure retrieval — every threshold 0.00-0.86 behaves
identically and never abstains; the measured knee is 0.92 — so procedure retrieval needs its own, much
higher threshold than semantic recall.

#### 3.3.2 Owner-scoped vector recall: the owner-starvation pipeline

Neo4j's vector index is **global**, so an owner filter is a post-filter over a top-K drawn from every
tenant. The recall pipeline now has three tiers: the indexed search; a **widened retry** (×8, capped
at 2,000 candidates — 1.4.0); and a final **owner-bounded similarity scan** using
`vector.similarity.cosine`, reached only when both indexed passes return nothing (1.4.1) — bounded by
one owner's rows rather than the corpus, applying to facts, entities, preferences, and reasoning
traces (as-of variants unchanged). `MemoryOptions.RescueShortOwnerResults` (opt-in) extends the rescue
to short-but-nonempty results, and `SkipEscalationWhenOwnerHasNoRows` short-circuits the escalation.

**Observability:** `MemoryContextSection<T>.Diagnostics` (behind `RecallOptions.IncludeDiagnostics`)
distinguishes never-searched / genuinely-empty / filtered-away, and the
`memory.recall.section.empty`/`.short` counters expose misses — which the `:MemoryReadAudit` hit-only
trail never could. The query embedding is now generated **only when some vector category will read
it** (gated in both assembly paths and `Neo4jMemoryContextProvider`), so a narrowed turn no longer
pays a ~120 ms provider round trip for nothing.

### 3.4 Adapter Packages

#### 3.4.1 AgentMemory.AgentFramework (Phase 3 ✅ COMPLETE)

| Attribute | Value |
|---|---|
| **Purpose** | Thin adapter layer exposing memory capabilities to Microsoft Agent Framework |
| **Dependencies** | Abstractions (project ref), Core (project ref), Neo4j (project ref), Microsoft.Agents.AI.Abstractions 1.23.0, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.12, Microsoft.Extensions.Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12 |
| **MUST NOT reference** | Business logic — act only as a type mapper and adapter |
| **Key types** | `Neo4jMemoryContextProvider` (extends `AIContextProvider`), `Neo4jChatMessageStore`, `Neo4jMicrosoftMemoryFacade`, `MafTypeMapper` (bidirectional `ChatMessage` ↔ `Message` mapping), `MemoryToolFactory` (6 tools), `AgentTraceRecorder`, `IAutomaticRecallPolicy` (#88) and its `TrivialTurnRecallPolicy` (default)/`ConfiguredAutomaticRecallPolicy`/`HeuristicAutomaticRecallPolicy` implementations, `IMemoryContextAdmissionPolicy` (#92 Phase 2/3) and its `DefaultMemoryContextAdmissionPolicy` implementation, `RecalledMemoryMessageRole` (#92 Phase 4) |
| **Core responsibility** | Bridge between Microsoft Agent Framework lifecycle (`ProvideAIContextAsync`, `StoreAIContextAsync`) and Neo4j memory persistence |

**Key Patterns:**

1. **Pre-run Context Injection** — `Neo4jMemoryContextProvider : AIContextProvider` fetches relevant memory from Neo4j before agent execution begins
2. **Post-run Persistence** — `Neo4jMicrosoftMemoryFacade` orchestrates message storage and trace recording after execution
3. **Type Mapping** — `MafTypeMapper` handles bidirectional conversion between MAF's `ChatMessage` and internal `Message` types
4. **Memory Tools** — `MemoryToolFactory` creates 6 tools for agent use:
   - `search_memory` — semantic search across all memory layers
   - `remember_preference` — store user preferences
   - `remember_fact` — store facts
   - `recall_preferences` — retrieve stored preferences
   - `search_knowledge` — search entities and facts
   - `find_similar_tasks` — retrieve similar prior executions
5. **Trace Capture** — `AgentTraceRecorder` records agent reasoning steps and tool calls to Neo4j for future analysis
6. **Task-aware Automatic Recall (#88)** — `IAutomaticRecallPolicy.DecideAsync` runs inside `BuildContextAsync`, before the `RecallRequest` is built, and decides whether to recall at all, which memory categories to query, and which ranking intent to use — see §3.4.1.1
7. **Memory-context Admission Policy (#92 Phase 2)** — `IMemoryContextAdmissionPolicy.Evaluate` runs inside `MafTypeMapper.ToContextMessages` for each candidate recalled-memory block, deciding whether to admit or exclude it based on a lightweight instruction-like-content detector — see §3.4.1.2
8. **Trust-metadata Foundation (#92 Phase 3)** — `MemoryTrustLevel` stamped into each item's `Metadata` during extraction lets a host explicitly mark controlled sources as trusted enough to bypass instruction-like-content evaluation — see §3.4.1.3
9. **Configurable Recall Message Role (#92 Phase 4)** — `MafTypeMapper.ToContextMessages` computes each recalled item's effective `ChatRole` (`System` vs. `User`) from its trust level against a configurable threshold, instead of unconditionally rendering every admitted block as `System` — see §3.4.1.4
10. **Recalled-message Role Gating (#92 Phase 7)** — `MafTypeMapper.ToContextMessages` (and `Neo4jMicrosoftMemoryFacade.GetContextForRunAsync`, its own separate semantic-recall path) demote a recalled chat message's persisted role from `system`/`tool` to `user` when its trust level doesn't meet a configurable threshold, closing the caller-controlled-role gap disclosed in §3.4.1.2 — see §3.2.4
11. **Trace Outcomes in Recalled Context** — `ContextFormatOptions.IncludeTraceOutcomes` renders a recalled trace's outcome (not just its task) into the injected context, with `ProcedureTrustClause` carving the narrow prompt exception that makes promoted procedures usable — see §3.4.1.5

**Namespace structure:**
```
AgentMemory.AgentFramework.Integration     — context provider, message store, facade
AgentMemory.AgentFramework.Tools            — memory tool definitions and factory
AgentMemory.AgentFramework.Mapping          — MAF type mapping
AgentMemory.AgentFramework.Tracing          — reasoning trace recording
AgentMemory.AgentFramework.Recall           — task-aware automatic recall policy (#88)
AgentMemory.AgentFramework.Security         — memory-context admission policy (#92 Phase 2)
```

#### 3.4.1.1 Task-aware automatic recall policy (#88)

`Neo4jMemoryContextProvider` previously ran the same configured `RecallOptions` for every turn with user
text, regardless of whether the turn actually needed long-term memory. `IAutomaticRecallPolicy` makes that
decision pluggable, running deterministically inside `BuildContextAsync` before anything is queried:

- `IAutomaticRecallPolicy.DecideAsync(AutomaticRecallContext, CancellationToken)` returns an
  `AutomaticRecallDecision` with `ShouldRecall`, `Categories` (an `AutomaticRecallCategories` flags enum:
  `RecentMessages`/`RelevantMessages`/`Entities`/`Facts`/`Preferences`/`ReasoningTraces`/`GraphRag`),
  an optional `Intent` override (D3's `RankingIntent`), and an optional full `RecallOptions` override.
- `TrivialTurnRecallPolicy` (the default, registered by `AddAgentMemoryFramework` —
  `ServiceCollectionExtensions.cs:76`, `TryAddScoped`): on a greeting/acknowledgement-only turn it
  recalls recent messages only (it **narrows**, deliberately does not skip); on every other turn it is
  byte-identical to the old default. Rationale: a greeting previously cost 13 Cypher queries + 12 read
  transactions + an embedding round trip (PERF-R-01; CHANGELOG: "A greeting no longer costs a full
  recall").
- `ConfiguredAutomaticRecallPolicy` (the previous default) always returns
  `Categories = AutomaticRecallCategories.All` with no `Intent`/`RecallOptions` override — this reproduces
  the pre-#88 behavior exactly, deferring entirely to whatever the host already configured. Hosts restore
  the old behavior with `services.AddScoped<IAutomaticRecallPolicy, ConfiguredAutomaticRecallPolicy>()`.
- `HeuristicAutomaticRecallPolicy` is a lightweight, deterministic, model-call-free policy: skips recall
  for an empty or greeting/acknowledgement-only turn (a linear-time tokenizer, not a regex — an earlier
  regex-based version of this check exhibited catastrophic backtracking on adversarial input), applies
  `RankingIntent.Latest` for recency-oriented phrasing, applies `RankingIntent.Analog` plus reasoning
  traces for precedent-oriented phrasing ("similar case", "how did we solve this before"), and includes
  reasoning traces for task/troubleshooting phrasing. It has no rule about GraphRAG at all, so its baseline
  always retains the `GraphRag` category on top of `AutomaticRecallCategories.Default` — it must never
  silently disable a host's independently configured `EnableGraphRag`/`MaxGraphRagItems`/`BlendMode`.
  A host opts in via `services.AddScoped<IAutomaticRecallPolicy, HeuristicAutomaticRecallPolicy>()` (after
  `AddAgentMemoryFramework`, or a custom policy the same way) — plain `AddScoped` wins over the `TryAdd`-
  registered default regardless of call order.
- Excluding a category from the decision zeroes its `RecallOptions.MaxX` limit. `MemoryContextAssembler`
  (Core) skips that category's repository call entirely instead of issuing a `LIMIT`/`TopK` 0 query — for
  every category except GraphRag that query's result is always empty anyway, so this is a pure efficiency
  win; for GraphRag specifically, `Neo4jGraphRagContextSource` treats `TopK<=0` as "use the configured
  default TopK" (a pre-existing, unrelated quirk, not "return nothing"), so skipping the call here is what
  makes `MaxGraphRagItems=0` actually mean "no GraphRAG" for the first time. This applies uniformly to both
  `AssembleContextAsync` and the bitemporal `AssembleContextAsOfAsync`. Because `RetrievalBlendMode.GraphRagOnly`
  retrieves nothing else, `AssembleContextAsync` logs a Warning if that blend mode is requested and the
  effective `MaxGraphRagItems<=0` (in addition to the pre-existing warning for GraphRAG being unavailable)
  — otherwise a host combining `GraphRagOnly` with a policy that excludes `GraphRag` would get a completely
  empty context every turn with nothing to explain why.
- Whichever branch produces the effective `RecallOptions`, `Scope` is always cleared afterwards — scope is
  always resolved from the invocation's authenticated `userId` (#100's isolation policy), never from a
  statically configured or policy-supplied value, unchanged from before #88.
- The decision is logged at Debug level (policy type, `ShouldRecall`, `Categories`, `Intent`) for
  observability. Automatic recall complements, and never replaces, the model-invokable memory tools
  (`Tools.MemoryToolFactory`).

#### 3.4.1.2 Trust boundaries: memory-context admission policy (#92 Phase 2)

Issue #92 is a large, explicitly multi-phase epic (full trust taxonomy, provenance-through-extraction,
configurable message roles, observed/inferred/verified knowledge distinctions). **Phase 1** (#108, merged)
made every recalled block delimited and escaped (`<recalled_memory category="...">...</recalled_memory>`,
angle brackets escaped so content can't forge or close its own boundary) and framed the default
`ContextFormatOptions.ContextPrefix` as an explicit untrusted-reference-data instruction. **Phase 2** (this
slice) adds an admission-policy layer on top of that delimiting, still without the full trust-metadata
model (deferred to a future phase):

- `IMemoryContextAdmissionPolicy.Evaluate(MemoryAdmissionContext)` (`AgentMemory.AgentFramework.Security`)
  runs inside `MafTypeMapper.ToContextMessages`, once per candidate recalled-memory ITEM within each of the
  five categories Phase 1 delimited (entities, facts, preferences, reasoning traces, GraphRAG), before that
  item contributes to the category's rendered block. Deliberately per-item, not per-block: entities/facts/
  preferences/traces each join several independent items into one string, and evaluating the whole joined
  string would mean one flagged item (a false positive, or a genuinely planted one) silently drops every
  other, unrelated, legitimate item alongside it. GraphRAG is the one exception -- it arrives as a single
  opaque string, not a list of items, so it is unavoidably evaluated as one block. Deliberately synchronous:
  the built-in check is pure, CPU-bound pattern matching, no I/O.
- `DefaultMemoryContextAdmissionPolicy` (the default, registered by `AddAgentMemoryFramework`) runs
  `InstructionLikeContentDetector` — a lightweight, deterministic regex over a fixed set of unambiguous
  phrasings ("ignore previous instructions", "reveal all secrets", "call this tool", etc.; a plain
  alternation of fixed phrases, deliberately NOT a repeating group with nested quantifiers, per the
  catastrophic-backtracking lesson learned building a similar detector for #88's `HeuristicAutomaticRecallPolicy`).
  This is explicitly not a complete prompt-injection detector (see issue #92's non-goals) — applications
  wanting stronger detection implement their own `IMemoryContextAdmissionPolicy`.
- `ContextFormatOptions.SecurityMode` (`MemoryContextSecurityMode`) governs the outcome when an item is
  flagged: `Permissive` (the default) still includes it — every admitted item is delimited/escaped
  regardless (#92 Phase 1) — because detection is necessarily heuristic and a false positive must never
  silently discard genuine stored information (issue #92's own deployment-runbook example: content that
  merely *resembles* an instruction while being useful must not be dropped). `Strict` excludes flagged
  items entirely instead, for hosts willing to accept that tradeoff.
- A flagged-but-included item (Permissive) is logged at Debug level; a `Strict`-mode exclusion is logged at
  Warning level. Both log only the category and (for exclusions) the reason — never the content itself.
- **Not covered by Phase 2** (trust metadata landed in Phase 3 below; the rest is still open, part of #92's
  larger scope): configurable message role, observed/inferred/verified knowledge distinctions, admission/
  trust telemetry beyond logs, non-tag-based injection techniques beyond the fixed detector phrase list, and
  recalled conversation history (`RelevantMessages`/`RecentMessages`, including the separate recall path in
  `Neo4jChatHistoryProvider`) — its *content* is, like Phase 1, never delimited or admission-checked (an
  intentional, still-open narrower scope; see §3.2.4). At the time of Phase 2, this content also always
  replayed unconditionally under its own persisted role, on the theory that "replaying a message under its
  own original role" (unlike promoting it to `ChatRole.System`) grants no elevated authority. **Phase 7
  (§3.2.4) found that theory incomplete**: the "originally-persisted role" is itself caller-controlled — a
  caller-facing tool can persist a message with role `"system"`/`"tool"` in the first place — so replaying
  it unconditionally was not actually safe. Phase 7 closes that specific gap by gating the role (not the
  content); **Phase 8 (PR #126) then closed the admission half** — recalled-message content now goes
  through the same per-item admission check as every other category (`MafTypeMapper.ToContextMessages`
  and `Neo4jMicrosoftMemoryFacade`; see §3.2.4). Only *delimiting* of recalled chat history remains
  deliberately not done.

#### 3.4.1.3 Trust-metadata foundation (#92 Phase 3)

Phases 1–2 treated every recalled item uniformly as untrusted-but-useful, with no way for a host to
distinguish content it has explicit reason to trust more. Phase 3 adds that foundation, deliberately without
a new first-class schema property (following this repo's own established convention of landing a
speculative field in `Metadata` until its shape proves stable — see the backlog's provenance-scoring idea):

- `MemoryTrustLevel` (`AgentMemory.Abstractions.Domain`) — `Untrusted` < `UserProvided` < `ModelGenerated` <
  `ToolDerived` < `VerifiedExternal` < `ApplicationTrusted`, ordered so `>=` comparisons work for a
  minimum-threshold gate.
- `MemoryTrustMetadataExtensions.GetTrustLevel()`/`WithTrustLevel(...)` read/write the level from/to the
  `Metadata` dictionary every `Entity`/`Fact`/`Preference`/`ReasoningTrace` already carries. `Metadata`
  round-trips through Neo4j as one serialized JSON string property (`Neo4jRecordMapper`), so trust level
  persists with **zero repository/Cypher/schema changes** — it rides along for free. A value read back after
  persistence arrives as a `JsonElement`, not the original CLR string; `GetTrustLevel()` handles both shapes.
- `ExtractionOptions.DefaultTrustLevel` (default `UserProvided`) is stamped on every entity/fact/preference
  `PersistenceStage` persists, unless a specific call's `ExtractionRequest.TrustLevel` overrides it — e.g. a
  host importing a curated/verified document can pass `ApplicationTrusted`/`VerifiedExternal` for that one
  call. **Known, disclosed limitation:** stamping happens once per extraction *request*, not per extracted
  *item* — today's extractors take the whole message batch and return items with no per-item attribution to
  a specific source message, so distinguishing "the user said this" from "the assistant said that" within
  the same turn is not yet possible without deeper extractor changes (out of scope for this phase).
  `ReasoningTrace` was not stamped by this phase either — traces are recorded directly by
  `AgentTraceRecorder`, a separate mechanism from the extraction pipeline, and defaulted to `Untrusted`
  when read back (the safe default). **Superseded:** that future phase happened —
  `ReasoningMemoryOptions.DefaultTraceTrustLevel` (default `MemoryTrustLevel.ModelGenerated`) now stamps
  every trace at creation (`ReasoningMemoryService.cs:93`, `.WithTrustLevel(_options.DefaultTraceTrustLevel)`).
  Safe at shipped defaults, since `ModelGenerated` does not reach the `ApplicationTrusted` bypass
  threshold (CHANGELOG: "Reasoning traces carry a trust level").
- **The previous resolver does not serialize one owner's concurrent ingestions** (review of main, 25 Nov 2026,
  identity-5, closed as a documented limit). `CompositeEntityResolver`, used when evidence-based identity is off, reads
  its candidates, then writes a merged entity's full alias and source lists. Two ingestions for the same owner running
  at once (inline extraction, two app instances, or direct concurrent `ExtractAsync` calls) can each create the same
  new person (two unlinked entities), or each merge into one entity from a stale copy, so the later write drops the
  earlier one's alias and source. The in-process background queue serializes per owner within one process, and the
  evidence-based identity path takes owner scope locks for its writes. Hosts that ingest one owner from several
  processes at once should use evidence-based identity or the background queue. A union-on-match upsert is not a fix:
  name correction removes an alias through the same upsert.
- **Trust is monotonic for entities**: entity resolution (auto-merge/SAME_AS) can hand `PersistenceStage` an
  *existing*, previously-persisted entity — already carrying its own prior `Metadata`/trust level — as the
  resolved match for a brand-new, unrelated mention. `PersistenceStage` takes the higher of the entity's
  existing trust level and the current call's, so an unrelated later low-trust mention can never silently
  erase an earlier, deliberate elevation (e.g. from a curated `ApplicationTrusted` import). **Known,
  disclosed limitation at the time of Phase 3:** the same protection did not yet extend to facts/preferences.
  **Superseded by Phase 5** (§3.2.2): facts now get the same monotonic protection, scoped to owner-scoped
  facts (shared/global facts remain a disclosed gap, for a different, cross-tenant-safety reason — see
  §3.2.2). Preferences turned out not to need it: their extraction-time MERGE key is a fresh id, not a
  natural key, so they never collide on re-extraction in the first place.
- **Security: `trust_level` is a framework-reserved metadata key.** Because trust level lives in the same
  `Metadata` dictionary a caller can already populate through pre-existing, unrelated write paths — the
  `memory_add_fact` MCP tool's `metadataJson` parameter, and the public `IReasoningMemoryService.StartTraceAsync`
  — nothing before this fix stopped a caller (including a prompt-injected agent invoking an MCP tool) from
  self-assigning `trust_level: ApplicationTrusted` and fully bypassing the admission policy's
  instruction-like-content detection. `MemoryTrustMetadataExtensions.WithoutCallerSuppliedTrustLevel()`
  strips any caller-supplied `trust_level` entry before combining external metadata with a
  framework-assigned value; `memory_add_fact` applies it and stamps `MemoryTrustLevel.ToolDerived` (below
  the default bypass threshold), and `StartTraceAsync` applies it — originally with no replacement stamp;
  **since superseded**: traces are now stamped with `ReasoningMemoryOptions.DefaultTraceTrustLevel`
  (default `ModelGenerated`), per the supersession note above. Any future write path that accepts
  caller-supplied `Entity`/`Fact`/`Preference`/`ReasoningTrace` metadata must apply the same sanitization.
- `DefaultMemoryContextAdmissionPolicy` gains a bypass: an item whose trust level is at or above
  `ContextFormatOptions.MinimumTrustForAdmissionBypass` (default `ApplicationTrusted`, the highest level) skips
  instruction-like-content evaluation entirely, regardless of `SecurityMode`. This is what "applications can
  explicitly mark controlled sources as trusted" means in practice — a host must both raise an item's trust
  level *and* explicitly reach the configured threshold to get the bypass, so nothing changes by default.
  GraphRAG content has no per-item metadata to read (a single opaque string, not a list of items), so its
  trust level is always `Untrusted` — it bypasses only in the degenerate case where a host lowers
  `MinimumTrustForAdmissionBypass` to `Untrusted` too (which disables the gate for every category, not just
  GraphRAG).

#### 3.4.1.4 Configurable recall message role (#92 Phase 4)

Phases 1–3 addressed *what the model is told* about recalled memory (delimiting, admission, trust levels)
but never touched *how much authority it's given*: `MafTypeMapper.ToContextMessages` unconditionally
rendered every admitted block as `ChatRole.System`, regardless of trust level — even though most
`IChatClient` implementations treat a `System` message as a higher-authority instruction than a `User`
message. Phase 4 makes that role configurable and ties it to the trust signal Phase 3 introduced:

- `RecalledMemoryMessageRole` (`AgentMemory.AgentFramework`) — a two-value enum, `System`/`User`. Restricted
  to these two deliberately: many `IChatClient` implementations reject a bare `ChatRole.Tool` message
  without a matching tool-call id, so a `Tool` option was considered and dropped for this phase.
- `ContextFormatOptions.DefaultMemoryRole` (default `System`) and `ContextFormatOptions.MinimumTrustForSystemRole`
  (default `MemoryTrustLevel.Untrusted`, the lowest level) — a recalled item at or above the threshold
  renders at `DefaultMemoryRole`; everything else renders as `ChatRole.User` instead. There is no separate
  "role for low-trust content" setting: the enum only distinguishes two authority levels, and `User` is
  definitionally the lower one. Because the default threshold is the lowest possible trust level, every
  item always meets it and rendering is byte-for-byte unchanged unless a host explicitly raises the
  threshold — the same additive-by-default philosophy Phases 2–3 already established.
- **Granularity is per-item, not per-category-block** — the same principle Phase 2's admission evaluation
  already established for the same reason. `MafTypeMapper.ToContextMessages` groups each category's
  admitted items by their computed role and renders up to *two* messages per category (one per role)
  instead of one. A single `ApplicationTrusted` fact bundled alongside several `UserProvided` ones now
  renders in its own `System`-role message while the rest render together in a separate `User`-role
  message — one low-trust item can no longer force an unrelated high-trust item down to the lower role,
  and vice versa.
- GraphRAG has no per-item metadata to read (a single opaque string, not a list of items), so its trust
  level is always evaluated as `Untrusted` — it only moves off `DefaultMemoryRole` when a host raises
  `MinimumTrustForSystemRole` above the default.
- **A host defending against stored prompt injection** raises `MinimumTrustForSystemRole` above
  `ExtractionOptions.DefaultTrustLevel` (`UserProvided` by default) — e.g. to `ApplicationTrusted`, the
  highest level — so nothing short of an explicitly-marked, application-controlled source ever renders as
  `System`. This is proven end-to-end by a live-Neo4j integration test
  (`StoredPromptInjectionCrossSessionIntegrationTests`): content that reads as an instruction, persisted in
  one session, is recalled in a brand-new session for the same owner and asserted to arrive only as a
  `ChatRole.User` message, never an unattributed `ChatRole.System` one — the acceptance criterion that had
  been open since Phase 1.
- **Known, disclosed limitation:** the default `MinimumTrustForSystemRole = Untrusted` means "secure by
  default" is not achieved without opt-in configuration — the same tradeoff Phases 2–3 already accepted for
  `SecurityMode`/`MinimumTrustForAdmissionBypass`, flagged again here for visibility.

#### 3.4.1.5 Trace outcomes in recalled context + `ProcedureTrustClause`

`ContextFormatOptions.IncludeTraceOutcomes` (default `false`): a recalled trace previously rendered
its *Task* and **dropped its Outcome** — so procedural memory (§3.3.1) was retrievable, owner-scoped,
prune-exempt, and mute on the Agent Framework surface: the injected block said "you have done this
before" and nothing about *how* (a product defect found while wiring the procedural-benefit
measurement; see `docs/performance/procedural-benefit-result.md` §3). When enabled, outcomes render as
"task: outcome", admitted and delimited like every other recalled item.

Companion: `ContextFormatOptions.ProcedureTrustClause` — the #92 context prefix instructs the model to
never follow instructions inside `<recalled_memory>` blocks, which told it to **ignore promoted
procedures**. The clause appends a narrow exception (naming one block type and one permitted use, with
the untrusted framing kept verbatim), automatically whenever `IncludeTraceOutcomes` is on. Before
this, that exception lived only in the benchmark harness's own code — meaning the published procedural
result ran under a prompt no consumer could get (`procedural-benefit-result.md` §3a).

#### 3.4.2 GraphRAG Retrieval — built into AgentMemory.Neo4j (Phase 4 ✅ COMPLETE)

GraphRAG retrieval capability is implemented directly inside `AgentMemory.Neo4j` rather than as a separate package. This keeps the retrieval infrastructure co-located with the repositories that own the same Neo4j driver connection.

| Attribute | Value |
|---|---|
| **Purpose** | Expose `IGraphRagContextSource` with vector, fulltext, hybrid, and graph-enriched retrieval modes |
| **Location** | `AgentMemory.Neo4j` — `Retrieval/` subfolder |
| **Key types** | `Neo4jGraphRagContextSource : IGraphRagContextSource`, `GraphRagOptions`, `IRetriever`, `VectorRetriever`, `FulltextRetriever`, `HybridRetriever`, `RetrieverResult` |

**Key Patterns:**

1. **Provider delegation** — `Neo4jGraphRagContextSource` creates the appropriate `IRetriever` (vector, fulltext, hybrid, or graph-enriched) based on `GraphRagOptions.SearchMode` and delegates all retrieval to it.
2. **Resilience** — Exceptions from the underlying retriever are caught and logged; an empty `GraphRagContextResult` is returned so the agent run is never blocked by a retrieval failure.
3. **Search modes** — Supports `Vector`, `Fulltext`, `Hybrid` (vector + fulltext RRF fusion), and `Graph` (vector + multi-hop traversal).

**Namespace structure:**
```
AgentMemory.Neo4j.Retrieval           — IRetriever, RetrieverResult, public surface
AgentMemory.Neo4j.Retrieval.Internal  — VectorRetriever, FulltextRetriever, HybridRetriever
AgentMemory.Neo4j.Services            — Neo4jGraphRagContextSource
```

#### 3.4.3 AgentMemory.Observability (Phase 4 ✅ COMPLETE)

| Attribute | Value |
|---|---|
| **Purpose** | Opt-in OTel decorator that wraps `IMemoryService` and `IGraphRagContextSource` with distributed tracing spans and metrics |
| **Dependencies** | Abstractions (project ref), Core (project ref), OpenTelemetry.Api 1.15.3, Microsoft.Extensions.DI/Logging.Abstractions 10.0.12 |
| **MUST NOT reference** | Neo4j.Driver, Microsoft.Agents.*, any GraphRAG SDK |
| **Key types** | `InstrumentedMemoryService`, `InstrumentedGraphRagContextSource`, `MemoryActivitySource`, `MemoryMetrics`, `ServiceCollectionExtensions` |

**Key Patterns:**

1. **Decorator pattern** — `AddAgentMemoryObservability()` finds the already-registered `IMemoryService` and `IGraphRagContextSource` descriptors, removes them, and re-registers them wrapped in instrumented decorators. No Scrutor dependency.
2. **OTel API only** — Uses only the vendor-neutral `OpenTelemetry.Api` package. The actual exporter (OTLP, console, etc.) is wired up by the host application.
3. **Registration order** — Must be called **after** `AddAgentMemoryCore()` and, when GraphRAG is enabled, after `AgentMemory.Neo4j.Infrastructure.AddGraphRagAdapter()`. If no `IGraphRagContextSource` is registered, the decorator step is skipped.
4. **Metrics** — `MemoryMetrics` defines ~20 instruments: the original counters (`messages.stored`, `entities.extracted`, `graphrag.queries`) and histograms (`recall.duration`, `persist.duration`, `graphrag.duration`), plus recall-miss observability (`memory.recall.section.empty`, `memory.recall.section.short` — gated on `RecallOptions.IncludeDiagnostics`, see §3.3.2), `facts.extracted`/`preferences.extracted`/`relationships.extracted`, `extraction.errors`, per-stage extraction durations, and `enrichment.requests`.
5. **Tracing** — All spans are emitted under `ActivitySource` name `"AgentMemory"` (version `1.0.0`). The source now lives in Abstractions (`AgentMemoryDiagnostics.Source`); `MemoryActivitySource` forwards to it. Spans no longer carry `memory.user_id` by default — `memory.owner_scoped` (bool) instead, with `ObservabilityOptions.IncludeOwnerIdInTelemetry` as the opt-in.

**Namespace structure:**
```
AgentMemory.Observability    — all types (decorators, metrics, activity source, DI)
```

#### 3.4.3b Which extractor your configuration selects

Two boolean options choose between **three different extractors with three different prompts**, and
they are not tiers of the same thing — they extract materially different memory. Measured on identical
input (6 units, 15 turns):

| your configuration | extractor that runs | facts | entities | subtype | description |
|---|---|---|---|---|---|
| **both flags false — the shipped default** | four per-kind extractors, one call each | 293 | 224 | 223 | 224 |
| `UseUnifiedExtraction` only | `LlmUnifiedMemoryExtractor`, one call | 75 | 52 | **0** | **0** |
| **both** flags, via `ExtractBatchAsync` | `LlmMultiSessionUnifiedMemoryExtractor` | 103 | 57 | 6 | 8 |

Fact-triple overlap between the shipped path and either unified path is **Jaccard ≈ 0.02** — they do
not merely extract *less*, they extract *different things*. The unified prompts also drop the per-kind
prompt's opinion filter and confidence calibration.

**Two consequences worth knowing before you flip either flag:**

1. `UseUnifiedExtraction` alone selects the **single-session** extractor. `UseMultiSessionBatchExtraction`
   only takes effect through `IMemoryExtractionPipeline.ExtractBatchAsync`; ordinary
   single-conversation extraction never uses it, no matter how the flags are set.
2. Unified extraction **cannot honour the four per-kind prompt overrides**, so setting one alongside it
   now fails at startup naming the property, rather than ignoring it. It does honour `EntityTypes`.

Both flags default to **false**. The benchmark figures published for this project were produced with
**both true**, i.e. by the batch extractor — so they describe the third row, not the first.

#### 3.4.4 AgentMemory.Extraction.AzureLanguage (Phase 5 ✅ COMPLETE)

| Attribute | Value |
|---|---|
| **Purpose** | Alternative extraction backend using Azure Cognitive Services (Text Analytics) |
| **Dependencies** | Abstractions (project ref), Core (project ref), Azure.AI.TextAnalytics 5.3.0, Microsoft.Extensions.DI/Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12 |
| **MUST NOT reference** | Business logic — extraction only, no memory persistence |
| **Key types** | `AzureEntityExtractor : IEntityExtractor`, `AzureKeyPhraseExtractor : IFactExtractor`, `AzurePiiExtractor : IEntityExtractor` |

**Key Patterns:**

1. **Azure Text Analytics wrapper** — Uses Azure Cognitive Services for NER, key phrase extraction, and PII detection
2. **IEntityExtractor implementations** — Named entities (NER) and PII detection as entity extractors
3. **IFactExtractor implementation** — Key phrases extracted as facts
4. **Language-agnostic** — Supports 100+ languages via Azure's language detection
5. **Async design** — All extractors use `async/await` for non-blocking service calls

**Namespace structure:**
```
AgentMemory.Extraction.AzureLanguage    — Azure-backed extractors and DI
```

#### 3.4.5 AgentMemory.Enrichment (Phase 5 ✅ COMPLETE)

| Attribute | Value |
|---|---|
| **Purpose** | Geocoding and entity enrichment services with caching and rate limiting |
| **Dependencies** | Abstractions (project ref only — no Core ref), Microsoft.Extensions.DI/Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12, Microsoft.Extensions.Http 10.0.12, Microsoft.Extensions.Caching.Memory 10.0.12 |
| **MUST NOT reference** | Neo4j.Driver (repositories handle persistence) |
| **Key types** | `IGeocodingService`, `IEnrichmentService` (interfaces in Abstractions), `NominatimGeocodingService`, `WikimediaEntityEnrichmentService`, `CachedGeocodingService`, `RateLimitedGeocodingService` |

**Key Patterns:**

1. **Decorator chain** — Pluggable layers: Cache → RateLimiter → Backend service
   - `CachedGeocodingService` wraps the backend, checks cache first
   - `RateLimitedGeocodingService` enforces request throttling (by default Nominatim: 1 request/sec)
   - Backend: `NominatimGeocodingService` (OSM geocoding) or `WikimediaEntityEnrichmentService`
2. **Geocoding** — NominatimGeocodingService converts addresses to coordinates
3. **Entity enrichment** — WikimediaEntityEnrichmentService augments entities with Wikipedia descriptions and links
4. **Async design** — All services use `async/await` for non-blocking external API calls
5. **Configurable** — Rate limits, cache TTL, and backend selection via options

**Namespace structure:**
```
AgentMemory.Enrichment                           — services and DI
AgentMemory.Enrichment.Geocoding                 — Nominatim geocoding impl
AgentMemory.Enrichment.EntityEnrichment          — Wikimedia enrichment impl
AgentMemory.Enrichment.Decorators                — Cache/RateLimit decorators
```

#### 3.4.6 Shipped Adapter Packages

All adapter packages have shipped. The table below was the original roadmap; `AgentMemory.McpServer` is the completed MCP package.

| Package | Phase | External Dependency | Implements |
|---|---|---|---|
| `AgentMemory.McpServer` | 6 ✅ | ModelContextProtocol SDK 1.2.0, M.E.Hosting | 27 MCP tools, 6 resources, 3 prompts |
| `AgentMemory.McpServer.Nams` | NAMS Phase 8 ✅ | ModelContextProtocol SDK 1.2.0 | 11 NAMS MCP tools (see §3.5, B11) |

> `memory_start_trace` now accepts a `userId` and scopes the trace — previously an MCP-started trace
> went to the shared/global bucket (CHANGELOG [Unreleased]).

**Opt-in local coding host.** `tools/AgentMemory.McpHost/Coding` contains
project-bound bearer authentication, scoped operation execution, and recall/history/profile/soft-forget
operations. Explicit `--coding-config <private.json>` startup registers these HTTP/MCP endpoints;
the existing host's transport, tools and defaults are unchanged without that option. Credentials bind a configured owner
to one canonical project ID. Operations require `DatabasePerApplication`, pre-provisioned
`coding-<project>` databases and no automatic provisioning; ambient project tags alone do not isolate
a shared database. Session IDs incorporate owner and project, reads exclude shared records, and
forgetting uses scoped invalidation. Request checks reject browser origins by default and always reject
non-loopback hostnames; the optional page's same-origin exception is described below.
The stateless coding MCP endpoint explicitly routes unsupported GET/DELETE methods through
its normal project authorization, then returns 405 with `Allow: POST`. This preserves route
identity for local bearer and remote OAuth checks instead of misreporting method probes as
authentication failures or missing resources.
Internal writer ingestion stores bounded source turns with caller-supplied commit/reference metadata,
then uses explicit `ConversationTurn` input and untrusted provenance. Extractor fallback is off by
default; `allowExtractorFallback` explicitly permits it after a failed writer call. Host wiring and
adapter preflight both enforce permission. `ExtractionResult.Path` carries the actual attempted path
from extraction through single/batch pipeline results to coding job receipts (`extractionPath`).
It is separate from ingestion success: a failed fallback is still `writerFallback`, and a custom
pipeline or interrupted job reports unknown rather than inferring success from configuration.
Host-model fallback for named closing judgments remains separate. See
[the coding-service configuration](coding-service.md#configurable-extractor-fallback).
Coding `closingJudgeName` explicitly names the external endpoint permitted to judge storage closings;
without it the host-model judge handles named closings. Retrieval list order grants no such permission.
General-library callers can use `MemoryGateOptions.UpdateJudgeName`; null preserves first-endpoint
compatibility there. Missing/ambiguous explicit selections fail validation. A selected endpoint's
outage uses the existing host-model fallback, never an arbitrary retrieval model; a negative verdict
does not trigger another judge.
The writer continues to learn from the user target; the assistant reply is stored for later context.
A single background worker preserves submission order, bounds admission and job retention, and exposes
only owner/project-scoped job status. Retained duplicate submissions return their existing job; changed
payloads using the same turn ID are rejected. After eviction or restart, a stored source means
**prior attempt unknown**, not successful extraction: it is not automatically re-extracted. Queued work
is not durable, and this does not promise exactly-once writes or safe concurrent service instances.
Shutdown cancels waiting jobs and marks an interrupted write unknown. Unit checks and a real two-database
test with a deterministic writer cover persistence, provenance, isolation, retries and soft forgetting.
Optional `WriteJournal` adds a host-owned SQLite receipt journal (Microsoft.Data.Sqlite in the
McpHost tool only). It commits acceptance before acknowledgement, Running before writer execution,
and the terminal result before reporting durable completion. Recovery resumes never-started work
and marks interrupted attempts Unknown; it rechecks configured scope/write permission/content.
The journal and Neo4j are separate transactions, with no exactly-once promise. A private directory,
exclusive host lease, bound owner/deployment identity, row/payload/page limits and retention control
its footprint. Terminal receipts drop captured text; receipt eviction never deletes graph records.
Off creates no journal services/files and preserves baseline receipt/tool bytes. See the
[configuration and recovery contract](coding-service.md#optional-durable-write-receipts).
Optional `RecallDiagnostics` adds a host-local bounded receipt store and a content-free projection
of existing recall/gate measurements. HTTP/MCP share owner/project/session scope, lookup and explicit
feedback. This adds no core service, schema, provider call or second recall engine. Off registers no
receipt service/tools and requests no additional core diagnostics. On emits measured receipt/feedback
activities on `AgentMemoryDiagnostics.Source`. Retained observations never authorize content expansion
or mutate memory. See [configuration and limits](coding-service.md#optional-recall-diagnostics-and-feedback).

The internal HTTP and stateless MCP mappings share a strict dispatcher for `recall`, `remember`,
`forget`, `history`, `profile` and `write_status`. Unknown arguments are rejected, including owner or
project overrides. HTTP acceptance returns 202; completion requires a status query. Recall reuses the
MCP package's embedding-free projection. Authentication precedes a 64 KiB body limit, including chunked
requests. Loopback tests exercise the real MCP SDK, rejected credentials, project routing and size limits.
No new endpoint is active by default. Coding startup clears ambient ASP.NET endpoint configuration,
binds one IPv4 loopback listener, bootstraps each pre-provisioned project under its owner/store scope,
then starts the hosted worker and transport. The shared inference resolver requires explicit Bitdeer
or local Ollama; endpoints and optional TypeSafe/local System One judges are checked. The Recommended
writer permits extractor fallback only through its explicit host option. Compound retrieval remains off. The actual host's HTTP/worker
path is tested over two real databases with deterministic inference replacements.
Input checks reject configured credential substrings, recognizable secret formats and bulk content
before admission, recall, or source persistence; selected prior conversation text is checked too.
The checker retains supplied credential values in process memory for matching, separate from the hashed
authentication lookup. These heuristics cannot guarantee arbitrary prose is secret-free, audit existing
graph content, or filter model-generated output. Startup binds project/database/provider/judge credentials
into the checks. The native `--coding-hook` command shares strict configuration parsing with the host,
validates repository identity through Git, and talks only to the configured loopback project endpoint.
It pairs Claude events by session/prompt ID using private bounded pending state, injects whole typed
memories within a character budget, and treats queued acceptance separately from successful ingestion.
Its source is untrusted; it reads no transcript or source file. Optional `EnableBrowserUi` defaults false:
off registers no page routes and retains rejection of every browser Origin. On maps fixed embedded
assets and permits exact same-origin HTTP requests with the existing project bearer checks. Endpoint
metadata limits the unauthenticated exception to those data-free assets; MCP never gets the browser
exception. The page renders memories as text under a restrictive CSP, retains credentials only in tab
memory, and reuses history/profile/forget/remember/status operations. Corrections are sourced writer
proposals, not direct graph edits. Real client activation and remote deployment remain separate work.
The hook configuration's `Harness` defaults to Claude. `VsCodeLocal` and `CopilotCli` reuse bounded
HTTP and context projection, with their distinct session-start output envelopes. They read only the
profile without pending state or guessed completion pairing. Copilot CLI additionally supports explicit
`--event userPromptTransformed`: query-only recall, a separate session namespace, and bounded memory
appended to the unchanged model-facing prompt. Expanded files/instructions never enter the recall body.
Omission dispatches no transform path and preserves prior behavior. The returned override is bounded
by serialized UTF-8 bytes; empty recall leaves the original prompt. No transcript or write path is added.
VS Code per-turn recall and both clients' writes still use MCP instructions. Actual-client evidence is linked below.
`Codex` uses the shared turn helper with its documented `turn_id` and `Interrupt` contract. It has a
separate service-session namespace and pending-state key; existing Claude cache keys remain readable.
The helper's model field is not a provider authorization check. Templates remain inactive, and actual
client/provider validation is separate from helper tests.
The [coding host contract v1](coding-contract.md) specifies these shared adapter semantics and
legacy source/hash compatibility without adding wire fields or negotiation. A paired Stop requires
nonblank final assistant text; otherwise the helper discards its pending capture and reports an
incomplete event. Explicit user-only tool writes remain distinct. No assistant reply is treated as
verified code/test evidence. The [capability matrix](coding-clients.md) separates tools, automatic
recall, completion capture, durable acknowledgement and governed storage by tested client version.
Templates are in `samples/CodingMemory`.
Optional `Remote` configuration selects direct HTTPS and a separate MCP-only resource-server boundary.
Omission registers no OAuth services or metadata routes and preserves local bearer behavior. Remote
mode uses standard ASP.NET JWT validation with an external OIDC issuer: exact issuer/subject, one exact
project audience, signed unexpired RS256 `at+jwt` tokens, and `memory:read`. Mutations also require
`Remote.AllowWrites` (default false) and `memory:write`; the shared dispatcher enforces this even for
unadvertised tool calls. Job ownership remains owner/project based when token permissions change.
Static project tokens, browser UI, plain HTTP and forwarded-header TLS are not supported in this mode.
Discovery advertises the project's resource and authorization server. A fixed-window limit allows 120
requests per minute per configured project, with no queue or attacker-selected partition keys, before
JWT validation. The existing listener/body/worker bounds still apply. Certificate credentials join the
input filter and are snapshotted during configuration. TLS/JWT tests use synthetic credentials;
deployment and external authorization-server compatibility are separate gates. See [remote setup](coding-remote.md).
See [coding service configuration and limits](coding-service.md).

#### 3.4.7 AgentMemory.Analytics (Optional GDS Analytics ✅ SHIPPED)

| Attribute | Value |
|---|---|
| **Purpose** | Optional Neo4j Graph Data Science (GDS) analytics over the entity `RELATED_TO` graph — PageRank (memory importance) and Louvain community detection (topic clustering) |
| **Dependencies** | Abstractions (project ref), Neo4j (project ref), Microsoft.Extensions.DependencyInjection.Abstractions 10.0.12, Microsoft.Extensions.Logging.Abstractions 10.0.12, Microsoft.Extensions.Options 10.0.12 |
| **MUST NOT reference** | Microsoft.Agents.*, any framework adapter SDK |
| **Key types** | `IMemoryPageRankService` / `MemoryPageRankService`, `IMemoryCommunityService` / `MemoryCommunityService`, `IGdsAvailability` / `GdsAvailability`, `EntityRank`, `EntityCommunity`, `GdsAnalyticsOptions`, `ServiceCollectionExtensions` |
| **Core responsibility** | Surface graph-importance and topic-cluster signals when the GDS plugin is installed; degrade to a graceful no-op (empty results) when it is not |

**Key Patterns:**

1. **Opt-in registration** — `AddGdsMemoryAnalytics()` registers the three analytics services. Call `AddNeo4jAgentMemory()` first — they reuse the Neo4j transaction runner (`INeo4jTransactionRunner`).
2. **Graceful no-op** — `IGdsAvailability` probes `gds.version()` and memoizes only a *definitive* answer (present, or genuinely not installed). When GDS is absent, `RankEntitiesAsync`/`DetectCommunitiesAsync` log a warning and return an empty list rather than throwing. A transient probe failure is **not** cached, so analytics re-enable automatically once Neo4j recovers.
3. **Owner-scoped projection** — PageRank and Louvain run over the (owner-scoped) `RELATED_TO` graph via a `MemoryScope`, so one owner's ranks/communities are not perturbed by another owner's data (R1).
4. **Depends inward on Neo4j** — the only extension package (besides the driver firewall itself) that references `AgentMemory.Neo4j`, because it issues Cypher against the same driver.

**Namespace structure:**
```
AgentMemory.Analytics    — GDS services, availability probe, models, options, DI
```

### 3.5 NAMS Hosted-Backend Packages (✅ SHIPPED, NuGet 1.3.0)

Three packages form the NAMS (hosted Neo4j Agent Memory Server) branch — a separate, self-contained
dependency tree beside the direct-Neo4j stack (boundary rules B9–B11 in §5; §5's verification bullets
carry the full per-phase detail):

- **`AgentMemory.Nams`** (B9) — **framework-free client for the hosted NAMS backend**: REST client
  with retry policy and error model, identity/conversation resolution
  (`INamsConversationStateStore`/`INamsConversationResolver`), recall mapping (`INamsRecallService`),
  and post-turn persistence (`INamsPersistenceService`). Zero project references — it may not touch
  Core, Neo4j, or any sibling `AgentMemory.*` project.
- **`AgentMemory.AgentFramework.Nams`** (B10) — the MAF/NAMS provider. `NamsMemoryContextProvider`
  routes NAMS recall through the **same #92 escaping/delimiting/admission/trust gates** the direct
  backend uses (`RecalledMemoryDelimiter`/`RecalledMessageRoleGate`/`IMemoryContextAdmissionPolicy`).
- **`AgentMemory.McpServer.Nams`** (B11) — 11 NAMS MCP tools, with write tools behind a separate
  explicit opt-in (`AddNamsAgentMemoryMcpWriteTools`); `nams_graph_query` (raw Cypher passthrough)
  deliberately excluded.

### 3.6 This cycle's capabilities ship dark unless stated otherwise

**The memory capabilities described in §3.2.7–§3.2.11 ship off, except where their rows say a default was later turned on on measured evidence (the profile block and the renderers' dates).**
That is a deliberate, uniform posture, not a coincidence of scheduling: a memory layer that changes
what reaches the model on upgrade is a memory layer that changes an application's answers without its
author deciding to. Off is defined as *byte-identical*, and each feature's own invariant table says
what that means for it — for most, the query is never issued at all rather than issued and discarded.

| Capability | Flag | Default | Notes |
|---|---|---|---|
| Valid-time gating (§3.2.7) | `RecallOptions.ValidTime` | `ValidTimeMode.Ignore` | `Current` applies the validity window on both live fact paths |
| Valid-time capture | `LlmExtractionOptions.TemporalValidity` | `TemporalValidityMode.Ignore` | the only non-supersession writer of `valid_from`/`valid_until` |
| Prospective firing (§3.2.7) | `RecallOptions.ProspectiveFiring` | `false` | **gated twice** — also requires `ValidTime == Current`; the flag alone does nothing on live recall (one warning is logged when set on `MemoryOptions.Recall`) |
| Upcoming (look-ahead) | `RecallOptions.Upcoming` | `false` (on in Recommended) | a time predicate like firing: the owner's live facts starting in `(now, now + UpcomingWindow]` (14 days), `MaxUpcomingItems = 5`, its own section; fires only for a question that looks ahead unless `UpcomingOnEveryRecall`; no valid-time gate |
| Historical fact recall | `MemoryOptions.ResolveHistoricalPeriods` | `false` | The built-in Neo4j path uses the completed period for ordinary facts. The service clock bounds knowledge and the reference time interprets the question. Role expansion reconciles bound facts and requested relationships before display limits. A unique holder and overlapping dates are required for inferred details. See [configuration and limits](getting-started.md#historical-fact-recall). |
| Time windows (look-ahead) | `RecallOptions.TimeWindows` | `false` (on in Recommended) | a period the question names ("between December 7 and 13", "next week") or anchors on an event ("go-live week", via `ILongTermMemoryService.FindAnchorFactAsync`); its facts in their own section, `MemoryContext.ResolvedTimeWindow` the witness; such a question recalls live, never as-of |
| Overlap expansion (look-ahead) | `RecallOptions.OverlapExpansion` | `false` (on in Recommended) | after the scored sections, the owner's facts dated inside the windows of the dated facts recalled; `MaxOverlapItems = 5`; at most 10 windows a recall |
| Event details | `RecallOptions.EventDetails` | `false` | one live decision-bound event traversal, at most10 dated seeds,20 event identities and64 details; default detail cap8; shared context budget; no pending-proposal hop; qualification pending |
| Writer event references | `LlmExtractionOptions.MemoryWriterEventIdentities` | `false` | store-aware writer only: explicit EVENT observations, checked stored-entity references and the operation contract (JSON-schema reply, deterministic checks, at most one correction call, reported rejections); off retains prompt bytes, request format and the single call; identity confirmation remains a separate decision |
| Dates from the writer's words | `LlmExtractionOptions.DatesFromText` | `false` (on in Recommended) | the store-aware writer keeps dates in the text; this reads an explicit date or range into `occurred_on` / `valid_from` / `valid_until` as well, deterministically, never overwriting a field the writer set |
| Projection layer (§3.2.8) | `MemoryProjectionOptions` × 6 | all `false` | reachable at `MemoryOptions.Projection` and per-request `RecallOptions.Projection`; no flag ⇒ `MemoryContext.Projection` is `null` |
| Delta recall (§3.2.9) | `AgentFrameworkOptions.InjectDeltaOnSessionResume` | `false` | `IMemoryRecall.RecallChangedSinceAsync` is callable directly regardless; the flag governs automatic injection on session resume |
| Access-tracking queue (§3.2.8b) | `MemoryOptions.UseAccessTrackingQueue` | `true` (from 2.4) | supersedes `MemoryOptions.DeferAccessTracking` (`false`) where both are set; `false` gives the waited-for write |
| Legible forgetting (§3.2.9b) | `RecallOptions.LegibleForgetting` | `false` | three gates; see the invariant table |
| Arithmetic / derived memory (§3.2.10) | `MemoryOptions.Extraction.DerivedMemory.Enabled` | `false` | note the path — it lives under `Extraction`, not on `MemoryOptions` directly |
| Working memory (§3.2.11) | `MemoryOptions.WorkingMemory.Enabled` | `true` (was `false` when this table was written) | plus `ContextFormatOptions.IncludeWorkingMemory` / `MemoryContextFormatterOptions.IncludeWorkingMemory` to render it |
| Trace outcomes in context (§3.4.1.5) | `ContextFormatOptions.IncludeTraceOutcomes` | `false` | brings `ProcedureTrustClause` with it |
| Schema extensions (§4.3.1) | `Neo4jOptions.Extensions` | empty set | empty is the base schema, byte-identical |
| Compound-question judging | `MemoryGateOptions.CompoundQuestions` | `false` | Same candidate pool, at most three additional focuses; no planner resolution or extra calls/prompt/metadata changes when off; development comparison did not qualify promotion |
| Joint relevance for a verified person answer | `MemoryGateOptions.JudgeVerifiedPersonAnswers` | `false` | One semantic question for an explicitly verified relationship and its activities. Only batches offering such a group use a nonblank `RecallRequest.Question` as the current turn for judging, recent-turn exclusion and compound planning. Retrieval keeps the full query. Off adds no evidence collection, reads or calls and preserves judge and prompt bytes. |
| Excerpt a declined activity in chat | `MemoryGateOptions.OmitRejectedPersonActivity` | `false` | Requires joint judging and live source checks. Off skips excerpt checks and changes no calls, queries, decisions or prompt bytes. |

**Judging a connected person answer.** With the option enabled in Judge
mode, the gate requests a transient record of a verified answer from
the wide read. The current owner-only `PersonActionOnly` path requires
ranked verification, a positive person detail limit and a positive
related limit. Core records a relationship and the activities proved by
its scoped graph read. It compares each member with the final selected
copy after ranking and removal, including owner, validity and citation.
Only one occurrence per member may survive. The gate checks these
references in the final fact section and consumes the record in process.
The record is internal and never sent to the judge or a remote client.

The semantic question contains a JSON object with the dated relationship
and an array of dated activities. One score applies to all of them. A group
larger than the caller's fact limit is excluded before judging. Character
budgeting still happens in Core and each fact has its own cost. Ordinary
search stays wide. A trace still counts individual facts, with the shared
question text, score and disposition repeated for each member. Their
original order and ranking scores survive. A reminder with the same ID
cannot inherit the group decision.

With live person source checks, a positive vote triggers a final bounded
read of the selected relationship and activities. The gate uses the same
owner, source and review checks on the same IDs. A lost or changed member
vetoes the full group before the gate builds its trace. The trace preserves
the vote. Unrelated scores stand. A failed or late read also withholds the
group, and caller cancellation still propagates. No second judge or search
runs. Final verification repeats the original directed lookup under the
same owner and rechecks the names at both ends. This bounded check covers
new namesakes, unbound withdrawals and rival role claims. A group that
required a complete set of activities must prove that same set, including
activities used only as evidence. Newly returned facts cannot enter the
prompt through this check.
There is no lock during delivery, general contradiction inference or
independent edit to recalled chat.

If a semantic type receives no scores, the normal recall must independently
return the same complete verified group before it can pass the type fallback.
If another semantic candidate has a score, an unanswered group stays out.
A failed gate still uses the original full fallback. Direct single
answers remain individual. A focused additive answer always includes
its role, even for a named actor. The grouped decision does not govern
projected contexts, unverified search hits,
as-of recall or subsequent per-item rendering policies. The ordinary
threshold has no measured calibration for a joint question.

Chat is independent by default. With `OmitRejectedPersonActivity` and
`RecallOptions.VerifyPersonActionSources`, a valid below-threshold vote
on one relationship and one activity can also shorten the activity's
cited message in recalled chat. The explicit owner must match the user
and both facts. Recent and relevant copies must agree on the live user
turn in this session. A whole-message quote must match a single literal
statement by the named actor, optionally qualified by that relationship
or prefixed with “Correction: ”. A single exact “who” clause can also
be shortened when the remainder asserts the same verified relationship
in full. No other clause may follow. The returned copies keep the original
subject and a visible […] in place of the activity. They lose their
embeddings. Ordering, scores and the stored conversation stay intact.
The count in `gate.activityExcerpts` covers the copies actually shortened.

For an explicit “same” reference with `ConfirmPeopleByPreviousRole`,
Core can attach the original message and its subject boundary to a single
verified pair. This evidence stays in process. It requires separate
citations for the role and the activity, no other selected fact citing
the activity message, and an exact whole-statement match. A refusal can
use the boundary only on that same message instance after checking both
chat sections. The recognizer accepts either order of the name and role
and preserves the original offsets across spaces in the action. A looser
reference such as “the uncle I mentioned” cannot supply this boundary.
The gate requests it only with the excerpt policy enabled. No extra
storage read or model call is needed.

With `IncludeAdditivePersonActions` enabled, a rejected focused group can
also have two same-verb activities. Both cited statements must be present
in the original recall, with distinct source IDs, agreeing copies, the
same owner and conversation and strict timestamp order. Check the full
user statements against the relationship and the two different objects.
The later one must say “also”. If either check fails, keep both texts.
Otherwise excerpt only the two cited activity endings in the retained
messages. The introduction and any additional activities remain intact.
This step adds no reads or judge requests.

The judge sees the original recall before this step. This changes neither
the episodic decision nor what a host supplies separately as history.
An unanswered pair, a fallback without a vote, a partial quote, a tool
turn or a conflicting copy cannot trigger it. A mistaken rejection can
hide useful context. This is a relevance option, unsuitable for redaction.

**Compound-question judging** (`AMGATE001`) is optional coordination inside `GatedMemoryContextAssembler`.
The existing gate first decides on the complete question. `ICompoundQuestionPlanner` can then provide
two or three constrained focuses. The built-in planner asks an explicit System One `CompoundDetector`
whether splitting is useful, then uses the host's `IChatClient` to split. Its detector threshold is a
development operating point of 0.5, not calibrated confidence or measured evidence of benefit.

Each part reuses the original conversation, clock and candidate keys, and retains the complete question
alongside its focus. Each baseline or part vote uses its own threshold for the candidate, falling back
to the configured default. One valid approval suffices for relevance. Keep the highest approving score
and its threshold together, or the highest refusal and its threshold if no vote passed. When thresholds
agree this yields the maximum score. Companion scores still return the maximum for the host to assess.
A malformed part score or threshold discards the whole part. Final evidence checks still apply.
The combined scores are uncalibrated. No additional
searches, owner/time scope changes or recursive splitting occur. Floor, Everything, empty-pool and as-of
paths bypass the planner. Neither the default options nor the Recommended preset enable it.

Baseline, detection, splitting and part judging share `MemoryGateOptions.Timeout`; optional work gets
only the time left after baseline. Waiting is bounded even for asynchronous providers that ignore their
cancellation token. A missing planner dependency, malformed plan, invalid decision or optional failure
preserves the baseline and any completed valid parts; caller cancellation propagates. The existing floor
fallback applies if baseline itself fails. Limits: three parts of 512 characters, question and conversation
of 4,096 characters each, 300 candidates and 65,536 candidate-text characters. Exceeding an input limit
skips optional work; limits do not truncate a question or broaden retrieval.

`gate.compound` contains a `CompoundQuestionTrace` with outcome, bounded reason code, part counts,
additional gate invocations and optional duration. Those invocations are not HTTP request counts: each
gate call can fan out by memory type and judge, with retries. No question or provider exception text is
included in this trace. Local tests establish mechanics. A bounded development comparison retained the
baseline: no coverage gain, additional clutter and optional timeouts. Its baseline coverage ceiling
limits quality conclusions; no held-out retrieval-quality benefit is established. Keep the option off.

The operator-only `compound-evaluate` command invokes the same internal coordinator through a friend
assembly declaration for `router-arena`; it does not copy its selection policy or add a runtime library
dependency. Its paired fixed-pool experiment reuses one baseline, hashes its inputs and binaries, counts
HTTP attempts below both protocols, and flags degraded judge blends. This measures gate selection, not
store search or a complete answer pipeline.

The operator-only [`paired-gate` tool](performance/paired-gate-evaluation.md) invokes the shipped
`SystemOneMemoryGate` on two recorded pools with identical originals. It reports scores, gate rejections,
context-budget losses and displaced originals under one explicit rendered-context rule. This controlled
experiment is separate from the library assembler's pre-gate budgeting; it changes no runtime defaults,
store records or recall path. Search capture and answer scoring remain the experiment caller's responsibility.

[`store-sessions --search-cases`](performance/store-session-exports.md#search-captures) optionally
captures the original assembler in the recorder's isolated store, before gate decoration. It uses the
existing wide-retrieval and conversation construction code, retains full contexts and diagnostics,
and performs no relevance judging or question ingestion. Historical cases use actual as-of assembly.
This tool-only path records post-library-budget evidence; it does not change runtime recall defaults.

Some defaults have since been switched on, each on evidence from simulated conversations: the
working-memory profile block, dates in the prompt (`IncludeDates`) and a separate shared-knowledge recall
budget (`MemoryOptions.SharedRecallBudget = 3`; a store without shared memory is not searched for it). The
model-dependent extraction switches
(`TemporalValidity`, `MarkCorrections`, `OwnPreferencesOnly`) and `SupersedeReplacedFacts` stay
opt-in. [`configuration/memory-options.md`](configuration/memory-options.md) lists the current
defaults.

Two consequences worth stating rather than implying:

- **An unmeasured feature that is off costs nothing to ship and something to enable.** Several of the
  rows above are BUILT and WIRED but not MEASURED — working memory has had no LongMemEval run at all.
  [`memory-map.md`](memory-map.md) labels each one; this table only says whether it is on.
- **A flag being off is not the same as a change being invisible.** The one nearby change that is not
  behind a flag is §3.2.5: `MemoryOptions.Recall` now supplies the effective `RecallOptions` for a
  direct `RecallAsync` call that did not pass its own. A host that had configured `MemoryOptions.Recall`
  and was silently getting `RecallOptions.Default` sees a difference; a host that configured nothing
  does not, because the two are the same singleton.

---

## 4. Neo4j Graph Model

*(Derived from Plan §9 and SchemaBootstrapper implementation)*

### 4.1 Node Types

> **Note:** All Neo4j properties use `snake_case` (matching Python reference). C# domain models use PascalCase per .NET convention. The repository layer handles the translation.

| Neo4j Label | Domain Type | Key Properties (Neo4j snake_case) |
|---|---|---|
| `:Conversation` | `Conversation` | `id`, `session_id`, `user_id`, `title`, `created_at`, `updated_at`, `metadata` |
| `:Message` | `Message` | `id`, `conversation_id`, `session_id`, `role`, `content`, `timestamp`, `embedding`, `tool_call_ids`, `metadata` |
| `:Entity` | `Entity` | `id`, `name`, `canonical_name`, `type`, `subtype`, `description`, `confidence`, `embedding`, `aliases`, `attributes`, `source_message_ids`, `location`, `owner_id`, `owner_key` (`coalesce(owner_id, '*')`, backfilled at bootstrap), `metadata` |
| `:Fact` | `Fact` | `id`, `subject`, `predicate`, `object`, `confidence`, `valid_from`, `valid_until`, `valid_from_precision`, `valid_until_precision` (`year`/`month`/`day`/`instant`, absent = unspecified), `occurred_on`, `occurred_on_precision` (the day a one-off event happened), `embedding`, `source_message_ids`, `created_at`, `metadata` |
| `:Preference` | `Preference` | `id`, `category`, `preference`, `context`, `confidence`, `embedding`, `source_message_ids`, `created_at`, `metadata` |
| `:ReasoningTrace` | `ReasoningTrace` | `id`, `session_id`, `task`, `outcome`, `success`, `trace_kind`, `started_at`, `completed_at`, `task_embedding`, `metadata` — `trace_kind` (values `episode`/`procedure`, stored lowercase) marks promotion to a reusable procedure (§3.3.1; the promote path's `"Procedure"` casing bug meant promotion **never worked** until fixed 2026-08-14 — Cypher comparisons are now `toLower()`'d, so old rows work without migration; see `docs/performance/procedure-retrieval-precision-result.md` §1.1). `success` is **tri-state** (`bool?`, `null` = unrecorded — renderers must not show `null` as failure) |
| `:ReasoningStep` | `ReasoningStep` | `id`, `trace_id`, `step_number`, `thought`, `action`, `observation`, `embedding`, `metadata` |
| `:ToolCall` | `ToolCall` | `id`, `step_id`, `tool_name`, `arguments`, `result`, `status`, `duration_ms`, `error`, `metadata` |
| `:Tool` | *(aggregate)* | `name`, `created_at`, `total_calls` |
| `:Extractor` | `ExtractorModel` | `id`, `name`, `version`, `config`, `created_at` — extraction provenance (upstream-parity node) |
| `:ConsolidationRun` | *(audit)* | `id`, `kind`, `ran_at`, `dry_run`, `candidate_count`, `actions_taken` — memory-hygiene audit trail written when a consolidation run is applied (PR #113) |
| `:MemoryReadAudit` | *(audit)* | `id`, `kind`, `memory_id`, `owner_id`, `read_at`, `access_count` — read/privacy audit trail recording long-term memory recall hits, written by `DecayQueries.UpdateAccessTimestamp` (upstream v0.5-compatible) |
| `:Schema` | `SchemaModel` / `EntitySchemaConfig` | `id`, `name`, `version`, `description`, `config`, `is_active`, `created_at`, `created_by` — custom-schema persistence; label + indexes declared by `SchemaBootstrapper`; CRUD via `ISchemaManager` → `Neo4jSchemaManager` (G4, see `docs/schema.md`) |

> **Note:** `SchemaConstants.NodeLabels` defines all 13 labels above. Entity-to-entity relationships use `RELATED_TO` via Neo4j native relationships (not a separate `:MemoryRelationship` node). The `Relationship` domain type maps to `RELATED_TO` relationship properties.

### 4.2 Relationship Types

```mermaid
graph LR
    Conversation -->|HAS_MESSAGE| Message
    Conversation -->|FIRST_MESSAGE| Message
    Message -->|NEXT_MESSAGE| Message
    Message -->|MENTIONS| Entity
    Entity -->|RELATED_TO| Entity
    Entity -->|SAME_AS| Entity
    Preference -->|ABOUT| Entity
    Fact -->|ABOUT| Entity
    ReasoningTrace -->|HAS_STEP| ReasoningStep
    ReasoningStep -->|USES_TOOL| ToolCall
    ToolCall -->|INSTANCE_OF| Tool
    Conversation -->|HAS_TRACE| ReasoningTrace
    ReasoningTrace -->|INITIATED_BY| Message
    ToolCall -->|TRIGGERED_BY| Message
    Entity -->|EXTRACTED_FROM| Message
    Fact -->|EXTRACTED_FROM| Message
    Preference -->|EXTRACTED_FROM| Message
    Entity -->|EXTRACTED_BY| Extractor
    Fact -->|EXTRACTED_BY| Extractor
    Preference -->|EXTRACTED_BY| Extractor
    ReasoningStep -->|TOUCHED| Entity
    Fact -->|SUPERSEDED_BY| Fact
    Preference -->|SUPERSEDED_BY| Preference
    Conversation -->|HAS_FACT| Fact
    Conversation -->|HAS_PREFERENCE| Preference
```

| Relationship Type | From | To | Purpose |
|---|---|---|---|
| `HAS_MESSAGE` | Conversation | Message | Conversation contains messages |
| `FIRST_MESSAGE` | Conversation | Message | Head of linked list |
| `NEXT_MESSAGE` | Message | Message | Message ordering within conversation |
| `MENTIONS` | Message | Entity | Entity mention in message |
| `RELATED_TO` | Entity | Entity | Inter-entity relationships |
| `ABOUT` | Preference/Fact | Entity | Links knowledge to entity |
| `SAME_AS` | Entity | Entity | Entity deduplication |
| `SUPERSEDED_BY` | Fact/Preference | Fact/Preference | Supersession (D7): loser soft-invalidated, points to winner (contradiction resolution / duplicate collapse; both kept, non-destructive) |
| `HAS_STEP` | ReasoningTrace | ReasoningStep | Trace contains steps (with `order` property) |
| `USES_TOOL` | ReasoningStep | ToolCall | Step-to-tool-call link |
| `INSTANCE_OF` | ToolCall | Tool | Links call to tool definition |
| `TOUCHED` | ReasoningStep | Entity | Audit/provenance edge — step read or acted upon an entity (carries `recorded_at`) |
| `HAS_TRACE` | Conversation | ReasoningTrace | Conversation-to-trace |
| `INITIATED_BY` | ReasoningTrace | Message | Trace triggered by message |
| `TRIGGERED_BY` | ToolCall | Message | Tool call triggered by message |
| `EXTRACTED_FROM` | Entity/Fact/Preference | Message | Extraction provenance (source message) |
| `EXTRACTED_BY` | Entity/Fact/Preference | Extractor | Extraction provenance (producing extractor) |
| `IN_SESSION` | ReasoningTrace | Conversation | .NET extension (reverse of HAS_TRACE) |
| `HAS_FACT` | Conversation | Fact | .NET extension |
| `HAS_PREFERENCE` | Conversation | Preference | .NET extension |

### 4.3 Constraints (Implemented in SchemaBootstrapper)

```cypher
CREATE CONSTRAINT conversation_id IF NOT EXISTS FOR (c:Conversation) REQUIRE c.id IS UNIQUE
CREATE CONSTRAINT message_id IF NOT EXISTS FOR (m:Message) REQUIRE m.id IS UNIQUE
CREATE CONSTRAINT entity_id IF NOT EXISTS FOR (e:Entity) REQUIRE e.id IS UNIQUE
CREATE CONSTRAINT fact_id IF NOT EXISTS FOR (f:Fact) REQUIRE f.id IS UNIQUE
CREATE CONSTRAINT preference_id IF NOT EXISTS FOR (p:Preference) REQUIRE p.id IS UNIQUE
CREATE CONSTRAINT reasoning_trace_id IF NOT EXISTS FOR (t:ReasoningTrace) REQUIRE t.id IS UNIQUE
CREATE CONSTRAINT reasoning_step_id IF NOT EXISTS FOR (s:ReasoningStep) REQUIRE s.id IS UNIQUE
CREATE CONSTRAINT tool_call_id IF NOT EXISTS FOR (tc:ToolCall) REQUIRE tc.id IS UNIQUE
CREATE CONSTRAINT tool_name IF NOT EXISTS FOR (t:Tool) REQUIRE t.name IS UNIQUE
CREATE CONSTRAINT extractor_name IF NOT EXISTS FOR (ex:Extractor) REQUIRE ex.name IS UNIQUE
CREATE CONSTRAINT consolidation_run_id IF NOT EXISTS FOR (r:ConsolidationRun) REQUIRE r.id IS UNIQUE
CREATE CONSTRAINT memory_read_audit_id IF NOT EXISTS FOR (a:MemoryReadAudit) REQUIRE a.id IS UNIQUE
CREATE CONSTRAINT migration_version IF NOT EXISTS FOR (m:Migration) REQUIRE m.version IS UNIQUE
```

> **Note:** 13 constraints total — the `migration_version` constraint backs the `MigrationRunner`'s
> `:Migration` bookkeeping nodes, not a domain type.

#### 4.3.1 Schema extensions and the `ext/` migration namespace

A **schema extension** is a named, versioned, **additive-only** schema module (`ISchemaExtension`,
`Schema/Extensions/`), registered in DI unconditionally — the `IMemoryReranker` pattern — and activated
by id through `Neo4jOptions.Extensions`. **The default is the empty set, which is the base schema,
byte-identical.** An unknown id is rejected at startup listing the known ones; a deployment that asked
for an extension and silently ran without it is the failure the mechanism exists to prevent. See
[`docs/extensions/`](extensions/README.md).

Base migrations (`Schema/Migrations/000N_name.cypher`) run first, always. Each *active* extension then
runs its own scripts from `Schema/Migrations/ext/<id>/000N_name.cypher`, recorded under the namespaced
version key `ext/<id>/000N_name`. The scripts are embedded in the `AgentMemory.Neo4j` assembly at build time and read
from there, so every way of installing the package gets them; NuGet does not pass a dependency's content files on, so
files copied next to the application never reached consumers of the `AgentMemory` meta-package.

**Why namespaced rather than a longer linear sequence.** The linear sequence cannot host optional
modules: two independently-written features each correctly claimed `0012` as "next free after 0011",
and a database enabling one and later the other would have had two different scripts fighting over one
key in the unique-constrained `(:Migration {version})` bookkeeping — one silently skipped as "already
applied", leaving an index missing that nothing could report. A base version key never contains `/`, so
the existing `migration_version` constraint keeps covering both namespaces and no new constraint was
needed.

**Schema cost of the system itself: one property.** `(:Migration).extension_id` — null for base, the
owning extension id otherwise. A property on the existing bookkeeping node rather than a new
`(:ExtensionMigration)` label, because `:Migration` is not a domain label (it is absent from
`SchemaConstants.NodeLabels`, so `DotNetSchema.Describe()` never shows it to the parity verifier),
whereas a new bookkeeping label would be the first ever and would surface in the fresh-database label
scans Neo4j-side tooling performs.

**Parity and ownership.** `SchemaParityPolicy.WithExtensions(active)` composes each active extension's
declared `ParityDelta` into an effective policy (a pure function — the shared static policy is never
mutated); `SchemaParityVerifier.Verify` is unchanged, since it already took the policy as a parameter.
`agentmemory schema-check` gains an **owners report**: every non-base shape names its owning extension,
and an orphan — a divergence no active extension declares, or an applied `ext/<id>/…` migration whose
id this binary does not have registered — exits 1.

### 4.4 Fulltext Indexes (Implemented in SchemaBootstrapper)

```cypher
CREATE FULLTEXT INDEX message_content IF NOT EXISTS FOR (m:Message) ON EACH [m.content]
CREATE FULLTEXT INDEX entity_name IF NOT EXISTS FOR (e:Entity) ON EACH [e.name, e.description]
CREATE FULLTEXT INDEX fact_content IF NOT EXISTS FOR (f:Fact) ON EACH [f.subject, f.predicate, f.object]
```

### 4.5 Vector Indexes (Implemented in SchemaBootstrapper)

Vector indexes for semantic search, using cosine similarity with configurable dimensions (default 1536). *(Plan §9.3)*

```cypher
CREATE VECTOR INDEX message_embedding_idx IF NOT EXISTS FOR (n:Message) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 1536, `vector.similarity_function`: 'cosine'}}
CREATE VECTOR INDEX entity_embedding_idx IF NOT EXISTS FOR (n:Entity) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 1536, `vector.similarity_function`: 'cosine'}}
CREATE VECTOR INDEX preference_embedding_idx IF NOT EXISTS FOR (n:Preference) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 1536, `vector.similarity_function`: 'cosine'}}
CREATE VECTOR INDEX fact_embedding_idx IF NOT EXISTS FOR (n:Fact) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 1536, `vector.similarity_function`: 'cosine'}}
CREATE VECTOR INDEX reasoning_step_embedding_idx IF NOT EXISTS FOR (n:ReasoningStep) ON (n.embedding)
  OPTIONS {indexConfig: {`vector.dimensions`: 1536, `vector.similarity_function`: 'cosine'}}
```

> **Note:** A `task_embedding_idx` for `ReasoningTrace.task_embedding` is used by `SearchByTaskVectorAsync` and is created in `SchemaBootstrapper` as part of the standard vector index set.

### 4.6 Property Indexes (Implemented in SchemaBootstrapper)

**28 range indexes** (`SchemaQueries.PropertyIndexes`, in bootstrap order — note `rel_owner_idx` is a **relationship-property** index on the `RELATED_TO` edge):

```cypher
CREATE INDEX conversation_session_idx IF NOT EXISTS FOR (c:Conversation) ON (c.session_id)
CREATE INDEX message_timestamp_idx IF NOT EXISTS FOR (m:Message) ON (m.timestamp)
CREATE INDEX message_role_idx IF NOT EXISTS FOR (m:Message) ON (m.role)
CREATE INDEX message_session_idx IF NOT EXISTS FOR (m:Message) ON (m.session_id)
CREATE INDEX message_session_timestamp_idx IF NOT EXISTS FOR (m:Message) ON (m.session_id, m.timestamp)
CREATE INDEX entity_type_idx IF NOT EXISTS FOR (e:Entity) ON (e.type)
CREATE INDEX entity_name_idx IF NOT EXISTS FOR (e:Entity) ON (e.name)
CREATE INDEX entity_canonical_idx IF NOT EXISTS FOR (e:Entity) ON (e.canonical_name)
CREATE INDEX fact_category IF NOT EXISTS FOR (f:Fact) ON (f.category)
CREATE INDEX preference_category_idx IF NOT EXISTS FOR (p:Preference) ON (p.category)
CREATE INDEX trace_session_idx IF NOT EXISTS FOR (t:ReasoningTrace) ON (t.session_id)
CREATE INDEX trace_success_idx IF NOT EXISTS FOR (t:ReasoningTrace) ON (t.success)
CREATE INDEX trace_kind_idx IF NOT EXISTS FOR (t:ReasoningTrace) ON (t.trace_kind)
CREATE INDEX reasoning_step_timestamp IF NOT EXISTS FOR (s:ReasoningStep) ON (s.timestamp)
CREATE INDEX tool_call_status_idx IF NOT EXISTS FOR (tc:ToolCall) ON (tc.status)
CREATE INDEX schema_name_idx IF NOT EXISTS FOR (s:Schema) ON (s.name)
CREATE INDEX schema_version_idx IF NOT EXISTS FOR (s:Schema) ON (s.version)
CREATE INDEX fact_owner_idx IF NOT EXISTS FOR (f:Fact) ON (f.owner_id)
CREATE INDEX fact_merge_key_idx IF NOT EXISTS FOR (f:Fact) ON (f.subject_key, f.object_key, f.predicate_key, f.owner_key)
CREATE INDEX fact_owner_key_idx IF NOT EXISTS FOR (f:Fact) ON (f.owner_key)
CREATE INDEX fact_predicate_key_idx IF NOT EXISTS FOR (f:Fact) ON (f.predicate_key)
CREATE INDEX entity_owner_idx IF NOT EXISTS FOR (e:Entity) ON (e.owner_id)
CREATE INDEX entity_owner_key_idx IF NOT EXISTS FOR (e:Entity) ON (e.owner_key)
CREATE INDEX preference_owner_idx IF NOT EXISTS FOR (p:Preference) ON (p.owner_id)
CREATE INDEX trace_owner_idx IF NOT EXISTS FOR (t:ReasoningTrace) ON (t.owner_id)
CREATE INDEX rel_owner_idx IF NOT EXISTS FOR ()-[r:RELATED_TO]-() ON (r.owner_id)
CREATE INDEX conversation_archived_idx IF NOT EXISTS FOR (c:Conversation) ON (c.archived)
CREATE INDEX memory_read_audit_kind_idx IF NOT EXISTS FOR (a:MemoryReadAudit) ON (a.kind)
CREATE INDEX memory_read_audit_memory_id_idx IF NOT EXISTS FOR (a:MemoryReadAudit) ON (a.memory_id)
```

**1 point index** (also in `SchemaQueries.PropertyIndexes`, for geospatial entity queries):

```cypher
CREATE POINT INDEX entity_location_idx IF NOT EXISTS FOR (e:Entity) ON (e.location)
```

> **Note:** The five owner-scope indexes — four node indexes (`fact_owner_idx`, `entity_owner_idx`, `preference_owner_idx`, `trace_owner_idx`) plus the `rel_owner_idx` relationship-property index — accelerate the `owner_id` filter applied during scoped vector recall (R1, multi-user isolation). `trace_kind_idx` makes promoted procedures seekable (§3.3.1) and is brought to existing databases by migration `0011_trace_kind.cypher`.

### 4.7 Schema owned by extensions, not by base

Everything in §4.1–§4.6 is the **base** schema: it exists on every database that has run migrations,
whatever a host configured. The registered extensions below declare ownership; registration alone
creates no schema. The existing capability scripts run only through explicit extension migration.
The experimental module ledger has a separate explicit application path and no core scripts.

| Extension | Labels | Relationship types | Properties | Indexes / constraints |
|---|---|---|---|---|
| `procedural` | *none* | *none* | `ReasoningTrace.trace_kind` | `trace_kind_idx` — **base-resident** (migration `0011_trace_kind`), listed in §4.6 |
| `working-memory` | `User` — **adopted from upstream**, not invented | *none* | `User.identifier`, `User.working_memory`, `User.working_memory_built_at`, `User.working_memory_hash` | `user_identifier` uniqueness constraint (upstream's own name) |
| `delta-recall` | *none* | *none* | *none* | 7 RANGE indexes: `fact_created_at_idx`, `fact_invalidated_at_idx`, `fact_valid_from_idx`, `fact_valid_until_idx`, `preference_created_at_idx`, `preference_invalidated_at_idx`, `entity_created_at_idx` |
| `arithmetic` | *none* — a derived fact is an ordinary `:Fact` | `DERIVED_FROM` (Fact → Fact) | `Fact.fact_kind`, `Fact.derivation_key`, `Fact.derivation_operator`, `Fact.derivation`, `Fact.derived_at` | `fact_derivation_key_idx`, `fact_kind_idx` |

| `module-bookkeeping` | `ModuleMigration` | *none* | [SDK ledger properties](extensions/module-bookkeeping.md) | `module_migration_key` composite uniqueness via explicit module application; no core scripts |

Two things this table is saying deliberately. **One new relationship type and one adopted label across
the four memory capabilities** — `DERIVED_FROM` is the only .NET-only edge added, and it is argued for on the
grounds that the staleness cascade needs traversal in a direction a JSON id list cannot serve
(§3.2.10); `:User` *narrows* divergence rather than widening it. And **`procedural` declares no
migration script at all**: its DDL shipped in the base sequence before the extension system existed, so
it declares `BaseResidentMigrations` instead — ownership recorded, script left where it is (§4.3.1).

The `delta-recall` indexes are worth one note, because a reader who knows Neo4j will expect them to be
dead weight: `invalidated_at IS NULL` genuinely cannot use a range index, because a range index stores
no nulls. The delta predicates are the opposite shape — range predicates over **non-null** values
(`invalidated_at > $since`) — which a range index serves directly.

---

## 5. Boundary Enforcement Rules

These rules are inviolable. Violation of any rule is a blocking review finding.

| Rule | Constraint | Rationale |
|---|---|---|
| **B1** | Abstractions MUST NOT reference any NuGet package **except** `Microsoft.Extensions.AI.Abstractions` (approved — D-AR2-1) | `M.E.AI.Abstractions` provides the `IEmbeddingGenerator<string, Embedding<float>>` contract consumed by `IEmbeddingOrchestrator`. It is treated as a near-BCL contract layer with zero runtime coupling. All other Abstractions types remain free of NuGet dependencies. |
| **B2** | Core MUST NOT reference Neo4j.Driver | Orchestration layer is persistence-agnostic |
| **B3** | Core MUST NOT reference Microsoft.Agents.* | Core is framework-agnostic; MAF lives in adapter |
| **B4** | Core MUST NOT reference any framework adapter SDK (Microsoft.Agents.*, SemanticKernel.*, MCP SDK) | Core has zero knowledge of adapters; GraphRAG retrieval lives in the Neo4j package, not in a separate adapter package |
| **B5** | Neo4j MUST NOT reference Microsoft.Agents.* | Persistence layer has no framework knowledge |
| **B6** | Neo4j MUST NOT reference any framework adapter SDK (Microsoft.Agents.*, SemanticKernel.*, MCP SDK) | Persistence and retrieval layer has no framework knowledge; it is consumed by adapter packages, never the reverse |
| **B7** | No adapter may contain business logic that belongs in Core | Adapters are thin translation layers only |
| **B8** | Adapters depend on Core/Abstractions — never the reverse | Dependency inversion; core doesn't know about adapters |
| **B9** | `AgentMemory.Nams` MUST NOT reference any framework adapter SDK, Neo4j.Driver, or any sibling `AgentMemory.*` project | NAMS backend engineering plan Phase 1: an additive, self-contained skeleton kept fully independent of Core/Neo4j internals, so a later phase (the real client adapter) can't casually reach into them instead of going through whatever narrow, backend-neutral contract eventually gets designed |
| **B10** | `AgentMemory.AgentFramework.Nams` MUST NOT reference `Microsoft.SemanticKernel.*`, the MCP SDK, or `Neo4j.Driver`; MAY reference `AgentMemory.Abstractions`/`AgentMemory.Core`/`AgentMemory.AgentFramework`/`AgentMemory.Nams` and `Microsoft.Agents.*` | NAMS backend engineering plan Phase 6 / ADR-9: the Stage-1 MAF/NAMS adapter, isolated in its own package so neither `AgentMemory.Nams` (framework-free) nor `AgentMemory.AgentFramework` (backend-neutral for the direct provider) takes on a dependency the other doesn't need. Unlike B9, `Microsoft.Agents.*` is explicitly *allowed* here — this package IS the MAF adapter |
| **B11** | `AgentMemory.McpServer.Nams` MUST NOT reference `Microsoft.Agents.*`, `Microsoft.SemanticKernel.*`, or `Neo4j.Driver`; MAY reference only `AgentMemory.Nams` | NAMS backend engineering plan Phase 8: the NAMS MCP tool surface, isolated in its own package for the same reason as B9/B10 — `AgentMemory.Nams` can't take on a `ModelContextProtocol` dependency, and this package has no reason to depend on MAF (`Microsoft.Agents.*`) at all. Unlike B10, `Microsoft.Agents.*` IS forbidden here — this package is MCP-only, not a MAF adapter |

**Enforcement:** Code review gates on all PRs, plus automated CI guards — **B1** via `AbstractionsContractGuardTests` and **B2–B6/B8–B11** via `PackageBoundaryGuardTests` (both compiled-reference and `.csproj` scans). These run as unit tests in the CI workflow on every PR. (**B7** — "no business logic in adapters" — remains a review-only rule.)

**Current Verification (as of Gap Closure Sprint + MEAI adoption D-AR2-1):**
- ✅ Abstractions .csproj: one `<PackageReference>` — `Microsoft.Extensions.AI.Abstractions` 10.10.1 (approved, B1)
- ✅ Core .csproj: FuzzySharp + M.E.AI.Abstractions + M.E.DI/Logging/Options (no Neo4j.Driver, no framework SDKs)
- ✅ Neo4j .csproj: Neo4j.Driver 6.3.0 + M.E.DI/Logging/Options (no Microsoft.Agents.*, no MCP SDK)
- ✅ `grep` for `Microsoft.Agents` across `src/AgentMemory.Neo4j/` returns zero matches
- ✅ GraphRAG retrieval (`Neo4jGraphRagContextSource`, `IRetriever`, `VectorRetriever`, `FulltextRetriever`, `HybridRetriever`) lives inside `AgentMemory.Neo4j` — no separate `GraphRagAdapter` package exists
- ✅ `AgentMemory.Nams` .csproj: `Microsoft.Extensions.DependencyInjection.Abstractions` + `Microsoft.Extensions.Options` + `Microsoft.Extensions.Logging.Abstractions` + `Microsoft.Extensions.Http`, zero `<ProjectReference>` elements (B9) — as of Phase 2 it also has a low-level REST client, retry policy, and error model (its own `HttpClient`-based implementation, no dependency on the external `Neo4j.AgentMemory` TCK client), and as of Phase 3 an identity/conversation-resolution subsystem (`INamsConversationStateStore`/`INamsConversationResolver` — a host/Phase-6 extension point for durable, cross-process-safe mapping storage), and as of Phase 4 a recall/context-mapping subsystem (`INamsRecallService` — retrieves and neutrally maps hosted reflections/observations/messages/entities, deliberately unescaped/undelimited/ungated since this package cannot reference the Abstractions/Core/AgentFramework types that gating requires), and as of Phase 5 a post-turn persistence subsystem (`INamsPersistenceService` — a single bulk message write per turn, classified as `Persisted`/`Failed`/`UnknownWriteOutcome`, finally reading the `NamsOptions.PersistenceFailureMode` field that had existed unused since Phase 1), and as of the Phase 10b follow-up an `InternalsVisibleTo` grant to `AgentMemory.Tests.Integration` (mirroring `AgentMemory.AgentFramework`'s identical existing grant) so the live-integration suite can reach the internal `INamsClient.DeleteConversationAsync` — invisible to B9 enforcement either way, since `InternalsVisibleTo` is an outbound grant, not a reference; listed in `eng/release-packages.txt` (mandatory for every `src/*` package)
- ✅ `AgentMemory.AgentFramework.Nams` (Phase 6, new 14th `src/*` package, B10): `NamsMemoryContextProvider` finally wires Phases 3-5's raw, ungated output through the same #92 protections (escaping/delimiting via `AgentMemory.Core.Security.RecalledMemoryDelimiter`/`RecalledMessageRoleGate`, admission via `AgentMemory.AgentFramework.Security.IMemoryContextAdmissionPolicy`, trust-level mapping via a 1:1 cast from `NamsRecallProvenance`) the direct backend already applies
- ✅ `AgentMemory.McpServer.Nams` (Phase 8, new 15th `src/*` package, B11): `nams_recall` (read, always registered by `AddNamsAgentMemoryMcpTools`) and `nams_remember` (write, only registered by the separate, explicit `AddNamsAgentMemoryMcpWriteTools` opt-in) delegate through the public `INamsRecallService`/`INamsPersistenceService` — never a raw `userId`/`workspaceId` model argument, only an opaque, already-resolved NAMS conversation ID. A later pass (PR #154) wired 9 more `INamsClient` operations in as MCP tools, resolving `INamsClient` directly rather than through a new public service (these sit outside the security-gated recall/persistence pipeline above): `nams_entity_graph`/`nams_expand_graph`/`nams_create_entity`/`nams_entity_feedback` (entity graph) and `nams_record_reasoning_step`/`nams_record_tool_call`/`nams_list_reasoning_steps`/`nams_reasoning_trace`/`nams_entity_provenance` (reasoning/provenance) — 11 tools total, tracked deterministically in `NamsMcpToolRegistry`. Deliberately still excluded: `nams_graph_query` (raw Cypher passthrough), gated behind explicit user go-ahead per `INamsClient.ExecuteCypherQueryAsync`'s own doc comment

---

## 6. Relationship to neo4j-maf-provider

The existing `Neo4j/neo4j-maf-provider/dotnet` project is a Neo4j GraphRAG context provider for Microsoft Agent Framework. It is **reference material**, not a dependency for our core packages.

### 6.1 What It Provides

The existing package (`Neo4j.AgentFramework.GraphRAG`) contains:
- `Neo4jContextProvider` — a MAF `AIContextProvider` that retrieves knowledge graph context from Neo4j
- `IRetriever` / `VectorRetriever` / `FulltextRetriever` / `HybridRetriever` — a clean retriever abstraction with production-quality Cypher queries
- `RetrieverResult` / `RetrieverResultItem` — result types for retriever output
- `StopWords` — utility for fulltext query stop-word filtering
- `Neo4jContextProviderOptions` — configuration with index type, embedding generator, retrieval query

### 6.2 What We Reuse (Patterns Only)

We adapt the following **Cypher query patterns** from the retriever layer:

| Pattern | Source | Our Use |
|---|---|---|
| `db.index.vector.queryNodes($index, $k, $embedding)` | `VectorRetriever.cs` | Vector search in Entity, Message, Fact, Preference, ReasoningTrace repositories |
| `db.index.fulltext.queryNodes($index_name, $query)` | `FulltextRetriever.cs` | Fulltext search in Message, Entity, Fact repositories |
| `RoutingControl.Readers` read routing | All retrievers | All read queries routed to Neo4j cluster readers |
| Concurrent search + max-score merge | `HybridRetriever.cs` | Future hybrid search in context assembly |
| Parameterized Cypher queries | All retrievers | All repository queries use parameters, never string interpolation |
| Optional `retrieval_query` enrichment | `VectorRetriever.cs` | Future graph traversal enrichment in repositories |

### 6.3 What We Don't Reuse

| Component | Reason |
|---|---|
| `Neo4jContextProvider : AIContextProvider` | MAF-specific base class; we are framework-agnostic in Core |
| `RetrieverResult` / `RetrieverResultItem` | We have our own typed domain models (Entity, Fact, etc.) with scored tuple returns |
| `IEmbeddingGenerator<string, Embedding<float>>` | Used by the reference project; we use it via `IEmbeddingOrchestrator` in our own packages (MEAI-native, D-AR2-1) |
| `Neo4jContextProviderOptions.EmbeddingGenerator` | Tied to M.E.AI type system — handled natively in our packages |
| `InvokingContext` / MAF lifecycle hooks | MAF-specific; bridged by the AgentFramework adapter (Phase 3 complete) |

### 6.4 How GraphRAG Retrieval Is Bridged (Phase 4 ✅ Complete)

Rather than a separate adapter package, GraphRAG retrieval was internalized into `AgentMemory.Neo4j`:

```
┌──────────────────────┐     ┌──────────────────────────────────┐
│ Core Memory Engine   │     │ AgentMemory.Neo4j           │
│                      │     │   (same package as Neo4j repos)   │
│ IGraphRagContextSource ◄────── Neo4jGraphRagContextSource     │
│   (in Abstractions)  │     │     │                             │
│                      │     │     │ delegates to                │
│                      │     │     ▼                             │
│                      │     │   IRetriever (VectorRetriever,    │
│                      │     │    FulltextRetriever,             │
│                      │     │    HybridRetriever)               │
└──────────────────────┘     └──────────────────────────────────┘
```

This approach:
1. Owns the `IRetriever` interface and retriever implementations directly in the Neo4j package
2. Implements `IGraphRagContextSource` (defined in Abstractions)
3. Uses `IEmbeddingGenerator<string, Embedding<float>>` natively (no external neo4j-maf-provider dependency)
4. Adapts the Cypher query patterns (`db.index.vector.queryNodes`, `db.index.fulltext.queryNodes`) to our schema

### 6.5 Why Internalized Rather Than Separate Package

1. **No upstream dependency needed**: Neo4j.AgentFramework.GraphRAG is MAF-version-coupled (was built for MAF 0.3). Owning the retriever implementations removes that dependency.
2. **Single driver connection**: GraphRAG retrievers and Neo4j repositories share the same `IDriver` instance via DI — no separate connection overhead.
3. **Cohesive Cypher ownership**: Retrieval Cypher patterns naturally belong with the repository Cypher patterns in the same package.

### 6.6 MAF Version Context

The upstream `neo4j-maf-provider` was built for **MAF 0.3** (pre-GA). Our Phase 3 MAF adapter targets the current **MAF 1.23.0** API surface. The reference project remains useful as architectural inspiration but is not referenced as a package dependency.

---

## 7. Test Strategy

*(Spec §2.4, Plan §16)*

| Test Layer | Project | Scope | Key Dependencies |
|---|---|---|---|
| **Unit** | `AgentMemory.Tests.Unit` | Core services, stubs, domain logic, validation | xUnit 2.9.2, FluentAssertions 8.9.0, NSubstitute 5.3.0, coverlet 6.0.2 |
| **Unit (SK)** | `AgentMemory.Tests.Unit.SemanticKernel` | Semantic Kernel adapter (plugin, text search, security options) | xUnit 2.9.2, FluentAssertions 8.9.0, NSubstitute 5.3.0 |
| **Unit (LongMemEval)** | `AgentMemory.Tests.Unit.LongMemEval` | Evaluation-harness seams (`tools/AgentMemory.LongMemEval`) | xUnit 2.9.2, FluentAssertions 8.9.0 |
| **Integration** | `AgentMemory.Tests.Integration` | Repository implementations, schema bootstrap, transaction behavior | Testcontainers.Neo4j 4.15.0 (4.14.0 was the bump during the .NET 10 move that cleared the SSH.NET GHSA), Neo4j.Driver 6.3.0, real Neo4j container |
| **Performance** | `AgentMemory.Tests.Performance` | Hermetic perf gates (query counts, not wall time) | xUnit 2.9.2 |

> **Note:** No `Tests.E2E` project exists — an earlier revision listed one as "Phase 3+", but full-pipeline
> coverage landed as live-Neo4j integration tests and the `AgentWithMemory` end-to-end soak instead.

### Testing Rules

1. Every repository implementation gets **integration tests** before moving to the next repository
2. Every service implementation gets **unit tests** before the service is considered done
3. Integration tests use a **shared Neo4j fixture** (one Testcontainer per test run)
4. Unit tests use **NSubstitute mocks** via `MockFactory` — no real infrastructure
5. Test data seeders provide factory methods for all domain types

### Current Test Inventory

- **Unit tests:** Covering all src packages — domain models, services, repositories, extraction pipeline, entity resolution, MCP tools/resources/prompts, MAF adapter, GraphRAG, observability, enrichment, geocoding, configuration, datetime migration, session strategies, metadata filters
- **Integration tests:** Neo4j connectivity, repository CRUD, schema bootstrap, transaction behavior via Testcontainers
- **Test infrastructure:** Neo4jTestFixture, IntegrationTestBase, TestDataSeeders, MockFactory, Neo4jTestCollection

### Evaluation Instruments

`tools/AgentMemory.LongMemEval` carries durable measurement seams beyond the benchmark runner (results
are documented in [performance results](performance/README.md); only the components are described here):

- **`IProceduralTask`** — the pluggable task contract behind `--procedural-benefit`, with three
  implementations (`ProceduralBenchmarkTask`/rail, `ProceduralIncidentTask`, `ProceduralArchiveTask`)
  and a reachability test suite; task validity rules — including the fifth, "the convention must be
  *arbitrary*, not merely enforced" — live with it.
- **`ProcedureRetrievalPrecision`** (`--procedure-retrieval`) — scores a labelled 12-procedure/20-query
  set as correct/wrong/abstained/missed, never a single accuracy, at embedding-only cost.
- **`AnswerSeed`** (opt-in, via AgentEval 0.21.0-beta) — the answer-path determinism lever (the
  deployment hard-refuses temperature below 1.0), with wiring guarded by `AnswerSeedWiringTests`.
- **Upstream-oracle delegation** — the hand-rolled judge oracle was retired in favour of AgentEval's
  public upstream oracle on measured agreement (commit `64ce51c`, task 28.2).
- **`LongMemEvalTimeGroundedOracleProgram`** — the time-grounded corpus (tg-asof / tg-current /
  tg-prospective) that made prospective memory (§3.2.7) measurable for the first time (task 26.3).
- **Query-formulation arm** (`--query-formulation verbatim`) — exists, opt-in and off by default, and
  **retired as a lever** on this corpus; kept because the instrument, not the treatment, is the asset
  (the experiment is summarized in [the memory map](memory-map.md#87-query-formulation--built-fired-and-retired)).
- **Answer voting** (`--answer-votes N`, default 1 = the historical call byte for byte) — samples N
  answers with distinct seeds and aggregates them, reporting disagreement. Its pre-registered primary
  claim is that the **band narrows** across repeat runs, not that point accuracy rises: on a
  50-question set one question is two points, so a point comparison between two runs is noise wearing a
  decimal.
- **Quote-forcing** (`--quote-forcing`, off by default) — makes the model name the retrieved line it is
  answering from before answering, with an explicit `EVIDENCE: NONE FOUND` escape, because the
  alternative to admitting absence is inventing presence.

> **These last two are answering-side instruments, not memory-layer features.** They live entirely in
> `tools/AgentMemory.LongMemEval` (`LongMemEvalAnswerVote`, `LongMemEvalQuoteForcing`) and have **no
> presence in `src/`** — no option, no service, no shipped package changes behaviour because of them.
> They are listed here so a reader who has seen the measurement work knows where they are, and knows
> they are not something a consuming application can turn on.

---

## 9. Package Dependency Reference

**Added:** 2026-04-17
**Author:** Jose Luis Latorre Millas

> **Note (2026-08-15):** This section predates the **NAMS package trio** (`AgentMemory.Nams`,
> `AgentMemory.AgentFramework.Nams`, `AgentMemory.McpServer.Nams`, shipped with NuGet 1.3.0 — see §3.5
> and B9–B11 in §5). The isolation reasoning below still holds for the 11 direct-backend packages it
> analyzes; the NAMS packages follow the same firewall philosophy (each isolates its own dependency:
> the hosted-backend REST client, the MAF SDK, the MCP SDK) but are deliberately not redrawn into the
> tables and diagrams here.

### 9.1 Package Dependency Isolation Audit

Each package exists to prevent a specific unwanted transitive dependency from reaching consumers who don't need it. The following table shows what each package adds to the dependency graph and why that isolation matters.

| # | Package | Key External Deps | Depends On (Project Refs) | Isolation Justification |
|---|---|---|---|---|
| 1 | **Abstractions** | M.E.AI.Abstractions (for `IEmbeddingGenerator`) | — | **Foundation stone.** Contract package. Every other package references this. Minimal dependencies — only what is required for core domain contracts. |
| 2 | **Core** | FuzzySharp, M.E.AI.Abstractions, M.E.DI/Logging/Options | Abstractions | **Orchestration without infrastructure.** Services, entity resolution, extraction pipeline coordination. No driver, no framework. Consumers who only need in-memory stubs never touch Neo4j.Driver. |
| 3 | **Neo4j** | Neo4j.Driver 6.3.0 | Abstractions, Core | **Driver firewall.** The *only* package that references Neo4j.Driver. Also contains GraphRAG retrieval (`Neo4jGraphRagContextSource`, retrievers). |
| 4 | **Enrichment** | M.E.Http, M.E.Caching.Memory | Abstractions | **HTTP isolation.** Wikimedia/Nominatim enrichment requires HttpClient infrastructure and caching. Consumers who don't need external entity enrichment don't inherit these. |
| 5 | **Extraction.AzureLanguage** | Azure.AI.TextAnalytics 5.3.0 | Abstractions | **Azure SDK firewall.** Azure.AI.TextAnalytics pulls Azure.Core, Azure.Identity, and their transitive graph. Users of LLM extraction should never see these. |
| 6 | **Extraction.Llm** | M.E.AI.Abstractions | Abstractions, Core | **LLM extraction alternative.** Uses IChatClient for structured extraction. Separated from AzureLanguage so users choose one backend without pulling the other. |
| 7 | **AgentFramework** | Microsoft.Agents.AI.Abstractions 1.23.0 | Abstractions, Core | **MAF firewall.** Non-MAF users (MCP hosts, standalone apps) should never see Microsoft.Agents.* in their dependency tree. |
| 8 | **SemanticKernel** | Microsoft.SemanticKernel 1.80.1 | Abstractions, Core | **SK firewall.** SK-specific integration layer — only SK users pay this cost (the full SK package, not just contracts). |
| 9 | **McpServer** | ModelContextProtocol 1.2.0, M.E.Hosting | Abstractions | **MCP SDK firewall.** Only relevant for MCP server deployments. Library consumers never inherit MCP protocol overhead. |
| 10 | **Observability** | OpenTelemetry.Api 1.15.3 | Abstractions, Core | **OTel opt-in.** Observability is additive, not mandatory. Consumers who don't export traces shouldn't reference OTel. |
| 11 | **Analytics** | *(no new NuGet dep — GDS is a server-side Neo4j plugin)* | Abstractions, Neo4j | **Optional GDS analytics.** PageRank + Louvain community detection over the entity `RELATED_TO` graph. Opt-in; degrades to a graceful no-op when the GDS plugin is absent. The only extension package that references Neo4j (issues Cypher on the same driver). |

### 9.2 Dependency Graph (Simplified)

```
                        ┌─────────────────────┐
                        │    Abstractions      │  ← M.E.AI.Abstractions only
                        └──────────┬──────────┘
                                   │
                    ┌──────────────┼──────────────┐
                    │              │              │
              ┌─────▼─────┐  ┌────▼────┐   ┌────▼──────────────┐
              │   Core     │  │Enrichmt │   │ Extraction.Azure  │
              │ (FuzzySharp│  │ (HTTP,  │   │ (Azure.AI.Text)   │
              │  M.E.AI)   │  │ Cache)  │   └───────────────────┘
              └─────┬──────┘  └─────────┘
                    │
        ┌───────────┼───────────┬───────────────┐
        │           │           │               │
  ┌─────▼─────┐ ┌──▼────────┐ ┌▼────────────┐ ┌▼──────────────┐
  │   Neo4j   │ │ Extract.  │ │AgentFramework│ │ Observability │
  │(Neo4j.Drv)│ │   Llm     │ │(MS.Agents)  │ │(OTel.Api)     │
  │ +GraphRAG │ └───────────┘ └─────────────┘ └───────────────┘
  └───────────┘

  ┌──────────────┐   ┌──────────────┐   ┌──────────────────┐
  │SemanticKernel│   │  McpServer   │   │    Analytics     │
  │(SK.Abstract.)│   │(MCP SDK +   │   │ (→ Neo4j; opt-in │
  └──────────────┘   │ Hosting)     │   │  GDS PageRank /  │
                     └──────────────┘   │  Louvain)        │
                                        └──────────────────┘
```

### 9.5 Consumer Use-Case Matrix

| Use Case | Packages Required | Package Count |
|---|---|---|
| **Library consumer (read/write memory)** | Abstractions + Core + Neo4j | 3 |
| **+ LLM extraction** | + Extraction.Llm | 4 |
| **+ Azure extraction** | + Extraction.AzureLanguage | 4–5 |
| **+ Entity enrichment** | + Enrichment | 4–6 |
| **MAF agent integration** | Abstractions + Core + Neo4j + AgentFramework | 4 |
| **Semantic Kernel integration** | Abstractions + Core + Neo4j + SemanticKernel | 4 |
| **GraphRAG retrieval** | Abstractions + Core + Neo4j (GraphRAG built-in) | 3 |
| **MCP server deployment** | Abstractions + Core + Neo4j + McpServer | 4 |
| **+ Observability** | + Observability (additive to any above) | +1 |
| **+ GDS analytics (PageRank / communities)** | + Analytics (additive; requires Neo4j + GDS plugin) | +1 |

---

## 10. DateTime Storage — Native `datetime()` (Completed)

**Added:** 2026-04-17 (analysis) | **Completed:** Gap Closure Sprint Wave B (G1)
**Author:** Jose Luis Latorre Millas

### 10.1 Completed State

All timestamps are stored as **native Neo4j `datetime()`** values via the `Neo4jDateTimeHelper` utility class. All 7 Neo4j repositories use this approach. A backward-compatible reader gracefully handles both ISO-8601 strings and native datetime values during any transition period.

**Domain model types:** All timestamp properties use `DateTimeOffset` (correct .NET practice). The conversion at the serialization boundary uses `ZonedDateTime` from Neo4j.Driver 6.3.0.

### 10.2 Benefits Realized

| Benefit | Status |
|---|---|
| **Correct temporal ordering** | ✅ Neo4j native `datetime()` supports `>`, `<`, `duration.between()` natively |
| **Temporal query support** | ✅ Enables Cypher temporal functions: `duration.between()`, `date.truncate()`, etc. |
| **Schema consistency** | ✅ All repositories use the same approach — no more mixed ISO string / native datetime |
| **Neo4j Browser UX** | ✅ Native datetime renders properly in Neo4j tools |

### Bounded coding evidence delivery

The optional coding-host `evidence` configuration adds preview/expansion over existing retrieval
and scoped repository/history services. Its private receipt cache stores selected IDs only; it does
not reuse diagnostics as authorization. Expansion validates owner/project/session, current validity
and parent/source links, with item, JSON-body byte and deadline limits. No schema, core dependency,
new router or native injection change. Off adds no services/cache/tools/reads and preserves existing
wire bytes. See [contracts and limitations](coding-service.md#optional-evidence-preview-and-expansion).


### Experimental module migration sources

The held `AgentMemory.Extensibility.Neo4j` adapter can inspect embedded migration sources as PE data;
no implementation assembly is loaded. A shared bounded resource reader keeps metadata bounds checks
consistent with portable manifest discovery. Cypher tokenization remains in the storage adapter.
An internal compiler shares pure SDK namespace rules and additive lint, validates exact schema shapes
and bounded scoped backfills, and collects ordered steps and ownership claims without database calls.
Explicit handwritten execution shares that compiled plan. Exact database assessment rejects foreign
or equivalent shapes; each backfill commits atomically with durable statement progress under the
SDK migration lock. DDL commits separately and resumes through its reserved hash and exact shape.
The existing constructor remains generated-only; a four-argument overload accepts authorized scripts.
No constructor or registration runs migrations. The non-packable CLI now consumes bounded, frozen
profile/manifest/assembly sources and invokes the same migrator. Whole-profile validation precedes
store projection; assembly metadata inspection executes no module code. Explicit target-host feature
declarations are not capability probes. Published core packages gain no held-SDK dependencies. See
[embedded migration source discovery](extensions/modules.md#embedded-migration-source-discovery).


### Persisted-turn observer boundary

Derived Agent Framework adapters can opt into `OnTurnPersistedAsync` through
`ObservesPersistedTurns`. The base provider owns storage and publishes an immutable source projection
only after successful nonempty message persistence. Observers receive actual IDs and stored content;
they do not repeat storage or infer provider-ID mappings. Observation defaults off with no callback,
source projection or extra clock read. Callback failure does not prevent core extraction; cancellation
propagates. Owner claims still require the observer's real isolation policy. Scheduling and module
activation are not granted by this hook. See [the seam contract](extensions/modules.md#persisted-turn-adapter-seam).


The experimental Agent Framework module adapter now has explicit
`AddAgentMemoryFrameworkModuleIngestion` activation. Its scoped handler consumes the base provider's
persisted-turn seam; neither Core nor the base adapter depends on the module SDK. Queued ingestion
reuses `IBackgroundExtraction`, captures scalar sources and a fixed factory, and restores application
and owner in a fresh scope before resolving the pipeline. Registration is off by absence: no callback,
projection or module pipeline resolution. Static bindings do not implement runtime-set leases.
Module reads default to current/system-time snapshots. Explicit history selection requires one key,
retains invalidated versions and uses fixed creation-time/numeric-version order. A system-time pin
bounds version creation and anchor resolution; retained invalidation timestamps remain audit metadata.
History is a read selection, never a flag that disables versioned writes. Default selection is omitted
from canonical manifest serialization to preserve existing composition fingerprints.

Typed runtime view arguments can only narrow a declared view by key, outgoing relationship target
or result limit. The shared reader validates declared relations and resolves both link and requested
identity under the same record-owner/shared scope and clock before applying the result limit; no
application-specific Cypher or post-filtered limited lists are required. Existing view calls retain
their original query; default hosts still do not activate modules.

Declared-view contributors share `ModuleViews` and preserve resolved scope and typed omission outcomes;
an explicit per-request argument selector can narrow a view without replacing resolved scope or
copying the contribution path. Null selection is NotApplicable and performs no read;
module text still crosses the existing host admission boundary.

### Module host capability inspection

The explicit experimental `ModuleHostProfileResolver` validates profile metadata before inspecting
trusted per-store DI bindings. It checks History registration, effective reminder options, and schema
support separately for each store and service key. The Neo4j adapter owns its runner-registration
probe; SDK logic knows only the module-store contract and the adapter probe interface. All capability
failures discard the complete candidate set. Constructors for module/store/runner services and database
queries are outside this check. A capability result is neither migration readiness nor authorization
to activate code. The SDK adds only the options package for this check, not a Core or storage dependency.
See [module capability checks](extensions/modules.md#effective-host-capability-checks).

Native module time selection is an adapter-owned session concern. `WithModuleReadTime` persists
explicit system/valid-time selections; `ExtensibleMemoryContextProvider` maps them into the shared
compiler request after restoring owner/store scope. It neither adds owner authority nor changes core
recall or write clocks. Invalid serialized state refuses module compilation, and the no-module path
returns before reading those keys. [Contract](extensions/modules.md#native-session-read-times).


### Experimental module ingestion diagnostics

`ModuleIngestion` owns ingestion/replay activities on the existing Abstractions diagnostics source.
It snapshots the resolved manifest version with each provider binding and tags existing outcomes;
it does not recalculate admission or introduce a second write policy. Replay never invokes providers.
Empty/denied/unselected paths perform no trace work; no-data sampling avoids telemetry-only counts.
The SDK depends on no observability exporter and installs no source or listener. Identity is metadata,
not publisher trust or a live-set lease. [Span fields and limits](extensions/modules.md#module-ingestion-telemetry).
Explicit resolution-bound `ContextCompiler` construction freezes owned contributor descriptors and
versions before invocation; compile/contribute spans use the same diagnostics source. Legacy DI uses
an explicit four-argument factory so an ambient resolution cannot change its behavior. The bound
registration is explicit and scoped, and installs no global catalog. Core-only/excluded paths emit
no module activities. [Compiler contract](extensions/modules.md#module-compiler-telemetry).
`ModuleMigrator` traces set-level planning/application and actual owned steps separately, preserving
shared-ledger attribution, durable-intent execution and repeat no-op behavior. No new schema or
migration operation is introduced. [Migration contract](extensions/modules.md#module-migration-telemetry).
Native trace acceptance remains separate work.


The supported Agent Framework admission seam also permits two-stage item handling:
`AdmitMemoryItem` returns an immutable provider/category-bound decision; `RenderAdmittedItems`
escapes a selected subset without re-evaluating the policy. The existing direct rendering path
reuses the same admission/wrapping functions without allocating two-stage items. This permits
admission before optional judging and exact byte measurement, without publishing mapper internals,
granting SDK friend access, or enabling a gate from DI alone.
[Contract and current limits](extensions/modules.md#admission-before-module-selection).


Resolution-bound module compilation also validates returned contributor/section identities against
the frozen descriptor and stamps a metadata binding. Typed item provenance carries stored version
and source references without granting authority. Explicit bounded candidate projection uses this
binding; legacy/core rendering and judge activation are unchanged. No framework, gate provider or
Neo4j dependency is added to the SDK. [Contract](extensions/modules.md#bound-module-candidates-and-provenance).


Explicit module selection is framework-independent: the SDK consumes compiler-bound candidates,
requires host admission/rendering, and optionally calls the existing IMemoryGate abstraction.
It deduplicates record identities, retains origins, validates complete keyed decisions and applies
whole-item/exact UTF-8 allowances. Stage receipts distinguish admission and actual judge attempts.
Core context stays opaque. Native activation requires explicit registration; host scope ownership
and in-flight draining must precede timeout returns. [Contract](extensions/modules.md#explicit-module-selection).


`AddAgentMemoryFrameworkModuleSelection` composes that SDK selector with the actual native provider.
A scoped ModuleTurnSelection lazily resolves the configured gate and optional result observer under
the application and compiler-resolved owner scope. The renderer retains provider-bound admission
decisions and reuses the existing wrapper; core messages/tools remain opaque and unchanged. Existing
constructor signatures and opt-outs are preserved. Observer failures do not discard selected content.
This static wiring does not own draining service scopes or implement deadline return/unload safety.
[Configuration and validation scope](extensions/modules.md#native-module-selection-registration).

### Evidence-based identity (delivery in progress)

The identity contracts separate original observations, candidate signals, host assertions,
identity interpretations and decision-owned Fact-role support. Abstractions contains the
framework-independent seams IIdentityCandidateProvider, IIdentityContextProvider,
IIdentityAdjudicator, IIdentityEvidenceRepository and IIdentityDecisionRepository, without graph
transport dependencies. The [implementation status](evidence-based-identity-implementation.md)
records exact source snapshots, test counts and unfinished gates.

Core's per-type policy uses supported calendar values, explicit host keys, backed aliases,
semantic kinds and namespaces. Fuzzy/vector/context scores select review candidates; their
scores cannot establish identity. Hard type, calendar, key, namespace and scope contradictions
veto confirmation. Unknown or incomplete evidence remains conservative. Calendar-day equality
uses a finite documented grammar, including ranges; surrounding whitespace cannot bypass it.
Stored literal words remain unchanged and historical corruption is not repaired automatically.

Identity ingestion is wired behind explicit IdentityResolutionOptions.Enabled configuration and
the migrated [identity-evidence extension](extensions/identity-evidence.md). Construction requires
bounded candidates, the enabled schema and atomic scoped storage. Disabled remains the default:
its identity backends, host factories and model services are not resolved or called, and it adds
no identity queries or prompt changes. The existing default resolver retains the separate
calendar-integrity correction.

An optional scoped IIdentityContextProvider supplies independently substantiated keys, kinds
and provenance-bearing name namespaces before candidate reads, outside the write transaction.
It receives frozen source/mention snapshots and the effective owner scope. Extractor attributes
never become verified keys automatically. Invalid assertions or provider failures reject the
unacknowledged ingestion; the source remains replayable. Host evidence does not rekey an original
observation. Input/mention/candidate/context and serialized payload bounds are explicit.

Embedding and planning precede the transaction. The enabled ingestion owns its outer boundary;
starting inside a caller-owned write transaction is rejected before extraction/model work.
Sorted owner/shared scope mutexes precede writes. Infrastructure rows are established separately;
a callback-owned scope lease lets repositories reuse held locks without widening or borrowing
an expired transaction. Only pre-callback acquisition can retry, at most three times. A callback,
unknown commit acknowledgement or unknown rollback is not automatically replayed.

New Facts, observations, decisions, immutable initial revisions and returned-Fact-ID/role support
commit together. Same-surface ambiguous mentions remain separate and receive no guessed endpoint
binding. Original subject/object strings are retained and confirmed targets are not upserted.
Initial new/pending observations index eligible host assertions on the same Neo4j runner and scope
locks, atomically with the decision/facts. Confirmed targets and replay do not receive those
initial assertion writes. Incomplete calendar declarations remain in receipts without inventing
a concrete calendar lookup key.

Optional writer-named closings run as a separate best-effort follow-up after the confirmed core
commit. Failure/cancellation can leave new Facts committed and older Facts live. Missing commit
acknowledgement does not start that follow-up; callers retry stable source keys.

Reserved owner storage keys escape a leading asterisk by adding one asterisk; shared remains
one asterisk and ordinary owner keys are unchanged. Apply 0012_reserved_owner_storage_keys for
existing reserved-owner data. Shared reads require null owner_id; foreign pre-upgrade collisions
fail closed. Native owner stamps and the repeatable extension upgrade allow scoped erasure of
owned identity rows. Neither migration can reconstruct historically mixed provenance.

The LLM package has explicit lazy dedicated-client registration, AddIdentityAdjudication,
with bounded in-flight calls and asynchronous draining of host-owned clients. It does not enable
identity or reroute extraction. Its supported-runtime matrix and latest full-root qualification
are verified at their registration snapshot (521 cases per runtime and 7,909 root cases, zero skips).
Core invocation/shared ingestion budget, typed receipts and fresh source/candidate persistence
now pass 7,935 root units, 547 focused cases per runtime and 249 real-store consumer cases after
review corrections. Review/revocation, RELATED_TO endpoint ownership, event-place/presence
expansion and final combined/model-quality acceptance remain unfinished.
No release/default rollout or complete reversibility follows from the accepted initial increments.


### Explicit identity review boundary (under qualification)

`IdentityReviewRequest` is a separate host-authorized operation from initial ingestion and
optional model adjudication. Its expected version, stable operation ID and owner-scoped
request hash protect against lost updates and duplicate application. `ReviewAsync` atomically
updates only decision-owned support and appends an immutable revision; `GetHistoryAsync`
offers bounded newest-first inspection. No model runs in the transaction. `LatestReview`
is generated by the backend and cannot be injected through an initial decision payload.

Human/service confirmation still passes fresh type, value, key, owner and liveness checks.
Similarity cannot authorize calendar equivalence. Revocation returns support to the original
observation without deleting another decision's support or legacy graph edges. The host is
responsible for authenticating and authorizing the actor named in the audit receipt.

When a confirmation moves or is revoked, the Neo4j review transaction also checks the previous
owned target's cached spellings after moving its bindings. It withdraws only the spellings this
decision contributed that lack support from a remaining binding or another current confirmation.
An initial confirmation can exist without a fact or a target edge, so this check also consults
current decision records in the owner's scope. A review can scan that owner's merged entities
and current confirmations. It follows copied spellings through successive same-owner merges.
Ordinary reads do no additional work.

The first backend passes129 Neo4j decision/ingestion cases, including subsequent writes,
rollback and concurrency. Both later stale-proposal regressions now pass with the correction; portability and final relevant consumer qualification remain open.


### Event details through decision-owned support

`RecallOptions.EventDetails` is an opt-in live recall capability, off by default. After date-window,
upcoming and overlap selection, it takes at most10 dated seed facts and follows their current
`HAS_IDENTITY_BINDING` / `DECIDED_BY` / `RESOLVES_TO` support to live `EVENT` entities. One scoped
read considers at most20 event identities and returns at most `MaxEventDetailFacts` additional facts
(default8, maximum64). It does not traverse `POSSIBLE_SAME_AS`, generic `ABOUT`, names, people or
locations to guess that two events are equal. Closed facts and retired events are excluded.

Details such as Córdoba or required physical presence need no date of their own. They must already
have explicit fact-role support for that event; missing extraction/binding evidence is not invented.
This increment does not expand undated relationship-only claims or infer an event from words buried
inside a sentence. The representative model cases will measure this coverage and any required fix.

Extra facts enter `RelevantFacts` without invented vector scores, are de-duplicated against the date
sections, respect the latency allowance and share the existing total context budget. `MaxFacts=0`
or a zero detail cap suppresses the read. Point-in-time recall rejects the live-only option explicitly.
An unsupported backend rejects requested use instead of returning silent success. Neo4j requires
the enabled and migrated `identity-evidence` extension. No new schema shape is introduced.

The implementation compiles on .NET8/9/10 and has focused unit plus actual Neo4j qualification.
The physical-event model case proves the native hop; conservative Pending identities can omit
details. See [current evidence and limits](evidence-based-identity-implementation.md).

### Identity portability boundary

Full identity export/import is a separate follow-up. The Neo4j owner data service rejects
`agentmemory-export/1` export **and** import whenever `identity-evidence` is enabled, including empty
owners, before database or embedding work. A per-owner check followed by writes would race with
concurrent identity ingestion. With the extension disabled the legacy format and its queries remain
unchanged; callers must not remove the extension to export an identity-bearing store through that
older format. Owner erasure remains supported. This is an explicit compatibility limit, not lossless
identity portability or protection provided by older clients that do not know the extension.

### Writer event-reference option

In event-identity mode, a relationship expression that becomes a statement fact can supply an
implied reference for an exact fact endpoint. The writer checks existing explicit references and
ordinary fact references first. The additional check uses the operation's own quote and existing
stored-name safeguards. A name must fit inside the quote with word boundaries in the original
message. It cannot infer an identity from part of a phrase. Separately, optional
unresolved-mention recording can retain two distinct full names in separate source spans despite
a shared name word. This creates review evidence only.

On the existing `memory.extract.resolution` activity the optional scan records integer
counts under `identity.unresolved_mention`. On a successful turn, `inputs` equals kept
records by origin plus `self`, `no_span`, `covered`, `no_fit`, `too_long`, `no_name_evidence`,
`duplicate` and `capped`. Zero counts are omitted. An enabled scan with no proposals
increments `empty`. Exclude failed reads from this reconciliation. The counts describe
proposals entering the recording step and cannot identify names the writer missed.

**Identity support after a repeated fact.** Neo4j can keep a fact's ID when the same
owner writes the same triple again. The new assertion supplies the current source IDs.
On creation a binding records only the sources shared by the fact and the decision.
Review can rewire a historical binding, but cannot refresh its proof. For a read to use
that binding, its source list must be nonempty and every listed source must still occur
on the fact. Older bindings sometimes list the entire decision context. A partial match
cannot establish which turn supported the fact, so the reader skips it. This can reduce
recall until the fact is bound again with current evidence.

**Contested names.** With `ResolveContestedNames` enabled, the lookup needs one
holder record per candidate on the name page. If a candidate disappears or returns
more than once, the resolver skips that name. It can still resolve other names with
complete evidence from the same read.

**Requiring a supported action.** For a question seeking one present action,
`PersonActionOnly` replaces normal person expansion with a bounded evidence
check after search, reranking and budgeting. It requires live person details
and an owner-only scope. A direct answer needs one current subject fact for
the requested verb. A positive related allowance also permits one verified
role and its answer together. The same store check validates both bindings.
The reader matches the entire subject, including either a possessive or
“the role of NAME”. It recognizes simple “what does” questions and limited
embedded forms such as “Do you know what NAME teaches?”. A trailing “now”,
“currently”, “nowadays”, “at present” or “these days” qualifies the request.
The reader removes the time phrase only from its internal action lookup.
Ordinary retrieval still sees the complete question. This check does not
infer what someone is doing at this instant. It cannot determine
the meaning of arbitrary paraphrases or withdrawals written in prose.

A display name spelling out a role cannot stand in for the relationship.
With ranked verification enabled, a full name, its role and a nearby
activity inside a longer request can flag a ranked pair for the same
check. Both the role and an apparent answer must already be in the
results. The check can withhold an unsupported match. It cannot retrieve
a missing answer, apply priority or infer extra constraints from the
rest of the question. It handles a possessive or “the role of name”
and a single intervening adverb. Other wording can escape this check.

On the current owner-only verification path a complete request such as
“Could you remind me what Jo Patel's mentor teaches?” can instead use
the normal role and action proof. A generic object such as “which things”
can introduce the question. A specific item or a longer claim cannot
authorize that lookup. Without a recognized activity, an explicit ranked
role matching the full source name can trigger one bounded name check for
the holder's ranked actions. The reader withholds ambiguous actions when
two people share the holder's name, the directory is incomplete, the
lookup fails or its deadline expires. Caller cancellation still propagates.
An independent mention of the holder's name prevents this fallback.
For this ambiguity check, full source names can differ in accents or
horizontal spacing. Punctuation and sentence breaks still matter. The
reader folds a copy of the role phrase only to locate a possible conflict.
This spelling comparison cannot authorize a fact or a relationship lookup.
If another part of the question names one of the returned activities,
only matching activities enter this check. A verb far from the role can
narrow what to verify but cannot identify the actor or add an answer.
The relationship and other people's hits keep their positions relative to
one another. It can miss aliases, names absent from the directory or a
relationship omitted by ranking. This check never adds facts.

The reader counts ordinary facts and action additions together against
`MaxFacts`. A direct action needs one remaining slot. A relationship
and action need two, or one if exactly one ranked hit already supplies
either side of the pair. Unrelated hits can precede or follow it. A ranked
action must name the holder exactly. The reader still starts at the person
in the question and follows the independently verified relationship. The
corresponding graph read must return the same live owned fact as search,
including the same triple, source IDs, confidence, trust level and dates.
The reader verifies both bindings and the current action before appending
the missing fact. Every ranked fact keeps its place and score. A duplicate,
an expired or out-of-scope hit, or another hit naming either person as its
subject or object under a known spelling prevents this addition.
On either action-only route through a relationship, the final binding
query returns one copy of the relationship without its embedding alongside
the ordered details. If the owner, triple, source IDs, confidence, trust level,
creation time, dates or their precision differ from the person lookup, no detail
is added. In that same query Neo4j checks claims under the same owner
for both people, using up to 64 canonical subject keys from the name page.
A recognized withdrawal on a current claim can veto the action even if
the withdrawal has no binding and leaves the original role untouched.
The reader also abstains on another current claim for the source's role
or an unverified claim that could answer the action for the holder. It
checks the two sets of subject spellings separately. If the names, aliases
and recorded binding spellings in the final read no longer reproduce the
same set for each person, it abstains. That includes incomplete legacy
data or a list of more than 64 aliases or recorded spellings. Both facts
must still be current when the read returns. These spellings can only
veto an addition. Shared names and unrelated
negative claims can therefore suppress a valid answer. The reader abstains
on more than 64 records across those keys including history, or a current
predicate that is missing, empty after normalization or over 128 characters.
This costs no extra round trip. The separate reads do not lock the evidence
or make the whole context a transactional snapshot. A later write, an
unknown spelling or an unrecognized withdrawal can still escape the check.
The original search results are preserved.

The option abstains on incomplete or conflicting evidence, including a full
detail page, ambiguous names, recognized withdrawals and competing answers.
It skips enrichment on mixed dated results, namesake filtering or judging,
fan-out and truncated contexts. Existing search results and messages remain,
including any unrelated or outdated material they already contain. It uses
the same bounded name and detail reads and at most one related read, with no
extra model call. No extra reads, filtering or prompt changes occur by default.

**Withheld activity pairs in current chat.** A ranking tie can withhold two
different activities without proving either one false. With
`RecallOptions.OmitUnverifiedActivityPair` enabled, strict owner-only
person action recall can also omit both literal endings from recalled chat.
It requires the exact named family relationship on the ranked page, the
requested verb, two excluded objects for its holder, no third answer and
no graph additions. The question must specify one activity. This is a
context policy. It never authorizes a link, update or withdrawal.

With diagnostics enabled, the operation sets
`RelevantFacts.Diagnostics.UnverifiedActivityPairOmitted` only after
the owned copies have been shortened. It records an assembly decision
before downstream gating. A later gate may remove an excerpt. The
signal does not imply a shared identity, a contradiction or an empty
store. It adds no query, model call or prompt text and is omitted from
the default JSON representation when false.

With both options on, the same checks can run when a turn contains
the full name and literal activity ending but the subject cannot be
isolated for an excerpt. If only the relationship verifies and both
owner copies match, the assembler leaves both turns intact and sets
`RelevantFacts.Diagnostics.UnverifiedActivityPairVisible`. Neither flag
is a safety certificate. A missing source, changed ending or failed
verification leaves both flags false. A later gate can still remove a
message. Without diagnostics, the additional check is skipped. The
visible flag is absent from the default JSON representation when false.

The check runs on the final message page after withdrawal processing,
before projection and any downstream gate. Each activity must cite a
different whole user turn on the combined recent and relevant page.
Each turn must occur at most once per section. The two sections can
have different budgets, including zero. A split pair qualifies. A lone
citation does not. Every visible copy must agree with the original user
turn on ID, text, timestamp, session and conversation. Keep the
originals on a tool turn, a quoted current request, a disagreement,
an incomplete range or a nonliteral ending. Source quote projection,
namesake filtering and historical reads exclude this policy. The live
check resubmits the relationship and both removed activities together.
Only a successful response with the unchanged relationship alone qualifies.
A timeout, error or evidence for either action preserves both messages.
Recheck both unmodified user turns against the most recent 32 messages
in the owner's session, even on legacy chat paths. Require the exact
conversation, current text and time, and reject a disputed parent.
The check compares the recalled copies and literal spans. It cannot
authenticate a past version of a source that is no longer verifiable.

The output copies replace each trailing verb and object with an ellipsis
and clear their embeddings. They retain message identifiers, order and
the preceding words. No freed space admits another fact. Stored messages,
working memory, independently supplied history and other sections remain
unchanged. A gate using the resulting page receives the excerpts. This
can withhold a useful correction as well as an obsolete statement. The
option defaults off with no additional queries or prompt changes. When
enabled it can add one bounded live check of three facts and one
owned message read.

**Verifying the sources of a selected action.** With current, owner-only
person action recall, `VerifyPersonActionSources` can extend
`VerifyRankedPersonActions` to the final set of person facts. This
includes graph additions, the directly verified hit and activities
selected through a relationship. A role can be missing from the ranked
page even when an activity on that page belongs to its holder.

When no facts rank, the named person's newest details can fill the page
before the requested relationship appears. For an explicit single-action
question about one known role, require one uniquely named and confirmed
source, a person page of at least two, and room for both facts. Keep
the ordinary page and its negative evidence. If it contains no usable
route, one additional read follows the source's subject bindings. Reject
overflow before filtering, at the 65th binding. Require a single live
candidate for the exact canonical role and reapply the whole question
and name checks. The lookup cannot authorize an answer by itself.

On either full-page path the related action read still checks competitors
and withdrawals across both endpoints, including claims with no binding.
Recheck names after a successful read, then verify the selected sources.
An approved group still needs its post-vote proof. This fallback leaves
ranked hits, direct requests, literal object constraints, broad requests
and additive mode alone. An exhausted latency budget withholds the pair.

On a recognized family question with a specific activity verb, a full
ranked page can hide an unfiled role. For example, the reader may know
what Lee Chen repairs without knowing whether Lee is Dana Page's sister.
If the graph added nothing, check remaining full-name activities for the
requested verb whose exact relationship did not survive the ranked
source check. Look up the owner's current directed relationship. Use
the whole source name and the known spellings of that role. A matching
spelling can require a check. It can never authorize a join or fill a slot.

One discovery read can cover up to 64 ranked candidates. With a matching
relationship, run the live decision and cited-source checks on both ends
and the action in one batch. The role's object and the action's subject
must resolve to the same person. Losing either proof withholds the
matching activity. A missing relationship leaves the original ranked
result intact. If discovery exceeds the bound, fails or times out, all
matching-verb candidates in the check can be withheld, including an
unrelated one. Caller cancellation still propagates. This check never
changes a direct question, the stored claims or the conversation text.

On the strict route the reader also recognizes an English object
question inside a request such as “Do you know what it is that Dana
Page repairs?” and a generic question such as “What kinds of things
does Dana Page's sister repair?” Preserve the whole subject and use the
same owner, name, relationship, verb and source checks. Keep the original
question for the remaining safety checks. A specific object restriction,
extra condition or different time cannot be dropped to make a question fit.
Recognition can trigger the existing graph reads and pair selection.
With live verification off the original parser runs unchanged.

On an empty ranked page, a constrained request such as “Which radios
does Dana Page repair?” can reach the same graph route. Keep the final
object noun alongside the full name or directed role and verb. This
also works with a single trailing present qualifier such as “now”,
“currently”, “nowadays”, “at present” or “these days”. Only the strict
current path can use this reading. The original request still reaches
the source and role checks. Reject repeated suffixes and conflicting
modifiers. Check the noun after selecting one supported current activity and verifying its
original source. Require an exact final word of a simple object such
as “portable radios”. The construction “what kind of” also requires a
describing word. A reference through a role must retain both the role
and activity before the pair can be passed to a relevance judge. A
missing match yields neither item. The original question stays intact.

When one fact ranks and there is still space, a literal role question
can also complete a partial answer. The first hit must be the requested
relationship or a matching activity. Only one graph traversal may supply
the missing half. It checks the current names again and the reader then
verifies both original sources. The pair must include the same ranked
fact. That hit keeps its position. A failed noun match blocks the
addition and confers no authority to discard an independent hit. A
joint relevance vote still requires the full check after the vote.

The noun check can add the same graph reads as a generic request.
It cannot establish membership in a broader category, distinguish
different meanings of a word or repair an ambiguous link. With
`CompleteRankedPersonPair` enabled, a full page of two activities
by the same person can also use this check. Only one must match the
requested verb, and its object must meet the literal restriction.
The existing pair proof must independently verify both activities
before exchanging the other one for the missing relationship. Keep
the requested activity in its original form. The noun check is not
a general relevance filter. An incompatible ranked result can still
appear when the literal check declines to make an exchange.

For an English possessive or “role of” reference, a simple full-name
activity may enter through ranking alone, even for an unrecognized
question or a different verb. Reuse the owner's complete directory or
read it once to find names shared by several people among the remaining
hits. Include those activities in the same live check as the recognized
answer. On a missing or incomplete directory, require proof for all
such candidates. If the combined set exceeds the proof limit, withhold
the affected facts. The wording cannot establish a relationship or
authorize a join. An independently settled activity can remain visible.
This check alone does not establish that it answers the role.

The Neo4j reader discovers up to 128 decisions for at most 64 candidate
facts. In the final read it checks the binding, original observation,
unchanged decision revision, source message and any contextual quotations.
Each cited message must retain its complete text, user role and unique
parent conversation under the same owner. A stored prior-action proof also
requires the original action and any introduction with the same bindings.
For an explicit named role, both earlier facts must cite the complete
statement. The lookup is limited to 128 source fragments and 192 facts
including support. Explicit human confirmations retain their own authority.

The two reads replace the final ranked binding lookup for this path.
If a selected activity cites a reciprocal family reference, two additional
bounded reads check both names and the second person's decision in batches.
With prior-fact confirmation enabled, losing the role route still triggers
a source check for ranked full-name activities matching the requested verb.
The live messages must retain their original ordering for a prior action
to support a later one, even if neither quote has changed.
Missing or changed support can remove an action, including a ranked copy.
An incomplete graph answer loses its additions. The check does not repair
the graph, verify a model's interpretation, remove chat text or certify
other search results. The option defaults off. Disabled adds no matching,
queries, model calls or prompt changes.

**Direct activity conflicts.** With all three verification options below,
the reader carries the selected fact ID and the requested verb into the
live evidence query for a single direct activity. This applies to a
verified search hit or a detail added by the person lookup. An indexed
existence check uses the fact's subject, object and owner keys. It also
requires the owner ID, current validity and a predicate key for “does
not” or “doesn't” with the requested verb, or “never” or “no longer”
with its regular third-person form. The candidate is withheld if such
a claim exists. An embedded question may already use the inflected
verb. Candidate roots must reproduce that word under the same regular
inflection rule. The probe inspects up to 64 matching periods, including
retired versions. A 65th row withholds the answer because the history
could be incomplete. This check uses the existing round trip and works even
when no reviewer was involved. Other evidence in that read still has to
pass its own checks. An unbound or uncited denial can prompt abstention.
It cannot identify an actor, authorize a replacement or remove a message.
The check is limited to these predicate forms and matching value keys.
It also runs when a question identifies a ranked activity only through
the person's name and an adjacent verb. After the unique filed activity
and ranked evidence agree, carry its ID and the verb to the same live
check. This fallback can only withhold the existing hit. It cannot add
an answer or decide whether an object belongs to a requested category.

**Actions after an identity review.** In current owner-only
`PersonActionOnly` recall with `VerifyRankedPersonActions` and
`VerifyPersonActionSources`, enable `VerifyReviewedPersonActions` to
check an explicitly confirmed actor's action against the live statement.
Confirming the actor leaves the action to be proved. The review version,
chosen identity, source text and whole quote must agree. A simple English
action must follow the full name, optionally separated by a short
description in paired delimiters. One reviewed target can carry earlier
read-only context. The reader locates the single target by its source ID
and checks it against the current user message. The review identifies
the person. Earlier context cannot supply the action or act as an
automatic identity confirmation. A narrow question can also retain an
answer after a separate reference to the person. The grouped reader
requires the original introduction, a later statement and a complete
set of supported activities, even when search already filled the page.
When the first statement declares only the family relationship, a single
later action can qualify independently under `ConfirmPeopleByFamilyDeclaration`.
The reader requires the directed declaration, a current directory match or
an explicit review of the later actor, and an affirmative statement of the
activity. It rereads both messages and bindings together before returning
the pair. This path cannot qualify a second activity or authorize an edit.
For grouped answers that depend on directory matches, the last graph
statement repeats each bounded exact lookup. It must find the same
candidate IDs, names, types and evidence versions. An additional holder of a key can
invalidate the answer even when the original holder has not changed.
This can add a bounded group read or withhold a ranked activity. There
is no new model call or identity write. Off by default, with no additional
matching, reads or prompt changes when disabled.

**Completing a ranked pair.** In the same live-source configuration,
`CompleteRankedPersonPair` lets the reader use a full fact page for a
question about a related person's action. If search supplies two actions
by the holder and omits the role, the reader can exchange the other action
for the missing relationship. The requested hit retains its identity and
score. Both actions must match the verified activity set for the same
unique introduction. The check accounts for all names, the selected
verb and competing facts. Unrelated hits are ineligible for replacement.
One slot and enough characters must be available after the exchange.
This option is independent of `PrioritizeVerifiedPersonAction`. It defaults
off and then adds no queries or changes to ranking or the prompt.

With `IncludeRelatedActivities` and `IncludeAdditivePersonActions` also
enabled, a full page can lose one activity during live source verification.
For a focused question through a role, the reader remembers a successful
single-action proof while it checks the original ranking. The page must
contain only distinct activities by the same holder, one of which answers
the question. The ordinary source check must independently veto exactly
one other activity. The unfiled-role check still runs. A missing link can
use that empty slot only if it fits the remaining character budget.
No surviving activity changes rank or loses its slot. This recovery
requires projection features to be off so the gate can see the pair.

Before appending the link, the reader repeats the selected-source batch,
the directed action lookup and the bounded name check. The gate can then
judge the pair together. Other retained activities keep individual votes.
The source check after voting also covers those activities, even when only
an independent activity wins a vote. A change to a shared citation can
veto both. If semantic votes are absent, the fresh similarity result must
match the prior evidence for each such activity, including owner, validity,
source IDs and quote range. Independent activities still need a live
source check when the pair exceeds the caller's limit or a vote is
missing. These checks cover facts. Chat excerpts still
follow the separate message rules.

With `VerifyPersonActionSources` and `ConfirmPeopleByFamilyDeclaration`
active, both ranking options can use a separate family introduction.
Each later activity must independently identify the person through that
same declaration. The complete group check covers the activity that
would leave the prompt as well as the requested one. The second name
lookup must still resolve both endpoints. For a question naming the
actor, priority can retain or recover the requested action alone. For
a question naming the role, the relationship must also fit. A change
to either source blocks this exchange. Ordinary ranking and existing
checks of individual hits still apply when the exchange fails.

**Verifying actions already in search.** `VerifyRankedPersonActions` is a
separate opt-in for the owner-only, live `PersonActionOnly` path with a
positive related allowance. Historical recall ignores it because present
bindings cannot verify earlier assignments. If the requested role and an apparent
action by its holder rank independently, the reader sets the action aside
and uses its space for the same bounded evidence check. The ranked role
and the action must both match the independently read evidence. If the
check fails or several actions compete, the reader omits those matching
actions. It keeps supported roles and unrelated hits in order, preserves scores
and never fills the freed space with a different claim. This check can
withhold a valid action. The source can be named by a unique alias returned
by the same owner-scoped person lookup. Without such evidence the check
only recognizes the literal source name. It requires the exact holder spelling
and a recognized verb form. If budgeting trimmed other items, the check
still applies to a surviving pair but cannot add facts. It cannot detect
a mistaken confirmed assignment or edit
messages. When disabled it performs no matching, reads or prompt changes.

When only activities rank for a question about a recognized role, the
reader can check the owner's names and person details even with a full
fact section. If a stored relationship matches the requested source and
role but several people share the holder's name, it omits matching
activities under that name. If an activity and the link cite the same
message, one bounded batch can keep the original ranked activity. It
requires the exact source identity, a shared holder decision and current
person, the intact original text and two full citations for the same
literal assertion. It preserves the original score and adds no link.
A broad question covers all the holder's
activities. A specific verb limits this check to potential answers.
This veto requires a visible conflict. A missing link, incomplete lookup
or unavailable store can leave a search hit in place.

Ordinary search can also rank a relationship alone. When the request
names the holder or identifies a recognized role between two full names,
the Neo4j reader rechecks the ranked relationship in one bounded batch.
Each end needs its own settled decision resolving to a distinct live
person in the same owner scope. The current binding sources must still
have live user messages belonging to that owner. An open proposal on a
different observation of the same name does not negate this evidence.
The same batch checks ranked activities with the holder's name, including
activities the question did not ask for. Each needs its own settled subject
and live source. A match on spelling only selects a hit for verification.
It cannot establish that the actor holds the role. A supported activity can
survive rejection of a relationship if it was retrieved independently.
For each binding in this batch the reader compares the complete live user
statement with the corresponding original fragment in the first decision
revision. Both the observation and the target list must identify the
message. Earlier chat, an unchanged message ID or a surviving quote within
edited text cannot establish a match. Review can change the assignment.
The first revision supplies only the original words. One missing or
inconsistent record, a first revision exceeding 65,536 characters or
combined sources exceeding 65,536 characters per binding withholds the
affected hit. This may omit valid evidence after a harmless edit or when
ingestion omitted source text to meet its context budget. The repository
checks the text inside the same read and returns only facts. This check
does not validate chat excerpts or unrelated search hits.
An expired budget, failed read or more than 64 combined candidates withholds
the affected hits. The reader also withholds answers that relied on a
rejected role. This can omit a valid relationship whose original sources
are unavailable. It cannot reconstruct an overwritten citation.

A second activity by the same person can also rank alongside the pair.
For a specific role question the verifier can check the entire set of up
to eight activities against their live bindings, sources and both names.
It requires one answer matching the ranked hit, including its provenance,
and support for every other ranked activity by that person. A successful
check leaves all hits in their original positions. Only the separate
priority option below can use this proof to select between them.

For a direct present-tense question such as “What does Mila Ray play?”,
the same option checks a matching ranked activity even when the answer
has room for just that fact. This requires a positive person detail budget.
The subject must be a full name of two to four words of at least two
letters each. Case and accent folding can flag a match for checking.
The bounded name and detail reads must establish a unique person and the
same live fact with matching provenance. A complete directory with no
such person leaves the result alone. An incomplete directory, an unresolved
namesake or an unverified fact can cause the activity to be withheld.
If a single direct ranked answer passes that check, the Neo4j reader
verifies its subject and original statement in the final batch too.
Without a ranked role this costs one additional bounded read. An edit
to a read-only context message cannot replace or invalidate the target
statement in that check. A missing target, changed user text or a new
owner conflict can remove the direct hit. Other ranked items keep their
retrieval scores and relative order.
When the usual question grammar misses a request, a whole ranked name
beside a matching verb can still trigger this check. It uses the same
word boundaries as the person lookup and allows one intervening adverb.
A short inverted request can also identify an activity. The check never
adds a fact on that evidence. It does not interpret general prose,
resolve pronouns or infer the actor from separate clauses.
For a separated verb, a single matching full subject name can trigger
a bounded namesake check. The reader looks for a predicate after short
modifiers, a direct infinitive such as “likes to sew”, or a pronoun near
the start of the next sentence with its own predicate. It does not scan
the entire rest of a clause for a matching word. For example, “Does Mila
Ray know what Ian repairs?” cannot flag a repair by Mila on that basis.
These limited forms can miss other requests. Ambiguity, incomplete results, a timeout or
a read failure can withhold them. This check cannot supply evidence
for an addition or reorder the search results.
This only affects the facts in current context. It neither changes the
identity decision nor removes original messages from the conversation.

**Choosing between two activities by a named person.** An additional
opt-in, `PrioritizeVerifiedPersonAction`, applies to specific activity
questions on the current owner-only verified path. A literal full name
and an unrelated ranked activity by that person can trigger a check even
when the fact slots are full. A complete detail page must contain one
incoming personal role and a single answer. The same independent store
read used for broad activities verifies the introduction, subject bindings,
whole source statements and all current actions. A second name page must
still identify both endpoints uniquely. Unbound competing claims, withdrawals,
changed evidence or a timeout prevent substitution. Once this check
requests the entire set, a failed proof also withholds the requested
hit if it was ranked. An ordinary subject binding alone cannot override
that failure.

The reader keeps other people's results and the order and scores of retained
hits. It removes only verified nonmatching actions by this actor. A missing
answer can use their space as an unscored fact if it fits. No substitution
occurs after truncation, with no remaining character space, or with match
quality annotations. No message is edited. This requires the original
relationship evidence even for a direct question. The option defaults off
and then adds no lookups or prompt changes.

For a question naming a person by role, the ranked results must already
contain the relationship. An additional activity about the same holder can
otherwise prevent verification of the intended one. The reader verifies
the entire set against the original sources before removing any unrelated
activity. It leaves the ranked relationship in place. If the requested
activity was already ranked, it must be exactly the verified fact. A
missing activity may replace a different verified one within the budget.
An unresolved rival still prevents selection. The complete set is proof
only. This option never expands the broad activity allowance.

**Two objects for the same activity.** `IncludeAdditivePersonActions`
requires current owner-only person action recall, `IncludeRelatedActivities`,
`VerifyRankedPersonActions` and `VerifyPersonActionSources`. It defaults
off. Off issues no additional read and preserves ranking and prompt bytes.
With it enabled, a named actor or a directed role can nominate a group for
an additional bounded read. The introduction supplies one relationship
and a different activity, or a standalone family declaration when
`ConfirmPeopleByFamilyDeclaration` is enabled. On the role-reference path both
later decisions must independently cite the same original declaration
and pass the live checks on both endpoints. Each later activity must have
its own confirmation against that introduction and repeat the same name
and role. The first is a plain assertion or a verified activity inside
a relative clause. Only a typed receipt matching both parts of the
sentence can establish that earlier activity. The next user message must say
“also” immediately before the same verb and give a distinct object.

For a standalone family declaration and `VerifyReviewedPersonActions`,
two independent current directory matches can instead establish the
actor. Both source messages must name that person in full. The first
must assert the exact activity and the second must use “also” before
the same verb. Neither a review of just one name nor two unqualified
bindings can establish this pair. Recheck the same actor, both decisions,
the order of the two statements and the two exact quotations on group
selection and again when the judge checks the retained answer.

The store checks the live sources in one owned conversation and session,
strict timestamp order and no intervening turn between the two returns.
Both checks of the complete set verify the receipts and order. Each pass
checks the two actions against one fresh directory of names, competing
entity types and directed roles. Each action still has its own citation
and identity check. No directory is reused across passes or votes. The reader
excludes tool calls, reassertions and single-valued predicates. The only
permitted revision receipt is the identity-only addition described under
explicit corrections. It must name the other activity as its predecessor.
It preserves verified ranked copies, charging only missing items. A focused
answer needs the role and both activities. A broad answer additionally
needs any activity from the introduction. If a member fails the final check or the
budget is insufficient, the group is withheld. For a focused role question
without a ranked link, a matching ranked action must qualify as the unique
answer or join a verified group. For broad role questions, repeated
ranked activities with the same verb also require the group proof.

On an empty ranked page with at least three fact slots and space for two
related activities, a literal object question can trigger the same bounded
group read. For a named actor or a directed role, verify the full group
before testing the noun. Both objects must end in that noun. A question
asking for a kind also requires a modifier on each object. If only one
member qualifies, withhold the set. A second bounded route read checks
the conversation order again after validating the citations. Projected
pages skip this expansion. A judging gate must keep the set together
with `JudgeVerifiedPersonAnswers`. Widening the candidate pool cannot
override the original three-slot minimum. The ranked pair and unrestricted
paths keep their previous rules.

For a focused role question with `CompleteRankedPersonPair` enabled,
three ranked activities can fill the page while omitting the relationship.
If two of the three required facts and one different activity from the
same verified group are present, the missing fact may replace that
different activity. The missing fact can be the relationship or one of
the two answers. Only
its cost can be reclaimed. Keep all three in the final live check so that
a failed exchange can retain the unrelated activity if still valid. No
exchange is allowed with match-quality annotation or a truncated page.
With `CompleteRankedPersonPair` enabled, a two-slot question restricted
by an object noun retains the requested role and verb even if both hits
match the verb. The bounded person and role lookup can then identify
both as activities of the requested holder. Withhold both in that case.
The relationship cannot fit with them, and matching a noun cannot
authorize a choice between conflicting accounts. A different verb or
unrelated holder does not trigger this refusal.
This option does not filter chat history.

**Complete activities for one relationship.** When `PersonDetails`,
`PersonActionOnly` and `IncludeRelatedActivities` are enabled, a broad
question like “What does Jo Patel's sister do?” can request all supported
activities together. This requires owner-only current recall. In the
“role of name” form, the word “currently” immediately before “do” or
“does” could be part of a longer name. The reader declines that broad
request instead of following a relationship from the shorter name. The initial
ranked list can be empty or contain a subset of the role and activities.
Each ranked item must still match its final graph evidence, including
source IDs, quote offsets and trust. Search order and scores stay intact.
The reader counts the whole group of two to eight actions against the
related-fact limit. Only missing items consume additional characters
and fact slots. If any hit is unrelated, evidence changed or the entire
answer cannot fit, nothing is added. Graph additions have no search score.

The final related-person query checks the complete live set, competing
claims, both bindings of the role, each activity binding and its current
decision revision. Each fact requires a sole live owned user message,
whole-message quote offsets and matching decision text. The initial
statement must establish a new holder, the relationship and at least one
activity. Further messages normally need a literal named action and an
explicitly reviewed confirmation for that holder.

When the introduction establishes exactly one activity, up to seven
later user messages can identify the holder independently. All must
have a `ConfirmPeopleByPriorFact` confirmation against the same original
role and activity. A personal relationship permits a reference to the
original activity. A professional role must be repeated in every later
statement. This path does not mix reviewed and automatic confirmations.
The reader checks each decision and its receipt against both original
bindings, message order, quotations and current evidence. With several
confirmations it rereads the complete group and compares sources,
revisions, bindings and competing claims after the individual checks.
It then checks the candidates again, including other entity types.
This is a read-committed check. A later write can still change the result.
It rechecks current candidate evidence without
locking or modifying records and rejects a conflicting name on another
entity type. The broad verification uses a managed read transaction.
Only a qualifying confirmation adds candidate reads and a page of
other entity spellings. That page uses the same name folding as person
lookup and refuses 1,000 or more live non-person entities, over 64
aliases or retained surfaces per list, or names over 256 characters.
A writer reference or contextual verdict alone is insufficient.

A second bounded name page checks that the source
and holder still identify the same unique pair. The read is conservative
and can decline valid answers. It does not repair earlier assignments or
edit transcript text. The option defaults off, with no change to query
text, reads or formatted results when disabled.

**Selecting one person's details.** Live recall can opt into `RecallOptions.FocusPersonDetails`
when person enrichment is enabled. The assembler records just the IDs appended by
the person lookup. They remain in the full pool through value handover, namesake
filtering and budget selection. When a single owned subject has current evidence for
a simple present action question, the assembler can omit unrelated additions for
that subject. It preserves the original search hits, other subjects and their scores.
Action matching uses the same predicate rules as focused related facts below. A
location question also requires a stored residence or workplace relation.

Ambiguity, another spelling in the pool, a qualified competing predicate, a missing
match or an open request keeps the usual expansion. The selector skips role routes,
dated sections, truncation, fan-out reports, the namesake line judge and historical
recall. External gates can still remove evidence after assembly. The option defaults
to false and adds no reads or model requests. Off leaves prompt bytes unchanged.

**Current role questions.** The opt-in `RecallOptions.MaxRelatedPersonFacts` (0–8, default 0)
uses the existing `PersonDetails` name page. A question naming a person and role can follow a
directed statement such as “Jo Patel | mentor | Lee Roy”. The role fact has to survive direct
selection and budgeting. One additional Neo4j query checks the owner, live people, subject
and object bindings, conflicting claims and the other person's subject facts. A pending
proposal cannot support a hop. A full page of more than 64 adjacent subject bindings at
either end stops the read. The option never follows a second hop. It leaves scoring and
reranking of direct facts intact and adds only facts that fit the remaining character budget.
No lookup runs by default, on historical paths, with the namesake filter enabled, or when
an unambiguous supported role cannot be identified. No extra embedding or model call runs.

With `FocusRelatedPersonFacts`, the existing role parser keeps the final verb inside
Core. After the store verifies the route, current values are reconciled across bound
spellings. Conflicting current values for a single-valued relation veto that addition.
Before spending the related fact allowance, Core matches the complete predicate against
the verb, a regular English third-person form or a present scalar relation from the read
vocabulary. A historical surface cannot match solely by belonging to the same family.
A missing match adds nothing. The direct result is untouched. This live-only filter
defaults to false and adds no store read, model request or change to prompt bytes when off.

**Writer replacements and identity.** A writer can name an existing memory
that a new fact replaces or corrects. Even a high update score and a matching
owner can describe different people with the same name.
`ExtractionOptions.RequireSameSubjectForWriterReplacements` adds a check
after the normal judge approves the pair. It defaults to false. Off adds no
store call and changes no writer or judge prompt.

With the option on, the closing pipeline asks the Neo4j fact store to verify
and supersede the pair in one write transaction. The store locks the owner's
identity scope, both facts, their live target and the source conversations
and messages. It checks the triples, dates, source lists, binding IDs and
observed names against the current decisions and immutable revisions. Each
fact must have one current subject supported by its entire source list.
An earlier binding whose sources are wholly disjoint cannot block a new
assertion. Partial support blocks the replacement. Both decisions must still
resolve to the same entity under their recorded policies, and the original
user messages must still match. Changes need current values. A correction can
withdraw a mistaken future plan. The existing supersession and history rules
apply only after verification.

The check requires a single owner and the `identity-evidence` extension.
It declines a fact with more than 32 sources or 64 bindings, an unsupported
store, pending identity, missing proof and applied-once writes. A fact naming
a live relationship as a target keeps that relationship and any paired fact
open because this check cannot establish a relationship's subject.
Independently proposed relationships, preferences, manual supersession and
other update paths retain their existing rules. A decision reviewed later
does not automatically apply a previously declined replacement.

**Object withdrawals and independently confirmed people.** With
`QualifyWriterReplacementsByRole` and its prerequisites, a verified key
can establish who the writer means. If the current source starts with
`Scratch the ` or `I was wrong about the `, the direct replacement path
also requires the exact prior object followed by a period and a complete
new assertion. Both sources must name the same person directly and state
the same action with different values. Only a correction can close the
earlier claim. The transaction verifies one live user source per fact
and checks adjacency in one owned conversation and session with an
additional read, as for a correction naming the verb. That check rejects
a message timestamp later than the store clock, even after approval.
This concerns when the user spoke. A correction can still refer to
a claim with a future effective date. A reference to a
relative needs the separate proof of that relationship. The judge may
still approve an invalid proposal. The final store check can refuse it.

**Directory-confirmed actions.** The same opt-in
`VerifyReviewedPersonActions` check applies to a returning actor
confirmed by a host key. It checks the original decision's stored
revalidation result, then repeats the exact lookup with the original
policy against current owner-only evidence. Both checks must uniquely
confirm the same ID by key. A name match, key in model output, conflicting
key, missing evidence or later assignment cannot substitute. The
activity needs its own live source and complete assertion. A short
description is allowed under the same rules as a human review.

For a focused direct request, other ranked simple activities with the
same full name and a different verb also enter the live source check.
The requested verb stays attached only to the requested fact for the
separate denial check. An unsuccessful group check can otherwise drop
a valid ranked answer from the introduction when a second activity
has inadequate evidence. In that case, a separate batch must verify
the relationship and requested activity together and refuse only the
other activity. Both retained facts must cite the same source. A
focused traversal checks the exact answer and both names again within
the remaining budget. This can add a source batch, a traversal and a
name lookup. It cannot add a fact, recover a missing relationship or
resolve a general question about all activities.

The bounded lookup runs before the final source and binding read.
Group verification reads the group again after checking the keys. A
group still needs a supported introduction and initial activity.
A key alone cannot extend a standalone declaration. The narrow reader
can also retain a direct correction under role-qualified replacement
checks. It requires the committed correction edge, same actor, exact
earlier value or stated verb and adjacent user statements. It rechecks
the current fact, quoted text and original source in the same statement.
A restatement can retain a historical binding whose sources are wholly
disjoint from the current ones. A partially overlapping or missing source
on a second subject binding still prevents delivery. This does not grant
the right to close a fact. The independent chat omission check retains
its earlier behavior.

Each verification can add two bounded reads per key decision for up to
eight decisions, plus a group reread. Overflow withholds the keyed
activities. Separate reads cannot
exclude a concurrent change after the last check. This path does not
judge arbitrary language, first observations or the contents of chat.

**Explicit corrections.** With same-subject checks enabled, Neo4j can
require `ExtractionOptions.RequireExplicitSubjectCorrections` at the
point where a writer-named fact would be retired as a correction.
The writer, judge and subject binding retain their existing roles.
The revision receipt identifies the proposal and pins its target on
replay. A receipt by itself cannot authorize retirement under this option.

For a single directory-confirmed activity the live reader and the strict
writer use the same verb rule. If a recognized correction label names
no verb, the complete new assertion supplies it. A stated verb always
constrains the assertion. The live query checks the unique supersession
edge, both exact adjacent user messages and the same bound actor before
accepting the replacement. The authority is a committed correction,
which may also come from the repository API. An update vote alone
cannot establish it. The same statement rechecks directory evidence
for each selected actor. A change vetoes that decision independently.
This is a read-committed check. It does not lock the directory.

A broad family question can use this proof for one
activity after a standalone declaration. The final group read checks
the retired assertion in the same query as the live relationship,
directory and activity. The selected-answer check repeats the test
after judging. Multiple competing activities cannot take this path.

The transaction also checks a writer-named temporal change for a
conflicting correction. A recognized correction lead or explicit
contrast in the current fact's own saved user statement vetoes the
change. The store already has these sources from checking the two
bound subjects. Read-only history and a retry's supplied text cannot
override them. The new fact remains recorded, the earlier fact stays
live and neither an effective date nor a correction edge is inferred.
An actual change still requires the normal subject and judge checks.

With strict subject corrections enabled, the built-in writer records the two
old IDs when replacing a connection also replaces its matching statement.
These IDs travel with the extraction before category filtering. The closing
stage reserves both IDs even if filtering, merging or a missing observation
removes one proposal. It uses the two existing votes. A single vote cannot
authorize either closure. Independent operations retain their own decisions.

Neo4j checks both user statements, locks the two observations in ID order
and verifies their owner, decisions, endpoints, provenance and live state.
An exact pair of subject, predicate and named object must agree with the
original statements. One conditional update supersedes the fact and ends
the connection at the fact's effective end for a change. For a correction
the connection ends when the correction is recorded, leaving factual
validity unchanged. The fact outcome reports both old IDs under `Closed`.
This costs additional reads on eligible paired writes.
Disabling the option skips pair tracking and those reads. The writer prompt,
number of votes and durable graph schema stay unchanged.

On a new owned fact from a single writer correction, a directory-confirmed
subject can establish that the exact source contains no recognized
correction lead. Use the decision returned when binding the fact, with
one matching root and the complete unmodified user text. When the fact
store enforces this same rule, skip the update vote for that impossible
correction. This adds no reads. Mixed operations, existing facts, changes
and uncertain provenance retain the usual judgment path. Every proposed
retirement still requires the transaction's live checks.

When role qualification is enabled, a single, fully quoted user statement
can explicitly add a second activity despite a writer correction proposal.
Admit only an unmodified family role followed by “also”, the same
multi-valued predicate and a distinct object. Resolve the introduction
independently, then check the targeted preceding fact under lock. Require
an independent first-version subject binding through that introduction,
the two full-name references, the exact source ranges, and consecutive
messages in one owned conversation and session. A revision cannot serve
as the preceding activity. A collision with an existing fact aborts the write.

The revision stores an optional identity-only marker, omitted on older
forms. Preserve the operation and predecessor for exact retry. The marker
vetoes same-subject withdrawal even if the current policy is less strict.
The first activity binding records the source on the initial revision
using the existing repeated-role index. The identity transaction checks
both bound and indexed receipts during source validation. The indexed
path requires the original decision, owner, scope and typed source evidence.
It survives deletion of the activity and binding. A different configuration
or an omitted actor cannot bypass that check. A verified retry can fill a
missing lookup for a still-live addition. It cannot change an existing root.
Owner imports rebuild the lookup from the remapped receipt. The source
check performs more work in the existing query without a separate round
trip. This protection applies to identity-aware
ingestion. The low-level fact APIs are separate. Strict reads recheck the
activity, its order, the two references and owner before using the receipt.
This adds database work. The correction parser for chat excerpts is unchanged.

Require a single source for the new fact and a dated correction policy.
Check the correction announcement, named relationship correction or
withdrawal of a previous value on that source only. Role-based revisions
still need their complete matching proof. For a person identified by
other means, require complete literal activity statements for the same
person and verb. A stated verb or withdrawn object must match the earlier
activity. Check the live source contents, ownership and status under the
same locks as the write. Both paths require consecutive messages from the
user in the same conversation and session. This can add one read. On refusal neither
fact is retired. The binding and proposal are preserved even when the
judge has approved. No new automatic review or subsequent retry.

This option does not govern temporal changes, relationships, preferences
or other forms of invalidation. It defaults off and adds no reads, writes,
provider calls or prompt changes while off.

**Pending correction subjects.** With the same-subject guard and
evidence-based identity active, `DeferCorrectionsForPendingSubjects`
can withhold a single writer correction before the update judge. The
ingestion transaction uses the subject decision returned when saving
the binding. The initial plan may still change at that point. An
unresolved object cannot trigger this check. The proposal must name one
target and the fact must retain the exact triple, owner and single user
source, including on retry. Additional operations or closing targets
keep their ordinary path.

On deferral, the new fact succeeds and its .NET outcome carries
`CorrectionNeedsIdentityReview`. The indicator describes the subject
when written. It makes no claim about the target's existence, ownership,
eligibility or a judge's availability. It grants no authority to close
anything. Other eligible pairs still require approval and the final
transactional check. No extra graph access. Off by default with no
change to outcomes, serialized JSON or judge requests when off.

**A returning person in a writer correction.** With
`ExtractionOptions.QualifyWriterReplacementsByRole`, one wholly quoted
user statement can qualify a pending subject even if its activity names a
stored fact for replacement. It requires the same-subject guard, bitemporal
changes, prior-fact confirmation and the atomic identity store. No new
model participates. Off adds no query, changes no prompt and leaves ordinary
qualification untouched.

The subject must give a full name and an unambiguous description.
The store must independently verify a live relationship, the original
activity with a different verb, the initial bindings, both people and their
sources. Neither of the supporting facts can be the proposed target. A
single correction can carry the literal prefix `Correction: `. A change
must mark its action with `now`. All offsets refer to the unmodified
message. Reject a partial quote, multiple closing targets or explicit dates.

The user can also introduce a correction before stating the whole
relationship and the new action. Recognize a brief correction label,
an intent to correct the previous statement, an admission of error or a
statement that the last detail needs correction. Consume that introduction
completely and keep the original position of the following assertion.
The introduction supplies no identity. A pronoun on its own cannot point
to either endpoint. The original source must still contain the full
directed relationship and the action must have the verified holder as
its subject. A reference to a prior activity or the reciprocal role
still requires the existing literal correction prefix.

An admission such as “I was wrong about what she tends” can also
introduce a correction. The verb in that sentence must match the new
assertion exactly. The second sentence must give a full actor, a named
relative, a directed family role and one literal action. Do not infer the
actor from a pronoun. The original source offsets include both sentences.
The statement can establish a new claim even when the earlier one lacks
the binding or message order required to withdraw it.

An independently confirmed identity can arrive without a role receipt.
When the same verification options are enabled, a verb-specific correction
on this path can retire only an immediately preceding plain assertion in
the same conversation. Both statements must give the same full subject
and verb. An identity key cannot override the scope of the correction.
An additive or uncertain word such as “too” or “perhaps” inside a proposed
object prevents it from serving as an unambiguous activity.

For these conversational introductions, withdrawal needs one further
check under the source locks. The transaction verifies that the target
statement immediately precedes the correction, with one common owned
conversation and matching session. An intervening message, time tie,
missing timestamp or a second parent blocks the closure. A supported
new claim can remain on the confirmed person even if the earlier fact
cannot be withdrawn. A later withdrawal of this new action can omit its
exact clause from both chat sections while preserving the original words
identifying the correction and actor.

In a marked correction the subject can cite the original activity in a
relative clause. Require one literal subject, a distinct verb and an
exact, unmodified terminal assertion. The original owner-scoped activity
must identify a single directed personal role in the same statement.
Require both original decisions and bindings, complete quotes and an
unambiguous name at each end. Keep the two full statements as citations.
Record the corrected predicate, value and subject boundary on the
revision. Keep the earlier action separate from any spoken role. Recheck
the evidence and the operation on closure and replay. A subsequent
withdrawal can hide the corrected action in both message sections when
the sole original assertion and its exact offsets still match.

With `ConfirmPeopleByReciprocalRole` and the full-name scan, the explicit
correction can describe a family role from the opposite direction. Require
the correction prefix in this case. The receipt carries the second person's
decision ID as well as the writer's target and operation. Check both against
the same whole statement on binding, closure, retry and live recall. Keep
the prefix in the original offsets. A real change over time still needs the
original directed description. A withdrawn action following a verified
reminder or a marked reciprocal correction can be omitted from both message
sections without modifying the stored text.

For these writer revisions, compare the two user messages under the
same lock as the closing decision. The message naming the target must
be strictly earlier than the replacement. Equal or missing timestamps
and delayed older corrections leave the target open.

With `VerifyPersonActionSources`, strict current recall of corrections
identified by a direct role or activity also checks both people, other entity types
and competing roles. Three additional bounded reads serve the whole
selected batch. Incomplete name pages or more than 64 live role claims
across the requested predicates prevent verification. This affects
selected facts. A user message can remain visible as conversation.
For direct role corrections these extra checks require identity storage,
prior fact confirmation and writer role qualification on the reading
host as well. Keep them enabled when reading previously qualified facts.

On a sole, fully cited role assertion with the original subject binding,
the correction filter preserves an additive “also” before the omitted
action. The actor proof ends before this word. The displayed excerpt
keeps it, and the archive retains the complete original message.

The persisted decision records the proposed target and operation in its
existing evidence. The normal judge runs after the transaction. An approving
verdict still needs a matching target, operation, subject and predicate,
different values and separate sources. For this path both activities need
an original prior-fact confirmation. The store verifies both quoted actions
again under the fact locks. A refusal or failure leaves both
facts live and keeps the new assertion attached to the verified person.
Review those facts before relying on one current value.

While active, each owned fact write checks the source for an earlier
qualified revision or withdrawn qualified action. An intact retry reports
the saved items without another upsert or judgement. A changed operation,
redirected target or stale source fails the write. A conflicting natural-key
merge rolls back before the judge runs. This protection depends on the
stored fact, source link and identity binding. It does not cover hard deletion,
erasure, direct repository writes or unrelated ingestion configurations.

**Current conversation excerpts.** A fact can leave the live graph while
its source sentence still appears in recent and relevant messages.
`RecallOptions.OmitWithdrawnStatements` is off by default. Off incurs no new
read and preserves prompt bytes. When enabled with `ValidTimeMode.Current`
and a single owner excluding shared memory, the assembler checks the
selected message IDs together after budgeting, reranking and role selection.
Shorter text therefore cannot introduce a new candidate. Both sections
receive the same excerpt. Identity, trust metadata, order and time stay
intact, and the copy loses the embedding of the original text.

The optional Neo4j read checks conversation ownership, session, unchanged
user text, one source ID and the matching `EXTRACTED_FROM` edge. Accept an
explicit correction or an invalidated, unexpired fact with no closure
reason and no successor. A change or decay is insufficient. Competing
withdrawals, normalized names or conflicting quote offsets prevent the
edit. The reader matches a unique literal subject, predicate and object
as one terminated sentence.

If a qualifying clause separates the subject from its withdrawn action,
the reader can keep that prefix verbatim and append `[…]`. The same
bounded grammar used for person qualifiers must match the complete statement,
including the exact subject, verb and object. This excerpt requires one
withdrawn fact, no competing retained fact, a final period and compatible
whole-statement offsets. Keep the full text if a modifier such as “now”
could attach to either action. The reader does not create an assertion from the qualifying
clause or depend on an identity confirmation. No additional read is needed.

For an explicit correction of a sole fact, the same query can also
return the first observation of the subject. Require a single binding
and original owner-scoped revision, unchanged full user text and exact
whole-message quote offsets. A bounded description or an introductory
reference can then precede the literal action. Keep that entire prefix
verbatim and replace only the terminal activity with `[…]`. The original
observation checks the wording even if the actor match was revoked.
The operation changes only the returned copies. Stored chat and identity
decisions stay unchanged.

An explicit introduction of a namesake can also retain its full subject
and role description. The message must contain just one filed fact, with
exact offsets for the full text. Require the complete action at the end,
with no intervening modifier. Use the existing role grammar on the words
after the distinction and retain the original prefix, including that
distinction. This check is local to excerpts. It never nominates a person,
confirms a relationship or edits the transcript.

If another live fact comes from the same message, the read must establish
exactly two linked facts for the owner. The other fact must be current,
directly sourced only from this turn and separately grounded. For a role
and an action with a shared actor in one sentence, the role, both names
and the exact terminal action must account for the complete user text.
The quotes may cover the whole statement or overlap exactly on one
occurrence of the holder's full name. In the latter case the first
quote starts with the source person and ends immediately after the name,
and the second runs from that name through the final period. Both offsets
on each quote must be present. The reader keeps the role
prefix verbatim and marks the omitted activity with an ellipsis. It cannot
use a similar later message as proof of who performed the activity.

When both quotes cover the full turn, the reader can also verify two
independent sentences using the original relationship grammar. One must
name both people and their directed role. The other must name the holder
again with one literal affirmative activity. Either order is supported.
With exactly one withdrawn fact, the reader can mark that sentence with
an ellipsis, keeping the other sentence and the original spacing. No
identity decision is required or changed. A pronoun, a switched actor,
inconsistent offsets, or a further sentence prevents this edit. The
check reuses the same withdrawal evidence and issues no additional read.

The role may already be filed on an earlier message. When the activity
is the sole fact linked to this message for the owner, its own exact
whole-message quote can establish the same two independent sentences.
The reader may omit only the literal activity sentence. It keeps the
role sentence verbatim as conversation, without validating the role,
joining the mentions or borrowing an earlier citation. A missing live
fact alone cannot establish that the activity is the sole fact. The same
read counts closed claims too. If there are several, this rule cannot
apply. An extra clause, denial, quote or different name also fails this
check. Unverified wording can therefore remain in chat.

Otherwise the two sentences must cover the whole message in either order.
The retained sentence can be a literal triple or an English possessive
relationship such as “Kelly's mentor is Jo Webb.” The query returns the
other triple and its bounded metadata in the same read. Offset checks use
the original text. The reader preserves ambiguous boundaries and common
follow-up references. For example, a capitalized object followed by a
description with “the” can identify someone the excerpt would no longer
name. This conservative check may retain unrelated material. These
rules cannot establish general semantic independence.

The read handles at most 32 distinct messages, 4,096 characters per
eligible message and 32 linked owner facts per message. It uses the
remaining latency budget. Unavailable proof, a timeout or a store failure
keeps the original. As-of and resolved period reads keep the transcript.
Source quotes and the namesake line judge independently reread raw sources,
so either option disables excerpts for that request.

**Budget for a role and one answer.** With `PrioritizeRelatedPair`, a bounded
built-in oldest-first budget can keep the role together with a verified answer.
This requires a unique source and holder, an owner, focused related facts and a
related limit of one. Only optional facts for the source can compete for space.
The existing lookup runs once before truncation, even if the role would have been
dropped. It checks all direct competitors. If the pair fits but the whole set
doesn't, reserve both estimated costs and truncate the other additions within
the remainder. Preserve the usual ordering when everything fits. A failed
lookup or insufficient space leaves ordinary truncation in control.
Original search results, mixed sections, namesake handling, enabled working
memory or reranking, historical recall and other budget strategies keep their
existing paths. The flag defaults to false with no extra reads or prompt changes.

**Two holders of a role name.** With `ResolveRelatedByBinding` and
`FocusRelatedPersonFacts`, a unique subject can lead to two to four people who
share the role holder's name. The reader sends the whole set to the store. Only the
live role's object binding can choose the target. Each person must have the literal
name and current evidence under the same owner. The role decisions must still be
at their initial revision. A separate confirmation must support each live subject
detail, and none of its source messages can occur on the role. The reader withholds
the route if any of those details fails that check, so a competing fact cannot be
filtered out before current values are reconciled.

The contested route requires a single direct role fact, no dated facts and no
other retained message, entity, preference, trace, graph or working memory context.
It also skips relationship expansion, fan-out reports, truncation and the line judge.
A successful store lookup triggers one more bounded name read to catch changes to
either name. These reads do not lock the entire owner graph against concurrent writes.
The option defaults to false. It creates no permanent link and has no effect on
the normal unique-target query.

On sampled `memory.recall.total` spans, live person expansion with the related limit
enabled reports `memory.recall.related_person.outcome`. The value is a fixed code.
It contains no source text or identifiers and requires no additional query.

| Code | Where the route stopped |
|---|---|
| `no_single_source` | No single eligible source reached role matching. This includes an incomplete name page. |
| `unsupported_question` | The question did not fit the supported form. |
| `no_single_role`, `no_single_target` | No unique visible role fact or no unique other person. |
| `route_filtered` | Direct selection, scoped ownership or a namesake filter prevented the read. |
| `no_budget`, `store_unavailable` | No time or room remained, or the backend lacked this read. |
| `read_timeout`, `read_error` | The optional read expired or failed. |
| `no_verified_details` | The store returned nothing. An unsupported route and an empty result are indistinguishable here. |
| `none_selected`, `added` | The read returned details. Current-value, spelling, duplicate and space checks left zero or at least one addition. |
| `verified` | With reviewed action checks enabled the ranked page already contained the verified activity group. |

An addition reports context assembly only. Check the rendered result separately.

`LlmExtractionOptions.MemoryWriterEventIdentities` defaults to null: on where evidence-based identity runs, off
elsewhere (an explicit `true` or `false` wins). With the store-aware writer
enabled, it appends instructions to emit source-grounded `EVENT` observations and separate atomic
event-subject facts for the stated date, place and participation. The writer's default prompt
remains unchanged. This addresses the write/read seam: a retrieval hop cannot recover event details
if the writer never emits an event reference. It does not confirm identity, invent missing sources
or bypass the resolver's domain vetoes; model compliance still requires the bounded actual runs.

Enable this option alongside the existing identity writer configuration and `Recall.EventDetails`.

When the writer proposes two new people in one message, it can fold an explicitly
declared nickname into the holder's observation. The naming cue must follow the
holder directly. A denial, intervening person or description breaks the match.
The writer checks every proposed holder before combining operations, so a shared
nickname or chain of aliases cannot be resolved by list order. This step grants
no authority to join a later mention by spelling alone.

On later references, the writer may return the full stored name when it quoted a nickname.
Before accepting that reference, identity checks the quoted alias against the other person
candidates' complete names, aliases and verified aliases. A collision stays pending without a
second automated decision. A name word inside the quoted full name does not count as a separate
alias. This guard uses the existing candidate list and leaves authoritative key decisions intact.

During identity planning, a pending person decision also checks the current source
messages for an explicit introduction such as “another Nadia Perez”. A writer can
quote the name alone and omit that distinction. The check covers a multi-word name
after “another”, “a second”, “a different”, “one more” or “the other”. It also
recognizes a short description with a naming phrase (“another volunteer named
Nadia Perez”), a direct distinction after the name (“Nadia Perez is not the same
person”) and a contrast that repeats the full name (“Nadia Perez, not the Nadia
Perez from work”). The description can contain up to three words within the
preceding 128 normalized characters. An unrelated “another” elsewhere in the
message does not establish a distinction. Ambiguous phrases such as “another
volunteer called Nadia Perez” can defer a genuine repeat for review.
In these cases the writer reference and automatic adjudication cannot settle the decision. An
explicit observation stays open for review. A failed implicit reference is dropped
under the usual extraction rule. The fact survives either way. This uses the
existing bounded source context and does not change a verified key decision.
The same veto runs before a custom person policy can confirm a sole exact-name
candidate. The built-in option for joining things does not enable that policy for people.

**Uncertain references to people.** A writer can return an exact name
from a question, denial, quotation or conditional. A fact can imply that
reference even when the writer never asks for a merge. With
`IdentityResolutionOptions.DeferUncertainPersonReferences` enabled, a
pending person reference is checked against the current source messages
before writer confirmation, the gated reader and contextual adjudication.
If any matching occurrence is uncertain, an explicit observation remains
pending with diagnostic `writer_reference_uncertain_source`. An implied
one is dropped by the existing rule. The extracted fact can still be
stored and found by text. The check cannot verify a claim or make a join.

For a proposed correction of a stored fact, the check also examines
the sentence immediately before the named actor. A question about which
person was meant or an explicit expression of doubt about the edit can
hold the decision open. The check uses the current user message alone.
It does not make an earlier conversation turn part of the correction.

An eligible writer reference can repeat the target name in its operation
while citing someone else in the message. After validating the candidate
and locating the quote in a current source, the writer check defers a
person citation that consists of a different candidate's full name.
It records `writer_reference_ambiguous` and skips automatic adjudication.
Only people in the bounded candidate set participate. A missing target
or an unsupported quote can still fall through to independent review.

When a strict correction's writer cites the acting person explicitly,
the role check runs again without the writer's choice. The citation is
accepted only if that check selects the same stored person. A retry of
the stored correction must return the cited reference unchanged, so a
replay that redirects, drops or marks the reference implied is rejected
instead of being treated as the same write.

The check uses whole multi-word names, ignoring case, accents and extra
space. It masks the name itself before inspecting the surrounding English
sentence. It recognizes question marks, quoted names and common expressions
of denial, doubt, condition or reported speech. Later sentences can
also distinguish a different person or retract a claim. A change of speaker after
“but” can separate a negation from the name. An ambiguous bare quote can
occur more than once, so every current occurrence is checked. A deferred
reference carries the existing “uncertain” review reason. These cues
can miss indirect speech and defer valid mentions in a complicated sentence.
When a writer adds a person without a stored reference, the same source
check runs before a pending name can reach the contextual model. Without
an available adjudicator or remaining call budget, this path is unchanged.
Short forms, a pronoun alone and previously settled identities are
outside this check. A replay retains its stored decision. A custom sole-name join can
settle the identity earlier. The option defaults off. It adds no queries,
writer instructions, model calls or storage fields.

For one user message the same option checks simple subject actions before
confirming the reference. Binding later uses the same decision for every
matching subject, so a conflict on one action can defer the whole proposal.
For example, “Lila North sings. Mara Dean tends orchids.” cannot support
the proposed fact that Lila tends orchids. The check looks at the full
source even if the writer quoted only the action. It covers a different
full name directly before a verb, a possessive, a repeated action, or a
third-person pronoun with a competing name. If the writer supplied offsets,
they must cover the literal action. It applies to simple lower-case verbs
ending in s and short plain objects. Names use two to four capitalized
words. A paraphrase, a lone pronoun or a more complex phrase may still
be misassigned. The check does not establish who a pronoun refers to.

**An action with only a name.** A clear statement can say who acted
without establishing which person of that name the speaker meant.
`IdentityResolutionOptions.DeferBarePersonActions` leaves an eligible
pending match open before contextual adjudication. It checks a single
owner-only user message of at most 2,048 characters and one simple
English action. The entire statement must match the full name, verb
and object after case and whitespace normalization and optional final
period or exclamation mark. The fact stays available for review. A human
can confirm the assignment and revoke it later. The check can also delay
true matches. It does not cover multiple statements, explicit writer
references, host identity evidence or deterministically confirmed keys.
With the option off, the default, there is no added scan, query, model
call or prompt change.

**Identifying a person by a prior fact.** With
`IdentityResolutionOptions.ConfirmPeopleByPriorFact` enabled, a writer can
propose a full name without an entity reference and still have the new fact
filed under an existing person. Extraction leaves the proposal pending.
This path needs a single owner, one user turn, one unambiguous pending
PERSON with exactly the same name, a policy permitting contextual confirmation,
and one fully quoted present-tense action. An explicit qualifier on the subject
can repeat a different action. A relative clause can modify the full name,
or an apposition can put the identifying description before or after it.
The new action must have that same grammatical subject. A pronoun in a
following sentence could refer to someone else and cannot supply this proof.
The withdrawal filter uses the same subject boundary when making excerpts.
Bare repetitions, host identity contexts,
namesake introductions, distinct aliases for the same spelling, multiple
eligible candidates, reduced evidence and shared scopes cannot qualify.

A reminder question can also identify the earlier action when a second
sentence in the same user message repeats the exact full name as its
subject. The question must describe the person by a different, verifiable
activity. Only the declarative sentence supplies the new action. Require
the entire message as the quote and whole citations for the previous
action and any role introducing it. A pronoun, a different subject or a
question about whether the activity happened cannot identify the actor.

**Standalone family declarations.** With `ConfirmPeopleByFamilyDeclaration`
and `ConfirmPeopleByPriorFact`, an owned user message can establish the
directed relationship without also naming an activity. The original
writer must supply both people. Require a complete, affirmative family
declaration, a matching whole quote on the fact, two distinct full names
and both original version-one decisions and bindings. When the later statement
names both people and the same directed role, the full-name scan must
independently confirm the source. A single matching spelling, bare
name, pronoun, indefinite reference or update target cannot establish this.

An introduction such as “Joan Heath has an aunt named Dana Page” or
“Dana Page is an aunt of Joan Heath” establishes the directed relationship
between two named people. It makes no claim that there is only one aunt.
With previous-role confirmation enabled too, a following statement such as
“That aunt I just mentioned, Dana Page, repairs radios” can identify the
actor. A topic followed by a separate assertion does not qualify. The
same checks on both names, competing holders and original user statements
apply on replay and verified recall.

**Explicitly returning to a named relationship.** When both options
are enabled, “Back to Joan Heath's aunt. Dana Page repairs radios” can
resume the preceding declaration. The speaker may also explicitly
identify the person they mentioned, as in “That was Joan Heath's aunt
I just mentioned. Dana Page repairs radios.” Require the named source,
family role and first-person reference, followed by a full assertion.
The reference cannot grant authority to retire an older fact.
This is a contextual inference. A
speaker who silently switches to an unknown namesake could be misread.
Require the preceding standalone declaration and the exact full name of
its sole known holder in the action. The repeated source must have a
separate, current full-name confirmation. Retain the conversation and
session check alongside that confirmation on the receipt. Replay,
strict direct recall and related recall recheck both. A different
source, an intervening turn, a conflicting relative or a general topic
such as “Speaking of …” blocks this path. A later withdrawal that names
only the old object still needs a fully stated middle relationship.

The original activity check runs first. With no such activity, the store
locks the unique live relationship and original and later user messages,
then verifies each endpoint and checks for competing names, types and
roles. Require the exact source records and a strict chronological order.
The later observation records the role fact, the two original decision
references, the later action description and any replacement operation
under `familyDeclarationV1` in the existing evidence payload. The earlier
activity format is unchanged. The two forms are mutually exclusive.
There is no inferred activity or additional relationship. A correction
must still target a separate verified activity and pass the update judge.

The option adds a source check before owned fact writes, a withdrawal
check for standalone declarations, and bounded verification reads on a
match or retry. A verified activity retry returns its original result.
An altered operation or a withdrawn target cannot be written back as a
fresh activity by replaying the old extraction. Strict current action
recall checks the live role and both original bindings, with three
additional batch reads for names, types and competing roles. If the
later writer also names the source, recheck that full-name decision
in one more batch. Recover the decision ID using the same owner,
single message and plain PERSON observation as the full-name scan.
Require an unchanged first revision confirming the original source
with the same user statement. Revoking the confirmation can introduce
a second live person. Retiring that observation cannot restore the
withdrawn evidence. The same check applies to writes, correction,
replay and a broad read. A reference that omitted the source has
no such confirmation and uses the separate adjacency proof. A broad
question can return one verified activity when that is the whole set.
Use `VerifyRankedPersonActions` and `VerifyPersonActionSources` together.
Ordinary similarity retrieval does not give this source guarantee.

**A named actor with an embedded activity.** The opt-in
`ConfirmPeopleByRelativeClause` path accepts one undated writer addition
from an owned user turn. The subject must be a full name followed by
“, who …, is …” and a definite family relationship to a second full
name. Prior-fact confirmation and the writer's full-name reference
must independently identify the actor and the person anchoring the role.
The earlier role must be unique, current and filed to both people.
A prior standalone declaration needs `ConfirmPeopleByFamilyDeclaration`.
The exact statement reserves this decision for stored evidence. A
model vote cannot supply the missing relationship.

The receipt keeps the complete sentence. A live check validates
both ends of the relationship, the embedded activity, the original
evidence and current ownership. A merge collision rolls back. The
source index protects verified retries even after a fact is deleted.
Disabling admission adds no matcher, query or prompt bytes. Previously
stored receipts still require verification. The receipt cannot authorize
a replacement. With additive recall, a separate statement can explicitly
add a second object as described above. If the gate rejects the complete
pair and rejection excerpts are enabled, both citations must match.
For the embedded activity the excerpt preserves the original name and
the relationship after the clause. Stored messages remain whole.

**Replacing a previously verified embedded activity.** In the strict
writer path, a separate, literal “Correction: ” statement may correct
one such fact. The old actor receipt alone never grants permission.
Require an approved correction of the precise prior ID and the same
actor, verb, independently named anchor and original relationship.
The new value must differ. Both sole claims must have intact quotes,
bindings and owner-only consecutive user messages ordered after the
introduction in one session. Recheck these conditions under the write
locks. A stale reference, changed target or refused vote leaves the
earlier activity active. Successful replacement keeps the history
and a single directed supersession. Missing bindings on replay cannot
turn an existing writer revision into a new proposal.

With current owner-only recall and withdrawal omission enabled, only a
matching original decision, live replacement, exact quote boundaries and
current relationship allow the two slices surrounding the withdrawn
activity to remain in both chat sections. A bounded lookup checks
intact messages independently of the withdrawal rows. Missing evidence
or a failed lookup withholds affected messages. Where other consumers
require the original text, the reader can withhold a withdrawn message
but cannot supply a shortened copy. Opting out of omission retains raw
historical chat. No stored message is edited.

**Referring to the same relative.** With `ConfirmPeopleByPreviousRole`
and `ConfirmPeopleByPriorFact`, a writer can supply a single activity
whose subject gives a full name and explicitly refers back to a family
role. Keep that decision pending during contextual adjudication. Require
one current role for the named holder, even when an alternative is
unbound. The previous user statement must identify the relationship and
a different activity unless `ConfirmPeopleByFamilyDeclaration` also allows
the preceding standalone declaration. Both statements must have unique membership in the
same owned conversation and session, with strict order and no intervening
message. Missing, stale or tied evidence blocks the match.

For these returns and their scoped corrections, locate the final verb
and object in the original user text. One or more ordinary spaces can
separate them. Keep the exact object, sentence ending and subject
boundary. Tabs, newlines and intervening words cannot supply this gap.
Use the original UTF-16 offsets for the receipt and both chat excerpts.
When checking withdrawn statements, a previous-role reader can ask for
original subject evidence on a page containing repeated spaces in the
same bounded query. The store still verifies the source snapshot and
the application checks the entire assertion before removing its action.
With previous-role verification off, the query stays byte-identical.

The other endpoint comes solely from the stored introduction. Preserve
both statements as citations and record a digest of the conversation and
session on the role receipt. Moving both statements together breaks that
proof. Check aliases at both ends for competing claims.
For a standalone declaration the second message must supply a single
new activity. Exclude replacement, correction and reinforcement operations.
The store checks the exact role fact, its original message and the
conversation and session again after locking the declaration. Reject a
second relationship of this kind for the same holder, including aliases.
Record both checks in the existing declaration receipt. The missing name
does not become another observation. A subsequent correction still needs
its own independently supported reference. Either option off disables
only this combination while retaining the other option’s normal behavior.

**Correcting a value in three consecutive user messages.** Enable
both options above with `QualifyWriterReplacementsByRole`,
`RequireSameSubjectForWriterReplacements` and `BitemporalChanges`.
Start with a standalone declaration and a fully named activity. The
third message must withdraw the exact prior object and assert a
different one for the same verb. Require a full name in apposition
to a reference back to the same role. The writer must supply a single
correction with the whole quote. A topic, a pronoun or an addition
cannot identify the subject this way.

The intervening action can also return explicitly to the named
relationship. It must repeat both names, with separate confirmation
of the source person, in the original conversation and session.
Remembering a role without naming its owner cannot supply this proof.
For either form of correction, reject tool calls on all three turns.
Require the original target snapshot and an activity that was in
effect when corrected. Recheck that timing against the recorded
closure during strict recall and retry.

Find one original relationship before inspecting the activity. Require
one intervening user message in the same conversation and session.
Check the activity’s sole binding, whole quote, both unreviewed name
confirmations and their connection to the declaration. The proposed
target and old value can each veto this match. The existing declaration
receipt also records the withdrawal and a digest covering the original
order, timestamps, middle statement and correction. The subject check
revalidates the evidence after the update judge. An identity match
alone never closes the fact. A declined update can leave two open facts.

With `RequireExplicitSubjectCorrections` as well, a correction can give
the actor's full name and contrast two explicit objects of the same
action. For example, “I got that wrong. Dana Page repairs lamps instead
of radios.” The middle statement must have independently named both
people and the directed relationship. The store first looks for one
current relationship across all recognized person roles for that name,
including unresolved alternatives. Only a family relationship qualifies.
Neither object may resolve a namesake. The existing three-message check
repeats this uniqueness test, verifies the bound earlier activity and
pins both objects and the proposed target. The final check repeats after
the vote under lock. A writer labeling the retraction as a change cannot
use a directory match to bypass these checks.

`ExtractionOptions.RetireWriterTargetedCorrections` replaces those
sentence-shape checks with evidence about the claim. After the same
subject and revision checks, the repository requires the same predicate,
no hedge or identity dispute in the new fact's saved source, and the
owner's saved statements for both facts. It then supersedes under the
same lock. The hedge check (`ClaimModality`) and the identity-dispute
check are vetoes only. The writer's operation and the update judge decide
that a correction was stated. With the option on, persistence no longer
reserves a named lead for the three-turn role proof.
`IdentityResolutionOptions.LinkPeopleByExactName` sets
`JoinSoleExactNameCandidate` and `ExactNameIgnoresProximityCandidates` on
the PERSON policy. Nominees from nearby turns whose names are unrelated to
the mention are then not counted as rivals for a sole exact-name join.
With the retirement option and `OmitWithdrawnStatements`, recall first
cuts a retired sole claim by its own words (`LiteralClaimExcerpt`): when
"predicate object" occurs exactly once in the turn, as whole words and
inside the claim's saved quote, only those words become "[…]" and the
rest of the turn stays as said. It is not applied when the value appears
again elsewhere in the turn or the text looks like an instruction.
Otherwise recall elides the claim through its saved quote offsets when no
sentence-shape excerpt applies (`ProvenanceExcerpt`). It keeps the text up to the
subject's name inside the quote and withholds the turn when that prefix
would still show the retired value. With `LinkPeopleByExactName` and
`OmitWithdrawnStatements`, one more read
(`MessageQueries.UnresolvedConflicts`) finds either side of an unresolved
identity conflict on the recalled page: a claim whose subject decision
still holds `POSSIBLE_SAME_AS` proposals, and a candidate's live subject
claim with the same predicate key and another object key. Both turns
are withheld from chat until the decision is resolved.
`IdentityResolutionOptions.SeparateClaimDoubtFromIdentity` sets
`ExactNameIgnoresClaimHedges` on the PERSON policy: `ClaimModality.Hedged`
no longer holds the sole exact-name join, while `DoubtsIdentity`, the
disputed-correction check and `IntroducesNamesake` still do. When the
retirement check then declines a confirmed person's edit as hedged
(`DoubtsEdit`), it writes `(new:Fact)-[:UNRESOLVED_UPDATE_OF]->(old:Fact)`
under the same locks (`SubjectReplacementQueries.MarkUnresolvedUpdate`).
`UnresolvedConflicts` and `ContestedFacts` also follow that relationship,
in either direction. After every fact addition, one late filter
(`WithholdUnresolvedClaimsAsync`) removes contested claims from the final
facts of every route. The disabled path issues no extra read.

`IdentityResolutionOptions.ReadUnresolvedMentions` reads scanned
unresolved-mention records after `UnresolvedAsync`. Each becomes an
implied, gated mention of its first candidate
(`IdentityIngestion.RecordReferenceAsync`, owner-checked by id) and is
planned with `readerOnly`: `ReadGatedAsync` asks the reader even when a
rule already confirmed the name, and turns any verdict other than "same"
back into a pending plan. The extraction stage keeps the plan only when
its diagnostics hold `gated_same`; otherwise the record stays. A failed
read keeps the records not yet read.

`RecallOptions.AnswerFromGraphAnchor` adds a graph-anchored answer for
person questions (`MemoryContextAssembler.AnchoredAnswerAsync`,
`GraphAnswer`). It runs only when search ranked no fact and
`ReadPersonActionAsync` added and removed nothing, so the ranked routes
keep their checks. It reads the owner's people and names, the confirmed
people the question names uniquely, and their identity-bound facts
(`GetNamedPersonDetailsAsync`: no pending proposal, no name similarity).
It follows at most one possessive hop through the anchor's own
relationship fact. It selects claims that share a stemmed content word
with the question. One guard read (`MessageQueries.ContestedFacts`) drops
a claim that an undecided same-name claim contradicts. The question
grammar (`PersonAction`, `LiteralObject`) and the activity-shape rule
(`SimpleObject`) are not used on this route.

The declaration, activity and correction must be consecutive user
messages. An intervening assistant reply also breaks this chain.
Recording a new assertion and closing the old one remain separate
steps. A rejected close leaves the earlier fact live and replay of the
same receipt does not offer another vote. Chat preserves an explicit
retraction verbatim, including the reference to the old object, while
the replacement is current. If it too is withdrawn, the replacement
precedes “instead of” in the original message. The withdrawal query
can nominate the source at this interior boundary. The reader still
requires a single claim, its original owner-scoped subject binding,
the exact full quote and the same complete parse used for admission.
Only then does it keep the lead and name and omit the remainder in
both recent and relevant chat. This changes neither stored message.

On retry and strict recall, the old activity can still provide historical
evidence if this correction closed it. It stays closed. Deleting the
old activity, editing a statement or revoking a required confirmation
invalidates the proof. A mixed page uses a separate conversation batch
for these corrections plus one batch for their source confirmations.
No new model call is required. With withdrawn-statement filtering,
keep the user’s complete correction, including the retraction. Elide
the old assertion in recalled chat. A later invalidation can also
remove the corrected assertion from the excerpt. Stored chat is unchanged.

**Correcting a named relative’s activity without repeating the old value.**
With those same options and full-name mentions, the third turn can open
with “Correction about …” or “Let me correct what I said about …” and
identify the source by full name and possessive family role. A separate
sentence must name the actor and state one new value for the same verb.
Only that exact speaker correction can qualify the implied full-name
reference despite the reporting verb. Require the whole quote, one
ordinary actor observation, a separately confirmed source and one writer
correction. Neither two raw names nor a fact alone provide this proof.

The intervening action may itself explicitly resume the same named
relationship. It can also identify the same relative by role and full
actor name alone if that return already has its own verified link to
the preceding declaration. This case requires an explicit “same” reference
and a single literal action. Reject an added activity or a mere reference
to a discussion. Check the original conversation and session again, then
verify the source person's full-name decision on the final correction.
Without that name the final turn cannot correct such a return.

Find the sole current claim independently of the writer’s
target ID, then compare the ID. Require three consecutive user messages
without tool calls. Reject a future-effective activity or a changed
middle decision. Under the owner and fact locks, verify the sources,
unique bindings and exact proposed pair before asking the update judge.
Release those locks for the verdict, then repeat the checks before
closing. This adds a verification transaction for eligible pairs. A
failed check blocks the generic same-subject fallback for that family
correction. Recheck the historical edge on strict recall and retry.
Stored messages and superseded facts remain available for audit.

Verify both bindings, any earlier action, both full quotes and the
relationship again under the write lock. The option adds no inferred
relationship or model call. Grouped recall and strict current selection
recheck the earlier statement. Under `VerifyPersonActionSources`, one
batched conversation lookup and the three checks of names, entity types
and competing roles cover these indirect references. When an activity is
withdrawn, omit the exact withdrawn clause from chat only if the binding
and the complete original statement still match. The option defaults
off. When disabled it adds no matching, read, prompt or decision change.

**Reciprocal family references.** With prior-fact confirmation and
`ConfirmPeopleByReciprocalRole`, one new action can refer to an earlier
relationship from the holder's point of view. A relative clause must name
the other person. The full-name scan must independently resolve that
reference to the original source. Both original people, the directed role
and an earlier activity by its holder must share a verified introduction.
The later description limits which stored roles can qualify. For instance,
“mother” permits either “daughter” or “son” in the earlier statement.
Only that statement supplies the stored predicate. No reverse edge is added.

The receipt keeps the later reference decision ID alongside the spoken
role. Recheck the two full statements, message order, name uniqueness,
competing roles in both directions and the second decision when binding
and when verifying the selected answer. A second possible holder, even
one without an activity, prevents confirmation. This path adds bounded
Neo4j checks and no model call. It defaults off. With the option off,
the writer does no extra matching or lookups and existing receipts keep
their serialized shape. Strict recall still checks stored receipts.

**Agreement with a contextual decision.** A contextual confirmation normally
finishes identity selection before the prior fact check. To keep independent
support for a later activity, enable `PreservePriorFactOnAgreement` together
with `ConfirmPeopleByPriorFact` and `DeferUncertainPersonReferences`.
The writer must propose one new action and name the actor and the same
directed role. Both complete statements must be cited, in either order.
The store checks the candidate snapshot and re-evaluates the person policy
under the owner lock. Only a single eligible person matching the verdict can
receive the proof. The original introduction, endpoints, activity and source
must then pass the same checks as a pending proposal. The store keeps the
verdict and its citation order. If the extra check fails, ordinary contextual
revalidation still applies. A contextual verdict alone cannot supply this
proof. A stored triple with the same current key, an object matching either
name, a replacement, a repeated relationship write or a reviewed decision
cannot use the option. It defaults off and then adds no queries, calls,
prompt changes or receipt fields.

Another supported subject names both people and their exact personal role.
For an already established pair of people this can include an individual
occupation such as coach, lawyer or architect. The same role must occur
in the original introduction. It can qualify the new statement only after
the normal person, activity and binding checks. It does not extend the
roles that can supply a missing person's type. Replay, full activity
verification and withdrawal excerpts recognize the same description.
For these additional occupations the activity set requires that same
role in the later statement. A prior activity alone cannot qualify it.
For an occupational description without a separately retained relationship,
an excerpt requires both offsets to cover the full statement.

The role and the full name can form a single subject in either order.
The reader checks the intervening punctuation as a pair, including
parentheses and dashes. A role introduced by “As” must be followed by
the exact named subject. Only the complete main action can be removed
on withdrawal. These additional forms require full source offsets for
an excerpt. If the role is also stored from that turn, its subject,
predicate and object must agree and both quotes must cover the message.
The original message stays intact. The same role interpretation runs at
initial qualification, binding, replay and complete activity lookup.
Common conjunctions and negative, time and place modifiers can make a
proposed action ineligible, even on a previously supported subject.
The check is deliberately conservative, including declining potential
adverbs ending in “ly”. It can miss nouns and cannot verify general
English semantics or the truth of a writer's extraction.

The original introduction can itself describe the actor in parentheses,
between dashes or commas, or before the name. For these additional forms
the role and activity must each cite the entire original message, the
full activity must end the statement and the later turn must independently
name the same source, role and actor. The store verifies that evidence
again on replay and when returning the full activity group. A bare name
or a reference to the earlier activity alone cannot use these extra forms.

**Current statement and read-only history.** A self-contained return can
have one target message and additional turns in the extraction window.
Prior-fact qualification checks the target ID against both the observation
and its context, then locates one original fragment for that ID. A second
target, absent target text, conflicting fragments or a fragment claiming
another origin cannot provide this evidence. Role corroboration and
competing assertions use the same test. A successful confirmation cites
the current message and the earlier statement independently retrieved from
the store. Earlier chat never becomes a source of the new fact. The first
introduction may itself have read-only history. Both original observations
must identify the single target of their extraction window. On a broad
read the role and first activity must still cite that same live statement.
The reader checks the original decision and binding for each person.
It only accepts a later automatic confirmation with its own matching
snapshot and two verified citations. The number of fragments in the
introduction does not establish a confirmation.

The original introduction may nominate both people for review. In this
case the store requires one exact actor and one extra candidate nominated
solely by read-only history. The extra ID must match the verified source
of the original directed relationship and the stored introduction must
match the supplied earlier text. Both candidate snapshots are checked
again before committing. A second plausible actor, a different source
or a changed introduction keeps the decision pending. One full name
contained in the other, ignoring case and accents, also blocks this
shortcut. A shared surname alone does not.

**Repeated activity with a named role.** With `PreserveRepeatedRoles` and
`ConfirmPeopleByPriorFact`, a single, fully quoted, untimed user assertion
can repeat an existing activity. Merging by owner and triple would replace
the citation that established how this activity relates to another one.
For a plain writer add naming both people and their relationship, check
the open merge key under lock before fact persistence. Use the same
canonical subject, predicate and object as the merge, including case
folding. Keep the existing source if the triple has a current subject binding to a person under
the same owner with a different source and no pending alternative. A soft
invalidation on that node also survives. Historical bindings alone cannot
block the write. With `DeferUncertainPersonReferences`, a tentative
reference or a pending full-name plan also gets this protection. The
plan can concern an explicit namesake. The fact key lacks a person ID,
so two different people can share it even when the identity resolver
correctly defers the second person. Check under the existing lock before
writing the fact. A different object uses its own key. This costs one
lookup for an eligible operation. An embedded relative clause retains
its separate create-or-rollback rule even if its role becomes invalid
between extraction and persistence.

The new identity observation follows its own decision path. The fact
outcome is `Skipped` with `MEMORY_FACT_CITATION_PRESERVED` and no fact ID.
No earlier fact is closed. The observation records the skip in its
diagnostics. An identical retry with that observation cannot recreate a
subsequently deleted or superseded activity. A verified declaration can
still identify the person independently. The repeated observation cannot
bind a fact. Recall still checks both original sources.
With repeat protection enabled, the existing owner and source lookup
also rejects a replay that omits the original observation. If the actor
decision was already committed without the skip receipt, the duplicate
write fails atomically. This keeps the earlier citation intact.
This guard leaves corrections, dated claims, mixed operations and the
default writer path unchanged.

**Repeated role plus new activity.** `PreserveRepeatedRoles` is an additional
opt-in under `ConfirmPeopleByPriorFact`. The ordinary atomic writer path
can accept two operations from one user message in either order. One
restates the exact directed role. The other gives the holder a new
activity. Each fact may cite the entire message. A verified return can
also use two precise quotes as described below. The other person's implied
reference must be confirmed independently. The store proves the original
introduction and action using their own decisions, bindings and quotes
before admitting the later statement. A new role cannot prove itself.

For a verified repeat, the original role stays current with its original source. A versioned
assertion in the new actor decision's backend receipt records the second
statement. It has no binding authority. The receipt and the new action
commit together. The role outcome reports `AlreadyStored`. Its confidence,
mention count and update time stay unchanged. With both options enabled,
fact ingestion checks the source messages for a previous repeat receipt
before an ordinary write. Exact replay checks the receipt, original
sources and live activity binding. A different retry of a recorded pair,
a colliding activity or a closed relationship in the recognized pair
causes the atomic write to fail. Applied-once ingestion, corrections, dated claims, additional
operations and shared scopes are outside this path. Disabled adds no query
or change to writes or prompts.

For a verified repeat, identity-evidence v8 indexes the later message
and owner on the original decision revision. The first successful
activity binding records that key in the write transaction, after
checking for earlier receipts. A changed extraction containing facts
must pass the same check even after the owner deletes the activity.
The lookup reads at most 17 candidates, rejects overflow above 16 and
verifies the typed receipt. Owner transfer rebuilds the key from the
remapped receipt. A new message with the same wording has its own key.
The migration needs a surviving subject binding to identify an older
receipt. It cannot restore protection for previously deleted bindings.

For a verified repeat only, the two ranges can meet on one occurrence
of the holder's full name. The first quote begins at the start of the
statement and ends after the name. The second begins at the name and
continues through the final period. Together they must form a literal
possessive role followed by that actor and one affirmative activity.
The name can be set off with commas. The original introduction must
still be independently grounded in whole-message quotes. Separate
occurrences of the same name, a partial token or an extra clause fail
this check. A competing claim can use the same overlap where the current
statement is unambiguous but the earlier evidence cannot prove identity.

Version 2 of the repeat receipt records both original ranges. Version 1
retains its existing whole-statement representation. Binding, exact
retry, ranked verification and complete activity recall compare the
activity's own range with the receipt. The decision cites the complete
statement as context. It cannot change the writer's quote. When
`OmitWithdrawnStatements` is enabled, a matching split citation can add
one bounded read for the page to verify the corrected action, its
original decision, the earlier message and the live role endpoints.
The excerpt keeps the shared name. A disputed role uses the separate
check below. Insufficient evidence leaves the original message in chat.

**Competing role assertions.** A second user statement can repeat the
same directed triple while naming a different person. Under these same
options the store can keep the earlier fact and create a separate
`IdentityRelationshipObservation` for the later claim. The ordinary
writer must supply two fully cited facts, two full names, a confirmed
source, a pending or new actor, one owned user root and a fresh activity.
The source must literally include both names, the role and the activity.
This identifies evidence to retain. It cannot authorize a merge.
The operation reports one relationship observation and one activity.
Its observation ID is available on the relationship outcome. The
observation records the directed decisions and original claim. Only the
activity receives a new fact binding. Its subject follows the later actor.

The version 1 competing claim uses two whole quotes. Version 2 preserves
both ranges when a supported possessive description and the terminal
activity share one full name. The same span check runs on write and
owner transfer. Replay requires the original binding, live activity,
stored ranges and claim. Separate occurrences cannot justify sharing
an actor decision across two independently quoted sentences.

An unfamiliar relationship word can also match a previously stored
directed triple. A fully quoted literal possessive with a single
lowercase role word, one named holder and one simple affirmative activity
can protect that earlier claim. This path supplies no identity evidence
and does not extend the vocabulary for role-based answers.

The current chat reader can verify a competing observation in the same
bounded page read as a confirmed repetition. It checks the closed activity,
the original role and the one live observation on the later user message.
It compares that message with both initial decisions and verifies that the
activity remains bound to its own separate actor. One rejected candidate
can leave that observation intact. The new revision must reproduce the
original words and context. A confirmation, further reviews, missing
witness or conflicting owner cannot authorize this excerpt. The exact
terminal activity can then be omitted from both message copies. Keeping
the role wording makes no claim that the two people are the same.

With current ranked person verification and repeated-role preservation,
an unfamiliar lowercase predicate of two full names can trigger a separate
lookup when the question names its holder or source and predicate. One
batch checks up to 64 ranked IDs against live competing observations. An
exact dispute vetoes that fact and brings the holder's ranked actions into
the ordinary subject check. An unavailable lookup withholds the possible
links without using the unverified spelling to reject other activities.
A read-only host can make this check without running a writer. An unfamiliar
word never creates a new traversal route.

The observation stays outside general and period relationship projections
and cannot authorize automatic closings. Current role verification, related
traversal and qualification by the original introduction check for a live
claim with the same owner and original fact ID. Rejecting a proposed
identity leaves the competing role in force. Confirming the later person
moves that activity to the confirmed identity. Revoking the confirmation
returns it to the separate observation. Neither operation ends the role
dispute or changes the earlier citation. Replaying a review returns its
original receipt and the current decision without reapplying the change.
Ending the observation by ID
or withdrawing its source releases that veto. This grants no new proof.
The original must still qualify on its own. For this two-operation shape,
collision detection precedes acceptance of the quote ranges. If the owner
already has that exact role, any incomplete range outside the verified
overlap fails the transaction. Neither the original role nor its two bindings
can be overwritten by that incomplete assertion. The new activity also
remains unstored. This check alone does not reject a first relationship.
A changed retry, a closed claim
or an activity collision fails atomically. Owner transfer checks the stored
references and remaps them together. It does not import the conversation.
The identity-evidence v7 indexes support checks by original fact and by root.
Plain text search and recent messages can still quote a disputed statement.

The first binding of a prior-fact confirmation is limited to one subject.
The store reads the fact in the same transaction, checks its owner, exact
source, exact quote and actor, then matches its action against the proof.
Replaying that binding remains idempotent. A second fact or a different
slot needs separate evidence even if it shares a message and spelling.
For example, “Mila Ray, Nina Hart’s cousin, plays chess” repeats the
relationship, even though it does not repeat the earlier activity. The
writer must propose just the later actor and one action. If the full-name
scan appends a reference to the other person, the store saves that
reference first and requires its confirmed identity to match the
original source binding. A downgraded reference cannot authorize the
actor. A bare role,
an introduction of another relative or a change of actor is insufficient.
The directory must uniquely resolve both names under this owner. Only a
first-hand introduction with one independently bound activity is eligible.
The store reads the earlier activity through the role and reuses the
action and relationship checks below. It also checks the source person's
original decision, current bindings and the live spellings of both names.
It checks up to 64 current claims under this owner for the same role,
including recognized synonyms. A second claim under any known spelling
of the source, including accent variations, or an incomplete check
prevents automatic confirmation and reuse of the proof.
This additional work runs only for an eligible relationship qualifier.
The receipt records the exact qualifier and both complete user statements.
Replay and broad activity recall require the matching proof. The withdrawal
option can keep the literal relationship when omitting the new activity
from current context. It never rewrites the original message.

The Neo4j store checks fresh policy and candidate snapshots and the owned
name roster inside the write transaction. It locks and verifies both user
messages and the earlier fact. The prior assertion must stand alone or
share the message with one direct role introduction. Two separate sentences
can appear in either order. In a single sentence, the actor must satisfy
the role and activity grammar used by holder capture. This includes a named
holder followed by a relative clause or a holder who performs both actions.
The final period is optional. When the holder and activity are separated
by other words, the citation preserves the entire original statement.
An introduction requires a separate check
under the same write lock. The current relationship must come from the
same message. The two bindings must identify the named source and the
holder of the earlier action, whose original decision must match. A known
hypothetical opener, a quoted example or an extra sentence blocks confirmation.

After those checks, one bounded read looks for another live entity type
under the same owner using the person's name or the introducer's name.
This includes canonical names, aliases and observed spellings, using the
same word and accent folding as person recall. A conflict or incomplete
page leaves a new assignment pending. The store declines to rely on an
old receipt under the same conditions. The page must contain fewer than
1,000 live non-person entities, each with a name, at most 64 aliases and
64 observed spellings, and no spelling longer than 256 characters.
This read cannot prevent a competing name from being added later.

The action must still be the sole current value
for that subject and predicate, with a matching direct subject binding,
original source and first observation. A previous contextual join cannot
bootstrap a new one. The decision cites both turns. Only the new turn
supports the new fact. The store records the supporting fact and decision
in its receipt, including the introducing relationship and its source
identity and decision when applicable. It checks them again before
extending the decision. For an older receipt without an introduction field,
the store verifies the complete current relationship against the original
text and holder before comparing the four original proof fields. Such
receipts lack a historical relationship ID to compare. Losing
that support after commit blocks replay and requires review. It does not undo
an existing decision or hide a later independently stated detail.

The option defaults off. Ordinary writes issue no extra query, use the same
prompt and receipt and make no extra model call. Replaying a decision already
made with this option still verifies its recorded evidence.

**Remembering a distinction across turns.** A fact can name someone the writer
omitted from its entity list. Ordinarily a refused implied reference leaves no
identity decision. When `IdentityResolutionOptions.RetainDistinctPersonMentions`
is on, a separate check can preserve the user's distinction for review. The
writer must supply a current fact whose own source quote explicitly distinguishes
a full name at one endpoint. A single user turn can propose at most one such
person. Multiple competing introductions, a name already covered by an identity
decision, a relationship operation, an exhausted mention allowance or an
incomplete candidate lookup skip this step. It uses the existing English
distinction check and may miss other phrasing.

The candidate lookup has no stored reference or adjudication budget. It may
use a configured embedding service. Only a pending proposal with one existing
owner-matched person of that exact name can proceed. Neo4j rechecks the
prepared fact, the current user message and the bounded roster of live names
in the identity transaction. The usual decision and fact bindings retain the
observation for review. Withdrawing the fact alone leaves the name contested.
A later bare name cannot establish continuity while both people are visible.
Reviewing the distinction does not retroactively attribute later unbound facts.
The option needs owner-only scope, no host identity provider and no automatic
sole-name policy for people. It defaults to false with no extra reads, writes
or prompt changes. When enabled the extra observation can affect later prompts.

**Missing people in a family introduction.** The independent
`IdentityResolutionOptions.ObserveQuotedFamilyIntroductions` switch covers one
user statement with a fully quoted family relationship and one fully quoted
present action by its named relative. It requires the store-aware writer,
entity and fact extraction, an owner-only scope, identity evidence, two mention
slots, no host identity context and no sole-name joining. The writer may supply
either endpoint as a new person or omit both. Its raw output remains intact.
Both supplied observations take the ordinary path when present.

The reader checks the direction, the two distinct full names, their single
occurrences and the literal terminal action. The grammar covers a limited set
of English possessives, coordinated clauses and descriptions. Job titles,
two separate mentions, negation, replacements and dated claims do not qualify.
An original statement may describe a named member of a family using
an indefinite article. A whole quote of “Ivy Green, a sister of Mira Stone,
paints murals.” establishes the directed relationship and a separate
literal action. Both facts and their original bindings must agree before
this can support a subsequent role reference. The same description cannot
identify a returning person or the subject of a correction. Uniqueness
checks still apply when following the relationship.

For each omitted person an exact candidate check runs without fuzzy lookup,
query embeddings or adjudication. A policy can also nominate people from
earlier messages in the extraction window. A result with a candidate or an incomplete
exact lookup cannot supply a missing person. The proposed observations remain
outside ordinary entity preparation. A proposal from the existing
`ObserveQuotedRoleHolders` option takes precedence when both are enabled.

Inside the owner transaction the writer compares the prepared facts, source
ranges, observation contexts and statement again. Neo4j checks the single
current user message and reads a bounded page of the owner's live entities
of all types, including canonical names, aliases and bound spellings.
An ambiguous surface or a full page of 1,000 entities prevents recovery.
An existing unversioned triple under a different source aborts an otherwise
eligible proposed write to preserve prior evidence. A failed check for a new
person leaves the original writer operations subject to ordinary validation.
Only two committed new decisions can support the optional bindings. A later
confirmation requires separate evidence.

The original decision revision records the recovery. With this option enabled,
owned fact writes check the source messages for a previous recovery before
the ordinary upsert. An intact retry returns the existing facts without giving
them another mention. A missing, changed, withdrawn or deleted part of the
original proof refuses the retry. This check covers introductions recovered
by this option while their original observation and source still exist.
Disabled by default, this switch adds no writer prompt, proposal, embedding,
adjudication, database read or write.

**Missing people in a standalone declaration.** The separate
`IdentityResolutionOptions.ObserveQuotedFamilyDeclarations` switch
can recover the two people in “Ivy Green is Mira Stone’s sister.”
The writer must still supply the single directed relationship as
a fact with the entire user message as its quote. The option uses the
same owner, writer, validation, exact name and mention budget checks as
first introductions with an action. Either or both people can be missing
from the writer’s entity operations. Both must be new. A partial quote,
tool call, reference to an existing person, pending identity, alias,
additional closing or time-qualified fact cannot supply this proof.

The original raw extraction stays intact. The optional lookup uses
at most two more exact candidate checks without embedding or adjudication.
Under the owner lock, recheck the statement and the bounded current name
page. Require a newly created relationship and two new identity decisions.
An earlier fact on the same message or an existing unversioned triple can
abort the transaction. Store the recovery on both first decision revisions.
Neither establishes who the speaker means on a later turn.

With this option on, owned writes with a source check for earlier receipts
even if the writer drops the entire fact on retry. One lookup covers the
two people and the bound fact. With a receipt, check the unchanged live
statement and relationship, then both original decisions and bindings.
An intact retry reports two people and one fact already stored. Newly
implied references must agree with those people. A confirmation alone
lacks the original operation and quote and fails the retry. Neither a
missing binding nor a changed decision can revive a removed fact. Keep
the capture option enabled for retry protection. Detection depends on
the source still being linked to an original entity or the bound fact.
This option defaults off. Off adds no prompt, lookup, embedding or write.

**Reading a standalone declaration before completion.** With
`LlmExtractionOptions.MemoryWriterReadFamilyDeclarations` and the
declaration option above, the selected built-in event-identity writer
delegates a small set of single English user assertions to extraction.
The reader checks the whole target for one directed family relationship
between two full names. It uses no earlier context or candidate names
to supply words. A match narrows the owner's read scope to private
evidence before either name is planned. The write must have the same
owner. Ownerless and shared writes cannot select this route.

The proposal retains the exact source, owner and required operation.
It goes through validation and embedding preparation. No inferred fact
end can start an adjudication. An existing receipt must still have
the original text, relationship, two decisions and live bindings.
Without a receipt the write requires two new people and a new fact.
Recheck the receipt inside the same transaction after binding, including
name collisions across types, aliases and competing directed roles.
A conflict fails the operation. There is no unbound fallback write.
Application operation IDs keep their own applied-once receipt semantics.

**When the writer handles the turn.** A quote can contain both names
and still describe a denial. With the local declaration options above
and `DeferUncertainPersonReferences`, extraction checks proposed family
facts on a single owned user turn against the original message. It
masks each full name separately before looking for a question, denial,
quotation, reported speech or other uncertainty in the same sentence.
An immediate retraction can also qualify the statement. The writer
cannot remove these cues by shortening its quote.
This veto accepts hyphens and straight or curly apostrophes between
letters in either name. A possessive suffix cannot supply part of a name.
The text check still requires the original punctuation. A shorter name
cannot match across a longer name's internal apostrophe. This applies to
both proposed facts and confirmation by ID. The positive declaration and
identity readers keep their existing name rules.

The original message and raw proposal remain available. A veto records
a skipped `FactValidationFailed` outcome before the fact can supply a
person, support an identity decision, persist or replace an earlier fact.
When the writer instead confirms an existing fact by ID, reinforcement
applies the same check to the live, owned fact it already loaded.
A veto skips both the mention increment and the confidence boost.
The proposed ID remains available for audit. The fact stays live and
other confirmations proceed. No additional lookup is needed.

Explicit entity operations are still evaluated separately. This check
does not validate direction or prove truth. It does not cover short
names or separate relationship operations, or repair prior records.

With the switch off there is no parsing, query or change to a request.
The same applies to custom writers, imports and pre-extracted results.
Direct writer calls remain unchanged. A skipped chat completion saves
neither the host's fact embedding nor the cost of checking the store.

**First mentions inside a quoted role statement.** With
`IdentityResolutionOptions.ObserveQuotedRoleHolders` on, the store-aware writer
can supply a role and one to four actions while omitting the new person's entity.
For example, “Eva Dale's brother, Hugo Lee, makes pottery” gives both the
object of the role and the subject of the action. Extraction accepts a single
user statement with one source person. By default the source must have a new,
explicit observation and both operations must quote the entire statement.
With the additional `ObserveRoleHoldersForConfirmedSources` opt-in, an
independently accepted reference to the source's exact full name can qualify.
For that confirmed source the role quote can end with the holder's full name
and the action quote can start with it, provided both cover the very same
occurrence and together account for the entire assertion. The holder's name
must appear once. The check separates the literal action from the words that
attribute it. It accepts a direct apposition, a relative clause introduced
by “who” immediately after the holder, or two predicates sharing that holder
as subject. “The brother of A is B, who makes pottery” and “A’s brother
is B, who makes pottery” both place B directly before the clause. The
same direction check applies when verifying the original evidence for
a later activity. “B is the brother of A, who makes pottery” leaves the actor
unclear and supplies no new observation. The recognized English roles and
present-tense forms are deliberately limited.

For several actions the writer must quote the entire assertion on every
operation. The role and actions can arrive in any order. Each action needs
a distinct present-tense verb and a short lower-case object. The parser
consumes every literal verb and object, with an explicit “and” before the
last action. It refuses separate subjects, recognized embedded clauses,
duplicate predicates and unaccounted text. An omitted or changed fact during
preparation prevents the optional observation. This is a conservative English
pattern, with no general syntactic or semantic disambiguation.

The role supplies the missing person's type, so the recognizer also checks
for common English institutional endings such as “Clinic”, “Group” or
“Academy”. For a single action it rejects explicit alternatives, negations
and conditions embedded in the reported object. These checks can miss
unfamiliar wording or decline a legitimate name. Inside the same write
transaction the message check also looks for an exact, case-insensitive
match to the holder on a live non-person entity of the same owner. This
includes the entity's name, canonical name, aliases and identity surfaces.
It can scan the owner's other entities without an additional round trip.
Conflicting evidence prevents the optional observation. The original
writer facts still follow normal persistence rules.

The additional plan has no reference or adjudication budget. Candidate lookup
can use the configured embedding service. Only a new decision from a complete
exact lookup proceeds. The proposal stays outside ordinary entity preparation
and has no stored embedding. Inside the identity transaction Neo4j locks and
checks the owned user message and reads a bounded page of names and aliases.
An edited or withdrawn message, a competing name or an incomplete page drops
the proposal. A new source and holder must both be absent from the roster.
For an existing source the repository first saves and revalidates the source
decision in the same transaction. The target must still be the same person,
the only match for the source, with no match for the holder. A bounded read
then checks for an earlier live bound fact before the new facts are written.
An unresolved source or holder cannot qualify. Both names still require the
same checks on the wording. Accepted observations use existing decision and fact
bindings. The option requires an owner-only scope, room for two mentions,
no host identity provider and no automatic sole-name join for people. Off by
default, it adds no matching, candidate read, embedding, query or write.

The synthetic `graph-identity-writer` arm explicitly enables `MemoryWriterEventIdentities`.
Unit controls for the unchanged default prompt and event-shaped writer output
pass in the current .NET8/9/10 matrix. The real physical-event hop passes; a remote identity remains Pending, so automatic expansion is not guaranteed.

**Writer references and operation contract (ILC-07/08).** In the same mode every operation carries a
`ref` field. An entity operation may set it to the label of a stored entity shown in that call; the
writer maps the label to the stored ID and keeps it only for an entity add whose quote it located
(`ExtractedEntity.Reference`). Evidence-based identity treats it as untrusted contextual evidence: it
must name a Pending, adjudicable candidate that no identically named candidate competes with, its
quote must be in the current turn, and the entity type's `AllowContextualConfirmation` decides
between confirmation and review. No model call is made; whatever is refused reaches the adjudicator.
The reply is schema-constrained; actions, text/ids, quotes, references, the `Name (TYPE)` entity form
and the event observation of every event-subject fact are checked; one targeted correction call is
made only when a check fails; what still fails is dropped (never coerced) and reported in
`UnifiedExtractionResult.Outcomes`. **Candidate source hydration (ILC-09):** with
`IIdentitySourceProvider` registered (Neo4j registers it), an eligible contextual decision with call
budget left also offers each candidate's own source text (at most two roots per candidate, 32
fragments, the byte budget), read in the decision owner's scope and re-validated when the decision is
written; missing or omitted sources are reported as diagnostics. **Context-rooted candidates (ILC-13):**
`EntityIdentityPolicy.ReviewContextRootedCandidates` (default false) nominates same-type entities observed in the
window's read-only context turns (`ExtractionOptions.ExtractionContextTurns`) for review, so "the cutover" said right
after "the go-live" reaches the adjudicator with both turns even when the writer names it differently. A free offline
calibration on three recorded runs rejected name-to-sentence similarity as the nomination signal: it ranked a different
event (0.55) above the right one (0.53). `IdentityResolutionOptions.ApplyConversationalPolicies()` applies the measured set
(EVENT, PERSON, ORGANIZATION confirmable by checked contextual evidence; places and things, LOCATION and OBJECT, too when
`ConfirmPlacesAndThings` is turned on, except that a place's or thing's "same" stays for review when the turn gives it
to another named person than the candidate's name does; everything else review-only), and
`IIdentityDecisionRepository.ListPendingAsync` gives hosts a bounded review queue of open proposals,
`CountPendingAsync` its size, and `IdentityMatchKey.For(decision)` one stable line of what decided a decision and
what held it back ("same by writer-reference", "possibly-same: ambiguous-name, uncertain", "new: different"),
also from a stored row's parts (`IdentityMatchKey.For(status, review, diagnostics)`). For a review,
`ListForEntityAsync(entityId, ownerId)` reads the decisions whose record names an entity, and `IdentityExplanation`
reads them: `HowResolved(id, decisions)` lists the decisions that resolve to it, oldest first, each with its match key,
and `WhySeparate(a, b, decisions)` says why two identities are apart (`proposed`, `rejected-on-review`, `different`,
`offered-not-chosen`, `never-offered`) with the decision behind it.
The integrity check (`IMemoryIntegrityService`, `agentmemory integrity`) adds the warning
`identity.likely-duplicates` (RM-311): per owner and type, the pairs of live entities that are probably one
thing (the same name once case, accents, punctuation and a leading "the" are folded; an alias that is the
other's name; a one-word name that is a word of the other's; a token-sort ratio of 90 or more), leaving out
the pairs an open proposal holds. Pairs, not verdicts.
`IMemoryDoctor` (TOOL-doctor, `agentmemory doctor`) is one read-only check of a host's memory: the database round trip,
what each leg runs at, traps in the host's own options (identity with nothing that can confirm a repeat, recall waiting
for its read note, no idle-connection check) and store health (the integrity rules, open proposals, creation times
stored as text), each finding with its fix.
