using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentMemory.Core;

/// <summary>TRACE-2a registration: the opt-in identity trace sink.</summary>
public static class IdentityTraceServiceCollectionExtensions
{
    /// <summary>Registers <paramref name="sink"/> to receive identity trace records. Not calling this leaves tracing off.</summary>
    public static IServiceCollection AddIdentityTrace(this IServiceCollection services, IIdentityTraceSink sink)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sink);
        services.Replace(ServiceDescriptor.Singleton(sink));
        return services;
    }
}

/// <summary>Emits a record to a sink that may be absent; a failing sink never fails the write.</summary>
internal static class IdentityTrace
{
    public static void Emit(IIdentityTraceSink? sink, IdentityTraceRecord record)
    {
        if (sink is null) return;
        try { sink.Record(record); }
        catch (Exception) { /* A trace is an observer: it never changes or fails a decision. */ }
    }

    public static long Start() => Stopwatch.GetTimestamp();

    public static double ElapsedMs(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;

    /// <summary>The candidate list of a plan: id, strongest similarity, rank, and the signals that selected it. Ids and codes only.</summary>
    public static IReadOnlyList<IdentityTraceCandidate> Candidates(IReadOnlyList<IdentityCandidate> candidates)
    {
        var list = new List<IdentityTraceCandidate>(candidates.Count);
        for (var i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            var s = c.Signals;
            var codes = new List<string>(4);
            if (s.FuzzySimilarity is not null) codes.Add("fuzzy");
            if (s.SemanticSimilarity is not null) codes.Add("semantic");
            if (s.ContextSimilarity is not null) codes.Add("context");
            if (s.ContextRooted) codes.Add("context_rooted");
            if (s.WriterOffered) codes.Add("writer_offered");
            if (c.VerifiedKeys.Count > 0) codes.Add("verified_key");
            var score = Math.Max(Math.Max(s.FuzzySimilarity ?? 0, s.SemanticSimilarity ?? 0), s.ContextSimilarity ?? 0);
            list.Add(new(c.Entity.EntityId, score, i + 1, string.Join(',', codes)));
        }
        return list;
    }
}
