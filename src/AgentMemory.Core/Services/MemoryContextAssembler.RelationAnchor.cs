using System.Diagnostics;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    /// <summary>RELATION-ANCHOR: the owner's relation lines, the closest to the question first, and the words that mean the owner.</summary>
    internal sealed record RelationLines(IReadOnlyList<Fact> Lines, ReferentLane.Owner Owner);

    /// <summary>RELATION-ANCHOR: the referents' strict facts the reader's pool and the lane lack, and whom the question refers to.</summary>
    internal sealed record AnchoredLines(IReadOnlyList<Fact> Facts, IReadOnlyList<ReferentLane.Referent> About);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoSpellings =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// RELATION-ANCHOR (<see cref="RecallOptions.FactSelectionRelationAnchor"/>), first half, started beside the fact search: the
    /// owner's live relation lines (<see cref="RelationAnchor.IsRelation"/>), the closest to <paramref name="embedding"/> first
    /// (the store's order, oldest first, without one), each text once, at most <see cref="RecallOptions.MaxReferentLaneOwnerLines"/>.
    /// The store reads an owner's facts by the names they hold, so: the facts that say "user", and the name of the latest naming
    /// fact among them, which means the owner too (as the referent lane reads it); the facts under that name; then one ranking
    /// of the facts that say the owner's words or a name the owner's relation lines hold, which also holds the person-to-person
    /// lines of the people one step from the owner.
    /// </summary>
    private async Task<RelationLines> ReadRelationLinesAsync(MemoryScope scope, DateTimeOffset now, float[]? embedding,
        CancellationToken cancellationToken)
    {
        var read = await TimedAsync("memory.recall.relation_anchor.lines", () => _longTerm.FindOwnerFactsMentioningAsync(
            [ReferentLane.OwnerWord], embedding, [], RelationAnchor.ReadLimit, now, scope, cancellationToken)).ConfigureAwait(false);
        var naming = read
            .Where(f => MemoryUserNames.IsSelf(f.Subject) && MemoryUserNames.IsNamingPredicate(f.Predicate) && !string.IsNullOrWhiteSpace(f.Object))
            .OrderByDescending(f => f.CreatedAtUtc).FirstOrDefault();
        var name = MemoryUserNames.PlainName(naming?.Object);
        var owner = new ReferentLane.Owner(name);
        IReadOnlyList<string> ownerNames = [ReferentLane.OwnerWord];
        IReadOnlyList<Fact> rows = read;
        if (name is not null)
        {
            IReadOnlyList<string> named = [.. owner.Forms.Where(f => f != ReferentLane.OwnerWord)
                .Concat(name.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal)];
            ownerNames = [ReferentLane.OwnerWord, .. named];
            var more = await TimedAsync("memory.recall.relation_anchor.lines", () => _longTerm.FindOwnerFactsMentioningAsync(
                named, embedding, [], RelationAnchor.ReadLimit, now, scope, cancellationToken)).ConfigureAwait(false);
            rows = [.. read, .. more];
        }
        // The people the owner's relation lines name, by the referent lane's forms of them (never one of the owner's).
        var near = ReferentLane.SearchNames(rows
            .Where(f => Live(f, now) && owner.Holds(f) && RelationAnchor.IsRelation(f, owner))
            .SelectMany(f => ReferentLane.Forms(ReferentLane.Names(f, owner), owner, NoSpellings)));
        if (name is not null || near.Count > 0)
        {
            IReadOnlyList<string> all = [.. ownerNames.Concat(near).Distinct(StringComparer.Ordinal)];
            rows = await TimedAsync("memory.recall.relation_anchor.lines", () => _longTerm.FindOwnerFactsMentioningAsync(
                all, embedding, [], RelationAnchor.ReadLimit, now, scope, cancellationToken)).ConfigureAwait(false);
        }
        return new RelationLines(
            [.. rows.Where(f => Live(f, now) && RelationAnchor.IsRelation(f, owner)).DistinctBy(NamesakeLineJudge.FactText)
                .Take(RecallOptions.MaxReferentLaneOwnerLines)],
            owner);
    }

    /// <summary>
    /// RELATION-ANCHOR, second half, in the fact selection reader's first read: one pick-only call through the reader's judge
    /// chooses the relation lines that say whom the question refers to, told to give the lines of every step; with no gate,
    /// each reference with picked lines is told to the reader as the referent lane tells it, and the picked lines' strict facts
    /// (<see cref="ReadStrictEvidenceAsync"/>) that <paramref name="held"/> lacks follow it. Null, and the reader reads its pool
    /// as without the option, when nothing was read, the reply names nobody, a read or the call fails, a store cannot read
    /// facts by name, or <paramref name="token"/> ends with the latency budget.
    /// </summary>
    private async Task<AnchoredLines?> ReadRelationAnchorAsync(string question, IReadOnlyList<Fact> held, FactSelectionOutcome? outcome,
        CancellationToken token, CancellationToken cancellationToken)
    {
        if (outcome is not { RelationLines: { } relationRead, Scope: { } scope } || _lineJudge is null) return null;
        try
        {
            var relation = await relationRead.WaitAsync(token).ConfigureAwait(false);
            var lines = relation.Lines;
            Activity.Current?.SetTag("memory.recall.relation_anchor.lines", lines.Count);
            if (lines.Count == 0) return null;
            var reply = await TimedAsync("memory.recall.relation_anchor.anchor", () => _lineJudge.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = ReferentLane.RelationAnchorInstructions,
                DataJson = FactSelectionReader.Data(question, [.. lines.Select(NamesakeLineJudge.FactText)]),
                MaxOutputTokens = ReferentLane.AnchorOutputTokens,
                VerdictReply = true,
            }, token)).ConfigureAwait(false);
            var refs = ReferentLane.ReadRefs(reply, lines.Count).Where(r => r.Lines.Count > 0).ToArray();
            if (refs.Length == 0) return null;

            var owner = relation.Owner;
            var names = refs.SelectMany(r => r.Lines).Distinct().ToDictionary(n => n, n => ReferentLane.Names(lines[n - 1], owner));
            var spellings = await SpellingsAsync(names.Values.SelectMany(n => n), scope, token).ConfigureAwait(false);
            var about = new List<ReferentLane.Referent>();
            foreach (var reference in refs)
            {
                var each = reference.Lines.Select(n => ReferentLane.Forms(names[n], owner, spellings)).ToArray();
                if (each.All(f => f.Count == 0)) continue;
                about.Add(new ReferentLane.Referent(reference.Said,
                    [.. each.Select(ReferentLane.Longest).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]));
            }
            Activity.Current?.SetTag("memory.recall.relation_anchor.refs", about.Count);

            var evidence = await ReadStrictEvidenceAsync(refs, lines, owner, held, outcome.QueryEmbedding, scope, token).ConfigureAwait(false);
            Activity.Current?.SetTag("memory.recall.relation_anchor.evidence", evidence.Count);
            return about.Count == 0 && evidence.Count == 0 ? null : new AnchoredLines(evidence, about);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Activity.Current?.SetTag("memory.recall.relation_anchor.expired", true);
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading whom the question reaches through another person failed; the fact selection reader reads its pool as without it.");
            return null;
        }
    }

    /// <summary>
    /// RELATION-ANCHOR: the strict facts of each picked line, in the anchor's reference order and each reference's line order.
    /// A line's facts are the live facts of the owner bound to the stored person its referent end names (the entities the store
    /// says the line is about, known by a name that end's name holds or that holds it), and the facts naming that end's name or
    /// its first word when at most one stored person holds it. Of these, the <see cref="RelationAnchor.MaxEvidencePerLine"/>
    /// closest to the question whose text <paramref name="held"/> and the facts added before do not hold, at most
    /// <see cref="RelationAnchor.MaxEvidence"/> in all. The closeness is one store read of the facts that say these names; a
    /// bound fact that says none of them follows the read ones, in the store's order (newest first). Without readable bindings
    /// the unique-name rule alone; without readable people no name is unique.
    /// </summary>
    private async Task<IReadOnlyList<Fact>> ReadStrictEvidenceAsync(IReadOnlyList<ReferentLane.Ref> refs, IReadOnlyList<Fact> lines,
        ReferentLane.Owner owner, IReadOnlyList<Fact> held, float[]? embedding, MemoryScope scope, CancellationToken token)
    {
        var picked = refs.SelectMany(r => r.Lines).Distinct().Select(n => lines[n - 1]).DistinctBy(f => f.FactId).ToArray();
        var ends = picked.ToDictionary(f => f.FactId, f => RelationAnchor.EndNames(f, owner), StringComparer.Ordinal);

        var linked = await BoundEntitiesAsync(picked, scope, token).ConfigureAwait(false);
        var people = picked.ToDictionary(f => f.FactId, f => (IReadOnlyList<RecalledItemEntity>)
            [.. (linked.TryGetValue(f.FactId, out var entities) ? entities : [])
                .Where(e => ends[f.FactId].Any(end => KnownAs(e).Any(surface => RelationAnchor.Means(surface, end.Form))))
                .DistinctBy(e => e.Entity.EntityId)], StringComparer.Ordinal);
        var bound = await BoundFactsAsync([.. people.Values.SelectMany(p => p).Select(e => e.Entity.EntityId).Distinct(StringComparer.Ordinal)],
            held, scope, token).ConfigureAwait(false);
        var holders = await FormHoldersAsync(scope, token).ConfigureAwait(false);

        var binds = picked.ToDictionary(f => f.FactId, f => (IReadOnlyList<Fact>)
            [.. people[f.FactId].SelectMany(e => bound.TryGetValue(e.Entity.EntityId, out var facts) ? facts : []).DistinctBy(x => x.FactId)],
            StringComparer.Ordinal);
        var unique = picked.ToDictionary(f => f.FactId, f => RelationAnchor.Unique(
            ends[f.FactId].SelectMany(n => ReferentLane.Forms([n], owner, NoSpellings)).Select(n => n.Form), holders), StringComparer.Ordinal);
        if (unique.Values.All(u => u.Count == 0) && binds.Values.All(b => b.Count == 0)) return [];

        var search = ReferentLane.SearchNames(ends.Values.SelectMany(n => n).SelectMany(n => ReferentLane.Forms([n], owner, NoSpellings))
            .Concat(people.Values.SelectMany(p => p).SelectMany(KnownAs).Select(s => new ReferentLane.Name(ReferentLane.Words(s), s))));
        var now = _clock.GetUtcNow();
        IReadOnlyList<Fact> ranked = search.Count == 0 ? [] : await TimedAsync("memory.recall.relation_anchor.evidence", () => _longTerm.FindOwnerFactsMentioningAsync(
            search, embedding, [.. held.Select(f => f.FactId)], RelationAnchor.ReadLimit, now, scope, token)).ConfigureAwait(false);
        var rankedIds = ranked.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);

        var seen = held.Select(NamesakeLineJudge.FactText).ToHashSet(StringComparer.Ordinal);
        var added = new List<Fact>();
        foreach (var reference in refs)
            foreach (var n in reference.Lines)
            {
                var line = lines[n - 1];
                var lineBinds = binds[line.FactId];
                var boundIds = lineBinds.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
                var forms = unique[line.FactId];
                var closest = ranked
                    .Where(f => boundIds.Contains(f.FactId) || ReferentLane.HoldsForm(f.Subject, forms) || ReferentLane.HoldsForm(f.Object, forms))
                    .Concat(lineBinds.Where(f => !rankedIds.Contains(f.FactId)))
                    .Where(f => Live(f, now) && string.Equals(f.OwnerId, scope.OwnerId, StringComparison.Ordinal))
                    .Select(f => (Fact: f, Text: NamesakeLineJudge.FactText(f))).DistinctBy(x => x.Text, StringComparer.Ordinal)
                    .Where(x => !seen.Contains(x.Text)).Take(RelationAnchor.MaxEvidencePerLine).ToArray();
                foreach (var (fact, text) in closest)
                {
                    if (added.Count >= RelationAnchor.MaxEvidence) break;
                    added.Add(fact);
                    seen.Add(text);
                }
            }
        return added;
    }

    /// <summary>RELATION-ANCHOR: what a stored entity is known as: its name, its aliases and the names its bound facts used.</summary>
    private static IEnumerable<string> KnownAs(RecalledItemEntity entity) =>
        entity.Entity.Aliases.Prepend(entity.Entity.Name).Concat(entity.KeptNames).Where(s => !string.IsNullOrWhiteSpace(s));

    /// <summary>
    /// RELATION-ANCHOR: the entities the store says each picked line is about (an identity binding, or ABOUT where no binding
    /// to that entity exists), by fact id; none when the store cannot tell or the read fails.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<RecalledItemEntity>>> BoundEntitiesAsync(IReadOnlyList<Fact> picked,
        MemoryScope scope, CancellationToken token)
    {
        try
        {
            var links = await TimedAsync("memory.recall.relation_anchor.bindings", () => _longTerm.GetRecalledItemEntitiesAsync(
                [.. picked.Select(f => f.FactId)], [], scope, token)).ConfigureAwait(false);
            return links.GroupBy(l => l.ItemId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<RecalledItemEntity>)[.. g], StringComparer.Ordinal);
        }
        catch (NotSupportedException)
        {
            return new Dictionary<string, IReadOnlyList<RecalledItemEntity>>(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading the bindings of the lines whom the question refers to failed; their facts are found by a name one person holds alone.");
            return new Dictionary<string, IReadOnlyList<RecalledItemEntity>>(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// RELATION-ANCHOR: the live facts bound to each person, newest first, at most <see cref="RelationAnchor.MaxBoundFacts"/> a
    /// person, without <paramref name="held"/>; what was read before a store that cannot read them, or a failing read, stops.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlyList<Fact>>> BoundFactsAsync(IReadOnlyList<string> personIds,
        IReadOnlyList<Fact> held, MemoryScope scope, CancellationToken token)
    {
        var bound = new Dictionary<string, IReadOnlyList<Fact>>(StringComparer.Ordinal);
        if (personIds.Count == 0) return bound;
        IReadOnlyList<string> excluded = [.. held.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Take(512)];
        try
        {
            foreach (var id in personIds)
                bound[id] = await TimedAsync("memory.recall.relation_anchor.bound", () => _longTerm.GetPersonDetailsAsync(
                    [id], excluded, RelationAnchor.MaxBoundFacts, scope, token)).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading the facts bound to whom the question refers to failed; their facts are found by a name one person holds alone.");
        }
        return bound;
    }

    /// <summary>
    /// RELATION-ANCHOR: how many stored people hold each form (<see cref="RelationAnchor.Holders"/>); null, so no name is taken
    /// for one person's alone, when the people cannot be read, the read stops at its bound, or a person has more names than read.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, int>?> FormHoldersAsync(MemoryScope scope, CancellationToken token)
    {
        try
        {
            var page = await TimedAsync("memory.recall.relation_anchor.people", () => _longTerm.GetPersonNamesPageAsync(
                PersonMentions.MaxPeopleRead, scope, token)).ConfigureAwait(false);
            return page.BoundReached || page.People.Any(p => !p.Complete) ? null : RelationAnchor.Holders(page.People.Select(p => p.Surfaces));
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning(error, "Reading who holds the names of whom the question refers to failed; no name is taken for one person's alone.");
            return null;
        }
    }
}
