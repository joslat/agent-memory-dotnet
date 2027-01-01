using AgentMemory.Abstractions.Services;
using AgentMemory.Scenarios;
using AgentMemory.Scenarios.PublicGold;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The scenario tool's assisted answers (<c>--assist-answers</c>, F07): an open identity question answered from the answer key by code.
/// A synthetic conversation and key only: two Annas (a namesake pair), a Bob and an Anna Berg.
/// </summary>
public sealed class AssistedAnswersTests
{
    private static readonly string[][] Said =
    [
        ["Anna is my sister.", "Anna lives in Lyon."],
        ["Anna from work called.", "Bob met Anna at lunch.", "Anna Berg sent the report."],
        ["Anna and Anna met today."],
    ];

    private static readonly Scenario Conversation = new("synthetic", "Two Annas", null, "owner", "Pat", "brief", new DateOnly(2026, 6, 1),
        Said.Select((messages, i) => new Session(new DateOnly(2026, 1, 1).AddDays(7 * i), "topic", messages)).ToArray(), [], null);

    private static readonly IdentityKindsGold Key = new("synthetic", 1, "2026-01-01", new Dictionary<string, string>(),
        [
            new("sister", "person", "PERSON", "Anna, my sister", 2), new("colleague", "person", "PERSON", "Anna, from work", 3),
            new("bob", "person", "PERSON", "Bob, a friend", 1), new("berg", "person", "PERSON", "Anna Berg, the auditor", 1),
        ],
        [new("sister", "colleague", "two Annas")],
        [
            new(1, 1, 1, "sister", "Anna", 1), new(2, 1, 2, "sister", "Anna", 1),
            new(3, 2, 1, "colleague", "Anna", 2), new(4, 2, 2, "bob", "Bob", 1), new(4, 2, 2, "colleague", "Anna", 2),
            new(5, 2, 3, "berg", "Anna Berg", 1),
            new(6, 3, 1, "sister", "Anna", 3), new(6, 3, 1, "colleague", "Anna", 3),
        ]);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<int>> Statements = AssistedAnswers.Statements(Conversation);

    // Stored message ids m1..m6 in the conversation's order.
    private static readonly Dictionary<string, string> Texts = Said.SelectMany(s => s).Select((text, i) => ($"m{i + 1}", text))
        .ToDictionary(pair => pair.Item1, pair => pair.text, StringComparer.Ordinal);

    private static IdentityQuestion Question(string message, string said, string[] candidates, string[]? decisions = null) => new()
    {
        QuestionId = "q", SaidForm = said, SessionId = "s", SourceMessageIds = [message], DecisionIds = decisions ?? [],
        Candidates = [.. candidates.Select(id => new IdentityQuestionCandidate { EntityId = id, Label = "Anna" })],
    };

    private static AssistedAnswers.BoundFact Bound(string fact, string entity, string message, string surface = "Anna", string decision = "d") =>
        new(fact, entity, decision, surface, [Texts[message]]);

    [Fact]
    public void The_key_places_a_question_at_the_thing_its_message_says_by_that_name()
    {
        AssistedAnswers.ThingOf(Key, Statements, Texts["m1"], "Anna").Should().Be("sister");
        AssistedAnswers.ThingOf(Key, Statements, Texts["m4"], "anna ").Should().Be("colleague", "the canonical form: case and spaces do not count");
        AssistedAnswers.ThingOf(Key, Statements, Texts["m4"], "Bob").Should().Be("bob");
        AssistedAnswers.ThingOf(Key, Statements, Texts["m5"], "Anna").Should().Be("berg", "no mention is said 'Anna' there; the one whose first word is");
        AssistedAnswers.ThingOf(Key, Statements, Texts["m6"], "Anna").Should().BeNull("two things are said 'Anna' in that statement");
        AssistedAnswers.ThingOf(Key, Statements, Texts["m1"], "Zoe").Should().BeNull();
        AssistedAnswers.ThingOf(Key, Statements, "a message the conversation never had", "Anna").Should().BeNull();
    }

    [Fact]
    public void Same_person_when_a_candidate_holds_most_of_the_thing_s_other_bound_facts()
    {
        var bound = new[] { Bound("f1", "e-sister", "m1"), Bound("f3", "e-colleague", "m3") };

        var choice = AssistedAnswers.Choose(Key, Statements, Question("m2", "Anna", ["e-sister", "e-colleague"]), Texts, bound);

        choice.Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-sister"));
    }

    [Fact]
    public void Someone_else_when_no_candidate_holds_the_thing_s_facts()
    {
        // The second Anna's first question: only the sister is stored, with the sister's facts.
        var bound = new[] { Bound("f1", "e-sister", "m1"), Bound("f2", "e-sister", "m2") };

        var choice = AssistedAnswers.Choose(Key, Statements, Question("m3", "Anna", ["e-sister"]), Texts, bound);

        choice.Verdict.Should().Be(AssistedAnswers.Verdict.SomeoneElse);
        choice.EntityId.Should().BeNull();
    }

    [Fact]
    public void A_person_an_earlier_someone_else_answer_made_is_chosen_for_a_later_question_about_the_same_thing()
    {
        // F07 amendment, rule 5: the colleague's first mention was answered someone else and became e-new, her fact bound to her.
        var bound = new[] { Bound("f1", "e-sister", "m1"), Bound("f2", "e-sister", "m2"), Bound("f3", "e-new", "m3") };

        var choice = AssistedAnswers.Choose(Key, Statements, Question("m4", "Anna", ["e-new", "e-sister"]), Texts, bound);

        choice.Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-new"));
    }

    [Fact]
    public void A_person_split_in_two_is_still_the_same_person_and_the_question_s_own_decision_does_not_count()
    {
        // The sister's facts sit under two stored identities. A user shown either would say "same person"; a someone-else answer
        // would mint a third identity for her.
        var split = new[] { Bound("f1", "e-sister", "m1"), Bound("f2", "e-other", "m2") };
        AssistedAnswers.Choose(Key, Statements, Question("m1", "Anna", ["e-sister", "e-other"]), Texts, split)
            .Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-other"), "both candidates are the sister; the tie goes to the first id");

        var own = new[] { Bound("f1", "e-sister", "m1"), Bound("f2", "e-observation", "m2", decision: "pending-1") };
        AssistedAnswers.Choose(Key, Statements, Question("m2", "Anna", ["e-sister"], ["pending-1"]), Texts, own)
            .Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-sister"), "the question's own pending decision binds to its own observation");
    }

    [Fact]
    public void A_candidate_with_no_bound_fact_is_judged_by_its_own_mention()
    {
        // The stored sister holds no fact; the harness places each person by its own source messages too ("entity:" rows).
        var selves = new[] { Bound("entity:e-sister", "e-sister", "m1", decision: "") };

        AssistedAnswers.Choose(Key, Statements, Question("m2", "Anna", ["e-sister"]), Texts, selves)
            .Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-sister"));
        AssistedAnswers.Choose(Key, Statements, Question("m3", "Anna", ["e-sister"]), Texts, selves).Verdict
            .Should().Be(AssistedAnswers.Verdict.SomeoneElse, "the colleague is not the stored sister");
    }

    [Fact]
    public void A_candidate_who_is_mostly_another_person_is_someone_else()
    {
        // A stored Anna holding two of the sister's facts and one of the colleague's is the sister, as a user shown her would judge.
        var merged = new[] { Bound("f1", "e-anna", "m1"), Bound("f2", "e-anna", "m2"), Bound("f3", "e-anna", "m3") };

        AssistedAnswers.Choose(Key, Statements, Question("m4", "Anna", ["e-anna"]), Texts, merged).Verdict
            .Should().Be(AssistedAnswers.Verdict.SomeoneElse, "the question is about the colleague; the candidate is the sister");
        AssistedAnswers.Choose(Key, Statements, Question("m2", "Anna", ["e-anna"]), Texts, merged)
            .Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-anna"));
    }

    [Fact]
    public void A_question_the_key_cannot_place_is_not_mapped()
    {
        var bound = new[] { Bound("f1", "e-sister", "m1") };

        AssistedAnswers.Choose(Key, Statements, Question("m6", "Anna", ["e-sister"]), Texts, bound).Verdict.Should().Be(AssistedAnswers.Verdict.NotMapped);
        AssistedAnswers.Choose(Key, Statements, Question("m1", "Zoe", ["e-sister"]), Texts, bound).Verdict.Should().Be(AssistedAnswers.Verdict.NotMapped);
        AssistedAnswers.Choose(Key, Statements, Question("missing", "Anna", ["e-sister"]), Texts, bound).Verdict.Should().Be(AssistedAnswers.Verdict.NotMapped);
        AssistedAnswers.Choose(Key, Statements, Question("m1", "Anna", ["e-sister"]) with { SourceMessageIds = ["m1", "m3"] }, Texts, bound).Verdict
            .Should().Be(AssistedAnswers.Verdict.NotMapped, "its messages say two different things");
    }

    [Fact]
    public void A_fact_is_placed_by_its_binding_s_own_words_not_by_another_mention_of_its_statement()
    {
        // Statement 4 says Bob and the colleague; a fact bound as "Bob" is Bob's, not the colleague's.
        var bound = new[] { Bound("f4", "e-bob", "m4", surface: "Bob"), Bound("f3", "e-new", "m3") };

        var choice = AssistedAnswers.Choose(Key, Statements, Question("m4", "Anna", ["e-bob", "e-new"]), Texts, bound);

        choice.Should().Be(new AssistedAnswers.Choice(AssistedAnswers.Verdict.Same, "e-new"));
    }
}
