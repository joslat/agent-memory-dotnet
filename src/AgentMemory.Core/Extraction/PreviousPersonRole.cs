using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

// The speaker supplied a role and a full name. The store alone can
// supply the other endpoint from a still-current introduction.
internal sealed record PreviousPersonRole(string Role, string Predicate, string Value, int SubjectEnd)
{
    internal sealed record Withdrawal(string FactId, string Predicate, string Value, string Replacement);
    internal Withdrawal? Prior { get; init; }

    internal PersonQualifier.RoleReference From(string source, string context) =>
        new(source, Role, Predicate, Value, SubjectEnd) { PreviousContext = context, Prior = Prior };

    // The old object can rule out a correction. Only the complete second
    // sentence supplies a person and a direction for the relationship.
    internal static PreviousPersonRole? ReadCorrection(string text, string name, string predicate, string value,
        string priorId)
    {
        if (string.IsNullOrWhiteSpace(priorId) || priorId.Length > 4096 ||
            ReadWithdrawal(text, name, predicate, value) is not { } parsed) return null;
        return parsed.Actor with { Prior = new(priorId, predicate, parsed.Old, value) };
    }

    internal static (PreviousPersonRole Actor, string Old)? ReadWithdrawal(
        string text, string name, string predicate, string value)
    {
        if (text.Length is 0 or > 2048 || InstructionLikeContentDetector.IsMatch(text)) return null;
        int start = WithdrawalStart(text);
        int stop = text.IndexOf(". ", StringComparison.Ordinal);
        if (start == 0 || stop <= start) return null;
        string old = text[start..stop];
        if (!PersonQualifier.Action(predicate, old) || PersonQualifier.UncertainAction(predicate, old) ||
            old == value || Read(text[(stop + 2)..], name, predicate, value) is not { } role) return null;
        int end = stop + 2 + role.SubjectEnd;
        if (text[end..] != $" {predicate} {value}.") return null;
        return (role with { SubjectEnd = end }, old);
    }

    internal static int WithdrawalStart(string text) => text switch
    {
        _ when text.StartsWith("Scratch the ", StringComparison.Ordinal) => "Scratch the ".Length,
        _ when text.StartsWith("I was wrong about the ", StringComparison.Ordinal) => "I was wrong about the ".Length,
        _ => 0
    };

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
            [var article, var r, "I", .. var words]
                when (first ? article is "the" or "that" : article is "The" or "That") &&
                    words is ["mentioned"] or ["just", "mentioned"] => r,
            [var article, var r, "we", "discussed"]
                when article == (first ? "the" : "The") => r,
            _ => null
        };
        return role is not null && role.All(char.IsLower) && IdentityRelationCue.IsFamilyRole(role)
            ? new(role, predicate, value, subject.Length) : null;
    }
}
