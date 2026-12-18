using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// A person named in full is the one stored holder of that exact name, even when the extraction window also nominated
/// someone else only because they were mentioned in a nearby turn. Turn proximity says nothing about which named person
/// is meant. A nominee who shares the name, an explicit namesake introduction and every veto still stop the join.
/// </summary>
public sealed class IdentityExactNameProximityTests
{
    private const string Holder = "person-holder";
    private const string Nearby = "person-nearby";

    private static IdentityCandidate Person(string id, string name, bool contextRooted = false) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = "PERSON", OwnerId = "owner-a", Confidence = 1,
            SourceMessageIds = ["earlier"], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        EvidenceComplete = true,
        Signals = new() { ContextRooted = contextRooted },
    };

    private static EntityIdentityPolicy Policy(bool ignoreProximity) => new()
    {
        AllowContextualConfirmation = true, ReviewContextRootedCandidates = true, JoinSoleExactNameCandidate = true,
        ExactNameIgnoresProximityCandidates = ignoreProximity,
    };

    private static ExtractedEntity Mention(string name = "Nadia Ferreira") => new() { Name = name, Type = "PERSON" };

    private static IdentityPolicyResult Evaluate(EntityIdentityPolicy policy, params IdentityCandidate[] candidates) =>
        IdentityPolicy.Evaluate(Mention(), candidates, new EntityIdentityResolutionContext(), policy,
            MemoryScope.For("owner-a", includeShared: false));

    [Fact]
    public void A_differently_named_nominee_from_a_nearby_turn_does_not_make_an_exact_full_name_ambiguous()
    {
        var result = Evaluate(Policy(ignoreProximity: true),
            Person(Holder, "Nadia Ferreira"), Person(Nearby, "Tomas Brandt", contextRooted: true));

        result.Decision.Should().Be(IdentityDecisionKind.Confirmed);
        result.ConfirmedEntityId.Should().Be(Holder);
        result.Reasons[Holder].Should().Be(IdentityPolicy.ExactNameSoleCandidate);
    }

    [Theory]
    [InlineData("Maybe Nadia Ferreira repairs boats now.", false)]
    [InlineData("I'm not sure it was the same Nadia Ferreira.", false)]
    [InlineData("Nadia Ferreira repairs boats, not bikes.", true)]
    [InlineData("Sorry, my mistake: Nadia Ferreira repairs boats.", true)]
    public void A_name_only_link_waits_when_the_statement_doubts_it(string text, bool linked)
    {
        var context = new EntityIdentityResolutionContext
        {
            SourceMessageIds = ["now"], Sources = [new() { SourceId = "now", Text = text, OriginIds = ["now"] }]
        };
        var result = IdentityPolicy.Evaluate(Mention(), [Person(Holder, "Nadia Ferreira"), Person(Nearby, "Tomas Brandt", contextRooted: true)],
            context, Policy(ignoreProximity: true), MemoryScope.For("owner-a", includeShared: false));

        result.Decision.Should().Be(linked ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
    }

    [Fact]
    public void Without_the_option_the_nearby_nominee_still_holds_the_decision_open()
    {
        var result = Evaluate(Policy(ignoreProximity: false),
            Person(Holder, "Nadia Ferreira"), Person(Nearby, "Tomas Brandt", contextRooted: true));

        result.Decision.Should().Be(IdentityDecisionKind.Pending);
        result.PendingEntityIds.Should().BeEquivalentTo([Holder, Nearby]);
    }

    [Theory]
    [InlineData("Nadia Ferreira")]
    [InlineData("Nadia Ferreira Costa")]
    [InlineData("Nadia")]
    public void A_nearby_nominee_that_shares_the_name_still_blocks_the_join(string nearbyName)
    {
        var result = Evaluate(Policy(ignoreProximity: true),
            Person(Holder, "Nadia Ferreira"), Person(Nearby, nearbyName, contextRooted: true));

        result.Decision.Should().NotBe(IdentityDecisionKind.Confirmed);
    }

    [Fact]
    public void Two_named_holders_stay_open_whatever_proximity_adds()
    {
        var result = Evaluate(Policy(ignoreProximity: true),
            Person(Holder, "Nadia Ferreira"), Person("person-second", "Nadia Ferreira"),
            Person(Nearby, "Tomas Brandt", contextRooted: true));

        result.Decision.Should().Be(IdentityDecisionKind.Pending);
    }

    [Fact]
    public void The_option_sets_the_person_policy_only_in_both_configuration_modes()
    {
        var explicitMode = new IdentityResolutionOptions { LinkPeopleByExactName = true }.ApplyConversationalPolicies();
        explicitMode.Policies["PERSON"].Should().Match<EntityIdentityPolicy>(p => p.JoinSoleExactNameCandidate &&
            p.ExactNameIgnoresProximityCandidates && p.AllowContextualConfirmation && p.ReviewContextRootedCandidates);
        explicitMode.Policies.Where(p => p.Key != "PERSON")
            .Should().OnlyContain(p => !p.Value.JoinSoleExactNameCandidate && !p.Value.ExactNameIgnoresProximityCandidates);

        var automatic = IdentityConfiguration.Capture(new IdentityResolutionOptions { LinkPeopleByExactName = true },
            active: true, contextRootedLookup: true);
        automatic.PolicyFor("PERSON").Should().Match<EntityIdentityPolicy>(p => p.JoinSoleExactNameCandidate &&
            p.ExactNameIgnoresProximityCandidates);
        IdentityConfiguration.Capture(new IdentityResolutionOptions(), active: true, contextRootedLookup: true).PolicyFor("PERSON")
            .Should().Match<EntityIdentityPolicy>(p => !p.JoinSoleExactNameCandidate && !p.ExactNameIgnoresProximityCandidates);
    }

    [Fact]
    public void An_option_that_is_off_is_not_written_into_a_stored_policy()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Policy(ignoreProximity: false));

        json.Should().NotContain(nameof(EntityIdentityPolicy.ExactNameIgnoresProximityCandidates));
    }
}
