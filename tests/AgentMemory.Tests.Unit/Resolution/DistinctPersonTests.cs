using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class DistinctPersonTests
{
    private const string Name = "Renata Silva";
    private const string Text = "A different Renata Silva designs kites.";
    private static ExtractedFact Claim(string name = Name) => new()
    {
        Subject = name, Predicate = "designs", Object = "kites",
        SourceQuoteStart = 0, SourceQuoteEnd = Text.Length, Confidence = 0.9
    };

    [Fact]
    public void The_extra_observation_is_opt_in_and_carries_no_reference()
    {
        new IdentityResolutionOptions().RetainDistinctPersonMentions.Should().BeFalse();
        var candidate = IdentityIngestion.FindDistinctPerson(Text, [Claim()], []);
        candidate.Should().NotBeNull();
        candidate!.Name.Should().Be(Name);
        candidate.Reference.Should().BeNull();
        candidate.Aliases.Should().BeEmpty();
    }

    [Fact]
    public void The_distinction_must_be_inside_the_quote_of_a_current_fact()
    {
        var claim = Claim();
        void Refuse(ExtractedFact fact) => IdentityIngestion.FindDistinctPerson(Text, [fact], []).Should().BeNull();
        Refuse(claim with { SourceQuoteStart = Text.IndexOf(Name, StringComparison.Ordinal) });
        Refuse(claim with { SourceQuoteEnd = 8 });
        Refuse(claim with { SourceQuoteEnd = Text.Length + 1 });
        Refuse(claim with { SourceQuoteStart = -1 });
        Refuse(claim with { ValidUntil = DateTimeOffset.UnixEpoch });
        Refuse(claim with { OccurredOn = DateTimeOffset.UnixEpoch });
        Refuse(claim with { Subject = "Renata" });
        Refuse(claim with { Subject = "Renata Sil" });
        Refuse(claim with { Subject = "Renata Silva Reyes" });
    }

    [Fact]
    public void Two_distinctions_are_not_settled_by_the_order_of_the_claims()
    {
        const string also = Text + " Another Dana Rossi designs kites.";
        var one = Claim();
        var two = Claim("Dana Rossi") with { SourceQuoteEnd = also.Length };
        IdentityIngestion.FindDistinctPerson(also, [one, two], []).Should().BeNull();
        IdentityIngestion.FindDistinctPerson(also, [two, one], []).Should().BeNull();
    }
}
