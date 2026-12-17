using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Fact]
    public async Task Selecting_after_a_separate_introduction_checks_both_automatic_activities()
    {
        const string actor = "Dana West", source = "Alba Hart";
        const string first = "Dana West is Alba Hart's sister.";
        const string later = "Dana West, Alba Hart's sister, repairs radios.";
        const string last = "Dana West, Alba Hart's sister, paints murals.";
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$last,
                conversation_id:c.id, session_id:'scenario', timestamp:datetime()})
            """, new { last }));
        List<object> intro = [ObserveName(source), ObserveName(actor), ObserveFact($"{source} | sister | {actor}", first)];
        await using var host = FirstObservationHost(actor, intro, later, "declaration",
            third: [ObserveName(actor), ObserveFact($"{actor} | paints | murals", last)]);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        foreach (var turn in new[] { InitialTurn(first),
            InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) },
            InitialTurn(last) with { MessageId = "turn-3", TimestampUtc = DateTimeOffset.UtcNow } })
            await save.PersistAsync(await stage.ExtractAsync([turn], ExtractionTypes.All, Scope), Scope.OwnerId);
        var target = (await store.GetPersonIdentitiesAsync(10, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var role = (await store.FindByTripleAsync(source, "sister", actor, Scope))!;
        var repair = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        var paint = (await store.FindByTripleAsync(actor, "paints", "murals", Scope))!;
        // The distractor ranks second for either axis. Flip only the first
        // hit between the answer and the relationship, keeping two slots.
        await store.UpsertAsync(paint with { Embedding = [1, 1, 0, 0] });
        var filings = await store.GetPersonDetailsAsync([target], [], 8, Scope);
        filings.Select(f => f.FactId).Should().BeEquivalentTo([role.FactId, repair.FactId, paint.FactId]);
        (await StoredDecisions()).Count(d => d.ConfirmedEntityId == target && d.LatestReview is null &&
            d.Diagnostics.Contains("person_qualified_by_family_declaration")).Should().Be(2);

        await using var withoutDeclarations = FirstObservationHost(actor, intro, later);
        async Task<RecallResult> Ask(bool direct, bool broad = false, bool missingAnswer = false, bool enabled = true,
            bool declarations = true, bool rankedOnly = false)
        {
            await using var read = (declarations ? host : withoutDeclarations).CreateAsyncScope();
            var question = $"What does {(direct ? actor : source + "'s sister")} {(broad ? "do" : "repair")}?";
            return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = question, Question = question,
                QueryEmbedding = broad ? [] : missingAnswer ? [1, 0, 0, 0] : [0, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = !rankedOnly, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                    CompleteRankedPersonPair = enabled, PrioritizeVerifiedPersonAction = enabled,
                    ValidTime = ValidTimeMode.Current, MaxFacts = broad ? 3 : 2, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxRelationships = 0, MaxEntities = 0,
                    MaxTraces = 0, MaxPreferences = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
        }
        var whole = await Ask(false, broad: true);
        whole.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([role.FactId, repair.FactId, paint.FactId]);
        (await Ask(false, rankedOnly: true)).Context.RelevantFacts.Items.Select(f => f.FactId)
            .Should().Equal(repair.FactId, paint.FactId);
        (await Ask(false, missingAnswer: true, rankedOnly: true)).Context.RelevantFacts.Items.Select(f => f.FactId)
            .Should().Equal(role.FactId, paint.FactId);
        bool Selected(RecallResult result, bool direct)
        {
            var facts = result.Context.RelevantFacts.Items;
            string prompt = MemoryContextFormatter.FormatRecallResult(result);
            return facts.Any(f => f.FactId == repair.FactId) && !facts.Any(f => f.FactId == paint.FactId) &&
                prompt.Contains("radios") && !prompt.Contains("murals") &&
                (direct || facts.Any(f => f.FactId == role.FactId) && prompt.Contains(source));
        }
        async Task<(bool Name, bool Role, bool AddAnswer, bool UseRole)> Results(bool enabled = true,
            bool declarations = true, bool withdrawn = false)
        {
            async Task<bool> Answer(bool direct, bool missing)
            {
                var result = await Ask(direct, missingAnswer: missing, enabled: enabled, declarations: declarations);
                if (withdrawn) MemoryContextFormatter.FormatRecallResult(result).Should().NotContain("radios");
                return Selected(result, direct);
            }
            return (await Answer(true, false), await Answer(false, false), await Answer(true, true), await Answer(false, true));
        }
        (await Results(enabled: false)).Should().Be((false, false, false, false));
        (await Results(declarations: false)).Should().Be((false, false, false, false));
        (await Results()).Should().Be((true, true, true, true));
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'
            """));
        (await Results()).Should().Be((false, false, false, false));
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (m:Message {id:'turn-2'}), (n:Message {id:'turn-3'})
            SET n.content=$last, m.content='Withdrawn.'
            """, new { last }));
        (await Results(withdrawn: true)).Should().Be((false, false, false, false));
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("inverse")]
    [InlineData("role-first")]
    [InlineData("off")]
    [InlineData("denied")]
    [InlineData("uncertain")]
    [InlineData("quoted")]
    [InlineData("reversed")]
    [InlineData("actor-only")]
    [InlineData("extra")]
    [InlineData("new-person")]
    [InlineData("another-holder")]
    [InlineData("partial")]
    [InlineData("withdrawn")]
    [InlineData("edited")]
    [InlineData("competitor")]
    [InlineData("alias")]
    [InlineData("organization")]
    [InlineData("foreign")]
    [InlineData("reordered")]
    [InlineData("broad")]
    [InlineData("hedge")]
    [InlineData("hedge-source")]
    [InlineData("retry-live")]
    [InlineData("retry-stale")]
    [InlineData("retry-role")]
    [InlineData("retry-altered")]
    [InlineData("retry-deleted")]
    [InlineData("reference-direct")]
    [InlineData("reference-ranked")]
    [InlineData("reference-graph")]
    [InlineData("reference-pair")]
    [InlineData("reference-broad")]
    [InlineData("reference-replay")]
    [InlineData("reference-retired-direct")]
    [InlineData("reference-retired-ranked")]
    [InlineData("reference-retired-graph")]
    [InlineData("reference-retired-pair")]
    [InlineData("reference-retired-broad")]
    [InlineData("reference-retired-replay")]
    public async Task A_family_declaration_without_an_activity_needs_two_original_endpoints(string mode)
    {
        string source = mode == "hedge-source" ? "Presumably Alba Hart" : "Alba Hart";
        string actor = mode == "hedge" ? "Probably Dana West" : "Dana West";
        string first = mode switch
        {
            "inverse" => $"The sister of {source} is {actor}.",
            "role-first" => $"{source}’s sister is {actor}.",
            "hedge-source" => $"{source}'s sister is {actor}.",
            "denied" => $"{actor} is not {source}'s sister.",
            "uncertain" => $"Maybe {actor} is {source}'s sister.",
            "quoted" => $"He said, “{actor} is {source}'s sister.”",
            "reversed" => $"{source} is {actor}'s sister.",
            "extra" => $"{actor} is {source}'s sister. That is a lie.",
            _ => $"{actor} is {source}'s sister."
        };
        string later = mode switch
        {
            "actor-only" => $"{actor} repairs radios.",
            "new-person" => $"Another {actor}, {source}'s sister, repairs radios.",
            "another-holder" => $"{actor}, a sister of {source}, repairs radios.",
            "inverse" => $"{source}'s sister {actor} repairs radios.",
            _ => $"{actor}, {source}'s sister, repairs radios."
        };
        await SaveInitialMessages(first, later);
        List<object> intro = [ObserveName(source), ObserveName(actor),
            ObserveFact($"{source} | sister | {actor}", mode == "partial" ? first[..^1] : first)];
        await using var host = FirstObservationHost(actor, intro, later, mode == "off" ? "baseline" : "declaration");
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var initial = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        initial.FilteredFacts.Should().ContainSingle();
        await save.PersistAsync(initial, Scope.OwnerId);
        var people = await store.GetPersonIdentitiesAsync(10, Scope);
        var target = people.Single(p => p.Surfaces.Contains(actor)).EntityId;
        var origin = people.Single(p => p.Surfaces.Contains(source)).EntityId;
        var relation = (await store.FindByTripleAsync(source, "sister", actor, Scope))!;
        foreach (var endpoint in new[] { target, origin })
            (await store.GetPersonDetailsAsync([endpoint], [], 8, Scope)).Should().ContainSingle(f => f.FactId == relation.FactId);
        var turn = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var next = await stage.ExtractAsync([turn], ExtractionTypes.All, Scope);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
        await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.DecisionId);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        var filed = (await store.GetPersonDetailsAsync([target], [], 8, Scope)).Any(f => f.FactId == current.FactId);
        if (mode is "off" or "denied" or "uncertain" or "quoted" or "reversed" or "actor-only" or "extra" or
            "new-person" or "another-holder" or "partial" or "hedge" or "hedge-source")
        {
            decision.ConfirmedEntityId.Should().NotBe(target);
            filed.Should().BeFalse();
            return;
        }

        decision.ConfirmedEntityId.Should().Be(target);
        decision.Diagnostics.Should().Contain("person_qualified_by_family_declaration");
        decision.ContextualEvidence!.Citations.Select(c => c.Quote).Should().Equal(later, first);
        filed.Should().BeTrue();
        if (mode.StartsWith("retry-", StringComparison.Ordinal))
        {
            if (mode == "retry-live")
            {
                var result = await save.PersistAsync(next, Scope.OwnerId);
                result.Outcomes.Where(o => o.Stage == IngestionStage.Persistence)
                    .Should().ContainSingle(o => o.PersistedId == current.FactId && o.Effect == MemoryWriteEffect.AlreadyStored);
                return;
            }
            if (mode == "retry-role") (await store.InvalidateAsync(relation.FactId, Scope)).Should().BeTrue();
            if (mode == "retry-stale") (await store.InvalidateAsync(current.FactId, Scope)).Should().BeTrue();
            if (mode == "retry-deleted") (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
            var input = mode == "retry-role" ? initial : next;
            if (mode == "retry-altered")
            {
                var changed = next.FilteredFacts.Single() with { Object = "ovens" };
                input = next with { RawFacts = [changed], FilteredFacts = [changed], RawEntities = [], IdentityPlans = [] };
            }
            Func<Task> replay = () => save.PersistAsync(input, Scope.OwnerId);
            await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            if (mode == "retry-role") (await store.GetByIdAsync(relation.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
            if (mode == "retry-stale") (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
            if (mode == "retry-deleted") (await store.FindByTripleAsync(actor, "repairs", "radios", Scope)).Should().BeNull();
            return;
        }
        await using var read = host.CreateAsyncScope();
        var memory = read.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<Fact[]> Ask(bool direct, bool ranked, bool broad = false)
        {
            string person = direct ? actor : $"{source}'s sister";
            string question = broad ? $"What does {person} do?" : $"What does {person} repair?";
            var result = await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = question, Question = question,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, CompleteRankedPersonPair = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = broad ? 3 : 2, MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0,
                    MaxRecentMessages = 0, MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0,
                    EventDetails = false, MinSimilarityScore = 0
                }
            });
            return result.Context.RelevantFacts.Items.ToArray();
        }
        foreach (bool ranked in new[] { false, true })
        {
            (await Ask(true, ranked)).Should().ContainSingle(f => f.FactId == current.FactId);
            (await Ask(false, ranked)).Select(f => f.FactId).Should().BeEquivalentTo([relation.FactId, current.FactId]);
        }
        if (mode is "ordinary" or "inverse" or "role-first") return;
        if (mode.StartsWith("reference-", StringComparison.Ordinal))
        {
            var other = next.IdentityPlans.Single(p => p.Decision.Observation.Name == source).Decision;
            other.ConfirmedEntityId.Should().Be(origin);
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = other.DecisionId, OperationId = "withdraw-reference", ExpectedVersion = other.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The later source was a namesake."
            }, Scope.OwnerId);
            if (mode.StartsWith("reference-retired-", StringComparison.Ordinal))
            {
                await RetireReferenceObservation(other);
                mode = mode.Replace("retired-", "", StringComparison.Ordinal);
            }
            (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().BeNull();
            (await store.GetByIdAsync(relation.FactId))!.InvalidatedAtUtc.Should().BeNull();
            (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
            if (mode == "reference-replay")
            {
                Func<Task> replay = () => save.PersistAsync(next, Scope.OwnerId);
                await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            }
            else
                (await Ask(mode is "reference-direct" or "reference-ranked", mode is "reference-ranked" or "reference-pair",
                    mode == "reference-broad")).Should().NotContain(f => f.FactId == current.FactId);
            return;
        }
        if (mode == "broad")
        {
            (await Ask(false, false, true)).Select(f => f.FactId).Should().BeEquivalentTo([relation.FactId, current.FactId]);
            return;
        }
        if (mode == "withdrawn") (await store.InvalidateAsync(relation.FactId, Scope)).Should().BeTrue();
        else if (mode == "competitor")
            await store.UpsertAsync(new Fact
            {
                FactId = "alternative", OwnerId = Scope.OwnerId, Subject = source, Predicate = "sister",
                Object = "Lina Fox", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
            });
        else if (mode is "alias" or "organization")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'rival',owner_id:$owner,type:$type,name:'Another Name',aliases:[$source],
                    canonical_name:'another name',created_at:datetime(),confidence:1.0})
                """, new { owner = Scope.OwnerId, source, type = mode == "alias" ? "PERSON" : "ORGANIZATION" }));
        else
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "edited" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'",
                "reordered" => "MATCH (m:Message {id:'turn-1'}) SET m.timestamp=datetime()",
                "foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'another',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                    """,
                _ => throw new InvalidOperationException()
            }));
        foreach (bool direct in new[] { true, false })
        foreach (bool ranked in new[] { true, false })
            (await Ask(direct, ranked)).Should().NotContain(f => f.FactId == current.FactId);
    }

    // Revocation materializes a namesake. Its existence alone can mask a
    // missing dependency on the decision. Retire only that observation.
    private async Task RetireReferenceObservation(IdentityDecision reference)
    {
        var retired = await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            var result = await runner.RunAsync("""
                MATCH (e:Entity {owner_id:$owner, id:$id})
                WHERE e.invalidated_at IS NULL
                SET e.invalidated_at=datetime()
                RETURN count(e) AS retired
                """, new { owner = Scope.OwnerId, id = reference.Observation.EntityId });
            return (long)(await result.SingleAsync())["retired"];
        });
        retired.Should().Be(1);
    }
}
