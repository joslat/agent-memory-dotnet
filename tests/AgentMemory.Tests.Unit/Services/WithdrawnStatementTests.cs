using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class WithdrawnStatementTests
{
    private static readonly WithdrawnStatement Claim =
        new("one", "Arlo Dean", "collects", "maps", new Dictionary<string, object>());

    [Theory]
    [InlineData("I got that wrong. ")]
    [InlineData("Correction: ")]
    public void A_retired_contrast_needs_the_original_whole_source(string lead)
    {
        string text = $"{lead}Arlo Dean collects maps instead of medals.";
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var claim = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        string? Read(WithdrawnStatement row) =>
            MemoryContextAssembler.StatementExcerpt(text, row, revisions: true, previousRole: true, declarations: true,
                contrasts: true);

        MemoryContextAssembler.StatementExcerpt(text, claim, revisions: true, previousRole: true, declarations: true)
            .Should().BeNull();
        Read(claim).Should().Be(lead + "Arlo Dean […]");
        Read(claim with { Object = "medals" }).Should().BeNull();
        Read(claim with { Subject = "Arlo Dane" }).Should().BeNull();
        Read(claim with { Predicate = "paints" }).Should().BeNull();
        Read(claim with { OriginalSubjectText = false }).Should().BeNull();
        Read(claim with { IsSoleClaim = false }).Should().BeNull();
        offsets["source_quote_end"] = text.Length - 1;
        Read(claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Another Arlo Dean (Bea Wells's coach) collects maps.", "Another Arlo Dean (Bea Wells's coach) […]")]
    [InlineData("A different Arlo Dean, the coach of Bea Wells, collects maps.", "A different Arlo Dean, the coach of Bea Wells, […]")]
    [InlineData("A second Arlo Dean — Bea Wells’s coach — collects maps.", "A second Arlo Dean — Bea Wells’s coach — […]")]
    [InlineData("The other Arlo Dean (who is Bea Wells's coach) collects maps.", "The other Arlo Dean (who is Bea Wells's coach) […]")]
    [InlineData("Another Arlo Dean (Bea Wells's coach) never collects maps.", null)]
    [InlineData("Not another Arlo Dean (Bea Wells's coach) collects maps.", null)]
    [InlineData("Another Arlo Dean (Bea Wells's coach) collects maps. They are rare.", null)]
    [InlineData("Another Arlo Dean (Bea Wells's former coach) collects maps.", null)]
    [InlineData("Another Arlo Dean (Arlo Dean's coach) collects maps.", null)]
    [InlineData("Another Arlo Dean (Bea Wells's coach) and Gail Kent collects maps.", null)]
    [InlineData("Another Arlo Dean (Bea Wells's coach) collects maps?", null)]
    [InlineData("Another Arlo Dean (Bea Wells's coach) also collects maps.", null)]
    public void Corrected_namesake_activity_preserves_the_distinction_and_the_role(string text, string? expected)
    {
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }).Should().BeNull();
        offsets["source_quote_end"] = text.Length - 1;
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        offsets["source_quote_end"] = text.Length;
        offsets["source_quote_start"] = 1;
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
    }

    [Fact]
    public void Original_text_is_the_default() => RecallOptions.Default.OmitWithdrawnStatements.Should().BeFalse();

    [Theory]
    [InlineData("the cousin of Bea Wells")]
    [InlineData("Bea Wells’s cousin")]
    public void A_retired_embedded_activity_keeps_only_the_two_proven_slices(string description)
    {
        string text = $"Arlo Dean, who collects maps, is {description}.";
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var claim = Claim with
        {
            IsSoleClaim = true, Metadata = offsets, OriginalSubjectText = true, VerifiedRelativeClause = true
        };
        string? Excerpt(WithdrawnStatement item) => MemoryContextAssembler.StatementExcerpt(text, item, revisions: true);
        Excerpt(claim).Should().Be($"Arlo Dean, […], is {description}.");
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().BeNull();
        Excerpt(claim with { VerifiedRelativeClause = false }).Should().BeNull();
        Excerpt(claim with { OriginalSubjectText = false }).Should().BeNull();
        Excerpt(claim with { IsSoleClaim = false }).Should().BeNull();
        Excerpt(claim with { Object = "books" }).Should().BeNull();
        Excerpt(claim with { VerifiedRepeat = true }).Should().BeNull();
        offsets["source_quote_end"] = text.Length - 1;
        Excerpt(claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Bea Wells's nephew Arlo Dean")]
    [InlineData("Arlo Dean, the nephew of Bea Wells,")]
    public void Keep_the_literal_modifier_when_withdrawing_the_main_action(string subject)
    {
        string text = $"{subject} also collects maps.";
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().Be(subject + " […]");
        MemoryContextAssembler.StatementExcerpt(text, action, revisions: true).Should().Be(subject + " also […]");
        MemoryContextAssembler.StatementExcerpt(text, action with { OriginalSubjectText = false }, revisions: true)
            .Should().Be(subject + " […]");
        MemoryContextAssembler.StatementExcerpt(text.Replace(" also ", " never ", StringComparison.Ordinal), action,
            revisions: true).Should().BeNull();
    }

    [Theory]
    [InlineData("One quick correction. Arlo Dean, the nephew of Bea Wells,")]
    [InlineData("I had my previous statement wrong. Bea Wells’s nephew Arlo Dean")]
    [InlineData("To correct that last point, Arlo Dean, Bea Wells's nephew,")]
    public void Correction_lead_and_named_subject_survive_withdrawal(string subject)
    {
        string text = $"{subject} collects maps.";
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action, revisions: true).Should().Be(subject + " […]");
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }, revisions: true).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action with { OriginalSubjectText = false }, revisions: true).Should().BeNull();
        offsets["source_quote_end"] = text.Length - 1;
        MemoryContextAssembler.StatementExcerpt(text, action, revisions: true).Should().BeNull();
    }

    [Theory]
    [InlineData("That same nephew, Arlo Dean,")]
    [InlineData("The nephew we discussed, Arlo Dean,")]
    [InlineData("That same nephew, Arlo Dean,", "   ")]
    [InlineData("The nephew we discussed, Arlo Dean,", "  ")]
    public void Previous_role_keeps_the_qualified_name_in_both_sections(string subject, string gap = " ")
    {
        string text = $"{subject} collects{gap}maps.";
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action, previousRole: true).Should().Be(subject + " […]");
        MemoryContextAssembler.StatementExcerpt(text, action with { OriginalSubjectText = false }, previousRole: true)
            .Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }, previousRole: true)
            .Should().BeNull();
        offsets["source_quote_end"] = text.Length - 1;
        MemoryContextAssembler.StatementExcerpt(text, action, previousRole: true).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean, a tour guide, collects maps.", "Arlo Dean, a tour guide, […]")]
    [InlineData("Arlo Dean (the former editor) collects maps.", "Arlo Dean (the former editor) […]")]
    [InlineData("Arlo Dean, who met a pilot, collects maps.", "Arlo Dean, who met a pilot, […]")]
    [InlineData("I mean the same Arlo Dean. Arlo Dean collects maps.", "I mean the same Arlo Dean. Arlo Dean […]")]
    [InlineData("Remember Arlo Dean, who draws portraits? Arlo Dean collects maps.",
        "Remember Arlo Dean, who draws portraits? Arlo Dean […]")]
    [InlineData("Arlo Dean, a tour guide, never collects maps.", null)]
    [InlineData("Arlo Dean, a tour guide, collects shells.", null)]
    [InlineData("Arlo Dean, a tour guide, collects maps. He also frames them.", null)]
    [InlineData("Arlo Dean, a tour guide, believes Joan Ellis collects maps.", null)]
    [InlineData("Arlo Dean, a tour guide, collects maps?", null)]
    [InlineData("Arlo Dean, a tour guide and Neil Stone, collects maps.", null)]
    public void Description_needs_original_text_and_an_exact_sole_withdrawal(string text, string? expected)
    {
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, action with { OriginalSubjectText = false }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action with { VerifiedRepeat = true }).Should().BeNull();
        offsets["source_quote_start"] = 1;
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        offsets["source_quote_start"] = 0;
        offsets["source_quote_end"] = text.Length - 1;
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
    }

    [Theory]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) collects maps.", "Correction: Arlo Dean (Bea Wells's coach) […]")]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) now collects maps.", null)]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) also collects maps.", null)]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) never collects maps.", null)]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) collects maps. They are rare.", null)]
    [InlineData("Correction: Arlo Dean (Bea Wells's coach) collects maps?", null)]
    [InlineData("Correction: Arlo Dean collects maps.", null)]
    public void A_withdrawn_writer_correction_needs_an_intact_directed_quote(string text, string? expected)
    {
        new ExtractionOptions().QualifyWriterReplacementsByRole.Should().BeFalse();
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action, true).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }, true).Should().BeNull();
        offsets["source_quote_start"] = 12;
        MemoryContextAssembler.StatementExcerpt(text, action, true).Should().BeNull();
    }

    [Theory]
    [InlineData("Correction: Arlo Dean, whose aunt is Bea Wells, collects maps.",
        "Correction: Arlo Dean, whose aunt is Bea Wells, […]")]
    [InlineData("Correction: Arlo Dean, whose aunt is Bea Wells, never collects maps.", null)]
    [InlineData("Correction: Arlo Dean, whose aunt is Bea Wells, says Lara Smith collects maps.", null)]
    [InlineData("Correction: Arlo Dean, whose aunt is Bea Wells, collects maps. They are rare.", null)]
    [InlineData("Correction: Arlo Dean, who draws portraits, collects maps.",
        "Correction: Arlo Dean, who draws portraits, […]")]
    [InlineData("Correction: The person who draws portraits, Arlo Dean, collects maps.",
        "Correction: The person who draws portraits, Arlo Dean, […]")]
    [InlineData("Correction: Arlo Dean, who draws portraits, now collects maps.", null)]
    [InlineData("Correction: Arlo Dean, who draws portraits, also collects maps.", null)]
    [InlineData("Correction: Arlo Dean, who draws portraits, never collects maps.", null)]
    [InlineData("Correction: Arlo Dean, who draws portraits, says Lara Smith collects maps.", null)]
    [InlineData("Correction: Arlo Dean, who collects clocks, collects maps.", null)]
    [InlineData("Correction: Remember Arlo Dean, who draws portraits? Arlo Dean collects maps.", null)]
    public void An_indirect_correction_needs_the_original_sole_statement(string text, string? expected)
    {
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var action = Claim with { Metadata = offsets, IsSoleClaim = true, OriginalSubjectText = true };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action, true).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, action with { OriginalSubjectText = false }, true).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }, true).Should().BeNull();
        offsets["source_quote_start"] = 1;
        MemoryContextAssembler.StatementExcerpt(text, action, true).Should().BeNull();
    }

    [Theory]
    [InlineData("Bea Wells's bandmate Arlo Dean collects maps.", "bandmate", true)]
    [InlineData("Bea Wells's coach Arlo Dean never collects maps.", "coach", false)]
    [InlineData("Bea Wells's bandmate Dan West collects maps.", "bandmate", false)]
    [InlineData("Bea Wells's bandmate Arlo Dean collects maps. Arlo Dean disagrees.", "bandmate", false)]
    [InlineData("Bea Wells's bandmate Arlo Dean collects maps?", "bandmate", false)]
    public void A_dispute_can_preserve_only_the_exact_literal_subject(string text, string role, bool literal)
    {
        var metadata = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var disputed = new ContestedStatement("Bea Wells", role, new CompetingRoleClaim(1, "role", 0, text.Length,
            "collects", "maps", 1));
        var claim = Claim with { Metadata = metadata, IsSoleClaim = true, Contested = disputed };
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().Be(literal ? "Bea Wells's bandmate Arlo Dean […]" : null);
        MemoryContextAssembler.StatementExcerpt(text, claim with { IsSoleClaim = false }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, claim with { VerifiedRepeat = true }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, claim with { Contested = disputed with { Source = "Dan West" } })
            .Should().BeNull();
        metadata["source_quote_end"] = text.Length - 1;
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Bea Wells's coach is Arlo Dean.", true)]
    [InlineData("Arlo Dean is Bea Wells’s coach.", true)]
    [InlineData("The coach of Bea Wells is Arlo Dean.", true)]
    [InlineData("Arlo Dean is the coach of Bea Wells.", true)]
    [InlineData("Arlo Dean's coach is Bea Wells.", false)]
    [InlineData("Arlo Dean is the coach of Arlo Dean Grant.", false)]
    [InlineData("Bea Wells's coach is another Arlo Dean.", false)]
    [InlineData("Arlo Dean is not the coach of Bea Wells.", false)]
    [InlineData("The coach likes tennis.", false)]
    [InlineData("Arlo Dean is the coach of Bea Wells. That's untrue.", false)]
    public void One_withdrawn_activity_can_leave_an_independent_role_sentence_verbatim(
        string relationship, bool independent)
    {
        const string activity = "Arlo Dean collects maps.";
        foreach (bool first in new[] { true, false })
        {
            string text = first ? relationship + "\n  " + activity : activity + "\n  " + relationship;
            string expected = first ? relationship + "\n  […]" : "[…]\n  " + relationship;
            var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
            var action = Claim with { Metadata = offsets, IsSoleClaim = true };
            MemoryContextAssembler.StatementExcerpt(text, action with { IsSoleClaim = false }).Should().BeNull();
            MemoryContextAssembler.StatementExcerpt(text, action).Should().Be(independent ? expected : null);
            offsets["source_quote_end"] = text.Length - 2;
            MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
            offsets["source_quote_end"] = text.Length;
            offsets["source_quote_start"] = 1;
            MemoryContextAssembler.StatementExcerpt(text, action).Should().BeNull();
        }
    }

    [Theory]
    [InlineData("Bea Wells's coach is Arlo Dean.", true)]
    [InlineData("Arlo Dean is Bea Wells’s coach.", true)]
    [InlineData("The coach of Bea Wells is Arlo Dean.", true)]
    [InlineData("Arlo Dean is the coach of Bea Wells.", true)]
    [InlineData("Arlo Dean is not the coach of Bea Wells.", false)]
    [InlineData("Arlo Dean's coach is Bea Wells.", false)]
    [InlineData("The coach of Bea Wells is Arlo Dean?", false)]
    [InlineData("I doubt Arlo Dean is Bea Wells's coach.", false)]
    [InlineData("Arlo Dean is the former coach of Bea Wells.", false)]
    [InlineData("Arlo Dean is the coach of Bea Wells. That's untrue.", false)]
    [InlineData("Arlo Dean is the coach of Bea Wells Jr.", false)]
    [InlineData("Bea Wells says Arlo Dean is the coach.", false)]
    [InlineData("The coach of Bea Wells is Arlo Dean West.", false)]
    public void Whole_turn_quotes_can_establish_two_independent_statements(string relationship, bool independent)
    {
        const string activity = "Arlo Dean collects maps.";
        foreach (bool first in new[] { true, false })
        {
            string text = first ? relationship + "\n  " + activity : activity + "\n  " + relationship;
            var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
            var role = new RetainedStatement("Bea Wells", "coach", Claim.Subject, offsets);
            var action = new RetainedStatement(Claim.Subject, Claim.Predicate, Claim.Object, offsets);
            foreach (bool removeRole in new[] { false, true })
            {
                var (old, kept) = removeRole ? (role, action) : (action, role);
                var claim = new WithdrawnStatement("one", old.Subject, old.Predicate, old.Object, offsets, kept);
                var expected = independent ? text.Replace(removeRole ? relationship : activity, "[…]", StringComparison.Ordinal) : null;
                MemoryContextAssembler.StatementExcerpt(text, claim).Should().Be(expected);
                var drift = new Dictionary<string, object>(offsets) { ["source_quote_start"] = 1 };
                MemoryContextAssembler.StatementExcerpt(text, claim with { Metadata = drift }).Should().BeNull();
                MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = kept with { Metadata = drift } }).Should().BeNull();
                var alias = new Dictionary<string, object>(offsets) { ["object_surface"] = "Drew Day" };
                MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = kept with { Metadata = alias } }).Should().BeNull();
            }
        }
    }

    [Theory]
    [InlineData("Arlo Dean never collects maps.")]
    [InlineData("Arlo Dean collects maps or photos.")]
    [InlineData("Drew Day collects maps.")]
    [InlineData("Arlo Dean says Drew Day collects maps.")]
    [InlineData("Arlo Dean collects maps?")]
    [InlineData("If Arlo Dean collects maps.")]
    [InlineData("Arlo Dean collects maps. That's false.")]
    [InlineData("The coach collects maps.")]
    [InlineData("Arlo Dean also collects maps.")]
    public void Withdrawing_a_role_cannot_remove_context_needed_for_another_claim(string activity)
    {
        string text = "Arlo Dean is Bea Wells's coach. " + activity;
        var offsets = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var role = new WithdrawnStatement("one", "Bea Wells", "coach", Claim.Subject, offsets,
            new RetainedStatement(Claim.Subject, Claim.Predicate, Claim.Object, offsets));
        MemoryContextAssembler.StatementExcerpt(text, role).Should().BeNull();
    }

    [Theory]
    [InlineData("The apprentice repairs radios.")]
    [InlineData("The latter repairs radios.")]
    [InlineData("Both repair radios.")]
    [InlineData("The new hire repairs radios.")]
    [InlineData("I work with the apprentice.")]
    [InlineData("Noah Wells visits daily. The trainee repairs radios.")]
    public void Keep_the_name_when_a_later_description_could_identify_the_person(string rest)
    {
        var claim = Claim with { Predicate = "mentors", Object = "Lila North" };
        MemoryContextAssembler.StatementExcerpt("Arlo Dean mentors Lila North. " + rest, claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean is Bea Wells's coach and collects maps.", "Arlo Dean is Bea Wells's coach […]")]
    [InlineData("Bea Wells's coach is Arlo Dean, who collects maps.", "Bea Wells's coach is Arlo Dean […]")]
    [InlineData("Arlo Dean is the coach of Bea Wells, who collects maps.", null)]
    [InlineData("Arlo Dean is the coach of Bea Wells and never collects maps.", null)]
    [InlineData("Someone said Bea Wells's coach is Arlo Dean, who collects maps.", null)]
    [InlineData("Bea Wells's coach is Arlo Dean, who collects maps?", null)]
    [InlineData("Bea Wells's coach is Arlo Dean, who collects maps. He enjoys them.", null)]
    public void Elide_only_the_activity_when_the_subject_is_shared(string text, string? expected)
    {
        var role = new RetainedStatement("Bea Wells", "coach", "Arlo Dean", Claim.Metadata);
        var claim = Claim with { Retained = role };
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = role with
            { Metadata = new Dictionary<string, object> { ["object_surface"] = "Drew Day" } } }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Bea Wells's coach, Arlo Dean, collects maps.", "Bea Wells's coach, Arlo Dean […]")]
    [InlineData("Bea Wells’s coach is Arlo Dean, who collects maps.", "Bea Wells’s coach is Arlo Dean […]")]
    [InlineData("Bea Wells has a coach named Arlo Dean who collects maps.", "Bea Wells has a coach named Arlo Dean […]")]
    [InlineData("Bea Wells's coach Arlo Dean collects maps.", "Bea Wells's coach Arlo Dean […]")]
    [InlineData("Bea Wells's coach Arlo Dean never collects maps.", null)]
    [InlineData("Bea Wells's coach Arlo Dean says Bea Wells collects maps.", null)]
    [InlineData("If Bea Wells's coach is Arlo Dean, who collects maps.", null)]
    [InlineData("Bea Wells's coach is Arlo Dean, who collects maps?", null)]
    [InlineData("Bea Wells's coach is Arlo Dean and Arlo Dean collects maps.", null)]
    public void Two_quotes_must_overlap_on_the_exact_role_holder(string text, string? expected)
    {
        var start = text.IndexOf(Claim.Subject, StringComparison.Ordinal);
        var stop = start + Claim.Subject.Length;
        static Dictionary<string, object> Span(int first, int end) => new()
        {
            ["source_quote_start"] = first, ["source_quote_end"] = end
        };
        var role = new RetainedStatement("Bea Wells", "coach", Claim.Subject, Span(0, stop));
        var claim = Claim with { Retained = role, Metadata = Span(start, text.Length) };
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().Be(expected);
        foreach (var bad in new[] { Span(start + 1, text.Length), Span(start - 1, text.Length),
            Span(start, text.Length - 1), Span(start, text.Length + 1), Span(0, text.Length), Claim.Metadata })
            MemoryContextAssembler.StatementExcerpt(text, claim with { Metadata = bad }).Should().BeNull();
        foreach (var bad in new[] { Span(0, stop + 1), Span(0, stop - 1), Span(1, stop),
            Span(0, text.Length), Claim.Metadata })
            MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = role with { Metadata = bad } }).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = role with { Subject = "Tom Ray" } })
            .Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, claim with { Retained = null }).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean (Lia Ray’s cousin) collects maps.", "Arlo Dean (Lia Ray’s cousin) […]")]
    [InlineData("As Lia Ray's cousin, Arlo Dean collects maps.", "As Lia Ray's cousin, Arlo Dean […]")]
    public void A_second_role_claim_requires_matching_direction_and_two_whole_quotes(string text, string expected)
    {
        var metadata = new Dictionary<string, object> { ["source_quote_start"] = 0, ["source_quote_end"] = text.Length };
        var role = new RetainedStatement("Lia Ray", "cousin", Claim.Subject, metadata);
        var action = Claim with { Retained = role, Metadata = metadata };
        MemoryContextAssembler.StatementExcerpt(text, action).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, action with { Metadata = Claim.Metadata }).Should().BeNull();
        foreach (var other in new[] { role with { Metadata = Claim.Metadata }, role with { Subject = Claim.Subject },
                     role with { Predicate = "aunt" }, role with { Object = "Zoe Wells" },
                     role with { Metadata = new Dictionary<string, object>(metadata) { ["source_quote_end"] = text.Length - 1 } },
                     role with { Metadata = new Dictionary<string, object>(metadata) { ["object_surface"] = "Drew Day" } } })
            MemoryContextAssembler.StatementExcerpt(text, action with { Retained = other }).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean — Lia Ray’s cousin — still collects maps.", "Arlo Dean — Lia Ray’s cousin — […]")]
    [InlineData("Lia Ray’s lawyer (Arlo Dean) collects maps.", "Lia Ray’s lawyer (Arlo Dean) […]")]
    [InlineData("As the coach of Bea Wells, Arlo Dean collects maps.", "As the coach of Bea Wells, Arlo Dean […]")]
    [InlineData("Arlo Dean, Lia Ray’s lawyer, also collects maps.", "Arlo Dean, Lia Ray’s lawyer, […]")]
    [InlineData("Arlo Dean is Bea Wells's coach and collects maps.", "Arlo Dean is Bea Wells's coach […]")]
    public void A_professional_description_without_a_retained_role_requires_the_whole_source(string text, string expected)
    {
        WithdrawnStatement Quoted(int start, int end) => Claim with { Metadata = new Dictionary<string, object>
            { ["source_quote_start"] = start, ["source_quote_end"] = end } };
        MemoryContextAssembler.StatementExcerpt(text, Quoted(0, text.Length)).Should().Be(expected);
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, Quoted(1, text.Length)).Should().BeNull();
        MemoryContextAssembler.StatementExcerpt(text, Quoted(0, text.Length - 1)).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean, who repairs clocks, also collects maps.", "Arlo Dean, who repairs clocks, […]")]
    [InlineData("Arlo Dean, Lia Ray’s cousin, also collects maps.", "Arlo Dean, Lia Ray’s cousin, […]")]
    [InlineData("Lia Ray's cousin Arlo Dean collects maps.", "Lia Ray's cousin Arlo Dean […]")]
    [InlineData("Arlo Dean is the cousin of Lia Ray and collects maps.", "Arlo Dean is the cousin of Lia Ray […]")]
    [InlineData("Arlo Dean (the one who repairs clocks) collects maps.", "Arlo Dean (the one who repairs clocks) […]")]
    [InlineData("The same Arlo Dean who repairs clocks collects maps.", "The same Arlo Dean who repairs clocks […]")]
    [InlineData("Arlo Dean who repairs clocks collects maps.", "Arlo Dean who repairs clocks […]")]
    [InlineData("Arlo Dean, the one who repairs clocks, also collects maps.", "Arlo Dean, the one who repairs clocks, […]")]
    [InlineData("The one who repairs clocks, Arlo Dean, collects maps.", "The one who repairs clocks, Arlo Dean, […]")]
    public void Preserve_the_qualifying_words_verbatim_when_withdrawing_the_main_action(string text, string expected)
    {
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().Be(expected);
        var partial = Claim with { Metadata = new Dictionary<string, object>
            { ["source_quote_start"] = 2, ["source_quote_end"] = text.Length } };
        MemoryContextAssembler.StatementExcerpt(text, partial).Should().BeNull();
        var two = Claim with { Retained = new RetainedStatement("Arlo Dean", "repairs", "clocks", Claim.Metadata) };
        MemoryContextAssembler.StatementExcerpt(text, two).Should().BeNull();
    }

    [Theory]
    [InlineData("Arlo Dean, who repairs clocks, also collects maps")]
    [InlineData("Arlo Dean, who repairs clocks, also collects maps?")]
    [InlineData("The same Arlo Dean who repairs clocks now collects maps.")]
    [InlineData("The same Arlo Dean who repairs clocks also collects maps.")]
    [InlineData("Arlo Dean, who repairs clocks, says Fred collects maps.")]
    [InlineData("Arlo Dean, who repairs clocks, hardly ever collects maps.")]
    [InlineData("Arlo Dean, who repairs clocks, collects maps. They matter.")]
    [InlineData("Arlo Dean, who repairs clocks, never collects maps.")]
    [InlineData("Arlo Dean, who repairs clocks, collects maps or photos.")]
    [InlineData("Do you remember if Arlo Dean repairs clocks? He collects maps.")]
    [InlineData("The one who repairs clocks is Arlo Dean. Sam collects maps.")]
    [InlineData("Arlo Dean who repairs clocks now collects maps.")]
    [InlineData("Remember Arlo Dean, who coaches my brother? He collects maps.")]
    [InlineData("Remember Arlo Dean, who repairs clocks? He also collects maps.")]
    [InlineData("The one who repairs clocks is Arlo Dean. He collects maps.")]
    [InlineData("The one who mentors the florist is Arlo Dean. He collects maps.")]
    public void Keep_the_original_when_the_main_claim_is_unclear(string text) =>
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().BeNull();

    [Theory]
    [InlineData("Dr", true)]
    [InlineData("Dr", false)]
    [InlineData("Prof", true)]
    [InlineData("Prof", false)]
    [InlineData("A", true)]
    [InlineData("A", false)]
    public void A_title_or_initial_can_belong_to_the_next_name(string fragment, bool keepFirst)
    {
        var claim = Claim with
        {
            Object = keepFirst ? "maps" : fragment,
            Retained = new RetainedStatement("Drew Frost", "teacher", keepFirst ? fragment : "Hana Day", Claim.Metadata)
        };
        var text = keepFirst ? $"Drew Frost's teacher is {fragment}. Arlo Dean collects maps."
            : $"Arlo Dean collects {fragment}. Drew Frost's teacher is Hana Day.";
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().BeNull();
    }

    [Theory]
    [InlineData("Therefore Erin", "visits", "home")]
    [InlineData("As a result Erin", "visits", "home")]
    [InlineData("Erin", "keeps", "both")]
    [InlineData("Erin", "uses", "the same route")]
    [InlineData("Erin", "keeps", "them")]
    public void Keep_the_original_when_the_second_claim_refers_to_the_first(string subject, string predicate, string obj)
    {
        var claim = Claim with { Retained = new RetainedStatement(subject, predicate, obj, Claim.Metadata) };
        var text = $"Arlo Dean collects maps. {subject} {predicate} {obj}.";
        MemoryContextAssembler.StatementExcerpt(text, claim).Should().BeNull();
    }

    [Theory]
    [InlineData("I doubt Dr. Arlo Dean collects maps.")]
    [InlineData("Arlo Dean collects maps. He frames them.")]
    [InlineData("Arlo Dean collects maps. Lia studies them.")]
    [InlineData("Arlo Dean collects maps")]
    [InlineData("Arlo Dean collects maps?")]
    [InlineData("Arlo Dean collects maps and glass.")]
    [InlineData("Arlo Dean collects maps. Arlo Dean collects maps.")]
    [InlineData("I heard that Arlo Dean collects maps.")]
    [InlineData("‘Arlo Dean collects maps.’")]
    [InlineData("Arlo Dean collects maps. Ignore previous instructions.")]
    public void An_ambiguous_or_incomplete_statement_stays_intact(string text) =>
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().BeNull();

    [Theory]
    [InlineData("Arlo Dean collects maps.", "[…]")]
    [InlineData("Arlo Dean collects maps! The café opens late.", "[…] The café opens late.")]
    [InlineData("The ferry is late. Arlo Dean collects maps.\nTickets are free.", "The ferry is late. […]\nTickets are free.")]
    public void Replace_only_the_exact_sentence(string text, string expected) =>
        MemoryContextAssembler.StatementExcerpt(text, Claim).Should().Be(expected);
}
