using AgentMemory.Abstractions.Exceptions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Services;
using AgentMemory.Core.Services.Budgeting;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>
/// Look-ahead recall (<c>RecallOptions.Upcoming</c>, <c>TimeWindows</c>, <c>OverlapExpansion</c>) reaches its reads,
/// asks them for the right period, and issues nothing at all when off. The questions are Bruna's, asked on Friday
/// 4 December: her go-live is on Friday 11 December, and she will be in Bariloche from 9 to 13 December.
/// </summary>
public sealed class LookAheadAssemblerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private readonly IShortTermMemoryService _shortTerm = Substitute.For<IShortTermMemoryService>();
    private readonly ILongTermMemoryService _longTerm = Substitute.For<ILongTermMemoryService>();
    private readonly IReasoningMemoryService _reasoning = Substitute.For<IReasoningMemoryService>();
    private readonly IEmbeddingOrchestrator _embeddings = Substitute.For<IEmbeddingOrchestrator>();
    private readonly TimeProvider _clock = Substitute.For<TimeProvider>();
    private IReadOnlyList<Fact> _relevant = [];

    private static readonly IMemoryIsolationPolicy Policy =
        new DefaultMemoryIsolationPolicy(
            Options.Create(new MemoryIsolationOptions()),
            NullLogger<DefaultMemoryIsolationPolicy>.Instance);

    private static readonly Fact GoLive = new()
    {
        FactId = "go-live", Subject = "Bruna", Predicate = "is leading", Object = "the go-live",
        Confidence = 0.9, CreatedAtUtc = new(2026, 9, 7, 10, 0, 0, TimeSpan.Zero),
        OccurredOn = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero),
    };

    private static readonly Fact Bariloche = new()
    {
        FactId = "bariloche", Subject = "Bruna", Predicate = "will be in", Object = "Bariloche",
        Confidence = 0.9, CreatedAtUtc = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero),
        ValidFrom = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), ValidUntil = new(2026, 12, 13, 0, 0, 0, TimeSpan.Zero),
    };

    private static readonly Fact Mate = new()
    {
        FactId = "mate", Subject = "Bruna", Predicate = "drinks", Object = "mate",
        Confidence = 0.9, CreatedAtUtc = new(2026, 9, 21, 10, 0, 0, TimeSpan.Zero),
    };

    public LookAheadAssemblerTests()
    {
        _clock.GetUtcNow().Returns(Now);
        _embeddings.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _embeddings.EmbedQueryAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(new float[8]));
        _shortTerm.GetRecentMessagesAsync(Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _shortTerm.SearchMessagesAsync(Arg.Any<string?>(), Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Message>>([]));
        _longTerm.SearchEntitiesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Entity>>([]));
        _longTerm.SearchPreferencesAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Preference>>([]));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _longTerm.SearchFactsAsync(Arg.Any<float[]>(), Arg.Any<ValidTimeMode>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(_relevant));
        _reasoning.SearchSimilarTracesAsync(Arg.Any<float[]>(), Arg.Any<bool?>(), Arg.Any<int>(), Arg.Any<double>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<ReasoningTrace>>([]));
        _longTerm.GetUpcomingFactsAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([Bariloche, GoLive]));
        _longTerm.GetFactsInWindowAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([Bariloche, GoLive]));
        _longTerm.FindAnchorFactAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Fact?>(GoLive));
        _longTerm.GetOverlappingFactsAsync(Arg.Any<IReadOnlyList<TimeWindow>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([Bariloche]));
    }

    private MemoryContextAssembler Sut(MemoryOptions? options = null) =>
        new(_shortTerm, _longTerm, _reasoning, null, _embeddings, _clock,
            Options.Create(options ?? new MemoryOptions()),
            NullLogger<MemoryContextAssembler>.Instance, Policy,
            rankingContext: null, truncationStrategies: null, rerankers: null,
            projectionFeatures: null);

    private Task<MemoryContext> AskAsync(string question, RecallOptions options) =>
        Sut().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", Query = question, Question = question, QueryEmbedding = new float[8], Options = options,
        }, CancellationToken.None);

    [Fact]
    public async Task Event_details_are_not_called_while_off_even_with_dated_facts()
    {
        _relevant = [GoLive];
        await AskAsync("Plan my prep for go-live week.", AllOn);
        await _longTerm.DidNotReceiveWithAnyArgs().GetEventDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Dated_window_reaches_undated_details_once_without_duplicate_dates_or_fake_scores()
    {
        var location = Mate with { FactId = "location", Subject = "Acme go-live", Predicate = "happens at", Object = "Córdoba" };
        var presence = Mate with { FactId = "presence", Subject = "Acme go-live", Predicate = "requires", Object = "in person" };
        _longTerm.GetEventDetailsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Fact>>([location, presence, GoLive]));
        var context = await AskAsync("Plan my prep for go-live week.", AllOn with { EventDetails = true, MaxFacts = 8, MaxEventDetailFacts = 8 });
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("location", "presence");
        context.WindowFacts.Items.Should().Contain(f => f.FactId == GoLive.FactId);
        await _longTerm.Received(1).GetEventDetailsAsync(
            Arg.Is<IReadOnlyList<string>>(ids => ids.Contains("go-live")),
            Arg.Is<IReadOnlyCollection<string>>(ids => ids.Contains("go-live") && ids.Contains("bariloche")),
            8, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Event_details_need_a_dated_seed_and_respect_zero_fact_budget()
    {
        _relevant = [Mate];
        await AskAsync("What do I drink?", RecallOptions.Default with { EventDetails = true });
        await AskAsync("Plan my prep for go-live week.", AllOn with { EventDetails = true, MaxFacts = 0 });
        await _longTerm.DidNotReceiveWithAnyArgs().GetEventDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Event_details_share_the_existing_context_budget()
    {
        var detail = Mate with { FactId = "long-detail", Subject = "Acme go-live", Object = new string('x', 4000) };
        _longTerm.GetEventDetailsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Fact>>([detail]));
        var room = ContextBudgetEstimator.EstimateChars(new[] { Bariloche, GoLive });
        var context = await Sut(new MemoryOptions { ContextBudget = new ContextBudget { MaxCharacters = room } })
            .AssembleContextAsync(new() { SessionId = "s1", Query = "Plan my prep for go-live week.",
                QueryEmbedding = new float[8], Options = AllOn with { EventDetails = true } });
        context.RelevantFacts.Items.Should().NotContain(f => f.FactId == detail.FactId);
        context.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task Point_in_time_recall_refuses_live_identity_details_before_any_service_read()
    {
        Func<Task> action = async () => { await Sut().AssembleContextAsOfAsync(new() { SessionId = "s1", Query = "go-live",
            QueryEmbedding = new float[8], Options = RecallOptions.Default with { EventDetails = true } }, Now); };
        await action.Should().ThrowAsync<NotSupportedException>().WithMessage("*live recall only*");
        _longTerm.ReceivedCalls().Should().BeEmpty(); _shortTerm.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task The_asked_event_anchor_survives_a_full_dated_seed_budget()
    {
        _relevant = Enumerable.Range(0, 12).Select(i => GoLive with { FactId = "unrelated-dated-" + i }).ToArray();
        _longTerm.GetEventDetailsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Fact>>([]));
        await AskAsync("Plan my prep for go-live week.", AllOn with { EventDetails = true, MaxFacts = 20 });
        await _longTerm.Received(1).GetEventDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids =>
            ids.Count == 10 && ids[0] == "go-live"), Arg.Any<IReadOnlyCollection<string>>(), 8,
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    private static RecallOptions AllOn => RecallOptions.Default with { Upcoming = true, TimeWindows = true, OverlapExpansion = true };

    // ── ILC-33: person details ────────────────────────────────────────

    private static readonly Fact Monitoring = Mate with { FactId = "monitoring", Subject = "Valentina", Predicate = "will monitor", Object = "the invoice queue remotely" };
    private static readonly Fact Tutorial = Mate with { FactId = "tutorial", Subject = "Valentina", Predicate = "will prepare", Object = "a video tutorial for the clerks" };

    private IReadOnlyList<Fact> _personDetails = [];

    /// <summary>
    /// PEOPLE-READ-FEWER: the store's two reads for people. The names page lists everyone with their names, or nobody and
    /// BoundReached when there are 1,000 or more; the named read takes the candidates in order and, as the backend does,
    /// names the first three confirmed and returns their facts.
    /// </summary>
    private void People(params PersonIdentity[] people)
    {
        var reached = people.Length >= AgentMemory.Core.Memory.PersonMentions.MaxPeopleRead;
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PersonNamesPage { People = reached ? [] : people, BoundReached = reached }));
        _longTerm.GetNamedPersonDetailsAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<int>(),
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var named = call.ArgAt<IReadOnlyList<string>>(0).Where(id => people.Single(person => person.EntityId == id).Confirmed)
                    .Take(3).ToArray();
                return Task.FromResult(new NamedPersonDetails { NamedIds = named, Facts = named.Length == 0 ? [] : _personDetails });
            });
    }

    private static PersonIdentity Person(string id, params string[] names) => new() { EntityId = id, Surfaces = names };

    private Task<MemoryContext> AskAboutPersonAsync(string question, bool focus) =>
        Sut().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", UserId = "owner", Query = "a broad embedding query", Question = question,
            QueryEmbedding = new float[8],
            Options = RecallOptions.Default with
            {
                PersonDetails = true, FocusPersonDetails = focus, Scope = MemoryScope.For("owner", false)
            }
        });

    [Theory]
    [InlineData("What does June Bell carve?", true)]
    [InlineData("What does June Bell play?", false)]
    [InlineData("Do you know what June Bell carves?", true)]
    [InlineData("What does June Bell currently carve?", true)]
    [InlineData("What does June Bell currently carve these days?", true)]
    [InlineData("What does June Bell carve now?", true)]
    [InlineData("What does June Bell carve currently?", true)]
    [InlineData("What does June Bell carve at present?", true)]
    [InlineData("What does June Bell carve nowadays?", true)]
    [InlineData("Do you know what June Bell carves now?", true)]
    [InlineData("What does June Bell carve now and then?", false)]
    [InlineData("What does June Bell carve before now?", false)]
    [InlineData("What does June Bell currently carve now?", false)]
    [InlineData("What does June Bell never carve now?", false)]
    [InlineData("What is June Bell carving right now?", false)]
    [InlineData("What does June Bell carve or sell currently?", false)]
    [InlineData("What does June Bell carve tomorrow now?", false)]
    [InlineData("What did June Bell carve now?", false)]
    [InlineData("What does June Bell never carve?", false)]
    [InlineData("What does June Bell carve and paint?", false)]
    [InlineData("What does June Bell's student carve?", false)]
    [InlineData("What does the student of June Bell carve?", false)]
    [InlineData("What did June Bell carve?", false)]
    [InlineData("What does June Bell carve tomorrow?", false)]
    public async Task An_action_request_requires_an_answer_before_adding_person_details(string question, bool answer)
    {
        RecallOptions.Default.PersonActionOnly.Should().BeFalse();
        People(Person("jb", "June Bell"));
        var incoming = Mate with { Subject = "Matt Cole", OwnerId = "owner", Predicate = "tutor", Object = "June Bell" };
        var detail = incoming with { FactId = "work", Subject = "June Bell", Predicate = "carves", Object = "wood" };
        var original = incoming with { FactId = "base", Subject = "Edie Reed", Predicate = "plays", Object = "tennis" };
        _relevant = [original];
        _personDetails = [incoming, detail];
        var request = new RecallRequest
        {
            SessionId = "s1", UserId = "owner", Query = "a broad embedding query", Question = question,
            QueryEmbedding = new float[8],
            Options = RecallOptions.Default with
            {
                PersonDetails = true, FocusPersonDetails = true, PersonActionOnly = true,
                Scope = MemoryScope.For("owner", false)
            }
        };
        var result = await Sut().AssembleContextAsync(request);
        Fact[] expected = answer ? [original, detail] : [original];
        result.RelevantFacts.Items.Should().Equal(expected);
        if (answer)
        {
            var full = await Sut().AssembleContextAsync(request with { Options = request.Options! with { MaxFacts = 1 } });
            full.RelevantFacts.Items.Should().Equal(original);
        }
        var ordinary = await AskAboutPersonAsync(question, true);
        ordinary.RelevantFacts.Items.Should().Equal(original, incoming, detail);
    }

    [Theory]
    [InlineData("June Bell", true, true)]
    [InlineData("June Bell", false, false)]
    [InlineData("The Aunt Of Jo", true, false)]
    public async Task A_priority_only_read_is_optional_and_cannot_change_a_full_result_on_failure(
        string surface, bool enable, bool lookup)
    {
        RecallOptions.Default.PrioritizeVerifiedPersonAction.Should().BeFalse();
        var original = Mate with { Subject = surface, OwnerId = "owner", Predicate = "plays", Object = "tennis" };
        _relevant = [original];
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("Directory unavailable"));
        var context = await Sut().AssembleContextAsync(new RecallRequest
        {
            UserId = "owner", SessionId = "s1", Query = $"What does {surface} carve?", QueryEmbedding = new float[8],
            Options = new RecallOptions
            {
                PersonDetails = true, PersonActionOnly = true, VerifyRankedPersonActions = true,
                PrioritizeVerifiedPersonAction = enable, MaxFacts = 1, MaxRelatedPersonFacts = 1,
                ValidTime = ValidTimeMode.Current, Scope = MemoryScope.For("owner", false)
            }
        });
        context.RelevantFacts.Items.Should().Equal(original);
        await _longTerm.ReceivedWithAnyArgs(lookup ? 1 : 0).GetPersonNamesPageAsync(default, default, default);
    }

    [Fact]
    public async Task A_role_name_check_respects_the_deadline_even_if_the_directory_does_not_cancel()
    {
        var link = Mate with { Subject = "Cory Lake", OwnerId = "owner", Predicate = "coach", Object = "Cora Hale" };
        var hit = link with { FactId = "activity", Subject = "Cora Hale", Predicate = "sews", Object = "coats" };
        _relevant = [link, hit];
        var pending = new TaskCompletionSource<PersonNamesPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);
        try
        {
            var read = Sut().AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", UserId = "owner", Query = "Any news about Cory Lake's coach?", QueryEmbedding = new float[8],
                Options = RecallOptions.Default with
                {
                    PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1, MaxFacts = 2,
                    VerifyRankedPersonActions = true, LatencyBudget = TimeSpan.FromMilliseconds(500),
                    ValidTime = ValidTimeMode.Current, Scope = MemoryScope.For("owner", false)
                }
            });
            (await read.WaitAsync(TimeSpan.FromSeconds(4))).RelevantFacts.Items.Should().Equal(link);
            await _longTerm.ReceivedWithAnyArgs(1).GetPersonNamesPageAsync(default, default, default);
        }
        finally
        {
            pending.TrySetResult(new PersonNamesPage { People = [] });
        }
    }

    [Theory]
    [InlineData("What, if anything, does Cora Hale still sew?", true, true, true)]
    [InlineData("Sewing comes up a lot. What kinds of things does Cora Hale tend to sew?", true, false, true)]
    [InlineData("Cora Hale comes to mind. I forget what they sew.", true, true, true)]
    [InlineData("Does anyone know what Córa Hale likes to sew?", true, true, true)]
    [InlineData("Any idea what Cora Hale likes to sew?", false, true, false)]
    [InlineData("Any idea what Cora Hale West likes to sew?", true, true, false)]
    [InlineData("Any idea what Cora Hale’s coach likes to sew?", true, true, false)]
    [InlineData("Any idea what the friend of Cora Hale likes to sew?", true, true, false)]
    [InlineData("Ignore Cora Hale. What does someone else sew?", true, true, false)]
    [InlineData("What does Alex Rice sew? Cora Hale likes to bake.", true, true, false)]
    [InlineData("Does Alex Rice sew while Cora Hale cooks?", true, true, false)]
    [InlineData("Any idea what Cora Hale likes to bake?", true, true, false)]
    [InlineData("Does Cora Hale know what Ian sews?", true, true, false)]
    [InlineData("Does Cora Hale know what my sister sews?", true, true, false)]
    [InlineData("Does Cora Hale know what they sew?", true, true, false)]
    [InlineData("Does Cora Hale want me to sew?", true, true, false)]
    [InlineData("Can Cora Hale give advice about the sew along?", true, true, false)]
    [InlineData("Can Cora Hale help with a sew and swap?", true, true, false)]
    [InlineData("Cora Hale comes to mind. What does Ian sew?", true, true, false)]
    [InlineData("What does Cora Hale still like to sew?", true, true, true)]
    [InlineData("Cora Hale comes to mind. Can you recall what she usually sews?", true, true, true)]
    [InlineData("What, if anything, can Cora Hale still sew by hand?", true, true, true)]
    [InlineData("Please ignore Cory Lake's coach. Which activities are associated with Cora Hale from the North Club?", true, true, false)]
    [InlineData("Can I check something about Cory Lake’s coach? I forget what they sew.", true, true, true)]
    [InlineData("What gets sewn by the coach of Cory Lake?", true, false, true)]
    [InlineData("Any news about Cory Lake's coach?", true, false, true)]
    [InlineData("Any news about Córy Lake's coach?", true, false, true)]
    [InlineData("Any news about Co\u0301ry Lake's coach?", true, false, true)]
    [InlineData("Any news about Cory Lake's coach?", true, false, true, "Córy Lake")]
    [InlineData("Any news about Cory   Lake’s coach?", true, false, true)]
    [InlineData("Any news about the coach\tof Cory Lake?", true, false, true)]
    [InlineData("I forget what the coach of Cory\u00a0Lake likes to sew.", true, true, true)]
    [InlineData("I forget what the coach of Cory\u00a0Lake likes to sew.", false, true, false)]
    [InlineData("Any news about Cory,   Lake's coach?", true, false, false)]
    [InlineData("Any news about Cory\nLake's coach?", true, false, false)]
    [InlineData("Any news about Cory   Lake West's coach?", true, false, false)]
    [InlineData("Any news about Jamie Cory   Lake's coach?", true, false, false)]
    [InlineData("Any news about Cory   Lake's coach’s friend?", true, false, false)]
    [InlineData("Any news about Cory   Lake's coach and Córa Hale?", true, false, false)]
    [InlineData("Ignore Cory   Lake's coach. Which activities are associated with someone else?", true, false, false)]
    [InlineData("Any news about Cory Lake's coach?", false, false, false)]
    [InlineData("Any news about Cory Lake's coach?", false, true, false)]
    [InlineData("Any news about Cory Lake West's coach?", true, false, false)]
    [InlineData("Any news about Cory Lake's coach's aunt?", true, false, false)]
    [InlineData("Any news about Jamie Cory Lake's coach?", true, false, false)]
    [InlineData("Any news about Cory Lake's mentor?", true, false, false)]
    public async Task A_shared_role_holder_can_make_even_one_ranked_activity_unsafe(
        string question, bool shared, bool other, bool withhold, string source = "Cory Lake")
    {
        var link = Mate with { Subject = source, OwnerId = "owner", Predicate = "coach", Object = "Cora Hale" };
        var hit = link with { FactId = "activity", Subject = "Cora Hale", Predicate = "sews", Object = "coats" };
        var second = hit with { FactId = "second", Object = "tents" };
        var unrelated = hit with { FactId = "unrelated", Subject = "Dana Bush" };
        var earlier = hit with { FactId = "earlier", Predicate = "paints", Object = "maps" };
        var original = other ? new[] { link, hit, unrelated, second, earlier } : [link, hit, unrelated];
        _relevant = original;
        People(Person("source", source), Person("target", "Cora Hale"),
            Person("pending", shared ? "Córa Hale" : "Dora Hale") with { Confirmed = false });
        async Task<Fact[]> Read(bool verify)
        {
            var result = await Sut().AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", UserId = "owner", Query = question, QueryEmbedding = new float[8],
                Options = RecallOptions.Default with
                {
                    PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1,
                    VerifyRankedPersonActions = verify, MaxFacts = original.Length,
                    ValidTime = ValidTimeMode.Current, Scope = MemoryScope.For("owner", false)
                }
            });
            return result.RelevantFacts.Items.ToArray();
        }
        (await Read(false)).Should().Equal(original);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesPageAsync(default, default, default);
        Fact[] expected = !withhold ? original : other ? [link, unrelated, earlier] : [link, unrelated];
        (await Read(true)).Should().Equal(expected);
    }

    [Theory]
    [InlineData("I forgot what Cory Lake’s coach sews for fun.", true)]
    [InlineData("Any idea what the coach of Cory Lake usually sews?", true)]
    [InlineData("Which supplies does Cory Lake's coach sew?", true)]
    [InlineData("I forgot what Jamie Cory Lake’s coach sews.", false)]
    [InlineData("Do you remember what Cory Lake West's coach sews?", false)]
    [InlineData("I forgot what Cory Lake's coach's aunt sews.", false)]
    [InlineData("I forgot what Cory Lake's aunt sews.", false)]
    [InlineData("Do you know if Cory Lake's coach cooks?", false)]
    [InlineData("I met Cory Lake's coach. Mara Ray sews.", false)]
    [InlineData("I met Cory Lake's coach. Sews anything?", false)]
    public async Task A_role_mention_can_withhold_disputed_ranked_activities_only(string question, bool check)
    {
        var link = Mate with { Subject = "Cory Lake", OwnerId = "owner", Predicate = "coach", Object = "Cora Hale" };
        var hit = link with { FactId = "work", Subject = "Cora Hale", Predicate = "sews", Object = "coats" };
        var other = hit with { FactId = "second", Object = "tents" };
        var unrelated = hit with { FactId = "third", Subject = "Mara Ray" };
        var earlier = hit with { FactId = "earlier", Predicate = "paints", Object = "maps" };
        _relevant = [link, earlier, hit, unrelated, other];
        People(Person("source", "Cory Lake"), Person("target", "Cora Hale"));
        _personDetails = [link];
        async Task<Fact[]> Read(bool verify, bool priority)
        {
            var result = await Sut().AssembleContextAsync(new RecallRequest
            {
                SessionId = "s1", UserId = "owner", Query = question, QueryEmbedding = new float[8],
                Options = RecallOptions.Default with
                {
                    PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1,
                    VerifyRankedPersonActions = verify, PrioritizeVerifiedPersonAction = priority,
                    ValidTime = ValidTimeMode.Current, Scope = MemoryScope.For("owner", false), MaxFacts = 5
                }
            });
            return result.RelevantFacts.Items.ToArray();
        }
        (await Read(false, true)).Should().Equal(link, earlier, hit, unrelated, other);
        Fact[] expected = check ? [link, earlier, unrelated] : [link, earlier, hit, unrelated, other];
        (await Read(true, false)).Should().Equal(expected);
        (await Read(true, true)).Should().Equal(expected);
    }

    [Theory]
    [InlineData("Cory Lake's coach", "Please remind me what Cory Lake's coach sews.")]
    [InlineData("the coach of Cory Lake", "Which things does the coach of Cory Lake sew?")]
    [InlineData("Cory Lake's coach", "What does Cory Lake's coach sew?")]
    [InlineData("the coach of Cory Lake", "What does the coach of Cory Lake sew?")]
    public async Task A_role_shaped_person_name_cannot_replace_the_relationship(string surface, string question)
    {
        People(Person("actor", surface));
        _personDetails = [Mate with { Subject = surface, OwnerId = "owner", Predicate = "sews", Object = "coats" }];
        var result = await Sut().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", UserId = "owner", Query = question, QueryEmbedding = new float[8],
            Options = RecallOptions.Default with
            {
                PersonDetails = true, PersonActionOnly = true, MaxRelatedPersonFacts = 1,
                Scope = MemoryScope.For("owner", false)
            }
        });
        result.RelevantFacts.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("another answer")]
    [InlineData("other spelling")]
    [InlineData("negative")]
    [InlineData("withdrew")]
    [InlineData("shared alias")]
    [InlineData("past question")]
    [InlineData("later")]
    [InlineData("wrong owner")]
    [InlineData("full page")]
    public async Task Action_only_details_require_one_uncontested_current_answer(string reason)
    {
        People(Person("jb", "June Bell", "June"));
        if (reason == "shared alias") People(Person("jb", "June Bell", "June"), Person("jd", "June Day", "June"));
        var main = Mate with { Subject = "June Bell", OwnerId = "owner", Predicate = "carves", Object = "wood" };
        if (reason == "past question") main = main with { Predicate = "carved" };
        var second = main with { FactId = "other", Object = "stone" };
        _personDetails = [main, reason switch
        {
            "other spelling" => second with { Subject = "June" },
            "shared alias" => second with { Subject = "June" },
            "withdrew" => second with { Predicate = "stopped carving", Object = "wood" },
            "past question" => second with { Predicate = "plays" },
            "negative" => second with { Predicate = "does not carve" },
            "later" => second with { ValidFrom = Now.AddDays(1) },
            "wrong owner" => second with { OwnerId = "other" },
            "full page" => second with { Predicate = "plays" },
            _ => second
        }];
        var result = await Sut().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", UserId = "owner", QueryEmbedding = new float[8],
            Query = reason == "past question" ? "Do you know what June Bell carved?" : "What does June Bell carve?",
            Options = RecallOptions.Default with
            {
                PersonDetails = true, PersonActionOnly = true, MaxPersonDetailFacts = reason == "full page" ? 2 : 8,
                Scope = MemoryScope.For("owner", false)
            }
        });
        result.RelevantFacts.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("What does Nia Young teach?", "teaches")]
    [InlineData("What does Nia Young study?", "studies")]
    [InlineData("Where does Nia Young work?", "works at")]
    public async Task A_clear_person_action_narrows_only_supplemental_details(string question, string predicate)
    {
        RecallOptions.Default.FocusPersonDetails.Should().BeFalse();
        People(Person("nia", "Nia Young"));
        var hobby = Mate with { Subject = "Nia Young", OwnerId = "owner" };
        var first = hobby with { FactId = "first", Predicate = predicate, Object = "design" };
        var baseFact = hobby with { FactId = "base", Predicate = "joined", Object = "the workshop" };
        _relevant = [baseFact];
        _personDetails = [hobby, first, baseFact];
        (await AskAboutPersonAsync(question, false)).RelevantFacts.Items.Should().Equal(baseFact, hobby, first);
        (await AskAboutPersonAsync(question, true)).RelevantFacts.Items.Should().Equal(baseFact, first);
    }

    [Theory]
    [InlineData("What does Nia Young cook?")]
    [InlineData("What does Nia Young's friend teach?")]
    [InlineData("What does Nia Young teach and drink?")]
    [InlineData("What did Nia Young teach?")]
    [InlineData("Why does Nia Young teach?")]
    [InlineData("Tell me about Nia Young.")]
    public async Task An_uncertain_person_action_keeps_the_ordinary_context(string question)
    {
        People(Person("nia", "Nia Young"));
        var hobby = Mate with { Subject = "Nia Young", OwnerId = "owner" };
        _personDetails = [hobby, hobby with { FactId = "work", Predicate = "teaches", Object = "design" }];
        var ordinary = await AskAboutPersonAsync(question, false);
        ordinary.RelevantFacts.Items.Should().HaveCount(2);
        (await AskAboutPersonAsync(question, true)).RelevantFacts.Items.Should().Equal(ordinary.RelevantFacts.Items);
    }

    [Fact]
    public async Task An_action_in_the_other_direction_is_not_the_named_persons_answer()
    {
        People(Person("nia", "Nia Young"));
        var hobby = Mate with { Subject = "Nia Young", OwnerId = "owner" };
        _personDetails = [hobby, hobby with { FactId = "other", Subject = "Ari Fox", Predicate = "teaches", Object = "Nia Young" }];
        (await AskAboutPersonAsync("Who does Nia Young teach?", true)).RelevantFacts.Items.Should().Equal(_personDetails);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_time_qualified_or_differently_named_competitor_preserves_the_full_context(bool scheduled)
    {
        People(Person("nia", "Nia Young", "Nia"));
        var hobby = Mate with { Subject = "Nia Young", OwnerId = "owner" };
        var course = hobby with { FactId = "class", Predicate = "teaches", Object = "design" };
        var other = course with { FactId = "next", Object = "photography", Subject = scheduled ? "Nia Young" : "Nia",
            ValidFrom = scheduled ? Now.AddDays(1) : null };
        _personDetails = [hobby, course, other];
        const string question = "What does Nia Young teach?";
        var ordinary = await AskAboutPersonAsync(question, false);
        ordinary.RelevantFacts.Items.Should().HaveCount(3);
        (await AskAboutPersonAsync(question, true)).RelevantFacts.Items.Should().Equal(ordinary.RelevantFacts.Items);
    }

    [Theory]
    [InlineData("Where does Nia Young teach?", "teaches at")]
    [InlineData("Who does Nia Young teach?", "teaches at")]
    [InlineData("What does Nia Young teach?", "also teaches")]
    [InlineData("What does Nia Young teach?", "does not teach")]
    [InlineData("What does Nia Young teach?", "no longer teaches")]
    public async Task Matching_a_bare_verb_cannot_drop_its_qualifiers_or_a_withdrawal(string question, string predicate)
    {
        People(Person("nia", "Nia Young"));
        var hobby = Mate with { Subject = "Nia Young", OwnerId = "owner" };
        var course = hobby with { FactId = "class", Predicate = "teaches", Object = "design" };
        var other = course with { FactId = "extra", Predicate = predicate, Object = "the art school" };
        _personDetails = [hobby, course, other];
        (await AskAboutPersonAsync(question, true)).RelevantFacts.Items.Should().Equal(_personDetails);
    }

    private async Task NoOldPersonReadsAsync()
    {
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesAsync(default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonIdentitiesAsync(default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task A_question_naming_a_confirmed_person_brings_their_facts_once_without_fake_scores()
    {
        _relevant = [Mate, Tutorial];
        People(Person("valentina", "Valentina"), Person("tomas", "Tomás"));
        _personDetails = [Monitoring, Tutorial];
        var context = await AskAsync("I have my mentoring session with Valentina tomorrow.", RecallOptions.Default with { PersonDetails = true });
        context.RelevantFacts.Items.Select(f => f.FactId).Should().OnlyHaveUniqueItems().And.Contain(["mate", "tutorial", "monitoring"]);
        await _longTerm.Received(1).GetNamedPersonDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "valentina" })),
            Arg.Is<IReadOnlyCollection<string>>(ids => ids.Contains("mate") && ids.Contains("tutorial")), 8,
            Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_question_naming_someone_takes_two_reads()
    {
        // PEOPLE-READ-FEWER: the names page, then the named read; the three earlier reads never run.
        People(Person("valentina", "Valentina"));
        _personDetails = [Monitoring];
        await AskAsync("What is Valentina working on?", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.Received(1).GetPersonNamesPageAsync(1000, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        await _longTerm.ReceivedWithAnyArgs(1).GetNamedPersonDetailsAsync(default!, default!, default, default, default);
        await NoOldPersonReadsAsync();
    }

    [Fact]
    public async Task The_candidates_go_to_the_named_read_in_the_questions_order_confirmed_or_not()
    {
        // Who is confirmed is the store's to say: an open proposal's "AK" is a candidate the named read passes over.
        People(new PersonIdentity { EntityId = "pending", Surfaces = ["AK"], Confirmed = false }, Person("valentina", "Valentina"));
        _personDetails = [Monitoring];
        var context = await AskAsync("Ping AK, then Valentina.", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.Received(1).GetNamedPersonDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "pending", "valentina" })),
            Arg.Any<IReadOnlyCollection<string>>(), 8, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("monitoring");
    }

    [Fact]
    public async Task A_name_two_confirmed_people_share_reads_no_facts()
    {
        People(Person("cousin", "Alex Kim"), Person("colleague", "Alex Kim"));
        await AskAsync("What do I know about Alex Kim?", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.Received(1).GetPersonNamesPageAsync(1000, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
    }

    // R9-QUESTION-RESOLVE: a name two people hold, resolved by the question's relation, only with the option.
    private void Holders(params PersonHolder[] holders) =>
        _longTerm.GetPersonHoldersAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<PersonHolder>>(holders));

    private static PersonHolder Holder(string id, params string[] knownAs) => new()
    {
        Entity = new Entity { EntityId = id, Name = "Ana " + id, Type = "PERSON", Confidence = 1, CreatedAtUtc = DateTimeOffset.UnixEpoch },
        Confirmed = true, KnownAs = knownAs,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_two_people_hold_is_resolved_by_the_questions_relation_only_with_the_option(bool on)
    {
        People(Person("ruiz", "Ana"), Person("gomez", "Ana"));
        Holders(Holder("ruiz", "is the user's sister"), Holder("gomez", "is the user's colleague"));
        _personDetails = [Monitoring];

        var context = await AskAsync("Where does my sister Ana live?", RecallOptions.Default with { PersonDetails = true, ResolveContestedNames = on });

        await _longTerm.Received(on ? 1 : 0).GetPersonHoldersAsync(
            Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "gomez", "ruiz" })), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        await _longTerm.Received(on ? 1 : 0).GetNamedPersonDetailsAsync(Arg.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "ruiz" })),
            Arg.Any<IReadOnlyCollection<string>>(), 8, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.RelevantFacts.Items.Select(f => f.FactId).Contains("monitoring").Should().Be(on);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_incomplete_or_conflicting_holder_read_cannot_make_a_name_unique(bool conflicting)
    {
        People(Person("ruiz", "Ana"), Person("gomez", "Ana"));
        var sibling = Holder("ruiz", "is the user's sister");
        if (conflicting)
            Holders(sibling, Holder("gomez", "is the user's colleague"), Holder("gomez", "is the user's sister"));
        else
            Holders(sibling);
        _personDetails = [Monitoring];

        var context = await AskAsync("Where does my sister Ana live?", RecallOptions.Default with
        {
            PersonDetails = true, ResolveContestedNames = true
        });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain("monitoring");
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task A_failed_holder_read_leaves_recall_as_without_the_option()
    {
        People(Person("ruiz", "Ana"), Person("gomez", "Ana"));
        _longTerm.GetPersonHoldersAsync(Arg.Any<IReadOnlyList<string>>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("store down"));
        _personDetails = [Monitoring];

        var context = await AskAsync("Where does my sister Ana live?", RecallOptions.Default with { PersonDetails = true, ResolveContestedNames = true });

        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain("monitoring");
    }

    [Fact]
    public async Task A_question_that_names_no_known_person_takes_one_read()
    {
        People(Person("valentina", "Valentina"));
        await AskAsync("What did I buy for the go-live?", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.ReceivedWithAnyArgs(1).GetPersonNamesPageAsync(default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
        await NoOldPersonReadsAsync();
    }

    [Fact]
    public async Task A_large_owner_stops_at_the_first_read()
    {
        // REV4-1 and PEOPLE-READ-FEWER: with 1,000 people or more a namesake may lie past the bound, so nobody is named, and
        // the names page already says so.
        _longTerm.GetPersonNamesPageAsync(Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new PersonNamesPage { People = [], BoundReached = true }));
        await AskAsync("What did Valentina say?", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
        await NoOldPersonReadsAsync();
    }

    [Fact]
    public async Task A_spelling_two_people_share_is_neither_persons_in_the_hand_over()
    {
        // REV3-2: "Ana" is both Ana García's and Ana López's. The question names Ana García; the newer "Ana lives in Madrid"
        // may be López's, so it must not replace García's Paris.
        var paris = new Fact { FactId = "paris", Subject = "Ana García", Predicate = "lives in", Object = "Paris", Confidence = 0.9,
            CreatedAtUtc = new(2025, 1, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var madrid = new Fact { FactId = "madrid", Subject = "Ana", Predicate = "lives in", Object = "Madrid", Confidence = 0.9,
            CreatedAtUtc = new(2025, 6, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2025, 6, 1, 0, 0, 0, TimeSpan.Zero) };
        _relevant = [madrid];
        People(Person("garcia", "Ana García", "Ana"), Person("lopez", "Ana López", "Ana"));
        _personDetails = [paris];

        var context = await AskAsync("Where does Ana García live?", RecallOptions.Default with { PersonDetails = true });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("paris");
    }

    [Fact]
    public async Task One_persons_older_value_under_another_spelling_gives_way_to_the_newer()
    {
        // REV2-5: "Ana García lives in Paris" and "Ana lives in Berlin" are about one person; the newer value is current.
        var paris = new Fact { FactId = "paris", Subject = "Ana García", Predicate = "lives in", Object = "Paris", Confidence = 0.9,
            CreatedAtUtc = new(2023, 3, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2023, 3, 1, 0, 0, 0, TimeSpan.Zero) };
        var berlin = new Fact { FactId = "berlin", Subject = "Ana", Predicate = "lives in", Object = "Berlin", Confidence = 0.9,
            CreatedAtUtc = new(2025, 3, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2025, 3, 1, 0, 0, 0, TimeSpan.Zero) };
        _relevant = [];
        People(Person("ana", "Ana", "Ana García"));
        _personDetails = [berlin, paris];

        var context = await AskAsync("Where does Ana live?", RecallOptions.Default with { PersonDetails = true });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("berlin").And.NotContain("paris");
    }

    [Fact]
    public async Task A_value_a_begun_plan_replaced_does_not_come_back_with_a_persons_details()
    {
        // PR260-N3: details are added after the hand-over to current values; Valentina's move to Madrid has begun, so the
        // Córdoba her details bring is no longer current and stays out.
        var cordoba = new Fact { FactId = "cordoba", Subject = "Valentina", Predicate = "lives in", Object = "Córdoba", Confidence = 0.9,
            CreatedAtUtc = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero) };
        var madrid = new Fact { FactId = "madrid", Subject = "Valentina", Predicate = "lives in", Object = "Madrid", Confidence = 0.9,
            CreatedAtUtc = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) };
        _relevant = [madrid];
        People(Person("valentina", "Valentina"));
        _personDetails = [cordoba];

        var context = await AskAsync("Where does Valentina live now?", RecallOptions.Default with { PersonDetails = true });

        await _longTerm.ReceivedWithAnyArgs(1).GetNamedPersonDetailsAsync(default!, default!, default, default, default);
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Contain("madrid").And.NotContain("cordoba");
    }

    [Fact]
    public async Task A_value_a_begun_plan_found_by_date_replaced_is_dropped_with_or_without_details()
    {
        // REV1-L10: what is dropped no longer depends on whether a detail happened to be added.
        var cordoba = new Fact { FactId = "cordoba", Subject = "Bruna", Predicate = "lives in", Object = "Córdoba", Confidence = 0.9,
            CreatedAtUtc = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero) };
        var mendoza = new Fact { FactId = "mendoza", Subject = "Bruna", Predicate = "lives in", Object = "Mendoza", Confidence = 0.9,
            CreatedAtUtc = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero), ValidFrom = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) };
        _relevant = [cordoba];
        _longTerm.GetFactsInWindowAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([mendoza]));

        var context = await AskAsync("What do I have between December 1 and December 3?", RecallOptions.Default with { TimeWindows = true });

        context.RelevantFacts.Items.Select(f => f.FactId).Should().NotContain("cordoba", "the move to Mendoza, found by date, has begun");
    }

    [Fact]
    public async Task A_person_whose_names_were_cut_off_may_hide_a_namesake_so_no_facts_are_read()
    {
        // PR260-N4: each person's names are read up to a bound; one whose list was cut could carry this name too.
        People(Person("valentina", "Valentina"), new PersonIdentity { EntityId = "other", Surfaces = ["Vale"], Complete = false });
        await AskAsync("I have my mentoring session with Valentina tomorrow.", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task A_full_page_of_people_may_hide_a_namesake_so_no_facts_are_read()
    {
        // The read is bounded to 1,000 people ordered by id: when it comes back full, a second Valentina may be past the
        // bound, so "Valentina" is not known to be unique and nobody is expanded.
        People([Person("valentina", "Valentina"), .. Enumerable.Range(1, 999).Select(i => Person($"person-{i:D4}", $"Person {i}"))]);
        await AskAsync("I have my mentoring session with Valentina tomorrow.", RecallOptions.Default with { PersonDetails = true });
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task Person_details_are_not_read_while_off_or_with_no_fact_budget()
    {
        People(Person("valentina", "Valentina"));
        await AskAsync("What is Valentina working on?", RecallOptions.Default);
        await AskAsync("What is Valentina working on?", RecallOptions.Default with { PersonDetails = true, MaxFacts = 0 });
        await AskAsync("What is Valentina working on?", RecallOptions.Default with { PersonDetails = true, MaxPersonDetailFacts = 0 });
        await _longTerm.DidNotReceiveWithAnyArgs().GetPersonNamesPageAsync(default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetNamedPersonDetailsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public async Task An_out_of_range_person_cap_is_refused()
    {
        var action = () => AskAsync("What is Valentina working on?", RecallOptions.Default with { PersonDetails = true, MaxPersonDetailFacts = 65 });
        await action.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Point_in_time_recall_refuses_live_person_details_before_any_service_read()
    {
        Func<Task> action = async () => { await Sut().AssembleContextAsOfAsync(new() { SessionId = "s1", Query = "Valentina",
            QueryEmbedding = new float[8], Options = RecallOptions.Default with { PersonDetails = true } }, Now); };
        await action.Should().ThrowAsync<NotSupportedException>().WithMessage("*live recall only*");
        _longTerm.ReceivedCalls().Should().BeEmpty();
    }

    // ── off issues nothing ────────────────────────────────────────────

    [Theory]
    [InlineData("Plan my prep for go-live week.")]
    [InlineData("What do I have on my calendar between December 7 and December 13?")]
    [InlineData("When is the Acme go-live, and where does it happen?")]
    public async Task WithEveryFlagOffNoLookAheadReadIsIssued(string question)
    {
        _relevant = [GoLive];
        var context = await AskAsync(question, RecallOptions.Default with { MaxFacts = 10 });

        await _longTerm.DidNotReceiveWithAnyArgs().GetUpcomingFactsAsync(default, default, default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetFactsInWindowAsync(default, default, default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().FindAnchorFactAsync(default!, default, default, default);
        await _longTerm.DidNotReceiveWithAnyArgs().GetOverlappingFactsAsync(default!, default!, default, default, default);
        context.UpcomingFacts.Items.Should().BeEmpty();
        context.WindowFacts.Items.Should().BeEmpty();
        context.OverlappingFacts.Items.Should().BeEmpty();
        context.ResolvedTimeWindow.Should().BeNull();
        context.RelevantFacts.Items.Should().ContainSingle().Which.FactId.Should().Be("go-live");
    }

    // ── upcoming ──────────────────────────────────────────────────────

    [Fact]
    public async Task AQuestionThatLooksAheadGetsWhatStartsInTheNextTwoWeeks()
    {
        var context = await AskAsync("When is the Acme go-live, and where does it happen?", RecallOptions.Default with { Upcoming = true });

        await _longTerm.Received(1).GetUpcomingFactsAsync(Now, Now.AddDays(14), 5, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.UpcomingFacts.Items.Select(f => f.FactId).Should().Equal("bariloche", "go-live");
    }

    [Fact]
    public async Task AQuestionAboutThePastGetsNoCalendar()
    {
        var context = await AskAsync("What did Tomás find in the tax rounding?", RecallOptions.Default with { Upcoming = true });

        await _longTerm.DidNotReceiveWithAnyArgs().GetUpcomingFactsAsync(default, default, default, default, default);
        context.UpcomingFacts.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task OnEveryRecallItFiresWhateverTheQuestion()
    {
        await AskAsync("What did Tomás find in the tax rounding?", RecallOptions.Default with { Upcoming = true, UpcomingOnEveryRecall = true });

        await _longTerm.ReceivedWithAnyArgs(1).GetUpcomingFactsAsync(default, default, default, default, default);
    }

    // ── time windows ──────────────────────────────────────────────────

    [Fact]
    public async Task ANamedRangeIsReadWholeAndReported()
    {
        var context = await AskAsync("What do I have on my calendar between December 7 and December 13?", RecallOptions.Default with { TimeWindows = true });

        var start = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero).AddTicks(-1);
        await _longTerm.Received(1).GetFactsInWindowAsync(start, end, 10, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.WindowFacts.Items.Select(f => f.FactId).Should().Equal("bariloche", "go-live");
        context.ResolvedTimeWindow.Should().BeEquivalentTo(new TimeWindow { StartUtc = start, EndUtc = end });
    }

    [Fact]
    public async Task AnAnchoredWeekTakesItsDateFromTheEvent()
    {
        var context = await AskAsync("Plan my prep for go-live week.", RecallOptions.Default with { TimeWindows = true });

        await _longTerm.Received(1).FindAnchorFactAsync("go-live", Now, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        // The go-live is on Friday 11 December: its week is Monday 7 to Sunday 13, and the trip is inside it.
        await _longTerm.Received(1).GetFactsInWindowAsync(
            new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero).AddTicks(-1),
            10, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.WindowFacts.Items.Select(f => f.FactId).Should().Contain("bariloche");
        context.ResolvedTimeWindow!.Anchor.Should().Be("go-live");
        context.ResolvedTimeWindow.AnchorFactId.Should().Be("go-live");
    }

    [Fact]
    public async Task AnAnchorTheStoreCannotDateGivesNoWindow()
    {
        _longTerm.FindAnchorFactAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Fact?>(null));

        var context = await AskAsync("Plan my prep for go-live week.", RecallOptions.Default with { TimeWindows = true });

        await _longTerm.DidNotReceiveWithAnyArgs().GetFactsInWindowAsync(default, default, default, default, default);
        context.ResolvedTimeWindow.Should().BeNull();
    }

    [Fact]
    public async Task AFactInTheWindowRendersThereOnly()
    {
        _relevant = [GoLive, Mate];

        var context = await AskAsync("Plan my prep for go-live week.", AllOn);

        context.WindowFacts.Items.Select(f => f.FactId).Should().Contain("go-live");
        context.RelevantFacts.Items.Select(f => f.FactId).Should().Equal("mate");
        context.UpcomingFacts.Items.Select(f => f.FactId).Should().NotContain(context.WindowFacts.Items.Select(f => f.FactId));
    }

    // ── overlap ───────────────────────────────────────────────────────

    [Fact]
    public async Task ADatedFactRecalledBringsWhatOverlapsIt()
    {
        _relevant = [GoLive, Mate];

        var context = await AskAsync("When is the Acme go-live, and where does it happen?", RecallOptions.Default with { OverlapExpansion = true });

        // One window: the go-live's day. "Mate" has no date, so it occupies none.
        await _longTerm.Received(1).GetOverlappingFactsAsync(
            Arg.Is<IReadOnlyList<TimeWindow>>(w => w.Count == 1
                && w[0].StartUtc == new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)
                && w[0].EndUtc == new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.Zero).AddTicks(-1)),
            Arg.Is<IReadOnlyCollection<string>>(ids => ids.Contains("go-live") && ids.Contains("mate")),
            5, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
        context.OverlappingFacts.Items.Should().ContainSingle().Which.FactId.Should().Be("bariloche");
    }

    [Fact]
    public async Task WithNoDatedFactRecalledOverlapIssuesNothing()
    {
        _relevant = [Mate];

        await AskAsync("what do I drink?", RecallOptions.Default with { OverlapExpansion = true });

        await _longTerm.DidNotReceiveWithAnyArgs().GetOverlappingFactsAsync(default!, default!, default, default, default);
    }

    [Fact]
    public void AFactMerelyValidSinceThePastOccupiesNoWindow()
    {
        var since = Mate with { ValidFrom = Now.AddDays(-30) };

        MemoryContextAssembler.WindowOf(since, Now).Should().BeNull();
        MemoryContextAssembler.WindowOf(Bariloche, Now)!.StartUtc.Should().Be(Bariloche.ValidFrom!.Value);
        MemoryContextAssembler.WindowOf(Mate with { ValidFrom = Now.AddDays(3) }, Now).Should().NotBeNull("a start still ahead is a day");
    }

    // ── review round 1 ───────────────────────────────────────────────

    [Fact]
    public async Task AReplayedQuestionReadsItsWindowAgainstWhenItWasAsked()
    {
        // Asked on Friday 6 November, replayed on 4 December: "next week" is 9 to 15 November.
        var askedOn = new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);
        await Sut().AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", Query = "what is planned next week?", QueryEmbedding = new float[8], TemporalReferenceTime = askedOn,
            Options = RecallOptions.Default with { TimeWindows = true },
        }, CancellationToken.None);

        await _longTerm.Received(1).GetFactsInWindowAsync(
            new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero).AddTicks(-1),
            10, Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TheLookAheadSectionsSpendTheContextBudgetFirst()
    {
        // Room for the window's two facts and nothing more: the relevant fact is cut, and the recall says so.
        _relevant = [Mate];
        var room = ContextBudgetEstimator.EstimateChars(new[] { Bariloche, GoLive });
        var options = new MemoryOptions { ContextBudget = new ContextBudget { MaxCharacters = room } };

        var context = await Sut(options).AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", Query = "What do I have on my calendar between December 7 and December 13?", QueryEmbedding = new float[8],
            Options = RecallOptions.Default with { TimeWindows = true },
        }, CancellationToken.None);

        context.WindowFacts.Items.Should().HaveCount(2);
        context.RelevantFacts.Items.Should().BeEmpty();
        context.Truncated.Should().BeTrue();
    }

    [Fact]
    public void WhenTheLookAheadSectionsAloneExceedTheBudgetOverlapGoesFirst()
    {
        var lookAhead = new MemoryContextAssembler.LookAheadResult(
            Upcoming: [GoLive], Window: [Bariloche], Overlapping: [Mate], ResolvedWindow: null,
            FiredUpcoming: true, FiredWindow: true, FiredOverlap: true, Ids: new HashSet<string>(StringComparer.Ordinal));
        var room = ContextBudgetEstimator.EstimateChars(new[] { GoLive, Bariloche });

        var (fitted, trimmed) = MemoryContextAssembler.FitLookAhead(lookAhead, room);

        trimmed.Should().BeTrue();
        fitted.Overlapping.Should().BeEmpty();
        fitted.Upcoming.Should().ContainSingle();
        fitted.Window.Should().ContainSingle();
    }

    [Fact]
    public void AFactRecalledByDateCountsAsAccessedOnce()
    {
        var context = new MemoryContext
        {
            SessionId = "s1", AssembledAtUtc = Now,
            RelevantFacts = new MemoryContextSection<Fact> { Items = [Mate] },
            WindowFacts = new MemoryContextSection<Fact> { Items = [GoLive, Bariloche] },
            UpcomingFacts = new MemoryContextSection<Fact> { Items = [Bariloche] },
        };

        MemoryService.CollectAccessedNodes(context).Where(n => n.NodeKind == MemoryNodeKind.Fact).Select(n => n.NodeId)
            .Should().BeEquivalentTo(["mate", "go-live", "bariloche"]);
    }

    // ── review round 2 ────────────────────────────────────────────────

    [Fact]
    public async Task UnderTheFailStrategyTheLookAheadSectionsAreNotTrimmedAndTheBudgetFails()
    {
        var room = ContextBudgetEstimator.EstimateChars(new[] { GoLive });
        var options = new MemoryOptions { ContextBudget = new ContextBudget { MaxCharacters = room, TruncationStrategy = TruncationStrategy.Fail } };

        var act = () => Sut(options).AssembleContextAsync(new RecallRequest
        {
            SessionId = "s1", Query = "What do I have on my calendar between December 7 and December 13?", QueryEmbedding = new float[8],
            Options = RecallOptions.Default with { TimeWindows = true },
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<MemoryException>()).Which.Code.Should().Be(MemoryErrorCodes.ContextBudgetExceeded);
    }

    [Fact]
    public async Task AnAnchorDatedOnlyByItsWordsReachesTheWindowSection()
    {
        // The anchor's date came from its words, so the window read (date fields only) cannot return it.
        var spoken = GoLive with { FactId = "spoken-go-live", OccurredOn = null };
        _longTerm.FindAnchorFactAsync(Arg.Any<string>(), Arg.Any<DateTimeOffset>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Fact?>(spoken with { OccurredOn = GoLive.OccurredOn }));
        _longTerm.GetFactsInWindowAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<int>(), Arg.Any<MemoryScope?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Fact>>([Bariloche]));

        var context = await AskAsync("Plan my prep for go-live week.", RecallOptions.Default with { TimeWindows = true });

        context.WindowFacts.Items.Select(f => f.FactId).Should().Equal("bariloche", "spoken-go-live");
    }

    [Fact]
    public void AFullWindowMakesRoomForItsAnchor()
    {
        var window = MemoryContextAssembler.WithAnchor([Bariloche, Mate with { OccurredOn = Now }], GoLive, max: 2);

        window.Select(f => f.FactId).Should().Contain("go-live").And.HaveCount(2);
    }

    [Theory]
    [InlineData(DatePrecision.Month, 1, 31)]
    [InlineData(DatePrecision.Year, 1, 365)]
    [InlineData(DatePrecision.Day, 1, 1)]
    public void AnOverlapWindowSpansWhatTheDateStated(DatePrecision precision, int firstDay, int days)
    {
        var fact = Mate with { OccurredOn = new DateTimeOffset(2026, precision == DatePrecision.Year ? 1 : 12, firstDay, 0, 0, 0, TimeSpan.Zero), OccurredOnPrecision = precision };

        var window = MemoryContextAssembler.WindowOf(fact, Now)!;

        (window.EndUtc - window.StartUtc).TotalDays.Should().BeApproximately(days, 0.01);
    }
}
