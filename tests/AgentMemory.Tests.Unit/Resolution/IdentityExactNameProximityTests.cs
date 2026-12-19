using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The sole-exact-name join waits while another candidate, nominated only because they were mentioned in a nearby turn,
/// is still under review, and while two stored people hold the name.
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

    private static EntityIdentityPolicy Policy() => new()
    {
        AllowContextualConfirmation = true, ReviewContextRootedCandidates = true, JoinSoleExactNameCandidate = true,
    };

    private static ExtractedEntity Mention(string name = "Nadia Ferreira") => new() { Name = name, Type = "PERSON" };

    private static IdentityPolicyResult Evaluate(EntityIdentityPolicy policy, params IdentityCandidate[] candidates) =>
        IdentityPolicy.Evaluate(Mention(), candidates, new EntityIdentityResolutionContext(), policy,
            MemoryScope.For("owner-a", includeShared: false));

    [Fact]
    public void A_nearby_nominee_holds_the_decision_open()
    {
        var result = Evaluate(Policy(),
            Person(Holder, "Nadia Ferreira"), Person(Nearby, "Tomas Brandt", contextRooted: true));

        result.Decision.Should().Be(IdentityDecisionKind.Pending);
        result.PendingEntityIds.Should().BeEquivalentTo([Holder, Nearby]);
    }

    [Fact]
    public void Two_named_holders_stay_open_whatever_proximity_adds()
    {
        var result = Evaluate(Policy(),
            Person(Holder, "Nadia Ferreira"), Person("person-second", "Nadia Ferreira"),
            Person(Nearby, "Tomas Brandt", contextRooted: true));

        result.Decision.Should().Be(IdentityDecisionKind.Pending);
    }
}
