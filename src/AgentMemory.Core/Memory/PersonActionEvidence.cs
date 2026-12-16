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
