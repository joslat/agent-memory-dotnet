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
    /// <paramref name="recordsKept"/>: whether this write keeps unresolved-mention records (the writer listed the turn's names),
    /// the only evidence a binding by name alone can be disputed with.
    /// </summary>
    internal async Task<IReadOnlyList<ExtractedEntity>> StoredFactEndsAsync(IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, string message, MemoryScope? scope, bool recordsKept, CancellationToken cancellationToken)
    {
        // FACT-END-BIND (BindStoredFactEnds, opt-in) binds by the stored name with no reader; it takes precedence.
        if (Enabled && _configuration.BindStoredFactEnds)
        {
            // WIRING-AUDIT W5: with no records kept, the dispute read is empty rather than unknown, so a name the store has
            // seen disputed bound with no guard; a binding by name alone needs the evidence that could dispute it.
            if (!recordsKept) { SpanCounts.AddToCurrent("memory.extract.resolution", "identity.fact_end_bind_no_records"); return []; }
            return _entities is null || scope?.OwnerId is not { Length: > 0 } bindOwner || string.IsNullOrWhiteSpace(message) ? []
                : await BoundFactEndsAsync(facts, mentions, message, bindOwner, scope, cancellationToken).ConfigureAwait(false);
        }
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

    // FACT-END-BIND: at most this many ends a turn, each one owner-scoped fitting read; one dispute read for all of them.
    private const int BoundFactEndsPerIngestion = 8;
    private const int FittingReadLimit = 16;
    private static readonly string[] BindableTypes = ["PERSON", "ORGANIZATION", "LOCATION"];
    private static readonly HashSet<string> DisputeCodes = new(StringComparer.Ordinal) { "gated_different", "gated_unsure" };

    /// <summary>
    /// FACT-END-BIND (<see cref="Abstractions.Options.IdentityResolutionOptions.BindStoredFactEnds"/>): the turn's fact ends
    /// that are the stored name (or an alias) of exactly one live person, organisation or place of the owner, not disputed,
    /// as implied, non-gated mentions of it under the end's own words, so the turn's facts bind to its decision. A rival is
    /// any live entity of those kinds whose name words are all in the end, read as the identity scorer reads a mention
    /// (<see cref="NameFilings.MentionWords"/>: no possessive's owner, no common noun's place). Strategy 20-rearchitecture,
    /// REGISTER 23 Dec (free ceiling on four sealed reads: LINK-NET k2 +0.072 to +0.094, wrong links +0 to +4).
    /// </summary>
    private async Task<IReadOnlyList<ExtractedEntity>> BoundFactEndsAsync(IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, string message, string owner, MemoryScope scope, CancellationToken cancellationToken)
    {
        const string Span = "memory.extract.resolution";
        var found = new List<(Entity Holder, string Said, string Quote)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var turn = mentions.Select(mention => NameFilings.MentionWords(mention.Name)).Where(words => words.Count > 0).ToList();
        foreach (var end in facts.SelectMany(fact => new[] { fact.Subject, fact.Object }))
        {
            if (found.Count >= BoundFactEndsPerIngestion) break;
            var name = Canonical(end);
            if (name.Length == 0 || !seen.Add(name) || MemoryUserNames.IsSelf(end)) continue;
            var words = NameFilings.MentionWords(end);
            var proper = NameWords(end).SelectMany(word => NameFilings.Words(word)).Where(words.Contains).ToHashSet(StringComparer.Ordinal);
            if (proper.Count == 0) continue;
            // A mention of the turn that holds the end's words, or whose words the end holds, decides who the end means.
            if (turn.Any(held => held.IsSubsetOf(words) || words.IsSubsetOf(held))) continue;
            var fitting = await _entities!.FindFittingAsync(end.Trim(), proper, BindableTypes, null, scope, FittingReadLimit,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var holders = fitting.Where(entity => string.Equals(entity.OwnerId, owner, StringComparison.Ordinal) &&
                    BindableTypes.Contains(entity.Type.ToUpperInvariant()) && HoldsWholeName(entity, words))
                .DistinctBy(entity => entity.EntityId).ToList();
            if (holders.Count != 1)
            {
                SpanCounts.AddToCurrent(Span, holders.Count == 0 ? "identity.fact_end_bind_no_holder" : "identity.fact_end_bind_two_holders");
                continue;
            }
            var holder = holders[0];
            // The end must be the holder's stored name or alias: a binding rests on the fact's own words, and the turn's
            // facts bind to a decision only under the name they say.
            if (!holder.Aliases.Prepend(holder.Name).Any(held => Canonical(held) == name))
            { SpanCounts.AddToCurrent(Span, "identity.fact_end_bind_says_more"); continue; }
            if (found.Any(other => other.Holder.EntityId == holder.EntityId)) continue;
            // The quote the reference rests on: the end as the message says it, else the end's longest name word said whole.
            var quote = SaidWhole(message, end.Trim()) ?? NameWords(end).OrderByDescending(word => word.Length)
                .Select(word => SaidWhole(message, word)).FirstOrDefault(said => said is not null);
            if (quote is null) { SpanCounts.AddToCurrent(Span, "identity.fact_end_bind_not_said"); continue; }
            found.Add((holder, end.Trim(), quote));
        }
        if (found.Count == 0) return [];
        var records = await _repository!.ListRefusedNameRecordsAsync(found.Select(item => item.Holder.EntityId).ToArray(), owner,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (records is null) { SpanCounts.AddToCurrent(Span, "identity.fact_end_bind_disputes_unknown"); return []; }
        var added = new List<ExtractedEntity>();
        foreach (var (holder, said, quote) in found)
        {
            // A name the reader refused as a different or unsure person, said whole, is one the store knows two bearers of.
            if (records.Any(record => record.RefusalCode is { } code && DisputeCodes.Contains(code) &&
                    string.Equals(record.OwnerId, owner, StringComparison.Ordinal) && record.CandidateIds.Contains(holder.EntityId) &&
                    HoldsWholeName(holder, NameFilings.MentionWords(record.Said))))
            {
                SpanCounts.AddToCurrent(Span, "identity.fact_end_bind_disputed");
                continue;
            }
            SpanCounts.AddToCurrent(Span, "identity.fact_end_bound");
            added.Add(new ExtractedEntity
            {
                Name = said, Type = holder.Type, Confidence = 1,
                Reference = new() { EntityId = holder.EntityId, Quote = quote, Implied = true, FactEnd = true },
            });
        }
        return added;
    }

    /// <summary>Whether the entity's name, or an alias, has words that are all among <paramref name="words"/>.</summary>
    private static bool HoldsWholeName(Entity entity, IReadOnlySet<string> words) =>
        words.Count > 0 && entity.Aliases.Prepend(entity.Name).Any(held => NameFilings.MentionWords(held) is { Count: > 0 } name && name.IsSubsetOf(words));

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
