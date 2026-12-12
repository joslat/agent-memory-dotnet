using System.Globalization;
using System.Text;
using FuzzySharp;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// RM-311, the duplicate entity counter (after Neo4j agent-memory's stats query; strategy's known-names design, section 5):
/// per owner and type, the pairs of live entities that are probably one thing, each with why. Pairs, not verdicts: nothing
/// is merged or proposed by it. A pair an open identity proposal already holds is left out, since the review queue counts
/// it (<c>IIdentityDecisionRepository.CountPendingAsync</c>).
/// </summary>
/// <remarks>
/// Reasons, strongest first (a pair is counted once, with its strongest): <c>same-name</c>, the names are equal once case,
/// accents and punctuation are folded and a leading "the" is dropped; <c>alias</c>, an alias of one is the other's name;
/// <c>partial-name</c>, a one-word name of three letters or more is a word of the other's name ("Priya" and "Priya Nair");
/// <c>similar-name</c>, the names' token-sort ratio is at least <see cref="SimilarAtLeast"/> (the fuzzy matcher's measure),
/// compared within names that start with the same two letters.
/// </remarks>
internal static class LikelyDuplicates
{
    internal const string SameName = "same-name";
    internal const string Alias = "alias";
    internal const string PartialName = "partial-name";
    internal const string SimilarName = "similar-name";

    /// <summary>The token-sort ratio (0 to 100) at or above which two names count as nearly spelled the same.</summary>
    internal const int SimilarAtLeast = 90;

    /// <summary>At most this many names of one owner, type and first two letters are compared with each other.</summary>
    private const int SimilarBlock = 256;

    /// <summary>One live entity as the counter reads it.</summary>
    internal sealed record Row(string Id, string? OwnerId, string Type, string Name, IReadOnlyList<string> Aliases);

    /// <summary>A likely duplicate pair, its ids in ordinal order.</summary>
    internal sealed record Pair(string FirstId, string SecondId, string Reason);

    /// <summary>
    /// The likely duplicate pairs among <paramref name="rows"/>, ordered by id; <paramref name="held"/> are the pairs an open
    /// proposal already holds (either order), left out.
    /// </summary>
    internal static IReadOnlyList<Pair> Find(IEnumerable<Row> rows, IEnumerable<(string, string)>? held = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var heldKeys = new HashSet<(string, string)>((held ?? []).Select(p => Ordered(p.Item1, p.Item2)));
        var found = new Dictionary<(string, string), string>();
        void Add(string a, string b, string reason)
        {
            if (a == b) return;
            var key = Ordered(a, b);
            if (heldKeys.Contains(key) || found.ContainsKey(key)) return;
            found[key] = reason;
        }
        foreach (var bucket in rows.Where(r => r is not null).DistinctBy(r => r.Id)
                     .GroupBy(r => (r.OwnerId ?? "", r.Type.ToUpperInvariant())))
        {
            var named = bucket.Select(r => (Row: r, Key: Normalize(r.Name))).Where(x => x.Key.Length > 0)
                .OrderBy(x => x.Row.Id, StringComparer.Ordinal).ToList();
            // same-name
            foreach (var group in named.GroupBy(x => x.Key, StringComparer.Ordinal))
            {
                var ids = group.Select(x => x.Row.Id).ToList();
                for (var i = 0; i < ids.Count; i++)
                    for (var j = i + 1; j < ids.Count; j++) Add(ids[i], ids[j], SameName);
            }
            // alias
            var byName = named.ToLookup(x => x.Key, x => x.Row.Id, StringComparer.Ordinal);
            foreach (var (row, _) in named)
                foreach (var alias in row.Aliases.Select(Normalize).Where(a => a.Length > 0).Distinct(StringComparer.Ordinal))
                    foreach (var other in byName[alias]) Add(row.Id, other, Alias);
            // partial-name
            var byWord = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (row, key) in named)
            {
                var words = key.Split(' ');
                if (words.Length < 2) continue;
                foreach (var word in words.Distinct(StringComparer.Ordinal))
                    (byWord.TryGetValue(word, out var list) ? list : byWord[word] = []).Add(row.Id);
            }
            foreach (var (row, key) in named.Where(x => !x.Key.Contains(' ') && x.Key.Length >= 3))
                if (byWord.TryGetValue(key, out var holders))
                    foreach (var other in holders) Add(row.Id, other, PartialName);
            // similar-name
            foreach (var block in named.GroupBy(x => x.Key.Length >= 2 ? x.Key[..2] : x.Key, StringComparer.Ordinal))
            {
                var members = block.Take(SimilarBlock).ToList();
                for (var i = 0; i < members.Count; i++)
                    for (var j = i + 1; j < members.Count; j++)
                        if (members[i].Key != members[j].Key &&
                            Fuzz.TokenSortRatio(members[i].Key, members[j].Key) >= SimilarAtLeast)
                            Add(members[i].Row.Id, members[j].Row.Id, SimilarName);
            }
        }
        return [.. found.Select(pair => new Pair(pair.Key.Item1, pair.Key.Item2, pair.Value))
            .OrderBy(p => p.FirstId, StringComparer.Ordinal).ThenBy(p => p.SecondId, StringComparer.Ordinal)];
    }

    /// <summary>Lower case, accents and punctuation folded, spaces collapsed, a leading "the" dropped.</summary>
    internal static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var text = new StringBuilder(name.Length);
        foreach (var ch in name.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            text.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }
        var words = text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && words[0] == "the") words = words[1..];
        return string.Join(' ', words);
    }

    private static (string, string) Ordered(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
}
