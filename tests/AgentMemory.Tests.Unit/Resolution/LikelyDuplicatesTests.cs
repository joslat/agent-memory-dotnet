using AgentMemory.Core.Resolution;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// RM-311, the duplicate entity counter (after Neo4j agent-memory's stats query and the known-names design, section 5):
/// per owner and type, the pairs of live entities that are probably one thing, each with why. Pairs, not verdicts; a pair
/// an open identity proposal already holds is left out, since the review queue counts it.
/// </summary>
public sealed class LikelyDuplicatesTests
{
    private static LikelyDuplicates.Row Row(string id, string name, string type = "PERSON", string owner = "ama", params string[] aliases) =>
        new(id, owner, type, name, aliases);

    private static IEnumerable<(string, string, string)> Pairs(IEnumerable<LikelyDuplicates.Row> rows,
        IEnumerable<(string, string)>? held = null) =>
        LikelyDuplicates.Find(rows, held).Select(p => (p.FirstId, p.SecondId, p.Reason));

    [Fact]
    public void Two_entities_whose_names_are_equal_once_case_accents_punctuation_and_a_leading_the_are_folded_are_a_pair() =>
        Pairs([Row("a", "José García"), Row("b", "jose garcia."), Row("c", "The Eagles", "ORGANIZATION"),
               Row("d", "eagles", "ORGANIZATION")])
            .Should().BeEquivalentTo([("a", "b", "same-name"), ("c", "d", "same-name")]);

    [Fact]
    public void An_alias_of_one_that_is_the_other_s_name_is_a_pair() =>
        Pairs([Row("a", "Beatriz Molina", aliases: "Bea"), Row("b", "Bea")])
            .Should().Equal(("a", "b", "alias"));

    [Fact]
    public void A_one_word_name_that_is_a_word_of_another_name_is_a_pair_but_two_full_names_sharing_a_word_are_not() =>
        Pairs([Row("a", "Priya"), Row("b", "Priya Nair"), Row("c", "Priya Shah"), Row("d", "Al"), Row("e", "Al Green")])
            .Should().BeEquivalentTo([("a", "b", "partial-name"), ("a", "c", "partial-name")],
                "a short word (two letters) is too common to pair on, and Nair and Shah are two people");

    [Fact]
    public void Names_nearly_spelled_the_same_are_a_pair() =>
        Pairs([Row("a", "Kwabena Mensah"), Row("b", "Kwabena Mensa"), Row("c", "Kwame Mensah")])
            .Should().Equal(("a", "b", "similar-name"));

    [Fact]
    public void Two_owners_or_two_types_never_pair() =>
        Pairs([Row("a", "Rocky"), Row("b", "Rocky", owner: "kofi"), Row("c", "Rocky", type: "OBJECT")])
            .Should().BeEmpty();

    [Fact]
    public void Each_pair_is_counted_once_with_its_strongest_reason_and_its_ids_in_order() =>
        Pairs([Row("b", "Esi Quaye", aliases: "Esi Quaye"), Row("a", "Esi Quaye")])
            .Should().Equal(("a", "b", "same-name"));

    [Fact]
    public void A_pair_an_open_proposal_already_holds_is_left_out() =>
        Pairs([Row("a", "Rocky"), Row("b", "Rocky"), Row("c", "Rocky")], held: [("c", "a")])
            .Should().BeEquivalentTo([("a", "b", "same-name"), ("b", "c", "same-name")]);

    [Fact]
    public void Empty_or_blank_names_pair_with_nothing() =>
        Pairs([Row("a", ""), Row("b", "  "), Row("c", "...")]).Should().BeEmpty();
}
