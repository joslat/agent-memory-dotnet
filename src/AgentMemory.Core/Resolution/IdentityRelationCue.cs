using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// IDENTITY-NAMESAKE-WRITER-MERGE (IKB-3). What a turn's own words say a named mention is to the speaker ("my niece
/// Valentina", "Valentina, my niece", "Valentina is my niece") and what a stored candidate is already known to be (its
/// description, aliases and subtype: "the designer on Atlas"). A writer's reference is agreement only when these do not
/// disagree: a relation the turn gives that the stored person is not known by, when the stored person is known by another,
/// is two different descriptions of a name, not one person. Deterministic, no model call; words outside the lists below
/// are never read as a relation, so an unknown word can only leave the decision as it was.
/// </summary>
internal static class IdentityRelationCue
{
    // One word each, singular, as the speaker would put it after "my". Synonyms fold to one word.
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        // family
        ["mother"] = "mother", ["mom"] = "mother", ["mum"] = "mother", ["mama"] = "mother", ["mommy"] = "mother",
        ["father"] = "father", ["dad"] = "father", ["papa"] = "father", ["daddy"] = "father",
        ["sister"] = "sister", ["sis"] = "sister", ["brother"] = "brother", ["bro"] = "brother",
        // IDENTITY-HARD-CASES A2: "X's parents, A and B" (whos-who-v2: a partner's mother read as known as nothing).
        ["parent"] = "parent", ["parents"] = "parent",
        ["son"] = "son", ["daughter"] = "daughter", ["niece"] = "niece", ["nephew"] = "nephew",
        ["aunt"] = "aunt", ["auntie"] = "aunt", ["uncle"] = "uncle", ["cousin"] = "cousin",
        ["grandmother"] = "grandmother", ["grandma"] = "grandmother", ["granny"] = "grandmother", ["nana"] = "grandmother",
        ["grandfather"] = "grandfather", ["grandpa"] = "grandfather", ["granddaughter"] = "granddaughter", ["grandson"] = "grandson",
        ["wife"] = "wife", ["husband"] = "husband", ["partner"] = "partner", ["girlfriend"] = "girlfriend", ["boyfriend"] = "boyfriend",
        ["fiancee"] = "fiance", ["fiancée"] = "fiance", ["fiance"] = "fiance", ["fiancé"] = "fiance",
        ["stepmother"] = "stepmother", ["stepfather"] = "stepfather", ["stepsister"] = "stepsister", ["stepbrother"] = "stepbrother",
        ["godmother"] = "godmother", ["godfather"] = "godfather", ["goddaughter"] = "goddaughter", ["godson"] = "godson",
        // people around the speaker
        ["friend"] = "friend", ["neighbour"] = "neighbor", ["neighbor"] = "neighbor", ["roommate"] = "roommate", ["flatmate"] = "roommate",
        ["colleague"] = "colleague", ["coworker"] = "colleague", ["co-worker"] = "colleague", ["teammate"] = "colleague",
        ["boss"] = "boss", ["manager"] = "manager", ["client"] = "client", ["customer"] = "client",
        ["teacher"] = "teacher", ["tutor"] = "tutor", ["student"] = "student", ["coach"] = "coach", ["mentor"] = "mentor",
        ["doctor"] = "doctor", ["dentist"] = "dentist", ["therapist"] = "therapist", ["nurse"] = "nurse", ["lawyer"] = "lawyer",
        ["landlord"] = "landlord", ["landlady"] = "landlord", ["accountant"] = "accountant",
        // work roles a description carries
        ["designer"] = "designer", ["developer"] = "developer", ["engineer"] = "engineer", ["architect"] = "architect",
        ["analyst"] = "analyst", ["consultant"] = "consultant", ["director"] = "director", ["recruiter"] = "recruiter",
        ["intern"] = "intern", ["assistant"] = "assistant", ["founder"] = "founder", ["ceo"] = "ceo", ["cto"] = "cto",
        // animals
        ["dog"] = "dog", ["puppy"] = "dog", ["cat"] = "cat", ["kitten"] = "cat", ["horse"] = "horse", ["pony"] = "horse",
        ["parrot"] = "bird", ["bird"] = "bird", ["rabbit"] = "rabbit", ["bunny"] = "rabbit", ["hamster"] = "hamster",
        ["turtle"] = "turtle", ["tortoise"] = "turtle", ["fish"] = "fish", ["goldfish"] = "fish",
    };

    private static readonly Regex Token = new(@"[\p{L}\p{M}][\p{L}\p{M}'’-]*", RegexOptions.CultureInvariant);

    /// <summary>
    /// The relations the turn gives the mention: "my|our [one word] REL NAME", "NAME, my|our REL", "NAME is my|our REL"
    /// and "NAME (my|our REL)", for each word of the mention's names that the text contains.
    /// </summary>
    public static IReadOnlySet<string> InTurn(string text, IEnumerable<string> names) => Collect(text, names, describes: false);

    /// <summary>
    /// RECALL-NAMESAKE-LEAK: what a text says a name is, whoever it belongs to: the speaker's relations of <see cref="InTurn"/>
    /// and also "X's REL NAME" ("my sister's cat Luna"), "REL [is] [also] called|named NAME" ("cat is also called Luna") and
    /// "NAME is|was the|a REL" ("Valentina Ríos is the designer on Atlas"). Read from an entity's own source messages.
    /// </summary>
    public static IReadOnlySet<string> InText(string text, IEnumerable<string> names) => Collect(text, names, describes: true);

    /// <summary>
    /// RECALL-NAMESAKE-LEAK: the relations a question names for the speaker, with or without a name ("my dog", "our niece").
    /// NAMESAKE-FILTER-CUES: also a title before a name ("Auntie Rosa", "Pastor Marco"), unless it is someone else's ("the
    /// neighbour's dog Bruno"), and an apposition after a name ("Ines, the girl next door"); with the recall-only words.
    /// </summary>
    public static IReadOnlySet<string> InQuestion(string question)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(question)) return found;
        question = NextDoor.Replace(question, "neighbour");
        foreach (var pattern in QuestionPatterns)
            foreach (Match m in pattern.Matches(question))
                Add(found, m, recall: true);
        return found;
    }

    private static readonly Regex[] QuestionPatterns =
    [
        new(@"\b(?:my|our)\s+(?<a>[\p{L}-]+)(?:\s+(?<b>[\p{L}-]+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
        new(@"(?<!['’]s\s+(?:[\p{L}-]+\s+)?)\b(?<a>[\p{L}-]+)\s+(?=\p{Lu}[\p{L}\p{M}])", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
        new(@"\b(?-i:\p{Lu})[\p{L}\p{M}'’-]*\s*,\s*(?:the|a|an|my|our)\s+(?<a>[\p{L}-]+)(?:\s+(?<b>[\p{L}-]+))?",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)),
    ];

    /// <summary>
    /// NAMESAKE-FILTER-CUES: titles that say who someone is to the speaker's world, read by recall's namesake filter only. The
    /// writer's identity decisions keep <see cref="Words"/> alone, so adding here moves no identity.
    /// </summary>
    private static readonly Dictionary<string, string> RecallOnlyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pastor"] = "pastor", ["priest"] = "priest", ["vicar"] = "vicar", ["imam"] = "imam", ["rabbi"] = "rabbi",
    };

    /// <summary>The relations that are animals: a pet belongs to one household, where a relative's relative is often one's own.</summary>
    private static readonly HashSet<string> Animals = new(StringComparer.Ordinal)
    {
        "dog", "cat", "horse", "bird", "rabbit", "hamster", "turtle", "fish",
    };

    /// <summary>NAMESAKE-FILTER-CUES: a relation read as someone else's ("the neighbour's dog") carries this suffix.</summary>
    public const string OthersSuffix = "@others";

    /// <summary>True for a relation between people ("aunt", "doctor"), false for an animal or someone else's pet.</summary>
    public static bool IsPeopleRelation(string relation) => !relation.EndsWith(OthersSuffix, StringComparison.Ordinal) && !Animals.Contains(relation);

    private static bool TryRelation(string word, bool recall, out string relation) =>
        Words.TryGetValue(word, out relation!) || (recall && RecallOnlyWords.TryGetValue(word, out relation!));

    private static void Add(HashSet<string> found, Match m, bool recall = false)
    {
        foreach (var group in new[] { "a", "b" })
            if (m.Groups[group].Success && TryRelation(m.Groups[group].Value, recall, out var rel)) found.Add(rel);
    }

    /// <summary>
    /// NAMESAKE-FILTER-CUES, for recall's namesake filter: <see cref="InText"/> with the recall-only words, and "NAME at the
    /// office", "NAME at work" or "NAME from work" as a colleague.
    /// </summary>
    public static IReadOnlySet<string> InTextForRecall(string text, IEnumerable<string> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        var found = new HashSet<string>(Collect(text, list, describes: true, recall: true), StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return found;
        foreach (var name in NameWords(list))
            if (Regex.IsMatch(text, $@"\b{Regex.Escape(name)}\s+(?:at\s+(?:the\s+)?(?:office|work)|from\s+(?:the\s+)?(?:office|work))\b",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                found.Add("colleague");
        return found;
    }

    /// <summary>NAMESAKE-FILTER-CUES: a title at the start of a name ("Pastor Marco", "Auntie Rosa") is what it is known as.</summary>
    public static IReadOnlySet<string> Titles(IEnumerable<string> names)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)))
        {
            var m = Regex.Match(name, @"^\s*(?<a>[\p{L}-]+)\s+\p{Lu}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (m.Success && TryRelation(m.Groups["a"].Value, recall: true, out var rel)) found.Add(rel);
        }
        return found;
    }

    /// <summary>
    /// NAMESAKE-FILTER-CUES: the pets a name or a text gives as someone else's: "the neighbour's dog Bruno" as a name, or
    /// "my sister's dog Luna" in a source. Pets only (<see cref="Animals"/>).
    /// </summary>
    public static IReadOnlySet<string> PetsOfOthers(IEnumerable<string> names, IEnumerable<string> texts)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        void Read(string text, string pattern)
        {
            foreach (Match m in Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                if (Words.TryGetValue(m.Groups["a"].Value, out var rel) && Animals.Contains(rel)) found.Add(rel);
        }
        foreach (var name in list)
            Read(name, Possessor + @"(?:[\p{L}-]+\s+)?(?<a>[\p{L}-]+)\s+(?-i:\p{Lu})");
        foreach (var text in texts.Where(t => !string.IsNullOrWhiteSpace(t)))
            foreach (var word in NameWords(list))
                Read(text, Possessor + $@"(?:[\p{{L}}-]+\s+)?(?<a>[\p{{L}}-]+)\s+{Regex.Escape(word)}\b");
        return found;
    }

    /// <summary>"X's " where X owns what follows; not a contraction ("that's the dog Bruno").</summary>
    private const string Possessor = @"\b(?!(?:it|that|there|here|what|who|where|when|how|he|she|this|let)['’]s\b)[\p{L}\p{M}]+['’]s\s+";

    private static List<string> NameWords(IEnumerable<string> names) => names
        .SelectMany(n => Token.Matches(n).Select(m => m.Value))
        .Where(w => w.Length >= 2 && char.IsUpper(w[0]))
        .Distinct(StringComparer.Ordinal).ToList();

    /// <summary>"the girl next door" is a neighbour: read by recall's namesake filter only (ER-GUARD-PRUNE).</summary>
    private static readonly Regex NextDoor = new(@"\bnext[\s-]+door\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    private static IReadOnlySet<string> Collect(string text, IEnumerable<string> names, bool describes, bool recall = false)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text)) return found;
        // ER-GUARD-PRUNE (29 Nov): identity no longer reads "next door" or an article apposition (ER-APPOSITION-GUARD fired
        // on one v4 statement only); recall's namesake filter (NAMESAKE-FILTER-CUES) still does.
        if (recall) text = NextDoor.Replace(text, "neighbour");
        var words = names.Where(n => !string.IsNullOrWhiteSpace(n))
            .SelectMany(n => Token.Matches(n).Select(m => m.Value))
            .Where(w => w.Length >= 2 && char.IsUpper(w[0]))
            .Distinct(StringComparer.Ordinal).ToList();
        foreach (var name in words)
        {
            var n = Regex.Escape(name);
            // Up to two words after "my": the relation may follow one other word ("my little niece"), so both are looked up.
            // Before the name, only the word next to it is the relation: "my brother and Valentina" says nothing about her.
            const string two = @"(?<a>[\p{L}-]+)(?:\s+(?<b>[\p{L}-]+))?";
            // One other name before this one in a list ("Iker and Marta").
            const string listed = @"(?:[\p{L}\p{M}]+\s+(?:and|&)\s+)?";
            var patterns = new List<string>
            {
                $@"\b(?:my|our)\s+(?:[\p{{L}}-]+\s+)?(?<a>[\p{{L}}-]+)\s+{n}\b",
                $@"\b{n}\s*,\s*(?:my|our)\s+{two}",
                $@"\b{n}\s+(?:is|was)\s+(?:my|our)\s+{two}",
                $@"\b{n}\s*\(\s*(?:my|our)\s+{two}",
                // IDENTITY-HARD-CASES A2: an apposition or a list after the relation ("my mum, Marta", "my parents, Iker and Marta").
                $@"\b(?:my|our)\s+(?<a>[\p{{L}}-]+)\s*,\s*{listed}{n}\b",
            };
            // An apposition with an article says what the text calls the person ("Hazel, the nurse educator on 4B,").
            if (recall) patterns.Add($@"\b{n}\s*,\s*(?:the|a|an)\s+{two}");
            if (describes)
                patterns.AddRange(
                [
                    $@"\b[\p{{L}}]+['’]s\s+(?:[\p{{L}}-]+\s+)?(?<a>[\p{{L}}-]+)\s+{n}\b",
                    $@"\b(?<a>[\p{{L}}-]+)\s+(?:is\s+)?(?:also\s+)?(?:called|named)\s+{n}\b",
                    $@"\b{n}\s+(?:is|was)\s+(?:the|a|an)\s+{two}",
                    // IDENTITY-HARD-CASES A2: someone else's relation given before a list or an apposition ("Tomás's
                    // parents, Iker and Marta", "her sister, Marta"), and after a pronoun ("her sister Marta").
                    $@"\b(?:[\p{{L}}]+['’]s|his|her|their)\s+(?<a>[\p{{L}}-]+)\s*,\s*{listed}{n}\b",
                    $@"\b(?:his|her|their)\s+(?:[\p{{L}}-]+\s+)?(?<a>[\p{{L}}-]+)\s+{n}\b",
                ]);
            foreach (var pattern in patterns)
                foreach (Match m in Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                    Add(found, m, recall);
        }
        return found;
    }

    /// <summary>
    /// What a stored candidate is already known to be: the listed words in its description, aliases and subtype, and in what
    /// its own facts say it is (<see cref="IdentityCandidate.KnownAs"/>).
    /// </summary>
    public static IReadOnlySet<string> Known(IdentityCandidate candidate) => Known(candidate.Entity, candidate.KnownAs);

    /// <summary>The listed words in an entity's description, aliases and subtype, and in the phrases its facts give.</summary>
    public static IReadOnlySet<string> Known(Entity entity, IEnumerable<string> knownAs)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in new[] { entity.Description, entity.Subtype }.Concat(entity.Aliases).Concat(knownAs))
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            foreach (Match m in Token.Matches(text))
                if (Words.TryGetValue(m.Value, out var rel)) found.Add(rel);
        }
        return found;
    }

    /// <summary>
    /// The phrases of a candidate's facts that say what it is, for <see cref="IdentityCandidate.KnownAs"/>: "NAME is|was|works
    /// as|serves as|became ..." (the predicate and object), and "the owner has|is NAME's REL" style facts that name it as the
    /// object of the owner (the predicate). Any other fact says something it does, not what it is, and is left out.
    /// </summary>
    public static IReadOnlyList<string> FromFacts(Entity entity, IEnumerable<(string? Subject, string? Predicate, string? Object)> facts, int max = 16)
    {
        var names = new[] { entity.Name, entity.CanonicalName }.Concat(entity.Aliases)
            .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => MemoryTripleCanonicalizer.CanonicalValue(n))
            .ToHashSet(StringComparer.Ordinal);
        var phrases = new List<string>();
        foreach (var (subject, predicate, @object) in facts)
        {
            if (phrases.Count >= max) break;
            if (string.IsNullOrWhiteSpace(predicate)) continue;
            var p = predicate.Trim();
            if (subject is not null && names.Contains(MemoryTripleCanonicalizer.CanonicalValue(subject)) && Being.IsMatch(p))
                phrases.Add(Short(p + " " + (@object ?? string.Empty)));
            else if (@object is not null && names.Contains(MemoryTripleCanonicalizer.CanonicalValue(@object)) && MemoryUserNames.IsSelf(subject))
                phrases.Add(Short(p));
        }
        return phrases;
    }

    /// <summary>
    /// <see cref="FromFacts"/>, and what the candidate's own source messages call it (<see cref="InText"/>: "Valentina Ríos is
    /// the designer on Atlas" gives "designer"). IKB-TIER2-RERUN: the writer stored no fact from that sentence, so the facts
    /// alone knew the designer as nothing and "my niece Valentina" had nothing to disagree with.
    /// </summary>
    public static IReadOnlyList<string> FromFactsAndSources(Entity entity, IEnumerable<(string? Subject, string? Predicate, string? Object)> facts,
        IEnumerable<string> sourceTexts, int max = 16)
    {
        var phrases = FromFacts(entity, facts, max).ToList();
        var names = new[] { entity.Name, entity.CanonicalName }.Concat(entity.Aliases).Where(n => !string.IsNullOrWhiteSpace(n)).Cast<string>().ToList();
        foreach (var text in sourceTexts.Where(t => !string.IsNullOrWhiteSpace(t)).Take(4))
            foreach (var relation in InText(text, names).Order(StringComparer.Ordinal))
                if (phrases.Count < max + 4 && !phrases.Contains(relation, StringComparer.Ordinal)) phrases.Add(relation);
        return phrases;
    }

    private static readonly Regex Being = new(@"^(?:is|was|works\s+as|worked\s+as|serves\s+as|became|is\s+now)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string Short(string text) => text.Length <= 256 ? text.Trim() : text[..256].Trim();

    /// <summary>
    /// True when the turn gives the mention a relation the stored entity is not known by, and the stored entity is known by
    /// another: the two do not describe one person. Nothing known on either side is no disagreement.
    /// </summary>
    public static bool Disagree(IReadOnlySet<string> turn, IReadOnlySet<string> known) =>
        turn.Count > 0 && known.Count > 0 && !turn.Any(said => known.Any(was => Compatible(said, was)));

    /// <summary>A relation and the broader one it is a case of: a mother is a parent ("Tomás's parents" may include "my mum").</summary>
    private static readonly Dictionary<string, string> Broader = new(StringComparer.Ordinal)
    {
        ["mother"] = "parent", ["father"] = "parent",
    };

    private static bool Compatible(string a, string b) =>
        a == b || Broader.GetValueOrDefault(a) == b || Broader.GetValueOrDefault(b) == a;
}
