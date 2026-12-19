using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData(false, "right")]
    [InlineData(true, "right")]
    [InlineData(false, "off")]
    [InlineData(false, "ambiguous")]
    [InlineData(true, "unrelated")]
    [InlineData(true, "denial")]
    [InlineData(false, "pronoun")]
    [InlineData(true, "missing")]
    [InlineData(false, "edited")]
    [InlineData(false, "wrong")]
    [InlineData(false, "offset")]
    [InlineData(true, "foreign")]
    [InlineData(true, "same-name")]
    [InlineData(false, "late-edit")]
    [InlineData(true, "late-other-name")]
    [InlineData(false, "late-order")]
    [InlineData(false, "late-offset")]
    [InlineData(true, "late-relation")]
    [InlineData(false, "late-previous")]
    [InlineData(true, "late-current")]
    [InlineData(false, "replay")]
    public async Task A_reminder_requires_the_same_full_name_and_two_verified_actions(bool alternate, string mode)
    {
        string anchor = alternate ? "Sylvia Rice" : "Jack Dale", actor = alternate ? "Clara Stone" : "Mike Webb";
        string role = alternate ? "sister" : "nephew";
        string first = $"{anchor}'s {role} {actor} draws portraits.";
        string lead = alternate ? $"Do you remember {actor}, the one who draws portraits?" :
            $"Remember {actor}, who draws portraits?";
        string later = mode switch
        {
            "ambiguous" => $"{lead} The other {actor} repairs radios.",
            "unrelated" => $"{lead} Carl West repairs radios.",
            "denial" => $"{lead} {actor} never repairs radios.",
            "pronoun" => $"{lead} He repairs radios.",
            "wrong" => $"Remember {actor}, who draws landscapes? {actor} repairs radios.",
            _ => $"{lead} {actor} repairs radios."
        };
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
                return ++writers == 1
                    ? Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first),
                        ObserveFact($"{actor} | draws | portraits", first)])
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | radios", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client,
            fullNameMentions: true, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = mode != "off";
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var prior = (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        if (mode == "missing")
            (await store.InvalidateAsync(relation.FactId, Scope)).Should().BeTrue();
        if (mode is "foreign" or "edited" or "offset")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'other', user_id:'another-owner', session_id:'scenario'})-[:HAS_MESSAGE]->(m)
                    """,
                "edited" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'",
                _ => """MATCH (f:Fact {id:$id}) SET f.metadata='{"source_quote_start":1,"source_quote_end":3}'"""
            }, new { id = prior.FactId }));
        var next = await stage.ExtractAsync([InitialTurn(later) with { MessageId = "turn-2",
            TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        if (mode == "same-name")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other-person',owner_id:$owner,name:$actor,type:'PERSON'})
                """, new { owner = Scope.OwnerId, actor }));
        await save.PersistAsync(next, Scope.OwnerId);
        if (mode == "replay") await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        var filed = (await store.GetPersonDetailsAsync([personId], [], 12, Scope)).Any(f => f.FactId == current.FactId);
        bool qualified = decision.Diagnostics.Contains("person_qualified_by_fact");
        if (mode is not ("right" or "replay") && !mode.StartsWith("late-", StringComparison.Ordinal))
        {
            (decision.ConfirmedEntityId, filed, qualified).Should().Be(((string?)null, false, false));
            return;
        }
        (decision.ConfirmedEntityId, filed, qualified).Should().Be((personId, true, true));
    }
}
