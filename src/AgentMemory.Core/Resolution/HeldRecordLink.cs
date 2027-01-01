using System.Security.Cryptography;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// Following a held record (HELD-FOLLOW): the one link step the held-record pass and the owner's answers (identity questions) share. A
/// held record's decision is always the same one: its id, observation and key follow the record, so whoever decides a record first
/// decides it for good (the pass skips a record that has one). The step saves a decision for the record (its message as the source, its
/// said name and type as the observation, its facts bound by role) proposing the given candidates, then the caller reviews it.
/// </summary>
internal sealed class HeldRecordLink(IIdentityDecisionRepository decisions, IEntityRepository entities, IFactRepository facts,
    IdentityConfiguration configuration)
{
    internal const string KeyPrefix = "held-record-pass:";

    /// <summary>The decision a held record is linked by: the same for every decider.</summary>
    internal static string DecisionId(string recordId) => "held-record-pass-decision-" + Hash(recordId)[..32];

    /// <summary>The observation entity of a held record's decision: the person the record becomes when no candidate is it.</summary>
    internal static string ObservationId(string recordId) => "held-record-pass-observation-" + Hash(recordId)[..32];

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>
    /// The owner's live candidate entities by id, in the order given; null when one is gone or another owner's (a link to it is
    /// refused). Read one at a time, as the pass always read its pick.
    /// </summary>
    internal async Task<IReadOnlyList<Entity>?> TargetsAsync(IReadOnlyList<string> ids, string ownerId, CancellationToken cancellationToken)
    {
        var found = new List<Entity>(ids.Count);
        foreach (var id in ids)
        {
            var target = await entities.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
            if (target is null || !string.Equals(target.OwnerId, ownerId, StringComparison.Ordinal)) return null;
            found.Add(target);
        }
        return found;
    }

    /// <summary>The record's facts bound by role: the owner's live facts of the record's message whose subject or object is its said name.</summary>
    internal async Task<IReadOnlyList<IdentityFactBinding>> BindingsAsync(UnresolvedMention record, string ownerId, CancellationToken cancellationToken)
    {
        var key = MemoryTripleCanonicalizer.CanonicalValue(record.Said);
        var bindings = new List<IdentityFactBinding>();
        foreach (var factId in record.FactIds.Distinct(StringComparer.Ordinal))
        {
            var fact = await facts.GetByIdAsync(factId, cancellationToken).ConfigureAwait(false);
            if (fact is null || !string.Equals(fact.OwnerId, ownerId, StringComparison.Ordinal) || fact.InvalidatedAtUtc is not null) continue;
            if (!fact.SourceMessageIds.Intersect(record.SourceMessageIds, StringComparer.Ordinal).Any()) continue;
            if (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) == key) bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Subject });
            if (MemoryTripleCanonicalizer.CanonicalValue(fact.Object) == key) bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Object });
        }
        return bindings;
    }

    /// <summary>The observation of a record's decision: the words said, with the type said or the first target's.</summary>
    internal static Entity Observation(UnresolvedMention record, string type, string ownerId, DateTimeOffset now) => new()
    {
        EntityId = ObservationId(record.Id), OwnerId = ownerId, Name = record.Said, Type = type,
        Confidence = 1, SourceMessageIds = record.SourceMessageIds, CreatedAtUtc = record.SaidAtUtc ?? now,
    };

    /// <summary>The type of a record's decision: the type it was said as, else the first target's.</summary>
    internal static string TypeOf(UnresolvedMention record, Entity firstTarget) =>
        !string.IsNullOrWhiteSpace(record.SaidType) ? record.SaidType! : firstTarget.Type;

    /// <summary>
    /// Saves the record's pending decision proposing <paramref name="targets"/> (the record's message <paramref name="homeMessageId"/>
    /// and its text as the source, the bindings as support). The store revalidates the candidates; what it keeps pending is in the
    /// returned decision.
    /// </summary>
    internal Task<IdentityDecision> SaveAsync(UnresolvedMention record, IReadOnlyList<Entity> targets, Entity observation,
        IReadOnlyList<IdentityFactBinding> bindings, string homeMessageId, string homeText, DateTimeOffset now, string ownerId,
        CancellationToken cancellationToken) =>
        decisions.SaveAsync(new IdentityDecisionWrite
        {
            Decision = new IdentityDecision
            {
                DecisionId = DecisionId(record.Id), ObservationKey = KeyPrefix + record.Id, Status = IdentityDecisionKind.Pending,
                PendingEntityIds = [.. targets.Select(target => target.EntityId)], Policy = configuration.PolicyFor(observation.Type),
                Observation = observation,
                Context = new()
                {
                    SourceMessageIds = record.SourceMessageIds,
                    Sources = [new() { SourceId = homeMessageId, Text = homeText, OriginIds = [homeMessageId] }],
                },
                CreatedAtUtc = now, UpdatedAtUtc = now,
            },
            ExpectedCandidates = [.. targets.Select(target => new IdentityCandidate { Entity = target })],
            Bindings = bindings,
        }, ownerId, cancellationToken);

    /// <summary>
    /// W3: the save and the reviews after it are separate commits. When a review is refused (or anything else fails after the save), the
    /// pending decision and its observation would stay, and the record would be skipped for good (it has a decision). Withdraws what
    /// the save wrote, while it is still unreviewed, so the record stays held and can be decided again.
    /// </summary>
    internal async Task WithdrawAsync(UnresolvedMention record, string ownerId, CancellationToken cancellationToken)
    {
        try { await decisions.WithdrawPendingDecisionAsync(DecisionId(record.Id), ObservationId(record.Id), ownerId, cancellationToken).ConfigureAwait(false); }
        catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* Nothing more can be done; the link is refused. */ }
    }
}
