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
    bool ISubjectReplacementRepository.RequiresExplicitSubjectCorrections => _requireExplicitSubjectCorrections;

    public Task<bool> CanCorrectNamedRoleAsync(SubjectReplacement pair, string ownerId,
        CancellationToken cancellationToken = default) =>
        CheckReplacementAsync(pair, ownerId, FactClosureReason.Correction, null, true, cancellationToken);

    public Task<bool> TryReplaceForSameSubjectAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, CancellationToken cancellationToken = default) =>
        CheckReplacementAsync(pair, ownerId, reason, changedAtUtc, false, cancellationToken);

    private async Task<bool> CheckReplacementAsync(SubjectReplacement pair, string ownerId, FactClosureReason? reason,
        DateTimeOffset? changedAtUtc, bool verifyOnly, CancellationToken cancellationToken)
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
                    row["snapshot"] as string, _clock, cancellationToken).ConfigureAwait(false)) return false;
                if (row["factId"].As<string>() == pair.Current.FactId) currentSubject = decision;
                else priorSubject = decision;
                foreach (var id in row["sources"].As<List<string>>())
                {
                    if (!decision.Context.SourceMessageIds.Contains(id) || !decision.Observation.SourceMessageIds.Contains(id) ||
                        decision.Context.Sources.Where(s => s.SourceId == id).ToArray() is not [var fragment]) return false;
                    sources.Add(new { factId = row["factId"].As<string>(), id, text = fragment.Text });
                }
            }
            if (currentSubject is null || priorSubject is null ||
                !await Neo4jIdentityDecisionRepository.MatchesRevisionAsync(runner, priorSubject, currentSubject,
                    pair.Prior, pair.Current, pair.IsCorrection, cancellationToken).ConfigureAwait(false)) return false;
            if (_retireTargetedCorrections)
            {
                // The claim, not the wording, decides: the same confirmed person, the same predicate, an edit
                // stated without doubt, and sources that are still the saved statements.
                if (pair.Current.Predicate != pair.Prior.Predicate) return false;
                if (DoubtsEdit(currentSubject, pair.Current))
                {
                    // Doubt kept with the claim: the person is confirmed, the edit is not. Both claims stay live, and the
                    // pair is recorded so recall can withhold it until a later statement settles it.
                    if (_recordUnresolvedUpdates && !verifyOnly)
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
            bool revision = currentSubject.Diagnostics.Contains(WriterRevision.Receipt);
            // A revision receipt pins the writer's proposal and the subject. It
            // does not establish that the speaker withdrew an earlier activity.
            // Use only the new fact's own source, which LockSources checks again.
            bool explicitOnly = _requireExplicitSubjectCorrections && pair.IsCorrection;
            // A writer can label a correction as a change and name an
            // unrelated activity by the same person. A vote on that pair
            // cannot turn a retraction into a change of effective date.
            // Use the saved assertion, never the retry's supplied text.
            if (_requireExplicitSubjectCorrections && !pair.IsCorrection && reason == FactClosureReason.Change &&
                currentSubject.Context.Sources.Any(s => pair.Current.SourceMessageIds.Contains(s.SourceId) &&
                    (WriterRevision.HasCorrectionLead(s.Text) || PreviousPersonRole.MayContrast(s.Text)))) return false;
            bool contrast = _requireExplicitSubjectCorrections && _checkNamedCorrections &&
                currentSubject.Context.Sources.Any(s => pair.Current.SourceMessageIds.Contains(s.SourceId) &&
                    PreviousPersonRole.MayContrast(s.Text));
            bool embedded = priorSubject.Diagnostics.Contains(IdentityIngestion.QualifiedByRelativeClause);
            if (embedded && (!_checkRelativeCorrections || !explicitOnly || !revision)) return false;
            if (explicitOnly)
            {
                if (reason != FactClosureReason.Correction || pair.Current.SourceMessageIds is not [var root] ||
                    currentSubject.Context.Sources.Where(s => s.SourceId == root).ToArray() is not [var claim]) return false;
                if (contrast)
                {
                    if (PreviousPersonRole.ReadCorrection(claim.Text, pair.Current.Subject, pair.Current.Predicate,
                            pair.Current.Object, pair.Prior.FactId, allowContrast: true)?.Prior is not { UsesEarlierRole: true } prior ||
                        prior.Value != pair.Prior.Object || prior.Predicate != pair.Prior.Predicate) return false;
                }
                else if (!WriterRevision.HasCorrectionLead(claim.Text)) return false;
            }
            bool scoped = contrast || _checkNamedCorrections && currentSubject.Context.Sources.Any(s =>
                pair.Current.SourceMessageIds.Contains(s.SourceId) && PreviousPersonRole.NamedLead(s.Text) > 0);
            if (verifyOnly && !scoped || scoped && (!pair.IsCorrection || reason != FactClosureReason.Correction ||
                !revision || !currentSubject.Diagnostics.Contains(Neo4jIdentityDecisionRepository.QualifiedByPrevious)))
                return false;
            bool directCorrection = false;
            if (pair.Relationships is not null)
            {
                if (!_requireExplicitSubjectCorrections || revision || reason is null ||
                    pair.IsCorrection != (reason == FactClosureReason.Correction) ||
                    pair.Prior.SourceMessageIds is not [var priorSource] ||
                    pair.Current.SourceMessageIds is not [var currentSource] ||
                    priorSubject.Context.Sources.Where(s => s.SourceId == priorSource).ToArray() is not [var before] ||
                    currentSubject.Context.Sources.Where(s => s.SourceId == currentSource).ToArray() is not [var after] ||
                    !WriterRevision.MatchesPairedChange(before.Text, after.Text, pair.Prior, pair.Current, pair.IsCorrection))
                    return false;
                directCorrection = pair.IsCorrection;
            }
            else if ((_checkDirectCorrections || explicitOnly) && !revision)
            {
                // A verified directory key can establish who the person is
                // before role qualification runs. It cannot redirect a
                // correction to a different activity or conversation.
                foreach (var fragment in currentSubject.Context.Sources)
                {
                    if (!pair.Current.SourceMessageIds.Contains(fragment.SourceId)) continue;
                    int start = WriterRevision.DirectCorrectionStart(fragment.Text, pair.Prior, out var verb,
                        explicitOnly ? pair.Current.Predicate : null);
                    if (verb is null) continue;
                    if (start == 0 || !pair.IsCorrection || reason != FactClosureReason.Correction ||
                        pair.Current.SourceMessageIds.Count != 1 ||
                        pair.Prior.SourceMessageIds is not [var priorRoot] ||
                        priorSubject.Context.Sources.Where(s => s.SourceId == priorRoot).ToArray() is not [var priorText] ||
                        !WriterRevision.MatchesDirectCorrection(priorText.Text, fragment.Text[start..], verb,
                            pair.Prior, pair.Current)) return false;
                    directCorrection = true;
                }
            }
            if (explicitOnly && !revision && !directCorrection) return false;
            var statementCheck = scoped || embedded ? SubjectReplacementQueries.SingleClaimSources :
                revision || directCorrection || pair.Relationships is not null
                    ? SubjectReplacementQueries.OrderedSources : SubjectReplacementQueries.Sources;
            var verified = await runner.RunAsync(statementCheck, new { ownerId, sources }).ConfigureAwait(false);
            var result = await verified.SingleAsync().ConfigureAwait(false);
            if (result["verified"].As<long>() != sources.Count) return false;
            if (revision || directCorrection || pair.Relationships is not null)
            {
                if (result["times"].As<List<Dictionary<string, object>>>() is not [var a, var b]) return false;
                if (a["fact"].As<string>() == pair.Current.FactId) (a, b) = (b, a);
                if (a["fact"].As<string>() != pair.Prior.FactId || b["fact"].As<string>() != pair.Current.FactId ||
                    a["seconds"] is not long start || b["seconds"] is not long end ||
                    a["nanos"] is not long first || b["nanos"] is not long last ||
                    (start, first).CompareTo((end, last)) >= 0) return false;
                // The two subject decisions may have been checked in either
                // order. Recheck the interval after locking all three turns.
                if (currentSubject.Diagnostics.Contains(Neo4jIdentityDecisionRepository.QualifiedByPrevious) &&
                    !await Neo4jIdentityDecisionRepository.CheckLockedWithdrawalAsync(runner, ownerId,
                        currentSubject, pair.Prior.FactId, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false))
                    return false;
                if (embedded)
                {
                    if (Neo4jIdentityDecisionRepository.ReadContextualSnapshots(priorSubject, out var support) is null ||
                        support is not { Introduction: { } role, ByRole: { } named } ||
                        priorSubject.Context.Sources is not [var old, var intro] ||
                        currentSubject.Context.Sources is not [var update, _]) return false;
                    var names = await Neo4jIdentityDecisionRepository.CurrentDeclarationReferencesAsync(runner, ownerId,
                        [new(named.Source, role.SourceEntityId, old), new(named.Source, role.SourceEntityId, update)],
                        cancellationToken).ConfigureAwait(false);
                    if (names.Count != 2) return false;
                    var order = await runner.RunAsync(SubjectReplacementQueries.ConsecutiveActivities,
                        new { ownerId, introId = intro.SourceId, priorId = old.SourceId, currentId = update.SourceId, now })
                        .ConfigureAwait(false);
                    if (!(await order.SingleAsync().ConfigureAwait(false))["adjacent"].As<bool>()) return false;
                }
                // A generic correction identifies the preceding claim. A
                // confirmed subject does not distinguish an older activity
                // with the same verb, possibly in a different conversation.
                else if (explicitOnly || directCorrection || pair.IsCorrection && currentSubject.Context.Sources is [var assertion, _] &&
                    !assertion.Text.StartsWith(WriterRevision.Prefix, StringComparison.Ordinal) &&
                    WriterRevision.CorrectionStart(assertion.Text) > 0)
                {
                    if (pair.Prior.SourceMessageIds is not [var priorId] ||
                        pair.Current.SourceMessageIds is not [var currentId] ||
                        !directCorrection && currentId != currentSubject.Context.Sources[0].SourceId) return false;
                    var adjacent = await runner.RunAsync(SubjectReplacementQueries.AdjacentSources,
                        new { ownerId, priorId, currentId, now }).ConfigureAwait(false);
                    if (!(await adjacent.SingleAsync().ConfigureAwait(false))["adjacent"].As<bool>()) return false;
                }
            }
            return await SupersedeAsync().ConfigureAwait(false);

            async Task<bool> SupersedeAsync()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (verifyOnly) return true;
                if (pair.Relationships is { } links &&
                    !await CheckRelationshipsAsync(runner, pair, links, priorSubject.DecisionId, currentSubject.DecisionId,
                        rows[0]["target"].As<string>(), ownerId, now, cancellationToken).ConfigureAwait(false)) return false;
                var statement = reason is null ? FactQueries.Supersede(true) :
                    FactQueries.SupersedeWithReason(true, pair.Relationships is not null);
                var parameters = new
                {
                    ownerId, loserId = pair.Prior.FactId, winnerId = pair.Current.FactId, now,
                    reason = reason == FactClosureReason.Correction ? "correction" : "change",
                    changedAt = changedAtUtc?.ToString("O"), reinforceAlpha = _reinforceAlpha
                };
                object bound = pair.Relationships is { } connected ? new
                {
                    ownerId, parameters.loserId, parameters.winnerId, now, parameters.reason, parameters.changedAt,
                    parameters.reinforceAlpha, relationshipId = connected.Prior
                } : parameters;
                var cursor = await runner.RunAsync(statement, bound).ConfigureAwait(false);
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

    private async Task<bool> CheckRelationshipsAsync(IAsyncQueryRunner runner, SubjectReplacement pair,
        (string Prior, string Current) ids, string priorDecision, string currentDecision, string subject,
        string ownerId, string now, CancellationToken cancellationToken)
    {
        if (ids.Prior == ids.Current) return false;
        var links = new[]
        {
            new { id = ids.Prior, decision = priorDecision, sources = pair.Prior.SourceMessageIds.ToArray() },
            new { id = ids.Current, decision = currentDecision, sources = pair.Current.SourceMessageIds.ToArray() }
        };
        var cursor = await runner.RunAsync(SubjectReplacementQueries.LockRelationships,
            new { links, subject, ownerId, ownerScope = "owned:" + ownerId, now }).ConfigureAwait(false);
        var rows = await cursor.ToListAsync().ConfigureAwait(false);
        if (rows.Count != 2 || rows[0]["id"].As<string>() == rows[1]["id"].As<string>() ||
            rows[0]["target"].As<string>() == rows[1]["target"].As<string>()) return false;
        foreach (var row in rows)
        {
            var id = row["id"].As<string>();
            bool current = id == ids.Current;
            var fact = current ? pair.Current : pair.Prior;
            var observation = IdentityRelationshipPayload.Decode(row["recordJson"].As<string>());
            var edge = observation.Observation;
            var target = row["target"].As<string>();
            var payload = row["payload"].As<string>();
            if (observation.ObservationId != id || observation.OwnerId != ownerId || observation.EndedAtUtc is not null ||
                observation.SourceDecisionId != (current ? currentDecision : priorDecision) ||
                observation.TargetDecisionId != row["decision"].As<string>() ||
                !observation.SourceMessageIds.SequenceEqual(fact.SourceMessageIds) ||
                current && edge.ReplacesId != ids.Prior ||
                edge.SourceEntity != fact.Subject || edge.TargetEntity != fact.Object ||
                edge.RelationshipType != row["type"].As<string>() ||
                edge.RelationshipType.Replace('_', ' ').ToLowerInvariant() != fact.Predicate ||
                !PeriodEndpointMatches(payload, observation.TargetDecisionId!, row["version"].As<long>(),
                    target, edge.TargetEntity, ownerId, _clock.GetUtcNow())) return false;
            var decision = IdentityDecisionPayload.Decode(payload);
            if (!decision.Observation.SourceMessageIds.Contains(fact.SourceMessageIds[0]) ||
                !await Neo4jIdentityDecisionRepository.StillResolvesAsync(runner, decision, target,
                    row["snapshot"] as string, _clock, cancellationToken).ConfigureAwait(false)) return false;
        }
        return true;
    }
}
