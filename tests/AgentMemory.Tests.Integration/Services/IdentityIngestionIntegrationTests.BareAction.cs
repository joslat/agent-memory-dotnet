using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData("Hannah Green", "sells", "prints", ".", "off")]
    [InlineData("Hannah Green", "sells", "prints", ".", "bare")]
    [InlineData("Jonas Blake", "collects", "rare coins", "", "bare")]
    [InlineData("Alicia Grant", "grows", "roses", "!", "bare")]
    [InlineData("David Silva", "repairs", "bicycles", ".", "reference")]
    [InlineData("Rosa Vega", "designs", "games", ".", "description")]
    [InlineData("Felix Costa", "makes", "boats", ".", "context")]
    public async Task Bare_action_requires_more_than_a_matching_name(
        string name, string verb, string value, string end, string mode)
    {
        string subject = mode switch
        {
            "description" => $"{name}, the student I mentioned before,",
            "context" => $"I mean the same {name} as before. {name}",
            _ => name
        };
        var text = $"{subject} {verb} {value}{end}";
        var model = Substitute.For<IIdentityAdjudicator>();
        await using var host = Host(conversationalPolicies: true, adjudicator: model,
            configure: services => services.Configure<IdentityResolutionOptions>(o =>
            {
                o.DeferUncertainPersonReferences = true;
                o.DeferBarePersonActions = mode != "off";
            }));
        await using var scope = host.CreateAsyncScope();
        var (services, person) = await TomasMetBefore(scope, text, name);
        var calls = 0;
        model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            calls++;
            return JsonSerializer.Serialize(new
            {
                decision = "same", candidateId = person,
                evidence = new[] { new { sourceId = "turn-2", quote = text } }
            });
        });
        await Ingest(services, new UnifiedExtractionResult
        {
            Entities = [new() { Name = name, Type = "PERSON", Confidence = 1,
                Reference = mode == "reference" ? new() { EntityId = person, Quote = name } : null }],
            Facts = [new() { Subject = name, Predicate = verb, Object = value, Confidence = 1,
                SourceQuoteStart = 0, SourceQuoteEnd = text.Length }]
        }, messageId: "turn-2", content: text);

        var facts = services.GetRequiredService<IFactRepository>();
        var decisions = services.GetRequiredService<IIdentityDecisionRepository>();
        var action = (await facts.FindByTripleAsync(name, verb, value, Scope))!;
        action.Should().NotBeNull();
        var later = (await StoredDecisions()).Single(d => d.Observation.SourceMessageIds.Contains("turn-2"));
        async Task<bool> Assigned() =>
            (await facts.GetPersonDetailsAsync([person], [], 8, Scope)).Any(f => f.FactId == action.FactId);

        if (mode != "bare")
        {
            calls.Should().Be(mode == "reference" ? 0 : 1);
            later.ConfirmedEntityId.Should().Be(person);
            (await Assigned()).Should().BeTrue();
            return;
        }

        (calls, later.Status, await Assigned()).Should().Be((0, IdentityDecisionKind.Pending, false));
        later.PendingEntityIds.Should().Contain(person);
        later.Diagnostics.Should().Contain("person_action_needs_context");
        IdentityMatchKey.For(later.Status, null, later.Diagnostics).Should().Be("possibly-same: uncertain");
        later.ContextualEvidence.Should().BeNull();
        var confirmed = await decisions.ReviewAsync(new()
        {
            DecisionId = later.DecisionId, OperationId = "confirm", ExpectedVersion = later.Version,
            Action = IdentityReviewAction.Confirm, CandidateEntityId = person, Actor = "fixture:owner",
            Reason = "The owner identified the actor."
        }, Scope.OwnerId);
        (await Assigned()).Should().BeTrue();
        await decisions.ReviewAsync(new()
        {
            DecisionId = later.DecisionId, OperationId = "revoke", ExpectedVersion = confirmed.CurrentDecision.Version,
            Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The owner withdrew the match."
        }, Scope.OwnerId);
        (await Assigned()).Should().BeFalse();
    }
}
