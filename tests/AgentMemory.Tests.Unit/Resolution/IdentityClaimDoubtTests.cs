using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// Doubt about what a person did is not doubt about who they are. With
/// <see cref="IdentityResolutionOptions.SeparateClaimDoubtFromIdentity"/>, a hedged statement still links the sole holder
/// of the full name, and the hedge stays with the claim. Doubt about who is meant, a disputed correction and a namesake
/// introduction still keep the decision waiting.
/// </summary>
public sealed class IdentityClaimDoubtTests
{
    private const string Holder = "person-holder";

    private static IdentityCandidate Person(string id, string name) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = "PERSON", OwnerId = "owner-a", Confidence = 1,
            SourceMessageIds = ["earlier"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        EvidenceComplete = true,
    };

    private static EntityIdentityPolicy Policy(bool separate) => new()
    {
        AllowContextualConfirmation = true, ReviewContextRootedCandidates = true, JoinSoleExactNameCandidate = true,
        ExactNameIgnoresProximityCandidates = true, ExactNameIgnoresClaimHedges = separate,
    };

    private static IdentityPolicyResult Evaluate(string text, bool separate) =>
        IdentityPolicy.Evaluate(new ExtractedEntity { Name = "Nadia Ferreira", Type = "PERSON" }, [Person(Holder, "Nadia Ferreira")],
            new EntityIdentityResolutionContext
            {
                SourceMessageIds = ["now"], Sources = [new() { SourceId = "now", Text = text, OriginIds = ["now"] }]
            },
            Policy(separate), MemoryScope.For("owner-a", includeShared: false));

    [Theory]
    [InlineData("Maybe Nadia Ferreira repairs boats now.")]
    [InlineData("Nadia Ferreira repairs boats, apparently.")]
    [InlineData("Nadia Ferreira sells candles, if memory serves.")]
    [InlineData("I think Nadia Ferreira might teach piano.")]
    public void A_hedged_claim_links_its_person_when_doubt_is_kept_with_the_claim(string text)
    {
        var separated = Evaluate(text, separate: true);
        separated.Decision.Should().Be(IdentityDecisionKind.Confirmed);
        separated.ConfirmedEntityId.Should().Be(Holder);
        separated.Reasons[Holder].Should().Be(IdentityPolicy.ExactNameSoleCandidate);

        Evaluate(text, separate: false).Decision.Should().Be(IdentityDecisionKind.Pending);
    }

    [Theory]
    [InlineData("I'm not sure it was the same Nadia Ferreira.")]
    [InlineData("Maybe it was someone else, not that Nadia Ferreira.")]
    [InlineData("Another Nadia Ferreira, a pilot, repairs boats.")]
    public void Doubt_about_who_is_meant_still_waits(string text)
    {
        Evaluate(text, separate: true).Decision.Should().Be(IdentityDecisionKind.Pending);
    }

    [Fact]
    public void The_option_sets_the_person_policy_only_with_exact_name_links()
    {
        new IdentityResolutionOptions { LinkPeopleByExactName = true, SeparateClaimDoubtFromIdentity = true }
            .ApplyConversationalPolicies().Policies["PERSON"].ExactNameIgnoresClaimHedges.Should().BeTrue();
        new IdentityResolutionOptions { LinkPeopleByExactName = true }
            .ApplyConversationalPolicies().Policies["PERSON"].ExactNameIgnoresClaimHedges.Should().BeFalse();
        var alone = new IdentityResolutionOptions { SeparateClaimDoubtFromIdentity = true }.ApplyConversationalPolicies();
        alone.Policies.Values.Should().OnlyContain(p => !p.ExactNameIgnoresClaimHedges);

        IdentityConfiguration.Capture(new IdentityResolutionOptions { LinkPeopleByExactName = true, SeparateClaimDoubtFromIdentity = true },
                active: true, contextRootedLookup: true)
            .PolicyFor("PERSON").ExactNameIgnoresClaimHedges.Should().BeTrue();
    }

    [Fact]
    public void An_option_that_is_off_is_not_written_into_a_stored_policy()
    {
        System.Text.Json.JsonSerializer.Serialize(Policy(separate: false))
            .Should().NotContain(nameof(EntityIdentityPolicy.ExactNameIgnoresClaimHedges));
    }
}
