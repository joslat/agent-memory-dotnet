using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// LINK-FACT-ENDS (<see cref="Abstractions.Options.IdentityResolutionOptions.DecideStoredFactEnds"/>, opt-in): a store-aware
/// writer is shown a bounded set of stored entities, so a fact naming a stored person it was not shown got no identity
/// decision on that name. Graphiti looks every fact end up in its whole store; this looks up each fact end the message says
/// whole, held whole by exactly one live person, organisation or place of the owner, and proposes it as a gated implied
/// mention (<see cref="ExtractedEntityReference.FactEnd"/>), which the gated reader decides like any other. Measured before
/// code on stored runs: strategy 09-identity-win/09-fact-ends.md and 13-graphiti-rethink.md (round 7, lever 1).
/// </summary>
internal sealed partial class IdentityIngestion
{
    // At most this many fact ends proposed a turn: each costs one owner-scoped name read and, when it passes, one reader call.
    private const int FactEndsPerIngestion = 4;

    private readonly IEntityRepository? _entities;

    /// <summary>
    /// The turn's facts' ends that name exactly one live stored person, organisation or place of the owner, as gated implied
    /// mentions. Empty unless <see cref="Abstractions.Options.IdentityResolutionOptions.DecideStoredFactEnds"/> is on.
    /// </summary>
    internal async Task<IReadOnlyList<ExtractedEntity>> StoredFactEndsAsync(IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, string message, MemoryScope? scope, CancellationToken cancellationToken)
    {
        if (!Enabled || !_configuration.DecideStoredFactEnds || _entities is null || _reader is null ||
            scope?.OwnerId is not { Length: > 0 } owner || string.IsNullOrWhiteSpace(message)) return [];
        var added = new List<ExtractedEntity>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var end in facts.SelectMany(fact => new[] { fact.Subject, fact.Object }))
        {
            if (added.Count >= FactEndsPerIngestion) break;
            var name = Canonical(end);
            if (name.Length == 0 || !seen.Add(name) || MemoryUserNames.IsSelf(end) || !NameWords(end).Any()) continue;
            // A mention of this turn already holds it, or names it apart ("user's landlord Arun" beside "Arun"): which one
            // a bare end means is not the writer's word.
            if (mentions.Concat(added).Any(mention => Canonical(mention.Name) == name || HoldsWords(mention.Name, end.Trim()))) continue;
            if (SaidWhole(message, end.Trim()) is not { } said) continue;
            var holder = await _entities.FindLiveByNameAsync(end.Trim(), type: null, scope, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            // The stored name held whole (an alias match is no fact end of that name), the owner's own, a kind the reader decides.
            if (holder is null || Canonical(holder.Name) != name || !string.Equals(holder.OwnerId, owner, StringComparison.Ordinal) ||
                holder.Type.ToUpperInvariant() is not ("PERSON" or "ORGANIZATION" or "LOCATION")) continue;
            SpanCounts.AddToCurrent("memory.extract.resolution", "identity.fact_end_proposed");
            added.Add(new ExtractedEntity
            {
                Name = holder.Name, Type = holder.Type, Confidence = 1,
                Reference = new() { EntityId = holder.EntityId, Quote = said, Implied = true, Gated = true, FactEnd = true },
            });
        }
        return added;
    }

    /// <summary>
    /// The replay's guard (strategy 09-fact-ends.md, "kept where the name is not inside another identity's longer name"): a
    /// fact end whose words are all inside another candidate's longer name of a comparable kind is the namesake shape no
    /// reader is shown apart.
    /// </summary>
    private static bool InsideAnotherName(string quote, IdentityCandidate target, IReadOnlyList<IdentityCandidate> candidates)
    {
        var words = AllWords(quote);
        return words.Count > 0 && candidates.Any(candidate => candidate.Entity.EntityId != target.Entity.EntityId &&
            KindGroup(candidate.Entity.Type) == KindGroup(target.Entity.Type) && AllWords(candidate.Entity.Name) is var other &&
            other.Count > words.Count && words.IsSubsetOf(other));
    }

    private static string Canonical(string? name) =>
        string.Join(" ", LetterRun.Matches(name ?? "").Select(match => match.Value.ToLowerInvariant()));

    /// <summary>The words as the text says them, whole and in any case, or null.</summary>
    private static string? SaidWhole(string text, string words) =>
        words.Length == 0 ? null : Regex.Match(text, $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(words)}(?![\p{{L}}\p{{M}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IdentityPatterns.Timeout) is { Success: true } match ? match.Value : null;

    private static bool HoldsWords(string text, string words) => SaidWhole(text, words) is not null;
}
