using System.Runtime.ExceptionServices;
using AgentMemory.Core.Extraction;
using AgentMemory.Neo4j.Infrastructure;

namespace AgentMemory.Neo4j.Repositories;

/// <summary>
/// <see cref="IClosurePremiseStore"/> on Neo4j (<c>ExtractionOptions.ClosurePremises</c>): reads what the close will overwrite and the two
/// facts' person-subject links, writes the premise, then runs the repository's own close, as one unit. Inside a persistence transaction the
/// unit joins it; otherwise it is one transaction of its own, so a premise that cannot be written leaves the fact open, and a close that
/// fails leaves no premise. Record only: the close is the one the caller passed, unchanged.
/// </summary>
internal sealed class Neo4jClosurePremiseStore(IIdentityProofRepository proof, INeo4jTransactionRunner tx) : IClosurePremiseStore
{
    public bool IsEnabled => proof.IsEnabled;

    public async Task<ClosurePremiseOutcome> CloseAsync(string ownerId, ClosurePremiseRequest request,
        Func<CancellationToken, Task<bool>> close, CancellationToken cancellationToken)
    {
        ExceptionDispatchInfo? closeFailure = null;
        Shape? shape = null;
        var premiseWritten = false;
        async Task<bool> Unit(CancellationToken ct)
        {
            var context = await proof.ReadCloseContextAsync(ownerId, request.ClosedFactId, request.ClosingFactId, ct).ConfigureAwait(false);
            if (context is null) return false;
            shape = Decide(context);
            var ids = await proof.SaveClosurePremisesAsync(ownerId, [ToRecord(request, context, shape)], ct).ConfigureAwait(false);
            if (ids.Count != 1) return false;
            bool closed;
            try { closed = await close(ct).ConfigureAwait(false); }
            catch (Exception error) { closeFailure = ExceptionDispatchInfo.Capture(error); throw; }
            // Nothing closed (the repository refused the pair): no premise stays behind for a close that did not happen.
            if (!closed) await proof.DeleteClosurePremiseAsync(ownerId, request.ClosedFactId, request.ClosingFactId, ct).ConfigureAwait(false);
            premiseWritten = true;
            return closed;
        }

        try
        {
            var closed = tx is INeo4jAtomicTransactionRunner atomic
                ? await atomic.ExecuteAtomicWriteAsync(Unit, cancellationToken).ConfigureAwait(false)
                : await Unit(cancellationToken).ConfigureAwait(false);
            if (!premiseWritten) return new ClosurePremiseOutcome { Closed = false, Failed = true };
            return Outcome(shape!, closed);
        }
        catch (Exception) when (closeFailure is not null)
        {
            // The repository's own close failed: that is its failure, surfaced as it was before premises existed.
            closeFailure.Throw();
            throw;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The premise could not be written (or read), and a transaction of our own was rolled back with it: the fact stays open.
            return new ClosurePremiseOutcome { Closed = false, Failed = true };
        }
    }

    /// <summary>What the two facts' subject links make of the close (design 53, section 4.4 F3; F4 is not built).</summary>
    internal sealed record Shape(string SameIdentity, string Kind, SubjectLink? Closed, SubjectLink? Closing);

    /// <summary>
    /// <c>same</c> when the two facts share a person, <c>different</c> when both have person subjects and share none, <c>unknown</c>
    /// when either has none. The kind records what happened and the close is applied either way: <c>hard</c> with no link on a side, or one
    /// identity on both sides with both classes <c>proved</c>; otherwise <c>reopenable</c>.
    /// </summary>
    internal static Shape Decide(CloseContext context)
    {
        if (context.Closed.Count == 0 || context.Closing.Count == 0)
            return new Shape("unknown", "hard", context.Closed.FirstOrDefault(), context.Closing.FirstOrDefault());
        var shared = context.Closed.Select(link => link.EntityId).Intersect(context.Closing.Select(link => link.EntityId), StringComparer.Ordinal)
            .FirstOrDefault();
        if (shared is null) return new Shape("different", "reopenable", context.Closed[0], context.Closing[0]);
        var closed = context.Closed.First(link => link.EntityId == shared);
        var closing = context.Closing.First(link => link.EntityId == shared);
        var proved = closed.ProofClass == "proved" && closing.ProofClass == "proved";
        return new Shape("same", proved ? "hard" : "reopenable", closed, closing);
    }

    private static ClosurePremiseRecord ToRecord(ClosurePremiseRequest request, CloseContext context, Shape shape) => new()
    {
        ClosedFactId = request.ClosedFactId, ClosingFactId = request.ClosingFactId, Kind = shape.Kind, State = "standing", Source = request.Source,
        ClosedDecisionId = shape.Closed?.DecisionId, ClosedDecisionRevision = shape.Closed?.DecisionId is null ? null : shape.Closed.Revision ?? 1,
        ClosingDecisionId = shape.Closing?.DecisionId, ClosingDecisionRevision = shape.Closing?.DecisionId is null ? null : shape.Closing.Revision ?? 1,
        ClosedClass = shape.Closed?.ProofClass, ClosingClass = shape.Closing?.ProofClass, SameIdentity = shape.SameIdentity,
        PriorValidUntil = context.ValidUntil, PriorValidUntilPrecision = context.ValidUntilPrecision,
        PriorValidUntilRecordedAt = context.ValidUntilRecordedAt, PriorInvalidatedReason = context.InvalidatedReason,
        PriorPeriodKey = context.PeriodKey, PriorInvalidatedAt = context.InvalidatedAt, PriorConfidence = context.Confidence,
        CreatedAtUtc = request.CreatedAtUtc,
    };

    private static ClosurePremiseOutcome Outcome(Shape shape, bool closed) => new()
    {
        Closed = closed, Kind = shape.Kind, SameIdentity = shape.SameIdentity, ClosedClass = shape.Closed?.ProofClass, ClosingClass = shape.Closing?.ProofClass,
    };
}
