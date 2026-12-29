using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// The held-record pass (design 41, <c>IdentityResolutionOptions.HeldRecordPass</c>): at a session's end, each
/// unresolved-mention record the session left held is put to a decider (a reader of the whole session and the candidates'
/// first mentions), and a pick is linked through the HELD-FOLLOW path: an identity decision proposing the pick, with the record's
/// facts bound, confirmed by the review every later link takes. The record stays as its proof. Records are decided one at a
/// time in message order; a run that was already made for a record is never repeated.
/// </summary>
/// <remarks>
/// Numbering follows the offline tool that measured the method (<c>session_end_place.py</c>): all messages of the owner, across
/// sessions, by time then id, from 1; a session's number is its place among sessions ordered by their first message; its date is
/// that message's UTC day. A candidate counts only if its earliest evidence message is earlier than the record's, and only the
/// first of several candidates with the same earliest message.
/// </remarks>
internal sealed class HeldRecordPass : IHeldRecordPass
{
    private const string Actor = "system:held-record-pass";
    private const string KeyPrefix = "held-record-pass:";

    private readonly IdentityConfiguration _configuration;
    private readonly IIdentityDecisionRepository _decisions;
    private readonly IEntityRepository _entities;
    private readonly IFactRepository _facts;
    private readonly IHeldRecordDecider _decider;
    private readonly TimeProvider _clock;

    public HeldRecordPass(IdentityConfiguration configuration, IIdentityDecisionRepository decisions, IEntityRepository entities,
        IFactRepository facts, IHeldRecordDecider decider, TimeProvider clock)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _decider = decider ?? throw new ArgumentNullException(nameof(decider));
        _clock = clock ?? TimeProvider.System;
    }

    internal static string DecisionId(string recordId) => "held-record-pass-decision-" + Hash(recordId)[..32];

    internal static string OperationId(string recordId, string entityId) => "held-record-pass-" + Hash(recordId + "|" + entityId)[..32];

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public async Task<HeldRecordPassReport> RunAsync(string ownerId, string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        cancellationToken.ThrowIfCancellationRequested();
        var report = new Counts();
        if (!_decisions.SupportsHeldRecordPass) return report.ToReport();
        var options = _configuration.HeldRecordPass;
        var records = (await _decisions.ListSessionUnresolvedMentionsAsync(ownerId, sessionId, cancellationToken).ConfigureAwait(false))
            .Where(record => string.Equals(record.OwnerId, ownerId, StringComparison.Ordinal)).Take(options.MaxRecordsPerSession).ToArray();
        if (records.Length == 0) return report.ToReport();

        var messages = Number(await _decisions.ListOwnerMessagesAsync(ownerId, cancellationToken).ConfigureAwait(false));
        var numberOf = messages.ToDictionary(message => message.MessageId, message => message.Number, StringComparer.Ordinal);
        var evidence = await _decisions.GetEntityEvidenceMessageIdsAsync(
            records.SelectMany(record => record.CandidateIds).Distinct(StringComparer.Ordinal).ToArray(), ownerId, cancellationToken).ConfigureAwait(false);
        var entities = new Dictionary<string, Entity?>(StringComparer.Ordinal);
        var asked = 0;
        foreach (var record in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await _decisions.GetAsync(DecisionId(record.Id), ownerId, cancellationToken).ConfigureAwait(false) is not null)
            { report.SkippedExisting++; continue; }
            if (record.SourceMessageIds.Count == 0 || !numberOf.TryGetValue(record.SourceMessageIds[0], out var at)) { report.NoCandidate++; continue; }
            var home = messages[at - 1];
            var candidates = new List<HeldRecordCandidate>();
            var taken = new HashSet<int>();
            foreach (var id in record.CandidateIds)
            {
                if (!evidence.TryGetValue(id, out var evidenced)) continue;
                var numbers = evidenced.Select(message => numberOf.GetValueOrDefault(message)).Where(number => number > 0).Distinct().Order().ToArray();
                if (numbers.Length == 0 || numbers[0] >= at || taken.Contains(numbers[0])) continue;
                if (!entities.TryGetValue(id, out var entity))
                    entities[id] = entity = await _entities.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
                if (entity is null || !string.Equals(entity.OwnerId, ownerId, StringComparison.Ordinal)) continue;
                taken.Add(numbers[0]);
                var before = numbers.Where(number => number < at).ToArray();
                candidates.Add(new(id, entity.Name, entity.Type, numbers[0], before[^1], before.Length,
                    before.Any(number => messages[number - 1].SessionNumber == home.SessionNumber)));
            }
            if (candidates.Count == 0) { report.NoCandidate++; continue; }
            if (candidates.Count < options.MinCandidates) { report.BelowMinCandidates++; continue; }

            asked++;
            report.Asked++;
            var decision = await _decider.DecideAsync(new HeldRecordCase(record, at, home.SessionNumber, home.SessionDate, candidates, messages, asked),
                cancellationToken).ConfigureAwait(false);
            switch (decision.Outcome)
            {
                case HeldRecordOutcomes.Pick when decision.PickEntityId is { } pick && candidates.Any(c => c.EntityId == pick):
                    if (await LinkAsync(record, pick, home, decision, ownerId, cancellationToken).ConfigureAwait(false)) report.Linked++;
                    else report.Refused++;
                    break;
                case HeldRecordOutcomes.Pick: report.OffList++; break;
                case HeldRecordOutcomes.CannotTell: report.CannotTell++; break;
                case HeldRecordOutcomes.Unsure: report.Unsure++; break;
                case HeldRecordOutcomes.OffList: report.OffList++; break;
                case HeldRecordOutcomes.ReaderFailed: report.ReaderFailed++; break;
                default: report.None++; break;
            }
        }
        return report.ToReport();
    }

    /// <summary>Numbers the owner's messages by time then id, from 1; sessions by their first message, with its UTC date.</summary>
    private static IReadOnlyList<HeldRecordMessage> Number(IReadOnlyList<OwnerMessageText> stored)
    {
        var ordered = stored.OrderBy(message => message.TimestampUtc).ThenBy(message => message.MessageId, StringComparer.Ordinal).ToArray();
        var sessions = new Dictionary<string, (int Number, string Date)>(StringComparer.Ordinal);
        var numbered = new List<HeldRecordMessage>(ordered.Length);
        foreach (var message in ordered)
        {
            if (!sessions.TryGetValue(message.SessionId, out var session))
                sessions[message.SessionId] = session = (sessions.Count + 1, message.TimestampUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            numbered.Add(new(numbered.Count + 1, message.MessageId, session.Number, session.Date, message.Text));
        }
        return numbered;
    }

    /// <summary>
    /// The HELD-FOLLOW path: save a pending decision proposing the pick (the record's message as its source, its said name and type
    /// as the observation, its facts bound by role), then confirm it by review. A veto from either is a refusal; the record stays.
    /// </summary>
    private async Task<bool> LinkAsync(UnresolvedMention record, string pick, HeldRecordMessage home, HeldRecordDecision decision,
        string ownerId, CancellationToken cancellationToken)
    {
        var target = await _entities.GetByIdAsync(pick, cancellationToken).ConfigureAwait(false);
        if (target is null || !string.Equals(target.OwnerId, ownerId, StringComparison.Ordinal)) return false;
        var type = !string.IsNullOrWhiteSpace(record.SaidType) ? record.SaidType! : target.Type;
        var key = MemoryTripleCanonicalizer.CanonicalValue(record.Said);
        var bindings = new List<IdentityFactBinding>();
        foreach (var factId in record.FactIds.Distinct(StringComparer.Ordinal))
        {
            var fact = await _facts.GetByIdAsync(factId, cancellationToken).ConfigureAwait(false);
            if (fact is null || !string.Equals(fact.OwnerId, ownerId, StringComparison.Ordinal) || fact.InvalidatedAtUtc is not null) continue;
            if (!fact.SourceMessageIds.Intersect(record.SourceMessageIds, StringComparer.Ordinal).Any()) continue;
            if (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) == key) bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Subject });
            if (MemoryTripleCanonicalizer.CanonicalValue(fact.Object) == key) bindings.Add(new() { FactId = fact.FactId, Role = IdentityFactRole.Object });
        }
        var now = _clock.GetUtcNow();
        var observationKey = KeyPrefix + record.Id;
        var observation = new Entity
        {
            EntityId = "held-record-pass-observation-" + Hash(record.Id)[..32], OwnerId = ownerId, Name = record.Said, Type = type,
            Confidence = 1, SourceMessageIds = record.SourceMessageIds, CreatedAtUtc = record.SaidAtUtc ?? now,
        };
        try
        {
            var saved = await _decisions.SaveAsync(new IdentityDecisionWrite
            {
                Decision = new IdentityDecision
                {
                    DecisionId = DecisionId(record.Id), ObservationKey = observationKey, Status = IdentityDecisionKind.Pending,
                    PendingEntityIds = [pick], Policy = _configuration.PolicyFor(type), Observation = observation,
                    Context = new()
                    {
                        SourceMessageIds = record.SourceMessageIds,
                        Sources = [new() { SourceId = home.MessageId, Text = home.Text, OriginIds = [home.MessageId] }],
                    },
                    CreatedAtUtc = now, UpdatedAtUtc = now,
                },
                ExpectedCandidates = [new IdentityCandidate { Entity = target }],
                Bindings = bindings,
            }, ownerId, cancellationToken).ConfigureAwait(false);
            await _decisions.ReviewAsync(new IdentityReviewRequest
            {
                DecisionId = saved.DecisionId, OperationId = OperationId(record.Id, pick), ExpectedVersion = saved.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = pick, Actor = Actor,
                Reason = $"Held-record pass: record {record.Id}; {decision.Reason}",
            }, ownerId, includeShared: false, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private sealed class Counts
    {
        public int Asked, Linked, None, CannotTell, Unsure, OffList, Refused, ReaderFailed, NoCandidate, SkippedExisting, BelowMinCandidates;

        public HeldRecordPassReport ToReport() => new()
        {
            Asked = Asked, Linked = Linked, None = None, CannotTell = CannotTell, Unsure = Unsure, OffList = OffList, Refused = Refused,
            ReaderFailed = ReaderFailed, NoCandidate = NoCandidate, SkippedExisting = SkippedExisting, BelowMinCandidates = BelowMinCandidates,
        };
    }
}
