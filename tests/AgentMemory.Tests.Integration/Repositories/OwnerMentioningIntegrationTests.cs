using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// REFERENT-LANE (<c>RecallOptions.FactSelectionReferentLane</c>), on a real store: the owner's live facts whose subject or
/// object contains a name, the closest to the question first or, without an embedding, oldest first. Never another owner's or
/// a shared fact, a closed, ended or merged one, one the caller excludes, or one that names it only in its predicate.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class OwnerMentioningIntegrationTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly MemoryScope Ana = MemoryScope.For("ana", includeShared: true);
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jFactRepository _facts;

    public OwnerMentioningIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        _facts = new Neo4jFactRepository(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    }

    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        await using var session = _fixture.Driver.AsyncSession();
        await (await session.RunAsync("""
            CREATE (:Fact {id: 'near', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'works at', object: 'Hospital', confidence: 0.9, created_at: datetime('2026-01-03T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'far', owner_id: 'ana', subject: 'Tomas Gil', predicate: 'is married to', object: 'MARTA Ruiz', confidence: 0.9, created_at: datetime('2026-01-01T00:00:00Z'), embedding: [0.0, 1.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'unembedded', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'lives in', object: 'Porto', confidence: 0.9, created_at: datetime('2026-01-02T00:00:00Z')})
            CREATE (:Fact {id: 'pooled', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'likes', object: 'jazz', confidence: 0.9, created_at: datetime('2026-01-04T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'closed', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'studied', object: 'law', confidence: 0.9, created_at: datetime('2026-01-05T00:00:00Z'), invalidated_at: datetime('2026-02-01T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'ended', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'worked at', object: 'Clinic', confidence: 0.9, created_at: datetime('2026-01-06T00:00:00Z'), valid_until: datetime('2026-02-01T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'merged', owner_id: 'ana', subject: 'Marta Ruiz', predicate: 'works in', object: 'a hospital', confidence: 0.9, created_at: datetime('2026-01-07T00:00:00Z'), merged_into: 'near', embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'predicate', owner_id: 'ana', subject: 'Leo', predicate: 'phoned marta', object: 'yesterday', confidence: 0.9, created_at: datetime('2026-01-08T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'bob', owner_id: 'bob', subject: 'Marta Ruiz', predicate: 'works at', object: 'Hospital', confidence: 0.9, created_at: datetime('2026-01-01T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'shared', subject: 'Marta Ruiz', predicate: 'works at', object: 'Hospital', confidence: 0.9, created_at: datetime('2026-01-01T00:00:00Z'), embedding: [1.0, 0.0, 0.0, 0.0]})
            CREATE (:Fact {id: 'owner', owner_id: 'ana', subject: 'user', predicate: 'has sister', object: 'Marta Ruiz', confidence: 0.9, created_at: datetime('2026-01-09T00:00:00Z')})
            CREATE (:Fact {id: 'possessive', owner_id: 'ana', subject: "user's brother", predicate: 'is called', object: 'Leo', confidence: 0.9, created_at: datetime('2026-01-01T12:00:00Z')})
            """)).ConsumeAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task With_an_embedding_the_owners_live_facts_naming_it_come_closest_first_without_their_embeddings()
    {
        var found = await _facts.FindOwnerMentioningAsync(["Marta"], [1f, 0f, 0f, 0f], ["pooled"], 10, Now, Ana);

        found.Select(f => f.FactId).Should().Equal(["near", "far", "unembedded", "owner"],
            "the closest first, those without an embedding last and oldest first; never pooled, closed, ended, merged, another owner's or shared");
        found.Should().OnlyContain(f => f.Embedding == null);
        (await _facts.FindOwnerMentioningAsync(["marta"], [1f, 0f, 0f, 0f], [], 1, Now, Ana)).Select(f => f.FactId)
            .Should().Equal(["near"]);
    }

    [Fact]
    public async Task Without_an_embedding_they_come_oldest_first_and_a_scope_without_an_owner_reads_nothing()
    {
        (await _facts.FindOwnerMentioningAsync(["user"], null, [], 10, Now, Ana)).Select(f => f.FactId)
            .Should().Equal(["possessive", "owner"]);
        (await _facts.FindOwnerMentioningAsync(["marta"], null, [], 10, Now, MemoryScope.Global)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_closest_read_ranks_every_live_fact_of_the_owner_by_similarity_with_no_name_filter()
    {
        var found = await _facts.FindOwnerClosestAsync([1f, 0f, 0f, 0f], ["pooled"], 20, Now, Ana);

        found.Select(f => f.FactId).Should().Equal(["near", "predicate", "far", "possessive", "unembedded", "owner"],
            "the closest first (ties oldest first), those without an embedding last and oldest first; never pooled (excluded), "
            + "closed, ended, merged, another owner's or shared");
        found.Should().OnlyContain(f => f.Embedding == null);
        (await _facts.FindOwnerClosestAsync([1f, 0f, 0f, 0f], [], 2, Now, Ana)).Select(f => f.FactId)
            .Should().Equal(["near", "pooled"], "the limit is honoured");
    }

    [Fact]
    public async Task Without_an_embedding_the_closest_read_is_oldest_first_and_a_scope_without_an_owner_reads_nothing()
    {
        (await _facts.FindOwnerClosestAsync(null, ["pooled", "near", "far"], 20, Now, Ana)).Select(f => f.FactId)
            .Should().Equal(["possessive", "unembedded", "predicate", "owner"]);
        (await _facts.FindOwnerClosestAsync(null, [], 20, Now, MemoryScope.Global)).Should().BeEmpty();
        (await _facts.FindOwnerClosestAsync(null, [], 0, Now, Ana)).Should().BeEmpty();
    }
}
