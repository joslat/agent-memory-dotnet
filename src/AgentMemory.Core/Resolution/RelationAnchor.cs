using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// RELATION-ANCHOR (<see cref="Abstractions.Options.RecallOptions.FactSelectionRelationAnchor"/>): which of the owner's facts are
/// relation lines, the names the ends of a picked line hold, how many people hold a name, whether a stored entity is the one an
/// end names, and how the reader's "about" is merged. Pure; the reads and the call are the assembler's
/// (<c>MemoryContextAssembler.RelationAnchor.cs</c>).
/// </summary>
/// <remarks>
/// Built from the pilot that passed its registered bars (architecture review 4, <c>rp_pilot.py</c>: <c>rel_lines</c>,
/// <c>strict_evidence</c> and the ASK-SELECT 2 arm a). Words are compared as <see cref="ReferentLane"/> compares them.
/// </remarks>
internal static class RelationAnchor
{
    /// <summary>The rows each relation and evidence read asks for: the store's bound.</summary>
    internal const int ReadLimit = 1000;

    /// <summary>The most facts one picked line adds, the closest to the question first.</summary>
    internal const int MaxEvidencePerLine = 10;

    /// <summary>The most facts the relation anchor adds in all.</summary>
    internal const int MaxEvidence = 30;

    /// <summary>The most facts bound to one person read (the store's bound for a person's details).</summary>
    internal const int MaxBoundFacts = 64;

    /// <summary>The capitalised words of one end of a fact that are not the owner's, of three characters or more.</summary>
    internal static IReadOnlyList<string> Caps(string? end, ReferentLane.Owner owner) =>
        [.. ReferentLane.Token.Matches(end ?? string.Empty).Select(m => m.Value)
            .Where(token => token.Length > 2 && char.IsUpper(token[0]) && !owner.Forms.Contains(ReferentLane.Fold(token)))];

    /// <summary>
    /// Whether a fact is a relation line: the owner at one end and a name (<see cref="Caps"/>) at the other, or a name at both
    /// ends and the owner at neither.
    /// </summary>
    internal static bool IsRelation(Fact fact, ReferentLane.Owner owner)
    {
        bool subject = owner.Is(fact.Subject), @object = owner.Is(fact.Object);
        return (subject && Caps(fact.Object, owner).Count > 0)
            || (@object && Caps(fact.Subject, owner).Count > 0)
            || (!subject && !@object && Caps(fact.Subject, owner).Count > 0 && Caps(fact.Object, owner).Count > 0);
    }

    /// <summary>
    /// The names on a picked line's referent end, as its strict facts are found by: the object when the subject is the owner,
    /// the subject when the object is, else both; each end's <see cref="Caps"/>, joined, make its name.
    /// </summary>
    internal static IReadOnlyList<ReferentLane.Name> EndNames(Fact line, ReferentLane.Owner owner)
    {
        string[] ends = owner.Is(line.Subject) ? [line.Object] : owner.Is(line.Object) ? [line.Subject] : [line.Subject, line.Object];
        var names = new List<ReferentLane.Name>();
        foreach (var end in ends)
        {
            var caps = Caps(end, owner);
            if (caps.Count == 0) continue;
            var written = string.Join(' ', caps);
            var form = ReferentLane.Words(written);
            if (form.Length > 0) names.Add(new ReferentLane.Name(form, written));
        }
        return names;
    }

    /// <summary>
    /// How many of these people hold each form: a person holds each of its names, folded, and each word of them of three
    /// letters or more.
    /// </summary>
    internal static IReadOnlyDictionary<string, int> Holders(IEnumerable<IReadOnlyList<string>> people)
    {
        var holders = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var surfaces in people)
        {
            var forms = new HashSet<string>(StringComparer.Ordinal);
            foreach (var surface in surfaces)
            {
                var words = ReferentLane.Words(surface);
                if (words.Length == 0) continue;
                forms.Add(words);
                forms.UnionWith(words.Split(' ').Where(w => w.Length >= 3));
            }
            foreach (var form in forms) holders[form] = holders.GetValueOrDefault(form) + 1;
        }
        return holders;
    }

    /// <summary>
    /// The forms at most one person holds (<paramref name="holders"/>); none when who holds them is not known, so no name is
    /// taken for one person's alone.
    /// </summary>
    internal static IReadOnlySet<string> Unique(IEnumerable<string> forms, IReadOnlyDictionary<string, int>? holders) =>
        holders is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : forms.Where(form => holders.GetValueOrDefault(form) <= 1).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Whether an entity known by <paramref name="surface"/> is the one an end named <paramref name="name"/> (folded) means: the
    /// folded surface holds the name or the name holds it, as the pilot matched a binding's surface.
    /// </summary>
    internal static bool Means(string? surface, string name)
    {
        var words = ReferentLane.Words(surface);
        return words.Length > 0 && name.Length > 0
            && (name.Contains(words, StringComparison.Ordinal) || words.Contains(name, StringComparison.Ordinal));
    }

    /// <summary>
    /// What the reader is told: the referents of <paramref name="first"/>, then those of <paramref name="second"/> that
    /// <paramref name="first"/> does not hold (the same words and the same names).
    /// </summary>
    internal static IReadOnlyList<ReferentLane.Referent> Merge(IReadOnlyList<ReferentLane.Referent> first,
        IReadOnlyList<ReferentLane.Referent>? second) =>
        [.. first, .. (second ?? []).Where(referent => !first.Any(held => Same(held, referent)))];

    private static bool Same(ReferentLane.Referent a, ReferentLane.Referent b) =>
        string.Equals(a.Said, b.Said, StringComparison.Ordinal) && a.Is.SequenceEqual(b.Is, StringComparer.Ordinal);
}
