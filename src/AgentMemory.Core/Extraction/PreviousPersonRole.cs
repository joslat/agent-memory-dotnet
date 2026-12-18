using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

// The store supplies the other endpoint from a still-current introduction.
// If the user repeats it, both the original and the repeat must agree.
internal sealed record PreviousPersonRole(string Role, string Predicate, string Value, int SubjectEnd)
{
    // A named correction can omit the old value. In that case the store
    // must find the sole earlier claim before comparing its fact ID.
    internal sealed record Withdrawal(string FactId, string Predicate, string? Value, string Replacement)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool UsesEarlierRole { get; init; }
    }
    internal Withdrawal? Prior { get; init; }
    internal string? RepeatedSource { get; init; }

    internal PersonQualifier.RoleReference From(string source, string context, string? earlierRole = null) =>
        new(RepeatedSource ?? source, Prior is { UsesEarlierRole: true } ? earlierRole ?? Role : Role, Predicate, Value, SubjectEnd)
            { PreviousContext = context, Prior = Prior, Resumed = RepeatedSource is not null };

    // An old object can rule out a correction. It cannot supply the
    // direction of a relationship or decide between two possible actors.
    internal static PreviousPersonRole? ReadCorrection(string text, string name, string predicate, string value,
        string priorId, bool allowContrast = false)
    {
        if (string.IsNullOrWhiteSpace(priorId) || priorId.Length > 4096) return null;
        if (ReadNamedStatement(text, name, predicate, value) is { } named)
            return named with { Prior = new(priorId, predicate, null, value) };
        if (allowContrast && ReadContrast(text, name, predicate, value) is { } contrast)
            return new(string.Empty, predicate, value, contrast.SubjectEnd)
            {
                Prior = new(priorId, predicate, contrast.Old, value) { UsesEarlierRole = true }
            };
        if (ReadWithdrawal(text, name, predicate, value) is not { } parsed) return null;
        return parsed.Actor with { Prior = new(priorId, predicate, parsed.Old, value) };
    }

    private const string ContrastMarker = " instead of ";
    private const string Retraction = "I got that wrong. ";

    // Reserve the source even when a writer changes the action or labels
    // the operation as an ordinary change. This test can only veto.
    internal static bool MayContrast(string text) =>
        (text.StartsWith(Retraction, StringComparison.OrdinalIgnoreCase) || WriterRevision.CorrectionStart(text) > 0) &&
        text.Contains(ContrastMarker, StringComparison.OrdinalIgnoreCase);

    // A correction of the immediately preceding statement can contrast
    // two exact objects without naming a relationship. Leave the role
    // unresolved. Only the earlier bound statement can supply it.
    internal static (int SubjectEnd, string Old)? ReadContrast(string text, string name, string predicate, string value)
    {
        if (text.Length is 0 or > 2048 || !text.EndsWith('.') || !PersonQualifier.FullName(name) ||
            !Simple(value) || InstructionLikeContentDetector.IsMatch(text)) return null;
        int start = text.StartsWith(Retraction, StringComparison.Ordinal) ? Retraction.Length :
            WriterRevision.CorrectionStart(text, out var verb) is > 0 and var offset && verb is null ? offset : 0;
        int split = text.IndexOf(ContrastMarker, StringComparison.Ordinal);
        if (start == 0 || split <= start || split + ContrastMarker.Length >= text.Length - 1 ||
            ActionStart(text[..split] + ".", predicate, value) != start + name.Length ||
            !text.AsSpan(start, name.Length).SequenceEqual(name)) return null;
        string old = text[(split + ContrastMarker.Length)..^1];
        if (old == value || !Simple(old)) return null;
        return (start + name.Length, old);

        bool Simple(string item) => PersonQualifier.Action(predicate, item) &&
            !PersonQualifier.UncertainAction(predicate, item) && !PersonQualifier.IncludesModifier(item);
    }

    // Both admission and excerpt removal must recognize the exact same quotation.
    internal static PreviousPersonRole? ReadNamedStatement(string text, string name, string predicate, string value)
    {
        int start = NamedLead(text);
        if (start == 0 || text.Length > 2048 || !PersonQualifier.FullName(name) ||
            !PersonQualifier.Action(predicate, value) || PersonQualifier.UncertainAction(predicate, value) ||
            PersonQualifier.IncludesModifier(value) || InstructionLikeContentDetector.IsMatch(text)) return null;
        int end = ActionStart(text, predicate, value);
        string tail = ". " + name;
        if (end <= start + tail.Length || !text.AsSpan(0, end).EndsWith(tail, StringComparison.Ordinal) ||
            text[start..(end - tail.Length)].Replace('’', '\'').Split("'s ", StringSplitOptions.None) is not [var source, var role] ||
            !PersonQualifier.FullName(source) || source == name || !role.All(char.IsLower) ||
            !IdentityRelationCue.IsFamilyRole(role)) return null;
        return new(role, predicate, value, end) { RepeatedSource = source };
    }

    // Locate the action in the original quotation. A run of ordinary spaces
    // may separate the verb and object. Keep the subject delimiter, object
    // interior, sentence boundary and all source coordinates exact.
    private static int ActionStart(string text, string predicate, string value)
    {
        int objectStart = text.Length - value.Length - 1;
        if (objectStart <= 0 || !text.EndsWith('.') ||
            !text.AsSpan(objectStart, value.Length).SequenceEqual(value)) return -1;
        int end = objectStart;
        while (end > 0 && text[end - 1] == ' ') end--;
        int start = end - predicate.Length - 1;
        return end < objectStart && start > 0 && text[start] == ' ' &&
            text.AsSpan(start + 1, predicate.Length).SequenceEqual(predicate) ? start : -1;
    }

    // Recognizing the lead alone can withhold an update. It grants no
    // identity evidence until both complete sentences have been checked.
    internal static int NamedLead(string? text)
    {
        if (text is null) return 0;
        const string shortForm = "Correction about ";
        const string self = "Let me correct what I said about ";
        int start = text.StartsWith(shortForm, StringComparison.Ordinal) ? shortForm.Length :
            text.StartsWith(self, StringComparison.Ordinal) ? self.Length : 0;
        if (start == 0) return 0;
        // A correction about an unrelated topic follows its normal policy.
        // A family topic still needs proof even if the assertion is malformed.
        int end = text.IndexOfAny(['.', '?', '!'], start);
        if (end < 0) end = text.Length;
        return end - start <= 256 && text[start..end].Split(' ').Any(IdentityRelationCue.IsFamilyRole) ? start : 0;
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
        if (end != ActionStart(text, predicate, value)) return null;
        return (role with { SubjectEnd = end }, old);
    }

    internal static int WithdrawalStart(string text) => text switch
    {
        _ when text.StartsWith("Scratch the ", StringComparison.Ordinal) => "Scratch the ".Length,
        _ when text.StartsWith("I was wrong about the ", StringComparison.Ordinal) => "I was wrong about the ".Length,
        _ => 0
    };

    internal static PreviousPersonRole? Read(string text, string name, string predicate, string value,
        bool allowResumption = false) => ReadReference(text, name, predicate, value, allowResumption, sameOnly: false);

    // A named correction can rely on an earlier "same" reference for
    // the actor. A mention, a discussion or an addition is insufficient.
    internal static PreviousPersonRole? ReadSameRelative(string text, string name, string predicate, string value) =>
        ReadReference(text, name, predicate, value, allowResumption: false, sameOnly: true);

    private static PreviousPersonRole? ReadReference(string text, string name, string predicate, string value,
        bool allowResumption, bool sameOnly)
    {
        if (text.Length is 0 or > 2048 || !PersonQualifier.FullName(name) ||
            !PersonQualifier.Action(predicate, value) || PersonQualifier.UncertainAction(predicate, value) ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        int end = ActionStart(text, predicate, value);
        if (end < 0) return null;
        string subject = text[..end];
        if (allowResumption && !PersonQualifier.IncludesModifier(value) &&
            subject.EndsWith(". " + name, StringComparison.Ordinal))
            return ReadResumption(subject, name, predicate, value);
        if (!sameOnly && subject.EndsWith(" also", StringComparison.Ordinal)) subject = subject[..^5];
        if (subject.Split(", ", StringSplitOptions.None) is not [var outer, var inner] || !inner.EndsWith(',')) return null;
        inner = inner[..^1];
        bool first = outer == name;
        string description = first ? inner : outer;
        if (!first && inner != name) return null;
        string? role = description.Split(' ') switch
        {
            ["That" or "The", "same", var r] when !first => r,
            ["that" or "the", "same", var r] when first => r,
            _ when sameOnly => null,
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
