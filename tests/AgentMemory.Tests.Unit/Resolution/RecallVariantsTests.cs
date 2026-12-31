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
        var arm = new RecallOptions { MaxRelationships = 5, RelationshipsByBoundIdentity = true, ResolveContestedNames = true };

        var allOff = RecallVariants.Options(new("all-off", 1, []))(arm);
        var turns = RecallVariants.Options(new("judge-turns", 1, ["judge-turns"]))(arm);
        var all = RecallVariants.Options(RecallVariants.All().Last())(arm);

        allOff.Should().Be(arm with { NamesakeLineJudge = true, RelationshipsByBoundIdentity = false, ResolveContestedNames = false, NamesakeLineJudgePreferences = false });
        turns.Should().Be(allOff with { NamesakeLineJudgeTurns = true });
        all.Should().Be(allOff with { NamesakeLineJudgeTurns = true, RelationshipsByBoundIdentity = true, ResolveContestedNames = true });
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
    public void Asked_with_the_referent_lane_the_kept_set_adds_S60PEWKL_offering_the_referents_facts_after_the_pool()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true);
        var s60pewk = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWK"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEW", "S60PEWK", "S60PEWKL"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm).Should().Be(s60pewk with { FactSelectionReferentLane = 10 });
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm).Should().Be(Measured(arm) with
            { FactSelectionRelationAnchor = false, FactSelectionRelationEdges = false },
            "S60PEWKL stays the stack the v14s to v17s sealed reads measured; the preset has since added the anchor and its edges");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true).Should().NotContain(v => v.Name == "S60PEWKL");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, lane: true).Should().NotContain(v => v.Name == "S60PEWKL");
    }

    [Fact]
    public void Asked_with_the_relation_anchor_the_lane_set_adds_S60PEWKLA()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true);
        var s60pewkl = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKL"))(arm);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWK", "S60PEWKL", "S60PEWKLA"]);
        var s60pewkla = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLA"))(arm);
        s60pewkla.Should().Be(s60pewkl with { FactSelectionRelationAnchor = true });

        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true)
            .Should().NotContain(v => v.Name.StartsWith("S60PEWKLA", StringComparison.Ordinal));
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, relation: true)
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
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAE"))(arm).Should().Be(Measured(arm),
            "S60PEWKLAE is the configuration the v18s and v19s sealed reads ran, with the arm's own detail steps");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAE");
    }

    [Fact]
    public void Asked_for_lane_depth_with_edges_the_shipped_stack_gains_a_variant_with_the_deeper_lane()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, depth: true, edges: true);

        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAED"))(arm).Should().Be(
            Measured(arm) with { FactSelectionReferentLane = 40 },
            "LEGO-RETEST asks 416's deeper lane on the shipped stack, so it pairs with S60PEWKLAE on one store");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAED");
    }

    /// <summary>
    /// The stack the sealed reads measured as S60PEWKLAE: the host preset with the arm's own person and event detail steps,
    /// which the preset turns off since ONE-GATE (24 Dec). Variants named before then keep that meaning.
    /// </summary>
    private static RecallOptions Measured(RecallOptions arm) =>
        Shipped(arm) with { PersonDetails = arm.PersonDetails, EventDetails = arm.EventDetails };

    /// <summary>
    /// The host preset as the sealed reads measured it until LANE-OFF (27 Dec): with the referent lane's ten facts. The
    /// preset dropped the lane then; the variants named with it (the L) keep it, so a replay of an earlier store asks what
    /// was measured.
    /// </summary>
    private static RecallOptions Shipped(RecallOptions arm) => Preset(arm) with { FactSelectionReferentLane = 10 };

    /// <summary>
    /// The host preset as the variants measured before 28 Dec ask it: they leave whether readers start together as the arm has
    /// it, and the run's --ask-readers-together switch decides it for every asked recall (the preset turns it on since 26 Dec);
    /// and they keep the entities block, which the preset leaves out since ENTITIES-AFTER-PICKS (28 Dec).
    /// </summary>
    private static RecallOptions Preset(RecallOptions arm) => PresetNow(arm) with { FactSelectionDropsEntities = false, FactSelectionPickCap = 0 };

    // The host preset as S60PEWKAEGN measured it, 28 to 30 Dec: the preset before PICK-CAP joined it.
    private static RecallOptions Stack(RecallOptions arm) => PresetNow(arm) with { FactSelectionPickCap = 0 };

    /// <summary>The host preset as S60PEWKAEGN asks it (28 Dec on): readers together as the arm has it.</summary>
    private static RecallOptions PresetNow(RecallOptions arm) => arm.WithMeasuredSelection() with { ReadersTogether = arm.ReadersTogether };

    [Fact]
    public void The_shipped_stack_variant_keeps_the_arms_detail_steps_after_the_preset_turned_them_off()
    {
        // ONE-GATE-PRESET (24 Dec): WithMeasuredSelection() now turns person and event details off. S60PEWKLAE and the
        // variants built on it were measured with the identity arm's details on, so they keep the arm's values and a replay
        // of an earlier store still asks what was measured.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, pastJudged: true, quotes: true, keptThree: true, depth: true, oneGate: true);

        foreach (var name in new[] { "S60PEWKLAE", "S60PEWKLAET", "S60PEWKLAES", "S60PEWKLAE3", "S60PEWKLAED" })
        {
            var options = RecallVariants.Options(plan.Single(v => v.Name == name))(arm);
            options.PersonDetails.Should().BeTrue(name);
            options.EventDetails.Should().BeTrue(name);
        }
        var gate = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEG"))(arm);
        gate.PersonDetails.Should().BeFalse();
        gate.EventDetails.Should().BeFalse();
    }

    [Fact]
    public void Asked_for_one_gate_the_measured_stack_adds_one_variant_without_the_steps_that_add_facts_after_the_reader()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true, oneGate: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAEG"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEG"))(arm).Should().Be(
            Shipped(arm) with { PersonDetails = false, EventDetails = false },
            "only the two post-selection steps change; the reader's pool and every other option stay as S60PEWKLAE");
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEG"))(arm).Should().Be(Shipped(arm),
            "ONE-GATE was kept (24 Dec): the host preset was S60PEWKLAEG from then until LANE-OFF (27 Dec); whether its readers "
            + "start together is the run's --ask-readers-together switch, so every recorded read replays as it ran");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAEG");
    }

    [Fact]
    public void Asked_for_lane_off_the_preset_is_asked_again_with_the_referent_lane_off_and_the_anchor_kept()
    {
        // LANE-OFF (strategy review 11 step 3): lane_unique on v21s fold 1 is 1 prompt of 100 on each read, so the lane leaves
        // the preset's default; this arm is the confirming replay. Only the lane changes; the relation anchor reads its own lines.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKLAEG", "S60PEWKAEG"]);
        var off = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEG"))(arm);
        off.Should().Be(Shipped(arm) with { FactSelectionReferentLane = 0 });
        off.Should().Be(Preset(arm),
            "LANE-OFF passed its bars (27 Dec): the host preset was S60PEWKAEG from then until ENTITIES-AFTER-PICKS (28 Dec)");
        off.FactSelectionRelationAnchor.Should().BeTrue();
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEG"))(arm).FactSelectionReferentLane.Should().Be(10);
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true).Should().NotContain(v => v.Name == "S60PEWKAEG");
    }

    [Fact]
    public void Asked_for_entities_after_picks_the_preset_is_asked_again_with_only_that_switch_on()
    {
        // ENTITIES-AFTER-PICKS (strategy BLOCK-CEILING, 28 Dec): the lane-off preset with RecallOptions.FactSelectionDropsEntities
        // on, so it pairs with S60PEWKAEG on one store; nothing else changes.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEG", "S60PEWKAEGN"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm)
            .Should().Be(Stack(arm), "ENTITIES-AFTER-PICKS joined the preset (28 Dec); S60PEWKAEGN keeps what it measured when PICK-CAP joined (30 Dec)");
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEG"))(arm).FactSelectionDropsEntities.Should().BeFalse();
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true).Should().NotContain(v => v.Name == "S60PEWKAEGN");
    }

    [Fact]
    public void Asked_for_the_fill_the_preset_is_asked_again_with_only_picks_only_off()
    {
        // SELECT-FILL (strategy REGISTER, 29 Dec): the host preset (S60PEWKAEGN) with RecallOptions.FactSelectionPicksOnly off,
        // so the search's order fills what the reader did not pick; it pairs with S60PEWKAEGN on one store.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true, fill: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEGN", "S60PEWKAEGNF"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGNF"))(arm)
            .Should().Be(Stack(arm) with { FactSelectionPicksOnly = false });
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm).FactSelectionPicksOnly.Should().BeTrue();
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true, entitiesAfterPicks: true).Should().NotContain(v => v.Name == "S60PEWKAEGNF");
    }

    [Fact]
    public void Asked_for_the_judge_on_every_line_the_preset_is_asked_again_with_turns_and_preferences_judged()
    {
        // JUDGE-ALL (strategy REGISTER, 30 Dec): the host preset (S60PEWKAEGN) with the namesake judge also reading the
        // recalled turns (the past-message picks among them) and preferences, so every recalled line kind passes one gate;
        // pairs with S60PEWKAEGN on one store; nothing else changes.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true, judgeAll: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEGN", "S60PEWKAEGNJ"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGNJ"))(arm)
            .Should().Be(Stack(arm) with { NamesakeLineJudgeTurns = true, NamesakeLineJudgePreferences = true });
        var preset = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm);
        preset.NamesakeLineJudgeTurns.Should().BeFalse();
        preset.NamesakeLineJudgePreferences.Should().BeFalse();
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true, entitiesAfterPicks: true).Should().NotContain(v => v.Name == "S60PEWKAEGNJ");
    }

    [Fact]
    public void Asked_for_the_pick_cap_the_preset_is_asked_again_keeping_up_to_twenty_picks()
    {
        // PICK-CAP (strategy REGISTER, 30 Dec): the host preset (S60PEWKAEGN) keeping up to 20 of the reader's picks; pairs with
        // S60PEWKAEGN on one store; nothing else changes.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true, pickCap: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEGN", "S60PEWKAEGNM"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGNM"))(arm).Should()
            .Be(PresetNow(arm), "PICK-CAP joined the preset (30 Dec): the host preset is S60PEWKAEGNM from then on");
        PresetNow(arm).FactSelectionPickCap.Should().Be(20);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm).FactSelectionPickCap.Should().Be(0);
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true, entitiesAfterPicks: true).Should().NotContain(v => v.Name == "S60PEWKAEGNM");
    }

    [Fact]
    public void Asked_for_history_notes_the_stack_is_asked_again_with_only_that_switch_on()
    {
        // HISTORY-NOTES (strategy REGISTER, 31 Dec): S60PEWKAEGN with the fact reader shown each line's supersession note; pairs
        // with S60PEWKAEGN on one store; nothing else changes.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true, historyNotes: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEGN", "S60PEWKAEGNH"]);
        var stack = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGNH"))(arm).Should()
            .Be(stack with { FactSelectionHistoryNotes = true });
        stack.FactSelectionHistoryNotes.Should().BeFalse();
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true, entitiesAfterPicks: true).Should().NotContain(v => v.Name == "S60PEWKAEGNH");
    }

    [Fact]
    public void Asked_for_the_complete_reader_the_preset_is_asked_again_with_only_that_switch_on()
    {
        // READER-COMPLETE (strategy REGISTER, 29 Dec): the host preset (S60PEWKAEGN) with RecallOptions.FactSelectionComplete on,
        // so it pairs with S60PEWKAEGN on one store; nothing else changes.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, laneOff: true, entitiesAfterPicks: true, readerComplete: true);

        plan.Select(v => v.Name).Should().Contain(["S60PEWKAEGN", "S60PEWKAEGNC"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGNC"))(arm)
            .Should().Be(Stack(arm) with { FactSelectionComplete = true });
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEGN"))(arm).FactSelectionComplete.Should().BeFalse();
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true, laneOff: true, entitiesAfterPicks: true).Should().NotContain(v => v.Name == "S60PEWKAEGNC");
    }

    [Fact]
    public void Every_variant_measured_before_the_entities_switch_keeps_it_off()
    {
        // ENTITIES-AFTER-PICKS (28 Dec): the preset turned FactSelectionDropsEntities on. Every variant measured before then
        // keeps it off, so a replay of an earlier store asks what was measured; only S60PEWKAEGN asks it on.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, pastJudged: true, quotes: true, keptThree: true, depth: true, oneGate: true, profileGate: true, laneOff: true,
            editor: true, editorEvery: true, editorHop: true, editorHopRank: true, detailsOn: true, harvest: true, recommended: true,
            entitiesAfterPicks: true);

        plan.Should().Contain(v => v.Name == "S60PEWKAEGN");
        foreach (var variant in plan)
            RecallVariants.Options(variant)(arm).FactSelectionDropsEntities.Should().Be(variant.Name == "S60PEWKAEGN", variant.Name);
    }

    [Fact]
    public void Every_variant_named_with_the_referent_lane_keeps_it_after_the_preset_dropped_it()
    {
        // LANE-OFF (27 Dec): the preset dropped the lane. Every variant whose name holds the lane (the L after S60PEWK) was
        // measured with it, so it keeps the lane's ten facts (the deeper lane, forty) and a replay of an earlier store asks
        // what was measured; the one variant named without it asks the preset itself.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, pastJudged: true, quotes: true, keptThree: true, depth: true, oneGate: true, profileGate: true, laneOff: true,
            editor: true, editorEvery: true, editorHop: true, editorHopRank: true, detailsOn: true);
        var laned = plan.Where(v => v.Name.StartsWith("S60PEWKL", StringComparison.Ordinal)).ToList();

        laned.Select(v => v.Name).Should().Contain(["S60PEWKLAE", "S60PEWKLAEG", "S60PEWKLAEGF", "S60PEWKLAEGX", "S60PEWKLAEGXAHR", "S60PEWKLAEP"]);
        foreach (var variant in laned)
            RecallVariants.Options(variant)(arm).FactSelectionReferentLane.Should().Be(variant.Name is "S60PEWKLAD" or "S60PEWKLAED" ? 40 : 10, variant.Name);
        arm.WithMeasuredSelection().FactSelectionReferentLane.Should().Be(0);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKAEG"))(arm).FactSelectionReferentLane.Should().Be(0);
    }

    [Fact]
    public void Asked_for_recommended_one_variant_is_todays_recommended_recall_with_the_requests_scope()
    {
        // DEFAULT-EVIDENCE (strategy review 10, step 3): the lean preset against today's Recommended, recall only, on one
        // store. REC is MemoryOptions.CreateRecommended()'s recall as it ships; only the request's scope (the owner and the
        // isolation the host set) is kept from the arm.
        var scope = MemoryScope.For("owner-1", false);
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, NamesakeLineJudge = true, FactSelectionReader = true, Scope = scope };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, recommended: true);

        RecallVariants.Options(plan.Single(v => v.Name == "REC"))(arm).Should().Be(
            MemoryOptions.CreateRecommended().Recall with { Scope = scope });
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            oneGate: true).Should().NotContain(v => v.Name == "REC");
    }

    [Fact]
    public void Asked_for_the_evidence_editor_the_measured_stack_adds_one_variant_that_is_the_preset_with_the_editor_on()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, editor: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAEG", "S60PEWKLAEGX"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEGX"))(arm).Should().Be(
            Shipped(arm) with { ContestedEvidenceEditor = true },
            "only the editor changes against S60PEWKLAEG, the host preset");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true, oneGate: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAEGX");
        RecallOptions.Default.ContestedEvidenceEditor.Should().BeFalse();
        RecallOptions.Default.WithMeasuredSelection().ContestedEvidenceEditor.Should().BeFalse("the editor is opt-in, outside the preset");
    }

    [Fact]
    public void Asked_for_every_question_and_the_name_hop_the_editor_adds_its_two_steps_each_changing_one_switch()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, editor: true, editorEvery: true, editorHop: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAEGX", "S60PEWKLAEGXA", "S60PEWKLAEGXAH"]);
        var x = RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEGX"))(arm);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEGXA"))(arm).Should().Be(x with { EvidenceEditorEveryQuestion = true });
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAEGXAH"))(arm).Should().Be(
            x with { EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true });
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
                oneGate: true, editor: true)
            .Should().NotContain(v => v.Name.StartsWith("S60PEWKLAEGXA", StringComparison.Ordinal));

        // HOP-RANK: the ranked hop is one more variant on top of the hop, asked for by its own switch.
        var ranked = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, editor: true, editorEvery: true, editorHop: true, editorHopRank: true);
        ranked.Select(v => v.Name).Should().EndWith(["S60PEWKLAEGXAH", "S60PEWKLAEGXAHR"]);
        RecallVariants.Options(ranked.Single(v => v.Name == "S60PEWKLAEGXAHR"))(arm).Should().Be(
            x with { EvidenceEditorEveryQuestion = true, EvidenceEditorNameHop = true, EvidenceEditorHopByQuestion = true });
        plan.Should().NotContain(v => v.Name == "S60PEWKLAEGXAHR");
    }

    [Fact]
    public void Asked_for_details_on_the_shipped_stack_adds_one_variant_with_both_detail_steps_on_whatever_the_arm_sets()
    {
        // V20-VALIDATE (review 9, 24 Dec): a store built through the host preset has both detail steps off, so there
        // S60PEWKLAE equals S60PEWKLAEG and ONE-GATE has no control. S60PEWKLAEP turns both on explicitly: the stack as
        // measured before ONE-GATE, on any arm.
        var presetArm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50, PersonDetails = false, EventDetails = false };
        var detailsArm = presetArm with { PersonDetails = true, EventDetails = true };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, oneGate: true, detailsOn: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAEG", "S60PEWKLAEP"]);
        var on = plan.Single(v => v.Name == "S60PEWKLAEP");
        RecallVariants.Options(on)(presetArm).Should().Be(Shipped(presetArm) with { PersonDetails = true, EventDetails = true });
        RecallVariants.Options(on)(detailsArm).Should().Be(RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAE"))(detailsArm),
            "on an arm with both steps on, it asks exactly what S60PEWKLAE asks");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true, oneGate: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAEP");
    }

    [Fact]
    public void Asked_for_judged_past_messages_the_shipped_profile_adds_one_variant_whose_judge_also_reads_the_turns()
    {
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, pastJudged: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAET"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAET"))(arm).Should().Be(
            Measured(arm) with { NamesakeLineJudgeTurns = true },
            "PAST-JUDGED (review 8 rank 1) is the shipped profile with the line judge shown the recalled turns, nothing else");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAET");
    }

    [Fact]
    public void Asked_for_source_quotes_the_shipped_profile_adds_one_variant_that_attaches_each_facts_sentence_to_the_hosts_projection()
    {
        // QUOTE-LINE, corrected (23 Dec): a recall's own Projection replaces the memory-level one, so the first variant
        // (S60PEWKLAEQ) also dropped the host's supersession notes. This one keeps the host's projection and adds the sentence.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, pastJudged: true, quotes: true);
        var host = new MemoryProjectionOptions { ResolveSupersessions = true };

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAET", "S60PEWKLAES"]);
        plan.Should().NotContain(v => v.Name == "S60PEWKLAEQ", "the variant that replaced the host's projection is retired");
        var shipped = Measured(arm);
        RecallOverride.HostProjection.Value = host;
        try
        {
            RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAES"))(arm).Should().Be(
                shipped with { Projection = host with { AttachSourceQuotes = true } },
                "QUOTE-LINE is the shipped profile with the host's projection plus the source sentence on each fact line, nothing else");
        }
        finally { RecallOverride.HostProjection.Value = null; }
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true,
            pastJudged: true).Should().NotContain(v => v.Name == "S60PEWKLAES");
    }

    [Fact]
    public void Asked_for_three_kept_past_picks_the_shipped_profile_adds_one_variant_that_keeps_three_not_six()
    {
        // KEPT-3 (review 8 rank 2): the shipped profile keeps six of the past reader's picks; this variant keeps three.
        var arm = new RecallOptions { MaxFacts = 10, FactRerankPool = 50 };
        var plan = RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true,
            edges: true, keptThree: true);

        plan.Select(v => v.Name).Should().EndWith(["S60PEWKLAE", "S60PEWKLAE3"]);
        RecallVariants.Options(plan.Single(v => v.Name == "S60PEWKLAE3"))(arm).Should().Be(
            Measured(arm) with { PastMessagesKept = 3 }, "KEPT-3 differs from the shipped profile by the kept count alone");
        RecallVariants.Areas(select: true, picks: true, past: true, partly: true, kept: true, lane: true, relation: true, edges: true)
            .Should().NotContain(v => v.Name == "S60PEWKLAE3");
    }

    [Fact]
    public async Task The_wrapped_service_shows_its_hosts_projection_to_the_change()
    {
        var inner = Substitute.For<IMemoryService>();
        inner.RecallAsync(Arg.Any<RecallRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RecallResult { Context = new MemoryContext { SessionId = "s", AssembledAtUtc = DateTimeOffset.UnixEpoch } }));
        var host = new MemoryProjectionOptions { ResolveSupersessions = true };
        var wrapped = RecallOverride.Wrap(inner, new RecallOptions(), host);
        MemoryProjectionOptions? shown = null;

        RecallOverride.Current.Value = o => { shown = RecallOverride.HostProjection.Value; return o; };
        try { await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" }); }
        finally { RecallOverride.Current.Value = null; }

        shown.Should().BeSameAs(host, "a variant that adds to the projection must start from the host's, not replace it");
        RecallOverride.HostProjection.Value.Should().BeNull("the host's projection is shown only while the change runs");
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

    [Fact]
    public async Task With_readers_together_set_every_asked_variant_reads_together_and_unset_it_is_as_the_variant_says()
    {
        var inner = Substitute.For<IMemoryService>();
        var seen = new List<RecallOptions?>();
        inner.RecallAsync(Arg.Do<RecallRequest>(r => seen.Add(r.Options)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RecallResult { Context = new MemoryContext { SessionId = "s", AssembledAtUtc = DateTimeOffset.UnixEpoch } }));
        var wrapped = RecallOverride.Wrap(inner, new RecallOptions { MaxRelationships = 5 });

        RecallOverride.Current.Value = o => o with { MaxFacts = 7 };
        try
        {
            await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });
            RecallOverride.ReadersTogether = true;
            await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });
        }
        finally { RecallOverride.Current.Value = null; RecallOverride.ReadersTogether = false; }

        seen.Select(o => (o!.MaxFacts, o.MaxRelationships, o.ReadersTogether)).Should().Equal((7, 5, false), (7, 5, true));
    }

    [Fact]
    public async Task The_run_switch_decides_whether_an_asked_variants_readers_start_together_whatever_the_arm_preset_says()
    {
        // The evidence-selection preset starts its readers together (26 Dec); the graph arms' adjudicator takes one call at a
        // time unless the run says --ask-readers-together, and every recorded read asked one at a time.
        var seen = new List<RecallOptions?>();
        var inner = Substitute.For<IMemoryService>();
        inner.RecallAsync(Arg.Do<RecallRequest>(r => seen.Add(r.Options)), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new RecallResult { Context = new MemoryContext { SessionId = "s", AssembledAtUtc = DateTimeOffset.UnixEpoch } }));
        var wrapped = RecallOverride.Wrap(inner, new RecallOptions().WithMeasuredSelection());

        RecallOverride.Current.Value = o => o;
        try
        {
            await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });
            RecallOverride.ReadersTogether = true;
            await wrapped.RecallAsync(new RecallRequest { SessionId = "s", Query = "q" });
        }
        finally { RecallOverride.Current.Value = null; RecallOverride.ReadersTogether = false; }

        seen.Select(o => o!.ReadersTogether).Should().Equal(false, true);
    }

    [Fact]
    public void The_graph_arms_adjudicator_takes_one_call_at_a_time_and_three_with_readers_together()
    {
        RecallOverride.AdjudicatorInFlight.Should().Be(1);
        RecallOverride.ReadersTogether = true;
        try { RecallOverride.AdjudicatorInFlight.Should().Be(3); }
        finally { RecallOverride.ReadersTogether = false; }
    }
}
