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
    /// Whether this backend keeps unresolved-mention records
    /// (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>). A backend that does not keeps none, and ingestion reads
    /// nothing for them.
    /// </summary>
    bool SupportsUnresolvedMentions => false;

    /// <summary>
    /// Writes a turn's unresolved-mention records, each by its id (a retry writes the same records), with a link
    /// from each of its <see cref="UnresolvedMention.FactIds"/> of the owner. Inside the turn's scoped ingestion. Every
    /// record must be <paramref name="ownerId"/>'s; a record of the same id that belongs to another owner is left as it is.
    /// Returns how many were written. Records never change an entity, a decision or a binding.
    /// With <paramref name="keepWholeRecord"/> (<c>IdentityResolutionOptions.WholeRecord</c>, design 44), in the same transaction and
    /// after that write, each record also gets <c>(record)-[:CONSIDERED {rank, by: 'writer'}]-&gt;(entity)</c> to each candidate
    /// it keeps that is the owner's (rank is the 1-based position in <see cref="UnresolvedMention.CandidateIds"/>) and
    /// <c>(record)-[:SAID_IN]-&gt;(message)</c> to each source message of one of the owner's conversations. Each edge is a bare
    /// MERGE: a repeat writes no second edge. Off, nothing more is written.
    /// </summary>
    Task<int> SaveUnresolvedMentionsAsync(IReadOnlyList<UnresolvedMention> mentions, string ownerId,
        CancellationToken cancellationToken = default, bool keepWholeRecord = false) =>
        throw new NotSupportedException("This identity backend does not keep unresolved-mention records.");

    /// <summary>
    /// <see cref="Options.IdentityResolutionOptions.BindStoredFactEnds"/>: the owner's unresolved-mention records
    /// of refused references (<see cref="UnresolvedMention.RefusedOrigin"/>) whose refusal code is <c>gated_different</c> or
    /// <c>gated_unsure</c> and whose candidates hold one of <paramref name="candidateIds"/> (at most 32): evidence that the
    /// store has met someone the reader would not take for that entity. One record per said name, refusal code and candidate
    /// list (repeats of one refusal are read once), at most 256, by id. A merge points the records at the survivor, so a
    /// dispute recorded against a merged-away entity lists its survivor. Null when the backend
    /// cannot tell, and the caller then binds nothing on a name alone.
    /// </summary>
    Task<IReadOnlyList<UnresolvedMention>?> ListRefusedNameRecordsAsync(IReadOnlyCollection<string> candidateIds, string ownerId,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<UnresolvedMention>?>(null);

    /// <summary>
    /// <see cref="Options.IdentityResolutionOptions.FileFactsByNameWord"/>: files each fact under the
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

    /// <summary>
    /// The copy-join pass (<c>IdentityResolutionOptions.CopyJoinPass</c>): the owner's LIVE IDENTITIES of the given types, in
    /// the owner's own scope (no shared entities): entities not retired, not merged away, and not the observation entity of a
    /// decision of the owner that is Confirmed (a shadow: the decision's identity is its confirmed target) or Pending (under
    /// review). The observation of a New decision is an identity. Each row carries the entity's evidence messages (as
    /// <see cref="GetEntityEvidenceMessageIdsAsync"/> reads them) and the entity ids recorded as NOT this identity: the
    /// candidates rejected by the decisions whose identity it is, and the candidates of the owner's refused-reference records
    /// (those with a refusal code) that said one of its names in one of its messages. Ordered by creation time, then id.
    /// Evidence and vetoes are read only for the entities that can be one side of a copy-join pair (every name one word and
    /// that word starting another name, or a name whose first word is such a copy's name); the others carry none. Backends
    /// that cannot answer reject it (see <see cref="SupportsHeldRecordPass"/>).
    /// </summary>
    Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's live identities.");

    /// <summary>
    /// The copy-join pass with <c>CopyJoinPassOptions.JoinPendingIdentities</c>: the owner's live identities as
    /// <see cref="ListLiveIdentitiesAsync"/> lists them, except that the observation of a Pending decision is an identity (a
    /// Pending decision preserves a separate identity with a reviewable proposal); only a Confirmed decision's observation is
    /// left out. Evidence and vetoes as there: for possible copy pairs.
    /// </summary>
    Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesIncludingPendingAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's live identities with pending ones.");

    /// <summary>
    /// The new-person review: the owner's live identities as <see cref="ListLiveIdentitiesAsync"/> lists them, with evidence and
    /// vetoes read for every one of them.
    /// </summary>
    Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesWithEvidenceAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's live identities with their evidence.");

    /// <summary>
    /// The new-person review with pending people included: as <see cref="ListLiveIdentitiesWithEvidenceAsync"/>,
    /// but a Pending decision's observation is an identity, as <see cref="ListLiveIdentitiesIncludingPendingAsync"/> lists it.
    /// </summary>
    Task<IReadOnlyList<LiveIdentity>> ListLiveIdentitiesWithEvidenceIncludingPendingAsync(string ownerId, IReadOnlyCollection<string> types,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's live identities with pending ones and their evidence.");

    /// <summary>
    /// The copy-join pass (design 44, the whole decision record): records that the owner's copy was weighed against its single
    /// holder, and the answer: <c>joining</c> before the merge, then <c>joined</c> once the merge took, or <c>join refused</c> when
    /// the store declined it. Writes <c>(copy)-[:CONSIDERED {rank: 1, name_form: 'first word', said_together: false, by:
    /// 'copy-join'}]-&gt;(holder)</c> and <c>identity_answer</c>, <c>identity_answer_by = 'copy-join'</c> on the copy. A bare MERGE
    /// then SET, no time in any id: a repeat writes nothing new. Both entities must be the owner's. No query reads the edge.
    /// </summary>
    Task RecordCopyJoinAsync(string ownerId, string copyEntityId, string holderEntityId, string answer,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot record a copy join.");

    /// <summary>
    /// The copy-join pass, AFTER its merge and retirement: the copy's evidence moves to the survivor, so the said-together guard
    /// holds on later runs. Links the survivor <c>EXTRACTED_FROM</c> each of <paramref name="evidenceMessageIds"/> that belongs
    /// to one of the owner's conversations, and adds the copy's <c>source_message_ids</c> to the survivor's. Both entities
    /// must be the owner's.
    /// </summary>
    Task MoveCopyEvidenceAsync(string ownerId, string copyEntityId, string survivorEntityId,
        IReadOnlyCollection<string> evidenceMessageIds, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot move a copy's evidence to its survivor.");

    /// <summary>
    /// The held-record pass with the whole decision record on (design 44): writes the answer the pass gave the owner's record,
    /// linked or not: <c>identity_answer</c> (<paramref name="answer"/>), <c>identity_answer_by = 'held-pass'</c>,
    /// <c>identity_answer_reason</c>, <c>identity_answer_pick</c> and <c>identity_answer_count</c> (one more than before) on the
    /// record; on each <c>CONSIDERED</c> edge from the record to a candidate in <paramref name="shownLabels"/> (entity id to
    /// label) <c>label</c> and <c>shown = true</c>; on every other <c>CONSIDERED</c> edge of the record <c>shown = false</c>.
    /// The record must be the owner's. Nothing else changes.
    /// </summary>
    Task RecordHeldRecordAnswerAsync(string ownerId, string recordId, string answer, string? reason, string? pickEntityId,
        IReadOnlyDictionary<string, string> shownLabels, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot record a held-record answer.");

    /// <summary>
    /// The held-record pass, when the review that confirms its link is refused: withdraws what the save before it wrote, in one
    /// transaction: the owner's decision <paramref name="decisionId"/> if it is still Pending (its revisions, fact bindings and
    /// <c>POSSIBLE_SAME_AS</c> edges), and retires its observation entity <paramref name="observationEntityId"/> (sets
    /// <c>invalidated_at</c>). Returns false, and changes nothing, when the decision is not the owner's, is not Pending, or
    /// is not there. A decision that was confirmed is never withdrawn.
    /// </summary>
    Task<bool> WithdrawPendingDecisionAsync(string decisionId, string observationEntityId, string ownerId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot withdraw a pending decision.");

    /// <summary>
    /// Identity questions (<c>IIdentityQuestions</c>, registered only by <c>AddIdentityQuestions()</c>): whether this backend can list an
    /// owner's held mentions with their answers, the live people a name fits and the sources of pending decisions, and note an owner's
    /// answer on a held mention. A backend that cannot leaves the questions empty.
    /// </summary>
    bool SupportsIdentityQuestions => false;

    /// <summary>
    /// Identity questions: the owner's unresolved-mention records whose first source message is a live message of one of the owner's
    /// own conversations, at most <paramref name="limit"/> (1 to 4096), ordered by that message's time then the record id. Each comes
    /// with every record field and the owner's facts that name it, the session, time and text of that message, who answered the record
    /// (<c>identity_answer_by</c>, null for no one), and the owner's decision the held-record link made for it, if any.
    /// </summary>
    Task<IReadOnlyList<OwnerHeldMention>> ListOwnerHeldMentionsAsync(string ownerId, int limit,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's held mentions.");

    /// <summary>
    /// Identity questions: the owner's live people that are among <paramref name="entityIds"/> or go by one of
    /// <paramref name="names"/> (compared lower case and trimmed, against the name, the canonical name, each alias and each name identity
    /// saw the person under), each with all of those names. A live person is an entity of type PERSON that is not retired, not merged
    /// away, and not the observation of a decision that is confirmed to another entity or still pending. At most 512 ids and 512 names.
    /// </summary>
    Task<IReadOnlyList<PersonNames>> ListLivePeopleAsync(string ownerId, IReadOnlyCollection<string> entityIds,
        IReadOnlyCollection<string> names, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot list an owner's live people by name.");

    /// <summary>
    /// Identity questions: for each of the owner's decisions in <paramref name="sources"/> (decision id to the id of its first source
    /// message, at most 512), the session and time of that message when it is a message of one of the owner's own conversations, and
    /// how many live facts the decision binds. A decision that is not the owner's is absent.
    /// </summary>
    Task<IReadOnlyDictionary<string, DecisionQuestionSource>> ReadDecisionQuestionSourcesAsync(IReadOnlyDictionary<string, string> sources,
        string ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot read the sources of pending decisions.");

    /// <summary>
    /// Identity questions: notes the owner's answer on the owner's held record <paramref name="recordId"/>: <c>identity_answer</c>
    /// (<paramref name="answer"/>), <c>identity_answer_by = 'user'</c>, <c>identity_answer_reason = 'user answer'</c>,
    /// <c>identity_answer_pick</c> and <c>identity_answer_count</c> (one more than before). The record must be the owner's. Nothing
    /// else changes.
    /// </summary>
    Task RecordUserAnswerAsync(string ownerId, string recordId, string answer, string? pickEntityId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot record a user's answer.");

    /// <summary>
    /// The new-person review (<c>IdentityResolutionOptions.NewPersonReview</c>): for each of <paramref name="entityIds"/> that is
    /// an entity of the owner, the answer an earlier review left on it (<c>identity_answer_by</c>, null for none) and the live
    /// facts it is the subject of by an identity binding (fact id, the text "subject predicate object", its source messages),
    /// by fact id. An id that is gone or another owner's is absent. At most 400 ids.
    /// </summary>
    Task<IReadOnlyDictionary<string, IdentityReviewView>> ReadIdentityReviewViewsAsync(IReadOnlyCollection<string> entityIds, string ownerId,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot read identities for the new-person review.");

    /// <summary>
    /// The new-person review (design 44, the whole decision record): records the answer for the owner's new entity
    /// <paramref name="newEntityId"/>: <c>identity_answer</c>, <c>identity_answer_by = 'new-person-review'</c> and
    /// <c>identity_answer_reason</c> on it, and <c>(new)-[:CONSIDERED {by: 'new-person-review', label, shown: true, picked}]-&gt;(person)</c>
    /// to each person in <paramref name="shownLabels"/> (entity id to label), <c>picked</c> true only for
    /// <paramref name="pickEntityId"/>. A bare MERGE then SET: a repeat writes nothing new. Every entity must be the owner's.
    /// Written before a join (a merge does not move it). No query reads the edges.
    /// </summary>
    Task RecordNewPersonReviewAsync(string ownerId, string newEntityId, string answer, string? reason, string? pickEntityId,
        IReadOnlyDictionary<string, string> shownLabels, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This identity backend cannot record a new-person review.");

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
    /// How many of the owner's decisions still hold open proposals, the size of <see cref="ListPendingAsync"/>'s
    /// queue, so a growing queue is seen without paging through it. A null owner counts shared decisions only. Backends
    /// without a queue reject it.
    /// </summary>
    Task<long> CountPendingAsync(string? ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not count identity proposals for review.");

    /// <summary>
    /// The decisions whose stored record names an entity (its own observation's, those confirmed into it, those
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

    /// <summary>
    /// For each of <paramref name="factIds"/> (at most 64) in the exact owner scope, the live identities its
    /// subject is bound to by a current binding, each with the host-verified keys asserted on it. A fact with no current
    /// subject binding is absent. What a writer's named close reads before closing one person's fact for another's
    /// statement (<c>ExtractionOptions.HostKeyedClosings</c>). Backends without it reject it, and the close goes on as before.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>>> ReadSubjectIdentitiesAsync(IReadOnlyList<string> factIds,
        string? ownerId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This backend does not read the identities facts are bound to.");
}

/// <summary>
/// One held mention of an owner as identity questions read it: the record, the session, time and text of the message it was said in,
/// who answered it (null for no one) and the decision the held-record link made for it (null for none).
/// </summary>
public sealed record OwnerHeldMention(UnresolvedMention Mention, string SessionId, DateTimeOffset MessageAtUtc, string MessageText,
    string? AnswerBy, IdentityDecision? HeldDecision);

/// <summary>A live person of an owner and every name it goes by (its name, canonical name, aliases and the names identity saw it under).</summary>
public sealed record PersonNames(string EntityId, string Name, IReadOnlyList<string> Names);

/// <summary>Where a decision was said (its first source message's session and time) and how many live facts it binds.</summary>
public sealed record DecisionQuestionSource(string DecisionId, string? SessionId, DateTimeOffset? MessageAtUtc, int BoundFacts);

/// <summary>An identity a fact's subject is bound to, with the host-verified keys asserted on it.</summary>
public sealed record SubjectIdentity(string EntityId, string Type, IReadOnlyList<VerifiedIdentityKey> Keys);

/// <summary>One entity as the new-person review reads it: an earlier review's answer, and the facts it is the subject of.</summary>
public sealed record IdentityReviewView(string EntityId, string? AnswerBy, IReadOnlyList<IdentityFactText> Facts);

/// <summary>A live fact bound to an entity as its subject: its id, "subject predicate object", and its source messages.</summary>
public sealed record IdentityFactText(string FactId, string Text, IReadOnlyList<string> SourceMessageIds);

/// <summary>
/// One live identity of an owner (<see cref="IIdentityDecisionRepository.ListLiveIdentitiesAsync"/>): the entity, the messages
/// that are evidence for it, and the entities recorded as not being it.
/// </summary>
public sealed record LiveIdentity(string EntityId, string Type, string Name, IReadOnlyList<string> Aliases, DateTimeOffset CreatedAtUtc,
    IReadOnlyList<string> EvidenceMessageIds, IReadOnlyList<string> VetoedEntityIds);
