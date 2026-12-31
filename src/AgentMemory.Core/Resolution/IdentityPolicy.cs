using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>Deterministic identity authority, separate from retrieval and candidate scoring.</summary>
internal static class IdentityPolicy
{
    /// <summary>Review reason of a candidate nominated only because it was observed in a context turn.</summary>
    internal const string ContextRootedReview = "context_rooted_review";

    /// <summary>
    /// ER-REFUSE-TO-ASK: review reason of a candidate nominated only because a writer's reference, turned away by the writer
    /// contract for its name, named it.
    /// </summary>
    internal const string WriterOfferedReview = "writer_offered_review";

    /// <summary>Review reason of a candidate whose longer name holds a bare name another candidate has exactly.</summary>
    internal const string NamesakeReview = "namesake_holds_name";

    /// <summary>
    /// ER-JOIN-EXACT: reason (and decision diagnostic) of a confirmation by
    /// <see cref="EntityIdentityPolicy.JoinSoleExactNameCandidate"/>: the only candidate left for review has the mention's type
    /// and exact proper name.
    /// </summary>
    internal const string ExactNameSoleCandidate = "exact_name_sole_candidate";

    /// <summary>Whether <paramref name="longer"/> holds <paramref name="name"/> as whole words, and is more than it.</summary>
    internal static bool HoldsName(string longer, string name) =>
        !string.IsNullOrWhiteSpace(name) && !SameName(longer, name) &&
        System.Text.RegularExpressions.Regex.IsMatch(longer,
            $@"(?<![\p{{L}}\p{{M}}]){System.Text.RegularExpressions.Regex.Escape(name.Trim())}(?![\p{{L}}\p{{M}}])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            IdentityPatterns.Timeout);

    // candidatesFinal: whether the candidates are every candidate the decision will see. Only then may
    // EntityIdentityPolicy.JoinSoleExactNameCandidate (ER-JOIN-EXACT) confirm: the planner's first pass, before its approximate
    // lookup, says false, so a rival that lookup finds is still offered. The decision write's revalidation passes every
    // candidate it has (the default).
    internal static IdentityPolicyResult Evaluate(ExtractedEntity mention,
        IReadOnlyList<IdentityCandidate> candidates, EntityIdentityResolutionContext context,
        EntityIdentityPolicy policy, MemoryScope? scope, bool candidatesFinal = true)
    {
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        var review = new HashSet<string>(StringComparer.Ordinal);
        var confirmed = new HashSet<string>(StringComparer.Ordinal);
        var incomplete = new HashSet<string>(StringComparer.Ordinal);
        var reasons = new SortedDictionary<string, string>(StringComparer.Ordinal);
        // A verified host key identifies a reference even when an OBJECT's display name looks
        // like a date. Explicit temporal types remain values; their keys cannot override a date.
        var literal = IsCalendarLiteral(mention, context, policy, out var calendar);
        var mentionKind = MentionKind(mention, context, policy);
        if (literal && calendar?.IsComplete != true)
            return new(IdentityDecisionKind.New, null, [], [], false, reasons);

        foreach (var candidate in candidates)
        {
            var entity = candidate.Entity;
            var id = entity.EntityId;
            // A backend returning an out-of-scope row must not expose even its ID in a decision.
            if (!Visible(entity, scope)) continue;
            if (rejected.Contains(id)) continue;
            if (!candidate.EvidenceComplete) incomplete.Add(id);
            string? veto = !literal && !CompatibleType(mention.Type, entity.Type, policy) ? "different_type" :
                !ValidSignals(candidate.Signals) ? "invalid_signal" : null;
            if (veto is not null)
            {
                rejected.Add(id);
                reasons[id] = veto;
                continue;
            }
            if (literal)
            {
                var kind = CandidateKind(candidate);
                if (kind == IdentitySubjectKind.Reference ||
                    mentionKind != IdentitySubjectKind.Unknown && kind != IdentitySubjectKind.Unknown && mentionKind != kind)
                {
                    rejected.Add(id);
                    reasons[id] = "different_subject_kind";
                }
                else if (CalendarMatches(candidate, kind, calendar!))
                {
                    if (mentionKind == IdentitySubjectKind.Unknown || kind == IdentitySubjectKind.Unknown)
                    {
                        review.Add(id);
                        reasons[id] = "calendar_kind_unverified";
                    }
                    else
                    {
                        confirmed.Add(id);
                        reasons[id] = "calendar_value_equal";
                    }
                }
                else
                {
                    rejected.Add(id);
                    reasons[id] = "calendar_value_different_or_unknown";
                }
                continue;
            }
            var candidateKind = CandidateKind(candidate);
            if (candidateKind is IdentitySubjectKind.CalendarDate or IdentitySubjectKind.CalendarInterval)
            {
                rejected.Add(id);
                reasons[id] = "entity_is_calendar_value";
                continue;
            }

            var pairs = KeyPairs(context.VerifiedKeys, candidate.VerifiedKeys, policy);
            // A conflicting active key is a veto even when another key/name/score appears to agree.
            if (pairs.Any(pair => !EqualKey(pair, policy)))
            {
                rejected.Add(id);
                reasons[id] = "verified_key_conflict";
                continue;
            }
            var exactName = SameName(mention.Name, entity.Name);
            var uniqueName = !string.IsNullOrWhiteSpace(policy.UniqueNameNamespace) && ProofName(mention.Name, entity.Name, policy) &&
                string.Equals(context.NameNamespace, policy.UniqueNameNamespace, StringComparison.Ordinal) &&
                string.Equals(candidate.NameNamespace, policy.UniqueNameNamespace, StringComparison.Ordinal);
            var backedAlias = !string.IsNullOrWhiteSpace(context.NameNamespace) && candidate.VerifiedAliases.Any(alias =>
                !string.IsNullOrWhiteSpace(alias.SourceId) &&
                string.Equals(alias.Namespace, context.NameNamespace, StringComparison.Ordinal) && ProofName(alias.Surface, mention.Name, policy));
            if (candidateKind != IdentitySubjectKind.Unknown && (pairs.Count > 0 || uniqueName || backedAlias))
            {
                confirmed.Add(id);
                reasons[id] = pairs.Count > 0 ? "verified_key_equal" : uniqueName ? "unique_name_in_namespace" : "verified_alias";
            }
            else if (!entity.Aliases.Any(alias => SameName(alias, mention.Name)) && CannotLink(mention.Name, entity.Name) is { } cannot)
            {
                // ER-CANNOT-LINK: the names say they are different things, so nothing later may confirm them.
                rejected.Add(id);
                reasons[id] = cannot;
            }
            else if (exactName || entity.Aliases.Any(alias => SameName(alias, mention.Name)) ||
                candidate.VerifiedAliases.Any(alias => SameName(alias.Surface, mention.Name)) ||
                candidate.Signals.FuzzySimilarity >= policy.FuzzyReviewThreshold ||
                candidate.Signals.SemanticSimilarity >= policy.SemanticReviewThreshold ||
                candidate.Signals.ContextSimilarity >= policy.ContextReviewThreshold)
            {
                review.Add(id);
                reasons[id] = "candidate_for_review";
            }
            else if (policy.ReviewNameWordContainment && NameWordsContained(mention.Name, entity.Name))
            {
                // NAME-WORD-REVIEW: "Ana" and "Ana Lopez" reach the adjudicator although their spelling score is low.
                review.Add(id);
                reasons[id] = NameWordReview;
            }
            else if (candidate.Signals.ContextRooted && policy.ReviewContextRootedCandidates)
            {
                // Nominated only by turn proximity: a quoted "different" verdict may withdraw it (no name to review).
                review.Add(id);
                reasons[id] = ContextRootedReview;
            }
            else if (candidate.Signals.WriterOffered)
            {
                // ER-REFUSE-TO-ASK: nominated only by a writer's reference its contract turned away for the name. Held for
                // review so the adjudicator is asked; its quoted "different" withdraws it, and cannot-link above still refuses.
                review.Add(id);
                reasons[id] = WriterOfferedReview;
            }
        }

        // IDENTITY-HARD-CASES D, the second paid check of 24 Nov (ihc2-v2-glm-1, statement 113): a bare name one candidate has
        // exactly and others hold as whole words ("Kiran" beside "Kiran from the IV room" and "grown-up Kiran") says nothing
        // of which one is meant. The longer names score low against it, so only the exact one was reviewed, and the
        // adjudicator, offered no other, confirmed it. Every candidate of such a set is reviewed together.
        if (!literal && candidates.Any(candidate => review.Contains(candidate.Entity.EntityId) && SameName(mention.Name, candidate.Entity.Name)))
            foreach (var candidate in candidates)
            {
                var id = candidate.Entity.EntityId;
                if (!Visible(candidate.Entity, scope) || rejected.Contains(id) || review.Contains(id) || confirmed.Contains(id) ||
                    !HoldsName(candidate.Entity.Name, mention.Name)) continue;
                review.Add(id);
                reasons[id] = NamesakeReview;
            }

        // Repeated IDs with inconsistent records cannot smuggle a confirmation past a veto.
        confirmed.ExceptWith(rejected);
        review.ExceptWith(rejected);
        incomplete.ExceptWith(rejected);
        var rejectedIds = rejected.Order(StringComparer.Ordinal).ToArray();
        if (incomplete.Count > 0)
        {
            incomplete.UnionWith(confirmed);
            incomplete.UnionWith(review);
            foreach (var id in incomplete) reasons[id] = "candidate_evidence_incomplete";
            return new(IdentityDecisionKind.Pending, null, incomplete.Order(StringComparer.Ordinal).ToArray(), rejectedIds, false, reasons);
        }
        if (confirmed.Count == 1)
            return new(IdentityDecisionKind.Confirmed, confirmed.Single(), [], rejectedIds, false, reasons);
        if (confirmed.Count > 1)
            return new(IdentityDecisionKind.Pending, null, confirmed.Order(StringComparer.Ordinal).ToArray(), rejectedIds, false, reasons);
        // ER-JOIN-EXACT (replayed on every stored run of four conversations before code: things 140 right joins, 0 wrong; events
        // 16 and 0; places 126 and 2. The option sets it for things only: places failed the replay, events made a wrong join on
        // the paid v6 pair): the only candidate left for review has the mention's own type and exact name, a proper name. Every
        // record of that id must agree.
        var rivals = review.ToList();
        if (candidatesFinal && !literal && policy.JoinSoleExactNameCandidate && rivals.Count == 1)
        {
            var id = rivals.Single();
            var records = candidates.Where(candidate => candidate.Entity.EntityId == id).ToList();
            if (records.Count > 0 && records.All(candidate =>
                    string.Equals(candidate.Entity.Type, mention.Type, StringComparison.OrdinalIgnoreCase) &&
                    SameName(mention.Name, candidate.Entity.Name) && CandidateKind(candidate) == IdentitySubjectKind.Reference) &&
                HasProperNameWord(mention.Name))
            {
                if (IntroducesNamesake(mention, context))
                    return new(IdentityDecisionKind.Pending, null, [id], rejectedIds, false, reasons);
                reasons[id] = ExactNameSoleCandidate;
                return new(IdentityDecisionKind.Confirmed, id, [], rejectedIds, false, reasons);
            }
        }
        return review.Count > 0
            ? new(IdentityDecisionKind.Pending, null, review.Order(StringComparer.Ordinal).ToArray(), rejectedIds, !literal, reasons)
            : new(IdentityDecisionKind.New, null, [], rejectedIds, false, reasons);
    }

    // Both the sole-name policy and later writer decisions need the same
    // current-source check. Earlier context cannot veto a new assertion.
    internal static bool IntroducesNamesake(ExtractedEntity mention, EntityIdentityResolutionContext context) =>
        string.Equals(mention.Type, "PERSON", StringComparison.OrdinalIgnoreCase) &&
        context.Sources.Any(s => context.SourceMessageIds.Contains(s.SourceId, StringComparer.Ordinal) &&
            PersonMentions.IntroducesNamesake(s.Text, mention.Name));

    private static bool Complete(VerifiedIdentityKey key, EntityIdentityPolicy policy) =>
        policy.IdentityProperties.Count > 0 && !string.IsNullOrWhiteSpace(key.Namespace) &&
        !string.IsNullOrWhiteSpace(key.Authority) && !string.IsNullOrWhiteSpace(key.SourceId) &&
        policy.IdentityProperties.All(property => key.Values.Any(pair =>
            string.Equals(pair.Key, property, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(pair.Value)));

    private static string Component(VerifiedIdentityKey key, string property) => key.Values.First(pair =>
        string.Equals(pair.Key, property, StringComparison.Ordinal)).Value;

    internal static IReadOnlyList<VerifiedIdentityKey> CompleteKeys(
        IReadOnlyList<VerifiedIdentityKey> keys, EntityIdentityPolicy policy) => keys.Where(key => Complete(key, policy)).ToArray();

    // The complete keys of both sides that share a namespace: the pairs a verified identity is judged on.
    private static List<(VerifiedIdentityKey Left, VerifiedIdentityKey Right)> KeyPairs(IReadOnlyList<VerifiedIdentityKey> left,
        IReadOnlyList<VerifiedIdentityKey> right, EntityIdentityPolicy policy)
    {
        var rightKeys = right.Where(key => Complete(key, policy)).ToList();
        return left.Where(key => Complete(key, policy)).SelectMany(l => rightKeys
            .Where(r => string.Equals(l.Namespace, r.Namespace, StringComparison.Ordinal))
            .Select(r => (Left: l, Right: r))).ToList();
    }

    private static bool EqualKey((VerifiedIdentityKey Left, VerifiedIdentityKey Right) pair, EntityIdentityPolicy policy) =>
        policy.IdentityProperties.All(property =>
            string.Equals(Component(pair.Left, property), Component(pair.Right, property), StringComparison.Ordinal));

    /// <summary>
    /// KEYED-CLOSE: true when two sets of host-verified keys prove different identities by the rule a join is vetoed on: a
    /// complete key of each side in one namespace, with an identity property that differs. Keys in other namespaces, or
    /// incomplete ones, prove nothing either way.
    /// </summary>
    internal static bool KeysConflict(IReadOnlyList<VerifiedIdentityKey> left, IReadOnlyList<VerifiedIdentityKey> right,
        EntityIdentityPolicy policy) => KeyPairs(left, right, policy).Any(pair => !EqualKey(pair, policy));

    internal static bool IsCalendarLiteral(ExtractedEntity mention, EntityIdentityResolutionContext context,
        EntityIdentityPolicy policy, out CalendarValues.CalendarValue? calendar)
    {
        calendar = null;
        var kind = MentionKind(mention, context, policy);
        if (kind == IdentitySubjectKind.Reference) return false;
        var type = kind == IdentitySubjectKind.CalendarDate ? "DATE" : kind == IdentitySubjectKind.CalendarInterval ? "DATE_RANGE" : mention.Type;
        var literal = CalendarValues.TryRead(mention.Name, type, out calendar);
        if (calendar is not null && (kind == IdentitySubjectKind.CalendarDate && calendar.End is not null ||
            kind == IdentitySubjectKind.CalendarInterval && calendar.End is null)) calendar = null;
        return literal;
    }

    private static bool BackedKind(VerifiedIdentityKind? kind) => kind is not null &&
        kind.Kind is IdentitySubjectKind.Reference or IdentitySubjectKind.CalendarDate or IdentitySubjectKind.CalendarInterval &&
        !string.IsNullOrWhiteSpace(kind.Authority) && !string.IsNullOrWhiteSpace(kind.SourceId);

    private static IdentitySubjectKind DeclaredKind(string? type) =>
        string.Equals(type, "DATE_RANGE", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "CALENDAR_INTERVAL", StringComparison.OrdinalIgnoreCase)
            ? IdentitySubjectKind.CalendarInterval : CalendarValues.IsExplicitTemporalType(type) ? IdentitySubjectKind.CalendarDate : IdentitySubjectKind.Unknown;

    private static IdentitySubjectKind MentionKind(ExtractedEntity mention, EntityIdentityResolutionContext context, EntityIdentityPolicy policy)
    {
        if (BackedKind(context.VerifiedKind)) return context.VerifiedKind!.Kind;
        var declared = DeclaredKind(mention.Type);
        if (declared != IdentitySubjectKind.Unknown) return declared;
        if (context.VerifiedKeys.Any(key => Complete(key, policy))) return IdentitySubjectKind.Reference;
        return CalendarValues.TryRead(mention.Name, mention.Type, out _) ? IdentitySubjectKind.Unknown : IdentitySubjectKind.Reference;
    }

    private static IdentitySubjectKind CandidateKind(IdentityCandidate candidate)
    {
        if (BackedKind(candidate.VerifiedKind)) return candidate.VerifiedKind!.Kind;
        var declared = DeclaredKind(candidate.Entity.Type);
        if (declared != IdentitySubjectKind.Unknown) return declared;
        if (candidate.VerifiedKeys.Any(key => !string.IsNullOrWhiteSpace(key.Namespace) &&
            !string.IsNullOrWhiteSpace(key.Authority) && !string.IsNullOrWhiteSpace(key.SourceId) && key.Values.Count > 0)) return IdentitySubjectKind.Reference;
        return CalendarValues.TryRead(candidate.Entity.Name, candidate.Entity.Type, out _) ? IdentitySubjectKind.Unknown : IdentitySubjectKind.Reference;
    }

    private static bool CalendarMatches(IdentityCandidate candidate, IdentitySubjectKind kind, CalendarValues.CalendarValue calendar)
    {
        var type = kind == IdentitySubjectKind.CalendarDate ? "DATE" : kind == IdentitySubjectKind.CalendarInterval ? "DATE_RANGE" : candidate.Entity.Type;
        if (!CalendarValues.TryRead(candidate.Entity.Name, type, out var value) || value is null ||
            kind == IdentitySubjectKind.CalendarDate && value.End is not null ||
            kind == IdentitySubjectKind.CalendarInterval && value.End is null) return false;
        return CalendarValues.HasValue(candidate.Entity with { Type = type }, calendar);
    }

    private static bool CompatibleType(string mention, string candidate, EntityIdentityPolicy policy) =>
        string.Equals(mention, candidate, StringComparison.OrdinalIgnoreCase) ||
        policy.CompatibleTypes.Any(type => string.Equals(type, candidate, StringComparison.OrdinalIgnoreCase));

    private static bool ProofName(string left, string right, EntityIdentityPolicy policy) =>
        string.Equals(left, right, policy.IdentityNameComparison);

    private static bool ValidSignals(IdentityCandidateSignals signals) =>
        InRange(signals.FuzzySimilarity, 0, 1) && InRange(signals.SemanticSimilarity, -1, 1) && InRange(signals.ContextSimilarity, 0, 1);

    private static bool InRange(double? value, double min, double max) =>
        !value.HasValue || double.IsFinite(value.Value) && value >= min && value <= max;

    private static readonly HashSet<string> Months = new(StringComparer.Ordinal)
    {
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
        "jan", "feb", "apr", "jun", "jul", "aug", "sept", "oct", "nov", "dec",
    };

    private static readonly HashSet<string> RomanNumerals = new(StringComparer.Ordinal)
    { "ii", "iii", "iv", "vi", "vii", "viii", "ix", "xi", "xii", "xiii", "xiv", "xv", "xvi" };

    private static readonly HashSet<string> Negations = new(StringComparer.Ordinal) { "non", "not", "no", "anti", "ex", "former" };

    /// <summary>
    /// ER-CANNOT-LINK (the entity study's R14): the reason two names are different things whatever a similarity score says,
    /// or null. Each rule fires only when both names say it: both carry numbers (digits, or roman II to XVI) and neither's
    /// are among the other's ("invoice batch 6" and "invoice batch 1"; "Q3 report" and "Q3 2026 report" pass); both name a
    /// month and none in common; the words differ only by a negation ("non-smoking room"); or one is two letters or fewer,
    /// not the same letters and not a whole word of the other ("Al" and "Ali"; "UK" and "U.K.", "Jo" and "Jo Smith" pass). A prefix is not a reason: "Priya" is often
    /// "Priya Nair".
    /// </summary>
    internal static string? CannotLink(string mention, string stored)
    {
        if (SameName(mention, stored)) return null;
        static List<string> Words(string name) =>
            [.. System.Text.RegularExpressions.Regex.Matches(name.ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(match => match.Value)];
        static List<string> Numbers(List<string> words) =>
            [.. words.SelectMany(word => System.Text.RegularExpressions.Regex.Matches(word, @"\d+").Select(match => match.Value.TrimStart('0').PadLeft(1, '0')))
                .Concat(words.Where(RomanNumerals.Contains)).Order(StringComparer.Ordinal)];
        static bool Within(List<string> part, List<string> whole)
        {
            var left = whole.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            foreach (var x in part)
            {
                if (!left.TryGetValue(x, out var n) || n == 0) return false;
                left[x] = n - 1;
            }
            return true;
        }
        var a = Words(mention);
        var b = Words(stored);
        var (na, nb) = (Numbers(a), Numbers(b));
        if (na.Count > 0 && nb.Count > 0 && !Within(na, nb) && !Within(nb, na)) return "cannot_link_numbers";
        var (ma, mb) = (a.Where(Months.Contains).ToHashSet(), b.Where(Months.Contains).ToHashSet());
        if (ma.Count > 0 && mb.Count > 0 && !ma.Overlaps(mb)) return "cannot_link_dates";
        var differ = a.Except(b).Concat(b.Except(a)).ToList();
        if (differ.Count > 0 && differ.All(Negations.Contains)) return "cannot_link_negation";
        var (la, lb) = (string.Concat(a.Where(w => w.All(char.IsLetter))), string.Concat(b.Where(w => w.All(char.IsLetter))));
        if (Math.Min(la.Length, lb.Length) is > 0 and <= 2 && la != lb && !HoldsName(stored, mention) && !HoldsName(mention, stored))
            return "cannot_link_very_short_name";
        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex ProperWord = new(@"(?<![\p{L}\p{M}])\p{Lu}[\p{L}\p{M}]*",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, IdentityPatterns.Timeout);
    private static readonly HashSet<string> SmallNameWords = new(["the", "a", "an", "of", "and"], StringComparer.Ordinal);

    /// <summary>
    /// ER-JOIN-EXACT: whether the name has a capitalised word that is not "The", "A", "An", "Of" or "And" (the proper-word
    /// test of the store-aware writer's fact ends, without its trims).
    /// </summary>
    internal static bool HasProperNameWord(string name) =>
        ProperWord.Matches(name).Any(match => !SmallNameWords.Contains(match.Value.ToLowerInvariant()));

    /// <summary>The review reason of <see cref="EntityIdentityPolicy.ReviewNameWordContainment"/>.</summary>
    internal const string NameWordReview = "name_word_review";

    /// <summary>
    /// NAME-WORD-REVIEW: whether one name's words (letters and digits, case aside) are all among the other's, the names are
    /// not the same, and the shorter holds a word of three letters or more ("Ana" in "Ana Lopez"; not "Al" in "Al Green",
    /// not "Ana" in "Anabel Cruz").
    /// </summary>
    internal static bool NameWordsContained(string mention, string stored)
    {
        if (SameName(mention, stored)) return false;
        static List<string> Words(string name) =>
            [.. NameWord.Matches(name.ToLowerInvariant()).Select(match => match.Value)];
        var (a, b) = (Words(mention), Words(stored));
        if (a.Count == 0 || b.Count == 0 || a.Count == b.Count) return false;
        var (part, whole) = a.Count < b.Count ? (a, b) : (b, a);
        if (!part.Any(word => word.Count(char.IsLetter) >= 3)) return false;
        var left = whole.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        foreach (var word in part)
        {
            if (!left.TryGetValue(word, out var n) || n == 0) return false;
            left[word] = n - 1;
        }
        return true;
    }

    private static readonly System.Text.RegularExpressions.Regex NameWord = new(@"[\p{L}\p{N}]+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, IdentityPatterns.Timeout);

    private static bool SameName(string left, string right) =>
        string.Equals(string.Join(" ", left.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)),
            string.Join(" ", right.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase);

    private static bool Visible(Entity entity, MemoryScope? scope)
    {
        if (scope is null || !scope.HasOwnerFilter || SharedScopes.IsSharedOnly(scope)) return entity.OwnerId is null;
        return string.Equals(entity.OwnerId, scope.OwnerId, StringComparison.Ordinal) || scope.IncludeShared && entity.OwnerId is null;
    }
}

internal sealed record IdentityPolicyResult(IdentityDecisionKind Decision, string? ConfirmedEntityId,
    IReadOnlyList<string> PendingEntityIds, IReadOnlyList<string> RejectedEntityIds, bool CanAdjudicate,
    IReadOnlyDictionary<string, string> Reasons);
