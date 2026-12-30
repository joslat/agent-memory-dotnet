namespace AgentMemory.Abstractions.Services;

/// <summary>
/// The new-person review (<see cref="Options.NewPersonReviewOptions"/>): at a session's end, each person the session stored as
/// new is put to a reader with the session and the owner's earlier people; a person the reader recognises joins the earlier
/// one. A host calls it when a conversation session ends (through <see cref="IIdentitySessionEnd"/>). Registered only when on.
/// </summary>
public interface INewPersonReviewPass
{
    /// <summary>Reviews the people <paramref name="sessionId"/> stored as new for <paramref name="ownerId"/>; returns what each answer did.</summary>
    Task<NewPersonReviewReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>What one run of the new-person review did.</summary>
public sealed record NewPersonReviewReport
{
    /// <summary>People of the reviewed types first evidenced in the session.</summary>
    public int NewInSession { get; init; }

    /// <summary>New people put to the reader.</summary>
    public int Asked { get; init; }

    /// <summary>New people with no person stored before the session to compare with: not asked.</summary>
    public int NoEarlierPeople { get; init; }

    /// <summary>New people the reader recognised and the store joined to the earlier person.</summary>
    public int Joined { get; init; }

    /// <summary>New people the reader called someone new.</summary>
    public int AnsweredNew { get; init; }

    /// <summary>Unsure "same" answers left alone (only with <c>SurePicksOnly</c>).</summary>
    public int Unsure { get; init; }

    /// <summary>Answers naming no person shown, or that could not be read; and reader calls that failed or timed out.</summary>
    public int ReaderFailed { get; init; }

    /// <summary>Recognised pairs left alone because a recorded veto says the two are not one.</summary>
    public int Vetoed { get; init; }

    /// <summary>Recognised pairs left alone because the two were said in one message (two different people).</summary>
    public int SaidTogether { get; init; }

    /// <summary>Joins the store declined (an entity gone or out of scope): nothing moved.</summary>
    public int Refused { get; init; }

    /// <summary>New people already reviewed by an earlier run (their answer is on the graph): not asked again.</summary>
    public int SkippedExisting { get; init; }

    /// <summary>Each join made, in the order made: the new entity (now retired) and the earlier person it joined.</summary>
    public IReadOnlyList<CopyJoin> Joins { get; init; } = [];
}
