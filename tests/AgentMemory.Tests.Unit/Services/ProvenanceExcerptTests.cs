using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// A retired claim is removed from recalled chat through its own saved quote offsets, whatever the sentence looks like.
/// The person's name stays; the retired value never does.
/// </summary>
public sealed class ProvenanceExcerptTests
{
    private static WithdrawnStatement Claim(string text, int? start = null, int? end = null, bool sole = true,
        RetainedStatement? retained = null)
    {
        var offsets = new Dictionary<string, object>();
        if (start is not null) offsets["source_quote_start"] = start.Value;
        if (end is not null) offsets["source_quote_end"] = end.Value;
        return new WithdrawnStatement("m1", "Ilse Varga", "teaches", "violin", offsets, retained) { IsSoleClaim = sole };
    }

    [Theory]
    [InlineData("That same coach, Ilse Varga, teaches violin.", "That same coach, Ilse Varga […]")]
    [InlineData("Back to Ilse Varga. She teaches violin.", "Back to Ilse Varga […]")]
    [InlineData("Ilse Varga teaches violin on Fridays.", "Ilse Varga […]")]
    public void A_whole_turn_claim_keeps_the_name_and_drops_the_value(string text, string expected)
    {
        var (applies, excerpt) = MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 0, text.Length));
        applies.Should().BeTrue();
        excerpt.Should().Be(expected);
    }

    [Fact]
    public void Only_the_quoted_span_is_elided()
    {
        const string text = "Hi there. Ilse Varga teaches violin. See you soon.";
        int start = text.IndexOf("Ilse", StringComparison.Ordinal), end = text.IndexOf(" See", StringComparison.Ordinal);
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, start, end))
            .Should().Be((true, "Hi there. Ilse Varga […] See you soon."));
    }

    [Theory]
    [InlineData("Violin is what Ilse Varga teaches.")]
    [InlineData("She teaches violin.")]
    public void A_turn_that_cannot_keep_the_name_without_the_value_is_withheld(string text) =>
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 0, text.Length)).Should().Be((true, (string?)null));

    [Fact]
    public void Other_claims_or_missing_offsets_leave_the_turn_to_the_existing_checks()
    {
        const string text = "Ilse Varga teaches violin.";
        var kept = new RetainedStatement("Ilse Varga", "lives in", "Graz", new Dictionary<string, object>());
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 0, text.Length, sole: false)).Applies.Should().BeFalse();
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 0, text.Length, retained: kept)).Applies.Should().BeFalse();
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text)).Applies.Should().BeFalse();
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 0, text.Length + 4)).Applies.Should().BeFalse();
        MemoryContextAssembler.ProvenanceExcerpt(text, Claim(text, 5, 2)).Applies.Should().BeFalse();
    }
}
