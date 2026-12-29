using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>
/// Optional atomic decision/binding storage. Implementations preserve source observations and keep
/// pending proposals separate from legacy equality. Null owner means shared-only, never unscoped.
/// </summary>
public interface IIdentityDecisionRepository
{
    /// <summary>Whether the owned schema and atomic decision capability were explicitly enabled.</summary>
    bool IsEnabled { get; }

    /// <summary>Whether repository calls inside a scoped ingestion can commit together or roll back together.</summary>
    bool SupportsAtomicIngestion => false;
    /// <summary>Whether a caller-owned write transaction would prevent this ingestion owning its commit boundary.</summary>
    bool HasActiveWriteTransaction => false;

    /// <summary>
    /// Runs one ingestion atomically, locking its identity owner/shared scopes before any repository write.
    /// All storage calls made by work must join this transaction. Model calls belong outside this callback.
    /// A lost commit acknowledgement requires retrying stable observation keys; it does not imply rollback.
    /// </summary>
    Task<T> ExecuteScopedAsync<T>(string? ownerId, bool includeShared, IReadOnlyList<string> sourceMessageIds,
        Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend does not support atomic scoped ingestion.");

    /// <summary>
    /// Persist an initial decision and its fact-role support atomically, or replay its stable key.
    /// Candidate evidence and target scope are revalidated at the write boundary. Replays preserve
    /// reviewed state. The durable outcome is all-or-none. A lost commit acknowledgement may leave the complete operation stored; retry its stable key to discover that outcome without duplicating support.
    /// </summary>
    Task<IdentityDecision> SaveAsync(IdentityDecisionWrite request, string? ownerId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Whether original relationship assertions and decision-owned endpoints can commit atomically.</summary>
    bool SupportsRelationshipIngestion => false;

    /// <summary>
    /// Store an immutable original relationship claim with optional source/target decision support.
    /// Unresolved claims remain inspectable without guessed links. Replay preserves original support.
    /// No ordinary RELATED_TO edge is adopted or rewritten by this operation.
    /// </summary>
    Task<IdentityRelationshipObservation> SaveRelationshipObservationAsync(IdentityRelationshipObservation observation,
        string? ownerId = null, bool includeShared = false, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot retain relationship observations and endpoint support.");

    /// <summary>
    /// R9-RECORD: whether this backend keeps unresolved-mention records
    /// (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>). A backend that does not keeps none, and ingestion reads
    /// nothing for them.
    /// </summary>
    bool SupportsUnresolvedMentions => false;

    /// <summary>
    /// R9-RECORD: writes a turn's unresolved-mention records, each by its id (a retry writes the same records), with a link
    /// from each of its <see cref="UnresolvedMention.FactIds"/> of the owner. Inside the turn's scoped ingestion. Every
    /// record must be <paramref name="ownerId"/>'s; a record of the same id that belongs to another owner is left as it is.
    /// Returns how many were written. Records never change an entity, a decision or a binding.
    /// </summary>
    Task<int> SaveUnresolvedMentionsAsync(IReadOnlyList<UnresolvedMention> mentions, string ownerId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend does not keep unresolved-mention records.");

    /// <summary>
    /// FACT-END-BIND (<see cref="Options.IdentityResolutionOptions.BindStoredFactEnds"/>): the owner's unresolved-mention records
    /// of refused references (<see cref="UnresolvedMention.RefusedOrigin"/>) whose refusal code is <c>gated_different</c> or
    /// <c>gated_unsure</c> and whose candidates hold one of <paramref name="candidateIds"/> (at most 32): evidence that the
    /// store has met someone the reader would not take for that entity. At most 64 records, by id. Null when the backend
    /// cannot tell, and the caller then binds nothing on a name alone.
    /// </summary>
    Task<IReadOnlyList<UnresolvedMention>?> ListRefusedNameRecordsAsync(IReadOnlyCollection<string> candidateIds, string ownerId,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<UnresolvedMention>?>(null);

    /// <summary>
    /// AREAS-P1-FILE (<see cref="Options.IdentityResolutionOptions.FileFactsByNameWord"/>): files each fact under the
    /// decision whose name it says, apart from the bindings, inside the turn's scoped ingestion. Only the owner's facts;
    /// a filing already kept is kept once. Returns how many facts were written. Filings never change an entity, a decision
    /// or a binding. A backend that keeps no filings writes none.
    /// </summary>
    Task<int> SaveNameFilingsAsync(IReadOnlyList<IdentityNameFiling> filings, string? ownerId,
        CancellationToken cancellationToken = default) => Task.FromResult(0);

    /// <summary>
    /// The held-record pass (<c>IdentityResolutionOptions.HeldRecordPass</c>): whether this backend can list a session's
    /// unresolved-mention records, an owner's messages and the messages an entity was mentioned in. A backend that cannot
    /// leaves the pass with nothing to do.
    /// </summary>
    bool SupportsHeldRecordPass => false;

    /// <summary>
    /// The held-record pass: the owner's unresolved-mention records whose first source message belongs to
    /// <paramref name="sessionId"/>, with every field (facts, candidates, sources, said type), ordered by that message's time
    /// then the record id. Owner-checked: another owner's records and messages are never read.
    /// </summary>
    Task<IReadOnlyList<UnresolvedMention>> ListSessionUnresolvedMentionsAsync(string ownerId, string sessionId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list a session's unresolved-mention records.");

    /// <summary>
    /// The held-record pass: every live message of the owner, across all sessions, ordered by time then id (the order the
    /// pass numbers them in).
    /// </summary>
    Task<IReadOnlyList<OwnerMessageText>> ListOwnerMessagesAsync(string ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's messages.");

    /// <summary>
    /// The held-record pass: for each of <paramref name="entityIds"/> that is a live entity of the owner (not merged away, not
    /// invalidated), the ids of the messages it is evidenced in: its own source messages, the messages of the decisions
    /// confirmed to it, and the sources of the facts bound to it. An id that is gone, retired or another owner's is absent.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetEntityEvidenceMessageIdsAsync(IReadOnlyCollection<string> entityIds,
        string ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot read an entity's evidence messages.");

    /// <summary>Inspect an original relationship claim in its exact owner scope; null means shared-only.</summary>
    Task<IdentityRelationshipObservation?> GetRelationshipObservationAsync(string observationId,
        string? ownerId = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot read original relationship observations.");

    /// <summary>
    /// Apply an explicit scoped review atomically with its immutable revision and decision-owned support.
    /// The expected version prevents lost updates; an identical operation key is idempotent even after later reviews.
    /// No model runs inside this operation and no unowned ABOUT/RELATED_TO link is removed.
    /// </summary>
    Task<IdentityReviewResult> ReviewAsync(IdentityReviewRequest request, string? ownerId = null,
        bool includeShared = false, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot review or revoke decisions atomically.");

    /// <summary>Newest-first immutable revisions in the exact owner scope, at most 64 per call.</summary>
    Task<IReadOnlyList<IdentityDecision>> GetHistoryAsync(string decisionId, string? ownerId = null,
        int limit = 32, long? beforeVersion = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot read revision history.");

    /// <summary>
    /// The review queue: the owner's decisions that still hold open proposals (Pending candidates), in decision-id order
    /// for stable paging (pass the last returned id as <paramref name="afterDecisionId"/>). Bounded at 1 to 256 per call;
    /// a null owner lists shared decisions only. A reviewed proposal leaves the queue. Backends without a queue reject it.
    /// </summary>
    Task<IReadOnlyList<IdentityDecision>> ListPendingAsync(string? ownerId, int limit, string? afterDecisionId = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not list identity proposals for review.");

    /// <summary>
    /// IBP-10: how many of the owner's decisions still hold open proposals, the size of <see cref="ListPendingAsync"/>'s
    /// queue, so a growing queue is seen without paging through it. A null owner counts shared decisions only. Backends
    /// without a queue reject it.
    /// </summary>
    Task<long> CountPendingAsync(string? ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not count identity proposals for review.");

    /// <summary>
    /// ER-EXPLAIN: the decisions whose stored record names an entity (its own observation's, those confirmed into it, those
    /// proposing it, and those that were offered it as a candidate), oldest first, at most <paramref name="limit"/> (1 to
    /// 256), in the exact owner scope; a null owner reads shared decisions only. What <see cref="IdentityExplanation"/>
    /// reads: <c>HowResolved(id, decisions)</c>, and <c>WhySeparate(a, b, ...)</c> over both entities' lists. A review-time
    /// read, not for the write path. Backends without it reject it.
    /// </summary>
    Task<IReadOnlyList<IdentityDecision>> ListForEntityAsync(string entityId, string? ownerId, int limit = 64,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not list an entity's identity decisions.");

    /// <summary>Read the current decision only in its exact owner scope.</summary>
    Task<IdentityDecision?> GetAsync(string decisionId, string? ownerId = null,
        CancellationToken cancellationToken = default);
}
