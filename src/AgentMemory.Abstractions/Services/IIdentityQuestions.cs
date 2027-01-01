namespace AgentMemory.Abstractions.Services;

/// <summary>
/// Open identity questions ("is this Anna the Anna you told me about?") and the owner's answers to them. A question is a
/// person mention the store could not place: a held mention that fits stored people, or a decision still pending on candidates.
/// An answer is recorded as the owner's own review, at the owner's authority (above every model and rule), through the same
/// decision path every link takes. Opt-in: nothing registers it by default; call <c>AddIdentityQuestions()</c> to use it. Not
/// registering it changes no behaviour, query or stored datum. No model is called.
/// </summary>
public interface IIdentityQuestions
{
    /// <summary>
    /// The owner's open questions, most useful first: by the number of facts an answer would bind, then the latest mention. One
    /// question stands for every held mention and pending decision that share the said name (compared in canonical form), the
    /// candidate people and the session. The candidates are read when the list is made: the people the mention's own record or
    /// decision named, and every live person of the owner whose name, alias or a name identity saw it under is the said name, so a
    /// person an earlier answer created is offered too. Candidates that are retired, merged away, or still under review themselves are
    /// left out. A held mention already answered is not listed again.
    /// </summary>
    /// <param name="ownerId">The owner whose questions are listed; a question is always the owner's own.</param>
    /// <param name="limit">The most questions to return, 1 to 256.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task<IReadOnlyList<IdentityQuestion>> ListOpenAsync(string ownerId, int limit = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the owner's answer to one listed question. The question is read again first: when its candidates changed since it was
    /// listed (its id no longer matches), nothing is applied and the result is refused with <c>question_changed</c>; list again.
    /// <see cref="IdentityAnswer.Actor"/> must be the owner, or nothing is applied (<c>actor_not_owner</c>). A
    /// <see cref="IdentityAnswerKind.SamePerson"/> answer must name one of the question's candidates (<c>not_a_candidate</c>).
    /// <list type="bullet">
    /// <item><description>Same person: each held mention is linked to the chosen person with its facts bound, and each pending
    /// decision is confirmed to them.</description></item>
    /// <item><description>Someone else: the first mention becomes a person of its own with its facts bound (every candidate rejected),
    /// and every other mention of the question is linked to that new person, so one answer makes one person.</description></item>
    /// </list>
    /// Each change is a review by the owner, so a later review of lower authority cannot undo it when
    /// <c>IdentityProofOptions.RefuseLowerRank</c> is on, and closes that relied on a moved link reopen when
    /// <c>ExtractionOptions.ReopenClosesOnReview</c> is on. Each review's operation key is made from
    /// <see cref="IdentityAnswer.OperationId"/> and the decision, so sending the same answer again applies nothing twice.
    /// </summary>
    /// <param name="answer">The answer, naming the question by its id.</param>
    /// <param name="ownerId">The owner the question belongs to.</param>
    /// <param name="cancellationToken">Cancels the answer between reviews; each review is its own transaction.</param>
    Task<IdentityAnswerResult> AnswerAsync(IdentityAnswer answer, string ownerId, CancellationToken cancellationToken = default);
}

/// <summary>One open identity question: a name said, the people it may be, and what an answer would move.</summary>
public sealed record IdentityQuestion
{
    /// <summary>
    /// The question's id: a hash of the owner, the said name in canonical form, the sorted candidate ids and the session. The same
    /// question has the same id on every read; a new candidate gives a new id.
    /// </summary>
    public required string QuestionId { get; init; }

    /// <summary>The name as it was said (the first mention's words).</summary>
    public required string SaidForm { get; init; }

    /// <summary>The session the mentions were said in.</summary>
    public required string SessionId { get; init; }

    /// <summary>The people the name may be, by entity id.</summary>
    public IReadOnlyList<IdentityQuestionCandidate> Candidates { get; init; } = Array.Empty<IdentityQuestionCandidate>();

    /// <summary>The held mention records an answer would place.</summary>
    public IReadOnlyList<string> HeldMentionIds { get; init; } = Array.Empty<string>();

    /// <summary>The pending decisions an answer would review.</summary>
    public IReadOnlyList<string> DecisionIds { get; init; } = Array.Empty<string>();

    /// <summary>The messages the name was said in, so a host can show where.</summary>
    public IReadOnlyList<string> SourceMessageIds { get; init; } = Array.Empty<string>();

    /// <summary>How many facts an answer would bind to a person: the held mentions' facts and the pending decisions' bound facts.</summary>
    public int FactsAffected { get; init; }

    /// <summary>When the name was last said among the question's mentions; null when unknown.</summary>
    public DateTimeOffset? LastMentionedAtUtc { get; init; }
}

/// <summary>One person a question's name may be: the entity and its stored name.</summary>
public sealed record IdentityQuestionCandidate
{
    /// <summary>The candidate entity.</summary>
    public required string EntityId { get; init; }

    /// <summary>The candidate's stored name, to show the owner.</summary>
    public required string Label { get; init; }
}

/// <summary>What the owner said about a question.</summary>
public enum IdentityAnswerKind
{
    /// <summary>The name is one of the candidates: <see cref="IdentityAnswer.EntityId"/>.</summary>
    SamePerson,
    /// <summary>The name is none of the candidates: someone else.</summary>
    SomeoneElse
}

/// <summary>The owner's answer to one question.</summary>
public sealed record IdentityAnswer
{
    /// <summary>The question answered, as <see cref="IdentityQuestion.QuestionId"/> gave it.</summary>
    public required string QuestionId { get; init; }

    /// <summary>Same person or someone else.</summary>
    public required IdentityAnswerKind Kind { get; init; }

    /// <summary>For <see cref="IdentityAnswerKind.SamePerson"/>, the candidate chosen; ignored otherwise.</summary>
    public string? EntityId { get; init; }

    /// <summary>Who answered. Must be the owner: a question is the owner's, and only the owner's answer carries the user's authority.</summary>
    public required string Actor { get; init; }

    /// <summary>A stable key for this answer. Send the same key again to retry: nothing is applied twice.</summary>
    public required string OperationId { get; init; }
}

/// <summary>What an answer did: counts and fixed codes only.</summary>
public sealed record IdentityAnswerResult
{
    /// <summary>Mentions and decisions the answer placed now.</summary>
    public int Applied { get; init; }

    /// <summary>Mentions the same answer had already placed (a retry).</summary>
    public int AlreadyApplied { get; init; }

    /// <summary>How many parts of the answer were refused; each has a code in <see cref="RefusedCodes"/>.</summary>
    public int Refused { get; init; }

    /// <summary>
    /// One code per refusal: <c>actor_not_owner</c>, <c>question_changed</c>, <c>not_a_candidate</c> and <c>not_supported</c> refuse the
    /// whole answer; <c>authority_rank</c> (a higher authority already decided), <c>link_refused</c> and <c>review_refused</c> (the
    /// store's own checks refused a link or a review) refuse one mention or decision.
    /// </summary>
    public IReadOnlyList<string> RefusedCodes { get; init; } = Array.Empty<string>();

    /// <summary>Facts bound to a person by the parts applied now.</summary>
    public int FactsBound { get; init; }

    /// <summary>Closes reopened by the answer's reviews; null when reopening is off (<c>ExtractionOptions.ReopenClosesOnReview</c>).</summary>
    public int? ClosesReopened { get; init; }

    /// <summary>The person the answer placed the mentions on: the chosen candidate, or the new person; null when nothing was placed.</summary>
    public string? EntityId { get; init; }
}
