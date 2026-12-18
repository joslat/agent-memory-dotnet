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
    [InlineData("denied")]
    [InlineData("question")]
    [InlineData("report")]
    [InlineData("retracted")]
    [InlineData("mixed")]
    [InlineData("positive")]
    [InlineData("writer-off")]
    [InlineData("guard-off")]
    [InlineData("observation-off")]
    [InlineData("denied", "Lena Rose", "Leon Banks-Hall")]
    [InlineData("denied", "Lena O'Neil", "Leon Banks")]
    [InlineData("denied", "Lena Rose", "Leon D’Arcy")]
    [InlineData("denied", "Lena-Marie Rose", "Leon Banks")]
    [InlineData("positive", "Lena-Marie Rose", "Leon O’Keefe")]
    [InlineData("other-fact", "Lena Rose", "Leon D’Arcy")]
    [InlineData("other-fact", "Jean-Luc Stuart", "Leon Banks")]
    [InlineData("guard-off", "Lena O'Neil", "Leon Banks-Hall")]
    public async Task Local_declaration_requires_a_supported_confirmation_before_reinforcement(string mode,
        string source = "Lena Rose", string holder = "Leon Banks")
    {
        string assertion = $"{holder} is {source}'s uncle.";
        string turn = mode switch
        {
            "positive" => assertion + " I have no pets.",
            "other-fact" => assertion + $" {holder} is not {source}’Owens's uncle.",
            "question" => $"Is {holder} {source}'s uncle?",
            "report" => "I heard that " + assertion,
            "retracted" => assertion + " I retract that.",
            "mixed" => $"{holder} is not {source}'s uncle. The studio overlooks gardens.",
            _ => $"{holder} is not {source}'s uncle."
        };
        await SaveInitialMessages(turn, "Rain tomorrow.");
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                var triple = System.Text.RegularExpressions.Regex.Escape($"{source} | uncle | {holder}");
                var match = System.Text.RegularExpressions.Regex.Match(context, @"(?m)^(F[0-9]+): " + triple);
                List<object> ops = [new { op = "confirm", id = match.Groups[1].Value, kind = "fact", text = "", quote = holder }];
                if (mode == "mixed") ops.Add(ObserveFact("studio | overlooks | gardens", "The studio overlooks gardens."));
                return new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant,
                    System.Text.Json.JsonSerializer.Serialize(new { ops })));
            });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, configure: s =>
        {
            s.Configure<IdentityResolutionOptions>(o =>
            {
                o.ObserveQuotedFamilyDeclarations = mode != "observation-off";
                o.DeferUncertainPersonReferences = mode != "guard-off";
            });
            s.Configure<LlmExtractionOptions>(o => o.MemoryWriterReadFamilyDeclarations = mode != "writer-off");
            s.Configure<MemoryOptions>(o => o.ConfidenceReinforcementAlpha = 0.1);
        });
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        await store.UpsertAsync(new Fact
        {
            FactId = "former", OwnerId = Scope.OwnerId, Subject = source, Predicate = "uncle", Object = holder,
            SourceMessageIds = ["source"], Confidence = 0.75, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0, 0, 0]
        });
        var input = await services.GetRequiredService<IExtractionStage>()
            .ExtractAsync([InitialTurn(turn)], ExtractionTypes.All, Scope);
        input.ConfirmedFactIds.Should().Equal("former");
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        var old = (await store.GetByIdAsync("former"))!;
        bool reinforce = mode is "positive" or "other-fact" or "writer-off" or "guard-off" or "observation-off";
        old.InvalidatedAtUtc.Should().BeNull();
        old.ValidUntil.Should().BeNull();
        old.Confidence.Should().BeApproximately(reinforce ? 0.85 : 0.75, 1e-8);
        (await Count(reinforce ? "(:Fact {id:'former', mention_count:2})" : "(:Fact {id:'former', mention_count:1})"))
            .Should().Be(1);
        if (mode == "mixed") (await store.FindByTripleAsync("studio", "overlooks", "gardens", Scope)).Should().NotBeNull();
    }

    [Theory]
    [InlineData("correct")]
    [InlineData("replace")]
    public async Task Local_declaration_does_not_retire_a_fact_on_a_denied_replacement(string operation)
    {
        const string turn = "Correction: Leon Banks is not Lena Rose's uncle.";
        await SaveInitialMessages(turn, "Rain tomorrow.");
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                var match = System.Text.RegularExpressions.Regex.Match(context, @"(?m)^(F[0-9]+): Lena Rose \| uncle \| Max Drake");
                var ops = new[] { new { op = operation, id = match.Groups[1].Value, kind = "fact",
                    text = "Lena Rose | uncle | Leon Banks", quote = "Leon Banks" } };
                return new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant,
                    System.Text.Json.JsonSerializer.Serialize(new { ops })));
            });
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, configure: s =>
        {
            s.Configure<IdentityResolutionOptions>(o =>
            {
                o.ObserveQuotedFamilyDeclarations = true;
                o.DeferUncertainPersonReferences = true;
            });
            s.Configure<LlmExtractionOptions>(o => o.MemoryWriterReadFamilyDeclarations = true);
        });
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        await store.UpsertAsync(new Fact
        {
            FactId = "former", OwnerId = Scope.OwnerId, Subject = "Lena Rose", Predicate = "uncle", Object = "Max Drake",
            SourceMessageIds = ["source"], Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow, Embedding = [1, 0, 0, 0]
        });
        var input = await services.GetRequiredService<IExtractionStage>()
            .ExtractAsync([InitialTurn(turn)], ExtractionTypes.All, Scope);
        var proposal = input.RawFacts.Should().ContainSingle().Which;
        proposal.ReplacesId.Should().Be("former");
        proposal.ReplacementIsCorrection.Should().Be(operation == "correct");
        input.FilteredFacts.Should().BeEmpty();
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        var old = (await store.GetByIdAsync("former"))!;
        old.InvalidatedAtUtc.Should().BeNull();
        old.ValidUntil.Should().BeNull();
        (await store.FindByTripleAsync("Lena Rose", "uncle", "Leon Banks", Scope)).Should().BeNull();
    }

    [Theory]
    [InlineData("denial")]
    [InlineData("question")]
    [InlineData("partial")]
    [InlineData("tentative")]
    [InlineData("condition")]
    [InlineData("reported")]
    [InlineData("different")]
    [InlineData("retract")]
    [InlineData("quoted")]
    [InlineData("unrelated")]
    [InlineData("name", "May Stone", "Ravi Said")]
    [InlineData("writer-off")]
    [InlineData("guard-off")]
    [InlineData("observation-off")]
    [InlineData("denial", "Lena Rose", "Leon Banks-Hall")]
    [InlineData("denial", "Lena O'Neil", "Leon Banks")]
    [InlineData("denial", "Lena Rose", "Leon D’Arcy")]
    [InlineData("denial", "Lena-Marie Rose", "Leon Banks")]
    [InlineData("name", "May Rose-Hall", "Ravi D’Said")]
    [InlineData("other-fact", "Lena Rose", "Leon D’Arcy")]
    [InlineData("other-fact", "Jean-Luc Stuart", "Leon Banks")]
    [InlineData("guard-off", "Lena O'Neil", "Leon Banks-Hall")]
    public async Task Local_declaration_checks_the_fallback_writer_before_filing(string mode,
        string source = "Lena Rose", string holder = "Leon Banks")
    {
        string assertion = $"{holder} is {source}'s uncle";
        string text = mode switch
        {
            "question" => $"Is {holder} {source}'s uncle?",
            "tentative" => $"{holder} may be {source}'s uncle.",
            "condition" => $"If {assertion}, let us know.",
            "reported" => $"I heard that {assertion}.",
            "different" => $"Ivan Yang is {source}'s uncle, not {holder}.",
            "retract" => $"{assertion}. I retract that.",
            "quoted" => $"The example says “{assertion}.”",
            "name" or "unrelated" => assertion + ". I have no pets.",
            "other-fact" => assertion + $". {holder} is not {source}'Owens's uncle.",
            _ => $"{holder} is not {source}'s uncle."
        };
        const string other = "The studio overlooks gardens.";
        string turn = $"{text} {other}";
        await SaveInitialMessages(turn, "Rain tomorrow.");
        object[] ops = [ObserveName(source), ObserveName(holder),
            ObserveFact($"{source} | uncle | {holder}", mode == "partial" ? holder : text),
            ObserveFact("studio | overlooks | gardens", other)];
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant,
                System.Text.Json.JsonSerializer.Serialize(new { ops }))));
        await using var host = Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true, configure: s =>
        {
            s.Configure<IdentityResolutionOptions>(o =>
            {
                o.ObserveQuotedFamilyDeclarations = mode != "observation-off";
                o.DeferUncertainPersonReferences = mode != "guard-off";
            });
            s.Configure<LlmExtractionOptions>(o => o.MemoryWriterReadFamilyDeclarations = mode != "writer-off");
        });
        await using var work = host.CreateAsyncScope();
        var services = work.ServiceProvider;
        var input = await services.GetRequiredService<IExtractionStage>()
            .ExtractAsync([InitialTurn(turn)], ExtractionTypes.All, Scope);
        bool veto = mode is not ("name" or "unrelated" or "other-fact" or "writer-off" or "guard-off" or "observation-off");
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(input, Scope.OwnerId);
        var store = services.GetRequiredService<IFactRepository>();
        ((await store.FindByTripleAsync(source, "uncle", holder, Scope)) is null).Should().Be(veto);
        input.RawFacts.Should().HaveCount(2);
        input.FilteredFacts.Should().HaveCount(veto ? 1 : 2);
        input.Outcomes.Count(o => o.Kind == MemoryItemKind.Fact && o.Stage == IngestionStage.Validation &&
            o.Status == IngestionItemStatus.Skipped && o.ErrorCode == MemoryErrorCodes.FactValidationFailed)
            .Should().Be(veto ? 1 : 0);
        (await store.FindByTripleAsync("studio", "overlooks", "gardens", Scope)).Should().NotBeNull();
        (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-1"))!.Content.Should().Be(turn);
    }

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
