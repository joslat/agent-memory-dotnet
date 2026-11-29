using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Services;

/// <summary>What the doctor reads from the store: one seam, so its checks are tested without a database.</summary>
internal interface IMemoryDoctorStore
{
    /// <summary>Time one one-statement read.</summary>
    Task<TimeSpan> TimeOneReadAsync(CancellationToken cancellationToken);
    /// <summary>The server's name, version and edition.</summary>
    Task<string> ServerAsync(CancellationToken cancellationToken);
    /// <summary>Entities whose creation time is stored as text (owner decision D-13).</summary>
    Task<long> TextCreationTimesAsync(string? ownerId, CancellationToken cancellationToken);
    /// <summary>Identity decisions that hold open proposals in the whole store.</summary>
    Task<long> OpenProposalsInStoreAsync(CancellationToken cancellationToken);
}

/// <summary>TOOL-doctor (<see cref="IMemoryDoctor"/>) on Neo4j: read-only, every check reporting why it could not run.</summary>
internal sealed class Neo4jMemoryDoctor : IMemoryDoctor
{
    internal const string FarStoreMs = "25";
    private const double FarStore = 25;
    private const int WarmUp = 3;

    private readonly IMemoryDoctorStore _store;
    private readonly MemoryOptions _memory;
    private readonly Neo4jOptions _neo4j;
    private readonly IServiceProvider _services;

    public Neo4jMemoryDoctor(IMemoryDoctorStore store, IOptions<MemoryOptions> memory, IOptions<Neo4jOptions> neo4j, IServiceProvider services)
    {
        _store = store;
        _memory = memory.Value;
        _neo4j = neo4j.Value;
        _services = services;
    }

    public async Task<MemoryDoctorReport> CheckAsync(MemoryDoctorRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RoundTripSamples is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(request), "RoundTripSamples must be 1 to 200.");
        var owner = string.IsNullOrWhiteSpace(request.OwnerId) ? null : request.OwnerId;
        var findings = new List<MemoryDoctorFinding>();
        if (!await DatabaseAsync(request.RoundTripSamples, findings, cancellationToken).ConfigureAwait(false))
            return new() { OwnerId = owner, Findings = findings };
        Tiers(findings);
        Traps(findings);
        await StoreAsync(owner, findings, cancellationToken).ConfigureAwait(false);
        return new() { OwnerId = owner, Findings = findings };
    }

    /// <summary>The round trip and the server; false when the database cannot be reached (nothing else is then read).</summary>
    private async Task<bool> DatabaseAsync(int samples, List<MemoryDoctorFinding> findings, CancellationToken cancellationToken)
    {
        var times = new List<double>(samples);
        string server;
        try
        {
            server = await _store.ServerAsync(cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < WarmUp; i++) await _store.TimeOneReadAsync(cancellationToken).ConfigureAwait(false);
            for (var i = 0; i < samples; i++)
                times.Add((await _store.TimeOneReadAsync(cancellationToken).ConfigureAwait(false)).TotalMilliseconds);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            findings.Add(new() { Id = "database.unreachable", Severity = MemoryDoctorSeverity.Error,
                Message = $"The database could not be read: {exception.GetType().Name}: {exception.Message}",
                Fix = "Check Neo4jOptions (Uri, Username, Password, Database) and that the server is running." });
            return false;
        }
        times.Sort();
        var median = Percentile(times, 0.5);
        var p95 = Percentile(times, 0.95);
        var far = median > FarStore;
        findings.Add(new()
        {
            Id = "database.round-trip", Severity = far ? MemoryDoctorSeverity.Warning : MemoryDoctorSeverity.Info,
            Message = $"{server}: a one-statement read takes {median:0.0} ms (95th percentile {p95:0.0} ms, {samples} reads). " +
                      "A recall waits for several such reads, a write for more.",
            Fix = far ? $"The store is more than {FarStoreMs} ms away: run it nearer the host. The defaults that keep the count low " +
                        "(the read-note queue, single-statement reads, reads sent together) are worth keeping on." : null
        });
        return true;
    }

    /// <summary>What each leg of memory runs at, as the host would log it on its first write.</summary>
    private void Tiers(List<MemoryDoctorFinding> findings)
    {
        var tiers = _services.GetService<IMemoryTiers>();
        if (tiers is null) return;
        foreach (var tier in tiers.Describe())
        {
            findings.Add(new() { Id = "tier." + tier.Leg, Severity = MemoryDoctorSeverity.Info, Message = tier.ToString() });
            // IBP-7: switched on with nothing that can confirm a repeat, identity stores every mention as a new one.
            if (tier.Leg == MemoryTiers.Identity && tier.Note is { } note &&
                (note.Contains(IdentityActivation.NoConfirmer, StringComparison.Ordinal) ||
                 note.Contains(IdentityActivation.NoConfirmingPolicy, StringComparison.Ordinal)))
                findings.Add(new()
                {
                    Id = "trap.identity-nothing-confirms", Severity = MemoryDoctorSeverity.Warning,
                    Message = "Evidence-based identity is on, but " + (note.Contains(IdentityActivation.NoConfirmer, StringComparison.Ordinal)
                        ? IdentityActivation.NoConfirmer : IdentityActivation.NoConfirmingPolicy) +
                        ". Every repeated name waits as an open proposal, and the same person is split.",
                    Fix = "Register an identity adjudicator (AddAgentMemoryLlmExtraction) or turn on the store-aware writer, and " +
                          "use IdentityResolutionOptions.ApplyConversationalPolicies(); or leave Enabled unset for the automatic mode."
                });
        }
    }

    /// <summary>Settings in this host's own options that cost something.</summary>
    private void Traps(List<MemoryDoctorFinding> findings)
    {
        if (!_memory.UseAccessTrackingQueue && !_memory.DeferAccessTracking)
            findings.Add(new()
            {
                Id = "trap.read-notes-waited-for", Severity = MemoryDoctorSeverity.Warning,
                Message = "Access tracking writes its read note on the recall path (UseAccessTrackingQueue is off), so every recall " +
                          "waits for that write before it returns.",
                Fix = "Set MemoryOptions.UseAccessTrackingQueue = true (the default): the notes are written in the background, many per write."
            });
        if (_neo4j.ConnectionLivenessCheckTimeout is not { } liveness || liveness <= TimeSpan.Zero)
            findings.Add(new()
            {
                Id = "trap.no-idle-check", Severity = MemoryDoctorSeverity.Warning,
                Message = "Neo4jOptions.ConnectionLivenessCheckTimeout is off, so a connection a firewall closed while it was idle can " +
                          "fail the first call after a pause.",
                Fix = "Leave it at its default of two minutes: an idle connection is then tested with one round trip before use."
            });
    }

    private async Task StoreAsync(string? owner, List<MemoryDoctorFinding> findings, CancellationToken cancellationToken)
    {
        var integrity = _services.GetService<IMemoryIntegrityService>();
        if (integrity is not null)
        {
            try
            {
                var report = await integrity.CheckAsync(owner, cancellationToken).ConfigureAwait(false);
                var broken = report.Rules.Where(rule => rule.Violations > 0).ToList();
                foreach (var rule in broken)
                    findings.Add(new()
                    {
                        Id = "store.integrity." + rule.Id,
                        Severity = rule.Severity == MemoryIntegrityRule.Error ? MemoryDoctorSeverity.Error : MemoryDoctorSeverity.Warning,
                        Message = rule.Description, Count = rule.Violations,
                        Fix = "agentmemory integrity" + (owner is null ? "" : $" --owner {owner}") + " lists examples."
                    });
                if (broken.Count == 0)
                    findings.Add(new() { Id = "store.integrity", Severity = MemoryDoctorSeverity.Info,
                        Message = $"All {report.Rules.Count} integrity rules hold." });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                findings.Add(Unread("store.integrity", exception));
            }
        }

        var decisions = _services.GetService<IIdentityDecisionRepository>();
        if (decisions is { IsEnabled: true })
        {
            try
            {
                var open = owner is null
                    ? await _store.OpenProposalsInStoreAsync(cancellationToken).ConfigureAwait(false)
                    : await decisions.CountPendingAsync(owner, cancellationToken).ConfigureAwait(false);
                findings.Add(new()
                {
                    Id = "store.open-proposals", Severity = MemoryDoctorSeverity.Info, Count = open,
                    Message = $"{open} identity decision(s) still hold open proposals (a possible same thing, left for review).",
                    Fix = open == 0 ? null : "Review them (IIdentityDecisionRepository.ListPendingAsync, ReviewAsync), or settle the ones that " +
                        "gathered evidence since (IIdentityProposalSettler)."
                });
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                findings.Add(Unread("store.open-proposals", exception));
            }
        }
        else
            findings.Add(new() { Id = "store.open-proposals", Severity = MemoryDoctorSeverity.Info,
                Message = "Evidence-based identity's store is not enabled here, so there are no identity proposals to count." });

        try
        {
            var text = await _store.TextCreationTimesAsync(owner, cancellationToken).ConfigureAwait(false);
            if (text > 0)
                findings.Add(new()
                {
                    Id = "store.text-creation-times", Severity = MemoryDoctorSeverity.Warning, Count = text,
                    Message = $"{text} entit(ies) hold a creation time stored as text: recall as of a moment and the change windows skip them.",
                    Fix = "Convert them once (the changelog's Upgrading note): MATCH (e:Entity) WHERE e.created_at IS :: STRING " +
                          "SET e.created_at = datetime(e.created_at)"
                });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            findings.Add(Unread("store.text-creation-times", exception));
        }
    }

    private static MemoryDoctorFinding Unread(string id, Exception exception) => new()
    {
        Id = id, Severity = MemoryDoctorSeverity.Warning,
        Message = $"Could not be checked: {exception.GetType().Name}: {exception.Message}"
    };

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        var rank = p * (sorted.Count - 1);
        var low = (int)Math.Floor(rank);
        var high = (int)Math.Ceiling(rank);
        return sorted[low] + (sorted[high] - sorted[low]) * (rank - low);
    }
}

/// <summary>The doctor's reads on Neo4j: each one statement, read-only.</summary>
internal sealed class Neo4jMemoryDoctorStore(INeo4jTransactionRunner runner) : IMemoryDoctorStore
{
    public async Task<TimeSpan> TimeOneReadAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        await runner.ReadSingleAsync(async query =>
        {
            var cursor = await query.RunAsync("RETURN 1 AS one").ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["one"].As<long>();
        }, cancellationToken).ConfigureAwait(false);
        return Stopwatch.GetElapsedTime(started);
    }

    public Task<string> ServerAsync(CancellationToken cancellationToken) => runner.ReadSingleAsync(async query =>
    {
        var cursor = await query.RunAsync(
            "CALL dbms.components() YIELD name, versions, edition RETURN name, versions[0] AS version, edition LIMIT 1").ConfigureAwait(false);
        var row = await cursor.SingleAsync().ConfigureAwait(false);
        return $"{row["name"].As<string>()} {row["version"].As<string>()} ({row["edition"].As<string>()})";
    }, cancellationToken);

    public Task<long> TextCreationTimesAsync(string? ownerId, CancellationToken cancellationToken) => runner.ReadSingleAsync(async query =>
    {
        var cursor = await query.RunAsync(ownerId is null
            ? "MATCH (e:Entity) WHERE e.created_at IS :: STRING RETURN count(e) AS n"
            : "MATCH (e:Entity {owner_id: $owner}) WHERE e.created_at IS :: STRING RETURN count(e) AS n", new { owner = ownerId }).ConfigureAwait(false);
        return (await cursor.SingleAsync().ConfigureAwait(false))["n"].As<long>();
    }, cancellationToken);

    public Task<long> OpenProposalsInStoreAsync(CancellationToken cancellationToken) => runner.ReadSingleAsync(async query =>
    {
        var cursor = await query.RunAsync(
            "MATCH (d:IdentityDecision) WHERE EXISTS { MATCH (d)-[:POSSIBLE_SAME_AS]->(:Entity) } RETURN count(d) AS n").ConfigureAwait(false);
        return (await cursor.SingleAsync().ConfigureAwait(false))["n"].As<long>();
    }, cancellationToken);
}
