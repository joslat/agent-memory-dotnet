using AgentMemory.Neo4j.Queries;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// R9-EXACT-VECTOR-SCORES: a vector index on Neo4j 5.23 and later quantizes its vectors by default, so the score it yields
/// is approximate (measured on neo4j:5.26 with 2,000 random 64-wide vectors: up to 0.011 off the exact cosine). Two
/// near-equal memories then swap places from one build of the index to the next, and a recorded run cannot be replayed
/// (wave 59, M3: the v6 replay diverged at request 1,438 when a stored entity and a fact swapped). With
/// <c>Neo4jOptions.ExactVectorScores</c> each search scores the index's candidates with the exact cosine of the stored
/// vector. These tests run each changed query on a real index and check every returned score against
/// <c>vector.similarity.cosine</c> of the same two vectors, and that the switch changes scores, never which rows come back.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class ExactVectorScoresIntegrationTests : IAsyncLifetime
{
    private const int Rows = 300;
    private static readonly double[] Query = [0.31, -0.62, 0.17, 0.70];
    private readonly Neo4jIntegrationFixture _fixture;

    public ExactVectorScoresIntegrationTests(Neo4jIntegrationFixture fixture) => _fixture = fixture;

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        // Seeded vectors, so every run stores the same rows; 4 wide, the fixture's index width.
        var random = new Random(59);
        var rows = Enumerable.Range(0, Rows).Select(i => new Dictionary<string, object?>
        {
            ["i"] = i,
            ["v"] = Enumerable.Range(0, Neo4jIntegrationFixture.TestEmbeddingDimensions).Select(_ => random.NextDouble() - 0.5).ToList(),
        }).ToList();
        await RunAsync("""
            UNWIND $rows AS row
            CREATE (:Entity {id: 'e' + row.i, owner_id: 'ana', owner_key: 'ana', name: 'Entity ' + row.i, type: 'PERSON', embedding: row.v})
            CREATE (:Preference {id: 'p' + row.i, owner_id: 'ana', preference: 'Preference ' + row.i, category: 'misc', embedding: row.v})
            CREATE (:Fact {id: 'f' + row.i, owner_id: 'ana', owner_key: 'ana', subject: 'S' + row.i, predicate: 'p', object: 'o', embedding: row.v})
            """, new() { ["rows"] = rows });
        await RunAsync("CALL db.awaitIndexes(60)");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static TheoryData<string> Searches => new() { "entity", "preference", "fact" };

    [Theory]
    [MemberData(nameof(Searches))]
    public async Task With_exact_scores_every_score_is_the_exact_cosine_and_the_rows_are_the_same(string search)
    {
        var exact = await SearchAsync(SearchCypher(search, exactScore: true));
        var indexed = await SearchAsync(SearchCypher(search, exactScore: false));

        exact.Should().NotBeEmpty();
        exact.Keys.Should().BeEquivalentTo(indexed.Keys, "the switch changes the scores, never which candidates the index picks");
        var truth = await ExactCosinesAsync(exact.Keys);
        foreach (var (id, score) in exact)
            score.Should().Be(truth[id], $"{id}'s score is vector.similarity.cosine of its stored vector");
    }

    [Fact]
    public async Task Identity_candidates_from_the_index_carry_the_exact_cosine()
    {
        var pooled = await PooledAsync(IdentityEvidenceQueries.VectorIds(owned: true, shared: false, exactScore: true));

        pooled.Should().NotBeEmpty();
        var truth = await ExactCosinesAsync(pooled.Keys);
        foreach (var (id, score) in pooled)
            score.Should().Be(truth[id], $"{id}'s candidate score is vector.similarity.cosine of its stored vector");
    }

    private static string SearchCypher(string search, bool exactScore) => search switch
    {
        "entity" => EntityQueries.SearchByVector(hasOwnerFilter: true, includeShared: false, topK: 100, exactScore: exactScore),
        "preference" => PreferenceQueries.SearchByVector(hasOwnerFilter: true, includeShared: false, topK: 100, exactScore: exactScore),
        "fact" => FactQueries.SearchByVector(hasOwnerFilter: true, includeShared: false, topK: 100, exactScore: exactScore),
        _ => throw new ArgumentOutOfRangeException(nameof(search)),
    };

    private async Task<Dictionary<string, double>> SearchAsync(string cypher)
    {
        await using var session = _fixture.Driver.AsyncSession();
        var cursor = await session.RunAsync(cypher, new Dictionary<string, object?>
        {
            ["embedding"] = Query.ToList(),
            ["limit"] = 100,
            ["minScore"] = 0.0,
            ["ownerId"] = "ana",
            ["ownerKey"] = "ana",
        });
        var records = await cursor.ToListAsync();
        return records.ToDictionary(r => ValueExtensions.As<string>(ValueExtensions.As<INode>(r["node"])["id"]), r => ValueExtensions.As<double>(r["score"]));
    }

    private async Task<Dictionary<string, double>> PooledAsync(string cypher)
    {
        await using var session = _fixture.Driver.AsyncSession();
        var cursor = await session.RunAsync(cypher, new Dictionary<string, object?>
        {
            ["embedding"] = Query.ToList(),
            ["poolLimit"] = 100,
            ["limit"] = 50,
            ["ownerId"] = "ana",
            ["includeShared"] = false,
            ["types"] = new[] { "PERSON" },
        });
        var record = (await cursor.ToListAsync()).Single();
        return ValueExtensions.As<List<object>>(record["pooled"]).Cast<IDictionary<string, object>>()
            .ToDictionary(hit => ValueExtensions.As<string>(hit["id"]), hit => ValueExtensions.As<double>(hit["score"]));
    }

    private async Task<Dictionary<string, double>> ExactCosinesAsync(IEnumerable<string> ids)
    {
        await using var session = _fixture.Driver.AsyncSession();
        var cursor = await session.RunAsync("""
            UNWIND $ids AS id
            MATCH (n) WHERE n.id = id AND (n:Entity OR n:Preference OR n:Fact)
            RETURN n.id AS id, vector.similarity.cosine(n.embedding, $embedding) AS score
            """, new Dictionary<string, object?> { ["ids"] = ids.ToList(), ["embedding"] = Query.ToList() });
        var records = await cursor.ToListAsync();
        return records.ToDictionary(r => ValueExtensions.As<string>(r["id"]), r => ValueExtensions.As<double>(r["score"]));
    }

    private async Task RunAsync(string cypher, Dictionary<string, object?>? parameters = null)
    {
        await using var session = _fixture.Driver.AsyncSession();
        await (await session.RunAsync(cypher, parameters ?? new())).ConsumeAsync();
    }
}
