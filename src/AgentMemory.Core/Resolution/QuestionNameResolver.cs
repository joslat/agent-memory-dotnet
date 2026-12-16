using System.Globalization;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// R9-QUESTION-RESOLVE (<see cref="Abstractions.Options.RecallOptions.ResolveContestedNames"/>): which one of the people
/// holding a contested name the question means, with the evidence the write side uses, or nobody. Pure. A pick needs
/// exactly one fit, so the order the holders come in never decides who is chosen; when the evidence does not single out
/// one confirmed person the name stays unresolved (no guess).
/// </summary>
/// <remarks>
/// Two legs, by precedence: the title ("Auntie Ana" is the one holder also called "Aunt Ana"), and the relation the
/// question gives ("my sister Ana", "Ana, my sister", and the title's own relation) against what each holder is known as.
/// Holders an open decision has not told apart are one group: a group fits when a member is known as something the
/// question's relation fits, and the pick is the one confirmed member of the one fitting group. Design:
/// strategy 12-round9/03-question-resolve-design.md (the recent-turns leg is not built).
/// </remarks>
internal static class QuestionNameResolver
{
    /// <summary>More holders than this: unresolved, with no read.</summary>
    internal const int MaxHolders = 4;

    internal const string ByAlias = "question_resolved_by_alias";
    internal const string ByRelation = "question_resolved_by_relation";
    internal const string NoEvidence = "question_unresolved_no_evidence";
    internal const string Ambiguous = "question_unresolved_ambiguous";
    internal const string Conflict = "question_unresolved_conflict";
    internal const string Unconfirmed = "question_unresolved_unconfirmed";
    internal const string TooMany = "question_unresolved_too_many";
    internal const string Skipped = "question_resolve_skipped";

    /// <summary>One holder of a contested name: the entity, whether facts are bound to it through a decided identity, what
    /// it is known as (the write side's reading), and the other holders an open decision pairs it with.</summary>
    internal sealed record Holder(Entity Entity, bool Confirmed, IReadOnlySet<string> Known, IReadOnlyList<string> PairedWith);

    /// <summary>The outcome for one name: its code, the chosen holder (null: unresolved), the confirmed holders the
    /// question's relation rules out, and the relations the question gives.</summary>
    internal sealed record Resolution(string Name, string Code, string? Chosen, IReadOnlyList<string> Different, IReadOnlySet<string> Asked);

    // Title words folded alike on both sides ("Auntie Ana" and "Aunt Ana"); a title that is also a religious or other
    // address ("Father Tomás", "Sister Ana") gives no relation.
    private static readonly Dictionary<string, string> TitleFold = new(StringComparer.Ordinal)
    {
        ["auntie"] = "aunt", ["aunt"] = "aunt", ["tia"] = "aunt", ["uncle"] = "uncle", ["tio"] = "uncle",
        ["grandma"] = "grandma", ["granny"] = "grandma", ["nana"] = "grandma", ["abuela"] = "grandma",
        ["grandpa"] = "grandpa", ["abuelo"] = "grandpa", ["cousin"] = "cousin", ["coach"] = "coach", ["pastor"] = "pastor",
        ["father"] = "father", ["mother"] = "mother", ["sister"] = "sister", ["brother"] = "brother",
    };

    private static readonly Dictionary<string, string> TitleRelation = new(StringComparer.Ordinal)
    {
        ["aunt"] = "aunt", ["uncle"] = "uncle", ["grandma"] = "grandmother", ["grandpa"] = "grandfather", ["cousin"] = "cousin",
        ["coach"] = "coach",
    };

    internal static Resolution Resolve(string question, PersonMentions.ContestedName name, IReadOnlyDictionary<string, Holder> holders)
    {
        var none = (IReadOnlySet<string>)new HashSet<string>(StringComparer.Ordinal);
        if (name.HolderIds.Count > MaxHolders) return new(name.Name, TooMany, null, [], none);
        // The name page and holder details are separate reads. A missing rival is not proof of uniqueness.
        if (name.HolderIds.Any(id => !holders.ContainsKey(id))) return new(name.Name, Skipped, null, [], none);
        var present = name.HolderIds.Select(id => (Id: id, Holder: holders[id])).ToList();
        if (present.Count == 0) return new(name.Name, NoEvidence, null, [], none);

        var title = name.Title is { } t && TitleFold.TryGetValue(t, out var folded) ? folded : null;
        var asked = new HashSet<string>(IdentityRelationCue.InTurn(question,
            present.Select(h => h.Holder.Entity.Name).Append(name.Name)), StringComparer.Ordinal);
        if (title is not null && TitleRelation.TryGetValue(title, out var relation)) asked.Add(relation);

        // The title leg: "title name" is a spelling of exactly one holder.
        string? byAlias = null;
        if (title is not null)
        {
            var want = title + " " + name.Name;
            var matches = present.Where(h => Spellings(h.Holder.Entity).Any(s => FoldTitle(s) == want)).Select(h => h.Id).ToList();
            if (matches.Count == 1) byAlias = matches[0];
        }

        // The relation leg: holders an open decision pairs are one group; one group must fit.
        var groups = Groups(present.Select(h => h.Id).ToList(), holders);
        string? byRelation = null;
        string? relationCode = null;
        if (asked.Count > 0)
        {
            var fitting = groups.Where(group => group.Any(id => holders[id].Known.Count > 0 && IdentityRelationCue.Fits(asked, holders[id].Known))).ToList();
            if (fitting.Count == 0) relationCode = NoEvidence;
            else if (fitting.Count > 1) relationCode = Ambiguous;
            else
            {
                var confirmed = fitting[0].Where(id => holders[id].Confirmed).ToList();
                if (confirmed.Count == 1) byRelation = confirmed[0];
                else relationCode = confirmed.Count == 0 ? Unconfirmed : Ambiguous;
            }
        }

        string code;
        string? chosen = null;
        if (byAlias is not null)
        {
            if ((byRelation is not null && byRelation != byAlias)
                || IdentityRelationCue.Disagree(asked, holders[byAlias].Known)) code = Conflict;
            else if (!holders[byAlias].Confirmed) code = Unconfirmed;
            else (code, chosen) = (ByAlias, byAlias);
        }
        else if (byRelation is not null) (code, chosen) = (ByRelation, byRelation);
        else code = relationCode ?? NoEvidence;

        IReadOnlyList<string> different = [];
        if (chosen is not null && asked.Count > 0)
        {
            var group = groups.First(g => g.Contains(chosen));
            different = [.. present.Where(h => !group.Contains(h.Id) && h.Holder.Confirmed && h.Holder.Known.Count > 0
                    && IdentityRelationCue.Disagree(asked, h.Holder.Known))
                .OrderBy(h => h.Holder.Entity.Name, StringComparer.Ordinal).ThenBy(h => h.Holder.Entity.Description ?? "", StringComparer.Ordinal)
                .Select(h => h.Id)];
        }
        return new(name.Name, code, chosen, different, asked);
    }

    /// <summary>The holders in groups: two holders an open decision pairs (either way round) are one group.</summary>
    private static List<HashSet<string>> Groups(IReadOnlyList<string> ids, IReadOnlyDictionary<string, Holder> holders)
    {
        var groups = ids.Select(id => new HashSet<string>(StringComparer.Ordinal) { id }).ToList();
        foreach (var id in ids)
            foreach (var other in holders[id].PairedWith.Where(ids.Contains))
            {
                var a = groups.First(g => g.Contains(id));
                var b = groups.First(g => g.Contains(other));
                if (ReferenceEquals(a, b)) continue;
                a.UnionWith(b);
                groups.Remove(b);
            }
        return groups;
    }

    private static IEnumerable<string> Spellings(Entity entity) => entity.Aliases.Prepend(entity.Name).Where(s => !string.IsNullOrWhiteSpace(s));

    /// <summary>Lower case, accents removed, words joined by one space, a leading title folded ("Auntie Ana" is "aunt ana").</summary>
    private static string FoldTitle(string spelling)
    {
        var decomposed = spelling.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        var words = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && TitleFold.TryGetValue(words[0], out var title)) words[0] = title;
        return string.Join(' ', words);
    }
}
