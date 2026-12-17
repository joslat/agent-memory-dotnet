using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Extraction.Llm;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class SourceFamilyDeclarationTests
{
    private static Message Turn(string text) => new()
    {
        MessageId = "source", ConversationId = "conversation", SessionId = "session",
        Role = "user", Content = text, TimestampUtc = DateTimeOffset.UtcNow
    };

    [Fact]
    public void The_local_reader_defaults_off() =>
        new LlmExtractionOptions().MemoryWriterReadFamilyDeclarations.Should().BeFalse();

    [Theory]
    [InlineData("The daughter of Julia North is Ellen West.")]
    [InlineData("Ellen West is Julia North’s daughter.")]
    [InlineData("Julia North has a daughter named Ellen West.")]
    [InlineData("Julia North's daughter is Ellen West.")]
    public void The_whole_turn_determines_both_names_and_the_direction(string text)
    {
        var read = SourceFamilyDeclaration.Read(Turn(text), "owner")!;
        (read.Owner, read.Root, read.Text).Should().Be(("owner", "source", text));
        (read.Role.Subject, read.Role.Predicate, read.Role.Object).Should().Be(("Julia North", "daughter", "Ellen West"));
        read.Role.SourceQuoteStart.Should().Be(0);
        read.Role.SourceQuoteEnd.Should().Be(text.Length);
        read.Role.SourceTurn.Should().Be(1);
        read.Role.SourceRole.Should().Be("user");
    }

    [Theory]
    [InlineData("Ellen West is Julia North's daughter?")]
    [InlineData("Ellen West is Julia North's daughter. Or maybe not.")]
    [InlineData("My Cousin is Julia North's daughter.")]
    [InlineData("Lake Academy is Julia North's daughter.")]
    [InlineData("Julia North had a daughter named Ellen West.")]
    [InlineData("Did Ellen West say Julia North is Petra Cole's daughter.")]
    [InlineData("Julia North's daughter may be Ellen West.")]
    [InlineData("Possibly Ellen West is Julia North's daughter.")]
    [InlineData("Julia North has a daughter named Ellen West or Alma Blake.")]
    [InlineData("Ellen West is Julia North's coach.")]
    [InlineData("Ellen West is Julia North's former daughter.")]
    [InlineData("Julia North is Julia North's daughter.")]
    [InlineData("Ellen is Julia North's daughter.")]
    [InlineData("Ellen West is Julia North's daughter.\n")]
    public void Other_claims_remain_with_the_writer(string text) =>
        SourceFamilyDeclaration.Read(Turn(text), "owner").Should().BeNull();

    [Fact]
    public void Only_live_plain_user_turns_with_an_owner_and_root_qualify()
    {
        var original = Turn("Ellen West is Julia North's daughter.");
        SourceFamilyDeclaration.Read(original, " ").Should().BeNull();
        foreach (var other in new[]
        {
            original with { MessageId = "" }, original with { Role = "assistant" },
            original with { Role = "tool" }, original with { ToolCallIds = ["call"] },
            original with { InvalidatedAtUtc = DateTimeOffset.UtcNow },
            original with { Content = new string('A', 2050) + original.Content }
        })
            SourceFamilyDeclaration.Read(other, "owner").Should().BeNull();
    }
}
