using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    // One deterministic decision per candidate, independent of Neo4j IDs and position.
    // The test observes the judge input separately from the rendered result.
    private sealed class AnswerGate(string policy) : IMemoryGate
    {
        public List<MemoryGateRequest> Calls { get; } = [];
        public Func<Task>? BeforeVote { get; set; }

        public async Task<MemoryGateDecision> DecideAsync(MemoryGateRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(request);
            if (BeforeVote is not null) await BeforeVote();
            if (policy == "unavailable") throw new TimeoutException("Test deadline");
            var decisions = new Dictionary<string, double>();
            foreach (var item in request.Candidates)
            {
                bool activity = item.Text.Contains("builds | boats", StringComparison.Ordinal);
                bool relation = item.Text.Contains("cousin | Lara Nash", StringComparison.Ordinal);
                if (policy == "silent" || policy == "partial" && !activity) continue;
                bool keep = policy switch
                {
                    "all" => true,
                    "chat" => item.MemoryType == "episodic",
                    "turn" => item.MemoryType == "episodic" || !activity ||
                        request.Turn.StartsWith("What does Robin Grey's cousin build?", StringComparison.Ordinal),
                    "other" => item.Text.Contains("plays | chess", StringComparison.Ordinal),
                    "portraits" => item.Text.Contains("draws | portraits", StringComparison.Ordinal),
                    "desk" => item.Text.Contains("repairs | desk clocks", StringComparison.Ordinal),
                    "activity" or "partial" => activity,
                    "relation" => relation && !activity,
                    "together" => relation && activity,
                    _ => false
                };
                decisions[item.Key] = keep ? 0.9 : 0.05;
            }
            return new MemoryGateDecision(decisions, "test");
        }
    }

    private async Task CheckReturnVote(string source, string role, string subject, string first, string later)
    {
        foreach (var (policy, omit) in new[] { ("all", true), ("chat", false), ("chat", true) })
        {
            var judge = new AnswerGate(policy);
            await using var host = Host(conversationalPolicies: true, configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = true;
                    o.ConfirmPeopleByPreviousRole = true;
                });
                s.AddSingleton<IMemoryGate>(judge);
                s.AddAgentMemoryGate(o =>
                {
                    o.WideLimit = 4;
                    o.JudgeVerifiedPersonAnswers = true;
                    o.OmitRejectedPersonActivity = omit;
                });
            });
            await using var read = host.CreateAsyncScope();
            var services = read.ServiceProvider;
            string question = $"What does {source}'s {role} repair?";
            var answer = await services.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question,
                QueryEmbedding = [1, 0, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                    CompleteRankedPersonPair = true, ValidTime = ValidTimeMode.Current, MaxFacts = 2,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 4, MaxRecentMessages = 4, MaxEntities = 0,
                    MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
            var call = judge.Calls.Single();
            call.Conversation.Should().Contain(t => t.Text == later);
            call.Candidates.Should().ContainSingle(c => c.Text.Contains("repairs | radios") && c.Text.Contains(role + " | "));
            answer.Context.RelevantFacts.Items.Should().HaveCount(policy == "all" ? 2 : 0);
            bool shorten = omit && policy == "chat";
            string expected = shorten ? subject + " […]" : later;
            using var checks = new FluentAssertions.Execution.AssertionScope();
            foreach (var section in new[] { answer.Context.RecentMessages, answer.Context.RelevantMessages })
            {
                section.Items.Should().ContainSingle(m => m.MessageId == "turn-1" && m.Content == first);
                var copy = section.Items.Single(m => m.MessageId == "turn-2");
                copy.Content.Should().Be(expected);
            }
            MemoryContextFormatter.FormatRecallResult(answer).Contains("radios", StringComparison.Ordinal).Should().Be(!shorten);
            (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        }
    }

    [Theory]
    [InlineData("decline")]
    [InlineData("retain")]
    [InlineData("fallback")]
    [InlineData("timeout")]
    [InlineData("off")]
    [InlineData("edited")]
    [InlineData("joined-decline")]
    public async Task Connected_answer_at_the_gate_keeps_the_cited_chat_separate_from_stored_history(string mode)
    {
        const string first = "Robin Grey's cousin Lara Nash builds boats.";
        const string later = "The park opens late.";
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message) WHERE m.id IN ['turn-1','turn-2']
            SET c.session_id='scenario', m.embedding=[0.0,1.0,0.0,0.0]
            """));
        var gate = new AnswerGate(mode switch
        {
            "joined-decline" => "turn",
            "retain" => "all", "fallback" => "silent", "timeout" => "unavailable", _ => "chat"
        });
        await using var host = Host(conversationalPolicies: true, configure: services =>
        {
            services.AddSingleton<IMemoryGate>(gate);
            services.AddAgentMemoryGate(o =>
            {
                o.WideLimit = 3;
                o.JudgeVerifiedPersonAnswers = true;
                o.OmitRejectedPersonActivity = mode != "off";
            });
        });
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = [new() { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Lara Nash", Predicate = "builds", Object = "boats",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var facts = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await facts.FindByTripleAsync("Robin Grey", "cousin", "Lara Nash", Scope))!;
        var action = (await facts.FindByTripleAsync("Lara Nash", "builds", "boats", Scope))!;
        await facts.UpsertAsync(role with { Embedding = [0.1f, 1, 0, 0] });
        await facts.UpsertAsync(action with { Embedding = [0, 1, 0, 0] });
        if (mode == "edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content=replace(m.content,'boats','roads')"));
        string stored = mode == "edited" ? first.Replace("boats", "roads") : first;
        const string question = "Which bridges does Robin Grey's cousin build?";
        string query = mode == "joined-decline" ? "What does Robin Grey's cousin build?\n" + question : question;
        await using var read = host.CreateAsyncScope();
        var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", Query = query, Question = question,
            QueryEmbedding = [0, 1, 0, 0],
            Options = new RecallOptions
            {
                Scope = Scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = true,
                VerifyPersonActionSources = true, MaxRelatedPersonFacts = 2, ValidTime = ValidTimeMode.Current,
                MaxFacts = 3, MaxRecentMessages = 4, MaxRelevantMessages = 4, EventDetails = false,
                IncludeDiagnostics = true, MinSimilarityScore = 0
            }
        });
        var request = gate.Calls.Single();
        request.Turn.Should().Be(question);
        request.Conversation.Should().Contain(m => m.Text == stored);
        var semantic = request.Candidates.Where(c => c.MemoryType == "semantic");
        if (mode == "edited") semantic.Should().NotContain(c => c.Text.Contains("builds | boats"));
        else semantic.Should().ContainSingle(c => c.Text.Contains("builds | boats") && c.Text.Contains("cousin | Lara Nash"));
        bool declined = mode is "decline" or "joined-decline";
        string expected = declined ? "Robin Grey's cousin Lara Nash […]" : stored;
        result.Context.RecentMessages.Items.Should().Contain(m => m.Content == later)
            .And.Contain(m => m.MessageId == "turn-1" && m.Content == expected);
        result.Context.RelevantMessages.Items.Should().Contain(m => m.MessageId == "turn-1" && m.Content == expected);
        if (declined)
        {
            result.Context.RelevantFacts.Items.Should().BeEmpty();
            MemoryContextFormatter.FormatRecallResult(result).Should().NotContain("boats");
        }
        (await write.ServiceProvider.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-1"))!
            .Content.Should().Be(stored);
    }

    [Theory]
    [InlineData("role", false)]
    [InlineData("activity", false)]
    [InlineData("both", false)]
    [InlineData("both", true)]
    [InlineData("broad", false)]
    [InlineData("joined", false)]
    public async Task Connected_answer_at_the_gate_keeps_ranked_evidence_and_unrelated_scores(string shape, bool reject)
    {
        bool broad = shape == "broad";
        string first = broad ? "Robin Grey's cousin Lara Nash builds boats and sells kites."
            : "Robin Grey's cousin is Lara Nash. Lara Nash builds boats.";
        await StoreTwoTurns(first, "Thank you.");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message {id:'turn-1'}) SET m.role='user', m.timestamp=datetime()-duration('PT2M')"));
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        ExtractedFact Statement(string subject, string verb, string value) =>
            new() { Subject = subject, Predicate = verb, Object = value, SourceQuoteStart = 0, SourceQuoteEnd = first.Length };
        var facts = new List<ExtractedFact> { Statement("Robin Grey", "cousin", "Lara Nash"),
            Statement("Lara Nash", "builds", "boats") };
        if (broad) facts.Add(Statement("Lara Nash", "sells", "kites"));
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = facts
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Robin Grey", "cousin", "Lara Nash", Scope))!;
        var action = (await store.FindByTripleAsync("Lara Nash", "builds", "boats", Scope))!;
        float[] query = [0, 1, 0, 0];
        if (!broad)
        {
            await store.UpsertAsync(role with { Embedding = shape == "activity" ? null : new float[] { 0.1f, 1, 0, 0 } });
            await store.UpsertAsync(action with { Embedding = shape == "role" ? null : query });
            await store.UpsertAsync(new Fact
            {
                FactId = "other", OwnerId = Scope.OwnerId, Subject = "James Kirkley", Predicate = "plays",
                Object = "chess", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1, Embedding = [0.2f, 1, 0, 0]
            });
        }
        var gate = new AnswerGate(shape == "joined" ? "turn" : reject ? "other" : "all");
        await using var gated = Host(conversationalPolicies: true, configure: services =>
        {
            services.AddSingleton<IMemoryGate>(gate);
            services.AddAgentMemoryGate(o => { o.JudgeVerifiedPersonAnswers = true; o.WideLimit = 3; });
        });
        string question = broad ? "What does Robin Grey's cousin do?" : "What does Robin Grey's cousin build?";
        string search = shape == "joined" ? "Which bridges does Robin Grey's cousin build?\n" + question : question;
        async Task<RecallResult> Ask(IServiceProvider provider)
        {
            await using var read = provider.CreateAsyncScope();
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "other", Query = search, Question = question,
                QueryEmbedding = broad ? [] : query,
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = true,
                    MaxRelatedPersonFacts = 2, IncludeRelatedActivities = true, ValidTime = ValidTimeMode.Current,
                    MaxFacts = 3, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxEntities = 0, MaxTraces = 0, EventDetails = false,
                    IncludeDiagnostics = true, MinSimilarityScore = 0
                }
            });
        }
        var before = (await Ask(host)).Context.RelevantFacts;
        before.Items.Select(f => f.Object).Should().BeEquivalentTo(["Lara Nash", "boats", broad ? "kites" : "chess"]);
        var result = await Ask(gated);
        var after = result.Context.RelevantFacts;
        var offered = gate.Calls.Single().Candidates.Where(c => c.MemoryType == "semantic").ToArray();
        offered.Should().HaveCount(broad ? 1 : 2);
        var group = offered.Single(c => c.Text.Contains("boats"));
        group.Text.Should().Contain("cousin | Lara Nash");
        if (broad) group.Text.Should().Contain("kites");
        after.Items.Select(f => f.FactId).Should().Equal(before.Items.Where(f => !reject || f.FactId == "other").Select(f => f.FactId));
        after.RankedItems.Should().Equal(before.RankedItems.Where(r => !reject || r.ItemId == "other"));
        if (!broad) after.RankedItems.Should().ContainSingle(r => r.ItemId == "other");
        if (reject) MemoryContextFormatter.FormatRecallResult(result).Should().Contain("chess").And.NotContain("boats");
        if (shape == "joined")
        {
            gate.Calls.Single().Turn.Should().Be(question);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain("boats").And.Contain("chess");
        }
    }

    private async Task<(IFactRepository Store, Fact Role, Fact Action)> StoreBoatFactsAsync(IServiceProvider provider)
    {
        const string first = "Robin Grey's cousin is Lara Nash. Lara Nash builds boats.";
        await StoreTwoTurns(first, "Lara Nash builds bridges.");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message) WHERE m.id IN ['turn-1','turn-2'] SET m.role='user', m.timestamp=datetime()-duration('PT2M')"));
        await Ingest(provider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = [new() { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Lara Nash", Predicate = "builds", Object = "boats",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var store = provider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Robin Grey", "cousin", "Lara Nash", Scope))!;
        var action = (await store.FindByTripleAsync("Lara Nash", "builds", "boats", Scope))!;
        return (store, role, action);
    }

    private ServiceProvider BoatGate(AnswerGate reader, bool enabled) => Host(conversationalPolicies: true, configure: services =>
    {
        services.AddSingleton<IMemoryGate>(reader);
        services.AddAgentMemoryGate(o => { o.WideLimit = 3; o.JudgeVerifiedPersonAnswers = enabled; });
    });

    private static async Task<RecallResult> AskConnected(IServiceProvider provider, string question, bool verify = true,
        int slots = 2, string? otherOwner = null, float[]? vector = null, bool expand = true)
    {
        await using var read = provider.CreateAsyncScope();
        var scope = otherOwner is null ? Scope : MemoryScope.For(otherOwner, false);
        return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = scope.OwnerId, SessionId = "other", Query = question, Question = question, QueryEmbedding = vector ?? [],
            Options = new RecallOptions
            {
                Scope = scope, PersonDetails = expand, PersonActionOnly = true, VerifyRankedPersonActions = true,
                VerifyPersonActionSources = verify,
                MaxRelatedPersonFacts = 1, ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRecentMessages = 0,
                MaxRelevantMessages = 0, MaxRelationships = 0, MaxPreferences = 0, MaxEntities = 0, MaxTraces = 0,
                EventDetails = false, IncludeDiagnostics = true
            }
        });
    }

    [Theory]
    [InlineData("role", "none")]
    [InlineData("action", "none")]
    [InlineData("both", "none")]
    [InlineData("role", "reject")]
    [InlineData("action", "reject")]
    [InlineData("role", "citation")]
    [InlineData("action", "citation")]
    [InlineData("role", "namesake")]
    [InlineData("action", "rival")]
    [InlineData("role", "conflict")]
    [InlineData("action", "invalidate")]
    [InlineData("action", "read")]
    [InlineData("role", "read")]
    public async Task One_ranked_fact_can_complete_a_literal_role_question(string initial, string intervention)
    {
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var (store, role, action) = await StoreBoatFactsAsync(write.ServiceProvider);
        const string related = "Which boats does Robin Grey's cousin build?";
        static string[] Facts(RecallResult result) => result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        Facts(await AskConnected(host, related)).Should().Equal(role.FactId, action.FactId);
        float[] query = [0, 1, 0, 0];
        await store.UpsertAsync(role with { Embedding = initial == "action" ? null : query });
        await store.UpsertAsync(action with { Embedding = initial == "role" ? null : query });
        string[] ranked = initial switch
        {
            "action" => [action.FactId],
            "role" => [role.FactId],
            _ => [role.FactId, action.FactId]
        };
        Facts(await AskConnected(host, related, vector: query, expand: false)).Should().BeEquivalentTo(ranked);
        string[] pair = [role.FactId, action.FactId];
        Facts(await AskConnected(host, "What does Robin Grey's cousin build?", vector: query)).Should().BeEquivalentTo(pair);
        var answer = await AskConnected(host, related, vector: query);
        Facts(answer).Should().BeEquivalentTo(pair);
        MemoryContextFormatter.FormatRecallResult(answer).Should().Contain("cousin").And.Contain("boats");
        if (ranked.Length == 1)
        {
            Facts(answer).First().Should().Be(ranked[0]);
            var wrong = await AskConnected(host, "Which bridges does Robin Grey's cousin build?", vector: query);
            Facts(wrong).Should().Equal(ranked);
            Facts(await AskConnected(host, related, verify: false, vector: query)).Should().Equal(ranked);
            Facts(await AskConnected(host, related, slots: 1, vector: query)).Should().Equal(ranked);
            Facts(await AskConnected(host, related, otherOwner: "other-owner", vector: query)).Should().BeEmpty();
        }
        if (intervention == "read")
        {
            int reads = 0;
            var limited = new BeforeRelatedRead(fixture.TransactionRunner, () => ++reads == 1
                ? Task.CompletedTask : throw new TimeoutException("Only one traversal available."));
            using var listener = ObserveRelatedRead();
            await using var one = Host(conversationalPolicies: true,
                configure: s => s.AddSingleton<INeo4jTransactionRunner>(limited));
            var firstPass = await AskConnected(one, related, vector: query);
            Facts(firstPass).Should().Contain(ranked[0], "the independent hit was already verified");
            Facts(firstPass).Should().BeEquivalentTo(pair);
            reads.Should().Be(1);
            int cost = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, action });
            await using var tight = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = cost - 1 });
            Facts(await AskConnected(tight, related, vector: query)).Should().Equal(ranked);
            return;
        }
        var judge = new AnswerGate(intervention == "reject" ? "neither" : "together");
        if (intervention is not ("none" or "reject"))
            judge.BeforeVote = async () =>
            {
                if (intervention == "citation")
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                        "MATCH (m:Message {id:'turn-1'}) SET m.content='A different statement.'"));
                else if (intervention == "namesake")
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                        "CREATE (:Entity {id:'rival',owner_id:$owner,name:$name,type:'PERSON'})",
                        new { owner = Scope.OwnerId, name = action.Subject }));
                else if (intervention == "invalidate")
                    (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue();
                else
                    await store.UpsertAsync(new Fact
                    {
                        FactId = "another", OwnerId = Scope.OwnerId,
                        Subject = intervention == "rival" ? role.Subject : action.Subject,
                        Predicate = intervention == "rival" ? role.Predicate : action.Predicate,
                        Object = intervention == "rival" ? "Tess James" : "red boats",
                        CreatedAtUtc = action.CreatedAtUtc, Confidence = 1
                    });
            };
        await using var gated = BoatGate(judge, true);
        var judged = await AskConnected(gated, related, vector: query);
        if (intervention == "none") Facts(judged).Should().BeEquivalentTo(pair);
        else
        {
            Facts(judged).Should().BeEmpty();
            MemoryContextFormatter.FormatRecallResult(judged).Should().NotContain("cousin").And.NotContain("boats");
        }
        judge.Calls.Single().Candidates.Where(c => c.MemoryType == "semantic").Single().Text.Should()
            .Contain("cousin | Lara Nash").And.Contain("builds | boats");
    }

    [Theory]
    [InlineData("all")]
    [InlineData("activity")]
    [InlineData("relation")]
    [InlineData("neither")]
    [InlineData("unavailable")]
    [InlineData("silent")]
    [InlineData("partial")]
    [InlineData("together")]
    [InlineData("together", true)]
    [InlineData("neither", true)]
    [InlineData("withdraw-role", true)]
    [InlineData("withdraw-action", true)]
    [InlineData("new-negative", true)]
    [InlineData("new-rival", true)]
    [InlineData("new-namesake", true)]
    [InlineData("new-holder", true)]
    [InlineData("new-other-owner", true)]
    [InlineData("new-expired", true)]
    [InlineData("new-unrelated", true)]
    public async Task Connected_answer_at_the_gate_requires_the_relationship_and_the_activity(string policy, bool literal = false)
    {
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var (store, role, action) = await StoreBoatFactsAsync(write.ServiceProvider);
        bool withdraw = policy is "withdraw-role" or "withdraw-action";
        bool insert = policy.StartsWith("new-", StringComparison.Ordinal);
        var judge = new AnswerGate(withdraw || insert ? "together" : policy);
        await using var gated = BoatGate(judge, true);
        Task<RecallResult> Ask(IServiceProvider provider, string question, int slots = 2, string? otherOwner = null) =>
            AskConnected(provider, question, literal, slots, otherOwner);
        string direct = literal ? "Which boats does Lara Nash build?" : "What does Lara Nash build?";
        string related = literal ? "Which boats does Robin Grey's cousin build?" : "What does Robin Grey's cousin build?";
        static string[] Facts(RecallResult result) => result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        Facts(await Ask(host, direct)).Should().Equal(action.FactId);
        Facts(await Ask(host, related)).Should().Equal(role.FactId, action.FactId);
        Facts(await Ask(host, related, 1)).Should().BeEmpty();

        if (insert)
        {
            bool rival = policy == "new-rival";
            bool namesake = policy is "new-namesake" or "new-holder";
            bool unrelated = policy == "new-unrelated";
            judge.BeforeVote = async () =>
            {
                if (namesake)
                {
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                        "CREATE (:Entity {id:'rival', owner_id:$owner, name:$name, type:'PERSON'})",
                        new { owner = Scope.OwnerId, name = policy == "new-holder" ? role.Object : role.Subject }));
                    return;
                }
                await store.UpsertAsync(new Fact
                {
                    FactId = "additional", OwnerId = policy == "new-other-owner" ? "another" : Scope.OwnerId,
                    Subject = rival ? role.Subject : action.Subject,
                    Predicate = rival ? role.Predicate : unrelated ? "plays" : "no longer builds",
                    Object = rival ? "Tess James" : unrelated ? "chess" : action.Object,
                    CreatedAtUtc = action.CreatedAtUtc, Confidence = 1,
                    ValidUntil = policy == "new-expired" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null
                });
            };
            var answer = await Ask(gated, related);
            judge.Calls.Should().ContainSingle();
            var fresh = Facts(await Ask(host, related));
            bool conflict = rival || namesake || policy == "new-negative";
            fresh.Should().Equal(conflict ? Array.Empty<string>() : [role.FactId, action.FactId]);
            Facts(answer).Should().Equal(fresh);
            var traceAfter = (MemoryGateTrace)answer.Context.Metadata[MemoryGateTrace.MetadataKey];
            traceAfter.Items.Where(i => i.MemoryType == "semantic").Should().HaveCount(2)
                .And.OnlyContain(i => i.Kept == !conflict && i.Probability == 0.9);
            if (conflict)
            {
                answer.Context.RelevantFacts.RankedItems.Should().BeEmpty();
                MemoryContextFormatter.FormatRecallResult(answer).Should().NotContain("boats").And.NotContain("cousin");
            }
            return;
        }

        if (withdraw)
        {
            bool changed = false;
            judge.BeforeVote = async () =>
            {
                var member = policy == "withdraw-role" ? role : action;
                changed = await store.InvalidateAsync(member.FactId, Scope);
            };
            var answer = await Ask(gated, related);
            changed.Should().BeTrue();
            judge.Calls.Should().ContainSingle().Which.Candidates.Single(c => c.MemoryType == "semantic")
                .Text.Should().Contain("cousin | Lara Nash").And.Contain("builds | boats");
            Facts(answer).Should().BeEmpty();
            answer.Context.RelevantFacts.RankedItems.Should().BeEmpty();
            MemoryContextFormatter.FormatRecallResult(answer).Should().NotContain("boats").And.NotContain("cousin");
            var audit = (MemoryGateTrace)answer.Context.Metadata[MemoryGateTrace.MetadataKey];
            audit.Items.Where(i => i.MemoryType == "semantic").Should().HaveCount(2)
                .And.OnlyContain(i => !i.Kept && i.Probability == 0.9);
            return;
        }

        var directResult = await Ask(gated, direct);
        bool directKeep = policy is "all" or "activity" or "partial" or "unavailable" or "silent";
        Facts(directResult).Should().Equal(directKeep ? new[] { action.FactId } : []);
        judge.Calls.Single().Candidates.Where(c => c.MemoryType == "semantic").Should().ContainSingle();
        var result = await Ask(gated, related);
        judge.Calls[1].Turn.Should().Be(related);
        var candidates = judge.Calls[1].Candidates.Where(c => c.MemoryType == "semantic").ToArray();
        string prompt = MemoryContextFormatter.FormatRecallResult(result);
        var observed = (candidates.Length, Facts(result).Contains(role.FactId), Facts(result).Contains(action.FactId),
            prompt.Contains("cousin", StringComparison.Ordinal), prompt.Contains("boats", StringComparison.Ordinal));
        var keep = policy is "all" or "activity" or "partial" or "together" or "unavailable" or "silent";
        observed.Should().Be((1, keep, keep, keep, keep));
        result.Context.VerifiedPersonAnswer.Should().BeNull();
        candidates.Single().Text.Should().Contain("cousin | Lara Nash").And.Contain("builds | boats");
        var trace = (MemoryGateTrace)result.Context.Metadata[MemoryGateTrace.MetadataKey];
        var evidence = trace.Items.Where(i => i.MemoryType == "semantic").ToArray();
        evidence.Select(i => i.ItemId).Should().Equal(role.FactId, action.FactId);
        evidence.Should().OnlyContain(i => i.Kept == keep);
        evidence[0].Probability.Should().Be(evidence[1].Probability);

        var old = new AnswerGate(policy);
        await using var separate = BoatGate(old, false);
        var individual = await Ask(separate, related);
        old.Calls.Single().Candidates.Where(c => c.MemoryType == "semantic").Select(c => c.Text)
            .Should().Equal("Robin Grey | cousin | Lara Nash", "Lara Nash | builds | boats");
        bool oldRole = policy is "all" or "unavailable" or "silent" or "relation";
        Facts(individual).Contains(role.FactId).Should().Be(oldRole);
        Facts(individual).Contains(action.FactId).Should().Be(directKeep);
        var earlier = MemoryContextFormatter.FormatRecallResult(individual);
        earlier.Contains("boats", StringComparison.Ordinal).Should().Be(directKeep);
        earlier.Contains("cousin", StringComparison.Ordinal).Should().Be(oldRole);
        MemoryContextFormatter.FormatRecallResult(await Ask(separate, direct))
            .Should().Be(MemoryContextFormatter.FormatRecallResult(directResult));
        Facts(await Ask(gated, related, 1)).Should().BeEmpty();
        Facts(await Ask(gated, related, otherOwner: "other-owner")).Should().BeEmpty();
        if (literal)
            Facts(await Ask(gated, "Which bridges does Robin Grey's cousin build?")).Should().BeEmpty();
        judge.Calls.Skip(2).SelectMany(q => q.Candidates).Should().NotContain(c => c.MemoryType == "semantic");
        if (policy == "all")
        {
            var corrected = await store.UpsertAsync(new Fact
            {
                FactId = "new", OwnerId = Scope.OwnerId, Subject = "Lara Nash", Predicate = "builds", Object = "bridges",
                SourceMessageIds = ["turn-2"], Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            (await store.SupersedeAsync(action.FactId, corrected.FactId, FactClosureReason.Correction, null, Scope))
                .Should().BeTrue();
            var after = await Ask(gated, related);
            Facts(after).Should().NotContain(action.FactId);
            MemoryContextFormatter.FormatRecallResult(after).Should().NotContain("boats");
            judge.Calls.Skip(2).SelectMany(q => q.Candidates).Should().NotContain(c => c.Text.Contains("boats"));
        }
    }
}
