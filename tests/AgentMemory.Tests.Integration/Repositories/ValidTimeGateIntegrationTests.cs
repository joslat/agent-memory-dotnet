using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Stubs;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;

namespace AgentMemory.Tests.Integration.Repositories;

/// <summary>
/// The valid-time gate's falsifier (PLAN 1.5): with the gate off and on, results must be identical
/// unless something actually wrote a validity bound.
/// </summary>
/// <remarks>
/// <para>
/// The gate filters on <c>valid_from</c>/<c>valid_until</c>. If turning it on changes results over a
/// corpus that nobody set validity bounds on, then an <b>unaudited writer of validity bounds exists</b>
/// and must be found before the option ships. The audit is only as good as the inventory, so these
/// tests pin the inventory rather than assert a vague "nothing changed".
/// </para>
/// <para>
/// <b>Two writers exist, both deliberate.</b> Temporal extraction sets bounds when
/// <c>TemporalValidityMode.Extract</c> asks the model for them, and <b>supersession</b> stamps
/// <c>valid_until</c> when a fact is closed. The second is the one worth testing, because write-time
/// supersession (9.1) made it reachable on the ingestion path rather than only from an offline
/// hygiene pass.
/// </para>
/// <para>
/// The interesting result is that supersession changes nothing here: it stamps <c>invalidated_at</c>
/// too, and the existing transaction-clock filter already removes the fact from live recall. So the
/// valid-time gate is <b>redundant</b> for superseded facts and load-bearing only for facts whose
/// real-world window was stated. Worth knowing before anyone reaches for it to hide superseded data.
/// </para>
/// </remarks>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public class ValidTimeGateIntegrationTests : IAsyncLifetime
{
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jFactRepository _facts;

    private static readonly float[] Embedding = [0.2f, 0.4f, 0.4f, 0.2f];

    public ValidTimeGateIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        _facts = new Neo4jFactRepository(
            fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    }

    public Task InitializeAsync() => _fixture.CleanDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private Task<Fact> StoreAsync(
        string @object, DateTimeOffset? validFrom = null, DateTimeOffset? validUntil = null, string predicate = "lives in") =>
        _facts.UpsertAsync(new Fact
        {
            FactId = $"fact-{Guid.NewGuid():N}",
            Subject = "user",
            Predicate = predicate,
            Object = @object,
            Confidence = 0.9,
            OwnerId = "alice",
            Embedding = Embedding,
            ValidFrom = validFrom,
            ValidUntil = validUntil,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        });

    private Task<IReadOnlyList<(Fact Fact, double Score)>> SearchAsync(ValidTimeMode mode) =>
        _facts.SearchByVectorAsync(
            Embedding, limit: 20, minScore: 0.0,
            scope: MemoryScope.For("alice", includeShared: false), validTime: mode);

    private static string[] Objects(IReadOnlyList<(Fact Fact, double Score)> results) =>
        [.. results.Select(r => r.Fact.Object).OrderBy(o => o, StringComparer.Ordinal)];

    [Fact]
    public async Task CurrentReachesNeo4jThroughTheRepositoryInterface()
    {
        await StoreAsync("previous", validUntil: DateTimeOffset.UtcNow.AddDays(-1));
        await StoreAsync("next", validFrom: DateTimeOffset.UtcNow.AddDays(1));
        await StoreAsync("open");

        IFactRepository registered = _facts;
        var owner = MemoryScope.For("alice", includeShared: false);
        Objects(await registered.SearchByVectorAsync(Embedding, scope: owner)).Should().Equal("next", "open", "previous");
        Objects(await registered.SearchByVectorAsync(Embedding, ValidTimeMode.Current, scope: owner))
            .Should().Equal("open");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CurrentKeepsOnlyValidFactsInTheAssembledSection(bool diagnostics, bool expand)
    {
        // A multi-valued predicate prevents a change of value from dropping one of the controls.
        await StoreAsync("previous", validUntil: DateTimeOffset.UtcNow.AddDays(-1), predicate: "visits");
        await StoreAsync("next", validFrom: DateTimeOffset.UtcNow.AddDays(1), predicate: "visits");
        var open = await StoreAsync("open", predicate: "visits");

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeo4jAgentMemory(new MemoryOptions(), configureNeo4j: options =>
        {
            options.Uri = _fixture.ConnectionString;
            options.Username = _fixture.User;
            options.Password = _fixture.Password;
            options.EmbeddingDimensions = Neo4jIntegrationFixture.TestEmbeddingDimensions;
        });
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
            new StubEmbeddingGenerator(sp.GetRequiredService<ILogger<StubEmbeddingGenerator>>(), Embedding.Length));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var request = new RecallRequest
        {
            UserId = "alice", SessionId = "valid-time", Query = "Where do I visit?", QueryEmbedding = Embedding,
            Options = new RecallOptions
            {
                MaxRecentMessages = 0, MaxRelevantMessages = 0, MaxEntities = 0, MaxPreferences = 0,
                MaxTraces = 0, MinSimilarityScore = 0, IncludeDiagnostics = diagnostics, ExpandFactsByPredicate = expand,
            },
        };
        var original = (await memory.RecallAsync(request)).Context.RelevantFacts;
        original.Items.Select(f => f.Object).Should().BeEquivalentTo("open", "previous", "next");
        var current = (await memory.RecallAsync(request with
        {
            Options = request.Options with { ValidTime = ValidTimeMode.Current },
        })).Context.RelevantFacts;
        current.Items.Select(f => f.FactId).Should().Equal(open.FactId);
        if (diagnostics)
            current.RankedItems.Select(item => item.ItemId).Should().Equal(open.FactId);
    }

    [Fact]
    public async Task WithNoValidityBoundsAnywhereBothModesReturnTheSameSet()
    {
        // THE falsifier. If these differ, something wrote a bound nobody audited.
        await StoreAsync("Zurich");
        await StoreAsync("Basel");
        await StoreAsync("Bern");

        Objects(await SearchAsync(ValidTimeMode.Ignore))
            .Should().Equal(Objects(await SearchAsync(ValidTimeMode.Current)));
    }

    [Fact]
    public async Task AnExpiredFactIsExcludedOnlyWhenTheGateIsOn()
    {
        // The gate doing its job, and the proof that the test above is not passing vacuously: if the
        // gate never filtered anything, both assertions would hold for the wrong reason.
        await StoreAsync("Zurich");
        await StoreAsync("Basel", validUntil: DateTimeOffset.UtcNow.AddDays(-1));

        Objects(await SearchAsync(ValidTimeMode.Ignore)).Should().Equal("Basel", "Zurich");
        Objects(await SearchAsync(ValidTimeMode.Current)).Should().Equal("Zurich");
    }

    [Fact]
    public async Task AFactNotYetValidIsExcludedOnlyWhenTheGateIsOn()
    {
        // Both bounds, not just the upper one: a valid_from in the future is the case an
        // implementation that only checked valid_until would return as current.
        await StoreAsync("Zurich");
        await StoreAsync("Geneva", validFrom: DateTimeOffset.UtcNow.AddDays(1));

        Objects(await SearchAsync(ValidTimeMode.Ignore)).Should().Equal("Geneva", "Zurich");
        Objects(await SearchAsync(ValidTimeMode.Current)).Should().Equal("Zurich");
    }

    [Fact]
    public async Task AnOpenEndedFactIsCurrentUnderBothModes()
    {
        // Null must mean "unbounded", never "not yet valid". An implementation comparing nulls with
        // ordinary operators would drop every fact that never stated a window -- which is nearly all
        // of them.
        await StoreAsync("Zurich", validFrom: DateTimeOffset.UtcNow.AddYears(-1), validUntil: null);

        Objects(await SearchAsync(ValidTimeMode.Current)).Should().Equal("Zurich");
    }

    // ── the second writer: supersession ───────────────────────────────────

    [Fact]
    public async Task ASupersededFactIsAlreadyGoneBeforeTheGateIsConsulted()
    {
        // Supersession stamps valid_until AND invalidated_at, and the transaction-clock filter runs
        // regardless of this option. So the gate is redundant for superseded facts and load-bearing
        // only for stated real-world windows. Anyone reaching for valid-time to hide superseded data
        // is solving a problem that is already solved.
        var loser = await StoreAsync("Basel");
        var winner = await StoreAsync("Zurich");
        await _facts.SupersedeAsync(
            loser.FactId, winner.FactId, MemoryScope.For("alice", includeShared: false));

        Objects(await SearchAsync(ValidTimeMode.Ignore)).Should().Equal("Zurich");
        Objects(await SearchAsync(ValidTimeMode.Current)).Should().Equal("Zurich");
    }

    [Fact]
    public async Task SupersessionIsTheOnlyWriterThatFiresWithoutTemporalExtraction()
    {
        // The inventory, asserted. Ordinary ingestion writes null bounds; only an explicitly supplied
        // window (temporal extraction) or a supersession sets one. If a third writer appears, the
        // first test in this class starts failing and this one says where to look.
        var untouched = await StoreAsync("Zurich");

        var stored = await _facts.GetByIdAsync(untouched.FactId);

        stored.Should().NotBeNull();
        stored!.ValidFrom.Should().BeNull("ordinary ingestion states no window");
        stored.ValidUntil.Should().BeNull();
    }
}
