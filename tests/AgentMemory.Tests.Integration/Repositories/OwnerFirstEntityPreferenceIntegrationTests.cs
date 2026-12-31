using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using Xunit.Abstractions;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// OwnerFirstEntityAndPreferenceSearch (G-14 extended to entities and preferences): one owner's data volume must not
/// change another owner's "most relevant" rows.
/// </summary>
/// <remarks>
/// Owner B holds 20 rows: 4 as close to the query as owner A's will be, 16 spread wider. Owner A starts with 3 rows and
/// then grows by a hundred near-duplicates of the query, more than the global top K the search asks for (10 * 5 = 60 for
/// a limit of 10). The index then fills its top K with A's rows and B's wider rows fall out of it; B's search, filtered to B
/// after the fact, keeps only the few that remain (B asked for its 10 most relevant and gets 1 to 4). The scan of B's own
/// rows cannot be crowded. The vectors are jittered, not copies: a graph index holding a hundred identical vectors is
/// degenerate and misses other rows, and its quantized scores also drift with the volume (B's exact match scored 1.0 before
/// A grew and 0.95 after).
/// </remarks>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class OwnerFirstEntityPreferenceIntegrationTests : IAsyncLifetime
{
    private const int Limit = 10;
    private const int Growth = 100;
    private static readonly float[] Query = [1f, 0f, 0f, 0f];

    // A fixed pseudo-random value in [-1, 1] per (index, axis): the same data on every run.
    private static float R(int i, int axis) => (float)(2 * ((Math.Sin((i + 1) * 12.9898 + axis * 78.233) * 43758.5453) % 1 + 1) % 1 - 1);

    private static float[] Tight(int i) => [1f, 0.04f * R(i, 1), 0.04f * R(i, 2), 0.04f * R(i, 3)];

    private static float[] Spread(int i) => [1f, 0.5f * R(i, 1), 0.5f * R(i, 2), 0.5f * R(i, 3)];

    private readonly Neo4jIntegrationFixture _fixture;
    private readonly ITestOutputHelper _output;

    public OwnerFirstEntityPreferenceIntegrationTests(Neo4jIntegrationFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static IOptions<MemoryOptions> Options(bool ownerFirst) =>
        Microsoft.Extensions.Options.Options.Create(new MemoryOptions { OwnerFirstEntityAndPreferenceSearch = ownerFirst });

    private Neo4jEntityRepository Entities(bool ownerFirst) =>
        new(_fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance,
            memoryOptions: Options(ownerFirst), ownerRowCounts: new OwnerRowCounts());

    private Neo4jPreferenceRepository Preferences(bool ownerFirst) =>
        new(_fixture.TransactionRunner, NullLogger<Neo4jPreferenceRepository>.Instance,
            memoryOptions: Options(ownerFirst), ownerRowCounts: new OwnerRowCounts());

    private static Entity E(string id, string? owner, float[] embedding) => new()
    {
        EntityId = id, Name = id, Type = "Thing", Confidence = 1.0, OwnerId = owner,
        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10), Embedding = embedding,
    };

    private static Preference P(string id, string? owner, float[] embedding) => new()
    {
        PreferenceId = id, Category = "c", PreferenceText = id, Confidence = 1.0, OwnerId = owner,
        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10), Embedding = embedding,
    };

    /// <summary>Owner B's rows: the first four tight, the rest spread. Owner A's three rows, tight.</summary>
    private async Task SeedBAsync(int count = 20)
    {
        var entities = Entities(false);
        var preferences = Preferences(false);
        for (var i = 0; i < count; i++)
        {
            var embedding = i < 4 ? Tight(1000 + i) : Spread(1000 + i);
            await entities.UpsertAsync(E($"b-{i:D2}", "owner-b", embedding));
            await preferences.UpsertAsync(P($"b-{i:D2}", "owner-b", embedding));
        }

        for (var i = 0; i < 3; i++)
        {
            await entities.UpsertAsync(E($"a-small-{i}", "owner-a", Tight(i)));
            await preferences.UpsertAsync(P($"a-small-{i}", "owner-a", Tight(i)));
        }
    }

    private async Task GrowAAsync()
    {
        var entities = Entities(false);
        var preferences = Preferences(false);
        for (var i = 0; i < Growth; i++)
        {
            await entities.UpsertAsync(E($"a-crowd-{i:D3}", "owner-a", Tight(100 + i)));
            await preferences.UpsertAsync(P($"a-crowd-{i:D3}", "owner-a", Tight(100 + i)));
        }
    }

    private static string Show<T>(IReadOnlyList<(T Item, double Score)> rows, Func<T, string> id) =>
        string.Join(", ", rows.Select(r => $"{id(r.Item)}={r.Score:F4}"));

    private async Task<(List<(string Id, double Score)> Entities, List<(string Id, double Score)> Preferences)> BResultsAsync(bool ownerFirst)
    {
        var scope = MemoryScope.For("owner-b", includeShared: false);
        var entities = await Entities(ownerFirst).SearchByVectorAsync(Query, Limit, 0.0, scope);
        var preferences = await Preferences(ownerFirst).SearchByVectorAsync(Query, Limit, 0.0, scope);
        _output.WriteLine($"owner-first={ownerFirst}  entities: {Show(entities, e => e.EntityId)}");
        _output.WriteLine($"owner-first={ownerFirst}  preferences: {Show(preferences, p => p.PreferenceId)}");
        entities.Should().OnlyContain(r => r.Entity.OwnerId == "owner-b");
        preferences.Should().OnlyContain(r => r.Preference.OwnerId == "owner-b");
        return (entities.Select(r => (r.Entity.EntityId, r.Score)).ToList(),
                preferences.Select(r => (r.Preference.PreferenceId, r.Score)).ToList());
    }

    private static void Rounded(List<(string Id, double Score)> rows, List<(string Id, double Score)> expected)
    {
        rows.Select(r => r.Id).Should().Equal(expected.Select(r => r.Id));
        for (var i = 0; i < rows.Count; i++) rows[i].Score.Should().BeApproximately(expected[i].Score, 1e-9);
    }

    [Fact]
    public async Task Off_a_growing_neighbour_changes_the_other_owners_results()
    {
        await SeedBAsync();
        var before = await BResultsAsync(ownerFirst: false);
        before.Entities.Should().HaveCount(Limit, "before A grows the index top K holds B's rows");
        before.Preferences.Should().HaveCount(Limit);

        await GrowAAsync();
        var after = await BResultsAsync(ownerFirst: false);

        // The starvation is 5.26's global index: 2026.x finds this owner through it, and there is nothing to reproduce.
        if (await _fixture.ServerMajorAsync() < 2026)
        {
            after.Entities.Select(r => r.Id).Should().NotEqual(before.Entities.Select(r => r.Id), "the defect: A's volume crowds B's rows out");
            after.Preferences.Select(r => r.Id).Should().NotEqual(before.Preferences.Select(r => r.Id));
            after.Entities.Count.Should().BeLessThan(before.Entities.Count);
            after.Preferences.Count.Should().BeLessThan(before.Preferences.Count);
        }
    }

    [Fact]
    public async Task On_a_growing_neighbour_leaves_the_other_owners_results_identical()
    {
        await SeedBAsync();
        var before = await BResultsAsync(ownerFirst: true);
        before.Entities.Should().HaveCount(Limit);
        before.Preferences.Should().HaveCount(Limit);
        before.Entities.Select(r => r.Id).Should().Contain(["b-00", "b-01", "b-02", "b-03"]);

        await GrowAAsync();
        var after = await BResultsAsync(ownerFirst: true);

        Rounded(after.Entities, before.Entities);
        Rounded(after.Preferences, before.Preferences);
    }

    [Fact]
    public async Task On_with_shared_included_the_owner_gets_its_own_and_the_shared_rows_and_nothing_foreign()
    {
        await SeedBAsync(count: 4);
        var entities = Entities(true);
        var preferences = Preferences(true);
        await entities.UpsertAsync(E("shared-1", null, Spread(1)));
        await entities.UpsertAsync(E("shared-2", null, Tight(2)));
        await preferences.UpsertAsync(P("shared-1", null, Spread(1)));
        await preferences.UpsertAsync(P("shared-2", null, Tight(2)));
        await GrowAAsync();
        var scope = MemoryScope.For("owner-b", includeShared: true);

        var entityRows = await entities.SearchByVectorAsync(Query, Limit, 0.0, scope);
        var preferenceRows = await preferences.SearchByVectorAsync(Query, Limit, 0.0, scope);

        entityRows.Select(r => r.Entity.EntityId).Should().BeEquivalentTo("b-00", "b-01", "b-02", "b-03", "shared-1", "shared-2");
        preferenceRows.Select(r => r.Preference.PreferenceId).Should().BeEquivalentTo("b-00", "b-01", "b-02", "b-03", "shared-1", "shared-2");
        entityRows.Select(r => r.Score).Should().BeInDescendingOrder();
        preferenceRows.Select(r => r.Score).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task On_a_large_shared_corpus_keeps_the_owner_scan_and_takes_the_shared_rows_from_the_index()
    {
        await SeedBAsync(count: 4);
        var options = Microsoft.Extensions.Options.Options.Create(new MemoryOptions
        {
            OwnerFirstEntityAndPreferenceSearch = true, OwnerFirstVectorThreshold = 5,
        });
        var entities = new Neo4jEntityRepository(_fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance,
            memoryOptions: options, ownerRowCounts: new OwnerRowCounts());
        var preferences = new Neo4jPreferenceRepository(_fixture.TransactionRunner, NullLogger<Neo4jPreferenceRepository>.Instance,
            memoryOptions: options, ownerRowCounts: new OwnerRowCounts());
        for (var i = 0; i < 6; i++)
        {
            await entities.UpsertAsync(E($"shared-{i}", null, Tight(50 + i)));
            await preferences.UpsertAsync(P($"shared-{i}", null, Tight(50 + i)));
        }

        var scope = MemoryScope.For("owner-b", includeShared: true);
        var entityRows = await entities.SearchByVectorAsync(Query, Limit, 0.0, scope);
        var preferenceRows = await preferences.SearchByVectorAsync(Query, Limit, 0.0, scope);

        entityRows.Where(r => r.Entity.OwnerId == "owner-b").Should().HaveCount(4);
        entityRows.Where(r => r.Entity.OwnerId == null).Should().NotBeEmpty();
        preferenceRows.Where(r => r.Preference.OwnerId == "owner-b").Should().HaveCount(4);
        preferenceRows.Where(r => r.Preference.OwnerId == null).Should().NotBeEmpty();
        entityRows.Select(r => r.Entity.EntityId).Should().OnlyHaveUniqueItems();
        preferenceRows.Select(r => r.Preference.PreferenceId).Should().OnlyHaveUniqueItems();
    }
}
