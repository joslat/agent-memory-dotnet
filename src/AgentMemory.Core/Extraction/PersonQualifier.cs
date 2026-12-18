using System.Text;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Security;

namespace AgentMemory.Core.Extraction;

internal interface IQualifiedPersonStore
{
    Task<IdentityDecision> SaveQualifiedPersonAsync(IdentityDecisionWrite request, PersonQualifier cue, string ownerId,
        CancellationToken cancellationToken = default);
}

/// <summary>A proposed earlier fact. Only the store can establish that it belongs to the candidate.</summary>
internal sealed record PersonQualifier(string Predicate, string Value, int RemainingBytes)
{
    internal sealed record RoleReference(string Source, string Role, string Predicate, string Value, int SubjectEnd)
    {
        // Keep the relationship as spoken. The actual directed predicate
        // and both endpoints come only from the independently filed fact.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? CounterpartDecisionId { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? PreviousContext { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Resumed { get; init; }
        // An embedded action ends before the main relationship assertion.
        // Both offsets are in the original text. Neither licenses an excerpt.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int ClauseEnd { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public PreviousPersonRole.Withdrawal? Prior { get; init; }
        internal bool Previous => PreviousContext is not null;
        internal bool Reciprocal => CounterpartDecisionId is not null;

        internal bool Supports(string prior) => Reciprocal
            ? ReciprocalPersonRole.Compatible(Role, prior) : Role == prior;

        internal string[] PriorSpellings() => Reciprocal
            ? ReciprocalPersonRole.PriorSpellings(Role) : IdentityRelationCue.RoleSpellings(Role);

        internal bool Matches(string text, string name, string predicate, string value, WriterRevision? revision = null) =>
            ClauseEnd != 0 ? revision is null && this == RelativeClause(text, name, predicate, value) :
            PreviousContext is { } context ? context.Length == 64 && context.All(Uri.IsHexDigit) &&
                !Reciprocal && FullName(Source) && (revision switch
                {
                    null => PreviousPersonRole.Read(text, name, predicate, value, allowResumption: Resumed),
                    { Correction: true, Activity: null } => PreviousPersonRole.ReadCorrection(
                        text, name, predicate, value, revision.PriorId, allowContrast: Prior?.UsesEarlierRole == true),
                    _ => null
                })?.From(Source, context, Role) == this :
            this == (revision is not null ? revision.Read(text, name, predicate, value, CounterpartDecisionId) :
                CounterpartDecisionId is { } id ? ReciprocalPersonRole.Read(text, name, predicate, value, id) :
                NamedRole(text, name, predicate, value));
    }
    internal RoleReference? ByRole { get; init; }
    internal PreviousPersonRole? Previous { get; init; }
    internal string? AgreementTarget { get; init; }
    // A writer can already have selected the actor from a name citation.
    // This ID only vetoes a different result from the independent role check.
    internal string? CitedActorId { get; init; }
    internal string? RequiredSourceId { get; init; }
    internal bool AllowFamilyDeclaration { get; init; }
    internal bool SkipActivityWrite { get; init; }
    internal RoleAssertion? Reassertion { get; init; }
    internal WriterRevision? Revision { get; init; }

    // An extraction window has targets and read-only history. Require one
    // unambiguous original statement. No other fragment can supply its text
    // or claim the same root. Earlier evidence is read again from the store.
    internal static IdentitySourceFragment? CurrentStatement(EntityIdentityResolutionContext context)
    {
        if (context.SourceMessageIds is not [var root] || string.IsNullOrWhiteSpace(root) ||
            context.Sources.Count is 0 or > 32) return null;
        IdentitySourceFragment? current = null;
        foreach (var fragment in context.Sources)
        {
            if (fragment.OriginIds is not [var origin] || origin != fragment.SourceId) return null;
            if (fragment.SourceId != root) continue;
            if (current is not null) return null;
            current = fragment;
        }
        return current;
    }

    // The full-name scan may append the named source to the actor that the
    // writer proposed. Require a separate, accepted reference for that source.
    // The store still has to revalidate it and prove both original bindings.
    internal static (IdentityDecisionWrite Source, IdentityDecisionWrite Actor, PersonQualifier Cue)?
        WithImpliedSource(ExtractionStageResult extraction, string ownerId, int maxBytes, RoleAssertion? assertion = null,
            bool allowRevision = false, bool allowAgreement = false, bool allowReciprocal = false,
            bool allowResumption = false, bool allowAddition = false, bool allowRelativeClause = false,
            bool allowCitedActor = false)
    {
        bool repeated = assertion is not null;
        if (extraction is not { IdentityPlans: [var actor, var source],
                RawEntities: [var person,
                    { Type: "PERSON", Attributes.Count: 0, Aliases.Count: 0, Reference:
                        { Implied: true, Gated: false, Offered: false, FactEnd: false } reference } other],
                SourceMessageIds: [var root] } || source.IncludeShared ||
            source.Decision is not { Status: IdentityDecisionKind.Confirmed, ConfirmedEntityId: { } id,
                PendingEntityIds.Count: 0, Observation.Type: "PERSON" } confirmed ||
            CurrentStatement(confirmed.Context) is not { } current || current.SourceId != root ||
            confirmed.Observation.SourceMessageIds is not [var message] || message != root || confirmed.Observation.OwnerId != ownerId ||
            confirmed.Observation.Name != other.Name || reference.Quote != other.Name || reference.EntityId != id ||
            !confirmed.Diagnostics.Contains("writer_reference_confirmed") ||
            reference.FullName == repeated ||
            !confirmed.Diagnostics.Contains(repeated ? "writer_reference_implied" : "writer_reference_full_name") ||
            !source.ExpectedCandidates.Any(c => c.Entity.EntityId == id && c.Entity.OwnerId == ownerId &&
                c.Entity.Type == "PERSON" && c.Entity.Name == other.Name && c.EvidenceComplete) ||
            actor.Decision.ObservationKey == confirmed.ObservationKey ||
            CurrentStatement(actor.Decision.Context) is not { } subject || subject.Text != current.Text) return null;
        var check = actor;
        string? cited = null;
        if (person.Reference is { } pointer)
        {
            if (!allowCitedActor || repeated || actor.IncludeShared || confirmed is not { Version: 1, LatestReview: null } ||
                pointer is not { Implied: false, Offered: false, Gated: false, FullName: false, FactEnd: false } ||
                pointer.Quote != person.Name || pointer.EntityId == id || actor.Decision.Observation.OwnerId != ownerId ||
                extraction.SourceText != subject.Text) return null;
            var mention = person with { Reference = null };
            var pending = IdentityPolicy.Evaluate(mention, actor.ExpectedCandidates, actor.Decision.Context,
                actor.Decision.Policy, MemoryScope.For(ownerId, false));
            if (ForRoleCheck(actor.Decision, pending, pointer.EntityId) is not { } decision ||
                !actor.ExpectedCandidates.Any(c => c.Entity.EntityId == pointer.EntityId && c.Entity.Name == person.Name))
                return null;
            check = actor with { Decision = decision };
            person = mention;
            cited = pointer.EntityId;
        }
        var onlyActor = extraction with { RawEntities = [person], IdentityPlans = [check] };
        if (FindCore(onlyActor, check, ownerId, maxBytes, assertion?.ActionQuoteStart ?? 0,
            allowRevision && !repeated, allowAgreement && !repeated,
            allowReciprocal && !repeated ? confirmed.DecisionId : null, allowPrevious: allowResumption,
            allowDeclaration: allowResumption, allowNamedCorrection: allowResumption && allowRevision,
            allowAddition: allowAddition && !repeated,
            allowRelativeClause: allowRelativeClause && !repeated && confirmed is { Version: 1, LatestReview: null }) is not { } cue ||
            (cue.ByRole?.Source ?? cue.Previous?.RepeatedSource) != other.Name ||
            cue.RequiredSourceId is { } required && required != id) return null;
        if (cited is not null && (cue.ByRole is not { Previous: false, Reciprocal: false, ClauseEnd: 0 } ||
            cue.Revision is { Correction: false } or { IdentityOnlyAddition: true } ||
            !IdentityRelationCue.IsFamilyRole(cue.ByRole.Role))) return null;
        return (source, actor, cue with { RequiredSourceId = id, CitedActorId = cited });
    }

    // Re-evaluate without the writer's choice at planning and at commit.
    // The caller retains the original decision if independent proof fails.
    internal static IdentityDecision? ForRoleCheck(IdentityDecision original, IdentityPolicyResult result, string cited)
    {
        if (result is not { Decision: IdentityDecisionKind.Pending, CanAdjudicate: true, PendingEntityIds.Count: 1 or 2 } ||
            !result.PendingEntityIds.Contains(cited, StringComparer.Ordinal) ||
            original is not { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
                Observation.Type: "PERSON", PendingEntityIds.Count: 0,
                ContextualEvidence: { Verdict: IdentityAdjudicationVerdict.Same, Citations: [var quote] } evidence } ||
            original.ConfirmedEntityId != cited || evidence.CandidateId != cited ||
            !original.Diagnostics.Contains("writer_reference_confirmed") ||
            original.Diagnostics.Any(s => s is not ("writer_reference_confirmed" or "embedding_unavailable")) ||
            CurrentStatement(original.Context) is not { } current || quote.SourceId != current.SourceId ||
            quote.Quote != original.Observation.Name || !current.Text.Contains(quote.Quote, StringComparison.Ordinal))
            return null;
        return original with
        {
            Status = IdentityDecisionKind.Pending, PendingEntityIds = result.PendingEntityIds,
            ConfirmedEntityId = null, ContextualEvidence = null,
            Diagnostics = [.. original.Diagnostics.Where(s => s != "writer_reference_confirmed")]
        };
    }


    // The writer can absorb a sentence opener or a capitalized negation
    // into a proposed name. Matching that same proposal in the graph cannot
    // turn the surrounding sentence into an assertion.
    internal static bool FullName(string name) => name.Split(' ') is { Length: >= 2 and <= 4 } words &&
        words.All(w => w.Length >= 2 && char.IsUpper(w[0]) && w.All(char.IsLetter) &&
            w.ToLowerInvariant() is not ("no" or "not" or "never" or "neither" or "nor" or "if" or "unless" or
                "could" or "would" or "might" or "should" or "suppose" or "assuming" or "imagine" or "pretend" or
                "say" or "maybe" or "perhaps" or "consider" or "apparently" or "allegedly" or "reportedly" or
                "possibly" or "hypothetically" or "when" or "another"));

    // A literal substring can be quoted, disclaimed or hypothetical.
    // Account for the entire message. The store separately proves any
    // introduction against the two people bound in this exact observation.
    internal static bool Supports(string text, string name, string predicate, string value) =>
        TryPriorAssertion(text, name, predicate, value, out _);

    // Review reasons have precedence. A suggestion nominated by history
    // can still hold the short name in full. Compare whole folded words,
    // so sharing only a family name is not a veto.
    private static bool OverlappingNames(string left, string right) =>
        PersonMentions.Key(left) is { } a && PersonMentions.Key(right) is { } b &&
        ((" " + a + " ").Contains(" " + b + " ", StringComparison.Ordinal) ||
         (" " + b + " ").Contains(" " + a + " ", StringComparison.Ordinal));

    internal static bool TryPriorAssertion(string text, string name, string predicate, string value,
        out (string Source, string Role)? introduction)
    {
        introduction = null;
        if (text.Length is 0 or > 2048 || !FullName(name) || InstructionLikeContentDetector.IsMatch(text)) return false;
        var assertion = $"{name} {predicate} {value}";
        var body = text.EndsWith('.') ? text[..^1] : text;
        if (body == assertion) return true;
        int split = body.IndexOf('.');
        if (split < 0)
        {
            introduction = SharedActor(body, name, predicate, value);
            return introduction is not null;
        }
        if (split <= 0 || split + 1 >= body.Length || !char.IsWhiteSpace(body[split + 1]) ||
            body.IndexOf('.', split + 1) >= 0) return false;
        var first = body[..split];
        var second = body[(split + 1)..].TrimStart();
        var other = first == assertion ? second : second == assertion ? first : null;
        if (other is null) return false;
        var prefix = $"{name} is ";
        var suffix = $" is {name}";
        bool inverse = other.StartsWith(prefix, StringComparison.Ordinal);
        var relation = inverse ? other[prefix.Length..] :
            other.EndsWith(suffix, StringComparison.Ordinal) ? other[..^suffix.Length] : null;
        if (relation is null) return false;

        string source, role;
        if (relation.Replace('’', '\'').Split("'s ", StringSplitOptions.None) is [var owner, var possessive])
            (source, role) = (owner, possessive);
        else if (relation.StartsWith(inverse ? "the " : "The ", StringComparison.Ordinal) &&
                 relation[4..].Split(" of ", StringSplitOptions.None) is [var label, var person])
            (source, role) = (person, label);
        else return false;
        if (!FullName(source) || OverlappingNames(source, name) || IdentityRelationCue.Relation(role) is null)
            return false;
        introduction = (source, role);
        return true;
    }

    // A standalone declaration names both endpoints of one directed family
    // relationship. Neither the extracted triple nor an action can supply
    // missing words or reverse its direction.
    internal static bool DeclaresFamily(string text, string source, string role, string holder)
    {
        if (text.Length is 0 or > 2048 || !FullName(source) || !FullName(holder) ||
            OverlappingNames(source, holder) || !IdentityRelationCue.IsFamilyRole(role) || !role.All(char.IsLower) ||
            InstructionLikeContentDetector.IsMatch(text) || QuotedRoleHolder.InstitutionName(source) ||
            QuotedRoleHolder.InstitutionName(holder) || Hedge(source) || Hedge(holder)) return false;
        var body = text.Replace('’', '\'');
        // An indefinite introduction still names both people. Only the
        // store can rule out other holders when someone refers back.
        var article = role[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an" : "a";
        return body == $"{holder} is {source}'s {role}." || body == $"{source}'s {role} is {holder}." ||
            body == $"{holder} is the {role} of {source}." || body == $"The {role} of {source} is {holder}." ||
            body == $"{holder} is {article} {role} of {source}." ||
            body == $"{source} has {article} {role} named {holder}.";

        static bool Hedge(string name) => name.Split(' ')[0].ToLowerInvariant() is
            "probably" or "presumably" or "supposedly" or "potentially" or "unlikely" or "likely" or
            "surely" or "arguably" or "seemingly" or "rumor" or "assuming" or "supposing";
    }

    // Both the earlier introduction and the return must explicitly describe
    // the same directed role. This extra reading is unavailable to a bare
    // name, an activity-only qualifier or a transcript excerpt.
    internal static (string Source, string Role)? DescribedIntroduction(string text, string name,
        string predicate, string value)
    {
        if (ReadNamedRole(text, name, predicate, value, allowDescription: true, introduction: true) is not { } role ||
            text[role.SubjectEnd..] != $" {predicate} {value}." || OverlappingNames(role.Source, name) ||
            text.IndexOf(name, StringComparison.Ordinal) != text.LastIndexOf(name, StringComparison.OrdinalIgnoreCase) ||
            text.IndexOf(role.Source, StringComparison.Ordinal) != text.LastIndexOf(role.Source, StringComparison.OrdinalIgnoreCase))
            return null;
        return (role.Source, role.Role);
    }

    // Both facts share a single mention. Use the same actor grammar as
    // capture, then require the actual relationship and both live bindings.
    private static (string Source, string Role)? SharedActor(string body, string name, string predicate, string value)
    {
        var action = $" {predicate} {value}";
        if (!Action(predicate, value) || !body.EndsWith(action, StringComparison.Ordinal)) return null;
        var phrase = body[..^action.Length].Replace('’', '\'');
        int index = phrase.IndexOf(name, StringComparison.Ordinal);
        if (index < 0 || index != phrase.LastIndexOf(name, StringComparison.OrdinalIgnoreCase)) return null;

        // These tokens only nominate the other endpoint and the role.
        // NamesActor must account for the complete original phrase, including
        // punctuation, direction and the antecedent of a relative clause.
        var tokens = phrase.Remove(index, name.Length).Replace("'s ", " ", StringComparison.Ordinal)
            .Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        // In "The sister of A is B, who ..." the article is not part of A.
        if (tokens is ["The", var label, "of", ..] && IdentityRelationCue.IsPersonalRole(label))
            tokens = tokens[1..];
        var source = string.Join(' ', tokens.Where(w => char.IsUpper(w[0])));
        if (!FullName(source) || OverlappingNames(source, name) || name.Contains(source, StringComparison.OrdinalIgnoreCase) ||
            source.Contains(name, StringComparison.OrdinalIgnoreCase) ||
            tokens.Where(w => char.IsLower(w[0]) && IdentityRelationCue.Relation(w) is not null).ToArray()
                is not [var role]) return null;
        return QuotedRoleHolder.NamesActor(phrase, source, role, name) ? (source, role) : null;
    }

    // A contextual decision can cite the introduction first. Keep its exact evidence
    // and require both full, independently sourced statements in either order.
    internal static bool CitesBothStatements(IdentityDecision decision)
    {
        if (decision.Context.Sources is not [var current, var prior] || current.SourceId == prior.SourceId ||
            decision.ContextualEvidence?.Citations is not [var a, var b]) return false;
        if (a.SourceId == prior.SourceId && decision.Diagnostics.Contains("contextual_confirmed")) (a, b) = (b, a);
        return a.SourceId == current.SourceId && a.Quote == current.Text &&
            b.SourceId == prior.SourceId && b.Quote == prior.Text;
    }

    internal static string? AgreedPerson(IdentityDecision d) =>
        d is { Status: IdentityDecisionKind.Confirmed, Version: 1, LatestReview: null,
            ConfirmedEntityId: { } id, PendingEntityIds.Count: 0, Observation.Type: "PERSON",
            ContextualEvidence: { Verdict: IdentityAdjudicationVerdict.Same, CandidateId: { } selected } } &&
        selected == id && d.Diagnostics.Contains("contextual_confirmed") &&
        d.Diagnostics.All(r => r is "embedding_unavailable" or "contextual_confirmed" or "contextual_candidate_sources_hydrated") &&
        CitesBothStatements(d) ? id : null;

    internal static PersonQualifier? Find(ExtractionStageResult extraction, IdentityDecisionWrite request,
        string ownerId, int maxBytes, bool allowRevision = false, bool allowAgreement = false, bool allowPrevious = false,
        bool allowDeclaration = false, bool allowContrast = false) =>
        FindCore(extraction, request, ownerId, maxBytes, 0, allowRevision, allowAgreement, allowPrevious: allowPrevious,
            allowDeclaration: allowDeclaration, allowContrast: allowContrast);

    private static PersonQualifier? FindCore(ExtractionStageResult extraction, IdentityDecisionWrite request,
        string ownerId, int maxBytes, int quoteStart, bool allowRevision, bool allowAgreement, string? counterpart = null,
        bool allowPrevious = false, bool allowDeclaration = false, bool allowNamedCorrection = false,
        bool allowAddition = false, bool allowRelativeClause = false, bool allowContrast = false)
    {
        var d = request.Decision;
        var agreed = allowAgreement ? AgreedPerson(d) : null;
        if (agreed is null && (d is not { Status: IdentityDecisionKind.Pending, ContextualEvidence: null,
                PendingEntityIds.Count: 1 or 2 } || d.Diagnostics.Any(reason => reason != "embedding_unavailable"))) return null;
        if (extraction is not { Path: ExtractionPath.Writer, WrittenByWriter: true, IdentityPlans.Count: 1,
                RawEntities: [{ Type: "PERSON", Reference: null, Aliases.Count: 0, Attributes.Count: 0 } person],
                RawFacts: [var detail], FilteredFacts: [var selected], SourceMessageIds: [var root],
                RawRelationships.Count: 0, RawPreferences.Count: 0, IdentityIncludeSharedSources: false } ||
            detail != selected || detail.Subject != person.Name || detail.Replaces is not null ||
            detail.ReplacesId is not null && (!allowRevision || agreed is not null) ||
            detail.ValidFrom is not null || detail.ValidUntil is not null || detail.OccurredOn is not null ||
            request.IncludeShared || request.ExpectedCandidates.Any(c => !c.EvidenceComplete) ||
            d is not { Policy: { AllowContextualConfirmation: true, JoinSoleExactNameCandidate: false },
                Observation.SourceMessageIds: [var message] } || CurrentStatement(d.Context) is not { } current ||
            d.Observation.Name != person.Name || message != root || current.SourceId != root ||
            IdentityPolicy.IntroducesNamesake(person, d.Context) ||
            detail.SourceQuoteStart != quoteStart || detail.SourceQuoteEnd != current.Text.Length) return null;
        IReadOnlyList<string> targets = agreed is null ? d.PendingEntityIds : [agreed];
        var candidates = request.ExpectedCandidates.Where(c => targets.Contains(c.Entity.EntityId)).ToArray();
        if (candidates.Length != targets.Count ||
            candidates.Any(c => c.Entity.OwnerId != ownerId || c.Entity.Type != "PERSON") ||
            candidates.Where(c => c.Entity.Name == person.Name).ToArray() is not [var exact]) return null;
        var cue = detail.ReplacesId is null ? Parse(current.Text, detail, maxBytes) :
            WriterRevision.Qualify(extraction, detail, current.Text, maxBytes, counterpart, allowPrevious && allowDeclaration,
                allowNamedCorrection, allowAddition, allowContrast);
        if (cue is null && allowRelativeClause && agreed is null && quoteStart == 0 &&
            current.Text == extraction.SourceText && PlainActivity(detail, current.Text) &&
            RelativeClause(current.Text, person.Name, detail.Predicate, detail.Object) is { } clause)
        {
            int remaining = maxBytes - Encoding.UTF8.GetByteCount(current.Text);
            if (remaining <= 0) return null;
            cue = new(clause.Role, clause.Source, remaining) { ByRole = clause };
        }
        if (allowPrevious && cue is null && detail.ReplacesId is null && agreed is null &&
            PreviousPersonRole.Read(current.Text, detail.Subject, detail.Predicate, detail.Object,
                allowResumption: allowDeclaration) is { } previous)
        {
            int remaining = maxBytes - Encoding.UTF8.GetByteCount(current.Text);
            if (remaining <= 0) return null;
            cue = new(detail.Predicate, detail.Object, remaining) { Previous = previous };
        }
        if (counterpart is not null && cue is null && detail.ReplacesId is null &&
            ReciprocalPersonRole.Read(current.Text, detail.Subject, detail.Predicate, detail.Object, counterpart) is { } inverse)
        {
            int remaining = maxBytes - Encoding.UTF8.GetByteCount(current.Text);
            if (remaining <= 0) return null;
            cue = new(inverse.Role, inverse.Source, remaining) { ByRole = inverse };
        }
        if (agreed is not null)
        {
            if (cue is not { ByRole: { } named }) return null;
            // Fact preparation skips equal endpoints and may resolve a named
            // object to its stored spelling. Neither is a literal new action.
            var value = MemoryTripleCanonicalizer.CanonicalValue(detail.Object);
            if (value == MemoryTripleCanonicalizer.CanonicalValue(person.Name) ||
                value == MemoryTripleCanonicalizer.CanonicalValue(named.Source)) return null;
            return cue with { AgreementTarget = agreed };
        }
        if (cue is null || candidates.Length == 1) return cue;

        // A prior introduction can nominate both people for review. The
        // extra candidate must be proved to be the other endpoint of that
        // introduction by the store. A second possible actor still vetoes.
        var other = candidates.Single(c => c != exact);
        if (!other.Signals.ContextRooted || other.Signals.WriterOffered || d.Context.Sources.Count < 2 ||
            OverlappingNames(other.Entity.Name, person.Name) ||
            other.Entity.Aliases.Any(alias => OverlappingNames(alias, person.Name)) ||
            cue.ByRole is { } role && role.Source != other.Entity.Name) return null;
        return cue with { RequiredSourceId = other.Entity.EntityId };
    }

    internal static bool BareAction(string text, string name, ExtractedFact detail)
    {
        if (text.Length is 0 or > 2048 || detail.Subject != name || !FullName(name) ||
            !Action(detail.Predicate, detail.Object)) return false;
        var body = text.Trim();
        if (body.EndsWith('.') || body.EndsWith('!')) body = body[..^1];
        return MemoryTripleCanonicalizer.CanonicalValue(body) ==
            MemoryTripleCanonicalizer.CanonicalValue($"{name} {detail.Predicate} {detail.Object}");
    }

    // A reference can bind every matching subject in this message. Check
    // for a competing actor even when the writer quoted only the action.
    internal static bool ConflictingAction(string text, string name, IReadOnlyList<ExtractedFact> facts)
    {
        if (!FullName(name)) return false;
        var key = MemoryTripleCanonicalizer.CanonicalValue(name);
        foreach (var fact in facts)
        {
            if (MemoryTripleCanonicalizer.CanonicalValue(fact.Subject) != key || !Action(fact.Predicate, fact.Object))
                continue;
            // Do not infer the actor from a paraphrase. Require a whole,
            // unique literal occurrence to locate a proposed action.
            var action = $"{fact.Predicate} {fact.Object}";
            int verbAt = -1;
            for (int i = text.IndexOf(action, StringComparison.Ordinal); i >= 0;
                 i = text.IndexOf(action, i + 1, StringComparison.Ordinal))
            {
                int end = i + action.Length;
                if (i > 0 && Part(text[i - 1]) || end < text.Length && Part(text[end])) continue;
                if (verbAt >= 0) return true;
                verbAt = i;
            }
            if (verbAt < 0) continue;
            if (fact.SourceQuoteStart is not null || fact.SourceQuoteEnd is not null)
            {
                if (fact.SourceQuoteStart is not int from || fact.SourceQuoteEnd is not int to ||
                    from < 0 || from > verbAt || to < verbAt + action.Length || to > text.Length) return true;
            }
            int start = text.AsSpan(0, verbAt).LastIndexOfAny(".!?;") + 1;
            var actor = text.AsSpan(start, verbAt - start).Trim();
            int named = actor.LastIndexOf(name, StringComparison.Ordinal);
            if (named >= 0)
            {
                var after = actor[(named + name.Length)..];
                if (after.StartsWith("'s ", StringComparison.Ordinal) || after.StartsWith("’s ", StringComparison.Ordinal))
                    return true;
            }
            if (actor.EndsWith(" also", StringComparison.Ordinal)) actor = actor[..^5];
            else if (actor.EndsWith(" now", StringComparison.Ordinal)) actor = actor[..^4];
            if (actor.EndsWith(" who", StringComparison.Ordinal)) actor = actor[..^4].TrimEnd(',');
            var subject = actor[(actor.LastIndexOf(' ') + 1)..];
            bool pronoun = subject.Equals("he", StringComparison.OrdinalIgnoreCase) ||
                subject.Equals("she", StringComparison.OrdinalIgnoreCase) ||
                subject.Equals("they", StringComparison.OrdinalIgnoreCase);
            // A second name makes an independent pronoun unsafe. This
            // check never confirms the antecedent of a lone pronoun.
            var search = pronoun ? text.AsSpan() : actor;
            foreach (var run in ActorNames.Pattern.EnumerateMatches(search))
            {
                if (!pronoun && run.Index + run.Length != actor.Length) continue;
                var other = search.Slice(run.Index, run.Length).ToString();
                if (FullName(other) && other != name) return true;
            }
        }
        return false;

        static bool Part(char c) => char.IsLetterOrDigit(c) || c is '-' or '_';
    }

    private static class ActorNames
    {
        internal static readonly Regex Pattern = new(@"\b\p{Lu}\p{L}+(?: \p{Lu}\p{L}+){1,3}\b",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    }

    internal static PersonQualifier? Parse(string text, ExtractedFact detail, int maxBytes)
    {
        if (text.Length is 0 or > 2048) return null;
        var remaining = maxBytes - Encoding.UTF8.GetByteCount(text);
        if (remaining <= 0) return null;
        if (Statement(text, detail.Subject, detail.Predicate, detail.Object) is { } parsed)
            return new(parsed.Verb, parsed.Value, remaining);
        return NamedRole(text, detail.Subject, detail.Predicate, detail.Object) is { } named
            ? new(named.Role, named.Source, remaining) { ByRole = named } : null;
    }

    internal static bool PlainActivity(ExtractedFact detail, string text) =>
        detail is { SourceRole: "user", SourceTurn: null or 1, SourceQuoteStart: 0, ReplacementIsCorrection: false,
            Replaces: null, ReplacesId: null, AlsoReplacesIds.Count: 0, ValidFrom: null, ValidUntil: null, OccurredOn: null } &&
        detail.SourceQuoteEnd == text.Length;

    internal static bool MayHaveRelativeClause(string text) =>
        text.Contains(", who ", StringComparison.Ordinal) && text.Contains(", is ", StringComparison.Ordinal);

    // Only an affirmative relative clause attached to the literal actor.
    // Keep this separate from terminal actions, introductions and corrections.
    internal static RoleReference? RelativeClause(string text, string name, string predicate, string value)
    {
        if (text.Length is 0 or > 2048 || !text.EndsWith('.') || !FullName(name) ||
            !Action(predicate, value) || UncertainAction(predicate, value) || IncludesModifier(value) ||
            predicate is "says" or "reports" or "claims" or "denies" or "doubts" or "thinks" or "believes" ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        string clause = $"{name}, who {predicate} {value}";
        const string join = ", is ";
        if (!text.StartsWith(clause + join, StringComparison.Ordinal)) return null;
        string description = text[(clause.Length + join.Length)..^1].Replace('’', '\'');
        string source, role;
        if (description.StartsWith("the ", StringComparison.Ordinal) &&
            description[4..].Split(" of ", StringSplitOptions.None) is [var label, var person])
            (source, role) = (person, label);
        else if (description.Split("'s ", StringSplitOptions.None) is [var owner, var possessive])
            (source, role) = (owner, possessive);
        else return null;
        // A literal noun phrase which folds to either person would
        // acquire an unproved second binding during ordinary filing.
        var key = MemoryTripleCanonicalizer.CanonicalValue(value);
        if (key == MemoryTripleCanonicalizer.CanonicalValue(source) ||
            key == MemoryTripleCanonicalizer.CanonicalValue(name)) return null;
        return DeclaresFamily(name + text[(clause.Length + 1)..], source, role, name)
            ? new(source, role, predicate, value, name.Length) { ClauseEnd = clause.Length } : null;
    }

    // The relationship must describe this particular subject. Introducing
    // another relative, even by full name, is not a reference to a prior one.
    internal static RoleReference? NamedRole(string text, string name, string predicate, string value,
        bool allowDescription = true) => ReadNamedRole(text, name, predicate, value, allowDescription, introduction: false);

    private static RoleReference? ReadNamedRole(string text, string name, string predicate, string value,
        bool allowDescription, bool introduction)
    {
        if (text.Length is 0 or > 2048 || !FullName(name) || !Action(predicate, value) || UncertainAction(predicate, value) ||
            InstructionLikeContentDetector.IsMatch(text)) return null;
        var body = text.EndsWith('.') ? text[..^1] : text;
        var action = $" {predicate} {value}";
        if (!body.EndsWith(action, StringComparison.Ordinal)) return null;
        var phrase = body[..^action.Length];
        if (phrase.EndsWith(" also", StringComparison.Ordinal)) phrase = phrase[..^5];
        else if (phrase.EndsWith(" now", StringComparison.Ordinal)) phrase = phrase[..^4];
        if (SharedActor(phrase + action, name, predicate, value) is not { } actor ||
            !IdentityRelationCue.CanDescribeKnownPerson(actor.Role) ||
            phrase.EndsWith(" who", StringComparison.Ordinal))
            return allowDescription ? DescribedActor(body[..^action.Length], name, predicate, value, introduction) : null;
        int end = phrase.EndsWith(" and", StringComparison.Ordinal) ? phrase.Length - 4 : phrase.Length;
        return new(actor.Source, actor.Role, predicate, value, end);
    }

    // A final 's' alone also admits conjunctions and modifiers. An
    // extractor can absorb a time or place into a supposed noun phrase.
    // Decline these ambiguous readings for either kind of role qualifier.
    internal static bool UncertainAction(string predicate, string value) =>
        predicate is "unless" or "whereas" or "besides" or "nevertheless" or "nonetheless" or "thus" or "this" or
            "his" or "hers" or "theirs" or "ours" or "yours" or "its" or "towards" or "across" or
            "sometimes" or "always" or "perhaps" or "nowadays" or "various" or "less" or "plus" ||
        value.Split(' ').Any(w => w.EndsWith("ly", StringComparison.Ordinal) ||
            w is "today" or "yesterday" or "tomorrow" or "sometimes" or "often" or "now" or "again" or "still" or
                "here" or "there" or "outside" or "inside" or "elsewhere" or "abroad" or "alone" or "away" or
                "together" or "always" or "nothing" or "nobody" or "none" or "nowhere" or "yet" or "instead");

    // The writer may have included an addition or hedge in the proposed
    // noun phrase. It cannot establish a replacement or a resumed action.
    internal static bool IncludesModifier(string value) =>
        value.Split(' ').Any(word => word is "also" or "too" or "perhaps");

    // The writer proposed a literal action. Accept a new subject shape
    // only when the rest of the statement can be consumed as one person
    // and one directed description of that person. The store verifies
    // both people, the role and the original activity independently.
    private static RoleReference? DescribedActor(string subject, string name, string predicate, string value,
        bool introduction)
    {
        if (subject.Length == 0 || subject[0] == ' ' || subject[^1] == ' ' ||
            subject.Any(c => !char.IsLetter(c) && c is not (' ' or ',' or '(' or ')' or '–' or '—' or '’' or '\'')))
            return null;

        var words = subject.Replace('’', '\'');
        int split = words.LastIndexOf(' ');
        if (split > 0 && words[(split + 1)..] is "also" or "now" or "currently" or "still")
            words = words[..split];
        if (words.Length == 0 || words[^1] == ' ') return null;

        // A fronted role modifies the explicit subject following the comma.
        if (words.StartsWith("As ", StringComparison.Ordinal) &&
            words.EndsWith(", " + name, StringComparison.Ordinal) && words.Length > name.Length + 5)
            return Describe(words[3..^(name.Length + 2)]);

        // A paired delimiter separates the grammatical subject from its
        // apposition. Either constituent can be the person's full name.
        if (words[^1] is not (',' or ')' or '–' or '—')) return null;
        int open = words.IndexOf(words[^1] == ')' ? '(' : words[^1]);
        if (open <= 0 || open >= words.Length - 2 || words[open] == '(' && words[open - 1] != ' ') return null;
        string outer = words[..open].TrimEnd(' ');
        string inner = words[(open + 1)..^1].Trim(' ');
        if (outer == name)
        {
            if (inner.StartsWith("who is ", StringComparison.Ordinal)) inner = inner[7..];
            return Describe(inner);
        }
        return inner == name ? Describe(outer) : null;

        RoleReference? Describe(string phrase)
        {
            // Possessive and "of" have opposite surface order. Neither
            // permits another name, residual punctuation or an adjective
            // changing the role's scope. Apostrophe folding keeps offsets.
            string source, role;
            if (phrase.Split("'s ", StringSplitOptions.None) is [var owner, var possessive])
                (source, role) = (owner, possessive);
            else if ((phrase.StartsWith("the ", StringComparison.Ordinal) ||
                    phrase.StartsWith("The ", StringComparison.Ordinal)) &&
                phrase[4..].Split(" of ", StringSplitOptions.None) is [var label, var person])
                (source, role) = (person, label);
            // “A cousin of” can establish a named family link in its
            // original statement. It cannot identify a returning cousin.
            else if (introduction && phrase.Split(" of ", StringSplitOptions.None) is [var description, var relative] &&
                description.Split(' ') is [var article, var family] && IdentityRelationCue.IsFamilyRole(family) &&
                (family[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? article is "an" or "An" : article is "a" or "A"))
                (source, role) = (relative, family);
            else return null;
            if (!FullName(source) || source.StartsWith("As ", StringComparison.Ordinal) ||
                source.StartsWith("The ", StringComparison.Ordinal) ||
                name.Contains(source, StringComparison.OrdinalIgnoreCase) || source.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                !role.All(char.IsLower) || !IdentityRelationCue.CanDescribeKnownPerson(role)) return null;
            return new(source, role, predicate, value, words.Length);
        }
    }

    // Both identity and message excerpts require the qualifier to describe
    // exactly the subject of the main assertion. Keep the original text boundary.
    internal static (string Verb, string Value, int SubjectEnd)? Statement(
        string text, string name, string predicate, string obj)
    {
        if (text.Length is 0 or > 2048 || !FullName(name) ||
            !Action(predicate, obj) || InstructionLikeContentDetector.IsMatch(text)) return null;

        var statement = text.EndsWith('.') ? text[..^1] : text;
        var suffix = $" {predicate} {obj}";
        if (!statement.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var subject = statement[..^suffix.Length];
        if (subject.Contains('?'))
        {
            // A reminder may identify an earlier activity. The question
            // cannot assert the new one. Require a second, complete
            // sentence with the very same full name and no other actor.
            if (!text.EndsWith('.') || !subject.EndsWith("? " + name, StringComparison.Ordinal) ||
                UncertainAction(predicate, obj)) return null;
            string reminder = subject[..^(name.Length + 2)];
            int start = reminder.StartsWith("Remember ", StringComparison.Ordinal) ? "Remember ".Length :
                reminder.StartsWith("Do you remember ", StringComparison.Ordinal) ? "Do you remember ".Length : 0;
            if (start == 0 || !reminder.AsSpan(start).StartsWith(name + ", ", StringComparison.Ordinal) ||
                Description(reminder[start..] + ",", name)?.Split(' ', 2) is not [var priorVerb, var priorValue] ||
                priorVerb == predicate || !Action(priorVerb, priorValue) || UncertainAction(priorVerb, priorValue))
                return null;
            return (priorVerb, priorValue, subject.Length);
        }
        if (subject.EndsWith(" also", StringComparison.Ordinal)) subject = subject[..^5];
        else if (subject.EndsWith(" now", StringComparison.Ordinal)) subject = subject[..^4];

        var prior = Description(subject, name);
        if (prior is null || prior.Split(' ', 2) is not [var verb, var value] ||
            verb == predicate || !Action(verb, value)) return null;
        return (verb, value, subject.Length);
    }

    // Separate the identification from the main assertion. The same
    // boundary lets recall omit the action without editing the description.
    private static string? Description(string phrase, string name)
    {
        // Keep the description and name within one grammatical subject.
        // A later pronoun can refer to the object of the earlier activity.
        return Between(phrase, name + ", who ", ",") ??
            Between(phrase, name + ", the one who ", ",") ??
            Between(phrase, name + ", the person who ", ",") ??
            Between(phrase, name + " who ", "") ?? Between(phrase, "The " + name + " who ", "") ??
            Between(phrase, "The same " + name + " who ", "") ??
            Between(phrase, name + " (the one who ", ")") ?? Between(phrase, name + " (who ", ")") ??
            Between(phrase, "The one who ", ", " + name + ",") ??
            Between(phrase, "The person who ", ", " + name + ",");

        static string? Between(string text, string prefix, string suffix) =>
            text.Length > prefix.Length + suffix.Length && text.StartsWith(prefix, StringComparison.Ordinal) &&
            text.EndsWith(suffix, StringComparison.Ordinal) ? text[prefix.Length..^suffix.Length] : null;
    }

    internal static bool ActionVerb(string verb) =>
        verb.Length >= 3 && verb.All(char.IsLower) && verb.EndsWith('s') &&
        verb is not ("does" or "was" or "has" or "seems" or "perhaps" or "sometimes" or "always");

    internal static bool Action(string verb, string value) =>
        ActionVerb(verb) && QuotedRoleHolder.SimpleObject(value) &&
        !value.Split(' ').Any(w => w is "unless" or "neither" or "either" or "maybe");
}
