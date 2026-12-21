using System.Diagnostics.CodeAnalysis;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>
/// Repository for fact persistence.
/// </summary>
public interface IFactRepository
{
    /// <summary>Adds or updates a fact.</summary>
    Task<Fact> UpsertAsync(Fact fact, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the most-similar existing fact with the same subject+predicate within the same owner
    /// (<paramref name="ownerId"/>; null = shared) whose cosine score ≥ <paramref name="threshold"/>,
    /// or null. Used for dedup-on-create.
    /// </summary>
    Task<Fact?> FindDuplicateAsync(
        string subject, string predicate, float[] embedding, string? ownerId, double threshold,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reinforces an existing fact reached by dedup: sets its confidence and returns it. Returns <c>null</c>
    /// if no fact with that id still exists (it may have been concurrently hard-deleted between the duplicate
    /// lookup and this call) — the caller should then create the new node instead.
    /// </summary>
    Task<Fact?> MarkDeduplicatedAsync(string factId, double confidence, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a fact by identifier. Deliberately unscoped (R1): the id is itself an already-owned handle,
    /// so no owner filter is applied. See the unscoped-reads disposition in
    /// <c>docs/archive/Memory_Review_and_Implementation_Plan.md</c>.
    /// </summary>
    Task<Fact?> GetByIdAsync(string factId, CancellationToken cancellationToken = default);

    /// <summary>Gets facts by subject.</summary>
    Task<IReadOnlyList<Fact>> GetBySubjectAsync(string subject, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets facts whose object is exactly <paramref name="object"/>: what a rename reaches on the object side ("Priya |
    /// owns | Rex" when Rex is renamed). An implementation without it returns none, so a rename then restates only the
    /// facts whose subject carries the old name.
    /// </summary>
    Task<IReadOnlyList<Fact>> GetByObjectAsync(string @object, MemoryScope? scope = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>([]);

    /// <summary>Searches facts by vector similarity.</summary>
    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Vector fact search that can separate DERIVED facts from ordinary ones.
    /// </summary>
    /// <remarks>
    /// A default interface method delegating to the mode-less overload, for the same reason as the
    /// expansion overloads: the interface is locked under SemVer. An implementor that does not
    /// override this keeps today's behaviour exactly — derived facts competing in the ordinary pool,
    /// which is the state whose cost was measured at 16 points on the arithmetic vertical.
    /// </remarks>
    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        int limit,
        double minScore,
        MemoryScope? scope,
        DerivedFactMode derivedMode,
        CancellationToken cancellationToken) =>
        SearchByVectorAsync(queryEmbedding, limit, minScore, scope, cancellationToken);

    /// <summary>
    /// Searches facts by vector similarity, optionally restricted to facts valid <i>now</i>.
    /// </summary>
    /// <remarks>
    /// A <b>default interface method</b> rather than a new parameter on the method above: the public
    /// surface is locked under SemVer and this is the sanctioned way to extend it without breaking a
    /// third-party implementer. The default body ignores <paramref name="validTime"/> and calls the
    /// existing overload, which is exactly the behaviour every implementation has today — so a provider
    /// that does not support valid time keeps working and simply does not filter, rather than silently
    /// appearing to.
    /// </remarks>
    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsync(
        float[] queryEmbedding,
        ValidTimeMode validTime,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        SearchByVectorAsync(queryEmbedding, limit, minScore, scope, cancellationToken);

    /// <summary>
    /// Adds or updates a batch of facts atomically. Facts are merged by their {subject, predicate, object}
    /// triple scoped per owner — the same idempotency key as the single-fact upsert — so duplicate triples
    /// (whether repeated within the batch or already in the store) collapse onto one node rather than
    /// creating duplicates. The returned list is therefore deduplicated by triple: same-triple inputs are
    /// folded to the last occurrence, and each returned fact carries the surviving node's stable id (the
    /// first-created id, never a re-extraction's fresh id).
    /// </summary>
    Task<IReadOnlyList<Fact>> UpsertBatchAsync(IReadOnlyList<Fact> facts, CancellationToken cancellationToken = default);

    /// <summary>Creates an EXTRACTED_FROM relationship from a fact to a source message.</summary>
    Task CreateExtractedFromRelationshipAsync(string factId, string messageId, CancellationToken cancellationToken = default);

    /// <summary>Creates an ABOUT relationship from a fact to an entity.</summary>
    /// <remarks>
    /// <b>Written links are traversed only by <c>MemoryOptions.NodeDistanceReranking</c>, and the
    /// ingestion pipeline never writes them.</b> Nothing in this library calls this method, so a
    /// store built by the pipeline alone contains no <c>:ABOUT</c> edges at all (verified: 26,887 of
    /// 26,887 facts unlinked in a prepared store). Calling it is therefore only useful in combination
    /// with that re-ranker, which is itself off by default. Documented rather than removed because
    /// the method is public API under SemVer, and a consumer who does create links has them honoured
    /// by that traversal today.
    /// </remarks>
    Task CreateAboutRelationshipAsync(string factId, string entityId, CancellationToken cancellationToken = default);

    /// <summary>Creates a HAS_FACT relationship from a conversation to this fact.</summary>
    Task CreateConversationFactRelationshipAsync(string conversationId, string factId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="limit"/> facts that have no embedding set.
    /// Used for batch back-fill operations.  Uses the N+1 pattern so callers can
    /// detect a next page without an extra COUNT(*) round-trip.
    /// </summary>
    Task<PagedResult<Fact>> GetPageWithoutEmbeddingAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>Sets the embedding vector on an existing fact node.</summary>
    Task UpdateEmbeddingAsync(string factId, float[] embedding, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a fact and all its relationships. When <paramref name="scope"/> is supplied (R1) the
    /// delete only affects the owner's own fact — never another owner's, and never shared/global ones.
    /// </summary>
    Task<bool> DeleteAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Soft-invalidates a fact by id (D5 transaction clock): stamps <c>invalidated_at</c> so it leaves
    /// live recall but is retained — auditable, recoverable, and still visible to as-of recall for times
    /// before invalidation. Owner-scoped (R1) when <paramref name="scope"/> is set (never another owner's,
    /// never shared/global). Idempotent. Returns true if a matching fact existed in scope.
    /// </summary>
    Task<bool> InvalidateAsync(string factId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Supersedes the <paramref name="loserFactId"/> with the <paramref name="winnerFactId"/> (D7): closes
    /// the loser non-destructively — stamps <c>invalidated_at</c> (drops it from live recall) and
    /// <c>valid_until</c> (closes its real-world window) — and links
    /// <c>(loser)-[:SUPERSEDED_BY]-&gt;(winner)</c>. Nothing is deleted; the loser stays visible to as-of
    /// recall for times before supersession. Owner-scoped (R1) when <paramref name="scope"/> is set: both
    /// facts must belong to the owner. Idempotent. Returns true if a matching loser+winner existed in scope.
    /// </summary>
    Task<bool> SupersedeAsync(string loserFactId, string winnerFactId, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Supersedes like <see cref="SupersedeAsync(string, string, MemoryScope?, CancellationToken)"/>, and records why
    /// (<c>ExtractionOptions.BitemporalChanges</c>): a <see cref="FactClosureReason.Change"/> ends the loser's valid time at
    /// <paramref name="changedAt"/> (the moment of writing when null), records when that was learned, gives an undated
    /// winner that start, and leaves the loser believed for as-of reads; a <see cref="FactClosureReason.Correction"/>
    /// withdraws belief and leaves valid time alone.
    /// </summary>
    /// <remarks>
    /// The default implementation ignores the reason and supersedes as before, so an implementer written against an
    /// earlier version keeps working and keeps its old closing semantics.
    /// </remarks>
    Task<bool> SupersedeAsync(
        string loserFactId, string winnerFactId, FactClosureReason reason, DateTimeOffset? changedAt,
        MemoryScope? scope = null, CancellationToken cancellationToken = default)
        => SupersedeAsync(loserFactId, winnerFactId, scope, cancellationToken);

    /// <summary>
    /// The <b>live</b> facts asserting a different object for the same subject and predicate as
    /// <paramref name="winnerFactId"/> — the ones a newly written fact about a functional relation
    /// replaces (M1 write-time supersession). Never returns the winner itself, nor a fact that does not hold
    /// now: one whose <c>ValidUntil</c> has passed (history) or whose start (<c>ValidFrom</c>, else
    /// <c>OccurredOn</c>) is still ahead (a plan).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Matching is on the canonical <c>subject_key</c>/<c>predicate_key</c>/<c>object_key</c>, the same
    /// keys the write path MERGEs on, so a restatement in different words is recognised as the same
    /// assertion rather than accumulating beside it.
    /// </para>
    /// <para>
    /// <b>Default: none.</b> A store that has not implemented this simply does not perform write-time
    /// supersession — the append behaviour it already had. Returning nothing is the only safe default:
    /// throwing would break every third-party repository on a feature they never opted into, and there
    /// is no store-agnostic way to answer the question correctly.
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<Fact>> FindSupersededCandidatesAsync(
        string winnerFactId,
        string subject,
        string predicate,
        string @object,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>([]);

    /// <summary>
    /// J-6. As <see cref="FindSupersededCandidatesAsync(string, string, string, string, MemoryScope?, CancellationToken)"/>,
    /// judging "holds now" at <paramref name="now"/>: the caller's clock, so the write side (which decides whether the
    /// winner holds) and this read (which decides whether a candidate does) agree. The default ignores
    /// <paramref name="now"/> and reads with the store's own notion of now.
    /// </summary>
    Task<IReadOnlyList<Fact>> FindSupersededCandidatesAsync(
        string winnerFactId,
        string subject,
        string predicate,
        string @object,
        DateTimeOffset now,
        MemoryScope? scope = null,
        CancellationToken cancellationToken = default) =>
        FindSupersededCandidatesAsync(winnerFactId, subject, predicate, @object, scope, cancellationToken);

    /// <summary>
    /// Finds an existing fact matching the subject-predicate-object triple. When <paramref name="scope"/>
    /// is supplied (R1) the lookup is confined to the owner's own and (optionally) shared facts. Null
    /// scope ⇒ unscoped.
    /// </summary>
    Task<Fact?> FindByTripleAsync(string subject, string predicate, string @object, MemoryScope? scope = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The object of the owner's most recently stated live fact with one of <paramref name="subjects"/>
    /// and one of <paramref name="predicates"/>, compared case- and separator-insensitively; null when
    /// there is none. Used to find the name the user gave (<c>ExtractionOptions.ResolveUserToName</c>). With
    /// <see cref="MemoryScope.IncludeShared"/>, shared facts count too, after the owner's own.
    /// </summary>
    /// <remarks>
    /// The default reads every fact of each subject and filters in memory; a store should answer it
    /// with one keyed read.
    /// </remarks>
    async Task<string?> FindLatestObjectAsync(
        IReadOnlyCollection<string> subjects,
        IReadOnlyCollection<string> predicates,
        MemoryScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        ArgumentNullException.ThrowIfNull(predicates);
        var predicateKeys = predicates.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var found = new List<Fact>();
        foreach (var subject in subjects)
            found.AddRange(await GetBySubjectAsync(subject, scope, cancellationToken).ConfigureAwait(false));
        return found
            .Where(f => f.InvalidatedAtUtc is null && predicateKeys.Contains(Normalize(f.Predicate)) && !string.IsNullOrWhiteSpace(f.Object))
            .OrderByDescending(f => f.CreatedAtUtc)
            .Select(f => f.Object)
            .FirstOrDefault();

        static string Normalize(string value) =>
            string.Join(' ', value.ToLowerInvariant().Split([' ', '_', '-'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The facts in <paramref name="scope"/> whose subject, predicate or object contains any of
    /// <paramref name="names"/> (ignoring case), oldest first, at most <paramref name="limit"/>, closed ones left out: what the
    /// store-aware writer (<c>IMemoryWriter</c>) is shown about the people and things a turn names.
    /// </summary>
    /// <remarks>
    /// The default finds only the facts whose subject or object IS one of the names (two keyed reads a name), a subset; a
    /// store should answer the containment with one query.
    /// </remarks>

    async Task<IReadOnlyList<Fact>> FindMentioningAsync(
        IReadOnlyCollection<string> names,
        MemoryScope scope,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);
        var found = new List<Fact>();
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            found.AddRange(await GetBySubjectAsync(name, scope, cancellationToken).ConfigureAwait(false));
            found.AddRange(await GetByObjectAsync(name, scope, cancellationToken).ConfigureAwait(false));
        }
        return [.. found.Where(f => f.InvalidatedAtUtc is null).DistinctBy(f => f.FactId).OrderBy(f => f.CreatedAtUtc).Take(limit)];
    }

    /// <summary>
    /// REFERENT-LANE (<c>RecallOptions.FactSelectionReferentLane</c>): the live facts of the owner <paramref name="scope"/>
    /// names (never another owner's or a shared one) whose subject or object contains one of <paramref name="names"/>
    /// (lower case; compared ignoring case), leaving out <paramref name="excludeFactIds"/>, at most <paramref name="limit"/>
    /// (0..1000). With <paramref name="queryEmbedding"/>, the closest to it first (a fact without an embedding last); without
    /// one, oldest first, as <see cref="FindMentioningAsync"/> orders them. Live: not closed, not merged and not ended at
    /// <paramref name="now"/>. The facts come back without their embeddings. A scope without an owner reads nothing.
    /// </summary>
    /// <remarks>
    /// The default throws <see cref="NotSupportedException"/>, so existing implementations compile; recall then adds no lane.
    /// </remarks>
    Task<IReadOnlyList<Fact>> FindOwnerMentioningAsync(
        IReadOnlyCollection<string> names,
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This IFactRepository implementation cannot read an owner's facts by name.");

    /// <summary>
    /// RELATION-ANCHOR (<c>RecallOptions.FactSelectionRelationAnchor</c>): the live facts of the owner <paramref name="scope"/>
    /// names (never another owner's or a shared one), leaving out <paramref name="excludeFactIds"/>, at most
    /// <paramref name="limit"/> (0..1000), with no name filter. With <paramref name="queryEmbedding"/>, the closest to it first
    /// (a fact without an embedding last); without one, oldest first, as <see cref="FindMentioningAsync"/> orders them. Live:
    /// not closed, not merged and not ended at <paramref name="now"/>. The facts come back without their embeddings. A scope
    /// without an owner reads nothing.
    /// </summary>
    /// <remarks>
    /// The default throws <see cref="NotSupportedException"/>, so existing implementations compile; recall then adds no anchor.
    /// </remarks>
    Task<IReadOnlyList<Fact>> FindOwnerClosestAsync(
        float[]? queryEmbedding,
        IReadOnlyCollection<string> excludeFactIds,
        int limit,
        DateTimeOffset now,
        MemoryScope scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This IFactRepository implementation cannot read an owner's closest facts.");

    /// <summary>
    /// Bitemporal fact search (D6): <paramref name="asOf"/> is the <b>valid-time</b> clock (a fact's
    /// <c>valid_from</c>/<c>valid_until</c> — "what was true"); <paramref name="systemAsOf"/> is the
    /// <b>transaction-time</b> clock (<c>created_at</c>/<c>invalidated_at</c> — "what we believed"), and
    /// defaults to <paramref name="asOf"/> for ordinary single-clock point-in-time recall.
    /// </summary>
    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchByVectorAsOfAsync(
        float[] queryEmbedding,
        DateTimeOffset asOf,
        int limit = 10,
        double minScore = 0.0,
        MemoryScope? scope = null,
        DateTimeOffset? systemAsOf = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every fact under the given canonical predicates, bounded — a relation retrieved <b>whole</b>.
    /// </summary>
    /// <remarks>
    /// Top-K vector search is a relevance cutoff and gives no completeness guarantee, so it cannot
    /// answer "how many": miss one of five births and the count is four. This composes with top-K
    /// rather than replacing it — similarity finds which relation matters, this returns all of it.
    /// <para>
    /// Defaults to empty so existing implementations remain source-compatible; a store that cannot
    /// retrieve by relation simply contributes nothing rather than failing.
    /// </para>
    /// <para>
    /// J3.1: the budget is shared with predicates the caller borrowed from top-K, so without a
    /// priority set an unrelated high-confidence predicate can exhaust it before the named relation
    /// is complete — defeating the whole guarantee. <c>priorityPredicates</c> is optional and
    /// trailing, so existing implementations and callers are unaffected.
    /// </para>
    /// </remarks>
    /// <param name="canonicalPredicates">Canonical predicate keys to retrieve, whole.</param>
    /// <param name="limit">Maximum facts returned across all of them combined.</param>
    /// <param name="scope">Owner scope for the read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="priorityPredicates">
    /// Predicates the caller asked for by name, ordered ahead of the rest when the budget binds.
    /// </param>
    /// <param name="excludeDerived">
    /// Keep the accountant's derived facts out of the expansion budget. Expansion returns a relation
    /// WHOLE, so without this it hands back derived counts and sums alongside the sources and fills
    /// its 60 slots with the very output a derived budget exists to segregate. Filtering only the
    /// vector search and not this one measured as the read side under-delivering by 8
    /// facts/question.
    /// </param>
    Task<IReadOnlyList<Fact>> SearchByCanonicalPredicatesAsync(
        IReadOnlyList<string> canonicalPredicates,
        int limit,
        MemoryScope scope,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? priorityPredicates = null,
        bool excludeDerived = false) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// Predicate expansion bounded by both clocks: the same relation-completeness widening, restricted
    /// to facts that existed and were valid at the given instants.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this is a separate method and not a flag.</b> The unbounded overload above returns a
    /// relation whole <i>as it stands now</i>. Calling it from a point-in-time recall would splice
    /// present-day facts into an answer that claims to describe an earlier instant — and a wrong
    /// point-in-time answer is indistinguishable from a right one without checking the clock. Two
    /// methods make that mistake impossible to make by passing the wrong argument.
    /// </para>
    /// <para>
    /// <b>The default returns EMPTY, deliberately, and must never delegate to the unbounded overload.</b>
    /// An implementor that has not written the clock-aware query degrades to <i>unexpanded</i>
    /// point-in-time recall — the behaviour that shipped before this existed, and merely incomplete.
    /// Delegating instead would make every non-overriding implementor silently leak facts from
    /// outside the window, turning a missing feature into a correctness defect. Incomplete is
    /// recoverable; wrong-and-confident is not.
    /// </para>
    /// </remarks>
    /// <param name="canonicalPredicates">Canonical predicate keys to return whole.</param>
    /// <param name="limit">Hard cap on facts returned.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="asOf">Valid-time clock — the fact's validity window must contain this instant.</param>
    /// <param name="systemAsOf">Transaction-time clock — the fact must have been believed at this instant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="priorityPredicates">
    /// Predicates the caller asked for by name, ordered ahead of the rest when the budget binds.
    /// </param>
    Task<IReadOnlyList<Fact>> SearchByCanonicalPredicatesAsOfAsync(
        IReadOnlyList<string> canonicalPredicates,
        int limit,
        MemoryScope scope,
        DateTimeOffset asOf,
        DateTimeOffset systemAsOf,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? priorityPredicates = null) =>
        Task.FromResult<IReadOnlyList<Fact>>(Array.Empty<Fact>());

    /// <summary>
    /// For each of <paramref name="factIds"/>, the facts it superseded — newest first, capped.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> Live fact recall filters <c>invalidated_at IS NULL</c>, so a superseded
    /// fact is silently <i>absent</i> from a recalled context. The graph holds the
    /// <c>SUPERSEDED_BY</c> edges that say what changed, and nothing ever read them on a read path —
    /// so a knowledge-update question arrived with the current answer and no cue that it had ever been
    /// anything else.
    /// </para>
    /// <para>
    /// Anchored on ids the caller already holds (the by-handle convention), so no scope argument is
    /// needed: <c>SupersedeAsync</c>'s same-owner guard means a chain can never cross owners in the
    /// first place. That is covered by an owner-isolation test anyway rather than taken on trust.
    /// </para>
    /// <para>
    /// A default interface method returning empty, so every existing implementation — including any
    /// outside this repository — keeps compiling and simply reports no supersession history.
    /// </para>
    /// </remarks>
    /// <param name="factIds">Ids of facts whose predecessors are wanted.</param>
    /// <param name="maxChainLength">Most predecessors to return per fact.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Fact id → its predecessors, newest first. Facts with no history are absent.</returns>
    Task<IReadOnlyDictionary<string, IReadOnlyList<SupersededFact>>> GetSupersessionPredecessorsAsync(
        IReadOnlyList<string> factIds,
        int maxChainLength,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<SupersededFact>>>(
            new Dictionary<string, IReadOnlyList<SupersededFact>>(StringComparer.Ordinal));

    /// <summary>
    /// The five fact-change buckets over the half-open window <c>(since, until]</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The default THROWS rather than returning an empty result</b>, and that is a deliberate
    /// difference from the other default interface methods here. An empty delta is a real answer —
    /// "nothing changed" — so an implementation that cannot compute one must say so rather than
    /// fabricate the most reassuring possible response. Returning empty would be exactly the fake-null
    /// this project's measurement discipline forbids, moved down to the API layer.
    /// </para>
    /// <para>
    /// <b>Membership is decided on the transaction clock.</b> Valid time is used only to detect window
    /// crossings, and both crossing buckets still gate on transaction-clock liveness. Getting this
    /// backwards is the mistake the design predicts an implementer will make.
    /// </para>
    /// </remarks>
    Task<FactDeltaRows> ListChangedInWindowAsync(
        DateTimeOffset since,
        DateTimeOffset until,
        MemoryScope? scope,
        int maxPerBucket,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "This IFactRepository implementation does not support delta recall. An empty delta means "
            + "'nothing changed', so it must not be fabricated by an implementation that cannot compute one.");

    /// <summary>
    /// The live, non-derived facts sharing one canonical subject and predicate, ordered by when they
    /// became true (30.6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The order is the arithmetic.</b> Results come back sorted by
    /// <c>coalesce(valid_from, created_at)</c> ascending — valid time first so a fact learned yesterday
    /// about 2019 sorts as 2019, with a transaction-clock fallback because most extracted facts carry no
    /// valid time at all. A delta computed over an unordered group subtracts two arbitrary members and
    /// reports the result as a change.
    /// </para>
    /// <para>
    /// <b>Derived facts are excluded</b>, which keeps the derivation DAG one level deep. Aggregating
    /// aggregates would make the staleness cascade recursive, and a recursive cascade inside a supersede
    /// statement is one that eventually gets moved out of the transaction "for performance" — at which
    /// point stale derived values become retrievable.
    /// </para>
    /// <para>
    /// Defaults to empty rather than throwing, unlike the delta member above: an empty group is a
    /// perfectly ordinary answer that simply yields no aggregates, so a backend without this query
    /// degrades to "the accountant finds nothing" rather than failing an ingestion.
    /// </para>
    /// </remarks>
    Task<IReadOnlyList<Fact>> GetGroupFactsAsync(
        string subjectKey,
        string predicateKey,
        MemoryScope? scope,
        int limit,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Fact>>([]);

    /// <summary>
    /// Writes or refreshes one derived fact, repointing its <c>DERIVED_FROM</c> edges to
    /// <paramref name="inputFactIds"/> (30.6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Identity is the derivation key carried in <paramref name="fact"/>'s metadata, not the canonical
    /// triple: an aggregate's value changes on every recompute, so triple identity would spawn a fresh
    /// node per observation and leave one dead aggregate behind each time.
    /// </para>
    /// <para>
    /// <b>Throws by default</b>, for the same reason the delta member does. Silently accepting a write
    /// that never happened would leave the accountant reporting derived facts it did not store, and the
    /// feature's void witness — "flag on and zero derived facts materialised" — would then be reading a
    /// count that was never true.
    /// </para>
    /// </remarks>
    Task<Fact> UpsertDerivedAsync(
        Fact fact,
        IReadOnlyList<string> inputFactIds,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(
            "This IFactRepository implementation does not support derived (arithmetic) memory.");

    /// <summary>
    /// D2. Prospective firing at a point in time — the bitemporal twin of
    /// <see cref="GetDueFactsAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both clocks are NON-OPTIONAL</b>, exactly as on
    /// <see cref="SearchByCanonicalPredicatesAsOfAsync"/>. A firing query that defaulted one of them
    /// to "now" would fire reminders the system did not yet know about at the instant being asked
    /// about, and the extra rows are indistinguishable from reminders that legitimately came due.
    /// </para>
    /// <para>
    /// <b>The default returns EMPTY and never delegates to the live overload.</b> Delegating would
    /// make an implementation that has not been taught the clocks look as though it had — the same
    /// silent-off-state shape this codebase has now paid for seven times. An implementation either
    /// answers the bitemporal question or says it cannot.
    /// </para>
    /// </remarks>
    /// <param name="since">Opens the firing window — validity that opened at or before this is not due.</param>
    /// <param name="validAsOf">Valid-time clock: the instant the caller is asking "what is due" AT.</param>
    /// <param name="systemAsOf">Transaction-time clock: the fact must have been believed at this instant.</param>
    /// <param name="expiringWindow">Horizon past <paramref name="validAsOf"/> for the expiring section.</param>
    /// <param name="limit">Hard cap per section.</param>
    /// <param name="scope">Isolation scope for the read.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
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
    /// E-1. Facts reachable from <paramref name="seedFactIds"/> through an entity carrying a declared
    /// alias — the facts filed under a different name for the same thing.
    /// </summary>
    /// <remarks>
    /// Defaults to empty rather than delegating to an unaliased traversal. A store that cannot make
    /// this join should return nothing and let the caller measure a feature that is off, because a
    /// fallback that walked every <c>:ABOUT</c> edge would answer a different question — "facts
    /// sharing a subject" rather than "facts about the same thing under another name" — and would do
    /// it silently, which is how this codebase has produced numbers for features that never ran.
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
    /// E-1, bitemporally. The point-in-time twin: facts reached through a declared alias that were
    /// both BELIEVED and TRUE at the given instants.
    /// </summary>
    /// <remarks>
    /// Separate from the live overload rather than defaulting to it. Delegating would return facts the
    /// system did not yet know at <paramref name="systemAsOf"/>, and the extra rows are
    /// indistinguishable from ones the alias legitimately reached — which is the failure mode D2 was
    /// built to prevent, and which this feature reproduced on its first cut.
    /// </remarks>
    /// <param name="seedFactIds">The already-retrieved facts to expand from.</param>
    /// <param name="validAsOf">Valid-time clock — what was true in the world then.</param>
    /// <param name="systemAsOf">Transaction-time clock — what the system believed then.</param>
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
    /// Facts that became due in <c>(since, now]</c> and facts expiring within
    /// <paramref name="expiringWindow"/> (30.7).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Time-predicate selection. No embedding, no similarity floor, and that absence is the
    /// specification.</b> A reminder is off-topic by definition — nobody asks "is there anything I
    /// should know?" — so scoping this by similarity to the current query would reintroduce the exact
    /// failure it exists to fix.
    /// </para>
    /// <para>
    /// Defaults to <see cref="ProspectiveDueResult.Empty"/> rather than throwing: a store that cannot
    /// fire simply does not fire, which is a coherent state. The section diagnostics mark the section
    /// never-searched in that case, so silence stays distinguishable from "nothing was due" — the
    /// distinction a throwing default would enforce more loudly but at the cost of failing recalls that
    /// have nothing wrong with them.
    /// </para>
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
    /// Vector search over facts the prune let go of — <c>invalidated_reason = 'decay'</c> only (30.8).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Decayed, <b>not merely invalidated</b>. A superseded fact is also invalidated, and reporting one
    /// as forgotten would be wrong in the most damaging direction: the system did not forget it, it
    /// replaced it, and the replacement is live and should be answering.
    /// </para>
    /// <para>
    /// Defaults to empty — a store that cannot report forgetting simply does not report it, and the
    /// agent's answers are exactly what they were.
    /// </para>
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
    /// Every spelling a live person in scope is known by (its name, its aliases, and the names facts bound to a person
    /// used), distinct, at most <paramref name="limit"/>: the light first read of recall for people, which reads
    /// <see cref="GetPersonIdentitiesAsync"/> only when one of these is in the question or the page comes back full.
    /// </summary>
    Task<IReadOnlyList<string>> GetPersonNamesAsync(
        int limit,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not support decision-bound person details.");

    /// <summary>
    /// PEOPLE-READ-FEWER: recall's first read of people. Every live PERSON in scope with the names it is known by (as
    /// <see cref="GetPersonIdentitiesAsync"/> lists them, without deciding who is confirmed), or nobody and
    /// <see cref="PersonNamesPage.BoundReached"/> when the scope has <paramref name="limit"/> (0..1000) people or more.
    /// The default reads <see cref="GetPersonIdentitiesAsync"/>, so a backend with only that read answers the same.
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
    /// PEOPLE-READ-FEWER: who a question names and their facts, in one read. Of <paramref name="candidateIds"/> (the
    /// people who alone hold a name the question says, in its order, at most 16), the first three confirmed people, and
    /// their facts as <see cref="GetPersonDetailsAsync"/> reads them. The default reads
    /// <see cref="GetPersonIdentitiesAsync"/> and <see cref="GetPersonDetailsAsync"/>, so a backend with only those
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
    /// RECALL-NAMESAKE-LEAK: the live entities in scope that these facts are about (bound by identity or linked) and these
    /// messages mention, with what each is known as. At most 64 items and 32 entities. A backend that cannot tell returns
    /// none, and recall then filters nothing.
    /// </summary>
    Task<IReadOnlyList<RecalledItemEntity>> GetRecalledItemEntitiesAsync(
        IReadOnlyList<string> factIds,
        IReadOnlyList<string> messageIds,
        MemoryScope? scope,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RecalledItemEntity>>(Array.Empty<RecalledItemEntity>());

    /// <summary>
    /// R9-QUESTION-RESOLVE: the live people among <paramref name="holderIds"/> (at most 12) in scope, each with whether it is
    /// confirmed, what it is known as and whom an open decision pairs it with among them; in name order. None when the
    /// backend cannot tell, and recall then resolves nobody.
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
