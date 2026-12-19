using AgentMemory.Core.Resolution;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// LIB-REGEX-TIMEOUT: identity's name patterns are bounded so that a pathological input cannot hang a write, but a bound a
/// busy host can reach on an ordinary turn fails the whole ingestion (19 December 2026: two identity integration cases
/// failed with a match timeout at 50 ms while a replay loaded the machine; both pass alone). One shared bound, wide enough
/// for a loaded host.
/// </summary>
public sealed class IdentityPatternTimeoutTests
{
    [Fact]
    public void The_identity_pattern_bound_tolerates_a_loaded_host() =>
        IdentityPatterns.Timeout.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));

    [Fact]
    public void A_relation_cue_is_still_read_with_the_wider_bound() =>
        IdentityRelationCue.InTurn("My mum, Marta, came over.", ["Marta"]).Should().Contain("mother");
}
