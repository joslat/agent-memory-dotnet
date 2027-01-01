using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Neo4j.Driver;
using NSubstitute;

namespace AgentMemory.Tests.Unit.Services;

public sealed class IdentityOwnerCompatibilityTests
{
    private sealed class Fixture
    {
        public readonly INeo4jTransactionRunner Tx = Substitute.For<INeo4jTransactionRunner>();
        public readonly IEmbeddingOrchestrator Embeddings = Substitute.For<IEmbeddingOrchestrator>();
        public readonly List<string> Queries = [];
        public readonly IEntityRepository Entities = Substitute.For<IEntityRepository>();
        public readonly IFactRepository Facts = Substitute.For<IFactRepository>();
        public readonly IRelationshipRepository Relationships = Substitute.For<IRelationshipRepository>();
        public readonly List<Entity> EntityWrites = [];
        public readonly List<Relationship> RelationshipWrites = [];
        public readonly Neo4jMemoryOwnerDataService Service;
        public Fixture(bool enabled)
        {
            var options = new Neo4jOptions(); if (enabled) options.Extensions.Add("identity-evidence");
            var ids = Substitute.For<IIdGenerator>(); var next = 0;
            ids.GenerateId().Returns(_ => $"new-{++next}");
            Entities.UpsertAsync(Arg.Any<Entity>(), Arg.Any<CancellationToken>()).Returns(c => { EntityWrites.Add(c.Arg<Entity>()); return c.Arg<Entity>(); });
            Facts.UpsertAsync(Arg.Any<Fact>(), Arg.Any<CancellationToken>()).Returns(c => c.Arg<Fact>());
            Relationships.UpsertAsync(Arg.Any<Relationship>(), Arg.Any<CancellationToken>())
                .Returns(c => { RelationshipWrites.Add(c.Arg<Relationship>()); return c.Arg<Relationship>(); });
            Service = new(Tx, Entities, Facts, Substitute.For<IPreferenceRepository>(), Relationships, Embeddings,
                ids, TimeProvider.System, Options.Create(options));
            IAsyncQueryRunner Runner()
            {
                var runner = Substitute.For<IAsyncQueryRunner>();
                IResultCursor Read(string query)
                {
                    Queries.Add(query); var cursor = Substitute.For<IResultCursor>();
                    cursor.FetchAsync().Returns(false);
                    cursor.Current.Returns(Substitute.For<IRecord>()); return cursor;
                }
                runner.RunAsync(Arg.Any<string>(), Arg.Any<object>()).Returns(c => Read(c.Arg<string>()));
                runner.RunAsync(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(c => Read(c.Arg<string>()));
                return runner;
            }
            Tx.ReadAsync(Arg.Any<Func<IAsyncQueryRunner, Task<OwnerMemoryExport>>>(), Arg.Any<CancellationToken>())
                .Returns(c => c.Arg<Func<IAsyncQueryRunner, Task<OwnerMemoryExport>>>()(Runner()));
            Tx.ReadAsync(Arg.Any<Func<IAsyncQueryRunner, Task>>(), Arg.Any<CancellationToken>())
                .Returns(c => c.Arg<Func<IAsyncQueryRunner, Task>>()(Runner()));
            // REV2-14: the "does the owner already hold this fact" read runs against the empty store, not a stub's "".
            Tx.ReadAsync(Arg.Any<Func<IAsyncQueryRunner, Task<string?>>>(), Arg.Any<CancellationToken>())
                .Returns(c => c.Arg<Func<IAsyncQueryRunner, Task<string?>>>()(Runner()));
        }
    }

    [Fact]
    public async Task A_failed_import_removes_what_it_wrote_before_reporting_the_failure()
    {
        // REV3-6: the second fact's write fails; the entity and the first fact this import created are removed, by id and
        // only the importing owner's, and the original failure is the one reported.
        var f = new Fixture(true);
        var writes = 0;
        f.Facts.UpsertAsync(Arg.Any<Fact>(), Arg.Any<CancellationToken>())
            .Returns(c => ++writes == 2 ? throw new InvalidOperationException("the store went away") : c.Arg<Fact>());
        var removals = new List<(string Query, IDictionary<string, object?> Parameters)>();
        f.Tx.WriteAsync(Arg.Any<Func<IAsyncQueryRunner, Task>>(), Arg.Any<CancellationToken>()).Returns(c =>
        {
            var runner = Substitute.For<IAsyncQueryRunner>();
            Task<IResultCursor> Record(string query, object? parameters)
            {
                if (parameters is IDictionary<string, object?> map && query.Contains("DELETE", StringComparison.Ordinal)) removals.Add((query, map));
                return Task.FromResult(Substitute.For<IResultCursor>());
            }
            runner.RunAsync(Arg.Any<string>(), Arg.Any<object>()).Returns(ci => Record(ci.ArgAt<string>(0), ci.ArgAt<object>(1)));
            runner.RunAsync(Arg.Any<string>(), Arg.Any<IDictionary<string, object>>()).Returns(ci => Record(ci.ArgAt<string>(0), ci.ArgAt<object>(1)));
            return c.Arg<Func<IAsyncQueryRunner, Task>>()(runner);
        });
        static Fact Said(string id, string city) => new()
        { FactId = id, Subject = "Alex Kim", Predicate = "lives in", Object = city, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };

        await f.Service.Invoking(s => s.ImportAsync(new()
        {
            OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch, Entities = [Entity("a", "Alex Kim")], Facts = [Said("f1", "Paris"), Said("f2", "Berlin")],
        }, "owner")).Should().ThrowAsync<InvalidOperationException>().WithMessage("the store went away");

        IEnumerable<string> Removed(string label) => removals.Where(r => r.Query.Contains("(n:" + label + " {id: row.id})", StringComparison.Ordinal))
            .SelectMany(r => ((IEnumerable<Dictionary<string, object?>>)r.Parameters["rows"]!).Select(row => (string)row["id"]!));
        Removed("Entity").Should().Equal([f.EntityWrites.Single().EntityId]);
        Removed("Fact").Should().ContainSingle("only the fact this import wrote");
        removals.Should().OnlyContain(r => (string?)r.Parameters["ownerId"] == "owner");
    }

    [Fact]
    public async Task Identity_state_a_store_without_identity_cannot_take_is_reported_not_dropped_in_silence()
    {
        // REV1-L8: the store comes back as its current state, as documented; the result says the identity state stayed out.
        var f = new Fixture(false);
        var export = new OwnerMemoryExport { OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch,
            Format = OwnerMemoryExport.IdentityFormat, IdentityState = new OwnerIdentityState() };
        (await f.Service.ImportAsync(export, "new-owner")).Written.Should().Contain("identity:state-not-imported", 1);
    }

    [Fact]
    public async Task An_export_that_names_no_owner_is_refused()
    {
        // REV1-H1: a record must belong to the exported owner; a file without one could not be checked.
        var f = new Fixture(true);
        await f.Service.Invoking(s => s.ImportAsync(new OwnerMemoryExport { OwnerId = null!, ExportedAtUtc = DateTimeOffset.UnixEpoch }, "new-owner"))
            .Should().ThrowAsync<ArgumentException>();
        f.Queries.Should().BeEmpty();
    }

    private static Entity Entity(string id, string name) =>
        new() { EntityId = id, Name = name, Type = "EVENT", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };

    /// <summary>
    /// ILC-26: with identity on by default, import must work into an identity store. Each mention's own entity is folded
    /// into the identity it was confirmed as, so a confirmed identity comes back as one entity carrying the mention's
    /// name as an alias, and what pointed at the mention points at the identity.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_identity_export_imports_each_confirmed_identity_as_one_entity(bool destinationHasIdentity)
    {
        var f = new Fixture(destinationHasIdentity);
        var fact = new Fact { FactId = "f1", Subject = "the cutover", Predicate = "is on", Object = "December 12", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };
        var export = new OwnerMemoryExport
        {
            OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch, IdentityStateOmitted = true,
            Entities = [Entity("golive", "Acme go-live"), Entity("cutover", "the cutover"), Entity("bariloche", "Bariloche")],
            Facts = [fact],
            About = [new("f1", "cutover")],
            Relationships = [new() { RelationshipId = "r1", SourceEntityId = "cutover", TargetEntityId = "bariloche", RelationshipType = "LOCATED_IN", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch }],
            IdentityResolutions = [new("cutover", "golive")],
        };

        var result = await f.Service.ImportAsync(export, "owner");

        result.Written["entities"].Should().Be(2, "the cutover was confirmed as the go-live");
        result.Ids["cutover"].Should().Be(result.Ids["golive"]);
        f.EntityWrites.Single(e => e.Name == "Acme go-live").Aliases.Should().Contain("the cutover");
        f.RelationshipWrites.Single().SourceEntityId.Should().Be(result.Ids["golive"]);
        await f.Facts.Received(1).CreateAboutRelationshipAsync(result.Ids["f1"], result.Ids["golive"], Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_identity_store_imports_a_plain_export_without_joining_it_to_what_is_stored()
    {
        var f = new Fixture(true);
        var result = await f.Service.ImportAsync(new()
        {
            OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch, Entities = [Entity("a", "Alex Kim"), Entity("b", "Alex Kim")],
        }, "owner");
        result.Written["entities"].Should().Be(2, "two entities with one name stay two: import merges nothing");
        f.EntityWrites.Select(e => e.EntityId).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Disabled_identity_keeps_the_six_legacy_export_queries_and_empty_import()
    {
        var f = new Fixture(false);
        var export = await f.Service.ExportAsync("owner");
        export.Format.Should().Be(OwnerMemoryExport.CurrentFormat); export.Facts.Should().BeEmpty();
        f.Queries.Count.Should().Be(6, "disabled identity adds no query");
        (await f.Service.ImportAsync(export, "new-owner")).Written.Should().BeEmpty();
        f.Queries.Count.Should().Be(6);
    }

    [Fact]
    public async Task An_identity_store_with_no_identity_records_exports_format_1()
    {
        // ILC-30 reads the identity state; REV2-13: with nothing to carry the export stays format 1, readable by 2.2.
        var f = new Fixture(true);
        var export = await f.Service.ExportAsync("owner");
        export.Format.Should().Be(OwnerMemoryExport.CurrentFormat);
        export.IdentityState.Should().BeNull();
        export.IdentityStateOmitted.Should().BeFalse("nothing is left out any more");
        export.IdentityResolutions.Should().NotBeNull();
        // R9-RECORD: the unresolved-mention records are the sixth identity record, their fact link the tenth link.
        // B-SCHEMA-1: the mention, hypothesis and premise records are the seventh to ninth, and eight links join them (eighteen in all).
        // B-FILE-3: a held close's POSSIBLY_REPLACED_BY between two facts is the nineteenth.
        f.Queries.Count.Should().Be(6 + 1 + 9 + 1 + 19 + 1,
            "the six memory queries, the resolutions, the nine identity records, the entities' identity properties, the nineteen links " +
            "and the retired entities identity records point at");
        f.Embeddings.ReceivedCalls().Should().BeEmpty();
    }


    [Fact]
    public async Task Disabled_identity_export_serializes_without_any_identity_field()
    {
        var f = new Fixture(false);
        var json = System.Text.Json.JsonSerializer.Serialize(await f.Service.ExportAsync("owner"));
        json.Should().NotContain("IdentityResolutions").And.NotContain("IdentityStateOmitted");
    }

    [Fact]
    public async Task Cancellation_and_unknown_formats_fail_without_any_portability_query()
    {
        var f = new Fixture(true);
        var cancelled = () => f.Service.ImportAsync(new() { OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch }, "owner", new CancellationToken(true));
        var unknown = () => f.Service.ImportAsync(new() { Format = "unsupported/2", OwnerId = "source", ExportedAtUtc = DateTimeOffset.UnixEpoch }, "owner");
        await cancelled.Should().ThrowAsync<OperationCanceledException>(); await unknown.Should().ThrowAsync<ArgumentException>();
        f.Queries.Should().BeEmpty();
    }
}
