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

    /// <summary>
    /// In owner-only current recall, mark exact withdrawn statements in user messages with an ellipsis.
    /// A directly qualified subject or a still-current role can remain as a verbatim excerpt
    /// when the activity sharing that subject was withdrawn.
    /// If only the activity was filed here, its full quote can also preserve a separate role
    /// sentence as written or the qualifier distinguishing a namesake.
    /// For an explicit correction, the original person observation can verify
    /// a short description or reference before the withdrawn main action.
    /// The excerpt makes no identity decision.
    /// With repeated-role preservation, checking overlapping or disputed role quotes
    /// can add one bounded Neo4j read per page. A disputed name stays unresolved.
    /// With strict writer corrections and relative-clause confirmation, verifying an
    /// embedded activity can require extra reads. Both chat sections withhold the
    /// affected message if verification fails or an original-only view cannot use an excerpt.
    /// Disabled by default. When disabled, there is no evidence read and the original text is unchanged.
    /// </summary>
    public bool OmitWithdrawnStatements { get; init; }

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
    /// When a simple live question asks about a named person's action and the extra
    /// person details contain a current match, omit unrelated additions. Preserves
    /// the original retrieval. Requires <see cref="PersonDetails"/>. Off by default,
    /// with no additional reads, filtering, model calls or changed prompt bytes.
    /// </summary>
    public bool FocusPersonDetails { get; init; }

    /// <summary>
    /// Restrict optional live person details to a single present action. Require
    /// an owned, unique subject and an answer that fits, including the verified
    /// role for a related person. Alone, it does not filter ordinary search or messages.
    /// Counts retained facts and additions together against <see cref="MaxFacts"/>.
    /// If one side of a verified pair is ranked, only its missing partner needs a slot.
    /// A trailing current-time phrase can qualify the requested action.
    /// Off by default, with no extra reads, filtering or changed prompt bytes.
    /// </summary>
    public bool PersonActionOnly { get; init; }

    /// <summary>
    /// In single-action mode, verify a ranked role and its matching activity.
    /// A specific action requested by a full personal name also requires an
    /// independently supported, unique current match. A nearby verb can trigger
    /// verification of a search hit for a named person or a ranked role even
    /// when the question cannot add an answer.
    /// A complete present-tense request about a role can also retrieve a
    /// proven pair. Without a recognized action, a ranked relationship can
    /// trigger a bounded name check for ambiguous activities by its holder.
    /// With the Neo4j identity store, a ranked relationship between two full names
    /// mentioned by role or holder also needs settled endpoints and a live source.
    /// The same read checks the subjects of ranked activities under that holder's
    /// name, even if the question asks about a different activity.
    /// When only activities rank for a known role, verification can read names
    /// and person details even with a full fact section. If the stored link
    /// identifies a shared name, withhold matching activities unless a
    /// further bounded read confirms them in the same original statement.
    /// A unique direct ranked answer also needs this source check. When no
    /// role is ranked, this costs one additional bounded Neo4j read.
    /// The original decision revision must contain each target message's
    /// unchanged text. Missing or edited statements can remove a hit.
    /// With repeated-role preservation, an unfamiliar relationship word between
    /// full names can add one bounded dispute lookup. A live dispute can require
    /// the same ranked activity checks as a recognized role.
    /// For current, owner-only person recall with a positive related budget.
    /// Unverified hits are left out of the fact section. Messages are unchanged. Off by default with no
    /// additional matching, reads, calls or changed prompt bytes.
    /// </summary>
    public bool VerifyRankedPersonActions { get; init; }

    /// <summary>
    /// In current owner-only person action recall with <see cref="VerifyRankedPersonActions"/>,
    /// check the selected full-name activities and relationships against their live bindings,
    /// cited messages and supporting facts. Applies to search results and graph additions.
    /// An English role reference includes simple activities under shared full
    /// names even when the relationship is absent or the verb is unrecognized.
    /// This can add one bounded name lookup when no directory is available.
    /// A recognized family role and activity verb can add one lookup for
    /// current relationships and another live batch to verify the holder.
    /// A missing binding can veto the activity even if the role did not
    /// rank. A failed lookup can withhold all candidates for that verb.
    /// Also recognize complete current object requests inside an English
    /// question and generic requests for kinds of things. These can trigger
    /// the same lookup and pair selection as a direct question.
    /// With no ranked facts, a single literal object noun can restrict the
    /// verified graph answer. The noun must match the final word exactly.
    /// A single trailing present qualifier such as “now” keeps the same restriction.
    /// With exactly one ranked relationship or matching activity and room for
    /// its counterpart, a literal role question can complete the pair. This
    /// can add a bounded traversal, a name check and live source verification.
    /// With <see cref="CompleteRankedPersonPair"/> the same literal check can enable
    /// the pair exchange on a full page of two activities by the same person.
    /// This does not classify or suppress unrelated ranked results.
    /// With no ranked facts, an explicit single-action role question can
    /// recover a link behind a full detail page. Requires two fact slots,
    /// a detail cap of at least two and additive mode off. Can add one
    /// bounded subject lookup and a name check on a successful traversal.
    /// Direct role and activity corrections can add three bounded reads for
    /// competing people, types and roles across the selected batch. Direct
    /// corrections need writer role qualification enabled on the reader.
    /// Uses two bounded store reads and, for reciprocal references, up to two
    /// additional batch reads of names and decisions. A standalone family
    /// declaration with a named source on the later action adds a batch
    /// check of those full-name confirmations. Off by default with no extra
    /// matching, queries, calls or prompt changes. Does not filter conversation text.
    /// </summary>
    public bool VerifyPersonActionSources { get; init; }

    /// <summary>
    /// With <see cref="VerifyPersonActionSources"/>, omit the two literal activity endings
    /// from recalled chat when ranked recall withholds both and an independent live check
    /// verifies the requested relationship but neither activity. Applies to current, owned
    /// related-person questions only. Both source messages must appear somewhere in recent
    /// or relevant chat. All copies must agree. A lone citation is left intact.
    /// Both claims can still be true. Never changes the archive.
    /// With diagnostics, the relevant facts section reports a completed
    /// omission through <c>UnverifiedActivityPairOmitted</c>. If both sources contain
    /// the name and literal endings but cannot be safely shortened, diagnostics
    /// can also run the checks below and report <c>UnverifiedActivityPairVisible</c>.
    /// Can add one bounded verification of three facts and one read of up to 32 owned
    /// recent messages for the session. Off by default with no additional
    /// lookups, filtering or prompt changes.
    /// </summary>
    public bool OmitUnverifiedActivityPair { get; init; }

    /// <summary>
    /// With <see cref="VerifyPersonActionSources"/>, allow a missing relationship
    /// to replace one other verified activity by the same person when the ranked
    /// page is full and already includes the requested action. The whole activity
    /// set and relationship must be verified and the pair must fit the caller's
    /// budget. With family declarations enabled, each activity can independently
    /// prove its link to an earlier introduction. With
    /// <see cref="IncludeAdditivePersonActions"/>, a focused question can also
    /// regain a missing relationship after live checks have removed one
    /// different, unsupported activity by that holder. This requires a fresh
    /// check of the selected sources, relationship and names. Other activities
    /// keep their own relevance decisions. Off by default. Off adds no read,
    /// ranking change or prompt bytes.
    /// </summary>
    public bool CompleteRankedPersonPair { get; init; }

    /// <summary>
    /// Opt-in. With <see cref="PersonActionOnly"/>, when search ranks no fact and the person-question checks add none,
    /// answer from the graph instead of from the question's wording. The question must name exactly one confirmed
    /// person (the anchor). A possessive ("Dev Marsh's aunt", "the aunt of Dev Marsh") follows the anchor's own stored
    /// relationship with that word to exactly one confirmed person, and the relationship joins the answer. The answer
    /// is that person's live, identity-bound claims that share a content word with the question, or all of them when
    /// the question asks only what the person does, within <see cref="MaxFacts"/>. A claim that an undecided same-name
    /// claim contradicts is left out. Anything unclear adds nothing. Current valid time and an owner-only scope only.
    /// Off by default. Off adds no read and changes no ranking or prompt byte.
    /// </summary>
    public bool AnswerFromGraphAnchor { get; init; }

    /// <summary>
    /// In live-source person action recall, verify the main action separately
    /// from a human confirmation or a host's verified key for the returning actor.
    /// A short descriptive aside can accompany the name. An unsupported activity
    /// can be withheld. For keyed returns, each verification can recheck up to
    /// eight decisions with at most two owner-only reads each and one further
    /// group read. Direct corrections are checked with the selected facts.
    /// For a focused full-name request, other simple ranked activities by
    /// that name also require source checks. Retaining a ranked answer from
    /// the introduction after another activity fails can add a source batch,
    /// a traversal and a name lookup within the remaining time budget.
    /// For a single current activity requested by name, an explicit denial
    /// of that action on the same object under the same owner can veto the
    /// answer in the live read, even when the denial has no actor binding.
    /// More than 64 matching periods also withhold the answer. This can
    /// suppress a valid namesake. Chat history is unchanged.
    /// With family declarations enabled, one separately verified activity
    /// can answer a broad question through that relationship. This requires
    /// one more read to recheck the declaration and the activity together.
    /// That group read repeats any directory lookups used to verify the
    /// actors, so a new or changed match can veto an earlier approval.
    /// For a single directory-confirmed action, strict subject correction
    /// checks can use the new assertion's verb after a correction label.
    /// The live query verifies the actual supersession and both sources.
    /// For selected actions it also rechecks each applicable directory
    /// match. Only the affected decision loses its authority on conflict.
    /// Requires <see cref="VerifyPersonActionSources"/>. Off by default.
    /// Off adds no matching, reads, calls or prompt changes.
    /// </summary>
    public bool VerifyReviewedPersonActions { get; init; }

    /// <summary>
    /// In current owner-only <see cref="PersonActionOnly"/> recall with
    /// <see cref="VerifyRankedPersonActions"/>, prefer a requested activity over
    /// another activity by the same person when the store can prove both and
    /// the relationship that introduced them. A question naming a person by a
    /// role also requires the relationship in the ranked results and room for
    /// both facts. With live source checks and family declarations enabled,
    /// the relationship can precede both activities. Off by default. Off adds no
    /// reads, changes no ranks and leaves the prompt unchanged.
    /// </summary>
    public bool PrioritizeVerifiedPersonAction { get; init; }

    /// <summary>
    /// Allow a broad question about a related person's activities to add a complete verified set.
    /// Ambiguous modifiers next to a name can prevent the lookup.
    /// Matching search hits keep their rank. Only missing facts consume additional space.
    /// Later activities can each rely on an independent confirmation against the original introduction.
    /// Requires current owner-only recall, <see cref="PersonActionOnly"/> and sufficient fact and text budgets.
    /// Off by default. When off, no additional evidence is read and the original prompt is unchanged.
    /// </summary>
    public bool IncludeRelatedActivities { get; init; }

    /// <summary>
    /// With <see cref="IncludeRelatedActivities"/> and strict ranked source verification, allow
    /// two activities with the same verb when the same user explicitly adds the second one
    /// in the next message. The relationship and both answers must fit together.
    /// On an empty ranked page with room for all three, a question specifying
    /// an object noun can also trigger the bounded group check. Both objects
    /// must independently match the literal restriction. This expansion
    /// requires an unprojected page and, in judge mode, a group vote.
    /// With family declaration checks enabled, each activity can independently cite
    /// the same standalone introduction. With <see cref="VerifyReviewedPersonActions"/>,
    /// the same person can also be identified by two independent, current
    /// directory matches on consecutive, fully quoted statements.
    /// With <see cref="CompleteRankedPersonPair"/>,
    /// a focused role question can exchange a third verified activity by the same
    /// person for the missing relationship or answer on a full three-fact page.
    /// With <see cref="CompleteRankedPersonPair"/>, a two-slot role question restricted
    /// by an object noun can trigger the bounded holder lookup. Two competing hits for
    /// that holder and verb are withheld when there is no room for their relationship.
    /// Off by default. Off adds no reads and leaves ranking and prompt bytes unchanged.
    /// </summary>
    public bool IncludeAdditivePersonActions { get; init; }

    // A wider candidate page must not authorize a set that cannot be
    // judged as a group or would exceed the caller's original limit.
    internal bool SuppressLiteralActivitySet { get; init; }

    /// <summary>
    /// With <see cref="PersonDetails"/> enabled, follow a named person's role in a surviving fact
    /// (for example, "Livia's mentor") to the other person's live subject facts. Requires owned,
    /// decision-backed bindings on both ends. Live recall only. Zero (default) does no extra work
    /// and changes no prompt bytes. Supported range 0..8.
    /// </summary>
    public int MaxRelatedPersonFacts { get; init; }

    /// <summary>
    /// Restrict additional related-person facts to the action in the question before applying the
    /// related fact cap. Uses the read-side relation vocabulary and regular English present forms.
    /// Unmatched actions add nothing. Requires <see cref="MaxRelatedPersonFacts"/> above zero.
    /// Off by default, with no extra reads, model calls, filtering or prompt changes.
    /// </summary>
    public bool FocusRelatedPersonFacts { get; init; }

    /// <summary>
    /// Under a bounded oldest-first budget, prefer a supported role and its single requested
    /// detail over unrelated additions from the same person lookup. Requires focused related facts
    /// with a limit of one. Does not displace original search results. Off by default, with no
    /// extra lookup, filtering or change to prompt bytes. On, the existing relationship lookup
    /// may run before truncation even where truncation would otherwise have removed the role.
    /// </summary>
    public bool PrioritizeRelatedPair { get; init; }

    /// <summary>
    /// When a role's object names several people, let its verified binding identify the holder.
    /// Requires <see cref="FocusRelatedPersonFacts"/> and room for related facts. The store must
    /// independently confirm the detail under that person. Off by default, with no extra reads,
    /// filtering, model calls or prompt changes.
    /// </summary>
    public bool ResolveRelatedByBinding { get; init; }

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
    /// R9-JUDGE-TURNS: with <see cref="NamesakeLineJudge"/> on, the reader is also shown the recalled conversation turns
    /// (<c>RelevantMessages</c>) that say a name in play, each as the sentences that say it (at most two, at most 12 turns
    /// beside the 40 lines), and a turn it lists as about a different one leaves the context too. In the stored runs of the
    /// v9 exam, 28% of the namesake facts the judge left in reached the answer on recalled turns and other lines it was not
    /// shown. Off (default): turns are not shown and the judge asks exactly what it asked before. Nothing with the judge off.
    /// </summary>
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
    /// R9-JUDGE-IDENTITY: with <see cref="NamesakeLineJudge"/> on, each recalled fact (and, with
    /// <see cref="NamesakeLineJudgeTurns"/>, each recalled turn) the reader is shown carries what identity recorded about it:
    /// who the line is about, with what that one is known as ("about"), and the others identity has not yet told apart
    /// from that one ("undecided"). The reader is told these records are usually right but can be wrong. The judge read text
    /// only; in the v9 runs 40% of the namesake facts it left in sat on lines identity had already placed. One more read
    /// a judged question. Lines with no record are shown as before; off (default), the judge asks exactly what it asked.
    /// </summary>
    public bool NamesakeLineJudgeIdentity { get; init; }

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
