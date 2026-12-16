using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

internal sealed partial class IdentityIngestion
{
    internal bool RetainDistinctPersonMentions => _configuration.RetainDistinctPersonMentions &&
        _repository is IQuotedPersonStore && _hostContext is null &&
        !_configuration.PolicyFor("PERSON").JoinSoleExactNameCandidate;

    // The writer can omit a mention completely when the name is described by a role.
    // The user's own words, rather than a rejected pointer, are the evidence for review.
    internal static ExtractedEntity? FindDistinctPerson(string text, IReadOnlyList<ExtractedFact> facts,
        IReadOnlyList<IdentityDecisionWrite> plans)
    {
        if (text.Length is 0 or > 2048) return null;
        ExtractedEntity? found = null;
        foreach (var fact in facts)
        {
            if (fact.SourceQuoteStart is not int start || fact.SourceQuoteEnd is not int end ||
                start < 0 || end <= start || end > text.Length || fact.ValidUntil is not null ||
                fact.ValidFrom is not null || fact.OccurredOn is not null) continue;
            var quote = text[start..end];
            foreach (var name in new[] { fact.Subject, fact.Object })
            {
                if (name.Length is < 5 or > 120 || name.Split(' ') is not { Length: >= 2 and <= 4 } parts ||
                    !parts.All(p => p.Length >= 2 && char.IsUpper(p[0]) && p.All(char.IsLetter)) ||
                    !quote.Contains(name, StringComparison.Ordinal) || !PersonMentions.IntroducesNamesake(quote, name) ||
                    plans.Any(p => PersonMentions.Key(p.Decision.Observation.Name) == PersonMentions.Key(name))) continue;
                if (found is not null && found.Name != name) return null;
                found = new ExtractedEntity { Name = name, Type = "PERSON", Confidence = fact.Confidence };
            }
        }
        return found;
    }

    internal static bool IsDistinctProposal(IdentityDecisionWrite plan, string name, string owner) =>
        !plan.IncludeShared && plan.Decision is
        {
            Status: IdentityDecisionKind.Pending, PendingEntityIds: [var previous], ContextualEvidence: null,
            Observation: { Type: "PERSON" } proposed
        } && proposed.Name == name && proposed.OwnerId == owner &&
        !plan.Decision.Diagnostics.Contains("exact_lookup_incomplete") &&
        !plan.Decision.Diagnostics.Contains("identity_sources_omitted_budget") &&
        plan.ExpectedCandidates.Any(c => c.Entity.EntityId == previous && c.Entity.OwnerId == owner &&
            c.Entity.Name == name && string.Equals(c.Entity.Type, "PERSON", StringComparison.OrdinalIgnoreCase));

    internal async Task<ExtractionStageResult> AdmitDistinctPersonAsync(ExtractionStageResult extraction,
        IReadOnlyList<PreparedFact> facts, string? ownerId, CancellationToken cancellationToken = default)
    {
        if (!RetainDistinctPersonMentions || _repository is not IQuotedPersonStore store || ownerId is null ||
            extraction.DistinctPerson is not { } proposal || extraction.SourceMessageIds is not [var root] ||
            extraction.IdentityPlans.Count >= MaxMentions) return extraction;
        var source = proposal.Decision.Context.Sources.SingleOrDefault(item => item.SourceId == root);
        var name = proposal.Decision.Observation.Name;
        if (source is null || !IsDistinctProposal(proposal, name, ownerId) ||
            FindDistinctPerson(source.Text, facts.Select(f => f.Item).ToArray(), extraction.IdentityPlans)?.Name != name ||
            !await store.CanDistinguishAsync(ownerId, root, source.Text, name, proposal.Decision.PendingEntityIds[0],
                cancellationToken).ConfigureAwait(false)) return extraction;
        return extraction with
        {
            IdentityPlans = [.. extraction.IdentityPlans, proposal],
            UnresolvedMentions = extraction.UnresolvedMentions.Where(item =>
                PersonMentions.Key(item.Said) != PersonMentions.Key(name)).ToArray()
        };
    }
}
