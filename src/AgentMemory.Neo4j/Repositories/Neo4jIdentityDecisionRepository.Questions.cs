using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

// F07 USER-ROUTE (IIdentityQuestions, registered only by AddIdentityQuestions): the reads behind an owner's open identity questions and
// the note an answer leaves on a held mention. Nothing here is called unless the service is registered and asked.
internal sealed partial class Neo4jIdentityDecisionRepository
{
    private const int MaxHeldMentionsRead = 4096;
    private const int MaxQuestionLookups = 512;

    public bool SupportsIdentityQuestions => IsEnabled;

    public async Task<IReadOnlyList<OwnerHeldMention>> ListOwnerHeldMentionsAsync(string ownerId, int limit,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        if (limit is < 1 or > MaxHeldMentionsRead) throw new ArgumentOutOfRangeException(nameof(limit), "Held mentions are read 1 to 4096 at a time.");
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityQuestionQueries.OwnerHeldMentions,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["limit"] = limit }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<OwnerHeldMention>)rows.Select(row =>
            {
                var mention = new UnresolvedMention
                {
                    Id = row["id"].As<string>(), OwnerId = ownerId, Said = row["said"].As<string>() ?? "",
                    SaidCanonical = row["saidCanonical"].As<string>() ?? "", SaidType = row["saidType"].As<string?>(),
                    QuoteStart = (int)row["quoteStart"].As<long>(), QuoteEnd = (int)row["quoteEnd"].As<long>(),
                    SaidAtUtc = Neo4jDateTimeHelper.ReadNullableDateTimeOffset(row["saidAt"]),
                    CreatedAtUtc = Neo4jDateTimeHelper.ReadDateTimeOffset(row["createdAt"]),
                    SourceMessageIds = row["sourceIds"].As<List<string>>(), CandidateIds = row["candidateIds"].As<List<string>>(),
                    PointerId = row["pointerId"].As<string?>(), Origin = row["origin"].As<string>(), RefusalCode = row["refusal"].As<string?>(),
                    FactIds = row["factIds"].As<List<string>>().Order(StringComparer.Ordinal).ToList(),
                };
                // The held-record link's decision is the owner's by its scope; one observation key names one decision.
                var decision = row["decisions"].As<List<string>>().Select(IdentityDecisionPayload.Decode)
                    .FirstOrDefault(found => string.Equals(found.Observation.OwnerId, ownerId, StringComparison.Ordinal));
                return new OwnerHeldMention(mention, row["sessionId"].As<string>(), Neo4jDateTimeHelper.ReadDateTimeOffset(row["at"]),
                    row["text"].As<string>(), row["answerBy"].As<string?>(), decision);
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PersonNames>> ListLivePeopleAsync(string ownerId, IReadOnlyCollection<string> entityIds,
        IReadOnlyCollection<string> names, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(entityIds); ArgumentNullException.ThrowIfNull(names);
        var ids = entityIds.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToArray();
        var forms = names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length > MaxQuestionLookups || forms.Length > MaxQuestionLookups)
            throw new ArgumentException("Too many ids or names for one people read.", nameof(entityIds));
        if (ids.Length == 0 && forms.Length == 0) return [];
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityQuestionQueries.LivePeople,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["ids"] = ids, ["names"] = forms }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<PersonNames>)rows.Select(row => new PersonNames(row["id"].As<string>(), row["name"].As<string>(),
                row["names"].As<List<string>>())).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, DecisionQuestionSource>> ReadDecisionQuestionSourcesAsync(
        IReadOnlyDictionary<string, string> sources, string ownerId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count > MaxQuestionLookups) throw new ArgumentException("Too many decisions for one source read.", nameof(sources));
        if (sources.Count == 0) return new Dictionary<string, DecisionQuestionSource>(StringComparer.Ordinal);
        var rows = sources.Select(pair => (object)new Dictionary<string, object?> { ["decisionId"] = pair.Key, ["messageId"] = pair.Value }).ToArray();
        return await tx.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityQuestionQueries.DecisionSources,
                new Dictionary<string, object?> { ["ownerId"] = ownerId, ["rows"] = rows }).ConfigureAwait(false);
            var read = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyDictionary<string, DecisionQuestionSource>)read.ToDictionary(row => row["decisionId"].As<string>(),
                row => new DecisionQuestionSource(row["decisionId"].As<string>(), row["sessionId"].As<string?>(),
                    Neo4jDateTimeHelper.ReadNullableDateTimeOffset(row["at"]), (int)row["bound"].As<long>()), StringComparer.Ordinal);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RecordUserAnswerAsync(string ownerId, string recordId, string answer, string? pickEntityId,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Text(ownerId); Text(recordId); Text(answer);
        await tx.WriteAsync(async runner =>
        {
            var written = await runner.RunAsync(IdentityQuestionQueries.RecordUserAnswer, new Dictionary<string, object?>
            { ["ownerId"] = ownerId, ["recordId"] = recordId, ["answer"] = answer, ["pick"] = pickEntityId }).ConfigureAwait(false);
            await written.ConsumeAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }
}
