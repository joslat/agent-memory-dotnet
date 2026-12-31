using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>
/// OWNERFIRST-ID: the switch is off by default; on, only an owner-only lookup for an owner within the threshold scans the
/// owner's own entities, and the owner-scan queries never touch the store-wide indexes.
/// </summary>
public sealed class OwnerFirstIdentityCandidatesQueryTests
{
    [Fact]
    public void The_option_is_off_by_default() =>
        new MemoryOptions().OwnerFirstIdentityCandidates.Should().BeFalse();

    [Theory]
    [InlineData(500, true, false, 0, true)]
    [InlineData(500, true, false, 500, true)]
    [InlineData(500, true, false, 501, false)]
    [InlineData(500, true, true, 10, false)]
    [InlineData(500, false, true, 10, false)]
    [InlineData(0, true, false, 10, false)]
    public void Only_an_owner_only_lookup_within_the_threshold_scans(int threshold, bool owned, bool shared, int own, bool scan) =>
        Neo4jIdentityEvidenceRepository.UseOwnerScan(threshold, owned, shared, own).Should().Be(scan);

    [Fact]
    public void The_owner_scan_queries_read_no_index_and_only_this_owners_entities()
    {
        foreach (var query in new[] { IdentityEvidenceQueries.OwnScanLexicalIds, IdentityEvidenceQueries.OwnScanVectorIds,
                     IdentityEvidenceQueries.CountOwnEntitiesCapped })
        {
            query.Should().NotContain("queryNodes");
            query.Should().Contain("e.owner_id = $ownerId");
            query.Should().NotContain("owner_key = '*'");
        }
        IdentityEvidenceQueries.OwnScanLexicalIds.Should().Contain("RETURN 0 AS pool, [] AS pooled, collect(");
        IdentityEvidenceQueries.OwnScanVectorIds.Should().Contain("vector.similarity.cosine(e.embedding, $embedding)");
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
