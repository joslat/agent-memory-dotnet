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

    private static string Tokenizer(string postProcessor)
    {
        var dir = Path.Combine(Path.GetTempPath(), "am-pair-template-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tokenizer.json");
        File.WriteAllText(path, "{\"version\":\"1.0\",\"model\":{\"vocab\":{\"a\":0}},\"post_processor\":" + postProcessor + "}");
        return path;
    }

    private const string Measured = "{\"type\":\"TemplateProcessing\",\"single\":[],\"pair\":[{\"SpecialToken\":{\"id\":\"<bos>\",\"type_id\":0}},{\"Sequence\":{\"id\":\"A\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"<eos>\",\"type_id\":0}},{\"Sequence\":{\"id\":\"B\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"<eos>\",\"type_id\":0}}]}";
    private const string Bert = "{\"type\":\"TemplateProcessing\",\"pair\":[{\"SpecialToken\":{\"id\":\"[CLS]\",\"type_id\":0}},{\"Sequence\":{\"id\":\"A\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"[SEP]\",\"type_id\":0}},{\"Sequence\":{\"id\":\"B\",\"type_id\":1}},{\"SpecialToken\":{\"id\":\"[SEP]\",\"type_id\":1}}]}";

    [Theory]
    [InlineData(Measured, 0)]
    [InlineData(Bert, 1)]
    [InlineData("{\"type\":\"BertProcessing\",\"sep\":[\"[SEP]\",102],\"cls\":[\"[CLS]\",101]}", 1)]
    [InlineData("{\"type\":\"Sequence\",\"processors\":[{\"type\":\"ByteLevel\"}," + Measured + "]}", 0)]
    public void A_start_A_end_B_end_template_is_read_with_its_passage_type(string postProcessor, int passageType) =>
        PairTemplate.PassageTypeId(Tokenizer(postProcessor)).Should().Be(passageType);

    [Theory]
    [InlineData("{\"type\":\"RobertaProcessing\",\"sep\":[\"</s>\",2],\"cls\":[\"<s>\",0]}")]
    [InlineData("null")]
    [InlineData("{\"type\":\"TemplateProcessing\",\"pair\":[{\"SpecialToken\":{\"id\":\"<s>\",\"type_id\":0}},{\"Sequence\":{\"id\":\"A\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"</s>\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"</s>\",\"type_id\":0}},{\"Sequence\":{\"id\":\"B\",\"type_id\":0}},{\"SpecialToken\":{\"id\":\"</s>\",\"type_id\":0}}]}")]
    public void Any_other_pair_template_is_refused_at_load(string postProcessor)
    {
        var act = () => PairTemplate.PassageTypeId(Tokenizer(postProcessor));

        act.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public async Task A_failed_load_is_tried_again_after_the_retry_window()
    {
        var dir = Path.GetDirectoryName(Tokenizer("{\"type\":\"RobertaProcessing\"}"))!;
        using var scorer = new OnnxPassageRelevanceScorer(Options.Create(new OnnxPassageScorerOptions { ModelDirectory = dir }));

        var first = () => scorer.ScoreAsync("What did Ana say?", ["Ana said hello"]);
        await first.Should().ThrowAsync<InvalidOperationException>();          // no model.onnx yet
        File.WriteAllText(Path.Combine(dir, "model.onnx"), "not a model");
        await first.Should().ThrowAsync<InvalidOperationException>();          // the same error, inside the window

        scorer.RetryLoadAfter = TimeSpan.Zero;
        await first.Should().ThrowAsync<NotSupportedException>();              // tried again: now the template is read
    }
}
