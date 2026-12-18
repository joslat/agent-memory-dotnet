using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

// A review authorizes one identity. It makes no claim about the verb or
// about a second person mentioned in the same statement.
internal static class ReviewedPersonAction
{
    internal static bool Supports(IdentityDecision actor, Fact fact, string liveText, bool grouped) =>
        actor.LatestReview is { Action: IdentityReviewAction.Confirm } review &&
        review.Version == actor.Version && review.CandidateEntityId == actor.ConfirmedEntityId &&
        SupportsAssertion(actor, fact, liveText, grouped);

    internal static bool SupportsAssertion(IdentityDecision actor, Fact fact, string liveText, bool grouped) =>
        actor.Observation.Name == fact.Subject && fact.SourceMessageIds is [var root] &&
        PersonQualifier.CurrentStatement(actor.Context) is { } source && source.SourceId == root && source.Text == liveText &&
        SourceQuoteMetadata.MatchesRange(fact.Metadata, 0, source.Text.Length) &&
        Asserts(source.Text, fact.Subject, fact.Predicate, fact.Object, grouped);

    // This form can only be used as the second member of a verified pair.
    // Never admit "also" as an independent answer or a correction.
    internal static bool Asserts(string text, string name, string predicate, string value, bool grouped, bool addition = false)
    {
        if (text.Length is 0 or > 2048 || !PersonQualifier.FullName(name) ||
            !PersonQualifier.Action(predicate, value) || InstructionLikeContentDetector.IsMatch(text) ||
            PersonMentions.UncertainReference(text, name) || PersonMentions.IntroducesNamesake(text, name)) return false;
        string action = $" {predicate} {value}.";
        if (!text.EndsWith(action, StringComparison.Ordinal) ||
            text.IndexOf(action, StringComparison.Ordinal) != text.Length - action.Length) return false;
        string subject = text[..^action.Length];
        if (addition) return grouped && subject == name + " also";
        if (subject == name) return true;

        // A separate sentence can retain an existing narrow answer. It
        // cannot supply new evidence for a group of activities.
        if (!grouped && subject.EndsWith(" " + name, StringComparison.Ordinal))
            return ReferenceLead(subject[..^(name.Length + 1)], name);

        // A paired aside may describe the subject but cannot supply the
        // subject. Require the complete action outside the closing delimiter.
        if (!subject.StartsWith(name, StringComparison.Ordinal)) return false;
        string rest = subject[name.Length..];
        string? aside = Between(", ", ",") ?? Between(" (", ")") ??
            Between(" — ", " —") ?? Between(" – ", " –") ?? Between("—", "—") ?? Between("–", "–");
        if (aside is null || aside.Length > 128 ||
            aside.Any(c => !char.IsLetter(c) && c != ' ') || aside.Contains(name, StringComparison.OrdinalIgnoreCase))
            return false;
        string[] words = aside.Split(' ');
        if (words.Length is < 2 or > 16 || words.Any(w => w.Length == 0) ||
            words[0] is not ("a" or "an" or "the" or "who" or "whose")) return false;
        if (words[0] is "a" or "an" or "the" && words.Any(w => w != "I" && !w.All(char.IsLower))) return false;
        return !words.Any(w => w.ToLowerInvariant() is "another" or "other" or "either" or "or" or "and" or
            "except" or "instead" or "but" or "rather" or "unless" or "alongside" or "fictional" or "imaginary" or
            "alleged" or "purported" or "possible");

        string? Between(string open, string close) =>
            rest.Length > open.Length + close.Length && rest.StartsWith(open, StringComparison.Ordinal) &&
            rest.EndsWith(close, StringComparison.Ordinal) ? rest[open.Length..^close.Length] : null;
    }

    // The lead can refer back to a person. It must not frame the following
    // assertion as a quote, a hypothetical or a retraction.
    private static bool ReferenceLead(string lead, string name)
    {
        if (lead.Length is < 2 or > 192 || lead[..^1].Any(c => !char.IsLetter(c) && c != ' ')) return false;
        if (lead.EndsWith('?') &&
            lead[..^1].Split(' ') is ["Remember", "that" or "the", var role, "of", .. var owner])
            return IdentityRelationCue.IsPersonalRole(role) && PersonQualifier.FullName(string.Join(' ', owner));
        if (!lead.EndsWith('.') || !lead.Contains(name, StringComparison.Ordinal)) return false;
        return lead[..^1].Replace(name, "#", StringComparison.Ordinal).Split(' ') is
            ["I" or "We", "mean" or "meant", "the", "same", "#", .. var tail] &&
            tail is [] or ["I" or "we", "mentioned" or "described", "earlier" or "before"];
    }
}
