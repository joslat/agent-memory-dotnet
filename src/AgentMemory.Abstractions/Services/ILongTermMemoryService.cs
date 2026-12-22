using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Services;

/// <summary>
/// Service for long-term (structured knowledge) memory operations.
/// </summary>
/// <remarks>
/// <para><b>Lifecycle surface (intentionally asymmetric).</b> The library follows an
/// <i>invalidate-not-delete</i> philosophy, so the canonical way to close any long-term node is
/// <c>Invalidate*</c> (non-destructive, reversible, owner-scoped) — available for entities, facts, and
/// preferences alike.</para>
/// <list type="bullet">
///   <item><b>Supersession</b> (<c>Supersede*</c>) is offered for <b>facts and preferences only</b>,
///   mirroring the <c>:SUPERSEDED_BY</c> edge (Fact→Fact / Preference→Preference). Entities are closed via
///   <c>InvalidateEntityAsync</c>, not superseded.</item>
///   <item><b>Hard delete</b> is exposed here only as <c>DeletePreferenceAsync</c>; destructive removal is
///   deliberately kept off this service for facts/entities. For an explicit policy delete (GDPR / TTL),
///   call the repository <c>DeleteAsync</c> directly — but prefer <c>Invalidate*</c> in normal use.</item>
/// </list>
/// </remarks>
public interface ILongTermMemoryService
{
    /// <summary>
    /// Adds or updates an entity. When the entity's <c>Confidence</c> is below
    /// <c>LongTermMemoryOptions.MinConfidenceThreshold</c> the add is skipped (not persisted) and the
    /// supplied entity is returned unchanged.
    /// </summary>
    Task<Entity> AddEntityAsync(
        Entity entity,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records feedback on an entity by nudging its confidence: <paramref name="positive"/> reinforces,
    /// otherwise it penalizes. The magnitude is <paramref name="delta"/> or, when null, the configured
    /// <c>LongTermMemoryOptions.FeedbackConfidenceDelta</c>; the result is clamped to [0,1]. An optional
    /// <paramref name="scope"/> (R1) restricts the write to the owner's own (or shared) entities so
    /// feedback cannot mutate another owner's private entity. Returns the updated entity, or null if no
    /// entity with that id exists (or it is out of scope).
    /// </summary>
    Task<Entity?> RecordEntityFeedbackAsync(
        string entityId,
        bool positive,
        double? delta = null,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets entities by name.
    /// </summary>
    Task<IReadOnlyList<Entity>> GetEntitiesByNameAsync(
        string name,
        bool includeAliases = true,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches entities semantically.
    /// </summary>
    Task<IReadOnlyList<Entity>> SearchEntitiesAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or updates a preference. When the preference's <c>Confidence</c> is below
    /// <c>LongTermMemoryOptions.MinConfidenceThreshold</c> the add is skipped (not persisted) and the
    /// supplied preference is returned unchanged.
    /// </summary>
    Task<Preference> AddPreferenceAsync(
        Preference preference,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets preferences by category.
    /// </summary>
    Task<IReadOnlyList<Preference>> GetPreferencesByCategoryAsync(
        string category,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches preferences semantically.
    /// </summary>
    Task<IReadOnlyList<Preference>> SearchPreferencesAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or updates a fact. When the fact's <c>Confidence</c> is below
    /// <c>LongTermMemoryOptions.MinConfidenceThreshold</c> the add is skipped (not persisted) and the
    /// supplied fact is returned unchanged.
    /// </summary>
    Task<Fact> AddFactAsync(
        Fact fact,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets facts by subject.
    /// </summary>
    Task<IReadOnlyList<Fact>> GetFactsBySubjectAsync(
        string subject,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches facts semantically.
    /// </summary>
    Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds or updates a relationship.
    /// </summary>
    Task<Relationship> AddRelationshipAsync(
        Relationship relationship,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets relationships for an entity.
    /// </summary>
    Task<IReadOnlyList<Relationship>> GetEntityRelationshipsAsync(
        string entityId,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 36.7. The live relationships touching any of <paramref name="entityIds"/>, with both entities' names, at most
    /// <paramref name="limit"/>. The default implementation throws <see cref="NotSupportedException"/>, so existing
    /// implementations compile; recall then renders no relationships.
    /// </summary>
    Task<IReadOnlyList<RecalledRelationship>> GetRelationshipsAmongAsync(
        IReadOnlyList<string> entityIds,
        int limit,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This ILongTermMemoryService implementation cannot read relationships for recall.");

    /// <summary>
    /// J-7. As <see cref="GetRelationshipsAmongAsync"/>, and also the relationships of the entities called one of
    /// <paramref name="names"/> (the people and things the recalled facts name). The default ignores the names.
    /// </summary>
    Task<IReadOnlyList<RecalledRelationship>> GetRelationshipsAroundAsync(
        IReadOnlyList<string> entityIds,
        IReadOnlyList<string> names,
        int limit,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        GetRelationshipsAmongAsync(entityIds, limit, now, scope, cancellationToken);

    /// <summary>
    /// The owner's live relationships read, used by RELATION-EDGES (<see cref="Options.RecallOptions.FactSelectionRelationEdges"/>).
    /// The live relationships of the owner <paramref name="scope"/> names, newest first, at most <paramref name="limit"/>, with
    /// both entities' names. The default implementation throws <see cref="NotSupportedException"/>, so existing implementations
    /// compile; recall then shows the relation anchor no connections.
    /// </summary>
    Task<IReadOnlyList<RecalledRelationship>> GetOwnerRelationshipsAsync(
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This ILongTermMemoryService implementation cannot read an owner's relationships.");

    /// <summary>
    /// REFERENT-LANE (<see cref="Options.RecallOptions.FactSelectionReferentLane"/>). The live facts of the owner
    /// <paramref name="scope"/> names whose subject or object contains one of <paramref name="names"/> (ignoring case), as
    /// <see cref="Repositories.IFactRepository.FindOwnerMentioningAsync"/> reads them. The default implementation throws
    /// <see cref="NotSupportedException"/>, so existing implementations compile; recall then adds no lane.
    /// </summary>
    Task<IReadOnlyList<Fact>> FindOwnerFactsMentioningAsync(
        IReadOnlyCollection<string> names,
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This ILongTermMemoryService implementation cannot read an owner's facts by name.");

    /// <summary>
    /// RELATION-ANCHOR (<see cref="Options.RecallOptions.FactSelectionRelationAnchor"/>). The live facts of the owner
    /// <paramref name="scope"/> names, the closest to <paramref name="queryEmbedding"/> first (oldest first without one), at
    /// most <paramref name="limit"/> (0..1000), as <see cref="Repositories.IFactRepository.FindOwnerClosestAsync"/> reads them.
    /// The default implementation throws <see cref="NotSupportedException"/>, so existing implementations compile; recall then
    /// adds no anchor.
    /// </summary>
    Task<IReadOnlyList<Fact>> FindOwnerFactsClosestAsync(
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This ILongTermMemoryService implementation cannot read an owner's closest facts.");

    /// <summary>
    /// Deletes a preference by identifier. When <paramref name="scope"/> is supplied (R1) the delete
    /// only affects the owner's own preference — never another owner's, and never shared/global ones.
    /// </summary>
    Task DeletePreferenceAsync(
        string preferenceId,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Searches entities semantically, returning only those that existed at <paramref name="asOf"/>.
    /// </summary>
    Task<IReadOnlyList<Entity>> SearchEntitiesAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bitemporal fact search (D6): <paramref name="asOf"/> is the valid-time clock ("what was true");
    /// <paramref name="systemAsOf"/> is the transaction-time clock ("what we believed"), defaulting to
    /// <paramref name="asOf"/> for ordinary single-clock point-in-time recall.
    /// </summary>
    Task<IReadOnlyList<Fact>> SearchFactsAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bitemporal fact search WITH predicate expansion: the same two clocks, plus the relation-
    /// completeness widening the live path already had.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> The narrow overload above had no expansion parameters at all, so
    /// point-in-time recall could only ever return the top-K most similar facts. Aggregation
    /// questions — "what did I spend in total, as of March" — are exactly the shape top-K cannot
    /// answer, and they are more likely on a point-in-time query, not less. The benchmark harness
    /// refused to run rather than accept flags that would silently do nothing; this makes that
    /// refusal unnecessary by making the capability real.
    /// </para>
    /// <para>
    /// <b>THE INVARIANT: an expanded hop is bounded by BOTH clocks.</b> Expansion widens a query from
    /// "the K most similar facts" to "this relation, whole", and a relation returned whole from an
    /// as-of query must be the relation <i>as it stood at that instant</i>. An implementation that
    /// expands without carrying <paramref name="asOf"/> and <paramref name="systemAsOf"/> into the
    /// expanded lookup leaks facts from outside the window into an answer that claims to be
    /// point-in-time — and a wrong point-in-time answer is indistinguishable from a right one without
    /// checking the clock. This is the defect this overload exists to make impossible to write by
    /// accident, which is why the clocks are non-optional here.
    /// </para>
    /// <para>
    /// A default interface method, for the same reason as the live path's expansion overloads: the
    /// interface is locked under SemVer, so adding parameters would break every implementor. The
    /// default falls back to the unexpanded search, which is byte-identical to today's behaviour —
    /// an implementor that does not override this is no worse off, only unexpanded.
    /// </para>
    /// </remarks>
    /// <param name="queryEmbedding">Query vector for the similarity search.</param>
    /// <param name="asOf">Valid-time clock — "what was true" at this instant.</param>
    /// <param name="limit">Maximum facts from the similarity search, before expansion.</param>
    /// <param name="minScore">Similarity floor.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="systemAsOf">Transaction-time clock — "what we believed"; defaults to <paramref name="asOf"/>.</param>
    /// <param name="expandByPredicate">Return matched relations whole rather than by similarity rank.</param>
    /// <param name="expansionLimit">Hard cap on facts added by expansion.</param>
    /// <param name="questionRelations">
    /// Relations named by the question itself. Empty reproduces the previous overload exactly.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<Fact>> SearchFactsAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit,
        double minScore,
        MemoryScope? scope,
        DateTimeOffset? systemAsOf,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken) =>
        SearchFactsAsOfAsync(queryEmbedding, asOf, limit, minScore, scope, systemAsOf, cancellationToken);

    /// <summary>
    /// Searches preferences semantically, returning only those that existed at <paramref name="asOf"/>.
    /// </summary>
    Task<IReadOnlyList<Preference>> SearchPreferencesAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    // ── Invalidation & supersession (D5 / D7) ───────────────────────────

    /// <summary>
    /// Soft-invalidates a fact by id (D5 transaction clock): it leaves live recall but is retained and
    /// stays visible to as-of recall for times before invalidation. Owner-scoped (R1) when
    /// <paramref name="scope"/> is set. Idempotent. Returns true if a matching fact existed in scope.
    /// </summary>
    Task<bool> InvalidateFactAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>Soft-invalidates an entity by id (D5). See <see cref="InvalidateFactAsync"/>.</summary>
    Task<bool> InvalidateEntityAsync(string entityId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>Soft-invalidates a preference by id (D5). See <see cref="InvalidateFactAsync"/>.</summary>
    Task<bool> InvalidatePreferenceAsync(string preferenceId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Supersedes the <paramref name="loserFactId"/> with the <paramref name="winnerFactId"/> (D7): closes
    /// the loser non-destructively (<c>invalidated_at</c> + <c>valid_until</c>) and links
    /// <c>(loser)-[:SUPERSEDED_BY]-&gt;(winner)</c>. Owner-scoped (R1) — both facts must belong to the
    /// owner. Idempotent. Returns true if a matching loser+winner existed in scope.
    /// </summary>
    Task<bool> SupersedeFactAsync(string loserFactId, string winnerFactId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>Supersedes the loser preference with the winner (D7). See <see cref="SupersedeFactAsync"/>.</summary>
    Task<bool> SupersedePreferenceAsync(string loserPreferenceId, string winnerPreferenceId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fact recall with optional canonical-predicate expansion — a relation returned <b>whole</b>.
    /// </summary>
    /// <remarks>
    /// A default interface method, not extra optional parameters on the method above: adding optional
    /// parameters to a published interface breaks every implementor. The default ignores expansion,
    /// so a store that cannot retrieve by relation behaves exactly as before.
    /// </remarks>
    Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        CancellationToken cancellationToken) =>
        SearchFactsAsync(queryEmbedding, limit, minScore, scope, cancellationToken);

    /// <summary>
    /// Fact recall with expansion driven by the relations the question itself names.
    /// </summary>
    /// <remarks>
    /// Expansion alone can only widen predicates that similarity already surfaced in the top-K, so a
    /// question naming several relations reaches only whichever of them retrieval happened to nominate.
    /// <paramref name="questionRelations"/> supplies them from the question instead. An empty list
    /// reproduces the previous overload exactly, which is what keeps this from ever being worse than
    /// the existing behaviour.
    /// <para>
    /// A further default interface method for the same reason as the one above: adding optional
    /// parameters to a published interface breaks every implementor, and the interface is locked
    /// under SemVer.
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        CancellationToken cancellationToken) =>
        SearchFactsAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            cancellationToken);

    /// <summary>
    /// Fact recall that also decides how DERIVED facts (the accountant's counts and sums) are
    /// budgeted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>null</c> is the pre-existing behaviour and the measured-harmful one: derived facts compete
    /// for the ordinary fact budget and displace the source values they were computed from. Measured
    /// on the arithmetic vertical, enabling the accountant moved <b>30% to 14%</b>.
    /// </para>
    /// <para>
    /// A default interface method for the same reason as the expansion overloads above — the
    /// interface is locked under SemVer. The default ignores the budget and delegates, so an
    /// implementor that does not override keeps today's behaviour exactly.
    /// </para>
    /// </remarks>
    /// <param name="queryEmbedding">Query vector for the similarity search.</param>
    /// <param name="limit">Maximum facts from the similarity search, before expansion.</param>
    /// <param name="minScore">Similarity floor.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="expandByPredicate">Return matched relations whole rather than by similarity rank.</param>
    /// <param name="expansionLimit">Hard cap on facts added by expansion.</param>
    /// <param name="questionRelations">Relations named by the question itself.</param>
    /// <param name="maxDerivedFacts">
    /// <c>null</c> = compete in the ordinary pool; <c>0</c> = exclude; <c>&gt; 0</c> = a separate
    /// budget, appended without costing a source fact its slot.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        bool expandByPredicate,
        int expansionLimit,
        IReadOnlyList<string> questionRelations,
        int? maxDerivedFacts,
        CancellationToken cancellationToken) =>
        SearchFactsAsync(
            queryEmbedding, limit, minScore, scope, expandByPredicate, expansionLimit,
            questionRelations, cancellationToken);


    /// <summary>
    /// Fact recall restricted to facts whose valid-time window contains the present.
    /// </summary>
    /// <remarks>
    /// A third default interface method, for the same reason as the two above: the interface is locked
    /// under SemVer and optional parameters would break every implementor. The default ignores
    /// <paramref name="validTime"/>, which is what every implementation does today — a store that
    /// cannot filter on valid time keeps working and simply does not filter, rather than appearing to.
    /// </remarks>
    Task<IReadOnlyList<Fact>> SearchFactsAsync(
        float[] queryEmbedding,
        ValidTimeMode validTime,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken) =>
        SearchFactsAsync(queryEmbedding, limit, minScore, scope, cancellationToken);

    /// <summary>
    /// E-1. Facts filed under a different name for the same thing, reached from already-retrieved
    /// facts through an entity carrying a declared alias.
    /// </summary>
    /// <remarks>
    /// Defaults to empty rather than to an unaliased traversal, for the reason the repository's own
    /// default gives: a fallback that walked every <c>:ABOUT</c> edge would answer "facts sharing a
    /// subject" instead, and would do it without saying so.
    /// </remarks>
    /// <param name="seedFactIds">The already-retrieved facts to expand from.</param>
    /// <param name="limit">Hard cap on facts returned.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsync(
        IReadOnlyList<string> seedFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// E-1, bitemporally. The point-in-time twin of the alias hop, bounded by both clocks.
    /// </summary>
    /// <remarks>
    /// An alias does not exempt a fact from time. Reaching a fact through a declared identity says
    /// nothing about whether it was believed, or true, at the instant being reconstructed.
    /// </remarks>
    /// <param name="seedFactIds">The already-retrieved facts to expand from.</param>
    /// <param name="validAsOf">Valid-time clock.</param>
    /// <param name="systemAsOf">Transaction-time clock.</param>
    /// <param name="limit">Hard cap on facts returned.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<Fact>> GetFactsSharingAliasedEntitiesAsOfAsync(
        IReadOnlyList<string> seedFactIds,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// D2. Prospective firing at a point in time. Both clocks non-optional; default returns empty.
    /// </summary>
    /// <remarks>
    /// Firing existed only on live recall, so every point-in-time recall returned no reminders
    /// whatever the caller configured — and prospective questions all arrive timestamped, which made
    /// the one vertical firing exists to serve the one place it could never run.
    /// </remarks>
    Task<ProspectiveDueResult> GetDueFactsAsOfAsync(
        DateTimeOffset since,
        DateTimeOffset validAsOf,
        DateTimeOffset systemAsOf,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ProspectiveDueResult.Empty);

    /// <summary>
    /// Facts that became due in <c>(since, now]</c>, and facts expiring soon (30.7).
    /// </summary>
    /// <remarks>
    /// A fourth default interface method, for the same SemVer reason as the three above. Note what is
    /// <b>missing</b> from the signature: no query embedding and no minimum score. Firing selects by
    /// time alone, because a reminder is off-topic by definition and a similarity-scoped one could
    /// never surface the reminders that matter most.
    /// </remarks>
    Task<ProspectiveDueResult> GetDueFactsAsync(
        DateTimeOffset since,
        DateTimeOffset now,
        TimeSpan expiringWindow,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ProspectiveDueResult.Empty);

    /// <summary>
    /// The owner's live facts that start in <c>(now, until]</c>: a <c>valid_from</c>, or an event's
    /// <c>occurred_on</c>, in that range. Earliest first. For <c>RecallOptions.Upcoming</c>.
    /// </summary>
    /// <remarks>
    /// Selected by time alone, like <see cref="GetDueFactsAsync"/>: no embedding, no similarity floor. Defaults to
    /// empty, so a store that cannot answer simply volunteers nothing.
    /// </remarks>
    Task<IReadOnlyList<Fact>> GetUpcomingFactsAsync(
        DateTimeOffset now,
        DateTimeOffset until,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// The owner's live facts dated inside <c>[start, end]</c>: an event on a day in it, or a stay with a start or an
    /// end in it, or a bounded stay that spans it. Earliest first. For <c>RecallOptions.TimeWindows</c>.
    /// </summary>
    /// <remarks>
    /// A fact valid from some moment with no end (a job, a home) is not a window fact: it would span every window,
    /// and fill every one of them with what is merely still true. Defaults to empty.
    /// </remarks>
    Task<IReadOnlyList<Fact>> GetFactsInWindowAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// The owner's live dated fact that names <paramref name="anchor"/> (in its subject, predicate or object,
    /// ignoring case), the one dated nearest to <paramref name="now"/>; null when none does. It gives an anchored
    /// window ("go-live week") its date.
    /// </summary>
    Task<Fact?> FindAnchorFactAsync(
        string anchor,
        DateTimeOffset now,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<Fact?>(null);

    /// <summary>
    /// The owner's live facts dated inside any of <paramref name="windows"/>, as <see cref="GetFactsInWindowAsync"/>
    /// dates them, leaving out <paramref name="excludeFactIds"/>. Earliest first. For <c>RecallOptions.OverlapExpansion</c>.
    /// </summary>
    Task<IReadOnlyList<Fact>> GetOverlappingFactsAsync(
        IReadOnlyList<TimeWindow> windows,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// Facts the prune let go of, for reporting a stated absence (30.8). Default: empty.
    /// </summary>
    /// <remarks>
    /// A fifth default interface method. Note the <b>same</b> <paramref name="minScore"/> a live search
    /// would use: a tombstone that clears a looser bar is a confident claim about having forgotten
    /// something on an unrelated topic, which invites the user to re-supply information they never gave.
    /// </remarks>
    Task<IReadOnlyList<Fact>> SearchDecayedFactsAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>([]);

    /// <summary>
    /// One bounded read of live details bound to the same live EVENT identity as dated seed facts.
    /// Uses current decision-owned fact bindings, never a pending proposal or name similarity.
    /// At most 10 seed IDs, 512 excluded IDs and 64 returned facts. Null/global scope preserves the
    /// read API convention of all owners; tenant reads filter every fact and event endpoint.
    /// Implementations without this capability reject explicit use; callers never call it while off.
    /// </summary>
    Task<IReadOnlyList<Fact>> GetEventDetailsAsync(
        IReadOnlyList<string> seedFactIds,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not support decision-bound event details.");

    /// <summary>
    /// ILC-33: the PERSON identities in scope and the names each is known by (its name, aliases and the names facts bound
    /// to it used), at most <paramref name="limit"/> (0..1000). An open proposal's observation comes back unconfirmed.
    /// Implementations without this capability reject explicit use; callers never call it while off.
    /// </summary>
    Task<IReadOnlyList<PersonIdentity>> GetPersonIdentitiesAsync(
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not support decision-bound person details.");

    /// <summary>
    /// The light first read of recall for people: every spelling a live person in scope is known by (name, aliases, the
    /// names bound facts used), distinct, at most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<string>> GetPersonNamesAsync(
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not support decision-bound person details.");

    /// <summary>
    /// PEOPLE-READ-FEWER: recall's first read of people (see
    /// <see cref="Repositories.IFactRepository.GetPersonNamesPageAsync"/>). The default reads
    /// <see cref="GetPersonIdentitiesAsync"/>, so a service with only that read answers the same.
    /// </summary>
    async Task<PersonNamesPage> GetPersonNamesPageAsync(
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var people = await GetPersonIdentitiesAsync(limit, scope, cancellationToken).ConfigureAwait(false);
        return limit > 0 && people.Count >= limit
            ? new PersonNamesPage { People = [], BoundReached = true }
            : new PersonNamesPage { People = people };
    }

    /// <summary>
    /// PEOPLE-READ-FEWER: who a question names and their facts, in one read (see
    /// <see cref="Repositories.IFactRepository.GetNamedPersonDetailsAsync"/>). The default reads
    /// <see cref="GetPersonIdentitiesAsync"/> and <see cref="GetPersonDetailsAsync"/>, so a service with only those
    /// answers the same.
    /// </summary>
    async Task<NamedPersonDetails> GetNamedPersonDetailsAsync(
        IReadOnlyList<string> candidateIds,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidateIds);
        if (candidateIds.Count == 0 || limit == 0) return new NamedPersonDetails { NamedIds = [], Facts = [] };
        var confirmed = (await GetPersonIdentitiesAsync(1000, scope, cancellationToken).ConfigureAwait(false))
            .Where(person => person.Confirmed).Select(person => person.EntityId).ToHashSet(StringComparer.Ordinal);
        var named = candidateIds.Where(confirmed.Contains).Distinct(StringComparer.Ordinal).Take(3).ToArray();
        if (named.Length == 0) return new NamedPersonDetails { NamedIds = [], Facts = [] };
        var facts = await GetPersonDetailsAsync(named, excludeFactIds, limit, scope, cancellationToken).ConfigureAwait(false);
        return new NamedPersonDetails { NamedIds = named, Facts = facts };
    }

    /// <summary>
    /// RECALL-NAMESAKE-LEAK: the entities recalled facts and messages are about, with what each is known as (see
    /// <see cref="Repositories.IFactRepository.GetRecalledItemEntitiesAsync"/>). None when the backend cannot tell.
    /// </summary>
    Task<IReadOnlyList<RecalledItemEntity>> GetRecalledItemEntitiesAsync(
        IReadOnlyList<string> factIds,
        IReadOnlyList<string> messageIds,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RecalledItemEntity>>(Array.Empty<RecalledItemEntity>());

    /// <summary>
    /// R9-QUESTION-RESOLVE: the holders of a contested name, with what each is known as (see
    /// <see cref="Repositories.IFactRepository.GetPersonHoldersAsync"/>). None when the backend cannot tell.
    /// </summary>
    Task<IReadOnlyList<PersonHolder>> GetPersonHoldersAsync(
        IReadOnlyList<string> holderIds,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PersonHolder>>(Array.Empty<PersonHolder>());

    /// <summary>
    /// ILC-33: live facts bound to up to 3 confirmed person identities through current decision-owned fact bindings,
    /// newest first and taken in turn from each person; never a pending proposal or name similarity. At most 512 excluded
    /// IDs and 64 returned facts. Scope follows <see cref="GetEventDetailsAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Fact>> GetPersonDetailsAsync(
        IReadOnlyList<string> personEntityIds,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not support decision-bound person details.");
}
