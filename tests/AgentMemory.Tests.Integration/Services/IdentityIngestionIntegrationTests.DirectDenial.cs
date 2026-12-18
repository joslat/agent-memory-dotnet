using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("denial", true)]
    [InlineData("separators", true)]
    [InlineData("contraction", true)]
    [InlineData("never", true)]
    [InlineData("stopped", true)]
    [InlineData("other-owner", false)]
    [InlineData("other-person", false)]
    [InlineData("other-object", false)]
    [InlineData("other-verb", false)]
    [InlineData("addition", false)]
    [InlineData("retired", false)]
    [InlineData("at-limit", false)]
    [InlineData("overflow", true)]
    [InlineData("future", false)]
    [InlineData("expired", false)]
    public async Task A_direct_answer_checks_explicit_denials_without_reassigning_the_actor(string mode, bool disputed)
    {
        const string actor = "Dana West", source = "Alba Hart";
        const string first = "Dana West is Alba Hart's sister.";
        const string later = "Dana West, Alba Hart's sister, repairs radios.";
        await SaveInitialMessages(first, later);
        List<object> intro = [ObserveName(source), ObserveName(actor), ObserveFact($"{source} | sister | {actor}", first)];
        await using var host = FirstObservationHost(actor, intro, later, "declaration");
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        foreach (var turn in new[] { InitialTurn(first),
            InitialTurn(later) with { MessageId = "turn-2", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(-1) } })
            await save.PersistAsync(await stage.ExtractAsync([turn], ExtractionTypes.All, Scope), Scope.OwnerId);
        var original = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        await store.UpsertAsync(original with { Embedding = [1, 0, 0, 0] });
        var target = (await store.GetPersonIdentitiesAsync(10, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;

        async Task<string> Check(bool ranked, bool visible, bool review = true, bool verify = true,
            bool embedded = false, string? request = null)
        {
            await using var read = host.CreateAsyncScope();
            string question = request ?? (embedded ? "Do you know what Dana West repairs?" : "What does Dana West repair?");
            var result = await read.ServiceProvider.GetRequiredService<IMemoryService>().RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = "elsewhere", Query = question, Question = question,
                QueryEmbedding = ranked ? [1, 0, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, VerifyPersonActionSources = verify, VerifyReviewedPersonActions = review,
                    CompleteRankedPersonPair = true, PrioritizeVerifiedPersonAction = true,
                    ValidTime = ValidTimeMode.Current, MaxFacts = 2, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = 0, MaxRecentMessages = 0, MaxRelationships = 0, MaxEntities = 0,
                    MaxTraces = 0, MaxPreferences = 0, EventDetails = false, MinSimilarityScore = 0
                }
            });
            var facts = result.Context.RelevantFacts.Items;
            var prompt = MemoryContextFormatter.FormatRecallResult(result);
            facts.Should().NotContain(f => f.OwnerId != Scope.OwnerId || f.FactId == "opposing-claim");
            facts.Any(f => f.FactId == original.FactId).Should().Be(visible, "ranked = {0}", ranked);
            prompt.Contains("radios", StringComparison.Ordinal).Should().Be(visible);
            return prompt;
        }

        async Task<bool> HasVerifiedAnswer()
        {
            var current = await ((IRelatedPersonRepository)store).ReadLivePersonHitsAsync([], [original.FactId],
                Scope.OwnerId!, DateTimeOffset.UtcNow, ReviewedActionCheck.Single, (original.FactId, "repair"));
            return current.Any(f => f.FactId == original.FactId);
        }

        (await HasVerifiedAnswer()).Should().BeTrue();
        var plain = await Check(false, true);
        var ranked = await Check(true, true);
        const string restricted = "Which radios does Dana West repair?";
        var previous = await Check(true, true, review: false, request: restricted);
        await Check(true, true, request: restricted);
        await Check(false, true, embedded: true);
        var now = DateTimeOffset.UtcNow;
        await store.UpsertAsync(new Fact
        {
            FactId = "opposing-claim", OwnerId = mode == "other-owner" ? "other-owner" : Scope.OwnerId,
            Subject = mode == "other-person" ? "Daria West" : actor,
            Predicate = mode switch
            {
                "separators" => "DOES_NOT_REPAIR", "contraction" => "doesn't repair",
                "never" => "never repairs", "stopped" => "no longer repairs",
                "other-verb" => "does not sell", "addition" => "repairs", _ => "does not repair"
            },
            Object = mode is "other-object" or "addition" ? "watches" : "radios",
            CreatedAtUtc = now, Confidence = 1, ValidFrom = mode == "future" ? now.AddDays(1) : null,
            ValidUntil = mode == "expired" ? now.AddDays(-1) : null
        });
        if (mode is "retired" or "at-limit" or "overflow")
            (await store.InvalidateAsync("opposing-claim", Scope)).Should().BeTrue();
        if (mode is "at-limit" or "overflow")
        {
            // All periods are inactive. Only an incomplete search can
            // withhold the answer here. Count the original period once.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (f:Fact {id:'opposing-claim'})
                UNWIND range(1,$extra) AS i
                CREATE (p:Fact {id:'retired-' + toString(i), period_key:'retired-' + toString(i),
                    owner_key:f.owner_key, owner_id:f.owner_id, subject_key:f.subject_key,
                    object_key:f.object_key, predicate_key:f.predicate_key, predicate:f.predicate,
                    subject:f.subject, object:f.object, created_at:f.created_at, invalidated_at:f.invalidated_at})
                """, new { extra = mode == "at-limit" ? 63 : 64 }));
        }
        (await Check(false, true, review: false)).Should().Be(plain);
        (await Check(true, true, review: false)).Should().Be(ranked);
        (await Check(false, true, verify: false)).Should().Be(plain);
        (await HasVerifiedAnswer()).Should().Be(!disputed);
        await Check(true, !disputed);
        await Check(false, !disputed);
        await Check(false, !disputed, embedded: true);
        (await Check(true, true, review: false, request: restricted)).Should().Be(previous);
        await Check(true, !disputed, request: restricted);
        await Check(true, !disputed, request: "What things does Dana West repair?");
        await Check(true, !disputed, embedded: true);
        var details = await store.GetPersonDetailsAsync([target], [], 8, Scope);
        details.Should().ContainSingle(f => f.FactId == original.FactId && f.InvalidatedAtUtc == null);
        details.Should().NotContain(f => f.FactId == "opposing-claim");
    }
}
