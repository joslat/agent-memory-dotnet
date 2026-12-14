using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>TOOL-doctor on Neo4j: the doctor's own reads, and the whole check through the host's services.</summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class MemoryDoctorIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        await fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("CREATE (:Entity {id:'text-date', owner_id:'ines', name:'Marco', created_at:'2026-11-01T10:00:00Z'}), " +
                                  "(:Entity {id:'real-date', owner_id:'ines', name:'Rosa', created_at:datetime('2026-11-01T10:00:00Z')}), " +
                                  "(:Entity {id:'other-owner', owner_id:'paula', name:'Luna', created_at:'2026-11-02T10:00:00Z'})");
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_store_reads_time_a_read_name_the_server_and_count_text_creation_times()
    {
        var store = new Neo4jMemoryDoctorStore(fixture.TransactionRunner);
        (await store.TimeOneReadAsync(default)).Should().BePositive();
        (await store.ServerAsync(default)).Should().StartWith("Neo4j");
        (await store.TextCreationTimesAsync(null, default)).Should().Be(2);
        (await store.TextCreationTimesAsync("ines", default)).Should().Be(1);
        (await store.OpenProposalsInStoreAsync(default)).Should().Be(0);
    }

    [Fact]
    public async Task The_doctor_runs_through_the_host_s_services_and_finds_the_text_dates()
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.AddNeo4jAgentMemory(options => { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; });
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var report = await scope.ServiceProvider.GetRequiredService<IMemoryDoctor>().CheckAsync(new() { OwnerId = "ines", RoundTripSamples = 3 });

        report.Findings.Should().Contain(f => f.Id == "database.round-trip");
        report.Findings.Should().Contain(f => f.Id == "tier.identity");
        report.Findings.Should().NotContain(f => f.Id.StartsWith("trap.", StringComparison.Ordinal), "the defaults set no trap");
        report.Findings.Single(f => f.Id == "store.text-creation-times").Count.Should().Be(1);
    }
}
