using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// The default judged path for a writer's correction of a stored fact: the judge's verdict decides whether the cited
/// fact closes. The default does not compare the identity of the correction's subject with the prior fact's, so a
/// directory proof of a different person still closes it; this pins that default until a measured change replaces it.
/// KEYED-CLOSE (<see cref="ExtractionOptions.HostKeyedClosings"/>, opt-in): with the switch on, the directory's proof of a
/// different person keeps the cited fact live and the judge is not asked; the same person and a declined pair are unchanged.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("same", true, false)]
    [InlineData("different", true, false)]
    [InlineData("declined", false, false)]
    [InlineData("same", true, true)]
    [InlineData("different", false, true)]
    [InlineData("declined", false, true)]
    public async Task A_judged_writer_correction_closes_the_cited_fact_on_the_default_path(string mode, bool closes, bool keyed)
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
                    new { op = change ? "correct" : "add", id = change ? "F1" : null,
                        kind = "fact", text = $"Emil Strand | maintains | {value}", quote = text }
                }
            })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Answer(first, "windmills", false), Answer(later, "beacons", true), Answer(later, "beacons", true));
        var authority = Substitute.For<IIdentityContextProvider>();
        static IdentityHostEvidence Proof(string key) => new()
        {
            Keys = [new() { Namespace = "staff", Authority = "directory", SourceId = "staff:" + key,
                Values = new Dictionary<string, string> { ["employee"] = key } }],
            Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
        };
        authority.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
                Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("initial") || mode != "different"
                ? Proof("A") : Proof("B"));
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        judge.IsEnabled.Returns(true);
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(c => (IReadOnlyDictionary<string, double>)c.Arg<MemoryUpdateRequest>().Pairs
                .ToDictionary(pair => pair.Key, _ => mode == "declined" ? 0d : 1d));
        await using var host = Host(hostContext: authority, conversationalPolicies: true, writerClient: client, configure: services =>
        {
            services.AddSingleton(judge);
            services.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
            // Core builds the stage's options from MemoryOptions.Extraction (RVW-TEST-IDENTITY-HOST-OPTIONS).
            if (keyed) services.Configure<MemoryOptions>(o => o.Extraction.HostKeyedClosings = true);
        });
        async Task<IdentityDecision> Say(string key, string words, string? target)
        {
            await using var unit = host.CreateAsyncScope();
            var services = unit.ServiceProvider;
            var history = services.GetRequiredService<IShortTermMemoryService>();
            if (key == "initial") await history.AddConversationAsync("team", "team", Scope.OwnerId!);
            var turn = await history.AddMessageAsync(new Message
            {
                MessageId = key, ConversationId = "team", SessionId = "team", Role = "user",
                Content = words, TimestampUtc = DateTimeOffset.UtcNow
            });
            var input = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            input.WriterFallbackReason.Should().BeNull();
            input.FilteredFacts.Should().ContainSingle().Which.ReplacesId.Should().Be(target);
            var plan = input.IdentityPlans.Single().Decision;
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
            return (await services.GetRequiredService<IIdentityDecisionRepository>().GetAsync(plan.DecisionId, Scope.OwnerId))!;
        }

        await using var view = host.CreateAsyncScope();
        var facts = view.ServiceProvider.GetRequiredService<IFactRepository>();
        var original = await Say("initial", first, null);
        var prior = await facts.FindByTripleAsync("Emil Strand", "maintains", "windmills", Scope);
        prior.Should().NotBeNull();
        var update = await Say("latest", later, prior!.FactId);
        // KEYED-CLOSE: a pair the host's keys already part is not put to the judge.
        await judge.Received(keyed && mode == "different" ? 0 : 1).JudgeAsync(Arg.Is<MemoryUpdateRequest>(q => q.Named && q.Pairs.Count == 1),
            Arg.Any<CancellationToken>());
#pragma warning restore AMGATE001
        var originalId = original.ConfirmedEntityId ?? original.Observation.EntityId;
        if (mode == "different")
        {
            update.Status.Should().Be(IdentityDecisionKind.New);
            update.Observation.EntityId.Should().NotBe(originalId);
        }
        else update.ConfirmedEntityId.Should().Be(originalId);
        var current = await facts.FindByTripleAsync("Emil Strand", "maintains", "beacons", Scope);
        current.Should().NotBeNull();
        current!.InvalidatedAtUtc.Should().BeNull();
        var saved = await facts.GetByIdAsync(prior.FactId);
        (saved!.InvalidatedAtUtc is not null).Should().Be(closes);
    }
}
