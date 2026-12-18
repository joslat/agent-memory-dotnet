using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// Represents the assembled memory context for an agent run.
/// </summary>
public sealed record MemoryContext
{
    /// <summary>
    /// Session identifier for this context.
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>
    /// Recent conversation messages.
    /// </summary>
    public MemoryContextSection<Message> RecentMessages { get; init; } =
        MemoryContextSection<Message>.Empty;

    /// <summary>
    /// Semantically relevant past messages.
    /// </summary>
    public MemoryContextSection<Message> RelevantMessages { get; init; } =
        MemoryContextSection<Message>.Empty;

    /// <summary>
    /// Relevant entities.
    /// </summary>
    public MemoryContextSection<Entity> RelevantEntities { get; init; } =
        MemoryContextSection<Entity>.Empty;

    /// <summary>
    /// Relevant preferences.
    /// </summary>
    public MemoryContextSection<Preference> RelevantPreferences { get; init; } =
        MemoryContextSection<Preference>.Empty;

    /// <summary>
    /// Relevant facts.
    /// </summary>
    public MemoryContextSection<Fact> RelevantFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>
    /// Facts that became true since the last checkpoint, volunteered rather than asked for (30.7).
    /// </summary>
    /// <remarks>
    /// Its own section, and its own budget, because a reminder that competes with relevance-ranked
    /// facts for space has already lost the thing it exists to do. A fact appearing here is dropped
    /// from <see cref="RelevantFacts"/> so it is never rendered twice.
    /// </remarks>
    public MemoryContextSection<Fact> DueFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>Facts whose real-world validity closes soon (30.7).</summary>
    public MemoryContextSection<Fact> ExpiringFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>
    /// Facts that start soon, volunteered for a question that looks ahead (<c>RecallOptions.Upcoming</c>).
    /// </summary>
    /// <remarks>
    /// Its own section and budget, like <see cref="DueFacts"/>: selected by date, never by similarity. A fact that
    /// appears here is dropped from <see cref="RelevantFacts"/> so it is never rendered twice.
    /// </remarks>
    public MemoryContextSection<Fact> UpcomingFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>
    /// Facts dated inside the period the question names (<c>RecallOptions.TimeWindows</c>); the period is
    /// <see cref="ResolvedTimeWindow"/>.
    /// </summary>
    public MemoryContextSection<Fact> WindowFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>
    /// Facts that overlap in time with the dated facts recalled for the question (<c>RecallOptions.OverlapExpansion</c>).
    /// </summary>
    public MemoryContextSection<Fact> OverlappingFacts { get; init; } =
        MemoryContextSection<Fact>.Empty;

    /// <summary>
    /// Topics the system used to know about and has let go of (30.8) — a stated absence, not the
    /// forgotten content.
    /// </summary>
    /// <remarks>
    /// Not a <c>MemoryContextSection</c>, deliberately: these are not recalled items competing for the
    /// retrieval budget, they are a note <i>about</i> what is missing. Giving them a section would put
    /// them on the same footing as memory the agent actually has.
    /// </remarks>
    public IReadOnlyList<ForgottenTopicSummary> ForgottenTopics { get; init; } =
        Array.Empty<ForgottenTopicSummary>();

    /// <summary>
    /// Similar past reasoning traces.
    /// </summary>
    public MemoryContextSection<ReasoningTrace> SimilarTraces { get; init; } =
        MemoryContextSection<ReasoningTrace>.Empty;

    /// <summary>
    /// Optional GraphRAG-derived context.
    /// </summary>
    public string? GraphRagContext { get; init; }


    /// <summary>
    /// The canonical relations this turn's question resolved to, empty when resolution was off or
    /// matched nothing.
    /// </summary>
    /// <remarks>
    /// Distinguishes "predicate expansion had nothing to expand" from "expansion ran and did not
    /// help", which need opposite responses — a missing vocabulary entry versus a retrieval or
    /// reading problem. The resolution was previously computed inline and discarded, so no report
    /// could tell the two apart: a question failing because its verb is absent from the table looked
    /// identical to one failing for any other reason. Verified by hand on the n=50 losses, where
    /// <c>service</c>/<c>serviced</c> turned out to be absent entirely and <c>has</c> is a
    /// deliberate query stop form.
    /// </remarks>
    public IReadOnlyList<string> ResolvedQueryRelations { get; init; } = Array.Empty<string>();

    /// <summary>
    /// The GraphRAG passages behind <see cref="GraphRagContext"/>, with their scores and source ids.
    /// </summary>
    /// <remarks>
    /// Every other memory surface contributes typed items that evidence accounting can attribute;
    /// GraphRAG contributed one opaque string, so it could not be scored, attributed, or shown to
    /// have helped or harmed - which is the most plausible reason its recall budget was set to zero
    /// and left there.
    /// <para>
    /// The information was never missing. <c>GraphRagContextItem</c> already carried
    /// <c>SourceNodeIds</c>, <c>Score</c> and <c>Metadata</c>; the assembler joined the text and
    /// discarded the rest. This retains them. <see cref="GraphRagContext"/> is unchanged, so nothing
    /// the reader sees moves - the addition is instrumentation, not a retrieval change.
    /// </para>
    /// </remarks>
    public IReadOnlyList<GraphRagContextItem> GraphRagItems { get; init; } =
        Array.Empty<GraphRagContextItem>();

    /// <summary>
    /// The blend mode that produced this context. Determines which sources were retrieved
    /// (see <see cref="RetrievalBlendMode"/>) and the order in which memory and GraphRAG-derived
    /// context are rendered by formatters. Defaults to <see cref="RetrievalBlendMode.Blended"/>.
    /// </summary>
    public RetrievalBlendMode BlendMode { get; init; } = RetrievalBlendMode.Blended;

    /// <summary>
    /// UTC timestamp when the context was assembled.
    /// </summary>
    public required DateTimeOffset AssembledAtUtc { get; init; }

    /// <summary>
    /// True when the configured context budget forced items (or the GraphRAG block) to be dropped while
    /// assembling this context. False when everything fit within the budget (or no budget was configured).
    /// Surfaced to callers via <c>RecallResult.Truncated</c>.
    /// </summary>
    public bool Truncated { get; init; }

    /// <summary>
    /// At least one section was abandoned because the recall latency budget expired (rank 13).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Separate from <see cref="Truncated"/>, which means something else.</b> Truncation is the
    /// context budget trimming items that were retrieved; this is a retrieval that never came back.
    /// A caller told only "truncated" would reasonably conclude the memories exist and were dropped
    /// to fit — here they may exist and were never looked at.
    /// </para>
    /// <para>
    /// Which sections were lost is on their own diagnostics. This flag exists so a caller can notice
    /// at all without inspecting every section, because a partial context that looks complete is
    /// worse than a slow one: the answer is given confidently from memory that was never consulted.
    /// </para>
    /// </remarks>
    public bool LatencyBudgetExceeded { get; init; }

    /// <summary>
    /// The query needed an embedding to search with, was not blank, and none could be made: the embedding provider
    /// failed or returned nothing. The vector searches did not run, so empty semantic sections mean "not searched",
    /// not "nothing stored".
    /// </summary>
    /// <remarks>
    /// <para>
    /// The embedding orchestrator turns a failed generation into an empty vector so that recall does not throw when a
    /// provider blinks, and it returns the same empty vector for a blank query, which has nothing to embed. Without
    /// this flag the two were indistinguishable, and an embedding outage read to every consumer, and to the model,
    /// exactly like an owner with no memories.
    /// </para>
    /// <para>
    /// False for a blank query, for a caller-supplied <see cref="RecallRequest.QueryEmbedding"/>, and for a recall that
    /// needs no vector. Setting it changes nothing else about the recall.
    /// </para>
    /// </remarks>
    public bool QueryEmbeddingUnavailable { get; init; }

    /// <summary>
    /// Set when the query named a past time and recall was routed bitemporally as a result (R4).
    /// Null on an ordinary recall, and null when the caller asked for an as-of recall explicitly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is a witness, not decoration.</b> Query-time temporal resolution is opt-in and biased
    /// hard toward returning null, so the overwhelmingly common outcome of enabling it is that
    /// nothing changes — which is indistinguishable from the option not being wired, the parser never
    /// being reached, or the reference time being wrong. Every one of those reports as "temporal
    /// resolution did not help", and this project has voided six measurement runs to exactly that
    /// shape. A caller measuring the feature can require this to be non-null somewhere before
    /// believing a null result.
    /// </para>
    /// <para>
    /// Deliberately null for an explicit <c>RecallAsOfAsync</c> call: that caller already knows which
    /// instant it asked for, and reporting it here would make "the parser fired" and "someone passed
    /// a date" the same observation.
    /// </para>
    /// </remarks>
    public DateTimeOffset? ResolvedTemporalAsOf { get; init; }

    /// <summary>
    /// The period the question named, when resolved by <c>RecallOptions.TimeWindows</c> or
    /// <c>MemoryOptions.ResolveHistoricalPeriods</c>.
    /// </summary>
    /// <remarks>
    /// With look-ahead, this is the window used for <see cref="WindowFacts"/>. Completed
    /// historical periods instead constrain <see cref="RelevantFacts"/> and leave the separate
    /// look-ahead sections empty. Absence of a match does not establish that no event occurred.
    /// </remarks>
    public TimeWindow? ResolvedTimeWindow { get; init; }

    /// <summary>
    /// What the projection layer computed about this context, or <see langword="null"/> when no
    /// projection feature was enabled.
    /// </summary>
    /// <remarks>
    /// <b>Null is the default and it is load-bearing.</b> Every render surface checks this for null
    /// and takes its exact pre-existing path when it is — which is what makes the off-state byte
    /// identical to every prompt the sealed measurements were taken over. "Enabled but produced
    /// nothing" is a non-null projection with empty collections; the two states are deliberately
    /// distinguishable.
    /// </remarks>
    public ProjectedContext? Projection { get; init; }

    /// <summary>
    /// The owner's compiled working-memory block, or null when the tier is off or no block exists.
    /// </summary>
    /// <remarks>
    /// An opaque string, exactly like <see cref="GraphRagContext"/>: null renders zero bytes, which is
    /// what keeps the off-state byte-identical. Deliberately NOT populated on the as-of recall path —
    /// the block is a <i>current</i> view and would poison a point-in-time reconstruction.
    /// </remarks>
    public string? WorkingMemoryBlock { get; init; }

    /// <summary>When the working-memory block was last recompiled. Null when there is no block.</summary>
    public DateTimeOffset? WorkingMemoryBuiltAtUtc { get; init; }

    /// <summary>
    /// What the fan-out planner did, or null when it never ran (Proposal M, 30.10).
    /// </summary>
    /// <remarks>
    /// <b>Null is load-bearing.</b> Null means the planner never ran — the feature is off and the
    /// caller supplied no sub-queries. A non-null report with <c>GateFired = false</c> means it ran
    /// and declined. A fired report whose legs all contributed nothing is a third, distinct state.
    /// Collapsing those is how a mechanism gets retired at exactly 0.0000 with nobody able to say
    /// whether it ever ran.
    /// </remarks>
    public RecallFanOutReport? FanOutReport { get; init; }

    /// <summary>
    /// PLAN 40.20. The four routing decisions this recall made (how much, how time was read, whether it split, how it was
    /// fitted), side by side. Set by the memory service's recall; null when a context was assembled some other way.
    /// </summary>
    public MemoryRoutePlan? Route { get; init; }

    /// <summary>
    /// 36.7. The live relationships touching the recalled entities (<c>RecallOptions.MaxRelationships</c>); empty
    /// unless asked for.
    /// </summary>
    public MemoryContextSection<RecalledRelationship> RelevantRelationships { get; init; } =
        new() { Items = Array.Empty<RecalledRelationship>() };

    /// <summary>
    /// True when shared (owner-less) memory was recalled under its own budget for an owner
    /// (<c>MemoryOptions.SharedRecallBudget</c>). Renderers then show the owner-less entities, facts and
    /// preferences in this context as shared knowledge, not as the person's own. False (the default) renders
    /// every item as before.
    /// </summary>
    /// <remarks>
    /// A flag rather than a rule of the renderers' own: in a single-tenant store every row is owner-less, so
    /// "no owner" means "shared" only when the recall had an owner and separated the two.
    /// </remarks>
    public bool SeparatesSharedKnowledge { get; init; }

    /// <summary>
    /// Additional metadata.
    /// </summary>
    public IReadOnlyDictionary<string, object> Metadata { get; init; } =
        new Dictionary<string, object>();

    /// <summary>
    /// The gate's probability, by key, for every companion it judged with core memories (<see cref="RecallRequest.Companions"/>),
    /// or null when no gate judged them: no companions, no judging gate, the similarity floor, or a gate failure or timeout.
    /// The caller applies its own threshold and bounds; core memories here were kept by the gate's own rule as before.
    /// </summary>
    public IReadOnlyDictionary<string, double>? CompanionDecisions { get; init; }

    // References to the exact selected role followed by its verified activities.
    // Only the in-process gate consumes this transient evidence.
    internal IReadOnlyList<Fact>? VerifiedPersonAnswer { get; init; }
}

// The boundary belongs to this exact recalled message in this one answer.
// Only presentation can use it. It supplies no identity or update authority.
internal sealed record ActivityExcerpt(Message Source, int SubjectEnd);

// Keep the one-shot gate's source check attached to the exact selected
// members. No service or delegate is part of the serialized context.
internal sealed class LivePersonAnswer(Fact[] members, IReadOnlyList<Fact> independent,
    Func<bool, CancellationToken, Task<Fact[]>> verify, ActivityExcerpt? excerpt = null)
    : System.Collections.ObjectModel.ReadOnlyCollection<Fact>(members)
{
    // Other activities keep their own relevance votes. They may still
    // share a citation with the answer and need the same live read.
    internal IReadOnlyList<Fact> Independent { get; } = independent;
    internal ActivityExcerpt? Excerpt { get; } = excerpt;
    internal Task<Fact[]> RefusedAsync(bool checkAnswer, CancellationToken cancellationToken = default) =>
        verify(checkAnswer, cancellationToken);
}
