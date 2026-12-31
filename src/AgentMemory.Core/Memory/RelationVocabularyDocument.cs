using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentMemory.Core.Memory;

/// <summary>One canonical relation, its provenance, and the forms a question may use for it.</summary>
/// <remarks>
/// Settable rather than init-only, here and on <see cref="RelationVocabularyDocument"/>: generated serializer metadata
/// (<see cref="RelationVocabularyJsonContext"/>) assigns every init-only property, null for one the JSON omits, which
/// would replace the empty defaults below; a settable property is assigned only when present, as reflection does.
/// </remarks>
internal sealed class RelationVocabularyEntry
{
    /// <summary><c>event</c> or <c>state</c>.</summary>
    /// <remarks>
    /// The split is not decorative. schema.org models actions and has no vocabulary for the
    /// state/identity relations that carry 44.7% of this corpus's fact mass, so the two families are
    /// seeded from different sources and reviewed against different expectations.
    /// </remarks>
    [JsonPropertyName("family")]
    public string Family { get; set; } = "event";

    /// <summary>Where the relation came from, e.g. <c>schema.org:BuyAction</c>, <c>wikidata:P108</c>.</summary>
    /// <remarks>Licence provenance ships with the package; it is part of the artifact, not a footnote.</remarks>
    [JsonPropertyName("sources")]
    public IReadOnlyList<string> Sources { get; set; } = [];

    [JsonPropertyName("surfaceForms")]
    public IReadOnlyList<string> SurfaceForms { get; set; } = [];

    /// <summary>
    /// Forms that are expansion targets but must never trigger retrieval from a question.
    /// </summary>
    /// <remarks>
    /// Surface forms carry two jobs at once: they decide what a question retrieves, and they are the
    /// stored predicate keys expansion fetches. The copulas need the second and are actively harmful
    /// in the first — <c>was</c>, <c>had</c> and <c>have</c> appear in almost every question a person
    /// asks, and each one would expand <c>is</c>, which is 26% of the measured graph, exhausting the
    /// shared budget before any correct relation is reached. Deleting them is not an option either,
    /// because facts really are stored under them.
    /// </remarks>
    [JsonPropertyName("storedOnly")]
    public IReadOnlyList<string> StoredOnly { get; set; } = [];

    /// <summary>
    /// <c>single</c> when a subject can hold only one live value for this relation; anything else
    /// (including absence) means many.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Read only by write-time supersession, and <b>defaulting to many is the safety property</b>. A
    /// subject can like several things, own several things, and attend several events; superseding on
    /// a repeated predicate would silently drop "likes coffee" the moment "likes tea" arrived. Every
    /// event relation is additive by nature, and most state relations are too, so declaring the
    /// functional handful is far safer than declaring the multi-valued majority and getting one wrong.
    /// </para>
    /// <para>
    /// Authored here, beside the relation itself, rather than as a list in code: it is a judgement
    /// about each relation's meaning, it will be argued with, and it belongs where a reviewer reads
    /// the relation. <c>cardinalityWhy</c> carries the argument. Not part of the vocabulary
    /// fingerprint — that hashes canonical names against surface forms, which decide what is stored
    /// and retrieved — so annotating it changes nothing that is stored or retrieved.
    /// </para>
    /// </remarks>
    [JsonPropertyName("cardinality")]
    public string? Cardinality { get; set; }

    /// <summary>
    /// 36.4. The state relation this event also states, with the same subject and object: "moved to X" entails
    /// "lives in X". Read only by write-time supersession, which writes the entailed state so that it replaces
    /// the previous value of that state. <c>entailsWhy</c> carries the argument.
    /// </summary>
    [JsonPropertyName("entails")]
    public string? Entails { get; set; }

    /// <summary>
    /// 36.4. The stored forms that state this single-valued relation's CURRENT value, and so replace each other:
    /// "works for" replaces "works at"; "worked at" (history) and "used to work in" are not listed, so they neither
    /// replace nor are replaced. Absent, a value replaces only a value stored under its own predicate.
    /// </summary>
    [JsonPropertyName("presentForms")]
    public IReadOnlyList<string> PresentForms { get; set; } = [];

    /// <summary>
    /// 36.4. The forms of this event that entail <see cref="Entails"/>: "moved to" does, "moving to" (not yet) does not.
    /// </summary>
    [JsonPropertyName("entailsFrom")]
    public IReadOnlyList<string> EntailsFrom { get; set; } = [];

    /// <summary>
    /// The entity type the object must have for <see cref="Entails"/> to hold (<c>LOCATION</c> for "moved to"),
    /// or null for always. An object the extraction did not type does not entail.
    /// </summary>
    [JsonPropertyName("entailsWhen")]
    public string? EntailsWhen { get; set; }
}

internal sealed class RelationVocabularyDocument
{
    private static readonly Lazy<RelationVocabularyDocument> Cached = new(Parse);

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("retired")]
    public IReadOnlyList<string> Retired { get; set; } = [];

    /// <summary>
    /// Relations the extractor may write but a question must never expand wholesale, each with its
    /// reason.
    /// </summary>
    /// <remarks>
    /// They remain reachable by top-K similarity; what they are exempt from is <i>expansion</i>. The
    /// copulas would otherwise flood a fixed budget with almost no meaning per fact — the J1.6 build
    /// measured `has` absorbing 518 facts. Declared explicitly rather than left implicit in
    /// <c>storedOnly</c>, so the asymmetry is a recorded decision instead of an accident.
    /// </remarks>
    [JsonPropertyName("expansionExempt")]
    public IReadOnlyDictionary<string, string> ExpansionExempt { get; set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// 36.4. Predicate prefixes that name a single-valued relation per thing: <c>favourite</c> makes
    /// "favourite band" single-valued and "favourite food" another single-valued relation. Each with its reason.
    /// </summary>
    [JsonPropertyName("singleValuedPrefixes")]
    public IReadOnlyDictionary<string, string> SingleValuedPrefixes { get; set; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    [JsonPropertyName("canonical")]
    public IReadOnlyDictionary<string, RelationVocabularyEntry> Canonical { get; set; } =
        new Dictionary<string, RelationVocabularyEntry>(StringComparer.Ordinal);

    /// <summary>The reviewed vocabulary, parsed once.</summary>
    /// <remarks>
    /// Embedded rather than read from disk: this ships as a NuGet package, so a file dependency would
    /// be a deployment hazard and would add a startup I/O failure mode to a library. Parsed once into
    /// immutable structures, after which lookups are O(1) forever.
    /// </remarks>
    internal static RelationVocabularyDocument Load() => Cached.Value;

    private static RelationVocabularyDocument Parse()
    {
        const string ResourceName = "AgentMemory.Core.Memory.relation-vocabulary.json";
        var assembly = typeof(RelationVocabularyDocument).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"The relation vocabulary resource '{ResourceName}' is missing from {assembly.GetName().Name}. " +
                "It must be embedded, not shipped alongside.");

        // Generated metadata only where a host switched reflection-based serialization off (the Native AOT speech
        // library); every other host runs the call it always has.
        var document = (JsonSerializer.IsReflectionEnabledByDefault
                ? JsonSerializer.Deserialize<RelationVocabularyDocument>(
                    stream,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                : JsonSerializer.Deserialize(stream, RelationVocabularyJsonContext.Default.RelationVocabularyDocument))
            ?? throw new InvalidOperationException("The relation vocabulary resource is empty.");

        if (document.Canonical.Count == 0)
            throw new InvalidOperationException("The relation vocabulary declares no relations.");

        return document;
    }
}
