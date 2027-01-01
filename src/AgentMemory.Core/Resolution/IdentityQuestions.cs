using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// F07 USER-ROUTE (minimal; design 53, section 6.7): the owner's open identity questions and the owner's answers, recorded as reviews
/// by the owner (authority rank 5). A question groups the held person mentions (unresolved-mention records with candidates, no decision
/// yet, not answered) and the pending person decisions that share the owner, the canonical said form, the candidate set and the session.
/// Candidates are read at list time: the record's or decision's own, and the owner's live people who go by the said form, so a person an
/// earlier answer created is offered to later questions (no second split). Registered only by <c>AddIdentityQuestions()</c>.
/// </summary>
internal sealed class IdentityQuestions : IIdentityQuestions
{
    internal const string QuestionPrefix = "identity-question-";
    internal const string OperationPrefix = "identity-answer-";
    internal const string UserLinked = "user_linked";
    internal const string UserSomeoneElse = "user_someone_else";
    internal const string UserAnswerBy = "user";

    internal const string ActorNotOwner = "actor_not_owner";
    internal const string QuestionChanged = "question_changed";
    internal const string NotACandidate = "not_a_candidate";
    internal const string NotSupported = "not_supported";
    internal const string LinkRefused = "link_refused";
    internal const string ReviewRefused = "review_refused";

    private const int MaxHeldRead = 4096;
    private const int MaxPendingRead = 4096;
    private const int PendingPage = 256;
    private const int MaxLimit = 256;
    private const int LookupChunk = 512;
    // A decision holds at most this many proposals to reject (the review's bounded identity universe).
    private const int MaxRejects = 64;

    private readonly IdentityConfiguration _configuration;
    private readonly IIdentityDecisionRepository _decisions;
    private readonly IEntityRepository _entities;
    private readonly IFactRepository _facts;
    private readonly TimeProvider _clock;
    private readonly bool _active;
    private readonly bool _reopenClosesOnReview;

    public IdentityQuestions(IdentityConfiguration configuration, IIdentityDecisionRepository decisions, IEntityRepository entities,
        IFactRepository facts, TimeProvider clock, bool active = true,
        // F04 REOPEN (ExtractionOptions.ReopenClosesOnReview, opt-in): the answer's reviews ask for the closes relying on a moved link to be undone.
        bool reopenClosesOnReview = false)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _clock = clock ?? TimeProvider.System;
        _active = active;
        _reopenClosesOnReview = reopenClosesOnReview;
    }

    private bool Supported => _active && _decisions.SupportsIdentityQuestions;

    /// <summary>One held mention or pending decision a question stands for, with its group's key parts.</summary>
    internal sealed record Member(string Form, string Said, string SessionId, IReadOnlyList<string> BaseCandidates, string? OwnEntityId,
        OwnerHeldMention? Held, IdentityDecision? Pending, IReadOnlyList<string> SourceMessageIds, int Facts, DateTimeOffset? At, bool Prior);

    /// <summary>A question's members and its candidates (sorted ids), with its id.</summary>
    internal sealed record Group(string QuestionId, string Form, string SessionId, IReadOnlyList<string> Candidates, IReadOnlyList<Member> Members);

    /// <summary>The question id: owner, canonical said form, sorted candidate ids and session, hashed. Stable across reads.</summary>
    internal static string QuestionIdOf(string ownerId, string form, IReadOnlyList<string> sortedCandidates, string sessionId) =>
        QuestionPrefix + HeldRecordLink.Hash(JsonSerializer.Serialize(new object[] { ownerId, form, sortedCandidates, sessionId }))[..32];

    /// <summary>The operation key every review of one answer on one decision starts with.</summary>
    internal static string OperationStem(string answerOperationId, string decisionId) =>
        OperationPrefix + HeldRecordLink.Hash(answerOperationId + "|" + decisionId)[..32] + ":";

    /// <summary>One review's operation key: the answer's key, the decision, the action and the candidate. A retry makes the same key.</summary>
    internal static string ReviewOperation(string answerOperationId, string decisionId, IdentityReviewAction action, string candidateId) =>
        OperationStem(answerOperationId, decisionId) + action.ToString().ToLowerInvariant() + ":" + candidateId;

    private static bool IsPerson(string? type) => string.Equals(type?.Trim(), "PERSON", StringComparison.OrdinalIgnoreCase);

    private static string Canonical(string? value) => MemoryTripleCanonicalizer.CanonicalValue(value);

    public async Task<IReadOnlyList<IdentityQuestion>> ListOpenAsync(string ownerId, int limit = 50, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (limit is < 1 or > MaxLimit) throw new ArgumentOutOfRangeException(nameof(limit), "Open questions are listed 1 to 256 at a time.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!Supported) return [];
        var (groups, people) = await ReadGroupsAsync(ownerId, answerOperationId: null, cancellationToken).ConfigureAwait(false);
        return groups.Select(group => ToQuestion(group, people))
            .OrderByDescending(question => question.FactsAffected)
            .ThenByDescending(question => question.LastMentionedAtUtc ?? DateTimeOffset.MinValue)
            .ThenBy(question => question.QuestionId, StringComparer.Ordinal)
            .Take(limit).ToList();
    }

    private static IdentityQuestion ToQuestion(Group group, IReadOnlyDictionary<string, PersonNames> people) => new()
    {
        QuestionId = group.QuestionId, SaidForm = group.Members[0].Said, SessionId = group.SessionId,
        Candidates = [.. group.Candidates.Select(id => new IdentityQuestionCandidate { EntityId = id, Label = people.TryGetValue(id, out var person) ? person.Name : id })],
        HeldMentionIds = [.. group.Members.Where(m => m.Held is not null).Select(m => m.Held!.Mention.Id)],
        DecisionIds = [.. group.Members.Where(m => m.Pending is not null).Select(m => m.Pending!.DecisionId)],
        SourceMessageIds = [.. group.Members.SelectMany(m => m.SourceMessageIds).Distinct(StringComparer.Ordinal)],
        FactsAffected = group.Members.Sum(m => m.Facts),
        LastMentionedAtUtc = group.Members.Max(m => m.At),
    };

    /// <summary>
    /// The owner's groups. With <paramref name="answerOperationId"/> (an answer reads them again), the held mentions that very answer
    /// already placed are members too (marked <see cref="Member.Prior"/>), and the people it created are left out of the candidates read
    /// by name, so a retry, or an answer resumed after a failure, finds the question it was given.
    /// </summary>
    private async Task<(IReadOnlyList<Group> Groups, IReadOnlyDictionary<string, PersonNames> People)> ReadGroupsAsync(string ownerId,
        string? answerOperationId, CancellationToken cancellationToken)
    {
        var members = new List<Member>();
        var minted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in await _decisions.ListOwnerHeldMentionsAsync(ownerId, MaxHeldRead, cancellationToken).ConfigureAwait(false))
        {
            var record = row.Mention;
            if (!string.Equals(record.OwnerId, ownerId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(record.Said) ||
                record.SourceMessageIds.Count == 0) continue;
            // A person mention: said as a person, or said with no type (its candidates, read below, are people only).
            if (!string.IsNullOrWhiteSpace(record.SaidType) && !IsPerson(record.SaidType)) continue;
            var prior = answerOperationId is not null && row.HeldDecision is { } decided &&
                decided.LatestReview?.OperationId?.StartsWith(OperationStem(answerOperationId, decided.DecisionId), StringComparison.Ordinal) == true;
            if (!prior && (row.HeldDecision is not null || string.Equals(row.AnswerBy, UserAnswerBy, StringComparison.Ordinal))) continue;
            // A held decision this answer left pending (it failed part way) is listed with the pending decisions and resumed there.
            if (prior && row.HeldDecision!.Status == IdentityDecisionKind.Pending) continue;
            if (prior && row.HeldDecision!.Status == IdentityDecisionKind.New) minted.Add(row.HeldDecision.Observation.EntityId);
            members.Add(new Member(Canonical(record.Said), record.Said, row.SessionId, record.CandidateIds, null, row, null, record.SourceMessageIds,
                record.FactIds.Distinct(StringComparer.Ordinal).Count(), record.SaidAtUtc ?? row.MessageAtUtc, prior));
        }

        var pending = new List<IdentityDecision>();
        string? after = null;
        while (pending.Count < MaxPendingRead)
        {
            var page = await _decisions.ListPendingAsync(ownerId, PendingPage, after, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0) break;
            pending.AddRange(page);
            after = page[^1].DecisionId;
        }
        var people = pending.Where(decision => decision.Status == IdentityDecisionKind.Pending &&
                string.Equals(decision.Observation.OwnerId, ownerId, StringComparison.Ordinal) && IsPerson(decision.Observation.Type) &&
                !string.IsNullOrWhiteSpace(decision.Observation.Name))
            .DistinctBy(decision => decision.DecisionId, StringComparer.Ordinal)
            .Select(decision => (Decision: decision, Root: decision.Context.SourceMessageIds.Concat(decision.Observation.SourceMessageIds).FirstOrDefault()))
            .Where(item => !string.IsNullOrEmpty(item.Root)).ToList();
        var sources = new Dictionary<string, DecisionQuestionSource>(StringComparer.Ordinal);
        foreach (var chunk in people.Chunk(LookupChunk))
            foreach (var (id, source) in await _decisions.ReadDecisionQuestionSourcesAsync(
                chunk.ToDictionary(item => item.Decision.DecisionId, item => item.Root!, StringComparer.Ordinal), ownerId, cancellationToken).ConfigureAwait(false))
                sources[id] = source;
        foreach (var (decision, _) in people)
        {
            if (!sources.TryGetValue(decision.DecisionId, out var source) || string.IsNullOrEmpty(source.SessionId)) continue;
            members.Add(new Member(Canonical(decision.Observation.Name), decision.Observation.Name, source.SessionId, decision.PendingEntityIds,
                decision.Observation.EntityId, null, decision,
                [.. decision.Context.SourceMessageIds.Concat(decision.Observation.SourceMessageIds).Distinct(StringComparer.Ordinal)],
                source.BoundFacts, source.MessageAtUtc, Prior: false));
        }
        if (members.Count == 0) return ([], new Dictionary<string, PersonNames>(StringComparer.Ordinal));

        // The candidates, refreshed: the members' own, and every live person who goes by a member's said form.
        var found = new Dictionary<string, PersonNames>(StringComparer.Ordinal);
        foreach (var chunk in members.SelectMany(m => m.BaseCandidates).Distinct(StringComparer.Ordinal).Chunk(LookupChunk))
            foreach (var person in await _decisions.ListLivePeopleAsync(ownerId, chunk, [], cancellationToken).ConfigureAwait(false))
                found[person.EntityId] = person;
        foreach (var chunk in members.Select(m => m.Form).Distinct(StringComparer.Ordinal).Chunk(LookupChunk))
            foreach (var person in await _decisions.ListLivePeopleAsync(ownerId, [], chunk, cancellationToken).ConfigureAwait(false))
                found[person.EntityId] = person;
        var byForm = found.Values
            .SelectMany(person => person.Names.Append(person.Name).Select(Canonical).Where(form => form.Length > 0).Distinct(StringComparer.Ordinal)
                .Select(form => (Form: form, person.EntityId)))
            .ToLookup(item => item.Form, item => item.EntityId, StringComparer.Ordinal);

        var groups = new Dictionary<string, (string Form, string Session, IReadOnlyList<string> Candidates, List<Member> Members)>(StringComparer.Ordinal);
        foreach (var member in members.OrderBy(m => m.Held is null ? 1 : 0).ThenBy(m => m.At ?? DateTimeOffset.MaxValue)
                     .ThenBy(m => m.Held?.Mention.Id ?? m.Pending!.DecisionId, StringComparer.Ordinal))
        {
            var candidates = member.BaseCandidates.Where(found.ContainsKey).Concat(byForm[member.Form].Where(id => !minted.Contains(id)))
                .Where(id => !string.Equals(id, member.OwnEntityId, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (candidates.Count == 0) continue;
            var id = QuestionIdOf(ownerId, member.Form, candidates, member.SessionId);
            if (!groups.TryGetValue(id, out var group)) groups[id] = group = (member.Form, member.SessionId, candidates, []);
            group.Members.Add(member);
        }
        var result = groups.Select(pair => new Group(pair.Key, pair.Value.Form, pair.Value.Session, pair.Value.Candidates, pair.Value.Members));
        // A listing shows only the open members; an answer reads its own prior members as well.
        if (answerOperationId is null) result = result.Where(group => group.Members.Any(m => !m.Prior));
        return (result.ToList(), found);
    }

    public async Task<IdentityAnswerResult> AnswerAsync(IdentityAnswer answer, string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer.QuestionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer.Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(answer.OperationId);
        if (!Enum.IsDefined(answer.Kind)) throw new ArgumentException("An answer is same person or someone else.", nameof(answer));
        if (answer.Kind == IdentityAnswerKind.SamePerson) ArgumentException.ThrowIfNullOrWhiteSpace(answer.EntityId);
        cancellationToken.ThrowIfCancellationRequested();
        // A question is the owner's: only the owner's own answer carries the user's authority.
        if (!string.Equals(answer.Actor, ownerId, StringComparison.Ordinal)) return Refusal(ActorNotOwner);
        if (!Supported) return Refusal(NotSupported);

        var (groups, _) = await ReadGroupsAsync(ownerId, answer.OperationId, cancellationToken).ConfigureAwait(false);
        var group = groups.FirstOrDefault(g => string.Equals(g.QuestionId, answer.QuestionId, StringComparison.Ordinal));
        if (group is null)
        {
            // Every member placed by this very answer (a retry): nothing to do. Otherwise the question changed since it was listed.
            var placed = groups.SelectMany(g => g.Members).Count(m => m.Prior);
            return placed > 0 ? new IdentityAnswerResult { AlreadyApplied = placed, ClosesReopened = _reopenClosesOnReview ? 0 : null }
                : Refusal(QuestionChanged);
        }
        var open = group.Members.Where(m => !m.Prior).ToList();
        var already = group.Members.Count - open.Count;
        if (open.Count == 0) return new IdentityAnswerResult { AlreadyApplied = already, ClosesReopened = _reopenClosesOnReview ? 0 : null };
        if (answer.Kind == IdentityAnswerKind.SamePerson && !group.Candidates.Contains(answer.EntityId!, StringComparer.Ordinal))
            return Refusal(NotACandidate);

        // Someone else: one person for the whole question. A member this answer placed before names it; otherwise the first one applied makes it.
        var target = answer.Kind == IdentityAnswerKind.SamePerson ? answer.EntityId
            : group.Members.Where(m => m.Prior).Select(m => m.Held!.HeldDecision!)
                .Select(d => d.Status == IdentityDecisionKind.Confirmed ? d.ConfirmedEntityId : d.Observation.EntityId).FirstOrDefault(id => id is not null);
        var tally = new Tally { AlreadyApplied = already };
        var code = answer.Kind == IdentityAnswerKind.SamePerson ? UserLinked : UserSomeoneElse;
        var reason = $"Identity question {group.QuestionId}: the owner answered {(answer.Kind == IdentityAnswerKind.SamePerson ? "same person" : "someone else")}";
        foreach (var member in open)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (member.Held is { } held)
            {
                var placedOn = target is null
                    ? await SeparateHeldAsync(held, group.Candidates, answer.OperationId, ownerId, reason, tally, cancellationToken).ConfigureAwait(false)
                    : await LinkHeldAsync(held, target, answer.OperationId, ownerId, reason, tally, cancellationToken).ConfigureAwait(false);
                if (placedOn is null) continue;
                target ??= placedOn;
                try { await _decisions.RecordUserAnswerAsync(ownerId, held.Mention.Id, code, placedOn, cancellationToken).ConfigureAwait(false); }
                catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* The note is a record of the answer; the decision already holds it. */ }
            }
            else
            {
                var placedOn = target is null
                    ? await RejectEveryAsync(member.Pending!, answer.OperationId, ownerId, reason, member.Facts, tally, cancellationToken).ConfigureAwait(false)
                    : await ConfirmPendingAsync(member.Pending!, target, answer.OperationId, ownerId, reason, member.Facts, tally, cancellationToken).ConfigureAwait(false);
                target ??= placedOn;
            }
        }
        return new IdentityAnswerResult
        {
            Applied = tally.Applied, AlreadyApplied = tally.AlreadyApplied, Refused = tally.Codes.Count, RefusedCodes = tally.Codes,
            FactsBound = tally.FactsBound, ClosesReopened = _reopenClosesOnReview ? tally.ClosesReopened : null,
            EntityId = tally.Applied + tally.AlreadyApplied > 0 ? target : null,
        };
    }

    private static IdentityAnswerResult Refusal(string code) => new() { Refused = 1, RefusedCodes = [code] };

    private sealed class Tally
    {
        public int Applied, AlreadyApplied, FactsBound, ClosesReopened;
        public List<string> Codes { get; } = [];
    }

    private IdentityReviewRequest Request(IdentityDecision decision, IdentityReviewAction action, string candidate, string answerOperationId,
        string ownerId, string reason) => new()
    {
        DecisionId = decision.DecisionId, OperationId = ReviewOperation(answerOperationId, decision.DecisionId, action, candidate),
        ExpectedVersion = decision.Version, Action = action, CandidateEntityId = candidate, Actor = ownerId, Reason = reason,
        ReopenRelyingCloses = _reopenClosesOnReview,
    };

    /// <summary>Same person, a held mention: the held-record link to <paramref name="target"/>, confirmed by the owner. The target, or null when refused.</summary>
    private async Task<string?> LinkHeldAsync(OwnerHeldMention held, string target, string answerOperationId, string ownerId, string reason,
        Tally tally, CancellationToken cancellationToken)
    {
        var record = held.Mention;
        var link = new HeldRecordLink(_decisions, _entities, _facts, _configuration);
        if (await link.TargetsAsync([target], ownerId, cancellationToken).ConfigureAwait(false) is not [var entity]) { tally.Codes.Add(LinkRefused); return null; }
        var bindings = await link.BindingsAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var observation = HeldRecordLink.Observation(record, HeldRecordLink.TypeOf(record, entity), ownerId, now);
        try
        {
            var saved = await link.SaveAsync(record, [entity], observation, bindings, record.SourceMessageIds[0], held.MessageText, now, ownerId,
                cancellationToken).ConfigureAwait(false);
            var reviewed = await _decisions.ReviewAsync(Request(saved, IdentityReviewAction.Confirm, target, answerOperationId, ownerId, reason),
                ownerId, includeShared: false, cancellationToken).ConfigureAwait(false);
            if (reviewed.RefusedCode is { } refused)
            {
                await link.WithdrawAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
                tally.Codes.Add(refused);
                return null;
            }
            tally.Applied++;
            tally.FactsBound += bindings.Select(b => b.FactId).Distinct(StringComparer.Ordinal).Count();
            tally.ClosesReopened += reviewed.ClosesReopened;
            return target;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            await link.WithdrawAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
            tally.Codes.Add(LinkRefused);
            return null;
        }
    }

    /// <summary>
    /// Someone else, a held mention: the held-record decision with every candidate pending, then the owner rejects each one still pending,
    /// so the mention is a person of its own with its facts bound. The new person, or null when refused.
    /// </summary>
    private async Task<string?> SeparateHeldAsync(OwnerHeldMention held, IReadOnlyList<string> candidates, string answerOperationId, string ownerId,
        string reason, Tally tally, CancellationToken cancellationToken)
    {
        var record = held.Mention;
        var link = new HeldRecordLink(_decisions, _entities, _facts, _configuration);
        var targets = new List<Entity>();
        foreach (var id in candidates)
            if (await _entities.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } entity &&
                string.Equals(entity.OwnerId, ownerId, StringComparison.Ordinal)) targets.Add(entity);
        var type = !string.IsNullOrWhiteSpace(record.SaidType) ? record.SaidType! : targets.FirstOrDefault()?.Type ?? "PERSON";
        var bindings = await link.BindingsAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var observation = HeldRecordLink.Observation(record, type, ownerId, now);
        try
        {
            var current = await link.SaveAsync(record, targets, observation, bindings, record.SourceMessageIds[0], held.MessageText, now, ownerId,
                cancellationToken).ConfigureAwait(false);
            for (var step = 0; current.Status == IdentityDecisionKind.Pending && current.PendingEntityIds.Count > 0 && step < MaxRejects; step++)
            {
                var reviewed = await _decisions.ReviewAsync(Request(current, IdentityReviewAction.Reject, current.PendingEntityIds[0], answerOperationId,
                    ownerId, reason), ownerId, includeShared: false, cancellationToken).ConfigureAwait(false);
                if (reviewed.RefusedCode is { } refused)
                {
                    await link.WithdrawAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
                    tally.Codes.Add(refused);
                    return null;
                }
                tally.ClosesReopened += reviewed.ClosesReopened;
                current = reviewed.CurrentDecision;
            }
            if (current.Status != IdentityDecisionKind.New) { tally.Codes.Add(ReviewRefused); return null; }
            tally.Applied++;
            tally.FactsBound += bindings.Select(b => b.FactId).Distinct(StringComparer.Ordinal).Count();
            return current.Observation.EntityId;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Only a decision no review has touched is withdrawn; one the owner already reviewed in part stays, pending, and is asked again.
            await link.WithdrawAsync(record, ownerId, cancellationToken).ConfigureAwait(false);
            tally.Codes.Add(LinkRefused);
            return null;
        }
    }

    /// <summary>Same person, a pending decision: the owner confirms it to <paramref name="target"/>. The target, or null when refused.</summary>
    private async Task<string?> ConfirmPendingAsync(IdentityDecision listed, string target, string answerOperationId, string ownerId, string reason,
        int facts, Tally tally, CancellationToken cancellationToken)
    {
        try
        {
            var current = await _decisions.GetAsync(listed.DecisionId, ownerId, cancellationToken).ConfigureAwait(false);
            if (current is null || current.Status != IdentityDecisionKind.Pending) { tally.Codes.Add(ReviewRefused); return null; }
            var reviewed = await _decisions.ReviewAsync(Request(current, IdentityReviewAction.Confirm, target, answerOperationId, ownerId, reason),
                ownerId, includeShared: false, cancellationToken).ConfigureAwait(false);
            if (reviewed.RefusedCode is { } refused) { tally.Codes.Add(refused); return null; }
            if (reviewed.AlreadyApplied) tally.AlreadyApplied++;
            else { tally.Applied++; tally.FactsBound += facts; tally.ClosesReopened += reviewed.ClosesReopened; }
            return target;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            tally.Codes.Add(ReviewRefused);
            return null;
        }
    }

    /// <summary>
    /// Someone else, a pending decision: the owner rejects each candidate still pending, so its observation is a person of its own. The
    /// new person, or null when refused.
    /// </summary>
    private async Task<string?> RejectEveryAsync(IdentityDecision listed, string answerOperationId, string ownerId, string reason, int facts,
        Tally tally, CancellationToken cancellationToken)
    {
        try
        {
            var current = await _decisions.GetAsync(listed.DecisionId, ownerId, cancellationToken).ConfigureAwait(false);
            if (current is null || current.Status != IdentityDecisionKind.Pending) { tally.Codes.Add(ReviewRefused); return null; }
            for (var step = 0; current.Status == IdentityDecisionKind.Pending && current.PendingEntityIds.Count > 0 && step < MaxRejects; step++)
            {
                var reviewed = await _decisions.ReviewAsync(Request(current, IdentityReviewAction.Reject, current.PendingEntityIds[0], answerOperationId,
                    ownerId, reason), ownerId, includeShared: false, cancellationToken).ConfigureAwait(false);
                if (reviewed.RefusedCode is { } refused) { tally.Codes.Add(refused); return null; }
                tally.ClosesReopened += reviewed.ClosesReopened;
                current = reviewed.CurrentDecision;
            }
            if (current.Status != IdentityDecisionKind.New) { tally.Codes.Add(ReviewRefused); return null; }
            tally.Applied++;
            tally.FactsBound += facts;
            return current.Observation.EntityId;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            tally.Codes.Add(ReviewRefused);
            return null;
        }
    }
}
