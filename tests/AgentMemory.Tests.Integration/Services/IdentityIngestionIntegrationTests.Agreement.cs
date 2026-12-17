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
    [InlineData(false, "ordinary")]
    [InlineData(true, "ordinary")]
    [InlineData(false, "off")]
    [InlineData(true, "off")]
    [InlineData(false, "same")]
    [InlineData(true, "same")]
    [InlineData(false, "declined")]
    [InlineData(true, "failed")]
    [InlineData(false, "bare")]
    [InlineData(true, "denial")]
    [InlineData(false, "wrong")]
    [InlineData(true, "invalid")]
    [InlineData(false, "foreign")]
    [InlineData(true, "edited")]
    [InlineData(false, "partial")]
    [InlineData(true, "changed")]
    [InlineData(false, "overlap-off")]
    [InlineData(false, "overlap")]
    [InlineData(false, "excerpt")]
    [InlineData(true, "different")]
    [InlineData(true, "existing")]
    [InlineData(true, "existing-off")]
    [InlineData(false, "live-edit")]
    [InlineData(true, "live-edit")]
    [InlineData(false, "live-current")]
    [InlineData(true, "live-foreign")]
    [InlineData(false, "live-speaker")]
    [InlineData(false, "live-invalid")]
    [InlineData(true, "live-off")]
    [InlineData(true, "live-offset")]
    [InlineData(false, "live-unrelated")]
    [InlineData(true, "live-long")]
    [InlineData(true, "pair")]
    [InlineData(false, "pair")]
    [InlineData(true, "pair-off")]
    [InlineData(false, "pair-invalid")]
    [InlineData(false, "pair-unrelated")]
    [InlineData(true, "pair-namesake")]
    [InlineData(true, "pair-conflict")]
    [InlineData(false, "pair-budget")]
    public async Task Contextual_agreement_preserves_independent_evidence(bool inverse, string mode)
    {
        string anchor = inverse ? "Lee Moore" : "Joan Heath";
        bool overlap = mode is "overlap" or "overlap-off";
        string actor = overlap ? "Rose Bush" : inverse ? "Jamie Banks" : "Seth Miller";
        string role = overlap ? "niece" : inverse ? "sister" : "nephew";
        string action = overlap ? "trims" : "repairs", value = overlap ? "rose bush" : "radios";
        if (mode == "live-long") value = "old portable radios";
        string first = $"{anchor}'s {role} {actor} draws portraits.";
        string later = mode switch
        {
            "bare" => $"{actor} repairs radios.",
            "live-long" => $"{actor}, the {role} of {anchor}, repairs {value}.",
            "overlap" or "overlap-off" => $"{actor}, {anchor}'s {role}, {action} {value}.",
            "denial" => $"{actor}, {anchor}'s {role}, never repairs radios.",
            "wrong" => $"{actor} knows that Eva Scott repairs radios.",
            _ => inverse ? $"{actor}, the {role} of {anchor}, repairs radios." :
                $"{actor}, {anchor}'s {role}, repairs radios."
        };
        bool contextual = mode != "ordinary";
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
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | {action} | {value}", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        bool asked = false, offered = false, both = false, chose = false;
        string? personId = null;
        var judge = Substitute.For<IIdentityAdjudicator>();
        judge.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                const string unsure = "{\"decision\":\"uncertain\",\"evidence\":[]}";
                using var data = JsonDocument.Parse(call.Arg<IdentityAdjudicationRequest>().DataJson);
                var root = data.RootElement;
                if (personId is null || !root.TryGetProperty("mention", out var mention) ||
                    mention.GetProperty("Name").GetString() != actor) return unsure;
                asked = true;
                var named = root.GetProperty("candidates").EnumerateArray().Where(x =>
                    x.GetProperty("Name").GetString() == actor).ToArray();
                if (named is not [var person] || person.GetProperty("id").GetString() != personId) return unsure;
                offered = true;
                bool Has(string id, string text) => root.GetProperty("sources").EnumerateArray().Any(s =>
                    s.GetProperty("SourceId").GetString() == id && s.GetProperty("Text").GetString() == text);
                both = Has("turn-1", first) && Has("turn-2", later) &&
                    person.GetProperty("sourceIds").EnumerateArray().Any(s => s.GetString() == "turn-1");
                if (!both) return unsure;
                if (mode == "failed") throw new InvalidOperationException("Unavailable.");
                if (mode == "declined") return unsure;
                chose = true;
                var prior = new { sourceId = "turn-1", quote = mode == "excerpt" ? first[..^1] : first };
                var current = new { sourceId = "turn-2", quote = later };
                var quotes = mode == "partial" ? new[] { current } : inverse ? [current, prior] : [prior, current];
                return JsonSerializer.Serialize(new { decision = mode == "different" ? "different" : "same",
                    candidateId = personId, evidence = quotes });
            });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            adjudicator: contextual ? judge : null, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.DeferUncertainPersonReferences = true;
                o.PreservePriorFactOnAgreement = mode is not ("off" or "overlap-off" or "existing-off");
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var initial = (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        var next = await stage.ExtractAsync([InitialTurn(later) with { MessageId = "turn-2",
            TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        if (mode is "existing" or "existing-off")
            await store.UpsertAsync(new Fact
            {
                FactId = "earlier", OwnerId = Scope.OwnerId, Subject = actor, Predicate = action, Object = value,
                Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
            });
        if (mode == "invalid") (await store.InvalidateAsync(initial.FactId, Scope)).Should().BeTrue();
        if (mode == "foreign") await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (m:Message {id:'turn-1'}) CREATE (:Conversation {id:'foreign',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
            """));
        await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        var current = (await store.FindByTripleAsync(actor, action, value, Scope))!;
        var verified = decision.Diagnostics.Contains("person_qualified_by_fact");
        if (mode is "wrong" or "denial" or "failed" or "declined")
        {
            chose.Should().BeFalse();
            decision.ConfirmedEntityId.Should().BeNull();
            verified.Should().BeFalse();
            return;
        }
        if (mode == "different")
        {
            chose.Should().BeTrue();
            decision.ConfirmedEntityId.Should().BeNull();
            verified.Should().BeFalse();
            return;
        }
        if (contextual)
        {
            (asked, offered, both, chose).Should().Be((true, true, true, true));
            proposed.Decision.ConfirmedEntityId.Should().Be(personId);
            proposed.Decision.Diagnostics.Should().Contain("contextual_candidate_sources_hydrated");
            decision.ContextualEvidence.Should().BeEquivalentTo(proposed.Decision.ContextualEvidence,
                options => options.WithStrictOrdering());
        }
        else proposed.Decision.Status.Should().Be(IdentityDecisionKind.Pending);
        if (mode is "existing" or "existing-off")
        {
            current.FactId.Should().Be("earlier");
            decision.ConfirmedEntityId.Should().Be(personId);
            verified.Should().BeFalse();
            return;
        }
        if (overlap)
        {
            // Same-value triples are dropped by FactPreparation. That leaves no action to qualify.
            current.Should().BeNull();
            decision.ConfirmedEntityId.Should().Be(personId);
            verified.Should().BeFalse();
            return;
        }
        if (mode is "bare" or "invalid" or "foreign" or "partial" or "excerpt")
        {
            verified.Should().BeFalse();
            return;
        }
        decision.ConfirmedEntityId.Should().Be(personId);
        (await store.GetPersonDetailsAsync([personId], [], 8, Scope)).Should().Contain(f => f.FactId == current.FactId);
        await using var reader = host.CreateAsyncScope();
        var memory = reader.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool through, bool ranked, string verb = "repair", int slots = 3)
        {
            string target = through ? $"{anchor}'s {role}" : actor;
            string q = $"What does {target} {verb}?";
            return await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "clean", Query = q, Question = q,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current, MaxFacts = slots,
                    CompleteRankedPersonPair = mode.StartsWith("pair", StringComparison.Ordinal) && mode != "pair-off",
                    VerifyPersonActionSources = mode != "live-off" && (mode.StartsWith("live-", StringComparison.Ordinal) ||
                        mode.StartsWith("pair", StringComparison.Ordinal)),
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0,
                    MaxEntities = 0, MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false,
                    MinSimilarityScore = 0
                }
            });
        }
        bool Delivered(RecallResult result, bool through = true)
        {
            var facts = result.Context.RelevantFacts.Items;
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            return facts.Any(f => f.FactId == current.FactId) && prompt.Contains("radios") &&
                (!through || facts.Any(f => f.FactId == relation.FactId) && prompt.Contains(actor));
        }
        var direct = Delivered(await Ask(false, false), false);
        var graph = Delivered(await Ask(true, false));
        var searched = Delivered(await Ask(true, true));
        var group = Delivered(await Ask(true, false, "do"));
        if (mode == "live-long")
        {
            verified.Should().BeFalse();
            (direct, graph).Should().Be((true, true));
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
            (Delivered(await Ask(false, false), false), Delivered(await Ask(true, false)),
                Delivered(await Ask(false, true), false)).Should().Be((false, false, false));
            return;
        }
        if (mode == "off")
        {
            (verified, direct, graph, searched, group).Should().Be((false, true, true, false, false));
            return;
        }
        (verified, direct, graph, searched, group).Should().Be((true, true, true, true, true),
            $"status {proposed.Decision.Status} v{proposed.Decision.Version}, {string.Join(", ", proposed.Decision.Diagnostics)}, " +
            $"{proposed.ExpectedCandidates.Count} candidates, {proposed.Decision.Context.Sources.Count} statements");
        Delivered(await Ask(false, true), false).Should().BeTrue();
        Delivered(await Ask(true, false, slots: 2)).Should().BeTrue();
        var proof = JsonDocument.Parse(decision.EvidenceJson).RootElement.GetProperty("priorAction");
        proof.GetProperty("FactId").GetString().Should().Be(initial.FactId);
        proof.GetProperty("Introduction").GetProperty("FactId").GetString().Should().Be(relation.FactId);
        if (mode.StartsWith("pair", StringComparison.Ordinal))
        {
            if (mode == "pair-budget")
            {
                await using var small = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = 10 });
                await using var smallReader = small.CreateAsyncScope();
                memory = smallReader.ServiceProvider.GetRequiredService<IMemoryService>();
                var limited = await Ask(true, true, slots: 2);
                limited.Context.Truncated.Should().BeTrue();
                Delivered(limited).Should().BeFalse();
                return;
            }
            if (mode == "pair-namesake")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "CREATE (:Entity {id:'rival',owner_id:$owner,name:$actor,type:'PERSON'})",
                    new { owner = Scope.OwnerId, actor }));
            if (mode == "pair-conflict")
                await store.UpsertAsync(new Fact
                {
                    FactId = "rival", OwnerId = Scope.OwnerId, Subject = actor, Predicate = action,
                    Object = "lamps", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
                });
            if (mode == "pair-invalid")
                (await store.InvalidateAsync(initial.FactId, Scope)).Should().BeTrue();
            if (mode == "pair-unrelated")
            {
                await store.UpsertAsync(initial with { Embedding = [1, 0, 0, 0] });
                await store.UpsertAsync(new Fact
                {
                    FactId = "other", OwnerId = Scope.OwnerId, Subject = "Silver Market", Predicate = "sells",
                    Object = "books", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow,
                    Embedding = [0, 1, 0, 0]
                });
            }
            var one = await Ask(true, true, slots: 1);
            one.Context.RelevantFacts.Items.Count.Should().BeLessThanOrEqualTo(1);
            var two = await Ask(true, true, slots: 2);
            var shown = two.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
            if (mode is "pair-namesake" or "pair-conflict")
            {
                shown.Should().NotContain(relation.FactId);
                return;
            }
            if (mode == "pair-invalid")
            {
                shown.Should().NotContain(current.FactId);
                return;
            }
            if (mode == "pair-unrelated")
            {
                shown.Should().Contain("other");
                shown.Should().NotContain(relation.FactId);
                return;
            }
            if (mode == "pair-off")
            {
                shown.Should().BeEquivalentTo(new[] { current.FactId, initial.FactId });
                return;
            }
            Delivered(two).Should().BeTrue();
            shown.Should().BeEquivalentTo(new[] { current.FactId, relation.FactId });
            MemoryContextFormatter.FormatRecallResult(two).Should().NotContain("portraits");
            Delivered(await Ask(true, true)).Should().BeTrue();
            Delivered(await Ask(false, true, slots: 2), false).Should().BeTrue();
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
            MemoryContextFormatter.FormatRecallResult(await Ask(true, true, slots: 2)).Should().NotContain("radios");
            return;
        }
        if (mode.StartsWith("live-", StringComparison.Ordinal))
        {
            if (mode == "live-unrelated")
            {
                var other = await store.UpsertAsync(new Fact
                {
                    FactId = "shop", OwnerId = Scope.OwnerId, Subject = "Silver Market", Predicate = "sells",
                    Object = "books", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow,
                    Embedding = [0, 1, 0, 0]
                });
                (await Ask(false, true, slots: 6)).Context.RelevantFacts.Items.Should().Contain(f => f.FactId == other.FactId);
                return;
            }
            if (mode == "live-invalid") (await store.InvalidateAsync(initial.FactId, Scope)).Should().BeTrue();
            else if (mode == "live-offset")
                await store.UpsertAsync(relation with
                {
                    Metadata = new Dictionary<string, object>(relation.Metadata) { ["source_quote_start"] = 1 }
                });
            else await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "live-current" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
                "live-speaker" => "MATCH (m:Message {id:'turn-1'}) SET m.role='assistant'",
                "live-foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'foreign',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                    """,
                _ => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"
            }));
            static bool Exposed(RecallResult result) =>
                MemoryContextFormatter.FormatRecallResult(result).Contains("radios") ||
                result.Context.RelevantFacts.Items.Any(f => f.Object == "radios");
            var narrow = await Ask(true, false);
            var ranked = await Ask(true, true);
            var two = await Ask(true, true, slots: 2);
            var person = await Ask(false, false);
            var hit = await Ask(false, true);
            var grouped = await Ask(true, false, "do");
            if (mode == "live-off")
            {
                (Exposed(narrow), Exposed(two), Exposed(person), Exposed(hit)).Should().Be((true, true, true, true));
                return;
            }
            (Exposed(narrow), Exposed(ranked), Exposed(two), Exposed(person), Exposed(hit), Exposed(grouped))
                .Should().Be((false, false, false, false, false, false));
            if (mode == "live-current")
            {
                MemoryContextFormatter.FormatRecallResult(await Ask(false, true, "draw")).Should().Contain("portraits");
                narrow.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == relation.FactId,
                    "the role was added solely to explain the action that failed its source check");
            }
            return;
        }
        if (mode == "edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
        else if (mode == "changed") (await store.InvalidateAsync(initial.FactId, Scope)).Should().BeTrue();
        else
        {
            await save.PersistAsync(next, Scope.OwnerId);
            var replay = (await StoredDecisions()).Single(d => d.DecisionId == decision.DecisionId);
            replay.EvidenceJson.Should().Be(decision.EvidenceJson);
            Delivered(await Ask(true, true)).Should().BeTrue();
            return;
        }
        Func<Task> stale = () => save.PersistAsync(next, Scope.OwnerId);
        await stale.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
        Delivered(await Ask(true, false, "do")).Should().BeFalse();
    }
}
