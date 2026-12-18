using System.Text.RegularExpressions;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// A veto for closing a stored claim: whether the statement about a person is hedged. It can only keep a claim open; the
/// writer's operation and the update judge decide that a correction was stated. Words that state a correction ("not",
/// "wrong", "mistake") are the correction itself and are never read as doubt.
/// </summary>
internal static class ClaimModality
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Regex Hedge = new(
        @"\b(?:maybe|perhaps|possibly|probably|apparently|supposedly|allegedly|reportedly|presumably|rumou?red|" +
        @"might|could|if|unless|whether|suppose|supposing|assuming|wonder|unsure|uncertain|" +
        @"not (?:entirely |quite |completely |totally )?(?:sure|certain|confident)|" +
        @"(?:can['’]?t|cannot|don['’]?t|do not) (?:remember|recall))\b", Options | RegexOptions.IgnoreCase);

    // Doubt about who is meant, as opposed to doubt about what they did.
    private static readonly Regex IdentityCue = new(
        @"\b(?:(?:someone|somebody) else|(?:another|other|different|second) (?:person|one|man|woman)|namesake|" +
        @"(?:not|n['’]t)(?: \w+){0,4} (?:the|that) same|or (?:was|is) it|" +
        @"mixed (?:them|him|her|the two|those two) up|misidentified|mistook|confus(?:ed|ing) (?:them|him|her|the two))\b",
        Options | RegexOptions.IgnoreCase);

    // Lower case only: "May" is also a month.
    private static readonly Regex May = new(@"\bmay\b", Options);

    /// <summary>
    /// True when a sentence that names <paramref name="name"/>, or the sentence just before it, is hedged. Without the
    /// name the whole text is read.
    /// </summary>
    internal static bool Hedged(string text, string name) => Reads(text, name, IsHedged);

    /// <summary>
    /// True when a sentence that names <paramref name="name"/>, or the sentence just before it, doubts which person is
    /// meant: someone else, not the same one, mixed up. Correction words alone ("not", "wrong") are not identity doubt.
    /// </summary>
    internal static bool DoubtsIdentity(string text, string name) => Reads(text, name, IdentityCue.IsMatch);

    private static bool Reads(string text, string name, Func<string, bool> cue)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var sentences = Sentences(text);
        var named = Enumerable.Range(0, sentences.Count)
            .Where(i => sentences[i].Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0) return sentences.Any(cue);
        return named.Any(i => cue(sentences[i]) || i > 0 && cue(sentences[i - 1]));
    }

    private static bool IsHedged(string sentence) => Hedge.IsMatch(sentence) || May.IsMatch(sentence);

    private static List<string> Sentences(string text)
    {
        var parts = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('.' or '!' or '?') || i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])) continue;
            parts.Add(text[start..(i + 1)]);
            start = i + 1;
        }
        if (start < text.Length) parts.Add(text[start..]);
        return parts;
    }
}
