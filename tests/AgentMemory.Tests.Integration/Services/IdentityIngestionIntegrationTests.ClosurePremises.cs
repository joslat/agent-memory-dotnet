using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using NSubstitute;
using Xunit;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// B-FILE-2 (design 53, sections 3.3 c and 4.4 F3): with <see cref="ExtractionOptions.ClosurePremises"/> every close of a fact stores its
/// premise, in the unit that applies the close, and changes nothing else. Scripted writer output and a scripted identity gate: no model
/// call. The switch is set the way a host sets it (<see cref="MemoryOptions.Extraction"/>); a test below shows that a separate
/// <c>Configure&lt;ExtractionOptions&gt;</c> reaches nothing. Closes that ingestion reaches are tested through ingestion; the rest are
/// applied through the closing pipeline of the same host, which is where every source ends.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class PremiseSink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
        public IEnumerable<IdentityTraceRecord> Of(string component) => Records.Where(r => r.Component == component);
    }

    /// <summary>The premise store as a host finds it, with every premise write refused (<c>throws</c> false: nothing written) or failing.</summary>
    private sealed class RefusedPremiseWrites(IIdentityProofRepository inner, bool throws) : IIdentityProofRepository
    {
        public bool IsEnabled => inner.IsEnabled;
        public Task<IReadOnlyList<string>> SaveMentionsAsync(string ownerId, IReadOnlyList<IdentityMentionRecord> mentions, CancellationToken cancellationToken = default) =>
            inner.SaveMentionsAsync(ownerId, mentions, cancellationToken);
        public Task<IReadOnlyList<IdentityMentionRecord>> ListMentionsAsync(string ownerId, string messageId, CancellationToken cancellationToken = default) =>
            inner.ListMentionsAsync(ownerId, messageId, cancellationToken);
        public Task<bool> SaveDecisionProofAsync(string ownerId, string decisionId, int revision, IdentityDecisionProof proof, CancellationToken cancellationToken = default) =>
            inner.SaveDecisionProofAsync(ownerId, decisionId, revision, proof, cancellationToken);
        public Task<IReadOnlyList<string>> SaveHypothesesAsync(string ownerId, string decisionId, int revision, IReadOnlyList<IdentityHypothesisRecord> hypotheses, CancellationToken cancellationToken = default) =>
            inner.SaveHypothesesAsync(ownerId, decisionId, revision, hypotheses, cancellationToken);
        public Task<IReadOnlyList<IdentityHypothesisRecord>> ListHypothesesAsync(string ownerId, string decisionId, int revision, CancellationToken cancellationToken = default) =>
            inner.ListHypothesesAsync(ownerId, decisionId, revision, cancellationToken);
        public Task<IReadOnlyList<string>> SaveClosurePremisesAsync(string ownerId, IReadOnlyList<ClosurePremiseRecord> premises, CancellationToken cancellationToken = default) =>
            throws ? throw new InvalidOperationException("the premise could not be written") : Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ClosurePremiseRecord>> ListClosurePremisesAsync(string ownerId, string closedFactId, CancellationToken cancellationToken = default) =>
            inner.ListClosurePremisesAsync(ownerId, closedFactId, cancellationToken);
        public Task<CloseContext?> ReadCloseContextAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default) =>
            inner.ReadCloseContextAsync(ownerId, closedFactId, closingFactId, cancellationToken);
        public Task<bool> DeleteClosurePremiseAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default) =>
            inner.DeleteClosurePremiseAsync(ownerId, closedFactId, closingFactId, cancellationToken);
        public Task<bool> SavePossibleReplacementAsync(string ownerId, PossibleReplacementRecord mark, CancellationToken cancellationToken = default) =>
            inner.SavePossibleReplacementAsync(ownerId, mark, cancellationToken);
    }

    /// <summary>
    /// A host whose switch is set the way a host sets it. <paramref name="identity"/> runs evidence-based identity, with proof classes
    /// and exact-name joins on when <paramref name="proof"/> is.
    /// </summary>
    private ServiceProvider PremiseHost(bool premises = true, bool identity = false, bool proof = false, IIdentityTraceSink? sink = null,
        bool keyedTime = true, Action<IServiceCollection>? more = null) =>
        Host(enabled: identity, conversationalPolicies: identity, configure: services =>
        {
            services.AddIdentityContractCheck();
            services.Configure<MemoryOptions>(options =>
            {
                options.Extraction.SupersedeReplacedFacts = true;
                options.Extraction.BitemporalChanges = true;
                options.Extraction.ClosurePremises = premises;
                options.ConfidenceReinforcementAlpha = 0.1;
            });
            if (identity)
                services.Configure<IdentityResolutionOptions>(options =>
                {
                    options.Proof.Enabled = proof;
                    options.Policies["PERSON"] = options.Policies["PERSON"] with { JoinSoleExactNameCandidate = true };
                });
            if (sink is not null) services.AddIdentityTrace(sink);
            if (keyedTime) services.AddSingleton<TimeProvider>(new FixedTime(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)));
            more?.Invoke(services);
        });

    private static UnifiedExtractionResult Lives(string city, string? replaces = null, DateTimeOffset? until = null) => new()
    {
        Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1 }],
        Facts = [new() { Subject = "Tomás", Predicate = "lives in", Object = city, Confidence = 0.95, Replaces = replaces,
            ValidUntil = until, ValidUntilPrecision = until is null ? DatePrecision.Unspecified : DatePrecision.Month }]
    };

    private async Task<Fact> TheFact(IServiceProvider services, string subject, string @object) =>
        (await services.GetRequiredService<IFactRepository>().GetBySubjectAsync(subject, Scope)).Single(f => f.Object == @object);

    private async Task<IReadOnlyList<ClosurePremiseRecord>> PremisesOf(IServiceProvider services, string closedFactId) =>
        await services.GetRequiredService<IIdentityProofRepository>().ListClosurePremisesAsync("pablito", closedFactId);

    private Task<long> Premises() => Count("(:ClosurePremise)");

    private async Task<Dictionary<string, string>> NodeOf(string label, string id) => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var row = await (await runner.RunAsync($"MATCH (n:{label} {{id:$id}}) RETURN properties(n) AS p", new { id })).SingleAsync();
        return ValueExtensions.As<Dictionary<string, object>>(row["p"]).OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value switch
            {
                IEnumerable<object> list => string.Join("|", list), var other => other?.ToString() ?? "null"
            }, StringComparer.Ordinal);
    });

    private static DateTimeOffset? AsTime(string? stored) => stored is null or "null" ? null
        : DateTimeOffset.Parse(stored, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);

    private async Task<bool> Close(IServiceProvider services, string closedId, string closingId, ClosingSource source,
        FactClosureReason reason = FactClosureReason.Change)
    {
        var closings = new ClosingPipeline(services.GetRequiredService<IFactRepository>(), services.GetRequiredService<IPreferenceRepository>(),
            services.GetRequiredService<IRelationshipRepository>(), services.GetRequiredService<IEntityRepository>(),
            services.GetRequiredService<IOptions<ExtractionOptions>>().Value, services.GetService<IClosurePremiseStore>(),
            services.GetRequiredService<IdentityIngestion>(), services.GetRequiredService<TimeProvider>());
        return await closings.ApplyAsync(ClosingProposal.Fact(closedId, closingId, reason, null, Scope, source));
    }

    // ── the switch reaches the code that reads it ──

    [Fact]
    public void ClosurePremises_set_the_way_a_host_sets_it_reaches_the_persistence_stage_s_options()
    {
        using var host = PremiseHost();
        host.GetRequiredService<IOptions<ExtractionOptions>>().Value.ClosurePremises.Should().BeTrue();
        using var off = PremiseHost(premises: false);
        off.GetRequiredService<IOptions<ExtractionOptions>>().Value.ClosurePremises.Should().BeFalse();
    }

    /// <summary>The trap of RVW-TEST-IDENTITY-HOST-OPTIONS: this fails to write a premise, so every premise test below fails if the option were not read.</summary>
    [Fact]
    public async Task ClosurePremises_set_on_a_separate_ExtractionOptions_registration_writes_no_premise()
    {
        using var host = PremiseHost(premises: false, more: services => services.Configure<ExtractionOptions>(options => options.ClosurePremises = true));
        using var scope = host.CreateScope();
        await Ingest(scope.ServiceProvider, Lives("Madrid"));
        await Ingest(scope.ServiceProvider, Lives("Valencia"), messageId: "source");

        (await TheFact(scope.ServiceProvider, "Tomás", "Madrid")).InvalidatedAtUtc.Should().NotBeNull("the close itself is applied as before");
        (await Premises()).Should().Be(0, "a Configure<ExtractionOptions> nothing reads does not switch the premise on");
    }

    // ── one premise for each close, from each source that ingestion reaches ──

    [Theory]
    [InlineData("DeterministicReplacement")]
    [InlineData("ExtractorCorrection")]
    public async Task A_replaced_fact_stores_a_premise_with_both_facts_the_source_and_what_the_close_overwrote(string source)
    {
        using var host = PremiseHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var until = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        await Ingest(services, Lives("Madrid", until: until));
        await Ingest(services, Lives("Valencia", replaces: source == "ExtractorCorrection" ? "Madrid" : null));
        var closing = await TheFact(services, "Tomás", "Valencia");
        var closed = await TheFact(services, "Tomás", "Madrid");
        closed.InvalidatedAtUtc.Should().NotBeNull();

        var premise = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        premise.ClosedFactId.Should().Be(closed.FactId); premise.ClosingFactId.Should().Be(closing.FactId);
        premise.Source.Should().Be(source); premise.State.Should().Be("standing");
        premise.SameIdentity.Should().Be("unknown", "identity is off: neither fact has a person subject link");
        premise.Kind.Should().Be("hard");
        (await Premises()).Should().Be(1);
        (await Count($"(:Fact {{id:'{closed.FactId}'}})-[:CLOSED_ON]->(:ClosurePremise)-[:CLOSED_BY]->(:Fact {{id:'{closing.FactId}'}})")).Should().Be(1);
    }

    // ── all eight sources, at the applier every source ends in ──

    [Theory]
    [InlineData("DeterministicReplacement")]
    [InlineData("ExtractorCorrection")]
    [InlineData("WithinExtractionReplacement")]
    [InlineData("SimilarityJudge")]
    [InlineData("WriterNamed")]
    [InlineData("WithdrawnEventDate")]
    [InlineData("CorrectedName")]
    public async Task Every_source_that_closes_a_fact_stores_a_premise_equal_to_the_fact_before_the_close(string sourceName)
    {
        var source = Enum.Parse<ClosingSource>(sourceName);
        using var host = PremiseHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var until = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1 }],
            Facts =
            [
                new() { Subject = "Tomás", Predicate = "likes", Object = "tea", Confidence = 0.95, ValidUntil = until, ValidUntilPrecision = DatePrecision.Month },
                new() { Subject = "Tomás", Predicate = "likes", Object = "coffee", Confidence = 0.95 },
            ]
        });
        var closed = await TheFact(services, "Tomás", "tea"); var closing = await TheFact(services, "Tomás", "coffee");
        var before = await NodeOf("Fact", closed.FactId);

        (await Close(services, closed.FactId, closing.FactId, source)).Should().BeTrue();

        var premise = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        premise.Source.Should().Be(source.ToString());
        premise.ClosedFactId.Should().Be(closed.FactId); premise.ClosingFactId.Should().Be(closing.FactId);
        premise.PriorValidUntil.Should().Be(until).And.Be(AsTime(before["valid_until"]));
        premise.PriorValidUntilPrecision.Should().Be(before["valid_until_precision"]);
        premise.PriorValidUntilRecordedAt.Should().Be(AsTime(before.GetValueOrDefault("valid_until_recorded_at")));
        premise.PriorInvalidatedReason.Should().Be(before.GetValueOrDefault("invalidated_reason") is "null" or null ? null : before["invalidated_reason"]);
        premise.PriorPeriodKey.Should().Be(before["period_key"]);
        premise.PriorInvalidatedAt.Should().BeNull("the fact was live");
        premise.PriorConfidence.Should().Be(double.Parse(before["confidence"], System.Globalization.CultureInfo.InvariantCulture));
        var after = await NodeOf("Fact", closed.FactId);
        after["confidence"].Should().NotBe(before["confidence"], "the close lowers confidence, so restoring needs the prior value");
        after["invalidated_at"].Should().NotBe("null");
    }

    [Fact]
    public async Task A_mirrored_edge_ending_ends_a_relationship_and_stores_no_premise_because_it_closes_no_fact()
    {
        using var host = PremiseHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var entities = services.GetRequiredService<IEntityRepository>();
        var a = await entities.UpsertAsync(new() { EntityId = "edge-a", Name = "Tomás", Type = "PERSON", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var b = await entities.UpsertAsync(new() { EntityId = "edge-b", Name = "Madrid", Type = "LOCATION", OwnerId = "pablito", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var edge = await services.GetRequiredService<IRelationshipRepository>().UpsertAsync(new()
        { RelationshipId = "edge-1", SourceEntityId = a.EntityId, TargetEntityId = b.EntityId, RelationshipType = "LIVES_IN", Confidence = 1, OwnerId = "pablito", CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var closings = new ClosingPipeline(services.GetRequiredService<IFactRepository>(), services.GetRequiredService<IPreferenceRepository>(),
            services.GetRequiredService<IRelationshipRepository>(), entities, services.GetRequiredService<IOptions<ExtractionOptions>>().Value,
            services.GetService<IClosurePremiseStore>(), services.GetRequiredService<IdentityIngestion>(), services.GetRequiredService<TimeProvider>());

        (await closings.ApplyAsync(ClosingProposal.Relationship(edge.RelationshipId, DateTimeOffset.UtcNow, Scope, ClosingSource.MirroredEdge))).Should().BeTrue();
        (await Premises()).Should().Be(0, "a premise links two facts; this source ends an edge, whose mirrored fact has its own premise");
    }

    // ── the kind, the identities and the classes ──

    private const string FullOne = "Tomás Ruiz lives in Lyon.";
    private const string FullTwo = "Tomás Ruiz scored his first goal on Saturday.";
    private const string FullThree = "Tomás Ruiz plays chess on Sunday.";

    private async Task<(Fact First, Fact Second, Fact Third)> ThreeMentionsOfOnePerson(IServiceProvider services)
    {
        await StoreContractTurns(("cp-1", FullOne), ("cp-2", FullTwo), ("cp-3", FullThree));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "cp-1", content: FullOne);
        await Ingest(services, Said("Tomás Ruiz", "scored", "his first goal"), messageId: "cp-2", content: FullTwo);
        await Ingest(services, Said("Tomás Ruiz", "plays", "chess"), messageId: "cp-3", content: FullThree);
        return (await TheFact(services, "Tomás Ruiz", "Lyon"), await TheFact(services, "Tomás Ruiz", "his first goal"), await TheFact(services, "Tomás Ruiz", "chess"));
    }

    [Fact]
    public async Task One_identity_with_both_classes_proved_is_a_hard_premise()
    {
        var sink = new PremiseSink();
        using var host = PremiseHost(identity: true, proof: true, sink: sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (_, second, third) = await ThreeMentionsOfOnePerson(services);

        (await Close(services, second.FactId, third.FactId, ClosingSource.WriterNamed)).Should().BeTrue();

        var premise = (await PremisesOf(services, second.FactId)).Should().ContainSingle().Subject;
        premise.SameIdentity.Should().Be("same"); premise.ClosedClass.Should().Be("proved"); premise.ClosingClass.Should().Be("proved");
        premise.Kind.Should().Be("hard");
        premise.ClosedDecisionId.Should().NotBeNullOrEmpty(); premise.ClosingDecisionId.Should().NotBeNullOrEmpty();
        premise.ClosedDecisionRevision.Should().Be(1); premise.ClosingDecisionRevision.Should().Be(1);
        (await Count($"(:ClosurePremise {{id:'{premise.Id}'}})-[e:RELIED_ON]->(:IdentityDecision)")).Should().Be(2);
        (await Count($"(:ClosurePremise {{id:'{premise.Id}'}})-[e:RELIED_ON {{side:'closed', identity_revision:1}}]->(:IdentityDecision {{id:'{premise.ClosedDecisionId}'}})")).Should().Be(1);
        (await Count($"(:ClosurePremise {{id:'{premise.Id}'}})-[e:RELIED_ON {{side:'closing', identity_revision:1}}]->(:IdentityDecision {{id:'{premise.ClosingDecisionId}'}})")).Should().Be(1);
        var record = sink.Of("ClosingPremiseGuard").Should().ContainSingle().Subject;
        record.Decision.Should().Be("hard");
        record.ReasonCodes.Should().BeEquivalentTo(["same_identity", "closed_class:proved", "closing_class:proved", "source:WriterNamed"]);
        record.InputIds.Should().Equal(second.FactId, third.FactId);
    }

    [Fact]
    public async Task One_identity_with_a_presumed_class_is_reopenable_and_the_closed_fact_is_as_a_close_without_the_switch_leaves_it()
    {
        async Task<(Dictionary<string, string> Closed, IReadOnlyList<ClosurePremiseRecord> Premises, Fact First)> Run(bool premises)
        {
            await InitializeAsync();
            using var host = PremiseHost(premises: premises, identity: true, proof: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
            var (first, second, _) = await ThreeMentionsOfOnePerson(services);
            (await Close(services, first.FactId, second.FactId, ClosingSource.WriterNamed)).Should().BeTrue();
            var stored = await PremisesOf(services, first.FactId);
            var node = await NodeOf("Fact", first.FactId); node.Remove("id");
            node["period_key"] = node["period_key"] == first.FactId ? "<the fact's own id>" : node["period_key"];
            return (node, stored, first);
        }
        var on = await Run(premises: true);
        var premise = on.Premises.Should().ContainSingle().Subject;
        premise.SameIdentity.Should().Be("same"); premise.Kind.Should().Be("reopenable");
        premise.ClosedClass.Should().Be("presumed", "the first mention of a person nobody holds is minted on a presumption");
        premise.ClosingClass.Should().Be("proved");

        var off = await Run(premises: false);
        off.Premises.Should().BeEmpty();
        // Fact ids come from the same generator and the same fixed clock, so the whole node is comparable.
        on.Closed.Should().Equal(off.Closed, "the close is exactly what it is without the switch");
    }

    [Fact]
    public async Task Different_identities_still_close_and_the_premise_says_different()
    {
        using var host = PremiseHost(identity: true, proof: true); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cp-1", "Tomás Ruiz lives in Lyon."), ("cp-2", "Irene Vega lives in Lyon now."));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "cp-1", content: "Tomás Ruiz lives in Lyon.");
        await Ingest(services, Said("Irene Vega", "lives in", "Lyon now"), messageId: "cp-2", content: "Irene Vega lives in Lyon now.");
        var closed = await TheFact(services, "Tomás Ruiz", "Lyon"); var closing = await TheFact(services, "Irene Vega", "Lyon now");

        (await Close(services, closed.FactId, closing.FactId, ClosingSource.SimilarityJudge)).Should().BeTrue("record only: the close is applied as today");

        (await services.GetRequiredService<IFactRepository>().GetByIdAsync(closed.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
        var premise = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        premise.SameIdentity.Should().Be("different"); premise.Kind.Should().Be("reopenable");
        premise.ClosedDecisionId.Should().NotBeNullOrEmpty().And.NotBe(premise.ClosingDecisionId);
        premise.ClosedClass.Should().NotBeNull(); premise.ClosingClass.Should().NotBeNull();
    }

    [Fact]
    public async Task A_fact_with_no_person_subject_has_an_unknown_identity_and_a_hard_premise()
    {
        var sink = new PremiseSink();
        using var host = PremiseHost(identity: true, proof: true, sink: sink); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cp-1", "Tomás lives in Madrid."), ("cp-2", "Tomás lives in Valencia now."));
        await Ingest(services, Said("Tomás", "likes", "tea", entity: false), messageId: "cp-1", content: "Tomás lives in Madrid.");
        await Ingest(services, Said("Tomás", "likes", "coffee", entity: false), messageId: "cp-2", content: "Tomás lives in Valencia now.");
        var closed = await TheFact(services, "Tomás", "tea"); var closing = await TheFact(services, "Tomás", "coffee");

        (await Close(services, closed.FactId, closing.FactId, ClosingSource.DeterministicReplacement)).Should().BeTrue();

        var premise = (await PremisesOf(services, closed.FactId)).Should().ContainSingle().Subject;
        premise.SameIdentity.Should().Be("unknown"); premise.Kind.Should().Be("hard");
        premise.ClosedDecisionId.Should().BeNull(); premise.ClosingDecisionId.Should().BeNull();
        premise.ClosedClass.Should().BeNull(); premise.ClosingClass.Should().BeNull();
        (await Count("(:ClosurePremise)-[:RELIED_ON]->()")).Should().Be(0);
        var record = sink.Of("ClosingPremiseGuard").Should().ContainSingle().Subject;
        record.Decision.Should().Be("unknown"); record.ReasonCodes.Should().BeEquivalentTo(["source:DeterministicReplacement"]);
    }

    // ── a premise that cannot be written means no close ──

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_premise_that_cannot_be_written_leaves_the_fact_open_and_is_traced(bool throws)
    {
        var sink = new PremiseSink();
        using var host = PremiseHost(identity: true, proof: true, sink: sink, more: services =>
            services.AddScoped<IIdentityProofRepository>(sp => new RefusedPremiseWrites(ActivatorUtilities.CreateInstance<Neo4jIdentityProofRepository>(sp), throws)));
        using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        var (_, second, third) = await ThreeMentionsOfOnePerson(services);

        (await Close(services, second.FactId, third.FactId, ClosingSource.WriterNamed)).Should().BeFalse();

        var stored = (await services.GetRequiredService<IFactRepository>().GetByIdAsync(second.FactId))!;
        stored.InvalidatedAtUtc.Should().BeNull("the close is not applied");
        (await Count($"(:Fact {{id:'{second.FactId}'}})-[:SUPERSEDED_BY]->()")).Should().Be(0);
        (await Premises()).Should().Be(0);
        var record = sink.Of("ClosingPremiseGuard").Should().ContainSingle().Subject;
        record.Decision.Should().Be("unknown"); record.ReasonCodes.Should().Contain(["premise_failed", "source:WriterNamed"]);
    }

    // ── the writer's named close, through ingestion, and the host-key guard ──

    private sealed record WriterRun(IReadOnlyList<string> Lines, string FirstFactId, Fact Closed);

    /// <summary>The scripted writer of the keyed-close tests: two turns about one Emil Strand, or two of them (<paramref name="mode"/> "different").</summary>
    private async Task<(bool Closed, string PriorFactId)> WriterNamedClose(string mode, bool keyed, bool premises, PremiseSink sink, bool proof = false,
        bool classAware = false)
    {
        const string first = "Emil Strand maintains windmills.";
        const string later = "Emil Strand maintains beacons.";
        var client = Substitute.For<AI.IChatClient>();
        AI.ChatResponse Answer(string text, string value, bool change) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new
            {
                ops = new object[]
                {
                    new { op = "add", kind = "entity", text = "Emil Strand (PERSON)", quote = "Emil Strand" },
                    new { op = change ? "correct" : "add", id = change ? "F1" : null, kind = "fact", text = $"Emil Strand | maintains | {value}", quote = text }
                }
            })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Answer(first, "windmills", false), Answer(later, "beacons", true), Answer(later, "beacons", true));
        var authority = Substitute.For<IIdentityContextProvider>();
        static IdentityHostEvidence Proof(string key) => new()
        {
            Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:" + key, Values = new Dictionary<string, string> { ["employee"] = key } }],
            Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
        };
        authority.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("initial") || mode != "different" ? Proof("A") : Proof("B"));
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(c => (IReadOnlyDictionary<string, double>)c.Arg<MemoryUpdateRequest>().Pairs.ToDictionary(pair => pair.Key, _ => 1d));
#pragma warning restore AMGATE001
        await using var host = Host(hostContext: authority, conversationalPolicies: true, writerClient: client, configure: services =>
        {
            services.AddSingleton(judge);
            services.AddIdentityContractCheck();
            services.AddIdentityTrace(sink);
            services.Configure<IdentityResolutionOptions>(o =>
            {
                o.Policies["PERSON"] = o.Policies["PERSON"] with { IdentityProperties = ["employee"] };
                o.Proof.Enabled = proof;
            });
            // Core builds the stage's options from MemoryOptions.Extraction (RVW-TEST-IDENTITY-HOST-OPTIONS).
            services.Configure<MemoryOptions>(o => { o.Extraction.HostKeyedClosings = keyed; o.Extraction.ClosurePremises = premises; o.Extraction.ClassAwareClose = classAware; });
        });
        async Task Say(string key, string words)
        {
            await using var unit = host.CreateAsyncScope();
            var services = unit.ServiceProvider;
            var history = services.GetRequiredService<IShortTermMemoryService>();
            if (key == "initial") await history.AddConversationAsync("team", "team", Scope.OwnerId!);
            var turn = await history.AddMessageAsync(new Message
            { MessageId = key, ConversationId = "team", SessionId = "team", Role = "user", Content = words, TimestampUtc = DateTimeOffset.UtcNow });
            var input = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        }
        await using var view = host.CreateAsyncScope();
        var facts = view.ServiceProvider.GetRequiredService<IFactRepository>();
        await Say("initial", first);
        var prior = (await facts.FindByTripleAsync("Emil Strand", "maintains", "windmills", Scope))!;
        await Say("latest", later);
        var saved = (await facts.GetByIdAsync(prior.FactId))!;
        WriterNamedReport = await Contract(view.ServiceProvider);
        WriterNamedResult = (saved, await PremisesOf(view.ServiceProvider, prior.FactId), WriterNamedReport["I3"]);
        return (saved.InvalidatedAtUtc is not null, prior.FactId);
    }

    private (Fact Saved, IReadOnlyList<ClosurePremiseRecord> Premises, IdentityInvariantResult I3) WriterNamedResult;

    /// <summary>The whole contract report of the last <see cref="WriterNamedClose"/> run.</summary>
    private IdentityContractReport WriterNamedReport = null!;

    [Fact]
    public async Task A_writer_named_close_through_ingestion_stores_its_premise_and_the_contract_counts_no_close_without_one()
    {
        var sink = new PremiseSink();
        var (closed, priorId) = await WriterNamedClose("same", keyed: false, premises: true, sink, proof: true);

        closed.Should().BeTrue();
        var premise = WriterNamedResult.Premises.Should().ContainSingle().Subject;
        premise.Source.Should().Be("WriterNamed"); premise.ClosedFactId.Should().Be(priorId);
        premise.SameIdentity.Should().Be("same"); premise.Kind.Should().Be("reopenable", "the writer's word is a presumption, not a proof");
        premise.PriorConfidence.Should().BePositive();
        WriterNamedResult.I3.Counts["closed"].Should().Be(1);
        WriterNamedResult.I3.Violations.Should().Be(0, "with the switch on every close stores its premise");
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.ReasonCodes.Should().Contain(["same_identity", "source:WriterNamed"]);
    }

    [Fact]
    public async Task Contract_I3_with_closure_premises_on_every_close_has_its_premise()
    {
        var (closed, _) = await WriterNamedClose("same", keyed: false, premises: true, new PremiseSink());

        closed.Should().BeTrue();
        WriterNamedResult.I3.Countability.Should().Be(IdentityInvariantCountability.Full);
        WriterNamedResult.I3.Counts["closed"].Should().BeGreaterThan(0);
        WriterNamedResult.I3.Violations.Should().Be(0);
    }

    [Fact]
    public async Task With_the_switch_off_a_writer_named_close_has_no_premise_and_the_contract_counts_it()
    {
        var sink = new PremiseSink();
        var (closed, _) = await WriterNamedClose("same", keyed: false, premises: false, sink);

        closed.Should().BeTrue();
        WriterNamedResult.Premises.Should().BeEmpty();
        WriterNamedResult.I3.Violations.Should().Be(1);
        sink.Of("ClosingPremiseGuard").Should().BeEmpty();
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_host_key_guard_traces_a_kept_pair_whether_or_not_premises_are_on(bool premises)
    {
        var sink = new PremiseSink();
        var (closed, _) = await WriterNamedClose("different", keyed: true, premises, sink);

        closed.Should().BeFalse("the host's keys prove two people: both facts stay live");
        var record = sink.Of("KeyedClosingGuard").Should().ContainSingle().Subject;
        record.Decision.Should().Be("kept_both"); record.ReasonCodes.Should().Equal("keys_conflict");
        WriterNamedResult.Premises.Should().BeEmpty("no close, no premise");
        sink.Of("ClosingPremiseGuard").Should().BeEmpty();
    }

    [Fact]
    public async Task Different_people_the_host_did_not_key_apart_close_as_today_and_the_premise_says_different()
    {
        var sink = new PremiseSink();
        var (closed, _) = await WriterNamedClose("different", keyed: false, premises: true, sink, proof: true);

        closed.Should().BeTrue("HostKeyedClosings is off: the default path closes");
        WriterNamedResult.Premises.Should().ContainSingle().Which.SameIdentity.Should().Be("different");
        sink.Of("ClosingPremiseGuard").Should().ContainSingle().Which.ReasonCodes.Should().Contain("different_identity");
    }

    // ── with the switch off nothing is added ──

    [Fact]
    public async Task With_the_switch_off_closes_leave_the_store_without_any_proof_schema()
    {
        using var host = PremiseHost(premises: false); using var scope = host.CreateScope();
        await Ingest(scope.ServiceProvider, Lives("Madrid"));
        await Ingest(scope.ServiceProvider, Lives("Valencia"));
        (await TheFact(scope.ServiceProvider, "Tomás", "Madrid")).InvalidatedAtUtc.Should().NotBeNull();
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
    }

    // ── deleting a fact ──

    [Fact]
    public async Task Deleting_the_closed_fact_removes_its_premise_and_deleting_the_closing_fact_keeps_it()
    {
        using var host = PremiseHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1 }],
            Facts =
            [
                new() { Subject = "Tomás", Predicate = "likes", Object = "tea", Confidence = 0.95 },
                new() { Subject = "Tomás", Predicate = "likes", Object = "coffee", Confidence = 0.95 },
                new() { Subject = "Tomás", Predicate = "likes", Object = "milk", Confidence = 0.95 },
            ]
        });
        var tea = await TheFact(services, "Tomás", "tea"); var coffee = await TheFact(services, "Tomás", "coffee"); var milk = await TheFact(services, "Tomás", "milk");
        (await Close(services, tea.FactId, coffee.FactId, ClosingSource.SimilarityJudge)).Should().BeTrue();
        (await Close(services, coffee.FactId, milk.FactId, ClosingSource.SimilarityJudge)).Should().BeTrue();
        (await Premises()).Should().Be(2);
        var facts = services.GetRequiredService<IFactRepository>();

        (await facts.DeleteAsync(milk.FactId, Scope)).Should().BeTrue("milk closed coffee");
        (await Premises()).Should().Be(2, "the closed fact is still closed: its premise keeps what would restore it");
        (await PremisesOf(services, coffee.FactId)).Should().ContainSingle().Which.ClosingFactId.Should().Be(milk.FactId);
        (await Count($"(:ClosurePremise)-[:CLOSED_BY]->(:Fact {{id:'{milk.FactId}'}})")).Should().Be(0);

        (await facts.DeleteAsync(coffee.FactId, Scope)).Should().BeTrue("coffee was closed, and closed tea");
        (await Premises()).Should().Be(1, "the premise of a deleted closed fact goes with it");
        (await Count("(:ClosurePremise)-[:CLOSED_BY]->(:Fact)")).Should().Be(0, "the remaining premise (tea's) lost its closing fact, coffee");
        (await PremisesOf(services, tea.FactId)).Should().ContainSingle();

        (await facts.DeleteAsync(tea.FactId, Scope)).Should().BeTrue();
        (await Premises()).Should().Be(0);
    }

    [Fact]
    public async Task A_hard_prune_of_a_closed_fact_removes_its_premise()
    {
        using var host = PremiseHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Tomás", Type = "PERSON", Confidence = 1 }],
            Facts = [new() { Subject = "Tomás", Predicate = "likes", Object = "tea", Confidence = 0.95 }, new() { Subject = "Tomás", Predicate = "likes", Object = "coffee", Confidence = 0.95 }]
        });
        var tea = await TheFact(services, "Tomás", "tea"); var coffee = await TheFact(services, "Tomás", "coffee");
        (await Close(services, tea.FactId, coffee.FactId, ClosingSource.SimilarityJudge)).Should().BeTrue();
        (await Premises()).Should().Be(1);
        var decay = new Neo4jMemoryDecayService(fixture.TransactionRunner, TimeProvider.System,
            Options.Create(new MemoryDecayOptions { MinRetentionScore = 2, NonDestructive = false }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Neo4jMemoryDecayService>.Instance,
            neo4jOptions: Options.Create(new Neo4jOptions { Extensions = new HashSet<string> { "identity-evidence" } }));

        await decay.PruneExpiredMemoriesAsync(Scope);

        (await Count("(:Fact)")).Should().Be(0);
        (await Premises()).Should().Be(0, "no premise outlives both of its facts");
    }
}
