using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;
using AgentMemory.Gate;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Tests.Integration.Repositories;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public class HistoricalPeriodRecallTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private static readonly float[] Vector = [0.2f, 0.4f, 0.4f, 0.2f];
    private static DateTimeOffset Jan(int year) => new(year, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Jan(2026);
    }

    public Task InitializeAsync() => fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Provider(bool periods = true, bool belief = false, bool gate = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddNeo4jAgentMemory(new MemoryOptions
        {
            ResolveTemporalQueries = true,
            ResolveHistoricalPeriods = periods,
            TemporalQueryClocks = belief ? TemporalQueryClocks.ValidAndTransactionTime : TemporalQueryClocks.ValidTimeOnly,
        }, configureNeo4j: o =>
        {
            o.Uri = fixture.ConnectionString;
            o.Username = fixture.User;
            o.Password = fixture.Password;
            o.EmbeddingDimensions = Vector.Length;
            o.ExactVectorScores = true;
        });
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
            new StubEmbeddingGenerator(sp.GetRequiredService<ILogger<StubEmbeddingGenerator>>(), Vector.Length));
        if (gate) services.AddAgentMemoryGate(o => o.Mode = MemoryGateMode.Floor);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static RecallRequest Ask(string question, bool expand = false) => new()
    {
        UserId = "period-reader", SessionId = "period-reader", Question = question, Query = question,
        QueryEmbedding = Vector,
        Options = new RecallOptions
        {
            MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0, MaxTraces = 0,
            IncludeDiagnostics = true, MaxFacts = 10, MinSimilarityScore = 0, ValidTime = ValidTimeMode.Current,
            ExpandFactsByPredicate = expand, TimeWindows = true, Upcoming = true, OverlapExpansion = true,
        }
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectAndDecoratedAssemblyRetainTheCalendarWindow(bool gate)
    {
        await using var provider = Provider(gate: gate);
        await using var scope = provider.CreateAsyncScope();
        await SeedAsync(scope.ServiceProvider);
        var request = Ask("Which places did I visit in 2018?");
        var context = gate
            ? (await scope.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(request)).Context
            : await scope.ServiceProvider.GetRequiredService<IMemoryContextAssembler>().AssembleContextAsync(request);
        context.ResolvedTimeWindow.Should().NotBeNull();
        context.ResolvedTimeWindow!.StartUtc.Should().Be(Jan(2018));
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain(["first", "second"]);
    }

    [Fact]
    public async Task DisabledDerivedPoolCannotReenterThroughExpansion()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        await SeedAsync(scope.ServiceProvider);
        await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("MATCH (f:Fact {id:'first'}) SET f.derivation_key='synthetic'");
        });
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = Ask("Which places did I visit in 2018?", true);
        var result = await memory.RecallAsync(request with { Options = request.Options with { MaxDerivedFacts = 0 } });
        result.Context.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo("second", "unspecified", "event");
        var included = await memory.RecallAsync(request with { Options = request.Options with { MaxDerivedFacts = 1 } });
        included.Context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("first");
    }

    [Fact]
    public async Task AnExhaustedSearchBudgetDoesNotStartExtraLookupsOrReturnLiveFacts()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        await SeedAsync(scope.ServiceProvider);
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = Ask("What did I visit in 2018?");
        var result = await memory.RecallAsync(request with
        {
            Options = request.Options with { LatencyBudget = TimeSpan.Zero, PersonDetails = true },
        });
        result.Context.LatencyBudgetExceeded.Should().BeTrue();
        result.Context.RelevantFacts.Diagnostics!.AbandonedToLatencyBudget.Should().BeTrue();
        result.Context.RelevantFacts.Items.Should().BeEmpty();
    }

    private static async Task SeedAsync(IServiceProvider services)
    {
        var facts = services.GetRequiredService<IFactRepository>();
        var basis = new Fact
        {
            FactId = "unspecified", OwnerId = "period-reader", Subject = "user", Predicate = "visits",
            Object = "unspecified", Confidence = 1, Embedding = Vector, CreatedAtUtc = Jan(2025),
        };
        foreach (var fact in new[]
        {
            basis,
            basis with { FactId = "first", ValidFrom = Jan(2018), ValidUntil = Jan(2018).AddMonths(2) },
            basis with { FactId = "second", ValidFrom = Jan(2018).AddMonths(10), ValidUntil = Jan(2019) },
            basis with { FactId = "earlier", ValidUntil = Jan(2018) },
            basis with { FactId = "later", ValidFrom = Jan(2019) },
            basis with { FactId = "other", OwnerId = "other" },
            basis with { FactId = "unlearned", CreatedAtUtc = Jan(2027) },
            basis with { FactId = "event", OccurredOn = Jan(2018).AddMonths(4) },
            basis with { FactId = "outside", OccurredOn = Jan(2019) },
        })
            await facts.UpsertAsync(fact with { Object = fact.FactId });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WholePeriodSurvivesAllFactSectionsAndBothKnowledgeClocks(bool expand)
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        await SeedAsync(scope.ServiceProvider);
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = Ask("Which places did I visit in 2018?", expand) with
        {
            // Resolve the question against a transcript time before ingestion.
            TemporalReferenceTime = Jan(2021),
        };
        var result = (await memory.RecallAsync(request)).Context;
        result.RelevantFacts.Items.Select(f => f.FactId).Should().BeEquivalentTo("first", "second", "unspecified", "event");
        result.RelevantFacts.RankedItems.Select(r => r.ItemId).Should().BeEquivalentTo("first", "second", "unspecified", "event");
        result.WindowFacts.Items.Concat(result.OverlappingFacts.Items).Concat(result.UpcomingFacts.Items)
            .Concat(result.DueFacts.Items).Concat(result.ExpiringFacts.Items).Should().BeEmpty();
        result.ResolvedTimeWindow!.StartUtc.Should().Be(Jan(2018));
        result.ResolvedTimeWindow.EndUtc.Should().Be(Jan(2019).AddTicks(-1));
        (await memory.RecallAsOfAsync(request, Jan(2018), Jan(2018))).Context.RelevantFacts.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task MissingReferenceUsesTheHostClockAndSupportsCancellation()
    {
        await using var provider = Provider();
        await using var scope = provider.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = Ask("Where did I go last year?");
        var result = await memory.RecallAsync(request);
        result.Context.ResolvedTimeWindow!.StartUtc.Should().Be(Jan(2025));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Func<Task> cancelled = () => memory.RecallAsync(request, cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task DisabledOrBeliefClockKeepsOriginalPointRoute(bool enabled, bool belief)
    {
        await using var provider = Provider(enabled, belief);
        await using var scope = provider.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var result = await memory.RecallAsync(Ask("Which places did I visit in 2018?"));
        result.Context.ResolvedTimeWindow.Should().BeNull();
    }
}
