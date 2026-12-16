namespace AgentMemory.Core.Memory;

/// <summary>Conservative withdrawal check shared by the person lookup and the final role read.</summary>
internal static class PersonActionEvidence
{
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
