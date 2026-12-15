using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Repositories;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public class PeriodFactRepositoryTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2025, 3, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start.AddDays(6).AddTicks(-1);
    private static readonly DateTimeOffset Recorded = Start.AddMonths(2);
    private static readonly MemoryScope Owner = MemoryScope.For("amy", includeShared: false);
    private static readonly float[] Vector = [1, 0, 0, 0];
    private static readonly string Key = MemoryTripleCanonicalizer.Canonical("lived_in");
    private readonly Neo4jFactRepository _facts = new(
        fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance, clock: new FixedClock());

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Recorded;
    }

    public Task InitializeAsync() => fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static Fact Make(string id) => new()
    {
        FactId = id,
        OwnerId = Owner.OwnerId,
        Subject = "Amy",
        Predicate = "lived_in",
        Object = id,
        Confidence = 0.9,
        CreatedAtUtc = Start.AddYears(-1),
        Embedding = Vector,
    };

    private async Task AssertBothAsync(MemoryScope? scope, DateTimeOffset knownAt, params string[] expected)
    {
        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, knownAt, 20, 0.8, scope);
        var expanded = await _facts.ExpandPeriodAsync([Key], [], Start, End, knownAt, 20, scope);
        hits.Select(hit => hit.Fact.FactId).Should().BeEquivalentTo(expected);
        expanded.Select(fact => fact.FactId).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task StatesOverlapAnyPartOfThePeriodAndEndExclusively()
    {
        await _facts.UpsertAsync(Make("undated"));
        await _facts.UpsertAsync(Make("ended") with { ValidUntil = Start });
        await _facts.UpsertAsync(Make("first") with { ValidUntil = Start.AddTicks(1) });
        await _facts.UpsertAsync(Make("middle") with { ValidFrom = Start.AddDays(1), ValidUntil = Start.AddDays(2) });
        await _facts.UpsertAsync(Make("last") with { ValidFrom = End });
        await _facts.UpsertAsync(Make("future") with { ValidFrom = End.AddTicks(1) });

        await AssertBothAsync(Owner, Recorded, "undated", "first", "middle", "last");
    }

    [Fact]
    public async Task EventsMatchOnlyTheirStatedDayMonthOrYearOrExactInstant()
    {
        await _facts.UpsertAsync(Make("previous") with { OccurredOn = Start.AddDays(-1) });
        await _facts.UpsertAsync(Make("next") with { OccurredOn = End.AddTicks(1) });
        await _facts.UpsertAsync(Make("first") with { OccurredOn = Start, OccurredOnPrecision = DatePrecision.Day });
        await _facts.UpsertAsync(Make("last") with { OccurredOn = End, OccurredOnPrecision = DatePrecision.Instant });
        await _facts.UpsertAsync(Make("March") with { OccurredOn = Start.AddDays(-14), OccurredOnPrecision = DatePrecision.Month });
        await _facts.UpsertAsync(Make("February") with { OccurredOn = Start.AddDays(-14).AddMonths(-1), OccurredOnPrecision = DatePrecision.Month });
        await _facts.UpsertAsync(Make("2025") with { OccurredOn = Start.AddDays(1 - Start.DayOfYear), OccurredOnPrecision = DatePrecision.Year });

        await AssertBothAsync(Owner, Recorded, "first", "last", "March", "2025");
    }

    [Fact]
    public async Task UnspecifiedPrecisionKeepsTheStoredInstantWhileAnExplicitDayCoversTheDay()
    {
        await _facts.UpsertAsync(Make("instant") with { OccurredOn = Start });
        await _facts.UpsertAsync(Make("day") with { OccurredOn = Start, OccurredOnPrecision = DatePrecision.Day });
        var noon = Start.AddHours(12);

        var hits = await _facts.SearchPeriodAsync(Vector, noon, noon, Recorded, 2, 0.8, Owner);
        var expanded = await _facts.ExpandPeriodAsync([Key], [], noon, noon, Recorded, 2, Owner);

        hits.Should().ContainSingle().Which.Fact.FactId.Should().Be("day");
        expanded.Should().ContainSingle().Which.FactId.Should().Be("day");
    }

    [Fact]
    public async Task ChangesPreserveHistoryAndInferStartsWhileCorrectionsWithdrawHistory()
    {
        await _facts.UpsertAsync(Make("before"));
        await _facts.UpsertAsync(Make("during"));
        await _facts.UpsertAsync(Make("after"));
        await _facts.UpsertAsync(Make("mistake"));
        await _facts.UpsertAsync(Make("later") with { CreatedAtUtc = Recorded.AddTicks(1) });
        await _facts.SupersedeAsync("before", "during", FactClosureReason.Change, Start, Owner);
        await _facts.SupersedeAsync("during", "after", FactClosureReason.Change, End.AddTicks(1), Owner);
        await _facts.SupersedeAsync("mistake", "during", FactClosureReason.Correction, null, Owner);

        await AssertBothAsync(Owner, Recorded, "during");
        await AssertBothAsync(Owner, Recorded.AddTicks(-1), "before", "during", "mistake");
        var earlier = await _facts.ExpandPeriodAsync([Key], [], Start, End, Recorded.AddTicks(-1), 20, Owner);
        earlier.Should().OnlyContain(f => f.ValidUntil == null && f.InvalidatedAtUtc == null && f.InvalidatedReason == null);
    }

    [Fact]
    public async Task BothReadsRespectPrivateSharedAndGlobalScopes()
    {
        await _facts.UpsertAsync(Make("own"));
        await _facts.UpsertAsync(Make("other") with { OwnerId = "bob" });
        await _facts.UpsertAsync(Make("shared") with { OwnerId = null });

        await AssertBothAsync(Owner, Recorded, "own");
        await AssertBothAsync(MemoryScope.For("amy"), Recorded, "own", "shared");
        await AssertBothAsync(null, Recorded, "own", "other", "shared");
    }

    [Fact]
    public async Task OutOfPeriodNeighboursDoNotConsumeTheUnscopedResultLimit()
    {
        await _facts.UpsertAsync(Make("closer") with { ValidUntil = Start });
        await _facts.UpsertAsync(Make("eligible") with { Embedding = [1, 0.5f, 0, 0] });

        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, Recorded, 1, 0.8, null);

        hits.Should().ContainSingle().Which.Fact.FactId.Should().Be("eligible");
    }

    [Fact]
    public async Task PeriodReadsProjectTheInferredStartForComparingTwoValidityIntervals()
    {
        await _facts.UpsertAsync(Make("prior"));
        await _facts.UpsertAsync(Make("replacement"));
        var transition = Start.AddDays(3);
        await _facts.SupersedeAsync("prior", "replacement", FactClosureReason.Change, transition, Owner);

        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, Recorded, 2, 0.8, Owner);
        var expanded = await _facts.ExpandPeriodAsync([Key], [], Start, End, Recorded, 2, Owner);

        hits.Single(hit => hit.Fact.FactId == "replacement").Fact.ValidFrom.Should().Be(transition);
        expanded.Single(f => f.FactId == "replacement").ValidFrom.Should().Be(transition);
        expanded.Single(f => f.FactId == "prior").ValidUntil.Should().Be(transition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WideningRecoversHistoryWhenNewerAndForeignFactsCrowdTheIndex(bool partial)
    {
        // The first width is 51 or 52. All 96 distractors rank above the historical match.
        await _facts.UpsertBatchAsync(Enumerable.Range(0, 96).Select(i => Make($"crowd-{i}") with
        {
            OwnerId = i % 2 == 0 ? "bob" : Owner.OwnerId,
            ValidFrom = i % 2 == 0 ? null : End.AddDays(1),
            Embedding = [1, 0.03f + i * 0.001f, 0, 0]
        }).ToArray());
        if (partial) await _facts.UpsertAsync(Make("first"));
        await _facts.UpsertAsync(Make("history") with { Embedding = [1, 0.5f, 0, 0] });

        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, Recorded, partial ? 2 : 1, 0.8, Owner);

        hits.Select(hit => hit.Fact.FactId).Should().Equal(partial ? ["first", "history"] : ["history"]);
    }

    [Fact]
    public async Task ExactScoringUsesStoredVectorsBeforeApplyingTheThreshold()
    {
        var exact = new Neo4jFactRepository(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance,
            neo4jOptions: Options.Create(new Neo4jOptions { ExactVectorScores = true }));
        var random = new Random(59);
        await _facts.UpsertBatchAsync(Enumerable.Range(0, 300).Select(i => Make($"vector-{i}") with
        {
            Embedding = Enumerable.Range(0, 4).Select(_ => random.NextSingle() - 0.5f).ToArray()
        }).ToArray());
        float[] query = [0.31f, -0.62f, 0.17f, 0.70f];
        var expected = await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var cursor = await runner.RunAsync("""
                MATCH (f:Fact)
                RETURN f.id AS id, vector.similarity.cosine(f.embedding, $query) AS score
                ORDER BY score DESC, id LIMIT 20
                """, new { query = query.ToList() });
            return (await cursor.ToListAsync()).Select(r => ((string)r["id"], (double)r["score"])).ToArray();
        });

        var hits = await exact.SearchPeriodAsync(query, Start, End, Recorded, 100, expected[^1].Item2, Owner);

        hits.Select(hit => (hit.Fact.FactId, hit.Score)).Should().Equal(expected);
    }

    [Theory]
    [InlineData(DerivedFactMode.Exclude, "source")]
    [InlineData(DerivedFactMode.Only, "aggregate")]
    public async Task DerivedModeFiltersBothSearchAndCanonicalExpansion(DerivedFactMode mode, string expected)
    {
        await _facts.UpsertAsync(Make("source"));
        await _facts.UpsertAsync(Make("aggregate"));
        // Keep predicate_key on this fixture so the aggregate also competes in expansion.
        await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (f:Fact {id:'aggregate'}) SET f.derivation_key = 'derived'");
        });
        await AssertBothAsync(Owner, Recorded, "source", "aggregate");

        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, Recorded, 2, 0.8, Owner, derivedMode: mode);
        var expanded = await _facts.ExpandPeriodAsync([Key], [], Start, End, Recorded, 2, Owner, derivedMode: mode);

        hits.Should().ContainSingle().Which.Fact.FactId.Should().Be(expected);
        expanded.Should().ContainSingle().Which.FactId.Should().Be(expected);
    }

    [Fact]
    public async Task SearchAppliesTheScoreFloorAndExpansionGivesPriorityBeforeLimiting()
    {
        await _facts.UpsertAsync(Make("high"));
        await _facts.UpsertAsync(Make("low") with { Predicate = "visited", Confidence = 0.2, Embedding = [0, 1, 0, 0] });
        var visited = MemoryTripleCanonicalizer.Canonical("visited");

        var hits = await _facts.SearchPeriodAsync(Vector, Start, End, Recorded, 2, 0.8, Owner);
        var expanded = await _facts.ExpandPeriodAsync([Key, visited], [visited], Start, End, Recorded, 1, Owner);

        hits.Should().ContainSingle().Which.Fact.FactId.Should().Be("high");
        expanded.Should().ContainSingle().Which.FactId.Should().Be("low");
    }
}
