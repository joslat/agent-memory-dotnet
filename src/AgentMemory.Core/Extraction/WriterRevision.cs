using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;

namespace AgentMemory.Core.Extraction;

internal enum WriterReceipt { Revision, Declaration, RelativeClause }

internal interface IWriterRevisionStore
{
    bool HasActivityReceipt => false;
    Task<RevisionReplay?> ReadRevisionAsync(string owner, IReadOnlyList<string> roots,
        string text, ExtractedFact? candidate, WriterReceipt receipt, CancellationToken cancellationToken = default);
}

// CitedActor: the stored decision confirmed the actor from the writer's explicit reference,
// which the independent role check then had to select again. A retry must return that citation unchanged.
internal sealed record RevisionReplay(string ActorId, string SourceId, string? SourceName, string FactId,
    bool CitedActor = false);

// The earlier introduction identifies the person performing the action. Neither this
// target nor the verdict can establish identity. Pin both operation fields
// so a second extraction cannot direct a committed correction elsewhere.
internal sealed record WriterRevision(string PriorId, bool Correction)
{
    internal const string Receipt = "person_qualified_writer_revision";
    internal const string Prefix = "Correction: ";

    internal static bool HasCorrectionLead(string text) => CorrectionStart(text) > 0 ||
        PreviousPersonRole.WithdrawalStart(text) > 0 || PreviousPersonRole.NamedLead(text) > 0;

    // A verified directory key can establish who acted, but never that
    // the speaker withdrew an earlier statement. Use only the subject
    // actually saved at binding time and that fact's complete source.
    internal static bool UnmarkedCorrection(IdentityDecision subject, Fact fact, string text) =>
        subject is { Status: IdentityDecisionKind.Confirmed, ConfirmedEntityId: not null,
            Observation: { Type: "PERSON", OwnerId: not null, SourceMessageIds: [var observed] },
            Context: { VerifiedKeys.Count: > 0, SourceMessageIds: [var root],
                Sources: [{ OriginIds: [var origin] } source] } } &&
        subject.Observation.OwnerId == fact.OwnerId && subject.Observation.Name == fact.Subject &&
        fact.SourceMessageIds is [var written] && written == observed && written == root &&
        source.SourceId == root && origin == root && source.Text == text && !string.IsNullOrWhiteSpace(text) &&
        !HasCorrectionLead(source.Text);

    // When the speaker repeats an earlier activity instead of the role,
    // the initial relationship must still be verified independently.
    internal sealed record CorrectedAction(string Predicate, string Value, int SubjectEnd);

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CorrectedAction? Activity { get; init; }

    // Keep the proposed operation intact for replay, even when the quote
    // explicitly adds another activity and cannot authorize a withdrawal.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IdentityOnlyAddition { get; init; }

    internal bool MatchesOperation(string priorId, bool correction) =>
        PriorId == priorId && Correction == correction && (Activity is null || correction);

    internal static bool Enabled(ExtractionOptions options) => options.QualifyWriterReplacementsByRole &&
        options.RequireSameSubjectForWriterReplacements && options.BitemporalChanges;

    internal static bool IsNamedCorrection(string text, IReadOnlyList<ExtractedEntity> mentions, ExtractedFact op) =>
        mentions is [{ Type: "PERSON", Reference: null, Attributes.Count: 0, Aliases.Count: 0 } actor,
            { Type: "PERSON", Attributes.Count: 0, Aliases.Count: 0,
                Reference: { FullName: true, Implied: true, Offered: false, Gated: false, FactEnd: false } implied } other] &&
        op is { SourceRole: "user", SourceTurn: null or 1, ReplacementIsCorrection: true, ReplacesId: { } target,
            Replaces: null, AlsoReplacesIds.Count: 0, ValidFrom: null, ValidUntil: null, OccurredOn: null, SourceQuoteStart: 0 } &&
        op.SourceQuoteEnd == text.Length && op.Subject == actor.Name && implied.Quote == other.Name &&
        PreviousPersonRole.ReadCorrection(text, actor.Name, op.Predicate, op.Object, target)?.RepeatedSource == other.Name;

    internal static PersonQualifier? Qualify(ExtractionStageResult input, ExtractedFact item, string text, int maxBytes,
        string? counterpart = null, bool allowPreviousCorrection = false, bool allowNamedCorrection = false,
        bool allowAddition = false, bool allowContrast = false)
    {
        if (input.SourceText != text || input.ConfirmedFactIds.Count != 0 || input.ConfirmedPreferenceIds.Count != 0 ||
            item is not { SourceRole: "user", SourceTurn: null or 1, AlsoReplacesIds.Count: 0,
                ReplacesId: { Length: > 0 and <= 4096 } prior, SourceQuoteStart: 0 } ||
            string.IsNullOrWhiteSpace(prior) || text.Length is 0 or > 2048 ||
            PersonQualifier.IncludesModifier(item.Object)) return null;
        var revision = new WriterRevision(prior, item.ReplacementIsCorrection);
        int remaining = maxBytes - Encoding.UTF8.GetByteCount(text);
        if (remaining <= 0) return null;
        if (revision.Read(text, item.Subject, item.Predicate, item.Object, counterpart) is { } role)
            return new(role.Role, role.Source, remaining) { ByRole = role, Revision = revision };
        if (!revision.Correction) return null;
        if (allowAddition && text.EndsWith($" also {item.Predicate} {item.Object}.", StringComparison.Ordinal))
        {
            var addition = revision with { IdentityOnlyAddition = true };
            if (addition.Read(text, item.Subject, item.Predicate, item.Object) is not { } actor) return null;
            return new(actor.Role, actor.Source, remaining) { ByRole = actor, Revision = addition };
        }
        if ((allowPreviousCorrection || allowNamedCorrection) &&
            PreviousPersonRole.ReadCorrection(text, item.Subject, item.Predicate, item.Object, prior,
                allowContrast && allowPreviousCorrection) is { } previous &&
            (previous.RepeatedSource is null ? allowPreviousCorrection && counterpart is null : allowNamedCorrection))
            return new(item.Predicate, item.Object, remaining) { Previous = previous, Revision = revision };
        if (counterpart is not null) return null;
        if (ReadActivity(text, item.Subject, item.Predicate, item.Object) is not { } earlier) return null;
        return new(earlier.Verb, earlier.Value, remaining)
        {
            Revision = revision with { Activity = new(item.Predicate, item.Object, earlier.SubjectEnd) }
        };
    }

    // Only a marked assertion with a single grammatical subject can
    // withdraw a fact. Keep the start of the omitted suffix in the full
    // original string. Reminders and temporal changes have different scope.
    internal static (string Verb, string Value, int SubjectEnd)? ReadActivity(
        string text, string name, string verb, string value)
    {
        if (text.Length > 2048 || !text.StartsWith(Prefix, StringComparison.Ordinal) ||
            !text.EndsWith('.') || text.Contains('?') || PersonQualifier.UncertainAction(verb, value) ||
            PersonQualifier.Statement(text[Prefix.Length..], name, verb, value) is not { } prior ||
            PersonQualifier.UncertainAction(prior.Verb, prior.Value)) return null;
        int end = Prefix.Length + prior.SubjectEnd;
        if (text[end..] != $" {verb} {value}." || text[end - 1] is not (',' or ')')) return null;
        return (prior.Verb, prior.Value, end);
    }

    internal bool MatchesActivity(string text, string name, string priorVerb, string priorValue) =>
        Correction && Activity is { Predicate.Length: > 0, Value.Length: > 0 } action &&
        ReadActivity(text, name, action.Predicate, action.Value) == (priorVerb, priorValue, action.SubjectEnd);

    internal PersonQualifier.RoleReference? Read(string text, string name, string verb, string value,
        string? counterpart = null)
    {
        if (IdentityOnlyAddition)
        {
            if (!Correction || Activity is not null || counterpart is not null || CorrectionStart(text) != 0 ||
                MemoryRelationCardinality.IsSingleValued(verb) || PersonQualifier.IncludesModifier(value) ||
                PersonQualifier.NamedRole(text, name, verb, value) is not { } actor ||
                !IdentityRelationCue.IsFamilyRole(actor.Role) || actor.SubjectEnd < 1 ||
                text[actor.SubjectEnd..] != $" also {verb} {value}.") return null;
            return actor;
        }
        // Existing receipts retain their original grammar. Fresh writer
        // operations are checked for object modifiers in Qualify.
        var direct = ParseRole(text, name, verb, value, Correction);
        if (direct is not null || counterpart is null || !Correction || text.Length > 2048 ||
            !text.StartsWith(Prefix, StringComparison.Ordinal)) return direct;
        // A reciprocal reference can identify a correction only when
        // explicitly marked. Retain the original whole-message offsets.
        var role = ReciprocalPersonRole.Read(text[Prefix.Length..], name, verb, value, counterpart);
        return role is null ? null : role with { SubjectEnd = Prefix.Length + role.SubjectEnd };
    }

    // A lead can describe what the speaker is doing, but cannot supply
    // either endpoint or modify the following assertion. Consume it in
    // full and preserve the boundary in the original UTF-16 string.
    internal static int CorrectionStart(string text) => CorrectionStart(text, out _);

    internal static int CorrectionStart(string text, out string? statedVerb)
    {
        statedVerb = null;
        if (text.Length is 0 or > 2048) return 0;
        if (text.StartsWith(Prefix, StringComparison.Ordinal)) return Prefix.Length;
        int split = text.IndexOfAny(['.', ':', ',']);
        if (split is < 1 or > 96) return 0;
        var lead = text[..split].ToLowerInvariant().Split(' ');
        // A speaker can withdraw what they said about an activity without
        // naming its object. Retain the verb as a restriction. The pronoun
        // cannot supply either person or identify a fact to retire.
        if (text[split] == '.')
        {
            statedVerb = lead switch
            {
                ["i", "was", "wrong" or "mistaken", "about", "what", "he" or "she", var action] => action,
                ["i", "mixed", "up", "what", "he" or "she", var action] => action,
                ["i", "got", "what", "he" or "she", var action, "wrong"] => action,
                _ => null
            };
        }
        // Preserve the announced verb even for a malformed assertion.
        // The independently confirmed path must still veto that closure.
        if (split + 2 >= text.Length || text[split + 1] != ' ' || !text.EndsWith('.')) return 0;
        if (statedVerb is not null) return split + 2;
        bool complete = lead.AsSpan() switch
        {
            ["to", "correct", .. var target] => PreviousStatement(target),
            ["i", "got" or "had", .. var target, "wrong"] => PreviousStatement(target),
            [.. var target, "needs", "a", "correction"] => PreviousStatement(target),
            _ => CorrectionLabel(lead)
        };
        return complete ? split + 2 : 0;

        static bool PreviousStatement(ReadOnlySpan<string> words) =>
            words is ["my" or "the" or "that", "last" or "previous", "point" or "statement" or "detail" or "message"];

        static bool CorrectionLabel(ReadOnlySpan<string> words)
        {
            if (words is ["a" or "one", ..]) words = words[1..];
            return words is ["correction"] or ["small" or "minor" or "quick", "correction"];
        }
    }

    // A retraction naming an object can restrict a separately identified
    // person without establishing a relationship. Keep a malformed or
    // mismatched lead in scope so it cannot fall back to a generic update.
    internal static int DirectCorrectionStart(string text, Fact prior, out string? statedVerb,
        string? assertionPredicate = null)
    {
        int withdrawal = PreviousPersonRole.WithdrawalStart(text);
        if (withdrawal == 0)
        {
            int start = CorrectionStart(text, out statedVerb);
            // The strict writer and reader both require the complete new
            // assertion to repeat this verb and match the earlier activity.
            // A verb announced by the speaker always takes precedence.
            if (start > 0) statedVerb ??= assertionPredicate;
            return start;
        }

        statedVerb = prior.Predicate;
        if (text.Length > 2048) return 0;
        int stop = text.IndexOf(". ", StringComparison.Ordinal);
        return stop > withdrawal && text.AsSpan(withdrawal, stop - withdrawal).SequenceEqual(prior.Object)
            ? stop + 2 : 0;
    }

    // A pair can name another person as its object. The graph must independently
    // verify that person for both statements before using this narrower proof.
    internal static bool MatchesPairedChange(string priorText, string text, Fact prior, Fact current, bool correction)
    {
        if (prior.Subject != current.Subject || prior.Predicate != current.Predicate || prior.Object == current.Object ||
            !PersonQualifier.FullName(prior.Subject) || !PersonQualifier.FullName(prior.Object) ||
            !PersonQualifier.FullName(current.Object) || !PersonQualifier.ActionVerb(current.Predicate) ||
            PersonQualifier.UncertainAction(current.Predicate, current.Object) ||
            priorText != $"{prior.Subject} {prior.Predicate} {prior.Object}.") return false;
        if (!correction) return text == $"{current.Subject} now {current.Predicate} {current.Object}.";
        int start = DirectCorrectionStart(text, prior, out var verb);
        return start > 0 && (verb is null || verb == current.Predicate) &&
            text[start..] == $"{current.Subject} {current.Predicate} {current.Object}.";
    }

    // An independently resolved name can appear without a relationship.
    // The identity check still leaves the scope of the correction to prove.
    internal static bool MatchesDirectCorrection(string priorText, string assertion, string statedVerb,
        Fact prior, Fact current) =>
        prior.Subject == current.Subject && PersonQualifier.FullName(current.Subject) &&
        prior.Predicate == statedVerb && current.Predicate == statedVerb && prior.Object != current.Object &&
        !PersonQualifier.IncludesModifier(prior.Object) && !PersonQualifier.IncludesModifier(current.Object) &&
        PersonQualifier.Action(statedVerb, prior.Object) && !PersonQualifier.UncertainAction(statedVerb, prior.Object) &&
        PersonQualifier.Action(statedVerb, current.Object) && !PersonQualifier.UncertainAction(statedVerb, current.Object) &&
        priorText == $"{prior.Subject} {statedVerb} {prior.Object}." &&
        assertion == $"{current.Subject} {statedVerb} {current.Object}.";

    internal static PersonQualifier.RoleReference? ReadRole(string text, string name, string verb, string value,
        bool correction) => PersonQualifier.IncludesModifier(value) ? null : ParseRole(text, name, verb, value, correction);

    private static PersonQualifier.RoleReference? ParseRole(string text, string name, string verb, string value,
        bool correction)
    {
        if (text.Length is 0 or > 2048) return null;
        int start = CorrectionStart(text, out var statedVerb);
        bool marked = start != 0;
        string body = text.EndsWith('.') ? text[..^1] : text;
        bool change = body.EndsWith($" now {verb} {value}", StringComparison.Ordinal);
        if (marked && !correction || change == correction ||
            body.EndsWith($" also {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" still {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" currently {verb} {value}", StringComparison.Ordinal)) return null;
        var role = PersonQualifier.NamedRole(text[start..], name, verb, value);
        if (role is null) return null;
        int end = start + role.SubjectEnd;
        if (statedVerb is not null && (start == 0 || statedVerb != verb || PersonQualifier.IncludesModifier(value) ||
            !IdentityRelationCue.IsFamilyRole(role.Role) ||
            text[end..] != $" {verb} {value}.")) return null;
        return role with { SubjectEnd = end };
    }
}

internal sealed partial class IdentityIngestion
{
    internal bool HasActivityReceipt => _repository is IWriterRevisionStore { HasActivityReceipt: true };

    internal bool CheckDeclarations => _configuration.ConfirmPeopleByFamilyDeclaration &&
        _configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    internal bool CheckRevisions(ExtractionOptions options) =>
        WriterRevision.Enabled(options) && _configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    internal bool CheckNamedCorrections => CheckDeclarations && _configuration.ConfirmPeopleByPreviousRole;

    private static ExtractedFact? SingleWriterOperation(ExtractionStageResult input, PreparedEmbeddings prepared) =>
        input is { Path: ExtractionPath.Writer, WrittenByWriter: true, SourceMessageIds.Count: 1,
            RawFacts: [var raw], FilteredFacts: [var kept], RawRelationships.Count: 0, RawPreferences.Count: 0,
            ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0, IdentityIncludeSharedSources: false } &&
        prepared.Facts is [{ Item: var item, AdditionalClosings.Count: 0 }] && raw == kept && kept == item ? item : null;

    // Include a retry of the same single-source fact. Never suppress a
    // different proposal or the judge request for a mixed batch.
    internal static string? CorrectionForReview(ExtractionStageResult input, PreparedEmbeddings prepared,
        FactPersistenceResult persisted, string? ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId) || prepared.Preferences.Count != 0 ||
            input.FilteredRelationships.Count != 0 || input.FilteredPreferences.Count != 0 ||
            SingleWriterOperation(input, prepared) is not
                { SourceRole: "user", SourceTurn: null or 1, ReplacementIsCorrection: true, Replaces: null,
                    ReplacesId: { } previous, AlsoReplacesIds.Count: 0 } item || string.IsNullOrWhiteSpace(previous) ||
            persisted.WrittenFacts is not [var written] || written.OwnerId != ownerId || written.FactId == previous ||
            written.Subject != item.Subject || written.Predicate != item.Predicate || written.Object != item.Object ||
            !written.SourceMessageIds.SequenceEqual(input.SourceMessageIds)) return null;
        return written.FactId;
    }

    internal async Task<PersistenceResult?> ReplayRevisionAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string owner, List<IngestionItemOutcome> outcomes, bool revisions, CancellationToken cancellationToken = default)
    {
        if (_repository is not IWriterRevisionStore store || input.SourceMessageIds.Count == 0 ||
            prepared.Facts.Count == 0) return null;
        var candidate = SingleWriterOperation(input, prepared);
        RevisionReplay? replay = null;
        if (CheckRelativeClauses && HasActivityReceipt)
            replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
                WriterReceipt.RelativeClause, cancellationToken).ConfigureAwait(false);
        if (CheckDeclarations && replay is null)
            replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
                WriterReceipt.Declaration, cancellationToken).ConfigureAwait(false);
        if (revisions && replay is null)
            replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
                WriterReceipt.Revision, cancellationToken).ConfigureAwait(false);
        if (replay is null) return null;
        if (candidate is null || PreviousPersonRole.NamedLead(input.SourceText) > 0 && CheckNamedCorrections && revisions &&
            (!input.NamedRoleCorrection || !WriterRevision.IsNamedCorrection(input.SourceText, input.RawEntities, candidate)) ||
            input.RawEntities.Any(e => e.Type != "PERSON" ||
            e.Name != candidate.Subject && e.Name != replay.SourceName) || !SameReferences(input.RawEntities, candidate.Subject, replay))
            throw new InvalidOperationException("The writer revision changed.");
        foreach (var e in input.RawEntities)
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Entity, e.Name,
                e.Name == candidate.Subject ? replay.ActorId : replay.SourceId, MemoryWriteEffect.AlreadyStored);
        PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Fact, FactNames.FactSourceKey(candidate),
            replay.FactId, MemoryWriteEffect.AlreadyStored);
        return new() { EntityCount = input.RawEntities.Count, FactCount = 1, Outcomes = outcomes };
    }

    // A retry is the same write, not a second vote. The actor appears once. A stored writer
    // citation must come back exactly as it was confirmed, and no reference may be dropped from
    // it or point either person at a different stored entity than the one the proof bound.
    private static bool SameReferences(IReadOnlyList<ExtractedEntity> entities, string actor, RevisionReplay replay) =>
        entities.Count(e => e.Name == actor) == 1 &&
        entities.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() == entities.Count &&
        entities.All(e => e.Name != actor ? e.Reference is null || e.Reference.EntityId == replay.SourceId :
            !replay.CitedActor ? e.Reference is null || e.Reference.EntityId == replay.ActorId :
            e.Reference is { Implied: false, Offered: false, Gated: false, FullName: false, FactEnd: false } cited &&
            cited.EntityId == replay.ActorId && cited.Quote == e.Name);
}
