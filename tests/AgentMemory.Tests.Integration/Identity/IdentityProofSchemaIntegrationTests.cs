using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Repositories;
using AgentMemory.Neo4j.Schema.Extensions;
using AgentMemory.Neo4j.Services;
using AgentMemory.Tests.Integration.Fixtures;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Identity;

/// <summary>
/// B-SCHEMA-1 on Neo4j: migration 0009 and the proof schema's repository (mentions, decision proof properties, hypotheses, closure
/// premises), then the owner export, import and erase of the new nodes and links (design 53, sections 3.3 to 3.5). The writes are
/// called here only: no ingestion path calls them yet.
/// </summary>
[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentityProofSchemaIntegrationTests(Neo4jIntegrationFixture fixture) : IAsyncLifetime
{
    private const string Owner = "pablito";
    private const string Intruder = "intruder";
    private const string Said = "Ana";
    private const string Text = "Bruno had lunch with Ana today.";
    private static readonly int AnaAt = Text.IndexOf(Said, StringComparison.Ordinal);
    private static readonly DateTimeOffset Noon = DateTimeOffset.Parse("2026-11-09T12:00:00Z");

    public async Task InitializeAsync()
    {
        await fixture.CleanDatabaseAsync();
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence"), "*.cypher").Order(StringComparer.Ordinal))
            foreach (var statement in (await File.ReadAllTextAsync(file)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
        await Write("""
            CREATE (c:Conversation {id:'conversation', user_id:'pablito'}),
                   (m:Message {id:'source', conversation_id:'conversation', content:$text, session_id:'scenario'}), (c)-[:HAS_MESSAGE]->(m),
                   (i:Conversation {id:'intruder-conversation', user_id:'intruder'}),
                   (n:Message {id:'intruder-source', conversation_id:'intruder-conversation', content:$text, session_id:'intruder-scenario'}), (i)-[:HAS_MESSAGE]->(n)
            """, new { text = Text });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private ServiceProvider Host()
    {
        var services = new ServiceCollection(); services.AddLogging();
        services.AddSingleton<INeo4jTransactionRunner>(fixture.TransactionRunner);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new float[] { 1, 0, 0, 0 });
        services.AddSingleton(embeddings);
        services.AddAgentMemoryCore(_ => { });
        services.Configure<MemoryOptions>(options => options.WorkingMemory.Enabled = false);
        services.Configure<IdentityResolutionOptions>(options => { options.Enabled = true; options.MaxAdjudicationsPerIngestion = 0; });
        services.AddNeo4jAgentMemory(options =>
        { options.Uri = "bolt://unused.test:7687"; options.Username = "unused"; options.Password = "unused"; options.Extensions.Add("identity-evidence"); });
        return services.BuildServiceProvider();
    }

    private Task Write(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.WriteAsync(async runner => { await (await runner.RunAsync(cypher, parameters ?? new { })).ConsumeAsync(); });

    private Task<List<IRecord>> Rows(string cypher, object? parameters = null) =>
        fixture.TransactionRunner.ReadAsync(async runner => await (await runner.RunAsync(cypher, parameters ?? new { })).ToListAsync());

    private async Task<long> Count(string pattern, object? parameters = null) =>
        ValueExtensions.As<long>((await Rows("MATCH " + pattern + " RETURN count(*) AS n", parameters)).Single()["n"]);

    private async Task<IReadOnlyDictionary<string, object>> Node(string label, string where, object? parameters = null) =>
        ValueExtensions.As<INode>((await Rows($"MATCH (n:{label}) WHERE {where} RETURN n", parameters)).Should().ContainSingle().Subject["n"]).Properties;

    private IIdentityProofRepository Repository() => new Neo4jIdentityProofRepository(fixture.TransactionRunner,
        Microsoft.Extensions.Options.Options.Create(new Neo4jOptions { Extensions = { "identity-evidence" } }));

    /// <summary>A decision with two revisions, as identity storage lays them out.</summary>
    private Task SeedDecision(string owner = Owner, string id = "decision-1", int revision = 2) => Write("""
        CREATE (d:IdentityDecision {id: $id, owner_scope: 'owned:' + $owner, owner_id: $owner, identity_observation_key: $id + '-key', identity_revision: $revision}),
               (v1:IdentityDecisionRevision {id: $id + '-r1', owner_scope: 'owned:' + $owner, owner_id: $owner, identity_revision: 1}),
               (v2:IdentityDecisionRevision {id: $id + '-r2', owner_scope: 'owned:' + $owner, owner_id: $owner, identity_revision: 2}),
               (d)-[:HAS_IDENTITY_REVISION]->(v1), (d)-[:HAS_IDENTITY_REVISION]->(v2)
        """, new { owner, id, revision });

    private static IdentityMentionRecord Mention(string messageId = "source", string? decisionId = null, string? heldId = null) => new()
    {
        MessageId = messageId, SessionId = "scenario", Said = Said, SaidCanonical = "ana", SaidForm = "given_name", QuoteStart = AnaAt, QuoteEnd = AnaAt + Said.Length,
        Written = "Ana Ruiz", WrittenDiffers = true, SpeakerRole = "user", Descriptor = "from the bakery", DescriptorKind = "place",
        DescriptorStart = 10, DescriptorEnd = 25, DescriptorMessageId = messageId, SaidAtUtc = Noon, CreatedAtUtc = Noon, DecisionId = decisionId, HeldRecordId = heldId,
    };

    private static IdentityDecisionProof Proof(int rank = 3, string proofClass = "proved", string? chosen = "ana-own") => new()
    {
        ProofClass = proofClass, Outcome = proofClass == "open" ? "held" : "linked", ProofBasis = "full_name_one_holder", DeciderKind = "rule", DeciderName = "full-name/v1",
        AuthorityRank = rank, ChosenEntityId = proofClass == "open" ? null : chosen, ChosenScore = 4.5, Estimate = 0.9, Margin = 0.6, ScoreProfile = "v1", WidenedTo = "turn",
        WouldChange = ["host_key", "user_answer"], CandidatesTruncated = false, SaidCanonical = "ana", DecidedAtUtc = Noon, Trigger = "ingest", TriggerRef = "source",
    };

    [Fact]
    public async Task Migration_0009_creates_every_constraint_and_index_of_the_design_and_can_run_again()
    {
        new IdentityEvidenceSchemaExtension().Version.Should().Be(9);
        new IdentityEvidenceSchemaExtension().MigrationScripts.Should().EndWith("0009_proof_classes.cypher");
        var constraints = (await Rows("SHOW CONSTRAINTS YIELD name RETURN name")).Select(row => ValueExtensions.As<string>(row["name"])).ToList();
        constraints.Should().Contain(["identity_mention_id", "identity_hypothesis_id", "identity_descriptor_id", "closure_premise_id"]);
        var indexes = (await Rows("SHOW INDEXES YIELD name RETURN name")).Select(row => ValueExtensions.As<string>(row["name"])).ToList();
        indexes.Should().Contain(["identity_mention_said", "identity_mention_message", "identity_mention_session", "identity_hypothesis_decision",
            "identity_descriptor_entity", "closure_premise_closed", "identity_decision_said"]);
        var about = (await Rows("SHOW INDEXES YIELD name, labelsOrTypes, properties WHERE name STARTS WITH 'identity_mention_' OR name = 'identity_decision_said' " +
            "RETURN name, labelsOrTypes, properties")).ToDictionary(row => ValueExtensions.As<string>(row["name"]),
            row => ValueExtensions.As<List<string>>(row["labelsOrTypes"]).Single() + "(" + string.Join(",", ValueExtensions.As<List<string>>(row["properties"])) + ")");
        about["identity_mention_said"].Should().Be("IdentityMention(owner_scope,said_canonical)");
        about["identity_mention_message"].Should().Be("IdentityMention(owner_scope,message_id)");
        about["identity_mention_session"].Should().Be("IdentityMention(owner_scope,session_id)");
        about["identity_decision_said"].Should().Be("IdentityDecision(owner_scope,said_canonical)");

        // Every statement is IF NOT EXISTS: a second run changes nothing.
        foreach (var statement in (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Schema/Migrations/ext/identity-evidence/0009_proof_classes.cypher")))
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await Write(statement);
        ValueExtensions.As<long>((await Rows("SHOW CONSTRAINTS YIELD name RETURN count(*) AS n")).Single()["n"]).Should().Be(constraints.Count);

        // The unique constraints hold: one node per id.
        await Write("CREATE (:IdentityMention {id: 'dup'})");
        await this.Invoking(test => test.Write("CREATE (:IdentityMention {id: 'dup'})")).Should().ThrowAsync<Exception>();
        await Write("CREATE (:ClosurePremise {id: 'dup'})");
        await this.Invoking(test => test.Write("CREATE (:ClosurePremise {id: 'dup'})")).Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task A_mention_is_written_once_with_the_design_s_properties_and_its_links()
    {
        await SeedDecision();
        await Write("CREATE (:UnresolvedMention {id: 'held-1', owner_id: 'pablito', owner_scope: 'owned:pablito'}), " +
                    "(:Fact {id: 'fact-1', owner_id: 'pablito', subject: 'Ana', predicate: 'is', object: 'a friend'})");
        var repository = Repository();
        var mention = Mention(decisionId: "decision-1", heldId: "held-1") with { FactEnds = [new IdentityFactEnd("fact-1", "subject")] };

        var first = await repository.SaveMentionsAsync(Owner, [mention]);
        var again = await repository.SaveMentionsAsync(Owner, [mention with { Written = "Ana Ruiz" }]);

        again.Should().Equal(first, "the id is a hash of scope, message, quote span and said form");
        first.Should().ContainSingle().Which.Should().Be(IdentityProofIds.Mention("owned:pablito", "source", AnaAt, AnaAt + 3, "ana"));
        (await Count("(m:IdentityMention)")).Should().Be(1);
        var props = await Node("IdentityMention", "n.owner_id = 'pablito'");
        props["owner_scope"].Should().Be("owned:pablito");
        props["message_id"].Should().Be("source");
        props["said"].Should().Be("Ana");
        props["said_canonical"].Should().Be("ana");
        props["said_form"].Should().Be("given_name");
        props["quote_start"].Should().Be((long)AnaAt);
        props["quote_end"].Should().Be((long)AnaAt + 3);
        props["said_located"].Should().Be(true);
        props["written"].Should().Be("Ana Ruiz");
        props["written_differs"].Should().Be(true);
        props["speaker_role"].Should().Be("user");
        props["descriptor"].Should().Be("from the bakery");
        props["descriptor_kind"].Should().Be("place");
        props["descriptor_message_id"].Should().Be("source");
        props.Should().ContainKey("said_at").And.ContainKey("created_at");
        // The said form is what the message holds between the offsets.
        Text.Substring(AnaAt, 3).Should().Be((string)props["said"]);
        (await Count("(:IdentityMention)-[:MENTION_IN]->(:Message {id: 'source'})")).Should().Be(1);
        (await Count("(:IdentityMention)-[:MENTION_DECIDED_BY]->(:IdentityDecision {id: 'decision-1'})")).Should().Be(1);
        (await Count("(:IdentityMention)-[:HELD_AS]->(:UnresolvedMention {id: 'held-1'})")).Should().Be(1);
        (await Count("(:Fact {id: 'fact-1'})-[:SAID_END {role: 'subject'}]->(:IdentityMention)")).Should().Be(1);

        var read = (await repository.ListMentionsAsync(Owner, "source")).Should().ContainSingle().Subject;
        read.Id.Should().Be(first[0]);
        read.Said.Should().Be("Ana");
        read.DecisionId.Should().Be("decision-1");
        read.HeldRecordId.Should().Be("held-1");
        read.FactEnds.Should().ContainSingle().Which.Should().Be(new IdentityFactEnd("fact-1", "subject"));
        read.SaidAtUtc.Should().Be(Noon);
        (await repository.ListMentionsAsync(Intruder, "source")).Should().BeEmpty("a mention is read in its owner's scope only");
    }

    [Fact]
    public async Task A_mention_leaves_out_a_link_whose_far_end_is_not_the_owner_s_and_refuses_a_malformed_one()
    {
        await SeedDecision(owner: Intruder, id: "decision-theirs");
        await Write("CREATE (:Fact {id: 'fact-theirs', owner_id: 'intruder', subject: 'Ana', predicate: 'is', object: 'x'})");
        var repository = Repository();

        // The intruder's message, decision and fact are named: nothing is linked, the mention is still written.
        await repository.SaveMentionsAsync(Owner, [Mention(messageId: "intruder-source", decisionId: "decision-theirs") with
            { FactEnds = [new IdentityFactEnd("fact-theirs", "object")] }]);

        (await Count("(m:IdentityMention {owner_id: 'pablito'})")).Should().Be(1);
        (await Count("(:IdentityMention)-[r:MENTION_IN|MENTION_DECIDED_BY|SAID_END|HELD_AS]-()")).Should().Be(0);
        await repository.Invoking(r => r.SaveMentionsAsync(Owner, [Mention() with { Said = "Anna" }])).Should().ThrowAsync<ArgumentException>("the span is shorter than what was said");
        await repository.Invoking(r => r.SaveMentionsAsync(Owner, [Mention() with { SaidForm = "nickname" }])).Should().ThrowAsync<ArgumentException>();
        (await repository.SaveMentionsAsync(Owner, [Mention() with { Said = "Anna", SaidLocated = false, QuoteStart = null, QuoteEnd = null }]))
            .Should().ContainSingle("an unlocated mention keeps the writer's name and no span");
    }

    [Fact]
    public async Task A_decision_gets_its_proof_properties_and_a_lower_rank_cannot_replace_a_higher_one()
    {
        await SeedDecision();
        var repository = Repository();

        (await repository.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof(rank: 3))).Should().BeTrue();

        var decision = await Node("IdentityDecision", "n.id = 'decision-1'");
        decision["proof_class"].Should().Be("proved");
        decision["outcome"].Should().Be("linked");
        decision["proof_basis"].Should().Be("full_name_one_holder");
        decision["decider_kind"].Should().Be("rule");
        decision["decider_name"].Should().Be("full-name/v1");
        decision["authority_rank"].Should().Be(3L);
        decision["chosen_entity_id"].Should().Be("ana-own");
        decision["said_canonical"].Should().Be("ana");
        ValueExtensions.As<List<string>>(decision["would_change"]).Should().Equal("host_key", "user_answer");
        decision.Should().ContainKey("decided_at").And.NotContainKey("trigger");
        var revision = await Node("IdentityDecisionRevision", "n.id = 'decision-1-r2'");
        revision["proof_class"].Should().Be("proved");
        revision["trigger"].Should().Be("ingest");
        revision["trigger_ref"].Should().Be("source");
        (await Node("IdentityDecisionRevision", "n.id = 'decision-1-r1'")).Should().NotContainKey("proof_class", "another revision is left as it was");

        // A model (rank 2) may not replace a rule (rank 3); equal and higher ranks may.
        (await repository.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof(rank: 2, proofClass: "presumed", chosen: "ana-other"))).Should().BeFalse();
        (await Node("IdentityDecision", "n.id = 'decision-1'"))["proof_class"].Should().Be("proved");
        (await Node("IdentityDecisionRevision", "n.id = 'decision-1-r2'"))["proof_class"].Should().Be("proved", "a refused write leaves the revision too");
        (await repository.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof(rank: 6))).Should().BeTrue();
        (await Node("IdentityDecision", "n.id = 'decision-1'"))["authority_rank"].Should().Be(6L);

        // An earlier revision keeps its own state and does not touch the decision.
        (await repository.SaveDecisionProofAsync(Owner, "decision-1", 1, Proof(rank: 1, proofClass: "presumed"))).Should().BeTrue();
        (await Node("IdentityDecisionRevision", "n.id = 'decision-1-r1'"))["proof_class"].Should().Be("presumed");
        (await Node("IdentityDecision", "n.id = 'decision-1'"))["proof_class"].Should().Be("proved");

        // Not the owner's, or no such revision: nothing is written.
        (await repository.SaveDecisionProofAsync(Intruder, "decision-1", 2, Proof())).Should().BeFalse();
        (await repository.SaveDecisionProofAsync(Owner, "decision-1", 3, Proof())).Should().BeFalse();
        // The invariants: held exactly when open, and an open decision chooses nobody.
        await repository.Invoking(r => r.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof() with { Outcome = "held" })).Should().ThrowAsync<ArgumentException>();
        await repository.Invoking(r => r.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof(proofClass: "open") with { ChosenEntityId = "ana-own" })).Should().ThrowAsync<ArgumentException>();
        await repository.Invoking(r => r.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof(rank: 7))).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task A_revision_keeps_one_hypothesis_for_each_candidate_and_one_for_a_new_person()
    {
        await SeedDecision();
        await Write("CREATE (:Entity {id: 'ana-own', name: 'Ana Ruiz', owner_id: 'pablito'}), (:Entity {id: 'ana-shared', name: 'Ana'}), " +
                    "(:Entity {id: 'ana-foreign', name: 'Ana', owner_id: 'intruder'})");
        var repository = Repository();
        var features = new Dictionary<string, object?> { ["f_name_form"] = "given_name", ["f_name_holders"] = 2L, ["f_in_session"] = true, ["f_semantic"] = 0.25 };
        IdentityHypothesisRecord[] candidates =
        [
            new() { Kind = "existing", CandidateEntityId = "ana-own", Rank = 1, Score = 4.5, Estimate = 0.7, Chosen = true, CreatedAtUtc = Noon, Features = features },
            new() { Kind = "existing", CandidateEntityId = "ana-shared", Rank = 2, Score = 2, Estimate = 0.2, CreatedAtUtc = Noon },
            new() { Kind = "existing", CandidateEntityId = "ana-foreign", Rank = 3, Score = 1, Estimate = 0.05, Eligible = false, IneligibleReason = "keys_conflict", CreatedAtUtc = Noon },
            new() { Kind = "new", Rank = 4, Score = 0.5, Estimate = 0.05, CreatedAtUtc = Noon },
        ];

        var ids = await repository.SaveHypothesesAsync(Owner, "decision-1", 2, candidates);
        var again = await repository.SaveHypothesesAsync(Owner, "decision-1", 2, candidates);

        again.Should().Equal(ids);
        ids.Should().Equal(candidates.Select(c => IdentityProofIds.Hypothesis("decision-1", 2, c.CandidateEntityId)));
        (await Count("(h:IdentityHypothesis)")).Should().Be(4);
        (await Count("(:IdentityDecisionRevision {id: 'decision-1-r2'})-[:HAS_HYPOTHESIS]->(:IdentityHypothesis)")).Should().Be(4);
        (await Count("(:IdentityDecisionRevision {id: 'decision-1-r1'})-[:HAS_HYPOTHESIS]->(:IdentityHypothesis)")).Should().Be(0);
        (await Count("(:IdentityHypothesis)-[:HYPOTHESIS_OF]->(e:Entity)")).Should().Be(2, "the owner's identity and the shared one; another owner's is not linked");
        (await Count("(h:IdentityHypothesis {kind: 'new'})-[:HYPOTHESIS_OF]->()")).Should().Be(0);
        (await Count("(h:IdentityHypothesis {chosen: true})")).Should().Be(1);
        var own = await Node("IdentityHypothesis", "n.candidate_entity_id = 'ana-own'");
        own["f_name_holders"].Should().Be(2L);
        own["owner_scope"].Should().Be("owned:pablito");
        own["decision_id"].Should().Be("decision-1");
        own["identity_revision"].Should().Be(2L);
        own.Should().NotContainKey("f_fuzzy", "a feature that was not computed is absent");

        var read = await repository.ListHypothesesAsync(Owner, "decision-1", 2);
        read.Select(h => h.Rank).Should().Equal(1, 2, 3, 4);
        read[0].Features.Should().Contain("f_in_session", true).And.Contain("f_semantic", 0.25);
        read[2].IneligibleReason.Should().Be("keys_conflict");
        (await repository.ListHypothesesAsync(Intruder, "decision-1", 2)).Should().BeEmpty();
        (await repository.SaveHypothesesAsync(Intruder, "decision-1", 2, candidates)).Should().BeEmpty("the decision is not the intruder's");
        (await repository.SaveHypothesesAsync(Owner, "decision-1", 9, candidates)).Should().BeEmpty("there is no such revision");

        await repository.Invoking(r => r.SaveHypothesesAsync(Owner, "decision-1", 2, [candidates[0], candidates[1]]))
            .Should().ThrowAsync<ArgumentException>("a revision has exactly one new-person hypothesis");
        await repository.Invoking(r => r.SaveHypothesesAsync(Owner, "decision-1", 2, [candidates[0], candidates[1] with { Chosen = true }, candidates[3]]))
            .Should().ThrowAsync<ArgumentException>("at most one is chosen");
    }

    [Fact]
    public async Task A_close_keeps_its_premise_and_the_contract_check_counts_it()
    {
        await SeedDecision();
        await Write("""
            CREATE (a:Fact {id: 'old', owner_id: 'pablito', subject: 'Ana', predicate: 'lives in', object: 'Madrid', invalidated_at: datetime('2026-11-09T12:00:00Z')}),
                   (b:Fact {id: 'new', owner_id: 'pablito', subject: 'Ana', predicate: 'lives in', object: 'Lisbon'}),
                   (x:Fact {id: 'theirs', owner_id: 'intruder', subject: 'Ana', predicate: 'lives in', object: 'Porto'}),
                   (a)-[:SUPERSEDED_BY]->(b)
            """);
        var check = new Neo4jIdentityContractCheck(fixture.TransactionRunner, TimeProvider.System);
        (await check.RunAsync(Owner)).Invariants.Single(i => i.Id == "I3").Violations.Should().Be(1, "a closed fact with no premise");
        var repository = Repository();
        var premise = new ClosurePremiseRecord
        {
            ClosedFactId = "old", ClosingFactId = "new", Kind = "reopenable", Source = "Extraction", SameIdentity = "same", JudgeConfidence = 0.8,
            ClosedDecisionId = "decision-1", ClosedDecisionRevision = 2, ClosingDecisionId = "decision-1", ClosingDecisionRevision = 1,
            ClosedClass = "proved", ClosingClass = "presumed", PriorValidUntil = Noon.AddDays(30), PriorValidUntilPrecision = "month",
            PriorValidUntilRecordedAt = Noon, PriorInvalidatedReason = "moved", PriorPeriodKey = "", CreatedAtUtc = Noon,
        };

        var ids = await repository.SaveClosurePremisesAsync(Owner, [premise]);
        var again = await repository.SaveClosurePremisesAsync(Owner, [premise with { State = "standing" }]);

        again.Should().Equal(ids);
        ids.Should().ContainSingle().Which.Should().Be(IdentityProofIds.ClosurePremise("owned:pablito", "old", "new"));
        (await Count("(p:ClosurePremise)")).Should().Be(1);
        (await Count("(:Fact {id: 'old'})-[:CLOSED_ON]->(p:ClosurePremise)-[:CLOSED_BY]->(:Fact {id: 'new'})")).Should().Be(1);
        (await Count("(:ClosurePremise)-[:RELIED_ON {side: 'closed', identity_revision: 2}]->(:IdentityDecision {id: 'decision-1'})")).Should().Be(1);
        (await Count("(:ClosurePremise)-[:RELIED_ON {side: 'closing', identity_revision: 1}]->(:IdentityDecision {id: 'decision-1'})")).Should().Be(1);
        (await Count("(:Fact {id: 'old'})-[:SUPERSEDED_BY]->(:Fact {id: 'new'})")).Should().Be(1, "the supersession is as it was");
        var props = await Node("ClosurePremise", "n.owner_id = 'pablito'");
        props["owner_scope"].Should().Be("owned:pablito");
        props["kind"].Should().Be("reopenable");
        props["state"].Should().Be("standing");
        props["same_identity"].Should().Be("same");
        props["closed_class"].Should().Be("proved");
        props["prior_valid_until_precision"].Should().Be("month");
        props["prior_invalidated_reason"].Should().Be("moved");
        props["judge_confidence"].Should().Be(0.8);
        props.Should().ContainKey("prior_valid_until").And.ContainKey("prior_valid_until_recorded_at").And.NotContainKey("reopened_at");
        (await check.RunAsync(Owner)).Invariants.Single(i => i.Id == "I3").Violations.Should().Be(0, "the closed fact now has its premise");

        var read = (await repository.ListClosurePremisesAsync(Owner, "old")).Should().ContainSingle().Subject;
        read.Id.Should().Be(ids[0]);
        read.Kind.Should().Be("reopenable");
        read.ClosedDecisionRevision.Should().Be(2);
        read.ClosingDecisionRevision.Should().Be(1);
        read.PriorValidUntil.Should().Be(Noon.AddDays(30));
        read.PriorValidUntilRecordedAt.Should().Be(Noon);
        read.JudgeConfidence.Should().Be(0.8);
        (await repository.ListClosurePremisesAsync(Intruder, "old")).Should().BeEmpty();

        // A premise needs both facts to be the owner's.
        (await repository.SaveClosurePremisesAsync(Owner, [premise with { ClosingFactId = "theirs" }])).Should().BeEmpty();
        (await repository.SaveClosurePremisesAsync(Intruder, [premise])).Should().BeEmpty();
        (await Count("(p:ClosurePremise)")).Should().Be(1);
        await repository.Invoking(r => r.SaveClosurePremisesAsync(Owner, [premise with { Kind = "soft" }])).Should().ThrowAsync<ArgumentException>();
        await repository.Invoking(r => r.SaveClosurePremisesAsync(Owner, [premise with { ClosedDecisionRevision = null }])).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task The_contract_check_counts_a_decision_with_a_proof_class_as_classed()
    {
        await SeedDecision();
        var check = new Neo4jIdentityContractCheck(fixture.TransactionRunner, TimeProvider.System);
        (await check.RunAsync(Owner)).Invariants.Single(i => i.Id == "I2").Violations.Should().Be(1);

        await Repository().SaveDecisionProofAsync(Owner, "decision-1", 2, Proof());

        (await check.RunAsync(Owner)).Invariants.Single(i => i.Id == "I2").Violations.Should().Be(0);
    }

    [Fact]
    public async Task Nothing_is_written_when_the_identity_extension_is_off()
    {
        await SeedDecision();
        var off = new Neo4jIdentityProofRepository(fixture.TransactionRunner, Microsoft.Extensions.Options.Options.Create(new Neo4jOptions()));

        off.IsEnabled.Should().BeFalse();
        (await off.SaveMentionsAsync(Owner, [Mention()])).Should().BeEmpty();
        (await off.SaveDecisionProofAsync(Owner, "decision-1", 2, Proof())).Should().BeFalse();
        // Only the seeded decision exists: no new label, edge type or decision property.
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
    }

    // ── owner data: export, import, erase ───────────────────────────────────────────────

    /// <summary>One owner's store with a real decision, two facts (one closed), and one of each new node with its links.</summary>
    private async Task<(ServiceProvider Host, IServiceProvider Services)> SeedOwnerAsync()
    {
        var host = Host(); var services = host.CreateScope().ServiceProvider;
        await services.GetRequiredService<IEntityRepository>().UpsertAsync(new()
        { EntityId = "ana-own", Name = "Ana Ruiz", Type = "PERSON", OwnerId = Owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch });
        var message = new Message { MessageId = "source", ConversationId = "conversation", SessionId = "scenario", Role = "user", Content = Text, TimestampUtc = Noon };
        var input = new UnifiedExtractionResult
        {
            Entities = [new ExtractedEntity { Name = "Bruno", Type = "PERSON", Confidence = 1 }],
            Facts = [new ExtractedFact { Subject = "Bruno", Predicate = "lives in", Object = "Madrid", Confidence = 1 },
                     new ExtractedFact { Subject = "Bruno", Predicate = "lives in", Object = "Lisbon", Confidence = 1 }],
        };
        var staged = await services.GetRequiredService<IExtractionStage>().ProcessUnifiedAsync([message], input, ExtractionTypes.All, MemoryScope.For(Owner, false));
        await services.GetRequiredService<IPersistenceStage>().PersistAsync(staged, Owner);
        var old = ValueExtensions.As<string>((await Rows("MATCH (f:Fact {owner_id:'pablito', object:'Madrid'}) RETURN f.id AS id")).Single()["id"]);
        var current = ValueExtensions.As<string>((await Rows("MATCH (f:Fact {owner_id:'pablito', object:'Lisbon'}) RETURN f.id AS id")).Single()["id"]);
        var decision = await Rows("MATCH (d:IdentityDecision {owner_id:'pablito'}) RETURN d.id AS id, d.identity_revision AS revision ORDER BY id LIMIT 1");
        var decisionId = ValueExtensions.As<string>(decision.Single()["id"]); var revision = (int)ValueExtensions.As<long>(decision.Single()["revision"]);
        await Write("MATCH (a:Fact {id: $old}), (b:Fact {id: $current}) SET a.invalidated_at = datetime('2026-11-10T12:00:00Z') MERGE (a)-[:SUPERSEDED_BY]->(b)", new { old, current });

        var repository = Repository();
        await repository.SaveMentionsAsync(Owner, [Mention(decisionId: decisionId) with { FactEnds = [new IdentityFactEnd(old, "subject"), new IdentityFactEnd(current, "subject")] }]);
        await repository.SaveDecisionProofAsync(Owner, decisionId, revision, Proof());
        await repository.SaveHypothesesAsync(Owner, decisionId, revision,
        [
            new IdentityHypothesisRecord { Kind = "existing", CandidateEntityId = "ana-own", Rank = 1, Score = 4.5, Estimate = 0.8, Chosen = true, CreatedAtUtc = Noon,
                Features = new Dictionary<string, object?> { ["f_name_form"] = "given_name", ["f_name_holders"] = 1L } },
            new IdentityHypothesisRecord { Kind = "new", Rank = 2, Score = 1, Estimate = 0.2, CreatedAtUtc = Noon },
        ]);
        await repository.SaveClosurePremisesAsync(Owner,
        [
            new ClosurePremiseRecord
            {
                ClosedFactId = old, ClosingFactId = current, Kind = "reopenable", Source = "Extraction", SameIdentity = "same", ClosedDecisionId = decisionId,
                ClosedDecisionRevision = revision, ClosingDecisionId = decisionId, ClosingDecisionRevision = revision, ClosedClass = "proved", ClosingClass = "proved",
                PriorValidUntil = Noon.AddDays(30), PriorValidUntilPrecision = "month", PriorValidUntilRecordedAt = Noon, PriorInvalidatedReason = "moved", CreatedAtUtc = Noon,
            },
        ]);
        return (host, services);
    }

    private static readonly string[] NewLabels = ["IdentityMention", "IdentityHypothesis", "ClosurePremise"];

    private async Task<Dictionary<string, long>> Counts(string owner)
    {
        var counts = new Dictionary<string, long>();
        foreach (var label in NewLabels) counts[label] = await Count($"(n:{label} {{owner_id: $owner}})", new { owner });
        foreach (var type in new[] { "MENTION_DECIDED_BY", "SAID_END", "HAS_HYPOTHESIS", "HYPOTHESIS_OF", "CLOSED_ON", "CLOSED_BY", "RELIED_ON", "MENTION_IN" })
            counts[type] = await Count($"(a)-[r:{type}]->(b) WHERE coalesce(a.owner_id, b.owner_id) = $owner", new { owner });
        counts["decision_proof"] = await Count("(d:IdentityDecision {owner_id: $owner}) WHERE d.proof_class IS NOT NULL", new { owner });
        counts["revision_proof"] = await Count("(d:IdentityDecisionRevision {owner_id: $owner}) WHERE d.proof_class IS NOT NULL", new { owner });
        return counts;
    }

    [Fact]
    public async Task Export_and_import_carry_every_new_node_and_link_to_another_owner_and_erase_leaves_none()
    {
        var (host, services) = await SeedOwnerAsync();
        using var _ = host;
        var source = await Counts(Owner);
        source.Should().Contain([new("IdentityMention", 1), new("IdentityHypothesis", 2), new("ClosurePremise", 1), new("SAID_END", 2), new("HAS_HYPOTHESIS", 2),
            new("HYPOTHESIS_OF", 1), new("CLOSED_ON", 1), new("CLOSED_BY", 1), new("RELIED_ON", 2), new("MENTION_DECIDED_BY", 1), new("MENTION_IN", 1),
            new("decision_proof", 1), new("revision_proof", 1)]);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync(Owner)))!;
        file.IdentityState!.Nodes.Count(n => n.Label == "IdentityMention").Should().Be(1);
        file.IdentityState.Nodes.Count(n => n.Label == "IdentityHypothesis").Should().Be(2);
        file.IdentityState.Nodes.Count(n => n.Label == "ClosurePremise").Should().Be(1);
        file.IdentityState.Edges.Where(e => e.Type == "MENTION_IN").Should().BeEmpty("a message is not part of the owner's memory");

        await owners.ImportAsync(file, "copy-owner");

        var copy = await Counts("copy-owner");
        copy.Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value)
            .Should().BeEquivalentTo(source.Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value), "every node, link and decision property comes across");
        copy["MENTION_IN"].Should().Be(0, "the message is another owner's, so the copy's mention is not linked to it");
        // Properties round-trip, apart from the ids and the owner.
        var from = await Node("IdentityMention", "n.owner_id = 'pablito'"); var to = await Node("IdentityMention", "n.owner_id = 'copy-owner'");
        foreach (var name in new[] { "said", "said_canonical", "said_form", "quote_start", "quote_end", "said_located", "written", "written_differs", "speaker_role",
                     "descriptor", "descriptor_kind", "descriptor_start", "descriptor_end", "said_at", "created_at" })
            to[name].Should().Be(from[name], name);
        to["owner_scope"].Should().Be("owned:copy-owner");
        to["id"].Should().Be(IdentityProofIds.Mention("owned:copy-owner", (string)to["message_id"], AnaAt, AnaAt + 3, "ana"), "the id follows its content");
        to["id"].Should().NotBe(from["id"]);
        var fromPremise = await Node("ClosurePremise", "n.owner_id = 'pablito'"); var toPremise = await Node("ClosurePremise", "n.owner_id = 'copy-owner'");
        foreach (var name in new[] { "kind", "state", "source", "closed_decision_revision", "closing_decision_revision", "closed_class", "closing_class", "same_identity",
                     "prior_valid_until", "prior_valid_until_precision", "prior_valid_until_recorded_at", "prior_invalidated_reason", "created_at" })
            toPremise[name].Should().Be(fromPremise[name], name);
        toPremise["id"].Should().Be(IdentityProofIds.ClosurePremise("owned:copy-owner", (string)toPremise["closed_fact_id"], (string)toPremise["closing_fact_id"]));
        (await Count("(f:Fact {owner_id:'copy-owner'})-[:CLOSED_ON]->(p:ClosurePremise {owner_id:'copy-owner'})-[:CLOSED_BY]->(g:Fact {owner_id:'copy-owner'})")).Should().Be(1);
        (await Count("(:ClosurePremise {owner_id:'copy-owner'})-[r:RELIED_ON {side:'closed'}]->(d:IdentityDecision {owner_id:'copy-owner'}) WHERE r.identity_revision = $revision",
            new { revision = fromPremise["closed_decision_revision"] })).Should().Be(1);
        (await Count("(:Fact {owner_id:'copy-owner'})-[:SAID_END {role:'subject'}]->(:IdentityMention {owner_id:'copy-owner'})")).Should().Be(2);
        var hypothesis = await Node("IdentityHypothesis", "n.owner_id = 'copy-owner' AND n.kind = 'existing'");
        hypothesis["rank"].Should().Be(1L); hypothesis["f_name_holders"].Should().Be(1L); hypothesis["chosen"].Should().Be(true);
        hypothesis["decision_id"].Should().Be((await Node("IdentityDecision", "n.owner_id = 'copy-owner'"))["id"]);
        (await Node("IdentityDecision", "n.owner_id = 'copy-owner'"))["proof_class"].Should().Be("proved");
        (await Count("(a)-[r]-(b) WHERE a.owner_id = 'copy-owner' AND b.owner_id = 'pablito'")).Should().Be(0);

        // Erase: the source owner's new nodes go, the copy's stay; erasing the copy leaves none anywhere.
        await owners.EraseAsync(Owner);
        (await Counts(Owner)).Values.Should().OnlyContain(count => count == 0);
        (await Counts("copy-owner")).Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value)
            .Should().BeEquivalentTo(source.Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value));
        await owners.EraseAsync("copy-owner");
        (await Count("(n) WHERE any(l IN labels(n) WHERE l IN ['IdentityMention', 'IdentityHypothesis', 'IdentityDescriptor', 'ClosurePremise'])")).Should().Be(0);
    }

    [Fact]
    public async Task Export_erase_import_into_the_same_owner_brings_everything_back_but_the_message_link()
    {
        var (host, services) = await SeedOwnerAsync();
        using var _ = host;
        var source = await Counts(Owner);
        var owners = services.GetRequiredService<IMemoryOwnerDataService>();
        var file = JsonSerializer.Deserialize<OwnerMemoryExport>(JsonSerializer.Serialize(await owners.ExportAsync(Owner)))!;

        await owners.EraseAsync(Owner);
        (await Counts(Owner)).Values.Should().OnlyContain(count => count == 0, "erase leaves no new node, link or decision property");
        await IdentityTargetSchema.AssertNoTargetSchemaAsync(fixture.TransactionRunner);
        await owners.ImportAsync(file, Owner);

        var back = await Counts(Owner);
        back.Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value)
            .Should().BeEquivalentTo(source.Where(pair => pair.Key != "MENTION_IN").ToDictionary(pair => pair.Key, pair => pair.Value));
        back["MENTION_IN"].Should().Be(0, "the erase took the message with it");
    }

    [Fact]
    public async Task Deleting_the_message_removes_the_mentions_said_in_it()
    {
        await SeedDecision();
        var repository = Repository();
        await repository.SaveMentionsAsync(Owner, [Mention()]);
        await repository.SaveMentionsAsync(Intruder, [Mention(messageId: "intruder-source")]);

        using var host = Host(); using var scope = host.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<IMessageRepository>().DeleteAsync("source", cascade: true)).Should().BeTrue();

        (await Count("(m:IdentityMention {owner_id:'pablito'})")).Should().Be(0);
        (await Count("(m:IdentityMention {owner_id:'intruder'})")).Should().Be(1, "a mention said in another message stays");
    }
}
