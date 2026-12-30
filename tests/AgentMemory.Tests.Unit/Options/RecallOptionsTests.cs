using FluentAssertions;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Tests.Unit.OptionsTests;

public class RecallOptionsTests
{
    [Fact]
    public void Default_MaxRecentMessagesIs10()
    {
        var options = new RecallOptions();
        options.MaxRecentMessages.Should().Be(10);
    }

    [Fact]
    public void Default_MaxRelevantMessagesIs5()
    {
        var options = new RecallOptions();
        options.MaxRelevantMessages.Should().Be(5);
    }

    [Fact]
    public void Default_MaxEntitiesIs10()
    {
        var options = new RecallOptions();
        options.MaxEntities.Should().Be(10);
    }

    [Fact]
    public void Default_MaxPreferencesIs5()
    {
        var options = new RecallOptions();
        options.MaxPreferences.Should().Be(5);
    }

    [Fact]
    public void Default_MaxFactsIs10()
    {
        var options = new RecallOptions();
        options.MaxFacts.Should().Be(10);
    }

    [Fact]
    public void Default_MaxTracesIs3()
    {
        var options = new RecallOptions();
        options.MaxTraces.Should().Be(3);
    }

    [Fact]
    public void Default_MaxGraphRagItemsIs5()
    {
        var options = new RecallOptions();
        options.MaxGraphRagItems.Should().Be(5);
    }

    [Fact]
    public void Default_MinSimilarityScoreIs070()
    {
        var options = new RecallOptions();
        options.MinSimilarityScore.Should().Be(0.7);
    }

    [Fact]
    public void Default_BlendModeIsBlended()
    {
        var options = new RecallOptions();
        options.BlendMode.Should().Be(RetrievalBlendMode.Blended);
    }

    [Fact]
    public void Default_StaticDefaultMatchesNewInstance()
    {
        var instance = new RecallOptions();
        var staticDefault = RecallOptions.Default;

        staticDefault.MaxRecentMessages.Should().Be(instance.MaxRecentMessages);
        staticDefault.MaxEntities.Should().Be(instance.MaxEntities);
        staticDefault.BlendMode.Should().Be(instance.BlendMode);
    }

    [Fact]
    public void Default_AllMaxValuesArePositive()
    {
        var options = new RecallOptions();
        options.MaxRecentMessages.Should().BePositive();
        options.MaxRelevantMessages.Should().BePositive();
        options.MaxEntities.Should().BePositive();
        options.MaxFacts.Should().BePositive();
        options.MaxPreferences.Should().BePositive();
        options.MaxTraces.Should().BePositive();
        options.MaxGraphRagItems.Should().BePositive();
    }

    [Fact]
    public void DiagnosticsContract_IsAvailableAndDefaultOff()
    {
        var property = typeof(RecallOptions).GetProperty("IncludeDiagnostics");

        property.Should().NotBeNull(
            "ranked retrieval evidence must be explicitly opt-in on each recall");
        property!.GetValue(new RecallOptions()).Should().Be(false);
    }

    [Fact]
    public void WithMeasuredSelection_sets_the_kept_stack_the_sealed_reads_measured_and_nothing_else()
    {
        var host = new RecallOptions { MaxFacts = 12, EventDetails = true, PersonDetails = true, FactRerankPool = 50, NamesakeLineJudgePreferences = true, FactSelectionReferentLane = 40 };

        host.WithMeasuredSelection().Should().Be(host with
        {
            // ONE-GATE (24 Dec): the facts block holds only what the reader picked, so neither step that adds facts after
            // the reader has chosen runs, whatever the host set.
            PersonDetails = false,
            EventDetails = false,
            NamesakeLineJudge = true,
            NamesakeLineJudgePreferences = false,
            FactRerankPool = RecallOptions.DefaultFactSelectionPool,
            FactSelectionReader = true,
            FactSelectionPicksOnly = true,
            PastConversationMessages = 10,
            PastMessagesWithheldWhenPartlyCorrected = true,
            PastMessagesKept = 6,
            // LANE-OFF (27 Dec): asked without the referent lane on two sealed stores, the preset kept every prompt it passed
            // (149 of 200 both ways, forbidden prompts 42 both ways) for about a third less recall input; the lane stays an
            // option, off in the preset whatever the host set.
            FactSelectionReferentLane = 0,
            FactSelectionRelationAnchor = true,
            FactSelectionRelationEdges = true,
            // READERS-TOGETHER (26 Dec): the live sample's bar passed (median recall 32.8% less, 47 of 50 questions faster, no
            // refused call), and every request is the one it is with the readers one after another.
            ReadersTogether = true,
            // ENTITIES-AFTER-PICKS (28 Dec): once the reader's reply was read the entities block leaves; a library replay of four
            // sealed stores reproduced the free count (+9 / -1 of 442 prompts, forbidden 63 to 52), no model request changed.
            FactSelectionDropsEntities = true,
            // PICK-CAP (30 Dec): the reader's picks past MaxFacts are kept up to 20; a library replay of two sealed stores matched the
            // free count (+2 of 246 question-reads, none lost, forbidden prompts 34 both ways), no model request before the answer changed.
            FactSelectionPickCap = 20,
        });
    }

    [Fact]
    public void WithMeasuredSelection_is_idempotent_and_leaves_the_defaults_alone()
    {
        var once = new RecallOptions().WithMeasuredSelection();

        once.WithMeasuredSelection().Should().Be(once);
        new RecallOptions().Should().Be(RecallOptions.Default, "a preset is a method, not a changed default");
        RecallOptions.Default.FactSelectionReader.Should().BeFalse();
        RecallOptions.Default.FactSelectionReferentLane.Should().Be(0);
        RecallOptions.Default.FactSelectionRelationAnchor.Should().BeFalse();
        RecallOptions.Default.FactSelectionRelationEdges.Should().BeFalse();
    }
}
