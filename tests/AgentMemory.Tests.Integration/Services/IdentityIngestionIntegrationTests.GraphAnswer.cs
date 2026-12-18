using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// With <see cref="RecallOptions.AnswerFromGraphAnchor"/>, a person question is answered from the graph rather than from
/// its wording: the named person, the relationship a possessive asks through, and that person's claims that share a word
/// with the question. A wrong relationship, direction, verb or owner adds nothing.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("Which shop does Kira Holt run?", false, false)]
    [InlineData("Which shop does Kira Holt run?", true, true)]
    [InlineData("Which shop does Dev Marsh's aunt run?", false, false)]
    [InlineData("Which shop does Dev Marsh's aunt run?", true, true)]
    [InlineData("Which shop does Kira Holt own?", true, false)]
    [InlineData("Which shop does Dev Marsh run?", true, false)]
    [InlineData("Which shop does Dev Marsh's uncle run?", true, false)]
    [InlineData("Which shop does Kira Holt's aunt run?", true, false)]
    [InlineData("What does Kira Holt do these days?", true, true)]
    [InlineData("What does Kira Holt do these days?", false, false)]
    public async Task A_person_question_is_answered_from_the_graph_anchor(string question, bool enabled, bool expected)
    {
        const string nephew = "Dev Marsh", aunt = "Kira Holt";
        string first = $"{nephew} introduced me to his aunt {aunt}, who teaches the pottery class.";
        string later = $"{aunt} also runs the bakery on Mill Lane.";
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) SET c.session_id = 'scenario'"));
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        int calls = 0;
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                return ++calls == 1
                    ? Reply([ObserveName(nephew), ObserveName(aunt),
                        ObserveFact($"{nephew} | aunt | {aunt}", first), ObserveFact($"{aunt} | teaches | the pottery class", first)])
                    : Reply([ObserveName(aunt), ObserveFact($"{aunt} | runs | the bakery on Mill Lane", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(aunt, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } :
            call.Arg<string>().StartsWith(nephew, StringComparison.Ordinal) ? new float[] { 0, 0, 1, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.LinkPeopleByExactName = true;
                o.ApplyConversationalPolicies();
            }));
        await using (var write = host.CreateAsyncScope())
        {
            var stage = write.ServiceProvider.GetRequiredService<IExtractionStage>();
            var save = write.ServiceProvider.GetRequiredService<IPersistenceStage>();
            for (int n = 1; n <= 2; n++)
                await save.PersistAsync(await stage.ExtractAsync([InitialTurn(n == 1 ? first : later) with
                {
                    MessageId = $"turn-{n}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(n - 3)
                }], ExtractionTypes.All, Scope), Scope.OwnerId);
        }
        Fact activity;
        await using (var lookup = host.CreateAsyncScope())
            activity = (await lookup.ServiceProvider.GetRequiredService<IFactRepository>()
                .FindByTripleAsync(aunt, "runs", "the bakery on Mill Lane", Scope))!;

        async Task<IReadOnlyList<Fact>> Ask(string owner)
        {
            await using var read = host.CreateAsyncScope();
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = owner, SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    Scope = MemoryScope.For(owner, false), PersonDetails = true, PersonActionOnly = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, IncludeAdditivePersonActions = true,
                    OmitUnverifiedActivityPair = true, IncludeRelatedActivities = true, OmitWithdrawnStatements = true,
                    CompleteRankedPersonPair = true, VerifyReviewedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxFacts = 3, MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0,
                    MaxEntities = 0, MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false,
                    MinSimilarityScore = 0, AnswerFromGraphAnchor = enabled
                }
            });
            return result.Context.RelevantFacts.Items;
        }

        var facts = await Ask(Scope.OwnerId!);
        facts.Any(f => f.FactId == activity.FactId).Should().Be(expected,
            $"recalled [{string.Join("; ", facts.Select(f => $"{f.Subject} {f.Predicate} {f.Object}"))}]");
        facts.Should().OnlyContain(f => f.OwnerId == Scope.OwnerId);
        if (!expected) facts.Should().NotContain(f => f.Predicate == "runs");
        (await Ask("another-owner")).Should().BeEmpty();
    }
}
