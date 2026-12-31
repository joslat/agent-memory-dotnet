using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// B-STORE-1 (design 53, section 4.1, S1): the said form of each person mention, kept as an <c>IdentityMention</c> beside the decision.
/// A scripted writer output and no model call. With the switch off the store holds no proof-schema node, edge or property.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string FirstTurn = "My friend Tomás Ruiz lives in Lyon.";
    private const string LaterTurn = "Tomás scored his first goal on Saturday.";

    private sealed class RecordingTraceSink : IIdentityTraceSink
    {
        public List<IdentityTraceRecord> Records { get; } = [];
        public void Record(IdentityTraceRecord record) { lock (Records) Records.Add(record); }
    }

    private ServiceProvider SaidFormHost(bool on, IIdentityTraceSink? sink = null) =>
        Host(conversationalPolicies: true, configure: services =>
        {
            services.AddIdentityContractCheck();
            services.Configure<IdentityResolutionOptions>(options => options.Proof.Enabled = on);
            if (sink is not null) services.AddIdentityTrace(sink);
        });

    /// <summary>A person stored under their full name, then a message that says the first name only, which the writer writes as the full name.</summary>
    private async Task RewrittenNameWorkload(IServiceProvider services)
    {
        await StoreContractTurns(("sf-1", FirstTurn), ("sf-2", LaterTurn));
        await Ingest(services, Said("Tomás Ruiz", "lives in", "Lyon"), messageId: "sf-1", content: FirstTurn);
        await Ingest(services, Said("Tomás Ruiz", "scored", "his first goal on Saturday"), messageId: "sf-2", content: LaterTurn);
    }

    [Fact]
    public async Task A_writer_that_rewrites_a_first_name_leaves_the_name_as_said_on_a_mention_linked_to_its_decision_and_fact_end()
    {
        using var host = SaidFormHost(on: true); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);

        var mention = (await scope.ServiceProvider.GetRequiredService<IIdentityProofRepository>().ListMentionsAsync("pablito", "sf-2")).Should().ContainSingle().Subject;
        mention.Said.Should().Be("Tomás");
        mention.SaidLocated.Should().BeTrue();
        mention.SaidForm.Should().Be("given_name");
        mention.QuoteStart.Should().Be(0);
        mention.QuoteEnd.Should().Be(5);
        LaterTurn[mention.QuoteStart!.Value..mention.QuoteEnd!.Value].Should().Be(mention.Said);
        mention.Written.Should().Be("Tomás Ruiz");
        mention.WrittenDiffers.Should().BeTrue();
        mention.SpeakerRole.Should().Be("user");
        mention.SessionId.Should().Be("scenario");
        mention.DecisionId.Should().NotBeNullOrEmpty();
        mention.FactEnds.Should().ContainSingle().Which.Role.Should().Be("subject");

        var decisions = await StoredDecisions();
        decisions.Should().Contain(decision => decision.DecisionId == mention.DecisionId);
        (await Count("(:IdentityMention {message_id:'sf-2'})-[:MENTION_IN]->(:Message {id:'sf-2'})")).Should().Be(1);
        (await Count("(:IdentityMention {message_id:'sf-2'})-[:MENTION_DECIDED_BY]->(:IdentityDecision)")).Should().Be(1);
        (await Count("(:Fact {object:'his first goal on Saturday'})-[:SAID_END {role:'subject'}]->(:IdentityMention {message_id:'sf-2'})")).Should().Be(1);

        // The first turn said the full name: nothing differs there.
        var first = (await scope.ServiceProvider.GetRequiredService<IIdentityProofRepository>().ListMentionsAsync("pablito", "sf-1")).Should().ContainSingle().Subject;
        first.SaidForm.Should().Be("full_name");
        first.WrittenDiffers.Should().BeFalse();
    }

    [Fact]
    public async Task A_replay_of_the_same_turn_writes_the_same_mention()
    {
        using var host = SaidFormHost(on: true); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);
        var before = await Count("(m:IdentityMention)");
        await Ingest(scope.ServiceProvider, Said("Tomás Ruiz", "scored", "his first goal on Saturday"), messageId: "sf-2", content: LaterTurn);

        (await Count("(m:IdentityMention)")).Should().Be(before);
    }

    [Fact]
    public async Task With_the_switch_off_the_store_holds_nothing_of_the_proof_schema()
    {
        using var host = SaidFormHost(on: false); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);

        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
        (await Count("(:IdentityDecision)")).Should().BeGreaterThan(0, "the workload did decide the mentions");
    }

    [Fact]
    public async Task With_the_switch_off_the_trace_holds_no_said_form_record()
    {
        var sink = new RecordingTraceSink();
        using var host = SaidFormHost(on: false, sink); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);

        sink.Records.Should().NotBeEmpty().And.NotContain(record => record.Component == "SaidFormLocator");
    }

    [Fact]
    public async Task With_the_switch_on_the_trace_says_located_and_why_by_codes_only()
    {
        var sink = new RecordingTraceSink();
        using var host = SaidFormHost(on: true, sink); using var scope = host.CreateScope();
        await RewrittenNameWorkload(scope.ServiceProvider);

        var said = sink.Records.Where(record => record.Component == "SaidFormLocator").ToList();
        said.Should().HaveCount(2).And.OnlyContain(record => record.Stage == IdentityTraceStage.Store && record.Decision == "located");
        said.Should().ContainSingle(record => record.SourceId == "sf-2").Which.ReasonCodes.Should().BeEquivalentTo(["said_form:given_name", "written_differs"]);
        said.Should().ContainSingle(record => record.SourceId == "sf-1").Which.ReasonCodes.Should().BeEquivalentTo(["said_form:full_name"]);
    }

    [Fact]
    public async Task A_pronoun_end_is_kept_not_located_as_the_written_name()
    {
        var sink = new RecordingTraceSink();
        using var host = SaidFormHost(on: true, sink); using var scope = host.CreateScope();
        await StoreContractTurns(("sf-3", "She likes green tea."));
        await Ingest(scope.ServiceProvider, Said("Valentina Ríos", "likes", "green tea"), messageId: "sf-3", content: "She likes green tea.");

        var mention = (await scope.ServiceProvider.GetRequiredService<IIdentityProofRepository>().ListMentionsAsync("pablito", "sf-3")).Should().ContainSingle().Subject;
        mention.SaidLocated.Should().BeFalse();
        mention.SaidForm.Should().Be("other");
        mention.Said.Should().Be("Valentina Ríos");
        mention.QuoteStart.Should().BeNull();
        sink.Records.Should().ContainSingle(record => record.Component == "SaidFormLocator").Which.Decision.Should().Be("unlocated");
    }

    [Fact]
    public async Task I1_is_countable_in_full_once_mentions_exist_and_counts_a_said_form_that_is_not_in_its_message()
    {
        using var host = SaidFormHost(on: true); using var scope = host.CreateScope();
        var report = await I1Workload(scope.ServiceProvider);

        var i1 = report["I1"];
        i1.Countability.Should().Be(IdentityInvariantCountability.Full);
        i1.ReasonCode.Should().BeNull();
        i1.Counts["named"].Should().Be(4);
        i1.Counts["subject_not_in_source"].Should().Be(2, "the fact count is as it was");
        i1.Counts["mentions"].Should().BeGreaterThan(0);
        i1.Counts["mentions_located"].Should().BeGreaterThan(0);
        i1.Counts["mention_not_said"].Should().Be(0);
        i1.Violations.Should().Be(2);

        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:IdentityMention {message_id:'c1-2'}) SET m.said = 'Valentín'"));
        var after = await Contract(scope.ServiceProvider);
        after["I1"].Counts["mention_not_said"].Should().Be(1);
        after["I1"].Violations.Should().Be(3);
    }

    [Fact]
    public async Task I1_stays_partial_for_lack_of_a_mention_record_with_the_switch_off()
    {
        using var host = SaidFormHost(on: false); using var scope = host.CreateScope();
        var report = await I1Workload(scope.ServiceProvider);

        report["I1"].Countability.Should().Be(IdentityInvariantCountability.Partial);
        report["I1"].ReasonCode.Should().Be("no_mention_record");
        report["I1"].Counts.Should().NotContainKey("mentions");
    }
}
