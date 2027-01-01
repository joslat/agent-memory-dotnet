# Identity evidence

Host assertion storage, bounded candidate lookup and identity decisions. Registration does no database work.
Since 2.2 the extension follows evidence-based identity: it is added wherever identity runs, which by default is
wherever the store-aware writer runs on Neo4j (`IdentityResolutionOptions.Enabled` null; `true` always, `false` never),
and its scripts are applied by schema bootstrap with the rest of the migrations (since 2.3.0; before, only by an explicit
`IMigrationRunner` call, which nothing in the library made, so installed applications ran identity without its unique
constraints and lookup indexes). Adding it by hand does not by itself switch identity on. See [identity on by default](../getting-started.md#evidence-based-identity-is-on-by-default-22) and the
[versioned implementation checkpoints](../evidence-based-identity-implementation.md).

## Shape

`(Entity)-[:HAS_IDENTITY_EVIDENCE]->(IdentityEvidenceAssertion)` records explicit authority and source.
Entity properties: `identity_evidence_version`, `identity_calendar_key`, `identity_observation_key`, and
`identity_surfaces` (the names the facts bound to an owned entity used, kept as facts are bound and carried by owner
export; recall for people reads them on people; see Recall for people).
Assertion properties: `id`, `assertion_kind`, `namespace`, `authority`, `source_id`, `owner_scope`,
`payload`, `lookup_key`, `surface`, `subject_kind`, `calendar_key`, `created_at`.

## Cypher

The extension owns `0001_identity_evidence.cypher`: unique assertion IDs and lookup, surface and
calendar-key indexes. Query text lives in `IdentityEvidenceQueries`. Every input is parameterized.
Exact IDs use K+1 to detect truncation before hydrating at most K contexts. Lexical/vector pools and
candidate context are bounded. Evidence loads at most 65 assertions; the extra row marks the
candidate incomplete, blocking confirmation and model adjudication. `0005_person_surfaces.cypher` adds the
`entity_owner_type` and `entity_owner_key_type` indexes, so recall for people seeks an owner's people instead of walking
every entity. It backfills nothing: binding keeps `identity_surfaces`, and a person bound before it is read through its
bindings until its next binding.

## Semantics

`IIdentityEvidenceRepository` registers additive keys, aliases, kinds and name namespaces. Calling
code is responsible for verifying its authority/source. Extraction attributes and ordinary aliases
remain untrusted. Writes require the entity's exact owner; null selects shared entities only. Shared
scope and an owner literally named `*` have different scope encodings. No physical merge occurs.

Composite key values and component names use ordinal comparison. Extra supplied attributes do not
alter the configured key shape. Authority name comparison currently supports Ordinal only; an
OrdinalIgnoreCase policy requires another capable backend. Fuzzy/vector relevance never proves
identity. New calendar-value lookup requires explicit host kind registration; this increment does
not backfill old date entities or repair historical facts. Namespace assertions bind the exact
primary name at registration. Changed primary/canonical calendar names are rechecked by Core.

Assertions are idempotent by entity, content, authority and source. Repeating existing support leaves
the evidence revision unchanged, so it cannot invalidate a confirmed decision replay. New support
advances that revision. Conflicting kinds are rejected in the write transaction. Conflicting keys
are retained as contradictions for policy evaluation. Retirement and decision reversal belong to
the subsequent review/binding increment, which remains unactivated.

## Conformance

This increment adds backend contracts and isolated persistence coverage. It has no TCK bridge profile
and no measured model-accuracy claim. Default extraction does not resolve or call these services.
The extension is off by default; its APIs reject use while disabled before issuing queries.

## Parity delta

NET-only label `IdentityEvidenceAssertion`; NET-only relationship `HAS_IDENTITY_EVIDENCE`.
Superset properties: `identity_evidence_version`, `identity_calendar_key`, `identity_surfaces`, `assertion_kind`,
`namespace`, `authority`, `source_id`, `owner_scope`, `payload`, `lookup_key`, `surface`,
`subject_kind`, `calendar_key`. The shared names `id` and `created_at` retain their base meaning.

## Version 2: atomic decision storage under qualification

`0002_identity_decisions.cypher` owns unique decisions, observation keys, revisions, bindings and
evidence-scope locks. New labels: IdentityDecision, IdentityDecisionRevision, IdentityFactBinding,
IdentityEvidenceScopeLock. New relationships: HAS_IDENTITY_BINDING, DECIDED_BY, RESOLVES_TO,
HAS_IDENTITY_REVISION, POSSIBLE_SAME_AS. These are separate from legacy ABOUT and SAME_AS.

Owned properties: identity_observation_key (also on Entity), identity_record_json,
identity_target_snapshot, identity_revision, identity_lock_version, identity_decision_id,
identity_fact_role, identity_observed_surface, identity_source_ids. Nodes retain id, owner_scope and
created_at with their established meanings. These shapes are also the explicit parity delta.

Host evidence assertions and initial decisions serialize their owner/shared evidence scopes to
detect competing exact-key proofs at persistence. Original observations and stable stored fact-role
support are retained. A confirmed target is not upserted. Payloads freeze before awaits and are
bounded in UTF8. Rollback/replay/concurrency, consumer reads, review/revocation and erasure pass the
newer native checkpoints. See the implementation status for exact current evidence and model limits.

The atomic receipt stores the actual bounded candidate evidence and policy outcome observed inside
the write transaction. The supplied client receipt remains separate untrusted data. A replay also
refreshes the complete exact-key universe before appending support; an unchanged target alone is
not sufficient when a competing identity has appeared. Reserved-ID collisions fail explicitly.
These corrections reproduced real-store failures; their green qualification remains required.


Evidence-based ingestion wiring: identity runs by default where the store-aware writer runs on Neo4j, and
`services.Configure<IdentityResolutionOptions>(o => o.Enabled = true)` runs it everywhere; the schema extension is
added in both cases. With `Enabled = true`, pipeline construction rejects a backend without bounded candidates or
atomic scoped ingestion. Switched off (`false`), it resolves no identity backend and issues no identity query. In the enabled mode,
model/candidate/embedding work precedes the transaction; owner/shared identity locks precede
fact writes. Original subject/object words remain stored, confirmed targets are not upserted,
and decision-owned bindings use the repository-returned final Fact ID. A failure rolls back
the whole enabled ingestion; there is no best-effort replay. Same-surface ambiguous observations
remain separate and receive no guessed fact or relationship endpoint binding. Source context
and mentions are bounded (MaxContextUtf8Bytes, MaxMentionsPerIngestion). Review/revocation and
durable contextual persistence are qualified. Positive event expansion requires confirmed identity;
the current implementation status records both the physical positive case and the remote Pending limit.

The enabled ingestion owns its outer transaction boundary: starting it inside a caller-owned
write transaction is rejected before extraction, embedding or contextual model work. Idempotent
identity scope-lock rows are infrastructure and may remain after an unsuccessful attempt. New
facts, observations, decisions and fact-role support commit together. Optional writer-named
closings are a separate best-effort follow-up after that commit, like other post-write consequences:
model failure or cancellation can leave the new facts committed and the older facts still live.
A missing commit acknowledgement does not start that follow-up; retry uses stable source keys.
The initial composition and lock-acquisition correction have accepted unit/live checkpoints;
those historical results do not qualify later contextual/lifecycle work or the entire delivery.

## Version 3: native ownership and erasure

`0003_identity_owner_stamps.cypher` fills missing private `owner_id` stamps on
IdentityEvidenceAssertion, IdentityDecision, IdentityDecisionRevision, IdentityFactBinding and
IdentityEvidenceScopeLock. `owner_id` retains its existing base-schema meaning and is declared on
each added label. Shared records have no private stamp. The exact `owned:` scope prefix preserves
private IDs such as `*` and `**`; assertion IDs are unchanged by the upgrade.

All new records carry the stamp at creation, so the existing owner-erasure path removes receipts,
revisions, assertions and support as well as memories. Disabled mode adds no erasure query.
Apply the explicit extension upgrade before relying on erasure for older identity records. The
upgrade fills absent ownership; it does not reinterpret contradictory manually stamped records or
provide a concurrent-ingestion erasure barrier. These paths require their real-store acceptance.

## Module vocabulary boundary

The module SDK reserves this extension's five storage labels, six relationship types, ten index/
constraint names and the Entity properties `identity_evidence_version`, `identity_calendar_key`
and `identity_observation_key`, even while the extension is inactive. A module cannot redeclare
these owned shapes or write those identity properties. Other domain names under an `Identity`
prefix remain valid. The reservation catalog has no runtime Neo4j dependency; SDK conformance
tests compare it to the actual storage declarations and shipped migrations.


### Initial host assertions

Core can obtain explicit host keys/kind/name-namespace provenance independently of extracted
attributes. The new-observation indexing increment writes eligible assertions through the decision's
same Neo4j runner under the existing scope locks, together with the observation, receipt and facts.
It never upserts an existing confirmed target and replay does not re-register original assertions.
Incomplete calendar declarations remain in their receipt without an active calendar lookup key.
The initial increment passes the current 230-case real-store consumer checkpoint, including new-key
rediscovery, assertion rollback, replay and incomplete-calendar behavior. Subsequent contextual
confirmation and review/revoke checkpoints are described below and in the current implementation status.


### Optional contextual interpretation

Core invokes an explicitly registered IIdentityAdjudicator outside the write transaction for
eligible pending reference candidates. Calendar literals and deterministic vetoes never use it.
One call budget is shared by each ingestion's mentions; later/concurrent ingestions get independent
budgets. MaxAdjudicationsPerIngestion counts logical requests, not provider-internal retries.
The host controls SDK retry behavior. Requested output tokens and UTF8 context are bounded.

IdentityDecision.ContextualEvidence retains a typed verdict, offered candidate and exact citations.
Opaque caller EvidenceJson cannot authorize confirmation. Same/different require supporting
quotes; semantic model correctness is not proven by an exact quote. By default a same verdict
remains pending. AllowContextualConfirmation is an explicit per-type authority choice.

The persistence follow-up rechecks the complete source text and ownership, source invalidation,
candidate snapshots and fresh deterministic vetoes before admitting a contextual confirmation.
Only complete message fragments with their own origin ID can acquire contextual authority.
Generated/aggregated fragments remain conservative. A changed alternative or new exact candidate
invalidates the original comparison. Backend-generated candidate hashes in the stored receipt
support later freshness checks; supplied JSON is nested separately and cannot provide those hashes.
Confirmed replay rechecks the stored comparison and refuses to append support after relevant changes.

These source/candidate review corrections pass the current 249-case real-store consumer checkpoint. Existing
links are not automatically revoked when evidence later changes: scoped review/revocation and
its consumer checks remain a separate open phase. Idempotent persistence does not imply a retried
ingestion spends no further model calls, because planning runs before decision replay.


## Version 4: original relationship observations under implementation

The extension additionally declares IdentityRelationshipObservation, SOURCE_IDENTITY and
TARGET_IDENTITY. The original assertion has optional links to its source/target decisions;
RESOLVES_TO can also connect those decisions to their current permitted Entity targets.
No ordinary RELATED_TO edge is adopted or rewritten. The two new parity-delta property names
are identity_source_decision_id and identity_target_decision_id. The record also uses the owned
id, owner_id, owner_scope, identity_record_json, identity_source_ids, identity_lock_version,
created_at and valid_until properties. Migration 0004_identity_relationship_observations.cypher
owns identity_relationship_observation_id and identity_relationship_observation_owner.

IIdentityDecisionRepository has default-safe SupportsRelationshipIngestion and original-record
save/read methods. Existing backends compile and explicitly reject this unsupported capability.
Payloads freeze bounded JSON without arbitrary attribute getters, retain original names/provenance
and use a fingerprint independent of confidence, time and endpoint interpretations. Value-type
arrays use the same finite-value, rank and collection bounds as other allowed JSON collections.
The current 22 focused payload controls pass after reproducing the primitive-array rejection.

The isolated Neo4j storage passes a 57-case decision checkpoint including seven new relationship
storage/role/rollback/isolation/bound cases. Subsequent pipeline, scoped readers, reviewed owner erasure and safe format refusal pass the newer
312-case native and1,439-case SDK checkpoints. Full portability remains separate. The new schema vocabulary is reserved from module declarations even while off.
These changes do not close the relationship/revocation phase or supersede the earlier separately
accepted contextual snapshot. Ambiguous relations must stay inspectable without guessed identity.


Projection-readable mirrors on IdentityRelationshipObservation use the existing base property
names relation_type, confidence, description and attributes. They are declared by this extension
for its record label; no base shape is repurposed. The original JSON remains independently retained.


The version-4 migration also owns identity_relationship_legacy_id, an additive RELATED_TO.id
index for collision checks. Original-record writes reject an already used ordinary relationship
ID. A later out-of-band collision makes single-record projection reads fail explicitly; ending
an observed record never ends a colliding ordinary edge. These checks do not repair arbitrary
external writes or turn the separate storage shapes into one global database uniqueness constraint.


The original-claim ingestion and logical reader now have a 108-case real-Neo4j checkpoint and
581 focused passes per supported runtime after query/collision/retired-target review corrections.
Forgotten or merged-away Entity anchors cannot gain new identity support or remain in the active
projection. Original claim inspection remains available. This is bounded scoped acceptance;
broader module/full-root/current-consumer qualification remains open at that historical source cut. See the newer scope below: full identity portability is separate.


### Explicit review revisions (under qualification)

`IIdentityDecisionRepository.ReviewAsync` now uses the existing extension-owned
`IdentityDecisionRevision`, `HAS_IDENTITY_REVISION`, `IdentityFactBinding`, `DECIDED_BY`
and `RESOLVES_TO` shapes. This increment adds no schema label, edge type or property.
The current decision JSON carries a backend-generated `LatestReview` receipt. The original
observation is unchanged in each immutable revision. Caller-supplied initial review receipts
are rejected; arbitrary JSON is not review authority.

Confirm/reject/revoke use the exact owner scope and an expected revision. A stable operation
key plus a backend-computed request hash separates idempotent retry from a changed request.
The transaction revalidates a selected target and changes only that decision's owned fact
bindings and current endpoint pointer. Logical relationship projection follows its two
decision pointers; the raw relationship assertion stays separate. Review does not physically
merge Entity nodes. A confirmed observation's former provisional Entity is excluded from
identity candidate lookup while its decision points elsewhere, avoiding duplicate authority.
Revocation can return the decision pointer to that original Entity.

The first review backend passes129 real decision/ingestion cases: review/revoke/history,
rejection surviving replay, later operation retry, stale/foreign refusal, concurrency, rollback,
restart, subsequent support and domain-veto combinations. Both later stale-alternative defects now pass with the correction. Final core acceptance remains open; full identity portability was subsequently separated by the owner. Existing contextual links are not automatically
revoked when later evidence changes; the host must explicitly review that interpretation.

#### Refusing a review below the decision's authority (opt-in)

With `IdentityProofOptions.Enabled`, each decision and each review revision records the authority rank of its decider: host key 6,
user 5 (the owner as the review's actor), reviewer 4 (any other actor the host authorized), proved rule 3, model 2 (an actor
starting `system:`, such as the held-record pass), presumed rule 1. With `IdentityProofOptions.RefuseLowerRank` also on, a review
whose actor ranks below the decision's current rank changes nothing: no revision is written, and the result carries
`RefusedCode = "authority_rank"` with the unchanged decision. Equal or higher rank may change it; the newer review then wins and the
older stays in the history. The check is read in the review's own transaction, after the version check.

#### Reopening the closes a review moves (opt-in)

A review sent with `IdentityReviewRequest.ReopenRelyingCloses` also undoes the closes that relied on the link it moves, in its own
transaction, after the revision is committed. A premise (`ClosurePremise`, written by `ExtractionOptions.ClosurePremises`) moves when
it is `standing` and `reopenable`, it `RELIED_ON` the reviewed decision, its closed fact was live before the close
(`prior_invalidated_at` is null), and the decision's `ConfirmedEntityId` at the revision the edge names (`identity_revision`, read
from that revision's stored record) differs from the one the new revision gives it, or the new revision gives none (a revoke). When
the decision holds no revision of that number, its target before the review stands in. The reopen removes the close's own
`SUPERSEDED_BY` edge, restores `invalidated_at`, `invalidated_reason`, `period_key`, `valid_until`, `valid_until_recorded_at` and
`confidence` from the premise's `prior_*` values, and sets `state = reopened`, `reopened_at` (the review's time), `reopened_by`
(the actor) and `reopened_operation_id`. The closing fact is not touched. Two cases leave the closed fact closed and say why in
`reopened_note`: `restated` when another fact of the owner holds the same value in the period it would go back to (it was said
again), and `closed_again` when another close still stands on the fact. An idempotent retry (`AlreadyApplied`) reopens nothing, and
the switch is part of the retry fingerprint only when it is true. A shared-scope review reopens nothing: premises are owned. Aggregates
the close invalidated are recomputed by the next accountant pass, not by the reopen. Core's held-record pass sets the switch from
`ExtractionOptions.ReopenClosesOnReview` (needs `ClosurePremises`). Off, a review adds no query. The extension declares the two new
premise properties `reopened_operation_id` and `reopened_note`; no migration.


#### Identity questions and the owner's answers (opt-in)

`services.AddIdentityQuestions()` (namespace `AgentMemory.Neo4j.Services`) registers `IIdentityQuestions`; nothing else registers it,
and without it nothing here is read or written. It needs this extension and identity running; otherwise it lists nothing and refuses
every answer with `not_supported`. No model is called.

`ListOpenAsync(ownerId, limit)` returns the owner's open questions about people. Two sources feed them: held mentions (unresolved
mention records of a person, or of no type, with at least one candidate, no decision made for them yet and no answer noted) and
pending decisions whose observation is a person. One question groups those that share the canonical said form, the candidate set and
the session of their first source message; its `QuestionId` is a hash of the owner, that form, the sorted candidate ids and the
session. Candidates are read when the questions are listed: the record's or decision's own candidates that are still live people of
the owner, and every live person of the owner whose name, canonical name, alias or identity surface has the said form. Merged and
closed entities, and the observations of decisions still pending or confirmed elsewhere, are left out. So a person an earlier answer
created is offered to a later question, and a new candidate gives the question a new id. Questions are ranked by `FactsAffected`
(the facts an answer would bind), then by `LastMentionedAtUtc`.

`AnswerAsync(answer, ownerId)` records the answer as the owner's own review, so it carries the user's authority rank (5); with
`IdentityProofOptions.RefuseLowerRank` a library pass (rank 2) cannot undo it. The answer's `Actor` must be the owner, else
`actor_not_owner` and nothing changes. The question is read again first: when its id no longer matches (a candidate appeared or
went), the whole answer is refused with `question_changed`, and the host lists the questions again. `SamePerson` names one of the
question's candidates (else `not_a_candidate`): each held mention gets the decision the held-record pass would make for it (that
person as its one pending candidate, the mention's facts as its bindings), confirmed by the owner; each pending decision is
confirmed by the owner. `SomeoneElse`: the first mention gets that decision with every candidate pending and the owner rejects
each, so it becomes a person of its own with its facts bound (a pending decision has each candidate rejected the same way); the
question's other mentions are then linked to that person, so one answer makes one person. Each answered mention is noted on its
record (`identity_answer` is `user_linked` or `user_someone_else`, `identity_answer_by` is `user`) and is not asked again; the
held-record pass skips it, as its decision exists. Each review's operation key comes from the answer's `OperationId` and the
decision, so a retried answer applies nothing and reports `AlreadyApplied`; a retry of a question made only of pending decisions,
once all were answered, finds the question gone and returns `question_changed`, again applying nothing. A review the store refuses
(such as `authority_rank`) withdraws the decision the answer made for that mention. The result counts the parts applied, already
applied and refused (with their codes), the facts bound and, when `ExtractionOptions.ReopenClosesOnReview` is on (the answer's
reviews then ask for it), `ClosesReopened`, which `IdentityReviewResult.ClosesReopened` now reports for any review.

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
details. See [current evidence and limits](../evidence-based-identity-implementation.md).

### Recall for people

People are the entities typed `PERSON`, `Person` or `person` (the spellings the people read seeks through its index).
`RecallOptions.PersonDetails` (off unless `true`: a person named only inside facts gets no identity decision of
their own yet, so a namesake can hide there; see People named only in facts) adds the facts about a confirmed person the
question names, in two reads at most (PEOPLE-READ-FEWER). The first reads every live PERSON entity of the owner with
the names it is known by (its name, its aliases and the names facts bound to it used, found from the owner's people and
never by reading every binding in the store; up to 32 per person, spellings that differ only in case counted once), at
most 1,000 people, each scope read through its owner index, with no decision checks. The people are counted to the
bound first: an owner with 1,000 people or more names nobody, so that read returns nobody and recall reads nothing
more. When the question could name nobody, recall reads nothing more either. Otherwise the candidates (each person who
alone holds a name the question says, in its order, at most 16) go to the second read, which decides who of them is
confirmed (facts are bound to it through a decided identity) and reads the facts of the first 3 confirmed.
A person with more names than that may carry any name, so recall then names nobody. A name inside a longer name the
question says ("Ana" in "Ana García") is part of that name; a known name joined by a space (or an apostrophe or hyphen)
to another capitalised word that is not a title ("Ana Torres" when only Ana is known) is part of a longer name the store
does not know, so it names nobody ("Dr Ana" still names Ana), and so does a capitalised word that opens the sentence
right before it ("Ana García called." when only García is known), unless that word is one a question or request opens
with ("Did García call?", "Call García"); a name of several words matches only words joined by spaces in one sentence
("Mary, Ann" are Mary and Ann, never Mary Ann); and a single-word name that is also an everyday word
("Will", "May", "Rosa") counts only written as a name: capitalised and not starting a sentence.
A name appears in the question as whole words, case and accents aside; a name two people share names neither, a
one-letter name or a pronoun names nobody, and at most 3 people are taken in the order the question names them. Only a
confirmed person is expanded, but every person's name counts: an open proposal's observation (a decision that still has
`POSSIBLE_SAME_AS` candidates), a person with no bound facts and a person written outside identity all make a namesake
ambiguous. The observation of a decision confirmed as another person is that person, not a second one. With 1,000
people or more a namesake may lie past the bound, so nobody is expanded. Expanded people's live facts
come through decision-owned fact bindings, newest first and taken in turn from each person, at most
`MaxPersonDetailFacts` (8; 0..64), excluding facts already in the context. Recall then hands over to current values
again, every time, with the dated sections' facts as competitors, so a value a begun plan replaced does not come back
with the details, and facts said about a named person under any of their spellings ("Ana", "Ana García") compete as
one subject; a spelling another person also has ("Ana" for Ana López too) stays its own subject. Since 2.3.1 an
index on (owner, type) reaches the owner's people directly, at most 1,000 of them (with that many nobody is named), and
an owned person keeps the names its bound facts used (`identity_surfaces`: binding adds the name it saw, a person with
none kept starts from all of its bindings), so its names are read without walking its bindings (they are walked only
to find whether a decision confirmed the person). A shared person's bound names, and those of
an owned person whose names were never kept (bound before 2.3.1, not bound since), are read through its bindings, per
owner, so that read grows with the bindings to that person; a shared node never holds an owner's spelling. The facts carry no
invented similarity score and share the context budget and the latency allowance. Choosing between two people with the
same name from the question's context, and questions that name nobody ("what does she like?"), are out of scope.

For a repeated triple, a binding records the source IDs shared by its decision and the
fact when the binding was created. Its original sources stay fixed through review.
Person, event, period and candidate reads require all of those IDs to remain on the
fact, with at least one ID. Older bindings may list more than the original overlap.
If the current sources cover only part of that list, the reader abstains. A parallel
`ABOUT` edge to the same holder cannot restore a stale binding. An imported binding
that claims a source outside its decision is dropped and counted. A valid historical
binding can still be imported and reviewed after the fact's sources have changed.

On a revocation or a changed confirmation, the review transaction updates `identity_surfaces` on
the former owned target after moving the decision's bindings. It preserves any affected spelling
that still has an owned binding or another current confirmation, including a confirmation without
a bound fact. If a merge copied the spelling, the check follows same-owner predecessors to
the survivor. Review history remains intact. This is a forward correction on review. Existing
stores receive no automatic backfill for reviews already committed.

### Identity portability boundary

With `identity-evidence` enabled, export writes format `agentmemory-export/2`: the memories as in format 1, plus
`IdentityState`, the owner's identity records as stored (decisions with their evidence and quotes, review revisions,
fact bindings, host assertions and relationship observations), the links between them and to the exported entities and
facts, the entities' identity properties, each value with its type, and the merged-away or forgotten entities the
identity records still point at (`RetiredEntities`, with how each was retired), so those links come back to a retired
copy. Messages stay out: decisions keep their quotes.

Import into a store with identity storage brings the owner back whole, and the copy behaves as the original:

- **Every import is its own copy.** Each observation gets a key new to this owner and this import (the same shape, so
  its decision and entity ids follow it as the ingestion makes them, including the entity id a confirmed decision
  reserves before a revocation creates it), and every other record a new id. Importing the same file into the same
  owner twice gives two copies of its entities and identity records; facts the owner already holds, and their history,
  are not written again. A restore into the owner the file came from is no exception, and that is a limit:
  replay needs a decision's original key, so a restored message ingested again makes a second decision rather than
  replaying the first.
- **Every reference is rewritten**, inside stored JSON too, including JSON stored inside it (a decision's receipt) and ids
  used as property names: record, entity and fact ids, observation keys and the owner's scope; the owner itself only
  where a property names the owner. A value is a reference only under a property whose name says so (`id`, `ids`,
  `key`, `keys`, `scope`, or ending `Id`, `_id`, `Ids`, `_ids`, `Key`, `_key`, `Keys`, `_keys`, `Scope`, `_scope`):
  a name, a quote or an attribute that happens to equal an id stays as written, and a host assertion's payload and
  lookup key are never rewritten. JSON kept as a string is read only in a record and a decision's receipt (so a quote
  that looks like JSON is still the exact words it quotes), and an observation's attributes, a verified key's values,
  quotes and source text are never rewritten.
- **Source messages become the copy's own.** Each source message id that is not a message of the importing owner in
  this store is replaced by an `imported-message-` marker of the importing owner, in every format and in the facts,
  entities, decisions, bindings and relationship observations alike (a restore into the same owner keeps its own ids), so they still agree with one
  another and the original owner's messages, which may be in the same store, are never the copy's review roots. An
  imported open proposal can be reviewed (confirmed, rejected, revoked) as in the source.
- **Fingerprints follow the target.** A confirmed decision whose target still matched its fingerprint at export
  (`CurrentConfirmations`) gets the fingerprint of its imported target, and a contextual confirmation its imported
  candidates' fingerprints. Any other keeps a fingerprint no target matches, so it needs re-evaluation, as in the source.
  An open proposal whose candidates the destination does not hold (shared entities it lacks) cannot be proposed there:
  those candidates are dropped, and a proposal left with none is New, as identity decides when no candidate exists,
  with the diagnostic `identity_import_candidates_not_in_store`. A confirmation whose target the destination does not
  hold comes back as a revocation leaves it: New, its observation made as its own entity, the decision and its bindings
  resolved to it, with the diagnostic `identity_import_target_not_in_store` (`identity:confirmations-without-target`). A target or
  candidate the import does not bring (a shared entity) is this store's own: a confirmation stays current only if its
  fingerprint here equals the exported one, as it always does in the same database; otherwise it keeps the exported
  fingerprints and needs re-evaluation. For the entities it does bring, the file's list of current confirmations is
  taken as it is, so a crafted list can only mark the importing owner's own decisions current.
  A decision confirmed from context alone still cannot be replayed after a move, because its source messages stay
  behind.
- **Evidence and vectors are the destination's.** An evidence assertion keeps the id asserting derives from its content
  (entity, kind, namespace, authority, source and payload), so asserting the same key or alias again after the import is
  the same record and does not move the entity's evidence version. A current decision's observation is embedded again
  with the destination's model, and its revisions carry no vector, so a later revocation never writes another model's.
- **The file is not trusted.** Every identity record belongs to the importing owner whatever the file says, and carries
  only the properties the schema declares for it (others are dropped and counted, `identity:properties-dropped`);
  entities take only the three identity properties; identity links carry no properties, and an evidence assertion
  attaches only to the owner's own entity. An entity the file names but the import does not create is linked to only
  when it is a shared entity in this store: one that belongs to an owner is left out exactly as a missing one is
  (`skipped:*` counts), so an import never tells whether another owner holds an id. An entity a current decision's record names without a link (its confirmed target, its
  candidates, its observation) is checked the same way; the export carries any retired one. A fact or identity record a
  link names must be in the file, the file must name its owner, and a malformed value is refused before anything is
  written (`ArgumentException`), as is a file that carries a record twice, a record that is not one of the five identity records, a record
  key that is also a memory's id, or a decision without its own observation key and stored record. A fact binding
  must tie a fact said about the binding's observed name (its subject or object, by role) to a decision whose sources
  it shares, and two that come to one id (one decision, one fact, one role) are one binding; one that does not fit, or
  repeats another, is left out with its links (`identity:bindings-dropped`). Message markers are
  predictable, so an import whose markers already name a message in this store is refused, and the store refuses to
  write a message with an `imported-message-` id, so none can be planted at one later. An imported binding is checked as
  far as the file allows (its sources against its decision's, its name against its fact's subject or object); that the
  fact itself was said in one of the decision's messages is not checked, because a fact keeps only the latest message it
  was said in, so a crafted file can bind the importing owner's own facts to its own decisions, never another owner's.
  An evidence assertion's source id is the host's reference: it is rewritten only when it names a message the file's
  memories cite, and nothing reads it as a message. A record near its size limit can grow past it when its message ids
  become markers; such an import is refused and what it wrote is removed. Retired entities are retired again as soon as they are written, so a failure later never leaves them live.
  Into a store without identity storage, the result says the identity state stayed out (`identity:state-not-imported`). The same check applies to format 1:
  2.2.0 made a relationship or ABOUT link to whatever id a file named, creating a bare node if none existed.

#### The rules a copy keeps

Identity checks these on every operation; an import must leave a copy that passes each check exactly where the source
does. `IdentityIngestionIntegrationTests.An_imported_store_answers_every_identity_operation_as_its_source_does` runs the
operations on a source owner and on its copy in one store and requires the same answers.

| Rule identity relies on | Where it is checked | How a copy keeps it |
|---|---|---|
| Every identity record, and every entity or fact it links to, is the owner's or shared | scope locks, every query's owner filter | records forced to the importing owner; link ends checked before any write and in each link query |
| A decision's id and its observation entity's id follow its observation key, unique per owner scope | `identity_decision_observation` constraint, replay | a new key per owner and import; both ids derived from it, a reserved (not yet created) observation id included |
| A decision's source messages belong to no other owner's conversation | `ValidateRoots` (save, review, relationships) | an id stays only when it is the importing owner's own message here; any other becomes its marker, in every format |
| A decision record names its own id, key, observer and observation | review, replay, revocation | forced to the copy's, whatever the file says |
| A binding's fact was said in one of its decision's source messages, about the decision's surface | `Bind` (save, review rewiring) | facts and decisions get the same markers; an existing binding of the fact to the decision carries its provenance |
| A binding's id follows its decision, fact and role | `BindingId` | derived again from the imported decision and fact |
| A confirmation's target, and a contextual one's candidates, still match their fingerprints | replay, relationship support | recomputed for the imported target when it matched at export; otherwise left stale, as in the source |
| An evidence assertion's id follows its entity and content | `Assert` (idempotent), evidence version | derived again from the imported entity and content |
| An entity holds at most 64 evidence assertions for its evidence to count as complete | `Hydrate` | assertions are not duplicated (rule above) |
| An observation's vector comes from this store's embedding model | revocation (`MaterializeObservation`) | current decisions embedded again; revisions carry none |
| A pending decision is exactly one with `POSSIBLE_SAME_AS` links to live, in-scope candidates | review queue, recall | links copied to the copies of their candidates, retired ones included; a candidate the store does not hold is dropped, and a proposal left with none is New |
| A replaced value is a closed period (its period key is its own id), so the same value said again is a new fact | fact write (merges on the open period only) | each supersession loser in the file is closed out of the open period |
| A confirmed decision and its bindings resolve to a live target the owner may use | review (revoke, confirm another) | a target the store does not hold leaves the decision New on its own observation, as revocation does |
| One binding per decision, fact and role | `identity_binding_id` constraint | a second record with the same derived id is left out |
| An entity is linked to the messages it was extracted from | candidate nomination by context | the entity write links an imported entity to its sources that are messages here (the owner's own); a marker names none |
| A relationship or ABOUT link joins entities only | relationship and fact writes | an end that is not an imported entity or a shared one here (a fact's id included) leaves the link out |
| A binding's role is Subject or Object | review rewiring | any other role leaves the binding out |
| An owned person keeps the names its bound facts used (`identity_surfaces`) | recall for people | exported with the person and joined with the names the imported bindings saw, so a copy is as cautious as its source |
| Re-ingesting a message replays its decision instead of deciding again | replay (`identity_decision_observation`) | not kept across an import: every copy gets new keys, so a message ingested again after a restore makes a second decision (a documented limit) |
| Recall follows only decided bindings, and hands over to current values after adding details | recall | unchanged by import |

Two kinds of id are new in a copy on purpose. A review revision's id
follows its owner and operation id, and a relationship observation's id follows its owner and source messages; no
operation in the copy derives either again, so each gets a fresh id. A review operation applied before the import is therefore history in the copy: sending it again
there is refused as stale, not reported as already applied. A decision confirmed from context alone keeps its
confirmation but cannot be replayed after a move, because its source messages stay behind.

A format-1 export of an identity store (2.2.0), or a format-2 export imported into a store without identity storage,
comes back as the current state: each mention's entity is folded into its confirmed identity, which keeps the mention's
name as an alias, and an open proposal's two entities come back apart. An identity the file does not carry is folded
into only when it is a shared entity here; one merged away since the export, or missing, leaves the mention as its own
entity. Either way imported entities are never joined
to what the destination already holds, so an import cannot merge two different things. Import while the owner is not
being written. A fact the owner already holds with the same subject, predicate and object in its open period, live or
retracted, is left as it is (a closed fact in the file is history: when it leads to a fact the owner holds, or the
owner holds its value in the open period, it is left out, `facts:history-left-out`, with its bindings),
links included (`facts:already-held`). A replaced fact (a supersession's loser) comes back as a closed period, as in the
source, so the same value said again later is its own fact. An import that fails part-way removes what it created
(its entities, facts, preferences, relationships and identity records, with their links) before the failure is
reported; a fact it merged into one the owner already had is not undone. With the extension disabled the format and its queries are unchanged, and an
identity store whose owner has no identity records still exports format 1. Owner erasure remains supported.

### People named only in facts (known limit)

A writer may name a person only inside a fact or a connection ("Alex Kim | will test | the invoice export") without an
entity of their own. Identity decides the entities a writer extracts, so such a person gets no decision: their facts are
bound to nobody, and a namesake can look unique to recall for people, which could then add the wrong person's facts.
This is why `RecallOptions.PersonDetails` is opt-in. Giving such a mention a decision of its own was built for 2.3.1
and taken out before release: an exact name with no other evidence only reaches review, so each routine mention of a
known person would have left a second live person with the same name, and the lookup cost a scan per name on every
write. Closing it needs evidence, and so model calls, on routine writes (ILC-35).

### Connections that hold a statement (2.3.1)

A connection joins entities. When a writer packs more than a name into a connection's end ("Martín -[asked user to
mentor]-> Valentina on system design."), the statement is kept as a fact, and when the end starts with a known name (a
stored entity shown to the writer, or one its reply declares) followed by a connector (on, about, with, at, in, during,
regarding, before, after, until, by, to, into, over, through, since, as) and more words, the connection goes to that
entity too. Any other words after a known name keep the end apart from it: "Simone Gagné" stays its own name when
"Simone" is stored, and "Tesla stock" or "Ana from accounting" is kept as a fact only. A title that starts with a known
name and a connector joins that name too ("Alice in Wonderland" when a person called Alice is stored); its fact keeps
the title. An end of several words holding a statement word after its first word (all lowercase, no apostrophe or
hyphen, neither a name particle such as de, della, des, am, af, i, of, the, for, a, nor a connector) reads as a
statement and is kept as a fact only, so "Jeanne d'Arc", "Frankfurt am Main" and "Alice in Wonderland" stay names, and
an entity with a lowercase name of several words ("machine learning") is kept as a fact unless it is shown to the
writer (as an entity, or as an end of a shown connection) or declared in its reply. An end that reads as a name but starts with no known one ("Valentina in March", with
no Valentina known) stays a name, as in 2.3.0. A connection kept beside its statement fact is a pair (the statement
fact is the one shown with the same relation, its ends, or its ends and a connector). A reply that names either half
of a pair as replaced ends both, in any form (a fact, or a connection kept as a fact), unless the new statement still
states the connection ("Martín | asked user to mentor | Valentina on databases" keeps the connection to Valentina):
then the connection stays and only the statement fact is replaced. A new connection replacing the old one ends the old
one and the statement fact beside it. A half with no pair shown is replaced alone. Like every named closing, each is
closed only when the update judge confirms it. A known name matches
with or without its trailing punctuation ("Acme Inc."); any other name is kept as written. An end with no words (only
punctuation, no letter or digit) is dropped and recorded like any dropped operation, never sent back for a correction.
A connection between names that replaces one written beside a statement fact replaces that fact too, with a fact of
the new connection ("Martín | asked user to mentor | Lucía"). Entities 2.3.0 made from a statement end ("Valentina on
system design.") stay as they are; a writer that repeats that exact end still links to them.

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

### Version 6: unresolved-mention records (R9-RECORD, opt-in)

`LlmExtractionOptions.MemoryWriterUnresolvedMentions` (default false; event-identity mode, identity on, owned writes)
keeps a record of each mention no kept identity path confirms: an implied reference identity refused, or a name of the
last message the writer listed (its capitalised runs and the shown stored names it says whole) that no decision of the
turn covers. The extension declares the label `UnresolvedMention` and the link `HAS_UNRESOLVED_MENTION`
(`(:Fact)-[:HAS_UNRESOLVED_MENTION]->(:UnresolvedMention)`, from each fact of the same turn whose subject or object is the
said words). Record properties: `id` (`unresolved-mention-` and the SHA-256 of the owner, the message and the canonical
words, so a retried turn writes the same node), `owner_id`, `owner_scope`, `said` (at most 120 characters),
`said_canonical`, `said_type`, `quote_start`, `quote_end`, `said_at`, `created_at`, `identity_source_ids` (the message),
`identity_candidate_ids` (at most five live entities of the owner the words fit, best first), `identity_pointer_id` (the
entity a refused reference pointed at), `origin` (`refused`, `scan` or `listed`) and `refusal_code`. A record is no
entity: it has no name, vector or decision, name lookups and candidate reads never see it, and it never creates or
changes an entity, a decision, a binding or an alias. No model is called.

Two full names may share a word and still be separate occurrences. To retain the second for
review, each name must have a distinct proper word, the decided name must occur in the message,
and none of its occurrences may overlap the proposed span. Existing pointer, exact name, alias
and short-form coverage checks still apply. The normal live-candidate and scope checks follow.

Migration `0006_unresolved_mentions.cypher` owns the `unresolved_mention_id` unique constraint and the
`unresolved_mention_owner` index on `(owner_scope, said_canonical)`; it backfills nothing. The fitting read is
`EntityQueries.FindFitting` (the pointer, the exact name, an alias or seen name, a shared name word, a person's name the
words start), ordered by tier and then content, the id deciding only between entities of identical content. Records go
with the owner's export and import (each gets a new id; a candidate or pointer that is neither imported nor shared here is
left off), are removed by the owner erase (they carry `owner_id`) and by deleting the message they were said in, and their
names are reserved from module declarations. Parity delta: NET-only label `UnresolvedMention`, NET-only relationship
`HAS_UNRESOLVED_MENTION`, superset properties `said`, `said_canonical`, `said_type`, `quote_start`, `quote_end`,
`said_at`, `identity_candidate_ids`, `identity_pointer_id`, `origin`, `refusal_code`.

### Competing role claims in version 7

Migration `0007_competing_role_claims.cypher` adds the composite indexes `identity_role_claim_fact`
on `(owner_id, identity_role_fact_id)` and `identity_role_claim_root` on `(owner_id, identity_role_root_id)`,
and the parity delta adds those two properties. The migration stays, as every applied migration does, but
nothing writes competing role claims any more: the sentence-shape rules that produced them were removed
before release. Owner import refuses an export that carries competing-role records or marks.

### Repeated role receipt lookup in version 8

Migration `0008_repeated_role_receipts.cypher` adds the `identity_repeated_role_root` index on
`(owner_id, identity_reassertion_root_id)`. The migration stays; the repeated-role receipts it indexed are
no longer written or read, since the rules that recorded them were removed before release.

### Version 9: the proof schema (B-SCHEMA-1, opt-in)

Migration `0009_proof_classes.cypher` adds constraints and indexes on new labels and new properties only. It changes no existing
node, edge or property and runs no backfill. Nothing writes these labels or properties until its switch is on, so a store written
with every identity switch off holds none of them (an integration test compares the whole export of such a store).

| Object | On |
|---|---|
| Constraint `identity_mention_id` | `IdentityMention(id)` unique |
| Indexes `identity_mention_said`, `identity_mention_message`, `identity_mention_session` | `IdentityMention(owner_scope, said_canonical)`, `(owner_scope, message_id)`, `(owner_scope, session_id)` |
| Constraint `identity_hypothesis_id` and index `identity_hypothesis_decision` | `IdentityHypothesis(id)` unique; `(owner_scope, decision_id)` |
| Constraint `identity_descriptor_id` and index `identity_descriptor_entity` | `IdentityDescriptor(id)` unique; `(owner_scope, entity_id)` |
| Constraint `closure_premise_id` and index `closure_premise_closed` | `ClosurePremise(id)` unique; `(owner_scope, closed_fact_id)` |
| Index `identity_decision_said` | `IdentityDecision(owner_scope, said_canonical)` |

New labels, each stamped with `owner_scope` and `owner_id` like the decision (so the owner erase, export and import carry them):

- `IdentityMention`: where a person is named in a message, as said. Properties `message_id`, `session_id`, `said`, `said_canonical`,
  `said_form`, `quote_start`, `quote_end`, `said_located`, `written`, `written_differs`, `speaker_role`, `descriptor`,
  `descriptor_kind`, `descriptor_start`, `descriptor_end`, `descriptor_message_id`, `said_at`, `created_at`. Its id is a hash of the
  scope, the message, the quote span and the said form. Links: `MENTION_IN` (to the message), `MENTION_DECIDED_BY` (to the decision),
  `HELD_AS` (to the held record) and `SAID_END` (from each fact whose subject or object end it is, with the `role`).
- `IdentityHypothesis`: one per candidate considered in one decision revision, plus one for "a new person". Properties `decision_id`,
  `identity_revision`, `kind`, `candidate_entity_id`, `rank`, `score`, `estimate`, `chosen`, `eligible`, `ineligible_reason`, the evidence
  features `f_name_form`, `f_name_holders`, `f_writer_offered`, `f_turn_gap`, `f_in_session`, `f_sessions_since`, `f_descriptor`,
  `f_descriptor_sim`, `f_co_mentions`, `f_fact_fit`, `f_relation_cue`, `f_keys`, `f_fuzzy`, `f_semantic`, `f_model_pick`, and `created_at`.
  Links: `HAS_HYPOTHESIS` (from the decision revision) and `HYPOTHESIS_OF` (to the identity).
- `IdentityDescriptor`: the describing words kept per identity. Properties `entity_id`, `text`, `canonical`, `kind`, `embedding`,
  `support_class`, `count`, `first_said_at`, `last_said_at`. The migration creates its constraint and index; nothing writes it yet.
- `ClosurePremise`: what a close relied on, with what it overwrote. Properties `closed_fact_id`, `closing_fact_id`, `kind`, `state`,
  `source`, `closed_decision_id`, `closed_decision_revision`, `closing_decision_id`, `closing_decision_revision`, `closed_class`,
  `closing_class`, `same_identity`, `judge_confidence`, `prior_valid_until`, `prior_valid_until_precision`,
  `prior_valid_until_recorded_at`, `prior_invalidated_reason`, `prior_period_key`, `prior_invalidated_at`, `prior_confidence`, `created_at`,
  `reopened_at`, `reopened_by`, and, written only by a review that reopens the close, `reopened_operation_id` and
  `reopened_note`. Written by `ExtractionOptions.ClosurePremises`, in the same unit as each close. Links:
  `CLOSED_ON` (from the closed fact), `CLOSED_BY` (to the closing fact) and `RELIED_ON` (to the decision each side relied on, with
  `side` and `identity_revision`). Its `kind` is `hard`, `reopenable`, or, with `ExtractionOptions.ClassAwareClose`, `held`: a close
  that was not applied because its premise was not `hard`, so the closed fact is still live. With
  `ExtractionOptions.ClassAwareCloseAcrossIdentitiesOnly` as well, only a premise whose two facts sit on different identities is
  `held`; a `reopenable` premise within one identity is applied and keeps its kind.
- `POSSIBLY_REPLACED_BY`: with `ExtractionOptions.ClassAwareClose`, a held close, from the fact that stays live to the fact that would
  have closed it, written with the `held` premise in the same transaction and only between two facts of the owner. Properties
  `source`, `created_at`, `closed_class`, `closing_class` and `same_identity`. Nothing reads it yet. Deleting or hard-pruning either
  fact removes it; a later close of the held fact keeps it as history.

`IdentityDecision` and `IdentityDecisionRevision` gain the properties `proof_class`, `outcome`, `proof_basis`, `decider_kind`,
`decider_name`, `authority_rank`, `chosen_entity_id`, `chosen_score`, `estimate`, `margin`, `score_profile`, `widened_to`,
`would_change`, `candidates_truncated`, `said_canonical` and `decided_at`; the revision also `trigger` and `trigger_ref`. A
decision with no `proof_class` is an old one: a reader derives its class and never writes it. No new edge reuses a type that an
existing query reads (`POSSIBLE_SAME_AS` stays as it was).

Owner export carries the new nodes and every new link except `MENTION_IN`; import gives them ids derived again from the imported ids
and links a mention to its message again where the message is the importing owner's. Owner erase removes them by owner; deleting a
message removes the mentions said in it.

Parity delta: NET-only labels `IdentityMention`, `IdentityHypothesis`, `IdentityDescriptor`, `ClosurePremise`; NET-only relationship
types `MENTION_IN`, `MENTION_DECIDED_BY`, `HELD_AS`, `SAID_END`, `HAS_HYPOTHESIS`, `HYPOTHESIS_OF`, `CLOSED_ON`, `CLOSED_BY`,
`RELIED_ON`, `POSSIBLY_REPLACED_BY`; and the superset properties named above.

### Name filings (AREAS-P1-FILE, opt-in, no migration)

`IdentityResolutionOptions.FileFactsByNameWord` (default false) files each fact of a turn under the turn's identity
decision whose name it says: a word of three letters or more of the decision's name, without a possessive's owner or the
place it is in, that the fact holds and no other identity decided in the turn holds. The extension declares the property
`identity_name_filings` on `Fact`: the ids of the decisions the fact is filed under, each once, written in the turn's
identity transaction after its bindings and only on the owner's facts. Filings are kept apart from the bindings: no
decision, binding, entity, alias or relationship changes, and nothing recall, the writer or the reader reads returns them.
A filing names a decision, so the identity is whatever that decision resolves to after reviews. It needs no index, so no
migration and no version change. It is removed with its fact and left pointing at nothing when its decision is erased
(readers skip it). The owner export does not carry it yet: export and import rebuild facts from their records, so an
imported copy starts without filings. Parity delta: superset property
`identity_name_filings`.
