using AgentMemory.Core.Resolution;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// The said form of a mention (design 53, section 4.1, S1): where a message says the name the writer wrote. A lookup in the message,
/// with no model call and no word list; its one failure is "not located".
/// </summary>
public sealed class SaidFormLocatorTests
{
    private static SaidForm Locate(string text, string written, int? start = null, int? end = null, params string[] kept) =>
        SaidFormLocator.Locate(text, start, end, written, kept);

    [Fact]
    public void A_first_name_said_for_a_stored_full_name_is_located_as_said()
    {
        const string text = "Tomás scored his first goal on Saturday.";
        var said = Locate(text, "Tomás Ruiz");

        said.Located.Should().BeTrue();
        said.Said.Should().Be("Tomás");
        said.Form.Should().Be("given_name");
        said.WrittenDiffers.Should().BeTrue();
        text[said.Start!.Value..said.End!.Value].Should().Be(said.Said, "the offsets are the characters said");
    }

    [Fact]
    public void A_surname_alone_is_a_family_name()
    {
        var said = Locate("Ruiz called this morning.", "Tomás Ruiz");

        said.Form.Should().Be("family_name");
        said.Said.Should().Be("Ruiz");
    }

    [Fact]
    public void The_full_name_said_is_a_full_name_and_the_writer_does_not_differ()
    {
        var said = Locate("I met Tomás Ruiz at the market.", "Tomás Ruiz");

        said.Form.Should().Be("full_name");
        said.Said.Should().Be("Tomás Ruiz");
        said.WrittenDiffers.Should().BeFalse();
    }

    [Fact]
    public void A_quote_span_outside_the_message_reads_the_whole_message_and_says_so()
    {
        var said = Locate("Tomás scored.", "Tomás Ruiz", 50, 60);

        said.Located.Should().BeTrue();
        said.Said.Should().Be("Tomás");
        said.SpanFallback.Should().BeTrue();
    }

    [Fact]
    public void A_name_the_message_does_not_say_is_not_located_and_is_the_written_name()
    {
        var said = Locate("Hello there.", "Tomás Ruiz", 100, 110);

        said.Located.Should().BeFalse();
        said.Said.Should().Be("Tomás Ruiz");
        said.Start.Should().BeNull();
        said.End.Should().BeNull();
        said.Form.Should().Be("other");
        said.WrittenDiffers.Should().BeFalse();
    }

    [Fact]
    public void A_pronoun_end_is_other_and_not_located()
    {
        var said = Locate("She likes green tea.", "Valentina Ríos");

        said.Located.Should().BeFalse();
        said.Form.Should().Be("other");
    }

    [Fact]
    public void A_short_form_is_located_and_is_other()
    {
        var said = Locate("Vale moved to the Madrid office.", "Valentina Ríos");

        said.Located.Should().BeTrue();
        said.Said.Should().Be("Vale");
        said.Form.Should().Be("other");
        said.WrittenDiffers.Should().BeTrue();
    }

    [Fact]
    public void The_longest_run_wins()
    {
        var said = Locate("Ana Maria Lopez and Ana arrived.", "Ana Maria Lopez");

        said.Said.Should().Be("Ana Maria Lopez");
        said.Form.Should().Be("full_name");
        said.Start.Should().Be(0);
    }

    [Fact]
    public void A_tie_goes_to_the_run_nearest_the_start_of_the_span()
    {
        const string text = "Ana met Ana and then Ana left.";
        Locate(text, "Ana Reyes").Start.Should().Be(0);
        // The span starts at the second Ana, so that one is nearest its start.
        var second = text.IndexOf("Ana", 4, StringComparison.Ordinal);
        var within = Locate(text, "Ana Reyes", second, text.Length);
        within.Start.Should().Be(second);
        within.SpanFallback.Should().BeFalse();
    }

    [Fact]
    public void A_name_said_twice_in_one_message_is_the_first_unless_the_quote_points_at_the_other()
    {
        const string text = "Marta saw Tomás, and later Tomás waved.";
        var first = text.IndexOf("Tomás", StringComparison.Ordinal);
        var second = text.LastIndexOf("Tomás", StringComparison.Ordinal);

        Locate(text, "Tomás Ruiz").Start.Should().Be(first);
        Locate(text, "Tomás Ruiz", second, second + 5).Start.Should().Be(second);
    }

    [Fact]
    public void A_span_that_holds_no_name_falls_back_to_the_whole_message()
    {
        const string text = "Marta saw Tomás, and later waved.";
        var said = Locate(text, "Tomás Ruiz", 0, 5);

        said.Said.Should().Be("Tomás");
        said.SpanFallback.Should().BeTrue();
    }

    [Fact]
    public void A_kept_name_is_located_as_a_kept_name()
    {
        var said = Locate("Pepe arrived early.", "José García", null, null, "Pepe");

        said.Located.Should().BeTrue();
        said.Said.Should().Be("Pepe");
        said.Form.Should().Be("kept_name");
        said.WrittenDiffers.Should().BeTrue();
    }

    [Fact]
    public void Punctuation_ends_a_run()
    {
        var said = Locate("Ana, Ruiz and Luna came.", "Ana Ruiz");

        said.Said.Should().Be("Ruiz", "a comma is not a name word, so Ana and Ruiz are two runs and the longer one is kept");
        said.Form.Should().Be("family_name");
    }

    [Fact]
    public void The_name_is_compared_without_regard_to_case()
    {
        var said = Locate("tomás Ruiz is here", "Tomás Ruiz");

        said.Said.Should().Be("tomás Ruiz");
        said.WrittenDiffers.Should().BeFalse();
    }
}
