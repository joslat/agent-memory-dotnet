using System.Diagnostics;
using AgentMemory.Abstractions.Diagnostics;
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
    [InlineData(2)]
    [InlineData(3)]
    public async Task A_vacated_slot_can_restore_only_the_proven_relationship(int slots)
    {
        const string source = "Drew Wyatt", actor = "Alma Park";
        const string first = "Drew Wyatt's sister Alma Park draws portraits.";
        const string later = "Alma Park, Drew Wyatt's sister, repairs radios.";
        const string question = "What does Drew Wyatt's sister repair?";
        await SaveInitialMessages(first, later);
        await using var host = FirstObservationHost(actor, [
            ObserveName(source), ObserveName(actor),
            ObserveFact($"{source} | sister | {actor}", first),
            ObserveFact($"{actor} | draws | portraits", first)
        ], later);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        await save.PersistAsync(await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope), Scope.OwnerId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await save.PersistAsync(await stage.ExtractAsync([second], ExtractionTypes.All, Scope), Scope.OwnerId);
        var role = (await store.FindByTripleAsync(source, "sister", actor, Scope))!;
        var answer = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        var prior = (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (f:Fact {id:$id}) SET f.embedding=[0.5,1.0,0.0,0.0]", new { id = prior.FactId }));
        var unverified = await store.UpsertAsync(new Fact
        {
            FactId = "unverified", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "collects", Object = "coins",
            Embedding = [0, 1, 0, 0], SourceMessageIds = ["missing"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
        });
        async Task<string[]> Ask(bool complete, bool strict = true, string request = question, AnswerGate? gate = null,
            bool project = false)
        {
            await using var gated = gate is null ? null : Host(conversationalPolicies: true, configure: s =>
            {
                s.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
                s.AddSingleton<IMemoryGate>(gate);
                s.AddAgentMemoryGate(o =>
                {
                    o.WideLimit = slots;
                    o.JudgeVerifiedPersonAnswers = true;
                });
            });
            await using var view = (gated ?? host).CreateAsyncScope();
            var recall = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = request, Question = request,
                QueryEmbedding = [0, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = strict, VerifyReviewedPersonActions = true,
                    IncludeAdditivePersonActions = true, CompleteRankedPersonPair = complete,
                    Projection = project ? new MemoryProjectionOptions { AttachSourceQuotes = true } : MemoryProjectionOptions.Default,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
            if (strict) MemoryContextFormatter.FormatRecallResult(recall).Should().NotContain("coins");
            if (gate is not null)
                gate.Calls.Single().Candidates.Should().ContainSingle(c => c.MemoryType == "semantic" &&
                    c.Text.Contains("sister | Alma Park") && c.Text.Contains("repairs | radios"));
            return recall.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }

        string[] retained = slots == 2 ? [answer.FactId] : [answer.FactId, prior.FactId];
        (await Ask(false, false)).Should().BeEquivalentTo([.. retained, unverified.FactId]);
        (await Ask(false)).Should().Equal(retained);
        (await Ask(true, request: "What does Drew Wyatt's sister collect?")).Should().NotContain(role.FactId);
        (await Ask(true)).Should().Equal([.. retained, role.FactId]);
        (await Ask(true, project: true)).Should().Equal(retained);
        (await Ask(true, gate: new AnswerGate("all"))).Should().BeEquivalentTo([.. retained, role.FactId]);
        (await Ask(true, gate: new AnswerGate("neither"))).Should().BeEmpty();
        if (slots == 3)
            (await Ask(true, gate: new AnswerGate("portraits"))).Should().Equal(prior.FactId);
        var withdraw = new AnswerGate("all")
        {
            BeforeVote = async () => await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"))
        };
        (await Ask(true, gate: withdraw)).Should().BeEmpty();
        (await Ask(true)).Should().NotContain(role.FactId);
    }

    [Theory]
    [InlineData("unfiled")]
    [InlineData("reversed-question")]
    [InlineData("noun")]
    [InlineData("edited")]
    [InlineData("different")]
    [InlineData("mixed")]
    [InlineData("filed")]
    public async Task A_verified_activity_does_not_answer_for_an_unverified_relative(string mode)
    {
        const string source = "Alan West", actor = "Vera Lin";
        string holder = mode == "mixed" ? "Jill Park" : actor;
        string first = $"{holder} is Alan West’s sister.";
        const string direct = "What does Vera Lin repair?";
        string question = mode switch
        {
            "reversed-question" => "What does the sister of Alan West repair?",
            "noun" => "What equipment does Alan West's sister repair?",
            _ => "What does Alan West’s sister repair?"
        };
        bool filed = mode is "filed" or "different" or "mixed";
        string later = mode switch
        {
            "filed" => "Vera Lin, Alan West’s sister, repairs radios.",
            "different" => "Another Vera Lin repairs radios.",
            _ => "Vera Lin repairs radios."
        };
        await SaveInitialMessages(first, later);
        List<object> intro = [];
        if (filed) intro.AddRange([ObserveName(source), ObserveName(holder)]);
        intro.Add(ObserveFact($"{source} | sister | {holder}", first));
        await using var host = FirstObservationHost(actor, intro, later, "declaration");
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        await save.PersistAsync(await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope), Scope.OwnerId);
        (await StoredDecisions()).Should().HaveCount(filed ? 2 : 0);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await save.PersistAsync(await stage.ExtractAsync([second], ExtractionTypes.All, Scope), Scope.OwnerId);
        var link = (await store.FindByTripleAsync(source, "sister", holder, Scope))!;
        var action = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        if (mode == "mixed")
            await store.UpsertAsync(new Fact
            {
                FactId = "pending", OwnerId = Scope.OwnerId, Subject = source, Predicate = "sister", Object = actor,
                Embedding = [0, 0, 1, 0], SourceMessageIds = ["pending"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
        if (mode == "edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
        async Task<RecallResult> Ask(string request, bool linkFirst, bool verify = true, int slots = 2,
            bool strict = true, bool otherFirst = false)
        {
            await using var view = host.CreateAsyncScope();
            return await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = request, Question = request,
                // Keep both intended hits above the off-page pending
                // relationship even when the index breaks ties differently.
                QueryEmbedding = otherFirst ? [0.6f, 1, 0, 0] :
                    linkFirst ? [1, 0.1f, 0, 0] : [0.1f, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = verify, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = strict, VerifyReviewedPersonActions = true,
                    CompleteRankedPersonPair = true, ValidTime = ValidTimeMode.Current, MaxFacts = slots,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0,
                    MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
        }
        foreach (bool linkFirst in new[] { false, true })
        {
            var raw = await Ask(question, linkFirst, verify: false);
            raw.Context.RelevantFacts.Items.Select(f => f.FactId)
                .Should().Equal(linkFirst ? [link.FactId, action.FactId] : new[] { action.FactId, link.FactId });
            if (mode != "different")
                (await Ask(direct, linkFirst)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == action.FactId);
            var related = await Ask(question, linkFirst);
            string prompt = MemoryContextFormatter.FormatRecallResult(related);
            if (mode == "filed")
            {
                related.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([link.FactId, action.FactId]);
                prompt.Should().Contain("radios").And.Contain(source);
            }
            else
            {
                related.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == action.FactId);
                prompt.Should().NotContain("radios");
            }
        }
        if (mode == "filed")
        {
            // A second spelling can be unresolved even when the first
            // relationship and activity both fit on the page.
            var alternate = await store.UpsertAsync(new Fact
            {
                FactId = "alternate", OwnerId = Scope.OwnerId, Subject = source, Predicate = "sis", Object = actor,
                Embedding = [0, 0, 1, 0], SourceMessageIds = ["alternate"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
            (await Ask(question, false, verify: false, otherFirst: true)).Context.RelevantFacts.Items.Select(f => f.FactId)
                .Should().Equal(action.FactId, link.FactId);
            (await Ask(question, false, otherFirst: true)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == action.FactId);
            (await store.InvalidateAsync(alternate.FactId, Scope)).Should().BeTrue();
        }
        var unrelated = await store.UpsertAsync(new Fact
        {
            FactId = "other", OwnerId = Scope.OwnerId, Subject = "The clock", Predicate = "needs", Object = "batteries",
            Embedding = [1, 1, 0, 0], SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
        });
        (await Ask(question, true, slots: 3)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == unrelated.FactId);
        if (mode == "filed")
        {
            (await Ask(question, false)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == action.FactId);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
            (await Ask(question, false)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == action.FactId);
            return;
        }
        if (mode == "different")
        {
            (await Ask(question, false)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == action.FactId);
            return;
        }

        // A second hit displaces the unbound relationship. The activity
        // still answers a direct question but cannot speak for the relative.
        int lookups = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s == AgentMemoryDiagnostics.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a =>
            {
                if (a.OperationName == "memory.db.query" &&
                    a.GetTagItem("db.query.fingerprint") as string == "PersonDetailQueries.MatchingActionRoles")
                    Interlocked.Increment(ref lookups);
            }
        };
        ActivitySource.AddActivityListener(listener);
        var displaced = await Ask(question, false, verify: false);
        displaced.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(action.FactId, unrelated.FactId);
        (await Ask(direct, false)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == action.FactId);
        lookups.Should().Be(0);
        var withoutRole = await Ask(question, false);
        lookups.Should().Be(1);
        withoutRole.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(unrelated.FactId);
        MemoryContextFormatter.FormatRecallResult(withoutRole).Should().NotContain("radios");
        (await Ask(question, false, strict: false)).Context.RelevantFacts.Items.Select(f => f.FactId)
            .Should().Equal(action.FactId, unrelated.FactId);
        lookups.Should().Be(1);
        (await Ask(question, false, verify: false, otherFirst: true)).Context.RelevantFacts.Items.Select(f => f.FactId)
            .Should().Equal(unrelated.FactId, action.FactId);
        (await Ask(question, false, otherFirst: true)).Context.RelevantFacts.Items.Select(f => f.FactId)
            .Should().Equal(unrelated.FactId);

        const string other = "What does Colin Pike's sister repair?";
        var untouched = MemoryContextFormatter.FormatRecallResult(await Ask(other, false));
        untouched.Should().Contain("radios");
        await store.UpsertAsync(new Fact
        {
            FactId = "foreign", OwnerId = "other-owner", Subject = "Colin Pike", Predicate = "sister", Object = actor,
            Embedding = [1, 0, 0, 0], SourceMessageIds = ["foreign"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
        });
        MemoryContextFormatter.FormatRecallResult(await Ask(other, false)).Should().Be(untouched);
        (await Ask("What does Alan West's cousin repair?", false)).Context.RelevantFacts.Items
            .Should().Contain(f => f.FactId == action.FactId);
        (await Ask("What does Alan West's sis repair?", false)).Context.RelevantFacts.Items
            .Should().NotContain(f => f.FactId == action.FactId);
        if (mode == "mixed") return;
        await store.UpsertAsync(new Fact
        {
            FactId = "rival", OwnerId = Scope.OwnerId, Subject = source, Predicate = "sister", Object = "Jill Park",
            Embedding = [0, 0, 1, 0], SourceMessageIds = ["rival"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
        });
        (await Ask(question, false)).Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(unrelated.FactId);
        (await store.InvalidateAsync(link.FactId, Scope)).Should().BeTrue();
        (await Ask(direct, false)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == action.FactId);
    }

    [Theory]
    [InlineData("Could you tell me what it is that Drew Wyatt's sister repairs?", true)]
    [InlineData("Can you tell me what it is Alma Park repairs?", true, true)]
    [InlineData("Please remind me what it is that the sister of Drew Wyatt repairs.", true)]
    [InlineData("Do you know what it is that Alma Park repairs?", true, true)]
    [InlineData("What kinds of things does Drew Wyatt’s sister repair?", true)]
    [InlineData("What kind of objects does the sister of Drew Wyatt repair?", true)]
    [InlineData("What types of things does Alma Park repair?", true, true)]
    [InlineData("What kinds of things does Alma Park currently repair?", true, true)]
    [InlineData("What kinds of things does Alma Park repair now?", true, true)]
    [InlineData("What is it Alma Park repairs these days?", true, true)]
    [InlineData("Do you know what it is that Alma Park repairs at present?", true, true)]
    [InlineData("What kinds of things does Alma Park usually repair now?", false)]
    [InlineData("What kinds of things does Alma Park currently repair now?", false)]
    [InlineData("What is it Alma Park repaired recently?", false)]
    [InlineData("What is it Alma Park never repairs these days?", false)]
    [InlineData("What is it Drew Wyatt's sister repairs?", true)]
    [InlineData("What is it Alma Park repairs?", true, true)]
    [InlineData("What is it Drew Wyatt’s sister never repairs?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs for me?", false)]
    [InlineData("What is it Drew Wyatt’s sister repaired?", false)]
    [InlineData("What is it Drew Wyatt’s sister will repair?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs and sells?", false)]
    [InlineData("What is it Drew Wyatt’s sister repairs or buys?", false)]
    [InlineData("Could you tell me what it is that the sister of Drew Wyatt West repairs?", false)]
    [InlineData("Could you tell me what it is that Drew Wyatt’s other sister repairs?", false)]
    [InlineData("What kinds of computers does Drew Wyatt’s sister repair?", false)]
    [InlineData("What kinds of things does Drew Wyatt’s brother repair?", false)]
    [InlineData("What kinds of things does Alma repair?", false)]
    [InlineData("What kinds of things did Alma Park repair?", false)]
    [InlineData("What kinds of things does Alma Park usually repair?", false)]
    [InlineData("What kinds of things does the sister of Drew Wyatt repair next year?", false)]
    [InlineData("Which radios does Alma Park repair?", true, true, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt’s sister repair?", true, false, "portable radios")]
    [InlineData("Which radios does the sister of Drew Wyatt repair?", true, false, "car radios")]
    [InlineData("What types of radios does Alma Park repair?", true, true, "shortwave radios")]
    [InlineData("What clocks does Drew Wyatt's sister repair?", true, false, "wall clocks")]
    [InlineData("Which radios does Alma Park repair?", false, false, "radiostands")]
    [InlineData("Which radio does Alma Park repair?", false, false, "radio cabinets")]
    [InlineData("Which cabinets does Drew Wyatt’s sister repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt's brother repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does Drew Wyatt's other sister repair?", false, false, "portable radios")]
    [InlineData("What kind of radios does the sister of Drew Wyatt West repair?", false, false, "portable radios")]
    [InlineData("Which radios does Alma Park never repair?", false, false, "car radios")]
    [InlineData("Which radios did Alma Park repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park repair for her friend?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park sell or repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park usually repair?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park repair now?", true, true, "car radios")]
    [InlineData("Which radios does Drew Wyatt's sister repair at present?", true, false, "car radios")]
    [InlineData("What kinds of radios does the sister of Drew Wyatt repair these days?", true, false, "car radios")]
    [InlineData("Which radios does Alma Park repair nowadays?", true, true, "car radios")]
    [InlineData("Which radios does Drew Wyatt’s sister repair currently?", true, false, "car radios")]
    [InlineData("Which radios does Drew Wyatt's sister repair now?", false, false, "car clocks")]
    [InlineData("What kind of radios does Alma Park repair now?", false, false, "radios")]
    [InlineData("Which radios does Alma Park usually repair now?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park currently repair now?", false, false, "car radios")]
    [InlineData("Which radios does Alma Park repair now these days?", false, false, "car radios")]
    [InlineData("Which radios did Alma Park repair now?", false, false, "car radios")]
    [InlineData("Which radios does Drew Wyatt's other sister repair now?", false, false, "car radios")]
    [InlineData("Which radios does the sister of Drew Wyatt West repair now?", false, false, "car radios")]
    [InlineData("What kind of radios does Alma repair?", false, false, "car radios")]
    [InlineData("What kind of radios does Alma Park repair?", false, false, "radios")]
    public async Task Current_object_request_preserves_actor_and_scope(string question, bool supported, bool direct = false,
        string item = "radios")
    {
        const string first = "Drew Wyatt's sister Alma Park draws portraits.";
        string later = $"Alma Park, Drew Wyatt's sister, repairs {item}.";
        await SaveInitialMessages(first, later);
        await using var host = FirstObservationHost("Alma Park", [
            ObserveName("Drew Wyatt"), ObserveName("Alma Park"),
            ObserveFact("Drew Wyatt | sister | Alma Park", first),
            ObserveFact("Alma Park | draws | portraits", first)
        ], later, repaired: item);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var intro = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(intro, Scope.OwnerId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await save.PersistAsync(await stage.ExtractAsync([second], ExtractionTypes.All, Scope), Scope.OwnerId);
        var link = (await store.FindByTripleAsync("Drew Wyatt", "sister", "Alma Park", Scope))!;
        var action = (await store.FindByTripleAsync("Alma Park", "repairs", item, Scope))!;

        async Task<string[]> Ask(string request, bool verify, int slots = 2, bool ranked = false, bool complete = true)
        {
            await using var view = host.CreateAsyncScope();
            var recall = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = request, Question = request,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verify,
                    VerifyReviewedPersonActions = true, CompleteRankedPersonPair = complete,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
            return recall.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }

        string[] pair = [link.FactId, action.FactId];
        (await Ask("What does Drew Wyatt's sister repair?", true)).Should().BeEquivalentTo(pair);
        (await Ask(question, false)).Should().BeEmpty();
        string[] expected = !supported ? [] : direct ? [action.FactId] : pair;
        (await Ask(question, true)).Should().BeEquivalentTo(expected);
        if (!supported || direct) return;
        (await Ask(question, true, slots: 1)).Should().BeEmpty();
        if (item != "radios")
        {
            var other = (await store.FindByTripleAsync("Alma Park", "draws", "portraits", Scope))!;
            var existing = new[] { other.FactId, action.FactId };
            (await Ask(question, true, ranked: true, complete: false)).Should().BeEquivalentTo(existing);
            (await Ask("Which cameras does Drew Wyatt's sister repair?", true, ranked: true))
                .Should().BeEquivalentTo(existing);
        }
        (await Ask(question, true, ranked: true)).Should().BeEquivalentTo(pair);
    }

    [Theory]
    [InlineData("Which equipment does Drew Wyatt's sister repair?")]
    [InlineData("Which radios does Drew Wyatt's sister repair?")]
    [InlineData("What has the sister of Drew Wyatt been repairing?")]
    [InlineData("Tell me about Drew Wyatt’s sister and repairs.")]
    [InlineData("What does Drew Wyatt's sister fix?")]
    [InlineData("What does Drew Wyatt's sister draw?")]
    [InlineData("What does Drew Wyatt's sister repair?")]
    public async Task Unranked_role_does_not_admit_a_pending_namesake_activity(string question)
    {
        const string first = "Drew Wyatt's sister Alma Park draws portraits.";
        const string later = "A different Alma Park repairs radios.";
        await SaveInitialMessages(first, later);
        await using var host = FirstObservationHost("Alma Park", [
            ObserveName("Drew Wyatt"), ObserveName("Alma Park"),
            ObserveFact("Drew Wyatt | sister | Alma Park", first),
            ObserveFact("Alma Park | draws | portraits", first)
        ], later);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var intro = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(intro, Scope.OwnerId);
        var second = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var other = await stage.ExtractAsync([second], ExtractionTypes.All, Scope);
        await save.PersistAsync(other, Scope.OwnerId);
        var decision = other.IdentityPlans.Single(p => p.Decision.Observation.Name == "Alma Park").Decision;
        (await StoredDecisions()).Single(d => d.DecisionId == decision.DecisionId).Status.Should().Be(IdentityDecisionKind.Pending);
        var original = (await store.FindByTripleAsync("Alma Park", "draws", "portraits", Scope))!;
        var unrelated = (await store.FindByTripleAsync("Alma Park", "repairs", "radios", Scope))!;

        async Task<RecallResult> Ask(bool verify, int slots = 2)
        {
            await using var read = host.CreateAsyncScope();
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question,
                QueryEmbedding = [0, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verify,
                    VerifyReviewedPersonActions = true, CompleteRankedPersonPair = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
        }

        // Without live proof, the typed and embedded questions leave the two
        // activities in their original order, without the relationship.
        var off = await Ask(false);
        if (!question.StartsWith("What does", StringComparison.Ordinal))
            off.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([original.FactId, unrelated.FactId]);
        var result = await Ask(true);
        var facts = result.Context.RelevantFacts.Items;
        facts.Should().NotContain(f => f.FactId == unrelated.FactId);
        facts.Should().Contain(f => f.FactId == original.FactId);
        MemoryContextFormatter.FormatRecallResult(result).Should().Contain("portraits").And.NotContain("radios");
        (await Ask(true, 3)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == unrelated.FactId);

        // A separate supported person stays eligible in the same ranked
        // section. Removing a pending activity must not remove its neighbours.
        if (question.StartsWith("Which equipment", StringComparison.Ordinal))
        {
            const string text = "Cleo Fry restores furniture.";
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.content=$text", new { text }));
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new ExtractedEntity { Name = "Cleo Fry", Type = "PERSON", Confidence = 1 }],
                Facts = [new ExtractedFact
                {
                    Subject = "Cleo Fry", Predicate = "restores", Object = "furniture", Confidence = 1,
                    SourceQuoteStart = 0, SourceQuoteEnd = text.Length
                }]
            }, content: text);
            var neighbour = (await store.FindByTripleAsync("Cleo Fry", "restores", "furniture", Scope))!;
            var wide = await Ask(true, 4);
            wide.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == neighbour.FactId)
                .And.NotContain(f => f.FactId == unrelated.FactId);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
            (await Ask(true)).Context.RelevantFacts.Items.Should().BeEmpty();
        }
    }
}
