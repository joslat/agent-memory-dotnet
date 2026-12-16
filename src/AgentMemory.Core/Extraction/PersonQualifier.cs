using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

internal interface IQualifiedPersonStore
{
    Task<IdentityDecision> SaveQualifiedPersonAsync(IdentityDecisionWrite request, PersonQualifier cue, string ownerId,
        CancellationToken cancellationToken = default);
}

/// <summary>A proposed earlier action. Only the store can establish that it belongs to the candidate.</summary>
internal sealed record PersonQualifier(string Predicate, string Value, int RemainingBytes)
{
    // The writer can absorb a sentence opener or a capitalized negation
    // into a proposed name. Matching that same proposal in the graph cannot
    // turn the surrounding sentence into an assertion.
    private static bool FullName(string name) => name.Split(' ') is { Length: >= 2 and <= 4 } words &&
        words.All(w => w.Length >= 2 && char.IsUpper(w[0]) && w.All(char.IsLetter) &&
            w.ToLowerInvariant() is not ("no" or "not" or "never" or "neither" or "nor" or "if" or "unless" or
                "could" or "would" or "might" or "should" or "suppose" or "assuming" or "imagine" or "pretend" or
                "say" or "maybe" or "perhaps" or "consider" or "apparently" or "allegedly" or "reportedly" or
                "possibly" or "hypothetically" or "when" or "another"));

    // A literal substring can be quoted, disclaimed or hypothetical.
    // Account for the entire message. The store separately proves any
    // introduction against the two people bound in this exact observation.
    internal static bool Supports(string text, string name, string predicate, string value) =>
        TryPriorAssertion(text, name, predicate, value, out _);

    internal static bool TryPriorAssertion(string text, string name, string predicate, string value,
        out (string Source, string Role)? introduction)
    {
        introduction = null;
        if (text.Length is 0 or > 2048 || !FullName(name) || InstructionLikeContentDetector.IsMatch(text)) return false;
        var assertion = $"{name} {predicate} {value}";
        var body = text.EndsWith('.') ? text[..^1] : text;
        if (body == assertion) return true;
        int split = body.IndexOf('.');
        if (split < 0)
        {
            introduction = SharedActor(body, name, predicate, value);
            return introduction is not null;
        }
        if (split <= 0 || split + 1 >= body.Length || !char.IsWhiteSpace(body[split + 1]) ||
            body.IndexOf('.', split + 1) >= 0) return false;
        var first = body[..split];
        var second = body[(split + 1)..].TrimStart();
        var other = first == assertion ? second : second == assertion ? first : null;
        if (other is null) return false;
        var prefix = $"{name} is ";
        var suffix = $" is {name}";
        bool inverse = other.StartsWith(prefix, StringComparison.Ordinal);
        var relation = inverse ? other[prefix.Length..] :
            other.EndsWith(suffix, StringComparison.Ordinal) ? other[..^suffix.Length] : null;
        if (relation is null) return false;

        string source, role;
        if (relation.Replace('’', '\'').Split("'s ", StringSplitOptions.None) is [var owner, var possessive])
            (source, role) = (owner, possessive);
        else if (relation.StartsWith(inverse ? "the " : "The ", StringComparison.Ordinal) &&
                 relation[4..].Split(" of ", StringSplitOptions.None) is [var label, var person])
            (source, role) = (person, label);
        else return false;
        if (!FullName(source) || source == name || IdentityRelationCue.Relation(role) is null)
            return false;
        introduction = (source, role);
        return true;
    }

    // Both facts share a single mention. Use the same actor grammar as
    // capture, then require the actual relationship and both live bindings.
    private static (string Source, string Role)? SharedActor(string body, string name, string predicate, string value)
    {
        var action = $" {predicate} {value}";
        if (!Action(predicate, value) || !body.EndsWith(action, StringComparison.Ordinal)) return null;
        var phrase = body[..^action.Length].Replace('’', '\'');
        int index = phrase.IndexOf(name, StringComparison.Ordinal);
        if (index < 0 || index != phrase.LastIndexOf(name, StringComparison.OrdinalIgnoreCase)) return null;

        // These tokens only nominate the other endpoint and the role.
        // NamesActor must account for the complete original phrase, including
        // punctuation, direction and the antecedent of a relative clause.
        var tokens = phrase.Remove(index, name.Length).Replace("'s ", " ", StringComparison.Ordinal)
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var source = string.Join(' ', tokens.Where(w => char.IsUpper(w[0])));
        if (!FullName(source) || name.Contains(source, StringComparison.OrdinalIgnoreCase) ||
            source.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            tokens.Where(w => char.IsLower(w[0]) && IdentityRelationCue.Relation(w) is not null).ToArray()
                is not [var role]) return null;
        return QuotedRoleHolder.NamesActor(phrase, source, role, name) ? (source, role) : null;
    }

    internal static PersonQualifier? Find(ExtractionStageResult extraction, IdentityDecisionWrite request,
        string ownerId, int maxBytes)
    {
        var d = request.Decision;
        if (extraction is not { Path: ExtractionPath.Writer, WrittenByWriter: true, IdentityPlans.Count: 1,
                RawEntities: [{ Type: "PERSON", Reference: null, Aliases.Count: 0, Attributes.Count: 0 } person],
                RawFacts: [var detail], FilteredFacts: [var selected], SourceMessageIds: [var root],
                RawRelationships.Count: 0, RawPreferences.Count: 0, IdentityIncludeSharedSources: false } ||
            detail != selected || detail.Subject != person.Name || detail.Replaces is not null || detail.ReplacesId is not null ||
            detail.ValidFrom is not null || detail.ValidUntil is not null || detail.OccurredOn is not null ||
            request.IncludeShared || request.ExpectedCandidates.Any(c => !c.EvidenceComplete) ||
            d is not { Status: IdentityDecisionKind.Pending, ContextualEvidence: null, PendingEntityIds: [var id],
                Policy: { AllowContextualConfirmation: true, JoinSoleExactNameCandidate: false },
                Context: { SourceMessageIds: [var message], Sources: [var current] } } ||
            request.ExpectedCandidates.SingleOrDefault(c => c.Entity.EntityId == id) is not { } candidate ||
            candidate.Entity.OwnerId != ownerId || candidate.Entity.Name != person.Name ||
            candidate.Entity.Type != "PERSON" || d.Observation.Name != person.Name || message != root || current.SourceId != root ||
            d.Diagnostics.Any(reason => reason != "embedding_unavailable") || IdentityPolicy.IntroducesNamesake(person, d.Context) ||
            detail.SourceQuoteStart != 0 || detail.SourceQuoteEnd != current.Text.Length) return null;
        return Parse(current.Text, detail, maxBytes);
    }

    internal static PersonQualifier? Parse(string text, ExtractedFact detail, int maxBytes)
    {
        if (Statement(text, detail.Subject, detail.Predicate, detail.Object) is not { } parsed) return null;
        var remaining = maxBytes - Encoding.UTF8.GetByteCount(text);
        return remaining > 0 ? new(parsed.Verb, parsed.Value, remaining) : null;
    }

    // Both identity and message excerpts require the qualifier to describe
    // exactly the subject of the main assertion. Keep the original text boundary.
    internal static (string Verb, string Value, int SubjectEnd)? Statement(
        string text, string name, string predicate, string obj)
    {
        if (text.Length is 0 or > 2048 || !FullName(name) ||
            !Action(predicate, obj) || InstructionLikeContentDetector.IsMatch(text)) return null;

        var statement = text.EndsWith('.') ? text[..^1] : text;
        var suffix = $" {predicate} {obj}";
        if (!statement.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var subject = statement[..^suffix.Length];
        if (subject.EndsWith(" also", StringComparison.Ordinal)) subject = subject[..^5];
        else if (subject.EndsWith(" now", StringComparison.Ordinal)) subject = subject[..^4];

        var prior = Description(subject, name);
        if (prior is null || prior.Split(' ', 2) is not [var verb, var value] ||
            verb == predicate || !Action(verb, value)) return null;
        return (verb, value, subject.Length);
    }

    // Separate the identification from the main assertion. The same
    // boundary lets recall omit the action without editing the description.
    private static string? Description(string phrase, string name)
    {
        // Keep the description and name within one grammatical subject.
        // A later pronoun can refer to the object of the earlier activity.
        return Between(phrase, name + ", who ", ",") ??
            Between(phrase, name + ", the one who ", ",") ??
            Between(phrase, name + ", the person who ", ",") ??
            Between(phrase, name + " who ", "") ?? Between(phrase, "The " + name + " who ", "") ??
            Between(phrase, "The same " + name + " who ", "") ??
            Between(phrase, name + " (the one who ", ")") ?? Between(phrase, name + " (who ", ")") ??
            Between(phrase, "The one who ", ", " + name + ",") ??
            Between(phrase, "The person who ", ", " + name + ",");

        static string? Between(string text, string prefix, string suffix) =>
            text.Length > prefix.Length + suffix.Length && text.StartsWith(prefix, StringComparison.Ordinal) &&
            text.EndsWith(suffix, StringComparison.Ordinal) ? text[prefix.Length..^suffix.Length] : null;
    }

    private static bool Action(string verb, string value) =>
        verb.Length >= 3 && verb.All(char.IsLower) && verb.EndsWith('s') &&
        verb is not ("does" or "was" or "has" or "seems" or "perhaps" or "sometimes" or "always") &&
        QuotedRoleHolder.SimpleObject(value) && !value.Split(' ').Any(w => w is "unless" or "neither" or "either" or "maybe");
}
