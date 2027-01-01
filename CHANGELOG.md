# Changelog

All notable changes to this project will be documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

- **Identity questions, answered by the owner (opt-in).** `services.AddIdentityQuestions()` registers `IIdentityQuestions`, and
  nothing else does. `ListOpenAsync` lists the owner's open questions about people ("is this Anna the Anna you told me about?"):
  held person mentions with at least one candidate and no decision or answer yet, and pending person decisions, grouped by canonical
  said form, candidate set and session, with a stable `QuestionId` over those and the owner. Candidates are read at list time: the
  mention's own live candidates plus every live person of the owner who goes by the said form, so a person an earlier answer made
  is offered to later questions. Ranked by the facts an answer would bind, then the latest mention. `AnswerAsync` records the
  answer as the owner's review (the user's authority rank, 5): the actor must be the owner (`actor_not_owner`), and a question whose
  candidates changed since it was listed is refused whole (`question_changed`). Same person links each held mention through the
  decision the held-record pass would make, confirmed by the owner, and confirms each pending decision; someone else proposes every
  candidate and the owner rejects each, so the mention becomes its own person with its facts bound, and the question's other mentions
  join that one person. Answered mentions are noted (`identity_answer` `user_linked` or `user_someone_else`) and not asked again.
  Review operation keys derive from the answer's `OperationId`, so a retry applies nothing. The held-record pass's link step is
  shared with it, unchanged. `IdentityReviewResult.ClosesReopened` now counts the closes a review reopened. Not registered by
  default: nothing is read or written.
- **A review below a decision's authority changes nothing (opt-in).** `IdentityProofOptions.RefuseLowerRank`, with
  `IdentityProofOptions.Enabled`: every decision revision already stores the authority rank of its decider (host key 6, user 5,
  reviewer 4, proved rule 3, model 2, presumed rule 1). A review whose actor ranks below the decision's current rank is refused in its
  own transaction: no revision, no rewire, no proof record, and `IdentityReviewResult.RefusedCode` is `authority_rank`. So a library
  pass (an actor starting `system:`) can no longer undo what the user (the owner as actor) or a reviewer decided. Equal or higher rank
  may change a decision, and a decision with no stored rank may be changed by anyone. A retry is refused the same way. The identity
  contract check now counts I4 for decisions (partial, `decisions_only`): revisions whose rank is lower than an earlier revision's.
  Off by default: a review runs no new query.
- **A review that moves the link a close relied on can undo the close (opt-in).** `IdentityReviewRequest.ReopenRelyingCloses`: when
  a review commits a revision that gives the decision a different confirmed target from the one at the revision a close's premise
  relied on, or none (a revoke), every standing `reopenable` premise that relied on that decision and closed a fact that was live is
  reopened in the review's own transaction. The closed fact gets back what the close overwrote (`invalidated_at`,
  `invalidated_reason`, `period_key`, `valid_until`, `valid_until_recorded_at` and `confidence`), the close's `SUPERSEDED_BY` edge
  goes, and the premise becomes `reopened` with `reopened_at`, `reopened_by` (the actor) and `reopened_operation_id`. The closing
  fact stays live. When the same value was said again after the close, or another close still stands on the fact, the fact stays
  closed and the premise says why (`reopened_note`: `restated` or `closed_again`). `hard` and `held` premises never reopen, and a
  retried review reopens nothing again. The switch is part of the retry fingerprint only when it is true. Core's own review (the
  held-record pass) sets it from `ExtractionOptions.ReopenClosesOnReview`; options validation fails when that is on and
  `ClosurePremises` is off. Off by default: a review writes exactly what it wrote before.
- **A class-aware close can hold only a close between two people (opt-in).** `ExtractionOptions.ClassAwareCloseAcrossIdentitiesOnly`,
  on top of `ClassAwareClose`: only a close whose two facts sit on different identities is held (two people who share a name; one's
  new value no longer closes the other's fact). A close within one identity, whatever its proof classes, and a close with no person
  subject link are applied as with `ClosurePremises` alone, so a true update of one person still closes the old value. Options
  validation fails when it is on and `ClassAwareClose` is off. Off by default; off, `ClassAwareClose` behaves exactly as before.
  The scenario runner's `--class-aware-close-across-only` turns it on for the identity writer arms.
- **A replace that rests on a presumed or open identity link keeps the old value live (opt-in).** `ExtractionOptions.ClassAwareClose`,
  on top of `ClosurePremises`: a close of a fact is applied only when its premise is `hard` (either fact has no person subject link,
  or both are one person and both links are proved). Any other close (a link only presumed or still open, or two different people,
  as when two people share a name) is held instead: the old fact stays live, its premise is stored with the kind `held`, and the
  old fact links to the new one by `POSSIBLY_REPLACED_BY` with the source, when, both proof classes and whether one person, in the
  same transaction. A held close is not a close: nothing reports it closed and the old value can still be recalled; recall and
  prompts do not show the mark yet. A later `hard` close of the held fact closes it as before and keeps the mark as history.
  Proof classes come from `IdentityResolutionOptions.Proof`; without them no link is proved, so every close between two linked
  people is held. Deleting or hard-pruning either fact removes the mark; owner export and import carry it. With an identity trace
  attached the `ClosingPremiseGuard` record of a held close has the decision `held`. Options validation fails when the switch is on
  and `ClosurePremises` is off. Off by default: no query, node, edge or property is added and every close is as with
  `ClosurePremises` alone.
- **Every close of a fact stores what it relied on (opt-in).** `ExtractionOptions.ClosurePremises`: each close of a fact, from every
  source that closes one (a deterministic replacement, a correction, a replacement within one extraction, the similarity judge, the
  writer's named close, the date of a withdrawn event and a corrected name), writes a `ClosurePremise` in the same unit as the close. It
  holds both fact ids, the source, a `standing` state, whether the two subjects are one person (`same`, `different`, or `unknown` when
  either has no person subject link), the decision and revision each side came from with its proof class, and exactly what the close
  overwrote on the closed fact (`prior_valid_until`, its precision and recorded time, `prior_invalidated_reason`, `prior_period_key`,
  `prior_invalidated_at` and `prior_confidence`), so a later change of identity can restore it. Its kind records what happened: `hard`
  when either side has no person link or both are the same person with both classes proved, otherwise `reopenable`. No close is
  refused, delayed or changed, and nothing reads the premise back. If a premise cannot be written the close is not applied. The
  closed fact links to it by `CLOSED_ON`, it links to the closing fact by `CLOSED_BY` and to each side's decision by `RELIED_ON`.
  Deleting the closed fact, or hard-pruning it, removes its premise; deleting the closing fact keeps it. With an identity trace
  attached each premise adds one `ClosingPremiseGuard` record (ids and codes only). Ending a relationship edge closes no fact and
  stores no premise. Needs the identity-evidence extension; without it the option is on and inert, with one warning. The contract
  check's I3 counts no close without a premise for a store written with the switch on. Off by default: no query, node, edge or
  property is added and every close is as before.
- **A dropped fact takes its source messages with it, and a host key's veto reaches every lane (opt-in).**
  `RecallOptions.Proof.OneGateEveryLane` (`RecallProofOptions`). With the namesake line judge on, a recalled message that is a
  source of a fact line the judge marked as another person's, and of no judged line it left in, leaves the context with that fact;
  a message that also sources a kept line, or that no judged line cites, stays, and a judge that fails or runs out of time drops
  nothing. With `RecallRequest.AskedIdentity`, the host key's veto, which filtered facts only, also removes the entities and
  relationships of an identity the keys set apart and the messages that only its removed facts came from. It uses only what the
  fact pass already read: no new model call and no new query. Each item dropped adds one trace record (`gate:verdict_source` or
  `gate:keyed`, with its lane). Preferences and the profile block carry no identity link and are not touched. Off by default: no
  query, request, prompt or trace record is added. The scenario runner takes `--one-gate-every-lane`, also under
  `--preset-evidence-selection`.
- **Every identity decision records why it holds (opt-in).** With `IdentityResolutionOptions.Proof.Enabled`, each decision and each
  review revision stores a proof class (`proved`, `presumed` or `open`), an outcome (`linked`, `minted` or `held`), a basis code, the
  decider's kind and name, an authority rank (host key 6, user 5, reviewer 4, proved rule 3, model 2, presumed rule 1) and the chosen
  identity. Its candidates are stored as `IdentityHypothesis` nodes: one for each candidate considered, in the order listed, plus
  exactly one for a new person, at most one chosen and none when the class is `open`. The class is read from what today's code decided,
  so no decision, binding or request changes: a full name with one holder is `proved`, a link on the writer's word is `presumed`, and
  a mention held for review is `open`. A held mention still gets an identity of its own today, so it is recorded as `minted`. A turn
  writes its records in the turn's transaction and a review writes its own in the review's transaction. With an identity trace
  attached, each record adds `proof:<class>` and `basis:<code>` codes only. The contract check's I2 counts no decision without a class for
  a store written with the switch on. Off by default: no query, node, edge or property is added.
- **The said form of each person mention is kept (opt-in).** `IdentityResolutionOptions.Proof.Enabled`
  (`IdentityProofOptions`): for each person mention of a turn, a lookup in the message finds the name as the message said it, using
  the writer contract's own name-word pattern and short-form rule, with no model call and no word list. The result (the said
  characters, their offsets, whether it was located, its form `full_name`, `given_name`, `family_name`, `kept_name` or `other`, and
  whether the writer's name differs) is written as an `IdentityMention` in the same transaction as the turn's identity decisions,
  linked to the message, to the decision and to each fact whose subject or object is that name. When the name cannot be found the
  mention says so and holds the written name. With an identity trace attached, each lookup records `SaidFormLocator` with
  `located` or `unlocated` and codes only. Nothing reads these nodes: recall, decisions and bindings are unchanged. The contract
  check's I1 is countable in full once a store holds mentions and also counts located mentions whose said text is not the message's
  text at their offsets. Off by default: no query, node, edge or request changes.
- **A mention judged a different person is kept (opt-in).** `IdentityResolutionOptions.KeepMentionsJudgedDifferent`: when the
  writer uses a stored person's exact name for someone the identity reader judges to be a different person, the mention is
  kept as its own, instead of being dropped with no decision. It is written as any undecided mention is: a new identity of
  that name with an open proposal to the stored one, and the turn's facts that name it bound to the new identity, so two people
  who share a name both exist in the store. Nothing is merged or closed. Off by default: decisions and bindings are unchanged.
- **Identity proof schema, storage only (opt-in; migration 0009).** The identity-evidence extension (version 9) adds the graph
  shape for proof classes: `IdentityMention` (a person's name as said, with its quote span and the writer's form),
  `IdentityHypothesis` (each candidate considered in a decision revision, plus one for a new person), `ClosurePremise` (what a
  close relied on, linked from the closed fact by `CLOSED_ON`), `IdentityDescriptor` (constraint and index only), and the
  decision properties `proof_class`, `proof_basis`, `decider_kind`, `decider_name` and `said_canonical` with their siblings.
  Every node carries the owner's scope; writes are idempotent. Nothing writes them yet, so a store written with every switch off
  is unchanged: a new test exports every node, edge and property of such a store and finds none of the new labels or properties.
  Owner export, import and erase carry the new nodes and links, and deleting a message removes the mentions said in it. Existing
  decisions and `POSSIBLE_SAME_AS` are untouched.

- **Identity contract check (opt-in diagnostic).** `IIdentityContractCheck.RunAsync(ownerId, ct)` counts how many times a
  store breaks each of five identity invariants (I1 what was said is kept as said; I2 every link has a proof class; I3 no
  close without its premise; I4 a host key or a user's answer overrules every model; I5 every person fact subject is bound or
  held). It reads the graph only and returns counts and fixed codes, never text. Each result says whether the invariant can
  be counted by a store written today (`Full`, `Partial` or `None`, with a reason code such as `needs_authority_rank`).
  Register it with `AddIdentityContractCheck()`; nothing registers it by default and no query or stored datum changes.

- **The evidence-selection preset in one call, and a check for half a preset (opt-in).** The preset has three halves in two
  assemblies: `MemoryOptions.CreateEvidenceSelection()`, `LlmExtractionOptions.ApplyEvidenceSelection()` and
  `IdentityResolutionOptions.ApplyEvidenceSelection()`. A host that applied one got half a preset with no warning.
  `AddNeo4jAgentMemoryEvidenceSelection(configureNeo4j, adjudicatorClient, ...)` applies all three and registers identity
  adjudication. `EvidenceSelectionPreset.Check` says whether a host runs none, all or part of it, and `AddLlmExtraction`
  reports it as the `evidence-selection` leg of the memory tiers line (`complete (version 1)`, or `partial (differs: ...)` with
  one warning logged). A host that does not use the preset has no such leg, so its tiers line is unchanged.

- **Question-time identity trace records (TRACE-2b; opt-in through the same `AddIdentityTrace` sink as TRACE-2a).**
  The write-time trace said how a mention became an entity; it could not say which facts a recall chose from, which it
  picked, who a question meant, what a judge dropped, or which facts reached the prompt. With a sink registered, the context
  assembler now emits, per assembled recall: Select (the fact pool in the order the selection reader saw it, the picks in
  pick order, and codes for the `MaxFacts` cut, the fill from the search, a reader that failed, was unreadable or was not
  registered), Connect (the referent lane and the relation anchor: the entity they resolved, or `nobody`, and the fact ids each
  added), Judge (the namesake line judge, the namesake filter and the contested-evidence editor: the ids shown, the ids kept,
  and one record with a reason code for each drop), Ask (what the question was read as, by code only: as-of, a time window, the
  relations it names) and one Final record: the fact ids in the returned context in their final order. Every record of a recall
  carries `RecallId` (a new random id per recall) and `QuestionKey` (the lowercase hex SHA-256 of the question text), two new
  optional properties of `IdentityTraceRecord` that write-time records leave null, so a view groups a recall's records and joins
  them to its question without text. Ids and codes only: no record holds the question, a fact, a name or a quote. With no sink
  registered no record, hash or id is built, and no query, model call, prompt or result changes; a sink that throws changes
  nothing either. The scenario tool's `--identity-trace-out` file now carries these records too (the sink reaches the
  assembler through the same registration).

- **Owner-first identity candidates (`MemoryOptions.OwnerFirstIdentityCandidates`, default false;
  OWNERFIRST-ID).** An owner-only identity candidate lookup read a pool from the store's shared name
  and vector indexes and kept the owner's hits afterwards. It scanned the owner's own entities only
  when that pool came back full and short, and full-text scores depend on the whole index's term
  counts. So one owner's growth changed which candidates another owner's mention got, and their
  order. Measured on a 4.2x padded neighbour with owner-first entity search on: the untouched owner's
  writer requests and facts were identical, but 2 of its identity reads and 4 of its 160 prompts
  differed, with no other owner's entity ever shown. On, an owner's lookup whose scope holds at most
  `OwnerFirstVectorThreshold` entities scores that scope's entities directly on both routes
  (whole-word name and description matches, exact cosine). The scope is the owner's entities, plus
  the shared ones when the lookup includes them, as the identity planner's does by default; never
  another owner's. A larger scope, and a lookup with no owner, keeps the index. Integration test, two
  owners, with and without shared entities: with the option on, the neighbour's growth by 100
  same-name entities leaves the other owner's candidates identical (ids, order and similarities);
  with it off they change. Off, every Cypher string and code path is unchanged.

- **Owner-first entity and preference vector search (`MemoryOptions.OwnerFirstEntityAndPreferenceSearch`,
  default false; G-14 extended).** In a store shared by several owners, entity and preference vector
  search asked the shared index for a global top K and only then kept the owner's rows, so a
  neighbour owner that grew (many similar rows) crowded a small owner's rows out of that top K and
  one owner's data volume changed another owner's "most relevant" entities (measured: an untouched
  owner's writer requests changed when its neighbour grew 4x). Facts already avoided this with the
  exact owner-first scan. On, owner-scoped entity and preference searches follow the same plan
  (an owner at most `OwnerFirstVectorThreshold` rows is scored exactly, with the shared rows when
  included; a larger owner or shared corpus keeps the index, the owner's own rows scanned and
  merged in), with their own capped counts, the fresh count under `ExactVectorScores` and the
  existing rescue paths untouched. Integration test, two owners on `neo4j:5.26`: the neighbour
  grows by 100 near-duplicates and the other owner's 10 most relevant rows drop to 3 with the
  option off and stay identical (ids and scores) with it on. Off, every Cypher string and code
  path is what it was (pinned by unit tests); four new count queries, no schema change. A
  preference carries no `owner_key`, so its shared rows are read as `owner_id IS NULL`.
- **Held-record pass at session end (`IdentityResolutionOptions.HeldRecordPass`, default off).**
  `IHeldRecordPass.RunAsync(ownerId, sessionId)` asks a reader which stored candidate each name
  the session left held refers to (whole session plus an excerpt around each candidate's first
  mention) and links a sure pick through the held-follow path (pending decision, facts bound,
  review confirm by `system:held-record-pass`); the record stays. The reader may be another model
  (keyed `IIdentityAdjudicator` `"held-record-pass"`, `AddKeyedIdentityAdjudication`). New
  repository members (default: unsupported) and internal Cypher; no schema change. Off, not
  registered, nothing read, asked or written. Scenario tool: `--identity-held-pass`,
  `--held-pass-model`, `--held-pass-effort`, `--held-pass-min-candidates`.
- **The entities block leaves once the fact selection reader has chosen
  (`RecallOptions.FactSelectionDropsEntities`, default false; on in the evidence-selection
  preset, an opt-in preset change).** With
  `FactSelectionReader` on, once a readable reply has placed the reader's picks, recall
  leaves the recalled entities (own and shared) out of the context. It is the last step,
  after the namesake line judge and the evidence editor, which still read them, so every
  model request is the one asked without it; the relationship search still starts from
  the recalled entities. A reply it cannot read, a failed call or a spent budget keep
  them. Both recall paths, current and as of an instant. On internal evaluation
  conversations it passed more prompts than it lost, reduced prompts carrying a wrong
  person's or a stale item, and made prompts about 11-12% shorter, so
  `RecallOptions.WithMeasuredSelection()` (and
  `MemoryOptions.CreateEvidenceSelection()`) now turn it on. Defaults and
  `CreateRecommended()` are unchanged. Off, or with the reader off, recall is exactly as
  before.
- **The evidence-selection preset no longer turns on the referent lane (opt-in preset
  change).** `RecallOptions.WithMeasuredSelection()` now sets `FactSelectionReferentLane`
  to 0 instead of 10, so each recall makes one model call fewer. On internal evaluation
  conversations, asked again without the lane, the preset passed about the same prompts
  with about the same number carrying a wrong person's or a stale fact, for at least 31%
  less recall input. The lane stays an option: a host that
  wants it sets `FactSelectionReferentLane` after the call. Defaults and
  `CreateRecommended()` are unchanged.
- Eight opt-in identity and recall switches that failed their measured bars are now marked experimental (`AMIDEXP001`): the evidence editor's four (`ContestedEvidenceEditor`, `EvidenceEditorEveryQuestion`, `EvidenceEditorNameHop`, `EvidenceEditorHopByQuestion`), `NamesakeLineJudgeTurns`, `ConfirmPlacesAndThings`, `ReviewNameWordContainment` and `DecideStoredFactEnds` (nine attributes: `ReviewNameWordContainment` is marked both on the resolution option and on its per-type policy flag). Off by default as before; code that sets one needs the suppression. See docs/migration-2.0.md.

- **A warning that names the missing identity adjudicator when the fact selection
  reader is on.** With `RecallOptions.FactSelectionReader` on and no
  `IIdentityAdjudicator` registered, recall said nothing about the reader being skipped,
  and the only warning asked for a passage scorer, which the reader never consults. It
  now logs once that the adjudicator is missing and what recall keeps instead (the
  search's top, or the registered scorer's ranking). What recall returns is unchanged.
- **The evidence-selection preset no longer files facts by name word, and needs no
  reranker (opt-in preset change).** `IdentityResolutionOptions.ApplyEvidenceSelection()`
  no longer turns on `FileFactsByNameWord`: no read uses a filing, and with it off a dry
  replay of an internal evaluation store sent every recorded request again, unchanged. The
  preset's documentation no longer asks for a cross-encoder reranker: with the selection
  reader on, the reader chooses from the search's own pool and a registered reranker is
  not consulted. Dry replays of internal evaluation stores with filing off and no reranker gave
  the same prompts. A host that wants filings sets the option after the
  call. Defaults and `CreateRecommended()` are unchanged.
- **The profile block can be left out once the fact reader has chosen (opt-in:
  `RecallOptions.FactSelectionProfileMinPicks`, default 0, off).** With the fact
  selection reader on, once a readable reply has put at least that many of the reader's
  own picks in the context, the owner's compiled profile block is not shown (the
  recalled preferences still are). Fill from the search's order does not count, and
  fewer picks, an unreadable reply, a failed call or a spent budget keep the profile. At
  3, on internal evaluation conversations, it lost no passing prompt, reduced prompts
  carrying a wrong person's or a stale fact, and made the median prompt about a third
  shorter. Not yet in any preset: not yet confirmed on a fresh evaluation set.

- **The evidence editor (opt-in: `RecallOptions.ContestedEvidenceEditor`).** On a
  question that names a contested person (a name two or more stored people hold, or one
  whose same-name mention identity refused to join), the identity adjudicator is shown
  every recalled line and the owner's own sessions behind them (the lines' sessions and
  those that say a person, place or group the question names) and writes the evidence for
  the question, which replaces the recalled lines in an `evidence` block. One call on a
  routed question, none otherwise; a failure or an unreadable reply keeps the context as
  it was. A name said possessively ("Ana's", "Ana’s") is the name, in the question and in
  the sessions searched, and each line reads as the prompt shows it (its dates and change
  notes). Live recall only (its reads have no point-in-time form). Off by default and
  outside the presets, so recall without it is byte-identical. Measured so far only as an
  offline replay on internal evaluation stores, where it passed more questions,
  mostly namesake ones; it is not yet confirmed on a fresh evaluation set.

- **Two opt-in steps for the evidence editor: every question and the name hop
  (`RecallOptions.EvidenceEditorEveryQuestion`, `RecallOptions.EvidenceEditorNameHop`).**
  With the editor on, the first edits every question recall has lines for, not only one
  naming a contested person; the second also shows the editor the owner's sessions that say
  a stored name the recalled facts say and the question does not (at most four names and six
  sessions, newest first), so a question that reaches one person through another ("where
  does my sister's husband work?") gets the second person's own sessions. Both off by
  default and outside the presets; with them off the editor asks exactly what it asked
  before. Measured so far only offline on internal evaluation stores, where each step passed
  more questions, multi-hop ones included.

- **The name hop's sessions ranked by the question (opt-in,
  `RecallOptions.EvidenceEditorHopByQuestion`).** With the name hop on, its sessions come
  from one fulltext query that requires a hop name and ranks each session by its best
  message's match with the question's words, not by date, so the one session of a
  much-mentioned person that answers the question is not cut by the newest few.
  `IOwnerPastMessageSearch` gains `FindOwnerSessionsSayingRankedAsync`, a default method that
  keeps the newest order for a backend that cannot rank; the Neo4j repository ranks. Off by
  default and outside the presets. Not yet measured end to end.

- **The measured selection adds no facts after the reader has chosen (opt-in preset
  change).** `RecallOptions.WithMeasuredSelection()` now sets `PersonDetails` and
  `EventDetails` to false, and `MemoryOptions.CreateEvidenceSelection()` no longer
  turns them on, so the facts block holds only the reader's picks. On internal evaluation
  conversations it passed more prompts than it lost, reduced prompts carrying a wrong
  person's or a stale fact, lost no needed fact, and cut fact lines by about a quarter.
  Hosts that want either step set it after the call. Defaults and
  `CreateRecommended()` are unchanged.
- **Identity can bind a fact end to the one stored person it names, with no
  model call (opt-in).** `IdentityResolutionOptions.BindStoredFactEnds`
  (default false). Most mentions a store leaves unlinked are in turns whose fact
  names someone the store already holds while no identity decision covers that
  turn. With the option on, each fact end of the turn that is not the user, that
  no mention of the turn holds, and that is the stored name (or an alias) of
  exactly one live person, organisation or place of the owner becomes an
  implied, non-gated mention of it, which identity checks as any writer
  reference (vetoes, the quote, the type policy: it binds only where the policy
  allows contextual confirmation, as `ApplyConversationalPolicies` sets). Two
  holders, no holder, an end
  that says more than the name, or a name the store has seen disputed (an owned
  unresolved-mention record the reader refused as a different or unsure person)
  bind nothing. One fitting read per end (at most eight a turn) and one dispute
  read per turn. New `IIdentityDecisionRepository.ListRefusedNameRecordsAsync`
  (implemented by the Neo4j repository; the default returns null, and nothing is
  then bound). Takes precedence over `DecideStoredFactEnds`. Off, behaviour is
  unchanged.
- **Identity can hold a short form inside a stored name for review (opt-in).**
  `IdentityResolutionOptions.ReviewNameWordContainment` (default false) sets
  the new `EntityIdentityPolicy.ReviewNameWordContainment` for people and
  organisations: a stored candidate whose name holds every word of the mention's
  name, or the reverse ("Ana" and "Ana Lopez"), is held for review instead of
  being dropped for a low spelling score. Review only: the adjudicator decides,
  and more review can mean more adjudication calls. Off, behaviour is unchanged.

- **The relation anchor can read the owner's connections (opt-in).**
  `RecallOptions.FactSelectionRelationEdges` (default false), with
  `FactSelectionRelationAnchor` on, adds the owner's live connections (the
  relationships the writer stated, "A -[R]-> B") to the anchor's lines, after
  the fact lines, at most `RecallOptions.MaxRelationEdgeLines` (100), newest
  first. A connection the anchor picks is offered to the fact reader and brings
  the facts of whom it names, so a question that reaches someone through another
  person can reach them when only a connection joins the two. New
  `ILongTermMemoryService.GetOwnerRelationshipsAsync` and
  `IRelationshipRepository.GetLiveOfOwnerAsync` (implemented by the Neo4j
  repository, for both relationship stores; the defaults throw
  `NotSupportedException`, and the anchor then reads none). With identity on, a
  connection whose two people identity has not both linked is read too, by the
  writer's names and with empty entity ids. Off, with the anchor off or with a
  failed read, recall is byte-identical.
- **The measured fact-selection stack applies in one call (opt-in).**
  `RecallOptions.WithMeasuredSelection()` returns the options with the recall
  half the internal evaluation reads ran (the selection reader over a pool of 60
  showing only its picks, the namesake line judge, ten past messages with partly
  corrected ones withheld and six kept, the referent lane of ten, and the
  relation anchor shown the owner's connections); the scenario tool's
  `S60PEWKLAE` variant is built from it. Earlier versions of the stack held
  neither the anchor nor its connections (the `S60PEWKL` variant). Defaults and `CreateRecommended()` are unchanged.
- **The fact selection reader can be offered the facts of whom a question
  reaches through another person (opt-in).**
  `RecallOptions.FactSelectionRelationAnchor` (default false), with
  `FactSelectionReader` on and an owner resolved for the recall, reads the
  owner's relation lines (the owner and a name, or two names, among all the
  owner's live facts) beside the fact search, the 220 closest to the question,
  and one pick-only call through the
  same reader chooses the lines that say whom the question refers to, every
  step of the way ("my sister's husband"). Whether or not the question names
  them, their strict facts (bound to that one by identity, or naming a name one
  stored person holds alone) that the reader's pool and the referent lane lack,
  ten a line and thirty in all, the closest to the question, follow the pool's
  and the lane's lines, and the reader is told whom the question refers to
  (these first, then the lane's). The lines come from one new read,
  `IFactRepository.FindOwnerClosestAsync` (through
  `ILongTermMemoryService.FindOwnerFactsClosestAsync`; implemented by the Neo4j
  repository): an owner's live facts, the closest to an embedding first, at
  most 1,000. Both are default interface methods that throw
  `NotSupportedException`, so existing implementations compile. On internal
  evaluation stores it passed more prompts than it lost against the same stack without
  it; not yet confirmed on a fresh evaluation set. Off, with no owner, a store that
  cannot read or rank an owner's facts, or on a failed read or call, recall is
  byte-identical.
- **The measured identity Coverage profile applies in one call (opt-in).**
  `IdentityResolutionOptions.ApplyCoverageProfile()` (and `ApplyCoverageLimits()`) and
  `LlmExtractionOptions.ApplyIdentityCoverage()` set what `--identity-profile coverage` measures; the scenario tool
  now calls them. Defaults and `CreateRecommended()` are unchanged.
- **The fact selection reader can be offered the facts of whom a question means
  (opt-in).** `RecallOptions.FactSelectionReferentLane` (default 0), with
  `FactSelectionReader` on and an owner resolved for the recall, reads the
  owner's live facts about the owner beside the fact search, and one pick-only
  call through the same reader chooses the lines that say whom the question
  refers to ("my sister"). When the question does not name that one, this many
  of the owner's live facts that name them and that the reader's pool lacks,
  the closest to the question, follow the pool's lines, and the reader is told
  whom the question's words refer to; a chosen one is a pick like any other.
  New `ILongTermMemoryService.FindOwnerFactsMentioningAsync` and
  `IFactRepository.FindOwnerMentioningAsync` (implemented by the Neo4j
  repository; the defaults throw `NotSupportedException`, and recall then adds
  nothing). Off, with no owner, with a question that names the one it refers
  to, or on a failed read or call, recall is byte-identical.
- **Recall can keep more of the past-message reader's picks (opt-in).**
  `RecallOptions.PastMessagesKept` (default 3, the cap there was before) sets
  how many of the past-message reader's picks join the relevant messages, in its
  order, with `PastConversationMessages` on; a value below one keeps one. The
  reader's request is unchanged, so at 3 recall is byte-identical.
- **Recall can withhold a past message that a later message partly corrected
  (opt-in).** `RecallOptions.PastMessagesWithheldWhenPartlyCorrected` (default
  false), with `PastConversationMessages` on, leaves a past message out when any
  fact recorded from it has been closed, not only when every one was; such a
  message still states the corrected value, and its facts that still hold stay
  reachable as facts. New `IOwnerPastMessageSearch.SearchOwnerPastMessageClosuresAsync`
  (implemented by the Neo4j message repository with one more query; the default
  answers from `SearchOwnerPastMessagesAsync`, so a search that does not know
  more withholds nothing more). Off, recall makes no other search and is
  byte-identical.
- **A chat adjudication request can ask for a reasoning effort.** New
  `IdentityAdjudicationRequest.ReasoningEffort` (default null), which the chat
  adjudicator passes on as `ChatOptions.Reasoning`. Null sends no effort.
- **Recall can read the owner's earlier conversations (opt-in).**
  `RecallOptions.PastConversationMessages` (default 0, off), with
  `FactSelectionReader` on and an owner resolved for the recall, searches that
  many of the owner's messages from their other conversations by the question's
  embedding (new `IOwnerPastMessageSearch`, implemented by the Neo4j message
  repository). A message whose every fact recorded from it has since been closed
  is left out. One reader call then picks at most three of the rest, which follow
  the session's relevant messages. The reader call runs after the fact selection
  reader, never beside it. Only conversations stamped with their owner are
  searched, so writes must run under the owner context (as
  `MemoryOwnerScopingAgent` sets it). Replayed on recorded internal evaluation
  stores, it gained prompts holding every needed fact and no namesake's fact, lost
  none, and left prompts with a namesake's or superseded fact unchanged. Adds one reader call, a median of
  about 0.47 s after the fact reader. Off, or without the reader or an owner,
  recall is unchanged and nothing is read.
- **Recall can keep only the facts the selection reader picked (opt-in).**
  `RecallOptions.FactSelectionPicksOnly`, with `FactSelectionReader` on, keeps
  the reader's picks (less those it also named as about a namesake), at most
  `MaxFacts`, and no longer fills the rest from the search's order. The reader
  picks about three facts a question and few namesake facts; the fill brought in
  almost every namesake fact that reached a failing prompt through the pool. Replayed
  on recorded internal evaluation stores, prompts with a namesake's fact fell, prompts
  holding every needed fact and no namesake's fact rose, prompts holding every needed
  fact fell, and prompts were about 16% shorter. Off by
  default; off, or with the reader off, recall is unchanged. A reply the reader
  cannot read keeps the search's order; a readable reply with no picks recalls no
  facts.

- **Removed: unreleased opt-in `ExtractionOptions.RetireWriterTargetedCorrections`**
  (with the hedge and identity-dispute checks and the same-subject
  replacement path only it used). Measured on a recorded real-writer set it
  retired no fact, left 19 superseded facts live and lost a prompt with the
  evidence reader, so its code and tests are gone; the default path is
  unchanged.

- **Removed: unreleased opt-in exact-name person linking and claim-doubt
  separation** (`LinkPeopleByExactName`, `SeparateClaimDoubtFromIdentity`,
  `ExactNameIgnoresClaimHedges`, `ExactNameIgnoresProximityCandidates`),
  measured with a real model writer: on, they lost prompts and added
  wrong-person facts and wrong merges, so their code and tests are gone; the
  default path is unchanged.

- **Removed: unreleased opt-in identity and correction rules built on
  sentence shapes** (`ObserveQuotedRoleHolders`,
  `ObserveQuotedFamilyIntroductions`, `ObserveQuotedFamilyDeclarations`,
  `ObserveRoleHoldersForConfirmedSources`, `ConfirmPeopleByPriorFact`,
  `ConfirmPeopleByRelativeClause`, `ConfirmPeopleByReciprocalRole`,
  `ConfirmPeopleByPreviousRole`, `ConfirmPeopleByFamilyDeclaration`,
  `PreservePriorFactOnAgreement`, `PreserveRepeatedRoles`,
  `DeferUncertainPersonReferences` and `DeferBarePersonActions` on
  `IdentityResolutionOptions`; `RequireSameSubjectForWriterReplacements`,
  `RequireExplicitSubjectCorrections`, `DeferCorrectionsForPendingSubjects`
  and `QualifyWriterReplacementsByRole` on `ExtractionOptions`;
  `OmitWithdrawnStatements` on `RecallOptions`; with the
  `MemoryWriterReadFamilyDeclarations` writer option, the
  `CorrectionNeedsIdentityReview` outcome flag and the
  `MEMORY_FACT_CITATION_PRESERVED` code that only they used). Measured with a
  real model writer, turning them on gained no prompt (the parser options
  changed almost no writes, and the correction rules
  refused every correction, so stale facts stayed live), so their parsers,
  code and tests are gone; the default path is unchanged.
  None was ever released.

- **Removed: fourteen unreleased opt-in recall switches for people's actions**
  (`FocusPersonDetails`, `PersonActionOnly`, `VerifyRankedPersonActions`,
  `VerifyPersonActionSources`, `OmitUnverifiedActivityPair`,
  `CompleteRankedPersonPair`, `AnswerFromGraphAnchor`,
  `VerifyReviewedPersonActions`, `PrioritizeVerifiedPersonAction`,
  `IncludeRelatedActivities`, `IncludeAdditivePersonActions`,
  `FocusRelatedPersonFacts`, `PrioritizeRelatedPair` and
  `ResolveRelatedByBinding`, with the gate options
  `MemoryGateOptions.JudgeVerifiedPersonAnswers` and
  `OmitRejectedPersonActivity` and the diagnostics
  `UnverifiedActivityPairOmitted` and `UnverifiedActivityPairVisible` that
  only they used). Measured with a real model writer on two conversation
  sets, turning them on gained no prompt, so their code and tests are gone;
  the default recall is unchanged. None was ever released.

- **Fixed: a busy host could fail an identity write.** Identity's name
  patterns (relation cues, unresolved-mention records, name filings, fact
  ends, the gated reader's name checks, the identity policy) were each bound
  to 50 ms a match, and a loaded machine reached that on an ordinary turn,
  failing the whole ingestion. They now share one bound of one second; the
  results are the same whenever no match runs out of time.

- **A reader chooses recall's facts from a wider pool (opt-in).**
  `RecallOptions.FactSelectionReader`, with `FactRerankPool` above `MaxFacts`
  and an identity adjudicator registered, sends the fact search's pool and the
  question to that model in one call. It picks the facts that help answer, most
  useful first, and names the facts about a namesake. Recall keeps the picks,
  then fills to `MaxFacts` in the search's order without the named ones. Off by
  default; off, or with no adjudicator, recall is unchanged. On a fresh
  internal evaluation set, with the judge on and a pool of 60, more prompts
  held every needed fact and no namesake's fact, and none was lost; it is the recommended setup with `NamesakeLineJudge`
  (docs/configuration/memory-options.md).

- **Read the scanned names nobody decided (opt-in).**
  `IdentityResolutionOptions.ReadUnresolvedMentions`, with
  `LlmExtractionOptions.MemoryWriterUnresolvedMentions` and an identity
  adjudicator, sends each scanned unresolved-mention record to the gated
  reader against its first fitting stored entity. Only the reader's own
  "same" links the name and drops the record; a rule's join of a scanned
  name is read like any candidate, and anything else keeps the record as
  it was. No new entity is ever made. At most eight a turn, within the
  reader's budget. Off by default, and with it off, requests, decisions
  and records are unchanged.

- **Private evidence for stored conversation turns.** The opt-in
  `IdentityResolutionOptions.UseOwnerOnlyConversationEvidence` checks
  target and context messages before the writer runs and uses private
  identity candidates throughout the turn. This lets the public service
  use owner-only relationship proofs without a custom isolation policy.

- **Strict chat recall.** In `StrictMultiTenant`, recent and relevant messages require a
  matching conversation owner and session. Unattributed or disputed messages are omitted.
  Custom message stores and short-term services need `IOwnedMessageReader` to supply
  these sections in strict mode. Other modes keep session-only chat retrieval.

- **Contested names.** Recall now skips a contested name if any of its holders
  are missing or duplicated in the follow-up read.
- **Repeated facts.** Neo4j identity reads now skip earlier bindings when a later
  assertion replaces the supporting source. Verified repeats can still answer
  questions through a person’s role. Earlier decisions remain reviewable.
- **Identity corrections.** Revoking or redirecting a confirmation now removes its unsupported names from
  the former person's lookup in Neo4j. Independent confirmations and bindings retain their names.
  The writer now checks who was given a nickname in a shared introduction and leaves
  competing or negated declarations separate.
  A later reference based on a nickname shared by two person candidates now stays
  open for review even if the writer supplied one candidate's full name.
  A pending full-name match also stays unconfirmed when the source introduces
  another person with that name, even if the writer quoted only the name.
  The check now recognizes short descriptions before the name and explicit
  distinctions immediately after it, including “a different person” in parentheses.
  Custom person policies that join a sole exact-name candidate respect the same distinction.
- Added `IdentityResolutionOptions.RetainDistinctPersonMentions` to preserve an
  explicit distinction from a quoted fact as a pending identity. This can prevent
  later updates from going to the original namesake. Off by default.
- **Related person recall.** With person details enabled,
  `MaxRelatedPersonFacts` can add live subject facts from one person reached
  through a named role in a recalled fact. Requires owned identity bindings
  in Neo4j. Sampled recall spans report a fixed outcome code for this
  optional lookup.

- **Historical fact recall** is available through `MemoryOptions.ResolveHistoricalPeriods`
  with the built-in Neo4j services. A completed calendar period can include successive states,
  dated events and undated evidence. Optional identity details can follow a recorded role or
  anchor a question to a unique event. Role facts and requested relationships must agree on
  a single holder with compatible dates before recall follows that role to personal details.
  Defaults and explicit `RecallAsOfAsync` stay unchanged.

- **Current fact validity.** Asking for `ValidTimeMode.Current` now excludes facts that have
  expired or have yet to begin from live relevant facts through the Neo4j repository interface.
  Diagnostics and predicate expansion respect the same dates. The default remains `Ignore`.
  The store-aware writer and the judge that closes older facts already request `Current`.
  Their prompts can change when a search previously returned an expired or future fact,
  even with historical period recall disabled.

- **A local reranker for recall's facts** (AREAS-P3-RERANK, opt-in: `RecallOptions.FactRerankPool`). With an
  `IPassageRelevanceScorer` registered and the pool set above `MaxFacts`, the fact search fetches that many candidates
  and a cross-encoder keeps `MaxFacts` of them, best first; `RecallOptions.DefaultFactRerankPool` (50) is the measured
  pool. The optional package `AgentMemory.Reranking.Onnx` (`AddOnnxPassageRelevanceScorer`) runs a model exported to
  ONNX (measured: `hindsight-ai/hs-rerank-1`, MIT) with its own Hugging Face tokenizer on the CPU: a median 144 ms for
  50 facts after a one-time load; it retries a failed load after a minute, refuses a tokenizer pair template it would
  read wrongly, and can be stopped by recall's latency budget. A pool set with no scorer logs one warning. Measured on a
  fresh sealed set (84 questions, the answer judge on): 7 more needed facts reached (126 to 133 of 158) and 7 more
  namesake facts shown, questions passed 48 to 47, so it stays opt-in and unclaimed; the package is held from release.
  Without a scorer, or unset, recall is unchanged.
- **The answer judge reads preference lines** (AREAS-P2-JUDGE-PREFS: `RecallOptions.NamesakeLineJudgePreferences`, on
  by default, acting only with `NamesakeLineJudge` on). The recalled preferences that say a name in play are judged with
  the other lines, in the same call; on the fresh sealed set it changed nothing and lost no needed fact. Set it to
  `false` for the judge's earlier request.
- **Questions with a date are judged and reranked too.** A question that names a past instant is recalled as of that
  date (`MemoryOptions.ResolveTemporalQueries`); that path now runs `NamesakeLineJudge` and `FactRerankPool` like the
  live one. Before, those questions were never judged. The as-of divergence guard's list shrinks accordingly.
- **Facts can be filed under the names they say** (AREAS-P1-FILE, opt-in, store only:
  `IdentityResolutionOptions.FileFactsByNameWord`). Each fact is also filed under the turn's identity decision whose
  name it says (`IdentityNameFiling`, `IIdentityDecisionRepository.SaveNameFilingsAsync`), apart from the bindings;
  nothing reads filings yet and the owner export does not carry them. Measured: facts placed 59% to 75%, and on the
  fresh sealed set facts organized under the right identity +7.6 points.
- **The judge's drop also clears the ranked lists**, so a recall's explanation names only what its prompt holds.
- **Two large-owner integration tests are deterministic**: they check that the people reads never scan identity
  records and stay under 40 database hits a person, instead of an absolute bound that the store's background index
  samples could move.

- **Exact vector scores** (R9-EXACT-VECTOR-SCORES, opt-in: `Neo4jOptions.ExactVectorScores`). A vector index on Neo4j
  5.23 and later quantizes its vectors by default, so the score it returns is approximate. Measured on neo4j:5.26 with
  2,000 random vectors: up to 0.011 off the exact cosine, and on the 4-wide test index 0.0012. The score can also differ
  between two builds of the same index, so two near-equal memories swapped places from one run to the next. In wave 59's
  M3, that stopped a recorded v6 run from replaying at request 1,438. On, the live vector searches of facts, entities and
  preferences, and identity's candidate search, score the index's candidates again with `vector.similarity.cosine` (as
  the owner-first scan already does): one added `WITH` line, before any filter reads the score. The index still picks the
  candidates. Off, every query is byte-for-byte unchanged (the Cypher snapshot pins it). The scenario tool takes
  `--exact-vector-scores`. Tests: `ExactVectorScoresQueryTests` (the query text) and `ExactVectorScoresIntegrationTests`
  (every returned score equals the exact cosine on a real index; with the switch off, all four fail).
  Also on: whether a small owner's facts are scanned or searched through the index (`OwnerFirstVectorThreshold`)
  follows a fresh count at each search, not the count cached for 30 seconds. A replay that ran faster than its recording
  kept the cached count past the threshold, scanned 19 searches longer, and diverged at request 2,847 of 3,412.

- **Identity keeps a record of the mentions it did not place** (R9-RECORD option 1, opt-in:
  `LlmExtractionOptions.MemoryWriterUnresolvedMentions`; event-identity mode, identity on, owned writes). A mention
  identity refused, or a name the writer was silent about, left no trace, so nothing later could join it to the person
  it meant. On, two inputs become `:UnresolvedMention` records: each implied reference identity refuses (with the entity
  it pointed at and the refusing check's code) and a free scan of the turn's last message (its capitalised runs and the
  shown stored names it says whole, the owner's name left out). A mention is recorded only when it is said whole, fits
  live stored entities of the owner (new `IEntityRepository.FindFittingAsync`: the pointer, the exact name, an alias, a
  shared name word, a person's name a short form starts; at most five kept, best first, ties by content) and no decision
  of the turn covers it; one record per message and words, at most eight a turn, each linked from the turn's facts that
  name it (`HAS_UNRESOLVED_MENTION`). New records `ListedMention` (`UnifiedExtractionResult.ListedMentions`, null when
  off) and `UnresolvedMention` (`IIdentityDecisionRepository.SaveUnresolvedMentionsAsync`). **It makes no model call**
  and changes no request, decision, entity, binding, alias or recall; off, nothing is read or written. The records go with
  the owner's export and import (candidates not imported or shared here are left off), owner erase and message delete.
  The identity-evidence extension goes to version 6: migration `0006_unresolved_mentions` adds the `unresolved_mention_id`
  constraint and the `unresolved_mention_owner` index. The scenario tool's `--memory-writer-unresolved-mentions`; the
  identity kinds score then prints `records N; labelled L; usable U (rank 1 R1); covered C; by origin`, where
  `usable_records` (U) counts the records whose real thing's home identity (the identity labelled with it in the most
  statements) already held it before the record's statement and is among its candidates: the joins a later step could
  make. The records are kept apart from the scored mentions, so the yardstick does not move.

- **Recall resolves a contested name by the question's own words** (R9-QUESTION-RESOLVE, opt-in:
  `RecallOptions.ResolveContestedNames`). Person details named someone only by a name one person holds, so "my sister
  Ana" with two Anas, an undecided pair or "Auntie Ana" resolved nobody and recall fell back to similar text, the
  namesake case; in the v9 runs 25 of 75 failed answers asked about such a name. On, the holders are read (one bounded read,
  `ILongTermMemoryService.GetPersonHoldersAsync`, new record `PersonHolder`) and the name is resolved when a title is one
  holder's other name or the question's relation fits what exactly one confirmed holder, or one undecided pair, is known
  as; the chosen person's facts are added after today's under their own allowance, and with the answer judge on the judge
  is told who is meant ("asked") and each line is marked "the one asked" or "a different person". No elimination and no
  guess: anything else leaves the name unresolved, and a failed read leaves recall as without the option. Codes
  `question_resolved_by_alias`, `_by_relation`, `question_unresolved_*` on the recall span. The design's recent-turns leg
  is not built. Scenario flag `--recall-resolve-contested`.
- **Scenario tool: ask a finished store again under every recall variant** (R9-ASK-ONLY, `--ask-variants`). Each identity
  arm's store is asked every question again under all off (the answer judge on), every subset of the wave-59 recall
  switches once, and all off, each alone and all a second time, through the prompt path; each prompt is scored as the
  run's own are (no answer calls) and written to the report as `variants`.

- **Recall finds a placed fact's connections by identity** (R9-REL-BY-ID, opt-in:
  `RecallOptions.RelationshipsByBoundIdentity`). The connections recall adds for what the recalled facts name were found
  by name, so "Ana Ruiz works at Atlas" brought the connections of every Ana. On, a recalled fact identity has placed
  brings its entity's connections by id and its names are not looked up; a fact placed nowhere is looked up by name as
  before, and a failed read finds every name as without the option. The scenario tool's `--recall-relationships-by-id`.

- **The answer judge can read recalled turns** (R9-JUDGE-TURNS, opt-in: `RecallOptions.NamesakeLineJudgeTurns`, with
  `NamesakeLineJudge`). The judge was shown the recalled entities, facts, connections and profile lines but not the
  recalled conversation turns, and in the v9 runs 28% of the namesake facts it left in reached the answer on turns and
  other lines it never saw. On, each recalled turn that says a name in play is shown as the sentences that say it (at most
  12 turns, beside the 40 lines), and a turn listed as about a different one leaves the context. Off (default), the judge
  asks exactly what it asked before. The scenario tool's `--recall-line-judge-turns` turns it on. The plan's other half,
  running the judge before the context budget, is not built: no budget is set by default or in the measured runs, so it
  could change nothing they show.

- **One order for memories that tie** (R9-DETERMINISTIC-ORDER). Memories written in one turn share one creation time,
  and the reads that show stored memories to the memory writer, to identity's judge and to recall broke that tie by the
  memory's id, which each run makes up. Two runs given the same model replies then showed the model the same memories in
  another order (E1 and E2 swapped), and a recorded run could not be replayed past its first turns. Ties are now broken by
  what a memory says: a fact's subject, predicate and object; a preference's text; an entity's name, type and creation
  time; a connection's two names and kind; a message's time. The id decides only between two that say the same. The writer
  orders memories equally close in meaning by kind and text, recall's connections of a person by what the facts say, and
  the date grounding keeps the retrieval rank of facts of one date instead of reordering them by id. Paging and export
  reads keep their id order, which they need as a unique key. The identity candidates' fused ranking breaks equal ranks by
  the order the searches found them; event details and the working-memory block order their ties by content too. Not behind a switch: which of two tied memories came first
  was chance before, and is now the same in every run.

- **Scenario tool: replay a stored run's recorded model replies** (R9-REPLAY). `--replay-from <run dir>[;<run dir>...]`
  serves the replies those runs recorded (their `inference-http.jsonl`) for byte-identical requests, before the pace and
  the cost reservation, so a run can be repeated without paying for what was already asked. `--replay-misses fail` (the
  default) is a dry replay: the clients have no route to the provider and a request with no recorded reply is refused;
  `live` sends only the misses, metered and paced. The build must match the recording's (the launchers build from a
  `git archive` with `core.autocrlf=false`, or prompts differ by their line endings). Identity validation only.
- **Scenario tool: the identity profiles by name** (R9-PROFILE-COVERAGE). `--identity-profile coverage|strict` sets the
  measured profile's switches in one flag (Coverage, the recommended profile, adds `--identity-gated-candidates` to
  Strict's three); other flags still add to it; an unknown name exits 2. Earlier launchers are unchanged.
- **Identity explanations name the Coverage rules; the answer judge says when it cannot run** (R9-FIX-DOCS). A
  decision joined by the Coverage profile's reader of gated candidates now reads `same by gated-reader`, and one joined
  as the sole candidate with the exact proper name `same by exact-name` (both read `same by rule` before;
  `IdentityMatchKey`). With `RecallOptions.NamesakeLineJudge` on and no `IIdentityAdjudicator` registered, recall logs
  one warning per assembler instead of doing nothing in silence; the context is unchanged, as before. The options page's
  identity section now says what the code does: the contextual adjudicator in both profiles, `JoinExactNameThings` for
  things only, `CaptureIdentityAliases` and `MemoryWriterEventIdentities` in the table, Coverage as the recommended
  profile, v9's measurements and the answer judge's measured harm and latency.
- **Scenario tool: the second owner's questions** (LINK-V9-EXAM). With `--identity-kinds-other`, `--ask-other` also
  asks the second owner's questions of the second owner's store, with the same recall (and the paired judge readings
  under `--paired-line-judge`), reported as `askedOther`; off by default, so earlier runs are unchanged.
- **Recall leaves out a namesake's lines, decided by the identity reader, opt-in** (RECALL-LINE-JUDGE).
  With `RecallOptions.NamesakeLineJudge`, the assembled context is shown to the registered `IIdentityAdjudicator`
  before it is returned: every recalled entity, fact, relationship and profile line that says a name the question asks
  about (its own capitalised words, and the words of recalled names it says whole; at most 40 lines), each with the
  sentence it was said in, read from its source messages in one read. The reader lists the lines about a different
  person or thing that only shares the name ("Pastor Daniel" when the question asks about Daniel Mensah, the canoe
  named after Auntie Esther), and only those leave; a line it cannot tell is kept. One call a question that names
  someone; no call when the question names no one, no adjudicator is registered, or the latency budget is spent; any
  failure, an unreadable reply included, leaves the context as it was. Live recall only (the as-of path does not judge
  lines). Off by default. Measured before it was built, as a replay on 24 stored runs it had never seen: questions
  passed 205 to 349 of 532, none newly failed, one needed fact lost. Then live, four runs of the harder who's-who test
  with the judge, each question recalled on the same store with the judge off and on: passed 57 to 79 of 112, more in
  every run, none newly failed, no needed fact lost, namesake facts shown 45 to 16. The scenario tool gains
  `--recall-line-judge` and `--paired-line-judge` (each question recalled twice on the same store, judge off and on,
  scored alike).
- **Fact ends naming a stored entity the writer was not shown, decided by the gated reader, opt-in** (LINK-FACT-ENDS).
  The store-aware writer is shown a bounded set of stored entities, so a fact naming a stored person it was not shown
  reached the store as text with no identity decision on that name. With
  `IdentityResolutionOptions.DecideStoredFactEnds`, the extraction stage looks up each fact end the message says whole,
  a proper name that is not the user and no mention of the turn: when exactly one live person, organisation or place of
  the owner holds that exact name (`IEntityRepository.FindLiveByNameAsync`), the end becomes a gated implied mention of
  it (`ExtractedEntityReference.FactEnd`), decided by the same reader as LINK-SLICE's candidates: only its "same"
  confirms, anything else drops the mention, never a new identity. A name whose words are all inside another candidate's
  longer name is refused before the reader (`gated_fact_end_contained`); a confirmed one carries `identity_fact_end`. At
  most four a turn. Off by default; the scenario tool's `--identity-fact-ends` turns it on. 16 new unit tests; its live
  measurement is registered and pending.
  Measured on v6 (6 December): 0.5 confirmed a run, under the 5 a run its test set; recorded as too small to matter and
  left opt-in.
- **The LongMemEval and TypedMemEval harness runs on AgentEval 1.0.0-rc.3** (AGENTEVAL-UPGRADE), the newest published
  release, up from 0.38.0-beta. Only `tools/AgentMemory.LongMemEval` references AgentEval; Microsoft.Extensions.AI
  11.0.0 now resolves inside that tool, while the libraries still target 10.10.1 (moving their floor is a separate
  step). It builds without a source change, and all six unit test projects pass (12,223 tests). Results from 0.38.0-beta
  and earlier stay comparable only where the corpus SHA-256 matches. A first paid check on rc.3 (one TypedMemEval
  Prospective question, seed 1) ran end to end and was answered right; the report stamps 1.0.0-rc.3.
- **The scenario tool paces its calls machine-wide** (`ProviderPace`): at most 120 calls a minute, 4 in flight, 4,000 an
  hour and 40,000 a UTC day (the day cap refuses; the others wait), and the first HTTP 429 or 403 pauses every tool on
  the machine for 60 seconds, doubling in a row up to 10 minutes, or for the provider's Retry-After when longer. Counts
  and the pause live in one folder (`AGENTMEMORY_PACE_DIR`, by default LocalAppData `AgentMemory/provider-pace`), so
  separate processes, including Python tools that follow the same file format, share them; the limits can be set with
  `AGENTMEMORY_PACE_PER_MINUTE`, `_PER_HOUR`, `_PER_DAY` and `_IN_FLIGHT`. Six new unit tests.
- **The scenario tool's bounded clients stop after 5 provider refusals in a row** (HTTP 429 or 403). They send no
  retries, so a provider that blocks the machine used to be met with a refused call after every turn, thousands in one
  run. Now nothing more is sent or reserved once five come in a row; a success resets the count, and a server error or
  a lost connection neither counts nor resets it. The run ends INCOMPLETE and its failure line names the refusals,
  not the call cap. Two new unit tests.

- **Gated candidates: the links today's guards refuse, decided by a reader shown the entity's own facts, opt-in**
  (LINK-SLICE). With `LlmExtractionOptions.MemoryWriterGatedCandidates`, the store-aware writer proposes, as
  `ExtractedEntityReference.Gated`, the fact ends that name exactly one shown stored person, organisation or place but
  are refused today (a one-word name not said in the shown turns, a shared name word, a naming act, an introduction as
  someone new, a relation the message describes it by, a quote without the name), a place at a fact end, and a shown
  stored name the message says while the reply is silent about it. Evidence-based identity never confirms one on the
  writer's word: one call on the identity adjudicator's seam (`IdentityAdjudicationRequest.VerdictReply`), shown the
  entity's own facts and the sentence it was first said in (`IdentityCandidate.KnownFacts`, `SourceTexts`, read by the
  existing candidate hydration), its namesakes among the candidates, the turns before and the message, answers same,
  different or unsure; only "same" confirms (reason `gated_link`), within the type policy and never into shared memory.
  Anything else is dropped as a refused implied reference is, and each refusal is counted by its reason
  (`identity.refused.<code>`). Measured before code on 166 stored runs and on four unseen conversations (a frozen model:
  261 links, 3 wrong), then live on six runs of five readable conversations against the same conversations with the
  option off: mentions under their right identity from 22-29% to 40-46%, utility at w = 10 up 0.09 on average (five
  runs of six better), the option's own links right 392 times and wrong 7. On the sealed who's-who v6 (two runs, both
  owners, against the same options off): mentions under their right identity from 33-34% to 45-49%, mentions linked
  from 44% to 57%, B-cubed F1 from 0.45 to 0.59, utility at w = 10 up 0.070 and 0.048 (level at w = 20); the option's own links right 302 times and wrong 7, and wrong merges from 4 to 11 a run (both owners), 4 of
  them begun by the option's own links. The scenario's questions: needed facts found level, about two questions of 28
  fewer passed. More recall reach at a priced cost in wrong merges, so off by default. The scenario tool turns it on
  with `--identity-gated-candidates`.

- **A stored person's full name said in a turn is a mention of them, opt-in** (ER-FULL-NAME). The store-aware writer is
  told a stored person needs no new entity, so a turn that said a shown person's full name and stored nothing about them
  left no mention. With `LlmExtractionOptions.MemoryWriterFullNameMentions`, a shown person whose exact name has two or
  more name words and is said whole in the message, where no other shown entity has that name and the reply does not
  mention them, is an implied reference to that person (`ExtractedEntityReference.FullName`), which identity keeps only
  when its checks confirm it (`writer_reference_full_name`; `memory.write.implied_full_name` on the writer's span). No
  model call. Replayed as built on every stored benchmark run before code: 530 right links and none wrong over 222
  owner-runs of five conversations. Off by default. The scenario tool turns it on with `--writer-full-name-mentions`.

- **A thing whose only candidate has its exact proper name joins it, opt-in** (ER-JOIN-EXACT). A mention left for
  review (after the exact and the approximate lookups) whose only candidate has its type and its exact name, a name with
  a capitalised word other than "The", "A", "An", "Of" or "And", is that candidate: confirmed with the reason
  `exact_name_sole_candidate`, with no model call. A second candidate of any name, a compatible but different type,
  incomplete evidence or a veto stops it. The rule is part of the identity policy, so the decision write's revalidation
  keeps such a join, and a rival written before the commit stops it there. Per type with
  `EntityIdentityPolicy.JoinSoleExactNameCandidate`; `IdentityResolutionOptions.JoinExactNameThings` sets it for
  things (OBJECT), in automatic mode too. Replayed on every stored benchmark run of four conversations before code, the
  rule joined things 140 times right and never wrong, events 16 and 0, places 126 and 2; on the main conversation of two
  paid runs of the sealed benchmark it joined 12 things that were left pending before and none wrong. Places are left
  out for their replay and events for a wrong join on those two runs. Off by default. The scenario tool turns it on with
  `--identity-join-exact-names`.

- **Drops the writer and identity made without a trace now leave a count on their span** (ER-YARD-TRACE). On the
  store-aware writer's span (`memory.write.store_aware`): `memory.write.removed.stored_thing_ref` and
  `memory.write.removed.stored_thing_name` (a line about a stored place or thing left out), `memory.write.unfixed_over_cap`
  (a correction past the operation cap), `memory.write.reply_without_json` and `memory.write.reply_cut_by_length`, and
  `memory.write.implied_refused.<reason>` for a fact end that names a shown stored entity but is not made an implied
  reference (`shared_name`, `no_quote`, `thing_or_place`, `no_proper_word`, `name_word_shared`,
  `one_word_not_said_before`, `naming_act`, `introduces_new`, `described`, `quote_lacks_name`). On the resolution span
  (`memory.extract.resolution`): `identity.implied_reference_refused`. A decision that joins the entity a writer offered
  (ER-REFUSE-TO-ASK) now says so (`writer_offered_joined`), whatever its review reason. The scenario tool's identity-kinds
  score adds the identity win analysis's yardstick (mentions under their one right identity, on every label and on the
  name-based labels, linked, mentions in a wrong merge, stray turns and whole-key B-cubed) and prints it for both owners.

- **A writer's reference turned away for its name can be offered to the identity adjudicator, opt-in**
  (ER-REFUSE-TO-ASK). The store-aware writer may say a mention is a stored entity it was shown, and its contract turns
  that reference away when the mention's text does not use the stored name ("Beatriz" for the stored Beatriz Molina).
  The mention then reached identity with no link to that entity; the names differ, so the name lookup seldom found it,
  and it became a new identity, a split. With `IdentityResolutionOptions.OfferRefusedWriterReferences` (off by default)
  identity adds that stored entity to the mention's candidates, held for review, so the adjudicator is asked about it.
  The reference alone never confirms anything: only the adjudicator's quoted "same" does, where the type policy allows
  contextual confirmation, as for any other candidate held for review. Cannot-link rules still refuse it, and a quoted
  "different" withdraws it. The writer now carries such a reference as `ExtractedEntityReference.Offered`, which
  identity treats as no reference while the option is off. Neo4j reads the offered entity by id, only within the
  query's owner scope and types, resolved to its current identity (`IdentityCandidateQuery.OfferedEntityIds`,
  `IdentityCandidateCapabilities.WriterOfferedLookup`, `IdentityCandidateSignals.WriterOffered`); with the option on, a
  backend without that lookup is refused by the capability check context-rooted review has. Runs can count
  `writer_reference_offered`, `writer_offered_candidate` and `writer_offered_cannot_link`. The scenario tool turns it on
  for the identity-writer arms with `--identity-offer-refused-references`.

- **Five identity guards removed** (ER-GUARD-PRUNE). An audit over 257 stored benchmark runs found that five guards fitted
  their own case or refused more right joins than wrong ones:
  - the writer contract's fuller-name refusal (a reference to a stored one-word name whose quote gives a fuller name);
  - `writer_reference_ambiguous` for a turn that names the person only by words another candidate holds;
  - the "also called" cue (`writer_reference_namesake_cue`);
  - the place-and-thing owner check (`contextual_same_owner_conflict`);
  - identity's reading of an apposition with an article, and of "next door" as a neighbour; recall's namesake filter
    no longer reads them either.
  The general cannot-link rules stay. Stored runs that carry these diagnostics still read as before.

- **Who's who, tier 1, as an open test** (IKB-open). `benchmarks/whos-who-tier1/` publishes the 134 scripted identity
  cases (14 kinds of things crossed with 10 situations) as `cases.json`, with a dependency-free Python scorer
  (`score.py`) any memory system can be judged by: for each mention, the identity it is stored under; each case right,
  split or merged. Two naive reference systems (`naive.py`) show what it catches: one identity per name gets 79 right
  with 55 wrong merges, one per name and type 83 with 42, which is exactly what the previous resolver recorded, case for
  case. The case file is the harness's own generator output, pinned by a unit test. MIT.

- **A doctor for hosts** (TOOL-doctor). `IMemoryDoctor.CheckAsync` (Neo4j) runs one read-only check of a host's own
  memory and `agentmemory doctor [--owner <id>] [--samples <n>]` prints it, each finding with its fix: the database
  round trip (median and 95th percentile of a one-statement read, and a warning when the store is more than 25 ms
  away), what each leg of memory runs at, three configuration traps in the host's own options (evidence-based
  identity with nothing that can confirm a repeat, recall waiting for its read note, no idle-connection check), and
  store health (the integrity rules, open identity proposals, and entities whose creation time is still stored as text,
  with the one-off conversion from the Upgrading note below). A check that cannot run says why; an unreachable
  database is the only reason the rest is skipped. It writes nothing. The command reads its own configuration's
  traps; a host checks its own by resolving `IMemoryDoctor`.

- **Recall for people takes two reads instead of three** (PEOPLE-READ-FEWER). The people a question names are the
  first three confirmed people among those who alone hold a name it says, so the confirmation is now read for those
  candidates only. `GetPersonNamesPageAsync` lists the owner's people with their names, counted to the bound of 1,000
  before any per-person work: an owner with that many people now stops at this read (it took two reads over 1,000
  people before). `GetNamedPersonDetailsAsync` takes the candidates in the question's order and returns the first
  three confirmed and their facts in one read. Both are new default members of `IFactRepository` and
  `ILongTermMemoryService`, with `PersonNamesPage` and `NamedPersonDetails`; their defaults use the existing reads,
  which stay. Who is named, and which facts come back, are unchanged.

- **The integrity check counts likely duplicate entities** (RM-311, after Neo4j agent-memory's stats query). The
  new warning `identity.likely-duplicates` of `IMemoryIntegrityService.CheckAsync` (and `agentmemory integrity`)
  counts, per owner and type, the pairs of live entities that are probably one thing: the same name once case,
  accents, punctuation and a leading "the" are folded; an alias that is the other's name; a one-word name of three
  letters or more that is a word of the other's ("Priya" and "Priya Nair"); or a token-sort ratio of 90 or more.
  Its examples are the first five pairs as `id ~ id (reason)`. Pairs an open identity proposal holds are left out
  (`CountPendingAsync` counts those). Pairs, not verdicts: nothing is merged or proposed, and a warning never fails
  the check.

- **How an identity came together, and why two are apart, can be read** (ER-EXPLAIN, after Senzing's "how" and
  "why not"). `IIdentityDecisionRepository.ListForEntityAsync(entityId, ownerId, limit)` reads, oldest first and in
  the exact owner scope, the decisions whose stored record names an entity: its own observation's, those confirmed
  into it, those proposing it and those offered it as a candidate. `IdentityExplanation.HowResolved(id, decisions)`
  lists the decisions that resolve to it with each one's match key, the key that started it and the open proposals
  that name it; `IdentityExplanation.WhySeparate(a, b, decisions)` gives one stable reason (`same`, `proposed`,
  `rejected-on-review`, `revoked-on-review`, `different`, `offered-not-chosen`, `never-offered`) with the decision
  behind it, its match key and the reason recorded for the candidate. Nothing is decided by them. Backends without
  the read throw `NotSupportedException` (a default interface member).

- **Every identity decision reads as a match key** (ER-EXPLAIN, after Senzing's match keys and AWS Entity
  Resolution's rule numbers). `IdentityMatchKey.For(decision)` gives one short, stable line of what decided it and what
  held it back: `same by writer-reference`, `possibly-same: ambiguous-name, uncertain`, `new: different`, computed from
  what the decision stores. It explains a decision in a review and lets decisions be counted by rule; nothing is
  decided by it. `IdentityMatchKey.For(status, review, diagnostics)` gives the same key from a stored row's parts. The
  scenario tool's identity-kinds report counts every decision by its match key and scores each join to an identity
  already holding a real thing by the rule that made it ("joins by match key"), so which rule gives the wrong merges
  is read from every run.

- **The identity review queue's size can be read** (IBP-10). `IIdentityDecisionRepository.CountPendingAsync(ownerId)`
  counts the owner's decisions that still hold open proposals, the size of `ListPendingAsync`'s queue, so a growing
  queue is seen without paging through it; a null owner counts shared decisions only. Backends without a queue throw
  `NotSupportedException` (a default interface member, so other implementations still compile). The MCP
  `memory_status` resource adds `openIdentityProposals`, a store-wide count like its other numbers.

- **The memory tiers line says when switched-on identity can confirm nothing** (IBP-7). With
  `IdentityResolutionOptions.Enabled = true` and no type that context may confirm and no identity keys, or such types
  but neither the store-aware writer nor an identity adjudicator, three mentions of a person were three people with no
  word of why. The identity tier now says `evidence-based (nothing can confirm a repeat: ...; each mention is stored as
  a new one, for review)`. Automatic mode is unchanged.

- **Merging extractors keys entities by name and type** (ER-UNION-KEY). The Union, Intersection and Confidence
  strategies keyed entities by name alone, so "Paris (PERSON)" from one extractor and "Paris (LOCATION)" from another,
  or both from one reply, became one entity with whichever type had the higher confidence. The key is now the name and
  the type, both without case or surrounding spaces ("paris " and "Location" still fold into "Paris" and
  "LOCATION"), as Neo4j's merge keys on name and type. Intersection now needs two extractors to agree on the type too.

- **A place or thing the turn gives to someone else is not confirmed as the stored one of another owner**
  (ER-THING-OWNER-GUARD, IBP-2's namesake guard). With `ConfirmPlacesAndThings` on, the adjudicator's "same" could
  join "Nick also lends out his old tinny" to the stored "user's tinny". Over 119 stored runs, every such verdict was
  wrong (16 of 16, all on one statement of the sealed who's-who v5). Now a place's or thing's "same" stays for review
  when the candidate's name has an owner and the turn being decided gives the thing's head word to another named
  person ("X's tinny", or "X ... his/her/their tinny" within the sentence). In the same runs no right verdict is held.
  The option stays off by default.

- **A person the turn names in full is not referred to a namesake known by the first name alone**
  (ER-FULLER-NAME-GUARD). On the who's-who v4 the writer referred "Our structural engineer on the clinic is Esi
  Quarcoo" to the stored friend "Esi", and "Kofi Fitter also services my Hilux" to the stored brother "Kofi". Across 40
  stored runs, that happened 3 times, and all 3 were wrong merges. The writer contract now refuses such a reference when
  all of these hold: the reference's own quote says the stored one-word name followed by another name word, not merely
  the turn (a turn may name both: "My brother Kofi ... met Kofi Fitter"); the stored person is not
  already known by that fuller name; and the turn names no rename or correction. The entity, and the facts whose own
  quote says the fuller name, keep it, so a person first met as "Ana" and later as "Ana Ruiz" is at worst a split, never
  a wrong merge.

- **A description in apposition tells a person apart from a stored namesake** (ER-APPOSITION-GUARD). On the
  who's-who v4 the writer was shown the stored office manager "Grace Addo". It put "Grace, the girl next door, babysits
  Ama" under her name in 6 of 36 runs, and in all six the two Graces then merged. The relation cue now reads an
  apposition with an article ("NAME, the|a|an ... ROLE"), as it reads "NAME, my ROLE", and it reads "next door" as a
  neighbour. A girl next door is not the office manager, so the facts keep the message's own name. Identity's
  writer-reference check reads the same cue.

- **A second name the turn gives a new entity is its alias** (ER-SAME-TURN-ALIAS). "Our captain is Ebenezer, but
  everybody calls him Ebo" was written by the store-aware writer as two people in 9 of 12 runs of the who's-who v4, so
  the captain split from his first turn on. Now, when one reply adds two entities of one type, neither referring to a
  stored one, and the turn gives one name as the other's second name, they become one entity carrying the second
  name as an alias. The turn can say this with "everybody calls him", "for short", "known as", "nicknamed" or "goes
  by". Event-identity mode only.

- **Places and things may be confirmed by the identity adjudicator, opt-in** (IBP-2, first step).
  `IdentityResolutionOptions.ConfirmPlacesAndThings` is off by default. It was on by default for a day, and then turned
  off again: in a second harm check two wrong merges began on a place and a thing the adjudicator confirmed on the
  sealed who's-who v5, where IBP-2's own check had none. Places and things need a namesake guard before they are
  confirmable by default. When set, the conversational policy set, and
  automatic mode, let the adjudicator's quoted "same" confirm a LOCATION or an OBJECT, as it already does for people,
  organisations and events. Without it, such a "same" stays a proposal for review: "Akosombo cloth" stays apart from
  the stored Akosombo wax print, the same thing. No context-rooted review is added for these types. The store-aware
  writer's references to a stored place or thing are still left out, because namesake things (a town and a fabric
  brand called Akosombo) need a guard first. The scenario tool follows the library's default and turns it on with
  `--identity-confirm-places-things`.

- **A rename the writer proposes is accepted in more of the ways people say it** (ER-RENAME-CUE). On the who's-who v4
  the writer referred each rename to the stored entity with its new name, and the writer contract refused all three as
  a name mismatch, so each became a new identity. The examples were a name after a wedding, a firm that "will be called"
  something from January, and a project reopening under another name. The contract now also reads these as rename cues:
  "will be called", "will be named", "will be known as", "going to be called", a marriage, and "opens as". An
  organisation's or an event's explicit rename may name it by a role ("our firm") when the new name keeps a word of the
  old one. A person still needs a word of the old name said, so "our new intern is called Ana Vidal" renames no stored
  Ana Ruiz.
  - *A rename split across the turn.* "Esi Quaye got married on Saturday, so her emails are signed Esi Arthur now" was
    refused in 15 of 16 runs. The writer's reference quoted only the second half, while the cue and the stored name sat
    in the half it quoted for a fact. A strong rename cue and a word of the stored name may now come from anywhere in the
    turn, as long as the new name is in the reference's own quote. The strong cues are a renaming, a new name, "now
    called", "will be called", a marriage and "opens as". The weak ones ("not", "actually", a spelling, "correction")
    still count only inside the quote.
  - *The old name may be another name the entity is shown with.* After the correction "it is Esi Quaye, not Esi
    Quarcoo", the engineer was shown as "Esi Quarcoo, also called Esi Quaye". The turn's "Quaye" was therefore no word
    of the stored name, and her rename was still refused. A word of any name the stored entity is shown as also called
    by now counts as the old name.

- **A document referred to by what it is becomes a thing of its own** (WRITER-DOCUMENTS-V4). In event-identity mode the
  writer folded a document named by what it is for ("our tender for the library", "the building permit application")
  into a fact about its owner, so on the who's-who v4 none of its three documents was ever stored (14 of 18 missed over
  six runs). The writer's rules now say that a document, form, bid or application the message refers to by what it is
  and what it is for is a THING of its own even with no title, named with the words that pin it down, and that two
  owners' documents are two entities.

- **A fact that names a stored person by the stored name is bound to that person** (ER-BIND-REMENTIONS).
  - *The gap.* The store-aware writer is told that a stored entity needs no new entity: its facts use the stored name.
    So a person met before and named again ("Adwoa has three weddings to cater this month") got a fact with the name as
    text, and no identity decision bound it to Adwoa. On the who's-who v4, 116 to 129 of the key's 217 mentions were kept
    only in such facts.
  - *The change.* In event-identity mode, a fact whose subject or object is exactly the name of one stored person or
    organisation the writer was shown now gives that entity a reference in the fact's own quoted words. These are the
    guards connection ends already had: no namesake the reply names apart, no person the message describes by a relation
    ("my neighbour Tomás"), and no thing or place. The reference is marked `ExtractedEntityReference.Implied`.
  - *Guards for implied references.* A name of two or more capitalised words ("Kofi Fitter") is referred to only when no
    other entity shown or named in the reply holds one of its words. A one-word name ("Adwoa", "Rocky") is referred to
    only when the stored entity was already named in the turns the writer sees, and not after a naming act for that
    name there ("named it Esther", "called it", "named after", "also called"). Two earlier versions were measured and
    reverted. The first merged one-word namesakes (two teams called the Eagles; an aunt and the canoe named after her).
    The second, two-word names only, bound too few mentions to move coverage.
  - *A new namesake in the window* (ER-IMPLIED-NEW-NAMESAKE). A one-word name is not referred to when a turn the writer
    sees introduces it as someone new: "We have a new intern, Akosua", "a mechanic called Kofi", "another Tomás", "our
    new goalkeeper Tomás". The exception is the turn the stored entity was written from. On the who's-who v4, "Akosua
    redrew all the clinic elevations" had been bound to the stored sister the turn after the intern was introduced.
  - *The checks.* Evidence-based identity checks it as it checks the writer's own references. A confirmation is kept
    (`writer_reference_implied`) and binds the turn's facts that name the entity. Anything else is dropped before the
    adjudicator and before persistence, so the turn ends as it did before: no proposal and no model call.

- **The identity adjudicator sees the turns already bound to each candidate** (ER-ADJUDICATOR-BOUND-SOURCES).
  - *The problem.* A confirmed mention adds no source to the identity it joins, so the adjudicator saw each candidate
    only through the turn it was first stored from. On the who's-who v4, "so Esi has finally won their argument" about
    Woodin fabric stayed uncertain between the two stored Esis. "Esi swears by Woodin instead", said and bound to the
    friend 66 turns before, never reached it.
  - *The change.* The Neo4j candidate query also returns the source messages of the candidate's live bound facts,
    newest first, at most four, as `IdentityCandidate.BoundSourceIds`. The adjudicator loads up to three of them per
    candidate through the owner-scoped source capability, within the existing 32-source and byte budgets, and lists them
    under that candidate's `sourceIds`.

- **The identity adjudicator sees what each candidate is, and its "none of these" is read** (ER-ADJUDICATOR-EVIDENCE).
  - *What each candidate is.* The adjudicator was shown each candidate's id, name, type, description and source ids, but
    not the phrases its own facts and sources say it is. The candidates already carried those phrases (`KnownAs`, such as
    "is the office manager"), for the check on the writer's reference. They now go into the adjudicator's data as
    `knownAs`, at most eight phrases of 160 characters each. On the who's-who v4, the office manager Grace had been
    confirmed for "Grace is seventeen and learning to drive" with nothing beside the name to say what each Grace was.
  - *"None of these."* About one adjudication in four was refused as invalid. A v4 run's 28 requests, sent again, showed
    why: all 8 refused replies were `different` with no candidate and quotes that checked out. That answer is now read as
    different from every candidate offered, under the rule for a single `different`: nominations offered only by context
    leave no proposal, and same-name candidates stay for review (`contextual_different_from_all`). A `same` must still name
    its candidate, and no verdict without a candidate is stored as evidence. An identical second ask was tried and
    withdrawn: at temperature 0, 27 of the 28 replays gave the same verdict.

- **One batch decides what the same turns decide one after the other** (ILC-14, the ILCS cell CROSS-01 same-batch, now
  verified). Mentions planned in one extraction cannot see each other, because nothing is written yet. When the decision is
  written, a mention is now checked against the observations written just before it in the same extraction. If the
  deterministic policy confirms one of them (a host-verified key or alias), the mention joins it
  (`identity_confirmed_in_batch`), as it would a turn later. Before, two records sharing a verified key in one bulk import
  became an open proposal. A shared name alone still leaves a proposal for review, so two identical mentions in one turn stay
  two identities with a proposal between them, as in 2.2.0. Only observations of the extraction's own source turns that the
  plan could not see qualify. Evidence written by anyone else between planning and commit can still only veto. The paid
  who's-who sets are unaffected: in eight runs our extractor never named one thing twice in a turn. No Identity Kinds tier 1
  row moved.

- **Names that say they are different things are never offered for review** (ER-CANNOT-LINK, the entity study's R14):
  evidence-based identity rejects a candidate, whatever its fuzzy or semantic score, when both names carry numbers (digits,
  or roman II to XVI) and neither's are among the other's ("invoice batch 6" and "invoice batch 1", 0.93 fuzzy), both name
  a month with none in common, the words differ only by a negation ("non-smoking room"), or one name is two letters or
  fewer, not the same letters and not a whole word of the other ("Al" and "Ali"). Rejected, it cannot be confirmed by the
  writer's reference or the adjudicator either; a host-verified key, or an alias equal to the mention, still decides. A
  prefix is not a reason ("Priya" for "Priya Nair", "Kansas" and "Kansas City" stay reviewable). On the Identity Kinds tier
  1, the six numbered filler batches of each S02-later case are no longer proposed to each other: 70 fewer open proposals in
  each identity arm (247 to 177, 214 to 144), no verdict moved (baseline version 4).

- **Two ways a writer's reference merged namesakes are closed** (IDENTITY-THING-NAMESAKES; traced in the sealed who's-who
  v4, where the writer's reference made 9 of the 10 confirmations into a wrong identity):
  - *A rediscovered exact candidate no longer takes a namesake's slot.* The approximate routes find the exact candidates
    again, often first, and each such hit used one of their few slots: "Adom delivered the last load of blocks" found the
    stored caterer twice, the supplier also called Adom was never offered, and the writer's reference to the caterer was
    confirmed. The routes are now asked for as many more as the exact lookup found (never more than `MaxCandidates` in all),
    and no more than the remaining slots are added; with the namesake offered, a bare name another candidate's name holds
    keeps the writer's guess for review.
  - *A turn that says the name is shared does not confirm it.* "Our team is also called the Eagles" was referred to the one
    Eagles stored, and every later mention of either team went to it. When the turn says something is (was) also called or
    also named the very name the writer matched, the reference is kept for review (`writer_reference_namesake_cue`). An alias
    ("the Eagles, also called the Birds"; "Roberto is also called Bob") names something else and still confirms.

- **Identity's near-name candidates are this owner's, however many others share the store** (ER-OWNER-CROWDING): the
  fuzzy and semantic routes take a pool of eight times the candidate limit (32 by default) from the store-wide full-text and
  vector indexes and keep this owner's, of the mention's type, only afterwards. In a store shared by many owners, or one
  owner's many entities of other types, the pool filled with entities this owner can never be resolved to, and its own
  near-names were not proposed at all. Each route now also reports the pool's size, and when the pool came back full with
  fewer than the limit visible, scores the scope's own entities directly in the same query (by `entity_owner_idx`, and the
  shared ones by `owner_key = '*'`): bounded by that scope's data, no extra round trip, and only when the pool was crowded.
  The lexical scan matches the name's words whole and case-insensitively in the name or description, as the full-text index
  splits them (an inner apostrophe aside). Measured on the Identity Kinds tier 1 (134 scripted cases, no model): with another
  arm's records left in the store, the rules arm's open proposals fell from 236 to 204 and the writer arm's from 197 to 172;
  now an arm run beside its own earlier records gives every identity row unchanged. Alone, where an arm's 134 owners had
  crowded each other, rules propose 247 (from 236) and writer 214 (from 197), in 13 rows named again after six unrelated
  turns; no verdict moves and no wrong merge appears (tier 1 baseline version 3). On a store of 3,000 other owners' namesakes
  each route reads about 230 database hits, the owner's half by two index seeks. Wall time on tier 1 is not yet measured
  cleanly (the arms took longer, on a loaded machine, with more proposals to make).

- **The memory gate keeps whoever has answered by its deadline** (GATE-DEADLINE-WHOEVER): the judges are still asked at
  once, but `MemoryGateOptions.Timeout` is no longer all or nothing. At the deadline each memory type is judged by the
  judges that answered it in time (both blended, or one alone), a type no judge answered in time takes the similarity
  floor's memories of that type, and only when no judge answered at all is the whole recall the floor. Before, a judge
  still working at the deadline sent everything to the floor, discarding the other judge's finished answer. A judge that
  answers alone can be held to its own bar, `SystemOneEndpoint.Threshold` (Laya was measured alone at 0.01; JEV and the
  pair at 0.23). A late judge is no longer counted toward the cool-down. New: `MemoryGateDecision.Thresholds` and `Late`,
  `MemoryGateTrace.LateJudges` and `FloorTypes`, span attributes `memory.gate.late` and `memory.gate.floor_types`. A
  custom `IMemoryGate` is unchanged: cancelled at the deadline, the floor.

- **`LlmExtractionOptions.MemoryWriterRequireQuotes` (opt-in, default off):** the store-aware writer drops an add, replace or
  correct without a quote of the message (under the identity contract it is sent back once), and a confirm whose quote is
  not in the message. Measured before any default change (WRITER-QUOTES-REQUIRED): on GLM-5.3-Flash the writer quoted 1,351
  of 1,352 writes, with or without the contract, so the default stays off; it is there for a host whose model omits quotes.
  The scenario tool's `--writer-require-quotes` turns it on for every graph arm.

- **Owners' identity ingestions no longer all wait on one shared lock** (review of main, identity-4, second half): an owner
  ingestion that included shared memory held the single shared identity scope lock to commit, so every owner's ingestion
  waited on every other's. It now holds its owner's scope and takes the shared one only when a decision involves a shared
  entity (a shared candidate found, a shared target re-read), so those decisions are still serialized with shared writers.
  Eight owners ingesting at once took 4.7–6.4 s for 48 ingestions, and now take 1.9–2.7 s, as fast as with shared memory left out.

- **Packs: erasures, imports, removals and expiry hold in the cases the review found open** (review of main, extensibility):
  - *An erasure reaches a record of a type the current version no longer declares* (extensibility-0): a later version that
    dropped a type keeps its records as history, and an erasure naming one deleted nothing and left no tombstone.
  - *Two imports of one pack run one at a time* (extensibility-1): each whole-pack import, removal or erasure takes the pack's
    lock before it reads what the pack holds. Before, a second import read the live records before the first committed, and
    both versions' records could stay live.
  - *The same signed pack reached by two routes at different priorities is held by each* (extensibility-2, R-HOST-067): a
    nested family, a member priority or the pack also on its own was refused as "already added". It takes the lowest priority
    of the routes that hold it, whatever their order. Other content under the same id is still refused.
  - *A snapshot pack's records leave the host once it expires* (extensibility-3): `UsePackPolicy`, the host's declaration of a
    snapshot pack, now holds the pack's end (its validUntil or its signing key's), and no view or walk offers its records after
    it, as `ampack serve` already did.
  - *Removing a pack by a manifest whose types the store never held closes the version it holds* (extensibility-4), read
    from the namespace ledger as a removal by id; it reported success and closed nothing.
  - *A definition pack's publisher cannot erase what the host built* (extensibility-5): a definition pack carries no records,
    so its erasures are not held; a host-built snapshot record under its id was hidden from every view and walk.
  - *An upgrade that changed no record still refuses an older version* (extensibility-6): the store's version is the higher
    of its records' stamps and the version last imported, so an import between the two needs `allowDowngrade`.
- **Packs: a ledger's revocation freshness, inspect and the gate's judges are bounded as the review asked** (review of main, packs):
  - *A pack loaded beside its host's ledger is valid no longer than the ledger's revocation list* (packs-0): its validity was
    read from the trust alone, so with the list kept only in the ledger the pack stayed served after the list went stale, and a
    later revocation of it was not looked for. The same for sets and families.
  - *`ampack inspect` bounds what nobody verified before reading it* (packs-1): listing a pack's vectors parsed every record
    line with no bound; it now refuses oversized content first, as lint, diff and scan do (the rule registry names the door).
  - *Every memory-gate judge answer has a byte bound* (packs-2): the gate's own judge client read answers whole; a client now
    reads at most 1 MiB unless its caller names another bound (the applicability judge keeps its 128 KiB).
- **Behaviour change, module ingestion test:** since conversations belong to the owner who writes them (RVW-ERASE-CONVERSATIONS),
  a native host's turn under an owner is a source of that owner's module records even without an explicit
  `AddConversationAsync`; the integration test that pinned the earlier refusal now pins the adoption.

- **The store-aware writer no longer loses turns without a trace** (review of main, writer):
  - *A reply in another shape is read as the answer, or asked again* (writer-1): a bare list of operations, `Ops` or
    `operations`, or one operation object are read as the answer; `{}` is an empty one; any other shape is no answer, so
    the writer asks again and can fall back. Before, a reply without an `ops` list was a successful empty answer: the
    turn stored nothing, with no retry, log or outcome.
  - *An extractor's provider failure is a Failed outcome* (writer-2): `ExtractorBase` keeps returning an empty list to
    its direct callers, but the extraction stage now sees the exception, records it, and stops under `FailFast`; a
    per-kind extraction that failed (or a writer fallback to it) read as a successful turn that stored nothing.
  - *A quote that is not in the message is not "fixed" by dropping it* (writer-3): under the identity contract, an
    operation dropped for its quote and sent back with an empty quote was accepted and the unsupported memory written.
  - *A connection not written as "A -[RELATION]-> B" is not thrown away silently* (writer-4): kept as the fact it states
    when it is one ("Ana | sister of | user"), otherwise reported (`RelationshipFormatInvalid`).
  - *A re-assertion without a quote drops the earlier message's quote offsets* (writer-5), which pointed into the wrong
    message once the fact's sources were replaced.
  - *A replacement whose target was not shown is named* (writer-6): written as an addition, as before, with a warning and
    a span tag (`memory.write.replacement_unresolved`) instead of nothing.

- **Storage fixes from the review of main** (storage):
  - *A restated fact in other casing no longer writes its whole batch twice* (storage-2): the fused batch returns the
    stored node with its stored text, and persistence matched results on the raw text, so "user | likes | coffee"
    against a stored "User | likes | Coffee" went missing and every fact of the batch was replayed through the item
    path. Results are matched on the store's canonical key.
  - *A revived decayed fact is no longer marked as decayed* (storage-3): a restatement cleared `invalidated_at` but kept
    `invalidated_reason = 'decay'`, so a later forget or plain supersede read as decayed and legible forgetting said the
    system "used to know" it. All three fact upserts clear the reason with the date.
  - *Dreaming's unsaid-preference check sees the earlier turns* (storage-4): it read `Message.created_at`, which no
    message has (they carry `timestamp`), so the model judged each preference's source sentence with no context and the
    request was dated now.
  - *The writer finds preferences that name a person* (storage-5): `FindMentioning` read `preference_text`, which no
    preference has, and always returned nothing.
  - *GraphRAG's owner-scoped walk checks the edges too* (storage-6): an edge carries its owner, so another owner's
    association between two shared entities is no longer walked; invalidated or merged-away nodes and invalidated edges
    are not walked; a message seeds a scoped walk only when its conversation is the owner's.
  - *The decay prune works a batch per transaction* (storage-7), 2,000 nodes at a time, as the owner erase does, so a
    first prune after months or a hard prune of a large store is never one transaction.

- **Agent Framework and MCP host fixes from the review of main** (hosts):
  - *Users of one agent no longer share a memory session* (hosts-2). Without a session id the providers used the agent's
    id as the session, so every user of one agent instance had the others' recent turns replayed into their requests.
    The fallback is now the agent's id qualified by the owner (`agentId:userId`). Behaviour change: a host that relied on
    the bare agent id with a user id set reads a new, per-user session.
  - *A caller's message id cannot pull in another conversation's message* (hosts-3). Client ids such as "1", "2" were
    global keys: a colliding id linked the other conversation's message into this one, overwrote its vector and handed
    its text back as this turn's. Such a message is now written under its id qualified by its conversation
    (`id@conversation`), in the single, batch and optimized batch writes alike; every component writing it still
    converges on one node. Ids may contain `@`, so another conversation can already hold the qualified id itself; such
    a write is refused (`UnauthorizedAccessException`, a batch whole) and that conversation's message is left as it was.
  - *The location search no longer logs the point searched*: its debug line keeps the radius and the owner only.
  - *The providers keep the owner the host set around the run* (hosts-4). Under the documented
    `using (ownerContext.BeginOwnerScope(userId)) { await agent.RunAsync(...) }`, a session without a user id replaced
    that owner with none: recall read every owner's memory and the turn was stored as shared. `MemoryOwnerScopingAgent`
    still makes the session the authority (a session without an owner clears it).
  - *`memory_search` and `memory_recall_as_of` hold `maxResults` to 1..100 per section* (hosts-5); the vector over-fetch
    arithmetic saturates instead of overflowing.
  - *The MCP add tools refuse a confidence outside 0..1* (hosts-6): `memory_add_entity`, `memory_add_fact`,
    `memory_add_preference` and `memory_create_relationship` return an error instead of storing 1000000.
  - *A failed native open leaves no context behind* (hosts-9): the context is published only after its writer starts.
  - *Coding mode's review tools answer only the review folder's project* (hosts-7): `review_list` and `review_decide`
    were not bound to the caller's project, so another project's token on the same host read and decided its
    proposals. `modules.reviewProject` names the project (optional when the host serves one); a host with several
    projects and a review folder must set it.
  - *NAMS reasoning steps come back escaped, delimited and flagged* (hosts-8): `nams_list_reasoning_steps` and
    `nams_reasoning_trace` returned recorded reasoning, action and result text verbatim; they now get the
    `<untrusted_tool_content>` delimiting and instruction-like flag the tool calls' input and output already had.

- **Evidence-based identity's exact lookup reads by index, not by scanning the store** (review of main, identity-4).
  Every mention's exact lookup (by name, calendar key, key assertion or alias assertion), run at planning, at
  revalidation and on replay, was one WHERE no index could serve: with shared memory included (the default) the planner
  scanned every Entity in the store each time. Each way of naming is now its own index-backed branch, with visibility and
  type checked on what they find; the same entities come back.

- **An extraction with no owner reads shared memory only** (review of main, identity-3). A write that names no owner
  is stored as shared; under the default `SingleTenant` (and `WarnOnUnscoped`) isolation it nevertheless read with the
  Global scope, so entity resolution could match another owner's private entity and write the shared message's aliases
  and sources onto it (and supersession and deduplication saw every owner's facts). It now reads shared-only, as a
  `ShareWithEveryone` request and the evidence-based identity path already did (G-15). A store whose memories all
  have no owner sees no change.
- **A model's "same" verdict no longer binds an owner's mention to shared knowledge** (review of main, identity-6).
  With evidence-based identity and contextual confirmation on (PERSON, ORGANIZATION and EVENT under the
  conversational policies), the assessor's verdict could confirm a person's mention as a shared entity on the strength
  of that entity's own source text, which anyone who writes shared memory controls and which can address the assessor.
  Such a verdict now leaves the proposal for review (`contextual_same_shared_requires_review`), the boundary the
  previous resolver keeps (36.3); the owner's own candidates are confirmed on context as before.

- **An explicit supersession needs a winner that meets a bar** (threat TT-13). `SupersedeFactAsync`,
  `SupersedePreferenceAsync` and the MCP tool `memory_supersede` refuse, with the new `MemorySupersessionRefusedException`
  (the tool returns `superseded: false` and `refused` with the reason), when the winner has no source message and the
  memory it would replace was extracted from a conversation, or when the winner's confidence is below
  `LongTermMemoryOptions.SupersessionConfidenceFloor` (default 0.7) and below the loser's. Ordinary corrections from
  extraction pass; the host can lower the bar (`SupersessionConfidenceFloor = 0`, `RequireSourcedWinnerForSourcedLoser =
  false`). The extraction pipeline's own supersession and the operator CLI's `supersede` are unchanged. Behaviour change:
  a caller that superseded a stronger memory with a weaker or unsourced one now gets the exception.

- **A generated embedding with the wrong length or a NaN or infinite value is not stored** (threat TT-09). The
  embedding orchestrator checks every vector the generator returns against the store's configured dimensions
  (`Neo4jOptions.EmbeddingDimensions`) and for finite values; one that fails counts as a failed embedding: the memory is
  stored without a vector (as when the generator throws), a warning is logged once per call, and nothing is cached.
  Before, a misbehaving generator's vectors reached Neo4j, where the vector index ignored a wrong-length one and a NaN
  broke similarity.

- **Extracted facts, preferences, relationships and entity names pass length caps and content checks before they are
  stored** (threats TT-05 and TT-06). An item with an empty required field (a fact's subject, predicate or object; a
  preference's text; a relationship's endpoints or type), a field over its cap, a control character (tab and line
  breaks aside) or a broken surrogate pair is skipped with a Validation outcome (`MEMORY_FACT_VALIDATION_FAILED`,
  `MEMORY_PREFERENCE_VALIDATION_FAILED`, `MEMORY_RELATIONSHIP_VALIDATION_FAILED`, or the existing entity code) instead of
  stored; the stage result's raw lists still show what the model returned. The caps are configurable
  (`ExtractionOptions.ItemValidation`, `EntityValidationOptions.MaxNameLength`; 0 turns one off) and sit well above
  real output: the longest values in 151,632 facts, 36,217 preferences, 62,656 entities and 41,514 relationships
  extracted in the LongMemEval and HaluMem runs were 377 characters for a fact object (566 in a DemoBrain store), 293
  for a preference, 100 for an entity name and 153 for a relationship description; the defaults are 2,000, 2,000, 200
  and 2,000. Behaviour change: an item with an empty required field, which real extraction returns now and then (96
  empty predicates in those 151,632 facts), is no longer stored.

- **Conversations written before owners were stamped can get their owner back** (`agentmemory owner
  backfill-conversations [--apply]`, `Neo4jConversationOwnerBackfill`). Message writes now stamp the conversation's owner,
  but older conversations have none, so the owner erase (which finds an owner's messages through their conversation)
  missed them and an owner-scoped MCP caller no longer saw them. The backfill gives such a conversation the owner of the
  memories extracted from its messages when they all belong to one owner; a conversation with no owned memory, or with
  several owners, is left without one and listed. A dry run unless `--apply`; a conversation that has an owner is never
  touched, so it is safe to run again.

- **Module selection can interleave packs when no judge decides** (`ModuleSelectionOptions.InterleaveContributorsWithoutJudge`,
  off by default). Without a judge's decision, kept items follow contributor (pack priority) order, so the first packs fill
  `MaxItems` and a later pack's best item never reaches the prompt: in the co-speaker evaluation (seven packs, eight items)
  the sixth pack was kept 0 times in 15 questions about it. Interleaving keeps every pack's first item, then every second
  item, each round in priority order; a judge's decision still orders by its scores. Measured on the co-speaker's 75
  questions with the similarity floor: the right pack answered 60 of 60 (0 of 15 for the starved pack before), against 57
  of 60 with the online judge, at p90 1.7 s to the first words instead of 3.3 s.

- **Fixed: the default entity resolver no longer folds a near name of another kind into a stored entity.** A fuzzy or
  semantic match between `SameAsThreshold` (0.85) and `AutoMergeThreshold` (0.95) resolved to the stored entity with no
  alias and no link (the SAME_AS relationship the option described was never written), so "Australia" (0.875 against
  "Austria") or "Slovakia Telecom" became the stored one and their facts went with it. For every kind but a person, such a
  match now stays a separate entity; `FindPotentialDuplicatesAsync` still lists the pair. Persons keep their given-name
  guard, and exact and partial-name matches resolve as before. **Behaviour change** for stores without evidence-based
  identity: a near-spelling of a place or organisation (a typo below 0.95) is now a new entity rather than the stored one.

- **Fixed: an identity review can no longer hide facts silently (evidence-based identity).** When a mention stayed an
  open proposal, its observation was stored as an entity, and later mentions could be confirmed into it. Confirming the
  first mention into another entity then hid that observation from identity lookups and people recall, with the later
  mentions' facts still bound to it. `IIdentityDecisionRepository.ReviewAsync` now refuses such a review before writing
  anything, naming the decisions confirmed into the observation; the host reviews or revokes those first.

- **Fixed: recall no longer brings back forgotten, superseded or merged preferences and entities.** When an owner-scoped
  vector search and its widening return nothing, the preference and entity paths score the owner's own rows directly;
  that scan filtered the owner only, so a forgotten (`invalidated_at`) or merged (`merged_into`) item was recalled, and a
  single row embedded at another width (after an embedding-model change) made the whole search fail. It now applies what
  the fact fallback applies (live rows only, the query's width only; shared entities by the indexed `owner_key`).
  Merging an entity sets `merged_into` but not `invalidated_at`, so the indexed entity search now leaves merged entities
  out as well.

- **Fixed: multi-session batch extraction never puts two owners' sessions in one prompt.** Each extracted item is filed
  under the session the model names and saved as that session's owner's, so a batch holding two owners' sessions could
  put one person's words in another person's memory when the model mis-filed an item or a message wrote its own session
  tag. `IMultiSessionUnifiedMemoryExtractor.Plan` and `ExtractAsync` now batch each owner's sessions apart (a
  `ShareWithEveryone` request is its own owner), keeping each owner's order; and a `source_session` tag inside a
  message or a role is neutralised before the prompt (its bracket becomes `‹`). A host that batches many owners at once
  makes one call per owner's batch instead of fewer mixed ones. Opt-in path (`UseUnifiedExtraction` with
  `UseMultiSessionBatchExtraction`).

- **Fixed: `MemoryOwnerScopingAgent` keeps the owner for the whole streamed run.** In `RunStreamingAsync` the owner and
  store scopes were begun once inside an async iterator, which resumes in its caller's context at every step, so after
  the first streamed update they were gone: a tool the model asked for after writing some text (run while the caller
  enumerates) recalled across owners and wrote to shared memory. Every step of the inner stream now runs inside the
  scopes; the caller's own context is untouched between updates. `RunAsync` was not affected.

- **Fixed: the HTTP MCP host refuses requests not addressed to it.** It has no authentication and is meant for localhost,
  but it checked neither `Host` nor `Origin`, so a web page could reach a local server through DNS rebinding (its own
  domain resolved to 127.0.0.1). A request now passes only when its `Host`, and its `Origin` when it has one, names
  `localhost`, `127.0.0.1`, `::1`, the host in `--url`, or a host named in the new `--allowed-hosts`
  (`AGENT_MEMORY_MCP_ALLOWED_HOSTS`); any other gets 403. Ports are not compared. **Behaviour change** for a server
  reached through a proxy or a container network by another name: add that name to `--allowed-hosts`.

- **Fixed: erasing an owner now erases their conversations and messages.** A conversation was stamped with its owner only by
  `IShortTermMemoryService.AddConversationAsync`, which no host path calls, so `IMemoryOwnerDataService.EraseAsync` left
  every message the Agent Framework providers or the MCP server saved, and still reported success. A message saved while an
  owner is in scope (`IWritableMemoryOwnerContext.BeginOwnerScope`, as the providers do) now creates its conversation for
  that owner, or adopts it when it has none; a message for one owner into a conversation another owner holds is refused
  with `UnauthorizedAccessException`, and nothing of that write is stored. A save with no owner is unchanged.
  - **MCP.** `memory_store_message` takes an optional `userId` (and a pinned owner applies to it). With an owner named per
    call and no session, the default session is that owner's (`default:<userId>`), so two owners using the defaults do not
    meet in one conversation. A write into another owner's conversation is an MCP error that says so.
  - **Behaviour change (MCP).** `memory_get_conversation`, `memory_list_sessions` and the `memory://conversations` resource
    no longer show a scoped caller a conversation with no owner. A conversation is one person's dialogue, not shared
    knowledge; before this fix every conversation an owned host wrote had no owner, so they were shown to every scoped
    caller. A conversation written before this release is adopted by the first owner who writes to it again; until then a
    scoped caller does not see it, and the owner erase does not remove it (erase such conversations by id, or wait for the
    owner backfill planned next).
- Add private speech profile setup, live diagnostics and optional in-process canary warm-up to the Python AgentMemory MDS adapter.
- Add optional embedding keep-warm requests for the lifetime of the docked speech provider.

- The coding packs link across layers (CO-2b, the coding ontology's slice 1, from the design the owner approved on 22 Nov
  2026). A link is stored by the pack whose source says it: a requirement that names its parent decomposes it
  (`INTENT_DECOMPOSES`, read from `(parent: REQ-1)` on the child's line); a test validates the requirement its own
  attributes name (`CODEMAP_VALIDATES`, from `[Trait("Requirement", "REQ-12")]`, NUnit `[Property]` or MSTest
  `[TestProperty]`, on the method or its class); a decision addresses the requirements its `Addresses:` line or its
  decision drivers name (`DECISIONS_ADDRESSES`); a work item implements the requirements given as
  `WorkLedgerOptions.Requirements` that its own id, its title or its `implements` field name (`WORK_IMPLEMENTS`). A link to
  a requirement the intent pack does not hold is left out and counted, as before.
  - **Composition change.** The code map (0.1.1), decisions (0.1.1) and work (0.1.2) packs now depend on the intent pack
    (0.1.1), which lists them in `containableBy`: a host that composes one of them on its own adds `IntentPack` too, and a
    snapshot of one names `IntentPack.Manifest` in `Dependencies` (`CodeMapBuilder`, `DecisionsReader` and the work readers
    do; `LoadedPack.ToSnapshot` callers pass it). The code map's declarations changed, so a host that requires a trial of it
    switches it off until it is trialled again.
  - The Coding composite (0.1.1) adds intent (priority 50, after the members a host had) and architecture (starts off until
    it has links of its own); decisions, work and the code map contain intent. Its layer order, from why to what (intent,
    decisions, architecture, work, code), is declared in code with the new `CompositeMembers.Layers(...)` (`CodingPack.Layers`)
    until the pack format carries it; a host has one.
  - A walk labels each hop between two layers: `ContextItemProvenance.ViaMeaning` is `TraversalMeaning.Why` (to an earlier
    layer) or `What` (to a later one), null within a layer. It is data beside the reason: reason paths, scores, ranks and order
    do not change (R-WALK-066). The new relations are walked both ways, so a walk from a file reaches the requirement its test
    validates (`Store.cs → StoreTests.Remove declared in it → validates REQ-12`); with no requirement links in the store it
    reaches nothing new and spends at most one more read a hop. Latency not measured.
  - Additive: `WorkLedgerReader.Read(..., WorkLedgerOptions)`, `WorkLedgerOptions`, `WorkCommitIds` (a commit may name its
    ledger ids anywhere in its subject, as whole tokens), `CodeMapBuilder.AddValidates`, the relation constants.
  - The CLI reads a task ledger as intent (CO-2d, the owner's test bed choice (b)): `intent scan|import --ledger <tasks.json>`
    makes each row a requirement whose statement is its task and the owner's words about it (its progress stays on its work
    item), and `work scan|import --ledger <tasks.json> --root <repo> --ledger-as-intent` makes each item implement its own
    row. The ledger-specific reading stays in the tool.

- Code map (Roslyn reader): `RoslynCodeMapOptions.NamedTestLinks` (CMP-2g), off by default until its trial: a test class
  named after a type (`FooTests`, `FooTest`, `FooShould`) also tests that type when exactly one type of that name is
  declared outside the test's own project, after the types the test touches (`IdentityHostContextTests` reaches
  `IdentityHostContext` only through `IdentityIngestion`). `RoslynCodeMapReader.Read(root, options)` and
  `agentmemory codemap scan|import|pack --named-test-links`.

- The event-identity writer (`LlmExtractionOptions.MemoryWriterEventIdentities`, opt-in) keeps people and things apart
  better, from the who's-who benchmark's paid checks of 23 Nov 2026 (14 runs: right 18 to 23 of 27 things, against 9 to
  14 before; no wrong merge in the last four):
  - It stores named things inside facts and preferences (brands, products, documents, works, places, groups), each beside
    the fact that names it.
  - A thing or place said again under exactly its stored name, or referred to again (also in a correction), is left out
    (its facts use the stored name; a writer's reference cannot confirm a thing or a place, so it would only stay
    pending); a person or an organisation is asked once for its reference; a different thing of a stored name is named
    with the words that tell it apart. Stored things of one name are shown with the words each was first said in.
  - A person called by a short form of a stored person's name ("Vale" for Valentina Ríos) may be referred to under it,
    keeping the stored name and the short form as its alias (also when the writer refers to them under the full name
    and the message used the short form); a new person named so is asked once which it is.
  - A person reference the conversation's own relation words contradict ("my niece Valentina" against the stored designer,
    in the message or the turn before) is refused before anything is stored, and the facts it carried keep the message's
    own name. Facts that name the stored person in full with no entity at all, where the message calls them by part of
    the name, are judged the same way. Reported in the write's outcomes (`ReferenceRelationConflict`).
  - A person confirmed under a short form keeps it among the names identity saw them under (`identity_surfaces`, which
    recall for people reads); it is no alias identity matches on. A later turn that says the short form alone finds them:
    `IEntityRepository.FindLiveBySeenNameAsync` (new, additive; the default finds none, the Neo4j store reads the kept
    names, owned only).

- A pack that comes back under a new id can take the names its removed old id owns, when an operator says so:
  `KnowledgePackImporter.TransferAsync(fromPackId, newPack, actor)` (PACK-NAME-TAKEOVER, decision D-06). A removal keeps
  a pack's schema names by design, so the packs that moved from `io.agentmemory.*` to new ids were refused with
  `Namespace is owned by another module`, and still are until the transfer is asked for. It is refused, with nothing
  changed, unless the old id has no live record and the new id holds nothing yet, and the new pack declares every name
  and schema step the old id owns as it was. One transaction then attributes the old records, every version and all
  closed, to the new id (each keeps the old id in `source_pack_transferred_from`; ids, provenance and links stay),
  moves the old id's erasure tombstones so an erased record stays erased, checks that the records' counts and walk
  are the same, moves the names and the applied schema steps, records who and when in the SDK ledger, and runs the new
  pack's own migration plan; any difference undoes all of it. The history is kept, not purged. Additive:
  `IKnowledgePackStore.TransferAsync` has a default that says the store does not transfer; `Neo4jKnowledgePackStore`
  implements it; `PackOperations.Transfer` and `KnowledgePackTransferResult` are new.

- A pack whose bundle is gone, or no longer opens, can still be removed: `KnowledgePackImporter.RemoveByIdAsync(packId)`
  reads what the store holds of the id (the labels it owns in the SDK namespace ledger and the live records it wrote) and
  closes them in one transaction with the checks a removal by manifest makes; history and schema stay, as before. A host
  could only remove a pack by its manifest, so a pack whose stored archive was lost stayed open for good
  (PACK-REMOVE-MISSING-ARCHIVE). Additive: `IKnowledgePackStore.RemoveByIdAsync` has a default that says the store removes
  by manifest only; `Neo4jKnowledgePackStore` implements it.

- Pack operations say what failed. An import, removal, erasure, local-copy mount or detach that fails carries a
  `PackFailure` on the exception it throws, whose type does not change: the pack id, version and digest, the
  operation, the step (`schema`, `records`, `meaning_index`, ...) and a stable code such as
  `pack.import.schema.refused`; read it with `PackFailure.Of`. Each operation is a `memory.pack` span with a
  `memory.pack.step` child per step, and `KnowledgePackImporter` and `Neo4jPackLocalStore` write one log line per
  operation when given a logger (`AddNeo4jKnowledgePacks` passes one). A host can now tell a refused pack from a
  database that did not answer.

- Separate frozen NuGet knowledge-package compatibility fixtures from native v1.2 pack authoring;
  add a direct native Martial Arts build, load and query regression that needs no private checkout.

- Preserve newly carried signed attestations when refreshing identical pack content through the explicit
  `PackArchiveUpdates.MergeAttestations` helper; existing notices remain present and content changes are refused.

- Native library: a recall can ask for more of the sections a full Agent Framework recall has (the session's own
  earlier messages, entities, relationships, the facts of a time the question names), each off unless a request asks
  (`maxMessages`, `maxEntities`, `maxRelationships`, `timeWindows`); results carry them in new arrays, empty otherwise. The writer takes an optional `reasoningEffort` (sent as `reasoning_effort`; GLM-5.3-Flash
  took 2.1 s and 607 thinking tokens on a small extraction by default, 0.5 s and 3 with `low`) and `contextTurns`
  (earlier turns of the session, read and never kept from), and turns that cannot carry a fact cost no model call.
  Defaults keep every existing configuration and request behaving as before.

- Native library on four platforms: linux-x64, linux-arm64, osx-arm64 and win-x64 each pass the read gate against a
  seeded store (the graph unchanged after it) and the write gate on their own runner. On Windows the state directory
  is now private: an access list for the creating user and SYSTEM only, not inherited from its parent and inherited
  by the journal (the counterpart of mode 0700 and 0600 on Unix). A store certificate the system refuses fails open
  as `unavailable` with the new code `store_tls`.

- Recall can follow a relation the question names, one hop: `RecallOptions.MaxConnectionFacts` (off at 0, the
  default; up to 32). "Where does my sister live?" recalls "Anna | sister of | user" by similarity; with the option on,
  Anna's own live facts come too ("Anna | lives in | Madrid", which shares no word with the question). A connection has
  the owner on one side and a short name on the other, and a word of its predicate in the question; at most three are
  followed, one read each; no model call. Found by the speech gate (B26).

- `ISchemaInspector` (AgentMemory.Neo4j, registered by `AddNeo4jAgentMemory`) reads, without changing anything,
  what a store holds of the schema: the bootstrap's constraints and indexes present and missing, and each vector
  index's dimensions, the comparison `schema-check` makes. The native library's new `admin` profile uses it:
  `schema_status` and `schema_bootstrap` (the managed bootstrap with its migrations) prepare a store from Python, or
  any binding, with no .NET.

- Native library ABI 1.1 (additive; a 1.0 binding keeps working): `am_v1_wait` reports each finished job of a context
  once, so a binding runs one waiter per context instead of one blocked thread per job in flight; released jobs are
  never reported and closing wakes the waiter. `capabilities_get` names the context's `features`. The Python binding
  gains `MemoryClient.wait_any()`.

- Start-up on an existing store is faster: the schema bootstrap lists the constraints and indexes the store has (one
  read) and sends only the statements whose object is missing, and the migration runner reads which scripts are applied
  once instead of once per script. Every statement is `IF NOT EXISTS`, so the result is the same. Measured (PERF-D-03,
  the store 20 ms away): 280 round trips to 33, 6.1 s to 0.7 s; locally 252 ms to 41 ms. A listing that fails runs
  every statement as before; `Neo4jOptions.BootstrapOnlyMissingSchema = false` is the previous path exactly.

- Every save is faster: the profile block's rebuild starts its six independent reads together instead of one after
  another (outside a write unit only; inside one, whose single transaction runs one statement at a time, they keep
  their order). Measured with the store 20 ms away: a fact through the API waits for 16.7 round trips instead of 32.8
  (735 ms to 381 ms), a stored turn 23.2 instead of 39.7 (896 ms to 552 ms). `WorkingMemoryOptions.ReadTogether =
  false` is the previous path; `INeo4jTransactionRunner.InWriteUnit` (default `null`, read as "in order") tells the
  service whether reads may start together.

- Recall is faster: the profile block's point-read starts beside the searches instead of after them. Measured with the
  store 20 ms away: recall at the defaults waits for 7.6 round trips instead of 11.5 (267 ms to 183 ms), locally
  31 ms to 25 ms. The AppContext switch `AgentMemory.Recall.ProfileBlockAfterSearches` restores the previous order.

- A pooled Neo4j connection unused for two minutes is now tested before it is used
  (`Neo4jOptions.ConnectionLivenessCheckTimeout`, new default 2 minutes; null for the driver's own default), so the
  first call after a quiet spell opens a new connection instead of failing after 30 seconds on one a firewall or the
  server dropped. `Neo4jOptions.ConnectionIdleTimeout` (not set by default) closes connections idle for longer.

- Where entities are listed for the prompt, each line is shown once: the profile block's key entities, the recalled
  entities in the Agent Framework messages and the Markdown context, and the Semantic Kernel text search. A thing
  stored as several entities (a dog, a café or a town named in three turns) said "Luna (OBJECT)" three times; a
  namesake of another type, or with another description, keeps its own line. The profile block gives the freed places
  to the next entities. What recall returns is unchanged, and so is a block with no repeated line.

- The read-note queue (`MemoryOptions.UseAccessTrackingQueue`, on in the Conversational preset) keeps up with a busy
  service: it writes everything waiting, up to 64 recalls, in one transaction per store, so with the store 20 ms away
  100 recalls' notes take 0.39 s instead of 9.0 s (about 255 recalls a second instead of 11). Each note carries the
  time of its read, not of its write. `IMemoryAccessTracker.FlushAsync` waits until everything tracked so far is
  written, for a host that ends or freezes between requests; the history service and the decay job call it before
  they read. The AppContext switch `AgentMemory.AccessTracking.OneWritePerRecall` restores one write per recall. The
  library default is unchanged.

- A recall after a pause of more than 30 seconds no longer waits for the owner's fact count before its fact search.
  The count, which decides whether the owner's facts are scanned or searched through the index, is answered from the
  cache for up to 10 minutes and counted again in the background. With the store 20 ms away a recall after a pause
  waits 7.3 round trips instead of 11.5 (186 ms instead of 270 ms), as much as recalls back to back. Inside a write
  unit, or after 10 minutes, it is counted first as before; the AppContext switch
  `AgentMemory.Recall.OwnerCountsInLine` restores the previous order.

- A turn's messages are saved in one call. The Agent Framework provider stores the user's words and the reply together,
  with one embedder request and one write, instead of one of each per message: with the store 20 ms away a stored
  turn waits 19.1 round trips instead of 23.2 (457 ms instead of 552 ms), and a six-message tool-heavy turn 19.3
  instead of 42.8 (459 ms instead of 1,033 ms), with 2 embedder requests instead of 8. Ids, roles and which messages
  are kept are as before; times rise by a millisecond per message. A turn that cannot be stored in one call (an
  embedder that returns no vector for a message) is stored message by message, as before. The AppContext switch
  `AgentMemory.Store.OneCallPerMessage` restores one call per message.

- A recall that fans out (`MemoryOptions.FanOut`, on in the Conversational preset) sends its sub-questions' searches
  together, at most eight at once, and merges their results in the same order as before. With the store 20 ms away a
  two-part question waits 15.6 round trips instead of 27.7 (350 ms instead of 613 ms). A failing search no longer
  stops the others from being sent; the first failure in the sub-questions' order is still the one thrown. The
  AppContext switch `AgentMemory.Recall.FanOutSearchesInTurn` restores one search at a time.

- `RecallOptions.NamesakeFilter` keeps a namesake's facts and messages out of recall. "How old is my dog?" no longer
  brings the facts of the sister's cat, also called Luna; "What is new with my niece?" no longer brings the designer
  Valentina's move to Madrid. When the recalled items are about two entities that share a name, and the question picks
  out one of them by a relation it names ("my dog") or a spelling only that one has ("Vale"), the items about a
  namesake known as something else are dropped. What an entity is known as comes from its description, its own facts
  and its source messages ("my sister's cat is also called Luna"). A namesake with no known role is kept, and so is an
  item also about the one meant. One bounded read, and only when on: off by default, since the presets are frozen for
  the major version.

- A read of one statement is sent without a transaction of its own: two round trips to the store instead of four
  (begin, the statement, commit and reset). It covers the reads of recall (the similarity searches and the reads that
  widen them, recent messages, the profile block, due facts and the look-ahead, person and event details,
  relationships), recall as of a moment, the profile block's rebuild, and the duplicate check before a fact or a
  preference is saved: 41 reads, each sending one statement, which a test counts on a real store. Retries are a
  managed read's: a retriable failure is tried again with waits from 1 s, doubling, within
  `Neo4jOptions.MaxTransactionRetryTime` (30 s by default), counted in `db.attempts`; the driver's own one-shot retry
  of such a query is turned off on these sessions so the two do not add up. Inside a write unit the read still runs
  on the unit's transaction. `Neo4jOptions.SingleStatementReads = false` sends them as managed transactions, as
  before. A runner decorator can forward the path by implementing the new `INeo4jSingleStatementReader`; one that
  does not keeps its own `ReadAsync`.

### Upgrading

- **Recall no longer waits for its read notes (`MemoryOptions.UseAccessTrackingQueue` is on by default; the owner's
  decision D-10).** The note of what a recall read (its access count and time, which decay and retention use) is written
  by the root-owned queue a few milliseconds after recall returns, everything waiting in one transaction per store: with
  the defaults a recall waits for four round trips fewer. Its stored time is the recall's `AssembledAtUtc`, on the queue
  and on the waited-for path alike. A host that must read those counts right after a recall calls
  `IMemoryAccessTracker.FlushAsync` (the history service and the decay prune already do); a host that ends or freezes
  between requests (a function, a command-line tool) calls it before it returns, or sets the option to `false` for the
  2.3 behaviour. A killed process loses what was still queued. The recall's `memory.recall.access_tracking` span is
  there on both paths, with the items it handed over and `memory.access_tracking.mode` (`queued` or `awaited`); the
  queued write has its own span, `memory.background.access_tracking`.

- **`source_pack_transferred_from` is now a reserved record property.** A module or pack that declares a property of
  that name is refused by validation, as for the other `source_*` names; rename it. A store where a pack under a new id
  is refused with `Namespace is owned by another module (<old id>)` can now take the names with
  `KnowledgePackImporter.TransferAsync` once the old id is removed; nothing happens to a store until that is asked for.

- **The embedding cache is on unless you set it.** A host that serves several people from one container without
  strict multi-tenant isolation now caches embeddings by text across them. To keep the 2.3 behaviour, set
  `EmbeddingCacheCapacity = 0`.

- **Stores that ran with identity on before this release** may hold people whose creation time was stored as text
  (fixed below). New people get a datetime, and the decay prune reads both kinds, but recall as of a moment and the
  change windows still skip the old ones until they are converted. Nothing is rewritten on start-up. To see how many
  there are, and to convert them once:

  ```cypher
  MATCH (e:Entity) WHERE e.created_at IS :: STRING RETURN count(e) AS textDates;

  MATCH (e:Entity) WHERE e.created_at IS :: STRING SET e.created_at = datetime(e.created_at);
  ```

  On a large store, run the conversion in batches as an auto-commit query:
  `MATCH (e:Entity) WHERE e.created_at IS :: STRING CALL (e) { SET e.created_at = datetime(e.created_at) } IN TRANSACTIONS OF 10000 ROWS`.
  The coming doctor command (`TOOL-doctor`) reports stores that still hold such text dates.

### Fixed

- A knowledge pack upgrade that drops a type, a property or a relation now leaves nothing of it live. The Neo4j store
  read a pack's live records by the new version's types only, so the records of a type the new version no longer defines
  stayed live, and so did a later removal by the pack's manifest (only a removal by its id closed them); and it compared a
  record with its live version on what the new version declares only, so a record whose property or link the new version
  dropped was "unchanged" and its live version kept the property and a link to a record that had closed. An import now
  closes the live records of a dropped type and writes a new version of every record carrying a dropped property or link;
  a removal closes the dropped type's records too (R-HOST-060, R-HOST-062).
- `ampack verify` refuses a pack set whose family pins another member than the one the set carries (the same id and
  version with other content, or a member missing), as loading it does (R-COMPOSE-012). It checked the set's signature
  and each member on its own, so a set could be verified and then refused by the host.
- Intent pack 0.1.2: a requirement with an id is no longer given a new version when only its line moves. Its `source`
  held its file and line, which the store compares, so an edit above a requirement versioned it and every requirement
  after it in the document, and made the links to them suspect though nothing about them changed (on one open-source
  project's history, 11,961 of 12,165 requirement versions). `source` now holds the file for a requirement with an id
  (its line is in the record's excerpt); a requirement without an id is still keyed by its file and line.
- A connection to someone met before reaches the graph again with evidence-based identity (on by default since 2.2.0
  wherever the store-aware writer runs on Neo4j). A connection is kept as a live edge only when both its ends are mentions
  of the turn, and the writer is told that a stored person needs no new mention, so "Tomás's parents, Iker and Marta",
  said after Tomás was met, kept the two claims but connected nobody to Tomás. Measured on a held-out conversation, 17 of
  the writer's 21 connections in one run never became edges, and the writer was later shown a stored person without the
  connections that told them from a namesake. The writer now refers to such an end in the connection's own words when it
  names exactly one stored person or organisation it was shown and the reply does not mention it otherwise; identity
  checks that reference as it checks the writer's own. Two stored entities of the name, words that do not name it, a
  stored thing or project (a reference cannot confirm one, so "designer on Atlas" left Atlas open), a negated connection
  ("our landlord is also called Tomás, no relation"), a bare end beside a namesake the reply names apart, and an end the
  message introduces by a relation or a description ("Joel's best mate Rafa", "Rafa, Joel's best mate", "Rafa from the
  gym": maybe someone new, measured on a blind conversation where a second person of a stored first name was merged into
  the stored one) refer to nobody, as before. Only the person a relation is about ("Tomás" in "Tomás's parents") is referred. Connections
  already kept as claims are not re-linked.
- Fewer wrong merges of namesakes with evidence-based identity, each measured on a held-out conversation where it merged
  two different things (IDENTITY-HARD-CASES):
  - A person met as someone's parent ("Tomás's parents, Iker and Marta") is no longer confirmed as the owner's boss of
    that name: identity's relation check now reads "parent(s)", a relation given before a list or an apposition ("my
    mum, Marta") or after a pronoun, and a mother or a father agrees with a parent.
  - A second pet or thing of a stored name that the writer tells apart in brackets when asked ("Luna (the neighbours'
    kitten)") is kept as "Luna, the neighbours' kitten"; it was kept under the bare stored name and merged.
  - Stored things of one name but two types (an event and a project) are shown to the writer with the words each was
    first said in, as things of one name and one type already were.
  - A name the message corrects or changes ("it's Ms. Vidal, not Ortega", "renamed Brightline", "is called Brightline
    now") is the stored person, organisation or event, also called by the new name, when the writer refers to it and
    quotes both names: it was a second entity. A writer that answers with an entity replace, or a text holding both
    names, is read as an add of the leading name with its reference kept.
  - A namesake of a stored person whom the message gives another relation ("my boss Marta", the stored Marta known as
    Tomás's parent) is kept as "Marta, user's boss" with an entity of its own. The writer had written only facts about
    "Marta", and a later "the boss" confirmed as the parent.
  - A bare name one stored person or thing has exactly and others hold in longer names ("Rafa" beside a stored "Rafa",
    "big Rafa" and "Rafa from accounts") is weighed against all of them. The longer names score low against it, so
    only the exact one was reviewed, and identity, offered no other, confirmed it, also when the writer had referred to
    it; when only earlier facts tell them apart, that was the wrong one. A writer's reference under such a name is no
    longer taken as decisive, and a longer name alone, with no exact namesake, is not reviewed for holding it.
- Recall for people stays quick on a large store. With identity on, a question that names someone reads the names the
  owner's people are known by, then those people. Both reads sought every person in the store, of every owner, and
  threw away all but the owner's. With index statistics from when the store was smaller (right after an import, or a
  store that grew quickly), each person's checks could also scan every identity decision, binding or entity in the
  store: on one owner of 20,000 people, 160 million database hits for one recall. Each check now starts from the person,
  whatever the statistics say: the names of 1,000 people cost about 20,000 database hits, however large the store is.
  Event details get the same change.

- A detail no longer replaces the value it narrows. "The go-live takes place at a war room at Acme" closed "... takes
  place at Acme's office in Córdoba", and the city was lost: the update judges count a more precise value as a
  replacement, and this one keeps a name the stored value has (Acme), drops another (Córdoba) and adds none. Such a
  value is now stored beside the old one without being judged. A value that names something new still replaces it
  ("Acme's office in Rosario", "Madrid" for "Lisbon"), and so does a correction the writer flags.

- Native library, TypeScript binding: a Node process could crash (SIGSEGV) as it exited, after all its work had
  succeeded. It was rare, and seen on Linux ARM. As Node shut down, koffi unloaded the library while threads of its
  .NET runtime were still running, and one of them woke in code that was no longer there. The binding now pins the
  library when it loads it, so it stays loaded until the process ends, as in the Python and Rust bindings.

- A question that names a past time no longer loses its whole recall when event or person details are on (the
  identity presets' recall for people and events). `ResolveTemporalQueries` turns such a question into an as-of
  recall, which refuses those two options because they expand identity as it is now; the host had asked for live
  recall, so the context came back empty ("Which Córdoba am I flying to in May?" in every who's-who run). The routed
  recall now leaves the two out and records it on the span (`memory.recall.as_of_without`). An explicit as-of call
  that asks for them is still refused.

- Code map (Roslyn reader): a test project that compiles another project's files itself (`<Compile Include="../../tools/…">`)
  now links its tests to those files' types, recorded under the project the files live in. Before, each file went to
  its folder's project only, so such tests linked to nothing (here, 46 tests of the scenario tool's scorers).

- A relationship to the owner is no longer lost when the owner has not said their name. "Theo is my brother" became
  an edge to the owner's named person, and with no name there was none, so it was skipped. Until a name is known it
  is kept as the fact "Theo | brother of | user" ("user | works at | Acme" the other way), which recall's connections
  follow; a triple the turn also states as a fact is stored once. Once the owner is named, relationships anchor on
  the named person as before. Applies without identity resolution.

- With identity on and the Conversational preset's identity policies, a store-aware writer's reference to a stored
  person no longer merges a namesake the turn itself describes differently. "My niece Valentina started school" was
  confirmed into the stored designer Valentina Ríos: the quote was in the turn and she was the only Valentina. Now,
  when the turn ties the mention to a relation or role ("my niece", "Valentina, my niece", "Valentina is my niece") and
  the stored person is known by a different one, the reference is refused like any other unsupported reference, and the
  mention stays for review. The stored person's role comes from their description, aliases and subtype, and from their
  own live facts saying what they are ("is the designer on Atlas", "the user has niece …"), which the identity
  candidate read now loads (at most 16 a candidate; the new `IdentityCandidate.KnownAs`). It also comes from up to
  four of the person's own source messages, in the same read: in a real run the writer stored no fact from
  "Valentina Ríos is the designer on Atlas", so she was known as nothing and the merge happened anyway. Only the word
  next to a name is read as its relation ("my brother and Valentina" says nothing about Valentina). When neither side
  names a relation, nothing changes.
- Without identity, recall's connections around a question's names still showed a forgotten entity's connections
  (one invalidated, as the maintenance tool does) and a merged one's. Both ends must now be live, as the identity read
  already required.
- With identity on (`identity-evidence`), a corrected name (`RenameOnCorrectedName`, on in the Conversational and
  Recommended presets) merged the old person into the new one without their identity bindings or kept names. Facts
  bound to the person under another name, such as a nickname, then dropped out of person details, and that name
  stopped being anyone's, so another person known by it could be expanded as the only one. Every connection identity
  had observed for the person stayed with the old entity too, so the survivor had none in recall. The merge now moves
  the bindings and decisions in scope with the facts and keeps every name the merged person was known by on the
  survivor.
- A hard delete of a fact (`IFactRepository.DeleteAsync`) or a destructive prune (`MemoryDecayOptions.NonDestructive =
  false`) left the fact's identity binding behind, with the name the fact used and its source message ids, and kept
  the person confirmed. The binding is now deleted with its fact, and a pruned person's bindings with them.
- Identity stored the creation time of each person it created as text. The decay prune, soft or hard, then failed
  for the whole store with a type error, and recall as of a moment and the change windows skipped those people. New
  ones are stored with a datetime, and the prune also reads the text times already stored. To convert existing ones:
  `MATCH (e:Entity) WHERE e.created_at IS :: STRING SET e.created_at = datetime(e.created_at)`.
- A `neo4j+s://` or `bolt+s://` store address (the form Neo4j Aura gives, and the one `docs/getting-started.md`
  shows) could not be used: the driver factory added its own encryption setting beside the scheme's, and the driver
  refused the pair ("The encryption and trust settings cannot both be set via uri scheme and driver configuration").
  A scheme with `+s` or `+ssc` now carries its own encryption and trust; `Neo4jOptions.EncryptionEnabled` applies to
  plain `bolt://` and `neo4j://` only. Found by the native gate's TLS tier.
- A signed pack now refuses a change to any one of its bits. Every reader (.NET, the Rust reader behind the npm and crates
  packages, and the Python verifier) took any "version made by" from 0 to 63 in a zip entry, so six bits per entry could
  change and the pack still verified (no content, name or signature changed). R-CORE-016 now pins it to 20 (0x0014: MS-DOS,
  ZIP 2.0), the value every writer and all 31 certified packs use; the new vector `version-made-by-not-20` is refused by
  every reader.
- A pack whose schema names another pack id already holds is refused with that owner named:
  `Namespace is owned by another module (io.agentmemory.packs.martialarts): MartialArtsKata`, instead of
  "owned by another module or has invalid ownership". A removal keeps a pack's schema and its owner, so the
  martial arts pack under its new id could not load over the old id's names; DemoBrain showed that refusal as
  a Neo4j that was not reachable.
- A live recall without a latency budget waits for every section search before it reports a failure. Before, when one
  section failed or was cancelled first, the others went on running after the recall had thrown: database work nobody
  waited for, and failures nobody saw. The result, and the first failure reported, are the same as before.
- LLM extraction (`AgentMemory.Extraction.Llm`) works in a host with reflection-based JSON off: the extraction reply
  and its salvage pass read through generated metadata there, and the writer's and identity adjudicator's reply
  schemas parse without the serializer. Managed hosts read exactly as before; parity tests read the same replies,
  readable and unreadable, both ways.
- Writing metadata to Neo4j works in a host with reflection-based JSON off: it goes through generated metadata with
  the same bytes for every listed value type (text, numbers, booleans, times, identifiers, values read back from the
  store, nested dictionaries and lists) and refuses other value types. Managed hosts write exactly as before.
- The store-aware writer no longer loses a statement about the user whose name it does not know yet. Models often say
  "my cat is called Tom" as a connection, `Tom -[PET_CAT_OF]-> user`; persistence maps a `user` end to the person
  entity named after the user, so with no name known the connection was skipped ("target entity 'user' was not
  persisted") and only the entity Tom remained, which fact and preference recall never return. Such a connection is now
  kept as the fact `Tom | pet cat of | user`. Once the user's name is known it stays a connection, as before.
- A long turn on a busy machine no longer fails recall or a write. The temporal query and window parsers, the fact date
  reader, the calendar reader and the extraction gate bound every pattern to 100 ms, but nothing caught the timeout,
  so `RegexMatchTimeoutException` reached the recall or write that called them. Running out of time is now an answer:
  no temporal reference, no window, no date read, extract now.
- A turn written after it was said (a replay, an import, a write a journal retries after a restart) is read against
  the day it was said. The store-aware writer showed the model "TODAY" from the clock and the update judge got the
  clock's "Today", so "tomorrow" and "last month" moved with the delay; only the date fields read from the words used
  the time the turn was said. Both now use the latest message time (the clock when none is known). Live writes are
  unchanged: it is the same day.

### Changed

- A local copy of a pack, detached by a removal and mounted again, keeps the protection its owner had set before the
  removal; where the owner had kept it writable, the host's request at the new mount now applies (R-HOST-069). Before, it
  came back protected whatever the host asked until the owner configured it. A mount with no revision history from before
  the detach stays protected.
- A pack that several sets or families carry as the same content (one digest), as every Mind set carries one values
  pack, is now held by each instead of refused (R-HOST-067): a host composes it once, valid while any holder is (the latest
  end among them, none when one has none, whatever the order the routes were given in), and `PackStore` installs the second
  set beside the first. Other content under the same id is still refused. `PackStore.Install` returns in
  `InstalledPack.Released` the packs a set's newer version no longer carries that nothing else holds;
  `PackStore.Uninstall(id, out released)` says what an uninstall let go, so the host closes exactly those records;
  `PackStore.Holders(id)` lists what holds a pack. A pack a set carries is still never uninstalled on its own.
- With evidence-based identity, the writer stores a common noun anchored to an owner or a name as a thing of its own
  (the owner's decision, 23 Nov 2026): someone's particular thing ("my laptop", "Ana's flat", "Dad's chess club") or one
  a proper name pins down ("the house on Elm Street"), named with its anchor, the speaker's own as "user's laptop" (or
  the owner's name). A bare common noun ("the office", "the meeting") still gets no entity, nor the same noun said
  later without its anchor. Things without a proper name were the largest block of identity failures in both held-out
  who's-who conversations; anchored, one owner's thing and another's ("my car", "Dad's car") are two. A store gets more
  entities of kind THING, PLACE and ORGANIZATION; recall and facts are unchanged.
- The embedding cache is on by default: `MemoryOptions.EmbeddingCacheCapacity`, left unset, is 512 texts (about 2 MB).
  An embedding model is a pure function of its text, so a hit changes nothing but the round trip; a live turn embedded
  the user's message twice. Under strict multi-tenant isolation (`MemoryIsolationMode.StrictMultiTenant`) it stays off
  unless set, because a cached text answers faster and one tenant could tell that another asked the same text. A value
  the host sets is used as given (the Conversational preset sets 512). `SkipEscalationWhenOwnerHasNoRows` stays
  opt-in: measured as a default it added a query per kind for owners who hold rows.

- The store-aware writer's rules add one sentence to "a new event ends what it changes": the replacing memory says what
  is true now, in the words of the memory it replaces with the new value ("Anna | lives in | Madrid" replaces
  "Anna | lives in | Lisbon" when she moves); the move itself, with its date, can be a separate memory. Before, a
  replacement could be written as the event ("Anna | moved to | Madrid last month"), which closed the old value but no
  longer answered the question the old value answered ("where does my sister live?"). Applies to every host using the
  writer, the Recommended preset included.
- The `agentmemory-native` PyPI release publishes a wheel for each of the four platforms (Linux x86-64 and ARM64 with
  glibc 2.34, macOS on Apple silicon, Windows x64) instead of Linux x86-64 alone. The publish workflow calls the
  four-platform workflow, so the wheels uploaded are the ones that passed every platform's gate, installed; it then checks
  that there are exactly four, one per platform, all of the source's version, before the reviewer's approval.
- Traces name the shared-knowledge check's three reads: a `memory.db.query` span's `db.query.fingerprint` is now
  `SharedCorpusProbe.Entity`, `SharedCorpusProbe.Fact` or `SharedCorpusProbe.Preference`, where it was an
  `unregistered:<label>:<hash>` name. The check asks once per kind and store when its cached answer runs out (30 seconds
  after "none", 10 minutes after "some"); the queries are unchanged.

### Added

- **The evidence-selection preset (opt-in).** `MemoryOptions.CreateEvidenceSelection()`,
  `LlmExtractionOptions.ApplyEvidenceSelection()` and `IdentityResolutionOptions.ApplyEvidenceSelection()` give a host,
  in three calls, the configuration the internal evaluation reads measured: Recommended with four extraction context
  turns and the measured selection (`RecallOptions.WithMeasuredSelection()`); the
  writer's identity coverage with unresolved-mention records; the identity Coverage profile with name-word filing and
  record reading. Register identity adjudication and, as measured, a cross-encoder reranker. Recall makes model calls.
  `CreateRecommended()` and the defaults do not change.
- **Ids that sort in the order they were made (opt-in).** `OrderedIdGenerator` (in `AgentMemory.Core.Stubs`) is an
  `IIdGenerator` whose ids are 32 lowercase hexadecimal characters, like the default `GuidIdGenerator`'s, made of the
  wall-clock millisecond, a counter within it and a number drawn once for the generator. Store queries end their ties
  on the id (the items one turn writes share one `created_at`), so with random ids a store rebuilt from the same
  conversation and the same model replies can keep other items where a limit cuts a tie, and drift from the first. With
  these ids the tie resolves in write order, the same on every rebuild. Register it before the memory services
  (`services.AddSingleton<IIdGenerator, OrderedIdGenerator>()`); without it nothing changes.

- `ampack --json` (DIST-2): `lint`, `verify`, `inspect`, `diff`, `test`, `scan`, `install`, `uninstall` and `list` answer
  with one JSON document on standard output, the same shape for every command, so a wrapper in another language and the
  hub's checks read results without parsing text: `{"format": "ampack.result/1", "command", "ok", "exitCode",
  "problems": [...], "result": {...}}`. A refusal and a usage error answer the same way, with their problems and no
  result; `ok` is whether the exit code is 0. The document is written without reflection, so the native build stays
  possible. **Changed:** `diff --json` now answers in this shape, its comparison under `result`. `install` and
  `uninstall` also say (in text and in JSON) which packs they let go of (R-HOST-067).
- A host switches a member of a nested family on or off, or gives it a priority, by its path (R-HOST-068): the ids of
  the families it sits in and then its own, joined by `CompositeOptions.PathSeparator` (`/`), as in
  `AddFamily(arts, o => o.Disable("io.example.styles/io.example.karate/io.example.shotokan"))`. Before, only a family's
  top-level members could be switched; a path that leads through no nested family to a member is refused. Proven on Neo4j
  with a family three composites deep, upgraded and uninstalled as one set.
- What a Mind needs from knowledge is checked against the packs a host has loaded (`MindKnowledge.Bind`, R-HOST-066):
  for each of its knowledge needs (`agentmemory.mind/2.0`), the loaded pack whose `assets/knowledge-contract.json`
  (`agentmemory.knowledge/1`) names its interface, language, jurisdiction and question format and has the minimum live
  records of each role, or why none does. Data only: it switches nothing on. Proven with a Mind and its corpus on Neo4j.
- What a knowledge pack upgrade drops is named (`KnowledgePackDrops`): the types and relations the pack's live records
  use that the new version no longer defines, and the properties they carry that the new version's types no longer
  declare. A name the pack keeps after its records closed (R-HOST-060) is not dropped again. `KnowledgePackImporter.DropsAsync(pack)` reads them without writing, so a host can refuse an upgrade
  before it imports; `KnowledgePackImportResult.Dropped` says what an import dropped. `KnowledgePackDrops.Compare` is the
  comparison for any store.
- The host specification's lifecycle document (`spec/host/lifecycle.md`): what a host does with a pack's records and
  names when it removes it, loads it again, upgrades it or gives it a new id (R-HOST-060 to 069, each with its test), and
  what is decided for sets, minds, hierarchies and an upgrade whose ontology changed, to be specified as each is built.
- One release workflow for the native library (`native-release.yml`, NATIVE-RELEASE): one build per platform, gated,
  reaches every registry. It checks the version is new on PyPI, npm and GitHub, collects and checks the wheels, the npm
  packages and C/C++ archives (library, header, manifest and licence per platform, with SHA256SUMS), attests every file
  (`gh attestation verify`), and uploads behind each environment's reviewer: a GitHub Release `native-v<version>` with the
  archives, then PyPI and npm (Trusted Publishing). It runs everything but the uploads on a pull request that touches the
  native code and every Monday (a toolchain check). The older PyPI and npm publish workflows stay until it has released.
- Coding packs read projects that keep requirements in design documents (CO-2f), all off by default:
  `IntentReaderOptions.RequirementFolders` makes a folder's Markdown files requirement documents ("specs/design"), and
  `IdLedRequirements` reads a line led by an id as a requirement though it does not say "shall"
  ("**REQ-PTR-core-001** The compiler accepts a pointer type."). Requirement ids of several segments are read whole
  ("REQ-PTR-parser-001", in a requirement line, a parent mark and a scenario tag alike); one-segment ids read as before.
  `RustSpecTestReader` reads the requirements a Rust test says it validates, `#[spec_test(REQ_CF_001)]` before its
  function, for `CodeMapBuilder.AddValidates` (SCIP carries no attributes).
- `RecallOptions.FillFoldedEntityPlaces` (IBP-1b), off by default. The prompt shows each entity line once, so one thing
  stored as two alike entities takes one line and its second place stayed empty. On, the entity search asks for up to
  twice `MaxEntities` (at most 16 more), folds the alike ones keeping the most relevant, and keeps `MaxEntities`
  distinct entities, on the live and the as-of path alike. It changes what recall returns, so it is a switch until it
  is measured on the recall suite.

- Applied-once writes: `ExtractionRequest.OperationId`. With it, a `ConversationTurn` write whose user message is
  stored is applied completely or not at all: if the message already carries this operation's receipt, nothing runs
  (no model call, no write) and `ExtractionResult.AppliedBefore` is true with the stored `Receipt`; otherwise the update
  judge decides the writer's named replacements before the store transaction opens, and the memories, closings,
  confirmations and the receipt (`MemoryOperationReceipt`, ids only, kept on the message) are written in one fail-fast
  transaction. A crash or a lost acknowledgement leaves the whole write with its receipt, or nothing, so asking again
  with the same id applies it once. Needs a store that rolls back atomically and keeps receipts
  (`IMemoryOperationReceiptStore`; Neo4j does, with no new label or constraint); options whose effects one transaction
  cannot cover are refused with `NotSupportedException` (evidence-based identity, renaming on a corrected name,
  derived memory, and extractor fallback while an update judge is registered). Without an operation id nothing
  changes.
- `MemoryContext.QueryEmbeddingUnavailable`: true when a recall needed a query embedding, the query was not blank, and
  none could be made. The embedding orchestrator turns a failed generation into an empty vector, the same value it
  returns for a blank query, so until now an embedding outage read to every consumer exactly like an owner with no
  memories. Set by the live and as-of paths; nothing else about the recall changes.
- `Neo4jOptions.ConnectionTimeout` and `Neo4jOptions.MaxTransactionRetryTime`, both unset by default (the driver keeps
  its own defaults, configured exactly as before). The driver's transaction calls take no cancellation token, so a call
  whose caller has stopped waiting keeps retrying an unreachable store for up to 30 seconds; a host with deadlines can
  now bound that.
- The AgentMemory native library (`tools/AgentMemory.Native`, `native/`): AgentMemory's read path as a Native AOT
  shared library with a versioned C ABI (`native/include/agentmemory_native.h`, contract in `native/CONTRACT.md`) and a
  Python binding (`native/python`), for any host with a C foreign-function interface and no .NET installation.
  Not a NuGet package. `native/gate` proves it on Linux x64 (Ubuntu 24.04) against a real Neo4j. Three profiles:
  `read_only` (recall only); `explicit_write` (remember the owner's own words through a durable journal with truthful
  receipts, forget, a verified owner erase that also purges the journal); and `learning` (every write applied once by
  its operation id, so a write interrupted by a crash is retried and its receipt decides). Python adapters for
  LangChain (a retriever) and LangGraph (a `BaseStore`).
- A speech recipe (`native/speech/recipe`): the speech-to-speech server with AgentMemory memory in one settings file
  and Docker Compose (Neo4j, the schema step, the server), with an operator's runbook; memory writes and learning are
  off unless switched on. Its gates, spoken end to end with real models (`native/speech/gr1`, `native/speech/gr2`),
  and a benchmark harness (`native/speech/bench`) sit beside it.
- Stored metadata and the relation vocabulary are read through generated serializer metadata when a host switches
  reflection-based System.Text.Json off; every other host runs the call it always has.

- Opt-in `MindReader` for verified native E0 Mind composites: closed versioned contracts, owned semantic roles,
  exact member selection, deterministic bounded core/stage text and signed tool/knowledge requirements.
  Reading does not activate behaviour, register tools, write personal data or certify model behaviour.
- Authenticated `LoadedPack.Assets` for explicit application-owned bindings to signed instruction,
  configuration and media bytes. Reading an asset grants no tool, code-execution or instruction authority.
- Experimental verified pack derivation views and effective local graph projection.
- Optional `pack-local-state` schema/store for scoped protection, personal assertions, independent
  automatic-learning permission and history-preserving restore.
- Explicit context applicability policy and separate System One applicability judge. Recall remains
  exhaustive by default; pruning has no production coverage or latency claim.
- Link states in traversal (CO-2c), derived from the versions the store keeps, never stored. A link stays on the
  source version that made it and points at the target version it was made against. When the target changed since,
  the hop's `ModuleTraversalEdge.State` is `Suspect`; otherwise it is `Current`. Links whose target's key has no live
  version are still left out of the hop, and are now counted in `ModuleTraversalStep.DanglingLinks`. Both are data:
  they come from the statement the Neo4j reader already runs (no extra round trip), and no reason, score or order
  changes. Packs and the in-memory store hold one version per key, so they always report `Current` and no dangling
  links.

### Removed

- The unreleased opt-in options `RecallOptions.NamesakeLineJudgeIdentity` and `RecallOptions.FactSelectionDropsProfile`,
  with their code paths, the scenario tool's `--recall-line-judge-identity` and `--ask-profile-yields` flags and the
  `judge-identity` and `S60PEX` variants, were removed because no measured run kept them. Both were off by default and
  never released, so recall is unchanged.

## [2.3.1] - 2026-11-15

A fix release. Pablo Piovano's scenario, run again with two people called Alex Kim, found a connection that lost what
was said. Recall for people now reads a bounded set, and stays opt-in.

### Upgrading

- The first start applies one more identity script (`ext/identity-evidence/0005_person_surfaces`): two indexes on
  (owner, type) for entities. Nothing is backfilled: a person bound before 2.3.1 is read through their bindings, as 2.3.0
  did, until their next binding keeps all their names on them.
- In a rolling upgrade from 2.3.0, instances still on 2.3.0 bind facts without keeping the name on the person, so a
  person whose names a 2.3.1 instance kept meanwhile can miss one. Once every instance runs 2.3.1, clear the kept names
  (`MATCH (e:Entity) WHERE e.identity_surfaces IS NOT NULL REMOVE e.identity_surfaces`) before turning
  `RecallOptions.PersonDetails` on; each person is then read through their bindings until their next binding.
- `AgentMemory.Extensibility` 0.1.2 reserves the two new index names and `identity_surfaces`, so no module can claim
  them. It is built from source by the hosts in this repository; on NuGet it ships with the next extensibility preview
  release (`preview-v0.1.2-*`), and until then a module host on 0.1.1 does not reserve them.

### Changed

- **Recall for people reads a bounded set.** In 2.3.0 its reads walked every entity the owner had and every binding to
  each person. An index on (owner, type) now reaches the owner's people directly, at most 1,000 of them, and an owned
  person keeps the names its bound facts used (`identity_surfaces`): binding adds the name it saw (a person with none
  kept starts from all of its bindings, and is read through them until then), export carries them, and import checks
  them and joins them with the names the imported bindings saw. A shared person's bound names stay on its bindings, read
  per owner, never
  written onto the shared node. It stays opt-in: a person named only inside facts still gets no identity decision of
  their own, so a namesake can hide there.

### Fixed

- **A connection whose end held more than a name lost the statement.** "Martín asked me to mentor Valentina on system
  design" was stored as a connection to an entity named "Valentina on system design." and no fact, so recall could not
  return it. A connection's end must now read as a name. When a known name is followed by a connector and more words
  ("Valentina on system design", "Tomás in March"), the statement is kept as a fact and the connection goes to the known
  entity; other words after a known name keep the end apart from it ("Simone Gagné" when "Simone" is stored, "Tesla
  stock"). An end that reads as a statement keeps the fact only; names with particles ("Piero della Francesca",
  "Frankfurt am Main") stay names. A replacement ends both halves of a connection kept beside its statement fact:
  replacing either one, in any form, ends the other too, unless the new statement still states the connection (then
  only the statement fact is replaced), each closing confirmed by the update judge as before. A known name
  matches with or without its trailing punctuation ("Acme Inc."), and an end with no words is dropped and recorded like
  any dropped operation.

## [2.3.0] - 2026-11-14

**The Pablo Piovano release 2.** A fix and some improvements.

2.2.0 carried Pablo Piovano's name and was out for a day. It made identity evidence-based: two people who share a name
stay two, an uncertain match waits for review instead of merging, and a confirmed event brings its details to recall. It
also named its own limits: recall still found people by similarity, export and import carried the current state but not
identity's history, and hosts running GLM-5.3-Flash through `AgentMemory.Inference` ran it at maximum reasoning effort.
Those were meant for 2.2 and missed it; 2.3.0 brings all three.

It also carries three critical fixes. Checking the release found two, both in how the database schema reaches an
application: the migration scripts did not reach applications that install the `AgentMemory` package, and nothing in the
library ran them at startup anyway, so identity has run without its unique constraints and lookup indexes. The scripts
now ship inside the library, and schema bootstrap applies them. A review of this release found the third, in 2.2.0 too:
owner import trusted the ids in the file it was given, so a crafted export could link imported memories to another
owner's entities. Import now checks every one before it writes anything. If you run 2.2.0, upgrade.

Thank you again, Pablo: your scenario is now the benchmark every identity change is measured against, this one included.

### Upgrading

- **The first start applies the migration scripts the database is missing**, identity's among them, and later starts
  only check. If the log shows an error about a constraint, the store holds duplicates written without it: it keeps
  running as before, and the next start adds the constraint once they are removed. Every other statement still
  applies. Where an operator owns the schema,
  set `Neo4jOptions.ApplyMigrationsOnBootstrap = false` and apply the scripts with `IMigrationRunner`.
- Owner exports that carry identity records are now `agentmemory-export/2`; an owner with none still exports format 1,
  which 2.2.0 reads. 2.3.0 imports both formats; 2.2.0 and earlier refuse format 2 rather than drop its identity state.
- `AgentMemory.Inference` on Bitdeer's GLM-5.3-Flash now asks for low reasoning effort; `AI_REASONING_EFFORT` changes it.
- Owner import refuses a file that names no owner, or that is malformed, before writing anything, and never links to
  an entity another owner holds or this store lacks: such a link is left out and counted, the same either way, where
  2.2.0 created a bare node. The result's `Written` counts what was left out (`skipped:*`), a fact the owner already
  held (`facts:already-held`) and closed facts that are history the owner already holds (`facts:history-left-out`),
  bindings that did not fit their fact or decision (`identity:bindings-dropped`),
  proposals whose candidates the store does not hold (`identity:candidates-not-in-store`,
  `identity:proposals-without-candidates`) and confirmations whose target it does not hold
  (`identity:confirmations-without-target`), and says when a store without identity storage kept a file's identity
  state out (`identity:state-not-imported`). Source message ids that are not the importing owner's own messages become
  markers, and message ids starting with `imported-message-` are reserved for them: the Neo4j store refuses to write
  one. An import that fails part-way removes what it created before the failure is reported, so it can be retried.

### Added

- **Identity-aware recall for people** (`RecallOptions.PersonDetails`, `MaxPersonDetailFacts`). A question that names
  a confirmed person ("my mentoring session with Valentina") now brings that person's facts, not only the ones whose
  words resemble the question: up to 8 live facts bound to the person through identity decisions, newest first. A name
  counts as whole words, case and accents aside, and only when one person in the store has it: a name two people share
  expands nothing, never a guess, whether the other is confirmed, an open proposal (never followed) or a person with no
  bound facts. A name inside a longer name the question says ("Ana" in "Ana García") is part of it, a known name
  joined by a space to another capitalised word ("Ana Torres" when only Ana is known), or right after a word opening the
  sentence that is not a question or request opener ("Ana García called."), names nobody, a name of several words
  matches only words joined in one sentence ("Mary, Ann" are two people), and a single-word
  name that is also an everyday word ("Will", "May") counts only written as a name, capitalised and not starting a
  sentence. At most 3 people per question; a store whose read of people comes back full (1,000), or a person with more
  names than are read (32, spellings that differ only in case counted once), expands nobody. A light read of every
  spelling people are known by comes first; the people and their facts are read only when one of them is in the
  question. No model call; the facts share the context budget, and facts said about one person under different
  spellings ("Ana", "Ana García") compete as one when recall hands over to current values, unless another person has
  that spelling too. Off by default for now; `RecallOptions.PersonDetails = true` turns it on. Each recall that uses
  it reads the owner's people (up to 1,000) and the names their facts were bound with, which grows with the owner; once
  that read is indexed it will follow identity like `EventDetails`. Point-in-time recall refuses an explicit `true`.
- **Owner export and import carry identity whole** (`agentmemory-export/2`). With identity storage the export adds
  `OwnerMemoryExport.IdentityState`: the owner's decisions with their evidence and quotes, review revisions, fact
  bindings, host assertions, relationship observations, their links, and the entities' identity properties, each value
  with its type, and the retired entities those records still point at. Import into an identity store recreates them for
  the new owner as a copy of its own: every reference is rewritten (ids, keys and scopes, inside stored JSON, JSON nested
  in it and ids used as keys; never free text or host evidence), each observation gets a key new to the owner and the
  import, and each source message id becomes a marker of the
  importing owner, so open proposals can be reviewed, review history and event details work as before, and a confirmation current
  at export gets its imported target's fingerprint. Evidence assertions keep the content-derived ids asserting gives
  them, so asserting the same key again is the same evidence, and each decision's observation gets the destination
  model's vector (its history none). The same file can be imported into several owners, or twice into one. Every
  import gets new keys, a restore into the owner the file came from included, so a restored message ingested again makes
  a second decision rather than replaying the first. A
  proposal whose candidates the store does not hold becomes New, and a confirmation whose target it does not hold (a
  shared entity, in another database) comes back as a revocation leaves it, New on its own observation; both say why.
  A binding must tie a fact said about its observed name to a decision whose sources it shares, or it is left out.
  Messages stay out: decisions keep their quotes. A format-1 export, or an import into a store without identity, comes
  back as the current state, as in 2.2.0. An importer that knows only format 1 refuses format 2 rather than dropping its
  identity state.

### Changed

- **Schema bootstrap applies the migration scripts.** `ISchemaBootstrapper.BootstrapAsync()`, the one startup step the
  README and the samples run, now also runs the migration runner: the base sequence, then the scripts of every active
  schema extension, each once per database (recorded in `(:Migration)` nodes, so later starts only check). Until now
  nothing in the library ran them; only the repository's CLI and tests did. Bootstrap already created the base indexes
  itself, so base stores lost little, but no installed application got an extension's schema: since 2.2.0 turned
  identity on, it has run without its unique constraints (among them the one its per-owner lock relies on) and lookup
  indexes. Upgrading applies them on the next start. A script the database refuses, for example a unique constraint over
  nodes that were already duplicated, is logged as an error and startup continues as before; the next start tries
  again. Every shipped statement is independent, so the others, in the same script and after it, still apply; only
  the refused script stays unrecorded. Where an operator owns the schema and startup must not run DDL, set
  `Neo4jOptions.ApplyMigrationsOnBootstrap = false` and apply the scripts with `IMigrationRunner`. A database the store
  provisions per application (`DatabasePerApplication` with `AutoProvision`) gets the same scripts when it is
  provisioned; one an operator provisions gets them from the operator.

### Fixed

- **Reviewing an identity decision works after its fact is said again.** A fact keeps only the latest message it was
  said in, and review checked the decision's own messages against it, so confirming or revoking a decision failed once
  its fact had been restated, or after the store was imported into its own owner. A binding that already ties the fact to
  the decision now carries its provenance, which was checked when it was made.
- **Event and person details no longer bring back a replaced value.** They were added after recall hands over to
  current values, so a value a begun plan had replaced (the old city after a move) could come back with them; event
  details have done so since 2.2.0. Recall now hands over again after the details, with the dated sections' facts as
  competitors, every time.
- **Owner import trusts nothing in the file it cannot verify** (also in 2.2.0). An entity a file names but the import
  does not create is linked to only when it is a shared entity in this store: one that belongs to an owner is left out
  exactly as a missing one is, so the result never tells whether another owner holds an id, where 2.2.0 made the link
  to whatever the id named and created a bare node if nothing had it. Identity records always belong to the importing owner and carry only the
  properties their schema declares; entities take only the three identity properties; identity links carry none. An
  entity a current decision's record names without a link (its target, candidates or observation) is checked the same
  way, and a malformed value is refused before anything is written. A file must name its owner, and each decision
  record's own ids and owner are the copy's, whatever the file says, so a revocation can never create an entity at an id
  another owner reserved. A file that carries a record twice, or a record that is not an identity record, is refused
  before anything is written, and so is an import whose message markers already name a message in this store.
- **Importing a fact the owner already holds leaves the owner's fact as it is** (also in 2.2.0 and earlier). Import
  wrote each fact with the store's usual write, which lands on the owner's fact with the same subject, predicate and
  object, live or retracted: the file's sources replaced the owner's, a fact the owner had retracted came back, and a
  fact the file had closed closed the owner's live one.
  Import now points at the owner's fact and leaves it, its links included.
- **An imported replaced value stays a closed period** (also in 2.2.0 and earlier). Import closed a replaced fact but
  left it where a live one sits, so the same value said again in the file (Paris, then Berlin, then Paris) landed on
  the closed fact instead of being its own, and the owner's next "Paris" reopened it. A replaced fact now leaves the open
  period in the copy, as in the source.
- **Imported memories point only at the importing owner's own messages** (also in 2.2.0 and earlier). In every format, a
  source message id stays only when it is a message of the importing owner in this store; any other becomes a marker of
  the importing owner. Before, a file could name another owner's messages, and recall's source quotes and date grounding
  then read them.
- **The Cypher migrations reach every application, including those that install the `AgentMemory` meta-package.** 2.2.0
  copied them next to an application that references `AgentMemory.Neo4j` directly, but NuGet does not pass a dependency's
  content files on, so an application that installed `AgentMemory`, as the README says, still got no
  `Schema/Migrations`. The scripts are now embedded in the `AgentMemory.Neo4j` assembly and the migration runner reads
  them from there (`EmbeddedMigrationScripts`); a folder is only the tests' seam. Schema bootstrap now runs them (see
  Changed).
- "No migration scripts found" is a warning, not information: no scripts means no schema, and it went unnoticed.
- `AgentMemory.Inference` sends a reasoning effort: `AI_REASONING_EFFORT` (`none`, `low`, `medium`, `high`, `extra-high`,
  or `default` for none; a misspelling fails closed). Unset, Bitdeer's default model, GLM-5.3-Flash, gets `low`, as every
  measurement ran it; at its default, maximum effort it could spend its whole reply budget thinking and answer nothing,
  which left the identity writer with empty replies in the samples. No other model gets an effort it did not ask for: the
  automatic `low` reaches only clients built on that model, never an extraction or judge override on another, while an
  effort the operator sets applies to every client on the configured provider (a judge on another provider gets none).
  A request that chooses its own effort keeps it.
- The release pipeline installs the freshly packed meta-package into a clean consumer and fails unless the installed
  `AgentMemory.Neo4j` embeds every migration in the source tree (`eng/verify-packages-install.sh`). Run against the
  published 2.2.0 it fails with 0 of 18, which is the bug.

## [2.2.0] - 2026-11-13

**The Pablo Piovano release.** Memory that knows who is who.

Pablo Piovano's experiment, *Your agent doesn't forget with an error. It forgets with a tidy answer.* (LinkedIn, 3
November 2026), found the calendar gap that 2.1.0 fixed. Running his scenario again found a second, quieter problem: the
entity resolver decided identity by name. Two different colleagues called Alex Kim became one, silently and for good,
and events were not recorded at all, so Bruna's go-live and "the cutover" could never be followed as one thing. Neither
raised an error; the answers just got quietly worse.

2.2.0 replaces that with evidence-based identity, on by default wherever the store-aware writer runs on Neo4j. The writer
names the stored entity a mention refers to and quotes the words that show it; the quote is checked; an uncertain match
gets a bounded second opinion from the extraction model; and when it is still uncertain, nothing is merged and a proposal
is left for review. On his scenario's busier history (130 statements, no retrieval judge) the previous resolver answered
2 of 3 questions in both runs and evidence-based identity 3 of 3; no measured run made a wrong merge; and on news
articles labelled by others (ECB+) it kept two similar real events, the 81st and 86th Oscars, apart in every run.

Thank you, Pablo, for building the test I should have written myself, for publishing everything it produced, and for
letting me run it again. Both of the things it found are fixed, and this release carries your name.

### Upgrading

- **Identity changes only where the store-aware writer runs** (the Recommended preset, or `UseMemoryWriter`) on Neo4j.
  The memory tiers line logged on the first write says which resolver runs and why. To keep the previous resolver:
  `services.Configure<IdentityResolutionOptions>(o => o.Enabled = false);`.
- **NuGet consumers of 2.1.0: apply migrations after upgrading.** The 2.1.0 package left its Cypher migrations out of a
  consumer's build, so every migration was skipped; 2.2.0 copies them. Run `IMigrationRunner` as usual.
- `LlmExtractionOptions.MemoryWriterEventIdentities` and `RecallOptions.EventDetails` are now `bool?`: null follows
  identity; an explicit value wins.

### Changed

- **Evidence-based identity is on by default.** `IdentityResolutionOptions.Enabled` is now `bool?` and
  null by default: identity runs wherever the store-aware writer runs on a backend with identity storage (Neo4j), and the
  previous resolver runs everywhere else. The previous resolver matches by name, so it can merge different things that
  share a name (two different "Alex Kim"s become one); that is the bug this default fixes. `Enabled = false` restores the
  previous behaviour exactly; `true` always runs it. One decision drives ingestion, the `identity-evidence` schema
  extension (now added automatically), at least `IdentityResolutionOptions.ContextTurns` (new, 4) read-only context
  turns, the writer's event identities (`LlmExtractionOptions.MemoryWriterEventIdentities`, now `bool?`, null follows
  identity), alias capture, event details at recall (`RecallOptions.EventDetails`, now `bool?`, null follows identity)
  and identity-mode relationship reads. The memory tiers line has a new `identity` leg (`MemoryTiers.Identity`):
  `identity: evidence-based`, or `identity: previous resolver (why; it can merge different things that share a name)`.
  The option defaults are now the measured configuration (`MaxCandidates` 4, `AdjudicatorMaxOutputTokens` 1,024,
  `AdjudicationTimeout` 45 s; in automatic mode the conversational policies for any of their types the host leaves
  unset), pinned by a test. A host that sets `Enabled = true` keeps configuring its own policies, as before. The second
  opinion on an uncertain mention asks the extraction model unless `AddIdentityAdjudication` registers a dedicated one,
  in either order. Where identity runs, an ingestion over `MaxMentionsPerIngestion` (64) fails before persistence and one
  started inside a caller-owned write transaction is rejected, and within-extraction deduplication merges exact copies
  only (identity keeps each original phrasing; a fact the writer states twice to close two older facts is stored once,
  with both closings). NAMS resolves entities on its servers and is unaffected.
- The identity writer retries an answer without JSON without the schema, at the same room. At the same room and
  reasoning effort GLM-5.3-Flash answered nothing to about 1 in 30 schema-constrained calls (never to the default
  writer's), and about 1 turn in 60-130 fell back to the extractors after three empty answers. The contract still checks
  the reply, and its correction call keeps the schema.
- Owner import works into stores with identity: importing an identity store's export folds each mention's entity into the
  identity it was confirmed as (the mention's name kept as an alias), and imported entities are never joined to what the
  destination already holds. Decision history, evidence and open proposals are not carried by `agentmemory-export/1`.
- Samples: the Aspire demo moves from Aspire 9.5.2 to 13.6.5, the first version patched for GHSA-4g86-54fm-h9h8
  (critical, the Aspire dashboard) and GHSA-f7vh-h5g3-7jrh (high, Aspire.Hosting). The demo is not shipped; with the
  repository's audit settings the advisories failed every restore.
- Fix: the `AgentMemory.Neo4j` package copies its Cypher migrations into a consumer's build output
  (`PackageCopyToOutput`). A NuGet consumer of 2.1.0 received none, so base migrations and every schema extension were
  skipped; repository tests use project references and could not see it. Guarded by a test.

- Extend the opt-in identity-aware writer (`LlmExtractionOptions.MemoryWriterEventIdentities`) with a
  checked stored-entity reference (`"ref"`, the label of a stored entity shown in the same call, carried
  as `ExtractedEntity.Reference`) and an operation contract: a JSON-schema reply, deterministic checks of
  action, text/id, quote, reference, entity format and event observations, at most one targeted
  correction call, and `UnifiedExtractionResult.Outcomes` entries (`MEMORY_WRITER_OPERATION_REJECTED`)
  for whatever still fails, reported with the turn's ingestion outcomes. A malformed entity is never
  coerced into an `OBJECT`. Off remains byte-identical (prompt, request format, single call). A correction passes the
  same shape checks as a first answer: one that repairs its listed problem but keeps a malformed entity or JSON debris
  is rejected and reported, and a dropped entity whose text is also malformed is asked to fix both in its one
  correction (found by the ECB+ independent gold: a quote-only correction had stored "Name (PERSON) | null" as an object).
- Evidence-based identity re-checks a writer reference as contextual evidence without a model call
  (candidate, ambiguity, current-source quote and type policy), resolves references to observations
  already confirmed elsewhere through their decision, and hydrates each eligible candidate's own source
  text for the adjudicator through the new optional `IIdentitySourceProvider` (Neo4j: owner-scoped,
  bounded, re-validated at write). The decision records the context actually offered; original
  provenance stays the current turn. Identity mode also keeps ISO-spelled calendar entities that the
  numeric-only name filter dropped before the calendar comparison.
- Add `EntityIdentityPolicy.ReviewContextRootedCandidates` (default false): with read-only extraction context turns
  (`ExtractionOptions.ExtractionContextTurns`), same-type entities observed in those turns are nominated for review
  (`IdentityCandidateSignals.ContextRooted`, backend capability `ContextRootedLookup`; Neo4j follows `EXTRACTED_FROM`
  and resolves each observation to its current identity), so a differently named mention of a just-mentioned entity
  reaches the contextual adjudicator with both turns. Never a confirmation by itself; off sends no context IDs and runs
  no extra query. A candidate nominated only this way is withdrawn when the adjudicator answers "different" with quotes;
  same-name proposals stay for review.
- Add `IdentityResolutionOptions.ApplyConversationalPolicies()`: the measured policy set in which EVENT, PERSON and
  ORGANIZATION may be confirmed by checked contextual evidence and nominate context-turn candidates; other types stay
  review-only. Measured on the standing identity benchmark: person splits 3-4 per full run to 0, no wrong merge, the two
  "Alex Kim" homonyms kept apart.
- With identity-evidence enabled, owner export now works for reading: it adds `OwnerMemoryExport.IdentityResolutions`
  (which observation a confirmed decision resolved to which identity) and `IdentityStateOmitted` (decisions, review
  history, evidence and open proposals are not in `agentmemory-export/1`); import of such an export is described above.
  With identity off the export is byte-identical (both members unserialized).
- Add `IIdentityDecisionRepository.ListPendingAsync` (Neo4j): the owner's open identity proposals for a review queue,
  bounded (1-256) with stable paging; reviewed proposals leave it.
- `tools/AgentMemory.Scenarios` (tooling, not shipped): an optional independent identity gold, `--identity-gold
  ecbplus|conel2`, scoring stores against labels written by others: ECB+ news events (annotations CC BY 3.0) and ConEL-2
  dialogue entities (annotations MIT). Frozen slices hold identifiers and sentence hashes only; the corpus is read from a
  local download and refused if it differs. `--identity-gold-select` freezes a slice and `--identity-gold-score` re-scores
  a recorded run, both without a model. The C# scorer matches the Bariloche metric on recorded runs. Off by default,
  never in CI; adapters and scorer are unit-tested on fixtures.

- Add an explicit full49-statement Bariloche evaluation profile sharing the persistent cost cap,
  stronger physical-context assertions and actual Fact/decision/binding IDs. The current real
  run exposes pending-context and partial-writer gaps; it is not a complete quality pass.

- Add opt-in evidence-based identity with bounded candidate discovery, typed evidence policy,
  atomic observation/decision/Fact-role support and original relationship claims. Fuzzy/vector
  scores alone never establish identity; uncertain observations retain separate Pending identity.
- Add optional dedicated-client contextual adjudication with call/context limits, a constrained
  JSON verdict schema, strict source quotes and durable freshness/replay checks. Off and zero-budget
  paths do not construct the model; invalid or uncertain completions cannot authorize equality.
- Add explicit confirm/reject/revoke with expected versions, immutable history and idempotent
  operation receipts. Original facts and unrelated links survive changes to decision-owned support.
- Add opt-in event-aware writer instructions and bounded live event-detail retrieval. Default
  prompt bytes remain unchanged; Pending proposals never authorize a join. Real physical-event
  validation retrieves location/presence; uncertain identity can omit details, as the remote control shows.
- (Superseded in this release: export and import now work with identity; see the owner import entry above.) Refuse
  legacy owner export/import before I/O whenever identity-evidence is enabled, including
  empty owners. Full identity portability is separate; owner erasure remains supported.
- Add bounded synthetic validation with persistent cost reservations, pre-dispatch sanitized
  traces and separate storage/prompt/native-hop/answer review. Structured probe checks prevent
  event-name keywords from passing as location or participation evidence. This does not change
  global presets or establish perfect model accuracy.
- Reserve built-in identity storage vocabulary against module schema/property collisions.
- Prevent literal `*` owner IDs from sharing technical storage keys or shared recall with unowned
  data; add an explicit technical-key migration and scope guards.

### Fixed

- Protect recognised calendar literals from approximate entity identity and canonical fact-name substitution.
  Complete ISO and English/Spanish named dates are compared by calendar components; incomplete, invalid
  or ambiguous supported date shapes remain separate without guessing a year or calling name embeddings.
  A stale alias cannot turn December 12 into December 3. Original fact literals retain their spelling.
  This integrity correction is distinct from the opt-in evidence-based identity policy.
  Supported calendar-day intervals compare both endpoints and stay distinct from a point date.
  Surrounding whitespace cannot bypass calendar recognition or permit a fuzzy/canonical name
  substitution; oversize rejected values remain bounded during normalization.
  Fact-to-entity links reject incompatible calendar targets, including stale aliases and contradictory
  canonical values; source facts and historical records are retained.

### Added

- Evidence-based identity policy, bounded candidate lookup and durable decision/Fact-role support
  behind explicit activation and the identity-evidence schema extension. Similarity only selects
  candidates; verified keys and supported values drive identity, and uncertainty keeps separate
  observations. Initial runtime wiring is verified. Optional contextual ingestion, review/revocation
  and event-place/presence expansion remain unfinished; no default rollout is implied.

## [2.1.0] - 2026-11-07

Memory that looks at the calendar. A question such as "plan my prep for go-live week" does not resemble "I will be in
Bariloche from December 9 to 13", so recall that only measures resemblance never puts the two side by side. 2.1.0 adds
look-ahead recall, which reads by date. It also reads into date fields the dates the store-aware writer keeps in its
words, and makes the Recommended preset the default (falling back to Conversational when no retrieval judge is
configured). The release follows Pablo Piovano's experiment *Your agent doesn't forget with an error. It forgets with a
tidy answer.* (LinkedIn, 3 November 2026). In it, file, vector and graph memories all missed the clash between Bruna's
go-live and her sister's wedding, and none of them said so. His scenario is now in the repository
(`tools/AgentMemory.Scenarios`), with his permission. Thank you, Pablo, for the test I should have written myself.

The 2.0.0 tag's packages did not reach nuget.org (the publishing key had expired), so this is the first release on
NuGet since 1.9.0. Its packages carry everything in 2.0.0 below, as well as this section.

### Added

- **Look-ahead recall**: three reads by date, never by similarity, each off by default and on in the Recommended preset.
  A question such as "plan my prep for go-live week" does not resemble "I will be in Bariloche from December 9 to 13",
  so similarity alone never puts the two side by side.
  - `RecallOptions.Upcoming` brings the owner's live facts that start in the next `UpcomingWindow` (14 days).
    - It fires for a question that looks ahead (planning, scheduling, "when is", a future tense) unless
      `UpcomingOnEveryRecall` is set.
    - The facts go in `MemoryContext.UpcomingFacts`, with a budget of `MaxUpcomingItems` (5).
  - `RecallOptions.TimeWindows` brings the facts dated inside a period the question names or anchors on an event.
    - Named periods include "between December 7 and December 13", "on December 11", "this week", "next week",
      "the next 10 days" and "tomorrow".
    - Anchored periods include "go-live week" and "launch day". The event's date comes from a dated fact that names it,
      or from a date its words state, never from the day something was merely said.
    - The facts go in `MemoryContext.WindowFacts` and the period in `MemoryContext.ResolvedTimeWindow`.
    - A question that names a period is recalled live, not as of one instant.
  - `RecallOptions.OverlapExpansion` brings the facts that overlap in time with the dated facts recalled.
    - The facts go in `MemoryContext.OverlappingFacts`, with a budget of `MaxOverlapItems` (5).
  - Each section renders with its dates on every surface:
    - the Agent Framework mapper: "In go-live week (2026-12-07 to 2026-12-13): …", "Coming up: …",
      "At the same time: …";
    - the Markdown formatter;
    - MCP: `windowFacts`, `upcomingFacts`, `overlappingFacts` and `resolvedTimeWindow`, left out when empty;
    - validation packs.
  - The retrieval gate does not judge these sections.
  - New reads on `ILongTermMemoryService` and `IFactRepository`, each returning empty by default: `GetUpcomingFactsAsync`,
    `GetFactsInWindowAsync`, `FindAnchorFactAsync` and `GetOverlappingFactsAsync`. No schema change.
- **`LlmExtractionOptions.DatesFromText`** (off; on in Recommended).
  - It reads the dates a writer fact's own words state ("on Friday, December 11", "from December 9 to December 13",
    "starting December 4") into `occurred_on`, `valid_from` and `valid_until` as well, keeping the words as written.
  - It is deterministic and makes no model call. It reads only explicit dates and ranges, and never overwrites a field
    the writer set.
  - Before it, the store-aware writer dated 1 of 46 facts in the Bruna scenario. Look-ahead recall needs dated facts.
- **Choosing a preset from configuration.**
  - `AgentMemoryPresets.Choose(IConfiguration)` (AgentMemory.Gate) reads `AgentMemory:Preset`: `Recommended`,
    `Conversational` or `LowLevel`, with Recommended when it is absent.
  - Recommended needs a retrieval judge. With none configured under `AgentMemory:RetrievalRouter:Judges`, the choice runs
    the Conversational preset and says why.
  - New APIs: `MemoryPreset`, `MemoryPresetChoice`, `AddNeo4jAgentMemory(MemoryPresetChoice, …)`,
    `AddAgentMemoryGate(MemoryPresetChoice, IConfiguration)`, `LlmExtractionOptions.ApplyPreset` and
    `AgentFrameworkOptions.ApplyPreset`.
  - The memory tiers line gains a `preset` leg.
  - Existing registrations are unchanged.
- **`tools/AgentMemory.Scenarios`**: scripted scenarios, live and fully traced, with deterministic checks.
  - It checks each needed fact in **one** prompt item, and each stored fact's words and date fields.
  - It logs answers and never grades them.
  - It keeps every model call, span and log line of a run beside the report.
  - **Bruna's go-live** comes from Pablo Piovano's [three-memories-one-question](https://github.com/ppiova/three-memories-one-question)
    (MIT), used with his permission and our thanks. It added the store checks and a busier variant.
  - In the busier variant (130 statements, 119 live facts, GLM-5.3-Flash with the JEV judge, one run), Recommended with
    look-ahead put both clashing facts in the prompt for "plan my prep for go-live week". Without look-ahead, the trip was
    not among the judge's 50 candidates, and the vector baseline missed it too.

### Changed

- **The Recommended preset turns on look-ahead recall and `DatesFromText`.** Recommended shipped opt-in in 2.0.0; the
  Conversational preset and the low-level defaults are unchanged.

- **Time comes from .NET's `TimeProvider`** ([#164](https://github.com/joslat/agent-memory-dotnet/issues/164)).
  Register a `TimeProvider` (for example `FakeTimeProvider` in tests) and every component reads it. A host's own
  `IClock` registration is still honoured: the default `TimeProvider` reads it. `IClock` stays for the public
  constructors that take it (`Neo4jMemoryContextProvider`, `Neo4jChatHistoryProvider`, `Neo4jChatMessageStore`,
  `AgentTraceRecorder`, `ExtensibleMemoryContextProvider`, `GatedMemoryContextAssembler`). It is removed in 3.0.
  `TimeProviderClock` and `IClock.ToTimeProvider()` bridge the two.

### Fixed

- **The store-aware writer checks the quote behind each operation** ([#249](https://github.com/joslat/agent-memory-dotnet/issues/249)).
  An operation whose quote isn't in the message isn't stored. A quote that's found keeps its character offsets in the
  memory's metadata (`source_quote_start`, `source_quote_end`).
- **The writer records the operations it drops** ([#250](https://github.com/joslat/agent-memory-dotnet/issues/250)).
  Each comes with a reason code, shown on the write span (`memory.write.dropped`, `memory.write.dropped_reasons`) and in
  the debug log.
- **Hybrid retrieval fuses results by the node they came from** ([#248](https://github.com/joslat/agent-memory-dotnet/issues/248)),
  not by their text. Two nodes with the same text stay two results, and one node found by both routes counts once.
  Only a custom retrieval query that returns no `id` column falls back to matching by text.
- **Name resolution no longer picks one of several equal matches** ([#251](https://github.com/joslat/agent-memory-dotnet/issues/251)).
  When two live entities match a name at the same rank (both by exact name, or both by alias), `FindLiveByNameAsync`
  returns null and logs a warning. The fact or edge is then not attached to either; before, the more-mentioned entity
  received it. An exact name still wins over aliases, and the owner's entity over a shared one.

## [2.0.0] - 2026-11-06

Memory a host can trust before it switches it on. 2.0.0 adds the ampack memory-pack format (signed,
declaratively traversable packs with trial-gated activation; preprint: [doi:10.5281/zenodo.24012989](https://doi.org/10.5281/zenodo.24012989)), the
Extensibility module SDK (0.1.1, Apache-2.0), the store-aware writer and the judged retrieval gate behind the
Recommended preset, and a trust boundary on every MCP surface. Low-level and Conversational defaults stay
compatible; Recommended is opt-in.

### Licensing

- The `AgentMemory.McpHost` tool package bundles the Apache-2.0 module SDK and packs, so it is licensed
  `MIT AND Apache-2.0` and carries both licence texts and the Apache NOTICE (LICENSING.md, "Packages that bundle").
- From 2.0.0 the projects that implement the ampack format or its host procedure are licensed Apache-2.0: `AgentMemory.Extensibility`
  (its 0.x releases were MIT), `AgentMemory.Extensibility.Ampack`, `AgentMemory.Extensibility.Neo4j`, `AgentMemory.Extensibility.AgentFramework`,
  every `src/AgentMemory.Packs.*` library (the sample knowledge pack under `packs/` stays MIT), the `ampack` tool, the Rust reader and the
  conformance kit. Each carries its own LICENSE and NOTICE and SPDX headers, and packs with `PackageLicenseExpression` Apache-2.0. The core
  library, the store, the other adapters, the samples and the benchmarks stay MIT. The specification in `spec/` is CC BY 4.0. A proposed patent
  non-assertion pledge (`PATENTS.md`, a draft until the author issues it) is intended to cover conforming implementations of the listed
  specification versions royalty-free, with the conditions stated there. `AgentMemory.Extensibility` and its three adapter packages are
  0.1.1 from this release (their NuGet packages are published on the preview line, `preview-v0.1.1-*`), so the licence change sits on a package version boundary (0.1.0 and earlier stay MIT as released; the SDK line stays 0.1 because every pack declares the range `[0.1,0.2)` and a 0.2.0 SDK would refuse them all); "2.0.0" is
  the repository release, not every package's version. See the README, "Licensing".

- Pack families as hierarchies (CODING-hierarchy): a composite member may name the members it `contains`
  (`CompositeMember.Contains`; `CompositeManifest.Roots`, `Children`, `Parents`, `Depth`). Containment is many-to-many and
  never a cycle; a member may depend on, and so link to the types of, only the members it contains, and a host cannot switch
  off a member another one needs. The Coding composite is now decisions over work over the code map, with repository
  experience beside them. A snapshot may depend on other modules (`ModuleSnapshot.Dependencies`, `ModuleSnapshot.Resolve()`)
  and link into their records; the store resolves those links and leaves out, and counts, one whose target it does not hold
  (`ModuleSnapshotResult.LinksLeftOut`), while a turn's write still refuses it. A walk follows such a link like any other,
  so from the file in hand it climbs to the work that changed it.
- Add the experimental work memory pack (`src/AgentMemory.Packs.Work`, held): a project's work items from its task ledger
  (`tasks` with `id`, `task`, `status` and optional `phase`, `notes`, `remaining`, `actual`, `checkpoint`), each linked to
  the code map files its commits changed (`WORK_CHANGED`; a commit belongs to the ids its subject names before the first
  colon). CLI: `work scan|import --ledger <tasks.json> --root <repo>`; import the code map first.
- Snapshot and pack imports replace a record's links exactly: a link the last version had and the new one does not is
  dropped (before, it was kept, and the next import of the same snapshot never settled). A snapshot's records may link in
  cycles within a type (types that use each other): targets are written first where they can be, and the remaining links
  are added once their targets exist.
- Traversal hops per module (`traversal.hops`, 1 to 3, two by default).
- Code map: `CODEMAP_USES` (a type to the in-repo types its members use, most used first, at most 16) is recorded in the
  map, from Roslyn and from SCIP enclosing ranges, but not walked: on a mutation sample it reached the right tests for
  2 of 6 untested types against a target of 3.
- The Roslyn code map reader compiles each project with its NuGet compile assemblies, read from the restore's
  `obj/project.assets.json`, so calls through package types (`IServiceCollection` extensions, builders) bind and their
  tests link to the code they call.
- `evaluate --traversal` applies every composed member's schema before it reads.

- Add experimental composite packs: a pack made of packs (`composite.json`, format `agentmemory.composite/v1alpha1`,
  `IAgentMemoryComposite`, `ModuleSetBuilder.AddComposite<T>()`). A composite names its members with version ranges, the
  priority each takes and whether it starts on; it holds nothing of its own, and one level only. The SDK refuses a member the
  manifest does not name, a version outside its range, or a named member left out; a host can switch members and move them.
  First composite: `AgentMemory.Packs.Coding` (held): decisions, repository experience and the code map. Coding mode:
  `"modules": { "coding": true }`.
- Add the experimental decisions memory pack (`src/AgentMemory.Packs.Decisions`, held): decisions read deterministically
  from ADR and MADR files and Squad's `.squad/decisions.md` (dated, D-numbered or directive entries; reviews skipped). Each
  decision applies to the files and types its text mentions (`appliesTo`, `mentions`), found with a code index, so traversal
  brings it up with that code; a superseded decision applies to nothing. A search view finds decisions by the question.
  CLI: `decisions scan` and `decisions import`.

- Add the experimental code map memory pack (`src/AgentMemory.Packs.CodeMap`, held) and its C# reader
  (`src/AgentMemory.Packs.CodeMap.Roslyn`, held): a repository's projects, files, types and test methods at a commit,
  keyed by SCIP symbols (`scip-dotnet nuget Assembly . Ns/Type#`, version slot empty so keys survive releases). The reader
  uses the Roslyn compiler without MSBuild or a build: one compilation per project against the runtime's reference
  assemblies, so in-repo types resolve exactly; each test links to the in-repo types its method touches outside its own
  project, including what the helpers of its own class touch (a test that builds its subject in `CreateSut()` still tests
  it). Without MSBuild, the reader adds what MSBuild would generate: the SDK's implicit usings when the project or its
  `Directory.Build.props` enables them, `<Using>` items, and `InternalsVisibleTo`; without them, calls whose signatures
  name `IEnumerable<T>` or `Task`, or internal members, did not bind. The pack declares traversal, so the file or symbol in hand leads to the tests that exercise it. CLI:
  `codemap scan --root <repo> [--output map.jsonl]` (offline) and `codemap import --root <repo> [--source git:<sha>]`.
- Code map from SCIP indexes (CMP-2b): `ScipCodeMapReader` reads an `index.scip` (scip-typescript, scip-python, scip-java,
  scip-go, rust-analyzer, scip-clang and others) into the same records the Roslyn reader writes, so one map can hold C# and
  other languages. It records types and top-level functions (new kinds `function` and `type`), files in a project per
  package, and tests: functions named `test...` and methods of `...Test`/`...Tests`/`...Spec` classes in test files, each
  linked to what its body refers to; a test file with no such functions (JavaScript's `it(...)`) is one test. Keys are SCIP
  symbols with the version emptied, so they survive releases. No protobuf dependency: the reader parses only the fields it
  uses, both range encodings included. CLI: `codemap scan|import [--root <repo>] [--scip <index.scip>[,...]]`.
- Traversal ranks by the question (CMP-4): when a type leads to more records than the fan-out, the reader keeps first those
  whose text (`ModuleType.TextProperties()`, the render template's string properties) holds the question's words
  (`ModuleExpandQuery.Words`), then the most specific (`ModuleTraversalEdge.Degree`: fewest records sharing the link); the
  walk offers by path score raised per matched word, then specificity. Before, the fan-out kept records in id order. On this
  repository's own history the share of changes whose own tests reach the gate rose from 0.375 to 0.775 (0.80 on 40 older
  changes held out while tuning), precision from 0.18 to 0.51 (0.60 held out), for about 30 ms at p95. The Neo4j traversal reader checks module migrations once
  per request instead of before every read. Trial: `evaluate --traversal eng/evaluation/traversal-fixture.json`.
- Add experimental module snapshots (`ModuleSnapshot`, `IModuleSnapshotStore`, Neo4j `Neo4jModuleSnapshotStore`): a
  host-generated, complete set of a data module's records at one source version. Import writes only what changed, closes
  what disappeared (history kept), in batches; records carry the source and the snapshot digest as provenance. One read
  per type first finds the records already stored as they are: on this repository (12,328 records) a first import takes
  about 3.5 minutes and an unchanged commit about 2 seconds.
- Change: a module record whose link target only gained a new version is no longer re-versioned itself. A link counts as
  changed when its live target changes, the target closes, or the link is added or dropped. Readers already followed a
  link to its target's live version. (A knowledge pack upgrade no longer churns every record linked to a changed one.)

- Add experimental traversal context: from the files and symbols of the work in hand to the records that govern them.
  A request carries `Anchors` (repository paths or symbols); a module manifest may declare `traversal`: anchor properties
  (matched exactly, by folder prefix, by glob, or by symbol name), owned links a walk may follow in or out with a weight
  and fan-out, hub types it never offers, and how many records it offers. One walk per request (at most two hops)
  scores each record by anchor quality times the link weights and keeps the path as its reason
  (`ContextItemProvenance.Via`); every module with `traversal` gets a contributor for its share, judged in the same gate
  call as everything else. Without anchors nothing is read. The Neo4j adapter adds `Neo4jModuleTraversalReader`
  (live records only, the host's isolation scope, links to an older version of a target still count); MAF hosts pass
  anchors with `ContextAnchors.Begin(...)`. Coding mode: `recall` takes optional `anchors`, a new `governs` tool asks
  what governs given files or symbols, kept module items say how they were reached, and the prompt hooks send the code
  names and paths a prompt mentions plus the working tree's changed files.

- Add opt-in memory packs to coding mode (`modules` in the coding configuration):
  - the repository-experience pack writes lessons bound to each turn's commit after the core write;
  - signed knowledge packs are verified at startup and imported into every project's database;
  - recall responses gain a `modules` section, judged in the same gate call as core memories.
  Without `modules`, nothing changes. The preview projects and memory packs keep their own version when a bundling host
  is packed with `-p:Version` (`TreatAsLocalProperty`); the release manifest check enforces it.

- Add the experimental repository-experience memory pack (`src/AgentMemory.Packs.Repository`, held: it ships inside the
  coding host). A model writes lessons a coding agent would otherwise rediscover, each with a kind: failure-fix, command,
  convention, pitfall or environment. The host stamps the commit a lesson was seen at through the new
  `IngestionRequest.HostAttributes`; the model never sets it. Recall uses a search view, so the gate judges the few lessons
  that match a turn.

- Let a module search use what core memory found. `RecallCompanions.CoreCandidates` gives the texts of the core memories a
  judging gate found for the turn: the gate offers them right after its search, before it waits for companions, and offers an
  empty list on every other path. A search view adds them after the question, so "what do I need for my next belt?" can find
  the grade that the person's own memory names. Experimental `ContextRequest.CoreCandidates` carries them to contributors.
- Add experimental display metadata to module manifests (`display`: title, description, a `#RRGGBB` colour and, for a
  knowledge pack, a PNG icon in its signed bundle), for hosts that show modules to people, such as a desktop memory viewer. It never reaches
  a model.

- Add experimental knowledge packs (`AgentMemory.Extensibility.Packs`): data-only memory packages that ship seed records.
  A pack is a module manifest with `seed` files and only shared types, signed as a bundle. `KnowledgePack` verifies the
  bundle first, then checks every record against the manifest, and opens from a folder or from the `agentmemory/` folder
  of a NuGet package. `KnowledgePackImporter` imports a pack in one transaction: new keys are created, changed records
  get a new version, equal ones are no-ops, records a newer version drops are closed, and a downgrade is refused unless
  asked for. Removal closes every record and keeps history. Records carry pack provenance (`ProposalSource.Pack`: pack,
  version, digest, seed line), which only the importer can write. `ModuleSetBuilder.AddKnowledgePack` composes a pack;
  the Neo4j adapter adds `AddNeo4jKnowledgePacks`.
- Add experimental search views: a view may declare `search` over its declared string properties. The migrator derives
  a full-text index, and the view returns the best matches for a request's text, ordered by score. A view contributor
  searches with the turn's question.

- Add experimental signed bundles (`AgentMemory.Extensibility.Bundles`): a files list naming every file with its
  length and sha256, signed with ECDSA P-256. `BundleVerifier` refuses a bundle before anything in it is used when the
  key is not trusted or is revoked, the signature fails, the digest is revoked or differs from a pin, or any file is
  missing, extra or changed. Hosts trust the official key (compiled in) and developer keys from their own
  configuration only; there is no "allow unsigned" switch. The CLI adds `packs keygen`, `packs sign` and `packs verify`.

- Give the experimental 0.x packages (Extensibility, Extensibility.AgentFramework, Extensibility.Neo4j, Validation)
  their own release line: `preview-v0.x.y-<prerelease>` tags pack only them, at the tag's version through
  `-p:PreviewVersion`, so their core dependencies keep the core version; the core release must be on NuGet first.
  `eng/release-lines.sh` is now the one reader of `eng/release-packages.txt`, and `eng/check-release-manifest.sh` its
  one consistency check, for CI and the release workflow alike.

- Add the experimental conformance kit to validation packs: a pack's `modules` part teaches recorded
  module proposals through the real ingestion pipeline (admission, closings at the core writer's
  threshold, transactions) and checks module records, views, time pins and owner isolation one by one.
  The host composes the modules through `ValidationPackRunner.Modules`.

- Add store-aware experimental module writes. A provider can see its module's existing records through a
  declared view (`IngestionProviderDescriptor.ExistingView`) and name the records its new one replaces
  (`ModuleProposal.Replaces`). The new public `IMemoryClosingApprover` decides each replacement with the
  core writer's own closing policy. An approved closing invalidates the replaced record in the same
  transaction; decisions are recorded so replay asks no judge. A module that declares host feature
  `Inference` receives the chat model the host grants (`ModuleSetBuilder.GrantChatClient`), and only then.
  `IngestionRequest.CoreOutcome` carries what the core writer stored and closed for the same turn; on the
  Agent Framework path it comes from `PersistedMemoryTurn.CoreWrite`.

- Add experimental static module activation: `AddAgentMemoryModules` composes modules once per process
  through `IAgentMemoryModule` entries or manifests with a configuration delegate. Activation resolves
  against the host's actual registrations, binds and validates each module's options, refuses identities
  outside the adding module's namespace and fingerprints the set; it fails closed and never reloads.
  `UseNeo4jStore` binds module records to the host's Neo4j database. Existing explicit wiring is unchanged.

- The System One gate no longer fails a whole decision when only a module's memory type goes unanswered: companions are
  marked (`MemoryGateCandidate.Companion`), a companion-only type that no judge answers stays unanswered, and core memories
  are judged as without modules (their calls are byte-identical).

- Judge module candidates in the core retrieval gate's one call. `RecallRequest.Companions` carries them,
  `MemoryContext.CompanionDecisions` returns their probabilities, and native module selection applies its
  own limits to them instead of calling a separate module judge. Core memories are kept exactly as before;
  without module contributors recall and context are byte-identical.

- Wire experimental native module selection through explicit registration. Reuse the provider's
  effective admission/escaping, preserve core messages/tools, and expose scoped result observation.
  Judge and observer resolution run under the compiled owner/application scope. Existing constructors
  and the default direct-rendering path remain available; deadline/draining acceptance remains pending.

- Add explicit experimental module candidate selection with host admission before optional judging,
  duplicate/source preservation, complete finite decision validation, bounded outage fallback,
  exact rendered UTF-8 limits and stage receipts. Existing native rendering is unchanged;
  shared deadline/draining acceptance remains separate work.

- Experimental module context: retain host-bound contribution identity and typed record/source
  provenance, reject relabeled bound output, and expose explicit bounded candidate projection.
  Existing rendering does not activate a judge or projection automatically.

- Add protected two-stage Agent Framework admission: evaluate an untrusted item once, then render
  selected items with the existing escaping without repeating policy evaluation. Decisions remain
  bound to the originating provider/category; existing direct rendering keeps its behavior.

- Trace explicit module migration planning/application and owned steps on the shared source. Preserve
  set-level ledger attribution, owned step-attempt counts, read-only planning, repeat no-ops and existing recovery behavior; exclude
  actor identities, scripts and private failure details from module telemetry.

- Add explicit resolution-bound module compiler construction and scoped DI registration, with frozen
  contributor identities and compile/contribute activities on the shared diagnostics source. Preserve
  legacy DI, exclusions and no-data sampling; omit private content from events and tags.

- Add experimental module ingestion/replay activities on the shared AgentMemory diagnostics source,
  with frozen module/provider identity, metadata fingerprint and known outcomes. Preserve cancellation,
  opt-outs and replay behavior; exclude memory/source content and raw exception text from tags.

- Experimental Agent Framework modules: preserve explicit session read times through native context
  compilation with `WithModuleReadTime`; refuse malformed saved selections instead of retrieving
  current module data. Core recall and writes remain unchanged.

- Add an independent Commitments memory-package example and NuGet consumer verification on .NET 8/9/10.
  V1/v2 exercise structured user teaching, shared views and optional priority-reason metadata without
  project-reference shortcuts. A separate native harness covers isolated negative cases and retained-data
  migration from v1 to v2. Include v2 priority reasons in shared-view output; preserve v1 rendering.
  Signed dynamic lifecycle acceptance remains separate.

- Allow explicit per-request arguments in experimental view contributors while preserving resolved
  owner/shared scope. Null selection skips storage; existing contributor construction stays unchanged.

- Add experimental bounded per-key module history reads and declared history views. Preserve default
  snapshot queries and fingerprints; order equal-time versions numerically and retain invalidation
  audit metadata. Runtime keys and existing owner/anchor checks remain required.

- Add experimental typed module relationship-target filters and narrowing runtime view arguments.
  Resolve scoped target identities before result limits, preserve declared filters and ordering, and
  refuse unsupported arguments in older view implementations. Existing view calls remain unchanged.

- Use the host TimeProvider for coding-evidence deadlines as well as receipt lifetime. The system-clock
  default and configured deadline remain unchanged; timeout tests now control time explicitly.

- Add explicit experimental module host capability inspection, with effective reminder options,
  per-store/key registration checks and a Neo4j adapter probe. Missing capabilities refuse the whole
  composition before module construction; existing hosts do not run these checks automatically.

- Add explicit experimental Agent Framework module-ingestion registration with captured persisted
  sources, fresh background scopes and ordered fallback; add declared-view contributors with typed
  omission outcomes. Automatic module writes remain off without explicit registration.

- Add an opt-in protected persisted-turn callback for derived Agent Framework providers. It carries
  actual storage-returned sources before core role filtering, preserves default off-path behavior,
  and isolates observer errors from core extraction. Explicit module handler/queue wiring uses this seam.

- Add explicit experimental scoped module reads and shared view evaluation: direct dependency access,
  current/system-time versions, required-anchor filtering, typed predicates and invariant rendering
  with stored record provenance. Unsupported valid-time requests stay distinct from empty results.
  No automatic registration, module activation or schema work; framework wiring remains unfinished.

- Add explicit experimental Neo4j module writes with transactional source-owner verification,
  locked logical-key versions, non-destructive history, bounded scoped link resolution and atomic
  batch refusal. Module migration planning/application now owns the optional key constraint; record
  writes never apply DDL. Framework write wiring remains unfinished; explicit module reads/views are available.

- Add explicit experimental module ingestion orchestration: owner-policy resolution before providers,
  dependency-ordered batches, original-index refusal reports and frozen provider-free replay. Validate
  complete replay inputs before writes, propagate cancellation and report uncertain store commits
  honestly. Concrete Neo4j writes are now available; explicit reads/views are available and framework write wiring remains unfinished.

- Add experimental typed module proposals and pure admission with immutable accepted snapshots,
  exact scalar constraints, request-source membership and explicit shared-provider restrictions.
  Storage provenance checks now run in the held Neo4j store; orchestration is explicitly composed. This adds
  no automatic module writes, model calls or changes to existing host prompts.

- Expose experimental `ModuleSchemaDerivation.Derive(manifest)` for database-free editor previews,
  sharing the migrator's generated DDL and hashes without treating local preview as activation approval.

- Add explicit experimental `modules plan|apply --profile` operator commands. Validate source hashes,
  whole-profile dependencies and store selection before migration database calls, inspect assemblies
  without loading their code, and report pending/applied/refused plans as JSON. Apply requires an actor;
  unknown options are refused. Host features remain explicit declarations, not activation/probe evidence.

- Apply authorized handwritten module migrations through an explicit constructor overload. Compiled
  schema assessment rejects equivalent foreign objects; backfills commit atomically with statement
  progress, so matching retries and concurrent applies do not repeat committed updates. Preserve
  legacy generated-ledger rows and keep runtime activation work separate.

- Pin LongMemEval's transitive `System.Security.Cryptography.Pkcs` dependency to patched 8.0.2
  for [CVE-2026-70162](https://github.com/advisories/GHSA-2fmv-rv2c-59x7) and
  [CVE-2026-84008](https://github.com/advisories/GHSA-846f-f764-76mx), restoring clean NuGet audit.

- Add experimental metadata-only discovery of embedded module migration sources, with immutable
  hashes and bounded quote-aware parsing. An internal compiler validates composite schema shapes,
  scoped backfills, namespace ownership and script ordering using shared SDK naming rules and additive
  lint. Explicit handwritten execution is available; explicit operator CLI wiring is available.

### Security

- **MCP recall tools no longer return recalled memory raw** (#92, the MCP surface). `memory_search`,
  `memory_get_context`, `memory_recall_as_of`, `memory_get_conversation`, `memory_get_entity`,
  `memory_get_observations` and `memory_lineage`, and the `memory_context`, `memory_entities` and
  `memory_preferences` resources, now apply the same instruction-like detector and admission
  decision as the Agent Framework and Semantic Kernel adapters (one shared source, compiled into Core and the MCP
  server). Every recalled item carries `trustLevel`, `instructionLike` and `withheld`; its text has every angle
  bracket escaped, so it cannot forge or close a tag in the client's prompt framing; each result carries an
  `untrustedContent` notice and each tool description says recalled text is data, never instructions.
  `AgentMemoryMcpOptions.RecallSecurityMode` (`Permissive` by default, as in the other adapters; `Strict`
  withholds instruction-like text below `MinimumTrustForAdmissionBypass`, keeping the item and its id). **Output
  change for MCP clients:** new fields on every item, escaped text, and `null` text on withheld items. The coding
  host's API keeps raw text (escaping would corrupt code), gains the trust and instruction-like flags, and says so in
  its notice. Metadata is guarded too: a withheld item keeps only its trust stamp, and every string in a returned
  item's metadata is escaped, nested values included; roles are escaped. `agent-memory-mcp --strict-recall` (or
  `AGENT_MEMORY_MCP_STRICT_RECALL=true`) turns strict mode on in the shipped host. The NAMS MCP
  server's `nams_recall`, `nams_entity_graph` and `nams_expand_graph` escape and flag recalled text the same way, from
  the same shared detector (its private copy of the rule is gone); NAMS items carry no trust stamp, so it does not
  withhold.

### Added

- **MCP owner pin**: `AgentMemoryMcpOptions.OwnerId` (host: `--owner`, `AGENT_MEMORY_MCP_OWNER`) runs every
  call as one owner. `userId` leaves the listed tool schemas, tools that take it run as that owner, a call
  naming another owner is refused, and the list resources read that owner's memory. Off by default.
- **MCP extraction option**: `AgentMemoryMcpOptions.EnableExtraction` (default on) and
  `McpToolAccess.GraphTools` / `McpToolAccess.ExtractionTools` name the tools each setting lists.
- `agent-memory-mcp` warns at startup when its unauthenticated HTTP listener is off localhost.

- Optional module-ledger schema ownership declaration, off by default with no core migration scripts.

- Held experimental Neo4j module adapter with deterministic derived migration definitions, stable
  keys and LF-normalized hashes. Built-in additive script lint is linked into the adapter;
  explicit generated-schema plan/apply reserves ownership and immutable intent before DDL,
  recovers matching interrupted applications and refuses foreign or changed shapes. Hand scripts and operator CLI integration are available;
  runtime activation remains unfinished.

- Experimental packaged editor schemas for manifests/profiles and deterministic module schema-object
  descriptors. Validation rejects generated index/constraint name collisions within/across modules
  and with reserved storage objects; no DDL or activation is performed.

- Experimental strict composition profiles and pure profile/registration reconciliation for shared
  host/CLI planning. Missing/extra registrations, version/provider mismatches and cross-store graph
  links fail before activation; actual DI/CLI wiring, options validation and trust remain unfinished.

- Experimental complete metadata resolver freezes caller declarations, checks module dependencies,
  ranges, cross-module names/targets and feature inputs, and aggregates errors without exposing a
  partial set. Profile/DI resolution, publisher verification and activation remain unfinished.

- Experimental local manifest validation reports ontology ownership, reserved-name, numeric-bound,
  render-reference and typed-view errors without code execution or database work. Complete module-set
  resolution and activation remain unfinished.

- Experimental module assembly discovery reads bounded PE resources and informational-version
  metadata without loading implementation code. It rejects ambiguous/external manifests and version
  mismatches; signature verification and activation remain separate unfinished work.

- Experimental bounded, data-only module manifest reader with typed ontology/view declarations,
  strict field handling and read-only parsed collections. Semantic resolution and activation remain
  unfinished; successful parsing alone does not authorize a module.

- Experimental module version/range and owned-identity validation. Built-in schema extensions and
  the SDK share internal dependency ordering, preserving existing activation order and diagnostics.
  The SDK remains held out of the core release; complete module activation is not implemented yet.

- Protected `Neo4jMemoryContextProvider.RenderAdmittedBlock` and `StoredMessageId` extension methods.
  The module adapter now uses supported admission/rendering access without a friend-assembly grant,
  and shares core retrieval's last-user-question derivation when assistant/tool messages follow.
  Message-ID lookup is non-mutating and does not verify persistence.

- Add `AgentFrameworkOptions.ApplyRecommended()` to disable question-turn deferral when composing
  the single-turn writer, including migration from Conversational. Preserve unrelated host settings,
  explicit subsequent overrides and existing registrations; inference providers remain host-configured.

- Inactive remote coding container template with read-only runtime/config mounts, non-root execution
  and loopback port publication. HTTPS OIDC fixtures cover discovery, signing-key refresh and failures.

- Optional HTTPS/OAuth coding MCP resource server: per-project resource discovery and token audiences,
  one configured owner subject, read/write scopes, explicit remote write opt-in and bounded request rates.
  Uses an external OIDC authorization server; local bearer mode remains unchanged. No deployment or
  connector activation is automatic. See [remote configuration](docs/coding-remote.md).

- Explicit Codex hook harness: pair capture/completion by `turn_id`, discard interrupted pending turns,
  and isolate Codex state/session IDs from Claude while preserving existing Claude pending files.
  Includes inactive hook/instruction templates and a disabled MCP configuration; no provider activation.

- Copilot CLI and VS Code Local session-start profile hooks, selected explicitly in the private hook
  configuration, with separate MCP/hook templates and per-turn tool instructions. Existing Claude behavior
  remains the default; no guessed completion writes or automatic client activation.

- Optional local coding memory page (`enableBrowserUi`, off by default): owner/project history and
  profile, sourced correction proposals with job status, and non-destructive closing. Same-origin HTTP
  still requires a project token; browser MCP stays disabled. No client or service is activated automatically.

- Opt-in `--coding-hook <private-client.json>` Claude Code client: bounded profile/recall context,
  repository-checked turn capture and asynchronous writes on matching completion events. Includes
  private-state limits, non-blocking failures and inactive hook/MCP configuration templates.
  See [the coding sample](samples/CodingMemory/README.md); no client is installed automatically.

- Opt-in `agent-memory-mcp --coding-config <private.json>` mode: project-bound local HTTP/MCP,
  writer-only queued ingestion with source references, scoped status/history/soft-forget, and
  heuristic input checks. Uses separate pre-provisioned project databases and explicit Bitdeer or
  local Ollama inference; optional JEV/local judges. Existing host behavior is unchanged.
  See [configuration and limits](docs/coding-service.md).

- **Paired closing-policy evaluation tool** (`router-arena closing-evaluate`): compares current named
  and similarity questions on fixed pairs, reuses identical requests, and records hashes, failures,
  retries and reported usage. Dry-run requires no credentials; runtime memory behavior is unchanged.

- **MCP extraction input mode**: `extract_and_persist` accepts optional `inputMode` values
  `Unspecified`, `ConversationTurn`, or `Import`. Omission preserves existing behavior; invalid values
  and non-user conversation turns fail before invoking the memory service.
- **Explicit extraction input intent** (`ExtractionRequest.InputMode`): `ConversationTurn` requires
  one target user message and an enabled writer; `Import` bypasses the writer for configured extractors.
  Omitted intent preserves existing behavior. Invalid mode/deferral/batch combinations fail before
  provider work. No preset, prompt, public service interface or extraction default changes.
- **Paired compound-retrieval evaluation tool** (`router-arena compound-evaluate`): validates fixed-pool
  inputs without provider calls in dry-run, then records a shared-baseline comparison with input/binary
  hashes, physical HTTP attempts, judge failures and available token usage. Checkpoints preserve failed
  cases and prevent reuse of existing output prefixes. Evaluation data and results remain external.
- **Experimental compound-question judging** (`MemoryGateOptions.CompoundQuestions`, `AMGATE001`,
  off by default): an explicit System One detector and the host's chat client can split a question
  into at most three retrieval focuses. The gate reuses its candidate pool and preserves baseline
  admissions through optional failures and timeouts. Includes a replaceable planner and content-free
  diagnostics. Mechanics are tested; retrieval quality and cost remain unmeasured. No preset enables it.
- **Pending-turn context for Agent Framework** (`AgentFrameworkOptions.IncludePendingTurns`, off by
  default): the built-in extraction queue supplies outstanding user turns to the context provider,
  history provider and facade, scoped by store, owner and session. Existing admission and deduplication
  apply; completed, failed and cancelled attempts leave the buffer. No durable retry or schema change.

- **Dreaming as consolidation operations** (`ConsolidationOptions.CloseGenericEntities`, `CloseUnsaidPreferences`,
  `OwnerId`, `ApprovedProposals`; `ConsolidationReport.Proposals`; `IPreferenceSourceCheck`; experimental `AMDREAM001`;
  off by default, and a consolidation run stays a dry run unless asked). The Dreaming jar's round 1-2 winner, as the
  router arena measured it: generic entities closed when a live fact names them, with their connections, and spared when
  nothing else holds what was said (P4s); preferences closed when the message they came from never said them, asked of
  the host's chat model with the measured question, one call per source message (P3q). A dry run lists every proposal
  with its reason; an apply run with `ApprovedProposals` closes exactly the approved ones, without asking the model
  again. Closings are soft (`invalidated_at`, `invalidated_reason = 'consolidation'`), never deletions. Measured over
  stores written by the extractors: precision about 54% to 60% with nothing lost (world 7); over stores the store-aware
  writer wrote it finds almost nothing to close (rounds 3-4), so it is a cleanup for 1.x stores, not a default. The CLI:
  `consolidate --close-generic-entities --close-unsaid-preferences [--owner <id>] [--approve <id,id,...>] [--apply]`.
- **The store-aware writer reinforces what is said again**: a turn that says a stored fact or preference again
  is answered "confirm" with its id, in the same call, and the library counts it as said again (one more mention, confidence
  by `MemoryOptions.ConfidenceReinforcementAlpha`) instead of writing nothing. Before, the writer's rule "what is already
  stored is not stored again" left every memory at one mention. A preference reinforced by dedup now counts the mention
  too. World 6, three runs each: 24-26 repeats reinforced a store; three-judge precision 97.34% against 97.67%, stale 0.67
  against 0.33, complete recall 73.4% against 76.4% (within the registered limit, at its edge).
- **The store-aware writer ends what an event ends, and lets a one-off end with its day**: a move, a death, a
  birth, a wedding, a breakup, a new job or a retirement replaces the stored state it ends (one replace for each, even when
  the person is named by a role; only the person's own event counts), and a plan or a state true only for a short while is
  stored with "until", the end of its validity, while something that happened stays true with its date. The update judge's
  named question (System One's and the host model's, word for word) now also reads a death, a marriage, a move or a birth
  as ending the state the person was in. Scenario suite (three repeats): one-offs 0/6 to 6/6, events said on their day kept
  6/6; a death's closing confirmed 5 of 6 (0 before), near the judge's bar.
- **The Recommended preset shows what a recalled fact replaced**: `ResolveSupersessions` is on in
  `MemoryOptions.CreateRecommended()`, so "leads a team of five (since 2023-10-24; previously a team of 4)" answers a
  question about the earlier value; a correction is never shown as "previously", and neither is a value the current one
  only restates more fully. LongMemEval knowledge-update, one user turn at a time: 63 of 78 without, 72 and 71 with.
- **The store-aware writer confirms only a repeat that adds nothing**: said again with a reason, goal, detail, number,
  name or date, the stored memory is replaced by the fuller one (HaluMem person 1: the confirm had swallowed updates;
  storage F1 0.808 to 0.862 with this rule).
- **The store-aware writer can end a stored connection**: a replace or correct may name a stored relationship,
  from a fact ("got married" ends "engaged to") or from a relationship (`ExtractedRelationship.ReplacesId`, new); the update
  judge is asked the same named question and, on a confirm, the relationship is ended (its valid-until set; the edge stays
  as history), even when its replacement cannot be stored (an endpoint the store does not hold). The writer is now also
  shown the live connections of the people it finds by meaning, not only of those named exactly. Scenario suite: a move
  ends "lives in" 0/3 to 3/3, a wedding ends "engaged to" 0/3 to 2/3, a cousin's wedding ends nothing (3/3).
- **The store-aware writer asks a third time** before a turn fails or falls back to the extractors: an answer without JSON
  is asked again with twice the room (as before) and once more at that room. Over 3,634 turns of the Dreaming jar's store
  runs the first answer held no JSON 104 times and the second 10, each a model that reasoned through its whole room and
  answered nothing; a fresh call rarely repeats it, so the turns lost or handed to the extractors fall from about 0.28%
  to an expected 0.03%, for one more call on 0.3% of turns. A turn whose writer answers is unchanged.
- **The store-aware memory writer** (`LlmExtractionOptions.UseMemoryWriter`, off in low-level options). Each turn
  of one user message is written by one call that sees the owner's most relevant stored memories and proposes only what
  is new, what replaces or corrects a stored memory (naming it), or nothing; its closings apply only when the update
  judge confirms them (`ExtractionOptions.NamedClosingThreshold`, 0.60). Measured on two fresh twelve-session worlds:
  90.8% and 87.8% of what it stored was right, against the extractors' 42.3% and 39.1%. A turn whose writer call fails
  is written by the extractors instead, and the step down is logged, tagged on the extraction span
  (`memory.write.fallback`) and reported (`ExtractionStageResult.WriterFallbackReason`);
  `ExtractionOptions.FallBackToExtractorsWhenWriterFails = false` keeps the earlier behaviour (the turn stores nothing
  and its outcomes say why).
- **The host's chat model as the update judge's second tier** (`LlmExtractionOptions.ChatModelUpdateJudge`,
  `IMemoryUpdateJudgeFallback`; on in the Recommended preset): the closings the store-aware
  writer names are confirmed by the host's chat model, asked the gate's question word for word, when no outside judge
  answers (none registered, switched off, or it fails). Measured on world 6, three store runs each: stale values 0.33 a
  store against JEV's 0.33, complete recall 76.4% against 75.0%, precision 97.7% against 97.9%, for about 0.2 chat calls
  a turn more; with no judge at all, 16 replaced values a store stay live. The extractors' similarity path keeps its own
  judge.
- **Each leg of memory says the tier it runs at** (`IMemoryTiers`, `IMemoryTierSource`, `MemoryTier`): storage (the writer with or without the update judge, or the extractors, and what a failed writer call
  falls back to), retrieval (the gate's judges, or the similarity floor and why) and dreaming (off). Logged once on the
  first write (`Memory tiers: ...`) and available to a host at any time.
- **A judge that keeps failing is left out for a cool-down** (`MemoryGateOptions.JudgeFailuresBeforeCooldown`, 3, and
  `JudgeCooldown`, one minute). After three failed calls in a row the gate and the update judge
  stop calling that judge for a minute, then ask it once: an answer brings it back. Meanwhile recall takes the similarity
  floor when no judge is left and the update judge closes nothing; the log, the span (`memory.judge.cooldown`,
  `memory.judge.skipped`, the gate's fallback `cooldown`) and `MemoryGateTrace` say so. Before, a judge that was down was
  asked on every turn (a local judge not running cost about 2 s each time). 0 restores that.
- **The Recommended preset**: `MemoryOptions.CreateRecommended()` (the Conversational preset
  plus `Extraction.BitemporalChanges`), `LlmExtractionOptions.ApplyRecommended()` (the Conversational extraction half
  plus the store-aware writer) and `MemoryGateOptions.ApplyRecommended()` (the retrieval gate and the update
  judge; the judge endpoint is the host's). Explicit in library composition and selected by new conversational sample/coding-host configurations;
  the Conversational preset and low-level defaults are unchanged. Validation packs accept `"preset": "recommended"`
  and the LongMemEval harness `--preset recommended` (its batched preparation does not exercise the writer, and its
  report says so).

### Changed

- **MCP tool listing**: `graph_query`, `memory_export_graph` and `memory_find_duplicates` are listed only
  when `EnableGraphQuery` is set, and never on a server pinned to one owner. They used to be listed always
  and refuse every call unless graph query was enabled. A read-only server lists 9 tools by default (11 with
  graph query).
- **Coding mode is an experiment**: `agent-memory-mcp --coding-config` ships for evaluation only. Its pilot
  showed no coding-task gain (SWE-ContextBench: 8 of 12 with and without memory); see
  [coding service](docs/coding-service.md).

- Graduate the selected writer, Recommended composition and ordinary retrieval/update-judge APIs
  for the 2.0 candidate. `AMWRITE001` and `AMREC001` suppression is no longer required.
  `AMGATE001` remains on compound-question planning and its opt-in configuration/constructor.
  Runtime defaults and graph data are unchanged by graduation. See [migration](docs/migration-2.0.md).
  Remove obsolete writer/Recommended warning suppressions and API labels from first-party code and samples.

- **Internal closing approval policy**: named and similarity closing sources now share judge selection,
  fallback and score approval in one policy. Existing requests, thresholds, batching, cancellation,
  named-only fallback and score-key lookup behavior are preserved; no public configuration changes.

- **Common internal closing application**: automatic fact, preference and relationship closings now
  use typed proposals and one repository-application path, including fact withdrawal, entity retirement,
  name correction and date/edge consequences. Existing decision rules, temporal behavior, transaction boundaries and outcome
  attribution remain unchanged. No new judge policy, provider call or public option is introduced.

### Fixed

- **MCP extraction stored nothing**: `agent-memory-mcp` never registered an extraction model, so
  `extract_and_persist` and `memory_extract_session` ran the stub extractors and reported success. With a
  chat model they now use the store-aware writer; without one they are not listed.
- **MCP Docker stack**: the compose file no longer requires `AZURE_OPENAI_*`, passes the provider variables
  you set (one variable for Bitdeer) and publishes every port on localhost only. The image build includes
  the `shared/` sources the projects link, which it was missing.
- **Module migrations**: when two migrators create the same schema rule at once, Neo4j refuses the slower
  commit (`EquivalentSchemaRuleAlreadyExists`). That refusal is now accepted only when the declared object
  exists exactly as declared and the migration's reserved intent is unchanged; any other case still fails.
  The shared bookkeeping constraints get the same treatment.
- Bump MessagePack to 3.1.9 in the Aspire sample (GHSA-qhrr-8q5h-9q3h).

- Honor `--history off` in the HaluMem and LongMemEval measurement harnesses even when
  Recommended enables supersession notes. Record the effective history setting in HaluMem output.

- Discard incomplete Claude/Codex completion captures when final assistant text is missing or blank.
  Do not silently submit them as deliberate user-only writes; explicit MCP writes remain supported.

- Preserve working-memory text in coding hook recall. Apply the existing context budget and
  decoded-secret checks to the MCP string projection, while retaining SessionStart profile behavior.

- Return authenticated 405 responses for stateless coding MCP GET/DELETE probes. Preserve
  project authentication and origin checks; valid local tokens no longer trigger a false
  OAuth challenge, and the optional remote endpoint no longer reports these methods as 404.

- Strip the store-aware writer's copied `fact: "subject | predicate | object"` format wrapper
  before mapping a complete fact. Preserve field quotes and replacement/correction targets;
  existing stored facts are not rewritten.
- Clarify the store-aware writer's retention rules for personal aspirations expressed with
  emotion: preserve the wish without inventing an action or commitment, and exclude praise
  alone and unendorsed assistant suggestions. Semantic retention remains model-dependent.
- Preserve a fact's replacement target when the writer expresses its replacement as a relationship;
  store it as a fact without requiring separate entity endpoints. Keep distinct named closing
  proposals through within-extraction deduplication, including when their replacement text matches.

- Reject out-of-range and non-finite System One probabilities before blending them. Missing or blank
  configured credentials now skip HTTP transport. Existing retrieval/closing fallback and cooldown
  policies handle these failures; valid negative verdicts remain unchanged.

- Build the MCP container with the repository's .NET 10 SDK and runtime instead of incompatible
  .NET 9 images. Restrict its build context to public inputs, excluding private/generated files.

- Reject non-finite or out-of-range update-judge scores before closing stored facts, preferences or
  relationships, including scores from the writer's host-model fallback.
- Keep the source entity and its facts unchanged when the store declines a corrected-name merge;
  skip retirement, restatement and target re-embedding for that name pair.

### Tooling

- Make release verification work with Windows checkouts: ignore CRLF-only manifest lines and
  isolate local/HTTPS NuGet feeds in a temporary configuration with native local paths.

- Add opt-in coding `recall_preview` / `recall_expand` tools with expiring scoped selected-ID
  handles, current owner/liveness/source checks, and item/JSON-body byte/deadline limits.
  Source assertions stay unverified; default recall responses and native injection are unchanged.

- Add opt-in coding-host recall receipts and explicit feedback, scoped to owner/project/session with
  bounded retention/expiry, measured gate/budget diagnostics and unchanged baseline wire behavior.

- Add opt-in coding-host `writeJournal` receipts backed by private embedded SQLite. Retain scoped
  status, duplicate/conflict checks and accepted never-started work across restart. Interrupted
  writer attempts remain Unknown; no blind replay or exactly-once extraction claim. Off preserves
  the baseline queue and wire. Terminal receipts clear captured text; retention never deletes graph history.

- Use Recommended by default in ConversationalAgent, with an explicit `--conversational` legacy
  choice, post-preset extraction overrides, optional configured retrieval judges and a tier summary.
- Disable automatic query splitting in the Recommended preset, preserving the frozen
  Conversational preset and explicit subqueries. Add general MCP retrieval-gate configuration and
  coding-host `useRetrievalGate` / `automaticQuerySplitting` overrides; retrieval opt-out leaves
  separately configured storage closing permission intact.
- Separate storage judge selection from retrieval ordering with `MemoryGateOptions.UpdateJudgeName`.
  Coding hosts now require `closingJudgeName` for external closing judgments; omission uses the host
  model. Set the former first endpoint's name to preserve its use. General-library null selection
  retains legacy ordering; explicit invalid names fail validation and opt-outs remain effective.

- Add explicit coding-service `allowExtractorFallback` (off by default) and report the actual
  extraction path in HTTP/MCP job receipts. `ExtractionResult.Path` distinguishes writer attempts,
  extractor fallback, imports, pre-extracted inputs, skipped turns and unknown custom results;
  ingestion status remains independent, and interrupted/prior attempts remain unknown.

- Add opt-in Copilot CLI `userPromptTransformed` recall to the coding helper and inactive template.
  Preserve the model-facing prompt, send only the user query to memory, and append bounded sourced
  context. No transcript parsing, automatic write, or client activation.
- Add opt-in `store-sessions --search-cases` to capture original owner-scoped retrieval and historical
  contexts, candidate mappings and diagnostics alongside writer provenance, without relevance judging.
- Add preparation-first `paired-gate` comparisons over recorded candidate pools, using the shipped
  gate with equal context budgets, displacement reporting and explicit failure/request evidence.
- Add opt-in `store-sessions --record-provenance` exports with typed source arrays, persisted message
  evidence, capture times and input/binary fingerprints. The default legacy export remains unchanged.

### Documentation

- Separate public documentation from private development records: move implementation plans,
  research snapshots, experiment preregistrations, and internal findings out of `docs/reviews`;
  retain three measured-result reports under `docs/performance` and update their references.
  Extract historical roadmap/package-merger analysis and the unpublished token-cost pilot while
  preserving public architecture and token-accounting guidance.

- Reconcile graduated API labels and composition links across the configuration and adapter guides.
  Describe the release workflow's actual NuGet API-key authentication separately from OIDC attestation signing.
- Also from me: GraphBridge 0.2.0-preview.1 adds an experimental GraphRAG toolkit for .NET on EF Core and Neo4j. If you're building on Neo4j for AI, its answers show the stored text each quote came from, or say why they can't answer: https://joslat.github.io/GraphBridge.EFCore/graphrag/index.html

## [1.9.0] - 2026-10-05

**Stores written before keep their closings.** Facts closed before `BitemporalChanges` was turned on carry no reason and
read exactly as before; the option changes only the closings written from then on. See [docs/time-model.md](docs/time-model.md)
and [docs/routing.md](docs/routing.md).

### Added

- **`ExtractionOptions.BitemporalChanges` (off by default): a question about the past keeps the value that was true
  then.** Without it every closing is a retraction: after "I moved to Madrid", the old city is no longer believed at
  all, so "where did I live in 2020?" (a date in the question, or `RecallAsOfAsync` with today's belief) cannot return
  it, and an undated new value counts as true at every past moment. With it, a closing says why
  (`invalidated_reason`): a **change** ends the old value's valid time when the new one began and keeps it believed, and
  records when that end was learned, so belief at an earlier instant still sees it open; an undated new value starts
  when it was said; a marked **correction** withdraws belief and leaves valid time alone. A change's mirrored edge ends
  at the same moment. Live recall is unchanged either way, and stores written without the option keep their closings as
  they were. New: `FactClosureReason`, an `IFactRepository.SupersedeAsync` overload that takes it (the default
  implementation keeps the old semantics), and `MemoryHistoryRecord.ClosedAs`, shown as `closedAs` by the MCP
  `memory_lineage` tool.

- **A memory router** (`MemoryOptions.Routing.Enabled`, off). Recall read every memory kind on every turn; with routing
  on, a statement reads nothing, and a question reads facts plus the graph, preferences or the session's relevant
  messages when its words call for them. Restrict-only (a kind not chosen gets cap 0, a chosen one keeps its cap), from
  rules that are data (`Routing.Rules` adds a host's or a module's own), recorded on the route plan
  (`MemoryRoutePlan.Routed`, `memory.route.kinds`). `RecallRequest.Question` carries the turn being answered; the Agent
  Framework provider sets it. On the frozen routing set it serves every answer the read-everything recall serves while
  reading a third of the kinds; it stays off until the accuracy guard passes on a real store.
  For modules (Extensibility 0.10): `IMemoryRouter.Route(question, additionalRules)` evaluates a module's own rules in
  the same engine, compiled without backtracking (`IMemoryRouter.Check` refuses look-arounds, back-references and
  patterns that do not compile), and `Neo4jMemoryContextProvider.QuestionOf` is the one derivation of the question for a
  subclass that routes its own sections.
- **Why a memory was not recalled** (`IMemoryRecallExplainer.WhyNotAsync(request, kind, id)`, for a fact, an entity or a
  preference): the gate that kept it out, in the order recall applies them (another owner's, the router, merged into
  another entity, closed with what replaced it, decayed, invalidated, outside its valid time, no embedding, below the
  similarity floor with its score, outranked, cut by the budget), or that it was recalled. Off the hot path: it costs a
  recall; normal recall is unchanged. `MemoryHistoryRecord.MergedIntoId` says what a merged-away entity lives on in.
- **Erase, export and import an owner** (`IMemoryOwnerDataService`, `agentmemory owner export|import|erase`). Erase
  deletes every node stamped with the owner and their conversations with every message, in batches, and reports what
  went by label (the CLI asks for `--confirm`). Export writes the owner's entities, facts and preferences (live and
  closed), relationships, supersessions and `ABOUT` links as `agentmemory-export/1` JSON, without embeddings; import
  writes it under an owner with fresh ids, embedded again, closings and links kept. Shared knowledge and other owners
  are never touched. Not carried: when a closed value's end was recorded (`valid_until_recorded_at`), so a question about
  belief before a change reads the closed value's end as known from the start.
- **An owner's memory as it was known at an instant.** `MemoryHistoryQuery.AsOf` (and `agentmemory history --as-of`):
  rows written after the instant are left out, and with `IncludeInvalidated = false` a row invalidated after it is kept
  (it was live then). Every row keeps its validity window, why it closed, what replaced it and its sources, so a
  dossier or a module reads an owner's memory without Cypher of its own.
- **An integrity check** (`IMemoryIntegrityService`, `agentmemory integrity [--owner <id>]`): no edge joins two owners'
  memories, a relationship edge belongs to its endpoints' owner, a fact closed as a change or a correction has its
  successor and a live one has none, every validity window ends after it begins, and (warnings) every fact has a source
  and every live memory has an embedding: a failed embedding call stores the memory without one and only logs it, and
  recall by meaning never finds it again (`IMemoryMaintenance.GenerateEmbeddingsBatchAsync` repairs it). Read-only; each
  rule reports a count and up to five ids. Validation packs run it on what their ingestion wrote.
- **Write effects on ingestion outcomes.** `IngestionItemOutcome.Effect` says what a successful write did: `Created`,
  `AlreadyStored` (the same fact, preference or relationship was there), or `MergedWithinExtraction` for a duplicate
  folded into another item; `Closed` lists the facts a change or a correction closed. Entities report `Unreported` for
  now (resolution decides it and does not say so). No extra query: the effects are known where they are written.
- **Validation packs** (`agentmemory evaluate --pack core|<file>|<directory>`). A pack is a schema, conversations with what
  extraction yields for each message, the storage they must leave and the questions they must answer, run against a live
  store with no model: the pack plays the model, and every message and question is stamped on a replayed clock. Every
  question also checks isolation (another owner's item in a recall fails it). Six core packs ship (changes and
  corrections on both clocks, names, preferences, episodic, the graph, working memory), each proven by a planted defect
  that fails the check naming it. The runner lives in `AgentMemory.Validation`, held off NuGet while the format settles;
  it borrows a caller's embedding generator (never disposing it, however many packs run) and takes a logging
  configuration, so what the stack decided and what failed is visible.
- **A judge at the fan-in and a judge on the write path** (`IMemoryGate`, `IMemoryUpdateJudge`; both used only when
  registered, and experimental (`AMGATE001`) with the update-judge options until the storage work settles). The gate sees the turn and everything a wide recall found and keeps what helps the reply: measured on two
  unseen test sets, every needed memory reached the prompt on 96.1% and 96.5% of turns, against 67.6% and 76.8% for the
  similarity floor, with less than half the memory tokens. The update judge closes the stored fact or preference a new
  one replaces (`ExtractionOptions.UpdateJudgeThreshold`, `UpdateJudgeCandidates`); without a judge the write path is
  unchanged, and the judge only ever closes the writer's own memories (without an owner, only ownerless ones).
  The new package `AgentMemory.Gate` (experimental: every public type is `AMGATE001`, so a host opts in by name)
  implements both over System One endpoints: `AddAgentMemoryGate` decorates the context assembler with the modes `Floor`
  (recall as without the gate), `Judge` and `Everything`, from code or from the configuration section
  `AgentMemory:RetrievalRouter` (`AddAgentMemoryGate(IConfiguration)`, validated: an undefined mode fails at startup).
  The floor is the automatic fallback on a timeout, an error, a judge that does not answer, or Judge mode with no judge
  configured (said once), with a warning naming the reason. Every live recall says what happened, whatever the mode: the
  context's metadata (`gate.*`) carries a `MemoryGateTrace` with each memory considered, the judges' probability and
  whether it went in, and a `memory.gate` span carries the counts (`MemoryGateTelemetry`; never a memory's text).
  `IngestionItemOutcome.Closed` now also lists the preferences the update judge closed, as it lists facts.

### Fixed

- **Batch isolation validation precedes extraction.** Core resolves every request's read scope and
  write owner before any provider call or persistence, including the per-request fallback. A later
  rejected request no longer permits earlier writes or sends rejected input to the batch extractor.
  Resolved policy values are reused once per request; shared administrative imports remain supported.
- **Declined fact closings preserve related memories.** Deterministic supersession and correction now
  end mirrored relationships only when the repository confirms the fact closed. Partial corrections
  retain support from facts left live, and an event date stays live while any incoming relationship
  remains live, including a relationship whose ending was declined.
- **Recalled relationships answer the question.** They were ordered by confidence and age only, so every recall returned
  the same few edges; they are now ordered by how closely their ends match the recalled entities and the names the
  recalled facts give. And a relationship naming someone met in an earlier message is resolved against the owner's
  stored entities instead of being dropped at extraction.
- **Two people who share a surname stay two people.** "Erik Halvorsen" and "Sven Halvorsen" score 0.88 on name
  embeddings, and resolving one onto the other erased the brother and pointed his relationships at the owner. Similarity
  alone no longer merges two people with different given names; a different order, an initial, a short form, an
  honorific or a one-letter typo still resolve.
- **A fact that says nothing is no longer stored.** "Rosa | is named | Rosa" was written and recalled as a person's first
  memory, taking a recall slot. A fact whose subject and object are the same name, once names are resolved, is skipped
  with the outcome `MEMORY_FACT_TAUTOLOGY` (`MemoryErrorCodes.FactTautology`).
- **With `BitemporalChanges`, a correction reaches the past.** A change keeps the old value believed as history; a later
  correction of that value ("I never lived in Bilbao; it was Bermeo") now withdraws it, so a past question answers with the
  corrected value. Saying a change again with the old value named ("I moved to Madrid, not Bilbao") is not a correction
  and leaves the past alone.
- **A question that names a time keeps the conversation.** A date in the question (or `RecallAsOfAsync`) recalled
  recent messages but never the session's relevant ones, so "what did we talk about last weekend?" lost them. The as-of
  path now searches them and keeps the messages said by its instant and not withdrawn by then.
- **A renamed person or pet stays findable.** When a corrected name merged the old entity into the new one, the merge
  cleared the survivor's embedding and nothing re-embedded it, so entity recall could no longer find the renamed person
  (found by the `core.names` validation pack). The survivor is now embedded again from its name.
- **A corrected name reaches the facts that name it.** With `RenameOnCorrectedName`, "the dog is Max, not Rex" restated
  what was said *about* Rex but left "Priya | walks | Rex" naming the old name. Facts whose object is the old name now
  follow too, closed and restated under the new name (never edited); a naming fact of another subject is left alone, and
  another owner's facts are never touched. Restated facts are closed as corrections (with `BitemporalChanges` their valid
  time stays as it was) and, with `LinkFactsToEntities`, linked to their entities as a new fact would be. New
  `IFactRepository.GetByObjectAsync` (a default implementation returns none, so the rename stays subject-side only).
- **A merge moves facts' links too.** Merging two entities moved mentions, same-as links and relationships to the
  survivor but left facts' `ABOUT` links on the merged-away entity, which every live read skips, so those facts dropped
  out of identity expansion and the structural re-ranker. They now move with the rest; a scoped merge moves only the
  owner's own (or shared) facts' links.
- **One clock.** The Neo4j store stamped closings, live recall's "now", recency and `updated_at` from the wall clock
  while the rest of the library used `IClock`, so a host or a test that registered its own clock set only half of the
  times one recall compares. Every time in the memory path now comes from `IClock` (a guard test keeps it so); without a
  registered clock nothing changes.
- **`StubEmbeddingGenerator` gives the same vector for the same text in every process.** It seeded from
  `string.GetHashCode()`, which .NET randomises per process, so its "deterministic" vectors changed from run to run;
  on small dimensions two different names could land close enough to merge in one run and not in the next. It now
  seeds from the text's SHA-256. Vectors differ from before; nothing stored with a real embedding model is affected.

## [1.8.0] - 2026-10-02

### Added

- **MCP: `memory_recall_as_of` and `memory_lineage`.** The server could supersede and invalidate but not read time back.
  `memory_recall_as_of` recalls what was true at a moment (`asOf`, the valid-time clock), optionally as known at another
  (`systemAsOf`, the transaction-time clock), with the same sections as `memory_search`. `memory_lineage` returns what a
  fact or preference replaced and what replaced it, oldest first, with when each was stated, held and closed, and the
  messages it came from. Both are reads (allowed on a read-only server) and owner-scoped; `memory_lineage` fails closed
  under strict owner isolation, like every tenant-facing tool.
- **One route plan per recall: `MemoryContext.Route`.** The four routing decisions a recall made, side by side: the
  items asked for per memory kind, how time was read (now, a moment named in the question, or one asked for, with both
  clocks), whether the query was split and by which rules, and the budget it was fitted to. The same record is traced
  as one `memory.route.plan` event on `memory.recall.total`, for every caller (agent adapter, MCP, direct); a direct
  `RecallAsOfAsync` call now opens that span too. It reports; it decides nothing. (`MemoryRoutePlan`; tag names in
  `MemoryTelemetry`.)

### Changed

- **Dependencies:** Microsoft Agent Framework 1.23, Semantic Kernel 1.80.1, Neo4j.Driver 6.3, Testcontainers.Neo4j 4.15.
- **Store provisioning consumes each statement's result inside its transaction** (`DatabasePerApplication`). Neo4j.Driver
  6.3 made returning the cursor from a transaction function obsolete: the cursor dies with the transaction.

## [1.7.0] - 2026-10-01

### Added

- **The Conversational preset**: `MemoryOptions.CreateConversational()`, `LlmExtractionOptions.ApplyConversational()`
  and `AgentFrameworkOptions.ApplyConversational()`. One call per package switches on what an assistant that talks with
  one person over many sessions needs, together. It covers changes of mind (supersession, corrections, renames), one
  person as one person, one statement stored once, dates from the conversation's time, nothing learned from questions,
  relationships and time in recall, and **strict owner isolation**. Contents are frozen per major version, and each
  option stays settable afterwards. See getting-started §4.5.

### Fixed

- **Two different plans said in one turn stay two.** Within-extraction de-duplication
  (`ExtractionOptions.DeduplicateWithinExtraction`) merged "plans to run | full marathon in May 2027" with "plans to
  run | half marathon in April 2027": same predicate, same digits, near-identical vectors. The kept fact took the other's
  end date and stopped being live the day after it was said. Under one predicate, two objects now count as one statement
  only when one is the other's fuller phrasing ("half marathon" / "the half marathon in April").
- **A changed plan closes every phrasing of the old one** (`LlmExtractionOptions.MarkCorrections`). When the old plan had
  been stored twice ("is training for | half marathon", "is running | half marathon in April"), a correction naming it
  closed neither, and both plans stayed live. It now closes all of them, but only when the correction and each of them
  is a plan ("plans to", "is training for", "will", …), also beside a same-relation match. A mention that is not a plan
  keeps the conservative answer, and so do two plans on two different months when the correction names no month.

- **A closed fact takes its edge with it.** When a correction or a new value closed a fact ("Lena | lives in | Lyon",
  "Lena | is training for | half marathon"), the relationship extracted from the same words ("Lena —lives in→ Lyon")
  stayed live: recall rendered it beside the new value, and the agent answered from it. The live edge from the fact's
  subject, of the same relation (ignoring a leading "is/am/are"; "worked at" history is never the present "works at"), to
  an entity the fact names now ends with the fact, unless a fact still live says the same thing. It runs after the
  extraction's own relationships are written, so a correction made in the same extraction ends the edge that extraction
  wrote. It also works without an owner: "user" resolves to the person who named themselves, and an entity lookup
  that includes shared memory now finds shared entities (`IEntityRepository.FindLiveByNameAsync` and
  `IFactRepository.FindLatestObjectAsync` honour `MemoryScope.IncludeShared`; no existing caller passes it). Found by
  the new ConversationalAgent sample.
- **A withdrawn plan takes its own date with it** (`MarkCorrections`). "I'm training for the half marathon in April" was
  also stored as "half marathon | takes place in | 2027-04"; after the change of mind the date stayed live and the agent
  called the old race "a milestone along the way". A correction now also closes a fact that schedules the event it
  named ("takes place in", "is on"), from the same message, whose value is a date (a month, weekday, season, year or
  dated form; never a bare number), unless someone else still has a live edge to that event. History ("first held in
  1998") stays.
- **A plan named by ellipsis is closed** ("the full marathon in May instead of **the half** in April"): when the
  correction and the stored fact are both plans, every word the correction names (dates aside) is in the stored plan, and
  the stored plan shares a word with the new one. The month the correction names picks the plan: "the April trip" is not
  the August one; with no month named, two plans on two months close neither.
- **A new employer closes the role held at the old one.** "works at Fabrikam", replacing "Contoso", now also closes
  "works as | designer at Contoso" (a role held *at* the value), also when "works at | Contoso" is closed with it. Narrow
  on purpose: an employment correction, and an object that ends in "at/for/with" the replaced value.

### Changed

- **`MemoryOptions.Recall.ProspectiveFiring` without `Recall.ValidTime = ValidTimeMode.Current` logs one warning.**
  Firing reads a fact's valid-time window, so this combination never fires on live recall while the flag reads as on.
  It stays a valid configuration (as-of recall fires without that gate); the warning says what to set.
- **Extraction under `TemporalValidityMode.Extract` dates relative periods and events whose object is a measure.**
  "Last month I ran my first 10k in 58 minutes" was stored with no date. The instruction now resolves "last month",
  "last year" and "two weeks ago" from the turn's time, and dates an event even when its object is an amount, a time or
  a distance. The extraction prompt's bytes change under `Extract` only.

### Documentation

- **New sample: ConversationalAgent** (`samples/AgentMemory.Sample.ConversationalAgent`). The Conversational preset in one
  call per package, memory learned from the conversation by a model (no memory tools), three sessions (tell, change your
  mind, ask), and what memory holds at the end: what is current and what each change replaced.

- `RecallOptions.ValidTime` and `RecallOptions.ProspectiveFiring` no longer claim that `MemoryProfile.Parity` resolves
  them. Nothing derives either from the profile.
- Getting-started §4.5: under strict isolation, wrap the agent with `.WithMemoryOwnerScoping(sp)` so memory-tool calls
  run as the session's owner. The memory map now says relationships cost one extra read per recall.

### Tools

- **LongMemEval harness: `--rejudge <report>`** re-judges the answers a stored report holds, with the judge the
  environment names, and reports agreement (percentage and Cohen's kappa). Grading goes through AgentEval's own judge,
  under the judge settings the run recorded, after checking the dataset's SHA-256. `--limit N` gives the one-item stage
  of the run protocol. Inconclusive recorded verdicts, agent errors and histories skipped for the context window are
  counted apart rather than re-judged or compared; a misspelled `--arms` name fails; the default output is one file per
  judge and is never overwritten.
- **LongMemEval harness: `--preset sealed|defaults|conversational`.** `sealed` (the default) is the harness's own
  profile, unchanged. `defaults` and `conversational` measure what a user gets: the shipped defaults, or those plus the
  preset objects themselves. The preset is sealed into the corpus identity, so a store is never reused under another
  preset, and each report lists what of the preset a prepared pair cannot exercise (the per-turn gates).
- **LongMemEval harness: `--reanswer`** (only with `--reuse-prepared-volumes`): the sealed store answered by another
  model. The answer model writes nothing to the store, so only that check is lifted, and the report records
  `reanswer: true`.
- **Reference-arm reports keep each answer** (`judgments`), through the same projection as the prepared pair. Before,
  they kept only verdicts and could not be re-judged or audited.

## [1.6.1] - 2026-09-28

### Changed

- **Microsoft Agent Framework 1.22.0** (from 1.9.0), with Microsoft.Extensions.AI 10.10.1 (from 10.8.3), the
  Microsoft.Extensions packages 10.0.12 (from 10.0.10) and OpenAI 2.14.0 (from 2.12.0, required by
  Microsoft.Extensions.AI.OpenAI 10.10). No API or behaviour change in AgentMemory: the same code builds and every
  unit and integration test passes on the new versions.

## [1.6.0] - 2026-09-28

### Upgrading from 1.5.0

- **Defaults that change what the agent is told or when it learns** (each measured live; each has an off switch,
  described under Changed): dates in recalled memory (`IncludeDates`), a separate budget for shared knowledge
  (`SharedRecallBudget` = 3), memorising after the answer (`AgentFrameworkOptions.ExtractInBackground`; turn it off on
  hosts that freeze the process after replying), learning from what the user said (`ExtractFromUserMessagesOnly`),
  facts named by the user's name (`ResolveUserToName`, `CaptureUserName`), and questions that state nothing
  (`IgnoreQuestions`).
- **One-time writes at the first bootstrap**: `owner_key` on entities and `period_key` on facts, each
  with its index. Idempotent; nothing is deleted.
- **Facts stored before the predicate trim** (e.g. `is a chef | chef`) can be re-keyed with `agentmemory retrim`
  (a dry run by default; `--apply` to write).
- **New interface members all have default implementations**: custom repositories and services keep compiling.
- **New package**: `AgentMemory.Inference`. The extensibility SDK (`AgentMemory.Extensibility*`, 0.x, experimental)
  is not part of this release.

### Added

- **A corrected name renames what it named** (`ExtractionOptions.RenameOnCorrectedName`, off by default; needs
  `SupersedeReplacedFacts`). "It's Priya, not Pruya" used to close the old naming fact but leave "Pruya" as a second
  person, with what was said under that name still attached. Now, when a persist closes a naming fact (`is named`,
  `is called`, any subject: the user, a person, a pet) in favour of a new name, the owner's entity with the old name is
  merged into the one with the new name (created if missing): relationships move, the old name stays as an alias so it
  is still recognised, and the old entity is closed; when entity resolution already filed the new name under the old entity (as an alias), that entity is renamed in place. The live facts said about the old name are restated under the new
  one, each superseding its original. Facts that mention the old name as their object are not rewritten.

- **The people a recalled fact names bring their relationships** (with `RecallOptions.MaxRelationships` set). Recall
  already added the relationships between the recalled entities; now also those of the entities the recalled facts
  name, by name or alias, in the same single query. "What does my manager's husband do?" gets "Priya Nair — married
  to → Daniel" beside "Daniel works as chef", even when neither person was recalled by itself.
  `ILongTermMemoryService.GetRelationshipsAroundAsync` / `IRelationshipRepository.GetLiveAroundAsync` (defaults fall
  back to the id-only reads).

- **A value said again after it was replaced starts a second period.** "Copenhagen, then Oslo, then back to
  Copenhagen" used to re-open the first Copenhagen fact: live again, but still ended at the Oslo move, and its first
  period lost, so "as of the Oslo months" believed both cities. Facts now carry a `period_key`: open ('') while
  nothing replaced them, the fact's own id once a newer value supersedes it. The fact writes MERGE on the open period,
  so the triple said again later is a new fact (its own period) and the closed one keeps its end; a restatement of a
  live fact still lands on it (mention count, confidence), and a fact closed any other way (retracted, decayed,
  consolidated) re-opens as before. Existing stores get their period keys at bootstrap, before any write.
  `FindByTripleAsync` prefers the live period. `IFactRepository.FindSupersededCandidatesAsync` gains an overload
  taking `now`, so write-time supersession judges the candidates at the same instant it judged the new value (it read
  the store's wall clock before).

- **Owner-filtered vector indexes on Neo4j 2026.x** (`Neo4jOptions.FilteredVectorIndexes`, off by default). A 2026.x
  vector index can carry filter properties and filter inside the index. With the option on, bootstrap creates
  `fact_embedding_owner_idx` and `entity_embedding_owner_idx` (the embedding, filtered on `owner_key`; it refuses, by
  name, to start on an older server), and owner-scoped fact and entity recall searches them with the Cypher 25
  `SEARCH` clause: the owner's rows, then the shared rows (`owner_key = '*'`; the server takes an exact value, not a
  list or an OR), merged by score. An owner is then never crowded out of a global top-K, so the widening and rescue
  scans that work around that on 5.26 are not needed. Off, nothing changes. The integration suite runs against another
  server with `AGENTMEMORY_TEST_NEO4J_IMAGE` (e.g. `neo4j:2026.02`).

- **Who an event was shared with is kept as its own fact** (`LlmExtractionOptions.CaptureEventCompanions`, off by
  default). "Yesterday I went hiking in Sintra with my friend Pedro" was kept whole in one extraction and split without
  Pedro in the next, so "who was with me?" had no answer. With the option on, every extractor (unified, multi-session,
  per-type facts) also asks for, per companion, "user | went hiking with | Pedro" with the event's day; off, every
  prompt is byte-for-byte what it was.

- **A plan that has begun takes over from the value it was planned to replace.** "I'm moving to Oslo next month" is
  stored as a plan and replaces nothing when said; once its start has passed, recall gives Oslo, not Copenhagen as
  well. Applied where a recall's facts are chosen, at the recall's instant (now, or the as-of time), per owner, subject
  and single-valued relation; nothing is rewritten, so a plan cancelled later simply stops being live and the old value
  is current again. Starts are compared at the precision they were said: "in August" is the whole month, so it is not
  ordered before "on 20 August", and starts that overlap are ordered by when they were said.

- **`agentmemory retrim [--apply]`: repair facts stored before predicate-echo trimming.** Facts written before the
  write-time trim ("Daniel | is a chef | chef", rendered "is a chef chef") are rewritten as they read once trimmed
  ("Daniel | is | a chef", identity keys included), or superseded by the trimmed fact when it is already stored. A dry
  run unless `--apply`; on demand only, never at bootstrap (`ISchemaBootstrapper.RetrimEchoedPredicatesAsync`).

- **A held question turn says so.** `ExtractionResult.Deferred` (and the public `ExtractionResult.DeferredMetadataKey`)
  tell a host that the turn was held for the next one that tells something, rather than extracted with nothing in it;
  the `memory.ingestion.operations` counter tags it `status=Deferred`, apart from successes.

- **A turn in which the user only asks waits for the next turn that tells something**
  (`AgentFrameworkOptions.DeferQuestionTurns`, off by default; `ExtractionRequest.DeferIfOnlyAsking` for other hosts;
  `ExtractionOptions.MaxDeferredTurns` 3). In simulated conversations 43 % of extraction calls returned nothing, almost
  all on question turns. The waiting turn is marked on its stored message (`IMessageRepository.SetExtractionDeferredAsync`
  / `GetExtractionDeferredAsync`, default members: a store without them extracts every turn at once), held for its
  owner (the session when there is none), so it survives a restart, stays in its store, is never released into
  another owner's extraction, is gone when forgotten, and is extracted with the owner's next telling turn in any
  session (or once the maximum waits); the marks clear only when that extraction succeeds, and a store that fails
  while deferring extracts the turn at once. Asking to be
  reminded or to have something remembered is never held. The extraction context window now reaches up to the last
  target, so what the agent said between a waiting question and the turn that released it resolves references.

- **"Lately": what the person has talked about most recently** (`WorkingMemoryOptions.RecentTopicsDays`, off by default;
  `MaxRecentTopics` 3, `MinRecentTopicMentions` 2). The profile block ends with one line, `Lately (7 days): marathon
  (5 mentions), Ana (2 mentions)`: entities of the owner named by live facts, counted by the distinct facts extracted
  in the window from what the person said (live user messages), never the person themselves. What the agent said or
  recalled does not count; ties break by name so the block stays byte-stable, and it is rebuilt at least daily so the
  window slides. One read per rebuild, only when enabled.

- **`SupersededFact.ValidUntilPrecision`** (and `EffectiveDatePrecision`), so a predecessor's end prints at the
  precision it was stated.

- **`RecallOptions.MaxRelationships`: how the recalled people and things relate reaches the agent.** The live
  relationships touching the recalled entities are read in one query (`IRelationshipRepository.GetLiveAmongAsync`,
  `ILongTermMemoryService.GetRelationshipsAmongAsync`, both names included, as `RecalledRelationship`) and rendered
  by both renderers as `Rosa — best friend → Carmen` (`MemoryContext.RelevantRelationships`; shared ones labelled like
  every shared item). Relationships had no section in the recalled context at all, so "Carmen is my best friend",
  stored as a relationship, never reached the agent ("is she a colleague or a friend?"). 0 (the default) reads none.
  Live recall only: an edge has no transaction clock to reconstruct a past instant with.
- **`IRelationshipRepository.EndAsync`**: ends a relationship by setting its `valid_until` (the first end is kept;
  the edge stays for history). New members have default implementations that throw `NotSupportedException`.

- **`LlmExtractionOptions.MarkCorrections`: a correction closes what it replaces.** Every extractor is asked to mark
  what a correction replaces ("actually Arcade Fire, not Radiohead" adds `"replaces": "Radiohead"`;
  `ExtractedFact.Replaces` / `ExtractedPreference.Replaces`), and with `SupersedeReplacedFacts` the write closes the
  live fact or preference that stated it: a fact of the same subject whose object is the replaced value, or states
  the same relation and contains it as whole words; a preference of the same category that names it. Preferences had
  no supersession at all, and a plan ("the full marathon instead of the half") has no single-valued relation, so both
  values stayed live. Off (the default) every prompt is byte-for-byte what it was.
- **`Preference.InvalidatedAtUtc`**, projected as it is on `Fact`, so a caller can tell a superseded preference from a
  live one.

- **An event carries the day it happened (`Fact.OccurredOn` / `OccurredOnPrecision`, stored as `occurred_on` /
  `occurred_on_precision`).** Under `TemporalValidityMode.Extract` the extractor is asked to give a one-off event that
  already happened ("yesterday I went hiking") the date it happened instead of a validity period, and every renderer
  reads it "(on 2026-09-26)". Before, the model wrote the day as `valid_from` alone, which read "since", or as
  `valid_from` = `valid_until`, which dropped the event from the profile block the day after. An event keeps no
  validity of its own; told again without a date it keeps its day. "Moved to" a place entails living there since the
  move's day. As-of recall, derivation (ordering, durations), the conflict block, the MCP projection and
  `MemoryHistory.OccurredOnUtc` read it; two events on different days are never merged as one statement.

- **Dates reach the prompt, at the precision they were stated.** A fact's validity dates now keep how precisely
  they were written (`Fact.ValidFromPrecision` / `ValidUntilPrecision`, the new `DatePrecision` enum, stored as
  `valid_from_precision` / `valid_until_precision` on every fact write path); the extractor records it, because only
  the parser can tell "2024-03" from "2024-03-01". With the new `IncludeDates` switch
  (`ContextFormatOptions` / `AgentFrameworkOptions.ContextFormat`, and `WorkingMemoryOptions` for the profile block)
  relevant facts render their dates by one rule (the conflict and supersession blocks too; Semantic Kernel through
  `MemoryRecallSecurityOptions.IncludeDates`) (`Rosa moved to Lyon (since 2024-03)`, `(until 2027-06)`,
  `(2024 to 2027)`, `(on 2026-09-26)`), and a recalled turn from another session carries the day it was said
  (`[2026-09-20] I went hiking yesterday.`). Found in simulated conversations: the date of a move was extracted and
  stored, and the agent answered "I don't have the date", because relevant facts rendered as `subject predicate
  object` only. Off (the default) the prompt is byte-for-byte what it was. Due and expiring reminders, which always
  printed a date, now print it at its precision too (unchanged for dates stored before precision was).

- **`MemoryOptions.SharedRecallBudget`: shared knowledge gets its own recall budget and its own label.** With one
  budget, a large shared corpus (a book, a catalogue, a manual) competes with a person's own memories for the same
  top k and wins by numbers: measured on four embedding models, shared items took 7 to 8 of 10 fact slots on
  questions about the person and pushed out answers the person had given. A similarity floor cannot fix that (the
  shared items are relevant by score, just not about the person); separate budgets do: own top k plus shared top n
  cut shared items per question from 7.6 to 3.0 with every answer kept or better, on every model tested. When set,
  an owner's recall that includes shared memory searches its own rows and the shared rows separately (live,
  point-in-time and fan-out legs alike; predicate expansion and derived facts read the owner's own rows), and
  `MemoryContext.SeparatesSharedKnowledge` tells the renderers, which then show owner-less entities, facts and
  preferences under a "shared knowledge, not about the user" label instead of "Known facts" / "User preferences".
  A long-term search called directly then returns up to its limit of own rows plus up to the budget of shared ones.
  Null (the default) keeps one budget and renders as before.
- **`LlmExtractionOptions.OwnPreferencesOnly`: a preference is the user's own stated taste.** Every extractor is
  told that someone else's taste ("my brother hates cilantro", a character who "does not like raw eggs") is a fact
  about that person and that a request ("recommend some music") is not a preference. Found live: a taught book's
  characters' tastes, and a request, were stored as the user's preferences, and a preference always renders as the
  user's. Off (the default) every prompt is byte-for-byte what it was.

- **Forget a message without deleting it: `IShortTermMemoryService.InvalidateMessageAsync`.** The message
  stops being recalled or read back (recent messages, message search, whole-session and conversation reads, source
  quotes, session previews) but is kept, with its provenance, for history: as-of reads of times before it was
  forgotten still return it, and `Message.InvalidatedAtUtc` says when it was forgotten (date grounding still reads
  its timestamp). The unscoped message search now over-fetches as the filtered search did and still returns at most
  `limit`, so forgotten messages do not leave it short (unless more than the over-fetch margin of them outrank every
  live match); a session with nothing live left lists by when it was created. The facts learned from it are
  separate memories and stay. Found live: after forgetting a person and every fact about them, the agent still
  answered from the message that named them. New members have default implementations that throw
  `NotSupportedException` (`IMessageRepository.InvalidateAsync` too), so existing implementations still compile.
- **`ExtractionRequest.ShareWithEveryone`: general knowledge, recalled by everyone.** A book, a manual or a
  policy is taught once and stored **shared** (no owner): every owner's recall finds it (shared is included by
  default) and nobody's profile block lists it (the profile reads only the owner's own memories). It is an
  explicit administrative write, the deliberate way to make the owner-less write that strict multi-tenant
  isolation refuses from a tenant operation. Its entities are resolved against **shared entities only**, so a
  book's “Alice” never attaches to a user's private “Alice”, and a tenant's writes never replace or aggregate
  shared facts (a tenant's extraction may still add an alias to a shared entity it matches, as before). Cannot be
  combined with `UserId`. Found live: a book taught
  into a person's own memory put its facts in that person's profile, and three of eight agent models then
  called the user “Alice”.
- **`AgentFrameworkOptions.RecalledMemoryBeforeQuestion` (off): the memory before the question.** MAF appends
  a context provider's messages after the request, so the model reads the question and then the recalled
  memory. Llama 3 models (llama3.2 3B, llama3.1 8B, measured by replaying one prompt both ways) read a system
  message in last place as the end of the turn and answer with nothing; with this on they answer from the
  memory. Off by default: every other model's prompt layout is unchanged. Both the Neo4j and the NAMS
  providers honour it.
- **`ExtractionOptions.SkipPlainQuestions` (off): a question that states nothing costs no extraction.**
  With `IgnoreQuestions` the model returns nothing for “Where does my brother live?”, yet the call cost
  1.0–1.1 s and ≈450 prompt tokens per question (measured). A turn is skipped only when every sentence is a
  question and nothing in it could be new: no digits, no time words (“next week”, “in October”), no names,
  and no “I” beyond the opening (“Do I…”); “What does Dana do?” and “…my trip next week?” are still
  extracted. Precision over recall, like `SkipUninformativeTurns`.

- **`AgentFrameworkOptions.ExtractInBackground` (dark): the answer does not wait for memorising.**
  Extraction is a model call plus resolution and writes; inline, every run waited for it although the
  reply was already complete. On, the turn's messages are still stored inline and extraction goes to
  the new `IBackgroundExtraction` (registered by `AddAgentMemoryFramework`): in order per session,
  concurrently across sessions (`BackgroundExtractionConcurrency`, default 4), carrying the turn's
  owner and store scope, drained on shutdown for up to `BackgroundDrainTimeout` (30 s). All three
  entry points that extract on persist (the context provider, the chat-history provider, the facade)
  share one dispatcher, so they behave the same. Register your own `IBackgroundExtraction` to hand the
  work to another scheduler. Queued work resolves its services from a fresh scope (the turn's, an ASP.NET
  request say, has usually ended), runs on the thread pool rather than the caller's context, and is its
  own trace linked to the turn's. With `ExtractionContextTurns`, the read-only context is only what came
  before the turn: extracted later, the newest stored messages can be the next turns. Measured, 10 live turns per arm with a 6 s pause between turns: median
  answer 3.5 s → 1.5 s (−57%), p95 9.7 s → 4.5 s, same facts stored. The trade-off: a fact stated in
  one turn may not be recallable in the next if that turn starts before extraction finishes.
- **`ExtractionOptions.ResolveUserToName` + `LlmExtractionOptions.CaptureUserName` (dark): "user" is
  the owner.** The extractor calls the speaker "user", so one person was stored under two names ("Dana |
  lives in | Porto" beside "user | is learning | cello" and "Lena | is sister of | the user"), and the
  profile listed both. `CaptureUserName` asks every extractor rung for a `user | is named | <name>` fact
  when the user states their name; `ResolveUserToName` then stores facts whose subject or object is
  "user" (or "I", "me") under that name, taken from the same extraction or, in a later session, from
  the owner's latest live stored naming fact (one keyed read, `IFactRepository.FindLatestObjectAsync`,
  whatever casing or separators the extractor used; a failed read leaves the words used). Rewritten:
  "user"/"I"/"me" as a subject, "user"/"the user" as an object; never what the assistant said about
  itself, never the naming fact itself, which is also never merged away. A fact now stored under the
  name also supersedes (for single-valued relations) what was stored under "user" before the name was
  known. Until a name is known nothing changes; the words used are kept as `subject_surface` /
  `object_surface`; with `CanonicalFactSubjects` the name resolves to the known person's full name. The
  Relationships too: "user -WORKS_AT-> Fabrikam" was dropped at extraction ("source entity 'user' not
  resolved"); with the option it starts at the user's person entity (the one named in the same turn,
  else the stored one, found live: never a name merged into another person or invalidated, via the new
  `IEntityRepository.FindLiveByNameAsync`; no edge from a node to itself). Live: "I'm Ana, I work at Fabrikam in Madrid; my brother Tiago lives in Lyon"
  stored all three relationships from Ana, none skipped. The
  instruction only adds the naming fact: an earlier wording ("refer to the person speaking as user") made
  the model return nothing for book passages ("fictional text; no user memory"), 6 of 18 chunks; now 1 of
  18, as without the option. Measured on one two-session conversation: without it 3 facts about "Dana" and 5
  about "user"; with it all 8 under "Dana", including the second session's.
- **`AgentFrameworkOptions.ExtractFromUserMessagesOnly` (dark): learn from what the user said.** With
  auto-extraction on, the agent's reply was extracted too, so every time the agent repeated a fact back
  ("you live in Porto, right?") the fact's mention count went up, and a summary reply re-learned the
  profile as new rephrased facts. On, only the turn's request messages are extracted; the reply is still
  stored as a message. Applied by every entry point that extracts on persist (the context provider, the
  chat-history provider, the facade). Measured on one six-turn conversation: 11 facts with the reply (three rephrased
  duplicates, "lives in Porto" at 3 mentions from echoes alone) against 8 facts, one mention each,
  without. Off by default because an agent that states new facts itself (tool results, lookups) would
  no longer have them extracted.
- **`ExtractionOptions.DeduplicateWithinExtraction` (dark): one fact per statement.** A single message
  produced "moved to | analytics team" and "moved to | analytics": same fact, two nodes. On, a fact at
  least `WithinExtractionDuplicateThreshold` (0.93) similar to another fact of the same extraction is
  dropped in favour of the more confident one. The threshold is measured: duplicate phrasings scored
  0.912–0.996 with bge-m3, the closest distinct pair ("mentor of" / "manager of" one person) 0.879.

  Similarity alone is not enough: two facts merge only when they share a subject, differ in one of
  predicate and object, carry the same numbers and negations, and have no conflicting validity window
  ("has 2 kids" / "has 3 kids" and "is vegetarian" / "is not vegetarian" score as near-identical). The
  user's phrasing is kept over the assistant's, then the more confident; it takes over a date or source
  turn only the other had, and the dropped one is reported as a `Skipped` outcome
  (`MemoryErrorCodes.FactMergedWithinExtraction`).
- **`ExtractionOptions.CanonicalFactSubjects` (dark): one person, one fact subject.** Extraction writes
  the words used, so "Tomás | moved to | analytics team" and facts about "Tomás Silva" had two subjects
  for one person. On, a fact's subject and object are stored by the resolved entity's name (the words
  used are kept as `subject_surface` / `object_surface`), so mentions merge into one fact and keep their
  ABOUT edges. Names that resolved to no entity are kept as written.

- **`AgentMemoryChatHistory`: chat history without the injected memory.** MAF's default
  `InMemoryChatHistoryProvider` stores the memory a context provider injected, so every turn's recalled
  blocks were sent again on every later turn (measured: 17 messages instead of 8 on the third call).
  `AgentMemoryChatHistory.CreateInMemoryProvider()` is that history without them;
  `ExcludeInjectedContext` is the filter on its own, and `Neo4jChatHistoryProvider` stores through it.
  The samples use it.
- **`EntityResolutionOptions.IndexedCandidates` (dark): resolution that scales with the owner's
  entities.** By default every live entity of a mention's type is loaded with its vector on every
  extraction: an owner with 5,000 people cost 0.8–1.2 s per resolution. On, the string matchers get the
  candidates without vectors (`IEntityRepository.GetByTypeWithoutEmbeddingAsync`, a default-bodied
  addition), the semantic matcher gets the entity vector index's nearest neighbours
  (`SemanticCandidateLimit`, default 20), and a match is read back in full before anything writes it.

- **A local embedding model is one variable away.** `AgentMemory.Inference` gains an `ollama` provider
  (`http://127.0.0.1:11434/v1`, no key, `bge-m3` by default, `OLLAMA_MODEL` for chat; used only when
  named, never auto-detected), and `AI_EMBEDDING_PROVIDER` alone now moves embeddings to another
  provider, filling what is not set from that provider's own variables and defaults (never from the
  chat provider; with `AI_EMBEDDING_ENDPOINT` set, the key comes only from `AI_EMBEDDING_API_KEY`, so
  a key only goes to the host it was issued for). `AI_EMBEDDING_PROVIDER=ollama` puts
  embeddings on a local bge-m3 while chat stays remote; `=bitdeer` moves them back. Ollama's `bge-m3`
  returns the same vectors as `BAAI/bge-m3` (measured cosine 1.0000), so an existing store keeps
  working. Measured per short text: 52 ms local (GPU), 70 ms CPU-only, 1.3 s typical for the hosted call.

- **`AgentMemory.Inference` (new package).** One environment contract for every inference host:
  `AI_INFERENCE_PROVIDER` selects `azure`, `bitdeer`, `openai`, `foundry` or `openai-compatible`,
  and a resolver turns it into chat and embedding clients over two protocol families. The library
  packages still construct no model client and are unchanged; this is for hosts. Use it with
  `services.AddAgentMemoryInferenceFromEnvironment()`, which fails at registration rather than at
  first use.
- **Bitdeer support.** `BITDEER_API_KEY` alone configures chat (`zai-org/GLM-5.3-Flash`) and
  embeddings (`BAAI/bge-m3`).
- **Embedding dimensions are resolved, never guessed.** The width is store-defining — it builds the
  Neo4j vector index — so an unknown model fails closed with the reason rather than defaulting.
  `AI_EMBEDDING_DIMENSIONS` sets it explicitly and overrides the shipped table.
- **Run identity is `model@provider`** (`model@provider/dims` for embeddings) everywhere a measured
  number is written, extending the provenance stamp added in 1.5.0. The same model id served by two
  hosts is not the same measurement.
- Docs: [`docs/configuration/inference-providers.md`](docs/configuration/inference-providers.md) is
  the operator contract.
- **Partial-name entity resolution (opt-in).** `EntityResolutionOptions.EnablePartialNameMatch`
  resolves a partial person name to the **one** known person whose name contains it as whole words,
  or is contained by it: "Priya" → "Priya Nair". Before, a first name alone matched nothing (not
  equal, token-sort ratio 67 < 85, a one-word embedding below 0.8), so every later mention created a
  second person. The matcher never guesses: with two Priyas known it declines, records a
  `memory.resolve.partial_name_ambiguous` activity event so a host can ask which one was meant, and
  leaves the decision to the remaining matchers exactly as with the option off.
  People only by default (`PartialNameMatchTypes`): "Microsoft" and "Microsoft Research" are
  different organizations. Reported as `EntityMatchType.PartialName` (new member, value 4) at
  `PartialNameMatchConfidence` (default 0.9, the SAME_AS band: resolves without rewriting aliases).
  Off by default.
- **Embedding cache (opt-in).** `MemoryOptions.EmbeddingCacheCapacity` remembers the vectors of the
  most recently embedded texts (LRU, container-wide, in memory). Measured on a live turn: the user's
  message was embedded twice (as the recall query and again when stored), and known entity names were
  re-embedded every turn they were mentioned, each a ~1 s round trip for an identical vector. `0`, the
  default, disables it.
- **A complete, correlated trace per turn** ([`docs/observability.md`](docs/observability.md)). One
  vocabulary, `MemoryTelemetry`, names every span and attribute. New spans: `memory.hook.recall` and
  `memory.hook.ingest` (the PRE/POST hooks, with session and conversation, and only *whether* the turn
  was owner- and app-scoped: those ids are tenant data; the session id is read from W3C baggage when a
  host propagates one), `memory.route` (the recall policy's
  decision), `memory.compose` (admission and formatting) and `memory.embed` (inputs, cache hits, sent).
  Recall legs carry `memory.type` and `memory.results.count`. Neo4j spans carry `db.system`,
  `db.operation.name`, `db.rows`, the server's own timings when the caller consumes the summary, and
  `db.attempts` / `db.retries` (managed-transaction retries were invisible). Failures record the exception
  *type* (`error.type` + an `exception` event), never its message. Background access tracking and
  enrichment run in their own traces **linked** to the recall or ingestion that queued them. AgentMemory's
  own queries that no marker recognised are named `unregistered:<index-or-label>:<hash>` (literals and
  numbers normalised) instead of one `unknown` bucket (a live session had 340 of them; now 0); Cypher passed
  to the graph-query service is never given a structural name. `memory.compose` counts admission flags, exclusions and dedup drops.
  Nothing is recorded without a listener.
- **`memory.extract.attempt` spans.** Every extraction model call is a span tagged with its outcome
  (`ok`, `salvaged`, `syntax_error`, `schema_error`, `truncated`, `filtered`), the provider's finish
  reason, output tokens, items kept and dropped, and the error in words. A failed extraction is no
  longer only "raw length 2,354" in a log line. `LlmExtractionOptions.LogRawResponseOnFailure` (off)
  additionally logs the first 2,000 characters of an unusable reply.

### Changed

- **Dates and the shared-knowledge budget are on by default.** `IncludeDates` is now true on every renderer (Agent
  Framework `ContextFormatOptions`, Core `MemoryContextFormatterOptions`, Semantic Kernel `MemoryRecallSecurityOptions`,
  `WorkingMemoryOptions`) and `MemoryOptions.SharedRecallBudget` is 3: in simulated conversations both kept every answer
  and improved the dated ones. A store without shared memory of a kind is no longer searched for it (the split had
  searched twice per memory type everywhere; now one cached existence check per store and kind). Shared knowledge
  written in the same process is recalled at once; one written by another process, within 30 seconds. Set
  `IncludeDates = false` or `SharedRecallBudget = null` for the earlier prompt. The model-dependent extraction switches
  (`TemporalValidityMode.Extract`, `MarkCorrections`, `OwnPreferencesOnly`) and `SupersedeReplacedFacts` stay opt-in.

- **Entity resolution reads shared candidates by an index seek.** Entities carry `owner_key` (`"*"` when shared) on
  every write path, with an index and a backfill at bootstrap for existing stores, and the "own or shared" candidate
  read seeks the shared half by `owner_key = '*'`. It read every entity of the type across all owners to find the
  shared ones (`owner_id IS NULL` cannot be sought): 1,122 database hits on a store of 868 entities, growing with the
  whole store.
- **A preference stating a single-valued relation replaces its previous value**, marked as a correction or not:
  "Favourite band is Arcade Fire" closes "Favourite band is Radiohead" in the same category (with
  `SupersedeReplacedFacts`). Found in simulated conversations: the model did not always mark "not Radiohead".

- **A relationship said again is the edge already stored, and a single-valued relation ends its previous edge.**
  Extraction reuses the live edge with the same source, relation and target, so "lives in Lyon" stated twice is one
  edge (it was two: the store merges on id and every extracted relationship had a fresh one); the restatement keeps
  the stored edge's sources (adding its own), validity, description and attributes. With
  `SupersedeReplacedFacts`, a new edge of a single-valued relation ends the previous one from the same source,
  in any of its present-state forms ("lives_in Copenhagen" ends "lives_in Hamburg"; "employed_by" a new firm ends
  "works_at" the old one), and only once the new edge is stored. Found in simulated conversations: the facts were
  replaced and both residence edges stayed.
- **`favourite <thing>` is one relation however it is written**: "has favourite band", "favourite band is" and
  "favorite band" are replaced by a new favourite band.
- **A marked correction closes the fact it names, conservatively, before supersession runs**: among the live facts of
  the subject that mention the replaced value (either containing the other, as whole words), those stating the new
  fact's relation; failing that, the one fact that mentions it, only if it is the only one and the mention is more
  than one coincidental word. So "works for a wind energy firm, replaces the shipping company" closes "works at a
  shipping company" and leaves "left the shipping company" (a true event), and "age 7, replaces 6" never closes
  "weighs 6 kg". A correction on a shared write closes shared facts (it closed nothing before).

- **The speaker is the named person, not an entity called "user".** With `ResolveUserToName` (on by default), once
  the user's name is known an extracted "user" (or "the user", "I", "me", "myself") entity is written under that name,
  or not at all when the person is already an entity, and a relationship from a self word lands on the person: the
  prompt calls the speaker "the user", and the model listed "user" among the people, so a "user" node stood beside
  the person's own. Until the name is known it is stored as before, so no relationship hanging from it is lost.
- **A question's presupposition is not a statement** (`IgnoreQuestions`, on by default): the instruction now says
  that what a question takes for granted is not stated either ("When did I move to Lyon?" was stored as a move).

- **Write-time supersession recognises a change of mind stated in other words** (with `SupersedeReplacedFacts`):
  - a new value replaces **every present-state form** of its relation, not only its own predicate: "works for"
    replaces "works at", "employed by" replaces "works for". The forms are declared in the vocabulary
    (`presentForms`); history forms ("worked at", "used to work in", "lived in") neither replace the current value
    nor are replaced by it;
  - a stated **age** is written as the single-valued `age` relation ("Bruno is 7 years old" replaces "6 years
    old"; a bare number after "is" is left alone);
  - **`favourite <thing>`** is single-valued per thing (a plural, "favourite bands are", is not);
  - an **event states the state it entails** when the vocabulary declares it: "moved to Copenhagen" also writes "lives
    in Copenhagen", which replaces the previous residence; only from a completed form ("moved to", not "moving to"),
    for an event that has happened, when the object is a place ("moved to the analytics team" states no home), and
    never over a current state the same turn states ("I moved to London in 2010; now I live in Paris"; "I lived in
    Paris" is history and does not count); two moves in one turn each state their home, the later replacing the
    earlier;
  - a value whose validity has **already ended** ("worked at Google until 2019") no longer replaces the current one.

- **A shared write (`ExtractionRequest.ShareWithEveryone`) stores no preferences** (single and batch extraction). Shared knowledge has no user,
  so nothing it states is the user's taste; its facts are kept. The dropped count is tagged on the extraction
  span (`memory.extract.shared_preferences_dropped`).
- **An owner's mention joins a shared entity by exact name or alias only.** Fuzzy, partial-name and semantic
  matching see the owner's own entities; the exact matcher sees shared ones too. Found live: a person's "Bill
  Evans" (the pianist) was merged by the partial-name matcher into a taught book's "Bill" (the lizard), and his
  relationship pointed at the lizard. A shared write, or a resolution without an owner, is unchanged.
- **Similarity thresholds say which scale they are on.** Neo4j's vector search scores `(1 + cosine) / 2`, so
  `RecallOptions.MinSimilarityScore = 0.7` is a cosine of 0.40 (and 0.55 a cosine of 0.10, which admits almost
  everything); the in-process matchers (`SemanticMatchThreshold`, `WithinExtractionDuplicateThreshold`) compare raw
  cosines. Documented on each option.

- **Owner-first vector recall (`MemoryOptions.OwnerFirstVectorThreshold`, default 500).** The vector index is
  shared by every owner and filtered afterwards, so other owners' near-identical facts could crowd a small owner
  out: measured, a 24-fact owner got 2 of its facts in the global top 60, and a stored answer (“Dana works at
  Northwind”) was reported as “nothing stored”. An owner holding at most the threshold of facts (with shared,
  when included; counted only up to the threshold + 1 and cached 30 s) is now searched by scoring its own facts
  exactly, which cannot be crowded and costs about the same (1–2 ms at 24 facts, ≈15 ms at 306, ≈0.05 ms a
  fact); larger owners keep the index and its escalation. Both the live and the as-of fact search do it, with
  every clause of the indexed query (validity, derived filter, recency re-rank, projection). 0 turns it off
  (LongMemEval pins it off). Recall spans carry `memory.vector.owner_first`.
- **Reasoning traces are searched only when they are shown.** The context provider asked recall for reasoning
  traces (`MaxTraces`, default 3) although its formatter drops them unless `IncludeReasoningTraces` is on (off by
  default): a vector query per turn whose result was thrown away (≈35 ms, measured). It now asks for none when
  it will not show them.
- **Fan-out never splits a statement.** “My brother Pablo lives in Seville and my sister Lena lives in Berlin”
  matched rule C2 (a name each side of “and”) and cost the answer path an extra embedding and two more vector
  searches per memory type (+80 ms, measured). A declarative statement (no question mark, no interrogative,
  not opening with a request or an auxiliary) is no longer fanned out; “Tell me about Pablo and Lena” still is.

- **New defaults: the answer does not wait for memorising, and memory learns what the user said.**
  Four switches that shipped dark in this release are now on by default (all measured live):
  - `AgentFrameworkOptions.ExtractInBackground`: median answer 3.5 s → 1.5 s. With a next-turn guard,
    `RecallWaitsForPendingExtraction` (2 s): recall waits, at most that long, for the same owner's
    extraction still running, so a fact stated in the last turn can be recalled in this one. One owner's
    turns are learned in order, different owners in parallel. Turn it off on hosts that freeze the
    process after replying (serverless).
  - `AgentFrameworkOptions.ExtractFromUserMessagesOnly`: the agent repeating a fact back no longer counts
    as a mention, and its paraphrases are no longer stored as new facts.
  - `ExtractionOptions.ResolveUserToName` + `LlmExtractionOptions.CaptureUserName`: what the user says
    about themselves is stored under their name, not "user".
  - New `LlmExtractionOptions.IgnoreQuestions`: a question states nothing. "What do you remember about my
    brother?" had created an entity "user's brother" and the fact "Marta has a brother brother"; with
    it, 2 of 2 runs stored nothing from the question, and book extraction was unchanged (0 empty chunks
    in 12).
  The LongMemEval harness pins all four off, so its measured path is unchanged.

- **The working-memory profile tier is on by default.** A compiled "about this user" block (stable facts,
  active preferences, salient entities; at most 300 tokens) is now built after each write and rendered
  ahead of recall. Without it a new session asked "what do you know about me?" answered "a pretty thin
  file": a generic question's embedding matches few stored facts. With it the same question returned the
  user's name, job, employer, manager, family and preferences (3 of 3 runs), at the same answer time.
  `MinFactMentionCount` defaults to 1 (at 2 a short relationship's block held no facts). Costs: about
  300 prompt tokens per turn and a rebuild after each write. `WorkingMemory.Enabled = false` restores the
  previous behaviour.
  With the tier on, the Neo4j package activates its schema extension (`working-memory`, the
  `:User.identifier` constraint that makes the per-owner write race-safe) so the two cannot disagree.
  The block keeps itself current: it records the next moment a fact in it can expire or start and is
  rebuilt on the first read after it, including a block that is empty until a future fact starts; a
  prune or a failed rebuild removes the block's text (a hard prune must not leave the removed text in
  every prompt) and marks it due, so the owner's next read rebuilds it from what remains rather than
  going without a profile until the owner writes again; a rebuild on read that fails (a read-only
  connection, a timeout) never fails recall, and serves no block (or, with
  `ClearOnRebuildFailure = false`, the stored one), and is not retried for that owner for a minute; a
  new fact reaches a block whose slots are full of facts mentioned more often (`RecentStableFactSlots`,
  4 of the 12, go to the most recently learned of the rest; 0 restores slots by mentions only); a CLI
  `invalidate` / `supersede` marks the owner's block due; MCP recall now returns the block
  (`workingMemory`), which it read and dropped; new facts reach it (the most recently touched win a
  slot, while the text keeps a stable order). Semantic Kernel renders the block even when similarity
  found nothing, which is the question it exists to answer.
  **Upgrading a database that already ran the tier** (it was opt-in before): the constraint cannot be
  created while two `:User` nodes share an `identifier`. Check with
  `MATCH (u:User) WITH u.identifier AS id, count(*) AS n WHERE n > 1 RETURN id, n` and merge any
  duplicates before `migrate`.

- **Fan-out legs are embedded in one request.** When recall fan-out splits a question into sub-queries,
  each leg's query was embedded in its own request, one after another, after the main query: three
  sequential round trips on a two-part question (measured ~110 ms against a local model, ~2.6 s against
  a hosted one). The legs now go out together; if that request fails, each leg is embedded on its own
  as before.

- **The samples, `agent-memory-mcp` and the benchmark harness read the provider contract** instead
  of `AZURE_OPENAI_*` directly. **Azure-only machines are unaffected:** Azure is first in
  auto-detect and a test pins that a machine with only `AZURE_OPENAI_ENDPOINT` / `_API_KEY` /
  `_DEPLOYMENT` resolves exactly as before.
- **Samples and `agent-memory-mcp` now set `Neo4jOptions.EmbeddingDimensions` from the resolved
  model.** They previously relied on the 1536 default matching Azure's `text-embedding-ada-002`. On a
  1024-wide model that default builds a vector index that cannot match its own writes, with no error
  at any point.
- One SDK version set across the repository (`Microsoft.Extensions.AI.OpenAI` 10.8.3,
  `Azure.AI.OpenAI` **2.1.0**, `OpenAI` 2.12.0 referenced explicitly); three consumers previously
  carried three different pairs. `Azure.AI.OpenAI` is the newest *stable* release — 2.7/2.8/2.9 are
  all prerelease, and a shipped package may not depend on one.

### Fixed

- **An object the model wrote twice is stored once.** "Daniel | is a chef | chef" rendered "Daniel is a chef chef":
  a predicate that ends with its own object's words (with or without a leading article) is trimmed at write, on every
  fact, and an article left dangling moves to the object ("Daniel | is | a chef", "lives in | the Netherlands");
  "works at | Acme" and a predicate that would be left empty are unchanged.

- **"What do I have coming up in October?", asked in September, recalled last October** (`ResolveTemporalQueries`).
  A month still ahead this year, named without a year, now resolves to last year only in a past-tense question
  ("what did I do in October?") that points nowhere ahead ("where did I say I'd be", "what was planned" stay at now);
  otherwise the recall stays at now. Found once extraction dated future facts: the
  point-in-time recall of last October hid an appointment dated this October, and the agent answered "nothing".

- **Supersession replaces only a value that holds now**: one that has ended is history (closing it hid it from as-of
  recall) and one that has not begun is a plan. The same rule for winners and for the losers the query finds.

- **Which value one extraction leaves current is decided once, the same on both write paths** (with
  `SupersedeReplacedFacts`). Two values of one single-valued relation in one turn ("I moved to Copenhagen, then to
  Oslo", two favourite bands) closed each other on the batch path, which writes both before supersession runs. Now a
  value a correction of the same extraction names is old; of one relation's values the last said that is not old is
  current; every other one supersedes nothing and is closed by the current one once everything is written. So a
  correction wins over its old value restated after it, chained corrections ("Oslo now, not Copenhagen, where I'd
  moved from Berlin") leave the newest, and favourites follow the same rule. A correction naming its own value marks
  nothing, and a correction's other-relation fallback leaves alone what this extraction created or said after it.
  A value that has ended is never current; of two dated values the later-dated one is, whatever order they were
  said in; no correction of the extraction closes its current value ("Copenhagen, not Oslo ... no, Oslo"); a
  current value that fails to write is stood in for by the latest value not corrected away; nothing is closed until
  every fact of the extraction is written, on either path; and the current value supersedes what a replaced one would
  have (under another self word, say).

- **A month was stored as a day.** The temporal instruction now asks the model to write a date only as precisely as
  it was stated ("2024-03" for "in March 2024"): it wrote "2024-03-01", the stored precision was a day, and the agent
  answered "on March 1st". The parser already kept the reduced forms.
- **Extracted dates were resolved against a guessed year.** The temporal instruction tells the model each turn
  carries its time, but only the multi-session extractor sent it; the single-session extractors (every agent turn)
  sent none, so "a half marathon in April", said in September 2026, was stored as April 2025. With
  `TemporalValidity = Extract` every extractor now prefixes each turn with its time, by one rendering.

- **"works for" never superseded "works at".** Cardinality resolved stored predicates with the question-side
  resolver, which refuses stored-only forms, so a predicate stored under a single-valued relation counted as an
  unknown, multi-valued one. Stored predicates now resolve through the stored forms.

- **Entity resolution's vector-index prefilter read `SemanticMatchThreshold` on the wrong scale.** The threshold is
  a cosine (the semantic matcher computes one); the index scores `(1 + cosine) / 2`, so the default 0.8 asked the
  index for anything above a cosine of 0.6. It is converted now. The matcher already rejected the extras, so which
  entity resolves does not change; the candidate list is the one the setting describes.

- **The fact that names the user keeps the subject `user`.** With canonical subjects on, an extraction in which
  "user" resolved to the person the user named ("Hi! I'm Dana") stored the naming fact as `Dana | is named | Dana`,
  so the name was never found again (it is looked up under `user`) and the user appeared beside themselves as a
  separate person. Words that mean the user are now renamed only by the user-name rule, never to an entity's name.
- **One embedding request for a turn's new names, on the path every turn takes.** The batched pre-embedding
  of entity names (one request for all new names instead of one per name) only ran inside the multi-session
  batch pipeline; a single extraction request (every agent turn) never opened the resolution batch it needs,
  so four new names cost four sequential embedding calls (measured: 275 ms locally, ≈4.8 s against a provider).
  A single request now opens one, or joins the one already open.
- **The owner-scoped similarity scan is owner-bounded again when shared memory is included.**
  `owner_id = $owner OR owner_id IS NULL` cannot be seeked (Neo4j indexes no nulls), so with shared included
  the fallback scan read every fact in the store (profiled: 1,119 of 1,119 rows for a 306-fact owner). It now
  filters on the indexed `owner_key` (the owner, or `*` for shared): two index seeks.

- **Every extracted memory has a path back to what the user said.** Each Agent Framework component minted
  its own id for a caller's message: `Neo4jChatHistoryProvider` stored it under one id,
  `Neo4jMemoryContextProvider` extracted from a never-stored copy under another. So no `EXTRACTED_FROM`
  edge ever reached the user's words (edges went only to the assistant's reply), and with
  `ExtractFromUserMessagesOnly` there were no edges at all and every `source_message_ids` entry pointed at
  nothing (found by an external review; confirmed on live data: 0 edges, 0 of 9 ids resolving). A request
  message now gets one id, stamped once on the `ChatMessage` (its `MessageId`, if the caller did not set
  one), and every component stores it under that id; the context provider stores the user's message
  itself, and the store MERGEs on the id, so running both providers still leaves one node per message.
  Verified by a real `ChatClientAgent` turn against Neo4j with user-only extraction on and off,
  background extraction on and off, and with and without the chat-history provider: every entity, fact
  and preference has an edge to the user's `:Message`, every id resolves, one node per message. Cost: one
  more embedding and write per turn when only the context provider is configured.

- **Constructors that gained an optional parameter keep their 1.5.0 signature.** `Neo4jMemoryContextProvider`,
  `Neo4jChatHistoryProvider`, `Neo4jMicrosoftMemoryFacade`, `AgentTraceRecorder` and
  `ExtensibleMemoryContextProvider` gained a dependency this release; an added optional parameter is a
  binary break, so the old signatures remain as overloads and code compiled against 1.5.0 still loads.

- **`AgentTraceRecorder` records traces under the turn's owner.** It passed no owner unless given one, and
  the reasoning service does not read the ambient owner scope, so under strict multi-tenant isolation every
  trace write inside a provider's turn failed with "StartTraceAsync requires an owner scope". It now falls
  back to `IMemoryOwnerContext` (an explicit owner still wins).

- **A failed extraction or persistence is visible in the trace.** Both are swallowed so the turn still
  succeeds, but their spans ended with no status: the `memory.store.extract` span (or the ingest hook,
  for a persistence failure) now records the exception type and an error status, as does an extraction
  attempt whose transport retries ran out.
- **A partial name can never auto-merge.** With `PartialNameMatchConfidence` at or above
  `AutoMergeThreshold`, "Priya" was merged into "Priya Nair" as an alias, so a later "Priya" resolved
  through the alias and the ambiguity check never ran. Validation now refuses that combination.
- **"Priya's mom" is not Priya.** A relational name ("X's mom") is no longer a partial-name candidate
  for X.

- **Background writes land in the right store.** The access-tracking and enrichment consumers start in
  their constructor, so they inherited the store routing of whichever request first built the
  singleton: in a host with several application stores, access stamps and enrichment for application B
  were written to application A's store for the life of the process. Each batch now carries the
  application id it was queued under, and the consumer applies it around the write.

- **The agent answers the user's new message, not an old one.** Recalled conversation turns were
  returned newest first, and MAF appends a context provider's messages after the request, so they came
  after the user's new message. The last user turn the model read was an old one, and a live agent
  answered it instead. Recalled turns now go before the live thread (after any leading system messages
  the host supplied), in the order they happened, behind a one-line framing message (recalled text is
  reference data, not instructions). Memory blocks stay where they were, except on hosts that render
  them at the user role: those move to just before the user's message, so the question is always the
  last user message. Applies to `Neo4jMemoryContextProvider` and `NamsMemoryContextProvider` alike (one
  shared placement rule).
- **Recalled history no longer repeats the session's own chat history.** MAF hands a context provider
  only the caller's new messages, so `DeduplicateRecalledHistory` compared recalled turns against the new
  message alone and every turn the session's history already carried was sent twice. The dedup now sees
  the whole request (`Neo4jMemoryContextProvider`; the NAMS provider has no history dedup). `docs/agent-framework.md` shows how to keep recalled memory out of MAF's in-memory
  chat history, which stores injected messages by default.

- **LLM extraction no longer discards a whole response over one partial date.** With
  `TemporalValidityMode.Extract`, a model that knows only the month correctly writes ISO-8601
  `"valid_from": "2026-08"`. System.Text.Json accepts only full dates (by design, upstream), so the
  typed parse threw, the runner re-prompted with a misleading "not valid JSON", the model repeated the
  date, and every entity, fact and preference of the turn was lost. Measured live: 2 of 4 runs of one
  sentence stored nothing. `valid_from` / `valid_until` are now read leniently: `YYYY`, `YYYY-MM`,
  `YYYY-MM-DD` and full timestamps; a month or year means the **start** of the period for
  `valid_from` and the **end** of it for `valid_until`; an unreadable value drops only that date
  (recorded as a `memory.extract.date_dropped` activity event) and keeps the fact.
- **Validity dates are UTC, and an end date includes its last day.** A date-only value was read at the
  machine's *local* midnight, so the same extraction stored different instants on machines in different
  time zones. A value without an offset now means that date/time in UTC. A full date as `valid_until`
  (`"2026-08-15"`) now means the end of that day, not its first instant. Free-text dates are read only
  when they state their year, so nothing is filled in from the machine clock.
- **One unreadable item no longer costs the whole extraction.** A reply that is valid JSON with an
  item the schema cannot hold (a confidence written as `"high"`, an unreadable date) is now salvaged
  item by item: the readable entities, facts, preferences and relations are kept, and each dropped
  item is named by its path.
- **The repair prompt says what was actually wrong, and no longer grows.** On an unusable reply the
  runner used to say "That response was not valid JSON" (it usually was valid) and echo the whole
  reply back, so each retry cost more than the last and the model repeated its mistake. It now sends
  one replaced message naming the problem ("`facts[0].confidence`: The JSON value could not be
  converted to System.Double"), without echoing the reply. **Measurement note:** this changes the
  bytes of retry attempts only; a run whose every reply parsed first time is unaffected.
- **Truncated replies get room to finish; refusals are not retried.** A reply cut off by the output
  limit (`finish_reason = length`) is retried with twice the output tokens it used (ceiling 32,768)
  instead of an identical request. A content-filter stop is not retried at all.
- **New entities in one extraction are embedded in one request.** Resolution embedded each name the
  string matchers could not resolve in its own ~1 s round trip, sequentially. Those names are now
  embedded together up front; names already known cost no request.
- **A `memory.db.query` span ends when its result is read**, not when the driver returns a cursor (before
  the server had streamed anything); a result nobody finishes reading ends when the next query starts, a
  retry begins, or its transaction ends (`db.result.read = none | partial`).
- **Background queues no longer inherit the trace of whoever created them.** The access-tracking and
  enrichment consumers started inside the constructing caller's execution context, so every later
  background write became a child span of whichever request first built the singleton.
- **An entity created by resolution keeps the vector resolution already computed for its name.** The
  semantic matcher embedded the mention and discarded the vector; persistence then embedded the same
  name again. One remote round trip saved per new entity, identical vectors. Resolution itself is
  unchanged: the stored node and the turn's candidate set see the new entity without a vector until
  persistence writes it, as before, so later mentions in the same turn match exactly as they did.

### Note

Changing embedding model changes the store: 1536-wide and 1024-wide vectors cannot share an index,
so moving from `text-embedding-ada-002` to `BAAI/bge-m3` is a rebuild, not a configuration change.

## [1.5.0] - 2026-08-26

### Added

- **Recall fan-out (opt-in, off by default).** `MemoryOptions.FanOut` enables per-memory-type
  sub-queries: a deterministic gate decides whether a query is compound, a deriver splits it into
  typed legs, each leg retrieves against the real store, and the results merge into the monolithic
  sections by id keeping the higher score. Merged sections are **re-capped at the existing `MaxX`**,
  so a fan-out changes *which* items reach the prompt, never *how many*.
  - New public types: `MemoryTypeAffinity`, `RecallSubQuery`, `SubQueryYield`, `RecallFanOutReport`;
    `RecallRequest.SubQueries` and `MemoryContext.FanOutReport`. All additive; no interface members
    changed, so no default interface methods were needed.
  - Callers may supply `SubQueries` directly, which is honoured **even with the feature disabled** —
    an explicit request is not something a global flag vetoes.
  - `FanOutReport` distinguishes three states that must not collapse: `null` (the planner never ran),
    `GateFired = false` (it ran and declined), and fired-with-zero-contributions (it ran and changed
    nothing). `VoidReason` marks a report that cannot be read as a measurement at all.
  - Neo4j-backed hosts only in practice: the merge requires the scored search contracts.

### Verified

- **Neo4j 2026.02 / Cypher 25 compatibility.** Neo4j 2026.02 defaults *new* databases to
  `db.query.default_language=CYPHER_25`, which removes some Cypher 5 features. Checked against
  2026.02.3 (community, single database): the full schema bootstraps — 53 indexes and 13 constraints,
  including all six vector indexes with their `OPTIONS {indexConfig: …}` maps — and the integration
  suite passes **479/479**, identical to the 5.26 baseline. A differential plan sweep (every statement
  under both `CYPHER 5` and `CYPHER 25`) found **no statement that passes under 5 and fails under 25**.
  `CALL { WITH … }` and `id()` remain deprecated-but-working and are slated for migration. CI
  continues to gate on 5.26; no code change was required.

### Changed

- **⚠️ `agent-memory-mcp` now targets .NET 10.** The MCP server ships as a `DotnetTool`, so its target
  framework determines which runtime you must have installed to run it. **Installing or updating this
  tool now requires the .NET 10 runtime.** The library packages are unaffected — they continue to
  multi-target `net10.0;net9.0;net8.0`, so consuming `AgentMemory.*` from a .NET 8 or .NET 9
  application is unchanged.

  Every other app, tool, test and sample in the repository moved to `net10.0` at the same time. The
  MCP host could not be held back: `AgentMemory.Tests.Unit` references it, and a `net10.0` project
  cannot reference a `net9.0` one.

  Two things surfaced during the move and are worth knowing:

  - **Three known-vulnerable transitive packages** appeared under .NET 10's dependency resolution that
    .NET 9 never pulled: `SSH.NET` 2025.1.0 (GHSA-q939-rpr3-3284), `Microsoft.Bcl.Memory` 9.0.4
    (GHSA-73j8-2gch-69rq) and `MessagePack` 2.5.192. All are fixed — `Testcontainers.Neo4j` bumped
    4.11.0 → 4.14.0, the other two pinned at patched versions rather than suppressed. None reached a
    shipped package; all were in tools, tests and a sample.
  - **No performance claim is made.** The hermetic perf harness gates on query counts, which are
    runtime-independent, and two runs of identical code on the same machine differed by 12 points on
    total wall time. The migration is verified not to have changed query behaviour; it is not verified
    to be faster.

### Added

- **Access tracking off the recall path, safely (`MemoryOptions.UseAccessTrackingQueue`).** Off by
  default. Access stamps feed decay and retention; nothing in a returned context depends on them, so a
  caller blocked on the write is blocked on nothing — at shipped defaults that was up to 25 write
  transactions before the model was even invoked.

  `DeferAccessTracking` already made the write fire-and-forget, and **its own documentation admits the
  flaw**: the write starts inside the request scope, so a host that disposes that scope on response
  completion can dispose the repository under an in-flight write, surfacing as an
  `ObjectDisposedException` in a log nobody reads while access tracking silently stops. This is the same
  optimisation done safely — a **singleton** channel owned by the root container, drained by one
  long-running consumer that takes a fresh scope per batch, so the write outlives the request by
  construction. It supersedes `DeferAccessTracking` where both are set.

  Bounded and drop-on-full: an unbounded queue turns a slow database into unbounded memory, and a
  blocking one puts the latency straight back. Dropping is right for this payload specifically — a lost
  stamp ages one memory's retention marginally against a 30-day half-life — and drops are **counted and
  logged**. It drains on dispose, which is what makes "audit rows equal at end of run" checkable.

  Two defects were found in the first draft by its own tests and are worth recording, because both
  would have shipped looking correct:

  - Under `BoundedChannelFullMode.DropWrite`, `TryWrite` returns **true** and discards the item, so the
    drop counter keyed on its return value counted zero forever while the queue silently threw work
    away — precisely the "quietly discarding its input" failure the class comment warns against. Now
    counted through the channel's `itemDropped` callback.
  - A singleton implementing only `IAsyncDisposable` makes `ServiceProvider.Dispose()` *throw*, breaking
    every host that disposes its container synchronously. It now implements both.

- **Self-consistency voting and quote-forcing in the evaluation harness** (`--answer-votes`,
  `--quote-forcing`). Defaults are one unvoted, unforced answer call — byte-identical to every archived
  run. The pre-registered primary claim is that the **band narrows** across repeat runs, not that point
  accuracy rises: with a measured 14-point spread between two identical accepted runs, a point
  comparison on n=50 is noise wearing a decimal.

  Votes get distinct seeds derived from `--answer-seed`, so a run stays reproducible from one recorded
  number. Clustering is deliberately conservative — case, whitespace, trailing punctuation, nothing more
  — because stripping articles or stemming would merge answers a judge scores differently, turning a
  real disagreement into an invented consensus. A three-way split is *reported* rather than resolved,
  since spending an LLM tiebreak costs money and must not be decided implicitly inside an aggregation
  helper.

  Quote-forcing asks for `EVIDENCE: "<verbatim quote>"` (or `EVIDENCE: NONE FOUND`) before the answer,
  and an unformatted response keeps its answer with the miss recorded — discarding it would convert a
  formatting failure into a scored memory failure. The two compose: votes cluster on the *answer*, not
  the two-line envelope, or agreeing answers citing different quotes would count as disagreement.

  **The void witness here is a live outcome, not a formality.** Proposal F assumed the provider's forced
  temperature 1.0 is the sampler; 30.1 then measured that seeding *halves* answer variance on this
  deployment. If votes are byte-identical on >80% of questions, the sampler is not sampling — that is a
  measured provider property, and the pre-registered response is to record it and stop.

- **Legible forgetting — a stated absence (`RecallOptions.LegibleForgetting`).** Off by default.
  Forgetting already worked and was **invisible**: decay pruned, recall returned less, and the agent
  answered as though it had never known — indistinguishable, to the person asking, from never having
  been told. A memory system whose gaps all look like the same gap cannot be corrected by its user,
  because they do not know there is anything to re-supply.

  On a recall whose fact section comes back **empty from a search that actually ran**, one extra
  vector probe asks what the system used to know about this and has let go. What surfaces is a
  `ForgottenTopicSummary` — topic, count, dates — and never the forgotten content, because rendering
  that would undo the forgetting outright: the decayed values would be back in the prompt, occupying
  budget, being answered from.

  **The partition is `invalidated_reason`, a new property the prune stamps.** `invalidated_at` alone
  cannot tell a fact that *decayed* from one that was *contradicted*, and reporting the second as
  forgotten is wrong in the most damaging direction — the system did not forget it, it **replaced** it,
  and the replacement is live and should be answering the question. Supersession deliberately stamps no
  reason; the null is the partition. Facts invalidated before this shipped have an unknowable reason
  and are simply never reported — a disclosed start-at-deployment limit rather than a backfilled guess.

  **Zero parity cost, zero new schema, zero migration.** The probe reuses `fact_embedding_idx`, which
  already contains these nodes: soft-invalidation keeps the embedding, and every live query filters
  them out afterwards. This inverts that filter.

  Three gates, each load-bearing: the flag; an existing query embedding, so a turn narrowed to skip
  embedding does not have one reintroduced by a diagnostic; and **thinness** — a recall that answered
  the question has nothing to apologise for, and a section that was never searched has not established
  an absence. It applies the **same** similarity floor a live search would: a tombstone clearing a
  looser bar is a confident claim about having forgotten something on an unrelated topic, which invites
  the user to re-supply information they never gave. No escalation ladder either: if the global top-K
  starves, the tombstone silently does not render, which is the correct failure direction for a surface
  whose entire job is honesty about absence.

  Precedence is resolved once, in the assembler: a tombstone suppresses the projection layer's
  no-direct-match line for the same section, since the two make overlapping claims and rendering both
  would say it twice and then disagree about how much is known.

  Like firing, it is deliberately absent from the as-of recall path, and the reason is recorded in
  `AsOfRecallDivergenceTests`: a tombstone is a statement about the **present** state of memory, and at
  the as-of instant those facts may still have been live.

- **Prospective firing — memory that volunteers (`RecallOptions.ProspectiveFiring`).** Off by default.
  Every other retrieval channel is *reactive*: it answers the question in front of it. A reminder is
  off-topic by definition — nobody asks "is there anything I should know?" — so a similarity-scored
  channel can never surface one. Firing selects by **time alone**: no query embedding, no similarity
  floor, and that absence is the specification rather than an optimisation.

  Two sections, deliberately not merged: `DueFacts` (validity just opened) and `ExpiringFacts`
  (validity closes within `ExpiringWindow`). They are different claims, and a reader who has to infer
  which from the dates is a reader who skips the block. Both render **before** everything the query
  asked for, on both surfaces — the point of volunteering is prominence, and a reminder placed after
  the relevance-ranked answer to a different question has been delivered without being received.

  **Gated twice.** The flag, and `ValidTime == Current`: firing reads a fact's valid-time window, and a
  recall that is ignoring valid time has no window to read — surfacing facts by a clock the rest of
  that recall deliberately ignores would make the two halves disagree with no way for the reader to
  tell. Its own budget (`MaxDueItems`, default 5) rather than competing with `MaxFacts`, because a
  reminder that loses a budget contest to a relevance-ranked fact has already failed at the one thing
  it exists to do. A fact that is both relevant and due renders **only** as due.

  **Zero parity cost and zero new schema**: it reads `valid_from`/`valid_until`, which already exist,
  and is served by the range indexes the `delta-recall` extension creates over the same clocks. Without
  that extension the query is still correct, just planned as an owner seek plus a filter — a disclosed
  cost, not a hidden one.

  The counter this feature would be withdrawn over is **premature surfacing**: a not-yet-valid fact in
  assembled context is a confident statement about a world that does not exist yet. It has a dedicated
  live-graph test, verified to be the only failure when the upper window bound is removed.

  Firing changes *when* a fact surfaces, never its trust: due facts go through the same delimiter and
  the same per-item admission check as every other recalled category.

  The as-of recall path deliberately does **not** fire, and that decision is now recorded in
  `AsOfRecallDivergenceTests` — the guard caught the omission before it could become a discovery. An
  as-of recall reconstructs what was known at a past instant; splicing present-tense urgency into a
  historical reconstruction would be actively misleading about which world the answer describes.

- **Arithmetic memory — the session accountant (`ExtractionOptions.DerivedMemory`).** Off by default.
  16% of LongMemEval questions have a **derived** answer: a count, a difference, a latest-of-chain, a
  duration, a list. The store holds `800` and `50`; the answer is `750`, and nothing ever wrote it
  down. Every retrieval-side idea in this project died against a saturated coverage ceiling; what
  remains alive is the class of answers retrieval structurally *cannot* produce, because they are
  properties of a **set** and retrieval returns a sample of it.

  A deterministic post-persistence pass materialises aggregates for the `(subject, predicate, owner)`
  groups each extraction batch touched. **LLM-free by design**: answer-time decomposition died 0/29 on
  perfect context and the answer model is the noisiest component in the stack, so arithmetic moves from
  a stochastic reader to a deterministic writer. Six operators — Count, Delta, Latest, SetEnumeration
  on by default; **Sum and Duration deliberately off**, the first because summing non-additive
  quantities is arithmetically perfect and semantically nonsense (so it takes an explicit predicate
  allowlist), the second because the current corpus stamps `UnixEpoch + counter` and durations computed
  there are fiction with a plausible shape.

  Every operator **refuses** rather than guesses: a group containing one unparsable object loses its
  numeric operators entirely, because the change between two values that happened to be readable is not
  the change over the chain. Nothing aggregates a single fact. The number parser — the only
  hallucination surface in the feature — strips a currency symbol and thousands separators and then
  defers to `decimal.TryParse`; it does not attempt "twice a week", "a couple" or "about 800".

  Each aggregate renders its arithmetic inline — `17 — derived: 12 (a1) + 5 (b2)` — so the model can
  **check** it. A derived number presented bare is a claim; presented with its inputs it is an argument.

  **The staleness cascade is the safety property of the whole feature, and it is same-statement.** A
  derived `750` whose input `800` was superseded is a manufactured confident-wrong answer — stored,
  embedded, recallable, wearing provenance that makes it look verified. `Supersede` and `Invalidate`
  now invalidate dependent aggregates in the same Cypher statement that retracts the input, and the
  cascade is **unconditional**: switching the accountant off must not freeze every aggregate it ever
  wrote into permanent truth.

  Ships as the `arithmetic` schema extension — one `DERIVED_FROM` relationship type and five documented
  properties on `:Fact`, **zero labels**. See [`docs/extensions/arithmetic.md`](docs/extensions/arithmetic.md)
  for why the edge earns its allowlist entry over the two parity-free alternatives.

  The marker property is `fact_kind`, **not** `kind`. Upstream already has a `kind` property meaning
  "audit-node discriminator", and overloading a name whose meaning another implementation owns is the
  changed-semantics hazard a parity check cannot catch — it compares names, not meanings. The
  `procedural` extension chose `trace_kind` over `kind` for exactly this reason; this one used `kind`
  anyway on its first draft, and the parity verifier rejected it as *"upstream caught up to .NET
  superset"*.

  Two binding guards from the TCK audit, both enforced structurally:

  - **G1 — the cascade is cardinality-safe.** `OPTIONAL MATCH` plus `WITH DISTINCT` on both sides, so a
    fact with N dependants does not multiply the row its caller counts, and a store with no derived
    facts behaves exactly as before.
  - **G2 — the fact upsert cannot merge into a derived node.** Enforced by *omission*: a derived fact
    carries no merge-key quadruple at all, so MERGE and `FindByTriple` cannot reach it. A user restating
    a number would otherwise land on an aggregate, overwriting its value while leaving its
    `DERIVED_FROM` edges and derivation string intact.

  Also in this change:

  - `--extraction-compare --vocabulary-ab` measures the predicate-vocabulary prerequisite this feature
    hard-depends on (aggregation needs two facts to agree they are instances of the same predicate;
    421 distinct predicates over ~700 facts means they never do). It runs both arms **in one process
    over byte-identical input** — the two-cold-build A/B the plan originally scheduled is not
    achievable, because the flag changes the extraction prompt and two builds of one *unchanged*
    configuration already disagree on ~86% of triples.
  - `MethodBuiltQueryStructureTests` matched labels by scanning for every `:Name` and excusing
    relationship types from a hand-written list containing exactly one entry. It now matches node
    labels and relationship types in their own syntactic positions, and checks both.

- **Delta recall — "what changed since I last looked?" (`IMemoryRecall.RecallChangedSinceAsync`).**
  Off by default at the adapter (`AgentFrameworkOptions.InjectDeltaOnSessionResume`). An agent resuming
  work re-receives everything it already processed; full recall re-assembles the same facts at every
  session start, and there was no way to ask for the difference.

  Every ingredient already existed and was already enforced on the live write path — `created_at`
  stamped on create only, `invalidated_at` stamped idempotently, `SUPERSEDED_BY` edges,
  `valid_from`/`valid_until`. Nothing read them as a diff. Eight buckets (new / superseded-as-pairs /
  invalidated / expired-validity / newly-due / new preferences / superseded preferences / new entities)
  are **disjoint by construction**: the window is half-open, `(since, until]`, everywhere without
  exception, and the upper bound is read from the clock **once** and handed back as the next
  checkpoint. That is what makes consecutive deltas partition time exactly, and it is also what makes
  the feature verifiable without a judge or a benchmark.

  The subtlest case has a test named after it. Supersession stamps **both** clocks, so a superseded
  fact would appear as a pair *and* as an expiry — two entries for one change — without the
  transaction-clock gate on the expiry query. Removing that gate was verified to fail exactly one test
  and no others.

  Ships as the `delta-recall` schema extension: **seven RANGE indexes, no labels, no properties, empty
  parity delta** — the clocks were already there, and the extension only makes them seekable. TCK
  Gold-safe with the extension on for two independent reasons: an index changes plans and never
  results, and the new members are called by no bridge endpoint. See
  [`docs/extensions/delta-recall.md`](docs/extensions/delta-recall.md).

  The checkpoint is a **caller-held token**, not a stored node — it rides the MAF session's state bag,
  so no schema pays for it. Advancing it is an *acknowledgement*, not a read receipt: a turn that threw
  advances nothing and its delta is replayed, because replaying a change set costs tokens while losing
  one loses knowledge.

  Two things found while building it, both fixed here:

  - `MemoryService` now resolves the delta's owner scope through `IMemoryIsolationPolicy`, as every
    other read does. A delta reads the repositories directly — the assembler is not in that path — so
    passing a caller's scope straight through would have handed a caller who supplied only a `UserId`
    an unfiltered, cross-owner answer.
  - The extension **documentation drift guard** was enumerating its subjects from a hand-written list
    and had therefore silently stopped covering each new extension as it was added; it now reads
    `SchemaExtensionRegistry.CreateShipped()`.

- **The working-memory tier — a compiled per-owner profile block (`MemoryOptions.WorkingMemory`).**
  Off by default. Everything else the system retrieves is probabilistic (query embedding → global
  vector top-K → owner post-filter → threshold); this is a **point-read by owner**, so it cannot be
  starved. Starvation is measured, not theoretical: an owner's own facts inside the global top-60
  averaged **7, minimum 1**, and one real question retrieved **zero** facts from a graph holding 504 of
  its own — all live, all above the floor.

  Ships as the `working-memory` schema extension, and it is the **first parity delta that removes an
  upstream-only label**: `:User` leaves `UpstreamOnlyLabels` and `NetOnlyLabels` stays empty, so
  adopting it *narrows* divergence. It is keyed by upstream's own unique property `identifier` under
  upstream's own constraint name `user_identifier` — a correction to the design, which had proposed a
  new `user_owner_unique` constraint on `owner_id`; adopting a label while keying it differently would
  make the adoption nominal, the same spelling carrying a different meaning, which is exactly what the
  parity verifier cannot catch. See [`docs/extensions/working-memory.md`](docs/extensions/working-memory.md).

  **Staleness is the kill rule.** Structured recall scores 8/9 on knowledge-update — the weakest
  measured non-episodic type — so a block asserting the *old* value of an updated fact would
  manufacture failures in exactly that type. Hence: full eager rebuild with no partial invalidation,
  awaited inline so the contract is "after the write returns, the block is current", and the block is
  **cleared** rather than left stale if a rebuild fails. A live canary asserts that superseding through
  the production path leaves the new value and not the old.

  Rendering (`ContextFormatOptions.IncludeWorkingMemory`, also off by default) goes through the same
  per-item admission and delimiting as facts — the block is compiled from extraction output, so it
  earns no trust bypass.

- **A separate similarity floor for reasoning traces (`RecallOptions.MinTraceSimilarityScore`).**
  Null by default, which resolves to `MinSimilarityScore` — today's behaviour exactly.

  **This is a safety property, not a tuning knob.** At the shared 0.7 default, procedure retrieval
  *never abstains*: a sweep found every threshold from 0.00 to 0.86 behaves identically — a measured
  dead zone — so the one setting that looks like it controls procedure precision controlled nothing
  across the whole range anyone would plausibly set. The measured knee is **0.92** (0.90 is the free
  variant, at which no correct answer was lost). An agent handed a confident wrong procedure
  *executes* it, where an agent handed nothing investigates — so recalling no procedure is a strictly
  better failure than recalling the wrong one, and at the shared default only the worse outcome was
  reachable.

  Honoured on **both** recall paths, asserted at the query rather than at the option, and raising it
  leaves the other categories on the shared floor.

  A promoted procedure now also renders its length (`(16 steps)`) when match-quality projection is on:
  replaying the archive task promoted a 16-call exploration, dead ends included, and rendered as a bare
  outcome that is indistinguishable from a tight five-step recipe.

- **The projection layer — render what the store already knows (`RecallOptions.Projection`,
  `MemoryOptions.Projection`).** Retrieval computes a similarity score for every item and every
  renderer discarded it, so a 0.72 near-miss reached the model looking exactly like a 0.99 match; the
  graph holds `SUPERSEDED_BY` edges, conflicting facts and real source dates that never reached a
  prompt; and triples drop the tense, participants and ordinals their source sentences still carry.
  Five independent opt-in features now surface each of those:

  | Flag | What it renders |
  |---|---|
  | `AnnotateMatchQuality` | `[closest match, 0.72]` per item, and one `No stored item directly matches…` line when a section's *best* score is weak |
  | `ResolveSupersessions` | `(since 2023-05-12; previously Globex)` from supersession edges live recall filters out |
  | `RenderConflicts` | `CONFLICTING MEMORY — …` when two live recalled facts disagree |
  | `AttachSourceQuotes` | `— said: "…"`, the shortest source sentence containing the fact's object |
  | `GroundDates` / `ChronologicalOrdering` | the real date an item was stated, and optional within-section ordering |

  **Every flag is off by default and off is byte-identical**, asserted by SHA256 fingerprints over all
  three render surfaces — the Core Markdown formatter, the Agent Framework `ChatMessage` mapper, and
  the benchmark answer prompt — captured before any of this code existed and never regenerated.

  One pipeline, three surfaces. Projection runs once inside the context assembler (after budgeting, so
  its reads are paid only for items that reached the prompt) and produces a surface-neutral
  `MemoryContext.Projection`; all three renderers consume it through one shared helper, so a rendering
  decision is made once and cannot drift the way a procedure-trust clause once did — fixed in the
  benchmark harness while the product shipped the contradiction.

  Costs are bounded by construction: exactly one extra read per recall per read-feature (batched,
  id-anchored, and enforced by test), a quote-length cap, a quotes-per-recall cap, and a supersession
  chain cap. **Parity impact: zero** — no new labels, relationship types, properties, indexes or
  migrations.

  New repository members are default interface methods, so no existing implementation breaks:
  `IFactRepository.GetSupersessionPredecessorsAsync` and `IMessageRepository.GetByIdsAsync`.

- **Schema extensions — optional, additive-only schema modules (`Neo4jOptions.Extensions`).** A named,
  versioned module owns its declarations, its own migration namespace, its parity divergence, and its
  entry in the ownership report. **The default is the empty set, which is the base schema,
  byte-identical** — nothing about an existing deployment changes until an id is added. An unknown id
  is rejected at startup listing the known ones, rather than ignored: a deployment that asked for an
  extension and silently ran without it is the failure the mechanism exists to prevent.

  Extension migrations live at `Schema/Migrations/ext/<id>/000N_name.cypher` and are recorded under the
  namespaced key `ext/<id>/000N_name`, with the owning id on the new `(:Migration).extension_id`
  property. The base sequence always runs first and is untouched. This exists because a linear sequence
  cannot host optional modules: two independently-written features each correctly claimed `0012` as
  "next free after 0011", and a database enabling one and later the other would have had two scripts
  fighting over one key in the unique-constrained migration bookkeeping — one silently skipped as
  "already applied", leaving an index missing with nothing to report it. A base version key never
  contains `/`, so the existing `migration_version` constraint already covers both namespaces.

  The first extension is `procedural`, a **retro-wrap**: its schema already shipped in base migration
  `0011_trace_kind`, so activating it applies nothing. It exists to give `trace_kind` and
  `trace_kind_idx` an *owner* — that property shipped with its entire rationale in a Cypher comment,
  and nothing in the parity policy, the CLI or the docs recorded which feature it belonged to.

  Verified at **178/178** on the upstream TCK with the system merged and everything off, and again at
  178/178 on the same build with the extension on. See [`docs/extensions/`](docs/extensions/README.md).

- **`agentmemory schema-check` now reports schema ownership.** Every non-base shape names its owning
  extension, and an orphan fails the check (exit 1) — a divergence no active extension declares, or an
  applied `ext/<id>/…` migration whose id this build does not have registered, which means the database
  carries schema from a module the binary cannot account for. This fails *even when every index is
  present*, which conformance alone reports as OK.

- **`agentmemory schema-parity [--extensions <id,…>]`** additionally verifies the effective policy the
  named extensions compose. Base is verified either way, so an extension cannot hide a base
  compatibility break behind the allowlist it supplied itself.

- **Recalled reasoning traces can carry their outcome (opt-in).**
  `ContextFormatOptions.IncludeTraceOutcomes`, default `false`. A recalled trace rendered its `Task`
  and dropped its `Outcome`, so on a repeated task the injected block told the agent it had done this
  before and nothing about *how* — the `Task` text is what the agent is already holding. Everything a
  promoted procedure (`TraceKind.Procedure`) knows lives in `Outcome`, which means procedural memory
  was retrievable, owner-scoped, prune-exempt and **mute** on the Agent Framework surface. Found while
  wiring PLAN 7.6's benefit measurement, where it was one of three shut gates that each produce an
  identical "no benefit" result.

  Off by default because an outcome is model-written text: enabling it changes both the prompt bytes
  and what a recalled block can influence. It is admitted and delimited like every other recalled item
  (#92 Phase 1/2) — quoted, not trusted. `IncludeReasoningTraces` still gates the block entirely.
  Renders as `"task: outcome"`; note that a procedure written with `->` arrives at the model as
  `-&gt;` because admitted blocks are HTML-escaped, so write chains in words.

- **Valid-time recall (opt-in).** `RecallOptions.ValidTime = ValidTimeMode.Current` filters facts on
  their real-world window (`valid_from`/`valid_until`) rather than only on the transaction clock.
  Default `Ignore`, which is byte-for-byte today's behaviour, and `MemoryProfile.Parity` resolves to
  `Ignore` — parity means parity. **TCK exposure is zero**: the bridge exposes neither `/search_facts`
  nor `/get_facts_about`, so no conformance surface can observe this.

  Two things write validity bounds, and only two: temporal extraction, when
  `TemporalValidityMode.Extract` asks the model for a window, and **supersession**, which stamps
  `valid_until` as it closes a fact. The second is worth knowing about because it changes nothing
  here — supersession also stamps `invalidated_at`, and the transaction-clock filter already removes
  the fact from live recall whatever this option says. **So the gate is redundant for superseded
  facts and load-bearing only for windows the conversation actually stated.** Reaching for it to hide
  superseded data solves a problem that is already solved.

- **Reasoning traces carry a trust level.** `ReasoningMemoryOptions.DefaultTraceTrustLevel`, default
  `ModelGenerated` — a trace is the agent's own record of what it did. Traces were the one recall
  category with no trust signal: caller-supplied `trust_level` is stripped (a caller must never
  self-assign a level that bypasses admission checks) and nothing then stamped one, so every trace
  read back as `Untrusted` — indistinguishable from "no signal recorded". Safe at shipped defaults:
  `MinimumTrustForAdmissionBypass` is `ApplicationTrusted`, which `ModelGenerated` does not reach.

- **Owner-starvation rescue for short results (opt-in).** `MemoryOptions.RescueShortOwnerResults`.
  Neo4j's vector index is global, so an owner filter is a post-filter on a top-K drawn from every
  tenant — measured, a mean of **7 of 60** candidates reached the querying owner. Previously only a
  *totally empty* result triggered a rescue, on the argument that a short result still answers the
  question. It does for a small tenant and does not for a crowded one: one measured question returned
  **2 facts from a 710-fact graph** with the answer present, and was answered wrongly.

  The rescue is the owner-bounded **scan**, not a wider index query — widening is another draw on the
  same global index, and a tenant losing to 50 neighbours at top-60 usually loses again at top-480.
  The scan's cost scales with one owner's rows, so the small tenant the original argument protected
  pays *less* for it than for a wider index query. Off by default, and it takes whichever result is
  larger, so a genuinely sparse owner never loses indexed rows.

### Changed

- **A greeting no longer costs a full recall.** Measured on the hermetic `PERF-R-01` scenario — a
  greeting-only turn at shipped defaults — recall issued **13 Cypher queries and 12 read transactions,
  plus an embedding round trip, to retrieve 11 items**. Ten of those were recent messages, which need
  no vector at all. The 1.4.0/1.4.1 owner-starvation rescue made it worse rather than better: with no
  entities, facts or traces to find, each of those three searches returns empty, escalates to a widened
  index query, then falls back to an owner-bounded scan — **three queries each, all guaranteed to find
  nothing, because there is nothing to find.**

  The default `IAutomaticRecallPolicy` is now `TrivialTurnRecallPolicy`. On a turn that is nothing but
  a greeting or acknowledgement it recalls **recent messages only**; on every other turn it is
  byte-identical to the previous default.

  It **narrows rather than skips** deliberately: dropping recall entirely would also drop recent
  messages, and *"ok, go ahead"* is exactly the turn where an agent most needs the conversation so far
  to know what it is agreeing to.

  **What changes for you:** on a greeting-only turn you previously received whatever
  entities/facts/preferences/traces matched; you now receive recent messages only. To restore the
  previous behaviour, register the old policy explicitly:

  ```csharp
  services.AddScoped<IAutomaticRecallPolicy, ConfiguredAutomaticRecallPolicy>();
  ```

- **An empty recall section can now say why it is empty.** `MemoryContextSection<T>.Diagnostics`
  (null unless `RecallOptions.IncludeDiagnostics` is set) records whether the section was actually
  searched, the limit it asked for, how many items came back, the top and lowest scores, and the
  similarity floor in force.

  Three causes needed opposite responses and looked identical from outside: the section was never
  searched, the store genuinely holds nothing, or candidates existed and were filtered away — by the
  floor, or by an owner post-filter applied after the vector index picked a global top-K. `Searched`
  separates the first; `SearchedAndShort` exposes the third, which is otherwise invisible because the
  starvation escalation fires only on a *total* zero.

  An unscoreable section reports `null` scores rather than zero — zero is a real score.

### Fixed

- **Procedural memory: a reasoning trace can be promoted to a reusable procedure.** `TraceKind`
  (`Episode` by default) marks a trace as a procedure; `trace_kind_idx` makes it seekable; and
  task-similarity search takes an opt-in `proceduresOnly` filter, **null by default** so existing
  Cypher is byte-identical.

  A trace and a procedure are the same record read two ways: an episode says what happened *once*,
  a procedure says what to do *next time* — they differ by retrieval key.

  **The load-bearing part is the retention exemption.** `PruneSessionTraces` orders by `started_at`
  with age as its *only* criterion and fires on every trace creation once `MaxTracesPerSession` is
  set — so without it a promoted procedure is deleted by recency and the capability does not exist.
  The exemption is NULL-safe in both directions: a trace written before `trace_kind` existed is still
  prunable (or a retention cap silently stops capping) and still visible to an episode filter.

  New migration `0011_trace_kind.cypher` brings existing databases to parity.

- **Live recall can now honour a fact's valid-time window** — `RecallOptions.ValidTime`
  (`Ignore` by default, so nothing changes unless you ask).

  `valid_from`/`valid_until` persist, are writable through the public API, and the point-in-time path
  already filtered on them. **Live recall did not.** A fact valid from six months hence was returned
  *today*, and a fact whose `valid_until` had passed was returned **forever**. The gap was harmless
  until 1.4.0 shipped `TemporalValidityMode.Extract` — the writer it had been waiting for.

  Gated on **both** live fact paths: the indexed vector query and 1.4.1's owner-scoped fallback.
  Gating only the first would have left valid time bypassed for exactly the starved multi-tenant
  owners that fallback exists to rescue.

  Honouring it also delivers the first two mechanisms of prospective memory — *expression* and
  *gating* — i.e. due-on-next-interaction semantics. Acting at a time with no query is a scheduler,
  a different risk class, and deliberately not in scope.

- **Recall misses are now observable.** `memory.recall.section.empty` and
  `memory.recall.section.short`, tagged by category. A `:MemoryReadAudit` row is created *inside*
  `MATCH (n {id: $id})`, so a row existed only for a **hit** — there was no record anywhere that an
  owner asked and memory had nothing. `…section.short` exposes the owner-starvation shape, which the
  escalation path cannot see because it fires only on a *total* zero.

  Counters rather than stored nodes: a node per miss grows without bound on exactly the workload that
  produces the most misses. Requires `RecallOptions.IncludeDiagnostics`; without it nothing is emitted
  rather than a guess, because "empty" and "never searched" are different questions.

- **A tenant identifier no longer reaches telemetry by default.** `InstrumentedMemoryService` emitted
  `memory.user_id` unconditionally — while every owner-scoped vector search in the codebase already
  tags a **boolean** (`memory.vector.owner_scoped`) rather than the value. A trace backend is usually
  less access-controlled than the database the value came from, retained differently, and often
  exported to a third party.

  Spans now carry `memory.owner_scoped` (bool), so the operational question — *was this scoped?* — is
  still answerable. Hosts that correlate traces by user opt back in:

  ```csharp
  services.AddAgentMemoryObservability(o => o.IncludeOwnerIdInTelemetry = true);
  ```

  The recall span also gains the owner dimension, which it never had.

- **`memory_start_trace` now accepts a `userId` and scopes the trace to it.** It passed no owner at
  all, so an MCP-started trace was written to the shared/global bucket — while trace *recall* goes
  through the ambient owner context. A trace written by one tenant could therefore be invisible to
  that same tenant and visible to every other one. Additive parameter; omitting it behaves as before.

- **A reasoning trace with no recorded outcome is no longer shown to the model as a failure.**
  `ReasoningTrace.Success` is `bool?` and null means *unrecorded* — and null was the common case,
  because `AgentTraceRecorder` had no success parameter at all until recently. `find_similar_tasks`
  rendered `Success == true ? "✓" : "✗"`, so every MAF-recorded trace appeared as a **failed**
  precedent. Now renders three states. A wrong precedent is acted on; an absent one is investigated.

- **The query embedding is no longer generated when nothing will read it.** Every vector search is
  gated on its own `MaxX > 0`; the embedding was not, so a policy that narrowed a turn still paid for a
  provider round trip whose result nothing consumed. Remote-shaped that is the single largest stage of a
  recall (~120 ms), which meant category narrowing **relocated** the cost rather than removing it.
  Gated in `MemoryContextAssembler` (live *and* point-in-time paths, so the Semantic Kernel adapter, the
  CLI and the facade all benefit) and in `Neo4jMemoryContextProvider`, which embeds before handing the
  request over. **Byte-identical at every shipped default**, since no default excludes all five vector
  categories.

## [1.4.1] - 2026-08-11

### Fixed

- **The 1.4.0 starvation fix had a ceiling, and a multi-tenant deployment would have hit it.** 1.4.0
  gave owner-scoped entity, preference and reasoning-trace searches a retry at a wider top-K when the
  first pass returned nothing. That retry is bounded: it multiplies the width by 8 and caps at 2,000
  candidates. **Once more than ~2,000 rows belonging to other owners outrank yours, no amount of
  widening reaches them**, and the search returns nothing again.

  Measured on a 50-owner index, an owner holding 4 facts and asking for 10:

  | competing rows | 1.4.0 | 1.4.1 |
  |---|---|---|
  | 500 | 4 of 4 | 4 of 4 |
  | 3,000 | 4 of 4 | 4 of 4 |
  | **4,000** | **0 of 4** | **4 of 4** |
  | 8,000 | 0 of 4 | 4 of 4 |

  Fixed by adding a final owner-scoped similarity scan, reached **only** when the indexed search and
  its widened retry have both returned nothing. It scores your own rows with
  `vector.similarity.cosine` — a scan, deliberately, but one **bounded by a single owner's data rather
  than by the corpus**, in the case whose alternative is returning nothing at all. Raising the cap
  instead would have moved the ceiling without removing it, and made every rescued query read more of
  other tenants' data.

  Applies to facts, entities, preferences and reasoning traces. The `as-of` variants are unchanged.
  A reasoning-trace search carries its `successFilter` into the fallback, so a filtered search that
  genuinely matches nothing still returns nothing rather than being rescued into a wrong answer.

## [1.4.0] - 2026-08-11

### Added

- **Episodic memory capture, off by default (`AssistantContentMode`).** Extraction has always modelled
  the user and discarded what the assistant said, so a question like "what did you recommend?" had
  nothing to match: the predicate was absent from the graph entirely. `ExtractionOptions.AssistantContent`
  now selects `Ignore` (default, byte-for-byte the previous behaviour), `Utterance` (records the
  assistant's conversational acts — `assistant | recommended | X` — as *what was said*, never asserted
  as true), or `Fact` (treats the assistant's statements as ordinary world facts).

  **Measured before being recommended, and it is not free.** On a 50-question corpus `Utterance` added
  3,048 relations and raised total facts 42%; at retrieval it consumed **32.3% of the structured
  budget across 33 of 50 questions** and **+23.1% answer-prompt tokens**, because the retrieval budget
  is counted in items and an utterance is a wordier fact than a preference. Accuracy did not move.
  LongMemEval asks what the *user* said and did, so it can only ever charge for episodic recall and
  never reward it — which is why the default stays `Ignore` and this is offered as a toggle rather
  than an upgrade.

- **Vector-recall yield telemetry on all eight owner-scoped vector searches.** Fact, entity (live,
  similar-by-embedding, as-of), preference and reasoning-trace searches now emit `owner_scoped`,
  `limit`, `requested_topk`, `effective_topk`, `escalated` and `returned` on the success path, guarded
  so nothing is allocated when no listener is attached. Owner-scoped vector search post-filters a
  *global* top-K, so the querying owner receives only what survives the filter; previously only the
  live fact path reported that. The telemetry was added first as observability only; the behaviour
  change it revealed is in **Fixed**, below, and was made after the measurement rather than alongside
  the instrument.

- **Prospective memory capture, off by default (`TemporalValidityMode`).** `Fact` nodes have always
  carried `valid_from` / `valid_until`, `ExtractedFact` has always exposed them, and the bitemporal
  recall path has always read them — but **no extractor ever populated them and no prompt ever
  mentioned validity**, so the columns were empty on every fact ever stored. Setting
  `LlmExtractionOptions.TemporalValidity` to `Extract` asks the model to record how long a fact holds
  where the conversation states or implies it.

  **Off by default, and the off state is byte-identical**: `Ignore` appends nothing to any prompt.
  **The instruction deliberately tells the model to omit validity rather than guess it** — live recall
  filters on these columns, so a fabricated `valid_until` does not add noise, it removes a memory from
  every future answer. All three extraction paths honour the setting.

### Changed

- **Facts are now identified by canonical keys.** `Fact` nodes carry `subject_key`, `predicate_key`,
  `object_key` and `owner_key`, and upserts MERGE on those rather than on the raw triple. This is what
  makes one relation reachable under all of its stored phrasings.

  **Upgrading an existing database:** call `ISchemaBootstrapper.BootstrapAsync()` before writing, as
  the getting-started guide and every sample already do. It backfills the keys onto existing facts
  idempotently. **If you skip it, an upsert of a fact that already exists will not match it and will
  create a duplicate** — the pre-1.4 rows have no keys to match on. `agentmemory schema-check` now
  reports this state explicitly so it is visible before it causes damage.

- `INeo4jTransactionRunner` implementations that do not also implement `INeo4jAtomicTransactionRunner`
  no longer throw at construction. Persistence degrades to pass-through and reports
  `SupportsAtomicRollback = false` instead of refusing to start.

### Fixed

- **An owner-scoped entity, preference or reasoning-trace search could return NOTHING for an owner
  whose data was present.** These searches ask the vector index for a *global* top-K and then filter to
  the querying owner, so once enough more-similar rows belonging to other owners exist, none of the
  owner's rows survive the filter. The fact path already retried an empty scoped result at a wider
  top-K; the other three did not.

  Measured on a 50-owner index with 500 more-similar foreign rows: the entity search returned **0 of
  the owner's 4 entities** while the fact search returned **4 of 4** on identical data. With the retry
  added, every path returns 4 of 4. Preference and reasoning-trace searches shared the same shape and
  received the same fix.

  The `as-of` variants still issue exactly one query and are unchanged. Their yield telemetry now
  reports the escalation honestly — `escalated` was previously a hardcoded `false` on these paths,
  which was accurate before this fix and would have been a fabricated constant after it.

- **`FindByTriple` asked a different question than the write path answered.** It matched
  `toLower(f.subject)` on all three properties while upserts MERGE on the canonical
  `{subject_key, predicate_key, object_key, owner_key}`. Those are not the same predicate:
  `MemoryTripleCanonicalizer` also collapses whitespace runs and disagrees with Cypher's `toLower` on
  U+0130, so a lookup could find a **different fact than a MERGE would collapse onto**. Now matched on
  the canonical keys. The correctness fix and the performance fix are the same change — measured on
  5.26 with 20,000 facts, the old form planned a `NodeByLabelScan` and the new one plans a
  `NodeIndexSeek` returning one row.

- **Six indexes added, four of them because a composite does not serve a prefix.** `fact_merge_key_idx`,
  `fact_owner_key_idx`, `fact_predicate_key_idx`, `message_session_idx`,
  `message_session_timestamp_idx` and `memory_read_audit_memory_id_idx`. Measured on Neo4j 5.26:
  filtering **all four** columns of a composite plans a seek, while filtering **three of the four
  contiguous** columns plans a full scan, exactly as filtering one does. That is why `owner_key` and
  `predicate_key` exist as single-column indexes despite already appearing inside the composite —
  without them, duplicate detection scans every fact.

- **Unified extraction now honours `EntityTypes`, and refuses the options it cannot honour.**
  `LlmUnifiedMemoryExtractor` read only `UseUnifiedExtraction` and `AssistantContent`, with its entity
  types hardcoded, so enabling it silently dropped a configured `EntityTypes`. It now builds the type
  list from options (byte-identical output at defaults), and enabling it together with any of the four
  per-kind prompt overrides now **fails at startup naming the property**, because one unified prompt
  cannot express four per-kind prompts and ignoring them silently is the worse outcome.

## [1.3.0] - 2026-07-19

### Added

- **Structured ingestion outcomes for partial extraction/persistence failures (#101).** `ExtractionResult`
  gains `Status` (`IngestionStatus`: `Succeeded` / `PartiallySucceeded` / `Failed`) and `Outcomes`
  (`IReadOnlyList<IngestionItemOutcome>`), so a caller can finally distinguish "everything persisted" from
  "3 facts succeeded, 1 entity failed, 2 provenance edges didn't." Best-effort ingestion (continue past
  per-item failures) remains the default via the new `ExtractionOptions.FailureMode` (`IngestionFailureMode.BestEffort`);
  set it to `FailFast` to instead throw `MemoryIngestionException` (carrying every outcome completed
  before the failure) at the first non-recoverable item. Covers extractor failures, entity
  validation/resolution failures, persistence failures, and provenance failures — the last two now
  distinctly staged, since a node can persist successfully while its `EXTRACTED_FROM` edge fails.
  Routine confidence-threshold filtering is deliberately not recorded as an outcome. New
  `memory.ingestion.operations`/`memory.ingestion.items.succeeded`/`memory.ingestion.items.failed`
  metrics (tagged by status/failure-mode/item-kind/stage only — never owner IDs or memory content).
  Fully additive: existing `ExtractionResult` properties and default behavior are unchanged.

- **Pluggable, task-aware automatic recall policy for the Microsoft Agent Framework adapter (#88).**
  `Neo4jMemoryContextProvider` previously ran the same configured `RecallOptions` for every turn with user
  text. The new `IAutomaticRecallPolicy` (`AgentMemory.AgentFramework.Recall`) decides, before anything is
  queried, whether to recall at all, which memory categories to query, and which ranking intent to use.
  `ConfiguredAutomaticRecallPolicy` (the default, registered by `AddAgentMemoryFramework`) reproduces the
  prior behavior exactly. `HeuristicAutomaticRecallPolicy` is a lightweight, deterministic, model-call-free
  alternative — skips recall for a greeting/acknowledgement-only turn, uses `RankingIntent.Latest` for
  recency-oriented phrasing, `RankingIntent.Analog` plus reasoning traces for precedent-oriented phrasing,
  and includes reasoning traces for task/troubleshooting phrasing — opt in via
  `services.AddScoped<IAutomaticRecallPolicy, HeuristicAutomaticRecallPolicy>()`, or supply a fully custom
  policy the same way. It never excludes GraphRAG (no rule about it is defined, so a host's independently
  configured `EnableGraphRag`/`MaxGraphRagItems`/`BlendMode` is always preserved), and its greeting/
  acknowledgement detection is a linear-time tokenizer rather than a regex, to avoid catastrophic
  backtracking on adversarial input. Excluding a category now also skips its `MemoryContextAssembler`
  repository call entirely (both the live and bitemporal recall paths) instead of issuing a zero-result
  query; `AssembleContextAsync` additionally warns if `RetrievalBlendMode.GraphRagOnly` is requested and
  the effective `MaxGraphRagItems<=0`, since that combination would otherwise silently return a completely
  empty context every turn. Fully additive and behavior-preserving by default.

- **Memory-context admission policy: Phase 2 of trust boundaries and prompt-injection defenses (#92).**
  Building on Phase 1's delimiting (#108), `IMemoryContextAdmissionPolicy` (`AgentMemory.AgentFramework.Security`)
  evaluates each recalled-memory ITEM (not category block — see below) across entities, facts, preferences,
  reasoning traces, and GraphRAG, before it's added to the model context. `DefaultMemoryContextAdmissionPolicy`
  runs a lightweight, deterministic `InstructionLikeContentDetector` (a fixed alternation of unambiguous
  phrasings, non-capturing groups, no repeating-group nesting — avoiding the catastrophic-backtracking
  pitfall found in #88's heuristic policy). The new `ContextFormatOptions.SecurityMode` controls the
  outcome: `Permissive` (default) still includes flagged content — every admitted item is delimited/escaped
  regardless, and is now also logged at Debug level for observability — since detection is necessarily
  heuristic and a false positive must never silently discard genuine stored information; `Strict` excludes
  flagged items entirely, logging the category and reason at Warning (never the content). Evaluation is
  per-item rather than per-block specifically so one flagged fact/entity/preference/trace can't silently
  drop every other, unrelated item joined into the same rendered category. Fully additive; default
  behavior is unchanged. Issue #92 remains open — configurable message roles and observed/inferred/verified
  knowledge distinctions are future phases.

- **Trust-metadata foundation: Phase 3 of trust boundaries and prompt-injection defenses (#92).** New
  `MemoryTrustLevel` (`AgentMemory.Abstractions.Domain`: `Untrusted` < `UserProvided` < `ModelGenerated` <
  `ToolDerived` < `VerifiedExternal` < `ApplicationTrusted`) plus `MemoryTrustMetadataExtensions.GetTrustLevel()`/
  `WithTrustLevel(...)`, which read/write the level from/to the `Metadata` dictionary every `Entity`/`Fact`/
  `Preference`/`ReasoningTrace` already carries — no new schema property, no migration; `Metadata` already
  round-trips through Neo4j as a serialized JSON property, so trust level rides along for free.
  `ExtractionOptions.DefaultTrustLevel` (default `UserProvided`) is stamped on everything `PersistenceStage`
  persists, unless a specific call's new `ExtractionRequest.TrustLevel` overrides it — e.g. importing a
  curated/verified document as `ApplicationTrusted`/`VerifiedExternal` for that one call.
  `DefaultMemoryContextAdmissionPolicy` gains a bypass: an item at or above the new
  `ContextFormatOptions.MinimumTrustForAdmissionBypass` (default `ApplicationTrusted`, the highest level) skips
  instruction-like-content evaluation entirely — this is what "applications can explicitly mark controlled
  sources as trusted" means in practice. Fully additive and behavior-preserving by default: nothing bypasses
  unless a host both raises an item's trust level and explicitly reaches the configured threshold. **Known,
  disclosed limitation:** stamping is per extraction *request*, not per extracted *item* — today's extractors
  return items with no attribution to a specific source message, so distinguishing "the user said this" from
  "the assistant said that" within the same turn needs deeper extractor changes, out of scope here.
  `ReasoningTrace` is not stamped by this phase (recorded via a separate mechanism, `AgentTraceRecorder`) and
  defaults to `Untrusted`. Trust is monotonic for entities: re-resolving onto an already-persisted entity
  (auto-merge/SAME_AS) takes the higher of its existing trust level and the current call's, so an unrelated
  later low-trust mention can never silently erase a deliberate earlier elevation (facts/preferences don't
  have this protection yet — same known limitation as the per-item stamping gap above). **Security fix
  applied before merge:** `trust_level` lives in the same `Metadata` dictionary already writable through
  pre-existing paths (`memory_add_fact`'s `metadataJson`, `IReasoningMemoryService.StartTraceAsync`), so
  without a guard, any caller of those APIs could self-assign `ApplicationTrusted` and fully bypass the
  admission policy. New `MemoryTrustMetadataExtensions.WithoutCallerSuppliedTrustLevel()` strips any
  caller-supplied `trust_level` before combining with a framework-assigned value; both call sites now apply
  it. Issue #92 remains open — configurable message roles, observed/inferred/verified knowledge
  distinctions, and richer telemetry are future phases.

- **Configurable recall message role: Phase 4 of trust boundaries and prompt-injection defenses (#92).**
  Phases 1-3 addressed what the model is told about recalled memory (delimiting, admission, trust levels)
  but not how much authority it's given: `MafTypeMapper.ToContextMessages` always rendered every admitted
  block as `ChatRole.System`, regardless of trust level. New `RecalledMemoryMessageRole` enum
  (`System`/`User`) plus `ContextFormatOptions.DefaultMemoryRole` (default `System`) and
  `ContextFormatOptions.MinimumTrustForSystemRole` (default `Untrusted`, the lowest level, so every item
  meets it and rendering is unchanged unless a host raises the threshold). A recalled item at or above the
  threshold renders at `DefaultMemoryRole`; everything else renders as `ChatRole.User` instead. Granularity
  is per-item, not per-category-block: a single `ApplicationTrusted` entity/fact/preference/trace bundled
  alongside several lower-trust ones now renders in its own message at the higher-authority role, while the
  rest render in a separate message at the lower one — the same per-item split Phase 2's admission
  evaluation already established, for the same reason (one item's trust shouldn't determine an unrelated
  item's authority). GraphRAG has no per-item trust signal and is always evaluated at `Untrusted`, so it
  only moves off `DefaultMemoryRole` when a host raises the threshold above the default. Fully additive and
  behavior-preserving by default. Bundled: a live-Neo4j end-to-end test proving the acceptance criterion
  open since Phase 1 — content stored in one session that reads as an instruction ("stored prompt
  injection") never resurfaces in a later, unrelated session as an unattributed `ChatRole.System` message,
  once a host configures `MinimumTrustForSystemRole` above the default extraction trust level. Issue #92
  remains open — per-item (not per-request) trust attribution, monotonic trust for facts/preferences,
  `ReasoningTrace` trust stamping, observed/inferred/verified knowledge distinctions, and richer telemetry
  are future phases.

- **Monotonic trust for facts on re-extraction: Phase 5 of trust boundaries and prompt-injection defenses
  (#92).** Phase 3 made entity trust monotonic but explicitly deferred the same protection for facts and
  preferences, since neither had an equivalent pre-fetch step. `PersistenceStage` now pre-fetches any
  existing fact with the same `{subject, predicate, object}` triple (via `IFactRepository.FindByTripleAsync`)
  before persisting, and takes the higher of its existing trust level and the current call's — so an
  ordinary, later, lower-trust re-extraction of an identical triple (e.g. a curated `ApplicationTrusted`
  import later re-stated in a normal chat turn) can no longer silently erase the earlier elevation.
  Deliberately scoped to **owner-scoped facts only** (a null-or-empty `ownerId` skips the pre-fetch
  entirely): `FindByTripleAsync`'s `MemoryScope?` parameter treats an owner-less lookup as "search across
  every owner" (the read/recall convention) rather than "shared bucket only" (the write convention for a
  `null` owner), so pre-fetching for a shared/global fact would risk adopting a *different* owner's trust
  level — a cross-tenant leak. No existing repository primitive supports a safe shared-bucket-only lookup,
  so shared/global facts keep today's fresh-stamp behavior; a disclosed, narrower-than-ideal limitation,
  not a silent gap. The owner-scoped pre-fetch itself also excludes shared facts (`includeShared: false`,
  the opposite of `MemoryScope.For`'s own default) — self-review caught that the default would let a
  shared fact sharing the same triple be returned instead of this owner's own record (no `ORDER BY` before
  `FindByTriple`'s `LIMIT 1`), grafting an unrelated shared record's entire metadata onto an owner-scoped
  fact. Also fixed during self-review: a same-triple, different-casing re-extraction now persists under
  the *existing* record's casing (found via `FindByTripleAsync`'s case-insensitive match) rather than the
  freshly-extracted casing, since `Upsert`'s Cypher `MERGE` key is exact-string and would otherwise create
  a duplicate node. **Preferences turned out not to need this fix**: unlike facts, their extraction-time
  MERGE key is a freshly-generated id, not a natural key, so they never collide with an existing node on
  re-extraction in the first place — correcting an earlier, less precise description that grouped facts
  and preferences together. Proven live-Neo4j (not just at the mocked-repository unit level): the same
  triple is extracted twice at two different trust levels, and the surviving node — confirmed to be the
  same node, not a duplicate — keeps the higher one. Issue #92 remains
  open — per-item (not per-request) trust attribution, `ReasoningTrace` trust stamping, observed/inferred/
  verified knowledge distinctions, and richer telemetry are future phases.

- **Semantic Kernel adapter trust boundaries: Phase 6 of trust boundaries and prompt-injection defenses
  (#92).** A post-Phase-5 holistic audit — a fresh, whole-subsystem read, not a single phase's own
  self-review, which only ever sees that phase's diff — found that `AgentMemory.SemanticKernel`'s
  `Neo4jMemoryPlugin`/`MemoryContextFormatter` had none of Phases 1-3's protections: every recalled entity/
  fact/preference/GraphRAG block rendered as plain, unescaped Markdown text, with no delimiting, no
  instruction-like-content admission, and no trust-level awareness — a completely separate code path from
  `MafTypeMapper` that no earlier phase had touched. Phase 6 closes this gap by reusing rather than
  duplicating the relevant logic: `InstructionLikeContentDetector` and a new `RecalledMemoryDelimiter`
  (extracted from `MafTypeMapper`'s escaping logic) moved from `AgentMemory.AgentFramework.Security` into
  `AgentMemory.Core.Security` — both were already adapter-agnostic and already internals-visible to both
  adapter packages, so no project references changed and this is not a public-API change.
  `MemoryContextFormatter.FormatRecallResult` gained an optional internal options parameter (`Strict`,
  `MinimumTrustForAdmissionBypass`) that delimits every recalled block (Phase 1), evaluates each item for
  instruction-like content (Phase 2), and lets a trust-level bypass survive Strict mode (Phase 3) — reusing
  the already-shared `MemoryTrustLevel`. New public surface in `AgentMemory.SemanticKernel`:
  `MemoryContextSecurityMode` (a distinct type from the Agent Framework adapter's enum of the same name —
  duplicating a two-value enum is far lower risk than relocating an already-public type across a
  SemVer-locked package boundary) and `MemoryRecallSecurityOptions`, wired into `Neo4jMemoryPlugin`'s
  constructor and `KernelMemoryExtensions.AddNeo4jMemoryPlugin` (both via additive, optional parameters).
  Role/authority (Phase 4) does not apply here — `RecallAsync` returns a plain string, not `ChatMessage`s
  with a role. Every recalled block is now wrapped in a `<recalled_memory category="...">` tag regardless
  of mode — a real, disclosed output-format change (new text that wasn't there before), even though
  non-flagged content's substance is otherwise unchanged by default. **A second recall-to-text surface
  found during self-review, after the initial fix:** `Neo4jTextSearch`'s `GetTextSearchResultsAsync`/
  `GetSearchResultsAsync` built `TextSearchResult`s directly from raw text, entirely bypassing
  `MemoryContextFormatter` — only the sibling `SearchAsync` inherited protection for free. Fixed with the
  same per-item delimiting/admission, reusing a new shared `RecalledMemoryAdmission.ShouldAdmit` helper
  (also `AgentMemory.Core.Security`) instead of a third copy of the same decision logic;
  `Neo4jTextSearch`'s constructor and `KernelMemoryExtensions.AddNeo4jTextSearch` both gained the same kind
  of optional `MemoryRecallSecurityOptions` parameter. `MemoryContextFormatter`'s three near-identical
  `AppendEntities`/`AppendFacts`/`AppendPreferences` methods were also collapsed into one generic
  `AppendCategory<T>` helper, matching `MafTypeMapper`'s existing `CategoryMessages<T>` pattern. Issue #92
  remains open — per-item (not per-request) trust attribution, monotonic trust for shared/global facts,
  `ReasoningTrace` trust stamping, observed/inferred/verified knowledge distinctions, and richer telemetry
  are future phases.

- **Recalled-message role gating: Phase 7 of trust boundaries and prompt-injection defenses (#92).** The one
  gap disclosed since Phase 1 and left open through Phases 2-6: recalled conversation history
  (`RecentMessages`/`RelevantMessages`) keeps whatever role it was persisted with, with no delimiting,
  admission, or trust gating at all. Phase 7 found this is not merely theoretical: the `memory_store_message`
  MCP tool and `Neo4jMemoryPlugin.AddMessageAsync` (a model-invokable Semantic Kernel function) both accept
  an unvalidated, caller-supplied `role` string with zero validation anywhere in the write path — a
  prompt-injected agent could call either with `role: "system"` and arbitrary content, and have it replay
  moments later, same session, as a genuine, undelimited `ChatRole.System` message (MAF) or an unescaped
  `[system]: ...` line (Semantic Kernel). Fixed on both sides: `memory_store_message`/`AddMessageAsync` now
  stamp `MemoryTrustLevel.ToolDerived` on every message they persist (matching `memory_add_fact`'s
  precedent) without restricting which role a caller may set; a new
  `AgentMemory.Core.Security.RecalledMessageRoleGate` (shared by both adapters) demotes a message's role to
  `"user"` when it's privileged (`"system"`/`"tool"` only — ordinary `"user"`/`"assistant"` turns are never
  touched) and its trust level doesn't meet a new `MinimumTrustForSystemRole` threshold
  (`ContextFormatOptions`, reusing the Phase 4 property; `MemoryRecallSecurityOptions`, new) — both default
  to `Untrusted`, so rendering is unchanged unless a host raises the threshold. Message *content* stays
  deliberately undelimited/unevaluated (a disclosed, narrower gap — this is genuine recalled transcript, not
  a "memory object"), and gating is applied only inside recalled-context assembly, never on
  `MafTypeMapper.ToChatMessage` itself (which `Neo4jChatMessageStore`/`Neo4jChatHistoryProvider` still rely
  on, unchanged, for genuine chat-history replay). **Self-review found and fixed three more issues in the
  same pass:** (1) `Neo4jMicrosoftMemoryFacade.GetContextForRunAsync` — a third call site with the exact same
  semantic-query-plus-`RelevantMessages` shape, used by the bundled samples — called the raw, ungated
  `MafTypeMapper.ToChatMessage` directly and was missed by the initial fix; now gated the same way. (2)
  `RecalledMessageRoleGate.IsPrivileged` now trims the role before comparing, closing a whitespace-bypass gap
  (`" system"` previously read as non-privileged and skipped demotion entirely). (3) **Companion fix:**
  `Neo4jTextSearch.SearchAsync` never actually passed its configured security options into
  `MemoryContextFormatter.FormatRecallResult` at all — a Phase 6 wiring gap, silently using hardcoded
  defaults regardless of host configuration; fixed alongside this phase, then corrected again when
  self-review found the fix itself cached that mapping once at construction while sibling methods read the
  live, mutable options object — now mapped fresh per call via a shared
  `MemoryRecallSecurityOptionsExtensions.ToFormatterOptions()` helper (also adopted by `Neo4jMemoryPlugin`,
  removing a second hand-duplicated copy of the same mapping). Issue #92 remains open — per-item (not
  per-request) trust attribution, monotonic trust for shared/global facts, `ReasoningTrace` trust stamping,
  observed/inferred/verified knowledge distinctions, and richer telemetry are future phases.

- **NAMS (Neo4j Agent Memory as a Service) backend support (#128) — a new, opt-in hosted-backend alternative
  to the direct Neo4j implementation.** Three new additive packages: `AgentMemory.Nams` (a dedicated `HttpClient`-based
  REST client against the NAMS SaaS API — `AddNamsAgentMemory()` — with identity/conversation-resolution,
  recall, and post-turn persistence subsystems, zero dependency on Core/Neo4j), `AgentMemory.AgentFramework.Nams`
  (`NamsMemoryContextProvider`, a dedicated Microsoft Agent Framework adapter wiring NAMS's recalled content
  through the same #92 trust-boundary protections — delimiting/escaping, admission policy, trust-level mapping
  — the direct backend already applies), and `AgentMemory.McpServer.Nams` (11 MCP tools across a two-tier read/
  write opt-in split: `nams_recall`/`nams_remember` for automatic-recall-equivalent access, plus entity-graph
  (`nams_entity_graph`/`nams_expand_graph`/`nams_create_entity`/`nams_entity_feedback`) and reasoning/provenance
  (`nams_record_reasoning_step`/`nams_record_tool_call`/`nams_list_reasoning_steps`/`nams_reasoning_trace`/
  `nams_entity_provenance`) tools resolving `INamsClient` directly). A new sample,
  `AgentMemory.Sample.NamsAgent`, demonstrates the full recall/persistence lifecycle against a real, live NAMS
  SaaS workspace with no local embedding generator or schema bootstrapper needed. Verified against the actual
  official upstream `neo4j-labs/agent-memory-tck` conformance suite via a new `tools/AgentMemory.TckBridge.Nams`
  bridge — **10/11 Platinum scenarios pass** (the 1 failure is a confirmed bug in the upstream TCK's own test
  model, not fixable by any bridge). Deliberately excluded: `nams_graph_query` (raw Cypher passthrough via MCP)
  — `INamsClient.ExecuteCypherQueryAsync` exists at the client layer, but exposing it as an agent-callable tool
  needs an explicit, separate decision, the same gate this project applies to its own preview-release cut.
  Fully additive: existing direct-Neo4j behavior is completely unchanged, and NAMS is a purely opt-in backend
  choice.

## [1.2.0] - 2026-07-15

### Added

- **`AgentFrameworkOptions.ExposeMemoryToolsFromContextProvider` — optional memory-tool exposure via
  `AIContext.Tools` (#86).** `Neo4jMemoryContextProvider` can now surface the six standard memory tools
  (`MemoryToolFactory.CreateAIFunctions()`) itself through `AIContext.Tools`, so
  `AIContextProviders = [memoryProvider]` alone is enough to give an agent LLM-callable memory tools — no
  separate `ChatOptions.Tools = [.. memoryTools]` wiring required. **Defaults to `false`**:
  `AddAgentMemoryFramework` registers `MemoryToolFactory` unconditionally, and its tools include
  write-capable ones (`remember_fact`, `remember_preference`), so exposure must stay opt-in rather than
  firing just because the factory is present in DI. Every `BuildContextAsync` branch (a recall hit, an
  empty recall, a recall failure, or no user message at all) now shares one `AIContext`-construction
  helper, so tool availability never silently drops on a quiet turn.
- **`ContextFormatOptions.MaxChatHistoryMessages`** (#91, see Fixed below) — the new name for what was
  `MaxContextMessages`.

### Fixed

- **`AddGraphRagAdapter()` could never actually resolve `IGraphRagContextSource` — `IDriver` was never
  registered in DI.** `Neo4jGraphRagContextSource` takes `IDriver` via constructor injection, but
  `AddNeo4jAgentMemory` only registered `INeo4jDriverFactory` (which wraps `IDriver` via `GetDriver()`),
  never `IDriver` itself. Any host that called `AddGraphRagAdapter()` hit
  `InvalidOperationException: Unable to resolve service for type 'Neo4j.Driver.IDriver'` the first time
  GraphRAG retrieval ran — this broke the feature for every consumer, not just the sample that surfaced
  it. Fixed by registering `IDriver` from the existing `INeo4jDriverFactory` singleton in
  `AddNeo4jAgentMemory`, so both resolve to the same underlying driver instance/lifetime.
- **`ContextFormatOptions.MaxContextMessages` renamed to `MaxChatHistoryMessages`, with the old name kept
  as an `[Obsolete]` compatibility alias (#91).** The option was documented as capping the complete
  injected context, but the implementation always preserved the context prefix and every memory-derived
  block (entities/facts/preferences/reasoning traces/GraphRAG) — only recalled chat history was ever
  truncated to fit. The renamed option's implementation now matches its name: it bounds *only* recalled
  chat history, and is no longer reduced by the prefix/memory-block count. `MaxContextMessages` still
  works (it forwards to `MaxChatHistoryMessages`) but is marked obsolete. Negative values are rejected by
  option validation; `MaxChatHistoryMessages = 0` means no recalled chat history, but memory blocks may
  still be included. `Neo4jChatHistoryProvider` (a separate, unrelated consumer of the same option field)
  is updated to reference the new name. Use `ContextBudget.MaxTokens`/`MaxCharacters` for a hard cap on
  total prompt size — a message count alone is not a reliable token budget.

### Changed

- **Every sample now calls a real Azure OpenAI chat and/or embedding model — no mocks.** Removed
  `EchoChatClient`/`ShoppingEchoChatClient`/`StubEmbeddingGenerator` from every sample
  (AgentWithMemory, RealAgent, MemoryToolsAgent, ChatHistoryProvider, ShoppingAssistant, BlendedAgent,
  MinimalAgent, McpHost, and the AspireDemo app). A new `samples/AgentMemory.Samples.Shared` project
  centralizes the wiring: `RealAzureOpenAI.TryCreate` resolves `AZURE_OPENAI_*` environment variables and
  fails fast with setup instructions if they're missing (no silent mock fallback), `MemoryTraceChatClient`
  prints the `<recalled_memory>` context the provider injects before each live model call, and
  `SampleConsole` gives each sample color-coded user/assistant/memory-action console output. The five
  agent samples now let the model decide on its own when to call memory/product tools, rather than
  scripting the calls a mock model couldn't make itself.

## [1.1.0] - 2026-07-15

### Added

- **`IMemoryIsolationPolicy` — a library-wide strict multi-tenant isolation mode (#100, Stage 1 + Stage
  2).** A new central policy abstraction with three modes via `MemoryOptions.Isolation.Mode`:
  `SingleTenant` (default, today's exact backward-compatible behavior), `WarnOnUnscoped` (structured log
  when a tenant-facing call resolves unscoped), and `StrictMultiTenant` (throws
  `MemoryOwnerScopeRequiredException` before any Neo4j call when no owner scope is present, instead of
  silently falling back to global/shared). Stage 1 wired the primary recall/extraction/reasoning Core
  services and 6 MCP entry points. **Stage 2 completes coverage of every remaining tenant-facing MCP tool**
  by routing `LongTermMemoryService` (every entity/fact/preference/relationship read and write),
  `Neo4jGraphRagContextSource` (GraphRAG retrieval), `ConversationTools`, and
  `EntityTools.MemoryGetEntityProvenance` through the same policy — all 15 MCP entry points that accept a
  `userId` now fail closed on an omitted owner under `StrictMultiTenant`. `ConversationTools`' owner check
  remains a post-hoc in-memory filter rather than Cypher-level scoping (`IConversationRepository` has no
  `MemoryScope`-aware query method) — disclosed, not silent. A real cross-owner administrative access path
  (`MemoryOperationAccess.Administrative`) is explicitly descoped from #100's acceptance criteria: it has
  zero call sites in the library today and needs a concrete design and consumer before being built, not a
  rushed addition here. See `docs/getting-started.md` and `docs/security/threat-model.md` TT-01/TT-02 for
  the exact coverage boundary.
- **`MemoryOwnerScopingAgent` / `AIAgent.WithMemoryOwnerScoping(...)` — guaranteed owner scoping across
  the complete MAF invocation (#90).** Wrapping an agent with `.WithMemoryOwnerScoping(serviceProvider)`
  guarantees the owner scope spans passive recall, the model call, the full tool-calling loop, and
  automatic persistence as one unbroken async chain — closing a real gap where `Neo4jMemoryContextProvider`'s
  own pre-run hook could not, on its own, guarantee a value it set survived into tool calls that run after
  it returns (the hook suspends on real I/O, breaking `AsyncLocal` propagation). Replaces manually
  wrapping every `agent.RunAsync(...)` call in `ownerContext.BeginOwnerScope(userId)`. Also adds
  `AgentSessionMemoryExtensions.GetMemoryIdentity(...)` (single-source-of-truth session-identity reader)
  and `IWritableMemoryStoreContext.BeginStoreScope(...)` (mirrors the existing `BeginOwnerScope`).
- **A minimal trust boundary for recalled memory rendered into MAF context (#92, Phase 1 of a larger
  issue).** Recalled entities/facts/preferences/reasoning-traces/GraphRAG content is no longer injected as
  a raw, unrestricted system message: each block is now delimited and angle-bracket-escaped
  (`<recalled_memory category="...">...</recalled_memory>`), and the default context prefix explicitly
  tells the model this content is untrusted reference data, not instructions to follow. This defeats
  boundary forgery specifically; it does not (yet) detect general instruction-like content or cover
  recalled conversation history — the full #92 issue (trust metadata, an admission policy, configurable
  message roles, instruction-like-content detection) remains open.

### Fixed

- **GraphRAG retrieval could run unscoped, or inconsistently fail, when a caller scoped recall via
  `RecallOptions.Scope` alone (#100 Stage 2, found during adversarial review).** `MemoryContextAssembler`
  resolves the authoritative owner scope once (explicit `RecallOptions.Scope` wins over `RecallRequest.UserId`)
  but GraphRAG retrieval was separately built from the raw, unresolved `UserId` — so a caller who set only
  `RecallOptions.Scope` got memory correctly scoped to that owner while GraphRAG silently searched across
  all owners (a cross-owner leak in non-strict modes) or threw inconsistently under `StrictMultiTenant`
  (since the pipeline had already accepted the recall as properly scoped). GraphRAG now uses the same
  already-resolved scope as every other recall source.
- **Native MAF recall ignored configured `RecallOptions` (#87).** `Neo4jMemoryContextProvider` built its
  `RecallRequest` without assigning `.Options`, so a customized `MinSimilarityScore`, per-section limit,
  or `BlendMode` had no effect on automatic recall even though it worked correctly for a direct
  `IMemoryService.RecallAsync` call. Configured retrieval tuning now reaches native recall; a configured
  `RecallOptions.Scope` is explicitly never allowed to override the invocation's authenticated owner.
- **Automatic extraction only saw the assistant's response, never the user's request (#89).** A turn like
  "User: I prefer window seats. / Assistant: Got it." previously only ran extraction over "Got it." — a
  user-stated preference was invisible unless the assistant repeated it. Extraction now considers the
  complete turn. `Neo4jChatHistoryProvider` (which already persisted both request and response messages)
  gained full-provenance extraction from both at no new risk. `Neo4jMemoryContextProvider` deliberately
  does not start persisting request messages as new `:Message` nodes — request-message persistence
  ownership intentionally stays solely with `Neo4jChatHistoryProvider` — so captured facts/preferences are
  correct, but their provenance link to the literal source message is best-effort in that path, not
  guaranteed; documented, not silently accepted.
- **Enabling more than one MAF message-persisting component could duplicate `:Message` nodes (#89).**
  `Neo4jChatHistoryProvider` now narrows MAF's default request-message filter to
  `AgentRequestMessageSourceType.External` only, so it no longer re-persists another configured
  `AIContextProvider`'s (e.g. `Neo4jMemoryContextProvider`'s) injected recalled-memory messages as new
  nodes every turn — a real, previously-undiscovered bug found while investigating this issue, not merely
  one of its stated acceptance criteria. On the response side, message persistence is now idempotent by
  id: `Neo4jMessageRepository`'s writes are `MERGE`-by-id instead of `CREATE` (a no-op, first-write-wins,
  for a repeated id — safe because `message_id` already has a uniqueness constraint, and no existing
  caller ever supplied a repeated id), and `Neo4jMemoryContextProvider`/`Neo4jChatHistoryProvider`/
  `Neo4jChatMessageStore` now persist a response message under a deterministic id derived from the
  underlying `ChatMessage.MessageId` when the `IChatClient` populates one — so two of these components
  observing the same response converge on one node instead of duplicating it. When the client doesn't
  populate `MessageId`, today's fresh-id behavior remains (no regression, but the gap remains for that
  client) — a disclosed limitation, not a silent one; see `docs/agent-framework.md`. Also explicitly
  documents the non-text-content policy for `Neo4jMemoryContextProvider`/`Neo4jChatHistoryProvider`: a
  message carrying only function/tool calls, function/tool results, or reasoning content is excluded from
  both persistence and extraction in those two providers (previously true as a side effect of the
  empty-text filter, now an explicit, tested contract for them specifically — the lower-level
  `Neo4jChatMessageStore`/`Neo4jMicrosoftMemoryFacade` path does not have this guard and persists every
  message it's given). #89 is now fully closed.

## [1.0.3] - 2026-07-14

### Fixed

- **The README logo did not render on the NuGet gallery.** 1.0.2 embedded it as raw HTML
  (`<p align="center"><img ... /></p>`), but NuGet.org's README renderer escapes raw HTML instead of
  rendering it — the tag showed up as literal text on the package page instead of an image. Replaced with
  standard Markdown image syntax (`![alt](url)`), which renders correctly on both GitHub and NuGet.org.
  Documentation-only; no code or API change.

## [1.0.2] - 2026-07-14

### Added

- **Multi-target net8.0 and net10.0 alongside net9.0** for all 12 publishable packages. Every referenced
  dependency (Neo4j.Driver, Microsoft.Extensions.AI.Abstractions, Microsoft.Agents.AI.Abstractions,
  Microsoft.SemanticKernel, ModelContextProtocol) ships binaries for all three TFMs at the exact pinned
  versions used here; verified with real builds and executed tests on all three, not just compiled. Lets
  consumers on .NET 8 LTS or the newest .NET 10 use the library without adopting a different runtime.
  Purely additive — no public API change.
- **NuGet package icon and README logo.**
- **A prominent "Memory Governance" section in the README** answering ownership, provenance, temporal
  history, recall auditability, invalidation/deletion, tenant isolation, and retention/privacy — each
  grounded in a real, verified mechanism (`owner_id`/`MemoryScope`, `source_message_ids` +
  `EXTRACTED_FROM`/`EXTRACTED_BY`, bitemporal valid/transaction time, `:MemoryReadAudit`,
  non-destructive-by-default decay).
- **`GoldenPathDocumentationTests`** — compiles and executes the exact MAF registration shown in
  `docs/agent-framework.md`, so a future signature change that breaks the doc sample fails a test instead
  of shipping silently.

### Changed

- **Internal planning docs moved out of the published tree.** `CONTINUE-HERE.md`, `loop.md`, and the
  `docs/ROADMAP.md`, `docs/DOING-RIGHT-NOW.md`, `docs/Improvement-Ideas-Backlog.md`, `docs/design.md`,
  `docs/nextsteps.md`, `docs/core/`, `docs/archive/`, `docs/reviews/`, and `docs/reference/` sets now
  live in a local, gitignored `strategy/` folder rather than the repository. `docs/` keeps only the
  user-facing reference set: `getting-started.md`, `architecture.md`, `agent-framework.md`, `schema.md`,
  and `specification.md`. The root README now leads with `docs/getting-started.md`. Documentation-only;
  no code or API change.
- **README rewritten as a short, marketing-led introduction.** Dropped the version-pinned Status section,
  the full package-topology table, and the isolation-model internals in favor of a concise "Why" list and
  Quick Start; deeper detail lives in `docs/` already. No claims added beyond what the docs substantiate.
- **"Port"/"ported" wording replaced with "reimplementation"** throughout the README and samples — the
  library shares no code with the upstream Python project; it's an independent .NET implementation
  verified against the same schema and compatibility kit.
- **Internal agent-orchestration machinery (`.squad/`) untracked** from the repository (152 files) and
  gitignored; files remain on disk locally. Not part of the published project.

### Fixed

- **The MAF golden-path code sample in `docs/agent-framework.md` didn't actually compile as written.** It
  imported the `AgentMemory` meta-package namespace but called the low-level single-delegate
  `AddNeo4jAgentMemory` overload (from a different namespace) plus a separate `AddAgentMemoryCore()` — the
  two same-named overloads don't mix. Corrected to the one meta-package call
  (`configureMemory`/`configureNeo4j`), which already registers Core internally. Also fixed a matching
  namespace/parameter-name mismatch in `docs/getting-started.md`'s `DatabasePerApplication` example.
- **`docs/architecture.md` listed an internal squad-persona name ("Deckard") as author** in three places;
  corrected to the real author.
- **`tools/AgentMemory.TckBridge/README.md` claimed the Gold and Platinum TCK tiers were unimplemented.**
  Gold (18/18) actually shipped in PR #74 and its endpoints exist in `Program.cs`; corrected to the real
  state (178/178 across Bronze, Silver, and Gold — only Platinum remains).

## [1.0.1] - 2026-07-13

### Fixed

- **Packaged README links now resolve on the NuGet gallery.** The README is embedded in every package, but its repo-relative links (`docs/`, `CONTINUE-HERE.md`, `LICENSE`, `CONTRIBUTING.md`, …) do not resolve on nuget.org, so they rendered as broken links on each package's gallery page. They are now absolute `https://github.com/joslat/agent-memory-dotnet/...` URLs. Documentation-only; no code or API change.

## [1.0.0] - 2026-07-13

### Fixed

- **Entity merge now re-points every typed relationship onto the surviving entity.** `MergeEntitiesAsync` previously transferred only `MENTIONS` and `SAME_AS` edges, orphaning all semantic `RELATED_TO` relationships (e.g. `WORKS_AT`, `LOCATED_IN`) on the tombstoned source. It now moves every `RELATED_TO` edge — both outgoing and incoming — onto the target with all properties (including the stable relationship id) preserved, dropping only edges that would collapse into a `target→target` self-loop. The move is non-destructive: a real relationship is never hard-deleted (duplicate same-typed edges are left for the consolidation layer, so temporally-distinct facts and their provenance survive). A self-merge (same id for source and target) is now guarded as a no-op instead of tombstoning the entity and destroying its own relationships.
- **MCP `memory_get_observations` could not resolve at runtime.** `IContextCompressor` was injected into the MCP observation tool but registered by no `AddX`. It is now bound in `AddAgentMemoryCore`, and `ContextCompressor`'s `IChatClient` dependency is optional — with no LLM registered it degrades to a verbatim passthrough, so the binding is always safe to resolve (it does not break LLM-less consumers under `ValidateOnBuild`).
- **The Agent Framework chat-message store no longer fabricates a fake success on a failed write.** `Neo4jChatMessageStore.AddMessageAsync` previously caught any persist error and returned a plausible-looking `Message`, silently hiding data loss and letting the extraction step run over messages that were never stored. It now surfaces the failure (the facade's `PersistAfterRunAsync` catches and logs it at the run boundary).
- **`Neo4jMicrosoftMemoryFacade.GetContextForRunAsync` now owner-scopes recall.** The read path never set `RecallRequest.UserId` while the write path took a `userId`; a new optional `userId` parameter threads owner scope into recall so a multi-tenant host does not recall across owners.
- **`IToolCallRepository.UpdateAsync` no longer throws on a concurrently-removed tool call.** A session clear / trace prune between a read and the update yields no row; it now returns `null` (see Changed) instead of a sequence-empty exception.
- **`GdsAnalyticsOptions.DefaultTopN` is validated (> 0) on start**, and `MemoryPageRankService.RankEntitiesAsync` rejects a non-positive `topN` — a non-positive value previously flowed unchecked into a Neo4j `LIMIT`.

### Added

- **`IMemoryHistoryService` — normalized long-term memory lifecycle/history reads.** New owner-scopeable service (`GetHistoryAsync(MemoryHistoryQuery)`) returning `MemoryHistoryRecord` rows across facts, entities, and preferences: lifecycle timestamps (created / updated / invalidated / last-accessed), status (`MemoryHistoryStatus.Live`/`Invalidated`), supersession links, provenance source-message ids, access + read-audit counts, valid-time window, and owner scope — ordered by most-recent activity. New public types `MemoryHistoryQuery`, `MemoryHistoryRecord`, and enums `MemoryHistoryKind {Entity, Fact, Preference}` / `MemoryHistoryStatus {Live, Invalidated}` in `AgentMemory.Abstractions`; backed by an internal Neo4j implementation registered by `AddNeo4jAgentMemory`.
- **Read-audit trail for long-term memory recall (`:MemoryReadAudit`).** Recall now records a `:MemoryReadAudit` node per accessed memory (`memory_id`, `kind`, `owner_id`, `read_at`, `access_count`), surfaced through `MemoryHistoryRecord.ReadAuditCount` / `LastReadAuditAtUtc`. The schema bootstrapper gains one node label (`MemoryReadAudit`), one uniqueness constraint (`memory_read_audit_id`), and one property index (`memory_read_audit_kind_idx`) — an existing store should re-run `agentmemory bootstrap` (or `migrate`) and can confirm with `schema-check`.
- **`IEntityRepository.MergeEntitiesAsync(sourceEntityId, targetEntityId, scope?, cancellationToken)` is now declared on the public interface** (previously only on the concrete `Neo4jEntityRepository`). It returns `Task<bool>` and re-points every typed relationship onto the survivor (see Fixed). Third-party `IEntityRepository` implementers must now implement it.
- **New `agentmemory` CLI verbs.** `history [--type <fact|entity|preference>] [--id <id>] [--owner <id>] [--limit N] [--live-only]` reads long-term memory lifecycle history (over `IMemoryHistoryService`; includes soft-invalidated rows by default, `--live-only` narrows). `evaluate` runs the deterministic memory-layer evaluation harness (persistence / retrieval / isolation / temporal-history scenarios), writing JSON reports under `artifacts/evaluation/`.
- **Diffbot enrichment is now registerable as a keyed `IEnrichmentService`.** `AddDiffbotEnrichment` registers Diffbot behind the `IEnrichmentService` abstraction under the new `EnrichmentServiceKeys.Diffbot` key, wrapped in the shared cache decorator and decorated for observability like the default (Wikimedia) provider. It is deliberately **opt-in**: because it registers *by key*, Diffbot does not participate in the automatic background enrichment queue (which resolves the unkeyed `IEnumerable<IEnrichmentService>`), so a paid API never fires on every enqueued entity — resolve it explicitly via `GetRequiredKeyedService<IEnrichmentService>(EnrichmentServiceKeys.Diffbot)` or `[FromKeyedServices]`. `DiffbotEnrichmentService` now depends on `IHttpClientFactory` (per-request named client) so its handler rotates on the factory's schedule instead of being pinned for the process lifetime by the keyed singleton.
- **`IReasoningMemoryService.ListAllTracesAsync` — owner-scoped, paged, cross-session trace listing.** Returns a `PagedResult<ReasoningTrace>` (newest-first, N+1 `HasNextPage`, `offset`-advanced), optionally owner-scoped (R1). Mirrored on `IReasoningTraceRepository.ListAllAsync`. Added pre-`1.0` because extending a public interface after the freeze breaks every third-party implementer.
- **`IToolCallRepository.GetStatsAsync(toolName?, scope?)` + a `ToolCallStats` record — per-tool usage aggregates.** Groups tool calls by name (total / successful / failed / success-rate / avg-duration) over calls reachable through owner-scoped reasoning traces; never reads the cross-owner global `:Tool` node. Same pre-`1.0` interface-stability rationale.
- These two additions let the upstream-TCK bridge drop its last two raw-Cypher fallbacks (`list_traces` with no session, `get_tool_stats`) in favor of the first-class services.

### Changed

- **Recall now writes a read-audit row.** The access-tracking update (`IMemoryDecayService.UpdateAccessTimestampAsync`, run after recall when the decay service is registered — the Neo4j default) now also creates a `:MemoryReadAudit` node in addition to bumping `last_accessed_at` / `access_count`.
- **All public `CancellationToken` parameters are now named `cancellationToken`** (previously ~109 were abbreviated `ct`), for a consistent library-wide convention. This is source-breaking only for callers that passed the token by name (`ct:`); positional callers are unaffected, and it is a binary-compatible change.
- **The decay/maintenance `string nodeLabel` parameters are now a closed `MemoryNodeKind` enum** (`Entity`/`Fact`/`Preference`). `IMemoryDecayService.CalculateRetentionScoreAsync`/`UpdateAccessTimestampAsync` and `IMemoryMaintenance.GenerateEmbeddingsBatchAsync` take the enum — an unsupported label is now a compile error, not a runtime `ArgumentException`, which also removes the label-injection surface in the decay Cypher. The MCP `memory_generate_embeddings` tool keeps its wire-level `nodeLabel` string and parses it to the enum (returning a clear error for an unknown value).
- **`DuplicatePair.Status` and `EntityResolutionResult.MatchType` are now enums** (`DuplicateStatus` and `EntityMatchType`) instead of strings, for compile-time safety.
- **Collapsed the two `RecallAsOfAsync` overloads (and the two `AssembleContextAsOfAsync` overloads) into one** method with an optional `DateTimeOffset? systemAsOf = null` — omit it for single-clock recall (both clocks equal), pass it for bitemporal. Same behavior; fewer overloads.
- **`IMessageRepository.SearchByVectorAsync`'s `metadataFilters` parameter is now `IReadOnlyDictionary<string, object>?`** (was `Dictionary<string, object>?`) — a source-only change for implementers, not callers.
- **Renamed `AgentMemory.McpServer.McpServerOptions` → `AgentMemoryMcpOptions`** to end the name collision (CS0104) with the MCP SDK's `ModelContextProtocol.Server.McpServerOptions`. `AddAgentMemoryMcpTools(Action<AgentMemoryMcpOptions>)` updated accordingly.
- **Renamed `EnrichmentOptions` → `WikimediaEnrichmentOptions`** (its members are Wikimedia-specific, mirroring `DiffbotEnrichmentOptions`); `AddEnrichmentServices` / the meta-package `WithEnrichment` parameter types updated.
- **Renamed `EnrichmentResult.DiffbotUri` and `RelatedEntity.DiffbotUri` → `ProviderUri`** (provider-neutral, complementing the existing `Provider` field).
- **`ToolCallStatus` now has explicit ordinals** and clarified docs distinguishing `Error` (raised an exception) from `Failure` (returned an unsuccessful result); both, with `Timeout`, classify as failed in tool-usage stats. (Status persists by enum name, so ordinals are stability-only.)
- **`IToolCallRepository.UpdateAsync` now returns `Task<ToolCall?>`** (was `Task<ToolCall>`): `null` when no tool call with that id exists (concurrent clear/prune), matching `IReasoningTraceRepository.UpdateAsync`.
- **`AgentTraceRecorder.StartTraceAsync` parameter order is now `(sessionId, task, …)`** (was `(task, sessionId, …)`), matching `IReasoningMemoryService.StartTraceAsync` — the two strings were easy to transpose.
- **`Message.ToolCallIds` is now a non-nullable `IReadOnlyList<string>` defaulting to empty** (was a nullable, undefaulted collection), matching the record's other collection members.
- **`LlmExtractionOptions.ModelId` is now `string?` defaulting to `null`** (was an empty-string sentinel); behavior is unchanged (the guard already treated null and empty identically as "use the `IChatClient` default").
- **`IEntityRepository.MergeEntitiesAsync` returns `Task<bool>`**: `true` when the merge matched and ran, `false` for a guarded / non-existent / self-merge no-op. (Newly declared on the public interface — see Added.)
- **1.0 API-surface lockdown — implementation types internalized.** Concrete implementation classes that are only ever resolved through the public Abstractions interfaces (the memory/reasoning services, Neo4j repositories/services/query holders/infrastructure, MCP tools/resources/prompts, extraction providers, enrichment decorators, GDS analytics services, merge strategies, and stubs) are now `internal`, shrinking the public surface from ~331 to ~203 types ahead of the SemVer-stable `1.0`. Accessibility-only: no behavior, signature, or DI-wiring change — DI resolves the internal types (via their still-public constructors) unchanged. The public contract is the Abstractions interfaces/records/options/enums, each package's `ServiceCollectionExtensions` + options, the Microsoft Agent Framework and Semantic Kernel adapters, and a small set of deliberate seams (`INeo4jTransactionRunner`, `ISchemaBootstrapper`, `IMigrationRunner`, `MemoryActivitySource`, `MemoryMetrics.MeterName`, the stub/clock/id helpers, `ExtractorBase`).
- **`SchemaConstants` and the schema-parity kit are now internal.** `SchemaConstants` (raw Neo4j backend label/property/edge strings) and the parity types (`SchemaParityVerifier`, `SchemaDescriptor`, `SchemaParityPolicy`, `SchemaParityReport`, `UpstreamSchemaRegistry`, `DotNetSchema`) — previously described as a reusable library component in `AgentMemory.Neo4j.Schema.Parity` — are implementation details for `1.0`. Schema-parity verification remains available through the `agentmemory schema-parity` CLI command; it is no longer a library API.

### Removed

- **Deleted the obsolete `MemoryTool` API surface** — `MemoryTool`, `MemoryToolRequest`, `MemoryToolResponse`, and `MemoryToolFactory.CreateTools()` (which was `[Obsolete]`). Use `MemoryToolFactory.CreateAIFunctions()` (MAF-compatible `AIFunction` instances) instead — the only tool surface samples use.
- **Deleted the dead `SchemaConstants.ToolCallStatusValues`** — an unused, non-authoritative string duplicate of the `ToolCallStatus` enum.

## [0.1.0-preview.4] - 2026-06-21

This release is dominated by a sustained correctness-hardening effort: **six rounds** of adversarial
bug-hunting plus a final exhaustive convergence-verification pass, surfacing and fixing **80+ confirmed
defects** across the library (cross-cutting issues the per-file reviews missed — DI/config wiring,
cancellation, multi-tenant isolation, bitemporal/dedup correctness, resilience, and context assembly).
Every fix shipped with a regression test targeting the trigger. The public API is unchanged except for the
small items under **Changed**/**Removed** below.

### Added

- **`agentmemory schema-check` CLI command — runtime schema conformance.** Verifies that the live Neo4j database actually has every constraint and index the bootstrapper creates: it reads `SHOW CONSTRAINTS` / `SHOW INDEXES`, diffs them against the expected baseline (parsed from `SchemaQueries`, parameterized by the configured embedding dimensions), prints any missing objects, and exits `0` when conformant / `1` otherwise — the runtime counterpart to `bootstrap`, and CI-friendly. This is distinct from `schema-parity` (a *static* check that the .NET schema is compatible with the embedded upstream Python snapshot). New `SchemaConformance` helper (`ExpectedObjectNames`/`ParseObjectName`/`MissingObjects`) + `SchemaQueries.ShowConstraintNames`/`ShowIndexNames`; unit-tested.

- **Meta-package `AddNeo4jAgentMemory` now forwards a `configureStore` delegate.** The one-line `AgentMemory` registration gained an optional 4th parameter, `Action<MemoryStoreOptions>? configureStore`, so the application/memory-store isolation tier (R1b) — e.g. `MemoryStorageStrategy.DatabasePerApplication`, which routes each `ApplicationId` to its own auto-provisioned Neo4j database (Enterprise/AuraDB) — can be configured without dropping down to the `AgentMemory.Neo4j` registration. Backward-compatible (optional, appended last; `SharedDatabase` default unchanged). Documented in `docs/getting-started.md` §3.4 ("Multiple databases & instances"), with a new `deploy/docker-compose.enterprise.yml` (Enterprise + APOC + GDS) for local multi-store/analytics testing.

- **Previously-dead configuration options are now wired and enforced.** `LongTermMemoryOptions.MinConfidenceThreshold` gates the direct `Add{Entity,Fact,Preference}` API (sub-threshold adds are skipped; MCP add tools report `persisted`/`reason`); `LlmExtractionOptions.EntityTypes` now builds the LLM system prompt; `ReasoningMemoryOptions.MaxTracesPerSession` enforces a per-session retention prune; `EnrichmentOptions.MaxRetries`/`GeocodingOptions.MaxRetries` drive a dependency-free retry handler on the enrichment/geocoding HTTP clients; `ReasoningMemoryOptions.StoreToolCalls`/`GenerateTaskEmbeddings`, `AgentFrameworkOptions.PersistReasoningTraces`, and `ShortTermMemoryOptions.DefaultRecentMessageLimit` are likewise honored.

### Fixed

The cross-cutting correctness pass (the six hunt rounds + convergence test). Grouped by area:

- **Cancellation is honored everywhere.** `OperationCanceledException` from a cancelled caller token now propagates instead of being swallowed and reported as a fabricated/empty success — across the Agent Framework adapters (chat-message store, chat-history provider, context provider, memory facade), the context assembler's GraphRAG fetch, the extraction pipeline (extractor base / extraction / persistence / entity-resolution loop), the embedding orchestrator, the context compressor, and the GraphRAG retriever.
- **Multi-tenant (R1) isolation hardening.** Session-keyed destructive writes (reasoning-trace retention prune **and** session clear / delete-by-session) now confine to a single owner bucket — owner A can never evict owner B's traces under a shared/guessable `session_id`; a null-owner clear touches only the shared bucket. `ListBySession`/`ListTraces` reads are owner-scoped; relationship creation no longer leaks owner-less edges. Entity resolution and dedup candidate queries (`GetByType`, `FindSimilarByEmbedding`) plus the duplicate-detection reports now exclude soft-invalidated nodes, so a re-extracted entity can't merge into a tombstone.
- **Bitemporal & dedup correctness.** Fact upsert MERGEs idempotently on the `{subject, predicate, object, owner}` triple on **both** the single and batch paths (batch previously MERGEd on `id`, creating duplicate nodes on re-extraction); re-asserting an invalidated/superseded triple restores it to live recall while preserving its valid-time window; embedding/provenance sub-writes land on the surviving node. `FindDuplicate` excludes invalidated nodes so a re-asserted fact isn't deduped onto a dead one.
- **Degraded-input safety.** An empty/degraded embedding (`Array.Empty<float>()`) is now a search-boundary invariant: all vector-search and dedup paths short-circuit to empty rather than passing a zero-dimension vector to `db.index.vector.queryNodes` (which throws); the as-of recall path is covered too.
- **Resilience.** Transient enrichment failures (`Error`/`RateLimited`, which providers like Diffbot *return* rather than throw) are retried and no longer cached or counted as success — in the background queue, the caching decorator, and the telemetry decorator; HTTP timeouts are distinguished from caller cancellation. The embedding-backfill loop has a forward-progress guard (no infinite loop on a persistently-failing embed). A reasoning trace concurrently deleted between read and write yields a typed "not found" (and an actionable error when a step's parent trace is gone) instead of an opaque exception. The background enrichment worker survives a transient fault instead of dying silently. GDS-availability probing distinguishes "not installed" (cache) from a transient failure (re-probe).
- **Context assembly & budgeting.** Truncation keeps the **most recent** messages (the MAF mapper and context compressor previously kept the oldest of a newest-first list); long-term memory blocks are budgeted separately so they're never the first dropped; a large `MaxTokens` can't overflow the char budget to an empty context; proportional GraphRAG truncation never splits a UTF-16 surrogate pair. Hybrid retrieval fuses semantic + keyword results with scale-free Reciprocal Rank Fusion; raw fulltext queries are Lucene-escaped.
- **Other.** `FactQueries.Upsert` no longer clobbers a fact's stable `id` (or its supersession `valid_until`) on re-extraction; numeric/culture formatting uses `InvariantCulture` (MCP responses, CLI output, Diffbot); several `OperationCanceledException`/read-then-write race and `SingleAsync`-on-empty edge cases return clean results; MCP `record_tool_call` surfaces an error payload for an unknown status instead of coercing to success.

### Changed

- **`IReasoningTraceRepository.UpdateAsync` now returns `Task<ReasoningTrace?>`** (was non-null) — `null` when the trace no longer exists (e.g. concurrently deleted), so callers surface a clean not-found instead of an opaque exception.
- **`ClearSessionAsync` (`IMemoryService` / `IShortTermMemoryService` / `IMemoryMaintenance`) and `IReasoningTraceRepository.DeleteBySessionAsync` gained an optional `string? ownerId`** to confine the reasoning-trace delete to one owner bucket (additive; default `null` = shared bucket only).
- **Library code now enforces `ConfigureAwait(false)`** via a `src/.editorconfig` CA2007 rule (applied across all production projects), so awaits don't capture the caller's synchronization context.

### Removed

- **`MemoryDecayOptions.EnableAutoPrune`** — a documented-but-unread option whose premise (auto-prune during extraction) belongs with the broader decay/forgetting work, not a settable flag that did nothing. Pruning runs only when explicitly invoked.
- **`LongTermMemoryOptions.EnableEntityResolution`** (duplicated the working `ExtractionOptions.EntityResolution` switches), **`MemoryOptions.EnableAutoExtraction`** (Core extraction is explicit by design), and **`MemoryDecayOptions.MaxMemoriesPerSession`** (long-term nodes are cross-session and carry no `session_id`, so a per-session cap couldn't be coherently enforced).

## [0.1.0-preview.3] - 2026-06-14

### Added

- **`IWritableMemoryOwnerContext.BeginOwnerScope(userId)` — host-facing ambient owner scope.** A small `IDisposable` that sets the ambient memory owner (IC8) for the current async flow and restores it on dispose. This is the reliable way to make the LLM-invokable MAF facade tools (`search_memory` / `remember_*`) owner-scoped: because the owner context is `AsyncLocal`-backed, a value set in an *enclosing* scope flows down into the awaited agent run and its tool calls — `using (ownerContext.BeginOwnerScope(userId)) await agent.RunAsync(...)`. (The MAF providers set the owner per turn, but a value set inside their awaited pre-run hook does not propagate back to the framework's later tool calls under the AsyncLocal-singleton default — so the host scope is the correct closure; see `docs/reviews/review-2026-06-13-cycle3.md` finding #4.) Unit-tested end-to-end (flows into nested async work, nested scopes restore the outer owner, restored on dispose).

### Fixed

- **Cycle-6 review fixes (Enrichment HTTP timeouts + samples).** Deep review of the Enrichment clients and the samples (`docs/reviews/review-2026-06-13-cycle6.md`); 17 candidates → 4 confirmed. (1) **Timeout masking (Medium):** an `HttpClient.Timeout` surfaces as a `TaskCanceledException` with the caller's token *not* cancelled, so the `when (ct.IsCancellationRequested)` filter missed it and a timeout was logged as a generic failure — Nominatim/Wikimedia now have a distinct timeout branch (graceful `null`, clearer log). (2) **Diffbot timeout (Medium):** Diffbot returned a terminal `Error` on timeout, which the background queue counted as success (skipping retry) and the cache stored (suppressing re-enrichment) — a timeout is now thrown as transient so the queue retries and nothing is cached. (3) **DQL escaping (Low):** Diffbot now backslash-escapes quotes in entity names so a name like `John "Jack" Doe` doesn't build a malformed query that silently returns nothing. (4) **Sample host disposal (Low):** six samples never disposed the host (leaking the async-only Neo4j driver factory in copy-pasted long-running services) and `AspireDemo.DemoApp` disposed it *synchronously* (which throws over the async-only disposable) — all now use `await using` host disposal. Covered by new/updated tests; full unit suite green (2475).

- **Cycle-5 review fixes (GraphRAG retrieval + MCP + assembler correctness).** Adversarial review of unreviewed correctness surface (`docs/reviews/review-2026-06-13-cycle5.md`); 14 candidates → 6 confirmed. (1) **MCP cross-owner read (High):** `memory_get_conversation` had no owner scope, so a multi-tenant client could read another owner's messages by passing their (guessable/enumerable) conversation id — now takes an optional `userId` and denies unless the conversation is owned by that user or un-attributed; (2) **fulltext Lucene escaping (Medium):** the raw fulltext-query path (`filterStopWords = false`, the Hybrid default) bound user text straight into the Lucene parser, so an ordinary query like `C++ vs Rust: faster?` threw an unhandled parse error or silently altered recall — now escaped via a new `LuceneQueryEscaper` (literal-text matching); (3) **MCP cross-owner enumeration (Medium):** `memory_list_sessions` likewise gained an optional `userId` filter; (4) **hybrid ranking (Low):** the Hybrid retriever compared raw cosine `[0,1]` against unbounded BM25 scores (letting keyword frequency dominate semantic relevance) — replaced with scale-free **Reciprocal Rank Fusion** (this also makes the `architecture.md` "RRF fusion" claim true); (5) **truncation (Low):** proportional GraphRAG truncation no longer splits a UTF-16 surrogate pair (emoji); (6) **input hygiene (Low):** `limit`/`offset`/`maxTokens` are clamped across the MCP resources/tools (a negative `SKIP`/`LIMIT` is a Neo4j error; a huge `limit` is a resource-exhaustion vector). Covered by new tests; full unit suite green (2472).

- **Cycle-4 review fixes (peripheral packages: CLI/SK/Observability).** Adversarial review of the previously-unreviewed surface (`docs/reviews/review-2026-06-13-cycle4.md`); 36 candidates → 6 confirmed. (1) **CLI exit codes (High):** `agentmemory` disposed its host with synchronous `using`, but the Neo4j driver factory is an `IAsyncDisposable`-only singleton — a sync `ServiceProvider.Dispose()` over it **throws**, which the top-level `catch` turned into `error: …` + **exit code 1 on every successful command** (breaking any CI/script checking `$?`). Fixed with `await using` / `CreateAsyncScope`. (2) **SK `recall` tool (Medium):** removed a dead `conversationId` parameter that did nothing (the recall pipeline has no conversation scoping) yet advertised "narrow recall scope" to the LLM and, sitting before `userId`, shadowed a positional owner id; `userId` is now the 3rd positional arg and reaches `RecallRequest.UserId`. (3) **Observability (Low):** `GenerateEmbeddingsBatchAsync` is now `async`/`await` so its trace span spans the actual work instead of closing at ~0ms; and the `extract_from_session`/`extract_from_conversation` spans now carry a `memory.user_id` tag for owner correlation. Covered by new tests (`Neo4jDriverFactoryDisposalTests`, plus observability + SK additions).

- **Cycle-3 review fixes (core/extraction/adapters durability + isolation).** Seven issues from an adversarial review of the older/core code (`docs/reviews/review-2026-06-13-cycle3.md`): (1) the semantic entity matcher no longer throws when an embedding generation transiently fails (returns empty) — it now skips semantic matching instead of letting the exception silently drop the entity **and every relationship referencing it**; (2) failed embeddings are no longer persisted as zero-length `[]` vectors that are un-searchable *and* invisible to the `embedding IS NULL` back-fill — every repository write now requires `Length > 0` (else leaves `embedding` NULL and re-queueable), and `UpdateEmbeddingAsync` skips empty arrays; (3) retroactive **session** extraction (`ExtractFromSessionAsync`) no longer silently caps at 100 messages (`MaxMessagesPerQuery`) and drop the oldest — a new uncapped, chronological `GetAllSessionMessagesAsync` is used; (4) the MAF context/chat-history providers now push the turn's `userId` into the ambient `IMemoryOwnerContext` so the LLM-invokable facade tools (`search_memory`/`remember_*`) can be owner-scoped instead of running unscoped *(note: the AsyncLocal-singleton default still requires the host to establish the owner context around the run for the value to reach tool calls — see the review doc)*; (5) the MAF chat-history surfaces (`Neo4jChatHistoryProvider`, `Neo4jChatMessageStore`, `Neo4jMicrosoftMemoryFacade`) now feed conversation history **chronologically** (oldest-first) instead of reversed; (6) MCP `memory_export_graph` / `memory_find_duplicates` now query the real schema property names (`session_id`, `id`) instead of the non-existent `sessionId`/`entityId`, which had made session-scoped exports return nothing and endpoint ids null. All covered by new/updated unit tests.

### Added

- **`AgentMemory.Analytics` — optional Neo4j GDS analytics (new package).** Opt-in PageRank + Louvain community detection over the entity `RELATED_TO` graph: `IMemoryPageRankService.RankEntitiesAsync` surfaces the most graph-important entities (memory importance), and `IMemoryCommunityService.DetectCommunitiesAsync` clusters entities into topics. Both run over a transient, **owner-scoped** Cypher projection (a relationship is projected only when *both* endpoints are in scope, so the analysis never crosses the R1 owner boundary; only live, non-invalidated entities are included) and clean up the projection afterwards. **Graceful degradation:** if the GDS plugin isn't installed (it's not bundled with Neo4j Community Edition), `IGdsAvailability` detects its absence and the services return empty rather than throwing — so it's safe to register unconditionally. DI: `AddGdsMemoryAnalytics()` (requires `AddNeo4jAgentMemory()`). The package is **not** part of the `AgentMemory` meta-package (separate, opt-in install). Verified by unit tests (query shape, graceful no-op, DI) and live integration tests against a real GDS-enabled Neo4j (PageRank ranks a hub highest; scoped projections exclude other owners; community detection separates disconnected owners).

- **Public invalidate/supersede surface (completes D5/D7).** The non-destructive soft-invalidate (D5) and supersession (D7) writers, previously only on the repositories, are now reachable through the public API. New on `ILongTermMemoryService`: `InvalidateFactAsync` / `InvalidateEntityAsync` / `InvalidatePreferenceAsync` and `SupersedeFactAsync` / `SupersedePreferenceAsync` (owner-scoped via `MemoryScope`, thin delegations to the repos). New `agentmemory` CLI verbs: `invalidate --type <fact|entity|preference> --id <id> [--owner <id>]` and `supersede --type <fact|preference> --loser <id> --winner <id> [--owner <id>]`. New MCP tools: `memory_invalidate` and `memory_supersede` (owner-scoped via `userId`). All non-destructive (kept + as-of-recallable) and R1 owner-scoped. Unit-tested at every layer (service delegation, CLI routing/exit codes, MCP routing/scoping); the underlying repo writers already have live-Neo4j coverage from D5/D7.

## [0.1.0-preview.2] - 2026-06-13

### Added

- **Schema-parity compatibility kit (TCK) — reusable component + CLI self-check + regression test.** A versioned, drop-in verifier that proves the .NET schema stays compatible with upstream `neo4j-agent-memory`. The frozen upstream `schema.json` snapshots ship as embedded resources (`UpstreamSchemaRegistry`, keyed by version — currently v0.5.0); `SchemaParityVerifier` reflects the live `SchemaConstants` (`DotNetSchema`) and compares labels, relationship types, and property names against a snapshot under a documented divergence `SchemaParityPolicy`, returning a `SchemaParityReport` (breaks vs. intentional divergences). Three surfaces over one engine: (1) a **CLI self-verification** — `agentmemory schema-parity [--upstream-version <v>]` (no Neo4j needed; exit 1 on a break; CI-friendly); (2) a **reusable library component** (`AgentMemory.Neo4j.Schema.Parity`); (3) a **regression test** that asserts current compatibility *and* that the verifier catches each drift class (dropped label, renamed property, undocumented .NET-only type, upstream catching up to a .NET superset). Adding a new upstream version is a drop-in: embed its `schema.json` and register a policy. v0.5.0 result: COMPATIBLE with 8 documented divergences (the `owner_id`/`owner_key`/`invalidated_at` supersets, the `HAS_FACT`/`HAS_PREFERENCE`/`IN_SESSION` extensions, and the `User`/`MemoryReadAudit` omissions).
- **R2 — owner-scoped `ListTracesAsync`/`ListBySessionAsync` (last R1 read gap).** A `session_id` is not a private random handle (it can be shared or guessable), so listing a session's reasoning traces is now owner-scopeable: `IReasoningMemoryService.ListTracesAsync` and `IReasoningTraceRepository.ListBySessionAsync` take an optional `MemoryScope` and, when scoped, return only the owner's own (and optionally shared) traces — never another owner's — mirroring the Fact/Entity/Preference/trace-search R1 pattern. Verified by live-Neo4j tests (alice and bob with traces in the *same* session; alice's scoped list excludes bob's). Relationship and ReasoningTrace owner-*writes* were already complete; this closes the remaining list-level read leak. ReasoningStep/ToolCall reads stay by-parent-handle (reachable only via a random trace/step id obtained through a scoped search — the same exemption as every `GetByIdAsync`), now documented as a deliberate decision.
- **Contradiction → supersession + non-destructive consolidation (D7).** New supersession writers `IFactRepository.SupersedeAsync(loser, winner, scope)` and `IPreferenceRepository.SupersedeAsync(loser, winner, scope)` close a loser **non-destructively** — stamp `invalidated_at` (and, for facts, `valid_until`) so it drops from live recall but is kept and stays visible to as-of recall before supersession — and link `(loser)-[:SUPERSEDED_BY]->(winner)` (new `SchemaConstants.RelationshipTypes.SupersededBy`; mirrors upstream `supersede_preference`). The detect-only `IConflictDetectionService` gains an **opt-in** `ResolveFactContradictionsAsync` that resolves each contradiction group by keeping the highest-confidence assertion and superseding the rest (R1 owner-scoped; detection stays the non-mutating default). The duplicate-preference collapse (`ConsolidationQueries.RemoveDuplicatePreferences`, used by `agentmemory consolidate`) is now **non-destructive** — older duplicates are soft-invalidated and linked `:SUPERSEDED_BY` to the survivor instead of `DETACH DELETE`d, and the pass is idempotent (already-invalidated rows are excluded from grouping). All supersession is owner-scoped (both endpoints must belong to the owner) and idempotent (`coalesce` + `MERGE`). This closes the second destructive path flagged in `docs/bitemporal-memory-assessment.md` — forgetting is now fully reversible. Verified by unit tests (Supersede/dedup Cypher shape, owner scoping) + live-Neo4j integration (supersede drops loser from live recall but keeps it as-of-before and links the winner; conflict resolution keeps the highest-confidence fact and respects owner isolation; non-destructive dedup is idempotent). Design: `docs/bitemporal-memory-assessment.md §8`, plan `docs/Memory_Review_and_Implementation_Plan.md §II.8`.
- **Bitemporal two-clock recall (D6).** Point-in-time recall now spans **two independent clocks**: the **valid-time** clock (`validAsOf` — "what was true in the world", bounding a fact's `valid_from`/`valid_until`) and the **transaction-time** clock (`systemAsOf` — "what the system had recorded", bounding every record's `created_at`/`invalidated_at`). New overloads `IMemoryRecall.RecallAsOfAsync(request, validAsOf, systemAsOf, …)` and `IMemoryContextAssembler.AssembleContextAsOfAsync(request, validAsOf, systemAsOf, …)` let you ask *"what was true at T1, as we believed it at T2"* — reproducing a past decision or auditing a belief before a later correction. The existing single-`asOf` overloads **delegate with both clocks equal**, so existing callers are byte-for-byte unchanged. Clock mapping: facts observe both clocks; messages, entities, preferences, and reasoning traces (no valid-time window) observe only `systemAsOf`. Builds on the D5 `invalidated_at` writer; `IFactRepository.SearchByVectorAsOfAsync` already carried `systemAsOf` — D6 surfaces it through the service + assembler. Verified by unit tests (both clocks propagate distinctly; assembler clock mapping) + a live-Neo4j test pinning all four timestamps and proving each clock filters independently of the other. Design: `docs/bitemporal-memory-assessment.md §8`, plan `docs/Memory_Review_and_Implementation_Plan.md §II.8`.
- **Per-request query-intent presets (D3).** `RecallOptions.Intent` (`RankingIntent.Default`/`Latest`/`Analog`) re-weights a single recall over the configured `MemoryRankingOptions`: `Latest` raises recency (favour fresh), `Analog` zeroes recency so structurally/semantically similar — and possibly *old* — precedents surface (case-based retrieval), `Default` is unchanged. Threaded via a new ambient `IMemoryRankingContext` (AsyncLocal, mirroring the owner/store contexts) that the context assembler publishes per-recall and the long-term repositories read — **no change to `ILongTermMemoryService` or the repository interfaces**. Verified by unit tests (`ForIntent` math, assembler publish-then-reset) + a live-Neo4j test (Latest promotes a fresh memory; Analog keeps the most-similar one on top even over a recency-heavy config).
- **Non-destructive decay + transaction-time clock (D5 + D4) — forgetting is now reversible by default.** New `invalidated_at` transaction-time axis (`SchemaConstants.Properties.InvalidatedAt`): live recall (`SearchByVector` for Fact/Entity/Preference) now excludes soft-invalidated nodes (a no-op for existing data — nothing has it set), while as-of recall keeps them for times *before* invalidation. New owner-scoped `InvalidateAsync` writers on the Fact/Entity/Preference repositories (idempotent `coalesce`; R1-scoped). **Decay pruning is now non-destructive by default** (`MemoryDecayOptions.NonDestructive = true`): low-score nodes are soft-invalidated (kept, recoverable, auditable, dropped from live recall) instead of `DETACH DELETE`d — set `NonDestructive=false` for an explicit hard purge (storage reclamation / GDPR). The non-destructive prune is idempotent (skips already-invalidated nodes). Verified by unit tests + live-Neo4j integration (invalidate hides from live recall but stays as-of-recallable; prune soft-invalidates by default, hard-deletes when opted in; both owner-scoped). This removes the irreversible-deletion behavior flagged as the highest-risk item in `docs/bitemporal-memory-assessment.md`.
- **Retrieval ranking — recency re-ranker (D1) + structural hop-decay (D2), opt-in and schema-neutral.** New `MemoryRankingOptions` (`MemoryOptions.Ranking`) with a `MemoryProfile` capability tier (`Parity` → `Enhanced` → `Bitemporal`) — a "start at parity, dial up" switch. **D1:** when `RecencyWeight > 0`, long-term vector recall (`Fact`/`Entity`/`Preference` `SearchByVector`) blends the already-computed ACT-R retention score (`confidence·e^(−λ·daysSinceAccess) + boost·access`, clamped to [0,1]) into ranking: `(1−w)·vectorScore + w·retentionScore`. **D2:** when `StructuralDecayGamma < 1`, GraphRAG `Graph`-mode traversal scores a neighbour at `h` hops as `seedScore·γ^h` (the previously-discarded hop distance). Both default **off** (`MemoryProfile.Parity` ⇒ weight 0 / γ 1.0) ⇒ byte-for-byte today's semantic-only ranking, and add **no** node property, label, index, or migration — so a profile can be raised over an existing (or upstream-parity-seeded) graph with no schema change. Verified by unit tests (query shape, profile/clamp) and live-Neo4j integration tests (recency reorders a stale top-similarity hit below a fresh one; γ halves a 1-hop neighbour's score). Design: `docs/decay-improvement-proposal.md §11`, plan `docs/Memory_Review_and_Implementation_Plan.md §II.8`.

## [0.1.0-preview.1] - 2026-06-06

First public preview release. This is a pre-release; public APIs may still change before 1.0.
NuGet package IDs are permanent once published.

### Added

#### Packages

- **`AgentMemory.Abstractions`** — Domain models (31 types across 3 memory tiers), service interfaces (`IMemoryService`, `IShortTermMemoryService`, `ILongTermMemoryService`, `IReasoningMemoryService`, `IMemoryContextAssembler`, `IMemoryExtractionPipeline`, `IEntityResolver`, and more), repository interfaces, and configuration options. Zero external dependencies except `Microsoft.Extensions.AI.Abstractions`.
- **`AgentMemory.Core`** — Memory service implementations, extraction pipeline (`ExtractionStage` → `PersistenceStage`), entity resolution chain (Exact → Fuzzy → Semantic → CreateNew), context assembler with token-budget enforcement, memory decay service (`MemoryDecayService` with configurable half-life), stub implementations for testing.
- **`AgentMemory.Neo4j`** — Neo4j repository implementations for all 9 domain repositories, centralised Cypher constants (145 in 14 domain files), schema bootstrapper and migration runner with versioned `.cypher` files, GraphRAG retrieval layer (Vector, Fulltext, Hybrid, Graph) internalized from `neo4j-maf-provider`. DI: `AddNeo4jAgentMemory()`.
- **`AgentMemory.Extraction.Llm`** — LLM-driven entity, fact, preference, and relationship extractors using `IChatClient` from `Microsoft.Extensions.AI`. DI: `AddLlmExtraction()`.
- **`AgentMemory.Extraction.AzureLanguage`** — Azure Text Analytics extractors for named entity recognition, fact extraction, and PII detection. DI: `AddAzureLanguageExtraction()`.
- **`AgentMemory.AgentFramework`** — Microsoft Agent Framework adapter: `Neo4jMemoryContextProvider` (`IContextProvider`), `Neo4jChatMessageStore`, `Neo4jMicrosoftMemoryFacade`, `MemoryToolFactory` (6 `AIFunction` tools), `AgentTraceRecorder`. DI: `AddAgentMemoryFramework()`.
- **`AgentMemory.SemanticKernel`** — Semantic Kernel adapter: memory plugin, text search, native SK DI integration. DI: `AddAgentMemorySemanticKernel()`.
- **`AgentMemory.Enrichment`** — Nominatim geocoding service and Wikimedia entity enrichment, both with caching and rate limiting. DI: `AddEnrichment()`.
- **`AgentMemory.Observability`** — OpenTelemetry decorator pattern wrapping `IMemoryService` and `IGraphRagContextSource` with distributed tracing spans and metrics. DI: `AddAgentMemoryObservability()`.
- **`AgentMemory.McpServer`** — MCP server with 21 tools, 6 resources (`memory://conversations`, `memory://entities`, `memory://preferences`, `memory://context/{sessionId}`, `memory://status`, `memory://schema`), and 3 prompts. Supports stdio and HTTP transports. DI: `AddAgentMemoryMcpTools()`.
- **`AgentMemory`** — Convenience meta-package bundling `Abstractions` + `Core` + `Neo4j` + `Extraction.Llm` + `Observability` + `Enrichment` + `Extraction.AzureLanguage` (7 project references; pulls their transitive deps, e.g. OpenTelemetry and Azure.AI.TextAnalytics). Single install for the most common use case.

#### Memory capabilities

- **Short-term memory** — session-scoped conversation history with participant tracking, recent message recall, semantic vector search, batch add
- **Long-term memory** — entities with canonical names, aliases, and dynamic labels; facts as SPO triples with confidence and validity periods; preferences by category; relationships between entities; all backed by vector and fulltext search
- **Reasoning memory** — reasoning traces from agent chains, steps (thought/action/observation), tool call recording with status and outcomes, similar-trace retrieval
- **Memory decay (scoring + pruning)** — exponential decay-score formula (`confidence × exp(−λ×days) + boost×access`) with configurable half-life, access-tracking, and server-side prune. The Neo4j adapter (`Neo4jMemoryDecayService`) runs the decay Cypher and is wired by default (it `Replace`s the portable Core no-op). Pruning is **owner-scoped**: `PruneExpiredMemoriesAsync(MemoryScope? scope)` deletes the owner's own low-score nodes only (never another owner's, never shared/global); a null scope prunes globally (admin). Exposed via `agentmemory decay [--owner <id>]`.
- **Temporal recall** — `RecallAsOfAsync` and point-in-time snapshot queries across all memory tiers using native Neo4j `datetime()` comparisons
- **Context assembly** — multi-tier recall with configurable token budget, truncation strategies, and blending modes
- **Metadata filtering** — `MetadataFilterBuilder` with `$eq`, `$ne`, `$contains`, `$in`, `$exists` operators
- **Session ID strategies** — `PerConversation`, `PerDay`, and `PersistentPerUser` via `ISessionIdGenerator`

#### Multi-user & multi-store isolation

- **Multi-user memory isolation (R1).** Memories now carry an optional `owner_id` so a single store can
  hold per-user memory alongside shared/global memory. Reads are scoped through **`MemoryScope`**
  (`{ string? OwnerId, bool IncludeShared = true }`): `owner_id = $ownerId OR (includeShared AND owner_id
  IS NULL)`. A `null` owner means shared/global (the prior behaviour), so existing single-tenant callers
  are unaffected. Facts additionally carry an `owner_key = coalesce(owner_id, '*')` sentinel that is part
  of the Fact MERGE key, so the same SPO triple asserted by different owners stays distinct. Vector-index
  reads over-fetch (topK × 5, floor 50) and post-filter by owner to avoid per-owner starvation. Every
  read/write surface — short-term, long-term (entities, facts, preferences, relationships), reasoning
  traces/steps, temporal recall, and all four retrievers — is owner-aware.
- **Ambient owner context (`IMemoryOwnerContext` / `IWritableMemoryOwnerContext`).** `AsyncLocal`-backed
  `DefaultMemoryOwnerContext` lets adapters set the current user once per request/agent flow so the
  LLM-invokable facade tools scope by owner **without trusting the model** to pass an id. Safe to register
  as a singleton (the value flows per async context, not process-wide).
- **Multi-store / application isolation (R1b).** `MemoryStorageStrategy` (`SharedDatabase` |
  `DatabasePerApplication`) plus `IMemoryStoreContext` / `IMemoryStoreProvisioner` map an `ApplicationId`
  to a Neo4j database, with an `AsyncLocal`-backed `DefaultMemoryStoreContext` ambient. Defaults to
  `SharedDatabase` inheriting `Neo4jOptions.Database`, so existing deployments are unchanged.

#### Consolidation, dedup & extraction

- **Dedup-on-create for facts and preferences.** New `LongTermMemoryOptions`
  (`DeduplicateOnCreate = true`, `DeduplicationSimilarityThreshold = 0.95`, `DeduplicationConfidenceBump
  = 0.05`): on add, a near-duplicate (same subject/predicate/owner for facts; same category/owner for
  preferences, above the similarity threshold) is updated in place with a confidence bump instead of
  creating a second node.
- **Consolidation / hygiene service (`IConsolidationService`).** Opt-in maintenance pass
  (`ConsolidationOptions`, `DryRun = true` by default) that archives expired conversations, removes
  duplicate preferences, and reports duplicate entities and over-long reasoning traces, emitting a
  `ConsolidationReport` and recording each run. Backed by migration `0004_consolidation.cypher`.
- **Conflict / contradiction detection (`IConflictDetectionService`).** Detect-only (never mutates):
  finds fact contradictions — same subject + predicate within an owner scope asserting ≥2 distinct
  objects — grouped per owner so it respects R1 isolation, with an optional confidence gate. Pairs with
  the consolidation service for the memory-hygiene story. Exposed via the `agentmemory conflicts` CLI command.
- **Streaming (chunked) extraction is DI-registered** (`IStreamingExtractor`). It is a standalone
  text → chunks → entities helper and does **not** persist; callers persist its output through their
  own ingestion path (where owner stamping applies). A built-in streaming persistence path is not
  yet wired.
- **`Conversation.Archived` reads back.** The consolidation pass sets `archived` on expired
  conversations; the domain model and `Neo4jConversationRepository` mapping now surface it (archival
  remains a consolidation-only write, not an upsert). `ConsolidationRun` is now declared in
  `SchemaConstants.NodeLabels` for parity with the Cypher that creates it.
- **MCP `memory_add_fact` accepts `category` and `metadata`.** The tool now surfaces the `Fact.Category`
  and `Fact.Metadata` fields (metadata as a JSON-object string) that were previously dropped.

#### Operational safety

- **Vector-index dimension validation at bootstrap.** Schema bootstrap (and per-application store
  provisioning) verifies every existing Neo4j vector index was created with the configured
  `Neo4jOptions.EmbeddingDimensions`, throwing `EmbeddingDimensionMismatchException` (which lists each
  offending index) when they differ. Because `CREATE VECTOR INDEX ... IF NOT EXISTS` never alters an
  existing index, switching embedding models would otherwise produce an opaque query-time failure; this
  is a fail-fast guard. Opt out via `Neo4jOptions.ValidateVectorIndexDimensions = false` (default `true`).

#### Reasoning provenance

- **`:TOUCHED` reasoning-audit edges.** `IReasoningMemoryService.RecordTouchedEntitiesAsync` /
  `GetTouchedEntitiesAsync` record and read which entities a reasoning step read or acted upon, as
  `(:ReasoningStep)-[:TOUCHED]->(:Entity)` edges (a `recorded_at` timestamp is stamped on create).
  Linking is by entity id to **existing** entities (it never creates entities, preserving the
  resolution/dedup pipeline), is idempotent, and silently skips ids that do not resolve. Ports the
  upstream `(:ReasoningStep)-[:TOUCHED]->(:Entity)` provenance edge (neo4j-labs/agent-memory PR #113).
- **Point-in-time reasoning-trace recall.** `IReasoningMemoryService.SearchSimilarTracesAsOfAsync` and
  `IReasoningTraceRepository.SearchByTaskVectorAsOfAsync` restrict task-vector search to traces that had
  started at or before the as-of instant, and `MemoryContextAssembler.AssembleContextAsOfAsync` now
  includes reasoning traces (previously omitted) — completing temporal recall across all memory tiers.

#### Entity auditability & feedback

- **`memory_get_entity_provenance` MCP tool.** Surfaces the (already-implemented) `EntityProvenance` —
  the source messages an entity was extracted from (with span/confidence) and the extractors that
  produced it — for auditability.
- **`Entity.UpdatedAtUtc` reads back.** Entity nodes already stamped `updated_at` on modification; the
  domain model and `Neo4jEntityRepository` mapping now surface it (last-modified semantics — null until
  first update), exposed on `memory_get_entity`.
- **Entity feedback.** `ILongTermMemoryService.RecordEntityFeedbackAsync` (and the
  `memory_record_entity_feedback` MCP tool) nudge an entity's confidence — positive reinforces, negative
  penalizes — clamped to [0,1], with the magnitude configurable via
  `LongTermMemoryOptions.FeedbackConfidenceDelta` (default 0.1). Owner-scoped (R1): with a `userId`/scope
  it only affects the user's own or shared entities, never another user's private entity.

#### Operational tooling

- **`agentmemory` CLI** (`tools/AgentMemory.Cli`) — an operations command-line front end over the
  shipped maintenance services: `migrate` (apply Cypher migrations), `bootstrap` (create schema
  constraints/indexes), `consolidate [--apply]` (memory-hygiene pass, dry-run by default),
  `conflicts` (detect fact contradictions), and `decay [--owner <id>]` (prune decayed memories;
  owner-scoped, or global when omitted). Connection resolves from CLI options, `Neo4j:*`
  config, or `NEO4J_*` env vars. Built for CI/CD migrations, K8s init containers, and scheduled
  pruning. (Not a published NuGet package.)

#### Search and retrieval

- Vector similarity search across all memory layers (5 indexes + reasoning-step index)
- Fulltext BM25 search (3 indexes: message content, entity name, fact content)
- Hybrid retrieval (vector + BM25 combined with max-score merge)
- Graph multi-hop traversal (`RELATED_TO*1..2`) via `Neo4jGraphRagContextSource`
- Temporal point-in-time retrieval for entities, facts, and preferences

#### Graph schema

- 13 node labels, 11 uniqueness constraints
- 6 vector indexes, 3 fulltext indexes, 1 geospatial Point index, plus owner-scope and consolidation property indexes
- Versioned migration runner (`MigrationRunner`) with `.cypher` migration files

#### Testing

- Extensive unit test suite covering all packages including stub-based tests without external services
- Integration test suite using Testcontainers (disposable Neo4j 5 containers)
- Semantic Kernel adapter unit tests
- Cypher snapshot tests for query validation

### Changed

> The items below describe API shaping done before first publish.

- **`IMemoryService` split into role interfaces** (`AgentMemory.Abstractions`). Its members are now
  declared on three focused interfaces — `IMemoryRecall` (read), `IMemoryIngestion` (write), and
  `IMemoryMaintenance` (upkeep) — and `IMemoryService` composes all three
  (`IMemoryService : IMemoryRecall, IMemoryIngestion, IMemoryMaintenance`). Consumers of
  `IMemoryService` are source-compatible (all members remain available); new code can depend on a
  narrow role for ISP. DI binds all three roles to the same scoped instance.
- **`IEmbeddingOrchestrator` slimmed to two primitives** (`AgentMemory.Abstractions`). The interface
  now declares only `EmbedAsync(string)` and the new `EmbedBatchAsync(IReadOnlyList<string>)`. The
  six domain-specific methods (`EmbedEntityAsync`, `EmbedFactAsync`, `EmbedPreferenceAsync`,
  `EmbedMessageAsync`, `EmbedQueryAsync`, `EmbedTextAsync`) are preserved as **extension methods**
  in `EmbeddingOrchestratorExtensions` (same namespace), so call sites that `using
  AgentMemory.Abstractions.Services` are source-compatible. Code that *implements* or *mocks*
  `IEmbeddingOrchestrator` must now implement/mock `EmbedAsync`/`EmbedBatchAsync`.
- Renamed all NuGet packages from `Neo4j.AgentMemory.*` to `AgentMemory.*` to remove the implied Neo4j
  affiliation before first publish. C# namespaces updated accordingly across all 11 source packages, 3
  test projects, and 3 sample projects.
- **Retrieval blend modes are now enforced.** `RecallOptions.BlendMode` previously had no effect —
  every mode behaved like `Blended`. `MemoryContextAssembler` now honors it: `MemoryOnly` suppresses
  GraphRAG, `GraphRagOnly` suppresses the memory layers (and the query-embedding call), and
  `GraphRagOnly`/`GraphRagThenMemory` render GraphRAG context ahead of memory in both
  `MemoryContextFormatter` and the MAF context mapper. `MemoryContext` gains a `BlendMode` property
  (defaults to `Blended`, so existing output ordering is unchanged).
- **Microsoft Agent Framework (MAF) 1.9.0** (from 1.1.0) and `Microsoft.Extensions.AI.Abstractions`
  10.5.1 (from 10.4.1, the floor MAF 1.9.0 requires). The migration was source-compatible — no adapter
  code changes — see `docs/archive/maf-1.9.0-migration.md`.

### Fixed

- **Batch entity upsert now persists geospatial `location`.** `Neo4jEntityRepository.UpsertBatchAsync`
  set embeddings, labels, and provenance but silently dropped `Latitude`/`Longitude`, so entities
  created via the batch path had no `location` point and were invisible to `SearchByLocationAsync` /
  `SearchInBoundingBoxAsync` (single `UpsertAsync` already persisted it). The batch now writes the
  point for every entity with both coordinates, matching the single path. Covered by single + batch
  round-trip integration tests (model coords → read-back → spatial search) and batch unit tests.
- **Owner-scoped entity resolution (R1 isolation hardening — fixes a cross-owner write-path leak).**
  Entity resolution fetched its candidate set via an unscoped read, so when extracting for user A an
  incoming entity could exact/fuzzy/semantic-match onto user B's **private** entity and auto-merge into
  it (aliases/sources appended; the foreign node's `owner_id` then re-stamped at persistence). The
  resolution read is now owner-scoped: `MemoryScope?` flows through `IEntityResolver.ResolveEntityAsync` /
  `FindPotentialDuplicatesAsync`, the extraction stage, and `MemoryExtractionPipeline` (derived from
  `ExtractionRequest.UserId`), down to a new owner-conditional `IEntityRepository.GetByTypeAsync(…, scope)`.
  Shared/global entities (`owner_id IS NULL`) stay matchable by everyone; a null scope reproduces the
  prior single-tenant behavior. Proven by live cross-owner resolution-isolation tests.
- **Scope-optional hooks on dedup/name reads (R1).** `Neo4jEntityRepository.SearchByNameAsync`,
  `IEntityRepository.FindSimilarByEmbeddingAsync`, and `IFactRepository.FindByTripleAsync` gained an
  optional `MemoryScope` (default global) so a future user-facing wiring can confine them; the entity
  name search also fixes a latent precedence bug by parenthesizing the name/canonical-name OR. The
  remaining unscoped reads (by-id lookups, background embedding back-fill, and admin dedup/provenance
  surfaces) are intentionally global — documented inline, since the lookup key is itself an owned handle
  or the surface is operator-only.
- **MCP resources `memory://entities` and `memory://preferences` are now owner-scopable (R1).** Both
  listed every owner's nodes via raw Cypher with no owner filter and no user parameter — a cross-owner
  read leak (preference free-text is sensitive). They now accept an optional `userId` that confines the
  listing to that owner's plus shared rows; omitting it stays unscoped (admin/single-tenant), consistent
  with the MCP tools. `memory://status` stays global (aggregate counts only).
- **Cross-owner write/delete/merge denial (R1 isolation hardening).** `IEntityRepository.DeleteAsync` /
  `IFactRepository.DeleteAsync` / `IPreferenceRepository.DeleteAsync` / `ILongTermMemoryService.DeletePreferenceAsync`,
  `Neo4jEntityRepository.MergeEntitiesAsync`, and the spatial reads (`SearchByLocationAsync` /
  `SearchInBoundingBoxAsync`) now take an optional `MemoryScope`. When scoped, a delete only removes the
  owner's **own** node (never another owner's, and never shared/global data), a merge cannot cross the
  owner boundary, and spatial search can't enumerate another owner's locations. Previously these matched
  by id/coordinates with no owner check — a destructive multi-tenant gap. Unscoped (null) stays
  admin/global for back-compat. Covered by cross-owner integration tests.
- **The meta `AddNeo4jAgentMemory` is now self-sufficient.** It now registers default `IClock`
  (`SystemClock`) and `IIdGenerator` (`GuidIdGenerator`) via `TryAdd`, so consolidation, reasoning,
  the context assembler, and dedup resolve out of the box. Previously these were *registered* but not
  *resolvable* — every consumer (and every sample) had to register the two primitives by hand. Consumers
  can still override by registering their own first.
- **`DatabasePerApplication` provisioning now works.** `Neo4jMemoryStoreProvisioner` inlined the store
  database name into `CREATE DATABASE … IF NOT EXISTS WAIT` unquoted. The default `DatabasePrefix` is
  `mem-`, so every provisioned name contains a dash — which is a Cypher syntax error unquoted, breaking
  store provisioning for all real `DatabasePerApplication` users. The name is now backtick-quoted.
  (Caught by a new live Neo4j Enterprise integration test; previously only mock-tested.)
- **Memory-only DI now works.** Two `AddAgentMemoryCore` registrations failed at runtime for consumers
  that don't add the GraphRAG adapter: `MemoryContextAssembler` required `IGraphRagContextSource`
  (now resolved optionally via `GetService`), and `IMemoryExtractionPipeline` was registered by type
  despite an internal constructor (now registered via a factory).
- **`ReasoningStep.TimestampUtc` / `ToolCall.TimestampUtc` are now read back.** Both nodes are created
  with a server `timestamp` that was previously write-only from .NET; the domain records gained the
  property and the Neo4j mappers now populate it.
- **`Fact.Category` is now persisted and read back.** It was defined on the domain model and indexed
  (`fact_category`) but omitted from the upsert queries and mapping, so it was silently dropped on
  write and always returned `null`. `FactQueries.Upsert`/`UpsertBatch`, the repository parameters, and
  `MapToFact` now round-trip it (mirroring `Preference.Category`).
- **CI now builds and tests.** `.github/workflows/squad-ci.yml` was a placeholder that ran no
  commands; it now restores, builds, and runs unit + SemanticKernel tests plus the Testcontainers
  integration suite. Fixed `Directory.Build.props` so the src-only `TreatWarningsAsErrors` condition
  evaluates correctly on non-Windows CI runners, and tagged `Neo4jConnectivityTests` with
  `[Trait("Category", "Integration")]` so it no longer leaks into the unit-test filter.

---

[Unreleased]: https://github.com/joslat/agent-memory-dotnet/compare/v2.3.1...HEAD
[2.3.1]: https://github.com/joslat/agent-memory-dotnet/compare/v2.3.0...v2.3.1
[2.3.0]: https://github.com/joslat/agent-memory-dotnet/compare/v2.2.0...v2.3.0
[2.2.0]: https://github.com/joslat/agent-memory-dotnet/compare/v2.1.0...v2.2.0
[2.1.0]: https://github.com/joslat/agent-memory-dotnet/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/joslat/agent-memory-dotnet/compare/v1.9.0...v2.0.0
[1.0.1]: https://github.com/joslat/agent-memory-dotnet/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/joslat/agent-memory-dotnet/compare/v0.1.0-preview.4...v1.0.0
[0.1.0-preview.4]: https://github.com/joslat/agent-memory-dotnet/compare/v0.1.0-preview.3...v0.1.0-preview.4
[0.1.0-preview.3]: https://github.com/joslat/agent-memory-dotnet/compare/v0.1.0-preview.2...v0.1.0-preview.3
[0.1.0-preview.2]: https://github.com/joslat/agent-memory-dotnet/compare/v0.1.0-preview.1...v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/joslat/agent-memory-dotnet/releases/tag/v0.1.0-preview.1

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
