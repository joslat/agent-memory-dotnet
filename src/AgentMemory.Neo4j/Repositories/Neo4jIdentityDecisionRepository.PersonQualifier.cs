using System.Text;
using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository : IQualifiedPersonStore
{
    private const string QualifiedByFact = "person_qualified_by_fact";
    private const string QualifiedByReciprocal = "person_qualified_by_reciprocal_role";
    internal sealed record IntroductionProof(string FactId, string SourceEntityId, string SourceDecisionId);
    internal sealed record Support(string FactId, string DecisionId, string Predicate, string Value,
        IntroductionProof? Introduction)
    {
        // Only a stored receipt with no Introduction property predates
        // the extra proof. The current role must be verified even then.
        internal bool Legacy { get; init; }
        internal bool Declaration { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PersonQualifier.RoleReference? ByRole { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public RoleAssertion? Reassertion { get; init; }

        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public WriterRevision? Revision { get; init; }

        internal bool Matches(Support verified) =>
            this with { Reassertion = null, Revision = null } == (Legacy ? verified with { Legacy = true, Introduction = null } : verified);
    }

    private enum BindingCheck { First, Replay, Replacement }

    private static async Task<bool> MatchesQualifiedBindingAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        string factId, BindingCheck check, CancellationToken cancellationToken)
    {
        if (decision.Observation.OwnerId is not string ownerId ||
            decision.Context.Sources is not [var source, _] ||
            ReadContextualSnapshots(decision, out var proof) is null || proof is null) return false;
        cancellationToken.ThrowIfCancellationRequested();
        // A verified addition or embedded action repeats the named role. Keep its root on
        // the first revision even if the activity and binding are deleted.
        // An exact live retry can repair an earlier missing lookup. A check
        // of a replacement proposal must never register an addition.
        bool protect = proof.Revision?.IdentityOnlyAddition == true || proof.ByRole?.ClauseEnd > 0;
        var cursor = proof.Reassertion is not null || (check != BindingCheck.Replacement && protect)
            ? await runner.RunAsync(IdentityDecisionQueries.ClaimRepeatedActivity, new
            {
                factId, ownerId, ownerScope = Scope(ownerId), decisionId = decision.DecisionId,
                additionRetry = protect && check == BindingCheck.Replay,
                name = decision.Observation.Name, messageId = source.SourceId
            }).ConfigureAwait(false)
            : await runner.RunAsync(IdentityDecisionQueries.QualifiedBindingFact, new
            {
                factId, ownerId, name = decision.Observation.Name, messageId = source.SourceId
            }).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row]) return false;
        var fact = Neo4jFactRepository.MapToFact(row["f"].As<INode>(), null);
        if (proof.Reassertion is { } claim ? !claim.MatchesActivity(fact) :
            !SourceQuoteMetadata.MatchesRange(fact.Metadata, 0, source.Text.Length)) return false;
        if (proof.ByRole is { } named)
            return named.Matches(source.Text, fact.Subject, fact.Predicate, fact.Object, proof.Revision);
        if (proof.Revision?.Activity is { } corrected)
            return fact.Predicate == corrected.Predicate && fact.Object == corrected.Value &&
                fact.FactId != proof.Revision.PriorId && fact.FactId != proof.FactId && fact.FactId != proof.Introduction?.FactId;
        return PersonQualifier.Statement(source.Text, fact.Subject, fact.Predicate, fact.Object) is { } description &&
            description.Verb == proof.Predicate && description.Value == proof.Value;
    }

    public Task<IdentityDecision> SaveQualifiedPersonAsync(IdentityDecisionWrite request, PersonQualifier cue,
        string ownerId, CancellationToken cancellationToken = default) =>
        SaveCoreAsync(request, ownerId, HasActiveWriteTransaction ? cue : null, cancellationToken);

    private static string? QualificationTarget(IdentityDecision decision, IdentityPolicyResult fresh, PersonQualifier cue)
    {
        if (cue.AgreementTarget is { } agreed)
            return cue is { ByRole: not null, Revision: null, Reassertion: null } &&
                fresh.PendingEntityIds is [var actor] && actor == agreed &&
                PersonQualifier.AgreedPerson(decision) == actor ? actor : null;
        if (!decision.PendingEntityIds.SequenceEqual(fresh.PendingEntityIds, StringComparer.Ordinal)) return null;
        if (fresh.PendingEntityIds is [var only]) return only;
        // The extra review suggestion must come solely from read-only
        // context. Keep it pending unless the actual role proves its ID.
        if (fresh.PendingEntityIds is not [var first, var second] || first == second ||
            cue.RequiredSourceId is not { } other ||
            fresh.Reasons.GetValueOrDefault(other) != IdentityPolicy.ContextRootedReview) return null;
        return other == first ? second : other == second ? first : null;
    }

    private async Task<(IdentityDecision Decision, Support Proof)?> QualifyAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        PersonQualifier cue, string ownerId, string target, CancellationToken cancellationToken)
    {
        bool agreement = cue.AgreementTarget is not null;
        if (!agreement && (decision is not { Status: IdentityDecisionKind.Pending, ContextualEvidence: null,
                PendingEntityIds.Count: 1 or 2 } || !decision.PendingEntityIds.Contains(target))) return null;
        if (decision is not { Policy.AllowContextualConfirmation: true, Observation.SourceMessageIds: [var root] } ||
            PersonQualifier.CurrentStatement(decision.Context) is not { } current || current.SourceId != root ||
            !await CanDistinguishAsync(ownerId, current.SourceId, current.Text,
                decision.Observation.Name, target, cancellationToken).ConfigureAwait(false)) return null;
        if (cue.Previous is { } previous)
        {
            if (agreement || cue.Reassertion is not null || cue.ByRole is not null ||
                (previous.Prior is null ? cue.Revision is not null : !cue.AllowFamilyDeclaration ||
                    cue.Revision?.MatchesOperation(previous.Prior.FactId, true) != true)) return null;
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            if (previous.Prior is { UsesEarlierRole: true })
            {
                if (previous.Role.Length != 0 || previous.RepeatedSource is not null ||
                    decision.PendingEntityIds.Count != 1) return null;
                var roles = await runner.RunAsync(IdentityDecisionQueries.SolePreviousRole, new
                {
                    ownerId, key = MemoryTripleCanonicalizer.CanonicalValue(decision.Observation.Name),
                    roles = IdentityRelationCue.PersonRoleSpellings(), now = now.ToString("O")
                }).ConfigureAwait(false);
                if (await roles.ToListAsync().ConfigureAwait(false) is not [var only] ||
                    only["role"] is not string role || !IdentityRelationCue.IsFamilyRole(role)) return null;
                previous = previous with { Role = role };
            }
            var matches = await PreviousRolesAsync(runner, ownerId,
                [new(decision.Observation.Name, previous.Role, current.SourceId, previous.Prior,
                    RequireLive: previous is { RepeatedSource: not null, Prior.Value: null } or { Prior.UsesEarlierRole: true })],
                now, cancellationToken).ConfigureAwait(false);
            if (!matches.TryGetValue(0, out var endpoint) ||
                previous.RepeatedSource is { } repeated && (!cue.AllowFamilyDeclaration || repeated != endpoint.Source))
                return null;
            cue = cue with { ByRole = previous.From(endpoint.Source, endpoint.Context) };
        }
        var support = cue.ByRole is { } named
            ? await ReadRoleSupportAsync(runner, ownerId, target, decision.Observation.Name, current, named, cue.Revision, clock,
                cue.AllowFamilyDeclaration, cancellationToken).ConfigureAwait(false)
            : await ReadSupportAsync(runner, ownerId, target, decision.Observation.Name, current,
                cue.Predicate, cue.Value, null, cue.Revision, clock, cancellationToken).ConfigureAwait(false);
        if (support is not { } found || Encoding.UTF8.GetByteCount(found.Source.Text) > cue.RemainingBytes ||
            cue.CitedActorId is not null && !found.Proof.Declaration ||
            agreement && (decision.Context.Sources is not [var cited, var prior] || cited != current ||
                prior.SourceId != found.Source.SourceId || prior.Text != found.Source.Text) ||
            cue.Revision is { } proposed && (found.Proof.FactId == proposed.PriorId ||
                found.Proof.Introduction?.FactId == proposed.PriorId) ||
            cue.RequiredSourceId is { } sourceId && found.Proof.Introduction?.SourceEntityId != sourceId ||
            decision.PendingEntityIds.Count == 2 && !decision.Context.Sources.Any(s =>
                s.SourceId == found.Source.SourceId && s.Text == found.Source.Text)) return null;
        if (cue.ByRole is { } action && (agreement || action.Reciprocal || action.Previous || found.Proof.Declaration ||
            action.ClauseEnd > 0 || cue.Revision?.IdentityOnlyAddition == true))
        {
            // A present-tense merge can reuse an earlier fact. Its prior sources
            // cannot be treated as the single quoted action in this message.
            var existing = await runner.RunAsync(IdentityDecisionQueries.LockRepeatedRoleState, new
            {
                ownerId, subjectKey = MemoryTripleCanonicalizer.CanonicalValue(decision.Observation.Name),
                predicateKey = MemoryTripleCanonicalizer.Canonical(action.Predicate),
                objectKey = MemoryTripleCanonicalizer.CanonicalValue(action.Value)
            }).ConfigureAwait(false);
            if ((await existing.ToListAsync().ConfigureAwait(false)).Count != 0)
            {
                if (action.ClauseEnd > 0 || cue.Revision?.IdentityOnlyAddition == true)
                    throw new InvalidOperationException("An added activity cannot overwrite an existing fact.");
                // Both people were independently verified against the
                // declaration. The observation can stand on its own when
                // the writer will not merge or bind the repeated activity.
                if (!cue.SkipActivityWrite || !found.Proof.Declaration ||
                    !decision.Diagnostics.Contains(IdentityIngestion.PreservedActivity)) return null;
            }
        }
        // A shared subject may not be adjacent to the activity. Cite the
        // verified statement verbatim instead of synthesizing a quotation.
        var quote = cue.ByRole is null && cue.Revision is null
            ? PriorQuote(found.Source.Text, decision.Observation.Name, cue.Predicate, cue.Value) : found.Source.Text;
        var joined = decision with
        {
            Status = IdentityDecisionKind.Confirmed, ConfirmedEntityId = target, PendingEntityIds = [],
            Diagnostics = cue.CitedActorId is null ? [.. decision.Diagnostics, QualifiedByFact] :
                [.. decision.Diagnostics, "writer_reference_confirmed", QualifiedByFact],
            // Keep the new assertion's roots unchanged. The earlier turn is context only.
            Context = decision.Context with { Sources = [current, found.Source] },
            ContextualEvidence = agreement ? decision.ContextualEvidence : new()
            {
                Verdict = IdentityAdjudicationVerdict.Same, CandidateId = target,
                Citations = [new() { SourceId = current.SourceId, Quote = current.Text },
                    new() { SourceId = found.Source.SourceId, Quote = quote }]
            }
        };
        var proof = found.Proof with { Reassertion = cue.Reassertion, Revision = cue.Revision };
        if (proof.Declaration)
            joined = joined with { Diagnostics = [.. joined.Diagnostics, QualifiedByDeclaration] };
        if (cue.ByRole?.ClauseEnd > 0)
            joined = joined with { Diagnostics = [.. joined.Diagnostics, IdentityIngestion.QualifiedByRelativeClause] };
        if (cue.ByRole?.Reciprocal == true)
            joined = joined with { Diagnostics = [.. joined.Diagnostics, QualifiedByReciprocal] };
        if (cue.ByRole?.Previous == true)
            joined = joined with { Diagnostics = [.. joined.Diagnostics, QualifiedByPrevious] };
        if (cue.Revision is not null)
            joined = joined with { Diagnostics = [.. joined.Diagnostics, WriterRevision.Receipt] };
        if (cue.Reassertion is not null && !await CheckReassertionAsync(runner, joined, proof, cancellationToken)
                .ConfigureAwait(false)) return null;
        return await ValidateContextualSources(runner, joined, false, cancellationToken).ConfigureAwait(false)
            ? (joined, proof) : null;
    }

    internal static async Task<bool> SupportsQualifiedActivitiesAsync(IAsyncQueryRunner runner, string ownerId,
        IReadOnlyList<(IdentityDecision Decision, PersonQualifier.RoleReference? Role, Fact Activity)> qualified,
        IReadOnlyDictionary<string, string> snapshots, Fact role, IdentityDecision source, IdentityDecision holder,
        Fact prior, string text, DateTimeOffset nowUtc, bool declaration, bool additive, CancellationToken cancellationToken)
    {
        // An addition has two independent citations for one directed role.
        // Read its name conflicts together, once per pass. The second pass
        // after the fact refresh and any post-vote check start from scratch.
        if (additive && qualified.Count != 2) return false;
        List<RoleNameCheck>? pair = additive ? new(2) : null;
        foreach (var (decision, named, activity) in qualified)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (additive && decision.Observation.OwnerId != ownerId ||
                !await SupportsQualifiedActivityAsync(runner, decision, snapshots[decision.DecisionId], role,
                    source, holder, prior, text, named, activity, nowUtc, declaration, pair, cancellationToken)
                    .ConfigureAwait(false)) return false;
        }
        if (pair is null) return true;
        return pair.Count == 2 && (await CheckRoleNamesAsync(runner, ownerId, pair, nowUtc,
            checkOtherTypes: true, cancellationToken).ConfigureAwait(false)).Count == 2;
    }

    // The writer's proof is a pointer to live evidence, not a second manual
    // confirmation. The caller has already checked the complete assertions,
    // revision/binding identities and the two ordered messages in one read.
    private static async Task<bool> SupportsQualifiedActivityAsync(IAsyncQueryRunner runner, IdentityDecision later,
        string snapshot, Fact role, IdentityDecision source, IdentityDecision holder, Fact prior, string text,
        PersonQualifier.RoleReference? named, Fact activity, DateTimeOffset nowUtc,
        bool declaration, List<RoleNameCheck>? pair, CancellationToken cancellationToken)
    {
        if (later is not { Version: 1, LatestReview: null, PendingEntityIds.Count: 0,
                ConfirmedEntityId: { } target, Context.Sources: [var current, var earlier],
                ContextualEvidence.Citations: [var currentCitation, var priorCitation] } ||
            !ContextualTarget(later) || !later.Diagnostics.Contains(QualifiedByFact) ||
            source is not { Status: IdentityDecisionKind.New, Version: 1 } ||
            holder.Observation.EntityId != target || holder.ConfirmedEntityId is not null ||
            holder.PendingEntityIds.Count != 0 || prior.SourceMessageIds is not [var initial] ||
            earlier.SourceId != initial || earlier.Text != text || earlier.OriginIds is not [var origin] || origin != initial ||
            (named is not null || later.Diagnostics.Contains(WriterRevision.Receipt) ? !PersonQualifier.CitesBothStatements(later) :
                currentCitation.SourceId != current.SourceId || currentCitation.Quote != current.Text ||
                priorCitation.SourceId != initial ||
                priorCitation.Quote != PriorQuote(text, prior.Subject, prior.Predicate, prior.Object)))
            return false;

        Dictionary<string, string>? expected;
        try
        {
            expected = ReadContextualSnapshots(later, out var proof);
            if (expected is null || expected[target] != snapshot || proof is null ||
                (proof.Reassertion is { } claim ? !claim.MatchesActivity(activity) :
                    !SourceQuoteMetadata.MatchesRange(activity.Metadata, 0, current.Text.Length)) ||
                proof.Revision?.Activity is { } corrected && (corrected.Predicate != activity.Predicate ||
                    corrected.Value != activity.Object || !SourceQuoteMetadata.MatchesRange(prior.Metadata, 0, text.Length) ||
                    !SourceQuoteMetadata.MatchesRange(role.Metadata, 0, text.Length)) ||
                proof with { Reassertion = null, Revision = null } != new Support(prior.FactId, holder.DecisionId, prior.Predicate, prior.Object,
                    new(role.FactId, source.Observation.EntityId, source.DecisionId))
                    { ByRole = named, Declaration = declaration }) return false;
            if (proof.Revision is { IdentityOnlyAddition: true } addition &&
                !await VerifyAdditionAsync(runner, later.Observation.OwnerId!, target, role.Object, current, proof,
                    earlier, named!, addition.PriorId, null, cancellationToken, nowUtc).ConfigureAwait(false)) return false;
            // Corroboration records a second writer operation. As in a turn
            // with just the activity, the original independently proven
            // relationship and the activity's own subject govern recall.
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }

        if (later.Observation.OwnerId is not string owner ||
            named is not null && (named.Source != role.Subject || !named.Supports(role.Predicate))) return false;
        if (pair is not null)
        {
            if (named is not { Previous: false, Reciprocal: false, Resumed: false, Prior: null }) return false;
            pair.Add(new(role.Subject, source.Observation.EntityId, role.Object, target,
                named.PriorSpellings(), role.FactId, false));
        }
        else
        {
            if (!await NoCompetingTypeAsync(runner, owner, role.Object, role.Subject, cancellationToken).ConfigureAwait(false))
                return false;
            if (named is { Reciprocal: false } || named is null && later.Diagnostics.Contains(WriterRevision.Receipt))
            {
                var spellings = named?.PriorSpellings() ?? IdentityRelationCue.RoleSpellings(role.Predicate);
                if (!await UniqueRoleNamesAsync(runner, owner, role.Subject, source.Observation.EntityId, role.Object, target,
                    spellings, role.FactId, nowUtc, named?.Previous == true, cancellationToken).ConfigureAwait(false)) return false;
            }
        }
        if (named is { Reciprocal: true } && !(await CurrentReferencesAsync(runner, owner, nowUtc,
                [new(named, role.FactId, source.Observation.EntityId, role.Object, target, current, initial)],
                cancellationToken).ConfigureAwait(false)).Contains(0)) return false;
        if ((declaration || named?.ClauseEnd > 0) && named is { Previous: false } or { Resumed: true } &&
            !(await CurrentDeclarationReferencesAsync(runner, owner,
            [new(named.Source, source.Observation.EntityId, current)], cancellationToken).ConfigureAwait(false)).Contains(0))
            return false;
        if (named is { Previous: true } &&
            (!await MatchesPreviousAsync(runner, owner, role.Object, current.SourceId, named,
                role.FactId, initial, nowUtc, cancellationToken).ConfigureAwait(false) ||
             !SourceQuoteMetadata.MatchesRange(prior.Metadata, 0, text.Length) ||
             !SourceQuoteMetadata.MatchesRange(role.Metadata, 0, text.Length))) return false;

        // Rehydrate the same candidates without taking any of the writer's locks.
        var query = Query(later, includeShared: false);
        var exact = await Neo4jIdentityEvidenceRepository.FindExact(runner, query, cancellationToken).ConfigureAwait(false);
        if (!exact.ExactIdentityLookupComplete || exact.Candidates.Any(c => !expected.ContainsKey(c.Entity.EntityId)) ||
            !exact.Candidates.Any(c => c.Entity.EntityId == target && c.EvidenceComplete)) return false;
        var candidates = exact.Candidates.Count == expected.Count ? exact.Candidates :
            await Neo4jIdentityEvidenceRepository.Hydrate(runner, query, [.. expected.Keys],
                new Dictionary<string, double>(), cancellationToken).ConfigureAwait(false);
        return MatchesSnapshots(candidates, expected, later.Policy);
    }

    private static async Task<bool> NoCompetingTypeAsync(IAsyncQueryRunner runner, string ownerId, string name,
        string? introducer, CancellationToken cancellationToken)
    {
        var sourceKey = PersonMentions.Key(introducer);
        if (PersonMentions.Key(name) is not { } holderKey || (introducer is not null && sourceKey is null))
            return false;
        var others = await runner.RunAsync(IdentityDecisionQueries.ActivityOtherNames, new
        {
            ownerId, limit = PersonMentions.MaxPeopleRead
        }).ConfigureAwait(false);
        int count = 0;
        while (await others.FetchAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count >= PersonMentions.MaxPeopleRead || others.Current["names"] is null ||
                others.Current["names"].As<List<string>>().Any(surface =>
                    PersonMentions.Key(surface) is { } key && (key == holderKey || key == sourceKey))) return false;
        }
        return true;
    }

    private static string PriorQuote(string text, string name, string predicate, string value)
    {
        var action = $"{name} {predicate} {value}";
        return text.Contains(action, StringComparison.Ordinal) ? action : text;
    }

    private static async Task<bool> VerifyPriorFactAsync(IAsyncQueryRunner runner, IdentityDecision decision,
        Support proof, TimeProvider? time, CancellationToken cancellationToken)
    {
        if (decision.Observation.OwnerId is not string ownerId || decision.ConfirmedEntityId is not string target ||
            decision.Context.Sources is not [var current, var prior]) return false;
        if (proof.ByRole is not null && !PersonQualifier.CitesBothStatements(decision)) return false;
        var support = proof.ByRole is { } named
            ? await ReadRoleSupportAsync(runner, ownerId, target, decision.Observation.Name, current, named, proof.Revision, time,
                proof.Declaration, cancellationToken).ConfigureAwait(false)
            : await ReadSupportAsync(runner, ownerId, target, decision.Observation.Name, current,
                proof.Predicate, proof.Value, null, proof.Revision, time, cancellationToken).ConfigureAwait(false);
        return support is { } found && proof.Matches(found.Proof) && found.Source.SourceId == prior.SourceId &&
            found.Source.Text == prior.Text && (proof.Reassertion is null ||
                await CheckReassertionAsync(runner, decision, proof, cancellationToken).ConfigureAwait(false));
    }

    // Recheck the nominated fact, not just its subject. Neither moving the
    // two messages together nor replacing the fact preserves the reference.
    private static async Task<bool> MatchesPreviousAsync(IAsyncQueryRunner runner, string owner, string name,
        string currentId, PersonQualifier.RoleReference cue, string roleId, string originalId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken) =>
        (await PreviousRolesAsync(runner, owner, [new(name, cue.Role, currentId, cue.Prior)], nowUtc, cancellationToken)
            .ConfigureAwait(false)).TryGetValue(0, out var endpoint) &&
        endpoint == new PreviousEndpoint(cue.Source, roleId, originalId, cue.PreviousContext!);

    // Prefer a separately bound earlier activity. Only the standalone
    // path can use the declaration itself when no such activity exists.
    private static async Task<(Support Proof, IdentitySourceFragment Source)?> ReadRoleSupportAsync(
        IAsyncQueryRunner runner, string ownerId, string target, string name, IdentitySourceFragment current,
        PersonQualifier.RoleReference cue, WriterRevision? revision, TimeProvider? time, bool allowDeclaration,
        CancellationToken cancellationToken)
    {
        if (!cue.Matches(current.Text, name, cue.Predicate, cue.Value, revision)) return null;
        if (revision is { IdentityOnlyAddition: true })
        {
            // Prove the original introduction independently of the proposed target.
            var source = await ReadRoleSupportAsync(runner, ownerId, target, name, current, cue, null, time,
                allowDeclaration, cancellationToken).ConfigureAwait(false);
            if (source is not { } introduction || !await VerifyAdditionAsync(runner, ownerId, target, name, current,
                introduction.Proof, introduction.Source, cue, revision.PriorId, time ?? TimeProvider.System,
                cancellationToken).ConfigureAwait(false)) return null;
            return introduction;
        }
        var storedRole = cue.Role;
        if (cue.Reciprocal)
        {
            var roles = await runner.RunAsync(IdentityDecisionQueries.PriorFamilyRole, new
            {
                ownerId, name, roles = cue.PriorSpellings(),
                subjectKey = MemoryTripleCanonicalizer.CanonicalValue(cue.Source),
                now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
            }).ConfigureAwait(false);
            if (await roles.ToListAsync().ConfigureAwait(false) is not [var prior] || prior["holder"] is not true ||
                prior["role"] is not string label || !cue.Supports(label)) return null;
            storedRole = label;
            cancellationToken.ThrowIfCancellationRequested();
        }
        var anchors = await runner.RunAsync(IdentityDecisionQueries.PriorRoleActivity, new
        {
            ownerId, source = cue.Source, role = storedRole, name,
            subjectKey = MemoryTripleCanonicalizer.CanonicalValue(cue.Source),
            predicateKey = MemoryTripleCanonicalizer.Canonical(storedRole),
            now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
        }).ConfigureAwait(false);
        var matches = await anchors.ToListAsync().ConfigureAwait(false);
        if (matches.Count == 0 && allowDeclaration && !cue.Reciprocal &&
            IdentityRelationCue.IsFamilyRole(cue.Role))
            return await ReadDeclarationAsync(runner, ownerId, target, name, current, cue,
                (time ?? TimeProvider.System).GetUtcNow(), cancellationToken).ConfigureAwait(false);
        if (cue.Resumed || cue.Prior is not null || matches is not [var anchor]) return null;
        cancellationToken.ThrowIfCancellationRequested();
        string verb = anchor["verb"].As<string>(), value = anchor["value"].As<string>();
        if (verb == cue.Predicate || !PersonQualifier.Action(verb, value)) return null;
        var support = await ReadSupportAsync(runner, ownerId, target, name, current, verb, value, cue, null,
            time, cancellationToken).ConfigureAwait(false);
        if (support is not { } found || found.Proof.Introduction is not { } role ||
            role.FactId != anchor["roleId"].As<string>() || found.Proof.FactId != anchor["actionId"].As<string>()) return null;

        if (cue.Previous && !await MatchesPreviousAsync(runner, ownerId, name, current.SourceId, cue,
            role.FactId, found.Source.SourceId, (time ?? TimeProvider.System).GetUtcNow(), cancellationToken)
                .ConfigureAwait(false)) return null;

        if (!await VerifyIntroducerAsync(runner, ownerId, role, cue.Source, found.Source, cancellationToken)
                .ConfigureAwait(false)) return null;
        if (!cue.Reciprocal && !await UniqueRoleNamesAsync(runner, ownerId, cue.Source, role.SourceEntityId, name, target,
                cue.PriorSpellings(), role.FactId, (time ?? TimeProvider.System).GetUtcNow(), cue.Previous, cancellationToken)
                .ConfigureAwait(false))
            return null;
        if (cue.ClauseEnd > 0 && !(await CurrentDeclarationReferencesAsync(runner, ownerId,
                [new(cue.Source, role.SourceEntityId, current)], cancellationToken).ConfigureAwait(false)).Contains(0))
            return null;
        if (cue.Reciprocal && !(await CurrentReferencesAsync(runner, ownerId, (time ?? TimeProvider.System).GetUtcNow(),
                [new(cue, role.FactId, role.SourceEntityId, name, target, current, found.Source.SourceId)], cancellationToken)
                .ConfigureAwait(false)).Contains(0)) return null;
        return (found.Proof with { ByRole = cue }, found.Source);
    }

    private static async Task<bool> VerifyIntroducerAsync(IAsyncQueryRunner runner, string ownerId, IntroductionProof role,
        string sourceName, IdentitySourceFragment earlier, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subjects = await runner.RunAsync(SubjectReplacementQueries.Subjects, new
        {
            ownerId, ownerScope = Scope(ownerId), expected = new[] { new { id = role.FactId } }
        }).ConfigureAwait(false);
        if (await subjects.ToListAsync().ConfigureAwait(false) is not [var row] ||
            row["target"].As<string>() != role.SourceEntityId || row["surface"].As<string>() != sourceName ||
            row["decision"].As<string>() != role.SourceDecisionId || row["version"].As<long>() != 1 ||
            row["sources"].As<List<string>>() is not [var root] || root != earlier.SourceId) return false;
        IdentityDecision d;
        try { d = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; }
        return d is { Status: IdentityDecisionKind.New, Version: 1, ConfirmedEntityId: null, PendingEntityIds.Count: 0,
                Observation: { Type: "PERSON", SourceMessageIds: [var original] } } &&
            PersonQualifier.CurrentStatement(d.Context) is { } source &&
            d.Observation.EntityId == role.SourceEntityId && d.Observation.OwnerId == ownerId &&
            d.Observation.Name == sourceName && d.DecisionId == role.SourceDecisionId &&
            original == root && source.SourceId == root && source.Text == earlier.Text;
    }

    internal sealed record RoleNameCheck(string Source, string SourceId, string Actor, string ActorId,
        string[] Spellings, string FactId, bool UniqueHolder);

    private static async Task<bool> UniqueRoleNamesAsync(IAsyncQueryRunner runner, string ownerId, string source,
        string sourceId, string name, string target, string[] spellings, string factId, DateTimeOffset nowUtc,
        bool uniqueHolder, CancellationToken cancellationToken) =>
        (await CheckRoleNamesAsync(runner, ownerId, [new(source, sourceId, name, target, spellings, factId, uniqueHolder)],
            nowUtc, checkOtherTypes: false, cancellationToken).ConfigureAwait(false)).Contains(0);

    // One bounded set of reads for all surviving corrections. The writer
    // and broad reader already check other entity types independently.
    internal static async Task<HashSet<int>> CheckRoleNamesAsync(IAsyncQueryRunner runner, string ownerId,
        IReadOnlyList<RoleNameCheck> checks, DateTimeOffset nowUtc, bool checkOtherTypes, CancellationToken cancellationToken)
    {
        if (checks.Count is 0 or > 64) return [];
        var cursor = await runner.RunAsync(PersonDetailQueries.NamesPage,
            new { limit = PersonMentions.MaxPeopleRead, hasOwner = true, ownerId, includeShared = false }).ConfigureAwait(false);
        var page = await cursor.SingleAsync().ConfigureAwait(false);
        if (page["reached"].As<bool>()) return [];
        var owners = new Dictionary<string, string?>(StringComparer.Ordinal);
        var names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var row in page["rows"].As<List<Dictionary<string, object>>>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!row["complete"].As<bool>()) return [];
            var id = row["id"].As<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (!names.TryAdd(id, keys)) return [];
            foreach (var surface in row["surfaces"].As<List<string>>())
            {
                if (PersonMentions.Key(surface) is not { } key) continue;
                keys.Add(key);
                if (!owners.TryAdd(key, id) && owners[key] != id) owners[key] = null;
            }
        }
        if (checkOtherTypes)
        {
            var others = await runner.RunAsync(IdentityDecisionQueries.ActivityOtherNames, new
            {
                ownerId, limit = PersonMentions.MaxPeopleRead
            }).ConfigureAwait(false);
            int count = 0;
            while (await others.FetchAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count >= PersonMentions.MaxPeopleRead || others.Current["names"] is null) return [];
                foreach (string surface in others.Current["names"].As<List<string>>())
                    if (PersonMentions.Key(surface) is { } key) owners.Remove(key);
            }
        }
        bool checkHolders = checks.Any(check => check.UniqueHolder);
        var roleQuery = checkHolders ? IdentityDecisionQueries.ActiveRoleEndpoints : IdentityDecisionQueries.ActiveRoleSubjects;
        var roles = await runner.RunAsync(roleQuery, new
        {
            ownerId, roles = checks.SelectMany(c => c.Spellings).Distinct(StringComparer.Ordinal).ToArray(),
            now = nowUtc.ToString("O")
        }).ConfigureAwait(false);
        var claims = new List<(string Predicate, string? Key, string? Holder, string Id)>();
        int reached = 0;
        while (await roles.FetchAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++reached > 64 || roles.Current["subject"] is not string subject) return [];
            claims.Add((roles.Current["predicate"].As<string>(), PersonMentions.Key(subject),
                checkHolders ? PersonMentions.Key(roles.Current["holder"] as string) : null, roles.Current["id"].As<string>()));
        }
        var eligible = new HashSet<int>();
        for (int i = 0; i < checks.Count; i++)
        {
            var check = checks[i];
            if (check.SourceId == check.ActorId || PersonMentions.Key(check.Source) is not { } source ||
                PersonMentions.Key(check.Actor) is not { } actor || owners.GetValueOrDefault(source) != check.SourceId ||
                owners.GetValueOrDefault(actor) != check.ActorId) continue;
            var aliases = names[check.SourceId];
            // If the speaker omitted the other endpoint, a different
            // introducer can describe this holder under an alias.
            if (check.UniqueHolder && claims.Any(c => c.Id != check.FactId && check.Spellings.Contains(c.Predicate) &&
                (c.Holder is null || names[check.ActorId].Contains(c.Holder)))) continue;
            if (claims.Where(c => check.Spellings.Contains(c.Predicate) && c.Key is not null && aliases.Contains(c.Key)).ToArray()
                is [var match] && match.Id == check.FactId) eligible.Add(i);
        }
        return eligible;
    }

    private static async Task<(Support Proof, IdentitySourceFragment Source)?> ReadSupportAsync(IAsyncQueryRunner runner,
        string ownerId, string target, string name, IdentitySourceFragment current, string predicate, string value,
        PersonQualifier.RoleReference? byRole, WriterRevision? revision, TimeProvider? time, CancellationToken cancellationToken)
    {
        if (revision is not null && (byRole is not null ||
            !revision.MatchesActivity(current.Text, name, predicate, value))) return null;
        var locked = await runner.RunAsync(IdentityDecisionQueries.LockPriorAction, new
        {
            ownerId, name, predicate, value, subjectKey = MemoryTripleCanonicalizer.CanonicalValue(name),
            predicateKey = MemoryTripleCanonicalizer.Canonical(predicate), currentId = current.SourceId,
            currentText = current.Text, now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
        }).ConfigureAwait(false);
        if (await locked.ToListAsync().ConfigureAwait(false) is not [var fact]) return null;
        var factId = fact["factId"].As<string>();
        var sourceId = fact["priorId"].As<string>();
        var text = fact["priorText"].As<string>();
        bool reminder = byRole is null && current.Text.Contains('?');
        if ((reminder || revision is not null || byRole?.Previous == true) && !WholeCitation(fact, text.Length)) return null;
        bool described = !PersonQualifier.TryPriorAssertion(text, name, predicate, value, out var introduction);
        if (described)
        {
            if (byRole is null || !WholeCitation(fact, text.Length)) return null;
            introduction = PersonQualifier.DescribedIntroduction(text, name, predicate, value);
        }
        if (byRole is not null && (introduction is not { } link || link.Source != byRole.Source ||
            !byRole.Supports(link.Role) || (byRole.Reciprocal || byRole.ClauseEnd > 0) && !WholeCitation(fact, text.Length))) return null;
        cancellationToken.ThrowIfCancellationRequested();

        var cursor = await runner.RunAsync(SubjectReplacementQueries.Subjects, new
        {
            ownerId, ownerScope = Scope(ownerId), expected = new[] { new { id = factId } }
        }).ConfigureAwait(false);
        if (await cursor.ToListAsync().ConfigureAwait(false) is not [var row] || row["target"].As<string>() != target ||
            row["surface"].As<string>() != name || row["version"].As<long>() != 1 ||
            row["sources"].As<List<string>>() is not [var root] || root != sourceId) return null;

        // Only a first-hand observation can ground another mention. In particular
        // a chain of contextual confirmations can never provide its own premise.
        IdentityDecision d;
        try { d = IdentityDecisionPayload.Decode(row["payload"].As<string>()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        if (d is not { Status: IdentityDecisionKind.New, Version: 1, ConfirmedEntityId: null, PendingEntityIds.Count: 0,
                Observation: { Type: "PERSON", SourceMessageIds: [var original] } } ||
            PersonQualifier.CurrentStatement(d.Context) is not { } source ||
            d.Observation.EntityId != target || d.Observation.OwnerId != ownerId || d.Observation.Name != name ||
            d.DecisionId != row["decision"].As<string>() || BindingId(d.DecisionId, factId, "Subject") != row["binding"].As<string>() ||
            original != sourceId || source.SourceId != sourceId || source.Text != text) return null;
        IntroductionProof? roleProof = null;
        if (introduction is { } intro)
        {
            var roles = await runner.RunAsync(IdentityDecisionQueries.LockPriorIntroduction, new
            {
                ownerId, ownerScope = Scope(ownerId), sourceId, source = intro.Source, role = intro.Role,
                subjectKey = MemoryTripleCanonicalizer.CanonicalValue(intro.Source),
                predicateKey = MemoryTripleCanonicalizer.Canonical(intro.Role), name, target,
                decision = d.DecisionId, now = (time ?? TimeProvider.System).GetUtcNow().ToString("O")
            }).ConfigureAwait(false);
            if (await roles.ToListAsync().ConfigureAwait(false) is not [var role] ||
                (described || reminder || revision is not null || byRole?.Reciprocal == true || byRole?.Previous == true ||
                    byRole?.ClauseEnd > 0) &&
                    !WholeCitation(role, text.Length)) return null;
            cancellationToken.ThrowIfCancellationRequested();
            string roleId = role["id"].As<string>(), sourceDecision = role["decision"].As<string>();
            if (role["subjectBinding"].As<string>() != BindingId(sourceDecision, roleId, "Subject") ||
                role["objectBinding"].As<string>() != BindingId(d.DecisionId, roleId, "Object")) return null;
            roleProof = new(roleId, role["source"].As<string>(), sourceDecision);
        }
        // A correction may refer to a verified activity without repeating
        // the other person's name. Use only the original role and endpoints.
        if (revision is not null && (introduction is not { } initial || roleProof is null ||
            !IdentityRelationCue.IsPersonalRole(initial.Role) ||
            !await VerifyIntroducerAsync(runner, ownerId, roleProof, initial.Source, source, cancellationToken)
                .ConfigureAwait(false) ||
            !await UniqueRoleNamesAsync(runner, ownerId, initial.Source, roleProof.SourceEntityId, name, target,
                IdentityRelationCue.RoleSpellings(initial.Role), roleProof.FactId,
                (time ?? TimeProvider.System).GetUtcNow(), false, cancellationToken).ConfigureAwait(false))) return null;
        if (!await NoCompetingTypeAsync(runner, ownerId, name, introduction?.Source, cancellationToken).ConfigureAwait(false))
            return null;
        return (new(factId, d.DecisionId, predicate, value, roleProof), source);

        static bool WholeCitation(IRecord row, int end)
        {
            if (row["citation"] is not string json) return false;
            try
            {
                var metadata = Neo4jRecordMapper.DeserializeMetadata(json);
                return !metadata.ContainsKey("subject_surface") && !metadata.ContainsKey("object_surface") &&
                    SourceQuoteMetadata.MatchesRange(metadata, 0, end);
            }
            catch (JsonException) { return false; }
        }
    }
}
