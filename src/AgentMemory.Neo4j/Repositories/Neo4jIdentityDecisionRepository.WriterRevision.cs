using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Queries;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

internal sealed partial class Neo4jIdentityDecisionRepository : IWriterRevisionStore
{
    internal static PersonQualifier.RoleReference? ReturnedRole(IdentityDecision actor, string text, Fact fact)
    {
        if (!actor.Diagnostics.Contains(WriterRevision.Receipt) && !actor.Diagnostics.Contains(QualifiedByReciprocal) &&
            !actor.Diagnostics.Contains(QualifiedByPrevious))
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
        if (!decision.Diagnostics.Contains(WriterRevision.Receipt)) return true;
        return decision is { Version: 1, LatestReview: null, Status: IdentityDecisionKind.Confirmed } &&
            previous is { Version: 1, LatestReview: null, Status: IdentityDecisionKind.Confirmed } &&
            previous.Diagnostics.Contains(QualifiedByFact) &&
            ReadContextualSnapshots(decision, out var proof) is not null &&
            proof?.Revision?.MatchesOperation(prior.FactId, correction) == true &&
            prior.Subject == current.Subject && prior.Predicate == current.Predicate && prior.Object != current.Object &&
            !prior.SourceMessageIds.Intersect(current.SourceMessageIds, StringComparer.Ordinal).Any() &&
            await MatchesQualifiedBindingAsync(runner, previous, prior.FactId, cancellationToken).ConfigureAwait(false) &&
            await MatchesQualifiedBindingAsync(runner, decision, current.FactId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RevisionReplay?> ReadRevisionAsync(string owner, IReadOnlyList<string> roots,
        string text, ExtractedFact? candidate, CancellationToken cancellationToken = default)
    {
        if (!HasActiveWriteTransaction) throw new InvalidOperationException("Writer revision checks require a transaction.");
        return await tx.WriteAsync<RevisionReplay?>(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityDecisionQueries.RevisionSources, new
            {
                roots, owner, scope = Scope(owner), receipt = WriterRevision.Receipt, qualified = QualifiedByFact
            }).ConfigureAwait(false);
            var records = await cursor.ToListAsync().ConfigureAwait(false);
            if (records.Count == 0) return null;
            // Text mentioning a diagnostic is not itself an identity receipt.
            if (records.Count == 1 && !IdentityDecisionPayload.Decode(records[0]["original"].As<string>())
                    .Diagnostics.Contains(QualifiedByFact)) return null;
            if (records is not [var row] || !row["active"].As<bool>() ||
                row["original"].As<string>() != row["currentRecord"].As<string>() || roots is not [var root] ||
                candidate is not { ReplacesId: { } prior, Replaces: null, SourceRole: "user", SourceTurn: null or 1,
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
                proof is not { Introduction: { } introduction, Revision: { } revision } ||
                (proof.ByRole?.Predicate ?? revision.Activity?.Predicate) != candidate.Predicate ||
                (proof.ByRole?.Value ?? revision.Activity?.Value) != candidate.Object ||
                !revision.MatchesOperation(prior, candidate.ReplacementIsCorrection) ||
                !await StillResolvesAsync(runner, d, id, row["snapshot"] as string, clock ?? TimeProvider.System,
                    cancellationToken).ConfigureAwait(false) ||
                !await MatchesQualifiedBindingAsync(runner, d, factId, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("The original writer revision cannot be verified.");
            return new(id, introduction.SourceEntityId, proof.ByRole?.Source, factId);
        }, cancellationToken).ConfigureAwait(false);
    }
}
