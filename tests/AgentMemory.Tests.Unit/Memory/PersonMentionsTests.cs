using AgentMemory.Core.Memory;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Memory;

/// <summary>
/// ILC-33: which confirmed people a question names. Whole words, case and accents aside; a name two people share names
/// neither, so recall never guesses between homonyms.
/// </summary>
public sealed class PersonMentionsTests
{
    private static PersonMentions.Person P(string id, params string[] surfaces) => new(id, surfaces);

    [Fact]
    public void A_unique_name_in_the_question_names_that_person() =>
        PersonMentions.Named("I have my mentoring session with Valentina tomorrow.",
            [P("v", "Valentina"), P("t", "Tomás")]).Should().Equal("v");

    [Fact]
    public void A_name_two_people_share_names_neither() =>
        PersonMentions.Named("What do I know about Alex Kim?", [P("cousin", "Alex Kim"), P("colleague", "Alex Kim", "AK")])
            .Should().BeEmpty();

    [Fact]
    public void An_open_proposal_is_never_named_and_makes_its_namesake_ambiguous()
    {
        PersonMentions.Named("What do I know about Alex Kim?", [P("cousin", "Alex Kim"), new("pending", ["Alex Kim"], Confirmed: false)])
            .Should().BeEmpty("it is not yet known which Alex Kim this is");
        PersonMentions.Named("Ping AK.", [new("pending", ["AK"], Confirmed: false)]).Should().BeEmpty();
    }

    [Fact]
    public void An_alias_only_one_person_has_still_names_them() =>
        PersonMentions.Named("Ping AK about the invoices.", [P("cousin", "Alex Kim"), P("colleague", "Alex Kim", "AK")])
            .Should().Equal("colleague");

    [Fact]
    public void A_name_inside_a_longer_name_the_question_says_is_part_of_it()
    {
        // REV1-M3: "Ana" is someone else; "Ana García" names only Ana García.
        PersonMentions.Named("Where does Ana García work?", [P("ana", "Ana"), P("ana-garcia", "Ana García")]).Should().Equal("ana-garcia");
        PersonMentions.Named("Ana met Ana García.", [P("ana", "Ana"), P("ana-garcia", "Ana García")]).Should().Equal("ana", "ana-garcia");
        PersonMentions.Named("Where does Ana García work?", [P("ana", "Ana"), P("ag1", "Ana García"), P("ag2", "Ana García")])
            .Should().BeEmpty("the longer name is ambiguous, and the shorter one is only part of it");
    }

    [Fact]
    public void A_known_first_name_inside_an_unknown_full_name_names_nobody()
    {
        // REV2-6: the store knows only "Ana"; "Ana Torres" is someone else.
        PersonMentions.Named("When is Ana Torres's birthday?", [P("ana", "Ana")]).Should().BeEmpty();
        PersonMentions.Named("Did Professor Ana call?", [P("ana", "Ana")]).Should().BeEmpty("a capitalised word before it may be a name too");
        PersonMentions.Named("Did Dr Ana call?", [P("ana", "Ana")]).Should().Equal(["ana"], "a title is not part of the name");
        PersonMentions.Named("When is Ana's birthday? Torres asked.", [P("ana", "Ana")]).Should().Equal(["ana"]);
        PersonMentions.Named("Ana and I met.", [P("ana", "Ana")]).Should().Equal(["ana"]);
    }

    [Fact]
    public void A_name_of_several_words_is_never_read_across_punctuation()
    {
        // CP3-1: "Mary, Ann" are Mary and Ann, never Mary Ann.
        var people = new[] { P("mary", "Mary"), P("ann", "Ann"), P("maryann", "Mary Ann") };
        PersonMentions.Named("What did Mary, Ann and I decide?", people).Should().Equal(["mary", "ann"]);
        PersonMentions.Named("What did Mary Ann decide?", people).Should().Equal(["maryann"]);
        PersonMentions.Named("Ask Mary. Ann knows.", people).Should().Equal(["mary", "ann"]);
    }

    [Fact]
    public void A_capitalised_word_opening_the_sentence_before_a_name_may_be_part_of_it()
    {
        // CP3-2: only García is known; "Ana García" is someone else. A question's opening word is not part of a name.
        var people = new[] { P("garcia", "García") };
        PersonMentions.Named("Ana García called.", people).Should().BeEmpty();
        PersonMentions.Named("Did García call?", people).Should().Equal(["garcia"]);
        PersonMentions.Named("Call García about the invoice.", people).Should().Equal(["garcia"], "a request's verb is not part of a name");
        PersonMentions.Named("¿Dónde vive García?", people).Should().Equal(["garcia"]);
        PersonMentions.Named("When is García's birthday?", people).Should().Equal(["garcia"]);
    }

    [Fact]
    public void A_persons_own_spellings_leave_out_what_another_person_shares()
    {
        // REV3-2: by the same whole-word key as Named, case and accents aside.
        var people = new[] { P("garcia", "Ana García", "Ana"), P("lopez", "Ana López", "ana") };
        PersonMentions.OwnSpellings(people, "garcia").Should().Equal(["Ana García"]);
        PersonMentions.OwnSpellings(people, "lopez").Should().Equal(["Ana López"]);
    }

    [Fact]
    public void Mentions_tells_whether_any_known_name_is_in_the_question_at_all()
    {
        // REV2-2: the cheap first test on names and aliases only.
        PersonMentions.Mentions("What about valentina?", ["Valentina"]).Should().BeTrue();
        PersonMentions.Mentions("Did Tomas call?", ["Tomás Pérez", "Tomás"]).Should().BeTrue("accents aside");
        PersonMentions.Mentions("What did I buy?", ["Valentina"]).Should().BeFalse();
    }

    [Fact]
    public void A_name_that_is_an_everyday_word_counts_only_written_as_a_name()
    {
        // REV1-L11.
        PersonMentions.Named("Will it rain tomorrow?", [P("will", "Will")]).Should().BeEmpty();
        PersonMentions.Named("may I ask about the invoices?", [P("may", "May")]).Should().BeEmpty();
        PersonMentions.Named("I met Will yesterday. What did he say?", [P("will", "Will")]).Should().Equal("will");
        PersonMentions.Named("valentina called", [P("v", "Valentina")]).Should().Equal(["v"], "an ordinary name still matches in any case");
        PersonMentions.Named("Will Smith called.", [P("ws", "Will Smith")]).Should().Equal(["ws"], "a longer name is not an everyday word");
    }

    [Fact]
    public void Part_of_a_word_is_not_a_name() =>
        PersonMentions.Named("Valentinas and Tomásito are not here.", [P("v", "Valentina"), P("t", "Tomás")]).Should().BeEmpty();

    [Fact]
    public void Case_and_accents_do_not_matter() =>
        PersonMentions.Named("did martin sign the rollback plan?", [P("m", "Martín")]).Should().Equal("m");

    [Fact]
    public void People_come_in_the_order_the_question_names_them_and_at_most_three() =>
        PersonMentions.Named("Diego, Tomás, Valentina, Martín and Carolina",
            [P("c", "Carolina"), P("m", "Martín"), P("v", "Valentina"), P("t", "Tomás"), P("d", "Diego")])
            .Should().Equal("d", "t", "v");

    [Fact]
    public void A_one_letter_surface_names_nobody() =>
        PersonMentions.Named("I owe J a call.", [P("j", "J")]).Should().BeEmpty();

    // PEOPLE-READ-FEWER: the candidates are who the question names before anyone's confirmation is known, so only they need
    // the confirmation read.

    [Fact]
    public void Candidates_are_the_people_who_alone_hold_a_name_it_says_in_its_order_confirmed_or_not()
    {
        var people = new PersonMentions.Person[] { P("v", "Valentina"), new("pending", ["AK"], Confirmed: false), P("cousin", "Alex Kim"), P("colleague", "Alex Kim") };
        PersonMentions.Candidates("Ping AK, then Valentina, about Alex Kim.", people).Should().Equal("pending", "v");
        PersonMentions.Named("Ping AK, then Valentina, about Alex Kim.", people).Should().Equal("v");
    }

    [Fact]
    public void Named_is_the_first_three_confirmed_candidates()
    {
        var people = new PersonMentions.Person[]
        {
            P("c", "Carolina"), P("m", "Martín"), new("v", ["Valentina"], Confirmed: false), P("t", "Tomás"), P("d", "Diego"),
        };
        const string question = "Diego, Valentina, Tomás, Martín and Carolina";
        PersonMentions.Candidates(question, people).Should().Equal("d", "v", "t", "m", "c");
        PersonMentions.Named(question, people).Should().Equal("d", "t", "m");
    }

    [Fact]
    public void Candidates_are_bounded()
    {
        var people = Enumerable.Range(0, 40).Select(i => P($"p{i:D2}", $"Name{i:D2}")).ToArray();
        var question = string.Join(", ", people.Select(person => person.Surfaces[0]));
        PersonMentions.Candidates(question, people).Should().HaveCount(PersonMentions.MaxCandidates)
            .And.Equal(people.Take(PersonMentions.MaxCandidates).Select(person => person.Id));
    }

    // R9-QUESTION-RESOLVE: the names today's rule names nobody by.
    [Fact]
    public void A_name_two_people_hold_is_contested_and_still_names_neither()
    {
        var people = new[] { P("ruiz", "Ana Ruiz", "Ana"), P("gomez", "Ana Gómez", "Ana") };

        PersonMentions.Named("Where does my sister Ana live?", people).Should().BeEmpty();
        var contested = PersonMentions.Contested("Where does my sister Ana live?", people);

        contested.Should().ContainSingle();
        (contested[0].Name, contested[0].Title).Should().Be(("ana", (string?)null));
        contested[0].HolderIds.Should().Equal("gomez", "ruiz");
    }

    [Fact]
    public void A_role_title_before_a_name_makes_it_contested_with_that_title()
    {
        PersonMentions.Named("What does Auntie Ana cook?", [P("ana", "Ana")]).Should().BeEmpty("a capitalised word before a name may be a longer name");
        PersonMentions.Contested("What does Auntie Ana cook?", [P("ana", "Ana")]).Should().ContainSingle().Which.Title.Should().Be("auntie");
        PersonMentions.Contested("What does my auntie Ana cook?", [P("ana", "Ana")]).Should().BeEmpty("today's rule already names her");
        PersonMentions.Contested("What does Father Tomás say?", [P("t", "Tomás")]).Should().ContainSingle().Which.Title.Should().Be("father");
    }

    [Fact]
    public void A_name_inside_a_longer_name_the_question_says_is_not_contested() =>
        PersonMentions.Contested("What does Ana García do?", [P("g", "Ana García"), P("r", "Ana Ruiz", "Ana"), P("x", "Ana")])
            .Should().BeEmpty();

    [Fact]
    public void Many_holders_are_listed_for_the_resolver_to_refuse() =>
        PersonMentions.Contested("Did Ana call?", [.. Enumerable.Range(0, 5).Select(i => P($"a{i}", "Ana"))])
            .Should().ContainSingle().Which.HolderIds.Should().HaveCount(5);
}
