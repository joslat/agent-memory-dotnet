using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Gate;

// Keep the individual entries for positions, ranking, filtering and trace counts.
// Only the relevance question is shared. Never infer a dependency from words or IDs.
internal sealed class VerifiedAnswerGroup
{
    private readonly IReadOnlyList<Fact> _members;
    private readonly MemoryGateCandidate _question;
    internal int Count => _members.Count;

    private VerifiedAnswerGroup(IReadOnlyList<Fact> members, MemoryGateCandidate question)
    {
        _members = members;
        _question = question;
    }

    internal static VerifiedAnswerGroup? Create(MemoryContext context, IReadOnlyList<GateCandidates.Entry> entries)
    {
        if (context.VerifiedPersonAnswer is not { Count: >= 2 and <= 9 } members ||
            context.Projection is not null || !Present(context, members)) return null;
        var first = entries.First(c => c.Candidate.MemoryType == "semantic" && members.Any(m => m.FactId == c.ItemId));
        var text = JsonSerializer.Serialize(new
        {
            relationship = GatePrompt.Describe(members[0]),
            activities = members.Skip(1).Select(a => GatePrompt.Describe(a))
        });
        return new(members, first.Candidate with { Text = text });
    }

    private static bool Present(MemoryContext context, IReadOnlyList<Fact> members) =>
        members.Select(m => m.FactId).Distinct(StringComparer.Ordinal).Count() == members.Count &&
        members.All(m => context.RelevantFacts.Items.Where(f => f.FactId == m.FactId).ToArray() is [var hit] &&
            ReferenceEquals(m, hit));

    internal GateCandidates.Entry[] ShareDecision(IReadOnlyList<GateCandidates.Entry> entries) =>
        [.. entries.Select(c => c.Candidate.MemoryType == "semantic" && _members.Any(m => m.FactId == c.ItemId)
            ? c with { Candidate = _question } : c)];

    internal MemoryContext WithoutAnswer(MemoryContext context) => context with
    {
        RelevantFacts = context.RelevantFacts with
        {
            Items = [.. context.RelevantFacts.Items.Where(f => !_members.Any(m => m.FactId == f.FactId))],
            RankedItems = [.. context.RelevantFacts.RankedItems.Where(r => !_members.Any(m => m.FactId == r.ItemId))]
        }
    };

    // A type-wide fallback uses a fresh recall. It must still prove the
    // entire answer, with the same role, activities and current evidence.
    internal bool MatchesFloor(MemoryContext floor) =>
        floor.Projection is null && floor.VerifiedPersonAnswer is { } current &&
        current.Count == _members.Count && Present(floor, current) &&
        RelatedPersonRoute.SameAnswerEvidence(_members[0], current[0]) &&
        _members.Skip(1).All(f => current.Skip(1).Any(now => RelatedPersonRoute.SameAnswerEvidence(f, now)));

    internal bool Includes(GateCandidates.Entry candidate) => ReferenceEquals(candidate.Candidate, _question);
}
