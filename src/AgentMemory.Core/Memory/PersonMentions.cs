using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentMemory.Core.Memory;

/// <summary>
/// ILC-33: which confirmed people a question names. A name matches as whole words, case and accents aside. A name two
/// people share names neither of them, so recall never guesses between homonyms; a name only one of them has (an alias)
/// still names that one. An unconfirmed person (an open proposal) is never named, but its name still makes a namesake
/// ambiguous. One-letter names and pronouns name nobody.
/// </summary>
internal static class PersonMentions
{
    /// <summary>
    /// People read per question. An owner with this many people or more names nobody (a namesake may lie past the bound),
    /// so the reads stop there (REV4-1); an index reaches the people and each keeps its bound names (REV2-2b).
    /// </summary>
    internal const int MaxPeopleRead = 1000;

    /// <summary>People expanded per question.</summary>
    internal const int MaxNamed = 3;

    private const int MaxQuestionWords = 512;
    private const int MaxNameWords = 6;

    private static readonly HashSet<string> Pronouns = new(StringComparer.Ordinal)
    {
        "i", "me", "my", "mine", "you", "your", "we", "us", "our", "he", "him", "his", "she", "her", "hers", "they", "them",
        "their", "it", "user", "assistant",
    };

    internal sealed record Person(string Id, IReadOnlyList<string> Surfaces, bool Confirmed = true);

    /// <summary>
    /// REV1-L11: single-word names that are also everyday words. One counts only written as a name: capitalised and not
    /// the first word of a sentence ("I met Will", not "Will it rain?").
    /// </summary>
    private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
    {
        "will", "may", "june", "april", "august", "mark", "bill", "art", "grace", "hope", "joy", "faith", "rose", "lily", "ray",
        "sky", "summer", "dawn", "eve", "holly", "ivy", "jack", "frank", "rich", "guy", "don", "sue", "pat", "rob", "sunny",
        "page", "chase", "chance", "cliff", "dean", "drew", "hunter", "iris", "jade", "king", "lane", "miles", "penny", "pearl",
        "ruby", "sandy", "storm", "wade", "brook", "crystal", "earl", "glen", "hazel", "heather", "honey", "autumn", "winter",
        "river", "rain", "star", "violet", "amber", "basil", "forest", "major", "price", "young", "white", "black", "brown",
        "green", "paz", "luz", "sol", "rosa", "mar", "clara", "blanca", "cruz", "pilar", "rocio", "alba", "angel", "flor",
        "rey", "leon", "lucero", "estrella", "paloma", "fe", "esperanza", "consuelo", "amparo", "soledad", "dolores",
    };

    /// <summary>
    /// REV3-2: the spellings of <paramref name="personId"/> that no other of these people has, by the same whole-word key
    /// <see cref="Named"/> uses. A spelling two people share is neither's in the hand-over to current values.
    /// </summary>
    internal static IReadOnlyList<string> OwnSpellings(IReadOnlyList<Person> people, string personId)
    {
        var holders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var person in people)
            foreach (var surface in person.Surfaces)
                if (Key(surface) is { } key)
                {
                    if (!holders.TryGetValue(key, out var ids)) holders[key] = ids = new HashSet<string>(StringComparer.Ordinal);
                    ids.Add(person.Id);
                }
        return [.. people.Where(person => person.Id == personId).SelectMany(person => person.Surfaces)
            .Where(surface => Key(surface) is { } key && holders[key].Count == 1)];
    }

    /// <summary>
    /// CP3-2: words a question or request opens with, which stand before a name without being part of it ("Did García
    /// call?"). Any other capitalised word right before a known name may be a longer name's first part, so the name is
    /// then nobody's: a missed expansion, never the wrong person. Accents are folded, as in the question's words.
    /// </summary>
    private static readonly HashSet<string> Openers = new(StringComparer.Ordinal)
    {
        "what", "when", "where", "who", "whom", "whose", "which", "why", "how", "did", "do", "does", "is", "are", "was", "were",
        "am", "can", "could", "will", "would", "should", "shall", "may", "might", "must", "has", "have", "had", "tell", "show",
        "remind", "ask", "give", "find", "list", "please", "and", "but", "or", "so", "then", "also", "if", "the", "a", "an",
        "my", "our", "your", "his", "her", "their", "its", "this", "that", "these", "those", "we", "you", "he", "she", "they",
        "it", "let", "about", "for", "with", "to", "from", "at", "on", "in", "since", "after", "before", "hey", "hi", "hello",
        "ok", "okay", "yes", "no", "not", "dear",
        // Requests open with a verb: "Ping AK", "Call Ana", "Email García".
        "ping", "call", "email", "mail", "text", "message", "phone", "contact", "meet", "invite", "thank", "thanks", "help",
        "update", "notify", "send", "schedule", "book", "follow", "write", "check", "cc", "forward", "reply", "answer",
        "llama", "llamale", "escribe", "escribele", "avisa", "avisale", "manda", "mandale", "recuerda", "invita", "contesta",
        "responde", "saluda", "pide", "pidele", "consulta", "habla",
        "que", "cuando", "donde", "quien", "quienes", "como", "cual", "cuales", "por", "para", "el", "la", "los", "las", "un",
        "una", "y", "o", "mi", "mis", "su", "sus", "tu", "tus", "dime", "dile", "recuerdame", "pregunta", "pregunto", "hola",
        "con", "de", "del", "en", "sobre", "desde",
    };

    /// <summary>Titles that may stand before a name without making it part of a longer one.</summary>
    private static readonly HashSet<string> Titles = new(StringComparer.Ordinal)
    {
        "mr", "mrs", "ms", "miss", "dr", "prof", "sir", "dame", "sr", "sra", "srta", "don", "dona", "lic", "ing",
    };

    /// <summary>REV2-2: how many spellings the light first read of people takes; a full page goes on to the full read.</summary>
    internal const int MaxSpellingsRead = 10_000;

    /// <summary>
    /// REV2-2: whether any of these spellings is in the question at all, as whole words, case and accents aside. A
    /// necessary condition for <see cref="Named"/> to name anyone; when it is false recall reads nothing more.
    /// </summary>
    internal static bool Mentions(string question, IReadOnlyList<string> spellings)
    {
        if (string.IsNullOrWhiteSpace(question) || spellings.Count == 0) return false;
        var words = Words(question).Take(MaxQuestionWords).ToArray();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var start = 0; start < words.Length; start++)
            for (var length = 1; length <= MaxNameWords && start + length <= words.Length; length++)
                keys.Add(string.Join(' ', words, start, length));
        return spellings.Any(surface => Key(surface) is { } key && keys.Contains(key));
    }

    /// <summary>PEOPLE-READ-FEWER: candidates passed to the named read per question.</summary>
    internal const int MaxCandidates = 16;

    /// <summary>The ids of the people the question names, in the order it names them, at most <see cref="MaxNamed"/>.</summary>
    internal static IReadOnlyList<string> Named(string question, IReadOnlyList<Person> people)
    {
        var confirmed = people.Where(person => person.Confirmed).Select(person => person.Id).ToHashSet(StringComparer.Ordinal);
        return [.. Candidates(question, people, int.MaxValue).Where(confirmed.Contains).Take(MaxNamed)];
    }

    /// <summary>
    /// PEOPLE-READ-FEWER: who the question could name before anyone's confirmation is known: each person who alone holds a
    /// name it says (standing alone, written as a name), in the order it names them, at most <see cref="MaxCandidates"/>.
    /// The people it names are the first <see cref="MaxNamed"/> confirmed candidates, so the store checks the
    /// confirmation for these only. An unconfirmed person's name still makes a namesake ambiguous here.
    /// </summary>
    internal static IReadOnlyList<string> Candidates(string question, IReadOnlyList<Person> people) =>
        Candidates(question, people, MaxCandidates);

    private static IReadOnlyList<string> Candidates(string question, IReadOnlyList<Person> people, int limit)
    {
        if (string.IsNullOrWhiteSpace(question) || people.Count == 0) return [];
        var tokens = Tokens(question).Take(MaxQuestionWords).ToArray();
        var words = tokens.Select(token => token.Word).ToArray();
        var starts = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var start = 0; start < words.Length; start++)
            for (var length = 1; length <= MaxNameWords && start + length <= words.Length; length++)
            {
                // CP3-1: a name of several words is its words joined by spaces (or an apostrophe or hyphen) in one sentence;
                // "Mary, Ann" are two people, never "Mary Ann".
                var last = tokens[start + length - 1];
                if (length > 1 && (!last.Joined || last.SentenceStart)) break;
                var key = string.Join(' ', words, start, length);
                if (!starts.TryGetValue(key, out var at)) starts[key] = at = [];
                at.Add(start);
            }

        // Who each name in the question could be; a name more than one person has is left out below.
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var person in people)
            foreach (var surface in person.Surfaces)
            {
                var key = Key(surface);
                if (key is null || !starts.ContainsKey(key)) continue;
                if (!owners.TryGetValue(key, out var ids)) owners[key] = ids = new HashSet<string>(StringComparer.Ordinal);
                ids.Add(person.Id);
            }
        static int Length(string key) => key.Count(c => c == ' ') + 1;
        bool Written(string key) => Length(key) > 1 || !CommonWords.Contains(key) ||
            starts[key].Any(start => tokens[start].Capitalized && !tokens[start].SentenceStart);
        var said = owners.Keys.Where(Written).ToList();
        // REV1-M3: a name inside a longer name the question says ("Ana" in "Ana García") is part of that name, not a name
        // of its own: only the places where it stands alone count.
        // REV2-6: and a name followed or preceded by another capitalised word ("Ana Torres") is part of a longer name the
        // store does not know, not this person (titles such as "Dr" aside).
        // Only a word joined to the name by a space counts: "Diego, Tomás" are two people.
        // CP3-2: a word that opens the sentence counts too ("Ana García called." when only García is known), unless it is
        // a word questions and requests open with ("Did García call?").
        IEnumerable<int> Alone(string key) => starts[key].Where(start => !Bordered(tokens, start, Length(key)) && !said.Any(other => Length(other) > Length(key) &&
            starts[other].Any(at => at <= start && start + Length(key) <= at + Length(other))));
        return said.Select(key => (Key: key, Alone: Alone(key).ToList()))
            .Where(name => name.Alone.Count > 0 && owners[name.Key].Count == 1)
            .Select(name => (Id: owners[name.Key].Single(), Position: name.Alone.Min()))
            .GroupBy(named => named.Id, StringComparer.Ordinal)
            .Select(group => (Id: group.Key, Position: group.Min(named => named.Position)))
            .OrderBy(named => named.Position).ThenBy(named => named.Id, StringComparer.Ordinal)
            .Take(limit).Select(named => named.Id).ToArray();
    }

    /// <summary>R9-QUESTION-RESOLVE: role titles that may stand right before a name ("Auntie Ana", "Coach Ana").</summary>
    internal static readonly HashSet<string> RoleTitles = new(StringComparer.Ordinal)
    {
        "auntie", "aunt", "uncle", "grandma", "grandpa", "granny", "nana", "cousin", "coach", "pastor", "father", "mother",
        "sister", "brother", "tia", "tio", "abuela", "abuelo",
    };

    /// <summary>R9-QUESTION-RESOLVE: contested names read per question.</summary>
    internal const int MaxContested = 3;

    /// <summary>
    /// R9-QUESTION-RESOLVE: a name the question says that <see cref="Candidates(string, IReadOnlyList{Person})"/> names nobody by: its folded key, its
    /// holders (in id order), the role title right before it if that is why ("auntie"), and where the question says it.
    /// </summary>
    internal sealed record ContestedName(string Name, IReadOnlyList<string> HolderIds, string? Title, int Position);

    /// <summary>
    /// R9-QUESTION-RESOLVE: the names the question says that today's rule leaves unresolved: one standing alone that two or
    /// more people hold (an open proposal is a holder too), or one a role title alone borders ("Auntie Ana") with one or
    /// more holders. In the order the question says them, at most <see cref="MaxContested"/>. A name the rule resolves is
    /// never contested. Pure, and the same scan as <see cref="Candidates(string, IReadOnlyList{Person})"/>, whose result it does not change.
    /// </summary>
    internal static IReadOnlyList<ContestedName> Contested(string question, IReadOnlyList<Person> people)
    {
        if (string.IsNullOrWhiteSpace(question) || people.Count == 0) return [];
        var tokens = Tokens(question).Take(MaxQuestionWords).ToArray();
        var words = tokens.Select(token => token.Word).ToArray();
        var starts = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var start = 0; start < words.Length; start++)
            for (var length = 1; length <= MaxNameWords && start + length <= words.Length; length++)
            {
                var last = tokens[start + length - 1];
                if (length > 1 && (!last.Joined || last.SentenceStart)) break;
                var key = string.Join(' ', words, start, length);
                if (!starts.TryGetValue(key, out var at)) starts[key] = at = [];
                at.Add(start);
            }
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var person in people)
            foreach (var surface in person.Surfaces)
            {
                var key = Key(surface);
                if (key is null || !starts.ContainsKey(key)) continue;
                if (!owners.TryGetValue(key, out var ids)) owners[key] = ids = new HashSet<string>(StringComparer.Ordinal);
                ids.Add(person.Id);
            }
        static int Length(string key) => key.Count(c => c == ' ') + 1;
        bool Written(string key) => Length(key) > 1 || !CommonWords.Contains(key) ||
            starts[key].Any(start => tokens[start].Capitalized && !tokens[start].SentenceStart);
        var said = owners.Keys.Where(Written).ToList();
        bool Capitalised(int at) => at >= 0 && at < tokens.Length && tokens[at].Capitalized && !tokens[at].SentenceStart && tokens[at].Word != "i";
        bool RightBordered(int start, int length) => start + length < tokens.Length && tokens[start + length].Joined && Capitalised(start + length);
        bool Bordered(int start, int length) =>
            tokens[start].Joined && start > 0 && tokens[start - 1] is { Capitalized: true } before && before.Word != "i" &&
                !Titles.Contains(before.Word) && (!before.SentenceStart || !Openers.Contains(before.Word)) ||
            RightBordered(start, length);
        bool Inside(string key, int start) => said.Any(other => Length(other) > Length(key) &&
            starts[other].Any(at => at <= start && start + Length(key) <= at + Length(other)));
        var found = new List<ContestedName>();
        foreach (var key in said)
        {
            var holders = owners[key].Order(StringComparer.Ordinal).ToList();
            var alone = starts[key].Where(start => !Bordered(start, Length(key)) && !Inside(key, start)).ToList();
            if (alone.Count > 0)
            {
                if (holders.Count >= 2) found.Add(new(key, holders, null, alone.Min()));
                continue;
            }
            foreach (var start in starts[key])
                if (tokens[start].Joined && start > 0 && tokens[start - 1] is { Capitalized: true } title && RoleTitles.Contains(title.Word)
                    && !RightBordered(start, Length(key)) && !Inside(key, start))
                {
                    found.Add(new(key, holders, title.Word, start));
                    break;
                }
        }
        return [.. found.OrderBy(name => name.Position).ThenBy(name => name.Name, StringComparer.Ordinal).Take(MaxContested)];
    }

    /// <summary>
    /// The question's words as <see cref="Words"/> makes them, with how each was written and whether only spaces (or an
    /// apostrophe or hyphen) separate it from the word before.
    /// </summary>
    internal static IEnumerable<(string Word, bool Capitalized, bool SentenceStart, bool Joined)> Tokens(string text)
    {
        var word = new StringBuilder();
        bool capitalized = false, sentenceStart = true, nextStartsSentence = true, joined = false, nextJoined = false;
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c))
            {
                if (word.Length == 0) { capitalized = char.IsUpper(c); sentenceStart = nextStartsSentence; joined = nextJoined; }
                word.Append(char.ToLowerInvariant(c));
                continue;
            }
            if (word.Length > 0)
            {
                yield return (word.ToString(), capitalized, sentenceStart, joined);
                word.Clear(); nextStartsSentence = false; nextJoined = true;
            }
            if (c is '.' or '!' or '?' or '¿' or '¡' or '\n') nextStartsSentence = true;
            if (!char.IsWhiteSpace(c) && c is not ('\'' or '\u2019' or '-')) nextJoined = false;
        }
        if (word.Length > 0) yield return (word.ToString(), capitalized, sentenceStart, joined);
    }

    /// <summary>A complete alias independently quoted outside the proposed full name.</summary>
    internal static bool QuotesSharedAlias(string text, string name, IEnumerable<string> aliases, IEnumerable<string> competing)
    {
        var keys = aliases.Select(Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (keys.Count == 0) return false;
        // The reference has already passed its quote length and source checks. Match
        // whole words across the entire quote, using recall's accent and case folding.
        var quote = " " + string.Join(' ', Words(text)) + " ";
        if (Key(name) is { } full) quote = quote.Replace(" " + full + " ", " ", StringComparison.Ordinal);
        keys.RemoveWhere(key => !quote.Contains(" " + key + " ", StringComparison.Ordinal));
        return keys.Count != 0 && competing.Any(surface => Key(surface) is { } key && keys.Contains(key));
    }

    // A description between the distinction and the name needs an explicit
    // naming construction. "Another volunteer thanked X" does not name one.
    private static readonly Regex DistinctIntroduction = new(
        @"(?:^|[^\p{L}\p{N}])(?:another|a second|a different|one more|the other) " +
        @"(?:(?:[\p{L}’'-]+ ){1,3}(?:named|called|by the name of) )?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex DistinctDescription = new(
        @"\A(?: is | *, | *[(]| [—–-] )(?:who is )?(?:a different person|not the same person)(?:$|[ ,.!?;)])",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>
    /// A current introduction can explicitly distinguish someone from a stored
    /// namesake even when the writer quotes just the name. Preserve punctuation
    /// so a different sentence or a hyphenated surname cannot complete the match.
    /// </summary>
    internal static bool IntroducesNamesake(string text, string name)
    {
        var full = Fold(name);
        if (!full.Contains(' ')) return false;
        var source = Fold(text);
        for (var start = source.IndexOf(full, StringComparison.Ordinal); start >= 0;
             start = source.IndexOf(full, start + 1, StringComparison.Ordinal))
        {
            var end = start + full.Length;
            if (!Boundary(source.AsSpan(end)) ||
                (start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] is '-' or '_'))) continue;
            // Only inspect local wording. Keep the actual start boundary of
            // the first word in the window, even in a long source.
            var left = Math.Max(0, start - 128);
            if (left > 0) left = source.IndexOf(' ', left, start - left);
            var after = source.AsSpan(end);
            if ((left >= 0 && DistinctIntroduction.IsMatch(source.AsSpan(left, start - left))) ||
                DistinctDescription.IsMatch(after)) return true;
            const string contrast = ", not the ";
            if (after.StartsWith(contrast, StringComparison.Ordinal) &&
                after[contrast.Length..].StartsWith(full, StringComparison.Ordinal) &&
                Boundary(after[(contrast.Length + full.Length)..])) return true;
        }
        return false;

        static bool Boundary(ReadOnlySpan<char> tail) =>
            tail.IsEmpty || (!char.IsLetterOrDigit(tail[0]) && tail[0] is not ('-' or '_'));
    }

    private static string Fold(string value) => MemoryTripleCanonicalizer.CanonicalValue(new string(
        value.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray()));

    // A reference can quote just a name. Inspect the containing assertion
    // in the actual source. These cues can only defer an open decision.
    private static class ReferenceCues
    {
        private const RegexOptions CueOptions = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        internal static readonly Regex Doubt = new(
            @"\b(?:false|untrue|incorrect|wrong|different|namesake|if|unless|whether|maybe|perhaps|possibly|probably|" +
            @"hypothetical|imagined?|suppose|supposed|assuming|pretend|pretended|wish|wonder|unsure|uncertain|" +
            @"allegedly|reportedly|alleges?|alleged|claims?|claimed|denies|denied|doubt|doubts|rumou?rs?)\b", CueOptions);
        internal static readonly Regex DenialOrModal = new(
            @"\b(?:no|not|never|neither|nor|nobody|nothing|without|could|would|should|might|may)\b|n['’]t\b", CueOptions);
        internal static readonly Regex Reported = new(@"\b(?:heard|told|says?|said|wrote|reports?|reported)\b", CueOptions);
        internal static readonly Regex IdentitySubject = new(
            @"\b(?:person|people|names?|identit(?:y|ies)|who|whom)\b", CueOptions);
        internal static readonly Regex IdentityDispute = new(
            @"\b(?:which|wrong|mistaken|confus(?:e|ing|ed)|mix(?:ing|ed)? up|same|different|who|whom)\b", CueOptions);
        internal static readonly Regex TentativeEdit = new(
            @"^(?:maybe|perhaps|possibly|no|not|unsure about)(?: an?| the| this| my)? (?:correction|revision|update|retraction)$",
            CueOptions);
        // A stand-alone disclaimer scopes the following correction. An
        // explicit object such as "about the time" limits it to that topic.
        internal static readonly Regex Disclaimer = new(
            @"^(?:(?:(?:i(?: am|['’]m)|we(?: are|['’]re)) (?:not (?:entirely |quite )?(?:sure|certain|confident)|unsure|uncertain)" +
            @"|we aren['’]t (?:sure|certain|confident))(?: about (?:it|this|that))?" +
            @"|(?:i|we) (?:might|may|could) be (?:wrong|mistaken|misremembering))$", CueOptions);
        // A later sentence can change who was meant or retract the claim.
        // An unrelated negation or question by itself cannot do so.
        internal static readonly Regex Reconsider = new(
            @"\b(?:(?:someone|somebody) else|(?:another|other|different|second) (?:person|one|man|woman)|" +
            @"namesake|(?:same|the|that) (?:person|one) (?:who|i|we)|(?:i|we) (?:meant|mean|referred|refer|mentioned)|" +
            @"(?:not|\w+n['’]t) (?:the |that )?(?:mean|same|one|person|true|right|think|believe)|" +
            @"mixed (?:them|him|her|the two) up|misidentified|mistook|mistaken|mistake|incorrect|false|untrue|" +
            @"(?:an?|only|just) (?:example|hypothetical|joke|fiction))\b", CueOptions);
    }

    internal static bool UncertainReference(string text, string name)
    {
        var full = Fold(name);
        if (!full.Contains(' ')) return false;
        var marked = MarkName(Fold(text).Replace('\0', ' '), full);
        return marked is not null && UncertainMention(marked, family: false);
    }

    // A writer's correction may quote a name after the speaker disputes
    // the identity or the edit in a separate sentence. Limit the check to
    // the adjacent preface and keep unrelated uncertainty out of it.
    internal static bool DisputedCorrection(string text, string name)
    {
        var full = Fold(name);
        if (!full.Contains(' ') || MarkName(Fold(text).Replace('\0', ' '), full) is not { } marked)
            return false;
        int start = 0;
        bool disputed = false;
        for (int i = 0; i < marked.Length; i++)
        {
            if (marked[i] == '\0' && disputed) return true;
            if (marked[i] is not ('.' or '!' or '?' or '？')) continue;
            var lead = marked.AsSpan(start, i - start).Trim();
            start = i + 1;
            disputed = ReferenceCues.TentativeEdit.IsMatch(lead) || ReferenceCues.Disclaimer.IsMatch(lead) ||
                (marked[i] is '?' or '？' || ReferenceCues.Doubt.IsMatch(lead) || ReferenceCues.DenialOrModal.IsMatch(lead)) &&
                ReferenceCues.IdentityDispute.IsMatch(lead) &&
                (ReferenceCues.IdentitySubject.IsMatch(lead) ||
                 Words(lead.ToString()).Any(Resolution.IdentityRelationCue.IsPersonalRole));
        }
        return false;
    }

    // Only veto the proposed relationship. Neither the absence of a cue
    // nor the writer's quotation establishes the identity of either person.
    internal static bool UncertainFamilyAssertion(string text, string source, string holder)
    {
        var left = Fold(source);
        var right = Fold(holder);
        if (!left.Contains(' ') || !right.Contains(' ') || left == right) return false;
        // Mask the longer surface first. Names such as May or Said must
        // not turn the other participant's assertion into speculation.
        if (left.Length < right.Length) (left, right) = (right, left);
        return MarkName(Fold(text).Replace('\0', ' ').Replace('\u0001', ' '), left, family: true) is { } one &&
            MarkName(one, right, '\u0001', family: true) is { } both && UncertainMention(both, family: true);
    }

    private static string? MarkName(string source, string full, char marker = '\0', bool family = false)
    {
        // Mask only complete occurrences before analyzing words and stops.
        // May and Said can be names. Initials can contain periods.
        var marked = new StringBuilder(source.Length);
        int start = 0;
        for (int i = source.IndexOf(full, StringComparison.Ordinal); i >= 0;
             i = source.IndexOf(full, i + 1, StringComparison.Ordinal))
        {
            int end = i + full.Length;
            if (i < start || i > 0 && Part(source[i - 1]) || end < source.Length && Part(source[end])) continue;
            // An apostrophe can join letters of a longer name at either
            // boundary. Leave a final possessive and quotation marks intact.
            if (family && (i > 1 && Apostrophe(source[i - 1]) && Part(source[i - 2]) ||
                end + 1 < source.Length && Apostrophe(source[end]) && Part(source[end + 1]) &&
                (source[end + 1] != 's' || end + 2 < source.Length && Part(source[end + 2])))) continue;
            marked.Append(source, start, i - start).Append(marker);
            start = end;
        }
        if (start == 0) return null;
        marked.Append(source, start, source.Length - start);
        return marked.ToString();

        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
        static bool Apostrophe(char c) => c is '\'' or '’';
    }

    private static bool UncertainMention(string source, bool family)
    {
        // An occurrence inside a quotation remains quoted across stops.
        // A trailing possessive apostrophe cannot open a new quotation.
        char closing = default;
        bool seen = false;
        bool quoted = false;
        bool precedingPair = false;
        int start = 0;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (IsMarker(c))
            {
                if (closing != default) quoted = true;
                seen = true;
                continue;
            }
            bool followsWord = i > 0 && (char.IsLetterOrDigit(source[i - 1]) || IsMarker(source[i - 1]));
            if (c == closing && !(c is '\'' or '’' && followsWord &&
                i + 1 < source.Length && char.IsLetterOrDigit(source[i + 1]))) closing = default;
            else if (closing == default)
                closing = c switch
                {
                    '“' => '”', '‘' => '’', '«' => '»', '"' or '\u0060' => c,
                    '\'' when !followsWord => c, _ => default
                };
            if (c is not ('.' or '!' or '?' or '？')) continue;
            var sentence = source.AsSpan(start, i - start);
            if (c == '.' && Titles.Contains(sentence[(sentence.LastIndexOf(' ') + 1)..].ToString())) continue;
            if (CheckSentence(sentence, c is '?' or '？')) return true;
            precedingPair = family && Pair(sentence);
            quoted = false;
            start = i + 1;
        }
        return CheckSentence(source.AsSpan(start), false);

        bool IsMarker(char c) => c == '\0' || family && c == '\u0001';

        static bool Pair(ReadOnlySpan<char> part) =>
            part.Contains('\0') && part.Contains('\u0001');

        bool CheckSentence(ReadOnlySpan<char> sentence, bool question)
        {
            if (!family) return quoted || Uncertain(sentence, question, seen);
            // Another statement can mention just one participant, even
            // repeatedly. Only a direct retraction carries across a stop.
            if (!Pair(sentence))
                return precedingPair && !sentence.Contains('\0') && !sentence.Contains('\u0001') &&
                    (ReferenceCues.Reconsider.IsMatch(sentence) ||
                     sentence.Trim() is "i take that back" or "i retract that" or "scratch that" or
                         "i withdraw that" or "disregard that");
            if (quoted || question) return true;
            var clause = sentence.Trim().ToString().Replace('\u0001', '\0');
            return clause.StartsWith("is \0 ", StringComparison.Ordinal) ||
                clause.StartsWith("does \0 ", StringComparison.Ordinal) || Uncertain(clause, false, true);
        }

        static bool Uncertain(ReadOnlySpan<char> sentence, bool question, bool seen)
        {
            int last = sentence.LastIndexOf('\0');
            if (last < 0) return seen && ReferenceCues.Reconsider.IsMatch(sentence);
            if (question || ReferenceCues.Doubt.IsMatch(sentence) || ReferenceCues.Reported.IsMatch(sentence[..last])) return true;
            // A contrast can switch the actor. A negation in the other
            // clause is local. Disclaimers above still count throughout.
            const string contrast = ", but ";
            int split;
            while ((split = sentence.IndexOf(contrast, StringComparison.Ordinal)) >= 0)
            {
                if (sentence[..split].Contains('\0') && ReferenceCues.DenialOrModal.IsMatch(sentence[..split])) return true;
                sentence = sentence[(split + contrast.Length)..];
            }
            if (!sentence.Contains('\0') && ReferenceCues.Reconsider.IsMatch(sentence)) return true;
            return ReferenceCues.DenialOrModal.IsMatch(sentence) &&
                (sentence.Contains('\0') || !SwitchesActor(sentence));

            // "but not the one I meant" still qualifies the named person.
            // Separate only an overt change to another grammatical subject.
            static bool SwitchesActor(ReadOnlySpan<char> clause) =>
                clause.StartsWith("i ", StringComparison.Ordinal) || clause.StartsWith("we ", StringComparison.Ordinal) ||
                clause.StartsWith("you ", StringComparison.Ordinal);
        }
    }

    internal static bool Bordered((string Word, bool Capitalized, bool SentenceStart, bool Joined)[] tokens,
        int start, int length) =>
        tokens[start].Joined && start > 0 && tokens[start - 1] is { Capitalized: true } before && before.Word != "i" &&
            !Titles.Contains(before.Word) && (!before.SentenceStart || !Openers.Contains(before.Word)) ||
        start + length < tokens.Length && tokens[start + length] is
            { Joined: true, Capitalized: true, SentenceStart: false, Word: not "i" };

    internal static string? Key(string? surface)
    {
        if (string.IsNullOrWhiteSpace(surface)) return null;
        var words = Words(surface).ToArray();
        if (words.Length is 0 or > MaxNameWords) return null;
        var key = string.Join(' ', words);
        return key.Length < 2 || Pronouns.Contains(key) ? null : key;
    }

    /// <summary>Lower-case words without accents; anything that is not a letter or a digit separates them.</summary>
    private static IEnumerable<string> Words(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                folded.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        return folded.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
