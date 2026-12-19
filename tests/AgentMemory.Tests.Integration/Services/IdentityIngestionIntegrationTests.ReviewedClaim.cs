using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("Dina Chase", ", a local musician,", true)]
    [InlineData("Ian Teller", " (the former pilot)", true)]
    [InlineData("Alexa Brooks", " — an artist from town —", true)]
    [InlineData("Ian Teller", ", the other pilot,", false)]
    [InlineData("Dina Chase", ", a local musician, never", false)]
    [InlineData("Ian Teller", " believes that Bob Jones", false)]
    [InlineData("Alexa Brooks", " watches as Lou Stone", false)]
    [InlineData("Dina Chase", ", an artist, says the teacher", false)]
    [InlineData("Alexa Brooks", ", a musician, allegedly", false)]
    [InlineData("Ian Teller", ", the former pilot, denies that he", false)]
    [InlineData("Dina Chase", ", a musician, or her sister", false)]
    public Task Reviewed_claim_checks_the_main_action_separately(string actor, string description, bool supported) =>
        CheckConfirmedActivityAsync(actor, description, supported, withContext: false);

    [Theory]
    [InlineData(", a local musician,", true)]
    [InlineData(", a local musician, never", false)]
    [InlineData(" watches as Lou Stone", false)]
    public Task Read_only_history_cannot_prove_or_suppress_a_reviewed_activity(string description, bool supported) =>
        CheckConfirmedActivityAsync("Dina Chase", description, supported, withContext: true);

    [Fact]
    public Task Editing_unrelated_read_only_history_leaves_the_reviewed_target_intact() =>
        CheckConfirmedActivityAsync("Dina Chase", ", a local musician,", true, withContext: true, editHistory: true);

    [Theory]
    [InlineData("Fiona Lane", "", true, false)]
    [InlineData("James Holt", ", a local musician,", true, true)]
    [InlineData("Fiona Lane", " never", false, false)]
    [InlineData("James Holt", " watches as Lou Stone", false, true)]
    [InlineData("Fiona Lane", ", a musician, allegedly", false, true)]
    public Task Directory_identity_needs_independent_action_support(string actor, string description,
        bool supported, bool withContext) =>
        CheckConfirmedActivityAsync(actor, description, supported, withContext, directory: true);

    [Theory]
    [InlineData(true, "", true, false)]
    [InlineData(false, "", true, false)]
    [InlineData(true, "", true, true)]
    [InlineData(false, "", true, true)]
    [InlineData(true, " never", false, false)]
    [InlineData(false, " never", false, false)]
    [InlineData(true, " reportedly", false, true)]
    [InlineData(false, " reportedly", false, true)]
    public Task A_separate_family_declaration_can_connect_an_independently_verified_action(
        bool directory, string description, bool supported, bool priorContext) =>
        CheckConfirmedActivityAsync("Nina Keene", description, supported, priorContext,
            directory: directory, standalone: true);

    [Theory]
    [InlineData("removed")]
    [InlineData("refused")]
    public Task A_corrected_activity_reached_by_family_role_needs_the_original_supersession(string correction) =>
        CheckConfirmedActivityAsync("Nina Keene", "", true, withContext: false, directory: true,
            standalone: true, correction: correction);

    private async Task CheckConfirmedActivityAsync(string actor, string description, bool supported, bool withContext,
        bool editHistory = false, bool directory = false, bool standalone = false, string? correction = null)
    {
        const string anchor = "Joan Heath", role = "cousin";
        string first = standalone ? $"{actor} is {anchor}'s {role}." : $"{anchor}'s {role} {actor} draws portraits.";
        string later = $"{actor}{description} repairs radios.";
        string revised = $"Correction, {actor} repairs lamps.";
        await SaveInitialMessages(first, later);
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        int writers = 0;
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                if (++writers == 1 && standalone)
                    return Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first)]);
                if (writers == 3 && correction is not null)
                {
                    var target = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{actor} | repairs | radios"));
                    return Reply([ObserveName(actor), new { op = "correct", kind = "fact", id = target.Groups[1].Value,
                        text = $"{actor} | repairs | lamps", quote = revised }]);
                }
                return writers == 1
                    ? Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first),
                        ObserveFact($"{actor} | draws | portraits", first)])
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | radios", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        var authority = Substitute.For<IIdentityContextProvider>();
        if (directory)
            authority.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
                Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(c =>
                c.Arg<ExtractedEntity>().Name != actor ? null : new IdentityHostEvidence
                {
                    Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:42",
                        Values = new Dictionary<string, string> { ["employee"] = "42" } }],
                    Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
                });
        await using var host = Host(conversationalPolicies: true, writerClient: client,
            fullNameMentions: true, vectors: vectors, hostContext: directory ? authority : null,
            configure: services =>
            {
                if (correction is not null)
                {
#pragma warning disable AMGATE001
                    var update = Substitute.For<IMemoryUpdateJudge>();
                    update.IsEnabled.Returns(true);
                    update.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
                        Task.FromResult<IReadOnlyDictionary<string, double>>(call.Arg<MemoryUpdateRequest>().Pairs
                            .ToDictionary(p => p.Key, _ => correction == "refused" ? 0d : 1d)));
                    services.AddSingleton(update);
#pragma warning restore AMGATE001
                    services.Configure<MemoryOptions>(o =>
                    {
                        o.Extraction.RequireSameSubjectForWriterReplacements = true;
                        o.Extraction.RequireExplicitSubjectCorrections = true;
                        o.Extraction.QualifyWriterReplacementsByRole = true;
                        o.Extraction.BitemporalChanges = true;
                    });
                }
                if (standalone) services.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = true;
                });
                if (directory) services.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                    o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
            });
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var returnTurn = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var earlier = InitialTurn(first);
        if (withContext && (!supported || editHistory))
        {
            // Even the exact requested action in read-only history cannot
            // repair a denial or a different actor in the target statement.
            earlier = InitialTurn(editHistory ? "The fair opens tomorrow." : $"{actor} repairs radios.") with
            {
                MessageId = "source", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-3)
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'source'}) SET m.content=$text
                """, new { text = earlier.Content }));
        }
        var next = withContext
            ? await stage.ExtractWithContextAsync(new ExtractionWindow { Targets = [returnTurn], Context = [earlier] },
                ExtractionTypes.All, Scope)
            : await stage.ExtractAsync([returnTurn], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        await save.PersistAsync(next, Scope.OwnerId);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var savedActor = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        savedActor.Status.Should().Be(directory ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        savedActor.Context.SourceMessageIds.Should().Equal("turn-2");
        savedActor.Context.Sources.Should().HaveCount(withContext ? 2 : 1);
        if (withContext) savedActor.Context.Sources.Should().ContainSingle(s =>
            s.SourceId == earlier.MessageId && s.Text == earlier.Content);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        await using var reader = host.CreateAsyncScope();
        var memory = reader.ServiceProvider.GetRequiredService<IMemoryService>();
        long version = savedActor.Version;
        if (directory)
        {
            savedActor.ConfirmedEntityId.Should().Be(personId);
            savedActor.Context.VerifiedKeys.Should().ContainSingle().Which.Values["employee"].Should().Be("42");
            savedActor.LatestReview.Should().BeNull();
        }
        else
        {
            var confirmed = await decisions.ReviewAsync(new()
            {
                DecisionId = savedActor.DecisionId, OperationId = "review-actor", ExpectedVersion = savedActor.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = personId, Actor = "fixture:owner",
                Reason = "The owner identified the actor."
            }, Scope.OwnerId);
            version = confirmed.CurrentDecision.Version;
        }
        (await store.GetPersonDetailsAsync([personId], [], 8, Scope)).Should().Contain(f => f.FactId == current.FactId);
        if (correction is not null)
        {
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) SET c.session_id='scenario'"));
            var message = await memory.AddMessageWithIdAsync("scenario", "conversation", "user", revised, "revision");
            await save.PersistAsync(await stage.ExtractAsync([message], ExtractionTypes.All, Scope), Scope.OwnerId);
            bool accepted = correction != "refused";
            var revisedClaim = await store.FindByTripleAsync(actor, "repairs", "lamps", Scope);
            revisedClaim.Should().NotBeNull();
            ((await store.GetByIdAsync(current.FactId))!.InvalidatedReason == "correction").Should().Be(accepted);
            return;
        }
        await decisions.ReviewAsync(new()
        {
            DecisionId = savedActor.DecisionId, OperationId = "revoke", ExpectedVersion = version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The owner withdrew the match."
        }, Scope.OwnerId);
    }
}
