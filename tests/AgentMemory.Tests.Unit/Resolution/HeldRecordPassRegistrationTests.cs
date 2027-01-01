using AgentMemory.Abstractions.Options;
using AgentMemory.Core;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The held-record pass is opt-in (<see cref="HeldRecordPassOptions.Enabled"/>): off, it is not registered, so nothing
/// resolves it and no repository or adjudicator is touched; on, it needs active identity. Its reader may be another model
/// (a keyed adjudicator), and its decider is chosen by option.
/// </summary>
public sealed class HeldRecordPassRegistrationTests
{
    private static ServiceProvider Build(Action<IdentityResolutionOptions>? options = null, bool identity = true,
        Action<IServiceCollection>? more = null, IIdentityDecisionRepository? repository = null, IIdentityAdjudicator? adjudicator = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(_ => { });
        services.Configure<IdentityResolutionOptions>(o => { o.Enabled = identity; options?.Invoke(o); });
        services.AddSingleton(Substitute.For<IMemoryWriter>());
        services.AddSingleton(repository ?? Substitute.For<IIdentityDecisionRepository>());
        services.AddSingleton(Substitute.For<IIdentityCandidateProvider>());
        services.AddSingleton(Substitute.For<IEntityRepository>());
        services.AddSingleton(Substitute.For<IFactRepository>());
        if (adjudicator is not null) services.AddSingleton(adjudicator);
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Off_by_default_nothing_resolves_the_pass_and_nothing_is_touched()
    {
        var repository = Substitute.For<IIdentityDecisionRepository>();
        var adjudicator = Substitute.For<IIdentityAdjudicator>();
        using var provider = Build(repository: repository, adjudicator: adjudicator);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<IHeldRecordPass>().Should().BeNull();
        scope.ServiceProvider.GetService<IHeldRecordDecider>().Should().BeNull();
        provider.GetRequiredService<IdentityActivation>().Active.Should().BeTrue();
        repository.ReceivedCalls().Where(call => call.GetMethodInfo().Name is not ("get_IsEnabled" or "get_SupportsAtomicIngestion"
            or "get_HasActiveWriteTransaction" or "get_SupportsUnresolvedMentions")).Should().BeEmpty();
        adjudicator.ReceivedCalls().Should().BeEmpty();
        new IdentityResolutionOptions().HeldRecordPass.Enabled.Should().BeFalse();
    }

    [Fact]
    public void The_default_options_are_the_measured_ones()
    {
        var options = new HeldRecordPassOptions();

        options.Enabled.Should().BeFalse();
        options.SurePicksOnly.Should().BeTrue();
        options.MinCandidates.Should().Be(1);
        options.MaxRecordsPerSession.Should().Be(40);
        options.ReasoningEffort.Should().BeNull();
        options.AdjudicationTimeout.Should().BeNull("null reuses the identity default");
    }

    [Fact]
    public void Enabled_with_identity_active_the_pass_resolves_with_the_reader_decider()
    {
        using var provider = Build(o => o.HeldRecordPass.Enabled = true, adjudicator: Substitute.For<IIdentityAdjudicator>());
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<IHeldRecordPass>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<IHeldRecordDecider>().Should().BeOfType<ReaderHeldRecordDecider>();
    }

    [Fact]
    public void Enabled_but_identity_off_the_pass_is_not_resolvable()
    {
        using var provider = Build(o => o.HeldRecordPass.Enabled = true, identity: false, adjudicator: Substitute.For<IIdentityAdjudicator>());
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<IHeldRecordPass>().Should().BeNull();
    }

    [Fact]
    public void The_reader_decider_needs_an_adjudicator_so_without_one_the_pass_is_not_resolvable()
    {
        using var provider = Build(o => o.HeldRecordPass.Enabled = true);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<IHeldRecordPass>().Should().BeNull();
    }

    [Fact]
    public async Task A_keyed_adjudicator_is_the_pass_reader_and_the_default_is_the_fallback()
    {
        var general = Substitute.For<IIdentityAdjudicator>();
        var keyed = Substitute.For<IIdentityAdjudicator>();
        general.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns("{}");
        keyed.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns("{}");
        var record = new AgentMemory.Abstractions.Domain.UnresolvedMention
        { Id = "r", OwnerId = "o", Said = "Ana", SaidCanonical = "ana", Origin = "scan" };
        var asked = new HeldRecordCase(record, 2, 1, "2026-01-01",
            [new HeldRecordCandidate("a", "Ana", "PERSON", 1, 1, 1, true)],
            [new HeldRecordMessage(1, "m1", 1, "2026-01-01", "x"), new HeldRecordMessage(2, "m2", 1, "2026-01-01", "Ana")], 1);

        using (var provider = Build(o => o.HeldRecordPass.Enabled = true, adjudicator: general,
                   more: services => services.AddKeyedSingleton<IIdentityAdjudicator>("held-record-pass", keyed)))
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IHeldRecordDecider>().DecideAsync(asked, CancellationToken.None);
        }
        await keyed.ReceivedWithAnyArgs(1).GetDecisionAsync(default!, default);
        await general.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);

        general.ClearReceivedCalls();
        using (var provider = Build(o => o.HeldRecordPass.Enabled = true, adjudicator: general))
        {
            using var scope = provider.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IHeldRecordDecider>().DecideAsync(asked, CancellationToken.None);
        }
        await general.ReceivedWithAnyArgs(1).GetDecisionAsync(default!, default);
    }

    [Fact]
    public async Task The_resolved_pass_asks_the_decider_registered_last()
    {
        var repository = Substitute.For<IIdentityDecisionRepository>();
        repository.SupportsHeldRecordPass.Returns(true);
        repository.ListSessionUnresolvedMentionsAsync("o", "s", Arg.Any<CancellationToken>()).Returns(
            [new AgentMemory.Abstractions.Domain.UnresolvedMention { Id = "r", OwnerId = "o", Said = "Ana", SaidCanonical = "ana", Origin = "scan",
                SourceMessageIds = ["m2"], CandidateIds = ["a"], CreatedAtUtc = DateTimeOffset.UnixEpoch }]);
        repository.ListOwnerMessagesAsync("o", Arg.Any<CancellationToken>()).Returns(
        [
            new AgentMemory.Abstractions.Domain.OwnerMessageText("m1", "s", "Ana is here", DateTimeOffset.UnixEpoch),
            new AgentMemory.Abstractions.Domain.OwnerMessageText("m2", "s", "Ana called", DateTimeOffset.UnixEpoch.AddMinutes(2)),
        ]);
        repository.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), "o", Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["m1"] });
        var entities = Substitute.For<IEntityRepository>();
        entities.GetByIdAsync("a", Arg.Any<CancellationToken>()).Returns(new AgentMemory.Abstractions.Domain.Entity
        { EntityId = "a", Name = "Ana", Type = "PERSON", OwnerId = "o", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var custom = Substitute.For<IHeldRecordDecider>();
        custom.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>())
            .Returns(new HeldRecordDecision(null, HeldRecordOutcomes.None, null, "custom"));
        using var provider = Build(o => o.HeldRecordPass.Enabled = true, repository: repository, adjudicator: Substitute.For<IIdentityAdjudicator>(),
            more: services => { services.AddSingleton(entities); services.AddSingleton(custom); });
        using var scope = provider.CreateScope();

        var report = await scope.ServiceProvider.GetRequiredService<IHeldRecordPass>().RunAsync("o", "s");

        await custom.ReceivedWithAnyArgs(1).DecideAsync(default!, default);
        report.Asked.Should().Be(1);
        report.None.Should().Be(1);
    }

    // F04 REOPEN: the registered pass reads ExtractionOptions.ReopenClosesOnReview from the host's MemoryOptions.Extraction.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_resolved_pass_s_confirming_review_carries_ReopenClosesOnReview_set_the_way_a_host_sets_it(bool reopen)
    {
        var repository = Substitute.For<IIdentityDecisionRepository>();
        repository.SupportsHeldRecordPass.Returns(true);
        repository.ListSessionUnresolvedMentionsAsync("o", "s", Arg.Any<CancellationToken>()).Returns(
            [new AgentMemory.Abstractions.Domain.UnresolvedMention { Id = "r", OwnerId = "o", Said = "Ana", SaidCanonical = "ana", Origin = "scan",
                SourceMessageIds = ["m2"], CandidateIds = ["a"], CreatedAtUtc = DateTimeOffset.UnixEpoch }]);
        repository.ListOwnerMessagesAsync("o", Arg.Any<CancellationToken>()).Returns(
        [
            new AgentMemory.Abstractions.Domain.OwnerMessageText("m1", "s", "Ana is here", DateTimeOffset.UnixEpoch),
            new AgentMemory.Abstractions.Domain.OwnerMessageText("m2", "s", "Ana called", DateTimeOffset.UnixEpoch.AddMinutes(2)),
        ]);
        repository.GetEntityEvidenceMessageIdsAsync(Arg.Any<IReadOnlyCollection<string>>(), "o", Arg.Any<CancellationToken>()).Returns(
            new Dictionary<string, IReadOnlyList<string>> { ["a"] = ["m1"] });
        repository.SaveAsync(Arg.Any<AgentMemory.Abstractions.Domain.IdentityDecisionWrite>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<AgentMemory.Abstractions.Domain.IdentityDecisionWrite>(0).Decision with { Version = 1 });
        var reviews = new List<AgentMemory.Abstractions.Domain.IdentityReviewRequest>();
        repository.ReviewAsync(Arg.Any<AgentMemory.Abstractions.Domain.IdentityReviewRequest>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                reviews.Add(call.ArgAt<AgentMemory.Abstractions.Domain.IdentityReviewRequest>(0));
                var decision = new AgentMemory.Abstractions.Domain.IdentityDecision
                {
                    DecisionId = "d", ObservationKey = "k", Status = AgentMemory.Abstractions.Domain.IdentityDecisionKind.Confirmed, ConfirmedEntityId = "a",
                    Policy = new(), Version = 2,
                    Observation = new() { EntityId = "obs", OwnerId = "o", Name = "Ana", Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
                    Context = new(), CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
                };
                return new AgentMemory.Abstractions.Domain.IdentityReviewResult { CurrentDecision = decision, AppliedRevision = decision, AlreadyApplied = false };
            });
        var entities = Substitute.For<IEntityRepository>();
        entities.GetByIdAsync("a", Arg.Any<CancellationToken>()).Returns(new AgentMemory.Abstractions.Domain.Entity
        { EntityId = "a", Name = "Ana", Type = "PERSON", OwnerId = "o", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var custom = Substitute.For<IHeldRecordDecider>();
        custom.DecideAsync(Arg.Any<HeldRecordCase>(), Arg.Any<CancellationToken>())
            .Returns(new HeldRecordDecision("a", HeldRecordOutcomes.Pick, 1.0, "the only Ana"));
        using var provider = Build(o => o.HeldRecordPass.Enabled = true, repository: repository, adjudicator: Substitute.For<IIdentityAdjudicator>(),
            more: services =>
            {
                services.AddSingleton(entities); services.AddSingleton(custom);
                services.Configure<MemoryOptions>(o => { o.Extraction.ClosurePremises = true; o.Extraction.ReopenClosesOnReview = reopen; });
            });
        using var scope = provider.CreateScope();

        var report = await scope.ServiceProvider.GetRequiredService<IHeldRecordPass>().RunAsync("o", "s");

        report.Linked.Should().Be(1);
        reviews.Should().ContainSingle().Which.ReopenRelyingCloses.Should().Be(reopen);
    }

    [Fact]
    public void The_options_are_captured_with_the_identity_switches()
    {
        var captured = IdentityConfiguration.Capture(new IdentityResolutionOptions
        {
            Enabled = true,
            HeldRecordPass = new()
            {
                Enabled = true, SurePicksOnly = false, MinCandidates = 2, MaxRecordsPerSession = 7, ReasoningEffort = "low",
                AdjudicationTimeout = TimeSpan.FromSeconds(90), ReaderModelId = "m",
            },
        });

        captured.HeldRecordPass.Should().BeEquivalentTo(new HeldRecordPassOptions
        {
            Enabled = true, SurePicksOnly = false, MinCandidates = 2, MaxRecordsPerSession = 7, ReasoningEffort = "low",
            AdjudicationTimeout = TimeSpan.FromSeconds(90), ReaderModelId = "m",
        });
        captured.HeldRecordPassTimeout.Should().Be(TimeSpan.FromSeconds(90));
        IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true }).HeldRecordPassTimeout
            .Should().Be(new IdentityResolutionOptions().AdjudicationTimeout, "the identity default is reused");
    }

    [Theory]
    [InlineData(0, 40, null)]
    [InlineData(6, 40, null)]
    [InlineData(1, 0, null)]
    [InlineData(1, 257, null)]
    [InlineData(1, 40, "extreme")]
    public void Bad_values_are_refused_when_identity_is_captured(int minimum, int maximum, string? effort)
    {
        var options = new IdentityResolutionOptions
        { Enabled = true, HeldRecordPass = new() { Enabled = true, MinCandidates = minimum, MaxRecordsPerSession = maximum, ReasoningEffort = effort } };

        FluentActions.Invoking(() => IdentityConfiguration.Capture(options)).Should().Throw<OptionsValidationException>();
    }
}
