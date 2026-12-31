using System.Text.RegularExpressions;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// Where a person's name stands in a message, and what form of the stored name it is: <c>full_name</c>, <c>given_name</c>,
/// <c>family_name</c>, <c>kept_name</c> or <c>other</c>.
/// </summary>
/// <param name="Said">The exact characters of the message between <paramref name="Start"/> and <paramref name="End"/>; the written name when not located.</param>
/// <param name="SaidCanonical"><paramref name="Said"/> under the name normalisation of the store.</param>
/// <param name="Form">The form code. <c>other</c> whenever nothing was located.</param>
/// <param name="Start">Offset of the first character of <paramref name="Said"/> in the message; null when not located.</param>
/// <param name="End">Offset after the last character of <paramref name="Said"/>; null when not located.</param>
/// <param name="Located">False when no run of the message could be taken for the name: then no proof may rest on the said form.</param>
/// <param name="WrittenDiffers">Whether the said form and the written name differ under the name normalisation.</param>
/// <param name="SpanFallback">True when a quote span was given but the name was not taken from it, so the whole message was read.</param>
internal sealed record SaidForm(string Said, string SaidCanonical, string Form, int? Start, int? End, bool Located, bool WrittenDiffers,
    bool SpanFallback);

/// <summary>
/// The said form of a mention (design 53, section 4.1, S1): where the message says the name the writer wrote, found by code. A lookup:
/// no model call, no word list and no decision. Its one failure is "not located", and then nothing may rest on the said form.
/// </summary>
internal static class SaidFormLocator
{
    /// <summary>A word of a name: a letter, then letters, marks, apostrophes and hyphens.</summary>
    internal static readonly Regex NameWord = new(@"[\p{L}\p{M}][\p{L}\p{M}'’-]*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A run longer than this is a sentence, not a name.
    private const int MaxRunWords = 6;

    /// <summary>
    /// Whether <paramref name="said"/> is a short form or nickname of the name <paramref name="full"/>: each of its words is a
    /// word of the full name or a capitalised word of three letters or more that is not one but starts with the first three
    /// letters of one ("Bea" for "Beatriz Molina", "Bea Molina" too), and at least one is the latter. A first name or a
    /// surname alone is part of the full name, not another name of it; a name that shares no start ("Jonas") is another
    /// person's. Only a gate on what a reference may carry: the writer's judgment and identity's own checks still decide.
    /// </summary>
    internal static bool IsShortFormOf(string said, string full)
    {
        var words = NameWord.Matches(full).Select(m => m.Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var saidWords = NameWord.Matches(said).Select(m => m.Value).ToList();
        if (words.Count == 0 || saidWords.Count == 0) return false;
        var shortened = false;
        foreach (var word in saidWords)
        {
            var lower = word.ToLowerInvariant();
            if (words.Contains(lower)) continue;
            if (lower.Length < 3 || !char.IsUpper(word[0]) ||
                !words.Any(w => w.Length >= 3 && w.StartsWith(lower[..3], StringComparison.Ordinal))) return false;
            shortened = true;
        }
        return shortened;
    }

    /// <summary>
    /// Locates the name as the message said it. Steps, as designed: read the quote span (or the whole message when none is given or it
    /// is not inside the message); take every run of adjacent name words that is the written name, a short form of it, made only of
    /// its words, or one of the kept names; keep the longest, the one nearest the start on a tie; when the span holds none, read the
    /// whole message the same way; else report the written name, not located.
    /// </summary>
    /// <param name="messageText">The message the person was named in.</param>
    /// <param name="quoteStart">Start of the mention's quote in the message, if known.</param>
    /// <param name="quoteEnd">End (exclusive) of the quote, if known.</param>
    /// <param name="writtenName">The writer's name for the person.</param>
    /// <param name="keptNames">Other names the person is known by.</param>
    internal static SaidForm Locate(string messageText, int? quoteStart, int? quoteEnd, string writtenName, IReadOnlyList<string>? keptNames)
    {
        messageText ??= "";
        writtenName ??= "";
        var written = MemoryTripleCanonicalizer.CanonicalValue(writtenName);
        var writtenWords = NameWord.Matches(writtenName).Select(m => MemoryTripleCanonicalizer.CanonicalValue(m.Value)).ToList();
        var kept = (keptNames ?? []).Select(MemoryTripleCanonicalizer.CanonicalValue).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);

        var spanGiven = quoteStart is not null && quoteEnd is not null;
        var spanUsable = spanGiven && quoteStart!.Value >= 0 && quoteEnd!.Value > quoteStart.Value && quoteEnd.Value <= messageText.Length;
        (int Start, int End, bool FromKept)? found = null;
        if (spanUsable) found = Longest(messageText, quoteStart!.Value, quoteEnd!.Value, writtenName, written, writtenWords, kept);
        var fallback = spanGiven && found is null;
        if (found is null) found = Longest(messageText, 0, messageText.Length, writtenName, written, writtenWords, kept);

        if (found is not { } hit)
            return new SaidForm(writtenName, written, "other", null, null, false, false, fallback);

        var said = messageText[hit.Start..hit.End];
        var canonical = MemoryTripleCanonicalizer.CanonicalValue(said);
        var saidWords = NameWord.Matches(said).Count;
        var form = saidWords >= 2 ? "full_name"
            : writtenWords.Count > 0 && canonical == writtenWords[0] ? "given_name"
            : writtenWords.Count > 0 && canonical == writtenWords[^1] ? "family_name"
            : hit.FromKept ? "kept_name"
            : "other";
        return new SaidForm(said, canonical, form, hit.Start, hit.End, true, canonical != written, fallback);
    }

    private static (int Start, int End, bool FromKept)? Longest(string text, int from, int to, string writtenName, string written,
        List<string> writtenWords, HashSet<string> kept)
    {
        var tokens = new List<(int Start, int End)>();
        foreach (Match match in NameWord.Matches(text, from))
        {
            if (match.Index + match.Length > to) break;
            tokens.Add((match.Index, match.Index + match.Length));
        }
        (int Start, int End, bool FromKept)? best = null;
        for (var i = 0; i < tokens.Count; i++)
        {
            for (var n = 1; n <= MaxRunWords && i + n <= tokens.Count; n++)
            {
                // A run is made of words separated by white space only: punctuation ends it.
                if (n > 1 && !IsGap(text, tokens[i + n - 2].End, tokens[i + n - 1].Start)) break;
                var start = tokens[i].Start; var end = tokens[i + n - 1].End;
                var run = text[start..end];
                var canonical = MemoryTripleCanonicalizer.CanonicalValue(run);
                var ofWritten = canonical == written || IsShortFormOf(run, writtenName) || OnlyWordsOf(run, writtenWords);
                var ofKept = kept.Contains(canonical);
                if (!ofWritten && !ofKept) continue;
                if (best is null || end - start > best.Value.End - best.Value.Start)
                    best = (start, end, !ofWritten);
            }
        }
        return best;
    }

    private static bool IsGap(string text, int from, int to)
    {
        if (to <= from) return false;
        for (var i = from; i < to; i++) if (!char.IsWhiteSpace(text[i])) return false;
        return true;
    }

    /// <summary>Every word of the run is a word of the written name: a first name, a surname or the name with a word left out.</summary>
    private static bool OnlyWordsOf(string run, List<string> writtenWords) =>
        writtenWords.Count > 0 && NameWord.Matches(run).All(word => writtenWords.Contains(MemoryTripleCanonicalizer.CanonicalValue(word.Value)));
}
