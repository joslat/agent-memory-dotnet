using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>Store support for checking the source and both names inside the ingestion transaction.</summary>
internal interface IQuotedPersonStore
{
    Task<bool> CanObserveAsync(string ownerId, string messageId, string text, string source, string holder, string? sourceId,
        CancellationToken cancellationToken = default);
    Task<bool> CanDistinguishAsync(string ownerId, string messageId, string text, string name, string existingId,
        CancellationToken cancellationToken = default);
}

/// <summary>One quoted statement giving a role and an action to the same new person.</summary>
internal static class QuotedRoleHolder
{
    internal static ExtractedEntity? Find(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimumConfidence, IdentityDecisionWrite? origin = null)
    {
        if (mentions is not [{ Type: "PERSON" } source] || facts.Count != 2 || text.Length is 0 or > 2048 ||
            !FullName(source.Name) || source.Confidence < minimumConfidence || !facts.All(Current)) return null;
        if (origin?.Decision.Status == IdentityDecisionKind.Confirmed)
        {
            // A role is not evidence that the source is the person seen before.
            // Require a separate, accepted reference to the exact owned name.
            if (source.Reference is not { Offered: false, Gated: false } reference ||
                reference.EntityId != origin.Decision.ConfirmedEntityId || reference.Quote != source.Name ||
                !origin.Decision.Diagnostics.Contains("writer_reference_confirmed") ||
                !origin.ExpectedCandidates.Any(c => c.Entity.EntityId == reference.EntityId &&
                    c.Entity.OwnerId == origin.Decision.Observation.OwnerId && c.Entity.Name == source.Name &&
                    string.Equals(c.Entity.Type, "PERSON", StringComparison.OrdinalIgnoreCase))) return null;
        }
        else if (source.Reference is not null || origin is { Decision.Status: not IdentityDecisionKind.New }) return null;
        var (role, detail) = facts[0].Subject == source.Name ? (facts[0], facts[1]) : (facts[1], facts[0]);
        var name = role.Object;
        if (role.Subject != source.Name || !IdentityRelationCue.IsPersonalRole(role.Predicate) ||
            !FullName(name) || detail.Subject != name || !OccursOnce(text, name) || !OccursOnce(text, source.Name) ||
            source.Aliases.Append(source.Name).Any(s => PersonMentions.Key(s) == PersonMentions.Key(name))) return null;

        // Both operations must account for the entire assertion. In particular,
        // two separate occurrences of the name can refer to different people.
        if (!Whole(role) || !Whole(detail))
        {
            if (origin?.Decision.Status != IdentityDecisionKind.Confirmed ||
                !SharedMention(text, source.Name, name, role, detail)) return null;
        }
        var action = detail.Predicate;
        if (action.Length < 3 || !action.All(char.IsLower) || !action.EndsWith('s') ||
            action is "does" or "was" or "has" or "seems" ||
            !detail.Object.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-')) return null;
        var statement = text.Trim().Replace('’', '\'');
        if (statement.EndsWith('.')) statement = statement[..^1];
        var claim = $" {action} {detail.Object}";
        if (!statement.EndsWith(claim, StringComparison.Ordinal) ||
            !NamesActor(statement[..^claim.Length], source.Name, role.Predicate, name)) return null;

        return new ExtractedEntity
        {
            Name = name, Type = "PERSON",
            Confidence = Math.Min(source.Confidence, Math.Min(role.Confidence, detail.Confidence))
        };

        bool Whole(ExtractedFact fact) => fact.SourceQuoteStart == 0 &&
            fact.SourceQuoteEnd is int end && end <= text.Length && end >= text.TrimEnd().Length;

        bool Current(ExtractedFact fact) => fact.Confidence >= minimumConfidence &&
            fact.Replaces is null && fact.ReplacesId is null &&
            fact.ValidFrom is null && fact.ValidUntil is null && fact.OccurredOn is null;

        static bool FullName(string value) => value.Split(' ') is { Length: >= 2 and <= 4 } words &&
            words.All(word => word.Length >= 2 && char.IsUpper(word[0]) && word.All(char.IsLetter));

        static bool OccursOnce(string message, string name)
        {
            var canonical = MemoryTripleCanonicalizer.CanonicalValue(message);
            var key = MemoryTripleCanonicalizer.CanonicalValue(name);
            var first = canonical.IndexOf(key, StringComparison.Ordinal);
            return first >= 0 && first == canonical.LastIndexOf(key, StringComparison.Ordinal);
        }
    }

    // Two shorter quotes can share one physical mention. The complete grammar
    // check below still has to support the role direction and action literally.
    private static bool SharedMention(string text, string source, string name, ExtractedFact role, ExtractedFact detail)
    {
        var start = text.IndexOf(name, StringComparison.Ordinal);
        var sourceStart = text.IndexOf(source, StringComparison.Ordinal);
        return sourceStart >= 0 && start > sourceStart + source.Length &&
            role.SourceQuoteStart == 0 && role.SourceQuoteEnd == start + name.Length &&
            detail.SourceQuoteStart == start && detail.SourceQuoteEnd is int end &&
            end >= text.TrimEnd().Length && end <= text.Length;
    }

    // Keep the direction of the role and the subject of the action explicit.
    // In "B is the brother of A, who ..." the relative clause may describe A.
    // Only coordination with B as the grammatical subject works in that order.
    private static bool NamesActor(string phrase, string source, string role, string holder)
    {
        var possessive = $"{source}'s {role}";
        if (phrase == $"{possessive}, {holder}," || phrase == $"{holder}, {possessive}," ||
            phrase == $"{possessive} {holder}") return true;

        if (phrase.EndsWith(" and", StringComparison.Ordinal))
        {
            var statement = phrase[..^4];
            return statement == $"{holder} is {possessive}" || statement == $"{holder} is the {role} of {source}";
        }

        if (!phrase.EndsWith(" who", StringComparison.Ordinal)) return false;
        var antecedent = phrase[..^4];
        if (antecedent.EndsWith(',')) antecedent = antecedent[..^1];
        if (antecedent == $"{possessive} is {holder}") return true;
        var article = "aeiou".Contains(role[0]) ? "an" : "a";
        var introduction = $"{source} has {article} {role}";
        return antecedent == $"{introduction}, {holder}" || antecedent == $"{introduction} named {holder}" ||
            antecedent == $"{introduction} called {holder}";
    }
}
