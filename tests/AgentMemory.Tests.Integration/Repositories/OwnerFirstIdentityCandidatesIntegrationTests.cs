using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// OWNERFIRST-ID (strategy REGISTER, 31 Dec, ISO-REPLAY): an owner's identity candidates must not depend on another owner's
/// data. Both candidate routes read a pool from the whole store's index and keep this owner's hits afterwards; the owner's
/// own entities are scanned only when that pool comes back full and short (ER-OWNER-CROWDING), and the full-text scores
/// depend on the whole index's term counts. So when a neighbour grows, the same mention can get other candidates, in
/// another order, though no other owner's entity is ever shown. <see cref="MemoryOptions.OwnerFirstIdentityCandidates"/>
/// scores a small owner's own entities directly, so its candidates follow its own data only.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class OwnerFirstIdentityCandidatesIntegrationTests : IAsyncLifetime
{
    private const int Limit = 2;
    private const int Growth = 100;
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly ITestOutputHelper _output;
    private readonly Neo4jEntityRepository _entities;

    public OwnerFirstIdentityCandidatesIntegrationTests(Neo4jIntegrationFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "Schema/Migrations/ext/identity-evidence/0001_identity_evidence.cypher"));
        foreach (var statement in migration.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Neo4jIdentityEvidenceRepository Identity(bool ownerFirst)
    {
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        return new(_fixture.TransactionRunner, Options.Create(options),
            Options.Create(new MemoryOptions { OwnerFirstIdentityCandidates = ownerFirst }));
    }

    // A fixed value in [-1, 1] per (index, axis): the same data on every run.
    private static float R(int i, int axis) => (float)(2 * ((Math.Sin((i + 1) * 12.9898 + axis * 78.233) * 43758.5453) % 1 + 1) % 1 - 1);

    private Task<Entity> Seed(string name, string owner, float[] embedding, int minutesAgo, string? description = null) => _entities.UpsertAsync(new Entity
    {
        EntityId = $"{owner}-{name.Replace(' ', '-').ToLowerInvariant()}-{minutesAgo}", Name = name, Type = "PERSON", OwnerId = owner,
        Description = description, Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), Embedding = embedding,
    });

    private async Task SeedBAsync()
    {
        await Seed("Jose", "owner-b", [0.8f, 0.6f, 0, 0], 50);
        await Seed("Garcia", "owner-b", [0.9f, 0.1f, 0.4f, 0], 40);
        await Seed("Garcia Ruiz", "owner-b", [0.7f, 0.3f, 0.6f, 0], 30);
        await Seed("Jose Garcia Lopez", "owner-b", [0.6f, 0, 0.8f, 0], 20);
        await Seed("Lopez", "owner-b", [0.95f, 0, 0, 0.3f], 10);
    }

    private async Task GrowAAsync()
    {
        for (var i = 0; i < Growth; i++)
            await Seed(i % 2 == 0 ? $"Garcia {i}" : $"Jose Garcia {i}", "owner-a", [1f, 0.05f * R(i, 1), 0.05f * R(i, 2), 0.05f * R(i, 3)], 100 + i);
    }

    private static Task RefreshAsync(Neo4jIntegrationFixture fixture) => fixture.TransactionRunner.ReadAsync(async runner =>
    {
        await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()");
    });

    /// <summary>
    /// Owner B's candidates for "Jose Garcia" on the given routes, each id with its vector similarity, in order. By default
    /// the lookup includes shared entities, as the identity planner's does (MemoryScope.For's default).
    /// </summary>
    private async Task<List<string>> BCandidatesAsync(bool ownerFirst, string routes, string label, bool includeShared = true)
    {
        await RefreshAsync(_fixture);
        var query = new IdentityCandidateQuery { Name = "Jose Garcia", Type = "PERSON", OwnerId = "owner-b", Limit = Limit, IncludeShared = includeShared };
        var result = routes switch
        {
            "vector" => await Identity(ownerFirst).FindApproximateCandidatesAsync(query with { UseFuzzyCandidates = false }, [1, 0, 0, 0]),
            "lexical" => await Identity(ownerFirst).FindApproximateCandidatesAsync(query, null),
            _ => await Identity(ownerFirst).FindApproximateCandidatesAsync(query, [1, 0, 0, 0]),
        };
        result.Candidates.Should().OnlyContain(c => c.Entity.OwnerId == "owner-b" || includeShared && c.Entity.OwnerId == null);
        var rows = result.Candidates.Select(c => $"{c.Entity.EntityId}:{c.Signals.SemanticSimilarity?.ToString("F4") ?? "-"}").ToList();
        _output.WriteLine($"{label} owner-first={ownerFirst} routes={routes}: {string.Join(", ", rows)}");
        return rows;
    }

    [Theory]
    [InlineData("lexical", true)]
    [InlineData("vector", true)]
    [InlineData("both", true)]
    [InlineData("lexical", false)]
    [InlineData("vector", false)]
    [InlineData("both", false)]
    public async Task With_the_switch_a_neighbours_growth_leaves_this_owners_candidates_unchanged(string routes, bool includeShared)
    {
        await SeedBAsync();
        await Seed("Jose Garcia", "owner-a", [1, 0, 0, 0], 99);
        var before = await BCandidatesAsync(ownerFirst: true, routes, "before", includeShared);
        await GrowAAsync();
        var after = await BCandidatesAsync(ownerFirst: true, routes, "after", includeShared);

        before.Should().HaveCount(Limit);
        after.Should().Equal(before);
    }

    /// <summary>
    /// The same data without the switch (the defect): the vector index's scores for this owner's entities drift as the
    /// neighbour's similar entities fill the index, and with both routes another candidate is proposed. (On the name route
    /// alone this data happens to give the same two candidates either way.)
    /// </summary>
    [Theory]
    [InlineData("vector")]
    [InlineData("both")]
    public async Task Without_the_switch_a_neighbours_growth_changes_this_owners_candidates(string routes)
    {
        await SeedBAsync();
        await Seed("Jose Garcia", "owner-a", [1, 0, 0, 0], 99);
        var before = await BCandidatesAsync(ownerFirst: false, routes, "before");
        await GrowAAsync();
        var after = await BCandidatesAsync(ownerFirst: false, routes, "after");

        after.Should().NotEqual(before);
    }

    /// <summary>
    /// With the switch and the planner's default scope, a shared entity (no owner) is still proposed: the owner scan reads
    /// the owner's entities and the shared ones, never another owner's.
    /// </summary>
    /// <summary>
    /// With the switch, a lookup that finds nothing in the owner's scope returns no candidates and does not fail: a brand-new
    /// owner's first mention, and a name none of the owner's entities matches. Cypher returns no row for an aggregate with
    /// grouping keys over no input, so each scan query must return its one row whatever it finds (a v25s read on 31 Dec failed
    /// every such turn's ingestion).
    /// </summary>
    [Theory]
    [InlineData("lexical", true)]
    [InlineData("vector", true)]
    [InlineData("both", true)]
    [InlineData("lexical", false)]
    [InlineData("vector", false)]
    [InlineData("both", false)]
    public async Task With_the_switch_a_lookup_that_finds_nothing_returns_no_candidates(string routes, bool includeShared)
    {
        await Seed("Jose Garcia", "owner-a", [1, 0, 0, 0], 99);
        await RefreshAsync(_fixture);
        IdentityCandidateQuery Query(string owner, string name) =>
            new() { Name = name, Type = "PERSON", OwnerId = owner, Limit = Limit, IncludeShared = includeShared };
        async Task<int> Count(IdentityCandidateQuery query) => (routes switch
        {
            "vector" => await Identity(true).FindApproximateCandidatesAsync(query with { UseFuzzyCandidates = false }, [0, 0, 0, 1]),
            "lexical" => await Identity(true).FindApproximateCandidatesAsync(query, null),
            _ => await Identity(true).FindApproximateCandidatesAsync(query, [0, 0, 0, 1]),
        }).Candidates.Count;

        (await Count(Query("owner-new", "Jose Garcia"))).Should().Be(0, "a new owner has no entities, and another owner's are never shown");

        await SeedBAsync();
        await RefreshAsync(_fixture);
        if (routes == "lexical")
            (await Count(Query("owner-b", "Xavier Quint"))).Should().Be(0, "no entity of owner B matches the name");
    }

    [Fact]
    public async Task With_the_switch_a_shared_entity_is_still_proposed()
    {
        await SeedBAsync();
        await _entities.UpsertAsync(new Entity
        {
            EntityId = "shared-jose-garcia", Name = "Jose Garcia", Type = "PERSON", OwnerId = null, Confidence = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-60), Embedding = [1, 0, 0, 0],
        });
        await Seed("Jose Garcia", "owner-a", [1, 0, 0, 0], 99);

        var rows = await BCandidatesAsync(ownerFirst: true, "both", "shared");

        rows.Should().Contain(r => r.StartsWith("shared-jose-garcia:", StringComparison.Ordinal));
        rows.Should().NotContain(r => r.StartsWith("owner-a-", StringComparison.Ordinal));
    }

    /// <summary>
    /// With the switch, an owner holding more entities than <see cref="MemoryOptions.OwnerFirstVectorThreshold"/> keeps the
    /// index's pool, so the scan stays bounded; its candidates are still this owner's own.
    /// </summary>
    [Fact]
    public async Task With_the_switch_an_owner_above_the_threshold_keeps_the_index_route()
    {
        await SeedBAsync();
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        var identity = new Neo4jIdentityEvidenceRepository(_fixture.TransactionRunner, Options.Create(options),
            Options.Create(new MemoryOptions { OwnerFirstIdentityCandidates = true, OwnerFirstVectorThreshold = 3 }));
        await RefreshAsync(_fixture);

        var result = await identity.FindApproximateCandidatesAsync(
            new IdentityCandidateQuery { Name = "Jose Garcia", Type = "PERSON", OwnerId = "owner-b", Limit = Limit }, null);

        result.Candidates.Should().NotBeEmpty().And.OnlyContain(c => c.Entity.OwnerId == "owner-b");
    }
}
