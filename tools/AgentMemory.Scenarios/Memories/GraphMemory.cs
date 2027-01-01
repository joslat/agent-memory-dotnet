using System.Globalization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.AgentFramework;
using AgentMemory.Core;
using AgentMemory.Extraction.Llm;
using AgentMemory.Gate;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using AgentMemory.Scenarios.PublicGold;
using AgentMemory.Reranking.Onnx;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Neo4j.Driver;

namespace AgentMemory.Scenarios.Memories;

/// <summary>
/// One way of configuring AgentMemory for the scenario. Arms that share <see cref="Writes"/> share one written store:
/// the first of them writes it, the others only recall from it, so a recall setting is compared on the same memories.
/// </summary>
internal sealed record GraphArm(
    string Name,
    string Writes,
    string How,
    Func<MemoryOptions> Memory,
    Action<LlmExtractionOptions> Extraction,
    Action<AgentFrameworkOptions> Framework,
    Action<MemoryGateOptions>? Gate,
    Action<IdentityResolutionOptions>? Identity = null)
{
    /// <summary>The gate the arm runs: its own, or the recall-only gate under <c>--recall-gate</c> (<see cref="RecallGate"/>).</summary>
    public Action<MemoryGateOptions>? EffectiveGate => RecallGate.For(Gate);

    /// <summary>Whether the arm runs the retrieval judge (JEV).</summary>
    public bool Judge => EffectiveGate is not null;
}

/// <summary>Where the run's Neo4j is, and the embedding width its vector indexes were built for.</summary>
internal sealed record Neo4jTarget(string Uri, string Username, string Password, int EmbeddingDimensions);

/// <summary>
/// The graph memory: AgentMemory on Neo4j, through the Agent Framework facade as a host uses it. A model reads each
/// statement and writes people, events, facts and their dates; recall picks what reaches the prompt.
/// </summary>
internal sealed class GraphMemory : IMemory
{
    private readonly ServiceProvider _services;
    private readonly AsyncServiceScope _scope;
    private readonly Neo4jMicrosoftMemoryFacade _facade;
    private readonly MemoryOptions _options;
    private readonly Neo4jTarget _neo4j;
    private readonly bool _writes;

    private GraphMemory(GraphArm arm, ServiceProvider services, MemoryOptions options, Neo4jTarget neo4j, string owner, bool writes)
    {
        Arm = arm;
        _services = services;
        _scope = services.CreateAsyncScope();
        _facade = _scope.ServiceProvider.GetRequiredService<Neo4jMicrosoftMemoryFacade>();
        _options = options;
        _neo4j = neo4j;
        Owner = owner;
        _writes = writes;
    }

    public GraphArm Arm { get; }

    public string Name => Arm.Name;

    public string How => Arm.How;

    /// <summary>Whose memories these are: one owner per written store, so arms never see each other's.</summary>
    public string Owner { get; }

    /// <summary>Whether this arm writes its store, or recalls from the one an earlier arm wrote.</summary>
    public bool Writes => _writes;

    public static async Task<GraphMemory> CreateAsync(
        GraphArm arm, IChatClient chat, IEmbeddingGenerator<string, Embedding<float>> embeddings, TimeProvider clock,
        Neo4jTarget neo4j, string owner, bool writes, ILoggerProvider log, CallLedger? ledger = null, CancellationToken cancellationToken = default, IChatClient? identityChat = null, IChatClient? heldPassChat = null)
    {
        var options = arm.Memory();
        // ISOLATION (--owner-first-entities): one owner's rows cannot reorder another owner's entity and preference search.
        if (Arms.OwnerFirstEntities) options = options with { OwnerFirstEntityAndPreferenceSearch = true };
        // OWNERFIRST-ID (--owner-first-identity): another owner's growth cannot change this owner's identity candidates.
        if (Arms.OwnerFirstIdentity && (Arms.OwnerFirstIdentityOwner is null || owner.Contains(Arms.OwnerFirstIdentityOwner, StringComparison.Ordinal)))
            options = options with { OwnerFirstIdentityCandidates = true };
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.ClearProviders().AddProvider(log).SetMinimumLevel(LogLevel.Debug));
        services.AddSingleton(clock);
        services.AddSingleton(chat);
        services.AddSingleton(embeddings);
        // DETERMINISTIC-IDS (--ordered-ids): registered first, so the library's own random generator is not added.
        if (Arms.OrderedIds) services.AddSingleton(ScenarioIds.Run.CreateOrdered());
        // TRACE-2a (--identity-trace-out): the one shared JSONL sink; each record carries its store's owner.
        if (Arms.IdentityTraceSink() is { } traceSink) services.AddIdentityTrace(traceSink);
        services.AddNeo4jAgentMemory(
            options,
            o =>
            {
                o.Uri = neo4j.Uri;
                o.Username = neo4j.Username;
                o.Password = neo4j.Password;
                o.Database = "neo4j";
                o.EmbeddingDimensions = neo4j.EmbeddingDimensions;
                o.ExactVectorScores = Arms.ExactVectorScores;
                if (arm.Identity is not null) o.Extensions.Add("identity-evidence");
            },
            arm.Extraction);
        if (arm.Identity is { } identity)
        {
            services.Configure(identity);
            // F07 USER-ROUTE (--assist-answers): the owner's identity questions, registered only for the assisted workload.
            if (Arms.AssistAnswers) services.AddIdentityQuestions();
            if (Arms.ContractCheck) services.AddIdentityContractCheck();
            if (identityChat is not null)
            {
                services.AddIdentityAdjudication(_ => identityChat, maxInFlight: RecallOverride.AdjudicatorInFlight);
                // AREAS-K-COUNTS K1: the judge's requests traced (JudgeTrace), the adjudicator itself unchanged.
                if (JudgeTrace.Path is not null)
                {
                    var adjudicator = services.Last(d => d.ServiceType == typeof(IIdentityAdjudicator));
                    services.Remove(adjudicator);
                    services.AddSingleton<IIdentityAdjudicator>(sp => new JudgeTrace((IIdentityAdjudicator)adjudicator.ImplementationFactory!(sp)));
                }
            }
            // HELD-RECORD-PASS (--held-pass-model): the pass's reader on its own model, registered under its key, after the default
            // adjudicator and its trace above so neither sees it; the pass asks it when it is there, else the default.
            if (heldPassChat is not null)
                services.AddKeyedIdentityAdjudication(HeldRecordPassOptions.AdjudicatorKey, _ => heldPassChat, maxInFlight: RecallOverride.AdjudicatorInFlight);
            // AREAS-P3-RERANK: the local cross-encoder, only when a model directory was given (--rerank-model).
            if (Arms.RerankModel is { } model)
            {
                services.AddOnnxPassageRelevanceScorer(o => o.ModelDirectory = model);
                // AREAS-P3-E2E, why: each call traced as hashes and scores (RerankTrace), the model unchanged.
                services.Replace(ServiceDescriptor.Singleton<IPassageRelevanceScorer>(sp => new RerankTrace(sp.GetRequiredService<OnnxPassageRelevanceScorer>())));
            }
        }
        else
        {
            // Identity is on by default where the writer runs (ILC-25); an arm without it is the previous resolver, as measured.
            services.Configure<IdentityResolutionOptions>(o => o.Enabled = false);
        }
        services.AddAgentMemoryFramework(o =>
        {
            arm.Framework(o);
            // Inline, so each statement is learned at the moment the script says it was said.
            o.ExtractInBackground = false;
        });
        if (arm.EffectiveGate is { } gate)
        {
            // The judge's transport, recorded: the gate registers its client only if none is (TryAdd).
            if (ledger is not null)
            {
                services.AddSingleton(sp => new SystemOneClient(
                    new HttpClient(new RecordingJudgeHandler(ledger)
                    {
                        InnerHandler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) },
                    }) { Timeout = TimeSpan.FromSeconds(30) },
                    sp.GetService<TimeProvider>(), sp.GetService<ILogger<SystemOneClient>>()));
            }

            services.AddAgentMemoryGate(g =>
            {
                g.ApplyRecommended();
                g.Judges.Add(new SystemOneEndpoint
                {
                    Name = "jev", Endpoint = new Uri("https://api.typesafe.ai/v1/systemone"), KeyVariable = "TYPESAFE_API_KEY",
                });
                gate(g);
            });
        }

        if (RecallOverride.Enabled)
        {
            // R9-ASK-ONLY (--ask-variants): the memory service is wrapped so one asking can run under other recall options;
            // with no change set, every call passes through unchanged.
            var registered = services.Last(d => d.ServiceType == typeof(IMemoryService));
            services.Remove(registered);
            services.Add(ServiceDescriptor.Describe(typeof(IMemoryService), sp => RecallOverride.Wrap((IMemoryService)(
                registered.ImplementationInstance ?? registered.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!)), options.Recall, options.Projection), registered.Lifetime));
        }

        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<ISchemaBootstrapper>().BootstrapAsync(cancellationToken).ConfigureAwait(false);
        return new GraphMemory(arm, provider, options, neo4j, owner, writes);
    }

    public async Task RememberAsync(Turn turn, CancellationToken cancellationToken = default)
    {
        if (!_writes) return;
        var session = $"{Owner}-{turn.Session}";
        // EPISODES-STATUS (--ask-past-messages): the write runs under the owner, as an agent wrapped by the owner-scoping
        // agent writes, so its conversation is stamped as the owner's. Without the flag the write is exactly as before.
        var owner = Arms.StampOwner ? _scope.ServiceProvider.GetService<IWritableMemoryOwnerContext>() : null;
        var before = owner?.UserId;
        if (owner is not null) owner.UserId = Owner;
        try
        {
            await _facade.PersistAfterRunAsync([new ChatMessage(ChatRole.User, turn.Text)], session, session, Owner, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (owner is not null) owner.UserId = before;
        }
    }

    private HeldRecordPassReport? _heldPass;
    private int _heldPassSessions;
    private CopyJoinPassReport? _copyJoin;
    private int _copyJoinSessions;
    private NewPersonReviewReport? _newPerson;
    private int _newPersonSessions;
    // Every join a session-end pass made, in the order made (the review's, then the copy join's, per session): the report's merges.
    private readonly List<CopyJoin> _mergeLog = [];

    /// <summary>
    /// HELD-RECORD-PASS: a session of the writing loop has ended. Runs the pass for this owner and the session id
    /// <see cref="RememberAsync"/> wrote it under, when the pass is registered (it is only with
    /// <c>--identity-held-pass</c>); null, and nothing asked or read, otherwise. The counts add up for the report.
    /// </summary>
    public async Task<HeldRecordPassReport?> EndSessionAsync(string session, CancellationToken cancellationToken = default)
    {
        if (!_writes) return null;
        IdentitySessionEndReport ended;
        if (Arms.ConsolidateAtEnd)
        {
            // NPR-PENDING-END (--identity-consolidate-at-end): only the held pass at a session's end; the new-person review and
            // the copy join wait for ConsolidateAsync, so every writer request of the run is the one its base run sent.
            _endedSessions.Add($"{Owner}-{session}");
            var heldPass = _scope.ServiceProvider.GetService<IHeldRecordPass>();
            ended = new IdentitySessionEndReport
            {
                HeldPass = heldPass is null ? null : await heldPass.RunAsync(Owner, $"{Owner}-{session}", cancellationToken).ConfigureAwait(false),
            };
        }
        else
        {
            ended = await _scope.ServiceProvider.GetRequiredService<IIdentitySessionEnd>()
                .RunAsync(Owner, $"{Owner}-{session}", cancellationToken).ConfigureAwait(false);
        }
        return Tally(ended);
    }

    private readonly List<string> _endedSessions = [];

    /// <summary>
    /// NPR-PENDING-END (--identity-consolidate-at-end): after the last session, the new-person review for each session in the
    /// order they ended, then the copy join once: the session-end passes as one consolidation step over the written store.
    /// Returns the number of joins made; nothing runs without the option or a written store.
    /// </summary>
    public async Task<int> ConsolidateAsync(CancellationToken cancellationToken = default)
    {
        if (!_writes || !Arms.ConsolidateAtEnd) return 0;
        var before = _mergeLog.Count;
        var review = _scope.ServiceProvider.GetService<INewPersonReviewPass>();
        if (review is not null)
            foreach (var session in _endedSessions)
                Tally(new IdentitySessionEndReport { NewPersonReview = await review.RunAsync(Owner, session, cancellationToken).ConfigureAwait(false) });
        if (_scope.ServiceProvider.GetService<ICopyJoinPass>() is { } copyJoin)
            Tally(new IdentitySessionEndReport { CopyJoin = await copyJoin.RunAsync(Owner, cancellationToken).ConfigureAwait(false) });
        return _mergeLog.Count - before;
    }

    /// <summary>
    /// F07 USER-ROUTE (<c>--assist-answers</c>): the owner's open identity questions, answered one at a time from the Identity Kinds key by
    /// code (<see cref="AssistedAnswers"/>), each as the owner, the questions listed again after each answer so a later one sees the person
    /// an earlier answer made. Null when the store is not written or has no identity questions. Returns counts only.
    /// </summary>
    /// <summary>
    /// <c>--contract-check</c>: the identity contract's five invariants for this store's owner. Null when the store is not written or the
    /// check is not registered.
    /// </summary>
    public async Task<IdentityContractReport?> ContractCheckAsync(CancellationToken cancellationToken = default) =>
        _writes && _scope.ServiceProvider.GetService<IIdentityContractCheck>() is { } check
            ? await check.RunAsync(Owner, cancellationToken).ConfigureAwait(false)
            : null;

    public async Task<AssistedAnswers.Counts?> AssistAnswersAsync(IdentityKindsGold key, Scenario scenario, CancellationToken cancellationToken = default)
    {
        if (!_writes || Arm.Identity is null || _scope.ServiceProvider.GetService<IIdentityQuestions>() is not { } questions) return null;
        var statements = AssistedAnswers.Statements(scenario);
        await using var driver = GraphDatabase.Driver(_neo4j.Uri, AuthTokens.Basic(_neo4j.Username, _neo4j.Password));
        var texts = (await RowsAsync(driver, """
            MATCH (c:Conversation {user_id:$owner})-[:HAS_MESSAGE]->(m:Message)
            WHERE m.conversation_id = c.id
            RETURN m.id AS id, coalesce(m.content, '') AS text
            """, row => (Id: row["id"].As<string>(), Text: row["text"].As<string>()))).DistinctBy(m => m.Id, StringComparer.Ordinal)
            .ToDictionary(m => m.Id, m => m.Text, StringComparer.Ordinal);
        var tried = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var unmapped = new HashSet<string>(StringComparer.Ordinal);
        int same = 0, other = 0, notMapped = 0, refused = 0, open = 0;
        // Each answer closes a question or changes one; a bound keeps a store that keeps asking from looping.
        for (var step = 0; step < 4096; step++)
        {
            var listed = await questions.ListOpenAsync(Owner, 256, cancellationToken).ConfigureAwait(false);
            static string Members(IdentityQuestion q) => string.Join("|", q.HeldMentionIds.Concat(q.DecisionIds).Order(StringComparer.Ordinal));
            var next = listed.FirstOrDefault(q => !tried.Contains(q.QuestionId) && !unmapped.Contains(Members(q)));
            open = listed.Count(q => !unmapped.Contains(Members(q)));
            if (next is null) break;
            tried.Add(next.QuestionId);
            seen.Add(Members(next));
            var bound = await RowsAsync(driver, """
                MATCH (f:Fact {owner_id:$owner})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision)
                WHERE f.invalidated_at IS NULL AND b.owner_id = $owner AND d.owner_id = $owner
                MATCH (b)-[:RESOLVES_TO]->(e:Entity)
                WHERE toUpper(coalesce(e.type, '')) = 'PERSON'
                RETURN f.id AS factId, e.id AS entityId, d.id AS decisionId, coalesce(b.identity_observed_surface, e.name, '') AS surface,
                       coalesce(f.source_message_ids, []) AS sources
                LIMIT 8192
                """, row => new AssistedAnswers.BoundFact(row["factId"].As<string>(), row["entityId"].As<string>(), row["decisionId"].As<string>(),
                    row["surface"].As<string>(), [.. row["sources"].As<List<string>>().Select(id => texts.GetValueOrDefault(id)).OfType<string>()]))
                .ConfigureAwait(false);
            // Each live person is also placed by its own mention (its source messages, by its name), as a user shown that stored person
            // would judge: a candidate holding no bound fact is otherwise never "the same", and a someone-else answer mints a duplicate.
            var selves = await RowsAsync(driver, """
                MATCH (e:Entity {owner_id:$owner})
                WHERE e.invalidated_at IS NULL AND e.merged_into IS NULL AND toUpper(coalesce(e.type, '')) = 'PERSON'
                RETURN e.id AS entityId, coalesce(e.name, '') AS name, coalesce(e.source_message_ids, []) AS sources
                LIMIT 8192
                """, row => new AssistedAnswers.BoundFact("entity:" + row["entityId"].As<string>(), row["entityId"].As<string>(), "", row["name"].As<string>(),
                    [.. row["sources"].As<List<string>>().Select(id => texts.GetValueOrDefault(id)).OfType<string>()]))
                .ConfigureAwait(false);
            var choice = AssistedAnswers.Choose(key, statements, next, texts, [.. bound, .. selves]);
            if (choice.Verdict == AssistedAnswers.Verdict.NotMapped) { notMapped++; unmapped.Add(Members(next)); continue; }
            var result = await questions.AnswerAsync(new IdentityAnswer
            {
                QuestionId = next.QuestionId,
                Kind = choice.Verdict == AssistedAnswers.Verdict.Same ? IdentityAnswerKind.SamePerson : IdentityAnswerKind.SomeoneElse,
                EntityId = choice.EntityId, Actor = Owner, OperationId = "assist-answers:" + next.QuestionId,
            }, Owner, cancellationToken).ConfigureAwait(false);
            if (result.Refused > 0 && result.Applied == 0) refused++;
            else if (choice.Verdict == AssistedAnswers.Verdict.Same) same++;
            else other++;
        }
        return new AssistedAnswers.Counts(seen.Count, same, other, notMapped, refused, open);
    }

    private HeldRecordPassReport? Tally(IdentitySessionEndReport ended)
    {
        var report = ended.HeldPass;
        // NEW-PERSON-REVIEW (--identity-new-person-review): after the held pass and before the copy join; counts add up.
        if (ended.NewPersonReview is { } reviewed)
        {
            var sum = _newPerson ?? new NewPersonReviewReport();
            _newPersonSessions++;
            _mergeLog.AddRange(reviewed.Joins);
            _newPerson = sum with
            {
                NewInSession = sum.NewInSession + reviewed.NewInSession, Asked = sum.Asked + reviewed.Asked, NoEarlierPeople = sum.NoEarlierPeople + reviewed.NoEarlierPeople,
                Joined = sum.Joined + reviewed.Joined, AnsweredNew = sum.AnsweredNew + reviewed.AnsweredNew, Unsure = sum.Unsure + reviewed.Unsure,
                ReaderFailed = sum.ReaderFailed + reviewed.ReaderFailed, Vetoed = sum.Vetoed + reviewed.Vetoed, SaidTogether = sum.SaidTogether + reviewed.SaidTogether,
                Refused = sum.Refused + reviewed.Refused, SkippedExisting = sum.SkippedExisting + reviewed.SkippedExisting, Joins = [.. sum.Joins, .. reviewed.Joins],
            };
        }
        // COPY-JOIN (--identity-copy-join): after the held pass, so a record it links is already filed when copies are joined.
        if (ended.CopyJoin is { } joined)
        {
            var sum = _copyJoin ?? new CopyJoinPassReport();
            _copyJoinSessions++;
            _mergeLog.AddRange(joined.Joins);
            _copyJoin = sum with
            {
                Considered = sum.Considered + joined.Considered, Joined = sum.Joined + joined.Joined, NoHolder = sum.NoHolder + joined.NoHolder,
                SeveralHolders = sum.SeveralHolders + joined.SeveralHolders, SaidTogether = sum.SaidTogether + joined.SaidTogether,
                Vetoed = sum.Vetoed + joined.Vetoed, Refused = sum.Refused + joined.Refused, Joins = [.. sum.Joins, .. joined.Joins],
            };
        }
        if (report is null) return null;
        var total = _heldPass ?? new HeldRecordPassReport();
        _heldPassSessions++;
        _heldPass = total with
        {
            Asked = total.Asked + report.Asked, Linked = total.Linked + report.Linked, None = total.None + report.None,
            CannotTell = total.CannotTell + report.CannotTell, Unsure = total.Unsure + report.Unsure, OffList = total.OffList + report.OffList,
            Refused = total.Refused + report.Refused, ReaderFailed = total.ReaderFailed + report.ReaderFailed,
            NoCandidate = total.NoCandidate + report.NoCandidate, SkippedExisting = total.SkippedExisting + report.SkippedExisting,
            BelowMinCandidates = total.BelowMinCandidates + report.BelowMinCandidates,
        };
        return report;
    }

    public async Task<string> RecallAsync(string question, int? budgetTokens, CancellationToken cancellationToken = default)
    {
        // A new conversation, as it would be weeks later: nothing of what was said is "recent".
        var session = $"{Owner}-ask";
        var recalled = await _facade.GetContextForRunAsync([new ChatMessage(ChatRole.User, question)], session, session, Owner, cancellationToken)
            .ConfigureAwait(false);
        return string.Join("\n\n", recalled.Select(message => message.Text).Where(text => !string.IsNullOrWhiteSpace(text)));
    }

    /// <summary>
    /// The same recall with ranking diagnostics on: which facts were candidates, their scores and ranks, and what each
    /// section searched. It explains a fact that never reached the prompt: never a candidate, or a candidate that lost.
    /// </summary>
    /// <summary>REPORT-ABOUT: each live fact's ABOUT edges for this owner, as (factId, entityId) pairs, at most 8192.</summary>
    private async Task<object> AboutAsync(IDriver driver)
    {
        var rows = await RowsAsync(driver, """
            MATCH (f:Fact {owner_id:$owner})-[:ABOUT]->(e:Entity) WHERE f.invalidated_at IS NULL
            RETURN f.id AS factId, e.id AS entityId ORDER BY factId, entityId LIMIT 8193
            """, row => new { factId = row["factId"].As<string>(), entityId = row["entityId"].As<string>() });
        return new { edges = rows.Take(8192).ToArray(), truncated = rows.Count > 8192 };
    }

    public async Task<object> ExplainAsync(string question, CancellationToken cancellationToken = default)
    {
        await using var scope = _services.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var result = await memory.RecallAsync(new RecallRequest
        {
            SessionId = $"{Owner}-ask",
            UserId = Owner,
            Query = question,
            Question = question,
            Options = _options.Recall with { IncludeDiagnostics = true },
        }, cancellationToken).ConfigureAwait(false);

        var context = result.Context;
        var facts = context.RelevantFacts.Items.ToDictionary(f => f.FactId, f => f);
        return new
        {
            totalItems = result.TotalItemsRetrieved,
            resolvedAsOf = context.ResolvedTemporalAsOf,
            metadata = result.Metadata.ToDictionary(m => m.Key, m => m.Value?.ToString()),
            facts = new
            {
                diagnostics = context.RelevantFacts.Diagnostics,
                ranked = context.RelevantFacts.RankedItems.Select(r => new
                {
                    r.ItemId, score = Math.Round(r.Score, 4), r.RetrievalRank, r.ContextRank,
                    text = facts.TryGetValue(r.ItemId, out var f) ? Describe(f) : null,
                }),
                kept = context.RelevantFacts.Items.Select(Describe),
            },
            entities = new { diagnostics = context.RelevantEntities.Diagnostics, kept = context.RelevantEntities.Items.Select(e => $"{e.Name} ({e.Type})") },
            window = new { resolved = context.ResolvedTimeWindow, facts = context.WindowFacts.Items.Select(Describe) },
            upcoming = context.UpcomingFacts.Items.Select(Describe),
            overlapping = context.OverlappingFacts.Items.Select(Describe),
            due = context.DueFacts.Items.Select(Describe),
            expiring = context.ExpiringFacts.Items.Select(Describe),
        };
    }

    /// <summary>
    /// NAMESAKE-FILTER-WHERE-IT-LEAKS: the recall with <see cref="RecallOptions.NamesakeFilter"/> set as asked and the
    /// arm's other recall options as they are, its items rendered as one text the same way whichever way the filter is
    /// set (every fact section, the messages, entities, relationships and preferences), so one question is scored off
    /// and on over the same store. It writes nothing.
    /// </summary>
    /// <remarks>RECALL-LINE-JUDGE: <paramref name="lineJudge"/> sets RecallOptions.NamesakeLineJudge (null keeps the arm's), and
    /// <paramref name="profile"/> adds the working-memory block's lines, which the judge may also leave out.</remarks>
    public async Task<string> RecallItemsAsync(string question, bool namesakeFilter, CancellationToken cancellationToken = default,
        bool? lineJudge = null, bool profile = false)
    {
        await using var scope = _services.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<IMemoryService>();
        var result = await memory.RecallAsync(new RecallRequest
        {
            SessionId = $"{Owner}-ask",
            UserId = Owner,
            Query = question,
            Question = question,
            Options = _options.Recall with { NamesakeFilter = namesakeFilter, NamesakeLineJudge = lineJudge ?? _options.Recall.NamesakeLineJudge },
        }, cancellationToken).ConfigureAwait(false);
        var context = result.Context;
        var working = profile && !string.IsNullOrWhiteSpace(context.WorkingMemoryBlock)
            ? context.WorkingMemoryBlock!.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.EndsWith(':'))
            : [];
        var facts = context.RelevantFacts.Items.Concat(context.WindowFacts.Items).Concat(context.UpcomingFacts.Items)
            .Concat(context.OverlappingFacts.Items).Concat(context.DueFacts.Items).Concat(context.ExpiringFacts.Items)
            .DistinctBy(fact => fact.FactId).Select(Describe);
        var messages = context.RecentMessages.Items.Concat(context.RelevantMessages.Items).DistinctBy(m => m.MessageId).Select(m => m.Content);
        var entities = context.RelevantEntities.Items.Select(e => $"{e.Name} ({e.Type}){(e.Description is { } d ? ": " + d : "")}");
        var relationships = context.RelevantRelationships.Items.Select(r => $"{r.SourceName} → {r.TargetName}");
        var preferences = context.RelevantPreferences.Items.Select(p => p.PreferenceText);
        return string.Join("\n", working.Concat(facts).Concat(messages).Concat(entities).Concat(relationships).Concat(preferences));
    }

    /// <summary>Probe native event support on the actual written store, with no vector/model retrieval.</summary>
    public async Task<EventDetailProbe> ProbeEventDetailsAsync(DateTimeOffset start, DateTimeOffset end,
        CancellationToken cancellationToken = default)
    {
        await using var scope = _services.CreateAsyncScope();
        var memory = scope.ServiceProvider.GetRequiredService<ILongTermMemoryService>();
        var ownerScope = MemoryScope.For(Owner, includeShared: false);
        var seeds = await memory.GetFactsInWindowAsync(start, end, 10, ownerScope, cancellationToken).ConfigureAwait(false);
        var ids = seeds.Select(fact => fact.FactId).ToArray();
        var details = await memory.GetEventDetailsAsync(ids, ids, 8, ownerScope, cancellationToken).ConfigureAwait(false);
        return new(seeds.Select(Describe).ToArray(), details.Where(fact =>
            fact.OccurredOn is null && fact.ValidFrom is null && fact.ValidUntil is null)
            .Select(fact => new EventDetailFact(fact.Subject, fact.Predicate, fact.Object, fact.FactId)).ToArray(), ids);
    }

    /// <summary>What the store holds for this owner, read straight from Neo4j.</summary>
    public async Task<GraphSnapshot> SnapshotAsync()
    {
        await using var driver = GraphDatabase.Driver(_neo4j.Uri, AuthTokens.Basic(_neo4j.Username, _neo4j.Password));

        var facts = await RowsAsync(driver, """
            MATCH (f:Fact {owner_id: $owner})
            WHERE f.invalidated_at IS NULL
            // ER-KIT fact attribution: the statements a fact was extracted from (its EXTRACTED_FROM messages).
            OPTIONAL MATCH (f)-[:EXTRACTED_FROM]->(m:Message)
            WITH f, [text IN collect(DISTINCT m.content) WHERE text IS NOT NULL] AS sources
            RETURN f.id AS factId, f.subject AS subject, f.predicate AS predicate, f.object AS object, f.category AS category,
                   toString(f.occurred_on) AS occurred, toString(f.valid_from) AS validFrom, toString(f.valid_until) AS validUntil, sources
            ORDER BY f.created_at
            """, row => new StoredFact(
                row["subject"].As<string>(), row["predicate"].As<string>(), row["object"].As<string>(),
                Day(row["occurred"]), Day(row["validFrom"]), Day(row["validUntil"]), row["category"].As<string?>(), row["factId"].As<string>())
            { Sources = row["sources"].As<List<string>>() }).ConfigureAwait(false);

        var closed = await RowsAsync(driver, """
            MATCH (f:Fact {owner_id: $owner})
            WHERE f.invalidated_at IS NOT NULL
            RETURN f.subject + ' · ' + f.predicate + ' · ' + f.object + ' (closed: ' + coalesce(f.invalidated_reason, 'no reason') + ')' AS text
            ORDER BY f.created_at
            """, row => row["text"].As<string>()).ConfigureAwait(false);

        // CLOSED-CHOOSE (REGISTER 30 Dec): each closed fact with its own source messages, why it was closed and what replaced
        // it (SUPERSEDED_BY), so a question-time choice between a live fact and the one it replaced can be simulated offline.
        var closedFacts = await RowsAsync(driver, """
            MATCH (f:Fact {owner_id: $owner})
            WHERE f.invalidated_at IS NOT NULL
            OPTIONAL MATCH (f)-[:EXTRACTED_FROM]->(m:Message)
            WITH f, [text IN collect(DISTINCT m.content) WHERE text IS NOT NULL] AS sources
            OPTIONAL MATCH (f)-[:SUPERSEDED_BY]->(n:Fact)
            WITH f, sources, [id IN collect(DISTINCT n.id) WHERE id IS NOT NULL] AS successors
            RETURN f.id AS factId, f.subject AS subject, f.predicate AS predicate, f.object AS object, f.category AS category,
                   toString(f.occurred_on) AS occurred, toString(f.valid_from) AS validFrom, toString(f.valid_until) AS validUntil,
                   sources, f.invalidated_reason AS reason, successors
            ORDER BY f.created_at
            """, row => new ClosedFact(new StoredFact(
                row["subject"].As<string>(), row["predicate"].As<string>(), row["object"].As<string>(),
                Day(row["occurred"]), Day(row["validFrom"]), Day(row["validUntil"]), row["category"].As<string?>(), row["factId"].As<string>())
            { Sources = row["sources"].As<List<string>>() }, row["reason"].As<string?>(), row["successors"].As<List<string>>())).ConfigureAwait(false);

        var entities = await RowsAsync(driver, """
            MATCH (e:Entity {owner_id: $owner})
            RETURN e.name AS name, coalesce(e.type, '') AS type
            ORDER BY type, name
            """, row => $"{row["name"].As<string>()} ({row["type"].As<string>()})").ConfigureAwait(false);

        var relationships = await RowsAsync(driver, """
            MATCH (a:Entity {owner_id: $owner})-[r:RELATED_TO]->(b:Entity)
            RETURN a.name + ' — ' + coalesce(r.relation_type, 'RELATED_TO') + ' → ' + b.name AS text
            ORDER BY text
            """, row => row["text"].As<string>()).ConfigureAwait(false);

        var preferences = await RowsAsync(driver, """
            MATCH (p:Preference {owner_id: $owner})
            RETURN '[' + coalesce(p.category, '') + '] ' + p.preference AS text
            ORDER BY text
            """, row => row["text"].As<string>()).ConfigureAwait(false);

        // CLASS-AWARE-CLOSE (--class-aware-close): each held close, only for a store written with the switch, so other reports are as before.
        var heldCloses = !_options.Extraction.ClassAwareClose ? null : await RowsAsync(driver, """
            MATCH (old:Fact {owner_id: $owner})-[r:POSSIBLY_REPLACED_BY]->(new:Fact {owner_id: $owner})
            RETURN old.id AS oldId, new.id AS newId, r.source AS source, r.closed_class AS closedClass, r.closing_class AS closingClass,
                   r.same_identity AS sameIdentity
            ORDER BY r.created_at, oldId, newId
            """, row => new HeldClose(row["oldId"].As<string>(), row["newId"].As<string>(), row["source"].As<string?>(),
                row["closedClass"].As<string?>(), row["closingClass"].As<string?>(), row["sameIdentity"].As<string?>())).ConfigureAwait(false);

        return new GraphSnapshot(facts, closed, entities, relationships, preferences) { ClosedFacts = closedFacts, HeldCloses = heldCloses };
    }

    /// <summary>Original scoped decision/relationship receipts for the opt-in validation report.</summary>
    public async Task<object?> IdentitySnapshotAsync()
    {
        if(Arm.Identity is null) return null;
        await using var driver=GraphDatabase.Driver(_neo4j.Uri,AuthTokens.Basic(_neo4j.Username,_neo4j.Password));
        var decisions=await RowsAsync(driver,"MATCH (d:IdentityDecision {owner_id:$owner}) RETURN d.identity_record_json AS record ORDER BY d.id",
            row=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(row["record"].As<string>()));
        var relationships=await RowsAsync(driver,"MATCH (o:IdentityRelationshipObservation {owner_id:$owner}) RETURN o.identity_record_json AS record ORDER BY o.id",
            row=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(row["record"].As<string>()));
        var bindings=await RowsAsync(driver,"""
            MATCH (f:Fact {owner_id:$owner})-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)-[:DECIDED_BY]->(d:IdentityDecision)
            WHERE f.invalidated_at IS NULL AND b.owner_id=$owner AND d.owner_id=$owner
            OPTIONAL MATCH (b)-[:RESOLVES_TO]->(e:Entity)
            RETURN f.id AS factId,b.id AS bindingId,b.identity_fact_role AS role,
                   b.identity_observed_surface AS surface,d.id AS decisionId,e.id AS entityId
            ORDER BY factId,role,bindingId LIMIT 4097
            """,row=>new { factId=row["factId"].As<string>(),bindingId=row["bindingId"].As<string>(),
                role=row["role"].As<string>(),surface=row["surface"].As<string>(),decisionId=row["decisionId"].As<string>(),
                entityId=row["entityId"].As<string?>() });
        // R9-RECORD: the unresolved-mention records (LlmExtractionOptions.MemoryWriterUnresolvedMentions), each with the text of
        // the message it was said in, so the scorer can place it; never mixed into the decisions.
        var unresolved=await RowsAsync(driver,"""
            MATCH (u:UnresolvedMention {owner_id:$owner})
            OPTIONAL MATCH (m:Message {id: head(u.identity_source_ids)})
            RETURN u.id AS id,u.said AS said,u.said_type AS type,u.origin AS origin,u.refusal_code AS refusal,
                   coalesce(u.identity_candidate_ids,[]) AS candidates,u.identity_pointer_id AS pointer,m.content AS text
            ORDER BY u.said_at,u.quote_start,u.said_canonical,u.id LIMIT 4096
            """,row=>new { id=row["id"].As<string>(),said=row["said"].As<string>(),type=row["type"].As<string?>(),
                origin=row["origin"].As<string>(),refusal=row["refusal"].As<string?>(),candidates=row["candidates"].As<List<string>>(),
                pointer=row["pointer"].As<string?>(),text=row["text"].As<string?>() });
        // AREAS-P1-FILE: the name filings (IdentityResolutionOptions.FileFactsByNameWord), apart from the bindings; empty when off.
        var filings=await RowsAsync(driver,"""
            MATCH (f:Fact {owner_id:$owner}) WHERE f.invalidated_at IS NULL AND f.identity_name_filings IS NOT NULL
            UNWIND f.identity_name_filings AS decisionId
            RETURN f.id AS factId,decisionId ORDER BY factId,decisionId LIMIT 8193
            """,row=>new { factId=row["factId"].As<string>(),decisionId=row["decisionId"].As<string>() });
        var snapshot = new { decisions,relationships,bindings=bindings.Take(4096).ToArray(),bindingsTruncated=bindings.Count>4096,unresolved,
            filings=filings.Take(8192).ToArray(),filingsTruncated=filings.Count>8192 };
        // WIRING-AUDIT W4: what corrected-name renames did (RenameOnCorrectedName, on in the preset). Facts restated under the new
        // name (the successor carries renamed_from) and the identity bindings their closed originals keep, which the restated
        // facts do not get. Counts only; present when any rename happened, so other reports are as they were.
        var renames = (await RowsAsync(driver, """
            MATCH (old:Fact {owner_id:$owner})-[:SUPERSEDED_BY]->(new:Fact {owner_id:$owner})
            WHERE new.metadata CONTAINS 'renamed_from'
            OPTIONAL MATCH (old)-[:HAS_IDENTITY_BINDING]->(b:IdentityFactBinding)
            OPTIONAL MATCH (new)-[:HAS_IDENTITY_BINDING]->(nb:IdentityFactBinding)
            RETURN count(DISTINCT old) AS restated, count(DISTINCT b) AS originalBindings, count(DISTINCT nb) AS restatedBindings,
                   count(DISTINCT CASE WHEN b IS NOT NULL THEN old END) AS restatedWithBinding
            """, row => new
            {
                restated = row["restated"].As<long>(), restatedWithBinding = row["restatedWithBinding"].As<long>(),
                originalBindings = row["originalBindings"].As<long>(), restatedBindings = row["restatedBindings"].As<long>(),
            })).FirstOrDefault();
        // HELD-RECORD-PASS: the pass's counts, only when it ran (--identity-held-pass); without it the snapshot is exactly as it was.
        if (_heldPass is null && _copyJoin is null && _newPerson is null && (renames is null || renames.restated == 0) && !Arms.ReportAbout) return snapshot;
        var node = System.Text.Json.JsonSerializer.SerializeToNode(snapshot)!.AsObject();
        if (renames is { restated: > 0 }) node["renames"] = System.Text.Json.JsonSerializer.SerializeToNode(renames);
        if (Arms.ReportAbout) node["about"] = System.Text.Json.JsonSerializer.SerializeToNode(await AboutAsync(driver));
        if (_heldPass is { } held)
            node["heldPass"] = System.Text.Json.JsonSerializer.SerializeToNode(new
            {
                sessions = _heldPassSessions, asked = held.Asked, linked = held.Linked, none = held.None, cannotTell = held.CannotTell,
                unsure = held.Unsure, offList = held.OffList, refused = held.Refused, readerFailed = held.ReaderFailed,
                noCandidate = held.NoCandidate, skippedExisting = held.SkippedExisting, belowMinCandidates = held.BelowMinCandidates,
            });
        // COPY-JOIN: the pass's counts and each join (copy, survivor, shared word), only when it ran (--identity-copy-join). The
        // scorer reads the joins as merges: a decision that named the copy names the survivor, as the store now does.
        if (_copyJoin is { } join)
        {
            node["copyJoin"] = System.Text.Json.JsonSerializer.SerializeToNode(new
            {
                sessions = _copyJoinSessions, considered = join.Considered, joined = join.Joined, noHolder = join.NoHolder,
                severalHolders = join.SeveralHolders, saidTogether = join.SaidTogether, vetoed = join.Vetoed, refused = join.Refused,
            });
        }
        // NEW-PERSON-REVIEW: the review's counts, only when it ran; its joins are merges too (word "new-person-review"), in the
        // order made: the review's joins of a session come before that session's copy joins.
        if (_newPerson is { } review)
            node["newPersonReview"] = System.Text.Json.JsonSerializer.SerializeToNode(new
            {
                sessions = _newPersonSessions, newInSession = review.NewInSession, asked = review.Asked, noEarlierPeople = review.NoEarlierPeople,
                joined = review.Joined, answeredNew = review.AnsweredNew, unsure = review.Unsure, readerFailed = review.ReaderFailed,
                vetoed = review.Vetoed, saidTogether = review.SaidTogether, refused = review.Refused, skippedExisting = review.SkippedExisting,
            });
        // A copy-join run writes merges as before, even when it joined none (an empty list).
        if (_copyJoin is not null || _mergeLog.Count > 0)
            node["merges"] = System.Text.Json.JsonSerializer.SerializeToNode(_mergeLog.Select(j => new { source = j.SourceEntityId,
                target = j.TargetEntityId, word = j.Word }).ToArray());
        // WHOLE-RECORD (--identity-whole-record): what the record left on the graph, counts and fixed codes only, so a run shows
        // the wiring took (design 44). Absent without the switch, so the report is as before.
        if (Arms.WholeRecord)
        {
            var counts = await RowsAsync(driver, """
                MATCH (u:UnresolvedMention {owner_id:$owner})
                OPTIONAL MATCH (u)-[c:CONSIDERED]->(:Entity)
                WITH u, count(c) AS considered, sum(CASE WHEN c.shown = true THEN 1 ELSE 0 END) AS shown
                OPTIONAL MATCH (u)-[s:SAID_IN]->(:Message)
                WITH u, considered, shown, count(s) AS saidIn
                RETURN count(u) AS records,
                       sum(CASE WHEN size(coalesce(u.identity_candidate_ids, [])) > 0 THEN 1 ELSE 0 END) AS withCandidates,
                       sum(CASE WHEN considered > 0 THEN 1 ELSE 0 END) AS withConsidered, sum(considered) AS consideredEdges,
                       sum(shown) AS shownEdges,
                       sum(CASE WHEN size(coalesce(u.identity_source_ids, [])) > 0 THEN 1 ELSE 0 END) AS withSources,
                       sum(CASE WHEN saidIn > 0 THEN 1 ELSE 0 END) AS withSaidIn,
                       sum(CASE WHEN u.identity_answer IS NULL THEN 0 ELSE 1 END) AS answered
                """, row => new
                {
                    records = row["records"].As<long>(), withCandidates = row["withCandidates"].As<long>(),
                    withConsidered = row["withConsidered"].As<long>(), consideredEdges = row["consideredEdges"].As<long>(),
                    shownEdges = row["shownEdges"].As<long>(), withSources = row["withSources"].As<long>(),
                    withSaidIn = row["withSaidIn"].As<long>(), answered = row["answered"].As<long>(),
                });
            var answers = await RowsAsync(driver,
                "MATCH (u:UnresolvedMention {owner_id:$owner}) WHERE u.identity_answer IS NOT NULL RETURN u.identity_answer AS a, count(*) AS n ORDER BY a",
                row => new { answer = row["a"].As<string>(), count = row["n"].As<long>() });
            var labels = await RowsAsync(driver,
                "MATCH (u:UnresolvedMention {owner_id:$owner})-[c:CONSIDERED]->(:Entity) RETURN coalesce(c.label, '(none)') AS l, count(*) AS n ORDER BY l",
                row => new { label = row["l"].As<string>(), count = row["n"].As<long>() });
            // Design 44's audit: no CONSIDERED edge from this owner's nodes to another owner's, no SAID_IN to another owner's message.
            var crossConsidered = await RowsAsync(driver,
                "MATCH (a {owner_id:$owner})-[c:CONSIDERED]->(b) WHERE b.owner_id IS NULL OR b.owner_id <> $owner RETURN count(c) AS n",
                row => row["n"].As<long>());
            var crossSaidIn = await RowsAsync(driver, """
                MATCH (u:UnresolvedMention {owner_id:$owner})-[:SAID_IN]->(m:Message)
                OPTIONAL MATCH (cv:Conversation {id: m.conversation_id})
                WITH u, m, cv WHERE cv IS NULL OR cv.user_id <> $owner
                RETURN count(*) AS n
                """, row => row["n"].As<long>());
            node["wholeRecord"] = System.Text.Json.JsonSerializer.SerializeToNode(new
            {
                counts = counts.FirstOrDefault(), answers, labels,
                crossOwnerConsidered = crossConsidered.FirstOrDefault(), crossOwnerSaidIn = crossSaidIn.FirstOrDefault(),
            });
        }
        return node;
    }

    /// <summary>
    /// Live entities as the store keeps them (any arm): name, aliases and the messages each was extracted from. The
    /// head-to-head scores the old model's merges with this; SAME_AS links are counted, never treated as merges.
    /// </summary>
    public async Task<object> EntitySnapshotAsync()
    {
        await using var driver=GraphDatabase.Driver(_neo4j.Uri,AuthTokens.Basic(_neo4j.Username,_neo4j.Password));
        var entities=await RowsAsync(driver,"""
            MATCH (e:Entity {owner_id:$owner})
            WHERE e.merged_into IS NULL AND e.invalidated_at IS NULL
            OPTIONAL MATCH (e)-[:EXTRACTED_FROM]->(m:Message)
            WITH e, collect(DISTINCT m.content) AS linked
            OPTIONAL MATCH (s:Message) WHERE s.id IN coalesce(e.source_message_ids, [])
            WITH e, linked, collect(DISTINCT s.content) AS listed
            RETURN e.id AS id, e.name AS name, e.type AS type, coalesce(e.aliases, []) AS aliases,
                   [x IN linked + listed WHERE x IS NOT NULL] AS sources
            ORDER BY id LIMIT 2000
            """,row=>new { id=row["id"].As<string>(),name=row["name"].As<string>(),type=row["type"].As<string>(),
                aliases=row["aliases"].As<List<string>>(),sources=row["sources"].As<List<string>>().Distinct(StringComparer.Ordinal).ToArray() });
        var sameAs=await RowsAsync(driver,"MATCH (a:Entity {owner_id:$owner})-[r:SAME_AS]->(b:Entity) RETURN a.id AS a, b.id AS b ORDER BY a, b",
            row=>new { a=row["a"].As<string>(),b=row["b"].As<string>() });
        return new { entities,sameAs };
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync().ConfigureAwait(false);
        await _services.DisposeAsync().ConfigureAwait(false);
    }

    private static string Describe(Fact fact)
    {
        var when = fact.OccurredOn is { } on ? $" [on {on:yyyy-MM-dd}]"
            : fact.ValidFrom is { } from ? $" [{from:yyyy-MM-dd} → {(fact.ValidUntil is { } until ? until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "…")}]"
            : "";
        return $"{fact.Subject} · {fact.Predicate} · {fact.Object}{when}";
    }

    private static DateOnly? Day(object? value) =>
        value is string text && text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    private async Task<IReadOnlyList<T>> RowsAsync<T>(IDriver driver, string cypher, Func<IRecord, T> read)
    {
        var result = await driver.ExecutableQuery(cypher).WithParameters(new { owner = Owner }).ExecuteAsync().ConfigureAwait(false);
        return result.Result.Select(read).ToList();
    }
}

internal sealed record EventDetailProbe(IReadOnlyList<string> DatedSeeds, IReadOnlyList<EventDetailFact> UndatedDetails, IReadOnlyList<string> SeedFactIds);
