using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;

namespace AgentMemory.Scenarios.PublicGold;

/// <summary>
/// F07 USER-ROUTE, the assisted workload (<c>--assist-answers</c>; F06 section 2, step 2): an open identity question answered from the
/// Identity Kinds answer key, by code, as a user who knows who is who would answer it. The question's real thing is the thing of the key
/// mention in the question's message whose words are the said form (the same canonical form, else the same first word).
/// <see cref="Verdict.Same"/> names a candidate who is that thing, as a user shown the stored person would judge: most of the
/// candidate's own bound facts (each placed by the binding's words in its statement) are about that thing, so a person split over two
/// stored identities is still that person. With no such candidate, <see cref="Verdict.SomeoneElse"/>. A question
/// the key cannot place is <see cref="Verdict.NotMapped"/>. Reads texts only to find statements; it returns codes and ids, never text.
/// </summary>
internal static class AssistedAnswers
{
    internal enum Verdict { Same, SomeoneElse, NotMapped }

    /// <summary>What the key says about one question: the verdict, and the candidate for <see cref="Verdict.Same"/>.</summary>
    internal sealed record Choice(Verdict Verdict, string? EntityId);

    /// <summary>One fact bound to a stored person: the decision that bound it, the words the binding saw, the texts of its messages.</summary>
    internal sealed record BoundFact(string FactId, string EntityId, string DecisionId, string Surface, IReadOnlyList<string> SourceTexts);

    /// <summary>The counts a run reports: nothing else is printed.</summary>
    internal sealed record Counts(int Questions, int Same, int SomeoneElse, int NotMapped, int Refused, int LeftOpen);

    /// <summary>Statement numbers (1-based, over the whole conversation) by their text.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<int>> Statements(Scenario scenario)
    {
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var number = 0;
        foreach (var turn in scenario.Turns())
        {
            number++;
            (index.TryGetValue(turn.Text, out var at) ? at : index[turn.Text] = []).Add(number);
        }
        return index.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<int>)pair.Value, StringComparer.Ordinal);
    }

    private static string FirstWord(string canonical) => canonical.Split(' ', 2)[0];

    /// <summary>
    /// The key thing said as <paramref name="said"/> in the message with text <paramref name="text"/>: among the key's mentions in that
    /// statement, the one thing whose words have the said form's canonical form; failing that, the one thing whose words start with the
    /// same word. Null when the text is no statement, or no thing or more than one fits.
    /// </summary>
    internal static string? ThingOf(IdentityKindsGold key, IReadOnlyDictionary<string, IReadOnlyList<int>> statements, string text, string said)
    {
        if (!statements.TryGetValue(text, out var numbers)) return null;
        var form = MemoryTripleCanonicalizer.CanonicalValue(said);
        if (form.Length == 0) return null;
        var mentions = key.Mentions.Where(m => numbers.Contains(m.Statement)).ToList();
        var exact = mentions.Where(m => MemoryTripleCanonicalizer.CanonicalValue(m.As) == form).Select(m => m.Thing).Distinct(StringComparer.Ordinal).ToList();
        if (exact.Count > 0) return exact.Count == 1 ? exact[0] : null;
        var first = FirstWord(form);
        var word = mentions.Where(m => FirstWord(MemoryTripleCanonicalizer.CanonicalValue(m.As)) == first).Select(m => m.Thing)
            .Distinct(StringComparer.Ordinal).ToList();
        return word.Count == 1 ? word[0] : null;
    }

    /// <summary>
    /// The key's answer to <paramref name="question"/>. <paramref name="messageTexts"/> gives each stored message's text by id;
    /// <paramref name="bound"/> is every fact the store binds to a person now. The question's own decisions' bindings are not counted.
    /// </summary>
    internal static Choice Choose(IdentityKindsGold key, IReadOnlyDictionary<string, IReadOnlyList<int>> statements, IdentityQuestion question,
        IReadOnlyDictionary<string, string> messageTexts, IReadOnlyList<BoundFact> bound)
    {
        var things = question.SourceMessageIds.Select(id => messageTexts.TryGetValue(id, out var text) ? ThingOf(key, statements, text, question.SaidForm) : null)
            .ToList();
        if (things.Count == 0 || things.Any(thing => thing is null) || things.Distinct(StringComparer.Ordinal).Count() != 1)
            return new(Verdict.NotMapped, null);
        var thing = things[0]!;
        var own = question.DecisionIds.ToHashSet(StringComparer.Ordinal);
        // Who each candidate is, as a user shown that stored person would judge: the key thing most of its own bound facts are about
        // (each fact placed by the binding's own words in one of the fact's statements; the question's own decisions do not count).
        // A person split over two stored identities is still that person, so a split does not mint a third; a stored person who is
        // mostly another thing is not the one asked about.
        var placed = bound.Where(b => !own.Contains(b.DecisionId))
            .Select(b => (b.FactId, b.EntityId, Thing: b.SourceTexts.Select(text => ThingOf(key, statements, text, b.Surface)).FirstOrDefault(found => found is not null)))
            .Where(b => b.Thing is not null).Distinct().ToList();
        var same = question.Candidates
            .Select(c => (c.EntityId, Things: placed.Where(b => b.EntityId == c.EntityId).GroupBy(b => b.Thing!, StringComparer.Ordinal)
                .Select(g => (Thing: g.Key, Count: g.Select(b => b.FactId).Distinct(StringComparer.Ordinal).Count())).ToList()))
            .Where(c => c.Things.Count > 0)
            .Select(c => (c.EntityId, Top: c.Things.Max(t => t.Count), Mine: c.Things.FirstOrDefault(t => t.Thing == thing).Count,
                Tied: c.Things.Count(t => t.Count == c.Things.Max(x => x.Count))))
            .Where(c => c.Mine > 0 && c.Mine == c.Top && c.Tied == 1)
            .OrderByDescending(c => c.Mine).ThenBy(c => c.EntityId, StringComparer.Ordinal).ToList();
        return same.Count > 0 ? new(Verdict.Same, same[0].EntityId) : new(Verdict.SomeoneElse, null);
    }
}
