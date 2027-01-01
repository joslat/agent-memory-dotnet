using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// <see cref="RecallProofOptions.OneGateEveryLane"/>: the line judge's verdict on a fact follows it to its source messages
/// in the relevant-messages lane, and the host key's veto, which filtered facts only, reaches the entities, relationships and
/// messages of the identity the keys set apart. Off: the same context and no record.
/// </summary>
public sealed class OneGateEveryLaneTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 8, 0, 0, TimeSpan.Zero);
    private const string Owner = "alice";
    private const string Question = "What does Emil maintain?";

    private static Fact F(string id, string subject, params string[] sources) => new()
    {
        FactId = id, Subject = subject, Predicate = "maintains", Object = "things " + id, Confidence = 0.9, OwnerId = Owner,
        CreatedAtUtc = Now, SourceMessageIds = sources,
    };

    private static Message M(string id) => new()
    {
        MessageId = id, ConversationId = "c", SessionId = "s", Role = "user", Content = "Emil " + id, TimestampUtc = Now,
    };

    private static NamesakeLineJudge.Line FactLine(string id, params string[] sources) =>
        new(NamesakeLineJudge.LineKind.Fact, id, "Emil maintains " + id, sources);

    private static MemoryContext WithMessages(params string[] ids) => new()
    {
        SessionId = "s", AssembledAtUtc = Now,
        RelevantMessages = new MemoryContextSection<Message> { Items = [.. ids.Select(M)] },
    };

    private static IEnumerable<string> Ids(IEnumerable<LaneGate.Drop> drops) => drops.Select(d => d.Id);

    // ---------------------------------------------------------------- pure: the verdict follows the evidence

    [Fact]
    public void A_message_that_is_the_source_of_a_dropped_fact_only_is_dropped()
    {
        var lines = new[] { FactLine("f1", "m1"), FactLine("f2", "m2") };

        var drops = LaneGate.VerdictSources(WithMessages("m1", "m2"), lines, new HashSet<int> { 1 });

        drops.Should().ContainSingle().Which.Should().Be(new LaneGate.Drop(LaneGate.MessagesLane, "m1"));
    }

    [Fact]
    public void A_message_that_is_also_the_source_of_a_kept_fact_stays()
    {
        var lines = new[] { FactLine("f1", "m1"), FactLine("f2", "m1") };

        LaneGate.VerdictSources(WithMessages("m1"), lines, new HashSet<int> { 1 }).Should().BeEmpty();
    }

    [Fact]
    public void A_message_cited_by_a_kept_line_of_any_kind_stays()
    {
        var lines = new[]
        {
            FactLine("f1", "m1", "m2"),
            new NamesakeLineJudge.Line(NamesakeLineJudge.LineKind.Entity, "e1", "Emil (PERSON)", ["m1"]),
            new NamesakeLineJudge.Line(NamesakeLineJudge.LineKind.Turn, "m2", "Emil said it", []),
        };

        LaneGate.VerdictSources(WithMessages("m1", "m2"), lines, new HashSet<int> { 1 }).Should().BeEmpty();
    }

    [Fact]
    public void Messages_that_are_the_source_of_no_judged_line_are_untouched()
    {
        var lines = new[] { FactLine("f1", "m1") };

        var drops = LaneGate.VerdictSources(WithMessages("m1", "m9"), lines, new HashSet<int> { 1 });

        Ids(drops).Should().Equal("m1");
    }

    [Fact]
    public void A_judge_that_dropped_nothing_drops_no_message()
    {
        LaneGate.VerdictSources(WithMessages("m1"), [FactLine("f1", "m1")], new HashSet<int>()).Should().BeEmpty();
    }

    [Fact]
    public void A_dropped_line_that_is_not_a_fact_takes_no_message_with_it()
    {
        var lines = new[] { new NamesakeLineJudge.Line(NamesakeLineJudge.LineKind.Entity, "e1", "Emil (PERSON)", ["m1"]) };

        LaneGate.VerdictSources(WithMessages("m1"), lines, new HashSet<int> { 1 }).Should().BeEmpty();
    }

    // ---------------------------------------------------------------- pure: the keyed veto

    private static Entity E(string id) => new() { EntityId = id, Name = "Emil Strand", Type = "PERSON", Confidence = 0.9, CreatedAtUtc = Now };

    private static RecalledRelationship R(string id, string from, string to) => new()
    {
        Relationship = new Relationship
        {
            RelationshipId = id, SourceEntityId = from, TargetEntityId = to, RelationshipType = "KNOWS", Confidence = 0.9, CreatedAtUtc = Now,
        },
        SourceName = from, TargetName = to,
    };

    [Fact]
    public void The_keyed_veto_takes_the_set_apart_persons_entities_relationships_and_messages()
    {
        var context = new MemoryContext
        {
            SessionId = "s", AssembledAtUtc = Now,
            RelevantEntities = new MemoryContextSection<Entity> { Items = [E("ent-a"), E("ent-b")] },
            RelevantRelationships = new MemoryContextSection<RecalledRelationship>
                { Items = [R("r1", "ent-a", "ent-z"), R("r2", "ent-z", "ent-b")] },
            RelevantMessages = new MemoryContextSection<Message> { Items = [M("ma"), M("mb"), M("mboth")] },
        };

        var drops = LaneGate.KeyedVeto(context, new HashSet<string> { "ent-b" }, new HashSet<string> { "mb", "mboth" },
            new HashSet<string> { "ma", "mboth" });

        drops.Should().BeEquivalentTo([
            new LaneGate.Drop(LaneGate.EntitiesLane, "ent-b"),
            new LaneGate.Drop(LaneGate.RelationshipsLane, "r2"),
            new LaneGate.Drop(LaneGate.MessagesLane, "mb"),
        ]);
        var without = LaneGate.Without(context, drops);
        without.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("ent-a");
        without.RelevantRelationships.Items.Select(r => r.Relationship.RelationshipId).Should().Equal("r1");
        without.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("ma", "mboth");
    }

    [Fact]
    public void With_nothing_set_apart_the_keyed_veto_drops_nothing()
    {
        var context = WithMessages("m1");

        LaneGate.KeyedVeto(context, new HashSet<string>(), new HashSet<string>(), new HashSet<string>()).Should().BeEmpty();
        LaneGate.Without(context, []).Should().BeSameAs(context);
    }

    // ---------------------------------------------------------------- the assembler

    private sealed class Sink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
    }

    private readonly IShortTermMemoryService _chat = Substitute.For<IShortTermMemoryService, IOwnedMessageReader>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private readonly IIdentityAdjudicator _reader = Substitute.For<IIdentityAdjudicator>();
    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private Fact[] _pool = [];
    private Entity[] _entities = [];

    public OneGateEveryLaneTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        var owned = (IOwnedMessageReader)_chat;
        owned.GetOwnedRecentAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyList<Entity>>(_entities));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(1)).ToArray()));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyList<Fact>>(_pool.Take(call.ArgAt<int>(2)).ToArray()));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
    }

    private void Messages(params string[] ids) =>
        ((IOwnedMessageReader)_chat).SearchOwnedMessagesAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<float[]>(), Arg.Any<int>(),
                Arg.Any<double>(), Arg.Any<DateTimeOffset?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<(Message, double)>>([.. ids.Select((id, i) => (M(id), 0.9 - i * 0.01))]));

    private static VerifiedIdentityKey Key(string employee) => new()
    {
        Namespace = "staff", Authority = "directory", SourceId = "staff:" + employee,
        Values = new Dictionary<string, string> { ["employee"] = employee },
    };

    private void Binds(params (string Fact, string Entity, string Employee)[] bound) =>
        _decisions.ReadSubjectIdentitiesAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>>>(
                bound.Where(b => call.Arg<IReadOnlyList<string>>().Contains(b.Fact))
                    .ToDictionary(b => b.Fact, b => (IReadOnlyList<SubjectIdentity>)[new SubjectIdentity(b.Entity, "PERSON", [Key(b.Employee)])])));

    private static RecallOptions Recall(bool gate, bool judge) => RecallOptions.Default with
    {
        MaxFacts = 10, Scope = MemoryScope.For(Owner, false), NamesakeLineJudge = judge,
        Proof = new RecallProofOptions { OneGateEveryLane = gate },
    };

    private Task<MemoryContext> AskAsync(RecallOptions options, IIdentityTraceSink? sink, RecallIdentityHint? asked = null)
    {
        var memory = new MemoryOptions();
        memory.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
        var identityOptions = new IdentityResolutionOptions { Enabled = true };
        identityOptions.Policies["PERSON"] = new EntityIdentityPolicy { IdentityProperties = ["employee"] };
        var activation = new IdentityActivation(Options.Create(identityOptions), Substitute.For<IServiceScopeFactory>(),
            Substitute.For<IServiceProviderIsService>());
        return new MemoryContextAssembler(_chat, _longTerm, _reasoning, null, _embeddings, _clock,
                Options.Create(memory), NullLogger<MemoryContextAssembler>.Instance,
                new DefaultMemoryIsolationPolicy(Options.Create(memory.Isolation), NullLogger<DefaultMemoryIsolationPolicy>.Instance),
                rankingContext: null, truncationStrategies: null, rerankers: null, projectionFeatures: null, identity: activation,
                lineJudge: _reader, identityDecisions: _decisions, trace: sink)
            .AssembleContextAsync(new RecallRequest
            {
                SessionId = "ask", UserId = Owner, Query = Question, Question = Question, QueryEmbedding = new float[8],
                Options = options, AskedIdentity = asked,
            }, CancellationToken.None);
    }

    private void JudgeSays(string reply) =>
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(reply));

    private void Stored()
    {
        // Line 1 is f1 (about the other Emil), line 2 is f2 (the asked one); m1 is f1's only source, m2 is shared, m3 is cited by no line.
        _pool = [F("f1", "Emil Strand", "m1", "m2"), F("f2", "Emil Strand", "m2")];
        Messages("m1", "m2", "m3");
    }

    [Fact]
    public async Task On_a_message_of_a_dropped_fact_leaves_with_it_and_a_shared_or_uncited_one_stays()
    {
        Stored();
        JudgeSays("""{"different": [1], "unsure": []}""");
        var sink = new Sink();

        var context = await AskAsync(Recall(gate: true, judge: true), sink);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m2", "m3");
        var drop = sink.Records.Single(r => r.ReasonCodes.Contains("gate:verdict_source"));
        drop.InputIds.Should().Equal("m1");
        drop.ReasonCodes.Should().Equal("gate:verdict_source", "lane:" + LaneGate.MessagesLane);
    }

    [Fact]
    public async Task Off_the_judge_drops_the_fact_only_and_no_gate_record_is_made()
    {
        Stored();
        JudgeSays("""{"different": [1], "unsure": []}""");
        var sink = new Sink();

        var context = await AskAsync(Recall(gate: false, judge: true), sink);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f2");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m1", "m2", "m3");
        sink.Records.SelectMany(r => r.ReasonCodes).Should().NotContain(c => c.StartsWith("gate:") || c.StartsWith("lane:"));
    }

    [Fact]
    public async Task A_judge_that_fails_drops_nothing()
    {
        Stored();
        _reader.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>())
            .Throws(new InvalidOperationException("down"));

        var context = await AskAsync(Recall(gate: true, judge: true), null);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f1", "f2");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m1", "m2", "m3");
    }

    [Fact]
    public async Task A_judge_reply_that_cannot_be_read_drops_nothing()
    {
        Stored();
        JudgeSays("not json");

        var context = await AskAsync(Recall(gate: true, judge: true), null);

        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m1", "m2", "m3");
    }

    [Fact]
    public async Task With_the_judge_off_the_switch_alone_changes_nothing()
    {
        Stored();

        var context = await AskAsync(Recall(gate: true, judge: false), null);

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("f1", "f2");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("m1", "m2", "m3");
        await _reader.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
    }

    // ---------------------------------------------------------------- the keyed veto through the assembler

    private void KeyedStore()
    {
        // fa is the asked person's (ent-a, key A); fb the other's (ent-b, key B); mb is fb's only source; m2 is shared with fa.
        _pool = [F("fa", "Emil Strand", "ma", "m2"), F("fb", "Emil Strand", "mb", "m2")];
        Binds(("fa", "ent-a", "A"), ("fb", "ent-b", "B"));
        _entities = [E("ent-a"), E("ent-b")];
        Messages("ma", "mb", "m2");
    }

    private static RecallIdentityHint Asked(string employee) => new() { Keys = [Key(employee)] };

    [Fact]
    public async Task On_the_host_keys_veto_reaches_the_entities_and_messages_and_each_drop_is_traced()
    {
        KeyedStore();
        var sink = new Sink();

        var context = await AskAsync(Recall(gate: true, judge: false), sink, Asked("A"));

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("fa");
        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("ent-a");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("ma", "m2");
        var gate = sink.Records.Where(r => r.Component == "LaneGate").ToList();
        gate.Should().HaveCount(2);
        gate.Should().OnlyContain(r => r.Decision == "dropped" && r.Stage == IdentityTraceStage.Judge && r.OwnerId == Owner);
        gate.Should().ContainSingle(r => r.InputIds.SequenceEqual(new[] { "ent-b" })).Which.ReasonCodes
            .Should().Equal("gate:keyed", "lane:" + LaneGate.EntitiesLane);
        gate.Should().ContainSingle(r => r.InputIds.SequenceEqual(new[] { "mb" })).Which.ReasonCodes
            .Should().Equal("gate:keyed", "lane:" + LaneGate.MessagesLane);
    }

    [Fact]
    public async Task Off_the_host_keys_veto_filters_facts_only_and_makes_no_gate_record()
    {
        KeyedStore();
        var sink = new Sink();

        var context = await AskAsync(Recall(gate: false, judge: false), sink, Asked("A"));

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("fa");
        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("ent-a", "ent-b");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("ma", "mb", "m2");
        sink.Records.Should().NotContain(r => r.Component == "LaneGate");
    }

    [Fact]
    public async Task On_without_an_asked_identity_nothing_is_vetoed()
    {
        KeyedStore();
        var sink = new Sink();

        var context = await AskAsync(Recall(gate: true, judge: false), sink);

        context.RelevantEntities.Items.Select(e => e.EntityId).Should().Equal("ent-a", "ent-b");
        context.RelevantMessages.Items.Select(m => m.MessageId).Should().Equal("ma", "mb", "m2");
        sink.Records.Should().NotContain(r => r.Component == "LaneGate");
    }
}
