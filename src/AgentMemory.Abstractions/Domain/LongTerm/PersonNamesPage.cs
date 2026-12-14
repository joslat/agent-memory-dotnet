namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// PEOPLE-READ-FEWER: recall's first read of people. Every live person in scope with the names it is known by (its name,
/// its aliases and the names facts bound to it used), or nobody and <see cref="BoundReached"/> when the scope has the
/// bound's number of people or more: a namesake may then lie past the bound, so a question names nobody.
/// </summary>
/// <remarks>
/// Whether a person is confirmed is not read here: <see cref="PersonIdentity.Confirmed"/> comes back false. The named
/// read decides it for the few people a question could name.
/// </remarks>
public sealed record PersonNamesPage
{
    /// <summary>The people and their names, ordered by entity id; empty when <see cref="BoundReached"/>.</summary>
    public required IReadOnlyList<PersonIdentity> People { get; init; }

    /// <summary>True when the scope has at least as many people as the read's bound.</summary>
    public bool BoundReached { get; init; }
}
