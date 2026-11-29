namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// PEOPLE-READ-FEWER: who a question names and their facts, in one read: of the candidates given in the question's order,
/// the first three confirmed people, and the live facts bound to them as
/// <see cref="Repositories.IFactRepository.GetPersonDetailsAsync"/> reads them.
/// </summary>
public sealed record NamedPersonDetails
{
    /// <summary>The named people, in the candidates' order, at most three.</summary>
    public required IReadOnlyList<string> NamedIds { get; init; }

    /// <summary>Their facts, newest first and taken in turn from each person.</summary>
    public required IReadOnlyList<Fact> Facts { get; init; }
}
