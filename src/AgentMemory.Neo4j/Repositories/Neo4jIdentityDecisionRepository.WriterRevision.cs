using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository : IWriterRevisionStore
{
    internal static PersonQualifier.RoleReference? ReturnedRole(IdentityDecision actor, string text, Fact fact)
    {
        if (!actor.Diagnostics.Contains(WriterRevision.Receipt) && !actor.Diagnostics.Contains(QualifiedByReciprocal) &&
            !actor.Diagnostics.Contains(QualifiedByPrevious) &&
            !actor.Diagnostics.Contains(IdentityIngestion.QualifiedByRelativeClause))
            return PersonQualifier.NamedRole(text, fact.Subject, fact.Predicate, fact.Object);
        return ReadContextualSnapshots(actor, out var proof) is not null && proof?.ByRole is { } role &&
            role.Matches(text, fact.Subject, fact.Predicate, fact.Object, proof.Revision) ? role : null;
    }

    // After the judge returns, the subject check holds the fact locks.
    // Both activity citations must still match. The subject check alone
    // cannot detect a change to the quote metadata on either fact.
    internal static async Task<bool> MatchesRevisionAsync(IAsyncQueryRunner runner, IdentityDecision previous,
        IdentityDecision decision, Fact prior, Fact current, bool correction, CancellationToken cancellationToken)
    {
        if (previous.Diagnostics.Contains(IdentityIngestion.QualifiedByRelativeClause) ||
            decision.Diagnostics.Contains(IdentityIngestion.QualifiedByRelativeClause)) return false;
        if (!decision.Diagnostics.Contains(WriterRevision.Receipt)) return true;
        return decision is { Version: 1, LatestReview: null, Status: IdentityDecisionKind.Confirmed } &&
            previous is { Version: 1, LatestReview: null, Status: IdentityDecisionKind.Confirmed } &&
            previous.Diagnostics.Contains(QualifiedByFact) &&
            ReadContextualSnapshots(decision, out var proof) is not null &&
            proof?.Revision is { IdentityOnlyAddition: false } revision && revision.MatchesOperation(prior.FactId, correction) &&
            prior.Subject == current.Subject && prior.Predicate == current.Predicate && prior.Object != current.Object &&
            !prior.SourceMessageIds.Intersect(current.SourceMessageIds, StringComparer.Ordinal).Any() &&
            await MatchesQualifiedBindingAsync(runner, previous, prior.FactId, BindingCheck.Replacement, cancellationToken).ConfigureAwait(false) &&
            await MatchesQualifiedBindingAsync(runner, decision, current.FactId, BindingCheck.Replacement, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RevisionReplay?> ReadRevisionAsync(string owner, IReadOnlyList<string> roots,
        string text, ExtractedFact? candidate, WriterReceipt receipt, CancellationToken cancellationToken = default)
    {
        bool declaration = receipt == WriterReceipt.Declaration;
        string marker = receipt switch
        {
            WriterReceipt.RelativeClause => IdentityIngestion.QualifiedByRelativeClause,
            WriterReceipt.Declaration => QualifiedByDeclaration,
            _ => WriterRevision.Receipt
        };
        string qualified = receipt == WriterReceipt.Revision ? QualifiedByFact : marker;
        if (!HasActiveWriteTransaction) throw new InvalidOperationException("Writer revision checks require a transaction.");
        return await tx.WriteAsync<RevisionReplay?>(async runner =>
        {
            if (declaration && roots is [var first] && candidate is not null &&
                PersonQualifier.DeclaresFamily(text, candidate.Subject, candidate.Predicate, candidate.Object))
            {
                var previous = await runner.RunAsync(IdentityDecisionQueries.StaleDeclaration, new
                {
                    owner, root = first, subject = MemoryTripleCanonicalizer.CanonicalValue(candidate.Subject),
                    role = MemoryTripleCanonicalizer.Canonical(candidate.Predicate),
                    holder = MemoryTripleCanonicalizer.CanonicalValue(candidate.Object)
                }).ConfigureAwait(false);
                var existing = await previous.ToListAsync().ConfigureAwait(false);
                if (existing.Count > 1 || existing.Any(row => row["stale"] is not false))
                    throw new InvalidOperationException("A withdrawn family declaration cannot be retried.");
            }
            var cursor = await runner.RunAsync(IdentityDecisionQueries.RevisionSources, new
            {
                roots, owner, scope = Scope(owner), receipt = marker, qualified
            }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            // Text mentioning a diagnostic is not itself an identity receipt.
            if (records.Count == 1 && !IdentityDecisionPayload.Decode(records[0]["original"].As<string>())
                    .Diagnostics.Contains(qualified)) return null;
            if (records is not [var row] || !row["active"].As<bool>() ||
                row["original"].As<string>() != row["currentRecord"].As<string>() || roots is not [var root] ||
                candidate is not { Replaces: null, SourceRole: "user", SourceTurn: null or 1,
                    SourceQuoteStart: 0, ValidUntil: null, ValidFrom: null, OccurredOn: null, AlsoReplacesIds.Count: 0 } ||
                candidate.SourceQuoteEnd != text.Length)
                throw new InvalidOperationException("The writer statement changed or was withdrawn.");
            var d = IdentityDecisionPayload.Decode(row["original"].As<string>());
            string factId = row["factId"].As<string>();
            if (d is not { ConfirmedEntityId: { } id, Version: 1, LatestReview: null, Observation.Type: "PERSON",
                    Context.Sources: [var turn, _] } || d.Observation.OwnerId != owner || d.Observation.Name != candidate.Subject ||
                turn.SourceId != root || turn.Text != text || row["binding"].As<string>() != BindingId(d.DecisionId, factId, "Subject") ||
                row["targets"].As<List<string>>() is not [var target] || target != id ||
                ReadContextualSnapshots(d, out var proof) is null ||
                proof is not { Introduction: { } introduction } || declaration && !proof.Declaration ||
                receipt == WriterReceipt.RelativeClause && proof.ByRole is not { ClauseEnd: > 0 } ||
                (proof.ByRole?.Predicate ?? proof.Revision?.Activity?.Predicate) != candidate.Predicate ||
                (proof.ByRole?.Value ?? proof.Revision?.Activity?.Value) != candidate.Object ||
                (proof.Revision is { } revision
                    ? candidate.ReplacesId is not { } prior || !revision.MatchesOperation(prior, candidate.ReplacementIsCorrection)
                    : receipt == WriterReceipt.Revision || candidate.ReplacesId is not null || candidate.ReplacementIsCorrection) ||
                !await StillResolvesAsync(runner, d, id, row["snapshot"] as string, clock ?? TimeProvider.System,
                    cancellationToken).ConfigureAwait(false) ||
                !await MatchesQualifiedBindingAsync(runner, d, factId, BindingCheck.Replay, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The original writer revision cannot be verified.");
            return new(id, introduction.SourceEntityId, proof.ByRole?.Source, factId);
        }, cancellationToken).ConfigureAwait(false);
    }
}
