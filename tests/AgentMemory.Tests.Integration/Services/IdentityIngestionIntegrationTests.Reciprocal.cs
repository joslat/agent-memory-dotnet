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
    [InlineData("daughter", "whose mother is Joan Heath", "right")]
    [InlineData("sister", "who has Joan Heath as a sister", "right")]
    [InlineData("mother", "who has a daughter named Joan Heath", "right")]
    [InlineData("cousin", "whose cousin is Joan Heath", "right")]
    [InlineData("aunt", "who has Joan Heath for a niece", "right")]
    [InlineData("daughter", "whose mother is Joan Heath", "off")]
    [InlineData("daughter", "whose daughter is Joan Heath", "wrong")]
    [InlineData("daughter", "whose mother is Lucy Rose", "wrong")]
    [InlineData("daughter", "whose mother is Joan Heath", "foreign")]
    [InlineData("daughter", "whose mother is Joan Heath", "edited")]
    [InlineData("daughter", "whose mother is Joan Heath", "missing")]
    [InlineData("daughter", "whose mother is Joan Heath", "competing")]
    [InlineData("daughter", "whose mother is Joan Heath", "same-name")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-edit")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-role")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-order")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-revoke")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-rival")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-namesake")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-anchor")]
    [InlineData("daughter", "whose mother is Joan Heath", "late-reverse")]
    [InlineData("daughter", "whose mother is Joan Heath", "reverse-conflict")]
    [InlineData("daughter", "whose mother is Joan Heath", "correction")]
    [InlineData("daughter", "whose mother is Joan Heath", "offset")]
    [InlineData("daughter", "whose mother is Joan Heath", "replay")]
    [InlineData("daughter", "whose mother might be Joan Heath", "wrong")]
    [InlineData("daughter", "whose mother is Joan Heath", "denied")]
    [InlineData("daughter", "whose mother is Joan Heath", "other-actor")]
    [InlineData("sister", "whose coworker is Joan Heath", "wrong")]
    [InlineData("sister", "who has Joan Heath as a sister", "late-edit")]
    public Task A_reciprocal_role_must_reach_the_same_original_person(string role, string description, string mode)
        => CheckReturningRole(role, description, mode, previous: false);

    [Theory]
    [InlineData("daughter", "That same daughter", "right")]
    [InlineData("sister", "The same sister", "right")]
    [InlineData("nephew", "the nephew I mentioned", "right")]
    [InlineData("cousin", "the cousin we discussed", "right")]
    [InlineData("daughter", "That same daughter", "off")]
    [InlineData("daughter", "That same daughter", "replay")]
    [InlineData("daughter", "That same daughter", "other-conversation")]
    [InlineData("daughter", "That same daughter", "eager-other")]
    [InlineData("daughter", "That same daughter", "different-session")]
    [InlineData("daughter", "That same daughter", "same-time")]
    [InlineData("daughter", "That same daughter", "long")]
    [InlineData("daughter", "That same daughter", "growing")]
    [InlineData("daughter", "That same daughter", "intervening")]
    [InlineData("daughter", "That same daughter", "competing")]
    [InlineData("daughter", "That same daughter", "second-source")]
    [InlineData("daughter", "That same daughter", "second-by-alias")]
    [InlineData("daughter", "That same daughter", "late-alias")]
    [InlineData("daughter", "That same daughter", "same-name")]
    [InlineData("daughter", "That same daughter", "missing")]
    [InlineData("daughter", "That same daughter", "edited")]
    [InlineData("daughter", "That same daughter", "offset")]
    [InlineData("daughter", "That same daughter", "foreign")]
    [InlineData("daughter", "That same daughter", "late-order")]
    [InlineData("daughter", "That same daughter", "late-edit")]
    [InlineData("daughter", "That same daughter", "late-move")]
    [InlineData("daughter", "That same daughter", "late-move-both")]
    [InlineData("daughter", "That same daughter", "late-session")]
    [InlineData("daughter", "That same daughter", "late-rival")]
    [InlineData("daughter", "That same daughter", "late-namesake")]
    [InlineData("daughter", "That same daughter", "late-anchor")]
    [InlineData("daughter", "That same daughter", "denied")]
    [InlineData("daughter", "That same daughter", "other-actor")]
    [InlineData("daughter", "That same mother", "wrong")]
    [InlineData("daughter", "A different daughter", "wrong")]
    [InlineData("daughter", "the daughter", "wrong")]
    [InlineData("daughter", "the daughter I might have mentioned", "wrong")]
    public Task An_explicit_previous_role_requires_the_same_conversation(string role, string description, string mode)
        => CheckReturningRole(role, description, mode, previous: true);

    [Theory]
    [InlineData("right")]
    [InlineData("replay")]
    [InlineData("off")]
    [InlineData("no-declaration")]
    [InlineData("different-session")]
    [InlineData("other-conversation")]
    [InlineData("eager-other")]
    [InlineData("same-time")]
    [InlineData("intervening")]
    [InlineData("competing")]
    [InlineData("second-source")]
    [InlineData("second-by-alias")]
    [InlineData("same-name")]
    [InlineData("missing")]
    [InlineData("edited")]
    [InlineData("offset")]
    [InlineData("foreign")]
    [InlineData("denied")]
    [InlineData("other-actor")]
    [InlineData("late-edit")]
    [InlineData("late-order")]
    [InlineData("late-move-both")]
    [InlineData("late-session")]
    [InlineData("late-rival")]
    [InlineData("late-namesake")]
    [InlineData("late-alias")]
    [InlineData("late-anchor")]
    [InlineData("late-insert")]
    [InlineData("late-role")]
    [InlineData("assistant")]
    [InlineData("late-delete")]
    [InlineData("late-withdrawn")]
    [InlineData("late-redirect")]
    [InlineData("correction-flag")]
    [InlineData("confirmed-operation")]
    public Task A_standalone_relationship_and_the_next_return_need_both_proofs(string mode)
        => CheckReturningRole("daughter", mode == "replay" ? "the daughter I mentioned" : "That same daughter",
            mode, previous: true, declaration: true);

    [Theory]
    [InlineData("uncle", "the uncle I just mentioned", "right", false)]
    [InlineData("aunt", "That aunt I mentioned", "replay", true)]
    [InlineData("sister", "That sister I just mentioned", "replay", false)]
    [InlineData("nephew", "that nephew I mentioned", "right", true)]
    [InlineData("uncle", "That uncle I just mentioned", "competing", true)]
    [InlineData("uncle", "That uncle I just mentioned", "same-name", false)]
    [InlineData("uncle", "that uncle I mentioned", "no-declaration", true)]
    [InlineData("aunt", "The aunt I just mentioned", "off", false)]
    [InlineData("aunt", "the aunt I just mentioned", "missing", true)]
    [InlineData("aunt", "the aunt I just mentioned", "other-conversation", false)]
    [InlineData("aunt", "the aunt I just mentioned", "foreign", true)]
    [InlineData("nephew", "The nephew I just mentioned", "assistant-introduction", true)]
    [InlineData("sister", "That sister I mentioned", "eager-other", false)]
    [InlineData("sister", "That sister I mentioned", "second-by-alias", false)]
    [InlineData("aunt", "the aunt I just mentioned", "late-withdrawn", false)]
    [InlineData("aunt", "the aunt I just mentioned", "late-rival", true)]
    [InlineData("aunt", "the aunt I just mentioned", "late-edit", true)]
    public Task A_named_relative_is_not_proof_of_uniqueness(string role, string description, string mode, bool named)
    {
        string article = role is "aunt" or "uncle" ? "an" : "a";
        string first = named ? $"Joan Heath has {article} {role} named Dana Page." :
            $"Dana Page is {article} {role} of Joan Heath.";
        return CheckReturningRole(role, description, mode, previous: true, declaration: true, introduction: first);
    }

    [Theory]
    [InlineData("That was Joan Heath's niece I just mentioned.", "right")]
    [InlineData("That is Joan Heath’s niece I mentioned earlier.", "right")]
    [InlineData("That's Joan Heath's niece I mentioned.", "right")]
    [InlineData("That was Joan Heath's niece I mentioned.", "late-revoke-source")]
    [InlineData("That was Joan Heath's niece I mentioned.", "late-insert")]
    [InlineData("That was Joan Heath's niece I mentioned.", "late-rival")]
    [InlineData("That was Joan Heath's niece I mentioned.", "second-by-alias")]
    [InlineData("That was Joan Heath's niece I mentioned.", "same-time")]
    [InlineData("That was Joan Heath's niece I mentioned.", "same-name")]
    [InlineData("That was Joan Heath's niece I mentioned.", "other-conversation")]
    [InlineData("That was Joan Heath's niece I mentioned.", "other-actor")]
    [InlineData("That was Joan Heath's niece I mentioned.", "correction-flag")]
    [InlineData("That was Joan Heath's niece I mentioned.", "off")]
    [InlineData("That was Joan Heath's niece I mentioned.", "foreign")]
    [InlineData("That was Joan Heath's aunt I mentioned.", "wrong-role")]
    [InlineData("That was Lily Winter's niece I mentioned.", "wrong-source")]
    [InlineData("That was Joan Heath's niece you mentioned.", "topic")]
    [InlineData("That was Joan Heath's niece I mentioned before lunch.", "topic")]
    [InlineData("That was not Joan Heath's niece I mentioned.", "topic")]
    public Task Recalling_a_named_relative_requires_the_same_live_declaration(string lead, string mode)
        => CheckReturningRole("niece", "", mode, previous: true, declaration: true, lead: lead);

    [Theory]
    [InlineData("Back to Joan Heath's niece.", "right")]
    [InlineData("Returning to Joan Heath’s niece.", "replay")]
    [InlineData("Back to Joan Heath's niece for a moment.", "right")]
    [InlineData("Back to Joan Heath’s niece.", "late-revoke-source")]
    [InlineData("Back to Joan Heath's niece.", "late-rival")]
    [InlineData("Back to Joan Heath's niece.", "late-withdrawn")]
    [InlineData("Back to Joan Heath's niece.", "late-insert")]
    [InlineData("Back to Joan Heath's niece.", "late-redirect")]
    [InlineData("Back to Joan Heath's niece.", "other-conversation")]
    [InlineData("Back to Joan Heath's niece.", "eager-other")]
    [InlineData("Back to Joan Heath's niece.", "assistant-introduction")]
    [InlineData("Back to Joan Heath's niece.", "same-time")]
    [InlineData("Back to Joan Heath's niece.", "late-session")]
    [InlineData("Back to Joan Heath's niece.", "late-move-both")]
    [InlineData("Back to Joan Heath's niece.", "different-session")]
    [InlineData("Back to Joan Heath's niece.", "intervening")]
    [InlineData("Back to Joan Heath's niece.", "off")]
    [InlineData("Back to Joan Heath's niece.", "no-declaration")]
    [InlineData("Back to Joan Heath's niece.", "correction-flag")]
    [InlineData("Back to Joan Heath's niece.", "confirmed-operation")]
    [InlineData("Back to Joan Heath's niece.", "foreign")]
    [InlineData("Back to Joan Heath's niece.", "edited")]
    [InlineData("Back to Joan Heath's niece.", "same-name")]
    [InlineData("Back to Joan Heath's niece.", "competing")]
    [InlineData("Back to Joan Heath's niece.", "denied")]
    [InlineData("Back to Joan Heath's niece.", "other-actor")]
    [InlineData("Back to Joan Heath's niece.", "second-by-alias")]
    [InlineData("Back to Joan Heath's aunt.", "wrong-role")]
    [InlineData("Back to Lily Winter's niece.", "wrong-source")]
    [InlineData("Back to the niece.", "bare")]
    [InlineData("Back to Joan Heath's niece?", "question")]
    [InlineData("Speaking of Joan Heath's niece.", "topic")]
    [InlineData("About Joan Heath's niece.", "topic")]
    public Task Resuming_a_named_relationship_needs_two_current_proofs(string lead, string mode)
        => CheckReturningRole("niece", "", mode, previous: true, declaration: true, lead: lead);

    private async Task CheckReturningRole(string role, string description, string mode, bool previous,
        bool declaration = false, string? introduction = null, string? lead = null)
    {
        const string anchor = "Joan Heath", actor = "Dana Page";
        string first = introduction ?? (declaration ? $"{actor} is {anchor}'s {role}." : $"{anchor}'s {role} {actor} draws portraits.");
        var modifier = mode switch { "denied" => "never ", "other-actor" => "says Sam Reed ", _ => "" };
        string later = lead is not null ? $"{lead} {actor} {modifier}repairs radios." :
            previous && char.IsUpper(description[0])
            ? $"{description}, {actor}, {modifier}repairs radios." : $"{actor}, {description}, {modifier}repairs radios.";
        await SaveInitialMessages(first, later);
        async Task Move() => await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (:Conversation {id:'conversation'})-[edge:HAS_MESSAGE]->(b:Message {id:'turn-2'})
            DELETE edge
            SET b.conversation_id='elsewhere'
            CREATE (:Conversation {id:'elsewhere', user_id:$owner, session_id:'scenario'})-[:HAS_MESSAGE]->(b)
            """, new { owner = Scope.OwnerId }));
        if (previous)
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'}) SET c.session_id='scenario'
                """));
        if (mode is "other-conversation" or "eager-other") await Move();
        if (mode == "different-session")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-2'}) SET m.session_id='another'"));
        if (mode == "same-time")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}) SET b.timestamp=a.timestamp"));
        async Task ExtendConversation(int offset) =>
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})
                UNWIND range(1,65) AS n
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'past-'+toString(n), content:'Old detail.',
                    role:'user', session_id:c.session_id, conversation_id:c.id, timestamp:datetime()-duration({minutes:$offset})})
                """, new { offset }));
        if (mode == "long") await ExtendConversation(8);
        async Task Intervene(string speaker) =>
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'between', content:'We met another family.',
                    role:$speaker, session_id:c.session_id, conversation_id:c.id, timestamp:datetime()-duration('PT90S')})
                """, new { speaker }));
        if (mode is "intervening" or "assistant") await Intervene(mode == "intervening" ? "user" : "assistant");
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        int writers = 0;
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                if (++writers == 1 && declaration)
                    return Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first)]);
                return writers == 1
                    ? Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first),
                        ObserveFact($"{actor} | draws | portraits", first)])
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | radios", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        var eager = Substitute.For<IIdentityAdjudicator>();
        await using var host = Host(conversationalPolicies: true, writerClient: client, adjudicator: mode == "eager-other" ? eager : null,
            fullNameMentions: true, vectors: vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ConfirmPeopleByReciprocalRole = !previous && mode != "off";
                o.ConfirmPeopleByPreviousRole = previous && mode != "off";
                o.ConfirmPeopleByFamilyDeclaration = declaration && mode != "no-declaration";
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        int judgements = 0;
        eager.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            judgements++;
            return JsonSerializer.Serialize(new
            {
                decision = "same", candidateId = personId, evidence = new[]
                {
                    new { sourceId = "turn-1", quote = first }, new { sourceId = "turn-2", quote = later }
                }
            });
        });
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var prior = declaration ? relation : (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        async Task CompetingAlias()
        {
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (a:Entity {id:$personId}) SET a.aliases=['Day Page']", new { personId }));
            await store.UpsertAsync(new Fact
            {
                FactId = "other-claim", OwnerId = Scope.OwnerId, Subject = "Lea Clay", Predicate = role,
                Object = "Day Page", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        }
        if (mode == "second-by-alias") await CompetingAlias();
        if (mode == "assistant-introduction")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.role='assistant'"));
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
        async Task Conflict() => await store.UpsertAsync(new Fact
        {
            FactId = "conflict", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "mother",
            Object = "Lucy Rose", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
        });
        if (mode == "reverse-conflict") await Conflict();
        if (mode == "second-source")
            await store.UpsertAsync(new Fact
            {
                FactId = "second", OwnerId = Scope.OwnerId, Subject = "Lea Clay", Predicate = role,
                Object = actor, Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        if (mode == "competing")
            await store.UpsertAsync(new Fact
            {
                FactId = "rival", OwnerId = Scope.OwnerId, Subject = anchor, Predicate = previous ? role : "son",
                Object = "Chris Hall", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        var next = await stage.ExtractAsync([InitialTurn(later) with { MessageId = "turn-2",
            TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        judgements.Should().Be(0);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        if (mode == "same-name")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other-person',owner_id:$owner,name:$actor,type:'PERSON'})
                """, new { owner = Scope.OwnerId, actor }));
        if (mode == "correction-flag")
        {
            var changed = next.FilteredFacts.Single() with { ReplacementIsCorrection = true };
            next = next with { RawFacts = [changed], FilteredFacts = [changed] };
        }
        if (mode == "confirmed-operation") next = next with { ConfirmedFactIds = [relation.FactId] };
        await save.PersistAsync(next, Scope.OwnerId);
        if (mode == "replay")
        {
            var retry = await save.PersistAsync(next, Scope.OwnerId);
            if (declaration)
                retry.Outcomes.Should().ContainSingle(o => o.Kind == MemoryItemKind.Fact && o.Effect == MemoryWriteEffect.AlreadyStored);
        }
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        var filed = (await store.GetPersonDetailsAsync([personId], [], 12, Scope)).Any(f => f.FactId == current.FactId);
        bool qualified = decision.Diagnostics.Contains("person_qualified_by_fact");
        if (mode is not ("right" or "correction" or "replay" or "long" or "growing") &&
            !mode.StartsWith("late-", StringComparison.Ordinal))
        {
            (decision.ConfirmedEntityId, filed, qualified).Should().Be(((string?)null, false, false));
            return;
        }
        (decision.ConfirmedEntityId, filed, qualified).Should().Be((personId, true, true));
        PersonQualifier.CitesBothStatements(decision).Should().BeTrue();
        if (declaration)
        {
            decision.Diagnostics.Should().Contain("person_qualified_by_family_declaration")
                .And.Contain("person_qualified_by_previous_role");
            decision.ContextualEvidence!.Citations.Select(c => c.Quote).Should().Equal(later, first);
            (await store.FindByTripleAsync(actor, "draws", "portraits", Scope)).Should().BeNull();
        }
        string spoken = previous ? role : description.Split(' ').Single(w => w is "mother" or "daughter" or "cousin" or "sister" or "niece");
        (await store.FindByTripleAsync(actor, spoken, anchor, Scope)).Should().BeNull();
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
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, CompleteRankedPersonPair = true,
                    VerifyReviewedPersonActions = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots,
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
        bool Exposed(RecallResult result) => MemoryContextFormatter.FormatRecallResult(result).Contains("radios");
        if (mode == "growing") await ExtendConversation(0);
        (Delivered(await Ask(false, true), false), Delivered(await Ask(true, false)),
            Delivered(await Ask(true, true)), Delivered(await Ask(true, true, slots: 2)),
            Delivered(await Ask(true, false, "do"))).Should().Be((true, true, true, true, true));
        if (mode == "late-insert") await Intervene("assistant");
        else if (mode == "late-delete") (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
        else if (mode == "late-withdrawn") (await store.InvalidateAsync(relation.FactId, Scope)).Should().BeTrue();
        else if (mode == "late-revoke-source")
        {
            var reference = next.IdentityPlans.Single(p => p.Decision.Observation.Name == anchor).Decision;
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = reference.DecisionId, OperationId = "withdraw-reference", ExpectedVersion = reference.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The later source was wrong."
            }, Scope.OwnerId);
            await RetireReferenceObservation(reference);
        }
        else if (mode == "late-redirect")
        {
            var change = next.FilteredFacts.Single() with { Object = "ovens" };
            Func<Task> retry = () => save.PersistAsync(next with { FilteredFacts = [change], RawFacts = [change] }, Scope.OwnerId);
            await retry.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            (await store.FindByTripleAsync(actor, "repairs", "ovens", Scope)).Should().BeNull();
            Delivered(await Ask(true, true)).Should().BeTrue();
            return;
        }
        else if (mode == "late-edit")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.content='Removed.'"));
        else if (mode == "late-role")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.predicate='son', f.predicate_key='son'", new { id = relation.FactId }));
        else if (mode == "late-alias") await CompetingAlias();
        else if (mode == "late-move") await Move();
        else if (mode == "late-move-both")
        {
            await Move();
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (:Conversation {id:'conversation'})-[edge:HAS_MESSAGE]->(a:Message {id:'turn-1'}),
                      (c:Conversation {id:'elsewhere'})
                DELETE edge
                SET a.conversation_id=c.id
                CREATE (c)-[:HAS_MESSAGE]->(a)
                """));
        }
        else if (mode == "late-session")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message)
                SET c.session_id='another', m.session_id='another'
                """));
        else if (mode == "late-order")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'turn-1'}) SET m.timestamp=datetime()-duration('PT10S')"));
        else if (mode == "late-revoke")
        {
            var source = next.IdentityPlans.Single(p => p.Decision.Observation.Name == anchor).Decision;
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = source.DecisionId, OperationId = "withdraw-reference", ExpectedVersion = source.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "A different person was named."
            }, Scope.OwnerId);
        }
        else if (mode is "late-namesake" or "late-anchor")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other-person',owner_id:$owner,name:$surface,type:'PERSON'})
                """, new { owner = Scope.OwnerId, surface = mode == "late-namesake" ? actor : anchor }));
        else if (mode == "late-reverse") await Conflict();
        else if (mode == "late-rival")
            await store.UpsertAsync(new Fact
            {
                FactId = "later-rival", OwnerId = Scope.OwnerId, Subject = anchor, Predicate = previous ? role : "son",
                Object = "Chris Hall", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        else if (mode == "correction")
        {
            var replacement = await store.UpsertAsync(new Fact
            {
                FactId = "replacement", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "repairs",
                Object = "lamps", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            (await store.SupersedeAsync(current.FactId, replacement.FactId, FactClosureReason.Correction, null, Scope))
                .Should().BeTrue();
        }
        else return;
        if (declaration)
        {
            Func<Task> retry = () => save.PersistAsync(next, Scope.OwnerId);
            await retry.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
        }
        (Exposed(await Ask(false, true)), Exposed(await Ask(true, false)), Exposed(await Ask(true, true)),
            Exposed(await Ask(true, true, slots: 2)), Exposed(await Ask(true, false, "do")))
            .Should().Be((false, false, false, false, false));
    }
}
