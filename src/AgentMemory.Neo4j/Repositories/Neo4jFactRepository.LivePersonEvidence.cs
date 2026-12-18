using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository
{
    private sealed record LiveHit(Fact Fact, List<Dictionary<string, object>> Evidence);

    public async Task<IReadOnlyList<Fact>> ReadLivePersonHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, ReviewedActionCheck reviewCheck = ReviewedActionCheck.Off,
        (string FactId, string Verb)? directAction = null, CancellationToken cancellationToken = default)
    {
        var hits = await ReadLiveHitsAsync(roleIds, activityIds, ownerId, nowUtc, reviewCheck, directAction, cancellationToken)
            .ConfigureAwait(false);
        return hits.Select(hit => hit.Fact).ToArray();
    }

    private async Task<IReadOnlyList<LiveHit>> ReadLiveHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, ReviewedActionCheck reviewCheck,
        (string FactId, string Verb)? directAction, CancellationToken cancellationToken = default)
    {
        const int max = IRelatedPersonRepository.MaxRankedPersonHits;
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) ||
            (long)roleIds.Count + activityIds.Count is 0 or > max) return [];
        var ids = roleIds.Concat(activityIds).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length != roleIds.Count + activityIds.Count) return [];
        var ownerScope = "owned:" + ownerId;
        bool additive = reviewCheck == ReviewedActionCheck.AdditivePair;
        if (additive) reviewCheck = ReviewedActionCheck.GroupVerified;
        return await _tx.ReadAsync<IReadOnlyList<LiveHit>>(async runner =>
        {
            var discovery = await runner.RunAsync(PersonDetailQueries.SelectedPersonDecisions,
                new { ids, ownerId, ownerScope, roleIds }).ConfigureAwait(false);
            var records = await discovery.ToListAsync().ConfigureAwait(false);
            if (records.Count is 0 or > 2 * max) return [];
            var roles = roleIds.ToHashSet(StringComparer.Ordinal);
            var actions = activityIds.ToHashSet(StringComparer.Ordinal);
            var sources = new Dictionary<(string Id, string Text), int>();
            var expected = new Dictionary<string, (string Payload, IdentityDecision Decision,
                Neo4jIdentityDecisionRepository.Support? Support)>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = record["payload"].As<string>();
                var d = IdentityDecisionPayload.Decode(payload);
                if (d.Observation.OwnerId != ownerId || d.Observation.Type != "PERSON") continue;
                Neo4jIdentityDecisionRepository.Support? support = null;
                if (d.LatestReview is null && d.ContextualEvidence is { } evidence)
                {
                    if (d is not { Status: IdentityDecisionKind.Confirmed, Version: 1, ConfirmedEntityId: { } actor } ||
                        evidence.Verdict != IdentityAdjudicationVerdict.Same || evidence.CandidateId != actor ||
                        evidence.Citations.Count == 0 ||
                        Neo4jIdentityDecisionRepository.ReadContextualSnapshots(d, out support) is null ||
                        d.Diagnostics.Contains("person_qualified_by_fact") != (support is not null)) continue;
                    foreach (var fragment in d.Context.Sources)
                        if (fragment.OriginIds is [var origin] && origin == fragment.SourceId)
                            sources.TryAdd((origin, fragment.Text), sources.Count);
                    if (sources.Count > 2 * max) return [];
                    if (support is not null)
                    {
                        if (!support.Declaration) actions.Add(support.FactId);
                        if (support.Introduction is { } introduction) roles.Add(introduction.FactId);
                    }
                }
                if (!expected.TryAdd(d.DecisionId, (payload, d, support))) return [];
            }
            if (roles.Overlaps(actions) || roles.Count + actions.Count > 3 * max) return [];
            cancellationToken.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            foreach (var item in expected.Values.Where(i => i.Support?.Revision?.IdentityOnlyAddition == true).ToArray())
            {
                if (item.Decision.Context.Sources is not [var current, var introduction] ||
                    !await Neo4jIdentityDecisionRepository.VerifyAdditionAsync(runner, ownerId,
                        item.Decision.ConfirmedEntityId!, item.Decision.Observation.Name, current, item.Support!,
                        introduction, item.Support!.ByRole!, item.Support.Revision!.PriorId, null, cancellationToken,
                        now < nowUtc ? nowUtc : now).ConfigureAwait(false))
                    expected.Remove(item.Decision.DecisionId);
            }
            var reciprocal = expected.Values.Where(item => item.Support?.ByRole?.Reciprocal == true).ToArray();
            if (reciprocal.Length > 0)
            {
                var checks = reciprocal.Select(item =>
                {
                    var link = item.Support!.Introduction!;
                    var context = item.Decision.Context.Sources;
                    return new Neo4jIdentityDecisionRepository.ReciprocalReference(item.Support.ByRole!, link.FactId,
                        link.SourceEntityId, item.Decision.Observation.Name, item.Decision.ConfirmedEntityId!,
                        context[0], context[1].SourceId);
                }).ToArray();
                var valid = await Neo4jIdentityDecisionRepository.CurrentReferencesAsync(runner, ownerId,
                    now < nowUtc ? nowUtc : now, checks, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < reciprocal.Length; i++)
                    if (!valid.Contains(i)) expected.Remove(reciprocal[i].Decision.DecisionId);
            }
            // Finish any directory lookups before reading the live roots
            // and bindings. An activity veto must not erase the role when
            // the two share a decision in the same statement.
            List<Neo4jIdentityDecisionRepository.PersonKeyProof>? directory = null;
            if (actions.Count > 0 && reviewCheck is ReviewedActionCheck.Single or ReviewedActionCheck.GroupVerified)
            {
                var keyed = expected.Values.Select(item => item.Decision).Where(d => d is
                    { Status: IdentityDecisionKind.Confirmed, Context.VerifiedKeys.Count: > 0,
                        LatestReview: null, ContextualEvidence: null }).Take(9).ToArray();
                if (keyed.Length is > 0 and <= 8)
                {
                    directory = [];
                    foreach (var actor in keyed)
                        if (await Neo4jIdentityDecisionRepository.ReadPersonKeyAsync(runner, actor, ownerId,
                                cancellationToken).ConfigureAwait(false) is { } proof)
                            directory.Add(proof);
                }
            }
            bool corrections = _checkDirectCorrections &&
                (reviewCheck == ReviewedActionCheck.Single || _requireExplicitSubjectCorrections &&
                    reviewCheck == ReviewedActionCheck.GroupVerified && actions.Count == 1) &&
                directory is not null && directory.Any(proof =>
                {
                    if (PersonQualifier.CurrentStatement(expected[proof.DecisionId].Decision.Context) is not { } source) return false;
                    int start = WriterRevision.CorrectionStart(source.Text, out var verb);
                    return verb is not null || (_requireExplicitSubjectCorrections && start > 0) ||
                        PreviousPersonRole.WithdrawalStart(source.Text) > 0;
                });
            var statement = corrections ? PersonDetailQueries.LivePersonHitsWithCorrections : PersonDetailQueries.LivePersonHits;
            var parameters = new
            {
                ownerId, ownerScope, now = (now < nowUtc ? nowUtc : now).ToString("O"),
                roleIds = roles.ToArray(), activityIds = actions.ToArray(),
                sources = sources.Select(p => new { id = p.Key.Id, text = p.Key.Text, index = p.Value }).ToArray()
            };
            string? requested = reviewCheck == ReviewedActionCheck.Single && directAction is { } direct &&
                activityIds.Contains(direct.FactId) ? direct.FactId : null;
            var denials = requested is null ? null : PersonActionEvidence.Denials(directAction!.Value.Verb);
            if (requested is not null)
                statement = corrections ? PersonDetailQueries.DirectHitsWithCorrections : PersonDetailQueries.DirectHits;
            object arguments = parameters;
            bool ordered = additive && actions.Count == 2 && directory is { Count: 2 };
            if (directory is { Count: > 0 })
            {
                statement = IdentityEvidenceQueries.WithCurrentDirectory(statement);
                if (ordered) statement = SubjectReplacementQueries.WithOrderedActivities(statement);
                arguments = new
                {
                    ownerId, ownerScope, parameters.now, parameters.roleIds, parameters.activityIds, parameters.sources,
                    directId = requested, denials, sentinelLimit = directory.Max(proof => proof.Query.Limit) + 1,
                    directory = directory.Select(proof => proof.Lookup()).ToArray()
                };
            }
            else if (requested is not null)
                arguments = new
                {
                    ownerId, ownerScope, parameters.now, parameters.roleIds, parameters.activityIds, parameters.sources,
                    directId = requested, denials
                };
            var cursor = await runner.RunAsync(statement, arguments).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (rows.Count == 0) return [];
            var keyedActors = directory is { Count: > 0 }
                ? rows[0]["currentDirectory"].As<List<string>>().ToHashSet(StringComparer.Ordinal) : null;
            var withdrawals = corrections ? rows.ToDictionary(r => r["f"].As<Dictionary<string, object>>()["id"].As<string>(),
                r => r["corrections"].As<List<Dictionary<string, object>>>(), StringComparer.Ordinal) : null;
            var live = rows[0]["live"].As<List<Dictionary<string, object>>>().ToDictionary(
                row => row["i"].As<int>(), row => (row["seconds"].As<long>(), row["nanos"].As<long>()));
            var hits = rows.Select(row => new LiveHit(MapToFact(row["f"].As<Dictionary<string, object>>(), null),
                    row["checked"].As<List<Dictionary<string, object>>>()))
                .Where(h => h.Evidence.All(e => OriginalStatementMatches(e, ownerId, h.Fact)))
                .ToDictionary(h => h.Fact.FactId, StringComparer.Ordinal);
            if (ordered && (keyedActors?.Count != 2 ||
                !OrderedActivitiesMatch(rows[0], hits.Values.Select(h => h.Fact).Where(f => actions.Contains(f.FactId)).ToArray())))
                return [];
            var namedDeclarations = expected.Values.Where(item =>
                item.Support is { Declaration: true, ByRole: { Previous: false } or { Resumed: true } }
                    or { ByRole.ClauseEnd: > 0 }).ToArray();
            if (namedDeclarations.Length > 0)
            {
                var checks = namedDeclarations.Select(item => new Neo4jIdentityDecisionRepository.NamedReference(
                    item.Support!.ByRole!.Source, item.Support.Introduction!.SourceEntityId,
                    item.Decision.Context.Sources[0])).ToArray();
                var valid = await Neo4jIdentityDecisionRepository.CurrentDeclarationReferencesAsync(runner, ownerId,
                    checks, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < namedDeclarations.Length; i++)
                    if (!valid.Contains(i)) expected.Remove(namedDeclarations[i].Decision.DecisionId);
            }
            var previous = expected.Values.Where(item => item.Support?.ByRole?.Previous == true).ToArray();
            if (previous.Length > 0)
            {
                var requests = previous.Select(item => new Neo4jIdentityDecisionRepository.PreviousRequest(
                    item.Decision.Observation.Name, item.Support!.ByRole!.Role, item.Decision.Context.Sources[0].SourceId,
                    item.Support.ByRole.Prior)).ToArray();
                var matches = await Neo4jIdentityDecisionRepository.PreviousRolesAsync(runner, ownerId, requests,
                    now < nowUtc ? nowUtc : now, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < previous.Length; i++)
                {
                    var item = previous[i];
                    if (!matches.TryGetValue(i, out var endpoint) || endpoint.Source != item.Support!.ByRole!.Source ||
                        endpoint.Context != item.Support.ByRole.PreviousContext || endpoint.RoleId != item.Support.Introduction!.FactId ||
                        endpoint.Earlier != item.Decision.Context.Sources[1].SourceId)
                        expected.Remove(item.Decision.DecisionId);
                }
            }
            // A correction naming the relationship explicitly can lose
            // its authority to a later competitor just like an indirect one.
            var needsRoleCheck = expected.Values.Where(item => item.Support?.Revision?.Activity is not null ||
                item.Support?.Declaration == true || item.Support?.ByRole?.ClauseEnd > 0 ||
                item.Support?.Revision?.IdentityOnlyAddition == true ||
                _checkDirectCorrections && item.Support is { Revision.Correction: true, ByRole.Reciprocal: false } ||
                item.Support?.ByRole?.Previous == true).ToArray();
            if (needsRoleCheck.Length > 0)
            {
                var checks = new List<Neo4jIdentityDecisionRepository.RoleNameCheck>();
                var decisions = new List<string>();
                foreach (var item in needsRoleCheck)
                {
                    var link = item.Support!.Introduction!;
                    if (!hits.TryGetValue(link.FactId, out var intro)) continue;
                    checks.Add(new(intro.Fact.Subject, link.SourceEntityId, item.Decision.Observation.Name,
                        item.Decision.ConfirmedEntityId!, IdentityRelationCue.RoleSpellings(intro.Fact.Predicate), link.FactId,
                        item.Support.ByRole?.Previous == true));
                    decisions.Add(item.Decision.DecisionId);
                }
                var verified = await Neo4jIdentityDecisionRepository.CheckRoleNamesAsync(runner, ownerId, checks,
                    now < nowUtc ? nowUtc : now, checkOtherTypes: true, cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < decisions.Count; i++)
                    if (!verified.Contains(i)) expected.Remove(decisions[i]);
            }
            return ids.Where(id => hits.TryGetValue(id, out var item) &&
                item.Evidence.All(e => Current(e, item.Fact))).Select(id => hits[id]).ToArray();

            bool Current(Dictionary<string, object> binding, Fact fact)
            {
                if (!expected.TryGetValue(binding["decision"].As<string>(), out var item) ||
                    item.Payload != binding["latest"].As<string>()) return false;
                var d = item.Decision;
                var person = binding["person"].As<string>();
                if (d.Version != binding["version"].As<long>() || d.Observation.Name != binding["surface"].As<string>() ||
                    d.PendingEntityIds.Count != 0) return false;
                if (d.LatestReview is { } review)
                    return review.Action == IdentityReviewAction.Confirm && review.CandidateEntityId == person &&
                        d.Status == IdentityDecisionKind.Confirmed && d.ConfirmedEntityId == person &&
                        (reviewCheck == ReviewedActionCheck.Off || !actions.Contains(fact.FactId) ||
                            reviewCheck is ReviewedActionCheck.Single or ReviewedActionCheck.GroupVerified or ReviewedActionCheck.Excerpt &&
                            binding["slot"].As<string>() == "Subject" &&
                            binding["roots"].As<List<Dictionary<string, object>>>() is [var rootMessage] &&
                            fact.SourceMessageIds is [var origin] && origin == rootMessage["id"].As<string>() &&
                            ReviewedPersonAction.Supports(d, fact, rootMessage["text"].As<string>(),
                                reviewCheck == ReviewedActionCheck.GroupVerified));
                if (d.Version != 1 || item.Payload != binding["observation"].As<string>()) return false;
                if (d.Status == IdentityDecisionKind.New) return d.Observation.EntityId == person;
                if (d.Status != IdentityDecisionKind.Confirmed || d.ConfirmedEntityId != person) return false;
                if (d.ContextualEvidence is null && d.Context.VerifiedKeys.Count > 0 && actions.Contains(fact.FactId) &&
                    reviewCheck is not (ReviewedActionCheck.Off or ReviewedActionCheck.Excerpt))
                    return keyedActors?.Contains(d.DecisionId) == true && binding["slot"].As<string>() == "Subject" &&
                        binding["roots"].As<List<Dictionary<string, object>>>() is [var target] &&
                        fact.SourceMessageIds is [var sourceId] && sourceId == target["id"].As<string>() &&
                        (ordered && PersonQualifier.CurrentStatement(d.Context) is { } currentSource &&
                            currentSource.SourceId == sourceId && currentSource.Text == target["text"].As<string>() ||
                         ReviewedPersonAction.SupportsAssertion(d, fact, target["text"].As<string>(),
                            reviewCheck == ReviewedActionCheck.GroupVerified) ||
                         withdrawals is not null && withdrawals[fact.FactId] is [var priorClaim] &&
                         KeyedCorrectionMatches(priorClaim, ownerId, d, fact, target["text"].As<string>()));
                if (d.ContextualEvidence is not { } evidence) return true;
                foreach (var citation in evidence.Citations)
                {
                    if (string.IsNullOrWhiteSpace(citation.Quote) ||
                        d.Context.Sources.Where(s => s.SourceId == citation.SourceId).ToArray() is not [var source] ||
                        source.OriginIds is not [var root] || root != source.SourceId ||
                        !source.Text.Contains(citation.Quote, StringComparison.Ordinal) ||
                        !sources.TryGetValue((root, source.Text), out int index) || !live.ContainsKey(index)) return false;
                }
                if (item.Support is null) return true;
                // Only an earlier observation can establish a return. A
                // changed timestamp need not change a single quoted byte.
                return d.Context.Sources is [var current, var prior] &&
                    sources.TryGetValue((current.SourceId, current.Text), out int laterId) &&
                    sources.TryGetValue((prior.SourceId, prior.Text), out int earlierId) &&
                    live.TryGetValue(laterId, out var end) && live.TryGetValue(earlierId, out var start) &&
                    start.CompareTo(end) < 0 && binding["slot"].As<string>() == "Subject" &&
                    LivePriorAction(item.Support, d, fact, person, hits);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool OrderedActivitiesMatch(IRecord row, Fact[] activities)
    {
        if (activities.Length != 2 || row["ordered"].As<List<Dictionary<string, object>>>() is not [var pair] ||
            activities.SingleOrDefault(f => f.FactId == pair["first"].As<string>()) is not { } first ||
            activities.SingleOrDefault(f => f.FactId == pair["second"].As<string>()) is not { } second) return false;
        string prior = pair["prior"].As<string>(), added = pair["added"].As<string>();
        return !MemoryRelationCardinality.IsSingleValued(first.Predicate) &&
            MemoryTripleCanonicalizer.CanonicalValue(first.Object) != MemoryTripleCanonicalizer.CanonicalValue(second.Object) &&
            activities.All(f => !PersonQualifier.IncludesModifier(f.Object) &&
                !PersonQualifier.UncertainAction(f.Predicate, f.Object)) &&
            prior == $"{first.Subject} {first.Predicate} {first.Object}." &&
            RelatedPersonRoute.QuotesWholeMessage(first, prior.Length) &&
            RelatedPersonRoute.QuotesWholeMessage(second, added.Length) &&
            ReviewedPersonAction.Asserts(prior, first.Subject, first.Predicate, first.Object, true) &&
            ReviewedPersonAction.Asserts(added, second.Subject, second.Predicate, second.Object, true, addition: true);
    }

    private bool KeyedCorrectionMatches(Dictionary<string, object> row, string ownerId,
        IdentityDecision decision, Fact current, string text)
    {
        if (row["decision"] as string != decision.DecisionId || row["text"] as string != text ||
            row["actor"] as string != decision.ConfirmedEntityId) return false;
        var prior = MapToFact(row["prior"].As<Dictionary<string, object>>(), null);
        var original = IdentityDecisionPayload.Decode(row["payload"].As<string>());
        var previous = row["previous"].As<string>();
        int start = WriterRevision.DirectCorrectionStart(text, prior, out var verb,
            _requireExplicitSubjectCorrections ? current.Predicate : null);
        return start > 0 && verb is not null &&
            original is { Version: 1, LatestReview: null, Observation.Type: "PERSON", PendingEntityIds.Count: 0 } &&
            original.Observation.OwnerId == ownerId && original.Observation.Name == prior.Subject &&
            (original.Status == IdentityDecisionKind.New && original.Observation.EntityId == decision.ConfirmedEntityId ||
                original.Status == IdentityDecisionKind.Confirmed && original.ConfirmedEntityId == decision.ConfirmedEntityId) &&
            row["binding"] as string == Neo4jIdentityDecisionRepository.BindingId(original.DecisionId, prior.FactId, "Subject") &&
            prior.SourceMessageIds is [var priorId] && original.Observation.SourceMessageIds is [var observed] &&
            priorId == observed && PersonQualifier.CurrentStatement(original.Context) is { } source &&
            source.SourceId == priorId && source.Text == previous &&
            RelatedPersonRoute.QuotesWholeMessage(prior, previous.Length) &&
            RelatedPersonRoute.QuotesWholeMessage(current, text.Length) &&
            WriterRevision.MatchesDirectCorrection(previous, text[start..], verb, prior, current);
    }

    private bool LivePriorAction(Neo4jIdentityDecisionRepository.Support support, IdentityDecision decision,
        Fact current, string person, Dictionary<string, LiveHit> hits)
    {
        if (decision.Context.Sources is not [var later, var prior] || later.SourceId == prior.SourceId ||
            current.SourceMessageIds is not [var root] || root != later.SourceId) return false;
        if (support.Declaration)
            return support is { Introduction: { } linkOnly, ByRole: { } declared } &&
                hits.TryGetValue(linkOnly.FactId, out var initialRole) &&
                initialRole.Fact.Subject == declared.Source && initialRole.Fact.Predicate == declared.Role &&
                initialRole.Fact.Object == current.Subject && current.Subject == decision.Observation.Name &&
                OriginalBinding(initialRole, "Subject", linkOnly.SourceDecisionId, linkOnly.SourceEntityId, prior.SourceId) &&
                OriginalBinding(initialRole, "Object", support.DecisionId, person, prior.SourceId) &&
                SourceQuoteMetadata.MatchesRange(initialRole.Fact.Metadata, 0, prior.Text.Length) &&
                SourceQuoteMetadata.MatchesRange(current.Metadata, 0, later.Text.Length) &&
                declared.Matches(later.Text, current.Subject, current.Predicate, current.Object, support.Revision);
        if (!hits.TryGetValue(support.FactId, out var action) || action.Fact.Subject != current.Subject ||
            action.Fact.Predicate != support.Predicate || action.Fact.Object != support.Value ||
            !OriginalBinding(action, "Subject", support.DecisionId, person, prior.SourceId)) return false;
        bool reminder = support.ByRole is null && later.Text.Contains('?');
        if (reminder && (PersonQualifier.Statement(later.Text, current.Subject, current.Predicate, current.Object)
                is not { } cue || cue.Verb != support.Predicate || cue.Value != support.Value ||
                !SourceQuoteMetadata.MatchesRange(current.Metadata, 0, later.Text.Length) ||
                !SourceQuoteMetadata.MatchesRange(action.Fact.Metadata, 0, prior.Text.Length))) return false;
        if (support.Revision?.Activity is { } corrected &&
            (current.Predicate != corrected.Predicate || current.Object != corrected.Value ||
             !support.Revision.MatchesActivity(later.Text, current.Subject, support.Predicate, support.Value) ||
             !SourceQuoteMetadata.MatchesRange(current.Metadata, 0, later.Text.Length) ||
             !SourceQuoteMetadata.MatchesRange(action.Fact.Metadata, 0, prior.Text.Length))) return false;
        if (support.Introduction is not { } link) return support.ByRole is null && support.Revision is null;
        if (reminder || support.ByRole is { Reciprocal: true } or { ClauseEnd: > 0 } || support.Revision?.Activity is not null)
        {
            if (!PersonQualifier.TryPriorAssertion(prior.Text, current.Subject, action.Fact.Predicate,
                    action.Fact.Object, out var introduction) && support.Revision?.Activity is null)
                introduction = PersonQualifier.DescribedIntroduction(prior.Text, current.Subject,
                    action.Fact.Predicate, action.Fact.Object);
            if (!hits.TryGetValue(link.FactId, out var initial) ||
                introduction != (initial.Fact.Subject, initial.Fact.Predicate) ||
                !SourceQuoteMetadata.MatchesRange(initial.Fact.Metadata, 0, prior.Text.Length)) return false;
        }
        return hits.TryGetValue(link.FactId, out var role) && role.Fact.Object == current.Subject &&
            OriginalBinding(role, "Subject", link.SourceDecisionId, link.SourceEntityId, prior.SourceId) &&
            OriginalBinding(role, "Object", support.DecisionId, person, prior.SourceId) &&
            (support.ByRole is not { } named || PersonQualifier.CitesBothStatements(decision) &&
                SourceQuoteMetadata.MatchesRange(role.Fact.Metadata, 0, prior.Text.Length) &&
                SourceQuoteMetadata.MatchesRange(action.Fact.Metadata, 0, prior.Text.Length) &&
                role.Fact.Subject == named.Source && named.Supports(role.Fact.Predicate) &&
                (!named.Reciprocal && !named.Previous && named.ClauseEnd == 0 && support.Revision?.IdentityOnlyAddition != true &&
                    (!_checkDirectCorrections || support.Revision?.Correction != true) ||
                    SourceQuoteMetadata.MatchesRange(current.Metadata, 0, later.Text.Length) &&
                    named.Matches(later.Text, current.Subject, current.Predicate, current.Object, support.Revision)) &&
                current.Predicate == named.Predicate && current.Object == named.Value);
    }

    private static bool OriginalBinding(LiveHit hit, string slot, string decision, string target, string source) =>
        hit.Fact.SourceMessageIds is [var root] && root == source &&
        hit.Evidence.Any(e => e["slot"].As<string>() == slot && e["decision"].As<string>() == decision &&
            e["person"].As<string>() == target && e["version"].As<long>() == 1 &&
            e["latest"].As<string>() == e["observation"].As<string>());
}
