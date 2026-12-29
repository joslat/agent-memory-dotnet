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

    /// <summary>The identity switches passed to the run that the preset arm does not apply, by their command-line names.</summary>
    public static IReadOnlyList<string> IgnoredUnderPreset(bool confirmPlacesAndThings, bool decideStoredFactEnds,
        bool fileFactsByNameWord) =>
    [
        .. confirmPlacesAndThings ? ["--identity-confirm-places-things"] : Array.Empty<string>(),
        .. decideStoredFactEnds ? ["--identity-fact-ends"] : Array.Empty<string>(),
        .. fileFactsByNameWord ? ["--identity-file-by-name"] : Array.Empty<string>(),
    ];
}
