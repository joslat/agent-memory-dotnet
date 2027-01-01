using System.Reflection;
using AgentEval.Memory.External.TypedMemEval;
using AgentMemory.LongMemEval;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// 30.9c prereq C: every option the <c>--typedmemeval</c> verb advertises survives its parser and
/// lands on its options record.
/// </summary>
/// <remarks>
/// The discipline is ExtractionSeedCommandLineTests', for the reason that file documents: an
/// option in <c>KnownOptions</c> is a promise that the verb honours it — the argument validator's
/// whole purpose is refusing options that would be ignored, so a name in that list and absent from
/// the options record is the validator lying.
/// </remarks>
public sealed class TypedMemEvalCommandLineTests
{
    private static TypedMemEvalProgram.TypedMemEvalRunOptions Parse(params string[] args)
        => TypedMemEvalProgram.Parse(args);

    [Theory]
    [InlineData("prospective", TypedMemEvalVertical.Prospective)]
    [InlineData("episodic", TypedMemEvalVertical.Episodic)]
    [InlineData("arithmetic", TypedMemEvalVertical.Arithmetic)]
    [InlineData("workingmemory", TypedMemEvalVertical.WorkingMemory)]
    [InlineData("forgetting", TypedMemEvalVertical.Forgetting)]
    public void EachVerticalSlugParsesToItsVertical(string slug, TypedMemEvalVertical expected)
    {
        Parse("--typedmemeval", slug).Verticals.Should().Equal(expected);
    }

    [Fact]
    public void AllRunsEveryVerticalInDeclarationOrder()
    {
        // Read from the descriptor table, never a literal list: when 0.23 (or any later revision)
        // changes the family, this test must keep describing the shipped set.
        Parse("--typedmemeval", "all").Verticals.Should().Equal(
            TypedMemEvalVerticals.All.Select(descriptor => descriptor.Vertical));
    }

    [Fact]
    public void AnUnknownVerticalIsRefusedWithTheKnownSlugs()
    {
        var act = () => Parse("--typedmemeval", "prospektive");

        act.Should().Throw<ArgumentException>()
            .WithMessage("*prospektive*").And.Message.Should().Contain("prospective");
    }

    [Fact]
    public void AMissingVerticalValueIsRefused()
    {
        var act = () => Parse("--typedmemeval");

        act.Should().Throw<ArgumentException>().WithMessage("*--typedmemeval requires a value*");
    }

    [Fact]
    public void DefaultsAreWholeCorpusUnseededSingleRunAgentArm()
    {
        var options = Parse("--typedmemeval", "forgetting");

        options.MaxQuestions.Should().BeNull("null runs the whole corpus, whatever size it ships at");
        options.RandomSeed.Should().BeNull();
        options.AnswerSeed.Should().BeNull();
        options.Runs.Should().Be(1);
        options.Oracle.Should().BeFalse();
        options.Control.Should().BeFalse();
    }

    [Fact]
    public void MaxQuestionsIsCarried()
    {
        Parse("--typedmemeval", "forgetting", "--max-questions", "4", "--random-seed", "1")
            .MaxQuestions.Should().Be(4);
    }

    [Fact]
    public void AnUnseededSampleIsRefusedOnTheMemoryArm()
    {
        // Measured 2027-01-01: the evidence index loads the corpus with the same options as the
        // runner, so an unseeded sample is drawn twice, differently. The runner's question is not in
        // the index, every question ends agent_error, and the run still exits 0.
        var act = () => Parse("--typedmemeval", "temporal", "--max-questions", "3");

        act.Should().Throw<ArgumentException>().WithMessage("*--max-questions*--random-seed*");
    }

    [Fact]
    public void AnUnseededSampleStaysAllowedOnTheOracleArm()
    {
        // The oracle arm builds no evidence index, so there is no second draw to disagree with.
        Parse("--typedmemeval", "temporal", "--max-questions", "3", "--oracle")
            .MaxQuestions.Should().Be(3);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("four")]
    public void MaxQuestionsRefusesNonPositiveOrNonNumericValues(string value)
    {
        var act = () => Parse("--typedmemeval", "forgetting", "--max-questions", value);

        act.Should().Throw<ArgumentException>().WithMessage("*--max-questions*positive*");
    }

    [Theory]
    [InlineData("--random-seed")]
    [InlineData("--answer-seed")]
    public void ASeedMayBeZeroOrNegative_AndNonNumericIsRefusedNotDropped(string option)
    {
        // A sampling seed is not a count; and a value the parser cannot read must stop the run
        // rather than fall back to "unseeded" while the operator believes otherwise.
        int? Of(TypedMemEvalProgram.TypedMemEvalRunOptions options) =>
            option == "--random-seed" ? options.RandomSeed : options.AnswerSeed;

        Of(Parse("--typedmemeval", "forgetting", option, "0")).Should().Be(0);
        Of(Parse("--typedmemeval", "forgetting", option, "-7")).Should().Be(-7);
        var act = () => Parse("--typedmemeval", "forgetting", option, "not-a-number");
        act.Should().Throw<ArgumentException>().WithMessage($"*{option}*integer*");
    }

    /// <summary>
    /// <c>--runs</c> is carried, and BOTH band refusals fire before anything is spent.
    /// </summary>
    /// <remarks>
    /// This test previously asserted that a seeded <c>--runs 3</c> parses. It no longer does, and the
    /// change is the point: measured 2026-09-15, every member of an in-process band ingests into the
    /// SAME store, so the store grows monotonically and the indexed vector path — which takes a
    /// global top-K and filters to the owner afterwards — starves each member worse than the last.
    /// Mean returned fell 4.72 to 1.61 and the scores fell 54.0% to 36.0% against 62.0%
    /// uncontaminated. A band that measures store growth is not a band.
    /// </remarks>
    [Fact]
    public void RunsIsCarried_AndBothBandRefusalsFireBeforeAnySpend()
    {
        Parse("--typedmemeval", "forgetting", "--runs", "1", "--random-seed", "42")
            .Runs.Should().Be(1);

        // TypedMemEvalRunSet.Summarize refuses to band runs that drew different questions; an
        // unseeded multi-run would discover that only AFTER paying for every run. Checked FIRST, so
        // its message is not hidden behind the newer one.
        var unseeded = () => Parse("--typedmemeval", "forgetting", "--runs", "3");
        unseeded.Should().Throw<ArgumentException>().WithMessage("*--runs*--random-seed*");

        // And a seeded band is refused too, for the store it would share.
        var seeded = () => Parse("--typedmemeval", "forgetting", "--runs", "3", "--random-seed", "42");
        seeded.Should().Throw<ArgumentException>().WithMessage("*REFUSED*shared store*");
    }

    [Fact]
    public void OracleAndControlFlagsAreCarried()
    {
        Parse("--typedmemeval", "forgetting", "--oracle").Oracle.Should().BeTrue();
        Parse("--typedmemeval", "prospective", "--control").Control.Should().BeTrue();
    }

    [Theory]
    [InlineData("episodic")]
    [InlineData("all")]
    public void ControlIsTheProspectivePairsArmOnly(string vertical)
    {
        var act = () => Parse("--typedmemeval", vertical, "--control");

        act.Should().Throw<ArgumentException>().WithMessage("*--control*prospective*");
    }

    [Fact]
    public void AnUnknownOptionIsRefusedWithASuggestion()
    {
        // The same failure mode the shared validator exists for: a typo must stop the run, not be
        // silently ignored while the report claims a measurement nobody configured.
        var act = () => Parse("--typedmemeval", "forgetting", "--max-question", "4");

        act.Should().Throw<ArgumentException>().WithMessage("*Did you mean --max-questions?*");
    }

    [Fact]
    public void TheMainVerbAdvertisesTheTypedMemEvalSwitch()
    {
        // Dispatch happens before the main parser runs, so without this listing a typo'd verb
        // switch would fall through to the default verb and silently measure something else.
        var known = (string[])typeof(LongMemEvalProgram)
            .GetField("KnownOptions", BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;

        known.Should().Contain("--typedmemeval");
    }

    [Fact]
    public void EveryAdvertisedOptionIsCarriedOnTheOptionsRecord()
    {
        // THE drift guard, in the ExtractionSeedCommandLineTests shape: an option listed in
        // KnownOptions and absent from the options record is the validator lying. The map below
        // must name every known option, so adding an option without carrying it fails here.
        var carriedBy = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["--typedmemeval"] = "Verticals",
            ["--max-questions"] = "MaxQuestions",
            ["--random-seed"] = "RandomSeed",
            ["--answer-seed"] = "AnswerSeed",
            ["--runs"] = "Runs",
            ["--oracle"] = "Oracle",
            ["--control"] = "Control",
            // 30.9c. Both Wave-C switches are carried by the same record property, which is the
            // point: a feature flag and the schema extension it needs must travel together, or the
            // DDL those writes need is absent and the feature reads as broken rather than dark.
            ["--working-memory"] = "Phase30",
            ["--arithmetic-memory"] = "Phase30",
            // 30.9c re-measure arms. Each is a retrieval-side lever with its own record property, so
            // an arm that was requested but not carried fails here rather than producing a report
            // indistinguishable from the control it was supposed to differ from.
            ["--rescue-short-owner-results"] = "RescueShortOwnerResults",
            ["--evidence-detail"] = "EvidenceDetail",
            ["--supersede-replaced-facts"] = "SupersedeReplacedFacts",
            // 40.65/40.66. The bitemporal option under test, the clocks a run needs to see it (replayed session dates as
            // transaction time, each question at the clocks it asks on), and a product preset under them.
            ["--bitemporal-changes"] = "BitemporalChanges",
            ["--bitemporal-clocks"] = "BitemporalClocks",
            ["--preset"] = "Preset",
            ["--judge-max-output-tokens"] = "JudgeMaxOutputTokens",
            // 30.9d. The renderer half of the same mechanism: --supersede-replaced-facts writes the
            // :SUPERSEDED_BY edges and this one renders them, so an arm carrying only one of the two
            // measures an off-state. Both must be nameable, or the pair is indistinguishable again.
            ["--resolve-supersessions"] = "ResolveSupersessions",
            ["--fact-weighted-budget"] = "FactWeightedBudget",
            // C-D finding (2026-09-05). The composition levers. Their absence from this verb is why
            // five verticals were measured with the aggregation machinery hard off: the adapter
            // reads ExpandFactsByPredicate/ResolveQueryRelations and the engine reads
            // MemoryOptions.FanOut.Enabled, and no TypedMemEval run could set any of the three.
            ["--expand-facts"] = "ExpandFactsByPredicate",
            ["--resolve-query-relations"] = "ResolveQueryRelations",
            ["--recall-fan-out"] = "RecallFanOut",
            // W2. The READ side of derived memory. --arithmetic-memory writes counts and sums and
            // nothing at recall read them, so they diluted the pool (30% -> 14%). Zero is legal and
            // means "exclude", which is why it parses through ParseNonNegative rather than
            // ParsePositive.
            ["--max-derived-facts"] = "MaxDerivedFacts",
            // FIRING (2026-09-15). Sixth reachable-but-not-fed instance: RecallOptions
            // .ProspectiveFiring is public, assembler-consumed and unit-tested, and the harness's
            // only RecallOptions construction set neither it nor ValidTime (default Ignore). The
            // assembler gates firing on BOTH, so every prospective number was an off-state. Two
            // entries, because an arm moving both could attribute a difference to neither.
            ["--current-valid-time"] = "CurrentValidTimeOnly",
            ["--prospective-firing"] = "ProspectiveFiring",
            // W-E1. SEVENTH reachable-but-never-fed lever: ExtractionOptions.LinkFactsToEntities is
            // public and unit-tested and no harness could set it, so every store probe reports
            // `0 entity(ies)` on every line. An INGESTION lever -- it changes the store, not the read.
            ["--link-fact-entities"] = "LinkFactsToEntities",
            // WAVE E-1 FOLLOW-UP. EIGHTH reachable-but-never-fed lever: MemoryOptions
            // .NodeDistanceReranking gates a traversal that walks [:RELATED_TO|ABOUT*..4], and this
            // verb could not set it -- so no benchmark run has ever had structural re-ranking on,
            // and until E-1 no store contained an ABOUT edge for it to follow either.
            ["--node-distance-rerank"] = "NodeDistanceReranking",
            // THE NINTH, and the precondition for the other two: LlmExtractionOptions
            // .TemporalValidity defaults to Ignore and this verb never set it, so no fact in any
            // run carries valid_from -- making both firing and valid-time filtering no-ops.
            ["--temporal-validity"] = "TemporalValidity",
            // E-1. The eleventh dark lever and its reader. Two properties, not one: capture is an
            // INGESTION change and the hop is a RETRIEVAL change, so an arm carrying only one of
            // them measures a part that cannot work alone -- which is what the first three identity
            // arms each did, one part at a time, for three null results.
            ["--capture-identity-aliases"] = "CaptureIdentityAliases",
            ["--expand-by-identity"] = "ExpandFactsByIdentity",
            // The THIRTEENTH dark lever, and the one that explains bitemporal's permanent
            // off-state: supersession requires a CANONICAL single-valued predicate, extraction
            // invents one per sentence without this, and no run could turn it on.
            ["--predicate-vocabulary"] = "UsePredicateVocabulary",
            // Stage 1 of the three-stage run protocol. Advertised, so it must be carried.
            ["--dry-run"] = "DryRun",
        };

        TypedMemEvalProgram.KnownOptions.Should().BeEquivalentTo(
            carriedBy.Keys,
            "every advertised option must be mapped to the record property that honours it");
        var properties = typeof(TypedMemEvalProgram.TypedMemEvalRunOptions)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(property => property.Name);
        properties.Should().Contain(carriedBy.Values);
    }
}
