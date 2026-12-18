using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IRelatedPersonRepository
{
    public async Task<Fact?> FindBoundRoleAsync(string sourceId, string role, string ownerId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(ownerId) ||
            !IdentityRelationCue.CanDescribeKnownPerson(role)) return null;
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.BoundRole, new
            {
                sourceId, ownerId, ownerScope = "owned:" + ownerId,
                role = MemoryTripleCanonicalizer.Canonical(role), now = nowUtc.ToString("O")
            }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return rows.Count == 1 ? MapToFact(rows[0]["f"].As<Dictionary<string, object>>(), null) : null;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ReadUnfiledRoleActionsAsync(IReadOnlyList<Fact> candidates, string source,
        string role, string ownerId, DateTimeOffset nowUtc, ReviewedActionCheck reviewCheck,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) ||
            candidates.Count is 0 or > IRelatedPersonRepository.MaxRankedPersonHits ||
            candidates.Any(f => f.OwnerId != ownerId) ||
            string.IsNullOrWhiteSpace(source) || !IdentityRelationCue.IsFamilyRole(role)) return [];
        var ids = candidates.Select(f => f.FactId).Distinct(StringComparer.Ordinal).ToArray();
        var matches = await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.MatchingActionRoles, new
            {
                ids, ownerId, now = nowUtc.ToString("O"), subject = MemoryTripleCanonicalizer.CanonicalValue(source),
                predicates = IdentityRelationCue.RoleSpellings(role)
            }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return rows.Select(row => (Id: row["id"].As<string>(), Link: row["link"].As<string>())).ToArray();
        }, cancellationToken).ConfigureAwait(false);
        if (matches.Length == 0) return [];
        if (matches.Length > IRelatedPersonRepository.MaxRankedPersonHits) return ids;
        // A binding edge can survive a source edit or a reassignment.
        // Recheck the decisions together and compare people, never names.
        var hits = await ReadLiveHitsAsync(matches.Select(m => m.Link).Distinct().ToArray(),
            matches.Select(m => m.Id).Distinct().ToArray(), ownerId, nowUtc, reviewCheck, null, cancellationToken)
            .ConfigureAwait(false);
        var live = hits.ToDictionary(h => h.Fact.FactId, StringComparer.Ordinal);
        return matches.Where(m => !live.TryGetValue(m.Link, out var link) || !live.TryGetValue(m.Id, out var action) ||
            !candidates.Where(f => f.FactId == m.Id).All(f => RelatedPersonRoute.SameAnswerEvidence(f, action.Fact)) ||
            link.Evidence.Single(e => e["slot"].As<string>() == "Object")["person"].As<string>() !=
            action.Evidence.Single()["person"].As<string>()).Select(m => m.Id).Distinct().ToArray();
    }

    public async Task<IReadOnlyList<string>> ReadContestedRoleIdsAsync(IReadOnlyList<string> ids,
        string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) ||
            ids.Count is 0 or > IRelatedPersonRepository.MaxRankedPersonHits) return [];
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.ContestedRoles,
                new { ids, ownerId, now = nowUtc.ToString("O") }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return rows.Select(row => row["id"].As<string>()).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Fact>> ReadSettledPersonHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        ReadVerifiedHitsAsync(roleIds, activityIds, ownerId, nowUtc, null, null, cancellationToken);

    public Task<IReadOnlyList<Fact>> ReadIntroducedActivitiesAsync(Fact role, string sourceId,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, CancellationToken cancellationToken = default) =>
        ReadVerifiedHitsAsync([role.FactId], activityIds, ownerId, nowUtc, role, sourceId, cancellationToken);

    private async Task<IReadOnlyList<Fact>> ReadVerifiedHitsAsync(IReadOnlyList<string> roleIds,
        IReadOnlyList<string> activityIds, string ownerId, DateTimeOffset nowUtc, Fact? introduction,
        string? sourceId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) ||
            (roleIds.Count == 0 && activityIds.Count == 0) ||
            introduction is not null && (string.IsNullOrWhiteSpace(sourceId) || activityIds.Count == 0 ||
                introduction.OwnerId != ownerId || activityIds.Contains(introduction.FactId)) ||
            (long)roleIds.Count + activityIds.Count > IRelatedPersonRepository.MaxRankedPersonHits) return [];
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.SettledPersonHits,
                new { roleIds, activityIds, ownerId, ownerScope = "owned:" + ownerId, now = nowUtc.ToString("O") }).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var hits = rows.Select(row => (Fact: MapToFact(row["f"].As<Dictionary<string, object>>(), null),
                    Evidence: row["evidence"].As<List<Dictionary<string, object>>>()))
                .Where(hit => hit.Evidence.All(proof => OriginalStatementMatches(proof, ownerId, hit.Fact))).ToArray();
            if (introduction is null) return hits.Select(hit => hit.Fact).ToArray();

            // A second observation can make a name ambiguous. Save a ranked
            // activity only if the original statement still proves the pair.
            if (hits.Where(h => h.Fact.FactId == introduction.FactId).ToArray() is not [var link] ||
                !RelatedPersonRoute.SameEvidence(introduction, link.Fact) ||
                !SourceQuoteMetadata.SameWholeQuote(introduction.Metadata, link.Fact.Metadata) ||
                link.Fact.SourceMessageIds is not [var message] ||
                link.Evidence.Single(e => e["slot"].As<string>() == "Subject")["person"].As<string>() != sourceId)
                return Array.Empty<Fact>();
            var holder = link.Evidence.Single(e => e["slot"].As<string>() == "Object");
            return hits.Where(h => h.Evidence is [var actor] &&
                    actor["decision"].As<string>() == holder["decision"].As<string>() &&
                    actor["person"].As<string>() == holder["person"].As<string>() &&
                    h.Fact.SourceMessageIds is [var root] && root == message &&
                    actor["roots"].As<List<Dictionary<string, object>>>() is [var statement] &&
                    statement["id"].As<string>() == message &&
                    ExplicitlyIntroduced(link.Fact, h.Fact, statement["text"].As<string>()))
                .Select(h => h.Fact).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    private static bool ExplicitlyIntroduced(Fact role, Fact activity, string text)
    {
        if (role.Object != activity.Subject || !PersonQualifier.Action(activity.Predicate, activity.Object) ||
            !SourceQuoteMetadata.MatchesRange(role.Metadata, 0, text.Length) ||
            !SourceQuoteMetadata.MatchesRange(activity.Metadata, 0, text.Length)) return false;
        if (!PersonQualifier.TryPriorAssertion(text, activity.Subject, activity.Predicate, activity.Object, out var pair))
            pair = PersonQualifier.DescribedIntroduction(text, activity.Subject, activity.Predicate, activity.Object);
        return pair == (role.Subject, role.Predicate);
    }

    // The current decision governs the person. Its first revision records
    // what was actually said, even after a reviewer changed the assignment.
    // Never use a matching phrase in an unrelated context turn as evidence.
    private static bool OriginalStatementMatches(Dictionary<string, object> proof, string ownerId, Fact fact)
    {
        IdentityDecision original;
        try
        {
            original = IdentityDecisionPayload.Decode(proof["observation"].As<string>());
            if (!Neo4jIdentityDecisionRepository.MatchesRepeatedActivity(original, fact)) return false;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return false; }
        if (original is not { Version: 1, Observation: { Type: "PERSON", SourceMessageIds: { } observed },
                Context: { SourceMessageIds: { } targets, Sources: { } fragments } } ||
            original.DecisionId != proof["decision"].As<string>() || original.Observation.OwnerId != ownerId ||
            original.Observation.Name != proof["surface"].As<string>()) return false;
        var roots = proof["roots"].As<List<Dictionary<string, object>>>();
        if (roots.Count == 0 || roots.Count != observed.Count || roots.Count != targets.Count ||
            roots.Select(r => r["id"].As<string>()).Distinct(StringComparer.Ordinal).Count() != roots.Count) return false;
        foreach (var root in roots)
        {
            string id = root["id"].As<string>();
            if (string.IsNullOrWhiteSpace(id) || !observed.Contains(id) || !targets.Contains(id) ||
                fragments.Where(f => f?.SourceId == id).ToArray() is not [{ OriginIds: [var origin] } fragment] ||
                origin != id || string.IsNullOrWhiteSpace(fragment.Text) || fragment.Text != root["text"].As<string>())
                return false;
        }
        return true;
    }

    public async Task<IReadOnlyList<Fact>> ReadRelatedPersonAsync(RelatedPersonRoute route, string ownerId,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_identityEventDetailsEnabled || string.IsNullOrWhiteSpace(ownerId) || route.SourceId == route.TargetId)
            return [];
        if (route.PossibleTargets is { } targets)
        {
            if (route.ExpectedRole is not null || route.TargetId is not null || targets.Count is < 2 or > 4 || targets.Contains(route.SourceId) ||
                targets.Distinct(StringComparer.Ordinal).Count() != targets.Count) return [];
        }
        else if (string.IsNullOrWhiteSpace(route.TargetId)) return [];
        if ((route.ExpectedRole is null) != (route.ActionScope is null)) return [];
        // A qualified activity can require additional identity checks. Only the
        // other paths are guaranteed to run exactly one statement.
        return route.ActionScope?.CompleteActivities == true
            ? await _tx.ReadAsync(ReadAsync, cancellationToken).ConfigureAwait(false)
            : await _tx.ReadSingleAsync(ReadAsync, cancellationToken).ConfigureAwait(false);

        async Task<IReadOnlyList<Fact>> ReadAsync(IAsyncQueryRunner runner)
        {
            var statement = route.ActionScope is { CompleteActivities: true, AllowFamilyDeclaration: true }
                ? PersonDetailQueries.RelatedWithDeclaration :
                route.ActionScope?.CompleteActivities == true ? PersonDetailQueries.RelatedActivities :
                route.ExpectedRole is not null ? PersonDetailQueries.RelatedAction :
                route.PossibleTargets is null ? PersonDetailQueries.Related : PersonDetailQueries.RelatedByBinding;
            Dictionary<string, object?> ActionParameters(PersonActionScope check, DateTimeOffset instant,
                IReadOnlyList<Neo4jIdentityDecisionRepository.PersonKeyProof>? directory = null)
            {
                var args = new Dictionary<string, object?>();
                if (directory is { Count: > 0 })
                {
                    args["sentinelLimit"] = directory.Max(proof => proof.Query.Limit) + 1;
                    args["directory"] = directory.Select(proof => proof.Lookup()).ToArray();
                }
                args["ownerId"] = ownerId;
                args["ownerScope"] = "owned:" + ownerId;
                args["sourceId"] = route.SourceId;
                args["targetId"] = route.TargetId;
                args["factId"] = route.FactId;
                args["now"] = instant.ToString("O");
                args["vetoSubjectKeys"] = check.SubjectKeys;
                args["sourceKeys"] = check.SourceKeys;
                args["holderKeys"] = check.HolderKeys;
                return args;
            }
            object parameters = route.ActionScope is { } action ? ActionParameters(action, nowUtc) :
                route.PossibleTargets is null ? new
            {
                ownerId, ownerScope = "owned:" + ownerId, sourceId = route.SourceId,
                targetId = route.TargetId, factId = route.FactId, now = nowUtc.ToString("O")
            } : new
            {
                ownerId, ownerScope = "owned:" + ownerId, sourceId = route.SourceId,
                targetIds = route.PossibleTargets, factId = route.FactId, now = nowUtc.ToString("O")
            };
            var cursor = await runner.RunAsync(statement, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (route.ExpectedRole is { } expected && route.ActionScope is { } scope)
            {
                static bool SameNames(IReadOnlyList<string> keys, List<string> spellings) =>
                    keys.ToHashSet(StringComparer.Ordinal).SetEquals(spellings.Select(MemoryTripleCanonicalizer.CanonicalValue));
                bool Eligible(IRecord record) =>
                    SameNames(scope.SourceKeys, record["sourceNames"].As<List<string>>()) &&
                    SameNames(scope.HolderKeys, record["holderNames"].As<List<string>>()) &&
                    !record["predicates"].As<List<string>>().Any(PersonActionEvidence.PossibleWithdrawal) &&
                    !record["unverified"].As<List<string>>().Any(p => PersonActionEvidence.MayAnswer(p, scope.Verb));
                if (rows.Count != 1 || !Eligible(rows[0])) return Array.Empty<Fact>();
                var currentRole = MapToFact(rows[0]["role"].As<Dictionary<string, object>>(), null);
                if (!RelatedPersonRoute.SameEvidence(expected, currentRole)) return Array.Empty<Fact>();
                var details = rows[0]["details"].As<List<object>>()
                    .Select(item => MapToFact(item.As<Dictionary<string, object>>(), null)).ToArray();
                if (!scope.CompleteActivities) return details;
                var proofs = rows[0]["proofs"].As<List<Dictionary<string, object>>>();
                return await SupportedActivitiesAsync(runner, route, ownerId, currentRole, details, proofs, nowUtc,
                    StillCurrentAsync, cancellationToken).ConfigureAwait(false) ? details : [];

                // Read-committed transactions can see a withdrawal, rebind or edit
                // between receipt checks. Re-read all source and revision evidence
                // together. The ordered details and the unordered proofs must match.
                async Task<bool> StillCurrentAsync(IReadOnlyList<Neo4jIdentityDecisionRepository.PersonKeyProof> directory,
                    IdentityDecision? correction)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var now = _clock.GetUtcNow();
                    var instant = now < nowUtc ? nowUtc : now;
                    if (correction is not null && (details.Length != 1 || directory.Count != 1 ||
                        statement != PersonDetailQueries.RelatedWithDeclaration)) return false;
                    string query = directory.Count == 0 ? statement : IdentityEvidenceQueries.CheckExactVersions +
                        (correction is null ? statement : PersonDetailQueries.RelatedAfterCorrection);
                    var args = ActionParameters(scope, instant, directory);
                    bool addition = scope.RequireAdditivePair && directory.Count == 2;
                    if (addition)
                    {
                        args["activityIds"] = details.Select(f => f.FactId).ToArray();
                        args["roleIds"] = new[] { currentRole.FactId };
                        query = SubjectReplacementQueries.WithOrderedActivities(query);
                    }
                    var check = await runner.RunAsync(query, (object)args).ConfigureAwait(false);
                    var fresh = await check.ToListAsync().ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (fresh is not [var row] || !Eligible(row) ||
                        addition && !OrderedActivitiesMatch(row, details) ||
                        !SameClaim(currentRole, MapToFact(row["role"].As<Dictionary<string, object>>(), null))) return false;
                    var live = row["details"].As<List<object>>();
                    if (live.Count != details.Length || live.Where((item, index) =>
                            !SameClaim(details[index], MapToFact(item.As<Dictionary<string, object>>(), null))).Any())
                        return false;
                    if (correction is not null && (PersonQualifier.CurrentStatement(correction.Context) is not { } source ||
                        row["corrections"].As<List<Dictionary<string, object>>>() is not [var retired] ||
                        !KeyedCorrectionMatches(retired, ownerId, correction, details[0], source.Text))) return false;
                    var claims = row["proofs"].As<List<Dictionary<string, object>>>();
                    return claims.Count == proofs.Count && proofs.All(proof => claims.Any(claim =>
                        claim.Count == proof.Count && proof.All(field => claim.TryGetValue(field.Key, out var value) &&
                            Equals(field.Value, value))));

                    static bool SameClaim(Fact before, Fact after) =>
                        RelatedPersonRoute.SameEvidence(before, after) &&
                        SourceQuoteMetadata.SameVerifiedRange(before.Metadata, after.Metadata);
                }
            }
            if (route.PossibleTargets is not null && rows.Any(row => row["independent"] is not true))
                return Array.Empty<Fact>();
            return rows.Select(row => MapToFact(row["f"].As<Dictionary<string, object>>(), null)).ToArray();
        }
    }

    public async Task<IReadOnlyList<PersonIdentity>> GetPersonIdentitiesAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit), "Person identity reads are bounded to 1000.");
        if (limit == 0) return Array.Empty<PersonIdentity>();
        if (!_identityEventDetailsEnabled)
            throw new NotSupportedException("Enable and migrate identity-evidence before requesting person details.");
        var parameters = new Dictionary<string, object?>
        {
            ["limit"] = limit, ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.Identities, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<PersonIdentity>)rows.Select(row => new PersonIdentity
            {
                EntityId = row["id"].As<string>(), Surfaces = row["surfaces"].As<List<string>>(), Confirmed = row["confirmed"].As<bool>(),
                Complete = row["complete"].As<bool>(),
            }).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PersonNamesPage> GetPersonNamesPageAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(limit), "Person name pages are bounded to 1000.");
        if (limit == 0) return new PersonNamesPage { People = [] };
        if (!_identityEventDetailsEnabled)
            throw new NotSupportedException("Enable and migrate identity-evidence before requesting person details.");
        var parameters = new Dictionary<string, object?>
        {
            ["limit"] = limit, ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.NamesPage, parameters).ConfigureAwait(false);
            var row = await cursor.SingleAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (row["reached"].As<bool>()) return new PersonNamesPage { People = [], BoundReached = true };
            return new PersonNamesPage
            {
                People = [.. row["rows"].As<List<Dictionary<string, object>>>().Select(person => new PersonIdentity
                {
                    EntityId = person["id"].As<string>(), Surfaces = person["surfaces"].As<List<string>>(),
                    Complete = person["complete"].As<bool>(), Confirmed = false,
                })],
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<NamedPersonDetails> GetNamedPersonDetailsAsync(IReadOnlyList<string> candidateIds,
        IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidateIds); ArgumentNullException.ThrowIfNull(excludeFactIds);
        if (candidateIds.Count > 16 || excludeFactIds.Count > 512 || limit is < 0 or > 64)
            throw new ArgumentOutOfRangeException(nameof(limit), "Named person input exceeds its bounds.");
        foreach (var id in candidateIds.Concat(excludeFactIds))
            if (string.IsNullOrWhiteSpace(id) || id.Length > 4096) throw new ArgumentException("Invalid identifier.");
        if (candidateIds.Count == 0 || limit == 0) return new NamedPersonDetails { NamedIds = [], Facts = [] };
        if (!_identityEventDetailsEnabled)
            throw new NotSupportedException("Enable and migrate identity-evidence before requesting person details.");
        var parameters = new Dictionary<string, object?>
        {
            ["candidateIds"] = candidateIds.Distinct(StringComparer.Ordinal).ToArray(),
            ["excludeIds"] = excludeFactIds.Distinct(StringComparer.Ordinal).ToArray(),
            ["limit"] = limit, ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
            ["now"] = _clock.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture)
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.Named, parameters).ConfigureAwait(false);
            var row = await cursor.SingleAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new NamedPersonDetails
            {
                NamedIds = row["named"].As<List<string>>(),
                Facts = [.. row["facts"].As<List<Dictionary<string, object>>>().Select(fact => MapToFact(fact, null))],
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetPersonNamesAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 0 or > 10_000) throw new ArgumentOutOfRangeException(nameof(limit), "Person name reads are bounded to 10,000.");
        if (limit == 0) return Array.Empty<string>();
        if (!_identityEventDetailsEnabled)
            throw new NotSupportedException("Enable and migrate identity-evidence before requesting person details.");
        var parameters = new Dictionary<string, object?>
        {
            ["limit"] = limit, ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
            // REV4-1: the people read's own bound (GetPersonIdentitiesAsync takes at most 1,000).
            ["people"] = 1000,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.Names, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<string>)rows.Select(row => row["spelling"].As<string>()).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PersonHolder>> GetPersonHoldersAsync(IReadOnlyList<string> holderIds, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(holderIds);
        if (holderIds.Count > 12) throw new ArgumentOutOfRangeException(nameof(holderIds), "Holder reads are bounded to 12 people.");
        foreach (var id in holderIds)
            if (string.IsNullOrWhiteSpace(id) || id.Length > 4096) throw new ArgumentException("Invalid identifier.");
        if (holderIds.Count == 0) return Array.Empty<PersonHolder>();
        var parameters = new Dictionary<string, object?>
        {
            ["holderIds"] = holderIds.Distinct(StringComparer.Ordinal).ToArray(),
            ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.Holders, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<PersonHolder>)rows.Select(row =>
            {
                var entity = Neo4jEntityRepository.MapToEntity(row["entity"].As<IReadOnlyDictionary<string, object>>(), null);
                var known = row["known"].As<List<Dictionary<string, object>>>()
                    .Select(fact => ((string?)fact["subject"].As<string>(), (string?)fact["predicate"].As<string>(), (string?)fact["object"].As<string>()));
                var texts = row["texts"].As<List<string>>();
                return new PersonHolder
                {
                    Entity = entity, Confirmed = row["confirmed"].As<bool>(),
                    KnownAs = AgentMemory.Core.Resolution.IdentityRelationCue.FromFactsAndSources(entity, known, texts),
                    PairedWith = [.. row["paired"].As<List<object>>().Select(value => value?.ToString()).OfType<string>()
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                };
            }).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Fact>> GetPersonDetailsAsync(IReadOnlyList<string> personEntityIds,
        IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(personEntityIds); ArgumentNullException.ThrowIfNull(excludeFactIds);
        if (personEntityIds.Count > 3 || excludeFactIds.Count > 512 || limit is < 0 or > 64)
            throw new ArgumentOutOfRangeException(nameof(limit), "Person detail input exceeds its bounds.");
        foreach (var id in personEntityIds.Concat(excludeFactIds))
            if (string.IsNullOrWhiteSpace(id) || id.Length > 4096) throw new ArgumentException("Invalid identifier.");
        if (personEntityIds.Count == 0 || limit == 0) return Array.Empty<Fact>();
        if (!_identityEventDetailsEnabled)
            throw new NotSupportedException("Enable and migrate identity-evidence before requesting person details.");
        var parameters = new Dictionary<string, object?>
        {
            ["personIds"] = personEntityIds.Distinct(StringComparer.Ordinal).ToArray(),
            ["excludeIds"] = excludeFactIds.Distinct(StringComparer.Ordinal).ToArray(),
            ["limit"] = limit, ["hasOwner"] = scope?.OwnerId is not null, ["ownerId"] = scope?.OwnerId, ["includeShared"] = scope?.IncludeShared ?? false,
            ["now"] = _clock.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture)
        };
        return await _tx.ReadSingleAsync(async runner =>
        {
            var cursor = await runner.RunAsync(PersonDetailQueries.Read, parameters).ConfigureAwait(false);
            var rows = await cursor.ToListAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (IReadOnlyList<Fact>)rows.Select(row => MapToFact(row["f"].As<Dictionary<string, object>>(), null)).ToArray();
        }, cancellationToken).ConfigureAwait(false);
    }
}
