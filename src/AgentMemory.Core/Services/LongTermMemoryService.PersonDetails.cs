using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;

namespace AgentMemory.Core.Services;

internal sealed partial class LongTermMemoryService
{
    internal IRelatedPersonRepository? RelatedPeople => _factRepo as IRelatedPersonRepository;

    public Task<IReadOnlyList<PersonIdentity>> GetPersonIdentitiesAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetPersonIdentitiesAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetPersonIdentitiesAsync(limit, resolved, cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetPersonNamesAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetPersonNamesAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetPersonNamesAsync(limit, resolved, cancellationToken);
    }

    public Task<PersonNamesPage> GetPersonNamesPageAsync(int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetPersonNamesPageAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetPersonNamesPageAsync(limit, resolved, cancellationToken);
    }

    public Task<NamedPersonDetails> GetNamedPersonDetailsAsync(IReadOnlyList<string> candidateIds,
        IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetNamedPersonDetailsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetNamedPersonDetailsAsync(candidateIds, excludeFactIds, limit, resolved, cancellationToken);
    }

    public Task<IReadOnlyList<RecalledItemEntity>> GetRecalledItemEntitiesAsync(IReadOnlyList<string> factIds,
        IReadOnlyList<string> messageIds, MemoryScope? scope, CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetRecalledItemEntitiesAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetRecalledItemEntitiesAsync(factIds, messageIds, resolved, cancellationToken);
    }

    public Task<IReadOnlyList<PersonHolder>> GetPersonHoldersAsync(IReadOnlyList<string> holderIds, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetPersonHoldersAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetPersonHoldersAsync(holderIds, resolved, cancellationToken);
    }

    public Task<IReadOnlyList<Fact>> GetPersonDetailsAsync(IReadOnlyList<string> personEntityIds,
        IReadOnlyCollection<string> excludeFactIds, int limit, MemoryScope? scope,
        CancellationToken cancellationToken = default)
    {
        var resolved = _isolationPolicy.ResolveReadScope(
            scope, ownerId: null, nameof(GetPersonDetailsAsync), MemoryOperationAccess.Tenant);
        return _factRepo.GetPersonDetailsAsync(personEntityIds, excludeFactIds, limit, resolved, cancellationToken);
    }
}
