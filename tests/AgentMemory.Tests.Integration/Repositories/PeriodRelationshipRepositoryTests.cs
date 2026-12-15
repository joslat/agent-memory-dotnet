using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgentMemory.Tests.Integration.Repositories;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class PeriodRelationshipRepositoryTests : IAsyncLifetime
{
    private const string Owner = "amy";
    private const string Source = "source";
    private static readonly DateTimeOffset Start = new(2025, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddMonths(1).AddTicks(-1);
    private static readonly DateTimeOffset Reviewed = Start.AddMonths(3);

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly IPeriodRelationshipRepository _relationships;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jIdentityEvidenceRepository _evidence;

    public PeriodRelationshipRepositoryTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions();
        options.Extensions.Add("identity-evidence");
        var configured = Options.Create(options);
        _relationships = new Neo4jFactRepository(fixture.TransactionRunner,
            NullLogger<Neo4jFactRepository>.Instance, neo4jOptions: configured);
        _decisions = new(fixture.TransactionRunner, configured, new ReviewClock());
        _evidence = new(fixture.TransactionRunner, configured);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        var directory = Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence");
        foreach (var path in Directory.GetFiles(directory, "*.cypher").Order(StringComparer.Ordinal))
        foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task AnEndedRelationshipWithNoSupportingFactRemainsVisibleDuringItsPeriod()
    {
        var source = await PersonAsync("Ana");
        var target = await PersonAsync("Ed");
        var seenLater = End.AddDays(1);
        var ended = Start.AddDays(7);
        var overlaps = await EdgeAsync("overlaps", source, target, seenLater, ended);
        await EdgeAsync("ends-at-start", source, target, Start.AddDays(-1), Start);
        await EdgeAsync("unknown-at-read", source, target, Reviewed.AddTicks(1));

        var found = (await ReadAsync()).Should().ContainSingle().Which;
        found.Relationship.RelationshipId.Should().Be(overlaps.ObservationId);
        found.Relationship.SourceEntityId.Should().Be(source.Observation.EntityId);
        found.Relationship.TargetEntityId.Should().Be(target.Observation.EntityId);
        found.Relationship.RelationshipType.Should().Be("PARTNER");
        found.Relationship.ValidFrom.Should().BeNull();
        found.Relationship.ValidUntil.Should().Be(ended);
        found.Relationship.CreatedAtUtc.Should().Be(seenLater);
        found.SourceName.Should().Be("Ana");
        found.TargetName.Should().Be("Ed");
        (await ReadAsync(knownAt: seenLater.AddTicks(-1))).Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnresolvedOrPendingEndpointCannotAuthorizeAnEdge()
    {
        var source = await PersonAsync("Ana");
        var candidate = await PersonAsync("Ed");
        var pending = await PersonAsync("Ed", proposal: candidate);
        await EdgeAsync("unresolved", source, null, Start);
        await EdgeAsync("pending", source, pending, Start);
        await EdgeAsync("contested", source, candidate, Start);
        (await ReadAsync()).Should().BeEmpty();

        await _decisions.ReviewAsync(new IdentityReviewRequest
        {
            DecisionId = pending.DecisionId, OperationId = "reject", ExpectedVersion = pending.Version,
            Action = IdentityReviewAction.Reject, CandidateEntityId = candidate.Observation.EntityId,
            Actor = "host", Reason = "The two people are separate.",
        }, Owner);

        (await ReadAsync(knownAt: Reviewed.AddTicks(-1))).Should().NotContain(edge => edge.Relationship.RelationshipId == "pending");
        var reviewed = (await ReadAsync())!;
        reviewed.Select(edge => edge.Relationship.RelationshipId).Should().BeEquivalentTo("pending", "contested");
        reviewed.Single(edge => edge.Relationship.RelationshipId == "pending").Relationship.TargetEntityId
            .Should().Be(pending.Observation.EntityId);
    }

    [Fact]
    public async Task OnlyLiveEndpointsAndEdgesInTheExactOwnerAreReturned()
    {
        foreach (var owner in new string?[] { Owner, "bob", null })
        {
            var source = await PersonAsync("Ana", owner);
            var target = await PersonAsync("Ed", owner);
            await EdgeAsync("edge:" + (owner ?? "shared"), source, target, Start);
        }

        var sourceWithMissingTarget = await PersonAsync("Jane");
        var deleted = await PersonAsync("Sam");
        await EdgeAsync("missing", sourceWithMissingTarget, deleted, Start);
        await _fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            MATCH (e:Entity {id: $id})
            SET e.invalidated_at = datetime($knownAt)
            """, new { id = deleted.Observation.EntityId, knownAt = Reviewed.ToString("O") })).ConsumeAsync());

        (await ReadAsync()).Should().ContainSingle().Which.Relationship.OwnerId.Should().Be(Owner);
        (await ReadAsync(scope: MemoryScope.Global)).Should().BeEmpty();
        (await ReadAsync(limit: 0)).Should().BeEmpty();
    }

    [Fact]
    public async Task AnOverflowingOwnerPageIsDistinctFromACompletePageWithNoMatches()
    {
        await _fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            UNWIND range(1, 1024) AS i
            CREATE (:IdentityRelationshipObservation {id: 'unresolved:' + toString(i),
                owner_scope: $scope, owner_id: $owner, created_at: datetime($created)})
            """, new { scope = "owned:" + Owner, owner = Owner, created = Start.ToString("O") })).ConsumeAsync());
        (await ReadAsync()).Should().BeEmpty();

        await EdgeAsync("visible", await PersonAsync("Ana"), await PersonAsync("Ed"), Start);
        (await ReadAsync()).Should().BeNull();
    }

    [Fact]
    public async Task AnOversizedRelationshipPayloadSignalsAnIncompletePage()
    {
        var source = await PersonAsync("Ana");
        var target = await PersonAsync("Ed");
        for (var i = 0; i < 16; i++)
            await EdgeAsync($"edge:{i}", source, target, Start);

        // The source decision counts once per edge, even when the caller requests a single result.
        await _fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            MATCH (d:IdentityDecision {id: $id})
            SET d.identity_record_json = d.identity_record_json + $padding
            """, new { id = source.DecisionId, padding = new string(' ', 1024 * 1024) })).ConsumeAsync());
        (await ReadAsync(limit: 1)).Should().BeNull();
    }

    private Task<IReadOnlyList<RecalledRelationship>?> ReadAsync(
        DateTimeOffset? knownAt = null, MemoryScope? scope = null, int limit = 10) =>
        _relationships.ReadPeriodRelationshipsAsync(Start, End, knownAt ?? Reviewed, limit, scope ?? MemoryScope.For(Owner));

    private async Task<IdentityDecision> PersonAsync(string name, string? owner = Owner, IdentityDecision? proposal = null)
    {
        var candidates = proposal is null ? [] : (await _evidence.FindExactCandidatesAsync(new()
            { Name = name, Type = "PERSON", OwnerId = owner, Limit = 12 })).Candidates;
        var seed = Guid.NewGuid().ToString("N");
        var decision = await _decisions.SaveAsync(new()
        {
            Decision = new()
            {
                DecisionId = $"decision:{seed}", ObservationKey = $"observation:{seed}",
                Observation = new() { EntityId = $"person:{seed}", Name = name, Type = "PERSON", OwnerId = owner,
                    SourceMessageIds = [Source], Confidence = 1, CreatedAtUtc = Start },
                Policy = new(), CreatedAtUtc = Start, UpdatedAtUtc = Start,
                Status = proposal is null ? IdentityDecisionKind.New : IdentityDecisionKind.Pending,
                PendingEntityIds = proposal is null ? [] : [proposal.Observation.EntityId],
            },
            ExpectedCandidates = candidates
        }, owner);
        decision.Status.Should().Be(proposal is null ? IdentityDecisionKind.New : IdentityDecisionKind.Pending);
        return decision;
    }

    private Task<IdentityRelationshipObservation> EdgeAsync(string id, IdentityDecision source, IdentityDecision? target,
        DateTimeOffset created, DateTimeOffset? ended = null) =>
        _decisions.SaveRelationshipObservationAsync(new()
        {
            ObservationId = id, OwnerId = source.Observation.OwnerId, SourceDecisionId = source.DecisionId,
            TargetDecisionId = target?.DecisionId, SourceMessageIds = [Source], CreatedAtUtc = created, EndedAtUtc = ended,
            Observation = new() { SourceEntity = source.Observation.Name, TargetEntity = target?.Observation.Name ?? "Unknown",
                RelationshipType = "PARTNER" },
        }, source.Observation.OwnerId);

    private sealed class ReviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Reviewed;
    }
}
