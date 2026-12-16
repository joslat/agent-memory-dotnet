using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jFactRepository : IRelatedPersonRepository
{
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
            var statement = route.ActionScope?.CompleteActivities == true ? PersonDetailQueries.RelatedActivities :
                route.ExpectedRole is not null ? PersonDetailQueries.RelatedAction :
                route.PossibleTargets is null ? PersonDetailQueries.Related : PersonDetailQueries.RelatedByBinding;
            object parameters = route.ActionScope is { } check ? new
            {
                ownerId, ownerScope = "owned:" + ownerId, sourceId = route.SourceId, targetId = route.TargetId,
                factId = route.FactId, now = nowUtc.ToString("O"), vetoSubjectKeys = check.SubjectKeys,
                sourceKeys = check.SourceKeys, holderKeys = check.HolderKeys
            } : route.PossibleTargets is null ? new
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
                if (rows.Count != 1 || !SameNames(scope.SourceKeys, rows[0]["sourceNames"].As<List<string>>()) ||
                    !SameNames(scope.HolderKeys, rows[0]["holderNames"].As<List<string>>()) ||
                    rows[0]["predicates"].As<List<string>>().Any(PersonActionEvidence.PossibleWithdrawal) ||
                    rows[0]["unverified"].As<List<string>>().Any(p => PersonActionEvidence.MayAnswer(p, scope.Verb)))
                    return Array.Empty<Fact>();
                var currentRole = MapToFact(rows[0]["role"].As<Dictionary<string, object>>(), null);
                if (!RelatedPersonRoute.SameEvidence(expected, currentRole)) return Array.Empty<Fact>();
                var details = rows[0]["details"].As<List<object>>()
                    .Select(item => MapToFact(item.As<Dictionary<string, object>>(), null)).ToArray();
                if (scope.CompleteActivities && !await SupportedActivitiesAsync(runner, route, ownerId, currentRole, details,
                        rows[0]["proofs"].As<List<Dictionary<string, object>>>(), nowUtc, cancellationToken).ConfigureAwait(false)) return [];
                return details;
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
