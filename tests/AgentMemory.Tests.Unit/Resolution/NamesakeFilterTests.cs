using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>RECALL-NAMESAKE-LEAK: which recalled items are about a namesake of the one the question means.</summary>
public sealed class NamesakeFilterTests
{
    private static RecalledItemEntity Link(string item, string entityId, string name, string? source = null, string[]? knownAs = null,
        string[]? aliases = null, string type = "PERSON") => new()
    {
        ItemId = item,
        Entity = new Entity { EntityId = entityId, Name = name, Type = type, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch, Aliases = aliases ?? [] },
        KnownAs = knownAs ?? [],
        SourceTexts = source is null ? [] : [source],
    };

    private static readonly RecalledItemEntity[] Animals =
    [
        Link("dog-age", "dog", "Luna", "My dog Luna is a border collie."),
        Link("dog-knee", "dog", "Luna", "My dog Luna is a border collie."),
        Link("cat-breed", "cat", "Luna", "My sister's cat is also called Luna, a grey Persian."),
        Link("cat-sofa", "cat", "Luna", "My sister's cat is also called Luna, a grey Persian."),
    ];

    [Fact]
    public void A_relation_the_question_names_picks_the_one_known_by_it_and_drops_the_namesake_known_otherwise()
    {
        var (drop, entities) = NamesakeFilter.Decide("How old is my dog?", Animals);
        drop.Should().BeEquivalentTo(["cat-breed", "cat-sofa"]);
        entities.Should().Equal("cat");
    }

    [Fact]
    public void A_question_that_picks_out_none_drops_nothing()
    {
        NamesakeFilter.Decide("How old is Luna?", Animals).DropItems.Should().BeEmpty("both are called Luna and no relation is named");
        NamesakeFilter.Decide("What did I eat today?", Animals).DropItems.Should().BeEmpty();
    }

    [Fact]
    public void A_namesake_with_no_known_role_is_kept()
    {
        // It may be the dog, split in two: a split costs recall, a wrong drop costs the answer.
        var links = new[] { Animals[0], Link("unknown-luna", "luna-2", "Luna", "Luna barked all night.") };
        NamesakeFilter.Decide("How old is my dog?", links).DropItems.Should().BeEmpty();
    }

    [Fact]
    public void An_item_also_about_the_one_meant_is_kept()
    {
        var links = Animals.Append(Link("cat-breed", "dog", "Luna", "My dog Luna is a border collie.")).ToArray();
        NamesakeFilter.Decide("How old is my dog?", links).DropItems.Should().BeEquivalentTo(["cat-sofa"]);
    }

    [Fact]
    public void A_spelling_only_one_namesake_has_picks_it()
    {
        var links = new[]
        {
            Link("madrid", "designer", "Valentina Ríos", "Valentina Ríos is the designer on Atlas.", aliases: ["Vale"]),
            Link("tooth", "niece", "Valentina", "My niece Valentina started school this year."),
        };
        var (drop, _) = NamesakeFilter.Decide("What has Vale been working on, and where is she now?", links);
        drop.Should().BeEquivalentTo(["tooth"]);
        NamesakeFilter.Decide("What is new with my niece?", links).DropItems.Should().BeEquivalentTo(["madrid"]);
    }

    [Fact]
    public void What_an_entity_is_known_as_comes_from_its_facts_too()
    {
        var links = new[]
        {
            Link("madrid", "designer", "Valentina Ríos", knownAs: ["is the designer on Atlas"]),
            Link("tooth", "niece", "Valentina", knownAs: ["has niece"]),
        };
        NamesakeFilter.Decide("What is new with my niece?", links).DropItems.Should().BeEquivalentTo(["madrid"]);
    }

    [Fact]
    public void Entities_that_share_no_name_word_are_no_namesakes()
    {
        var links = new[] { Link("a", "dog", "Luna", "My dog Luna is a border collie."), Link("b", "cat", "Michi", "My sister's cat Michi.") };
        NamesakeFilter.Decide("How old is my dog?", links).DropItems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("My sister's cat is also called Luna, a grey Persian.", "cat")]
    [InlineData("My sister's cat Luna sleeps on the sofa.", "cat")]
    [InlineData("A puppy named Luna moved in next door.", "dog")]
    [InlineData("Luna is the designer on Atlas.", "designer")]
    [InlineData("Luna slept all day.", null)]
    public void What_a_text_says_a_name_is(string text, string? expected)
    {
        var found = IdentityRelationCue.InText(text, ["Luna"]);
        if (expected is null) found.Should().BeEmpty();
        else found.Should().Contain(expected);
    }

    // NAMESAKE-FILTER-CUES: the shapes the filter missed on who's-who v4 (NAMESAKE-FILTER-WHERE-IT-LEAKS), with other names.

    [Fact]
    public void A_namesake_whose_name_makes_it_someone_elses_is_not_ours()
    {
        var links = new[]
        {
            Link("ours-gate", "ours", "Bruno", "We also have a dog called Bruno, a brown mongrel."),
            Link("theirs-truck", "theirs", "the neighbour's dog Bruno", "The neighbour has a dog that is also called Bruno.", type: "OBJECT"),
        };
        var (drop, entities) = NamesakeFilter.Decide("What has our dog Bruno been up to?", links);
        drop.Should().BeEquivalentTo(["theirs-truck"]);
        entities.Should().Equal("theirs");
        NamesakeFilter.Decide("What did the neighbour's dog Bruno chase?", links).DropItems.Should().BeEquivalentTo(["ours-gate"]);
    }

    [Fact]
    public void A_pet_given_as_another_persons_in_a_source_is_theirs()
    {
        // Only a pet: "Paula's aunt Rosa" is the speaker's "Auntie Rosa" too (the title test below).
        var links = new[]
        {
            Link("ours", "ours", "Luna", "My dog Luna is a border collie."),
            Link("hers", "hers", "Luna", "My sister's dog Luna sleeps on the sofa."),
        };
        NamesakeFilter.Decide("How old is my dog?", links).DropItems.Should().BeEquivalentTo(["hers"]);
    }

    [Fact]
    public void A_title_before_the_name_in_the_question_names_the_relation()
    {
        var links = new[]
        {
            Link("fish", "aunt", "Rosa", "Paula's aunt Rosa sells smoked fish at the harbour."),
            Link("builder", "builder", "Rosa", "Rosa is the architect on the clinic."),
        };
        NamesakeFilter.Decide("What does Auntie Rosa do, and what did she send us?", links).DropItems.Should().BeEquivalentTo(["builder"]);
    }

    [Fact]
    public void An_apposition_in_the_question_names_the_relation_and_at_the_office_is_a_colleague()
    {
        var links = new[]
        {
            Link("test", "girl", "Ines", "Ines, the girl next door, babysits on Friday nights."),
            Link("party", "office", "Ines", "Ines at the office has started planning the end-of-year party."),
            Link("invoices", "manager", "Ines Vidal", "Ines Vidal, our office manager, sends out the invoices."),
        };
        NamesakeFilter.Decide("What is new with Ines, the girl next door?", links).DropItems.Should().BeEquivalentTo(["party", "invoices"]);
    }

    [Fact]
    public void A_title_in_a_name_is_what_it_is_known_as()
    {
        var links = new[]
        {
            Link("waiting-room", "doctor", "Marco Ruiz", "My main job is a private clinic for a doctor called Marco Ruiz."),
            Link("church-hall", "pastor", "Pastor Marco", "Our pastor is also a Marco, Pastor Marco, a big man with a bigger voice."),
            Link("house", "house", "Marco Ruiz's house", "Marco Ruiz has asked us to design his house as well.", type: "OBJECT"),
        };
        NamesakeFilter.Decide("What has Marco Ruiz asked for at the clinic?", links).DropItems
            .Should().BeEquivalentTo(["church-hall"], "his house is his own, not a namesake");
    }

    [Fact]
    public void A_namesake_that_is_not_a_person_goes_when_the_one_meant_is_a_person_known_by_a_people_relation()
    {
        var links = new[]
        {
            Link("fish", "aunt", "Rosa", "Paula's aunt Rosa sells smoked fish at the harbour."),
            Link("herring", "canoe", "Rosa", "Her husband has just built a new canoe and named it Rosa, after her.", type: "OBJECT"),
        };
        NamesakeFilter.Decide("What does Auntie Rosa do?", links).DropItems.Should().BeEquivalentTo(["herring"]);
    }

    [Fact]
    public void The_new_cues_leave_alone_what_may_be_the_one_meant()
    {
        // A person known as nothing may be the aunt split in two; a thing beside a dog is no person rule's business.
        var aunt = new[]
        {
            Link("fish", "aunt", "Rosa", "Paula's aunt Rosa sells smoked fish at the harbour."),
            Link("market", "rosa-2", "Rosa", "Rosa was at the market again."),
        };
        NamesakeFilter.Decide("What does Auntie Rosa do?", aunt).DropItems.Should().BeEmpty();
        var dog = new[]
        {
            Link("gate", "ours", "Bruno", "We also have a dog called Bruno."),
            Link("film", "film", "Bruno", "We watched Bruno, the film, again.", type: "OBJECT"),
        };
        NamesakeFilter.Decide("What has our dog Bruno been up to?", dog).DropItems.Should().BeEmpty();
        // A car named after its owner's father is not a namesake of the girl it belongs to.
        var car = new[]
        {
            Link("test", "girl", "Ines", "Ines, the girl next door, babysits on Friday nights."),
            Link("corolla", "car", "Ines's father's old Corolla", "Her father teaches her in their old Corolla.", type: "OBJECT"),
        };
        NamesakeFilter.Decide("What is new with Ines, the girl next door?", car).DropItems.Should().BeEmpty();
    }

    [Fact]
    public void The_decision_counts_the_namesake_groups_and_the_ones_meant()
    {
        NamesakeFilter.Decide("How old is my dog?", Animals, out var groups, out var meant);
        (groups, meant).Should().Be((1, 1));
        NamesakeFilter.Decide("How old is Luna?", Animals, out groups, out meant);
        (groups, meant).Should().Be((1, 0));
    }

    [Theory]
    [InlineData("the neighbour's dog Bruno", null, "dog")]
    [InlineData("Bruno", "My sister's dog Bruno sleeps on the sofa.", "dog")]
    [InlineData("Bruno", "That's the dog Bruno barking again.", null)]
    [InlineData("Bruno", "Paula's aunt Bruno sells fish.", null)]
    [InlineData("Ines's father's old Corolla", null, null)]
    public void What_pet_a_name_or_text_gives_as_someone_elses(string name, string? text, string? expected)
    {
        var found = IdentityRelationCue.PetsOfOthers([name], text is null ? [] : [text]);
        if (expected is null) found.Should().BeEmpty();
        else found.Should().Equal(expected);
    }

    [Theory]
    [InlineData("How old is my dog, and what happened to her knee?", "dog")]
    [InlineData("What is new with my little niece?", "niece")]
    [InlineData("What has Vale been working on?", null)]
    [InlineData("What does Auntie Rosa do?", "aunt")]
    [InlineData("What is new with Ines, the girl next door?", "neighbor")]
    [InlineData("Did Pastor Marco call?", "pastor")]
    [InlineData("What did the neighbour's dog Bruno chase?", null)]
    [InlineData("What has Marco Ruiz asked for at the clinic?", null)]
    public void What_relation_a_question_names(string question, string? expected)
    {
        var found = IdentityRelationCue.InQuestion(question);
        if (expected is null) found.Should().BeEmpty();
        else found.Should().Contain(expected);
    }
}
