using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// AREAS-P1-FILE (<see cref="Abstractions.Options.IdentityResolutionOptions.FileFactsByNameWord"/>): a fact is filed under the
/// decision of its own turn whose name it says, by a word no other identity of the turn holds; apart from the bindings, for
/// the store only. Off by default, and then nothing is written.
/// </summary>
public sealed class NameFilingsTests
{
    private static IdentityDecisionWrite Plan(string id, string name, string entity, string message = "m1", string? confirmed = null) => new()
    {
        Decision = new()
        {
            DecisionId = id, ObservationKey = name,
            Observation = new() { EntityId = entity, Name = name, Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Context = new() { SourceMessageIds = [message] },
            Policy = new(), Status = confirmed is null ? IdentityDecisionKind.Pending : IdentityDecisionKind.Confirmed, ConfirmedEntityId = confirmed,
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        },
    };

    private static Fact Fact(string id, string subject, string predicate, string obj, string message = "m1") => new()
    {
        FactId = id, Subject = subject, Predicate = predicate, Object = obj, Confidence = 1, SourceMessageIds = [message],
        CreatedAtUtc = DateTimeOffset.UnixEpoch,
    };

    private static IEnumerable<(string Fact, string Decision)> Pairs(IReadOnlyList<IdentityNameFiling> filings) =>
        filings.Select(f => (f.FactId, f.DecisionId));

    [Fact]
    public void A_fact_is_filed_under_the_turns_decision_whose_name_it_says()
    {
        var filings = NameFilings.Of(
            [Plan("d1", "Ana Ruiz", "ana"), Plan("d2", "Tomás", "tomas")],
            [Fact("f1", "user", "had paella with", "Ana"), Fact("f2", "Tomas", "brought", "the wine"), Fact("f3", "user", "likes", "paella")]);

        Pairs(filings).Should().Equal(("f1", "d1"), ("f2", "d2"));
    }

    [Fact]
    public void A_word_two_identities_of_the_turn_hold_files_nothing_and_a_word_only_one_holds_still_files()
    {
        var filings = NameFilings.Of(
            [Plan("d1", "Ana Ruiz", "ruiz"), Plan("d2", "Ana Ortega", "ortega")],
            [Fact("f1", "Ana", "brought", "cake"), Fact("f2", "Ruiz", "brought", "bread")]);

        Pairs(filings).Should().Equal(("f2", "d1"));
    }

    [Fact]
    public void Two_decisions_of_one_identity_hold_a_word_once_and_the_fact_is_filed_under_the_first_by_id()
    {
        var filings = NameFilings.Of(
            [Plan("d9", "Ana", "new-ana", confirmed: "ana"), Plan("d3", "Ana Ruiz", "other", confirmed: "ana")],
            [Fact("f1", "Ana", "brought", "cake")]);

        Pairs(filings).Should().Equal(("f1", "d3"));
    }

    [Fact]
    public void A_decision_of_another_message_files_nothing()
    {
        NameFilings.Of([Plan("d1", "Ana Ruiz", "ana", message: "m2")], [Fact("f1", "Ana", "brought", "cake")]).Should().BeEmpty();
    }

    [Fact]
    public void A_possessives_owner_is_not_the_decisions_name_and_short_words_never_file()
    {
        var filings = NameFilings.Of(
            [Plan("d1", "Clara's cat Luna", "luna"), Plan("d2", "Bo", "bo")],
            [Fact("f1", "Clara", "feeds", "the fish"), Fact("f2", "Luna", "sleeps on", "the sofa"), Fact("f3", "Bo", "called", "user")]);

        Pairs(filings).Should().Equal(("f2", "d1"));
    }

    [Fact]
    public void Words_are_read_as_the_identity_scorer_reads_them()
    {
        NameFilings.Words("Inés's café in the Old Town").Should().BeEquivalentTo(["ines", "cafe", "old", "town"]);
        NameFilings.MentionWords("Clara's cat Luna").Should().BeEquivalentTo(["cat", "luna"]);
        NameFilings.MentionWords("the mosque in Córdoba").Should().BeEquivalentTo(["mosque"]);
        NameFilings.MentionWords("Café Tortoni in Buenos Aires").Should().BeEquivalentTo(["cafe", "tortoni", "buenos", "aires"]);
    }

    // ---- The ingestion step: off writes nothing; on writes the turn's filings after the bindings ----

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
    }

    private static (IdentityIngestion Ingestion, IIdentityDecisionRepository Store) Ingestion(bool on)
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true);
        store.SupportsAtomicIngestion.Returns(true);
        var ids = Substitute.For<IIdGenerator>();
        ids.GenerateId().Returns(_ => Guid.NewGuid().ToString("N"));
        var candidates = Substitute.For<IIdentityCandidateProvider>();
        candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        var ingestion = new IdentityIngestion(
            IdentityConfiguration.Capture(new() { Enabled = true, MaxAdjudicationsPerIngestion = 0, FileFactsByNameWord = on }),
            new FixedClock(), candidates, store, Substitute.For<IEmbeddingOrchestrator>(), ids);
        return (ingestion, store);
    }

    private static FactPersistenceResult Persisted(params Fact[] facts) => new()
    {
        BySourceKey = new Dictionary<string, Fact>(), CreatedIds = new HashSet<string>(), Count = facts.Length,
        Replacements = FactReplacementResult.Empty, WrittenFacts = facts,
    };

    [Fact]
    public async Task Off_by_default_nothing_is_filed()
    {
        var (ingestion, store) = Ingestion(on: false);

        await ingestion.BindFactsAsync([Plan("d1", "Ana Ruiz", "ana")], Persisted(Fact("f1", "Ana", "brought", "cake")), "owner", null);

        await store.DidNotReceiveWithAnyArgs().SaveNameFilingsAsync(default!, default, default);
    }

    [Fact]
    public async Task On_the_turns_filings_are_written_and_the_bindings_are_as_before()
    {
        var (ingestion, store) = Ingestion(on: true);
        IReadOnlyList<IdentityNameFiling>? saved = null;
        store.SaveNameFilingsAsync(Arg.Do<IReadOnlyList<IdentityNameFiling>>(list => saved = list), "owner", Arg.Any<CancellationToken>()).Returns(1);
        var writes = new List<IdentityDecisionWrite>();
        store.SaveAsync(Arg.Do<IdentityDecisionWrite>(writes.Add), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => call.Arg<IdentityDecisionWrite>().Decision);

        await ingestion.BindFactsAsync([Plan("d1", "Ana Ruiz", "ana")],
            Persisted(Fact("f1", "Ana Ruiz", "brought", "cake"), Fact("f2", "user", "met", "Ana at the market")), "owner", null);

        writes.Should().ContainSingle().Which.Bindings.Select(b => (b.FactId, b.Role)).Should().Equal(("f1", IdentityFactRole.Subject));
        Pairs(saved!).Should().Equal(("f1", "d1"), ("f2", "d1"));
    }

    [Theory]
    [InlineData(true, "f1", false, true)]
    [InlineData(false, "f1", false, false)]
    [InlineData(true, "f2", false, false)]
    [InlineData(true, "f1", true, false)]
    [InlineData(true, null, false, false)]
    public async Task Only_the_saved_subject_on_the_proposed_correction_can_defer_judging(
        bool pending, string? correctionId, bool asObject, bool defer)
    {
        var (ingestion, store) = Ingestion(on: false);
        var plan = Plan("d1", "Ana Ruiz", "ana", confirmed: pending ? "target" : null);
        var bound = Plan("d1", "Ana Ruiz", "ana", confirmed: pending ? null : "target").Decision;
        store.SaveAsync(Arg.Any<IdentityDecisionWrite>(), "owner", Arg.Any<CancellationToken>()).Returns(bound);
        var fact = asObject ? Fact("f1", "user", "met", "Ana Ruiz") : Fact("f1", "Ana Ruiz", "repairs", "radios");

        var result = await ingestion.BindFactsAsync([plan], Persisted(fact), "owner", correctionId);

        (result is { Status: IdentityDecisionKind.Pending, ConfirmedEntityId: null }).Should().Be(defer);
        result.Should().BeSameAs(correctionId == "f1" && !asObject ? bound : null);
        await store.Received(1).SaveAsync(Arg.Any<IdentityDecisionWrite>(), "owner", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Deferral_requires_one_owned_writer_correction_with_the_same_root_and_no_other_closings()
    {
        var item = new ExtractedFact
        {
            Subject = "Ana Ruiz", Predicate = "repairs", Object = "radios", SourceRole = "user",
            ReplacementIsCorrection = true, ReplacesId = "old"
        };
        var input = new ExtractionStageResult
        {
            WrittenByWriter = true, Path = ExtractionPath.Writer, SourceMessageIds = ["m1"],
            RawFacts = [item], FilteredFacts = [item]
        };
        var prepared = new PreparedEmbeddings(new Dictionary<string, Entity>(), [new(item, [])], [], []);
        var written = Fact("new", item.Subject, item.Predicate, item.Object) with { OwnerId = "owner" };
        var facts = Persisted(written);
        string? Check(ExtractionStageResult data, PreparedEmbeddings batch, FactPersistenceResult result) =>
            IdentityIngestion.CorrectionForReview(data, batch, result, "owner");
        string? Other(ExtractedFact other) => Check(input with { RawFacts = [other], FilteredFacts = [other] },
            prepared with { Facts = [new(other, [])] }, facts);

        Check(input, prepared, facts).Should().Be("new");
        Check(input with { RawFacts = [item, item] }, prepared, facts).Should().BeNull();
        Check(input with { ConfirmedFactIds = ["other"] }, prepared, facts).Should().BeNull();
        Check(input with { IdentityIncludeSharedSources = true }, prepared, facts).Should().BeNull();
        Check(input, prepared, Persisted(written with { OwnerId = "other" })).Should().BeNull();
        Check(input, prepared, Persisted(written with { Object = "cameras" })).Should().BeNull();
        Check(input, prepared, Persisted(written with { SourceMessageIds = ["m1", "m2"] })).Should().BeNull();
        Other(item with { SourceRole = "assistant" }).Should().BeNull();
        Other(item with { AlsoReplacesIds = ["second"] }).Should().BeNull();
        Other(item with { ReplacesId = " " }).Should().BeNull();
        Other(item with { ReplacementIsCorrection = false }).Should().BeNull();
    }

    [Fact]
    public void An_early_refusal_needs_the_exact_independently_identified_statement()
    {
        const string text = "Ana Ruiz repairs lamps.";
        var fact = Fact("new", "Ana Ruiz", "repairs", "lamps") with { OwnerId = "owner" };
        var decision = Plan("d", "Ana Ruiz", "ana", confirmed: "target").Decision;
        var fragment = new IdentitySourceFragment { SourceId = "m1", OriginIds = ["m1"], Text = text };
        var context = decision.Context with
        {
            Sources = [fragment],
            VerifiedKeys = [new() { Namespace = "staff", Authority = "directory", SourceId = "employee:1",
                Values = new Dictionary<string, string> { ["employee"] = "1" } }]
        };
        decision = decision with
        {
            Observation = decision.Observation with { OwnerId = "owner", SourceMessageIds = ["m1"] },
            Context = context
        };
        bool Skip(EntityIdentityResolutionContext source) =>
            WriterRevision.UnmarkedCorrection(decision with { Context = source }, fact, text);
        Skip(context).Should().BeTrue();
        Skip(context with { VerifiedKeys = [] }).Should().BeFalse();
        Skip(context with { Sources = [] }).Should().BeFalse();
        Skip(context with { Sources = [fragment, fragment] }).Should().BeFalse();
        Skip(context with { Sources = [fragment with { Text = "Correction: " + text }] }).Should().BeFalse();
        Skip(context with { Sources = [fragment with { OriginIds = ["other"] }] }).Should().BeFalse();
        Skip(context with { SourceMessageIds = ["other"] }).Should().BeFalse();
        WriterRevision.UnmarkedCorrection(decision, fact with { OwnerId = "elsewhere" }, text).Should().BeFalse();
        WriterRevision.UnmarkedCorrection(decision, fact with { Subject = "Ana Lee" }, text).Should().BeFalse();
        WriterRevision.UnmarkedCorrection(decision, fact, "Correction: " + text).Should().BeFalse();
    }

    [Fact]
    public void Ordinary_outcomes_omit_the_optional_correction_signal()
    {
        new Abstractions.Options.ExtractionOptions().DeferCorrectionsForPendingSubjects.Should().BeFalse();
        var outcome = new IngestionItemOutcome
        {
            Kind = MemoryItemKind.Fact, Stage = IngestionStage.Persistence, Status = IngestionItemStatus.Succeeded
        };
        System.Text.Json.JsonSerializer.Serialize(outcome).Should().NotContain(nameof(outcome.CorrectionNeedsIdentityReview));
        System.Text.Json.JsonSerializer.Serialize(outcome with { CorrectionNeedsIdentityReview = true })
            .Should().Contain("\"CorrectionNeedsIdentityReview\":true");
    }
}
