using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// <see cref="Abstractions.Options.ExtractionOptions.HostKeyedClosings"/>: identity authority over a writer's
/// correction. A named close of a stored fact for a new one is kept back when the two facts' subjects are bound to different
/// identities whose host-verified keys conflict, as the identity policy judges a join: the host has proved two people, so
/// one's change is not the other's correction. No keys on either side, one shared identity, or an unreadable binding: the
/// close goes on as before.
/// </summary>
internal sealed class KeyedClosingGuard
{
    private readonly IdentityIngestion _identity;
    private readonly ILogger _logger;

    internal KeyedClosingGuard(IdentityIngestion identity, ILogger logger)
    {
        _identity = identity;
        _logger = logger;
    }

    /// <summary>True when <paramref name="stored"/> must stay live beside <paramref name="written"/>: their subjects are different, host-keyed people.</summary>
    internal async Task<bool> KeepsBothAsync(Fact stored, Fact written, string? ownerId, CancellationToken cancellationToken)
    {
        var traced = _identity.Traces;
        var start = traced ? IdentityTrace.Start() : 0;
        if (_identity.Decisions is not { } decisions)
        {
            if (traced) Trace(stored, written, ownerId, "not_read", "no_decision_store", [], start);
            return false;
        }
        IReadOnlyDictionary<string, IReadOnlyList<SubjectIdentity>> subjects;
        try
        {
            subjects = await decisions.ReadSubjectIdentitiesAsync([stored.FactId, written.FactId], ownerId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            if (traced) Trace(stored, written, ownerId, "not_read", "read_unsupported", [], start);
            return false;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Memory writer: reading whom '{Stored}' and '{Written}' are about failed; the close is judged as before.",
                stored.FactId, written.FactId);
            if (traced) Trace(stored, written, ownerId, "not_read", "read_failed", [], start);
            return false;
        }
        if (!subjects.TryGetValue(stored.FactId, out var before) || !subjects.TryGetValue(written.FactId, out var now))
        {
            if (traced) Trace(stored, written, ownerId, "closes", "subjects_missing", [], start);
            return false;
        }
        // One identity on both sides: the same person, whatever else either holds.
        if (before.Any(old => now.Any(current => string.Equals(old.EntityId, current.EntityId, StringComparison.Ordinal))))
        {
            if (traced) Trace(stored, written, ownerId, "closes", "same_identity", EntityIds(before, now), start);
            return false;
        }
        var apart = before.Any(old => now.Any(current => IdentityPolicy.KeysConflict(old.Keys, current.Keys,
            _identity.PolicyFor(current.Type.Length > 0 ? current.Type : old.Type))));
        if (apart)
            _logger.LogDebug("Memory writer: '{Stored}' and '{Written}' are about people the host keys apart; both stay live (KEYED-CLOSE).",
                stored.FactId, written.FactId);
        if (traced)
            Trace(stored, written, ownerId, apart ? "kept_both" : "closes", apart ? "keys_conflict" : "keys_agree_or_absent",
                EntityIds(before, now), start);
        return apart;
    }

    private static string[] EntityIds(IReadOnlyList<SubjectIdentity> before, IReadOnlyList<SubjectIdentity> now) =>
        [.. before.Concat(now).Select(s => s.EntityId).Distinct(StringComparer.Ordinal)];

    private void Trace(Fact stored, Fact written, string? ownerId, string decision, string code, IReadOnlyList<string> entityIds, long start) =>
        _identity.TraceKeyedClose(ownerId, decision, code, [stored.FactId, written.FactId], entityIds, start);
}
