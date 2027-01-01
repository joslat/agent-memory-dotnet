using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// ClassAwareClose (B-FILE-3): the pipeline asks the premise store to hold a close whose premise is not <c>hard</c>, and the store
/// decides on the premise's kind: <c>hard</c> closes as before, anything else is held (premise <c>held</c>, the
/// <c>POSSIBLY_REPLACED_BY</c> mark, no close). Off, the pipeline and the store do exactly what ClosurePremises alone does.
/// </summary>
public sealed class ClassAwareCloseTests
{
    private static readonly MemoryScope Owned = MemoryScope.For("owner", includeShared: false);

    // ── the pipeline ──

    private readonly IFactRepository _facts = Substitute.For<IFactRepository>();
    private readonly IClosurePremiseStore _store = Substitute.For<IClosurePremiseStore>();

    private ClosingPipeline Pipeline(bool classAware, bool acrossOnly = false) => new(_facts, Substitute.For<IPreferenceRepository>(),
        Substitute.For<IRelationshipRepository>(), Substitute.For<IEntityRepository>(),
        new ExtractionOptions { ClosurePremises = true, ClassAwareClose = classAware, ClassAwareCloseAcrossIdentitiesOnly = acrossOnly }, _store);

    [Fact]
    public void The_switch_is_off_by_default()
    {
        new ExtractionOptions().ClassAwareClose.Should().BeFalse();
        new ClosurePremiseRequest("old", "new", "WriterNamed", DateTimeOffset.UnixEpoch).HoldReopenable.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_pipeline_asks_for_a_hold_only_with_the_switch_on(bool classAware)
    {
        _store.IsEnabled.Returns(true);
        _store.CloseAsync("owner", Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(new ClosurePremiseOutcome { Closed = true, Kind = "hard", SameIdentity = "unknown" });

        (await Pipeline(classAware).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed)))
            .Should().BeTrue();

        await _store.Received(1).CloseAsync("owner", Arg.Is<ClosurePremiseRequest>(r => r.HoldReopenable == classAware),
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    // CLOSE-ACROSS (1 Jan 2027): with ClassAwareCloseAcrossIdentitiesOnly, only a close between two identities is held.
    [Fact]
    public void The_across_identities_switch_is_off_by_default()
    {
        new ExtractionOptions().ClassAwareCloseAcrossIdentitiesOnly.Should().BeFalse();
        new ClosurePremiseRequest("old", "new", "WriterNamed", DateTimeOffset.UnixEpoch).HoldOnlyAcrossIdentities.Should().BeFalse();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task The_pipeline_asks_for_a_hold_across_identities_only_with_both_switches_on(bool classAware, bool acrossOnly, bool expected)
    {
        _store.IsEnabled.Returns(true);
        _store.CloseAsync("owner", Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(new ClosurePremiseOutcome { Closed = true, Kind = "hard", SameIdentity = "unknown" });

        await Pipeline(classAware, acrossOnly).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed));

        await _store.Received(1).CloseAsync("owner",
            Arg.Is<ClosurePremiseRequest>(r => r.HoldReopenable == classAware && r.HoldOnlyAcrossIdentities == expected),
            Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_held_close_reports_nothing_closed_runs_no_supersede_and_is_not_journalled()
    {
        _store.IsEnabled.Returns(true);
        _store.CloseAsync("owner", Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(new ClosurePremiseOutcome { Closed = false, Held = true, Kind = "held", SameIdentity = "same", ClosedClass = "presumed", ClosingClass = "proved" });
        var journal = new List<(string Winner, string Loser)>();
        PersistenceClosingJournal.Begin(journal);

        (await Pipeline(classAware: true).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed)))
            .Should().BeFalse("the old fact stays live");

        journal.Should().BeEmpty("a close that did not happen is not journalled");
        await _facts.DidNotReceiveWithAnyArgs().SupersedeAsync(default!, default!, default(MemoryScope), default);
    }

    [Fact]
    public async Task A_hard_close_with_the_switch_on_is_journalled_as_before()
    {
        _store.IsEnabled.Returns(true);
        _facts.SupersedeAsync("old", "new", Owned, Arg.Any<CancellationToken>()).Returns(true);
        _store.CloseAsync("owner", Arg.Any<ClosurePremiseRequest>(), Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(call => new ClosurePremiseOutcome { Closed = call.ArgAt<Func<CancellationToken, Task<bool>>>(2)(CancellationToken.None).Result, Kind = "hard", SameIdentity = "same" });
        var journal = new List<(string Winner, string Loser)>();
        PersistenceClosingJournal.Begin(journal);

        (await Pipeline(classAware: true).ApplyAsync(ClosingProposal.Fact("old", "new", FactClosureReason.Change, null, Owned, ClosingSource.WriterNamed)))
            .Should().BeTrue();

        journal.Should().Equal(("new", "old"));
        await _facts.Received(1).SupersedeAsync("old", "new", Owned, Arg.Any<CancellationToken>());
    }

    // ── the store's decision ──

    /// <summary>The proof repository with the two facts' links fixed; records what the store asked of it.</summary>
    private sealed class Proofs(CloseContext context, bool markWritten = true) : IIdentityProofRepository
    {
        public List<ClosurePremiseRecord> Saved { get; } = [];
        public List<PossibleReplacementRecord> Marks { get; } = [];
        public int Deleted { get; private set; }
        public bool IsEnabled => true;
        public Task<IReadOnlyList<string>> SaveMentionsAsync(string ownerId, IReadOnlyList<IdentityMentionRecord> mentions, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityMentionRecord>> ListMentionsAsync(string ownerId, string messageId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> SaveDecisionProofAsync(string ownerId, string decisionId, int revision, IdentityDecisionProof proof, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> SaveHypothesesAsync(string ownerId, string decisionId, int revision, IReadOnlyList<IdentityHypothesisRecord> hypotheses, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<IdentityHypothesisRecord>> ListHypothesesAsync(string ownerId, string decisionId, int revision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ClosurePremiseRecord>> ListClosurePremisesAsync(string ownerId, string closedFactId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> SaveClosurePremisesAsync(string ownerId, IReadOnlyList<ClosurePremiseRecord> premises, CancellationToken cancellationToken = default)
        {
            Saved.AddRange(premises);
            return Task.FromResult<IReadOnlyList<string>>([.. premises.Select(p => "premise-" + p.ClosedFactId)]);
        }
        public Task<CloseContext?> ReadCloseContextAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default) =>
            Task.FromResult<CloseContext?>(context);
        public Task<bool> DeleteClosurePremiseAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default)
        {
            Deleted++;
            return Task.FromResult(true);
        }
        public Task<bool> SavePossibleReplacementAsync(string ownerId, PossibleReplacementRecord mark, CancellationToken cancellationToken = default)
        {
            Marks.Add(mark);
            return Task.FromResult(markWritten);
        }
    }

    private static SubjectLink Link(string entity, string? cls, string decision = "d") => new(entity, decision, 1, cls);

    private static readonly CloseContext Presumed = new() { Closed = [Link("a", "presumed", "d1")], Closing = [Link("a", "proved", "d2")] };
    private static readonly CloseContext Proved = new() { Closed = [Link("a", "proved", "d1")], Closing = [Link("a", "proved", "d2")] };
    private static readonly CloseContext TwoPeople = new() { Closed = [Link("a", "proved", "d1")], Closing = [Link("b", "proved", "d2")] };
    private static readonly CloseContext Unlinked = new() { Closed = [Link("a", "presumed", "d1")], Closing = [] };

    /// <summary>Runs one close through the store, which runs outside a transaction here (the runner is not an atomic one).</summary>
    private static async Task<(ClosurePremiseOutcome Outcome, int Closes)> CloseAsync(Proofs proofs, bool hold, bool closes = true, bool acrossOnly = false)
    {
        var store = new Neo4jClosurePremiseStore(proofs, Substitute.For<INeo4jTransactionRunner>());
        var calls = 0;
        var outcome = await store.CloseAsync("owner",
            new ClosurePremiseRequest("old", "new", "WriterNamed", DateTimeOffset.UnixEpoch) { HoldReopenable = hold, HoldOnlyAcrossIdentities = acrossOnly },
            _ => { calls++; return Task.FromResult(closes); }, CancellationToken.None);
        return (outcome, calls);
    }

    public static TheoryData<string> HardContexts => ["proved", "unlinked"];

    [Theory]
    [MemberData(nameof(HardContexts))]
    public async Task A_hard_premise_closes_as_before_with_the_switch_on(string which)
    {
        var proofs = new Proofs(which == "proved" ? Proved : Unlinked);

        var (outcome, closes) = await CloseAsync(proofs, hold: true);

        closes.Should().Be(1, "the repository's close runs");
        outcome.Should().BeEquivalentTo(new { Closed = true, Held = false, Failed = false, Kind = "hard" }, o => o.ExcludingMissingMembers());
        proofs.Saved.Should().ContainSingle().Which.Kind.Should().Be("hard");
        proofs.Marks.Should().BeEmpty();
        proofs.Deleted.Should().Be(0);
    }

    [Theory]
    [InlineData("presumed", "same", "presumed", "proved")]
    [InlineData("two-people", "different", "proved", "proved")]
    public async Task A_premise_that_is_not_hard_is_held_the_fact_stays_live_and_the_mark_is_written(string which, string same, string closedClass, string closingClass)
    {
        var proofs = new Proofs(which == "presumed" ? Presumed : TwoPeople);

        var (outcome, closes) = await CloseAsync(proofs, hold: true);

        closes.Should().Be(0, "a held close is not applied");
        outcome.Should().BeEquivalentTo(new { Closed = false, Held = true, Failed = false, Kind = "held", SameIdentity = same, ClosedClass = closedClass, ClosingClass = closingClass },
            o => o.ExcludingMissingMembers());
        var premise = proofs.Saved.Should().ContainSingle().Subject;
        premise.Kind.Should().Be("held"); premise.State.Should().Be("standing"); premise.SameIdentity.Should().Be(same);
        premise.ClosedDecisionId.Should().Be("d1"); premise.ClosingDecisionId.Should().Be("d2");
        proofs.Marks.Should().ContainSingle().Which.Should().BeEquivalentTo(new PossibleReplacementRecord
        {
            ClosedFactId = "old", ClosingFactId = "new", Source = "WriterNamed", ClosedClass = closedClass, ClosingClass = closingClass,
            SameIdentity = same, CreatedAtUtc = DateTimeOffset.UnixEpoch,
        });
        proofs.Deleted.Should().Be(0);
    }

    [Theory]
    [InlineData("presumed")]
    [InlineData("proved")]
    [InlineData("unlinked")]
    public async Task Across_identities_only_a_close_within_one_identity_or_without_links_is_applied(string which)
    {
        var proofs = new Proofs(which switch { "presumed" => Presumed, "proved" => Proved, _ => Unlinked });

        var (outcome, closes) = await CloseAsync(proofs, hold: true, acrossOnly: true);

        closes.Should().Be(1, "one identity (or no person link) on both sides: the close is applied, whatever the proof classes");
        outcome.Should().BeEquivalentTo(new { Closed = true, Held = false, Failed = false }, o => o.ExcludingMissingMembers());
        proofs.Saved.Should().ContainSingle().Which.Kind.Should().Be(which == "presumed" ? "reopenable" : "hard", "the premise keeps its own kind");
        proofs.Marks.Should().BeEmpty();
    }

    [Fact]
    public async Task Across_identities_only_a_close_between_two_identities_is_held_with_its_mark()
    {
        var proofs = new Proofs(TwoPeople);

        var (outcome, closes) = await CloseAsync(proofs, hold: true, acrossOnly: true);

        closes.Should().Be(0, "two people: one's new value does not close the other's fact");
        outcome.Should().BeEquivalentTo(new { Closed = false, Held = true, Failed = false, Kind = "held", SameIdentity = "different" }, o => o.ExcludingMissingMembers());
        proofs.Saved.Should().ContainSingle().Which.Kind.Should().Be("held");
        proofs.Marks.Should().ContainSingle().Which.SameIdentity.Should().Be("different");
    }

    [Fact]
    public async Task Off_a_reopenable_premise_closes_exactly_as_ClosurePremises_alone_and_no_mark_is_written()
    {
        var proofs = new Proofs(Presumed);

        var (outcome, closes) = await CloseAsync(proofs, hold: false);

        closes.Should().Be(1);
        outcome.Should().BeEquivalentTo(new { Closed = true, Held = false, Failed = false, Kind = "reopenable" }, o => o.ExcludingMissingMembers());
        proofs.Saved.Should().ContainSingle().Which.Kind.Should().Be("reopenable");
        proofs.Marks.Should().BeEmpty("with the switch off the store writes no mark");
    }

    [Fact]
    public async Task A_mark_that_cannot_be_written_removes_the_held_premise_and_closes_nothing()
    {
        var proofs = new Proofs(Presumed, markWritten: false);

        var (outcome, closes) = await CloseAsync(proofs, hold: true);

        closes.Should().Be(0);
        outcome.Should().BeEquivalentTo(new { Closed = false, Held = false, Failed = true }, o => o.ExcludingMissingMembers());
        proofs.Deleted.Should().Be(1, "no held premise stays behind without its mark");
    }

    // ── options validation ──

    private static MemoryOptions Validate(bool premises, bool classAware, bool acrossOnly = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(o => { o.Extraction.ClosurePremises = premises; o.Extraction.ClassAwareClose = classAware; o.Extraction.ClassAwareCloseAcrossIdentitiesOnly = acrossOnly; });
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<MemoryOptions>>().Value;
    }

    [Fact]
    public void ClassAwareClose_without_ClosurePremises_fails_options_validation()
    {
        var act = () => Validate(premises: false, classAware: true);

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("ClassAwareClose").And.Contain("ClosurePremises");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void ClassAwareClose_with_ClosurePremises_or_off_passes_options_validation(bool premises, bool classAware) =>
        Validate(premises, classAware).Extraction.ClassAwareClose.Should().Be(classAware);

    [Fact]
    public void Across_identities_only_without_ClassAwareClose_fails_options_validation()
    {
        var act = () => Validate(premises: true, classAware: false, acrossOnly: true);

        act.Should().Throw<OptionsValidationException>().Which.Message.Should().Contain("ClassAwareCloseAcrossIdentitiesOnly").And.Contain("ClassAwareClose");
    }

    [Fact]
    public void Across_identities_only_with_ClassAwareClose_passes_options_validation() =>
        Validate(premises: true, classAware: true, acrossOnly: true).Extraction.ClassAwareCloseAcrossIdentitiesOnly.Should().BeTrue();
}
