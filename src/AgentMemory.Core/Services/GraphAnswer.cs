using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Services;

/// <summary>
/// Answers a person question from the graph instead of from a question grammar. The question names one confirmed
/// person (the anchor). A possessive ("Dev Marsh's aunt", "the aunt of Dev Marsh") asks through one of the anchor's own
/// stored relationships. The target's live claims that share a content word with the question are the answer, or all of
/// them when the question asks only what the person does. Anything unclear abstains.
/// </summary>
internal static class GraphAnswer
{
    private static readonly HashSet<string> FunctionWords = new(StringComparer.Ordinal)
    {
        "what", "which", "who", "whom", "whose", "where", "when", "how", "why", "do", "does", "did", "doing", "done",
        "is", "are", "was", "were", "be", "been", "being", "am", "has", "have", "had", "the", "a", "an", "of", "to", "in",
        "on", "at", "for", "with", "by", "from", "about", "and", "or", "me", "you", "your", "i", "my", "we", "our", "he",
        "she", "his", "her", "him", "they", "them", "their", "it", "its", "that", "this", "these", "those", "there", "can",
        "could", "would", "will", "should", "may", "might", "please", "tell", "remind", "know", "happen", "like", "now",
        "currently", "nowadays", "today", "days", "still", "usually", "exactly", "kind", "kinds", "type", "types", "sort",
        "sorts", "any", "some", "thing", "things", "item", "items", "anything", "something", "again", "also", "work",
        "job", "living"
    };

    private static readonly Regex Word = new(@"[\p{L}\p{N}]+(?:['’][\p{L}]+)?", RegexOptions.CultureInvariant);

    /// <summary>Lower-cased word stems: a possessive, a plural and a simple verb ending are removed.</summary>
    internal static string Stem(string word)
    {
        var w = word.ToLowerInvariant().Replace('’', '\'');
        if (w.EndsWith("'s", StringComparison.Ordinal)) w = w[..^2];
        if (w.Length > 4 && w.EndsWith("ies", StringComparison.Ordinal)) return w[..^3] + "y";
        if (w.Length > 4 && (w.EndsWith("ches", StringComparison.Ordinal) || w.EndsWith("shes", StringComparison.Ordinal) ||
                             w.EndsWith("sses", StringComparison.Ordinal) || w.EndsWith("xes", StringComparison.Ordinal)))
            return w[..^2];
        if (w.Length > 5 && w.EndsWith("ing", StringComparison.Ordinal)) w = Undouble(w[..^3]);
        else if (w.Length > 4 && w.EndsWith("ed", StringComparison.Ordinal)) w = Undouble(w[..^2]);
        else if (w.Length > 3 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal)) w = w[..^1];
        return w;

        static string Undouble(string s) => s.Length > 3 && s[^1] == s[^2] && s[^1] is not ('l' or 's' or 'z') ? s[..^1] : s;
    }

    /// <summary>The words of a text, as stems.</summary>
    internal static IEnumerable<string> Stems(string text) => Word.Matches(text).Select(m => Stem(m.Value));

    // Two stems name the same word when equal, or when one extends the other by at most two letters ("make" / "mak").
    private static bool Same(string a, string b) => a == b ||
        Math.Min(a.Length, b.Length) >= 4 && Math.Abs(a.Length - b.Length) <= 2 &&
        (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal));

    /// <summary>
    /// The relationship word a question asks through, after the anchor's name: "Dev Marsh's aunt" or "the aunt of Dev
    /// Marsh". Null when the question asks about the anchor itself. <c>Requested</c> is true whenever the question has
    /// the possessive form, even when the following word is missing, so the caller abstains rather than answering about
    /// the anchor.
    /// </summary>
    internal static (bool Requested, string? Word) Hop(string question, IReadOnlyCollection<string> anchorSpellings)
    {
        foreach (var name in anchorSpellings.OrderByDescending(n => n.Length))
        {
            var escaped = Regex.Escape(name);
            var possessive = Regex.Match(question, $@"(?<![\p{{L}}\p{{N}}]){escaped}['’]s\b\s*(?<word>[\p{{L}}]+)?",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (possessive.Success)
                return (true, possessive.Groups["word"].Success ? possessive.Groups["word"].Value : null);
            var of = Regex.Match(question, $@"\bthe\s+(?<word>[\p{{L}}]+)\s+of\s+{escaped}(?![\p{{L}}\p{{N}}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (of.Success) return (true, of.Groups["word"].Value);
        }
        return (false, null);
    }

    /// <summary>
    /// The anchor's own relationship facts whose predicate is the asked relationship word: the anchor is the subject,
    /// so "Dev Marsh | aunt | Kira Holt" answers "Dev Marsh's aunt" and never "Kira Holt's aunt".
    /// </summary>
    internal static IReadOnlyList<Fact> Relations(IReadOnlyList<Fact> facts, IReadOnlyCollection<string> anchorSpellings, string word)
    {
        var asked = Stem(word);
        return facts.Where(f => anchorSpellings.Contains(f.Subject, StringComparer.OrdinalIgnoreCase) &&
            Stems(f.Predicate).ToArray() is [var predicate] && predicate == asked).ToArray();
    }

    /// <summary>
    /// The target's claims that answer the question, best first, at most <paramref name="cap"/>. Content words are the
    /// question's words other than function words and the <paramref name="excluded"/> names and relationship word. With
    /// none left, the question asks only what the person does and every claim qualifies. Otherwise a claim needs at
    /// least one content word in its predicate or value. None qualifies: none is returned.
    /// </summary>
    internal static IReadOnlyList<Fact> Select(string question, IReadOnlyList<Fact> facts,
        IReadOnlyCollection<string> targetSpellings, IEnumerable<string> excluded, int cap)
    {
        if (cap <= 0) return [];
        var skip = excluded.SelectMany(Stems).ToHashSet(StringComparer.Ordinal);
        var content = Word.Matches(question).Select(m => m.Value.ToLowerInvariant())
            .Where(w => !FunctionWords.Contains(w)).Select(Stem)
            .Where(s => s.Length > 1 && !FunctionWords.Contains(s) && !skip.Contains(s))
            .Distinct(StringComparer.Ordinal).ToArray();
        var own = facts.Where(f => targetSpellings.Contains(f.Subject, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (content.Length == 0) return own.Take(cap).ToArray();
        return own.Select((fact, order) => (fact, order,
                score: Stems(fact.Predicate + " " + fact.Object).Distinct(StringComparer.Ordinal).Count(s => content.Any(c => Same(c, s)))))
            .Where(x => x.score > 0).OrderByDescending(x => x.score).ThenBy(x => x.order)
            .Take(cap).Select(x => x.fact).ToArray();
    }
}
