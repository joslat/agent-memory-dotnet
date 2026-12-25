namespace AgentMemory.LongMemEval;

/// <summary>
/// PLAN 40.10. Which memory configuration a prepared pair measures.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Sealed"/> is the harness's own profile: every option pinned to the path the sealed August measurements
/// took, so they stay comparable. It is the default and byte-identical to every run before this option existed.
/// </para>
/// <para>
/// <see cref="Defaults"/> and <see cref="Conversational"/> measure what a user gets: the library's shipped defaults, or
/// those plus the Conversational preset (<c>MemoryOptions.CreateConversational()</c> and
/// <c>LlmExtractionOptions.ApplyConversational()</c>, the preset objects themselves, not a copy of their contents).
/// Comparing those two is the question a default flip asks.
/// </para>
/// <para>
/// <see cref="Recommended"/> is <c>MemoryOptions.CreateRecommended()</c> and <c>LlmExtractionOptions.ApplyRecommended()</c>.
/// Preparation extracts in batches, so its store-aware writer, which takes one user message at a time, is
/// not exercised here: this arm measures the rest of the preset (<see cref="Coverage"/>).
/// </para>
/// <para>
/// <see cref="EvidenceSelection"/> changes RECALL only: it reads the store Recommended prepared (it seals to the same
/// identity) with <c>RecallOptions.WithMeasuredSelection()</c> on top of Recommended's recall. The writer-side evidence
/// selection settings are left out because they would not match the stored graph.
/// </para>
/// </remarks>
internal enum LongMemEvalPreset
{
    Sealed,
    Defaults,
    Conversational,
    Recommended,
    EvidenceSelection,
}

internal static class LongMemEvalPresets
{
    internal const string Option = "--preset";

    internal static LongMemEvalPreset Parse(string? value) => value?.ToLowerInvariant() switch
    {
        null or "" or "sealed" => LongMemEvalPreset.Sealed,
        "defaults" => LongMemEvalPreset.Defaults,
        "conversational" => LongMemEvalPreset.Conversational,
        "recommended" => LongMemEvalPreset.Recommended,
        "evidence-selection" => LongMemEvalPreset.EvidenceSelection,
        _ => throw new ArgumentException($"{Option} must be one of: sealed, defaults, conversational, recommended, evidence-selection."),
    };

    internal static string Token(LongMemEvalPreset preset) =>
        preset == LongMemEvalPreset.EvidenceSelection ? "evidence-selection" : preset.ToString().ToLowerInvariant();

    /// <summary>
    /// The extraction identity a corpus is sealed under: a preset changes what is extracted and how it is written, so a
    /// store built under one is never reused under another. Sealed leaves the identity unchanged.
    /// </summary>
    /// <remarks>
    /// EvidenceSelection seals as Recommended: it changes recall only and reads the store Recommended prepared, so that
    /// corpus must pass the reuse drift check under it.
    /// </remarks>
    internal static string Seal(string extractionIdentity, LongMemEvalPreset preset)
    {
        if (preset == LongMemEvalPreset.EvidenceSelection) preset = LongMemEvalPreset.Recommended;
        return preset == LongMemEvalPreset.Sealed ? extractionIdentity : $"{extractionIdentity}+preset:{Token(preset)}";
    }

    /// <summary>
    /// What a prepared pair can and cannot exercise of the Conversational preset. Preparation extracts many sessions in
    /// one batch, so the per-turn gates never run, and a question is asked once, so nothing is held for a later turn.
    /// </summary>
    internal static object Coverage(LongMemEvalPreset preset) => preset is not (LongMemEvalPreset.Conversational or LongMemEvalPreset.Recommended or LongMemEvalPreset.EvidenceSelection)
        ? new { exercised = Array.Empty<string>(), notExercised = Array.Empty<string>() }
        : new
        {
            exercised = new[]
            {
                "SupersedeReplacedFacts", "RenameOnCorrectedName", "CanonicalFactSubjects", "DeduplicateWithinExtraction",
                "LinkFactsToEntities", "EntityResolution.EnablePartialNameMatch", "EntityResolution.TypeStrictFiltering=false",
                "Recall.MaxRelationships=5", "ResolveTemporalQueries",
                preset != LongMemEvalPreset.Conversational ? "FanOut.Enabled=false" : "FanOut", "Isolation=StrictMultiTenant",
                "WorkingMemory.RecentTopicsDays=7", "EmbeddingCacheCapacity", "UseAccessTrackingQueue",
                "SkipEscalationWhenOwnerHasNoRows", "TemporalValidity=Extract", "MarkCorrections", "OwnPreferencesOnly",
                "CaptureEventCompanions",
            }.Concat(preset != LongMemEvalPreset.Conversational ? ["Extraction.BitemporalChanges"] : Array.Empty<string>())
             .Concat(preset == LongMemEvalPreset.EvidenceSelection
                ? ["FactSelectionReader", "NamesakeLineJudge", "FactSelectionReferentLane", "FactSelectionRelationAnchor",
                   "FactSelectionRelationEdges", "PastConversationMessages"]
                : Array.Empty<string>()).ToArray(),
            notExercised = new[]
            {
                "SkipPlainQuestions (per-turn gate; preparation extracts in batches)",
                "SkipUninformativeTurns (per-turn gate)",
                "DeferQuestionTurns (Agent Framework; no later turn to hold for)",
                "UseUnifiedExtraction (the harness selects its own extractor, the same in every arm)",
            }.Concat(preset != LongMemEvalPreset.Conversational
                ? ["UseMemoryWriter (AMWRITE001: one user message at a time; preparation extracts in batches)"]
                : Array.Empty<string>())
             .Concat(preset == LongMemEvalPreset.EvidenceSelection
                ? ["ExtractionContextTurns (the store is Recommended's; recall only)",
                   "LlmExtractionOptions.ApplyEvidenceSelection (the store is Recommended's; recall only)",
                   "IdentityResolutionOptions.ApplyEvidenceSelection (the store is Recommended's; recall only)"]
                : Array.Empty<string>()).ToArray(),
        };
}
