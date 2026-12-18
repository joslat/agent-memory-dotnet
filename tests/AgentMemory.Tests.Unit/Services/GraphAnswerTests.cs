using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Services;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Services;

public sealed class GraphAnswerTests
{
    private static Fact F(string s, string p, string o) => new() { FactId = $"{s}|{p}|{o}", Subject = s, Predicate = p, Object = o, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };

    private static readonly Fact Runs = F("Kira Holt", "runs", "the bakery on Mill Lane");
    private static readonly Fact Teaches = F("Kira Holt", "teaches", "the pottery class");
    private static readonly Fact Aunt = F("Dev Marsh", "aunt", "Kira Holt");
    private static readonly Fact Other = F("Ann Bell", "runs", "the forge");

    [Theory]
    [InlineData("runs", "run")]
    [InlineData("running", "run")]
    [InlineData("teaches", "teach")]
    [InlineData("bakeries", "bakery")]
    [InlineData("repaired", "repair")]
    [InlineData("classes", "class")]
    [InlineData("Marsh's", "marsh")]
    [InlineData("Marsh’s", "marsh")]
    public void Words_are_compared_as_stems(string word, string stem) => GraphAnswer.Stem(word).Should().Be(stem);

    [Theory]
    [InlineData("Which shop does Dev Marsh's aunt run?", true, "aunt")]
    [InlineData("What does the aunt of Dev Marsh teach?", true, "aunt")]
    [InlineData("Which shop does dev marsh’s aunt run?", true, "aunt")]
    [InlineData("Which shop does Dev Marsh run?", false, null)]
    [InlineData("What does Dev Marshall's aunt run?", false, null)]
    public void A_possessive_after_the_anchor_asks_through_a_relationship(string question, bool requested, string? word) =>
        GraphAnswer.Hop(question, ["Dev Marsh"]).Should().Be((requested, word));

    [Fact]
    public void Only_the_anchors_own_relationship_answers_a_possessive()
    {
        GraphAnswer.Relations([Aunt, Runs], ["Dev Marsh"], "aunt").Should().Equal(Aunt);
        GraphAnswer.Relations([Aunt, Runs], ["Kira Holt"], "aunt").Should().BeEmpty();
        GraphAnswer.Relations([Aunt], ["Dev Marsh"], "uncle").Should().BeEmpty();
    }

    [Theory]
    [InlineData("Which shop does Kira Holt run?", new[] { "runs" })]
    [InlineData("What does Kira Holt teach?", new[] { "teaches" })]
    [InlineData("Where does Kira Holt run a bakery?", new[] { "runs" })]
    [InlineData("What does Kira Holt do these days?", new[] { "runs", "teaches" })]
    [InlineData("What does Kira Holt do for work?", new[] { "runs", "teaches" })]
    [InlineData("Which shop does Kira Holt own?", new string[0])]
    public void Claims_that_share_a_content_word_answer(string question, string[] predicates) =>
        GraphAnswer.Select(question, [Runs, Teaches, Other], ["Kira Holt"], ["Kira Holt"], 3)
            .Select(f => f.Predicate).Should().BeEquivalentTo(predicates);

    [Fact]
    public void Another_persons_claim_never_answers_and_the_cap_holds()
    {
        GraphAnswer.Select("Who runs the forge?", [Runs, Other], ["Kira Holt"], [], 3).Should().Equal(Runs);
        GraphAnswer.Select("What does Kira Holt do?", [Runs, Teaches], ["Kira Holt"], ["Kira Holt"], 1).Should().Equal(Runs);
    }
}
