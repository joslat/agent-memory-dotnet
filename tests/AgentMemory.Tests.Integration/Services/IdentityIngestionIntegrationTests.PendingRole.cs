using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("whole", true)]
    [InlineData("whole", false)]
    [InlineData("shared", true)]
    [InlineData("shared", false)]
    [InlineData("vocabulary", true)]
    [InlineData("vocabulary", false)]
    [InlineData("separate", true)]
    [InlineData("separate", false)]
    [InlineData("closed", true)]
    [InlineData("closed", false)]
    [InlineData("foreign", true)]
    [InlineData("foreign", false)]
    [InlineData("denied", true)]
    [InlineData("denied", false)]
    public async Task An_unsettled_repeated_role_cannot_displace_the_introduction(string mode, bool roleFirst)
    {
        const string holder = "Nora Page";
        const string source = "Mina Trent";
        string role = mode is "vocabulary" or "denied" ? "bandmate" : "cousin";
        string first = $"{source}'s {role} is {holder}.";
        string relationship = mode == "separate" ? first : $"{source}'s {role} {holder}";
        string activity = $"{holder} sketches bridges.";
        string later = mode == "separate" ? first + " " + activity : $"{source}'s {role} {activity}";
        if (mode == "denied") later = $"{source}'s {role} {holder} never sketches bridges.";
        bool shortQuotes = mode is "shared" or "separate" or "closed" or "foreign";
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT2M'), b.timestamp=datetime()-duration('PT1M')
            """));
        object actor = new { op = "add", kind = "entity", text = holder + " (PERSON)", quote = holder };
        object claim = new { op = "add", kind = "fact", text = $"{source} | {role} | {holder}", quote = shortQuotes ? relationship : later };
        object action = new { op = "add", kind = "fact", text = $"{holder} | sketches | bridges", quote = shortQuotes ? activity : later };
        object[] ops = roleFirst ? [actor, claim, action] : [actor, action, claim];
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.PreserveRepeatedRoles = true;
            }));
        await using var scope = host.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = source, Type = "PERSON" }, new() { Name = holder, Type = "PERSON" }],
            Facts = [new() { Subject = source, Predicate = role, Object = holder, SourceQuoteStart = 0, SourceQuoteEnd = first.Length }]
        }, messageId: "turn-1", content: first);
        var store = services.GetRequiredService<IFactRepository>();
        var original = (await store.FindByTripleAsync(source, role, holder, Scope))!;
        var target = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(holder)).EntityId;
        if (mode == "closed") await store.InvalidateAsync(original.FactId, Scope);

        var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = later, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var extraction = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
        extraction.FilteredFacts.Should().HaveCount(2);
        var proposed = extraction.IdentityPlans.Single(p => p.Decision.Observation.Name == holder).Decision;
        proposed.Status.Should().Be(IdentityDecisionKind.Pending);
        (extraction.RawEntities.Count, extraction.IdentityPlans.Count,
            extraction.IdentityPlans.Any(p => p.Decision.Observation.Name == source &&
                p.Decision.Status == IdentityDecisionKind.Confirmed), extraction.UnresolvedMentions.Count)
            .Should().Be((2, 2, true, 0));
        var stage = services.GetRequiredService<IPersistenceStage>();
        if (mode == "foreign")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'})
                CREATE (:Conversation {id:'elsewhere', user_id:'someone-else'})-[:HAS_MESSAGE]->(m)
                """));
        var failure = await Record.ExceptionAsync(() => stage.PersistAsync(extraction, Scope.OwnerId));
        var fact = await store.FindByTripleAsync(holder, "sketches", "bridges", Scope);
        var kept = (await store.GetByIdAsync(original.FactId))!;
        var pending = (await StoredDecisions()).SingleOrDefault(d => d.DecisionId == proposed.DecisionId);
        bool originalKept = kept.SourceMessageIds.SequenceEqual(["turn-1"]) &&
            await Count("(:Fact {subject:'Mina Trent', mention_count:1})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})") == 2;
        bool boundToOriginal = fact is not null &&
            (await store.GetPersonDetailsAsync([target], [], 8, Scope)).Any(f => f.FactId == fact.FactId);
        bool disputed = await Count("(:IdentityRelationshipObservation)") == 1;
        if (mode == "vocabulary")
        {
            (kept.SourceMessageIds.SequenceEqual(["turn-1"]),
                await Count("(:Fact {subject:'Mina Trent'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})"),
                await Count("(:Fact {subject:'Mina Trent', mention_count:1})")).Should().Be((true, 2L, 1L));
        }
        if (mode is "closed" or "separate" or "foreign" or "denied")
        {
            (failure is MemoryIngestionException, originalKept, fact is null, pending is null, disputed)
                .Should().Be((true, true, true, true, false));
            return;
        }
        (failure is null, originalKept, fact is not null, pending?.Status == IdentityDecisionKind.Pending, boundToOriginal, disputed)
            .Should().Be((true, true, true, true, false, true));
        int from = shortQuotes ? later.IndexOf(holder, StringComparison.Ordinal) : 0;
        fact!.SourceMessageIds.Should().Equal("turn-2");
        SourceQuoteMetadata.MatchesRange(fact.Metadata, from, later.Length).Should().BeTrue();
        kept.Confidence.Should().Be(original.Confidence);

        var replay = await stage.PersistAsync(extraction, Scope.OwnerId);
        replay.FactCount.Should().Be(1);
        var claimId = replay.Outcomes.Single(o => o.Kind == MemoryItemKind.Relationship).PersistedId!;
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var saved = (await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId))!;
        saved.TargetDecisionId.Should().Be(proposed.DecisionId);
        saved.CompetingRole!.Version.Should().Be(shortQuotes ? 2 : 1);
        saved.CompetingRole.QuoteEnd.Should().Be(shortQuotes ? relationship.Length : later.Length);
        saved.CompetingRole.ActionQuoteStart.Should().Be(shortQuotes ? from : null);
        saved.CompetingRole.ActionQuoteEnd.Should().Be(shortQuotes ? later.Length : null);
        (await decisions.GetRelationshipObservationAsync(claimId, "another-owner")).Should().BeNull();
        (await Count("(:Fact {predicate:'sketches', mention_count:1})")).Should().Be(1);
        (await Count("(:IdentityRelationshipObservation)")).Should().Be(1);

        // A changed range, including replacing a short quote by the whole
        // statement, is a different claim. It cannot reuse a stored receipt.
        ExtractedFact Alter(ExtractedFact f) => f.Predicate == role
            ? f with { SourceQuoteEnd = shortQuotes ? later.Length : relationship.Length }
            : f with { SourceQuoteStart = shortQuotes ? 0 : later.IndexOf(holder, StringComparison.Ordinal) };
        var changed = extraction with { RawFacts = extraction.RawFacts.Select(Alter).ToArray(),
            FilteredFacts = extraction.FilteredFacts.Select(Alter).ToArray() };
        Func<Task> mismatch = () => stage.PersistAsync(changed, Scope.OwnerId);
        await mismatch.Should().ThrowAsync<MemoryIngestionException>();

        async Task Withheld()
        {
            await using var read = host.CreateAsyncScope();
            foreach (string who in new[] { holder, $"{source}'s {role}" })
            {
                string query = $"What does {who} sketch?";
                var answer = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId!, SessionId = "another", Question = query, Query = query, QueryEmbedding = [],
                    Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                        IncludeRelatedActivities = true, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                        MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 3,
                        MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
                });
                answer.Context.RelevantFacts.Items.Should().BeEmpty();
            }
        }
        await Withheld();
        if (roleFirst)
        {
            var owners = services.GetRequiredService<IMemoryOwnerDataService>();
            var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync(Scope.OwnerId!)))!;
            if (shortQuotes)
            {
                var state = file.IdentityState!;
                var node = state.Nodes.Single(n => n.Key == claimId);
                var props = node.Properties.ToDictionary();
                var payload = props["identity_record_json"];
                var record = IdentityRelationshipPayload.Decode(payload.Text!);
                props["identity_record_json"] = payload with
                {
                    Text = IdentityRelationshipPayload.Encode(record with
                    {
                        CompetingRole = record.CompetingRole! with { ActionQuoteStart = from + 1 }
                    })
                };
                var altered = file with { IdentityState = state with
                {
                    Nodes = state.Nodes.Select(n => n.Key == claimId ? n with { Properties = props } : n).ToArray()
                } };
                Func<Task> import = () => owners.ImportAsync(altered, "copy-owner");
                await import.Should().ThrowAsync<ArgumentException>();
            }
            var imported = await owners.ImportAsync(file, "copy-owner");
            var copy = await decisions.GetRelationshipObservationAsync(imported.Ids[claimId], "copy-owner");
            copy!.CompetingRole.Should().Be(saved.CompetingRole with { FactId = imported.Ids[original.FactId] });
            copy.SourceMessageIds.Should().NotContain("turn-2");
            await owners.EraseAsync("copy-owner");
            (await decisions.GetRelationshipObservationAsync(imported.Ids[claimId], "copy-owner")).Should().BeNull();
        }
        else
        {
            var review = await decisions.ReviewAsync(new()
            {
                DecisionId = proposed.DecisionId, OperationId = "distinct", ExpectedVersion = pending!.Version,
                Action = IdentityReviewAction.Reject, CandidateEntityId = target,
                Actor = "fixture:owner", Reason = "Separate holders"
            }, Scope.OwnerId);
            pending.PendingEntityIds.Should().Contain(target);
            var remaining = pending.PendingEntityIds.Where(candidate => candidate != target).ToArray();
            review.CurrentDecision.PendingEntityIds.Should().BeEquivalentTo(remaining);
            review.CurrentDecision.Status.Should().Be(remaining.Length == 0 ? IdentityDecisionKind.New : IdentityDecisionKind.Pending);
            review.CurrentDecision.ConfirmedEntityId.Should().BeNull();
            (await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId))!.EndedAtUtc.Should().BeNull();
            await Withheld();
        }
        if (roleFirst)
        {
            var replacement = await store.UpsertAsync(new Fact
            {
                OwnerId = Scope.OwnerId, Subject = holder, Predicate = "sketches", Object = "towers",
                FactId = "replacement", Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
            (await store.SupersedeAsync(fact.FactId, replacement.FactId, FactClosureReason.Correction, null, Scope))
                .Should().BeTrue();
        }
        else (await store.InvalidateAsync(fact.FactId, Scope)).Should().BeTrue();
        Func<Task> stale = () => stage.PersistAsync(extraction, Scope.OwnerId);
        await stale.Should().ThrowAsync<MemoryIngestionException>();
        (await store.GetByIdAsync(fact.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        (await store.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
        await Withheld();
    }
}
