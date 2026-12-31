using System.Diagnostics.CodeAnalysis;

namespace AgentMemory.Abstractions.Options;

/// <summary>
/// Controls evidence-based identity. Its defaults are the configuration evaluated on internal identity conversations:
/// 4 candidates, 2 second opinions of 1,024 tokens within 45 seconds and 4 context turns; automatic mode adds the
/// conversational policies. Off means no new queries, decisions or model calls.
/// </summary>
public sealed class IdentityResolutionOptions
{
    /// <summary>
    /// <c>null</c> (the default): evidence-based identity runs wherever the store-aware writer runs on a backend with
    /// identity storage (Neo4j), and the previous resolver runs everywhere else. The previous resolver can merge different
    /// things that share a name; the memory tiers line, logged on the first write, says which one runs and why.
    /// <c>true</c>: always on (a backend without identity storage then fails at startup). <c>false</c>: the previous
    /// resolver, exactly as before.
    /// </summary>
    public bool? Enabled { get; set; }
    /// <summary>Maximum candidates fetched and considered per mention, before contextual work.</summary>
    public int MaxCandidates { get; set; } = 4;
    /// <summary>Maximum accepted entity observations in one ingestion; excess input fails before persistence.</summary>
    public int MaxMentionsPerIngestion { get; set; } = 64;
    /// <summary>Maximum UTF-8 bytes of source context sent to an adjudicator.</summary>
    public int MaxContextUtf8Bytes { get; set; } = 8_192;
    /// <summary>Maximum contextual model calls in one ingestion.</summary>
    public int MaxAdjudicationsPerIngestion { get; set; } = 2;
    /// <summary>Requested output-token cap per contextual call.</summary>
    public int AdjudicatorMaxOutputTokens { get; set; } = 1_024;
    /// <summary>Maximum time allowed for one contextual call.</summary>
    public TimeSpan AdjudicationTimeout { get; set; } = TimeSpan.FromSeconds(45);
    /// <summary>
    /// While identity runs, at least this many earlier turns are read (never extracted from) before each extraction, so a
    /// follow-up ("the cutover") can reach what was just said ("the go-live"). A larger
    /// <c>ExtractionOptions.ExtractionContextTurns</c> wins; 0 adds none. Between 0 and 32.
    /// </summary>
    public int ContextTurns { get; set; } = 4;

    /// <summary>
    /// In the built-in extraction pipeline, require one live stored user message
    /// and matching access to the owner's private evidence for explicit ConversationTurn
    /// requests. Load earlier context from the same owner's recent session page and
    /// verify any explicit context against it before the writer sees it. Requires active
    /// identity resolution and an owned message reader. Out-of-page or disputed messages
    /// fail the request. Off by default, with no change to reads, prompts or scope.
    /// </summary>
    public bool UseOwnerOnlyConversationEvidence { get; set; }
    /// <summary>
    /// Rules keyed by entity type. A type without a rule uses conservative review-only defaults, except in automatic mode
    /// (<see cref="Enabled"/> null), which uses <see cref="ApplyConversationalPolicies"/> for EVENT, PERSON and
    /// ORGANIZATION where the backend supports its context-turn lookup. A rule set here always wins.
    /// </summary>
    public IDictionary<string, EntityIdentityPolicy> Policies { get; set; } =
        new Dictionary<string, EntityIdentityPolicy>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) also lets checked
    /// contextual evidence, a checked writer reference or the adjudicator's quoted verdict, confirm a place (LOCATION) or a
    /// thing (OBJECT). No context-rooted review is added for them, and the store-aware writer's references to a stored place
    /// or thing are still left out. Vetoes, host keys and ambiguity rules still apply. Off by default: in internal evaluation it caused
    /// wrong merges of places and things the adjudicator confirmed, so places and things need a namesake guard first.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool ConfirmPlacesAndThings { get; set; }

    /// <summary>
    /// Opt-in. The store-aware writer may say a mention is a stored entity it was shown, and its contract
    /// turns that reference away when the mention's text does not use the stored name. The mention then reached identity
    /// with no link to that entity, and since the names differ the name lookup seldom found it: a new identity, a split.
    /// When set, identity adds that stored entity to the mention's candidates, held for review, so the identity
    /// adjudicator is asked about it. The reference alone never confirms anything: only the adjudicator's quoted "same",
    /// where the type policy allows contextual confirmation, as for any other candidate held for review; cannot-link rules
    /// still refuse it and a quoted "different" withdraws it. Costs one bounded read by id and possibly an adjudication call
    /// per such mention, and needs a backend with <c>WriterOfferedLookup</c>. Off by default: nothing is read or asked.
    /// </summary>
    public bool OfferRefusedWriterReferences { get; set; }

    /// <summary>
    /// Opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) sets
    /// <see cref="EntityIdentityPolicy.JoinSoleExactNameCandidate"/> for things (OBJECT): a mention whose only candidate, once
    /// every lookup is in, has its type and its exact name, a proper name, joins that candidate with no model call. On internal evaluation
    /// conversations the rule joined things correctly. Places (LOCATION) and events (EVENT) are left out because
    /// wrong joins were seen there; a host
    /// may still set the policy for any type itself. Off by default.
    /// </summary>
    public bool JoinExactNameThings { get; set; }

    /// <summary>
    /// Opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) sets
    /// <see cref="EntityIdentityPolicy.ReviewNameWordContainment"/> for people and organisations (PERSON, ORGANIZATION): a
    /// stored candidate whose name holds every word of the mention's name, or whose every word the mention's name holds
    /// ("Ana" and "Ana Lopez"), is held for review instead of being dropped for a low spelling score. In internal evaluation conversations,
    /// almost all identities split across two entities shared a name word with the earlier one and none
    /// had the same name. Review only: the contextual adjudicator decides, vetoes and cannot-link rules still apply, and
    /// more review can mean more adjudication calls (bounded by <see cref="MaxAdjudicationsPerIngestion"/>). Off by default.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool ReviewNameWordContainment { get; set; }

    /// <summary>
    /// Opt-in. A store-aware writer is shown a bounded set of stored entities, so a fact naming a stored
    /// person it was not shown reaches the store as text, with no identity decision on that name. When set, the extraction stage looks up each fact end
    /// that the message says whole, that is a proper name, not the user and no mention of the turn: when exactly one live
    /// person, organisation or place of the owner holds that exact name, the end becomes an implied, gated mention of it,
    /// which the gated reader decides (only its "same" confirms; anything else drops the mention, never a new identity).
    /// At most four a turn, one owner-scoped name read each. Needs the identity adjudicator (the reader). Off by default.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool DecideStoredFactEnds { get; set; }

    /// <summary>
    /// Opt-in. Most mentions a store leaves unlinked sit in a turn whose fact names a person the store already
    /// holds while no identity decision covers that turn. When set, each fact end of the turn that is not the user and that no mention of the turn holds
    /// is read by its words (a possessive's owner and a common noun's place left out: "Lucia's brother" names the brother) and
    /// matched against the owner's live people, organisations and places: when exactly one holds a name (or alias) whose every
    /// word is in the end, and the store has not seen that name disputed (an owned unresolved-mention record the reader
    /// refused as a different or unsure person, said with that whole name), the end becomes an implied, non-gated mention of
    /// it, which identity re-checks as any writer reference (vetoes, the quote, the type policy) and keeps only as a
    /// confirmation, so it binds only where the type's policy allows contextual confirmation
    /// (<see cref="ApplyConversationalPolicies"/>). No model call; one fitting read per end (at most eight a turn) and one dispute read per turn. Two
    /// holders, no holder, an end that says more than the stored name or alias, or a dispute bind nothing. Takes precedence over <see cref="DecideStoredFactEnds"/>. Needs a backend
    /// that keeps unresolved-mention records (<c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>); one that cannot
    /// tell disputes binds nothing, and so does a write that keeps no records (its writer listed no names: with the writer
    /// option off, no dispute could ever be seen). Off by default.
    /// </summary>
    public bool BindStoredFactEnds { get; set; }

    /// <summary>
    /// Opt-in, with <c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>. A name the scan finds in the
    /// message, that fits live stored entities of the owner and that no decision of the turn covers, is kept today as an
    /// unresolved-mention record and decided by nobody. When set, each such scanned record becomes an implied, gated
    /// mention of its first candidate, which the gated reader decides: only its "same", under the type's policy, confirms
    /// it as the turn's decision and leaves no record; anything else keeps the record as it was, never a new identity.
    /// At most eight a turn (the record cap) and the gated reader's own budget. Needs the identity adjudicator (the
    /// reader). Off by default: requests, decisions and records are unchanged.
    /// </summary>
    public bool ReadUnresolvedMentions { get; set; }

    /// <summary>
    /// Opt-in. Where the gated reader decides a name (a writer's gated reference, or a scanned record with
    /// <see cref="ReadUnresolvedMentions"/>) and the store holds two or more things of a comparable kind under it, the reader
    /// chooses among all of them, each shown only by the message it was first said in, instead of judging the held one
    /// alone, and may answer "cannot tell". Only a sure pick confirms, under the same checks (a live candidate, the owner's
    /// own, the type policy), and a pick of another candidate moves the link to it. One reader call as before. Off by
    /// default: requests and decisions are unchanged.
    /// </summary>
    public bool PlaceSharedNames { get; set; }

    /// <summary>
    /// Opt-in. A gated reference (the writer used a stored person's exact name, and the message says it) that the identity
    /// reader judges to be a different person is kept as its own mention, instead of being dropped with no decision. It is
    /// written as the pending path writes any undecided mention: a new identity of that name with an open proposal to the
    /// stored one, and the turn's facts that name it bound to the new identity. Nothing is merged or closed, and the reader's
    /// verdict stays in the decision's diagnostics. Other refusals (unsure, needs review, not a candidate) are unchanged.
    /// Off by default: decisions, bindings and records are unchanged.
    /// </summary>
    public bool KeepMentionsJudgedDifferent { get; set; }

    /// <summary>
    /// Keep a reviewable observation when a user explicitly distinguishes a person named in
    /// a fact from an existing person of the same full name. A subsequent fact cannot safely
    /// treat the original as the only person with that name. Off by default with no extra
    /// checks, calls or writes. Requires the store-aware writer and owner-only Neo4j identity
    /// evidence. May plan one additional mention (including candidate embedding if configured)
    /// and verify the source and live names at commit. Never asks a model to settle the match.
    /// </summary>
    public bool RetainDistinctPersonMentions { get; set; }

    /// <summary>
    /// Opt-in, for the store only. Today a fact is placed with an identity only where its subject or object
    /// is the decided name (a binding). When set, each fact of a turn is also filed under the turn's identity decision whose
    /// name it says: a word of three letters or more of the decision's name (without a possessive's owner or the place it is
    /// in) that the fact's words hold and no other identity decided in that turn holds. Filings are kept apart from
    /// bindings, on the fact (<c>identity_name_filings</c>, the deciding decision ids): no decision, binding, entity, alias
    /// or relationship changes, and nothing recall, the writer or the reader reads today returns them. They leave with their
    /// fact; the owner export does not carry them yet, so an imported copy starts without filings. On internal evaluation conversations it placed more facts with an
    /// identity and made more of the needed facts reachable from the asked identity, with very few wrong filings. Off by default.
    /// </summary>
    public bool FileFactsByNameWord { get; set; }

    /// <summary>
    /// The held-record pass: at a session's end, decides the unresolved-mention records the session left held and
    /// links a pick. Off by default (<see cref="HeldRecordPassOptions.Enabled"/>): the service is not registered and nothing
    /// is read, asked or written. Needs <c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c> for records to exist.
    /// </summary>
    public HeldRecordPassOptions HeldRecordPass { get; set; } = new();

    /// <summary>
    /// The copy-join pass: at a session's end, joins each stored one-word copy ("Ana") to the single stored full
    /// name of its type that starts with the word ("Ana Lopez"), when the two were never said in one message. Off by default
    /// (<see cref="CopyJoinPassOptions.Enabled"/>): the service is not registered and nothing is read or written.
    /// </summary>
    public CopyJoinPassOptions CopyJoinPass { get; set; } = new();

    /// <summary>
    /// The new-person review: at a session's end, each person the session stored as new is put to a reader
    /// with the session and the owner's earlier people, and joins the one the reader recognises. Off by default
    /// (<see cref="NewPersonReviewOptions.Enabled"/>): the service is not registered and nothing is read, asked or written.
    /// </summary>
    public NewPersonReviewOptions NewPersonReview { get; set; } = new();

    /// <summary>
    /// The whole decision record: a held identity record keeps the candidates weighed for it and its source
    /// messages on the graph, and the held-record pass writes every answer it gives it. Off by default
    /// (<see cref="WholeRecordOptions.Enabled"/>): nothing new is written.
    /// </summary>
    public WholeRecordOptions WholeRecord { get; set; } = new();

    /// <summary>
    /// The said form of each person mention, kept as an <c>IdentityMention</c> on the graph. Off by default
    /// (<see cref="IdentityProofOptions.Enabled"/>): nothing new is read or written.
    /// </summary>
    public IdentityProofOptions Proof { get; set; } = new();

    /// <summary>
    /// The conversational policy set evaluated on internal identity conversations: EVENT, PERSON and ORGANIZATION may
    /// be confirmed by checked contextual evidence (a store-aware writer's stored-entity reference or the adjudicator's
    /// quoted verdict) and nominate same-type entities from the extraction window's context turns for review. Every other
    /// type, places and calendar values included, stays review-only, unless <see cref="ConfirmPlacesAndThings"/> opens places
    /// and things. Vetoes, host keys and ambiguity rules still apply.
    /// Existing policies for those three types keep their other settings. Automatic mode uses this set for any of the three
    /// types left unset. Does not switch identity on or off. Returns this instance.
    /// </summary>
    public IdentityResolutionOptions ApplyConversationalPolicies()
    {
        foreach (var type in ConversationalTypes)
        {
            var current = Policies.TryGetValue(type, out var existing) && existing is not null ? existing : new EntityIdentityPolicy();
            Policies[type] = current with { AllowContextualConfirmation = true, ReviewContextRootedCandidates = true };
        }
        if (ConfirmPlacesAndThings)
            foreach (var type in PlaceAndThingTypes)
            {
                var current = Policies.TryGetValue(type, out var existing) && existing is not null ? existing : new EntityIdentityPolicy();
                Policies[type] = current with { AllowContextualConfirmation = true };
            }
        if (JoinExactNameThings)
            foreach (var type in ExactNameJoinTypes)
            {
                var current = Policies.TryGetValue(type, out var existing) && existing is not null ? existing : new EntityIdentityPolicy();
                Policies[type] = current with { JoinSoleExactNameCandidate = true };
            }
        if (ReviewNameWordContainment)
            foreach (var type in NameWordReviewTypes)
            {
                var current = Policies.TryGetValue(type, out var existing) && existing is not null ? existing : new EntityIdentityPolicy();
                Policies[type] = current with { ReviewNameWordContainment = true };
            }
        return this;
    }

    /// <summary>
    /// The identity Coverage profile evaluated on internal identity conversations: <see cref="ApplyCoverageLimits"/>, <see cref="OfferRefusedWriterReferences"/> and
    /// <see cref="JoinExactNameThings"/> on, then <see cref="ApplyConversationalPolicies"/>. Opt-in: nothing else changes,
    /// and <see cref="ConfirmPlacesAndThings"/> stays as set. Pair it with <c>LlmExtractionOptions.ApplyIdentityCoverage()</c>
    /// (the writer half). Idempotent. Apply explicit overrides after it. Returns this instance.
    /// </summary>
    public IdentityResolutionOptions ApplyCoverageProfile()
    {
        ApplyCoverageLimits();
        OfferRefusedWriterReferences = true;
        JoinExactNameThings = true;
        return ApplyConversationalPolicies();
    }

    /// <summary>
    /// The identity half of the evidence-selection preset (<c>MemoryOptions.CreateEvidenceSelection()</c>): <see cref="ApplyCoverageProfile"/>, then the gated reader reading unresolved-mention
    /// records (<see cref="ReadUnresolvedMentions"/>). Opt-in; register identity adjudication with it. Idempotent. Returns
    /// this instance. Name-word filing (<see cref="FileFactsByNameWord"/>) is not part of it and is left as set: no read
    /// uses a filing, so leaving it off does not change the prompts.
    /// </summary>
    public IdentityResolutionOptions ApplyEvidenceSelection()
    {
        ApplyCoverageProfile();
        ReadUnresolvedMentions = true;
        return this;
    }

    /// <summary>
    /// The identity switch and limits of the Coverage profile, without its option switches or policies:
    /// <see cref="Enabled"/> true, <see cref="MaxCandidates"/> 4, <see cref="MaxAdjudicationsPerIngestion"/> 2,
    /// <see cref="AdjudicatorMaxOutputTokens"/> 1,024 and <see cref="AdjudicationTimeout"/> 45 seconds. Idempotent.
    /// Returns this instance.
    /// </summary>
    public IdentityResolutionOptions ApplyCoverageLimits()
    {
        Enabled = true;
        MaxCandidates = 4;
        MaxAdjudicationsPerIngestion = 2;
        AdjudicatorMaxOutputTokens = 1_024;
        AdjudicationTimeout = TimeSpan.FromSeconds(45);
        return this;
    }

    private static readonly string[] ConversationalTypes = ["EVENT", "PERSON", "ORGANIZATION"];
    private static readonly string[] PlaceAndThingTypes = ["LOCATION", "OBJECT"];
    private static readonly string[] ExactNameJoinTypes = ["OBJECT"];
    private static readonly string[] NameWordReviewTypes = ["PERSON", "ORGANIZATION"];
}

/// <summary>Domain rules for one entity type. Similarity thresholds only select review candidates.</summary>
public sealed record EntityIdentityPolicy
{
    /// <summary>Policy version persisted with identity decisions.</summary>
    public string Version { get; init; } = "1";
    /// <summary>Components of one complete, verified composite key in the same identifier namespace.</summary>
    public IReadOnlyList<string> IdentityProperties { get; init; } = Array.Empty<string>();
    /// <summary>Additional entity-type labels that the host declares compatible with this type.</summary>
    public IReadOnlyList<string> CompatibleTypes { get; init; } = Array.Empty<string>();
    /// <summary>Attribute names eligible as untrusted contextual data; they are not identity proof.</summary>
    public IReadOnlyList<string> ContextProperties { get; init; } = Array.Empty<string>();
    /// <summary>
    /// Exact identity-name/verified-alias comparison. Ordinal by default; only Ordinal or
    /// OrdinalIgnoreCase is supported. A backend must explicitly support a requested comparison.
    /// Candidate review remains broader and never authorises identity by itself.
    /// </summary>
    public StringComparison IdentityNameComparison { get; init; } = StringComparison.Ordinal;
    /// <summary>Optional verified namespace within which the host guarantees name uniqueness.</summary>
    public string? UniqueNameNamespace { get; init; }
    /// <summary>Fuzzy similarity at or above which a candidate can be reviewed; never confirms identity.</summary>
    public double FuzzyReviewThreshold { get; init; } = 0.85;
    /// <summary>Cosine similarity at or above which a candidate can be reviewed; never confirms identity.</summary>
    public double SemanticReviewThreshold { get; init; } = 0.8;
    /// <summary>Context similarity at or above which a candidate can be reviewed; never confirms identity.</summary>
    public double ContextReviewThreshold { get; init; } = 0.8;
    /// <summary>Permit a valid contextual result to confirm; deterministic conflicts still veto it.</summary>
    public bool AllowContextualConfirmation { get; init; }
    /// <summary>
    /// Nominate same-type entities observed in the extraction window's read-only context turns
    /// (<c>ExtractionOptions.ExtractionContextTurns</c>) for review, so a differently named mention of a just-mentioned
    /// entity ("the cutover" after "the go-live") reaches the contextual adjudicator with both turns. Review only, never
    /// confirmation; vetoes still apply. Default false: no context IDs are sent and no extra query runs. Requires a backend
    /// with <c>ContextRootedLookup</c>; costs one bounded query per mention and possibly an adjudication call.
    /// </summary>
    public bool ReviewContextRootedCandidates { get; init; }
    /// <summary>
    /// A mention left for review whose only candidate, once every lookup is in, has this type and the
    /// mention's exact name (whitespace and case aside), and whose name has a capitalised word other than "The", "A", "An",
    /// "Of" or "And", is that candidate: confirmed with the reason <c>exact_name_sole_candidate</c>, with no model call. Two
    /// candidates of that name, a rival found by any lookup, a compatible but different type, incomplete evidence or a
    /// veto stop it. For people an explicit namesake introduction in the current source also stops it.
    /// Default false. <see cref="IdentityResolutionOptions.JoinExactNameThings"/> sets it for things.
    /// </summary>
    public bool JoinSoleExactNameCandidate { get; init; }
    /// <summary>
    /// A same-type candidate whose name holds every word of the mention's name, or whose every word the
    /// mention's name holds (words of letters and digits, case aside, not the same name, the shorter holding a word of three
    /// letters or more: "Ana" and "Ana Lopez", not "Al" and "Al Green", not "Ana" and "Anabel"), is held for review with the
    /// reason <c>name_word_review</c> even when its spelling and meaning scores are under the review thresholds. Review only,
    /// never confirmation. Default false. <see cref="IdentityResolutionOptions.ReviewNameWordContainment"/> sets it for
    /// people and organisations.
    /// </summary>
    [Experimental("AMIDEXP001")]
    public bool ReviewNameWordContainment { get; init; }
}
