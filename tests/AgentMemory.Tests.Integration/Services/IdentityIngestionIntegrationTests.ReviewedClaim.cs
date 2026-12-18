using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("Dina Chase", ", a local musician,", true)]
    [InlineData("Ian Teller", " (the former pilot)", true)]
    [InlineData("Alexa Brooks", " — an artist from town —", true)]
    [InlineData("Ian Teller", ", the other pilot,", false)]
    [InlineData("Dina Chase", ", a local musician, never", false)]
    [InlineData("Ian Teller", " believes that Bob Jones", false)]
    [InlineData("Alexa Brooks", " watches as Lou Stone", false)]
    [InlineData("Dina Chase", ", an artist, says the teacher", false)]
    [InlineData("Alexa Brooks", ", a musician, allegedly", false)]
    [InlineData("Ian Teller", ", the former pilot, denies that he", false)]
    [InlineData("Dina Chase", ", a musician, or her sister", false)]
    public Task Reviewed_claim_checks_the_main_action_separately(string actor, string description, bool supported) =>
        CheckConfirmedActivityAsync(actor, description, supported, withContext: false);

    [Theory]
    [InlineData(", a local musician,", true)]
    [InlineData(", a local musician, never", false)]
    [InlineData(" watches as Lou Stone", false)]
    public Task Read_only_history_cannot_prove_or_suppress_a_reviewed_activity(string description, bool supported) =>
        CheckConfirmedActivityAsync("Dina Chase", description, supported, withContext: true);

    [Fact]
    public Task Editing_unrelated_read_only_history_leaves_the_reviewed_target_intact() =>
        CheckConfirmedActivityAsync("Dina Chase", ", a local musician,", true, withContext: true, editHistory: true);

    [Theory]
    [InlineData("Fiona Lane", "", true, false)]
    [InlineData("James Holt", ", a local musician,", true, true)]
    [InlineData("Fiona Lane", " never", false, false)]
    [InlineData("James Holt", " watches as Lou Stone", false, true)]
    [InlineData("Fiona Lane", ", a musician, allegedly", false, true)]
    public Task Directory_identity_needs_independent_action_support(string actor, string description,
        bool supported, bool withContext) =>
        CheckConfirmedActivityAsync(actor, description, supported, withContext, directory: true);

    [Theory]
    [InlineData("", true, true)]
    [InlineData(" never", false, true)]
    [InlineData(" reportedly", false, true)]
    [InlineData(", a local violinist,", true, false)]
    [InlineData(" never", false, false)]
    [InlineData(" reportedly", false, false)]
    public Task Asking_about_an_earlier_action_cannot_validate_another_ranked_claim(
        string description, bool supported, bool directory) =>
        CheckConfirmedActivityAsync("Nina Keene", description, supported, withContext: false,
            directory: directory, askEarlier: true);

    [Theory]
    [InlineData(true, "", true, false)]
    [InlineData(false, "", true, false)]
    [InlineData(true, "", true, true)]
    [InlineData(false, "", true, true)]
    [InlineData(true, " never", false, false)]
    [InlineData(false, " never", false, false)]
    [InlineData(true, " reportedly", false, true)]
    [InlineData(false, " reportedly", false, true)]
    public Task A_separate_family_declaration_can_connect_an_independently_verified_action(
        bool directory, string description, bool supported, bool priorContext) =>
        CheckConfirmedActivityAsync("Nina Keene", description, supported, priorContext,
            directory: directory, standalone: true);

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, true, true, true)]
    [InlineData(true, true, true, true)]
    public Task A_new_directory_conflict_during_group_recall_withholds_the_activity(
        bool sameKeyElsewhere, bool last, bool ranked, bool gated) =>
        CheckConfirmedActivityAsync("Nina Keene", "", true, withContext: false, directory: true,
            standalone: true, conflict: new(sameKeyElsewhere, last, ranked, gated));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_new_directory_conflict_on_a_return_after_a_shared_introduction(bool sameKeyElsewhere) =>
        CheckConfirmedActivityAsync("Nina Keene", "", true, withContext: false, directory: true,
            conflict: new(sameKeyElsewhere, Last: true, Ranked: true, Gated: true));

    [Fact]
    public Task Changing_a_directory_rivals_type_during_the_final_read_vetoes_the_answer() =>
        CheckConfirmedActivityAsync("Nina Keene", "", true, withContext: false, directory: true,
            standalone: true, conflict: new(true, true, true, true) { Retype = true });

    private sealed record DirectoryConflict(bool Elsewhere, bool Last, bool Ranked, bool Gated)
    {
        public bool Retype { get; init; }
    }

    [Theory]
    [InlineData("removed")]
    [InlineData("edited")]
    [InlineData("intervening")]
    [InlineData("key")]
    [InlineData("refused")]
    [InlineData("gate")]
    [InlineData("owner")]
    [InlineData("related-read")]
    public Task A_corrected_activity_reached_by_family_role_needs_the_original_supersession(string correction) =>
        CheckConfirmedActivityAsync("Nina Keene", "", true, withContext: false, directory: true,
            standalone: true, correction: correction);

    [Theory]
    [InlineData("related")]
    [InlineData("named")]
    [InlineData("broad")]
    [InlineData("gate")]
    [InlineData("intervening")]
    [InlineData("owner")]
    [InlineData("key")]
    [InlineData("denial")]
    [InlineData("unmarked")]
    [InlineData("reported")]
    [InlineData("instead")]
    [InlineData("too")]
    [InlineData("sometimes")]
    [InlineData("tool")]
    [InlineData("session")]
    [InlineData("reordered")]
    [InlineData("denial-late")]
    [InlineData("chat-reject")]
    [InlineData("chat-disabled")]
    [InlineData("chat-accept")]
    public Task A_directory_confirmed_addition_needs_both_ordered_assertions(string addition) =>
        CheckConfirmedActivityAsync("Mary Weller", "", true, withContext: false, directory: true,
            standalone: true, addition: addition);

    private async Task CheckConfirmedActivityAsync(string actor, string description, bool supported, bool withContext,
        bool editHistory = false, bool directory = false, bool askEarlier = false, bool standalone = false,
        DirectoryConflict? conflict = null, string? correction = null, string? addition = null)
    {
        const string anchor = "Joan Heath", role = "cousin";
        string first = standalone ? $"{actor} is {anchor}'s {role}." : $"{anchor}'s {role} {actor} draws portraits.";
        string later = $"{actor}{description} repairs radios.";
        string revised = $"Correction, {actor} repairs lamps.";
        string value = addition is "instead" or "too" or "sometimes" ? $"lamps {addition}" : "lamps";
        string extra = addition switch
        {
            "denial" => $"{actor} does not also repair lamps.",
            "unmarked" => $"{actor} repairs lamps.",
            "reported" => $"They say {actor} also repairs lamps.",
            _ => $"{actor} also repairs {value}."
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
                if (++writers == 1 && standalone)
                    return Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first)]);
                if (writers == 3 && addition is not null)
                    return Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | {value}", extra)]);
                if (writers == 3 && correction is not null)
                {
                    var target = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{actor} | repairs | radios"));
                    return Reply([ObserveName(actor), new { op = "correct", kind = "fact", id = target.Groups[1].Value,
                        text = $"{actor} | repairs | lamps", quote = revised }]);
                }
                return writers == 1
                    ? Reply([ObserveName(anchor), ObserveName(actor), ObserveFact($"{anchor} | {role} | {actor}", first),
                        ObserveFact($"{actor} | draws | portraits", first)])
                    : Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | radios", later)]);
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            askEarlier && call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) &&
                call.Arg<string>().Contains("draws") ? new float[] { 0.6f, 0.8f, 0, 0 } :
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
        var intercepted = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
        bool chat = addition?.StartsWith("chat-", StringComparison.Ordinal) == true;
        var judge = new AnswerGate(chat && addition != "chat-accept" ? "chat" : "all");
        await using var host = Host(conversationalPolicies: true, writerClient: client,
            fullNameMentions: true, vectors: vectors, hostContext: directory ? authority : null,
            configure: services =>
            {
                if (conflict is not null || correction == "related-read" || addition is "reordered" or "denial-late")
                    services.AddSingleton<INeo4jTransactionRunner>(intercepted);
                if (conflict is { Gated: true } || correction == "gate" || addition == "gate" || chat)
                {
                    services.AddSingleton<IMemoryGate>(judge);
                    services.AddAgentMemoryGate(o =>
                    {
                        o.WideLimit = 4;
                        o.JudgeVerifiedPersonAnswers = true;
                        o.OmitRejectedPersonActivity = chat && addition != "chat-disabled";
                    });
                }
                if (correction is not null)
                {
#pragma warning disable AMGATE001
                    var update = Substitute.For<IMemoryUpdateJudge>();
                    update.IsEnabled.Returns(true);
                    update.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
                        Task.FromResult<IReadOnlyDictionary<string, double>>(call.Arg<MemoryUpdateRequest>().Pairs
                            .ToDictionary(p => p.Key, _ => correction == "refused" ? 0d : 1d)));
                    services.AddSingleton(update);
#pragma warning restore AMGATE001
                    services.Configure<MemoryOptions>(o =>
                    {
                        o.Extraction.RequireSameSubjectForWriterReplacements = true;
                        o.Extraction.RequireExplicitSubjectCorrections = true;
                        o.Extraction.QualifyWriterReplacementsByRole = true;
                        o.Extraction.BitemporalChanges = true;
                    });
                }
                if (standalone) services.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByFamilyDeclaration = true;
                });
                if (directory) services.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                    o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
                if (conflict is { Retype: true }) services.Configure<IdentityResolutionOptions>(o =>
                    o.Policies["PERSON"] = o.Policies["PERSON"] with { CompatibleTypes = ["DATE"] });
            });
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var personId = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relation = (await store.FindByTripleAsync(anchor, role, actor, Scope))!;
        var returnTurn = InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var earlier = InitialTurn(first);
        if (withContext && (!supported || editHistory))
        {
            // Even the exact requested action in read-only history cannot
            // repair a denial or a different actor in the target statement.
            earlier = InitialTurn(editHistory ? "The fair opens tomorrow." : $"{actor} repairs radios.") with
            {
                MessageId = "source", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-3)
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'source'}) SET m.content=$text
                """, new { text = earlier.Content }));
        }
        var next = withContext
            ? await stage.ExtractWithContextAsync(new ExtractionWindow { Targets = [returnTurn], Context = [earlier] },
                ExtractionTypes.All, Scope)
            : await stage.ExtractAsync([returnTurn], ExtractionTypes.All, Scope);
        writers.Should().Be(2);
        var proposed = next.IdentityPlans.Single(p => p.Decision.Observation.Name == actor);
        proposed.ExpectedCandidates.Should().Contain(c => c.Entity.EntityId == personId);
        await save.PersistAsync(next, Scope.OwnerId);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var savedActor = (await StoredDecisions()).Single(d => d.DecisionId == proposed.Decision.DecisionId);
        savedActor.Status.Should().Be(directory ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        savedActor.Context.SourceMessageIds.Should().Equal("turn-2");
        savedActor.Context.Sources.Should().HaveCount(withContext ? 2 : 1);
        if (withContext) savedActor.Context.Sources.Should().ContainSingle(s =>
            s.SourceId == earlier.MessageId && s.Text == earlier.Content);
        var current = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        current.Should().NotBeNull();
        await using var reader = host.CreateAsyncScope();
        var memory = reader.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool through, bool ranked, string verb = "repair", int slots = 3,
            bool check = true, bool priority = false, bool verifySources = true, bool pair = false)
        {
            string target = through ? $"{anchor}'s {role}" : actor;
            string q = $"What does {target} {verb}?";
            return await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = chat && pair ? "scenario" : "clean", Query = q, Question = q,
                QueryEmbedding = ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verifySources, CompleteRankedPersonPair = true,
                    VerifyReviewedPersonActions = check, PrioritizeVerifiedPersonAction = priority,
                    IncludeAdditivePersonActions = pair,
                    ValidTime = ValidTimeMode.Current, MaxFacts = slots,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = chat && pair ? 4 : 0, MaxRecentMessages = chat && pair ? 4 : 0,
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
        long version = savedActor.Version;
        if (directory)
        {
            savedActor.ConfirmedEntityId.Should().Be(personId);
            savedActor.Context.VerifiedKeys.Should().ContainSingle().Which.Values["employee"].Should().Be("42");
            savedActor.LatestReview.Should().BeNull();
        }
        else
        {
            Delivered(await Ask(true, true)).Should().BeFalse();
            if (standalone) Delivered(await Ask(true, false, "do")).Should().BeFalse();
            var confirmed = await decisions.ReviewAsync(new()
            {
                DecisionId = savedActor.DecisionId, OperationId = "review-actor", ExpectedVersion = savedActor.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = personId, Actor = "fixture:owner",
                Reason = "The owner identified the actor."
            }, Scope.OwnerId);
            version = confirmed.CurrentDecision.Version;
        }
        (await store.GetPersonDetailsAsync([personId], [], 8, Scope)).Should().Contain(f => f.FactId == current.FactId);
        if (directory && !chat)
        {
            // Pin the existing behavior with separate action checks off.
            Delivered(await Ask(true, false, "do", check: false)).Should().BeFalse();
            Delivered(await Ask(false, true, check: false), false).Should().BeTrue();
            if (supported)
            {
                var foreign = await ((IRelatedPersonRepository)store).ReadLivePersonHitsAsync(
                    [relation.FactId], [current.FactId], "other-owner", DateTimeOffset.UtcNow,
                    ReviewedActionCheck.Single);
                foreign.Should().BeEmpty();
            }
        }
        else if (!standalone) Delivered(await Ask(true, true, check: false)).Should().BeFalse();
        if (standalone && !chat) Delivered(await Ask(true, false, "do", check: false)).Should().BeFalse();
        if (addition is not null)
        {
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) SET c.session_id='scenario'"));
            var message = await memory.AddMessageWithIdAsync("scenario", "conversation", "user", extra, "added");
            await save.PersistAsync(await stage.ExtractAsync([message], ExtractionTypes.All, Scope), Scope.OwnerId);
            var added = await store.FindByTripleAsync(actor, "repairs", value, Scope);
            added.Should().NotBeNull();
            (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().BeNull();
            bool through = addition != "named";
            if (chat)
            {
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message) WHERE m.id IN ['turn-1','turn-2','added'] SET m.embedding=[0.0,1.0,0.0,0.0]"));
                var result = await Ask(true, true, pair: true);
                var request = judge.Calls.Last();
                request.Conversation.Should().Contain(m => m.Text == later).And.Contain(m => m.Text == extra);
                result.Context.RelevantFacts.Items.Any(f => f.FactId == added!.FactId).Should().Be(addition == "chat-accept");
                bool shorten = addition == "chat-reject";
                foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
                {
                    section.Items.Should().Contain(m => m.MessageId == "turn-2" && m.Content == (shorten ? actor + " […]" : later));
                    section.Items.Should().Contain(m => m.MessageId == "added" && m.Content == (shorten ? actor + " […]" : extra));
                }
                var text = MemoryContextFormatter.FormatRecallResult(result);
                text.Contains("radios").Should().Be(!shorten);
                text.Contains("lamps").Should().Be(!shorten);
                var messages = services.GetRequiredService<IMessageRepository>();
                (await messages.GetByIdAsync("turn-2"))!.Content.Should().Be(later);
                (await messages.GetByIdAsync("added"))!.Content.Should().Be(extra);
                return;
            }
            var verb = addition == "broad" ? "do" : "repair";
            async Task CheckPair(bool ranked, bool allowed, bool pair = true, bool verify = true, int slots = 3)
            {
                var result = await Ask(through, ranked, verb, slots, check: verify, pair: pair);
                var facts = result.Context.RelevantFacts.Items;
                var prompt = MemoryContextFormatter.FormatRecallResult(result);
                facts.Any(f => f.FactId == added!.FactId).Should().Be(allowed);
                prompt.Contains("lamps").Should().Be(allowed);
                if (allowed)
                {
                    facts.Should().Contain(f => f.FactId == relation.FactId);
                    Delivered(result).Should().BeTrue();
                }
                else if (verify && pair && through && addition is not ("unmarked" or "denial" or "reported"))
                    Exposed(result).Should().BeFalse();
            }
            bool valid = addition is not ("unmarked" or "denial" or "reported" or "instead" or "too" or "sometimes");
            await CheckPair(false, valid);
            await CheckPair(true, valid);
            if (!valid) return;
            await CheckPair(false, false, pair: false);
            await CheckPair(false, false, verify: false);
            await CheckPair(false, false, slots: 2);
            async Task Withdraw() => await fixture.TransactionRunner.WriteAsync(async runner =>
                await runner.RunAsync("MATCH (m:Message {id:'turn-2'}) SET m.content='Statement withdrawn.'"));
            if (addition == "gate") judge.BeforeVote = Withdraw;
            else if (addition == "tool")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message {id:'added'}) SET m.tool_call_ids=['t']"));
            else if (addition == "session")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message {id:'turn-1'}) SET m.session_id='another'"));
            else if (addition is "reordered" or "denial-late")
            {
                bool changed = false;
                intercepted.Decorate = runner => InterceptIdentityRead(runner, async query =>
                {
                    if (changed || !query.Contains(PersonDetailQueries.LivePersonHits, StringComparison.Ordinal)) return;
                    changed = true;
                    if (addition == "reordered")
                        await fixture.TransactionRunner.WriteAsync(async writer => await writer.RunAsync("""
                            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'added'})
                            SET a.timestamp=b.timestamp + duration('PT0.001S')
                            """));
                    else
                        await fixture.TransactionRunner.WriteAsync(async writer => await writer.RunAsync("""
                            MATCH (a:Fact {object:'radios'})
                            CREATE (b:Fact {id:'denial', subject:a.subject, predicate:'does not repair',
                                object:'lamps', owner_id:a.owner_id, owner_key:a.owner_key, subject_key:a.subject_key,
                                predicate_key:'does not repair', object_key:'lamps', created_at:a.created_at})
                            """));
                });
                await CheckPair(true, false);
                intercepted.Decorate = null;
                changed.Should().BeTrue();
            }
            else if (addition == "intervening")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message {id:'turn-2'})
                    CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'extra', timestamp:m.timestamp + duration('PT1S')})
                    """));
            else if (addition == "owner")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'turn-2'})
                    CREATE (:Conversation {id:'other', user_id:'neighbor'})-[:HAS_MESSAGE]->(m)
                    """));
            else if (addition == "key")
                await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(personId,
                    new() { Namespace = "staff", Authority = "directory", SourceId = "staff:late",
                        Values = new Dictionary<string, string> { ["employee"] = "different" } }, ["employee"], Scope.OwnerId);
            else if (addition == "related") await Withdraw();
            else await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'added'}) SET m.content='Statement withdrawn.'"));
            await CheckPair(true, false);
            if (addition != "gate") await CheckPair(false, false);
            return;
        }
        if (withContext && !directory && !standalone)
        {
            Exposed(await Ask(true, false, "do", check: false)).Should().BeFalse();
            Exposed(await Ask(true, false, "do", verifySources: false)).Should().BeFalse();
        }
        if (correction is not null)
        {
            Delivered(await Ask(true, false, "do")).Should().BeTrue();
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) SET c.session_id='scenario'"));
            var message = await memory.AddMessageWithIdAsync("scenario", "conversation", "user", revised, "revision");
            await save.PersistAsync(await stage.ExtractAsync([message], ExtractionTypes.All, Scope), Scope.OwnerId);
            bool accepted = correction != "refused";
            var revisedClaim = await store.FindByTripleAsync(actor, "repairs", "lamps", Scope);
            revisedClaim.Should().NotBeNull();
            ((await store.GetByIdAsync(current.FactId))!.InvalidatedReason == "correction").Should().Be(accepted);
            async Task Check(bool ranked, bool allowed)
            {
                var result = await Ask(true, ranked, "do");
                var facts = result.Context.RelevantFacts.Items;
                facts.Any(f => f.FactId == revisedClaim!.FactId).Should().Be(allowed);
                if (allowed) facts.Should().Contain(f => f.FactId == relation.FactId);
                var text = MemoryContextFormatter.FormatRecallResult(result);
                text.Contains("lamps").Should().Be(allowed);
                text.Should().NotContain("radios");
            }
            await Check(true, accepted);
            await Check(false, accepted);
            if (!accepted) return;
            async Task RemovePrior() => await fixture.TransactionRunner.WriteAsync(async runner =>
                await runner.RunAsync("MATCH (:Fact {object:'radios'})-[e:SUPERSEDED_BY]->(:Fact) DELETE e"));
            if (correction == "owner")
            {
                var foreign = await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
                {
                    EntityId = "foreign", Name = actor, Type = "PERSON", OwnerId = "neighbor",
                    Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
                });
                await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(foreign.EntityId,
                    new() { Namespace = "staff", Authority = "directory", SourceId = "staff:other",
                        Values = new Dictionary<string, string> { ["employee"] = "42" } }, ["employee"], "neighbor");
                await Check(true, true);
                await Check(false, true);
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (:Conversation)-[r:HAS_MESSAGE]->(m:Message {id:'turn-2'})
                    DELETE r
                    CREATE (:Conversation {id:'other', user_id:'neighbor', session_id:'scenario'})-[:HAS_MESSAGE]->(m)
                    SET m.conversation_id='other'
                    """));
            }
            else if (correction == "related-read")
            {
                var rival = await Seed(services, "Evan Cates", "PERSON");
                int reads = 0, injectAt = -1;
                intercepted.Decorate = runner => InterceptIdentityRead(runner, async query =>
                {
                    if (query.EndsWith(PersonDetailQueries.RelatedAfterCorrection, StringComparison.Ordinal) &&
                        ++reads == injectAt)
                        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(rival.EntityId,
                            new() { Namespace = "staff", Authority = "directory", SourceId = "staff:other",
                                Values = new Dictionary<string, string> { ["employee"] = "42" } }, ["employee"], Scope.OwnerId);
                });
                await Check(true, true);
                reads.Should().BePositive();
                injectAt = reads;
                reads = 0;
                await Check(true, false);
                reads.Should().BeGreaterThanOrEqualTo(injectAt);
                intercepted.Decorate = null;
            }
            else if (correction == "gate") judge.BeforeVote = RemovePrior;
            else if (correction == "removed") await RemovePrior();
            else if (correction == "edited")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message {id:'turn-2'}) SET m.content='Statement withdrawn.'"));
            else if (correction == "intervening")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message {id:'turn-2'})
                    CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'extra', timestamp:m.timestamp + duration('PT1S')})
                    """));
            else await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(personId,
                new() { Namespace = "staff", Authority = "directory", SourceId = "staff:late",
                    Values = new Dictionary<string, string> { ["employee"] = "different" } }, ["employee"], Scope.OwnerId);
            await Check(true, false);
            if (correction != "gate") await Check(false, false);
            return;
        }
        if (conflict is (var elsewhere, var finalRead, var rankedRead, var gated))
        {
            var other = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(anchor));
            var evidence = services.GetRequiredService<IIdentityEvidenceRepository>();
            async Task AddKey(string id, string value) =>
                await evidence.AssertKeyAsync(id,
                    new() { Namespace = "staff", Authority = "directory", SourceId = "staff:collision",
                        Values = new Dictionary<string, string> { ["employee"] = value } },
                    ["employee"], Scope.OwnerId);
            if (conflict.Retype)
            {
                // An ordinary upsert can change a candidate's policy kind
                // without changing its ID or its evidence revision.
                var rival = await Seed(services, "Evan Cates", "DATE");
                await AddKey(rival.EntityId, "42");
            }
            int reads = 0, injectAt = -1;
            intercepted.Decorate = runner => InterceptIdentityRead(runner, async query =>
            {
                if ((query.EndsWith(PersonDetailQueries.RelatedWithDeclaration, StringComparison.Ordinal) ||
                     query.EndsWith(PersonDetailQueries.RelatedActivities, StringComparison.Ordinal)) &&
                    ++reads == injectAt)
                {
                    if (conflict.Retype) await Seed(services, "Evan Cates", "PERSON");
                    else await AddKey(elsewhere ? other.EntityId : personId, elsewhere ? "42" : "another");
                }
            });
            // Count the complete public request first. A reader can repeat
            // the same graph proof before returning a selected answer.
            Delivered(await Ask(true, rankedRead, "do")).Should().BeTrue();
            if (gated) judge.Calls.Should().NotBeEmpty();
            reads.Should().BeGreaterThanOrEqualTo(2);
            injectAt = finalRead ? reads : 2;
            reads = 0;
            var during = await Ask(true, rankedRead, "do");
            reads.Should().BeGreaterThanOrEqualTo(injectAt);
            intercepted.Decorate = null;
            Exposed(await Ask(true, rankedRead, "do")).Should().BeFalse("the new directory evidence conflicts");
            Exposed(during).Should().BeFalse("the conflict was committed before the final read");
            return;
        }
        var graph = await Ask(true, false);
        var direct = await Ask(false, true);
        var ranked = await Ask(true, true);
        var group = await Ask(true, false, "do");
        var two = await Ask(true, true, slots: 2);
        if (askEarlier)
        {
            var earlierDirect = await Ask(false, true, "draw", slots: 2);
            var earlierRelated = await Ask(true, true, "draw");
            var onlySecond = await Ask(false, true, "draw", slots: 1);
            var preferredEarlier = await Ask(false, true, "draw", slots: 2, priority: true);
            using var checks = new FluentAssertions.Execution.AssertionScope();
            MemoryContextFormatter.FormatRecallResult(preferredEarlier).Should().Contain("portraits");
            MemoryContextFormatter.FormatRecallResult(earlierDirect).Should().Contain("portraits");
            MemoryContextFormatter.FormatRecallResult(earlierRelated).Should().Contain("portraits");
            if (!supported)
            {
                Exposed(earlierDirect).Should().BeFalse("the second action is unsupported even when another action was requested");
                Exposed(earlierRelated).Should().BeFalse("the same check applies through the role");
                Exposed(onlySecond).Should().BeFalse("a full page cannot exempt a ranked claim from verification");
                Exposed(preferredEarlier).Should().BeFalse("preference cannot overrule the source");
            }
            else Exposed(onlySecond).Should().BeTrue("a valid independent search hit keeps its place");
        }
        if (supported)
        {
            (Delivered(graph), Delivered(direct, false), Delivered(ranked), Delivered(group), Delivered(two))
                .Should().Be((true, true, true, true, true));
            if (!standalone) MemoryContextFormatter.FormatRecallResult(group).Should().Contain("portraits");
            else Exposed(await Ask(true, false, "draw")).Should().BeFalse("the user asked for a different activity");
            if (editHistory)
            {
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'source'}) SET m.content='The fair opens next week.'
                    """));
                Delivered(await Ask(true, false, "do")).Should().BeTrue();
                Delivered(await Ask(true, true, slots: 2)).Should().BeTrue();
            }
            var full = await Ask(true, true, "do");
            var roomy = await Ask(true, true, "do", slots: 6);
            var preferred = await Ask(false, true, priority: true);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.timestamp=datetime()-duration('PT5M')
                """));
            var reversed = await Ask(true, false, "do");
            var reversedFull = await Ask(true, true, "do");
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.timestamp=datetime()-duration('PT1M'), m.content='Withdrawn.'
                """));
            var edited = await Ask(true, true, "do");
            var editedDirect = await Ask(false, true);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.content=$later
                """, new { later }));
            (Delivered(full), Delivered(preferred, false), Exposed(reversed), Exposed(reversedFull),
                Exposed(edited), Exposed(editedDirect)).Should().Be((true, true, false, false, false, false));
            Delivered(roomy).Should().BeTrue("the relationship is not an activity and takes no activity slot");
            if (standalone)
            {
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message {id:'turn-1'}) SET m.content='The relationship was withdrawn.'"));
                (Exposed(await Ask(true, false, "do")), Exposed(await Ask(true, true, "do"))).Should().Be((false, false));
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (m:Message {id:'turn-1'}) SET m.content=$first", new { first }));
            }
        }
        else
        {
            (Exposed(graph), Exposed(direct), Exposed(ranked), Exposed(group), Exposed(two))
                .Should().Be((false, false, false, false, false));
            if (standalone) Exposed(await Ask(true, true, "do")).Should().BeFalse();
        }
        if (description == ", the other pilot," || directory && supported && !withContext)
        {
            // After a restore, a newer receipt must not replace the live quote.
            async Task ReplaceLatest(string from, string to) =>
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (d:IdentityDecision {id:$id})-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
                    WHERE d.identity_revision = revision.identity_revision
                    SET d.identity_record_json = replace(d.identity_record_json,$from,$to),
                        revision.identity_record_json = replace(revision.identity_record_json,$from,$to)
                    """, new { id = savedActor.DecisionId, from, to }));
            if (directory)
            {
                await ReplaceLatest("verified_key_equal", "unproved_key");
                (Exposed(await Ask(false, true)), Exposed(await Ask(true, false, "do")))
                    .Should().Be((false, false));
                await ReplaceLatest("unproved_key", "verified_key_equal");
                Delivered(await Ask(true, false, "do")).Should().BeTrue();
            }
            else
            {
                await ReplaceLatest("other pilot", "local pilot");
                var mismatched = await Ask(false, true);
                await ReplaceLatest("local pilot", "other pilot");
                Exposed(mismatched).Should().BeFalse();
            }
        }
        if (directory && supported && withContext)
        {
            // A later conflicting staff ID does not change the stored
            // version of the original decision. Recheck the live evidence.
            await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(personId,
                new() { Namespace = "staff", Authority = "directory", SourceId = "staff:other",
                    Values = new Dictionary<string, string> { ["employee"] = "other" } },
                ["employee"], Scope.OwnerId);
            (Exposed(await Ask(false, true)), Exposed(await Ask(true, false, "do")), Exposed(await Ask(true, true, slots: 2)))
                .Should().Be((false, false, false));
            return;
        }
        await decisions.ReviewAsync(new()
        {
            DecisionId = savedActor.DecisionId, OperationId = "revoke", ExpectedVersion = version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The owner withdrew the match."
        }, Scope.OwnerId);
        (Exposed(await Ask(true, false)), Exposed(await Ask(true, true, slots: 2)), Exposed(await Ask(true, true)))
            .Should().Be((false, false, false));
        if (standalone)
            (Exposed(await Ask(true, false, "do")), Exposed(await Ask(true, true, "do"))).Should().Be((false, false));
    }
}
