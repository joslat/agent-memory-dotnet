namespace AgentMemory.Core.Memory;

/// <summary>Conservative withdrawal check shared by the person lookup and the final role read.</summary>
internal static class PersonActionEvidence
{
    internal static string ThirdPerson(string action)
    {
        if (action.Length > 1 && action.EndsWith('y') && !"aeiou".Contains(action[^2]))
            return action[..^1] + "ies";
        if (action.EndsWith('s') || action.EndsWith('x') || action.EndsWith('z') ||
            action.EndsWith("ch", StringComparison.Ordinal) || action.EndsWith("sh", StringComparison.Ordinal))
            return action + "es";
        return action + "s";
    }

    // Exact predicate keys only. Neither a second object nor a different
    // action under the same spelling makes this claim a contradiction.
    internal static string[] Denials(string verb)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        Add(verb);
        // Embedded requests can already use the third person. Only admit
        // candidates which reproduce that word under the same forward rule.
        if (verb.Length > 1 && verb.EndsWith('s'))
        {
            TryBase(verb[..^1]);
            if (verb.Length > 2 && verb.EndsWith("es", StringComparison.Ordinal)) TryBase(verb[..^2]);
            if (verb.Length > 3 && verb.EndsWith("ies", StringComparison.Ordinal)) TryBase(verb[..^3] + "y");
        }
        return [.. keys];

        void TryBase(string root)
        {
            if (ThirdPerson(root) == verb) Add(root);
        }

        void Add(string root)
        {
            keys.Add("does not " + root);
            keys.Add("doesn't " + root);
            keys.Add("doesn’t " + root);
            var third = ThirdPerson(root);
            keys.Add("never " + third);
            keys.Add("no longer " + third);
        }
    }

    // Apply the same conservative test to verified and unbound competitors.
    internal static bool MayAnswer(string predicate, string verb)
    {
        var third = ThirdPerson(verb);
        if (MemoryTripleCanonicalizer.Canonical(predicate).Split(' ').Any(w => w == verb || w == third))
            return true;
        return MemoryRelationCardinality.Relation(predicate) is { } relation &&
            MemoryRelationLexicon.Default.Resolve(verb) == relation;
    }

    // Either end may contain a separately filed retraction. No stemming
    // assumption about the old action can make that safe to ignore.
    internal static bool PossibleWithdrawal(string predicate)
    {
        var key = MemoryTripleCanonicalizer.Canonical(predicate);
        return key.Length == 0 || key.Split(' ').Any(word =>
            word is "not" or "no" or "never" or "stopped" or "stops" or "quit" or "ceased" or "former" or
                "formerly" or "previously" or "ended" or "replaced" or "was" or "were" or "t");
    }
}
