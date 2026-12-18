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
    private sealed class RankedRoleCheck(IRelatedPersonRepository repository, bool verifySources)
    {
        internal IRelatedPersonRepository Repository { get; } = repository;
        internal bool VerifySources { get; } = verifySources;
        internal ReviewedActionCheck ReviewCheck { get; set; }
        internal IReadOnlyList<Fact> RankedRoles { get; set; } = [];
        internal IReadOnlyList<Fact> RankedActions { get; set; } = [];
        internal IReadOnlyList<Fact> HolderHits { get; set; } = [];
        internal IReadOnlyList<PersonMentions.Person>? Names { get; set; }
        internal string? RoleId { get; set; }
        internal (Fact Role, Fact Hit, RelatedRequest Route, string Question)? MissingRole { get; set; }
        internal IReadOnlyList<Fact> IndependentHits { get; set; } = [];
        internal (RelatedRequest Route, string Question, IReadOnlyList<Fact> Activities)? VerifiedRoute { get; set; }
        internal string? DirectActivityId { get; set; }
        internal (string FactId, string Verb)? DirectAction { get; set; }
        internal IReadOnlyList<Fact> Activities { get; set; } = [];
        internal bool Additive { get; set; }
        internal Fact? DisplacedActivity { get; set; }
    }

    private static bool HasKnownRole(string subject) => RequestedRole(subject) is not null;

    private static string? RequestedRole(string subject) => subject.Split(' ') switch
    {
        ["the", var role, "of", _, ..] => IdentityRelationCue.CanDescribeKnownPerson(role) ? role : null,
        [.., var owner, var role] when owner.EndsWith("'s", StringComparison.Ordinal) &&
            IdentityRelationCue.CanDescribeKnownPerson(role) => role,
        _ => null
    };

    // An individually supported action can remain after an unbound
    // relationship falls out of the ranked page. Check for the missing
    // endpoint only on a question that actually asks through that role.
    private async Task<Fact[]> UnfiledRoleActionsAsync(string question, IReadOnlyList<Fact> ranked, Fact[] removed,
        RankedRoleCheck proof, string owner, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var ask = LiteralObject.Read(question) is { Related: true } literal
            ? (literal.Subject, literal.Verb) : PersonAction(question, true, true, true);
        if (ask is not { } target || target.Verb is "do" or "does") return [];
        var words = target.Subject.Split(' ');
        var (source, role) = words switch
        {
            ["the", var noun, "of", _, _, ..] => (string.Join(" ", words[3..]), noun),
            [.., _, var last, var noun] when last.EndsWith("'s", StringComparison.Ordinal) =>
                (string.Join(" ", words[..^1])[..^2], noun),
            _ => ("", "")
        };
        if (source.Length == 0 || !IdentityRelationCue.IsFamilyRole(role)) return [];
        // The selected-source batch already checked any ranked role and
        // its actions together. A nominated route, a removed relationship
        // or a different holder cannot stand in for that surviving pair.
        bool AlreadyChecked(Fact action) =>
            proof.RankedActions.Any(a => a.FactId == action.FactId) &&
            proof.RankedRoles.Any(r => r.Object == action.Subject &&
                r.Subject.Replace('’', '\'').Equals(source, StringComparison.OrdinalIgnoreCase) &&
                IdentityRelationCue.Relation(r.Predicate) == IdentityRelationCue.Relation(role) &&
                !removed.Any(hit => hit.FactId == r.FactId));
        var candidates = ranked.Where(f => PersonQualifier.FullName(f.Subject) &&
            PersonQualifier.Action(f.Predicate, f.Object) && PersonActionEvidence.MayAnswer(f.Predicate, target.Verb) &&
            !removed.Any(hit => hit.FactId == f.FactId) && !AlreadyChecked(f)).ToArray();
        if (candidates.Length == 0) return [];
        cancellationToken.ThrowIfCancellationRequested();
        if (candidates.Length > IRelatedPersonRepository.MaxRankedPersonHits || remaining <= TimeSpan.Zero) return candidates;
        using var expiry = remaining.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var read = Observed(proof.Repository.ReadUnfiledRoleActionsAsync(candidates,
                source, role, owner, _clock.GetUtcNow(), proof.ReviewCheck, token));
            var ids = await read.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return [.. candidates.Where(f => ids.Contains(f.FactId))];
        }
        catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedOutcome("read_error");
        }
        return candidates;
    }

    // The question and the unranked link must identify the same source
    // and role. A spelling shared by two people vetoes an attribution.
    // It never establishes a new connection or selects a replacement.
    private async Task<Fact[]> UnrankedRoleConflictsAsync((string Subject, string Verb) ask, IReadOnlyList<Fact> ranked,
        IReadOnlyList<Fact> details, IReadOnlyDictionary<string, string> subjects, IReadOnlyList<PersonMentions.Person> names,
        IRelatedPersonRepository repository, string owner, int limit, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        var matches = new List<(Fact Link, string Source)>();
        foreach (var role in details)
        {
            if (!IdentityRelationCue.CanDescribeKnownPerson(role.Predicate) ||
                !PersonQualifier.FullName(role.Subject) || !PersonQualifier.FullName(role.Object) ||
                ranked.Any(f => f.FactId == role.FactId) ||
                !subjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(role.Subject), out var source)) continue;
            var predicate = MemoryTripleCanonicalizer.Canonical(role.Predicate);
            if (!subjects.Any(s => s.Value == source &&
                    (ask.Subject == $"{s.Key}'s {predicate}" || ask.Subject == $"the {predicate} of {s.Key}"))) continue;
            matches.Add((role, source));
            if (PersonMentions.Key(role.Object) is { } holder &&
                names.Where(n => n.Surfaces.Any(s => PersonMentions.Key(s) == holder))
                    .Select(n => n.Id).Distinct(StringComparer.Ordinal).Skip(1).Any())
                ambiguous.Add(holder);
        }
        if (ambiguous.Count == 0) return [];
        var disputed = ranked.Where(f => PersonMentions.Key(f.Subject) is { } key && ambiguous.Contains(key) &&
            PersonQualifier.Action(f.Predicate, f.Object) &&
            (ask.Verb is "do" or "does" || PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))).ToArray();
        if (disputed.Length == 0 || matches is not [var match] || details.Count >= limit ||
            subjects.Values.Distinct(StringComparer.Ordinal).Count() != 1 || remaining <= TimeSpan.Zero ||
            match.Link.SourceMessageIds is not [var message]) return disputed;
        var original = disputed.Where(f => f.SourceMessageIds is [var id] && id == message)
            .Select(f => f.FactId).ToArray();
        if (original.Length is 0 or >= IRelatedPersonRepository.MaxRankedPersonHits) return disputed;
        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var read = Observed(repository.ReadIntroducedActivitiesAsync(match.Link, match.Source, original, owner,
                _clock.GetUtcNow(), token));
            var verified = await read.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            return disputed.Where(f => !verified.Any(v => SameRankedEvidence(f, v, owner, now) &&
                SourceQuoteMetadata.SameWholeQuote(f.Metadata, v.Metadata))).ToArray();
        }
        catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
            return disputed;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedOutcome("read_error");
            return disputed;
        }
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
        if (proof.VerifySources)
        {
            // The final read also checks these bindings. Include the graph
            // additions and the cited messages in that same statement.
            proof.RankedRoles = roles;
            proof.RankedActions = actions;
            return result;
        }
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
