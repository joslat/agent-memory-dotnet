using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// KEYED-CLOSE: the rule a writer's named close reads host-verified keys by is the one a join is vetoed on. Two people are
/// proved apart only by complete keys in one namespace whose identity property differs; anything less proves nothing.
/// </summary>
public sealed class IdentityKeysConflictTests
{
    private static readonly EntityIdentityPolicy Staff = new() { IdentityProperties = ["employee"] };

    private static VerifiedIdentityKey Key(string employee, string space = "staff", string property = "employee") => new()
    {
        Namespace = space, Authority = "directory", SourceId = space + ":" + employee,
        Values = new Dictionary<string, string> { [property] = employee }
    };

    [Fact]
    public void Different_employee_numbers_in_one_namespace_conflict() =>
        IdentityPolicy.KeysConflict([Key("A")], [Key("B")], Staff).Should().BeTrue();

    [Fact]
    public void The_same_employee_number_does_not_conflict() =>
        IdentityPolicy.KeysConflict([Key("A")], [Key("A")], Staff).Should().BeFalse();

    [Fact]
    public void Keys_in_different_namespaces_prove_nothing() =>
        IdentityPolicy.KeysConflict([Key("A", "staff")], [Key("B", "club")], Staff).Should().BeFalse();

    [Fact]
    public void A_key_without_the_identity_property_proves_nothing() =>
        IdentityPolicy.KeysConflict([Key("A")], [Key("B", property: "badge")], Staff).Should().BeFalse();

    [Fact]
    public void No_keys_on_one_side_prove_nothing()
    {
        IdentityPolicy.KeysConflict([Key("A")], [], Staff).Should().BeFalse();
        IdentityPolicy.KeysConflict([], [Key("B")], Staff).Should().BeFalse();
    }

    [Fact]
    public void A_policy_without_identity_properties_compares_nothing() =>
        IdentityPolicy.KeysConflict([Key("A")], [Key("B")], new EntityIdentityPolicy()).Should().BeFalse();

    [Fact]
    public void One_conflicting_pair_is_a_conflict_beside_an_agreeing_one() =>
        IdentityPolicy.KeysConflict([Key("A"), Key("X", "club")], [Key("B"), Key("X", "club")], Staff).Should().BeTrue();
}
