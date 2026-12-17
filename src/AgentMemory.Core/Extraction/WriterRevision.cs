using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Memory;

namespace AgentMemory.Core.Extraction;

internal interface IWriterRevisionStore
{
    Task<RevisionReplay?> ReadRevisionAsync(string owner, IReadOnlyList<string> roots,
        string text, ExtractedFact? candidate, CancellationToken cancellationToken = default);
}

internal sealed record RevisionReplay(string ActorId, string SourceId, string SourceName, string FactId);

// The earlier introduction identifies the person performing the action. Neither this
// target nor the verdict can establish identity. Pin both operation fields
// so a second extraction cannot direct a committed correction elsewhere.
internal sealed record WriterRevision(string PriorId, bool Correction)
{
    internal const string Receipt = "person_qualified_writer_revision";
    internal const string Prefix = "Correction: ";

    internal static bool Enabled(ExtractionOptions options) => options.QualifyWriterReplacementsByRole &&
        options.RequireSameSubjectForWriterReplacements && options.BitemporalChanges;

    internal static PersonQualifier? Qualify(ExtractionStageResult input, ExtractedFact item, string text, int maxBytes,
        string? counterpart = null)
    {
        if (input.SourceText != text || input.ConfirmedFactIds.Count != 0 || input.ConfirmedPreferenceIds.Count != 0 ||
            item is not { SourceRole: "user", SourceTurn: null or 1, AlsoReplacesIds.Count: 0,
                ReplacesId: { Length: > 0 and <= 4096 } prior, SourceQuoteStart: 0 } ||
            string.IsNullOrWhiteSpace(prior) || text.Length is 0 or > 2048) return null;
        var revision = new WriterRevision(prior, item.ReplacementIsCorrection);
        if (revision.Read(text, item.Subject, item.Predicate, item.Object, counterpart) is not { } role) return null;
        int remaining = maxBytes - Encoding.UTF8.GetByteCount(text);
        return remaining <= 0 ? null : new(role.Role, role.Source, remaining) { ByRole = role, Revision = revision };
    }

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

    internal static PersonQualifier.RoleReference? ReadRole(string text, string name, string verb, string value,
        bool correction)
    {
        if (text.Length is 0 or > 2048) return null;
        bool marked = text.StartsWith(Prefix, StringComparison.Ordinal);
        string body = text.EndsWith('.') ? text[..^1] : text;
        bool change = body.EndsWith($" now {verb} {value}", StringComparison.Ordinal);
        if (marked && !correction || change == correction ||
            body.EndsWith($" also {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" still {verb} {value}", StringComparison.Ordinal) ||
            body.EndsWith($" currently {verb} {value}", StringComparison.Ordinal)) return null;
        int start = marked ? Prefix.Length : 0;
        var role = PersonQualifier.NamedRole(text[start..], name, verb, value);
        return role is null ? null : role with { SubjectEnd = start + role.SubjectEnd };
    }
}

internal sealed partial class IdentityIngestion
{
    internal bool CheckRevisions(ExtractionOptions options) =>
        WriterRevision.Enabled(options) && _configuration.ConfirmPeopleByPriorFact && _hostContext is null &&
        _repository is IWriterRevisionStore and IQualifiedPersonStore;

    internal async Task<PersistenceResult?> ReplayRevisionAsync(ExtractionStageResult input, PreparedEmbeddings prepared,
        string owner, List<IngestionItemOutcome> outcomes, CancellationToken cancellationToken = default)
    {
        if (_repository is not IWriterRevisionStore store || input.SourceMessageIds.Count == 0 ||
            prepared.Facts.Count == 0) return null;
        var candidate = input is { Path: ExtractionPath.Writer, WrittenByWriter: true, SourceMessageIds.Count: 1,
            RawFacts: [var raw], FilteredFacts: [var kept], RawRelationships.Count: 0, RawPreferences.Count: 0,
            ConfirmedFactIds.Count: 0, ConfirmedPreferenceIds.Count: 0, IdentityIncludeSharedSources: false } &&
            prepared.Facts is [{ Item: var item, AdditionalClosings.Count: 0 }] && raw == kept && kept == item ? item : null;
        var replay = await store.ReadRevisionAsync(owner, input.SourceMessageIds, input.SourceText, candidate,
            cancellationToken).ConfigureAwait(false);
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
