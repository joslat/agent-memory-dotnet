using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

// Only the writer the host actually selected can delegate this operation.
internal interface IFamilyDeclarationWriter
{
    bool ReadFamilyDeclarations { get; }
}

// The operation must either replay an intact receipt or bind both new
// people. Keep the intent even if candidate lookup declines the proposal.
internal sealed record SourceFamilyDeclaration(string Owner, string Root, string Text, ExtractedFact Role)
{
    internal bool Matches(ExtractionStageResult input, PreparedEmbeddings prepared, string? owner) =>
        Owner == owner && input is { SourceMessageIds: [var root], WrittenByWriter: true, WriterFallbackReason: null,
            IdentityIncludeSharedSources: false, RawEntities.Count: 0, RawFacts: [var raw], FilteredFacts: [var filtered],
            RawPreferences.Count: 0, RawRelationships.Count: 0, FilteredPreferences.Count: 0, FilteredRelationships.Count: 0,
            ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0, IdentityPlans.Count: 0, QuotedHolder: null,
            DistinctPerson: null, Outcomes.Count: 0 } &&
        root == Root && input.SourceText == Text && raw == Role && filtered == Role &&
        prepared is { Entities.Count: 0, Preferences.Count: 0, Outcomes.Count: 0,
            Facts: [{ Item: var item, AdditionalClosings.Count: 0 }] } && item == Role;

    internal static SourceFamilyDeclaration? Read(Message message, string owner)
    {
        if (message is not { Content: { Length: > 0 and <= 2048 } text, Role: "user", ToolCallIds.Count: 0,
            InvalidatedAtUtc: null } || string.IsNullOrWhiteSpace(message.MessageId) ||
            string.IsNullOrWhiteSpace(owner) || !text.EndsWith('.')) return null;
        var tokens = text[..^1].Split(' ');
        if (tokens.Length is < 6 or > 16) return null;
        var roles = tokens.Where(IdentityRelationCue.IsFamilyRole).Distinct(StringComparer.Ordinal).ToArray();
        if (roles.Length != 1) return null;
        HashSet<string> names = new(StringComparer.Ordinal);
        for (int i = 0; i < tokens.Length; i++)
            for (int count = 2; count <= 4 && i + count <= tokens.Length; count++)
            {
                var name = string.Join(" ", tokens, i, count);
                if (name.EndsWith("'s", StringComparison.Ordinal) || name.EndsWith("’s", StringComparison.Ordinal))
                    name = name[..^2];
                if (PersonQualifier.FullName(name)) names.Add(name);
            }
        ExtractedFact? proposal = null;
        foreach (var source in names)
            foreach (var holder in names)
            {
                if (holder == source || !PersonQualifier.DeclaresFamily(text, source, roles[0], holder)) continue;
                var candidate = new ExtractedFact
                {
                    Subject = source, Predicate = roles[0], Object = holder, SourceRole = "user", SourceTurn = 1,
                    SourceQuoteStart = 0, SourceQuoteEnd = text.Length, Confidence = 1
                };
                if (FamilyIntroduction.Find(text, [candidate], [], 1, declaration: true) is null) continue;
                if (proposal is not null) return null;
                proposal = candidate;
            }
        return proposal is null ? null : new(owner, message.MessageId, text, proposal);
    }
}
