using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

/// <summary>Store support for checking the source and both names inside the ingestion transaction.</summary>
internal interface IQuotedRoleHolderStore
{
    Task<bool> CanObserveAsync(string ownerId, string messageId, string text, string source, string holder,
        CancellationToken cancellationToken = default);
}

/// <summary>One quoted statement giving a role and an action to the same new person.</summary>
internal static class QuotedRoleHolder
{
    internal static ExtractedEntity? Find(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimumConfidence)
    {
        if (mentions is not [{ Type: "PERSON", Reference: null } source] || facts.Count != 2 || text.Length is 0 or > 2048 ||
            !FullName(source.Name) || source.Confidence < minimumConfidence || !facts.All(Supported)) return null;
        var (role, detail) = facts[0].Subject == source.Name ? (facts[0], facts[1]) : (facts[1], facts[0]);
        var name = role.Object;
        if (role.Subject != source.Name || !IdentityRelationCue.IsPersonalRole(role.Predicate) ||
            !FullName(name) || detail.Subject != name || !OccursOnce(text, name) || !OccursOnce(text, source.Name) ||
            source.Aliases.Append(source.Name).Any(s => PersonMentions.Key(s) == PersonMentions.Key(name))) return null;

        // Both operations must account for the entire assertion. In particular,
        // two separate occurrences of the name can refer to different people.
        var action = detail.Predicate;
        if (action.Length < 3 || !action.All(char.IsLower) || !action.EndsWith('s') ||
            action is "does" or "was" or "has" or "seems" ||
            !detail.Object.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-')) return null;
        var subject = $"{source.Name}'s {role.Predicate}";
        var claim = $"{action} {detail.Object}";
        var statement = text.Trim().Replace('’', '\'');
        if (statement.EndsWith('.')) statement = statement[..^1];
        if (statement != $"{subject}, {name}, {claim}" && statement != $"{name}, {subject}, {claim}" &&
            statement != $"{subject} {name} {claim}" && statement != $"{subject} is {name}, who {claim}") return null;

        return new ExtractedEntity
        {
            Name = name, Type = "PERSON",
            Confidence = Math.Min(source.Confidence, Math.Min(role.Confidence, detail.Confidence))
        };

        bool Supported(ExtractedFact fact) => fact.Confidence >= minimumConfidence &&
            fact.SourceQuoteStart == 0 && fact.SourceQuoteEnd is int end && end <= text.Length &&
            end >= text.TrimEnd().Length && fact.Replaces is null && fact.ReplacesId is null &&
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
}
