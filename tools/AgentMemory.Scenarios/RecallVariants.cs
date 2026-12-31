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

    /// <summary>
    /// READERS-TOGETHER (<c>--ask-readers-together</c>, strategy review 11 section 2.5 row 1): every asked variant sets
    /// <see cref="RecallOptions.ReadersTogether"/> to this switch, so its reader calls that do not need each other start
    /// together with it and one after another without it, whatever the arm's preset says.
    /// </summary>
    internal static bool ReadersTogether { get; set; }

    /// <summary>
    /// The identity adjudicator's in-flight bound for the graph arms: one call at a time, as every recorded run had (none
    /// recorded a refused call), and three with <see cref="ReadersTogether"/>, so the lane, the anchor and the past-message
    /// reader are not refused when they start together.
    /// </summary>
    internal static int AdjudicatorInFlight => ReadersTogether ? 3 : 1;

    /// <summary>The change the recalls of this asking run under; null: the arm's own options.</summary>
    internal static readonly AsyncLocal<Func<RecallOptions, RecallOptions>?> Current = new();

    /// <summary>
    /// QUOTE-LINE, corrected: the host's memory-level projection, shown to <see cref="Current"/> while it runs. A recall's own
    /// <see cref="RecallOptions.Projection"/> replaces the memory-level one, so a variant that adds a projection feature must
    /// start from this one, or it also drops what the host turned on (the supersession notes).
    /// </summary>
    internal static readonly AsyncLocal<MemoryProjectionOptions?> HostProjection = new();

    private IMemoryService _inner = null!;
    private RecallOptions _defaults = null!;
    private MemoryProjectionOptions? _projection;

    internal static IMemoryService Wrap(IMemoryService inner, RecallOptions defaults, MemoryProjectionOptions? projection = null)
    {
        var proxy = Create<IMemoryService, RecallOverride>();
        var self = (RecallOverride)(object)proxy;
        self._inner = inner;
        self._defaults = defaults;
        self._projection = projection;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IMemoryRecall.RecallAsync) && args is { Length: > 0 } && args[0] is RecallRequest request
            && Current.Value is { } change)
        {
            // A request left at RecallOptions.Default runs with the host's configured options (EffectiveRecall); so does this.
            HostProjection.Value = _projection;
            try
            {
                var changed = change(request.Options is null || ReferenceEquals(request.Options, RecallOptions.Default) ? _defaults : request.Options);
                // The run's switch decides for every asked variant, whatever the arm's preset says (the evidence-selection preset
                // starts its readers together since 26 Dec): every recorded read asked one at a time.
                args[0] = request with { Options = changed with { ReadersTogether = ReadersTogether } };
            }
            finally { HostProjection.Value = null; }
        }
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
        new("relationships-by-id", o => o with { RelationshipsByBoundIdentity = true }),
        new("resolve-contested", o => o with { ResolveContestedNames = true }),
    ];

    /// <summary>The judge on and every switch off: what each variant is read against.</summary>
    internal static RecallOptions AllOff(RecallOptions arm) => arm with
    {
        NamesakeLineJudge = true, NamesakeLineJudgeTurns = false, RelationshipsByBoundIdentity = false,
        ResolveContestedNames = false, NamesakeLineJudgePreferences = false,
    };

    /// <summary>The options of one variant on an arm.</summary>
    /// <remarks>
    /// A variant leaves <see cref="RecallOptions.ReadersTogether"/> as the arm has it, even one built from the host preset
    /// (which starts its readers together since 26 Dec); the run's <c>--ask-readers-together</c> switch decides it for every
    /// asked recall (<see cref="RecallOverride.ReadersTogether"/>).
    /// </remarks>
    internal static Func<RecallOptions, RecallOptions> Options(Variant variant) => variant.Apply is { } apply
        ? arm => apply(AllOff(arm)) with { ReadersTogether = arm.ReadersTogether }
        : arm => Switches.Where(s => variant.On.Contains(s.Name)).Aggregate(AllOff(arm), (o, s) => s.On(o)) with { ReadersTogether = arm.ReadersTogether };

    /// <summary>
    /// AREAS-SEALED-RUN (18-areas/08-sealed-run-register.md section 3), <c>--ask-variants areas</c>: A, the judge on with
    /// preference lines and the reranker off (read against); A again; P, preference lines on; RP, preference lines and the
    /// reranker on (the arm's own pool: unset is the library's default with the scorer registered); O, the judge off and the
    /// reranker off; OR, the judge off and the reranker on. The wave-59 switches stay off in every one.
    /// </summary>
    internal static IReadOnlyList<Variant> Areas(bool select = false, bool picks = false, bool past = false,
        bool partly = false, bool kept = false, bool lane = false,
        bool relation = false, bool depth = false, bool harvest = false, bool edges = false, bool pastJudged = false, bool quotes = false, bool keptThree = false, bool oneGate = false, bool detailsOn = false, bool editor = false, bool editorEvery = false, bool editorHop = false, bool editorHopRank = false, bool profileGate = false, bool recommended = false, bool laneOff = false, bool entitiesAfterPicks = false, bool readerComplete = false, bool fill = false, bool judgeAll = false, bool pickCap = false, bool historyNotes = false) =>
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
        // REFERENT-LANE (--ask-referent-lane with --ask-past-kept, iteration 415): S60PEWK with the facts of whom the question
        // refers to, as the owner's own lines settle it, offered to the reader after its pool (ten of them). Built from the
        // host preset RecallOptions.WithMeasuredSelection(), so the preset is what the sealed reads ran.
        .. select && picks && past && partly && kept && lane
            ? new Variant[]
            {
                new("S60PEWKL", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane"], o => o with { NamesakeLineJudge = true, NamesakeLineJudgePreferences = false, FactRerankPool = RecallOptions.DefaultFactSelectionPool, FactSelectionReader = true, FactSelectionPicksOnly = true, PastConversationMessages = 10, PastMessagesWithheldWhenPartlyCorrected = true, PastMessagesKept = 6, FactSelectionReferentLane = 10 }),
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
                new("S60PEWKLAE", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges"], o => Measured(o)),
            }
            : [],
        // PAST-JUDGED (--ask-past-judged with the shipped stack, strategy review 8 rank 1): S60PEWKLAE with the line judge
        // also shown the recalled turns that say a name in play (RecallOptions.NamesakeLineJudgeTurns).
        .. select && picks && past && partly && kept && lane && relation && edges && pastJudged
            ? new Variant[]
            {
                new("S60PEWKLAET", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "judge-turns"], o => Measured(o) with { NamesakeLineJudgeTurns = true }),
            }
            : [],
        // QUOTE-LINE (--ask-source-quotes with the shipped stack): S60PEWKLAE with the projection's source sentence on each
        // fact line (MemoryProjectionOptions.AttachSourceQuotes), for the detail a triple dropped and its sentence kept. The
        // host's projection is kept and the sentence added to it: the first variant (S60PEWKLAEQ, 23 Dec) set a projection of
        // its own, which replaced the host's and so also dropped the supersession notes; it is retired.
        .. select && picks && past && partly && kept && lane && relation && edges && quotes
            ? new Variant[]
            {
                new("S60PEWKLAES", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "source-quotes"], o => Measured(o) is var m ? m with { Projection = (RecallOverride.HostProjection.Value ?? m.Projection) with { AttachSourceQuotes = true } } : m),
            }
            : [],
        // KEPT-3 (--ask-past-kept3 with the shipped stack, strategy review 8 rank 2): S60PEWKLAE keeping three of the past
        // reader's picks instead of six (RecallOptions.PastMessagesKept); six stays only if it measures +4 or more.
        .. select && picks && past && partly && kept && lane && relation && edges && keptThree
            ? new Variant[]
            {
                new("S60PEWKLAE3", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept-3", "referent-lane", "relation-anchor", "relation-edges"], o => Measured(o) with { PastMessagesKept = 3 }),
            }
            : [],
        // LANE-DEPTH on the shipped stack (--ask-lane-depth with --ask-edges, strategy REGISTER LEGO-RETEST, block 416):
        // S60PEWKLAE with the referent lane offering up to 40 of the referent's facts, so it pairs with S60PEWKLAE on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && depth
            ? new Variant[]
            {
                new("S60PEWKLAED", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "lane-depth"], o => Measured(o) with { FactSelectionReferentLane = 40 }),
            }
            : [],
        // ONE-GATE (--ask-one-gate with the shipped stack, strategy REGISTER ONE-GATE): S60PEWKLAE without the two recall
        // steps that add facts after the reader has chosen (RecallOptions.PersonDetails and EventDetails, which the
        // identity arm turns on), so the facts block holds only what the reader picked. Kept 24 Dec 2026: it equals the
        // host preset from then on.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate
            ? new Variant[]
            {
                new("S60PEWKLAEG", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false }),
            }
            : [],
        // LANE-OFF (--ask-lane-off with the shipped stack, strategy review 11 step 3): S60PEWKLAEG with the referent lane off
        // (lane_unique on v21s fold 1: 1 prompt of 100 on each read), the relation anchor kept; pairs with S60PEWKLAEG on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff
            ? new Variant[]
            {
                new("S60PEWKAEG", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off"], o => Preset(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0 }),
            }
            : [],
        // ENTITIES-AFTER-PICKS (--ask-entities-after-picks with --ask-lane-off, strategy BLOCK-CEILING, 28 Dec): S60PEWKAEG with
        // RecallOptions.FactSelectionDropsEntities on, so the entities block leaves once the reader's reply was read; pairs with
        // S60PEWKAEG on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks
            ? new Variant[]
            {
                new("S60PEWKAEGN", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks"], o => Stack(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0 }),
            }
            : [],
        // READER-COMPLETE (--ask-reader-complete with the ENTITIES-AFTER-PICKS stack, strategy REGISTER 29 Dec): S60PEWKAEGN
        // with RecallOptions.FactSelectionComplete on, so the reader keeps every line a gathering question needs; pairs with
        // S60PEWKAEGN on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks && readerComplete
            ? new Variant[]
            {
                new("S60PEWKAEGNC", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks", "reader-complete"], o => Stack(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0, FactSelectionComplete = true }),
            }
            : [],
        // SELECT-FILL (--ask-select-fill with the ENTITIES-AFTER-PICKS stack, strategy REGISTER 29 Dec): S60PEWKAEGN with
        // RecallOptions.FactSelectionPicksOnly off, so the search's order fills what the reader did not pick; pairs with
        // S60PEWKAEGN on one store (the reader's request is the same, so its recorded replies replay).
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks && fill
            ? new Variant[]
            {
                new("S60PEWKAEGNF", 1, ["selection", "pool-60", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks", "select-fill"], o => Stack(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0, FactSelectionPicksOnly = false }),
            }
            : [],
        // JUDGE-ALL (--ask-judge-all with the ENTITIES-AFTER-PICKS stack, strategy REGISTER 30 Dec): S60PEWKAEGN with the
        // namesake judge also reading the recalled turns (the past-message picks among them) and preferences, so every recalled
        // line kind passes the one gate. On v25s fold 0, 11 of read G's 17 namesake prompts with a wrong person's item carried
        // it on a turn or a preference the judge was never shown. Pairs with S60PEWKAEGN on one store (the fact reader's
        // request is the same, so its recorded replies replay).
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks && judgeAll
            ? new Variant[]
            {
                new("S60PEWKAEGNJ", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks", "judge-all"], o => Stack(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0, NamesakeLineJudgeTurns = true, NamesakeLineJudgePreferences = true }),
            }
            : [],
        // PICK-CAP (--ask-pick-cap with the ENTITIES-AFTER-PICKS stack, strategy REGISTER 30 Dec): S60PEWKAEGN keeping up to
        // 20 of the reader's picks (RecallOptions.FactSelectionPickCap), not the first MaxFacts. Pairs with S60PEWKAEGN on one
        // store; no model request changes before the answer. The host preset since it joined the preset (30 Dec).
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks && pickCap
            ? new Variant[]
            {
                new("S60PEWKAEGNM", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks", "pick-cap"], o => o.WithMeasuredSelection() with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0 }),
            }
            : [],
        // HISTORY-NOTES (--ask-history-notes with the ENTITIES-AFTER-PICKS stack, strategy REGISTER 31 Dec): S60PEWKAEGN with the
        // fact reader shown each pooled line's supersession note (RecallOptions.FactSelectionHistoryNotes), as the prompt renders it.
        // Pairs with S60PEWKAEGN on one store; only reader requests whose pool holds a fact with a predecessor change.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && laneOff && entitiesAfterPicks && historyNotes
            ? new Variant[]
            {
                new("S60PEWKAEGNH", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "relation-anchor", "relation-edges", "one-gate", "lane-off", "entities-after-picks", "history-notes"], o => Stack(o) with { PersonDetails = false, EventDetails = false, FactSelectionReferentLane = 0, FactSelectionHistoryNotes = true }),
            }
            : [],
        // PROFILE-GATE (--ask-profile-gate with the shipped stack, strategy review 10 step 2c): S60PEWKLAEG with
        // RecallOptions.FactSelectionProfileMinPicks = 3, so the profile block yields once the reader kept three of its picks;
        // pairs with S60PEWKLAEG on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && oneGate && profileGate
            ? new Variant[]
            {
                new("S60PEWKLAEGF", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate", "profile-gate"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false, FactSelectionProfileMinPicks = 3 }),
            }
            : [],
        // EVIDENCE-EDITOR (--ask-evidence-editor with the shipped stack, strategy REGISTER EDITOR-BUILD): S60PEWKLAEG with
        // RecallOptions.ContestedEvidenceEditor on, so a question naming a contested person gets its evidence written by the
        // identity reader from the recalled lines and their sessions; pairs with S60PEWKLAEG on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && editor
            ? new Variant[]
            {
                new("S60PEWKLAEGX", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate", "evidence-editor"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false, ContestedEvidenceEditor = true }),
            }
            : [],
        // EDITOR-LIB4 (--ask-editor-every, and --ask-editor-hop with it; strategy REGISTER EDITOR-ALLQ and EDITOR-HOP): the
        // editor on every question (XA), then with the name hop as well (XAH); each step changes one switch against the one
        // before, so they pair with S60PEWKLAEGX on one store.
        .. select && picks && past && partly && kept && lane && relation && edges && editor && editorEvery
            ? new Variant[]
            {
                new("S60PEWKLAEGXA", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate", "evidence-editor", "editor-every"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false, ContestedEvidenceEditor = true, EvidenceEditorEveryQuestion = true }),
            }
            : [],
        .. select && picks && past && partly && kept && lane && relation && edges && editor && editorEvery && editorHop
            ? new Variant[]
            {
                new("S60PEWKLAEGXAH", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate", "evidence-editor", "editor-every", "editor-hop"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false, ContestedEvidenceEditor = true, EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true }),
            }
            : [],
        .. select && picks && past && partly && kept && lane && relation && edges && editor && editorEvery && editorHop && editorHopRank
            ? new Variant[]
            {
                new("S60PEWKLAEGXAHR", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "one-gate", "evidence-editor", "editor-every", "editor-hop", "editor-hop-rank"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = false, EventDetails = false, ContestedEvidenceEditor = true, EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true, EvidenceEditorHopByQuestion = true }),
            }
            : [],
        // V20-VALIDATE (--ask-details-on with the shipped stack, strategy review 9): the stack with both post-selection detail
        // steps on whatever the arm sets. A store built through the host preset has them off, so there S60PEWKLAE equals
        // S60PEWKLAEG; this is ONE-GATE's control on such a store, and equals S60PEWKLAE on an arm that sets both.
        .. select && picks && past && partly && kept && lane && relation && edges && detailsOn
            ? new Variant[]
            {
                new("S60PEWKLAEP", 1, ["selection", "pool-60", "picks-only", "past-messages", "past-partly", "past-kept", "referent-lane", "relation-anchor", "relation-edges", "details-on"], o => Preset(o) with { FactSelectionReferentLane = MeasuredLane, PersonDetails = true, EventDetails = true }),
            }
            : [],
        // DEFAULT-EVIDENCE (--ask-recommended, strategy review 10 step 3): today's MemoryOptions.CreateRecommended() recall as it
        // ships, with only the request's scope kept, so the lean preset pairs with Recommended on one store (recall only; it
        // makes no model call).
        .. recommended
            ? new Variant[] { new("REC", 1, ["recommended"], o => AgentMemory.Abstractions.Options.MemoryOptions.CreateRecommended().Recall with { Scope = o.Scope }) }
            : [],
    ];

    /// <summary>
    /// The shipped stack as the sealed reads measured it (S60PEWKLAE): the host preset <c>RecallOptions.WithMeasuredSelection()</c>
    /// with the arm's own person and event detail steps and the referent lane (<see cref="MeasuredLane"/>). The preset turns both off since ONE-GATE (24 Dec 2026); the
    /// variants named before then keep their meaning, so a replay of an earlier store asks what was measured.
    /// </summary>
    internal static RecallOptions Measured(RecallOptions o) =>
        Preset(o) with { PersonDetails = o.PersonDetails, EventDetails = o.EventDetails, FactSelectionReferentLane = MeasuredLane };

    /// <summary>
    /// The host preset as every variant before ENTITIES-AFTER-PICKS (28 Dec 2026) measured it: <c>RecallOptions.WithMeasuredSelection()</c>
    /// with <c>FactSelectionDropsEntities</c> off, which the preset turns on since then, and <c>FactSelectionPickCap</c> off (PICK-CAP,
    /// 30 Dec). Only S60PEWKAEGNM asks the preset itself (S60PEWKAEGN did from 28 to 30 Dec, see <see cref="Stack"/>), so a
    /// replay of an earlier store asks what was measured.
    /// </summary>
    internal static RecallOptions Preset(RecallOptions o) => o.WithMeasuredSelection() with { FactSelectionDropsEntities = false, FactSelectionPickCap = 0 };

    /// <summary>
    /// The host preset as S60PEWKAEGN and the variants built on it measured it, 28 to 30 Dec 2026: <c>RecallOptions.WithMeasuredSelection()</c>
    /// with <c>FactSelectionPickCap</c> off, which the preset sets since PICK-CAP (30 Dec). S60PEWKAEGNM asks the preset itself from then on.
    /// </summary>
    internal static RecallOptions Stack(RecallOptions o) => o.WithMeasuredSelection() with { FactSelectionPickCap = 0 };

    /// <summary>
    /// The referent lane's size in the host preset until LANE-OFF (27 Dec 2026), when the preset dropped the lane. The
    /// variants named with it (the L after S60PEWK) keep it, so a replay of an earlier store asks what was measured.
    /// </summary>
    internal const int MeasuredLane = 10;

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
