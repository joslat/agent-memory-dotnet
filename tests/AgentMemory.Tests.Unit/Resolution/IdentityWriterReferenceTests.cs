using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// ILC-08: evidence-based identity re-checks a store-aware writer's stored-entity reference. Reproduces the full
/// Bariloche run: the writer named "the cutover" after the stored go-live it was shown, identity re-decided with the
/// current sentence only and kept a separate Pending event, so the go-live's place and presence were unreachable.
/// </summary>
public sealed class IdentityWriterReferenceTests
{
    private const string EventName = "Acme Logistics billing system go-live";
    private const string CurrentText = "The cutover happens on-site at Acme's office in Cordoba, and I have to be there in person to run it.";
    private const string Quote = "The cutover happens on-site";

    private readonly IIdentityAdjudicator _model = Substitute.For<IIdentityAdjudicator>();
    private int _modelCalls;

    public IdentityWriterReferenceTests()
    {
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _modelCalls++;
            return "{\"decision\":\"uncertain\",\"candidateId\":null,\"evidence\":[]}";
        });
    }

    private static IdentityCandidate Candidate(string id, string name = EventName, string type = "EVENT", string? description = null,
        string[]? knownAs = null) => new()
    {
        Entity = new() { EntityId = id, Name = name, Type = type, OwnerId = "bruna", Confidence = 1, Description = description,
            SourceMessageIds = ["prior-" + id], CreatedAtUtc = DateTimeOffset.UnixEpoch },
        KnownAs = knownAs ?? [],
    };

    private async Task<IdentityDecision> Plan(ExtractedEntityReference? reference, IdentityCandidate[] found,
        bool allowContextualConfirmation = true, bool withModel = true, string type = "EVENT", string text = CurrentText,
        IIdentityDecisionRepository? store = null, string name = EventName, string[]? aliases = null, IdentityCandidate[]? approximate = null,
        bool deferUncertain = false, IdentityAdjudicationBudget? budget = null)
    {
        var candidates = Substitute.For<IIdentityCandidateProvider>();
        candidates.Capabilities.Returns(new IdentityCandidateCapabilities { BoundedReads = true, CalendarValueLookup = true, VerifiedKeyLookup = true });
        candidates.FindExactCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<CancellationToken>())
            .Returns(new IdentityCandidateSet { ExactIdentityLookupComplete = true, Candidates = found });
        // The approximate routes' hits, best first, cut to the limit asked: what the repository returns.
        candidates.FindApproximateCandidatesAsync(Arg.Any<IdentityCandidateQuery>(), Arg.Any<float[]?>(), Arg.Any<CancellationToken>())
            .Returns(call => new IdentityCandidateSet { ExactIdentityLookupComplete = true,
                Candidates = (approximate ?? []).Take(call.Arg<IdentityCandidateQuery>().Limit).ToArray() });
        store ??= Substitute.For<IIdentityDecisionRepository>();
        store.IsEnabled.Returns(true); store.SupportsAtomicIngestion.Returns(true);
        var embeddings = Substitute.For<IEmbeddingOrchestrator>();
        embeddings.EmbedEntityAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<float>());
        var ids = Substitute.For<IIdGenerator>(); ids.GenerateId().Returns("temporary");
        var options = new IdentityResolutionOptions { Enabled = true, MaxCandidates = 4, MaxAdjudicationsPerIngestion = withModel ? 2 : 0 };
        if (deferUncertain) options.DeferUncertainPersonReferences = true;
        options.Policies[type] = new() { AllowContextualConfirmation = allowContextualConfirmation };
        var ingestion = new IdentityIngestion(IdentityConfiguration.Capture(options), TimeProvider.System,
            candidates, store, embeddings, ids, adjudicator: withModel ? _model : null);
        var plan = await ingestion.PlanAsync(new() { Name = name, Type = type, Confidence = 1, Reference = reference, Aliases = aliases ?? [] },
            new() { Targets = [new() { MessageId = "current", Content = text, Role = "user", SessionId = "s",
                ConversationId = "c", TimestampUtc = DateTimeOffset.UnixEpoch }] },
            MemoryScope.For("bruna", false), default, budget);
        return plan.Decision;
    }

    [Theory]
    [InlineData("May Chen", "May Chen called.", false)]
    [InlineData("Said Azar", "Said Azar buys fruit.", false)]
    [InlineData("May Chen", "May Chen may leave.", true)]
    [InlineData("Nadia Perez", "Nobody saw Dr. Nadia Perez arrive.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called, allegedly.", true)]
    [InlineData("Nadia Perez", "The sign reads 'open'. Nadia Perez called.", false)]
    [InlineData("Nadia Perez", "The players’ bench is here. Nadia Perez called.", false)]
    [InlineData("Nadia Perez", "Nadia Perez? No idea.", true)]
    [InlineData("Nadia Perez", "I am not sure whether NÁDIA PÉREZ called.", true)]
    [InlineData("Nadia Perez", "What did Nadia Perez-Soto say? Nadia Perez called.", false)]
    [InlineData("Nadia Perez", "Could Nadia Perez have called？", true)]
    [InlineData("Nadia Perez", "Nadia Perez called？", true)]
    [InlineData("Nadia M. Perez", "Did Nadia M. Perez call?", true)]
    [InlineData("Nadia Perez", "I was told Nadia Perez called.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called the project “Atlas”.", false)]
    [InlineData("Nadia Perez", "They named 'Nadia Perez' in a play.", true)]
    [InlineData("Nadia Perez", "Nadia Perez said the lease was ready.", false)]
    [InlineData("Nadia Perez", "A witness said Nadia Perez called.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called, but I couldn’t answer.", false)]
    [InlineData("Nadia Perez", "I couldn’t confirm Nadia Perez called.", true)]
    [InlineData("Nadia Perez", "Nobody else called, but Nadia Perez called.", false)]
    [InlineData("Nadia Perez", "Nadia Perez called, but that was false.", true)]
    [InlineData("Nadia Perez", "I doubt Nadia Perez called, but I answered.", true)]
    [InlineData("Nadia Perez", "What if Nadia Perez called, but I didn't hear?", true)]
    [InlineData("Nadia Perez", "Nadia Perez sends postcards. I meant a different person.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. She isn't the one who works here.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. I may have mixed them up.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. The one I mentioned collects coins.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. That was only an example.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. I don't think that was true.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called, but I didn't mean my supervisor.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. Someone else collects coins.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. I went to another shop.", false)]
    [InlineData("Nadia Perez", "Nadia Perez called. I enjoyed our conversation.", false)]
    [InlineData("Nadia Perez", "Nadia Perez called. Someone else picked up the phone.", true)]
    [InlineData("Nadia Perez", "Nadia Perez called. I didn't have time to answer.", false)]
    [InlineData("Nadia Perez", "Nadia Perez called. What did I miss?", false)]
    public void Uncertain_person_check_respects_names_and_sentence_boundaries(string name, string text, bool expected) =>
        AgentMemory.Core.Memory.PersonMentions.UncertainReference(text, name).Should().Be(expected);

    [Theory]
    [InlineData("I'm unsure who I meant. Lena Shaw repairs bicycles.", true)]
    [InlineData("Maybe a correction. Lena Shaw repairs bicycles.", true)]
    [InlineData("I'm not certain. Lena Shaw repairs bicycles.", true)]
    [InlineData("We aren't confident about that. Lena Shaw repairs bicycles.", true)]
    [InlineData("I am not sure. Correction: Lena Shaw repairs bicycles.", true)]
    [InlineData("I might be mistaken. Lena Shaw repairs bicycles.", true)]
    [InlineData("I am not sure about the price. Lena Shaw repairs bicycles.", false)]
    [InlineData("She wasn't sure. Lena Shaw repairs bicycles.", false)]
    [InlineData("I'm sure. Lena Shaw repairs bicycles.", false)]
    [InlineData("I don't know the schedule. Lena Shaw repairs bicycles.", false)]
    [InlineData("I might be thinking of the wrong cousin. Lena Shaw repairs bicycles.", true)]
    [InlineData("I got the previous detail wrong. Lena Shaw repairs bicycles.", false)]
    [InlineData("Maybe it will rain. Lena Shaw repairs bicycles.", false)]
    [InlineData("My brother might call tomorrow. Lena Shaw repairs bicycles.", false)]
    [InlineData("I could give you an update tomorrow. Lena Shaw repairs bicycles.", false)]
    [InlineData("Which sister was this? Lena Shaw repairs bicycles.", true)]
    [InlineData("Maybe my cousin needs help. Lena Shaw repairs bicycles.", false)]
    [InlineData("Could you call my brother? Lena Shaw repairs bicycles.", false)]
    [InlineData("Lena Shaw left. I might have confused the names. Lena Shaw repairs bicycles.", true)]
    [InlineData("Maybe a different person. Let me check. Lena Shaw repairs bicycles.", false)]
    [InlineData("I might be mistaken about the name. Lena Shawley repairs bicycles.", false)]
    public void An_identity_disclaimer_on_the_adjacent_edit_can_qualify_a_named_claim(string text, bool disputed) =>
        AgentMemory.Core.Memory.PersonMentions.DisputedCorrection(text, "Lena Shaw").Should().Be(disputed);

    [Theory]
    [InlineData("May Reed is Ollie Said’s sister.", false)]
    [InlineData("May Reed is not Ollie Said’s sister.", true)]
    [InlineData("Is May Reed Ollie Said’s sister", true)]
    [InlineData("May Reed is Ollie Said’s sister. Scratch that.", true)]
    [InlineData("May Reed is Ollie Said’s sister. That was false.", true)]
    [InlineData("May Reed is Ollie Said’s sister. I booked a ticket. Scratch that.", false)]
    [InlineData("May Reed is Ollie Said’s sister. Did May Reed meet another May Reed?", false)]
    [InlineData("May Reed is Ollie Said’s sister. I wrote “May Reed” in a card.", false)]
    [InlineData("I read “May Reed is Ollie Said’s sister.”", true)]
    [InlineData("If May Reed is Ollie Said's sister, call me.", true)]
    [InlineData("May Reed is Ollie Said's sister, but I cannot visit.", false)]
    [InlineData("Maybe May Reed is Ollie Said's sister.", true)]
    public void Family_uncertainty_checks_the_named_pair_in_its_own_statement(string text, bool expected) =>
        AgentMemory.Core.Memory.PersonMentions.UncertainFamilyAssertion(text, "Ollie Said", "May Reed").Should().Be(expected);

    [Theory]
    [InlineData("Kim O'Neil", "Leah Cook", true)]
    [InlineData("Kim O’Neil", "Jean-Luc Cook", true)]
    [InlineData("Kim Cole", "Mary-Anne Cook", true)]
    [InlineData("Kim Cole", "Leah D'Arcy", true)]
    [InlineData("Kim -Cole", "Leah Cook", false)]
    [InlineData("Kim Cole-", "Leah Cook", false)]
    [InlineData("Kim Cole", "Leah D''Arcy", false)]
    [InlineData("Kim Cole", "Leah D-’Arcy", false)]
    [InlineData("Kim", "Leah D'Arcy", false)]
    [InlineData("Kim Cole", "Leah's Cook", false)]
    public void Family_denials_can_veto_punctuated_names_without_making_them_identity_evidence(
        string source, string holder, bool veto)
    {
        string statement = $"{holder} is {source}'s sister.";
        string denied = $"{holder} is not {source}'s sister.";
        FamilyIntroduction.UncertainClaim(denied, source, "sister", holder).Should().Be(veto);
        FamilyIntroduction.UncertainClaim(statement, source, "sister", holder).Should().BeFalse();
        FamilyIntroduction.UncertainClaim(denied, source, "neighbor", holder).Should().BeFalse();
        FamilyIntroduction.UncertainClaim(denied, source, "sister", holder + "son").Should().BeFalse();
        PersonQualifier.DeclaresFamily(statement, source, "sister", holder).Should().BeFalse();
    }

    [Fact]
    public void A_denial_cannot_use_stripped_punctuation_to_match_a_different_spelling()
    {
        FamilyIntroduction.UncertainClaim("May Reed is not Kim ONeil's sister.", "Kim O'Neil", "sister", "May Reed")
            .Should().BeFalse();
        FamilyIntroduction.UncertainClaim("May Reed is not Kim Lee's sister.", "Kim Lee-Jones", "sister", "May Reed")
            .Should().BeFalse();
    }

    [Theory]
    [InlineData("Leon D’Arcy is not Lena Rose’Owens’s uncle.", false)]
    [InlineData("Leon D’Arcy is not Lena Rose'Stone's uncle.", false)]
    [InlineData("O'Leon D’Arcy is not Lena Rose's uncle.", false)]
    [InlineData("O’Leon D’Arcy is not Lena Rose's uncle.", false)]
    [InlineData("Leon D’Arcy is Lena Rose's uncle. Leon D’Arcy is not Lena Rose'Owens's uncle.", false)]
    [InlineData("Leon D’Arcy is not Lena Rose's uncle.", true)]
    [InlineData("Leon D’Arcy is not Lena Rose’s uncle.", true)]
    [InlineData("'Leon D’Arcy is Lena Rose's uncle.'", true)]
    [InlineData("‘Leon D’Arcy is Lena Rose’s uncle.’", true)]
    public void Family_veto_distinguishes_name_continuations_from_possessives_and_quotes(string text, bool veto) =>
        FamilyIntroduction.UncertainClaim(text, "Lena Rose", "uncle", "Leon D’Arcy").Should().Be(veto);

    [Fact]
    public async Task Unreferenced_person_with_spent_budget_preserves_the_budget_diagnostic()
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(null, [target], type: "PERSON", text: "Did Nadia Perez call?",
            name: target.Entity.Name, deferUncertain: true, budget: new IdentityAdjudicationBudget(0));
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("contextual_call_budget").And.NotContain("writer_reference_uncertain_source");
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Unreferenced_person_without_adjudication_keeps_the_same_diagnostics()
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        Task<IdentityDecision> Read(bool guard) => Plan(null, [target], withModel: false, type: "PERSON",
            text: "Did Nadia Perez call?", name: target.Entity.Name, deferUncertain: guard);
        var before = await Read(false);
        var after = await Read(true);
        after.Status.Should().Be(IdentityDecisionKind.Pending);
        after.Diagnostics.Should().Equal(before.Diagnostics);
        after.PendingEntityIds.Should().Equal(before.PendingEntityIds);
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData(true, "Did Nadia Perez call?", false)]
    [InlineData(true, "Nadia Perez never called.", false)]
    [InlineData(true, "If Nadia Perez called, tell me.", false)]
    [InlineData(true, "A witness claimed that Nadia Perez called.", false)]
    [InlineData(true, "Nadia Perez called.", true)]
    [InlineData(false, "Did Nadia Perez call?", true)]
    public async Task Unreferenced_person_requires_a_certain_source_before_adjudication(bool guard, string text, bool ask)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(null, [target], type: "PERSON", text: text,
            name: target.Entity.Name, deferUncertain: guard);
        _modelCalls.Should().Be(ask ? 1 : 0);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.PendingEntityIds.Should().Equal("held");
        decision.Diagnostics.Should().Contain(ask ? "contextual_uncertain" : "writer_reference_uncertain_source");
    }

    [Fact]
    public async Task Uncertain_person_check_is_off_by_default()
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(new() { EntityId = "held", Quote = target.Entity.Name }, [target],
            type: "PERSON", text: "If Nadia Perez called, tell me.", name: target.Entity.Name);
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_confirmed");
    }

    [Theory]
    [InlineData("Did Nadia Perez call?")]
    [InlineData("I didn't say Nadia Perez called.")]
    [InlineData("Nadia Perez never called.")]
    [InlineData("If Nadia Perez called, tell me.")]
    [InlineData("Imagine Nadia Perez called.")]
    [InlineData("A witness claimed that Nadia Perez called.")]
    [InlineData("They wrote “Nadia Perez called.”")]
    [InlineData("They wrote \"An update. Nadia Perez called. End of story.\"")]
    [InlineData("Nadia Perez called. Did Nadia Perez leave?")]
    [InlineData("It wasn't Nadia Perez who called.")]
    [InlineData("Nadia Perez might have called.")]
    [InlineData("Nadia Perez, a different Nadia from the one here, called.")]
    public async Task Uncertain_person_reference_cannot_confirm_or_ask_again(string text)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        _model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _modelCalls++;
            return """{"decision":"same","candidateId":"held","evidence":[{"sourceId":"current","quote":"Nadia Perez"}]}""";
        });
        foreach (var (implied, gated) in new[] { (false, false), (true, false), (true, true) })
        {
            var decision = await Plan(new() { EntityId = "held", Quote = target.Entity.Name,
                Implied = implied, FullName = implied && !gated, Gated = gated }, [target],
                type: "PERSON", text: text, name: target.Entity.Name, deferUncertain: true);
            decision.Status.Should().Be(IdentityDecisionKind.Pending);
            decision.PendingEntityIds.Should().Equal("held");
            decision.Diagnostics.Should().Contain("writer_reference_uncertain_source");
            decision.ContextualEvidence.Should().BeNull();
        }
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("Could you remind me? Nadia Perez called.")]
    [InlineData("Nadia Perez called. She didn't stay.")]
    [InlineData("The sign read “closed”. Nadia Perez called.")]
    [InlineData("Nadia Perez, who repairs clocks, called.")]
    [InlineData("Nadia Perez celebrated with another volunteer.")]
    public async Task Uncertain_person_check_preserves_assertions_in_other_sentences(string text)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        foreach (var implied in new[] { true, false })
        {
            var decision = await Plan(new() { EntityId = "held", Quote = target.Entity.Name, Implied = implied, FullName = implied },
                [target], type: "PERSON", text: text, name: target.Entity.Name, deferUncertain: true);
            decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        }
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_supported_writer_reference_confirms_when_the_type_policy_allows_contextual_confirmation()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = Quote }, [Candidate("event-a")]);
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("event-a");
        decision.Diagnostics.Should().Contain("writer_reference_confirmed");
        decision.ContextualEvidence!.Verdict.Should().Be(IdentityAdjudicationVerdict.Same);
        decision.ContextualEvidence.Citations.Should().ContainSingle(c => c.SourceId == "current" && c.Quote == Quote);
        decision.Observation.SourceMessageIds.Should().Equal("current");
        decision.Observation.Name.Should().Be(EventName);
        _modelCalls.Should().Be(0, "the writer's reference already carries the judgment; no second paid call");
    }

    [Fact]
    public async Task A_writer_reference_works_without_any_adjudicator()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = Quote }, [Candidate("event-a")], withModel: false);
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("event-a");
    }

    [Fact]
    public async Task Without_contextual_confirmation_the_reference_is_kept_for_review_and_no_model_is_called()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = Quote }, [Candidate("event-a")], allowContextualConfirmation: false);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.PendingEntityIds.Should().Equal("event-a");
        decision.Diagnostics.Should().Contain("writer_reference_requires_review");
        decision.ContextualEvidence!.CandidateId.Should().Be("event-a");
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_reference_to_an_entity_that_is_not_a_candidate_falls_back_to_the_adjudicator()
    {
        var decision = await Plan(new() { EntityId = "elsewhere", Quote = Quote }, [Candidate("event-a")]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("writer_reference_not_candidate").And.Contain("contextual_uncertain");
        _modelCalls.Should().Be(1);
    }

    [Theory]
    [InlineData("alias", "Pip locked up", false)]
    [InlineData("alias", "Pip locked up", true)]
    [InlineData("name", "Pip locked up", false)]
    [InlineData("verified", "Pip locked up", false)]
    [InlineData("alias", "Píp locked up", false)]
    [InlineData("alias", "PIP locked up", false)]
    [InlineData("alias", "Pip met Pris Lane", false)]
    public async Task A_full_name_supplied_by_the_writer_cannot_settle_a_shared_quoted_nickname(
        string competing, string quote, bool reversed)
    {
        var first = Candidate("a", "Pris Lane", "PERSON");
        first = first with { Entity = first.Entity with { Aliases = ["Pip"] } };
        var second = Candidate("b", competing == "name" ? "Pip" : "Pierre Lee", "PERSON");
        if (competing == "alias") second = second with { Entity = second.Entity with { Aliases = ["Pip"] } };
        if (competing == "verified") second = second with
        {
            VerifiedAliases = [new() { Surface = "Pip", Namespace = "team", SourceId = "directory" }]
        };
        var decision = await Plan(new() { EntityId = "a", Quote = quote }, reversed ? [second, first] : [first, second],
            withModel: false, type: "PERSON", text: quote + ".", name: first.Entity.Name, aliases: ["Pip"]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.ConfirmedEntityId.Should().BeNull();
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
    }

    [Theory]
    [InlineData("Pris Lane locked up", "Pip")]
    [InlineData("Pip locked up", "Pippa")]
    [InlineData("Pip locked up", "Chip")]
    [InlineData("Pris Lane helped Pippa", "Pip")]
    public async Task A_distinct_nickname_or_a_quoted_full_name_keeps_the_supported_reference(string quote, string other)
    {
        var first = Candidate("a", "Pris Lane", "PERSON");
        var second = Candidate("b", "Pierre Lee", "PERSON");
        second = second with { Entity = second.Entity with { Aliases = [other] } };
        var decision = await Plan(new() { EntityId = "a", Quote = quote }, [first, second],
            withModel: false, type: "PERSON", text: quote + ".", name: first.Entity.Name, aliases: ["Pip"]);
        decision.ConfirmedEntityId.Should().Be("a");
    }

    [Fact]
    public async Task A_new_full_namesake_is_not_confirmed_even_if_the_writer_only_quotes_the_name()
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(new() { EntityId = "held", Quote = target.Entity.Name }, [target],
            type: "PERSON", text: "Another Nadia Perez joined the choir.", name: target.Entity.Name);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.ConfirmedEntityId.Should().BeNull();
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("A second Nadia Perez joined the choir.")]
    [InlineData("We hired a different Nadia Perez this month.")]
    [InlineData("Another  Nádia\tPérez joined the choir.")]
    [InlineData("One more Nadia Perez signed up.")]
    [InlineData("The other Nadia Perez also signed up.")]
    [InlineData("I met another person named Nadia Perez at dinner.")]
    [InlineData("A different tennis coach called Nádia Pérez teaches me now.")]
    [InlineData("There is a second volunteer by the name of Nadia Perez.")]
    [InlineData("Nadia Perez (a different person) runs the desk.")]
    [InlineData("Nadia Perez is not the same person we met at dinner.")]
    [InlineData("Nadia Perez, not the Nadia Perez from work, teaches art.")]
    public async Task An_implied_full_name_cannot_join_a_distinct_person(string text)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(new() { EntityId = "held", Quote = text, Implied = true }, [target],
            type: "PERSON", text: text, name: target.Entity.Name);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_same_distinguishing_words_keep_automated_review_from_rejoining_the_namesakes(bool gated)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(gated ? new() { EntityId = "held", Quote = target.Entity.Name, Gated = true, Implied = true } : null,
            [target], type: "PERSON", text: "Another Nadia Perez joined the choir.", name: target.Entity.Name);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("Nadia Perez joined another choir.")]
    [InlineData("I ordered another. Nadia Perez left early.")]
    [InlineData("Another Nadia Perez-Smith came by. Nadia Perez left early.")]
    [InlineData("Another volunteer thanked Nadia Perez.")]
    [InlineData("A second invitation for Nadia Perez arrived.")]
    [InlineData("Nadia Perez started a new role.")]
    [InlineData("Another Nadia Perezman joined. Nadia Perez left.")]
    [InlineData("Another person named the boat. Nadia Perez gave the speech.")]
    [InlineData("The other person named Nadia Perez-Smith came with Nadia Perez.")]
    [InlineData("Nadia Perez is a different person's coach.")]
    [InlineData("Nadia Perez is not the same person's coach.")]
    [InlineData("Nadia Perez, not the other volunteer, runs the desk.")]
    [InlineData("Another person asked whether Nadia Perez signed up.")]
    [InlineData("Nadia Perez met another person named Martin Howe.")]
    public async Task A_new_role_or_a_different_person_elsewhere_keeps_the_supported_reference(string text)
    {
        var target = Candidate("held", "Nadia Perez", "PERSON");
        var decision = await Plan(new() { EntityId = "held", Quote = target.Entity.Name }, [target],
            type: "PERSON", text: text, name: target.Entity.Name);
        decision.ConfirmedEntityId.Should().Be("held");
    }

    [Fact]
    public async Task The_same_ambiguous_alias_is_not_sent_for_a_second_automatic_guess()
    {
        var first = Candidate("a", "Pris Lane", "PERSON");
        var second = Candidate("b", "Pierre Lee", "PERSON");
        second = second with { Entity = second.Entity with { Aliases = ["Pip"] } };
        var decision = await Plan(new() { EntityId = "a", Quote = "Pip" }, [first, second],
            withModel: true, type: "PERSON", text: "Pip locked up.", name: first.Entity.Name, aliases: ["Pip"]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_stored_candidates_can_disclose_a_shared_quoted_alias_even_if_the_writer_only_returned_a_full_name(bool verified)
    {
        var first = Candidate("a", "Pris Lane", "PERSON");
        first = verified
            ? first with { VerifiedAliases = [new() { Surface = "Pip", Namespace = "team", SourceId = "directory" }] }
            : first with { Entity = first.Entity with { Aliases = ["Pip"] } };
        var second = Candidate("b", "Pierre Lee", "PERSON");
        second = second with { Entity = second.Entity with { Aliases = ["Pip"] } };
        var decision = await Plan(new() { EntityId = "a", Quote = "Pip" }, [first, second],
            withModel: false, type: "PERSON", text: "Pip locked up.", name: first.Entity.Name);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
    }

    [Fact]
    public async Task Two_identically_named_candidates_make_the_reference_ambiguous()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = Quote }, [Candidate("event-a"), Candidate("event-b")]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.ConfirmedEntityId.Should().BeNull();
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
        _modelCalls.Should().Be(1);
    }

    [Theory]
    [InlineData("event-a")]
    [InlineData("event-b")]
    public async Task Reversed_identical_candidates_stay_ambiguous_for_either_reference(string referenced)
    {
        // ILCS CROSS-02 candidate-order-reversed: the order a backend returns identical candidates in cannot pick a winner.
        var decision = await Plan(new() { EntityId = referenced, Quote = Quote }, [Candidate("event-b"), Candidate("event-a")]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.ConfirmedEntityId.Should().BeNull();
        decision.PendingEntityIds.Should().BeEquivalentTo(["event-a", "event-b"]);
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
    }

    [Theory]
    [InlineData("Ilana Frost", true, true)]
    [InlineData("Mila Hayes", true, false)]
    [InlineData("Mila Hayes", false, true)]
    public async Task A_writer_cannot_use_another_candidates_full_name_as_its_sole_person_citation(
        string quote, bool guard, bool agrees)
    {
        var decision = await Plan(new() { EntityId = "a", Quote = quote },
            [Candidate("a", "Ilana Frost", "PERSON")],
            type: "PERSON", text: "Mila Hayes delivered the order to Ilana Frost.", name: "Ilana Frost",
            approximate: [Candidate("b", "Mila Hayes", "PERSON")], deferUncertain: guard);
        decision.Status.Should().Be(agrees ? IdentityDecisionKind.Confirmed : IdentityDecisionKind.Pending);
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_quote_absent_from_the_current_message_cannot_support_the_reference()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = "the go-live on December 11" }, [Candidate("event-a")]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("writer_reference_unsupported_quote");
    }

    [Theory]
    [InlineData("a", "Ilana Frost collected an order.", "writer_reference_unsupported_quote")]
    [InlineData("unknown", "Mila Hayes delivered the order to Ilana Frost.", "writer_reference_not_candidate")]
    public async Task An_ineligible_reference_cannot_veto_a_separate_person_review(
        string target, string text, string reason)
    {
        var decision = await Plan(new() { EntityId = target, Quote = "Mila Hayes" },
            [Candidate("a", "Ilana Frost", "PERSON")], name: "Ilana Frost", type: "PERSON", text: text,
            approximate: [Candidate("b", "Mila Hayes", "PERSON")], deferUncertain: true);
        decision.Diagnostics.Should().Contain(reason);
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task A_vetoed_candidate_cannot_be_confirmed_by_a_reference()
    {
        var decision = await Plan(new() { EntityId = "event-a", Quote = Quote }, [Candidate("event-a", type: "PERSON")]);
        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().BeNull();
        decision.Diagnostics.Should().Contain("writer_reference_not_candidate");
    }

    [Fact]
    public async Task A_reference_to_an_observation_already_confirmed_elsewhere_resolves_to_its_identity()
    {
        // Every observation is an Entity node; the writer can be shown one that a decision already confirmed into the
        // event. It is no candidate itself, so the reference is resolved through that decision (owner-scoped).
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.GetAsync("identity-decision-k1", "bruna", Arg.Any<CancellationToken>()).Returns(new IdentityDecision
        {
            DecisionId = "identity-decision-k1", ObservationKey = "k1", Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = "event-a",
            Policy = new(), Observation = new() { EntityId = "identity-observation-k1", Name = EventName, Type = "EVENT", OwnerId = "bruna",
                Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
            Context = new(), CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        });
        var decision = await Plan(new() { EntityId = "identity-observation-k1", Quote = Quote }, [Candidate("event-a")], store: store);
        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("event-a");
        decision.Diagnostics.Should().Contain("writer_reference_resolved").And.Contain("writer_reference_confirmed");
        _modelCalls.Should().Be(0);
    }

    [Fact]
    public async Task An_unresolvable_observation_reference_still_falls_back()
    {
        var store = Substitute.For<IIdentityDecisionRepository>();
        store.GetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((IdentityDecision?)null);
        var decision = await Plan(new() { EntityId = "identity-observation-unknown", Quote = Quote }, [Candidate("event-a")], store: store);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().Contain("writer_reference_not_candidate");
        _modelCalls.Should().Be(1);
    }

    [Fact]
    public async Task No_reference_leaves_the_existing_decision_and_diagnostics_unchanged()
    {
        var decision = await Plan(null, [Candidate("event-a")]);
        decision.Status.Should().Be(IdentityDecisionKind.Pending);
        decision.Diagnostics.Should().NotContain(d => d.StartsWith("writer_reference", StringComparison.Ordinal));
        _modelCalls.Should().Be(1);
    }

    // ── IDENTITY-NAMESAKE-WRITER-MERGE (IKB-3, whos-who-v1 statements 8 and 13) ──

    [Theory]
    [InlineData("My niece Valentina started school this year, she is six.")]
    [InlineData("Valentina, my niece, started school this year.")]
    [InlineData("Valentina is my niece and she started school this year.")]
    public async Task A_reference_the_turn_ties_to_another_relation_than_the_stored_person_s_role_is_not_confirmed(string text)
    {
        // The store-aware writer referred "my niece Valentina" to the stored designer Valentina Ríos, and identity confirmed it:
        // the quote was in the turn and she was the only Valentina. The turn's own words tie her to the owner as a niece, which
        // the stored person is not known to be: that is not agreement, so the reference is kept for review instead.
        var decision = await Plan(new() { EntityId = "designer", Quote = "Valentina" },
            [Candidate("designer", "Valentina Ríos", "PERSON", "The designer on Atlas")], withModel: false, type: "PERSON",
            text: text, name: "Valentina Ríos");

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().BeNull();
        decision.Diagnostics.Should().Contain("writer_reference_relation_conflict").And.NotContain("writer_reference_confirmed");
    }

    [Fact]
    public async Task A_reference_the_turn_ties_to_the_stored_person_s_own_relation_still_confirms()
    {
        var decision = await Plan(new() { EntityId = "sister", Quote = "Marta" },
            [Candidate("sister", "Marta", "PERSON", "The user's sister, a nurse in Rosario")], withModel: false, type: "PERSON",
            text: "My sister Marta called me today.", name: "Marta");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("sister");
        decision.Diagnostics.Should().Contain("writer_reference_confirmed");
    }

    /// <summary>
    /// IDENTITY-HARD-CASES A2: in whos-who-v2 every run merged two people of one first name, one met as a partner's parent
    /// ("X's parents, A and B"), the other as the owner's boss: the writer referred the boss to the stored parent and the
    /// guard read the parent as known as nothing (no "parent" in its words, no reading of the list form). A person met as
    /// someone's parent, then called "my boss", is two descriptions; the reference stays for review.
    /// </summary>
    [Fact]
    public async Task A_person_met_as_someone_s_parent_is_not_the_owner_s_boss_of_that_name()
    {
        var parent = Candidate("parent", "Marta", "PERSON",
            knownAs: [.. IdentityRelationCue.FromFactsAndSources(new Entity { EntityId = "parent", Name = "Marta", Type = "PERSON",
                Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch }, [], ["Tomás's parents, Iker and Marta, live in Bilbao."])]);

        var decision = await Plan(new() { EntityId = "parent", Quote = "Marta" }, [parent], withModel: false, type: "PERSON",
            text: "My boss Marta put my name forward for the project.", name: "Marta");

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_relation_conflict");
    }

    /// <summary>
    /// IDENTITY-HARD-CASES D, the paid check of 24 Nov (ihc1-v2-glm-3, statement 113): two people of one first name were
    /// stored as "X" and "grown-up X"; "X was on call the first night" (only earlier facts say which) was referred to the
    /// wrong one and confirmed. A bare name another candidate's name holds is the writer's guess: kept for review.
    /// </summary>
    [Fact]
    public async Task A_bare_name_another_candidate_s_name_holds_is_not_confirmed()
    {
        var decision = await Plan(new() { EntityId = "rafa", Quote = "Rafa" },
            [Candidate("rafa", "Rafa", "PERSON"), Candidate("big-rafa", "big Rafa", "PERSON")], withModel: false, type: "PERSON",
            text: "Rafa was on call the first night and didn't sleep.", name: "Rafa");

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
    }

    /// <summary>
    /// ER-GUARD-PRUNE (29 Nov): the branch that held a writer's full name when the turn named the person only by a first name
    /// another stored person holds (IDENTITY-FIRSTNAME-NAMESAKES) was wrong in 118 of its scored refusals across the stored
    /// runs, and its 4 right ones ended in a wrong merge anyway. It is gone: the writer saw both and chose, and the checks
    /// for a bare name another candidate holds and for a relation the turn gives still apply.
    /// </summary>
    [Fact]
    public async Task A_first_name_the_writer_wrote_out_as_one_stored_person_s_full_name_confirms_beside_a_namesake()
    {
        var decision = await Plan(new() { EntityId = "ines-varela", Quote = "Inés lost her first tooth" },
            [Candidate("ines-varela", "Inés Varela", "PERSON"), Candidate("ines", "Inés", "PERSON")], withModel: false, type: "PERSON",
            text: "Inés lost her first tooth yesterday.", name: "Inés Varela");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().NotContain("writer_reference_ambiguous");
    }

    [Fact]
    public async Task The_full_name_in_the_turn_still_confirms_beside_a_first_name_namesake()
    {
        var decision = await Plan(new() { EntityId = "ines-varela", Quote = "Inés Varela" },
            [Candidate("ines-varela", "Inés Varela", "PERSON"), Candidate("ines", "Inés", "PERSON")], withModel: false, type: "PERSON",
            text: "Inés Varela sent the drawings for the shop.", name: "Inés Varela");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed, "the turn itself names which one");
    }

    [Fact]
    public async Task A_first_name_no_other_candidate_shares_still_confirms_the_full_name_the_writer_gave()
    {
        var decision = await Plan(new() { EntityId = "ines-varela", Quote = "Inés sent" },
            [Candidate("ines-varela", "Inés Varela", "PERSON"), Candidate("marta", "Marta", "PERSON")], withModel: false, type: "PERSON",
            text: "Inés sent the drawings for the shop.", name: "Inés Varela");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed, "only one stored person is called Inés");
    }

    [Fact]
    public async Task A_name_that_holds_a_bare_namesake_s_name_still_confirms()
    {
        var decision = await Plan(new() { EntityId = "big-rafa", Quote = "big Rafa" },
            [Candidate("rafa", "Rafa", "PERSON"), Candidate("big-rafa", "big Rafa", "PERSON")], withModel: false, type: "PERSON",
            text: "big Rafa was on call the first night.", name: "big Rafa");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed, "the message itself says which one");
    }

    [Theory]
    [InlineData("My mum Marta called me today.")]
    [InlineData("My mother, Marta, called me today.")]
    public async Task A_person_met_as_a_parent_may_still_be_the_owner_s_mother(string text)
    {
        var parent = Candidate("parent", "Marta", "PERSON", knownAs: ["parent"]);

        var decision = await Plan(new() { EntityId = "parent", Quote = "Marta" }, [parent], withModel: false, type: "PERSON",
            text: text, name: "Marta");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed, "a mother is a parent: no disagreement");
    }

    [Theory]
    [InlineData("Tomás's parents, Iker and Marta, live in Bilbao.", "Marta", "parent")]
    [InlineData("Tomás's parents, Iker and Marta, live in Bilbao.", "Iker", "parent")]
    [InlineData("Her sister, Marta, lives in Bilbao.", "Marta", "sister")]
    public void A_relation_given_to_a_list_or_an_apposition_is_read(string text, string name, string relation) =>
        IdentityRelationCue.InText(text, [name]).Should().Contain(relation);

    [Theory]
    [InlineData("My parents, Iker and Marta, came over.", "Marta", "parent")]
    [InlineData("My mum, Marta, came over.", "Marta", "mother")]
    public void The_owner_s_relation_given_as_an_apposition_is_read(string text, string name, string relation) =>
        IdentityRelationCue.InTurn(text, [name]).Should().Contain(relation);

    /// <summary>
    /// ER-GUARD-PRUNE (29 Nov): an apposition with an article, or "next door" as a neighbour, is read by neither identity
    /// nor recall's namesake filter (ER-APPOSITION-GUARD fired on one v4 statement only, in every stored run).
    /// </summary>
    [Theory]
    [InlineData("Grace, the girl next door, babysits Ama on Friday nights.", "Grace")]
    [InlineData("Hazel, the nurse educator on 4B, asked for a session.", "Hazel")]
    [InlineData("Kwame, a teacher at the school, came to dinner.", "Kwame")]
    public void An_apposition_with_an_article_is_read_by_neither_identity_nor_recall(string text, string name)
    {
        IdentityRelationCue.InTurn(text, [name]).Should().BeEmpty();
        IdentityRelationCue.InText(text, [name]).Should().BeEmpty();
        IdentityRelationCue.InQuestion(text).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Adwoa named him after Rocky, the boxing film, which she loves.", "Rocky")]
    [InlineData("Our pastor is also a Daniel, Pastor Daniel, a big man with an even bigger voice.", "Daniel")]
    [InlineData("Grace at the office has offered Grace next door a holiday job.", "Grace")]
    public void An_apposition_without_a_relation_word_or_a_name_without_an_apposition_says_nothing(string text, string name) =>
        IdentityRelationCue.InTurn(text, [name]).Should().BeEmpty();

    [Theory]
    [InlineData(null)]
    [InlineData("Lives in Rosario and likes tango")]
    public async Task A_reference_to_a_person_with_no_known_role_still_confirms(string? description)
    {
        // Nothing stored contradicts the turn, so the writer's judgment stands as before.
        var decision = await Plan(new() { EntityId = "marta", Quote = "Marta" },
            [Candidate("marta", "Marta", "PERSON", description)], withModel: false, type: "PERSON",
            text: "My sister Marta called me today.", name: "Marta");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("marta");
    }

    [Fact]
    public async Task A_turn_with_no_relation_still_confirms_a_person_with_a_role()
    {
        var decision = await Plan(new() { EntityId = "designer", Quote = "Valentina" },
            [Candidate("designer", "Valentina Ríos", "PERSON", "The designer on Atlas")], withModel: false, type: "PERSON",
            text: "Valentina finished the new checkout mock-ups today.", name: "Valentina Ríos");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("designer");
    }

    [Fact]
    public async Task A_pet_the_turn_calls_another_animal_than_the_stored_one_is_not_confirmed()
    {
        var decision = await Plan(new() { EntityId = "cat", Quote = "Luna" },
            [Candidate("cat", "Luna", "ANIMAL", "A Persian cat who sleeps on the sofa")], withModel: false, type: "ANIMAL",
            text: "My dog Luna turned three last week.", name: "Luna");

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_relation_conflict");
    }

    [Fact]
    public async Task A_stored_person_known_only_by_a_fact_is_held_against_the_turn_too()
    {
        // The store-aware writer gives entities no description: the designer is known as one from her fact, which the backend
        // reads into KnownAs. That is the run IKB-3 found.
        var decision = await Plan(new() { EntityId = "designer", Quote = "Valentina" },
            [Candidate("designer", "Valentina Ríos", "PERSON", knownAs: ["is the designer on Atlas"])], withModel: false, type: "PERSON",
            text: "My niece Valentina started school this year, she is six.", name: "Valentina Ríos");

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_relation_conflict");
    }

    // ── IDENTITY-NICKNAME-SPLIT: the writer refers a short form ("Bea") to the stored person, under the stored name ──

    /// <summary>
    /// The writer now sends a person called by a short form under the stored name, with the short form as an alias. The turn
    /// names the short form, not the stored name, so the relation guard must read the alias too: otherwise "my niece Bea"
    /// referred to a stored architect would be confirmed, the relation unseen.
    /// </summary>
    [Fact]
    public async Task A_reference_under_a_short_form_the_turn_ties_to_another_relation_is_not_confirmed()
    {
        var decision = await Plan(new() { EntityId = "architect", Quote = "My niece Bea" },
            [Candidate("architect", "Beatriz Molina", "PERSON", "The architect on the new library")], withModel: false, type: "PERSON",
            text: "My niece Bea lost her first tooth yesterday.", name: "Beatriz Molina", aliases: ["Bea"]);

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_relation_conflict").And.NotContain("writer_reference_confirmed");
    }

    [Fact]
    public async Task A_reference_under_a_short_form_with_no_relation_in_the_turn_confirms()
    {
        var decision = await Plan(new() { EntityId = "architect", Quote = "Bea finished the floor plans" },
            [Candidate("architect", "Beatriz Molina", "PERSON", "The architect on the new library")], withModel: false, type: "PERSON",
            text: "Bea finished the floor plans today.", name: "Beatriz Molina", aliases: ["Bea"]);

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.ConfirmedEntityId.Should().Be("architect");
        decision.Observation.Aliases.Should().Equal("Bea");
    }

    [Fact]
    public void What_a_candidate_is_known_as_comes_from_the_facts_that_say_what_it_is()
    {
        var entity = new Entity { EntityId = "v", Name = "Valentina Ríos", Aliases = ["Vale"], Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };
        var known = IdentityRelationCue.FromFacts(entity, [
            ("Valentina Ríos", "is", "the designer on Atlas"),
            ("Vale", "works as", "a UX lead"),
            ("user", "has niece", "Valentina Ríos"),
            ("Valentina Ríos", "moved to", "the Madrid office"),
            ("Valentina Ríos", "works with", "my sister"),
            ("Marco", "is", "a designer"),
        ]);

        known.Should().Equal("is the designer on Atlas", "works as a UX lead", "has niece");
        IdentityRelationCue.Known(new IdentityCandidate { Entity = entity, KnownAs = known }).Should().BeEquivalentTo(["designer", "niece"]);
    }

    [Fact]
    public void With_no_fact_saying_what_it_is_the_candidate_s_own_sentence_does()
    {
        // IKB-TIER2-RERUN, re-run 1: no fact was stored from the designer's sentence.
        var entity = new Entity { EntityId = "v", Name = "Valentina Ríos", Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };

        var known = IdentityRelationCue.FromFactsAndSources(entity, [("Valentina Ríos", "moved to", "the Madrid office")],
            ["Valentina Ríos is the designer on Atlas.", "Marco is my brother and Valentina Ríos sat next to him.", ""]);

        known.Should().Equal("designer");
        IdentityRelationCue.Known(new IdentityCandidate { Entity = entity, KnownAs = known }).Should().BeEquivalentTo(["designer"]);
        IdentityRelationCue.Disagree(IdentityRelationCue.InTurn("My niece Valentina started school this year.", ["Valentina Ríos"]),
            IdentityRelationCue.Known(new IdentityCandidate { Entity = entity, KnownAs = known })).Should().BeTrue();
        IdentityRelationCue.FromFactsAndSources(entity, [], []).Should().BeEmpty("nothing known is no disagreement");
    }

    [Theory]
    [InlineData("My niece Valentina started school.", "niece")]
    [InlineData("My little niece Valentina started school.", "niece")]
    [InlineData("Marco is my brother and Valentina is his friend.", null)]
    [InlineData("My sister's cat Valentina sleeps on the sofa.", "cat")]
    [InlineData("Clara's cat and Valentina get along.", null)]
    public void Only_the_word_next_to_the_name_is_its_relation(string text, string? relation)
    {
        var found = IdentityRelationCue.InText(text, ["Valentina"]);
        if (relation is null) found.Should().BeEmpty(); else found.Should().Equal(relation);
    }

    [Theory]
    [InlineData("My little niece Valentina lost a tooth.", "niece")]
    [InlineData("Valentina (my niece) lost a tooth.", "niece")]
    [InlineData("Valentina, our designer, sent the mock-ups.", "designer")]
    [InlineData("Valentina sent the mock-ups.", null)]
    [InlineData("My friend's sister Valentina called.", null)]
    public void The_turn_s_relation_for_a_name_is_read_from_its_own_words(string text, string? expected)
    {
        var found = IdentityRelationCue.InTurn(text, ["Valentina Ríos"]);
        if (expected is null) found.Should().BeEmpty();
        else found.Should().Contain(expected);
    }

    /// <summary>An alias given with "also called" lets a supported reference confirm.</summary>
    [Fact]
    public async Task An_alias_given_with_also_called_is_not_a_namesake_cue()
    {
        var decision = await Plan(new() { EntityId = "team-a", Quote = "the Eagles, also called the Birds" },
            [Candidate("team-a", "the Eagles", "ORGANIZATION")], type: "ORGANIZATION",
            text: "We watched the Eagles, also called the Birds, win on Sunday.", name: "the Eagles");

        decision.Status.Should().Be(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().NotContain("writer_reference_namesake_cue");
    }

    /// <summary>
    /// IDENTITY-THING-NAMESAKES (the sealed v4, 25 Nov): "Adom delivered the last load of blocks a week late" was referred by
    /// the writer to the stored caterer Adom and confirmed; the stored supplier also called Adom was never offered. The exact
    /// lookup had found the caterer, the approximate routes found it again first, and that hit took one of their few slots, so
    /// the supplier lost the last one. Asked for as many more as the exact lookup found, the routes offer it, and a bare name
    /// another candidate's name holds keeps the writer's guess for review.
    /// </summary>
    [Fact]
    public async Task An_exact_candidate_found_again_does_not_take_an_approximate_slot_from_a_namesake()
    {
        var caterer = Candidate("org-caterer", "Adom", "ORGANIZATION");
        var decision = await Plan(new() { EntityId = "org-caterer", Quote = "Adom delivered" }, [caterer], type: "ORGANIZATION",
            text: "Adom delivered the last load of blocks a week late, again.", name: "Adom",
            approximate: [caterer, Candidate("org-team-1", "the Lions", "ORGANIZATION"), Candidate("org-team-2", "the Lions", "ORGANIZATION"),
                Candidate("org-supplier", "the supplier called Adom", "ORGANIZATION")]);

        decision.Status.Should().NotBe(IdentityDecisionKind.Confirmed);
        decision.Diagnostics.Should().Contain("writer_reference_ambiguous");
    }
}
