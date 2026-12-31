using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// KEYED-RECALL (<see cref="RecallRequest.AskedIdentity"/>): two people the directory keys apart (employee A and B) are
/// both called Emil Strand, and both facts stay live (KEYED-CLOSE). A recall that names the asked one by key leaves the
/// other one's fact out; a recall with no key, or with a key in another namespace, recalls both, exactly as before.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("A", "windmills", null)]
    [InlineData("B", "beacons", null)]
    [InlineData(null, "windmills", "beacons")]
    [InlineData("club", "windmills", "beacons")]
    public async Task A_recall_keyed_to_one_person_leaves_out_the_namesake_the_host_keys_apart(string? asked, string expected, string? alsoExpected)
    {
        var client = Substitute.For<AI.IChatClient>();
        AI.ChatResponse Answer(string text, string value) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new
            {
                ops = new object[]
                {
                    new { op = "add", kind = "entity", text = "Emil Strand (PERSON)", quote = "Emil Strand" },
                    new { op = "add", kind = "fact", text = $"Emil Strand | maintains | {value}", quote = text }
                }
            })));
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Answer("Emil Strand maintains windmills.", "windmills"), Answer("Emil Strand maintains beacons.", "beacons"));
        static VerifiedIdentityKey Key(string employee, string space = "staff") => new()
        {
            Namespace = space, Authority = "directory", SourceId = space + ":" + employee,
            Values = new Dictionary<string, string> { ["employee"] = employee }
        };
        var authority = Substitute.For<IIdentityContextProvider>();
        authority.GetContextAsync(Arg.Any<ExtractedEntity>(), Arg.Any<EntityIdentityResolutionContext>(),
                Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(c => new IdentityHostEvidence
            {
                Keys = [Key(c.Arg<EntityIdentityResolutionContext>().SourceMessageIds.Contains("first") ? "A" : "B")],
                Kind = new() { Kind = IdentitySubjectKind.Reference, Authority = "directory", SourceId = "roster" }
            });
        await using var host = Host(hostContext: authority, conversationalPolicies: true, writerClient: client, configure: services =>
        {
            services.Configure<IdentityResolutionOptions>(o => o.Policies["PERSON"] =
                o.Policies["PERSON"] with { IdentityProperties = ["employee"] });
            services.Configure<MemoryOptions>(o => o.Extraction.HostKeyedClosings = true);
        });
        async Task Say(string key, string words)
        {
            await using var unit = host.CreateAsyncScope();
            var services = unit.ServiceProvider;
            var history = services.GetRequiredService<IShortTermMemoryService>();
            if (key == "first") await history.AddConversationAsync("team", "team", Scope.OwnerId!);
            var turn = await history.AddMessageAsync(new Message
            {
                MessageId = key, ConversationId = "team", SessionId = "team", Role = "user",
                Content = words, TimestampUtc = DateTimeOffset.UtcNow
            });
            var input = await services.GetRequiredService<IExtractionStage>().ExtractAsync([turn], ExtractionTypes.All, Scope);
            await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        }
        await Say("first", "Emil Strand maintains windmills.");
        await Say("second", "Emil Strand maintains beacons.");

        await using var reader = host.CreateAsyncScope();
        var context = await reader.ServiceProvider.GetRequiredService<IMemoryContextAssembler>().AssembleContextAsync(new RecallRequest
        {
            SessionId = "recall", UserId = "pablito", Query = "What does Emil Strand maintain?",
            Options = RecallOptions.Default with { MaxFacts = 20 },
            AskedIdentity = asked is null ? null
                : new RecallIdentityHint { Keys = [asked == "club" ? Key("A", "club") : Key(asked)] },
        });
        var recalled = context.RelevantFacts.Items.Where(f => f.Subject == "Emil Strand").Select(f => f.Object).ToList();
        recalled.Should().Contain(expected);
        if (alsoExpected is null) recalled.Should().ContainSingle();
        else recalled.Should().Contain(alsoExpected);
    }
}
