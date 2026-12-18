using AgentMemory.Core.Memory;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Memory;

public sealed class PersonActionEvidenceTests
{
    [Theory]
    [InlineData("repair", "repairs")]
    [InlineData("carry", "carries")]
    [InlineData("mix", "mixes")]
    [InlineData("wash", "washes")]
    [InlineData("buy", "buys")]
    [InlineData("pass", "passes")]
    public void Embedded_and_direct_requests_cover_the_same_regular_denials(string verb, string inflected)
    {
        string[] denials = ["does not " + verb, "doesn't " + verb, "doesn’t " + verb,
            "never " + inflected, "no longer " + inflected];
        PersonActionEvidence.Denials(verb).Should().Contain(denials);
        var embedded = PersonActionEvidence.Denials(inflected);
        embedded.Should().Contain(denials);
        embedded.Should().NotContain("does not replace");
        embedded.Should().OnlyHaveUniqueItems();
        embedded.Length.Should().BeLessThanOrEqualTo(16);
    }
}
