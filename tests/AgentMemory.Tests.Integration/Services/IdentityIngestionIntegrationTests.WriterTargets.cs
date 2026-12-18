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
    [InlineData("supported")]
    [InlineData("genuine-change")]
    [InlineData("denied")]
    [InlineData("reported")]
    [InlineData("wrong-target")]
    [InlineData("reviewed")]
    [InlineData("verified-target")]
    [InlineData("off")]
    [InlineData("revoked")]
    [InlineData("other-owner")]
    public async Task The_next_writer_cannot_change_the_wrong_activity_by_mislabeling_a_correction(string mode)
    {
        const string anchor = "Nora Ford", actor = "Tina Morley";
        const string first = "Nora Ford's cousin Tina Morley weaves baskets.";
        string second = mode switch
        {
            "reported" => "Tina Morley reportedly restores clocks.",
            "supported" or "genuine-change" or "verified-target" => "Tina Morley restores clocks.",
            _ => "Tina Morley never restores clocks."
        };
        string third = mode == "genuine-change" ? "Tina Morley now restores pianos." :
            "Correction: Tina Morley restores pianos.";
        bool redirect = mode is "wrong-target" or "reviewed" or "verified-target" or "off";
        bool correct = mode == "supported";
        await SaveInitialMessages(first, second);
        static AI.ChatResponse Reply(params object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        var client = Substitute.For<AI.IChatClient>();
        bool showedFirst = false, showedSecond = false;
        int calls = 0;
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var text = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!text.Contains("STORED (live, most relevant):")) return Reply();
                if (++calls == 1) return Reply(ObserveName(anchor), ObserveName(actor),
                    ObserveFact($"{anchor} | cousin | {actor}", first), ObserveFact($"{actor} | weaves | baskets", first));
                if (calls == 2) return Reply(ObserveName(actor), ObserveFact($"{actor} | restores | clocks", second));
                string Find(string claim) => Regex.Match(text, @"(?m)^(F[0-9]+): " + Regex.Escape(claim)).Groups[1].Value;
                string initial = Find($"{actor} | weaves | baskets"), recent = Find($"{actor} | restores | clocks");
                showedFirst = initial.Length > 0;
                showedSecond = recent.Length > 0;
                if (mode is "revoked" or "other-owner") return Reply();
                return Reply(ObserveName(actor), new
                {
                    op = correct ? "correct" : "replace", id = redirect ? initial : recent,
                    kind = "fact", text = $"{actor} | restores | pianos", quote = third
                });
            });
        var directory = Substitute.For<IIdentityContextProvider>();
        directory.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(c =>
            c.Arg<ExtractedEntity>().Name != actor || mode == "reviewed" &&
                c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("turn-2")
            ? null : new IdentityHostEvidence
            {
                Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:48",
                    Values = new Dictionary<string, string> { ["employee"] = "48" } }],
                Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
            });
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
            (IReadOnlyDictionary<string, double>)call.Arg<MemoryUpdateRequest>().Pairs.ToDictionary(p => p.Key, _ => 1d));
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
                    o.Extraction.QualifyWriterReplacementsByRole = true;
                });
                s.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.Policies["PERSON"] = o.Policies["PERSON"] with { IdentityProperties = ["employee"] };
                });
            });
#pragma warning restore AMGATE001
        await using var write = host.CreateAsyncScope();
        var store = write.ServiceProvider.GetRequiredService<IFactRepository>();
        var stage = write.ServiceProvider.GetRequiredService<IExtractionStage>();
        var save = write.ServiceProvider.GetRequiredService<IPersistenceStage>();
        Task<ExtractionStageResult> Read(int turn, string text) => stage.ExtractAsync([InitialTurn(text) with
        {
            MessageId = $"turn-{turn}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(turn - 3)
        }], ExtractionTypes.All, turn == 3 && mode == "other-owner" ? MemoryScope.For("outside", false) : Scope);
        await save.PersistAsync(await Read(1, first), Scope.OwnerId);
        var original = (await store.FindByTripleAsync(actor, "weaves", "baskets", Scope))!;
        var person = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor));
        var returned = await Read(2, second);
        await save.PersistAsync(returned, Scope.OwnerId);
        if (mode == "reviewed")
        {
            var decision = returned.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
            decision.Status.Should().Be(IdentityDecisionKind.Pending);
            await write.ServiceProvider.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = decision.DecisionId, OperationId = "review", ExpectedVersion = 1,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = person.EntityId, Actor = "fixture:owner",
                Reason = "The owner identified the actor."
            }, Scope.OwnerId);
        }
        var later = (await store.FindByTripleAsync(actor, "restores", "clocks", Scope))!;
        if (mode == "revoked") await store.InvalidateAsync(later.FactId, Scope);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'})
            SET c.session_id='scenario'
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$text,
                conversation_id:c.id, session_id:c.session_id, timestamp:datetime()})
            """, new { text = third }));
        var update = await Read(3, third);
        calls.Should().Be(3);
        showedFirst.Should().Be(mode != "other-owner");
        showedSecond.Should().Be(mode is not ("other-owner" or "revoked"));
        if (mode is "revoked" or "other-owner") return;
        var operation = update.FilteredFacts.Should().ContainSingle().Which;
        operation.ReplacesId.Should().Be(redirect ? original.FactId : later.FactId);
        operation.ReplacementIsCorrection.Should().Be(correct);
        var result = await save.PersistAsync(update, Scope.OwnerId);
        using var checks = new FluentAssertions.Execution.AssertionScope();
        var initial = (await store.GetByIdAsync(original.FactId))!;
        var recent = (await store.GetByIdAsync(later.FactId))!;
        var winner = await store.FindByTripleAsync(actor, "restores", "pianos", Scope);
        winner.Should().NotBeNull();
        winner!.InvalidatedAtUtc.Should().BeNull();
        if (mode is not ("supported" or "genuine-change" or "off"))
            result.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
        initial.SourceMessageIds.Should().Equal("turn-1");
        recent.SourceMessageIds.Should().Equal("turn-2");
        (initial.InvalidatedAtUtc is not null).Should().Be(mode == "off");
        (recent.InvalidatedAtUtc is not null).Should().Be(mode is "supported" or "genuine-change");
        if (mode == "supported")
        {
            recent.InvalidatedReason.Should().Be("correction");
            recent.ValidUntil.Should().BeNull();
        }
        if (mode == "genuine-change")
        {
            recent.InvalidatedReason.Should().Be("change");
            recent.ValidUntil.Should().NotBeNull();
        }
    }
}
