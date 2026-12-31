using System.Diagnostics.CodeAnalysis;

namespace AgentMemory.Abstractions.Options;

/// <summary>
/// Configuration for memory recall operations.
/// </summary>
public sealed record RecallOptions
{
    /// <summary>
    /// How long recall may spend assembling context before returning what it has (rank 13).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="null"/> â€” the default â€” waits for every section, which is exactly today's
    /// behaviour. When set, sections still running when the budget expires are dropped and the
    /// context comes back without them.
    /// </para>
    /// <para>
    /// <b>Degradation is marked, never silent.</b> Every dropped section reports
    /// <c>TimedOut</c> in its diagnostics, and <c>RecallResult.Metadata["latencyBudgetExceeded"]</c>
    /// is set. A section cut short otherwise looks identical to one that searched and found nothing,
    /// and a caller answering from a context it believes is complete is worse off than one that
    /// waited.
    /// </para>
    /// <para>
    /// Abandoned work is not cancelled mid-flight â€” the queries are already in the driver, and
    /// tearing them down buys nothing the caller is waiting for. Their results are simply not used.
    /// </para>
    /// </remarks>
    public TimeSpan? LatencyBudget { get; init; }

    /// <summary>Maximum recent messages to include.</summary>
    public int MaxRecentMessages { get; init; } = 10;

    /// <summary>Maximum semantically relevant messages to include.</summary>
    public int MaxRelevantMessages { get; init; } = 5;

    /// <summary>Maximum entities to include.</summary>
    public int MaxEntities { get; init; } = 10;

    /// <summary>
    /// 36.7. Maximum relationships to include: the live relationships touching the recalled entities, rendered as
    /// "Rosa, best friend, Carmen". 0 (the default) recalls none, as before.
    /// </summary>
    /// <remarks>
    /// Relationships had no section in the recalled context at all, so "Carmen is my best friend", stored as a
    /// relationship, never reached the agent (found in simulated conversations: "is she a colleague or a friend?").
    /// Live recall only; the point-in-time path does not read relationships.
    /// </remarks>
    public int MaxRelationships { get; init; }

    /// <summary>Maximum preferences to include.</summary>
    public int MaxPreferences { get; init; } = 5;

    /// <summary>Maximum facts to include.</summary>
    public int MaxFacts { get; init; } = 10;

    /// <summary>
    /// AREAS-P3-RERANK: with an <see cref="Services.IPassageRelevanceScorer"/> registered, the fact search fetches this
    /// many candidates (at the same similarity floor), the scorer reads each with the question, and recall keeps
    /// <see cref="MaxFacts"/> of them, best first. A cross-encoder reads question and fact together, so it ranks the fact
    /// that answers above one that only shares words; the deeper pool also brings more facts about a namesake, which only
    /// <see cref="NamesakeLineJudge"/> removes. <b>Opt-in.</b> On the fresh sealed run of 12 December 2026 (84 questions,
    /// strategy 18-areas/08), with the judge on, it reached 7 more needed facts (126 to 133 of 158) and showed 7 more
    /// namesake facts (12 to 19), and passed questions went 48 to 47: it missed the bar for a default and is not claimed.
    /// <see cref="DefaultFactRerankPool"/> (50) is the measured pool. One scoring call a question (the optional
    /// <c>AgentMemory.Reranking.Onnx</c> package: a median 144 ms, p95 352 ms, on a laptop CPU; the first call loads the
    /// model, about 5.6 s).
    /// <para>
    /// <c>null</c> (default) or <c>0</c>: off. A value not above <see cref="MaxFacts"/>, or no scorer registered: the search
    /// asks for <see cref="MaxFacts"/> exactly as before (a value set above it with no scorer logs one warning). A scorer that
    /// fails, a spent latency budget, a question with no text, or <see cref="ExpandFactsByPredicate"/> on: recall keeps the
    /// vector search's top <see cref="MaxFacts"/>. The reranked order replaces the search's order for the facts, including a
    /// <see cref="Intent"/> ranking; facts added by later recall stages (person and event details, connections) and fan-out
    /// legs are not reranked. As-of recall (a question with a date in it) reranks its pool the same way.
    /// </para>
    /// </summary>
    public int? FactRerankPool { get; init; }

    /// <summary>The measured pool for <see cref="FactRerankPool"/>: 50. Set it to turn reranking on.</summary>
    public const int DefaultFactRerankPool = 50;

    /// <summary>
    /// FACT-SELECT: with <see cref="FactRerankPool"/> above <see cref="MaxFacts"/> and an identity adjudicator registered (the
    /// reader <see cref="NamesakeLineJudge"/> uses), the pooled facts are read by that model with the question in one call,
    /// in place of the passage scorer. It lists the facts that help answer the question, most useful first, and the facts
    /// about a different person or thing that only shares a name. Recall keeps its picks, then fills to
    /// <see cref="MaxFacts"/> in the search's order, leaving the named ones out. On the real-writer v10 recordings (strategy
    /// iteration 351) the fact search's top 40 held 104 of 113 needed facts while recall delivered 90, and the cross-encoder
    /// recovered 6 of them for 4 more namesake facts. <b>Opt-in.</b> On the recorded real-writer stores (iterations 352 and 353,
    /// development data), with the judge on and a pool of <see cref="DefaultFactSelectionPool"/>, prompts passed went 46 to 60 of 84 on
    /// v10 and 24 to 30 of 42 on v6, with namesake facts shown 20 to 15 and 10 to 8; no prompt was lost. On a fresh sealed set nobody had
    /// read (whos-who v11, iteration 357) they went 36 to 45 of 84, none lost, namesake facts 18 to 15. The reader does not replace the
    /// judge: without it, passes fell below the judge alone on both sets. Off (default), no adjudicator, no pool, a
    /// spent latency budget, a question with no text, a failed call or a reply it cannot read: recall is exactly as without
    /// it (the scorer, when one is registered, or the search's order). One model call a question.
    /// </summary>
    public bool FactSelectionReader { get; init; }

    /// <summary>
    /// PICKS-ONLY (strategy iteration 376): with <see cref="FactSelectionReader"/> on, the facts are the reader's picks only,
    /// in its order, less those it also named as about another one, at most <see cref="MaxFacts"/>; recall does not fill the
    /// rest from the search's order. On the recorded real-writer stores the reader picked about three lines a question and
    /// picked 5 of 134 pooled namesake facts, while the fill from the search's order brought in the namesake facts that reached
    /// failing prompts through the pool. <b>Opt-in.</b> Replayed on three recorded stores (210 prompts, development data,
    /// iteration 376): prompts with a namesake's fact 34 to 19, prompts passed 149 to 156 (11 gained, 4 lost), prompts with
    /// every needed fact 162 to 153; not yet checked on a fresh sealed set. Off (default), or with the reader off: exactly as
    /// before. A reply it cannot read, a failed call or a spent budget keeps the search's order, as without it; a readable
    /// reply with an empty pick list recalls no facts.
    /// </summary>
    public bool FactSelectionPicksOnly { get; init; }

    /// <summary>
    /// READER-COMPLETE (strategy REGISTER, 29 Dec 2026): with <see cref="FactSelectionReader"/> on, the reader is asked for
    /// every line that gives any part of a question that gathers several facts (more than one thing, a count, a list, a
    /// history, what changed over time), and is no longer told that only a few lines fit. Everything else in its request is
    /// the same, and so is what recall does with its reply. It is meant for <see cref="FactSelectionPicksOnly"/>, under which the
    /// reader's picks are all the facts recall keeps: on LongMemEval's multi-session questions the preset kept 2 to 5 facts
    /// where the search's top 10 held the supporting sessions. <b>Opt-in</b>, not yet measured. Off (default): exactly as
    /// before.
    /// </summary>
    public bool FactSelectionComplete { get; init; }

    /// <summary>
    /// PICK-CAP (strategy REGISTER, 30 Dec 2026): with <see cref="FactSelectionReader"/> and <see cref="FactSelectionPicksOnly"/>
    /// on, recall keeps up to this many of the reader's picks when it is above <see cref="MaxFacts"/>; at or below it, or 0
    /// (default), the picks are cut at <see cref="MaxFacts"/> as before. The reader chose those lines for the question: on v25s
    /// read D it picked 12 or 13 on 11 questions, and the picks past the tenth, two needed history values among them, were
    /// dropped unseen. Without picks-only (the search's order fills) nothing changes. <b>Opt-in</b>; <see cref="WithMeasuredSelection"/>
    /// sets 20 since a replay of two sealed stores (30 Dec 2026: +2 of 246 question-reads, none lost, forbidden prompts unchanged).
    /// </summary>
    public int FactSelectionPickCap { get; init; }

    /// <summary>
    /// HISTORY-NOTES (strategy REGISTER, 31 Dec 2026): with <see cref="FactSelectionReader"/> on, the reader is shown each pooled
    /// fact with the supersession note the prompt will give it ("(since D; previously V)", from
    /// <see cref="MemoryProjectionOptions.ResolveSupersessions"/>), so it can pick the line that holds an old value. The note is
    /// added only when that projection is on for the recall, so the reader is shown what the answer is written from. Until now
    /// the reader picked from bare "subject predicate object" lines and the note was rendered after its picks: on a question
    /// about an earlier value the line holding it read as the present, ranked first in the pool and was left out. One batched
    /// read of the pool's predecessors per reader call; a read that fails leaves the lines bare. <b>Opt-in</b>, not measured
    /// (a mechanism check only). Off (default): no read, and the reader's request is exactly as before.
    /// </summary>
    public bool FactSelectionHistoryNotes { get; init; }

    /// <summary>
    /// PROFILE-GATE (strategy review 10, step 2c): with <see cref="FactSelectionReader"/> on, once a readable reply has put at
    /// least this many of the reader's own picks in the context, recall leaves the profile block (the owner's compiled working
    /// memory, <c>MemoryContext.WorkingMemoryBlock</c>) out: the reader has chosen this question's evidence, and the
    /// question-agnostic profile is the largest block of the context. Fill from the search's order does not count. Fewer picks,
    /// a reply it cannot read, a failed call or a spent budget keep the profile, as before; preferences are another block and
    /// stay. <b>Opt-in; 0 (default) is off.</b> Free count on recorded prompts with 3 (development 576 and fresh sealed 337,
    /// series 1 matching): passed +4 and +1 with none lost, prompts with a forbidden item 119 to 115 and 35 to 33, prompt
    /// characters down 28% and 30%; not yet checked by a replay. Off, or with the reader off: exactly as before.
    /// </summary>
    public int FactSelectionProfileMinPicks { get; init; }

    /// <summary>
    /// ENTITIES-AFTER-PICKS (strategy BLOCK-CEILING, 28 December 2026): with <see cref="FactSelectionReader"/> on, once a
    /// readable reply has placed the reader's picks, recall leaves the entities block (<c>MemoryContext.RelevantEntities</c>,
    /// own and shared) out of the context: the reader has chosen this question's evidence, and the entity search's list is not
    /// filtered by it. It is the last step, after the namesake line judge and the evidence editor, which still read the
    /// entities, so every model request is the one asked without the option; the relationship search still starts from the
    /// recalled entities. A reply it cannot read, a failed call or a spent budget keep the entities, as before. Both recall
    /// paths, current and as of an instant. <b>Opt-in; false (default) is off.</b> Free count on recorded prompts (series N):
    /// development 1,113 prompts passed +9 / -1 and prompts with a wrong person's or a stale item 127 to 118; the sealed
    /// namesake set's judging half 242 prompts +8 / -1 and 21 to 12; prompt characters down 11-12%; a library replay of four of
    /// those stores reproduced the count exactly. <see cref="WithMeasuredSelection"/> turns it on (28 Dec 2026). Off, or with
    /// the reader off: exactly as before.
    /// </summary>
    public bool FactSelectionDropsEntities { get; init; }

    /// <summary>
    /// REFERENT-LANE (strategy iteration 415): with <see cref="FactSelectionReader"/> on and an owner resolved for the recall, a
    /// question about someone it does not name ("where does my sister work now?") brings that one's facts to the reader. Recall
    /// reads the owner's live facts about the owner (whose subject or object is "user", "user's ...", or the name the owner gave
    /// in a stored naming fact), at most <see cref="MaxReferentLaneOwnerLines"/>, beside the fact search, and one pick-only call
    /// through the same reader chooses the lines that say whom the question refers to. The capitalised words on the other end of
    /// those lines (and the aliases of a stored entity of that name) are that one's names. When the question holds none of them,
    /// this many of the owner's live facts that name them and that the reader's pool lacks, the closest to the question, follow
    /// the pool's lines, and the reader is told whom the question's words refer to; it chooses among the pool and these with
    /// the same cap, and a chosen one is a pick like any other. Nothing in the pool is replaced. <b>Opt-in; 0 (default) is off.</b> Pilot on recorded pools
    /// (three development sets, 480 prompts, another model): 22 prompts gained, 1 lost, prompts with a forbidden fact up by 1;
    /// not yet checked on a fresh sealed set. Off, with the reader off, with no owner, with a question that names the one it
    /// refers to, with a read that fails or a store that cannot read an owner's facts by name, a reply it cannot read, or a
    /// spent latency budget: recall is exactly as without it. Cost when on: one more read and one more model call a question
    /// (the anchor's input is the owner's lines: about 5,500 tokens with 220); when it finds someone the question does not
    /// name, a read of that one's stored names and one of their facts, and longer reader input.
    /// </summary>
    public int FactSelectionReferentLane { get; init; }

    /// <summary>REFERENT-LANE: the most of the owner's facts about the owner the anchor call reads.</summary>
    public const int MaxReferentLaneOwnerLines = 220;

    /// <summary>
    /// RELATION-ANCHOR (strategy architecture review 4, <c>rp_pilot.py</c> ASK-SELECT 2, arm a): with
    /// <see cref="FactSelectionReader"/> on and an owner resolved for the recall, a question that reaches someone through
    /// another person ("where does my sister's husband work?") brings that one's facts to the reader. Beside the fact search,
    /// recall reads the owner's relation lines: the owner's live facts with the owner at one end and a capitalised name at the
    /// other, and the live facts with a capitalised name at both ends that name someone those lines name (one step from the
    /// owner), each text once, the <see cref="MaxReferentLaneOwnerLines"/> closest to the question. In the reader's first read,
    /// one pick-only call through the same reader (the referent lane's anchor instructions, told to give the lines of every
    /// step) chooses the lines that say whom the question refers to. There is no gate: a question that names that one gets
    /// their facts too. Their facts are strict: the facts bound (an identity binding, as the store reads a recalled fact's
    /// entities) to the person the picked line's end names, and the facts naming that end's name or its first word when only
    /// one stored person holds it; of these, the ten closest to the question that the reader's pool and the referent lane do
    /// not hold, a picked line, at most thirty, follow them. The reader is told whom the question's words refer to (these
    /// referents first, then the referent lane's). It chooses among all of them with the same cap, the fill stays the pool's. <b>Opt-in; false (default) is
    /// off.</b> Pilot on recorded pools (passed its registered bars). Off, with the reader off, with no owner, with a store
    /// that cannot read an owner's facts by name, a failed read or call, a reply that names nobody or a spent latency budget:
    /// recall is exactly as without it. A store that cannot read bindings adds the facts by a unique name alone; one that
    /// cannot read its people knows no name to be unique. Cost when on: up to three reads beside the fact search, one more
    /// model call a question (the anchor's input is up to 220 lines), and when it picks lines, reads of the names, bindings,
    /// people and facts of whom they name, and longer reader input.
    /// </summary>
    public bool FactSelectionRelationAnchor { get; init; }

    /// <summary>
    /// RELATION-EDGES (strategy REGISTER, iteration 424): with <see cref="FactSelectionRelationAnchor"/> on, the relation
    /// anchor's lines also hold the owner's live connections, the relationships the writer stated ("A -[R]-> B"), which the
    /// store keeps as relationships and not as facts: after the fact lines, with their own cap, the
    /// <see cref="MaxRelationEdgeLines"/> newest, each as "A r b" with the relation's words in lower case, each text once (a
    /// connection that says what a fact line says is not shown twice). A picked connection is offered to the reader itself
    /// (a connection can be what the question asks), and it brings the facts of whom it names as a picked fact line does:
    /// the facts bound to its ends where the store has linked them to entities, and the facts naming a name only one stored
    /// person holds. A question that reaches someone through another person can then reach them when only a connection joins
    /// the two. <b>Opt-in; false (default) is off</b>: the anchor reads and asks exactly as
    /// without it, and nothing changes with the anchor off. A store that cannot read the owner's connections, or a failed
    /// read, leaves the anchor's lines as without it. Cost when on: one read of the owner's connections beside the fact
    /// search, and up to <see cref="MaxRelationEdgeLines"/> more lines in the anchor's input.
    /// </summary>
    public bool FactSelectionRelationEdges { get; init; }

    /// <summary>RELATION-EDGES (<see cref="FactSelectionRelationEdges"/>): the most connections the relation anchor is shown.</summary>
    public const int MaxRelationEdgeLines = 100;

    /// <summary>
    /// EPISODES-STATUS (strategy iteration 381): with <see cref="FactSelectionReader"/> on and an owner resolved for the recall,
    /// recall also searches that owner's other conversations (those their writes stamped as theirs) for this many messages, by the question's embedding and the same floor
    /// as the session search. A message every fact recorded from which has since been closed is left out: it holds only
    /// history, which the facts already show. One more reader call, made after the fact selection reader's, chooses among the rest; at most three of its picks, never
    /// one it names as about another one, follow the session's relevant messages, each dated. A question asked in a new
    /// conversation otherwise sees past chat only through the facts the writer stored. <b>Opt-in; 0 (default) is off.</b>
    /// Off, with the reader off, with no owner, with no <see cref="Repositories.IOwnerPastMessageSearch"/>, a question
    /// with no text, a failed call or a reply it cannot read: recall is exactly as without it. One extra search and model call
    /// a question when on. Conversations are stamped with their owner only by writes made under the owner context
    /// (<see cref="Services.IWritableMemoryOwnerContext"/>), so a host that names the user only per write finds nothing.
    /// </summary>
    public int PastConversationMessages { get; init; }

    /// <summary>
    /// STALE-SOURCE (strategy iteration 392): with <see cref="PastConversationMessages"/> on, a past message is also left out
    /// when <i>any</i> fact recorded from it has been closed, not only when every one was. Such a message still states the
    /// value a later message corrected, and its facts that still hold stay reachable as facts. On the fresh v13s and v12s
    /// stores the old value of a current-value question reached the prompt through such a message 11 and 13 times.
    /// <b>Opt-in; false (default)</b> makes no other search and leaves recall exactly as without it. Needs a search that
    /// knows each message's closed facts (<see cref="Repositories.IOwnerPastMessageSearch.SearchOwnerPastMessageClosuresAsync"/>);
    /// one that does not withholds nothing more.
    /// </summary>
    public bool PastMessagesWithheldWhenPartlyCorrected { get; init; }

    /// <summary>
    /// PAST-KEPT (strategy iteration 399): with <see cref="PastConversationMessages"/> on, how many of the past-message
    /// reader's picks join the relevant messages, in its order (most useful first). On the recorded v13s store the reader
    /// picked a message holding a needed past value at rank four or later 30 times, and 15 of those values reached no
    /// prompt: a question that needs four past values cannot be served by three. A value below one keeps one.
    /// <b>3 (default)</b> is the cap there was before this option; the reader's request does not depend on it.
    /// </summary>
    public int PastMessagesKept { get; init; } = 3;

    /// <summary>
    /// READERS-TOGETHER (strategy architecture review 11, section 2.5 row 1): recall's reader calls that do not need each
    /// other's replies start together instead of one after another. The referent lane's call
    /// (<see cref="FactSelectionReferentLane"/>) and the relation anchor's (<see cref="FactSelectionRelationAnchor"/>) start
    /// at once, and the past-message reader's (<see cref="PastConversationMessages"/>) starts as the fact pool is read, beside
    /// them and the fact selection reader. Every request is the one it is without this option, and every reply is used where
    /// it was: the anchor still leaves out the facts the lane brought, the fact selection reader still reads both. On the
    /// recorded v20s and v21s reads the three calls one after another took 1.7 s of a 2.7 s median recall; together they take
    /// the longest of the three, about 0.6 s (counted from recorded spans, <c>calls_together.py</c>).
    /// <b>Opt-in; false (default) asks one at a time</b>, as before. It needs an adjudicator that takes three calls at once:
    /// <c>ChatIdentityAdjudicator</c> takes eight by default; one bounded lower refuses a call, and the refused reader's part is
    /// left out as when its call fails. Under a <see cref="LatencyBudget"/> a call that would have started after the budget
    /// ended may now finish within it, so which reader expires can differ. The as-of recall reads one at a time.
    /// </summary>
    public bool ReadersTogether { get; init; }

    /// <summary>
    /// The measured pool for <see cref="FactSelectionReader"/>: 60. Set <see cref="FactRerankPool"/> to it with the reader on.
    /// On the recorded v10 and v6 stores (strategy iteration 353) 60 passed 2 more prompts than 40 on each set, none lost,
    /// with no more namesake facts shown.
    /// </summary>
    public const int DefaultFactSelectionPool = 60;

    /// <summary>
    /// How derived facts (the session accountant's counts and sums) are treated at recall.
    /// <c>null</c> â€” the default â€” is today's behaviour: they compete for the ordinary fact budget.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three deliberate states, and null is the measured-harmful one.</b>
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <c>null</c> â€” derived facts sit in the same similarity pool as everything else and consume
    /// <see cref="MaxFacts"/> slots. **Measured cost: enabling the accountant on the arithmetic
    /// vertical moved 30% â†’ 14%**, because ~2,560 derived facts displaced the source values they
    /// were derived from and facts-per-question FELL from 35.4 to 27.6. This remains the default
    /// only because changing it would alter every sealed measurement taken under it.
    /// </description></item>
    /// <item><description>
    /// <c>0</c> â€” derived facts are excluded from recall. Strictly better than <c>null</c> whenever
    /// the accountant is enabled: an unread derived fact is pure dilution.
    /// </description></item>
    /// <item><description>
    /// <c>&gt; 0</c> â€” derived facts get their OWN budget, retrieved separately and appended, so a
    /// count or sum can reach the prompt <i>without</i> costing a source fact its slot. This is the
    /// state in which the accountant can finally be shown to help or not.
    /// </description></item>
    /// </list>
    /// <para>
    /// Derived facts are identified by <c>derivation_key</c>, which the derived-fact upsert writes
    /// and no ordinary fact carries â€” so the filter is a property test, not a heuristic.
    /// </para>
    /// </remarks>
    public int? MaxDerivedFacts { get; init; }

    /// <summary>Maximum reasoning traces to include.</summary>
    public int MaxTraces { get; init; } = 3;

    /// <summary>Maximum GraphRAG items to include.</summary>
    public int MaxGraphRagItems { get; init; } = 5;

    /// <summary>Minimum similarity score for semantic search (0.0 to 1.0).</summary>
    /// <remarks>
    /// On the store's scale: Neo4j's vector search scores <c>(1 + cosine) / 2</c>, in [0, 1], so 0.7 is a cosine of 0.40 and 0.55 a cosine of 0.10. A threshold remembered as a cosine is far stricter than the same number here.
    /// </remarks>
    public double MinSimilarityScore { get; init; } = 0.7;

    /// <summary>
    /// Per-category similarity floor for <b>reasoning traces</b>. Null (the default) uses
    /// <see cref="MinSimilarityScore"/>, which is today's behaviour exactly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why traces need their own floor.</b> At the shared 0.7 default, procedure retrieval
    /// <i>never abstains</i>: a sweep found every threshold from 0.00 to 0.86 behaves identically â€”
    /// a dead zone â€” and the measured knee is <b>0.92</b>. So the one setting that looks like it
    /// controls procedure precision controls nothing across the whole range anyone would plausibly
    /// set it to.
    /// </para>
    /// <para>
    /// <b>Why this is a safety property, not a tuning knob.</b> An agent handed a confident wrong
    /// procedure <i>executes</i> it, where an agent handed nothing investigates. Recalling no
    /// procedure is a strictly better failure than recalling the wrong one, and at the shared default
    /// the second outcome is the only one available.
    /// </para>
    /// <para>
    /// <b>Recommended value: 0.92</b> (the measured knee); 0.90 is the free variant, at which no
    /// correct answer was lost in the sweep. Left null by default because raising it changes what
    /// recall returns, and every sealed measurement was taken at the shared floor.
    /// </para>
    /// </remarks>
    public double? MinTraceSimilarityScore { get; init; }

    /// <summary>
    /// The floor traces are actually retrieved at: <see cref="MinTraceSimilarityScore"/> when set,
    /// otherwise <see cref="MinSimilarityScore"/>.
    /// </summary>
    /// <remarks>
    /// Resolved here rather than at each call site so the two recall paths cannot disagree â€” the exact
    /// way <c>SuccessfulTracesOnly</c> came to be passed live and hardcoded null on the as-of path.
    /// </remarks>
    public double EffectiveTraceMinScore => MinTraceSimilarityScore ?? MinSimilarityScore;

    /// <summary>Retrieval blend mode.</summary>
    public RetrievalBlendMode BlendMode { get; init; } = RetrievalBlendMode.Blended;

    /// <summary>
    /// Optional owner/user scope for long-term recall. When null, the assembler derives a scope from
    /// <c>RecallRequest.UserId</c> (or recalls globally if that is also null). See <c>MemoryScope</c>.
    /// </summary>
    public MemoryScope? Scope { get; init; }

    /// <summary>
    /// Per-request ranking intent (D3): <see cref="RankingIntent.Latest"/> favours fresh memories,
    /// <see cref="RankingIntent.Analog"/> favours structurally/semantically similar memories regardless of
    /// age (precedent retrieval). Applied over the configured <see cref="MemoryRankingOptions"/> for this
    /// recall only. Default â‡’ the configured weights unchanged.
    /// </summary>
    public RankingIntent Intent { get; init; } = RankingIntent.Default;

    /// <summary>
    /// Includes ranked retrieval diagnostics in returned memory-context sections when the selected
    /// provider supports them. Disabled by default so ordinary recalls retain their current payload
    /// and allocation profile.
    /// </summary>
    public bool IncludeDiagnostics { get; init; }

    /// <summary>
    /// Whether live recall honours a fact's valid-time window. Defaults to
    /// <see cref="ValidTimeMode.Ignore"/> â€” today's behaviour.
    /// </summary>
    /// <remarks>
    /// The default, <see cref="ValidTimeMode.Ignore"/>, is also what parity with upstream Python means: upstream
    /// has no valid-time gate on its live path. Nothing derives this value from <c>MemoryProfile</c>; set it here.
    /// </remarks>
    public ValidTimeMode ValidTime { get; init; } = ValidTimeMode.Ignore;

    /// <summary>
    /// Surfaces facts that <b>became due</b> since the last checkpoint, and facts about to expire,
    /// without being asked for them. Default off, and off is byte-identical.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything else in recall is <i>reactive</i>: it answers the question in front of it. A reminder
    /// is by definition off-topic â€” nobody asks "is there anything I should know?" â€” so a
    /// similarity-scored channel can never surface one. This is a <b>time-predicate</b> selection with
    /// no embedding and no similarity floor, and that absence is the specification rather than an
    /// optimisation.
    /// </para>
    /// <para>
    /// Only evaluated when <see cref="ValidTime"/> is <see cref="ValidTimeMode.Current"/>: firing reads
    /// a fact's valid-time window, and a store that is ignoring valid time has no window to read. Configured
    /// through <c>MemoryOptions.Recall</c>, setting this without <see cref="ValidTimeMode.Current"/> logs one
    /// warning and live recall does not fire; a per-request <see cref="RecallOptions"/> with the same mismatch
    /// simply does not fire. As-of recall fires without this gate. The default is off, which is also what parity with upstream means (upstream
    /// has no firing); nothing derives it from <c>MemoryProfile</c>.
    /// </para>
    /// </remarks>
    public bool ProspectiveFiring { get; init; }

    /// <summary>
    /// Budget for the DUE section â€” its own claimant, never competing with <see cref="MaxFacts"/>.
    /// </summary>
    /// <remarks>
    /// A separate budget because a volunteered reminder that loses a budget contest to a
    /// relevance-ranked fact has failed at precisely the thing it exists to do.
    /// </remarks>
    public int MaxDueItems { get; init; } = 5;

    /// <summary>A fact whose <c>valid_until</c> falls within this window of now renders as EXPIRING.</summary>
    public TimeSpan ExpiringWindow { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How far back to look for newly-due facts when no delta checkpoint is available.
    /// </summary>
    /// <remarks>
    /// Also the <b>clamp</b> on a checkpoint that is available: a caller returning after months away
    /// would otherwise flood the DUE section with everything that became true in the interim. Bounded
    /// three ways â€” this clamp, <see cref="MaxDueItems"/>, and visible truncation in section
    /// diagnostics.
    /// </remarks>
    public TimeSpan DueLookback { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Volunteers what is coming up: the owner's live facts that start in <c>(now, now + UpcomingWindow]</c>, in date
    /// order, in their own section. Default off, and off is byte-identical: the query is never issued.
    /// </summary>
    /// <remarks>
    /// <para>
    /// "Plan my prep for go-live week" does not resemble "I will be in Bariloche from December 9 to 13", so a
    /// similarity-scored recall never brings the trip, and the clash with the go-live is never seen. This is a
    /// <b>time-predicate</b> selection, like <see cref="ProspectiveFiring"/>: no embedding and no similarity floor.
    /// A fact starts at its <c>valid_from</c>, or at its <c>occurred_on</c> when it is an event.
    /// </para>
    /// <para>
    /// By default it fires only for a question that looks ahead (planning, scheduling, "this week", "upcoming",
    /// a future tense; see <see cref="UpcomingOnEveryRecall"/>), so a question about the past is not given a
    /// calendar it did not ask for. Cost when on: one owner-scoped read per such recall, its own budget
    /// (<see cref="MaxUpcomingItems"/>), never competing with <see cref="MaxFacts"/>.
    /// </para>
    /// </remarks>
    public bool Upcoming { get; init; }

    /// <summary>How far ahead <see cref="Upcoming"/> looks. 14 days by default.</summary>
    public TimeSpan UpcomingWindow { get; init; } = TimeSpan.FromDays(14);

    /// <summary>Budget for the upcoming section, its own claimant. 5 by default.</summary>
    public int MaxUpcomingItems { get; init; } = 5;

    /// <summary>
    /// Fires <see cref="Upcoming"/> on every recall rather than only for a question that looks ahead. Default off.
    /// </summary>
    public bool UpcomingOnEveryRecall { get; init; }

    /// <summary>
    /// Answers a question about a period with what is dated inside it. Default off, and off is byte-identical: the
    /// question is not parsed for a window and no query is issued.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The window comes from the question: "between December 7 and December 13", "on December 11", "this week",
    /// "next week", "the next 10 days", "tomorrow"; or from an event the question anchors it on: "go-live week" is
    /// the Monday-to-Sunday week of the owner's go-live, "launch day" the day of the launch, found by a dated fact
    /// that names it. The owner's live facts dated inside the window (an event on a day in it, or a stay that starts,
    /// ends or spans it) are recalled in their own section, in date order, and the window is reported on
    /// <c>MemoryContext.ResolvedTimeWindow</c>.
    /// </para>
    /// <para>
    /// A question that names a window is recalled against now, with the window's facts added; it does not take the
    /// as-of path of <c>MemoryOptions.ResolveTemporalQueries</c>, which answers a question about one past instant.
    /// A fact that is valid without an end (a job, a home) does not span every window: only bounded stays and
    /// dated events are window facts. Cost when on: a regex pass over the question, and for a resolved window one
    /// owner-scoped read (two for an anchored one).
    /// </para>
    /// </remarks>
    public bool TimeWindows { get; init; }

    /// <summary>Budget for the time-window section. 10 by default.</summary>
    public int MaxWindowItems { get; init; } = 10;

    /// <summary>
    /// Adds the owner's facts that overlap in time with the dated facts recalled for the question. Default off,
    /// and off is byte-identical: the query is never issued.
    /// </summary>
    /// <remarks>
    /// When recall brings "the go-live is on December 11", a trip from December 9 to 13 is the fact the person needs
    /// next to it, and nothing about it resembles the question. After the other sections resolve, their dated facts
    /// (events and bounded stays) give the windows; the owner's other live facts dated inside any of them are added
    /// in their own section. Overlap is in time only: whether two things clash is left to the reader, who sees both.
    /// Cost when on: one owner-scoped read per recall that recalled a dated fact.
    /// </remarks>
    public bool OverlapExpansion { get; init; }

    /// <summary>Budget for the overlapping section. 5 by default.</summary>
    public int MaxOverlapItems { get; init; } = 5;

    /// <summary>
    /// Add details of a recalled dated EVENT through its current decision-owned fact bindings.
    /// <c>null</c> (the default) follows identity: on where evidence-based identity runs, off where the previous resolver
    /// runs (no extra service call, query, model call or prompt bytes). <c>true</c> requires an identity-capable backend.
    /// One live read from at most 10 dated facts and 20 event identities; pending proposals are not followed. Extra facts
    /// have no invented similarity score and share the existing total context budget. Point-in-time recall rejects an
    /// explicit <c>true</c> rather than reading future identity state, and leaves the default off.
    /// </summary>
    public bool? EventDetails { get; init; }

    /// <summary>Maximum appended event details, 0 disables the read; supported range 0..64. Default 8.</summary>
    public int MaxEventDetailFacts { get; init; } = 8;

    /// <summary>
    /// Add the facts about a confirmed person the question names (ILC-33). Off unless <c>true</c>: a person named only inside
    /// facts gets no identity decision of their own yet, so a namesake can hide there; <c>true</c> requires an
    /// identity-capable backend. An index reaches the owner's people, at most 1,000 of them, with the names their facts were
    /// bound with kept on each owned person. A name counts as whole words, case and accents
    /// aside, and only when one confirmed person has it: a name two people share expands nothing, never a guess. At most
    /// 3 people per question; their live facts come through decision-owned fact bindings, newest first, pending proposals
    /// never followed. No model call; extra facts have no invented similarity score and share the existing context budget.
    /// Point-in-time recall rejects an explicit <c>true</c>.
    /// </summary>
    public bool? PersonDetails { get; init; }

    /// <summary>Maximum appended person details, 0 disables the reads; supported range 0..64. Default 8.</summary>
    public int MaxPersonDetailFacts { get; init; } = 8;

    /// <summary>
    /// With <see cref="PersonDetails"/> enabled, follow a named person's role in a surviving fact
    /// (for example, "Livia's mentor") to the other person's live subject facts. Requires owned,
    /// decision-backed bindings on both ends. Live recall only. Zero (default) does no extra work
    /// and changes no prompt bytes. Supported range 0..8.
    /// </summary>
    public int MaxRelatedPersonFacts { get; init; }

    /// <summary>
    /// Follows a recalled fact that connects the owner to someone or something, by a relation the question names, one hop
    /// to that one's own live facts: "Where does my sister live?" recalls "Anna | sister of | user" by similarity, and
    /// with this on also "Anna | lives in | Madrid", which shares no word with the question (SPEECH-RELATION-RECALL, found
    /// by the speech gate as B26). A connection has the owner on one side ("user", or "I" as the subject) and a short name
    /// on the other, and a word of its predicate in the question ("sister" of "sister of"). At most three connections are
    /// followed, one read each of that subject's facts; no model call. The facts added have no invented similarity score
    /// and share the existing context budget. 0 (default) is off and issues nothing; supported range 0..32. Point-in-time
    /// recall does not follow connections.
    /// </summary>
    public int MaxConnectionFacts { get; init; }

    /// <summary>
    /// Keeps a namesake's facts and messages out of recall (RECALL-NAMESAKE-LEAK, found by IKB-3): "How old is my dog?"
    /// no longer brings the sister's cat Luna's facts. When the recalled facts and messages are about two entities that
    /// share a name, and the question picks out one of them (by a relation it names, "my dog", or a spelling only that one
    /// has, "Vale"), the items about a namesake known as something else ("a cat" against "a dog") are dropped. A namesake
    /// with no known role is kept, and so is an item also about the one the question means. One bounded read, only when
    /// the recalled items link to two namesakes; no model call. Off (default): nothing is read and nothing changes.
    /// </summary>
    public bool NamesakeFilter { get; init; }

    /// <summary>
    /// Asks the identity reader which recalled lines are about a different person or thing that only shares a name with
    /// the one the question asks about, and leaves those out (RECALL-LINE-JUDGE, round 7 of the identity work). "What has
    /// Daniel Mensah asked for at the clinic?" no longer brings Pastor Daniel's church hall; "What does Auntie Esther do?"
    /// no longer brings the canoe named after her. The name words in play are the question's own capitalised words and the
    /// words of recalled names it says whole; every recalled entity, fact, relationship and profile line that says one of
    /// them (at most 40) is shown to the reader with the sentence it was said in, and only the lines it lists as about
    /// another one are dropped. One call a question that names someone, through the registered
    /// <c>IIdentityAdjudicator</c>; none when the question names no one, when no adjudicator is registered, or when the
    /// latency budget is spent. Any failure leaves the context as it was. Measured on 24 stored runs it had not seen
    /// before it was frozen: questions passed 205 to 349 of 532, none newly failed. Off (default): nothing is read or asked.
    /// Point-in-time recall also judges lines when enabled. The judge can only remove lines from the reconstructed context.
    /// </summary>
    public bool NamesakeLineJudge { get; init; }

    /// <summary>
    /// EVIDENCE-EDITOR: on a question that names a contested person (a name word two or more stored people hold, or one
    /// whose same-name mention evidence-based identity refused), one call to the registered <c>IIdentityAdjudicator</c>
    /// gets the question, every recalled line, the sessions those lines come from and the sessions that say the contested
    /// name, and writes the evidence for this question: lines about a different person with the same name and values a
    /// later message replaced leave, a needed fact the sessions show is added. Its lines become the recalled context
    /// (<see cref="Domain.MemoryContext.EditedEvidence"/>), rendered as one block. A filter that drops recalled lines cannot
    /// undo a merge of two people who share a name; a reader that writes the evidence with the question in view can.
    /// Measured offline on recorded prompts of three development stores (432 questions): questions passed 316 to 332
    /// (22 gained, 6 lost), namesake questions 33 to 44 of 72, prompts with a wrong person's or replaced value 55 to 38;
    /// not yet measured live. No call when the question names no contested person, when no adjudicator is registered,
    /// when the store cannot list its people, or when the latency budget is spent; any failure, or a reply it cannot
    /// read, leaves the context as it was. Runs after the namesake line judge. Off (default): nothing is read or asked.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool ContestedEvidenceEditor { get; init; }

    /// <summary>
    /// EDITOR-ALLQ: with <see cref="ContestedEvidenceEditor"/> on, the editor writes the evidence of every question recall has
    /// lines for, not only of a question that names a contested person (one call per question). Measured offline on the
    /// recorded prompts of three development stores (576 questions): passed 450 to 457 against the editor on contested
    /// questions alone, prompts with a wrong person's or replaced value 49 to 41. Off (default): only a question naming a
    /// contested person is edited. Nothing with the editor off.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool EvidenceEditorEveryQuestion { get; init; }

    /// <summary>
    /// EDITOR-HOP: with <see cref="ContestedEvidenceEditor"/> on, the editor is also shown the owner's sessions that say a
    /// stored name the recalled facts say and the question does not (at most four names, most said first, and six sessions,
    /// newest first), so a question that reaches a person through another ("where does my sister's husband work?") gets the
    /// second person's own sessions. Measured offline with <see cref="EvidenceEditorEveryQuestion"/> on the same 576
    /// questions: passed 457 to 480, multi-hop questions 58 to 73 of 96; requests 28% larger. Off (default): the editor sees
    /// the lines' sessions and those saying a name the question says. Nothing with the editor off.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool EvidenceEditorNameHop { get; init; }

    /// <summary>
    /// HOP-RANK (opt-in, measured on development data only): with <see cref="EvidenceEditorNameHop"/>, the hop's sessions are
    /// the ones whose best message saying a hop name also says most of the question's words (a fulltext ranking; the
    /// question's names and function words left out), not the most recent. A name said in dozens of sessions otherwise
    /// shows only its newest few, and the one that answers the question is cut by date. Without a backend that can rank
    /// message text, the most recent. Off by default.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool EvidenceEditorHopByQuestion { get; init; }

    /// <summary>
    /// R9-JUDGE-TURNS: with <see cref="NamesakeLineJudge"/> on, the reader is also shown the recalled conversation turns
    /// (<c>RelevantMessages</c>) that say a name in play, each as the sentences that say it (at most two, at most 12 turns
    /// beside the 40 lines), and a turn it lists as about a different one leaves the context too. In the stored runs of the
    /// v9 exam, 28% of the namesake facts the judge left in reached the answer on recalled turns and other lines it was not
    /// shown. Off (default): turns are not shown and the judge asks exactly what it asked before. Nothing with the judge off.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool NamesakeLineJudgeTurns { get; init; }

    /// <summary>
    /// AREAS-P2-JUDGE-PREFS: with <see cref="NamesakeLineJudge"/> on, the reader is also shown the recalled preferences
    /// (<c>RelevantPreferences</c>) that say a name in play, each as "[category] text" with the sentence it was said in,
    /// after the facts and before the relationships, within the same 40 lines and the same call; a preference it lists as
    /// about a different one leaves the context too. The judge read every other kind of recalled line, and preference lines
    /// carried 7 of the namesake facts shown in the stored judge-on runs. Development data, not a claim: on a paired replay of
    /// the judge's calls over 168 stored questions (v6, and v9 already read), questions passed 104 to 109, no needed fact lost, namesake facts
    /// on preference lines 7 to 0. On (default) since 12 December 2026; off: preferences are not shown and the judge asks
    /// exactly what it asked before. Nothing with the judge off.
    /// </summary>
    public bool NamesakeLineJudgePreferences { get; init; } = true;

    /// <summary>
    /// R9-REL-BY-ID: with <see cref="MaxRelationships"/> above zero, the connections recall adds for the people and things
    /// the recalled facts name are found by identity, not by name, wherever identity has placed the fact: a recalled fact
    /// bound to an entity (an identity binding, or ABOUT) brings that entity's connections, and its names are not looked
    /// up. A fact bound to nothing is looked up by its names as before, so a fact identity has not placed loses nothing.
    /// "Ana Ruiz works at Atlas", bound to Ana Ruiz, no longer brings the
    /// connections of every Ana. One read of the recalled facts' bound entities. Off (default): connections are found by
    /// the recalled entities and every name the recalled facts say, as before.
    /// </summary>
    public bool RelationshipsByBoundIdentity { get; init; }

    /// <summary>
    /// R9-QUESTION-RESOLVE: with person details on, a name the question says that two or more people hold ("Ana"), or that a
    /// role title alone borders ("Auntie Ana"), is resolved to one of them when the question's own words single that one out:
    /// a title that is one holder's other name ("Aunt Ana"), or a relation ("my sister Ana") that fits what exactly one
    /// confirmed holder, or one group an open decision has not told apart, is known as. The chosen person's facts are added
    /// to the recalled ones, and, with <see cref="NamesakeLineJudge"/>, the judge is told who the question means and which
    /// other holders it rules out. When the evidence does not single out one confirmed person the name stays unresolved: no
    /// guess, and recall is as without the option. In the v9 runs 25 of 75 failed answers asked about such a name. One more
    /// read when a contested name is said; none otherwise. Off (default): nothing is read and nothing changes.
    /// </summary>
    public bool ResolveContestedNames { get; init; }

    /// <summary>
    /// Gives the places IBP-1 frees back to the next entities (IBP-1b). The prompt shows each entity line once: entities
    /// that render alike (one thing stored as several, same name, type and description) fold into one line, and without
    /// this the folded places stay empty. On: the entity search asks for up to twice <see cref="MaxEntities"/> (at most 16
    /// more), folds the alike ones keeping the most relevant, and keeps <see cref="MaxEntities"/> distinct entities, so
    /// recall returns more different things for the same limit. Off (default): recall returns what it returns today.
    /// </summary>
    public bool FillFoldedEntityPlaces { get; init; }

    /// <summary>
    /// Reports aged-out memory as a stated absence when a fact section comes back thin. Default off,
    /// and off is byte-identical.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Forgetting already works and is <b>invisible</b>: decay prunes, recall returns less, and the
    /// agent answers as though it had never known â€” indistinguishable, to the person asking, from never
    /// having been told. This makes the gap sayable.
    /// </para>
    /// <para>
    /// The probe runs <b>only on thin recalls</b> and only when a query embedding exists, so a
    /// well-answered turn pays nothing. What surfaces is a summary â€” topic, count, dates â€” never the
    /// forgotten content itself, because rendering that would undo the forgetting.
    /// </para>
    /// </remarks>
    public bool LegibleForgetting { get; init; }

    /// <summary>Candidate cap for the decayed-fact probe.</summary>
    public int TombstoneProbeTopK { get; init; } = 10;

    /// <summary>
    /// Which projection features render what the store knows but the renderers discard. All off by
    /// default, and off is byte-identical.
    /// </summary>
    /// <remarks>
    /// Left at <see cref="MemoryProjectionOptions.Default"/>, a request inherits the application-level
    /// value configured on <c>MemoryOptions</c> â€” the same reference-equality inheritance
    /// <c>MemoryOptions.Recall</c> uses, so "the caller did not ask" stays distinguishable from "the
    /// caller asked for the defaults".
    /// </remarks>
    public MemoryProjectionOptions Projection { get; init; } = MemoryProjectionOptions.Default;

    /// <summary>Default singleton instance.</summary>
    public static RecallOptions Default { get; } = new();

    /// <summary>
    /// The recall half of the configuration the sealed who's-who reads measured (the scenario tool's <c>S60PEWKLAE</c>
    /// variant is built from this method; v18s measured it): the fact-selection reader over a pool of
    /// <see cref="DefaultFactSelectionPool"/> facts showing only its picks, the namesake line judge (preferences left to the
    /// reader), ten past conversation messages with those a later correction partly closed withheld and six of the past
    /// reader's picks kept, and the relation anchor (<see cref="FactSelectionRelationAnchor"/>) shown the owner's connections
    /// (<see cref="FactSelectionRelationEdges"/>). Until v18s it held neither of the last two (the v14s to v17s reads,
    /// <c>S60PEWKL</c>). Until 27 Dec 2026 it also offered ten facts of whom the question refers to after the pool
    /// (<see cref="FactSelectionReferentLane"/>); asked without that lane on two sealed stores (v21s, LANE-OFF) it passed
    /// the same 149 of 200 prompts, with the same 42 carrying a wrong person's or a stale fact, for one model call fewer per
    /// recall and about a third less recall input, so it turns the lane off and the lane stays an option. Opt-in: every other value
    /// stays as set, and the defaults do not change. It makes model calls at recall time (the readers, the anchor and the
    /// judge).
    /// Its reader calls that do not need each other start together (<see cref="ReadersTogether"/>): on a live sample of
    /// 50 recalls (v20s, 26 Dec 2026) the median recall took 1.8 s instead of 2.6 s, 47 of 50 faster, no call refused, and
    /// on three recorded reads every prompt was byte-identical. It needs an identity adjudicator that takes three calls at
    /// once (<c>ChatIdentityAdjudicator</c> takes eight by default).
    /// It turns <see cref="PersonDetails"/> and <see cref="EventDetails"/> off, so the facts block holds only what the reader
    /// picked: on three sealed stores (24 Dec 2026, ONE-GATE) that removed a quarter of the fact lines and seven prompts
    /// carrying a wrong person's or a stale fact, for no needed fact lost. The identity arms that measured the stack before
    /// then had both on; they wrote with <c>LlmExtractionOptions.ApplyIdentityCoverage()</c> and resolved with
    /// <c>IdentityResolutionOptions.ApplyCoverageProfile()</c>.
    /// Since 28 Dec 2026 (ENTITIES-AFTER-PICKS) it leaves the entities block out once the reader's reply was read
    /// (<see cref="FactSelectionDropsEntities"/>): replayed on four recorded sealed stores (both writer models), 9 more
    /// prompts passed and 1 fewer of 442, and prompts carrying a wrong person's or a stale item fell from 63 to 52, with no
    /// model request changed.
    /// Since 30 Dec 2026 (PICK-CAP) it keeps up to 20 of the reader's picks, not the first <see cref="MaxFacts"/>
    /// (<see cref="FactSelectionPickCap"/>): replayed on two recorded sealed stores (v25s fold 0, both writer models), 2 more of
    /// 246 question-reads passed (history questions), none fewer, and prompts carrying a wrong person's or a stale item stayed at
    /// 34, with no model request before the answer changed. The gain is below what one fold can confirm (about 3.5); it is kept
    /// as a wiring fix: the reader chose those lines for the question.
    /// It sets <see cref="NamesakeLineJudgePreferences"/> false because its sealed reads measured the stack that way, so
    /// recalled preference lines reach the prompt without the judge. The default (true) was measured with the judge alone,
    /// before the fact-selection reader existed, and stays the value a host gets when it turns the judge on without this
    /// method. Whether this stack gains from judged preferences is not measured.
    /// Idempotent. Returns a new instance.
    /// </summary>
    public RecallOptions WithMeasuredSelection() => this with
    {
        PersonDetails = false,
        EventDetails = false,
        NamesakeLineJudge = true,
        NamesakeLineJudgePreferences = false,
        FactRerankPool = DefaultFactSelectionPool,
        FactSelectionReader = true,
        FactSelectionPicksOnly = true,
        PastConversationMessages = 10,
        PastMessagesWithheldWhenPartlyCorrected = true,
        PastMessagesKept = 6,
        FactSelectionReferentLane = 0,
        FactSelectionRelationAnchor = true,
        FactSelectionRelationEdges = true,
        ReadersTogether = true,
        FactSelectionDropsEntities = true,
        FactSelectionPickCap = 20,
    };

    /// <summary>
    /// G5 "hard" tier. After the similarity-ranked facts are chosen, also returns every fact sharing
    /// their canonical predicates, so a relation arrives <b>whole</b>. Default off.
    /// </summary>
    /// <remarks>
    /// Top-K is a relevance cutoff and gives no completeness guarantee, so aggregation questions
    /// ("how many...", "list all...") cannot be answered from it: missing one of five matching facts
    /// silently yields four. Enable this when the question is an aggregation; it widens the context,
    /// so it is not the default.
    /// </remarks>
    public bool ExpandFactsByPredicate { get; init; }

    /// <summary>Cap on facts returned by predicate expansion. Unbounded completeness would exhaust the budget.</summary>
    public int MaxExpandedFacts { get; init; } = 100;

    /// <summary>
    /// Restricts recalled reasoning traces by outcome: <c>true</c> successful only, <c>false</c>
    /// failed only, <c>null</c> (default) no filter.
    /// </summary>
    /// <remarks>
    /// The repository and its Cypher have always supported this, and automatic recall passed a
    /// hardcoded <c>null</c>, so nothing could ever reach it â€” a built, plumbed, unreachable option.
    /// It is now honoured on both recall paths: live and point-in-time (<c>AssembleContextAsOfAsync</c>,
    /// which forwarded a hardcoded <c>null</c> of its own for longer than the live path did).
    /// <para>
    /// It matters because a recalled trace is presented to the reader as precedent with nothing
    /// marking it as a failure, so imitating reasoning that did not work is worse than recalling
    /// nothing. Upstream <c>neo4j-labs/agent-memory</c> treats this as correctness rather than tuning
    /// and defaults its equivalent to successful-only. The default here stays at today's behaviour
    /// because nothing becomes a default before it is measured, and the trace surface has never been
    /// measured at all â€” it has carried a recall budget of zero in every quality run to date.
    /// </para>
    /// </remarks>
    public bool? SuccessfulTracesOnly { get; init; }

    /// <summary>
    /// Also expand on the relations the query text itself names, not only those the top-K surfaced.
    /// </summary>
    /// <remarks>
    /// Requires <see cref="ExpandFactsByPredicate"/>. Expansion makes one relation complete, but it can
    /// only widen predicates similarity already nominated, so a question naming several relations
    /// ("did I buy, assemble, sell, or fix...") reaches only whichever of them retrieval happened to
    /// surface. This resolves the question's own verbs instead. Off by default: it widens the context,
    /// and nothing is a default here until it has been measured.
    /// </remarks>
    public bool ResolveQueryRelations { get; init; }

    /// <summary>
    /// E-1. Also returns facts filed under a <b>different name for the same thing</b>, when the
    /// conversation declared the two names equal. Default off.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Similarity cannot cross an alias. "How many deliveries were taken at the new flat" does not
    /// retrieve "took a delivery at the place on Ferrow Row", because as strings those have nothing
    /// in common â€” and no embedding, threshold or re-ranker fixes that, since there is no similarity
    /// to find. Three measured interventions confirmed it: the write-side edge left the census
    /// exactly flat, and a hop re-ranker over the same edges made the vertical worse, because
    /// re-ranking can only reorder candidates retrieval already returned.
    /// </para>
    /// <para>
    /// <b>What makes this tractable is that the bridge is itself retrievable.</b> The declaration
    /// ("the new flat is the place on Ferrow Row") contains the asked-about name, so similarity finds
    /// THAT even when it cannot find the deliveries. One hop from it â€” out to the entity, back to the
    /// entity's other facts â€” reaches everything filed under either name.
    /// </para>
    /// <para>
    /// <b>Only entities carrying a declared alias are traversed</b>, which is the difference between
    /// this and the re-ranker that harmed. Hopping every <c>:ABOUT</c> edge pulls in facts related by
    /// nothing but sharing a subject, and measurably displaces better evidence; hopping only where an
    /// identity was actually asserted adds the facts the question needs and no others.
    /// </para>
    /// </remarks>
    public bool ExpandFactsByIdentity { get; init; }

    /// <summary>Cap on facts returned by identity expansion.</summary>
    /// <remarks>
    /// An alias sits on an entity, and an entity can carry many facts, so an uncapped hop would let
    /// one popular referent spend the whole budget. Separate from
    /// <see cref="MaxExpandedFacts"/> so the two expansions cannot mask each other's cost.
    /// </remarks>
    public int MaxIdentityExpandedFacts { get; init; } = 50;
}
