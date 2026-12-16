using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // At most one graph route can supply the requested answer. Track that
    // route and the hits it verified, including those already in the prompt.
    private sealed class RankedRoleCheck(IRelatedPersonRepository repository)
    {
        internal IRelatedPersonRepository Repository { get; } = repository;
        internal string? RoleId { get; set; }
        internal string? DirectActivityId { get; set; }
        internal IReadOnlyList<Fact> Activities { get; set; } = [];
    }

    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> CheckRankedRolesAsync(
        RankedRoleCheck proof, string question, IReadOnlyList<Fact> ranked,
        (IReadOnlyList<Fact> Added, Fact[] Removed) result, string owner, TimeSpan? remaining,
        CancellationToken cancellationToken = default)
    {
        string? words = null;
        bool AskedAbout(Fact f)
        {
            if (f.FactId == proof.RoleId) return true;
            words ??= " " + string.Join(' ', PersonMentions.Tokens(question).Take(512).Select(t => t.Word)) + " ";
            return words.Contains(" " + PersonMentions.Key(f.Object) + " ", StringComparison.Ordinal) ||
                words.Contains(" " + PersonMentions.Key(f.Subject) + " ", StringComparison.Ordinal) &&
                words.Contains(" " + PersonMentions.Key(f.Predicate) + " ", StringComparison.Ordinal);
        }
        var roles = ranked.Where(f => IdentityRelationCue.CanDescribeKnownPerson(f.Predicate) &&
            PersonQualifier.FullName(f.Subject) && PersonQualifier.FullName(f.Object) && AskedAbout(f)).ToArray();
        // A literal, unfamiliar role can have a durable dispute even
        // though it can never supply an affirmative relationship route.
        Fact[] possible = _identity?.CheckRepeatedRoles == true
            ? ranked.Where(f => !IdentityRelationCue.CanDescribeKnownPerson(f.Predicate) &&
                f.Predicate.Length is >= 2 and <= 48 && f.Predicate.All(char.IsLower) &&
                PersonQualifier.FullName(f.Subject) && PersonQualifier.FullName(f.Object) && AskedAbout(f)).ToArray()
            : [];
        if (roles.Length == 0 && possible.Length == 0 && proof.DirectActivityId is null) return result;
        cancellationToken.ThrowIfCancellationRequested();
        // A different verb can slip past the requested-action check. Nominate
        // hits by the holder's spelling but check each subject independently.
        Fact[] Actions(Fact[] links)
        {
            var holders = links.Select(f => PersonMentions.Key(f.Object)).ToHashSet(StringComparer.Ordinal);
            return ranked.Where(f => f.FactId == proof.DirectActivityId
                ? !links.Any(role => role.FactId == f.FactId)
                : !IdentityRelationCue.CanDescribeKnownPerson(f.Predicate) &&
                  PersonQualifier.Action(f.Predicate, f.Object) && holders.Contains(PersonMentions.Key(f.Subject))).ToArray();
        }
        var actions = Actions(roles);
        Fact[] candidates = actions.Length == 0 ? roles : [.. roles, .. actions];
        if (remaining <= TimeSpan.Zero) return Withhold([.. candidates, .. possible]);

        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        if (possible.Length != 0)
        {
            // Until the store confirms an exact dispute, the holder's
            // spelling must not bring other activities into this check.
            var contested = await DisputesAsync().ConfigureAwait(false);
            if (contested is null)
            {
                result = Withhold(possible);
            }
            else if (contested.Length != 0)
            {
                actions = Actions([.. roles, .. contested]);
                candidates = [.. roles, .. contested, .. actions];
            }
        }
        if (roles.Length == 0 && actions.Length == 0 ||
            candidates.Length > IRelatedPersonRepository.MaxRankedPersonHits) return Withhold(candidates);
        try
        {
            var read = Observed(proof.Repository.ReadSettledPersonHitsAsync(roles.Select(f => f.FactId).ToArray(),
                actions.Select(f => f.FactId).ToArray(), owner, _clock.GetUtcNow(), token));
            var settled = (await read.WaitAsync(token).ConfigureAwait(false)).ToDictionary(f => f.FactId, StringComparer.Ordinal);
            token.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            return Withhold(candidates.Where(f => !settled.TryGetValue(f.FactId, out var live) ||
                !SameRankedEvidence(f, live, owner, now)).ToArray());
        }
        catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
            return Withhold(candidates);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedOutcome("read_error");
            return Withhold(candidates);
        }

        async Task<Fact[]?> DisputesAsync()
        {
            if (possible.Length > IRelatedPersonRepository.MaxRankedPersonHits) return null;
            try
            {
                var lookup = Observed(proof.Repository.ReadContestedRoleIdsAsync(possible.Select(f => f.FactId).ToArray(),
                    owner, _clock.GetUtcNow(), token));
                var ids = await lookup.WaitAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return possible.Where(f => ids.Contains(f.FactId, StringComparer.Ordinal)).ToArray();
            }
            catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
            {
                RelatedOutcome("read_timeout");
                return null;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RelatedOutcome("read_error");
                return null;
            }
        }

        (IReadOnlyList<Fact> Added, Fact[] Removed) Withhold(Fact[] disputed)
        {
            if (disputed.Length == 0) return result;
            if (!disputed.Any(f => f.FactId == proof.RoleId))
            {
                // Graph additions were justified by the whole set. If the
                // final check loses one required activity, keep independently
                // ranked survivors but do not append an incomplete answer.
                bool incomplete = disputed.Any(hit => proof.Activities.Any(a => a.FactId == hit.FactId));
                return (incomplete ? [] : result.Added, [.. result.Removed, .. disputed]);
            }
            // Withdraw the answer only for this exact route. A separate
            // direct answer cannot be attributed by a shared name alone.
            var dependent = ranked.Where(hit => proof.Activities.Any(a => a.FactId == hit.FactId));
            return ([], [.. result.Removed, .. disputed, .. dependent]);
        }
    }
}
