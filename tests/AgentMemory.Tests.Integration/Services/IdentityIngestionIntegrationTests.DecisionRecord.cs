using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// B-IDENT-1 (design 53, sections 3.3 b, 4.2, 5.1 and 6.1): every identity decision records why it holds (class, outcome, basis, decider,
/// rank, chosen identity) and its candidates as hypotheses, without any decision changing. A scripted writer output and a scripted
/// identity gate: no model call. Off, the store holds no proof-schema node, edge or property.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private sealed record DecisionRecord(string DecisionId, string? Class, string? Outcome, string? Basis, string? Kind, string? Name, long? Rank,
        string? Chosen, long Revision, string Status);

    private ServiceProvider RecordHost(bool on = true, IIdentityTraceSink? sink = null, IIdentityAdjudicator? gate = null, bool keepDifferent = false,
        IIdentityContextProvider? hostContext = null, EntityIdentityPolicy? identityPolicy = null, bool conversational = true, bool joinExactNames = false) =>
        Host(conversationalPolicies: conversational, adjudicator: gate, hostContext: hostContext, identityPolicy: identityPolicy, configure: services =>
        {
            services.AddIdentityContractCheck();
            services.Configure<IdentityResolutionOptions>(options => { options.Proof.Enabled = on; options.KeepMentionsJudgedDifferent = keepDifferent;
                if (joinExactNames) options.Policies["PERSON"] = options.Policies["PERSON"] with { JoinSoleExactNameCandidate = true }; });
            if (sink is not null) services.AddIdentityTrace(sink);
        });

    private async Task<IReadOnlyList<DecisionRecord>> Records(string? messageId = null) => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync(
            (messageId is null ? "MATCH (d:IdentityDecision {owner_id:'pablito'})" :
                "MATCH (:IdentityMention {message_id:$messageId})-[:MENTION_DECIDED_BY]->(d:IdentityDecision {owner_id:'pablito'})") +
            " RETURN d.id AS id, d.proof_class AS c, d.outcome AS o, d.proof_basis AS b, d.decider_kind AS k, d.decider_name AS n, " +
            "d.authority_rank AS r, d.chosen_entity_id AS e, d.identity_revision AS v, d.identity_record_json AS json ORDER BY d.created_at, d.id", new { messageId });
        return (IReadOnlyList<DecisionRecord>)(await cursor.ToListAsync()).Select(row => new DecisionRecord(
            ValueExtensions.As<string>(row["id"]), Opt<string>(row["c"]), Opt<string>(row["o"]), Opt<string>(row["b"]), Opt<string>(row["k"]),
            Opt<string>(row["n"]), OptLong(row["r"]), Opt<string>(row["e"]), ValueExtensions.As<long>(row["v"]),
            System.Text.Json.JsonSerializer.Deserialize<IdentityDecision>(ValueExtensions.As<string>(row["json"]))!.Status.ToString())).ToList();
    });

    private static T? Opt<T>(object? value) where T : class => value is null ? null : ValueExtensions.As<T>(value);
    private static long? OptLong(object? value) => value is null ? null : ValueExtensions.As<long>(value);

    private async Task<DecisionRecord> RecordOf(string messageId) => (await Records(messageId)).Should().ContainSingle().Subject;

    private async Task<IReadOnlyList<IdentityHypothesisRecord>> Hypotheses(IServiceProvider services, DecisionRecord record) =>
        await services.GetRequiredService<IIdentityProofRepository>().ListHypothesesAsync("pablito", record.DecisionId, (int)record.Revision);

    /// <summary>The invariants of the design for the candidates of one revision: exactly one "new", at most one chosen, none when open, no score.</summary>
    private async Task<IReadOnlyList<IdentityHypothesisRecord>> AssertWellFormed(IServiceProvider services, DecisionRecord record)
    {
        var hypotheses = await Hypotheses(services, record);
        hypotheses.Count(h => h.Kind == "new").Should().Be(1);
        hypotheses.Count(h => h.Chosen).Should().BeLessThanOrEqualTo(1);
        if (record.Class == "open") hypotheses.Should().NotContain(h => h.Chosen, "an open decision chooses nobody");
        hypotheses.Should().OnlyContain(h => h.Score == null && h.Estimate == null, "no scorer exists yet: null means not computed");
        hypotheses.Select(h => h.Rank).Should().Equal(Enumerable.Range(1, hypotheses.Count));
        hypotheses.Where(h => h.Kind == "existing").Should().OnlyContain(h => h.CandidateEntityId != null);
        return hypotheses;
    }

    private const string TomasFull = "My friend Tomás Ruiz lives in Lyon.";
    private const string TomasFullAgain = "Tomás Ruiz scored his first goal on Saturday.";
    private const string TomasSon = "My son Tomás starts school in September.";
    private const string TomasGoal = "Tomás scored his first goal on Saturday.";

    private async Task<string> StoredPerson(IServiceProvider services) =>
        (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;

    // ── turn ingestion ──

    [Fact]
    public async Task A_first_mention_nobody_holds_is_presumed_minted_for_no_holder_with_only_a_new_hypothesis()
    {
        using var host = RecordHost(); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasFull));
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "dr-1", content: TomasFull);

        var record = await RecordOf("dr-1");
        record.Should().BeEquivalentTo(record with { Class = "presumed", Outcome = "minted", Basis = "no_holder", Kind = "rule", Rank = 1 });
        record.Chosen.Should().NotBeNullOrEmpty("the minted identity is the one the facts are bound to");
        (await Count($"(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{record.Chosen}'}})")).Should().Be(1);
        var hypotheses = await AssertWellFormed(scope.ServiceProvider, record);
        hypotheses.Should().ContainSingle().Which.Should().Match<IdentityHypothesisRecord>(h => h.Kind == "new" && h.Chosen);
    }

    [Fact]
    public async Task A_full_name_with_one_holder_is_proved_for_full_name_sole_holder()
    {
        using var host = RecordHost(joinExactNames: true); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasFull), ("dr-2", TomasFullAgain));
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "dr-1", content: TomasFull);
        var tomas = await StoredPerson(scope.ServiceProvider);
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "scored", "his first goal on Saturday"), messageId: "dr-2", content: TomasFullAgain);

        var record = await RecordOf("dr-2");
        record.Status.Should().Be("Confirmed");
        record.Class.Should().Be("proved"); record.Outcome.Should().Be("linked"); record.Basis.Should().Be("full_name_sole_holder");
        record.Kind.Should().Be("rule"); record.Rank.Should().Be(3); record.Chosen.Should().Be(tomas);
        var hypotheses = await AssertWellFormed(scope.ServiceProvider, record);
        hypotheses.Should().HaveCount(2);
        hypotheses[0].Should().Match<IdentityHypothesisRecord>(h => h.CandidateEntityId == tomas && h.Chosen && h.Kind == "existing");
        hypotheses[1].Kind.Should().Be("new"); hypotheses[1].Chosen.Should().BeFalse();
        hypotheses[0].Features.Should().ContainKey("f_writer_offered").WhoseValue.Should().Be("none");
    }

    [Fact]
    public async Task A_bare_first_name_confirmed_by_the_writers_reference_is_presumed_for_writer_offer_never_proved()
    {
        using var host = RecordHost(); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasSon), ("dr-2", TomasGoal));
        await Ingest(scope.ServiceProvider, Said("Tomás", "starts school in", "September"), messageId: "dr-1", content: TomasSon);
        var tomas = await StoredPerson(scope.ServiceProvider);
        await Ingest(scope.ServiceProvider, Said("Tomás", "scored", "his first goal on Saturday", new() { EntityId = tomas, Quote = "Tomás" }),
            messageId: "dr-2", content: TomasGoal);

        var record = await RecordOf("dr-2");
        record.Status.Should().Be("Confirmed");
        record.Class.Should().Be("presumed"); record.Outcome.Should().Be("linked"); record.Basis.Should().Be("writer_offer");
        record.Kind.Should().Be("rule"); record.Rank.Should().Be(1); record.Chosen.Should().Be(tomas);
        (await AssertWellFormed(scope.ServiceProvider, record)).Should().ContainSingle(h => h.Chosen).Which.CandidateEntityId.Should().Be(tomas);
    }

    [Fact]
    public async Task A_reference_the_writer_implied_is_presumed_for_writer_offer_and_says_so_in_the_decider()
    {
        using var host = RecordHost(); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasSon), ("dr-2", TomasGoal));
        await Ingest(scope.ServiceProvider, Said("Tomás", "starts school in", "September"), messageId: "dr-1", content: TomasSon);
        var tomas = await StoredPerson(scope.ServiceProvider);
        await Ingest(scope.ServiceProvider, Said("Tomás", "scored", "his first goal on Saturday", new() { EntityId = tomas, Quote = "Tomás", Implied = true }),
            messageId: "dr-2", content: TomasGoal);

        var record = await RecordOf("dr-2");
        record.Class.Should().Be("presumed"); record.Basis.Should().Be("writer_offer"); record.Name.Should().Be("writer_reference_implied");
        record.Chosen.Should().Be(tomas);
        var hypotheses = await AssertWellFormed(scope.ServiceProvider, record);
        hypotheses.Single(h => h.Kind == "existing").Features["f_writer_offered"].Should().Be("implied");
    }

    [Fact]
    public async Task A_verified_host_key_is_proved_at_the_highest_rank()
    {
        using var host = RecordHost(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy, conversational: false);
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        await Ingest(services, Input());

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Status.Should().Be("Confirmed");
        record.Class.Should().Be("proved"); record.Outcome.Should().Be("linked"); record.Basis.Should().Be("host_key");
        record.Kind.Should().Be("host_key"); record.Rank.Should().Be(6); record.Chosen.Should().Be("existing");
        (await AssertWellFormed(services, record)).Should().ContainSingle(h => h.Chosen).Which.CandidateEntityId.Should().Be("existing");
    }

    [Fact]
    public async Task A_pending_mention_is_open_for_margin_low_and_still_gets_an_identity_of_its_own_so_it_is_recorded_minted()
    {
        using var host = RecordHost(conversational: false); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go-live");
        await Ingest(services, Input());

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Status.Should().Be("Pending");
        record.Class.Should().Be("open"); record.Basis.Should().Be("margin_low"); record.Rank.Should().Be(1);
        record.Outcome.Should().Be("minted", "today's code gives the pending mention an identity of its own and binds its facts to it: the record says what the code did");
        (await Count("(:Fact)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity)")).Should().Be(1);
        record.Chosen.Should().StartWith("identity-observation-");
        (await Count($"(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{record.Chosen}'}})")).Should().Be(1, "the chosen identity is the one the binding resolves to");
        var hypotheses = await AssertWellFormed(services, record);
        hypotheses.Should().HaveCount(2).And.NotContain(h => h.Chosen);
        hypotheses[0].CandidateEntityId.Should().Be("existing");
        hypotheses[0].Features.Should().ContainKey("f_fuzzy");
        hypotheses[0].Features.Should().NotContainKey("f_name_form", "a feature that is not computed is not written");
    }

    [Fact]
    public async Task A_mention_kept_because_the_reader_judged_it_a_different_person_is_presumed_minted_for_reader_none()
    {
        var gate = new ScriptedDifferentGate();
        using var host = RecordHost(gate: gate, keepDifferent: true); using var scope = host.CreateScope();
        await I5Workload(scope.ServiceProvider, gate);

        var first = await RecordOf("c5-1");
        var second = await RecordOf("c5-2");
        second.Status.Should().Be("Pending", "the plan is still pending on the referred person");
        second.Class.Should().Be("presumed"); second.Outcome.Should().Be("minted"); second.Basis.Should().Be("reader_none");
        second.Kind.Should().Be("model"); second.Rank.Should().Be(2);
        second.Chosen.Should().NotBe(first.Chosen).And.StartWith("identity-observation-");
        var hypotheses = await AssertWellFormed(scope.ServiceProvider, second);
        hypotheses.Should().ContainSingle(h => h.Kind == "existing").Which.Chosen.Should().BeFalse();
        hypotheses.Single(h => h.Kind == "new").Chosen.Should().BeTrue("the minted person is the new-person hypothesis");
    }

    [Fact]
    public async Task A_replay_of_a_turn_writes_the_same_record_and_the_same_candidates()
    {
        using var host = RecordHost(); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasSon), ("dr-2", TomasGoal));
        await Ingest(scope.ServiceProvider, Said("Tomás", "starts school in", "September"), messageId: "dr-1", content: TomasSon);
        var tomas = await StoredPerson(scope.ServiceProvider);
        ExtractedEntityReference Reference() => new() { EntityId = tomas, Quote = "Tomás", Implied = true };
        await Ingest(scope.ServiceProvider, Said("Tomás", "scored", "his first goal on Saturday", Reference()), messageId: "dr-2", content: TomasGoal);
        var before = (await Records()).ToList(); var nodes = await Count("(:IdentityHypothesis)");
        await Ingest(scope.ServiceProvider, Said("Tomás", "scored", "his first goal on Saturday", Reference()), messageId: "dr-2", content: TomasGoal);

        (await Records()).Should().BeEquivalentTo(before);
        (await Count("(:IdentityHypothesis)")).Should().Be(nodes);
    }

    [Fact]
    public async Task Each_decision_has_exactly_one_new_hypothesis_and_at_most_one_chosen_across_a_mixed_store()
    {
        var gate = new ScriptedDifferentGate();
        using var host = RecordHost(gate: gate, keepDifferent: true); using var scope = host.CreateScope();
        await I5Workload(scope.ServiceProvider, gate);

        var records = await Records();
        records.Should().HaveCount(2);
        foreach (var record in records) await AssertWellFormed(scope.ServiceProvider, record);
        (await Count("(d:IdentityDecision)")).Should().Be(await Count("(:IdentityDecision)-[:HAS_IDENTITY_REVISION]->(:IdentityDecisionRevision)-[:HAS_HYPOTHESIS]->(:IdentityHypothesis {kind:'new'})"));
    }

    // ── I2, with the switch on ──

    [Fact]
    public async Task Contract_I2_with_the_switch_on_counts_no_decision_without_a_proof_class()
    {
        using var host = RecordHost(); using var scope = host.CreateScope();
        var report = await I2Workload(scope.ServiceProvider);

        var i2 = report["I2"];
        i2.Countability.Should().Be(IdentityInvariantCountability.Full);
        i2.Counts["decisions"].Should().Be(2);
        i2.Violations.Should().Be(0, "every decision written with the switch on carries its class");
    }

    // ── the switch off ──

    [Fact]
    public async Task With_the_switch_off_no_record_is_written_for_a_turn_a_pending_mention_or_a_review()
    {
        using var host = RecordHost(on: false, conversational: false); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go-live");
        await Ingest(services, Input());
        var pending = (await StoredDecisions()).Should().ContainSingle().Subject;
        await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(ReviewOf(pending, "off-1", IdentityReviewAction.Confirm, "pablito", "existing"), "pablito");
        await RewrittenNameWorkload(services);

        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
        (await Count("(:IdentityDecisionRevision)")).Should().BeGreaterThan(2, "the review made its revision");
    }

    [Fact]
    public async Task With_the_switch_off_the_trace_holds_no_proof_record()
    {
        var sink = new RecordingTraceSink();
        using var host = RecordHost(on: false, sink); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);

        sink.Records.Should().NotBeEmpty().And.NotContain(record => record.Component == "IdentityIngestion.IdentityProof");
        sink.Records.SelectMany(record => record.ReasonCodes).Should().NotContain(code => code.StartsWith("proof:") || code.StartsWith("basis:"));
    }

    // ── the trace ──

    [Fact]
    public async Task With_the_switch_on_the_trace_says_the_class_and_the_basis_by_codes_only()
    {
        var sink = new RecordingTraceSink();
        using var host = RecordHost(sink: sink, joinExactNames: true); using var scope = host.CreateScope();
        await StoreContractTurns(("dr-1", TomasFull), ("dr-2", TomasFullAgain));
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "dr-1", content: TomasFull);
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "scored", "his first goal on Saturday"), messageId: "dr-2", content: TomasFullAgain);

        var proofs = sink.Records.Where(record => record.Component == "IdentityIngestion.IdentityProof").ToList();
        proofs.Should().HaveCount(2).And.OnlyContain(record => record.Stage == IdentityTraceStage.Identify);
        proofs.Should().ContainSingle(record => record.SourceId == "dr-1").Which.ReasonCodes.Should().Equal("proof:presumed", "basis:no_holder");
        proofs.Should().ContainSingle(record => record.SourceId == "dr-2").Which.ReasonCodes.Should().Equal("proof:proved", "basis:full_name_sole_holder");
        proofs.SelectMany(record => record.ReasonCodes).Should().OnlyContain(code => code.StartsWith("proof:") || code.StartsWith("basis:"));
        sink.Records.Where(record => record.Component == "IdentityIngestion.PlanAsync").SelectMany(record => record.ReasonCodes)
            .Should().NotContain(code => code.StartsWith("proof:"), "the plan's own record is as it was");
    }

    // ── review: confirm, reject and revoke, by actor ──

    private static IdentityReviewRequest ReviewOf(IdentityDecision decision, string operation, IdentityReviewAction action, string actor, string? candidate = null) => new()
    {
        DecisionId = decision.DecisionId, OperationId = operation, ExpectedVersion = decision.Version, Action = action, CandidateEntityId = candidate,
        Actor = actor, Reason = "Fixture explicit identity review",
    };

    private async Task<(ServiceProvider Host, IServiceScope Scope, DecisionRecord Pending)> PendingAcme()
    {
        var host = RecordHost(conversational: false); var scope = host.CreateScope();
        await Seed(scope.ServiceProvider, "Acme go-live");
        await Ingest(scope.ServiceProvider, Input());
        return (host, scope, (await Records()).Should().ContainSingle().Subject);
    }

    [Theory]
    [InlineData("pablito", "user", "user", 5)]
    [InlineData("support-agent", "reviewer", "reviewer", 4)]
    public async Task A_review_that_confirms_is_proved_by_its_actor_with_its_rank_in_the_review_s_transaction(string actor, string kind, string basis, int rank)
    {
        var (host, scope, pending) = await PendingAcme(); using var _ = host; using var __ = scope;
        var services = scope.ServiceProvider;
        var decision = (await StoredDecisions()).Single();
        await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(ReviewOf(decision, "rc-1", IdentityReviewAction.Confirm, actor, "existing"), "pablito");

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Revision.Should().Be(2);
        record.Class.Should().Be("proved"); record.Outcome.Should().Be("linked"); record.Basis.Should().Be(basis);
        record.Kind.Should().Be(kind); record.Name.Should().Be(actor); record.Rank.Should().Be(rank); record.Chosen.Should().Be("existing");
        var hypotheses = await AssertWellFormed(services, record);
        hypotheses.Should().ContainSingle(h => h.Chosen).Which.CandidateEntityId.Should().Be("existing");
        hypotheses.Single(h => h.CandidateEntityId == "existing").Features.Should().ContainKey("f_fuzzy", "the candidate's features are kept from the revision the review replaced");
        // The revision the review replaced keeps its own record.
        var first = await services.GetRequiredService<IIdentityProofRepository>().ListHypothesesAsync("pablito", record.DecisionId, 1);
        first.Should().HaveCount(2).And.NotContain(h => h.Chosen);
        (await Count("(:IdentityDecisionRevision {identity_revision:1, proof_class:'open'})")).Should().Be(1);
        (await Count($"(:IdentityDecisionRevision {{identity_revision:2, proof_class:'proved', trigger:'review', trigger_ref:'rc-1'}})")).Should().Be(1);
    }

    [Fact]
    public async Task A_review_that_rejects_the_only_candidate_is_proved_minted_by_its_actor_and_marks_the_candidate()
    {
        var (host, scope, _) = await PendingAcme(); using var _h = host; using var _s = scope;
        var services = scope.ServiceProvider;
        var decision = (await StoredDecisions()).Single();
        await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(ReviewOf(decision, "rj-1", IdentityReviewAction.Reject, "pablito", "existing"), "pablito");

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Status.Should().Be("New");
        record.Class.Should().Be("proved"); record.Outcome.Should().Be("minted"); record.Basis.Should().Be("user"); record.Rank.Should().Be(5);
        record.Chosen.Should().StartWith("identity-observation-");
        var hypotheses = await AssertWellFormed(services, record);
        hypotheses.Single(h => h.CandidateEntityId == "existing").Should().Match<IdentityHypothesisRecord>(h => !h.Eligible && h.IneligibleReason == "rejected_on_review" && !h.Chosen);
        hypotheses.Single(h => h.Kind == "new").Chosen.Should().BeTrue();
    }

    [Fact]
    public async Task A_review_that_revokes_a_confirmation_is_proved_minted_and_a_later_review_is_recorded_as_decided()
    {
        var (host, scope, _) = await PendingAcme(); using var _h = host; using var _s = scope;
        var services = scope.ServiceProvider; var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var pending = (await StoredDecisions()).Single();
        var confirmed = (await decisions.ReviewAsync(ReviewOf(pending, "rv-1", IdentityReviewAction.Confirm, "support-agent", "existing"), "pablito")).CurrentDecision;
        await decisions.ReviewAsync(ReviewOf(confirmed, "rv-2", IdentityReviewAction.Revoke, "pablito"), "pablito");

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Revision.Should().Be(3);
        record.Class.Should().Be("proved"); record.Outcome.Should().Be("minted"); record.Basis.Should().Be("user"); record.Rank.Should().Be(5);
        await AssertWellFormed(services, record);

        // A reviewer's later review (rank 4) moves the decision today: refusing a lower rank is the authority step's job, before
        // the move. The record says what was decided, so it never disagrees with the decision's link.
        var revoked = (await StoredDecisions()).Single();
        await decisions.ReviewAsync(ReviewOf(revoked, "rv-3", IdentityReviewAction.Confirm, "support-agent", "existing"), "pablito");
        var after = (await Records()).Should().ContainSingle().Subject;
        after.Revision.Should().Be(4);
        after.Class.Should().Be("proved"); after.Basis.Should().Be("reviewer"); after.Rank.Should().Be(4);
        after.Outcome.Should().Be("linked"); after.Chosen.Should().Be("existing");
        (await Count("(:IdentityDecisionRevision {identity_revision:4, proof_class:'proved', authority_rank:4})")).Should().Be(1);
        (await Count("(:IdentityDecisionRevision {identity_revision:3, authority_rank:5, outcome:'minted'})")).Should().Be(1, "the user's revision keeps its own record");
        (await Count("(d:IdentityDecision)-[:RESOLVES_TO]->(e:Entity) WHERE e.id = d.chosen_entity_id")).Should().Be(1, "the record names the decision's own target");
    }

    [Fact]
    public async Task A_review_of_a_decision_written_before_the_switch_was_on_records_its_candidates_from_the_decision()
    {
        // Written with the switch off, reviewed with it on: the earlier revision has no hypotheses.
        using (var off = RecordHost(on: false, conversational: false))
        using (var offScope = off.CreateScope())
        {
            await Seed(offScope.ServiceProvider, "Acme go-live");
            await Ingest(offScope.ServiceProvider, Input());
        }
        using var host = RecordHost(conversational: false); using var scope = host.CreateScope();
        var decision = (await StoredDecisions()).Single();
        await scope.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(ReviewOf(decision, "pre-1", IdentityReviewAction.Confirm, "pablito", "existing"), "pablito");

        var record = (await Records()).Should().ContainSingle().Subject;
        record.Class.Should().Be("proved"); record.Revision.Should().Be(2);
        (await AssertWellFormed(scope.ServiceProvider, record)).Should().ContainSingle(h => h.Chosen).Which.CandidateEntityId.Should().Be("existing");
    }
}
