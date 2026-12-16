using System.Diagnostics;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Services;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Services;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class WithdrawnStatementIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host(INeo4jTransactionRunner? runner = null, IShortTermMemoryService? history = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(runner ?? fixture.TransactionRunner);
        services.AddSingleton(Substitute.For<IEmbeddingOrchestrator>());
        services.AddAgentMemoryCore(_ => { });
        services.AddNeo4jAgentMemory(o =>
        {
            o.Uri = "bolt://unused.test:7687";
            o.Username = "unused";
            o.Password = "unused";
        });
        if (history is not null) services.AddSingleton(history);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_slow_read_honors_the_caller_and_the_remaining_budget(bool cancel)
    {
        var runner = Substitute.For<INeo4jTransactionRunner>();
        var stalled = new TaskCompletionSource<IReadOnlyList<WithdrawnStatement>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.ReadAsync(Arg.Any<Func<global::Neo4j.Driver.IAsyncQueryRunner, Task<IReadOnlyList<WithdrawnStatement>>>>(),
                Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>())
            .Returns(call => { started.TrySetResult(call.Arg<TimeSpan>()); return stalled.Task; });
        var history = Substitute.For<IShortTermMemoryService>();
        var message = new Message
        {
            MessageId = "one", ConversationId = "talk", SessionId = "visit", Role = "user",
            Content = "The gate is open.", TimestampUtc = DateTimeOffset.UtcNow
        };
        history.GetRecentMessagesAsync("visit", Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([message]));
        await using var host = Host(runner, history);
        await using var unit = host.CreateAsyncScope();
        var reader = unit.ServiceProvider.GetRequiredService<IMemoryService>();
        var budget = cancel ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(500);
        var request = new RecallRequest
        {
            UserId = "local", SessionId = "visit", Query = "Which gate?", QueryEmbedding = [],
            Options = new RecallOptions
            {
                Scope = MemoryScope.For("local", false), MaxRecentMessages = 1, MaxRelevantMessages = 0,
                MaxFacts = 0, MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0, LatencyBudget = budget,
                ValidTime = ValidTimeMode.Current, OmitWithdrawnStatements = true
            }
        };
        using var caller = new CancellationTokenSource();
        var read = reader.RecallAsync(request, caller.Token);
        try
        {
            var limit = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            limit.Should().BePositive().And.BeLessThanOrEqualTo(budget);
            if (cancel)
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(3)));
            }
            else
            {
                var result = await read.WaitAsync(TimeSpan.FromSeconds(3));
                result.Context.RecentMessages.Items.Single().Should().BeSameAs(message);
            }
        }
        finally
        {
            stalled.TrySetResult([]);
        }
    }

    [Theory]
    [InlineData("relative", "Cara Hill's mentor is Indra Shaw […]")]
    [InlineData("overlap", "Cara Hill's mentor is Indra Shaw […]")]
    [InlineData("overlap-apposition", "Cara Hill’s mentor, Indra Shaw […]")]
    [InlineData("overlap-drift", null)]
    [InlineData("overlap-wrong-actor", null)]
    [InlineData("named", "Cara Hill has a mentor named Indra Shaw […]")]
    [InlineData("coordination", "Indra Shaw is Cara Hill’s mentor […]")]
    [InlineData("of", "Indra Shaw is the mentor of Cara Hill […]")]
    [InlineData("appositive", "Indra Shaw, Cara Hill's mentor […]")]
    [InlineData("two-sentences", "Indra Shaw is the mentor of Cara Hill.\n[…]")]
    [InlineData("two-sentences-inverse", "[…]  Cara Hill's mentor is Indra Shaw.")]
    [InlineData("remove-role", "[…]\nIndra Shaw repairs radios.")]
    [InlineData("remove-role-inverse", "Indra Shaw repairs radios.  […]")]
    [InlineData("remove-role-wrong-direction", null)]
    [InlineData("remove-role-dependent", null)]
    [InlineData("wrong-actor", null)]
    [InlineData("switched", null)]
    [InlineData("role-owner", null)]
    [InlineData("role-type", null)]
    [InlineData("role-target", null)]
    [InlineData("role-source", null)]
    [InlineData("role-withdrawn", null)]
    [InlineData("foreign-role", null)]
    [InlineData("partial", null)]
    [InlineData("role-offset", null)]
    [InlineData("future-role", null)]
    [InlineData("extra", null)]
    [InlineData("dependent-description", null)]
    public async Task Withdrawing_one_claim_preserves_the_other_named_claim(string mode, string? excerpt)
    {
        await using var host = Host();
        await using var unit = host.CreateAsyncScope();
        var services = unit.ServiceProvider;
        services.GetRequiredService<IWritableMemoryOwnerContext>().UserId = "local";
        var scope = MemoryScope.For("local", false);
        var messages = services.GetRequiredService<IMessageRepository>();
        var facts = services.GetRequiredService<IFactRepository>();
        var reader = services.GetRequiredService<IMemoryService>();
        var created = DateTimeOffset.UtcNow.AddMinutes(-20);
        var original = mode switch
        {
            "named" => "Cara Hill has a mentor named Indra Shaw who repairs radios.",
            "overlap-apposition" => "Cara Hill’s mentor, Indra Shaw, repairs radios.",
            "overlap-wrong-actor" => "Cara Hill's mentor is Indra Shaw, but Noah Wells repairs radios.",
            "coordination" => "Indra Shaw is Cara Hill’s mentor and repairs radios.",
            "of" => "Indra Shaw is the mentor of Cara Hill and repairs radios.",
            "appositive" => "Indra Shaw, Cara Hill's mentor, repairs radios.",
            "two-sentences" or "remove-role" => "Indra Shaw is the mentor of Cara Hill.\nIndra Shaw repairs radios.",
            "two-sentences-inverse" or "remove-role-inverse" => "Indra Shaw repairs radios.  Cara Hill's mentor is Indra Shaw.",
            "remove-role-wrong-direction" => "Indra Shaw's mentor is Cara Hill. Indra Shaw repairs radios.",
            "remove-role-dependent" => "Cara Hill's mentor is Indra Shaw. The mentor repairs radios.",
            "wrong-actor" => "Indra Shaw is the mentor of Cara Hill, who repairs radios.",
            "switched" => "Indra Shaw is Cara Hill's mentor and Noah Wells repairs radios.",
            "extra" => "Cara Hill's mentor is Indra Shaw, who repairs radios. This is false.",
            "dependent-description" => "Indra Shaw mentors Noah Wells. The apprentice repairs radios.",
            _ => "Cara Hill's mentor is Indra Shaw, who repairs radios."
        };
        var source = await messages.AddAsync(new Message
        {
            MessageId = "first", SessionId = "visit", ConversationId = "talk", Content = original,
            Role = "user", TimestampUtc = created, Embedding = [1, 0, 0, 0]
        });
        Dictionary<string, object> Offsets(bool partial) => new()
        {
            ["source_quote_start"] = partial ? 2 : 0, ["source_quote_end"] = original.Length
        };
        bool dependent = mode == "dependent-description";
        bool overlap = mode.StartsWith("overlap", StringComparison.Ordinal);
        int pivot = original.IndexOf("Indra Shaw", StringComparison.Ordinal);
        var actionOffsets = Offsets(mode == "partial");
        var roleOffsets = Offsets(mode == "role-offset");
        if (overlap)
        {
            actionOffsets["source_quote_start"] = pivot;
            roleOffsets["source_quote_end"] = pivot + "Indra Shaw".Length + (mode == "overlap-drift" ? 1 : 0);
        }
        var prior = await facts.UpsertAsync(new Fact
        {
            FactId = "old", OwnerId = "local", Subject = "Indra Shaw", Predicate = dependent ? "mentors" : "repairs",
            Object = dependent ? "Noah Wells" : "radios", Confidence = 1, CreatedAtUtc = created,
            Metadata = dependent ? new Dictionary<string, object>() : actionOffsets,
            SourceMessageIds = [source.MessageId], Embedding = [1, 0, 0, 0]
        });
        var kept = await facts.UpsertAsync(prior with
        {
            FactId = "live", Subject = dependent ? "The apprentice" : mode == "role-owner" ? "Noah Wells" : "Cara Hill",
            Predicate = dependent ? "repairs" : mode == "role-type" ? "cousin" : "mentor",
            Object = dependent ? "radios" : mode == "role-target" ? "Noah Wells" : "Indra Shaw",
            OwnerId = mode == "foreign-role" ? "elsewhere" : "local",
            ValidFrom = mode == "future-role" ? created.AddDays(1) : null,
            Metadata = dependent ? new Dictionary<string, object>() : roleOffsets
        });
        if (mode == "role-source") await facts.UpsertAsync(kept with { SourceMessageIds = ["another"] });
        if (mode == "role-withdrawn") (await facts.InvalidateAsync(kept.FactId, scope)).Should().BeTrue();
        bool removeRole = mode.StartsWith("remove-role", StringComparison.Ordinal);
        if (removeRole) (prior, kept) = (kept, prior);
        (await facts.InvalidateAsync(prior.FactId, scope)).Should().BeTrue();
        var request = new RecallRequest
        {
            UserId = "local", SessionId = "visit", Query = "Who is Cara Hill's mentor?", QueryEmbedding = [1, 0, 0, 0],
            Options = new RecallOptions
            {
                Scope = scope, MaxRecentMessages = 3, MaxRelevantMessages = 3, MaxFacts = 2,
                MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0, ValidTime = ValidTimeMode.Current
            }
        };
        var before = await reader.RecallAsync(request);
        var enabled = request with { Options = request.Options with { OmitWithdrawnStatements = true } };
        var after = await reader.RecallAsync(enabled);
        foreach (var list in new[] { before.Context.RecentMessages, before.Context.RelevantMessages })
            list.Items.Single().Content.Should().Be(original);
        foreach (var list in new[] { after.Context.RecentMessages, after.Context.RelevantMessages })
            list.Items.Single().Content.Should().Be(excerpt ?? original);
        after.Context.RelevantFacts.Items.Select(f => f.FactId).Should()
            .Equal(before.Context.RelevantFacts.Items.Select(f => f.FactId)).And.NotContain(prior.FactId);
        if (excerpt is not null)
        {
            after.Context.RelevantFacts.Items.Single().FactId.Should().Be(kept.FactId);
            MemoryContextFormatter.FormatRecallResult(after).Should().Contain(excerpt).And.NotContain(removeRole ? "mentor" : "radios");
        }
        (await messages.GetByIdAsync(source.MessageId))!.Content.Should().Be(original);
        var historic = await reader.RecallAsOfAsync(enabled, created.AddMinutes(1));
        historic.Context.RecentMessages.Items.Single().Content.Should().Be(original);
    }

    [Theory]
    [InlineData("literal", true)]
    [InlineData("role", true)]
    [InlineData("role-after", true)]
    [InlineData("offsets", true)]
    [InlineData("repeated", false)]
    [InlineData("quote", false)]
    [InlineData("dependent", false)]
    [InlineData("stale-source", false)]
    [InlineData("two-sources", false)]
    [InlineData("wrong-offset", false)]
    [InlineData("normalized", false)]
    [InlineData("three-claims", false)]
    [InlineData("overlap", false)]
    [InlineData("historical", false)]
    public async Task Only_a_distinct_supported_sentence_can_survive_a_neighbouring_withdrawal(string mode, bool elide)
    {
        await using var host = Host();
        await using var unit = host.CreateAsyncScope();
        var services = unit.ServiceProvider;
        services.GetRequiredService<IWritableMemoryOwnerContext>().UserId = "local";
        var scope = MemoryScope.For("local", false);
        var messages = services.GetRequiredService<IMessageRepository>();
        var facts = services.GetRequiredService<IFactRepository>();
        var reader = services.GetRequiredService<IMemoryService>();
        var created = DateTimeOffset.UtcNow.AddMinutes(-20);
        const string withdrawn = "Indra Shaw repairs radios.";
        var (subject, predicate, obj, kept) = mode switch
        {
            "literal" => ("Noah Wells", "collects", "maps", "Noah Wells collects maps."),
            "dependent" => ("Noah Wells", "collects", "them", "Noah Wells collects them."),
            "overlap" => ("Indra", "Shaw repairs", "radios", "The next train leaves early."),
            "role-after" => ("Cara Hill", "mentor", "Indra Shaw", "Cara Hill’s mentor is Indra Shaw."),
            "quote" => ("Cara Hill", "mentor", "Indra Shaw", "\"Cara Hill's mentor is Indra Shaw.\""),
            _ => ("Cara Hill", "mentor", "Indra Shaw", "Cara Hill's mentor is Indra Shaw.")
        };
        bool last = mode is "role-after" or "dependent";
        var text = last ? withdrawn + "  " + kept : kept + "\n" + withdrawn;
        if (mode == "repeated") text += " " + kept;
        var source = await messages.AddAsync(new Message
        {
            MessageId = "first", SessionId = "visit", ConversationId = "talk", Content = text,
            Role = "user", TimestampUtc = created, Embedding = [1, 0, 0, 0]
        });
        var prior = await facts.UpsertAsync(new Fact
        {
            FactId = "old", OwnerId = "local", Subject = "Indra Shaw", Predicate = "repairs", Object = "radios",
            Confidence = 1, CreatedAtUtc = created, SourceMessageIds = [source.MessageId], Embedding = [1, 0, 0, 0]
        });
        var retained = await facts.UpsertAsync(prior with
        {
            FactId = "live", Subject = subject, Predicate = predicate, Object = obj,
            ValidUntil = mode == "historical" ? created.AddMinutes(2) : null,
            Metadata = mode switch
            {
                "normalized" => new Dictionary<string, object> { ["object_surface"] = "Indra" },
                "wrong-offset" or "offsets" => new Dictionary<string, object>
                {
                    ["source_quote_start"] = mode == "offsets" ? 0 : kept.Length + 1,
                    ["source_quote_end"] = kept.Length
                },
                _ => new Dictionary<string, object>()
            }
        });
        if (mode == "three-claims")
            await facts.UpsertAsync(prior with { FactId = "another", Subject = "Noah Wells" });
        if (mode is "stale-source" or "two-sources")
            await facts.UpsertAsync(retained with { SourceMessageIds = mode == "two-sources" ? ["first", "later"] : ["later"] });
        (await facts.InvalidateAsync(prior.FactId, scope)).Should().BeTrue();
        var request = new RecallRequest
        {
            UserId = "local", SessionId = "visit", Query = "What does Indra Shaw repair?", QueryEmbedding = [1, 0, 0, 0],
            Options = new RecallOptions
            {
                Scope = scope, MaxRecentMessages = 3, MaxRelevantMessages = 3, MaxFacts = 2,
                MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0, ValidTime = ValidTimeMode.Current
            }
        };
        var baseline = await reader.RecallAsync(request);
        var enabled = request with { Options = request.Options with { OmitWithdrawnStatements = true } };
        var result = await reader.RecallAsync(enabled);
        result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(baseline.Context.RelevantFacts.Items.Select(f => f.FactId));
        foreach (var section in new[] { baseline.Context.RecentMessages, baseline.Context.RelevantMessages })
            section.Items.Single().Content.Should().Be(text);
        var expected = elide ? text.Replace(withdrawn, "[…]", StringComparison.Ordinal) : text;
        foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
            section.Items.Single().Content.Should().Be(expected);
        if (elide)
        {
            result.Context.RelevantFacts.Items.Single().FactId.Should().Be(retained.FactId);
            MemoryContextFormatter.FormatRecallResult(result).Should().Contain(kept).And.NotContain("radios");
        }
        (await messages.GetByIdAsync(source.MessageId))!.Content.Should().Be(text);
        var historic = await reader.RecallAsOfAsync(enabled, created.AddMinutes(1));
        historic.Context.RecentMessages.Items.Single().Content.Should().Be(text);
    }

    [Theory]
    [InlineData("invalidated", true)]
    [InlineData("corrected", true)]
    [InlineData("live", false)]
    [InlineData("changed", false)]
    [InlineData("foreign", false)]
    [InlineData("missing-edge", false)]
    [InlineData("different-source", false)]
    [InlineData("assistant", false)]
    [InlineData("shared", false)]
    [InlineData("source-quotes", false)]
    [InlineData("unrestricted-time", false)]
    [InlineData("other-conversation-owner", false)]
    [InlineData("two-sources", false)]
    [InlineData("wrong-offset", false)]
    [InlineData("quote", true)]
    [InlineData("future-end", true)]
    [InlineData("normalized", false)]
    [InlineData("co-sourced", false)]
    [InlineData("qualified", true)]
    [InlineData("qualified-offset", false)]
    public async Task Current_recall_preserves_the_other_sentence_and_the_original_record(string mode, bool omit)
    {
        await using var host = Host();
        await using var unit = host.CreateAsyncScope();
        var services = unit.ServiceProvider;
        var scope = MemoryScope.For("local", false);
        var messages = services.GetRequiredService<IMessageRepository>();
        var facts = services.GetRequiredService<IFactRepository>();
        var reader = services.GetRequiredService<IMemoryService>();
        var qualified = mode is "qualified" or "qualified-offset";
        var original = qualified ? "Hana Drew, who paints landscapes, also collects whistles."
            : "The event begins early. Hana Drew collects whistles.";
        var created = DateTimeOffset.UtcNow.AddMinutes(-20);
        var turn = new Message
        {
            MessageId = "initial", SessionId = "visit", ConversationId = "talk",
            Content = original, Role = mode == "assistant" ? "assistant" : "user",
            TimestampUtc = created, Embedding = [1, 0, 0, 0]
        };
        services.GetRequiredService<IWritableMemoryOwnerContext>().UserId =
            mode == "other-conversation-owner" ? "another" : "local";
        // Upsert links all already-stored sources automatically.
        if (mode != "missing-edge") await messages.AddAsync(turn);
        await messages.AddAsync(turn with
        {
            MessageId = "later", Role = "user", TimestampUtc = created.AddMinutes(2),
            Content = "Hana Drew collects badges."
        });
        var prior = await facts.UpsertAsync(new Fact
        {
            FactId = "prior", OwnerId = mode == "foreign" ? "elsewhere" : "local",
            Subject = "Hana Drew", Predicate = "collects", Object = "whistles", Confidence = 1,
            CreatedAtUtc = created, SourceMessageIds = mode == "two-sources" ? ["initial", "later"] :
                [mode == "different-source" ? "later" : "initial"],
            ValidUntil = mode == "future-end" ? created.AddDays(1) : null,
            Metadata = mode == "normalized" ? new Dictionary<string, object> { ["subject_surface"] = "Drew" } :
                mode is "wrong-offset" or "quote" || qualified ? new Dictionary<string, object>
            {
                ["source_quote_start"] = mode == "quote" ? original.IndexOf("Hana", StringComparison.Ordinal) :
                    mode == "qualified-offset" ? 1 : 0,
                ["source_quote_end"] = original.Length
            } : new Dictionary<string, object>()
        });
        if (mode == "missing-edge") await messages.AddAsync(turn);
        if (mode == "co-sourced")
            await facts.UpsertAsync(prior with { FactId = "ambiguous", Predicate = "keeps", Object = "instruments" });
        if (mode == "different-source") await facts.CreateExtractedFromRelationshipAsync(prior.FactId, "initial");
        var current = await facts.UpsertAsync(prior with
        {
            FactId = "current", OwnerId = "local", Object = "badges", SourceMessageIds = ["later"],
            CreatedAtUtc = created.AddMinutes(2), Embedding = [1, 0, 0, 0]
        });
        if (mode is "changed" or "corrected")
            (await facts.SupersedeAsync(prior.FactId, current.FactId,
                mode == "changed" ? FactClosureReason.Change : FactClosureReason.Correction, null, scope)).Should().BeTrue();
        else if (mode != "live")
            (await facts.InvalidateAsync(prior.FactId, MemoryScope.For(prior.OwnerId!, false))).Should().BeTrue();

        var request = new RecallRequest
        {
            UserId = "local", SessionId = "visit", Query = "What does Hana Drew collect?", QueryEmbedding = [1, 0, 0, 0],
            Options = new RecallOptions
            {
                Scope = mode == "shared" ? MemoryScope.For("local") : scope, MaxRecentMessages = 3,
                MaxRelevantMessages = 3, MaxFacts = 2, MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0,
                IncludeDiagnostics = true, ValidTime = mode == "unrestricted-time" ? ValidTimeMode.Ignore : ValidTimeMode.Current,
                Projection = new MemoryProjectionOptions { AttachSourceQuotes = mode == "source-quotes" }
            }
        };
        int checks = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s == AgentMemoryDiagnostics.Source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = span =>
            {
                if (span.OperationName == "memory.recall.withdrawn-statements") Interlocked.Increment(ref checks);
            }
        };
        ActivitySource.AddActivityListener(listener);
        var all = await reader.RecallAsync(request);
        checks.Should().Be(0);
        var enabled = request with { Options = request.Options with { OmitWithdrawnStatements = true } };
        var result = await reader.RecallAsync(enabled);
        var expectedChecks = mode is "shared" or "unrestricted-time" or "source-quotes" ? 0 : 1;
        checks.Should().Be(expectedChecks);
        result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal(all.Context.RelevantFacts.Items.Select(f => f.FactId));
        foreach (var section in new[] { all.Context.RecentMessages, all.Context.RelevantMessages })
            section.Items.Single(m => m.MessageId == "initial").Content.Should().Be(original);
        foreach (var section in new[] { result.Context.RecentMessages, result.Context.RelevantMessages })
        {
            var copy = section.Items.Single(m => m.MessageId == "initial");
            copy.Content.Should().Be(!omit ? original : qualified ? "Hana Drew, who paints landscapes, […]" : "The event begins early. […]");
            copy.TimestampUtc.Should().BeCloseTo(created, TimeSpan.FromMilliseconds(1));
            if (omit) copy.Embedding.Should().BeNull();
            section.Items.Single(m => m.MessageId == "later").Content.Should().Be("Hana Drew collects badges.");
        }
        var rendered = MemoryContextFormatter.FormatRecallResult(result);
        rendered.Should().Contain(qualified ? "Hana Drew, who paints landscapes," : "The event begins early.")
            .And.Contain("Hana Drew collects badges");
        if (omit) rendered.Should().NotContain("whistles");
        (await messages.GetByIdAsync("initial"))!.Content.Should().Be(original);
        var historic = await reader.RecallAsOfAsync(enabled, created.AddMinutes(1));
        checks.Should().Be(expectedChecks);
        historic.Context.RecentMessages.Items.Single().Content.Should().Be(original);
    }
}
