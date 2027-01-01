using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// F03 step 0 (CORRECTED-NAME), parked with these tests skipped: with identity on, the corrected-name rename (J-11, <c>RenameOnCorrectedName</c>) is skipped by the
/// persistence stage. These tests state what a corrected name should leave (one live person under the new name, the old kept as an
/// alias, the person's facts bound to them) and, when it does not, say in the failure what the store holds instead. Scripted extraction,
/// no model call.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string F03Parked = "F03 CORRECTED-NAME parked (1 Jan 2027): a known defect this test reproduces; the fix must restate the person's facts under the new name and carry their identity bindings. See strategy F03-rename-bindings.md.";

    private ServiceProvider CorrectedNameHost() =>
        Host(enabled: true, conversationalPolicies: true, configure: services => services.Configure<MemoryOptions>(options =>
        {
            options.Extraction.RenameOnCorrectedName = true;
            options.Extraction.SupersedeReplacedFacts = true;
        }));

    /// <summary>The owner's persons and facts, with each fact's bound persons, as one line each (for the failure message).</summary>
    private async Task<(IReadOnlyList<string> LivePersons, IReadOnlyDictionary<string, string> Aliases, IReadOnlyList<(string Fact, bool Live, string Bound)> Facts, string Dump)> CorrectedNameState() =>
        await fixture.TransactionRunner.ReadAsync(async runner =>
        {
            var persons = await (await runner.RunAsync("""
                MATCH (e:Entity) WHERE e.owner_id = 'pablito' AND e.type = 'PERSON'
                RETURN e.name AS name, coalesce(e.aliases, []) + coalesce(e.identity_surfaces, []) AS aliases, e.invalidated_at IS NULL AS live ORDER BY name
                """)).ToListAsync();
            var facts = await (await runner.RunAsync("""
                MATCH (f:Fact) WHERE f.owner_id = 'pablito'
                OPTIONAL MATCH (f)-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)-[:RESOLVES_TO]->(holder:Entity)
                WITH f, collect(DISTINCT holder.name) AS bound
                RETURN f.subject + ' | ' + f.predicate + ' | ' + f.object AS fact, f.invalidated_at IS NULL AS live, bound ORDER BY fact
                """)).ToListAsync();
            var live = persons.Where(p => ValueExtensions.As<bool>(p["live"])).Select(p => ValueExtensions.As<string>(p["name"])).ToList();
            var aliases = persons.Where(p => ValueExtensions.As<bool>(p["live"])).ToDictionary(p => ValueExtensions.As<string>(p["name"]),
                p => string.Join(",", ValueExtensions.As<List<string>>(p["aliases"])), StringComparer.Ordinal);
            var rows = facts.Select(f => (ValueExtensions.As<string>(f["fact"]), ValueExtensions.As<bool>(f["live"]), string.Join(",", ValueExtensions.As<List<string>>(f["bound"])))).ToList();
            var dump = "persons: " + string.Join("; ", persons.Select(p => $"{ValueExtensions.As<string>(p["name"])} (live {ValueExtensions.As<bool>(p["live"])}, aliases [{string.Join(",", ValueExtensions.As<List<string>>(p["aliases"]))}])"))
                + " || facts: " + string.Join("; ", rows.Select(r => $"{r.Item1} (live {r.Item2}, bound [{r.Item3}])"));
            return ((IReadOnlyList<string>)live, (IReadOnlyDictionary<string, string>)aliases, (IReadOnlyList<(string, bool, string)>)rows, dump);
        });

    [Fact(Skip = F03Parked)]
    public async Task Corrected_name_a_friend_s_corrected_name_leaves_one_person_under_the_new_name_with_her_facts()
    {
        using var host = CorrectedNameHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cn-1", "My friend is called Pruya. Pruya lives in Lisbon."), ("cn-2", "Sorry, my friend's name is Priya, not Pruya."));
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Pruya", Type = "PERSON", Confidence = 0.95 }, new() { Name = "Lisbon", Type = "LOCATION", Confidence = 0.95 }],
            Facts = [new() { Subject = "friend", Predicate = "is called", Object = "Pruya", Confidence = 0.95 },
                     new() { Subject = "Pruya", Predicate = "lives in", Object = "Lisbon", Confidence = 0.95 }],
        }, messageId: "cn-1", content: "My friend is called Pruya. Pruya lives in Lisbon.");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Priya", Type = "PERSON", Confidence = 0.95 }],
            Facts = [new() { Subject = "friend", Predicate = "is called", Object = "Priya", Confidence = 0.95, Replaces = "Pruya" }],
        }, messageId: "cn-2", content: "Sorry, my friend's name is Priya, not Pruya.");

        var state = await CorrectedNameState();

        state.LivePersons.Should().Equal(["Priya"], "the corrected name is the one person's name now. Store: {0}", state.Dump);
        state.Aliases["Priya"].Split(',').Should().Contain("Pruya", "the old spelling stays findable as an alias. Store: {0}", state.Dump);
        state.Facts.Where(f => f.Live && f.Fact.EndsWith("| lives in | Lisbon", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Bound.Should().Be("Priya", "the person's fact stays bound to the renamed person. Store: {0}", state.Dump);
    }

    [Fact(Skip = F03Parked)]
    public async Task Corrected_name_the_user_s_corrected_name_leaves_no_second_person()
    {
        using var host = CorrectedNameHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cu-1", "Hi, I'm Pruya. I live in Lisbon."), ("cu-2", "Sorry, you got my name wrong: it's Priya, not Pruya."));
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Pruya", Type = "PERSON", Confidence = 0.95 }, new() { Name = "Lisbon", Type = "LOCATION", Confidence = 0.95 }],
            Facts = [new() { Subject = "user", Predicate = "is named", Object = "Pruya", Confidence = 0.95 },
                     new() { Subject = "user", Predicate = "lives in", Object = "Lisbon", Confidence = 0.95 }],
        }, messageId: "cu-1", content: "Hi, I'm Pruya. I live in Lisbon.");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Priya", Type = "PERSON", Confidence = 0.95 }],
            Facts = [new() { Subject = "user", Predicate = "is named", Object = "Priya", Confidence = 0.95, Replaces = "Pruya" }],
        }, messageId: "cu-2", content: "Sorry, you got my name wrong: it's Priya, not Pruya.");

        var state = await CorrectedNameState();

        state.LivePersons.Should().NotContain("Pruya", "the user said Pruya was a wrong spelling of their own name. Store: {0}", state.Dump);
        state.LivePersons.Count(name => name is "Priya" or "Pruya").Should().BeLessThanOrEqualTo(1, "one user, not two people. Store: {0}", state.Dump);
    }

    [Fact(Skip = F03Parked)]
    public async Task Corrected_name_the_writer_s_rename_reference_keeps_one_person_who_is_shown_under_the_new_name()
    {
        // The store-aware writer's path (ER-RENAME-CUE): the contract accepts a reference to the stored person under the corrected
        // name when the quote says the new name, a word of the old one and a correction. Identity then resolves the mention to her.
        using var host = CorrectedNameHost(); using var scope = host.CreateScope(); var services = scope.ServiceProvider;
        await StoreContractTurns(("cw-1", "My friend Pruya Shah lives in Lisbon."), ("cw-2", "Sorry, it's Priya Shah, not Pruya."));
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Pruya Shah", Type = "PERSON", Confidence = 0.95 }],
            Facts = [new() { Subject = "Pruya Shah", Predicate = "lives in", Object = "Lisbon", Confidence = 0.95 }],
        }, messageId: "cw-1", content: "My friend Pruya Shah lives in Lisbon.");
        var stored = await services.GetRequiredService<IEntityRepository>().FindLiveByNameAsync("Pruya Shah", null, Scope);
        stored.Should().NotBeNull("turn 1 stored the person");
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = "Priya Shah", Type = "PERSON", Confidence = 0.95,
                Reference = new() { EntityId = stored!.EntityId, Quote = "it's Priya Shah, not Pruya" } }],
            Facts = [],
        }, messageId: "cw-2", content: "Sorry, it's Priya Shah, not Pruya.");

        var state = await CorrectedNameState();

        state.LivePersons.Should().ContainSingle("the correction names the stored person, not a second one. Store: {0}", state.Dump);
        var person = state.LivePersons[0];
        (person + "," + state.Aliases[person]).Split(',').Should().Contain(["Priya Shah", "Pruya Shah"], "both spellings find her. Store: {0}", state.Dump);
        state.Facts.Where(f => f.Live && f.Fact.EndsWith("| lives in | Lisbon", StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Bound.Should().Be(person, "her fact stays bound to her. Store: {0}", state.Dump);
        person.Should().Be("Priya Shah", "the user said the old spelling was wrong, so the person is shown under the new one. Store: {0}", state.Dump);
    }
}
