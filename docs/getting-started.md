# Getting Started — Agent Memory for .NET

For the Python speech integration, install the adapter into the speech server's environment, activate the private profile with `agentmemory-mds setup`, then run `agentmemory-mds doctor --live`. Pass `--keep-warm` to setup for an embedding model that evicts after inactivity. [Speech setup and example configuration](../integrations/agentmemory-mds/README.md)

## Optional Mind contract inspection

After normal signature/lock/policy verification with `PackFamilies.LoadComposite`, an experimental host
may explicitly call `AgentMemory.Extensibility.Ampack.MindReader.Read(family)`. The result contains the
validated job, deterministic core/hash, signed stage variants and requested tool/knowledge interfaces.
Reading is inspection, not activation. The application must separately select a mode, validate its own
handlers/grants and real knowledge, and attach instructions outside relevance ranking. `MindKnowledge.Bind(mind, loadedPacks, now)`
checks the knowledge: for each need, the loaded pack whose `assets/knowledge-contract.json` meets it, or why none does; a
host checks it before switching a Mind on in full, and again when its loaded knowledge changes. A Mind's relationship
member is a definition pack, with no records for the importer to write, so its schema comes from applying the composed
set (`ModuleMigrator.ApplyAsync`); until then every pack view in that composition reports its migrations pending. There is no new
DI option or schema to activate, and existing applications incur no store/model calls or prompt changes.
Unsupported conventions remain inspectable as verified data but cannot bind behaviour.

## Optional local working copies of knowledge packs

An experimental host can explicitly activate the owned schema:

```csharp
services.AddNeo4jAgentMemory(neo4j => neo4j.Extensions.Add("pack-local-state"));
```

Bootstrap/migrate it before constructing `Neo4jPackLocalStore` with the runner, actual isolation policy
and verified packs. `MountAsync` captures protection; `ConfigureAsync`/`WriteAsync` require the current
committed revision. Automatic writes additionally need explicit learning permission and persisted
source-message ownership and an excerpt present in the persisted user text. Bind both old and new verified
bases during an upgrade; call `CheckMountAsync` before changing the host composition. `MountAsync`
rechecks under lock. Schema activation alone grants no write authority or ingestion provider.
Reopen the same application/owner scopes for UI and tool calls as for retrieval. See the
[extension contract](extensions/pack-local-state.md) for history, upgrades and limits.

When retaining an installed archive, `PackArchiveUpdates.MergeAttestations` combines newly carried
evidence with earlier notices only after both copies verify whole and have identical signed content.
It performs no IO. Apply verified withdrawals to persistence before importing or retaining a shared base.

Pre-search routing is separately opt-in through `ContextCompiler.ApplicabilityPolicy`. Leave it absent
for the unchanged exhaustive path. Evaluate coverage and total latency before pruning; applicability
scores do not share the memory-record gate's calibration.

**Prerequisites covered:** .NET 8, 9, or 10, Neo4j, NuGet packages, DI configuration, first memory store.

The Aspire sample enables its SDK's CLI bundle (`AspireUseCliBundle=true`). Its AppHost build/run
uses the matching Aspire CLI tooling rather than the legacy standalone orchestration packages.

For the opt-in local coding-agent HTTP/MCP host, see [the coding service guide](coding-service.md).
For a remote MCP resource server, see [HTTPS/OAuth configuration](coding-remote.md); deployment and
external authorization-server setup are explicit steps, and remote writes default off.
Its optional [memory page](coding-service.md#local-memory-page) lets you inspect history, propose
sourced corrections and close memories; set `enableBrowserUi` explicitly to enable it.
For Copilot CLI and VS Code Local, see the [MCP and session-start templates](../samples/CodingMemory/copilot.md).
For Codex, see the [paired-hook and MCP templates](../samples/CodingMemory/codex.md), including the
separate client/provider configuration boundary.
It uses .NET 10, separate project databases, project credentials and an explicit inference provider.
The [Claude hook sample](../samples/CodingMemory/README.md) adds opt-in automatic recall/write hooks
and explicit MCP tools, with private client configuration and no automatic installation.

For Agent Framework hosts using background extraction, opt into pending-turn context with
`services.AddAgentMemoryFramework(options => options.IncludePendingTurns = true);`.
This keeps outstanding user turns visible within the same store, owner and session while they are
being learned. See [limits and lifecycle](agent-framework.md#reading-a-turn-while-it-is-still-being-learned).

---

## 1. Prerequisites

| Requirement | Version | Notes |
|-------------|---------|-------|
| .NET SDK | **8.0, 9.0, or 10.0** | [Download](https://dotnet.microsoft.com/download) |
| Neo4j | **5.x** | Local, Docker, or [Neo4j Aura](https://neo4j.com/cloud/platform/aura-graph-database/) |
| Embedding provider | Any MEAI-compatible | OpenAI, Azure OpenAI, or another `IEmbeddingGenerator<string, Embedding<float>>` implementation |

### Neo4j via Docker (quickest local setup)

```bash
docker run \
  --name neo4j-memory \
  -p 7474:7474 -p 7687:7687 \
  -e NEO4J_AUTH=neo4j/password \
  neo4j:5
```

The browser UI is available at `http://localhost:7474`.

---

## 2. Installation

### Option A — Meta-package (recommended for most projects)

```bash
dotnet add package AgentMemory
```

This pulls in `Abstractions`, `Core`, `Neo4j`, `Extraction.Llm`, `Observability`, `Enrichment`, and `Extraction.AzureLanguage` in one reference (the last three are inert until wired via the opt-in `WithObservability`, `WithEnrichment`, and `WithAzureLanguageExtraction` registration methods).

### Option B — Individual packages

Install only what you need:

```bash
dotnet add package AgentMemory.Abstractions
dotnet add package AgentMemory.Core
dotnet add package AgentMemory.Neo4j
dotnet add package AgentMemory.Extraction.Llm     # optional: LLM-based extraction
dotnet add package AgentMemory.AgentFramework     # optional: Microsoft Agent Framework
dotnet add package AgentMemory.SemanticKernel     # optional: Semantic Kernel
dotnet add package AgentMemory.McpServer          # optional: MCP server
dotnet add package AgentMemory.Observability      # optional: OpenTelemetry
dotnet add package AgentMemory.Gate               # optional, experimental: the retrieval memory router (a judge per memory)
```

---

## 3. Configuration

### 3.1 DI registration

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using AgentMemory.Core;
using AgentMemory.Core.Stubs;
using AgentMemory.Neo4j.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);

// 1. Neo4j infrastructure — reads Uri/Username/Password from config or environment
builder.Services.AddNeo4jAgentMemory(options =>
{
    options.Uri      = "bolt://localhost:7687";
    options.Username = "neo4j";
    options.Password = "password";
});

// 2. Core memory services
builder.Services.AddAgentMemoryCore(_ => { });

// 3. Infrastructure helpers (AddAgentMemoryCore registers these defaults too; shown here to replace them)
builder.Services.AddSingleton(TimeProvider.System);   // a test or a replay registers a FakeTimeProvider instead
builder.Services.AddSingleton<IIdGenerator, GuidIdGenerator>();

// 4. Embedding provider — swap StubEmbeddingGenerator for a real provider in production
//    Real example: builder.Services.AddOpenAIEmbeddingGenerator("text-embedding-3-small", apiKey);
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, StubEmbeddingGenerator>();

var host = builder.Build();
```

### 3.2 Configuration via `appsettings.json`

```json
{
  "Neo4j": {
    "Uri": "bolt://localhost:7687",
    "Username": "neo4j",
    "Password": "your-password-here",
    "Database": "neo4j"
  }
}
```

> **Note:** `Database` defaults to `"neo4j"`. Set it explicitly if your instance uses a different database name — misconfiguring this causes silent connection failures.

Read in DI setup:

```csharp
builder.Services.AddNeo4jAgentMemory(options =>
{
    options.Uri      = builder.Configuration["Neo4j:Uri"]      ?? "bolt://localhost:7687";
    options.Username = builder.Configuration["Neo4j:Username"] ?? "neo4j";
    options.Password = builder.Configuration["Neo4j:Password"] ?? "";
    options.Database = builder.Configuration["Neo4j:Database"] ?? "neo4j";
});
```

### 3.3 Schema bootstrap

Run once on startup (idempotent — safe to call every time):

```csharp
var bootstrapper = host.Services.GetRequiredService<ISchemaBootstrapper>();
await bootstrapper.BootstrapAsync();
```

`ISchemaBootstrapper` is registered by `AddNeo4jAgentMemory()` — resolve it from the DI container rather than instantiating it directly.

Bootstrap creates the constraints and indexes and, since 2.3.0, applies the migration scripts: the base sequence, then
those of each active schema extension (identity's wherever evidence-based identity runs). Each script runs once per
database and is recorded, so later starts only check; one the database refuses is logged as an error and startup
continues. Before 2.3.0 nothing ran them unless the application called `IMigrationRunner` itself, so most applications
ran identity without its unique constraints and lookup indexes: upgrading applies them on the next start. Where an
operator owns the database's schema, set `Neo4jOptions.ApplyMigrationsOnBootstrap = false` and apply the scripts with
`IMigrationRunner` instead ([who runs the DDL](extensions/README.md#who-runs-the-ddl)).

### 3.4 Multiple databases & instances (multi-tenant)

The data model is three tiers — **store ⊃ owner ⊃ session**. How you isolate tenants depends on whether you want *logical* or *physical* separation, and whether your tenants share one Neo4j or live on different ones.

#### Default — one database, logical isolation (Neo4j Community)
Out of the box the strategy is `SharedDatabase`: a single database, with tenants isolated by `owner_id` / `MemoryScope`. Pass a `userId` on recall/extraction (or set the ambient owner context) and a tenant only sees their own + shared memories. **No extra setup — this is the recommended starting point** and works on Community Edition.

#### A database per application (Neo4j Enterprise / AuraDB)
For *physical* isolation, switch to `DatabasePerApplication`: each `ApplicationId` routes to its **own** Neo4j database (`<prefix><appId>`, default prefix `mem-`), which the library **creates and schema-bootstraps automatically on first use** — you never run `CREATE DATABASE` by hand. (Requires Enterprise or AuraDB; Community supports a single user database.)

```csharp
using AgentMemory;                       // the meta-package AddNeo4jAgentMemory overload used below
using AgentMemory.Neo4j.Infrastructure;  // MemoryStorageStrategy

builder.Services.AddNeo4jAgentMemory(
    configureMemory: _ => { },
    configureNeo4j: neo4j =>
    {
        neo4j.Uri = "neo4j+s://xxxx.databases.neo4j.io"; // or bolt://localhost:7687
        neo4j.Username = "neo4j";
        neo4j.Password = "...";
    },
    configureStore: store =>
    {
        store.Strategy       = MemoryStorageStrategy.DatabasePerApplication;
        store.DatabasePrefix = "mem-";   // database name = mem-<sanitized-appId>
        store.AutoProvision  = true;     // CREATE DATABASE + bootstrap on first touch
    });
```

> The meta-package `AddNeo4jAgentMemory(configureMemory, configureNeo4j, configureLlm, configureStore)` forwards `configureStore` and registers Core internally; the lower-level `AgentMemory.Neo4j` registration `AddNeo4jAgentMemory(configure, configureStore)` accepts it directly but does **not** register Core — pair it with a separate `AddAgentMemoryCore(...)` call, as the §3.1 DI registration example above does.

**Route per request** by setting the ambient store context — it's `AsyncLocal`-backed, so concurrent requests don't cross:

```csharp
var storeCtx = sp.GetRequiredService<IWritableMemoryStoreContext>();
storeCtx.ApplicationId = "tenant-acme";   // → database "mem-tenant-acme"; null → the default database
```

The Microsoft Agent Framework providers do this for you automatically from the agent session's `application_id` state key.

#### Separate Neo4j *instances* (different servers/clusters)
The store tier routes across **databases within one instance**, not across instances — a DI container binds one `Neo4jOptions` (one URI/driver). To target genuinely separate servers (e.g. dev vs prod, or a dedicated cluster per large tenant):

- **Run separate host processes / DI containers**, one `AddNeo4jAgentMemory` each — simplest for environment separation or one-Neo4j-per-tenant; or
- **Register your own `INeo4jSessionFactory` / `INeo4jDriverFactory`** (both are `TryAdd`, so yours wins) to pick the driver/URI per `ApplicationId` — for routing a single app across multiple instances.

> Local Enterprise for testing `DatabasePerApplication`: use [`deploy/docker-compose.enterprise.yml`](../deploy/docker-compose.enterprise.yml) (Enterprise image + accepted eval license + APOC & GDS plugins).

---

## Owner isolation

AgentMemory distinguishes between **scoped** and **unscoped** operations.

- `MemoryScope.For("alice")` returns Alice's records and, by default, shared records.
- `MemoryScope.Global` intentionally permits cross-owner administrative access.
- A null read scope preserves the global, backward-compatible behavior.
- A null write owner stores the memory as shared/global.

In multi-tenant applications, establish an owner scope around the complete agent run, including any
tool calls, by resolving `IWritableMemoryOwnerContext` from DI:

```csharp
// agent/session are whatever your MAF or Semantic Kernel integration already builds (§5/§6 below)
using (ownerContext.BeginOwnerScope(userId))
{
    await agent.RunAsync(message, session);
}
```

**For MAF specifically**, prefer wrapping the agent once at construction time instead of every call site:

```csharp
AIAgent agent = chatClient.AsAIAgent(agentOptions).WithMemoryOwnerScoping(serviceProvider);
```

Pass the `IServiceProvider` rather than resolving `IWritableMemoryOwnerContext` yourself: it also resolves
the registered `AgentFrameworkOptions`, so if you ever customize `Default*Key`, the wrapper reads a
session's identity under the same StateBag keys `Neo4jMemoryContextProvider` does — passing the pieces
separately risks a silent mismatch that unscopes the whole invocation.

This guarantees the owner scope spans the complete invocation — a context-provider hook alone can't
guarantee that, since it suspends on real I/O and the tool-calling loop runs after it returns. See
[agent-framework.md](agent-framework.md#identity-and-scoping).

**Do not accept an owner ID supplied by an LLM or untrusted client as proof of authorization.** The host
application must derive the owner from its authenticated user or tenant context. This matters
concretely for MCP hosts: the built-in `memory://context/{session_id}` resource (`ContextResource`)
accepts a caller-supplied `userId` parameter directly — if an untrusted MCP client or the model itself
can set that parameter, it can request another owner's memory. Only expose it to trusted callers, or
have the host validate/override it before the request reaches the resource.

### Isolation modes

By default, an unscoped operation (no owner) silently falls back to global/shared behavior — the
backward-compatible default above. `MemoryOptions.Isolation` lets a multi-tenant host make that an
explicit, library-wide policy decision instead of relying on every call site remembering to pass an
owner:

```csharp
services.AddNeo4jAgentMemory(
    configureMemory: o => o.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant,
    configureNeo4j: neo4j => { /* ... */ });
```

| Mode | Behavior |
| --- | --- |
| `SingleTenant` (default) | Unscoped operations resolve to global/shared, exactly as described above. No behavior change from earlier versions. |
| `WarnOnUnscoped` | Same resolution as `SingleTenant`, but logs a structured warning (operation name, read/write, mode — never memory content) whenever a tenant-facing call resolves unscoped. Use this to find call sites that are missing an owner before flipping to strict. |
| `StrictMultiTenant` | A tenant operation without an owner throws `MemoryOwnerScopeRequiredException` before any Neo4j call. Chat recall also checks conversation ownership in both message sections. |

Use owner-specific session IDs and derive the owner from your trusted host. In `SingleTenant`
and `WarnOnUnscoped`, chat recall uses the session ID alone. Setting a fact scope alone leaves
that behavior unchanged. In `StrictMultiTenant`, store each conversation with the correct
`user_id` and session before recording messages. Recent and relevant chat omit messages
without one matching conversation, even with `IncludeShared` enabled. This applies to live
and historical recall and additional searches for parts of a question.

Neo4j implements `IOwnedMessageReader`. If you replace the message repository or the
short-term service, implement that capability on the replacement for strict chat recall.
Otherwise those chat sections remain empty. Direct session APIs, including session clearing,
still require a session ID dedicated to the correct owner.

**Coverage (#100 Stage 1 + Stage 2).** The policy is wired into the Core services that make up the primary
recall/extraction/reasoning path (context assembly, extraction, the query facade, reasoning traces,
long-term invalidate/supersede), `LongTermMemoryService` (every entity/fact/preference/relationship read
and write), GraphRAG retrieval, and all 22 MCP entry points that accept a `userId`: five through the Core services
above (`memory_search`, `memory_get_context`, `extract_and_persist`, `memory_extract_session`, `memory_start_trace`) and these 17: `memory_entities`,
`memory_preferences`, `memory_conversations`, `memory_context`, `memory_invalidate`, `memory_supersede`,
`memory_add_entity`, `memory_add_preference`, `memory_add_fact`, `memory_get_entity`,
`memory_get_entity_provenance`, `memory_record_entity_feedback`, `memory_create_relationship`,
`memory_get_conversation`, `memory_list_sessions`, `memory_recall_as_of`, `memory_lineage`. An omitted/blank `userId` on any of these now throws
`MemoryOwnerScopeRequiredException` under `StrictMultiTenant` instead of silently falling back to
shared/global. The one remaining nuance: `memory_get_conversation`/`memory_list_sessions` fail closed the
same way, but their actual owner filtering is still applied in memory after the read (`IConversationRepository`
has no `MemoryScope`-aware query method, unlike the entity/fact/preference repositories) — not a Cypher-level
guarantee like everywhere else. Enabling `StrictMultiTenant` alone still isn't a substitute for constructing
every `MemoryScope`/`UserId` from authenticated identity in the first place (see above) — it only catches
the *missing*-owner case, never a wrong one a caller supplies.

There is currently no way to make a legitimate cross-owner/administrative read or write succeed through
this surface under `StrictMultiTenant` — the policy's `MemoryOperationAccess.Administrative` bypass exists
at the API level, but no Core service or MCP tool passes it yet (every current entry point resolves as
`Tenant` access, including an explicitly-passed `MemoryScope.Global`, which still throws under strict
mode). An admin/aggregate tool built on top of this library today needs to keep `SingleTenant` mode, or
call the underlying repositories directly rather than through these gated services.

`StrictMultiTenant` is the recommended mode for any deployment where more than one tenant's data lives in
the same store, understanding the coverage boundary above — see `docs/security/threat-model.md` and
`docs/security/production-checklist.md`.

---

## 4. First Memory Store

The primary facade is `IMemoryService`. Resolve it from DI:

```csharp
using AgentMemory.Abstractions.Services;
using AgentMemory.Abstractions.Domain;

await using var scope = host.Services.CreateAsyncScope();
var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();

const string sessionId      = "session-01";
const string conversationId = "conv-01";

// Store a message
var message = await memory.AddMessageAsync(
    sessionId:      sessionId,
    conversationId: conversationId,
    role:           "user",
    content:        "My name is Alice and I prefer dark mode.");

Console.WriteLine($"Stored message: {message.MessageId}");

// Recall context for a follow-up query. No UserId/Scope here ⇒ global/unscoped recall (fine for this
// single-user walkthrough, but NOT for a multi-tenant app — see "Owner isolation" above).
var recall = await memory.RecallAsync(new RecallRequest
{
    SessionId = sessionId,
    Query     = "What does Alice prefer?",
});

Console.WriteLine($"Recalled {recall.Context.RecentMessages.Items.Count} message(s), " +
                  $"{recall.Context.RelevantEntities.Items.Count} entity/entities.");
```

### 4.1 Batch messages

```csharp
await memory.AddMessagesAsync(new[]
{
    new Message { MessageId = Guid.NewGuid().ToString("N"),
                  SessionId = sessionId, ConversationId = conversationId,
                  Role = "user",      Content = "Set theme to dark.",
                  TimestampUtc = DateTimeOffset.UtcNow },
    new Message { MessageId = Guid.NewGuid().ToString("N"),
                  SessionId = sessionId, ConversationId = conversationId,
                  Role = "assistant", Content = "Done! Theme set to dark.",
                  TimestampUtc = DateTimeOffset.UtcNow },
});
```

### 4.2 Extract long-term memory

After adding messages, run the extraction pipeline to surface entities, facts, and preferences into long-term memory:

```csharp
await memory.ExtractAndPersistAsync(new ExtractionRequest
{
    SessionId = sessionId,
    Messages = messages,
});
```

`ExtractionResult.Path` reports the extraction path actually attempted: `Writer`, `Extractors`,
`WriterFallback`, `PreExtracted`, or `Skipped`; custom implementations default to `Unknown`.
Read `Status` alongside it: using a fallback does not imply it succeeded. The coding host exposes
this as `extractionPath` and permits fallback through its explicit
[`allowExtractorFallback` setting](coding-service.md#configurable-extractor-fallback).

When configuring a retrieval blend, set `MemoryGateOptions.UpdateJudgeName` to the exact configured
endpoint name permitted to judge storage closings, and enable `UpdateJudge`. Null retains the library's
legacy first-endpoint choice. Selection does not change retrieval weights; `UpdateJudge = false`
still disables external closing calls. The coding host uses explicit `closingJudgeName` instead,
defaulting to its host-model closing judge when omitted.

For explicit ingestion intent, set `ExtractionRequest.InputMode` when calling
`ExtractAndPersistAsync` or `IMemoryExtractionPipeline.ExtractAsync`:

| Mode | Behavior |
|---|---|
| `Unspecified` (default) | Existing entry-point behavior and configured writer/extractor selection. |
| `ConversationTurn` | Exactly one target user message, with optional other-role targets. Requires a registered, enabled `IMemoryWriter`; does not enable it for you. |
| `Import` | Uses configured unified or per-kind extractors, even when the input is one user message. Never selects the store-aware writer. |

Earlier turns belong in `ContextMessages`, not `Messages`. Explicit modes cannot combine with
`DeferIfOnlyAsking`; keep `Unspecified` for existing deferred-turn processing. `ConversationTurn`
cannot use `ExtractBatchAsync`: replay live turns individually in chronological order. Import batching
still uses the existing session/token limits and registered multi-session extractor, with the existing
per-request fallback when none is enabled. `IngestBulkAsync` preserves each request's mode but is a
concurrency scheduler, not an ordered conversation replay API.

Provider options, prompts, trust, ownership, transaction settings and failure mode remain separate.
Imports need an enabled unified extractor or a real per-kind extractor for a requested type; Core's
no-op stubs alone do not qualify. Live turns retain `FallBackToExtractorsWhenWriterFails`; if no real
extractor can handle a requested type, the writer's failure remains a failure. `TypesToExtract.None`
does not require or call a provider. The existing adapters and retrospective helper methods continue
to use `Unspecified`; no default or preset has changed.

For private identity evidence on stored turns, configure your existing
identity-enabled Neo4j host with a writer and the built-in extraction pipeline.

```csharp
services.Configure<IdentityResolutionOptions>(o => o.UseOwnerOnlyConversationEvidence = true);
```

Send one stored user message per call to `ExtractAndPersistAsync` with
`InputMode = ExtractionInputMode.ConversationTurn`, the matching `UserId`
and `SessionId`. Leave `ContextMessages` empty to load earlier turns
automatically. If supplying them, use live messages in chronological order
from the same conversation. They and the target must be among the most
recent `ShortTerm.MaxMessagesPerQuery` messages in this owner's session
(100 by default). This includes retries. The option requires matching
request, read and write owner IDs and a target dated no later than the
host clock. For a lead of up to 32 ms the reader can request up to 34 ms
of delay and recheck the time. Neo4j rechecks the messages at write time. It rejects a shared
or unverifiable target. A matching name in shared knowledge cannot provide
identity evidence on this path. Ordinary recall still honors its own
shared-read setting.

The MCP `extract_and_persist` tool exposes the same choice as optional `inputMode`:

```json
{
  "messageText": "The support policy requires a response within two working days.",
  "sessionId": "policy-import",
  "userId": "owner-id",
  "inputMode": "Import"
}
```

The schema advertises `Unspecified`, `ConversationTurn`, and `Import`; omission preserves existing
selection. `ConversationTurn` requires `role: "user"` (the role's default) and an enabled writer in the
host. Mode selection does not change ownership or grant shared-write permissions. Read-only MCP
servers continue to exclude this tool entirely.

Core validates every batch request's isolation policy before provider calls or writes, even without
a multi-session extractor. A later rejected owner/shared request prevents earlier requests from being
written. This does not make otherwise valid batches transactional across provider/persistence failures.

### 4.3 Point-in-time recall

```csharp
var snapshot = await memory.RecallAsOfAsync(
    new RecallRequest { SessionId = sessionId, Query = "Alice preferences" },
    asOf: DateTimeOffset.UtcNow.AddDays(-7));
```

### 4.4 What the agent sees, and whether it is still true

A few defaults and switches shape what recall puts in the prompt:

- **Dates are on.** `IncludeDates` (default `true` on every renderer) prints a fact's dates at the
  precision they were stated — `Rosa moved to Lyon (since 2024-03)` — an event's day
  (`(on 2026-09-26)`), and the day of a recalled turn from another session.
- **Shared knowledge has its own budget.** `MemoryOptions.SharedRecallBudget` (default `3`) keeps a
  shared corpus from crowding out the person's own memories and labels it "shared knowledge, not about
  the user".
- **Opt-in:** `RecallOptions.MaxRelationships` (how the recalled people relate),
  `LlmExtractionOptions.TemporalValidity = Extract` (dates and event days are extracted),
  `ExtractionOptions.SupersedeReplacedFacts` with `LlmExtractionOptions.MarkCorrections` (a change of
  mind closes the old value), and `LlmExtractionOptions.OwnPreferencesOnly`.

```csharp
builder.Services.AddNeo4jAgentMemory(
    configureMemory: memory => memory.Extraction.SupersedeReplacedFacts = true,
    configureNeo4j:  neo4j  => { /* ... */ },
    configureLlm:    llm    => llm.TemporalValidity = TemporalValidityMode.Extract);
```

The full table, with defaults, is in [configuration/memory-options.md](configuration/memory-options.md).

### 4.5 The Conversational preset

For an assistant that talks with one person over many sessions, the options above, and the ones that keep one person
as one person, are switched on together by one call per package:

```csharp
builder.Services.AddNeo4jAgentMemory(
    MemoryOptions.CreateConversational(),
    neo4j => { /* ... */ },
    llm => llm.ApplyConversational());
builder.Services.AddAgentMemoryFramework(options => options.ApplyConversational());
```

What it switches on:

- **Changes of mind close what they replace:** supersession, corrections, and renames on a corrected name.
- **One person stays one person:** canonical subjects, facts linked to entities, partial names.
- **One statement is stored once.**
- **Dates and periods** come from the conversation's own time, and an event keeps who was there.
- **Questions and greetings teach nothing:** they are held until a turn says something.
- **Recall** brings the relationships of what it finds, reads time in questions, splits compound questions, and adds a "Lately" line.
- **Strict owner isolation.** Every call needs an owner. Set it with `WithMemoryIdentity(userId: …)` on the session, and wrap the agent once with `.WithMemoryOwnerScoping(sp)` so memory-tool calls run as that owner too (see [owner isolation](configuration/memory-options.md) and the ConversationalAgent sample). A host that sets none is refused, which keeps one person's memories from reaching another.

Every option stays individually settable afterwards: the preset returns ordinary options objects. Its contents are
frozen for a major version.

### 4.6 The Recommended preset

The Recommended preset combines the selected storage and retrieval behavior. It starts from
Conversational, disables automatic query splitting, and applies the changes below.

**The default, chosen from configuration.** A host that does not want to wire the four halves by hand chooses the
preset once and hands the choice to each half. `AgentMemory:Preset` names it (`Recommended`, `Conversational` or
`LowLevel`; Recommended when absent). Recommended needs a retrieval judge: with none configured under
`AgentMemory:RetrievalRouter:Judges`, the choice runs the Conversational preset instead, and the memory tiers line says
why (`preset: Conversational (Recommended needs a retrieval judge … so the Conversational preset runs)`).

```csharp
var preset = AgentMemoryPresets.Choose(builder.Configuration);            // AgentMemory.Gate
builder.Services.AddNeo4jAgentMemory(preset, neo4j => { /* ... */ });      // memory + extraction halves
builder.Services.AddAgentMemoryGate(preset, builder.Configuration);       // only when the preset runs a judge
builder.Services.AddAgentMemoryFramework(options => options.ApplyPreset(preset.Effective));
```

The explicit form below is unchanged and still supported:

```csharp
builder.Services.AddNeo4jAgentMemory(
    MemoryOptions.CreateRecommended(),
    neo4j => { /* ... */ },
    llm => llm.ApplyRecommended());
builder.Services.AddAgentMemoryFramework(options => options.ApplyRecommended());
builder.Services.AddAgentMemoryGate(gate =>
{
    gate.ApplyRecommended();
    gate.Judges.Add(new SystemOneEndpoint { Name = "jev", Endpoint = new Uri("https://api.typesafe.ai/v1/systemone"), KeyVariable = "TYPESAFE_API_KEY", Weight = 0.8 });
    gate.Judges.Add(new SystemOneEndpoint { Name = "laya", Endpoint = new Uri("http://127.0.0.1:8765/v1/systemone"), Weight = 0.2, Threshold = 0.01 });
    gate.UpdateJudgeName = "jev";
});
```

The judges are asked at once and have `gate.Timeout` (three seconds by default; a voice host sets what is left of its
turn budget). At that deadline the gate keeps whoever has answered: a memory type both judges answered is blended, a type
one judge answered is that judge's alone, held to its own `SystemOneEndpoint.Threshold` when it has one (Laya was measured
alone at 0.01, JEV and the pair at 0.23), and a type no judge answered in time takes the similarity floor's memories of
that type. Only when no judge answered anything is the whole recall the floor. A late judge is not counted as a failure:
it is asked again on the next turn. The trace (`MemoryGateTrace.LateJudges`, `FloorTypes`) and the `memory.gate` span
(`memory.gate.late`, `memory.gate.floor_types`) say who was late and which types took the floor.

For questions about an activity through a relationship, you can set
`gate.JudgeVerifiedPersonAnswers = true` in the same registration.
Use current owner-only recall with `PersonDetails`, `PersonActionOnly`,
`VerifyRankedPersonActions`, a positive `MaxRelatedPersonFacts` and
enough room for every fact. Leave projection disabled. For example, a
question about a cousin's activity can present the relationship and the
activity to the judge together. The judge may keep or reject the whole
answer. Direct single answers and unrelated memories keep individual decisions.
When you combine user messages for retrieval, set `RecallRequest.Question`
to the turn you are answering. The Agent Framework provider already does
this. If a verified group reaches the judge, its whole batch uses this
question and excludes matching copies from the prior turns. A blank or
absent question falls back to `Query`. Retrieval still uses the full query.
The change is opt-in. Test your judge's calibration on the combined input.
With `VerifyPersonActionSources = true`, an accepted group costs extra
reads to check its sources, names and the original relationship. Withdrawals,
a new namesake, a competing role or a change to the supporting activities
can exclude the group even if its original facts still exist. The trace
can therefore show a positive vote for an excluded group.

If an explicitly rejected activity keeps reappearing in recalled chat,
you can also set `gate.OmitRejectedPersonActivity = true`. Set
`VerifyPersonActionSources = true` on recall and use an explicit
owner-only scope matching the user. For a single verified relationship
and activity, this can replace the activity with […] in copies of the
exact cited statement from this session. It preserves stored history.
For example, rejecting the activity in “Mina Ward, who paints murals,
is the cousin of Joel Frost.” leaves “Mina Ward […] is the cousin of
Joel Frost.” in both retained chat copies.
With `ConfirmPeopleByPreviousRole`, the same settings can shorten
“That same uncle, Rob Vale, draws landscapes.” to “That same uncle,
Rob Vale, […]” after an explicit rejection of the verified pair.
With `IncludeAdditivePersonActions` enabled, the same refusal can shorten
both statements in an additive answer with exactly two activities.
Both citations must be present and consistent. For two plain names
confirmed by the directory, the shortened copies retain the full names.
Groups with more activities keep their original messages.
The default keeps all of the original text. Leave it off when recent
chat must be verbatim or your judge often rejects useful answers.

What the Recommended preset adds to the Conversational preset:

- **Automatic query splitting is off** (`FanOut.Enabled = false`). The gate judges candidates for
  the original query. Explicit `RecallRequest.SubQueries` still work; hosts can re-enable automatic
  splitting after creating the preset. The frozen Conversational preset retains its existing setting.
- **The store-aware writer** (`LlmExtractionOptions.UseMemoryWriter`): each turn is written by one call
  that sees the owner's most relevant stored memories and proposes only what is new, what replaces or corrects a stored
  memory, or nothing. On two fresh twelve-session worlds, 90.8% and 87.8% of what it stored was right, against 42.3% and
  39.1% for the extractors on the same turns. When its call fails (the model is down, times out, or answers without
  JSON after the bounded attempts), the extractors write that turn instead, and the warning, the extraction span (`memory.write.fallback`)
  and `ExtractionStageResult.WriterFallbackReason` say so; `Extraction.FallBackToExtractorsWhenWriterFails = false`
  stores nothing for such a turn and records the error instead.
  Each operation quotes the words of the message it rests on. A quote the message doesn't contain is a claim the
  message doesn't make, so that operation isn't stored. A quote that is found puts its character offsets in the stored
  memory's metadata (`source_quote_start`, `source_quote_end`). Only whitespace, typographic quotes and dashes are
  forgiven, plus a case-folded match. On the Bruna scenario, 166 of 166 quotes were found exactly. Operations the writer
  doesn't keep are recorded with a reason: `UnknownAction`, `MissingText`, `MissingId`, `OverLimit`, `NotAnObject` or
  `QuoteNotFound`. They appear on the write span (`memory.write.dropped`, `memory.write.dropped_reasons`) and in the
  debug log.
- **Bitemporal changes** (`Extraction.BitemporalChanges`): a question about the past keeps the value that was true then.
  The writer was measured with it on.
- **Dates read from the writer's words** (`LlmExtractionOptions.DatesFromText`): the writer keeps a date as it was said
  ("…the go-live … on Friday, December 11"); this reads an explicit date or range into the fact's date fields too, so
  recall can select by date. Deterministic, no model call; a field the writer set is never overwritten.
- **Look-ahead recall** (`RecallOptions.Upcoming`, `TimeWindows`, `OverlapExpansion`): what starts in the next two weeks,
  for a question that looks ahead; the facts dated inside a period the question names ("between December 7 and 13") or
  anchors on an event ("go-live week"); and the facts that overlap in time with the dated facts recalled. Each reads by
  date, so a trip that clashes with a go-live reaches the prompt although nothing about it resembles "plan my prep for
  go-live week". Each has its own section and budget; the gate does not judge them.
- **The host's chat model as the update judge's second tier** (`LlmExtractionOptions.ChatModelUpdateJudge`):
  when no outside judge answers (no endpoint, or the endpoint down or left out after failures), the writer's closings are
  confirmed by the same chat model, asked the gate's question. Measured on world 6: as good as JEV (0.33 stale values a
  store against 0.33, precision 97.7% against 97.9%) for about 0.2 chat calls a turn more; with no judge at all, 16
  replaced values a store stay live.
- **With a judge endpoint** (`AgentMemory.Gate`): the update judge confirms the writer's closings, and the
  retrieval memory router judges each memory found for the prompt (every needed memory reached the prompt on 96.1% and
  96.5% of turns, against 67.6% and 76.8% for the similarity floor, with less than half the memory tokens). Without an
  endpoint, recall uses the similarity floor and the host's chat model confirms the writer's closings.

**What runs, said once.** The library logs each leg's tier on its first write, for example
`Memory tiers: storage: writer + update judge (a failed writer call falls back to the extractors); retrieval: judge (jev); dreaming: off`,
and a host can ask for it at any time (`IMemoryTiers`): without a judge endpoint it says
`retrieval: similarity floor (Judge mode has no judge configured)`, and while every judge is left out after repeated
failures it says so.

When `SystemOneEndpoint.KeyVariable` is set, a missing or blank value makes that judge unavailable
without sending an HTTP request. Leave it null only for an intentionally unauthenticated endpoint.
Failures follow the configured cooldown; after supplying the credential, a later attempt can recover.
The client rejects incomplete responses and probabilities outside the finite `[0, 1]` range.
Retrieval uses the answering permitted judges, or the similarity floor if a memory type has none.
An invalid external closing response can use the configured host-model fallback only for writer-named
closings. A valid negative response remains a rejection. These checks add no endpoint discovery.

For Agent Framework hosts, `AgentFrameworkOptions.ApplyRecommended()` disables `DeferQuestionTurns`,
including on an instance previously configured with `ApplyConversational()`. The writer takes one user
message at a time; releasing a held question with the next turn would select the extractors instead.
The adapter preset preserves all other host settings and registers no inference providers. Apply explicit
overrides after the preset. `ApplyConversational()` still holds question turns; existing registrations
without the new call are unchanged. Other adapters do not need the Agent Framework registration above.

The selected writer, ordinary gate and Recommended APIs are stable in the 2.0 candidate.
Existing low-level registrations and Conversational defaults remain compatible; new recommended
host configurations select the winners explicitly. See [the 2.0 migration guide](migration-2.0.md)
for the package/API boundary, imports and legacy choices. Compound planning remains experimental.

**Host configuration and migration.** Apply presets first, then explicit overrides. A Core-only
registration cannot install a judge from another package: add `AgentMemory.Gate` and configure only
the endpoints you permit. Remove the LAYA entry above when no local server is configured; remove
the JEV entry and set `UpdateJudge = false` when only LAYA is permitted for retrieval. Its retrieval
training does not qualify it as a storage-closing judge. With no gate registration, existing recall
remains available. With `Mode = MemoryGateMode.Floor`, retrieval makes no judge calls; the separately
enabled storage judge is unaffected. Agent Framework and Semantic Kernel use these shared host
registrations rather than installing their own providers. A desktop host may keep separate application settings.

The general `agent-memory-mcp` host accepts the standard `AgentMemory:RetrievalRouter` configuration
section. For example, environment variables below enable the explicitly named local judge:

```text
AgentMemory__RetrievalRouter__Judges__0__Name=laya
AgentMemory__RetrievalRouter__Judges__0__Endpoint=http://127.0.0.1:8765/v1/systemone
AgentMemory__RetrievalRouter__Judges__0__Model=laya
AgentMemory__RetrievalRouter__Judges__0__Weight=0.2
```

Use the endpoint's actual served model identifier. `Mode` defaults to `Judge`; set
`AgentMemory__RetrievalRouter__Mode=Floor` to disable retrieval judging explicitly. With no section,
the existing assembler is unchanged, even if provider credentials exist. This configures retrieval;
it does not install a conversation writer in the general MCP host. Coding mode uses its own strict
JSON configuration, including `useRetrievalGate` and `automaticQuerySplitting`, documented in
[coding service](coding-service.md).

The [ConversationalAgent sample](../samples/AgentMemory.Sample.ConversationalAgent/Program.cs)
uses Recommended by default, including the one-turn writer and host-model closing fallback.
Pass `--conversational` to retain the frozen preset. Optional `AgentMemory:Extraction` settings
apply after the preset; for example `AgentMemory__Extraction__UseMemoryWriter=false` selects
extractors explicitly. Its optional gate uses the same `AgentMemory:RetrievalRouter` section.
The printed tier line describes configuration/known health, not proof that a provider answered.

**Optional compound-question experiment (`AMGATE001`, no established benefit).** In your existing
`AddAgentMemoryGate` configuration, set `CompoundQuestions = true` and explicitly set `CompoundDetector`
to a `SystemOneEndpoint`. Register the host's `IChatClient` for splitting. For example, if `judge` is
the endpoint already added to `gate.Judges`:

```csharp
gate.CompoundQuestions = true;
gate.CompoundDetector = judge;
```

The gate keeps its original approvals and may add memories selected for up to three parts of the same
question, using the same retrieved pool. Each vote must meet its own threshold. If different judges
answer, a smaller score can qualify while a larger score falls below a stricter threshold. The
fixed-pool comparison also applies each vote’s threshold to core memories. For companion scores it
uses `gate.Threshold` as the host’s cutoff. Planning and judging share `gate.Timeout` (three seconds by
default); a timeout preserves the completed baseline. Missing detector/chat configuration also preserves
baseline retrieval. A custom `ICompoundQuestionPlanner` can be registered before adding the gate.
`MemoryContext.Metadata["gate.compound"]` explains what ran, without question text. This option remains
off in all presets; a bounded development comparison did not qualify it for promotion. No held-out
retrieval-quality benefit is established. Turn it off to restore the
original prompts and calls exactly. As-of recall always follows its existing path.

The repository's operator tool provides a fixed-pool, paired comparison without a Neo4j store:

```bash
dotnet run --project tools/AgentMemory.RouterArena -- compound-evaluate \
  --data ./evaluation --file ./evaluation/development.json \
  --config ./evaluation/gate.json --out ./artifacts/compound-pilot --dry-run
```

The dataset supplies `schemaVersion: 1`, `status`, `now`, and `cases`; each case has an `id`, `question`,
optional `conversation` (`role`, `text`), and `candidates` (`key`, `memoryType`, `text`). Labels may be
kept alongside these fields but are not forwarded to either model. Configuration is `MemoryGateOptions`
JSON with judges, an explicit compound detector, threshold and timeout. Example-bank files are rejected
so the input hash covers the complete candidate experiment.

Dry-run validates and counts without resolving credentials or clients. Execution requires explicitly
configured Bitdeer inference and produces `<prefix>.baseline.json` and `<prefix>.compound.json`, with
dataset/configuration/assembly hashes. Both arms share one baseline decision. Each case has fresh clients;
SDK chat retries are pinned to zero, while System One retains its retry. Physical HTTP attempts, failures,
actual answering judges and available token reports are recorded. Missing usage remains unknown, so token
totals may be partial. A failed judge is reported even if the remaining blend answered successfully.
Baseline failures remain failed cases; this experiment does not simulate a second store search for the
similarity-floor fallback. Three consecutive baseline failures stop the run, leaving incomplete output
explicitly marked. Results are checkpointed per case; existing result files or a retained `.lock`
reservation require a new output prefix. No dataset or result is distributed with the tool.

---

## 5. Microsoft Agent Framework Integration

Register the adapter, then attach the **context provider** and **memory tools** to a MAF agent — the
agent then recalls relevant memory before each run and persists new memory after, automatically:

```csharp
using AgentMemory.AgentFramework;        // Neo4jMemoryContextProvider, WithMemoryIdentity
using AgentMemory.AgentFramework.Tools;  // MemoryToolFactory
using Microsoft.Agents.AI;

builder.Services.AddAgentMemoryFramework(options =>
{
    options.AutoExtractOnPersist             = true;
    options.ContextFormat.IncludeEntities    = true;
    options.ContextFormat.IncludeFacts       = true;
    options.ContextFormat.IncludePreferences = true;
});

// ...after building the host and creating a scope (sp):
var memoryProvider = sp.GetRequiredService<Neo4jMemoryContextProvider>();
var memoryTools    = sp.GetRequiredService<MemoryToolFactory>().CreateAIFunctions();

AIAgent agent = chatClient.AsAIAgent(new ChatClientAgentOptions
{
    ChatOptions        = new() { Instructions = "…", Tools = [.. memoryTools] },
    AIContextProviders = [memoryProvider],   // the canonical MAF registration point
});

var session = (await agent.CreateSessionAsync())
    .WithMemoryIdentity(userId: "user-123", sessionId: "session-a", applicationId: "my-app");
await agent.RunAsync("I prefer window seats on flights.", session);
```

> **Full guide:** [Using AgentMemory with the Microsoft Agent Framework](agent-framework.md) covers how
> the `AIContextProvider` lifecycle works, the memory tools, identity/scoping, and the whole integration
> surface. AgentMemory is the .NET equivalent of the (Python-only) official Neo4j memory provider.

**Lower-level facade (manual loop).** If you drive the agent loop yourself instead of using the context
provider, `Neo4jMicrosoftMemoryFacade` exposes the same behavior as explicit pre-/post-run calls:

```csharp
var facade = scope.ServiceProvider.GetRequiredService<Neo4jMicrosoftMemoryFacade>();
var priorMessages = await facade.GetContextForRunAsync([], sessionId, conversationId);   // pre-run
await facade.PersistAfterRunAsync(newMessages, sessionId, conversationId);               // post-run
```

> **Optional — GraphRAG retrieval:** If you want `IGraphRagContextSource` for blended retrieval, call
> `builder.Services.AddGraphRagAdapter(opts => { ... });` **after** `AddNeo4jAgentMemory()`. This is
> a separate registration and is not included by default.

---

## 6. Semantic Kernel Integration

```bash
dotnet add package AgentMemory.SemanticKernel
```

```csharp
using AgentMemory.SemanticKernel;

builder.AddNeo4jMemoryPlugin(); // registers as SK plugin
```

After registration the memory plugin is available in `kernel.Plugins`. You can invoke it directly or let the kernel's function-calling loop use it automatically:

```csharp
// Explicit plugin invocation example
var result = await kernel.InvokeAsync("Neo4jMemory", "recall",
    new KernelArguments { ["query"] = "Alice preferences", ["sessionId"] = sessionId });
```

For a full runnable MAF golden path, start with `samples/AgentMemory.Sample.AgentWithMemory`. For the lower-level facade pattern, see `samples/AgentMemory.Sample.MinimalAgent`.

---

## 7. Embedding Providers

Replace `StubEmbeddingGenerator` with a real provider. Any `IEmbeddingGenerator<string, Embedding<float>>` from `Microsoft.Extensions.AI` works:

```bash
# OpenAI example
dotnet add package Microsoft.Extensions.AI.OpenAI
```

```csharp
using Microsoft.Extensions.AI;
using OpenAI;

var openAiClient = new OpenAIClient(apiKey);
builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
    openAiClient.AsEmbeddingGenerator("text-embedding-3-small"));
```

---

## 8. Next Steps

| Resource | Description |
|----------|-------------|
| [`README.md`](../README.md) | Project overview and architecture summary |
| [`docs/architecture.md`](architecture.md) | Full architecture walkthrough — packages, layers, boundaries |
| [`docs/agent-framework.md`](agent-framework.md) | Using AgentMemory with the Microsoft Agent Framework |
| [`docs/schema.md`](schema.md) | Neo4j graph schema — node types, relationships, indexes |
| [`docs/configuration/memory-options.md`](configuration/memory-options.md) | Dates, changes of mind, shared knowledge and relationships — the switches and their defaults |
| [`docs/specification.md`](specification.md) | Current specification — product identity, requirements |
| [`samples/AgentMemory.Sample.AgentWithMemory`](../samples/AgentMemory.Sample.AgentWithMemory/) | Flagship MAF golden path: context provider, memory tools, identity scoping, session serialize/restore, durable cross-session recall |
| [`samples/AgentMemory.Sample.MinimalAgent`](../samples/AgentMemory.Sample.MinimalAgent/) | Lower-level facade sample for pre-run context, post-run persistence, tools, and traces |
| [`samples/AgentMemory.Sample.BlendedAgent`](../samples/AgentMemory.Sample.BlendedAgent/) | Blended GraphRAG + memory sample |
| [`samples/AgentMemory.Sample.McpHost`](../samples/AgentMemory.Sample.McpHost/) | MCP server host sample |
| [`CONTRIBUTING.md`](../CONTRIBUTING.md) | How to build, test, and contribute |

### Coding-host durable receipts

For native coding clients, the optional host `writeJournal` configuration retains accepted work
and receipts across restart. It is off by default and uses a dedicated private local directory;
it does not change the library persistence or retrieval defaults. See
[setup and recovery semantics](coding-service.md#optional-durable-write-receipts).

Coding hosts can also opt into `recallDiagnostics` for bounded, expiring recall receipts and explicit
feedback. This leaves selected context unchanged and adds no model training or durable recall log.
See [receipt configuration](coding-service.md#optional-recall-diagnostics-and-feedback).

For explicit bounded evidence tools, configure the optional coding-host `evidence` object;
[preview/expansion configuration](coding-service.md#optional-evidence-preview-and-expansion) lists
all defaults and limits. It is independent of diagnostics and durable capture, and remains disabled
by default. Native coding hooks continue ordinary recall.


### Experimental module migration inputs

The held module adapter supports explicit generated and handwritten migrations. Constructing or
registering services does not apply them. Load authorized embedded sources as metadata, provide them
to the four-argument `ModuleMigrator` constructor, inspect `PlanAsync`, then explicitly call
`ApplyAsync(actor)`. Use the same validated composition for both operations. This does not activate
module code or establish publisher trust. The operator CLI also accepts `modules plan|apply
--profile <path> [--store <alias>]`; apply requires `--actor`. Source hashes and whole-profile
resolution are checked before migration database calls. See
[module application and recovery](extensions/modules.md#explicit-module-schema-application).


### Experimental module record store

The held Neo4j module adapter offers explicit `Neo4jModuleStore` construction from a transaction runner,
frozen module resolution and optional handwritten migration sources. Pass it as the corresponding
module's store binding when constructing `ModuleIngestion`; no default host service is replaced.
Run explicit module migration application first, including any reported `PendingBookkeeping`
constraint. Writes refuse pending schema work and never apply DDL. Enable `module-bookkeeping` only
when requesting schema-owner reporting for SDK ledger/key shapes. Module ingestion callbacks, scoped reads and shared views are explicitly configured below. See [module writes](extensions/modules.md#transactional-neo4j-module-writes).


### Experimental module ingestion

Module storage remains explicitly enabled. After `AddNeo4jAgentMemory(...)` and
`AddAgentMemoryFramework(...)`, call `AddAgentMemoryFrameworkModuleIngestion(createIngestion)` from
the experimental `AgentMemory.Extensibility.AgentFramework` package. The factory must build the
pipeline from the supplied scope and a fixed authorized module composition. Migrations must already
be applied; neither invocation nor retrieval applies DDL. Register declared views separately through
`IContextContributor` / `ViewContributor`.

`ExtractInBackground` controls queued versus inline module ingestion independently of core
`AutoExtractOnPersist`. Plain extensibility registration leaves automatic module writes off.
When a caller selects an entity or logical record key, use the shared view's
`EvaluateWithArgumentsAsync` with `ModuleViewArguments` rather than filtering its returned items.
Arguments preserve declared predicates and ordering and can only reduce the declared limit.
A view declaring `"selection": "history"` also requires an exact runtime `Key`; it returns retained
versions in fixed newest-first order. Leave selection omitted for the original snapshot behavior.
[Typed view arguments](extensions/modules.md#scoped-module-reads-and-shared-views) need no additional
DI registration; they use the same explicitly granted module reader. For agent contributions, pass a
cheap argument selector as the fifth `ViewContributor` constructor argument (after priority); return
null when the view does not apply. The compiler retains control of owner/shared scope.

To select module read times on a native session, import `AgentMemory.Extensibility.AgentFramework`
and call `session.WithModuleReadTime(systemAsOfUtc: instant)`. Both time arguments replace prior
selections; `WithModuleReadTime()` clears them. This affects module contributors only, not core recall
or persisted writes. Invalid saved selections refuse module compilation; unsupported valid-time reads
remain NotApplicable. See [native session read times](extensions/modules.md#native-session-read-times).

See [module ingestion and views](extensions/modules.md#explicit-agent-framework-module-ingestion-and-views)
for lifetime, isolation and shutdown requirements. Dynamic loading requires the separate runtime
lifecycle support; this registration alone does not provide it.


Owned ingestion requires a conversation already associated with that owner and session. The trusted
host should create it through `IShortTermMemoryService.AddConversationAsync(conversationId, sessionId,
userId)` in the selected application scope before the first turn. The adapter's minimal conversation
creation does not assign ownership. `WithMemoryIdentity` supplies a claim; it cannot claim an existing
unowned/foreign conversation. Module storage refuses mismatched source ownership and never changes
core conversation ownership to make ingestion succeed. Use host-authorized conversation identities;
`AddConversationAsync` is an administrative upsert, not a tenant-claim operation.

### Check a composed module host

For an experimental module host with its store services already registered, validate the profile
against those registrations before constructing modules or applying migrations:

```csharp
var candidate = ModuleHostProfileResolver.Resolve(profile, manifests, ModuleVersion.Parse("0.1.0"),
    new Dictionary<string, ModuleHostStore>
    {
        ["memory"] = new()
        {
            Provider = "neo4j-direct",
            Services = storeScope.ServiceProvider,
            SchemaProbe = new Neo4jModuleSchemaCapabilityProbe()
        }
    });
if (!candidate.Succeeded)
    throw new InvalidOperationException(string.Join(Environment.NewLine, candidate.Errors));
```

Types are in `AgentMemory.Extensibility.Modules` and `AgentMemory.Extensibility.Neo4j`, marked
`AMEXT001`. The host owns `storeScope` and must retain it while inspecting services. Set `ServiceKey`
when using keyed store registrations; required services and options must use that same key. No
module-store implementation is automatically registered by this check. Success does not connect to
the database, migrate it or load module code. Follow the separate explicit migration/admission flow.

### Experimental module compiler diagnostics

Hosts that explicitly compose module contributors can bind a successful `ModuleResolution` with
`services.AddAgentMemoryExtensibility(resolution)`. Register contributors separately. This selects the
scoped compiler with frozen module identities and shared-source compile/contribute activities; it does
not resolve a catalog or authorize a publisher. The parameterless registration preserves the legacy
compiler, including when a resolution happens to be present in DI. See the
[module compiler contract](extensions/modules.md#module-compiler-telemetry) for outcomes and opt-outs.


### Experimental native module selection

Hosts using resolution-bound memory modules can opt into `AddAgentMemoryFrameworkModuleSelection`
with `ModuleSelectionOptions` after core services and module registration. It applies admission,
whole-item module budgets and optional judging separately from core memory. `UseJudge` defaults off;
turn it on only to use the host's explicitly configured `IMemoryGate`. An optional scoped
`IModuleSelectionObserver` receives selection receipts under the resolved request scope.
See [registration, limits and current acceptance scope](extensions/modules.md#native-module-selection-registration).

The [identity-evidence extension](extensions/identity-evidence.md) owns host assertions, bounded candidate lookup and atomic decisions. It is added wherever evidence-based identity runs, which is by default where the store-aware writer runs on Neo4j ([below](#evidence-based-identity-is-on-by-default-22)).

Reserved owner storage keys escape a leading `*` by adding one `*`; shared remains `*`, ordinary
owner keys remain unchanged. Owner IDs themselves are unchanged. Apply migration
`0012_reserved_owner_storage_keys` before using existing reserved-owner data. Shared reads also
require null owner_id, and writes fail closed on foreign pre-upgrade key collisions. The migration
does not reconstruct provenance already mixed by an earlier collision. Source and integration
qualification of this correction remain in progress.


### Evidence-based identity is on by default (2.2)

From 2.2, evidence-based identity runs by default wherever the store-aware writer runs (the Recommended preset, or
`LlmExtractionOptions.UseMemoryWriter`) on the Neo4j backend. Everywhere else, including apps on the plain extractors
and backends without identity storage, the previous resolver runs. The previous resolver matches by name, so it can
merge two different people or things that share a name: two different "Alex Kim"s become one. Evidence-based identity
keeps them apart and leaves a proposal for review. The memory tiers line, logged once on the first write
(`IMemoryTiers`), says which one runs and why, for example `identity: evidence-based` or
`identity: previous resolver (the store-aware writer is off; it can merge different things that share a name)`. Switched on
explicitly (`IdentityResolutionOptions.Enabled = true`) with nothing that can confirm a repeat (no type that
context may confirm and no identity keys, or such types but neither the store-aware writer nor an adjudicator), the
line says so, for example `identity: evidence-based (nothing can confirm a repeat: neither the store-aware writer
nor an identity adjudicator runs; each mention is stored as a new one, for review)`.

Where it runs, identity brings what it was measured with: its Neo4j schema extension (`identity-evidence`, applied at
schema bootstrap with the rest of the migrations), at least 4 read-only context turns
(`IdentityResolutionOptions.ContextTurns`), the writer's event identities, alias capture, event details at recall, and a
second opinion on an uncertain mention from the extraction model (`AddIdentityAdjudication` gives it a dedicated model
instead). The defaults of `IdentityResolutionOptions` are the measured configuration: 4 candidates, 2 second opinions of
1,024 tokens within 45 seconds, and, in automatic mode, the conversational policies for events, people and
organisations (a policy the host sets for a type wins).

`IdentityResolutionOptions.Enabled` is `null` by default (automatic, as above); `true` always runs it; `false` runs the
previous resolver exactly as before:

```csharp
services.Configure<IdentityResolutionOptions>(o => o.Enabled = false); // the previous resolver
```

For current questions about another person's role, an identity-enabled Neo4j store can follow
one directed fact. For example, “Where does Jo Patel's mentor live?” can reach a location
stored under the mentor's own name. Enable this on the recall request.

```csharp
var options = RecallOptions.Default with { PersonDetails = true, MaxRelatedPersonFacts = 2 };
```

For a single action such as “What does the coach of Jo Patel teach?”,
use `RecallOptions.Default with { Scope = MemoryScope.For(userId, false),
PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1 }`.
This limits the person lookup to one supported answer. With zero related
facts it can still answer a direct question. Use it only when the question
asks for one present action, for example “What does Jo Patel's mentor
teach now?” A broad request or uncertain match can yield
no added facts. Ordinary search results and recent messages remain visible.

If search can return both the role and an activity under the same name,
add `VerifyRankedPersonActions = true` to those options. This asks the
reader to verify the pair even when both facts already fit. It can leave
out the activity if the evidence is incomplete. A known, unique alias for
the person in the question can identify the source. It leaves messages alone.
With the Neo4j identity store, this setting also checks a ranked relationship
between two full names if you ask about the role or name its holder directly.
Even a single search hit can disappear when one end is unresolved or the
supporting message has been withdrawn. If search also finds other activities
under the holder's name, the reader checks each activity's subject in the
same request, even when you asked about a different verb. Keep the original
messages and identity revisions with their owner after a data transfer.
To check the cited introduction even for a narrow question, set
`VerifyPersonActionSources = true` together with
`VerifyRankedPersonActions` in current owner-only person action recall.
This optional check can hide a selected activity if an earlier message
was edited or a supporting fact was withdrawn. It uses up to two bounded
database reads for the selected evidence, plus up to two batch reads for
reciprocal family references. It leaves chat unchanged.

For a question such as “What does Dana Page's sister repair?” allow
at least two slots in both `MaxFacts` and `MaxPersonDetailFacts`, and
set `MaxRelatedPersonFacts` to at least one. With no ranked facts and
additive mode off, a full person page can still yield a verified pair.
Finding an older link can add one lookup. A successful full-page read
also checks the names again. Both facts must fit the character budget.

This mode also supports questions like “Could you tell me what it is
that Drew Wyatt’s sister repairs?” and “What kinds of things does Alma
Park repair?” Use a full name. Allow at least two fact slots when the
answer needs both the relationship and the activity.

For example, “Which equipment does Drew Wyatt’s sister repair?” can
retrieve two activities while omitting the relationship. The same
source check covers simple activities under shared full names in that
result. Identifying namesakes can require one extra directory read.
It can hide an unverified activity even when the question parser cannot
select an answer. Keep the default off if those bindings are unavailable.

For “Which radios does Drew Wyatt’s sister repair?”, search may
return the sister relationship alone or the repair activity alone.
With live source verification and room for two facts, the reader
can recover the missing half when both sources agree and the activity
ends in “radios”. A different noun blocks the addition. The original
ranked fact may still appear.

If search fills two slots with a person's activities, the question
“What does Nina's cousin repair?” can still need the fact naming the
cousin. With the live source checks above, set
`CompleteRankedPersonPair = true` to let a verified relationship
replace one other verified activity by the same person. This requires
room for both facts. It defaults off and can add graph reads.
With `IncludeRelatedActivities` and `IncludeAdditivePersonActions` also
enabled, a page of that person's activities can regain the relationship
when live checks reject one other activity. The requested fact must
already be present. The reader checks the sources and names again.
Leave projection features off to use this recovery.

For applications that review person matches, set
`VerifyReviewedPersonActions = true` with the same live source checks.
For example, after a reviewer identifies the musician in “Anne Brown,
a local musician, repairs radios.” the action can be used in a related
answer if the reader also verifies the introduction and activity set.
A review by itself cannot establish what Anne repairs. This option
defaults off. It can add a group read on a full page and can omit
valid actions with more complex wording.

With `ConfirmPeopleByFamilyDeclaration` enabled, an introduction such as
“Anne Brown is Jo Green’s cousin.” can stand on its own. After a separate
“Anne Brown repairs radios.” the reader can answer “What does Jo Green’s
cousin do?” when a current directory key or an owner review identifies
Anne. The grouped check rereads both statements and their bindings.

With strict subject corrections and role qualification enabled, a
directory-confirmed person can also have a corrected activity. For
example, “Rina Dale repairs radios.” followed by “Correction, Rina Dale
repairs lamps.” can answer a focused question about repairs after the
store accepts the correction. The reader checks the recorded change,
both messages and the current directory match. With family declarations
and complete activities enabled, a broad question about a family member
can also return that single corrected activity.

Suppose the introduction says Anne draws portraits. The next message
denies that she repairs radios, but the writer files the repair anyway.
When you ask what Anne draws, the reader checks the ranked repair claim
against its own source. It can keep the portraits and omit the repair,
including when you ask through the relationship in the introduction.
This check leaves the stored claim and original messages intact.

For a direct question such as “What does Anne Brown repair?” the
same setting can withhold the answer if a current fact also says
“Anne Brown does not repair radios.” Even an unfiled denial can make
the answer uncertain. A denial about a different object does not
trigger this check. The check also covers a matching ranked hit for
“Which radios does Anne Brown repair?” Neither claim is changed and chat can still show
the original wording.

If your application supplies verified person keys, this setting also
checks returning actors against the current directory evidence in the
store. It can recover a related activity from a fully quoted statement.
An unsupported statement can disappear from ranked results even when
the ID matches. Each verification can add up to two reads per keyed
decision for up to eight decisions and one further group read.
This setting does not filter chat messages.

If search returns only activities for a role question, the reader can
check names and person details even when the fact section is full.
When the matching relationship points to a name shared by two people,
it can leave out activities that could answer the question under that name.
An activity in the same statement as the relationship can survive one
additional check of both facts and the original person.
This verification compares the full source text with the original decision
record. Even a small in-place edit can cause the ranked fact to be withheld.
The same source check applies to a single direct ranked answer such as
“What does Jo Patel teach?” even when no relationship is returned. This
can add one Neo4j read. It leaves unrelated search results and chat alone.
A request such as “I forgot what Jo Patel's mentor teaches” can trigger
verification when the role and answer already appear in search. It cannot
use that wording to retrieve a missing activity.
With current, owner-only verification, “Could you remind me what Jo
Patel's mentor teaches?” can retrieve a missing pair after checking it.
If several people share the mentor's name, even a question without a
clear verb may cause the reader to withhold their activities.
For this check, a question about “Jo   Patel’s mentor” or “Jó Patel’s
mentor” can flag the same disputed activity as “Jo Patel’s mentor”.
If another activity by the same person also ranks, the reader can check
the whole group and keep every verified hit in its original position.
With a positive person detail allowance, the same option checks a direct
question like “What does Mila Ray play?” even if a single activity has
already filled the fact budget. Two people named Mila Ray can cause that
activity to be omitted until the assignment can be verified.
Even “What does Mila Ray like to play?” can trigger a namesake check
on a ranked activity. This wording alone cannot add an answer.
“Does Mila Ray know what Ian plays?” does not trigger that check for
Mila's activities. The verb belongs to Ian.
The same safeguard can apply to “Please remind me what Mila Ray plays.”
In that form it only checks a result already found by search. It cannot
retrieve a missing answer.

If a question like “What does Mila Ray play?” has room for only one
fact and search returns her other activity, also set
`PrioritizeVerifiedPersonAction = true`. Keep `PersonActionOnly`,
`PersonDetails` and `VerifyRankedPersonActions` enabled, use a current
owner-only scope and positive person and related fact limits. The reader
can replace the unrelated activity if the stored relationship introducing
Mila and all her activities can still be verified. Leave match quality
annotations off for this option. Other people and messages keep their slots.

For a question like “What does Jo Patel's sister play?”, allow at least
two facts. When search returns the relationship plus another activity of
Jo's sister, the same option can keep the role and select the requested
activity if the entire group can be verified.

For two objects of the same activity, consider three user messages in one
session. “Jo Patel's sister Lara Nash paints flowers.” Then “Lara Nash,
Jo Patel's sister, repairs clocks.” Immediately after that, “Lara Nash,
the sister of Jo Patel, also repairs bicycles.” Both later actions need
independent confirmations through `ConfirmPeopleByPriorFact`. Preserve
the whole user statements and their source IDs.
To start with “Lara Nash is Jo Patel's sister.” instead, enable
`ConfirmPeopleByFamilyDeclaration` when writing and reading. Both
later messages must independently establish the link to that introduction.

For “What does Jo Patel's sister repair?”, use current owner-only recall
with `PersonDetails`, `PersonActionOnly`, `VerifyRankedPersonActions`,
`VerifyPersonActionSources`, `IncludeRelatedActivities` and
`IncludeAdditivePersonActions` enabled. Allow at least two related facts
and three fact slots for both activities and the relationship. A broad
question also needs room for any activity in the introduction. This opt-in can add
database reads. A second statement alone does not establish coexistence.

With `ConfirmPeopleByFamilyDeclaration` and `VerifyReviewedPersonActions`
also enabled, a standalone family relationship can support two actions
when the directory confirms the actor in each one. For example, after
“Ana Patel is Jo Patel's sister.” the consecutive user messages
“Ana Patel repairs radios.” and “Ana Patel also repairs lamps.” can
answer the repair question together. Neither name alone is sufficient.

With no ranked hits, “Which clocks does Jo Patel's sister repair?” can
return the relationship and both “wall clocks” and “desk clocks”.
Both objects must match the requested noun. A query for kinds of
clocks requires both objects to include a modifier as well. Use an
unprojected page and, in judge mode, enable `JudgeVerifiedPersonAnswers`
so the gate evaluates the set together.
With `CompleteRankedPersonPair` enabled, if both repairs and painting
take up all three slots, the relationship can replace painting for the
focused repair question. If the relationship already ranked and one of
the repairs is missing, that repair can replace painting instead. The
complete group still has to pass verification.
If you also enable `CompleteRankedPersonPair`, a question such as
“Which clocks does Jo Patel's sister repair?” can trigger a lookup
of the role holder. With only two slots, two competing repair facts
for that holder are withheld because their relationship cannot fit.
On this strict current path you may also ask “Which clocks does Jo
Patel's sister repair now?” The final noun must still match the
verified object. This does not filter every ranked fact by category.

For “What does Jo Patel's sister do?”, use an owner-only scope with
`ValidTime = ValidTimeMode.Current`, `PersonDetails = true`,
`PersonActionOnly = true`, `IncludeRelatedActivities = true`,
`MaxRelatedPersonFacts = 2` and `MaxFacts = 3`. That allows the role
and two verified activities. For a time qualifier, ask “What does
Jo Patel's sister currently do?” or “What does the sister of Jo Patel
do now?” This keeps the qualifier separate from the name.
The initial message must introduce the
holder and at least one action. Preserve whole-message source quotes.
Later actions normally need an explicit identity review. For a second
activity, a message such as “Lara Nash, who builds boats, also carves
spoons.” can qualify if the initial statement introduced Lara Nash as
Jo Patel's sister and said she builds boats. This requires a stored
confirmation from `ConfirmPeopleByPriorFact` at ingestion. Recall
rechecks the original evidence before adding the group.
For three activities, allow at least three related facts and four fact
slots. A third message can identify Lara through the original role or
the first activity. Each later activity needs its own confirmation from
that introduction. For a professional role each message must repeat the
role. If one confirmation no longer holds, the group is skipped.
Search may already have returned one or more of these facts. The reader
verifies them and adds only the remaining items, preserving the original
rank. The option defaults off. If an unrelated hit competes or the set is
incomplete or too large, the reader keeps ordinary search results without
adding a partial answer.

For a direct question like “What does Jo Patel teach?”, set
`RecallOptions.Default with { PersonDetails = true, FocusPersonDetails = true }`.
If the extra person facts include the requested action, recall can leave out
unrelated additions such as a hobby. Search hits stay in place. Broad requests
and questions without a clear match keep the usual details. This option defaults
to false and works independently of the related fact limit.

The default related limit is zero. Choose 1–8 to spend spare context space on related subject facts.
This needs the `identity-evidence` extension, an owner, a unique person and a live role fact
with both ends bound. It covers simple English possessive questions. It skips historical
recall and requests using `NamesakeFilter`. No additional model is needed.

If you repeat a fact under a new source, supply identity evidence for that assertion.
A bare fact upsert leaves the earlier decision available for review. It cannot transfer
that decision to another message just because the words match.

When a writer proposes corrections, two people who share a name can also
share a memory owner. If you have enabled identity resolution, the Neo4j
`identity-evidence` extension, the memory writer and its update judge, you
can require both stored facts to resolve to the same person. Supply trusted
identity evidence for each mention through `IIdentityContextProvider`.

```csharp
services.Configure<MemoryOptions>(options =>
{
    options.Extraction.RequireSameSubjectForWriterReplacements = true;
});
```

The option defaults to off. It adds no model call. Missing evidence, an
unsupported store or a fact that also names a relationship to end leaves the
old memory in place. Check unresolved updates before relying on a single
current value. After review, reconcile retained facts explicitly.

To retain both facts when someone mentions a second activity without
withdrawing the first, configure the Neo4j host with evidence-based
identity and the following options.

```csharp
services.Configure<MemoryOptions>(options =>
{
    options.Extraction.RequireSameSubjectForWriterReplacements = true;
    options.Extraction.BitemporalChanges = true;
    options.Extraction.RequireExplicitSubjectCorrections = true;
});
```

For example, someone who repairs radios can also repair lamps. A second
statement about lamps alone cannot retire the statement about radios
as a mistake. For a new fact with a directory-confirmed person, a single
fully sourced proposal without a correction lead can skip the update
judge. Other proposals can still reach it. Inspect the fact's `Closed`
list to see whether a correction actually took effect.
If the user explicitly corrects a statement and the writer proposes
a change over time, the strict check keeps the earlier fact live.
Inspect both statements before using either as a replacement. A real
change such as “Anne Brown now repairs clocks.” follows the existing
change rules. The check applies to writer-named facts. It can keep a
genuine implicit or delayed correction open. The user must correct
the immediately preceding statement in the same conversation and session.

When one built-in writer operation replaces a relationship and its
matching fact, enable all three settings above to check them together.
Both versions need live identity evidence. The current check accepts
two explicitly named people and a direct correction or a change marked
with “now”. A missing vote or a request that omits one category leaves
both previous records open. Inspect both versions before resolving them.

To qualify identities by family
relationships, enable the separate role option below.

With both options enabled, a speaker might say “Kai Park, the brother
of Elle Reed, also repairs lamps.” If the preceding message identified
the same person by the same relationship and said he repairs radios,
the writer can still propose a correction. The store can attach the new
activity to Kai while preserving both statements. It must verify the
original introduction, the two names in each statement, both quotes
and the proposed target. The two activity statements must be consecutive
in the same session. An explicit correction lead combined with “also”
does not qualify for this rule. Keep the identity configuration stable
when replaying messages. A retry that cannot verify a stored addition
can fail even if the added fact was deleted and the retry omitted the
actor. Do not retry the message to recreate a deleted activity.

To skip judging a single writer correction while its subject is still
pending, enable the second option alongside the same-subject check.

```csharp
services.Configure<MemoryOptions>(options =>
{
    options.Extraction.RequireSameSubjectForWriterReplacements = true;
    options.Extraction.DeferCorrectionsForPendingSubjects = true;
});
```

In the .NET extraction result inspect each fact's persistence outcome.
`CorrectionNeedsIdentityReview` means the new fact was stored but its
subject was still pending at write time. Keep the prior statement open
and review the identity before deciding whether to correct anything.
There is no automatic retry. Check `Closed` to learn what actually
changed. This signal is absent from ordinary outcomes serialized with
System.Text.Json. The MCP extraction tool's failure list omits successful
writes, including these pending corrections.

To let the writer file a replacement using a separately verified person,
enable `IdentityResolutionOptions.ConfirmPeopleByPriorFact` and set all
three options on the same host with the store-aware writer, conversational
identity policies, the identity extension and your update judge.

```csharp
services.Configure<MemoryOptions>(options =>
{
    options.Extraction.RequireSameSubjectForWriterReplacements = true;
    options.Extraction.BitemporalChanges = true;
    options.Extraction.QualifyWriterReplacementsByRole = true;
});
```

For example, the original message identifies a relative and says what
they draw. Another message names the same person and role and says what
they repair. A correction can name the person and role again and replace
the repair activity. The writer must supply the complete quote and the
stored fact ID. A bare name is insufficient. Use `now` for a real change.
Check the write outcome's `Closed` list separately from the new fact ID.
If the write fails because the same fact already exists, review its
provenance before trying to consolidate the two sources.

For example, “A small correction. Dana Page, Joan Heath’s daughter,
repairs lamps.” can correct a previously filed repair activity. Keep
the whole message in the quote. For this wording the target must be
the preceding message in the same conversation and session. A later
name or relationship conflict can prevent a verified answer.

The correction can also identify the person by the earlier activity.
For example, after “Joan Heath’s daughter Dana Page draws portraits.”
and “Dana Page, Joan Heath’s daughter, repairs radios.” the user could
say “Correction: Dana Page, who draws portraits, repairs lamps.”
The writer must target the radios fact. The role and the drawing activity
must both remain independently verifiable. This form requires the
correction prefix and a delimited description. It cannot express a
change over time. The message being corrected must predate the correction.

With the full-name scan and `ConfirmPeopleByReciprocalRole` enabled,
the correction can describe the relationship from the other direction.
After a parent introduced a daughter by name, a message such as
“Correction: Dana Page, whose mother is Joan Heath, repairs lamps.”
can correct the previously filed activity. This requires the explicit
correction prefix, independently confirmed names and the original evidence.

To keep a withdrawn sentence out of an otherwise useful conversation turn,
set the following options on the live recall request.

```csharp
var current = options with
{
    Scope = MemoryScope.For(userId, includeShared: false),
    ValidTime = ValidTimeMode.Current,
    OmitWithdrawnStatements = true
};
```

If “Lila North, who weaves scarves, also tends orchids.” is the only
assertion on file for that message and the orchid activity is withdrawn,
the returned excerpt can read “Lila North, who weaves scarves, […]”.
The original transcript remains unchanged.

An explicit distinction between two people also stays in the excerpt.
For example, after a correction, “Another Nora Shaw (Mira Clay’s sister)
collects stamps.” can become “Another Nora Shaw (Mira Clay’s sister) […]”.
This requires a full quote and only one filed fact on the turn.

For a role and an activity in one statement, the two source quotes can
meet on the same full name. For example, “Mira Clay’s sister is Nora Shaw”
and “Nora Shaw, who collects stamps.” can support the excerpt “Mira Clay’s
sister is Nora Shaw […]” once the activity is withdrawn. The quotes must
refer to the same occurrence of the name in the original message.

When both quotes cover “Mira Clay’s sister is Nora Shaw. Nora Shaw
collects stamps.” the reader can keep either independent sentence.
After the role is withdrawn, current recall can show “[…] Nora Shaw
collects stamps.” This does not link the two mentions or change history.

If the relationship was recorded earlier and only the stamp collecting
was filed from this message, a correction can still leave “Mira Clay’s
sister is Nora Shaw. […]” in current recall. The activity must cite the
whole message. The first sentence remains the user's words. Its presence
does not confirm the relationship.

Neo4j checks the original user message against the withdrawn fact and
marks an exact sentence with `[…]` in recent and relevant results. A
second fact can stay visible when each fact has a separate, verifiable
sentence in the same two-sentence message. Keep source quotes and the
namesake line judge off for this request. If the
reader cannot verify the sentence, it returns the original. Use the
ordinary history APIs for the complete transcript. An application can
still send its own copy of the conversation independently of recall.

If two people have the same name, a role can sometimes identify which one supplied
the detail. For a live, facts-only request, use
`options with { FocusRelatedPersonFacts = true, ResolveRelatedByBinding = true }`.
Keep `MaxRelatedPersonFacts` positive. The role must be the only direct fact, and
the other person's detail needs a separate confirmation from a different message.
An unresolved rival, mixed context or changed name page can prevent expansion.
This option defaults to false and does not change stored identities.

To spend those slots only on the action named in the question, use
`options with { FocusRelatedPersonFacts = true }`. For “Where does Jo Patel's mentor live?”
this can keep a current residence and skip an unrelated recommendation. A verb with no
supported predicate adds no details. This setting defaults to false. It leaves the direct
facts in place and has no effect when the related limit is zero.

For a fact-only lookup with a tight character or token budget, use
`options with { PersonDetails = true, MaxRelatedPersonFacts = 1, FocusRelatedPersonFacts = true, PrioritizeRelatedPair = true }`.
When the only items competing for space are optional details about one person,
the built-in oldest-first strategy can keep the role and one verified answer
together. This may read the related facts earlier, even when the role would
have been trimmed. It leaves original search results alone. This option is off
by default and requires working memory and rerankers to be disabled.

On a sampled `memory.recall.total` activity, inspect
`memory.recall.related_person.outcome` to distinguish a question the reader cannot parse,
a missing role, an empty store result and a detail that reached the context.
The default related limit of zero emits no such tag.

Where it runs: an ingestion with more than `MaxMentionsPerIngestion` (64) entity mentions fails before persistence;
ingestion started inside a caller-owned write transaction is rejected. Mentions in one batch are checked at commit against the
batch's earlier mentions, as if the turns had been written one after another: a host-verified key or alias joins them, while a
shared name alone leaves a proposal for review. A bulk write never merges two things on a name. Within-extraction deduplication
(`ExtractionOptions.DeduplicateWithinExtraction`) merges only exact copies, because identity keeps each original
phrasing. Owner export and import work: importing an
identity store's export brings back each confirmed identity as one entity, without decision history, evidence or open
proposals. NAMS, the hosted backend, resolves entities on its own servers and is not affected.

Evidence-based ingestion wiring: with identity switched on (`Enabled = true`), pipeline construction
rejects a backend without bounded candidates or atomic scoped ingestion; automatic mode runs the previous
resolver there instead. Switched off, it resolves no identity backend and issues no identity query. In the enabled mode,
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


### Explicit host identity evidence

Where identity runs its schema extension is added for you, and schema bootstrap applies it. Register an application-owned
`IIdentityContextProvider` when the application can supply independently substantiated identifiers:

```csharp
services.Configure<IdentityResolutionOptions>(options =>
{
    options.Enabled = true;
    options.Policies["PERSON"] = new EntityIdentityPolicy { IdentityProperties = ["employeeId"] };
});
services.AddScoped<IIdentityContextProvider, ApplicationIdentityContextProvider>();
```

`ApplicationIdentityContextProvider` is your implementation. Its `GetContextAsync` receives frozen
mention/source snapshots, the effective owner scope and cancellation. Return `IdentityHostEvidence`
with keys, a semantic kind and/or `VerifiedIdentityNameNamespace`, each carrying its authority and
source. A directory lookup or structured source can substantiate a key; copying the extractor's
Attributes cannot. Returning null supplies no assertion. A provider exception or invalid assertion
fails the unacknowledged ingestion before writes; its stable source can be retried. Disabled identity
never resolves the provider factory.

Keyless conversations get continuity from two opt-in sources of contextual evidence, both governed by
the type policy's `AllowContextualConfirmation`. With the store-aware writer, set
`LlmExtractionOptions.MemoryWriterEventIdentities = true`: the writer may say which stored entity a
mention names (a checked reference, no extra call) and its replies are schema-checked with at most one
correction call; rejected operations appear in the ingestion outcomes as
`MEMORY_WRITER_OPERATION_REJECTED`. With an `IIdentityAdjudicator` and `MaxAdjudicationsPerIngestion > 0`,
the Neo4j backend's `IIdentitySourceProvider` (registered by `AddNeo4jAgentMemory`) lets the adjudicator
see each candidate's own source message, read in the owner's scope.

```csharp
services.Configure<IdentityResolutionOptions>(options =>
{
    options.Enabled = true;
    options.MaxAdjudicationsPerIngestion = 2;
    options.ApplyConversationalPolicies(); // events, people, organisations: confirmable by checked contextual evidence
});
// Read context turns so "the cutover" said after "the go-live" is resolved with both turns. Extraction settings live
// on MemoryOptions.Extraction: Core builds the extraction stage's options from it, so Configure<ExtractionOptions> has no effect.
services.Configure<MemoryOptions>(options => options.Extraction.ExtractionContextTurns = 4);
// Review queue: open proposals the policy left for a person or an operator.
var queue = await provider.GetRequiredService<IIdentityDecisionRepository>().ListPendingAsync(ownerId, 50);
// How long it is (IBP-10), and why each decision stands as it does (ER-EXPLAIN): "possibly-same: ambiguous-name, uncertain".
var waiting = await provider.GetRequiredService<IIdentityDecisionRepository>().CountPendingAsync(ownerId);
foreach (var decision in queue) Console.WriteLine($"{decision.Observation.Name}: {IdentityMatchKey.For(decision)}");
services.Configure<LlmExtractionOptions>(options => { options.UseMemoryWriter = true; options.MemoryWriterEventIdentities = true; });
```

When a later message repeats a full name but the writer returns only a fact, you can
also enable `LlmExtractionOptions.MemoryWriterFullNameMentions` on that writer.
This offers an exact, case-sensitive full name of a stored person shown to the writer
for the usual identity checks. A confirmed mention can support a direct fact binding.
It makes no extra model call and is off by default. A first name alone is insufficient.

The writer can already propose a reference for a quoted fact endpoint. The full-name
option covers a name the writer otherwise omitted. It leaves explicit entity operations
alone. If a message introduces “another” person of the same full name, a pending
decision needs review before the earlier person can receive that fact.
This includes short introductions such as “another teacher named Ruth Lima”
and explicit distinctions such as “Ruth Lima (a different person)”.
This also applies when you enable `JoinSoleExactNameCandidate` for people.

To keep a writer’s bare name quote from resolving a person in a question
such as “Did Nadia Perez call?”, set
`IdentityResolutionOptions.DeferUncertainPersonReferences = true`.
Use the conversational person policy and leave `JoinSoleExactNameCandidate`
off for people. This optional English check covers explicit and implied
full-name references. If you also use a contextual identity model, the
check runs before it can match a newly proposed full name with no stored
reference. It also checks the actor of simple actions, including
when a writer assigns one person’s activity to another name in the message.
If the writer proposes a correction, a preceding question such as “Which
sister was this?” can leave the named person pending. A writer citation
that gives only a different candidate’s full name can also require review.
A deferred explicit reference needs review. The
original fact can still be stored, including when a check drops an
implied reference. The option defaults off.

To leave “Hannah Green sells prints.” for review when the writer supplies
only a name and a new activity, enable
`IdentityResolutionOptions.DeferBarePersonActions` with the conversational
person policy and owner-only contextual adjudication. This skips the
identity model for that match. The fact is still stored. A reviewer can
confirm or revoke the assignment. The option defaults off and can also
defer a genuine repeat when the message gives no distinguishing detail.

If a user says “Lila North, who weaves scarves, also tends orchids”, the
writer might propose Lila again even though the earlier action is on file.
To allow that reference to identify her, use owner-only Neo4j identity
storage and the conversational person policy, then set
`IdentityResolutionOptions.ConfirmPeopleByPriorFact = true`. Leave
`JoinSoleExactNameCandidate` off for people. The new action must be quoted
as a single user statement and the earlier action must already be bound to
that exact person. A bare name or an uncertain match still needs review.
So does a match with a live business or place using either person's name
under the same owner. The store also defers if it cannot check the full
list within the [name lookup limits](architecture.md).
This option is off by default and adds no model call.

For example, after “Mike Webb draws portraits.” a later message could
say “Remember Mike Webb, who draws portraits? Mike Webb repairs radios.”
The writer must quote the whole later message for the new activity.
The reminder must match the earlier verified fact and both sentences
must use the same full name. A pronoun is insufficient.

The same option can use a relationship stated in both turns. This includes
some occupations such as coach when both names are already verified people.
For example,
start with “Nina Hart’s cousin is Mila Ray. Mila Ray fixes clocks.”
You can also introduce both facts in one statement, such as “The cousin
of Nina Hart is Mila Ray, who fixes clocks.”
Later, “Mila Ray, Nina Hart’s cousin, plays chess.” or
“Mila Ray (Nina Hart’s cousin) plays chess.” can identify Mila
if the writer proposes her full name and quotes that whole turn for
the new fact. Both people, their relationship and the earlier activity
must still be unambiguous and current. You can leave
`MemoryWriterFullNameMentions` on. If the scan picks up Nina, her
reference must also be confirmed. This route cannot use a role alone.

For consecutive user statements in one conversation, you can also turn on
`IdentityResolutionOptions.ConfirmPeopleByPreviousRole` alongside
`ConfirmPeopleByPriorFact`. After “Joan Heath’s daughter Dana Page draws
portraits.” a follow-up such as “That same daughter, Dana Page, repairs
radios.” can identify Dana. Both names and the earlier relationship must
be unambiguous. The speaker must explicitly refer back to the earlier
role. A different conversation or an intervening message blocks this
route. Use strict source verification to recheck the evidence at recall.

If the first message only says “Dana Page is Joan Heath’s daughter.”,
also enable `ConfirmPeopleByFamilyDeclaration`. Have the writer name
both people and quote the whole relationship. The same follow-up can
then identify Dana. Even a single assistant reply between the two
messages blocks this match. Use a separate, independently verified
reference for a correction.

For a correction in a third consecutive user message, combine those
identity options with `MemoryWriterFullNameMentions` and the extraction
options `QualifyWriterReplacementsByRole`,
`RequireSameSubjectForWriterReplacements` and `BitemporalChanges`.
The writer must quote each statement in full. An eligible sequence is

1. “Dana Page is Joan Heath’s daughter.”
2. “Dana Page, Joan Heath’s daughter, repairs radios.”
3. “Scratch the radios. Dana Page, the daughter I mentioned, repairs lamps.”

The third message can also be “Correction about Joan Heath’s daughter.
Dana Page repairs lamps.” It can begin “Let me correct what I said about
Joan Heath’s daughter.” This requires the full quote, an observation of
Dana Page, the writer’s checked full-name reference to Joan Heath, and
a single correction targeting the preceding claim. A fact alone or a
quote of just the final sentence is insufficient.

With the named correction, the second statement can also be “That same
daughter, Dana Page, repairs radios.” That statement must already have
identified Dana through the declaration. Joan’s full name and confirmed
identity are then required on the correction. “Scratch the radios” alone
cannot establish who Joan is.

If the second message names both people as in step 2, also enabling
`RequireExplicitSubjectCorrections` allows “I got that wrong. Dana Page
repairs lamps instead of radios.” The original activity and family
relationship must be unambiguous. No other message, including an
assistant reply, can come between these three user messages.
With withdrawn-statement filtering, both recalled chat sections keep
that correction in full until you withdraw the replacement as well.
For an intact single-claim source, the excerpt then reads “I got that
wrong. Dana Page […]”. The stored messages stay unchanged.

The third statement must correct the exact old fact. The update judge still
decides whether to close it. Use the strict current action checks
and withdrawn-statement filtering to keep the correction in context
and omit the withdrawn assertion from recalled chat.

For a family role described from the other person's perspective, enable
`IdentityResolutionOptions.ConfirmPeopleByReciprocalRole` alongside
`ConfirmPeopleByPriorFact` and `MemoryWriterFullNameMentions`.
For example, “Joan Heath's daughter Dana Page draws portraits.” followed by
“Dana Page, whose mother is Joan Heath, repairs radios.” can connect the
repair activity to Dana. Joan's second mention must independently resolve
to the same person. A competing child can prevent this match. The option
defaults off, adds database checks and needs no additional model call.
Use the live source checks above for ranked person action questions.

If you also use a contextual adjudicator, set
`IdentityResolutionOptions.PreservePriorFactOnAgreement = true` together
with `ConfirmPeopleByPriorFact` and `DeferUncertainPersonReferences`.
When the adjudicator selects Mila and cites both messages in full, the
writer can still check the earlier introduction and activity. This gives
verified activity recall independent evidence for the new action. The
option defaults off. Enabling it can add database reads at ingestion and
does not request another model call.

The first turn can also say “Mila Ray (Nina Hart’s cousin) fixes clocks.”
Have the writer identify both people and quote the entire turn for both
the relationship and the activity. The later statement must name Mila,
Nina and the same role again to use this introduction.

When passing earlier conversation to the writer, keep it in
`ExtractionWindow.Context` and put the single new message in `Targets`.
The new message must express the qualification itself. Earlier chat can
help the writer interpret it. This also applies when the writer first
encounters the two people. Put the complete introduction in one target.
The store still verifies the original facts.

If your writer also reports Nina's relationship to Mila in that statement,
set `IdentityResolutionOptions.PreserveRepeatedRoles = true` alongside
`ConfirmPeopleByPriorFact`. Both facts can quote the entire message.
When the earlier relationship is independently verified, two quotes
may also share exactly one name. In “Jo Patel’s sister Maya Patel
builds boats.” the relationship can cite “Jo Patel’s sister Maya Patel”
and the activity “Maya Patel builds boats.” The two quotes refer to the
same occurrence. Repeating the name in separate sentences is insufficient.
The original relationship keeps its source. Its write outcome is
`AlreadyStored` and the new identity decision records the repetition.
This option leaves the role's mention count and confidence unchanged.

If a later user message repeats only the activity with the same named
relationship, the writer may propose it as a new fact. For a single
fully quoted, undated assertion, these options also protect the original
person binding and its source. Check the fact outcome for `Skipped`
and `MemoryErrorCodes.FactCitationPreserved`. The user message stays
available. Use the independent identity decision to see whether the
new reference was resolved. There is no fact ID on this outcome.
With `DeferUncertainPersonReferences`, this protection also covers
tentative or pending references to a person by full name. If another
person with the same name does the same activity, the citation check
can cost one additional lookup. The earlier fact keeps its source.
Use the new message and decision to review the second person. No
second fact is stored under the shared key. An identical retry of
the same skipped observation stays skipped after the older activity
is deleted or superseded.
Keep the actor on retries. With repeat protection on, an attempt to
drop that observation or retrofit a skipped activity onto an earlier
entity-only decision fails the write.
If the source is confirmed but the holder remains pending or separate,
an eligible repeat produces a relationship observation and a fresh activity.
This can use the same two overlapping quotes. The activity belongs to
the new observation until the holder is settled. A fully quoted simple
possessive with an unfamiliar relationship word can preserve an existing
claim without making that word available for automatic linking.
For current owner-only recall, enable `OmitWithdrawnStatements` to omit
a corrected terminal activity from supported disputed statements in chat.
If the original observation still matches the full user message and the
activity is the only filed fact, the reader can also keep a short
description before the corrected action in both message sections.
The original history remains available. Use `VerifyRankedPersonActions`
with person action recall to check search hits for a live dispute, even
when the relationship word is unfamiliar. These checks are independent.
For this pair of operations, incomplete quote ranges on an existing role
or the proposed activity outside that verified overlap cause the whole write to fail. Supply the complete
current statement for both and retry. The failed write stores no activity.
Apply the identity-evidence migrations through v8 before enabling this
option. Once a repeat is verified, retry the same two operations. After
deleting the activity, replaying that message with a shorter list of facts
also fails. A new statement needs its own message ID. The upgrade can only
index earlier repeats whose subject bindings still exist.

Keep the relationship outcome's
`PersistedId` to inspect the separate claim with
`IIdentityDecisionRepository.GetRelationshipObservationAsync` or to end it
through `IRelationshipRepository.EndAsync` in the exact owner scope. The
claim prevents a verified answer through that role while it remains live.
Use ranked verification for current person recall. Chat text is unchanged.
This option is off by default. It requires the ordinary atomic identity
writer. Retry a recorded pair with both original operations. Changed retries,
closed roles or an existing activity can cause the write to roll back.

To keep a distinction such as “Another Lena Park repairs bicycles” for later
review, enable `IdentityResolutionOptions.RetainDistinctPersonMentions`.
When the writer supplies a quoted fact alone and one owned person matches,
the option can keep a pending identity. A later fact naming Lena Park might
then have no safe assignment. Review the proposal before relying on that name.
This option defaults off. Use the store-aware writer with owner-only Neo4j
identity evidence, no host identity provider and the default person policy
for sole names. See [eligibility and costs](architecture.md).

For a first family introduction with two new people, enable
`IdentityResolutionOptions.ObserveQuotedFamilyIntroductions` to recover either
or both missing observations. For example, “Ivy Green, the sister of Mira Stone,
paints murals.” must be the full quote for both the relationship and the
painting activity. Enable entity and fact extraction with the store-aware
writer and owner-only Neo4j identity evidence. Leave room for two mentions.
This option defaults off. It adds a retry check for owned fact writes, up
to two candidate checks and transactional checks of the statement and
existing names. An altered retry or a conflicting prior source for the
same unversioned fact can fail the write. It supplies
no automatic match to an existing person. See [eligibility](architecture.md).

The first quote can also say “Ivy Green, a sister of Mira Stone, paints
murals.” A later reference such as “Ivy Green, Mira Stone’s sister,
repairs radios.” can use that evidence with `ConfirmPeopleByPriorFact`.
Repeating “a sister of Mira Stone” cannot establish that it is the same person.

For an introduction containing just “Ivy Green is Mira Stone’s sister.”,
have the writer supply both names and a whole-message relationship quote.
If the writer can omit one or both entity entries, you can separately
enable `IdentityResolutionOptions.ObserveQuotedFamilyDeclarations`.
It still needs the exact relationship fact, both new full names in
the statement, two mention slots and owner-only identity evidence.
It adds exact name checks, a source lookup on owned writes and stricter
retry checks. Keep this option on for retries. A changed operation can
fail the write. Leave it off to retain ordinary writer behavior.

For a standalone opening such as “Ivy Green is Mira Stone’s sister.”
the built-in writer can also skip the initial chat call. On your
existing identity-enabled Neo4j host with conversational person policies
and two available mention slots, configure the registered writer.

```csharp
services.Configure<IdentityResolutionOptions>(o => o.ObserveQuotedFamilyDeclarations = true);
services.Configure<LlmExtractionOptions>(o =>
{
    o.UseMemoryWriter = true;
    o.MemoryWriterEventIdentities = true;
    o.MemoryWriterReadFamilyDeclarations = true;
});
```

Use the stored message ID and matching user with `ExtractAndPersistAsync`.
Request entities and facts. Supply one plain user message without
earlier context. The service can attach context from the session
automatically. Context, other speakers, tool calls and unmatched wording
keep the normal writer path. A recognized declaration requires both
people to be new or an intact retry of the original write. Treat a
conflict as an ingestion failure. Do not retry under a fresh message ID.
The fact still goes to your configured embedding provider.

If you also set `IdentityResolutionOptions.DeferUncertainPersonReferences`
to `true`, the service checks the writer's proposed family facts when
the local reader leaves a single owned user message to the writer.
For example, “Is Mina Ward Joel Frost’s cousin?” can no longer supply
that positive fact through a writer add or replacement. Look for a
skipped fact with `FactValidationFailed` in the ingestion outcomes.
If the writer confirms a stored family fact by ID instead, a failed
check leaves its mention count and confidence unchanged. This does
not withdraw the relationship. The message is still available as
conversation history. This safeguard requires both full names and
recognizes a limited set of English cues.
For example, “Leon Banks-Hall is not Lena O'Neil's uncle” can block a
proposed family fact or a confirmation when both spellings match.
The local reader still requires its usual evidence for a positive write.

For an activity inside a relative clause, enable
`IdentityResolutionOptions.ConfirmPeopleByRelativeClause` with
`ConfirmPeopleByPriorFact` and `MemoryWriterFullNameMentions`.
For example, after filing the relationship and an activity together,
the user might write “Mina Ward, who paints murals, is Joel Frost’s
cousin.” Have the writer add just the activity with Mina as its subject
and cite the entire message. If the first message only declared the
relationship, also enable `ConfirmPeopleByFamilyDeclaration`.
The new switch defaults off. Keep it on for exact retries. A deleted
activity cannot be recreated by retrying its original message.

If the user then says “Mina Ward, the cousin of Joel Frost, also paints
portraits.”, use the additive recall options and allow at least three
facts for the relationship and both activities. With
`OmitRejectedPersonActivity`, a gate rejection of that verified pair
can hide both activities in recalled chat. The stored text stays intact.

To correct a single embedded activity, enable
`QualifyWriterReplacementsByRole` and `RequireExplicitSubjectCorrections`
in the extraction options and configure an update judge. Have the writer
target the exact previous fact when the next user turn says, for example,
“Correction: Mina Ward, the cousin of Joel Frost, paints portraits.”
For current owner-only recall also enable `OmitWithdrawnStatements`.
Otherwise historical chat can still include the earlier activity.

For a later reference to this person, use the stored relationship.
Enable `IdentityResolutionOptions.ConfirmPeopleByFamilyDeclaration`
with `ConfirmPeopleByPriorFact` and `MemoryWriterFullNameMentions`.
The next user message can say “Ivy Green, Mira Stone’s sister, repairs
radios.” Keep both names and the whole action in the quote. The option
defaults off. It adds verification reads and a retry check to owned fact
writes. For current answers use owner-only person action recall with
`VerifyRankedPersonActions` and `VerifyPersonActionSources`. Keep
`IncludeRelatedActivities` on for questions about the relationship.

When you want the agent to abstain on a pair of unverified activities,
you can also set `RecallOptions.OmitUnverifiedActivityPair = true`.
Use an explicit owner and session, current person action recall and the
verification options above. If both competing activities were removed
from the fact list, the reader can check all three facts again. When
only the family relationship verifies and both subjects can be isolated,
it shortens the two cited user
turns wherever they appear in recent and relevant messages. You can set
either message limit to zero. Both turns must still appear on the combined
page and all copies must agree. A lone turn stays intact. The original
conversation stays untouched.
This option defaults off. Leave it off when your agent needs to reason
over both unverified claims or the wording of a possible correction.

With `IncludeDiagnostics = true`, check
`result.Context.RelevantFacts.Diagnostics?.UnverifiedActivityPairOmitted == true`
to distinguish this omission from an empty search. The host can ask
for clarification. The flag says neither which activity is current nor
whether both claims describe the same person.

If `result.Context.RelevantFacts.Diagnostics?.UnverifiedActivityPairVisible == true`,
both excluded activities were still in chat at assembly. Consider asking
which person the speaker meant before passing the context to an answer
model. This warning adds no text to the prompt. With diagnostics enabled,
checking a pair that could not be shortened can also cost a live evidence
check and an owned message lookup. A later gate may remove a message.
Both flags can be absent when evidence is incomplete.

For a writer that sometimes omits a new person from its entity list, you can
enable `IdentityResolutionOptions.ObserveQuotedRoleHolders`. This handles a
single assertion such as “Eva Dale's brother, Hugo Lee, makes pottery” when
both facts quote the full sentence and the writer added only Eva. The same
check handles “Hugo Lee is Eva Dale's brother and makes pottery”. It also
supports a single actor doing several things, as in “Eva Dale's brother,
Hugo Lee, makes pottery and teaches drawing”. Each fact in a coordinated
list must quote the complete statement. To extend
this to a previously confirmed Eva, also set `ObserveRoleHoldersForConfirmedSources`.
The writer needs a supported reference and a prior live bound fact for her.
Here the two quotes may overlap on Hugo's full name in the same statement.
The new holder's details can surface on unrelated questions when broad
person expansion is enabled. Check the effect on your queries. This case costs
one extra bounded read during the write. Use an
owner-only scope with Neo4j identity evidence, no host identity provider and
the default setting for sole-name joins. The option defaults off. It can add
a candidate lookup, a query embedding and a bounded check of the live names.

Host planning, receipt persistence and original-observation assertion indexing are verified for
the documented cases (511 focused per runtime, 7,899 root and 230 live consumers). Indexing uses the same atomic Neo4j runner and
scopes as the decision/facts, does not stamp an existing confirmed target or reassert on replay,
and does not manufacture a calendar key from an incomplete value. The optional LLM adjudicator,
review/revocation and event evidence expansion remain unfinished. Registering a host provider does
not activate those capabilities or change the default preset.


### Evidence-based person links and corrections (opt-in)

Two options decide a returning person and a correction from evidence about
the claim instead of the wording of the sentence. Both default off.

```csharp
services.Configure<IdentityResolutionOptions>(options =>
{
    options.LinkPeopleByExactName = true;
    // Hosts that set identity policies explicitly apply them again afterwards.
    options.ApplyConversationalPolicies();
});
services.Configure<MemoryOptions>(options =>
{
    options.Extraction.RequireSameSubjectForWriterReplacements = true;
    options.Extraction.RetireWriterTargetedCorrections = true;
});
```

`LinkPeopleByExactName` links a mention to the only stored person with
exactly that full name. A person nominated only because they appeared in
a nearby turn, under an unrelated name, no longer counts as a rival. Two
stored people with that name, a nominee whose name contains the mention or
is contained in it, and a statement that introduces another person of the
same name ("another Marta Quinn") still leave the decision open. So does a
statement that is hedged or doubts who is meant ("maybe", "not sure",
"not the same one"). A hedged claim filed as asserted would read as a
contradiction, so such a link waits until the claim carries its modality.

`SeparateClaimDoubtFromIdentity` (with `LinkPeopleByExactName`, set before
`ApplyConversationalPolicies`) keeps that doubt with the claim instead.
"Marta Quinn runs the bakery on Elm Street, apparently" links Marta Quinn,
so the next plain mention of her is not blocked by a waiting copy. A
statement that doubts who is meant, or introduces another person of the
same name, still waits. A hedged correction ("I'm not sure, but maybe
Marta Quinn runs the bakery on Oak Street") links the person but never
retires the earlier claim. With `RetireWriterTargetedCorrections` the
pair is recorded as unresolved, and recall leaves both claims out of every
section, and both turns out of recalled chat, until a later statement
settles it.

`ReadUnresolvedMentions` (with `MemoryWriterUnresolvedMentions` and an
identity adjudicator) asks the gated reader about each scanned name that
fits a stored entity while nothing in the turn decided it. "Bruno had
lunch with Ana today" with one stored Ana, and no writer reference, is
read against that Ana: the reader's "same" links it, and anything else
leaves the record as it was. A name rule alone never links such a name.

`RetireWriterTargetedCorrections` lets a writer's `correct` or `replace` of
a stored fact close it when:

- both facts are bound to the same confirmed person;
- both are the owner's and still live;
- the new fact keeps the stored fact's predicate;
- the update judge approves;
- the new statement is a saved message of the owner's conversation.

The sentence-shape checks of `RequireExplicitSubjectCorrections` do not
apply, so "Sorry, my mistake: Marta Quinn runs the bakery on Oak Street"
and "Marta Quinn runs the bakery on Oak Street, not Elm Street" both
qualify. A hedged statement ("maybe", "might", "I'm not sure") or one that
disputes who was meant keeps both facts. That check is an English word
list and can only veto. The writer's operation and the judge decide that a
correction was stated, so register a judge that reads the source.

With `RecallOptions.OmitWithdrawnStatements` as well, recalled chat follows
the retirement. When a turn's only claim was retired, the claim's saved
quote locates it. The text up to the person's name stays and the rest of
the quote becomes "[…]": "That same coach, Ilse Varga […]". If the name
cannot be kept without the retired value, the turn is withheld from chat.
Stored messages are unchanged.

A link that waits can leave two live claims that may be about one person:
"Marta Quinn runs the bakery on Elm Street", then "I'm not sure, but maybe
Marta Quinn runs the bakery on Oak Street". With `LinkPeopleByExactName`
and `OmitWithdrawnStatements`, recalled chat withholds both turns while the
identity is undecided. The rule reads identity records, not wording: one
claim's person still waits between candidates, and a candidate holds a
live claim with the same predicate and another value. The stored facts
and messages are unchanged. Once the decision no longer waits, the rule
no longer applies.

`RecallOptions.AnswerFromGraphAnchor` answers a person question from the
graph instead of from its wording. It is used with `PersonActionOnly`,
when search ranks nothing and the person-question checks add nothing.
The question must name exactly one confirmed person. A possessive
("Dev Marsh's aunt", "the aunt of Dev Marsh") follows that person's own
stored relationship with that word to one confirmed person. The answer is
that person's live claims that share a word with the question ("Which
shop does Dev Marsh's aunt run?" finds "Kira Holt runs the bakery on Mill
Lane"), or all of them when the question asks only what the person does.
A claim that an undecided same-name claim contradicts is left out.
Anything unclear adds nothing: a synonym of the stored verb, an inverse
relationship, or two people named without a possessive. Current valid
time and an owner-only scope only.


### Dedicated identity model registration under qualification

The LLM package provides `AddIdentityAdjudication(clientFactory, maxInFlight: 8)` for an explicitly
chosen, host-owned singleton IChatClient. The adapter is lazy, leaves a custom IIdentityAdjudicator
registration in place, bounds in-flight calls and drains them on asynchronous disposal without
disposing the host's client. This registration neither switches identity on nor replaces extraction's
client; without it, the second opinion asks the extraction model. With IdentityResolutionOptions.Enabled, Core uses one call budget per ingestion and
retains a typed contextual receipt; off and zero-budget modes never construct the adjudicator.
By default model verdicts remain review evidence. Only an explicit per-type
AllowContextualConfirmation policy can propose confirmation. Durable source/candidate freshness
has deterministic unit/live acceptance; real-model quality remains unmeasured. See the
[implementation checkpoints](evidence-based-identity-implementation.md).
Registering this adapter alone does not enable identity or change a preset.


With an explicitly registered singleton identity-model client, a review-only configuration is:

```csharp
services.AddIdentityAdjudication(sp =>
    sp.GetRequiredKeyedService<IChatClient>("identity-model"));
services.Configure<IdentityResolutionOptions>(options =>
{
    options.Enabled = true; // always on; its identity-evidence schema is added for you
    options.MaxAdjudicationsPerIngestion = 1;
    options.MaxContextUtf8Bytes = 8192;
    options.AdjudicatorMaxOutputTokens = 512;
    options.Policies["PERSON"] = new()
    {
        ContextProperties = ["city", "team"], // untrusted context, never verified identifiers
        AllowContextualConfirmation = false
    };
});
```

The client is host-owned. A missing optional adjudicator keeps deterministic behavior; disabled
identity or a zero call budget does not construct it. A permitted model confirmation still needs
fresh authorized source messages, unchanged candidates and no deterministic contradiction at
persistence. Exact quotes do not guarantee a model's conclusion; use the review-only default
until the application's model and corpus are qualified. See the implementation page for the
actual passing checkpoints, unfinished review lifecycle and model-quality limitations.


### Explicit identity review (under qualification)

After explicitly enabling and migrating `identity-evidence`, use
`IIdentityDecisionRepository.GetAsync` to inspect the decision in the exact owner scope.
The host authorizes the reviewer; the `Actor` string is an audit field, not authentication.

```csharp
var current = await decisions.GetAsync(decisionId, ownerId, cancellationToken)
    ?? throw new InvalidOperationException("Unknown decision in this owner scope.");
var request = new IdentityReviewRequest
{
    DecisionId = current.DecisionId,
    OperationId = Guid.NewGuid().ToString("N"), // persist this request for identical retries
    ExpectedVersion = current.Version,
    Action = IdentityReviewAction.Confirm,
    CandidateEntityId = candidateEntityId,
    Actor = authorizedReviewerId,
    Reason = "Reviewed the original sources and verified this reference."
};
var outcome = await decisions.ReviewAsync(request, ownerId, includeShared: false,
    cancellationToken: cancellationToken);
var history = await decisions.GetHistoryAsync(decisionId, ownerId, limit: 32,
    cancellationToken: cancellationToken);
```

`Confirm` selects a fresh, live, visible identity after domain checks. It cannot override
contradictory keys, incompatible types or different/incomplete calendar values. `Reject`
removes a currently pending candidate. `Revoke` requires a confirmed decision and a null
candidate; it returns that decision's support to its original observation. None changes
the original words or removes unrelated `ABOUT`/`RELATED_TO` support.

Use a new operation ID for a new review. Retry the identical saved request after a lost
commit acknowledgement. A retry returns `AlreadyApplied`, its `AppliedRevision` and the
possibly later `CurrentDecision`. Changing the request under the same key is refused.
A stale expected version requires reading and reviewing the new current state.
History is newest first, up to 64 per call; `beforeVersion` is an exclusive cursor.
Null owner means shared-only; it never means every owner. Shared targets require explicit
`includeShared: true` on an owned review.

The first backend passes129 real-Neo4j decision/ingestion cases, including concurrent review,
every-statement rollback, lost acknowledgement/restart and later facts/relations. The stale-alternative follow-up also passes; ownership portability and complete feature acceptance remain open.
External backends keep default-safe unsupported methods until they implement this capability.

### Historical fact recall

For a question such as “Which offices did I work in during 2022?”, the built-in Neo4j
services can search across the entire year. Two roles that held at different times can both
appear. A fact learned in 2024 can still explain what happened in 2022.

```csharp
var memory = MemoryOptions.CreateRecommended();
memory.ResolveHistoricalPeriods = true;
```

The option is off in every preset. With it off there is no extra parsing, lookup or model
request. The opt-in resolver recognizes completed English calendar periods, including a
named year or month, yesterday, last week (Monday through Sunday), last month, last year
and last summer (June through August of the preceding year). It also recognizes some explicit
days and ranges. A supplied `RecallRequest.TemporalReferenceTime` anchors the question in
its original offset. Otherwise the service clock supplies the reference. The knowledge
cutoff remains the service clock. An unrecognized phrase follows the existing routing rules.

States qualify if any part of their validity overlaps the requested period. A state ends
exclusively. A dated event qualifies at its stated precision, with an unspecified precision
using the stored instant. Unknown dates alone do not rule out a fact. Corrections can
withdraw earlier evidence. A genuine change of state preserves the previous interval.
The question “What did we believe at the end of 2022?” still belongs on
`RecallAsOfAsync` with explicit clocks. Setting `TemporalQueryClocks.ValidAndTransactionTime`
also preserves the existing point-in-time route.

For a resolved period, inspect `MemoryContext.ResolvedTimeWindow` and `RelevantFacts`.
The built-in assembler also recognizes calendar periods when called directly or through
the memory gate. A custom assembler is responsible for its own time handling.
The period path uses vector search and any requested predicate expansion. It bypasses
present-day hand-over, reminders, look-ahead sections, fan-out and the live namesake
filter. Raw conversation, preferences, profile and GraphRAG text remain separate sources
and can refer to other dates. This option constrains fact evidence. It does not reconstruct
a historical copy of the entire context. Custom backends without period support retain
the original route.

With the migrated `identity-evidence` extension and the corresponding detail options enabled,
a unique event named in “at the autumn workshop” can supply a date. Conflicting dates or
ambiguous event identities supply no period. Person details follow explicit subject
and object bindings (`IdentityFactBinding`) on the role fact. Name filings written by
`IdentityResolutionOptions.FileFactsByNameWord` are separate and do not authorize a
historical link. This path does not read `identity_name_filings`.
A named relationship such as “Pat’s tutor” can also use a decision-owned edge when
relationship recall is enabled. Before adding details, the reader compares bound role
facts and requested relationships for the same owner. It checks all candidates before
applying display limits. If Pat had two tutors during the period, a single observed
relationship cannot choose one tutor's teaching subject. A pending role binding can
also prevent that choice. Retrieving the role fact by vector search gives it no extra
authority. Independently retrieved facts remain available.

An observation's creation time records when it was learned. Its start can be unknown.
A bound role outside the requested period can rule out an undated edge. Spaces, hyphens
and underscores separate role words, so `lead tutor` and `LEAD_TUTOR` share a date check.
A detail must overlap the period and the applicable role and relationship dates.
An incomplete evidence page prevents expansion. This is a current-knowledge read.

Vector retrieval widens at most once to a maximum of 2,000 neighbors. A crowded index
can still miss matches. Identity expansion is private to one owner and declines incomplete
pages. The reader limits the owner to 1,024 decisions, 64 revisions per decision, 16 Mi
characters of selected revision data and 1,024 bound endpoints. Relationship reads are
limited to 1,024 observations. These limits can leave a question without a usable anchor.

### Opt-in event details

Alongside the existing identity configuration and migrated `identity-evidence` extension:

```csharp
var memory = MemoryOptions.CreateRecommended();
memory = memory with
{
    Recall = memory.Recall with
    {
        TimeWindows = true,
        Upcoming = true,
        OverlapExpansion = true,
        EventDetails = true,
        MaxEventDetailFacts = 8
    }
};
```

This retrieves unscored facts already bound to the dated event, within the existing context budget;
it does not manufacture missing event references. It is live-only. With identity-evidence enabled,
legacy owner export/import is explicitly unsupported, including empty owners; erasure remains
available. Full identity portability is a separate follow-up. Compilation, unit and actual-store
checks pass; see the implementation status for exact model outcomes and limits.

### Writer event-reference option

`LlmExtractionOptions.MemoryWriterEventIdentities` defaults to null: on where evidence-based identity runs, off
elsewhere (an explicit `true` or `false` wins). With the store-aware writer
enabled, it appends instructions to emit source-grounded `EVENT` observations and separate atomic
event-subject facts for the stated date, place and participation. The writer's default prompt
remains unchanged. This addresses the write/read seam: a retrieval hop cannot recover event details
if the writer never emits an event reference. It does not confirm identity, invent missing sources
or bypass the resolver's domain vetoes; model compliance still requires the bounded actual runs.

Enable this option alongside the existing identity writer configuration and `Recall.EventDetails`.
It is explicitly enabled in the synthetic `graph-identity-writer` arm and is not a new global
Recommended default. Unit controls for the unchanged default prompt and event-shaped writer output
pass in the current .NET8/9/10 matrix. The real physical-event hop passes; a remote identity remains Pending, so automatic expansion is not guaranteed.
