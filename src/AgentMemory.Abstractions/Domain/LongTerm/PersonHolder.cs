namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// R9-QUESTION-RESOLVE: one of the people holding a name a question says, with the evidence recall weighs to tell which one
/// the question means: whether facts are bound to it through a decided identity, what its own facts and source messages
/// say it is, and the other holders an open decision has not yet told apart from it. Data only, read for
/// <see cref="Options.RecallOptions.ResolveContestedNames"/>.
/// </summary>
public sealed record PersonHolder
{
    /// <summary>The person: its name, aliases, description and subtype are read.</summary>
    public required Entity Entity { get; init; }
    /// <summary>Whether facts are bound to it through a decided identity (an open proposal is not confirmed).</summary>
    public bool Confirmed { get; init; }
    /// <summary>What its own live facts and source messages say it is ("sister", "works as a nurse").</summary>
    public IReadOnlyList<string> KnownAs { get; init; } = Array.Empty<string>();
    /// <summary>The ids, among the holders asked about, of those an open decision pairs it with, either way round.</summary>
    public IReadOnlyList<string> PairedWith { get; init; } = Array.Empty<string>();
}
