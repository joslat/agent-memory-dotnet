using System.Globalization;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;

namespace AgentMemory.Core.Services.Projection;

/// <summary>
/// Renders what a fact used to say, using the supersession edges live recall filters away.
/// </summary>
/// <remarks>
/// <para>
/// <b>The loss this closes.</b> Live fact recall filters <c>invalidated_at IS NULL</c>, so a
/// superseded fact is not "shown as old" — it is <i>absent</i>. A knowledge-update question therefore
/// arrives with the current answer and no cue that the answer ever changed, while the graph holds the
/// <c>SUPERSEDED_BY</c> edge that says exactly that. Knowledge-update is one of the weakest measured
/// non-episodic types.
/// </para>
/// <para>
/// <b>Exactly one extra read per recall, and it is enforced by test.</b> One batched query for the
/// whole fact section, anchored on ids already retrieved. Off ⇒ the repository is never touched, which
/// is also asserted — a feature that reads when disabled is a latency cost nobody opted into.
/// </para>
/// </remarks>
/// <remarks>
/// <para>
/// <b>The repository is optional, and that is a DI correctness requirement rather than a nicety.</b>
/// This feature is registered unconditionally and enumerably, so a hard <c>IFactRepository</c>
/// dependency would make the whole <c>IEnumerable&lt;IProjectionFeature&gt;</c> unresolvable in any
/// container that supplies its own <c>ILongTermMemoryService</c> without repositories — a shape that
/// exists today and used to work. That is the same class of break an unconditional binding with an
/// unsatisfiable dependency caused during the 1.0 lockdown, so the dependency is resolved with
/// <c>GetService</c> and the feature reports itself <b>off</b> when it is absent: a feature that cannot
/// read cannot honour the flag, and saying so through <see cref="IsEnabled"/> is more honest than
/// accepting the flag and silently contributing nothing.
/// </para>
/// </remarks>
internal sealed class SupersessionProjectionFeature(IFactRepository? facts) : IProjectionFeature
{
    public bool IsEnabled(MemoryProjectionOptions options) =>
        options.ResolveSupersessions && facts is not null;

    public async Task ApplyAsync(ProjectionState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (facts is null) return;

        var factIds = state.Facts.Select(fact => fact.FactId).ToList();
        if (factIds.Count == 0) return;

        var predecessors = await facts.GetSupersessionPredecessorsAsync(
            factIds, state.Options.MaxSupersessionChain, cancellationToken).ConfigureAwait(false);

        foreach (var fact in state.Facts)
        {
            if (!predecessors.TryGetValue(fact.FactId, out var chain) || chain.Count == 0) continue;

            var note = Render(chain, fact.Object);
            if (note is null) continue;

            state.Annotate(fact.FactId, annotation => annotation with { SupersessionNote = note });
        }
    }

    /// <summary>
    /// HISTORY-NOTES (<see cref="RecallOptions.FactSelectionHistoryNotes"/>): the note each fact of <paramref name="pool"/> would
    /// get from <see cref="ApplyAsync"/>, by fact id, from one batched read of the predecessors; facts with no note are absent.
    /// Without a repository nothing is read and the map is empty.
    /// </summary>
    internal async Task<IReadOnlyDictionary<string, string>> NotesAsync(IReadOnlyList<Fact> pool, int maxChain,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pool);
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (facts is null || pool.Count == 0) return notes;

        var ids = pool.Select(fact => fact.FactId).Distinct(StringComparer.Ordinal).ToList();
        var predecessors = await facts.GetSupersessionPredecessorsAsync(ids, maxChain, cancellationToken).ConfigureAwait(false);
        foreach (var fact in pool)
        {
            if (notes.ContainsKey(fact.FactId) || !predecessors.TryGetValue(fact.FactId, out var chain) || chain.Count == 0) continue;
            if (Render(chain, fact.Object) is { } note) notes[fact.FactId] = note;
        }
        return notes;
    }

    /// <summary>
    /// Builds <c>"(since 2023-05-12; previously Globex)"</c>, extending with <c>"; earlier …"</c>.
    /// </summary>
    /// <remarks>
    /// The date comes from the <b>most recent</b> predecessor's close, because that is the instant the
    /// current value took over — the reader's "since when?" is about the current fact, not about the
    /// oldest thing in the chain. Where a predecessor was never stamped, the date is simply omitted
    /// rather than guessed: a fabricated date in a temporal cue is worse than no cue.
    /// </remarks>
    internal static string? Render(IReadOnlyList<SupersededFact> chain, string? current = null)
    {
        // 2026-10-11: a replacement that only states the same thing more fully ("a job that fits his goals" -> "... his goals
        // and his family") is no history; its note repeats the value and cost HaluMem's update task 3 points. An earlier
        // value the current one only restates more fully is left out, and with nothing left there is no note.
        var newest = chain[0];
        var previous = chain
            .Select(entry => entry.Object)
            .Where(value => !string.IsNullOrWhiteSpace(value) && !NearlySame(value!, current))
            .ToList();
        if (previous.Count == 0) return null;

        var since = newest.EffectiveDate is { } date
            ? $"since {FactDates.Format(date, newest.EffectiveDatePrecision)}; "
            : string.Empty;

        var earlier = previous.Count == 1
            ? previous[0]
            : previous[0] + string.Concat(previous.Skip(1).Select(value => $"; earlier {value}"));

        return $"({since}previously {earlier})";
    }

    /// <summary>One value holds every word of the other (the same thing said more fully, or less).</summary>
    internal static bool NearlySame(string previous, string? current)
    {
        if (string.IsNullOrWhiteSpace(current)) return false;
        static HashSet<string> Words(string s) => [.. System.Text.RegularExpressions.Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(m => m.Value)];
        var a = Words(previous);
        var b = Words(current);
        if (a.Count == 0 || b.Count == 0) return false;
        // Only "the same, said more fully": shared words alone would hide 4 engineers becoming five.
        return a.IsSubsetOf(b) || b.IsSubsetOf(a);
    }
}
