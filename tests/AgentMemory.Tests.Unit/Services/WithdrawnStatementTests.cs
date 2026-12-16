using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Services;

public sealed class WithdrawnStatementTests
{
    private static readonly WithdrawnStatement Claim =
        new("one", "Arlo Dean", "collects", "maps", new Dictionary<string, object>());

    [Fact]
    public void Original_text_is_the_default() => RecallOptions.Default.OmitWithdrawnStatements.Should().BeFalse();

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
