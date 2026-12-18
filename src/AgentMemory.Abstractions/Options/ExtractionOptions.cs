using System.Diagnostics.CodeAnalysis;
using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Options;

/// <summary>Configuration for the extraction pipeline.</summary>
public sealed class ExtractionOptions
{
    /// <summary>Entity resolution strategy options.</summary>
    public EntityResolutionOptions EntityResolution { get; set; } = new();
    /// <summary>Entity validation filter options.</summary>
    public EntityValidationOptions Validation { get; set; } = new();
    /// <summary>
    /// Threats TT-05 and TT-06: length caps and content checks on extracted facts, preferences and relationships, so
    /// oversized or malformed model output is skipped (with a Validation outcome) instead of stored.
    /// </summary>
    public ExtractedItemValidationOptions ItemValidation { get; set; } = new();
    /// <summary>Merge strategy when multiple extractors are registered.</summary>
    public MergeStrategyType MergeStrategy { get; set; } = MergeStrategyType.Union;
    /// <summary>Minimum confidence to accept an extracted entity.</summary>
    public double MinConfidenceThreshold { get; set; } = 0.5;
    /// <summary>When true, entities above <see cref="AutoMergeThreshold"/> are automatically merged.</summary>
    public bool EnableAutoMerge { get; set; } = true;
    /// <summary>Confidence threshold that triggers auto-merge (≥ this value).</summary>
    public double AutoMergeThreshold { get; set; } = 0.95;
    /// <summary>
    /// Lower bound of the band below <see cref="AutoMergeThreshold"/> where a match resolves to the stored entity without
    /// adding an alias. In that band a fuzzy or semantic match of a kind other than a person stays a separate entity
    /// (a similar spelling is not the same place or organisation); exact and partial-name matches, and persons (whose
    /// given names must agree), resolve. No SAME_AS relationship is written.
    /// </summary>
    public double SameAsThreshold { get; set; } = 0.85;
    /// <summary>Confidence assigned to strong regex patterns in PatternBasedPreferenceDetector.</summary>
    public double StrongPatternConfidence { get; set; } = 0.95;
    /// <summary>Confidence assigned to standard regex matches in PatternBasedPreferenceDetector.</summary>
    public double RegexMatchConfidence { get; set; } = 0.85;
    /// <summary>
    /// How the pipeline reacts to a per-item ingestion failure (#101). Defaults to
    /// <see cref="IngestionFailureMode.BestEffort"/> -- today's behavior, unchanged.
    /// </summary>
    public IngestionFailureMode FailureMode { get; set; } = IngestionFailureMode.BestEffort;

    /// <summary>
    /// Uses atomic repository batch upserts when the configured repository explicitly advertises
    /// support. Best-effort mode falls back to the existing item path if a batch fails, preserving
    /// per-item outcomes. Fail-fast mode retains item upserts inside its outer atomic transaction so
    /// the exception can still identify the exact failing item. Defaults to <see langword="true"/>.
    /// </summary>
    public bool EnableBatchMemoryUpserts { get; set; } = true;

    /// <summary>
    /// Generates missing entity, fact, and preference embeddings in one aligned provider batch
    /// before persistence. Result-count mismatches and unavailable vectors replay safely through
    /// the existing single-item path. Defaults to <see langword="true"/>; disable to preserve the
    /// legacy one-request-per-learned-item behavior.
    /// </summary>
    public bool UseBatchEmbeddingRequests { get; set; } = true;

    /// <summary>
    /// Reuses owner/type entity-resolution candidates within one multi-session extraction batch.
    /// Candidate types are prefetched concurrently, while identity decisions remain chronological
    /// and update the request-local snapshot after each resolution. Defaults to <see langword="true"/>.
    /// Disable to retain one repository candidate lookup per extracted entity.
    /// </summary>
    public bool UseBatchEntityResolutionSnapshots { get; set; } = true;

    /// <summary>
    /// Coalesces the successful repository work for one logical best-effort persistence operation
    /// into one atomic store transaction when the provider can prove rollback. External embedding
    /// work completes before the transaction opens. If any item fails, the coalesced attempt rolls
    /// back and replays through the legacy item-isolated path; providers without atomic rollback
    /// retain that path directly. Defaults to <see langword="true"/>; disable to preserve one
    /// transaction per repository operation.
    /// </summary>
    public bool UseCoalescedPersistenceTransactions { get; set; } = true;

    /// <summary>
    /// The trust level stamped on every entity/fact/preference persisted, unless a specific
    /// <c>ExtractionRequest.TrustLevel</c> overrides it for that call (#92 Phase 3). Defaults to
    /// <see cref="MemoryTrustLevel.UserProvided"/> -- everything extracted through the normal pipeline is
    /// derived from real conversation content, distinct from content a host explicitly marks
    /// <see cref="MemoryTrustLevel.ApplicationTrusted"/>.
    /// </summary>
    public MemoryTrustLevel DefaultTrustLevel { get; set; } = MemoryTrustLevel.UserProvided;

    /// <summary>
    /// Whether a newly written fact about a <b>functional</b> relation supersedes the earlier
    /// assertion it replaces, instead of accumulating beside it (M1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off by default. It changes what live recall returns — a superseded fact drops out of it — and
    /// every recorded measurement was taken with append-only writes, so a default flip would move
    /// results with no setting changed.
    /// </para>
    /// <para>
    /// <b>Only relations the vocabulary declares functional are eligible</b> (<c>lives in</c>,
    /// <c>works at</c>, …). A person likes many things and attends many events; superseding a
    /// multi-valued predicate would close a true fact. Undeclared predicates, including any the
    /// extractor invents, are treated as multi-valued and are never superseded.
    /// </para>
    /// <para>
    /// Non-destructive: losers keep their content, gain <c>invalidated_at</c> and a
    /// <c>:SUPERSEDED_BY</c> edge, and stay visible to as-of recall. Requires a store implementing
    /// <c>IFactRepository.FindSupersededCandidatesAsync</c>; one that does not simply keeps appending.
    /// </para>
    /// </remarks>
    /// <remarks>
    /// <b>This only applies to predicates the relation vocabulary declares SINGLE-VALUED</b>
    /// (functional relations, where a subject holds at most one live value). A predicate outside that
    /// set — including any free-form phrasing an extractor invents, such as <c>"was at"</c>,
    /// <c>"assigned to"</c> or <c>"department"</c> — is refused, silently as far as the graph is
    /// concerned: no <c>:SUPERSEDED_BY</c> edge is written and no <c>invalidated_at</c> is stamped.
    /// <para>
    /// So enabling this against free-form predicates leaves the feature <b>on and inert</b>. The
    /// library now says so — a debug line per refusal naming the predicate and the qualifying set, and
    /// one warning per batch when the option is enabled and nothing qualified. If you see that
    /// warning, either the extraction needs to canonicalise its predicates into the vocabulary, or
    /// supersession does not apply to your material.
    /// </para>
    /// </remarks>
    public bool SupersedeReplacedFacts { get; set; }

    /// <summary>
    /// Record a change of value on the valid-time clock and a marked correction on the transaction clock, so a
    /// question about the past still finds the value that was true then. Off by default; takes effect only with
    /// <see cref="SupersedeReplacedFacts"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off, every closing is a retraction: the replaced fact gets <c>invalidated_at</c> and a <c>valid_until</c> at the
    /// moment of writing, so an as-of question that reads with today's belief (the default when a question names a
    /// date) no longer sees it. "Where did I live in 2020?", asked after a move, cannot return the old city, and an
    /// undated new value counts as true at every past moment.
    /// </para>
    /// <para>
    /// On, the closing says why (<c>invalidated_reason</c>). A <b>change</b> ("I moved to Madrid") ends the old value's
    /// valid time when the new one began (its stated start, else when it was said) and records when that was learned
    /// (<c>valid_until_recorded_at</c>); the old value stays believed, so as-of reads find it for times before the
    /// change, and an as-of read of belief before the change was learned still sees it open. An undated new value
    /// starts when it was said (<c>valid_from_inferred</c>, read only by as-of recall). A marked <b>correction</b>
    /// ("I said Bilbao, I meant Madrid") withdraws belief and leaves valid time alone. Live recall is unchanged either
    /// way. Stores written with this off keep their closings as they are.
    /// </para>
    /// </remarks>
    public bool BitemporalChanges { get; set; }

    /// <summary>
    /// Write an <c>:ABOUT</c> edge from each persisted fact to the entities its subject or object
    /// names. Off by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The gap this closes.</b> Extraction persists entities AND facts and has never linked them:
    /// <c>CreateAboutRelationshipAsync</c> is public, unit-tested, and proven against live Neo4j —
    /// and <b>no ingestion path has ever called it</b>, a fact this repository states in two separate
    /// comments of its own. Every store probe this project has run reports <c>0 entity(ies)</c>, on
    /// every line, across every vertical.
    /// </para>
    /// <para>
    /// <b>Why it matters, measured.</b> Three shapes across three verticals need the same operation —
    /// resolve a referent to an entity — and their scores fall as the surface forms diverge:
    /// semantic <c>co-reference</c> 11/15, episodic <c>participant-attribution</c> 4/15, conjunction
    /// <c>alias-then-count</c> <b>0/15</b>. The last is immune to more evidence: three arms at 4.7x
    /// the facts moved it by one question. <b>You cannot count across an identity the store never
    /// recorded.</b>
    /// </para>
    /// <para>
    /// <b>Matching is by name, and that is a deliberate limit.</b> A fact links to an entity only
    /// when its subject or object matches that entity's name. It therefore does NOT resolve aliases
    /// — "head office" and "the Calderwick office" remain two names until something declares them
    /// one. This option is the substrate that alias resolution would need, not alias resolution
    /// itself, and shipping it as if it were the latter would repeat the half-wired-feature mistake
    /// this codebase has paid for twice.
    /// </para>
    /// </remarks>
    public bool LinkFactsToEntities { get; set; }

    /// <summary>
    /// Store a fact's subject and object by the RESOLVED entity's name (dark, default false). Extraction
    /// writes what was said, so "Tomás | moved to | analytics team" and "Tomás Silva | moved to | analytics
    /// team" were two facts about one person; with this on both are stored as the second, and MERGE keeps
    /// one. The wording used is kept as <c>subject_surface</c> / <c>object_surface</c> in the fact's metadata.
    /// Names that resolved to no entity (for example "user") are kept as written.
    /// </summary>
    public bool CanonicalFactSubjects { get; set; }

    /// <summary>
    /// I-5 (default true since 2026-09-27): what the user says about themselves is stored under their name. The
    /// extractor calls the speaker "user", so "user | works_at | Northwind" and "Dana | works_at |
    /// Northwind" were two facts about one person, and the profile listed both. On, a fact whose subject
    /// or object is "user" (or "I", "me") is stored under the name the user gave: from a
    /// <c>user | is named | &lt;name&gt;</c> fact in the same extraction, else the owner's stored one (the
    /// latest). Until a name is known nothing changes. The naming fact itself keeps "user", so it can be
    /// found again; the words used are kept as <c>subject_surface</c> / <c>object_surface</c>. Combined
    /// with <see cref="CanonicalFactSubjects"/> the name resolves further, to the known person's full
    /// name. Ask the extractor for the naming fact with <c>LlmExtractionOptions.CaptureUserName</c>.
    /// </summary>
    public bool ResolveUserToName { get; set; } = true;

    /// <summary>
    /// A name that replaces another renames what it named, instead of leaving two of it (default false). When this
    /// persist closed a naming fact ("user | is named | Pruya", "cat | is called | Missou") in favour of a new name
    /// (a correction, or a real change of name), the owner's entity with the old name is merged into the one with the
    /// new name (created if missing): relationships move, the old name stays as an alias so it is still recognised,
    /// and the old entity is closed. The live facts said about the old name are restated under the new one, each
    /// superseding its original, so the history stays readable. Needs <see cref="SupersedeReplacedFacts"/> (which
    /// closes the old naming fact). Owner-scoped: a shared (owner-less) write renames nothing.
    /// </summary>
    public bool RenameOnCorrectedName { get; set; }

    /// <summary>
    /// Merge near-identical facts produced by ONE extraction (dark, default false). A single message
    /// produced "moved to | analytics team" and "moved to | analytics", and "requested help with" next to
    /// "needs help with": same fact, two phrasings, two nodes. On, a fact whose vector is at least
    /// <see cref="WithinExtractionDuplicateThreshold"/> similar to another fact of the same extraction is
    /// dropped in favour of the more confident one. Facts from different extractions are never merged here.
    /// </summary>
    public bool DeduplicateWithinExtraction { get; set; }

    /// <summary>
    /// Cosine similarity at which two facts of one extraction count as the same (default 0.93). Measured
    /// with bge-m3: duplicate phrasings scored 0.912–0.996, the closest distinct pair ("is mentor of" /
    /// "is manager of" the same person) 0.879; 0.93 merges the clear duplicates with a 0.05 margin. A raw
    /// cosine, computed in process (not the store's (1 + cosine) / 2 scale).
    /// </summary>
    public double WithinExtractionDuplicateThreshold { get; set; } = 0.93;

    /// <summary>
    /// Skips the extraction call entirely for turns that cannot carry a fact — greetings, thanks,
    /// bare acknowledgement (E4).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The extraction call is where the money is: the write is one round trip to Neo4j, while
    /// extraction is a model call over the rendered transcript and on a corpus build it is
    /// essentially the whole bill. An "ok, thanks!" turn pays it for nothing.
    /// </para>
    /// <para>
    /// <b>Deliberately not a write-side gate.</b> Skipping the persistence of a triple already in the
    /// store looks like the more obvious saving and would silently disable two features that depend
    /// on the duplicate write happening: <see cref="MemoryOptions.ConfidenceReinforcementAlpha"/>,
    /// where a re-asserted fact earns α, and the <c>mention_count</c> the salience reranker reads.
    /// Corroboration <i>is</i> the repeated write.
    /// </para>
    /// <para>
    /// Detection is a closed vocabulary, deterministic, and biased hard toward extracting: a missed
    /// skip costs one call, while gating a turn that did carry a fact means the memory is never
    /// formed and nothing downstream can recover it. "yes", "no" and "sure" are therefore treated as
    /// contentful — each is a complete answer to a question.
    /// </para>
    /// <para>
    /// Off by default: it changes what gets extracted, and prompt-and-transcript bytes are
    /// fingerprinted into every measured run.
    /// </para>
    /// </remarks>
    public bool SkipUninformativeTurns { get; set; }

    /// <summary>
    /// Skips the extraction call for a turn that is only a plain question (H-2): every sentence ends in a
    /// question mark and nothing in it could be a new fact — no digits, no time words (“next week”, “in
    /// October”) and no names (capitalised words other than the first and “I”). “Where does my brother
    /// live?” is skipped; “What does Dana do?” and “Can you help with my trip next week?” are still extracted.
    /// </summary>
    /// <remarks>
    /// Measured: with <c>IgnoreQuestions</c> the model returns nothing for such a turn, yet the call cost
    /// 1.0–1.1 s and ≈450 prompt tokens per question. Precision over recall, as for
    /// <see cref="SkipUninformativeTurns"/>: anything the rule cannot rule out is extracted. Off by default:
    /// it changes which turns reach the model.
    /// </remarks>
    public bool SkipPlainQuestions { get; set; }

    /// <summary>
    /// How many earlier turns to hand the extractors as read-only context (E2). <c>0</c> — the
    /// default — is the pre-E2 behaviour of extracting from the batch alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One batch is often not enough to understand itself: "I moved there last year" needs the turn
    /// that named the place, and "she recommended it" needs the turn that named her. Without context
    /// those either extract nothing or extract an unresolved pronoun as an entity.
    /// </para>
    /// <para>
    /// <b>Context turns are read, never extracted from, and never attributed to.</b> Extracting them
    /// would re-assert facts already stored — which now earns confidence
    /// (<see cref="MemoryOptions.ConfidenceReinforcementAlpha"/>) and increments the
    /// <c>mention_count</c> the salience reranker reads, so a fact would gain both merely by sitting
    /// inside a sliding window. Corroboration would become recency.
    /// </para>
    /// <para>
    /// Costs input tokens on every extraction, which is why it is off rather than defaulted to a
    /// nominal value. Zep uses 4.
    /// </para>
    /// </remarks>
    public int ExtractionContextTurns { get; set; }

    /// <summary>
    /// 37.4. How many question-only turns of a session may wait for the next telling turn
    /// (<see cref="Domain.ExtractionRequest.DeferIfOnlyAsking"/>) before they are extracted anyway (default 3).
    /// </summary>
    public int MaxDeferredTurns { get; set; } = 3;

    /// <summary>
    /// The session accountant: materialises aggregates from what a batch just persisted. Off by default.
    /// </summary>
    /// <remarks>
    /// Sits on extraction options because the accountant runs as a post-persistence pass over exactly
    /// the groups the batch touched — it is part of writing, not of reading. Recall needs no changes at
    /// all: a derived fact <i>is</i> a <c>:Fact</c>, so it rides the existing vector index, budget,
    /// owner scoping, invalidation gate and valid-time gate for free.
    /// </remarks>
    public DerivedMemoryOptions DerivedMemory { get; set; } = new();

    /// <summary>
    /// The probability at which a registered <see cref="Services.IMemoryUpdateJudge"/>'s "the new memory replaces this one"
    /// closes the stored memory. 0.65 by default, chosen by cross-validation on training turns for a question that keeps
    /// past results and earlier events as history: with a write gate before it, it closed 13 of 21 replaced memories on two
    /// unseen sets, one of them wrongly, and kept every labelled write.
    /// </summary>
    /// <remarks>Read only when an update judge is registered and enabled; otherwise nothing changes.</remarks>

    public double UpdateJudgeThreshold { get; set; } = 0.65;

    /// <summary>
    /// How many of the owner's most similar stored memories of its kind each new fact or preference is set against.
    /// </summary>
    public int UpdateJudgeCandidates { get; set; } = 3;

    /// <summary>
    /// The probability at which the update judge's yes closes a stored memory a store-aware writer named as replaced
    /// (<see cref="Services.IMemoryWriter"/>). 0.60 by default, with the named question
    /// (<see cref="Services.MemoryUpdateRequest.Named"/>): storage round 4's selected form, read on a fresh world at 87.8%
    /// storage accuracy with 1.0 wrong closures a run. Through the library on that world (one run) it closed 22 of 30 replaced
    /// memories where the old question at 0.65 closed 16, at the cost of 2 wrong closures and 2 points of precision; raise it
    /// toward 0.65 to trade closings for fewer wrong ones. <see cref="UpdateJudgeThreshold"/> stays the bar for pairs found by
    /// similarity.
    /// </summary>
    public double NamedClosingThreshold { get; set; } = 0.60;

    /// <summary>
    /// Require the same resolved subject on both facts before applying a writer-named replacement
    /// or correction. Requires an owner, current identity evidence and a supporting store. Missing
    /// or conflicting proof keeps both facts. The ordinary update judge still has to approve.
    /// Off by default. Off makes no extra store call and leaves the judge request unchanged.
    /// </summary>
    public bool RequireSameSubjectForWriterReplacements { get; set; }

    /// <summary>
    /// With <see cref="RequireSameSubjectForWriterReplacements"/>, require an explicit
    /// correction in the live user statement before Neo4j retires a writer-named fact
    /// as a mistake. With role qualification enabled, an explicit addition proposed
    /// as a correction can still identify its subject through two independently
    /// verified activities and the same family relationship. Its receipt pins the
    /// operation for replay and never permits a withdrawal. This requires extra
    /// evidence reads on write, retry and strict recall.
    /// Requires bitemporal changes. An independently identified person needs a complete
    /// direct correction. A new fact with a directory-confirmed subject and
    /// one exact source can skip the update vote when that source lacks
    /// a correction lead. A role-based correction still requires its own verified
    /// revision. Both require consecutive user statements in one conversation,
    /// which can cost one additional read. A recognized correction in the
    /// current fact's own source also vetoes a writer proposal to retire
    /// the prior fact as a temporal change. This veto adds no reads.
    /// If one built-in writer operation replaces both a connection and a matching fact,
    /// both votes and two live, verified relationship observations are required.
    /// This adds graph reads for the pair. A missing half leaves both old records
    /// open. Off by default, with no pair tracking or extra reads while off.
    /// Off admits no new additions through this rule. Existing identity receipts
    /// retain their replay and withdrawal protections.
    /// </summary>
    public bool RequireExplicitSubjectCorrections { get; set; }

    /// <summary>
    /// Opt-in. Decides a writer's named correction of a person's fact from evidence about the claim rather than from the
    /// wording of the correction. With <see cref="RequireSameSubjectForWriterReplacements"/>, a correction retires the
    /// stored fact it names when both facts are bound to the same confirmed person through their own identity decisions,
    /// both are the owner's and still live, the new fact keeps the stored fact's predicate, its source states the edit
    /// without doubting or disputing it, the update judge approves and the transaction rechecks the subjects and sources.
    /// The sentence-shape checks of <see cref="RequireExplicitSubjectCorrections"/> are not applied. A hedged or disputed
    /// statement, a different person, a different predicate or a rejected vote keeps both facts. Off by default.
    /// </summary>
    public bool RetireWriterTargetedCorrections { get; set; }

    /// <summary>
    /// With evidence-based identity and <see cref="RequireSameSubjectForWriterReplacements"/>,
    /// skip the update judge for a single writer correction when the new fact's
    /// subject is still pending at binding time. Keep both statements and report
    /// the need for identity review on the new fact's persistence outcome. No
    /// automatic retry or extra lookup. Off by default. Off changes no reads,
    /// outcomes, judge calls or prompt bytes.
    /// </summary>
    public bool DeferCorrectionsForPendingSubjects { get; set; }

    /// <summary>
    /// Allow a single, fully quoted writer replacement to identify its subject by a separately
    /// verified role and earlier activity. Requires evidence-based identity, prior-fact confirmation,
    /// <see cref="RequireSameSubjectForWriterReplacements"/> and <see cref="BitemporalChanges"/>.
    /// With a conversational correction announcement before a full role assertion, verify
    /// the immediately preceding message and its conversation in one extra read at closure.
    /// An admission about what someone does can restrict the verb of a separate,
    /// fully named family assertion. The admission alone never identifies either person.
    /// When a person is independently identified and the speaker explicitly withdraws
    /// an object, require that exact earlier value, a direct replacement assertion and
    /// consecutive user statements in the same conversation. Check adjacency at closure.
    /// With standalone declarations and previous-role confirmation, an explicit withdrawal
    /// can use the two preceding user statements. This adds checks of the intervening
    /// activity, its source and their original decisions at write, retry and strict recall.
    /// The activity can explicitly resume both named relatives. Reject tool calls on
    /// any of these turns and activities not yet effective at the time of correction.
    /// For an explicit correction about a named relative, verify the unique preceding
    /// claim in a separate transaction before judging and recheck it before closing.
    /// The update judge still has to approve closing the prior fact. Reject conflicting writes
    /// and stale retries. Off by default. Off adds no reads, writes or prompt changes.
    /// </summary>
    public bool QualifyWriterReplacementsByRole { get; set; }

    /// <summary>
    /// What a turn gets when the store-aware writer's call fails (<see cref="Services.IMemoryWriter"/>): true by
    /// default, the extractors write that turn as they would without a writer, so a model that is down, slow or answers
    /// without JSON costs the turn its writer, never its memory. The step down is logged as a warning, tagged on the
    /// extraction span (<c>memory.write.fallback</c>) and reported on the stage's result; the turn is then persisted as an
    /// extractor turn. False: the turn stores nothing and its outcomes say why (the behaviour before 2026-10-08; a
    /// measurement that must see every writer failure uses it).
    /// </summary>
    public bool FallBackToExtractorsWhenWriterFails { get; set; } = true;

}

/// <summary>Controls which matching strategies are used for entity resolution.</summary>
public sealed class EntityResolutionOptions
{
    /// <summary>Enable exact name matching.</summary>
    public bool EnableExactMatch { get; set; } = true;
    /// <summary>Enable fuzzy (edit-distance) name matching.</summary>
    public bool EnableFuzzyMatch { get; set; } = true;
    /// <summary>Enable semantic (embedding) matching.</summary>
    public bool EnableSemanticMatch { get; set; } = true;
    /// <summary>
    /// When true (default), only same-type entities are candidates for a match. When false, entities
    /// sharing the incoming name (or carrying it as an alias) are also candidates, whatever their type.
    /// </summary>
    /// <remarks>
    /// Turn it off when the extractor's typing is unreliable — the same real-world entity arriving as
    /// <c>Organization</c> in one turn and <c>Location</c> in the next is, under strict filtering,
    /// permanently two entities. The cost is one extra bounded read per resolution; the owner boundary
    /// is unaffected either way.
    /// </remarks>
    public bool TypeStrictFiltering { get; set; } = true;
    /// <summary>Minimum similarity score for a fuzzy match to be considered.</summary>
    public double FuzzyMatchThreshold { get; set; } = 0.85;
    /// <summary>
    /// Minimum cosine similarity (raw, in [-1, 1]) for a semantic match to be considered. Where resolution
    /// asks the store's vector index for candidates it converts this to the index's <c>(1 + cosine) / 2</c> scale.
    /// </summary>
    public double SemanticMatchThreshold { get; set; } = 0.8;

    /// <summary>
    /// Resolve a partial name to the <b>one</b> known entity whose name contains it as whole words,
    /// or is contained by it: "Priya" → "Priya Nair", "Priya Nair" → "Priya". Off by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A first name alone never reaches the full name through the other matchers: it is not equal,
    /// its token-sort ratio is far below <see cref="FuzzyMatchThreshold"/> ("Priya" vs "Priya Nair"
    /// scores 67), and a one-word embedding rarely clears <see cref="SemanticMatchThreshold"/>. So every
    /// conversation that says "Priya" after introducing "Priya Nair" created a second person.
    /// </para>
    /// <para>
    /// <b>Ambiguity is never guessed.</b> When two or more same-type entities qualify ("Priya" with
    /// both "Priya Nair" and "Priya Shah" known) the matcher declines and records a
    /// <c>memory.resolve.partial_name_ambiguous</c> activity event, so the host can ask which one
    /// was meant instead of the store silently attaching facts to the wrong person.
    /// </para>
    /// <para>
    /// Applies only to <see cref="PartialNameMatchTypes"/> (people by default): for organizations
    /// "Microsoft" and "Microsoft Research" are different entities, which a word-subset rule cannot tell.
    /// </para>
    /// </remarks>
    public bool EnablePartialNameMatch { get; set; }

    /// <summary>Entity types partial-name matching applies to (case-insensitive). Default: <c>PERSON</c>.</summary>
    public IList<string> PartialNameMatchTypes { get; set; } = new List<string> { "PERSON" };

    /// <summary>
    /// Confidence reported for a unique partial-name match. The default, 0.9, sits in the SAME_AS band
    /// (between <see cref="ExtractionOptions.SameAsThreshold"/> and
    /// <see cref="ExtractionOptions.AutoMergeThreshold"/>): the mention resolves to the existing entity
    /// without rewriting its aliases or embedding.
    /// </summary>
    public double PartialNameMatchConfidence { get; set; } = 0.9;

    /// <summary>
    /// Resolution candidates without vectors, and the semantic stage through the entity vector index
    /// (dark, default false). By default every live entity of the mention's type is loaded WITH its
    /// vector on every extraction: measured, an owner with 5,000 people cost 666–804 ms for that read
    /// and 0.8–1.2 s per resolution, growing linearly. On: the string matchers get ids, names and
    /// aliases only, the semantic matcher gets the index's top <see cref="SemanticCandidateLimit"/>
    /// most similar entities, and whatever a string matcher resolves to is read back in full.
    /// </summary>
    public bool IndexedCandidates { get; set; }

    /// <summary>How many index neighbours the semantic stage considers when <see cref="IndexedCandidates"/> is on.</summary>
    public int SemanticCandidateLimit { get; set; } = 20;
}

/// <summary>Controls validation rules applied to extracted entity candidates.</summary>
public sealed class EntityValidationOptions
{
    /// <summary>Minimum character length for an entity name to be accepted.</summary>
    public int MinNameLength { get; set; } = 2;
    /// <summary>Reject entities whose names consist entirely of digits.</summary>
    public bool RejectNumericOnly { get; set; } = true;
    /// <summary>Reject entities whose names consist entirely of punctuation.</summary>
    public bool RejectPunctuationOnly { get; set; } = true;
    /// <summary>Reject entities whose names are common stop-words.</summary>
    public bool UseStopwordFilter { get; set; } = true;
    /// <summary>
    /// Threats TT-05/TT-06: the longest entity name accepted, in characters. The longest of 62,656 names extracted in the
    /// LongMemEval and HaluMem runs had 100. Names with control characters (other than tab and line breaks) are rejected
    /// too. 0 turns the cap off.
    /// </summary>
    public int MaxNameLength { get; set; } = 200;

}

/// <summary>
/// Threats TT-05 (memory poisoning) and TT-06 (malicious extraction output): checks on extracted facts, preferences and
/// relationships before they are stored. An item with a required field empty, a field over its cap, or a control
/// character (other than tab and line breaks) or broken surrogate pair is skipped with a Validation outcome. The caps
/// sit well above what real extraction produces: in the LongMemEval and HaluMem runs (151,632 facts, 36,217
/// preferences, 41,514 relationships) the longest fact object had 377 characters (566 in a DemoBrain store), the
/// longest preference 293 and the longest relationship description 153. A cap of 0 turns that cap off.
/// </summary>
public sealed class ExtractedItemValidationOptions
{
    /// <summary>The longest fact subject accepted (longest seen: 90).</summary>
    public int MaxFactSubjectLength { get; set; } = 300;
    /// <summary>The longest fact predicate accepted (longest seen: 190).</summary>
    public int MaxFactPredicateLength { get; set; } = 300;
    /// <summary>The longest fact object accepted (longest seen: 566).</summary>
    public int MaxFactObjectLength { get; set; } = 2000;
    /// <summary>The longest preference text, or its context, accepted (longest seen: 293).</summary>
    public int MaxPreferenceLength { get; set; } = 2000;
    /// <summary>The longest preference category accepted (longest seen: 34).</summary>
    public int MaxPreferenceCategoryLength { get; set; } = 100;
    /// <summary>The longest relationship type accepted (longest seen: 61).</summary>
    public int MaxRelationshipTypeLength { get; set; } = 100;
    /// <summary>The longest relationship endpoint (an entity name) accepted (longest name seen: 100).</summary>
    public int MaxRelationshipEndpointLength { get; set; } = 200;
    /// <summary>The longest relationship description accepted (longest seen: 153).</summary>
    public int MaxRelationshipDescriptionLength { get; set; } = 2000;
    /// <summary>Reject a field with a control character (other than tab and line breaks) or a broken surrogate pair.</summary>
    public bool RejectControlCharacters { get; set; } = true;
}
