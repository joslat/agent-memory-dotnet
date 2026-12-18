using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("declaration")]
    [InlineData("introduction")]
    [InlineData("deleted")]
    [InlineData("new-namesake")]
    [InlineData("collision")]
    [InlineData("collision-unresolved")]
    [InlineData("collision-invalid")]
    [InlineData("possessive")]
    [InlineData("off")]
    [InlineData("reported")]
    [InlineData("tentative")]
    [InlineData("other")]
    [InlineData("different")]
    [InlineData("negated")]
    [InlineData("speaker")]
    [InlineData("foreign")]
    [InlineData("changed")]
    public async Task A_relative_clause_needs_the_named_actor_and_the_original_role(string mode)
    {
        const string actor = "Mina Ward", source = "Joel Frost";
        bool collision = mode.StartsWith("collision", StringComparison.Ordinal);
        bool introduction = collision || mode is "introduction" or "deleted" or "new-namesake";
        string first = introduction ? "Joel Frost's cousin Mina Ward draws portraits." : "Mina Ward is Joel Frost's cousin.";
        string later = mode switch
        {
            "possessive" => "Mina Ward, who paints murals, is Joel Frost’s cousin.",
            "reported" => "Mina Ward, who says she paints murals, is the cousin of Joel Frost.",
            "tentative" => "Mina Ward, who paints murals, might be the cousin of Joel Frost.",
            "other" => "Mina Ward, whose friend paints murals, is the cousin of Joel Frost.",
            "different" => "Mina Ward, who paints murals, is the cousin of Ezra Wells.",
            "negated" => "Mina Ward, who never paints murals, is the cousin of Joel Frost.",
            _ => "Mina Ward, who paints murals, is the cousin of Joel Frost."
        };
        await SaveInitialMessages(first, later);
        List<object> intro = [ObserveName(source), ObserveName(actor), ObserveFact($"{source} | cousin | {actor}", first)];
        if (introduction) intro.Add(ObserveFact($"{actor} | draws | portraits", first));
        await using var host = FirstObservationHost(actor, intro, later, introduction ? "chain" : "declaration",
            repaired: "murals", predicate: "paints", relative: mode != "off");
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        await save.PersistAsync(await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope), Scope.OwnerId);
        var people = await store.GetPersonIdentitiesAsync(10, Scope);
        var target = people.Single(p => p.Surfaces.Contains(actor)).EntityId;
        var role = (await store.FindByTripleAsync(source, "cousin", actor, Scope))!;
        foreach (var person in people.Where(p => p.Surfaces.Contains(actor) || p.Surfaces.Contains(source)))
            (await store.GetPersonDetailsAsync([person.EntityId], [], 8, Scope)).Should().ContainSingle(f => f.FactId == role.FactId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var next = await stage.ExtractAsync([second], ExtractionTypes.All, Scope);
        var plan = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        if (mode == "speaker")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-2'}) SET m.role='assistant'"));
        if (mode == "foreign")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-2'}) CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)"));
        if (mode == "changed")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
        if (collision)
        {
            var original = await store.UpsertAsync(new Fact
            {
                FactId = "preexisting", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "paints",
                Object = "murals", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1, Embedding = [0, 1, 0, 0]
            });
            if (mode == "collision-invalid")
                (await store.InvalidateAsync(original.FactId, Scope)).Should().BeTrue();
            if (mode != "collision")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "CREATE (:Entity {id:'rival',owner_id:$owner,name:$actor,type:'PERSON'})",
                    new { owner = Scope.OwnerId, actor }));
            var before = (await store.GetByIdAsync(original.FactId))!;
            Func<Task> overwrite = () => save.PersistAsync(next, Scope.OwnerId);
            await overwrite.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            var after = (await store.GetByIdAsync(original.FactId))!;
            after.SourceMessageIds.Should().Equal(before.SourceMessageIds);
            after.InvalidatedAtUtc.Should().Be(before.InvalidatedAtUtc);
            after.Metadata.Should().BeEquivalentTo(before.Metadata);
            (await store.GetPersonDetailsAsync([target], [], 8, Scope)).Should().NotContain(f => f.FactId == original.FactId);
            return;
        }
        await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == plan.Decision.DecisionId);
        var action = (await store.FindByTripleAsync(actor, "paints", "murals", Scope))!;
        var filed = (await store.GetPersonDetailsAsync([target], [], 8, Scope)).Any(f => f.FactId == action.FactId);
        if (mode is not ("declaration" or "introduction" or "possessive" or "deleted" or "new-namesake"))
        {
            decision.ConfirmedEntityId.Should().NotBe(target);
            filed.Should().BeFalse();
            return;
        }

        decision.ConfirmedEntityId.Should().Be(target);
        decision.LatestReview.Should().BeNull();
        decision.ContextualEvidence!.Citations.Select(c => c.Quote).Should().Equal(later, first);
        filed.Should().BeTrue();
        action.SourceMessageIds.Should().Equal("turn-2");
        await save.PersistAsync(next, Scope.OwnerId);
        if (mode == "deleted")
        {
            (await store.DeleteAsync(action.FactId, Scope)).Should().BeTrue();
            Func<Task> stripped = () => save.PersistAsync(next with { RawEntities = [], IdentityPlans = [] }, Scope.OwnerId);
            await stripped.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            (await store.FindByTripleAsync(actor, "paints", "murals", Scope)).Should().BeNull();
            return;
        }

        async Task<RecallResult> Ask(bool direct, bool ranked, AnswerGate? gate = null, bool chat = false, bool omit = false)
        {
            await using var gated = gate is null ? null : Host(conversationalPolicies: true, configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = !introduction;
                    o.ConfirmPeopleByRelativeClause = true;
                });
                s.AddSingleton<IMemoryGate>(gate);
                s.AddAgentMemoryGate(o =>
                {
                    o.WideLimit = 3;
                    o.JudgeVerifiedPersonAnswers = true;
                    o.OmitRejectedPersonActivity = omit;
                });
            });
            await using var view = (gated ?? host).CreateAsyncScope();
            string question = direct ? "What does Mina Ward paint?" : "What does Joel Frost's cousin paint?";
            return await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "elsewhere", Query = question, Question = question,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                    CompleteRankedPersonPair = true, ValidTime = ValidTimeMode.Current, MaxFacts = 2,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = chat ? 4 : 0, MaxRecentMessages = chat ? 4 : 0, MaxEntities = 0,
                    MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
        }

        (await Ask(true, false)).Context.RelevantFacts.Items.Should().ContainSingle(f => f.FactId == action.FactId);
        foreach (bool ranked in new[] { false, true })
        {
            var answer = await Ask(false, ranked);
            answer.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([role.FactId, action.FactId]);
            MemoryContextFormatter.FormatRecallResult(answer).Should().Contain("murals").And.Contain(source);
        }
        var accept = new AnswerGate("all");
        (await Ask(false, false, accept)).Context.RelevantFacts.Items.Should().HaveCount(2);
        accept.Calls.Single().Candidates.Should().ContainSingle(c => c.Text.Contains("cousin | Mina Ward") &&
            c.Text.Contains("paints | murals"));
        if (mode is "declaration" or "possessive" or "introduction")
        {
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message) WHERE m.id IN ['turn-1','turn-2']
                SET c.session_id='scenario', m.embedding=[0.0,1.0,0.0,0.0]
                """));
            foreach (var (policy, omit) in new[] { ("all", true), ("chat", false), ("chat", true) })
            {
                var judge = new AnswerGate(policy);
                var response = await Ask(false, true, judge, chat: true, omit: omit);
                var call = judge.Calls.Single();
                call.Conversation.Should().Contain(t => t.Text == later);
                call.Candidates.Should().ContainSingle(c => c.Text.Contains("cousin | Mina Ward") &&
                    c.Text.Contains("paints | murals"));
                if (policy == "all")
                    response.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain([role.FactId, action.FactId]);
                else response.Context.RelevantFacts.Items.Should().BeEmpty();
                bool shorten = omit && policy == "chat";
                string expected = shorten ? later.Replace(", who paints murals,", " […]") : later;
                response.Context.RecentMessages.Items.Should().ContainSingle(m => m.MessageId == "turn-2" && m.Content == expected);
                response.Context.RelevantMessages.Items.Should().ContainSingle(m => m.MessageId == "turn-2" && m.Content == expected);
                string prompt = MemoryContextFormatter.FormatRecallResult(response);
                prompt.Should().Contain(source).And.Contain(actor);
                if (introduction) prompt.Should().Contain("portraits");
                prompt.Contains("murals").Should().Be(!shorten);
                (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
            }
        }
        var withdraw = new AnswerGate("all")
        {
            BeforeVote = async () => await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                mode == "new-namesake" ? "CREATE (:Entity {id:'rival',owner_id:$owner,name:$actor,type:'PERSON'})" :
                "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'", new { owner = Scope.OwnerId, actor }))
        };
        (await Ask(false, false, withdraw)).Context.RelevantFacts.Items.Should().BeEmpty();
        (await Ask(false, true)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == action.FactId);
    }
}
