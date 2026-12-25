using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Extraction.Llm;
using AgentMemory.LongMemEval;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.LongMemEval;

/// <summary>
/// PLAN 40.10. <c>--preset</c> measures what a user gets: the shipped defaults, or those plus the Conversational preset
/// object. Without it, the sealed profile is untouched.
/// </summary>
public sealed class PresetWiringTests
{
    [Theory]
    [InlineData(null, "sealed")]
    [InlineData("sealed", "sealed")]
    [InlineData("defaults", "defaults")]
    [InlineData("Conversational", "conversational")]
    [InlineData("recommended", "recommended")]
    [InlineData("evidence-selection", "evidence-selection")]
    public void The_preset_option_parses(string? value, string expected)
    {
        LongMemEvalPresets.Token(LongMemEvalPresets.Parse(value)).Should().Be(expected);
    }

    [Fact]
    public void An_unknown_preset_is_refused()
    {
        var act = () => LongMemEvalPresets.Parse("everything");

        act.Should().Throw<ArgumentException>().WithMessage("*evidence-selection*");
    }

    /// <summary>The recall-only arm reads the store Recommended prepared, so both seal to one identity.</summary>
    [Fact]
    public void Evidence_selection_seals_exactly_as_recommended_and_recommended_is_unchanged()
    {
        LongMemEvalPresets.Seal("x", LongMemEvalPreset.EvidenceSelection).Should().Be(LongMemEvalPresets.Seal("x", LongMemEvalPreset.Recommended));
        LongMemEvalPresets.Seal("x", LongMemEvalPreset.Recommended).Should().Be("x+preset:recommended");
    }

    [Fact]
    public void Evidence_selection_changes_recall_only_and_leaves_extraction_as_recommended()
    {
        var arm = LongMemEvalMemoryProfile.ProductOptions(LongMemEvalPreset.EvidenceSelection, false, false);
        var recommended = LongMemEvalMemoryProfile.ProductOptions(LongMemEvalPreset.Recommended, false, false);

        arm.Recall.Should().BeEquivalentTo(MemoryOptions.CreateRecommended().Recall.WithMeasuredSelection());
        arm.Recall.FactSelectionReader.Should().BeTrue();
        recommended.Recall.FactSelectionReader.Should().BeFalse();
        arm.Extraction.Should().BeEquivalentTo(recommended.Extraction);
        arm.Extraction.ExtractionContextTurns.Should().NotBe(4);
    }

    [Fact]
    public void Evidence_selection_configures_extraction_as_recommended_does()
    {
        using var arm = Resolve(LongMemEvalPreset.EvidenceSelection, enableBatchedPreparation: true);
        using var recommended = Resolve(LongMemEvalPreset.Recommended, enableBatchedPreparation: true);

        arm.GetRequiredService<IOptions<LlmExtractionOptions>>().Value
            .Should().BeEquivalentTo(recommended.GetRequiredService<IOptions<LlmExtractionOptions>>().Value);
    }

    [Fact]
    public void Evidence_selection_coverage_is_honest_about_the_recall_stack_and_the_writer()
    {
        var coverage = LongMemEvalPresets.Coverage(LongMemEvalPreset.EvidenceSelection);
        var exercised = (string[])coverage.GetType().GetProperty("exercised")!.GetValue(coverage)!;
        var notExercised = (string[])coverage.GetType().GetProperty("notExercised")!.GetValue(coverage)!;

        exercised.Should().Contain(["FanOut.Enabled=false", "Extraction.BitemporalChanges", "FactSelectionReader", "NamesakeLineJudge",
            "FactSelectionReferentLane", "FactSelectionRelationAnchor", "FactSelectionRelationEdges", "PastConversationMessages"]);
        notExercised.Should().Contain(item => item.StartsWith("UseMemoryWriter", StringComparison.Ordinal));
        notExercised.Should().Contain(item => item.StartsWith("ExtractionContextTurns", StringComparison.Ordinal));
        notExercised.Should().Contain(item => item.StartsWith("LlmExtractionOptions.ApplyEvidenceSelection", StringComparison.Ordinal));
        notExercised.Should().Contain(item => item.StartsWith("IdentityResolutionOptions.ApplyEvidenceSelection", StringComparison.Ordinal));
    }

    /// <summary>
    /// The selection reader asks the identity adjudicator, and the extraction client must stay at zero calls in prepared
    /// evaluation, so only this arm, and only when given a reader client, registers a dedicated adjudication client.
    /// </summary>
    [Fact]
    public void A_dedicated_identity_reader_is_registered_only_for_evidence_selection_with_a_client()
    {
        var reader = Substitute.For<IChatClient>();
        static object? Factory(ServiceCollection services) =>
            services.Single(d => d.ServiceType == typeof(IIdentityAdjudicator)).ImplementationFactory;

        var withReader = Configure(LongMemEvalPreset.EvidenceSelection, reader);
        var noReader = Configure(LongMemEvalPreset.EvidenceSelection, null);
        var recommendedWithReader = Configure(LongMemEvalPreset.Recommended, reader);
        var recommended = Configure(LongMemEvalPreset.Recommended, null);

        Factory(noReader).Should().BeSameAs(Factory(recommended));
        Factory(recommendedWithReader).Should().BeSameAs(Factory(recommended), "other presets never take the reader");
        Factory(withReader).Should().NotBeSameAs(Factory(recommended));
    }

    /// <summary>A store built under one configuration is never reused under another.</summary>
    [Fact]
    public void A_preset_is_sealed_into_the_extraction_identity()
    {
        LongMemEvalPresets.Seal("zai-org/GLM-5.3-Flash@bitdeer", LongMemEvalPreset.Sealed).Should().Be("zai-org/GLM-5.3-Flash@bitdeer");
        LongMemEvalPresets.Seal("zai-org/GLM-5.3-Flash@bitdeer", LongMemEvalPreset.Conversational)
            .Should().Be("zai-org/GLM-5.3-Flash@bitdeer+preset:conversational");
        LongMemEvalPresets.Seal("m", LongMemEvalPreset.Defaults).Should().NotBe(LongMemEvalPresets.Seal("m", LongMemEvalPreset.Conversational));
    }

    [Fact]
    public void Conversational_reaches_memory_and_extraction_options_through_the_preset_objects()
    {
        using var provider = Resolve(LongMemEvalPreset.Conversational, enableBatchedPreparation: true);

        var memory = provider.GetRequiredService<IOptions<MemoryOptions>>().Value;
        memory.FanOut.Enabled.Should().BeTrue();
        memory.Isolation.Mode.Should().Be(MemoryIsolationMode.StrictMultiTenant);
        memory.Recall.MaxRelationships.Should().Be(5);
        memory.Extraction.SupersedeReplacedFacts.Should().BeTrue();
        memory.OwnerFirstVectorThreshold.Should().Be(new MemoryOptions().OwnerFirstVectorThreshold, "the product default, not the sealed pin");

        var llm = provider.GetRequiredService<IOptions<LlmExtractionOptions>>().Value;
        llm.TemporalValidity.Should().Be(TemporalValidityMode.Extract);
        llm.MarkCorrections.Should().BeTrue();
        llm.CaptureEventCompanions.Should().BeTrue();
        llm.UseMultiSessionBatchExtraction.Should().BeTrue("the harness still selects its own extractor");
    }

    [Fact]
    public void Defaults_measure_the_shipped_defaults_not_the_sealed_pins()
    {
        using var provider = Resolve(LongMemEvalPreset.Defaults, enableBatchedPreparation: false);

        var memory = provider.GetRequiredService<IOptions<MemoryOptions>>().Value;
        memory.OwnerFirstVectorThreshold.Should().Be(new MemoryOptions().OwnerFirstVectorThreshold);
        memory.FanOut.Enabled.Should().BeFalse();
        memory.Isolation.Mode.Should().Be(MemoryIsolationMode.SingleTenant);

        var llm = provider.GetRequiredService<IOptions<LlmExtractionOptions>>().Value;
        llm.CaptureUserName.Should().Be(new LlmExtractionOptions().CaptureUserName, "the shipped default, not the sealed pin");
        llm.UseUnifiedExtraction.Should().BeFalse("an evaluation profile prepares nothing, in every arm alike");
    }

    [Fact]
    public void Without_a_preset_the_sealed_pins_stay()
    {
        using var provider = Resolve(LongMemEvalPreset.Sealed, enableBatchedPreparation: false);

        provider.GetRequiredService<IOptions<MemoryOptions>>().Value.OwnerFirstVectorThreshold.Should().Be(0);
        provider.GetRequiredService<IOptions<LlmExtractionOptions>>().Value.CaptureUserName.Should().BeFalse();
    }

    /// <summary>
    /// AMREC001. The Recommended arm: the preset objects, with bitemporal changes on as the preset ships them (the arm's
    /// own --bitemporal-changes only adds), and the writer named as not exercised (preparation extracts in batches).
    /// </summary>
    [Fact]
    public void Recommended_reaches_the_options_through_the_preset_objects_and_says_the_writer_is_not_exercised()
    {
        using var provider = Resolve(LongMemEvalPreset.Recommended, enableBatchedPreparation: true);

        var memory = provider.GetRequiredService<IOptions<MemoryOptions>>().Value;
        memory.Extraction.BitemporalChanges.Should().BeTrue();
        memory.FanOut.Enabled.Should().BeFalse("Recommended disables automatic splitting; Conversational remains frozen");
        provider.GetRequiredService<IOptions<LlmExtractionOptions>>().Value.UseMemoryWriter.Should().BeTrue();
        LongMemEvalMemoryProfile.ProductOptions(LongMemEvalPreset.Conversational, false, false).Extraction.BitemporalChanges.Should().BeFalse();
        LongMemEvalPresets.Seal("m", LongMemEvalPreset.Recommended).Should().Be("m+preset:recommended");

        var coverage = LongMemEvalPresets.Coverage(LongMemEvalPreset.Recommended);
        var exercised = (string[])coverage.GetType().GetProperty("exercised")!.GetValue(coverage)!;
        exercised.Should().Contain("FanOut.Enabled=false").And.NotContain("FanOut");
        var notExercised = (string[])coverage.GetType().GetProperty("notExercised")!.GetValue(coverage)!;
        notExercised.Should().Contain(item => item.StartsWith("UseMemoryWriter", StringComparison.Ordinal));
    }

    [Fact]
    public void The_report_says_what_of_the_preset_a_prepared_pair_cannot_exercise()
    {
        var coverage = LongMemEvalPresets.Coverage(LongMemEvalPreset.Conversational);
        var notExercised = (string[])coverage.GetType().GetProperty("notExercised")!.GetValue(coverage)!;

        notExercised.Should().Contain(item => item.StartsWith("SkipPlainQuestions", StringComparison.Ordinal));
        notExercised.Should().Contain(item => item.StartsWith("DeferQuestionTurns", StringComparison.Ordinal));
    }

    private static ServiceCollection Configure(LongMemEvalPreset preset, IChatClient? identityReader) =>
        LongMemEvalMemoryProfile.ConfigureServices(
            "bolt://localhost:7687",
            Substitute.For<IEmbeddingGenerator<string, Embedding<float>>>(),
            Substitute.For<IChatClient>(),
            LongMemEvalMemoryMode.Structured,
            "test-model",
            embeddingDimensions: 1024,
            enableBatchedPreparation: true,
            maxConcurrentBatchesPerExtraction: 1,
            maxConcurrentExtractionBatches: 0,
            usePredicateVocabulary: false,
            assistantContent: AssistantContentMode.Ignore,
            resolveTemporalQueries: false,
            rescueShortOwnerResults: false,
            supersedeReplacedFacts: false,
            linkFactsToEntities: false,
            nodeDistanceReranking: false,
            temporalValidity: false,
            captureIdentityAliases: false,
            resolveSupersessions: false,
            recallFanOut: false,
            phase30: PhaseThirtyFeatures.AllOff,
            graphRagIndexName: null,
            preset: preset,
            identityReaderClient: identityReader);

    private static ServiceProvider Resolve(LongMemEvalPreset preset, bool enableBatchedPreparation) =>
        LongMemEvalMemoryProfile.ConfigureServices(
                "bolt://localhost:7687",
                Substitute.For<IEmbeddingGenerator<string, Embedding<float>>>(),
                Substitute.For<IChatClient>(),
                LongMemEvalMemoryMode.Structured,
                "test-model",
                embeddingDimensions: 1024,
                enableBatchedPreparation: enableBatchedPreparation,
                maxConcurrentBatchesPerExtraction: 1,
                maxConcurrentExtractionBatches: 0,
                usePredicateVocabulary: false,
                assistantContent: AssistantContentMode.Ignore,
                resolveTemporalQueries: false,
                rescueShortOwnerResults: false,
                supersedeReplacedFacts: false,
                linkFactsToEntities: false,
                nodeDistanceReranking: false,
                temporalValidity: false,
                captureIdentityAliases: false,
                resolveSupersessions: false,
                recallFanOut: false,
                phase30: PhaseThirtyFeatures.AllOff,
                graphRagIndexName: null,
                preset: preset)
            .BuildServiceProvider();
}
