using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// F05 (B7, AUTHORITY), design 53 section 6.1: a review may change a decision only at its current rank or higher. The ranks are
/// stored with proof records (host key 6, user 5, reviewer 4, proved rule 3, model 2, presumed rule 1). Scripted, no model call.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string ModelActor = "system:held-record-pass";

    private ServiceProvider AuthorityHost(bool refuse = false) =>
        Host(configure: services =>
        {
            services.Configure<IdentityResolutionOptions>(options => { options.Proof.Enabled = true; options.Proof.RefuseLowerRank = refuse; });
            services.AddIdentityContractCheck();
        });

    /// <summary>A pending decision, confirmed by the model, then revoked by the user (the owner as actor).</summary>
    private async Task<(IIdentityDecisionRepository Decisions, IdentityReviewResult UserRevoke)> ModelThenUser(IServiceProvider services)
    {
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var pending = (await decisions.ListPendingAsync("pablito", 10)).Should().ContainSingle().Subject;
        var modelLink = await Review(decisions, pending, "model-confirm", IdentityReviewAction.Confirm, ModelActor, "existing");
        modelLink.CurrentDecision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        var userRevoke = await Review(decisions, modelLink.CurrentDecision, "user-revoke", IdentityReviewAction.Revoke, "pablito");
        userRevoke.CurrentDecision.Status.Should().NotBe(IdentityDecisionKind.Confirmed, "the user said it is not this one");
        return (decisions, userRevoke);
    }

    private static Task<IdentityReviewResult> Review(IIdentityDecisionRepository decisions, IdentityDecision current, string operation,
        IdentityReviewAction action, string actor, string? target = null) =>
        decisions.ReviewAsync(new()
        {
            DecisionId = current.DecisionId, OperationId = operation, ExpectedVersion = current.Version, Action = action,
            CandidateEntityId = target, Actor = actor, Reason = operation,
        }, "pablito");

    [Fact]
    public async Task Authority_a_model_does_not_confirm_again_what_the_user_revoked()
    {
        using var host = AuthorityHost(refuse: true); using var scope = host.CreateScope();
        var (decisions, userRevoke) = await ModelThenUser(scope.ServiceProvider);

        var modelAgain = await Review(decisions, userRevoke.CurrentDecision, "model-confirm-again", IdentityReviewAction.Confirm, ModelActor, "existing");

        modelAgain.RefusedCode.Should().Be("authority_rank");
        modelAgain.CurrentDecision.Status.Should().NotBe(IdentityDecisionKind.Confirmed,
            "a model (rank 2) may not undo the user's answer (rank 5); design 53, section 6.1");
        modelAgain.CurrentDecision.Version.Should().Be(userRevoke.CurrentDecision.Version, "a refused review writes no revision");
        modelAgain.AlreadyApplied.Should().BeFalse();
        var retried = await Review(decisions, userRevoke.CurrentDecision, "model-confirm-again", IdentityReviewAction.Confirm, ModelActor, "existing");
        retried.RefusedCode.Should().Be("authority_rank", "nothing was stored under the operation, so a retry is refused the same way");
        (await decisions.GetAsync(userRevoke.CurrentDecision.DecisionId, "pablito"))!.Version.Should().Be(userRevoke.CurrentDecision.Version);
    }

    [Fact]
    public async Task Authority_with_the_switch_off_the_model_s_confirm_is_applied_as_before()
    {
        using var host = AuthorityHost(refuse: false); using var scope = host.CreateScope();
        var (decisions, userRevoke) = await ModelThenUser(scope.ServiceProvider);

        var modelAgain = await Review(decisions, userRevoke.CurrentDecision, "model-confirm-again", IdentityReviewAction.Confirm, ModelActor, "existing");

        modelAgain.RefusedCode.Should().BeNull();
        modelAgain.CurrentDecision.Status.Should().Be(IdentityDecisionKind.Confirmed, "off, the review checks only the version, as before");
    }

    [Fact]
    public async Task Authority_the_user_may_overrule_the_model_and_confirm_again_at_equal_rank()
    {
        using var host = AuthorityHost(refuse: true); using var scope = host.CreateScope();
        var (decisions, userRevoke) = await ModelThenUser(scope.ServiceProvider);

        var userConfirm = await Review(decisions, userRevoke.CurrentDecision, "user-confirm", IdentityReviewAction.Confirm, "pablito", "existing");

        userConfirm.RefusedCode.Should().BeNull("the user's own later answer is equal rank, and the newer one wins");
        userConfirm.CurrentDecision.Status.Should().Be(IdentityDecisionKind.Confirmed);
    }

    [Fact]
    public async Task Authority_with_the_switch_on_the_contract_check_counts_no_lower_rank_after_a_higher_one()
    {
        using var host = AuthorityHost(refuse: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (decisions, userRevoke) = await ModelThenUser(services);
        await Review(decisions, userRevoke.CurrentDecision, "model-confirm-again", IdentityReviewAction.Confirm, ModelActor, "existing");

        var i4 = (await services.GetRequiredService<IIdentityContractCheck>().RunAsync("pablito"))["I4"];
        i4.Countability.Should().Be(IdentityInvariantCountability.Partial);
        i4.Violations.Should().Be(0, "the model's confirm was refused, so no rank-2 revision follows the user's rank-5 one");
    }

    [Fact]
    public async Task Authority_the_contract_check_counts_a_lower_rank_that_replaced_a_higher_one()
    {
        // Today's behaviour, counted: the model's second confirm is applied, so one revision of rank 2 follows one of rank 5.
        using var host = AuthorityHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var check = services.GetRequiredService<IIdentityContractCheck>();
        var pending = (await decisions.ListPendingAsync("pablito", 10)).Should().ContainSingle().Subject;
        (await check.RunAsync("pablito"))["I4"].Violations.GetValueOrDefault().Should().Be(0, "nothing has been reviewed yet");

        var modelLink = await Review(decisions, pending, "model-confirm", IdentityReviewAction.Confirm, ModelActor, "existing");
        var userRevoke = await Review(decisions, modelLink.CurrentDecision, "user-revoke", IdentityReviewAction.Revoke, "pablito");
        await Review(decisions, userRevoke.CurrentDecision, "model-confirm-again", IdentityReviewAction.Confirm, ModelActor, "existing");

        var i4 = (await check.RunAsync("pablito"))["I4"];
        i4.Countability.Should().Be(IdentityInvariantCountability.Partial);
        i4.ReasonCode.Should().Be("decisions_only");
        i4.Violations.Should().Be(1, "the model's confirm (rank 2) replaced the user's revoke (rank 5)");
        i4.Counts["ranked_revisions"].Should().BeGreaterThanOrEqualTo(3);
    }
}
