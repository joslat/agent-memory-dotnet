using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>
/// OwnerFirstEntityAndPreferenceSearch (G-14 extended): off, the entity and preference vector searches are the text they
/// always were; on, the head is the exact owner scan and every clause after it is the indexed query's.
/// </summary>
public sealed class OwnerFirstEntityPreferenceQueryTests
{
    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines);

    [Fact]
    public void The_option_is_off_by_default() =>
        new MemoryOptions().OwnerFirstEntityAndPreferenceSearch.Should().BeFalse();

    [Fact]
    public void Off_the_entity_search_text_is_what_it_was()
    {
        EntityQueries.SearchByVector(true, false, 50).Should().Be(Lines(
            "CALL db.index.vector.queryNodes('entity_embedding_idx', 50, $embedding)",
            "YIELD node, score",
            "WHERE score >= $minScore",
            "AND node.invalidated_at IS NULL",
            "AND node.merged_into IS NULL",
            "AND node.owner_id = $ownerId",
            "RETURN node, score",
            "ORDER BY score DESC",
            "LIMIT $limit"));
        EntityQueries.SearchByVector(true, true, 50).Should().Contain("AND (node.owner_id = $ownerId OR node.owner_id IS NULL)");
        EntityQueries.SearchByVector(true, true, 50, ownerScan: false).Should().Be(EntityQueries.SearchByVector(true, true, 50));
        EntityQueries.SearchByVector(true, false, 50, exactScore: true, ownerScan: false)
            .Should().Be(EntityQueries.SearchByVector(true, false, 50, exactScore: true));
    }

    [Fact]
    public void Off_the_preference_search_text_is_what_it_was()
    {
        PreferenceQueries.SearchByVector(true, false, 50).Should().Be(Lines(
            "CALL db.index.vector.queryNodes('preference_embedding_idx', 50, $embedding)",
            "YIELD node, score",
            "WHERE score >= $minScore",
            "AND node.invalidated_at IS NULL",
            "AND node.owner_id = $ownerId",
            "RETURN node, score",
            "ORDER BY score DESC",
            "LIMIT $limit"));
        PreferenceQueries.SearchByVector(true, true, 50).Should().Contain("AND (node.owner_id = $ownerId OR node.owner_id IS NULL)");
        PreferenceQueries.SearchByVector(true, true, 50, ownerScan: false).Should().Be(PreferenceQueries.SearchByVector(true, true, 50));
    }

    [Fact]
    public void Off_the_fact_scan_head_is_unchanged_by_the_new_shared_predicate_parameter()
    {
        new AgentMemory.Neo4j.Infrastructure.CypherBuilder().WithOwnerScan("Fact", true, "$embedding", "node").Build().Should().Be(Lines(
            "MATCH (node:Fact)",
            "WHERE (node.owner_id = $ownerId OR (node.owner_key = '*' AND node.owner_id IS NULL)) AND node.embedding IS NOT NULL AND size(node.embedding) = size($embedding)",
            "WITH node, vector.similarity.cosine(node.embedding, $embedding) AS score"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_the_entity_search_scans_the_owner_and_keeps_every_clause_after_the_head(bool includeShared)
    {
        var on = EntityQueries.SearchByVector(true, includeShared, 50, ownerScan: true);
        var sharedHalf = includeShared ? " OR (node.owner_key = '*' AND node.owner_id IS NULL)" : "";
        on.Should().Be(Lines(
            "MATCH (node:Entity)",
            $"WHERE {(includeShared ? "(" : "")}node.owner_id = $ownerId{sharedHalf}{(includeShared ? ")" : "")} AND node.embedding IS NOT NULL AND size(node.embedding) = size($embedding)",
            "WITH node, vector.similarity.cosine(node.embedding, $embedding) AS score",
            "WHERE score >= $minScore",
            "AND node.invalidated_at IS NULL",
            "AND node.merged_into IS NULL",
            "RETURN node, score",
            "ORDER BY score DESC",
            "LIMIT $limit"));
        on.Should().NotContain("queryNodes");
        // The scan is exact already: the exact-score switch changes nothing.
        EntityQueries.SearchByVector(true, includeShared, 50, exactScore: true, ownerScan: true).Should().Be(on);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void On_the_preference_search_scans_the_owner_and_reads_shared_as_owner_less(bool includeShared)
    {
        var on = PreferenceQueries.SearchByVector(true, includeShared, 50, ownerScan: true);
        on.Should().Be(Lines(
            "MATCH (node:Preference)",
            includeShared
                ? "WHERE (node.owner_id = $ownerId OR node.owner_id IS NULL) AND node.embedding IS NOT NULL AND size(node.embedding) = size($embedding)"
                : "WHERE node.owner_id = $ownerId AND node.embedding IS NOT NULL AND size(node.embedding) = size($embedding)",
            "WITH node, vector.similarity.cosine(node.embedding, $embedding) AS score",
            "WHERE score >= $minScore",
            "AND node.invalidated_at IS NULL",
            "RETURN node, score",
            "ORDER BY score DESC",
            "LIMIT $limit"));
        on.Should().NotContain("owner_key", "a preference carries no owner_key");
    }

    [Fact]
    public void On_the_rerank_and_projection_tail_is_the_indexed_querys()
    {
        var indexed = EntityQueries.SearchByVector(true, false, 50, recencyRerank: true, omitEmbedding: true);
        var scan = EntityQueries.SearchByVector(true, false, 50, recencyRerank: true, omitEmbedding: true, ownerScan: true);
        Tail(scan).Should().Be(Tail(indexed).Replace("AND node.owner_id = $ownerId" + Environment.NewLine, ""));
        var prefIndexed = PreferenceQueries.SearchByVector(true, false, 50, recencyRerank: true, omitEmbedding: true);
        var prefScan = PreferenceQueries.SearchByVector(true, false, 50, recencyRerank: true, omitEmbedding: true, ownerScan: true);
        Tail(prefScan).Should().Be(Tail(prefIndexed).Replace("AND node.owner_id = $ownerId" + Environment.NewLine, ""));

        static string Tail(string cypher) => cypher[cypher.IndexOf("WHERE score >= $minScore", StringComparison.Ordinal)..];
    }

    [Fact]
    public void The_scan_queries_are_fingerprinted_apart_from_the_indexed_ones()
    {
        CypherQueryRegistry.FingerprintFor(EntityQueries.SearchByVector(true, true, 50, ownerScan: true))
            .Should().Be("EntityQueries.SearchByVectorOwnerFirst");
        CypherQueryRegistry.FingerprintFor(PreferenceQueries.SearchByVector(true, false, 50, ownerScan: true))
            .Should().Be("PreferenceQueries.SearchByVectorOwnerFirst");
        CypherQueryRegistry.FingerprintFor(EntityQueries.SearchByVector(true, true, 50)).Should().Be("EntityQueries.SearchByVector");
        CypherQueryRegistry.FingerprintFor(PreferenceQueries.SearchByVector(true, true, 50)).Should().Be("PreferenceQueries.SearchByVector");
    }

    [Fact]
    public void The_counts_are_capped_seeks_per_label()
    {
        EntityQueries.CountOwnerEntitiesCapped.Should().Contain("(e:Entity {owner_id: $ownerId})").And.Contain("LIMIT $cap");
        EntityQueries.CountSharedEntitiesCapped.Should().Contain("(e:Entity {owner_key: '*'})").And.Contain("e.owner_id IS NULL").And.Contain("LIMIT $cap");
        PreferenceQueries.CountOwnerPreferencesCapped.Should().Contain("(p:Preference {owner_id: $ownerId})").And.Contain("LIMIT $cap");
        PreferenceQueries.CountSharedPreferencesCapped.Should().Contain("p.owner_id IS NULL").And.Contain("LIMIT $cap");
    }

    // ── the plan, without a database ──────────────────────────────────────────

    private static async Task<(OwnerFirstSearchPlan Plan, int OwnerCounts, int SharedCounts)> Plan(
        string owner, bool shared, int threshold, int ownerRows, int sharedRows)
    {
        int o = 0, s = 0;
        var plan = await OwnerFirstPlanner.DecideAsync(owner, shared, threshold,
            () => { o++; return Task.FromResult(ownerRows); }, () => { s++; return Task.FromResult(sharedRows); });
        return (plan, o, s);
    }

    [Fact]
    public async Task A_small_owner_is_scanned_and_a_large_one_keeps_the_index()
    {
        (await Plan("a", false, 500, 24, 0)).Plan.Should().Be(OwnerFirstSearchPlan.Scan);
        (await Plan("a", false, 500, 500, 0)).Plan.Should().Be(OwnerFirstSearchPlan.Scan, "exactly the threshold is still small");
        (await Plan("a", false, 500, 501, 0)).Plan.Should().Be(OwnerFirstSearchPlan.Index);
    }

    [Fact]
    public async Task Shared_rows_ride_in_the_scan_only_while_the_shared_corpus_is_small()
    {
        (await Plan("a", true, 500, 24, 10)).Plan.Should().Be(OwnerFirstSearchPlan.Scan);
        (await Plan("a", true, 500, 24, 501)).Plan.Should().Be(OwnerFirstSearchPlan.ScanOwnerPlusIndex);
        (await Plan("a", true, 500, 501, 10)).Plan.Should().Be(OwnerFirstSearchPlan.Index);
    }

    [Fact]
    public async Task Counts_are_asked_only_when_they_can_change_the_answer()
    {
        var noShared = await Plan("a", false, 500, 24, 0);
        noShared.SharedCounts.Should().Be(0, "shared rows are not in scope");
        var large = await Plan("a", true, 500, 900, 0);
        large.SharedCounts.Should().Be(0, "a large owner uses the index whatever the shared corpus holds");
    }

    [Fact]
    public async Task A_zero_threshold_or_the_shared_key_as_owner_never_scans_and_never_counts()
    {
        var off = await Plan("a", true, 0, 1, 1);
        off.Should().Be((OwnerFirstSearchPlan.Index, 0, 0));
        var star = await Plan("*", true, 500, 1, 1);
        star.Should().Be((OwnerFirstSearchPlan.Index, 0, 0));
    }
}
