using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>
/// OWNERFIRST-ID: the switch is off by default; on, an owner's lookup whose scope is within the threshold scans that scope
/// (the owner's entities, with the shared ones when included, never another owner's), and the scan queries never touch the
/// store-wide indexes.
/// </summary>
public sealed class OwnerFirstIdentityCandidatesQueryTests
{
    [Fact]
    public void The_option_is_off_by_default() =>
        new MemoryOptions().OwnerFirstIdentityCandidates.Should().BeFalse();

    [Theory]
    [InlineData(500, true, 0, true)]
    [InlineData(500, true, 500, true)]
    [InlineData(500, true, 501, false)]
    [InlineData(500, false, 10, false)]
    [InlineData(0, true, 10, false)]
    public void Only_an_owners_lookup_within_the_threshold_scans(int threshold, bool owned, int scopeEntities, bool scan) =>
        Neo4jIdentityEvidenceRepository.UseOwnerScan(threshold, owned, scopeEntities).Should().Be(scan);

    [Fact]
    public void The_owner_scan_queries_read_no_index_and_only_this_owners_entities()
    {
        foreach (var shared in new[] { false, true })
            foreach (var query in new[] { IdentityEvidenceQueries.OwnScanLexicalIds(shared), IdentityEvidenceQueries.OwnScanVectorIds(shared),
                         IdentityEvidenceQueries.CountOwnEntitiesCapped(shared) })
            {
                query.Should().NotContain("queryNodes");
                query.Should().StartWith("MATCH (e:Entity) WHERE " + IdentityEvidenceQueries.OwnScope(true, shared));
                if (shared) query.Should().Contain("(e.owner_key = '*' AND e.owner_id IS NULL)");
                else query.Should().NotContain("owner_key = '*'");
            }
        foreach (var shared in new[] { false, true })
            foreach (var query in new[] { IdentityEvidenceQueries.OwnScanLexicalIds(shared), IdentityEvidenceQueries.OwnScanVectorIds(shared) })
            {
                // One row whatever matches: the list is collected with no grouping key, then the constant columns are added.
                query.Should().Contain("WITH collect({id: e.id, score: ");
                query.Should().Contain("RETURN 0 AS pool, [] AS pooled, scanned");
                query.Should().NotContain("RETURN 0 AS pool, [] AS pooled, collect(");
            }
        IdentityEvidenceQueries.OwnScanVectorIds(false).Should().Contain("vector.similarity.cosine(e.embedding, $embedding)");
    }

    [Fact]
    public void Off_the_index_routes_are_what_they_were()
    {
        IdentityEvidenceQueries.LexicalIds(true, false).Should().StartWith(
            "CALL db.index.fulltext.queryNodes('entity_name', $lucene, {limit: $poolLimit}) YIELD node, score");
        IdentityEvidenceQueries.VectorIds(true, false).Should().StartWith(
            "CALL db.index.vector.queryNodes('entity_embedding_idx', $poolLimit, $embedding) YIELD node, score");
    }
}
