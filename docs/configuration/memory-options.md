# Memory options: dates, changes of mind, shared knowledge, relationships

The switches that decide what an agent sees about *when* something was true, whether it is still
true, whose it is, and how the people in it relate. Each was found and checked in simulated
conversations. Dates in the prompt and the shared-knowledge budget are on by default. Relationships
in recall are opt-in, and so are the switches that change what the extractor is asked to write,
because their effect depends on the model.

**All at once:** `MemoryOptions.CreateConversational()`, `LlmExtractionOptions.ApplyConversational()` and
`AgentFrameworkOptions.ApplyConversational()` switch on the options below that a conversational assistant needs, together
with strict owner isolation. See [getting-started §4.5](../getting-started.md#45-the-conversational-preset).
`MemoryOptions.CreateRecommended()` adds bitemporal changes, and its extraction and gate
halves the store-aware writer, the update judge and the retrieval gate: see
[getting-started §4.6](../getting-started.md#46-the-recommended-preset).

## Where each option lives

- `MemoryOptions` and its nested `Recall`, `Extraction` and `WorkingMemory`: the `configureMemory`
  lambda of `AddNeo4jAgentMemory`, or a `new MemoryOptions { ... }` (`Recall` is init-only, so set it
  with `RecallOptions.Default with { ... }`).
- `LlmExtractionOptions`: the `configureLlm` lambda of the meta-package `AddNeo4jAgentMemory`.
- `ContextFormatOptions`: `AgentFrameworkOptions.ContextFormat` in `AddAgentMemoryFramework`.
- `MemoryContextFormatterOptions` (Core) and `MemoryRecallSecurityOptions` (Semantic Kernel): the
  renderer of each surface.
- `Neo4jOptions`: the `configureNeo4j` lambda of `AddNeo4jAgentMemory`.

## The switches

| Option | Default | What it does |
|---|---|---|
| `ContextFormatOptions.IncludeDates` | `true` | Agent Framework renderer: a fact's dates at the precision they were stated (`(since 2024-03)`, `(until 2027-06)`, `(2024 to 2027)`), an event's day (`(on 2026-09-26)`), and the day of a recalled turn from another session (`[2026-09-20] …`). `false` renders without dates. |
| `MemoryContextFormatterOptions.IncludeDates` | `true` | The same rule in the Core formatter. |
| `MemoryRecallSecurityOptions.IncludeDates` | `true` | The same rule in the Semantic Kernel adapter. |
| `MemoryOptions.WorkingMemory.IncludeDates` | `true` | The same rule in the profile block ("about this user"). |
| `MemoryOptions.SharedRecallBudget` | `3` | Shared (owner-less) entities, facts and preferences get their own recall budget, searched separately from the owner's own rows, and render under a "shared knowledge, not about the user" label. `0` recalls no shared items; `null` keeps one budget for both and renders as before. |
| `RecallOptions.MaxRelationships` | `0` | How many live relationships touching the recalled entities to include, rendered `Rosa — best friend → Carmen`. `0` reads none. Live recall only. |
| `LlmExtractionOptions.TemporalValidity` | `TemporalValidityMode.Ignore` | `Extract` asks the model for validity dates where the conversation states them, at the precision stated, and for the day a one-off event happened (`Fact.OccurredOn`); each turn reaches the extractor with its timestamp. |
| `ExtractionOptions.SupersedeReplacedFacts` | `false` | A new value of a single-valued relation closes the one it replaces: every present-state form ("works for" replaces "works at"), a stated age, `favourite <thing>`, an entailed state ("moved to" a place → "lives in"), relationship edges. Only values that hold now replace or are replaced. |
| `ExtractionOptions.BitemporalChanges` | `false` | With `SupersedeReplacedFacts`, a closing says why. A **change** ("I moved to Madrid") ends the old value's valid time when the new one began (its stated start, else when it was said) and keeps it believed, so an as-of question about the past (`RecallAsOfAsync`, or a date in the question) still finds it; belief at an instant before the change was learned still sees it open. A marked **correction** withdraws belief and leaves valid time alone. Off: every closing is a retraction, and a past question read with today's belief loses the old value. Live recall is the same either way |
| `LlmExtractionOptions.CaptureEventCompanions` | `false` | Who an event was shared with is also written as its own fact ("user \| went hiking with \| Pedro", with the event's day), so "who was with me?" has an answer however the event itself is split. |
| `LlmExtractionOptions.MarkCorrections` | `false` | The extractor marks what a correction replaces ("actually Arcade Fire, not Radiohead"); with `SupersedeReplacedFacts`, the write closes the fact or preference it names. |
| `LlmExtractionOptions.OwnPreferencesOnly` | `false` | A preference is only the user's own stated taste; someone else's taste is a fact about them, and a request is not a preference. |
| `ExtractionOptions.ResolveUserToName` | `true` | Once the user's name is known, what they say about themselves is stored under that name, and no entity called "user" is created beside the person. |
| `ExtractionOptions.RenameOnCorrectedName` | `false` | When a correction replaces a name ("it's Priya, not Pruya"; "the cat is called Miso"), the entity with the old name merges into the one with the new name (old name kept as an alias) and the facts said about the old name are restated under the new one. Needs `SupersedeReplacedFacts`. |
| `LlmExtractionOptions.CaptureUserName` | `true` | Asks the extractor for a `user \| is named \| <name>` fact when the user states their name; `ResolveUserToName` reads it. |
| `LlmExtractionOptions.IgnoreQuestions` | `true` | A question states nothing, including what it takes for granted ("When did I move to Lyon?" is not stored as a move). |
| `MemoryOptions.WorkingMemory.RecentTopicsDays` | `0` | "Lately": the profile block ends with one line naming what the person talked about most in the last this-many days (`Lately (7 days): marathon (5 mentions), Ana (2 mentions)`), counted by the facts extracted from what the person said; never the person themselves. `MaxRecentTopics` (3) and `MinRecentTopicMentions` (2) shape it. `0` leaves the block as it was. |
| `MemoryOptions.Routing.Enabled` | `false` | The memory router chooses which kinds a recall reads, per question: a statement (no question, no request) reads nothing; a question reads facts and adds the graph (people, "who", names), preferences (tastes, suggestions) and the session's relevant messages (an episode of this conversation) when its words call for them. Restrict-only: a kind not chosen gets cap 0, a chosen kind keeps its configured cap; recent messages, traces and shared knowledge are not routed. The choice and the rule behind each kind are recorded on the route plan (`MemoryRoutePlan.Routed`). `Routing.Rules` adds rules (a kind of one's own included); `Routing.UseDefaultRules = false` drops the shipped ones. Off until it passes the accuracy guard. |
| `AgentFrameworkOptions.DeferQuestionTurns` | `false` | A turn in which the user only asks is not extracted on its own: it waits, marked on its stored message for its owner, and is extracted with the owner's next turn that tells something, in any session (or once `ExtractionOptions.MaxDeferredTurns`, 3, wait). Nothing is lost; asking to be reminded or to have something remembered is never held. Other hosts set `ExtractionRequest.DeferIfOnlyAsking`. |

Behaviour with no switch:

- A shared write (`ExtractionRequest.ShareWithEveryone`) stores no preferences: shared knowledge has
  no user, so nothing it states is the user's taste. Its facts are kept.
- An object the model repeated at the end of its predicate is stored once ("is a chef | chef" becomes
  "is a | chef").
- Entities carry `owner_key` (`"*"` when shared), so entity resolution seeks shared candidates by
  index; existing stores are backfilled at bootstrap. See [schema.md](../schema.md).
- A value said again after it was replaced starts a second period (its own fact), so the first period keeps its end
  and as-of recall of the time between is right; facts carry `period_key`, backfilled at bootstrap.
- A plan that has begun takes over from the value it was planned to replace in recall, at the recall's instant.

### Schema

| Option | Default | What it does |
|---|---|---|
| `Neo4jOptions.ApplyMigrationsOnBootstrap` | `true` | Schema bootstrap also applies the migration scripts: the base sequence, then each active schema extension's (identity's where evidence-based identity runs), each once per database. A script the database refuses is logged as an error and startup continues. Set `false` where an operator owns the schema and applies the scripts with `IMigrationRunner`. New in 2.3.0; before, nothing in the library ran them. |

### Newer Neo4j servers

| Option | Default | What it does |
|---|---|---|
| `Neo4jOptions.FilteredVectorIndexes` | `false` | Neo4j 2026.x and later: bootstrap creates owner-filtered vector indexes for facts and entities (the embedding, filtered on `owner_key`), and owner-scoped recall searches them, so an owner is never crowded out of a global top-K by other owners' rows. Refused at bootstrap on an older server. |
| `Neo4jOptions.ExactVectorScores` | `false` | The live vector searches of facts, entities and preferences, and identity's candidate search, score the index's candidates again with the exact cosine of their stored vectors. A vector index on Neo4j 5.23 and later quantizes its vectors by default, so its own score is approximate: up to 0.011 off on neo4j:5.26 in a 2,000-vector probe, and different between two builds of the same index. Near-equal memories can then swap places from run to run. The index still picks the candidates; only their scores and order change. Also on: whether a small owner's facts are scanned or searched through the index (`OwnerFirstVectorThreshold`) follows a fresh count at each search instead of the 30-second cached count, so the choice depends on the store alone, never on timing. Off, every query is unchanged. |

## Who's who: the identity switches (opt-in)

Evidence-based identity decides, per mention, which stored person, place or thing a name refers to (join one, create
one, or leave the doubt open), and keeps that decision with its reason so it can be revised. The switches below change
how far it links; all are off by default because each makes model calls and its effect depends on the model. Measured
on sealed who's-who conversations against five open-source memory systems (one chat model and one embedder for all):

| Option | Default | What it does |
|---|---|---|
| `MemoryOptions.Extraction.EntityResolution.Identity` (`IdentityResolutionOptions`) | on since 2.2 | Evidence-based identity. `ApplyConversationalPolicies()` applies the measured policy set. It includes the **contextual adjudicator**: when a mention has candidates that no rule settles, one model call reads the turn and the candidates and answers same, different or unsure (`MaxAdjudicationsPerIngestion`, 2 in the measured runs). |
| `LlmExtractionOptions.ApplyRecommended()` | — | Turns on the store-aware writer (`UseMemoryWriter`): one model call per turn that is shown the stored entities and may refer to one instead of creating a new one. Most joins come from its references and from the contextual adjudicator. |
| `LlmExtractionOptions.CaptureIdentityAliases` | `false` | Names a writer gives for a stored entity are kept as its aliases. |
| `LlmExtractionOptions.MemoryWriterEventIdentities` | `null` (off) | The writer gives events identities of their own, so later mentions of the same event can join it. |
| `IdentityResolutionOptions.OfferRefusedWriterReferences` | `false` | A reference the store-aware writer gave, turned away by a guard only because of its name, is offered to the contextual adjudicator instead of dropped. |
| `IdentityResolutionOptions.JoinExactNameThings` | `false` | A **thing** (type OBJECT) whose only candidate has its exact proper name and type joins it with no model call. Places and events are not joined this way: places failed the replay before code, and events made a wrong join on a paid check. |
| `IdentityResolutionOptions.FileFactsByNameWord` | `false` | For the store only. Each fact of a turn is also filed under the turn's identity decision whose name it says (a word of three letters or more of the decision's name, without a possessive's owner or the place it is in, that the fact holds and no other identity of the turn holds), kept on the fact apart from the bindings (`identity_name_filings`). No decision, binding or entity changes; recall, the writer and the reader do not read filings yet. Development data, not a claim (seven stored runs of conversations read many times): facts placed with an identity 59.0% to 75.1%, needed facts reachable from the asked identity 34.3% to 42.9% (paired), 3 of 1,453 filings contradicted by the answer key. The per-run floor of 70% was missed on six of 14 runs (64.7% to 69.8%); kept by the owner's decision. |
| `LlmExtractionOptions.MemoryWriterFullNameMentions` | `false` | A stored person's full name said in the turn counts as a mention of that person even when the writer gave no reference. |
| `LlmExtractionOptions.MemoryWriterGatedCandidates` | `false` | Links the guards refuse, and stored names the writer's reply is silent about, become candidates a reader decides by comparing the turn with each candidate's own bound facts; only its "same" links (match key `same by gated-reader`). A place the reader calls "same" is not linked and leaves no decision. More mentions linked, a few more wrong merges. |
| `LlmExtractionOptions.MemoryWriterUnresolvedMentions` | `false` | Keeps a record (`:UnresolvedMention`, linked from the turn's facts) of each mention no kept identity path confirms: an implied reference identity refused, or a name of the last message (its capitalised runs and the shown stored names it says whole) that fits stored entities while no decision of the turn covers it, with up to five fitting entities, best first. At most eight a turn. No model call; requests, decisions, entities, bindings and recall are unchanged. Event-identity mode with identity on and an owned write only. |
| `IdentityResolutionOptions.ReadUnresolvedMentions` | `false` | With `MemoryWriterUnresolvedMentions` and an identity adjudicator, each scanned record (a name of the message that fits stored entities and no decision of the turn covers) goes to the gated reader against its first fitting entity. Only the reader's own "same", under the type's policy, links it and leaves no record; a rule's join of the name is read like any candidate, and anything else keeps the record unchanged. Never a new entity. At most eight a turn and the reader's own budget. Development data, not a claim (a paired replay of the sealed who's-who v10 set with a real writer, 19 December 2026, v10 read four times): main-owner mentions right 209 to 227 of 558, wrong merges 5 to 5, mentions in a wrong merge 16 to 17, B-cubed F1 0.624 to 0.641; the other owner 99 to 111 of 274, no identity holding both owners' things; reader joins 89 to 103, none wrong. A first version that also kept rules' joins of scanned names made three more wrong merges. |
| `RecallOptions.NamesakeLineJudge` | `false` | Before recall returns, the recalled lines that say a name the question is about go, with up to two sentences each came from, to the registered identity adjudicator, which lists the lines about a different person or thing with the same name; only those are left out. It reads text only: it does not consult the stored identity decisions. One model call per question that names someone (in the v9 runs: median 604 ms, 95th percentile 1.4 s, 360 calls); any failure keeps the context as it was. On with no adjudicator registered, it logs one warning and does nothing. Since 12 December 2026 it also judges a question with a date in it, which recall answers as of that date (before, those lines were never judged). |
| `RecallOptions.NamesakeLineJudgeTurns` | `false` | With `NamesakeLineJudge` on, the judge is also shown the recalled conversation turns that say a name in play (the sentences that say it, at most 12 turns), and a turn it lists as about a different one is left out too. In the v9 runs, 28% of the namesake facts the judge left in reached the answer on turns and other lines it was not shown. Measured on the v6 recording (11 December 2026): recall returned no turns there, so it never fired; no gain or harm shown. Off, the judge is unchanged. |
| `RecallOptions.RelationshipsByBoundIdentity` | `false` | With `MaxRelationships` above zero, a recalled fact identity has placed (an identity binding, or ABOUT) brings its entity's connections by id, and its names are not looked up; a fact placed nowhere is looked up by its names as before. One read of the recalled facts' bound entities. Measured on the v6 recording (11 December 2026): it changed 9 prompts, none on a needed or a namesake fact; passed questions unchanged (28 of 42). |
| `RecallOptions.NamesakeLineJudgePreferences` | `true` | With `NamesakeLineJudge` on, the judge is also shown the recalled preferences that say a name in play, as "[category] text" with the sentence each was said in, after the facts and before the relationships (same call, same 40 lines); a preference it lists as about a different one is left out too. Without it, preference lines were the one kind of recalled line the judge never read. Development data, not a claim (a paired replay of the judge's calls over 168 stored questions of v6 and the already-read v9, 11 December 2026): questions passed 104 to 109, no needed fact lost, namesake facts on preference lines 7 to 0. On by default since 12 December 2026; on the fresh sealed set of that day it changed nothing (passed 48 and 48 of 84, no needed fact lost). Off, the judge asks what it asked before. |
| `RecallOptions.ContestedEvidenceEditor` | `false` | On a question that names a contested person (a name two or more stored people hold, or one whose same-name mention identity refused), the registered identity adjudicator is shown every recalled line and the owner's own sessions behind them, and writes the evidence for the question; its lines replace the recalled lines in one `evidence` block. One call on a routed question; any failure keeps the context. Live recall only. Measured offline on development stores; not yet validated on a fresh sealed set. |
| `RecallOptions.EvidenceEditorEveryQuestion` | `false` | With `ContestedEvidenceEditor` on, every question recall has lines for is edited, not only one naming a contested person (one call per question). Offline on 576 development questions: 450 to 457 passed against the routed editor. |
| `RecallOptions.EvidenceEditorNameHop` | `false` | With `ContestedEvidenceEditor` on, the editor is also shown the owner's sessions that say a stored name the recalled facts say and the question does not (at most 4 names and 6 sessions, newest first), so a question that reaches a person through another gets that person's own sessions. Offline with `EvidenceEditorEveryQuestion`: 457 to 480 passed, multi-hop questions 58 to 73 of 96; requests about 28% larger. |
| `RecallOptions.EvidenceEditorHopByQuestion` | `false` | With `EvidenceEditorNameHop` on, the hop's sessions are those whose best message saying a hop name also says most of the question's words (one fulltext query, ranked; the question's names and function words left out), not the newest. A name said in dozens of sessions otherwise shows only its newest few, and the one that answers the question is cut by date. A backend that cannot rank message text keeps the newest. Not yet measured end to end. |
| `RecallOptions.FactRerankPool` | unset (`null`), off | Opt-in. With an `IPassageRelevanceScorer` registered (the optional `AgentMemory.Reranking.Onnx` package) and this set above `MaxFacts`, the fact search fetches this many candidates at the same similarity floor, a local cross-encoder reads each with the question, and recall keeps `MaxFacts` of them, best first. `RecallOptions.DefaultFactRerankPool` (50) is the measured pool; pools of 80 and 100 found no more needed facts. Measured on a fresh sealed set (12 December 2026, 84 questions, with `NamesakeLineJudge` on): 7 more needed facts reached (126 to 133 of 158) and 7 more namesake facts shown (12 to 19), passed questions 48 to 47; it missed the bar for a default and is not claimed. Without the judge: passed 36 and 36, namesake facts +5. A scorer that fails, a spent latency budget, a question with no text or `ExpandFactsByPredicate` on keep the vector search's own top `MaxFacts`. The reranked order replaces the search's order for these facts, including a `RecallOptions.Intent` ranking; facts added by later recall stages (person and event details, connections) and fan-out legs are not reranked. A median 144 ms (p95 352 ms) for 50 facts on a laptop CPU; the first call loads the model (about 5.6 s). Questions with a date in them, answered as of that date, are reranked the same way. |
| `RecallOptions.FactSelectionReader` | `false`, off | Opt-in. With `FactRerankPool` set above `MaxFacts` and an identity adjudicator registered (the reader `NamesakeLineJudge` uses), the pooled facts go to that model with the question in one call, in place of the passage scorer. It lists the facts that help answer the question, most useful first, and the facts about a different person or thing that only shares a name. Recall keeps its picks, then fills to `MaxFacts` in the search's order, leaving the named ones out. `RecallOptions.DefaultFactSelectionPool` (60) is the measured pool: on recorded real-writer stores (development data) prompts passed went 46 to 60 of 84 and 24 to 30 of 42, with fewer namesake facts and none lost, and on a fresh sealed set 36 to 45 of 84, none lost (below); keep `NamesakeLineJudge` on, since the reader does not replace it. Off, no adjudicator, no pool, a spent latency budget, a failed call or a reply it cannot read: recall is exactly as without it. One model call per question. |
| `RecallOptions.FactSelectionPicksOnly` | `false`, off | Opt-in, with `FactSelectionReader` on. The facts are the reader's picks only, in its order, less those it also named as about another one, at most `MaxFacts`; recall does not fill the rest from the search's order. The reader picks about three facts a question and rarely a namesake's (5 of 134 pooled namesake facts on recorded real-writer stores), while the fill brought in almost all the namesake facts that reached failing prompts through the pool. Replayed on three recorded stores (210 prompts, development data, strategy iteration 376): prompts with a namesake's fact 34 to 19, prompts passed 149 to 156 (11 gained, 4 lost), prompts with every needed fact 162 to 153, prompts about 16% shorter. Not yet checked on a fresh sealed set. Person details and the other sections still add their own facts. A reply it cannot read, a failed call or a spent budget keeps the search's order; a readable reply with no picks recalls no facts. Off, or with the reader off: unchanged. |
| `RecallOptions.PastConversationMessages` | `0`, off | Opt-in, with `FactSelectionReader` on and an owner resolved for the recall. Recall searches this many of the owner's messages from their other conversations by the question's embedding, with the same visibility and dispute checks as the session search, and leaves out any message whose every recorded fact (`EXTRACTED_FROM`) has since been closed. One selection-reader call, made after the fact selection reader, picks at most three of the rest; they follow the session's relevant messages, and the line judge sees them as any recalled turn. Only conversations stamped with their owner are searched, so writes must run under the owner context (`IWritableMemoryOwnerContext`, as `MemoryOwnerScopingAgent` sets it); a host that passes the user only to `PersistAfterRunAsync` gets nothing from it. Replayed on three recorded real-writer stores (264 prompts, development data, strategy iteration 381): prompts passed 163 to 191 (28 gained, none lost), prompts with a namesake's or superseded fact 29 to 29; one more reader call, a median of about 0.47 s. Not yet checked on a fresh sealed set. A failed search or call, an unreadable reply or a spent latency budget adds nothing. `10` is the measured value. |
| `RecallOptions.PastMessagesWithheldWhenPartlyCorrected` | `false`, off | Opt-in, with `PastConversationMessages` on. A past message is also left out when any fact recorded from it has been closed, not only when every one was: it still states the value a later message corrected, and its facts that still hold reach recall as facts. Needs a search that knows each message's closed facts (`IOwnerPastMessageSearch.SearchOwnerPastMessageClosuresAsync`; the Neo4j message repository implements it); one that does not withholds nothing more. Off, recall makes no other search and is byte-identical. |
| `RecallOptions.PastMessagesKept` | `3` | With `PastConversationMessages` on: how many of the past-message reader's picks join the relevant messages, in its order (most useful first). A value below one keeps one. The reader's request does not depend on it, so 3 is recall exactly as before the option. On the recorded v13s store, a question needing four or more past values lost them to the cap of three 15 times (strategy iteration 399). |
| `RecallOptions.FactSelectionReferentLane` | `0`, off | Opt-in, with `FactSelectionReader` on and an owner resolved for the recall. Recall reads the owner's live facts about the owner (subject or object "user", "user's ...", or the name a stored naming fact gives), at most 220, beside the fact search, and one pick-only call through the same reader chooses the lines that say whom the question refers to. The capitalised words at the other end of those lines, the first of them, and the aliases of a stored entity of that name are that one's names. When the question holds none of them, this many of the owner's live facts naming them that the reader's pool lacks, the closest to the question, follow the pool's lines, with "about" telling the reader whom the question means; it chooses among both with the same cap. A pilot on recorded pools gained 22 prompts and lost 1 (strategy iteration 415). Cost when on: one more read and one more model call a question (about 5,500 input tokens with 220 lines), and when someone is found, a read of their names and their facts. Off, with no owner, a store that cannot read an owner's facts by name, a failed read or call, or an unreadable reply: recall is byte-identical. |
| `RecallOptions.FactSelectionRelationAnchor` | `false` | Opt-in, with `FactSelectionReader` on and an owner resolved for the recall. Recall reads the owner's relation lines beside the fact search: live facts with the owner at one end and a capitalised name at the other, and live facts with a name at both ends, among all the owner's live facts (one read, `IFactRepository.FindOwnerClosestAsync`, the closest to the question first, at most 1,000), each text once, the 220 closest to the question. One pick-only call through the same reader chooses the lines that say whom the question refers to, told to give the lines of every step when it reaches someone through another person ("my sister's husband"). There is no gate: a question that names them gets them too. For each picked line, the live facts bound by identity to the one its far end names, and the live facts naming that name (or its first word) when only one stored person holds it, that the reader's pool and the referent lane lack, the 10 closest to the question, 30 in all, follow the pool's and the lane's lines; "about" tells the reader whom the question means (these first, then the lane's). A store that cannot tell a line's entities leaves the unique-name rule alone; one that cannot read its people knows no name to be unique. A pilot on recorded pools and a library replay on five development stores passed their registered bars (+42 / −6 final prompts); an unseen sealed set decides the claim. Cost when on: two relation reads and one more model call a question (about 3,700 to 5,300 input tokens with 220 lines), and when someone is found, a read of their bindings, their people's names, their bound facts and their facts by name. Off, with no owner, a store that cannot read or rank an owner's facts (the default `FindOwnerClosestAsync` throws `NotSupportedException`), a failed read or call, or an unreadable reply: recall is byte-identical. |
| `RecallOptions.FactSelectionRelationEdges` | `false` | Opt-in, with `FactSelectionRelationAnchor` on. The relation anchor's lines also hold the owner's live connections, the relationships the writer stated ("A -[R]-> B"), which the store keeps as relationships and not as facts: after the fact lines, with their own cap (`RecallOptions.MaxRelationEdgeLines`, 100, the newest), each as "A r b" with the relation's words in lower case, each text once. A connection the anchor picks is offered to the fact reader itself, and it brings the facts of whom it names as a picked fact line does: the facts bound to its ends where the store linked them to entities, else the facts naming a name only one stored person holds. A question that reaches someone through another person ("my sister's husband") can then reach them when only a connection joins the two. Read through `ILongTermMemoryService.GetOwnerRelationshipsAsync` (Neo4j: linked relationships and, with identity on, the writer's unlinked relationship observations). On five development stores, paired within each run, prompts passed rose by 23 and fell by 3 (two-hop questions +19), with prompts holding forbidden content unchanged (strategy iteration 424); an unseen sealed set decides the claim. Cost when on: one read beside the fact search and up to 100 more lines in the anchor's input (5 to 13% more input tokens measured), no added model call. Off, with the anchor off, a store that cannot read an owner's connections or a failed read: recall is byte-identical. |
| `RecallOptions.FactSelectionDropsEntities` | `false`, off | Opt-in, with `FactSelectionReader` on. Once a readable reply has placed the reader's picks, the entities block (own and shared) leaves the context, as the last step on both recall paths; an unreadable reply, a failed call or a spent budget keep it. `WithMeasuredSelection()` turns it on. |
| `RecallOptions.FactSelectionPickCap` | `0`, off | Opt-in, with `FactSelectionReader` and `FactSelectionPicksOnly` on. Recall keeps up to this many of the reader's picks when it is above `MaxFacts`; at or below `MaxFacts`, or without picks-only, nothing changes. The reader chose those lines for the question, and before this they were cut at `MaxFacts` unseen. `WithMeasuredSelection()` sets 20 (30 Dec 2026, PICK-CAP). |
| `RecallOptions.ResolveContestedNames` | `false` | With person details on, a name the question says that two or more people hold, or that a role title alone borders ("Auntie Ana"), is resolved to one of them when the question's own words single that one out: a title that is one holder's other name, or a relation ("my sister Ana") that fits what exactly one confirmed holder (or one undecided pair) is known as. The chosen person's facts are added, and with `NamesakeLineJudge` the judge is told who is meant and which holders the relation rules out. Doubt leaves the name unresolved (no guess). One read when a contested name is said. Measured on the v6 recording (11 December 2026): of 11 questions with a contested name it resolved 1 (in 8 the question's words single no one out); passed questions unchanged. Not recommended. |

**Two profiles.** *Coverage* (recommended): the identity defaults above, the store-aware writer,
`CaptureIdentityAliases`, `MemoryWriterEventIdentities`, `OfferRefusedWriterReferences`, `JoinExactNameThings`,
`MemoryWriterFullNameMentions` and `MemoryWriterGatedCandidates`. *Strict*: the same without
`MemoryWriterGatedCandidates`; one wrong merge fewer a run, far fewer mentions linked. On the sealed who's-who v9
conversation (602 labelled mentions, two runs each), Coverage made 4.5 wrong merges a run and Strict 3.5, against 22.5
to 35.5 for the five other systems (labels that rest on a name); mentions under their one right identity were 30.1%
(Coverage), 20.4% (Strict) and 34.7% for the best other system, which links far more mentions (83% against our 50%
and 35%).

**Applying the Coverage profile in one call (opt-in).** `new IdentityResolutionOptions().ApplyCoverageProfile()` sets
the identity limits of the measured run (`Enabled` true, `MaxCandidates` 4, `MaxAdjudicationsPerIngestion` 2,
`AdjudicatorMaxOutputTokens` 1,024, `AdjudicationTimeout` 45 s), turns on `OfferRefusedWriterReferences` and
`JoinExactNameThings`, then calls `ApplyConversationalPolicies()`; `ApplyCoverageLimits()` sets only the limits.
`new LlmExtractionOptions().ApplyRecommended().ApplyIdentityCoverage()` turns on the writer half
(`CaptureIdentityAliases`, `MemoryWriterEventIdentities`, `MemoryWriterFullNameMentions`,
`MemoryWriterGatedCandidates`); set `MemoryWriterGatedCandidates` back to false afterwards for Strict. The scenario
tool's `--identity-profile` reads its values from these methods, so measured and shipped cannot drift.
`ConfirmPlacesAndThings`, `MemoryOptions.CreateRecommended()` and every default are unchanged. Not in the profile yet:
the recall options (the fact-reader stack is still being validated) and `NamesakeLineJudgePreferences`.

**Applying the measured fact-selection stack in one call (opt-in).** `options.Recall.WithMeasuredSelection()` returns
the recall options with `NamesakeLineJudge` on and `NamesakeLineJudgePreferences` off, `FactRerankPool` 60
(`RecallOptions.DefaultFactSelectionPool`), `FactSelectionReader` and `FactSelectionPicksOnly` on,
`PastConversationMessages` 10 with `PastMessagesWithheldWhenPartlyCorrected` on and `PastMessagesKept` 6,
`FactSelectionReferentLane` 0 (off), `FactSelectionRelationAnchor` and `FactSelectionRelationEdges` on,
`FactSelectionDropsEntities` on, `FactSelectionPickCap` 20, and `PersonDetails` and `EventDetails` off, so the facts block holds only what the reader
picked and no entities block follows it; every other value stays as set. Turning the
two detail steps off (24 Dec 2026, ONE-GATE) measured, on three sealed stores, +8 / -1 prompts and seven fewer prompts
carrying a wrong person's or a stale fact, with no needed fact lost and a quarter fewer fact lines. The scenario tool's
`S60PEWKLAEG` variant is the preset since then; `S60PEWKLAE` keeps the identity arm's detail steps, as the reads before
measured it, and `S60PEWKL` keeps the stack without the anchor and its connections.
**The referent lane left the preset (27 Dec 2026, LANE-OFF).** Until then the preset set `FactSelectionReferentLane` 10.
Asked again without the lane on two sealed stores (v21s, one written with each model, 200 prompts), the preset passed
the same 149 prompts, 2 gained and 2 lost, with the same 42 prompts carrying a wrong person's or a stale fact, no
namesake question lost and one multi-hop question lost. It makes one model call fewer per recall (about four instead of
five) and at least 31% less recall input. On v22n, the sealed set built around people who share a name (242 prompts),
it passed 200 against 201 with 21 such prompts against 20, the size of the difference two identical runs show there.
The lane stays an option; the scenario tool's `S60PEWKAEG` variant was the
preset from then until 28 Dec 2026, and the variants named with the lane (the `L`) keep it.
**The entities block leaves once the reader has chosen (28 Dec 2026, ENTITIES-AFTER-PICKS).** With
`FactSelectionDropsEntities` on, once a readable reply placed the reader's picks, the recalled entities (own and shared)
are left out of the context, as the last step, after the line judge and the evidence editor, which still read them; no
model request changes, and the relationship search still starts from the recalled entities. The entity search's list is
not filtered by the reader, and on the sealed sets it mostly added places and things whose names say a word of the
question. Counted on recorded sealed prompts, development (1,113) +9 / -1 with prompts carrying a wrong person's or a
stale item 127 to 118, and the judging half of the set built around people who share a name (242) +8 / -1, 21 to 12; a
library replay of four of those stores (both writer models) reproduced every number. The scenario tool's `S60PEWKAEGN`
variant is the preset since then; the variants measured before keep the entities block.
**The reader's picks are no longer cut at `MaxFacts` (30 Dec 2026, PICK-CAP).** With picks-only on, the facts are the
reader's picks, and recall used to keep the first `MaxFacts` (10) of them; on a fresh sealed set the reader picked 12 or 13
lines on 11 of 308 recalls with one of the two writer models, and two needed history values were among the picks dropped.
`FactSelectionPickCap` 20 keeps them. A library replay of two recorded sealed stores (v25s fold 0, both writer models,
246 question-reads) passed 2 more, both history questions, none fewer, with the same 34 prompts carrying a wrong person's
or a stale item, and no model request before the answer changed. The gain is below what one fold can confirm, so it is
kept as a wiring fix rather than a measured improvement. The scenario tool's `S60PEWKAEGNM` variant is the preset since
then; `S60PEWKAEGN` and the variants measured before keep the cut.
On fresh sealed sets it measured, against the stack without the referent lane, +12 net prompts on v15s (DeepSeek,
registered bar passed) and +6 (GLM, p 0.073, missed), +18 (GLM) and +17 (DeepSeek) on v16s (reported), and +2 on both
models on v17s (registered, missed). It makes model calls at recall time (the readers and the judge). The identity arms
that measured it also set `EventDetails` and `PersonDetails` and used the Coverage profile above.
**The anchor and its connections (added after the v18s reads).** The anchor alone missed its registered sealed read on
v17s (+2 and 0 net) and gained +6 net on v18s read G (p 0.055, reported). With the owner's connections in its lines it
passed its registered v18s claim against the anchor alone (read G +22 / −1, net +21 of 192 questions, p < 0.0001,
forbidden prompts unchanged at 58; read D2 on DeepSeek +12 / −2, net +10, p 0.0065, forbidden 49 against 48), and
against the stack before it (`S60PEWKL`) read G gained 29 and lost 2 (two-hop questions 2 to 23) and read D2 gained 19
and lost 4 (p 0.0013). Its cost: one more model call a question (the anchor) and one read of the owner's
connections.
**Scale matters.** These gains were measured on stores of about 100 to 250 entities. On v17s (about 430 stored
entities and 800 live facts for one owner) every configuration fell, the best to 29 of 192 questions, because most
needed facts no longer reached the reader's pool of 60 similarity candidates.

**The answer judge, measured.** With `NamesakeLineJudge`, questions whose recalled context held every needed fact and
no namesake's fact went from 57 to 79 of 112 on the v6 conversation (development data, read many times; no needed fact lost), and from 62 to 94 of
168 on v9 (paired on the same stores; 3 questions newly failed and 4 needed facts lost). It is a recall-time filter
over text: it would do the same over any memory's recalled lines.

**What identity does not do yet.** Recall finds facts, entities and turns by text similarity; stored identity
decisions are read only to add a person's details (a name with exactly one holder), event details and relationship
lines. A mention that no rule confirms is dropped without a trace, and doubtful pairs are kept but never revisited. The
round of work that addresses these is planned, not shipped.

**The local reranker (opt-in).** `FactRerankPool` needs a scorer; the optional package runs one on the CPU with ONNX Runtime and
the model's own Hugging Face tokenizer. The model is not in the package. The measured one is `hindsight-ai/hs-rerank-1`
(MIT, fine-tuned from `jhu-clsp/mmBERT-small`, also MIT), exported once to ONNX (about 456 MB):

```python
# Python with torch, transformers, onnx and onnxscript
import torch
from transformers import AutoModelForSequenceClassification, AutoTokenizer
name, out = "hindsight-ai/hs-rerank-1", "models/hs-rerank-1"
tok = AutoTokenizer.from_pretrained(name)
model = AutoModelForSequenceClassification.from_pretrained(name, attn_implementation="eager").eval()
enc = tok([("question", "passage")] * 2, padding=True, return_tensors="pt")
batch, seq = torch.export.Dim("batch", min=1, max=256), torch.export.Dim("seq", min=2, max=256)
torch.onnx.export(model, (enc["input_ids"], enc["attention_mask"]), f"{out}/model.onnx",
                  input_names=["input_ids", "attention_mask"], output_names=["logits"],
                  dynamic_shapes=({0: batch, 1: seq}, {0: batch, 1: seq}), dynamo=True, external_data=False)
tok.save_pretrained(out)  # writes tokenizer.json
```

```csharp
services.AddOnnxPassageRelevanceScorer(o => o.ModelDirectory = "models/hs-rerank-1");
// and in MemoryOptions.Recall: FactRerankPool = 50 (with MaxFacts = 10), best with NamesakeLineJudge on
```

The scorer checks the tokenizer's pair template when the model loads and refuses one it would read wrongly (RoBERTa and
XLM-R's `<s> A </s></s> B </s>`); a model directory that fails to load is tried again a minute later. A dynamically
quantized int8 export (115 MB) chose different facts in 55 of 168 pools, so the measured model is the full export.

Its .NET output was checked against the model in PyTorch on 168 stored recall pools: the same top 10 in every pool and
the same token ids in all 7,057 question and fact pairs.

**The evidence reader (opt-in), recommended with the judge.** The fact search often holds the facts a question needs
below the cut of `MaxFacts`. With `FactSelectionReader`, the search's top `DefaultFactSelectionPool` (60) facts go to
the identity adjudicator with the question, in one call; it picks the facts that answer and names the ones about a
namesake, and `NamesakeLineJudge` still checks the lines that are left. Measured with a real writer, prompts holding
every needed fact and no namesake's fact:

| Conversation set | Recall as today | With the reader | Lost | Namesake facts shown |
| --- | ---: | ---: | ---: | --- |
| v10 (development, read before) | 46 of 84 | 60 of 84 | 0 | 20 to 15 |
| v6 (development, a fresh run) | 24 of 42 | 30 of 42 | 0 | 10 to 8 |
| **v11 (sealed, written for this check, read once)** | **36 of 84** | **45 of 84** | **0** | 18 to 15 |

It costs one model call a question (on v11 live: median 654 ms, 90th percentile 1.3 s). Without the judge, passes fell
below the judge alone, so keep both:

```csharp
// The adjudicator is registered by AddIdentityAdjudication, or by default with the LLM extraction half.
var options = MemoryOptions.CreateRecommended();
options = options with
{
    Recall = options.Recall with
    {
        NamesakeLineJudge = true,
        FactRerankPool = RecallOptions.DefaultFactSelectionPool, // above MaxFacts (10)
        FactSelectionReader = true,
    },
};
```

Off, or with no adjudicator, no pool, a failed call or a reply it cannot read, recall is exactly as without it.

Not recommended, measured and kept off: `IdentityResolutionOptions.DecideStoredFactEnds` (on the v6
conversation it confirmed about one fact end in two runs) and `RecallOptions.NamesakeFilter` (it failed its held-out
test; `NamesakeLineJudge` replaces it).

## Example

```csharp
builder.Services.AddNeo4jAgentMemory(
    configureMemory: memory =>
    {
        memory.Extraction.SupersedeReplacedFacts = true; // changes of mind close the old value
    },
    configureNeo4j: neo4j => { /* ... */ },
    configureLlm: llm =>
    {
        llm.TemporalValidity   = TemporalValidityMode.Extract; // dates and event days
        llm.MarkCorrections    = true;
        llm.OwnPreferencesOnly = true;
    });
```

To restore the earlier prompt, set `IncludeDates = false` on the renderer you use and
`SharedRecallBudget = null`.

## Known limits

- A fact has one validity window: a value said again after it was replaced keeps its earlier end.
- A plan that begins does not yet hand over from the value it was meant to replace.
- Relationships are read on live recall only; as-of recall does not reconstruct them.

More detail: supersession in [architecture.md §3.2.7](../architecture.md#327-valid-time-recall-and-prospective-memory-gating),
per-memory-type behaviour in [memory-map.md](../memory-map.md).
