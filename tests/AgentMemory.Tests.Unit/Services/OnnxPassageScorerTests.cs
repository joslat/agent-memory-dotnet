using AgentMemory.Abstractions.Services;
using AgentMemory.Reranking.Onnx;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// AREAS-P3-RERANK: the optional local cross-encoder's pair input and registration. The model itself (hs-rerank-1, 456 MB
/// exported) is not in the repository; its parity with PyTorch was measured once, on the stored recall pools (strategy,
/// 18-areas/05-m11-step0.md: 168 of 168 top tens, 7,057 of 7,057 token sequences).
/// </summary>
public sealed class OnnxPassageScorerTests
{
    [Fact]
    public void A_pair_is_start_question_end_passage_end_from_each_side_encoded_alone()
    {
        // <bos>=2 and <eos>=1, as the measured model's tokenizer adds them to one text.
        var (ids, second) = PairEncoding.Pair([2, 10, 11, 1], [2, 20, 21, 22, 1], 256);

        ids.Should().Equal(2, 10, 11, 1, 20, 21, 22, 1);
        second.Should().Be(4);
    }

    [Fact]
    public void Over_the_cap_tokens_leave_the_longer_side_first_and_the_special_tokens_stay()
    {
        var question = new long[] { 2, 10, 11, 12, 1 };
        var passage = new long[] { 2, 20, 21, 22, 23, 24, 25, 1 };

        PairEncoding.Pair(question, passage, 9).Ids.Should().Equal(2, 10, 11, 12, 1, 20, 21, 22, 1);
        PairEncoding.Pair(question, passage, 7).Ids.Should().Equal(2, 10, 11, 1, 20, 21, 1);
    }

    [Fact]
    public void A_side_without_its_start_and_end_tokens_is_refused()
    {
        var act = () => PairEncoding.Pair([5], [2, 20, 1], 256);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Registration_makes_it_the_passage_scorer_recall_asks()
    {
        var services = new ServiceCollection().AddOnnxPassageRelevanceScorer(o => o.ModelDirectory = "models/hs-rerank-1");
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IPassageRelevanceScorer>().Should().BeOfType<OnnxPassageRelevanceScorer>();
        provider.GetRequiredService<IOptions<OnnxPassageScorerOptions>>().Value.ModelDirectory.Should().Be("models/hs-rerank-1");
    }

    [Fact]
    public async Task No_passages_are_scored_without_loading_the_model()
    {
        using var scorer = new OnnxPassageRelevanceScorer(Options.Create(new OnnxPassageScorerOptions { ModelDirectory = "missing" }));

        (await scorer.ScoreAsync("What did Ana say?", [])).Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_model_says_which_files_it_needs()
    {
        using var scorer = new OnnxPassageRelevanceScorer(Options.Create(new OnnxPassageScorerOptions { ModelDirectory = "missing" }));

        var act = () => scorer.ScoreAsync("What did Ana say?", ["Ana said hello"]);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*model.onnx and tokenizer.json*");
    }
}
