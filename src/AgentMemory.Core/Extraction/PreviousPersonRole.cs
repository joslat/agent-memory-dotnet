using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

// The store supplies the other endpoint from a still-current introduction.
// If the user repeats it, both the original and the repeat must agree.
internal sealed record PreviousPersonRole(string Role, string Predicate, string Value, int SubjectEnd)
{
    internal sealed record Withdrawal(string FactId, string Predicate, string Value, string Replacement);
    internal Withdrawal? Prior { get; init; }
    internal string? RepeatedSource { get; init; }

    internal PersonQualifier.RoleReference From(string source, string context) =>
        new(RepeatedSource ?? source, Role, Predicate, Value, SubjectEnd)
            { PreviousContext = context, Prior = Prior, Resumed = RepeatedSource is not null };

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

    internal static PreviousPersonRole? Read(string text, string name, string predicate, string value,
        bool allowResumption = false)
    {
        if (text.Length is 0 or > 2048 || !PersonQualifier.FullName(name) ||
            !PersonQualifier.Action(predicate, value) || PersonQualifier.UncertainAction(predicate, value) ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        string action = $" {predicate} {value}.";
        if (!text.EndsWith(action, StringComparison.Ordinal)) return null;
        string subject = text[..^action.Length];
        if (allowResumption && !PersonQualifier.IncludesModifier(value) &&
            subject.EndsWith(". " + name, StringComparison.Ordinal))
            return ReadResumption(subject, name, predicate, value);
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

    // Both names and the whole role are repeated. An arbitrary topic,
    // independent statement or role without its owner cannot nominate them.
    private static PreviousPersonRole? ReadResumption(string subject, string name, string predicate, string value)
    {
        string lead = subject[..^(name.Length + 2)].Replace('’', '\'');
        // A speaker can explicitly identify the relative they mentioned.
        // A bare identification, someone else's reference or a more distant
        // time qualifier cannot supply the preceding declaration.
        var (start, reference) = lead switch
        {
            _ when lead.StartsWith("Back to ", StringComparison.Ordinal) => ("Back to ".Length, false),
            _ when lead.StartsWith("Returning to ", StringComparison.Ordinal) => ("Returning to ".Length, false),
            _ when lead.StartsWith("That is ", StringComparison.Ordinal) => ("That is ".Length, true),
            _ when lead.StartsWith("That was ", StringComparison.Ordinal) => ("That was ".Length, true),
            _ when lead.StartsWith("That's ", StringComparison.Ordinal) => ("That's ".Length, true),
            _ => (0, false)
        };
        if (start == 0 || lead[start..].Split("'s ", StringSplitOptions.None) is not [var source, var phrase] ||
            !PersonQualifier.FullName(source) || source == name) return null;
        var role = phrase.Split(' ') switch
        {
            [var relation] when !reference => relation,
            [var relation, "for", "a", "moment" or "second" or "minute"] when !reference => relation,
            [var relation, "I", .. var words] when reference &&
                words is ["mentioned"] or ["just", "mentioned"] or ["mentioned", "earlier"] => relation,
            _ => null
        };
        return role is not null && role.All(char.IsLower) && IdentityRelationCue.IsFamilyRole(role)
            ? new(role, predicate, value, subject.Length) { RepeatedSource = source } : null;
    }
}
