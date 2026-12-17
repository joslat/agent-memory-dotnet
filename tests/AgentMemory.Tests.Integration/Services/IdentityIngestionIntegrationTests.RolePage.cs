using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("What does Robin Grey's cousin build?", 1)]
    [InlineData("What does Robin Grey's cousin build?", 3)]
    [InlineData("What does the cousin of Robin Grey build?", 3)]
    [InlineData("What does Robin Grey's cousin build?", 64, "overflow")]
    [InlineData("What does Robin Grey's cousin build?", 3, "rival")]
    [InlineData("What does Robin Grey's cousin build?", 3, "withdrawn")]
    [InlineData("What does Robin Grey's cousin build?", 3, "other-owner")]
    [InlineData("What does Robin Grey's cousin build?", 3, "expired-rival")]
    [InlineData("What does Robin Grey's cousin build?", 3, "namesake")]
    [InlineData("What does Robin Grey's cousin build?", 3, "changed-source")]
    [InlineData("What does Robin Grey's cousin build?", 3, "expired-role")]
    [InlineData("What does Robin Grey's cousin build?", 3, "during-vote")]
    public async Task Verified_role_survives_newer_unrelated_details(string question, int count, string mode = "normal")
    {
        const string first = "Robin Grey's cousin is Lara Nash. Lara Nash builds boats.";
        await StoreTwoTurns(first, "Thank you.");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message) WHERE m.id IN ['turn-1','turn-2'] SET m.role='user', m.timestamp=datetime()-duration('PT2M')"));
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = [new() { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Lara Nash", Predicate = "builds", Object = "boats",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var decisions = write.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();
        var role = (await store.FindByTripleAsync("Robin Grey", "cousin", "Lara Nash", Scope))!;
        var action = (await store.FindByTripleAsync("Lara Nash", "builds", "boats", Scope))!;
        var person = (await store.GetPersonNamesPageAsync(1000, Scope)).People.Single(p => p.Surfaces.Contains(role.Subject));
        var origin = (await decisions.ListForEntityAsync(person.EntityId, Scope.OwnerId)).Single();
        async Task<RecallResult> Ask(IServiceProvider provider, int slots = 2, int page = 2, bool strict = true,
            string? ask = null, MemoryScope? scope = null)
        {
            await using var read = provider.CreateAsyncScope();
            scope ??= Scope;
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = scope.OwnerId, SessionId = "other", Query = ask ?? question, Question = ask ?? question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    Scope = scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = true,
                    VerifyPersonActionSources = strict, MaxPersonDetailFacts = page, MaxRelatedPersonFacts = 1,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRecentMessages = 0, MaxRelevantMessages = 0,
                    MaxRelationships = 0, MaxPreferences = 0, MaxEntities = 0, MaxTraces = 0,
                    EventDetails = false, IncludeDiagnostics = true
                }
            });
        }
        static string[] Facts(RecallResult result) => result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        var quiet = await Ask(host);
        Facts(quiet).Should().Equal(role.FactId, action.FactId);
        var bindings = new List<IdentityFactBinding>();
        for (int i = 0; i < count; i++)
        {
            var detail = await store.UpsertAsync(new Fact
            {
                FactId = "other-" + i, Subject = role.Subject, Predicate = "collects", Object = "item " + i,
                OwnerId = Scope.OwnerId, SourceMessageIds = role.SourceMessageIds,
                CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
            bindings.Add(new() { FactId = detail.FactId, Role = IdentityFactRole.Subject });
        }
        await decisions.SaveAsync(new() { Decision = origin, Bindings = bindings }, Scope.OwnerId);
        var page = await store.GetNamedPersonDetailsAsync([person.EntityId], [], 2, Scope);
        page.Facts.Should().HaveCount(2);
        page.Facts.Any(f => f.FactId == role.FactId).Should().Be(count == 1);
        Facts(await Ask(host, strict: false)).Should().BeEmpty();
        Facts(await Ask(host, slots: 1)).Should().BeEmpty();
        Facts(await Ask(host, page: 1)).Should().BeEmpty();
        Facts(await Ask(host, scope: MemoryScope.For("another", false))).Should().BeEmpty();
        Facts(await Ask(host, ask: "What does Lara Nash's cousin build?")).Should().BeEmpty();
        if (mode is "rival" or "withdrawn" or "other-owner" or "expired-rival")
            await store.UpsertAsync(new Fact
            {
                FactId = "rival", OwnerId = mode == "other-owner" ? "another" : Scope.OwnerId,
                Subject = role.Subject, Predicate = mode == "withdrawn" ? "no longer cousin" : role.Predicate,
                Object = mode == "withdrawn" ? role.Object : "Tess James", Confidence = 1,
                CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-3),
                ValidUntil = mode == "expired-rival" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null
            });
        if (mode == "namesake")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "CREATE (:Entity {id:'rival', owner_id:$owner, name:$name, type:'PERSON'})",
                new { owner = Scope.OwnerId, name = role.Object }));
        if (mode == "changed-source")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='A different statement.'"));
        if (mode == "expired-role")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.valid_until=datetime()-duration('PT1M')", new { id = role.FactId }));
        if (mode == "during-vote")
        {
            var judge = new AnswerGate("together");
            await using var gated = Host(conversationalPolicies: true, configure: services =>
            {
                services.AddSingleton<IMemoryGate>(judge);
                services.AddAgentMemoryGate(o => { o.WideLimit = 3; o.JudgeVerifiedPersonAnswers = true; });
            });
            judge.BeforeVote = async () => { (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue(); };
            Facts(await Ask(gated)).Should().BeEmpty();
            judge.Calls.Should().ContainSingle();
            return;
        }
        if (mode is "overflow" or "rival" or "withdrawn" or "namesake" or "changed-source" or "expired-role")
        {
            var refused = await Ask(host);
            Facts(refused).Should().BeEmpty();
            MemoryContextFormatter.FormatRecallResult(refused).Should().NotContain("boats").And.NotContain("Lara Nash");
            return;
        }
        await using var limited = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = 1 });
        Facts(await Ask(limited)).Should().BeEmpty();
        var crowded = await Ask(host);
        Facts(crowded).Should().Equal(role.FactId, action.FactId);
        MemoryContextFormatter.FormatRecallResult(crowded).Should().Be(MemoryContextFormatter.FormatRecallResult(quiet));
    }
}
