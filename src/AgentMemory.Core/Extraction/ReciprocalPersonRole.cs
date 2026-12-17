using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

// The relative clause names the other person from the actor's perspective.
// Only the original relationship can supply the actual stored predicate.
internal static class ReciprocalPersonRole
{
    private static string[] PriorRoles(string role) => IdentityRelationCue.Relation(role) switch
    {
        "mother" or "father" or "parent" => ["son", "daughter"],
        "son" or "daughter" => ["mother", "father", "parent"],
        "sister" or "brother" => ["sister", "brother"],
        "aunt" or "uncle" => ["niece", "nephew"],
        "niece" or "nephew" => ["aunt", "uncle"],
        "grandfather" or "grandmother" => ["granddaughter", "grandson"],
        "granddaughter" or "grandson" => ["grandmother", "grandfather"],
        "cousin" => ["cousin"],
        _ => []
    };

    internal static string[] PriorSpellings(string role) =>
        PriorRoles(role).SelectMany(IdentityRelationCue.RoleSpellings).ToArray();

    internal static bool Compatible(string role, string prior) =>
        IdentityRelationCue.IsFamilyRole(prior) && IdentityRelationCue.Relation(prior) is { } known &&
        PriorRoles(role).Contains(known);

    internal static PersonQualifier.RoleReference? Read(string text, string name, string predicate, string value,
        string counterpart)
    {
        if (string.IsNullOrWhiteSpace(counterpart) || counterpart.Length > 4096 ||
            Description(text, name, predicate, value) is not { } role) return null;
        return new(role.Source, role.Role, predicate, value, role.End) { CounterpartDecisionId = counterpart };
    }

    // Text alone establishes the extent of the claim for an excerpt.
    // Creating an identity receipt also requires the other decision.
    internal static (string Source, string Role, int End)? Description(string text, string name, string predicate, string value)
    {
        if (PersonQualifier.UncertainAction(predicate, value) ||
            !ReviewedPersonAction.Asserts(text, name, predicate, value, grouped: true)) return null;
        int end = text.Length - predicate.Length - value.Length - 3;
        if (end <= name.Length) return null;
        string clause = text[name.Length..end].Trim(' ', ',', '(', ')', '—', '–');
        var words = clause.Split(' ');
        string role, source;
        switch (words)
        {
            case ["whose", var label, "is", .. var owner]:
                (role, source) = (label, string.Join(' ', owner));
                break;
            case ["who", "has", .. var other, "for" or "as", "a" or "an", var label]:
                (role, source) = (label, string.Join(' ', other));
                break;
            case ["who", "has", "a" or "an", var label, "named" or "called", .. var person]:
                (role, source) = (label, string.Join(' ', person));
                break;
            default:
                return null;
        }
        if (!role.All(char.IsLower) || !IdentityRelationCue.IsFamilyRole(role) || PriorRoles(role).Length == 0 ||
            !PersonQualifier.FullName(source) || PersonMentions.UncertainReference(text, source) ||
            PersonMentions.IntroducesNamesake(text, source) || PersonMentions.Key(name) == PersonMentions.Key(source) ||
            MemoryTripleCanonicalizer.CanonicalValue(value) == MemoryTripleCanonicalizer.CanonicalValue(name) ||
            MemoryTripleCanonicalizer.CanonicalValue(value) == MemoryTripleCanonicalizer.CanonicalValue(source)) return null;
        return (source, role, end);
    }
}
