using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// B-FILE-3 (design 53, section 4.4 F3): with <see cref="ExtractionOptions.ClassAwareClose"/> a close whose premise is not <c>hard</c>
/// (a link only presumed or still open, or two different people) is held: the old fact stays live, its premise is stored as
/// <c>held</c>, and the old fact is marked <c>POSSIBLY_REPLACED_BY</c> the new one, in one unit. A <c>hard</c> close is applied as
/// before. Scripted writer output and a scripted identity gate: no model call. Uses the ClosurePremises fixtures of B-FILE-2.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    /// <summary>A ClosurePremises host (B-FILE-2) with ClassAwareClose set the way a host sets it.</summary>
    private ServiceProvider ClassAwareHost(bool classAware = true, bool identity = true, bool proof = true, IIdentityTraceSink? sink = null) =>
        PremiseHost(premises: true, identity: identity, proof: proof, sink: sink,
            more: services => services.Configure<MemoryOptions>(options => options.Extraction.ClassAwareClose = classAware));

    private Task<long> Marks() => Count("()-[:POSSIBLY_REPLACED_BY]->()");

    /// <summary>The properties of the one mark from <paramref name="closedId"/> to <paramref name="closingId"/>, as text.</summary>
    private async Task<Dictionary<string, string>> MarkOf(string closedId, string closingId) => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var row = await (await runner.RunAsync(
            "MATCH (:Fact {id:$closedId})-[r:POSSIBLY_REPLACED_BY]->(:Fact {id:$closingId}) RETURN properties(r) AS p", new { closedId, closingId })).SingleAsync();
        return ValueExtensions.As<Dictionary<string, object>>(row["p"]).ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? "null", StringComparer.Ordinal);
    });

    private static readonly DateTimeOffset HostNow = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    // ── the switch reaches the code that reads it ──

    [Fact]
    public void ClassAwareClose_set_the_way_a_host_sets_it_reaches_the_persistence_stage_s_options()
    {
        using var host = ClassAwareHost(identity: false);
        var options = host.GetRequiredService<IOptions<ExtractionOptions>>().Value;
        options.ClassAwareClose.Should().BeTrue(); options.ClosurePremises.Should().BeTrue();
        using var off = ClassAwareHost(classAware: false, identity: false);
        off.GetRequiredService<IOptions<ExtractionOptions>>().Value.ClassAwareClose.Should().BeFalse();
    }

    [Fact]
    public void ClassAwareClose_without_ClosurePremises_refuses_to_start()
    {
        using var host = PremiseHost(premises: false,
            more: services => services.Configure<MemoryOptions>(options => options.Extraction.ClassAwareClose = true));

        var act = () => host.GetRequiredService<IOptions<ExtractionOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*ClassAwareClose*ClosurePremises*");
    }

    // ── a presumed link holds the close ──

    [Fact]
    public async Task A_replace_resting_on_a_presumed_link_keeps_both_facts_live_marks_the_old_one_and_stores_a_held_premise()
    {
        var sink = new PremiseSink();
        using var host = ClassAwareHost(sink: sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (first, second, _) = await ThreeMentionsOfOnePerson(services);
        var before = await NodeOf("Fact", first.FactId);

        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeFalse("the close is held, not applied");

        var facts = services.GetRequiredService<IFactRepository>();
        (await facts.GetByIdAsync(first.FactId))!.InvalidatedAtUtc.Should().BeNull("the old value stays live");
        (await facts.GetByIdAsync(second.FactId))!.InvalidatedAtUtc.Should().BeNull();
        (await NodeOf("Fact", first.FactId)).Should().Equal(before, "a hold writes nothing on the old fact");
        (await Count($"(:Fact {{id:'{first.FactId}'}})-[:SUPERSEDED_BY]->()")).Should().Be(0);

        var premise = (await PremisesOf(services, first.FactId)).Should().ContainSingle().Subject;
        premise.Kind.Should().Be("held"); premise.State.Should().Be("standing"); premise.Source.Should().Be("WriterNamed");
        premise.SameIdentity.Should().Be("same"); premise.ClosedClass.Should().Be("presumed"); premise.ClosingClass.Should().Be("proved");
        premise.ClosingFactId.Should().Be(second.FactId);
        (await Count($"(:ClosurePremise {{id:'{premise.Id}'}})-[:RELIED_ON]->(:IdentityDecision)")).Should().Be(2);

        (await Marks()).Should().Be(1);
        var mark = await MarkOf(first.FactId, second.FactId);
        mark.Keys.Should().BeEquivalentTo(["source", "created_at", "closed_class", "closing_class", "same_identity"]);
        mark["source"].Should().Be("WriterNamed"); mark["same_identity"].Should().Be("same");
        mark["closed_class"].Should().Be("presumed"); mark["closing_class"].Should().Be("proved");
        AsTime(mark["created_at"]).Should().Be(HostNow);

        var record = sink.Of("ClosingPremiseGuard").Should().ContainSingle().Subject;
        record.Decision.Should().Be("held");
        record.ReasonCodes.Should().BeEquivalentTo(["same_identity", "closed_class:presumed", "closing_class:proved", "source:WriterNamed"]);
        record.InputIds.Should().Equal(first.FactId, second.FactId);

        // The same close proposed again is the same hold: one premise, one mark.
        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeFalse();
        (await Premises()).Should().Be(1); (await Marks()).Should().Be(1);
        (await Contract(services))["I3"].Violations.Should().Be(0, "no fact was closed, so none lacks a premise");
    }

    [Fact]
    public async Task Two_different_people_are_held_apart_and_the_mark_says_different()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cp-1", "Tomás Ruiz lives in Lyon."), ("cp-2", "Irene Vega lives in Lyon now."));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "cp-1", content: "Tomás Ruiz lives in Lyon.");
        await Ingest(services, Said("Irene Vega", "lives in", "Lyon now"), messageId: "cp-2", content: "Irene Vega lives in Lyon now.");
        var closed = await TheFact(services, "Tomás Ruiz", "Lyon"); var closing = await TheFact(services, "Irene Vega", "Lyon now");

        (await Close(services, closed.FactId, closing.FactId, ClosingSource.SimilarityJudge)).Should().BeFalse();

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(closed.FactId))!.InvalidatedAtUtc.Should().BeNull("another person's value is not closed");
        (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = "held", SameIdentity = "different", Source = "SimilarityJudge" }, o => o.ExcludingMissingMembers());
        (await MarkOf(closed.FactId, closing.FactId))["same_identity"].Should().Be("different");
    }

    // ── a hard premise closes as today ──

    [Fact]
    public async Task A_replace_on_a_proved_link_closes_as_today_with_no_mark()
    {
        var sink = new PremiseSink();
        using var host = ClassAwareHost(sink: sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (_, second, third) = await ThreeMentionsOfOnePerson(services);

        (await Close(services, second.FactId, third.FactId, ClosingSource.WriterNamed)).Should().BeTrue();

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(second.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await Count($"(:Fact {{id:'{second.FactId}'}})-[:SUPERSEDED_BY]->(:Fact {{id:'{third.FactId}'}})")).Should().Be(1);
        var premise = (await PremisesOf(services, second.FactId)).Should().ContainSingle().Subject;
        premise.Kind.Should().Be("hard"); premise.ClosedClass.Should().Be("proved"); premise.ClosingClass.Should().Be("proved");
        (await Marks()).Should().Be(0);
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.Decision.Should().Be("hard");
    }

    [Fact]
    public async Task A_replace_with_no_person_subject_link_on_a_side_closes_as_today()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cp-1", "Tomás lives in Madrid."), ("cp-2", "Tomás lives in Valencia now."));
        await Ingest(services, Said("Tomás", "likes", "tea", entity: false), messageId: "cp-1", content: "Tomás lives in Madrid.");
        await Ingest(services, Said("Tomás", "likes", "coffee", entity: false), messageId: "cp-2", content: "Tomás lives in Valencia now.");
        var closed = await TheFact(services, "Tomás", "tea"); var closing = await TheFact(services, "Tomás", "coffee");

        (await Close(services, closed.FactId, closing.FactId, ClosingSource.DeterministicReplacement)).Should().BeTrue();

        (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = "hard", SameIdentity = "unknown" }, o => o.ExcludingMissingMembers());
        (await Marks()).Should().Be(0);
    }

    [Fact]
    public async Task A_replaced_fact_through_ingestion_with_identity_off_closes_as_today()
    {
        using var host = ClassAwareHost(identity: false, proof: false); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, Lives("Madrid"));
        await Ingest(services, Lives("Valencia"));

        var closed = await TheFact(services, "Tomás", "Madrid");
        closed.InvalidatedAtUtc.Should().NotBeNull("neither fact has a person subject link: the premise is hard");
        (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Which.Kind.Should().Be("hard");
        (await Marks()).Should().Be(0);
    }

    // ── off is ClosurePremises alone ──

    [Fact]
    public async Task With_the_switch_off_a_presumed_replace_closes_exactly_as_with_ClosurePremises_alone()
    {
        var sink = new PremiseSink();
        using var host = ClassAwareHost(classAware: false, sink: sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (first, second, _) = await ThreeMentionsOfOnePerson(services);

        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeTrue();

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(first.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await PremisesOf(services, first.FactId)).Should().ContainSingle().Which.Kind.Should().Be("reopenable");
        (await Marks()).Should().Be(0);
        (await Count("(p:ClosurePremise {kind:'held'})")).Should().Be(0);
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.Decision.Should().Be("reopenable");
    }

    // ── a later hard close, and deletes ──

    [Fact]
    public async Task A_held_fact_closed_later_by_a_hard_close_is_closed_and_the_mark_stays_as_history()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (_, second, third) = await ThreeMentionsOfOnePerson(services);
        await StoreContractTurns(("cp-4", "Irene Vega lives in Lyon now."));
        await Ingest(services, Said("Irene Vega", "plays", "chess now"), messageId: "cp-4", content: "Irene Vega lives in Lyon now.");
        var irene = await TheFact(services, "Irene Vega", "chess now");

        (await Close(services, second.FactId, irene.FactId, ClosingSource.SimilarityJudge)).Should().BeFalse("another person: held");
        (await Close(services, second.FactId, third.FactId, ClosingSource.WriterNamed)).Should().BeTrue("one person, both proved: hard");

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(second.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await PremisesOf(services, second.FactId)).Select(p => (p.ClosingFactId, p.Kind))
            .Should().BeEquivalentTo([(irene.FactId, "held"), (third.FactId, "hard")]);
        (await Count($"(:Fact {{id:'{second.FactId}'}})-[:POSSIBLY_REPLACED_BY]->(:Fact {{id:'{irene.FactId}'}})")).Should().Be(1, "the mark stays as history");
        (await Contract(services))["I3"].Violations.Should().Be(0);
    }

    private async Task<(IServiceProvider Services, Fact Old, Fact New)> HeldPair(IServiceScope scope)
    {
        var services = scope.ServiceProvider;
        var (first, second, _) = await ThreeMentionsOfOnePerson(services);
        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeFalse();
        (await Marks()).Should().Be(1);
        return (services, first, second);
    }

    [Fact]
    public async Task Deleting_the_new_fact_removes_the_mark_and_keeps_the_old_fact_live()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope();
        var (services, old, @new) = await HeldPair(scope);
        var facts = services.GetRequiredService<IFactRepository>();

        (await facts.DeleteAsync(@new.FactId, Scope)).Should().BeTrue();

        (await Marks()).Should().Be(0, "no mark outlives either of its facts");
        (await facts.GetByIdAsync(old.FactId))!.InvalidatedAtUtc.Should().BeNull();
        (await PremisesOf(services, old.FactId)).Should().ContainSingle("a premise whose closing fact is deleted stays, as with ClosurePremises alone")
            .Which.Kind.Should().Be("held");

        (await facts.DeleteAsync(old.FactId, Scope)).Should().BeTrue();
        (await Premises()).Should().Be(0); (await Marks()).Should().Be(0);
    }

    [Fact]
    public async Task Deleting_the_old_fact_removes_the_mark_and_its_held_premise()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope();
        var (services, old, @new) = await HeldPair(scope);

        (await services.GetRequiredService<IFactRepository>().DeleteAsync(old.FactId, Scope)).Should().BeTrue();

        (await Marks()).Should().Be(0);
        (await Premises()).Should().Be(0, "the premise of a deleted fact goes with it");
        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(@new.FactId)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_hard_prune_of_both_facts_leaves_no_mark_and_no_premise()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope();
        await HeldPair(scope);
        var decay = new Neo4jMemoryDecayService(fixture.TransactionRunner, TimeProvider.System,
            Options.Create(new MemoryDecayOptions { MinRetentionScore = 2, NonDestructive = false }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Neo4jMemoryDecayService>.Instance,
            neo4jOptions: Options.Create(new Neo4jOptions { Extensions = new HashSet<string> { "identity-evidence" } }));

        await decay.PruneExpiredMemoriesAsync(Scope);

        (await Count("(:Fact)")).Should().Be(0);
        (await Marks()).Should().Be(0); (await Premises()).Should().Be(0);
    }

    // ── the owner's copy ──

    [Fact]
    public async Task Export_and_import_carry_the_mark_to_another_owner()
    {
        using var host = ClassAwareHost(); using var scope = host.CreateScope();
        var (services, old, @new) = await HeldPair(scope);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
        file.IdentityState!.Edges.Should().ContainSingle(e => e.Type == "POSSIBLY_REPLACED_BY");

        await owners.ImportAsync(file, "copy-owner");

        (await Count("(:Fact {owner_id:'copy-owner'})-[:POSSIBLY_REPLACED_BY]->(:Fact {owner_id:'copy-owner'})")).Should().Be(1);
        var copy = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<Dictionary<string, object>>((await (await runner.RunAsync(
            "MATCH (:Fact {owner_id:'copy-owner'})-[r:POSSIBLY_REPLACED_BY]->(:Fact {owner_id:'copy-owner'}) RETURN properties(r) AS p")).SingleAsync())["p"]));
        var original = await MarkOf(old.FactId, @new.FactId);
        var copied = copy.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString() ?? "null", StringComparer.Ordinal);
        copied.Keys.Should().BeEquivalentTo(original.Keys);
        foreach (var name in new[] { "source", "closed_class", "closing_class", "same_identity" }) copied[name].Should().Be(original[name], name);
        AsTime(copied["created_at"]).Should().Be(AsTime(original["created_at"]));
    }

    // ── through ingestion, with the contract check ──

    [Fact]
    public async Task A_writer_named_close_on_a_presumed_link_through_ingestion_is_held_and_no_invariant_counts_more()
    {
        var sink = new PremiseSink();
        var (closedOff, _) = await WriterNamedClose("same", keyed: false, premises: true, new PremiseSink(), proof: true, classAware: false);
        var off = WriterNamedReport;
        closedOff.Should().BeTrue();

        await InitializeAsync();
        var (closed, priorId) = await WriterNamedClose("same", keyed: false, premises: true, sink, proof: true, classAware: true);

        closed.Should().BeFalse("the writer's word is a presumption: the close is held");
        var premise = WriterNamedResult.Premises.Should().ContainSingle().Subject;
        premise.Kind.Should().Be("held"); premise.Source.Should().Be("WriterNamed"); premise.SameIdentity.Should().Be("same");
        (await Count($"(:Fact {{id:'{priorId}'}})-[:POSSIBLY_REPLACED_BY]->(:Fact)")).Should().Be(1);
        (await Count("(f:Fact) WHERE f.invalidated_at IS NULL")).Should().Be(2, "both values are live");
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.Decision.Should().Be("held");
        var on = WriterNamedReport;
        on["I3"].Violations.Should().Be(0); on["I3"].Counts["closed"].Should().Be(0);
        foreach (var invariant in on.Invariants)
            invariant.Violations.Should().Be(off[invariant.Id].Violations, $"{invariant.Id}: a held pair is not a violation");
        on.TotalViolations.Should().Be(0);
    }

    [Fact]
    public async Task Two_people_the_host_did_not_key_apart_are_held_through_ingestion()
    {
        var sink = new PremiseSink();
        var (closed, priorId) = await WriterNamedClose("different", keyed: false, premises: true, sink, proof: true, classAware: true);

        closed.Should().BeFalse("the namesake's value stays live");
        WriterNamedResult.Premises.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = "held", SameIdentity = "different" }, o => o.ExcludingMissingMembers());
        (await Count($"(:Fact {{id:'{priorId}'}})-[:POSSIBLY_REPLACED_BY {{same_identity:'different'}}]->(:Fact)")).Should().Be(1);
        WriterNamedReport.TotalViolations.Should().Be(0);
    }
    // ── CLOSE-ACROSS (1 Jan 2027): only a close between two identities is held ──

    /// <summary>A ClassAwareClose host with ClassAwareCloseAcrossIdentitiesOnly set the way a host sets it.</summary>
    private ServiceProvider AcrossHost(IIdentityTraceSink? sink = null) =>
        PremiseHost(premises: true, identity: true, proof: true, sink: sink,
            more: services => services.Configure<MemoryOptions>(options =>
            {
                options.Extraction.ClassAwareClose = true;
                options.Extraction.ClassAwareCloseAcrossIdentitiesOnly = true;
            }));

    [Fact]
    public void Across_identities_only_set_the_way_a_host_sets_it_reaches_the_options_and_needs_ClassAwareClose()
    {
        using var host = AcrossHost();
        host.GetRequiredService<IOptions<ExtractionOptions>>().Value.ClassAwareCloseAcrossIdentitiesOnly.Should().BeTrue();
        using var bare = PremiseHost(premises: true,
            more: services => services.Configure<MemoryOptions>(options => options.Extraction.ClassAwareCloseAcrossIdentitiesOnly = true));

        var act = () => bare.GetRequiredService<IOptions<ExtractionOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*ClassAwareCloseAcrossIdentitiesOnly*ClassAwareClose*");
    }

    [Fact]
    public async Task Across_identities_only_a_presumed_replace_of_one_person_closes_as_with_ClosurePremises_alone()
    {
        var sink = new PremiseSink();
        using var host = AcrossHost(sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (first, second, _) = await ThreeMentionsOfOnePerson(services);

        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeTrue("one identity: a true update closes");

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(first.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await PremisesOf(services, first.FactId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = "reopenable", SameIdentity = "same" }, o => o.ExcludingMissingMembers());
        (await Marks()).Should().Be(0);
        (await Count("(p:ClosurePremise {kind:'held'})")).Should().Be(0);
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.Decision.Should().Be("reopenable");
        (await Contract(services))["I3"].Violations.Should().Be(0, "the closed fact has its premise");
    }

    [Fact]
    public async Task Across_identities_only_two_different_people_are_held_apart_and_the_mark_says_different()
    {
        using var host = AcrossHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("ca-1", "Tomás Ruiz lives in Lyon."), ("ca-2", "Irene Vega lives in Lyon now."));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "ca-1", content: "Tomás Ruiz lives in Lyon.");
        await Ingest(services, Said("Irene Vega", "lives in", "Lyon now"), messageId: "ca-2", content: "Irene Vega lives in Lyon now.");
        var closed = await TheFact(services, "Tomás Ruiz", "Lyon"); var closing = await TheFact(services, "Irene Vega", "Lyon now");

        (await Close(services, closed.FactId, closing.FactId, ClosingSource.WriterNamed)).Should().BeFalse("two people: held");

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(closed.FactId))!.InvalidatedAtUtc.Should().BeNull("another person's value is not closed");
        (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = "held", SameIdentity = "different" }, o => o.ExcludingMissingMembers());
        (await MarkOf(closed.FactId, closing.FactId))["same_identity"].Should().Be("different");
    }
}
