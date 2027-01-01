using AgentMemory.Abstractions.Options;

namespace AgentMemory.Scenarios;

/// <summary>
/// PRESET-EQUALITY's identity half (<c>--preset-evidence-selection</c>): the identity writer arm is the library's
/// evidence-selection identity half. An opt-in switch the run passes that the preset leaves off is added on top of it
/// (shared-name placement, fact-end binding, and since 29 Dec 2026 name-word review, NWR-HELD); a switch the preset decides
/// itself is named on the console and not applied.
/// With no such switch the arm is the preset unchanged, so every earlier preset replay stays as it ran. Until 27 Dec 2026
/// <c>--identity-bind-fact-ends</c> was dropped here without a word (FEB-PRESET's wiring check found it).
/// </summary>
internal static class PresetArm
{
    /// <summary>Applies the evidence-selection identity half, then the opt-in additions the run passed.</summary>
    public static IdentityResolutionOptions Identity(IdentityResolutionOptions options, bool placeSharedNames, bool bindFactEnds,
        bool nameWordReview = false)
    {
        options.ApplyEvidenceSelection();
        options.PlaceSharedNames = placeSharedNames;
        options.BindStoredFactEnds = bindFactEnds;
        if (nameWordReview)
        {
            // The conversational policies are idempotent: applied again they only add the name-word review to PERSON and
            // ORGANIZATION.
            options.ReviewNameWordContainment = true;
            options.ApplyConversationalPolicies();
        }
        return options;
    }

    /// <summary>
    /// The recall half: the library's evidence-selection recall options, then the opt-in recall switch the run passed that the
    /// preset leaves off (<c>--one-gate-every-lane</c>). Before this the preset's recall options replaced the run's, and a new
    /// recall switch passed with <c>--preset-evidence-selection</c> changed nothing. With no switch the recall is unchanged.
    /// </summary>
    public static RecallOptions Recall(RecallOptions options, bool oneGateEveryLane) => oneGateEveryLane
        ? options with { Proof = options.Proof with { OneGateEveryLane = true } }
        : options;

    /// <summary>
    /// The closing half (B-FILE-3): the opt-in class-aware close the run passed (<c>--class-aware-close</c>), with closure premises,
    /// which options validation requires of it. Applied to the identity writer arms with and without the preset; neither turns it
    /// on. With no switch the options are returned unchanged.
    /// </summary>
    public static MemoryOptions Closing(MemoryOptions options, bool classAwareClose, bool acrossIdentitiesOnly = false, bool premisesOnly = false)
    {
        if (!classAwareClose && !premisesOnly) return options;
        options.Extraction.ClosurePremises = true;
        // --closure-premises-only: every close records its premise (and its same-person or two-people label); nothing is held.
        if (!classAwareClose) return options;
        options.Extraction.ClassAwareClose = true;
        // CLOSE-ACROSS (--class-aware-close-across-only): only a close between two identities is held.
        if (acrossIdentitiesOnly) options.Extraction.ClassAwareCloseAcrossIdentitiesOnly = true;
        return options;
    }

    /// <summary>
    /// The identity side of <see cref="Closing"/>: identity proof classes (<see cref="IdentityResolutionOptions.Proof"/>), record only.
    /// Without them no link is proved, so a class-aware close would hold every close between two linked people. With no switch the
    /// options are returned unchanged.
    /// </summary>
    public static IdentityResolutionOptions ClosingProof(IdentityResolutionOptions options, bool classAwareClose, bool premisesOnly = false)
    {
        if (classAwareClose || premisesOnly) options.Proof.Enabled = true;
        return options;
    }

    /// <summary>
    /// B4a KEEP-DIFFERENT (<c>--keep-mentions-judged-different</c>): a gated reference the identity reader judged a different person
    /// is kept as its own pending mention instead of being dropped (<see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>).
    /// Applied to the identity writer arms with and without the preset; neither turns it on. With no switch the options are returned
    /// unchanged.
    /// </summary>
    public static IdentityResolutionOptions KeepDifferent(IdentityResolutionOptions options, bool keepMentionsJudgedDifferent)
    {
        if (keepMentionsJudgedDifferent) options.KeepMentionsJudgedDifferent = true;
        return options;
    }

    /// <summary>
    /// The identity switches whose value in the run differs from what the preset itself sets, by their command-line names
    /// (WIRING-AUDIT W11): one the run turns on that the preset leaves off, or one the run leaves off (no flag, no profile)
    /// that the preset turns on. Compared with the preset's own options, so a switch the preset later changes is caught
    /// without editing a list. The defaults of the last three are the preset's, so a caller passing three keeps its meaning.
    /// </summary>
    public static IReadOnlyList<string> IgnoredUnderPreset(bool confirmPlacesAndThings, bool decideStoredFactEnds,
        bool fileFactsByNameWord, bool offerRefusedWriterReferences = true, bool joinExactNameThings = true,
        bool readUnresolvedMentions = true)
    {
        var preset = Identity(new IdentityResolutionOptions(), placeSharedNames: false, bindFactEnds: false);
        var named = new List<string>();
        void Compare(string flag, bool run, bool presets)
        {
            if (run == presets) return;
            named.Add(presets ? $"{flag} (the preset turns it on)" : flag);
        }
        Compare("--identity-confirm-places-things", confirmPlacesAndThings, preset.ConfirmPlacesAndThings);
        Compare("--identity-fact-ends", decideStoredFactEnds, preset.DecideStoredFactEnds);
        Compare("--identity-file-by-name", fileFactsByNameWord, preset.FileFactsByNameWord);
        Compare("--identity-offer-refused-references", offerRefusedWriterReferences, preset.OfferRefusedWriterReferences);
        Compare("--identity-join-exact-names", joinExactNameThings, preset.JoinExactNameThings);
        Compare("--identity-read-records", readUnresolvedMentions, preset.ReadUnresolvedMentions);
        return named;
    }

    /// <summary>
    /// The writer half (WRITER-VIEW's wiring check, 31 Dec 2026): the evidence-selection writer with retries off, then the
    /// opt-in writer additions the run passed (the namesake view, required quotes). Until then the preset arm's writer was the
    /// preset unchanged whatever writer switch the run passed: a dry replay with <c>--writer-namesake-view</c> changed no
    /// request. With no such switch the writer is the preset unchanged, so every earlier preset replay stays as it ran.
    /// </summary>
    public static AgentMemory.Extraction.Llm.LlmExtractionOptions Writer(AgentMemory.Extraction.Llm.LlmExtractionOptions options,
        bool namesakeView, bool requireQuotes = false)
    {
        options.ApplyEvidenceSelection();
        options.MaxRetries = 0;
        if (namesakeView) options.MemoryWriterNamesakeView = true;
        if (requireQuotes) options.MemoryWriterRequireQuotes = true;
        return options;
    }

    /// <summary>
    /// The writer switches whose value in the run differs from what the preset itself sets, by their command-line names: the
    /// preset decides them, so they are named on the console and not applied (as <see cref="IgnoredUnderPreset"/>).
    /// </summary>
    public static IReadOnlyList<string> WriterIgnoredUnderPreset(bool fullNameMentions, bool gatedCandidates, bool unresolvedMentions)
    {
        var preset = new AgentMemory.Extraction.Llm.LlmExtractionOptions().ApplyEvidenceSelection();
        var named = new List<string>();
        void Compare(string flag, bool run, bool presets)
        {
            if (run != presets) named.Add(presets ? $"{flag} (the preset turns it on)" : flag);
        }
        Compare("--writer-full-name-mentions", fullNameMentions, preset.MemoryWriterFullNameMentions);
        Compare("--identity-gated-candidates", gatedCandidates, preset.MemoryWriterGatedCandidates);
        Compare("--memory-writer-unresolved-mentions", unresolvedMentions, preset.MemoryWriterUnresolvedMentions);
        return named;
    }
}
