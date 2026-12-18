using System.Diagnostics;
using System.Text.Json;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Extraction.Llm;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed partial class IdentityIngestionIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private static readonly MemoryScope Scope = MemoryScope.For("pablito", false);
    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order())
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("CREATE (c:Conversation {id:'conversation', user_id:'pablito'}), (m:Message {id:'source', conversation_id:'conversation', content:'The Acme go live is on December 12, 2026', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)"); });
    }
    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host(bool enabled = true, bool extension = true, IIdentityContextProvider? hostContext = null, EntityIdentityPolicy? identityPolicy = null, IIdentityAdjudicator? adjudicator = null,
        bool conversationalPolicies = false, bool extractedItemCaps = true, bool offerRefusedReferences = false,
        AI.IChatClient? writerClient = null, bool fullNameMentions = false, bool observeRoles = false,
        ContextBudget? contextBudget = null, bool retainDistinct = false, IEmbeddingOrchestrator? vectors = null,
        bool confirmedSources = false, Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(vectors ?? embeddings);
        services.AddAgentMemoryCore(_ => { });
        if (writerClient is not null)
        {
            services.AddSingleton(writerClient);
            services.AddLlmExtraction(options =>
            {
                options.UseMemoryWriter = true;
                options.MemoryWriterEventIdentities = true;
                options.MemoryWriterFullNameMentions = fullNameMentions;
            });
        }
        services.Configure<MemoryOptions>(options =>
        {
            options.WorkingMemory.Enabled = false;
            // Core builds the extraction stage's options from MemoryOptions.Extraction (RVW-TEST-IDENTITY-HOST-OPTIONS: these three
            // were set on a separate Configure<ExtractionOptions>, which nothing reads, so the class ran with all of them off).
            options.Extraction.CanonicalFactSubjects = true;
            options.Extraction.LinkFactsToEntities = true;
            options.Extraction.DeduplicateWithinExtraction = true;
            if (!extractedItemCaps) options.Extraction.ItemValidation.MaxFactObjectLength = 0;
        });
        services.Configure<IdentityResolutionOptions>(options =>
        { options.Enabled = enabled; options.MaxAdjudicationsPerIngestion = adjudicator is null ? 0 : 2; if (identityPolicy is not null) options.Policies["EVENT"] = identityPolicy;
          if (conversationalPolicies) options.ApplyConversationalPolicies();
          options.ObserveQuotedRoleHolders = observeRoles;
          options.ObserveRoleHoldersForConfirmedSources = confirmedSources;
          options.RetainDistinctPersonMentions = retainDistinct;
          options.OfferRefusedWriterReferences = offerRefusedReferences; });
        if (hostContext is not null) services.AddSingleton(hostContext);
        if (contextBudget is not null)
            services.AddSingleton<IOptions<MemoryOptions>>(s => Microsoft.Extensions.Options.Options.Create(
                s.GetRequiredService<IOptionsFactory<MemoryOptions>>().Create(string.Empty) with { ContextBudget = contextBudget }));
        if (adjudicator is not null) services.AddSingleton(adjudicator);
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; if (extension) options.Extensions.Add("identity-evidence"); });
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("different", false)]
    [InlineData("pending", false)]
    [InlineData("declined", false)]
    [InlineData("default", true)]
    [InlineData("change", true)]
    [InlineData("typed-correction", true)]
    [InlineData("verb-strict-plain", false)]
    [InlineData("verb-strict-addition", false)]
    [InlineData("verb-strict-unsure", false)]
    [InlineData("verb-strict-retry", true)]
    [InlineData("verb-strict-edited", false)]
    [InlineData("verb-strict-intervening", false)]
    [InlineData("verb-strict-foreign", false)]
    [InlineData("verb-strict-quoted", false)]
    [InlineData("verb-strict-disclaimer", false)]
    [InlineData("verb-strict-prefix", true)]
    [InlineData("verb-strict-prefix-prior", true)]
    [InlineData("verb-strict-prefix-latest", true)]
    [InlineData("verb-strict-prefix-owner", true)]
    [InlineData("verb-strict-prefix-key", true)]
    [InlineData("verb-strict-prefix-declined", false)]
    [InlineData("verb-strict-prefix-race", true)]
    [InlineData("verb-strict-prefix-rival", true)]
    [InlineData("verb-strict-prefix-other", true)]
    [InlineData("verb-loose-prefix", true)]
    [InlineData("verb-strict-denial", false)]
    [InlineData("verb-strict-verb", true)]
    [InlineData("verb-strict-wrong", false)]
    [InlineData("verb-strict-withdrawal", true)]
    [InlineData("verb-strict-change-label", false)]
    [InlineData("verb-strict-change-previous", false)]
    [InlineData("verb-strict-change-denied", false)]
    [InlineData("verb-strict-change-retry", false)]
    [InlineData("verb-strict-change-no-role", false)]
    [InlineData("verb-strict-change-contrast", false)]
    [InlineData("verb-strict-change-actual", true)]
    [InlineData("verb-loose-change-label", true)]
    [InlineData("stale-prior", false)]
    [InlineData("stale-winner", false)]
    [InlineData("edited", false)]
    [InlineData("other-owner", false)]
    [InlineData("restated", true)]
    [InlineData("transplanted", false)]
    [InlineData("wrong-surface", false)]
    [InlineData("late-key-conflict", false)]
    [InlineData("future-correction", true)]
    [InlineData("verb-matched", true)]
    [InlineData("verb-mismatch", false)]
    [InlineData("verb-elsewhere", false)]
    [InlineData("verb-off", true)]
    [InlineData("verb-pronoun", false)]
    [InlineData("verb-question", false)]
    [InlineData("verb-no-period", false)]
    [InlineData("verb-object", true)]
    [InlineData("verb-object-mismatch", false)]
    [InlineData("verb-object-relative", false)]
    [InlineData("verb-object-denial", false)]
    [InlineData("verb-object-elsewhere", false)]
    [InlineData("verb-object-off", true)]
    [InlineData("verb-object-change", false)]
    [InlineData("verb-object-intervening", false)]
    [InlineData("verb-object-role", false)]
    [InlineData("verb-object-scratch", true)]
    [InlineData("verb-object-restated", true)]
    [InlineData("verb-object-future", false)]
    [InlineData("verb-future", false)]
    [InlineData("changed-date", false)]
    [InlineData("revoked", false)]
    public async Task A_judged_writer_correction_respects_the_identity_of_the_prior_subject(string mode, bool closes)
    {
        const string first = "Emil Strand maintains windmills.";
        bool announces = mode.StartsWith("verb-", StringComparison.Ordinal);
        bool strictCorrection = mode.StartsWith("verb-strict-", StringComparison.Ordinal);
        string later = mode switch
        {
            "verb-strict-plain" => "Emil Strand maintains beacons.",
            "verb-strict-addition" => "Emil Strand also maintains beacons.",
            "verb-strict-unsure" => "I might be mistaken. Emil Strand maintains beacons.",
            "verb-strict-retry" => "Correction: Emil Strand maintains beacons.",
            "verb-strict-quoted" => "She said: Correction: Emil Strand maintains beacons.",
            "verb-strict-disclaimer" => "Correction: Emil Strand never maintains beacons.",
            "verb-strict-prefix-other" => "I got my previous statement wrong. Emil Strand maintains beacons.",
            _ when mode.StartsWith("verb-strict-prefix", StringComparison.Ordinal) => "Correction: Emil Strand maintains beacons.",
            "verb-loose-prefix" or "verb-strict-edited" or "verb-strict-intervening" or "verb-strict-foreign" =>
                "Correction: Emil Strand maintains beacons.",
            "verb-strict-denial" => "No correction. Emil Strand maintains beacons.",
            "verb-strict-withdrawal" => "Scratch the windmills. Emil Strand maintains beacons.",
            "verb-strict-change-label" or "verb-loose-change-label" or "verb-strict-change-retry" or
                "verb-strict-change-no-role" => "Correction: Emil Strand maintains beacons.",
            "verb-strict-change-contrast" => "I got that wrong. Emil Strand maintains beacons instead of windmills.",
            "verb-strict-change-previous" => "I got my last statement wrong. Emil Strand maintains beacons.",
            "verb-strict-change-denied" => "Correction: Emil Strand never maintains beacons.",
            "verb-strict-change-actual" => "Emil Strand now maintains beacons.",
            "verb-strict-wrong" => "I mixed up what he builds. Emil Strand maintains beacons.",
            "verb-mismatch" or "verb-off" => "I mixed up what he builds. Emil Strand maintains beacons.",
            "verb-pronoun" => "I mixed up what he maintains. As for Emil Strand, he maintains beacons.",
            "verb-question" => "I mixed up what he maintains. Emil Strand maintains beacons?",
            "verb-no-period" => "I mixed up what he builds. Emil Strand maintains beacons",
            "verb-object-mismatch" or "verb-object-off" => "Scratch the generators. Emil Strand maintains beacons.",
            "verb-object-relative" => "Scratch the generators. Emil Strand, the brother I mentioned, maintains beacons.",
            "verb-object-role" => "Scratch the windmills. Emil Strand, the brother I mentioned, maintains beacons.",
            "verb-object-scratch" or "verb-object-change" or "verb-object-intervening" or "verb-object-future" or
                "verb-object-restated" =>
                "Scratch the windmills. Emil Strand maintains beacons.",
            "verb-object-denial" => "I was wrong about the windmills. Emil Strand never maintains beacons.",
            "verb-object" or "verb-object-elsewhere" => "I was wrong about the windmills. Emil Strand maintains beacons.",
            _ when announces => "I mixed up what he maintains. Emil Strand maintains beacons.",
            _ => "Emil Strand maintains beacons."
        };
        var client = Substitute.For<AI.IChatClient>();
        var different = mode is "default" or "different";
        var typed = announces || mode is "change" or "typed-correction" or "changed-date" or "future-correction";
        var changeOfValue = mode is "change" or "changed-date" or "verb-object-change" or "verb-loose-change-label" ||
            mode.StartsWith("verb-strict-change-", StringComparison.Ordinal);
        string? pendingDecision = null;
        AI.ChatResponse Answer(string text, string value, bool change) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new
            {
                ops = new object[]
                {
                    new { op = "add", kind = "entity", text = "Emil Strand (PERSON)", quote = "Emil Strand" },
                    new { op = change ? (changeOfValue ? "replace" : "correct") : "add", id = change ? "F1" : null,
                        kind = "fact", text = $"Emil Strand | maintains | {value}", quote = text }
                }
            })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Answer(first, "windmills", false), mode is "restated" or "verb-object-restated" ? Answer(first, "windmills", false) :
                Answer(later, "beacons", true), Answer(later, "beacons", true));
        var authority = Substitute.For<IIdentityContextProvider>();
        static IdentityHostEvidence Proof(string key) => new()
        {
            Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:" + key,
                Values = new Dictionary<string, string> { ["employee"] = key } }],
            Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
        };
        authority.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
                Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("initial")
                ? Proof("A") : mode == "pending" ? null : Proof(different ? "B" : "A"));
#pragma warning disable AMGATE001
        Func<Task>? duringVerdict = null;
        async Task<IReadOnlyDictionary<string, double>> Verdict(MemoryUpdateRequest request)
        {
            if (duringVerdict is not null) await duringVerdict();
            return request.Pairs.ToDictionary(pair => pair.Key, _ => mode is "declined" or "verb-strict-prefix-declined" ? 0d : 1d);
        }
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(c => Verdict(c.Arg<MemoryUpdateRequest>()));
        var intercepted = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
        await using var host = Host(hostContext: authority, conversationalPolicies: true, writerClient: client, configure: services =>
        {
            if (mode is "verb-strict-prefix-race" or "verb-strict-prefix-rival")
                services.AddSingleton<INeo4jTransactionRunner>(intercepted);
            services.AddSingleton(judge);
            services.Configure<MemoryOptions>(o =>
            {
                if (mode != "default") o.Extraction.RequireSameSubjectForWriterReplacements = true;
                o.Extraction.BitemporalChanges = typed;
                o.Extraction.RequireExplicitSubjectCorrections = strictCorrection;
                o.Extraction.QualifyWriterReplacementsByRole = announces &&
                    mode is not ("verb-off" or "verb-object-off" or "verb-strict-change-no-role");
            });
            if (announces) services.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
            services.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
        });
        async Task<IdentityDecision> Say(string key, string words, string? target)
        {
            await using var unit = host.CreateAsyncScope();
            var services = unit.ServiceProvider;
            var history = services.GetRequiredService<IShortTermMemoryService>();
            if (key == "initial") await history.AddConversationAsync("team", "team", Scope.OwnerId!);
            string conversation = mode is "verb-elsewhere" or "verb-object-elsewhere" && key == "latest" ? "another" : "team";
            if (conversation == "another") await history.AddConversationAsync(conversation, conversation, Scope.OwnerId!);
            var turn = await history.AddMessageAsync(new Message
            {
                MessageId = key, ConversationId = conversation, SessionId = conversation, Role = "user",
                Content = words, TimestampUtc = DateTimeOffset.UtcNow
            });
            var input = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            input.WriterFallbackReason.Should().BeNull();
            var fact = input.FilteredFacts.Should().ContainSingle().Which;
            fact.ReplacesId.Should().Be(target);
            fact.ReplacementIsCorrection.Should().Be(target is not null && !changeOfValue);
            var plan = input.IdentityPlans.Single().Decision;
            pendingDecision = plan.DecisionId;
            if (mode is "verb-strict-retry" or "verb-strict-change-retry" && target is not null)
            {
                // The original stored statement and decision retain the
                // explicit instruction. A retry can carry shorter input.
                var added = fact with { ReplacesId = null, ReplacementIsCorrection = false };
                await services.GetRequiredService<IPersistenceStage>().PersistAsync(
                    input with { RawFacts = [added], FilteredFacts = [added] }, Scope.OwnerId);
                input = input with { SourceText = "Emil Strand maintains beacons." };
            }
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
            return (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(plan.DecisionId, Scope.OwnerId))!;
        }

        await using var view = host.CreateAsyncScope();
        var facts = view.ServiceProvider.GetRequiredService<IFactRepository>();
        var original = await Say("initial", first, null);
        var prior = await facts.FindByTripleAsync("Emil Strand", "maintains", "windmills", Scope);
        prior.Should().NotBeNull();
        if (mode is "verb-object-intervening" or "verb-strict-intervening")
            await view.ServiceProvider.GetRequiredService<IShortTermMemoryService>().AddMessageAsync(new Message
            {
                MessageId = "between", ConversationId = "team", SessionId = "team", Role = "user",
                Content = "Here is another topic.", TimestampUtc = DateTimeOffset.UtcNow
            });
        if (mode is "restated" or "verb-object-restated")
        {
            var repeat = await Say("again", first, null);
            repeat.ConfirmedEntityId.Should().Be(original.Observation.EntityId);
            (await facts.GetByIdAsync(prior!.FactId))!.SourceMessageIds.Should().Equal("again");
        }
        if (mode == "future-correction")
            await facts.UpsertAsync(prior! with { ValidFrom = DateTimeOffset.UtcNow.AddDays(1) });
        bool interfered = false;
        duringVerdict = async () =>
        {
            if (mode == "verb-strict-edited")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'latest'}) SET m.content='Withdrawn.'
                    """));
            if (mode == "verb-strict-foreign")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'latest'})
                    CREATE (:Conversation {id:'extra-parent',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                    """));
            if (mode is "verb-object-future" or "verb-future")
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'latest'}) SET m.timestamp=datetime()+duration('P1D')
                    """));
            if (mode == "late-key-conflict")
                await view.ServiceProvider.GetRequiredService<IIdentityEvidenceRepository>()
                    .AssertKeyAsync(original.Observation.EntityId, Proof("B").Keys[0], ["employee"], Scope.OwnerId);
            if (mode == "revoked")
                await view.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
                {
                    DecisionId = pendingDecision!, OperationId = "withdraw-join", ExpectedVersion = 1,
                    Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "directory correction"
                }, Scope.OwnerId);
            if (mode == "changed-date")
            {
                var existing = await facts.FindByTripleAsync("Emil Strand", "maintains", "beacons", Scope);
                await facts.UpsertAsync(existing! with { ValidFrom = DateTimeOffset.UtcNow.AddDays(-2) });
            }
            if (mode is "stale-prior" or "stale-winner")
            {
                var existing = mode == "stale-prior" ? prior :
                    await facts.FindByTripleAsync("Emil Strand", "maintains", "beacons", Scope);
                await facts.UpsertAsync(existing! with { SourceMessageIds = ["another-message"] });
            }
            if (mode is "transplanted" or "wrong-surface")
                await fixture.TransactionRunner.WriteAsync(async runner =>
                {
                    if (mode == "transplanted")
                        await runner.RunAsync("MATCH (:Fact {object:'windmills'})-[:HAS_IDENTITY_BINDING]->(b) SET b.id = 'foreign-binding'");
                    else
                        await runner.RunAsync("MATCH (:Fact {object:'windmills'})-[:HAS_IDENTITY_BINDING]->(b) SET b.identity_observed_surface = 'different name'");
                });
            if (mode is "edited" or "other-owner")
                await fixture.TransactionRunner.WriteAsync(async runner =>
                {
                    if (mode == "edited")
                        await runner.RunAsync("MATCH (m:Message {id:'initial'}) SET m.content = 'Removed'");
                    else
                        await runner.RunAsync("MATCH (c:Conversation {id:'team'}) SET c.user_id = 'someone-else'");
                });
            interfered = true;
        };
        var update = await Say("latest", later, prior!.FactId);
        bool skip = mode is "verb-strict-plain" or "verb-strict-quoted" or "verb-strict-denial" or
            "verb-strict-addition" or "verb-strict-unsure";
        interfered.Should().Be(!skip);
        await judge.Received(skip ? 0 : 1).JudgeAsync(Arg.Is<MemoryUpdateRequest>(q => q.Named && q.Pairs.Count == 1),
            Arg.Any<CancellationToken>());
#pragma warning restore AMGATE001
        var originalId = original.ConfirmedEntityId ?? original.Observation.EntityId;
        if (mode == "revoked") update.ConfirmedEntityId.Should().BeNull();
        else if (mode == "pending") update.Status.Should().Be(IdentityDecisionKind.Pending);
        else if (different)
        {
            update.Status.Should().Be(IdentityDecisionKind.New);
            update.Observation.EntityId.Should().NotBe(originalId);
        }
        else update.ConfirmedEntityId.Should().Be(originalId);
        var current = await facts.FindByTripleAsync("Emil Strand", "maintains", "beacons", Scope);
        current.Should().NotBeNull();
        current!.InvalidatedAtUtc.Should().BeNull();
        var saved = await facts.GetByIdAsync(prior.FactId);
        saved.Should().NotBeNull();
        (saved!.InvalidatedAtUtc is not null).Should().Be(closes);
        if (typed && closes) saved.InvalidatedReason.Should().Be(changeOfValue ? "change" : "correction");
        if (mode == "stale-prior") saved.SourceMessageIds.Should().Equal("another-message");
        if (mode == "stale-winner") current.SourceMessageIds.Should().Equal("another-message");
        if (mode is "edited" or "other-owner" or "transplanted" or "wrong-surface") return;
        var kept = await facts.GetPersonDetailsAsync([originalId!], [], 8, Scope);
        kept.Any(f => f.FactId == prior.FactId).Should().Be(!closes && mode != "stale-prior");
        kept.Any(f => f.FactId == current.FactId).Should().Be(!different && mode is not ("pending" or "stale-winner" or "revoked"));
        if (mode.StartsWith("verb-strict-prefix", StringComparison.Ordinal) ||
            mode is "verb-matched" or "verb-object-scratch" or "verb-object-restated" or "verb-object" or "verb-object-denial" or
                "verb-object-elsewhere" or "verb-object-intervening" or "verb-object-mismatch" or "verb-loose-prefix" or
                "verb-strict-wrong" or "verb-strict-disclaimer")
        {
            var request = new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "clean", Query = "What does Emil Strand maintain?",
                Question = "What does Emil Strand maintain?", QueryEmbedding = [1, 0, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, VerifyReviewedPersonActions = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = 3, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, EventDetails = false, MinSimilarityScore = 0
                }
            };
            async Task CheckAnswer(bool expected)
            {
                var recall = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(request);
                recall.Context.RelevantFacts.Items.Any(f => f.FactId == current.FactId).Should().Be(expected);
                Core.Services.MemoryContextFormatter.FormatRecallResult(recall).Contains("beacons").Should().Be(expected);
            }
            await CheckAnswer(closes && mode != "verb-loose-prefix");
            if (mode is "verb-strict-prefix-race" or "verb-strict-prefix-rival")
            {
                var services = view.ServiceProvider;
                bool competing = mode == "verb-strict-prefix-rival";
                string target = competing ? (await Seed(services, "Albert Hahn", "PERSON")).EntityId : originalId!;
                int reads = 0, injectAt = -1;
                intercepted.Decorate = runner => InterceptIdentityRead(runner, async query =>
                {
                    if (query.Contains(PersonDetailQueries.LivePersonHitsWithCorrections, StringComparison.Ordinal) &&
                        ++reads == injectAt)
                        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync(
                            target, Proof(competing ? "A" : "B").Keys[0], ["employee"], Scope.OwnerId);
                });
                await CheckAnswer(true);
                reads.Should().BePositive();
                injectAt = reads;
                reads = 0;
                var during = await services.GetRequiredService<IMemoryService>().RecallAsync(request);
                intercepted.Decorate = null;
                reads.Should().BeGreaterThanOrEqualTo(injectAt);
                await CheckAnswer(false);
                Core.Services.MemoryContextFormatter.FormatRecallResult(during).Should().NotContain("beacons");
                return;
            }
            if (mode == "verb-strict-prefix-key")
            {
                await view.ServiceProvider.GetRequiredService<IIdentityEvidenceRepository>()
                    .AssertKeyAsync(originalId!, Proof("B").Keys[0], ["employee"], Scope.OwnerId);
                await CheckAnswer(false);
            }
            else if (closes && mode != "verb-loose-prefix")
            {
                await fixture.TransactionRunner.WriteAsync(async runner =>
                {
                    if (mode == "verb-strict-prefix-latest")
                        await runner.RunAsync("MATCH (m:Message {id:'latest'}) SET m.content = 'Removed.'");
                    else if (mode == "verb-strict-prefix-owner")
                        await runner.RunAsync("MATCH (c:Conversation {id:'team'}) SET c.user_id = 'another'");
                    else if (mode is "verb-object-scratch" or "verb-strict-prefix-prior")
                        await runner.RunAsync("MATCH (m:Message {id:'initial'}) SET m.content = 'Removed.'");
                    else if (mode == "verb-object")
                        await runner.RunAsync("MATCH (m:Message {id:'initial'}) SET m.timestamp=datetime()+duration('P1D')");
                    else
                        await runner.RunAsync("MATCH (:Fact {object:'windmills'})-[e:SUPERSEDED_BY]->(:Fact) DELETE e");
                });
                await CheckAnswer(false);
            }
        }
    }

    private static UnifiedExtractionResult Input(string name = "Acme go live", string type = "EVENT") => new()
    {
        Entities = [new ExtractedEntity { Name = name, Type = type, Confidence = 1 }],
        Facts = [new ExtractedFact { Subject = name, Predicate = "is on", Object = "December 12, 2026", Confidence = 1 }]
    };
    private static async Task<PersistenceResult> Ingest(IServiceProvider services, UnifiedExtractionResult input, MemoryScope? requestedScope = null,
        string messageId = "source", string content = "The Acme go live is on December 12, 2026")
    {
        var effectiveScope = requestedScope ?? Scope;
        var message = new Message { MessageId = messageId, ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = content, TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z") };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, effectiveScope);
        return await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, effectiveScope.OwnerId);
    }
    private async Task<long> Count(string pattern) => await fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync("MATCH " + pattern + " RETURN count(*) AS n"); return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]); });
    private static Task<Entity> Seed(IServiceProvider services, string name, string type = "EVENT") => services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
    { EntityId = "existing", Name = name, Type = type, OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

    // RVW-TEST-IDENTITY-HOST-OPTIONS: the host meant these three on, but set them on a Configure<ExtractionOptions> that nothing
    // reads (Core builds the stage's options from MemoryOptions.Extraction), so the class ran with all of them off.
    [Fact]
    public void The_host_s_extraction_options_reach_the_extraction_stage()
    {
        using var host = Host();
        var options = host.GetRequiredService<IOptions<ExtractionOptions>>().Value;
        options.CanonicalFactSubjects.Should().BeTrue();
        options.LinkFactsToEntities.Should().BeTrue();
        options.DeduplicateWithinExtraction.Should().BeTrue();
    }

    [Fact]
    public async Task Similarity_preserves_original_fact_and_existing_identity_and_stores_pending_support()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go-live");
        await Ingest(services, Input());
        (await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing"))!.Aliases.Should().BeEmpty();
        (await services.GetRequiredService<IFactRepository>().GetBySubjectAsync("Acme go live", Scope)).Should().ContainSingle();
        (await Count("(d:IdentityDecision)")).Should().Be(1);
        (await Count("(:IdentityDecision)-[:POSSIBLE_SAME_AS]->(:Entity {id:'existing'})")).Should().Be(1);
        (await Count("(:Fact)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity)")).Should().Be(1);
        (await Count("()-[:SAME_AS]->()")).Should().Be(0);
        (await Count("(:Fact)-[:ABOUT]->(:Entity {id:'existing'})")).Should().Be(0);
    }
    [Fact]
    public async Task Confirmed_calendar_identity_keeps_original_surface_and_does_not_upsert_target()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "2026-12-12", "DATE");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKindAsync("existing",
            new() { Kind = IdentitySubjectKind.CalendarDate, Authority = "fixture:calendar", SourceId = "fixture:date" }, "pablito");
        var original = await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing");
        var input = Input("12 December 2026", "DATE");
        await Ingest(services, input with { Facts = [input.Facts[0] with { Subject = "Wedding", Object = "12 December 2026" }] });
        (await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing")).Should().BeEquivalentTo(original);
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(1);
        var cursor = await fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync("MATCH (d:IdentityDecision) RETURN d.identity_record_json AS value")).SingleAsync());
        ValueExtensions.As<string>(cursor["value"]).Should().Contain("12 December 2026").And.Contain("existing");
    }
    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public async Task Retry_and_concurrent_same_root_ingestion_keep_one_decision_and_final_fact_id(int repetition)
    {
        using var host = Host();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ => { using var scope = host.CreateScope(); await Ingest(scope.ServiceProvider, Input()); }));
        using (var scope = host.CreateScope()) await Ingest(scope.ServiceProvider, Input());
        (await Count("(:IdentityDecision)")).Should().Be(1, $"cold-start repetition {repetition}");
        (await Count("(:Fact)")).Should().Be(1);
        (await Count("(:IdentityFactBinding)")).Should().Be(1);
        (await Count("(:Entity)")).Should().Be(1);
    }
    [Fact]
    public async Task Same_name_different_mentions_remain_separate_without_ambiguous_fact_binding()
    {
        using var host = Host(); using var scope = host.CreateScope();
        var input = Input("Córdoba", "LOCATION");
        await Ingest(scope.ServiceProvider, input with { Entities = [input.Entities[0] with { Description = "Argentina" }, input.Entities[0] with { Description = "Spain" }] });
        (await Count("(:IdentityDecision)")).Should().Be(2);
        (await Count("(:Entity)")).Should().Be(2);
        (await Count("(:IdentityFactBinding)")).Should().Be(0);
    }
    [Fact]
    public async Task Failed_later_fact_rolls_back_original_observation_decision_and_earlier_fact()
    {
        // The oversized object makes the later fact fail in persistence; TT-05's length cap would skip it before, so it is off here.
        using var host = Host(extractedItemCaps: false); using var scope = host.CreateScope();
        var input = Input();
        var action = () => Ingest(scope.ServiceProvider, input with { Facts = [input.Facts[0], input.Facts[0] with { Object = new string('x', 40000) }] });
        var failure = await action.Should().ThrowAsync<MemoryIngestionException>();
        failure.Which.CompletedOutcomes.Should().NotContain(outcome => outcome.Stage == IngestionStage.Persistence && outcome.Status == IngestionItemStatus.Succeeded);
        (await Count("(:IdentityDecision)")).Should().Be(0);
        (await Count("(:Entity)")).Should().Be(0);
        (await Count("(:Fact)")).Should().Be(0);
    }
    [Fact]
    public async Task Identity_that_runs_brings_its_own_schema()
    {
        // ILC-25: the schema follows the one decision on whether identity runs, so a host can no longer switch identity on
        // and forget its schema (formerly the failure this test asserted).
        using var host = Host(extension: false); using var scope = host.CreateScope();
        host.GetRequiredService<IOptions<Neo4jOptions>>().Value.Extensions.Should().Contain("identity-evidence");
        await Ingest(scope.ServiceProvider, Input());
        (await Count("(:IdentityDecision)")).Should().Be(1);
    }

    [Fact]
    public async Task A_store_built_by_the_previous_resolver_keeps_everything_when_identity_comes_on()
    {
        // ILC-27: identity is on by default from 2.2. What the previous resolver stored stays, and a new mention of a stored
        // name is checked against it rather than silently becoming a second identity.
        string previous;
        using (var before = Host(enabled: false, extension: false))
        {
            using var first = before.CreateScope();
            await Ingest(first.ServiceProvider, Input());
            previous = (await first.ServiceProvider.GetRequiredService<IEntityRepository>().GetByNameAsync("Acme go live", scope: Scope)).Single().EntityId;
        }
        var entities = await Count("(:Entity)"); var facts = await Count("(:Fact)");

        using var after = Host(); using var scope = after.CreateScope();
        await Ingest(scope.ServiceProvider, Input());

        (await Count("(:Entity)")).Should().BeGreaterThanOrEqualTo(entities);
        (await Count("(:Fact)")).Should().BeGreaterThanOrEqualTo(facts);
        (await scope.ServiceProvider.GetRequiredService<IEntityRepository>().GetByIdAsync(previous)).Should().NotBeNull();
        var decision = await StoredDecision();
        IReadOnlyList<string> candidates = decision.ConfirmedEntityId is { } confirmed ? [confirmed] : decision.PendingEntityIds;
        candidates.Should().Contain(previous, "the previous resolver's entity is a candidate for the new mention");
    }
    [Fact]
    public async Task Disabled_mode_creates_no_identity_decisions_bindings_or_scope_locks()
    {
        using var host = Host(enabled: false); using var scope = host.CreateScope(); await Ingest(scope.ServiceProvider, Input());
        (await Count("(:IdentityDecision)")).Should().Be(0);
        (await Count("(:IdentityFactBinding)")).Should().Be(0);
        (await Count("(:IdentityEvidenceScopeLock)")).Should().Be(0);
    }
    [Fact]
    public async Task Identical_undisambiguated_mentions_in_one_batch_do_not_authorize_one_identity()
    {
        using var host = Host(); using var scope = host.CreateScope(); var input = Input("Córdoba", "LOCATION");
        await Ingest(scope.ServiceProvider, input with { Entities = [input.Entities[0], input.Entities[0]] });
        (await Count("(:IdentityDecision)")).Should().Be(2);
        (await Count("(:Entity)")).Should().Be(2);
        (await Count("(:IdentityFactBinding)")).Should().Be(0);
    }
    [Fact]
    public async Task All_original_facts_survive_optional_semantic_within_extraction_deduplication()
    {
        using var host = Host(); using var scope = host.CreateScope(); var input = Input();
        await Ingest(scope.ServiceProvider, input with
        {
            Facts = [input.Facts[0] with { Predicate = "requires", Object = "my physical presence" },
                input.Facts[0] with { Predicate = "requires", Object = "my physical presence in Córdoba" }]
        });
        (await Count("(:Fact)")).Should().Be(2);
        (await Count("(:IdentityFactBinding)")).Should().Be(2);
    }
    [Fact]
    public async Task Display_source_key_collisions_do_not_lose_final_fact_role_bindings()
    {
        using var host = Host(); using var scope = host.CreateScope(); var input = Input();
        await Ingest(scope.ServiceProvider, input with
        {
            Entities = [input.Entities[0] with { Name = "Acme go" }, input.Entities[0] with { Name = "Acme" }],
            Facts = [input.Facts[0] with { Subject = "Acme go", Predicate = "live", Object = "soon" },
                input.Facts[0] with { Subject = "Acme", Predicate = "go live", Object = "soon" }]
        });
        (await Count("(:Fact)")).Should().Be(2);
        (await Count("(:IdentityFactBinding)")).Should().Be(2);
    }
    [Fact]
    public async Task Original_observation_has_graph_provenance_only_to_its_owned_root_message()
    {
        using var host = Host(); using var scope = host.CreateScope(); await Ingest(scope.ServiceProvider, Input());
        (await Count("(:Entity)-[:EXTRACTED_FROM]->(:Message {id:'source'})")).Should().Be(1);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Foreign_source_roots_cannot_create_entities_or_facts_even_without_mentions(bool withMention)
    {
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) SET c.user_id='other'"); });
        using var host = Host(); using var scope = host.CreateScope(); var input = Input();
        if (!withMention) input = input with { Entities = [] };
        var action = () => Ingest(scope.ServiceProvider, input);
        await action.Should().ThrowAsync<Exception>();
        (await Count("(:IdentityDecision)")).Should().Be(0);
        (await Count("(:Entity)")).Should().Be(0);
        (await Count("(:Fact)")).Should().Be(0);
        (await Count("(:IdentityFactBinding)")).Should().Be(0);
    }

    [Fact]
    public async Task Caller_owned_outer_transactions_are_rejected_without_ingestion_side_effects()
    {
        using var host = Host(); using var scope = host.CreateScope();
        var atomic = (INeo4jAtomicTransactionRunner)fixture.TransactionRunner;
        var action = () => atomic.ExecuteAtomicWriteAsync(async _ => { await Ingest(scope.ServiceProvider, Input()); return true; });
        await action.Should().ThrowAsync<NotSupportedException>();
        atomic.HasActiveWriteTransaction.Should().BeFalse();
        (await Count("(:Entity)")).Should().Be(0);
        (await Count("(:Fact)")).Should().Be(0);
        (await Count("(:IdentityDecision)")).Should().Be(0);
    }

    [Theory]
    [InlineData(true, true)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(false, false)]
    public async Task Explicit_shared_root_permission_is_independent_of_extracted_mentions(bool includeShared, bool withMention)
    {
        await fixture.TransactionRunner.WriteAsync(async runner =>
        { await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) REMOVE c.user_id"); });
        using var host = Host(); using var scope = host.CreateScope();
        var input = Input(); if (!withMention) input = input with { Entities = [] };
        var action = () => Ingest(scope.ServiceProvider, input, MemoryScope.For("pablito", includeShared));
        if (includeShared)
        {
            await action();
            (await Count("(:Fact {owner_id:'pablito'})")).Should().Be(1);
            (await Count("(:IdentityDecision)")).Should().Be(withMention ? 1 : 0);
        }
        else
        {
            await action.Should().ThrowAsync<Exception>();
            (await Count("(:Fact)")).Should().Be(0);
            (await Count("(:Entity)")).Should().Be(0);
            (await Count("(:IdentityDecision)")).Should().Be(0);
        }
    }

    [Theory]
    [InlineData("pablito", false)] [InlineData("*", false)] [InlineData("**", false)]
    [InlineData("pablito", true)] [InlineData("*", true)] [InlineData("**", true)]
    public async Task Owner_erasure_removes_identity_receipts_and_support_without_erasing_other_scopes(string erasedOwner, bool upgradeVersionTwo)
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var facts = services.GetRequiredService<IFactRepository>();
        foreach (var owner in new string?[] { null, "pablito", "*", "**", "other" })
        {
            var key = owner is null ? "shared" : "owned:" + owner;
            var surface = "Private observation for " + key;
            var root = "external-source:" + key;
            var fact = await facts.UpsertAsync(new() { FactId = "fact:" + key, Subject = surface,
                Predicate = "is", Object = "original evidence", OwnerId = owner, Confidence = 1,
                SourceMessageIds = [root], CreatedAtUtc = DateTimeOffset.UnixEpoch });
            await decisions.SaveAsync(new()
            {
                Decision = new() { DecisionId = "decision:" + key, ObservationKey = "observation:" + key,
                    Observation = new() { EntityId = "entity:" + key, Name = surface, Type = "PERSON", OwnerId = owner,
                        Confidence = 1, SourceMessageIds = [root], CreatedAtUtc = DateTimeOffset.UnixEpoch },
                    Context = new() { SourceMessageIds = [root], Sources = [new() { SourceId = root,
                        Text = "Original sensitive source for " + key, OriginIds = [root] }] },
                    Policy = new(), Status = IdentityDecisionKind.New,
                    CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch },
                Bindings = [new() { FactId = fact.FactId, Role = IdentityFactRole.Subject }]
            }, owner);
            await services.GetRequiredService<IIdentityEvidenceRepository>().AssertNameNamespaceAsync(
                "entity:" + key, "directory", "fixture:host", root, owner);
        }
        if (upgradeVersionTwo)
        {
            // Recreate the previous extension's actual storage shape in this owned disposable fixture.
            await fixture.TransactionRunner.WriteAsync(async runner =>
            { await runner.RunAsync("MATCH (n) WHERE n.owner_scope IS NOT NULL REMOVE n.owner_id"); });
            var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
                "Schema/Migrations/ext/identity-evidence/0003_identity_owner_stamps.cypher"));
            for (var repeat = 0; repeat < 2; repeat++)
                foreach (var statement in migration.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        }
        await services.GetRequiredService<IMemoryOwnerDataService>().EraseAsync(erasedOwner);
        (await decisions.GetAsync("decision:owned:" + erasedOwner, erasedOwner)).Should().BeNull();
        var remaining = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (n) WHERE n.owner_scope = $ownerScope RETURN count(n) AS n",
                new { ownerScope = "owned:" + erasedOwner });
            return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]);
        });
        remaining.Should().Be(0, "identity receipts, revisions, bindings, assertions and lock rows belong to this owner too");
        foreach (var retained in new string?[] { null, "pablito", "*", "**", "other" }.Where(owner => owner != erasedOwner))
        {
            var key = retained is null ? "shared" : "owned:" + retained;
            (await decisions.GetAsync("decision:" + key, retained)).Should().NotBeNull();
            (await services.GetRequiredService<IEntityRepository>().GetByIdAsync("entity:" + key)).Should().NotBeNull();
            var retainedFacts = await facts.GetBySubjectAsync("Private observation for " + key,
                retained is null ? AgentMemory.Core.Services.SharedScopes.SharedOnly : MemoryScope.For(retained, false));
            retainedFacts.Should().ContainSingle();
        }
    }
    private static readonly EntityIdentityPolicy EventIdentityPolicy = new() { IdentityProperties = ["eventId"] };
    [Theory]
    [InlineData("pablito")] [InlineData("*")] [InlineData("**")]
    public async Task Owner_erasure_includes_reviewed_decisions_and_unresolved_relationship_claims(string erasedOwner)
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var entities = services.GetRequiredService<IEntityRepository>();
        foreach (var owner in new string?[] { erasedOwner, "retained-owner", null })
        {
            var key = owner is null ? "shared" : "owned:" + owner;
            var name = "Original mention for " + key;
            var root = "external-source:" + key;
            var decision = await decisions.SaveAsync(new()
            {
                Decision = new() { DecisionId = "reviewed:" + key, ObservationKey = "reviewed-observation:" + key,
                    Observation = new() { EntityId = "reviewed-entity:" + key, Name = name, Type = "PERSON", OwnerId = owner,
                        Confidence = 1, SourceMessageIds = [root], CreatedAtUtc = DateTimeOffset.UnixEpoch },
                    Context = new() { SourceMessageIds = [root], Sources = [new() { SourceId = root,
                        Text = "Original source for " + key, OriginIds = [root] }] },
                    Policy = new(), Status = IdentityDecisionKind.New,
                    CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch }
            }, owner);
            var target = await entities.UpsertAsync(new() { EntityId = "review-target:" + key, Name = "Reviewed person for " + key,
                Type = "PERSON", OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
            await decisions.ReviewAsync(new() { DecisionId = decision.DecisionId, OperationId = "confirm:" + key,
                ExpectedVersion = decision.Version, Action = IdentityReviewAction.Confirm, CandidateEntityId = target.EntityId,
                Actor = "fixture:owner", Reason = "Explicit owner-reviewed identity" }, owner);
            await decisions.SaveRelationshipObservationAsync(new() { ObservationId = "unresolved-claim:" + key,
                OwnerId = owner, SourceMessageIds = [root], SourceDecisionId = decision.DecisionId,
                Observation = new() { SourceEntity = name, TargetEntity = "Unresolved relative",
                    RelationshipType = "SISTER_OF", Description = "Original unresolved claim for " + key },
                CreatedAtUtc = DateTimeOffset.UnixEpoch }, owner);
            (await decisions.GetHistoryAsync(decision.DecisionId, owner)).Should().HaveCount(2);
        }

        await services.GetRequiredService<IMemoryOwnerDataService>().EraseAsync(erasedOwner);

        (await decisions.GetAsync("reviewed:owned:" + erasedOwner, erasedOwner)).Should().BeNull();
        (await decisions.GetHistoryAsync("reviewed:owned:" + erasedOwner, erasedOwner)).Should().BeEmpty();
        (await decisions.GetRelationshipObservationAsync("unresolved-claim:owned:" + erasedOwner, erasedOwner)).Should().BeNull();
        var remaining = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (n) WHERE n.owner_scope = $ownerScope RETURN count(n) AS n",
                new { ownerScope = "owned:" + erasedOwner });
            return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]);
        });
        remaining.Should().Be(0, "all revisions, original claims, support and scope infrastructure are owner data");
        foreach (var retained in new string?[] { "retained-owner", null })
        {
            var key = retained is null ? "shared" : "owned:" + retained;
            (await decisions.GetAsync("reviewed:" + key, retained))!.Version.Should().Be(2);
            (await decisions.GetHistoryAsync("reviewed:" + key, retained)).Should().HaveCount(2);
            var claim = await decisions.GetRelationshipObservationAsync("unresolved-claim:" + key, retained);
            claim.Should().NotBeNull();
            claim!.TargetDecisionId.Should().BeNull("unresolved support is retained without inventing an identity");
            claim.Observation.Description.Should().Be("Original unresolved claim for " + key);
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Dated_event_reaches_undated_location_and_presence_without_similarity(bool remote)
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var input = Input() with { Facts = [
            new() { Subject = "Acme go live", Predicate = "is scheduled", Object = "December 12, 2026", Confidence = 1,
                OccurredOn = DateTimeOffset.Parse("2026-12-12T00:00:00Z") },
            new() { Subject = "Acme go live", Predicate = "takes place in", Object = "Córdoba", Confidence = 1 },
            new() { Subject = "Acme go live", Predicate = "participation", Object = remote ? "remote is allowed" : "in person is required", Confidence = 1 }
        ] };
        await Ingest(services, input);
        var facts = services.GetRequiredService<IFactRepository>();
        var stored = await facts.GetBySubjectAsync("Acme go live", Scope);
        var dated = stored.Single(f => f.Predicate == "is scheduled");
        var details = await facts.GetEventDetailsAsync([dated.FactId], [dated.FactId], 8, Scope);
        details.Select(f => f.Object).Should().BeEquivalentTo("Córdoba", remote ? "remote is allowed" : "in person is required");
        details.Should().OnlyContain(f => f.OccurredOn == null && f.ValidFrom == null);
        details.Should().OnlyContain(f => f.Embedding == null, "traversal does not fabricate vector evidence");
        (await facts.GetEventDetailsAsync([dated.FactId], [], 1, Scope)).Should().ContainSingle();
        (await facts.GetEventDetailsAsync([dated.FactId], [], 8, MemoryScope.For("other-owner", false))).Should().BeEmpty();
        var eventId = (await StoredDecision()).Observation.EntityId;
        await fixture.TransactionRunner.WriteAsync(async runner =>
        { await runner.RunAsync("MATCH (e:Entity {id:$id}) SET e.invalidated_at=datetime()", new { id = eventId }); });
        (await facts.GetEventDetailsAsync([dated.FactId], [], 8, Scope)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_pending_event_candidate_does_not_supply_the_other_events_location()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go-live");
        var facts = services.GetRequiredService<IFactRepository>();
        var unrelated = await facts.UpsertAsync(new() { FactId = "unrelated-location", Subject = "Acme go-live",
            Predicate = "takes place in", Object = "Wrong city", OwnerId = "pablito", Confidence = 1,
            SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await facts.CreateAboutRelationshipAsync(unrelated.FactId, "existing");
        await Ingest(services, Input() with { Facts = [new() { Subject = "Acme go live", Predicate = "is on",
            Object = "December 12, 2026", OccurredOn = DateTimeOffset.Parse("2026-12-12T00:00:00Z"), Confidence = 1 }] });
        (await StoredDecision()).Status.Should().Be(IdentityDecisionKind.Pending);
        var dated = (await facts.GetBySubjectAsync("Acme go live", Scope)).Single();
        (await facts.GetEventDetailsAsync([dated.FactId], [], 8, Scope)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_confirmed_person_reaches_their_bound_facts_and_an_open_proposal_only_names_a_namesake()
    {
        // ILC-33: identity-aware recall for people reads confirmed identities only, owner-scoped, live only.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Tomás Pérez", "PERSON");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }, new() { Name = "Tomás Pérez", Type = "PERSON", Confidence = 1 }],
            Facts = [
                new() { Subject = "Valentina", Predicate = "will monitor", Object = "the invoice queue remotely", Confidence = 1 },
                new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial for the clerks", Confidence = 1 },
                new() { Subject = "Tomás Pérez", Predicate = "runs", Object = "the regression suite", Confidence = 1 }]
        });
        (await Count("(:IdentityDecision)-[:POSSIBLE_SAME_AS]->(:Entity {id: 'existing'})")).Should().Be(1, "precondition: Tomás Pérez is an open proposal");
        var facts = services.GetRequiredService<IFactRepository>();

        var people = await facts.GetPersonIdentitiesAsync(1000, Scope);
        var valentina = people.Where(p => p.Confirmed).Should().ContainSingle().Subject;
        valentina.Surfaces.Should().Contain("Valentina");
        // The open proposal's observation and the person it may be (seeded, no bound facts) are both listed, unconfirmed.
        people.Where(p => !p.Confirmed).Should().HaveCount(2).And.OnlyContain(p => p.Surfaces.Contains("Tomás Pérez"));
        var proposal = people.Single(p => !p.Confirmed && p.EntityId != "existing");
        (await facts.GetPersonDetailsAsync([proposal.EntityId], [], 8, Scope)).Should().BeEmpty("an open proposal's facts are never read");
        var details = await facts.GetPersonDetailsAsync([valentina.EntityId], [], 8, Scope);
        details.Select(f => f.Object).Should().BeEquivalentTo("the invoice queue remotely", "a video tutorial for the clerks");
        details.Should().OnlyContain(f => f.Embedding == null, "traversal does not fabricate vector evidence");
        (await facts.GetPersonDetailsAsync([valentina.EntityId], [details[0].FactId], 8, Scope)).Should().ContainSingle();
        (await facts.GetPersonDetailsAsync([valentina.EntityId], [], 1, Scope)).Should().ContainSingle();
        // REV2-2: the light first read lists every spelling, a name a bound fact used included, and nothing of another owner's.
        // REV2-2b: a person keeps the names its bindings saw; here one binding is made to have seen "Vale" on a person with
        // no names kept, as a store bound before 2.3.1 has them, so the read walks the person's bindings.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (b:IdentityFactBinding {owner_id:'pablito'})-[:RESOLVES_TO]->(p:Entity {id:$id}) WITH b, p LIMIT 1 " +
            "SET b.identity_observed_surface='Vale' REMOVE p.identity_surfaces", new { id = valentina.EntityId }); });
        (await facts.GetPersonNamesAsync(10_000, Scope)).Should().Contain(["Valentina", "Tomás Pérez", "Vale"]).And.OnlyHaveUniqueItems();
        (await facts.GetPersonNamesAsync(1, Scope)).Should().ContainSingle();
        var other = MemoryScope.For("other-owner", false);
        (await facts.GetPersonNamesAsync(10_000, other)).Should().BeEmpty();
        (await facts.GetPersonIdentitiesAsync(1000, other)).Should().BeEmpty();
        (await facts.GetPersonDetailsAsync([valentina.EntityId], [], 8, other)).Should().BeEmpty();
        await fixture.TransactionRunner.WriteAsync(async runner =>
        { await runner.RunAsync("MATCH (e:Entity {id:$id}) SET e.invalidated_at=datetime()", new { id = valentina.EntityId }); });
        (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().NotContain(p => p.EntityId == valentina.EntityId);
        (await facts.GetPersonDetailsAsync([valentina.EntityId], [], 8, Scope)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_names_page_and_the_named_read_agree_with_the_identities_and_details_reads()
    {
        // PEOPLE-READ-FEWER: recall's two reads give the people, names, named people and facts the three earlier reads gave.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Tomás Pérez", "PERSON");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }, new() { Name = "Tomás Pérez", Type = "PERSON", Confidence = 1 }],
            Facts = [
                new() { Subject = "Valentina", Predicate = "will monitor", Object = "the invoice queue remotely", Confidence = 1 },
                new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial for the clerks", Confidence = 1 },
                new() { Subject = "Tomás Pérez", Predicate = "runs", Object = "the regression suite", Confidence = 1 }]
        });
        var facts = services.GetRequiredService<IFactRepository>();
        var people = await facts.GetPersonIdentitiesAsync(1000, Scope);
        people.Should().HaveCount(3, "precondition: Valentina, the open proposal and the person it may be");

        var page = await facts.GetPersonNamesPageAsync(1000, Scope);
        page.BoundReached.Should().BeFalse();
        page.People.Select(p => (p.EntityId, string.Join("|", p.Surfaces), p.Complete))
            .Should().Equal(people.Select(p => (p.EntityId, string.Join("|", p.Surfaces), p.Complete)), "the same people and names, without the confirmation");
        var valentina = people.Single(p => p.Confirmed).EntityId;
        var proposal = people.Single(p => !p.Confirmed && p.EntityId != "existing").EntityId;

        // The open proposal and the person it may be are candidates the named read passes over.
        var named = await facts.GetNamedPersonDetailsAsync([proposal, "existing", valentina], [], 8, Scope);
        named.NamedIds.Should().Equal(valentina);
        named.Facts.Select(f => f.FactId).Should().Equal((await facts.GetPersonDetailsAsync([valentina], [], 8, Scope)).Select(f => f.FactId));
        named.Facts.Should().HaveCount(2).And.OnlyContain(f => f.Embedding == null, "traversal does not fabricate vector evidence");
        var nobody = await facts.GetNamedPersonDetailsAsync([proposal], [], 8, Scope);
        (nobody.NamedIds.Count, nobody.Facts.Count).Should().Be((0, 0), "nobody confirmed: one row, nobody named");
        (await facts.GetNamedPersonDetailsAsync([valentina], [named.Facts[0].FactId], 8, Scope)).Facts
            .Should().ContainSingle().Which.FactId.Should().Be(named.Facts[1].FactId);
        (await facts.GetNamedPersonDetailsAsync([valentina], [], 1, Scope)).Facts.Should().ContainSingle();

        var other = MemoryScope.For("other-owner", false);
        (await facts.GetPersonNamesPageAsync(1000, other)).People.Should().BeEmpty();
        (await facts.GetNamedPersonDetailsAsync([valentina], [], 8, other)).NamedIds.Should().BeEmpty();
        // With the bound reached nobody is listed: three people against a bound of three, then of four.
        var full = await facts.GetPersonNamesPageAsync(3, Scope);
        (full.BoundReached, full.People.Count).Should().Be((true, 0));
        (await facts.GetPersonNamesPageAsync(4, Scope)).People.Should().HaveCount(3);
    }

    /// <summary>
    /// IDENTITY-CONFIRMED-ALIAS (the fourth paid check, statement 53 in 4 of 4 runs): the writer referred "Vale" to the
    /// stored designer, identity confirmed it, and the short form stayed on the decision's observation only, which is not
    /// stored as an entity. A later "Vale" alone found nobody, so the writer wrote a new person. A confirmed person keeps
    /// the names it was seen under, a short form included; a lookup by such a name finds them, for their owner only. It is
    /// no name identity matches on by itself: the person's own aliases do not change, nor does the decision's target.
    /// </summary>
    [Fact]
    public async Task A_short_form_a_confirmed_reference_gave_a_person_finds_that_person_later()
    {
        // whos-who-v1 statements 8 and 11, under the Conversational preset's policies, as the paid runs had them.
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        const string designerTurn = "Valentina Ríos is the designer on Atlas.";
        const string valeTurn = "Vale finished the new checkout mock-ups today.";
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (a:Message {id:'turn-8', conversation_id:'conversation', content:$a, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(a) " +
            "CREATE (b:Message {id:'turn-11', conversation_id:'conversation', content:$b, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(b)",
            new { a = designerTurn, b = valeTurn }); });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina Ríos", Predicate = "is", Object = "the designer on Atlas", Confidence = 1 }]
        }, messageId: "turn-8", content: designerTurn);
        var facts = services.GetRequiredService<IFactRepository>();
        var designer = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;
        var input = new UnifiedExtractionResult
        {
            // The writer's reference under the short form: the mention keeps the stored name and the short form as its alias.
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1, Aliases = ["Vale"],
                Reference = new() { EntityId = designer, Quote = "Vale" } }],
            Facts = [new() { Subject = "Valentina Ríos", Predicate = "finished", Object = "the new checkout mock-ups", Confidence = 1 }]
        };
        await Ingest(services, input, messageId: "turn-11", content: valeTurn);
        (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle("precondition: the reference was confirmed");
        var entities = services.GetRequiredService<IEntityRepository>();

        (await entities.FindLiveBySeenNameAsync("vale", Scope)).Should().ContainSingle().Which.EntityId.Should().Be(designer);
        (await facts.GetPersonNamesAsync(10_000, Scope)).Should().Contain("Vale");
        (await entities.GetByIdAsync(designer))!.Aliases.Should().NotContain("Vale", "a seen name is not an alias identity matches on");
        (await entities.FindLiveBySeenNameAsync("Vale", MemoryScope.For("other-owner", false))).Should().BeEmpty();
        (await entities.FindLiveBySeenNameAsync("Valeria", Scope)).Should().BeEmpty();

        // The same write again (a retried journal entry) replays its decision: the kept name does not change its target.
        var decisions = await Count("(d:IdentityDecision)");
        await Ingest(services, input, messageId: "turn-11", content: valeTurn);
        (await Count("(d:IdentityDecision)")).Should().Be(decisions);
        (await entities.FindLiveBySeenNameAsync("Vale", Scope)).Should().ContainSingle();
    }

    [Fact]
    public async Task Every_live_person_makes_a_name_ambiguous_but_a_reviewed_proposal_s_observation_does_not()
    {
        // PR260-F4: a namesake with no bound facts (here an entity-only open proposal) still makes the name ambiguous; once
        // the proposal is confirmed by review, its leftover observation is not a person of its own.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:'source-2', conversation_id:'conversation', content:'Alex Kim called', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)"); });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Alex Kim", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Alex Kim", Predicate = "is moving to", Object = "Buenos Aires", Confidence = 1 }]
        });
        await Ingest(services, new UnifiedExtractionResult { Entities = [new() { Name = "Alex Kim", Type = "PERSON", Confidence = 1 }] },
            messageId: "source-2");
        var facts = services.GetRequiredService<IFactRepository>();
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var proposal = (await decisions.ListPendingAsync("pablito", 10)).Should().ContainSingle("precondition: the second Alex Kim is an open proposal").Subject;

        var people = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Where(p => p.Surfaces.Contains("Alex Kim")).ToList();
        people.Should().HaveCount(2, "the entity-only proposal has no bound facts but is a person all the same");
        var cousin = people.Should().ContainSingle(p => p.Confirmed).Subject;

        await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "confirm-alex", ExpectedVersion = proposal.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = cousin.EntityId, Actor = "fixture:owner", Reason = "the same cousin" }, "pablito");

        (await facts.GetPersonIdentitiesAsync(1000, Scope)).Where(p => p.Surfaces.Contains("Alex Kim"))
            .Should().ContainSingle("a confirmed proposal's observation is the person it was confirmed as").Which.EntityId.Should().Be(cousin.EntityId);
    }

    [Fact]
    public async Task A_review_that_would_hide_an_observation_later_mentions_were_confirmed_into_is_refused_and_names_them()
    {
        // RVW-REVIEW-STRANDS: the first "Acme go live" stays an open proposal, so its observation is stored as an entity
        // of its own; the next mention is confirmed into that observation. Confirming the first into another entity
        // hides the observation from every identity lookup, and the later mention's facts would go with it, silently.
        // Until such a review can move them, it is refused and names the decisions confirmed into the observation.
        string? observationId = null;
        var model = Substitute.For<IIdentityAdjudicator>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            return observationId is not null
                ? "{\"decision\":\"same\",\"candidateId\":\"" + observationId + "\",\"evidence\":[{\"sourceId\":\"source-2\",\"quote\":\"Acme go live\"}]}"
                : "{\"decision\":\"uncertain\"}";
        });
        using var host = Host(identityPolicy: new() { AllowContextualConfirmation = true }, adjudicator: model);
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go-live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var first = await StoredDecision();
        first.Status.Should().Be(IdentityDecisionKind.Pending, "precondition: the first mention is an open proposal");
        observationId = first.Observation.EntityId;
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:'source-2', conversation_id:'conversation', content:'The Acme go live is on December 12, 2026', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)"); });
        await Ingest(services, Input(), messageId: "source-2");
        (await Count($"(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{observationId}'}})")).Should().BeGreaterThan(1,
            "precondition: the later mention was confirmed into the first mention's observation");

        var review = () => decisions.ReviewAsync(new() { DecisionId = first.DecisionId, OperationId = "confirm-acme", ExpectedVersion = first.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = "existing", Actor = "fixture:owner", Reason = "the same go-live" }, "pablito");

        (await review.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("confirmed into");
        (await decisions.GetAsync(first.DecisionId, "pablito"))!.Status.Should().Be(IdentityDecisionKind.Pending, "nothing of the refused review is applied");
        (await Count($"(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{observationId}'}})")).Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Owner_portability_brings_an_identity_store_back_whole()
    {
        // ILC-30: decisions, open proposals, fact bindings and evidence come back for the new owner, every reference
        // rewritten, through a JSON file as an export travels; the source owner is untouched and a second copy is possible.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var original = await StoredDecision();
        original.Status.Should().Be(IdentityDecisionKind.Pending, "the seeded entity leaves an open proposal to carry over");
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var exported = await owners.ExportAsync("pablito");
        exported.Format.Should().Be(OwnerMemoryExport.IdentityFormat);
        exported.IdentityState!.Nodes.Should().Contain(node => node.Label == "IdentityDecision");
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(exported))!;

        var imported = await owners.ImportAsync(file, "copy-owner");

        foreach (var label in new[] { "IdentityDecision", "IdentityDecisionRevision", "IdentityFactBinding", "IdentityEvidenceAssertion", "IdentityRelationshipObservation" })
            (await Count($"(:{label} {{owner_id: 'copy-owner'}})")).Should().Be(await Count($"(:{label} {{owner_id: 'pablito'}})"), label);
        foreach (var type in new[] { "RESOLVES_TO", "POSSIBLE_SAME_AS", "HAS_IDENTITY_BINDING", "DECIDED_BY", "HAS_IDENTITY_REVISION" })
            (await Count($"(a)-[:{type}]->(b) WHERE coalesce(a.owner_id, b.owner_id) = 'copy-owner'"))
                .Should().Be(await Count($"(a)-[:{type}]->(b) WHERE coalesce(a.owner_id, b.owner_id) = 'pablito'"), type);
        (await decisions.ListPendingAsync("copy-owner", 50)).Should().HaveCount((await decisions.ListPendingAsync("pablito", 50)).Count);
        var copy = await decisions.GetAsync(imported.Ids[original.DecisionId], "copy-owner");
        copy.Should().NotBeNull();
        copy!.Status.Should().Be(original.Status);
        copy.ObservationKey.Should().NotBe(original.ObservationKey);
        copy.DecisionId.Should().Be("identity-decision-" + copy.ObservationKey);
        copy.Observation.EntityId.Should().Be("identity-observation-" + copy.ObservationKey);
        copy.PendingEntityIds.Should().Equal(original.PendingEntityIds.Select(id => imported.Ids.GetValueOrDefault(id, id)));
        var source = await decisions.GetAsync(original.DecisionId, "pablito");
        source.Should().NotBeNull("the source owner is untouched");
        (source!.Status, source.ObservationKey, source.Version).Should().Be((original.Status, original.ObservationKey, original.Version));
        source.PendingEntityIds.Should().Equal(original.PendingEntityIds);
        await owners.Invoking(o => o.ImportAsync(file, "third-owner")).Should().NotThrowAsync("each copy gets its own keys");
        var empty = await owners.ExportAsync("empty-owner");
        empty.IdentityState.Should().BeNull("REV2-13: with no identity records the export stays format 1, readable by 2.2");
        empty.Format.Should().Be(OwnerMemoryExport.CurrentFormat); empty.Entities.Should().BeEmpty();
    }

    /// <summary>Links between one owner's nodes and another's, either way: an import must never make one.</summary>
    private Task<long> CrossOwnerLinks(string ownerA, string ownerB) =>
        Count($"(a)-[r]-(b) WHERE a.owner_id = '{ownerA}' AND b.owner_id = '{ownerB}'");

    [Fact]
    public async Task An_imported_store_can_be_imported_twice_reviewed_and_revoked_in_the_same_database()
    {
        // PR260-F5: a second import of the same file into the same owner is a second copy, not a failure half-way.
        // PR260-F8: an imported proposal can be reviewed: its source messages stayed behind, and the original owner's
        // messages in this database are not its review roots.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;

        var first = await owners.ImportAsync(file, "copy-owner");
        var second = await owners.ImportAsync(file, "copy-owner");

        var pending = await decisions.ListPendingAsync("copy-owner", 10);
        pending.Should().HaveCount(2, "each import is its own copy");
        var sourceDecisionId = (await StoredDecision()).DecisionId;
        var proposal = pending.Single(d => d.DecisionId == first.Ids[sourceDecisionId]);
        var reviewed = await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "confirm-copy",
            ExpectedVersion = proposal.Version, Action = IdentityReviewAction.Confirm, CandidateEntityId = first.Ids["existing"],
            Actor = "fixture:owner", Reason = "the same go-live" }, "copy-owner");
        reviewed.CurrentDecision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "revoke-copy",
            ExpectedVersion = reviewed.CurrentDecision.Version, Action = IdentityReviewAction.Revoke,
            Actor = "fixture:owner", Reason = "not the same after all" }, "copy-owner");
        second.Ids["existing"].Should().NotBe(first.Ids["existing"]);
        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);
        // REV1-S1: a binding's id follows its decision, fact and role, as binding makes it.
        var bindings = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {owner_id:'copy-owner'}) " +
            "RETURN b.id AS id, b.identity_decision_id AS decision, f.id AS fact, b.identity_fact_role AS role")).ToListAsync())
            .Select(row => (Id: ValueExtensions.As<string>(row["id"]), Decision: ValueExtensions.As<string>(row["decision"]),
                Fact: ValueExtensions.As<string>(row["fact"]), Role: ValueExtensions.As<string>(row["role"]))).ToList());
        bindings.Should().NotBeEmpty().And.OnlyContain(b => b.Id == Neo4jIdentityDecisionRepository.BindingId(b.Decision, b.Fact, b.Role));
    }

    [Fact]
    public async Task An_imported_confirmation_keeps_its_own_reserved_observation_target_fingerprint_and_receipt()
    {
        // PR260-F6: a confirmed decision reserves its observation's entity id without creating it; the copy reserves its
        // own, so revoking both never collides. PR260-F7: the target fingerprint and the receipt describe the imported
        // target, not the source's.
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        await Ingest(services, Input());
        var original = await StoredDecision();
        original.Status.Should().Be(IdentityDecisionKind.Confirmed, "precondition: a host key confirms the existing event");
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;

        file.IdentityState!.CurrentConfirmations.Should().Equal([original.DecisionId], "the target still matches its fingerprint");
        var imported = await owners.ImportAsync(file, "copy-owner");

        var copy = (await decisions.GetAsync(imported.Ids[original.DecisionId], "copy-owner"))!;
        copy.ConfirmedEntityId.Should().Be(imported.Ids["existing"]);
        copy.Observation.EntityId.Should().Be("identity-observation-" + copy.ObservationKey);
        copy.EvidenceJson.Should().NotContain("\"existing\"").And.Contain(imported.Ids["existing"]);
        var stored = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<string>((await (await runner.RunAsync(
            "MATCH (d:IdentityDecision {id:$id}) RETURN d.identity_target_snapshot AS s", new { id = copy.DecisionId })).SingleAsync())["s"]));
        var current = await fixture.TransactionRunner.ReadAsync(runner =>
            Neo4jIdentityDecisionRepository.TargetSnapshotAsync(runner, copy, copy.ConfirmedEntityId!, CancellationToken.None));
        stored.Should().Be(current, "the copy's fingerprint is its imported target's");

        foreach (var (decision, owner) in new[] { (copy, "copy-owner"), (original, "pablito") })
            await decisions.ReviewAsync(new() { DecisionId = decision.DecisionId, OperationId = "revoke-" + owner, ExpectedVersion = decision.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "revoke" }, owner);
        (await Count("(e:Entity {owner_id:'copy-owner'}) WHERE e.id = 'identity-observation-' + e.identity_observation_key")).Should().Be(1);
        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);
    }

    [Fact]
    public async Task An_identity_link_to_a_retired_entity_comes_back_to_a_retired_copy_never_to_the_source()
    {
        // PR260-F1: the open proposal's candidate was retired after the proposal; the export carries it as retired, and the
        // copy's proposal points at the copy's retired entity, never at the source owner's.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (e:Entity {id:'existing'}) SET e.invalidated_at = datetime()"); });
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;

        var imported = await owners.ImportAsync(file, "copy-owner");

        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);
        (await Count("(:IdentityDecision {owner_id:'copy-owner'})-[:POSSIBLE_SAME_AS]->(e:Entity {owner_id:'copy-owner'}) WHERE e.invalidated_at IS NOT NULL"))
            .Should().Be(1, "the proposal keeps its retired candidate, copied");
        imported.Ids.Should().ContainKey("existing");
    }

    [Fact]
    public async Task A_crafted_export_cannot_reach_another_owner()
    {
        // PR260-F9 and F10: import trusts no owner field, property or endpoint in the file. Owner fields are the
        // destination's, entities take identity properties only, and an endpoint that is neither imported nor shared is
        // never linked to. REV3-8: another owner's entity is left out exactly as a missing one is, so the result never
        // tells whether another owner holds an id.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "victim-entity", Name = "Victim", Type = "PERSON", OwnerId = "victim", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var honest = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
        var state = honest.IdentityState!;
        static OwnerGraphValue Text(string value) => new() { Kind = OwnerGraphValue.String, Text = value };

        var forged = honest with { IdentityState = state with
        {
            EntityProperties = [.. state.EntityProperties.Select(node => node with { Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
                { ["owner_id"] = Text("victim"), ["name"] = Text("Hijacked") } })],
            Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityDecision" ? node : node with { Properties =
                new Dictionary<string, OwnerGraphValue>(node.Properties) { ["owner_id"] = Text("victim"), ["owner_scope"] = Text("owned:victim") } })],
        } };
        state.EntityProperties.Should().NotBeEmpty("precondition: an entity carries identity properties");
        await owners.ImportAsync(forged, "crafted-owner");
        (await Count("(e:Entity) WHERE e.name = 'Hijacked' OR (e.owner_id = 'victim' AND e.id <> 'victim-entity')")).Should().Be(0);
        (await Count("(d:IdentityDecision {owner_id:'victim'})")).Should().Be(0);
        (await Count("(d:IdentityDecision {owner_id:'crafted-owner', owner_scope:'owned:crafted-owner'})")).Should().Be(1);

        var decision = state.Nodes.First(node => node.Label == "IdentityDecision").Key;
        var linked = honest with { IdentityState = state with { Edges = [.. state.Edges,
            new() { Type = "POSSIBLE_SAME_AS", FromLabel = "IdentityDecision", From = decision, ToLabel = "Entity", To = "victim-entity",
                Properties = new Dictionary<string, OwnerGraphValue>() }] } };
        var toVictim = await owners.ImportAsync(linked, "crafted-owner-2");
        var nowhere = await owners.ImportAsync(honest with { IdentityState = state with { Edges = [.. state.Edges,
            new() { Type = "POSSIBLE_SAME_AS", FromLabel = "IdentityDecision", From = decision, ToLabel = "Entity", To = "no-such-entity",
                Properties = new Dictionary<string, OwnerGraphValue>() }] } }, "crafted-owner-2b");
        toVictim.Written.Should().BeEquivalentTo(nowhere.Written, "another owner's entity and a missing one give the same answer");
        toVictim.Written.Should().ContainKey("skipped:identity-links");
        var plain = honest with
        {
            IdentityState = null, Format = OwnerMemoryExport.CurrentFormat,
            Relationships = [.. honest.Relationships, new() { RelationshipId = "forged", SourceEntityId = "existing", TargetEntityId = "victim-entity",
                RelationshipType = "KNOWS", Confidence = 1, OwnerId = "pablito", CreatedAtUtc = DateTimeOffset.UnixEpoch }],
        };
        (await owners.ImportAsync(plain, "crafted-owner-3")).Written.Should().ContainKey("skipped:relationships");
        var about = honest with { IdentityState = null, Format = OwnerMemoryExport.CurrentFormat,
            About = [.. honest.About, new MemoryLink(honest.Facts[0].FactId, "victim-entity")] };
        (await owners.ImportAsync(about, "crafted-owner-4")).Written.Should().ContainKey("skipped:about");
        // A decision whose own record names another owner would make the copy's reviews read that owner's scope.
        var renamed = honest with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityDecision" ? node : node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
            { ["identity_record_json"] = Text(node.Properties["identity_record_json"].Text!.Replace("\"OwnerId\":\"pablito\"", "\"OwnerId\":\"victim\"")) },
        })] } };
        renamed.IdentityState!.Nodes.First(node => node.Label == "IdentityDecision").Properties["identity_record_json"].Text
            .Should().Contain("\"OwnerId\":\"victim\"", "precondition: the record names its owner");
        await owners.Invoking(o => o.ImportAsync(renamed, "crafted-owner-5")).Should().ThrowAsync<ArgumentException>();
        // An entity named only inside a decision's record, with no link to it, is checked like a link's end.
        var named = honest with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityDecision" ? node : node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
            { ["identity_record_json"] = Text(node.Properties["identity_record_json"].Text!.Replace("\"existing\"", "\"victim-entity\"")) },
        })] } };
        named.IdentityState!.Nodes.First(node => node.Label == "IdentityDecision").Properties["identity_record_json"].Text
            .Should().Contain("\"victim-entity\"", "precondition: the record names its pending candidate");
        (await owners.ImportAsync(named, "crafted-owner-6")).Written.Should().ContainKey("identity:candidates-not-in-store");
        // REV1-M5: a malformed value anywhere stops the import before anything is written.
        var malformed = honest with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityDecision" ? node : node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["created_at"] = new() { Kind = OwnerGraphValue.DateTime, Text = "not a date" } },
        })] } };
        await owners.Invoking(o => o.ImportAsync(malformed, "crafted-owner-7")).Should().ThrowAsync<ArgumentException>();
        // REV2-8: a record carried twice, or one that is not an identity record, stops the import before anything is written.
        var twice = honest with { IdentityState = state with { Nodes = [.. state.Nodes, state.Nodes.First(node => node.Label == "IdentityDecisionRevision")] } };
        await owners.Invoking(o => o.ImportAsync(twice, "crafted-owner-8")).Should().ThrowAsync<ArgumentException>();
        var notARecord = honest with { IdentityState = state with { Nodes = [.. state.Nodes,
            new OwnerGraphNode { Label = "Entity", Key = "smuggled-entity", Properties = new Dictionary<string, OwnerGraphValue>() }] } };
        await owners.Invoking(o => o.ImportAsync(notARecord, "crafted-owner-9")).Should().ThrowAsync<ArgumentException>();
        foreach (var owner in new[] { "crafted-owner-5", "crafted-owner-7", "crafted-owner-8", "crafted-owner-9" })
            (await Count($"(n {{owner_id:'{owner}'}})")).Should().Be(0, $"{owner}: nothing is written before the endpoints are checked");
        (await Count("(a)-[r]-(:Entity {id:'victim-entity'})")).Should().Be(0);
    }

    private static OwnerGraphValue GraphText(string value) => new() { Kind = OwnerGraphValue.String, Text = value };
    private async Task<OwnerMemoryExport> ExportFile(IServiceProvider services) => JsonSerializer.Deserialize<OwnerMemoryExport>(
        JsonSerializer.Serialize(await services.GetRequiredService<IMemoryOwnerDataService>().ExportAsync("pablito")))!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_merged_candidate_comes_back_merged_into_its_copy_or_into_itself(bool targetExported)
    {
        // PR260-F1: a retired copy keeps how it was retired; merged into something the file does not carry, it is merged
        // into itself rather than into the source owner's entity or into nothing. A malformed date stops the import first.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        if (targetExported)
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            { EntityId = "winner", Name = "Acme launch", Type = "EVENT", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await fixture.TransactionRunner.WriteAsync(async runner =>
        { await runner.RunAsync("MATCH (e:Entity {id:'existing'}) SET e.merged_into = $into", new { into = targetExported ? "winner" : "gone" }); });
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = await ExportFile(services);

        var imported = await owners.ImportAsync(file, "copy-owner");

        var copy = imported.Ids["existing"];
        var mergedInto = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<string>((await (await runner.RunAsync(
            "MATCH (e:Entity {id:$id, owner_id:'copy-owner'}) RETURN e.merged_into AS m", new { id = copy })).SingleAsync())["m"]));
        mergedInto.Should().Be(targetExported ? imported.Ids["winner"] : copy);
        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);

        var broken = file with { IdentityState = file.IdentityState! with { Retirements = [.. file.IdentityState.Retirements.Select(node => node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
            { ["invalidated_at"] = new() { Kind = OwnerGraphValue.DateTime, Text = "not a date" } },
        })] } };
        await owners.Invoking(o => o.ImportAsync(broken, "broken-owner")).Should().ThrowAsync<ArgumentException>();
        (await Count("(n {owner_id:'broken-owner'})")).Should().Be(0, "the date is checked before anything is written");
    }

    [Fact]
    public async Task A_link_to_an_entity_this_store_does_not_hold_is_left_out_and_an_undeclared_property_dropped()
    {
        // PR260-F10/F9: 2.2.0 made such a link to a bare node it created; now it is left out and counted, in either format.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var honest = await ExportFile(services);
        var state = honest.IdentityState!;

        var plain = honest with
        {
            IdentityState = null, Format = OwnerMemoryExport.CurrentFormat,
            Relationships = [.. honest.Relationships, new() { RelationshipId = "to-nowhere", SourceEntityId = "existing", TargetEntityId = "nowhere-entity",
                RelationshipType = "KNOWS", Confidence = 1, OwnerId = "pablito", CreatedAtUtc = DateTimeOffset.UnixEpoch }],
        };
        (await owners.ImportAsync(plain, "copy-owner")).Written["skipped:relationships"].Should().Be(1);

        var decision = state.Nodes.First(node => node.Label == "IdentityDecision").Key;
        var full = honest with { IdentityState = state with
        {
            Edges = [.. state.Edges, new() { Type = "POSSIBLE_SAME_AS", FromLabel = "IdentityDecision", From = decision, ToLabel = "Entity",
                To = "nowhere-entity", Properties = new Dictionary<string, OwnerGraphValue>() }],
            Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityDecision" ? node : node with
                { Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["smuggled"] = GraphText("x") } })],
        } };
        var written = (await owners.ImportAsync(full, "copy-owner-2")).Written;
        written["skipped:identity-links"].Should().Be(1);
        written["identity:properties-dropped"].Should().Be(1);
        (await Count("(n {id:'nowhere-entity'})")).Should().Be(0, "no bare node is made for a missing end");
        (await Count("(d:IdentityDecision) WHERE d.smuggled IS NOT NULL")).Should().Be(0);
    }

    [Fact]
    public async Task A_confirmation_stale_at_export_stays_stale_in_the_copy()
    {
        // PR260-F7: only a confirmation whose target still matched at export gets its imported target's fingerprint; a
        // stale one needs re-evaluation in the copy, as in the source.
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        await Ingest(services, Input());
        var original = await StoredDecision();
        original.Status.Should().Be(IdentityDecisionKind.Confirmed, "precondition");
        await fixture.TransactionRunner.WriteAsync(async runner =>
        { await runner.RunAsync("MATCH (e:Entity {id:'existing'}) SET e.description = 'changed after the confirmation'"); });
        var file = await ExportFile(services);
        file.IdentityState!.CurrentConfirmations.Should().BeEmpty();

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        var copy = (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(imported.Ids[original.DecisionId], "copy-owner"))!;
        var stored = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<string?>((await (await runner.RunAsync(
            "MATCH (d:IdentityDecision {id:$id}) RETURN d.identity_target_snapshot AS s", new { id = copy.DecisionId })).SingleAsync())["s"]));
        var current = await fixture.TransactionRunner.ReadAsync(runner =>
            Neo4jIdentityDecisionRepository.TargetSnapshotAsync(runner, copy, copy.ConfirmedEntityId!, CancellationToken.None));
        stored.Should().NotBe(current);
    }

    [Fact]
    public async Task A_contextual_confirmation_comes_back_with_its_imported_candidates_fingerprints()
    {
        // PR260-F7: a confirmation from context keeps its candidates' fingerprints in its receipt, keyed by candidate id;
        // the copy's are keyed by the imported candidates and match them.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var target = await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "pepe", Name = "Pepe", Type = "PERSON", OwnerId = "pablito", Description = "Directory card", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var candidates = await services.GetRequiredService<Neo4jIdentityEvidenceRepository>().FindExactCandidatesAsync(new()
        { Name = "Pepe", Type = "PERSON", OwnerId = "pablito", Limit = 12 });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:'pepe-message', conversation_id:'conversation', content:'Pepe is arriving.'}), (c)-[:HAS_MESSAGE]->(m)"); });
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var saved = await decisions.SaveAsync(new IdentityDecisionWrite { ExpectedCandidates = candidates.Candidates, Decision = new()
        {
            DecisionId = Guid.NewGuid().ToString("N"), ObservationKey = Guid.NewGuid().ToString("N"),
            Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = target.EntityId, Policy = new() { AllowContextualConfirmation = true },
            ContextualEvidence = new() { Verdict = IdentityAdjudicationVerdict.Same, CandidateId = target.EntityId,
                Citations = [new() { SourceId = "pepe-message", Quote = "Pepe is arriving." }] },
            Observation = new() { EntityId = Guid.NewGuid().ToString("N"), OwnerId = "pablito", Name = "Pepe", Type = "PERSON", Confidence = 1,
                SourceMessageIds = ["pepe-message"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Context = new() { SourceMessageIds = ["pepe-message"], Sources = [new() { SourceId = "pepe-message", Text = "Pepe is arriving.", OriginIds = ["pepe-message"] }] },
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch
        } }, "pablito");
        saved.Status.Should().Be(IdentityDecisionKind.Confirmed, "precondition: confirmed from context");
        Neo4jIdentityDecisionRepository.ReadContextualSnapshots((await decisions.GetAsync(saved.DecisionId, "pablito"))!)
            .Should().ContainKey(target.EntityId, "precondition: the receipt keeps the candidates' fingerprints");
        var file = await ExportFile(services);
        file.IdentityState!.CurrentConfirmations.Should().Contain(saved.DecisionId);

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        var copy = (await decisions.GetAsync(imported.Ids[saved.DecisionId], "copy-owner"))!;
        var snapshots = Neo4jIdentityDecisionRepository.ReadContextualSnapshots(copy);
        snapshots.Should().NotBeNull().And.ContainKey(imported.Ids["pepe"]);
        snapshots!.Keys.Should().OnlyContain(id => imported.Ids.Values.Contains(id), "every fingerprint is keyed by an imported candidate");
        var now = await fixture.TransactionRunner.ReadAsync(runner =>
            Neo4jIdentityDecisionRepository.CandidateSnapshotsAsync(runner, copy, snapshots.Keys, CancellationToken.None));
        now.Should().BeEquivalentTo(snapshots);
    }

    [Fact]
    public async Task A_decision_can_be_reviewed_after_its_fact_is_said_again_or_imported_into_its_own_owner()
    {
        // PR260-N1: a fact said again keeps every message it was said in. Replacing them dropped the message an earlier
        // decision binds through, so reviewing that decision failed; so did importing a store into its own owner.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:'source-2', conversation_id:'conversation', content:'The Acme go live is on December 12, 2026', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)"); });
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        await Ingest(services, Input(), messageId: "source-2");
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var original = (await decisions.ListPendingAsync("pablito", 10)).Single(d => d.Context.SourceMessageIds.Contains("source"));
        await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(await ExportFile(services), "pablito");

        var reviewed = await decisions.ReviewAsync(new() { DecisionId = original.DecisionId, OperationId = "confirm-original",
            ExpectedVersion = original.Version, Action = IdentityReviewAction.Confirm, CandidateEntityId = "existing",
            Actor = "fixture:owner", Reason = "the same go-live" }, "pablito");

        reviewed.CurrentDecision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        (await services.GetRequiredService<IFactRepository>().GetBySubjectAsync("Acme go live", Scope)).Single().SourceMessageIds
            .Should().Equal(["source-2"], "REV1-M6: a fact keeps its latest source, as dates and edge ending expect; review binds through the binding");
    }

    [Fact]
    public async Task An_imported_decision_s_observation_carries_the_destination_model_s_vector_and_its_history_none()
    {
        // PR260-N2: the export's vectors are the source model's; a revocation in the copy writes the observation's vector.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var tampered = file with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node =>
            node.Label is not ("IdentityDecision" or "IdentityDecisionRevision") ? node : node with
            {
                Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["identity_record_json"] = GraphText(
                    System.Text.RegularExpressions.Regex.Replace(node.Properties["identity_record_json"].Text!, "\"Embedding\":(null|\\[[^\\]]*\\])", "\"Embedding\":[9,9,9,9]")) },
            })] } };
        var decisionKey = state.Nodes.First(node => node.Label == "IdentityDecision").Key;
        tampered.IdentityState!.Nodes.First(node => node.Key == decisionKey).Properties["identity_record_json"].Text
            .Should().Contain("[9,9,9,9]", "precondition: the source vector is a different model's");

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(tampered, "copy-owner");

        var copy = (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(imported.Ids[decisionKey], "copy-owner"))!;
        copy.Observation.Embedding.Should().Equal([1f, 0f, 0f, 0f], "the destination model embeds the observation again");
        var history = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (r:IdentityDecisionRevision {owner_id:'copy-owner'}) RETURN r.identity_record_json AS json")).ToListAsync())
            .Select(row => ValueExtensions.As<string>(row["json"])).ToList());
        history.Should().NotBeEmpty().And.OnlyContain(json => JsonSerializer.Deserialize<IdentityDecision>(json)!.Observation.Embedding == null);
    }

    [Fact]
    public async Task Asserting_an_imported_key_again_is_the_same_evidence()
    {
        // PR260-N5: an imported assertion's id follows its content, as asserting makes it, so asserting the same key again
        // neither duplicates it nor moves the entity's evidence version (which a confirmation's fingerprint includes).
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        var evidence = services.GetRequiredService<IIdentityEvidenceRepository>();
        await evidence.AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        var alias = new VerifiedIdentityAlias { Surface = "Acme billing cutover", Namespace = "fixture:events", SourceId = "fixture:José+1" };
        await evidence.AssertAliasAsync("existing", alias, "fixture:directory", "pablito");
        await Ingest(services, Input());
        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(await ExportFile(services), "copy-owner");
        var copy = imported.Ids["existing"];
        async Task<(long Assertions, long Version)> Evidence() => await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var row = await (await runner.RunAsync("MATCH (e:Entity {id:$id}) RETURN COUNT { (e)-[:HAS_IDENTITY_EVIDENCE]->() } AS n, " +
                "coalesce(e.identity_evidence_version, 0) AS v", new { id = copy })).SingleAsync();
            return (ValueExtensions.As<long>(row["n"]), ValueExtensions.As<long>(row["v"]));
        });
        var before = await Evidence();
        before.Assertions.Should().BeGreaterThan(0, "precondition: the key came with the copy");

        await evidence.AssertKeyAsync(copy, HostProof().Keys[0], ["eventId"], "copy-owner");
        await evidence.AssertAliasAsync(copy, alias, "fixture:directory", "copy-owner");

        (await Evidence()).Should().Be(before, "REV1-L7: a value with escaping (José, +) is the same evidence too");
    }

    [Fact]
    public async Task An_imported_store_answers_every_identity_operation_as_its_source_does()
    {
        // Holding the same records is not enough: the copy must behave as the original. Each identity operation runs on the
        // source owner and on an imported copy in the same store, and must give the same answer.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Acme go live", Type = "EVENT", Confidence = 1 }, new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Acme go live", Predicate = "is on", Object = "December 12, 2026", Confidence = 1 },
                new() { Subject = "Valentina", Predicate = "will monitor", Object = "the invoice queue", Confidence = 1 }]
        });
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var evidence = services.GetRequiredService<IIdentityEvidenceRepository>();
        var facts = services.GetRequiredService<IFactRepository>();
        var imported = await owners.ImportAsync(await ExportFile(services), "copy-owner");

        async Task<List<string>> Run(string owner, string target)
        {
            var scope = MemoryScope.For(owner, false);
            var answers = new List<string>();
            var pending = await decisions.ListPendingAsync(owner, 10);
            answers.Add("pending: " + string.Join(",", pending.Select(d => d.Observation.Name + "/" + d.PendingEntityIds.Count)));
            var proposal = pending.Single();
            answers.Add("history: " + (await decisions.GetHistoryAsync(proposal.DecisionId, owner)).Count);
            var people = await facts.GetPersonIdentitiesAsync(1000, scope);
            answers.Add("people: " + string.Join(",", people.Select(p => $"{p.Surfaces[0]}/{p.Confirmed}/{p.Complete}").Order()));
            var details = await facts.GetPersonDetailsAsync([.. people.Where(p => p.Confirmed).Select(p => p.EntityId)], [], 8, scope);
            answers.Add("details: " + string.Join(",", details.Select(f => f.Object).Order()));
            var dated = (await facts.GetBySubjectAsync("Acme go live", scope)).Single();
            answers.Add("event details: " + (await facts.GetEventDetailsAsync([dated.FactId], [], 8, scope)).Count);
            var version = await EvidenceVersion(target);
            await evidence.AssertKeyAsync(target, HostProof().Keys[0], ["eventId"], owner);
            await evidence.AssertKeyAsync(target, HostProof().Keys[0], ["eventId"], owner);
            answers.Add("evidence versions added: " + (await EvidenceVersion(target) - version));
            var rejected = await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "reject-" + owner,
                ExpectedVersion = proposal.Version, Action = IdentityReviewAction.Reject, CandidateEntityId = proposal.PendingEntityIds.Single(),
                Actor = "fixture:owner", Reason = "not the same" }, owner);
            answers.Add("after reject: " + rejected.CurrentDecision.Status + ", pending " + (await decisions.ListPendingAsync(owner, 10)).Count);
            var again = await owners.ExportAsync(owner);
            answers.Add("re-export: " + string.Join(",", again.IdentityState!.Nodes.GroupBy(n => n.Label).Select(g => g.Key + "=" + g.Count()).Order()));
            return answers;
        }
        async Task<long> EvidenceVersion(string id) => await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<long>((await (await runner.RunAsync(
            "MATCH (e:Entity {id:$id}) RETURN coalesce(e.identity_evidence_version, 0) AS v", new { id })).SingleAsync())["v"]));

        var source = await Run("pablito", "existing");
        var copy = await Run("copy-owner", imported.Ids["existing"]);

        copy.Should().Equal(source);
        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);
    }

    [Fact]
    public async Task A_decision_record_s_own_ids_and_owner_are_the_copy_s_whatever_the_file_says()
    {
        // REV1-H1: the file's record may name another key's reserved observation or another decision id; the copy's record
        // names its own, so revoking it can never create an entity at an id another owner reserved.
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        await Ingest(services, Input());
        var original = await StoredDecision();
        var file = await ExportFile(services);
        var squatted = "identity-observation-" + new string('b', 64);
        var forged = file with { IdentityState = file.IdentityState! with { Nodes = [.. file.IdentityState.Nodes.Select(node =>
            node.Label != "IdentityDecision" ? node : node with
            {
                Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["identity_record_json"] = GraphText(
                    node.Properties["identity_record_json"].Text!.Replace(original.Observation.EntityId, squatted).Replace(original.DecisionId, "identity-decision-forged")) },
            })] } };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(forged, "copy-owner");

        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var copy = (await decisions.GetAsync(imported.Ids[original.DecisionId], "copy-owner"))!;
        copy.DecisionId.Should().Be(imported.Ids[original.DecisionId]);
        copy.Observation.EntityId.Should().Be("identity-observation-" + copy.ObservationKey);
        copy.Observation.OwnerId.Should().Be("copy-owner");
        await decisions.ReviewAsync(new() { DecisionId = copy.DecisionId, OperationId = "revoke-copy", ExpectedVersion = copy.Version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "revoke" }, "copy-owner");
        (await Count($"(e:Entity {{id:'{squatted}'}})")).Should().Be(0, "no entity is made at the reserved id the file named");
    }

    [Fact]
    public async Task Imported_memories_point_only_at_the_importing_owner_s_own_messages()
    {
        // REV1-H2: in every format, a source message id stays only when it is the importing owner's own message here; any
        // other (another owner's, or one this store does not hold) becomes the importing owner's marker, so recall never
        // quotes, dates or links to another owner's messages.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var honest = await ExportFile(services);
        var plain = honest with { IdentityState = null, Format = OwnerMemoryExport.CurrentFormat };
        var facts = services.GetRequiredService<IFactRepository>();

        await owners.ImportAsync(plain, "copy-owner");
        (await facts.GetBySubjectAsync("Acme go live", MemoryScope.For("copy-owner", false))).Single().SourceMessageIds
            .Should().OnlyContain(id => id.StartsWith("imported-message-"), "'source' is another owner's message");
        (await Count("(:Fact {owner_id:'copy-owner'})-[:EXTRACTED_FROM]->(:Message)")).Should().Be(0);

        await owners.ImportAsync(plain, "pablito");
        (await facts.GetBySubjectAsync("Acme go live", Scope)).Single().SourceMessageIds
            .Should().Equal(["source"], "a restore into the same owner keeps its own messages");
    }

    [Fact]
    public async Task A_failed_embedding_during_import_leaves_no_vector_rather_than_an_empty_one()
    {
        // REV1-L9: the embedding service answers a failure with an empty vector; the copy's observation then has none.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        services.GetRequiredService<IEmbeddingOrchestrator>().EmbedAsync("Acme go live", Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var decisionKey = file.IdentityState!.Nodes.First(node => node.Label == "IdentityDecision").Key;

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(imported.Ids[decisionKey], "copy-owner"))!
            .Observation.Embedding.Should().BeNull();
    }

    [Fact]
    public async Task Spellings_of_one_name_that_differ_only_in_case_count_once()
    {
        // REV1-L12: 64 case spellings of one name are one name, so the person's names are complete and recall still works.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var spellings = Enumerable.Range(0, 64).Select(mask => new string("Valeri".Select((c, i) =>
            (mask >> i & 1) == 1 ? char.ToUpperInvariant(c) : char.ToLowerInvariant(c)).ToArray())).ToList();
        await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "valeri", Name = "Valeri", Type = "PERSON", OwnerId = "pablito", Aliases = spellings, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

        var person = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Single(p => p.EntityId == "valeri");

        person.Complete.Should().BeTrue();
        person.Surfaces.Should().ContainSingle();
    }

    [Fact]
    public async Task An_older_export_whose_identity_was_merged_away_later_still_imports()
    {
        // REV2-1: a 2.2 export folds a mention into the identity it was confirmed as. Merged away since, that identity is
        // not exported; the mention comes back as its own entity instead of the whole import being refused.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "merged-identity", Name = "Acme go-live", Type = "EVENT", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MATCH (e:Entity {id:'merged-identity'}) SET e.merged_into = 'existing'"); });
        var honest = await ExportFile(services);
        var older = honest with { IdentityState = null, Format = OwnerMemoryExport.CurrentFormat, IdentityResolutions = [new MemoryLink("existing", "merged-identity")] };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(older, "copy-owner");

        imported.Ids["existing"].Should().NotBe("merged-identity", "the mention is its own entity, not folded into another owner's");
        (await Count($"(e:Entity {{id:'{imported.Ids["existing"]}', owner_id:'copy-owner'}})")).Should().Be(1);
        (await CrossOwnerLinks("copy-owner", "pablito")).Should().Be(0);
    }

    [Fact]
    public async Task A_proposal_whose_candidates_stay_behind_stands_on_its_own_in_the_copy()
    {
        // REV2-3: moved to a store that does not hold its candidate (here a shared entity it lacks), the proposal cannot be
        // proposed there; it becomes New, as identity decides when no candidate exists, and the result says so.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        static string Moved(string id) => id == "existing" ? "gone-shared" : id;
        var moved = file with
        {
            Entities = [.. file.Entities.Where(entity => entity.EntityId != "existing")],
            About = [.. file.About.Select(link => new MemoryLink(link.From, Moved(link.To)))],
            IdentityState = state with
            {
                EntityProperties = [.. state.EntityProperties.Where(node => node.Key != "existing")],
                Edges = [.. state.Edges.Select(edge => edge with { From = Moved(edge.From), To = Moved(edge.To) })],
                Nodes = [.. state.Nodes.Select(node => node.Label is not ("IdentityDecision" or "IdentityDecisionRevision") ? node : node with
                {
                    Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
                    { ["identity_record_json"] = GraphText(node.Properties["identity_record_json"].Text!.Replace("\"existing\"", "\"gone-shared\"")) },
                })],
            },
        };
        var decisionKey = state.Nodes.First(node => node.Label == "IdentityDecision").Key;

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(moved, "copy-owner");

        imported.Written.Should().Contain("identity:proposals-without-candidates", 1);
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        (await decisions.ListPendingAsync("copy-owner", 10)).Should().BeEmpty();
        var copy = (await decisions.GetAsync(imported.Ids[decisionKey], "copy-owner"))!;
        copy.Status.Should().Be(IdentityDecisionKind.New);
        copy.Diagnostics.Should().Contain("identity_import_candidates_not_in_store");
    }

    [Fact]
    public async Task A_restore_into_the_same_owner_gets_new_keys_so_ingesting_a_message_again_decides_afresh()
    {
        // Owner decision 11-14 (REV2-4 removed): every import gets new keys, a restore into the same owner included, so the
        // documented limit holds: ingesting a restored message again makes a second decision, and does not fail.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var original = await StoredDecision();
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = await ExportFile(services);
        await owners.EraseAsync("pablito");
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("CREATE (c:Conversation {id:'conversation', user_id:'pablito'}), (m:Message {id:'source', conversation_id:'conversation', content:'The Acme go live is on December 12, 2026', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m)"); });

        var imported = await owners.ImportAsync(file, "pablito");

        imported.Ids[original.DecisionId].Should().NotBe(original.DecisionId);
        await services.Invoking(s => Ingest(s, Input())).Should().NotThrowAsync();
        (await Count("(d:IdentityDecision {owner_id:'pablito'})")).Should().Be(2, "the restored decision and the new one");
    }

    [Fact]
    public async Task Imported_binding_must_not_add_an_unrelated_source_to_a_real_one()
    {
        using var host = Host();
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var bindings = state.Nodes.Count(n => n.Label == "IdentityFactBinding");
        bindings.Should().BePositive();
        var edited = file with
        {
            Facts = [.. file.Facts.Select(f => f with { SourceMessageIds = ["source", "different"] })],
            IdentityState = state with
            {
                Nodes = [.. state.Nodes.Select(n => n.Label != "IdentityFactBinding" ? n : n with
                {
                    Properties = new Dictionary<string, OwnerGraphValue>(n.Properties)
                    {
                        ["identity_source_ids"] = new() { Kind = OwnerGraphValue.List, Items = [GraphText("source"), GraphText("different")] }
                    }
                })]
            }
        };
        var result = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(edited, "copy-owner");
        result.Written.Should().Contain("identity:bindings-dropped", bindings);
        (await Count("(:IdentityFactBinding {owner_id:'copy-owner'})")).Should().Be(0);
    }

    [Fact]
    public async Task A_binding_that_does_not_fit_its_fact_or_decision_is_left_out()
    {
        // REV2-9: a binding ties a fact said about its observed name to a decision whose sources it shares; one that does
        // not (here, a different name) is dropped and counted, not imported as the file says.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var bindings = state.Nodes.Count(node => node.Label == "IdentityFactBinding");
        bindings.Should().BePositive("precondition");
        var mismatched = file with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityFactBinding" ? node : node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["identity_observed_surface"] = GraphText("Someone else") },
        })] } };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(mismatched, "copy-owner");

        imported.Written.Should().Contain("identity:bindings-dropped", bindings);
        (await Count("(:IdentityFactBinding {owner_id:'copy-owner'})")).Should().Be(0);
    }

    [Fact]
    public async Task A_message_planted_at_an_import_marker_refuses_the_import()
    {
        // REV2-10: markers are predictable; a message already at one would take the copy's facts into someone else's
        // conversation, so the import stops before writing anything.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var marker = OwnerIdentityPortability.NewMessageId("copy-owner", "source");
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "CREATE (c:Conversation {id:'victim-conversation', user_id:'victim'}), (m:Message {id:$marker, conversation_id:'victim-conversation', content:'planted'}), (c)-[:HAS_MESSAGE]->(m)",
            new { marker }); });

        await services.GetRequiredService<IMemoryOwnerDataService>().Invoking(o => o.ImportAsync(file, "copy-owner")).Should().ThrowAsync<ArgumentException>();
        (await Count("(n {owner_id:'copy-owner'})")).Should().Be(0);
    }

    [Fact]
    public async Task Importing_a_fact_the_owner_already_holds_leaves_the_owners_fact_as_it_is()
    {
        // REV2-14: the owner holds "Acme go live is on December 12, 2026", live, said in its own message; the file holds the
        // same fact closed, from elsewhere. Merging would reopen, re-source or close the owner's fact; the import leaves it.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var closed = file with { IdentityState = null, Format = OwnerMemoryExport.CurrentFormat,
            Facts = [.. file.Facts.Select(fact => fact with { InvalidatedAtUtc = DateTimeOffset.Parse("2026-11-20T00:00:00Z"), SourceMessageIds = ["elsewhere"] })] };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(closed, "pablito");

        // REV5-2: the file's fact is closed, so it is history whose value the owner holds: left out, the owner's left as it is.
        imported.Written.Should().Contain("facts:history-left-out", 1);
        var fact = (await services.GetRequiredService<IFactRepository>().GetBySubjectAsync("Acme go live", Scope)).Single();
        fact.InvalidatedAtUtc.Should().BeNull();
        fact.SourceMessageIds.Should().Equal(["source"]);
    }

    [Fact]
    public async Task A_value_said_again_after_it_was_replaced_comes_back_current()
    {
        // REV3-1: Paris, then Berlin, then Paris again. The first Paris is a closed period, so the copy's live Paris is a
        // second fact, as in the source; it must not be taken for the closed one and dropped.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var facts = services.GetRequiredService<IFactRepository>();
        async Task<Fact> Said(string city, int day) => await facts.UpsertAsync(new()
        {
            FactId = "lives-" + city + "-" + day, Subject = "Alice", Predicate = "lives in", Object = city, Confidence = 1, OwnerId = "pablito",
            CreatedAtUtc = new DateTimeOffset(2025, 1, day, 0, 0, 0, TimeSpan.Zero),
        });
        var paris = await Said("Paris", 1);
        var berlin = await Said("Berlin", 2);
        (await facts.SupersedeAsync(paris.FactId, berlin.FactId, Scope)).Should().BeTrue();
        var again = await Said("Paris", 3);
        again.FactId.Should().NotBe(paris.FactId, "precondition: the source holds the second Paris as its own fact");
        (await facts.SupersedeAsync(berlin.FactId, again.FactId, Scope)).Should().BeTrue();
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = await ExportFile(services);

        var imported = await owners.ImportAsync(file, "copy-owner");

        imported.Written.Should().NotContainKey("facts:already-held");
        var copy = await facts.GetBySubjectAsync("Alice", MemoryScope.For("copy-owner", false));
        copy.Where(fact => fact.InvalidatedAtUtc is null).Should().ContainSingle().Which.Object.Should().Be("Paris");
        (await Count("(a:Fact {owner_id:'copy-owner'})-[:SUPERSEDED_BY]->(b:Fact {owner_id:'copy-owner'})")).Should().Be(2);
        (await Count("(f:Fact {owner_id:'copy-owner', period_key:''}) WHERE f.invalidated_at IS NOT NULL")).Should().Be(0,
            "a replaced value is a closed period in the copy too, so the owner saying it again starts a new one");
    }

    [Fact]
    public async Task Two_bindings_that_come_to_one_id_are_one_binding_in_the_copy()
    {
        // REV3-1: one decision, one fact, one role is one binding; a second such record in a file is left out instead of
        // stopping the import half-way on the binding id's constraint.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var binding = state.Nodes.First(node => node.Label == "IdentityFactBinding");
        var twin = binding with { Key = "twin-binding" };
        var doubled = file with { IdentityState = state with
        {
            Nodes = [.. state.Nodes, twin],
            Edges = [.. state.Edges, .. state.Edges.Where(edge => edge.From == binding.Key || edge.To == binding.Key)
                .Select(edge => edge with { From = edge.From == binding.Key ? twin.Key : edge.From, To = edge.To == binding.Key ? twin.Key : edge.To })],
        } };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(doubled, "copy-owner");

        imported.Written.Should().Contain("identity:bindings-dropped", 1);
        (await Count("(:IdentityFactBinding {owner_id:'copy-owner'})")).Should().Be(state.Nodes.Count(node => node.Label == "IdentityFactBinding"));
    }

    [Fact]
    public async Task A_confirmation_whose_target_stayed_behind_stands_on_its_own_observation()
    {
        // REV3-3: confirmed to an entity the destination does not hold (a shared one, in another database), the decision
        // comes back as a revocation leaves it: New, on its own observation entity, with its bindings resolved there, so
        // review can act on it.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var proposal = await StoredDecision();
        await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "confirm-acme", ExpectedVersion = proposal.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = "existing", Actor = "fixture:owner", Reason = "the same go-live" }, "pablito");
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        static string Moved(string id) => id == "existing" ? "gone-shared" : id;
        var moved = file with
        {
            Entities = [.. file.Entities.Where(entity => entity.EntityId != "existing")],
            About = [.. file.About.Select(link => new MemoryLink(link.From, Moved(link.To)))],
            IdentityState = state with
            {
                EntityProperties = [.. state.EntityProperties.Where(node => node.Key != "existing")],
                Edges = [.. state.Edges.Select(edge => edge with { From = Moved(edge.From), To = Moved(edge.To) })],
                Nodes = [.. state.Nodes.Select(node => node.Label is not ("IdentityDecision" or "IdentityDecisionRevision") ? node : node with
                {
                    Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
                    { ["identity_record_json"] = GraphText(node.Properties["identity_record_json"].Text!.Replace("\"existing\"", "\"gone-shared\"")) },
                })],
            },
        };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(moved, "copy-owner");

        imported.Written.Should().Contain("identity:confirmations-without-target", 1);
        var copy = (await decisions.GetAsync(imported.Ids[proposal.DecisionId], "copy-owner"))!;
        copy.Status.Should().Be(IdentityDecisionKind.New);
        copy.Diagnostics.Should().Contain("identity_import_target_not_in_store");
        var observation = copy.Observation.EntityId;
        (await Count($"(:IdentityDecision {{id:'{copy.DecisionId}'}})-[:RESOLVES_TO]->(:Entity {{id:'{observation}', owner_id:'copy-owner'}})")).Should().Be(1);
        var bindings = await Count("(:IdentityFactBinding {owner_id:'copy-owner'})");
        bindings.Should().BePositive("precondition: the confirmation has bound facts");
        (await Count($"(:IdentityFactBinding {{owner_id:'copy-owner'}})-[:RESOLVES_TO]->(:Entity {{id:'{observation}'}})")).Should().Be(bindings);
        (await Count("(d:IdentityDecision {owner_id:'copy-owner'}) WHERE d.identity_target_snapshot IS NOT NULL")).Should().Be(0);
    }

    [Fact]
    public async Task A_restore_whose_messages_stayed_behind_can_ingest_them_again()
    {
        // REV3-4: restored without its transcript, every source becomes a marker and no decision or relationship
        // observation keeps its original id; when the message comes back and is ingested again, it decides afresh instead
        // of finding a record with other sources and failing.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var input = new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Acme go live", Type = "EVENT", Confidence = 1 }, new() { Name = "Córdoba", Type = "LOCATION", Confidence = 1 }],
            Relationships = [new() { SourceEntity = "Acme go live", RelationshipType = "LOCATED_IN", TargetEntity = "Córdoba", Confidence = 1 }]
        };
        await Ingest(services, input);
        var original = await fixture.TransactionRunner.ReadAsync(async runner =>
            ValueExtensions.As<string>((await (await runner.RunAsync("MATCH (o:IdentityRelationshipObservation) RETURN o.id AS id")).SingleAsync())["id"]));
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = await ExportFile(services);
        await owners.EraseAsync("pablito");

        await owners.ImportAsync(file, "pablito");

        (await Count($"(:IdentityRelationshipObservation {{id:'{original}'}})")).Should().Be(0, "its sources are markers now");
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("MERGE (c:Conversation {id:'conversation'}) SET c.user_id = 'pablito' MERGE (m:Message {id:'source'}) SET m.conversation_id = 'conversation', m.content = 'The Acme go live is on December 12, 2026', m.session_id = 'scenario' MERGE (c)-[:HAS_MESSAGE]->(m)"); });
        await services.Invoking(s => Ingest(s, input)).Should().NotThrowAsync();
    }

    [Fact]
    public async Task An_imported_evidence_assertion_attaches_only_to_the_owners_own_entity()
    {
        // REV3-9: as asserting allows, evidence belongs on the owner's entities only; a file that hangs it on a shared entity
        // does not get that link.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("CREATE (:Entity {id:'shared-entity', name:'Shared', type:'EVENT', owner_key:'*'})"); });
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var assertion = new OwnerGraphNode { Label = "IdentityEvidenceAssertion", Key = "planted-assertion", Properties = new Dictionary<string, OwnerGraphValue>
        {
            ["assertion_kind"] = GraphText("Key"), ["namespace"] = GraphText("crm"), ["authority"] = GraphText("host"), ["source_id"] = GraphText("planted"),
            ["payload"] = GraphText("{}"), ["lookup_key"] = GraphText("crm:planted"), ["surface"] = GraphText("Shared"),
        } };
        var planted = file with { IdentityState = state with
        {
            Nodes = [.. state.Nodes, assertion],
            Edges = [.. state.Edges, new() { Type = "HAS_IDENTITY_EVIDENCE", FromLabel = "Entity", From = "shared-entity", ToLabel = "IdentityEvidenceAssertion",
                To = assertion.Key, Properties = new Dictionary<string, OwnerGraphValue>() }],
        } };

        await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(planted, "copy-owner");

        (await Count("(:Entity {id:'shared-entity'})-[:HAS_IDENTITY_EVIDENCE]->()")).Should().Be(0);
    }

    [Fact]
    public async Task Importing_a_fact_the_owner_retracted_leaves_it_retracted()
    {
        // REV4-3: the owner retracted the go-live date; an older backup still has it live. The import leaves the owner's
        // retraction, sources and closing as they are.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var backup = await ExportFile(services);
        var facts = services.GetRequiredService<IFactRepository>();
        var said = (await facts.GetBySubjectAsync("Acme go live", Scope)).Single();
        (await facts.InvalidateAsync(said.FactId, Scope)).Should().BeTrue();
        var retracted = (await facts.GetBySubjectAsync("Acme go live", Scope)).Single();

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(backup, "pablito");

        imported.Written.Should().Contain("facts:already-held", 1);
        var after = (await facts.GetBySubjectAsync("Acme go live", Scope)).Single();
        after.InvalidatedAtUtc.Should().Be(retracted.InvalidatedAtUtc);
        after.SourceMessageIds.Should().Equal(retracted.SourceMessageIds);
    }

    [Fact]
    public async Task A_shared_target_that_changed_keeps_the_confirmation_stale_in_the_copy()
    {
        // REV4-2: confirmed to a shared entity, then imported where that entity differs from what the source confirmed (as
        // in another database). The copy keeps the exported fingerprint, so the confirmation needs re-evaluation, as it
        // would in the source; it is not made current against an entity the source never confirmed.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var proposal = await StoredDecision();
        await decisions.ReviewAsync(new() { DecisionId = proposal.DecisionId, OperationId = "confirm-acme", ExpectedVersion = proposal.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = "existing", Actor = "fixture:owner", Reason = "the same go-live" }, "pablito");
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "CREATE (:Entity {id:'shared-acme', name:'Acme go live', type:'EVENT', owner_key:'*', description:'another database'})"); });
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        static string Moved(string id) => id == "existing" ? "shared-acme" : id;
        var moved = file with
        {
            Entities = [.. file.Entities.Where(entity => entity.EntityId != "existing")],
            About = [.. file.About.Select(link => new MemoryLink(link.From, Moved(link.To)))],
            IdentityState = state with
            {
                EntityProperties = [.. state.EntityProperties.Where(node => node.Key != "existing")],
                Edges = [.. state.Edges.Select(edge => edge with { From = Moved(edge.From), To = Moved(edge.To) })],
                Nodes = [.. state.Nodes.Select(node => node.Label is not ("IdentityDecision" or "IdentityDecisionRevision") ? node : node with
                {
                    Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
                    { ["identity_record_json"] = GraphText(node.Properties["identity_record_json"].Text!.Replace("\"existing\"", "\"shared-acme\"")) },
                })],
            },
        };
        var exported = state.Nodes.Single(node => node.Label == "IdentityDecision").Properties["identity_target_snapshot"].Text;
        state.CurrentConfirmations.Should().ContainSingle("precondition: the confirmation was current at export");

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(moved, "copy-owner");

        var copy = imported.Ids[proposal.DecisionId];
        var snapshot = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<string?>((await (await runner.RunAsync(
            "MATCH (d:IdentityDecision {id:$id}) RETURN d.identity_target_snapshot AS s", new { id = copy })).SingleAsync())["s"]));
        snapshot.Should().Be(exported, "the shared entity here is not the one the source confirmed");
    }

    [Fact]
    public async Task An_imported_decisions_id_follows_its_own_observation_key()
    {
        // REV4-5: whatever a file calls a decision, its id in the copy is the one its own key gives, as ingestion makes it.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var decision = state.Nodes.Single(node => node.Label == "IdentityDecision").Key;
        const string renamed = "identity-decision-not-its-key";
        string Renamed(string id) => id == decision ? renamed : id;
        var crafted = file with { IdentityState = state with
        {
            Nodes = [.. state.Nodes.Select(node => node with
            {
                Key = Renamed(node.Key),
                Properties = node.Properties.ToDictionary(pair => pair.Key, pair => pair.Value.Text == decision ? GraphText(renamed) : pair.Value),
            })],
            Edges = [.. state.Edges.Select(edge => edge with { From = Renamed(edge.From), To = Renamed(edge.To) })],
            CurrentConfirmations = [.. state.CurrentConfirmations.Select(Renamed)],
        } };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(crafted, "copy-owner");

        var copy = (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(imported.Ids[renamed], "copy-owner"))!;
        copy.DecisionId.Should().Be("identity-decision-" + copy.ObservationKey);
    }

    [Fact]
    public async Task No_message_can_take_an_import_marker_id()
    {
        // REV4-6: a message at an owner's import marker would become the source recall quotes for that owner's imported
        // memories; the store refuses such ids, so none can be planted after the import's own check.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var marker = OwnerIdentityPortability.NewMessageId("pablito", "source");
        var planted = new Message { MessageId = marker, ConversationId = "victim-conversation", SessionId = "victim", Role = "user",
            Content = "planted", TimestampUtc = DateTimeOffset.UnixEpoch };
        var messages = services.GetRequiredService<IMessageRepository>();

        await messages.Invoking(m => m.AddAsync(planted)).Should().ThrowAsync<ArgumentException>();
        await messages.Invoking(m => m.AddBatchAsync([planted])).Should().ThrowAsync<ArgumentException>();
        (await Count($"(m:Message {{id:'{marker}'}})")).Should().Be(0);
    }

    [Fact]
    public async Task A_relationship_end_that_is_not_an_entity_leaves_the_edge_out()
    {
        // REV5-1: a file whose relationship names one of its own facts as an entity must not make an ownerless entity
        // with that fact's new id: the edge is left out.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var factId = file.Facts[0].FactId;
        var crafted = file with
        {
            IdentityState = null, Format = OwnerMemoryExport.CurrentFormat,
            Relationships = [.. file.Relationships, new() { RelationshipId = "to-a-fact", SourceEntityId = factId, TargetEntityId = "existing",
                RelationshipType = "KNOWS", Confidence = 1, OwnerId = "pablito", CreatedAtUtc = DateTimeOffset.UnixEpoch }],
        };
        var ownerless = await Count("(e:Entity) WHERE e.owner_id IS NULL");

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(crafted, "copy-owner");

        imported.Written.Should().ContainKey("skipped:relationships");
        (await Count("(e:Entity) WHERE e.owner_id IS NULL")).Should().Be(ownerless);
        (await Count($"(e:Entity {{id:'{imported.Ids[factId]}'}})")).Should().Be(0);
    }

    private async Task<OwnerMemoryExport> MadridThenParis(IServiceProvider services)
    {
        var facts = services.GetRequiredService<IFactRepository>();
        async Task<Fact> Said(string city, int day) => await facts.UpsertAsync(new()
        {
            FactId = "lives-" + city, Subject = "Alice", Predicate = "lives in", Object = city, Confidence = 1, OwnerId = "pablito",
            CreatedAtUtc = new DateTimeOffset(2025, 1, day, 0, 0, 0, TimeSpan.Zero),
        });
        var madrid = await Said("Madrid", 1);
        var paris = await Said("Paris", 2);
        (await facts.SupersedeAsync(madrid.FactId, paris.FactId, Scope)).Should().BeTrue();
        return await ExportFile(services);
    }

    [Fact]
    public async Task Importing_the_same_file_again_adds_no_second_history()
    {
        // REV5-2: the second import holds Paris (the owner has it now); Madrid, replaced by Paris, is history the owner
        // already has, so it is not written again as a second closed Madrid.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var file = await MadridThenParis(services);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        await owners.ImportAsync(file, "copy-owner");

        var again = await owners.ImportAsync(file, "copy-owner");

        again.Written.Should().Contain("facts:already-held", 1).And.Contain("facts:history-left-out", 1);
        (await Count("(f:Fact {owner_id:'copy-owner', object:'Madrid'})")).Should().Be(1);
        (await Count("(:Fact {owner_id:'copy-owner'})-[:SUPERSEDED_BY]->(:Fact {owner_id:'copy-owner'})")).Should().Be(1);
    }

    [Fact]
    public async Task A_closed_fact_whose_value_the_owner_holds_live_is_left_out()
    {
        // REV5-2: the owner lives in Madrid now; the file says Madrid was replaced by Paris. The file's closed Madrid is
        // not the owner's live Madrid: it is left out, not taken as held, and the owner's fact is untouched.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var file = await MadridThenParis(services);
        var facts = services.GetRequiredService<IFactRepository>();
        var own = await facts.UpsertAsync(new()
        {
            FactId = "own-madrid", Subject = "Alice", Predicate = "lives in", Object = "Madrid", Confidence = 1, OwnerId = "copy-owner",
            CreatedAtUtc = new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero),
        });

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        imported.Written.Should().NotContainKey("facts:already-held");
        imported.Written.Should().Contain("facts:history-left-out", 1);
        (await Count($"(f:Fact {{id:'{own.FactId}'}}) WHERE f.invalidated_at IS NULL AND NOT (f)-[:SUPERSEDED_BY]->()")).Should().Be(1);
    }

    [Fact]
    public async Task An_imported_entity_links_to_the_owners_own_source_messages()
    {
        // REV5-6 (checked, already held): identity nominates candidates through an entity's links to its messages; the entity
        // write makes them for every source that is a message here, so a copy whose ids stayed the owner's own has them.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var sourced = file.Entities.First(entity => entity.SourceMessageIds.Contains("source"));

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "pablito");

        (await Count($"(:Entity {{id:'{imported.Ids[sourced.EntityId]}'}})-[:EXTRACTED_FROM]->(:Message {{id:'source'}})")).Should().Be(1);
    }

    [Fact]
    public async Task A_binding_with_an_unknown_role_is_left_out()
    {
        // REV5-7: a role is Subject or Object, as binding writes it; another would make every later review of the decision fail.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await Ingest(services, Input());
        var file = await ExportFile(services);
        var state = file.IdentityState!;
        var bindings = state.Nodes.Count(node => node.Label == "IdentityFactBinding");
        var crafted = file with { IdentityState = state with { Nodes = [.. state.Nodes.Select(node => node.Label != "IdentityFactBinding" ? node : node with
        {
            Properties = new Dictionary<string, OwnerGraphValue>(node.Properties) { ["identity_fact_role"] = GraphText("Foo") },
        })] } };

        var imported = await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(crafted, "copy-owner");

        imported.Written.Should().Contain("identity:bindings-dropped", bindings);
    }

    [Fact]
    public async Task A_person_whose_names_were_never_kept_is_read_through_its_bindings()
    {
        // REV2-2b review: a person bound before 2.3.1 and not bound since keeps no names; the read then walks its bindings,
        // so a spelling only a binding holds still makes a name ambiguous.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (f:Fact {owner_id:'pablito'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity) " +
            "SET b.identity_observed_surface = 'Vale', f.subject = 'Vale', f.subject_key = 'vale' REMOVE p.identity_surfaces"); });

        (await services.GetRequiredService<IFactRepository>().GetPersonNamesAsync(10_000, Scope)).Should().Contain("Vale");
    }

    [Fact]
    public async Task The_first_binding_to_a_person_with_no_kept_names_keeps_the_earlier_ones_too()
    {
        // REV2-2b review: a person bound before 2.3.1 has bindings but no kept names. The first new
        // binding must not leave it holding only the new name: that would hide the earlier spelling from the people read.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (f:Fact {owner_id:'pablito'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity) " +
            "CREATE (g:Fact) SET g = f {.*, id: 'surface-null-second-fact'} " +
            "SET b.identity_observed_surface = 'Vale', f.subject = 'Vale', f.subject_key = 'vale' REMOVE p.identity_surfaces"); });
        var bound = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (b:IdentityFactBinding {owner_id:'pablito'})-[:RESOLVES_TO]->(p:Entity) " +
            "RETURN b.identity_decision_id AS d, b.owner_scope AS s, b.identity_source_ids AS src, p.id AS p")).SingleAsync()));

        await fixture.TransactionRunner.WriteAsync(async runner => { await (await runner.RunAsync(
            AgentMemory.Neo4j.Queries.IdentityDecisionQueries.Bind, new
            {
                decisionId = ValueExtensions.As<string>(bound["d"]), ownerScope = ValueExtensions.As<string>(bound["s"]), ownerId = "pablito", includeShared = false,
                factId = "surface-null-second-fact", targetId = ValueExtensions.As<string>(bound["p"]), role = "Subject",
                bindingId = "surface-null-second-binding", surface = "Valentina", surfaceKey = "valentina",
                sourceIds = ValueExtensions.As<List<string>>(bound["src"]), createdAt = DateTimeOffset.UtcNow.ToString("O")
            })).ToListAsync(); });

        var kept = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<List<string>>((await (await runner.RunAsync(
            "MATCH (p:Entity {id: $id}) RETURN p.identity_surfaces AS s", new { id = ValueExtensions.As<string>(bound["p"]) })).SingleAsync())["s"]));
        kept.Should().BeEquivalentTo(["Vale", "Valentina"]);
    }

    [Fact]
    public async Task A_binding_to_a_shared_person_keeps_its_name_off_the_shared_node_and_away_from_other_owners()
    {
        // REV2-2b review 2: a shared person is read by every owner, so one owner's spelling is never written onto it and
        // only that owner reads it, through its own bindings.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (f:Fact {owner_id:'pablito'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity) " +
            "CREATE (s:Entity) SET s = p {.*, id: 'shared-valentina', owner_key: '*'} " +
            "REMOVE s.owner_id, s.identity_surfaces, s.identity_observation_key " +
            "CREATE (g:Fact) SET g = f {.*, id: 'shared-binding-fact', subject: 'Vale', subject_key: 'vale'}"); });
        var bound = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (b:IdentityFactBinding {owner_id:'pablito'}) RETURN b.identity_decision_id AS d, b.owner_scope AS s, b.identity_source_ids AS src")).SingleAsync()));

        await fixture.TransactionRunner.WriteAsync(async runner => { (await (await runner.RunAsync(
            AgentMemory.Neo4j.Queries.IdentityDecisionQueries.Bind, new
            {
                decisionId = ValueExtensions.As<string>(bound["d"]), ownerScope = ValueExtensions.As<string>(bound["s"]), ownerId = "pablito",
                includeShared = true, factId = "shared-binding-fact", targetId = "shared-valentina", role = "Subject",
                bindingId = "shared-binding", surface = "Vale", surfaceKey = "vale",
                sourceIds = ValueExtensions.As<List<string>>(bound["src"]), createdAt = DateTimeOffset.UtcNow.ToString("O")
            })).ToListAsync()).Should().ContainSingle(); });

        (await Count("(s:Entity {id:'shared-valentina'}) WHERE s.identity_surfaces IS NULL")).Should().Be(1);
        var facts = services.GetRequiredService<IFactRepository>();
        (await facts.GetPersonNamesAsync(10_000, MemoryScope.For("pablito", true))).Should().Contain("Vale");
        (await facts.GetPersonNamesAsync(10_000, MemoryScope.For("another-owner", true))).Should().Contain("Valentina").And.NotContain("Vale");
    }

    [Fact]
    public async Task A_copy_whose_kept_names_are_not_text_is_refused_before_anything_is_written()
    {
        // REV2-2b review 2: a later binding compares its name with the kept names, so they must be text.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        var file = await ExportFile(services);
        var broken = file with { IdentityState = file.IdentityState! with { EntityProperties = [.. file.IdentityState.EntityProperties.Select(node =>
            node.Properties.ContainsKey("identity_surfaces") ? node with
            {
                Properties = new Dictionary<string, OwnerGraphValue>(node.Properties)
                { ["identity_surfaces"] = new() { Kind = OwnerGraphValue.String, Text = "Vale" } },
            } : node)] } };
        broken.IdentityState!.EntityProperties.Should().Contain(node => node.Properties.ContainsKey("identity_surfaces"));

        await services.GetRequiredService<IMemoryOwnerDataService>().Invoking(o => o.ImportAsync(broken, "broken-owner"))
            .Should().ThrowAsync<ArgumentException>();
        (await Count("(n {owner_id:'broken-owner'})")).Should().Be(0, "the kept names are checked before anything is written");
    }

    [Fact]
    public async Task Binding_a_fact_keeps_the_name_it_saw_on_the_owned_person()
    {
        // REV2-2b: the people read takes a person's bound names from the person, so binding writes them there.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });

        var person = await fixture.TransactionRunner.ReadAsync(async runner => ValueExtensions.As<List<string>>((await (await runner.RunAsync(
            "MATCH (:IdentityFactBinding {owner_id:'pablito'})-[:RESOLVES_TO]->(p:Entity) RETURN p.identity_surfaces AS s")).SingleAsync())["s"]));
        person.Should().Equal(["Valentina"]);
    }

    [Fact]
    public async Task An_imported_person_carries_the_names_its_bindings_saw()
    {
        // REV2-2b: the copy rebuilds each person's bound names from the bindings it brings, so recall for people reads
        // the same names in the copy as in the source.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        // The fact said "Vale" and was bound to Valentina: binding and fact agree on the name, as Bind requires.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (f:Fact {owner_id:'pablito'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {owner_id:'pablito'}) " +
            "SET b.identity_observed_surface = 'Vale', f.subject = 'Vale', f.subject_key = 'vale'"); });
        var file = await ExportFile(services);

        await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        (await services.GetRequiredService<IFactRepository>().GetPersonNamesAsync(10_000, MemoryScope.For("copy-owner", false)))
            .Should().Contain("Vale");
    }

    [Fact]
    public async Task A_copy_keeps_the_names_its_source_kept_even_when_no_binding_carries_them()
    {
        // REV2-2b review: a name the source keeps from a binding that review moved elsewhere still makes that name ambiguous
        // in the source, so the copy keeps it too: the export carries the names, not only the bindings.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial", Confidence = 1 }]
        });
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (:IdentityFactBinding {owner_id:'pablito'})-[:RESOLVES_TO]->(p:Entity) SET p.identity_surfaces = p.identity_surfaces + 'Vale'"); });
        var file = await ExportFile(services);

        await services.GetRequiredService<IMemoryOwnerDataService>().ImportAsync(file, "copy-owner");

        (await services.GetRequiredService<IFactRepository>().GetPersonNamesAsync(10_000, MemoryScope.For("copy-owner", false)))
            .Should().Contain("Vale");
    }

    private static IdentityHostEvidence HostProof(string eventId = "ACME-2026") => new()
    {
        Keys = [new() { Namespace = "fixture:events", Authority = "fixture:directory", SourceId = "fixture:event:" + eventId,
            Values = new Dictionary<string, string> { ["eventId"] = eventId } }],
        Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "fixture:directory", SourceId = "fixture:event-kind" },
        NameNamespace = new() { Namespace = "fixture:events", Authority = "fixture:directory", SourceId = "fixture:event-names" }
    };
    private static IIdentityContextProvider HostProvider(IdentityHostEvidence evidence)
    {
        var host = Substitute.For<IIdentityContextProvider>();
        host.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(evidence);
        return host;
    }
    private async Task<IdentityDecision> StoredDecision() => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync("MATCH (d:IdentityDecision {owner_id:$owner}) RETURN d.identity_record_json AS value", new { owner = "pablito" });
        return JsonSerializer.Deserialize<IdentityDecision>(ValueExtensions.As<string>((await cursor.SingleAsync())["value"]))!;
    });

    [Fact]
    public async Task Verified_host_key_confirms_an_existing_target_outside_the_write_transaction()
    {
        var outside = false; var host = Substitute.For<IIdentityContextProvider>();
        host.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                outside = !((INeo4jAtomicTransactionRunner)fixture.TransactionRunner).HasActiveWriteTransaction;
                call.ArgAt<MemoryScope?>(2).Should().BeEquivalentTo(Scope);
                return HostProof();
            });
        using var provider = Host(hostContext: host, identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme billing cutover");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof().Keys[0], ["eventId"], "pablito");
        var original = await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing");
        var input = Input();
        await Ingest(services, input with { Entities = [input.Entities[0] with { Attributes = new Dictionary<string, object> { ["eventId"] = "model-guess" } }] });
        outside.Should().BeTrue();
        var decision = await StoredDecision();
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed); decision.ConfirmedEntityId.Should().Be("existing");
        decision.Context.VerifiedKeys.Should().ContainSingle().Which.Values["eventId"].Should().Be("ACME-2026");
        decision.Observation.Attributes["eventId"].ToString().Should().Be("model-guess");
        (await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing")).Should().BeEquivalentTo(original);
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(1);
    }

    [Fact]
    public async Task A_host_key_conflict_prevents_even_an_identical_name_from_merging()
    {
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        await services.GetRequiredService<IIdentityEvidenceRepository>().AssertKeyAsync("existing", HostProof("OTHER").Keys[0], ["eventId"], "pablito");
        await Ingest(services, Input());
        var decision = await StoredDecision();
        decision.Status.Should().Be(IdentityDecisionKind.New); decision.ConfirmedEntityId.Should().BeNull();
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(0);
        (await Count("(:IdentityDecision)-[:POSSIBLE_SAME_AS]->(:Entity {id:'existing'})")).Should().Be(0);
        (await Count("(:Fact)")).Should().Be(1);
    }

    [Fact]
    public async Task New_observation_reloads_its_host_namespace_authority_and_sources_after_a_new_host()
    {
        string decisionId;
        using (var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy))
        using (var scope = provider.CreateScope())
        {
            await Ingest(scope.ServiceProvider, Input()); decisionId = (await StoredDecision()).DecisionId;
        }
        using var reopened = Host(); using var reopenedScope = reopened.CreateScope();
        var decision = await reopenedScope.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>().GetAsync(decisionId, "pablito");
        decision.Should().NotBeNull();
        decision!.Context.NameNamespaceEvidence.Should().BeEquivalentTo(HostProof().NameNamespace);
        decision.Context.VerifiedKind.Should().BeEquivalentTo(HostProof().Kind);
        decision.Context.SourceMessageIds.Should().Equal("source");
        decision.Context.VerifiedKeys.Should().ContainSingle().Which.Values["eventId"].Should().Be("ACME-2026");
        decision.Status.Should().Be(IdentityDecisionKind.New);
    }

    [Fact]
    public async Task Host_failure_keeps_ingestion_unacknowledged_and_its_source_replayable()
    {
        var host = Substitute.For<IIdentityContextProvider>();
        host.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<IdentityHostEvidence?>(new InvalidOperationException("directory unavailable")));
        using var provider = Host(hostContext: host, identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope();
        var action = () => Ingest(scope.ServiceProvider, Input());
        await action.Should().ThrowAsync<MemoryIngestionException>();
        (await Count("(:IdentityDecision)")).Should().Be(0); (await Count("(:Fact)")).Should().Be(0);
        (await Count("(:Message {id:'source'})")).Should().Be(1);
    }

    [Fact]
    public async Task A_new_host_identifier_is_discoverable_by_a_later_different_mention()
    {
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, Input()); var first = await StoredDecision();
        await Ingest(services, Input("Acme cutover"));
        var second = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (d:IdentityDecision {owner_id:$owner}) WHERE d.id <> $first RETURN d.identity_record_json AS value",
                new { owner = "pablito", first = first.DecisionId });
            return JsonSerializer.Deserialize<IdentityDecision>(ValueExtensions.As<string>((await cursor.SingleAsync())["value"]))!;
        });
        second.Status.Should().Be(IdentityDecisionKind.Confirmed);
        second.ConfirmedEntityId.Should().Be(first.Observation.EntityId);
        second.Observation.Name.Should().Be("Acme cutover");
        (await Count("(:Entity)")).Should().Be(1);
    }

    [Fact]
    public async Task Host_assertions_roll_back_with_the_observation_and_decision()
    {
        using var provider = Host(); using var scope = provider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();
        var proof = HostProof();
        var request = new IdentityDecisionWrite { Decision = new()
        {
            DecisionId = "host-rollback", ObservationKey = "host-rollback", Status = IdentityDecisionKind.New,
            Policy = EventIdentityPolicy,
            Observation = new() { EntityId = "host-observation", Name = "Acme go live", Type = "EVENT", OwnerId = "pablito",
                Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Context = new() { SourceMessageIds = ["source"], VerifiedKeys = proof.Keys, VerifiedKind = proof.Kind,
                NameNamespace = proof.NameNamespace!.Namespace, NameNamespaceEvidence = proof.NameNamespace },
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch
        } };
        var action = () => repository.ExecuteScopedAsync<bool>("pablito", false, ["source"], async ct =>
        {
            await repository.SaveAsync(request, "pablito", ct);
            var asserted = await fixture.TransactionRunner.WriteAsync(async runner =>
            {
                var cursor = await runner.RunAsync("MATCH (:Entity {id:$id})-[:HAS_IDENTITY_EVIDENCE]->(a) RETURN count(a) AS n", new { id = "host-observation" });
                return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]);
            }, ct);
            asserted.Should().Be(3);
            throw new InvalidOperationException("rollback after host assertions");
        });
        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("rollback after host assertions");
        (await Count("(:IdentityEvidenceAssertion)")).Should().Be(0);
        (await Count("(:IdentityDecision)")).Should().Be(0); (await Count("(:Entity)")).Should().Be(0);
    }

    [Fact]
    public async Task Host_assertion_replay_does_not_duplicate_or_restamp_active_evidence()
    {
        using var provider = Host(hostContext: HostProvider(HostProof()), identityPolicy: EventIdentityPolicy);
        using var scope = provider.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, Input()); var first = await StoredDecision();
        var version = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (e:Entity {id:$id}) RETURN e.identity_evidence_version AS v", new { id = first.Observation.EntityId });
            return ValueExtensions.As<long>((await cursor.SingleAsync())["v"]);
        });
        (await Count("(:IdentityEvidenceAssertion)")).Should().Be(3);
        await Ingest(services, Input());
        var again = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("MATCH (e:Entity {id:$id}) RETURN e.identity_evidence_version AS v", new { id = first.Observation.EntityId });
            return ValueExtensions.As<long>((await cursor.SingleAsync())["v"]);
        });
        again.Should().Be(version);
        (await Count("(:IdentityEvidenceAssertion)")).Should().Be(3);
        (await Count("(:IdentityDecision)")).Should().Be(1);
    }

    [Fact]
    public async Task Incomplete_host_calendar_kind_stays_unindexed_without_losing_the_observation()
    {
        var host = HostProvider(new() { Kind = new() { Kind = IdentitySubjectKind.CalendarDate,
            Authority = "fixture:calendar", SourceId = "fixture:partial" } });
        using var provider = Host(hostContext: host); using var scope = provider.CreateScope();
        var input = Input("December 12", "DATE");
        await Ingest(scope.ServiceProvider, input with { Facts = [input.Facts[0] with { Subject = "Wedding", Object = "December 12" }] });
        var decision = await StoredDecision();
        decision.Status.Should().Be(IdentityDecisionKind.New); decision.Observation.Name.Should().Be("December 12");
        decision.Context.VerifiedKind!.Kind.Should().Be(IdentitySubjectKind.CalendarDate);
        (await Count("(e:Entity) WHERE e.identity_calendar_key IS NOT NULL")).Should().Be(0);
        (await Count("(:Fact)")).Should().Be(1);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Optional_model_runs_outside_the_actual_ingestion_transaction_and_persists_typed_evidence(bool allow)
    {
        var model = Substitute.For<IIdentityAdjudicator>(); var states = new List<bool>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            states.Add(((INeo4jAtomicTransactionRunner)fixture.TransactionRunner).HasActiveWriteTransaction);
            return "{\"decision\":\"same\",\"candidateId\":\"existing\",\"evidence\":[{\"sourceId\":\"source\",\"quote\":\"Acme go live\"}]}";
        });
        using var host = Host(identityPolicy: new() { AllowContextualConfirmation = allow }, adjudicator: model);
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var original = await Seed(services, "Acme go-live");
        await Ingest(services, Input());
        states.Should().ContainSingle().Which.Should().BeFalse();
        var decision = await StoredDecision();
        decision.Status.Should().Be(allow ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        decision.ContextualEvidence!.Verdict.Should().Be(IdentityAdjudicationVerdict.Same);
        decision.ContextualEvidence.Citations.Should().ContainSingle().Which.Quote.Should().Be("Acme go live");
        decision.Observation.Name.Should().Be("Acme go live");
        (await services.GetRequiredService<IEntityRepository>().GetByIdAsync("existing")).Should().BeEquivalentTo(original);
        (await services.GetRequiredService<IFactRepository>().GetBySubjectAsync("Acme go live", Scope)).Should().ContainSingle();
        (await Count("()-[:SAME_AS|ABOUT]->()")).Should().Be(0);
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(allow ? 1 : 0);
    }

    /// <summary>
    /// ER-REFUSE-TO-ASK, end to end on Neo4j: a writer's reference the contract turned away for its name offers the stored
    /// entity, which no name or vector lookup finds, to the adjudicator; its quoted "same" confirms it and the decision
    /// write's revalidation keeps the confirmation. With the option off the same mention is a new identity and nothing is asked.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reference_turned_away_for_its_name_is_offered_to_the_adjudicator_only_with_the_option_on(bool offer)
    {
        var calls = 0;
        var model = Substitute.For<IIdentityAdjudicator>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            calls++;
            return "{\"decision\":\"same\",\"candidateId\":\"existing\",\"evidence\":[{\"sourceId\":\"source\",\"quote\":\"Acme go live\"}]}";
        });
        using var host = Host(identityPolicy: new() { AllowContextualConfirmation = true }, adjudicator: model, offerRefusedReferences: offer);
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Billing launch");
        var input = Input();
        await Ingest(services, input with { Entities = [input.Entities[0] with
            { Reference = new() { EntityId = "existing", Quote = "Acme go live", Offered = true } }] });

        var decision = await StoredDecision();
        decision.Status.Should().Be(offer ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.New);
        decision.ConfirmedEntityId.Should().Be(offer ? "existing" : null);
        calls.Should().Be(offer ? 1 : 0);
        if (offer) decision.Diagnostics.Should().Contain(["writer_offered_candidate", "writer_reference_offered", "contextual_confirmed"]);
        else decision.Diagnostics.Should().NotContain(diagnostic => diagnostic.StartsWith("writer_", StringComparison.Ordinal));
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(offer ? 1 : 0);
    }

    /// <summary>
    /// ER-JOIN-EXACT, end to end on Neo4j: a mention whose type's policy sets the rule (an event here, set on the policy by
    /// the host; the option sets it for things only) and whose only candidate has its exact name and type joins it with no
    /// model call, and the decision write's revalidation, which re-runs the policy, keeps the join. Without the rule the same
    /// mention stays a proposal for review. A second stored event of the same name stops it.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task A_mention_whose_only_candidate_has_its_exact_name_joins_it_only_with_the_rule_on(bool join, bool namesake)
    {
        using var host = Host(identityPolicy: new() { JoinSoleExactNameCandidate = join });
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Seed(services, "Acme go live");
        if (namesake)
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            { EntityId = "namesake", Name = "Acme go live", Type = "EVENT", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Ingest(services, Input());

        var decision = await StoredDecision();
        var joined = join && !namesake;
        decision.Status.Should().Be(joined ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        decision.ConfirmedEntityId.Should().Be(joined ? "existing" : null);
        decision.ContextualEvidence.Should().BeNull();
        if (joined) decision.Diagnostics.Should().Contain("exact_name_sole_candidate").And.NotContain("identity_revalidated_without_confirmation");
        else decision.Diagnostics.Should().NotContain("exact_name_sole_candidate");
        (await Count("(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {id:'existing'})")).Should().Be(joined ? 1 : 0);
    }

    [Fact]
    public async Task Relationship_claims_keep_their_original_record_and_decision_owned_endpoint_support()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var input = new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Acme go live", Type = "EVENT", Confidence = 1 },
                new() { Name = "Córdoba", Type = "LOCATION", Confidence = 1 }],
            Relationships = [new() { SourceEntity = "Acme go live", RelationshipType = "LOCATED_IN", TargetEntity = "Córdoba",
                Description = "The original on-site event location", Confidence = 1 }]
        };
        await Ingest(services, input);
        (await Count("(:IdentityRelationshipObservation)")).Should().Be(1,
            "the original relationship must remain independently inspectable when an endpoint identity is reviewed");
        (await Count("(:IdentityRelationshipObservation)-[:SOURCE_IDENTITY]->(:IdentityDecision)")).Should().Be(1);
        (await Count("(:IdentityRelationshipObservation)-[:TARGET_IDENTITY]->(:IdentityDecision)")).Should().Be(1);
        (await Count("()-[:RELATED_TO]->()")).Should().Be(0,
            "an identity interpretation must not be embedded irreversibly in an ordinary shared edge");
        (await services.GetRequiredService<IRelationshipRepository>().GetLiveAroundAsync([], ["Acme go live"], 16,
            DateTimeOffset.UtcNow, Scope)).Should().ContainSingle();
        await Ingest(services, input);
        (await Count("(:IdentityRelationshipObservation)")).Should().Be(1, "the stable source observation is idempotent");
    }

    [Fact]
    public async Task Ambiguous_relationship_endpoint_preserves_the_claim_without_guessing_identity_support()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var input = new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Alex", Type = "PERSON", Description = "Argentina", Confidence = 1 },
                new() { Name = "Alex", Type = "PERSON", Description = "Spain", Confidence = 1 },
                new() { Name = "Acme", Type = "ORGANIZATION", Confidence = 1 }],
            Relationships = [new() { SourceEntity = "Alex", RelationshipType = "WORKS_FOR", TargetEntity = "Acme", Confidence = 1 }]
        };
        await Ingest(services, input);
        (await Count("(:IdentityRelationshipObservation)")).Should().Be(1,
            "an unresolved identity must not discard the original relationship assertion");
        (await Count("(:IdentityRelationshipObservation)-[:SOURCE_IDENTITY]->(:IdentityDecision)")).Should().Be(0);
        (await Count("(:IdentityRelationshipObservation)-[:TARGET_IDENTITY]->(:IdentityDecision)")).Should().Be(1);
        (await services.GetRequiredService<IRelationshipRepository>().GetLiveAroundAsync([], ["Acme"], 16,
            DateTimeOffset.UtcNow, Scope)).Should().BeEmpty();
    }

    /// <summary>
    /// IDENTITY-RELATION-GROUNDING: a connection reaches the graph only when both its ends are mentions of the turn. The
    /// writer is told a stored person needs no new mention, so "Tomás's parents, Iker and Marta" said after Tomás was met
    /// gave two unresolved claims and no connection: whos-who-v2's third run kept 4 of the writer's 21. The writer now
    /// refers to the stored end in the connection's words (LlmMemoryWriter.ConnectionEnds); identity checks that
    /// reference like any other, and the connection is live.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_to_a_person_met_before_is_live_when_the_writer_refers_to_them(bool referred)
    {
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        const string first = "My son Tomás starts school in September.";
        const string later = "Tomás's parents, Iker and Marta, live in Bilbao.";
        // The turns are stored before they are read, as in the product: identity checks a reference's words against them.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (a:Message {id:'turn-1', conversation_id:'conversation', content:$a, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(a) " +
            "CREATE (b:Message {id:'turn-2', conversation_id:'conversation', content:$b, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(b)",
            new { a = first, b = later }); });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Tomás", Predicate = "starts school in", Object = "September", Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var facts = services.GetRequiredService<IFactRepository>();
        var tomas = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;

        ExtractedEntity[] parents = [new() { Name = "Iker", Type = "PERSON", Confidence = 1 }, new() { Name = "Marta", Type = "PERSON", Confidence = 1 }];
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = referred
                ? [.. parents, new() { Name = "Tomás", Type = "PERSON", Confidence = 1, Reference = new() { EntityId = tomas, Quote = "Tomás" } }]
                : parents,
            Relationships = [new() { SourceEntity = "Iker", RelationshipType = "PARENT_OF", TargetEntity = "Tomás", Confidence = 1 },
                new() { SourceEntity = "Marta", RelationshipType = "PARENT_OF", TargetEntity = "Tomás", Confidence = 1 }]
        }, messageId: "turn-2", content: later);

        var live = await services.GetRequiredService<IRelationshipRepository>().GetLiveAroundAsync([tomas], [], 16, DateTimeOffset.UtcNow, Scope);
        if (referred)
            live.Select(r => r.Relationship.TargetEntityId).Should().Equal([tomas, tomas], "both parents are connected to the Tomás met before");
        else
            live.Should().BeEmpty("without a mention of Tomás in this turn the connections stay unresolved claims");
        (await Count("(:IdentityRelationshipObservation)")).Should().Be(2, "the claims are kept either way");
        (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().HaveCount(3, "the reference adds no second Tomás");
    }

    // ── ER-BIND-REMENTIONS: an implied reference (a fact that names a stored person by the stored name) ──

    private static AI.IChatClient StatementWriter(string statement, string quote)
    {
        var client = Substitute.For<AI.IChatClient>();
        var reply = JsonSerializer.Serialize(new { ops = new[] { new { op = "add", kind = "fact", text = statement, quote } } });
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, reply)));
        return client;
    }

    [Theory]
    [InlineData("Tomás Luna | recommends | taking the morning train")]
    [InlineData("Tomás Luna -[RECOMMENDS]-> taking the morning train")]
    public async Task Quoted_statement_about_a_known_person_keeps_its_subject_binding_in_either_writer_format(string statement)
    {
        const string text = "Tomás Luna recommends taking the morning train.";
        var client = StatementWriter(statement, text);
        await using var host = Host(conversationalPolicies: true, writerClient: client);
        await using var scope = host.CreateAsyncScope();
        var (services, person) = await TomasMetBefore(scope, text, "Tomás Luna");
        var turn = new Message
        {
            MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = text, TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z")
        };
        var result = await services.GetRequiredService<IMemoryWriter>().WriteAsync(new(ExtractionWindow.ForTargets([turn]), Scope));
        result.Facts.Should().ContainSingle().Which.Subject.Should().Be("Tomás Luna");
        result.Relationships.Should().BeEmpty();
        await Ingest(services, result, messageId: turn.MessageId, content: text);

        (await Count($"(:Fact {{object:'taking the morning train'}})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {{identity_fact_role:'Subject'}})-[:RESOLVES_TO]->(:Entity {{id:'{person}'}})"))
            .Should().Be(1);
        (await StoredDecisions()).Should().ContainSingle(d => d.ConfirmedEntityId == person);
        await client.Received(1).GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(),
            Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_quoted_nickname_shared_by_two_candidates_needs_review_before_the_fact_can_reach_either(bool shared, bool accepted)
    {
        const string text = "Rae took the late train.";
        await StoreTwoTurns("The station was busy.", text);
        await using var host = Host(conversationalPolicies: true);
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var entities = services.GetRequiredService<IEntityRepository>();
        var first = await entities.UpsertAsync(new()
        {
            EntityId = "a", Name = "Raina Blair", Type = "PERSON", Aliases = ["Rae"],
            OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
        });
        var other = await entities.UpsertAsync(new()
        {
            EntityId = "b", Name = "Raina Blaire", Type = "PERSON", Aliases = [shared ? "Rae" : "Rain"],
            OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
        });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = first.Name, Type = "PERSON", Aliases = ["Rae"], Confidence = 1,
                Reference = new() { EntityId = first.EntityId, Quote = "Rae" } }],
            Facts = [new() { Subject = first.Name, Predicate = "took", Object = "the late train", Confidence = 1 }]
        }, messageId: "turn-2", content: text);
        var saved = (await StoredDecisions()).Should().ContainSingle().Subject;
        saved.Status.Should().Be(accepted ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        await using var reload = host.CreateAsyncScope();
        var facts = reload.ServiceProvider.GetRequiredService<IFactRepository>();
        (await facts.GetPersonDetailsAsync([first.EntityId], [], 8, Scope)).Should().HaveCount(accepted ? 1 : 0);
        (await facts.GetPersonDetailsAsync([other.EntityId], [], 8, Scope)).Should().BeEmpty();
        if (shared)
        {
            var decisions = reload.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();
            var review = await decisions.ReviewAsync(new()
            {
                DecisionId = saved.DecisionId, OperationId = "identify-traveler", ExpectedVersion = saved.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = first.EntityId,
                Actor = "fixture:owner", Reason = "Checked the ticket"
            }, "pablito");
            (await facts.GetPersonDetailsAsync([first.EntityId], [], 8, Scope)).Should().ContainSingle();
            (await facts.GetPersonDetailsAsync([other.EntityId], [], 8, Scope)).Should().BeEmpty();
            await decisions.ReviewAsync(new()
            {
                DecisionId = saved.DecisionId, OperationId = "withdraw-traveler", ExpectedVersion = review.CurrentDecision.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "Ticket was for another journey"
            }, "pablito");
            (await facts.GetPersonDetailsAsync([first.EntityId], [], 8, Scope)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task A_nickname_in_a_shared_introduction_recalls_only_its_actual_holders_fact()
    {
        const string text = "Maia Bell met Priya Noor, also known as Zee. Maia Bell repairs watches. Priya Noor restores maps.";
        await StoreTwoTurns(text, "What does Zee restore?");
        var client = Substitute.For<AI.IChatClient>();
        var reply = JsonSerializer.Serialize(new
        {
            ops = new[]
            {
                new { op = "add", kind = "entity", text = "Maia Bell (PERSON)", quote = "Maia Bell" },
                new { op = "add", kind = "entity", text = "Priya Noor (PERSON)", quote = "Priya Noor" },
                new { op = "add", kind = "entity", text = "Zee (PERSON)", quote = "Zee" },
                new { op = "add", kind = "fact", text = "Maia Bell | repairs | watches", quote = "Maia Bell repairs watches." },
                new { op = "add", kind = "fact", text = "Priya Noor | restores | maps", quote = "Priya Noor restores maps." }
            }
        });
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, reply)));
        await using var host = Host(conversationalPolicies: true, writerClient: client);
        await using (var write = host.CreateAsyncScope())
        {
            var turn = new Message
            {
                MessageId = "turn-1", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z")
            };
            var services = write.ServiceProvider;
            var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(extraction, Scope.OwnerId);
        }

        await using var reload = host.CreateAsyncScope();
        var reader = reload.ServiceProvider.GetRequiredService<IMemoryService>();
        var result = await reader.RecallAsync(new RecallRequest
        {
            UserId = "pablito", SessionId = "scenario", Query = "What does Zee restore?", QueryEmbedding = [],
            Options = new RecallOptions
            {
                MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true
            }
        });
        result.Context.RelevantFacts.Items.Select(f => f.Object).Should().Equal("maps");
        var observations = (await StoredDecisions()).Select(d => d.Observation).ToList();
        observations.Should().HaveCount(2);
        observations.Single(p => p.Name == "Priya Noor").Aliases.Should().Contain("Zee");
        observations.Single(p => p.Name == "Maia Bell").Aliases.Should().BeEmpty();
    }

    [Theory]
    [InlineData("fact", false, false, true)]
    [InlineData("fact", true, false, true)]
    [InlineData("fact", false, true, false)]
    [InlineData("fact", true, true, false)]
    [InlineData("add", false, false, false)]
    [InlineData("add", true, false, false)]
    [InlineData("reference", false, false, true)]
    [InlineData("reference", false, true, false)]
    [InlineData("fact", false, true, false, "I met another person named Ruth Lima. Ruth Lima teaches swimming.")]
    [InlineData("reference", false, true, false, "Ruth Lima (a different person) teaches swimming.")]
    public async Task A_later_full_name_reaches_the_stored_person_only_with_supported_continuity(
        string operation, bool fullNames, bool distinct, bool joined, string? statement = null)
    {
        const string first = "Ruth Lima restores furniture.";
        var later = statement ?? (distinct ? "Another Ruth Lima teaches swimming." : "Ruth Lima teaches swimming.");
        await StoreTwoTurns(first, later);
        var client = Substitute.For<AI.IChatClient>();
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var person = new { op = "add", kind = "entity", text = "Ruth Lima (PERSON)", quote = "Ruth Lima" };
        var detail = new { op = "add", kind = "fact", text = "Ruth Lima | teaches | swimming", quote = later };
        var second = operation switch
        {
            "fact" => Reply(detail),
            "add" => Reply(person, detail),
            _ => Reply(new { person.op, person.kind, person.text, person.quote, @ref = "E1" }, detail)
        };
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply(person, new { op = "add", kind = "fact", text = "Ruth Lima | restores | furniture", quote = first }),
                second, Reply());
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: fullNames);
        async Task Write(int index, string text)
        {
            await using var write = host.CreateAsyncScope();
            var turn = new Message
            {
                MessageId = $"turn-{index}", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(index)
            };
            var extracted = await write.ServiceProvider.GetRequiredService<IExtractionStage>()
                .ExtractAsync([turn], ExtractionTypes.All, Scope);
            await write.ServiceProvider.GetRequiredService<IPersistenceStage>().PersistAsync(extracted, Scope.OwnerId);
        }
        await Write(1, first);
        var original = (await StoredDecisions()).Single().Observation.EntityId;
        await Write(2, later);
        await using var reload = host.CreateAsyncScope();
        var facts = reload.ServiceProvider.GetRequiredService<IFactRepository>();
        var filed = await facts.GetPersonDetailsAsync([original], [], 8, Scope);
        filed.Select(f => f.Object).Should().Contain("furniture");
        filed.Any(f => f.Object == "swimming").Should().Be(joined);
        (await ExportFile(reload.ServiceProvider)).Facts.Should().HaveCount(2);
        var follow = (await StoredDecisions()).Where(d => d.Observation.EntityId != original).ToArray();
        if (joined) follow.Should().ContainSingle().Which.ConfirmedEntityId.Should().Be(original);
        else if (operation != "fact") follow.Should().ContainSingle().Which.Status.Should().Be(IdentityDecisionKind.Pending);
        else follow.Should().BeEmpty();
    }

    [Theory]
    [InlineData("off", false)]
    [InlineData("new", true)]
    [InlineData("existing", false)]
    [InlineData("concurrent", false)]
    [InlineData("other", true)]
    [InlineData("alias", false)]
    [InlineData("institution", false)]
    [InlineData("institution-alias", false)]
    [InlineData("institution-foreign", true)]
    [InlineData("institution-unrelated", true)]
    [InlineData("edited", false)]
    [InlineData("invalidated", false)]
    [InlineData("assistant", false)]
    public async Task Quoted_role_holder_requires_a_new_name_and_a_live_user_assertion_at_commit(string setup, bool observe)
    {
        const string first = "Hugo Lee paints signs.";
        const string later = "Eva Dale's brother, Hugo Lee, makes pottery.";
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner =>
            { await runner.RunAsync("MATCH (m:Message {id:'turn-2'}) SET m.role='user'"); });
        var client = Substitute.For<AI.IChatClient>();
        object[] ops = [
            new { op = "add", kind = "entity", text = "Eva Dale (PERSON)", quote = "Eva Dale" },
            new { op = "add", kind = "fact", text = "Eva Dale | brother | Hugo Lee", quote = later },
            new { op = "add", kind = "fact", text = "Hugo Lee | makes | pottery", quote = later }];
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
        await using var host = Host(conversationalPolicies: true, writerClient: client, observeRoles: setup != "off");
        async Task Prior()
        {
            await using var prior = host.CreateAsyncScope();
            await Ingest(prior.ServiceProvider, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Hugo Lee", Type = "PERSON", Confidence = 1 }]
            }, messageId: "turn-1", content: first);
        }
        if (setup == "existing") await Prior();
        await using (var write = host.CreateAsyncScope())
        {
            var services = write.ServiceProvider;
            if (setup is "alias" or "other")
                await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
                {
                    EntityId = "existing", Name = "Owen Miles", Type = "PERSON", OwnerId = "pablito",
                    Confidence = 1, Aliases = setup == "alias" ? ["Hugo Lee"] : [], CreatedAtUtc = DateTimeOffset.UnixEpoch
                });
            var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = later, TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(2) };
            var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            if (setup == "concurrent") await Prior();
            if (setup.StartsWith("institution", StringComparison.Ordinal))
                await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
                {
                    EntityId = "business", Type = "ORGANIZATION", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch,
                    OwnerId = setup == "institution-foreign" ? "another-owner" : "pablito",
                    Name = setup is "institution-alias" or "institution-unrelated" ? "Elsewhere" : "Hugo Lee",
                    Aliases = setup == "institution-alias" ? ["HUGO LEE"] : []
                });
            if (setup is "edited" or "invalidated" or "assistant")
                await fixture.TransactionRunner.WriteAsync(async runner =>
                {
                    await runner.RunAsync("""
                        MATCH (m:Message {id:'turn-2'})
                        SET m.content = CASE WHEN $setup='edited' THEN 'Withdrawn.' ELSE m.content END,
                            m.invalidated_at = CASE WHEN $setup='invalidated' THEN datetime() ELSE null END,
                            m.role = CASE WHEN $setup='assistant' THEN 'assistant' ELSE m.role END
                        """, new { setup });
                });
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(extraction, Scope.OwnerId);
        }

        await using var reload = host.CreateAsyncScope();
        var decisions = await StoredDecisions();
        decisions.Count(d => d.Observation.Name == "Eva Dale").Should().Be(1);
        var holders = decisions.Where(d => d.Observation.Name == "Hugo Lee").ToArray();
        holders.Length.Should().Be(observe || setup is "existing" or "concurrent" ? 1 : 0);
        (await ExportFile(reload.ServiceProvider)).Facts.Should().HaveCount(2);
        if (holders.Length == 0) return;
        var filed = await reload.ServiceProvider.GetRequiredService<IFactRepository>()
            .GetPersonDetailsAsync([holders.Single().Observation.EntityId], [], 8, Scope);
        filed.Count.Should().Be(observe ? 2 : 0);
    }

    [Theory]
    [InlineData("two", true)]
    [InlineData("empty", true)]
    [InlineData("review", true)]
    [InlineData("rank-action", true)]
    [InlineData("rank-pair", true)]
    [InlineData("rank-actions", true)]
    [InlineData("rank-reviewed", true)]
    [InlineData("rank-reviewed-edited", false)]
    [InlineData("rank-reviewed-edited-role", false)]
    [InlineData("rank-reviewed-missing-record", false)]
    [InlineData("rank-reviewed-invalid-record", false)]
    [InlineData("rank-reviewed-oversized-record", false)]
    [InlineData("changed-retaining-quote", false)]
    [InlineData("rank-pending", false)]
    [InlineData("rank-short", false)]
    [InlineData("rank-exact", true)]
    [InlineData("rank-slot", false)]
    [InlineData("rank-extra", false)]
    [InlineData("rank-wrong-actor", false)]
    [InlineData("late-activity-offset", false)]
    [InlineData("late-activity-root", false)]
    [InlineData("late-activity-root-unverified", false)]
    [InlineData("pending", false)]
    [InlineData("changed", false)]
    [InlineData("assistant", false)]
    [InlineData("foreign", false)]
    [InlineData("invalid", false)]
    [InlineData("incomplete", false)]
    [InlineData("withdrawn", false)]
    [InlineData("third", false)]
    [InlineData("role-only", false)]
    [InlineData("one-slot", false)]
    [InlineData("one-fact-short", false)]
    [InlineData("one-char-short", false)]
    [InlineData("three-activities", false)]
    [InlineData("late-offset", false)]
    [InlineData("late-rival", false)]
    [InlineData("late-source", false)]
    [InlineData("future-inferred", false)]
    [InlineData("wrong-actor", false)]
    [InlineData("offset", false)]
    [InlineData("ignored-time", false)]
    [InlineData("longer-name", false, "What does the cousin of Robin Grey Currently do?")]
    [InlineData("two", true, "What does Robin Grey's cousin currently do?")]
    [InlineData("two", true, "What does the cousin of Robin Grey do now?")]
    public async Task Broad_person_activities_need_the_whole_live_answer(string mode, bool complete,
        string question = "What does Robin Grey's cousin do?")
    {
        // Keep the unverified control in a separate fixture. The intervention
        // changes the graph between the initial ranking and the broad read.
        bool verification = mode != "late-activity-root-unverified";
        if (!verification) mode = "late-activity-root";
        string? reviewChange = mode.StartsWith("rank-reviewed-", StringComparison.Ordinal) ? mode : null;
        if (reviewChange is not null) mode = "rank-reviewed";
        bool badRecord = reviewChange?.EndsWith("-record", StringComparison.Ordinal) == true;
        bool badRoleSource = mode is "foreign" or "invalid" or "assistant" or "changed" or "changed-retaining-quote";
        bool separate = mode is "review" or "pending" or "wrong-actor" or "rank-reviewed" or "rank-pending" or "rank-wrong-actor";
        const string prefix = "Robin Grey's cousin is Lara Nash, who builds boats";
        bool extra = mode == "three-activities";
        string text = separate ? prefix + "." : prefix + (extra ? ", sews shirts and carves spoons." : " and carves spoons.");
        string later = mode is "wrong-actor" or "rank-wrong-actor" ? "Lara Nash says Sean Ford carves spoons." : "Lara Nash carves spoons.";
        await StoreTwoTurns(text, later);
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (m:Message) WHERE m.id IN ['turn-1','turn-2'] SET m.role='user', " +
            "m.timestamp=datetime('2026-11-09T12:00:00Z')"); });
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var first = new ExtractedFact { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash",
            SourceQuoteStart = 0, SourceQuoteEnd = text.Length };
        var detail = first with { Subject = "Lara Nash", Predicate = "builds", Object = "boats" };
        var other = detail with { Predicate = "carves", Object = "spoons",
            SourceQuoteStart = mode == "offset" ? 1 : 0, SourceQuoteEnd = separate ? later.Length : text.Length };
        var person = new ExtractedEntity { Name = "Lara Nash", Type = "PERSON" };
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, person],
            Facts = separate ? [first, detail] : extra
                ? [first, detail, detail with { Predicate = "sews", Object = "shirts" }, other] : [first, detail, other]
        }, messageId: "turn-1", content: text);
        if (separate)
        {
            await Ingest(services, new UnifiedExtractionResult { Entities = [person], Facts = [other] },
                messageId: "turn-2", content: later);
            var decisions = await StoredDecisions();
            var pending = decisions.Single(d => d.Status == IdentityDecisionKind.Pending);
            var holder = decisions.Single(d => d.Status == IdentityDecisionKind.New && d.Observation.Name == person.Name);
            if (mode is not ("pending" or "rank-pending"))
                await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
                {
                    DecisionId = pending.DecisionId, ExpectedVersion = pending.Version, OperationId = "review-activity",
                    CandidateEntityId = pending.PendingEntityIds.Single(id => id == holder.Observation.EntityId),
                    Action = IdentityReviewAction.Confirm,
                    Actor = "owner", Reason = "The later mention refers to the same person."
                }, Scope.OwnerId);
        }
        var store = services.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync(first.Subject, first.Predicate, first.Object, Scope))!;
        var one = (await store.FindByTripleAsync(detail.Subject, detail.Predicate, detail.Object, Scope))!;
        var two = (await store.FindByTripleAsync(other.Subject, other.Predicate, other.Object, Scope))!;
        if (mode == "longer-name")
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "different", OwnerId = Scope.OwnerId, Name = "Robin Grey Currently", Type = "PERSON",
                Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
            });
        float[] near = [1, 0, 0, 0], query = [0, 1, 0, 0];
        var ranked = new List<string>();
        async Task Rank(Fact fact, bool hit)
        {
            if (hit) ranked.Add(fact.FactId);
            float[] secondary = [0.1f, 1, 0, 0];
            await store.UpsertAsync(fact with { Embedding = !hit ? near : ranked.Count == 1 ? query : secondary });
        }
        await Rank(role, mode is not ("empty" or "rank-action" or "rank-actions"));
        await Rank(one, mode is "rank-action" or "rank-pair" or "rank-actions" or "rank-exact" or "rank-short" or "rank-slot"
            or "late-activity-offset" or "late-activity-root");
        await Rank(two, mode is "rank-actions" or "rank-reviewed" or "rank-pending" or "rank-wrong-actor");
        if (mode == "changed-retaining-quote" || reviewChange is not null)
        {
            string messageId = reviewChange == "rank-reviewed-edited" || badRecord ? "turn-2" : "turn-1";
            string? replacement = reviewChange switch
            {
                "rank-reviewed-invalid-record" => "{",
                "rank-reviewed-oversized-record" => new string(' ', 65537),
                _ => null
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                badRecord ? """
                MATCH (b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision)
                      -[:HAS_IDENTITY_REVISION]->(r:IdentityDecisionRevision {identity_revision:1})
                WHERE $messageId IN b.identity_source_ids
                SET r.identity_record_json = $replacement
                """ : """
                MATCH (m:Message {id:$messageId})
                SET m.content = 'I retract this statement. ' + m.content
                """, new { messageId, replacement }));
        }
        if (mode == "rank-extra")
            await Rank(new Fact
            {
                FactId = "other", OwnerId = Scope.OwnerId, CreatedAtUtc = role.CreatedAtUtc, Confidence = 1,
                Subject = "Craft room", Predicate = "contains", Object = "tools"
            }, true);
        if (mode == "withdrawn") (await store.InvalidateAsync(two.FactId, Scope)).Should().BeTrue();
        if (mode == "future-inferred")
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.valid_from_inferred = datetime() + duration('P10D')",
                new { id = two.FactId }); });
        if (mode == "third") await store.UpsertAsync(new Fact
        {
            FactId = "extra", OwnerId = Scope.OwnerId, CreatedAtUtc = role.CreatedAtUtc, Confidence = 1,
            Subject = one.Subject, Predicate = "sews", Object = "shirts"
        });
        if (mode is "changed" or "assistant" or "foreign" or "invalid" or "incomplete")
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("""
                MATCH (m:Message {id:'turn-1'})<-[:HAS_MESSAGE]-(c:Conversation)
                SET m.content = CASE WHEN $mode='changed' THEN 'Robin Grey builds boats and Lara Nash carves spoons.' ELSE m.content END,
                    m.role = CASE WHEN $mode='assistant' THEN 'assistant' ELSE m.role END,
                    c.user_id = CASE WHEN $mode='foreign' THEN 'elsewhere' ELSE c.user_id END,
                    m.invalidated_at = CASE WHEN $mode='invalid' THEN datetime() ELSE null END
                WITH m MATCH (m)<-[r:EXTRACTED_FROM]-(f:Fact {predicate:'carves'})
                WHERE $mode='incomplete' DELETE r
                """, new { mode }); });

        var late = new BeforeRelatedRead(fixture.TransactionRunner, async () =>
        {
            if (mode is "late-rival" or "late-source")
            {
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                    "CREATE (:Entity {id:'rival', owner_id:$owner, name:$name, type:'PERSON'})",
                    new { owner = Scope.OwnerId, name = mode == "late-rival" ? role.Object : role.Subject }); });
                return;
            }
            if (mode is "late-activity-offset" or "late-activity-root")
            {
                var altered = new Dictionary<string, object>(one.Metadata) { ["source_quote_start"] = 1 };
                await store.UpsertAsync(mode == "late-activity-offset" ? one with { Metadata = altered } :
                    one with { SourceMessageIds = ["turn-2"] });
                return;
            }
            var metadata = new Dictionary<string, object>(role.Metadata) { ["source_quote_start"] = 1 };
            await store.UpsertAsync(role with { Embedding = query, Metadata = metadata });
        });
        using var listener = ObserveRelatedRead();
        IReadOnlyList<MemoryContextRankedItem>? originalRank = null;
        async Task<string[]> Ask(bool enabled, bool verify = true)
        {
            int space = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, one, two });
            await using var reader = Host(conversationalPolicies: true,
                configure: s => { if (enabled && mode.StartsWith("late-", StringComparison.Ordinal)) s.AddSingleton<INeo4jTransactionRunner>(late); },
                contextBudget: mode is "one-char-short" or "rank-short" or "rank-exact"
                    ? new() { MaxCharacters = mode == "rank-exact" ? space : space - 1 } : null);
            await using var view = reader.CreateAsyncScope();
            var result = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "later", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxRelationships = 0, MaxFacts = mode == "one-fact-short" ? 2 : 3,
                    MinSimilarityScore = 0.99, EventDetails = false, PersonDetails = true, IncludeDiagnostics = true,
                    MaxRelatedPersonFacts = mode is "one-slot" or "rank-slot" ? 1 : extra ? 3 : 2, PersonActionOnly = true,
                    ValidTime = mode == "ignored-time" ? ValidTimeMode.Ignore : ValidTimeMode.Current,
                    VerifyRankedPersonActions = verify, IncludeRelatedActivities = enabled
                }
            });
            var section = result.Context.RelevantFacts;
            var ids = section.Items.Select(f => f.FactId).ToArray();
            section.Diagnostics!.Returned.Should().Be(ids.Length);
            if (verify && reviewChange is not null)
            {
                bool keepActivity = reviewChange == "rank-reviewed-edited-role";
                var survivor = keepActivity ? two : role;
                ids.Should().Equal(survivor.FactId);
                var previous = originalRank!.Single(hit => hit.ItemId == survivor.FactId);
                section.RankedItems.Should().Equal(previous with { ContextRank = 1 });
                var rendered = AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result);
                rendered.Should().NotContain("builds boats");
                if (keepActivity) rendered.Should().Contain("carves spoons").And.NotContain("Robin Grey");
                else rendered.Should().Contain("Robin Grey").And.NotContain("carves spoons");
                return ids;
            }
            if (verify && badRoleSource)
            {
                // The only ranked hit depends on the unusable source.
                ids.Should().BeEmpty();
                section.RankedItems.Should().BeEmpty();
                AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should()
                    .NotContain("Lara Nash").And.NotContain("builds boats").And.NotContain("carves spoons");
                return ids;
            }
            if (verify && enabled && mode == "late-activity-root")
            {
                // The activity now cites a different root. The independently
                // retrieved relationship keeps its original score and rank.
                ids.Should().Equal(role.FactId);
                section.RankedItems.Should().Equal(originalRank!.Take(1));
                AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should()
                    .Contain("Lara Nash").And.NotContain("builds boats").And.NotContain("carves spoons");
                return ids;
            }
            if (mode == "rank-pending" && verify)
            {
                // Verification alone protects the unresolved namesake, even
                // when the caller requests no additional related activities.
                ids.Should().Equal(role.FactId);
                section.RankedItems.Should().Equal(originalRank!.Take(1));
                AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should()
                    .Contain("Lara Nash").And.NotContain("carves spoons").And.NotContain("builds boats");
                return ids;
            }
            // Only ordinary search results have a retrieval score. Graph additions
            // must count toward Returned without claiming a fabricated rank.
            section.RankedItems.Select(item => item.ItemId).Should().Equal(ids.Take(ranked.Count));
            ids.Take(ranked.Count).Should().BeEquivalentTo(ranked);
            if (section.RankedItems is [var firstHit, var secondHit])
                firstHit.Score.Should().BeGreaterThan(secondHit.Score);
            if (originalRank is null) originalRank = section.RankedItems;
            else section.RankedItems.Should().Equal(originalRank);
            if (mode is "late-activity-offset" or "late-activity-root")
            {
                var activity = section.Items.Single(f => f.FactId == one.FactId);
                activity.SourceMessageIds.Should().Equal(one.SourceMessageIds);
                activity.Metadata["source_quote_start"].ToString().Should().Be("0");
            }
            if (enabled && complete)
                AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should()
                    .Contain("builds boats").And.Contain("carves spoons");
            return ids;
        }
        if (mode == "rank-pending")
        {
            (await Ask(false, verify: false)).Should().Equal(role.FactId, two.FactId);
            (await Ask(true, verify: false)).Should().Equal(role.FactId, two.FactId);
            (await Ask(false)).Should().Equal(role.FactId);
            (await Ask(true)).Should().Equal(role.FactId);
            return;
        }
        if (reviewChange is not null)
        {
            (await Ask(false, verify: false)).Should().Equal(role.FactId, two.FactId);
            var uncheckedAnswer = await Ask(true, verify: false);
            if (badRecord)
                uncheckedAnswer.Should().Equal(role.FactId, two.FactId, one.FactId);
            else uncheckedAnswer.Should().Equal(role.FactId, two.FactId);
            await Ask(false);
            await Ask(true);
            return;
        }
        if (badRoleSource)
        {
            (await Ask(false, verify: false)).Should().Equal(role.FactId);
            (await Ask(true, verify: false)).Should().Equal(role.FactId);
            (await Ask(false)).Should().BeEmpty();
            (await Ask(true)).Should().BeEmpty();
            return;
        }
        var before = await Ask(false, verification);
        before.Should().BeEquivalentTo(ranked);
        var result = await Ask(mode != "role-only", verification);
        if (mode.StartsWith("late-", StringComparison.Ordinal))
        {
            late.Interventions.Should().Be(1);
            late.ManagedInterventions.Should().Be(1);
        }
        if (mode == "late-activity-root" && verification)
        {
            before.Should().Equal(role.FactId, one.FactId);
            result.Should().Equal(role.FactId);
            return;
        }
        result.Take(before.Length).Should().Equal(before);
        if (complete) result.Should().BeEquivalentTo([role.FactId, one.FactId, two.FactId]);
        else result.Should().Equal(before);
    }

    [Theory]
    [InlineData("pending", false)]
    [InlineData("pending-room", false)]
    [InlineData("pending-other", false)]
    [InlineData("pending-spelling", false)]
    [InlineData("pending-reminder", false)]
    [InlineData("pending-long", false)]
    [InlineData("pending-polite-room", false)]
    [InlineData("pending-qualified", false)]
    [InlineData("pending-accent", false)]
    [InlineData("pending-inversion", false)]
    [InlineData("pending-place", false)]
    [InlineData("unique-place", true)]
    [InlineData("competing", false)]
    [InlineData("competing-exact", false)]
    [InlineData("control-actor", true)]
    [InlineData("control-role", true)]
    [InlineData("control-comma", true)]
    [InlineData("control-longer", true)]
    [InlineData("control-mention", true)]
    [InlineData("control-phrase", true)]
    [InlineData("edited-reminder", false)]
    [InlineData("unique-reminder", true)]
    [InlineData("unique-polite-room", true)]
    [InlineData("unregistered", true)]
    [InlineData("partial-name", true)]
    [InlineData("partial-verb", true)]
    [InlineData("unrelated-verb", true)]
    [InlineData("unbound", false)]
    [InlineData("same-value-edited", false)]
    [InlineData("unique", true)]
    [InlineData("unique-room", true)]
    [InlineData("other-owner", true)]
    [InlineData("other-verb", true)]
    [InlineData("other-name", true)]
    [InlineData("original-unchanged", true)]
    [InlineData("original-edit", false)]
    [InlineData("original-retracted", false)]
    [InlineData("original-foreign", false)]
    [InlineData("original-assistant", false)]
    [InlineData("original-unknown", false)]
    [InlineData("original-different-question", true)]
    [InlineData("original-other-edited", true)]
    [InlineData("original-history-edited", true)]
    [InlineData("original-target-edited", false)]
    public async Task A_direct_ranked_activity_requires_a_unique_current_person_when_verification_is_enabled(
        string mode, bool keep)
    {
        bool pending = mode.StartsWith("pending", StringComparison.Ordinal) || mode.StartsWith("control-", StringComparison.Ordinal) ||
            mode is "other-name" or "other-verb" or "partial-name" or "partial-verb" or "unrelated-verb";
        bool place = mode.EndsWith("-place", StringComparison.Ordinal);
        string action = place ? "lives in York" : "repairs clocks";
        string first = pending || mode == "unbound" ? "Joan Lake paints murals." : $"Joan Lake {action}.";
        string later = $"Another Joan Lake {action}.";
        await StoreTwoTurns(first, later);
        bool sourceCheck = mode.StartsWith("original-", StringComparison.Ordinal);
        if (mode != "original-unknown")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message) WHERE m.id IN ['turn-1','turn-2']
                SET m.role='user', m.timestamp=datetime()-duration('PT2M')
                """));
        bool withHistory = mode is "original-history-edited" or "original-target-edited";
        var client = withHistory ? Substitute.For<AI.IChatClient>() : null;
        await using var host = Host(conversationalPolicies: true, writerClient: client);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var painting = new ExtractedFact { Subject = "Joan Lake", Predicate = "paints", Object = "murals" };
        var detail = new ExtractedFact
        {
            Subject = "Joan Lake", Predicate = place ? "lives in" : "repairs", Object = place ? "York" : "clocks"
        };
        if (withHistory)
        {
            var turn = new Message { MessageId = "turn-1", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = first, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-2) };
            var past = turn with { MessageId = "source", Content = "The Acme go live is on December 12, 2026",
                TimestampUtc = turn.TimestampUtc.AddMinutes(-1) };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.role='user', m.timestamp=datetime()-duration('PT3M')"));
            object[] ops = [
                new { op = "add", kind = "entity", text = "Joan Lake (PERSON)", quote = "Joan Lake" },
                new { op = "add", kind = "fact", text = "Joan Lake | repairs | clocks", quote = first }];
            client!.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
            var staged = await services.GetRequiredService<IExtractionStage>().ExtractWithContextAsync(
                new() { Targets = [turn], Context = [past] }, ExtractionTypes.All, Scope);
            staged.IdentityPlans.Single().Decision.Context.Sources.Select(f => f.SourceId).Should().Equal("turn-1", "source");
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Scope.OwnerId);
        }
        else if (mode != "unregistered")
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Joan Lake", Type = "PERSON" }],
                Facts = pending || mode == "unbound" ? [painting] : [detail]
            }, messageId: "turn-1", content: first);
        if (pending)
        {
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Joan Lake", Type = "PERSON" }], Facts = [detail]
            }, messageId: "turn-2", content: later);
            (await StoredDecisions()).Should().ContainSingle(d => d.Status == IdentityDecisionKind.Pending);
        }
        if (mode == "other-owner")
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "elsewhere", OwnerId = "other", Name = "Joan Lake", Type = "PERSON",
                Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        var fact = (await store.FindByTripleAsync(detail.Subject, detail.Predicate, detail.Object, Scope)) ??
            new Fact { FactId = "loose", Subject = detail.Subject, Predicate = detail.Predicate, Object = detail.Object,
                OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1 };
        float[] query = [0, 1, 0, 0];
        await store.UpsertAsync(fact with
        {
            Embedding = query, SourceMessageIds = mode is "same-value-edited" or "edited-reminder" ? ["turn-2"] : fact.SourceMessageIds
        });
        if (sourceCheck)
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (p:Message {id:'source'})
                FOREACH (_ IN CASE WHEN $mode = 'original-history-edited' THEN [1] ELSE [] END | SET p.content='Earlier words.')
                FOREACH (_ IN CASE WHEN $mode = 'original-other-edited' THEN [1] ELSE [] END | SET b.content='A different turn.')
                FOREACH (_ IN CASE WHEN $mode IN ['original-edit','original-different-question','original-target-edited'] THEN [1] ELSE [] END |
                    SET m.content='Joan Lake repairs lamps.')
                FOREACH (_ IN CASE WHEN $mode = 'original-retracted' THEN [1] ELSE [] END |
                    SET m.content = m.content + ' That is not true.')
                FOREACH (_ IN CASE WHEN $mode = 'original-foreign' THEN [1] ELSE [] END |
                    CREATE (:Conversation {id:'elsewhere', user_id:'someone-else'})-[:HAS_MESSAGE]->(m))
                FOREACH (_ IN CASE WHEN $mode = 'original-assistant' THEN [1] ELSE [] END | SET m.role='assistant')
                """, new { mode }));
        if (mode == "pending-other" || sourceCheck)
            await store.UpsertAsync(new Fact
            {
                FactId = "unrelated", Subject = "Jo Bell", Predicate = "repairs", Object = "locks",
                OwnerId = Scope.OwnerId, Embedding = [0.1f, 1, 0, 0], CreatedAtUtc = fact.CreatedAtUtc, Confidence = 1
            });
        bool competing = mode is "competing" or "competing-exact";
        if (competing)
            await store.UpsertAsync(new Fact
            {
                FactId = "rival", Subject = "Joan Lake", Predicate = "repairs", Object = "radios",
                OwnerId = Scope.OwnerId, Embedding = [0.1f, 1, 0, 0], CreatedAtUtc = fact.CreatedAtUtc, Confidence = 1
            });
        string question = mode switch
        {
            "competing" => "Which items does Joan Lake usually repair?",
            "other-name" or "original-different-question" => "What does Ian Dale repair?",
            "other-verb" => "What does Joan Lake paint?",
            "pending-spelling" => "What does Jóan Lake repair?",
            "pending-reminder" or "unique-reminder" or "edited-reminder" or "unregistered" =>
                "Please remind me what Joan Lake repairs.",
            "pending-long" => "What exactly does Joan Lake repair?",
            "pending-polite-room" or "unique-polite-room" => "Which items does Joan Lake usually repair?",
            "pending-qualified" => "What does Joan Lake repair after work?",
            "pending-accent" => "And what is it that Jóan Lake repairs?",
            "pending-inversion" => "Repair what, in Joan Lake’s case?",
            "pending-place" or "unique-place" => "Which city does Joan Lake live in?",
            "control-actor" => "Which items does Ian Dale repair with Joan Lake nearby?",
            "control-role" => "What, exactly, does Joan Lake’s cousin repair?",
            "control-comma" => "Which items does Joan, Lake repair?",
            "control-longer" => "Which items does Joan Lake Smith repair?",
            "control-mention" => "Does Joan Lake know what Ian repairs?",
            "control-phrase" => "Can Joan Lake give me advice about the repair?",
            "partial-name" => "Which items does Joan Lakeside repair?",
            "partial-verb" => "Which items does Joan Lake repaint?",
            "unrelated-verb" => "Please remind me what Joan Lake paints.",
            _ => "Do you know what Joan Lake repairs?"
        };
        IReadOnlyList<MemoryContextRankedItem> rawRanks = [];
        async Task<string[]> Ask(bool verify)
        {
            await using var read = host.CreateAsyncScope();
            var response = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1,
                    MaxPersonDetailFacts = 8, VerifyRankedPersonActions = verify, ValidTime = ValidTimeMode.Current,
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxRelationships = 0,
                    MaxPreferences = 0, MaxTraces = 0, MaxFacts = mode.EndsWith("-room", StringComparison.Ordinal) ? 4 :
                        mode == "pending-other" || competing || sourceCheck ? 2 : 1,
                    MinSimilarityScore = 0.99, EventDetails = false, IncludeDiagnostics = true
                }
            });
            var section = response.Context.RelevantFacts;
            var ids = section.Items.Select(item => item.FactId).ToArray();
            section.Diagnostics!.Returned.Should().Be(ids.Length);
            section.RankedItems.Select(item => item.ItemId).Should().Equal(ids);
            var prompt = AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(response);
            if (!verify) rawRanks = section.RankedItems;
            else if (sourceCheck)
            {
                prompt.Should().Contain("repairs locks");
                section.RankedItems.Select(r => r.ContextRank).Should().Equal(Enumerable.Range(1, ids.Length));
                foreach (var hit in section.RankedItems)
                    hit.Should().Be(rawRanks.Single(r => r.ItemId == hit.ItemId) with { ContextRank = hit.ContextRank });
            }
            prompt.Contains(action, StringComparison.Ordinal).Should().Be(!verify || keep);
            return ids;
        }
        var original = await Ask(false);
        original.Should().Contain(fact.FactId);
        if (mode == "pending-other" || sourceCheck) original.Should().Contain("unrelated");
        if (competing) original.Should().Contain("rival");
        (await Ask(true)).Should().Equal(keep ? original : original.Where(id => id != fact.FactId && id != "rival").ToArray());
        (await store.FindByTripleAsync(detail.Subject, detail.Predicate, detail.Object, Scope))!.FactId.Should().Be(fact.FactId);
    }

    [Theory]
    [InlineData("unbound", false)]
    [InlineData("unrelated", false)]
    [InlineData("verified", true)]
    [InlineData("withdrawn", false)]
    [InlineData("competing", false)]
    [InlineData("unmatched", true)]
    [InlineData("unbound-first", false)]
    [InlineData("source-alias", false)]
    [InlineData("verified-alias", true)]
    [InlineData("other-source", true)]
    [InlineData("ranked-competing", false)]
    [InlineData("trimmed", false)]
    [InlineData("verified-trimmed", true)]
    public async Task Ranked_role_and_action_need_an_independent_link_when_requested(string setup, bool keep)
    {
        const string text = "Robin Grey's cousin is Lara Nash. Lara Nash builds boats.";
        await StoreTwoTurns(text, "Good to know.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        bool bind = setup is "verified" or "withdrawn" or "competing" or "ranked-competing"
            or "verified-alias" or "verified-trimmed";
        bool trim = setup is "trimmed" or "verified-trimmed";
        var first = new ExtractedFact { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash" };
        var detail = new ExtractedFact { Subject = "Lara Nash", Predicate = "builds", Object = "boats" };
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON", Aliases = ["Rob Grey"] },
                new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = bind ? [first, detail] : [first]
        }, messageId: "turn-1", content: text);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync(first.Subject, first.Predicate, first.Object, Scope))!;
        var action = bind ? (await store.FindByTripleAsync(detail.Subject, detail.Predicate, detail.Object, Scope))! :
            new Fact { FactId = "unsupported", Subject = detail.Subject, Predicate = detail.Predicate, Object = detail.Object,
                Confidence = 1, OwnerId = Scope.OwnerId, CreatedAtUtc = role.CreatedAtUtc };
        float[] near = [0.1f, 1, 0, 0], query = [0, 1, 0, 0];
        await store.UpsertAsync(role with { Embedding = setup == "unbound-first" ? near : query });
        await store.UpsertAsync(action with { Embedding = setup == "unbound-first" ? query : near });
        if (trim || setup is "unrelated" or "withdrawn" or "competing" or "ranked-competing")
            await store.UpsertAsync(new Fact
            {
                FactId = "extra", OwnerId = Scope.OwnerId, CreatedAtUtc = role.CreatedAtUtc, Confidence = 1,
                Subject = trim || setup == "unrelated" ? "Ellie Park" : action.Subject,
                Predicate = setup == "withdrawn" ? "no longer builds" : "builds", Object = "kites",
                Embedding = trim || setup is "unrelated" or "ranked-competing" ? [0.12f, 1, 0, 0] : null
            });

        async Task<string[]> Ask(bool verify)
        {
            int space = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, action });
            await using var reader = Host(conversationalPolicies: true,
                contextBudget: trim ? new() { MaxCharacters = space } : null);
            await using var view = reader.CreateAsyncScope();
            var question = setup switch
            {
                "unmatched" => "What does Robin Grey's cousin sing?",
                "source-alias" or "verified-alias" => "What does Rob Grey's cousin build?",
                "other-source" => "What does Riley Lee's cousin build?",
                _ => "Do you know what Robin Grey's cousin builds?"
            };
            var result = await view.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "later", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxRelationships = 0, MaxFacts = trim || setup is "unrelated" or "ranked-competing" ? 3 : 2,
                    MinSimilarityScore = 0.99, EventDetails = false, PersonDetails = true, IncludeDiagnostics = true,
                    MaxRelatedPersonFacts = 1, PersonActionOnly = true, VerifyRankedPersonActions = verify
                }
            });
            var section = result.Context.RelevantFacts;
            var ids = section.Items.Select(f => f.FactId).ToArray();
            section.Diagnostics!.Returned.Should().Be(ids.Length);
            section.RankedItems.Select(item => item.ItemId).Should().Equal(ids);
            if (trim) result.Context.Truncated.Should().BeTrue();
            if (verify && setup == "unbound-first")
            {
                section.RankedItems.Single().RetrievalRank.Should().Be(2);
                section.RankedItems.Single().ContextRank.Should().Be(1);
            }
            if (verify && !keep) AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should().NotContain("boats");
            return ids;
        }
        var original = await Ask(false);
        original.Should().Contain([role.FactId, action.FactId]);
        if (setup is "unrelated" or "ranked-competing") original.Should().Contain("extra");
        if (trim) original.Should().NotContain("extra");
        var expected = keep ? original : original.Where(id =>
            id != action.FactId && (setup != "ranked-competing" || id != "extra")).ToArray();
        (await Ask(true)).Should().Equal(expected);
    }

    [Theory]
    [InlineData("What does Cory Lake's coach sew?", true)]
    [InlineData("What does the coach of Cory Lake sew?", true)]
    [InlineData("Can you tell me what Cory Lake's coach sews?", true)]
    [InlineData("Please remind me what Cory Lake’s coach sews.", false)]
    [InlineData("Could you please tell me what the coach of Cory Lake sews?", false)]
    [InlineData("Can you remind me what Cory Lake's coach sews these days?", false)]
    [InlineData("Would you tell me what Cory Lake's coach sews, please?", false)]
    [InlineData("Do you happen to know what Cory Lake's coach sews?", false)]
    [InlineData("I'd like to know what Cory Lake's coach sews.", false)]
    [InlineData("What exactly does Cory Lake’s coach sew?", false)]
    [InlineData("What items does the coach of Cory Lake sew?", false)]
    [InlineData("Which things does Cory Lake's coach sew?", false)]
    [InlineData("What is it that Cory Lake's coach sews?", false)]
    [InlineData("Can you remind me what Cory Lake's coach sews?", false, true)]
    [InlineData("Why do you know what Cory Lake's coach sews?", false)]
    [InlineData("Please remind me what Cory Lake's coach sewed.", false)]
    [InlineData("Could you tell me what Cory Lake's coach never sews?", false)]
    [InlineData("Could you remind me what Cory Lake's coach no longer sews?", false)]
    [InlineData("Could you tell me what Cory Lake's coach sews if asked?", false)]
    [InlineData("Which curtains does Cory Lake's coach sew?", false)]
    [InlineData("What items does Cory Lake's coach sew or mend?", false)]
    [InlineData("Please remind me what Cory Lake's coach sews and sells.", false)]
    [InlineData("What exactly does Cory Lake's coach sew on commission?", false)]
    [InlineData("Can you remind me what Cory Lake's coach's aunt sews?", false)]
    [InlineData("Please remind me what the coach of Cory Lake West sews.", false, false, false)]
    [InlineData("Please remind me what the coach of Cory Lake sews next spring.", false)]
    [InlineData("Do you happen to know what Cory Lake's coach paints?", false)]
    [InlineData("Could you please tell me what Cory Lake's dentist sews?", false)]
    [InlineData("What does Cory Lake's coach sew now?", true)]
    [InlineData("What does the coach of Cory Lake sew currently?", true)]
    [InlineData("Could you tell me what Cory Lake's coach sews at present?", true)]
    [InlineData("What does Cory Lake's coach sew nowadays?", true)]
    [InlineData("What does Cory Lake's coach sew now?", false, true)]
    [InlineData("What does Cory Lake's coach not sew now?", false)]
    [InlineData("What does Cory Lake's coach usually sew on Friday now?", false)]
    [InlineData("What does Cory Lake’s coach sew these days?", true)]
    [InlineData("What does Cory Lake’s coach currently sew these days?", true)]
    [InlineData("What does Cory Lake's coach paint?", false)]
    [InlineData("What does the dentist of Cory Lake sew?", false)]
    [InlineData("What does Cory Lake's coach not sew?", false)]
    [InlineData("What does Cory Lake's coach usually sew on Friday?", false)]
    [InlineData("What does Cory Lake's coach sew?", false, true)]
    public async Task An_action_only_hop_adds_both_facts_together_or_neither(string question, bool supported,
        bool withdrawn = false, bool namesSource = true)
    {
        var first = "Cory Lake enjoys gardening. Cory Lake's coach is Cora Hale. Cora Hale sews coats." +
            (withdrawn ? " Cory Lake no longer has as coach Cora Hale." : "");
        await StoreTwoTurns(first, "Thank you.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Cory Lake", Type = "PERSON" }, new() { Name = "Cora Hale", Type = "PERSON" }],
            Facts = [
                new() { Subject = "Cory Lake", Predicate = withdrawn ? "no longer has as coach" : "enjoys",
                    Object = withdrawn ? "Cora Hale" : "gardening" },
                new() { Subject = "Cory Lake", Predicate = "coach", Object = "Cora Hale" },
                new() { Subject = "Cora Hale", Predicate = "sews", Object = "coats" }]
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Cory Lake", "coach", "Cora Hale", Scope))!;
        var answer = (await store.FindByTripleAsync("Cora Hale", "sews", "coats", Scope))!;
        var room = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, answer });
        async Task<string[]> Ask(int? budget, bool strict = true, int maxFacts = 4)
        {
            await using var view = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = budget });
            await using var read = view.CreateAsyncScope();
            var response = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "later", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = maxFacts, EventDetails = false, PersonDetails = true, MaxRelatedPersonFacts = 1,
                    FocusRelatedPersonFacts = true, PrioritizeRelatedPair = true, PersonActionOnly = strict
                }
            });
            return response.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }
        (await Ask(null, false)).Contains(role.FactId).Should().Be(namesSource);
        (await Ask(null, maxFacts: 1)).Should().BeEmpty();
        string[] expected = supported ? [role.FactId, answer.FactId] : [];
        (await Ask(null)).Should().Equal(expected);
        (await Ask(room)).Should().Equal(expected);
        (await Ask(room - 1)).Should().BeEmpty();
        (await store.InvalidateAsync(answer.FactId, Scope)).Should().BeTrue();
        (await Ask(null)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("What does Cory Lake's coach sew?", true)]
    [InlineData("What does the coach of Cory Lake sew?", true)]
    [InlineData("What does Cory Lake's coach paint?", false)]
    [InlineData("What does Cory Lake's coach not sew?", false)]
    [InlineData("What does Cory Lake's coach sew?", false, true)]
    [InlineData("What does Cory Lake's coach sew?", true, false, "first")]
    [InlineData("What does Cory Lake's coach sew?", true, false, "last")]
    [InlineData("What does Cory Lake's coach sew?", false, false, "source")]
    [InlineData("What does Cory Lake's coach sew?", false, false, "holder")]
    [InlineData("What does Cory Lake's coach sew?", false, false, "alias")]
    [InlineData("What does Cory Lake's coach sew?", false, false, "withdrawal")]
    [InlineData("What does Cory Lake's coach sew?", false, true, "last")]
    public async Task A_ranked_relationship_can_support_an_action_without_repeating_the_relationship(
        string question, bool supported, bool withdrawn = false, string? companion = null)
    {
        var first = "Cory Lake's coach is Cora Hale. Cora Hale sews coats." +
            (withdrawn ? " Cory Lake no longer has as coach Cora Hale." : "");
        await StoreTwoTurns(first, "Thank you.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var claims = new List<ExtractedFact>
        {
            new() { Subject = "Cory Lake", Predicate = "coach", Object = "Cora Hale" },
            new() { Subject = "Cora Hale", Predicate = "sews", Object = "coats" }
        };
        if (withdrawn)
            claims.Add(new() { Subject = "Cory Lake", Predicate = "no longer has as coach", Object = "Cora Hale" });
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Cory Lake", Type = "PERSON" },
                new() { Name = "Cora Hale", Type = "PERSON", Aliases = ["Corey Hale"] }],
            Facts = claims
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Cory Lake", "coach", "Cora Hale", Scope))!;
        var answer = (await store.FindByTripleAsync("Cora Hale", "sews", "coats", Scope))!;
        float[] query = [0, 1, 0, 0];
        float[] near = [0.1f, 1, 0, 0];
        await store.UpsertAsync(role with { Embedding = companion == "last" ? near : query });
        var room = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, answer });
        async Task<string[]> Ask(int budget, int allowance = 1, int maxFacts = 2)
        {
            await using var view = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = budget });
            await using var read = view.CreateAsyncScope();
            var response = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "later", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = maxFacts, MinSimilarityScore = 0.99, EventDetails = false,
                    PersonDetails = true, MaxRelatedPersonFacts = allowance, PersonActionOnly = true
                }
            });
            return response.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }

        if (companion is not null)
        {
            var other = await store.UpsertAsync(new Fact
            {
                FactId = "other", OwnerId = Scope.OwnerId, CreatedAtUtc = role.CreatedAtUtc, Confidence = 1,
                Subject = companion switch
                {
                    "source" => role.Subject,
                    "holder" => role.Object,
                    "alias" => "Corey  Hale",
                    _ => "Rachel Flynn"
                },
                Predicate = companion == "withdrawal" ? "no longer designs" : "designs",
                Object = companion == "withdrawal" ? role.Subject : "gardens",
                Embedding = companion == "last" ? query : near
            });
            room += AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateItemChars(other);
            string[] ranked = companion == "last" ? [other.FactId, role.FactId] : [role.FactId, other.FactId];
            (await Ask(room, 0, 3)).Should().Equal(ranked);
            (await Ask(room, maxFacts: 2)).Should().Equal(ranked);
            (await Ask(room - 1, maxFacts: 3)).Should().Equal(ranked);
            string[] expanded = supported ? [.. ranked, answer.FactId] : ranked;
            (await Ask(room, maxFacts: 3)).Should().Equal(expanded);
            (await store.InvalidateAsync(answer.FactId, Scope)).Should().BeTrue();
            (await Ask(room, maxFacts: 3)).Should().Equal(ranked);
            return;
        }
        (await Ask(room, 0)).Should().Equal(role.FactId);
        (await Ask(room, maxFacts: 1)).Should().Equal(role.FactId);
        (await Ask(room - 1)).Should().Equal(role.FactId);
        string[] expected = supported ? [role.FactId, answer.FactId] : [role.FactId];
        (await Ask(room)).Should().Equal(expected);
        if (supported)
        {
            await store.UpsertAsync(answer with { Embedding = query });
            var both = await Ask(room, 0);
            both.Should().BeEquivalentTo([role.FactId, answer.FactId]);
            (await Ask(room)).Should().Equal(both);
        }
        (await store.InvalidateAsync(answer.FactId, Scope)).Should().BeTrue();
        (await Ask(room)).Should().Equal(role.FactId);
    }

    private sealed class ActionClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("alone", true)]
    [InlineData("alongside", true)]
    [InlineData("expiry", false)]
    [InlineData("new-alias", false)]
    [InlineData("foreign", true)]
    [InlineData("other-answer", false)]
    [InlineData("withdrawn", false)]
    [InlineData("other-role", false)]
    [InlineData("mismatch", false)]
    [InlineData("stale", false)]
    public async Task A_ranked_action_needs_independent_proof_before_adding_its_relationship(string setup, bool supported)
    {
        const string first = "Robin Grey's cousin is Lara Nash. Lara Nash builds boats.";
        await StoreTwoTurns(first, "Thank you.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Robin Grey", Type = "PERSON" }, new() { Name = "Lara Nash", Type = "PERSON" }],
            Facts = [new() { Subject = "Robin Grey", Predicate = "cousin", Object = "Lara Nash" },
                new() { Subject = "Lara Nash", Predicate = "builds", Object = "boats" }]
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Robin Grey", "cousin", "Lara Nash", Scope))!;
        var answer = (await store.FindByTripleAsync("Lara Nash", "builds", "boats", Scope))!;
        float[] query = [0, 1, 0, 0];
        answer = await store.UpsertAsync(answer with { Embedding = query });
        var clock = new ActionClock(DateTimeOffset.UtcNow.AddMinutes(1));
        if (setup == "expiry")
        {
            role = await store.UpsertAsync(role with { ValidUntil = clock.Now.AddHours(1) });
            role.ValidUntil.Should().NotBeNull();
        }
        var ranked = new List<Fact> { answer };
        if (setup is "alongside" or "foreign" or "withdrawn" or "other-answer" or "other-role")
        {
            var other = await store.UpsertAsync(new Fact
            {
                FactId = "second", OwnerId = setup == "foreign" ? "another" : Scope.OwnerId,
                Subject = setup switch { "alongside" => "Matt Ong", "other-role" => role.Subject, _ => answer.Subject },
                Predicate = setup switch { "withdrawn" => "no longer builds", "other-role" => role.Predicate, _ => answer.Predicate },
                Object = setup switch { "withdrawn" => answer.Object, "other-role" => "Tess James", _ => "kites" },
                CreatedAtUtc = answer.CreatedAtUtc, Confidence = 1,
                Embedding = setup == "alongside" ? new float[] { 0.1f, 1, 0, 0 } : null
            });
            if (setup == "alongside") ranked.Add(other);
        }
        var room = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(ranked.Append(role).ToArray());
        bool intervene = setup is "stale" or "expiry" or "new-alias";
        var late = new BeforeRelatedRead(fixture.TransactionRunner, async () =>
        {
            if (setup == "expiry") clock.Now = role.ValidUntil!.Value;
            else if (setup == "new-alias")
            {
                var people = write.ServiceProvider.GetRequiredService<IEntityRepository>();
                var person = (await people.GetByNameAsync(answer.Subject, scope: Scope)).Single();
                await people.UpsertAsync(person with { Aliases = ["Lara Knox"] });
                (await people.GetByIdAsync(person.EntityId))!.Aliases.Should().Contain("Lara Knox");
                await store.UpsertAsync(new Fact
                {
                    FactId = "rival", OwnerId = Scope.OwnerId, Subject = "Lara Knox", Predicate = answer.Predicate,
                    Object = "model trains", CreatedAtUtc = answer.CreatedAtUtc, Confidence = 1
                });
            }
            else await store.UpsertAsync(answer with { SourceMessageIds = ["turn-2"] });
        });
        using var listener = ObserveRelatedRead();
        async Task<string[]> Ask(int budget, int maxFacts, bool allow)
        {
            await using var view = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = budget },
                configure: services =>
                {
                    services.AddSingleton<TimeProvider>(clock);
                    if (intervene) services.AddSingleton<INeo4jTransactionRunner>(late);
                });
            await using var read = view.CreateAsyncScope();
            var question = setup == "mismatch" ? "What does Robin Grey's cousin sing?" : "What does Robin Grey's cousin build?";
            var response = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "later", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = maxFacts, MinSimilarityScore = 0.99, EventDetails = false,
                    PersonDetails = true, MaxRelatedPersonFacts = allow ? 1 : 0, PersonActionOnly = true
                }
            });
            return response.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }
        var ids = ranked.Select(f => f.FactId).ToArray();
        int slots = ids.Length + 1;
        (await Ask(room, slots, false)).Should().Equal(ids);
        (await Ask(room, slots - 1, true)).Should().Equal(ids);
        (await Ask(room - 1, slots, true)).Should().Equal(ids);
        string[] expected = supported ? [.. ids, role.FactId] : ids;
        var result = await Ask(room, slots, true);
        late.Interventions.Should().Be(intervene ? 1 : 0);
        result.Should().Equal(expected);
    }

    private static ActivityListener ObserveRelatedRead()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = s => s == AgentMemoryDiagnostics.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static IAsyncQueryRunner InterceptIdentityRead(IAsyncQueryRunner actual, Func<string, Task> before)
    {
        var proxy = Substitute.For<IAsyncQueryRunner>();
        async Task<IResultCursor> RunAsync(string query, object parameters)
        {
            await before(query);
            return await actual.RunAsync(query, parameters);
        }
        proxy.RunAsync(Arg.Any<string>(), Arg.Any<object>())
            .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
        proxy.RunAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object?>>())
            .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
        return proxy;
    }

    // Intervene on the final read with a committed write from a different scope.
    // Wait for that write before issuing the read, without sleeps or a race between tasks.
    private sealed class BeforeRelatedRead(INeo4jTransactionRunner inner, Func<Task> change)
        : INeo4jTransactionRunner, INeo4jAtomicTransactionRunner, INeo4jSingleStatementReader
    {
        public int Interventions { get; private set; }
        public int ManagedInterventions { get; private set; }
        public Func<IAsyncQueryRunner, IAsyncQueryRunner>? DecorateSingle { get; set; }
        public Func<IAsyncQueryRunner, IAsyncQueryRunner>? Decorate { get; set; }
        public bool? InWriteUnit => inner.InWriteUnit;
        public bool HasActiveWriteTransaction => ((INeo4jAtomicTransactionRunner)inner).HasActiveWriteTransaction;
        public Task<T> ExecuteAtomicWriteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) =>
            ((INeo4jAtomicTransactionRunner)inner).ExecuteAtomicWriteAsync(work, cancellationToken);

        public async Task<T> ReadSingleAsync<T>(Func<IAsyncQueryRunner, Task<T>> work, CancellationToken cancellationToken = default)
        {
            if (Activity.Current?.OperationName == "memory.recall.related-person")
            {
                await change();
                Interventions++;
            }
            return await ((INeo4jSingleStatementReader)inner).ReadSingleAsync(
                runner => work(DecorateSingle?.Invoke(runner) ?? runner), cancellationToken);
        }

        public async Task<T> ReadAsync<T>(Func<IAsyncQueryRunner, Task<T>> work, CancellationToken cancellationToken = default)
        {
            if (Activity.Current?.OperationName == "memory.recall.related-person")
            {
                await change();
                Interventions++;
                ManagedInterventions++;
            }
            return await inner.ReadAsync(runner => work(Decorate?.Invoke(runner) ?? runner), cancellationToken);
        }

        public Task ReadAsync(Func<IAsyncQueryRunner, Task> work, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(work, cancellationToken);

        public Task<T> WriteAsync<T>(Func<IAsyncQueryRunner, Task<T>> work, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(work, cancellationToken);

        public Task WriteAsync(Func<IAsyncQueryRunner, Task> work, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(work, cancellationToken);
    }

    [Theory]
    [InlineData(true, "sources")]
    [InlineData(false, "sources")]
    [InlineData(true, "confidence")]
    [InlineData(false, "confidence")]
    [InlineData(true, "trust")]
    [InlineData(false, "trust")]
    [InlineData(true, "withdrawn")]
    [InlineData(false, "withdrawn")]
    [InlineData(true, "other-owner")]
    [InlineData(false, "other-person")]
    [InlineData(true, "expired")]
    [InlineData(false, "future")]
    [InlineData(true, "harmless")]
    [InlineData(false, "limit")]
    [InlineData(true, "overlong")]
    [InlineData(false, "empty-key")]
    [InlineData(true, "action")]
    [InlineData(false, "action")]
    [InlineData(true, "target-alias")]
    [InlineData(false, "source-alias")]
    [InlineData(false, "unrelated-target")]
    [InlineData(false, "at-cap")]
    [InlineData(true, "over-cap")]
    [InlineData(true, "other-activity")]
    [InlineData(false, "other-activity-alias")]
    [InlineData(true, "other-holder")]
    [InlineData(false, "other-holder-alias")]
    [InlineData(true, "other-activity-expired")]
    [InlineData(false, "other-activity-elsewhere")]
    [InlineData(true, "source-activity")]
    [InlineData(false, "target-role")]
    public async Task An_action_requires_the_same_relationship_evidence_at_the_last_read(bool ranked, string change)
    {
        const string first = "Iris Lang's coach is Andy Wells. Andy Wells sews coats.";
        await StoreTwoTurns(first, "Iris Lang's coach is Andy Wells.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Iris Lang", Type = "PERSON", Aliases = ["Ivy Lang"] },
                new() { Name = "Andy Wells", Type = "PERSON", Aliases = ["Andrew Wells"] }],
            Facts = [new() { Subject = "Iris Lang", Predicate = "coach", Object = "Andy Wells", Confidence = 0.9 },
                new() { Subject = "Andy Wells", Predicate = "sews", Object = "coats", Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Iris Lang", "coach", "Andy Wells", Scope))!;
        var action = (await store.FindByTripleAsync("Andy Wells", "sews", "coats", Scope))!;
        float[] query = ranked ? [0, 1, 0, 0] : [];
        if (ranked) role = await store.UpsertAsync(role with { Embedding = query });
        Fact Alternative(string subject, string predicate, string value) => new()
        {
            FactId = "alternative", OwnerId = Scope.OwnerId, Subject = subject, Predicate = predicate, Object = value,
            CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-3), Confidence = 1
        };
        var updated = change switch
        {
            "other-activity" => Alternative(action.Subject, action.Predicate, "shirts"),
            "other-activity-alias" => Alternative("Andrew Wells", action.Predicate, "shirts"),
            "other-holder" => Alternative(role.Subject, role.Predicate, "May Stuart"),
            "other-holder-alias" => Alternative("Ivy Lang", role.Predicate, "May Stuart"),
            "other-activity-expired" => Alternative(action.Subject, action.Predicate, "shirts") with
                { ValidUntil = DateTimeOffset.UtcNow.AddMinutes(-1) },
            "other-activity-elsewhere" => Alternative(action.Subject, action.Predicate, "shirts") with
                { OwnerId = "another" },
            "source-activity" => Alternative(role.Subject, action.Predicate, "shirts"),
            "target-role" => Alternative(action.Subject, role.Predicate, "May Stuart"),
            "sources" => role with { SourceMessageIds = [.. role.SourceMessageIds, "turn-2"] },
            "confidence" => role with { Confidence = 0.95 },
            "trust" => role with { Metadata = role.Metadata.WithTrustLevel(MemoryTrustLevel.ToolDerived) },
            "withdrawn" or "expired" or "future" or "other-owner" or "other-person" or "harmless" or
                "limit" or "overlong" or "empty-key" or "action" or "source-alias" or "target-alias" or
                "unrelated-target" or "at-cap" or "over-cap" => new Fact
            {
                FactId = "intervening", OwnerId = change == "other-owner" ? "another" : Scope.OwnerId,
                Subject = change switch
                {
                    "other-person" => "Irina Lang",
                    "source-alias" => "Ivy Lang",
                    "target-alias" => "Andrew Wells",
                    "action" or "unrelated-target" => action.Subject,
                    _ => role.Subject
                },
                Predicate = change switch
                {
                    "harmless" or "at-cap" or "over-cap" => "speaks to",
                    "limit" => new string('a', 128),
                    "overlong" => new string('a', 129),
                    "empty-key" => "___",
                    "action" or "target-alias" => "no longer sews",
                    "unrelated-target" => "buys",
                    _ => "no longer has as coach"
                },
                Object = change is "action" or "target-alias" or "unrelated-target" ? action.Object : role.Object,
                CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-3),
                ValidUntil = change == "expired" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null,
                ValidFrom = change == "future" ? DateTimeOffset.UtcNow.AddMinutes(2) : null,
                Confidence = 1
            },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        if (change == "trust") role.Metadata.GetTrustLevel().Should().NotBe(updated.Metadata.GetTrustLevel());
        var runner = new BeforeRelatedRead(fixture.TransactionRunner, async () =>
        {
            if (change is "at-cap" or "over-cap")
            {
                // Two existing claims, one per endpoint. Use distinct unbound
                // records to isolate the last read from the binding page cap.
                var additions = Enumerable.Range(0, change == "at-cap" ? 62 : 63)
                    .Select(i => updated with { FactId = $"intervening-{i}", Object = $"Visitor {i}" }).ToArray();
                (await store.UpsertBatchAsync(additions)).Should().HaveCount(additions.Length);
            }
            else await store.UpsertAsync(updated);
        });
        using var listener = ObserveRelatedRead();
        async Task<Fact[]> Ask(bool intervene)
        {
            await using var view = Host(conversationalPolicies: true, configure: services =>
            {
                if (intervene) services.AddSingleton<INeo4jTransactionRunner>(runner);
            });
            await using var read = view.CreateAsyncScope();
            const string question = "What does Iris Lang's coach sew?";
            var response = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "later", Query = question, Question = question, QueryEmbedding = query,
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 2, MinSimilarityScore = 0.99, EventDetails = false,
                    PersonDetails = true, MaxRelatedPersonFacts = 1, PersonActionOnly = true
                }
            });
            return response.Context.RelevantFacts.Items.ToArray();
        }

        (await Ask(false)).Select(f => f.FactId).Should().Equal(role.FactId, action.FactId);
        var during = await Ask(true);
        runner.Interventions.Should().Be(1);
        var after = await Ask(false);
        if (updated.FactId != role.FactId)
        {
            string[] expected = change is "withdrawn" or "overlong" or "empty-key" or "action" or "source-alias"
                or "target-alias" or "over-cap"
                or "other-activity" or "other-activity-alias" or "other-holder" or "other-holder-alias"
                ? ranked ? [role.FactId] : []
                : [role.FactId, action.FactId];
            during.Select(f => f.FactId).Should().Equal(expected);
            after.Select(f => f.FactId).Should().Equal(expected);
            return;
        }
        after.Select(f => f.FactId).Should().Equal(role.FactId, action.FactId);
        after[0].SourceMessageIds.Should().Equal(updated.SourceMessageIds);
        after[0].Confidence.Should().Be(updated.Confidence);
        after[0].Metadata.GetTrustLevel().Should().Be(updated.Metadata.GetTrustLevel());
        if (!ranked) during.Should().BeEmpty();
        else
        {
            var retained = during.Should().ContainSingle().Which;
            retained.FactId.Should().Be(role.FactId);
            retained.SourceMessageIds.Should().Equal(role.SourceMessageIds);
            retained.Confidence.Should().Be(role.Confidence);
            retained.Metadata.GetTrustLevel().Should().Be(role.Metadata.GetTrustLevel());
        }
    }

    [Fact]
    public async Task A_focused_role_and_its_verified_answer_can_share_the_budget_of_two_facts()
    {
        const string first = "Vera Lin reads comics. Vera Lin grows tomatoes. Vera Lin's tutor is Otto Dale. Otto Dale builds clocks.";
        await StoreTwoTurns(first, "Thank you.");
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        await Ingest(write.ServiceProvider, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Vera Lin", Type = "PERSON" }, new() { Name = "Otto Dale", Type = "PERSON" }],
            Facts = [
                new() { Subject = "Vera Lin", Predicate = "reads", Object = "comics" },
                new() { Subject = "Vera Lin", Predicate = "grows", Object = "tomatoes" },
                new() { Subject = "Vera Lin", Predicate = "tutor", Object = "Otto Dale" },
                new() { Subject = "Otto Dale", Predicate = "builds", Object = "clocks" }]
        }, messageId: "turn-1", content: first);
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var role = (await store.FindByTripleAsync("Vera Lin", "tutor", "Otto Dale", Scope))!;
        var answer = (await store.FindByTripleAsync("Otto Dale", "builds", "clocks", Scope))!;
        var room = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateChars(new[] { role, answer });
        async Task<string[]> Ask(bool prefer, int? budget, string verb = "build",
            TruncationStrategy strategy = TruncationStrategy.OldestFirst, int limit = 1)
        {
            await using var view = Host(conversationalPolicies: true,
                contextBudget: new() { MaxCharacters = budget, TruncationStrategy = strategy });
            await using var read = view.CreateAsyncScope();
            var question = $"What does Vera Lin's tutor {verb}?";
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "asking", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true, MaxRelatedPersonFacts = limit,
                    FocusRelatedPersonFacts = true, PrioritizeRelatedPair = prefer
                }
            });
            return result.Context.RelevantFacts.Items.Select(f => f.FactId).ToArray();
        }
        (await Ask(false, room)).Should().NotContain(answer.FactId);
        (await Ask(true, room)).Should().Equal(role.FactId, answer.FactId);
        (await Ask(true, room - 1)).Should().Equal(await Ask(false, room - 1));
        (await Ask(true, null)).Should().Equal(await Ask(false, null));
        (await Ask(true, room * 4)).Should().Equal(await Ask(false, room * 4));
        (await Ask(true, room, limit: 2)).Should().Equal(await Ask(false, room, limit: 2));
        Func<Task> fail = () => Ask(true, room, strategy: TruncationStrategy.Fail);
        (await fail.Should().ThrowAsync<MemoryException>()).Which.Code.Should().Be(MemoryErrorCodes.ContextBudgetExceeded);
        (await Ask(true, room, "teach")).Should().Equal(await Ask(false, room, "teach"));
        (await store.InvalidateAsync(answer.FactId, Scope)).Should().BeTrue();
        (await Ask(true, room)).Should().Equal(await Ask(false, room));
    }

    [Theory]
    [InlineData("existing", true)]
    [InlineData("off", false)]
    [InlineData("rival", false)]
    [InlineData("alias", false)]
    [InlineData("changed", false)]
    [InlineData("withdrawn", false)]
    [InlineData("pending", false)]
    [InlineData("repeat", true)]
    [InlineData("identical-vectors", false)]
    [InlineData("original-option", false)]
    [InlineData("overlap", true)]
    [InlineData("no-overlap", false)]
    [InlineData("coordinated", true)]
    [InlineData("coordinated-edited", false)]
    [InlineData("coordinated-off", false)]
    [InlineData("coordinated-rival", false)]
    public async Task A_new_holder_can_be_filed_with_a_previously_confirmed_source_only_while_proof_survives(
        string setup, bool admit)
    {
        const string first = "Robin Lake studies geology.";
        bool coordinated = setup.StartsWith("coordinated", StringComparison.Ordinal);
        var later = coordinated ? "Robin Lake's tutor, Leon Hill, collects records and designs posters."
            : "Robin Lake's tutor, Leon Hill, collects records.";
        var client = Substitute.For<AI.IChatClient>();
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var source = new { op = "add", kind = "entity", text = "Robin Lake (PERSON)", quote = "Robin Lake" };
        var role = new { op = "add", kind = "fact", text = "Robin Lake | tutor | Leon Hill",
            quote = setup is "overlap" or "no-overlap" ? "Robin Lake's tutor, Leon Hill" : later };
        var detail = new { op = "add", kind = "fact", text = "Leon Hill | collects | records",
            quote = setup switch { "overlap" => "Leon Hill, collects records.", "no-overlap" => "collects records.", _ => later } };
        var additional = new { op = "add", kind = "fact", text = "Leon Hill | designs | posters", quote = later };
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply(source, new { op = "add", kind = "fact", text = "Robin Lake | studies | geology", quote = first }),
                coordinated ? Reply(additional, role, detail) :
                setup == "pending" ? Reply(source, role, detail) : Reply(role, detail), Reply());
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().Contains("Leon Hill", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, observeRoles: setup != "off",
            vectors: setup == "identical-vectors" ? null : vectors,
            confirmedSources: setup is not ("original-option" or "coordinated-off"));
        async Task<ExtractionStageResult> Stage(IServiceProvider services, string id, string text)
        {
            var turn = await services.GetRequiredService<IShortTermMemoryService>().AddMessageAsync(new Message
            {
                MessageId = id, ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.UtcNow
            });
            var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            extraction.WriterFallbackReason.Should().BeNull();
            return extraction;
        }
        await using (var prior = host.CreateAsyncScope())
        {
            var services = prior.ServiceProvider;
            var input = await Stage(services, "turn-1", first);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        }
        var original = (await StoredDecisions()).Single().Observation.EntityId;
        await using (var write = host.CreateAsyncScope())
        {
            var services = write.ServiceProvider;
            var input = await Stage(services, "turn-2", later);
            if (setup == "original-option") input.QuotedHolder.Should().BeNull();
            if (setup != "pending")
                input.IdentityPlans.Should().ContainSingle().Which.Decision.ConfirmedEntityId.Should().Be(original);
            if (admit)
            {
                var accepted = input.IdentityPlans.Single();
                accepted.Decision.Diagnostics.Should().Contain("writer_reference_confirmed");
                var recognized = QuotedRoleHolder.Find(later, input.FilteredFacts, input.RawEntities, 0, accepted);
                recognized.Should().NotBeNull();
                input.Outcomes.Should().BeEmpty();
                input.QuotedHolder.Should().NotBeNull();
            }
            if (setup is "rival" or "alias" or "coordinated-rival")
                await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
                {
                    EntityId = "rival", Name = setup switch
                    {
                        "rival" => "Robin Lake", "coordinated-rival" => "Leon Hill", _ => "Leo King"
                    },
                    Aliases = setup == "alias" ? ["Leon Hill"] : [], Type = "PERSON",
                    OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
                });
            if (setup is "changed" or "coordinated-edited")
                await fixture.TransactionRunner.WriteAsync(async runner =>
                    { await runner.RunAsync("MATCH (m:Message {id:'turn-2'}) SET m.content='Updated'"); });
            if (setup == "withdrawn")
            {
                var store = services.GetRequiredService<IFactRepository>();
                var proof = await store.FindByTripleAsync("Robin Lake", "studies", "geology", Scope);
                (await store.InvalidateAsync(proof!.FactId, Scope)).Should().BeTrue();
            }
            var persistence = services.GetRequiredService<IPersistenceStage>();
            await persistence.PersistAsync(input, Scope.OwnerId);
            if (setup == "repeat") await persistence.PersistAsync(input, Scope.OwnerId);
        }
        await using var reload = host.CreateAsyncScope();
        var facts = reload.ServiceProvider.GetRequiredService<IFactRepository>();
        (await facts.FindByTripleAsync("Leon Hill", "collects", "records", Scope)).Should().NotBeNull();
        var holders = (await StoredDecisions()).Where(d => d.Observation.Name == "Leon Hill").ToList();
        if (admit)
            (await StoredDecisions()).Should().ContainSingle(d => d.ConfirmedEntityId == original);
        holders.Count.Should().Be(admit ? 1 : 0);
        if (!admit) return;
        var holder = holders.Single();
        holder.Status.Should().Be(IdentityDecisionKind.New);
        string[] expected = coordinated ? ["Leon Hill", "records", "posters"] : ["Leon Hill", "records"];
        (await facts.GetPersonDetailsAsync([holder.Observation.EntityId], [], 8, Scope))
            .Select(f => f.Object).Should().BeEquivalentTo(expected);
        (await facts.GetPersonDetailsAsync([original], [], 8, Scope))
            .Select(f => f.Object).Should().BeEquivalentTo(["geology", "Leon Hill"]);
        const string question = "What does Robin Lake's tutor collect?";
        var read = await reload.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = "pablito", SessionId = "asking", Query = question, Question = question, QueryEmbedding = [],
            Options = new RecallOptions
            {
                Scope = Scope, MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true, MaxRelatedPersonFacts = 1,
                FocusRelatedPersonFacts = true
            }
        });
        read.Context.RelevantFacts.Items.Select(f => f.Object).Should().Contain(["Leon Hill", "records"]);
        if (coordinated) read.Context.RelevantFacts.Items.Select(f => f.Object).Should().NotContain("posters");
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true, "edited")]
    [InlineData(true, false, true, "deleted")]
    [InlineData(true, false, true, "assistant")]
    public async Task A_fact_only_correction_cannot_return_to_the_first_person_after_a_distinct_introduction(
        bool distinct, bool withdraw, bool retain, string? change = null)
    {
        const string first = "Lena Park designs costumes.";
        var later = distinct ? "Another Lena Park repairs bicycles." : "Lena Park repairs bicycles.";
        const string correction = "Lena Park repairs watches.";
        var client = Substitute.For<AI.IChatClient>();
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply(new { op = "add", kind = "entity", text = "Lena Park (PERSON)", quote = "Lena Park" },
                    new { op = "add", kind = "fact", text = "Lena Park | designs | costumes", quote = first }),
                Reply(new { op = "add", kind = "fact", text = "Lena Park | repairs | bicycles", quote = later }),
                Reply(new { op = "add", kind = "fact", text = "Lena Park | repairs | watches", quote = correction }));
        await using var host = Host(conversationalPolicies: true, writerClient: client, retainDistinct: retain);
        async Task Write(int index, string text)
        {
            await using var write = host.CreateAsyncScope();
            var turn = await write.ServiceProvider.GetRequiredService<IShortTermMemoryService>().AddMessageAsync(new Message
            {
                MessageId = $"turn-{index}", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.UnixEpoch.AddMinutes(index)
            });
            var extracted = await write.ServiceProvider.GetRequiredService<IExtractionStage>()
                .ExtractAsync([turn], ExtractionTypes.All, Scope);
            extracted.WriterFallbackReason.Should().BeNull();
            extracted.Outcomes.Should().BeEmpty();
            extracted.FilteredFacts.Should().ContainSingle();
            if (index == 3)
            {
                extracted.FilteredFacts[0].Subject.Should().Be("Lena Park");
                extracted.FilteredFacts[0].Object.Should().Be("watches");
            }
            if (index == 2 && change is not null)
            {
                extracted.DistinctPerson.Should().NotBeNull();
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                    """
                    MATCH (m:Message {id:'turn-2'})
                    SET m.content = CASE WHEN $change='edited' THEN 'Updated' ELSE m.content END,
                        m.invalidated_at = CASE WHEN $change='deleted' THEN datetime() ELSE null END,
                        m.role = CASE WHEN $change='assistant' THEN 'assistant' ELSE m.role END
                    """, new { change }); });
            }
            await write.ServiceProvider.GetRequiredService<IPersistenceStage>().PersistAsync(extracted, Scope.OwnerId);
        }

        await Write(1, first);
        var original = (await StoredDecisions()).Single().Observation.EntityId;
        await Write(2, later);
        if (change is not null)
        {
            (await StoredDecisions()).Should().ContainSingle();
            return;
        }
        if (withdraw)
        {
            await using var edit = host.CreateAsyncScope();
            var store = edit.ServiceProvider.GetRequiredService<IFactRepository>();
            var old = await store.FindByTripleAsync("Lena Park", "repairs", "bicycles", Scope);
            (await store.InvalidateAsync(old!.FactId, Scope)).Should().BeTrue();
        }
        await Write(3, correction);
        await using var reload = host.CreateAsyncScope();
        var facts = reload.ServiceProvider.GetRequiredService<IFactRepository>();
        (await facts.FindByTripleAsync("Lena Park", "repairs", "watches", Scope)).Should().NotBeNull();
        var filed = await facts.GetPersonDetailsAsync([original], [], 8, Scope);
        filed.Any(f => f.Object == "watches").Should().Be(!distinct || !retain);
        if (distinct && retain)
        {
            var pending = (await StoredDecisions()).Single(d => d.Context.SourceMessageIds.Contains("turn-2"));
            pending.Status.Should().Be(IdentityDecisionKind.Pending);
            pending.PendingEntityIds.Should().Equal(original);
            (await StoredDecisions()).Should().NotContain(d => d.ConfirmedEntityId == original);
            var decisions = reload.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>();
            var review = await decisions.ReviewAsync(new()
            {
                DecisionId = pending.DecisionId, OperationId = "distinguish", ExpectedVersion = pending.Version,
                Action = IdentityReviewAction.Reject, CandidateEntityId = original, Actor = "fixture:owner",
                Reason = "The two people share a name."
            }, Scope.OwnerId);
            review.CurrentDecision.Status.Should().Be(IdentityDecisionKind.New);
            (await facts.GetPersonDetailsAsync([original], [], 8, Scope)).Select(f => f.Object).Should().Equal("costumes");
            var other = await facts.GetPersonDetailsAsync([pending.Observation.EntityId], [], 8, Scope);
            other.Any(f => f.Object == "bicycles").Should().Be(!withdraw);
            other.Should().NotContain(f => f.Object == "watches");
        }
    }

    [Fact]
    public async Task An_explicitly_distinct_full_name_does_not_file_a_new_fact_on_the_first_person()
    {
        const string first = "Nadia Perez runs our choir.";
        const string later = "Another Nadia Perez teaches sculpture.";
        await StoreTwoTurns(first, later);
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        const string name = "Nadia Perez";
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = name, Predicate = "runs", Object = "our choir", Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var person = (await StoredDecisions()).Single().Observation.EntityId;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1,
                Reference = new() { EntityId = person, Quote = name } }],
            Facts = [new() { Subject = name, Predicate = "teaches", Object = "sculpture", Confidence = 1 }]
        }, messageId: "turn-2", content: later);
        await using var reload = host.CreateAsyncScope();
        var facts = reload.ServiceProvider.GetRequiredService<IFactRepository>();
        (await facts.GetPersonDetailsAsync([person], [], 8, Scope)).Select(f => f.Object).Should().Equal("our choir");
        var laterDecision = (await StoredDecisions()).Single(d => d.Observation.EntityId != person);
        laterDecision.Status.Should().Be(IdentityDecisionKind.Pending);
        laterDecision.PendingEntityIds.Should().Contain(person);
        (await ExportFile(services)).Facts.Should().HaveCount(2);
    }

    [Fact]
    public async Task Focused_person_details_preserve_open_questions_after_reloading_the_owner()
    {
        const string text = "Nia Young teaches ceramics and collects buttons.";
        await StoreTwoTurns(text, "Good to know.");
        await using var host = Host(conversationalPolicies: true);
        await using (var write = host.CreateAsyncScope())
        {
            await Ingest(write.ServiceProvider, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Nia Young", Type = "PERSON", Confidence = 1 }],
                Facts = [new() { Subject = "Nia Young", Predicate = "teaches", Object = "ceramics", Confidence = 1 },
                    new() { Subject = "Nia Young", Predicate = "collects", Object = "buttons", Confidence = 1 }]
            }, messageId: "turn-1", content: text);
        }
        await using var reload = host.CreateAsyncScope();
        var reader = reload.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<string[]> Ask(string question, bool focus)
        {
            var result = await reader.RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "scenario", Query = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true, FocusPersonDetails = focus
                }
            });
            return result.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }
        const string narrow = "What does Nia Young teach?";
        var baseline = await Ask(narrow, false);
        baseline.Should().BeEquivalentTo(["ceramics", "buttons"]);
        (await Ask(narrow, true)).Should().Equal("ceramics");
        (await Ask("Tell me about Nia Young.", true)).Should().Equal(baseline);
        (await Ask("What does Nia Young drive?", true)).Should().Equal(baseline);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Repeated_fact_requires_the_latest_sources_binding_for_direct_and_related_reads(bool role, bool rebind)
    {
        const string first = "Lyn Dale's mentor is Tom Wood. Tom Wood teaches glassblowing.";
        const string person = "Tom Wood";
        const string student = "Lyn Dale";
        var later = role ? "Lyn Dale's mentor is Tom Wood." : "Tom Wood teaches glassblowing.";
        await StoreTwoTurns(first, later);
        await using var host = Host(conversationalPolicies: true);
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = student, Type = "PERSON", Confidence = 1 },
                new() { Name = person, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = student, Predicate = "mentor", Object = person, Confidence = 1 },
                new() { Subject = person, Predicate = "teaches", Object = "glassblowing", Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var store = services.GetRequiredService<IFactRepository>();
        var people = await store.GetPersonIdentitiesAsync(1000, Scope);
        var lyn = people.Single(p => p.Surfaces.Contains(student)).EntityId;
        var tom = people.Single(p => p.Surfaces.Contains(person)).EntityId;
        var original = (await ExportFile(services)).Facts.Single(f => f.Predicate == (role ? "mentor" : "teaches"));

        async Task<string[]> Ask()
        {
            await using var read = host.CreateAsyncScope();
            const string question = "What does Lyn Dale's mentor teach?";
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true,
                    MaxRelatedPersonFacts = 1, FocusRelatedPersonFacts = true
                }
            });
            return result.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }

        (await Ask()).Should().Equal(person, "glassblowing");
        if (rebind)
        {
            var teacher = new ExtractedEntity { Name = person, Type = "PERSON", Confidence = 1,
                Reference = new() { EntityId = tom, Quote = person } };
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = role ? [teacher, new() { Name = student, Type = "PERSON", Confidence = 1,
                    Reference = new() { EntityId = lyn, Quote = student } }] : [teacher],
                Facts = [new() { Subject = original.Subject, Predicate = original.Predicate, Object = original.Object, Confidence = 1 }]
            }, messageId: "turn-2", content: later);
        }
        else
        {
            await store.UpsertAsync(original with { SourceMessageIds = ["turn-2"] });
        }
        var latest = (await ExportFile(services)).Facts.Single(f => f.Predicate == original.Predicate);
        latest.FactId.Should().Be(original.FactId);
        latest.SourceMessageIds.Should().Equal("turn-2");
        if (rebind)
        {
            (await Ask()).Should().Equal([person, "glassblowing"], "a checked repeat should still have exactly one current path");
            var second = (await StoredDecisions()).Single(d => d.ConfirmedEntityId == tom);
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = second.DecisionId, OperationId = "withdraw-teacher", ExpectedVersion = second.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The later source describes a namesake"
            }, "pablito");
        }
        (await Ask()).Should().NotContain("glassblowing", "an old binding cannot authorise the latest assertion");
        (await store.GetPersonDetailsAsync([tom], [], 8, Scope)).Should().NotContain(f => f.FactId == original.FactId);
        (await store.GetNamedPersonDetailsAsync([tom], [], 8, Scope)).Facts.Should().NotContain(f => f.FactId == original.FactId);
        if (role && !rebind)
            (await store.GetPersonDetailsAsync([lyn], [], 8, Scope)).Should().BeEmpty();
    }

    [Fact]
    public async Task Repeated_event_facts_require_current_support_on_the_seed_and_each_detail()
    {
        using var host = Host();
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        await Ingest(services, Input() with { Facts = [
            new() { Subject = "Acme go live", Predicate = "is scheduled", Object = "December 12, 2026", Confidence = 1,
                OccurredOn = DateTimeOffset.Parse("2026-12-12T00:00:00Z") },
            new() { Subject = "Acme go live", Predicate = "location", Object = "Porto", Confidence = 1 },
            new() { Subject = "Acme go live", Predicate = "attendance", Object = "optional", Confidence = 1 }
        ] });
        var facts = services.GetRequiredService<IFactRepository>();
        var stored = await facts.GetBySubjectAsync("Acme go live", Scope);
        var seed = stored.Single(f => f.Predicate == "is scheduled");
        (await facts.GetEventDetailsAsync([seed.FactId], [], 8, Scope)).Should().HaveCount(2);
        await facts.UpsertAsync(stored.Single(f => f.Predicate == "location") with { SourceMessageIds = ["another"] });
        (await facts.GetEventDetailsAsync([seed.FactId], [], 8, Scope)).Should().ContainSingle().Which.Predicate.Should().Be("attendance");
        await facts.UpsertAsync(seed with { SourceMessageIds = ["another"] });
        (await facts.GetEventDetailsAsync([seed.FactId], [], 8, Scope)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("withdraw")]
    [InlineData("expired")]
    [InlineData("mixed")]
    [InlineData("overlap")]
    public async Task A_verified_role_can_disambiguate_its_holder_only_with_independent_current_support(string veto)
    {
        const string first = "Eve Shaw's mentor is Robin Chen.";
        const string second = "Robin Chen teaches botany.";
        const string rival = "Another Robin Chen teaches history.";
        const string student = "Eve Shaw";
        const string name = "Robin Chen";
        await StoreTwoTurns(first, second);
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) CREATE (c)-[:HAS_MESSAGE]->(:Message " +
            "{id:'third', conversation_id:'conversation', content:$rival, session_id:'scenario'})", new { rival }); });
        await using var host = Host(conversationalPolicies: true);
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = student, Type = "PERSON", Confidence = 1 },
                new() { Name = name, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = student, Predicate = "mentor", Object = name, Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var target = (await store.GetPersonIdentitiesAsync(1000, Scope)).Single(p => p.Surfaces.Contains(name)).EntityId;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1,
                Reference = new() { EntityId = target, Quote = name } }],
            Facts = [new() { Subject = name, Predicate = "teaches", Object = "botany", Confidence = 1 }]
        }, messageId: "turn-2", content: second);
        var confirmation = (await StoredDecisions()).Single(d => d.ConfirmedEntityId == target);
        async Task<string[]> Ask(bool useBinding, int relationships = 0)
        {
            const string question = "What does Eve Shaw's mentor teach?";
            await using var reload = host.CreateAsyncScope();
            var result = await reload.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "scenario", Query = question, Question = question, QueryEmbedding = [],
                Options = new RecallOptions
                {
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true,
                    MaxRelatedPersonFacts = 1, FocusRelatedPersonFacts = true, ResolveRelatedByBinding = useBinding,
                    MaxRelationships = relationships
                }
            });
            return result.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }
        (await Ask(false)).Should().Equal(name, "botany");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = name, Predicate = "teaches", Object = "history", Confidence = 1 }]
        }, messageId: "third", content: rival);
        var open = (await StoredDecisions()).Single(d => d.Status == IdentityDecisionKind.Pending);
        open.PendingEntityIds.Should().Contain(target);
        (await Ask(true)).Should().Equal(name);
        var current = open;
        foreach (var candidate in open.PendingEntityIds)
        {
            if (!current.PendingEntityIds.Contains(candidate)) continue;
            current = (await decisions.ReviewAsync(new()
            {
                DecisionId = current.DecisionId, ExpectedVersion = current.Version, OperationId = "separate-" + current.Version,
                Action = IdentityReviewAction.Reject, CandidateEntityId = candidate,
                Actor = "fixture:owner", Reason = "The later teacher is a different person"
            }, "pablito")).CurrentDecision;
        }
        current.Status.Should().Be(IdentityDecisionKind.New);
        (await Count("(:Fact {predicate:'teaches'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(2);
        var roster = (await store.GetPersonIdentitiesAsync(1000, Scope)).Where(p => p.Surfaces.Contains(name)).ToArray();
        roster.Should().HaveCount(2);
        roster.Single(p => p.EntityId == target).Confirmed.Should().BeTrue();
        roster.Single(p => p.EntityId == open.Observation.EntityId).Confirmed.Should().BeTrue();
        (await Ask(false)).Should().Equal(name);
        (await Ask(true)).Should().Equal(name, "botany");
        if (veto == "mixed")
        {
            (await Ask(true, 1)).Should().Equal(name);
            return;
        }
        if (veto == "expired")
        {
            await fixture.TransactionRunner.WriteAsync(runner => runner.RunAsync(
                "MATCH (f:Fact {object:'history'}) SET f.valid_until=datetime('2025-01-01T00:00:00Z')"));
            (await Ask(true)).Should().Equal(name);
            return;
        }
        if (veto == "overlap")
        {
            var lesson = (await store.GetBySubjectAsync(name, Scope)).Single(f => f.Object == "botany");
            await store.UpsertAsync(lesson with { SourceMessageIds = ["turn-1", "turn-2"] });
            (await Ask(true)).Should().Equal(name);
            return;
        }
        await decisions.ReviewAsync(new()
        {
            DecisionId = confirmation.DecisionId, ExpectedVersion = confirmation.Version, OperationId = "withdraw-lesson",
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The original attribution was withdrawn"
        }, "pablito");
        (await Ask(true)).Should().Equal(name);
    }

    [Fact]
    public async Task Named_role_reaches_the_other_persons_later_statement_only_through_a_current_binding()
    {
        const string first = "Livia Cruz's mentor is Tomás Luna.";
        const string later = "Tomás Luna recommends taking the morning train.";
        var client = Substitute.For<AI.IChatClient>();
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Reply([
                new { op = "add", kind = "entity", text = "Livia Cruz (PERSON)", quote = "Livia Cruz" },
                new { op = "add", kind = "entity", text = "Tomás Luna (PERSON)", quote = "Tomás Luna" },
                new { op = "add", kind = "fact", text = "Livia Cruz | mentor | Tomás Luna", quote = first }
            ]), Reply([new { op = "add", kind = "fact", text = "Tomás Luna -[RECOMMENDS]-> taking the morning train", quote = later }]));
        await using var host = Host(conversationalPolicies: true, writerClient: client);
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        async Task WriteTurn(int index, string text)
        {
            var turn = new Message
            {
                MessageId = $"turn-{index}", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z").AddMinutes(index)
            };
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) " +
                "CREATE (c)-[:HAS_MESSAGE]->(:Message {id:$id, conversation_id:'conversation', content:$text, session_id:'scenario'})",
                new { id = turn.MessageId, text }); });
            var extracted = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(extracted, Scope.OwnerId);
        }

        await WriteTurn(1, first);
        await WriteTurn(2, later);
        await client.Received(2).GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(),
            Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>());
        (await Count("(:Fact {predicate:'mentor'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(2);
        var second = (await StoredDecisions()).Should().ContainSingle(d => d.ConfirmedEntityId != null).Which;

        await using var reload = host.CreateAsyncScope();
        var reader = reload.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<string[]> Ask(int limit, string? outcome, string question = "What does Livia Cruz's mentor recommend?",
            bool focus = false)
        {
            using var parent = new Activity("test.role").Start();
            var totals = new List<Activity>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s == AgentMemoryDiagnostics.Source,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = span =>
                {
                    if (span.Parent == parent && span.OperationName == "memory.recall.total") totals.Add(span);
                }
            };
            ActivitySource.AddActivityListener(listener);
            var result = await reader.RecallAsync(new RecallRequest
            {
                UserId = "pablito", SessionId = "scenario", Query = question, Question = question,
                QueryEmbedding = [], // Isolate the graph route. No semantic hits or message excerpts.
                Options = new RecallOptions
                {
                    MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                    MaxTraces = 0, MaxFacts = 4, EventDetails = false, PersonDetails = true,
                    MaxRelatedPersonFacts = limit, FocusRelatedPersonFacts = focus
                }
            });
            totals.Should().ContainSingle().Which.GetTagItem("memory.recall.related_person.outcome").Should().Be(outcome);
            var context = result.Context;
            context.RelevantMessages.Items.Should().BeEmpty();
            context.RecentMessages.Items.Should().BeEmpty();
            return context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }

        (await Ask(0, null)).Should().Equal("Tomás Luna");
        (await Ask(0, null, focus: true)).Should().Equal("Tomás Luna");
        (await Ask(1, "added", focus: true)).Should().Equal("Tomás Luna", "taking the morning train");
        (await Ask(1, "none_selected", "What does Livia Cruz's mentor collect?", focus: true)).Should().Equal("Tomás Luna");
        (await Ask(1, "unsupported_question", "Tell me about Livia Cruz.")).Should().Equal("Tomás Luna");
        (await Ask(1, "no_single_role", "What does Livia Cruz's coach recommend?")).Should().Equal("Tomás Luna");
        (await Ask(1, "added")).Should().Equal("Tomás Luna", "taking the morning train");

        var store = services.GetRequiredService<IFactRepository>();
        var another = new Fact
        {
            FactId = "second-mentor", Subject = "Livia Cruz", Predicate = "mentor", Object = "Bea Sol",
            OwnerId = "pablito", CreatedAtUtc = DateTimeOffset.UnixEpoch, Confidence = 1
        };
        await store.UpsertAsync(another with { FactId = "unrelated-mentor", OwnerId = "elsewhere" });
        (await Ask(1, "added")).Should().Equal("Tomás Luna", "taking the morning train");
        var conflict = await store.UpsertAsync(another);
        (await Ask(1, "no_verified_details")).Should().Equal(["Tomás Luna"], "an unbound second mentor can veto a role, never establish it");
        (await store.InvalidateAsync(conflict.FactId, Scope)).Should().BeTrue();
        (await Ask(1, "added")).Should().Equal("Tomás Luna", "taking the morning train");
        await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
        {
            DecisionId = second.DecisionId, OperationId = "withdraw-mentor-statement", ExpectedVersion = second.Version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The later turn described a namesake"
        }, "pablito");
        // Revocation separates the namesake again. The name page now rules out
        // the target before the repository is asked for any details.
        (await Ask(1, "no_single_target")).Should().Equal("Tomás Luna");
        (await Ask(1, "no_single_target", focus: true)).Should().Equal("Tomás Luna");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Uncertain_person_reference_retains_the_fact_without_assigning_it_to_the_known_person(bool guard, bool implied)
    {
        const string name = "Tomás Luna";
        const string text = "Tomás Luna scored a hat trick, but not the one I mentioned earlier.";
        await using var host = Host(conversationalPolicies: true,
            configure: services => services.Configure<IdentityResolutionOptions>(o => o.DeferUncertainPersonReferences = guard));
        await using var scope = host.CreateAsyncScope();
        var (services, person) = await TomasMetBefore(scope, text, name);
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1,
                Reference = new() { EntityId = person, Quote = name, Implied = implied } }],
            Facts = [new() { Subject = name, Predicate = "scored", Object = "a hat trick", Confidence = 1 }]
        }, messageId: "turn-2", content: text);

        const string fact = "(:Fact {object:'a hat trick'})";
        (await Count(fact)).Should().Be(1);
        (await Count(fact + $"-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{person}'}})"))
            .Should().Be(guard ? 0 : 1);
        var decisions = await StoredDecisions();
        if (guard && implied) decisions.Should().ContainSingle();
        else if (guard) decisions.Should().ContainSingle(d => d.Status == IdentityDecisionKind.Pending &&
            d.Diagnostics.Contains("writer_reference_uncertain_source"));
        else decisions.Should().ContainSingle(d => d.ConfirmedEntityId == person);
    }

    [Theory]
    [InlineData(true, true, "Tomás Luna paints signs. Ariel Lane repairs bicycles.", false)]
    [InlineData(true, false, "Tomás Luna paints signs. Ariel Lane repairs bicycles.", false)]
    [InlineData(true, true, "Tomás Luna paints signs while Ariel Lane repairs bicycles.", false)]
    [InlineData(true, false, "Tomás Luna met Ariel Lane. He repairs bicycles.", false)]
    [InlineData(true, false, "Tomás Luna repairs bicycles. Ariel Lane repairs bicycles.", false)]
    [InlineData(true, true, "Tomás Luna repairs bicycles. Ariel Lane paints signs.", true)]
    [InlineData(true, false, "Tomás Luna, who paints signs, repairs bicycles.", true)]
    [InlineData(false, false, "Tomás Luna paints signs. Ariel Lane repairs bicycles.", true)]
    [InlineData(false, true, "Tomás Luna paints signs. Ariel Lane repairs bicycles.", true)]
    public async Task Uncertain_person_action_does_not_transfer_another_named_actors_activity(
        bool guard, bool implied, string text, bool attached)
    {
        const string name = "Tomás Luna";
        await using var host = Host(conversationalPolicies: true,
            configure: services => services.Configure<IdentityResolutionOptions>(o => o.DeferUncertainPersonReferences = guard));
        await using var scope = host.CreateAsyncScope();
        var (services, person) = await TomasMetBefore(scope, text, name);
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1,
                Reference = new() { EntityId = person, Quote = name, Implied = implied } }],
            Facts = [new() { Subject = name, Predicate = "repairs", Object = "bicycles", Confidence = 1,
                SourceQuoteStart = 0, SourceQuoteEnd = text.Length }]
        }, messageId: "turn-2", content: text);

        const string fact = "(:Fact {object:'bicycles'})";
        (await Count(fact)).Should().Be(1);
        (await Count(fact + $"-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{person}'}})"))
            .Should().Be(attached ? 1 : 0);
        var decisions = await StoredDecisions();
        if (attached) decisions.Should().ContainSingle(d => d.ConfirmedEntityId == person);
        else if (implied) decisions.Should().ContainSingle();
        else decisions.Should().ContainSingle(d => d.Status == IdentityDecisionKind.Pending &&
            d.Diagnostics.Contains("writer_reference_uncertain_source"));
    }

    [Theory]
    [InlineData(true, "Is it true that Nadia Perez repairs bicycles?", false)]
    [InlineData(true, "Nadia Perez never repairs bicycles.", false)]
    [InlineData(true, "Nadia Perez paints signs. Ariel Lane repairs bicycles.", false)]
    [InlineData(true, "Nadia Perez repairs bicycles.", true)]
    [InlineData(false, "Nadia Perez paints signs. Ariel Lane repairs bicycles.", true)]
    public async Task Unreferenced_person_adjudication_cannot_file_an_uncertain_activity(bool guard, string text, bool allow)
    {
        const string name = "Nadia Perez";
        var model = Substitute.For<IIdentityAdjudicator>();
        await using var host = Host(conversationalPolicies: true, adjudicator: model,
            configure: services => services.Configure<IdentityResolutionOptions>(o => o.DeferUncertainPersonReferences = guard));
        await using var scope = host.CreateAsyncScope();
        var (services, person) = await TomasMetBefore(scope, text, name);
        var calls = 0;
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            calls++;
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                decision = "same", candidateId = person, evidence = new[] { new { sourceId = "turn-2", quote = name } }
            });
        });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = name, Predicate = "repairs", Object = "bicycles", Confidence = 1,
                SourceQuoteStart = 0, SourceQuoteEnd = text.Length }]
        }, messageId: "turn-2", content: text);

        const string fact = "(:Fact {object:'bicycles'})";
        (await Count(fact)).Should().Be(1);
        (await Count(fact + $"-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{person}'}})"))
            .Should().Be(allow ? 1 : 0);
        calls.Should().Be(allow ? 1 : 0);
        var decisions = await StoredDecisions();
        if (allow) decisions.Should().ContainSingle(d => d.ConfirmedEntityId == person);
        else decisions.Should().ContainSingle(d => d.Status == IdentityDecisionKind.Pending &&
            d.PendingEntityIds.Contains(person) && d.Diagnostics.Contains("writer_reference_uncertain_source"));
    }

    private async Task<(IServiceProvider Services, string Tomas)> TomasMetBefore(IServiceScope scope, string later, string name = "Tomás")
    {
        var services = scope.ServiceProvider;
        var first = $"My son {name} starts school in September.";
        await StoreTwoTurns(first, later);
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = name, Predicate = "starts school in", Object = "September", Confidence = 1 }]
        }, messageId: "turn-1", content: first);
        var tomas = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;
        return (services, tomas);
    }

    [Theory]
    [InlineData("qualified", true)]
    [InlineData("by-role-holder", true)]
    [InlineData("by-role-binding-replay", true)]
    [InlineData("by-role-priority", true)]
    [InlineData("by-role-priority-role", true)]
    [InlineData("by-role-job-coach", true)]
    [InlineData("by-role-proof-brackets", true)]
    [InlineData("by-role-proof-as", true)]
    [InlineData("by-role-proof-description", true)]
    [InlineData("by-role-proof-other", false)]
    [InlineData("by-role-proof-reverse", false)]
    [InlineData("by-role-proof-ambiguous", false)]
    [InlineData("by-role-proof-withdrawn", false)]
    [InlineData("by-role-proof-stale", false)]
    [InlineData("by-role-job-architect", true)]
    [InlineData("by-role-job-therapist", true)]
    [InlineData("by-role-job-disabled", false)]
    [InlineData("by-role-job-withdrawn", false)]
    [InlineData("by-role-job-organization", false)]
    [InlineData("by-role-job-namesake", false)]
    [InlineData("by-role-job-swapped", false)]
    [InlineData("by-role-job-other", false)]
    [InlineData("by-role-full-name", true)]
    [InlineData("history-user/by-role-full-name", true)]
    [InlineData("history-user/by-role-first", true)]
    [InlineData("history-user/broad-qualified", true)]
    [InlineData("history-unrelated/by-role-full-name", true)]
    [InlineData("history-assistant/by-role-first", true)]
    [InlineData("history-user/by-role-full-name-withdrawn", false)]
    [InlineData("history-user/by-role-full-name-off", false)]
    [InlineData("history-user/by-role-reverse", false)]
    [InlineData("history-user/namesake", false)]
    [InlineData("history-user/unqualified", false)]
    [InlineData("history-user/old-edited", false)]
    [InlineData("history-user/old-assistant", false)]
    [InlineData("history-user/foreign-message", false)]
    [InlineData("history-altered/by-role-first", false)]
    [InlineData("history-altered/broad-qualified", false)]
    [InlineData("history-rival/by-role-first", false)]
    [InlineData("history-rival/broad-qualified", false)]
    [InlineData("history-overlap/broad-qualified", false)]
    [InlineData("intro/by-role-first", true)]
    [InlineData("intro/broad-qualified", true)]
    [InlineData("intro-both/by-role-first", true)]
    [InlineData("intro-both/broad-qualified", true)]
    [InlineData("intro-both/by-role-full-name", true)]
    [InlineData("intro-both/by-role-full-name-off", false)]
    [InlineData("intro-both/by-role-withdrawn", false)]
    [InlineData("intro-both/old-edited", false)]
    [InlineData("intro-both/old-assistant", false)]
    [InlineData("intro-both/by-role-reverse", false)]
    [InlineData("intro-both/unqualified", false)]
    [InlineData("by-role-full-name-off", false)]
    [InlineData("by-role-full-name-withdrawn", false)]
    [InlineData("by-role-first", true)]
    [InlineData("by-role-comma", true)]
    [InlineData("by-role-coordinated", true)]
    [InlineData("by-role-disabled", false)]
    [InlineData("by-role-ambiguous-source", false)]
    [InlineData("by-role-ambiguous-holder", false)]
    [InlineData("by-role-organization", false)]
    [InlineData("by-role-withdrawn", false)]
    [InlineData("by-role-competing", false)]
    [InlineData("by-role-folded", false)]
    [InlineData("by-role-missing-proof", true)]
    [InlineData("by-role-later-ambiguity", true)]
    [InlineData("by-role-reverse", false)]
    [InlineData("by-role-new", false)]
    [InlineData("by-role-other", false)]
    [InlineData("by-role-uncertain", false)]
    [InlineData("by-role-assistant", false)]
    [InlineData("by-role-foreign", false)]
    [InlineData("by-role-edited", false)]
    [InlineData("type-exact", false)]
    [InlineData("type-alias", false)]
    [InlineData("type-introducer", false)]
    [InlineData("type-overflow", false)]
    [InlineData("type-other-owner", true)]
    [InlineData("type-unrelated", true)]
    [InlineData("type-retired", true)]
    [InlineData("type-replay", true)]
    [InlineData("broad-qualified", true)]
    [InlineData("broad-parentheses", true)]
    [InlineData("broad-same-clause", true)]
    [InlineData("by-role-intro-plain", true)]
    [InlineData("by-role-intro-comma", true)]
    [InlineData("by-role-intro-of", true)]
    [InlineData("by-role-intro-parentheses", true)]
    [InlineData("by-role-intro-owner-first", true)]
    [InlineData("by-role-intro-dash", true)]
    [InlineData("by-role-intro-front", true)]
    [InlineData("by-role-intro-inverted", false)]
    [InlineData("by-role-intro-denied", false)]
    [InlineData("by-role-intro-uncertain", false)]
    [InlineData("by-role-intro-switched", false)]
    [InlineData("by-role-intro-other", false)]
    [InlineData("by-role-intro-more", false)]
    [InlineData("by-role-intro-short-role", false)]
    [InlineData("by-role-intro-short-action", false)]
    [InlineData("by-role-intro-modifier", false)]
    [InlineData("by-role-intro-rebound", false)]
    [InlineData("by-role-intro-edited", false)]
    [InlineData("broad-legacy", true)]
    [InlineData("broad-missing-proof", true)]
    [InlineData("broad-other-action", true)]
    [InlineData("broad-other-role", true)]
    [InlineData("broad-other-source", true)]
    [InlineData("broad-reordered", true)]
    [InlineData("broad-changed", true)]
    [InlineData("broad-owner", true)]
    [InlineData("broad-type", true)]
    [InlineData("broad-namesake", true)]
    [InlineData("broad-binding", true)]
    [InlineData("broad-spoof", true)]
    [InlineData("broad-alias", true)]
    [InlineData("broad-folded", true)]
    [InlineData("broad-overflow", true)]
    [InlineData("broad-elsewhere", true)]
    [InlineData("broad-snapshot", true)]
    [InlineData("broad-surface", true)]
    [InlineData("broad-edited-target", true)]
    [InlineData("parentheses", true)]
    [InlineData("identical-vectors", false)]
    [InlineData("false-claim", false)]
    [InlineData("hypothetical", false)]
    [InlineData("other-introduction", false)]
    [InlineData("role-withdrawn", false)]
    [InlineData("role-proof-changed", false)]
    [InlineData("role-after-confirmation", true)]
    [InlineData("denied-source", false)]
    [InlineData("same-clause", true)]
    [InlineData("coordinated", true)]
    [InlineData("same-clause-withdrawn", false)]
    [InlineData("same-clause-rebound", false)]
    [InlineData("other-antecedent", false)]
    [InlineData("switched-actor", false)]
    [InlineData("wrong-role-source", false)]
    [InlineData("appositive", true)]
    [InlineData("preposed", true)]
    [InlineData("reminder", false)]
    [InlineData("other-pronoun", false)]
    [InlineData("different-name", false)]
    [InlineData("legacy", true)]
    [InlineData("reverse", true)]
    [InlineData("activity-first", true)]
    [InlineData("of-role", true)]
    [InlineData("line-break", true)]
    [InlineData("no-period", true)]
    [InlineData("expired-competitor", true)]
    [InlineData("future-competitor", true)]
    [InlineData("live-competitor", false)]
    [InlineData("off", false)]
    [InlineData("unqualified", false)]
    [InlineData("uncertain", false)]
    [InlineData("namesake", false)]
    [InlineData("different-actor", false)]
    [InlineData("other-attribute", false)]
    [InlineData("edited", false)]
    [InlineData("old-edited", false)]
    [InlineData("old-assistant", false)]
    [InlineData("old-after", false)]
    [InlineData("withdrawn", false)]
    [InlineData("replaced-source", false)]
    [InlineData("second-holder", false)]
    [InlineData("foreign-message", false)]
    [InlineData("assistant", false)]
    public async Task A_person_qualified_by_a_prior_fact_requires_current_independent_evidence(string mode, bool join)
    {
        string? history = null;
        bool introductionWithHistory = false;
        if (mode.Split('/') is [var priorTurn, var scenario])
        {
            introductionWithHistory = priorTurn is "intro" or "intro-both";
            history = priorTurn switch { "intro" => null, "intro-both" => "history-user", _ => priorTurn };
            mode = scenario;
        }
        bool byRole = mode.StartsWith("by-role-", StringComparison.Ordinal);
        bool fullNames = mode.StartsWith("by-role-full-name", StringComparison.Ordinal);
        bool broadCase = mode.StartsWith("broad-", StringComparison.Ordinal) || byRole;
        bool occupation = mode.StartsWith("by-role-job-", StringComparison.Ordinal);
        string relation = mode switch
        {
            "by-role-job-architect" => "architect",
            "by-role-job-therapist" => "therapist",
            _ when occupation || !broadCase => "coach",
            _ => "cousin"
        };
        var first = mode switch
        {
            "broad-same-clause" => "Bea Wells's cousin is Pat Dale, who carves masks.",
            "by-role-intro-comma" => "Pat Dale, Bea Wells's cousin, carves masks.",
            "by-role-intro-of" => "Pat Dale, the cousin of Bea Wells, carves masks.",
            "by-role-intro-parentheses" => "Pat Dale (Bea Wells’s cousin) carves masks.",
            "by-role-intro-owner-first" => "Bea Wells’s cousin (Pat Dale) carves masks.",
            "by-role-intro-dash" => "Pat Dale — the cousin of Bea Wells — carves masks.",
            "by-role-intro-front" => "As the cousin of Bea Wells, Pat Dale carves masks.",
            "by-role-intro-inverted" => "Bea Wells (Pat Dale’s cousin) carves masks.",
            "by-role-intro-denied" => "Pat Dale (not Bea Wells's cousin) carves masks.",
            "by-role-intro-uncertain" => "Pat Dale (possibly Bea Wells's cousin) carves masks.",
            "by-role-intro-switched" => "Pat Dale (Bea Wells’s cousin) says Lee Frost carves masks.",
            "by-role-intro-other" => "Pat Dale — the cousin of Gia Lake — carves masks.",
            "by-role-intro-more" => "Pat Dale (Bea Wells’s cousin) carves masks. That is untrue.",
            "by-role-intro-modifier" => "Pat Dale (Bea Wells’s cousin) allegedly carves masks.",
            "by-role-intro-short-role" or "by-role-intro-short-action" or "by-role-intro-edited" or
                "by-role-intro-rebound" => "Pat Dale (Bea Wells’s cousin) carves masks.",
            _ when broadCase => $"Bea Wells's {relation} is Pat Dale. Pat Dale carves masks.",
            "false-claim" => "Bea Wells's coach is Pat Dale. The following claim is false. Pat Dale carves masks.",
            "hypothetical" => "Suppose Bea Wells's coach is Pat Dale. Pat Dale carves masks.",
            "denied-source" => "Pat Dale is Not Bea Wells's coach. Pat Dale carves masks.",
            "other-introduction" => "Gia Lake's coach is Pat Dale. Pat Dale carves masks.",
            "activity-first" => "Pat Dale carves masks. Bea Wells's coach is Pat Dale.",
            "same-clause" or "same-clause-withdrawn" or "same-clause-rebound" => "Bea Wells’s coach is Pat Dale, who carves masks.",
            "coordinated" => "Pat Dale is Bea Wells's coach and carves masks.",
            "other-antecedent" => "Pat Dale is the coach of Bea Wells, who carves masks.",
            "switched-actor" => "Pat Dale is Bea Wells's coach and Gia Lake carves masks.",
            "wrong-role-source" => "Gia Lake's coach is Pat Dale, who carves masks.",
            "reverse" => "Pat Dale is Bea Wells's coach. Pat Dale carves masks.",
            "of-role" => "The coach of Bea Wells is Pat Dale. Pat Dale carves masks.",
            "line-break" => "Bea Wells's coach is Pat Dale.\nPat Dale carves masks.",
            "no-period" => "Bea Wells's coach is Pat Dale. Pat Dale carves masks",
            _ => "Bea Wells's coach is Pat Dale. Pat Dale carves masks."
        };
        if (history == "history-overlap")
            first = first.Replace("Bea Wells", "Cecilia Pat Dale", StringComparison.Ordinal);
        var later = mode switch
        {
            "by-role-proof-brackets" => "Bea Wells’s cousin (Pat Dale) repairs clocks.",
            "by-role-proof-as" => "As the cousin of Bea Wells, Pat Dale repairs clocks.",
            "by-role-proof-reverse" => "Bea Wells — Pat Dale’s cousin — repairs clocks.",
            "by-role-proof-other" => "Pat Dale — Lea Neal’s cousin — repairs clocks.",
            _ when mode.StartsWith("by-role-proof-", StringComparison.Ordinal) =>
                "Pat Dale — the cousin of Bea Wells — still repairs clocks.",
            "by-role-first" => "Bea Wells's cousin Pat Dale repairs clocks.",
            _ when fullNames => "Bea Wells's cousin Pat Dale repairs clocks.",
            "by-role-comma" => "Bea Wells’s cousin, Pat Dale, also repairs clocks.",
            "by-role-coordinated" => "Pat Dale is the cousin of Bea Wells and repairs clocks.",
            "by-role-reverse" => "Bea Wells, Pat Dale's cousin, repairs clocks.",
            "by-role-uncertain" => "Maybe Pat Dale, Bea Wells's cousin, repairs clocks.",
            "by-role-new" => "Bea Wells has a cousin called Pat Dale who repairs clocks.",
            "by-role-other" => "Pat Dale, Gia Lake's cousin, repairs clocks.",
            "by-role-job-namesake" => "Another Pat Dale, Bea Wells's coach, repairs clocks.",
            "by-role-job-swapped" => "Bea Wells, Pat Dale's coach, repairs clocks.",
            "by-role-job-other" => "Pat Dale, Bea Wells's architect, repairs clocks.",
            _ when byRole => $"Pat Dale, Bea Wells's {relation}, repairs clocks.",
            "parentheses" or "broad-parentheses" => "Pat Dale (the one who carves masks) repairs clocks.",
            "appositive" => "Pat Dale, the one who carves masks, repairs clocks.",
            "preposed" => "The one who carves masks, Pat Dale, repairs clocks.",
            "reminder" => "Remember Pat Dale, who carves masks? He repairs clocks.",
            "other-pronoun" => "Remember Pat Dale, who carves masks? His friend repairs clocks.",
            "different-name" => "The other Pat Dale who carves masks repairs clocks.",
            "unqualified" => "Pat Dale repairs clocks.",
            "uncertain" => "Maybe Pat Dale, who carves masks, repairs clocks.",
            "namesake" => "A different Pat Dale, who carves masks, repairs clocks.",
            "different-actor" => "Bea Wells, who carves masks, says Pat Dale repairs clocks.",
            "other-attribute" => "Pat Dale, who carves signs, repairs clocks.",
            _ => "Pat Dale, who carves masks, also repairs clocks."
        };
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT2M'), b.timestamp=datetime()-duration('PT1M')
            """));
        var client = Substitute.For<AI.IChatClient>();
        object[] ops = [
            new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" },
            new { op = "add", kind = "fact", text = "Pat Dale | repairs | clocks", quote = later }];
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith("Pat Dale", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client,
            fullNameMentions: fullNames,
            vectors: mode == "identical-vectors" ? null : vectors,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
                o.ConfirmPeopleByPriorFact = mode is not ("off" or "by-role-disabled" or "by-role-full-name-off" or "by-role-job-disabled")));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        // Even a writer that mistakes a denial for part of a name must
        // not turn a denied relationship into confirmation evidence.
        var source = mode == "denied-source" ? "Not Bea Wells" : history == "history-overlap" ? "Cecilia Pat Dale" : "Bea Wells";
        if (introductionWithHistory)
        {
            var origin = new Message { MessageId = "turn-1", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = first, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-2) };
            var earliest = origin with { MessageId = "source", Content = "The Acme go live is on December 12, 2026",
                TimestampUtc = origin.TimestampUtc.AddMinutes(-1) };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.role='user', m.timestamp=datetime()-duration('PT3M')"));
            object[] earlierOps = [
                new { op = "add", kind = "entity", text = $"{source} (PERSON)", quote = source },
                new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" },
                new { op = "add", kind = "fact", text = $"{source} | {relation} | Pat Dale", quote = first },
                new { op = "add", kind = "fact", text = "Pat Dale | carves | masks", quote = first }];
            static AI.ChatResponse Reply(object[] ops) =>
                new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(Reply(earlierOps), Reply(ops));
            var initial = await services.GetRequiredService<IExtractionStage>().ExtractWithContextAsync(
                new() { Targets = [origin], Context = [earliest] }, ExtractionTypes.All, Scope);
            initial.SourceMessageIds.Should().Equal("turn-1");
            initial.IdentityPlans.Should().HaveCount(2);
            foreach (var plan in initial.IdentityPlans)
            {
                plan.Decision.Context.Sources.Select(f => f.SourceId).Should().Equal("turn-1", "source");
                plan.Decision.Status.Should().Be(IdentityDecisionKind.New);
            }
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(initial, Scope.OwnerId);
        }
        else await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = source, Type = "PERSON" }, new() { Name = "Pat Dale", Type = "PERSON" }],
            Facts = [new() { Subject = source, Predicate = relation, Object = "Pat Dale",
                SourceQuoteStart = 0, SourceQuoteEnd = first.Length },
                new() { Subject = "Pat Dale", Predicate = "carves", Object = "masks",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var store = services.GetRequiredService<IFactRepository>();
        var id = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains("Pat Dale")).EntityId;
        var anchor = (await store.FindByTripleAsync("Pat Dale", "carves", "masks", Scope))!;
        bool varyingIntro = mode.StartsWith("by-role-intro-", StringComparison.Ordinal);
        if (varyingIntro)
            await CheckIntroductionAsync(mode, first, store, anchor);
        if (introductionWithHistory)
        {
            anchor.SourceMessageIds.Should().Equal("turn-1");
            var firstRole = (await store.FindByTripleAsync(source, relation, "Pat Dale", Scope))!;
            firstRole.SourceMessageIds.Should().Equal("turn-1");
        }
        var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = later, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var stage = services.GetRequiredService<IExtractionStage>();
        var past = turn with { MessageId = "turn-1", Content = first, TimestampUtc = turn.TimestampUtc.AddMinutes(-1) };
        if (history == "history-altered") past = past with { Content = first.Replace("masks", "signs", StringComparison.Ordinal) };
        if (history == "history-rival")
        {
            // A second candidate whose only evidence is a different earlier
            // conversation cannot stand in for the actual role source.
            past = past with { MessageId = "rival-turn", Content = "Nia Reed plays piano." };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'rival-turn', role:'user', content:'Nia Reed plays piano.',
                    conversation_id:'conversation', session_id:'scenario', timestamp:datetime()-duration('PT3M')})
                """));
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Nia Reed", Type = "PERSON" }]
            }, messageId: past.MessageId, content: past.Content);
        }
        if (history is "history-unrelated" or "history-assistant")
        {
            past = past with { MessageId = "source", Role = history == "history-assistant" ? "assistant" : "user",
                Content = "The Acme go live is on December 12, 2026" };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.role=$role, m.timestamp=datetime()-duration('PT2M')",
                new { role = past.Role }));
        }
        var extraction = history is null ? await stage.ExtractAsync([turn], ExtractionTypes.All, Scope) :
            await stage.ExtractWithContextAsync(new() { Targets = [turn], Context = [past] }, ExtractionTypes.All, Scope);
        extraction.IdentityPlans.Should().HaveCount(fullNames ? 2 : 1);
        var actorPlan = extraction.IdentityPlans.Single(p => p.Decision.Observation.Name == "Pat Dale");
        var proposed = actorPlan.Decision;
        if (history is not null)
        {
            proposed.Context.SourceMessageIds.Should().Equal("turn-2");
            proposed.Context.Sources.Select(f => f.SourceId).Should().Equal("turn-2", past.MessageId);
            if (join && history == "history-user" || history == "history-overlap")
            {
                var otherCandidate = actorPlan.ExpectedCandidates.Single(c => c.Entity.Name == source);
                otherCandidate.Signals.ContextRooted.Should().BeTrue();
                proposed.PendingEntityIds.Should().BeEquivalentTo([id, otherCandidate.Entity.EntityId]);
            }
            if (history == "history-rival")
            {
                var rival = actorPlan.ExpectedCandidates.Single(c => c.Entity.Name == "Nia Reed");
                rival.Signals.ContextRooted.Should().BeTrue();
                proposed.PendingEntityIds.Should().BeEquivalentTo([id, rival.Entity.EntityId]);
            }
        }
        if (fullNames)
        {
            var other = extraction.IdentityPlans.Single(p => p.Decision.Observation.Name == source);
            other.Decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
            other.Decision.Diagnostics.Should().Contain("writer_reference_full_name");
        }
        proposed.Status.Should().Be(IdentityDecisionKind.Pending);
        proposed.PendingEntityIds.Should().Contain(id);
        async Task CompetingType()
        {
            string[] aliases = mode switch
            {
                "type-alias" or "type-replay" => ["PÁT   DALE"],
                "type-introducer" => ["Béa Wells"],
                "type-overflow" => Enumerable.Range(0, 65).Select(n => $"Branch {n}").ToArray(),
                _ => []
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (n:Entity {id:'store', owner_id:$owner, type:'ORGANIZATION', name:$name, aliases:$aliases})
                FOREACH (x IN CASE WHEN $retired THEN [1] ELSE [] END | SET n.invalidated_at=datetime())
                """, new
            {
                owner = mode == "type-other-owner" ? "another" : Scope.OwnerId,
                name = mode is "type-exact" or "type-other-owner" or "type-retired" ? "Pat Dale" : "Repair shop",
                aliases, retired = mode == "type-retired"
            }));
        }
        bool typeCheck = mode.StartsWith("type-", StringComparison.Ordinal);
        if (typeCheck && mode != "type-replay") await CompetingType();
        if (mode is "by-role-organization" or "by-role-job-organization" or "by-role-ambiguous-holder" or "by-role-ambiguous-source")
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "conflict", Name = "Joy Bean",
                Type = mode is "by-role-organization" or "by-role-job-organization" ? "ORGANIZATION" : "PERSON",
                Aliases = [mode is "by-role-ambiguous-holder" or "by-role-job-organization" ? "Pat Dale" : "Béa Wells"],
                OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
        if (mode is "by-role-withdrawn" or "by-role-competing" or "by-role-folded" or "by-role-full-name-withdrawn" or "by-role-job-withdrawn")
        {
            var roleFact = (await store.FindByTripleAsync("Bea Wells", relation, "Pat Dale", Scope))!;
            if (mode is "by-role-withdrawn" or "by-role-full-name-withdrawn" or "by-role-job-withdrawn")
                (await store.InvalidateAsync(roleFact.FactId, Scope)).Should().BeTrue();
            else await store.UpsertAsync(roleFact with
            {
                FactId = "other", Object = "Jude Wade", Subject = mode == "by-role-folded" ? "Béa Wells" : roleFact.Subject
            });
        }
        if (mode == "by-role-proof-ambiguous")
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "conflicting-name", Name = "Joy Bean", Type = "PERSON", Aliases = ["Pát Dale"],
                OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
        if (mode == "by-role-proof-withdrawn")
        {
            var linked = (await store.FindByTripleAsync(source, relation, "Pat Dale", Scope))!;
            (await store.InvalidateAsync(linked.FactId, Scope)).Should().BeTrue();
        }
        if (mode is "withdrawn" or "by-role-proof-stale") (await store.InvalidateAsync(anchor.FactId, Scope)).Should().BeTrue();
        if (mode is "role-withdrawn" or "role-proof-changed" or "same-clause-withdrawn" or "same-clause-rebound")
        {
            var role = (await store.FindByTripleAsync("Bea Wells", "coach", "Pat Dale", Scope))!;
            if (mode is "role-withdrawn" or "same-clause-withdrawn") (await store.InvalidateAsync(role.FactId, Scope)).Should().BeTrue();
            else await store.UpsertAsync(role with { SourceMessageIds = ["another"] });
        }
        if (mode.EndsWith("-competitor", StringComparison.Ordinal))
            await store.UpsertAsync(anchor with
            {
                FactId = "competitor", Object = "signs",
                ValidUntil = mode == "expired-competitor" ? DateTimeOffset.UtcNow.AddMinutes(-1) : null,
                ValidFrom = mode == "future-competitor" ? DateTimeOffset.UtcNow.AddMinutes(2) : null
            });
        if (mode == "replaced-source") await store.UpsertAsync(anchor with { SourceMessageIds = ["other"] });
        if (mode == "second-holder")
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "second-holder", Name = "PATRICIA DALE", Type = "PERSON", Aliases = ["Pat Dale"],
                OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
        if (mode is "edited" or "old-edited" or "old-after" or "assistant" or "old-assistant" or "foreign-message"
            or "by-role-assistant" or "by-role-foreign" or "by-role-edited")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
                SET a.content=CASE WHEN $mode='old-edited' THEN 'Removed' ELSE a.content END,
                    b.content=CASE WHEN $mode='edited' THEN 'Removed' ELSE b.content END,
                    a.timestamp=CASE WHEN $mode='old-after' THEN datetime() ELSE a.timestamp END,
                    b.role=CASE WHEN $mode='assistant' THEN 'assistant' ELSE b.role END,
                    a.role=CASE WHEN $mode='old-assistant' THEN 'assistant' ELSE a.role END
                FOREACH (n IN CASE WHEN $mode='foreign-message' THEN [1] ELSE [] END |
                    CREATE (:Conversation {id:'elsewhere', user_id:'elsewhere'})-[:HAS_MESSAGE]->(a))
                """, new { mode = mode switch
                {
                    "by-role-assistant" => "assistant", "by-role-foreign" => "foreign-message",
                    "by-role-edited" => "old-edited", _ => mode
                } }));
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(extraction, Scope.OwnerId);

        var stored = (await StoredDecisions()).Single(d => d.DecisionId == proposed.DecisionId);
        stored.Observation.EntityId.Should().NotBe(id);
        bool separateReturn = mode is "by-role-other" or "by-role-proof-other" or "by-role-uncertain";
        if (varyingIntro || separateReturn)
            await CheckReturnedActivityAsync(host, store, id, stored.ConfirmedEntityId == id, join, separateReturn);
        stored.ConfirmedEntityId.Should().Be(join ? id : null);
        stored.Status.Should().Be(join ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        var current = (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!;
        if (history is not null)
        {
            current.SourceMessageIds.Should().Equal("turn-2");
            stored.Observation.SourceMessageIds.Should().Equal("turn-2");
            stored.Context.SourceMessageIds.Should().Equal("turn-2");
            if (join) stored.Context.Sources.Select(f => f.SourceId).Should().Equal("turn-2", "turn-1");
        }
        (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Any(f => f.FactId == current.FactId).Should().Be(join);
        if (!join && !typeCheck) return;
        if (join)
        {
            stored.ContextualEvidence!.Citations.Select(q => q.SourceId).Should().BeEquivalentTo(["turn-1", "turn-2"]);
            var quote = stored.ContextualEvidence.Citations.Single(q => q.SourceId == "turn-1").Quote;
            quote.Should().Be(byRole || mode is "same-clause" or "broad-same-clause" or "coordinated" ? first : "Pat Dale carves masks");
            first.Contains(quote, StringComparison.Ordinal).Should().BeTrue();
        }
        await using var read = host.CreateAsyncScope();
        string question = $"What does Bea Wells's {relation} repair?";
        var recalled = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
        {
            UserId = Scope.OwnerId, SessionId = "another", Question = question, Query = question, QueryEmbedding = [],
            Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                MaxRelatedPersonFacts = 1, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 4,
                MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
        });
        if (!join)
        {
            recalled.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == current.FactId);
            return;
        }
        recalled.Context.RelevantFacts.Items.Select(f => f.Object).Should().Equal("Pat Dale", "clocks");
        async Task<string[]> Broad(bool enabled = true, int room = 2)
        {
            string broad = $"What does Bea Wells's {relation} do?";
            var answer = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "another", Question = broad, Query = broad, QueryEmbedding = [],
                Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                    IncludeRelatedActivities = enabled, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = room, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 3,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            });
            return answer.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }
        if (mode == "broad-elsewhere") await ChangePriorEvidence(mode, stored);
        bool positive = byRole || mode is "broad-qualified" or "broad-same-clause" or "broad-parentheses" or "broad-elsewhere";
        if (positive)
        {
            (await Broad(false)).Should().BeEmpty();
            (await Broad(room: 1)).Should().BeEmpty();
            (await Broad()).Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
        }
        if (mode == "qualified") (await Broad()).Should().BeEmpty();
        if (introductionWithHistory && join)
        {
            // A change to earlier chat must not veto an unchanged target.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (m:Message {id:'source'}) SET m.content='Updated unrelated note.'"));
            var originalRole = (await store.FindByTripleAsync(source, relation, "Pat Dale", Scope))!;
            var settled = await ((IRelatedPersonRepository)store).ReadSettledPersonHitsAsync(
                [originalRole.FactId], [anchor.FactId, current.FactId], Scope.OwnerId!, DateTimeOffset.UtcNow);
            settled.Select(f => f.FactId).Should().BeEquivalentTo([originalRole.FactId, anchor.FactId, current.FactId]);
        }
        if (mode == "by-role-priority-role")
        {
            var link = (await store.FindByTripleAsync("Bea Wells", relation, "Pat Dale", Scope))!;
            await store.UpsertAsync(link with { Embedding = [0, 1, 0, 0] });
            await store.UpsertAsync(anchor with { Embedding = [0.06f, 1, 0, 0] });
            await store.UpsertAsync(current with { Embedding = [0.12f, 1, 0, 0] });
            async Task<string[]> Ask(int limit, bool priority, bool verify = true, int related = 1,
                string ask = "What does Bea Wells's cousin repair?")
            {
                var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId, SessionId = "later", Question = ask, Query = ask, QueryEmbedding = [0, 1, 0, 0],
                    Options = new RecallOptions
                    {
                        Scope = Scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = verify,
                        PrioritizeVerifiedPersonAction = priority, MaxPersonDetailFacts = 8, IncludeDiagnostics = true,
                        ValidTime = ValidTimeMode.Current, MinSimilarityScore = 0.99, MaxRelatedPersonFacts = related,
                        MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxFacts = limit, MaxEntities = 0,
                        MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false
                    }
                });
                var section = result.Context.RelevantFacts;
                var items = section.Items.Select(f => f.Object).ToArray();
                section.Diagnostics!.Returned.Should().Be(items.Length);
                if (items is ["Pat Dale", "clocks"])
                {
                    var rendered = AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result);
                    rendered.Should().Contain("clocks").And.Contain("cousin").And.NotContain("masks");
                    section.RankedItems.First().ItemId.Should().Be(link.FactId);
                    if (limit == 2) section.RankedItems.Should().ContainSingle();
                    else
                    {
                        var ranked = section.RankedItems.Single(hit => hit.ItemId == current.FactId);
                        ranked.RetrievalRank.Should().Be(3);
                        ranked.ContextRank.Should().Be(2);
                    }
                }
                return items;
            }
            // Verification alone should keep all three supported search hits
            // in rank order, including on an embedded question.
            (await Ask(4, false, ask: "Could you remind me what Bea Wells's cousin repairs?"))
                .Should().Equal("Pat Dale", "masks", "clocks");
            const string indirect = "I forgot what Bea Wells's cousin repairs for fun.";
            const string politeRequest = "Could you remind me what Bea Wells's cousin repairs?";
            (await Ask(2, true, ask: politeRequest)).Should().Equal("Pat Dale", "clocks");
            (await Ask(4, true, ask: politeRequest)).Should().Equal("Pat Dale", "clocks");
            (await Ask(2, true, verify: false, ask: politeRequest)).Should().Equal("Pat Dale", "masks");
            (await Ask(4, true, ask: indirect)).Should().Equal("Pat Dale", "masks", "clocks");
            (await Ask(2, true, ask: indirect)).Should().Equal("Pat Dale", "masks");
            (await Ask(4, false)).Should().Equal("Pat Dale", "masks", "clocks");
            (await Ask(2, false)).Should().Equal("Pat Dale", "masks");
            (await Ask(4, true, verify: false)).Should().Equal("Pat Dale", "masks", "clocks");
            (await Ask(2, true, related: 0)).Should().Equal("Pat Dale", "masks");
            (await Ask(1, true)).Should().Equal("Pat Dale");
            (await Ask(4, true)).Should().Equal("Pat Dale", "clocks");
            (await Ask(2, true)).Should().Equal("Pat Dale", "clocks");
            (await Ask(2, true, ask: "What does the cousin of Bea Wells repair?")).Should().Equal("Pat Dale", "clocks");
            foreach (var verb in new[] { "repairs", "no longer repairs" })
            {
                var rival = await store.UpsertAsync(new()
                {
                    FactId = Guid.NewGuid().ToString(), OwnerId = Scope.OwnerId, Subject = "Pat Dale",
                    Predicate = verb, Object = "bikes", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
                });
                (await Ask(4, true)).Should().Equal("Pat Dale", "masks");
                (await Ask(4, false)).Should().Equal("Pat Dale", "masks");
                (await Ask(4, true, ask: indirect)).Should().Equal("Pat Dale", "masks");
                (await Ask(4, false, ask: indirect)).Should().Equal("Pat Dale", "masks");
                (await Ask(2, true)).Should().Equal("Pat Dale", "masks");
                (await store.InvalidateAsync(rival.FactId, Scope)).Should().BeTrue();
            }
            (await Ask(4, true)).Should().Equal("Pat Dale", "clocks");
            await ChangePriorEvidence("broad-binding", stored);
            (await Ask(4, false)).Should().Equal("Pat Dale", "masks");
            (await Ask(4, true)).Should().Equal("Pat Dale", "masks");
            const string openRequest = "Any news about Bea Wells's cousin?";
            (await Ask(2, false, ask: openRequest)).Should().Equal("Pat Dale", "masks");
            await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
            {
                EntityId = "later-holder", Name = "Pát Dale", Type = "PERSON",
                OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
            (await Ask(2, false, ask: openRequest)).Should().Equal("Pat Dale");
            (await Ask(2, true, verify: false, ask: openRequest)).Should().Equal("Pat Dale", "masks");
            foreach (string wording in new[] { "Any news about Béa Wells's cousin?",
                         "Any news about Bea   Wells’s cousin?", "Any news about the cousin of Bea\tWells?" })
            {
                (await Ask(2, false, verify: false, ask: wording)).Should().Equal("Pat Dale", "masks");
                (await Ask(2, false, ask: wording)).Should().Equal("Pat Dale");
                (await Ask(2, true, ask: wording)).Should().Equal("Pat Dale");
            }
            return;
        }
        if (mode == "by-role-priority")
        {
            await store.UpsertAsync(anchor with { Embedding = [0, 1, 0, 0] });
            await store.UpsertAsync(current with { Embedding = [0.1f, 1, 0, 0] });
            int cost = AgentMemory.Core.Services.Budgeting.ContextBudgetEstimator.EstimateItemChars(current);
            await using var limited = Host(conversationalPolicies: true, contextBudget: new() { MaxCharacters = cost - 1 });
            await using var limitedRead = limited.CreateAsyncScope();
            async Task<string[]> Ask(int limit, bool priority, bool verify = true, int page = 8,
                string ask = "What does Pat Dale repair?", bool shortBudget = false, bool currentOnly = true,
                CancellationToken token = default)
            {
                var service = (shortBudget ? limitedRead.ServiceProvider : read.ServiceProvider).GetRequiredService<IMemoryService>();
                var result = await service.RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId, SessionId = "later", Question = ask, Query = ask, QueryEmbedding = [0, 1, 0, 0],
                    Options = new RecallOptions
                    {
                        Scope = Scope, PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = verify,
                        PrioritizeVerifiedPersonAction = priority, MaxPersonDetailFacts = page, IncludeDiagnostics = true,
                        ValidTime = currentOnly ? ValidTimeMode.Current : ValidTimeMode.Ignore,
                        MinSimilarityScore = 0.99, MaxRelatedPersonFacts = 1,
                        MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxFacts = limit, MaxEntities = 0,
                        MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false
                    }
                }, token);
                var section = result.Context.RelevantFacts;
                var items = section.Items.Select(f => f.Object).ToArray();
                section.Diagnostics!.Returned.Should().Be(items.Length);
                if (shortBudget && limit > 1) result.Context.Truncated.Should().BeTrue();
                if (items.Contains("tea"))
                {
                    var other = section.RankedItems.Single(r => r.ItemId == "unrelated");
                    other.ContextRank.Should().Be(1);
                    other.RetrievalRank.Should().Be(2);
                }
                if (items is ["clocks"])
                {
                    var rendered = AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result);
                    rendered.Should().Contain("clocks").And.NotContain("masks").And.NotContain("No stored item");
                    if (limit == 1) section.RankedItems.Should().BeEmpty();
                    else section.RankedItems.Single().ItemId.Should().Be(current.FactId);
                }
                return items;
            }
            (await Ask(1, false)).Should().Equal("masks");
            (await Ask(4, false)).Should().Equal("masks", "clocks");
            (await Ask(1, true, verify: false)).Should().Equal("masks");
            (await Ask(1, true, page: 3)).Should().Equal("masks");
            (await Ask(1, true, currentOnly: false)).Should().Equal("masks");
            (await Ask(1, true, shortBudget: true)).Should().Equal("masks");
            var trimmed = await Ask(4, false, shortBudget: true);
            trimmed.Should().NotContain("clocks");
            (await Ask(4, true, shortBudget: true)).Should().Equal(trimmed);
            (await Ask(1, true, ask: "What does Pat Dale do?")).Should().Equal("masks");
            (await Ask(1, true)).Should().Equal("clocks");
            (await Ask(4, true)).Should().Equal("clocks");
            await store.UpsertAsync(new()
            {
                FactId = "unrelated", OwnerId = Scope.OwnerId, Subject = "Jay Scott", Predicate = "drinks",
                Object = "tea", Embedding = [0.05f, 1, 0, 0], CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
            });
            (await Ask(2, true)).Should().Equal("tea", "clocks");
            (await store.InvalidateAsync("unrelated", Scope)).Should().BeTrue();
            Func<Task> cancelled = () => Ask(1, true, token: new CancellationToken(true));
            await cancelled.Should().ThrowAsync<OperationCanceledException>();
            foreach (var verb in new[] { "repairs", "no longer repairs" })
            {
                var rival = await store.UpsertAsync(new()
                {
                    FactId = Guid.NewGuid().ToString(), OwnerId = Scope.OwnerId, Subject = "Pat Dale",
                    Predicate = verb, Object = "bikes", CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
                });
                (await Ask(1, true)).Should().Equal("masks");
                (await store.InvalidateAsync(rival.FactId, Scope)).Should().BeTrue();
            }
            (await Ask(1, true)).Should().Equal("clocks");
            await ChangePriorEvidence("broad-changed", stored);
            (await Ask(1, true)).Should().Equal("masks");
            return;
        }
        if (broadCase && !positive && mode != "broad-legacy")
        {
            await ChangePriorEvidence(mode, stored);
            (await Broad()).Should().BeEmpty();
            return;
        }
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        if (byRole)
        {
            var replayed = await decisions.SaveAsync(actorPlan, Scope.OwnerId);
            replayed.ConfirmedEntityId.Should().Be(id);
            if (varyingIntro)
                await CheckCorrectedIntroductionAsync(services, store, read.ServiceProvider.GetRequiredService<IMemoryService>(),
                    anchor, current, question, first, later);
            if (mode is "by-role-binding-replay" or "by-role-job-architect")
            {
                Task<IdentityDecision> Bind(Fact fact, IdentityFactRole slot) =>
                    decisions.SaveAsync(actorPlan with { Bindings = [new() { FactId = fact.FactId, Role = slot }] }, Scope.OwnerId);
                (await Bind(current, IdentityFactRole.Subject)).ConfirmedEntityId.Should().Be(id);
                var sibling = await store.UpsertAsync(current with
                {
                    FactId = "sibling", Predicate = "makes", Object = "bricks"
                });
                var reverse = await store.UpsertAsync(current with
                {
                    FactId = "reverse", Subject = "Avery Hall", Predicate = "knows", Object = "Pat Dale"
                });
                Func<Task> extra = () => Bind(sibling, IdentityFactRole.Subject);
                Func<Task> otherSlot = () => Bind(reverse, IdentityFactRole.Object);
                await extra.Should().ThrowAsync<InvalidOperationException>().WithMessage("*binding*");
                await otherSlot.Should().ThrowAsync<InvalidOperationException>().WithMessage("*binding*");
                (await Bind(current, IdentityFactRole.Subject)).ConfirmedEntityId.Should().Be(id);
                return;
            }
            if (mode is "by-role-missing-proof" or "by-role-later-ambiguity")
            {
                if (mode == "by-role-missing-proof") await ChangePriorEvidence("broad-missing-proof", stored);
                else await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
                {
                    EntityId = "later-conflict", Name = "Joy Bean", Type = "PERSON", Aliases = ["Béa Wells"],
                    OwnerId = Scope.OwnerId, CreatedAtUtc = DateTimeOffset.UtcNow, Confidence = 1
                });
                (await Broad()).Should().BeEmpty();
                Func<Task> reuse = () => decisions.SaveAsync(extraction.IdentityPlans.Single(), Scope.OwnerId);
                await reuse.Should().ThrowAsync<InvalidOperationException>().WithMessage("*re-evaluation*");
                return;
            }
        }
        if (mode == "type-replay")
        {
            await CompetingType();
            Func<Task> retry = () => decisions.SaveAsync(extraction.IdentityPlans.Single(), Scope.OwnerId);
            await retry.Should().ThrowAsync<InvalidOperationException>().WithMessage("*re-evaluation*");
            (await decisions.GetHistoryAsync(stored.DecisionId, Scope.OwnerId)).Should().ContainSingle()
                .Which.ConfirmedEntityId.Should().Be(id);
            return;
        }
        if (mode is "legacy" or "broad-legacy")
        {
            var receipt = System.Text.Json.Nodes.JsonNode.Parse(stored.EvidenceJson)!.AsObject();
            receipt["priorAction"]!.AsObject().Remove("Introduction").Should().BeTrue();
            var legacy = stored with { EvidenceJson = receipt.ToJsonString() };
            string payload = AgentMemory.Core.Resolution.IdentityDecisionPayload.Encode(legacy);
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (d:IdentityDecision {id:$id})-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
                WHERE d.identity_revision = revision.identity_revision
                SET d.identity_record_json = $payload, revision.identity_record_json = $payload
                """, new { id = stored.DecisionId, payload }));
            var intact = await decisions.SaveAsync(extraction.IdentityPlans.Single(), Scope.OwnerId);
            intact.ConfirmedEntityId.Should().Be(id);
            (await Broad()).Should().BeEmpty();
        }
        var withdrawn = byRole || mode is "role-after-confirmation" or "legacy" or "broad-legacy" or "same-clause" or "broad-same-clause"
            ? (await store.FindByTripleAsync("Bea Wells", relation, "Pat Dale", Scope))!
            : anchor;
        (await store.InvalidateAsync(withdrawn.FactId, Scope)).Should().BeTrue();
        if (positive) (await Broad()).Should().BeEmpty();
        Func<Task> replay = () => decisions.SaveAsync(actorPlan, Scope.OwnerId);
        await replay.Should().ThrowAsync<InvalidOperationException>().WithMessage("*re-evaluation*");
    }

    [Theory]
    [InlineData("cousin", "first")]
    [InlineData("cousin", "second")]
    [InlineData("coach", "first")]
    [InlineData("coach", "second")]
    [InlineData("cousin", "first-read")]
    [InlineData("coach", "second-read")]
    [InlineData("cousin", "change-profile")]
    [InlineData("coach", "other-type")]
    [InlineData("cousin", "ranked-direct")]
    [InlineData("coach", "ranked-role")]
    [InlineData("cousin", "activity-reference")]
    [InlineData("coach", "activity-reference")]
    [InlineData("cousin", "chat-pending")]
    [InlineData("cousin", "chat-gated")]
    [InlineData("cousin", "chat-recent")]
    [InlineData("cousin", "chat-relevant")]
    [InlineData("cousin", "chat-short")]
    [InlineData("cousin", "chat-verified")]
    [InlineData("cousin", "chat-edited")]
    [InlineData("cousin", "chat-visible")]
    [InlineData("cousin", "chat-visible-edited")]
    public async Task Several_returning_activities_need_their_own_current_receipts(string relation, string damage)
    {
        bool chat = damage.StartsWith("chat-", StringComparison.Ordinal);
        bool pending = chat && damage != "chat-verified";
        string intro = $"Bea Wells's {relation} is Pat Dale. Pat Dale carves masks.";
        string first = pending ? "A different Pat Dale repairs clocks." : $"Pat Dale, Bea Wells's {relation}, repairs clocks.";
        string second = damage == "activity-reference" ? "Pat Dale, who carves masks, bakes pies." :
            damage is "chat-visible" or "chat-visible-edited" ? "For clarity, another Pat Dale repairs boats." :
            pending ? "Another Pat Dale repairs boats." :
            chat ? $"Pat Dale, Bea Wells's {relation}, repairs boats." :
            $"Pat Dale, Bea Wells's {relation}, bakes pies.";
        await StoreTwoTurns(intro, first);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT3M'), b.timestamp=datetime()-duration('PT2M')
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', conversation_id:'conversation', session_id:'scenario',
                content:$second, role:'user', timestamp:datetime()-duration('PT1M')})
            """, new { second }));
        var client = Substitute.For<AI.IChatClient>();
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith("Pat Dale", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        var intercepted = new BeforeRelatedRead(fixture.TransactionRunner, () => Task.CompletedTask);
        await using var host = Host(conversationalPolicies: true, writerClient: client, vectors: vectors,
            configure: services =>
            {
                services.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true);
                services.AddSingleton<INeo4jTransactionRunner>(intercepted);
                if (damage == "chat-gated")
                {
                    services.AddSingleton<IMemoryGate>(new AnswerGate("all"));
                    services.AddAgentMemoryGate(o => o.WideLimit = 4);
                }
            });
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Bea Wells", Type = "PERSON" }, new() { Name = "Pat Dale", Type = "PERSON" }],
            Facts = [new() { Subject = "Bea Wells", Predicate = relation, Object = "Pat Dale",
                    SourceQuoteStart = 0, SourceQuoteEnd = intro.Length },
                new() { Subject = "Pat Dale", Predicate = "carves", Object = "masks",
                    SourceQuoteStart = 0, SourceQuoteEnd = intro.Length }]
        }, messageId: "turn-1", content: intro);
        var store = services.GetRequiredService<IFactRepository>();
        var actor = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains("Pat Dale")).EntityId;

        async Task<IdentityDecision> AddAsync(int turn, string text, string action)
        {
            object[] ops = [
                new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" },
                new { op = "add", kind = "fact", text = $"Pat Dale | {action}", quote = text }];
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
            var message = new Message { MessageId = $"turn-{turn}", ConversationId = "conversation", SessionId = "scenario",
                Role = "user", Content = text, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(turn - 4) };
            var stage = await services.GetRequiredService<IExtractionStage>().ExtractAsync([message], ExtractionTypes.All, Scope);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(stage, Scope.OwnerId);
            var id = stage.IdentityPlans.Single().Decision.DecisionId;
            var decision = (await StoredDecisions()).Single(d => d.DecisionId == id);
            if (pending)
            {
                decision.Status.Should().Be(IdentityDecisionKind.Pending);
                return decision;
            }
            decision.ConfirmedEntityId.Should().Be(actor);
            decision.Diagnostics.Should().Contain("person_qualified_by_fact");
            return decision;
        }

        async Task<string[]> BroadAsync(int limit = 3, bool enabled = true)
        {
            await using var read = host.CreateAsyncScope();
            string question = $"What does Bea Wells's {relation} do?";
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "another", Question = question, Query = question, QueryEmbedding = [],
                Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                    IncludeRelatedActivities = enabled, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = limit, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 4,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            });
            return result.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }

        var early = await AddAsync(2, first, "repairs | clocks");
        if (chat)
        {
            await AddAsync(3, second, "repairs | boats");
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message)
                SET c.session_id='scenario', m.embedding=[0.0,1.0,0.0,0.0],
                    m.role=coalesce(m.role,'user'), m.content=coalesce(m.content,'Earlier conversation.'),
                    m.timestamp=coalesce(m.timestamp,datetime()-duration('PT4M')),
                    m.session_id='scenario', m.conversation_id=c.id
                """));
            if (damage is "chat-edited" or "chat-visible-edited")
            {
                second = second.Replace("boats", "drums", StringComparison.Ordinal);
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'turn-3'}) SET m.content=$second
                    """, new { second }));
            }
            await CheckChat(false);
            await CheckChat(true);
            await CheckChat(true, diagnostics: false);
            await CheckChat(false);
            return;
        }
        (await BroadAsync()).Should().BeEquivalentTo("Pat Dale", "masks", "clocks");
        async Task CheckChat(bool omit, bool diagnostics = true)
        {
            await using var read = host.CreateAsyncScope();
            string question = $"What does Bea Wells's {relation} repair?";
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "scenario", Query = question, Question = question,
                QueryEmbedding = [0, 1, 0, 0],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = true, OmitUnverifiedActivityPair = omit,
                    IncludeDiagnostics = diagnostics,
                    ValidTime = ValidTimeMode.Current, MaxFacts = 4, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = damage == "chat-recent" ? 0 : 4,
                    MaxRecentMessages = damage switch { "chat-relevant" => 0, "chat-short" => 1, _ => 4 },
                    MinSimilarityScore = 0,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false
                }
            });
            bool excerpt = omit && damage is "chat-pending" or "chat-recent" or "chat-relevant" or "chat-short" or "chat-gated";
            if (damage == "chat-gated") result.Context.Metadata.Should().ContainKey(MemoryGateTrace.MetadataKey);
            var report = result.Context.RelevantFacts.Diagnostics;
            if (!diagnostics) report.Should().BeNull();
            else
            {
                report!.UnverifiedActivityPairOmitted.Should().Be(excerpt);
                var json = JsonSerializer.SerializeToElement(report);
                json.TryGetProperty("UnverifiedActivityPairOmitted", out var omitted).Should().Be(excerpt);
                if (excerpt) omitted.GetBoolean().Should().BeTrue();
                bool warn = omit && damage == "chat-visible";
                json.TryGetProperty("UnverifiedActivityPairVisible", out var retained).Should().Be(warn);
                if (warn) retained.GetBoolean().Should().BeTrue();
            }
            if (damage == "chat-recent") result.Context.RelevantMessages.Items.Should().BeEmpty();
            if (damage == "chat-relevant") result.Context.RecentMessages.Items.Should().BeEmpty();
            foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
            {
                if (ReferenceEquals(section, result.Context.RecentMessages))
                {
                    if (damage == "chat-relevant") continue;
                    if (damage == "chat-short")
                    {
                        var visible = section.Items.Should().ContainSingle().Which;
                        visible.MessageId.Should().Be("turn-3");
                        visible.Content.Should().Be(excerpt ? "Another Pat Dale […]" : second);
                        continue;
                    }
                }
                else if (damage == "chat-recent") continue;
                section.Items.Single(m => m.MessageId == "turn-1").Content.Should().Be(intro);
                var previous = section.Items.Single(m => m.MessageId == "turn-2");
                var latest = section.Items.Single(m => m.MessageId == "turn-3");
                previous.Content.Should().Be(excerpt ? "A different Pat Dale […]" : first);
                latest.Content.Should().Be(excerpt ? "Another Pat Dale […]" : second);
                if (!excerpt) continue;
                previous.Embedding.Should().BeNull();
                latest.Embedding.Should().BeNull();
            }
            if (excerpt) AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result).Should().NotContain("repairs");
        }
        var late = await AddAsync(3, second, "bakes | pies");
        (await store.GetPersonDetailsAsync([actor], [], 8, Scope)).Select(f => f.Object)
            .Should().Contain(["masks", "clocks", "pies"]);
        (await BroadAsync(2)).Should().BeEmpty();
        (await BroadAsync(enabled: false)).Should().BeEmpty();
        if (damage == "activity-reference" && relation == "coach")
        {
            (await BroadAsync()).Should().BeEmpty();
            return;
        }
        (await BroadAsync()).Should().BeEquivalentTo("Pat Dale", "masks", "clocks", "pies");
        if (damage is "ranked-direct" or "ranked-role")
        {
            bool direct = damage == "ranked-direct";
            string question = direct ? "What does Pat Dale repair?" : $"What does Bea Wells's {relation} repair?";
            async Task<string[]> RankedAsync()
            {
                await using var read = host.CreateAsyncScope();
                var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId, SessionId = "fresh", Question = question, Query = question, QueryEmbedding = [0, 1, 0, 0],
                    Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                        VerifyRankedPersonActions = true, PrioritizeVerifiedPersonAction = true, ValidTime = ValidTimeMode.Current,
                        MaxRelatedPersonFacts = 1, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 4,
                        MinSimilarityScore = 0.99, MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0,
                        MaxPreferences = 0, EventDetails = false }
                });
                return result.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
            }
            if (!direct)
            {
                var link = (await store.FindByTripleAsync("Bea Wells", relation, "Pat Dale", Scope))!;
                await store.UpsertAsync(link with { Embedding = [0, 1, 0, 0] });
            }
            (await RankedAsync()).Should().Contain("clocks");
            await ChangePriorEvidence("broad-other-action", early);
            (await RankedAsync()).Should().NotContain("clocks");
            return;
        }
        if (damage is "first-read" or "second-read" or "change-profile" or "other-type")
        {
            // A committed source edit after the group query, during the
            // first or second independent receipt check. No sleeps.
            bool finalRead = damage is "change-profile" or "other-type";
            string trigger = finalRead ? AgentMemory.Neo4j.Queries.PersonDetailQueries.RelatedActivities :
                AgentMemory.Neo4j.Queries.IdentityDecisionQueries.ActivityOtherNames;
            int calls = 0, target = damage == "first-read" ? 1 : 2;
            intercepted.Decorate = actual =>
            {
                var proxy = Substitute.For<IAsyncQueryRunner>();
                async Task<IResultCursor> RunAsync(string query, object parameters)
                {
                    if (query == trigger && ++calls == target)
                    {
                        if (damage == "change-profile")
                            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                                MATCH (p:Entity {id:$actor}) SET p.description='New profile'
                                """, new { actor }));
                        else if (damage == "other-type")
                            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                                CREATE (:Entity {owner_id:$owner, id:'conflict', type:'ORGANIZATION',
                                    name:'Other', aliases:['Pat Dale']})
                                """, new { owner = Scope.OwnerId }));
                        else await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                            MATCH (m:Message {id:$id}) SET m.content='Edited'
                            """, new { id = target == 1 ? "turn-3" : "turn-2" }));
                    }
                    return await actual.RunAsync(query, parameters);
                }
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<object>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                proxy.RunAsync(Arg.Any<string>(), Arg.Any<Dictionary<string, object?>>())
                    .Returns(call => RunAsync(call.Arg<string>(), call.ArgAt<object>(1)));
                return proxy;
            };
            var afterEdit = await BroadAsync();
            calls.Should().BeGreaterThanOrEqualTo(target);
            afterEdit.Should().BeEmpty();
            return;
        }
        await ChangePriorEvidence("broad-other-action", damage == "first" ? early : late);
        (await BroadAsync()).Should().BeEmpty();
    }

    private async Task ChangePriorEvidence(string mode, IdentityDecision decision)
    {
        if (mode is "broad-missing-proof" or "broad-spoof" or "broad-other-action" or "broad-other-role" or "broad-other-source")
        {
            var receipt = System.Text.Json.Nodes.JsonNode.Parse(decision.EvidenceJson)!.AsObject();
            var proof = receipt["priorAction"]!.AsObject();
            if (mode is "broad-missing-proof" or "broad-spoof")
            {
                receipt.Remove("priorAction").Should().BeTrue();
                if (mode == "broad-spoof") receipt["suppliedReceipt"] = new System.Text.Json.Nodes.JsonObject { ["priorAction"] = proof };
            }
            else if (mode == "broad-other-action") proof["FactId"] = "another";
            else proof["Introduction"]![mode == "broad-other-role" ? "FactId" : "SourceDecisionId"] = "another";
            var payload = AgentMemory.Core.Resolution.IdentityDecisionPayload.Encode(decision with { EvidenceJson = receipt.ToJsonString() });
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (d:IdentityDecision {id:$id})-[:HAS_IDENTITY_REVISION]->(revision:IdentityDecisionRevision)
                WHERE revision.identity_revision = d.identity_revision
                SET d.identity_record_json = $payload, revision.identity_record_json = $payload
                """, new { id = decision.DecisionId, payload }));
            return;
        }
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})<-[:HAS_MESSAGE]-(c:Conversation),
                  (f:Fact {predicate:'repairs'})-[:HAS_IDENTITY_BINDING]->(s:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity),
                  (s)-[:DECIDED_BY]->(d:IdentityDecision)
            SET a.timestamp = CASE WHEN $mode='broad-reordered' THEN b.timestamp ELSE a.timestamp END,
                a.content = CASE WHEN $mode='broad-changed' THEN 'Removed.' ELSE a.content END,
                c.user_id = CASE WHEN $mode='broad-owner' THEN 'elsewhere' ELSE c.user_id END,
                s.id = CASE WHEN $mode='broad-binding' THEN 'unrelated' ELSE s.id END,
                s.identity_observed_surface = CASE WHEN $mode='broad-surface' THEN 'Other' ELSE s.identity_observed_surface END,
                d.identity_target_snapshot = CASE WHEN $mode='broad-snapshot' THEN 'Other' ELSE d.identity_target_snapshot END,
                p.description = CASE WHEN $mode='broad-edited-target' THEN 'Changed' ELSE p.description END
            FOREACH (n IN CASE WHEN $mode='broad-alias' THEN [1] ELSE [] END |
                CREATE (:Entity {id:'alias', owner_id:$owner, name:'Branch', aliases:['PAT DALE'], type:'ORGANIZATION'}))
            FOREACH (n IN CASE WHEN $mode='broad-folded' THEN [1] ELSE [] END |
                CREATE (:Entity {id:'folded', owner_id:$owner, name:'Branch', aliases:['Pát   Dalé'], type:'ORGANIZATION'}))
            FOREACH (n IN CASE WHEN $mode='broad-overflow' THEN [1] ELSE [] END |
                CREATE (:Entity {id:'overflow', owner_id:$owner, name:'Branch', type:'ORGANIZATION',
                    aliases:[i IN range(0, 64) | toString(i)]}))
            FOREACH (n IN CASE WHEN $mode='broad-elsewhere' THEN [1] ELSE [] END |
                CREATE (:Entity {id:'elsewhere', owner_id:'other', name:'Pat Dale', type:'ORGANIZATION'}))
            FOREACH (n IN CASE WHEN $mode IN ['broad-namesake','broad-type'] THEN [1] ELSE [] END |
                CREATE (:Entity {id:'other', owner_id:$owner, name:'Pat Dale',
                    type:CASE WHEN $mode='broad-namesake' THEN 'PERSON' ELSE 'ORGANIZATION' END}))
            """, new { mode, owner = Scope.OwnerId }));
    }

    private async Task StoreTwoTurns(string first, string later)
    {
        // The turns are stored before they are read, as in the product: identity checks a reference's words against them.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (a:Message {id:'turn-1', conversation_id:'conversation', content:$a, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(a) " +
            "CREATE (b:Message {id:'turn-2', conversation_id:'conversation', content:$b, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(b)",
            new { a = first, b = later }); });
    }

    private async Task<IReadOnlyList<IdentityDecision>> StoredDecisions() => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync("MATCH (d:IdentityDecision {owner_id:$owner}) RETURN d.identity_record_json AS value", new { owner = "pablito" });
        return (IReadOnlyList<IdentityDecision>)(await cursor.ToListAsync()).Select(row => JsonSerializer.Deserialize<IdentityDecision>(ValueExtensions.As<string>(row["value"]))!).ToList();
    });

    /// <summary>
    /// ER-BIND-REMENTIONS: on the sealed v4, 116 to 129 of the key's 217 mentions were facts naming a stored person as text,
    /// bound to nobody, because the writer is told a stored entity needs no new mention. The writer now gives such a fact's
    /// end an implied reference (LlmMemoryWriter.FactEnds); identity checks it like the writer's own, and a confirmed one
    /// binds the turn's fact to the person met before.
    /// </summary>
    [Fact]
    public async Task An_implied_reference_its_checks_confirm_binds_the_turns_fact_to_the_person_met_before()
    {
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope();
        const string later = "Tomás scored his first goal on Saturday.";
        var (services, tomas) = await TomasMetBefore(scope, later);

        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1, Reference = new() { EntityId = tomas, Quote = "Tomás", Implied = true } }],
            Facts = [new() { Subject = "Tomás", Predicate = "scored", Object = "his first goal on Saturday", Confidence = 1 }]
        }, messageId: "turn-2", content: later);

        (await Count($"(:Fact {{object:'his first goal on Saturday'}})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(:Entity {{id:'{tomas}'}})"))
            .Should().Be(1, "the fact said of Tomás again is bound to the Tomás met before");
        var implied = (await StoredDecisions()).Should().ContainSingle(d => d.Diagnostics.Contains("writer_reference_implied")).Which;
        implied.Status.Should().Be(IdentityDecisionKind.Confirmed);
        implied.ConfirmedEntityId.Should().Be(tomas);
        (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle("the reference adds no second Tomás");
    }

    /// <summary>
    /// ER-BIND-REMENTIONS: the writer did not state an implied reference, so one its checks refuse is not kept as a mention
    /// of its own: no decision, no proposal for review and no adjudicator call. The fact stays as it was before.
    /// </summary>
    [Fact]
    public async Task An_implied_reference_its_checks_refuse_leaves_no_decision_no_proposal_and_no_adjudication()
    {
        var model = Substitute.For<IIdentityAdjudicator>();
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns("{\"decision\":\"uncertain\"}");
        using var host = Host(conversationalPolicies: true, adjudicator: model); using var scope = host.CreateScope();
        const string later = "Tomás scored his first goal on Saturday.";
        var (services, tomas) = await TomasMetBefore(scope, later);
        model.ClearReceivedCalls();

        // The quote is not in the turn: the reference check refuses it ("writer_reference_unsupported_quote").
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1, Reference = new() { EntityId = tomas, Quote = "Tomasito", Implied = true } }],
            Facts = [new() { Subject = "Tomás", Predicate = "scored", Object = "his first goal on Saturday", Confidence = 1 }]
        }, messageId: "turn-2", content: later);

        (await StoredDecisions()).Should().ContainSingle("only the first turn's decision: the refused implied mention is dropped");
        (await Count("(:Fact {object:'his first goal on Saturday'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(0);
        await model.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
        (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle();
    }

    // ── P231-A part 2 (17-P231A-KEPT-NAMES-RIPPLES.md): other paths and identity data ──

    /// <summary>Valentina, confirmed, two facts bound, one of them said of "Vale", her nickname (kept on her, as Bind keeps it).</summary>
    private async Task<(IServiceProvider Services, string Valentina)> ValentinaKnownAsVale(IServiceScope scope)
    {
        var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [
                new() { Subject = "Valentina", Predicate = "will monitor", Object = "the invoice queue remotely", Confidence = 1 },
                new() { Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial for the clerks", Confidence = 1 }]
        });
        var valentina = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope))
            .Where(p => p.Confirmed).Should().ContainSingle().Subject.EntityId;
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (f:Fact {object: 'a video tutorial for the clerks'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:RESOLVES_TO]->(p:Entity {id: $id}) " +
            // As binding makes it: the fact said "Vale", and the binding saw that name (import checks they agree).
            "SET b.identity_observed_surface = 'Vale', f.subject = 'Vale', f.subject_key = 'vale', " +
            "p.identity_surfaces = coalesce(p.identity_surfaces, []) + ['Vale']", new { id = valentina }); });
        return (services, valentina);
    }

    [Fact]
    public async Task P231A_F1_a_merged_person_s_names_and_bound_facts_reach_the_survivor()
    {
        // J-11 (a corrected name) merges the old entity into the new one with this merge. The survivor must be known by every
        // name the merged person was, or a namesake hides; and its bound facts must stay readable as the survivor's.
        using var host = Host(); using var scope = host.CreateScope();
        var (services, valentina) = await ValentinaKnownAsVale(scope);
        var entities = services.GetRequiredService<IEntityRepository>();
        var survivor = await entities.UpsertAsync(new() { EntityId = "valentina-ruiz", Name = "Valentina Ruiz", Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

        (await entities.MergeEntitiesAsync(valentina, survivor.EntityId, Scope)).Should().BeTrue();

        var facts = services.GetRequiredService<IFactRepository>();
        var person = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle(p => p.EntityId == survivor.EntityId).Subject;
        person.Surfaces.Should().Contain(["Valentina Ruiz", "Valentina", "Vale"]);
        (await facts.GetPersonNamesAsync(10_000, Scope)).Should().Contain("Vale");
        (await facts.GetPersonDetailsAsync([survivor.EntityId], [], 8, Scope)).Select(f => f.Object)
            .Should().BeEquivalentTo("the invoice queue remotely", "a video tutorial for the clerks");
    }

    [Fact]
    public async Task P231A_F1b_a_merged_person_s_connections_reach_the_survivor()
    {
        // With identity on, a connection is kept as an observation between two decisions, each resolving to its person, not as
        // a RELATED_TO edge the merge already moves: the survivor must still have it.
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }, new() { Name = "Córdoba", Type = "LOCATION", Confidence = 1 }],
            Relationships = [new() { SourceEntity = "Valentina", RelationshipType = "LIVES_IN", TargetEntity = "Córdoba", Confidence = 1 }]
        });
        var relationships = services.GetRequiredService<IRelationshipRepository>();
        var before = (await relationships.GetLiveAroundAsync([], ["Valentina"], 16, DateTimeOffset.UtcNow, Scope)).Should().ContainSingle().Subject;
        var valentina = before.Relationship.SourceEntityId;
        var entities = services.GetRequiredService<IEntityRepository>();
        var survivor = await entities.UpsertAsync(new() { EntityId = "valentina-ruiz", Name = "Valentina Ruiz", Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

        (await entities.MergeEntitiesAsync(valentina, survivor.EntityId, Scope)).Should().BeTrue();

        var after = (await relationships.GetLiveAroundAsync([survivor.EntityId], [], 16, DateTimeOffset.UtcNow, Scope)).Should().ContainSingle().Subject;
        after.SourceName.Should().Be("Valentina Ruiz");
        after.TargetName.Should().Be("Córdoba");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task P231A_G1_a_forgotten_person_s_connections_are_not_recalled(bool identity)
    {
        // An entity forgotten (invalidated, as the maintenance tool does) is skipped by every entity read; the connections read
        // around a question's names must skip it too, whether identity keeps the connection (an observation) or not (an edge).
        using var host = Host(enabled: identity, extension: identity); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var relationships = services.GetRequiredService<IRelationshipRepository>();
        var entities = services.GetRequiredService<IEntityRepository>();
        string forgotten;
        if (identity)
        {
            await Ingest(services, new UnifiedExtractionResult
            {
                Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }, new() { Name = "Córdoba", Type = "LOCATION", Confidence = 1 }],
                Relationships = [new() { SourceEntity = "Valentina", RelationshipType = "LIVES_IN", TargetEntity = "Córdoba", Confidence = 1 }]
            });
            forgotten = (await relationships.GetLiveAroundAsync([], ["Valentina"], 16, DateTimeOffset.UtcNow, Scope)).Should().ContainSingle().Subject.Relationship.SourceEntityId;
        }
        else
        {
            var valentina = await entities.UpsertAsync(new() { EntityId = "valentina", Name = "Valentina", Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
            var cordoba = await entities.UpsertAsync(new() { EntityId = "cordoba", Name = "Córdoba", Type = "LOCATION", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
            await relationships.UpsertAsync(new() { RelationshipId = "lives-in", SourceEntityId = valentina.EntityId, TargetEntityId = cordoba.EntityId, RelationshipType = "LIVES_IN", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
            (await relationships.GetLiveAroundAsync([], ["Valentina"], 16, DateTimeOffset.UtcNow, Scope)).Should().ContainSingle("precondition");
            forgotten = valentina.EntityId;
        }

        (await entities.InvalidateAsync(forgotten, Scope)).Should().BeTrue();

        (await relationships.GetLiveAroundAsync([], ["Valentina"], 16, DateTimeOffset.UtcNow, Scope)).Should().BeEmpty("Valentina was forgotten");
        (await relationships.GetLiveAroundAsync([], ["Córdoba"], 16, DateTimeOffset.UtcNow, Scope)).Should().BeEmpty("its other end was forgotten");
    }

    [Fact]
    public async Task P231A_part1_an_identity_store_and_its_copy_answer_every_people_read_the_same()
    {
        // P231-A part 1: each 2.x read on the original and on its copy (export, a JSON file, import under a new owner) gives the
        // same answer, ids mapped; the copy's values keep their types; and the copy can be pruned and merged as the original.
        using var host = Host(); using var scope = host.CreateScope();
        var (services, valentina) = await ValentinaKnownAsVale(scope);
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }, new() { Name = "Córdoba", Type = "LOCATION", Confidence = 1 }],
            Relationships = [new() { SourceEntity = "Valentina", RelationshipType = "LIVES_IN", TargetEntity = "Córdoba", Confidence = 1 }]
        }, messageId: "source");
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
        var imported = await owners.ImportAsync(file, "copy-owner");
        var copyScope = MemoryScope.For("copy-owner", false);
        string Mapped(string id) => imported.Ids.GetValueOrDefault(id, id);
        var facts = services.GetRequiredService<IFactRepository>();
        var relationships = services.GetRequiredService<IRelationshipRepository>();

        (await facts.GetPersonNamesAsync(10_000, copyScope)).Should().BeEquivalentTo(await facts.GetPersonNamesAsync(10_000, Scope));
        var original = await facts.GetPersonIdentitiesAsync(1000, Scope);
        var copy = await facts.GetPersonIdentitiesAsync(1000, copyScope);
        copy.Select(p => (p.EntityId, string.Join("|", p.Surfaces), p.Confirmed, p.Complete)).Should().BeEquivalentTo(
            original.Select(p => (Mapped(p.EntityId), string.Join("|", p.Surfaces), p.Confirmed, p.Complete)));
        (await facts.GetPersonDetailsAsync([Mapped(valentina)], [], 8, copyScope)).Select(f => f.Object).Should().BeEquivalentTo(
            (await facts.GetPersonDetailsAsync([valentina], [], 8, Scope)).Select(f => f.Object));
        (await relationships.GetLiveAroundAsync([Mapped(valentina)], ["valentina"], 16, DateTimeOffset.UtcNow, copyScope))
            .Select(r => (r.SourceName, r.Relationship.RelationshipType, r.TargetName)).Should().BeEquivalentTo(
                (await relationships.GetLiveAroundAsync([valentina], ["valentina"], 16, DateTimeOffset.UtcNow, Scope))
                    .Select(r => (r.SourceName, r.Relationship.RelationshipType, r.TargetName)));
        // The values keep their types (F3): a copy whose times were text could not be pruned or read as of a moment.
        var types = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (n) WHERE (n:Entity OR n:Fact) AND n.owner_id IN ['pablito', 'copy-owner'] " +
            "RETURN n.owner_id AS owner, labels(n)[0] + ' ' + valueType(n.created_at) AS kind")).ToListAsync())
            .Select(r => (Owner: ValueExtensions.As<string>(r["owner"]), Kind: ValueExtensions.As<string>(r["kind"]))).ToList());
        types.Where(t => t.Owner == "copy-owner").Select(t => t.Kind).Distinct().Should().BeEquivalentTo(
            types.Where(t => t.Owner == "pablito").Select(t => t.Kind).Distinct());
        types.Should().NotContain(t => t.Kind.Contains("STRING"));

        // Migrations and bootstrap on the copy (P231-A part 1): a start after the import, identity's scripts included, changes
        // none of the copy's answers.
        var answersBefore = (await facts.GetPersonIdentitiesAsync(1000, copyScope)).Select(p => (p.EntityId, string.Join("|", p.Surfaces), p.Confirmed)).ToList();
        var bootstrapOptions = new Neo4jOptions { Database = "neo4j", EmbeddingDimensions = Neo4jIntegrationFixture.TestEmbeddingDimensions };
        bootstrapOptions.Extensions.Add("identity-evidence");
        await new SchemaBootstrapper(fixture.TransactionRunner, Options.Create(bootstrapOptions),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SchemaBootstrapper>.Instance).BootstrapAsync();
        (await facts.GetPersonIdentitiesAsync(1000, copyScope)).Select(p => (p.EntityId, string.Join("|", p.Surfaces), p.Confirmed))
            .Should().BeEquivalentTo(answersBefore, "a start after the import leaves the copy as it was");
        (await facts.GetPersonDetailsAsync([Mapped(valentina)], [], 8, copyScope)).Select(f => f.Object).Should().BeEquivalentTo(
            (await facts.GetPersonDetailsAsync([valentina], [], 8, Scope)).Select(f => f.Object));

        // The same operation on each gives the same result: a merge (F1) keeps the nickname on the survivor.
        var entities = services.GetRequiredService<IEntityRepository>();
        foreach (var (owner, ownerScope, id) in new[] { ("pablito", Scope, valentina), ("copy-owner", copyScope, Mapped(valentina)) })
        {
            var survivor = await entities.UpsertAsync(new() { EntityId = owner + "-ruiz", Name = "Valentina Ruiz", Type = "PERSON", OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
            (await entities.MergeEntitiesAsync(id, survivor.EntityId, ownerScope)).Should().BeTrue(owner);
            (await facts.GetPersonIdentitiesAsync(1000, ownerScope)).Should().ContainSingle(p => p.EntityId == survivor.EntityId)
                .Which.Surfaces.Should().Contain("Vale", owner);
        }
        var decay = new Neo4jMemoryDecayService(fixture.TransactionRunner, TimeProvider.System, Options.Create(new MemoryDecayOptions { MinRetentionScore = 2 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Neo4jMemoryDecayService>.Instance);
        (await decay.PruneExpiredMemoriesAsync(copyScope)).Should().BeGreaterThan(0, "the copy can be pruned");
    }

    [Fact]
    public async Task P231A_part1_the_same_new_turn_written_to_the_original_and_to_its_copy_gives_the_same_people()
    {
        // P231-A part 1, a writer operation: after a copy, the next turn naming a known person is resolved the same way in both
        // stores (the same people, the same names kept, the same facts reached through them).
        using var host = Host(); using var scope = host.CreateScope();
        var (services, valentina) = await ValentinaKnownAsVale(scope);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
        var imported = await owners.ImportAsync(file, "copy-owner");
        var copyScope = MemoryScope.For("copy-owner", false);
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (m:Message {id:'turn-2', conversation_id:'conversation', content:'Valentina will review the release notes', session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m) " +
            "CREATE (c2:Conversation {id:'copy-conversation', user_id:'copy-owner'}), " +
            "(m2:Message {id:'copy-turn-2', conversation_id:'copy-conversation', content:'Valentina will review the release notes', session_id:'scenario'}), (c2)-[:HAS_MESSAGE]->(m2)"); });
        var turn = new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina", Predicate = "will review", Object = "the release notes", Confidence = 1 }]
        };

        await Ingest(services, turn, Scope, "turn-2");
        await Ingest(services, turn, copyScope, "copy-turn-2");

        var facts = services.GetRequiredService<IFactRepository>();
        static IEnumerable<string> People(IReadOnlyList<PersonIdentity> people) =>
            people.Select(p => string.Join("|", p.Surfaces) + (p.Confirmed ? " confirmed" : " open")).Order();
        People(await facts.GetPersonIdentitiesAsync(1000, copyScope)).Should().Equal(People(await facts.GetPersonIdentitiesAsync(1000, Scope)));
        var originalDetails = (await facts.GetPersonDetailsAsync([valentina], [], 8, Scope)).Select(f => f.Object).ToList();
        originalDetails.Should().HaveCountGreaterThanOrEqualTo(2);
        (await facts.GetPersonDetailsAsync([imported.Ids.GetValueOrDefault(valentina, valentina)], [], 8, copyScope)).Select(f => f.Object)
            .Should().BeEquivalentTo(originalDetails);
        (await Count("(:IdentityFactBinding {owner_id: 'copy-owner'})")).Should().Be(await Count("(:IdentityFactBinding {owner_id: 'pablito'})"));
    }

    [Fact]
    public async Task IKB3_the_writer_s_reference_of_my_niece_to_the_stored_designer_does_not_merge_them()
    {
        // whos-who-v1, statements 8 and 13, with the extraction the store-aware writer gave in both identity runs of IKB-3: the
        // designer is stored with a fact saying what she is (the writer gives entities no description), then "my niece
        // Valentina" is extracted as "Valentina Ríos" with a reference to the designer and a quote the turn contains. The run used
        // the Conversational preset's identity policies, under which a person's checked reference confirms.
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        const string designerTurn = "Valentina Ríos is the designer on Atlas.";
        const string nieceTurn = "My niece Valentina started school this year, she is six.";
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (a:Message {id:'turn-8', conversation_id:'conversation', content:$a, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(a) " +
            "CREATE (b:Message {id:'turn-13', conversation_id:'conversation', content:$b, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(b)",
            new { a = designerTurn, b = nieceTurn }); });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1 }, new() { Name = "Atlas", Type = "OBJECT", Confidence = 1 }],
            Facts = [new() { Subject = "Valentina Ríos", Predicate = "is", Object = "the designer on Atlas", Confidence = 1 }]
        }, messageId: "turn-8", content: designerTurn);
        var facts = services.GetRequiredService<IFactRepository>();
        var designer = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;

        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1, Reference = new() { EntityId = designer, Quote = "Valentina" } }],
            Facts = [new() { Subject = "Valentina Ríos", Predicate = "started", Object = "school this year", Confidence = 1 }]
        }, messageId: "turn-13", content: nieceTurn);

        // Two people, the niece's fact never the designer's.
        var people = await facts.GetPersonIdentitiesAsync(1000, Scope);
        people.Should().HaveCount(2, "the niece is not merged into the designer");
        (await facts.GetPersonDetailsAsync([designer], [], 8, Scope)).Select(f => f.Object)
            .Should().BeEquivalentTo(["the designer on Atlas"], "the niece's school is not the designer's");
    }

    [Fact]
    public async Task IKB_tier2_rerun_the_designer_s_own_sentence_says_what_she_is_when_no_fact_does()
    {
        // whos-who-v1 re-run 1 (22 Nov 2026, decision e32ed2a6): as above, except the writer stored no fact from "Valentina Ríos
        // is the designer on Atlas", so her facts knew her as nothing and the reference of "my niece Valentina" was confirmed.
        // The sentence she was stored from says what she is.
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        const string designerTurn = "Valentina Ríos is the designer on Atlas.";
        const string nieceTurn = "My niece Valentina started school this year, she is six.";
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (c:Conversation {id:'conversation'}) " +
            "CREATE (a:Message {id:'turn-8', conversation_id:'conversation', content:$a, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(a) " +
            "CREATE (b:Message {id:'turn-13', conversation_id:'conversation', content:$b, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(b)",
            new { a = designerTurn, b = nieceTurn }); });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1 }, new() { Name = "Atlas", Type = "OBJECT", Confidence = 1 }],
        }, messageId: "turn-8", content: designerTurn);
        var facts = services.GetRequiredService<IFactRepository>();
        var designer = (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;

        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1, Reference = new() { EntityId = designer, Quote = "Valentina" } }],
            Facts = [new() { Subject = "Valentina Ríos", Predicate = "started", Object = "school this year", Confidence = 1 }]
        }, messageId: "turn-13", content: nieceTurn);

        (await facts.GetPersonIdentitiesAsync(1000, Scope)).Should().HaveCount(2, "the niece is not merged into the designer");
        (await facts.GetPersonDetailsAsync([designer], [], 8, Scope)).Should().BeEmpty("the niece's school is not the designer's");
    }

    /// <summary>
    /// RECALL-NAMESAKE-LEAK (IKB-3): the dog and the sister's cat both called Luna, the designer Valentina Ríos ("Vale") and
    /// the niece Valentina, each stored through ingestion from its own turn. Every item has the same vector, so similarity
    /// cannot tell them apart, as in the run.
    /// </summary>
    private async Task<IServiceProvider> NamesakesStored(IServiceScope scope)
    {
        var services = scope.ServiceProvider;
        var turns = new (string Id, string Text, UnifiedExtractionResult Input)[]
        {
            ("turn-dog", "My dog Luna is a border collie.", new() { Entities = [new() { Name = "Luna", Type = "ANIMAL", Confidence = 1 }],
                Facts = [new() { Subject = "Luna", Predicate = "is", Object = "a border collie", Confidence = 1 },
                         new() { Subject = "Luna", Predicate = "had", Object = "knee surgery in May", Confidence = 1 }] }),
            ("turn-cat", "My sister's cat is also called Luna, a grey Persian.", new() { Entities = [new() { Name = "Luna", Type = "ANIMAL", Confidence = 1 }],
                Facts = [new() { Subject = "Luna", Predicate = "is", Object = "a grey Persian", Confidence = 1 },
                         new() { Subject = "Luna", Predicate = "sleeps on", Object = "the sofa", Confidence = 1 }] }),
            ("turn-designer", "Valentina Ríos is the designer on Atlas.", new() { Entities = [new() { Name = "Valentina Ríos", Type = "PERSON", Confidence = 1 }],
                Facts = [new() { Subject = "Valentina Ríos", Predicate = "is", Object = "the designer on Atlas", Confidence = 1 },
                         new() { Subject = "Valentina Ríos", Predicate = "moved to", Object = "the Madrid office", Confidence = 1 }] }),
            ("turn-niece", "My niece Valentina started school this year, she is six.", new() { Entities = [new() { Name = "Valentina", Type = "PERSON", Confidence = 1 }],
                Facts = [new() { Subject = "Valentina", Predicate = "started", Object = "school this year", Confidence = 1 },
                         new() { Subject = "Valentina", Predicate = "lost", Object = "her first tooth", Confidence = 1 }] }),
        };
        foreach (var (id, text, _) in turns)
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:$id, conversation_id:'conversation', content:$text, session_id:'scenario', " +
                "role:'user', timestamp:datetime('2026-11-09T12:00:00Z')}), (c)-[:HAS_MESSAGE]->(m)",
                new { id, text }); });
        foreach (var (id, text, input) in turns)
            await Ingest(services, input, messageId: id, content: text);
        // Vale is the designer's nickname, kept on her.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (e:Entity {name:'Valentina Ríos', owner_id:'pablito'}) SET e.aliases = coalesce(e.aliases, []) + ['Vale']"); });
        (await Count("(e:Entity {name:'Luna'})")).Should().Be(2, "precondition: identity keeps the two animals apart");
        (await Count("(e:Entity) WHERE e.name STARTS WITH 'Valentina'")).Should().Be(2, "precondition: the niece and the designer are two");
        return services;
    }

    private static async Task<IReadOnlyList<string>> RecalledFacts(IServiceProvider services, string question, bool filter)
    {
        var context = await services.GetRequiredService<IMemoryContextAssembler>().AssembleContextAsync(new RecallRequest
        {
            // Its own session: the class's other messages are made without what a recent-messages read needs.
            SessionId = "recall", UserId = "pablito", Query = question,
            Options = RecallOptions.Default with { MaxFacts = 20, NamesakeFilter = filter },
        });
        return context.RelevantFacts.Items.Select(f => f.Object).ToList();
    }

    [Theory]
    [InlineData("How old is my dog, and what happened to her knee?", "knee surgery in May", "a grey Persian", "the sofa")]
    [InlineData("What is new with my niece?", "school this year", "the Madrid office", "the designer on Atlas")]
    [InlineData("What has Vale been working on, and where is she now?", "the Madrid office", "her first tooth", "school this year")]
    public async Task RECALL_NAMESAKE_LEAK_a_namesake_s_facts_stay_out_of_recall(string question, string kept, string leak1, string leak2)
    {
        using var host = Host(conversationalPolicies: true); using var scope = host.CreateScope();
        var services = await NamesakesStored(scope);

        var without = await RecalledFacts(services, question, filter: false);
        without.Should().Contain([kept, leak1, leak2], "off, recall takes both namesakes' facts, as IKB-3 found");

        var with = await RecalledFacts(services, question, filter: true);
        with.Should().Contain(kept).And.NotContain(leak1).And.NotContain(leak2);
    }

    /// <summary>
    /// RECALL-LINE-JUDGE's stand-in reader: it lists a line as another one only when the sentence it was said in is about
    /// the sister's cat, so it can only be right if the stored source sentences reach it. Identity's own questions get no
    /// answer (left undecided, as a failed call is).
    /// </summary>
    private sealed class CatLineReader : IIdentityAdjudicator
    {
        public List<string> Shown { get; } = [];

        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        {
            if (request.SystemInstructions != AgentMemory.Core.Resolution.NamesakeLineJudge.Instructions)
                return Task.FromResult<string?>(null);
            using var data = JsonDocument.Parse(request.DataJson);
            var different = new List<int>();
            foreach (var line in data.RootElement.GetProperty("lines").EnumerateArray())
            {
                var said = line.TryGetProperty("said", out var s) ? s.GetString() ?? "" : "";
                Shown.Add($"{line.GetProperty("line").GetString()} | {said}");
                if (said.Contains("sister's cat", StringComparison.Ordinal)) different.Add(line.GetProperty("n").GetInt32());
            }
            return Task.FromResult<string?>(JsonSerializer.Serialize(new { different }));
        }
    }

    [Fact]
    public async Task RECALL_LINE_JUDGE_the_lines_the_reader_lists_as_a_namesakes_leave_recall_and_it_sees_their_sentences()
    {
        var reader = new CatLineReader();
        using var host = Host(conversationalPolicies: true, adjudicator: reader); using var scope = host.CreateScope();
        var services = await NamesakesStored(scope);
        const string question = "What happened to my dog Luna's knee?";

        async Task<IReadOnlyList<string>> Recalled(bool judge) =>
            (await services.GetRequiredService<IMemoryContextAssembler>().AssembleContextAsync(new RecallRequest
            {
                SessionId = "recall", UserId = "pablito", Query = question, Question = question,
                Options = RecallOptions.Default with { MaxFacts = 20, NamesakeLineJudge = judge },
            })).RelevantFacts.Items.Select(f => f.Object).ToList();

        var without = await Recalled(judge: false);
        without.Should().Contain(["knee surgery in May", "a grey Persian", "the sofa"], "off, recall takes both Lunas' facts");
        reader.Shown.Should().BeEmpty("off, nothing is asked");

        var with = await Recalled(judge: true);
        with.Should().Contain(["knee surgery in May", "a border collie"]).And.NotContain("a grey Persian").And.NotContain("the sofa");
        reader.Shown.Should().Contain(line => line.EndsWith("My sister's cat is also called Luna, a grey Persian.", StringComparison.Ordinal),
            "the reader is shown the sentence each line was said in, read from the stored messages");
        with.Should().Contain(without.Where(o => o is not ("a grey Persian" or "the sofa")),
            "only the lines the reader listed leave; every other recalled fact stays");
    }

    [Fact]
    public async Task P231A_F1_after_a_merge_a_shared_nickname_still_names_two_people()
    {
        using var host = Host(); using var scope = host.CreateScope();
        var (services, valentina) = await ValentinaKnownAsVale(scope);
        var entities = services.GetRequiredService<IEntityRepository>();
        await entities.UpsertAsync(new() { EntityId = "valeria", Name = "Valeria", Aliases = ["Vale"], Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var survivor = await entities.UpsertAsync(new() { EntityId = "valentina-ruiz", Name = "Valentina Ruiz", Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });

        (await entities.MergeEntitiesAsync(valentina, survivor.EntityId, Scope)).Should().BeTrue();

        (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope))
            .Where(p => p.Surfaces.Contains("Vale")).Select(p => p.EntityId).Should().BeEquivalentTo(["valeria", survivor.EntityId]);
    }

    [Fact]
    public async Task P231A_F3_a_person_identity_created_has_a_datetime_and_can_be_pruned_and_read_as_of()
    {
        // Identity's observation write stored created_at as text: the prune's score then failed for the whole store, and every
        // created_at comparison (recall as of a moment, change windows) skipped the person.
        using var host = Host(); using var scope = host.CreateScope();
        var (services, valentina) = await ValentinaKnownAsVale(scope);
        (await Count("(e:Entity) WHERE e.created_at IS :: STRING")).Should().Be(0, "every entity's created_at is a datetime");
        (await services.GetRequiredService<IEntityRepository>().SearchByVectorAsOfAsync([1, 0, 0, 0], DateTimeOffset.UtcNow.AddMinutes(1), 10, 0, Scope))
            .Select(r => r.Entity.EntityId).Should().Contain(valentina);

        // A store written before the fix: the prune still scores it.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "MATCH (e:Entity {id: $id}) SET e.created_at = toString(e.created_at)", new { id = valentina }); });
        var decay = new Neo4jMemoryDecayService(fixture.TransactionRunner, TimeProvider.System,
            Options.Create(new MemoryDecayOptions { MinRetentionScore = 2 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Neo4jMemoryDecayService>.Instance);
        (await decay.PruneExpiredMemoriesAsync(Scope)).Should().BeGreaterThan(0);
        (await Count("(e:Entity {id: '" + valentina + "'}) WHERE e.invalidated_at IS NOT NULL")).Should().Be(1);
    }

    [Fact]
    public async Task P231A_F2_a_hard_delete_or_prune_leaves_no_binding_without_its_fact()
    {
        using var host = Host(); using var scope = host.CreateScope();
        var (services, _) = await ValentinaKnownAsVale(scope);
        var facts = services.GetRequiredService<IFactRepository>();
        const string orphans = "(b:IdentityFactBinding) WHERE NOT EXISTS { MATCH (:Fact)-[:HAS_IDENTITY_BINDING]->(b) }";
        (await Count(orphans)).Should().Be(0, "precondition");

        var deleted = (await facts.GetBySubjectAsync("Valentina", Scope)).First(f => f.Object == "the invoice queue remotely");
        (await facts.DeleteAsync(deleted.FactId, Scope)).Should().BeTrue();
        (await Count(orphans)).Should().Be(0, "a deleted fact's binding goes with it");

        var decay = new Neo4jMemoryDecayService(fixture.TransactionRunner, TimeProvider.System,
            Options.Create(new MemoryDecayOptions { NonDestructive = false, MinRetentionScore = 2 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Neo4jMemoryDecayService>.Instance);
        (await decay.PruneExpiredMemoriesAsync(Scope)).Should().BeGreaterThan(0);
        (await Count(orphans)).Should().Be(0, "a pruned fact's binding goes with it");
        (await Count("(b:IdentityFactBinding) WHERE NOT EXISTS { MATCH (b)-[:RESOLVES_TO]->(:Entity) }")).Should().Be(0, "a pruned person's bindings go with them");
    }

    /// <summary>
    /// P231-A part 4, the people read on a large store: each per-person check (is this person confirmed, is this observation
    /// another person's) must start from that person. Planned as a scan of every binding or decision in the store joined
    /// back to the person, it cost the owner's people times the whole store: 1,000 people against 20,000 bindings took
    /// about 300 million database hits and 94 seconds.
    /// </summary>
    [Fact]
    public async Task The_people_reads_do_not_grow_with_other_owners_people()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, People("Pablito", 12));
        var withShared = MemoryScope.For("pablito", true);
        var before = await PeopleReadHitsAsync(withShared);

        for (var owner = 0; owner < 60; owner++)
        {
            // Each owner's people come from that owner's own conversation (identity refuses a source in another's).
            var parameters = new Dictionary<string, object?> { ["owner"] = $"other-{owner}" };
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                "CREATE (c:Conversation {id: $owner + '-conversation', user_id: $owner}), " +
                "(m:Message {id: $owner + '-source', conversation_id: $owner + '-conversation', content: 'Who works where', session_id: 'scenario'}), " +
                "(c)-[:HAS_MESSAGE]->(m)", parameters); });
            var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync(
                [new Message { MessageId = $"other-{owner}-source", ConversationId = $"other-{owner}-conversation", SessionId = "scenario",
                    Role = "user", Content = "Who works where", TimestampUtc = DateTimeOffset.Parse("2026-11-09T12:00:00Z") }],
                People($"Other{owner}", 6), ExtractionTypes.All, MemoryScope.For($"other-{owner}", false));
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, $"other-{owner}");
        }
        // A large store at the cost of a few writes: those 360 people, exactly as identity wrote them, copied 55 times under
        // owners of their own (about 20,000 people, decisions, bindings and facts; the plan that failed needed that size).
        for (var copy = 1; copy <= 55; copy++)
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("""
                MATCH (f:Fact)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision), (b)-[:RESOLVES_TO]->(p:Entity)
                WHERE f.owner_id STARTS WITH 'other-' AND NOT f.owner_id CONTAINS '-copy'
                WITH f, b, d, p, '-copy' + toString($copy) AS suffix, f.owner_id + '-copy' + toString($copy) AS owner
                CREATE (p2:Entity) SET p2 = p {.*, id: p.id + suffix, owner_id: owner, owner_key: owner,
                    identity_observation_key: p.identity_observation_key + suffix}
                CREATE (d2:IdentityDecision) SET d2 = d {.*, id: d.id + suffix, owner_id: owner, owner_scope: 'owned:' + owner,
                    identity_observation_key: d.identity_observation_key + suffix}
                CREATE (f2:Fact) SET f2 = f {.*, id: f.id + suffix, owner_id: owner, owner_key: owner}
                CREATE (b2:IdentityFactBinding) SET b2 = b {.*, id: b.id + suffix, owner_id: owner, owner_scope: 'owned:' + owner,
                    identity_decision_id: d.id + suffix}
                CREATE (f2)-[:HAS_IDENTITY_BINDING]->(b2), (b2)-[:DECIDED_BY]->(d2), (b2)-[:RESOLVES_TO]->(p2)
                """, new Dictionary<string, object?> { ["copy"] = copy }); });
        var after = await PeopleReadHitsAsync(withShared);

        using var all = new FluentAssertions.Execution.AssertionScope();
        foreach (var (read, (hits, costliest, _)) in after)
            hits.Should().BeLessThan(before[read].Hits * 2 + 50,
                $"the {read} read of an owner's 12 people took {before[read].Hits} database hits, and {hits} once other owners held " +
                $"about 20,000 people (costliest steps: {costliest})");

        // A large owner in that store: its 12 people copied 125 times under the same owner (1,512 people). The second read
        // takes 1,000 of them, and its checks per person (is this person confirmed) must start from the person: planned as a
        // scan of every binding in the store joined back to the person, each one costs the whole store.
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("""
            MATCH (f:Fact {owner_id: 'pablito'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision),
                  (b)-[:RESOLVES_TO]->(p:Entity)
            WHERE NOT f.id CONTAINS '-many'
            UNWIND range(1, 125) AS copy
            WITH f, b, d, p, '-many' + toString(copy) AS suffix
            CREATE (p2:Entity) SET p2 = p {.*, id: p.id + suffix, name: p.name + suffix, identity_surfaces: [p.name + suffix],
                identity_observation_key: p.identity_observation_key + suffix}
            CREATE (d2:IdentityDecision) SET d2 = d {.*, id: d.id + suffix, identity_observation_key: d.identity_observation_key + suffix}
            CREATE (f2:Fact) SET f2 = f {.*, id: f.id + suffix, subject: f.subject + suffix}
            CREATE (b2:IdentityFactBinding) SET b2 = b {.*, id: b.id + suffix, identity_decision_id: d.id + suffix}
            CREATE (f2)-[:HAS_IDENTITY_BINDING]->(b2), (b2)-[:DECIDED_BY]->(d2), (b2)-[:RESOLVES_TO]->(p2)
            """); });
        var large = await PeopleReadHitsAsync(withShared);
        // FLAKY-PEOPLE-READ-PLAN: whether the read stops after its 1,000 people depends on index samples the store takes in
        // the background (35,000 hits, or about 14 a person over every person: 280,000). Both start from each person; the
        // regression guarded here scanned identity records per person (160 million). So: no such scan, and hits linear in
        // the owner's people.
        var largePeople = await Count("(p:Entity {owner_id: 'pablito'})");
        using (new FluentAssertions.Execution.AssertionScope())
        {
            large["identities"].IdentityScans.Should().BeEmpty("each check starts from the person, never from a scan of identity records");
            large["identities"].Hits.Should().BeLessThan(40 * largePeople,
                $"the identities read of a large owner is linear in its {largePeople} people, and took {large["identities"].Hits} database hits " +
                $"(costliest steps: {large["identities"].Costliest})");
        }
    }

    /// <summary>
    /// P231-A part 4, the people read of one large owner (a store of one person's memory, as most hosts run): each check per
    /// person (is this person confirmed) must start from the person. With every binding the owner's, the planner chose a
    /// scan of all of them joined back to each person: 1,000 people read against 20,000 bindings ran for minutes.
    /// </summary>
    [Fact]
    public async Task The_people_read_of_one_large_owner_checks_each_person_from_that_person()
    {
        using var host = Host(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, People("Pablito", 12));
        // The identity indexes as a store has them right after many people are written quickly (an import, a pack): sampled
        // while the store was small. Neo4j plans with those samples until it samples again, and keeps the plan it made.
        foreach (var statement in new[]
        {
            "DROP INDEX identity_binding_decision IF EXISTS",
            "CREATE INDEX identity_binding_decision IF NOT EXISTS FOR (b:IdentityFactBinding) ON (b.owner_scope, b.identity_decision_id)",
            "DROP CONSTRAINT identity_decision_observation IF EXISTS",
            "CREATE CONSTRAINT identity_decision_observation IF NOT EXISTS FOR (d:IdentityDecision) REQUIRE (d.owner_scope, d.identity_observation_key) IS UNIQUE",
            "CALL db.awaitIndexes(60)",
        })
        {
            await using var session = fixture.Driver.AsyncSession();
            await (await session.RunAsync(statement)).ConsumeAsync();
        }
        // 12 people as identity wrote them, copied under the same owner to 19,980 people.
        for (var batch = 0; batch < 8; batch++)
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync("""
                MATCH (f:Fact {owner_id: 'pablito'})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision),
                      (b)-[:RESOLVES_TO]->(p:Entity)
                WHERE NOT f.id CONTAINS '-many'
                UNWIND range($batch * 208 + 1, $batch * 208 + 208) AS copy
                WITH f, b, d, p, '-many' + toString(copy) AS suffix
                CREATE (p2:Entity) SET p2 = p {.*, id: p.id + suffix, name: p.name + suffix, identity_surfaces: [p.name + suffix],
                    identity_observation_key: p.identity_observation_key + suffix}
                CREATE (d2:IdentityDecision) SET d2 = d {.*, id: d.id + suffix, identity_observation_key: d.identity_observation_key + suffix}
                CREATE (f2:Fact) SET f2 = f {.*, id: f.id + suffix, subject: f.subject + suffix}
                CREATE (b2:IdentityFactBinding) SET b2 = b {.*, id: b.id + suffix, identity_decision_id: d.id + suffix}
                CREATE (f2)-[:HAS_IDENTITY_BINDING]->(b2), (b2)-[:DECIDED_BY]->(d2), (b2)-[:RESOLVES_TO]->(p2)
                """, new Dictionary<string, object?> { ["batch"] = batch }); });
        (await Count("(p:Entity {owner_id: 'pablito'})")).Should().BeGreaterThan(19_000, "precondition: one large owner");

        var hits = await PeopleReadHitsAsync(MemoryScope.For("pablito", true));
        var people = await Count("(p:Entity {owner_id: 'pablito'})");
        using var all = new FluentAssertions.Execution.AssertionScope();
        // FLAKY-PEOPLE-READ-PLAN: see the test above; no scan of identity records, and hits linear in the owner's people.
        hits["identities"].IdentityScans.Should().BeEmpty("each check starts from the person, never from a scan of identity records");
        hits["identities"].Hits.Should().BeLessThan(40 * people,
            $"the identities read is linear in the owner's {people} people, and took {hits["identities"].Hits} database hits " +
            $"(costliest steps: {hits["identities"].Costliest})");
        hits["names"].Hits.Should().BeLessThan(100 * 1000,
            $"the names read takes 1,000 people, and took {hits["names"].Hits} database hits (costliest steps: {hits["names"].Costliest})");
        hits["details"].Hits.Should().BeLessThan(1000,
            $"the details read takes one person's facts, and took {hits["details"].Hits} database hits " +
            $"(costliest steps: {hits["details"].Costliest})");
    }

    // RVW-IDENTITY-SHARED-LOCK: an owner ingestion that included shared memory held the one shared scope lock to commit, so every
    // owner's ingestion waited on every other's. The shared scope is now taken only by a step that reads or writes a shared
    // entity: an owner whose ingestion touches none goes on while another owner's ingestion is open.
    [Fact]
    public async Task An_owner_ingestion_that_touches_no_shared_entity_does_not_wait_on_another_owner()
    {
        using var host = Host();
        var decisions = host.GetRequiredService<IIdentityDecisionRepository>();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => decisions.ExecuteScopedAsync("other-owner", true, [], async _ =>
        { opened.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(60)); return 0; }));
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            using var scope = host.CreateScope();
            var ingesting = Task.Run(() => Ingest(scope.ServiceProvider, Input(), MemoryScope.For("pablito", true)));
            (await Task.WhenAny(ingesting, Task.Delay(TimeSpan.FromSeconds(20)))).Should().BeSameAs(ingesting,
                "pablito's ingestion involves no shared entity, so it does not wait for other-owner's to commit");
            await ingesting;
        }
        finally { release.TrySetResult(); }
        await holding;
        (await Count("(:IdentityDecision {owner_id:'pablito'})")).Should().Be(1);
    }

    // The other side: a decision that involves a shared entity still runs under the shared scope, so it waits for a shared
    // writer (an ownerless ingestion) to commit, and then sees the shared entity as it was left.
    [Fact]
    public async Task An_owner_ingestion_with_a_shared_candidate_still_waits_for_a_shared_writer()
    {
        await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
            "CREATE (:Entity {id:'shared-acme', name:'Acme go live', type:'EVENT', owner_key:'*', confidence:1.0})"); });
        using var host = Host();
        var decisions = host.GetRequiredService<IIdentityDecisionRepository>();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = Task.Run(() => decisions.ExecuteScopedAsync(null, true, [], async _ =>
        { opened.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(60)); return 0; }));
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Task<PersistenceResult> ingesting;
        using var scope = host.CreateScope();
        try
        {
            ingesting = Task.Run(() => Ingest(scope.ServiceProvider, Input(), MemoryScope.For("pablito", true)));
            (await Task.WhenAny(ingesting, Task.Delay(TimeSpan.FromSeconds(3)))).Should().NotBeSameAs(ingesting,
                "pablito's mention has a shared candidate, so its decision waits for the shared writer");
        }
        finally { release.TrySetResult(); }
        await holding;
        await ingesting.WaitAsync(TimeSpan.FromSeconds(30));
        (await Count("(:IdentityDecision {owner_id:'pablito'})")).Should().Be(1);
    }

    private static UnifiedExtractionResult People(string prefix, int count) => new()
    {
        Entities = [.. Enumerable.Range(0, count).Select(i => new ExtractedEntity { Name = $"{prefix} Person{i}", Type = "PERSON", Confidence = 1 })],
        Facts = [.. Enumerable.Range(0, count).Select(i => new ExtractedFact
            { Subject = $"{prefix} Person{i}", Predicate = "works at", Object = $"Company {prefix} {i}", Confidence = 1 })],
    };

    // The database hits of the three people reads, as the repository sends them (PersonDetailQueries, its parameters).
    private async Task<Dictionary<string, (long Hits, string Costliest, IReadOnlyList<string> IdentityScans)>> PeopleReadHitsAsync(MemoryScope scope)
    {
        var owner = new Dictionary<string, object?> { ["hasOwner"] = true, ["ownerId"] = scope.OwnerId, ["includeShared"] = scope.IncludeShared };
        var person = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync(
                "MATCH (p:Entity {owner_id: $ownerId}) WHERE toUpper(p.type) = 'PERSON' AND p.name ENDS WITH 'Person3' RETURN p.id AS id", owner);
            return ValueExtensions.As<string>((await cursor.SingleAsync())["id"]);
        });
        return new()
        {
            ["names"] = await HitsAsync(AgentMemory.Neo4j.Queries.PersonDetailQueries.Names, new(owner) { ["limit"] = 10_000, ["people"] = 1000 }),
            ["identities"] = await HitsAsync(AgentMemory.Neo4j.Queries.PersonDetailQueries.Identities, new(owner) { ["limit"] = 1000 }),
            ["details"] = await HitsAsync(AgentMemory.Neo4j.Queries.PersonDetailQueries.Read, new(owner)
            {
                ["personIds"] = new[] { person }, ["excludeIds"] = Array.Empty<string>(), ["limit"] = 8,
                ["now"] = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            }),
        };
    }

    private async Task<(long Hits, string Costliest, IReadOnlyList<string> IdentityScans)> HitsAsync(string query, Dictionary<string, object?> parameters)
    {
        await using var session = fixture.Driver.AsyncSession();
        var cursor = await session.RunAsync("PROFILE " + query, parameters);
        var summary = await cursor.ConsumeAsync();
        static IEnumerable<IQueryProfile> All(IQueryProfile plan) => plan.Children.SelectMany(All).Prepend(plan);
        var steps = All(summary.QueryProfile).ToArray();
        // The three costliest steps and where the plan started (its leaves), to say where the hits went when a bound fails.
        static string Show(IQueryProfile step) =>
            $"{step.OperatorType} {(step.Arguments.TryGetValue("Details", out var details) ? details : "")} = {step.DbHits}";
        var costliest = string.Join("; ", steps.OrderByDescending(step => step.DbHits).Take(3).Select(Show))
            + " | started from: " + string.Join("; ", steps.Where(step => step.Children.Count == 0).Select(Show));
        // FLAKY-PEOPLE-READ-PLAN: the regression these bounds guard is a scan of identity records per person (160 million
        // hits); any scan or index scan of decisions or bindings is listed, whatever the planner's samples were.
        var identityScans = steps
            .Where(step => step.OperatorType.Contains("Scan", StringComparison.Ordinal)
                && step.Arguments.TryGetValue("Details", out var details)
                && (details?.ToString() is { } text && (text.Contains(":IdentityDecision", StringComparison.Ordinal)
                    || text.Contains(":IdentityFactBinding", StringComparison.Ordinal))))
            .Select(Show).ToArray();
        return (steps.Sum(step => step.DbHits ?? 0), costliest, identityScans);
    }
}
