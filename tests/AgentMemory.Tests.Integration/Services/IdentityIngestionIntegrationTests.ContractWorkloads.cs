using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Neo4j.Driver;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentMemory.Tests.Integration.Services;

/// <summary>
/// B-CONTRACT-1 (design 53, section 6.9): one scripted workload for each of the five identity invariants, counted by
/// <see cref="IIdentityContractCheck"/>. Each workload is a fixed conversation with a scripted writer output and a scripted
/// identity gate: no model call. Each has two tests. "Today" asserts what the check counts on the code as it is, so the
/// instrument runs in CI and any change to the counts is noticed. "Contract" asserts zero violations and is skipped until
/// the build unit that makes it hold; each was seen failing first, and its skip reason says with what.
/// </summary>
public sealed partial class IdentityIngestionIntegrationTests
{
    private const string ContractOwner = "pablito";

    /// <summary>The scripted identity gate: it judges every stored candidate it is shown to be another person.</summary>
    private sealed class ScriptedDifferentGate : IIdentityAdjudicator
    {
        public int Calls { get; private set; }

        public Task<string?> GetDecisionAsync(IdentityAdjudicationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<string?>(request.VerdictReply ? "{\"verdict\":\"different\",\"why\":\"another person\"}" : null);
        }
    }

    private async Task StoreContractTurns(params (string Id, string Text)[] turns)
    {
        foreach (var (id, text) in turns)
            await fixture.TransactionRunner.WriteAsync(async runner => { await runner.RunAsync(
                "MATCH (c:Conversation {id:'conversation'}) CREATE (m:Message {id:$id, conversation_id:'conversation', content:$text, " +
                "session_id:'scenario', role:'user', timestamp:datetime('2026-11-09T12:00:00Z')}), (c)-[:HAS_MESSAGE]->(m)", new { id, text }); });
    }

    private static UnifiedExtractionResult Said(string name, string predicate, string obj, ExtractedEntityReference? reference = null,
        bool entity = true) => new()
    {
        Entities = entity ? [new() { Name = name, Type = "PERSON", Confidence = 1, Reference = reference }] : [],
        Facts = [new() { Subject = name, Predicate = predicate, Object = obj, Confidence = 1 }]
    };

    private static Task<IdentityContractReport> Contract(IServiceProvider services) =>
        services.GetRequiredService<IIdentityContractCheck>().RunAsync(ContractOwner);

    private ServiceProvider ContractHost(IIdentityAdjudicator? gate = null) =>
        Host(conversationalPolicies: true, adjudicator: gate, configure: services => services.AddIdentityContractCheck());

    // ── I1: what was said is kept as said ──

    /// <summary>
    /// A first name said alone for a stored full name, a pronoun, and a name that occurs twice in one message. The writer
    /// names the stored person by the stored full name in the first two turns, which the messages do not say.
    /// </summary>
    private async Task<IdentityContractReport> I1Workload(IServiceProvider services)
    {
        await StoreContractTurns(("c1-1", "Valentina Ríos is the designer on Atlas."), ("c1-2", "Vale moved to the Madrid office."),
            ("c1-3", "She likes green tea."), ("c1-4", "Ana met Ana's sister, and Ana said hello."));
        await Ingest(services, Said("Valentina Ríos", "is", "the designer on Atlas"), messageId: "c1-1", content: "Valentina Ríos is the designer on Atlas.");
        await Ingest(services, Said("Valentina Ríos", "moved to", "the Madrid office"), messageId: "c1-2", content: "Vale moved to the Madrid office.");
        await Ingest(services, Said("Valentina Ríos", "likes", "green tea"), messageId: "c1-3", content: "She likes green tea.");
        await Ingest(services, Said("Ana", "met", "her sister"), messageId: "c1-4", content: "Ana met Ana's sister, and Ana said hello.");
        return await Contract(services);
    }

    [Fact]
    public async Task Contract_I1_today_a_subject_the_message_did_not_say_is_counted()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I1Workload(scope.ServiceProvider);

        var i1 = report["I1"];
        i1.Countability.Should().Be(IdentityInvariantCountability.Partial);
        i1.ReasonCode.Should().Be("no_mention_record");
        i1.Counts["named"].Should().Be(4);
        i1.Violations.Should().Be(2, "the first name alone and the pronoun: the subject text is in no source message");
    }

    [Fact(Skip = "red until B-STORE-1: the said form of each mention is kept and the fact's subject is its text. Seen failing with 2 violations of 4 named subjects (the first name alone and the pronoun).")]
    public async Task Contract_I1_a_fact_s_subject_is_kept_as_said()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I1Workload(scope.ServiceProvider);

        report["I1"].Violations.Should().Be(0);
    }

    // ── I2: every link has a proof class ──

    /// <summary>A person stored, said again with a reference the checks confirm, and the same turn replayed twice.</summary>
    private async Task<IdentityContractReport> I2Workload(IServiceProvider services)
    {
        const string first = "My son Tomás starts school in September.";
        const string later = "Tomás scored his first goal on Saturday.";
        await StoreContractTurns(("c2-1", first), ("c2-2", later));
        await Ingest(services, Said("Tomás", "starts school in", "September"), messageId: "c2-1", content: first);
        var tomas = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;
        for (var replay = 0; replay < 2; replay++)
            await Ingest(services, Said("Tomás", "scored", "his first goal on Saturday", new() { EntityId = tomas, Quote = "Tomás", Implied = true }),
                messageId: "c2-2", content: later);
        return await Contract(services);
    }

    [Fact]
    public async Task Contract_I2_today_every_decision_lacks_a_proof_class()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I2Workload(scope.ServiceProvider);

        var i2 = report["I2"];
        i2.Countability.Should().Be(IdentityInvariantCountability.Full);
        i2.Counts["decisions"].Should().BeGreaterThan(0);
        i2.Violations.Should().Be(i2.Counts["decisions"], "no decision carries a proof class today");
        i2.Counts["decisions"].Should().Be(2, "one for the first mention and one for the confirmed reference; the replays write the same ones");
    }

    [Fact(Skip = "red until B-IDENT-1: each identity decision stores its proof class. Seen failing with 2 violations of 2 decisions.")]
    public async Task Contract_I2_every_decision_has_a_proof_class()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I2Workload(scope.ServiceProvider);

        report["I2"].Counts["decisions"].Should().BeGreaterThan(0);
        report["I2"].Violations.Should().Be(0);
    }

    // ── I3: no close without its premise ──

    /// <summary>A fact replaced by a later one of the same person (a close), and a second fact that stays live.</summary>
    private async Task<IdentityContractReport> I3Workload(IServiceProvider services)
    {
        await StoreContractTurns(("c3-1", "Tomás lives in Madrid."), ("c3-2", "Tomás lives in Valencia now."));
        await Ingest(services, Said("Tomás", "lives in", "Madrid"), messageId: "c3-1", content: "Tomás lives in Madrid.");
        await Ingest(services, Said("Tomás", "lives in", "Valencia", entity: false), messageId: "c3-2", content: "Tomás lives in Valencia now.");
        var facts = services.GetRequiredService<IFactRepository>();
        var old = (await facts.GetBySubjectAsync("Tomás", Scope)).Single(f => f.Object == "Madrid");
        var current = (await facts.GetBySubjectAsync("Tomás", Scope)).Single(f => f.Object == "Valencia");
        await facts.SupersedeAsync(old.FactId, current.FactId, Scope);
        return await Contract(services);
    }

    [Fact]
    public async Task Contract_I3_today_a_close_has_no_premise()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I3Workload(scope.ServiceProvider);

        var i3 = report["I3"];
        i3.Countability.Should().Be(IdentityInvariantCountability.Full);
        i3.Counts["closed"].Should().Be(1);
        i3.Violations.Should().Be(1, "no close stores a premise today");
    }

    [Fact(Skip = "red until B-FILE-2 and B-FILE-4: every close stores its premise and a moved premise reopens. Seen failing with 1 violation of 1 closed fact.")]
    public async Task Contract_I3_every_close_has_its_premise()
    {
        using var host = ContractHost(); using var scope = host.CreateScope();
        var report = await I3Workload(scope.ServiceProvider);

        report["I3"].Counts["closed"].Should().BeGreaterThan(0);
        report["I3"].Violations.Should().Be(0);
    }

    // ── I4: a host key or a user's answer overrules every model ──

    /// <summary>Two people with one name, a fact on each, a gate that judges them different. No key or answer can be recorded yet.</summary>
    private async Task<IdentityContractReport> I4Workload(IServiceProvider services)
    {
        const string first = "My sister Ana lives in Lisbon.";
        const string later = "My colleague Ana works in Porto.";
        await StoreContractTurns(("c4-1", first), ("c4-2", later));
        await Ingest(services, Said("Ana", "lives in", "Lisbon"), messageId: "c4-1", content: first);
        var ana = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;
        await Ingest(services, Said("Ana", "works in", "Porto", new() { EntityId = ana, Quote = "Ana", Implied = true, Gated = true }),
            messageId: "c4-2", content: later);
        return await Contract(services);
    }

    [Fact]
    public async Task Contract_I4_today_authority_cannot_be_counted()
    {
        using var host = ContractHost(new ScriptedDifferentGate()); using var scope = host.CreateScope();
        var report = await I4Workload(scope.ServiceProvider);

        var i4 = report["I4"];
        i4.Countability.Should().Be(IdentityInvariantCountability.None);
        i4.ReasonCode.Should().Be("needs_authority_rank");
        i4.Violations.Should().BeNull("the store holds no authority rank for a decision to be compared by");
    }

    [Fact(Skip = "red until B-AUTH-1: a decision stores its authority rank, so a lower rank that contradicts a key or an answer is counted. Seen failing: the check cannot count it (countability None, reason needs_authority_rank, no violation count).")]
    public async Task Contract_I4_a_key_or_an_answer_overrules_every_lower_decision()
    {
        using var host = ContractHost(new ScriptedDifferentGate()); using var scope = host.CreateScope();
        var report = await I4Workload(scope.ServiceProvider);

        report["I4"].Countability.Should().Be(IdentityInvariantCountability.Full);
        report["I4"].Violations.Should().Be(0);
    }

    // ── I5: every person fact subject is bound or held ──

    private const string FirstTomas = "My son Tomás starts school in September.";
    private const string SecondTomas = "My colleague Tomás from accounting fixed the printer.";

    /// <summary>
    /// Two different people share a first name in one owner's history. The first is stored. A later turn is about the second:
    /// the store-aware writer names the stored person by its stored name (an implied reference), the identity gate judges
    /// them different (<c>gated_different</c>), and today the mention is dropped with no decision (ER-BIND-REMENTIONS in
    /// the extraction stage), so the second person's fact is neither bound nor held. A third fact has a subject the writer
    /// did not give as a person.
    /// </summary>
    private async Task<(IdentityContractReport Report, ScriptedDifferentGate Gate)> I5Workload(IServiceProvider services, ScriptedDifferentGate gate)
    {
        await StoreContractTurns(("c5-1", FirstTomas), ("c5-2", SecondTomas), ("c5-3", "Irene paints signs."));
        await Ingest(services, Said("Tomás", "starts school in", "September"), messageId: "c5-1", content: FirstTomas);
        var tomas = (await services.GetRequiredService<IFactRepository>().GetPersonIdentitiesAsync(1000, Scope)).Should().ContainSingle().Subject.EntityId;
        await Ingest(services, Said("Tomás", "fixed", "the printer", new() { EntityId = tomas, Quote = "Tomás", Implied = true, Gated = true }),
            messageId: "c5-2", content: SecondTomas);
        await Ingest(services, Said("Irene", "paints", "signs", entity: false), messageId: "c5-3", content: "Irene paints signs.");
        return (await Contract(services), gate);
    }

    [Fact]
    public async Task Contract_I5_today_the_second_same_named_person_s_fact_is_neither_bound_nor_held()
    {
        var gate = new ScriptedDifferentGate();
        using var host = ContractHost(gate); using var scope = host.CreateScope();
        var (report, _) = await I5Workload(scope.ServiceProvider, gate);

        gate.Calls.Should().Be(1, "the gate judged the implied reference: gated_different");
        (await StoredDecisions()).Should().ContainSingle("the refused implied reference leaves no decision");
        (await Count("(:Fact {object:'the printer'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(0);
        (await Count("(:Fact {object:'the printer'})-[:HAS_UNRESOLVED_MENTION]->(:UnresolvedMention)")).Should().Be(0);
        var i5 = report["I5"];
        i5.Countability.Should().Be(IdentityInvariantCountability.Full);
        i5.Counts["named"].Should().Be(3);
        i5.Counts["bound"].Should().Be(1, "the first Tomás");
        i5.Counts["held"].Should().Be(0);
        i5.Counts["neither"].Should().Be(2, "the second Tomás's fact, and the fact of a subject the writer did not give as a person");
        i5.Violations.Should().Be(2);
    }

    [Fact(Skip = "red until B-IDENT-1: a mention the gate judges different keeps a decision and is bound or held. Seen failing with 2 of 3 named subjects neither bound nor held (the second Tomás, and a subject given as no person).")]
    public async Task Contract_I5_every_person_fact_subject_is_bound_or_held()
    {
        var gate = new ScriptedDifferentGate();
        using var host = ContractHost(gate); using var scope = host.CreateScope();
        var (report, _) = await I5Workload(scope.ServiceProvider, gate);

        report["I5"].Counts["named"].Should().BeGreaterThan(0);
        report["I5"].Violations.Should().Be(0);
    }

    // ── B4a KEEP-DIFFERENT: the same workload with IdentityResolutionOptions.KeepMentionsJudgedDifferent on ──

    private async Task<string?> BoundTarget(string factObject) => await fixture.TransactionRunner.ReadAsync(async runner =>
    {
        var cursor = await runner.RunAsync("MATCH (:Fact {object:$o})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding {identity_fact_role:'Subject'})" +
            "-[:RESOLVES_TO]->(t:Entity) RETURN t.id AS id", new { o = factObject });
        var rows = await cursor.ToListAsync();
        return rows.Count == 1 ? ValueExtensions.As<string>(rows[0]["id"]) : null;
    });

    [Fact]
    public async Task KeepDifferent_on_the_second_same_named_person_is_kept_apart_with_its_fact_bound()
    {
        var gate = new ScriptedDifferentGate();
        using var host = Host(conversationalPolicies: true, adjudicator: gate, configure: services =>
        {
            services.AddIdentityContractCheck();
            services.Configure<IdentityResolutionOptions>(options => options.KeepMentionsJudgedDifferent = true);
        });
        using var scope = host.CreateScope();
        var (report, _) = await I5Workload(scope.ServiceProvider, gate);

        gate.Calls.Should().Be(1, "the gate judged the implied reference once: gated_different");
        var decisions = await StoredDecisions();
        decisions.Should().HaveCount(2, "the mention judged different keeps a decision of its own");
        decisions.Should().NotContain(d => d.Status == IdentityDecisionKind.Confirmed && d.Diagnostics.Contains("gated_different"),
            "a mention judged different is never confirmed onto the stored person");
        var first = await BoundTarget("September");
        var second = await BoundTarget("the printer");
        first.Should().NotBeNull(); second.Should().NotBeNull("the second Tomás's fact is bound to the kept mention");
        second.Should().NotBe(first, "the second Tomás is a person of their own, not merged into the first");
        (await Count("(:Fact {object:'September'})-[:HAS_IDENTITY_BINDING]->(:IdentityFactBinding)")).Should().Be(1,
            "the first Tomás keeps their own fact and no other");
        var i5 = report["I5"];
        i5.Counts["bound"].Should().Be(2);
        i5.Counts["neither"].Should().Be(1, "only the fact of a subject the writer did not give as a person");
    }

    [Fact]
    public async Task KeepDifferent_off_by_default_leaves_the_refused_reference_dropped()
    {
        var gate = new ScriptedDifferentGate();
        using var host = ContractHost(gate); using var scope = host.CreateScope();
        scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<IdentityResolutionOptions>>().Value
            .KeepMentionsJudgedDifferent.Should().BeFalse();
        await I5Workload(scope.ServiceProvider, gate);
        (await StoredDecisions()).Should().ContainSingle();
        (await BoundTarget("the printer")).Should().BeNull();
    }
}
