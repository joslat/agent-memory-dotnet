using System.Diagnostics;
using System.Globalization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private int _evidenceEditorMissingWarned;

    /// <summary>
    /// EVIDENCE-EDITOR (<see cref="RecallOptions.ContestedEvidenceEditor"/>): on a question that names a contested person,
    /// the identity reader writes the evidence for the question from every recalled line, the sessions they come from and
    /// the sessions that say a person, place or group the question names (<see cref="ContestedEvidenceEditor"/>), and its
    /// lines become the recalled context. Reads: the people's names, the refused same-name records of the people the question
    /// names, the stored entities named by its other capitalised words (at most <see
    /// cref="ContestedEvidenceEditor.MaxEntityLookups"/>), the lines' source messages, the sessions found by name, and each
    /// session shown; one call. None when no adjudicator is
    /// registered, the question names no contested person, the store cannot list its people, or the latency budget is
    /// spent. Any failure, a reply it cannot read or a reply with no lines leaves the context unchanged.
    /// <para><paramref name="everyQuestion"/> (<see cref="RecallOptions.EvidenceEditorEveryQuestion"/>): every question with
    /// recalled lines is edited, whether or not it names a contested person. <paramref name="nameHop"/> (<see
    /// cref="RecallOptions.EvidenceEditorNameHop"/>): the sessions that say a stored name the recalled facts say are shown
    /// too (<see cref="HopNamesAsync"/>). <paramref name="hopByQuestion"/> (<see cref="RecallOptions.EvidenceEditorHopByQuestion"/>):
    /// those sessions are ranked by the question's words (<see cref="ContestedEvidenceEditor.RankWords"/>), not by date.</para>
    /// </summary>
    private async Task<MemoryContext> EditContestedEvidenceAsync(string question, MemoryContext context, MemoryScope? scope,
        CancellationToken cancellationToken, TimeSpan? remaining, bool everyQuestion = false, bool nameHop = false,
        bool hopByQuestion = false, RecallTrace? trace = null)
    {
        if (_lineJudge is null)
        {
            if (Interlocked.Exchange(ref _evidenceEditorMissingWarned, 1) == 0)
                _logger.LogWarning(
                    "RecallOptions.ContestedEvidenceEditor is on but no IIdentityAdjudicator is registered, so no evidence "
                    + "is edited. Register an identity adjudicator (evidence-based identity with a chat client) or turn the "
                    + "option off.");
            return context;
        }
        if (string.IsNullOrWhiteSpace(question) || scope?.OwnerId is not { Length: > 0 } owner) return context;
        if (remaining is { } left && left <= TimeSpan.Zero) return context;
        var words = ContestedEvidenceEditor.QuestionWords(question);
        if (words.Count == 0 && !everyQuestion) return context;

        using var expiry = remaining is not null ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        var started = trace is null ? 0 : IdentityTrace.Start();
        try
        {
            var page = await TimedAsync("memory.recall.evidence_editor.people", () => _longTerm.GetPersonNamesPageAsync(
                PersonMentions.MaxPeopleRead, scope, token)).ConfigureAwait(false);
            // A bound reached may hide a namesake: the store cannot tell who is contested, so nothing is edited.
            if (page.BoundReached) return context;
            var people = page.People;
            var held = words.Where(w => ContestedEvidenceEditor.Holders(w, people).Count > 0).ToHashSet(StringComparer.Ordinal);
            if (held.Count == 0 && !everyQuestion) return context;
            IReadOnlySet<string> refused = new HashSet<string>(StringComparer.Ordinal);
            var holders = held.SelectMany(w => ContestedEvidenceEditor.Holders(w, people)).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).Take(32).ToList();
            if (_identityDecisions is not null && holders.Count > 0)
            {
                var records = await TimedAsync("memory.recall.evidence_editor.refused",
                    () => _identityDecisions.ListRefusedNameRecordsAsync(holders, owner, token)).ConfigureAwait(false);
                if (records is not null) refused = ContestedEvidenceEditor.Refused(records, people);
            }
            var contested = ContestedEvidenceEditor.Contested(held, people, refused);
            Activity.Current?.SetTag("memory.recall.evidence_editor.contested", contested.Count);
            if (contested.Count == 0 && !everyQuestion) return context;
            var lines = ContestedEvidenceEditor.Lines(context);
            Activity.Current?.SetTag("memory.recall.evidence_editor.lines", lines.Count);
            if (lines.Count == 0) return context;

            // The sessions said by name: those saying a person the question names, or a stored place or group it names.
            var said = held.Order(StringComparer.Ordinal).ToList();
            foreach (var name in ContestedEvidenceEditor.QuestionNames(question).Take(ContestedEvidenceEditor.MaxEntityLookups))
            {
                var word = name.ToLowerInvariant();
                if (said.Contains(word)) continue;
                var named = await TimedAsync("memory.recall.evidence_editor.entity", () => _longTerm.GetEntitiesByNameAsync(
                    name, includeAliases: true, scope, token)).ConfigureAwait(false);
                if (named is { Count: > 0 }) said.Add(word);
            }
            var hop = nameHop
                ? await HopNamesAsync(lines, said, people, scope, token).ConfigureAwait(false)
                : (IReadOnlyList<string>)[];
            if (nameHop) Activity.Current?.SetTag("memory.recall.evidence_editor.hop_names", hop.Count);
            var sessions = await EditorSessionsAsync(lines, said, hop, owner, context.SessionId, token,
                hopByQuestion ? ContestedEvidenceEditor.RankWords(question) : null).ConfigureAwait(false);
            Activity.Current?.SetTag("memory.recall.evidence_editor.sessions", sessions.Count);
            var reply = await TimedAsync("memory.recall.evidence_editor", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = ContestedEvidenceEditor.Instructions,
                DataJson = ContestedEvidenceEditor.Data(question, lines, sessions),
                MaxOutputTokens = ContestedEvidenceEditor.OutputTokens,
                VerdictReply = true,
                ReasoningEffort = Microsoft.Extensions.AI.ReasoningEffort.Low,
            }, token)).ConfigureAwait(false);
            var edited = ContestedEvidenceEditor.Parse(reply);
            Activity.Current?.SetTag("memory.recall.evidence_editor.written", edited?.Count ?? -1);
            if (edited is not { Count: > 0 })
            {
                // TRACE-2b: the editor ran and the context stays: its facts are kept.
                if (trace is not null)
                    trace.Emit(IdentityTraceStage.Judge, "ContestedEvidenceEditor", "kept", inputIds: RecallTrace.FactIds(context),
                        outputIds: RecallTrace.FactIds(context),
                        reasonCodes: [edited is null ? "unreadable_reply" : "no_evidence_written", "lines:" + lines.Count, "sessions:" + sessions.Count],
                        started: started);
                return context;
            }
            // TRACE-2b: the editor's lines replace every recalled line (the facts included): the facts it was shown leave, with the
            // reason, and what it wrote is text, so no id is kept.
            if (trace is not null)
            {
                var shown = RecallTrace.FactIds(context);
                trace.Emit(IdentityTraceStage.Judge, "ContestedEvidenceEditor", "edited", inputIds: shown, outputIds: [],
                    reasonCodes: ["facts_replaced_by_edited_lines", "edited_lines:" + edited.Count, "lines:" + lines.Count,
                        "sessions:" + sessions.Count, "contested:" + contested.Count],
                    started: started);
                foreach (var id in shown)
                    trace.Emit(IdentityTraceStage.Judge, "ContestedEvidenceEditor", "dropped", inputIds: [id],
                        reasonCodes: ["replaced_by_edited_evidence"]);
            }
            return ContestedEvidenceEditor.Apply(context, edited);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.evidence_editor.expired", true);
            trace?.Emit(IdentityTraceStage.Judge, "ContestedEvidenceEditor", "expired", inputIds: RecallTrace.FactIds(context),
                outputIds: RecallTrace.FactIds(context), reasonCodes: ["latency_budget_spent", "kept_all"], started: started);
            return context;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "The evidence editor failed; the recalled context is kept as it was.");
            trace?.Emit(IdentityTraceStage.Judge, "ContestedEvidenceEditor", "failed", inputIds: RecallTrace.FactIds(context),
                outputIds: RecallTrace.FactIds(context), reasonCodes: ["editor_failed", "kept_all"], started: started);
            return context;
        }
    }

    /// <summary>
    /// EDITOR-HOP: the stored names the recalled facts say and the question does not (<paramref name="said"/>), folded: the
    /// facts' capitalised words, most said first, that a person holds (no read) or that a stored entity is named by (a name
    /// lookup, at most <see cref="ContestedEvidenceEditor.MaxHopLookups"/>), at most <see
    /// cref="ContestedEvidenceEditor.MaxHopNames"/>.
    /// </summary>
    private async Task<IReadOnlyList<string>> HopNamesAsync(IReadOnlyList<ContestedEvidenceEditor.Line> lines,
        IReadOnlyList<string> said, IReadOnlyList<PersonIdentity> people, MemoryScope? scope, CancellationToken token)
    {
        var found = new List<string>();
        var lookups = 0;
        var candidates = ContestedEvidenceEditor.HopCandidates(lines.Where(l => l.Fact).Select(l => l.Text),
            said.ToHashSet(StringComparer.Ordinal));
        foreach (var word in candidates)
        {
            if (found.Count == ContestedEvidenceEditor.MaxHopNames) break;
            var folded = word.ToLowerInvariant();
            if (found.Contains(folded)) continue;
            if (ContestedEvidenceEditor.Holders(folded, people).Count > 0) { found.Add(folded); continue; }
            if (lookups++ == ContestedEvidenceEditor.MaxHopLookups) break;
            var named = await TimedAsync("memory.recall.evidence_editor.hop_entity", () => _longTerm.GetEntitiesByNameAsync(
                word, includeAliases: true, scope, token)).ConfigureAwait(false);
            if (named is { Count: > 0 }) found.Add(folded);
        }
        return found;
    }

    /// <summary>
    /// EVIDENCE-EDITOR: the sessions shown, in the order they were spoken: first those the lines' source messages were said
    /// in, then the owner's sessions that say one of <paramref name="said"/> (most recent first), then (EDITOR-HOP) at most
    /// <see cref="ContestedEvidenceEditor.MaxHopSessions"/> more that say one of <paramref name="hop"/> (most recent first),
    /// until <see cref="ContestedEvidenceEditor.MaxSessions"/> sessions or <see cref="ContestedEvidenceEditor.MaxSessionChars"/>
    /// characters of the owner's own messages. None without a message store.
    /// </summary>
    private async Task<IReadOnlyList<ContestedEvidenceEditor.Session>> EditorSessionsAsync(
        IReadOnlyList<ContestedEvidenceEditor.Line> lines, IReadOnlyList<string> said, IReadOnlyList<string> hop, string owner,
        string currentSessionId, CancellationToken token, IReadOnlyList<string>? rankWords = null)
    {
        if (_messages is null) return [];
        var ids = new List<string>();
        var sources = lines.SelectMany(l => l.SourceMessageIds).Distinct(StringComparer.Ordinal).Take(200).ToList();
        if (sources.Count > 0)
        {
            var read = await TimedAsync("memory.recall.evidence_editor.sources",
                () => _messages.GetByIdsAsync(sources, token)).ConfigureAwait(false);
            ids.AddRange(read.OrderBy(m => m.TimestampUtc).Select(m => m.SessionId));
        }
        if (_shortTerm is IOwnerPastMessageSearch search && !string.IsNullOrWhiteSpace(currentSessionId))
        {
            // A question that names no one (EDITOR-ALLQ) has no name to search: its lines' sessions are shown alone.
            if (said.Count > 0)
                ids.AddRange(await TimedAsync("memory.recall.evidence_editor.by_name", () => search.FindOwnerSessionsSayingAsync(
                    owner, currentSessionId, said, ContestedEvidenceEditor.MaxNameSessions, token)).ConfigureAwait(false));
            if (hop.Count > 0)
            {
                var have = ids.Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
                var window = Math.Min(ContestedEvidenceEditor.MaxHopSessions + have.Count, ContestedEvidenceEditor.MaxNameSessions);
                // HOP-RANK: ranked by the question's words, so the one session of a much-said name that answers it is not
                // cut by date; otherwise the most recent.
                var more = rankWords is not null
                    ? await TimedAsync("memory.recall.evidence_editor.by_hop_ranked", () => search.FindOwnerSessionsSayingRankedAsync(
                        owner, currentSessionId, hop, rankWords, window, token)).ConfigureAwait(false)
                    : await TimedAsync("memory.recall.evidence_editor.by_hop", () => search.FindOwnerSessionsSayingAsync(
                        owner, currentSessionId, hop, window, token)).ConfigureAwait(false);
                ids.AddRange(more.Where(id => !have.Contains(id)).Take(ContestedEvidenceEditor.MaxHopSessions));
            }
        }

        var shown = new List<(DateTimeOffset At, ContestedEvidenceEditor.Session Session)>();
        var chars = 0;
        foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
        {
            if (shown.Count == ContestedEvidenceEditor.MaxSessions || chars >= ContestedEvidenceEditor.MaxSessionChars) break;
            var messages = (await TimedAsync("memory.recall.evidence_editor.session",
                    () => _messages.GetAllBySessionAsync(id, token)).ConfigureAwait(false))
                .Where(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(m.Content))
                .OrderBy(m => m.TimestampUtc).ToList();
            if (messages.Count == 0) continue;
            chars += messages.Sum(m => m.Content.Length);
            shown.Add((messages[0].TimestampUtc, new(
                messages[0].TimestampUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                messages.Select(m => m.Content.Trim()).ToList())));
        }
        return shown.OrderBy(s => s.At).Select(s => s.Session).ToList();
    }
}
