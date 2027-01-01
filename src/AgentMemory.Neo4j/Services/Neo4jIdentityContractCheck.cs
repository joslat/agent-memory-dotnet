using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Services;

/// <summary><see cref="IIdentityContractCheck"/> on Neo4j: four read statements in one read transaction.</summary>
internal sealed class Neo4jIdentityContractCheck(INeo4jTransactionRunner tx, TimeProvider clock) : IIdentityContractCheck
{
    /// <summary>I1 counts the subject text only: the store holds no mention record (the said form is off, or nothing was said yet).</summary>
    internal const string NoMentionRecord = "no_mention_record";
    /// <summary>I4 needs each decision's authority rank (and who decided it), which a store written today lacks.</summary>
    internal const string NeedsAuthorityRank = "needs_authority_rank";
    internal const string DecisionsOnly = "decisions_only";

    /// <summary>
    /// I1: the fact count as it always was (named subjects, and those the message does not say). With mention records in the store it
    /// is countable in full and also counts the located mentions whose <c>said</c> is not the characters of their message at their
    /// offsets; without any, it stays partial, for lack of a mention record.
    /// </summary>
    private static IdentityInvariantResult I1(IRecord facts, IRecord mentions)
    {
        var counts = new Dictionary<string, long> { ["named"] = facts["named"].As<long>(), ["subject_not_in_source"] = facts["violations"].As<long>() };
        var held = mentions["mentions"].As<long>();
        if (held == 0)
            return new() { Id = "I1", Countability = IdentityInvariantCountability.Partial, ReasonCode = NoMentionRecord,
                Violations = facts["violations"].As<long>(), Counts = counts };
        counts["mentions"] = held;
        counts["mentions_located"] = mentions["located"].As<long>();
        counts["mention_not_said"] = mentions["violations"].As<long>();
        return new() { Id = "I1", Countability = IdentityInvariantCountability.Full,
            Violations = facts["violations"].As<long>() + mentions["violations"].As<long>(), Counts = counts };
    }

    public async Task<IdentityContractReport> RunAsync(string? ownerId, CancellationToken cancellationToken = default)
    {
        var owner = string.IsNullOrWhiteSpace(ownerId) ? null : ownerId;
        var parameters = new Dictionary<string, object?> { ["ownerId"] = owner };
        var results = await tx.ReadAsync(async runner =>
        {
            async Task<IRecord> One(string query) =>
                await (await runner.RunAsync(query, parameters).ConfigureAwait(false)).SingleAsync().ConfigureAwait(false);

            var i1 = await One(IdentityContractQueries.SubjectNotSaid).ConfigureAwait(false);
            var i1Mentions = await One(IdentityContractQueries.MentionsNotSaid).ConfigureAwait(false);
            var i2 = await One(IdentityContractQueries.DecisionsWithoutProofClass).ConfigureAwait(false);
            var i3 = await One(IdentityContractQueries.ClosesWithoutPremise).ConfigureAwait(false);
            var i4 = await One(IdentityContractQueries.LowerRankAfterHigher).ConfigureAwait(false);
            var i5 = await One(IdentityContractQueries.SubjectsBoundOrHeld).ConfigureAwait(false);
            return new List<IdentityInvariantResult>
            {
                I1(i1, i1Mentions),
                new()
                {
                    Id = "I2", Countability = IdentityInvariantCountability.Full,
                    Violations = i2["violations"].As<long>(),
                    Counts = new Dictionary<string, long> { ["decisions"] = i2["total"].As<long>(), ["without_proof_class"] = i2["violations"].As<long>() }
                },
                new()
                {
                    Id = "I3", Countability = IdentityInvariantCountability.Full,
                    Violations = i3["violations"].As<long>(),
                    Counts = new Dictionary<string, long> { ["closed"] = i3["closed"].As<long>(), ["without_premise"] = i3["violations"].As<long>() }
                },
                I4(i4),
                new()
                {
                    Id = "I5", Countability = IdentityInvariantCountability.Full,
                    Violations = i5["neither"].As<long>(),
                    Counts = new Dictionary<string, long>
                    {
                        ["named"] = i5["named"].As<long>(), ["bound"] = i5["bound"].As<long>(),
                        ["held"] = i5["held"].As<long>(), ["neither"] = i5["neither"].As<long>()
                    }
                },
            };
        }, cancellationToken).ConfigureAwait(false);
        return new IdentityContractReport { OwnerId = owner, CheckedAtUtc = clock.GetUtcNow(), Invariants = results };
    }

    /// <summary>
    /// I4 from the decisions alone: uncountable while no revision carries a rank (proof records off); otherwise partial, since the
    /// lines of the excluded person in a prompt and the facts still filed on the old person need the assisted workload.
    /// </summary>
    private static IdentityInvariantResult I4(IRecord row)
    {
        var ranked = row["ranked"].As<long>();
        if (ranked == 0) return new() { Id = "I4", Countability = IdentityInvariantCountability.None, ReasonCode = NeedsAuthorityRank };
        return new()
        {
            Id = "I4", Countability = IdentityInvariantCountability.Partial, ReasonCode = DecisionsOnly,
            Violations = row["violations"].As<long>(),
            Counts = new Dictionary<string, long> { ["ranked_revisions"] = ranked, ["lower_after_higher"] = row["violations"].As<long>() }
        };
    }
}

/// <summary>Opt-in registration of the identity contract check.</summary>
public static class IdentityContractCheckServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IIdentityContractCheck"/>, a read-only diagnostic that counts violations of five identity invariants.
    /// Nothing else registers it. Needs <c>AddNeo4jAgentMemory</c>.
    /// </summary>
    public static IServiceCollection AddIdentityContractCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddTransient<IIdentityContractCheck, Neo4jIdentityContractCheck>();
        return services;
    }
}
