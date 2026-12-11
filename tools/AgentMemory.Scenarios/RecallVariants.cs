using System.Reflection;
using System.Runtime.ExceptionServices;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Scenarios;

/// <summary>
/// R9-ASK-ONLY: the recall options one asking runs under, set from outside the library. A graph arm's memory service is
/// wrapped (only with <c>--ask-variants</c>) so that a recall made while <see cref="Current"/> holds a change runs with the
/// arm's recall options changed by it, through the same prompt path the run's answers use; with nothing set, every call
/// passes through unchanged.
/// </summary>
public class RecallOverride : DispatchProxy
{
    /// <summary>Whether graph arms are wrapped at all (set before they are built).</summary>
    internal static bool Enabled { get; set; }

    /// <summary>The change the recalls of this asking run under; null: the arm's own options.</summary>
    internal static readonly AsyncLocal<Func<RecallOptions, RecallOptions>?> Current = new();

    private IMemoryService _inner = null!;
    private RecallOptions _defaults = null!;

    internal static IMemoryService Wrap(IMemoryService inner, RecallOptions defaults)
    {
        var proxy = Create<IMemoryService, RecallOverride>();
        var self = (RecallOverride)(object)proxy;
        self._inner = inner;
        self._defaults = defaults;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IMemoryRecall.RecallAsync) && args is { Length: > 0 } && args[0] is RecallRequest request
            && Current.Value is { } change)
            // A request left at RecallOptions.Default runs with the host's configured options (EffectiveRecall); so does this.
            args[0] = request with { Options = change(request.Options is null || ReferenceEquals(request.Options, RecallOptions.Default) ? _defaults : request.Options) };
        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>
/// R9-ASK-ONLY: the wave-59 recall options, one switch each, and the ways a finished store is asked again: "all off"
/// (the answer judge on, every switch off), every subset of the switches once, and "all off", each switch alone and all
/// together a second time, since the judge's own call can differ between two askings of the same prompt.
/// </summary>
internal static class RecallVariants
{
    internal sealed record Switch(string Name, Func<RecallOptions, RecallOptions> On);

    internal sealed record Variant(string Name, int Asking, IReadOnlyList<string> On);

    internal static readonly IReadOnlyList<Switch> Switches =
    [
        new("judge-turns", o => o with { NamesakeLineJudgeTurns = true }),
        new("judge-identity", o => o with { NamesakeLineJudgeIdentity = true }),
        new("relationships-by-id", o => o with { RelationshipsByBoundIdentity = true }),
        new("resolve-contested", o => o with { ResolveContestedNames = true }),
    ];

    /// <summary>The judge on and every switch off: what each variant is read against.</summary>
    internal static RecallOptions AllOff(RecallOptions arm) => arm with
    {
        NamesakeLineJudge = true, NamesakeLineJudgeTurns = false, NamesakeLineJudgeIdentity = false, RelationshipsByBoundIdentity = false,
        ResolveContestedNames = false, NamesakeLineJudgePreferences = false,
    };

    /// <summary>The options of one variant on an arm.</summary>
    internal static Func<RecallOptions, RecallOptions> Options(Variant variant) => arm =>
        Switches.Where(s => variant.On.Contains(s.Name)).Aggregate(AllOff(arm), (o, s) => s.On(o));

    /// <summary>Every subset once ("all off" first, "all" last), then "all off", each alone and "all" again.</summary>
    internal static IReadOnlyList<Variant> All()
    {
        var names = Switches.Select(s => s.Name).ToList();
        var once = Enumerable.Range(0, 1 << names.Count)
            .Select(mask => names.Where((_, i) => (mask & (1 << i)) != 0).ToList())
            .OrderBy(on => on.Count).ThenBy(on => string.Join("+", on), StringComparer.Ordinal)
            .Select(on => new Variant(Name(on, names.Count), 1, on)).ToList();
        var again = new List<Variant> { new("all-off", 2, []) };
        again.AddRange(names.Select(n => new Variant(n, 2, [n])));
        again.Add(new("all", 2, names));
        return [.. once, .. again];
    }

    private static string Name(IReadOnlyList<string> on, int all) =>
        on.Count == 0 ? "all-off" : on.Count == all ? "all" : string.Join("+", on);
}
