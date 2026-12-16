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
using NSubstitute;

namespace AgentMemory.Tests.Integration.Repositories;

[Collection("Neo4j Integration")]
[Trait("Category", "Integration")]
public sealed class IdentityEvidenceIntegrationTests : IAsyncLifetime
{
    private readonly Neo4jIntegrationFixture _fixture;
    private readonly Neo4jIdentityEvidenceRepository _identity;
    private readonly Neo4jEntityRepository _entities;
    public IdentityEvidenceIntegrationTests(Neo4jIntegrationFixture fixture)
    {
        _fixture = fixture;
        var options = new Neo4jOptions(); options.Extensions.Add("identity-evidence");
        _identity = new(fixture.TransactionRunner, Options.Create(options));
        _entities = new(fixture.TransactionRunner, NullLogger<Neo4jEntityRepository>.Instance);
    }
    public async Task InitializeAsync()
    {
        await _fixture.CleanDatabaseAsync();
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
            "Schema/Migrations/ext/identity-evidence/0001_identity_evidence.cypher"));
        foreach (var statement in migration.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            await _fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(statement); });
    }
    public Task DisposeAsync() => Task.CompletedTask;
    private Task<Entity> Seed(string name, string? owner = "pablito", string type = "PERSON", string? canonical = null) => _entities.UpsertAsync(new Entity
    { EntityId = Guid.NewGuid().ToString("N"), Name = name, CanonicalName = canonical, Type = type, OwnerId = owner, Confidence = 1, CreatedAtUtc = DateTimeOffset.UtcNow });
    private static VerifiedIdentityKey Key(string id = "42", string source = "directory:42") => new()
    { Namespace = "staff", Authority = "directory", SourceId = source, Values = new Dictionary<string, string> { ["employee_id"] = id, ["ignored"] = "context" } };
    private static IdentityCandidateQuery Query(string name = "Jose", string? owner = "pablito", int limit = 12) => new()
    { Name = name, Type = "PERSON", OwnerId = owner, Limit = limit };

    [Fact]
    public async Task Verified_key_lookup_uses_only_the_configured_components_and_round_trips_provenance()
    {
        var entity = await Seed("José García");
        await _identity.AssertKeyAsync(entity.EntityId, Key(), ["employee_id"], "pablito");
        var result = await _identity.FindExactCandidatesAsync(Query("unrelated spelling") with
        { VerifiedKeys = [Key() with { Values = new Dictionary<string, string> { ["employee_id"] = "42" } }], IdentityProperties = ["employee_id"] });
        result.ExactIdentityLookupComplete.Should().BeTrue();
        var candidate = result.Candidates.Should().ContainSingle().Subject;
        candidate.Entity.EntityId.Should().Be(entity.EntityId);
        candidate.VerifiedKeys.Should().ContainSingle().Which.Values.Keys.Should().Equal("employee_id");
        candidate.VerifiedKeys[0].Authority.Should().Be("directory");
        candidate.VerifiedKeys[0].SourceId.Should().Be("directory:42");
        candidate.EvidenceVersion.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData(null, false, 1)]
    [InlineData("pablito", false, 1)]
    [InlineData("pablito", true, 2)]
    [InlineData("*", false, 1)]
    public async Task Exact_lookup_enforces_owner_and_shared_visibility(string? owner, bool includeShared, int expected)
    {
        foreach (var o in new string?[] { null, "pablito", "other", "*" }) await Seed("Jose", o);
        var result = await _identity.FindExactCandidatesAsync(Query(owner: owner) with { IncludeShared = includeShared });
        result.Candidates.Should().HaveCount(expected);
        result.Candidates.Should().OnlyContain(c => c.Entity.OwnerId == owner || includeShared && c.Entity.OwnerId == null);
    }

    /// <summary>
    /// ER-ADJUDICATOR-BOUND-SOURCES: a confirmed mention adds no source to its target, so the candidate carries the turns its
    /// live bound facts were said in, newest binding first and at most four; an invalidated fact and another owner's
    /// binding give none.
    /// </summary>
    [Fact]
    public async Task A_candidate_carries_the_source_turns_of_its_live_bound_facts_newest_first()
    {
        var esi = await Seed("Esi");
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            foreach (var (fact, scope, sources, minutes, invalidated) in new (string, string, string[], int, bool)[]
            {
                ("f1", "owned:pablito", ["m1"], 1, false), ("f2", "owned:pablito", ["m2", "m1"], 2, false),
                ("f3", "owned:pablito", ["m3"], 3, true), ("f4", "owned:other", ["m4"], 4, false),
                ("f5", "owned:pablito", ["m5"], 5, false), ("f6", "owned:pablito", ["m6"], 6, false), ("f7", "owned:pablito", ["m7"], 7, false),
            })
                await runner.RunAsync("""
                    MATCH (e:Entity {id: $entityId})
                    CREATE (f:Fact {id: $fact, owner_id: 'pablito', subject: 'Esi', predicate: 'swears by', object: 'Woodin',
                        source_message_ids: $sources})
                    SET f.invalidated_at = CASE WHEN $invalidated THEN datetime() ELSE null END
                    CREATE (b:IdentityFactBinding {id: 'b-' + $fact, owner_scope: $scope, identity_source_ids: $sources,
                        created_at: datetime('2026-11-27T10:00:00Z') + duration({minutes: $minutes})})
                    CREATE (f)-[:HAS_IDENTITY_BINDING]->(b)-[:RESOLVES_TO]->(e)
                    """, new { entityId = esi.EntityId, fact, scope, sources, minutes, invalidated });
        });

        var candidate = (await _identity.FindExactCandidatesAsync(Query("Esi"))).Candidates.Should().ContainSingle().Subject;

        candidate.BoundSourceIds.Should().Equal("m7", "m6", "m5", "m2");
        await _fixture.TransactionRunner.WriteAsync(runner => runner.RunAsync(
            "MATCH (f:Fact {id:'f7'}) SET f.source_message_ids = ['replacement']"));
        var current = (await _identity.FindExactCandidatesAsync(Query("Esi"))).Candidates.Should().ContainSingle().Subject;
        current.BoundSourceIds.Should().Equal("m6", "m5", "m2", "m1");
    }

    /// <summary>
    /// LINK-PROFILE: the candidate carries its own live facts as they are ("subject | predicate | object", newest first), the
    /// profile the gated candidates' reader is shown: facts bound to it, never facts whose text merely holds its name; an
    /// invalidated fact and another owner's binding give none.
    /// </summary>
    [Fact]
    public async Task A_candidate_carries_its_own_live_facts_as_they_are_newest_first()
    {
        var kofi = await Seed("Kofi");
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            foreach (var (fact, scope, predicate, @object, minutes, invalidated) in new (string, string, string, string, int, bool)[]
            {
                ("k1", "owned:pablito", "lives in", "Leeds", 1, false), ("k2", "owned:pablito", "coaches", "the under-12s", 2, false),
                ("k3", "owned:pablito", "works at", "the old bakery", 3, true), ("k4", "owned:other", "plays", "five-a-side", 4, false),
            })
                await runner.RunAsync("""
                    MATCH (e:Entity {id: $entityId})
                    CREATE (f:Fact {id: $fact, owner_id: 'pablito', subject: 'Kofi', predicate: $predicate, object: $object,
                        source_message_ids: ['m-' + $fact],
                        created_at: datetime('2026-12-03T01:00:00Z') + duration({minutes: $minutes})})
                    SET f.invalidated_at = CASE WHEN $invalidated THEN datetime() ELSE null END
                    CREATE (b:IdentityFactBinding {id: 'b-' + $fact, owner_scope: $scope, identity_source_ids: ['m-' + $fact],
                        created_at: datetime('2026-12-03T01:00:00Z') + duration({minutes: $minutes})})
                    CREATE (f)-[:HAS_IDENTITY_BINDING]->(b)-[:RESOLVES_TO]->(e)
                    """, new { entityId = kofi.EntityId, fact, scope, predicate, @object, minutes, invalidated });
        });
        // An unbound fact whose text holds the name is no part of the profile.
        await _fixture.TransactionRunner.WriteAsync(runner => runner.RunAsync(
            "CREATE (:Fact {id: 'k5', owner_id: 'pablito', subject: 'Kofi', predicate: 'sells', object: 'coffee', created_at: datetime()})"));

        var candidate = (await _identity.FindExactCandidatesAsync(Query("Kofi"))).Candidates.Should().ContainSingle().Subject;

        candidate.KnownFacts.Should().Equal("Kofi | coaches | the under-12s", "Kofi | lives in | Leeds");
        candidate.SourceTexts.Should().BeEmpty("the seeded entity names no source message");
        await _fixture.TransactionRunner.WriteAsync(runner => runner.RunAsync("""
            MATCH (f:Fact {id:'k2'}), (e:Entity {id:$id})
            SET f.source_message_ids = ['replacement']
            CREATE (f)-[:ABOUT]->(e)
            """, new { id = kofi.EntityId }));
        var current = (await _identity.FindExactCandidatesAsync(Query("Kofi"))).Candidates.Should().ContainSingle().Subject;
        current.KnownFacts.Should().Equal("Kofi | lives in | Leeds");
    }

    [Fact]
    public async Task Duplicate_exact_matches_report_truncation_before_context_hydration()
    {
        for (var i = 0; i < 4; i++) await Seed("Jose");
        var result = await _identity.FindExactCandidatesAsync(Query(limit: 2));
        result.Candidates.Should().HaveCount(2);
        result.ExactIdentityLookupComplete.Should().BeFalse();
    }

    [Fact]
    public async Task Backed_aliases_and_name_namespaces_are_exact_and_preserve_the_primary_name()
    {
        var entity = await Seed("José García");
        await _identity.AssertAliasAsync(entity.EntityId, new() { Surface = "Pepe", Namespace = "staff", SourceId = "review:1" }, "human", "pablito");
        await _identity.AssertNameNamespaceAsync(entity.EntityId, "staff", "directory", "names:1", "pablito");
        var alias = await _identity.FindExactCandidatesAsync(Query("Pepe") with { NameNamespace = "staff" });
        alias.Candidates.Should().ContainSingle().Which.VerifiedAliases.Should().ContainSingle().Which.SourceId.Should().Be("review:1");
        (await _identity.FindExactCandidatesAsync(Query("pepe") with { NameNamespace = "staff" })).Candidates.Should().BeEmpty();
        (await _identity.FindExactCandidatesAsync(Query("Pepe") with { NameNamespace = "other" })).Candidates.Should().BeEmpty();
        var primary = await _identity.FindExactCandidatesAsync(Query("José García") with { NameNamespace = "staff" });
        primary.Candidates.Should().ContainSingle().Which.NameNamespace.Should().Be("staff");
        (await _entities.GetByIdAsync(entity.EntityId))!.Name.Should().Be("José García");
    }

    [Theory]
    [InlineData("December 12, 2026", "CalendarDate", "gregorian:2026-12-12")]
    [InlineData("9–13 diciembre 2026", "CalendarInterval", "gregorian-range:2026-12-09/2026-12-13")]
    public async Task Calendar_lookup_uses_host_kind_and_normalised_values(string surface, string kind, string key)
    {
        var entity = await Seed(surface, type: "OBJECT");
        await _identity.AssertKindAsync(entity.EntityId, new() { Kind = Enum.Parse<IdentitySubjectKind>(kind), Authority = "calendar", SourceId = "event:1" }, "pablito");
        var result = await _identity.FindExactCandidatesAsync(Query("a different rendering") with { Type = "OBJECT", CalendarKey = key });
        result.Candidates.Should().ContainSingle().Which.VerifiedKind!.Kind.Should().Be(Enum.Parse<IdentitySubjectKind>(kind));
        (await _identity.FindExactCandidatesAsync(Query("a different rendering") with { Type = "OBJECT", CalendarKey = "gregorian:2026-12-03" })).Candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task Conflicting_kind_is_rejected_atomically_and_does_not_poison_existing_evidence()
    {
        var entity = await Seed("2026-12-12", type: "OBJECT");
        await _identity.AssertKindAsync(entity.EntityId, new() { Kind = IdentitySubjectKind.CalendarDate, Authority = "calendar", SourceId = "event:1" }, "pablito");
        var conflict = () => _identity.AssertKindAsync(entity.EntityId, new() { Kind = IdentitySubjectKind.Reference, Authority = "other", SourceId = "product:1" }, "pablito");
        await conflict.Should().ThrowAsync<InvalidOperationException>();
        var result = await _identity.FindExactCandidatesAsync(Query("2026-12-12") with { Type = "OBJECT" });
        result.Candidates.Should().ContainSingle().Which.VerifiedKind!.Kind.Should().Be(IdentitySubjectKind.CalendarDate);
    }

    [Fact]
    public async Task Contradictory_calendar_primary_and_canonical_values_cannot_be_asserted()
    {
        var entity = await Seed("2026-12-12", type: "OBJECT", canonical: "2026-12-03");
        var action = () => _identity.AssertKindAsync(entity.EntityId, new() { Kind = IdentitySubjectKind.CalendarDate, Authority = "calendar", SourceId = "event:1" }, "pablito");
        await action.Should().ThrowAsync<InvalidOperationException>();
        (await _identity.FindExactCandidatesAsync(Query("other") with { Type = "OBJECT", CalendarKey = "gregorian:2026-12-12" })).Candidates.Should().BeEmpty();
    }

    [Fact]
    public async Task Same_assertion_is_idempotent_but_conflicting_keys_remain_visible_for_a_veto()
    {
        var entity = await Seed("Jose");
        await _identity.AssertKeyAsync(entity.EntityId, Key(), ["employee_id"], "pablito");
        await _identity.AssertKeyAsync(entity.EntityId, Key(), ["employee_id"], "pablito");
        await _identity.AssertKeyAsync(entity.EntityId, Key("99", "directory:99"), ["employee_id"], "pablito");
        var result = await _identity.FindExactCandidatesAsync(Query());
        result.Candidates.Should().ContainSingle().Which.VerifiedKeys.Should().HaveCount(2);
        result.Candidates[0].VerifiedKeys.Select(k => k.Values["employee_id"]).Should().BeEquivalentTo("42", "99");
    }

    [Fact]
    public async Task Evidence_overflow_is_explicit_and_never_silently_drops_contradictions()
    {
        var entity = await Seed("Jose");
        for (var i = 0; i < 65; i++)
            await _identity.AssertAliasAsync(entity.EntityId, new() { Surface = "alias " + i, Namespace = "staff", SourceId = "review:" + i }, "human", "pablito");
        var result = await _identity.FindExactCandidatesAsync(Query());
        result.Candidates.Should().ContainSingle().Which.EvidenceComplete.Should().BeFalse();
        result.Candidates[0].VerifiedAliases.Should().HaveCount(64);
    }

    [Fact]
    public async Task Host_cannot_write_another_owner_or_shared_entity_through_an_owned_scope()
    {
        var other = await Seed("Jose", "other"); var shared = await Seed("Jose", null);
        foreach (var id in new[] { other.EntityId, shared.EntityId })
        {
            var action = () => _identity.AssertKeyAsync(id, Key(), ["employee_id"], "pablito");
            await action.Should().ThrowAsync<InvalidOperationException>();
        }
        var result = await _identity.FindExactCandidatesAsync(Query(owner: null));
        result.Candidates.Should().ContainSingle().Which.VerifiedKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task Explicit_compatible_types_are_admitted_without_admitting_unrelated_types()
    {
        await Seed("Jose", type: "CONTACT"); await Seed("Jose", type: "LOCATION");
        (await _identity.FindExactCandidatesAsync(Query())).Candidates.Should().BeEmpty();
        (await _identity.FindExactCandidatesAsync(Query() with { CompatibleTypes = ["CONTACT"] })).Candidates.Should().ContainSingle().Which.Entity.Type.Should().Be("CONTACT");
    }

    [Fact]
    public async Task Approximate_fulltext_and_vector_candidates_are_bounded_and_scoped()
    {
        for (var i = 0; i < 5; i++)
        {
            var entity = await Seed("Jose Garcia " + i);
            await _entities.UpsertAsync(entity with { Embedding = [1, 0, 0, 0] });
        }
        await Seed("Jose Garcia other", "other");
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });
        var lexical = await _identity.FindApproximateCandidatesAsync(Query("Jose Garcia", limit: 2), null);
        lexical.Candidates.Should().HaveCount(2).And.OnlyContain(c => c.Entity.OwnerId == "pablito");
        lexical.Candidates.Should().OnlyContain(c => c.Signals.FuzzySimilarity >= 0 && c.Signals.FuzzySimilarity <= 1);
        var vector = await _identity.FindApproximateCandidatesAsync(Query("unrelated", limit: 2) with { UseFuzzyCandidates = false }, [1, 0, 0, 0]);
        vector.Candidates.Should().HaveCount(2).And.OnlyContain(c => c.Entity.OwnerId == "pablito");
        vector.Candidates.Should().OnlyContain(c => c.Signals.FuzzySimilarity == null && c.Signals.SemanticSimilarity >= -1 && c.Signals.SemanticSimilarity <= 1);
    }

    /// <summary>
    /// ER-OWNER-CROWDING: each route takes a pool of eight times the limit from the store-wide index and keeps this owner's
    /// only afterwards. With more of other owners' namesakes than that pool, all of them closer than this owner's own
    /// near-name, the owner's entity was never proposed, though no other owner's is visible to it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Other_owners_namesakes_do_not_crowd_out_this_owners_own_near_name(bool vector)
    {
        var own = await Seed("Jose Garcia Lopez");
        await _entities.UpsertAsync(own with { Embedding = [0.9f, 0.1f, 0, 0] });
        for (var i = 0; i < 40; i++)
        {
            var other = await Seed("Jose Garcia", "other-" + i);
            await _entities.UpsertAsync(other with { Embedding = [1, 0, 0, 0] });
        }
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });

        var query = Query("Jose Garcia", limit: 2);
        var result = vector
            ? await _identity.FindApproximateCandidatesAsync(query with { UseFuzzyCandidates = false }, [1, 0, 0, 0])
            : await _identity.FindApproximateCandidatesAsync(query, null);

        result.Candidates.Should().ContainSingle().Which.Entity.EntityId.Should().Be(own.EntityId);
    }

    /// <summary>
    /// ER-OWNER-CROWDING, within one owner: the pool is also filtered by type afterwards, so the owner's own entities of
    /// another type, closer to the name, can fill it and leave no candidate of the mention's type.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task This_owners_entities_of_another_type_do_not_crowd_out_one_of_the_mentions_type(bool vector)
    {
        var person = await Seed("Jose Garcia Lopez");
        await _entities.UpsertAsync(person with { Embedding = [0.9f, 0.1f, 0, 0] });
        for (var i = 0; i < 40; i++)
        {
            var place = await Seed("Jose Garcia", type: "LOCATION");
            await _entities.UpsertAsync(place with { Embedding = [1, 0, 0, 0] });
        }
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });

        var query = Query("Jose Garcia", limit: 2);
        var result = vector
            ? await _identity.FindApproximateCandidatesAsync(query with { UseFuzzyCandidates = false }, [1, 0, 0, 0])
            : await _identity.FindApproximateCandidatesAsync(query, null);

        result.Candidates.Should().ContainSingle().Which.Entity.EntityId.Should().Be(person.EntityId);
    }

    /// <summary>
    /// IDENTITY-HARD-CASES D against the real lookup (the second paid check of 24 Nov, ihc2-v2-glm-1 statement 113): one
    /// stored person has a bare first name exactly, two others hold it in longer names. The full-text lookup finds the
    /// longer names, and the plan reviews them with the exact one, so the adjudicator is never offered only one of them.
    /// </summary>
    [Fact]
    public async Task A_bare_name_is_reviewed_against_the_stored_names_that_hold_it()
    {
        var exact = await Seed("Rafa");
        var colleague = await Seed("Rafa from accounts");
        var big = await Seed("big Rafa");
        await Seed("Rafael Ortiz");
        await Seed("Marta");
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });
        var planner = new IdentityPlanner(_identity, Substitute.For<IEmbeddingOrchestrator>(), Substitute.For<IIdGenerator>(), TimeProvider.System,
            IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4 }), useSemanticCandidates: false);

        var plan = await planner.PlanAsync(new ExtractedEntity { Name = "Rafa", Type = "PERSON", Confidence = 1 },
            new EntityIdentityResolutionContext { SourceMessageIds = ["m"] }, MemoryScope.For("pablito", includeShared: false));

        plan.Result.Decision.Should().Be(IdentityDecisionKind.Pending);
        plan.Result.PendingEntityIds.Should().BeEquivalentTo([exact.EntityId, colleague.EntityId, big.EntityId]);
        plan.Result.CanAdjudicate.Should().BeTrue();
    }

    /// <summary>
    /// IDENTITY-FIRSTNAME-NAMESAKES against the real lookup: the writer wrote a first name out as one stored person's full name.
    /// The lookup for that full name must bring the stored person called by the first name alone among the candidates, or the
    /// namesake checks (they read the candidates, no I/O) could not see that the turn's words name two people.
    /// </summary>
    [Fact]
    public async Task A_full_name_s_candidates_include_the_stored_person_called_by_its_first_name_alone()
    {
        var full = await Seed("Inés Varela");
        var bare = await Seed("Inés");
        await Seed("Marta");
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });
        var planner = new IdentityPlanner(_identity, Substitute.For<IEmbeddingOrchestrator>(), Substitute.For<IIdGenerator>(), TimeProvider.System,
            IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4 }), useSemanticCandidates: false);

        var plan = await planner.PlanAsync(new ExtractedEntity { Name = "Inés Varela", Type = "PERSON", Confidence = 1 },
            new EntityIdentityResolutionContext { SourceMessageIds = ["m"] }, MemoryScope.For("pablito", includeShared: false));

        plan.Candidates.Select(c => c.Entity.EntityId).Should().Contain([full.EntityId, bare.EntityId]);
    }

    private Task SeedSourceMessages() => _fixture.TransactionRunner.WriteAsync(async runner =>
    {
        await runner.RunAsync(
            "CREATE (:Conversation {id:'c-own', user_id:'pablito'}), (:Conversation {id:'c-other', user_id:'other'}), (:Conversation {id:'c-shared'}), " +
            "(:Message {id:'own', conversation_id:'c-own', content:'I am leading the billing go-live on December 11.'}), " +
            "(:Message {id:'own-2', conversation_id:'c-own', content:'The go-live kickoff call is at 7 am.'}), " +
            "(:Message {id:'foreign', conversation_id:'c-other', content:'Another owner talks about a go-live.'}), " +
            "(:Message {id:'shared', conversation_id:'c-shared', content:'Shared team calendar.'}), " +
            "(:Message {id:'gone', conversation_id:'c-own', content:'Withdrawn text.', invalidated_at: datetime()})");
    });

    [Theory]
    [InlineData("pablito", false, new[] { "own" })]
    [InlineData("pablito", true, new[] { "own", "shared" })]
    [InlineData(null, false, new[] { "shared" })]
    [InlineData("other", false, new[] { "foreign" })]
    public async Task Candidate_sources_are_read_only_within_the_decision_owner_scope(string? owner, bool includeShared, string[] expected)
    {
        await SeedSourceMessages();
        var sources = await _identity.GetSourcesAsync(["own", "foreign", "shared", "gone", "missing"], owner, includeShared, 5);
        sources.Select(source => source.SourceId).Should().BeEquivalentTo(expected);
        sources.Should().OnlyContain(source => source.OriginIds.SequenceEqual(new[] { source.SourceId }) && source.Text.Length > 0);
        if (expected.Contains("own")) sources.Single(source => source.SourceId == "own").Text.Should().Be("I am leading the billing go-live on December 11.");
    }

    [Fact]
    public async Task Candidate_source_reads_apply_their_limit_in_the_query()
    {
        await SeedSourceMessages();
        (await _identity.GetSourcesAsync(["own", "own-2"], "pablito", false, 1)).Should().ContainSingle();
    }

    [Fact]
    public async Task Context_rooted_candidates_are_the_scoped_same_type_entities_observed_in_the_context_turns()
    {
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("""
                CREATE (ctx:Message {id:'ctx', conversation_id:'c', content:'I lead the go-live.'}),
                       (other:Message {id:'other', conversation_id:'c', content:'Unrelated.'}),
                       (a:Entity {id:'event-a', name:'Acme go-live', type:'EVENT', owner_id:'pablito'})-[:EXTRACTED_FROM]->(ctx),
                       (b:Entity {id:'event-b', name:'Wedding', type:'EVENT', owner_id:'pablito'})-[:EXTRACTED_FROM]->(other),
                       (p:Entity {id:'person', name:'Diego', type:'PERSON', owner_id:'pablito'})-[:EXTRACTED_FROM]->(ctx),
                       (f:Entity {id:'foreign', name:'Acme go-live', type:'EVENT', owner_id:'other'})-[:EXTRACTED_FROM]->(ctx),
                       (o:Entity {id:'identity-observation-k', name:'the launch', type:'EVENT', owner_id:'pablito', identity_observation_key:'k'})-[:EXTRACTED_FROM]->(ctx),
                       (t:Entity {id:'event-t', name:'Billing launch', type:'EVENT', owner_id:'pablito'}),
                       (d:IdentityDecision {id:'identity-decision-k', identity_observation_key:'k', owner_scope:'owned:pablito', owner_id:'pablito'})-[:RESOLVES_TO]->(t)
                """);
        });
        var result = await _identity.FindApproximateCandidatesAsync(new IdentityCandidateQuery
        { Name = "Cutover", Type = "EVENT", OwnerId = "pablito", Limit = 8, UseFuzzyCandidates = false, ContextSourceMessageIds = ["ctx"] }, null);
        result.Candidates.Select(c => c.Entity.EntityId).Should().BeEquivalentTo(["event-a", "event-t"]);
        result.Candidates.Should().OnlyContain(c => c.Signals.ContextRooted);
        _identity.Capabilities.ContextRootedLookup.Should().BeTrue();
    }

    /// <summary>
    /// ER-REFUSE-TO-ASK: the entities a query offers by id (a writer's reference the contract turned away for its name) come
    /// back only within the query's owner scope and types, resolved to their current identity and marked WriterOffered. An id
    /// of another owner never comes back, not even as the shared entity its own decision resolved to; nor does a shared id
    /// for an owner-only query, an entity of another type, or an id that is not stored.
    /// </summary>
    [Fact]
    public async Task Offered_entities_are_read_by_id_within_the_owner_scope_and_resolved_to_their_current_identity()
    {
        await _fixture.TransactionRunner.WriteAsync(async runner =>
        {
            await runner.RunAsync("""
                CREATE (:Entity {id:'person-a', name:'Ignatius Halvard', type:'PERSON', owner_id:'pablito'}),
                       (:Entity {id:'foreign', name:'Ignatius Halvard', type:'PERSON', owner_id:'other'}),
                       (:Entity {id:'shared-person', name:'Ignatius Halvard', type:'PERSON'}),
                       (:Entity {id:'place', name:'Halvard Street', type:'LOCATION', owner_id:'pablito'}),
                       (:Entity {id:'identity-observation-k', name:'Iggy', type:'PERSON', owner_id:'pablito', identity_observation_key:'k'}),
                       (t:Entity {id:'person-t', name:'Ignatius Ostrow', type:'PERSON', owner_id:'pablito'}),
                       (:IdentityDecision {id:'identity-decision-k', identity_observation_key:'k', owner_scope:'owned:pablito', owner_id:'pablito'})-[:RESOLVES_TO]->(t),
                       (:Entity {id:'identity-observation-f', name:'Iggy', type:'PERSON', owner_id:'other', identity_observation_key:'f'}),
                       (s:Entity {id:'shared-target', name:'Ignatius Varn', type:'PERSON'}),
                       (:IdentityDecision {id:'identity-decision-f', identity_observation_key:'f', owner_scope:'owned:other', owner_id:'other'})-[:RESOLVES_TO]->(s)
                """);
        });
        Task<IdentityCandidateSet> Offer(bool includeShared, params string[] ids) => _identity.FindApproximateCandidatesAsync(new IdentityCandidateQuery
        { Name = "Iggy", Type = "PERSON", OwnerId = "pablito", IncludeShared = includeShared, Limit = 8, UseFuzzyCandidates = false, OfferedEntityIds = ids }, null);

        var own = await Offer(false, "person-a", "foreign", "place", "identity-observation-k");
        own.Candidates.Select(c => c.Entity.EntityId).Should().BeEquivalentTo(["person-a", "person-t"]);
        own.Candidates.Should().OnlyContain(c => c.Signals.WriterOffered && !c.Signals.ContextRooted);

        (await Offer(false, "shared-person", "missing")).Candidates.Should().BeEmpty("an owner-only query reads no shared entity");
        var shared = await Offer(true, "shared-person", "identity-observation-f");
        shared.Candidates.Select(c => c.Entity.EntityId).Should().Equal("shared-person");
        _identity.Capabilities.WriterOfferedLookup.Should().BeTrue();
    }

    [Fact]
    public async Task Offered_entities_are_bounded_and_ranked_ahead_of_the_name_routes()
    {
        foreach (var name in new[] { "Iggy Dunmore", "Iggy Brackett", "Iggy Juno" }) await Seed(name);
        var offered = new List<string>();
        foreach (var name in new[] { "Silas Pembry", "Juno Ostrow", "Thaddeus Varn", "Halvard Brackett", "Dunmore Silas" }) offered.Add((await Seed(name)).EntityId);
        await _fixture.TransactionRunner.ReadAsync(async runner => { await runner.RunAsync("CALL db.index.fulltext.awaitEventuallyConsistentIndexRefresh()"); });

        var first = await _identity.FindApproximateCandidatesAsync(Query("Iggy", limit: 1) with { OfferedEntityIds = [offered[0]] }, null);
        first.Candidates.Should().ContainSingle().Which.Entity.EntityId.Should().Be(offered[0], "the entity the writer named is never cut by the name routes");
        first.Candidates[0].Signals.WriterOffered.Should().BeTrue();

        var bounded = await _identity.FindApproximateCandidatesAsync(Query("Iggy", limit: 8) with { UseFuzzyCandidates = false, OfferedEntityIds = offered }, null);
        bounded.Candidates.Select(c => c.Entity.EntityId).Should().BeEquivalentTo(offered.Take(4), "at most four offered ids are read");

        var none = await _identity.FindApproximateCandidatesAsync(Query("Iggy", limit: 8), null);
        none.Candidates.Should().HaveCount(3).And.OnlyContain(c => !c.Signals.WriterOffered, "nothing is offered unless the query offers it");
    }

    [Fact]
    public async Task Candidate_source_reads_refuse_when_the_identity_extension_is_off()
    {
        var disabled = new Neo4jIdentityEvidenceRepository(_fixture.TransactionRunner, Options.Create(new Neo4jOptions()));
        await disabled.Invoking(repository => repository.GetSourcesAsync(["own"], "pablito", false, 1))
            .Should().ThrowAsync<InvalidOperationException>();
    }
}
