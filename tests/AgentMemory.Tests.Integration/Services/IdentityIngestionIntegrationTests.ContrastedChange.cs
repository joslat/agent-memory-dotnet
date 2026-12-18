using System.Text.Json;
using System.Text.RegularExpressions;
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
    [InlineData("correction")]
    [InlineData("withdraw-contrast")]
    [InlineData("withdraw-label")]
    [InlineData("namesake")]
    [InlineData("addition")]
    [InlineData("uncertain")]
    [InlineData("wrong-object")]
    [InlineData("with-role")]
    [InlineData("directory-replace")]
    [InlineData("directory-mismatch")]
    [InlineData("other-role")]
    [InlineData("off")]
    [InlineData("strict-off")]
    [InlineData("interleaved")]
    [InlineData("declined")]
    [InlineData("edited-during-vote")]
    [InlineData("other-role-during-vote")]
    [InlineData("other-turn-during-vote")]
    public async Task A_contrasted_change_needs_the_original_actor_and_claim(string mode)
    {
        const string source = "Nella Voss", actor = "Orin Bellwick";
        const string first = "Orin Bellwick is Nella Voss’s brother.";
        bool directory = mode.StartsWith("directory-", StringComparison.Ordinal);
        string later = mode == "namesake" ? "A different person named Orin Bellwick grows red peppers." :
            "Orin Bellwick, Nella Voss’s brother, grows red peppers.";
        string amendment = mode switch
        {
            "addition" => "Orin Bellwick also grows yellow peppers.",
            "withdraw-label" => "Correction: Orin Bellwick grows yellow peppers instead of red peppers.",
            "uncertain" => "I’m not sure whether Orin Bellwick grows yellow peppers.",
            "wrong-object" or "directory-mismatch" => "I got that wrong. Orin Bellwick grows yellow peppers instead of green peppers.",
            "with-role" => "Scratch the red peppers. That same brother, Orin Bellwick, grows yellow peppers.",
            _ => "I got that wrong. Orin Bellwick grows yellow peppers instead of red peppers."
        };
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET c.session_id='scenario', a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            """));
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        int calls = 0;
        bool offered = false;
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply();
                if (++calls == 1) return Reply(ObserveName(source), ObserveName(actor),
                    ObserveFact($"{source} | brother | {actor}", first));
                if (calls == 2) return Reply(ObserveName(actor), ObserveFact($"{actor} | grows | red peppers", later));
                var match = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{actor} | grows | red peppers"));
                offered = match.Success;
                // Even a mistaken writer and a positive update vote cannot settle the subject.
                return Reply(ObserveName(actor), new
                {
                    op = !offered ? "add" : directory ? "replace" : "correct", id = offered ? match.Groups[1].Value : null,
                    kind = "fact", text = $"{actor} | grows | yellow peppers", quote = amendment
                });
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
        async Task IntroduceConflict(string kind)
        {
            string query = kind switch
            {
                "edited-during-vote" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
                "interleaved" or "other-turn-during-vote" => """
                    MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-2'})
                    CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'between', role:'assistant', content:'Understood.',
                        conversation_id:c.id, session_id:c.session_id, timestamp:a.timestamp+duration('PT5S')})
                    """,
                _ => """
                    MATCH (f:Fact {predicate:'brother'})
                    CREATE (:Fact {id:'alternative', owner_id:f.owner_id, subject:'Max Vine', predicate:'cousin',
                        predicate_key:'cousin', object:f.object, object_key:f.object_key, created_at:f.created_at})
                    """
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(query));
        }
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        int votes = 0;
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            votes++;
            if (mode.EndsWith("-during-vote", StringComparison.Ordinal)) await IntroduceConflict(mode);
            return (IReadOnlyDictionary<string, double>)call.Arg<MemoryUpdateRequest>().Pairs
                .ToDictionary(p => p.Key, _ => mode == "declined" && votes == 1 ? 0d : 1d);
        });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            vectors: vectors, hostContext: directory ? authority : null, configure: s =>
            {
                s.AddSingleton(judge);
                s.Configure<MemoryOptions>(o =>
                {
                    o.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
                    o.Extraction.RequireSameSubjectForWriterReplacements = true;
                    o.Extraction.DeferCorrectionsForPendingSubjects = true;
                    o.Extraction.RequireExplicitSubjectCorrections = mode != "strict-off";
                    o.Extraction.QualifyWriterReplacementsByRole = true;
                    o.Extraction.BitemporalChanges = true;
                });
                s.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = true;
                    o.ConfirmPeopleByPreviousRole = mode != "off";
                    if (directory) o.Policies["PERSON"] = o.Policies["PERSON"] with { IdentityProperties = ["employee"] };
                    o.DeferUncertainPersonReferences = true;
                    o.ObserveQuotedFamilyIntroductions = true;
                    o.ObserveQuotedFamilyDeclarations = true;
                });
            });
#pragma warning restore AMGATE001
        await using var write = host.CreateAsyncScope();
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var stage = write.ServiceProvider.GetRequiredService<IExtractionStage>();
        var save = write.ServiceProvider.GetRequiredService<IPersistenceStage>();
        Task<ExtractionStageResult> Read(int n, string text) => stage.ExtractAsync([InitialTurn(text) with
        {
            MessageId = $"turn-{n}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(n - 3)
        }], ExtractionTypes.All, Scope);
        await save.PersistAsync(await Read(1, first), Scope.OwnerId);
        var person = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var link = (await store.FindByTripleAsync(source, "brother", actor, Scope))!;
        async Task<bool> Joined(ExtractionStageResult turn)
        {
            var actorId = turn.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision.DecisionId;
            return (await StoredDecisions()).Single(d => d.DecisionId == actorId).ConfirmedEntityId == person;
        }
        async Task<bool> Filed(Fact fact) =>
            (await store.GetPersonDetailsAsync([person], [], 8, Scope)).Any(f => f.FactId == fact.FactId);
        async Task<RecallResult> Ask(bool related, bool chat = false, bool other = false, bool foreign = false)
        {
            string target = related ? $"{source}'s brother" : actor;
            string q = $"Which {(other ? "tomatoes" : "peppers")} does {target} grow?";
            await using var read = host.CreateAsyncScope();
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = foreign ? "elsewhere" : Scope.OwnerId, SessionId = chat ? "scenario" : "other",
                Query = q, Question = q, QueryEmbedding = chat ? [1, 0, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = foreign ? MemoryScope.For("elsewhere", false) : Scope, PersonDetails = true,
                    PersonActionOnly = true, IncludeRelatedActivities = true, ValidTime = ValidTimeMode.Current,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, OmitWithdrawnStatements = true,
                    MaxFacts = 3, MaxRelatedPersonFacts = 2, MaxRecentMessages = chat ? 4 : 0,
                    MaxRelevantMessages = chat ? 4 : 0, MinSimilarityScore = 0, EventDetails = false,
                    MaxEntities = 0, MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0
                }
            });
        }
        async Task CheckAnswer(Fact activity, string exclude)
        {
            foreach (bool related in new[] { false, true })
            {
                var result = await Ask(related);
                result.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == activity.FactId, "the requested activity must be current");
                if (related) result.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == link.FactId, "the role must accompany the answer");
                MemoryContextFormatter.FormatRecallResult(result).Should().Contain(activity.Object).And.NotContain(exclude);
                (await Ask(related, other: true)).Context.RelevantFacts.Items.Should().NotContain(f => f.Predicate == "grows");
            }
            var full = await Ask(true, chat: true);
            full.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == activity.FactId);
            // Keep the user's retraction in full. The earlier assertion must
            // disappear from every other location in the rendered prompt.
            string prompt = MemoryContextFormatter.FormatRecallResult(full);
            prompt.Should().Contain(activity.Object);
            if (activity.Object == "yellow peppers")
                prompt = prompt.Replace(amendment, string.Empty, StringComparison.Ordinal);
            prompt.Should().NotContain(exclude);
            foreach (var page in new[] { full.Context.RecentMessages.Items, full.Context.RelevantMessages.Items })
            {
                page.Should().Contain(m => m.MessageId == activity.SourceMessageIds.Single() && m.Content.Contains(activity.Object));
                page.Should().NotContain(m => m.Content.Contains(exclude) &&
                    (m.MessageId != "turn-3" || m.Content != amendment));
                if (activity.Object == "yellow peppers")
                    page.Single(m => m.MessageId == "turn-3").Content.Should().Be(amendment);
            }
            MemoryContextFormatter.FormatRecallResult(await Ask(true, chat: true, foreign: true)).Should()
                .NotContain(source).And.NotContain(actor).And.NotContain("peppers");
        }
        var second = await Read(2, later);
        await save.PersistAsync(second, Scope.OwnerId);
        var red = (await store.FindByTripleAsync(actor, "grows", "red peppers", Scope))!;
        (await Joined(second)).Should().Be(mode != "namesake", "identity of the returning subject");
        (await Filed(red)).Should().Be(mode != "namesake", "binding of the earlier activity");
        if (mode == "namesake") (await Ask(true)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == red.FactId);
        else if (mode is "correction" or "with-role") await CheckAnswer(red, "yellow peppers");
        if (mode == "interleaved") await IntroduceConflict(mode);

        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$text,
                conversation_id:c.id, session_id:c.session_id, timestamp:datetime(), embedding:[1.0,0.0,0.0,0.0]})
            """, new { text = amendment }));
        var third = await Read(3, amendment);
        if (mode == "other-role") await IntroduceConflict(mode);
        var changes = await save.PersistAsync(third, Scope.OwnerId);
        offered.Should().BeTrue();
        var yellow = (await store.FindByTripleAsync(actor, "grows", "yellow peppers", Scope))!;
        var original = (await store.GetByIdAsync(red.FactId))!;
        original.SourceMessageIds.Should().Equal("turn-2");
        var closed = changes.Outcomes.SelectMany(o => o.Closed).ToArray();
        if (mode is not ("correction" or "with-role" or "withdraw-contrast" or "withdraw-label"))
        {
            closed.Should().BeEmpty();
            original.InvalidatedAtUtc.Should().BeNull();
            if (directory)
            {
                (await Joined(third)).Should().BeTrue("the directory identifies the actor independently");
                third.FilteredFacts.Single().ReplacementIsCorrection.Should().BeFalse();
                return;
            }
            if (mode == "declined" || mode.EndsWith("-during-vote", StringComparison.Ordinal))
            {
                votes.Should().Be(1);
                if (mode == "declined")
                {
                    (await save.PersistAsync(third, Scope.OwnerId)).Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
                    votes.Should().Be(1);
                    var redirect = third.FilteredFacts.Single() with { ReplacesId = link.FactId };
                    Func<Task> change = () => save.PersistAsync(third with { RawFacts = [redirect], FilteredFacts = [redirect] }, Scope.OwnerId);
                    await change.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                    (await store.GetByIdAsync(red.FactId))!.InvalidatedAtUtc.Should().BeNull();
                }
                return;
            }
            (await Joined(third)).Should().BeFalse();
            (await Filed(yellow)).Should().BeFalse();
            (await Ask(true)).Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == yellow.FactId);
            return;
        }
        using var checks = new FluentAssertions.Execution.AssertionScope();
        (await Joined(third)).Should().BeTrue("identity of the correcting statement");
        (await Filed(yellow)).Should().BeTrue("binding of the replacement");
        closed.Should().Equal(red.FactId);
        original.InvalidatedAtUtc.Should().NotBeNull();
        original.ValidUntil.Should().BeNull("a correction is not a real-world change of effective date");
        await CheckAnswer(yellow, "red peppers");
        var messages = write.ServiceProvider.GetRequiredService<IMessageRepository>();
        if (mode is "withdraw-contrast" or "withdraw-label")
        {
            (await store.InvalidateAsync(yellow.FactId, Scope)).Should().BeTrue();
            var recalled = await Ask(true, chat: true);
            recalled.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == yellow.FactId || f.FactId == red.FactId);
            var prompt = MemoryContextFormatter.FormatRecallResult(recalled);
            prompt.Should().NotContain("yellow peppers").And.NotContain("red peppers");
            foreach (var page in new[] { recalled.Context.RecentMessages.Items, recalled.Context.RelevantMessages.Items })
            {
                page.Single(m => m.MessageId == "turn-1").Content.Should().Be(first);
                page.Single(m => m.MessageId == "turn-3").Content.Should()
                    .Be(amendment[..amendment.IndexOf(" grows ", StringComparison.Ordinal)] + " […]");
            }
            (await store.GetByIdAsync(red.FactId))!.InvalidatedAtUtc.Should().Be(original.InvalidatedAtUtc);
            (await store.GetByIdAsync(yellow.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        }
        (await messages.GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        (await messages.GetByIdAsync("turn-3"))!.Content.Should().Be(amendment);
    }
}
