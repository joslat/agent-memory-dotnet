using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Abstractions.Repositories;

/// <summary>
/// Optional historical recall over an inclusive valid-time period, as believed at
/// <c>knownAt</c>. States overlap the period up to their exclusive end. Events match
/// the period at the precision with which they were recorded.
/// </summary>
internal interface IPeriodFactRepository
{
    Task<IReadOnlyList<(Fact Fact, double Score)>> SearchPeriodAsync(
        float[] embedding, DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt,
        int limit, double minScore, MemoryScope? scope, CancellationToken cancellationToken = default,
        DerivedFactMode derivedMode = DerivedFactMode.Include);

    Task<IReadOnlyList<Fact>> ExpandPeriodAsync(
        IReadOnlyList<string> predicates, IReadOnlyList<string> priority,
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset knownAt, int limit,
        MemoryScope? scope, CancellationToken cancellationToken = default,
        DerivedFactMode derivedMode = DerivedFactMode.Include);
}
