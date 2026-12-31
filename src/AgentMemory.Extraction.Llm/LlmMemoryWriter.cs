using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using AgentMemory.Extraction.Llm.Internal;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentMemory.Extraction.Llm;

/// <summary>
/// The store-aware writer : one model call per turn that sees the owner's most relevant stored memories and
/// proposes only what is new (add), what changes a stored memory (replace, naming it) or what was wrong (correct, naming
/// it), or nothing. Storage round 3's selected form "F", ported from the research harness (round3.py, storage_round2.py):
/// with later confirmation, temporal and aspiration rules. Historical form-F measurements on a fresh 12-session world: storage accuracy
/// 90.8%, precision 96.8%, recall 87.1%, no wrong closure in nine runs (the library's extractors 42.3% on the same setup);
/// through the library, on that world's first three sessions, 93.2% against the harness's 91.6-97.2% on the same turns.
/// </summary>
/// <remarks>
/// <para>
/// Off by default (<see cref="LlmExtractionOptions.UseMemoryWriter"/>). The stored memories are read only when the writer
/// is enabled and asked, so registering it costs a host that never turns it on nothing.
/// </para>
/// <para>
/// Where the port differs from the harness, knowingly: the stored memories it shows are the library's (a fact as
/// "subject | predicate | object", validity as [valid from/until], ids numbered per prompt: F1, P1, E1, R1); the
/// connections it shows are those of the people the turn names (connections are not searched by meaning: they carry no
/// vector); and today is the clock's date in UTC.
/// </para>
/// </remarks>
internal sealed class LlmMemoryWriter : IMemoryWriter
{
    private readonly LlmExtractionOptions _options;
    private readonly LlmExtractionRunner _runner;
    private readonly IServiceProvider _services;
    private readonly ILogger<LlmMemoryWriter> _logger;
    private readonly ChatResponseFormat? _operationFormat;

    public LlmMemoryWriter(
        IChatClient chatClient,
        IOptions<LlmExtractionOptions> options,
        IServiceProvider services,
        ILogger<LlmMemoryWriter> logger)
    {
        _options = options.Value;
        _runner = new LlmExtractionRunner(chatClient, _options, logger);
        _services = services;
        _logger = logger;
        // Event-identity mode only: the default writer's request carries no response format, as measured.
        _operationFormat = _options.MemoryWriterEventIdentities == true ? MemoryWriterContract.Format(_options.MemoryWriterMaxOperations) : null;
    }

    public bool IsEnabled => _options.UseMemoryWriter;

    public async Task<UnifiedExtractionResult> WriteAsync(MemoryWriteRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var said = request.Window.Targets.Where(m => MemoryWriterPrompt.IsUser(m.Role)).ToList();
        if (said.Count == 0)
            return new UnifiedExtractionResult();

        using var activity = AgentMemoryDiagnostics.Source.StartActivity("memory.write.store_aware");
        // The write owner's own memories only; with no owner (or a write shared with everyone), the ownerless ones. Never
        // another owner's: what is read here goes into the prompt.
        var scope = SharedScopes.OwnedOrShared(SharedScopes.WriteOwner(request.Scope));
        var now = _services.GetService<TimeProvider>()?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        // When the turn was said: the model reads "tomorrow" and "last month" against it, so a turn written later (a
        // replay, a retried journal write, an import) means what it meant when it was said. Live, it is today.
        var saidAt = said.Select(m => m.TimestampUtc).Where(t => t != default).DefaultIfEmpty(now).Max();
        var owner = await OwnerNameAsync(scope, cancellationToken).ConfigureAwait(false);
        var text = string.Join("\n", said.Select(m => m.Content));
        var stored = await StoredAsync(text, owner, scope, now, cancellationToken,
            _options.MemoryWriterEventIdentities == true ? request.Window.Context.Select(m => m.Content ?? "").ToList() : null).ConfigureAwait(false);
        activity?.SetTag("memory.write.candidates", stored.Count);

        var system = MemoryWriterPrompt.System(owner, _options.MemoryWriterMaxOperations, _options.MemoryWriterEventIdentities == true);
        if (_options.MemoryWriterEventIdentities == true) system += MemoryWriterPrompt.EventIdentityInstructions;
        var context = MemoryWriterPrompt.Context(saidAt, request.Window, owner, stored);
        var (answered, dropped, reply) = await AskAsync(system, context, cancellationToken).ConfigureAwait(false);

        // #249. Every operation that writes must quote the words it rests on, and the quote must be in the message: one
        // that is not is a claim the message does not make, and is dropped (and recorded, #250). A located quote's offsets
        // go to the stored memory's provenance. An operation without a quote is kept as it was, without offsets.
        var message = said[^1].Content;
        var (ops, drops) = Locate(answered, dropped, message, _options.MemoryWriterRequireQuotes);
        IReadOnlyList<IngestionItemOutcome> rejected = [];
        // The window's earlier user turns, latest first: a person named in the last message may have been given a relation
        // in the turn before ("My niece Valentina ..." then "Valentina lost her first tooth").
        var earlierTurns = request.Window.Context.Where(m => MemoryWriterPrompt.IsUser(m.Role) && !string.IsNullOrWhiteSpace(m.Content))
            .Reverse().ToList();
        var earlier = earlierTurns.Select(m => m.Content!).ToList();
        if (_operationFormat is not null)
        {
            (ops, drops, rejected) = await EnforceAsync(system, context, reply, ops, drops, stored, owner, message, earlier, activity, cancellationToken)
                .ConfigureAwait(false);
        }

        if (drops.Count > 0)
        {
            activity?.SetTag("memory.write.dropped", drops.Count);
            activity?.SetTag("memory.write.dropped_reasons", string.Join(",", drops.GroupBy(d => d.Reason).Select(g => $"{g.Key}:{g.Count()}")));
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Memory writer: dropped {Count} operation(s): {Dropped}.", drops.Count,
                    string.Join(" ; ", drops.Select(d => $"#{d.Index} {d.Reason}{(d.Text is null ? "" : ": " + d.Text)}")));
        }

        // writer-6: a replacement whose target cannot be found is written as an addition; say so instead of nothing.
        var unresolved = MemoryWriterOps.UnresolvedReplacements(ops, stored);
        if (unresolved.Count > 0)
        {
            activity?.SetTag("memory.write.replacement_unresolved", unresolved.Count);
            _logger.LogWarning(
                "Memory writer: {Count} replacement(s) name no memory of their kind shown in this call and are written as additions; the memory each meant stays live: {Ops}.",
                unresolved.Count, string.Join(" ; ", unresolved.Select(o => $"{o.Action} {o.Id} {o.Kind}: {o.Text}")));
        }
        var result = MemoryWriterOps.ToResult(ops, stored, owner, _operationFormat is null ? null : message, earlierTurns,
            _options.MemoryWriterFullNameMentions, _options.MemoryWriterGatedCandidates);
        // TRACE-2a (Store): the writer's per-fact operations and the ones it dropped, as codes and ids. Opt-in: no sink, no work.
        if (_services.GetService<IIdentityTraceSink>() is { } trace)
            TraceStore(trace, SharedScopes.WriteOwner(request.Scope), said[^1].MessageId, ops, drops, stored, now);
        if (_options.DatesFromText)
        {
            // The dates the facts' own words state, as date fields too (the words stay as written). A yearless date is
            // read against when the message was said, not when it is written: a replayed November 2025 turn saying
            // "December 3" means December 2025. One user message is the writer's turn; with several, the last one.
            result = result with { Facts = [.. result.Facts.Select(fact => AgentMemory.Core.Memory.FactDateReader.Apply(fact, saidAt))] };
        }
        if (rejected.Count > 0) result = result with { Outcomes = rejected };
        // R9-RECORD (opt-in, event-identity mode, owned writes): the free scan of the last message, for identity's
        // unresolved-mention records. No model call and nothing else changes; off, ListedMentions stays null.
        if (_options.MemoryWriterUnresolvedMentions && _operationFormat is not null && SharedScopes.WriteOwner(request.Scope) is not null)
        {
            var listed = MemoryWriterOps.ScanMentions(message, stored, owner);
            result = result with { ListedMentions = listed };
            activity?.SetTag("memory.write.listed_mentions", listed.Count);
        }
        activity?.SetTag("memory.write.operations", ops.Count);
        if (_logger.IsEnabled(LogLevel.Debug))
            _logger.LogDebug("Memory writer: shown [{Stored}]; answered [{Ops}].",
                string.Join(" ; ", stored.Select(s => $"{s.Label} {s.Text}")),
                string.Join(" ; ", ops.Select(o => $"{o.Action}{(o.Id is null ? "" : " " + o.Id)} {o.Kind}: {o.Text}")));
        _logger.LogInformation(
            "Memory writer: {Candidates} stored memories shown; {Ops} operation(s): {Facts} fact(s), {Preferences} preference(s), "
            + "{Entities} entity(ies), {Relationships} relationship(s); {Named} name a stored memory as replaced; {Confirmed} confirm one.",
            stored.Count, ops.Count, result.Facts.Count, result.Preferences.Count, result.Entities.Count, result.Relationships.Count,
            result.Facts.Count(f => f.ReplacesId is not null) + result.Preferences.Count(p => p.ReplacesId is not null)
                + result.Relationships.Count(r => r.ReplacesId is not null),
            result.ConfirmedFactIds.Count + result.ConfirmedPreferenceIds.Count);
        return result;
    }

    /// <summary>
    /// One call; an answer without JSON is asked again with twice the room, and once more at that room, then fails loudly
    /// (the harness's rule): a turn whose model gives no JSON stores nothing and is recorded as failed, never read as
    /// "nothing to keep". The third try (2026-10-10): over 3,634 turns of the Dreaming jar's store runs the first answer held
    /// no JSON 104 times and the second 10, each a model that reasoned through its whole room and answered nothing (12,000
    /// output tokens over the two): a runaway the next call rarely repeats, so one more call saves most of the lost turns.
    /// The identity writer's schema-constrained first call is retried without the schema, at the same room (ILC-31): at the
    /// same room and reasoning effort GLM-5.3-Flash answered nothing to about 1 in 30 schema calls and never to the default
    /// writer's (six recorded runs each), so the schema, not the room, is what fails; and a constrained runaway that filled
    /// its room is not cured by more. The contract still checks whatever comes back, and its correction call keeps the schema.
    /// </summary>
    private async Task<(IReadOnlyList<MemoryWriterOps.Op> Ops, IReadOnlyList<MemoryWriterOps.DroppedOp> Dropped, string Reply)> AskAsync(
        string system, string context, CancellationToken cancellationToken)
    {
        const int Attempts = 3;
        var room = _options.MemoryWriterMaxOutputTokens;
        var format = _operationFormat;
        string? reply = null;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            ChatMessage[] messages = [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, context)];
            var response = format is null
                ? await _runner.CompleteAsync(messages, room, json: false, cancellationToken).ConfigureAwait(false)
                : await _runner.CompleteAsync(messages, room, format, cancellationToken).ConfigureAwait(false);
            reply = response.Text;
            // ER-YARD-TRACE: a reply the model's output limit cut, and one with no JSON (asked again), are counted.
            if (response.FinishReason == ChatFinishReason.Length) SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.reply_cut_by_length");
            if (MemoryWriterOps.TryParse(reply, _options.MemoryWriterMaxOperations, out var ops, out var dropped))
                return (ops, dropped, reply);
            SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.reply_without_json");
            _logger.LogWarning("Memory writer: the reply held no JSON (attempt {Attempt} of {Attempts}, {Room} tokens of room).", attempt, Attempts, room);
            // The default writer doubles its room once; the identity writer's retries drop the schema and keep the room.
            if (attempt == 1)
            {
                if (format is null) room *= 2;
                format = null;
            }
        }
        throw new FormatException($"The memory writer's model gave no JSON: {(reply is null ? "" : reply[..Math.Min(160, reply.Length)])}");
    }

    /// <summary>
    /// TRACE-2a (Store): one record per operation the writer answered (add, replace, correct, confirm, with the stored id it names)
    /// and per operation dropped (its drop reason). The operation's text is not recorded: ids and codes only.
    /// </summary>
    private static void TraceStore(IIdentityTraceSink trace, string? owner, string messageId, IReadOnlyList<MemoryWriterOps.Op> ops,
        IReadOnlyList<MemoryWriterOps.DroppedOp> drops, IReadOnlyList<MemoryWriterOps.Stored> stored, DateTimeOffset now)
    {
        try
        {
            var byLabel = stored.ToDictionary(s => s.Label, StringComparer.OrdinalIgnoreCase);
            foreach (var op in ops)
            {
                var target = op.Action != "add" && op.Id is not null && byLabel.TryGetValue(op.Id, out var named) ? named : null;
                var codes = new List<string> { "kind_" + op.Kind };
                if (op.Action != "add" && op.Action != "confirm" && target is null) codes.Add("replacement_unresolved");
                if (op.Quote is not null) codes.Add(op.QuoteStart is null ? "quote_unlocated" : "quote_located");
                trace.Record(new IdentityTraceRecord
                {
                    Stage = IdentityTraceStage.Store, Component = "LlmMemoryWriter", OwnerId = owner, SourceId = messageId,
                    MentionKey = "op" + op.Index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Decision = target is null && op.Action is "replace" or "correct" ? "add" : op.Action,
                    ReasonCodes = codes, InputIds = target is null ? [] : [target.Id], TimestampUtc = now,
                });
            }
            foreach (var drop in drops)
                trace.Record(new IdentityTraceRecord
                {
                    Stage = IdentityTraceStage.Store, Component = "LlmMemoryWriter", OwnerId = owner, SourceId = messageId,
                    MentionKey = "op" + drop.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), Decision = "skip",
                    ReasonCodes = [drop.Reason.ToString(), .. drop.Kind is null ? [] : new[] { "kind_" + drop.Kind }], TimestampUtc = now,
                });
        }
        catch (Exception) { /* A trace is an observer: it never changes or fails a write. */ }
    }

    /// <summary>Locates each quote in the message (#249); an operation whose quote is not there is dropped and recorded.</summary>
    internal static (List<MemoryWriterOps.Op> Ops, List<MemoryWriterOps.DroppedOp> Drops) Locate(
        IReadOnlyList<MemoryWriterOps.Op> answered, IReadOnlyList<MemoryWriterOps.DroppedOp> dropped, string message, bool requireQuotes = false)
    {
        var ops = new List<MemoryWriterOps.Op>(answered.Count);
        var drops = new List<MemoryWriterOps.DroppedOp>(dropped);
        foreach (var op in answered)
        {
            // ILC-34: a connection with an end that holds no word names nothing. Dropped and recorded like any dropped
            // operation; never sent back for a correction, which only a new name could make.
            if (op.Action != "confirm" && MemoryWriterOps.HasEmptyConnectionEnd(op.Text))
            {
                drops.Add(new MemoryWriterOps.DroppedOp(op.Index, MemoryWriterOps.DropReason.ConnectionEndEmpty, op.Text) { Kind = op.Kind });
                continue;
            }
            // writer-4: a connection that is not "A -[RELATION]-> B" was thrown away at the end with no trace. Kept as the
            // fact it states when it is one, else dropped and recorded (and, under the identity contract, sent back).
            var shaped = op;
            if (op.Action != "confirm" && op.Kind == "relationship" && !MemoryWriterOps.IsConnection(op.Text))
            {
                if (!MemoryWriterOps.IsFactText(op.Text))
                {
                    drops.Add(new MemoryWriterOps.DroppedOp(op.Index, MemoryWriterOps.DropReason.RelationshipFormatInvalid, op.Text) { Kind = op.Kind });
                    continue;
                }
                shaped = op with { Kind = "fact" };
            }
            // WRITER-QUOTES-REQUIRED (off by default): a confirm's quote is checked when it gives one, and a write without a
            // quote is unsupported by the message.
            if (shaped.Action == "confirm")
            {
                if (requireQuotes && shaped.Quote is not null && MemoryWriterQuotes.Locate(message, shaped.Quote) is null)
                    drops.Add(new MemoryWriterOps.DroppedOp(op.Index, MemoryWriterOps.DropReason.QuoteNotFound, op.Text) { Kind = op.Kind });
                else ops.Add(shaped);
                continue;
            }
            if (shaped.Quote is null)
            {
                if (requireQuotes) drops.Add(new MemoryWriterOps.DroppedOp(op.Index, MemoryWriterOps.DropReason.QuoteMissing, op.Text) { Kind = op.Kind });
                else ops.Add(shaped);
                continue;
            }
            if (MemoryWriterQuotes.Locate(message, shaped.Quote) is { } span) ops.Add(shaped with { QuoteStart = span.Start, QuoteEnd = span.End });
            else drops.Add(new MemoryWriterOps.DroppedOp(op.Index, MemoryWriterOps.DropReason.QuoteNotFound, op.Text) { Kind = op.Kind });
        }
        return (ops, drops);
    }

    /// <summary>
    /// The event-identity contract (ILC-07): checks the reply, asks one targeted correction when something failed, and
    /// returns what is still wrong as ingestion outcomes. A correction that cannot be read or reached fixes nothing; it
    /// never costs the turn the operations that were already valid. Never a third call.
    /// </summary>
    private async Task<(List<MemoryWriterOps.Op> Ops, List<MemoryWriterOps.DroppedOp> Drops, IReadOnlyList<IngestionItemOutcome> Rejected)> EnforceAsync(
        string system, string context, string reply, List<MemoryWriterOps.Op> ops, List<MemoryWriterOps.DroppedOp> drops,
        IReadOnlyList<MemoryWriterOps.Stored> stored, string? owner, string message, IReadOnlyList<string> earlier,
        System.Diagnostics.Activity? activity, CancellationToken cancellationToken)
    {
        var persons = await PersonsAsync(ops, stored, message, earlier, cancellationToken).ConfigureAwait(false);
        var issues = MemoryWriterContract.Check(ops, drops, stored, owner, persons, message);
        if (issues.Count == 0) return (ops, [], []);
        var correctable = issues.Where(issue => !MemoryWriterContract.ReportedOnly(issue.Reason)).ToList();
        IReadOnlyList<MemoryWriterOps.Op> corrected = [];
        if (correctable.Count > 0)
        {
            activity?.SetTag("memory.write.correction_requested", correctable.Count);
            try
            {
                var response = await _runner.CompleteAsync(
                    [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, context),
                     new ChatMessage(ChatRole.Assistant, reply), new ChatMessage(ChatRole.User, MemoryWriterContract.Request(correctable))],
                    _options.MemoryWriterMaxOutputTokens, _operationFormat!, cancellationToken).ConfigureAwait(false);
                if (MemoryWriterOps.TryParse(response.Text, _options.MemoryWriterMaxOperations, out var fixes, out _))
                    corrected = Locate(fixes, [], message, _options.MemoryWriterRequireQuotes).Ops;
                else _logger.LogWarning("Memory writer: the correction reply held no JSON; {Count} problem(s) stay rejected.", correctable.Count);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Memory writer: the correction call failed; {Count} problem(s) stay rejected.", correctable.Count);
            }
        }
        var (merged, unfixed) = MemoryWriterContract.Merge(ops, issues, corrected, stored, _options.MemoryWriterMaxOperations, message);
        if (unfixed.Count > 0)
        {
            activity?.SetTag("memory.write.rejected", unfixed.Count);
            _logger.LogWarning("Memory writer: {Count} problem(s) remain after one correction: {Problems}.", unfixed.Count,
                string.Join(" ; ", unfixed.Select(issue => $"#{issue.Index} {issue.Reason}{(issue.Text is null ? "" : ": " + issue.Text)}")));
        }
        return (merged, [], [.. unfixed.Select(MemoryWriterContract.Outcome)]);
    }

    /// <summary>
    /// IDENTITY-PERSON-REF-GUARD: what the stored people a reply refers to, or names by a short form, are known as, read as
    /// identity's relation guard reads a candidate (<see cref="AgentMemory.Core.Resolution.IdentityRelationCue"/>): their
    /// description, subtype and aliases, the shown facts that say what they are, and the message they were first said in.
    /// One message read for each such person; none when the reply names no stored person.
    /// </summary>
    private async Task<MemoryWriterContract.Persons> PersonsAsync(List<MemoryWriterOps.Op> ops, IReadOnlyList<MemoryWriterOps.Stored> stored,
        string message, IReadOnlyList<string> earlier, CancellationToken cancellationToken)
    {
        var known = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        var read = MemoryWriterContract.PersonsToRead(ops, stored, message);
        if (read.Count == 0) return new(message, earlier, known);
        var facts = stored.Where(item => item.Triple is not null).Select(item => item.Triple!.Value).ToList();
        var messages = _services.GetService<IMessageRepository>();
        foreach (var item in read)
        {
            if (item.Entity is not { } entity) continue;
            var said = new List<string>();
            if (messages is not null && item.SourceMessageId is { } id)
            {
                try
                {
                    if (await messages.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is { Content: { Length: > 0 } content })
                        said.Add(content);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Memory writer: could not read the message {Label} was first said in; its facts alone say what it is.", item.Label);
                }
            }
            known[item.Label] = AgentMemory.Core.Resolution.IdentityRelationCue.Known(entity,
                AgentMemory.Core.Resolution.IdentityRelationCue.FromFactsAndSources(entity, facts, said));
        }
        return new(message, earlier, known);
    }

    /// <summary>
    /// The owner's name once they have said it (a stored naming fact), else null: the prompt then says "the user". Only a
    /// plain name is used (letters, spaces, apostrophes, hyphens and dots, at most 60 characters): it is said by the person
    /// and goes into the system prompt.
    /// </summary>
    private async Task<string?> OwnerNameAsync(MemoryScope scope, CancellationToken cancellationToken)
    {
        if (SharedScopes.WriteOwner(scope) is null) return null;
        try
        {
            var facts = _services.GetRequiredService<IFactRepository>();
            var name = await facts.FindLatestObjectAsync(MemoryUserNames.SelfWords, MemoryUserNames.NamingPredicates,
                scope, cancellationToken).ConfigureAwait(false);
            return MemoryWriterPrompt.PlainName(name);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Memory writer: could not read the owner's name; the prompt says \"the user\".");
            return null;
        }
    }

    /// <summary>
    /// The stored memories the writer sees, as the harness chose them (storage_round2.World.candidates): the people and
    /// things the turn names; the live memories that mention them (connections first, then facts, then preferences, oldest
    /// first: the store's order); then the most similar by meaning (<see cref="LlmExtractionOptions.MemoryWriterCandidates"/>,
    /// taken before the ones already listed are removed); then the live connections of the people found by meaning; then the
    /// other memories of the people the two closest memories name, when few memories name them; at most that many plus six in
    /// all.
    /// </summary>
    /// <summary>How many memories a name from the closest memories may lead to before it counts as too common to follow.</summary>
    private const int AroundPerName = 6;

    /// <param name="conversation">
    /// Event-identity mode only (else null): the window's earlier turns, read for the full name of a person the last message
    /// calls by a short form (step 1b).
    /// </param>
    private async Task<IReadOnlyList<MemoryWriterOps.Stored>> StoredAsync(
        string text, string? owner, MemoryScope scope, DateTimeOffset now, CancellationToken cancellationToken,
        IReadOnlyList<string>? conversation = null)
    {
        var facts = _services.GetRequiredService<IFactRepository>();
        var preferences = _services.GetRequiredService<IPreferenceRepository>();
        var entities = _services.GetRequiredService<IEntityRepository>();
        var relationships = _services.GetRequiredService<IRelationshipRepository>();
        var embeddings = _services.GetRequiredService<IEmbeddingOrchestrator>();
        var limit = Math.Max(1, _options.MemoryWriterCandidates);
        bool Live(Fact f) => f.InvalidatedAtUtc is null && (f.ValidUntil is null || f.ValidUntil > now);
        // IDENTITY-NICKNAME-SPLIT: in event-identity mode an entity is shown with the other names it is called by.
        var alsoCalled = conversation is not null;
        // IDENTITY-CONFIRMED-ALIAS: a person found by a name identity has seen them under is shown with that name too.
        var seenAs = new Dictionary<string, string>(StringComparer.Ordinal);
        MemoryWriterOps.Stored OfEntity(Entity e) => seenAs.TryGetValue(e.EntityId, out var seen)
            ? MemoryWriterOps.Stored.Of(e with { Aliases = [.. e.Aliases, seen] }, alsoCalled)
            : MemoryWriterOps.Stored.Of(e, alsoCalled);

        // 1. The people and things the turn names, found by their stored names (merged and closed ones left out).
        var named = new List<Entity>();
        var unknown = new List<string>();
        foreach (var name in MemoryWriterPrompt.Names(text))
            if (await entities.FindLiveByNameAsync(name, type: null, scope, cancellationToken).ConfigureAwait(false) is { } entity)
            {
                if (named.All(e => e.EntityId != entity.EntityId)) named.Add(entity);
            }
            else unknown.Add(name);

        // 1a. IDENTITY-CONFIRMED-ALIAS (event-identity mode): a name the store does not know may be one identity has seen a
        // person under: the short form a confirmed reference gave them ("Vale" for Valentina Ríos, the fourth paid check's
        // statement 53), kept on the person, not as an alias identity matches on. At most three people a name.
        if (alsoCalled && unknown.Count > 0)
            foreach (var name in unknown.ToList())
            {
                var seen = await entities.FindLiveBySeenNameAsync(name, scope, 3, cancellationToken).ConfigureAwait(false);
                foreach (var entity in seen.Where(e => named.All(n => n.EntityId != e.EntityId)))
                {
                    named.Add(entity);
                    seenAs[entity.EntityId] = name;
                }
                if (seen.Count > 0) unknown.Remove(name);
            }

        // 1b. IDENTITY-NICKNAME-SPLIT (event-identity mode): a name the store does not know ("Bea") may be a short form of a
        // person the conversation named in full a few turns before ("Beatriz Molina"). In two of six tier 2 runs that person
        // was not shown when the nickname first came, so the writer had no label to refer to. The conversation's names the
        // unknown one is a short form of are looked up too, at most four: a turn whose names are all known reads nothing more.
        if (conversation is { Count: > 0 } && unknown.Count > 0)
        {
            var fullNames = MemoryWriterPrompt.Names(string.Join("\n", conversation))
                .Where(full => unknown.Any(name => MemoryWriterContract.IsShortFormOf(name, full))).Take(4).ToList();
            foreach (var full in fullNames)
                if (await entities.FindLiveByNameAsync(full, type: null, scope, cancellationToken).ConfigureAwait(false) is { } entity
                    && named.All(e => e.EntityId != entity.EntityId))
                    named.Add(entity);
        }

        // 1c. WRITER-VIEW (MemoryWriterNamesakeView, opt-in): a one-word name no stored person has exactly may be the first
        // name of two or more stored people ("Keith" for Keith Teahan and Keith Tierney). Name lookup finds none of them, so
        // the writer saw whichever one similarity brought and wrote that one's full name (v21s storage cases, 31 Dec). Every
        // such live person is shown, at most four, so the contract's rule for a first name STORED also gives someone else
        // applies. A first name only one stored person has shows nobody here: it may be someone new who shares it.
        if (_options.MemoryWriterNamesakeView)
            _logger.LogDebug("Memory writer: namesake view, names with no stored person: [{Unknown}].", string.Join(", ", unknown));
        // A word of a longer name the message says ("Saoirse" of "Saoirse Dunne") is not a bare first name: name lookup has
        // the full name, and the view would show the other Saoirse beside it (WRITER-VIEW's dry check 3).
        var wordsOfFullNames = _options.MemoryWriterNamesakeView
            ? MemoryWriterPrompt.Names(text).Where(n => n.Contains(' ', StringComparison.Ordinal))
                .SelectMany(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        if (_options.MemoryWriterNamesakeView && unknown.Count > 0)
            foreach (var name in unknown.Where(n => !n.Contains(' ', StringComparison.Ordinal) && !wordsOfFullNames.Contains(n)).ToList())
            {
                var fitting = await entities.FindFittingAsync(name, [name.ToLowerInvariant()], ["PERSON"], null, scope, 8,
                    cancellationToken).ConfigureAwait(false);
                var sharing = fitting
                    .Where(e => e.Name.Contains(' ', StringComparison.Ordinal)
                        && string.Equals(e.Name.Split(' ', 2)[0], name, StringComparison.OrdinalIgnoreCase))
                    .DistinctBy(e => e.EntityId).Take(4).ToList();
                _logger.LogDebug("Memory writer: namesake view for '{Name}': {Fitting} fitting, {Sharing} with that first name.",
                    name, fitting.Count, sharing.Count);
                if (sharing.Count < 2) continue;
                foreach (var entity in sharing.Where(e => named.All(n => n.EntityId != e.EntityId))) named.Add(entity);
                unknown.Remove(name);
            }

        // 2. The live memories that mention them, by their full names.
        var byName = new List<MemoryWriterOps.Stored>();
        if (named.Count > 0)
        {
            var names = named.Select(e => e.Name).ToList();
            var around = await relationships.GetLiveAroundAsync(
                [.. named.Select(e => e.EntityId)], names, limit * 4, now, scope, cancellationToken).ConfigureAwait(false);
            byName.AddRange(around.OrderBy(r => r.Relationship.CreatedAtUtc).Select(MemoryWriterOps.Stored.Of));
            byName.AddRange((await facts.FindMentioningAsync(names, scope, limit * 4, cancellationToken).ConfigureAwait(false))
                .Where(Live).Select(MemoryWriterOps.Stored.Of));
            byName.AddRange((await preferences.FindMentioningAsync(names, scope, limit * 4, cancellationToken).ConfigureAwait(false))
                .Where(p => p.InvalidatedAtUtc is null).Select(MemoryWriterOps.Stored.Of));
        }

        // 3. The most similar by meaning, across facts, preferences and entities: the top ones, then merged with the above.
        var vector = await embeddings.EmbedAsync(text, cancellationToken).ConfigureAwait(false);
        var similar = new List<(double Score, MemoryWriterOps.Stored Item)>();
        foreach (var (fact, score) in await facts.SearchByVectorAsync(vector, ValidTimeMode.Current, limit * 2, 0.0, scope, cancellationToken).ConfigureAwait(false))
            if (Live(fact)) similar.Add((score, MemoryWriterOps.Stored.Of(fact)));
        foreach (var (preference, score) in await preferences.SearchByVectorAsync(vector, limit * 2, 0.0, scope, cancellationToken).ConfigureAwait(false))
            if (preference.InvalidatedAtUtc is null) similar.Add((score, MemoryWriterOps.Stored.Of(preference)));
        foreach (var (entity, score) in await entities.SearchByVectorAsync(vector, limit, 0.0, scope, cancellationToken).ConfigureAwait(false))
            similar.Add((score, OfEntity(entity)));
        // R9-DETERMINISTIC-ORDER: equal scores are ordered by kind and text, never by a made-up id.
        var byMeaning = similar.OrderByDescending(s => s.Score).ThenBy(s => s.Item.Letter).ThenBy(s => s.Item.Text, StringComparer.Ordinal).Select(s => s.Item).DistinctBy(item => item.Id).Take(limit).ToList();

        // 4. The live connections of the people found by meaning, not by their exact name ("Simone and I got married" finds
        // "Simone Gagné"): without them a wedding could not end "Owen -[ENGAGED_TO]-> Simone Gagné" (the scenario suite, H6).
        var foundByMeaning = byMeaning.Where(item => item.Letter == 'E' && named.All(e => e.EntityId != item.Id)).Select(item => item.Id).ToList();
        var theirs = new List<MemoryWriterOps.Stored>();
        if (foundByMeaning.Count > 0)
            theirs.AddRange((await relationships.GetLiveAroundAsync(foundByMeaning, [], 6, now, scope, cancellationToken).ConfigureAwait(false))
                .OrderBy(r => r.Relationship.CreatedAtUtc).Select(MemoryWriterOps.Stored.Of));

        // 5. The other memories of the people the two closest memories name: "We're married!" resembles the wedding plan
        // ("Owen and Simone's wedding"), not "Owen Hnatiuk is engaged to Simone Gagné", which it ends (the suite's H3: the
        // engagement was never shown, so never replaced). Each name is looked up alone and kept only when few memories mention
        // it: a name most of them carry (the person themself) says nothing about this turn.
        var nearby = new List<MemoryWriterOps.Stored>();
        var said = MemoryWriterPrompt.Names(text);
        var theirNames = byMeaning.Where(item => item.Letter == 'F').Take(2)
            .SelectMany(item => MemoryWriterPrompt.Names(item.Text))
            .Where(n => !said.Contains(n, StringComparer.OrdinalIgnoreCase) && !named.Any(e => e.Name.Contains(n, StringComparison.OrdinalIgnoreCase))
                        && (owner is null || !owner.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4).ToList();
        foreach (var name in theirNames)
        {
            var mentioning = (await facts.FindMentioningAsync([name], scope, AroundPerName + 1, cancellationToken).ConfigureAwait(false)).Where(Live).ToList();
            if (mentioning.Count <= AroundPerName) nearby.AddRange(mentioning.Select(MemoryWriterOps.Stored.Of));
        }

        var shown = MemoryWriterOps.Stored.Number(
            [.. named.Select(OfEntity).Concat(byName).Concat(byMeaning).Concat(theirs).Concat(nearby)
                .DistinctBy(item => item.Id).Take(limit + 6)]);
        return alsoCalled ? await WithFirstSaidAsync(shown, cancellationToken).ConfigureAwait(false) : shown;
    }

    /// <summary>
    /// IDENTITY-WRITER-COVERAGE: stored entities shown under the same name and type carry the words each was first said
    /// in, so the writer can tell them apart. One message read for each such entity, none when every name shown is unique.
    /// </summary>
    private async Task<IReadOnlyList<MemoryWriterOps.Stored>> WithFirstSaidAsync(IReadOnlyList<MemoryWriterOps.Stored> shown,
        CancellationToken cancellationToken)
    {
        // IDENTITY-HARD-CASES A1: by name, whatever the type (whos-who-v2 run 1: a bid stored as an event and a project as a
        // thing, both "Lighthouse", were shown without their first words, and the writer picked the wrong one).
        var repeated = shown.Where(item => item.Letter == 'E' && item.SourceMessageId is not null)
            .GroupBy(item => MemoryWriterContract.Canonical(MemoryWriterContract.EntityName(item.Text)), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group).ToList();
        if (repeated.Count == 0 || _services.GetService<IMessageRepository>() is not { } messages) return shown;
        var firstSaid = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in repeated)
            if (await messages.GetByIdAsync(item.SourceMessageId!, cancellationToken).ConfigureAwait(false) is { Content: { Length: > 0 } content })
                firstSaid[item.Id] = OneLine(content, 160);
        return [.. shown.Select(item => firstSaid.TryGetValue(item.Id, out var words) ? item with { FirstSaid = words } : item)];
    }

    private static string OneLine(string text, int max)
    {
        var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= max ? line : line[..(max - 1)] + "…";
    }
}

/// <summary>The writer's prompt: storage round 3's form F plus the documented retention and transition rules.</summary>
internal static class MemoryWriterPrompt
{
    private const string Rules =
        """
        What the assistant keeps (the labellers' rules):
        - A message stores what it tells: a fact, plan, event, preference, person or connection about {p} or {p}'s world.
        - A change names the stored memory it replaces; a correction names the stored memory that was wrong.
        - A new event ends what it changes, and that is a change too: a move ends where they lived, a death ends where and
          how the person lived, a birth ends an expecting, a wedding ends an engagement, a breakup ends a relationship, a
          new job or a retirement ends the old job. Only the person's own event ends their state: someone else's wedding or
          move ends nothing of theirs. Replace the stored memory it ends (a fact or a connection), even when the message
          names the person by a role (mum, my sister) and the stored memory names them by name. When one event ends more
          than one stored memory (the wedding plan and the engagement), write one replace for each. The replacing memory
          says what is true now, in the words of the one it replaces with the new value: when Anna moves to Madrid,
          "Anna | lives in | Lisbon" is replaced by "Anna | lives in | Madrid"; the move itself, with its date, can be a
          separate add.
        - A plan or a state true only for a day or a short while (tonight's plan, today's ailment or mood, this weekend's
          stay) is stored with "until": the last date it holds. Something that happened (the dog stole the butter this
          morning, she asked me to braid her hair today) stays true: store it with its date, never with "until".
        - A question stores nothing, unless it also tells something ("I'm off to Seville on the 13th, what should I pack?" stores
          the trip and its date).
        - Separate a personal aspiration from its emotional wording. Wanting to contribute or make an impact in a named
          activity is a goal even without a date, concrete steps or a promise. Keep it as a wish, aim or value, not as
          an activity already started or a firm commitment. A stored taste does not already cover a new goal.
        - Small talk, thanks, greetings, a passing mood or reaction, the request itself and general knowledge store nothing.
          Praise or excitement alone is not a personal goal. Earlier assistant suggestions alone are not the person's
          intentions; keep only what the last user message actually says about their wishes, plans, values or facts.
        - What is already stored is not stored again, in any words: when the last message says it again and adds nothing,
          confirm it. When it says it again with anything more (a reason, a goal, a detail, a number, a name, a date),
          replace the stored memory with the fuller one.
        - A question or a request often tells something in passing: a plan ("what should I bring when I visit my cousin in Porto
          next month?"), someone's wish or need ("my neighbour wants to borrow the ladder, is it still in the shed?"), an
          appointment, a change. Keep that part as a memory; never the question or the request itself.
        """;

    private const string Writer =
        """
        You write {p}'s long-term memory of one kind: {kind_name} = {what}.
        Look only at {p}'s LAST message; earlier turns are context. {rules}
        Operations:
        - add: something new that is not stored yet (check the STORED list); "until": "YYYY-MM-DD" when it holds only until then;
        - replace: the new value changes a stored memory that stops being true now (moved, new job, quit, changed plans): give its id;
        - correct: a stored memory was wrong all along: give its id;
        - confirm: the last message says again what a stored memory already says, adding nothing: give its id (it is not
          stored again; it counts as said again).
        Every operation quotes the exact words of the last message it rests on. One memory per thing told; at most {max_ops}.
        Format of "text": {fmt}. For kind person, set "kind" to "entity" or "relationship" on each operation.
        Answer with JSON only: {"ops": [{"op": "add", "kind": "{kind_default}", "text": "...", "quote": "..."},
        {"op": "replace", "id": "F12", "kind": "{kind_default}", "text": "...", "quote": "..."},
        {"op": "confirm", "id": "P3", "quote": "..."}]} or {"ops": []}.
        """;

    private const string EventEntityWhat =
        "someone or something named in the message (a person, pet, place, organisation, group, brand, product, vehicle, book, "
        + "film, document, project or event), or a connection explicitly stated in the message; do not infer connections. "
        + "Emit a current EVENT observation with each new fact about its date, place or participation, even for an already stored event. "
        + "A person's own event participation is still a fact about that event. Other already stored entity mentions need no duplicate.";

    private const string EventEntityFormat =
        "an entity as \"Name (PERSON|PLACE|ORGANIZATION|THING|EVENT)\"; a connection as \"Name -[RELATION]-> Name\"";

    private const string EventFactFormat =
        "\"subject | predicate | object\"; use the exact named event as subject for its date, location or participation "
        + "requirement/permission, including first-person statements about attending or running it. "
        + "For other facts about {p}, use {s} as subject. Keep stated names, dates and negation.";

    internal const string EventIdentityInstructions = """

        Explicit event references:
        - A named event is an entity operation with kind "entity" and text "Exact event name (EVENT)".
        - Whenever you add facts about a named event, also emit its EVENT observation, even if a stored entity has that name.
          This records the current mention; it does not assert that two observations are the same identity.
        - Put explicitly stated date, place and participation requirements in separate atomic facts whose subject is the
          exact event name. Use shapes such as "<event name> | is scheduled for | <stated date>",
          "<event name> | takes place at | <stated location>", and
          "<event name> | participation | <stated requirement or permission>". Replace the placeholders only with supported
          words from the message; never output the placeholders or invent a date, location or presence requirement.
        - Keep the owner's involvement separately, for example "user | leads | <event name>". Do not bury the only event
          reference inside a longer object sentence. Keep date words in the dated fact; do not copy that date onto place
          or presence facts unless the current statement explicitly dates them too.
        - Use an existing event name only when the current statement and visible context unambiguously refer to it.
          Similar names, dates, shared people or places alone never establish identity. If the reference is ambiguous,
          preserve the stated words and uncertainty rather than inventing a connection or transferring another event's facts.
        - Event date, location and participation facts are the explicit exception to the general owner-subject and
          already-stored-mention rules. Before returning JSON, check that each such new fact has its current EVENT
          observation and the event as subject. A first-person attendance requirement/permission is an event participation
          fact; keep the participant and any negation in its object. Do not replace it solely with a user-subject sentence.
          If context cannot resolve the event reference unambiguously, preserve uncertainty instead of guessing a link.
        - Every emitted item must remain supported by the current message. Keep its source quote rules and operation cap.

        Named things:
        - A thing the last message names by a name or a title is also an entity, even when it appears only
          inside a fact or a preference. Add its entity beside the fact or preference that names it: a city, region,
          country or venue is PLACE; a company, brand, team or group is ORGANIZATION; a product, device, vehicle, book,
          film, album, document, report or project is THING.
        - A role or a common noun alone ("the dentist", "the office", "the meeting") is not a name and gets no entity of its
          own. People and pets keep the rules above.
        - A common noun anchored to an owner or a name is a thing of its own: someone's particular thing ("my laptop", "Ana's
          flat", "Joe's bike", "Dad's chess club") or one a proper name pins down ("the house on Elm Street", "the cabin
          in Tahoe"). Add its entity named with its anchor, the speaker's own with the same subject the facts use for the
          speaker ("user's laptop"), others as the message says ("Ana's flat", "the house on Elm Street"): a home, shop or
          venue is PLACE, a group, club or team ORGANIZATION, anything else THING. Two owners' things are two entities ("my
          car" and "Dad's car"). The same noun said later without its anchor ("the car") gets no new entity.
        - A document, form, bid or application the message refers to by what it is and what it is for
          ("our bid for the bridge contract", "my sister's visa application", "the planning permit for the barn")
          is a THING of its own even with no title. Add its entity named with the words that pin it down ("user's bid
          for the bridge contract", "user's sister's visa application", "the planning permit for the barn"), beside the
          facts about it. Two owners' documents are two entities.
        - A thing or place already listed in STORED as an E item needs no new entity: its facts use the stored name. Two
          stored things of one name are shown with the words each was first said in: a qualifier that says which one is
          meant ("the one in the old town") picks that one and adds nothing new. Only a message that brings in another
          thing of a stored name ("another", "a second", "a different") adds a new entity, with "ref" null, named with the
          words that tell it apart; never store a second thing under exactly the name of a stored one.

        Stored entity references:
        - Every operation has a "ref" field; on facts, preferences and connections it is always null. An entity's "text" is
          exactly "Name (TYPE)", nothing before or after. When an entity operation is about a person, organisation, place, thing or event
          already listed in STORED as an E item, and the current statement and visible context unambiguously refer to that
          stored entity, set "ref" to its E label and use that stored entity's exact name and kind in "text". Its quote is
          the words of the last message that refer to it, even when they name it differently.
        - A person the last message calls by a short form or nickname of a stored person's name, one that starts like a
          word of that name but is not one ("Bea" for a stored "Beatriz Molina"), is that stored person when the visible
          context makes it clear. Set "ref" to their E label and write the name the message uses in "text"
          ("Bea (PERSON)"), quoting the words that hold it: the person is then also called by it, and STORED shows such
          names after "also called". Facts about them still use the stored exact name as their subject. A first name or a
          surname alone is part of the stored name, not another name: write the stored exact name.
        - A message that corrects or changes the name of a stored person, organisation or event ("it's Ms. Vidal, not
          Ortega" said of a stored "Ms. Ortega", "the firm was renamed Brightline") is about that stored entity: an entity
          "add" (never a replace) with "ref" set to its E label, the new name alone in "text" ("Ms. Vidal (PERSON)") and a
          quote of the words that say both names.
        - Otherwise set "ref" to null: for a similar name, the same date, a shared person or place alone, or when two stored
          entities could match. A first name or a short form that STORED or the conversation also gives someone else (another
          E item, or facts about another person called so) could be either: set "ref" to null. A "ref" only says which
          stored entity this mention is about; it never replaces or corrects a stored memory, and facts about that entity
          use the same exact name as their subject.
        """;

    private static readonly (string Kind, string What, string Format)[] Kinds =
    [
        ("fact", "a fact, plan, event, change or correction about {p} or {p}'s world (people, pets, places, work, health, money, "
                 + "plans with their dates)",
         "\"subject | predicate | object\", with {s} as the subject when it is about {p}; keep dates and names as said "
         + "(e.g. \"{s} | is travelling to | Seville on 13 October\")"),
        ("preference", "a lasting taste, like, dislike, habit, or a way {p} wants to be answered",
         "one short sentence (e.g. \"Prefers short answers with bullet points\")"),
        ("person", "someone or something newly named in {p}'s world (a person, pet, place, organisation or thing), and a connection "
                   + "ONLY when the message states how two are related (sister of, works with, owns); never infer a connection from "
                   + "context, and a mere mention of someone already stored needs nothing",
         "an entity as \"Name (PERSON|PLACE|ORGANIZATION|THING)\"; a connection as \"Name -[RELATION]-> Name\""),
    ];

    /// <summary>The system prompt for an owner known by <paramref name="owner"/> (null: "the user", stored as "user").</summary>
    internal static string System(string? owner, int maxOperations, bool eventIdentities = false)
    {
        var p = owner ?? "the user";
        var s = owner ?? "user";
        string Fill(string template) => template.Replace("{p}", p, StringComparison.Ordinal).Replace("{s}", s, StringComparison.Ordinal);
        var what = "\n" + string.Join("\n", Kinds.Select(k => $"- {k.Kind}: {Fill(eventIdentities && k.Kind == "person" ? EventEntityWhat : k.What)}"));
        var formats = string.Join("; ", Kinds.Select(k => $"{k.Kind}: {Fill(eventIdentities && k.Kind == "fact" ? EventFactFormat : eventIdentities && k.Kind == "person" ? EventEntityFormat : k.Format)}"));
        // "\n" whatever line endings this file was checked out with: the measured prompt's.
        return Writer.ReplaceLineEndings("\n")
            .Replace("{kind_name}", "every kind", StringComparison.Ordinal)
            .Replace("{what}", what, StringComparison.Ordinal)
            .Replace("{rules}", Fill(Rules.ReplaceLineEndings("\n")), StringComparison.Ordinal)
            .Replace("{max_ops}", maxOperations.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{fmt}", formats, StringComparison.Ordinal)
            .Replace("{kind_default}", "fact", StringComparison.Ordinal)
            .Replace("{p}", p, StringComparison.Ordinal)
            + "\nSet \"kind\" on every operation to fact, preference, entity or relationship.";
    }

    /// <summary>
    /// TODAY, the conversation and the stored memories with their ids. The conversation is the context turns (the person's
    /// and the assistant's), then the person's last message; the assistant's reply in the same window is not shown: what
    /// the assistant says is not written (the measured form never saw a reply after the last message).
    /// </summary>
    internal static string Context(DateTimeOffset now, ExtractionWindow window, string? owner, IReadOnlyList<MemoryWriterOps.Stored> stored)
    {
        var speaker = owner ?? "User";
        var lines = new List<string>();
        foreach (var m in window.Context)
            lines.Add($"{(IsUser(m.Role) ? speaker : "Assistant")}: {m.Content}");
        foreach (var m in window.Targets.Where(m => IsUser(m.Role)))
            lines.Add($"{speaker} (LAST MESSAGE): {m.Content}");
        var list = stored.Count == 0 ? "(nothing)" : string.Join("\n", stored.Select(item =>
            $"{item.Label}: {item.Text}{(item.AlsoCalled is null ? "" : ", also called " + item.AlsoCalled)}"
            + (item.FirstSaid is null ? "" : $", first said in \"{item.FirstSaid}\"")));
        return $"TODAY: {Today(now)}\n\nCONVERSATION:\n{string.Join("\n", lines)}\n\nSTORED (live, most relevant):\n{list}";
    }

    /// <summary>"Thursday 14 January 2027", as the harness wrote today.</summary>
    internal static string Today(DateTimeOffset now) =>
        $"{now.ToString("dddd", CultureInfo.InvariantCulture)} {now.Day} {now.ToString("MMMM", CultureInfo.InvariantCulture)} {now.Year}";

    /// <summary>Candidate names in a message: runs of capitalised words, each run and each of its words, without a possessive.</summary>
    internal static IReadOnlyList<string> Names(string text)
    {
        var names = new List<string>();
        foreach (Match run in Regex.Matches(text, @"\b\p{Lu}[\p{L}\-]+(?:'s)?(?:\s+\p{Lu}[\p{L}\-]+(?:'s)?)*"))
        {
            var clean = Regex.Replace(run.Value, @"'s\b", "");
            names.Add(clean);
            var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1) names.AddRange(words);
        }
        return [.. names.Where(n => n.Length > 2).Distinct(StringComparer.OrdinalIgnoreCase).Take(12)];
    }

    /// <summary>
    /// A stated name fit for the system prompt: at most four words and 40 characters, of letters, apostrophes, hyphens and
    /// dots ("Anne-Marie O'Neill", "Jean de la Fontaine"); anything else (a sentence, an instruction) is not a name: null.
    /// The rule is <see cref="MemoryUserNames.PlainName"/>, which recall reads the owner's name by too.
    /// </summary>
    internal static string? PlainName(string? name) => MemoryUserNames.PlainName(name);

    internal static bool IsUser(string? role) => string.Equals(role, "user", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The writer's operations: read from the model's JSON as the harness cleaned them, then made into memory items.</summary>
internal static class MemoryWriterOps
{
    /// <summary>One operation: add, replace, correct or confirm; its kind, text and (for all but add) the stored id it names.</summary>
    internal sealed record Op(string Action, string Kind, string Text, string? Id, string? Until = null)
    {
        /// <summary>The words of the message the operation says it rests on (#249), as the model gave them.</summary>
        public string? Quote { get; init; }

        /// <summary>Where <see cref="Quote"/> stands in the message once located: start (inclusive) and end (exclusive).</summary>
        public int? QuoteStart { get; init; }

        /// <inheritdoc cref="QuoteStart"/>
        public int? QuoteEnd { get; init; }

        /// <summary>The operation's position in the reply's "ops" list, from 0.</summary>
        public int Index { get; init; }

        /// <summary>
        /// The label of a stored entity the writer was shown (E2) that an entity operation says it is about, as the model
        /// gave it. Read only in event-identity mode, and kept only after it is checked against the labels shown.
        /// </summary>
        public string? Ref { get; init; }

        /// <summary>
        /// ER-REFUSE-TO-ASK: the label of a <see cref="Ref"/> the contract turned away because the entity's text does not use
        /// the stored name (<see cref="DropReason.ReferenceNameMismatch"/>), kept only to be offered to identity, never as a
        /// reference (<see cref="ExtractedEntityReference.Offered"/>). Null for every other operation.
        /// </summary>
        public string? OfferedRef { get; init; }
    }

    /// <summary>Why an operation in a reply was not kept (#250).</summary>
    internal enum DropReason
    {
        /// <summary>An entry of "ops" that is not a JSON object.</summary>
        NotAnObject,

        /// <summary>No "op", or one that is not add, replace, correct or confirm.</summary>
        UnknownAction,

        /// <summary>An add, replace or correct without "text".</summary>
        MissingText,

        /// <summary>A confirm without "id".</summary>
        MissingId,

        /// <summary>An entry past the most operations a reply may hold.</summary>
        OverLimit,

        /// <summary>A quote the message does not contain (#249).</summary>
        QuoteNotFound,

        /// <summary>A "ref" that is not the label of a stored entity shown in this call, or on an operation other than an entity add (the entity is kept without it).</summary>
        ReferenceInvalid,

        /// <summary>A "ref" on an operation with no located quote to rest on (the entity is kept without it).</summary>
        ReferenceWithoutQuote,

        /// <summary>A "ref" whose operation names the entity differently from the stored entity it refers to (the entity is kept without it).</summary>
        ReferenceNameMismatch,

        /// <summary>A fact about a named event with no entity operation observing that event in the same reply.</summary>
        EventObservationMissing,

        /// <summary>An entity whose text is not exactly "Name (TYPE)" (a fact, a list or JSON debris): never coerced into an OBJECT.</summary>
        EntityFormatInvalid,

        /// <summary>A fact, preference or connection whose text holds a line break, a code fence or embedded operation JSON.</summary>
        TextFormatInvalid,

        /// <summary>A connection with an end that holds no word ("Ana -[LIKES]-> ..."): it names nothing.</summary>
        ConnectionEndEmpty,

        /// <summary>An add, replace or correct with no quote of the message, when quotes are required (WRITER-QUOTES-REQUIRED).</summary>
        QuoteMissing,

        /// <summary>
        /// A connection not stated as "A -[RELATION]-> B" and not a fact either (RVW-REST-WRITER, writer-4): it cannot be
        /// stored as one. A fact-shaped one ("Ana | sister of | user") is kept as the fact it states.
        /// </summary>
        RelationshipFormatInvalid,

        /// <summary>
        /// An entity add without "ref" named and typed exactly as a shown stored entity that is not an event
        /// (IDENTITY-WRITER-COVERAGE): the same thing needs its ref, a different one a name that tells it apart. Asked
        /// once; when neither comes, the entity is kept as written.
        /// </summary>
        StoredNameRepeated,

        /// <summary>
        /// IDENTITY-PERSON-REF-GUARD: a person reference whose message, or the latest earlier turn naming the person, gives
        /// a relation the stored person is not known by while they are known by another ("my niece Valentina" against the
        /// stored designer). Refused before anything is stored: the entity, and every fact, preference and connection of the
        /// reply that named the stored person, keep the message's own name. Reported, never sent for a correction.
        /// </summary>
        ReferenceRelationConflict,

        /// <summary>
        /// IDENTITY-PERSON-REF-GUARD: a new person, without "ref", named by a short form of a shown stored person's name or by
        /// a name the stored person is already also called ("Vale" with "Valentina Ríos" shown). Asked once: the same person
        /// takes the ref; someone else keeps the name without one.
        /// </summary>
        StoredPersonShortForm,
    }

    /// <summary>An operation the writer did not keep, where it was in the reply, why, and its text when it had one.</summary>
    internal sealed record DroppedOp(int Index, DropReason Reason, string? Text)
    {
        /// <summary>The kind the operation said it was (fact, preference, entity, relationship), when it said one.</summary>
        public string? Kind { get; init; }
    }

    /// <summary>A stored memory shown to the writer: its short label (F3, P1, E2, R4), its text, and what it really is.</summary>
    internal sealed record Stored(string Id, char Letter, string Text)
    {
        public string Label { get; init; } = "";

        /// <summary>
        /// IDENTITY-NICKNAME-SPLIT: the other names a stored entity is called by (its aliases), shown after its text as
        /// ", also called ..."; display only, never parsed. Set in event-identity mode only: the default writer is shown
        /// what it was measured with.
        /// </summary>
        public string? AlsoCalled { get; init; }

        /// <summary>
        /// IDENTITY-WRITER-COVERAGE: the words a stored entity was first said in, shown after its text as ", first said in
        /// ..." only when another shown entity has the same name and type, so the writer can tell them apart (ikb-cover-1
        /// statement 22: two "Café Tortoni (LOCATION)" lines, and a third was added). Event-identity mode only.
        /// </summary>
        public string? FirstSaid { get; init; }

        /// <summary>The entity's first source message, which <see cref="FirstSaid"/> quotes; data, never shown.</summary>
        public string? SourceMessageId { get; init; }

        /// <summary>
        /// IDENTITY-PERSON-REF-GUARD: the stored entity itself (its description, subtype and aliases), read for what it is
        /// known as when a reply refers to it; data, never shown.
        /// </summary>
        public Entity? Entity { get; init; }

        /// <summary>A stored fact's subject, predicate and object, read for what the people it names are known as; data, never shown.</summary>
        public (string? Subject, string? Predicate, string? Object)? Triple { get; init; }

        internal static Stored Of(Fact f) => new(f.FactId, 'F', $"{f.Subject} | {f.Predicate} | {f.Object}" + Validity(f))
        { Triple = (f.Subject, f.Predicate, f.Object) };
        internal static Stored Of(Preference p) => new(p.PreferenceId, 'P', p.PreferenceText);
        internal static Stored Of(Entity e) => new(e.EntityId, 'E', $"{e.Name} ({e.Type})") { SourceMessageId = e.SourceMessageIds.FirstOrDefault(), Entity = e };

        /// <summary><see cref="Of(Entity)"/> with up to three of its aliases that are plain names (they reach the prompt).</summary>
        internal static Stored Of(Entity e, bool alsoCalled)
        {
            var names = alsoCalled
                ? e.Aliases.Select(MemoryWriterPrompt.PlainName).OfType<string>()
                    .Where(a => !string.Equals(a, e.Name, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(3).ToList()
                : [];
            return Of(e) with { AlsoCalled = names.Count == 0 ? null : string.Join(", ", names) };
        }
        internal static Stored Of(RecalledRelationship r) =>
            new(r.Relationship.RelationshipId, 'R', $"{r.SourceName} -[{r.Relationship.RelationshipType}]-> {r.TargetName}");

        /// <summary>Labels in the order shown, numbered per kind as the harness's ids were (F1, F2, ... P1, ...).</summary>
        internal static IReadOnlyList<Stored> Number(IReadOnlyList<Stored> items)
        {
            var counts = new Dictionary<char, int>();
            return [.. items.Select(item =>
            {
                counts[item.Letter] = counts.GetValueOrDefault(item.Letter) + 1;
                return item with { Label = $"{item.Letter}{counts[item.Letter]}" };
            })];
        }

        private static string Validity(Fact f) =>
            (f.ValidFrom is { } from ? $"  [valid from {from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}]" : "")
            + (f.ValidUntil is { } until ? $"  [valid until {until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}]" : "");
    }

    private static readonly string[] Actions = ["add", "replace", "correct", "confirm"];
    private static readonly string[] ItemKinds = ["fact", "preference", "entity", "relationship"];

    /// <summary>
    /// The operations in a reply, or false when it holds no JSON object. As the harness (ask_json, then keep and clean): any
    /// JSON object is an answer, and its "ops" list, when there is one, holds the operations; the first
    /// <paramref name="max"/> entries are read, and those that are not an add, replace or correct with a text, or a confirm with
    /// an id, are dropped.
    /// </summary>
    internal static bool TryParse(string? reply, int max, out IReadOnlyList<Op> ops) => TryParse(reply, max, out ops, out _);

    /// <summary>
    /// RVW-REST-WRITER (the review's writer-1): the entries of an answer, or null for a reply that is not one. The answer is
    /// {"ops": [...]}; a model also answers with a bare list, "Ops" or "operations", or one op object, and those are read as
    /// what they are. "{}" is an empty answer. Any other shape is not an answer (null), so the writer asks again and can
    /// fall back; before, it read as a successful empty answer and the turn was lost with no retry, log or outcome.
    /// </summary>
    private static IEnumerable<JsonElement>? Entries(JsonElement root)
    {
        // A bare list is the answer when it holds ops (objects); a list of anything else is not one.
        if (root.ValueKind == JsonValueKind.Array)
            return root.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object) ? root.EnumerateArray().ToList() : null;
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in root.EnumerateObject())
            if (property.Name.Equals("ops", StringComparison.OrdinalIgnoreCase) || property.Name.Equals("operations", StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.Array ? property.Value.EnumerateArray().ToList() : null;
        if (root.TryGetProperty("op", out _)) return [root];
        return root.EnumerateObject().Any() ? null : [];
    }

    /// <summary>
    /// As <see cref="TryParse(string?, int, out IReadOnlyList{Op})"/>, with the entries it did not keep and why (#250): a
    /// reply whose facts are real but mis-shaped no longer loses them without a trace.
    /// </summary>
    internal static bool TryParse(string? reply, int max, out IReadOnlyList<Op> ops, out IReadOnlyList<DroppedOp> dropped)
    {
        ops = [];
        dropped = [];
        var json = LlmExtractionRunner.ExtractJson(reply, firstContainer: true);
        if (json is null) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (Entries(doc.RootElement) is not { } entries) return false;
            var kept = new List<Op>();
            var lost = new List<DroppedOp>();
            var index = -1;
            foreach (var o in entries)
            {
                index++;
                var kind = o.ValueKind == JsonValueKind.Object ? Str(o, "kind")?.Trim().ToLowerInvariant() : null;
                kind = kind is not null && ItemKinds.Contains(kind) ? kind : null;
                if (index >= max) { lost.Add(new DroppedOp(index, DropReason.OverLimit, o.ValueKind == JsonValueKind.Object ? Str(o, "text") : null) { Kind = kind }); continue; }
                if (o.ValueKind != JsonValueKind.Object) { lost.Add(new DroppedOp(index, DropReason.NotAnObject, null)); continue; }
                var action = Str(o, "op")?.Trim().ToLowerInvariant();
                var text = Str(o, "text")?.Trim();
                var id = Str(o, "id")?.Trim();
                if (action is null || !Actions.Contains(action)) { lost.Add(new DroppedOp(index, DropReason.UnknownAction, text) { Kind = kind }); continue; }
                if (action == "confirm" && string.IsNullOrEmpty(id)) { lost.Add(new DroppedOp(index, DropReason.MissingId, text) { Kind = kind }); continue; }
                if (action != "confirm" && string.IsNullOrEmpty(text)) { lost.Add(new DroppedOp(index, DropReason.MissingText, null) { Kind = kind }); continue; }
                var quote = Str(o, "quote");
                var reference = Str(o, "ref")?.Trim();
                kept.Add(new Op(action, kind ?? "fact", text ?? "", id, Str(o, "until")?.Trim())
                {
                    Quote = string.IsNullOrWhiteSpace(quote) ? null : quote,
                    Index = index,
                    Ref = string.IsNullOrEmpty(reference) ? null : reference,
                });
            }
            ops = kept;
            dropped = lost;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }

        static string? Str(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            } : null;
    }

    private static readonly Regex Connection = new(@"^\s*(?<s>.+?)\s*-\[\s*(?<r>[^\]]+?)\s*\]->\s*(?<t>.+?)\s*$", RegexOptions.Compiled);

    /// <summary>
    /// RVW-REST-WRITER (the review's writer-6): the replace and correct operations whose id names no memory of their kind
    /// shown in this call (an id the writer was not shown, a stored id instead of its label, or a memory of another kind).
    /// Each is written as a plain addition and the memory it meant stays live; this names them so the writer can say so.
    /// </summary>
    internal static IReadOnlyList<Op> UnresolvedReplacements(IReadOnlyList<Op> ops, IReadOnlyList<Stored> stored)
    {
        var byLabel = stored.ToDictionary(s => s.Label, StringComparer.OrdinalIgnoreCase);
        return [.. ops.Where(op => op.Action is "replace" or "correct" && op.Id is not null
            && !(byLabel.TryGetValue(op.Id, out var target) && ReplaceableBy(op.Kind, target.Letter)))];
    }

    private static bool ReplaceableBy(string kind, char letter) => kind switch
    {
        "preference" => letter == 'P',
        "relationship" => letter == 'R',
        "entity" => letter == 'E',
        _ => letter is 'F' or 'R',
    };

    /// <summary>Whether the text is a connection, "A -[RELATION]-> B" (writer-4).</summary>
    internal static bool IsConnection(string text) => Connection.IsMatch(text);

    /// <summary>Whether the text is a fact, "subject | predicate | object" with three non-empty parts (writer-4).</summary>
    internal static bool IsFactText(string text) =>
        text.Split('|', StringSplitOptions.TrimEntries) is { Length: 3 } parts && parts.All(part => part.Length > 0);
    private static readonly Regex Named = new(@"^\s*(?<n>.+?)\s*\(\s*(?<t>[A-Za-z_ ]+)\s*\)\s*$", RegexOptions.Compiled);

    /// <summary>
    /// The memory items: a fact from "subject | predicate | object", a preference from its sentence, an entity from
    /// "Name (TYPE)", a connection from "A -[RELATION]-> B". A replace or correct names the stored memory it closes: a stored
    /// fact or connection for a fact (a wedding ends the engagement, 2026-10-10: world 9 kept "Owen -[ENGAGED_TO]-> Simone"
    /// live after the wedding in all three stores, the writer having no way to end it), a stored preference for a
    /// preference, a stored connection for a connection; a connection-shaped replacement of a fact remains a fact so its
    /// target is preserved without requiring separately persisted entity endpoints. Anything else is simply added.
    /// </summary>
    internal static UnifiedExtractionResult ToResult(IReadOnlyList<Op> ops, IReadOnlyList<Stored> stored, string? owner, string? referenceMessage = null,
        IReadOnlyList<Message>? earlierTurns = null, bool fullNameMentions = false, bool gatedCandidates = false)
    {
        var byLabel = stored.ToDictionary(s => s.Label, StringComparer.OrdinalIgnoreCase);
        var facts = new List<ExtractedFact>();
        var preferences = new List<ExtractedPreference>();
        var entities = new List<ExtractedEntity>();
        var relationships = new List<ExtractedRelationship>();
        var confirmedFacts = new List<string>();
        var confirmedPreferences = new List<string>();
        var connectionOps = new List<(ExtractedRelationship Connection, Op Op)>();
        var factOps = new List<(string Subject, string Object, Op Op)>();
        List<(string Subject, string Object, Op Op)>? connectionFactOps = null;

        void AddConnectionFact(ExtractedFact fact, Op op)
        {
            facts.Add(fact);
            if (referenceMessage is not null)
                (connectionFactOps ??= []).Add((fact.Subject, fact.Object, op));
        }

        // ILC-34: the entity names this call knows: the stored entities it showed, the ends of the stored connections it
        // showed (an entity may be shown only as one), and the entities this reply declares. The user is never one.
        var known = stored.Where(s => s.Letter == 'E').Select(s => s.Text)
            .Concat(ops.Where(o => o.Kind == "entity" && o.Action != "confirm").Select(o => o.Text))
            .Select(text => Named.Match(text) is { Success: true } m ? m.Groups["n"].Value.Trim() : text.Trim())
            .Concat(stored.Where(s => s.Letter == 'R').SelectMany(s => Connection.Match(s.Text) is { Success: true } shown
                ? new[] { shown.Groups["s"].Value.Trim(), shown.Groups["t"].Value.Trim() } : []))
            .Where(name => name.Length > 0 && !MemoryUserNames.IsSelf(name))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(name => name.Length).ToList();
        foreach (var op in ops)
        {
            var target = op.Action != "add" && op.Id is not null && byLabel.TryGetValue(op.Id, out var named) ? named : null;
            if (op.Action == "confirm")
            {
                // Said again: the stored fact or preference it names is reinforced and nothing is written (an entity or a
                // connection said again needs nothing, as the prompt says of a mere mention).
                if (target?.Letter == 'F') confirmedFacts.Add(target.Id);
                else if (target?.Letter == 'P') confirmedPreferences.Add(target.Id);
                continue;
            }
            if (Connection.Match(op.Text) is { Success: true } link)
            {
                if (target?.Letter == 'F')
                {
                    AddConnectionFact(ClosingPair(CreateFact(op, target, link.Groups["s"].Value,
                        link.Groups["r"].Value.Trim().ToLowerInvariant().Replace('_', ' '), link.Groups["t"].Value), stored, target), op);
                    continue;
                }
                // ILC-34: a connection joins entities. An end holding more than a name ("Valentina on system design.") is a
                // statement: it is kept as a fact, and when it starts with a known name the connection goes to that entity.
                var from = End(link.Groups["s"].Value, known);
                var to = End(link.Groups["t"].Value, known);
                if (from.Kind == EndKind.Empty || to.Kind == EndKind.Empty) continue;   // nothing to keep: an end with no words
                // B21: the user is never an entity of their own; persistence maps a "user" end to the person entity named
                // after them (I-7). With their name unknown there is none, so such a connection never reached the graph:
                // "Tom -[PET_CAT_OF]-> user" became the entity Tom and nothing else. Kept instead as what it says, a fact
                // about the user, which recall finds. With the name known it stays a connection, as before.
                var fromSelf = MemoryUserNames.IsSelf(from.Said);
                var toSelf = MemoryUserNames.IsSelf(to.Said);
                if (owner is null && (fromSelf || toSelf) && from.Kind == EndKind.Name && to.Kind == EndKind.Name)
                {
                    if (!(fromSelf && toSelf))
                        AddConnectionFact(CreateFact(op, null, from.Said,
                            link.Groups["r"].Value.Trim().ToLowerInvariant().Replace('_', ' '), to.Said), op);
                    continue;
                }
                var paired = target?.Letter == 'R' ? PairedFact(stored, target) : null;
                if (from.Kind != EndKind.Name || to.Kind != EndKind.Name)
                {
                    // A statement replacing a stored connection: kept alone, the fact follows the pair rule
                    // (ClosingPair); kept beside the new connection (which ends the old one), it ends the statement fact
                    // the old connection was written with.
                    var phrase = from.Kind == EndKind.Phrase || to.Kind == EndKind.Phrase;
                    var predicate = link.Groups["r"].Value.Trim().ToLowerInvariant().Replace('_', ' ');
                    AddConnectionFact(phrase
                        ? ClosingPair(CreateFact(op, target, from.Said, predicate, to.Said), stored, target)
                        : CreateFact(op, paired, from.Said, predicate, to.Said), op);
                    if (phrase) continue;
                }
                else if (paired is not null)
                {
                    // A connection between names replacing one that was written beside a statement fact: the statement
                    // is replaced too ("mentor Lucía" after "mentor Valentina on system design"), or both stay live.
                    AddConnectionFact(CreateFact(op, paired, from.Said,
                        link.Groups["r"].Value.Trim().ToLowerInvariant().Replace('_', ' '), to.Said), op);
                }
                var connection = new ExtractedRelationship
                {
                    SourceEntity = from.Entity,
                    TargetEntity = to.Entity,
                    RelationshipType = link.Groups["r"].Value.Trim().ToUpperInvariant().Replace(' ', '_'),
                    ReplacesId = target?.Letter == 'R' ? target.Id : null,
                };
                relationships.Add(connection);
                connectionOps.Add((connection, op));
                continue;
            }
            switch (op.Kind)
            {
                case "preference":
                    preferences.Add(new ExtractedPreference
                    {
                        Category = "general", PreferenceText = op.Text, SourceRole = "user",
                        ReplacesId = target?.Letter == 'P' ? target.Id : null,
                        SourceQuoteStart = op.QuoteStart, SourceQuoteEnd = op.QuoteEnd,
                    });
                    break;
                case "entity":
                    var entity = Named.Match(op.Text);
                    // Event-identity mode only (the message is passed): a checked label shown in this call, never a guess.
                    var reference = referenceMessage is null ? null : MemoryWriterContract.Reference(op, byLabel, referenceMessage);
                    // IDENTITY-NICKNAME-SPLIT: a stored person referred to under a short form of their name is that person,
                    // also called so: the stored name, which tells namesakes apart, and the short form as an alias.
                    var referred = reference is not null && byLabel.TryGetValue(op.Ref!, out var shown) ? shown : null;
                    var alsoCalled = referred is null ? null : MemoryWriterContract.AlsoCalled(op, referred, referenceMessage);
                    // ER-REFUSE-TO-ASK: a reference the contract turned away for its name comes along only as an offer, which
                    // evidence-based identity reads when its option is on; the entity keeps the name it was written with.
                    var offered = reference is null && referenceMessage is not null
                        ? MemoryWriterContract.Offered(op, byLabel, referenceMessage) : null;
                    entities.Add(new ExtractedEntity
                    {
                        Name = alsoCalled is not null ? MemoryWriterContract.EntityName(referred!.Text)
                            : entity.Success ? entity.Groups["n"].Value : op.Text.Trim(),
                        Type = entity.Success ? EntityType(entity.Groups["t"].Value) : "OBJECT",
                        Aliases = alsoCalled is null ? [] : [alsoCalled],
                        Reference = reference ?? offered,
                    });
                    break;
                case "relationship":
                    break;   // a connection the text did not state as "A -[RELATION]-> B" cannot be stored as one
                default:
                    var parts = FactText(op.Text).Split('|', 3, StringSplitOptions.TrimEntries);
                    var (subject, predicate, @object) = parts.Length switch
                    {
                        3 => (parts[0], parts[1], parts[2]),
                        2 => (parts[0], "is", parts[1]),
                        _ => (owner ?? "user", "noted", op.Text.Trim()),
                    };
                    if (subject.Length == 0 || predicate.Length == 0 || @object.Length == 0) break;
                    facts.Add(ClosingPair(CreateFact(op, target, subject, predicate, @object), stored, target));
                    factOps.Add((subject, @object, op));
                    break;
            }
        }
        if (referenceMessage is not null)
        {
            SameTurnAliases(entities, referenceMessage);
            entities.AddRange(ConnectionEnds(connectionOps, stored, entities, referenceMessage));
            entities.AddRange(FactEnds(factOps, stored, entities, referenceMessage, earlierTurns ?? [], gatedCandidates));
            // Connection syntax can write a fact with its own exact endpoints and quote. Check those endpoints after the
            // established references, using the quoted implied-reference checks without proposing gated candidates.
            if (connectionFactOps is not null)
                entities.AddRange(FactEnds(connectionFactOps, stored, entities, referenceMessage, earlierTurns ?? []));
            if (fullNameMentions) entities.AddRange(FullNameMentions(stored, entities, referenceMessage));
            if (gatedCandidates) entities.AddRange(StoredNameCandidates(stored, entities, referenceMessage));
        }
        return new UnifiedExtractionResult
        {
            Facts = facts, Preferences = preferences, Entities = entities, Relationships = relationships,
            ConfirmedFactIds = [.. confirmedFacts.Distinct(StringComparer.Ordinal)],
            ConfirmedPreferenceIds = [.. confirmedPreferences.Distinct(StringComparer.Ordinal)],
        };
    }

    /// <summary>The cues that give a person or thing a second name in the same turn ("everybody calls him", "known as").</summary>
    private const string SecondNameCue =
        @"(?:(?:every(?:body|one)|we|they|people|friends)\s+(?:all\s+)?calls?\s+(?:him|her|them|it)|(?:also\s+)?known\s+as|nicknamed|goes\s+by)\s+";

    /// <summary>
    /// ER-SAME-TURN-ALIAS (who's-who v4, statement 27, 9 of 12 stored runs): "Our captain is Ebenezer, but everybody calls him
    /// Ebo" was written as two people, and the captain split from his first turn on. Two entity adds of one type without a
    /// reference, where the turn gives the second name directly to the first, are one entity. A cue separated from
    /// the first name by a denial, a description or another name cannot establish that connection.
    /// </summary>
    internal static void SameTurnAliases(List<ExtractedEntity> entities, string message)
    {
        if (entities.Count < 2) return;
        bool Gives(string first, string second)
        {
            var name = Regex.Escape(first);
            var alias = Regex.Escape(second);
            const string separator = @"(?:[ \t]+|[ \t]*[,\(][ \t]*)";
            var cue = $@"(?:(?:but|though|is)[ \t]+)?{SecondNameCue}";
            var declaration = $@"(?<![\p{{L}}\p{{M}}\p{{N}}’'-]){name}{separator}(?:{cue}{alias}|{alias}[ \t]+for[ \t]+short)(?=[ \t]*(?:[,.;!)]|$))";
            return Regex.IsMatch(message, declaration, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(50));
        }

        // Check all possible holders before consuming any add. In particular a
        // shared nickname must not go to whichever operation appeared first.
        var candidates = new Dictionary<int, int>();
        var holders = new HashSet<int>();
        for (var j = 0; j < entities.Count; j++)
        {
            var second = entities[j];
            if (string.IsNullOrWhiteSpace(second.Name)) continue;
            for (var i = 0; i < entities.Count; i++)
            {
                var first = entities[i];
                if (i == j || string.IsNullOrWhiteSpace(first.Name) ||
                    !string.Equals(first.Type, second.Type, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(first.Name, second.Name, StringComparison.OrdinalIgnoreCase) || !Gives(first.Name, second.Name)) continue;
                holders.Add(i);
                if (!candidates.TryAdd(j, i)) candidates[j] = -1;
            }
        }
        var consumed = new HashSet<int>();
        foreach (var (j, i) in candidates)
        {
            if (i < 0 || holders.Contains(j)) continue;
            var (first, second) = (entities[i], entities[j]);
            // A refused offer can follow the combined observation. A real
            // stored reference must retain its own identity checks.
            if (first.Reference is { Offered: false } || second.Reference is { Offered: false }) continue;
            entities[i] = first with { Aliases = [.. first.Aliases, second.Name, .. second.Aliases],
                Reference = first.Reference ?? second.Reference };
            consumed.Add(j);
        }
        for (var j = entities.Count - 1; j >= 0; j--)
            if (consumed.Contains(j)) entities.RemoveAt(j);
    }

    /// <summary>
    /// IDENTITY-RELATION-GROUNDING (event-identity mode): with evidence-based identity a connection reaches the graph only
    /// when both its ends are mentions of the turn, and the writer is told a stored person needs no new mention, so every
    /// connection to someone met before stayed an unresolved claim (whos-who-v2's third run: 17 of the writer's 21). An end
    /// that names exactly one stored entity shown to the writer, and no entity of this reply, is that entity, referred to
    /// in the connection's own quoted words: the reference the writer may give itself, which identity re-checks the same
    /// way. Two stored entities of the name, or an end the quote does not name, refer to nobody.
    /// </summary>
    private static IEnumerable<ExtractedEntity> ConnectionEnds(IReadOnlyList<(ExtractedRelationship Connection, Op Op)> connections,
        IReadOnlyList<Stored> stored, IReadOnlyList<ExtractedEntity> mentioned, string message)
    {
        var added = new List<ExtractedEntity>();
        foreach (var (connection, op) in connections)
        {
            // The paid check of 24 Nov (ihc1-v2-glm-1, statement 34): "Our landlord is also called Arun, no relation" gave
            // "user's landlord Arun -[no relation]-> Arun". A connection that says there is none joins nobody.
            if (Negated.IsMatch(connection.RelationshipType.Replace('_', ' '))) continue;
            foreach (var end in new[] { connection.SourceEntity, connection.TargetEntity })
                if (StoredEnd(end, op, stored, mentioned, added, message, implied: false) is { } referred) added.Add(referred);
        }
        return added;
    }

    /// <summary>
    /// ER-BIND-REMENTIONS (event-identity mode): the writer is told a stored entity "needs no new entity: its facts use the
    /// stored name", so on the sealed v4 116 to 129 of the key's 217 mentions were facts naming a stored person as text, with
    /// no identity decision and no binding. A fact's subject or object that is exactly one shown stored entity's name, under
    /// the guards of <see cref="ConnectionEnds"/>, is that entity, referred to in the fact's own quoted words and marked
    /// <see cref="ExtractedEntityReference.Implied"/>: identity keeps it only when its checks confirm it, and then binds the
    /// turn's facts that name it.
    /// </summary>
    private static IEnumerable<ExtractedEntity> FactEnds(IReadOnlyList<(string Subject, string Object, Op Op)> facts,
        IReadOnlyList<Stored> stored, IReadOnlyList<ExtractedEntity> mentioned, string message, IReadOnlyList<Message> earlier,
        bool gated = false)
    {
        var added = new List<ExtractedEntity>();
        foreach (var (subject, @object, op) in facts)
            foreach (var end in new[] { subject, @object })
                if (StoredEnd(end, op, stored, mentioned, added, message, implied: true, earlier, gated) is { } referred) added.Add(referred);
        return added;
    }

    /// <summary>
    /// LINK-SLICE, the stored-name candidates: a shown stored person, organisation or place whose exact name the message says
    /// whole, which no other shown entity is called, and which the reply neither mentions nor holds in a mention's name, is
    /// a gated candidate (<see cref="ExtractedEntityReference.Gated"/>): the writer stored nothing about it this turn, so the
    /// reference is identity's reader's to confirm. On the stored runs such names were the largest refused group (02 §2).
    /// </summary>
    private static IEnumerable<ExtractedEntity> StoredNameCandidates(IReadOnlyList<Stored> stored, IReadOnlyList<ExtractedEntity> mentioned,
        string message)
    {
        var added = new List<ExtractedEntity>();
        var shown = stored.Where(s => s.Letter == 'E' && s.Entity is not null).ToList();
        foreach (var only in shown)
        {
            var entity = only.Entity!;
            if (EntityType(entity.Type) is not ("PERSON" or "ORGANIZATION" or "LOCATION") || MemoryUserNames.IsSelf(entity.Name) ||
                ProperNameWords(entity.Name).Count == 0) continue;
            var name = MemoryWriterContract.Canonical(entity.Name);
            if (shown.Count(s => MemoryWriterContract.Canonical(s.Entity!.Name) == name) != 1) continue;
            if (mentioned.Concat(added).Any(e => MemoryWriterContract.Canonical(e.Name) == name || SaidIn(e.Name, entity.Name.Trim()) is not null ||
                string.Equals(e.Reference?.EntityId, only.Id, StringComparison.Ordinal))) continue;
            if (SaidIn(message, entity.Name.Trim()) is not { } said) continue;
            SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.gated_candidate.said_in_message");
            added.Add(new ExtractedEntity
            {
                Name = entity.Name, Type = entity.Type,
                Reference = new() { EntityId = only.Id, Quote = said, Implied = true, Gated = true },
            });
        }
        return added;
    }

    /// <summary>The words as the text says them, whole and in any case, or null: the quote a gated candidate rests on.</summary>
    private static string? SaidIn(string text, string words) =>
        words.Length == 0 ? null : Regex.Match(text, $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(words)}(?![\p{{L}}\p{{M}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) is { Success: true } m ? m.Value : null;

    /// <summary>
    /// ER-FULL-NAME (the narrowed ER-SHORT-FORM): the writer is told a stored person needs no new entity, so a turn that says a
    /// shown person's full name and stores nothing about them left no mention. A shown person whose exact name has two or more
    /// name words and is said whole in the message, where no other shown entity has that name and the reply does not mention
    /// them, is an implied reference to that person, in the name's own words; identity keeps it only when its checks confirm
    /// it. Replayed as built on every stored benchmark run before code: 530 right and 0 wrong over 222 owner-runs, where pure
    /// short forms were wrong in up to six links of ten.
    /// </summary>
    private static IEnumerable<ExtractedEntity> FullNameMentions(IReadOnlyList<Stored> stored, IReadOnlyList<ExtractedEntity> mentioned, string message)
    {
        var added = new List<ExtractedEntity>();
        var shown = stored.Where(s => s.Letter == 'E' && s.Entity is not null).ToList();
        foreach (var only in shown)
        {
            var entity = only.Entity!;
            if (EntityType(entity.Type) != "PERSON" || ProperNameWords(entity.Name).Count < 2) continue;
            var name = MemoryWriterContract.Canonical(entity.Name);
            if (shown.Count(s => MemoryWriterContract.Canonical(s.Entity!.Name) == name) != 1) continue;
            if (mentioned.Concat(added).Any(e => MemoryWriterContract.Canonical(e.Name) == name ||
                string.Equals(e.Reference?.EntityId, only.Id, StringComparison.Ordinal))) continue;
            // Written as a name: the exact name, case kept, whole.
            var said = Regex.Match(message, $@"(?<![\p{{L}}\p{{M}}\p{{N}}_]){Regex.Escape(entity.Name.Trim())}(?![\p{{L}}\p{{M}}\p{{N}}_])",
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            if (!said.Success || Described(message, entity.Name.Trim())) continue;
            SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.implied_full_name");
            added.Add(new ExtractedEntity
            {
                Name = entity.Name, Type = entity.Type,
                Reference = new() { EntityId = only.Id, Quote = said.Value, Implied = true, FullName = true },
            });
        }
        return added;
    }

    /// <summary>The most names the free scan lists a turn, as many as the writer's own name lookup reads (<see cref="MemoryWriterPrompt.Names"/>).</summary>
    internal const int ScannedNamesPerTurn = 12;

    private static readonly Regex NameRun = new(@"\b\p{Lu}[\p{L}\-]+(?:'s)?(?:\s+\p{Lu}[\p{L}\-]+(?:'s)?)*",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly Regex RunWord = new(@"\S+", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));

    /// <summary>
    /// R9-RECORD, the free scan (<see cref="LlmExtractionOptions.MemoryWriterUnresolvedMentions"/>): the maximal capitalised
    /// runs of the last message, as <see cref="MemoryWriterPrompt.Names"/> finds them (a closing possessive's "'s" left out),
    /// and the names and aliases of the shown stored entities the message says whole, with their type. The owner's name words
    /// are left out of both: a run is cut where one stands. Each is listed with where the message says it, in that order, at
    /// most <see cref="ScannedNamesPerTurn"/>. Nothing is decided from them: identity keeps a record of one only when it fits
    /// stored entities and no decision of the turn covers it.
    /// </summary>
    internal static IReadOnlyList<ListedMention> ScanMentions(string message, IReadOnlyList<Stored> stored, string? owner)
    {
        if (string.IsNullOrWhiteSpace(message)) return [];
        var ownerWords = (owner ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => word.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        bool OwnerWord(string word) => ownerWords.Contains(word.ToLowerInvariant()) || MemoryUserNames.IsSelf(word);
        var found = new List<ListedMention>();
        void Add(int start, int end, string? type)
        {
            if (end - start <= 2) return;
            var at = found.FindIndex(item => item.QuoteStart == start && item.QuoteEnd == end);
            if (at >= 0)
            {
                if (type is not null && found[at].Type is null) found[at] = found[at] with { Type = type };
                return;
            }
            found.Add(new ListedMention { Said = message[start..end], QuoteStart = start, QuoteEnd = end, Type = type });
        }
        foreach (Match run in NameRun.Matches(message))
        {
            var length = run.Value.EndsWith("'s", StringComparison.Ordinal) ? run.Length - 2 : run.Length;
            int? from = null;
            var to = 0;
            foreach (Match word in RunWord.Matches(run.Value[..length]))
            {
                var start = run.Index + word.Index;
                if (OwnerWord(word.Value.EndsWith("'s", StringComparison.Ordinal) ? word.Value[..^2] : word.Value))
                {
                    if (from is { } stretch) Add(stretch, to, null);
                    from = null;
                    continue;
                }
                from ??= start;
                to = start + word.Length;
            }
            if (from is { } last) Add(last, to, null);
        }
        foreach (var item in stored.Where(s => s.Letter == 'E' && s.Entity is not null))
        {
            var entity = item.Entity!;
            foreach (var name in entity.Aliases.Prepend(entity.Name).Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (MemoryUserNames.IsSelf(name) || words.All(OwnerWord)) continue;
                var said = Regex.Match(message, $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(name)}(?![\p{{L}}\p{{M}}])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
                if (said.Success) Add(said.Index, said.Index + said.Length, EntityType(entity.Type));
            }
        }
        return [.. found.OrderBy(item => item.QuoteStart).ThenByDescending(item => item.QuoteEnd).Take(ScannedNamesPerTurn)];
    }

    /// <summary>
    /// The stored entity an operation's end names, as a reference in the operation's own quoted words, or null: an end that
    /// is the user, already a mention of this reply, a word a mention of this reply holds, a name two shown entities share,
    /// a thing or a place, a person the message describes by a relation, or words the quote does not hold.
    /// </summary>
    private static ExtractedEntity? StoredEnd(string end, Op op, IReadOnlyList<Stored> stored, IReadOnlyList<ExtractedEntity> mentioned,
        IReadOnlyList<ExtractedEntity> added, string message, bool implied, IReadOnlyList<Message>? earlier = null, bool gated = false)
    {
        var name = MemoryWriterContract.Canonical(end);
        if (name.Length == 0 || MemoryUserNames.IsSelf(end) ||
            mentioned.Concat(added).Any(e => MemoryWriterContract.Canonical(e.Name) == name)) return null;
        // A namesake this reply names apart ("user's landlord Arun" beside a stored "Arun"): which one a bare end
        // means is not the writer's word.
        if (mentioned.Any(e => HoldsWord(e.Name, end.Trim()))) return null;
        var shown = stored.Where(s => s.Letter == 'E' && s.Entity is { } e && MemoryWriterContract.Canonical(e.Name) == name).ToList();
        // ER-YARD-TRACE: an implied end that names a shown stored entity and is still refused is counted by its reason.
        void Refused(string reason)
        {
            if (implied) SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.implied_refused." + reason);
        }
        if (shown.Count > 1) { Refused("shared_name"); return null; }
        if (shown is not [{ Entity: { } entity } only]) return null;
        // LINK-SLICE: with gated candidates on, an implied end naming one shown person, organisation or place, which the
        // message says by name, is not refused for the reasons below but proposed, for identity's reader to decide.
        var said = gated && implied && (EntityType(entity.Type) is "PERSON" or "ORGANIZATION" or "LOCATION") &&
            ProperNameWords(end).Count > 0 ? SaidIn(message, end.Trim()) : null;
        ExtractedEntity? Refuse(string reason)
        {
            if (said is null) { Refused(reason); return null; }
            SpanCounts.AddToCurrent(MemoryWriterContract.WriterSpan, "memory.write.gated_candidate." + reason);
            return new ExtractedEntity
            {
                Name = entity.Name, Type = entity.Type,
                Reference = new() { EntityId = only.Id, Quote = said, Implied = true, Gated = true },
            };
        }
        if (op.QuoteStart is not int start || op.QuoteEnd is not int stop || start < 0 || stop > message.Length || start >= stop)
            return Refuse("no_quote");
        // The paid check of 24 Nov (ihc1-v1-glm-1, statement 8): a reference cannot confirm a thing or a place, so one
        // to "Atlas" stayed open beside the stored project, a split. Only a person or an organisation is referred to.
        if (EntityType(entity.Type) is not ("PERSON" or "ORGANIZATION")) return Refuse("thing_or_place");
        // ER-BIND-REMENTIONS, second design: the first one's paid after-run (27 Nov) merged exact one-word namesakes through
        // implied ends (the two Eagles, Auntie Esther and the canoe Esther), each where the other one was not stored under
        // that name. A bare first name is a mention only earlier facts decide, so an implied end needs two capitalised name
        // words, and no other shown entity nor any entity of this reply may hold one of them. The writer's own references and
        // connection ends keep their rules.
        // ER-BIND-REMENTIONS, third design: the second design's two-word rule alone left 2 or 3 implied ends a run, because most
        // repeats are one-word names. A one-word name is referred to only when the stored entity was named in the turns the
        // writer sees, and never after a naming act for that name there: "named it Esther, after her" brought in the canoe
        // the first design's paid run then merged with the aunt.
        if (implied)
        {
            var proper = ProperNameWords(end);
            if (proper.Count == 0) { Refused("no_proper_word"); return null; }
            if (proper.Count >= 2)
            {
                if (stored.Any(s => s.Letter == 'E' && s.Entity is { } other && other.EntityId != entity.EntityId && ProperNameWords(other.Name).Overlaps(proper)) ||
                    mentioned.Concat(added).Any(e => ProperNameWords(e.Name).Overlaps(proper))) return Refuse("name_word_shared");
            }
            else
            {
                var word = proper.First();
                var before = earlier ?? [];
                if (!before.Any(turn => HoldsWord(turn.Content, word))) return Refuse("one_word_not_said_before");
                if (before.Select(turn => turn.Content).Append(message).Any(turn => NamingAct(turn, word))) return Refuse("naming_act");
                // ER-IMPLIED-NEW-NAMESAKE (the ER-RENAME-CUE after-run, v4 run 1, statement 64): "We have a new intern,
                // Akosua" then "Akosua redrew all the clinic elevations" was bound to the stored sister; the intern was
                // never shown. A turn that introduces the name as someone new makes it a shared one, unless the stored
                // entity was written from that very turn.
                if (before.Where(turn => !entity.SourceMessageIds.Contains(turn.MessageId, StringComparer.Ordinal))
                        .Select(turn => turn.Content).Append(message).Any(turn => IntroducesNew(turn, word))) return Refuse("introduces_new");
            }
        }
        // The blind whos-who-v3 run of 24 Nov: "Finn's best mate Sam slept over" (a second Sam) was referred to the
        // one stored Sam and confirmed, in all three runs. Only the end a relation is about ("Tomás" in "Tomás's
        // parents") is referred, never an end the message describes by it, whichever way the arrow was drawn.
        if (Described(message, end.Trim())) return Refuse("described");
        // The original message's neighbors determine whether the quote contains a whole name.
        var wholeName = new Regex($@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(end.Trim())}(?![\p{{L}}\p{{M}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        var words = wholeName.Match(message, start);
        if (!words.Success || words.Index + words.Length > stop) return Refuse("quote_lacks_name");
        return new ExtractedEntity
        {
            Name = entity.Name, Type = entity.Type,
            Reference = new() { EntityId = only.Id, Quote = words.Value, Implied = implied },
        };

        static bool HoldsWord(string text, string words) => Regex.IsMatch(text,
            $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(words)}(?![\p{{L}}\p{{M}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }

    /// <summary>
    /// Whether a turn gives the name to something ("named it Esther", "named the bakery after Tomás", "is called Tomás",
    /// "called him Tomás", "also called Tomás"): a naming act brings in a namesake whether or not anything was stored for it.
    /// "I called Tomás" (a phone call) is no naming act.
    /// </summary>
    internal static bool NamingAct(string turn, string word)
    {
        if (string.IsNullOrWhiteSpace(turn) || string.IsNullOrWhiteSpace(word)) return false;
        var w = Regex.Escape(word);
        const string thing = @"(?:it|him|her|them|(?:the|a|an|our|my|his|her|their)\s+[\p{L}\p{M}-]+)";
        var pattern = $@"\b(?:re)?named\s+(?:{thing}\s+)?(?:after\s+)?['""“]?{w}(?![\p{{L}}\p{{M}}])"
            + $@"|\b(?:is|was|are|were|be|been|also|it's|he's|she's)\s+called\s+['""“]?{w}(?![\p{{L}}\p{{M}}])"
            + $@"|\bcalled\s+(?:it|him|her|them)\s+['""“]?{w}(?![\p{{L}}\p{{M}}])";
        return Regex.IsMatch(turn, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }

    /// <summary>
    /// ER-IMPLIED-NEW-NAMESAKE: whether a turn introduces <paramref name="word"/> as someone new: an indefinite
    /// introduction in apposition ("a new intern, Akosua"), a naming ("a girl called Grace", "a boy named Tomás"),
    /// "another Tomás" or "a second Tomás", or "new" before a role ("our new goalkeeper Tomás"). "My son Tomás has a new
    /// bike" and "a present to Tomás" introduce nobody.
    /// </summary>
    internal static bool IntroducesNew(string turn, string word)
    {
        if (string.IsNullOrWhiteSpace(turn) || string.IsNullOrWhiteSpace(word)) return false;
        var w = $@"(?i:{Regex.Escape(word)})(?![\p{{L}}\p{{M}}])";
        // A role noun, never a preposition, a conjunction or a pronoun ("a present to Tomás", "a new dress for Tomás").
        const string noun = @"(?!(?:for|to|with|from|by|of|at|in|on|and|or|but|that|who|which|about|like|as)\b)[\p{Ll}\p{M}-]+";
        var pattern = $@"\b(?:[Aa]n?)\s+(?:new\s+)?(?:{noun}\s+){{0,3}}{noun}\s*,\s*{w}"
            + $@"|\b(?:[Aa]n?)\s+(?:new\s+)?(?:{noun}\s+){{0,3}}?(?:called|named)\s+{w}"
            + $@"|\b(?:[Aa]nother|[Aa]\s+second|[Oo]ne\s+more)\s+{w}"
            + $@"|\bnew\s+(?:{noun}\s+){{0,2}}{noun}\s*,?\s*{w}";
        return Regex.IsMatch(turn, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }

    /// <summary>
    /// The capitalised words of a name, lower-cased, without a possessive's owner ("Tomás's bike" names no Tomás) or the
    /// place it is in ("the house in Cape Coast"), and without small words ("the Eagles" holds one: "eagles").
    /// </summary>
    internal static HashSet<string> ProperNameWords(string name)
    {
        var text = PlaceItIsIn.Replace(name ?? "", "");
        text = PossessiveOwner.Replace(text, " ");
        return ProperWord.Matches(text).Select(m => m.Value.ToLowerInvariant())
            .Where(w => !SmallNameWords.Contains(w)).ToHashSet(StringComparer.Ordinal);
    }

    private static readonly Regex PlaceItIsIn = new(@"\s+in\s+\p{Lu}.*$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly Regex PossessiveOwner = new(
        @"(?:\b(?:her|his|my|our|their|your|the)\s+)?(?:\b\p{Lu}[\p{L}\p{M}]*\.?\s+){0,3}[\p{L}\p{M}]+['’]s(?=\s|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50));
    private static readonly Regex ProperWord = new(@"(?<![\p{L}\p{M}])\p{Lu}[\p{L}\p{M}]*", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    private static readonly HashSet<string> SmallNameWords = new(["the", "a", "an", "of", "and"], StringComparer.Ordinal);

    private static readonly Regex Negated = new(@"\b(?:no|not|none|unrelated|non)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether the message introduces <paramref name="name"/> by a relation or a description: after an owner and lowercase
    /// words ("Finn's best mate Sam", "my neighbour Sam", "Tomás's parents, Iker and Marta"), or followed by one ("Sam, Finn's
    /// best mate", "Sam from the gym"). Such a person may be someone new, so a bare name alone does not say they are the
    /// stored one.
    /// </summary>
    internal static bool Described(string message, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        // A contraction ("That's what Sam said") is no owner.
        const string owner = @"(?:(?<![\p{L}\p{M}])(?!(?:[Ii]t|[Tt]hat|[Hh]e|[Ss]he|[Tt]here|[Ww]hat|[Ww]ho|[Hh]ere|[Ll]et|[Ww]here|[Hh]ow)['’]s\b)"
            + @"[\p{L}\p{M}]+(?:['’]s|s['’])|\b(?:[Mm]y|[Oo]ur|[Hh]is|[Hh]er|[Tt]heir|[Yy]our))";
        const string words = @"(?:[\p{Ll}\p{M}-]+\s+){0,3}[\p{Ll}\p{M}-]+";
        const string listed = @"(?:[\p{L}\p{M}]+\s*(?:,|\band\b|&)\s*){0,3}";
        var n = $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(name)}(?![\p{{L}}\p{{M}}])";
        return Regex.IsMatch(message, $@"{owner}\s+{words}\s*,?\s*{listed}{n}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) ||
            Regex.IsMatch(message, $@"{n}\s*,\s*{owner}\s+\p{{Ll}}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) ||
            Regex.IsMatch(message, $@"{n}\s+from\s+(?:the\s+)?[\p{{L}}\p{{M}}]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
    }

    private enum EndKind { Name, KnownThenMore, Phrase, Empty }

    /// <summary>
    /// Lowercase words a name may hold ("María de la Cruz", "Piero della Francesca", "Frankfurt am Main", "Puig i Cadafalch",
    /// "Hilma af Klint", "University of Buenos Aires", "To Kill a Mockingbird", "Association for Computing Machinery").
    /// </summary>
    private static readonly HashSet<string> NameParticles = new(StringComparer.Ordinal)
    {
        "de", "del", "della", "dello", "delle", "degli", "dei", "dal", "des", "la", "las", "los", "el", "van", "von", "der",
        "den", "da", "das", "do", "dos", "di", "du", "le", "les", "of", "the", "and", "y", "e", "i", "und", "am", "im", "vom",
        "zum", "zur", "für", "af", "op", "aan", "het", "bin", "binti", "bint", "ben", "ibn", "al", "zu", "ten", "ter", "st", "&",
        "for", "a", "an",
    };

    /// <summary>
    /// Words that start what is said about a known name in a connection's end ("Valentina on system design", "Tomás in
    /// March"). Only these let the end join the known entity: "Tesla stock" or "Ana from accounting" may be another thing or
    /// another person, so they are kept as a fact only. "for" is left out: it sits inside names ("Association for Computing
    /// Machinery"). Like the particles, they are no statement word themselves.
    /// </summary>
    private static readonly HashSet<string> Connectors = new(StringComparer.Ordinal)
    {
        "on", "about", "with", "at", "in", "during", "regarding", "before", "after", "until", "by", "to", "into", "over",
        "through", "since", "as",
    };

    private static readonly char[] TrailingPunctuation = ['.', ',', ';', ':', '!', '?'];

    private static string Bare(string text) => text.Trim().TrimEnd(TrailingPunctuation).Trim();

    /// <summary>
    /// A word that tells a statement from a name: all its letters lowercase, with no apostrophe or hyphen ("d'Arc",
    /// "al-Haytham" and "iPhone" are name words), and neither a name particle nor a connector ("Alice in Wonderland").
    /// </summary>
    private static bool StatementWord(string word) =>
        word.Any(char.IsLetter) && word.All(c => !char.IsLetter(c) || char.IsLower(c)) && !word.Contains('\'') &&
        !word.Contains('\u2019') && !word.Contains('-') && !NameParticles.Contains(word) && !Connectors.Contains(word);

    /// <summary>
    /// ILC-34: one end of a connection. <c>Said</c> is the end without trailing punctuation, for a fact; <c>Entity</c> the
    /// entity it names: a known name (matched with or without its trailing punctuation, "Acme Inc." too), the known name an
    /// end starts with when a connector and more words follow it ("Valentina" in "Valentina on system design", never
    /// "Simone" in "Simone Gagné" or "Tesla" in "Tesla stock"), or the end itself, as written, when it reads as a name. An
    /// end of several words holding a statement word reads as a statement. The user ("user", "me") is always a name.
    /// </summary>
    private static (EndKind Kind, string Said, string Entity) End(string text, IReadOnlyList<string> known)
    {
        var written = text.Trim();
        var said = Bare(written);
        if (!said.Any(char.IsLetterOrDigit)) return (EndKind.Empty, said, said);
        if (MemoryUserNames.IsSelf(said)) return (EndKind.Name, said, said);
        if (known.FirstOrDefault(name => string.Equals(Bare(name), said, StringComparison.OrdinalIgnoreCase)) is { } exact)
            return (EndKind.Name, said, exact);
        foreach (var name in known)
            if (Rest(said, name) is { Length: > 1 } rest && Connectors.Contains(rest[0]))
                return (EndKind.KnownThenMore, said, name);
        var words = said.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && words.Skip(1).Any(StatementWord)
            ? (EndKind.Phrase, said, said)
            : (EndKind.Name, said, written);
    }

    /// <summary>
    /// The words after a known name a text starts with, the name taken as written or without its trailing punctuation
    /// ("Acme Inc. on Mondays"), a space or comma after it; null when the text does not start with that name.
    /// </summary>
    private static string[]? Rest(string text, string name)
    {
        foreach (var form in new[] { name.Trim(), Bare(name) })
        {
            if (form.Length == 0 || text.Length <= form.Length || !text.StartsWith(form, StringComparison.OrdinalIgnoreCase) ||
                text[form.Length] is not (' ' or ',')) continue;
            return text[form.Length..].TrimStart(' ', ',').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }
        return null;
    }

    /// <summary>
    /// The statement fact a stored connection was written with ("Martín | asked user to mentor | Valentina on system design"
    /// beside "Martín -[ASKED_USER_TO_MENTOR]-> Valentina"), when this call shows exactly one: same predicate, subject and
    /// object starting with the connection's ends. A statement replacing the connection replaces that fact.
    /// </summary>
    private static Stored? PairedFact(IReadOnlyList<Stored> stored, Stored connection) =>
        Connection.Match(connection.Text) is not { Success: true } link ? null
            : stored.Where(item => item.Letter == 'F' && item.Text.Split(" | ") is [var subject, var predicate, var value, ..] &&
                States(link, subject, predicate, value)).ToList() is [var only] ? only : null;

    /// <summary>
    /// The rule for a pair, a stored connection kept beside its statement fact, in every branch that writes a fact alone:
    /// a fact naming either half as replaced ends both, unless the new statement still states the connection ("Martín |
    /// asked user to mentor | Valentina on databases" keeps "Martín -[ASKED_USER_TO_MENTOR]-> Valentina"), which then
    /// stays and only the statement fact is replaced. A half with no pair shown is replaced alone, as before. Each closing
    /// is still confirmed by the update judge.
    /// </summary>
    private static ExtractedFact ClosingPair(ExtractedFact fact, IReadOnlyList<Stored> stored, Stored? target)
    {
        Stored? connection = null, statement = null;
        if (target?.Letter == 'R') (connection, statement) = (target, PairedFact(stored, target));
        else if (target?.Letter == 'F')
            (connection, statement) = (stored.Where(item => item.Letter == 'R' && PairedFact(stored, item) == target).ToList() is [var only] ? only : null, target);
        if (connection is null || statement is null || Connection.Match(connection.Text) is not { Success: true } link) return fact;
        return States(link, fact.Subject, fact.Predicate, fact.Object)
            ? fact with { ReplacesId = statement.Id }
            : fact with { AlsoReplacesIds = [target!.Letter == 'R' ? statement.Id : connection.Id] };
    }

    /// <summary>
    /// Whether a statement states a connection: the same relation, its subject and object starting with the connection's
    /// ends.
    /// </summary>
    private static bool States(Match link, string subject, string predicate, string value)
    {
        return Predicate(predicate) == Predicate(link.Groups["r"].Value) &&
            Starts(subject, link.Groups["s"].Value) && Starts(value, link.Groups["t"].Value);

        static string Predicate(string text) => text.Trim().ToLowerInvariant().Replace('_', ' ');
        // The end itself, or the end followed by a connector, as End joins it ("Valentina on system design"), never
        // another name that starts like it ("Ana Torres" is not "Ana"). A shown fact's validity suffix is no part of it.
        static bool Starts(string text, string name)
        {
            var value = text.Split("  [valid ")[0].Trim();
            return string.Equals(Bare(value), Bare(name), StringComparison.OrdinalIgnoreCase) ||
                Rest(value, name) is { Length: > 1 } rest && Connectors.Contains(rest[0]);
        }
    }

    /// <summary>
    /// A connection with an end that holds no letter or digit ("Ana -[LIKES]-> ...", "…", "—"): it names nothing and is not
    /// kept.
    /// </summary>
    internal static bool HasEmptyConnectionEnd(string text) =>
        Connection.Match(text) is { Success: true } link &&
        (!link.Groups["s"].Value.Any(char.IsLetterOrDigit) || !link.Groups["t"].Value.Any(char.IsLetterOrDigit));

    private static ExtractedFact CreateFact(Op op, Stored? target, string subject, string predicate, string value) => new()
    {
        Subject = subject, Predicate = predicate, Object = value, SourceRole = "user",
        ReplacesId = target?.Letter is 'F' or 'R' ? target.Id : null,
        ReplacementIsCorrection = (target?.Letter is 'F' or 'R') && op.Action == "correct",
        ValidUntil = EndOfDay(op.Until),
        ValidUntilPrecision = EndOfDay(op.Until) is null ? DatePrecision.Unspecified : DatePrecision.Day,
        SourceQuoteStart = op.QuoteStart,
        SourceQuoteEnd = op.QuoteEnd,
    };

    // Models can copy the prompt's format label and outer quotes into the JSON text value.
    // Remove only that complete triple wrapper; quotes within a field remain meaningful content.
    private static string FactText(string text)
    {
        const string Prefix = "fact: \"";
        if (text.Length <= Prefix.Length || !text.StartsWith(Prefix, StringComparison.Ordinal) || !text.EndsWith('"')) return text;
        var inner = text[Prefix.Length..^1];
        var parts = inner.Split('|', 3, StringSplitOptions.TrimEntries);
        return parts.Length == 3 && parts.All(p => p.Length > 0) ? inner : text;
    }

    /// <summary>
    /// The end of the day an "until" names (a one-off: tonight's plan holds until the end of that day), in UTC; null when
    /// there is none or it is not a date.
    /// </summary>
    internal static DateTimeOffset? EndOfDay(string? until) =>
        DateTimeOffset.TryParse(until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day)
            ? new DateTimeOffset(day.Year, day.Month, day.Day, 23, 59, 59, TimeSpan.Zero)
            : null;

    /// <summary>The prompt's PLACE and THING in the library's entity vocabulary (LOCATION, OBJECT).</summary>
    internal static string EntityType(string type) => type.Trim().ToUpperInvariant() switch
    {
        "PLACE" => "LOCATION",
        "THING" => "OBJECT",
        "ORGANISATION" => "ORGANIZATION",
        var other => other.Replace(' ', '_'),
    };
}
