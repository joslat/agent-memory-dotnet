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

    /// <summary>One asking: its name, whether it is the first or second asking, the switches it names, and (the areas set)
    /// the options it sets on the arm's own; null: the wave-59 switches named in <paramref name="On"/>.</summary>
    internal sealed record Variant(string Name, int Asking, IReadOnlyList<string> On, Func<RecallOptions, RecallOptions>? Apply = null);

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
    internal static Func<RecallOptions, RecallOptions> Options(Variant variant) => variant.Apply is { } apply
        ? arm => apply(AllOff(arm))
        : arm => Switches.Where(s => variant.On.Contains(s.Name)).Aggregate(AllOff(arm), (o, s) => s.On(o));

    /// <summary>
    /// AREAS-SEALED-RUN (18-areas/08-sealed-run-register.md section 3), <c>--ask-variants areas</c>: A, the judge on with
    /// preference lines and the reranker off (read against); A again; P, preference lines on; RP, preference lines and the
    /// reranker on (the arm's own pool: unset is the library's default with the scorer registered); O, the judge off and the
    /// reranker off; OR, the judge off and the reranker on. The wave-59 switches stay off in every one.
    /// </summary>
    internal static IReadOnlyList<Variant> Areas(bool select = false, bool picks = false, bool past = false, bool yields = false,
        bool reasoning = false, bool connections = false, bool partly = false, bool kept = false, bool one = false, bool lane = false,
        bool relation = false, bool depth = false, bool harvest = false, bool edges = false) =>
    [
        new("A", 1, [], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = 0 }),
        new("A", 2, [], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = 0 }),
        new("P", 1, ["preferences"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = true, FactRerankPool = 0 }),
        new("RP", 1, ["preferences", "reranker"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = true }),
        new("O", 1, ["no-judge"], o => o with { NamesakeLineJudge = false, NamesakeLineJudgePreferences = false, FactRerankPool = 0 }),
        new("OR", 1, ["no-judge", "reranker"], o => o with { NamesakeLineJudge = false, NamesakeLineJudgePreferences = false }),
        // FACT-SELECT (--ask-select only): A with the selection reader choosing from the search's top 40, and from its top 60.
        .. select
            ? new Variant[]
            {
                new("S", 1, ["selection"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = 40, FactSelectionReader = true }),
                // Iteration 353: the measured pool for selection, +2 prompts over 40 on v10 and on v6, none lost.
                new("S60", 1, ["selection", "pool-60"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true }),
            }
            : [],
        // PICKS-ONLY (--ask-select-picks, iteration 376): S60 with the reader's picks only, no fill from the search's order.
        .. select && picks
            ? new Variant[]
            {
                new("S60P", 1, ["selection", "pool-60", "picks-only"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true }),
            }
            : [],
        // EPISODES-STATUS (--ask-past-messages, iteration 381): S60P with the reader choosing among the owner's 10 best past messages.
        .. select && picks && past
            ? new Variant[]
            {
                new("S60PE", 1, ["selection", "pool-60", "picks-only", "past-messages"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10 }),
            }
            : [],
        // PROFILE-YIELDS (--ask-profile-yields, iteration 384): S60PE with no profile block once the reader has picked the facts.
        .. select && picks && past && yields
            ? new Variant[]
            {
                new("S60PEX", 1, ["selection", "pool-60", "picks-only", "past-messages", "profile-yields"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, FactSelectionDropsProfile = true }),
            }
            : [],
        // PAST-REASON (--ask-past-reasoning, iteration 388): S60PE with the past-message reader asking for high reasoning effort.
        .. select && picks && past && reasoning
            ? new Variant[]
            {
                new("S60PER", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-reasoning"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessageReasoning = Microsoft.Extensions.AI.ReasoningEffort.High }),
            }
            : [],
        // CHAIN-POOL (--ask-connections, iteration 389): S60PE with the owner's 40 newest connections in the fact reader's pool.
        .. select && picks && past && connections
            ? new Variant[]
            {
                new("S60PEC", 1, ["selection", "pool-60", "picks-only", "past-messages", "connections"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, FactSelectionConnections = 40 }),
            }
            : [],
        // BOTH (--ask-past-reasoning with --ask-connections, iteration 389): S60PER with the owner's connections too.
        .. select && picks && past && reasoning && connections
            ? new Variant[]
            {
                new("S60PERC", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-reasoning", "connections"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessageReasoning = Microsoft.Extensions.AI.ReasoningEffort.High, FactSelectionConnections = 40 }),
            }
            : [],
        // STALE-SOURCE (--ask-past-partly, iteration 392): S60PE with a past message withheld when any fact from it is closed.
        .. select && picks && past && partly
            ? new Variant[]
            {
                new("S60PEW", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true }),
            }
            : [],
        // PAST-KEPT (--ask-past-kept with --ask-past-partly, iteration 399): S60PEW keeping six of the past-message reader's picks.
        .. select && picks && past && partly && kept
            ? new Variant[]
            {
                new("S60PEWK", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6 }),
            }
            : [],
        // ONE-DECISION (--ask-one-decision with --ask-past-kept, iteration 405): S60PEWK with the facts recall adds after the
        // reader's picks read by the reader with its pool.
        .. select && picks && past && partly && kept && one
            ? new Variant[]
            {
                new("S60PEWKO", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "one-decision"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6 , FactSelectionExpansionRead = true }),
            }
            : [],
        // REFERENT-LANE (--ask-referent-lane with --ask-past-kept, iteration 415): S60PEWK with the facts of whom the question
        // refers to, as the owner's own lines settle it, offered to the reader after its pool (ten of them). Built from the
        // host preset RecallOptions.WithMeasuredSelection(), so the preset is what the sealed reads ran.
        .. select && picks && past && partly && kept && lane
            ? new Variant[]
            {
                new("S60PEWKL", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane"], o => o.WithMeasuredSelection()),
            }
            : [],
        // RELATION-ANCHOR (--ask-relation-anchor with --ask-referent-lane, architecture review 4, rp_pilot.py ASK-SELECT 2 arm
        // a): S60PEWKL with whom the question reaches through another person found among the owner's relation lines, and their
        // strict facts offered to the reader after the lane's.
        .. select && picks && past && partly && kept && lane && relation
            ? new Variant[]
            {
                new("S60PEWKLA", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true }),
            }
            : [],
        // LANE-DEPTH (--ask-lane-depth with --ask-relation-anchor, iteration 416): S60PEWKLA with the lane offering up to 40
        // of the referent's facts the pool lacks, not 10 (the 10 was set on stores of 100 to 250 entities).
        .. select && picks && past && partly && kept && lane && relation && depth
            ? new Variant[]
            {
                new("S60PEWKLAD", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "lane-depth"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 40, FactSelectionRelationAnchor = true }),
            }
            : [],
        // RELATION-ANCHOR with ONE-DECISION (--ask-relation-anchor with --ask-referent-lane and --ask-one-decision): S60PEWKLA
        // with the facts recall adds after the reader's picks read again, told the same "about".
        .. select && picks && past && partly && kept && lane && relation && one
            ? new Variant[]
            {
                new("S60PEWKLAX", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "one-decision"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true, FactSelectionExpansionRead = true }),
            }
            : [],
        // HARVEST (--ask-harvest with the measured stack, strategy review 6 step 2): S60PEWKLA with one part off at a time, so
        // each call it makes is judged by what removing it costs. NOJUDGE: the namesake line judge off (the last step; every
        // call before it is the same request). NOPAST: no past messages (no past-message reader call). NOKEPT: the reader's
        // picks capped at the library default of 3 again (the reader's request does not depend on it).
        .. select && picks && past && partly && kept && lane && relation && harvest
            ? new Variant[]
            {
                new("H-NOJUDGE", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "harvest"], o => o with { NamesakeLineJudge = false, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true }),
                new("H-NOPAST", 1, ["selection", "pool-60", "picks-only", "referent-lane", "relation-anchor", "harvest"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 0, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true }),
                new("H-NOKEPT", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "referent-lane", "relation-anchor", "harvest"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 3, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true }),
            }
            : [],
        // RELATION-EDGES (--ask-edges with the measured stack, strategy iteration 424): S60PEWKLA with the owner's connections
        // in the relation anchor's lines.
        .. select && picks && past && partly && kept && lane && relation && edges
            ? new Variant[]
            {
                new("S60PEWKLAE", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10, FactSelectionRelationAnchor = true, FactSelectionRelationEdges = true }),
            }
            : [],
    ];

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
