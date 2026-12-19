namespace AgentMemory.Abstractions.Options;

/// <summary>
/// Controls evidence-based identity. Its defaults are the configuration measured in the identity benchmarks (2026-11):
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
    /// ORGANIZATION where the backend supports its context-turn lookup, as measured. A rule set here always wins.
    /// </summary>
    public IDictionary<string, EntityIdentityPolicy> Policies { get; set; } =
        new Dictionary<string, EntityIdentityPolicy>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// IBP-2, first step; opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) also lets checked
    /// contextual evidence, a checked writer reference or the adjudicator's quoted verdict, confirm a place (LOCATION) or a
    /// thing (OBJECT). No context-rooted review is added for them, and the store-aware writer's references to a stored place
    /// or thing are still left out. Vetoes, host keys and ambiguity rules still apply. Off by default: on for a day, it was
    /// turned off again after two wrong merges began on places and things the adjudicator confirmed (who's-who v5, 28 Nov
    /// 2026); places and things need a namesake guard first.
    /// </summary>
    public bool ConfirmPlacesAndThings { get; set; }

    /// <summary>
    /// ER-REFUSE-TO-ASK; opt-in. The store-aware writer may say a mention is a stored entity it was shown, and its contract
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
    /// ER-JOIN-EXACT; opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) sets
    /// <see cref="EntityIdentityPolicy.JoinSoleExactNameCandidate"/> for things (OBJECT): a mention whose only candidate, once
    /// every lookup is in, has its type and its exact name, a proper name, joins that candidate with no model call. Replayed
    /// on the stored benchmark runs of four conversations, the rule joined things 140 times right and never wrong; on two
    /// paid runs of the sealed benchmark it joined 12 things there that were left pending before, none wrong. Places
    /// (LOCATION; 126 right, 2 wrong in the replay) and events (EVENT; a wrong join on the paid runs) are left out; a host
    /// may still set the policy for any type itself. Off by default.
    /// </summary>
    public bool JoinExactNameThings { get; set; }

    /// <summary>
    /// Opt-in. When set, <see cref="ApplyConversationalPolicies"/> (and automatic mode) lets a person mention that names
    /// exactly one stored person in full join that person with no model call:
    /// <see cref="EntityIdentityPolicy.JoinSoleExactNameCandidate"/> and
    /// <see cref="EntityIdentityPolicy.ExactNameIgnoresProximityCandidates"/> for PERSON. Name evidence decides; a
    /// differently named person mentioned in a nearby turn no longer makes the name ambiguous. Two holders of the name, a
    /// nominee sharing it, an explicit namesake introduction, a statement that is hedged or doubts who is meant, and every
    /// veto still hold the decision open. Like any host
    /// policy that joins people, it replaces the sentence-specific person confirmations, which run only while it is off.
    /// Off by default.
    /// </summary>
    public bool LinkPeopleByExactName { get; set; }

    /// <summary>
    /// Opt-in, with <see cref="LinkPeopleByExactName"/>. Doubt about what a person did is not doubt about who they are: a
    /// hedged statement ("maybe", "apparently", "if memory serves") no longer keeps a name-only person link waiting, so
    /// no waiting copy of the person is left to block later mentions. The doubt stays with the claim. A hedged correction
    /// never retires the claim it targets; with <see cref="ExtractionOptions.RetireWriterTargetedCorrections"/> the
    /// declined pair is recorded as unresolved, and recall withholds both of its live claims, and every recalled turn
    /// holding either, until a later statement settles it. Doubt about who is meant, a disputed correction and a namesake
    /// introduction still keep the link waiting. Off by default.
    /// </summary>
    public bool SeparateClaimDoubtFromIdentity { get; set; }

    /// <summary>
    /// LINK-FACT-ENDS; opt-in. A store-aware writer is shown a bounded set of stored entities, so a fact naming a stored
    /// person it was not shown reaches the store as text, with no identity decision on that name (on the strategy's
    /// measurements, a third of the named, held, unlinked mentions). When set, the extraction stage looks up each fact end
    /// that the message says whole, that is a proper name, not the user and no mention of the turn: when exactly one live
    /// person, organisation or place of the owner holds that exact name, the end becomes an implied, gated mention of it,
    /// which the gated reader decides (only its "same" confirms; anything else drops the mention, never a new identity).
    /// At most four a turn, one owner-scoped name read each. Needs the identity adjudicator (the reader). Off by default.
    /// </summary>
    public bool DecideStoredFactEnds { get; set; }

    /// <summary>
    /// READ-RECORDS; opt-in, with <c>LlmExtractionOptions.MemoryWriterUnresolvedMentions</c>. A name the scan finds in the
    /// message, that fits live stored entities of the owner and that no decision of the turn covers, is kept today as an
    /// unresolved-mention record and decided by nobody. When set, each such scanned record becomes an implied, gated
    /// mention of its first candidate, which the gated reader decides: only its "same", under the type's policy, confirms
    /// it as the turn's decision and leaves no record; anything else keeps the record as it was, never a new identity.
    /// At most eight a turn (the record cap) and the gated reader's own budget. Needs the identity adjudicator (the
    /// reader). Off by default: requests, decisions and records are unchanged.
    /// </summary>
    public bool ReadUnresolvedMentions { get; set; }

    /// <summary>
    /// Observe a previously unseen person named only in quoted facts of a single user statement.
    /// The statement must directly identify the person as the holder of a role and describe one
    /// to four actions of that person. Coordinated actions require complete, matching quotes.
    /// Off by default, with no added matching, identity lookup, embedding or write. On, at most one
    /// additional observation uses the normal candidate checks, which may embed the name for lookup.
    /// The new observation has no stored embedding. Never adjudicates or confirms a previous identity.
    /// The source must be new unless <see cref="ObserveRoleHoldersForConfirmedSources"/> is also set.
    /// Requires the store-aware writer and an owner-only scope with Neo4j identity evidence, no
    /// host identity provider and no automatic sole-name join for people.
    /// </summary>
    public bool ObserveQuotedRoleHolders { get; set; }

    /// <summary>
    /// Observe omitted people in one new, fully quoted family introduction
    /// with a literal action. The first description can introduce one of
    /// several relatives by name. Uses bounded name checks and the owner transaction.
    /// No identity can be joined by this option. Off by default, with no added
    /// reads, proposal, embedding, adjudication, writer prompt or storage change.
    /// </summary>
    public bool ObserveQuotedFamilyIntroductions { get; set; }

    /// <summary>
    /// Observe one or two omitted people in a fully quoted standalone family declaration.
    /// Requires a single owner-only writer statement with two previously unseen full names.
    /// Uses bounded name checks and the owner transaction. It cannot confirm an existing person.
    /// Off by default. Off adds no matching, reads, calls, writes or prompt changes.
    /// </summary>
    public bool ObserveQuotedFamilyDeclarations { get; set; }

    /// <summary>
    /// Allow a new role holder when the source has already been confirmed.
    /// Requires <see cref="ObserveQuotedRoleHolders"/>. A bounded lookup checks
    /// prior live evidence. Both facts must quote the same occurrence of the
    /// holder's name within a supported assertion. Off by default with
    /// no extra matching, reads, embeddings, writes or prompt changes.
    /// </summary>
    public bool ObserveRoleHoldersForConfirmedSources { get; set; }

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
    /// Allow a single pending person to be identified by a qualifying clause
    /// repeating an independently bound current action or naming both people
    /// in an established relationship. The latter requires an original
    /// introduction with a bound activity, and reads both endpoints and
    /// their competing names before confirmation. An introductory description
    /// set off by punctuation can support a later explicit role when both
    /// original facts cite the entire statement. Requires an owner-only
    /// scope and contextual confirmation. Verifying a supported action includes
    /// one bounded read for conflicting non-person names under this owner.
    /// A single current message may have read-only history alongside it.
    /// Only that message can supply the new fact's source or qualification.
    /// Off by default, with no additional
    /// query, change of decision, prompt or model call when disabled.
    /// </summary>
    public bool ConfirmPeopleByPriorFact { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/>, allow an explicit family
    /// role to identify a returning actor whose activity appears in a
    /// directly attached "who" clause. Requires both named people, the
    /// complete current message and a previously filed relationship.
    /// Off by default. Off adds no matching, reads, writes or prompt bytes.
    /// </summary>
    public bool ConfirmPeopleByRelativeClause { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/>, allow a reference to
    /// both people from the other side of a family relationship. Require
    /// an independently verified earlier relationship and activity and a
    /// single supported actor. Never add an inferred relationship.
    /// Off by default. Off adds no matching, reads, calls or prompt changes.
    /// </summary>
    public bool ConfirmPeopleByReciprocalRole { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/>, verify an explicit reference to the same
    /// named relative in the immediately preceding user message in one conversation.
    /// Require both original people, their relationship and a different verified action,
    /// unless <see cref="ConfirmPeopleByFamilyDeclaration"/> supplies a verified standalone
    /// declaration. The reference alone can only identify a new action.
    /// With both options, an explicit return to the same named relationship,
    /// including the speaker identifying the relative they just mentioned,
    /// also needs independent confirmation of the repeated source person.
    /// With both options and role-based writer corrections, an exact withdrawal after a
    /// fully named action can refer to the same person across three consecutive statements,
    /// including an explicit return that independently confirms both names.
    /// A correction naming the relationship and the actor can omit the old value if
    /// the preceding action has just one eligible claim and names both people or
    /// identifies the actor as the same relative through a verified declaration.
    /// In the latter case the correction must independently confirm the source by full name.
    /// With explicit subject corrections required, a correction contrasting the exact
    /// old and new objects may omit the role if the intervening assertion named both
    /// people. This adds a bounded lookup for a unique current role before verification.
    /// Off by default. Off adds no matching, reads, calls or prompt changes.
    /// </summary>
    public bool ConfirmPeopleByPreviousRole { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/>, verify an explicit return
    /// through both original bindings of a standalone family declaration.
    /// An introduction can name a relative without claiming uniqueness.
    /// A competing live holder still blocks the subsequent confirmation.
    /// Adds bounded reads for the declaration, names and conflicting roles.
    /// Off by default. Off adds no matching, reads, calls or prompt changes.
    /// </summary>
    public bool ConfirmPeopleByFamilyDeclaration { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/> and <see cref="DeferUncertainPersonReferences"/>,
    /// also verify the earlier introduction and activity when a contextual decision
    /// cites both complete messages and selects the same person for a named role.
    /// Keep the original citations and record the independent proof for recall.
    /// Off by default. Disabled adds no query or model call and changes no prompt,
    /// decision or stored evidence.
    /// </summary>
    public bool PreservePriorFactOnAgreement { get; set; }

    /// <summary>
    /// With <see cref="ConfirmPeopleByPriorFact"/>, preserve a separately verified
    /// introduction when one user statement repeats its exact directed role and
    /// adds a new activity. Record a proven repetition on the new decision. With
    /// a confirmed source and an unresolved or separate holder, retain an eligible
    /// competing assertion as a separate relationship observation. A live competing
    /// assertion prevents verification through the original role. The original role
    /// keeps its source, bindings, confidence and mention count. For a
    /// verified return or a competing assertion, two precise quotes may meet
    /// on a single full name in a possessive role statement. A literal,
    /// fully quoted repetition can protect an existing role even where its
    /// wording cannot identify a person. For an eligible collision, an incomplete
    /// citation outside that verified overlap fails the entire
    /// write. Apply identity-evidence through v8 to protect retries of
    /// verified repeats after activity deletion. A single plain, untimed
    /// activity add naming the role and both people can also cost one
    /// locked lookup. Skip a duplicate that would overwrite a separate
    /// statement's bound citation. With <see cref="DeferUncertainPersonReferences"/>,
    /// also check an uncertain or pending full-name observation, including
    /// a different person with the same name and activity. On collision,
    /// the new observation keeps its source but gets no new fact binding.
    /// The skip persists for a retry of the same observation. It confers no identity or
    /// correction authority. Off by default.
    /// Disabled adds no query, changes no write or prompt and calls no model.
    /// </summary>
    public bool PreserveRepeatedRoles { get; set; }

    /// <summary>
    /// Hold a pending full-name person reference for review when its current sentence
    /// contains signs of uncertainty, quotation, denial or a competing named
    /// actor for a literal subject action. Also check an adjacent disclaimer
    /// about a proposed correction and a writer citation consisting of a
    /// different candidate's full name. Applies to explicit and
    /// implied writer references and to pending names without a reference
    /// before model adjudication. A refused implied reference is dropped as usual.
    /// This English-language check does not override deterministic confirmations.
    /// Off by default, with no extra source scan, query, prompt or model call.
    /// </summary>
    public bool DeferUncertainPersonReferences { get; set; }

    /// <summary>
    /// Leave a pending person for review if the entire user message consists of
    /// a full name and one simple action. Applies before contextual adjudication
    /// to owner-only mentions without a writer reference or host identity evidence.
    /// A reviewer can still identify the actor later. Off by default, with no
    /// extra source scan, changed prompt, database query or model call when off.
    /// </summary>
    public bool DeferBarePersonActions { get; set; }

    /// <summary>
    /// AREAS-P1-FILE; opt-in, for the store only. Today a fact is placed with an identity only where its subject or object
    /// is the decided name (a binding). When set, each fact of a turn is also filed under the turn's identity decision whose
    /// name it says: a word of three letters or more of the decision's name (without a possessive's owner or the place it is
    /// in) that the fact's words hold and no other identity decided in that turn holds. Filings are kept apart from
    /// bindings, on the fact (<c>identity_name_filings</c>, the deciding decision ids): no decision, binding, entity, alias
    /// or relationship changes, and nothing recall, the writer or the reader reads today returns them. They leave with their
    /// fact; the owner export does not carry them yet, so an imported copy starts without filings. Measured on seven stored runs: facts placed with an identity 59.0% to
    /// 75.1%, 3 of 1,453 filings the answer key contradicts, the needed facts reachable from the asked identity 34.3% to
    /// 42.9% (paired). Off by default.
    /// </summary>
    public bool FileFactsByNameWord { get; set; }

    /// <summary>
    /// The measured conversational policy set (Identity Lifecycle Benchmark, 2026-11): EVENT, PERSON and ORGANIZATION may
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
        if (LinkPeopleByExactName)
        {
            var current = Policies.TryGetValue("PERSON", out var existing) && existing is not null ? existing : new EntityIdentityPolicy();
            Policies["PERSON"] = current with
            {
                JoinSoleExactNameCandidate = true, ExactNameIgnoresProximityCandidates = true,
                ExactNameIgnoresClaimHedges = SeparateClaimDoubtFromIdentity
            };
        }
        return this;
    }

    private static readonly string[] ConversationalTypes = ["EVENT", "PERSON", "ORGANIZATION"];
    private static readonly string[] PlaceAndThingTypes = ["LOCATION", "OBJECT"];
    private static readonly string[] ExactNameJoinTypes = ["OBJECT"];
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
    /// ER-JOIN-EXACT. A mention left for review whose only candidate, once every lookup is in, has this type and the
    /// mention's exact name (whitespace and case aside), and whose name has a capitalised word other than "The", "A", "An",
    /// "Of" or "And", is that candidate: confirmed with the reason <c>exact_name_sole_candidate</c>, with no model call. Two
    /// candidates of that name, a rival found by any lookup, a compatible but different type, incomplete evidence or a
    /// veto stop it. For people an explicit namesake introduction in the current source also stops it.
    /// Default false. <see cref="IdentityResolutionOptions.JoinExactNameThings"/> sets it for things.
    /// </summary>
    public bool JoinSoleExactNameCandidate { get; init; }
    /// <summary>
    /// With <see cref="JoinSoleExactNameCandidate"/>: a candidate nominated only because it was observed in a nearby
    /// context turn (<see cref="ReviewContextRootedCandidates"/>), whose name neither equals, holds nor is held by the
    /// mention's name, is not a rival of the exact-name holder. Proximity says nothing about which named person is meant.
    /// A nominee that shares the name, two holders of the name, an explicit namesake introduction and every veto still
    /// stop the join. Default false, and not written into stored decisions while false.
    /// <see cref="IdentityResolutionOptions.LinkPeopleByExactName"/> sets it for people.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExactNameIgnoresProximityCandidates { get; init; }

    /// <summary>
    /// With <see cref="ExactNameIgnoresProximityCandidates"/>: a statement that hedges a claim about the person no longer
    /// keeps the name-only join waiting. Doubt about who is meant, a disputed correction and a namesake introduction still
    /// do. Default false, and not written into stored decisions while false.
    /// <see cref="IdentityResolutionOptions.SeparateClaimDoubtFromIdentity"/> sets it for people.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExactNameIgnoresClaimHedges { get; init; }
}
