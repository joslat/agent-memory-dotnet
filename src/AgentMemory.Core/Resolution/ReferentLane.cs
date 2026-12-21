using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// REFERENT-LANE (<see cref="Abstractions.Options.RecallOptions.FactSelectionReferentLane"/>): which of the owner's facts are
/// about the owner, what the anchor call is asked and shown, how its reply is read, which names the one it picks is known by,
/// whether the question already says one of them, and what the fact selection reader is told about them. Pure; the reads and
/// the call are the assembler's (<c>MemoryContextAssembler.ReferentLane.cs</c>).
/// </summary>
/// <remarks>
/// Built from the pilot that passed its registered bars (strategy iteration 415, <c>lane_pilot.py</c> with the helpers of
/// <c>ask_anchor_pilot.py</c>): the same owner lines, the same anchor instructions, the same names, the same gate and the
/// same "about". Words are compared folded (lower case, without accents, every run of other characters one space).
/// </remarks>
internal static class ReferentLane
{
    /// <summary>How the store-aware writer names the owner before the owner has given a name.</summary>
    internal const string OwnerWord = "user";

    /// <summary>The anchor reply's output cap.</summary>
    internal const int AnchorOutputTokens = 800;

    /// <summary>At most this many characters of the question's words are repeated to the reader.</summary>
    internal const int MaxSaid = 80;

    /// <summary>The anchor call's instructions, as the pilot sent them.</summary>
    internal const string AnchorInstructions =
        "You find whom ONE question refers to. You get a question the user asks their assistant and numbered lines: "
        + "facts the user stated about people and things in their life. For each person or thing the question refers to, "
        + "by name or by their relation to the user, give the numbers of the lines that say who it is: \"is\" when the "
        + "lines settle it, \"maybe\" when two or more could be meant. Refer to nobody the question does not mean. "
        + "Pick only; write no names. Answer with JSON only: {\"refs\": [{\"said\": \"<the question's words>\", \"is\": [n], \"maybe\": [n]}]}";

    /// <summary>
    /// RELATION-ANCHOR (<see cref="Abstractions.Options.RecallOptions.FactSelectionRelationAnchor"/>): the relation anchor call's
    /// instructions, as the pilot sent them (<c>ANCHOR_SYS2</c>): <see cref="AnchorInstructions"/> with one sentence before
    /// "Refer to nobody the question does not mean.".
    /// </summary>
    internal const string RelationAnchorInstructions =
        "You find whom ONE question refers to. You get a question the user asks their assistant and numbered lines: "
        + "facts the user stated about people and things in their life. For each person or thing the question refers to, "
        + "by name or by their relation to the user, give the numbers of the lines that say who it is: \"is\" when the "
        + "lines settle it, \"maybe\" when two or more could be meant. When the question reaches someone through another "
        + "person, give the lines of every step. Refer to nobody the question does not mean. "
        + "Pick only; write no names. Answer with JSON only: {\"refs\": [{\"said\": \"<the question's words>\", \"is\": [n], \"maybe\": [n]}]}";

    /// <summary>What the fact selection reader is told about the data's "about", as the pilot told it.</summary>
    internal const string About =
        "The data may hold \"about\": whom the question's words refer to, as the user's own facts settle it. Use it to "
        + "recognise lines about that one, and leave out lines about anyone else of the same name.";

    private const string AnswerLine = "Answer with JSON only";

    /// <summary>A word of a fact's end, as the pilot split them (letters, digits, apostrophes and hyphens).</summary>
    internal static readonly Regex Token = new(@"[\w'\u2019-]+", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex NonWord = new(@"[^\p{L}\p{M}\p{Nd}_]+", RegexOptions.CultureInvariant);

    /// <summary>The reader's instructions with <see cref="About"/> right before its answer line.</summary>
    internal static string WithAbout(string instructions)
    {
        var at = instructions.IndexOf(AnswerLine, StringComparison.Ordinal);
        return at < 0 ? instructions : instructions[..at] + About + " " + instructions[at..];
    }

    /// <summary>Lower case, without accents, every run of white space one space, trimmed.</summary>
    internal static string Fold(string? text) => Spaces.Replace(NamesakeLineJudge.Fold(text ?? string.Empty), " ").Trim();

    /// <summary>Folded, every run of non-word characters one space: how names and forms are compared.</summary>
    internal static string Words(string? text) => NamesakeLineJudge.Norm(text ?? string.Empty);

    /// <summary>Whether <paramref name="text"/> holds one of <paramref name="forms"/> as whole words.</summary>
    internal static bool HoldsForm(string? text, IReadOnlyCollection<string> forms)
    {
        var words = " " + Words(text) + " ";
        return forms.Any(form => words.Contains(" " + form + " ", StringComparison.Ordinal));
    }

    /// <summary>
    /// The words that mean the owner, folded: <see cref="OwnerWord"/> and, when the owner gave one, the name with each of its
    /// words. An end of a fact is the owner when it is one of them or starts with one's possessive ("user's sister").
    /// </summary>
    internal sealed class Owner
    {
        private readonly string[] _possessives;

        internal Owner(string? name = null)
        {
            var forms = new HashSet<string>(StringComparer.Ordinal) { OwnerWord };
            var folded = Fold(name);
            if (folded.Length > 0)
            {
                forms.Add(folded);
                forms.UnionWith(folded.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }
            Forms = forms;
            _possessives = [.. forms.SelectMany(form => new[] { form + "'", form + "\u2019" })];
        }

        /// <summary>The folded words that mean the owner.</summary>
        internal IReadOnlySet<string> Forms { get; }

        /// <summary>Whether this end of a fact is the owner.</summary>
        internal bool Is(string? end)
        {
            var folded = Fold(end);
            return Forms.Contains(folded) || _possessives.Any(p => folded.StartsWith(p, StringComparison.Ordinal));
        }

        /// <summary>Whether the fact is about the owner: its subject or its object is the owner.</summary>
        internal bool Holds(Fact fact) => Is(fact.Subject) || Is(fact.Object);
    }

    /// <summary>A name a referent is known by, folded (<see cref="Form"/>), and as it was written.</summary>
    internal readonly record struct Name(string Form, string Written);

    /// <summary>One thing the question refers to: its words and the numbers of the owner lines the anchor picked for it.</summary>
    internal sealed record Ref(string Said, IReadOnlyList<int> Lines);

    /// <summary>What the reader is told about one referent: the question's words and the longest name of each picked line.</summary>
    internal sealed record Referent(string Said, IReadOnlyList<string> Is);

    /// <summary>
    /// The names on the referent's end of one owner line: the object when the subject is the owner, the subject when the
    /// object is, else both. Each end's capitalised words that are not the owner's make its name.
    /// </summary>
    internal static IReadOnlyList<Name> Names(Fact line, Owner owner)
    {
        string[] ends = owner.Is(line.Subject) ? [line.Object] : owner.Is(line.Object) ? [line.Subject] : [line.Subject, line.Object];
        var names = new List<Name>();
        foreach (var end in ends)
        {
            var caps = Token.Matches(end ?? string.Empty).Select(m => m.Value)
                .Where(token => char.IsUpper(token[0]) && !owner.Forms.Contains(Fold(token))).ToArray();
            if (caps.Length == 0) continue;
            var written = string.Join(' ', caps);
            var form = Words(written);
            if (form.Length > 0) names.Add(new Name(form, written));
        }
        return names;
    }

    /// <summary>
    /// The forms a referent is known by: each name, its first word when that has at least three letters, and the names and
    /// aliases of the stored entities with that name (<paramref name="spellings"/>, by folded name); never an owner form.
    /// </summary>
    internal static IReadOnlyList<Name> Forms(IReadOnlyList<Name> names, Owner owner, IReadOnlyDictionary<string, IReadOnlyList<string>> spellings)
    {
        var forms = new List<Name>();
        foreach (var name in names)
        {
            forms.Add(name);
            var first = name.Form.Split(' ')[0];
            if (first.Length >= 3)
                forms.Add(new Name(first, NonWord.Split(name.Written).FirstOrDefault(w => w.Length > 0) ?? first));
            if (spellings.TryGetValue(name.Form, out var known))
                forms.AddRange(known.Select(spelling => new Name(Words(spelling), spelling)));
        }
        return [.. forms.Where(f => f.Form.Length > 0 && !owner.Forms.Contains(f.Form)).Distinct()];
    }

    /// <summary>The longest of a line's forms (ties: the first in ordinal order), or null when it has none.</summary>
    internal static string? Longest(IEnumerable<Name> forms) =>
        forms.Select(f => f.Form).Distinct(StringComparer.Ordinal)
            .OrderByDescending(f => f.Length).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault();

    /// <summary>
    /// The anchor's references, each with the numbers of the shown lines it gives ("is", then "maybe"), in range; none when
    /// the reply holds no JSON object.
    /// </summary>
    internal static IReadOnlyList<Ref> ReadRefs(string? reply, int count)
    {
        if (string.IsNullOrWhiteSpace(reply)) return [];
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return [];
        try
        {
            using var doc = JsonDocument.Parse(reply[start..(end + 1)]);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("refs", out var refs) || refs.ValueKind != JsonValueKind.Array) return [];
            var read = new List<Ref>();
            foreach (var item in refs.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var said = !item.TryGetProperty("said", out var s) || s.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    ? string.Empty
                    : s.ValueKind == JsonValueKind.String ? s.GetString() ?? string.Empty : s.GetRawText();
                read.Add(new Ref(said.Length <= MaxSaid ? said : said[..(char.IsHighSurrogate(said[MaxSaid - 1]) ? MaxSaid - 1 : MaxSaid)],
                    [.. Numbers(item, "is", count), .. Numbers(item, "maybe", count)]));
            }
            return read;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IEnumerable<int> Numbers(JsonElement item, string name, int count)
    {
        if (!item.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array) yield break;
        foreach (var n in array.EnumerateArray())
            if (n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var v) && v >= 1 && v <= count) yield return v;
    }

    /// <summary>The spellings the store is searched by: each form and how it was written, lower case, each once.</summary>
    internal static IReadOnlyList<string> SearchNames(IEnumerable<Name> forms) =>
        [.. forms.SelectMany(f => new[] { f.Form, f.Written.Trim().ToLower(CultureInfo.InvariantCulture) })
            .Where(n => n.Length > 0).Distinct(StringComparer.Ordinal)];
}
