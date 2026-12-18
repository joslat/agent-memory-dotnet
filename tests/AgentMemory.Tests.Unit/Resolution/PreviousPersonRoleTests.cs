using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class PreviousPersonRoleTests
{
    [Fact]
    public void Existing_correction_readers_do_not_infer_a_relationship()
    {
        const string text = "I got that wrong. Leah Fox plays bass guitar instead of drums.";
        PreviousPersonRole.ReadCorrection(text, "Leah Fox", "plays", "bass guitar", "target").Should().BeNull();
    }

    [Theory]
    [InlineData("Correction: Leah Fox plays bass guitar instead of drums.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums.")]
    public void A_contrast_names_two_objects_without_nominating_a_relationship(string text)
    {
        var cue = PreviousPersonRole.ReadCorrection(text, "Leah Fox", "plays", "bass guitar", "target", allowContrast: true);
        cue.Should().NotBeNull();
        cue!.Role.Should().BeNullOrEmpty();
        cue.Prior!.Value.Should().Be("drums");
        cue.Prior.FactId.Should().Be("target");
        cue.RepeatedSource.Should().BeNull();
        text[cue.SubjectEnd..].Should().Be(" plays bass guitar instead of drums.");
    }

    [Theory]
    [InlineData("Leah Fox plays bass guitar instead of drums.")]
    [InlineData("Maybe I got that wrong. Leah Fox plays bass guitar instead of drums.")]
    [InlineData("I got that wrong. Another Leah Fox plays bass guitar instead of drums.")]
    [InlineData("I got that wrong. Leah Fox also plays bass guitar instead of drums.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums tomorrow.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of bass guitar.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums and piano.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums. She tours.")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums?")]
    [InlineData("I got that wrong. Leah Fox plays bass guitar instead of drums instead of bass.")]
    public void A_contrast_cannot_skip_a_second_claim_or_change_of_subject(string text) =>
        PreviousPersonRole.ReadCorrection(text, "Leah Fox", "plays", "bass guitar", "target", allowContrast: true).Should().BeNull();

    [Fact]
    public void Object_withdrawal_keeps_its_boundary_and_rejects_an_additional_action()
    {
        const string prefix = "Scratch the drums. That same aunt, Leah Fox,";
        var claim = PreviousPersonRole.ReadWithdrawal(prefix + " plays  guitar.", "Leah Fox", "plays", "guitar");
        claim.Should().NotBeNull();
        claim!.Value.Actor.SubjectEnd.Should().Be(prefix.Length);
        claim.Value.Old.Should().Be("drums");
        PreviousPersonRole.ReadWithdrawal(prefix + " also plays  guitar.", "Leah Fox", "plays", "guitar")
            .Should().BeNull();
    }

    [Theory]
    [InlineData("That same aunt, Leah Fox,", false)]
    [InlineData("Leah Fox, the same aunt,", false)]
    [InlineData("Correction about Omar Dale’s aunt. Leah Fox", true)]
    [InlineData("Let me correct what I said about Omar Dale's aunt. Leah Fox", true)]
    public void Repeated_spaces_in_an_action_keep_the_original_subject_boundary(string prefix, bool correction)
    {
        string text = prefix + " plays   bass guitar.";
        var cue = correction ? PreviousPersonRole.ReadCorrection(text, "Leah Fox", "plays", "bass guitar", "prior") :
            PreviousPersonRole.ReadSameRelative(text, "Leah Fox", "plays", "bass guitar");
        cue.Should().NotBeNull();
        text[..cue!.SubjectEnd].Should().Be(prefix);
        var proof = cue.From("Omar Dale", new string('1', 64));
        proof.Matches(text, "Leah Fox", "plays", "bass guitar", correction ? new("prior", true) : null).Should().BeTrue();
    }

    [Theory]
    [InlineData("playsbass guitar.")]
    [InlineData("plays  not bass guitar.")]
    [InlineData("plays\nbass guitar.")]
    [InlineData("plays \tbass guitar.")]
    [InlineData("plays\u00a0bass guitar.")]
    [InlineData("plays  bass  guitar.")]
    [InlineData("plays  bass guitar?")]
    [InlineData("plays  bass guitar. Also plays drums.")]
    [InlineData("replays  bass guitar.")]
    public void Spacing_does_not_allow_a_different_assertion(string action)
    {
        PreviousPersonRole.ReadSameRelative("That same aunt, Leah Fox, " + action,
            "Leah Fox", "plays", "bass guitar").Should().BeNull();
        PreviousPersonRole.ReadCorrection("Correction about Omar Dale’s aunt. Leah Fox " + action,
            "Leah Fox", "plays", "bass guitar", "prior").Should().BeNull();
    }

    [Theory]
    [InlineData("Let me correct what I said about Omar Dale’s aunt. Leah Fox plays guitar.", true)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox plays guitar.", true)]
    [InlineData("Let me correct what he said about Omar Dale's aunt. Leah Fox plays guitar.", false)]
    [InlineData("I heard about Omar Dale's aunt. Leah Fox plays guitar.", false)]
    [InlineData("Correction about Omar Dale's other aunt. Leah Fox plays guitar.", false)]
    [InlineData("Correction about Omar Dale's aunt. She plays guitar.", false)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox plays guitar too.", false)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox also plays guitar.", false)]
    [InlineData("Correction about Omar Dale's aunt. Another Leah Fox plays guitar.", false)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox plays guitar. Keep both.", false)]
    [InlineData("Correction about Omar Dale's aunt? Leah Fox plays guitar.", false)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox plays guitar?", false)]
    [InlineData("Correction about Omar Dale's aunt. Leah Fox, Omar Dale's aunt, plays guitar.", false)]
    [InlineData("Correction about Leah Fox's aunt. Leah Fox plays guitar.", false)]
    public void Named_correction_must_identify_the_speaker_scope_and_single_actor(string text, bool accept)
    {
        var cue = PreviousPersonRole.ReadCorrection(text, "Leah Fox", "plays", "guitar", "earlier");
        if (!accept)
        {
            cue.Should().BeNull();
            return;
        }
        cue.Should().NotBeNull();
        cue!.RepeatedSource.Should().Be("Omar Dale");
        cue.Role.Should().Be("aunt");
        text[cue.SubjectEnd..].Should().Be(" plays guitar.");
        var proof = cue.From("Omar Dale", new string('1', 64));
        proof.Matches(text, "Leah Fox", "plays", "guitar", new("earlier", true)).Should().BeTrue();
        proof.Matches(text, "Leah Fox", "plays", "guitar", new("redirect", true)).Should().BeFalse();
        proof.Matches(text, "Leah Fox", "plays", "guitar", new("earlier", false)).Should().BeFalse();
        proof.Matches(text, "Leah Fox", "plays", "guitar").Should().BeFalse();
    }

    [Theory]
    [InlineData("Let me correct what I said about our plans. Leah Fox plays guitar.")]
    [InlineData("Correction about Omar Dale's address. Leah Fox plays guitar.")]
    [InlineData("Correction about tonight. Omar Dale's aunt plays guitar.")]
    public void An_unrelated_correction_keeps_its_own_policy(string text) =>
        PreviousPersonRole.NamedLead(text).Should().Be(0);

    [Theory]
    [InlineData("guitar too")]
    [InlineData("guitar and piano")]
    [InlineData("guitar perhaps")]
    [InlineData("guitar now")]
    [InlineData("no guitar")]
    [InlineData("guitar or piano")]
    public void The_writer_cannot_hide_a_qualification_in_the_object(string value) =>
        PreviousPersonRole.ReadCorrection($"Correction about Omar Dale's aunt. Leah Fox plays {value}.",
            "Leah Fox", "plays", value, "earlier").Should().BeNull();

    [Fact]
    public void The_previous_role_option_defaults_off() =>
        new IdentityResolutionOptions().ConfirmPeopleByPreviousRole.Should().BeFalse();

    [Fact]
    public void An_explicit_resumption_pins_the_named_source_and_the_earlier_conversation()
    {
        const string text = "Returning to Sarah Hunt’s niece. Lucy Lowe repairs bicycles.";
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
        var parsed = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles", allowResumption: true)!;
        parsed.RepeatedSource.Should().Be("Sarah Hunt");
        text[parsed.SubjectEnd..].Should().Be(" repairs bicycles.");
        var held = parsed.From("Sarah Hunt", new string('A', 64));
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        (held with { Source = "Sarah Hyatt" }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        (held with { PreviousContext = null }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        (held with { Resumed = false }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        PreviousPersonRole.ReadWithdrawal("Scratch the cars. " + text, "Lucy Lowe", "repairs", "bicycles")
            .Should().BeNull();
    }

    [Theory]
    [InlineData("That was Sarah Hunt’s niece I mentioned earlier.", true)]
    [InlineData("That is Sarah Hunt's niece I just mentioned.", true)]
    [InlineData("That’s Sarah Hunt's niece I mentioned.", true)]
    [InlineData("That was Sarah Hunt's niece.", false)]
    [InlineData("That was not Sarah Hunt's niece I mentioned.", false)]
    [InlineData("That was Sarah Hunt's niece he mentioned.", false)]
    [InlineData("That was Sarah Hunt's niece I mentioned last year.", false)]
    [InlineData("That was Sarah Hunt's other niece I mentioned.", false)]
    [InlineData("That might be Sarah Hunt's niece I mentioned.", false)]
    [InlineData("That was Sarah Hunt's colleague I mentioned.", false)]
    [InlineData("I mentioned Sarah Hunt's niece earlier.", false)]
    [InlineData("That was Lucy Lowe's niece I mentioned earlier.", false)]
    [InlineData("That was Sarah Hunt's niece I mentioned earlier?", false)]
    public void Recalling_a_named_relative_needs_an_explicit_reference_by_the_speaker(string lead, bool qualifies)
    {
        string text = lead + " Lucy Lowe repairs bicycles.";
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
        var parsed = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles", allowResumption: true);
        if (!qualifies)
        {
            parsed.Should().BeNull();
            return;
        }
        parsed.Should().NotBeNull();
        parsed!.RepeatedSource.Should().Be("Sarah Hunt");
        parsed.Role.Should().Be("niece");
        text[parsed.SubjectEnd..].Should().Be(" repairs bicycles.");
        var evidence = parsed.From("Sarah Hunt", new string('A', 64));
        evidence.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        evidence.Matches(text, "Lucy Lowe", "repairs", "bicycles", new("earlier", true)).Should().BeFalse();
    }

    [Theory]
    [InlineData("The same niece, Lucy Lowe, repairs bicycles.", true)]
    [InlineData("Lucy Lowe, that same niece, repairs bicycles.", true)]
    [InlineData("The same niece, Lucy Lowe, also repairs bicycles.", false)]
    [InlineData("The niece I mentioned, Lucy Lowe, repairs bicycles.", false)]
    [InlineData("Lucy Lowe, the niece we discussed, repairs bicycles.", false)]
    public void A_correction_needs_an_explicit_same_relative_and_a_plain_action(string text, bool same)
    {
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().NotBeNull();
        var claim = PreviousPersonRole.ReadSameRelative(text, "Lucy Lowe", "repairs", "bicycles");
        (claim?.Role == "niece").Should().Be(same);
    }

    [Theory]
    [InlineData("The same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("That same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("The niece I mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("Lucy Lowe, that niece I mentioned, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece I just mentioned, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece we discussed, also repairs bicycles.")]
    public void Only_the_store_can_supply_the_earlier_endpoint(string text)
    {
        var relative = PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles");
        relative.Should().NotBeNull();
        relative!.Role.Should().Be("niece");
        text[..relative.SubjectEnd].Should().EndWith(",");
        var held = relative.From("Sarah Hunt", new string('A', 64));
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeTrue();
        held.Matches(text, "Lucy Lowe", "repairs", "cars").Should().BeFalse();
        held.Matches(text, "Lucy Lowe", "repairs", "bicycles", new("target", true)).Should().BeFalse();
        (held with { CounterpartDecisionId = "other" }).Matches(text, "Lucy Lowe", "repairs", "bicycles").Should().BeFalse();
        PersonQualifier.NamedRole(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
    }

    [Theory]
    [InlineData("That same niece, Lucy Lowe, repairs bicycles?")]
    [InlineData("That same niece, Lucy Lowe, never repairs bicycles.")]
    [InlineData("That same niece, Lucy Lowe, says Sid Owen repairs bicycles.")]
    [InlineData("The same niece, Lucy Lowe, repairs bicycles or skis.")]
    [InlineData("Lucy Lowe, the same lawyer, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece, repairs bicycles.")]
    [InlineData("Lucy Lowe, another niece we discussed, repairs bicycles.")]
    [InlineData("Lucy Lowe, the niece I have not mentioned, repairs bicycles.")]
    [InlineData("That niece I never mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned. Lucy Lowe repairs bicycles.")]
    [InlineData("That niece I just mentioned, Lucy Lowe, might repair bicycles.")]
    [InlineData("A niece I just mentioned, Lucy Lowe, repairs bicycles.")]
    [InlineData("That niece I just mentioned, Sally Howe, repairs bicycles.")]
    [InlineData("The niece I mentioned, Lucy Lowe, usually repairs bicycles.")]
    [InlineData("I think that same niece, Lucy Lowe, repairs bicycles.")]
    [InlineData("That same niece, Lucy, repairs bicycles.")]
    [InlineData("Lucy Lowe, the same niece, and Ted West repairs bicycles.")]
    public void A_title_or_incomplete_statement_cannot_supply_a_reference(string text) =>
        PreviousPersonRole.Read(text, "Lucy Lowe", "repairs", "bicycles").Should().BeNull();
}
