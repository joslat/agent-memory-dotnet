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

        internal async Task<(IReadOnlyList<Fact> Facts, IReadOnlyList<(Fact Fact, double Score)> Scores)> ApplyAsync(
            IReadOnlyList<Fact> facts, IReadOnlyList<(Fact Fact, double Score)> scores, CancellationToken cancellationToken)
        {
            if (_failed || facts.Count == 0) return (facts, scores);
            var started = _trace is null ? 0 : IdentityTrace.Start();
            var unread = facts.Select(f => f.FactId).Where(id => !string.IsNullOrWhiteSpace(id) && !_apart.ContainsKey(id))
                .Distinct(StringComparer.Ordinal).ToList();
            try
            {
                foreach (var chunk in unread.Chunk(64))
                {
                    var subjects = await _decisions.ReadSubjectIdentitiesAsync(chunk, _ownerId, cancellationToken).ConfigureAwait(false);
                    foreach (var id in chunk)
                        _apart[id] = subjects.TryGetValue(id, out var bound) && bound.Count > 0
                            && bound.All(identity => IdentityPolicy.KeysConflict(identity.Keys, _keys, _policy));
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

    /// <summary>The filter for this recall, or null (no hint, no complete key, identity off, no decision store).</summary>
    private AskedIdentityFilter? AskedIdentityFor(RecallRequest request, MemoryScope? scope, RecallTrace? trace = null)
    {
        if (request.AskedIdentity is not { Keys.Count: > 0 } asked || _identityDecisions is null) return null;
        if (_identity?.KeyPolicyFor(asked.Type) is not { } policy || policy.IdentityProperties.Count == 0) return null;
        return new AskedIdentityFilter(_identityDecisions, asked.Keys, policy, scope?.OwnerId, _logger, trace);
    }
}
