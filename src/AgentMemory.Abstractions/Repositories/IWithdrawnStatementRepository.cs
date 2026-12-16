using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Repositories;

internal sealed record WithdrawnStatement(string MessageId, string Subject, string Predicate, string Object,
    IReadOnlyDictionary<string, object> Metadata, RetainedStatement? Retained = null);

/// <summary>One still-current fact supported only by the same message.</summary>
internal sealed record RetainedStatement(string Subject, string Predicate, string Object,
    IReadOnlyDictionary<string, object> Metadata);

/// <summary>Optional check of the facts extracted from an owner's recalled messages.</summary>
internal interface IWithdrawnStatementRepository
{
    Task<IReadOnlyList<WithdrawnStatement>> ReadWithdrawnStatementsAsync(
        IReadOnlyList<Message> messages, string ownerId, DateTimeOffset nowUtc, TimeSpan? timeout,
        CancellationToken cancellationToken = default);
}
