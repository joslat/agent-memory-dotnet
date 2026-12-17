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

/// <summary>One quoted statement giving a role and its actions to the same new person.</summary>
internal static class QuotedRoleHolder
{
    internal const int MaxFacts = 5;

    internal static ExtractedEntity? Find(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<ExtractedEntity> mentions, double minimumConfidence, IdentityDecisionWrite? origin = null)
    {
        if (mentions is not [{ Type: "PERSON" } source] || facts.Count is < 2 or > MaxFacts || text.Length is 0 or > 2048 ||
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
        if (facts.Where(f => f.Subject == source.Name).ToArray() is not [var role]) return null;
        var actions = facts.Where(f => f.Subject != source.Name).ToArray();
        var name = role.Object;
        if (!IdentityRelationCue.IsPersonalRole(role.Predicate) ||
            !FullName(name) || InstitutionName(name) || actions.Any(d => d.Subject != name) ||
            !OccursOnce(text, name) || !OccursOnce(text, source.Name) ||
            source.Aliases.Append(source.Name).Any(s => PersonMentions.Key(s) == PersonMentions.Key(name))) return null;

        // All operations must account for the entire assertion. In particular,
        // two separate occurrences of the name can refer to different people.
        if (!facts.All(Whole))
        {
            if (origin?.Decision.Status != IdentityDecisionKind.Confirmed || actions.Length != 1 ||
                !SharedMention(text, source.Name, name, role, actions[0])) return null;
        }
        var statement = text.Trim().Replace('’', '\'');
        if (statement.EndsWith('.')) statement = statement[..^1];
        if (ActorPhrase(statement, actions) is not { } phrase ||
            !NamesActor(phrase, source.Name, role.Predicate, name)) return null;

        return new ExtractedEntity
        {
            Name = name, Type = "PERSON",
            Confidence = Math.Min(source.Confidence, facts.Min(f => f.Confidence))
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

    // Title case alone also accepts clinics, schools and other providers.
    // A role is insufficient evidence to turn an institution into a person.
    internal static bool InstitutionName(string name) =>
        name.Split(' ')[^1].ToLowerInvariant() is
            "academy" or "school" or "university" or "college" or "institute" or "foundation" or
            "clinic" or "hospital" or "practice" or "centre" or "center" or "association" or
            "agency" or "group" or "partners" or "associates" or "services" or "company" or
            "corporation" or "corp" or "inc" or "llc" or "ltd";

    // Work back from the end of the assertion, so writer order is irrelevant.
    // Require each literal predicate and object exactly once and an explicit
    // conjunction before the final action. Never skip words between actions.
    private static string? ActorPhrase(string statement, ExtractedFact[] actions)
    {
        var pending = new List<string>(actions.Length);
        var verbs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var detail in actions)
        {
            var verb = detail.Predicate;
            if (verb.Length < 3 || !verb.All(char.IsLower) || !verb.EndsWith('s') ||
                verb is "does" or "was" or "has" or "seems" || !verbs.Add(verb) ||
                string.IsNullOrWhiteSpace(detail.Object) ||
                !detail.Object.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-')) return null;
            if (actions.Length > 1 && !SimpleObject(detail.Object)) return null;
            // A single operation may contain the rest of a conditional or
            // an alternative in its object. It cannot prove a definite action.
            if (actions.Length == 1 && detail.Object.Split(' ').Any(word => word.ToLowerInvariant() is
                "if" or "unless" or "either" or "or" or "nor" or "neither" or "but" or "not" or "never")) return null;
            pending.Add($" {verb} {detail.Object}");
        }
        while (pending.Count > 0)
        {
            if (pending.Where(s => statement.EndsWith(s, StringComparison.Ordinal)).ToArray() is not [var suffix])
                return null;
            statement = statement[..^suffix.Length];
            pending.Remove(suffix);
            if (pending.Count == 0) break;
            if (statement.EndsWith(" and", StringComparison.Ordinal))
            {
                statement = statement[..^4];
                if (pending.Count > 1 && statement.EndsWith(',')) statement = statement[..^1];
            }
            else if (pending.Count < actions.Length - 1 && statement.EndsWith(',')) statement = statement[..^1];
            else return null;
        }
        return statement;
    }

    // For a coordinated list accept only a short lower-case object, optionally
    // introduced by an article. A relative clause can switch actor unnoticed,
    // and a prepositional fragment can turn a plural noun into a supposed verb.
    internal static bool SimpleObject(string value)
    {
        var words = value.Split(' ');
        var start = words[0] is "a" or "an" or "the" ? 1 : 0;
        if (words.Length - start is < 1 or > 2) return false;
        for (var i = start; i < words.Length; i++)
        {
            var word = words[i];
            if (word.Length < 2 || !word.All(char.IsLower) ||
                word is "an" or "the" or "and" or "or" or "but" or "nor" or "not" or "no" or "never" or
                    "who" or "whom" or "whose" or "which" or "that" or "while" or "when" or "if" or
                    "he" or "she" or "it" or "they" or "we" or "you" or "someone" or "anyone" or
                    "to" or "of" or "on" or "at" or "in" or "for" or "with" or "from" or "by" or "as" or
                    "without" or "before" or "after" or "during" or "until" or "since") return false;
        }
        return true;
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
    internal static bool NamesActor(string phrase, string source, string role, string holder)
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
        if (antecedent == $"{possessive} is {holder}" ||
            antecedent == $"The {role} of {source} is {holder}") return true;
        var article = "aeiou".Contains(role[0]) ? "an" : "a";
        var introduction = $"{source} has {article} {role}";
        return antecedent == $"{introduction}, {holder}" || antecedent == $"{introduction} named {holder}" ||
            antecedent == $"{introduction} called {holder}";
    }
}
