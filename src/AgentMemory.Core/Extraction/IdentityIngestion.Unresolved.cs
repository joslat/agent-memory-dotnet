using System.Security.Cryptography;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services;

namespace AgentMemory.Core.Extraction;

/// <summary>
/// Opt-in (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>): the mentions of a turn no kept
/// identity path confirms, kept as <see cref="UnresolvedMention"/> records. Two inputs: each implied reference identity
/// refused (with the entity it pointed at and the refusing check's code) and the names the writer listed in the last
/// message. A mention becomes a record only when the write is owned and the mention is not the owner, it is said whole in
/// the message, no decision of the turn covers it, it fits live stored entities of the owner, and it holds a proper word or
/// is a candidate's very name; one record per message and canonical words (a refused reference wins and the candidates
/// merge), at most eight a turn in quote order. A record never creates or changes an entity, a decision, a binding or an
/// alias, and no model is called.
/// </summary>
internal sealed partial class IdentityIngestion
{
    // At most this many records a turn, candidates a record and characters of said words.
    internal const int UnresolvedPerTurn = 8;
    internal const int UnresolvedCandidates = 5;
    internal const int UnresolvedSaidChars = 120;
    internal const string UnresolvedPrefix = "unresolved-mention-";

    private readonly IEntityRepository? _fitting;

    /// <summary>An implied reference identity refused, and the code of the check that refused it.</summary>
    internal sealed record RefusedReference(ExtractedEntity Mention, string Code);

    /// <summary>Whether records can be kept here: identity on, an entity store to fit names against, a backend that keeps them.</summary>
    internal bool KeepsUnresolvedMentions => Enabled && _fitting is not null && _repository!.SupportsUnresolvedMentions;

    /// <summary>Whether scanned records are read (<see cref="IdentityResolutionOptions.ReadUnresolvedMentions"/>).</summary>
    internal bool ReadsUnresolvedMentions => KeepsUnresolvedMentions && _configuration.ReadUnresolvedMentions && _reader is not null;

    /// <summary>Whether the placement reader is on (<see cref="IdentityResolutionOptions.PlaceSharedNames"/>).</summary>
    internal bool PlacesSharedNames => _configuration.PlaceSharedNames;

    /// <summary>Whether a gated reference judged different keeps its plan (<see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>).</summary>
    internal bool KeepsMentionsJudgedDifferent => Enabled && _configuration.KeepMentionsJudgedDifferent;

    /// <summary>
    /// Whether an implied reference identity did not confirm is kept as its own mention
    /// (<see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>): a gated reference whose plan is still pending on
    /// the referred candidate and whose last refusing check is the reader's <c>gated_different</c>. Any other refusal is dropped
    /// as before.
    /// </summary>
    internal static bool KeptAsJudgedDifferent(IdentityDecisionWrite plan, ExtractedEntity mention, bool on) =>
        on && mention.Reference is { Implied: true, Gated: true } reference &&
        plan.Decision.Status == IdentityDecisionKind.Pending &&
        plan.Decision.PendingEntityIds.Contains(reference.EntityId, StringComparer.Ordinal) &&
        plan.Decision.Diagnostics.LastOrDefault(code => code.StartsWith("gated_", StringComparison.Ordinal) ||
            code.StartsWith("writer_reference_", StringComparison.Ordinal) && code != "writer_reference_implied" &&
            code != "writer_reference_full_name") == "gated_different";

    /// <summary>
    /// The gated reference a scanned record stands for, its said words pointing at its first candidate and
    /// typed as that entity. Null for a record that is not a scan, or whose candidate is gone or not the owner's own.
    /// </summary>
    internal async Task<ExtractedEntity?> RecordReferenceAsync(UnresolvedMention record, string owner, CancellationToken cancellationToken)
    {
        if (!ReadsUnresolvedMentions || !string.Equals(record.Origin, ListedMention.ScanOrigin, StringComparison.Ordinal) ||
            record.CandidateIds is not [var first, ..] || string.IsNullOrWhiteSpace(record.Said)) return null;
        var entity = await _fitting!.GetByIdAsync(first, cancellationToken).ConfigureAwait(false);
        if (entity is null || !string.Equals(entity.OwnerId, owner, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(entity.Type))
            return null;
        return new ExtractedEntity
        {
            Name = record.Said, Type = entity.Type, Confidence = 1,
            Reference = new ExtractedEntityReference { EntityId = first, Quote = record.Said, Implied = true, Gated = true },
        };
    }

    private sealed record Draft(string Said, int Start, int End, string Canonical, string? Type, string? Pointer, string Origin,
        string? Code, IReadOnlyList<string> Candidates);

    /// <summary>
    /// The turn's records, from the refused implied references and the listed names, after the turn's decisions were
    /// planned (<paramref name="plans"/>, every status) with the stored entities their mentions referred to
    /// (<paramref name="references"/>). Empty for a write that is not owned. Reads only the owner's live entities.
    /// </summary>
    internal async Task<IReadOnlyList<UnresolvedMention>> UnresolvedAsync(IReadOnlyList<RefusedReference> refused,
        IReadOnlyList<ListedMention> listed, IReadOnlyList<IdentityDecisionWrite> plans, IReadOnlySet<string> references,
        Message message, MemoryScope? scope, CancellationToken cancellationToken)
    {
        if (!KeepsUnresolvedMentions || SharedScopes.WriteOwner(scope) is not { Length: > 0 } owner ||
            message.Content is not { Length: > 0 } text) return [];
        var owned = MemoryScope.For(owner, includeShared: false);
        // (a) before (b): a refused reference wins a canonical said both give.
        var inputs = refused.Where(item => item.Mention.Reference is not null)
            .Select(item => (Said: item.Mention.Reference!.Quote, At: (int?)null, Type: (string?)item.Mention.Type,
                Pointer: (string?)item.Mention.Reference.EntityId, Origin: UnresolvedMention.RefusedOrigin, Code: (string?)item.Code))
            .Concat(listed.Select(item => (Said: item.Said, At: (int?)item.QuoteStart, Type: item.Type, Pointer: item.EntityId,
                Origin: item.Origin == ListedMention.ListedOrigin ? ListedMention.ListedOrigin : ListedMention.ScanOrigin, Code: (string?)null)));
        var drafts = new Dictionary<string, Draft>(StringComparer.Ordinal);
        // Successful turns reconcile the offered mentions with one outcome each.
        // Never put source words, identifiers or free-form refusal text in a tag.
        const string operation = "memory.extract.resolution";
        const string prefix = "identity.unresolved_mention.";
        var offered = 0;
        foreach (var input in inputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            offered++;
            // 1. Not the owner (the write is owned, above). 2. Said whole in the message.
            if (!string.IsNullOrWhiteSpace(input.Said) && MemoryUserNames.IsSelf(input.Said))
            {
                SpanCounts.AddToCurrent(operation, prefix + "self");
                continue;
            }
            if (string.IsNullOrWhiteSpace(input.Said) || WholeIn(text, input.Said.Trim(), input.At) is not { } at)
            {
                SpanCounts.AddToCurrent(operation, prefix + "no_span");
                continue;
            }
            // 3. Coverage uses the source span when two different names share a proper word.
            if (Covered(text, at, input.Type, input.Pointer, plans, references))
            {
                SpanCounts.AddToCurrent(operation, prefix + "covered");
                continue;
            }
            // 4. Fits: a first naming records nothing.
            var fits = await FitAsync(text[at.Start..at.End], input.Type, input.Pointer, owned, cancellationToken).ConfigureAwait(false);
            if (fits.Count == 0)
            {
                SpanCounts.AddToCurrent(operation, prefix + "no_fit");
                continue;
            }
            // 6. Trimmed to the words that fit ("Yesterday Ana" is "Ana"), and fitted again as trimmed.
            var trimmed = TrimToFit(text, at, fits);
            if (trimmed != at)
            {
                at = trimmed;
                if (Covered(text, at, input.Type, input.Pointer, plans, references))
                {
                    SpanCounts.AddToCurrent(operation, prefix + "covered");
                    continue;
                }
                fits = await FitAsync(text[at.Start..at.End], input.Type, input.Pointer, owned, cancellationToken).ConfigureAwait(false);
                if (fits.Count == 0)
                {
                    SpanCounts.AddToCurrent(operation, prefix + "no_fit");
                    continue;
                }
            }
            var said = text[at.Start..at.End];
            if (said.Length > UnresolvedSaidChars)
            {
                SpanCounts.AddToCurrent(operation, prefix + "too_long");
                continue;
            }
            // 5. A proper word, or a candidate's very name ("my sister" alone records nothing).
            if (RecordProperWords(said).Count == 0 &&
                !fits.Any(entity => string.Equals(entity.Name.Trim(), said, StringComparison.OrdinalIgnoreCase)))
            {
                SpanCounts.AddToCurrent(operation, prefix + "no_name_evidence");
                continue;
            }
            var canonical = MemoryTripleCanonicalizer.CanonicalValue(said);
            var candidates = fits.Select(entity => entity.EntityId).Distinct(StringComparer.Ordinal).ToList();
            // The pointer is kept only as the owner's live entity (the fitting read puts it first then): a record never names
            // another owner's id.
            var pointer = input.Pointer is { } pointed && candidates.Contains(pointed, StringComparer.Ordinal) ? pointed : null;
            // 6. One record per message and canonical said; the first input wins and the candidate lists merge.
            if (drafts.TryGetValue(canonical, out var first))
            {
                SpanCounts.AddToCurrent(operation, prefix + "duplicate");
                drafts[canonical] = first with
                {
                    Candidates = [.. first.Candidates.Concat(candidates).Distinct(StringComparer.Ordinal).Take(UnresolvedCandidates)],
                };
                continue;
            }
            drafts[canonical] = new(said, at.Start, at.End, canonical, input.Type, pointer, input.Origin, input.Code,
                [.. candidates.Take(UnresolvedCandidates)]);
        }
        // 7. At most eight a turn, in quote order.
        var now = _clock.GetUtcNow();
        var records = drafts.Values.OrderBy(draft => draft.Start).ThenBy(draft => draft.Canonical, StringComparer.Ordinal)
            .Take(UnresolvedPerTurn)
            .Select(draft => new UnresolvedMention
            {
                Id = UnresolvedId(owner, message.MessageId, draft.Canonical), OwnerId = owner,
                Said = draft.Said, SaidCanonical = draft.Canonical, SaidType = draft.Type,
                QuoteStart = draft.Start, QuoteEnd = draft.End,
                SaidAtUtc = message.TimestampUtc == default ? null : message.TimestampUtc, CreatedAtUtc = now,
                SourceMessageIds = [message.MessageId], CandidateIds = draft.Candidates, PointerId = draft.Pointer,
                Origin = draft.Origin, RefusalCode = draft.Code,
            }).ToList();
        if (offered == 0) SpanCounts.AddToCurrent(operation, prefix + "empty");
        SpanCounts.AddToCurrent(operation, prefix + "inputs", offered);
        SpanCounts.AddToCurrent(operation, prefix + "capped", drafts.Count - records.Count);
        foreach (var origin in records.GroupBy(record => record.Origin, StringComparer.Ordinal))
            SpanCounts.AddToCurrent(operation, prefix + origin.Key, origin.Count());
        return records;
    }

    /// <summary>
    /// Writes the turn's records in its identity transaction, after its facts are bound: each linked from the facts written
    /// in the same turn whose subject or object is its said words (the test fact binding uses).
    /// </summary>
    public async Task SaveUnresolvedAsync(IReadOnlyList<UnresolvedMention> mentions, FactPersistenceResult persisted,
        string? ownerId, CancellationToken cancellationToken)
    {
        if (mentions.Count == 0 || string.IsNullOrEmpty(ownerId) || !KeepsUnresolvedMentions) return;
        var facts = persisted.WrittenFacts.DistinctBy(fact => fact.FactId).ToList();
        var linked = mentions.Where(mention => string.Equals(mention.OwnerId, ownerId, StringComparison.Ordinal))
            .Select(mention => mention with
            {
                FactIds = [.. facts.Where(fact => fact.SourceMessageIds.Intersect(mention.SourceMessageIds, StringComparer.Ordinal).Any() &&
                        (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) == mention.SaidCanonical ||
                         MemoryTripleCanonicalizer.CanonicalValue(fact.Object) == mention.SaidCanonical))
                    .Select(fact => fact.FactId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            }).ToList();
        if (linked.Count > 0)
            await _repository!.SaveUnresolvedMentionsAsync(linked, ownerId, cancellationToken, keepWholeRecord: _configuration.WholeRecord.Enabled).ConfigureAwait(false);
    }

    /// <summary>"unresolved-mention-" and the SHA-256 of the owner, the message and the canonical words.</summary>
    internal static string UnresolvedId(string owner, string messageId, string canonical) =>
        UnresolvedPrefix + Convert.ToHexString(SHA256.HashData(IdentityDecisionPayload.Serialize(new { owner, message = messageId, said = canonical })))
            .ToLowerInvariant();

    private Task<IReadOnlyList<Entity>> FitAsync(string said, string? type, string? pointer, MemoryScope owned,
        CancellationToken cancellationToken) =>
        _fitting!.FindFittingAsync(said.Trim(), [.. RecordProperWords(said).Order(StringComparer.Ordinal)], FittingTypes(type), pointer, owned,
            UnresolvedCandidates, cancellationToken);

    /// <summary>A person fits people; an organisation or a place fits either; anything else, or no type, fits any type.</summary>
    private static IReadOnlyCollection<string>? FittingTypes(string? type) => (type ?? "").Trim().ToUpperInvariant() switch
    {
        "PERSON" => ["PERSON"],
        "ORGANIZATION" or "LOCATION" => ["ORGANIZATION", "LOCATION"],
        _ => null,
    };

    private static bool Covered(string text, (int Start, int End) span, string? type, string? pointer, IReadOnlyList<IdentityDecisionWrite> plans,
        IReadOnlySet<string> references)
    {
        if (pointer is not null && references.Contains(pointer)) return true;
        var said = text[span.Start..span.End];
        var proper = RecordProperWords(said);
        foreach (var decision in plans.Select(plan => plan.Decision))
        {
            if (pointer is not null && (string.Equals(decision.ConfirmedEntityId, pointer, StringComparison.Ordinal) ||
                decision.PendingEntityIds.Contains(pointer, StringComparer.Ordinal))) return true;
            var sameGroup = type is null || KindGroup(type) == KindGroup(decision.Observation.Type);
            foreach (var name in decision.Observation.Aliases.Prepend(decision.Observation.Name))
            {
                if (SaidWhole(name, said) is not null) return true;
                if (!sameGroup || proper.Count == 0) continue;
                var nameWords = RecordProperWords(name);
                if (!nameWords.Overlaps(proper)) continue;
                if (proper.IsSubsetOf(nameWords) || nameWords.IsSubsetOf(proper) || !OccursApart(text, name.Trim(), span)) return true;
            }
        }
        return false;
    }

    /// <summary>A decision name occurs in the source and none of its occurrences overlap the listed mention.</summary>
    private static bool OccursApart(string text, string name, (int Start, int End) span)
    {
        var found = false;
        // The lookahead allows overlapping hits, so a separate first hit cannot hide a later hit inside the mention.
        foreach (var occurrence in Regex.EnumerateMatches(text, $"(?={WholeNamePattern(name)})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IdentityPatterns.Timeout))
        {
            if (occurrence.Index < span.End && occurrence.Index + name.Length > span.Start) return false;
            found = true;
        }
        return found;
    }

    private static string WholeNamePattern(string said) => $@"(?<![\p{{L}}\p{{M}}]){Regex.Escape(said)}(?![\p{{L}}\p{{M}}])";

    /// <summary>Where the words stand whole in the text, in any case: at <paramref name="at"/> when they are there, else the first.</summary>
    private static (int Start, int End)? WholeIn(string text, string said, int? at)
    {
        if (said.Length == 0) return null;
        static bool Letter(string text, int index) => index >= 0 && index < text.Length &&
            (char.IsLetter(text[index]) || char.GetUnicodeCategory(text[index]) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark);
        if (at is int start && start >= 0 && start + said.Length <= text.Length &&
            string.Compare(text, start, said, 0, said.Length, StringComparison.OrdinalIgnoreCase) == 0 &&
            !Letter(text, start - 1) && !Letter(text, start + said.Length))
            return (start, start + said.Length);
        var match = Regex.Match(text, WholeNamePattern(said),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
        return match.Success ? (match.Index, match.Index + match.Length) : null;
    }

    /// <summary>
    /// The words of <paramref name="at"/> from the first to the last that a fitting entity's name or alias holds (or, three
    /// letters or more, starts a word of); unchanged when every word fits, when one word is said, or when none fits.
    /// </summary>
    private static (int Start, int End) TrimToFit(string text, (int Start, int End) at, IReadOnlyList<Entity> fits)
    {
        var words = RecordWord.Matches(text[at.Start..at.End]).ToList();
        if (words.Count < 2) return at;
        var held = fits.SelectMany(entity => entity.Aliases.Prepend(entity.Name)).SelectMany(AllWords).ToHashSet(StringComparer.Ordinal);
        string Bare(string word) => RecordPossessiveEnd.Replace(word, "");
        bool Fits(string word) => AllWords(Bare(word)) is { Count: > 0 } letters &&
            letters.All(w => held.Contains(w) || w.Length >= 3 && held.Any(h => h.StartsWith(w, StringComparison.Ordinal)));
        var first = words.FindIndex(word => Fits(word.Value));
        var last = words.FindLastIndex(word => Fits(word.Value));
        if (first < 0 || (first == 0 && last == words.Count - 1)) return at;
        return (at.Start + words[first].Index, at.Start + words[last].Index + Bare(words[last].Value).Length);
    }

    /// <summary>
    /// The capitalised words of a name, lower case, without a possessive's owner ("Ana's flat" names no Ana), the place it is
    /// in ("the house in Cape Coast") or small words: the writer's proper name words (MemoryWriterOps.ProperNameWords).
    /// </summary>
    internal static HashSet<string> RecordProperWords(string name)
    {
        var text = RecordPlaceItIsIn.Replace(name ?? "", "");
        text = RecordPossessiveOwner.Replace(text, " ");
        return RecordProperWord.Matches(text).Select(match => match.Value.ToLowerInvariant())
            .Where(word => !RecordSmallWords.Contains(word)).ToHashSet(StringComparer.Ordinal);
    }

    private static readonly Regex RecordWord = new(@"[\p{L}\p{M}\p{N}][\p{L}\p{M}\p{N}'’\-]*", RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
    private static readonly Regex RecordPossessiveEnd = new(@"['’]s$", RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
    private static readonly Regex RecordPlaceItIsIn = new(@"\s+in\s+\p{Lu}.*$", RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
    private static readonly Regex RecordPossessiveOwner = new(
        @"(?:\b(?:her|his|my|our|their|your|the)\s+)?(?:\b\p{Lu}[\p{L}\p{M}]*\.?\s+){0,3}[\p{L}\p{M}]+['’]s(?=\s|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, IdentityPatterns.Timeout);
    private static readonly Regex RecordProperWord = new(@"(?<![\p{L}\p{M}])\p{Lu}[\p{L}\p{M}]*", RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
    private static readonly HashSet<string> RecordSmallWords = new(["the", "a", "an", "of", "and"], StringComparer.Ordinal);
}
