using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;
using Microsoft.Extensions.AI;
using AgentMemory.Neo4j.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AgentMemory.Tests.Integration.Repositories;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class PeriodIdentityRepositoryTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2025, 5, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddMonths(1).AddTicks(-1);
    private static readonly DateTimeOffset Reviewed = Start.AddMonths(3);
    private static readonly MemoryScope Owner = MemoryScope.For("amy");
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jFactRepository _facts;
    private readonly Neo4jIdentityDecisionRepository _decisions;
    private readonly Neo4jIdentityEvidenceRepository _evidence;

    private sealed class ReviewClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Reviewed;
    }

    public PeriodIdentityRepositoryTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions();
        options.Extensions.Add("identity-evidence");
        var configured = Options.Create(options);
        _facts = new(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance, neo4jOptions: configured);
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

    private static Fact Make(string subject, string value = "home", string? owner = "amy") => new()
    {
        FactId = Guid.NewGuid().ToString("N"), OwnerId = owner, Subject = subject, Predicate = "mentions",
        Object = value, Confidence = 1, CreatedAtUtc = Start, SourceMessageIds = ["source"]
    };

    private async Task<IdentityDecision> BindAsync(Fact? fact, string name, string kind = "PERSON",
        IdentityFactRole role = IdentityFactRole.Subject, string? alias = null, DateTimeOffset? at = null,
        IdentityDecision? proposal = null, Fact? additionalSubject = null, string[]? observationSources = null)
    {
        var owner = fact is null ? "amy" : fact.OwnerId;
        var created = at ?? Start;
        var bindings = new List<IdentityFactBinding>();
        if (fact is not null) bindings.Add(new() { FactId = fact.FactId, Role = role });
        if (additionalSubject is not null)
            bindings.Add(new() { FactId = additionalSubject.FactId, Role = IdentityFactRole.Subject });
        var candidates = proposal is null ? [] : (await _evidence.FindExactCandidatesAsync(new()
            { Name = name, Type = kind, OwnerId = owner, Limit = 12 })).Candidates;
        var saved = await _decisions.SaveAsync(new()
        {
            Decision = new()
            {
                DecisionId = Guid.NewGuid().ToString("N"), ObservationKey = Guid.NewGuid().ToString("N"),
                Status = proposal is null ? IdentityDecisionKind.New : IdentityDecisionKind.Pending,
                PendingEntityIds = proposal is null ? [] : [proposal.Observation.EntityId],
                Observation = new()
                {
                    EntityId = Guid.NewGuid().ToString("N"), OwnerId = owner, Name = name, Type = kind,
                    Aliases = alias is null ? [] : [alias], SourceMessageIds = observationSources ?? ["source"], Confidence = 1, CreatedAtUtc = created
                },
                Policy = new(), CreatedAtUtc = created, UpdatedAtUtc = created
            },
            Bindings = bindings,
            ExpectedCandidates = candidates
        }, owner);
        if (proposal is not null) saved.Status.Should().Be(IdentityDecisionKind.Pending);
        return saved;
    }

    private async Task<IReadOnlyList<PeriodIdentityFact>> ReadAsync(bool eventsOnly = false, DateTimeOffset? knownAt = null,
        MemoryScope? scope = null, int limit = 1025) =>
        await _facts.ReadPeriodIdentitiesAsync(Start, End, knownAt ?? Reviewed, eventsOnly, limit, scope ?? Owner) ?? [];

    [Fact]
    public async Task A_legacy_binding_with_multiple_possible_roots_needs_all_of_them()
    {
        var fact = await _facts.UpsertAsync(Make("Robin"));
        await BindAsync(fact, fact.Subject, observationSources: ["source", "elsewhere"]);
        await _fixture.TransactionRunner.WriteAsync(runner => runner.RunAsync(
            "MATCH (b:IdentityFactBinding {owner_id:'amy'}) SET b.identity_source_ids = ['source', 'elsewhere']"));
        (await ReadAsync()).Should().BeEmpty("legacy bindings did not record which of the decision's turns supplied the fact");
        await _facts.UpsertAsync(fact with { SourceMessageIds = ["source", "elsewhere"] });
        (await ReadAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task A_fact_cannot_inherit_support_from_another_turn_in_the_same_decision()
    {
        var fact = await _facts.UpsertAsync(Make("Robin"));
        var decision = await BindAsync(fact, fact.Subject, observationSources: ["source", "elsewhere"]);
        var id = decision.Observation.EntityId;
        (await ReadAsync()).Should().ContainSingle();
        (await _facts.GetPersonHoldersAsync([id], Owner)).Should().ContainSingle().Which.Confirmed.Should().BeTrue();
        await _facts.UpsertAsync(fact with { SourceMessageIds = ["elsewhere"] });
        (await ReadAsync()).Should().BeEmpty();
        (await _facts.GetPersonHoldersAsync([id], Owner)).Should().ContainSingle().Which.Confirmed.Should().BeFalse();
    }

    [Theory]
    [InlineData(2023, false, false)]
    [InlineData(2022, true, false)]
    [InlineData(2022, false, true)]
    public async Task ARelationshipMustRespectTheFiledRoleAndACompleteDecisionPage(
        int roleYear, bool incomplete, bool expected)
    {
        var role = await _facts.UpsertAsync(Make("Sam", "Jules") with
        {
            Predicate = "tutor", ValidFrom = new DateTimeOffset(roleYear, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        await BindTutorAsync(role, "TUTOR");
        if (incomplete)
        {
            var unrelated = await BindAsync(null, "Pat");
            await _fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync(
                "MATCH (d:IdentityDecision {id:$id}) SET d.identity_revision=65",
                new { id = unrelated.DecisionId })).ConsumeAsync());
        }

        var context = await RecallTutorAsync("Who was Sam's tutor in 2022?");
        context.RelevantRelationships.Items.Any().Should().Be(expected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneSettledEdgeCannotChooseBetweenTwoBoundTutors(bool secondTutor)
    {
        var role = await _facts.UpsertAsync(Make("Sam", "Jules") with
        {
            Predicate = "tutor", ValidFrom = new DateTimeOffset(2022, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var other = secondTutor ? await _facts.UpsertAsync(Make("Sam", "Kim") with
        {
            Predicate = role.Predicate, ValidFrom = role.ValidFrom
        }) : null;
        var job = await _facts.UpsertAsync(Make("Jules", "maths") with { Predicate = "teaches" });
        await BindTutorAsync(role, "TUTOR", job, other);

        var context = await RecallTutorAsync("What did Sam's tutor teach in 2022?", personDetails: true);
        var ids = context.RelevantFacts.Items.Select(f => f.FactId);
        if (other is not null)
            ids.Should().BeEquivalentTo(role.FactId, other.FactId);
        else
        {
            ids.Should().BeEquivalentTo(role.FactId, job.FactId);
            context.RelevantRelationships.Items.Should().ContainSingle().Which.TargetName.Should().Be("Jules");
        }
    }

    [Theory]
    [InlineData(2022)]
    [InlineData(2023)]
    public async Task AnUndatedEdgeRespectsTheStartOfItsSpaceSeparatedRole(int year)
    {
        var role = await _facts.UpsertAsync(Make("Sam", "Jules") with
        {
            Predicate = "lead tutor", ValidFrom = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero)
        });
        var job = await _facts.UpsertAsync(Make("Jules", "maths") with { Predicate = "teaches" });
        await BindTutorAsync(role, "LEAD_TUTOR", job);

        var context = await RecallTutorAsync($"What did Sam's lead tutor teach in {year}?", personDetails: true);
        if (year == 2022)
        {
            context.RelevantRelationships.Items.Should().BeEmpty();
            context.RelevantFacts.Items.Should().BeEmpty();
        }
        else
        {
            context.RelevantRelationships.Items.Should().ContainSingle().Which.TargetName.Should().Be("Jules");
            context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo(role.FactId, job.FactId);
        }
    }

    [Fact]
    public async Task AnIncompleteRelationshipPageCannotAuthorizeDetailsFromARoleFact()
    {
        var role = await _facts.UpsertAsync(Make("Sam", "Jules") with { Predicate = "tutor" });
        var job = await _facts.UpsertAsync(Make("Jules", "maths") with { Predicate = "teaches" });
        await BindTutorAsync(role, "TUTOR", job);
        await _fixture.TransactionRunner.WriteAsync(async runner => await (await runner.RunAsync("""
            UNWIND range(1, 1024) AS i
            CREATE (:IdentityRelationshipObservation {id: 'extra-' + toString(i), owner_scope: 'owned:amy'})
            """)).ConsumeAsync());

        var context = await RecallTutorAsync("What did Sam's tutor teach in 2022?", personDetails: true);
        context.RelevantRelationships.Items.Should().BeEmpty();
        context.RelevantFacts.Items.Should().NotContain(f => f.FactId == job.FactId);
    }

    private async Task BindTutorAsync(Fact role, string relationshipType, Fact? job = null, Fact? other = null)
    {
        var sam = await BindAsync(role, "Sam", additionalSubject: other);
        var jules = await BindAsync(role, "Jules", role: IdentityFactRole.Object, additionalSubject: job);
        if (other is not null) await BindAsync(other, "Kim", role: IdentityFactRole.Object);
        await _decisions.SaveRelationshipObservationAsync(new()
        {
            ObservationId = "teaching", OwnerId = "amy", SourceDecisionId = sam.DecisionId, TargetDecisionId = jules.DecisionId,
            SourceMessageIds = ["source"], CreatedAtUtc = Start,
            Observation = new() { SourceEntity = "Sam", TargetEntity = "Jules", RelationshipType = relationshipType }
        }, "amy");
    }

    private async Task<MemoryContext> RecallTutorAsync(string query, bool? personDetails = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new ReviewClock());
        services.AddNeo4jAgentMemory(new MemoryOptions { ResolveHistoricalPeriods = true }, configureNeo4j: o =>
        {
            o.Uri = _fixture.ConnectionString;
            o.Username = _fixture.User;
            o.Password = _fixture.Password;
            o.EmbeddingDimensions = 4;
            o.Extensions.Add("identity-evidence");
        });
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new StubEmbeddingGenerator(
            NullLogger<StubEmbeddingGenerator>.Instance, 4));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new()
        {
            SessionId = "test", UserId = "amy", Query = query,
            QueryEmbedding = [0.2f, 0.4f, 0.4f, 0.2f],
            Options = new RecallOptions { PersonDetails = personDetails, MaxPersonDetailFacts = 8,
                MaxFacts = 4, MaxRelationships = 4, MaxRelevantMessages = 0,
                MaxRecentMessages = 0, MaxPreferences = 0, MaxEntities = 0, MaxTraces = 0 }
        });
        result.Context.ResolvedTimeWindow.Should().NotBeNull();
        return result.Context;
    }

    [Fact]
    public async Task OnlyExplicitEndpointsAreReturnedWithTheirOriginalNamesAndRoles()
    {
        var fact = await _facts.UpsertAsync(Make("Robin", "Launch"));
        var person = await BindAsync(fact, "Robin", alias: "Rob");
        var launch = await BindAsync(fact, "Launch", "EVENT", IdentityFactRole.Object, "Launch day");
        await _facts.UpsertAsync(Make("Robin", "unbound"));
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (e:Entity) SET e.name = 'Renamed', e.aliases = ['Later']");
        });

        var rows = await ReadAsync();

        rows.Should().HaveCount(2);
        var subject = rows.Single(r => r.Role == IdentityFactRole.Subject);
        subject.EntityId.Should().Be(person.Observation.EntityId);
        subject.Names.Should().Equal("Robin", "Rob");
        var anchor = (await ReadAsync(eventsOnly: true)).Should().ContainSingle().Which;
        anchor.Fact.FactId.Should().Be(fact.FactId);
        anchor.EntityId.Should().Be(launch.Observation.EntityId);
        anchor.Role.Should().Be(IdentityFactRole.Object);
        anchor.Kind.Should().Be("EVENT");
        anchor.Names.Should().Equal("Launch", "Launch day");
        anchor.Pending.Should().BeFalse();
        (await ReadAsync(limit: 1)).Should().ContainSingle();
    }

    [Fact]
    public async Task AnOwnerNeverReadsSharedOrForeignEndpointsEvenWithIncludeShared()
    {
        foreach (var owner in new string?[] { "amy", "bob", null })
            await BindAsync(await _facts.UpsertAsync(Make("Robin", owner: owner)), "Robin");
        var rows = await ReadAsync();
        rows.Should().ContainSingle().Which.Fact.OwnerId.Should().Be("amy");
        (await ReadAsync(scope: MemoryScope.Global)).Should().BeEmpty();
    }

    [Fact]
    public async Task BothTheObservationAndTheBoundFactMustBeVisible()
    {
        await BindAsync(await _facts.UpsertAsync(Make("Early") with { ValidUntil = Start }), "Early");
        await BindAsync(await _facts.UpsertAsync(Make("Late") with { OccurredOn = End.AddTicks(1) }), "Late", "EVENT");
        await BindAsync(await _facts.UpsertAsync(Make("Unknown")), "Unknown", at: Reviewed.AddTicks(1));
        await BindAsync(await _facts.UpsertAsync(Make("Inside") with { ValidUntil = Start.AddDays(1) }), "Inside");

        (await ReadAsync()).Should().ContainSingle().Which.Fact.Subject.Should().Be("Inside");
    }

    [Fact]
    public async Task AnUnboundProposalMarksTheEventAmbiguousOnlyWhilePending()
    {
        var anchor = await BindAsync(await _facts.UpsertAsync(Make("Launch")), "Launch", "EVENT");
        var pending = await BindAsync(null, "Launch", "EVENT", at: End, proposal: anchor);
        await ReviewAsync(pending, anchor, IdentityReviewAction.Reject);

        (await ReadAsync(true, End.AddTicks(-1))).Should().ContainSingle().Which.Pending.Should().BeFalse();
        (await ReadAsync(true, End)).Should().ContainSingle().Which.Pending.Should().BeTrue();
        (await ReadAsync(true, Reviewed)).Should().ContainSingle().Which.Pending.Should().BeFalse();
    }

    [Fact]
    public async Task AReviewDoesNotRewriteTheEndpointAsKnownEarlier()
    {
        var candidate = await BindAsync(null, "Robin");
        var pending = await BindAsync(await _facts.UpsertAsync(Make("Robin")), "Robin", alias: "Rob", proposal: candidate);
        await ReviewAsync(pending, candidate, IdentityReviewAction.Confirm);

        var earlier = (await ReadAsync(knownAt: Reviewed.AddTicks(-1))).Should().ContainSingle().Which;
        earlier.Pending.Should().BeTrue();
        earlier.EntityId.Should().Be(pending.Observation.EntityId);
        var now = (await ReadAsync()).Should().ContainSingle().Which;
        now.Pending.Should().BeFalse();
        now.EntityId.Should().Be(candidate.Observation.EntityId);
        now.Names.Should().Equal("Robin", "Rob");
    }

    private Task<IdentityReviewResult> ReviewAsync(IdentityDecision decision, IdentityDecision target, IdentityReviewAction action) =>
        _decisions.ReviewAsync(new()
        {
            DecisionId = decision.DecisionId, OperationId = "op", ExpectedVersion = decision.Version, Action = action,
            CandidateEntityId = target.Observation.EntityId, Actor = "host", Reason = "Explicit fixture review"
        }, Owner.OwnerId);
}
