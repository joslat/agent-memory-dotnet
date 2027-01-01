using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// Identity questions (F07, the user route, minimal): the owner's open "which Anna?" questions, grouped and ranked without a model, and
/// the owner's answer recorded as the owner's own review (rank 5). Driven with a fake store that keeps decisions as the real one does.
/// </summary>
public sealed class IdentityQuestionsTests
{
    private const string Owner = "owner";
    private static readonly DateTimeOffset Day = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeDecisions _store = new();
    private readonly IEntityRepository _entities = Substitute.For<IEntityRepository>();
    private readonly IFactRepository _facts = Substitute.For<IFactRepository>();
    private readonly Dictionary<string, Entity> _people = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Fact> _factRows = new(StringComparer.Ordinal);

    public IdentityQuestionsTests()
    {
        _store.Lookup = id => _people.TryGetValue(id, out var person) ? person : null;
        _entities.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var id = call.ArgAt<string>(0);
            if (_people.TryGetValue(id, out var person)) return person;
            // A person an answer created: the observation of a decision that became its own identity.
            return _store.Stored.Values.Where(d => d.Status == IdentityDecisionKind.New && d.Observation.EntityId == id).Select(d => d.Observation).FirstOrDefault();
        });
        _facts.GetByIdAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call => _factRows.GetValueOrDefault(call.ArgAt<string>(0)));
        Person("anna-a", "Anna"); Person("anna-b", "Anna");
    }

    private void Person(string id, string name, string type = "PERSON")
    {
        _people[id] = new Entity { EntityId = id, OwnerId = Owner, Name = name, Type = type, Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch };
        _store.People.Add(new PersonNames(id, name, [name]));
    }

    private void Fact(string id, string message, string subject = "Anna")
        => _factRows[id] = new Fact
        {
            FactId = id, OwnerId = Owner, Subject = subject, Predicate = "likes", Object = "tea", Confidence = 1, SourceMessageIds = [message],
            CreatedAtUtc = DateTimeOffset.UnixEpoch,
        };

    private void Held(string id, string message, string session, string[] candidates, string[]? facts = null, string said = "Anna",
        string? type = "PERSON", int minute = 0)
    {
        foreach (var fact in facts ?? []) if (!_factRows.ContainsKey(fact)) Fact(fact, message, said);
        _store.Held.Add((new UnresolvedMention
        {
            Id = id, OwnerId = Owner, Said = said, SaidCanonical = said.Trim().ToLowerInvariant(), SaidType = type, Origin = "scan",
            SourceMessageIds = [message], CandidateIds = candidates, FactIds = facts ?? [], CreatedAtUtc = Day,
            SaidAtUtc = Day.AddMinutes(minute),
        }, session));
    }

    private IdentityQuestions Service(bool reopen = false) =>
        new(IdentityConfiguration.Capture(new IdentityResolutionOptions { Enabled = true }), _store, _entities, _facts, TimeProvider.System,
            active: true, reopenClosesOnReview: reopen);

    private static IdentityAnswer Same(IdentityQuestion question, string entityId, string actor = Owner, string operation = "answer-1") =>
        new() { QuestionId = question.QuestionId, Kind = IdentityAnswerKind.SamePerson, EntityId = entityId, Actor = actor, OperationId = operation };

    private static IdentityAnswer Else(IdentityQuestion question, string actor = Owner, string operation = "answer-1") =>
        new() { QuestionId = question.QuestionId, Kind = IdentityAnswerKind.SomeoneElse, Actor = actor, OperationId = operation };

    // ── What makes a question, and its id ─────────────────────────────────────

    [Fact]
    public async Task Held_mentions_of_one_name_one_candidate_set_and_one_session_are_one_question()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"], minute: 1);
        Held("rec-2", "m6", "s2", ["anna-b", "anna-a"], ["f2"], said: "anna", minute: 2);
        Held("rec-3", "m7", "s2", ["anna-a", "anna-b"], said: "Anna ", minute: 3);
        Held("rec-4", "m9", "s3", ["anna-a", "anna-b"], ["f4"], minute: 9);

        var questions = await Service().ListOpenAsync(Owner);

        questions.Should().HaveCount(2, "one question per session, whatever the case or spacing of the name and the candidates' order");
        var second = questions.Single(q => q.SessionId == "s2");
        second.HeldMentionIds.Should().Equal("rec-1", "rec-2", "rec-3");
        second.Candidates.Select(c => c.EntityId).Should().Equal("anna-a", "anna-b");
        second.Candidates.Select(c => c.Label).Should().Equal("Anna", "Anna");
        second.SaidForm.Should().Be("Anna");
        second.SourceMessageIds.Should().Equal("m5", "m6", "m7");
        second.FactsAffected.Should().Be(2);
        questions.Single(q => q.SessionId == "s3").HeldMentionIds.Should().Equal("rec-4");
    }

    [Fact]
    public async Task The_question_id_is_a_stable_hash_of_owner_form_sorted_candidates_and_session()
    {
        Held("rec-1", "m5", "s2", ["anna-b", "anna-a"]);

        var first = (await Service().ListOpenAsync(Owner)).Single();
        var again = (await Service().ListOpenAsync(Owner)).Single();

        again.QuestionId.Should().Be(first.QuestionId);
        first.QuestionId.Should().Be(IdentityQuestions.QuestionIdOf(Owner, "anna", ["anna-a", "anna-b"], "s2"));
        IdentityQuestions.QuestionIdOf(Owner, "anna", ["anna-a", "anna-b"], "s3").Should().NotBe(first.QuestionId, "the session is part of it");
        IdentityQuestions.QuestionIdOf("other", "anna", ["anna-a", "anna-b"], "s2").Should().NotBe(first.QuestionId, "the owner is part of it");
        IdentityQuestions.QuestionIdOf(Owner, "anna", ["anna-a"], "s2").Should().NotBe(first.QuestionId, "the candidates are part of it");
    }

    [Fact]
    public async Task Questions_are_ranked_by_the_facts_an_answer_binds_then_by_the_latest_mention()
    {
        Held("rec-few", "m1", "s1", ["anna-a", "anna-b"], ["f1"], minute: 1);
        Held("rec-many", "m2", "s2", ["anna-a", "anna-b"], ["f2", "f3", "f4"], minute: 2);
        Held("rec-late", "m3", "s3", ["anna-a", "anna-b"], ["f5"], minute: 30);

        var questions = await Service().ListOpenAsync(Owner);

        questions.Select(q => q.HeldMentionIds.Single()).Should().Equal("rec-many", "rec-late", "rec-few");
        (await Service().ListOpenAsync(Owner, limit: 1)).Single().HeldMentionIds.Should().Equal("rec-many");
    }

    [Fact]
    public async Task A_mention_already_decided_or_answered_not_a_person_or_with_no_candidate_is_no_question()
    {
        Held("rec-open", "m1", "s1", ["anna-a"]);
        Held("rec-org", "m2", "s1", ["anna-a"], said: "Acme", type: "ORGANIZATION");
        Held("rec-none", "m3", "s1", ["gone"], said: "Zoe");
        Held("rec-decided", "m4", "s2", ["anna-a"]);
        _store.Stored[HeldRecordLink.DecisionId("rec-decided")] = FakeDecisions.Decision(HeldRecordLink.DecisionId("rec-decided"), "Anna",
            IdentityDecisionKind.Confirmed, confirmed: "anna-a");
        Held("rec-answered", "m5", "s3", ["anna-a"]);
        _store.Notes.Add(("rec-answered", IdentityQuestions.UserSomeoneElse, null));

        var questions = await Service().ListOpenAsync(Owner);

        questions.SelectMany(q => q.HeldMentionIds).Should().Equal("rec-open");
    }

    [Fact]
    public async Task Candidates_are_read_at_list_time_a_live_person_of_the_said_name_joins_the_record_s_own()
    {
        // F07 amendment, rule 1: the record was held before the second Anna was stored; she is a candidate now.
        Held("rec-1", "m5", "s2", ["anna-a"]);
        Person("anna-c", "anna");
        Person("bob", "Bob");

        var question = (await Service().ListOpenAsync(Owner)).Single();

        question.Candidates.Select(c => c.EntityId).Should().Equal("anna-a", "anna-b", "anna-c");
        question.QuestionId.Should().Be(IdentityQuestions.QuestionIdOf(Owner, "anna", ["anna-a", "anna-b", "anna-c"], "s2"));
    }

    [Fact]
    public async Task A_pending_person_decision_is_a_question_with_its_own_observation_left_out()
    {
        var pending = FakeDecisions.Decision("decision-1", "Anna", IdentityDecisionKind.Pending, pending: ["anna-a"], observation: "obs-1",
            sources: ["m8"]);
        _store.AddPending(pending, "s4", bound: 3);
        _store.People.Add(new PersonNames("obs-1", "Anna", ["Anna"]));

        var question = (await Service().ListOpenAsync(Owner)).Single();

        question.DecisionIds.Should().Equal("decision-1");
        question.HeldMentionIds.Should().BeEmpty();
        question.SessionId.Should().Be("s4");
        question.FactsAffected.Should().Be(3);
        question.Candidates.Select(c => c.EntityId).Should().Equal("anna-a", "anna-b");
    }

    // ── The answer ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_answer_by_anyone_but_the_owner_is_refused_and_changes_nothing()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();

        var result = await Service().AnswerAsync(Same(question, "anna-a", actor: "system:held-record-pass"), Owner);

        result.Refused.Should().Be(1);
        result.RefusedCodes.Should().Equal(IdentityQuestions.ActorNotOwner);
        result.Applied.Should().Be(0);
        _store.Saves.Should().BeEmpty();
        _store.Reviews.Should().BeEmpty();
        (await Service().AnswerAsync(Else(question, actor: "someone"), Owner)).RefusedCodes.Should().Equal(IdentityQuestions.ActorNotOwner);
    }

    [Fact]
    public async Task Same_person_links_the_held_mention_by_the_held_record_decision_confirmed_by_the_owner()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();

        var result = await Service().AnswerAsync(Same(question, "anna-b"), Owner);

        result.Applied.Should().Be(1);
        result.Refused.Should().Be(0);
        result.FactsBound.Should().Be(1);
        result.EntityId.Should().Be("anna-b");
        result.ClosesReopened.Should().BeNull("reopening is off");
        var save = _store.Saves.Should().ContainSingle().Subject;
        save.Decision.DecisionId.Should().Be(HeldRecordLink.DecisionId("rec-1"), "the same decision the held-record pass would make, so no pass answers it again");
        save.Decision.ObservationKey.Should().Be("held-record-pass:rec-1");
        save.Decision.PendingEntityIds.Should().Equal("anna-b");
        save.Bindings.Should().ContainSingle().Which.Should().Be(new IdentityFactBinding { FactId = "f1", Role = IdentityFactRole.Subject });
        save.Decision.Context.Sources.Should().ContainSingle().Which.SourceId.Should().Be("m5");
        var review = _store.Reviews.Should().ContainSingle().Subject;
        review.Action.Should().Be(IdentityReviewAction.Confirm);
        review.CandidateEntityId.Should().Be("anna-b");
        review.Actor.Should().Be(Owner, "the owner is the actor: the user's rank");
        review.OperationId.Should().Be(IdentityQuestions.ReviewOperation("answer-1", save.Decision.DecisionId, IdentityReviewAction.Confirm, "anna-b"));
        review.ReopenRelyingCloses.Should().BeFalse();
        _store.Notes.Should().Equal(("rec-1", IdentityQuestions.UserLinked, "anna-b"));
    }

    [Fact]
    public async Task Someone_else_proposes_every_candidate_then_the_owner_rejects_each_so_the_mention_is_its_own_person()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();

        var result = await Service().AnswerAsync(Else(question), Owner);

        result.Applied.Should().Be(1);
        result.FactsBound.Should().Be(1);
        var save = _store.Saves.Should().ContainSingle().Subject;
        save.Decision.PendingEntityIds.Should().Equal("anna-a", "anna-b");
        _store.Reviews.Select(r => (r.Action, r.CandidateEntityId, r.Actor)).Should().Equal(
            (IdentityReviewAction.Reject, "anna-a", Owner), (IdentityReviewAction.Reject, "anna-b", Owner));
        var decided = _store.Stored[save.Decision.DecisionId];
        decided.Status.Should().Be(IdentityDecisionKind.New, "no candidate is her: she is a person of her own, her fact bound to her");
        result.EntityId.Should().Be(HeldRecordLink.ObservationId("rec-1"));
        _store.Notes.Should().Equal(("rec-1", IdentityQuestions.UserSomeoneElse, HeldRecordLink.ObservationId("rec-1")));
    }

    [Fact]
    public async Task Someone_else_for_two_mentions_of_one_question_makes_one_person_not_two()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"], minute: 1);
        Held("rec-2", "m6", "s2", ["anna-a", "anna-b"], ["f2"], minute: 2);
        var question = (await Service().ListOpenAsync(Owner)).Single();

        var result = await Service().AnswerAsync(Else(question), Owner);

        result.Applied.Should().Be(2);
        result.FactsBound.Should().Be(2);
        var person = HeldRecordLink.ObservationId("rec-1");
        _store.Stored[HeldRecordLink.DecisionId("rec-2")].ConfirmedEntityId.Should().Be(person, "the second mention is linked to the person the first became");
        _store.Reviews.Last().Actor.Should().Be(Owner);
    }

    [Fact]
    public async Task A_retried_answer_applies_nothing_again()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();
        (await Service().AnswerAsync(Else(question), Owner)).Applied.Should().Be(1);
        var saves = _store.Saves.Count; var reviews = _store.Reviews.Count;

        var retried = await Service().AnswerAsync(Else(question), Owner);

        retried.Applied.Should().Be(0);
        retried.AlreadyApplied.Should().Be(1);
        retried.Refused.Should().Be(0);
        _store.Saves.Should().HaveCount(saves);
        _store.Reviews.Should().HaveCount(reviews);
        (await Service().ListOpenAsync(Owner)).Should().BeEmpty("the answered mention is no longer open");
        var other = await Service().AnswerAsync(Else(question, operation: "answer-2"), Owner);
        other.Applied.Should().Be(0);
        other.RefusedCodes.Should().ContainSingle().Which.Should().Be(IdentityQuestions.QuestionChanged, "another answer to an answered question finds it gone");
    }

    [Fact]
    public async Task A_candidate_that_appears_between_the_list_and_the_answer_refuses_the_whole_answer()
    {
        // F07 amendment, rule 3: the host listed two Annas; a third is stored before the answer arrives.
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();
        Person("anna-c", "Anna");

        var result = await Service().AnswerAsync(Else(question), Owner);

        result.RefusedCodes.Should().Equal(IdentityQuestions.QuestionChanged);
        result.Applied.Should().Be(0);
        _store.Saves.Should().BeEmpty();
        _store.Reviews.Should().BeEmpty();
        (await Service().ListOpenAsync(Owner)).Single().QuestionId.Should().NotBe(question.QuestionId, "listed again, the question has a new id");
    }

    [Fact]
    public async Task Same_person_must_name_one_of_the_question_s_candidates()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        Person("bob", "Bob");
        var question = (await Service().ListOpenAsync(Owner)).Single();

        var result = await Service().AnswerAsync(Same(question, "bob"), Owner);

        result.RefusedCodes.Should().Equal(IdentityQuestions.NotACandidate);
        _store.Saves.Should().BeEmpty();
    }

    [Fact]
    public async Task A_pending_decision_is_confirmed_or_has_each_candidate_rejected_by_the_owner()
    {
        _store.AddPending(FakeDecisions.Decision("decision-1", "Anna", IdentityDecisionKind.Pending, pending: ["anna-a", "anna-b"], observation: "obs-1",
            sources: ["m8"]), "s4", bound: 2);
        _store.AddPending(FakeDecisions.Decision("decision-2", "Anna", IdentityDecisionKind.Pending, pending: ["anna-a", "anna-b"], observation: "obs-2",
            sources: ["m12"]), "s5", bound: 1);
        var questions = await Service(reopen: true).ListOpenAsync(Owner);

        var same = await Service(reopen: true).AnswerAsync(Same(questions.Single(q => q.SessionId == "s4"), "anna-a"), Owner);
        var other = await Service(reopen: true).AnswerAsync(Else(questions.Single(q => q.SessionId == "s5"), operation: "answer-2"), Owner);

        same.Applied.Should().Be(1); same.FactsBound.Should().Be(2); same.ClosesReopened.Should().Be(0);
        other.Applied.Should().Be(1); other.EntityId.Should().Be("obs-2");
        _store.Reviews.Select(r => (r.DecisionId, r.Action, r.CandidateEntityId, r.Actor, r.ReopenRelyingCloses)).Should().Equal(
            ("decision-1", IdentityReviewAction.Confirm, "anna-a", Owner, true),
            ("decision-2", IdentityReviewAction.Reject, "anna-a", Owner, true),
            ("decision-2", IdentityReviewAction.Reject, "anna-b", Owner, true));
        _store.Stored["decision-2"].Status.Should().Be(IdentityDecisionKind.New);
        _store.Saves.Should().BeEmpty("a pending decision is reviewed, not saved again");
    }

    [Fact]
    public async Task A_review_the_store_refuses_for_authority_is_counted_with_its_code_and_the_link_withdrawn()
    {
        Held("rec-1", "m5", "s2", ["anna-a", "anna-b"], ["f1"]);
        var question = (await Service().ListOpenAsync(Owner)).Single();
        _store.Refuse = _ => "authority_rank";

        var result = await Service().AnswerAsync(Same(question, "anna-a"), Owner);

        result.Applied.Should().Be(0);
        result.RefusedCodes.Should().Equal("authority_rank");
        _store.Withdrawn.Should().Equal(HeldRecordLink.DecisionId("rec-1"));
        _store.Notes.Should().BeEmpty();
    }

    [Fact]
    public async Task With_no_backend_support_nothing_is_listed_and_an_answer_is_refused()
    {
        _store.Supported = false;
        Held("rec-1", "m5", "s2", ["anna-a"]);

        (await Service().ListOpenAsync(Owner)).Should().BeEmpty();
        (await Service().AnswerAsync(new IdentityAnswer { QuestionId = "q", Kind = IdentityAnswerKind.SomeoneElse, Actor = Owner, OperationId = "o" }, Owner))
            .RefusedCodes.Should().Equal(IdentityQuestions.NotSupported);
        _store.HeldReads.Should().Be(0);
    }

    // ── Wiring ─────────────────────────────────────────────────────────────────

    [Fact]
    public void The_service_is_registered_only_by_AddIdentityQuestions()
    {
        static ServiceProvider Build(bool add)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddAgentMemoryCore(_ => { });
            services.Configure<IdentityResolutionOptions>(o => o.Enabled = true);
            services.AddSingleton(Substitute.For<IMemoryWriter>());
            services.AddSingleton(Substitute.For<IIdentityDecisionRepository>());
            services.AddSingleton(Substitute.For<IIdentityCandidateProvider>());
            services.AddSingleton(Substitute.For<IEntityRepository>());
            services.AddSingleton(Substitute.For<IFactRepository>());
            if (add) services.AddIdentityQuestions();
            return services.BuildServiceProvider();
        }

        using (var off = Build(add: false)) { using var scope = off.CreateScope(); scope.ServiceProvider.GetService<IIdentityQuestions>().Should().BeNull(); }
        using var on = Build(add: true);
        using var onScope = on.CreateScope();
        onScope.ServiceProvider.GetService<IIdentityQuestions>().Should().BeOfType<IdentityQuestions>();
    }

    /// <summary>A store that keeps decisions, reviews and notes as the Neo4j repository does, with nothing else.</summary>
    private sealed class FakeDecisions : IIdentityDecisionRepository
    {
        public bool Supported { get; set; } = true;
        public bool IsEnabled => true;
        public bool SupportsIdentityQuestions => Supported;
        public List<(UnresolvedMention Mention, string Session)> Held { get; } = [];
        public List<PersonNames> People { get; } = [];
        public Dictionary<string, IdentityDecision> Stored { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, (string Session, int Bound)> PendingSources { get; } = new(StringComparer.Ordinal);
        public List<IdentityDecisionWrite> Saves { get; } = [];
        public List<IdentityReviewRequest> Reviews { get; } = [];
        public List<(string Record, string Answer, string? Pick)> Notes { get; } = [];
        public List<string> Withdrawn { get; } = [];
        public Func<IdentityReviewRequest, string?>? Refuse { get; set; }
        public Func<string, Entity?> Lookup { get; set; } = _ => null;
        public int HeldReads { get; private set; }

        public static IdentityDecision Decision(string id, string name, IdentityDecisionKind status, string[]? pending = null, string? confirmed = null,
            string? observation = null, string[]? sources = null) => new()
        {
            DecisionId = id, ObservationKey = "key-" + id, Status = status, PendingEntityIds = pending ?? [], ConfirmedEntityId = confirmed,
            Policy = new EntityIdentityPolicy(),
            Observation = new Entity
            {
                EntityId = observation ?? "obs-" + id, OwnerId = Owner, Name = name, Type = "PERSON", Confidence = 1, SourceMessageIds = sources ?? [],
                CreatedAtUtc = DateTimeOffset.UnixEpoch,
            },
            Context = new() { SourceMessageIds = sources ?? [] },
            CreatedAtUtc = DateTimeOffset.UnixEpoch, UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        };

        public void AddPending(IdentityDecision decision, string session, int bound)
        {
            Stored[decision.DecisionId] = decision;
            PendingSources[decision.DecisionId] = (session, bound);
        }

        public Task<IReadOnlyList<OwnerHeldMention>> ListOwnerHeldMentionsAsync(string ownerId, int limit, CancellationToken cancellationToken = default)
        {
            HeldReads++;
            return Task.FromResult<IReadOnlyList<OwnerHeldMention>>([.. Held.Select(row => new OwnerHeldMention(row.Mention, row.Session,
                row.Mention.SaidAtUtc ?? Day, "text of " + row.Mention.SourceMessageIds[0],
                Notes.Any(note => note.Record == row.Mention.Id) ? IdentityQuestions.UserAnswerBy : null,
                Stored.GetValueOrDefault(HeldRecordLink.DecisionId(row.Mention.Id))))]);
        }

        public Task<IReadOnlyList<IdentityDecision>> ListPendingAsync(string? ownerId, int limit, string? afterDecisionId = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<IdentityDecision>>([.. Stored.Values.Where(d => d.Status == IdentityDecisionKind.Pending &&
                    (afterDecisionId is null || string.CompareOrdinal(d.DecisionId, afterDecisionId) > 0))
                .OrderBy(d => d.DecisionId, StringComparer.Ordinal).Take(limit)]);

        public Task<IReadOnlyDictionary<string, DecisionQuestionSource>> ReadDecisionQuestionSourcesAsync(IReadOnlyDictionary<string, string> sources,
            string ownerId, CancellationToken cancellationToken = default)
        {
            var found = new Dictionary<string, DecisionQuestionSource>(StringComparer.Ordinal);
            foreach (var id in sources.Keys)
                found[id] = PendingSources.TryGetValue(id, out var source)
                    ? new DecisionQuestionSource(id, source.Session, Day, source.Bound)
                    : new DecisionQuestionSource(id, "s-held", Day, 0);
            return Task.FromResult<IReadOnlyDictionary<string, DecisionQuestionSource>>(found);
        }

        public Task<IReadOnlyList<PersonNames>> ListLivePeopleAsync(string ownerId, IReadOnlyCollection<string> entityIds, IReadOnlyCollection<string> names,
            CancellationToken cancellationToken = default)
        {
            // The people stored, and each person an answer made (the observation of a decision that became its own identity).
            var everyone = People.Concat(Stored.Values.Where(d => d.Status == IdentityDecisionKind.New && d.Observation.Type == "PERSON")
                .Select(d => new PersonNames(d.Observation.EntityId, d.Observation.Name, [d.Observation.Name])));
            var forms = names.Select(n => n.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            return Task.FromResult<IReadOnlyList<PersonNames>>([.. everyone.Where(p => entityIds.Contains(p.EntityId) ||
                p.Names.Append(p.Name).Any(n => forms.Contains(n.Trim().ToLowerInvariant()))).DistinctBy(p => p.EntityId)]);
        }

        public Task<IdentityDecision> SaveAsync(IdentityDecisionWrite request, string? ownerId = null, CancellationToken cancellationToken = default)
        {
            Saves.Add(request);
            var decision = request.Decision with
            {
                Version = 1, Status = request.Decision.PendingEntityIds.Count > 0 ? IdentityDecisionKind.Pending : IdentityDecisionKind.New,
            };
            Stored[decision.DecisionId] = decision;
            return Task.FromResult(decision);
        }

        public Task<IdentityReviewResult> ReviewAsync(IdentityReviewRequest request, string? ownerId = null, bool includeShared = false,
            CancellationToken cancellationToken = default)
        {
            Reviews.Add(request);
            var current = Stored[request.DecisionId];
            if (Refuse?.Invoke(request) is { } code)
                return Task.FromResult(new IdentityReviewResult { CurrentDecision = current, AppliedRevision = current, AlreadyApplied = false, RefusedCode = code });
            if (current.Version != request.ExpectedVersion) throw new InvalidOperationException("stale");
            IdentityDecision next;
            if (request.Action == IdentityReviewAction.Confirm)
                next = current with { Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = request.CandidateEntityId, PendingEntityIds = [] };
            else
            {
                if (current.Status != IdentityDecisionKind.Pending || !current.PendingEntityIds.Contains(request.CandidateEntityId!))
                    throw new InvalidOperationException("Only a currently pending candidate can be rejected.");
                var remaining = current.PendingEntityIds.Where(id => id != request.CandidateEntityId).ToArray();
                next = current with { Status = remaining.Length > 0 ? IdentityDecisionKind.Pending : IdentityDecisionKind.New, PendingEntityIds = remaining };
            }
            next = next with
            {
                Version = current.Version + 1,
                LatestReview = new IdentityReviewEntry
                {
                    OperationId = request.OperationId, RequestHash = "hash", Action = request.Action, CandidateEntityId = request.CandidateEntityId,
                    Actor = request.Actor, Reason = request.Reason, PreviousVersion = current.Version, Version = current.Version + 1, PerformedAtUtc = Day,
                },
            };
            Stored[next.DecisionId] = next;
            return Task.FromResult(new IdentityReviewResult { CurrentDecision = next, AppliedRevision = next, AlreadyApplied = false });
        }

        public Task<IdentityDecision?> GetAsync(string decisionId, string? ownerId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Stored.GetValueOrDefault(decisionId));

        public Task<bool> WithdrawPendingDecisionAsync(string decisionId, string observationEntityId, string ownerId, CancellationToken cancellationToken = default)
        {
            Withdrawn.Add(decisionId);
            var removed = Stored.TryGetValue(decisionId, out var decision) && decision.Version == 1 && Stored.Remove(decisionId);
            return Task.FromResult(removed);
        }

        public Task RecordUserAnswerAsync(string ownerId, string recordId, string answer, string? pickEntityId, CancellationToken cancellationToken = default)
        {
            Notes.Add((recordId, answer, pickEntityId));
            return Task.CompletedTask;
        }
    }
}
