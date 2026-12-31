using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Queries;

/// <summary>The identity contract check's report shape, and the names its reads rely on (B-CONTRACT-1).</summary>
public sealed class IdentityContractReportTests
{
    private static IdentityInvariantResult Result(string id, long? violations, IdentityInvariantCountability countability = IdentityInvariantCountability.Full) =>
        new() { Id = id, Countability = countability, Violations = violations };

    [Fact]
    public void The_report_is_read_by_invariant_and_totals_only_what_was_counted()
    {
        var report = new IdentityContractReport
        {
            Invariants = [Result("I1", 2, IdentityInvariantCountability.Partial), Result("I2", 3), Result("I4", null, IdentityInvariantCountability.None)]
        };

        report["I2"].Violations.Should().Be(3);
        report["I4"].Violations.Should().BeNull();
        report.TotalViolations.Should().Be(5, "an uncounted invariant adds nothing");
        report.Invoking(r => r["I9"]).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void An_uncounted_invariant_names_why_with_a_fixed_code()
    {
        new IdentityInvariantResult { Id = "I4", Countability = IdentityInvariantCountability.None, ReasonCode = "needs_authority_rank" }
            .Counts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("SubjectNotSaid", "source_message_ids", "c CONTAINS trim(f.subject)")]
    [InlineData("DecisionsWithoutProofClass", "proof_class", "IdentityDecision")]
    [InlineData("ClosesWithoutPremise", "CLOSED_ON", "ClosurePremise")]
    [InlineData("SubjectsBoundOrHeld", "identity_fact_role = 'Subject'", "UnresolvedMention")]
    public void Each_read_names_what_the_invariant_reads(string name, string first, string second)
    {
        var query = (string)typeof(IdentityContractQueries).GetField(name,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

        query.Should().Contain(first).And.Contain(second);
        query.Should().NotContain("SET ").And.NotContain("CREATE ").And.NotContain("MERGE ").And.NotContain("DELETE ");
    }
}
