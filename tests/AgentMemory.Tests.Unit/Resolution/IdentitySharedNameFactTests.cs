using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// IBP-5 (redesigned): a confirm-only mention, which a writer adds for a name its fact gives and stored people share, is put
/// to the adjudicator like any mention and kept only when that confirms one of them.
/// </summary>
public sealed class IdentitySharedNameFactTests : IDisposable
{
    private readonly IIdentityCandidateProvider _candidates = Substitute.For<IIdentityCandidateProvider>();
    private readonly IIdentityDecisionRepository _store = Substitute.For<IIdentityDecisionRepository>();
    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private ServiceProvider? _provider;
    private string _reply = Same;

    private const string Same = "{\"decision\":\"same\",\"candidateId\":\"family-dog\",\"evidence\":[{\"sourceId\":\"m\",\"quote\":\"Bruno is banned from the back yard\"}]}";
    private const string Uncertain = "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";
    private static readonly Message[] Turn = [new() { MessageId = "m", ConversationId = "c", SessionId = "s", Role = "user",
        Content = "Bruno is banned from the back yard for digging up the herb bed again.", TimestampUtc = DateTimeOffset.UnixEpoch }];

    public IdentitySharedNameFactTests()
    {
        _candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        _candidates.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>()).Returns(new IdentityCandidateSet
        {
            ExactIdentityLookupComplete = true,
            Candidates =
            [
                new() { Entity = new() { EntityId = "family-dog", Name = "Bruno", Type = "PERSON", OwnerId = "ines", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch } },
                new() { Entity = new() { EntityId = "neighbour-dog", Name = "Bruno", Type = "PERSON", OwnerId = "ines", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch } },
            ]
        });
        _candidates.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true });
        _store.IsEnabled.Returns(true); _store.SupportsAtomicIngestion.Returns(true);
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ => _reply);
    }

    public void Dispose() => _provider?.Dispose();

    private int Calls => _model.ReceivedCalls().Count(call => call.GetMethodInfo().Name == "GetDecisionAsync");

    private Task<ExtractionStageResult> Run(bool allow = true, bool confirmOnly = true)
    {
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var services = new ServiceCollection(); services.AddLogging(); services.AddAgentMemoryCore(_ => { });
        services.Configure<IdentityResolutionOptions>(options =>
        { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 2; options.Policies["PERSON"] = new() { AllowContextualConfirmation = allow }; });
        services.AddSingleton(_candidates); services.AddSingleton(_store); services.AddSingleton(embeddings); services.AddSingleton(_model);
        _provider = services.BuildServiceProvider();
        var scope = _provider.CreateScope();
        var stage = new ExtractionStage([], [], [], [], [], Substitute.For<IEntityResolver>(), Options.Create(new ExtractionOptions()),
            NullLogger<ExtractionStage>.Instance, identity: scope.ServiceProvider.GetRequiredService<IdentityIngestion>());
        return stage.ProcessUnifiedAsync(Turn, new()
        {
            Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1, ConfirmOnly = confirmOnly }],
            Facts = [new ExtractedFact { Subject = "Bruno", Predicate = "is banned from", Object = "the back yard", Confidence = 1 }],
        }, ExtractionTypes.All, MemoryScope.For("ines", false));
    }

    [Fact]
    public async Task A_confirm_only_mention_is_put_to_the_adjudicator_and_kept_when_it_confirms_one_namesake()
    {
        var result = await Run();
        Calls.Should().Be(1, "unlike an implied reference, a confirm-only mention is the adjudicator's to decide");
        var decision = result.IdentityPlans.Should().ContainSingle().Subject.Decision;
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("family-dog");
        decision.Diagnostics.Should().Contain("writer_shared_name_fact").And.Contain("contextual_confirmed");
        IdentityMatchKey.For(decision).Should().Be("same by adjudicator-shared-name");
    }

    [Fact]
    public async Task A_confirm_only_mention_the_adjudicator_does_not_confirm_leaves_no_decision()
    {
        _reply = Uncertain;
        var result = await Run();
        Calls.Should().Be(1);
        result.IdentityPlans.Should().BeEmpty("no second live Bruno, no proposal: the fact stays as it was");
    }

    [Fact]
    public async Task A_quoted_same_the_type_holds_for_review_is_not_kept_either()
    {
        var result = await Run(allow: false);
        result.IdentityPlans.Should().BeEmpty();
    }

    [Fact]
    public async Task An_ordinary_mention_of_the_shared_name_still_stays_open_for_review()
    {
        _reply = Uncertain;
        var result = await Run(confirmOnly: false);
        result.IdentityPlans.Should().ContainSingle().Which.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
    }
}
