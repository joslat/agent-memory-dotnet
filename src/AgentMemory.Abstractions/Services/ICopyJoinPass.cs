namespace AgentMemory.Abstractions.Services;

/// <summary>
/// The copy-join pass (<see cref="Options.CopyJoinPassOptions"/>): joins each stored one-word copy of an entity to the single
/// stored full name of the same type that starts with its word, when the two were never said in one message. A host calls it
/// when a conversation session ends (after the held-record pass, when both run). Registered only when switched on.
/// </summary>
public interface ICopyJoinPass
{
    /// <summary>Joins the owner's one-word copies that qualify; returns what was considered and why each was or was not joined.</summary>
    Task<CopyJoinPassReport> RunAsync(string ownerId, CancellationToken cancellationToken = default);
}

/// <summary>What one run of the copy-join pass did.</summary>
public sealed record CopyJoinPassReport
{
    /// <summary>Stored entities of the joined types known only by one-word names.</summary>
    public int Considered { get; init; }

    /// <summary>Copies joined to their full name.</summary>
    public int Joined { get; init; }

    /// <summary>Copies no stored full name of their type starts with.</summary>
    public int NoHolder { get; init; }

    /// <summary>Copies two or more stored full names of their type start with: left alone.</summary>
    public int SeveralHolders { get; init; }

    /// <summary>Copies said in one message with their full name: two different ones, left alone.</summary>
    public int SaidTogether { get; init; }

    /// <summary>Pairs left alone because a recorded veto (a rejected candidate, a refused record) says the two are not one.</summary>
    public int Vetoed { get; init; }

    /// <summary>Joins the store declined (an entity gone or out of scope): nothing moved.</summary>
    public int Refused { get; init; }

    /// <summary>Each join made, in the order made.</summary>
    public IReadOnlyList<CopyJoin> Joins { get; init; } = [];
}

/// <summary>One join: the copy (now retired), the full name it joined, and the word they share.</summary>
public sealed record CopyJoin(string SourceEntityId, string TargetEntityId, string Word);
