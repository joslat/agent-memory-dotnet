using AgentMemory.Abstractions.Options;

namespace AgentMemory.Extraction.Llm;

/// <summary>Whether a host runs the evidence-selection preset: none of it, all of it, or only part of it.</summary>
public enum EvidenceSelectionOutcome
{
    /// <summary>No half of the preset is applied. The host runs another configuration.</summary>
    None = 0,

    /// <summary>All three halves are applied as the preset sets them.</summary>
    Complete = 1,

    /// <summary>
    /// Some of the preset is applied but not all of it: one or two halves are missing, or a setting of an applied half
    /// was changed afterwards. The host does not run the evaluated configuration.
    /// </summary>
    Partial = 2,
}

/// <summary>The result of <see cref="EvidenceSelectionPreset.Check"/>.</summary>
/// <param name="Outcome">None, complete or partial.</param>
/// <param name="Differing">
/// For <see cref="EvidenceSelectionOutcome.Partial"/>, the settings that differ from the preset, as
/// <c>memory.Recall.FactSelectionReader</c>, <c>writer.MemoryWriterGatedCandidates</c> or
/// <c>identity.ReadUnresolvedMentions</c>. Empty otherwise.
/// </param>
public sealed record EvidenceSelectionStatus(EvidenceSelectionOutcome Outcome, IReadOnlyList<string> Differing);

/// <summary>
/// The evidence-selection preset as one recipe. It has three halves, each set by an existing method:
/// <see cref="MemoryOptions.CreateEvidenceSelection"/> (memory and recall), <see cref="LlmExtractionOptions.ApplyEvidenceSelection"/>
/// (the writer) and <see cref="IdentityResolutionOptions.ApplyEvidenceSelection"/> (identity). A host that applies only some of
/// them runs a configuration nobody evaluated. <see cref="Check"/> says which case a host is in.
/// </summary>
/// <remarks>
/// The settings checked are those each half sets differently from where it starts: <see cref="MemoryOptions.CreateRecommended"/>,
/// <see cref="LlmExtractionOptions.ApplyRecommended"/> and a new <see cref="IdentityResolutionOptions"/>. Their expected values
/// are read from the three methods, so the methods stay the one place the preset is defined. <c>AddLlmExtraction</c> reports
/// the outcome as the <c>evidence-selection</c> leg of the memory tiers line and logs a warning once when it is partial. When no
/// half is applied the leg is left out, so the tiers line of a host that does not use the preset is unchanged.
/// </remarks>
public static class EvidenceSelectionPreset
{
    /// <summary>The preset's name, as the tiers line shows it.</summary>
    public const string Name = "evidence-selection";

    /// <summary>The preset's version. It changes whenever a setting of any half changes.</summary>
    public const int Version = 1;

    private sealed record Setting<T>(string Name, Func<T, object?> Read);

    private sealed record Half<T>(string Prefix, IReadOnlyList<(string Name, Func<T, object?> Read, object? Expected)> Settings)
    {
        public static Half<T> Of(string prefix, T preset, T start, params Setting<T>[] settings) =>
            new(prefix, [.. settings
                .Where(s => !Equals(s.Read(preset), s.Read(start)))
                .Select(s => (s.Name, s.Read, s.Read(preset)))]);

        /// <summary>How many of the half's settings the options match, and the names of those they do not.</summary>
        public (int Matched, List<string> Missing) Compare(T options)
        {
            var missing = new List<string>();
            foreach (var (name, read, expected) in Settings)
                if (!Equals(read(options), expected)) missing.Add($"{Prefix}.{name}");
            return (Settings.Count - missing.Count, missing);
        }
    }

    private static readonly Lazy<Half<MemoryOptions>> MemoryHalf = new(() => Half<MemoryOptions>.Of("memory",
        MemoryOptions.CreateEvidenceSelection(), MemoryOptions.CreateRecommended(),
        new("Extraction.ExtractionContextTurns", m => m.Extraction.ExtractionContextTurns),
        new("Recall.PersonDetails", m => m.Recall.PersonDetails),
        new("Recall.EventDetails", m => m.Recall.EventDetails),
        new("Recall.NamesakeLineJudge", m => m.Recall.NamesakeLineJudge),
        new("Recall.NamesakeLineJudgePreferences", m => m.Recall.NamesakeLineJudgePreferences),
        new("Recall.FactRerankPool", m => m.Recall.FactRerankPool),
        new("Recall.FactSelectionReader", m => m.Recall.FactSelectionReader),
        new("Recall.FactSelectionPicksOnly", m => m.Recall.FactSelectionPicksOnly),
        new("Recall.PastConversationMessages", m => m.Recall.PastConversationMessages),
        new("Recall.PastMessagesWithheldWhenPartlyCorrected", m => m.Recall.PastMessagesWithheldWhenPartlyCorrected),
        new("Recall.PastMessagesKept", m => m.Recall.PastMessagesKept),
        new("Recall.FactSelectionReferentLane", m => m.Recall.FactSelectionReferentLane),
        new("Recall.FactSelectionRelationAnchor", m => m.Recall.FactSelectionRelationAnchor),
        new("Recall.FactSelectionRelationEdges", m => m.Recall.FactSelectionRelationEdges),
        new("Recall.ReadersTogether", m => m.Recall.ReadersTogether),
        new("Recall.FactSelectionDropsEntities", m => m.Recall.FactSelectionDropsEntities),
        new("Recall.FactSelectionPickCap", m => m.Recall.FactSelectionPickCap)));

    private static readonly Lazy<Half<LlmExtractionOptions>> WriterHalf = new(() => Half<LlmExtractionOptions>.Of("writer",
        new LlmExtractionOptions().ApplyEvidenceSelection(), new LlmExtractionOptions().ApplyRecommended(),
        new("CaptureIdentityAliases", w => w.CaptureIdentityAliases),
        new("MemoryWriterEventIdentities", w => w.MemoryWriterEventIdentities),
        new("MemoryWriterFullNameMentions", w => w.MemoryWriterFullNameMentions),
        new("MemoryWriterGatedCandidates", w => w.MemoryWriterGatedCandidates),
        new("MemoryWriterUnresolvedMentions", w => w.MemoryWriterUnresolvedMentions)));

    private static readonly Lazy<Half<IdentityResolutionOptions>> IdentityHalf = new(() => Half<IdentityResolutionOptions>.Of("identity",
        new IdentityResolutionOptions().ApplyEvidenceSelection(), new IdentityResolutionOptions(),
        new("Enabled", i => i.Enabled),
        new("MaxCandidates", i => i.MaxCandidates),
        new("MaxAdjudicationsPerIngestion", i => i.MaxAdjudicationsPerIngestion),
        new("AdjudicatorMaxOutputTokens", i => i.AdjudicatorMaxOutputTokens),
        new("AdjudicationTimeout", i => i.AdjudicationTimeout),
        new("OfferRefusedWriterReferences", i => i.OfferRefusedWriterReferences),
        new("JoinExactNameThings", i => i.JoinExactNameThings),
        new("ReadUnresolvedMentions", i => i.ReadUnresolvedMentions),
        new("Policies[EVENT]", i => Policy(i, "EVENT")),
        new("Policies[PERSON]", i => Policy(i, "PERSON")),
        new("Policies[ORGANIZATION]", i => Policy(i, "ORGANIZATION")),
        new("Policies[LOCATION]", i => Policy(i, "LOCATION")),
        new("Policies[OBJECT]", i => Policy(i, "OBJECT"))));

    // The flags the preset sets on a type's policy. Lists such as IdentityProperties are left out: a host adds its own keys on
    // top of the preset, and that does not make the preset partial.
    private static (bool Contextual, bool ContextRooted, bool SoleExactName) Policy(IdentityResolutionOptions options, string type) =>
        options.Policies.TryGetValue(type, out var policy) && policy is not null
            ? (policy.AllowContextualConfirmation, policy.ReviewContextRootedCandidates, policy.JoinSoleExactNameCandidate)
            : (false, false, false);

    /// <summary>The settings the check compares, by half, with the value the preset gives each.</summary>
    public static IReadOnlyList<string> Settings =>
    [
        .. MemoryHalf.Value.Settings.Select(s => $"memory.{s.Name}"),
        .. WriterHalf.Value.Settings.Select(s => $"writer.{s.Name}"),
        .. IdentityHalf.Value.Settings.Select(s => $"identity.{s.Name}"),
    ];

    /// <summary>
    /// Compares the three option objects with the preset. A half counts as applied when every one of its settings matches,
    /// and as touched when most of them do (so a host that turns on one of the preset's switches by itself is not
    /// taken for a host running the preset). No half touched: <see cref="EvidenceSelectionOutcome.None"/>. Every half applied:
    /// <see cref="EvidenceSelectionOutcome.Complete"/>. Otherwise <see cref="EvidenceSelectionOutcome.Partial"/>, with the
    /// settings that differ in each half that is not applied.
    /// </summary>
    public static EvidenceSelectionStatus Check(MemoryOptions memory, LlmExtractionOptions writer, IdentityResolutionOptions identity)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(identity);
        var halves = new[]
        {
            (Count: MemoryHalf.Value.Settings.Count, Result: MemoryHalf.Value.Compare(memory)),
            (Count: WriterHalf.Value.Settings.Count, Result: WriterHalf.Value.Compare(writer)),
            (Count: IdentityHalf.Value.Settings.Count, Result: IdentityHalf.Value.Compare(identity)),
        };
        if (halves.All(h => h.Result.Missing.Count == 0))
            return new EvidenceSelectionStatus(EvidenceSelectionOutcome.Complete, []);
        if (!halves.Any(h => h.Result.Matched * 2 > h.Count))
            return new EvidenceSelectionStatus(EvidenceSelectionOutcome.None, []);
        return new EvidenceSelectionStatus(EvidenceSelectionOutcome.Partial, [.. halves.SelectMany(h => h.Result.Missing)]);
    }
}
