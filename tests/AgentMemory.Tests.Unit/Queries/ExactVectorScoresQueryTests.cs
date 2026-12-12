using System.Text.RegularExpressions;
using AgentMemory.Neo4j.Queries;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>
/// R9-EXACT-VECTOR-SCORES: with the switch on, each vector-index search replaces the index's quantized score with the exact
/// cosine right after the index head, before any filter reads the score; off, the query text is what it was (the Cypher
/// snapshot pins the off form byte for byte).
/// </summary>
public sealed class ExactVectorScoresQueryTests
{
    private const string Rescore = "vector.similarity.cosine(node.embedding, $embedding) AS score";

    public static TheoryData<string, string, string> Searches => new()
    {
        { "entity", EntityQueries.SearchByVector(true, false, 50, exactScore: true), EntityQueries.SearchByVector(true, false, 50) },
        { "entity, filtered index", EntityQueries.SearchByVector(true, false, 50, filteredOwner: true, exactScore: true),
            EntityQueries.SearchByVector(true, false, 50, filteredOwner: true) },
        { "preference", PreferenceQueries.SearchByVector(true, false, 50, exactScore: true), PreferenceQueries.SearchByVector(true, false, 50) },
        { "fact", FactQueries.SearchByVector(true, false, 50, exactScore: true), FactQueries.SearchByVector(true, false, 50) },
        { "fact, filtered index", FactQueries.SearchByVector(true, false, 50, filteredOwner: true, exactScore: true),
            FactQueries.SearchByVector(true, false, 50, filteredOwner: true) },
        { "identity candidates", IdentityEvidenceQueries.VectorIds(true, false, exactScore: true), IdentityEvidenceQueries.VectorIds(true, false) },
    };

    [Theory]
    [MemberData(nameof(Searches))]
    public void On_the_score_is_recomputed_once_before_the_first_filter_reads_it(string search, string on, string off)
    {
        on.Should().Contain("WITH node, " + Rescore, search);
        CountOf(on, Rescore).Should().Be(1, search);
        on.IndexOf(Rescore, StringComparison.Ordinal).Should().BeLessThan(FirstScoreFilter(on), $"{search}: no filter may read the index's score");
        off.Should().NotContain(Rescore, $"{search}: off, the query is unchanged");
        Regex.Replace(on, @"WITH node, vector\.similarity\.cosine\(node\.embedding, \$embedding\) AS score\r?\n", "").Should().Be(off, $"{search}: the switch adds one line and nothing else");
    }

    [Fact]
    public void The_owner_scan_is_exact_already_and_the_switch_leaves_it_alone()
    {
        FactQueries.SearchByVector(true, false, 50, ownerScan: true, exactScore: true)
            .Should().Be(FactQueries.SearchByVector(true, false, 50, ownerScan: true));
    }

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static int FirstScoreFilter(string cypher)
    {
        var candidates = new[] { "score >= $minScore", "WITH collect({node: node, score: score})" }
            .Select(part => cypher.IndexOf(part, StringComparison.Ordinal)).Where(at => at >= 0).ToList();
        return candidates.Count == 0 ? int.MaxValue : candidates.Min();
    }
}
