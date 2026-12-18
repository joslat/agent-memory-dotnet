using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("correction-as-change")]
    [InlineData("genuine-change")]
    [InlineData("correction")]
    [InlineData("no-session")]
    [InlineData("missing-fact")]
    [InlineData("changed-relationship")]
    [InlineData("off")]
    [InlineData("declined")]
    [InlineData("fact-only")]
    [InlineData("relationship-only")]
    [InlineData("changed-during-vote")]
    [InlineData("foreign-during-vote")]
    [InlineData("missing-vote")]
    [InlineData("wrong-person")]
    [InlineData("missing-relationship")]
    [InlineData("facts-requested")]
    [InlineData("relationships-requested")]
    [InlineData("denial")]
    [InlineData("target-retired")]
    public async Task A_connection_and_its_paired_fact_need_consistent_retirement(string mode)
    {
        const string mentor = "Bea Daniels", previous = "Lee Wilson", next = "Mia Rowe";
        const string first = "Bea Daniels mentors Lee Wilson.";
        bool correction = mode is "correction" or "no-session";
        string second = !correction && mode is not ("correction-as-change" or "off") ? "Bea Daniels now mentors Mia Rowe." :
            "Correction: Bea Daniels mentors Mia Rowe.";
        if (mode == "denial") second = "Bea Daniels does not mentor Mia Rowe.";
        await SaveInitialMessages(first, second);
        if (mode != "no-session")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) SET c.session_id='scenario'"));
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        int calls = 0, pairs = 0;
        string? oldId = null;
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var text = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!text.Contains("STORED (live, most relevant):")) return Reply();
                if (++calls == 1) return Reply(ObserveName(mentor), ObserveName(previous),
                    ObserveFact($"{mentor} | mentors | {previous}", first),
                    new { op = "add", kind = "relationship", text = $"{mentor} -[MENTORS]-> {previous}", quote = first });
                var id = Regex.Match(text, @"(?m)^(R[0-9]+): " + Regex.Escape($"{mentor} -[MENTORS]-> {previous}"));
                return Reply(ObserveName(mentor), ObserveName(next), new
                {
                    op = correction ? "correct" : "replace", id = id.Groups[1].Value, kind = "relationship",
                    text = $"{mentor} -[MENTORS]-> {next}", quote = second
                });
            });
        var directory = Substitute.For<IIdentityContextProvider>();
        directory.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(c => new IdentityHostEvidence
            {
                Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:" + c.Arg<ExtractedEntity>().Name,
                    Values = new Dictionary<string, string> { ["employee"] = mode == "wrong-person" && c.Arg<ExtractedEntity>().Name == mentor &&
                        c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("turn-2") ? "another" : c.Arg<ExtractedEntity>().Name } }],
                Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
            });
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var requests = call.Arg<MemoryUpdateRequest>().Pairs;
            pairs = requests.Count;
            if (mode is "changed-during-vote" or "foreign-during-vote" or "changed-relationship" or "target-retired")
            {
                string edit = mode switch
                {
                    "changed-during-vote" => "MATCH (m:Message {id:'turn-1'}) SET m.content='No longer available.'",
                    "changed-relationship" => "MATCH (o:IdentityRelationshipObservation {id:$id}) SET o.identity_source_ids=['other']",
                    "target-retired" => "MATCH (t:Entity {name:'Mia Rowe'}) SET t.invalidated_at=datetime()",
                    _ => "MATCH (o:IdentityRelationshipObservation {id:$id}) SET o.owner_id='other'"
                };
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(edit, new { id = oldId }));
            }
            return (IReadOnlyDictionary<string, double>)requests
                .Where(p => mode != "missing-vote" || p.Key == "p1")
                .ToDictionary(p => p.Key, p => mode switch
                {
                    "declined" => 0d,
                    "fact-only" => p.Key == "p1" ? 1d : 0d,
                    "relationship-only" => p.Key == "p2" ? 1d : 0d,
                    _ => 1d
                });
        });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
            hostContext: directory, configure: s =>
            {
                s.AddSingleton(judge);
                s.Configure<MemoryOptions>(o =>
                {
                    o.Isolation.Mode = MemoryIsolationMode.StrictMultiTenant;
                    o.Extraction.RequireSameSubjectForWriterReplacements = true;
                    o.Extraction.RequireExplicitSubjectCorrections = mode != "off";
                    o.Extraction.BitemporalChanges = true;
                });
                s.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                    o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
            });
#pragma warning restore AMGATE001
        await using var write = host.CreateAsyncScope();
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var edges = write.ServiceProvider.GetRequiredService<IRelationshipRepository>();
        var stage = write.ServiceProvider.GetRequiredService<IExtractionStage>();
        var save = write.ServiceProvider.GetRequiredService<IPersistenceStage>();
        var start = await stage.ExtractAsync([InitialTurn(first)], ExtractionTypes.All, Scope);
        await save.PersistAsync(start, Scope.OwnerId);
        var original = (await store.FindByTripleAsync(mentor, "mentors", previous, Scope))!;
        var link = start.IdentityRelationships.Single().ObservationId;
        oldId = link;
        var earlier = (await edges.GetByIdAsync(link))!;
        earlier.ValidUntil.Should().BeNull();
        var requested = mode switch
        {
            "facts-requested" => ExtractionTypes.Entities | ExtractionTypes.Facts,
            "relationships-requested" => ExtractionTypes.Entities | ExtractionTypes.Relationships,
            _ => ExtractionTypes.All
        };
        var update = await stage.ExtractAsync([InitialTurn(second) with
        {
            MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
        }], requested, Scope);
        calls.Should().Be(2);
        if (mode != "relationships-requested")
        {
            var proposal = update.FilteredFacts.Should().ContainSingle().Which;
            proposal.ReplacesId.Should().Be(original.FactId);
            proposal.ReplacementIsCorrection.Should().Be(correction, "the writer named the operation");
        }
        if (mode != "facts-requested")
            update.FilteredRelationships.Should().ContainSingle().Which.ReplacesId.Should().Be(link);
        if (mode == "missing-relationship") update = update with { FilteredRelationships = [], IdentityRelationships = [] };
        if (mode == "missing-fact") update = update with { FilteredFacts = [] };
        var changes = await save.PersistAsync(update, Scope.OwnerId);
        var oldFact = (await store.GetByIdAsync(original.FactId))!;
        var oldLink = await edges.GetByIdAsync(link);
        using var checks = new FluentAssertions.Execution.AssertionScope();
        bool retires = mode is "genuine-change" or "off" or "correction";
        (oldFact.InvalidatedAtUtc is not null).Should().Be(retires, "the old fact needs both votes and proofs");
        if (mode == "foreign-during-vote") oldLink.Should().BeNull();
        else (oldLink!.ValidUntil is not null).Should().Be(retires, "the old connection must follow the same decision");
        if (retires) pairs.Should().Be(2);
        if (mode is "fact-only" or "relationship-only" or "missing-vote") pairs.Should().Be(2);
        if (mode == "genuine-change") oldLink!.ValidUntil.Should().Be(oldFact.ValidUntil).And.NotBeNull();
        if (mode == "correction") oldFact.ValidUntil.Should().BeNull();
        if (!retires) changes.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
        else if (mode == "off") changes.Outcomes.SelectMany(o => o.Closed).Should().Equal(original.FactId);
        else changes.Outcomes.Single(o => o.Kind == MemoryItemKind.Fact && o.PersistedId is not null)
            .Closed.Should().BeEquivalentTo([original.FactId, link]);
    }
}
