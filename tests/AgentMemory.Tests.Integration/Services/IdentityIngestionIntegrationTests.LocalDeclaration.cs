using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Extraction.Llm;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    private ServiceProvider DeclarationWriterHost(Action invoked, bool enabled = true, bool observe = true,
        Action<IServiceCollection>? extra = null)
    {
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                invoked();
                return new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, """{"ops":[]}"""));
            });
        return Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, configure: services =>
        {
            services.Configure<IdentityResolutionOptions>(o => o.ObserveQuotedFamilyDeclarations = observe);
            services.Configure<LlmExtractionOptions>(o => o.MemoryWriterReadFamilyDeclarations = enabled);
            extra?.Invoke(services);
        });
    }

    [Theory]
    [InlineData("Amelia Ortiz is Rosa Baker's aunt.")]
    [InlineData("The aunt of Rosa Baker is Amelia Ortiz.")]
    public async Task Local_declaration_files_both_names_without_a_writer_completion(string text)
    {
        await SaveInitialMessages(text, "Rain tomorrow.");
        int calls = 0;
        await using var host = DeclarationWriterHost(() => calls++);
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var save = services.GetRequiredService<IPersistenceStage>();
        for (int i = 0; i < 2; i++)
        {
            var input = await stage.ExtractAsync([InitialTurn(text)], ExtractionTypes.All, Scope);
            var outcome = await save.PersistAsync(input, Scope.OwnerId);
            (outcome.EntityCount, outcome.FactCount).Should().Be((2, 1));
            var role = (await store.FindByTripleAsync("Rosa Baker", "aunt", "Amelia Ortiz", Scope))!;
            role.SourceMessageIds.Should().Equal("turn-1");
            var people = await store.GetPersonIdentitiesAsync(8, Scope);
            var anchor = people.Single(p => p.Surfaces.Contains(role.Subject)).EntityId;
            var holder = people.Single(p => p.Surfaces.Contains(role.Object)).EntityId;
            anchor.Should().NotBe(holder);
            foreach (var endpoint in new[] { anchor, holder })
                (await store.GetPersonDetailsAsync([endpoint], [], 8, Scope)).Should().ContainSingle(f => f.FactId == role.FactId);
            (await StoredDecisions()).Should().HaveCount(2);
            calls.Should().Be(0);
        }
    }

    private const string LocalStatement = "Amelia Ortiz is Rosa Baker's aunt.";

    [Theory]
    [InlineData(ExtractionInputMode.Unspecified)]
    [InlineData(ExtractionInputMode.ConversationTurn)]
    public async Task Local_declaration_reaches_public_ingestion_for_the_owner(ExtractionInputMode mode)
    {
        await SaveInitialMessages(LocalStatement, "Rain tomorrow.");
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
            "MATCH (m:Message {id:'source'}) SET m.session_id='elsewhere'"));
        int calls = 0;
        await using var host = DeclarationWriterHost(() => calls++);
        await using var work = host.CreateAsyncScope();
        var service = work.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = new ExtractionRequest
        {
            UserId = Scope.OwnerId, SessionId = "scenario", InputMode = mode, Messages = [InitialTurn(LocalStatement)]
        };
        var result = await service.ExtractAndPersistAsync(request);
        calls.Should().Be(0);
        result.Facts.Should().ContainSingle(f => f.Subject == "Rosa Baker" && f.Predicate == "aunt" && f.Object == "Amelia Ortiz");
        (await StoredDecisions()).Should().HaveCount(2);
    }

    [Fact]
    public async Task Local_declaration_retry_never_asks_an_identity_reader()
    {
        await SaveInitialMessages(LocalStatement, "Rain tomorrow.");
        var judge = Substitute.For<IIdentityAdjudicator>();
        int calls = 0;
        await using var host = DeclarationWriterHost(() => calls++, extra: services =>
        {
            services.AddSingleton(judge);
            services.Configure<IdentityResolutionOptions>(o => { o.DecideStoredFactEnds = true; o.MaxAdjudicationsPerIngestion = 3; });
        });
        await using var work = host.CreateAsyncScope();
        var stage = work.ServiceProvider.GetRequiredService<IExtractionStage>();
        var save = work.ServiceProvider.GetRequiredService<IPersistenceStage>();
        for (int i = 0; i < 2; i++)
        {
            var input = await stage.ExtractAsync([InitialTurn(LocalStatement)], ExtractionTypes.All, Scope);
            await judge.DidNotReceiveWithAnyArgs().GetDecisionAsync(default!, default);
            (await save.PersistAsync(input, Scope.OwnerId)).FactCount.Should().Be(1);
        }
        calls.Should().Be(0);
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("foreign")]
    [InlineData("tool")]
    [InlineData("alias")]
    [InlineData("rival")]
    [InlineData("known")]
    [InlineData("transfer")]
    [InlineData("dropped")]
    [InlineData("retry-edited")]
    [InlineData("retry-closed")]
    [InlineData("retry-rival")]
    [InlineData("retry-alias")]
    [InlineData("retry-changed")]
    [InlineData("retry-missing")]
    [InlineData("retry-binding")]
    public async Task Local_declaration_requires_all_fresh_evidence_or_an_intact_retry(string mode)
    {
        await SaveInitialMessages(LocalStatement, "Rain tomorrow.");
        int calls = 0;
        await using var host = DeclarationWriterHost(() => calls++);
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var stage = services.GetRequiredService<IExtractionStage>();
        var store = services.GetRequiredService<IFactRepository>();
        var save = services.GetRequiredService<IPersistenceStage>();
        var input = await stage.ExtractAsync([InitialTurn(LocalStatement)], ExtractionTypes.All, Scope);
        bool retry = mode.StartsWith("retry-", StringComparison.Ordinal);
        if (retry) (await save.PersistAsync(input, Scope.OwnerId)).FactCount.Should().Be(1);

        if (mode is "rival" or "retry-rival" or "known")
            await store.UpsertAsync(new Fact
            {
                FactId = "older", OwnerId = Scope.OwnerId, Subject = "Rosa Baker",
                Predicate = mode == "known" ? "aunt" : "auntie", Object = mode == "known" ? "Amelia Ortiz" : "Julie Reed",
                SourceMessageIds = ["source"], Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow
            });
        if (mode is "edited" or "retry-edited" or "foreign" or "tool" or "alias" or "retry-alias" or "retry-binding")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mode switch
            {
                "foreign" => """
                    MATCH (m:Message {id:'turn-1'})
                    CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                    """,
                "tool" => "MATCH (m:Message {id:'turn-1'}) SET m.tool_call_ids=['call']",
                "alias" or "retry-alias" => """
                    CREATE (:Entity {id:'other',type:'ORGANIZATION',owner_id:$owner,
                        name:'Music Hall',aliases:['AMÉLIA ORTIZ'],confidence:1.0,created_at:datetime()})
                    """,
                "retry-binding" => """
                    MATCH (s:IdentityFactBinding {identity_fact_role:'Subject'}) SET s.identity_decision_id='changed'
                    """,
                _ => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'"
            }, new { owner = Scope.OwnerId }));
        if (mode == "dropped") input = input with { FamilyIntroduction = null };
        if (mode == "retry-closed")
        {
            var original = await store.FindByTripleAsync("Rosa Baker", "aunt", "Amelia Ortiz", Scope);
            (await store.InvalidateAsync(original!.FactId, Scope)).Should().BeTrue();
        }
        if (mode == "retry-changed")
        {
            var changed = input.RawFacts.Single() with { Predicate = "niece" };
            input = input with { RawFacts = [changed], FilteredFacts = [changed] };
        }
        if (mode == "retry-missing") input = input with { RawFacts = [], FilteredFacts = [], FamilyIntroduction = null };
        Func<Task> storeAgain = () => save.PersistAsync(input, mode == "transfer" ? "elsewhere" : Scope.OwnerId);
        await storeAgain.Should().ThrowAsync<MemoryIngestionException>();
        calls.Should().Be(0);
        (await StoredDecisions()).Should().HaveCount(retry ? 2 : 0);
        (await store.GetPersonIdentitiesAsync(8, Scope)).Should().HaveCount(retry ? 2 : 0);
        (await Count("(:Fact)")).Should().Be((retry ? 1 : 0) + (mode is "known" or "rival" or "retry-rival" ? 1 : 0));
        if (mode == "known") (await store.GetByIdAsync("older"))!.SourceMessageIds.Should().Equal("source");
    }

    [Theory]
    [InlineData("off")]
    [InlineData("identity-off")]
    [InlineData("capture-off")]
    [InlineData("partial")]
    [InlineData("context")]
    [InlineData("tool")]
    [InlineData("custom")]
    [InlineData("shared")]
    [InlineData("other-speaker")]
    [InlineData("denial")]
    [InlineData("uncertain")]
    [InlineData("event-off")]
    [InlineData("supplied")]
    public async Task Local_declaration_respects_writer_selection_and_unsupported_turns(string mode)
    {
        int calls = 0, customCalls = 0;
        var custom = Substitute.For<IMemoryWriter>();
        custom.IsEnabled.Returns(true);
        custom.WriteAsync(Arg.Any<MemoryWriteRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            customCalls++;
            return new UnifiedExtractionResult();
        });
        await using var host = DeclarationWriterHost(() => calls++, mode != "off", mode != "capture-off", services =>
        {
            if (mode == "custom") services.Insert(0, ServiceDescriptor.Singleton(custom));
            if (mode == "identity-off") services.Configure<IdentityResolutionOptions>(o => o.Enabled = false);
            if (mode == "event-off") services.Configure<LlmExtractionOptions>(o => o.MemoryWriterEventIdentities = false);
        });
        await using var work = host.CreateAsyncScope();
        var stage = work.ServiceProvider.GetRequiredService<IExtractionStage>();
        var target = InitialTurn(mode switch
        {
            "denial" => "Amelia Ortiz is not Rosa Baker's aunt.",
            "uncertain" => "Perhaps Amelia Ortiz is Rosa Baker's aunt.",
            _ => LocalStatement
        });
        if (mode == "tool") target = target with { ToolCallIds = ["tool"] };
        var other = InitialTurn("A reply.") with { MessageId = "other", Role = "assistant" };
        var input = mode switch
        {
            "context" => await stage.ExtractWithContextAsync(new ExtractionWindow { Targets = [target], Context = [other] },
                ExtractionTypes.All, Scope),
            "supplied" => await stage.ProcessUnifiedAsync([target], new UnifiedExtractionResult(), ExtractionTypes.All, Scope),
            _ => await stage.ExtractAsync(mode == "other-speaker" ? [target, other] : [target],
                mode == "partial" ? ExtractionTypes.Facts : ExtractionTypes.All,
                mode == "shared" ? AgentMemory.Core.Services.SharedScopes.SharedOnly : Scope)
        };
        input.LocalDeclaration.Should().BeNull();
        input.RawFacts.Should().BeEmpty();
        customCalls.Should().Be(mode == "custom" ? 1 : 0);
        calls.Should().Be(mode is "custom" or "supplied" ? 0 : 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Local_declaration_cannot_replace_import_extraction_or_a_disabled_writer(bool import)
    {
        int calls = 0, extractions = 0;
        var extractor = Substitute.For<IUnifiedMemoryExtractor>();
        extractor.IsEnabled.Returns(true);
        extractor.ExtractAsync(Arg.Any<IReadOnlyList<Message>>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            extractions++;
            return new UnifiedExtractionResult();
        });
        await using var host = DeclarationWriterHost(() => calls++, extra: services =>
        {
            services.Insert(0, ServiceDescriptor.Singleton(extractor));
            services.Configure<LlmExtractionOptions>(o => o.UseMemoryWriter = import);
        });
        await using var work = host.CreateAsyncScope();
        var input = await work.ServiceProvider.GetRequiredService<IExtractionStage>().ExtractForInputAsync(
            ExtractionWindow.ForTargets([InitialTurn(LocalStatement)]),
            import ? ExtractionInputMode.Import : ExtractionInputMode.Unspecified, ExtractionTypes.All, Scope);
        input.LocalDeclaration.Should().BeNull();
        input.RawFacts.Should().BeEmpty();
        extractions.Should().Be(1);
        calls.Should().Be(0);
    }
}
