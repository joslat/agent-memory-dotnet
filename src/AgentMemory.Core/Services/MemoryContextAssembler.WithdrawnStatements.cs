using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private bool CheckEmbeddedWithdrawals => _identity?.CheckRelativeClauses == true &&
        _options.Extraction.RequireExplicitSubjectCorrections && WriterRevision.Enabled(_options.Extraction);

    // Both claims of an unresolved pair leave the final facts: a hedged edit the claim lifecycle declined, or a claim an
    // undecided person contradicts. Neither is current until a later statement settles it. A lookup that cannot finish
    // keeps the facts, like the other recall checks.
    private async Task<IReadOnlyList<Fact>> WithholdUnresolvedClaimsAsync(IReadOnlyList<Fact> facts, string ownerId,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (_messages is not IWithdrawnStatementRepository repository || remaining <= TimeSpan.Zero) return facts;
        var ids = facts.Select(f => f.FactId).Distinct(StringComparer.Ordinal).ToArray();
        var contested = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var chunk in ids.Chunk(64))
            {
                var found = await Observed(TimedAsync("memory.recall.unresolved-claims",
                    () => repository.ReadContestedFactsAsync(chunk, ownerId, remaining, cancellationToken))).ConfigureAwait(false);
                if (found is null) return facts;
                contested.UnionWith(found);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Unresolved claim check failed ({ErrorType}).", error.GetType().Name);
            return facts;
        }
        return contested.Count == 0 ? facts : facts.Where(f => !contested.Contains(f.FactId)).ToArray();
    }

    private async Task<(IReadOnlyList<Message> Recent, IReadOnlyList<Message> Relevant)> OmitWithdrawnAsync(
        IReadOnlyList<Message> recent, IReadOnlyList<Message> relevant, string ownerId, DateTimeOffset nowUtc,
        TimeSpan? remaining, bool requiresOriginalMessages, CancellationToken cancellationToken)
    {
        bool embedded = CheckEmbeddedWithdrawals;
        var withheld = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlySet<string> conflicted = new HashSet<string>(StringComparer.Ordinal);
        if (embedded)
            foreach (var message in recent.Concat(relevant))
                if (message.Role == "user" && PersonQualifier.MayHaveRelativeClause(message.Content))
                    withheld.Add(message.MessageId);

        // If either copy disagrees or the lookup cannot finish, there is
        // no safe boundary at which to show a possibly retired activity.
        (IReadOnlyList<Message>, IReadOnlyList<Message>) Filter() => withheld.Count == 0 && conflicted.Count == 0 ? (recent, relevant) :
            (recent.Where(m => !withheld.Contains(m.MessageId) && !conflicted.Contains(m.MessageId)).ToArray(),
                relevant.Where(m => !withheld.Contains(m.MessageId) && !conflicted.Contains(m.MessageId)).ToArray());

        if (requiresOriginalMessages && withheld.Count == 0) return (recent, relevant);
        if (_messages is not IWithdrawnStatementRepository repository || remaining <= TimeSpan.Zero)
            return Filter();

        var groups = recent.Concat(relevant).GroupBy(m => m.MessageId, StringComparer.Ordinal).Take(33).ToArray();
        if (groups.Length is 0 or > 32) return Filter();
        var page = groups.Where(g => g.All(m => m.Role == "user" && m.InvalidatedAtUtc is null &&
                m.ToolCallIds.Count == 0 && m.Content.Length is > 0 and <= 4096 &&
                m.Content == g.First().Content && m.ConversationId == g.First().ConversationId &&
                m.SessionId == g.First().SessionId && m.TimestampUtc == g.First().TimestampUtc))
            .Select(g => g.First()).ToArray();
        if (page.Length == 0) return Filter();

        using var deadline = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (remaining is { } time) deadline!.CancelAfter(time);
        var token = deadline?.Token ?? cancellationToken;
        IReadOnlyList<WithdrawnStatement> evidence;
        try
        {
            // A name-only link that waits (a hedge, a doubt, a namesake) leaves two live claims that may be about one
            // person. Neither statement is shown until the identity is decided, whatever words either one used.
            if (_identity?.LinkPeopleByExactName == true)
                conflicted = await Observed(TimedAsync("memory.recall.unresolved-conflicts",
                    () => repository.ReadUnresolvedConflictsAsync(page, ownerId, remaining, token)))
                    .WaitAsync(token).ConfigureAwait(false);
            evidence = await Observed(TimedAsync("memory.recall.withdrawn-statements",
                () => repository.ReadWithdrawnStatementsAsync(page, ownerId, nowUtc, remaining, token)))
                .WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (deadline?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            return Filter();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning("Withdrawal check failed ({ErrorType}).", error.GetType().Name);
            return Filter();
        }

        if (evidence.Count > 32) return Filter();
        if (evidence.Count == 0 && withheld.Count == 0 && conflicted.Count == 0) return (recent, relevant);
        var excerpts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in page)
        {
            var claims = evidence.Where(e => e.MessageId == m.MessageId).ToArray();
            if (withheld.Contains(m.MessageId))
            {
                if (claims.Length == 0 && evidence is CheckedWithdrawalPage checkedPage &&
                    checkedPage.ClearSources.Contains(m.MessageId)) withheld.Remove(m.MessageId);
                else if (!requiresOriginalMessages && claims is [{ VerifiedRelativeClause: true } verified] &&
                    StatementExcerpt(m.Content, verified, revisions: true) is { } excerpt)
                {
                    withheld.Remove(m.MessageId);
                    excerpts.Add(m.MessageId, excerpt);
                }
                continue;
            }
            // With evidence-based retirement the claim's own words inside its saved quote locate it first.
            if (!requiresOriginalMessages && _options.Extraction.RetireWriterTargetedCorrections && claims is [var literal] &&
                LiteralClaimExcerpt(m.Content, literal) is { } cut)
                excerpts.Add(m.MessageId, cut);
            else if (!requiresOriginalMessages && claims is [var claim] && StatementExcerpt(m.Content, claim, WriterRevision.Enabled(_options.Extraction),
                    _identity?.CheckPreviousRole == true, _identity?.CheckFamilyDeclarations == true,
                    _options.Extraction.RequireExplicitSubjectCorrections) is { } text)
                excerpts.Add(m.MessageId, text);
            // With evidence-based retirement the claim's own saved quote, not the sentence's shape, locates it.
            else if (!requiresOriginalMessages && _options.Extraction.RetireWriterTargetedCorrections && claims is [var retired] &&
                ProvenanceExcerpt(m.Content, retired) is { Applies: true } provenance)
            {
                if (provenance.Excerpt is { } kept) excerpts.Add(m.MessageId, kept);
                else withheld.Add(m.MessageId);
            }
        }
        if (excerpts.Count == 0) return Filter();
        Message Copy(Message m) => excerpts.TryGetValue(m.MessageId, out var text)
            ? m with { Content = text, Embedding = null } : m;
        var (left, right) = Filter();
        return (left.Select(Copy).ToArray(), right.Select(Copy).ToArray());
    }

    // The saved quote of a sole retired claim with no retained statement, or null.
    private static (int Start, int End)? QuoteRange(WithdrawnStatement claim, int length)
    {
        static int? Offset(object? value) => value switch
        {
            int n => n,
            JsonElement { ValueKind: JsonValueKind.Number } j when j.TryGetInt32(out var n) => n,
            _ => null
        };
        if (claim is not { IsSoleClaim: true, Retained: null, VerifiedRepeat: false, VerifiedRelativeClause: false, Contested: null } ||
            string.IsNullOrEmpty(claim.Subject) || string.IsNullOrEmpty(claim.Object) ||
            !claim.Metadata.TryGetValue(SourceQuoteMetadata.StartKey, out var from) ||
            !claim.Metadata.TryGetValue(SourceQuoteMetadata.EndKey, out var to) ||
            Offset(from) is not { } start || Offset(to) is not { } end || start < 0 || end > length || start >= end)
            return null;
        return (start, end);
    }

    // Cut a retired claim by its own words: "predicate object" occurring once, as whole words, inside its saved quote, and
    // nowhere else in the turn. The rest of the turn stays as said. Anything else is left to the other checks.
    internal static string? LiteralClaimExcerpt(string text, WithdrawnStatement claim)
    {
        if (QuoteRange(claim, text.Length) is not var (start, end) || string.IsNullOrWhiteSpace(claim.Predicate) ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        var literal = claim.Predicate + " " + claim.Object;
        int at = text.IndexOf(literal, StringComparison.Ordinal);
        if (at < start || at + literal.Length > end || text.IndexOf(literal, at + 1, StringComparison.Ordinal) >= 0 ||
            at > 0 && char.IsLetterOrDigit(text[at - 1]) ||
            at + literal.Length < text.Length && char.IsLetterOrDigit(text[at + literal.Length])) return null;
        var excerpt = text[..at] + "[…]" + text[(at + literal.Length)..];
        return excerpt.Contains(claim.Object, StringComparison.OrdinalIgnoreCase) ? null : excerpt;
    }

    // Elide a retired claim through its saved quote offsets. Keep the text up to the person's name inside the quote and
    // drop the rest of the quote. Withhold the turn when the name cannot be kept without the retired value. Applies only
    // to the turn's sole claim with no retained statement; anything else stays with the existing checks.
    internal static (bool Applies, string? Excerpt) ProvenanceExcerpt(string text, WithdrawnStatement claim)
    {
        if (QuoteRange(claim, text.Length) is not var (start, end)) return (false, null);
        if (InstructionLikeContentDetector.IsMatch(text)) return (true, null);
        int name = text.IndexOf(claim.Subject, start, end - start, StringComparison.Ordinal);
        if (name < 0) return (true, null);
        var kept = text[..(name + claim.Subject.Length)];
        if (kept.Contains(claim.Object, StringComparison.OrdinalIgnoreCase)) return (true, null);
        var rest = text[end..].TrimEnd();
        return (true, kept + " […]" + (rest.Length == 0 ? "" : " " + rest.TrimStart()));
    }

    // Only elide one literal, self-contained assertion. Never reconstruct a quote from fact fields.
    internal static string? StatementExcerpt(string text, WithdrawnStatement claim, bool revisions = false,
        bool previousRole = false, bool declarations = false, bool contrasts = false)
    {
        static bool Plain(string part) => !string.IsNullOrWhiteSpace(part) && part.Trim() == part &&
            part.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-');
        if (claim.Metadata.ContainsKey("subject_surface") || claim.Metadata.ContainsKey("object_surface") ||
            !Plain(claim.Subject) || !Plain(claim.Predicate) || !Plain(claim.Object) ||
            InstructionLikeContentDetector.IsMatch(text))
            return null;
        if (claim.VerifiedRelativeClause)
        {
            if (!revisions || claim is not { IsSoleClaim: true, OriginalSubjectText: true, Retained: null,
                    VerifiedRepeat: false, Contested: null } ||
                !MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) ||
                PersonQualifier.RelativeClause(text, claim.Subject, claim.Predicate, claim.Object) is not { } clause)
                return null;
            return text[..(clause.SubjectEnd + 2)] + "[…]" + text[clause.ClauseEnd..];
        }
        var sentence = $"{claim.Subject} {claim.Predicate} {claim.Object}";
        var start = text.IndexOf(sentence, StringComparison.Ordinal);
        if (claim.Contested is { } disputed)
        {
            var citation = disputed.Claim;
            if (!claim.IsSoleClaim || claim.Retained is not null || claim.VerifiedRepeat ||
                citation.ActivityPredicate != claim.Predicate || citation.ActivityObject != claim.Object ||
                !MatchesSourceOffsets(claim.Metadata, citation.ActionQuoteStart ?? citation.QuoteStart,
                    citation.ActionQuoteEnd ?? citation.QuoteEnd, exact: true) ||
                !RoleCollision.TerminalClaim(citation, text, disputed.Source, disputed.Role, claim.Subject)) return null;
            // Both citation shapes cover exactly this suffix. Keep the
            // complete disputed description, including its punctuation.
            string suffix = $" {claim.Predicate} {claim.Object}.";
            return text[..^suffix.Length] + " […]";
        }
        if (revisions && claim is { IsSoleClaim: true, Retained: null, VerifiedRepeat: false } &&
            (text.StartsWith(WriterRevision.Prefix, StringComparison.Ordinal) ||
                claim.OriginalSubjectText && WriterRevision.CorrectionStart(text) > 0) &&
            MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) &&
            WriterRevision.ReadRole(text, claim.Subject, claim.Predicate, claim.Object, correction: true) is { } corrected)
            return text[..corrected.SubjectEnd] + " […]";
        if (claim is { IsSoleClaim: true, Retained: null, VerifiedRepeat: false, OriginalSubjectText: true } &&
            MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true))
        {
            if (previousRole && PreviousPersonRole.Read(text, claim.Subject, claim.Predicate, claim.Object,
                allowResumption: declarations) is { } earlier)
                return text[..earlier.SubjectEnd] + " […]";
            if (previousRole && declarations && revisions &&
                PreviousPersonRole.ReadWithdrawal(text, claim.Subject, claim.Predicate, claim.Object) is { } withdrawal)
                return text[..withdrawal.Actor.SubjectEnd] + " […]";
            if (previousRole && declarations && revisions && contrasts &&
                PreviousPersonRole.ReadContrast(text, claim.Subject, claim.Predicate, claim.Object) is { } contrast)
                return text[..contrast.SubjectEnd] + " […]";
            if (previousRole && declarations && revisions &&
                PreviousPersonRole.ReadNamedStatement(text, claim.Subject, claim.Predicate, claim.Object) is { } directed)
                return text[..directed.SubjectEnd] + " […]";
            if (revisions && WriterRevision.ReadActivity(text, claim.Subject, claim.Predicate, claim.Object) is { } activity)
                return text[..activity.SubjectEnd] + " […]";
            if (revisions && text.StartsWith(WriterRevision.Prefix, StringComparison.Ordinal) &&
                ReciprocalPersonRole.Description(text[WriterRevision.Prefix.Length..], claim.Subject,
                    claim.Predicate, claim.Object) is { } inverse)
                return text[..(WriterRevision.Prefix.Length + inverse.End)] + " […]";
            if (start >= 0 && text.Contains('?') &&
                PersonQualifier.Statement(text, claim.Subject, claim.Predicate, claim.Object) is { } reminder)
                return text[..reminder.SubjectEnd] + " […]";
        }
        if (claim is { IsSoleClaim: true, Retained: null } &&
            DistinctActorExcerpt(text, claim) is { } distinct) return distinct;
        if (claim is { IsSoleClaim: true, VerifiedRepeat: true, Retained: null } &&
            PersonQualifier.NamedRole(text, claim.Subject, claim.Predicate, claim.Object) is { } repeated &&
            MatchesSourceOffsets(claim.Metadata, text.IndexOf(claim.Subject, StringComparison.Ordinal), text.Length, exact: true))
            return text[..repeated.SubjectEnd] + " […]";
        if (MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) &&
            (claim.Retained is { } other ? SourceQuoteMetadata.SameWholeQuote(claim.Metadata, other.Metadata) : claim.IsSoleClaim) &&
            SeparateRoleAndActivity(text, claim, claim.Retained) is { } excerpt) return excerpt;
        if (claim.Retained is { } role && text.EndsWith('.') && text.IndexOf('.') == text.Length - 1 &&
            !role.Metadata.ContainsKey("subject_surface") && !role.Metadata.ContainsKey("object_surface") &&
            PersonQualifier.TryPriorAssertion(text, claim.Subject, claim.Predicate, claim.Object, out var introduction) &&
            introduction is { } actor && actor.Source == role.Subject && actor.Role == role.Predicate &&
            role.Object == claim.Subject && CoversSharedActor(text, role, claim))
        {
            // Both facts share the same subject mention. The complete actor
            // grammar proved that this exact action is the terminal clause.
            var action = $" {claim.Predicate} {claim.Object}.";
            var description = text[..^action.Length];
            if (description.EndsWith(" who", StringComparison.Ordinal) ||
                description.EndsWith(" and", StringComparison.Ordinal)) description = description[..^4];
            return description.TrimEnd(',') + " […]";
        }
        // A second claim can describe the same actor. Preserve it only
        // when both full quotes and the direction of the role agree.
        if (claim.Retained is { } sibling && text.EndsWith('.') && sibling.Object == claim.Subject &&
            MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) &&
            SourceQuoteMetadata.SameWholeQuote(claim.Metadata, sibling.Metadata) &&
            PersonQualifier.NamedRole(text, claim.Subject, claim.Predicate, claim.Object) is { } shared &&
            shared.Source == sibling.Subject && shared.Role == sibling.Predicate)
            return text[..shared.SubjectEnd] + " […]";
        if (claim.Retained is null && text.EndsWith('.') &&
            MatchesSourceOffsets(claim.Metadata, 0, text.Length - 1) &&
            PersonQualifier.NamedRole(text, claim.Subject, claim.Predicate, claim.Object,
                allowDescription: MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true)) is { } named &&
            (IdentityRelationCue.IsPersonalRole(named.Role) || MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true)))
        {
            // The actor proof ends before an additive modifier. For a
            // verified whole quote preserve every word up to the verb.
            int boundary = named.SubjectEnd;
            if (revisions && claim is { OriginalSubjectText: true, IsSoleClaim: true, VerifiedRepeat: false } &&
                MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) &&
                text[boundary..] == $" also {claim.Predicate} {claim.Object}.") boundary += " also".Length;
            return text[..boundary] + " […]";
        }
        if (start < 0 && claim.Retained is null && text.EndsWith('.') &&
            MatchesSourceOffsets(claim.Metadata, 0, text.Length - 1) &&
            PersonQualifier.Statement(text, claim.Subject, claim.Predicate, claim.Object) is { } qualified &&
            // Without a delimiter, an intervening adverb can also modify the earlier action.
            (text[qualified.SubjectEnd - 1] is ',' or ')' ||
                text[qualified.SubjectEnd..] == $" {claim.Predicate} {claim.Object}."))
        {
            // Omit just the withdrawn main action. Do not turn the remaining
            // qualifier into a new sentence or replace a stored message.
            return text[..qualified.SubjectEnd] + " […]";
        }
        // The entire description or separate reference stays verbatim.
        // Use the original subject observation only to detect edits. Its
        // assignment may still be open or may already have been revoked.
        if (claim is { IsSoleClaim: true, Retained: null, VerifiedRepeat: false, OriginalSubjectText: true } &&
            text.Length > sentence.Length + 1 && MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true) &&
            !PersonQualifier.UncertainAction(claim.Predicate, claim.Object) &&
            ReviewedPersonAction.Asserts(text, claim.Subject, claim.Predicate, claim.Object, grouped: false))
        {
            string action = $" {claim.Predicate} {claim.Object}.";
            return text[..^action.Length] + " […]";
        }
        if (start < 0 || start != text.LastIndexOf(sentence, StringComparison.OrdinalIgnoreCase) ||
            start != text.IndexOf(sentence, StringComparison.OrdinalIgnoreCase)) return null;
        var end = start + sentence.Length;
        if (end == text.Length || text[end] is not ('.' or '!')) return null;
        var stop = end + 1;
        if (stop < text.Length && !char.IsWhiteSpace(text[stop])) return null;
        if (!MatchesSourceOffsets(claim.Metadata, start, end)) return null;
        // A description can depend on a removed name even without a
        // pronoun. A second fact about "the apprentice" is not sufficient
        // to identify that person once their introduction disappears.
        if (stop < text.Length && claim.Object.Any(char.IsUpper))
        {
            var tail = text[stop..];
            if (tail.Split([' ', '\t', '\r', '\n', ',', '.', '!', '?', ':', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Any(w => w.ToLowerInvariant() is "the" or "both" or "former" or "latter")) return null;
        }

        if (claim.Retained is { } kept)
        {
            if (kept.Metadata.ContainsKey("subject_surface") || kept.Metadata.ContainsKey("object_surface") ||
                !Plain(kept.Subject) || !Plain(kept.Predicate) || !Plain(kept.Object) ||
                !HasSeparateSentence(text, start, stop, kept)) return null;
            return text[..start] + "[…]" + text[stop..];
        }

        if (text.IndexOfAny(['"', '“', '”', '‘', '’', '\'', '`']) >= 0) return null;
        var prefix = text.AsSpan(0, start).TrimEnd();
        if (!prefix.IsEmpty && (prefix.Length == start || prefix[^1] is not ('.' or '!' or '?'))) return null;
        if (!prefix.IsEmpty && prefix[^1] == '.')
        {
            // A title or initial immediately before a name can belong to the same sentence.
            var word = prefix[(prefix.LastIndexOf(' ') + 1)..^1];
            if (word.Length <= 3 || word.Contains('.') || char.IsUpper(word[0])) return null;
        }
        // Keep the antecedent when the remaining words may need it.
        if (RefersBack(text[stop..])) return null;
        return text[..start] + "[…]" + text[stop..];
    }

    // A distinct-person introduction is a reason to keep the wording that
    // separates the two people. Only the terminal action may be omitted.
    // This local parse must never feed a shortened name into identity resolution.
    private static string? DistinctActorExcerpt(string text, WithdrawnStatement claim)
    {
        if (!text.EndsWith('.') || !MatchesSourceOffsets(claim.Metadata, 0, text.Length, exact: true))
            return null;
        int offset = text.IndexOf(claim.Subject, StringComparison.Ordinal);
        if (offset <= 0 || text[..offset].ToLowerInvariant() is not
            ("another " or "a second " or "a different " or "one more " or "the other ")) return null;
        string statement = text[offset..];
        if (PersonQualifier.NamedRole(statement, claim.Subject, claim.Predicate, claim.Object) is not { } parsed ||
            statement[parsed.SubjectEnd..] != $" {claim.Predicate} {claim.Object}.") return null;
        return text[..(offset + parsed.SubjectEnd)] + " […]";
    }

    // The full quote must split into two independent sentences. A repeated
    // role may have no fact on this turn. Preserve its words without using
    // the role to resolve the actor or treating it as a verified fact.
    private static string? SeparateRoleAndActivity(string text, WithdrawnStatement old, RetainedStatement? live)
    {
        int split = text.IndexOf('.');
        if (split <= 0 || split >= text.Length - 1 || !text.EndsWith('.') ||
            text.IndexOf('.', split + 1) != text.Length - 1 || !char.IsWhiteSpace(text[split + 1])) return null;
        bool removeRole = live is not null && old.Object == live.Subject;
        var (actor, verb, value) = removeRole && live is not null
            ? (live.Subject, live.Predicate, live.Object) : (old.Subject, old.Predicate, old.Object);
        if (!PersonQualifier.Action(verb, value) || PersonQualifier.UncertainAction(verb, value) ||
            RefersBack(text) || value.Split(' ').Any(w => w is "both" or "former" or "latter" or "same" or "above" or
                "other" or "too" or "also" or "likewise" or "such") ||
            !PersonQualifier.TryPriorAssertion(text, actor, verb, value, out var relation) ||
            relation is not { } pair) return null;
        if (live is not null)
        {
            var (source, role, holder) = removeRole
                ? (old.Subject, old.Predicate, old.Object) : (live.Subject, live.Predicate, live.Object);
            if (holder != actor || pair.Source != source || pair.Role != role) return null;
        }
        int second = text.Length - text.AsSpan(split + 1).TrimStart().Length;
        string action = $"{actor} {verb} {value}.";
        bool actionFirst = text[..(split + 1)] == action;
        if (!actionFirst && text[second..] != action) return null;
        return actionFirst == removeRole ? text[..second] + "[…]" : "[…]" + text[(split + 1)..];
    }

    // Both sentences must account for the entire message in its original spelling.
    // The only permitted apostrophe is the possessive in a retained relationship.
    private static bool HasSeparateSentence(string text, int start, int stop, RetainedStatement kept)
    {
        var before = text.AsSpan(0, start).Trim();
        var after = text.AsSpan(stop).Trim();
        if (before.IsEmpty == after.IsEmpty || start > 0 && !char.IsWhiteSpace(text[start - 1])) return false;
        var other = before.IsEmpty ? after : before;
        if (other[^1] is not ('.' or '!')) return false;
        // A stored triple can stop at an initial or title in the middle of
        // someone's name. Check the first boundary in either order.
        var first = before.IsEmpty ? text.AsSpan(start, stop - start) : before;
        if (first[^1] == '.')
        {
            var last = first[(first.LastIndexOf(' ') + 1)..^1];
            if (last.Length <= 1 || last.ToString().ToLowerInvariant() is
                "dr" or "prof" or "mr" or "mrs" or "ms" or "mx" or "sr" or "jr" or "st" or
                "rev" or "hon" or "capt" or "sgt" or "gen" or "lt" or "col") return false;
        }
        var body = other[..^1].ToString();
        if (body != $"{kept.Subject} {kept.Predicate} {kept.Object}" &&
            body != $"{kept.Subject}'s {kept.Predicate} is {kept.Object}" &&
            body != $"{kept.Subject}’s {kept.Predicate} is {kept.Object}") return false;
        if (RefersBack(body) || body.StartsWith("as a result ", StringComparison.OrdinalIgnoreCase) ||
            body.Split(' ').Any(word => word.ToLowerInvariant() is "also" or "too" or "likewise" or "both" or
                "same" or "former" or "latter" or "above" or "so" or "therefore" or "consequently")) return false;
        var offset = text.IndexOf(body, StringComparison.Ordinal);
        return offset == text.IndexOf(body, StringComparison.OrdinalIgnoreCase) &&
            offset == text.LastIndexOf(body, StringComparison.OrdinalIgnoreCase) &&
            MatchesSourceOffsets(kept.Metadata, offset, offset + body.Length);
    }

    private static bool RefersBack(string text) =>
        text.Split([' ', '\t', '\r', '\n', ',', '.', '!', '?', ':', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Any(word => word.ToLowerInvariant() is "he" or "him" or "his" or "she" or "her" or "hers" or "it" or "its" or
                "they" or "their" or "theirs" or "them" or "those" or "this" or "these" or "that" or "there");

    private static bool CoversSharedActor(string text, RetainedStatement role, WithdrawnStatement action)
    {
        if (MatchesSourceOffsets(action.Metadata, 0, text.Length - 1) &&
            MatchesSourceOffsets(role.Metadata, 0, text.Length - 1)) return true;

        // Two separate quotes must cover the entire message, meeting only
        // at the single name shared by the role and the withdrawn activity.
        var start = text.IndexOf(action.Subject, StringComparison.Ordinal);
        return start > role.Subject.Length && text.StartsWith(role.Subject, StringComparison.Ordinal) &&
            start == text.LastIndexOf(action.Subject, StringComparison.OrdinalIgnoreCase) &&
            MatchesSourceOffsets(role.Metadata, 0, start + action.Subject.Length, exact: true) &&
            MatchesSourceOffsets(action.Metadata, start, text.Length, exact: true);
    }

    private static bool MatchesSourceOffsets(IReadOnlyDictionary<string, object> metadata, int start, int end,
        bool exact = false)
    {
        // A writer may have grounded the fact in a different part of this turn.
        static int? Offset(object? value) => value switch
        {
            int n => n,
            JsonElement { ValueKind: JsonValueKind.Number } j when j.TryGetInt32(out var n) => n,
            _ => null
        };
        var hasStart = metadata.TryGetValue(SourceQuoteMetadata.StartKey, out var from);
        var hasEnd = metadata.TryGetValue(SourceQuoteMetadata.EndKey, out var to);
        if (exact) return Offset(from) == start && Offset(to) == end;
        return !hasStart && !hasEnd || Offset(from) == start && (Offset(to) == end || Offset(to) == end + 1);
    }
}
