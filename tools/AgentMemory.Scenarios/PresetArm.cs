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
}
