using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class RelatedPersonTests
{
    private static readonly PersonMentions.Person[] People =
        [new("source", ["Livia Cruz"]), new("target", ["Tomás Luna"])];

    private static readonly Fact Link = new()
    {
        FactId = "link", Subject = "Livia Cruz", Predicate = "mentor", Object = "Tomás Luna",
        OwnerId = "tenant", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch
    };

    [Theory]
    [InlineData("What does Livia Cruz’s mentor recommend?", true)]
    [InlineData("Where does Livia Cruz's mentor live?", true)]
    [InlineData("Where does Livia Cruz's mentor program meet?", false)]
    [InlineData("What does the coach and not Livia Cruz's mentor recommend?", false)]
    [InlineData("What does Livia Cruz's mentor's friend recommend?", false)]
    [InlineData("Is Livia Cruz's mentorship successful?", false)]
    [InlineData("What does Livia Cruz recommend?", false)]
    public void The_named_role_must_be_the_subject_of_the_question(string question, bool expected)
    {
        var route = MemoryContextAssembler.FindRelatedPerson(question, "source", People, [Link]);
        (route is not null).Should().Be(expected);
        if (route is null) return;
        route.FactId.Should().Be(Link.FactId);
        route.SourceId.Should().Be("source");
        route.TargetId.Should().Be("target");
    }

    [Fact]
    public void A_new_spelling_can_hide_a_competing_activity_even_when_the_role_and_both_ids_are_unchanged()
    {
        var existing = new MemoryContextAssembler.RelatedRequest(Link.FactId, "source", "target", "paint",
            ActionScope: new("paint", ["livia cruz"], [MemoryTripleCanonicalizer.CanonicalValue(Link.Object)])
                { CompleteActivities = true }) { ForRankedRole = true };
        var after = existing with { ActionScope = null };
        existing.SameActivityRoute(after, Link, People).Should().BeTrue();
        PersonMentions.Person[] renamed = [People[0], new("target", [Link.Object, "Tom Luna"])];
        existing.SameActivityRoute(after, Link, renamed).Should().BeFalse();
    }

    [Fact]
    public void The_introducer_cannot_change_between_the_two_name_reads()
    {
        var route = new MemoryContextAssembler.RelatedRequest("role", "first", "actor", "play",
            ActionScope: new("play", ["jo patel"], ["mia ray"]) { CompleteActivities = true }) { ForNamedActor = true };
        route.SameDirectProof(route).Should().BeTrue();
        route.SameDirectProof(route with { SourceId = "second" }).Should().BeFalse();
        route.SameDirectProof(route with { TargetId = "other" }).Should().BeFalse();
        route.SameDirectProof(route with { ActionScope = new("play", ["jo patel", "jo"], ["mia ray"]) }).Should().BeFalse();
    }

    [Fact]
    public void A_ranked_activity_can_only_complete_the_same_live_group_once()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var metadata = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = 55 };
        var role = Link with { SourceMessageIds = ["origin"], Metadata = metadata };
        var first = role with { FactId = "one", Subject = role.Object, Predicate = "writes", Object = "songs" };
        var other = first with { FactId = "two", Predicate = "makes", Object = "masks" };
        IReadOnlyList<Fact> Missing(params Fact[] hits) =>
            MemoryContextAssembler.MissingActivities(role, [first, other], hits, "tenant", now, 999);

        Missing(first).Should().Equal(role, other);
        Missing(other, role).Should().Equal(first);
        Missing(other, first).Should().Equal(role);
        Missing(role, first, other).Should().BeEmpty();
        Missing(first, first).Should().BeEmpty();
        Missing(first with { FactId = "different" }).Should().BeEmpty();
        Missing(first with { SourceMessageIds = ["replaced"] }).Should().BeEmpty();
        Missing(first with { InvalidatedAtUtc = now }).Should().BeEmpty();
        Missing(other with { OwnerId = "other" }).Should().BeEmpty();
        Missing(first with { Metadata = new Dictionary<string, object>() }).Should().BeEmpty();
        foreach (var key in new[] { "source_quote_start", "source_quote_end", "subject_surface", "object_surface" })
            Missing(first with { Metadata = new Dictionary<string, object>(metadata) { [key] = 4 } }).Should().BeEmpty();
        MemoryContextAssembler.MissingActivities(role, [first, other], [first], "tenant", now, 1).Should().BeEmpty();

        var exact = other with { SourceMessageIds = ["later"],
            Metadata = new Dictionary<string, object>(metadata) { ["source_quote_start"] = 19 } };
        IReadOnlyList<Fact> WithReturn(Fact hit) =>
            MemoryContextAssembler.MissingActivities(role, [first, exact], [hit], "tenant", now, 999);
        WithReturn(exact).Should().Equal(role, first);
        WithReturn(exact with { Metadata = metadata }).Should().BeEmpty();
        WithReturn(exact with { Metadata = new Dictionary<string, object>(metadata) { ["source_quote_start"] = 20 } })
            .Should().BeEmpty();
    }

    [Fact]
    public void Reusing_a_ranked_role_requires_the_same_live_owned_assertion()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var role = Link with { SourceMessageIds = ["origin"] };
        bool Same(Fact hit) => MemoryContextAssembler.SameRankedEvidence(hit, role, "tenant", now);
        Same(role with { Embedding = [1, 0] }).Should().BeTrue();
        Same(role with { Metadata = role.Metadata.WithTrustLevel(MemoryTrustLevel.ApplicationTrusted) }).Should().BeFalse();
        Same(role with { Confidence = 0.75 }).Should().BeFalse();
        Same(role with { FactId = "other" }).Should().BeFalse();
        Same(role with { OwnerId = "other" }).Should().BeFalse();
        Same(role with { Subject = "someone else" }).Should().BeFalse();
        Same(role with { Predicate = "neighbor" }).Should().BeFalse();
        Same(role with { Object = "someone else" }).Should().BeFalse();
        Same(role with { SourceMessageIds = ["new"] }).Should().BeFalse();
        Same(role with { SourceMessageIds = [] }).Should().BeFalse();
        Same(role with { CreatedAtUtc = now }).Should().BeFalse();
        Same(role with { ValidFrom = now.AddMinutes(-1) }).Should().BeFalse();
        Same(role with { ValidUntil = now.AddDays(1) }).Should().BeFalse();
        Same(role with { InvalidatedAtUtc = now }).Should().BeFalse();
        Same(role with { OccurredOn = now }).Should().BeFalse();
        MemoryContextAssembler.SameRankedEvidence(Link, Link, "tenant", now).Should().BeFalse();
    }

    [Fact]
    public void Only_one_verified_role_can_be_exempt_from_the_ranked_conflict_check()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(2);
        var role = Link with { SourceMessageIds = ["role-source"] };
        var other = role with { FactId = "other", Subject = "Marta Soto", Predicate = "plays", Object = "chess" };
        string[] keys = ["livia cruz", "liv", "tomás luna", "tom"];
        int? Slots(params Fact[] facts) => MemoryContextAssembler.RequiredActionSlots(facts, role, keys,
            "play", "tenant", now, out _);
        var action = other with { Subject = role.Object };
        Slots(action).Should().Be(1);
        Slots(action, action).Should().BeNull();
        Slots(other, action).Should().BeNull();
        Slots(action, role).Should().BeNull();
        Slots(role, action).Should().BeNull();
        Slots(action with { Predicate = "no longer plays" }).Should().BeNull();
        Slots(action with { Predicate = "sings" }).Should().BeNull();
        Slots(action with { OwnerId = "another" }).Should().BeNull();
        Slots(action with { ValidUntil = now }).Should().BeNull();
        Slots().Should().Be(2);
        Slots(other).Should().Be(2);
        Slots(other, role).Should().Be(1);
        Slots(role, other).Should().Be(1);
        Slots(role, role).Should().BeNull();
        Slots(role, role with { SourceMessageIds = ["stale"] }).Should().BeNull();
        Slots(other, role with { SourceMessageIds = ["stale"] }).Should().BeNull();
        Slots(role, other with { Subject = " LIV " }).Should().BeNull();
        Slots(role, other with { Subject = "Tom" }).Should().BeNull();
        Slots(role, other with { Object = "Tomás   Luna" }).Should().BeNull();
        Slots(role, other with { OwnerId = "another" }).Should().BeNull();
        Slots(role, other with { InvalidatedAtUtc = now }).Should().BeNull();
        Slots(role, other with { ValidFrom = now.AddHours(1) }).Should().BeNull();
    }

    [Fact]
    public void Focusing_is_off_by_default()
    {
        RecallOptions.Default.FocusRelatedPersonFacts.Should().BeFalse();
        RecallOptions.Default.PrioritizeRelatedPair.Should().BeFalse();
    }

    [Theory]
    [InlineData("live", "lived in", "lives in")]
    [InlineData("work", "used to work in", "works at")]
    [InlineData("recommend", "recommended", "recommends")]
    public void A_historical_action_mentioned_later_cannot_take_a_present_actions_slot(
        string action, string prior, string current)
    {
        var then = Link with { FactId = "then", Subject = Link.Object, Predicate = prior, Object = "A",
            CreatedAtUtc = Link.CreatedAtUtc.AddDays(1) };
        var now = Link with { FactId = "now", Subject = Link.Object, Predicate = current, Object = "B" };
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [then, now],
            Link.CreatedAtUtc.AddDays(2), 1, 256, action).Should().Equal(now);
    }

    [Fact]
    public void A_requested_action_selects_evidence_before_spending_the_last_slot()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var other = Link with { FactId = "other", Subject = Link.Object, Predicate = "lives in", Object = "Lima", CreatedAtUtc = now };
        var relevant = other with { FactId = "match", Predicate = "recommends", Object = "early booking", CreatedAtUtc = Link.CreatedAtUtc };
        Fact[] candidates = [other, relevant];

        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], candidates, now, 1, 256).Should().Equal(other);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], candidates, now, 1, 256, "recommend").Should().Equal(relevant);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], candidates, now, 2, 256, "live").Should().Equal(other);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], candidates, now, 2, 256, "propose").Should().BeEmpty();
    }

    [Theory]
    [InlineData("etch", "etches")]
    [InlineData("carry", "carries")]
    [InlineData("play", "plays")]
    [InlineData("sculpt", "sculpts")]
    public void A_regular_action_matches_the_whole_predicate_only(string action, string predicate)
    {
        var detail = Link with { FactId = "detail", Subject = Link.Object, Predicate = predicate, Object = "items" };
        var negation = detail with { FactId = "negative", Predicate = "never " + predicate };
        var longer = detail with { FactId = "different", Predicate = predicate + " with" };
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [negation, longer, detail],
            Link.CreatedAtUtc, 3, 512, action).Should().Equal(detail);
    }

    [Fact]
    public void Expired_dated_evidence_does_not_veto_the_verified_current_subject()
    {
        var now = Link.CreatedAtUtc.AddDays(1);
        var current = Link with { FactId = "current", Subject = Link.Object, Predicate = "lives in", Object = "Lima" };
        var expired = current with { FactId = "past", Object = "Cadiz", ValidUntil = now };
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [expired], [current], now, 1, 256, "live")
            .Should().Equal(current);
    }

    [Fact]
    public void A_requested_action_cannot_break_a_tie_or_resurrect_a_hidden_prior_value()
    {
        var old = Link with { FactId = "old", Subject = Link.Object, Predicate = "lives in", Object = "Oslo" };
        var alternative = old with { FactId = "other", Subject = "Tomás", Object = "Rabat" };
        var now = Link.CreatedAtUtc.AddDays(1);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [old, alternative], now, 1, 256, "live").Should().BeEmpty();
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [old, alternative with { CreatedAtUtc = now }],
            now, 1, 256, "live").Should().BeEmpty();
    }

    [Fact]
    public void The_same_targets_newer_value_under_another_spelling_suppresses_the_old_answer()
    {
        var old = Link with { FactId = "old", Subject = Link.Object, Predicate = "lives in", Object = "Madrid" };
        var newer = old with { FactId = "new", Subject = "Tomás", Object = "Paris",
            CreatedAtUtc = DateTimeOffset.UnixEpoch.AddDays(1) };
        var now = DateTimeOffset.UnixEpoch.AddDays(2);
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [old, newer], now, 2, 256)
            .Should().NotContain(f => f.FactId == old.FactId);
    }

    [Fact]
    public void No_room_or_a_duplicate_does_not_displace_direct_evidence()
    {
        var detail = Link with { FactId = "detail", Subject = Link.Object, Predicate = "lives in", Object = "Rome" };
        var now = DateTimeOffset.UnixEpoch;
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [detail], now, 1, 1).Should().BeEmpty();
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [detail], [detail], now, 1, 256).Should().BeEmpty();
        MemoryContextAssembler.SelectRelated(Link.Object, [Link], [], [detail, detail], now, 2, 256).Should().Equal(detail);
    }

    [Fact]
    public void The_contested_route_proposes_a_bounded_set_without_selecting_a_name()
    {
        const string question = "What does Livia Cruz's mentor recommend?";
        RecallOptions.Default.ResolveRelatedByBinding.Should().BeFalse();
        PersonMentions.Person rival = new("second", [Link.Object]);
        PersonMentions.Person[] people = [.. People, rival];
        MemoryContextAssembler.FindRelatedPerson(question, "source", people, [Link]).Should().BeNull();
        foreach (var roster in new[] { people, people.Reverse().ToArray() })
        {
            var route = MemoryContextAssembler.FindRelatedPerson(question, "source", roster, [Link], true);
            route.Should().NotBeNull();
            route!.TargetId.Should().BeNull();
            route.PossibleTargets.Should().BeEquivalentTo(["target", "second"]);
        }

        MemoryContextAssembler.FindRelatedPerson(question, "source",
            [.. people, new("more", [Link.Object]), new("also", [Link.Object]), new("extra", [Link.Object])], [Link], true)
            .Should().BeNull();
        MemoryContextAssembler.FindRelatedPerson(question, "source",
            [.. people, new("ambiguous-source", [Link.Subject])], [Link], true).Should().BeNull();
        MemoryContextAssembler.FindRelatedPerson(question, "source",
            [.. People, new("near", ["Tomas Luna"])], [Link], true).Should().BeNull();
    }

    [Fact]
    public void Ambiguity_reversal_and_self_reference_supply_no_route()
    {
        RecallOptions.Default.MaxRelatedPersonFacts.Should().Be(0);
        const string question = "What does Livia Cruz's mentor recommend?";
        void Refused(PersonMentions.Person[] people, params Fact[] facts) =>
            MemoryContextAssembler.FindRelatedPerson(question, "source", people, facts).Should().BeNull();
        Refused([.. People, new("namesake", ["Tomas Luna"], false)], Link);
        Refused([.. People, new("namesake", ["Livia Cruz"])], Link);
        Refused(People, Link with { Subject = Link.Object, Object = Link.Subject });
        Refused(People, Link with { Object = Link.Subject });
        Refused(People, Link, Link with { FactId = "second", Object = "Charlie" });
    }
}
