using AgentMemory.Core.Extraction;

namespace AgentMemory.Neo4j.Repositories;

/// <summary>
/// <see cref="IIdentityMentionStore"/> on Neo4j: hands a turn's mentions to <see cref="IIdentityProofRepository"/>. The repository runs in
/// the transaction the ingestion owns when there is one, so the mentions commit or roll back with the turn's decisions.
/// </summary>
internal sealed class Neo4jIdentityMentionStore(IIdentityProofRepository proof) : IIdentityMentionStore
{
    public bool IsEnabled => proof.IsEnabled;

    public Task SaveAsync(string ownerId, IReadOnlyList<SaidMentionWrite> mentions, CancellationToken cancellationToken) =>
        proof.SaveMentionsAsync(ownerId, [.. mentions.Select(mention => new IdentityMentionRecord
        {
            MessageId = mention.MessageId, SessionId = mention.SessionId, Said = mention.Said, SaidCanonical = mention.SaidCanonical,
            SaidForm = mention.SaidForm, QuoteStart = mention.QuoteStart, QuoteEnd = mention.QuoteEnd, SaidLocated = mention.SaidLocated,
            Written = mention.Written, WrittenDiffers = mention.WrittenDiffers, SpeakerRole = mention.SpeakerRole,
            SaidAtUtc = mention.SaidAtUtc, CreatedAtUtc = mention.CreatedAtUtc, DecisionId = mention.DecisionId,
            FactEnds = [.. mention.FactEnds.Select(end => new IdentityFactEnd(end.FactId, end.Role))],
        })], cancellationToken);
}
