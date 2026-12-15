using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private static MemoryContext ExpiredPeriod(RecallRequest request, RecallOptions options,
        DateTimeOffset knownAt, TimeWindow? period, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MemoryContextSection<T> Missed<T>(int limit) => new()
        {
            Diagnostics = options.IncludeDiagnostics
                ? Diagnose<T>(false, limit, [], [], options.MinSimilarityScore, timedOut: limit > 0) : null,
        };
        return new MemoryContext
        {
            SessionId = request.SessionId, AssembledAtUtc = knownAt, BlendMode = options.BlendMode,
            LatencyBudgetExceeded = true, ResolvedTimeWindow = period,
            RecentMessages = Missed<Message>(options.MaxRecentMessages),
            RelevantMessages = Missed<Message>(options.MaxRelevantMessages),
            RelevantEntities = Missed<Entity>(options.MaxEntities),
            RelevantFacts = Missed<Fact>(options.MaxFacts),
            RelevantPreferences = Missed<Preference>(options.MaxPreferences),
            SimilarTraces = Missed<ReasoningTrace>(options.MaxTraces)
        };
    }

    private async Task<(IReadOnlyList<PeriodIdentityFact>? Rows, bool Expired)> ReadPeriodEvidenceAsync(
        TimeWindow? window, DateTimeOffset knownAt, MemoryScope scope, TimeSpan? remaining,
        CancellationToken cancellationToken)
    {
        if (remaining <= TimeSpan.Zero) return ([], true);
        if (!scope.HasOwnerFilter || _longTerm is not LongTermMemoryService { PeriodIdentities: { } repo })
            return (null, false);

        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = TimedAsync("memory.recall.period-evidence", () => repo.ReadPeriodIdentitiesAsync(
            window?.StartUtc ?? DateTimeOffset.MinValue, window?.EndUtc ?? DateTimeOffset.MaxValue,
            knownAt, window is null, PeriodEvidence.PageSize, scope, expiry?.Token ?? cancellationToken));
        if (remaining is { } time && await WaitWithinBudgetAsync([read], time, cancellationToken).ConfigureAwait(false))
        {
            await expiry!.CancelAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return ([], true);
        }
        var rows = await read.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return (rows, false);
    }

    private async Task<(IReadOnlyList<Fact> Facts, IReadOnlyList<RecalledRelationship> Links, bool Expired)>
        AddPeriodDetailsAsync(
        string question, RecallOptions options, IReadOnlyList<Fact> facts, TimeWindow period,
        DateTimeOffset knownAt, MemoryScope scope, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (options.MaxFacts <= 0 || !scope.HasOwnerFilter) return (facts, [], false);
        var people = PersonDetailsOn(options) ? options.MaxPersonDetailFacts : 0;
        var events = EventDetailsOn(options) ? options.MaxEventDetailFacts : 0;
        var identity = options.ExpandFactsByIdentity ? options.MaxIdentityExpandedFacts : 0;
        if (people is < 0 or > 64 || events is < 0 or > 64)
            throw new ArgumentOutOfRangeException(nameof(options), "Detail caps must be between 0 and 64.");
        var readLinks = options.MaxRelationships > 0 || options.MaxConnectionFacts > 0;
        if (people == 0 && events == 0 && identity <= 0 && !readLinks) return (facts, [], false);

        var timer = remaining is null ? null : Stopwatch.StartNew();
        // An undated edge is only uncontradicted if the owner's filings have no date
        // for it. Keep out-of-window filings for that veto, never for expansion.
        var window = readLinks
            ? new TimeWindow { StartUtc = DateTimeOffset.MinValue, EndUtc = DateTimeOffset.MaxValue }
            : period;
        var (history, expired) = await ReadPeriodEvidenceAsync(window, knownAt, scope, remaining, cancellationToken)
            .ConfigureAwait(false);
        if (expired || history is null || history.Count >= PeriodEvidence.PageSize) return (facts, [], expired);
        var rows = history.Where(r => (!readLinks || WithinPeriod(r.Fact, period, knownAt))
            && (options.MaxDerivedFacts is null || !r.Fact.Metadata.IsDerived())).ToArray();

        var expanded = PeriodEvidence.Expand(question, period, facts, rows, people, events, identity);
        if (!readLinks || _longTerm is not LongTermMemoryService { PeriodRelationships: { } source })
            return (expanded, [], false);
        var left = Remaining(remaining, timer);
        if (left <= TimeSpan.Zero) return (expanded, [], true);
        var read = TimedAsync("memory.recall.period-relationships", () => source.ReadPeriodRelationshipsAsync(
            period.StartUtc, period.EndUtc, knownAt, PeriodEvidence.PageSize, scope, cancellationToken));
        if (left is { } time && await WaitWithinBudgetAsync([read], time, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (expanded, [], true);
        }
        var edges = await read.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var available = Math.Max(options.MaxConnectionFacts, people - (expanded.Count - facts.Count));
        var result = PeriodEvidence.Follow(question, period, expanded, rows, edges, available, options.MaxRelationships, history);
        return (result.Facts, result.Links, false);
    }

    // Match PeriodFactQueries after projection. This second check protects the final
    // context even if a future expansion adds evidence outside the selected period.
    internal static bool WithinPeriod(Fact fact, TimeWindow period, DateTimeOffset knownAt)
    {
        if (fact.CreatedAtUtc > knownAt || (fact.InvalidatedAtUtc <= knownAt && fact.InvalidatedReason != "change"))
            return false;
        return OverlapsPeriod(fact, period);
    }

    internal static bool OverlapsPeriod(Fact fact, TimeWindow period)
    {
        if (fact.OccurredOn is not { } at)
            return (fact.ValidFrom is null || fact.ValidFrom <= period.EndUtc)
                && (fact.ValidUntil is null || fact.ValidUntil > period.StartUtc);

        if (fact.OccurredOnPrecision is not (DatePrecision.Year or DatePrecision.Month or DatePrecision.Day))
            return at >= period.StartUtc && at <= period.EndUtc;

        // Compare local calendar components without constructing a successor of 31 December 9999.
        var from = period.StartUtc.ToOffset(at.Offset);
        var until = period.EndUtc.ToOffset(at.Offset);
        static int Value(DateTimeOffset d, DatePrecision precision) => precision switch
        {
            DatePrecision.Year => d.Year,
            DatePrecision.Month => d.Year * 100 + d.Month,
            _ => d.Year * 10000 + d.Month * 100 + d.Day,
        };
        var unit = fact.OccurredOnPrecision;
        return Value(from, unit) <= Value(at, unit) && Value(at, unit) <= Value(until, unit);
    }
}
