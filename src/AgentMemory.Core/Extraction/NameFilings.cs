using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// AREAS-P1-FILE (<see cref="Abstractions.Options.IdentityResolutionOptions.FileFactsByNameWord"/>): which facts of a turn
/// are filed under which of its identity decisions. A fact is filed under a decision of one of its source messages when the
/// fact's words hold a word of three letters or more of the decision's name (without a possessive's owner or the place it
/// is in) that no other identity decided in that turn holds. The words are read exactly as the identity scorer reads a
/// mention (the scenario tool's <c>IdentityKindsScorer.MentionWords</c> and <c>Words</c>), the rule the free count
/// measured. Pure.
/// </summary>
internal static class NameFilings
{
    private static readonly HashSet<string> SmallWords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "of", "in", "at", "for", "and", "to", "on", "other", "own", "my", "her", "his", "their", "its", "also",
    };

    private static readonly Regex Possessive = new(
        @"(?:\b(?:her|his|my|our|their|your|the)\s+)?(?:\b\p{Lu}[\p{L}\p{M}]*\.?\s+){0,3}[\p{L}\p{M}]+['’]s(?=\s)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, IdentityPatterns.Timeout);

    private static readonly Regex PlaceItIsIn = new(@"\s+in\s+\p{Lu}.*$", RegexOptions.CultureInvariant, IdentityPatterns.Timeout);

    /// <summary>The words of a text: lower case, without accents or punctuation, longer than one letter, no small words.</summary>
    internal static HashSet<string> Words(string? text)
    {
        var plain = new StringBuilder();
        foreach (var c in (text ?? "").Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 1 && !SmallWords.Contains(w))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>A name's words without a possessive's owner ("Clara's cat Luna" names the cat) or a common noun's place.</summary>
    internal static HashSet<string> MentionWords(string? name)
    {
        var words = name ?? "";
        var place = PlaceItIsIn.Match(words);
        if (place.Success && !words[..place.Index].Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => char.IsUpper(w[0])))
            words = words[..place.Index];
        var all = Words(words);
        var possessive = Possessive.Match(words);
        if (!possessive.Success) return all;
        var owned = new HashSet<string>(all, StringComparer.Ordinal);
        owned.ExceptWith(Words(possessive.Value));
        return owned.Count > 0 ? owned : all;
    }

    /// <summary>
    /// The turn's filings. A decision's identity is its confirmed entity, else its observation's; two decisions of one
    /// identity hold a word once, and the fact is filed under the first of them by id. Each fact and decision once.
    /// </summary>
    internal static IReadOnlyList<IdentityNameFiling> Of(IReadOnlyList<IdentityDecisionWrite> plans, IEnumerable<Fact> facts)
    {
        var decisions = plans.Select(plan => plan.Decision).DistinctBy(decision => decision.DecisionId).ToList();
        var filings = new List<IdentityNameFiling>();
        foreach (var fact in facts.DistinctBy(fact => fact.FactId))
        {
            var sources = fact.SourceMessageIds.ToHashSet(StringComparer.Ordinal);
            if (sources.Count == 0) continue;
            var holders = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var decision in decisions.Where(d => d.Context.SourceMessageIds.Any(sources.Contains)))
            {
                var identity = decision.ConfirmedEntityId ?? decision.Observation.EntityId;
                if (string.IsNullOrEmpty(identity)) continue;
                foreach (var word in MentionWords(decision.Observation.Name).Where(word => word.Length >= 3))
                {
                    var byIdentity = holders.TryGetValue(word, out var found) ? found : holders[word] = new(StringComparer.Ordinal);
                    if (!byIdentity.TryGetValue(identity, out var first) || string.CompareOrdinal(decision.DecisionId, first) < 0)
                        byIdentity[identity] = decision.DecisionId;
                }
            }
            var factWords = Words($"{fact.Subject} {fact.Predicate} {fact.Object}");
            var filed = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (word, byIdentity) in holders)
                if (byIdentity.Count == 1 && factWords.Contains(word))
                    filed.Add(byIdentity.Values.Single());
            filings.AddRange(filed.Select(decisionId => new IdentityNameFiling { FactId = fact.FactId, DecisionId = decisionId }));
        }
        return filings;
    }
}
