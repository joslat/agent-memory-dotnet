using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Scenarios;
using FluentAssertions;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// R9-ASK-ONLY: the scenario tool asks a finished store again under every subset of the wave-59 recall switches, with
/// the answer judge on, through the prompt path; the memory service is wrapped so one asking runs under other options,
/// and every other call, and every recall with nothing set, passes through unchanged.
/// </summary>
public sealed class RecallVariantsTests
{
    [Fact]
    public void Every_subset_is_asked_once_then_all_off_each_alone_and_all_again()
    {
        var plan = RecallVariants.All();

        plan.Should().HaveCount((1 << RecallVariants.Switches.Count) + RecallVariants.Switches.Count + 2);
        (plan[0].Name, plan[0].Asking, plan[0].On.Count).Should().Be(("all-off", 1, 0), "every variant is read against all off");
        plan.Count(v => v.Asking == 1).Should().Be(1 << RecallVariants.Switches.Count);
        plan.Where(v => v.Asking == 1).Select(v => string.Join("+", v.On)).Should().OnlyHaveUniqueItems();
        plan.Where(v => v.Asking == 2).Select(v => v.Name).Should().Equal(
            new[] { "all-off" }.Concat(RecallVariants.Switches.Select(s => s.Name)).Append("all"));
    }

    [Fact]
    public void A_variant_turns_the_judge_on_its_switches_on_and_the_others_off_whatever_the_arm_had()
    {
        var arm = new RecallOptions { MaxRelationships = 5, NamesakeLineJudgeIdentity = true, RelationshipsByBoundIdentity = true, ResolveContestedNames = true };

        var allOff = RecallVariants.Options(new("all-off", 1, []))(arm);
        var turns = RecallVariants.Options(new("judge-turns", 1, ["judge-turns"]))(arm);
        var all = RecallVariants.Options(RecallVariants.All().Last())(arm);

        allOff.Should().Be(arm with { NamesakeLineJudge = true, NamesakeLineJudgeIdentity = false, RelationshipsByBoundIdentity = false, ResolveContestedNames = false, NamesakeLineJudgePreferences = false });
        turns.Should().Be(allOff with { NamesakeLineJudgeTurns = true });
        all.Should().Be(allOff with { NamesakeLineJudgeTurns = true, NamesakeLineJudgeIdentity = true, RelationshipsByBoundIdentity = true, ResolveContestedNames = true });
    }

    [Fact]
    public void The_areas_set_is_the_sealed_run_registers_six_arms_on_the_arms_own_pool()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, NamesakeLineJudgeTurns = true, ResolveContestedNames = true };
        var plan = RecallVariants.Areas();
        RecallOptions Of(string name, int asking = 1) => RecallVariants.Options(plan.Single(v => v.Name == name && v.Asking == asking))(arm);
        var a = RecallVariants.AllOff(arm) with { FactRerankPool = 0 };

        plan.Select(v => v.Asking == 2 ? v.Name + " again" : v.Name).Should().Equal("A", "A again", "P", "RP", "O", "OR");
        plan.Where(v => v.Asking == 1 && v.On.Count == 0).Select(v => v.Name).Should().Equal("A");   // what the others are read against
        Of("A").Should().Be(a);
        Of("A", 2).Should().Be(a);
        Of("P").Should().Be(a with { NamesakeLineJudgePreferences = true });
        Of("RP").Should().Be(a with { NamesakeLineJudgePreferences = true, FactRerankPool = 50 });
        Of("O").Should().Be(a with { NamesakeLineJudge = false });
        Of("OR").Should().Be(a with { NamesakeLineJudge = false, FactRerankPool = 50 });
        RecallVariants.Options(plan.Single(v => v.Name == "RP"))(arm with { FactRerankPool = null }).FactRerankPool.Should().BeNull();
    }

    [Fact]
    public void Asked_with_selection_the_areas_set_adds_S_and_S60_as_A_with_the_reader_choosing_from_forty_and_sixty()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true);
        var a = RecallVariants.Options(plan.Single(v => v.Name == "A" && v.Asking == 1))(arm);

        plan.Select(v => v.Asking == 2 ? v.Name + " again" : v.Name).Should().Equal("A", "A again", "P", "RP", "O", "OR", "S", "S60");
        RecallVariants.Options(plan.Single(v => v.Name == "S"))(arm).Should().Be(a with { FactRerankPool = 40, FactSelectionReader = true });
        RecallVariants.Options(plan.Single(v => v.Name == "S60"))(arm).Should().Be(a with { FactRerankPool = 60, FactSelectionReader = true });
    }

    [Fact]
    public void Asked_with_picks_the_selection_set_adds_S60P_as_S60_with_the_readers_picks_only()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true);
        var s60 = RecallVariants.Options(plan.Single(v => v.Name == "S60"))(arm);

        plan.Select(v => v.Asking == 2 ? v.Name + " again" : v.Name).Should().Equal("A", "A again", "P", "RP", "O", "OR", "S", "S60", "S60P");
        RecallVariants.Options(plan.Single(v => v.Name == "S60P"))(arm).Should().Be(s60 with { FactSelectionPicksOnly = true });
        RecallVariants.Areas(select: false, picks: true).Should().NotContain(v => v.Name == "S60P");
    }

    [Fact]
    public void Asked_with_past_messages_the_picks_set_adds_S60PE_as_S60P_reading_ten_past_messages()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true);
        var s60p = RecallVariants.Options(plan.Single(v => v.Name == "S60P"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60P", "S60PE"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PE"))(arm).Should().Be(s60p with { PastConversationMessages = 10 });
        RecallVariants.Areas(select: true, picks: false, past: true).Should().NotContain(v => v.Name == "S60PE");
        RecallVariants.Areas(select: true, picks: true).Should().NotContain(v => v.Name == "S60PE");
    }

    [Fact]
    public void Asked_with_profile_yields_the_past_set_adds_S60PEX_as_S60PE_dropping_the_profile_under_selection()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, yields: true);
        var s60pe = RecallVariants.Options(plan.Single(v => v.Name == "S60PE"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60P", "S60PE", "S60PEX"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEX"))(arm).Should().Be(s60pe with { FactSelectionDropsProfile = true });
        RecallVariants.Areas(select: true, picks: true, past: true).Should().NotContain(v => v.Name == "S60PEX");
        RecallVariants.Areas(select: true, picks: true, past: false, yields: true).Should().NotContain(v => v.Name == "S60PEX");
    }

    [Fact]
    public void Asked_with_past_reasoning_the_past_set_adds_S60PER_as_S60PE_with_the_past_reader_at_high_effort()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, reasoning: true);
        var s60pe = RecallVariants.Options(plan.Single(v => v.Name == "S60PE"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60P", "S60PE", "S60PER"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PER"))(arm).Should()
            .Be(s60pe with { PastMessageReasoning = Microsoft.Extensions.AI.ReasoningEffort.High });
        RecallVariants.Areas(select: true, picks: true, past: true).Should().NotContain(v => v.Name == "S60PER");
        RecallVariants.Areas(select: true, picks: true, past: false, reasoning: true).Should().NotContain(v => v.Name == "S60PER");
    }

    [Fact]
    public void Asked_with_connections_the_past_set_adds_S60PEC_as_S60PE_offering_the_owners_connections()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, connections: true);
        var s60pe = RecallVariants.Options(plan.Single(v => v.Name == "S60PE"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60P", "S60PE", "S60PEC"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEC"))(arm).Should().Be(s60pe with { FactSelectionConnections = 40 });
        RecallVariants.Areas(select: true, picks: true, past: true).Should().NotContain(v => v.Name == "S60PEC");
    }

    [Fact]
    public void Asked_with_past_reasoning_and_connections_the_past_set_adds_S60PERC_with_both()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, reasoning: true, connections: true);
        var s60per = RecallVariants.Options(plan.Single(v => v.Name == "S60PER"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PER", "S60PEC", "S60PERC"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PERC"))(arm).Should().Be(s60per with { FactSelectionConnections = 40 });
        RecallVariants.Areas(select: true, picks: true, past: true, reasoning: true).Should().NotContain(v => v.Name == "S60PERC");
        RecallVariants.Areas(select: true, picks: true, past: true, connections: true).Should().NotContain(v => v.Name == "S60PERC");
    }

    [Fact]
    public void Asked_with_past_partly_the_past_set_adds_S60PEW_withholding_partly_corrected_messages()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true);
        var s60pe = RecallVariants.Options(plan.Single(v => v.Name == "S60PE"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PE", "S60PEW"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEW"))(arm).Should().Be(s60pe with { PastMessagesWithheldWhenPartlyCorrected = true });
        RecallVariants.Areas(select: true, picks: true, past: true).Should().NotContain(v => v.Name == "S60PEW");
        RecallVariants.Areas(select: true, picks: true, partly: true).Should().NotContain(v => v.Name == "S60PEW");
    }

    [Fact]
    public void Asked_with_past_kept_the_partly_set_adds_S60PEWK_keeping_six_past_picks()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true);
        var s60pew = RecallVariants.Options(plan.Single(v => v.Name == "S60PEW"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PE", "S60PEW", "S60PEWK"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWK"))(arm).Should().Be(s60pew with { PastMessagesKept = 6 });
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true).Should().NotContain(v => v.Name == "S60PEWK");
        RecallVariants.Areas(select: true, picks: true, past: true, kept: true).Should().NotContain(v => v.Name == "S60PEWK");
    }

    [Fact]
    public void Asked_with_one_decision_the_kept_set_adds_S60PEWKO_reading_what_recall_adds_after_the_picks()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, one: true);
        var s60pewk = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWK"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEW", "S60PEWK", "S60PEWKO"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKO"))(arm).Should().Be(s60pewk with { FactSelectionExpansionRead = true });
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true).Should().NotContain(v => v.Name == "S60PEWKO");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, one: true).Should().NotContain(v => v.Name == "S60PEWKO");
    }

    [Fact]
    public void Asked_with_the_referent_lane_the_kept_set_adds_S60PEWKL_offering_the_referents_facts_after_the_pool()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true);
        var s60pewk = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWK"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEW", "S60PEWK", "S60PEWKL"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm).Should().Be(s60pewk with { FactSelectionReferentLane = 10 });
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm).Should().Be(arm.WithMeasuredSelection(),
            "the host preset is the configuration the sealed reads ran as S60PEWKL");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true).Should().NotContain(v => v.Name == "S60PEWKL");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, lane: true).Should().NotContain(v => v.Name == "S60PEWKL");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, one: true, lane: true).Select(v => v.Name)
            .Should().EndWith(["S60PEWK", "S60PEWKO", "S60PEWKL"]);
    }

    [Fact]
    public void Asked_with_the_relation_anchor_the_lane_set_adds_S60PEWKLA_and_with_one_decision_S60PEWKLAX()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true);
        var s60pewkl = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWK", "S60PEWKL", "S60PEWKLA"]);
        var s60pewkla = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLA"))(arm);
        s60pewkla.Should().Be(s60pewkl with { FactSelectionRelationAnchor = true });
        plan.Should().NotContain(v => v.Name == "S60PEWKLAX");

        var both = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, one: true, lane: true, relation: true);
        both.Select(v => v.Name).Should().EndWith(["S60PEWKO", "S60PEWKL", "S60PEWKLA", "S60PEWKLAX"]);
        RecallVariants.Options(both.Single(v => v.Name == "S60PEWKLAX"))(arm).Should().Be(s60pewkla with { FactSelectionExpansionRead = true });

        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, one: true, lane: true)
            .Should().NotContain(v => v.Name.StartsWith("S60PEWKLA", StringComparison.Ordinal));
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, one: true, relation: true)
            .Should().NotContain(v => v.Name.StartsWith("S60PEWKLA", StringComparison.Ordinal));
    }

    [Fact]
    public void Asked_for_the_harvest_the_measured_stack_adds_one_variant_per_part_with_only_that_part_off()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, harvest: true);
        var la = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLA"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLA", "H-NOJUDGE", "H-NOPAST", "H-NOKEPT"]);
        RecallVariants.Options(plan.Single(v => v.Name == "H-NOJUDGE"))(arm).Should().Be(la with { NamesakeLineJudge = false });
        RecallVariants.Options(plan.Single(v => v.Name == "H-NOPAST"))(arm).Should().Be(la with { PastConversationMessages = 0 });
        RecallVariants.Options(plan.Single(v => v.Name == "H-NOKEPT"))(arm).Should().Be(la with { PastMessagesKept = new RecallOptions().PastMessagesKept });

        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true)
            .Should().NotContain(v => v.Name.StartsWith("H-", StringComparison.Ordinal));
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, harvest: true)
            .Should().NotContain(v => v.Name.StartsWith("H-", StringComparison.Ordinal));
    }

    [Fact]
    public void Asked_for_edges_the_measured_stack_adds_one_variant_with_the_anchors_connections_on()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true);
        var la = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLA"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLA", "S60PEWKLAE"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAE"))(arm).Should().Be(la with { FactSelectionRelationEdges = true });
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAE");
    }

    [Fact]
    public async Task The_wrapped_service_recalls_under_the_change_set_for_this_asking_and_unchanged_otherwise()
    {
        var inner = Substitute.For<IMemoryService>();
        var seen = new List<RecallOptions?>();
        inner.RecallAsync(Arg.Do<RecallRequest>(r => seen.Add(r.Options)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RecallResult { Context = new MemoryContext { SessionId = "s", AssembledAtUtc = DateTimeOffset.UnixEpoch } }));
        var arm = new RecallOptions { MaxRelationships = 5 };
        var wrapped = RecallOverride.Wrap(inner, arm);

        await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });
        RecallOverride.Current.Value = o => o with { NamesakeLineJudge = true };
        try { await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" }); }
        finally { RecallOverride.Current.Value = null; }

        seen.Should().HaveCount(2);
        seen[0].Should().BeSameAs(RecallOptions.Default, "with nothing set the request reaches the service as it was sent");
        seen[1].Should().Be(arm with { NamesakeLineJudge = true }, "a request left at the default runs with the arm's options, changed");
    }

    [Fact]
    public async Task A_failure_inside_the_wrapped_service_surfaces_as_itself()
    {
        var inner = Substitute.For<IMemoryService>();
        inner.RecallAsync(Arg.Any<RecallRequest>(), Arg.Any<CancellationToken>()).Returns<Task<RecallResult>>(_ => throw new InvalidOperationException("down"));
        var wrapped = RecallOverride.Wrap(inner, new RecallOptions());

        var act = () => wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("down");
    }
}
