using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    /// <summary>
    /// <see cref="RecallRequest.AskedIdentity"/>: one recall's filter. Each fact's subject identities are read
    /// once (64 at a time) and kept; a fact leaves when every identity its subject is bound to holds keys that conflict
    /// with the asked keys by the policy's own veto (<see cref="IdentityPolicy.KeysConflict"/>).
    /// </summary>
    private sealed class AskedIdentityFilter
    {
        private readonly IIdentityDecisionRepository _decisions;
        private readonly IReadOnlyList<VerifiedIdentityKey> _keys;
        private readonly EntityIdentityPolicy _policy;
        private readonly string? _ownerId;
        private readonly ILogger _logger;
        private readonly Dictionary<string, bool> _apart = new(StringComparer.Ordinal);
        private readonly RecallTrace? _trace;
        private readonly HashSet<string> _apartIdentities = new(StringComparer.Ordinal);
        private readonly HashSet<string> _apartMessages = new(StringComparer.Ordinal);
        private readonly HashSet<string> _keptMessages = new(StringComparer.Ordinal);
        private bool _failed;

        internal AskedIdentityFilter(IIdentityDecisionRepository decisions, IReadOnlyList<VerifiedIdentityKey> keys,
            EntityIdentityPolicy policy, string? ownerId, ILogger logger, RecallTrace? trace = null)
        {
            _trace = trace;
            _decisions = decisions;
            _keys = keys;
            _policy = policy;
            _ownerId = ownerId;
            _logger = logger;
        }

        internal int Removed { get; private set; }

        /// <summary>The items of the non-fact lanes the host's keys set apart, from what <see cref="ApplyAsync"/> has read.</summary>
        internal IReadOnlyList<LaneGate.Drop> Veto(MemoryContext context) =>
            LaneGate.KeyedVeto(context, _apartIdentities, _apartMessages, _keptMessages);

        internal async Task<(IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores)> ApplyAsync(
            IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, CancellationToken cancellationToken)
        {
            if (_failed || facts.Count == 0) return (facts, scores);
            var started = _trace is null ? 0 : IdentityTrace.Start();
            var unread = facts.Select(f => f.FactId).Where(id => !string.IsNullOrWhiteSpace(id) && !_apart.ContainsKey(id))
                .Distinct(StringComparer.Ordinal).ToList();
            try
            {
                var byId = facts.Where(f => !string.IsNullOrWhiteSpace(f.FactId)).GroupBy(f => f.FactId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                foreach (var chunk in unread.Chunk(64))
                {
                    var subjects = await _decisions.ReadSubjectIdentitiesAsync(chunk, _ownerId, cancellationToken).ConfigureAwait(false);
                    foreach (var id in chunk)
                    {
                        _apart[id] = subjects.TryGetValue(id, out var bound) && bound.Count > 0
                            && bound.All(identity => IdentityPolicy.KeysConflict(identity.Keys, _keys, _policy));
                        // OneGateEveryLane reads these back; what the fact pass read is all the other lanes use.
                        if (subjects.TryGetValue(id, out var identities))
                            foreach (var identity in identities.Where(i => IdentityPolicy.KeysConflict(i.Keys, _keys, _policy)))
                                _apartIdentities.Add(identity.EntityId);
                        if (byId.TryGetValue(id, out var fact))
                            (_apart[id] ? _apartMessages : _keptMessages).UnionWith(fact.SourceMessageIds);
                    }
                }
            }
            catch (NotSupportedException)
            {
                _failed = true;
                return (facts, scores);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                _failed = true;
                _logger.LogWarning(error, "Recall: reading whom the recalled facts are about failed; no fact is removed by the asked keys.");
                return (facts, scores);
            }
            bool Apart(Fact fact) => !string.IsNullOrWhiteSpace(fact.FactId) && _apart.GetValueOrDefault(fact.FactId);
            var kept = facts.Where(f => !Apart(f)).ToArray();
            if (kept.Length == facts.Count)
            {
                _trace?.Emit(IdentityTraceStage.Judge, "KeyedRecall", "kept_all", inputIds: RecallTrace.Ids(facts),
                    outputIds: RecallTrace.Ids(facts), started: started);
                return (facts, scores);
            }
            _trace?.Emit(IdentityTraceStage.Judge, "KeyedRecall", "dropped", inputIds: RecallTrace.Ids(facts),
                outputIds: RecallTrace.Ids(kept), reasonCodes: ["keyed_apart"], started: started);
            Removed += facts.Count - kept.Length;
            return (kept, scores.Where(s => !Apart(s.Fact)).ToArray());
        }
    }

    /// <summary>
    /// <see cref="RecallProofOptions.OneGateEveryLane"/>: the keyed veto on the lanes the fact filter did not reach. The
    /// context without the entities, relationships and messages that belong to an identity the host's keys set apart
    /// (<see cref="LaneGate.KeyedVeto"/>), one trace record for each item dropped. Nothing is read: the fact pass's own reads
    /// are used. The same context when the fact pass read nothing, or nothing is set apart.
    /// </summary>
    private MemoryContext ApplyKeyedVetoToLanes(AskedIdentityFilter? filter, MemoryContext context, RecallTrace? trace)
    {
        if (filter is null) return context;
        var drops = filter.Veto(context);
        if (drops.Count == 0) return context;
        foreach (var drop in drops)
            trace?.Emit(IdentityTraceStage.Judge, "LaneGate", "dropped", inputIds: [drop.Id],
                reasonCodes: ["gate:keyed", "lane:" + drop.Lane]);
        return LaneGate.Without(context, drops);
    }

    /// <summary>The filter for this recall, or null (no hint, no complete key, identity off, no decision store).</summary>
    private AskedIdentityFilter? AskedIdentityFor(RecallRequest request, MemoryScope? scope, RecallTrace? trace = null)
    {
        if (request.AskedIdentity is not { Keys.Count: > 0 } asked || _identityDecisions is null) return null;
        if (_identity?.KeyPolicyFor(asked.Type) is not { } policy || policy.IdentityProperties.Count == 0) return null;
        return new AskedIdentityFilter(_identityDecisions, asked.Keys, policy, scope?.OwnerId, _logger, trace);
    }
}
