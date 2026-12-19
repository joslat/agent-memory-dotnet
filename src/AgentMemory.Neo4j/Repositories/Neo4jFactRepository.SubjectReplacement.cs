using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : ISubjectReplacementRepository
{
    public Task<bool> TryReplaceForSameSubjectAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, CancellationToken cancellationToken = default) =>
        CheckReplacementAsync(pair, ownerId, reason, changedAtUtc, cancellationToken);

    private async Task<bool> CheckReplacementAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) ||
            pair.Prior.FactId == pair.Current.FactId) return false;
        Fact[] facts = [pair.Prior, pair.Current];
        if (facts.Any(f => f.OwnerId != ownerId || f.SourceMessageIds.Count is 0 or > 32)) return false;
        var expected = facts.Select(f => new
        {
            id = f.FactId, subject = f.Subject, predicate = f.Predicate, @object = f.Object,
            sources = f.SourceMessageIds.ToArray(), start = f.ValidFrom?.ToString("O"),
            finish = f.ValidUntil?.ToString("O"), eventTime = f.OccurredOn?.ToString("O")
        }).ToArray();
        var ownerScope = "owned:" + ownerId;
        return await _tx.WriteAsync(async runner =>
        {
            var now = _clock.GetUtcNow().ToString("O");
            var locks = await runner.RunAsync(SubjectReplacementQueries.LockFacts,
                new { ownerScope, ownerId, expected, now, correction = pair.IsCorrection }).ConfigureAwait(false);
            if ((await locks.SingleAsync().ConfigureAwait(false))["locked"].As<long>() != 2) return false;
            var evidence = await runner.RunAsync(SubjectReplacementQueries.Subjects,
                new { ownerScope, ownerId, expected }).ConfigureAwait(false);
            var rows = await evidence.ToListAsync().ConfigureAwait(false);
            if (rows.Count != 2 || rows[0]["target"].As<string>() != rows[1]["target"].As<string>() ||
                rows[0]["factId"].As<string>() == rows[1]["factId"].As<string>()) return false;
            var sources = new List<object>();
            IdentityDecision? priorSubject = null, currentSubject = null;
            foreach (var row in rows)
            {
                IdentityDecision decision;
                try { decision = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return false; }
                if (decision is not { Observation: { Name.Length: > 0 }, Policy: not null, PendingEntityIds.Count: 0,
                    Context: { SourceMessageIds: not null, Sources: not null } }) return false;
                string? target = decision.Status switch
                {
                    IdentityDecisionKind.New when decision.ConfirmedEntityId is null => decision.Observation.EntityId,
                    IdentityDecisionKind.Confirmed => decision.ConfirmedEntityId,
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(target) || target != row["target"].As<string>() ||
                    decision.DecisionId != row["decision"].As<string>() ||
                    Neo4jIdentityDecisionRepository.BindingId(decision.DecisionId, row["factId"].As<string>(), "Subject")
                        != row["binding"].As<string>() || row["surface"].As<string>() != decision.Observation.Name ||
                    MemoryTripleCanonicalizer.CanonicalValue(row["subject"].As<string>()) !=
                        MemoryTripleCanonicalizer.CanonicalValue(decision.Observation.Name) ||
                    decision.Version != row["version"].As<long>() || decision.Observation.OwnerId != ownerId) return false;
                if (!await Neo4jIdentityDecisionRepository.StillResolvesAsync(runner, decision, target,
                    row["snapshot"] as string, cancellationToken).ConfigureAwait(false)) return false;
                if (row["factId"].As<string>() == pair.Current.FactId) currentSubject = decision;
                else priorSubject = decision;
                foreach (var id in row["sources"].As<List<string>>())
                {
                    if (!decision.Context.SourceMessageIds.Contains(id) || !decision.Observation.SourceMessageIds.Contains(id) ||
                        decision.Context.Sources.Where(s => s.SourceId == id).ToArray() is not [var fragment]) return false;
                    sources.Add(new { factId = row["factId"].As<string>(), id, text = fragment.Text });
                }
            }
            if (currentSubject is null || priorSubject is null) return false;
            if (_retireTargetedCorrections)
            {
                // The claim, not the wording, decides: the same confirmed person, the same predicate, an edit
                // stated without doubt, and sources that are still the saved statements.
                if (pair.Current.Predicate != pair.Prior.Predicate) return false;
                if (DoubtsEdit(currentSubject, pair.Current))
                {
                    // Doubt kept with the claim: the person is confirmed, the edit is not. Both claims stay live, and the
                    // pair is recorded so recall can withhold it until a later statement settles it.
                    if (_recordUnresolvedUpdates)
                    {
                        var marked = await runner.RunAsync(SubjectReplacementQueries.MarkUnresolvedUpdate, new
                        {
                            currentId = pair.Current.FactId, priorId = pair.Prior.FactId, ownerId, now
                        }).ConfigureAwait(false);
                        await marked.ToListAsync().ConfigureAwait(false);
                    }
                    return false;
                }
                var stated = await runner.RunAsync(SubjectReplacementQueries.Sources, new { ownerId, sources }).ConfigureAwait(false);
                if ((await stated.SingleAsync().ConfigureAwait(false))["verified"].As<long>() != sources.Count) return false;
                return await SupersedeAsync().ConfigureAwait(false);
            }
            return false;

            async Task<bool> SupersedeAsync()
            {
                cancellationToken.ThrowIfCancellationRequested();
                var statement = reason is null ? FactQueries.Supersede(true) : FactQueries.SupersedeWithReason(true);
                var parameters = new
                {
                    ownerId, loserId = pair.Prior.FactId, winnerId = pair.Current.FactId, now,
                    reason = reason == FactClosureReason.Correction ? "correction" : "change",
                    changedAt = changedAtUtc?.ToString("O"), reinforceAlpha = _reinforceAlpha
                };
                var cursor = await runner.RunAsync(statement, parameters).ConfigureAwait(false);
                return (await cursor.SingleAsync().ConfigureAwait(false))["superseded"].As<bool>();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    // A veto only: a hedged statement, or one that disputes who was meant, never retires an earlier claim. It reads the
    // new fact's own saved source. The writer's operation and the update judge decide that a correction was stated.
    private static bool DoubtsEdit(IdentityDecision subject, Fact current) =>
        subject.Context.Sources.Any(source => current.SourceMessageIds.Contains(source.SourceId) &&
            (ClaimModality.Hedged(source.Text, subject.Observation.Name) ||
             PersonMentions.DisputedCorrection(source.Text, subject.Observation.Name)));
}
