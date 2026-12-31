using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// B-IDENT-1: the held-record pass writes a pending decision and confirms it by a review of the system. The review's revision carries the
/// record, in the review's own transaction: a model's presumed link at rank 2, never a proof. With the switch off nothing is written.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class HeldRecordDecisionRecordIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(path)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'c1', user_id:'pablito'}),
                   (m1:Message {id:'m1', conversation_id:'c1', content:'Ana is my neighbour.', session_id:'s1', role:'user', timestamp:datetime('2026-01-01T10:00:00Z')}), (c)-[:HAS_MESSAGE]->(m1),
                   (d:Conversation {id:'c2', user_id:'pablito'}),
                   (m2:Message {id:'m2', conversation_id:'c2', content:'Ana is my colleague.', session_id:'s2', role:'user', timestamp:datetime('2026-01-08T10:00:00Z')}), (d)-[:HAS_MESSAGE]->(m2),
                   (e:Conversation {id:'c3', user_id:'pablito'}),
                   (m3:Message {id:'m3', conversation_id:'c3', content:'Ana called me today.', session_id:'s3', role:'user', timestamp:datetime('2026-01-15T10:00:00Z')}), (e)-[:HAS_MESSAGE]->(m3)
            """);
        await Seed("ana-a", "m1"); await Seed("ana-b", "m2");
        await Facts().UpsertAsync(new()
        { FactId = "fact-1", OwnerId = Owner, Subject = "Ana", Predicate = "called", Object = "me", Confidence = 1, SourceMessageIds = ["m3"], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Decisions(proof: false).SaveUnresolvedMentionsAsync([new UnresolvedMention
        {
            Id = "record-1", OwnerId = Owner, Said = "Ana", SaidCanonical = "ana", SaidType = "PERSON", QuoteStart = 0, QuoteEnd = 3, Origin = "scan",
            SourceMessageIds = ["m3"], CandidateIds = ["ana-a", "ana-b"], FactIds = ["fact-1"], CreatedAtUtc = DateTimeOffset.UnixEpoch,
            SaidAtUtc = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
        }], Owner);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Neo4jFactRepository Facts() => new(fixture.TransactionRunner, NullLogger<Neo4jFactRepository>.Instance);
    private Neo4jEntityRepository Entities() => new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);

    private Neo4jIdentityDecisionRepository Decisions(bool proof)
    {
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        return new(fixture.TransactionRunner, Options.Create(options), null, Options.Create(new IdentityResolutionOptions { Proof = new() { Enabled = proof } }));
    }

    private async Task Seed(string id, string message)
    {
        await Entities().UpsertAsync(new()
        { EntityId = id, OwnerId = Owner, Name = "Ana", Type = "PERSON", Confidence = 1, SourceMessageIds = [message], CreatedAtUtc = DateTimeOffset.UnixEpoch });
        await Write("MATCH (e:Entity {id:$id}), (m:Message {id:$message}) MERGE (e)-[:EXTRACTED_FROM]->(m)", new { id, message });
    }

    private Task Write(string cypher, object? parameters = null) => fixture.TransactionRunner.WriteAsync(async runner =>
    { await (await runner.RunAsync(cypher, parameters)).ConsumeAsync(); });

    private async Task<long> Count(string pattern) => await fixture.TransactionRunner.ReadAsync(async runner =>
    { var cursor = await runner.RunAsync("MATCH " + pattern + " RETURN count(*) AS n"); return ValueExtensions.As<long>((await cursor.SingleAsync())["n"]); });

    private sealed class Reply(string text) : IIdentityAdjudicator
    {
        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default) => Task.FromResult<string?>(text);
    }

    private HeldRecordPass Pass(bool proof)
    {
        var configuration = IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, HeldRecordPass = new() { Enabled = true } });
        return new HeldRecordPass(configuration, Decisions(proof), Entities(), Facts(),
            new ReaderHeldRecordDecider(new Reply("""{"answers":[{"id":"R1","pick":"2","confidence":"sure"}]}"""), configuration, TimeProvider.System), TimeProvider.System);
    }

    [Fact]
    public async Task A_link_the_pass_follows_is_presumed_by_a_model_at_rank_two_with_its_candidates()
    {
        var report = await Pass(proof: true).RunAsync(Owner, "s3");
        report.Linked.Should().Be(1);

        var decision = (await Decisions(true).GetAsync(HeldRecordPass.DecisionId("record-1"), Owner))!;
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        var proof = await fixture.TransactionRunner.ReadAsync(async runner => (await (await runner.RunAsync(
            "MATCH (d:IdentityDecision {owner_id:'pablito'}) RETURN d.proof_class AS c, d.outcome AS o, d.proof_basis AS b, d.decider_kind AS k, " +
            "d.decider_name AS n, d.authority_rank AS r, d.chosen_entity_id AS e, d.identity_revision AS v")).SingleAsync()));
        ValueExtensions.As<string>(proof["c"]).Should().Be("presumed");
        ValueExtensions.As<string>(proof["o"]).Should().Be("linked");
        ValueExtensions.As<string>(proof["b"]).Should().Be("model_reader");
        ValueExtensions.As<string>(proof["k"]).Should().Be("model");
        ValueExtensions.As<string>(proof["n"]).Should().Be("system:held-record-pass");
        ValueExtensions.As<long>(proof["r"]).Should().Be(2);
        ValueExtensions.As<string>(proof["e"]).Should().Be("ana-b");
        ValueExtensions.As<long>(proof["v"]).Should().Be(2);
        var hypotheses = await new Neo4jIdentityProofRepository(fixture.TransactionRunner,
            Options.Create(new Neo4jOptions { Extensions = { "identity-evidence" } })).ListHypothesesAsync(Owner, decision.DecisionId, 2);
        hypotheses.Select(h => (h.Kind, h.CandidateEntityId, h.Chosen)).Should().BeEquivalentTo(
            [("existing", "ana-a", false), ("existing", "ana-b", true), ("new", (string?)null, false)]);
    }

    [Fact]
    public async Task With_the_switch_off_the_pass_writes_no_record()
    {
        (await Pass(proof: false).RunAsync(Owner, "s3")).Linked.Should().Be(1);

        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
        (await Count("(:IdentityDecision {owner_id:'pablito'})")).Should().Be(1);
    }
}
