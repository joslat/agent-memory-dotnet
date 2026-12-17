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
    [InlineData(false, "both")]
    [InlineData(false, "anchor")]
    [InlineData(false, "actor")]
    [InlineData(false, "neither")]
    [InlineData(true, "both")]
    [InlineData(true, "anchor")]
    [InlineData(true, "actor")]
    [InlineData(true, "neither")]
    [InlineData(false, "both", false)]
    [InlineData(false, "anchor", false)]
    [InlineData(false, "actor", false)]
    [InlineData(false, "neither", false)]
    [InlineData(true, "both", false)]
    [InlineData(true, "anchor", false)]
    [InlineData(true, "actor", false)]
    [InlineData(true, "neither", false)]
    public Task First_observations_support_the_same_return_and_correction(bool description, string supplied, bool enabled = true)
        => CheckFirstObservation(description, supplied, enabled, relative: false);

    [Theory]
    [InlineData(true, "both")]
    [InlineData(true, "anchor")]
    [InlineData(true, "actor")]
    [InlineData(true, "neither")]
    [InlineData(false, "both")]
    [InlineData(false, "anchor")]
    [InlineData(false, "actor")]
    [InlineData(false, "neither")]
    public Task A_relative_clause_names_the_holder_in_either_word_order(bool description, string supplied)
        => CheckFirstObservation(description, supplied, enabled: true, relative: true);

    [Theory]
    [InlineData("sister", "both")]
    [InlineData("sister", "actor")]
    [InlineData("sister", "anchor")]
    [InlineData("sister", "neither")]
    [InlineData("aunt", "both")]
    [InlineData("aunt", "actor")]
    [InlineData("aunt", "anchor")]
    [InlineData("aunt", "neither")]
    [InlineData("aunt", "neither", false)]
    [InlineData("sister", "actor", false)]
    public Task An_indefinite_introduction_can_ground_a_later_definite_reference(string role, string supplied, bool enabled = true)
        => CheckFirstObservation(true, supplied, enabled, relative: false, introduced: role);

    private async Task CheckFirstObservation(bool description, string supplied, bool enabled, bool relative,
        string? introduced = null)
    {
        string anchor = description ? "Mira Stone" : "Finn Lake";
        string actor = description ? "Ivy Green" : "Tess Reed";
        string role = introduced ?? (description ? "sister" : "cousin");
        string first = description ? $"{actor}, the {role} of {anchor}, paints murals." :
            $"{anchor}'s {role} {actor} paints murals.";
        if (relative)
            first = description ? $"The {role} of {anchor} is {actor}, who paints murals." :
                $"{anchor}'s {role} is {actor}, who paints murals.";
        if (introduced is not null)
            first = $"{actor}, {(role == "aunt" ? "an" : "a")} {role} of {anchor}, paints murals.";
        string later = $"{actor}, {anchor}'s {role}, repairs radios.";
        await SaveInitialMessages(first, later);
        var ops = new List<object>();
        if (supplied is "both" or "anchor") ops.Add(ObserveName(anchor));
        if (supplied is "both" or "actor") ops.Add(ObserveName(actor));
        ops.Add(ObserveFact($"{anchor} | {role} | {actor}", first));
        ops.Add(ObserveFact($"{actor} | paints | murals", first));
        await using var host = FirstObservationHost(actor, ops, later, enabled ? "chain" : "baseline");
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var initial = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        initial.FilteredFacts.Should().HaveCount(2);
        initial.RawEntities.Should().HaveCount(ops.Count - 2);
        if (!enabled) initial.FamilyIntroduction.Should().BeNull();
        await save.PersistAsync(initial, Scope.OwnerId);
        var people = await store.GetPersonIdentitiesAsync(100, Scope);
        var origin = people.SingleOrDefault(p => p.Surfaces.Contains(anchor))?.EntityId;
        var target = people.SingleOrDefault(p => p.Surfaces.Contains(actor))?.EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var original = (await store.FindByTripleAsync(actor, "paints", "murals", Scope))!;
        async Task<bool> Filed(string? id, Fact fact) => id is not null &&
            (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Any(f => f.FactId == fact.FactId);
        var endpoints = (await Filed(origin, relation), await Filed(target, relation), await Filed(target, original));
        var turn = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var next = await stage.ExtractAsync([turn], ExtractionTypes.All, Scope);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
        await save.PersistAsync(next, Scope.OwnerId);
        var decision = (await StoredDecisions()).Single(d => d.DecisionId == proposed.DecisionId);
        var newest = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        await using var reread = host.CreateAsyncScope();
        var memory = reread.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool throughRole, string verb, bool chat = false)
        {
            string person = throughRole ? $"{anchor}'s {role}" : actor;
            string question = $"What does {person} {verb}?";
            return await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "elsewhere", Query = question, Question = question,
                QueryEmbedding = chat ? [1, 0, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, OmitWithdrawnStatements = true,
                    VerifyRankedPersonActions = true, IncludeRelatedActivities = true, ValidTime = ValidTimeMode.Current,
                    MaxFacts = 3, MaxRelatedPersonFacts = 2, MaxRelevantMessages = chat ? 4 : 0, MaxRecentMessages = chat ? 4 : 0,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false
                }
            });
        }
        var direct = await Ask(false, "repair");
        var related = await Ask(true, "repair");
        var whole = await Ask(true, "do");
        bool joined = decision.Status == IdentityDecisionKind.Confirmed && decision.ConfirmedEntityId == target;
        var outcome = (people.Count, endpoints, joined, await Filed(target, newest),
            direct.Context.RelevantFacts.Items.Any(f => f.FactId == newest.FactId),
            related.Context.RelevantFacts.Items.Any(f => f.FactId == newest.FactId));
        if (!enabled && supplied != "both" && (description || supplied != "anchor"))
        {
            // These are the individually observed losses from the previous implementation.
            bool hadActor = supplied == "actor";
            bool hadAnchor = supplied == "anchor";
            outcome.Should().Be((ops.Count - 2, (hadAnchor, hadActor, hadActor), false, false, !hadActor, false));
            return;
        }
        outcome.Should().Be((2, (true, true, true), true, true, true, true));
        origin.Should().NotBe(target);
        decision.ContextualEvidence!.Citations.Select(q => q.SourceId).Should().BeEquivalentTo(["turn-1", "turn-2"]);
        direct.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(newest.FactId);
        related.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([relation.FactId, newest.FactId]);
        whole.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo([relation.FactId, original.FactId, newest.FactId]);
        MemoryContextFormatter.FormatRecallResult(whole).Should().Contain(actor).And.Contain("murals").And.Contain("radios");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET c.session_id='scenario', a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$text,
                conversation_id:c.id, session_id:c.session_id, timestamp:datetime(), embedding:[1.0,0.0,0.0,0.0]})
            """, new { text = $"{actor} repairs lamps." }));
        var replacement = await store.UpsertAsync(new Fact
        {
            FactId = "replacement", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "repairs",
            Object = "lamps", Confidence = 1, SourceMessageIds = ["turn-3"], CreatedAtUtc = DateTimeOffset.UtcNow
        });
        (await store.SupersedeAsync(newest.FactId, replacement.FactId, FactClosureReason.Correction, null, Scope)).Should().BeTrue();
        foreach (bool throughRole in new[] { false, true })
        {
            var corrected = await Ask(throughRole, "repair", true);
            foreach (var section in new[] { corrected.Context.RecentMessages, corrected.Context.RelevantMessages })
            {
                section.Items.Single(m => m.MessageId == "turn-1").Content.Should().Be(first);
                section.Items.Single(m => m.MessageId == "turn-2").Content.Should().NotContain("radios");
                section.Items.Single(m => m.MessageId == "turn-3").Content.Should().Contain("lamps");
            }
            MemoryContextFormatter.FormatRecallResult(corrected).Should().Contain("lamps").And.Contain("murals").And.NotContain("radios");
            corrected.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == newest.FactId);
        }
        (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        (await Filed(target, original)).Should().BeTrue();
    }

    [Theory]
    [InlineData("new", 2)]
    [InlineData("reverse", 2)]
    [InlineData("foreign-name", 2)]
    [InlineData("retry", 2)]
    [InlineData("disabled", 0)]
    [InlineData("entity-budget", 0)]
    [InlineData("fact-only", 0)]
    [InlineData("missing-activity", 0)]
    [InlineData("missing-citation", 0)]
    [InlineData("swapped-preparation", 0)]
    [InlineData("edited", 0)]
    [InlineData("foreign-parent", 0)]
    [InlineData("assistant", 0)]
    [InlineData("denied", 0)]
    [InlineData("uncertain", 0)]
    [InlineData("different-actor", 0)]
    [InlineData("relative-source", 0)]
    [InlineData("relative-uncertain", 0)]
    [InlineData("relative-antecedent", 0)]
    [InlineData("relative-denial", 0)]
    [InlineData("relative-pronoun", 0)]
    [InlineData("relative-namesake", 0)]
    [InlineData("source-alias", 0)]
    [InlineData("canonical", 0)]
    [InlineData("organization", 0)]
    [InlineData("actor-exists", 0)]
    [InlineData("name-overflow", 0)]
    [InlineData("older-fact", 0)]
    public async Task First_observations_require_two_new_names_and_a_current_literal_assertion(string mode, int expected)
    {
        const string anchor = "Iris White";
        const string actor = "Kai Moss";
        const string later = "Kai Moss repairs radios.";
        string first = mode switch
        {
            "denied" => "Kai Moss (not Iris White's nephew) restores chairs.",
            "uncertain" => "Iris White's nephew Kai Moss might restore chairs.",
            "different-actor" => "Iris White's nephew Kai Moss says Tim Rose restores chairs.",
            "relative-source" => "The nephew of Nora Lane is Kai Moss, who restores chairs.",
            "relative-uncertain" => "The nephew of Iris White might be Kai Moss, who restores chairs.",
            "relative-antecedent" => "Kai Moss is the nephew of Iris White, who restores chairs.",
            "relative-denial" => "The nephew of Iris White is not Kai Moss, who restores chairs.",
            "relative-pronoun" => "Kai Moss is the nephew of Iris White, and he restores chairs.",
            "relative-namesake" => "The nephew of Iris White is another Kai Moss, who restores chairs.",
            _ => "Iris White's nephew Kai Moss restores chairs."
        };
        await SaveInitialMessages(first, later);
        List<object> ops = [ObserveFact("Iris White | nephew | Kai Moss", first)];
        if (mode != "missing-activity") ops.Add(ObserveFact("Kai Moss | restores | chairs", first));
        if (mode == "reverse") ops.Reverse();
        await using var host = FirstObservationHost(actor, ops, later, mode);
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var extract = services.GetRequiredService<IExtractionStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var initial = await extract.ExtractAsync([InitialTurn(first)], mode == "fact-only" ? ExtractionTypes.Facts :
            ExtractionTypes.All, Scope);
        initial.RawEntities.Should().BeEmpty();
        initial.IdentityPlans.Should().BeEmpty();
        initial.FilteredFacts.Should().HaveCount(ops.Count);
        if (mode is "disabled" or "entity-budget" or "fact-only" or "missing-activity" or "denied" or "uncertain" or "different-actor" ||
            mode.StartsWith("relative-", StringComparison.Ordinal))
            initial.FamilyIntroduction.Should().BeNull();
        else initial.FamilyIntroduction!.Missing.Should().HaveCount(2);
        if (mode is "source-alias" or "organization" or "foreign-name" or "actor-exists" or "canonical" or "name-overflow")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'rival', owner_id:$owner, type:$type, name:$name, aliases:$aliases,
                    canonical_name:$canonical, created_at:datetime(), confidence:1.0})
                """, new
                {
                    owner = mode == "foreign-name" ? "elsewhere" : Scope.OwnerId,
                    type = mode == "organization" ? "ORGANIZATION" : "PERSON",
                    name = mode is "actor-exists" or "foreign-name" ? actor : "Eden Rose",
                    canonical = mode == "canonical" ? anchor : "Eden Rose",
                    aliases = mode switch
                    {
                        "source-alias" => new[] { "ÍRIS  WHITE" },
                        "organization" => ["Kái Moss"],
                        "name-overflow" => Enumerable.Range(1, 65).Select(n => $"Name {n}").ToArray(),
                        _ => []
                    }
                }));
        if (mode is "edited" or "assistant" or "foreign-parent")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-1'})
                SET m.content=CASE WHEN $mode='edited' THEN 'Removed' ELSE m.content END,
                    m.role=CASE WHEN $mode='assistant' THEN 'assistant' ELSE m.role END
                FOREACH (n IN CASE WHEN $mode='foreign-parent' THEN [1] ELSE [] END |
                    CREATE (:Conversation {id:'other', user_id:'someone-else'})-[:HAS_MESSAGE]->(m))
                """, new { mode }));
        if (mode == "missing-citation")
        {
            var withoutQuote = initial.FilteredFacts.Select(f => f.Predicate == "restores"
                ? f with { SourceQuoteStart = null, SourceQuoteEnd = null } : f).ToArray();
            initial = initial with { RawFacts = withoutQuote, FilteredFacts = withoutQuote };
        }
        if (mode == "swapped-preparation")
            initial = initial with { FilteredFacts = [initial.FilteredFacts[0], initial.FilteredFacts[1] with { Object = "maps" }] };
        var save = services.GetRequiredService<IPersistenceStage>();
        if (mode == "older-fact")
        {
            var prior = await store.UpsertAsync(new Fact
            {
                FactId = "older", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "restores", Object = "chairs",
                SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
            Func<Task> collision = () => save.PersistAsync(initial, Scope.OwnerId);
            await collision.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            (await store.GetByIdAsync(prior.FactId))!.SourceMessageIds.Should().Equal("source");
            (await StoredDecisions()).Should().BeEmpty();
            return;
        }
        await save.PersistAsync(initial, Scope.OwnerId);
        if (mode == "retry") await save.PersistAsync(initial, Scope.OwnerId);
        var decisions = await StoredDecisions();
        decisions.Should().HaveCount(expected);
        if (expected == 0) return;
        decisions.Select(d => d.Observation.Name).Should().BeEquivalentTo([anchor, actor]);
        decisions.Should().OnlyContain(d => d.Status == IdentityDecisionKind.New && d.ConfirmedEntityId == null);
        (await Count("(:Fact)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})")).Should().Be(3);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("closed")]
    [InlineData("closed-fresh")]
    [InlineData("deleted")]
    [InlineData("changed")]
    [InlineData("other-source")]
    [InlineData("edited")]
    [InlineData("partial")]
    [InlineData("unrelated")]
    [InlineData("legacy")]
    [InlineData("description")]
    public async Task First_observations_do_not_reinforce_or_restore_an_old_claim(string mode)
    {
        const string actor = "Kai Moss";
        const string later = "Kai Moss repairs radios.";
        string source = mode == "description" ? "My Son" : "Iris White";
        string text = $"{source}'s aunt Kai Moss restores chairs.";
        await SaveInitialMessages(text, later);
        List<object> ops = [ObserveFact($"{source} | aunt | Kai Moss", text), ObserveFact("Kai Moss | restores | chairs", text)];
        if (mode == "legacy") ops.Insert(0, ObserveName(source));
        await using var host = FirstObservationHost(actor, ops, later, mode == "legacy" ? "chain" : "replay");
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var extract = services.GetRequiredService<IExtractionStage>();
        if (mode == "legacy")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'other', owner_id:$owner, type:'ORGANIZATION', name:'Eden School',
                    aliases:$aliases, created_at:datetime(), confidence:1.0})
                """, new { owner = Scope.OwnerId, aliases = Enumerable.Range(1, 65).Select(n => $"Name {n}").ToArray() }));
        var initial = await extract.ExtractAsync([InitialTurn(text)], ExtractionTypes.All, Scope);
        await save.PersistAsync(initial, Scope.OwnerId);
        if (mode == "description")
        {
            (await StoredDecisions()).Should().BeEmpty();
            return;
        }
        (await StoredDecisions()).Should().HaveCount(2);
        if (mode == "legacy") return;
        var activity = (await store.FindByTripleAsync(actor, "restores", "chairs", Scope))!;
        var role = (await store.FindByTripleAsync(source, "aunt", actor, Scope))!;
        if (mode is "closed" or "closed-fresh") (await store.InvalidateAsync(activity.FactId, Scope)).Should().BeTrue();
        if (mode == "edited") await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"));
        if (mode == "other-source") await store.UpsertAsync(activity with { SourceMessageIds = ["source"] });
        if (mode == "deleted") await store.DeleteAsync(activity.FactId, Scope);
        if (mode == "closed-fresh")
        {
            await using var again = FirstObservationHost(actor, ops, later, "replay");
            await using var read = again.CreateAsyncScope();
            initial = await read.ServiceProvider.GetRequiredService<IExtractionStage>()
                .ExtractAsync([InitialTurn(text)], ExtractionTypes.All, Scope);
        }
        if (mode is "partial" or "changed")
        {
            ExtractedFact[] changed = mode == "partial" ? [initial.FilteredFacts[1]] :
                [initial.FilteredFacts[0], initial.FilteredFacts[1] with { Object = "boats" }];
            initial = initial with { RawFacts = changed, FilteredFacts = changed, FamilyIntroduction = null };
        }
        if (mode == "unrelated")
        {
            var unrelated = initial.FilteredFacts[1] with { Subject = "Finn Sage", Object = "books" };
            await save.PersistAsync(initial with { SourceMessageIds = ["turn-2"], SourceText = later,
                RawFacts = [unrelated], FilteredFacts = [unrelated], FamilyIntroduction = null }, Scope.OwnerId);
            (await store.FindByTripleAsync("Finn Sage", "restores", "books", Scope)).Should().NotBeNull();
        }
        else if (mode == "retry")
        {
            var result = await save.PersistAsync(initial, Scope.OwnerId);
            result.FactCount.Should().Be(2);
            (await Count("(:Fact {mention_count:1})")).Should().Be(2);
        }
        else
        {
            Func<Task> replay = () => save.PersistAsync(initial, Scope.OwnerId);
            await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
        }
        (await StoredDecisions()).Should().HaveCount(2);
        if (mode is "closed" or "closed-fresh")
            (await store.GetByIdAsync(activity.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        if (mode == "deleted") (await store.FindByTripleAsync(actor, "restores", "chairs", Scope)).Should().BeNull();
        if (mode == "other-source") (await store.GetByIdAsync(activity.FactId))!.SourceMessageIds.Should().Equal("source");
        (await store.GetByIdAsync(role.FactId))!.SourceMessageIds.Should().Equal("turn-1");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("actor")]
    [InlineData("source")]
    [InlineData("declaration-only")]
    [InlineData("off")]
    [InlineData("quoted")]
    [InlineData("denial")]
    [InlineData("reverse")]
    [InlineData("partial")]
    [InlineData("alias")]
    [InlineData("tool")]
    [InlineData("foreign")]
    [InlineData("edited")]
    [InlineData("previous-key")]
    [InlineData("after-close")]
    [InlineData("after-delete")]
    [InlineData("after-change")]
    [InlineData("after-binding")]
    [InlineData("after-tool")]
    [InlineData("after-drop")]
    [InlineData("after-source")]
    [InlineData("after-people")]
    [InlineData("after-wrong-reference")]
    [InlineData("after-confirm")]
    [InlineData("fresh")]
    [InlineData("reference")]
    [InlineData("old-option")]
    public async Task A_single_quoted_family_declaration_can_only_create_new_people(string mode)
    {
        const string source = "Bella Singh";
        const string actor = "Kai Moss";
        const string later = "Kai Moss repairs radios.";
        string first = mode switch
        {
            "reverse" => "Bella Singh is Kai Moss's nephew.",
            "quoted" => "Nora said Kai Moss is Bella Singh's nephew.",
            "denial" => "Kai Moss is not Bella Singh's nephew.",
            "source" => "The nephew of Bella Singh is Kai Moss.",
            "actor" => "Bella Singh has a nephew named Kai Moss.",
            _ => "Kai Moss is Bella Singh’s nephew."
        };
        await SaveInitialMessages(first, later);
        List<object> ops = [ObserveFact($"{source} | nephew | {actor}", mode == "partial" ? first[..^1] : first)];
        if (mode == "actor") ops.Insert(0, ObserveName(actor));
        if (mode is "source" or "after-binding") ops.Insert(0, ObserveName(source));
        await using var host = FirstObservationHost(actor, ops, later, mode switch
        {
            "off" => "declaration", "declaration-only" => "capture-only", _ => "capture"
        });
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var initial = await services.GetRequiredService<IExtractionStage>()
            .ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        initial.RawEntities.Should().HaveCount(ops.Count - 1);
        var proposed = initial.FilteredFacts.Should().ContainSingle().Which;
        if (mode is "alias" or "tool" or "foreign" or "edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "alias" => """
                    CREATE (:Entity {id:'other',type:'ORGANIZATION',owner_id:$owner,
                        name:'Music Hall',aliases:['KÁI MOSS'],confidence:1.0,created_at:datetime()})
                    """,
                "foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                    """,
                "tool" => "MATCH (m:Message {id:'turn-1'}) SET m.tool_call_ids=['call']",
                _ => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"
            }, new { owner = Scope.OwnerId }));
        if (mode == "previous-key")
        {
            await store.UpsertAsync(new Fact
            {
                FactId = "earlier", OwnerId = Scope.OwnerId, Subject = source, Predicate = "nephew", Object = actor,
                SourceMessageIds = ["turn-1"], Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            Func<Task> collision = () => save.PersistAsync(initial, Scope.OwnerId);
            await collision.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            (await StoredDecisions()).Should().BeEmpty();
            return;
        }
        var result = await save.PersistAsync(initial, Scope.OwnerId);
        if (mode is "off" or "quoted" or "denial" or "reverse" or "partial" or "alias" or "tool" or "foreign" or "edited")
        {
            (await StoredDecisions()).Should().BeEmpty();
            return;
        }
        (result.EntityCount, result.FactCount).Should().Be((2, 1));
        var people = await store.GetPersonIdentitiesAsync(8, Scope);
        var anchor = people.Single(p => p.Surfaces.Contains(source)).EntityId;
        var holder = people.Single(p => p.Surfaces.Contains(actor)).EntityId;
        anchor.Should().NotBe(holder);
        var role = (await store.FindByTripleAsync(source, "nephew", actor, Scope))!;
        foreach (var endpoint in new[] { anchor, holder })
            (await store.GetPersonDetailsAsync([endpoint], [], 8, Scope)).Should().ContainSingle(f => f.FactId == role.FactId);
        if (mode == "fresh")
        {
            await using var reextract = FirstObservationHost(actor, ops, later, "capture");
            await using var read = reextract.CreateAsyncScope();
            initial = await read.ServiceProvider.GetRequiredService<IExtractionStage>()
                .ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        }
        ExtractionStageResult WithReference(string id) => initial with
        {
            RawEntities = [new ExtractedEntity
            {
                Name = actor, Type = "PERSON", Reference = new() { EntityId = id, Quote = actor, Implied = true }
            }]
        };
        if (mode == "reference") initial = WithReference(holder);
        await using var switched = FirstObservationHost(actor, ops, later, "declaration");
        await using var switchedScope = switched.CreateAsyncScope();
        if (mode == "old-option") save = switchedScope.ServiceProvider.GetRequiredService<IPersistenceStage>();
        var again = await save.PersistAsync(initial, Scope.OwnerId);
        (again.EntityCount, again.FactCount).Should().Be((2, 1));
        again.Outcomes.Where(o => o.Stage == IngestionStage.Persistence).Should()
            .HaveCount(3).And.OnlyContain(o => o.Effect == MemoryWriteEffect.AlreadyStored);
        (await Count("(:Fact {mention_count:1})")).Should().Be(1);
        if (!mode.StartsWith("after-", StringComparison.Ordinal)) return;
        if (mode == "after-close") (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue();
        if (mode == "after-delete") (await store.DeleteAsync(role.FactId, Scope)).Should().BeTrue();
        if (mode == "after-change")
        {
            var changed = proposed with { Predicate = "uncle" };
            initial = initial with { RawFacts = [changed], FilteredFacts = [changed], FamilyIntroduction = null };
        }
        if (mode == "after-drop")
            initial = initial with { RawFacts = [], FilteredFacts = [], FamilyIntroduction = null };
        if (mode == "after-confirm")
            initial = initial with { RawFacts = [], FilteredFacts = [], FamilyIntroduction = null, ConfirmedFactIds = [role.FactId] };
        if (mode == "after-wrong-reference") initial = WithReference(anchor);
        if (mode == "after-people")
        {
            var entities = services.GetRequiredService<IEntityRepository>();
            (await entities.DeleteAsync(anchor, Scope)).Should().BeTrue();
            (await entities.DeleteAsync(holder, Scope)).Should().BeTrue();
            var changed = proposed with { Predicate = "cousin" };
            initial = initial with { RawFacts = [changed], FilteredFacts = [changed], FamilyIntroduction = null };
        }
        if (mode is "after-binding" or "after-source" or "after-tool")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "after-binding" => """
                    MATCH (:Fact {id:$id})-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding {identity_fact_role:'Subject'})
                    SET s.identity_decision_id='changed'
                    """,
                "after-tool" => "MATCH (m:Message {id:'turn-1'}) SET m.tool_call_ids=['call']",
                _ => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"
            }, new { id = role.FactId }));
        Func<Task> replay = () => save.PersistAsync(initial, Scope.OwnerId);
        await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
        if (mode == "after-close") (await store.GetByIdAsync(role.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        if (mode == "after-delete") (await store.GetByIdAsync(role.FactId)).Should().BeNull();
    }

    private async Task SaveInitialMessages(string first, string later)
    {
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (prior:Message {id:'source'})
            SET prior.role='user', prior.timestamp=datetime()-duration('PT3M')
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT2M'), b.timestamp=datetime()-duration('PT1M')
            """));
    }

    private static Message InitialTurn(string text) => new()
    {
        MessageId = "turn-1", ConversationId = "conversation", SessionId = "scenario",
        Role = "user", Content = text, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-2)
    };

    private static object ObserveName(string name) =>
        new { op = "add", kind = "entity", text = name + " (PERSON)", quote = name };

    private static object ObserveFact(string fact, string quote) =>
        new { op = "add", kind = "fact", text = fact, quote };

    private ServiceProvider FirstObservationHost(string actor, List<object> first, string later, string mode = "chain",
        string repaired = "radios", object[]? third = null, string predicate = "repairs", bool relative = false)
    {
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        var second = Reply([ObserveName(actor), ObserveFact($"{actor} | {predicate} | {repaired}", later)]);
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply([.. first]), second, third is null ? second : Reply(third));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        return Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, observeRoles: mode is "chain" or "baseline",
            vectors: vectors, configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.ObserveQuotedFamilyIntroductions = mode is not ("disabled" or "baseline" or "capture-only");
                o.ObserveQuotedFamilyDeclarations = mode is "capture" or "capture-only";
                o.ConfirmPeopleByFamilyDeclaration = mode is "declaration" or "capture";
                o.ConfirmPeopleByRelativeClause = relative;
                if (mode == "entity-budget") o.MaxMentionsPerIngestion = 1;
            }));
    }
}
