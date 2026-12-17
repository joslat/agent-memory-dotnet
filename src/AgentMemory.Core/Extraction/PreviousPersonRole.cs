using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

// The speaker supplied a role and a full name. The store alone can
// supply the other endpoint from a still-current introduction.
internal sealed record PreviousPersonRole(string Role, string Predicate, string Value, int SubjectEnd)
{
    internal PersonQualifier.RoleReference From(string source, string context) =>
        new(source, Role, Predicate, Value, SubjectEnd) { PreviousContext = context };

    internal static PreviousPersonRole? Read(string text, string name, string predicate, string value)
    {
        if (text.Length is 0 or > 2048 || !PersonQualifier.FullName(name) ||
            !PersonQualifier.Action(predicate, value) || PersonQualifier.UncertainAction(predicate, value) ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        string action = $" {predicate} {value}.";
        if (!text.EndsWith(action, StringComparison.Ordinal)) return null;
        string subject = text[..^action.Length];
        if (subject.EndsWith(" also", StringComparison.Ordinal)) subject = subject[..^5];
        if (subject.Split(", ", StringSplitOptions.None) is not [var outer, var inner] || !inner.EndsWith(',')) return null;
        inner = inner[..^1];
        bool first = outer == name;
        string description = first ? inner : outer;
        if (!first && inner != name) return null;
        string? role = description.Split(' ') switch
        {
            ["That" or "The", "same", var r] when !first => r,
            ["that" or "the", "same", var r] when first => r,
            [var article, var r, "I", "mentioned"] when article == (first ? "the" : "The") => r,
            [var article, var r, "we", "discussed"]
                when article == (first ? "the" : "The") => r,
            _ => null
        };
        return role is not null && role.All(char.IsLower) && IdentityRelationCue.IsFamilyRole(role)
            ? new(role, predicate, value, subject.Length) : null;
    }
}
