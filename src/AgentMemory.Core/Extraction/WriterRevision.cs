using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Extraction;

internal interface IWriterRevisionStore
{
    Task<RevisionReplay?> ReadRevisionAsync(string owner, IReadOnlyList<string> roots,
        string text, ExtractedFact? candidate, bool declaration, CancellationToken cancellationToken = default);
}

internal sealed record RevisionReplay(string ActorId, string SourceId, string? SourceName, string FactId);

// The earlier introduction identifies the person performing the action. Neither this
// target nor the verdict can establish identity. Pin both operation fields
// so a second extraction cannot direct a committed correction elsewhere.
internal sealed record WriterRevision(string PriorId, bool Correction)
{
    internal const string Receipt = "person_qualified_writer_revision";
    internal const string Prefix = "Correction: ";

    // When the speaker repeats an earlier activity instead of the role,
    // the initial relationship must still be verified independently.
    internal sealed record CorrectedAction(string Predicate, string Value, int SubjectEnd);

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CorrectedAction? Activity { get; init; }

    internal bool MatchesOperation(string priorId, bool correction) =>
        PriorId == priorId && Correction == correction && (Activity is null || correction);

    internal static bool Enabled(ExtractionOptions options) => options.QualifyWriterReplacementsByRole &&
        options.RequireSameSubjectForWriterReplacements && options.BitemporalChanges;

    internal static PersonQualifier? Qualify(ExtractionStageResult input, ExtractedFact item, string text, int maxBytes,
        string? counterpart = null, bool allowPreviousCorrection = false)
    {
        if (input.SourceText != text || input.ConfirmedFactIds.Count != 0 || input.ConfirmedPreferenceIds.Count != 0 ||
            item is not { SourceRole: "user", SourceTurn: null or 1, AlsoReplacesIds.Count: 0,
                ReplacesId: { Length: > 0 and <= 4096 } prior, SourceQuoteStart: 0 } ||
            string.IsNullOrWhiteSpace(prior) || text.Length is 0 or > 2048) return null;
        var revision = new WriterRevision(prior, item.ReplacementIsCorrection);
        int remaining = maxBytes - Encoding.UTF8.GetByteCount(text);
        if (remaining <= 0) return null;
        if (revision.Read(text, item.Subject, item.Predicate, item.Object, counterpart) is { } role)
            return new(role.Role, role.Source, remaining) { ByRole = role, Revision = revision };
        if (!revision.Correction || counterpart is not null) return null;
        if (allowPreviousCorrection &&
            PreviousPersonRole.ReadCorrection(text, item.Subject, item.Predicate, item.Object, prior) is { } previous)
            return new(item.Predicate, item.Object, remaining) { Previous = previous, Revision = revision };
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
        var direct = ReadRole(text, name, verb, value, Correction);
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
    internal static int CorrectionStart(string text)
    {
        if (text.Length is 0 or > 2048) return 0;
        if (text.StartsWith(Prefix, StringComparison.Ordinal)) return Prefix.Length;
        int split = text.IndexOfAny(['.', ':', ',']);
        if (split is < 1 or > 96 || split + 2 >= text.Length ||
            text[split + 1] != ' ' || !text.EndsWith('.')) return 0;
        var lead = text[..split].ToLowerInvariant().Split(' ');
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

    internal static PersonQualifier.RoleReference? ReadRole(string text, string name, string verb, string value,
        bool correction)
    {
        if (text.Length is 0 or > 2048) return null;
        int start = CorrectionStart(text);
        bool marked = start != 0;
        string body = text.EndsWith('.') ? text[..^1] : text;
        bool change = body.EndsWith($" now {verb} {value}", StringComparison.Ordinal);
        if (marked && !correction || change == correction ||
            body.EndsWith($" also {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" still {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" currently {verb} {value}", StringComparison.Ordinal)) return null;
        var role = PersonQualifier.NamedRole(text[start..], name, verb, value);
        return role is null ? null : role with { SubjectEnd = start + role.SubjectEnd };
    }
}

internal sealed partial class IdentityIngestion
{
    internal bool CheckDeclarations => _configuration.ConfirmPeopleByFamilyDeclaration &&
        _configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    internal bool CheckRevisions(ExtractionOptions options) =>
        WriterRevision.Enabled(options) && _configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    private static ExtractedFact? SingleWriterOperation(ExtractionStageResult input, PreparedEmbeddings prepared) =>
        input is { Path: ExtractionPath.Writer, WrittenByWriter: true, SourceMessageIds.Count: 1,
            RawFacts: [var raw], FilteredFacts: [var kept], RawRelationships.Count: 0, RawPreferences.Count: 0,
            ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0, IdentityIncludeSharedSources: false } &&
        prepared.Facts is [{ Item: var item, AdditionalClosings.Count: 0 }] && raw == kept && kept == item ? item : null;

    internal async Task<PersistenceResult?> ReplayRevisionAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string owner, List<IngestionItemOutcome> outcomes, bool revisions, CancellationToken cancellationToken = default)
    {
        if (_repository is not IWriterRevisionStore store || input.SourceMessageIds.Count == 0 ||
            prepared.Facts.Count == 0) return null;
        var candidate = SingleWriterOperation(input, prepared);
        RevisionReplay? replay = null;
        if (CheckDeclarations)
            replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
                true, cancellationToken).ConfigureAwait(false);
        if (revisions && replay is null)
            replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
                false, cancellationToken).ConfigureAwait(false);
        if (replay is null) return null;
        if (candidate is null || input.RawEntities.Any(e => e.Type != "PERSON" ||
            e.Name != candidate.Subject && e.Name != replay.SourceName))
            throw new InvalidOperationException("The writer revision changed.");
        foreach (var e in input.RawEntities)
            PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Entity, e.Name,
                e.Name == candidate.Subject ? replay.ActorId : replay.SourceId, MemoryWriteEffect.AlreadyStored);
        PersistenceOutcomes.RecordSuccess(outcomes, MemoryItemKind.Fact, FactNames.FactSourceKey(candidate),
            replay.FactId, MemoryWriteEffect.AlreadyStored);
        return new() { EntityCount = input.RawEntities.Count, FactCount = 1, Outcomes = outcomes };
    }
}
