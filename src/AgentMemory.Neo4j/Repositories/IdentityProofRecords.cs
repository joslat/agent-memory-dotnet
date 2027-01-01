namespace AgentMemory.Neo4j.Repositories;

/// <summary>The closed code lists of the identity proof schema (design 53, section 3.3). Codes, never free text.</summary>
internal static class IdentityProofCodes
{
    internal static readonly IReadOnlySet<string> ProofClasses = Set("proved", "presumed", "open");
    internal static readonly IReadOnlySet<string> Outcomes = Set("linked", "minted", "held");
    internal static readonly IReadOnlySet<string> DeciderKinds = Set("host_key", "user", "reviewer", "rule", "model");
    internal static readonly IReadOnlySet<string> WidenedTo = Set("turn", "window", "session", "session_end");
    internal static readonly IReadOnlySet<string> SaidForms = Set("full_name", "given_name", "family_name", "kept_name", "other");
    internal static readonly IReadOnlySet<string> DescriptorKinds = Set("relation", "role", "place", "affiliation", "other");
    internal static readonly IReadOnlySet<string> SpeakerRoles = Set("user", "assistant");
    internal static readonly IReadOnlySet<string> HypothesisKinds = Set("existing", "new");
    // "held": ExtractionOptions.ClassAwareClose kept the closed fact live (a close not applied), marked POSSIBLY_REPLACED_BY.
    internal static readonly IReadOnlySet<string> PremiseKinds = Set("hard", "reopenable", "contested", "refused", "held");
    internal static readonly IReadOnlySet<string> PremiseStates = Set("standing", "reopened", "confirmed");
    // F04 REOPEN: why a reopened premise left its closed fact closed: the same value is live again (said again), or another close stands on it.
    internal static readonly IReadOnlySet<string> ReopenNotes = Set("restated", "closed_again");
    internal static readonly IReadOnlySet<string> SameIdentity = Set("same", "different", "unknown");
    internal static readonly IReadOnlySet<string> Sides = Set("closed", "closing");
    internal static readonly IReadOnlySet<string> FactEndRoles = Set("subject", "object");

    private static HashSet<string> Set(params string[] codes) => new(codes, StringComparer.Ordinal);
}

/// <summary>A fact end that names a mention (<c>(Fact)-[:SAID_END {role}]-&gt;(IdentityMention)</c>).</summary>
internal sealed record IdentityFactEnd(string FactId, string Role);

/// <summary>
/// One <c>IdentityMention</c>: where a person is named in a message, as said (design 53, section 3.3 a). The id is derived from
/// the owner's scope, the message, the quote span and the said form, so writing the same mention again is the same node.
/// </summary>
internal sealed record IdentityMentionRecord
{
    /// <summary>The stored id. Set by reads; a write derives it (<see cref="IdentityProofIds.Mention"/>).</summary>
    public string? Id { get; init; }
    public required string MessageId { get; init; }
    public required string SessionId { get; init; }
    /// <summary>The exact characters of the message between the offsets (the writer's name when <see cref="SaidLocated"/> is false).</summary>
    public required string Said { get; init; }
    public required string SaidCanonical { get; init; }
    /// <summary>One of <c>full_name</c>, <c>given_name</c>, <c>family_name</c>, <c>kept_name</c>, <c>other</c>.</summary>
    public required string SaidForm { get; init; }
    public int? QuoteStart { get; init; }
    public int? QuoteEnd { get; init; }
    /// <summary>False when the quote could not be found in the message; no proof may then rest on the said form.</summary>
    public bool SaidLocated { get; init; } = true;
    public required string Written { get; init; }
    public bool WrittenDiffers { get; init; }
    /// <summary><c>user</c> or <c>assistant</c>.</summary>
    public required string SpeakerRole { get; init; }
    public string? Descriptor { get; init; }
    public string? DescriptorKind { get; init; }
    public int? DescriptorStart { get; init; }
    public int? DescriptorEnd { get; init; }
    public string? DescriptorMessageId { get; init; }
    public DateTimeOffset? SaidAtUtc { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    /// <summary>The decision this mention was decided by (<c>MENTION_DECIDED_BY</c>). Must exist and be the owner's for the edge to be written.</summary>
    public string? DecisionId { get; init; }
    /// <summary>The held record while the decision is open (<c>HELD_AS</c>).</summary>
    public string? HeldRecordId { get; init; }
    /// <summary>The facts whose subject or object end this mention is (<c>SAID_END</c>).</summary>
    public IReadOnlyList<IdentityFactEnd> FactEnds { get; init; } = [];
}

/// <summary>
/// The proof properties of a decision (design 53, section 3.3 b): written on the decision node, when the revision is the current
/// one, and on the revision node of that number. <see cref="Trigger"/> and <see cref="TriggerRef"/> are revision-only.
/// </summary>
internal sealed record IdentityDecisionProof
{
    /// <summary><c>proved</c>, <c>presumed</c> or <c>open</c>.</summary>
    public required string ProofClass { get; init; }
    /// <summary><c>linked</c>, <c>minted</c> or <c>held</c>; <c>held</c> exactly when the class is <c>open</c>.</summary>
    public required string Outcome { get; init; }
    public required string ProofBasis { get; init; }
    public required string DeciderKind { get; init; }
    public required string DeciderName { get; init; }
    /// <summary>6 (host key) down to 1 (presumed rule). A write with a lower rank than the stored one is refused.</summary>
    public required int AuthorityRank { get; init; }
    public string? ChosenEntityId { get; init; }
    public double? ChosenScore { get; init; }
    public double? Estimate { get; init; }
    public double? Margin { get; init; }
    public string? ScoreProfile { get; init; }
    public string? WidenedTo { get; init; }
    public IReadOnlyList<string> WouldChange { get; init; } = [];
    public bool? CandidatesTruncated { get; init; }
    public string? SaidCanonical { get; init; }
    public required DateTimeOffset DecidedAtUtc { get; init; }
    public string? Trigger { get; init; }
    public string? TriggerRef { get; init; }
}

/// <summary>One <c>IdentityHypothesis</c>: a candidate considered in one decision revision, or "a new person" (design 53, section 3.3 b).</summary>
internal sealed record IdentityHypothesisRecord
{
    public string? Id { get; init; }
    /// <summary><c>existing</c> or <c>new</c>; exactly one <c>new</c> per revision.</summary>
    public required string Kind { get; init; }
    /// <summary>The candidate identity; null exactly for <c>new</c>.</summary>
    public string? CandidateEntityId { get; init; }
    public required int Rank { get; init; }
    /// <summary>Null when no scorer has run (not computed).</summary>
    public double? Score { get; init; }
    public double? Estimate { get; init; }
    /// <summary>At most one hypothesis of a revision is chosen; none when the decision is open.</summary>
    public bool Chosen { get; init; }
    public bool Eligible { get; init; } = true;
    public string? IneligibleReason { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    /// <summary>The evidence features behind the score, by property name (<c>f_name_form</c> ... <c>f_model_pick</c>). Null or absent means not computed.</summary>
    public IReadOnlyDictionary<string, object?> Features { get; init; } = new Dictionary<string, object?>();

    /// <summary>The feature property names, one each (design 53, section 5.3).</summary>
    internal static readonly IReadOnlySet<string> FeatureNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "f_name_form", "f_name_holders", "f_writer_offered", "f_turn_gap", "f_in_session", "f_sessions_since", "f_descriptor", "f_descriptor_sim",
        "f_co_mentions", "f_fact_fit", "f_relation_cue", "f_keys", "f_fuzzy", "f_semantic", "f_model_pick",
    };
}

/// <summary>
/// One <c>ClosurePremise</c>: what a close relied on, with what the close overwrote (design 53, section 3.3 c). Each side's decision
/// and revision become a <c>RELIED_ON {side, identity_revision}</c> edge when the decision exists.
/// </summary>
internal sealed record ClosurePremiseRecord
{
    public string? Id { get; init; }
    public required string ClosedFactId { get; init; }
    public required string ClosingFactId { get; init; }
    /// <summary><c>hard</c>, <c>reopenable</c>, <c>contested</c>, <c>refused</c> or <c>held</c> (a close held, not applied).</summary>
    public required string Kind { get; init; }
    /// <summary><c>standing</c>, <c>reopened</c> or <c>confirmed</c>.</summary>
    public string State { get; init; } = "standing";
    /// <summary>The closing source value of the close.</summary>
    public required string Source { get; init; }
    public string? ClosedDecisionId { get; init; }
    public int? ClosedDecisionRevision { get; init; }
    public string? ClosingDecisionId { get; init; }
    public int? ClosingDecisionRevision { get; init; }
    public string? ClosedClass { get; init; }
    public string? ClosingClass { get; init; }
    /// <summary><c>same</c>, <c>different</c> or <c>unknown</c>.</summary>
    public required string SameIdentity { get; init; }
    public double? JudgeConfidence { get; init; }
    public DateTimeOffset? PriorValidUntil { get; init; }
    public string? PriorValidUntilPrecision { get; init; }
    public DateTimeOffset? PriorValidUntilRecordedAt { get; init; }
    public string? PriorInvalidatedReason { get; init; }
    public string? PriorPeriodKey { get; init; }
    /// <summary>When the closed fact was already invalidated before the close (a close keeps the first time); null for a live fact.</summary>
    public DateTimeOffset? PriorInvalidatedAt { get; init; }
    /// <summary>The closed fact's confidence before the close, which a close lowers when reinforcement is on.</summary>
    public double? PriorConfidence { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ReopenedAtUtc { get; init; }
    /// <summary>The actor of the review that reopened the close (F04 REOPEN).</summary>
    public string? ReopenedBy { get; init; }
    /// <summary>The operation id of the review that reopened the close (F04 REOPEN).</summary>
    public string? ReopenedOperationId { get; init; }
    /// <summary>
    /// F04 REOPEN: null when the reopen restored the closed fact; <c>restated</c> when the same value was live again, or
    /// <c>closed_again</c> when another close stood on the fact, so it stayed closed.
    /// </summary>
    public string? ReopenedNote { get; init; }
}

/// <summary>
/// What a close is about to overwrite on the closed fact, and the subject link of each of the two facts, read in the unit that writes
/// the premise (<see cref="IIdentityProofRepository.ReadCloseContextAsync"/>). A fact with no person subject link has an empty list.
/// </summary>
internal sealed record CloseContext
{
    public DateTimeOffset? InvalidatedAt { get; init; }
    public string? InvalidatedReason { get; init; }
    public string? PeriodKey { get; init; }
    public DateTimeOffset? ValidUntil { get; init; }
    public string? ValidUntilPrecision { get; init; }
    public DateTimeOffset? ValidUntilRecordedAt { get; init; }
    public double? Confidence { get; init; }
    public IReadOnlyList<SubjectLink> Closed { get; init; } = [];
    public IReadOnlyList<SubjectLink> Closing { get; init; } = [];
}

/// <summary>
/// ClassAwareClose: a close held because its premise was not <c>hard</c>, kept as
/// <c>(closed:Fact)-[:POSSIBLY_REPLACED_BY {source, created_at, closed_class, closing_class, same_identity}]-&gt;(closing:Fact)</c>
/// beside the <c>held</c> premise. The closed fact stays live.
/// </summary>
internal sealed record PossibleReplacementRecord
{
    public required string ClosedFactId { get; init; }
    public required string ClosingFactId { get; init; }
    /// <summary>The closing source value of the close that was held.</summary>
    public required string Source { get; init; }
    public string? ClosedClass { get; init; }
    public string? ClosingClass { get; init; }
    /// <summary><c>same</c> or <c>different</c> (a close with no person link on a side is <c>hard</c>, never held).</summary>
    public required string SameIdentity { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>
/// A current subject binding of a fact: the person it resolves to, the decision that bound it, that decision's current revision and its
/// proof class (null when the decision has none: an old one, or written with the proof switch off).
/// </summary>
internal sealed record SubjectLink(string EntityId, string? DecisionId, int? Revision, string? ProofClass);
