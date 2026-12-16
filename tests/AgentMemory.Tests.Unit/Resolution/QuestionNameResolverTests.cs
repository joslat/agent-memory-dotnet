using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// R9-QUESTION-RESOLVE: which holder of a contested name the question means, by its title or the relation it gives, or
/// nobody. A pick needs exactly one fit, so holder order never decides; doubt leaves the name unresolved.
/// </summary>
public sealed class QuestionNameResolverTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 21, 0, 0, TimeSpan.Zero);

    private static QuestionNameResolver.Holder H(string id, string[] known, bool confirmed = true, string[]? paired = null, string[]? aliases = null) =>
        new(new Entity { EntityId = id, Name = "Ana " + id, Type = "PERSON", Aliases = aliases ?? [], Confidence = 1, CreatedAtUtc = At },
            confirmed, known.ToHashSet(StringComparer.Ordinal), paired ?? []);

    private static QuestionNameResolver.Resolution Resolve(string question, string? title, params QuestionNameResolver.Holder[] holders) =>
        QuestionNameResolver.Resolve(question, new PersonMentions.ContestedName("ana", [.. holders.Select(h => h.Entity.EntityId)], title, 0),
            holders.ToDictionary(h => h.Entity.EntityId, StringComparer.Ordinal));

    [Fact]
    public void A_partial_holder_set_cannot_establish_a_unique_title_or_relation()
    {
        var asked = new PersonMentions.ContestedName("ana", ["ruiz", "gomez"], "aunt", 0);
        var present = new Dictionary<string, QuestionNameResolver.Holder>
        {
            ["ruiz"] = H("ruiz", ["aunt"], aliases: ["Aunt Ana"])
        };
        var result = QuestionNameResolver.Resolve("Where does Aunt Ana live?", asked, present);
        result.Chosen.Should().BeNull();
        result.Different.Should().BeEmpty();
        result.Code.Should().Be(QuestionNameResolver.Skipped);
    }

    [Fact]
    public void A_relation_one_holder_is_known_by_picks_them_and_rules_out_the_one_known_otherwise()
    {
        var r = Resolve("Where does my sister Ana live?", null, H("ruiz", ["sister"]), H("gomez", ["colleague"]));

        (r.Code, r.Chosen).Should().Be((QuestionNameResolver.ByRelation, "ruiz"));
        r.Different.Should().Equal("gomez");
    }

    [Fact]
    public void A_holder_known_as_nothing_is_never_ruled_out() =>
        Resolve("Where does my sister Ana live?", null, H("ruiz", ["sister"]), H("x", [])).Different.Should().BeEmpty();

    [Theory]
    [InlineData("Where does my sister Ana live?", new[] { "sister" }, new[] { "sister" }, QuestionNameResolver.Ambiguous)]
    [InlineData("Where does my sister Ana live?", new[] { "colleague" }, new string[0], QuestionNameResolver.NoEvidence)]
    [InlineData("Where does Ana live?", new[] { "sister" }, new[] { "colleague" }, QuestionNameResolver.NoEvidence)]
    public void Doubt_leaves_the_name_unresolved(string question, string[] first, string[] second, string code)
    {
        var r = Resolve(question, null, H("a", first), H("b", second));

        (r.Code, r.Chosen).Should().Be((code, (string?)null), "no elimination and no guess");
        r.Different.Should().BeEmpty();
    }

    [Fact]
    public void A_title_that_is_one_holders_other_name_picks_them()
    {
        var r = Resolve("What does Auntie Ana cook?", "auntie", H("a", [], aliases: ["Aunt Ana"]), H("b", []));

        (r.Code, r.Chosen).Should().Be((QuestionNameResolver.ByAlias, "a"));
    }

    [Fact]
    public void A_title_and_a_relation_that_pick_different_holders_conflict() =>
        Resolve("What does Auntie Ana cook?", "auntie", H("a", [], aliases: ["Aunt Ana"]), H("b", ["aunt"]))
            .Code.Should().Be(QuestionNameResolver.Conflict);

    [Fact]
    public void An_open_pair_is_one_group_its_confirmed_member_picked_and_its_open_member_never_ruled_out()
    {
        var r = Resolve("Where does my sister Ana live?", null, H("a", ["sister"], paired: ["o"]), H("o", ["sister"], confirmed: false, paired: ["a"]), H("c", ["colleague"]));

        (r.Code, r.Chosen).Should().Be((QuestionNameResolver.ByRelation, "a"));
        r.Different.Should().Equal("c");
    }

    [Fact]
    public void When_the_only_fit_is_an_open_proposal_nobody_is_chosen() =>
        Resolve("Where does my sister Ana live?", null, H("o", ["sister"], confirmed: false), H("c", ["colleague"]))
            .Code.Should().Be(QuestionNameResolver.Unconfirmed);

    [Fact]
    public void A_relation_fits_the_broader_one_a_holder_is_known_by() =>
        Resolve("What is my mum Ana cooking?", null, H("p", ["parent"]), H("c", ["colleague"])).Chosen.Should().Be("p");

    [Fact]
    public void The_order_the_holders_come_in_never_decides()
    {
        var a = Resolve("Where does my sister Ana live?", null, H("ruiz", ["sister"]), H("gomez", ["colleague"]), H("x", []));
        var b = Resolve("Where does my sister Ana live?", null, H("x", []), H("gomez", ["colleague"]), H("ruiz", ["sister"]));

        b.Should().BeEquivalentTo(a);
    }

    [Fact]
    public void More_than_four_holders_resolve_nobody() =>
        Resolve("Where does my sister Ana live?", null, [.. Enumerable.Range(0, 5).Select(i => H($"h{i}", i == 0 ? ["sister"] : []))])
            .Code.Should().Be(QuestionNameResolver.TooMany);
}
