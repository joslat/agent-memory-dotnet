using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// F04 REOPEN (design fixes/F04, plan B8, design 53 section 4.4 F5): with <see cref="IdentityReviewRequest.ReopenRelyingCloses"/> a
/// review that moves the link a close relied on undoes the close in the review's own transaction. The closed fact gets back what the
/// close overwrote, the close's <c>SUPERSEDED_BY</c> edge goes, and the premise is <c>reopened</c> with the review's actor and
/// operation. Scripted writer output and a scripted identity gate: no model call. Uses the ClosurePremises fixtures of B-FILE-2.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string Reviewer = "human:pablito";

    /// <summary>A ClosurePremises host with identity and proof classes, and ReopenClosesOnReview set the way a host sets it.</summary>
    private ServiceProvider ReopenHost(bool reopenOption = false) =>
        PremiseHost(premises: true, identity: true, proof: true,
            more: services => services.Configure<MemoryOptions>(options => options.Extraction.ReopenClosesOnReview = reopenOption));

    /// <summary>
    /// Tomás Ruiz's first fact (Lyon, a presumed link) closed by his second (a proved link to the first): a <c>reopenable</c> premise
    /// whose closing side relied on the second mention's confirmed link. Returns the closed fact as it was before the close.
    /// </summary>
    private async Task<(IServiceProvider Services, Fact Closed, Fact Closing, ClosurePremiseRecord Premise, Dictionary<string, string> BeforeClose)>
        PresumedClose(IServiceScope scope)
    {
        var services = scope.ServiceProvider;
        var (first, second, _) = await ThreeMentionsOfOnePerson(services);
        var before = await NodeOf("Fact", first.FactId);
        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeTrue();
        var premise = (await PremisesOf(services, first.FactId)).Should().ContainSingle().Subject;
        premise.Kind.Should().Be("reopenable"); premise.State.Should().Be("standing");
        premise.ClosingDecisionId.Should().NotBeNullOrEmpty(); premise.ClosingDecisionRevision.Should().Be(1);
        return (services, first, second, premise, before);
    }

    private static async Task<IdentityReviewResult> Revoke(IServiceProvider services, string decisionId, bool reopen,
        string operation = "revoke-link", string owner = "pablito")
    {
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var current = (await decisions.GetAsync(decisionId, owner))!;
        current.Status.Should().Be(IdentityDecisionKind.Confirmed, "precondition: only a confirmed link can be revoked");
        return await decisions.ReviewAsync(new()
        {
            DecisionId = decisionId, OperationId = operation, ExpectedVersion = current.Version, Action = IdentityReviewAction.Revoke,
            Actor = Reviewer, Reason = "two people named Tomás Ruiz", ReopenRelyingCloses = reopen,
        }, owner);
    }

    private Task<long> SupersededBy(string closedId, string? closingId = null) =>
        Count($"(:Fact {{id:'{closedId}'}})-[:SUPERSEDED_BY]->({(closingId is null ? "" : $":Fact {{id:'{closingId}'}}")})");

    // ── the switch reaches the code that reads it ──

    [Fact]
    public void ReopenClosesOnReview_set_the_way_a_host_sets_it_reaches_the_options_and_needs_ClosurePremises()
    {
        using var host = ReopenHost(reopenOption: true);
        host.GetRequiredService<IOptions<ExtractionOptions>>().Value.ReopenClosesOnReview.Should().BeTrue();
        using var off = ReopenHost();
        off.GetRequiredService<IOptions<ExtractionOptions>>().Value.ReopenClosesOnReview.Should().BeFalse();
    }

    [Fact]
    public void ReopenClosesOnReview_without_ClosurePremises_refuses_to_start()
    {
        using var host = PremiseHost(premises: false,
            more: services => services.Configure<MemoryOptions>(options => options.Extraction.ReopenClosesOnReview = true));

        var act = () => host.GetRequiredService<IOptions<ExtractionOptions>>().Value;

        act.Should().Throw<OptionsValidationException>().WithMessage("*ReopenClosesOnReview*ClosurePremises*");
    }

    // ── a revoke that asks for it reopens the close ──

    [Fact]
    public async Task A_revoke_that_asks_for_it_reopens_the_close_that_relied_on_the_revoked_link()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope();
        var (services, closed, closing, premise, beforeClose) = await PresumedClose(scope);
        var facts = services.GetRequiredService<IFactRepository>();
        (await facts.GetByIdAsync(closed.FactId))!.InvalidatedAtUtc.Should().NotBeNull("precondition: the close is applied");

        var reviewed = await Revoke(services, premise.ClosingDecisionId!, reopen: true);

        reviewed.AlreadyApplied.Should().BeFalse();
        reviewed.CurrentDecision.Status.Should().Be(IdentityDecisionKind.New);
        (await facts.GetByIdAsync(closed.FactId))!.InvalidatedAtUtc.Should().BeNull("the closed fact is live again");
        (await NodeOf("Fact", closed.FactId)).Should().Equal(beforeClose, "the closed fact has back exactly what the close overwrote");
        (await SupersededBy(closed.FactId)).Should().Be(0, "the close's SUPERSEDED_BY edge goes");
        (await facts.GetByIdAsync(closing.FactId))!.InvalidatedAtUtc.Should().BeNull("the closing fact stays live");

        var reopened = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        reopened.State.Should().Be("reopened");
        reopened.ReopenedBy.Should().Be(Reviewer);
        reopened.ReopenedOperationId.Should().Be("revoke-link");
        reopened.ReopenedAtUtc.Should().Be(reviewed.AppliedRevision.LatestReview!.PerformedAtUtc, "the review's own clock");
        reopened.ReopenedNote.Should().BeNull("the fact was restored");
        reopened.Should().BeEquivalentTo(premise, o => o.Excluding(p => p.State).Excluding(p => p.ReopenedAtUtc).Excluding(p => p.ReopenedBy)
            .Excluding(p => p.ReopenedOperationId), "the record of the close is kept");
        (await Count($"(:Fact {{id:'{closed.FactId}'}})-[:CLOSED_ON]->(:ClosurePremise {{id:'{premise.Id}'}})-[:CLOSED_BY]->(:Fact {{id:'{closing.FactId}'}})"))
            .Should().Be(1);
        (await Count($"(:ClosurePremise {{id:'{premise.Id}'}})-[:RELIED_ON]->(:IdentityDecision)")).Should().Be(2);
        (await Contract(services))["I3"].Violations.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_same_revoke_without_the_switch_leaves_the_close_and_its_premise_as_they_were(bool reopenOption)
    {
        // The option is read by the library's own reviews only; a host's review carries its own switch.
        using var host = ReopenHost(reopenOption); using var scope = host.CreateScope();
        var (services, closed, closing, premise, _) = await PresumedClose(scope);
        var fact = await NodeOf("Fact", closed.FactId);
        var stored = await NodeOf("ClosurePremise", premise.Id!);

        var reviewed = await Revoke(services, premise.ClosingDecisionId!, reopen: false);

        reviewed.CurrentDecision.Status.Should().Be(IdentityDecisionKind.New, "the revoke itself is committed");
        (await NodeOf("Fact", closed.FactId)).Should().Equal(fact);
        (await NodeOf("ClosurePremise", premise.Id!)).Should().Equal(stored);
        (await SupersededBy(closed.FactId, closing.FactId)).Should().Be(1);
    }

    [Fact]
    public async Task A_retried_reopening_review_changes_nothing_more_and_the_switch_is_part_of_the_request()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope();
        var (services, closed, _, premise, beforeClose) = await PresumedClose(scope);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var current = (await decisions.GetAsync(premise.ClosingDecisionId!, "pablito"))!;
        var request = new IdentityReviewRequest
        {
            DecisionId = current.DecisionId, OperationId = "revoke-link", ExpectedVersion = current.Version, Action = IdentityReviewAction.Revoke,
            Actor = Reviewer, Reason = "two people named Tomás Ruiz", ReopenRelyingCloses = true,
        };
        var first = await decisions.ReviewAsync(request, "pablito");
        var fact = await NodeOf("Fact", closed.FactId);
        var stored = await NodeOf("ClosurePremise", premise.Id!);
        stored["state"].Should().Be("reopened");
        fact.Should().Equal(beforeClose);

        var retry = await decisions.ReviewAsync(request with { }, "pablito");

        retry.AlreadyApplied.Should().BeTrue();
        retry.AppliedRevision.Version.Should().Be(first.AppliedRevision.Version);
        (await NodeOf("Fact", closed.FactId)).Should().Equal(fact);
        (await NodeOf("ClosurePremise", premise.Id!)).Should().Equal(stored, "a retry reopens nothing again and records no second time");
        var changed = () => decisions.ReviewAsync(request with { ReopenRelyingCloses = false }, "pablito");
        await changed.Should().ThrowAsync<InvalidOperationException>().WithMessage("*different review request*");
    }

    // ── what does not reopen ──

    [Fact]
    public async Task A_review_that_gives_the_link_back_the_target_the_close_relied_on_reopens_nothing()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope();
        var (services, closed, _, premise, _) = await PresumedClose(scope);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var linked = (await decisions.GetAsync(premise.ClosingDecisionId!, "pablito"))!;
        var target = linked.ConfirmedEntityId!;
        var revoked = await Revoke(services, linked.DecisionId, reopen: false);
        var fact = await NodeOf("Fact", closed.FactId);
        var stored = await NodeOf("ClosurePremise", premise.Id!);

        var confirmed = await decisions.ReviewAsync(new()
        {
            DecisionId = linked.DecisionId, OperationId = "confirm-again", ExpectedVersion = revoked.CurrentDecision.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = target, Actor = Reviewer, Reason = "the same Tomás Ruiz after all",
            ReopenRelyingCloses = true,
        }, "pablito");

        confirmed.AlreadyApplied.Should().BeFalse();
        confirmed.CurrentDecision.ConfirmedEntityId.Should().Be(target);
        (await NodeOf("ClosurePremise", premise.Id!)).Should().Equal(stored, "the close relied on this target at revision 1, and the link has it again");
        (await NodeOf("Fact", closed.FactId)).Should().Equal(fact);
        (await SupersededBy(closed.FactId)).Should().Be(1);
    }

    [Fact]
    public async Task A_hard_close_stays_when_a_link_it_relied_on_is_revoked()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (_, second, third) = await ThreeMentionsOfOnePerson(services);
        (await Close(services, second.FactId, third.FactId, ClosingSource.WriterNamed)).Should().BeTrue();
        var premise = (await PremisesOf(services, second.FactId)).Should().ContainSingle().Subject;
        premise.Kind.Should().Be("hard");
        var fact = await NodeOf("Fact", second.FactId);
        var stored = await NodeOf("ClosurePremise", premise.Id!);

        var reviewed = await Revoke(services, premise.ClosedDecisionId!, reopen: true);

        reviewed.AlreadyApplied.Should().BeFalse();
        (await NodeOf("ClosurePremise", premise.Id!)).Should().Equal(stored, "a hard close never reopens");
        (await NodeOf("Fact", second.FactId)).Should().Equal(fact);
        (await SupersededBy(second.FactId, third.FactId)).Should().Be(1);
    }

    // ── a reopen that leaves the fact closed ──

    [Fact]
    public async Task When_the_value_was_said_again_after_the_close_the_old_fact_stays_closed_and_the_premise_says_restated()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope();
        var (services, closed, closing, premise, _) = await PresumedClose(scope);
        await StoreContractTurns(("cp-4", FullOne));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "cp-4", content: FullOne);
        var facts = services.GetRequiredService<IFactRepository>();
        var copies = (await facts.GetBySubjectAsync("Tomás Ruiz", Scope)).Where(f => f.Object == "Lyon").ToList();
        copies.Should().HaveCount(2, "precondition: the value was said again as a new fact");
        copies.Single(f => f.FactId != closed.FactId).InvalidatedAtUtc.Should().BeNull("precondition: the value is live again");
        var fact = await NodeOf("Fact", closed.FactId);

        await Revoke(services, premise.ClosingDecisionId!, reopen: true);

        (await NodeOf("Fact", closed.FactId)).Should().Equal(fact, "the value is already live: the old fact stays closed");
        (await Count("(f:Fact {object:'Lyon'}) WHERE f.invalidated_at IS NULL")).Should().Be(1, "the value is never duplicated");
        (await SupersededBy(closed.FactId)).Should().Be(0, "the close itself is undone");
        (await facts.GetByIdAsync(closing.FactId))!.InvalidatedAtUtc.Should().BeNull();
        var reopened = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        reopened.State.Should().Be("reopened"); reopened.ReopenedNote.Should().Be("restated");
        reopened.ReopenedBy.Should().Be(Reviewer); reopened.ReopenedOperationId.Should().Be("revoke-link");
    }

    [Fact]
    public async Task When_another_close_still_stands_on_the_fact_it_stays_closed_and_the_premise_says_closed_again()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (first, second, third) = await ThreeMentionsOfOnePerson(services);
        (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeTrue();
        (await Close(services, first.FactId, third.FactId, ClosingSource.SimilarityJudge)).Should().BeTrue();
        var premises = await PremisesOf(services, first.FactId);
        premises.Should().HaveCount(2);
        var moved = premises.Single(p => p.ClosingFactId == second.FactId);
        var later = premises.Single(p => p.ClosingFactId == third.FactId);
        later.PriorInvalidatedAt.Should().NotBeNull("precondition: the second close found the fact closed");
        var fact = await NodeOf("Fact", first.FactId);
        var laterNode = await NodeOf("ClosurePremise", later.Id!);

        await Revoke(services, moved.ClosingDecisionId!, reopen: true);

        (await NodeOf("Fact", first.FactId)).Should().Equal(fact, "another close still stands on it");
        (await SupersededBy(first.FactId, second.FactId)).Should().Be(0, "the moved close is undone");
        (await SupersededBy(first.FactId, third.FactId)).Should().Be(1);
        var reopened = (await PremisesOf(services, first.FactId)).Single(p => p.Id == moved.Id);
        reopened.State.Should().Be("reopened"); reopened.ReopenedNote.Should().Be("closed_again");
        (await NodeOf("ClosurePremise", later.Id!)).Should().Equal(laterNode, "the close that still stands is untouched");
    }

    // ── another owner ──

    private async Task<(string PremiseId, string ClosedId)> CopyPremise(string owner) => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var row = await (await runner.RunAsync(
            "MATCH (f:Fact)-[:CLOSED_ON]->(p:ClosurePremise {owner_id:$owner}) RETURN p.id AS premise, f.id AS fact", new { owner })).SingleAsync();
        return (ValueExtensions.As<string>(row["premise"]), ValueExtensions.As<string>(row["fact"]));
    });

    [Fact]
    public async Task Another_owner_s_premise_is_untouched_by_a_reopening_review()
    {
        using var host = ReopenHost(); using var scope = host.CreateScope();
        var (services, closed, _, premise, _) = await PresumedClose(scope);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
        var imported = await owners.ImportAsync(file, "copy-owner");
        var (copyPremise, copyClosed) = await CopyPremise("copy-owner");
        var copyNode = await NodeOf("ClosurePremise", copyPremise);
        copyNode["state"].Should().Be("standing"); copyNode["kind"].Should().Be("reopenable");
        var copyFact = await NodeOf("Fact", copyClosed);
        copyFact["invalidated_at"].Should().NotBe("null", "precondition: the copy's fact is closed");

        await Revoke(services, premise.ClosingDecisionId!, reopen: true);

        (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Which.State.Should().Be("reopened");
        (await NodeOf("ClosurePremise", copyPremise)).Should().Equal(copyNode, "a review reopens only its owner's closes");
        (await NodeOf("Fact", copyClosed)).Should().Equal(copyFact);
        (await SupersededBy(copyClosed)).Should().Be(1);

        // The copy's own review reopens the copy's close, and nothing of the first owner's.
        var mine = await NodeOf("ClosurePremise", premise.Id!);
        await Revoke(services, imported.Ids[premise.ClosingDecisionId!], reopen: true, operation: "revoke-copy", owner: "copy-owner");
        (await NodeOf("ClosurePremise", copyPremise))["state"].Should().Be("reopened");
        (await SupersededBy(copyClosed)).Should().Be(0);
        (await NodeOf("ClosurePremise", premise.Id!)).Should().Equal(mine);
    }
}
