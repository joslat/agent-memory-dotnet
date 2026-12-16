using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("possessive", true)]
    [InlineData("possessive", false)]
    [InlineData("deleted/possessive", true)]
    [InlineData("deleted/possessive", false)]
    [InlineData("deleted/overlap", true)]
    [InlineData("deleted/overlap", false)]
    [InlineData("overlap", true)]
    [InlineData("overlap", false)]
    [InlineData("overlap-apposition", true)]
    [InlineData("overlap-apposition", false)]
    [InlineData("with-history/overlap", true)]
    [InlineData("with-history/overlap", false)]
    [InlineData("citation-overlap-shift", true)]
    [InlineData("citation-overlap-gap", false)]
    [InlineData("citation-overlap-short", true)]
    [InlineData("citation-overlap-negated", false)]
    [InlineData("citation-overlap-second", true)]
    [InlineData("citation-overlap-namesake", false)]
    [InlineData("citation-overlap-extra", true)]
    [InlineData("with-history/possessive", true)]
    [InlineData("with-history/possessive", false)]
    [InlineData("intro-of/possessive", true)]
    [InlineData("intro-of/possessive", false)]
    [InlineData("intro-parentheses/overlap", true)]
    [InlineData("intro-parentheses/overlap", false)]
    [InlineData("intro-front/overlap-apposition", true)]
    [InlineData("intro-front/overlap-apposition", false)]
    [InlineData("with-history/pending-claim", false)]
    [InlineData("appositive", true)]
    [InlineData("appositive", false)]
    [InlineData("coordinated", true)]
    [InlineData("coordinated", false)]
    [InlineData("parentheses", true)]
    [InlineData("parentheses", false)]
    [InlineData("different-holder", true)]
    [InlineData("different-holder", false)]
    [InlineData("pending-claim", true)]
    [InlineData("pending-claim", false)]
    [InlineData("pending-claim-revoked", true)]
    [InlineData("pending-claim-revoked", false)]
    [InlineData("pending-claim-forgotten", true)]
    [InlineData("pending-claim-withdrawn", false)]
    [InlineData("pending-claim-action-conflict", true)]
    [InlineData("pending-claim-closed", false)]
    [InlineData("disabled", false)]
    [InlineData("no-introduction", true)]
    [InlineData("edited", true)]
    [InlineData("no-quote", false)]
    [InlineData("foreign", false)]
    [InlineData("reversed", false)]
    [InlineData("other-holder", true)]
    [InlineData("withdrawn", true)]
    [InlineData("existing-activity", false)]
    [InlineData("partial", false)]
    [InlineData("partial", true)]
    [InlineData("citation-role-missing", true)]
    [InlineData("citation-role-missing", false)]
    [InlineData("citation-role-shifted", true)]
    [InlineData("citation-role-shifted", false)]
    [InlineData("citation-action-missing", true)]
    [InlineData("citation-action-missing", false)]
    [InlineData("citation-action-short", true)]
    [InlineData("citation-action-short", false)]
    [InlineData("citation-action-shifted", true)]
    [InlineData("citation-action-shifted", false)]
    [InlineData("partial-first", true)]
    [InlineData("partial-disabled", false)]
    [InlineData("time-bounded", true)]
    public async Task Repeated_relationship_requires_an_independent_introduction_and_preserves_its_evidence(
        string mode, bool roleFirst)
    {
        bool deleted = mode.StartsWith("deleted/", StringComparison.Ordinal);
        if (deleted) mode = mode["deleted/".Length..];
        bool withHistory = mode.StartsWith("with-history/", StringComparison.Ordinal);
        if (withHistory) mode = mode["with-history/".Length..];
        string? intro = null;
        if (mode.StartsWith("intro-", StringComparison.Ordinal))
        {
            var parts = mode.Split('/');
            intro = parts[0];
            mode = parts[1];
        }
        bool partialControl = mode is "partial-first" or "partial-disabled";
        if (partialControl) mode = mode == "partial-first" ? "no-introduction" : "disabled";
        bool split = mode.Contains("overlap", StringComparison.Ordinal);
        bool eligible = mode is "possessive" or "appositive" or "coordinated" or "parentheses" or "overlap" or "overlap-apposition";
        string first = intro switch
        {
            "intro-of" => "Pat Dale, the cousin of Bea Wells, carves masks.",
            "intro-parentheses" => "Bea Wells’s cousin (Pat Dale) carves masks.",
            "intro-front" => "As the cousin of Bea Wells, Pat Dale carves masks.",
            _ when mode == "no-introduction" => "Pat Dale carves masks.",
            _ => "Bea Wells's cousin is Pat Dale. Pat Dale carves masks."
        };
        string later = mode switch
        {
            "appositive" => "Pat Dale, Bea Wells's cousin, repairs clocks.",
            "coordinated" => "Pat Dale is the cousin of Bea Wells and repairs clocks.",
            "parentheses" => "Pat Dale (the cousin of Bea Wells) repairs clocks.",
            "overlap-apposition" => "Bea Wells’s cousin, Pat Dale, repairs clocks.",
            "citation-overlap-negated" => "Bea Wells's cousin Pat Dale never repairs clocks.",
            "citation-overlap-second" => "Bea Wells's cousin is Pat Dale. Pat Dale repairs clocks.",
            "citation-overlap-namesake" => "Bea Wells's other cousin Pat Dale repairs clocks.",
            "citation-overlap-extra" => "Bea Wells's cousin Pat Dale repairs clocks. That is false.",
            "different-holder" => "Another Pat Dale (Bea Wells's cousin) repairs clocks.",
            _ when mode.StartsWith("pending-claim", StringComparison.Ordinal) => "Another Pat Dale (Bea Wells's cousin) repairs clocks.",
            _ => "Bea Wells's cousin Pat Dale repairs clocks."
        };
        await StoreTwoTurns(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'}), (prior:Message {id:'source'})
            SET prior.role='user', prior.timestamp=datetime()-duration('PT3M')
            SET a.role='user', b.role='user', a.timestamp=datetime()-duration('PT2M'), b.timestamp=datetime()-duration('PT1M')
            """));
        object actor = new { op = "add", kind = "entity", text = "Pat Dale (PERSON)", quote = "Pat Dale" };
        int roleStop = split ? later.IndexOf("Pat Dale", StringComparison.Ordinal) + "Pat Dale".Length : later.Length;
        int activityStart = split ? later.LastIndexOf("Pat Dale", StringComparison.Ordinal) : 0;
        object role = new { op = "add", kind = "fact", text = "Bea Wells | cousin | Pat Dale", quote = later[..roleStop] };
        object action = new { op = "add", kind = "fact", text = "Pat Dale | repairs | clocks", quote = later[activityStart..] };
        object[] ops = roleFirst ? [actor, role, action] : [actor, action, role];
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.Arg<string>().StartsWith("Pat Dale", StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            vectors: vectors, configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.ConfirmPeopleByPriorFact = true;
                o.PreserveRepeatedRoles = mode is not ("disabled" or "different-holder");
            }));
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var activity = new ExtractedFact { Subject = "Pat Dale", Predicate = "carves", Object = "masks",
            SourceQuoteStart = 0, SourceQuoteEnd = first.Length };
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Bea Wells", Type = "PERSON" }, new() { Name = "Pat Dale", Type = "PERSON" }],
            Facts = mode == "no-introduction" ? [activity] :
                [new() { Subject = "Bea Wells", Predicate = "cousin", Object = "Pat Dale",
                    SourceQuoteStart = 0, SourceQuoteEnd = first.Length }, activity]
        }, messageId: "turn-1", content: first);
        var store = services.GetRequiredService<IFactRepository>();
        var id = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains("Pat Dale")).EntityId;
        var original = await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope);
        var turn = new Message { MessageId = "turn-2", ConversationId = "conversation", SessionId = "scenario",
            Role = "user", Content = later, TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var extractor = services.GetRequiredService<IExtractionStage>();
        var extraction = withHistory ? await extractor.ExtractWithContextAsync(new()
        {
            Targets = [turn], Context = [turn with { MessageId = "turn-1", Content = first,
                TimestampUtc = turn.TimestampUtc.AddMinutes(-1) }]
        }, ExtractionTypes.All, Scope) : await extractor.ExtractAsync([turn], ExtractionTypes.All, Scope);
        extraction.SourceMessageIds.Should().Equal("turn-2");
        var proposed = extraction.IdentityPlans.Single(p => p.Decision.Observation.Name == "Pat Dale").Decision;
        proposed.Status.Should().Be(IdentityDecisionKind.Pending);
        proposed.PendingEntityIds.Should().Contain(id);
        if (withHistory)
        {
            var otherCandidate = extraction.IdentityPlans.Single(p => p.Decision == proposed)
                .ExpectedCandidates.Single(c => c.Entity.Name == "Bea Wells");
            otherCandidate.Signals.ContextRooted.Should().BeTrue();
            proposed.PendingEntityIds.Should().BeEquivalentTo([id, otherCandidate.Entity.EntityId]);
        }
        var source = extraction.IdentityPlans.Single(p => p.Decision.Observation.Name == "Bea Wells").Decision;
        source.Status.Should().Be(IdentityDecisionKind.Confirmed);
        source.Diagnostics.Should().Contain("writer_reference_implied");
        extraction.FilteredFacts.Should().HaveCount(2);
        if (split)
        {
            var observedRole = extraction.FilteredFacts.Single(f => f.Predicate == "cousin");
            var observedDetail = extraction.FilteredFacts.Single(f => f.Predicate == "repairs");
            (observedRole.SourceQuoteStart, observedRole.SourceQuoteEnd).Should().Be((0, roleStop));
            (observedDetail.SourceQuoteStart, observedDetail.SourceQuoteEnd).Should().Be((activityStart, later.Length));
        }
        else if (eligible)
            RepeatedRole.Find(extraction, new PreparedEmbeddings(new Dictionary<string, Entity>(),
                extraction.FilteredFacts.Select(f => new PreparedFact(f, [])).ToList(), [], []),
                Scope.OwnerId!, 16384).Should().NotBeNull();
        ExtractedFact Change(ExtractedFact f) => f.Predicate != "cousin" ? mode switch
        {
            "citation-action-missing" => f with { SourceQuoteStart = null, SourceQuoteEnd = null },
            "citation-action-short" => f with { SourceQuoteEnd = later.Length - 1 },
            "citation-action-shifted" => f with { SourceQuoteStart = 1 },
            "citation-overlap-shift" => f with { SourceQuoteStart = activityStart + 1 },
            "citation-overlap-gap" => f with { SourceQuoteStart = roleStop + 1 },
            _ => f
        } : mode switch
        {
            "reversed" => f with { Subject = f.Object, Object = f.Subject },
            "other-holder" => f with { Object = "Jay King" },
            "citation-role-missing" => f with { SourceQuoteStart = null, SourceQuoteEnd = null },
            "citation-role-shifted" => f with { SourceQuoteStart = 1 },
            "citation-overlap-short" => f with { SourceQuoteEnd = roleStop - 1 },
            _ when partialControl => f with { SourceQuoteEnd = 9 },
            "partial" => f with { SourceQuoteEnd = 9 },
            "time-bounded" => f with { ValidFrom = DateTimeOffset.UtcNow.AddDays(-1) },
            _ => f
        };
        extraction = extraction with { RawFacts = extraction.RawFacts.Select(Change).ToArray(),
            FilteredFacts = extraction.FilteredFacts.Select(Change).ToArray() };
        if (mode is "withdrawn" or "pending-claim-closed")
            (await store.InvalidateAsync(original!.FactId, Scope)).Should().BeTrue();
        if (mode is "foreign" or "edited" or "no-quote")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-1'}), (f:Fact {id:$id})
                SET m.content = CASE WHEN $mode='edited' THEN 'Removed' ELSE m.content END,
                    f.metadata = CASE WHEN $mode='no-quote' THEN '{}' ELSE f.metadata END
                FOREACH (n IN CASE WHEN $mode='foreign' THEN [1] ELSE [] END |
                    CREATE (:Conversation {id:'elsewhere', user_id:'elsewhere'})-[:HAS_MESSAGE]->(m))
                """, new { mode, id = original!.FactId }));

        var stage = services.GetRequiredService<IPersistenceStage>();
        if (mode == "partial" || mode.StartsWith("citation-", StringComparison.Ordinal))
        {
            var failure = await Xunit.Record.ExceptionAsync(() => stage.PersistAsync(extraction, Scope.OwnerId));
            var unchanged = (await store.GetByIdAsync(original!.FactId))!;
            unchanged.SourceMessageIds.Should().Equal("turn-1");
            failure.Should().BeOfType<MemoryIngestionException>();
            (await StoredDecisions()).Should().HaveCount(2);
            unchanged.Confidence.Should().Be(original.Confidence);
            (await Count("(:Fact {predicate:'cousin', mention_count:1})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})"))
                .Should().Be(2);
            (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope)).Should().BeNull();
            (await Count("(:IdentityRelationshipObservation)")).Should().Be(0);
            return;
        }
        if (mode is "withdrawn" or "existing-activity" or "pending-claim-closed" or "pending-claim-action-conflict")
        {
            if (mode is "existing-activity" or "pending-claim-action-conflict")
                await store.UpsertAsync(original! with { FactId = "earlier", Subject = "Pat Dale", Predicate = "repairs",
                    Object = "clocks", SourceMessageIds = ["source"] });
            Func<Task> unsafeWrite = () => stage.PersistAsync(extraction, Scope.OwnerId);
            await unsafeWrite.Should().ThrowAsync<MemoryIngestionException>();
            (await StoredDecisions()).Should().HaveCount(2);
            var preserved = (await store.GetByIdAsync(original!.FactId))!;
            preserved.SourceMessageIds.Should().Equal("turn-1");
            if (mode is "withdrawn" or "pending-claim-closed") preserved.InvalidatedAtUtc.Should().NotBeNull();
            else (await store.GetByIdAsync("earlier"))!.SourceMessageIds.Should().Equal("source");
            (await Count("(:IdentityRelationshipObservation)")).Should().Be(0);
            return;
        }
        var result = await stage.PersistAsync(extraction, Scope.OwnerId);
        await using var read = host.CreateAsyncScope();
        bool competing = mode is "edited" or "no-quote" or "foreign" || mode.StartsWith("pending-claim", StringComparison.Ordinal);
        result.FactCount.Should().Be(competing ? 1 : 2);
        result.RelationshipCount.Should().Be(competing ? 1 : 0);
        if (partialControl)
            (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!.SourceMessageIds.Should().Equal("turn-2");
        var stored = (await StoredDecisions()).Single(d => d.DecisionId == proposed.DecisionId);
        stored.ConfirmedEntityId.Should().Be(eligible ? id : null);
        var current = (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!;
        (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Any(f => f.FactId == current.FactId).Should().Be(eligible);
        if (!eligible)
        {
            stored.Status.Should().Be(IdentityDecisionKind.Pending);
            if (competing)
            {
                var preserved = (await store.GetByIdAsync(original!.FactId))!;
                preserved.SourceMessageIds.Should().Equal("turn-1");
                preserved.Confidence.Should().Be(original.Confidence);
                (await Count("(:Fact {predicate:'cousin', mention_count:1})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})"))
                    .Should().Be(2);
                var claimId = result.Outcomes.Single(o => o.Kind == MemoryItemKind.Relationship).PersistedId!;
                var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
                var claim = await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId);
                claim!.SourceMessageIds.Should().Equal("turn-2");
                claim.SourceDecisionId.Should().Be(source.DecisionId);
                claim.TargetDecisionId.Should().Be(stored.DecisionId);
                claim.Observation.RelationshipType.Should().Be("cousin");
                (await decisions.GetRelationshipObservationAsync(claimId, "another-owner")).Should().BeNull();
                var relationships = services.GetRequiredService<IRelationshipRepository>();
                (await relationships.GetByIdAsync(claimId)).Should().BeNull();
                var check = (IRelatedPersonRepository)store;
                (await check.ReadSettledPersonHitsAsync([original.FactId], [current.FactId], Scope.OwnerId!, DateTimeOffset.UtcNow))
                    .Should().BeEmpty();
                var replay = await stage.PersistAsync(extraction, Scope.OwnerId);
                replay.Outcomes.Single(o => o.Kind == MemoryItemKind.Relationship).PersistedId.Should().Be(claimId);
                (await Count("(:Fact {predicate:'repairs', mention_count:1})-[:EXTRACTED_FROM]->(:Message)")).Should().Be(1);
                (await Ask("do")).Should().BeEmpty();
                (await Ask("carve")).Should().BeEmpty();
                (await Ask("repair")).Should().BeEmpty();
                if (mode is "pending-claim-forgotten" or "pending-claim-withdrawn")
                {
                    if (mode == "pending-claim-forgotten")
                        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                            "MATCH (m:Message {id:'turn-2'}) SET m.invalidated_at=datetime()"));
                    else
                        (await store.InvalidateAsync(current.FactId, Scope)).Should().BeTrue();
                    var remaining = await check.ReadSettledPersonHitsAsync([original.FactId], [current.FactId],
                        Scope.OwnerId!, DateTimeOffset.UtcNow);
                    // Withdrawing the activity alone leaves the independent role in dispute.
                    if (mode == "pending-claim-forgotten") remaining.Select(f => f.FactId).Should().Equal(original.FactId);
                    else remaining.Should().BeEmpty();
                    Func<Task> afterWithdrawal = () => stage.PersistAsync(extraction, Scope.OwnerId);
                    await afterWithdrawal.Should().ThrowAsync<MemoryIngestionException>();
                    (await store.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
                    return;
                }
                // The original introduction is independently defective in
                // these cases. No role-based answer can use the second quote
                // in its place or change the first source.
                if (mode is not ("pending-claim" or "pending-claim-revoked")) return;
                var onlyAction = extraction.RawFacts.Single(f => f.Predicate == "repairs");
                Func<Task> shortened = () => stage.PersistAsync(extraction with
                {
                    RawFacts = [onlyAction], FilteredFacts = [onlyAction]
                }, Scope.OwnerId);
                await shortened.Should().ThrowAsync<MemoryIngestionException>();
                if (mode == "pending-claim-revoked")
                {
                    var confirm = new IdentityReviewRequest
                    {
                        DecisionId = stored.DecisionId, OperationId = "mistaken", ExpectedVersion = stored.Version,
                        Action = IdentityReviewAction.Confirm, CandidateEntityId = id,
                        Actor = "fixture:owner", Reason = "Reviewer initially thought the later name meant the first person."
                    };
                    Func<Task> foreign = () => decisions.ReviewAsync(confirm, "another-owner");
                    await foreign.Should().ThrowAsync<InvalidOperationException>();
                    var approved = await decisions.ReviewAsync(confirm, Scope.OwnerId);
                    approved.CurrentDecision.ConfirmedEntityId.Should().Be(id);
                    approved.CurrentDecision.Version.Should().Be(stored.Version + 1);
                    (await decisions.ReviewAsync(confirm, Scope.OwnerId)).AlreadyApplied.Should().BeTrue();
                    await CheckDispute(true);
                    var revoke = confirm with
                    {
                        OperationId = "correct-mistake", ExpectedVersion = approved.CurrentDecision.Version,
                        Action = IdentityReviewAction.Revoke, CandidateEntityId = null,
                        Reason = "The later mention refers to a different person."
                    };
                    Func<Task> staleReview = () => decisions.ReviewAsync(revoke with { ExpectedVersion = stored.Version }, Scope.OwnerId);
                    await staleReview.Should().ThrowAsync<InvalidOperationException>();
                    var revoked = await decisions.ReviewAsync(revoke, Scope.OwnerId);
                    revoked.CurrentDecision.Status.Should().Be(IdentityDecisionKind.New);
                    revoked.CurrentDecision.ConfirmedEntityId.Should().BeNull();
                    revoked.CurrentDecision.Version.Should().Be(stored.Version + 2);
                    (await decisions.ReviewAsync(revoke, Scope.OwnerId)).AlreadyApplied.Should().BeTrue();
                    var replayed = await decisions.ReviewAsync(confirm, Scope.OwnerId);
                    replayed.AlreadyApplied.Should().BeTrue();
                    replayed.CurrentDecision.Version.Should().Be(revoked.CurrentDecision.Version);
                    replayed.AppliedRevision.Version.Should().Be(approved.CurrentDecision.Version);
                    (await decisions.GetHistoryAsync(stored.DecisionId, Scope.OwnerId)).Should().HaveCount(3);
                    await CheckDispute(false);

                    async Task CheckDispute(bool confirmed)
                    {
                        await using var reloaded = host.CreateAsyncScope();
                        var facts = reloaded.ServiceProvider.GetRequiredService<IFactRepository>();
                        var bound = await facts.GetPersonDetailsAsync([id], [], 8, Scope);
                        bound.Any(f => f.Predicate == "carves").Should().BeTrue();
                        bound.Any(f => f.FactId == current.FactId).Should().Be(confirmed);
                        var separate = await facts.GetPersonDetailsAsync([stored.Observation.EntityId], [], 8, Scope);
                        separate.Any(f => f.FactId == current.FactId).Should().Be(!confirmed);
                        (await facts.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
                        (await facts.GetByIdAsync(current.FactId))!.SourceMessageIds.Should().Equal("turn-2");
                        var observed = await reloaded.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>()
                            .GetRelationshipObservationAsync(claimId, Scope.OwnerId);
                        observed!.TargetDecisionId.Should().Be(stored.DecisionId);
                        observed.CompetingRole!.FactId.Should().Be(original.FactId);
                        observed.EndedAtUtc.Should().BeNull();
                        (await relationships.GetByIdAsync(claimId)).Should().BeNull();
                        (await check.ReadSettledPersonHitsAsync([original.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow))
                            .Should().BeEmpty();
                        (await Ask("carve")).Should().BeEmpty();
                        (await Ask("repair")).Should().BeEmpty();
                        (await Ask("do")).Should().BeEmpty();
                    }
                }
                else if (roleFirst)
                {
                    var review = await decisions.ReviewAsync(new()
                    {
                        DecisionId = stored.DecisionId, OperationId = "different-person", ExpectedVersion = stored.Version,
                        Action = IdentityReviewAction.Reject, CandidateEntityId = id,
                        Actor = "fixture:owner", Reason = "These are two different people"
                    }, Scope.OwnerId);
                    review.CurrentDecision.Status.Should().Be(IdentityDecisionKind.New);
                    (await check.ReadSettledPersonHitsAsync([original.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow))
                        .Should().BeEmpty();
                    (await Ask("carve")).Should().BeEmpty();
                    (await relationships.GetByIdAsync(claimId)).Should().BeNull();
                    (await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId))!.TargetDecisionId
                        .Should().Be(stored.DecisionId);
                }
                else
                {
                    var data = services.GetRequiredService<IMemoryOwnerDataService>();
                    var exported = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await data.ExportAsync("pablito")))!;
                    var state = exported.IdentityState!;
                    var missingMarker = exported with { IdentityState = state with
                    {
                        Nodes = state.Nodes.Select(n => n.Key != claimId ? n : n with
                        {
                            Properties = n.Properties.Where(x => x.Key != "identity_role_fact_id").ToDictionary()
                        }).ToArray()
                    } };
                    Func<Task> tampered = () => data.ImportAsync(missingMarker, "copy-owner");
                    await tampered.Should().ThrowAsync<ArgumentException>();
                    var restored = await data.ImportAsync(exported, "copy-owner");
                    var copyId = restored.Ids[claimId];
                    var copied = await decisions.GetRelationshipObservationAsync(copyId, "copy-owner");
                    copied!.CompetingRole!.FactId.Should().Be(restored.Ids[original.FactId]);
                    copied.SourceMessageIds.Should().NotContain("turn-2");
                    copied.SourceDecisionId.Should().Be(restored.Ids[source.DecisionId]);
                    copied.TargetDecisionId.Should().Be(restored.Ids[stored.DecisionId]);
                    (await relationships.GetByIdAsync(copyId)).Should().BeNull();
                    (await Ask("carve", "copy-owner")).Should().BeEmpty();
                    await data.EraseAsync("copy-owner");
                    (await decisions.GetRelationshipObservationAsync(copyId, "copy-owner")).Should().BeNull();
                    (await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId))!.EndedAtUtc.Should().BeNull();
                }
                (await relationships.EndAsync(claimId, DateTimeOffset.UtcNow, MemoryScope.For("another-owner", false))).Should().BeFalse();
                (await relationships.EndAsync(claimId, DateTimeOffset.UtcNow, Scope)).Should().BeTrue();
                (await decisions.GetRelationshipObservationAsync(claimId, Scope.OwnerId))!.EndedAtUtc.Should().NotBeNull();
                (await check.ReadSettledPersonHitsAsync([original.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow))
                    .Select(f => f.FactId).Should().Equal(original.FactId);
                Func<Task> retry = () => stage.PersistAsync(extraction, Scope.OwnerId);
                await retry.Should().ThrowAsync<MemoryIngestionException>();
                return;
            }
            if (mode == "different-holder")
            {
                var contested = (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!;
                contested.SourceMessageIds.Should().Equal("turn-2");
                await using var verifyScope = host.CreateAsyncScope();
                IReadOnlyList<MemoryContextRankedItem> ranks = [];
                string prompt = "";
                async Task<string[]> Ranked(string question, bool verify, int related = 1, int limit = 1, bool chat = false)
                {
                    var result = await verifyScope.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                    {
                        UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "later",
                        Question = question, Query = question, QueryEmbedding = [1, 0, 0, 0],
                        Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                            VerifyRankedPersonActions = verify, ValidTime = ValidTimeMode.Current, IncludeDiagnostics = true,
                            MinSimilarityScore = 0.99, MaxRelatedPersonFacts = related, MaxRelevantMessages = 0, MaxRecentMessages = chat ? 4 : 0,
                            MaxFacts = limit, MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
                    });
                    var section = result.Context.RelevantFacts;
                    prompt = AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(result);
                    ranks = section.RankedItems;
                    section.RankedItems.Select(r => r.ItemId).Should().Equal(section.Items.Select(f => f.FactId));
                    section.RankedItems.Select(r => r.ContextRank).Should().Equal(Enumerable.Range(1, section.Items.Count));
                    return section.Items.Select(f => f.FactId).ToArray();
                }
                const string question = "What does Bea Wells's cousin repair?";
                (await Ranked(question, false)).Should().Equal(contested.FactId);
                (await Ranked(question, true, 0)).Should().Equal(contested.FactId);
                (await Ranked(question, true)).Should().BeEmpty();
                (await Ranked("What does Pat Dale repair?", true)).Should().BeEmpty();
                (await Ranked("What does Amy Cook play?", true)).Should().Equal(contested.FactId);
                var other = await store.UpsertAsync(new()
                {
                    FactId = "other", OwnerId = Scope.OwnerId, Subject = "Amy Cook", Predicate = "plays", Object = "piano",
                    Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0.1f, 0, 0]
                });
                (await Ranked(question, false, limit: 2)).Should().Equal(contested.FactId, other.FactId);
                (await Ranked(question, true, limit: 2)).Should().Equal(other.FactId);
                // The two users of this spelling have different activities.
                // Neither the question's verb nor rank order decides which
                // facts have an open subject decision.
                var previous = (await store.FindByTripleAsync("Pat Dale", "carves", "masks", Scope))!;
                await store.UpsertAsync(current with { Embedding = roleFirst ? [1, .07f, 0, 0] : [1, 0, 0, 0] });
                await store.UpsertAsync(contested with { Embedding = roleFirst ? [1, 0, 0, 0] : [1, .07f, 0, 0] });
                await store.UpsertAsync(previous with { Embedding = [1, .04f, 0, 0] });
                const string direct = "What does Pat Dale paint?";
                var baseline = await Ranked(direct, false, limit: 4);
                var originalRanks = ranks.ToDictionary(r => r.ItemId);
                prompt.Should().Contain("clocks");
                baseline.Should().BeEquivalentTo([contested.FactId, previous.FactId, current.FactId, other.FactId]);
                baseline[0].Should().Be(roleFirst ? contested.FactId : current.FactId);
                (await Ranked("What does Amy Cook play?", true, limit: 4)).Should().Equal(baseline);
                var kept = baseline.Where(f => f == previous.FactId || f == other.FactId).ToArray();
                var named = await Ranked(direct, true, limit: 4);
                prompt.Should().Contain("masks").And.Contain("piano").And.NotContain("clocks");
                named.Should().NotContain(current.FactId);
                foreach (var hit in ranks)
                    hit.Should().Be(originalRanks[hit.ItemId] with { ContextRank = hit.ContextRank });
                var byRole = await Ranked("What does Bea Wells's cousin carve?", true, limit: 4);
                prompt.Should().NotContain("clocks");
                var indirect = await Ranked("I was wondering what the cousin of Bea Wells carves?", true, limit: 4);
                prompt.Should().NotContain("clocks");
                // Verification affects ranked facts. The unedited conversation
                // remains a separate source of the original statement.
                (await Ranked(direct, true, limit: 4, chat: true)).Should().Equal(kept);
                prompt.Should().Contain(later);
                using var checks = new FluentAssertions.Execution.AssertionScope();
                named.Should().Equal(kept);
                byRole.Should().NotContain(current.FactId).And.Contain(other.FactId);
                indirect.Should().NotContain(current.FactId).And.Contain(other.FactId);
            }
            if (mode == "disabled")
                (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!.SourceMessageIds.Should().Equal("turn-2");
            return;
        }

        async Task CheckSupport()
        {
            var primary = (await store.FindByTripleAsync("Bea Wells", "cousin", "Pat Dale", Scope))!;
            primary.FactId.Should().Be(original!.FactId);
            primary.SourceMessageIds.Should().Equal("turn-1");
            primary.Confidence.Should().Be(original.Confidence);
            JsonSerializer.Serialize(primary.Metadata).Should().Be(JsonSerializer.Serialize(original.Metadata));
            (await Count("(:Fact {predicate:'cousin', mention_count:1, owner_id:'pablito'})-[:EXTRACTED_FROM]->(:Message)")).Should().Be(1);
            (await Count("(:Fact {predicate:'repairs', mention_count:1, owner_id:'pablito'})-[:EXTRACTED_FROM]->(:Message)")).Should().Be(1);
            var decisions = await StoredDecisions();
            decisions.Should().HaveCount(4);
            var saved = decisions.Single(d => d.DecisionId == proposed.DecisionId);
            saved.ContextualEvidence!.Citations.Select(q => q.SourceId).Should().Equal("turn-2", "turn-1");
            using var receipt = JsonDocument.Parse(saved.EvidenceJson);
            var proof = receipt.RootElement.GetProperty("priorAction").GetProperty("Reassertion");
            proof.GetProperty("SourceDecisionId").GetString().Should().Be(source.DecisionId);
            proof.GetProperty("MessageId").GetString().Should().Be("turn-2");
            proof.GetProperty("QuoteEnd").GetInt32().Should().Be(roleStop);
            proof.GetProperty("Version").GetInt32().Should().Be(split ? 2 : 1);
            if (split)
            {
                proof.GetProperty("ActionQuoteStart").GetInt32().Should().Be(activityStart);
                proof.GetProperty("ActionQuoteEnd").GetInt32().Should().Be(later.Length);
                var live = (await store.GetByIdAsync(current.FactId))!;
                using var metadata = JsonDocument.Parse(JsonSerializer.Serialize(live.Metadata));
                metadata.RootElement.GetProperty("source_quote_start").GetInt32().Should().Be(activityStart);
                metadata.RootElement.GetProperty("source_quote_end").GetInt32().Should().Be(later.Length);
            }
            else proof.TryGetProperty("ActionQuoteStart", out _).Should().BeFalse();
            var bindings = await fixture.TransactionRunner.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync("""
                    MATCH (:Fact {id:$id})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)
                    RETURN b.identity_source_ids AS sources
                    """, new { id = original.FactId });
                return (await cursor.ToListAsync()).Select(r => ValueExtensions.As<List<string>>(r["sources"])).ToList();
            });
            bindings.Should().HaveCount(2).And.OnlyContain(s => s.Count == 1 && s[0] == "turn-1");
        }
        await CheckSupport();
        (await stage.PersistAsync(extraction, Scope.OwnerId)).FactCount.Should().Be(2);
        await CheckSupport();
        if (deleted)
        {
            if (!roleFirst)
            {
                // Upgrade a real receipt with the v7 shape before deletion.
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (v:IdentityDecisionRevision {identity_reassertion_root_id:'turn-2'})
                    REMOVE v.identity_reassertion_root_id
                    """));
                var migration = await EmbeddedMigrationScripts.Shipped.ReadAsync(
                    "ext/identity-evidence/0008_repeated_role_receipts.cypher", default);
                foreach (var statement in MigrationRunner.ParseStatements(migration))
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(statement));
            }
            (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
            (await store.GetByIdAsync(current.FactId)).Should().BeNull();
            Func<Task> replay = () => stage.PersistAsync(extraction, Scope.OwnerId);
            await replay.Should().ThrowAsync<MemoryIngestionException>();

            // The writer can drop the relationship and its implied source on a
            // later extraction. This is a new plan over the same stored message.
            object[] shorter = [actor, action];
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops = shorter }))));
            var retry = await extractor.ExtractAsync([turn], ExtractionTypes.All, Scope);
            retry.FilteredFacts.Select(f => f.Predicate).Should().Equal("repairs");
            Func<Task> writeAgain = () => stage.PersistAsync(retry, Scope.OwnerId);
            var failure = await Record.ExceptionAsync(writeAgain);
            var recovered = await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope);
            var activities = await Count("(:Fact {predicate:'repairs', owner_id:'pablito'})");
            using var checks = new FluentAssertions.Execution.AssertionScope();
            (failure is MemoryIngestionException, recovered is null, activities).Should().Be((true, true, 0));
            (await store.GetByIdAsync(original!.FactId))!.SourceMessageIds.Should().Equal("turn-1");
            (await Count("(:Fact {predicate:'cousin', mention_count:1})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding {identity_source_ids:['turn-1']})"))
                .Should().Be(2);
            (await StoredDecisions()).Should().HaveCount(4);
            (await Count("(:IdentityDecisionRevision {identity_reassertion_root_id:'turn-2', identity_revision:1, owner_id:'pablito'})"))
                .Should().Be(1);

            var factsOnly = new[] { action };
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops = factsOnly }))));
            var bare = await extractor.ExtractAsync([turn], ExtractionTypes.All, Scope);
            bare.FilteredFacts.Select(f => f.Predicate).Should().Equal("repairs");
            Func<Task> onlyActivity = () => stage.PersistAsync(bare, Scope.OwnerId);
            await onlyActivity.Should().ThrowAsync<MemoryIngestionException>();
            (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope)).Should().BeNull();

            // Same text is a new assertion when the message changes. A
            // different owner's receipt for that ID must never be decoded.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', conversation_id:'conversation',
                    session_id:'scenario', role:'user', timestamp:datetime()-duration('PT10S'), content:$later})
                CREATE (:IdentityDecisionRevision {id:'foreign', owner_id:'other-owner', owner_scope:'owned:other-owner',
                    identity_reassertion_root_id:'turn-3', identity_revision:1, identity_record_json:'bad'})
                """, new { later }));
            client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
                .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops }))));
            var fresh = await extractor.ExtractAsync([turn with { MessageId = "turn-3", TimestampUtc = DateTimeOffset.UtcNow.AddSeconds(-10) }],
                ExtractionTypes.All, Scope);
            (await stage.PersistAsync(fresh, Scope.OwnerId)).FactCount.Should().Be(2);
            (await store.FindByTripleAsync("Pat Dale", "repairs", "clocks", Scope))!.SourceMessageIds.Should().Equal("turn-3");
            (await store.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
            return;
        }
        if (mode == "coordinated")
        {
            var detail = extraction.RawFacts.Single(f => f.Predicate == "repairs");
            var shortened = extraction with { RawFacts = [detail], FilteredFacts = [detail] };
            if (!roleFirst)
            {
                var renamed = proposed with { DecisionId = proposed.DecisionId + "2",
                    ObservationKey = proposed.ObservationKey + "2",
                    Observation = proposed.Observation with { EntityId = proposed.Observation.EntityId + "2", Description = "A description" } };
                shortened = shortened with { IdentityPlans = extraction.IdentityPlans.Select(p =>
                    p.Decision == proposed ? p with { Decision = renamed } : p).ToArray() };
            }
            Func<Task> replay = () => stage.PersistAsync(shortened, Scope.OwnerId);
            await replay.Should().ThrowAsync<MemoryIngestionException>();
            await CheckSupport();
        }
        if (mode == "possessive" && roleFirst)
        {
            var extra = new ExtractedFact { Subject = "Sky", Predicate = "has", Object = "clouds" };
            var changed = extraction with { RawFacts = [.. extraction.RawFacts, extra],
                FilteredFacts = [.. extraction.FilteredFacts, extra] };
            Func<Task> replay = () => stage.PersistAsync(changed, Scope.OwnerId);
            await replay.Should().ThrowAsync<MemoryIngestionException>();
            (await store.FindByTripleAsync("Sky", "has", "clouds", Scope)).Should().BeNull();
            await CheckSupport();
        }
        async Task<string[]> Ask(string verb, string owner = "pablito")
        {
            string question = $"What does Bea Wells's cousin {verb}?";
            var answer = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = owner, SessionId = "another", Question = question, Query = question, QueryEmbedding = [],
                Options = new RecallOptions { Scope = MemoryScope.For(owner, false), PersonDetails = true, PersonActionOnly = true,
                    IncludeRelatedActivities = true, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                    MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 3,
                    MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
            });
            return answer.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
        }
        (await Ask("do")).Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
        (await Ask("repair")).Should().Equal("Pat Dale", "clocks");
        (await Ask("carve")).Should().Equal("Pat Dale", "masks");
        var roles = (IRelatedPersonRepository)store;
        var supported = (await roles.ReadSettledPersonHitsAsync([original!.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow)).Single();
        RelatedPersonRoute.SameEvidence(original, supported).Should().BeTrue();
        (await roles.ReadSettledPersonHitsAsync([original.FactId], [], "another-owner", DateTimeOffset.UtcNow)).Should().BeEmpty();
        if (split)
        {
            var ranked = await roles.ReadSettledPersonHitsAsync([original.FactId], [current.FactId],
                Scope.OwnerId!, DateTimeOffset.UtcNow);
            ranked.Select(f => f.FactId).Should().BeEquivalentTo([original.FactId, current.FactId]);
            // Start with just the return in semantic search. It must keep its
            // rank while the independent read supplies the two missing facts.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (f:Fact {id:$id}) SET f.embedding=[0.0,0.0,1.0,0.0]", new { id = current.FactId }));
            async Task<RecallResult> FromSearch(bool connect)
            {
                const string question = "What does Bea Wells's cousin do?";
                return await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId, SessionId = "ranked", Question = question, Query = question, QueryEmbedding = [0, 0, 1, 0],
                    Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                        IncludeRelatedActivities = connect, VerifyRankedPersonActions = true, ValidTime = ValidTimeMode.Current,
                        MaxRelatedPersonFacts = 2, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 3,
                        MinSimilarityScore = 0.99, MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0,
                        EventDetails = false, IncludeDiagnostics = true }
                });
            }
            var search = (await FromSearch(false)).Context.RelevantFacts;
            search.Items.Select(f => f.FactId).Should().Equal(current.FactId);
            var connected = await FromSearch(true);
            connected.Context.RelevantFacts.Items.Select(f => f.Object).Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
            connected.Context.RelevantFacts.RankedItems.First().Should().Be(search.RankedItems.Single());
            AgentMemory.Core.Services.MemoryContextFormatter.FormatRecallResult(connected)
                .Should().Contain("cousin").And.Contain("clocks").And.Contain("masks");
            ExtractedFact Whole(ExtractedFact f) => f with { SourceQuoteStart = 0, SourceQuoteEnd = later.Length };
            Func<Task> changedRetry = () => stage.PersistAsync(extraction with
            {
                RawFacts = extraction.RawFacts.Select(Whole).ToArray(),
                FilteredFacts = extraction.FilteredFacts.Select(Whole).ToArray()
            }, Scope.OwnerId);
            await changedRetry.Should().ThrowAsync<MemoryIngestionException>();
            await CheckSupport();
            if (!roleFirst && !withHistory)
            {
                // A citation can drift without changing the message or fact ID.
                var previous = await fixture.TransactionRunner.WriteAsync(async runner =>
                {
                    var cursor = await runner.RunAsync("""
                        MATCH (f:Fact {id:$id}) WITH f, f.metadata AS before
                        SET f.metadata=$changed RETURN before
                        """, new { id = current.FactId, changed = JsonSerializer.Serialize(new
                            { source_quote_start = 0, source_quote_end = later.Length }) });
                    return ValueExtensions.As<string>((await cursor.SingleAsync())["before"]);
                });
                (await Ask("do")).Should().BeEmpty();
                Func<Task> retry = () => stage.PersistAsync(extraction, Scope.OwnerId);
                await retry.Should().ThrowAsync<MemoryIngestionException>();
                (await roles.ReadSettledPersonHitsAsync([original.FactId], [current.FactId], Scope.OwnerId!, DateTimeOffset.UtcNow))
                    .Select(f => f.FactId).Should().Equal(original.FactId);
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                    "MATCH (f:Fact {id:$id}) SET f.metadata=$previous", new { id = current.FactId, previous }));
                (await Ask("do")).Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
            }
        }
        if ((mode == "parentheses" || split) && roleFirst)
        {
            var owners = services.GetRequiredService<IMemoryOwnerDataService>();
            var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync("pablito")))!;
            var imported = await owners.ImportAsync(file, "copy-owner");
            var copy = await services.GetRequiredService<IIdentityDecisionRepository>()
                .GetAsync(imported.Ids[proposed.DecisionId], "copy-owner");
            using var receipt = JsonDocument.Parse(copy!.EvidenceJson);
            var copied = receipt.RootElement.GetProperty("priorAction").GetProperty("Reassertion");
            copied.GetProperty("SourceDecisionId").GetString().Should().Be(imported.Ids[source.DecisionId]);
            // Exports carry the memory but leave the transcript with the original owner.
            var marker = copy.Context.SourceMessageIds.Single();
            marker.Should().NotBe("turn-2");
            copied.GetProperty("MessageId").GetString().Should().Be(marker);
            var copiedRoot = await fixture.TransactionRunner.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync("""
                    MATCH (:IdentityDecision {id:$id, owner_id:'copy-owner'})-[:HAS_IDENTITY_REVISION]->
                        (v:IdentityDecisionRevision {identity_revision:1, owner_id:'copy-owner'})
                    RETURN v.identity_reassertion_root_id AS root
                    """, new { id = copy.DecisionId });
                return ValueExtensions.As<string>((await cursor.SingleAsync())["root"]);
            });
            copiedRoot.Should().Be(marker);
            if (split)
            {
                copied.GetProperty("QuoteEnd").GetInt32().Should().Be(roleStop);
                copied.GetProperty("ActionQuoteStart").GetInt32().Should().Be(activityStart);
                copied.GetProperty("ActionQuoteEnd").GetInt32().Should().Be(later.Length);
            }
            (await Ask("do", "copy-owner")).Should().BeEmpty();
            await owners.EraseAsync("copy-owner");
            (await Ask("do", "copy-owner")).Should().BeEmpty();
            (await Ask("do")).Should().BeEquivalentTo(["Pat Dale", "masks", "clocks"]);
        }
        (await store.InvalidateAsync(current.FactId, Scope)).Should().BeTrue();
        Func<Task> stale = () => stage.PersistAsync(extraction, Scope.OwnerId);
        await stale.Should().ThrowAsync<MemoryIngestionException>();
        (await Ask("repair")).Should().BeEmpty();
        (await Ask("carve")).Should().Equal("Pat Dale", "masks");
        if (mode == "coordinated")
        {
            async Task<string[]> Pair(bool verify)
            {
                const string question = "What does Bea Wells's cousin carve?";
                var answer = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
                {
                    UserId = Scope.OwnerId, SessionId = "pair", Question = question, Query = question, QueryEmbedding = [1, 1, 0, 0],
                    Options = new RecallOptions { Scope = Scope, PersonDetails = true, PersonActionOnly = true,
                        VerifyRankedPersonActions = verify, ValidTime = ValidTimeMode.Current, MinSimilarityScore = 0.1,
                        MaxRelatedPersonFacts = 1, MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxFacts = 2,
                        MaxRelationships = 0, MaxEntities = 0, MaxTraces = 0, MaxPreferences = 0, EventDetails = false }
                });
                return answer.Context.RelevantFacts.Items.Select(f => f.Object).ToArray();
            }
            (await Pair(true)).Should().BeEquivalentTo(["Pat Dale", "masks"]);
            if (roleFirst)
                (await services.GetRequiredService<IMessageRepository>().InvalidateAsync("turn-1")).Should().BeTrue();
            else
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'other', user_id:'another-owner'})-[:HAS_MESSAGE]->(m)
                    """));
            (await Pair(false)).Should().BeEquivalentTo(["Pat Dale", "masks"]);
            (await Pair(true)).Should().BeEmpty();
            (await roles.ReadSettledPersonHitsAsync([original.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow)).Should().BeEmpty();
        }
        (await store.InvalidateAsync(original!.FactId, Scope)).Should().BeTrue();
        (await roles.ReadSettledPersonHitsAsync([original.FactId], [], Scope.OwnerId!, DateTimeOffset.UtcNow)).Should().BeEmpty();
        await stale.Should().ThrowAsync<MemoryIngestionException>();
        (await Ask("carve")).Should().BeEmpty();
    }
}
